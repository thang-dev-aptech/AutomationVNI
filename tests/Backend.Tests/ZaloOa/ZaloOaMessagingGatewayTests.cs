using System.Net;
using System.Net.Sockets;
using System.Text;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed class ZaloOaMessagingGatewayTests
{
    [Theory]
    [InlineData(false, "/v3.0/oa/message/cs", "user_id")]
    [InlineData(true, "/v3.0/oa/group/message", "group_id")]
    public async Task SendsCorrectRequestAndReadsMessageId(bool group, string path, string field)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("{\"error\":\"0\",\"data\":{\"message_id\":\"mid\"}}") });
        var client = new ZaloOaMessagingClient(new HttpClient(handler));
        var result = await client.SendAsync("token", "recipient", " hello ", group, default);
        Assert.Equal(ZaloOaSendDisposition.Sent, result.Disposition);
        Assert.Equal("mid", result.MessageId);
        Assert.Equal(path, handler.Path);
        Assert.Contains($"\"{field}\":\"recipient\"", handler.Body);
        Assert.Contains("\"text\":\"hello\"", handler.Body);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("-230", "ReplyWindowClosed")]
    [InlineData("-232", "ReplyWindowClosed")]
    [InlineData("-216", "AccessTokenInvalid")]
    [InlineData("-220", "AccessTokenInvalid")]
    [InlineData("-32", "RateLimited")]
    [InlineData("-211", "QuotaExceeded")]
    [InlineData("-218", "QuotaExceeded")]
    [InlineData("-213", "RecipientUnavailable")]
    [InlineData("-217", "RecipientUnavailable")]
    [InlineData("-227", "RecipientUnavailable")]
    [InlineData("-244", "RecipientUnavailable")]
    [InlineData("-223", "PermissionDenied")]
    [InlineData("-221", "PermissionDenied")]
    [InlineData("-224", "PermissionDenied")]
    [InlineData("-235", "PermissionDenied")]
    [InlineData("-209", "PermissionDenied")]
    [InlineData("-212", "PermissionDenied")]
    [InlineData("-320", "PaymentUnavailable")]
    [InlineData("-321", "PaymentUnavailable")]
    [InlineData("-237", "GroupExpired")]
    [InlineData("-403", "GroupNotOwned")]
    [InlineData("-234", "NightRestriction")]
    [InlineData("-201", "InvalidContent")]
    [InlineData("-210", "InvalidContent")]
    [InlineData("-999", "ProviderRejected")]
    public async Task MapsProviderErrorsWithoutLeakingMessage(string code, string expected)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent($"{{\"error\":\"{code}\",\"message\":\"private provider text\"}}") });
        var result = await new ZaloOaMessagingClient(new HttpClient(handler)).SendAsync("token", "uid", "text", false, default);
        Assert.Equal(ZaloOaSendDisposition.Failed, result.Disposition);
        Assert.Equal(expected, result.Code);
        Assert.DoesNotContain("private provider text", result.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "bad json")]
    [InlineData(HttpStatusCode.OK, "{\"error\":0,\"data\":{}}")]
    public async Task AmbiguousResponsesAreUncertain(HttpStatusCode status, string body)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(status) { Content = new StringContent(body) });
        var result = await new ZaloOaMessagingClient(new HttpClient(handler)).SendAsync("token", "uid", "text", false, default);
        Assert.Equal(ZaloOaSendDisposition.Uncertain, result.Disposition);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(0, ZaloOaSendDisposition.Uncertain)]
    [InlineData(1, ZaloOaSendDisposition.Uncertain)]
    [InlineData(2, ZaloOaSendDisposition.Failed)]
    [InlineData(3, ZaloOaSendDisposition.Failed)]
    public async Task TransportFailuresAreClassifiedConservatively(int kind, ZaloOaSendDisposition expected)
    {
        var handler = new RecordingHandler(_ => throw kind switch
        {
            0 => new TaskCanceledException(),
            1 => new HttpRequestException("connection lost after request"),
            2 => new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)),
            _ => new HttpRequestException(HttpRequestError.NameResolutionError, "dns")
        });
        var result = await new ZaloOaMessagingClient(new HttpClient(handler)).SendAsync("token", "uid", "text", false, default);
        Assert.Equal(expected, result.Disposition);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GroupPermissionRequiresMatchingEnabledGroup()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("{\"error\":0,\"data\":{\"group_info\":{\"group_id\":\"group\",\"status\":\"enabled\"}}}") });
        var client = new ZaloOaMessagingClient(new HttpClient(handler));
        Assert.True((await client.CheckGroupAsync("token", "group", default)).Allowed);
        Assert.False((await client.CheckGroupAsync("token", "other", default)).Allowed);
    }

    [Fact]
    public async Task MissingTokenAndDisabledGroupNeverCallSend()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("{\"error\":0,\"data\":{\"group_info\":{\"group_id\":\"group\",\"status\":\"disabled\"}}}") });
        var oauth = new FakeOAuth();
        var gateway = new ZaloOaMessagingGateway(oauth, new ZaloOaMessagingClient(new HttpClient(handler)));
        var noToken = await gateway.SendManualAsync(Guid.NewGuid(), "uid", "hello", false, default);
        Assert.Equal("ReconnectRequired", noToken.Code);
        Assert.Equal(0, handler.Calls);
        oauth.Token = "token";
        var group = await gateway.SendManualAsync(Guid.NewGuid(), "group", "hello", true, default);
        Assert.Equal("GroupUnavailable", group.Code);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("/v3.0/oa/group/getgroup", handler.Path);
    }

    [Fact]
    public async Task TokenRejectionMarksOnlyTheTokenUsedForThisCall()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("{\"error\":-216,\"message\":\"secret provider detail\"}") });
        var oauth = new FakeOAuth { Token = "token-used" };
        var gateway = new ZaloOaMessagingGateway(oauth, new ZaloOaMessagingClient(new HttpClient(handler)));
        var channel = Guid.NewGuid();
        var result = await gateway.SendManualAsync(channel, "uid", "hello", false, default);
        Assert.Equal("AccessTokenInvalid", result.Code);
        Assert.Equal((channel, "token-used"), oauth.Rejected);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("{\"error\":-403}")]
    [InlineData("{\"error\":-237}")]
    [InlineData("{\"error\":0,\"data\":{\"group_info\":{\"group_id\":\"other\",\"status\":\"enabled\"}}}")]
    [InlineData("{\"error\":0,\"data\":{\"group_info\":{\"group_id\":\"group\",\"status\":\"disabled\"}}}")]
    public async Task InvalidGroupNeverSends(string body)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        var gateway = new ZaloOaMessagingGateway(new FakeOAuth { Token = "token" }, new ZaloOaMessagingClient(new HttpClient(handler)));
        var result = await gateway.SendManualAsync(Guid.NewGuid(), "group", "text", true, default);
        Assert.Equal(ZaloOaSendDisposition.Failed, result.Disposition);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("/v3.0/oa/group/getgroup", handler.Path);
    }

    [Fact]
    public async Task GroupServerErrorNeverSends()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") });
        var gateway = new ZaloOaMessagingGateway(new FakeOAuth { Token = "token" }, new ZaloOaMessagingClient(new HttpClient(handler)));
        Assert.Equal(ZaloOaSendDisposition.Failed, (await gateway.SendManualAsync(Guid.NewGuid(), "group", "text", true, default)).Disposition);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void ManualGatewayIsNotGenericMessagingGateway()
        => Assert.False(typeof(Backend.Modules.PageMessage.Application.IMessagingGateway).IsAssignableFrom(typeof(ZaloOaMessagingGateway)));

    private sealed class FakeOAuth : IZaloOaOAuthService
    {
        public string? Token { get; set; }
        public (Guid, string)? Rejected { get; private set; }
        public bool IsAvailable => true;
        public Task<string?> GetUsableAccessTokenAsync(Guid channelId, CancellationToken ct) => Task.FromResult(Token);
        public Task MarkAccessTokenRejectedAsync(Guid channelId, string accessToken, CancellationToken ct)
        {
            Rejected = (channelId, accessToken);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<ZaloOaStatusDto>> GetStatusesAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ZaloOaConnectUrlDto?> BeginConnectAsync(Guid adminUserId, Guid? reconnectChannelId, string browserBinding, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> CompleteCallbackAsync(string? code, string? state, string? oaId, string? browserBinding, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> DisconnectAsync(Guid channelId, CancellationToken ct) => throw new NotImplementedException();
        public Task RefreshDueTokensAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task CleanupStatesAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Path { get; private set; }
        public string Body { get; private set; } = string.Empty;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Path = request.RequestUri!.AbsolutePath;
            if (request.Content is not null) Body = await request.Content.ReadAsStringAsync(cancellationToken);
            return reply(request);
        }
    }
}
