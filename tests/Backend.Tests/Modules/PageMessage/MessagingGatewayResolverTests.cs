using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Xunit;

namespace Backend.Tests.Modules.PageMessage;

public sealed class MessagingGatewayResolverTests
{
    private static readonly Guid ChannelId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void MockPolicy_SelectsMockGateway_LivePolicy_SelectsLiveGateway()
    {
        var live = new FakeGateway(SocialPlatform.Facebook, MessagingMode.Live);
        var mock = new FakeGateway(SocialPlatform.Facebook, MessagingMode.Mock);
        var channel = Channel(SocialPlatform.Facebook);

        var mockResolver = new MessagingGatewayResolver([live, mock], new FixedPolicy(MessagingMode.Mock));
        Assert.Same(mock, mockResolver.Resolve(channel));

        var liveResolver = new MessagingGatewayResolver([live, mock], new FixedPolicy(MessagingMode.Live));
        Assert.Same(live, liveResolver.Resolve(channel));
    }

    [Fact]
    public void ThreadsLive_ReturnsRegisteredThreadsGateway()
    {
        var threads = new FakeGateway(SocialPlatform.Threads, MessagingMode.Live);
        var resolver = new MessagingGatewayResolver([threads], new FixedPolicy(MessagingMode.Live));

        Assert.Same(threads, resolver.Resolve(Channel(SocialPlatform.Threads)));
    }

    [Fact]
    public void MissingThreadsGateway_NamesPlatformAndMode()
    {
        var resolver = new MessagingGatewayResolver([], new FixedPolicy(MessagingMode.Live));
        var channel = Channel(SocialPlatform.Threads);

        var ex = Assert.Throws<InvalidOperationException>(() => resolver.Resolve(channel));

        Assert.Contains(channel.Id.ToString(), ex.Message);
        Assert.Contains(SocialPlatform.Threads.ToString(), ex.Message);
        Assert.Contains(MessagingMode.Live.ToString(), ex.Message);
    }

    [Fact]
    public void RegistrationOrder_DoesNotChangeResolution_DuplicateKey_Throws()
    {
        var live = new FakeGateway(SocialPlatform.Facebook, MessagingMode.Live);
        var mock = new FakeGateway(SocialPlatform.Facebook, MessagingMode.Mock);
        var channel = Channel(SocialPlatform.Facebook);

        var forwardMock = new MessagingGatewayResolver([live, mock], new FixedPolicy(MessagingMode.Mock));
        var reverseMock = new MessagingGatewayResolver([mock, live], new FixedPolicy(MessagingMode.Mock));
        Assert.Same(mock, forwardMock.Resolve(channel));
        Assert.Same(mock, reverseMock.Resolve(channel));

        var forwardLive = new MessagingGatewayResolver([live, mock], new FixedPolicy(MessagingMode.Live));
        var reverseLive = new MessagingGatewayResolver([mock, live], new FixedPolicy(MessagingMode.Live));
        Assert.Same(live, forwardLive.Resolve(channel));
        Assert.Same(live, reverseLive.Resolve(channel));

        var threads = new FakeGateway(SocialPlatform.Threads, MessagingMode.Live);
        var forwardThreads = new MessagingGatewayResolver([threads], new LiveOnlyModePolicy());
        var reverseThreads = new MessagingGatewayResolver([threads], new LiveOnlyModePolicy());
        var threadsChannel = Channel(SocialPlatform.Threads);
        Assert.Same(threads, forwardThreads.Resolve(threadsChannel));
        Assert.Same(threads, reverseThreads.Resolve(threadsChannel));
        Assert.Equal(MessagingMode.Live, new LiveOnlyModePolicy().ModeFor(threadsChannel));

        var duplicate = new FakeGateway(SocialPlatform.Facebook, MessagingMode.Live);
        Assert.Throws<InvalidOperationException>(() =>
            new MessagingGatewayResolver([live, duplicate], new LiveOnlyModePolicy()));
    }

    private static SocialChannelModel Channel(SocialPlatform platform) => new()
    {
        Id = ChannelId,
        Platform = platform,
    };

    private sealed class FixedPolicy(MessagingMode mode) : IMessagingModePolicy
    {
        public MessagingMode ModeFor(SocialChannelModel channel) => mode;
    }

    private sealed class FakeGateway(SocialPlatform platform, MessagingMode mode) : IMessagingGateway
    {
        public SocialPlatform Platform { get; } = platform;
        public MessagingMode Mode { get; } = mode;

        public Task<SendPageMessageResult> SendTextAsync(
            Guid conversationId,
            SocialChannelModel channel,
            string recipientId,
            string text,
            CancellationToken ct) =>
            Task.FromResult(new SendPageMessageResult { Success = true });
    }
}
