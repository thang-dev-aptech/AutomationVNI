using Backend.Modules.PageMessage;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public enum MessagingMode
{
    Live,
    Mock,
}

public interface IMessagingGateway
{
    SocialPlatform Platform { get; }
    MessagingMode Mode { get; }

    Task<SendPageMessageResult> SendTextAsync(
        Guid conversationId,
        SocialChannelModel channel,
        string recipientId,
        string text,
        CancellationToken ct);
}

public interface IMessagingModePolicy
{
    MessagingMode ModeFor(SocialChannelModel channel);
}

public sealed class LiveOnlyModePolicy : IMessagingModePolicy
{
    public MessagingMode ModeFor(SocialChannelModel channel) => MessagingMode.Live;
}
