using Backend.Data;
using Backend.Modules.Crm.FriendInvites.Application;
using Backend.Modules.Crm.Tags;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.FriendInvites.Infrastructure;

/// <summary>Những người trong nhóm không mời được nữa trên một tài khoản Zalo, và vì sao.</summary>
internal static class FriendMemberLookup
{
    public static readonly string[] Active =
        [FriendInviteStatus.Queued, FriendInviteStatus.Looking, FriendInviteStatus.Found, FriendInviteStatus.Sending];

    /// <summary>Trạng thái hiện cho người đã có dấu. Dấu còn mà dòng đã mất vẫn là đã mời.</summary>
    public static string MarkState(string? status) => status switch
    {
        FriendInviteStatus.Friend or FriendInviteStatus.Unavailable or FriendInviteStatus.Unknown => status,
        { } value when Active.Contains(value) => FriendCandidateState.InBatch,
        _ => FriendInviteStatus.Invited,
    };

    /// <summary>
    /// Xét cả hai loại dấu (mời qua số và mời từ nhóm), dòng đang chờ trong lượt chưa xong, và hồ sơ khách có đúng mã Zalo này:
    /// khách đã được mời hoặc có thẻ "Không liên hệ Zalo" thì không mời lại từ nhóm. <paramref name="exceptItem"/>: dòng đang xin phép.
    /// </summary>
    public static async Task<Dictionary<string, string>> StatesAsync(AppDbContext db, Guid channelId, IReadOnlyList<string> peerIds,
        Guid? exceptItem, CancellationToken ct)
    {
        var peers = peerIds.ToList();
        var states = new Dictionary<string, string>();

        var linked = await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.SocialChannelId == channelId && peers.Contains(x.ExternalId))
            .Select(x => new { x.ExternalId, x.CrmCustomerId }).ToListAsync(ct);
        var customers = linked.Select(x => x.CrmCustomerId).Distinct().ToList();
        if (customers.Count > 0)
        {
            var noContact = (await (from link in db.CrmCustomerTagLinks.AsNoTracking()
                                    join tag in db.CrmTags.AsNoTracking() on link.CrmTagId equals tag.Id
                                    where !link.IsDeleted && !tag.IsDeleted && tag.SystemKey == CrmTagSystemKeys.ZaloNoContact
                                        && customers.Contains(link.CrmCustomerId)
                                    select link.CrmCustomerId).ToListAsync(ct)).ToHashSet();
            foreach (var row in linked.Where(x => noContact.Contains(x.CrmCustomerId))) states[row.ExternalId] = FriendCandidateState.NoContact;

            var owners = await FriendInviteMergeLookup.MergedIntoAsync(db, customers, ct);
            var ownerIds = owners.Keys.ToList();
            var phones = await db.CrmCustomers.AsNoTracking().Where(x => customers.Contains(x.Id) && x.PhoneE164 != null)
                .Select(x => new { x.Id, x.PhoneE164 }).ToListAsync(ct);
            var numbers = phones.Select(x => x.PhoneE164!).Distinct().ToList();
            var byCustomer = await (from mark in db.FriendInviteMarks.AsNoTracking()
                                    join item in db.FriendInviteItems.AsNoTracking() on mark.ItemId equals item.Id into items
                                    from item in items.DefaultIfEmpty()
                                    where ownerIds.Contains(mark.CrmCustomerId) || numbers.Contains(mark.PhoneE164)
                                    select new { mark.CrmCustomerId, mark.PhoneE164, Status = item == null ? null : item.Status }).ToListAsync(ct);
            foreach (var mark in byCustomer)
            {
                var people = owners.GetValueOrDefault(mark.CrmCustomerId, []).Concat(phones.Where(x => x.PhoneE164 == mark.PhoneE164).Select(x => x.Id)).ToHashSet();
                foreach (var row in linked.Where(x => people.Contains(x.CrmCustomerId))) states.TryAdd(row.ExternalId, MarkState(mark.Status));
            }
        }

        var marks = await (from mark in db.FriendInviteMarks.AsNoTracking()
                           join item in db.FriendInviteItems.AsNoTracking() on mark.ItemId equals item.Id into items
                           from item in items.DefaultIfEmpty()
                           where mark.SocialChannelId == channelId && mark.PeerId != null && peers.Contains(mark.PeerId)
                           select new { PeerId = mark.PeerId!, Status = item == null ? null : item.Status }).ToListAsync(ct);
        var memberMarks = await (from mark in db.FriendInviteMemberMarks.AsNoTracking()
                                 join item in db.FriendInviteItems.AsNoTracking() on mark.ItemId equals item.Id into items
                                 from item in items.DefaultIfEmpty()
                                 where mark.SocialChannelId == channelId && peers.Contains(mark.PeerId)
                                 select new { mark.PeerId, Status = item == null ? null : item.Status }).ToListAsync(ct);
        foreach (var mark in marks.Concat(memberMarks)) states.TryAdd(mark.PeerId, MarkState(mark.Status));

        var waiting = await (from item in db.FriendInviteItems.AsNoTracking()
                             join batch in db.FriendInviteBatches.AsNoTracking() on item.BatchId equals batch.Id
                             where item.SocialChannelId == channelId && item.PeerId != null && peers.Contains(item.PeerId)
                                 && Active.Contains(item.Status) && item.Id != exceptItem
                                 && (batch.Status == FriendBatchStatus.Running || batch.Status == FriendBatchStatus.Paused)
                             select item.PeerId!).ToListAsync(ct);
        foreach (var peer in waiting) states.TryAdd(peer, FriendCandidateState.InBatch);
        return states;
    }
}
