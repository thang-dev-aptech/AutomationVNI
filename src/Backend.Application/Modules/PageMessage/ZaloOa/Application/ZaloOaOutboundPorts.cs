using System.Security.Cryptography;
using System.Text;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage;

namespace Backend.Modules.PageMessage.ZaloOa.Application;

public enum ZaloOaOutboundClaimKind { Claimed, Existing, ContentMismatch, ConversationBlocked, UncertainAlreadyResolved }

public sealed record ZaloOaOutboundClaim(ZaloOaOutboundClaimKind Kind, ZaloOaOutboundAttemptModel? Attempt);

public static class ZaloOaOutboundContentHash
{
    public static string Compute(Guid conversationId, string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{conversationId}\n{content.Trim()}"))).ToLowerInvariant();
}

public interface IZaloOaOutboundStore
{
    Task<ZaloOaOutboundAttemptModel?> FindRequestAsync(Guid conversationId, Guid requestId, CancellationToken ct);
    Task<PageMessageModel?> FindReplyTargetAsync(Guid conversationId, Guid messageId, CancellationToken ct);
    Task<ZaloOaOutboundAttemptModel?> FindOpenAsync(Guid conversationId, CancellationToken ct);
    Task<ZaloOaOutboundClaim> ClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, DateTime now, CancellationToken ct);
    Task<ZaloOaOutboundClaim> ClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, string? quotedExternalMessageId, DateTime now, CancellationToken ct);
    Task<bool> ReconcileAsync(Guid id, DateTime now, CancellationToken ct);
    Task<bool> SettleByEchoAsync(Guid conversationId, string messageId, string contentHash, DateTime occurredAt, DateTime now, CancellationToken ct);
    Task<int> ExpireSendingAsync(DateTime cutoff, CancellationToken ct);
    Task<ZaloOaOutboundClaim> ConfirmAndClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, Guid confirmedByUserId, Guid expectedUncertainAttemptId, DateTime now, CancellationToken ct);
    Task<ZaloOaOutboundClaim> ConfirmAndClaimAsync(Guid conversationId, Guid channelId, Guid? clientRequestId,
        string contentHash, string encryptedContent, Guid confirmedByUserId, Guid expectedUncertainAttemptId, string? quotedExternalMessageId, DateTime now, CancellationToken ct);
    Task SetSenderAsync(Guid id, Guid? userId, string? userName, CancellationToken ct);
    Task RecordSuccessLogAsync(Guid id, DateTime now, CancellationToken ct);
    Task<bool> MarkRecordedAsync(Guid id, DateTime now, CancellationToken ct);
    Task<int> CleanupAsync(DateTime now, CancellationToken ct);
    Task<bool> FinishAsync(Guid id, ZaloOaOutboundStatus status, string? providerMessageId,
        string? resultCode, DateTime now, CancellationToken ct);
}
