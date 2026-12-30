using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.Auth;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Cả ứng dụng thật (Program: DI, JWT, thẻ máy) trên cơ sở dữ liệu và đồng hồ của <see cref="SendRig"/>.</summary>
internal sealed class SendApp : IAsyncDisposable
{
    public const string Base = "/api/zalo-personal/send";
    private readonly Factory factory;
    private readonly DirectoryInfo root;
    private readonly Dictionary<string, string> tokens = [];

    private SendApp(SendRig rig, Factory factory, DirectoryInfo root) => (Rig, this.factory, this.root) = (rig, factory, root);

    public SendRig Rig { get; }
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => factory.Services;
    public ConcurrentQueue<string> Logs => factory.Logs;
    /// <summary>Đếm yêu cầu đã chạy xong cả chuỗi middleware ở máy chủ (kể cả ghi ApiLog).</summary>
    public SemaphoreSlim Ended(HttpMethod method, string path) => factory.Ended(method.Method, path);

    public string Admin => tokens["Admin"];
    public string Minh => tokens["ContentManager"];
    public string Ha => tokens["Reviewer"];
    public string Outsider => tokens["NoRole"];
    public string Machine => Rig.DeviceTokens[Rig.Device];

    public static async Task<SendApp> StartAsync(string mode = "On", int? poolSize = null, bool enabled = true)
    {
        var rig = await SendRig.CreateAsync();
        // Một bộ khoá chung: rig chốt hạn trên lượt ứng dụng tạo, không đọc được thì nó sẽ đóng lượt "Chưa rõ".
        var keys = new EphemeralDataProtectionProvider();
        rig.Protector = new ZaloPersonalSendProtector(keys);
        var admin = Guid.NewGuid();
        await rig.WriteAsync(async db =>
        {
            db.Users.Add(new ApplicationUser { Id = admin, UserName = "quantri", Email = "quantri@test.local", FullName = "Quản trị" });
            await db.SaveChangesAsync();
            foreach (var user in await db.Users.ToListAsync()) user.SecurityStamp = user.Id.ToString("N");
        });
        var root = Directory.CreateTempSubdirectory("zalo-send-http-");
        var connection = poolSize is null ? rig.ConnectionString : $"{rig.ConnectionString};Maximum Pool Size={poolSize}";
        var factory = new Factory(root.FullName, connection, mode, rig, keys, enabled);
        var app = new SendApp(rig, factory, root);
        app.Client = factory.CreateClient();
        var jwt = factory.Services.GetRequiredService<IServiceScopeFactory>();
        using var scope = jwt.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<JwtTokenService>();
        foreach (var (role, id) in new[] { ("Admin", admin), ("ContentManager", rig.Minh), ("Reviewer", rig.Ha), ("NoRole", rig.Lan) })
        {
            var user = await rig.ReadAsync(db => db.Users.SingleAsync(x => x.Id == id));
            app.tokens[role] = service.GenerateToken(user, [role]).Token;
        }
        return app;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return Client.SendAsync(request, ct);
    }

    public async Task<(int Status, JsonElement Body)> CallAsync(HttpMethod method, string path, string? token, object? body = null)
    {
        using var response = await SendAsync(method, path, token, body);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public Task<(int Status, JsonElement Body)> CreateAsync(Guid conversation, string text = "Dạ còn ạ", string? token = null)
        => CallAsync(HttpMethod.Post, $"{Base}/conversations/{conversation}", token ?? Minh, new { requestId = Guid.NewGuid(), text });

    public Task<(int Status, JsonElement Body)> ClaimAsync(Guid nonce, string? token = null)
        => CallAsync(HttpMethod.Post, $"{Base}/claim", token ?? Machine, new { nonce });

    public Task<(int Status, JsonElement Body)> ReportAsync(Guid nonce, string outcome, string? msgId = null, int? errorCode = null,
        string? reason = null)
        => CallAsync(HttpMethod.Post, $"{Base}/result", Machine, new { nonce, outcome, msgId, errorCode, reason });

    public async Task<(bool Work, bool Off)> PollAsync(bool busy = false, string? token = null, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{Base}/poll", token ?? Machine, new { busy }, ct);
        Assert.Equal(200, (int)response.StatusCode);
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("data");
        return (data.GetProperty("work").GetBoolean(), data.GetProperty("off").GetBoolean());
    }

    /// <summary>Chờ tới khi ngần này máy đã bắt đầu hỏi chờ.</summary>
    public async Task PollStartedAsync(int machines = 1)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (await Rig.ReadAsync(db => db.ZaloPersonalDevices.CountAsync(x => x.SendPollStartedAt != null)) >= machines) return;
            await Task.Delay(10);
        }
        Assert.Fail($"Không thấy đủ {machines} máy bắt đầu hỏi chờ.");
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        factory.Stopping.Release.TrySetResult();
        await factory.DisposeAsync();
        await Rig.DisposeAsync();
        root.Delete(recursive: true);
    }

    private sealed class Factory(string root, string connection, string mode, SendRig rig, IDataProtectionProvider keys, bool enabled)
        : WebApplicationFactory<Program>
    {
        public ConcurrentQueue<string> Logs { get; } = new();
        public HeldStop Stopping { get; } = new();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> ended = new();
        public SemaphoreSlim Ended(string method, string path) => ended.GetOrAdd($"{method} {path}", _ => new SemaphoreSlim(0));

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.EnvironmentKey] = "Testing",
                [HostDefaults.ContentRootKey] = root,
                ["ConnectionStrings:Default"] = connection,
                ["Jwt:SecretKey"] = "test-key-for-the-zalo-personal-send-api",
                ["Jwt:Issuer"] = "test",
                ["Jwt:Audience"] = "test",
                ["DevSeed:Enabled"] = "false",
                ["Seed:AdminEmail"] = "",
                ["Seed:ReviewerEmail"] = "",
                ["ZaloPersonal:Enabled"] = enabled ? "true" : "false",
                ["ZaloPersonalSend:Mode"] = mode,
                ["ZaloPersonalSend:Worker:Enabled"] = "false",
                ["ZaloCampaign:Mode"] = "On",
                ["Logging:LogLevel:Default"] = "Trace",
                ["Logging:LogLevel:Microsoft"] = "Trace",
                ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                // Giữ máy chủ ở giữa lúc dừng: StopApplication() không huỷ DI ngay dưới chân yêu cầu đang chạy.
                services.AddSingleton<IHostedService>(Stopping);
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(rig.Clock);
                services.AddSingleton(keys);
                services.AddSingleton<IStartupFilter>(new EndFilter(Ended));
                services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(new Capture(Logs)));
            });
        }
    }

    private sealed class HeldStop : IHostedService
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Release.Task;
    }

    private sealed class EndFilter(Func<string, string, SemaphoreSlim> ended) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (HttpContext context, RequestDelegate rest) =>
            {
                try { await rest(context); }
                finally { ended(context.Request.Method, context.Request.Path.Value!).Release(); }
            });
            next(app);
        };
    }

    private sealed class Capture(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            lines.Enqueue(Describe(state));
            return null;
        }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => lines.Enqueue($"{formatter(state, exception)} | {Describe(state)} | {exception}");
        public void Dispose() { }

        private static string Describe<TState>(TState state)
            => state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(';', pairs.Select(x => $"{x.Key}={x.Value}"))
                : state?.ToString() ?? string.Empty;
    }
}
