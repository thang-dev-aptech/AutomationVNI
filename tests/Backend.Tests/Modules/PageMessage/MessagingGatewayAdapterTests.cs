using System.Net;
using System.Text;
using Backend.Modules.Crm.MockMessaging.Application;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.PageMessage;
using Backend.Shared.SocialPublish;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.PageMessage;

public sealed class MessagingGatewayAdapterTests
{
    [Fact]
    public async Task FacebookGateway_Graph190_ReturnsMalformedToken_AndOneHttpCall()
    {
        var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var provider = new FacebookPageMessagingProvider(
            http,
            Options.Create(new SocialPublishOptions()),
            NullLogger<FacebookPageMessagingProvider>.Instance);
        var gateway = new FacebookMessagingGateway(provider);

        var result = await gateway.SendTextAsync(
            Guid.NewGuid(),
            new SocialChannelModel
            {
                Platform = SocialPlatform.Facebook,
                ExternalPageId = "page-1",
                AccessToken = "bad-token",
            },
            "psid-1",
            "Xin chào",
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Malformed access token", result.ErrorMessage);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task MockGateway_ReturnsMockMessageId_WithoutHttp_AndQueuesOneReply()
    {
        var handler = new RecordingHandler();
        var conversationId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var mock = new CrmMockMessagingService(
            Options.Create(new CrmMockMessagingOptions
            {
                Enabled = true,
                AutoReply = true,
                ReplyDelaySeconds = 0,
            }),
            NullLogger<CrmMockMessagingService>.Instance);
        var gateway = new MockMessagingGateway(mock);

        var result = await gateway.SendTextAsync(
            conversationId,
            new SocialChannelModel { Platform = SocialPlatform.Facebook },
            "psid-1",
            "Xin chào",
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.StartsWith("mock_out_", result.MessageId);
        Assert.Equal(0, handler.Calls);
        Assert.True(mock.Reader.TryRead(out var job));
        Assert.Equal(conversationId, job.ConversationId);
        Assert.False(mock.Reader.TryRead(out _));
    }

    [Fact]
    public void CrmMockModePolicy_MockOnlyForUnconnectedFacebookWhenEnabled()
    {
        var on = new CrmMockModePolicy(Options.Create(new CrmMockMessagingOptions { Enabled = true }));
        var off = new CrmMockModePolicy(Options.Create(new CrmMockMessagingOptions { Enabled = false }));
        var connected = Guid.Parse("33333333-3333-3333-3333-333333333333");

        Assert.Equal(MessagingMode.Mock, on.ModeFor(Channel(SocialPlatform.Facebook, null)));
        Assert.Equal(MessagingMode.Live, on.ModeFor(Channel(SocialPlatform.Facebook, connected)));
        Assert.Equal(MessagingMode.Live, on.ModeFor(Channel(SocialPlatform.Threads, null)));
        Assert.Equal(MessagingMode.Live, off.ModeFor(Channel(SocialPlatform.Facebook, null)));
    }

    private static SocialChannelModel Channel(SocialPlatform platform, Guid? connectionId) => new()
    {
        Platform = platform,
        SocialConnectionId = connectionId,
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":{"message":"Malformed access token","type":"OAuthException","code":190}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }
}
