using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed partial class EfPageConversationReadStore
{
    /// <summary>Người đã nhắn trong nhóm Zalo cá nhân, mới nhất trước. Null khi hội thoại không phải nhóm của kênh Zalo cá nhân.</summary>
    public async Task<ZaloGroupMembersResponse?> GetZaloPersonalGroupMembersAsync(
        Guid id, ZaloGroupMembersRequest request, CancellationToken ct)
    {
        var isPersonalGroup = await db.PageConversations.AsNoTracking().AnyAsync(x => x.Id == id && !x.IsDeleted
            && x.ConversationKind == ZaloConversationKind.GmfGroup
            && db.SocialChannels.Any(c => c.Id == x.SocialChannelId && c.ChannelType == SocialChannelType.ZaloPersonal), ct);
        if (!isPersonalGroup) return null;

        // Cùng điều kiện "tin còn hiện" với GetAsync; gộp theo mã người gửi vì hai người có thể trùng tên.
        var senders = db.PageMessages.AsNoTracking()
            .Where(x => x.PageConversationId == id && !x.IsDeleted && !x.IsFromPage
                && x.SenderExternalId != null && x.SenderExternalId != "")
            .GroupBy(x => x.SenderExternalId!)
            .Select(g => new
            {
                UserId = g.Key,
                LastSeenAt = g.Max(x => x.SentAt ?? x.CreatedAt),
                // Tên mới nhất mà Zalo có gửi: tin mới nhưng thiếu tên không được làm mất tên đã biết.
                DisplayName = g.Where(x => x.SenderName != null && x.SenderName.Trim() != "")
                    .OrderByDescending(x => x.SentAt ?? x.CreatedAt).ThenByDescending(x => x.Id)
                    .Select(x => x.SenderName).FirstOrDefault()
            });

        var listed = await senders.CountAsync(ct);
        var matched = listed;
        var search = request.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            senders = senders.Where(x => x.DisplayName != null && EF.Functions.ILike(x.DisplayName, pattern, "\\"));
            matched = await senders.CountAsync(ct);
        }

        // Không chia trang: người vừa nhắn, vừa đổi tên hay tin vừa bị xoá làm lệch ranh giới trang và gây sót người.
        var take = Math.Clamp(request.Take, 1, int.MaxValue - 1);
        var rows = await senders.OrderByDescending(x => x.LastSeenAt).ThenBy(x => x.UserId)
            .Take(take + 1).ToListAsync(ct);
        // Tin mới có thể tới giữa câu đếm và câu này: số đếm không được trái với danh sách trả về.
        matched = rows.Count > take ? Math.Max(matched, rows.Count) : rows.Count;
        listed = string.IsNullOrEmpty(search) ? matched : Math.Max(listed, matched);
        return new ZaloGroupMembersResponse
        {
            Listed = listed, Matched = matched, HasMore = rows.Count > take,
            Members = rows.Take(take).Select(x => new ZaloGroupMemberResponse
                { UserId = x.UserId, DisplayName = x.DisplayName?.Trim(), LastSeenAt = x.LastSeenAt }).ToArray()
        };
    }
}
