using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.FriendInvites.Infrastructure;

internal static class FriendInviteMergeLookup
{
    /// <summary>Mã hồ sơ (kể cả đã gộp, theo hết chuỗi) → các khách đang hỏi mà nó thuộc về.</summary>
    public static async Task<Dictionary<Guid, HashSet<Guid>>> MergedIntoAsync(AppDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var owners = ids.ToDictionary(id => id, id => new HashSet<Guid> { id });
        var frontier = ids;
        while (frontier.Count > 0)
        {
            var links = await db.CrmCustomerMergeRecords.AsNoTracking()
                .Where(x => !x.IsDeleted && !x.IsUndone && frontier.Contains(x.KeptCustomerId))
                .Select(x => new { x.KeptCustomerId, x.MergedCustomerId }).ToListAsync(ct);
            var next = new HashSet<Guid>();
            foreach (var link in links)
            {
                if (!owners.TryGetValue(link.MergedCustomerId, out var set)) owners[link.MergedCustomerId] = set = [];
                var before = set.Count;
                set.UnionWith(owners[link.KeptCustomerId]);
                if (set.Count > before) next.Add(link.MergedCustomerId);
            }
            frontier = next.ToList();
        }
        return owners;
    }

}
