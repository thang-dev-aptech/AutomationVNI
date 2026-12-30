using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Backend.Data;
using Backend.Modules.SocialChannel.Infrastructure;
using Backend.Modules.SocialConnection.Application;
using Backend.Modules.SocialConnection.Infrastructure;
using Backend.Shared.Meta;
using Backend.Tests.Infrastructure;
using Backend.Tests.Modules.MediaFolder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using ChannelRepository = Backend.Modules.SocialChannel.Application.SocialChannelRepository;

namespace Backend.Tests.Modules.SocialChannel;

/// <summary>Đăng nhập Facebook xong thì Page phải được đăng ký nhận bình luận và tin nhắn ngay.</summary>
public sealed class FacebookPageAutoSubscribeTests : IDisposable
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private readonly AppDbContext _db;
    private readonly GraphHandler _graph = new();
    private readonly CapturingLogger _log = new();

    public FacebookPageAutoSubscribeTests() => _db = new AppDbContext(_database.Options);

    public void Dispose()
    {
        _db.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task Login_SubscribesEverySavedPage_WithItsOwnToken()
    {
        var result = await SyncAsync(Page("p1", "token-1"), Page("p2", "token-2"), Page("p3", null));

        Assert.Equal((2, 1, 0), (result.FacebookPagesSynced, result.PagesMissingToken, result.PagesNotSubscribed));
        Assert.Equal(["p1", "p2"], _graph.Calls.Keys.Order());
        Assert.Equal(2, _graph.Requests.Count);
        Assert.Equal("token-2", _graph.Calls["p2"]["access_token"]);
        var fields = _graph.Calls["p1"]["subscribed_fields"].Split(',');
        Assert.Contains("feed", fields);
        Assert.Contains("messages", fields);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":{\"code\":200,\"message\":\"noi-dung-rieng\"}}")]
    [InlineData(HttpStatusCode.OK, "{\"success\":false}")]
    [InlineData(HttpStatusCode.BadGateway, "<html>noi-dung-rieng</html>")]
    [InlineData(null, "")]
    public async Task OnePageFailing_IsCounted_AndDoesNotBreakTheLoginOrOtherPages(HttpStatusCode? status, string body)
    {
        _graph.Failures["p1"] = (status, body);
        var result = await SyncAsync(Page("p1", "token-1"), Page("p2", "token-2"));

        Assert.Equal((2, 1), (result.FacebookPagesSynced, result.PagesNotSubscribed));
        Assert.Equal(["p1", "p2"], _graph.Calls.Keys.Order());
        Assert.Equal(2, await _db.SocialChannels.CountAsync(x => x.IsActive && !x.IsDeleted));
        var line = Assert.Single(_log.Lines);
        Assert.Contains("p1", line);
        Assert.DoesNotContain("token-1", line);
        Assert.DoesNotContain("noi-dung-rieng", line);
    }

    [Fact]
    public async Task SuccessSentAsText_IsAccepted()
    {
        _graph.Failures["p1"] = (HttpStatusCode.OK, "{\"success\":\"true\"}");
        Assert.Equal(0, (await SyncAsync(Page("p1", "token-1"))).PagesNotSubscribed);
    }

    private static MetaPageAccountDto Page(string id, string? token) => new() { Id = id, Name = "Trang " + id, AccessToken = token };

    private Task<MetaOAuthCallbackResult> SyncAsync(params MetaPageAccountDto[] pages)
    {
        var user = new TestUserContext();
        var channels = new ChannelRepository(new EfSocialChannelStore(_db), new EfChannelConnectionDirectory(_db), user);
        var service = new MetaPageSyncService(channels, new SocialConnectionRepository(new EfSocialConnectionStore(_db), user, channels),
            new FacebookPageWebhookSubscriber(new Factory(_graph), Options.Create(new MetaOAuthOptions()), _log));
        return service.SyncAsync(new MetaUserProfileDto { Id = "u1", Name = "Lan" }, pages, [], "pages_messaging", null, "test");
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class GraphHandler : HttpMessageHandler
    {
        public ConcurrentDictionary<string, Dictionary<string, string>> Calls { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();
        public Dictionary<string, (HttpStatusCode? Status, string Body)> Failures { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            Assert.Equal((HttpMethod.Post, "subscribed_apps", ""), (request.Method, path[2], request.RequestUri.Query));
            Requests.Enqueue(path[1]);
            Calls[path[1]] = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(x => x.Split('='))
                .ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
            var (status, body) = Failures.GetValueOrDefault(path[1], (HttpStatusCode.OK, "{\"success\":true}"));
            if (status is null) throw new HttpRequestException("simulated");
            return new HttpResponseMessage(status.Value) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class CapturingLogger : ILogger<FacebookPageWebhookSubscriber>
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Enqueue(formatter(state, exception) + exception);
    }
}
