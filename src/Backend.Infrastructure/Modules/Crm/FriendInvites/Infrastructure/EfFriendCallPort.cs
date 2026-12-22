using System.Text.RegularExpressions;
using Backend.Application.Auth;
using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Modules.Crm.FriendInvites.Infrastructure;

/// <summary>
/// Dòng chờ kết bạn nhìn từ sổ lời gọi. Sổ đã mở giao dịch và khoá hàng kênh; ở đây khoá tiếp theo thứ tự
/// lượt gửi → khách, cùng thứ tự với nút huỷ lượt.
/// </summary>
internal sealed class EfFriendCallPort(AppDbContext db, ICustomerIdentityStore identities, IPanelUserReader users,
    IOptionsSnapshot<FriendInviteOptions> options) : IFriendCallPort
{
    private const string Invalid = "khong-con-hop-le", Paused = "tam-dung", AlreadyInvited = "da-moi";
    private static readonly string[] SenderRoles = ["Admin", "ContentManager", "Reviewer"];

    public async Task<FriendCallNext?> NextAsync(Guid channelId, CancellationToken ct)
    {
        if (options.Value.EffectiveMode == FriendInviteOptions.Off) return null;
        // Người đã tìm thấy được mời trước, rồi mới tìm người kế.
        var next = await (from item in db.FriendInviteItems.AsNoTracking()
                          join batch in db.FriendInviteBatches.AsNoTracking() on item.BatchId equals batch.Id
                          where batch.SocialChannelId == channelId && batch.Status == FriendBatchStatus.Running
                              && (item.Status == FriendInviteStatus.Found || item.Status == FriendInviteStatus.Queued)
                          orderby item.Status == FriendInviteStatus.Found ? 0 : 1, item.Position
                          select new { item.Id, item.Status, item.BatchId }).FirstOrDefaultAsync(ct);
        return next is null ? null : new(next.Id, next.Status == FriendInviteStatus.Found ? "request" : "lookup", next.BatchId);
    }

    public async Task<FriendCallDecision> ReserveAsync(Guid channelId, Guid itemId, string kind, Guid nonce, DateTime now, CancellationToken ct)
    {
        var settings = options.Value;
        if (settings.EffectiveMode == FriendInviteOptions.Off) return Refuse(Paused);
        if (await LockBatchAsync(channelId, itemId, ct) is not { } batch) return Refuse(Invalid);
        if (batch.Status == FriendBatchStatus.Paused) return Refuse(Paused);
        if (batch.Status != FriendBatchStatus.Running) return Refuse(Invalid);

        var item = await db.FriendInviteItems.AsNoTracking().SingleAsync(x => x.Id == itemId, ct);
        var ready = kind == FriendCalls.Lookup
            ? item.Status is FriendInviteStatus.Queued or FriendInviteStatus.Found
            : item.Status == FriendInviteStatus.Found && item.PeerId is not null;
        if (!ready) return Refuse(Invalid);

        var creator = await users.FindAsync(batch.CreatedByUserId, ct);
        if (creator is not { Locked: false } active || !active.Roles.Any(SenderRoles.Contains))
        {
            await PauseForHaltAsync(channelId, FriendCalls.CreatorPause, now, ct);
            return Refuse(Paused);
        }

        if (!settings.Allows(item.PhoneE164) || !await CustomerStillValidAsync(item, ct))
        {
            await CancelAsync(item, now, ct);
            return Refuse(Invalid);
        }
        if (await AlreadyInvitedAsync(item, ct)
            || (kind == FriendCalls.Request && !await TryMarkAsync(item, nonce, now, ct)))
        {
            await CancelAsync(item, now, ct);
            return Refuse(AlreadyInvited);
        }

        if (kind == FriendCalls.Lookup)
        {
            await SetAsync(item.Id, item.Status, FriendInviteStatus.Looking, null, false, now, ct);
            return new(new(item.PhoneE164, null), null);
        }
        await SetAsync(item.Id, item.Status, FriendInviteStatus.Sending, item.PeerId, item.PossibleDuplicate, now, ct);
        return new(new(null, item.Message), null);
    }

    public async Task CompleteAsync(Guid channelId, Guid itemId, string kind, Guid nonce, string outcome, string? friendResult,
        string? peerId, DateTime now, CancellationToken ct)
    {
        if (await LockBatchAsync(channelId, itemId, ct) is not { } batch) return;
        var item = await db.FriendInviteItems.AsNoTracking().SingleAsync(x => x.Id == itemId, ct);
        // Dòng đã rời bước này (nhân viên huỷ lượt giữa chừng) thì kết quả không đổi gì.
        var step = kind == FriendCalls.Lookup ? FriendInviteStatus.Looking : FriendInviteStatus.Sending;
        if (item.Status != step) return;

        if (kind == FriendCalls.Lookup) await CompleteLookupAsync(item, outcome, friendResult, peerId, now, ct);
        else await CompleteRequestAsync(item, batch, nonce, outcome, friendResult, now, ct);
        await FinishIfEmptyAsync(item.BatchId, now, ct);
    }

    public Task PauseForHaltAsync(Guid channelId, string reason, DateTime now, CancellationToken ct)
        => db.FriendInviteBatches.Where(x => x.SocialChannelId == channelId && x.Status == FriendBatchStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendBatchStatus.Paused)
                .SetProperty(x => x.PauseReason, reason).SetProperty(x => x.UpdatedAt, now), ct);

    private async Task CompleteLookupAsync(FriendInviteItemModel item, string outcome, string? friendResult, string? peerId,
        DateTime now, CancellationToken ct)
    {
        var status = (outcome, friendResult) switch
        {
            ("done", "found") => peerId is null ? FriendInviteStatus.Queued : FriendInviteStatus.Found,
            ("done", "not_found") => FriendInviteStatus.NotFound,
            ("done", _) or ("zalo-error", _) => FriendInviteStatus.Unavailable,
            _ => FriendInviteStatus.Queued,
        };
        var found = status == FriendInviteStatus.Found;
        // Khách vừa bị xoá hoặc gộp: không gắn mã vào hồ sơ cũ; lần xin phép kế sẽ huỷ dòng.
        var duplicate = found && await LockCustomerAsync(item.CrmCustomerId, ct)
            && !await new CustomerIdentityLinking(identities).AttachAsync(item.CrmCustomerId, SocialPlatform.Zalo, item.SocialChannelId, peerId!, ct);
        await SetAsync(item.Id, item.Status, status, found ? peerId : null, duplicate, now, ct);
    }

    private async Task CompleteRequestAsync(FriendInviteItemModel item, FriendInviteBatchModel batch, Guid nonce, string outcome,
        string? friendResult, DateTime now, CancellationToken ct)
    {
        if (outcome == "not-sent")
        {
            // Chỉ gỡ dấu do chính giấy phép này tạo ra; giấy phép cũ báo lại thì không đổi gì.
            if (await db.FriendInviteMarks.Where(x => x.ItemId == item.Id && x.Nonce == nonce).ExecuteDeleteAsync(ct) == 0) return;
            var back = batch.Status == FriendBatchStatus.Cancelled ? FriendInviteStatus.Cancelled : FriendInviteStatus.Found;
            await SetAsync(item.Id, item.Status, back, item.PeerId, item.PossibleDuplicate, now, ct);
            return;
        }
        var status = (outcome, friendResult) switch
        {
            ("done", "invited") => FriendInviteStatus.Invited,
            ("done", "friend") => FriendInviteStatus.Friend,
            ("done", _) or ("zalo-error", _) => FriendInviteStatus.Unavailable,
            _ => FriendInviteStatus.Unknown,
        };
        await SetAsync(item.Id, item.Status, status, item.PeerId, item.PossibleDuplicate, now, ct);
    }

    /// <summary>Khoá lượt chứa dòng này. Null: dòng không có, hoặc của kênh khác.</summary>
    private async Task<FriendInviteBatchModel?> LockBatchAsync(Guid channelId, Guid itemId, CancellationToken ct)
    {
        var batchId = await db.FriendInviteItems.AsNoTracking().Where(x => x.Id == itemId && x.SocialChannelId == channelId)
            .Select(x => (Guid?)x.BatchId).SingleOrDefaultAsync(ct);
        if (batchId is null) return null;
        return await db.FriendInviteBatches
            .FromSqlInterpolated($"SELECT * FROM \"FriendInviteBatches\" WHERE \"Id\" = {batchId} AND \"SocialChannelId\" = {channelId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
    }

    /// <summary>Khoá hàng khách tới hết giao dịch; false nếu khách đã xoá hoặc đã gộp.</summary>
    private async Task<bool> LockCustomerAsync(Guid customerId, CancellationToken ct)
        => (await db.CrmCustomers
            .FromSqlInterpolated($"SELECT * FROM \"CrmCustomers\" WHERE \"Id\" = {customerId} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct)).Any(x => !x.IsDeleted);

    private async Task<bool> CustomerStillValidAsync(FriendInviteItemModel item, CancellationToken ct)
    {
        if (!await LockCustomerAsync(item.CrmCustomerId, ct)) return false;
        var phone = await db.CrmCustomers.AsNoTracking().Where(x => x.Id == item.CrmCustomerId).Select(x => x.PhoneE164).SingleAsync(ct);
        if (phone != item.PhoneE164 || !Regex.IsMatch(phone, @"^\+84[35789][0-9]{8}\z")) return false;
        return !await (from link in db.CrmCustomerTagLinks.AsNoTracking()
                       join tag in db.CrmTags.AsNoTracking() on link.CrmTagId equals tag.Id
                       where link.CrmCustomerId == item.CrmCustomerId && !link.IsDeleted && !tag.IsDeleted
                           && tag.SystemKey == CrmTagSystemKeys.ZaloNoContact
                       select link.Id).AnyAsync(ct);
    }

    // Dấu của chính khách, của hồ sơ đã gộp vào khách, của số này, hoặc của người này trên cùng tài khoản Zalo.
    private async Task<bool> AlreadyInvitedAsync(FriendInviteItemModel item, CancellationToken ct)
    {
        var owners = (await FriendInviteMergeLookup.MergedIntoAsync(db, [item.CrmCustomerId], ct)).Keys.ToList();
        return await db.FriendInviteMarks.AsNoTracking().AnyAsync(x => x.PhoneE164 == item.PhoneE164 || owners.Contains(x.CrmCustomerId)
            || (item.PeerId != null && x.SocialChannelId == item.SocialChannelId && x.PeerId == item.PeerId), ct);
    }

    /// <summary>Hai tài khoản tranh cùng một số: bên tới sau chờ bên trước xong rồi nhận 0 dòng, giao dịch của sổ vẫn dùng được.</summary>
    private async Task<bool> TryMarkAsync(FriendInviteItemModel item, Guid nonce, DateTime now, CancellationToken ct)
        => await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FriendInviteMarks" ("PhoneE164", "CrmCustomerId", "SocialChannelId", "PeerId", "ItemId", "Nonce", "CreatedAt")
            VALUES ({item.PhoneE164}, {item.CrmCustomerId}, {item.SocialChannelId}, {item.PeerId}, {item.Id}, {nonce}, {now})
            ON CONFLICT DO NOTHING
            """, ct) == 1;

    private async Task CancelAsync(FriendInviteItemModel item, DateTime now, CancellationToken ct)
    {
        await SetAsync(item.Id, item.Status, FriendInviteStatus.Cancelled, item.PeerId, item.PossibleDuplicate, now, ct);
        await FinishIfEmptyAsync(item.BatchId, now, ct);
    }

    private Task SetAsync(Guid itemId, string from, string to, string? peerId, bool duplicate, DateTime now, CancellationToken ct)
        => db.FriendInviteItems.Where(x => x.Id == itemId && x.Status == from)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, to).SetProperty(x => x.PeerId, peerId)
                .SetProperty(x => x.PossibleDuplicate, duplicate).SetProperty(x => x.StatusAt, now).SetProperty(x => x.UpdatedAt, now), ct);

    private Task FinishIfEmptyAsync(Guid batchId, DateTime now, CancellationToken ct)
        => db.FriendInviteBatches.Where(x => x.Id == batchId
                && (x.Status == FriendBatchStatus.Running || x.Status == FriendBatchStatus.Paused)
                && !db.FriendInviteItems.Any(i => i.BatchId == batchId && (i.Status == FriendInviteStatus.Queued
                    || i.Status == FriendInviteStatus.Looking || i.Status == FriendInviteStatus.Found || i.Status == FriendInviteStatus.Sending)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FriendBatchStatus.Done)
                .SetProperty(x => x.PauseReason, (string?)null).SetProperty(x => x.UpdatedAt, now), ct);

    private static FriendCallDecision Refuse(string reason) => new(null, reason);
}
