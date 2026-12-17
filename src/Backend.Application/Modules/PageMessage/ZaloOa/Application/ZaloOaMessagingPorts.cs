namespace Backend.Modules.PageMessage.ZaloOa.Application;

public enum ZaloOaSendDisposition { Sent, Failed, Uncertain }
public sealed record ZaloOaSendResult(ZaloOaSendDisposition Disposition, string Code, string Message,
    string? MessageId = null, int? ProviderError = null);
public sealed record ZaloOaGroupPermission(bool Allowed, string Code, string Message);

public interface IZaloOaMessagingClient
{
    Task<ZaloOaGroupPermission> CheckGroupAsync(string accessToken, string groupId, CancellationToken ct);
    Task<ZaloOaSendResult> SendAsync(string accessToken, string recipientId, string text, bool group, CancellationToken ct, string? quoteMessageId = null);
}

public interface IZaloOaManualGateway
{
    Task<ZaloOaSendResult> SendManualAsync(Guid channelId, string recipientId, string text, bool group, CancellationToken ct, string? quoteMessageId = null);
}
