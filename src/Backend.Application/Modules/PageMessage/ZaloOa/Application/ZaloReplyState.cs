using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.ZaloOa.Application;

public sealed record ZaloReplyView(ReplyPolicyResponse Policy, bool CanReply, bool IsReplyWindowOpen, DateTime? ReplyWindowClosesAt);

/// <summary>
/// Batch read of the reply state shown to the UI. Implementations never call the network and never write.
/// </summary>
public interface IZaloReplyStateReader
{
    Task<IReadOnlyDictionary<Guid, ZaloReplyView>> ReadAsync(
        IReadOnlyCollection<PageConversationModel> zaloConversations, CancellationToken ct);
}

public sealed class DisabledZaloReplyStateReader : IZaloReplyStateReader
{
    public Task<IReadOnlyDictionary<Guid, ZaloReplyView>> ReadAsync(
        IReadOnlyCollection<PageConversationModel> zaloConversations, CancellationToken ct)
    {
        var result = new Dictionary<Guid, ZaloReplyView>();
        foreach (var conversation in zaloConversations)
        {
            var policy = new ReplyPolicyResponse { State = "Blocked", ReasonCode = "ZaloOaDisabled" };
            result[conversation.Id] = new ZaloReplyView(policy, false, false, null);
        }
        return Task.FromResult<IReadOnlyDictionary<Guid, ZaloReplyView>>(result);
    }
}

public static class ZaloReplyStateApplier
{
    /// <summary>Adds the Zalo state to responses. Pages without a Zalo row run no Zalo query at all.</summary>
    public static async Task ApplyAsync(IZaloReplyStateReader? reader,
        IEnumerable<(PageConversationModel Entity, PageConversationResponse Response, SocialPlatform? Platform)> rows,
        CancellationToken ct)
    {
        var zalo = rows.Where(x => x.Platform == SocialPlatform.Zalo).ToList();
        if (reader is null || zalo.Count == 0) return;
        var views = await reader.ReadAsync(zalo.Select(x => x.Entity).ToList(), ct);
        foreach (var row in zalo)
        {
            if (!views.TryGetValue(row.Entity.Id, out var view)) continue;
            row.Response.ReplyPolicy = view.Policy;
            row.Response.CanReply = view.CanReply;
            row.Response.IsReplyWindowOpen = view.IsReplyWindowOpen;
            row.Response.ReplyWindowClosesAt = view.ReplyWindowClosesAt;
        }
    }
}
