using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.Extensions.Options;

namespace Backend.Modules.Crm.MockMessaging;

public sealed class MockMessagingGateway(CrmMockMessagingService mock) : IMessagingGateway
{
    public SocialPlatform Platform => SocialPlatform.Facebook;
    public MessagingMode Mode => MessagingMode.Mock;

    public Task<SendPageMessageResult> SendTextAsync(
        Guid conversationId,
        SocialChannelModel channel,
        string recipientId,
        string text,
        CancellationToken ct) =>
        Task.FromResult(mock.FakeSend(conversationId, recipientId, text.Trim()));
}

public sealed class CrmMockModePolicy(IOptions<CrmMockMessagingOptions> options) : IMessagingModePolicy
{
    public MessagingMode ModeFor(SocialChannelModel channel) =>
        options.Value.Enabled
        && channel.Platform == SocialPlatform.Facebook
        && channel.SocialConnectionId is null
            ? MessagingMode.Mock
            : MessagingMode.Live;
}
