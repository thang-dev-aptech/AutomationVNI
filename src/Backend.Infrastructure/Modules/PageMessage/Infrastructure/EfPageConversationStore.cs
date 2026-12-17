using Backend.Data;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed class EfPageConversationStore(AppDbContext db, IUserContext userContext, UsersService usersService,
    IZaloReplyStateReader? replyState = null) : IPageConversationStore
{
    public async Task<PageConversationModel> GetConversationOrThrowAsync(Guid id, CancellationToken ct)
        => await db.PageConversations.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Hội thoại không tồn tại");

    public async Task<SocialChannelModel> GetChannelOrThrowAsync(Guid id, CancellationToken ct)
        => await db.SocialChannels.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
           ?? throw new KeyNotFoundException("Facebook Page không tồn tại");

    public async Task<string> GetActiveUserDisplayNameAsync(Guid id, CancellationToken ct)
    {
        var user = await usersService.FindActiveByIdAsync(id, ct)
            ?? throw new InvalidOperationException("Người dùng không tồn tại hoặc đã bị khoá");
        return UsersService.ResolveDisplayName(user);
    }

    public async Task SaveChangesAsync(CancellationToken ct) => await db.SaveChangesAsync(ct);

    public async Task AddActionLogAsync(Guid id, MessageActionType action, string? payload, bool success, string? error, string? externalResultId, CancellationToken ct)
    {
        db.MessageActionLogs.Add(new MessageActionLogModel
        {
            Id = Guid.NewGuid(),
            PageConversationId = id,
            ActionType = action,
            ActorUserId = userContext.GetCurrentUserId(),
            ActorUserName = userContext.GetCurrentUserName(),
            PayloadJson = payload,
            Success = success,
            ErrorMessage = error,
            ExternalResultId = externalResultId,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public Task<PageConversationResponse?> GetAsync(Guid id, CancellationToken ct)
        => new EfPageConversationReadStore(db, replyState).GetAsync(id, ct);
}
