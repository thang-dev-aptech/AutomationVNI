using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

internal static class ZaloOaSnippetFormatter
{
    internal sealed record Item(PageConversationModel Conversation, SocialPlatform? Platform, string? OaId, string? ChannelName, Action<string?> SetSnippet);

    public static async Task ApplyAsync(AppDbContext db, IEnumerable<Item> source, CancellationToken ct)
    {
        var groups = source.Where(x => x.Platform == SocialPlatform.Zalo && x.Conversation.ConversationKind == ZaloConversationKind.GmfGroup).ToList();
        if (groups.Count == 0) return;
        var ids = groups.Select(x => x.Conversation.Id).ToArray();
        var members = await db.ZaloOaGroupMembers.AsNoTracking()
            .Where(x => ids.Contains(x.PageConversationId) && !x.IsDeleted)
            .Select(x => new { x.PageConversationId, x.UserExternalId, x.DisplayName }).ToListAsync(ct);
        var byConversation = members.GroupBy(x => x.PageConversationId)
            .ToDictionary(x => x.Key, x => x.ToDictionary(m => m.UserExternalId, m => m.DisplayName));
        foreach (var item in groups)
        {
            var names = byConversation.GetValueOrDefault(item.Conversation.Id) ?? new Dictionary<string, string?>();
            item.SetSnippet(ZaloOaMentionFormatter.Format(item.Conversation.Snippet,
                item.Conversation.ParticipantExternalId, item.OaId, item.ChannelName, names));
        }
    }
}
