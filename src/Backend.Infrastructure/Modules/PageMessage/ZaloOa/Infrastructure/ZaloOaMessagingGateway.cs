using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaMessagingGateway(IZaloOaOAuthService oauth, IZaloOaMessagingClient client)
    : IZaloOaManualGateway
{
    public async Task<ZaloOaSendResult> SendManualAsync(Guid channelId, string recipientId, string text, bool group, CancellationToken ct, string? quoteMessageId = null)
    {
        if (group && quoteMessageId is not null)
            return new(ZaloOaSendDisposition.Failed, "ReplyTargetInvalid", "Tin được trả lời không còn hợp lệ.");
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > 2000)
            return new(ZaloOaSendDisposition.Failed, "InvalidText", "Nội dung phải có từ 1 đến 2.000 ký tự.");
        var token = await oauth.GetUsableAccessTokenAsync(channelId, ct);
        if (string.IsNullOrWhiteSpace(token))
            return new(ZaloOaSendDisposition.Failed, "ReconnectRequired", "OA cần kết nối lại.");
        if (group)
        {
            var permission = await client.CheckGroupAsync(token, recipientId, ct);
            if (!permission.Allowed)
            {
                if (permission.Code == "AccessTokenInvalid")
                    try { await oauth.MarkAccessTokenRejectedAsync(channelId, token, ct); } catch (Exception) { }
                return new(ZaloOaSendDisposition.Failed, permission.Code, permission.Message);
            }
        }
        var result = await client.SendAsync(token, recipientId, text.Trim(), group, ct, quoteMessageId);
        if (result.ProviderError is -216 or -220)
            try { await oauth.MarkAccessTokenRejectedAsync(channelId, token, ct); } catch (Exception) { }
        return result;
    }
}
