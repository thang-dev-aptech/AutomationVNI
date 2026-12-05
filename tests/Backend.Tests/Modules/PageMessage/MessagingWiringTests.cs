using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.Crm.MockMessaging;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Tests.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace Backend.Tests.Modules.PageMessage;

public sealed class MessagingWiringTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly RecordingHandler _http = new();

    public MessagingWiringTests()
    {
        _connection = SqliteTestDatabase.OpenInMemory();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Facebook_Connected_MockOn_UsesLiveAndCallsGraphOnce()
    {
        var convId = await SeedAsync(SocialPlatform.Facebook, connected: true, DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;
        await using var sp = Build(mockEnabled: true, registerMock: true);

        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(sp, convId));

        Assert.Equal(1, _http.Calls);
    }

    [Fact]
    public async Task Whitespace_LiveGatewayReceivesRawText_MockSendIsTrimmed()
    {
        const string raw = "  xin chào \n";
        var live = new RecordingGateway(SocialPlatform.Facebook, MessagingMode.Live);
        var liveConv = await SeedAsync(SocialPlatform.Facebook, connected: true, DateTime.UtcNow.AddHours(-1));
        await using (var liveHost = Build(
            mockEnabled: true,
            registerMock: true,
            after: services =>
            {
                services.RemoveAll<IMessagingGateway>();
                services.AddSingleton(live);
                services.AddSingleton<IMessagingGateway>(live);
            }))
        {
            await using var scope = liveHost.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(liveConv, new SendPageMessageRequest { Text = raw });
        }

        Assert.Equal(raw, live.LastText);

        var logs = new List<string>();
        var mockConv = await SeedAsync(SocialPlatform.Facebook, connected: false, DateTime.UtcNow.AddHours(-1));
        await using var mockHost = Build(
            mockEnabled: true,
            registerMock: true,
            after: services => services.AddSingleton<ILoggerProvider>(new ListLoggerProvider(logs)));
        await using (var scope = mockHost.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(mockConv, new SendPageMessageRequest { Text = raw });
        }

        var trimmed = raw.Trim();
        var written = string.Join('\n', logs);
        Assert.Contains($"({trimmed.Length} ký tự)", written);
        Assert.DoesNotContain($"({raw.Length} ký tự)", written);
    }

    [Fact]
    public async Task Facebook_Unconnected_MockOn_UsesMockWithoutGraph()
    {
        var convId = await SeedAsync(SocialPlatform.Facebook, connected: false, DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;
        await using var sp = Build(mockEnabled: true, registerMock: true);

        string? messageId;
        await using (var scope = sp.CreateAsyncScope())
        {
            (_, messageId) = await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(convId, new SendPageMessageRequest { Text = "Xin chào" });
        }

        Assert.StartsWith("mock_out_", messageId);
        Assert.Equal(0, _http.Calls);
    }

    [Fact]
    public async Task Facebook_Unconnected_MockOff_UsesLive()
    {
        var convId = await SeedAsync(SocialPlatform.Facebook, connected: false, DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;
        await using var sp = Build(mockEnabled: false, registerMock: true);

        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(sp, convId));

        Assert.Equal(1, _http.Calls);
    }

    [Fact]
    public async Task NonFacebook_MockOn_UsesRegisteredLiveAdapter_AndNotMock()
    {
        var convId = await SeedAsync(SocialPlatform.Threads, connected: false, DateTime.UtcNow.AddHours(-1));
        var adapter = new RecordingGateway(SocialPlatform.Threads, MessagingMode.Live);
        _http.Calls = 0;
        await using var sp = Build(
            mockEnabled: true,
            registerMock: true,
            after: services =>
            {
                services.AddSingleton(adapter);
                services.AddSingleton<IMessagingGateway>(adapter);
            });

        string? messageId;
        await using (var scope = sp.CreateAsyncScope())
        {
            (_, messageId) = await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(convId, new SendPageMessageRequest { Text = "Xin chào" });
        }

        Assert.Equal("live-threads", messageId);
        Assert.Equal(1, adapter.Calls);
        Assert.Equal(0, _http.Calls);
        Assert.False(sp.GetRequiredService<CrmMockMessagingService>().Reader.TryRead(out _));
    }

    [Fact]
    public async Task NonFacebook_WithoutAdapter_Throws_AndSendsNothing()
    {
        var convId = await SeedAsync(SocialPlatform.Threads, connected: false, DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;
        await using var sp = Build(mockEnabled: true, registerMock: true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(sp, convId));

        Assert.Contains(SocialPlatform.Threads.ToString(), ex.Message);
        Assert.Contains(MessagingMode.Live.ToString(), ex.Message);
        Assert.Equal(0, _http.Calls);
        Assert.False(sp.GetRequiredService<CrmMockMessagingService>().Reader.TryRead(out _));
        await using var db = new AppDbContext(_options);
        Assert.False(await db.PageMessages.AnyAsync(x => x.PageConversationId == convId && x.IsFromPage));
    }

    [Fact]
    public void AdapterRegistrationOrder_DoesNotChangeResolution()
    {
        var early = new RecordingGateway(SocialPlatform.Threads, MessagingMode.Live);
        var late = new RecordingGateway(SocialPlatform.Threads, MessagingMode.Live);
        var channel = new SocialChannelModel { Id = Guid.NewGuid(), Platform = SocialPlatform.Threads };

        using var before = Build(
            mockEnabled: true,
            registerMock: true,
            before: services =>
            {
                services.AddSingleton(early);
                services.AddSingleton<IMessagingGateway>(early);
            });
        using var after = Build(
            mockEnabled: true,
            registerMock: true,
            after: services =>
            {
                services.AddSingleton(late);
                services.AddSingleton<IMessagingGateway>(late);
            });

        using var beforeScope = before.CreateScope();
        using var afterScope = after.CreateScope();
        Assert.Same(early, beforeScope.ServiceProvider.GetRequiredService<MessagingGatewayResolver>().Resolve(channel));
        Assert.Same(late, afterScope.ServiceProvider.GetRequiredService<MessagingGatewayResolver>().Resolve(channel));
        Assert.Equal(MessagingMode.Live, early.Mode);
        Assert.Equal(MessagingMode.Live, late.Mode);
    }

    [Fact]
    public void DuplicatePlatformMode_FailsWhenResolvingResolver()
    {
        Exception? thrown = null;
        try
        {
            using var sp = Build(
                mockEnabled: true,
                registerMock: true,
                after: services => services.AddSingleton<IMessagingGateway>(
                    new RecordingGateway(SocialPlatform.Facebook, MessagingMode.Live)));
            using var scope = sp.CreateScope();
            scope.ServiceProvider.GetRequiredService<MessagingGatewayResolver>();
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        var message = thrown?.ToString() ?? "";
        Assert.Contains("Facebook", message);
        Assert.Contains("Live", message);
    }

    [Fact]
    public async Task Graph190_FailsWithoutEcho_AndLeavesMockQueueEmpty()
    {
        var convId = await SeedAsync(SocialPlatform.Facebook, connected: true, DateTime.UtcNow.AddHours(-1));
        _http.Calls = 0;
        await using var sp = Build(mockEnabled: true, registerMock: true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(sp, convId));

        Assert.Equal("Malformed access token", ex.Message);
        Assert.Equal(1, _http.Calls);
        Assert.False(sp.GetRequiredService<CrmMockMessagingService>().Reader.TryRead(out _));
        await using var db = new AppDbContext(_options);
        Assert.False(await db.PageMessages.AnyAsync(x => x.PageConversationId == convId && x.IsFromPage));
        var log = await db.MessageActionLogs.SingleAsync(x => x.PageConversationId == convId);
        Assert.Equal(MessageActionType.Reply, log.ActionType);
        Assert.False(log.Success);
    }

    [Fact]
    public void BothRegistrationOrders_ResolveOneCrmMockModePolicy()
    {
        using var forward = Build(mockEnabled: true, registerMock: true, pageMessagingFirst: true);
        using var reverse = Build(mockEnabled: true, registerMock: true, pageMessagingFirst: false);

        AssertSinglePolicy<CrmMockModePolicy>(forward);
        AssertSinglePolicy<CrmMockModePolicy>(reverse);
    }

    [Fact]
    public void PageMessagingAlone_ResolvesLiveOnlyModePolicy()
    {
        using var sp = Build(mockEnabled: false, registerMock: false);
        AssertSinglePolicy<LiveOnlyModePolicy>(sp);
    }

    private static void AssertSinglePolicy<TPolicy>(ServiceProvider sp)
        where TPolicy : class, IMessagingModePolicy
    {
        var policies = sp.GetServices<IMessagingModePolicy>().ToList();
        Assert.Single(policies);
        Assert.IsType<TPolicy>(policies[0]);
    }

    private ServiceProvider Build(
        bool mockEnabled,
        bool registerMock,
        bool pageMessagingFirst = true,
        Action<IServiceCollection>? before = null,
        Action<IServiceCollection>? after = null)
    {
        var services = new ServiceCollection();
        var options = _options;
        services.AddScoped(_ => new AppDbContext(options));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddLogging();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "admin"),
                    new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                    new Claim(ClaimTypes.Role, "Admin"),
                ], "test")),
            },
        });
        services.AddScoped<IUserContext, HttpUserContext>();
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<UsersService>();
        services.AddCrmAutoAssign();
        services.AddCrmCustomers();
        services.AddCrmMessagingAdapters();
        services.AddSingleton(Options.Create(new SocialPublishOptions
        {
            Facebook = new FacebookPublishOptions
            {
                GraphBaseUrl = "https://graph.facebook.com",
                GraphVersion = "v21.0",
            },
        }));
        before?.Invoke(services);
        var handler = _http;
        void Page() => services.AddPageMessaging(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
        void Mock()
        {
            services.AddSingleton(Options.Create(new CrmMockMessagingOptions
            {
                Enabled = mockEnabled,
                AutoReply = true,
                ReplyDelaySeconds = 0,
            }));
            services.AddCrmMockMessagingCore();
        }

        if (pageMessagingFirst)
        {
            Page();
            if (registerMock)
                Mock();
        }
        else
        {
            if (registerMock)
                Mock();
            Page();
        }

        after?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private async Task<Guid> SeedAsync(SocialPlatform platform, bool connected, DateTime lastCustomer)
    {
        await using var db = new AppDbContext(_options);
        var channelId = Guid.NewGuid();
        db.SocialChannels.Add(new SocialChannelModel
        {
            Id = channelId,
            PageName = "Trang demo",
            Platform = platform,
            ChannelType = SocialChannelType.Page,
            ExternalPageId = $"page-{channelId:N}",
            AccessToken = "EAAG-fake",
            IsActive = true,
            SocialConnectionId = connected ? Guid.NewGuid() : null,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        var convId = Guid.NewGuid();
        db.PageConversations.Add(new PageConversationModel
        {
            Id = convId,
            SocialChannelId = channelId,
            ExternalConversationId = $"t_{convId:N}",
            ParticipantExternalId = $"psid-{convId:N}",
            ParticipantName = "Khách demo",
            Snippet = "Cho em hỏi",
            LastMessageAt = lastCustomer,
            LastCustomerMessageAt = lastCustomer,
            InboxStatus = MessageInboxStatus.New,
            CreatedAt = lastCustomer,
            CreatedBy = "seed",
        });
        await db.SaveChangesAsync();
        return convId;
    }

    private static Task SendAsync(ServiceProvider sp, Guid convId)
    {
        var scope = sp.CreateAsyncScope();
        return SendAndDisposeAsync(scope, convId);
    }

    private static async Task SendAndDisposeAsync(AsyncServiceScope scope, Guid convId)
    {
        await using (scope)
        {
            await scope.ServiceProvider.GetRequiredService<PageMessageService>()
                .SendWithMessageIdAsync(convId, new SendPageMessageRequest { Text = "Xin chào" });
        }
    }

    private sealed class ListLoggerProvider(List<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(sink);
        public void Dispose() { }
    }

    private sealed class ListLogger(List<string> sink) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => sink.Add(formatter(state, exception));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class RecordingGateway(SocialPlatform platform, MessagingMode mode) : IMessagingGateway
    {
        public int Calls;
        public string? LastText;
        public SocialPlatform Platform { get; } = platform;
        public MessagingMode Mode { get; } = mode;

        public Task<SendPageMessageResult> SendTextAsync(
            Guid conversationId,
            SocialChannelModel channel,
            string recipientId,
            string text,
            CancellationToken ct)
        {
            Calls++;
            LastText = text;
            return Task.FromResult(new SendPageMessageResult
            {
                Success = true,
                MessageId = "live-threads",
                RecipientId = recipientId,
            });
        }
    }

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
