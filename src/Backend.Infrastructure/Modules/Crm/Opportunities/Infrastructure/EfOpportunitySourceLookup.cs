using Backend.Data;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialComment;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Opportunities.Infrastructure;

public class EfOpportunitySourceLookup(AppDbContext db) : IOpportunitySourceLookup
{
    public async Task<OpportunitySource> FindAsync(string kind, Guid id, CancellationToken ct = default)
    {
        if (kind == "message")
        {
            var conv = await db.PageConversations
                .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
                ?? throw new KeyNotFoundException("Hội thoại không tồn tại");
            var channel = await db.SocialChannels
                .FirstOrDefaultAsync(x => x.Id == conv.SocialChannelId, ct)
                ?? throw new KeyNotFoundException("Kênh không tồn tại");
            if (conv.ConversationKind == ZaloConversationKind.GmfGroup)
                throw new InvalidOperationException("Không thể tạo cơ hội từ hội thoại nhóm vì không có khách hàng cá nhân");
            if (string.IsNullOrWhiteSpace(conv.ParticipantExternalId))
                throw new InvalidOperationException("Hội thoại thiếu ParticipantExternalId");

            return new OpportunitySource(
                channel.Platform,
                channel.Id,
                conv.ParticipantExternalId.Trim(),
                conv.ParticipantName,
                conv.ParticipantAvatarUrl,
                conv.Id,
                null,
                CrmOpportunitySource.Message,
                conv.AssignedUserId);
        }

        var comment = await db.SocialComments
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Bình luận không tồn tại");
        var root = comment;
        while (root.ParentCommentId.HasValue)
        {
            var parent = await db.SocialComments
                .FirstOrDefaultAsync(x => x.Id == root.ParentCommentId.Value && !x.IsDeleted, ct);
            if (parent is null) break;
            root = parent;
        }

        var commentChannel = await db.SocialChannels
            .FirstOrDefaultAsync(x => x.Id == root.SocialChannelId, ct)
            ?? throw new KeyNotFoundException("Kênh không tồn tại");
        if (string.IsNullOrWhiteSpace(root.AuthorExternalId))
            throw new InvalidOperationException("Bình luận thiếu AuthorExternalId");

        return new OpportunitySource(
            commentChannel.Platform,
            commentChannel.Id,
            root.AuthorExternalId.Trim(),
            root.AuthorName ?? root.AuthorUsername,
            null,
            null,
            root.Id,
            CrmOpportunitySource.Comment,
            root.AssignedUserId ?? comment.AssignedUserId);
    }
}
