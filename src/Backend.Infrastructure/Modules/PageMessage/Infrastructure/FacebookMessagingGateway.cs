using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.PageMessage;

namespace Backend.Modules.PageMessage.Infrastructure;

public sealed class FacebookMessagingGateway(IFacebookPageMessagingProvider provider) : IMessagingGateway
{
    public SocialPlatform Platform => SocialPlatform.Facebook;
    public MessagingMode Mode => MessagingMode.Live;

    public Task<SendPageMessageResult> SendTextAsync(
        Guid conversationId,
        SocialChannelModel channel,
        string recipientId,
        string text,
        CancellationToken ct) =>
        provider.SendTextAsync(channel.ExternalPageId, channel.AccessToken, recipientId, text, ct);
}
