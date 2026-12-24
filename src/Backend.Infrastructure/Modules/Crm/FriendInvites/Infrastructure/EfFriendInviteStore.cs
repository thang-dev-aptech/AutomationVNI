using System.Text.RegularExpressions;
using Backend.Data;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.FriendInvites.Infrastructure;

internal sealed class EfFriendInviteStore(AppDbContext db) : IFriendInviteStore
{
    private const string MobilePattern = @"^\+84[35789][0-9]{8}$";
    private static readonly string[] Active = FriendMemberLookup.Active;

    private sealed record Person(Guid Id, string Name, string Phone);
    private sealed record Mark(string? Status, DateTime At);

    // Chỉ số chính, đã đúng dạng di động Việt Nam; số phụ không dùng.
    private IQueryable<CrmCustomerModel> Mobile => db.CrmCustomers.AsNoTracking()
        .Where(x => !x.IsDeleted && x.PhoneE164 != null && Regex.IsMatch(x.PhoneE164, MobilePattern));

    public async Task<(List<FriendCandidateRow> Items, int Total)> SearchCandidatesAsync(
        string? search, Guid? tagId, int page, int size, CancellationToken ct)
    {
        var query = Mobile;
        if (search is not null)
        {
            var name = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var phone = PhonePart(search);
            query = query.Where(x => EF.Functions.ILike(x.DisplayName, name, "\\")
                || (phone != null && x.PhoneE164!.Contains(phone)));
        }
        if (tagId is { } tag)
            query = query.Where(x => db.CrmCustomerTagLinks.Any(l => !l.IsDeleted && l.CrmCustomerId == x.Id && l.CrmTagId == tag));

        var total = await query.CountAsync(ct);
        var people = await query.OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt).ThenBy(x => x.Id)
            .Skip((page - 1) * size).Take(size)
            .Select(x => new Person(x.Id, x.DisplayName, x.PhoneE164!)).ToListAsync(ct);
        return (await WithStateAsync(people, ct), total);
    }

    public async Task<List<FriendCandidateRow>> ListCandidatesAsync(IReadOnlyList<Guid> customerIds, CancellationToken ct)
    {
        var people = await Mobile.Where(x => customerIds.Contains(x.Id))
            .Select(x => new Person(x.Id, x.DisplayName, x.PhoneE164!)).ToListAsync(ct);
        var order = customerIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        return await WithStateAsync(people.OrderBy(x => order[x.Id]).ToList(), ct);
    }

    // "0912 345" phải khớp số lưu dạng +84912345…; chữ thì chỉ tìm theo tên.
    private static string? PhonePart(string search)
    {
        if (!Regex.IsMatch(search, @"^[0-9\s+().\-]+$")) return null;
        var digits = new string(search.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0) return null;
        return digits[0] == '0' ? "+84" + digits[1..] : digits;
    }

    private async Task<List<FriendCandidateRow>> WithStateAsync(List<Person> people, CancellationToken ct)
    {
        if (people.Count == 0) return [];
        var ids = people.Select(x => x.Id).ToList();
        var phones = people.Select(x => x.Phone).Distinct().ToList();

        var noContact = (await (from link in db.CrmCustomerTagLinks.AsNoTracking()
                                join tag in db.CrmTags.AsNoTracking() on link.CrmTagId equals tag.Id
                                where !link.IsDeleted && !tag.IsDeleted && tag.SystemKey == CrmTagSystemKeys.ZaloNoContact
                                    && ids.Contains(link.CrmCustomerId)
                                select link.CrmCustomerId).ToListAsync(ct)).ToHashSet();

        // Dấu đi theo khách khi gộp: hồ sơ giữ lại kế thừa dấu của mọi hồ sơ đã gộp vào nó.
        var owners = await FriendInviteMergeLookup.MergedIntoAsync(db, ids, ct);
        var ownerIds = owners.Keys.ToList();
        var marks = await (from mark in db.FriendInviteMarks.AsNoTracking()
                           join item in db.FriendInviteItems.AsNoTracking() on mark.ItemId equals item.Id into items
                           from item in items.DefaultIfEmpty()
                           where phones.Contains(mark.PhoneE164) || ownerIds.Contains(mark.CrmCustomerId)
                           select new { mark.PhoneE164, mark.CrmCustomerId, mark.CreatedAt, Status = item == null ? null : item.Status,
                               StatusAt = item == null ? null : item.StatusAt }).ToListAsync(ct);
        var markByPhone = marks.ToDictionary(x => x.PhoneE164);
        var markByCustomer = marks.Where(x => owners.ContainsKey(x.CrmCustomerId))
            .SelectMany(x => owners[x.CrmCustomerId].Select(id => (id, mark: x)))
            .GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.mark.CreatedAt).First().mark);

        // Đã mời từ một nhóm: dấu gắn với mã Zalo, khớp với khách qua mã Zalo đã ghi trong hồ sơ.
        var memberMarks = (await (from mark in db.FriendInviteMemberMarks.AsNoTracking()
                                  join identity in db.CrmCustomerIdentities.AsNoTracking()
                                      on new { mark.SocialChannelId, ExternalId = mark.PeerId } equals new { identity.SocialChannelId, identity.ExternalId }
                                  join item in db.FriendInviteItems.AsNoTracking() on mark.ItemId equals item.Id into items
                                  from item in items.DefaultIfEmpty()
                                  where !identity.IsDeleted && ids.Contains(identity.CrmCustomerId)
                                  select new { identity.CrmCustomerId, mark.CreatedAt, Status = item == null ? null : item.Status,
                                      StatusAt = item == null ? null : item.StatusAt }).ToListAsync(ct))
            .GroupBy(x => x.CrmCustomerId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());

        var history = (await (from item in db.FriendInviteItems.AsNoTracking()
                              join batch in db.FriendInviteBatches.AsNoTracking() on item.BatchId equals batch.Id
                              where item.CrmCustomerId != null && ids.Contains(item.CrmCustomerId.Value) && item.Status != FriendInviteStatus.Cancelled
                              select new { item.CrmCustomerId, item.PhoneE164, item.Status, At = item.StatusAt ?? item.CreatedAt,
                                  Open = batch.Status == FriendBatchStatus.Running || batch.Status == FriendBatchStatus.Paused })
            .ToListAsync(ct)).ToLookup(x => (x.CrmCustomerId!.Value, x.PhoneE164!));

        return people.Select(person =>
        {
            var byPhone = markByPhone.GetValueOrDefault(person.Phone) ?? markByCustomer.GetValueOrDefault(person.Id);
            var mark = byPhone is not null ? new Mark(byPhone.Status, byPhone.StatusAt ?? byPhone.CreatedAt)
                : memberMarks.GetValueOrDefault(person.Id) is { } member ? new Mark(member.Status, member.StatusAt ?? member.CreatedAt) : null;
            var (state, at) = (FriendCandidateState.None, (DateTime?)null);
            if (mark is not null)
            {
                (state, at) = (FriendMemberLookup.MarkState(mark.Status), mark.At);
            }
            else
            {
                var past = history[(person.Id, person.Phone)].ToList();
                if (past.Where(x => x.Open && Active.Contains(x.Status)).MaxBy(x => x.At) is { } waiting)
                    (state, at) = (FriendCandidateState.InBatch, waiting.At);
                else if (past.Where(x => !Active.Contains(x.Status)).MaxBy(x => x.At) is { } last)
                    (state, at) = (last.Status, last.At);
            }
            if (noContact.Contains(person.Id)) (state, at) = (FriendCandidateState.NoContact, null);
            return new FriendCandidateRow(person.Id, person.Name, person.Phone, state, at, mark is not null);
        }).ToList();
    }

    public async Task<ILookup<Guid, string>> ZaloIdsAsync(Guid channelId, IReadOnlyCollection<Guid> customerIds, CancellationToken ct)
        => (await db.CrmCustomerIdentities.AsNoTracking()
                .Where(x => !x.IsDeleted && x.SocialChannelId == channelId && customerIds.Contains(x.CrmCustomerId))
                .OrderBy(x => x.Id).Select(x => new { x.CrmCustomerId, x.ExternalId }).ToListAsync(ct))
            .ToLookup(x => x.CrmCustomerId, x => x.ExternalId);

    public Task<FriendInviteBatchModel?> FindByRequestAsync(Guid clientRequestId, CancellationToken ct)
        => db.FriendInviteBatches.AsNoTracking().FirstOrDefaultAsync(x => x.ClientRequestId == clientRequestId, ct);

    public Task<bool> HasOpenBatchAsync(Guid channelId, CancellationToken ct)
        => db.FriendInviteBatches.AsNoTracking().AnyAsync(x => x.SocialChannelId == channelId
            && (x.Status == FriendBatchStatus.Running || x.Status == FriendBatchStatus.Paused), ct);

    public async Task<string> GetChannelNameAsync(Guid channelId, CancellationToken ct)
        => await db.SocialChannels.AsNoTracking().Where(x => x.Id == channelId).Select(x => x.PageName).FirstOrDefaultAsync(ct) ?? "";

    public Task<string?> GetChannelUidAsync(Guid channelId, CancellationToken ct)
        => db.SocialChannels.AsNoTracking().Where(x => x.Id == channelId).Select(x => (string?)x.ExternalPageId).FirstOrDefaultAsync(ct);

    public Task<Dictionary<string, string>> GetMemberStatesAsync(Guid channelId, IReadOnlyList<string> peerIds, CancellationToken ct)
        => FriendMemberLookup.StatesAsync(db, channelId, peerIds, null, ct);

    public async Task<bool> TryAddBatchAsync(Guid deviceId, FriendInviteBatchModel batch, IReadOnlyList<FriendInviteItemModel> items, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Kênh trước khách, cùng thứ tự với worker "xoá toàn bộ": yêu cầu tới muộn không được để lại số điện thoại và lời chào trên kênh đã xoá.
        if (!await ZaloPersonalChannelGate.HoldForDeviceAsync(db, batch.SocialChannelId, deviceId, ct))
            throw new FriendInviteRuleException(409, "CHANNEL_DISCONNECTED", "Tài khoản Zalo này vừa ngắt khỏi CRM, hãy kết nối lại.");
        // Giữ khách tới lúc ghi xong: khách đang bị xoá hoặc gộp thì chờ, rồi báo chọn lại thay vì để lại dòng mời không còn khách.
        var ids = items.Where(x => x.CrmCustomerId is not null).Select(x => x.CrmCustomerId!.Value).Distinct().ToArray();
        var live = await db.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM \"CrmCustomers\" WHERE \"Id\" = ANY({ids}) AND NOT \"IsDeleted\" ORDER BY \"Id\" FOR KEY SHARE").ToListAsync(ct);
        if (live.Count != ids.Length)
            throw new FriendInviteRuleException(409, "CUSTOMERS_CHANGED", "Danh sách khách vừa thay đổi, hãy tải lại rồi chọn lại.", ids.Except(live).ToList());
        db.FriendInviteBatches.Add(batch);
        db.FriendInviteItems.AddRange(items);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<FriendBatchDto?> GetBatchAsync(Guid channelId, Guid batchId, CancellationToken ct)
        => await ViewAsync(await db.FriendInviteBatches.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == batchId && x.SocialChannelId == channelId, ct), ct);

    public async Task<FriendBatchDto?> GetLatestBatchAsync(Guid channelId, CancellationToken ct)
        => await ViewAsync(await db.FriendInviteBatches.AsNoTracking().Where(x => x.SocialChannelId == channelId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct), ct);

    private async Task<FriendBatchDto?> ViewAsync(FriendInviteBatchModel? batch, CancellationToken ct)
    {
        if (batch is null) return null;
        var items = await (from item in db.FriendInviteItems.AsNoTracking()
                           join customer in db.CrmCustomers.AsNoTracking() on item.CrmCustomerId equals (Guid?)customer.Id into customers
                           from customer in customers.DefaultIfEmpty()
                           where item.BatchId == batch.Id
                           orderby item.Position
                           select new FriendBatchItemDto(item.Id, item.CrmCustomerId, customer == null ? item.MemberName ?? "" : customer.DisplayName,
                               item.Status, item.StatusAt, item.PossibleDuplicate)).ToListAsync(ct);
        return new(batch.Id, batch.Status, batch.PauseReason, items.Count,
            items.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count()), items);
    }

    public async Task<bool> TrySetStatusAsync(Guid channelId, Guid batchId, string from, string to, string? pauseReason, DateTime now, CancellationToken ct)
        => await db.FriendInviteBatches.Where(x => x.Id == batchId && x.SocialChannelId == channelId && x.Status == from)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, to).SetProperty(x => x.PauseReason, pauseReason)
                .SetProperty(x => x.UpdatedAt, now), ct) == 1;

    public async Task<bool> TryCancelAsync(Guid channelId, Guid batchId, DateTime now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.FriendInviteBatches.Where(x => x.Id == batchId && x.SocialChannelId == channelId
                && (x.Status == FriendBatchStatus.Running || x.Status == FriendBatchStatus.Paused))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendBatchStatus.Cancelled)
                .SetProperty(x => x.PauseReason, (string?)null).SetProperty(x => x.UpdatedAt, now), ct);
        if (changed == 0) return false;
        // Dòng "sending" có thể đã tới Zalo: để nguyên, kết quả của giấy phép đó sẽ chốt.
        await db.FriendInviteItems.Where(x => x.BatchId == batchId && (x.Status == FriendInviteStatus.Queued
                || x.Status == FriendInviteStatus.Looking || x.Status == FriendInviteStatus.Found))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendInviteStatus.Cancelled)
                .SetProperty(x => x.StatusAt, now).SetProperty(x => x.UpdatedAt, now), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<int> CountRequestsSinceAsync(Guid channelId, DateTime sinceUtc, CancellationToken ct)
        => db.ZaloPersonalActiveCalls.AsNoTracking()
            .CountAsync(x => x.SocialChannelId == channelId && x.Kind == "friend-request" && x.GrantedAt >= sinceUtc, ct);
}
