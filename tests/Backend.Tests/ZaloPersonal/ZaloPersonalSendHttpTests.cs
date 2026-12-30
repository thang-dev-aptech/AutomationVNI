using System.Reflection;
using Backend.Shared.Middleware;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Gửi tin qua HTTP trên ứng dụng thật: quyền, hỏi chờ, việc nền, công tắc.</summary>
public sealed class ZaloPersonalSendHttpTests
{
    private const string Base = SendApp.Base;
    private static readonly HttpMethod Get = HttpMethod.Get, Post = HttpMethod.Post;

    private static JsonElement Data(JsonElement body) => body.GetProperty("data");
    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    /// <summary>Hội thoại có một lượt do Minh tạo qua HTTP, máy đang sẵn sàng.</summary>
    private static async Task<(Guid Conversation, Guid Attempt)> PendingAsync(SendApp app, string peer = "1001", string text = "Dạ còn ạ")
    {
        var conversation = await app.Rig.ConversationAsync(peer);
        await app.Rig.ReadyAsync();
        var (status, body) = await app.CreateAsync(conversation, text);
        Assert.Equal(200, status);
        return (conversation, Data(body).GetProperty("attempt").GetProperty("id").GetGuid());
    }

    /// <summary>Như trên, rồi máy nhận và báo không rõ kết quả.</summary>
    private static async Task<(Guid Conversation, Guid Attempt)> UnclearAsync(SendApp app, string peer = "1001")
    {
        var pending = await PendingAsync(app, peer);
        var nonce = Guid.NewGuid();
        Assert.Equal(200, (await app.ClaimAsync(nonce)).Status);
        Assert.Equal(200, (await app.ReportAsync(nonce, "unknown")).Status);
        app.Rig.Clock.Advance(TimeSpan.FromSeconds(3));
        return pending;
    }

    [Fact]
    public async Task RolesAndTokens()       // AC13, AC14
    {
        await using var app = await SendApp.StartAsync();
        var (unclearConversation, unclear) = await UnclearAsync(app, "1001");
        var (_, waiting) = await PendingAsync(app, "1002");
        var free = await app.Rig.ConversationAsync("1003");
        var channel = app.Rig.Channel;
        object create = new { requestId = Guid.NewGuid(), text = "Chào" };
        object resend = new { requestId = Guid.NewGuid() };

        var staff = new (HttpMethod Method, string Path, object? Body)[]
        {
            (Get, $"{Base}/conversations/{free}", null),
            (Post, $"{Base}/conversations/{free}", create),
            (Post, $"{Base}/attempts/{waiting}/cancel", new { }),
            (Post, $"{Base}/attempts/{unclear}/confirm", new { }),
            (Post, $"{Base}/attempts/{unclear}/resend", resend),
        };
        var admin = new (HttpMethod Method, string Path, object? Body)[]
        {
            (Post, $"{Base}/accounts/{channel}/switch", new { enabled = false }),
            (Post, $"{Base}/accounts/{channel}/resume", new { }),
        };
        var device = new (HttpMethod Method, string Path, object? Body)[]
        {
            (Post, $"{Base}/poll", new { busy = false }),
            (Post, $"{Base}/claim", new { nonce = Guid.NewGuid() }),
            (Post, $"{Base}/result", new { nonce = Guid.NewGuid(), outcome = "not-sent" }),
        };

        async Task Expect(int status, string? token, (HttpMethod Method, string Path, object? Body)[] calls)
        {
            foreach (var call in calls)
            {
                var actual = (await app.CallAsync(call.Method, call.Path, token, call.Body)).Status;
                Assert.True(status == actual, $"{call.Path}: chờ {status}, nhận {actual}");
            }
        }

        await Expect(401, null, [.. staff, .. admin, .. device]);
        await Expect(403, app.Outsider, [.. staff, .. admin]);
        await Expect(401, app.Machine, [.. staff, .. admin]);
        foreach (var token in new[] { app.Admin, app.Minh, app.Ha, app.Outsider })
            await Expect(401, token, device);
        await Expect(403, app.Minh, admin);
        await Expect(403, app.Ha, admin);

        var attempts = await app.Rig.AttemptsAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, attempts.Single(x => x.Id == waiting).Status);
        var old = attempts.Single(x => x.Id == unclear);
        Assert.Equal((ZaloPersonalSendStatus.Unknown, true, unclearConversation), (old.Status, old.IsOpen, old.PageConversationId));
        Assert.True((await app.Rig.StateAsync()).Enabled);
        Assert.Equal(0, await app.Rig.ReadAsync(db => db.ZaloPersonalSendRefusedNonces.CountAsync()));

        // Cùng các đường đó mở cho đúng vai trò.
        Assert.Equal(200, (await app.CallAsync(Get, $"{Base}/conversations/{free}", app.Ha)).Status);
        Assert.Equal(200, (await app.CreateAsync(free, token: app.Admin)).Status);
        Assert.Equal(200, (await app.CallAsync(Post, $"{Base}/accounts/{channel}/resume", app.Admin, new { })).Status);
    }

    [Fact]
    public async Task SwitchOffRefuses()     // AC13
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        await app.Rig.ReadyAsync();
        await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));

        var (status, body) = await app.CreateAsync(conversation);

        Assert.Equal(409, status);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal("chua-bat", Text(Data(body), "reason"));
        Assert.Equal(0, await app.Rig.AttemptCountAsync());
    }

    [Fact]
    public async Task StaffActionsOverHttp()
    {
        await using var app = await SendApp.StartAsync();
        var (conversation, first) = await PendingAsync(app);
        var cancel = await app.CallAsync(Post, $"{Base}/attempts/{first}/cancel", app.Ha, new { });
        Assert.Equal(200, cancel.Status);
        Assert.Equal("chua-gui", Text(Data(cancel.Body).GetProperty("attempt"), "status"));
        var again = await app.CallAsync(Post, $"{Base}/attempts/{first}/cancel", app.Ha, new { });
        Assert.Equal((409, "da-xu-ly"), (again.Status, Text(Data(again.Body), "reason")));

        var (_, unclear) = await UnclearAsync(app, "1002");
        var requestId = Guid.NewGuid();
        var resend = await app.CallAsync(Post, $"{Base}/attempts/{unclear}/resend", app.Ha, new { requestId });
        Assert.Equal(200, resend.Status);
        var second = Data(resend.Body).GetProperty("attempt");
        Assert.Equal(("cho-may", "Ha"), (Text(second, "status"), Text(second, "staffName")));
        var confirmOld = await app.CallAsync(Post, $"{Base}/attempts/{unclear}/confirm", app.Minh, new { });
        Assert.Equal((409, "da-xu-ly"), (confirmOld.Status, Text(Data(confirmOld.Body), "reason")));

        var (_, third) = await UnclearOnAsync(app, second.GetProperty("id").GetGuid());
        var confirm = await app.CallAsync(Post, $"{Base}/attempts/{third}/confirm", app.Minh, new { });
        Assert.Equal(200, confirm.Status);
        Assert.Equal("da-gui", Text(Data(confirm.Body).GetProperty("attempt"), "status"));
        Assert.True(Data(confirm.Body).GetProperty("attempt").GetProperty("hasMessage").GetBoolean());
        Assert.NotEqual(Guid.Empty, Data(confirm.Body).GetProperty("attempt").GetProperty("requestId").GetGuid());

        var view = await app.CallAsync(Get, $"{Base}/conversations/{conversation}", app.Admin);
        Assert.Equal(200, view.Status);
        Assert.Equal(first, Data(view.Body).GetProperty("attempt").GetProperty("id").GetGuid());
    }

    /// <summary>Máy nhận lượt đang chờ rồi báo không rõ.</summary>
    private static async Task<(Guid Nonce, Guid Attempt)> UnclearOnAsync(SendApp app, Guid attempt)
    {
        var nonce = Guid.NewGuid();
        var claim = await app.ClaimAsync(nonce);
        Assert.Equal(attempt, Data(claim.Body).GetProperty("attemptId").GetGuid());
        Assert.Equal(200, (await app.ReportAsync(nonce, "unknown")).Status);
        return (nonce, attempt);
    }

    [Fact]
    public async Task BadRequestsAndUnknownIds()
    {
        await using var app = await SendApp.StartAsync();
        var (conversation, _) = await PendingAsync(app);
        var unknown = Guid.NewGuid();
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (Get, $"{Base}/conversations/{unknown}", null),
            (Post, $"{Base}/conversations/{unknown}", new { requestId = Guid.NewGuid(), text = "a" }),
            (Post, $"{Base}/attempts/{unknown}/cancel", new { }),
            (Post, $"{Base}/attempts/{unknown}/confirm", new { }),
            (Post, $"{Base}/attempts/{unknown}/resend", new { requestId = Guid.NewGuid() }),
            (Post, $"{Base}/accounts/{unknown}/resume", new { }),
            (Post, $"{Base}/accounts/{unknown}/switch", new { enabled = true }),
            (Post, $"{Base}/accounts/{unknown}/switch", new { enabled = false }),
        })
        {
            var actual = (await app.CallAsync(method, path, app.Admin, body)).Status;
            Assert.True(actual == 404, $"{path}: {actual}");
        }

        foreach (var (token, path, body) in new (string, string, object)[]
        {
            (app.Admin, $"{Base}/conversations/{conversation}", new { text = "a" }),
            (app.Admin, $"{Base}/conversations/{conversation}", new { requestId = Guid.Empty, text = "a" }),
            (app.Admin, $"{Base}/attempts/{unknown}/resend", new { }),
            (app.Admin, $"{Base}/accounts/{app.Rig.Channel}/switch", new { }),
            (app.Machine, $"{Base}/claim", new { }),
            (app.Machine, $"{Base}/claim", new { nonce = Guid.Empty }),
            (app.Machine, $"{Base}/result", new { outcome = "sent" }),
            (app.Machine, $"{Base}/result", new { nonce = Guid.NewGuid(), outcome = "done" }),
            (app.Machine, $"{Base}/result", new { nonce = Guid.NewGuid(), outcome = "zalo-error" }),
        })
        {
            var actual = (await app.CallAsync(Post, path, token, body)).Status;
            Assert.True(actual == 400, $"{path} {JsonSerializer.Serialize(body)}: {actual}");
        }

        Assert.Equal(404, (await app.ReportAsync(Guid.NewGuid(), "unknown")).Status);
        Assert.Equal(200, (await app.ClaimAsync(Guid.NewGuid())).Status);
        var busy = await app.ClaimAsync(Guid.NewGuid());
        Assert.Equal((409, "qua-som"), (busy.Status, Text(Data(busy.Body), "reason")));
        Assert.Equal(3000, Data(busy.Body).GetProperty("retryAfterMs").GetInt32());
    }

    [Fact]
    public async Task PollWakesWhenAMessageIsPressed()        // AC1, phần CRM
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        var poll = app.PollAsync();
        await app.PollStartedAsync();
        await Task.Delay(300);
        Assert.False(poll.IsCompleted);

        var watch = Stopwatch.StartNew();
        Assert.Equal(200, (await app.CreateAsync(conversation)).Status);
        var reply = await poll;

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{watch.Elapsed}");
        Assert.Equal((true, false), reply);
    }

    [Fact]
    public async Task PollSeesWorkCreatedByAnotherProcess()
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        var poll = app.PollAsync();
        await app.PollStartedAsync();
        await Task.Delay(300);

        var watch = Stopwatch.StartNew();
        // Tín hiệu của rig không phải của ứng dụng: như tiến trình khác tạo lượt.
        await app.Rig.SendAsync(conversation);
        var reply = await poll;

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
        Assert.True(reply.Work);
    }

    [Theory]
    [InlineData("On", false)]
    [InlineData("Off", true)]
    public async Task PollSaysOffRightAway(string mode, bool enabled)
    {
        await using var app = await SendApp.StartAsync(mode);
        await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, enabled)));
        var watch = Stopwatch.StartNew();

        var reply = await app.PollAsync();

        Assert.Equal((false, true), reply);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Fact]
    public async Task FiftyIdlePollsHoldNoConnection()        // AC43
    {
        await using var app = await SendApp.StartAsync(poolSize: 4);
        var machines = new List<Guid> { app.Rig.Device };
        while (machines.Count < 50) machines.Add(await app.Rig.PairAsync());
        var watch = Stopwatch.StartNew();
        var polls = machines.Select(id => app.PollAsync(token: app.Rig.DeviceTokens[id])).ToList();
        await app.PollStartedAsync(50);

        var queries = Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            var one = Stopwatch.StartNew();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SocialChannels.CountAsync();
            Assert.True(one.Elapsed < TimeSpan.FromSeconds(2), $"{one.Elapsed}");
        });
        await Task.WhenAll(queries);
        await using (var connection = new NpgsqlConnection(app.Rig.ConnectionString))
        {
            await connection.OpenAsync();
            for (var i = 0; i < 20; i++)
            {
                await using var command = new NpgsqlCommand(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND state LIKE 'idle in transaction%' "
                    + "AND now() - state_change > interval '250 milliseconds'", connection);
                Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
                await Task.Delay(100);
            }
        }
        Assert.DoesNotContain(polls, x => x.IsCompleted);

        var replies = await Task.WhenAll(polls);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{watch.Elapsed}");
        Assert.All(replies, x => Assert.Equal((false, false), x));
    }

    [Fact]
    public async Task BusyPollNeverReportsWork()
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        var watch = Stopwatch.StartNew();
        var poll = app.PollAsync(busy: true);
        await app.PollStartedAsync();

        Assert.Equal(200, (await app.CreateAsync(conversation)).Status);
        var reply = await poll;

        Assert.Equal((false, false), reply);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(24), TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbandonedPollStops(bool busy)                    // huỷ yêu cầu
    {
        await using var app = await SendApp.StartAsync();
        using var abandon = new CancellationTokenSource();
        var poll = app.PollAsync(busy, ct: abandon.Token);
        await app.PollStartedAsync();
        await Task.Delay(300);
        var ended = app.Ended(Post, $"{Base}/poll");
        Assert.Equal(0, ended.CurrentCount);

        abandon.Cancel();

        Assert.True(await ended.WaitAsync(TimeSpan.FromSeconds(1)), "Vòng chờ còn chạy.");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poll);
    }

    [Fact]
    public async Task StoppingTheHostEndsOpenPolls()
    {
        await using var app = await SendApp.StartAsync();
        var second = await app.Rig.PairAsync();
        var third = await app.Rig.PairAsync();
        var idle = app.PollAsync();
        var busy = app.PollAsync(busy: true, token: app.Rig.DeviceTokens[second]);
        await app.PollStartedAsync(2);
        await Task.Delay(300);
        Assert.False(idle.IsCompleted || busy.IsCompleted);

        var watch = Stopwatch.StartNew();
        app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        var replies = await Task.WhenAll(idle, busy);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{watch.Elapsed}");
        Assert.All(replies, x => Assert.Equal((false, false), x));

        // Tới sau khi đã bắt đầu dừng: trả ngay, kể cả khi đang có việc.
        var conversation = await app.Rig.ConversationAsync();
        await app.Rig.SendAsync(conversation);
        watch.Restart();
        Assert.Equal((false, false), await app.PollAsync(token: app.Rig.DeviceTokens[third]));
        Assert.Equal((false, false), await app.PollAsync(busy: true, token: app.Rig.DeviceTokens[third]));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{watch.Elapsed}");
    }

    private static Task<int> ApiLogsAsync(SendApp app, string action)
        => app.Rig.ReadAsync(db => db.ApiLogs.CountAsync(x => x.Action == action));

    /// <summary>Chờ máy chủ chạy xong yêu cầu rồi mới đếm dòng ApiLog.</summary>
    private static async Task ServedAsync(SendApp app, HttpMethod method, string path)
        => Assert.True(await app.Ended(method, path).WaitAsync(TimeSpan.FromSeconds(5)), $"{method} {path} chưa xong.");

    [Fact]
    public async Task APollWhileTheMasterSwitchIsOffLeavesNoStampAndNoApiLog()
    {
        await using var app = await SendApp.StartAsync("Off");

        Assert.True((await app.PollAsync()).Off);

        await ServedAsync(app, Post, $"{Base}/poll");
        Assert.Null(await app.Rig.ReadAsync(db => db.ZaloPersonalDevices.Select(x => x.SendPollStartedAt).SingleAsync()));
        Assert.Equal(0, await ApiLogsAsync(app, "Poll"));
    }

    [Fact]
    public async Task SwitchingTheAccountOffAndOnAgainIsNotReadyUntilTheMachinePollsAgain()
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        async Task<string?> ModeAsync()
            => Text(Data((await app.CallAsync(Get, $"{Base}/conversations/{conversation}", app.Minh)).Body), "mode");
        Task SwitchAsync(bool on)
            => app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, on)));
        async Task WaitingPollAsync()
        {
            using var abandon = new CancellationTokenSource();
            var poll = app.PollAsync(ct: abandon.Token);
            await app.PollStartedAsync();
            abandon.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poll);
        }

        // Máy còn nhịp báo sống và đúng bản: hết "đang hỏi" thì là "chưa sẵn sàng", không phải "không có máy".
        DateTime? seen = app.Rig.Clock.GetUtcNow().UtcDateTime;
        await app.Rig.WriteAsync(db => db.ZaloPersonalDevices.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.LastSeenAt, seen).SetProperty(x => x.ExtensionVersion, "1.17.0")));
        await WaitingPollAsync();
        Assert.Equal("san-sang", await ModeAsync());

        // Tắt rồi bật lại mà máy chưa hỏi lần nào: lần hỏi của nó còn hiệu lực.
        await SwitchAsync(false);
        await SwitchAsync(true);
        Assert.Equal("san-sang", await ModeAsync());

        // Máy đã hỏi trong lúc tắt thì đang nghỉ 30 giây.
        await SwitchAsync(false);
        Assert.True((await app.PollAsync()).Off);
        await SwitchAsync(true);
        Assert.Equal("chua-san-sang", await ModeAsync());

        await WaitingPollAsync();
        Assert.Equal("san-sang", await ModeAsync());
    }

    private sealed class StartedResponse : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    [Theory]
    [InlineData(nameof(ZaloPersonalSendController.View), 0, false)]
    [InlineData(nameof(ZaloPersonalSendController.Poll), 1050, false)]
    [InlineData(nameof(ZaloPersonalSendController.Poll), 0, true)]
    public async Task QuietRouteThatThrowsAfterTheResponseStartedIsStillLogged(string action, int delayMs, bool off)
    {
        await using var app = await SendApp.StartAsync();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/zalo-personal/send";
        // Phản hồi đã bắt đầu thì mã vẫn là 200 dù phần còn lại hỏng.
        context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ControllerActionDescriptor
        {
            ControllerTypeInfo = typeof(ZaloPersonalSendController).GetTypeInfo(),
            ControllerName = "ZaloPersonalSend",
            ActionName = action,
        }), action));
        if (off) context.Items[ZaloPersonalSendController.PolledWhileOff] = true;
        var middleware = new ApiLogMiddleware(async _ =>
        {
            await Task.Delay(delayMs);
            throw new InvalidOperationException();
        }, NullLogger<ApiLogMiddleware>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => middleware.InvokeAsync(context, app.Services.GetRequiredService<IServiceScopeFactory>()));

        Assert.Equal(1, await ApiLogsAsync(app, action));
    }

    [Fact]
    public async Task QuietRequestsOfTheSendControllerLeaveNoApiLog()
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        var poll = $"{Base}/poll";

        // Hỏi chờ trả 200 sau ít nhất 1 giây.
        var waiting = app.PollAsync();
        await app.PollStartedAsync();
        await Task.Delay(1200);
        Assert.Equal(200, (await app.CreateAsync(conversation)).Status);
        Assert.True((await waiting).Work);
        await ServedAsync(app, Post, poll);
        Assert.Equal(0, await ApiLogsAsync(app, "Poll"));

        // Trả ngay vì có việc: vẫn ghi.
        Assert.True((await app.PollAsync()).Work);
        await ServedAsync(app, Post, poll);
        Assert.Equal(1, await ApiLogsAsync(app, "Poll"));

        // Bị huỷ (499): không ghi, dù chưa tới 1 giây.
        using (var abandon = new CancellationTokenSource())
        {
            var abandoned = app.PollAsync(busy: true, ct: abandon.Token);
            await Task.Delay(300);
            abandon.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        }
        await ServedAsync(app, Post, poll);
        Assert.Equal(1, await ApiLogsAsync(app, "Poll"));

        // Trả ngay vì đã tắt: máy cài xong mà chưa bật hỏi cả ngày, không ghi. Trạng thái khác 200: vẫn ghi.
        await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false)));
        Assert.True((await app.PollAsync()).Off);
        await ServedAsync(app, Post, poll);
        Assert.Equal(1, await ApiLogsAsync(app, "Poll"));
        Assert.Equal(401, (await app.CallAsync(Post, poll, null, new { busy = false })).Status);
        await ServedAsync(app, Post, poll);
        Assert.Equal(2, await ApiLogsAsync(app, "Poll"));

        var view = $"{Base}/conversations/{conversation}";
        Assert.Equal(200, (await app.CallAsync(Get, view, app.Minh)).Status);
        await ServedAsync(app, Get, view);
        Assert.Equal(0, await ApiLogsAsync(app, "View"));
        Assert.Equal(403, (await app.CallAsync(Get, view, app.Outsider)).Status);
        await ServedAsync(app, Get, view);
        var missing = $"{Base}/conversations/{Guid.NewGuid()}";
        Assert.Equal(404, (await app.CallAsync(Get, missing, app.Minh)).Status);
        await ServedAsync(app, Get, missing);
        Assert.Equal(2, await ApiLogsAsync(app, "View"));

        // Đường khác, kể cả cùng địa chỉ với GET nhưng là POST, và GET của controller khác.
        await ServedAsync(app, Post, view);
        Assert.Equal(1, await ApiLogsAsync(app, "Create"));
        Assert.Equal(409, (await app.ClaimAsync(Guid.NewGuid())).Status);
        await ServedAsync(app, Post, $"{Base}/claim");
        Assert.Equal(1, await ApiLogsAsync(app, "Claim"));
        Assert.Equal(200, (await app.CallAsync(Get, "/api/zalo-personal/accounts", app.Admin)).Status);
        await ServedAsync(app, Get, "/api/zalo-personal/accounts");
        Assert.Equal(1, await ApiLogsAsync(app, "Accounts"));
    }

    [Theory]
    [InlineData(413, "PAYLOAD_TOO_LARGE")]
    [InlineData(400, "BAD_REQUEST")]
    public void RejectedRequestKeepsItsStatusAndIsNotAnError(int status, string code)
    {
        var logger = new LevelLogger();
        var context = Handle(logger, new Microsoft.AspNetCore.Http.BadHttpRequestException("Request body too large.", status));

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal((status, status, code), (result.StatusCode!.Value, status, Assert.IsType<ApiResponse<object>>(result.Value).ErrorCode));
        Assert.True(context.ExceptionHandled);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal((LogLevel.Warning, (Exception?)null), entry);
    }

    [Theory]
    [InlineData(typeof(IOException), 500, "INTERNAL_ERROR", LogLevel.Error)]
    [InlineData(typeof(ArgumentException), 400, "VALIDATION_ERROR", LogLevel.Warning)]
    public void ExceptionFilterTreatsOtherExceptionsAsBefore(Type type, int status, string code, LogLevel level)
    {
        var logger = new LevelLogger();
        var thrown = (Exception)Activator.CreateInstance(type)!;
        var result = Assert.IsType<ObjectResult>(Handle(logger, thrown).Result);

        Assert.Equal((status, code), (result.StatusCode!.Value, Assert.IsType<ApiResponse<object>>(result.Value).ErrorCode));
        var entry = Assert.Single(logger.Entries);
        Assert.Equal((level, level == LogLevel.Error ? thrown : null), entry);
    }

    private static ExceptionContext Handle(LevelLogger logger, Exception exception)
    {
        var context = new ExceptionContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        { Exception = exception };
        new GlobalExceptionFilter(new HostingEnvironment { EnvironmentName = "Production" }, logger).OnException(context);
        return context;
    }

    private sealed class LevelLogger : ILogger<GlobalExceptionFilter>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception));
    }

    [Fact]
    public async Task LostPollReplyKeepsTheAttempt()          // AC28
    {
        await using var app = await SendApp.StartAsync();
        var (_, attempt) = await PendingAsync(app);
        _ = await app.PollAsync(); // phản hồi này coi như mất

        Assert.Equal(ZaloPersonalSendStatus.Waiting, (await app.Rig.AttemptAsync(attempt)).Status);
        Assert.Equal((true, false), await app.PollAsync());
        var claim = await app.ClaimAsync(Guid.NewGuid());
        Assert.Equal(200, claim.Status);
        Assert.Equal(attempt, Data(claim.Body).GetProperty("attemptId").GetGuid());
        Assert.Equal(("1001", "Dạ còn ạ", 10_000),
            (Text(Data(claim.Body), "threadId"), Text(Data(claim.Body), "text"), Data(claim.Body).GetProperty("ttlMs").GetInt32()));
    }

    [Fact]
    public async Task HiddenAndNoLongerReceivedLookTheSame()  // AC15
    {
        await using var app = await SendApp.StartAsync();
        var (hidden, _) = await PendingAsync(app, "1001");
        var nonce = Guid.NewGuid();
        Assert.Equal(200, (await app.ClaimAsync(nonce)).Status);
        Assert.Equal(200, (await app.ReportAsync(nonce, "not-sent", reason: "khong-gui-duoc")).Status);
        app.Rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var (gone, _) = await PendingAsync(app, "1002");
        await app.Rig.WriteAsync(db => db.ZaloPersonalSelectedChats.Where(x => x.ThreadId == "1002").ExecuteDeleteAsync());
        var refused = await app.ClaimAsync(Guid.NewGuid());
        Assert.Equal((409, "khong-co-viec"), (refused.Status, Text(Data(refused.Body), "reason")));

        async Task<string> ViewAsync(Guid conversation)
        {
            var (status, body) = await app.CallAsync(Get, $"{Base}/conversations/{conversation}", app.Minh);
            Assert.Equal(200, status);
            var node = JsonNode.Parse(body.GetRawText())!;
            var attempt = node["data"]!["attempt"]!.AsObject();
            Assert.True(attempt.Remove("id"));
            Assert.True(attempt.Remove("createdAt"));
            // Mã do trình duyệt đặt, mỗi lần bấm một mã.
            Assert.True(attempt.Remove("requestId"));
            return node.ToJsonString();
        }

        var first = await ViewAsync(hidden);
        Assert.Contains("khong-gui-duoc", first);
        Assert.Equal(first, await ViewAsync(gone));
    }

    [Fact]
    public async Task LogsHoldNoTextOrPeer()                  // AC39
    {
        const string peer = "7300000000000000019", other = "7300000000000000020", secret = "NOIDUNG-KHONG-DUOC-GHI-9731";
        await using var app = await SendApp.StartAsync();
        int Lines(Guid attempt, string outcome) => app.Logs.Count(x => x.StartsWith($"Zalo personal send {attempt} {outcome} |", StringComparison.Ordinal));
        Task WorkAsync() => new ZaloPersonalSendWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ZaloPersonalSendWorker>.Instance).RunOnceAsync(default);

        var (conversation, first) = await PendingAsync(app, peer, secret + " một");
        var nonce = Guid.NewGuid();
        Assert.Equal(200, (await app.ClaimAsync(nonce)).Status);
        Assert.Equal(200, (await app.ReportAsync(nonce, "sent", "9001")).Status);
        Assert.Equal(1, Lines(first, "da-gui (null)"));
        Assert.Equal(200, (await app.ReportAsync(nonce, "sent", "9001")).Status);
        Assert.Equal(1, Lines(first, "da-gui (null)"));
        await ReceiveAsync(app, peer, "9001", secret + " một", self: true);

        // Việc nền chốt lượt quá hạn báo cáo.
        app.Rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var (_, silent) = await PendingAsync(app, other, secret + " hai");
        Assert.Equal(200, (await app.ClaimAsync(Guid.NewGuid())).Status);
        app.Rig.Clock.Advance(TimeSpan.FromSeconds(46));
        await WorkAsync();
        await WorkAsync();
        Assert.Equal(1, Lines(silent, "chua-ro khong-ro"));

        // Lượt chờ quá lâu do lời nhận của máy chốt trước việc nền: vẫn ghi đúng một lần.
        await app.Rig.ReadyAsync();
        var created = await app.CreateAsync(conversation, secret + " ba");
        Assert.Equal(200, created.Status);
        var late = Data(created.Body).GetProperty("attempt").GetProperty("id").GetGuid();
        app.Rig.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(409, (await app.ClaimAsync(Guid.NewGuid())).Status);
        await WorkAsync();
        Assert.Equal(1, Lines(late, "chua-gui qua-lau"));

        var (_, refused) = await PendingAsync(app, "7300000000000000021", secret + " bốn");
        nonce = Guid.NewGuid();
        Assert.Equal(200, (await app.ClaimAsync(nonce)).Status);
        Assert.Equal(200, (await app.ReportAsync(nonce, "zalo-error", errorCode: 1234)).Status);
        Assert.Equal(1, Lines(refused, "chua-ro khong-ro"));
        Assert.Equal(200, (await app.ReportAsync(nonce, "zalo-error", errorCode: 1234)).Status);
        Assert.Equal(1, Lines(refused, "chua-ro khong-ro"));
        Assert.Equal(409, (await app.CreateAsync(conversation, secret + " năm")).Status);

        var lines = app.Logs.ToArray();
        Assert.Contains(lines, x => x.Contains(first.ToString()) && x.Contains("da-nhan"));
        var leaked = lines.Where(x => x.Contains(secret) || x.Contains("73000000000000000") || x.Contains(app.Machine)).Take(3).ToList();
        Assert.True(leaked.Count == 0, string.Join("\n", leaked));
    }

    private static async Task ReceiveAsync(SendApp app, string peer, string msgId, string text, bool self)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var results = await scope.ServiceProvider.GetRequiredService<IZaloPersonalStore>().ReceiveMessagesAsync(app.Rig.Device, SendRig.Uid,
        [
            new("message", msgId, peer, false, self ? SendRig.Uid : peer, self ? "Tài khoản thử" : "Khách", self,
                new DateTimeOffset(app.Rig.Now).ToUnixTimeMilliseconds(), text, "text", null, null),
        ], default);
        Assert.Contains(Assert.Single(results!).Status, new[] { "accepted", "duplicate" });
    }

    [Fact]
    public async Task EchoThroughTheAppsOwnIngestorSettlesAnUnclearAttempt()
    {
        await using var app = await SendApp.StartAsync();
        var (conversation, attempt) = await UnclearAsync(app);

        await ReceiveAsync(app, "1001", "9100", "Dạ còn ạ", self: true);

        var settled = await app.Rig.AttemptAsync(attempt);
        Assert.Equal((ZaloPersonalSendStatus.Sent, false), (settled.Status, settled.IsOpen));
        Assert.Equal("9100", Assert.Single(await app.Rig.MessagesAsync(conversation)).ExternalMessageId);
    }

    [Fact]
    public async Task ScheduledMessagesStayBlocked()          // AC21
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        await app.Rig.ReadyAsync();
        Assert.True((await app.Rig.StateAsync()).Enabled);

        var scheduled = await app.CallAsync(Post, "/api/CrmScheduledMessage", app.Admin,
            new { pageConversationId = conversation, text = "Hẹn", scheduledAtUtc = DateTime.UtcNow.AddDays(3) });
        Assert.Equal(400, scheduled.Status);
        Assert.Equal("Không thể tạo hoặc sửa tin Zalo hẹn giờ.", Text(scheduled.Body, "message"));

        var direct = await app.CallAsync(Post, $"/api/PageMessage/{conversation}/send", app.Admin, new { text = "Chào" });
        Assert.Equal(403, direct.Status);
        Assert.Equal(0, await app.Rig.ReadAsync(db => db.CrmScheduledMessages.CountAsync()));
        Assert.Equal(0, await app.Rig.AttemptCountAsync());
    }

    [Fact]
    public void OnlyTheSendControllerCreatesAttempts()        // ràng buộc 1
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AutomationVNI.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(x => !x.Contains($"{separator}bin{separator}") && !x.Contains($"{separator}obj{separator}"))
            .Select(x => (Name: Path.GetFileName(x), Code: File.ReadAllText(x))).ToList();

        string[] Holding(string pattern) => files.Where(x => Regex.IsMatch(x.Code, pattern)).Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[]
        {
            "EfZaloPersonalSendStore.Device.cs", "EfZaloPersonalSendStore.cs", "ZaloPersonalRegistration.cs",
            // Chiến dịch giao lượt ngay trong kho gửi, và ghi mọi thao tác trong khung khoá kênh của nó.
            "EfZaloPersonalSendStore.Campaign.cs", "EfZaloCampaignStore.cs",
            "ZaloPersonalSendContracts.cs", "ZaloPersonalSendController.cs", "ZaloPersonalSendWorker.cs",
        }.Order(StringComparer.Ordinal), Holding(@"\b(IZaloPersonalSendStore|EfZaloPersonalSendStore)\b"));
        Assert.Equal(["EfZaloPersonalSendStore.cs"], Holding(@"new\s+ZaloPersonalSendAttemptModel\b"));
    }

    [Fact]
    public async Task SwitchAndResumeAreAudited()
    {
        await using var app = await SendApp.StartAsync();
        var channel = app.Rig.Channel;
        var (_, waiting) = await PendingAsync(app);
        Assert.Equal(200, (await app.CallAsync(Post, $"{Base}/accounts/{channel}/switch", app.Admin, new { enabled = false })).Status);
        var cancelled = await app.Rig.AttemptAsync(waiting);
        Assert.Equal((ZaloPersonalSendStatus.NotSent, "da-tat"), (cancelled.Status, cancelled.Reason));
        Assert.False((await app.Rig.StateAsync()).Enabled);
        Assert.Equal(200, (await app.CallAsync(Post, $"{Base}/accounts/{channel}/switch", app.Admin, new { enabled = true })).Status);
        Assert.True((await app.Rig.StateAsync()).Enabled);
        await app.Rig.WriteAsync(db =>
        {
            db.ZaloPersonalActiveCallStates.Add(new ZaloPersonalActiveCallStateModel
            { SocialChannelId = channel, HaltReason = "loi-zalo-5", HaltSeq = 1, HaltAt = app.Rig.Now, UpdatedAt = app.Rig.Now });
            return db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PauseReason, "loi-zalo-5")
                .SetProperty(x => x.PausedAt, app.Rig.Now).SetProperty(x => x.UnknownStreak, 2));
        });

        Assert.Equal(200, (await app.CallAsync(Post, $"{Base}/accounts/{channel}/resume", app.Admin, new { })).Status);

        var state = await app.Rig.StateAsync();
        Assert.Equal((null, null, 0), (state.PauseReason, state.PausedAt, state.UnknownStreak));
        // "Mở lại" không đụng dừng an toàn chung.
        Assert.Equal("loi-zalo-5", await app.Rig.ReadAsync(db => db.ZaloPersonalActiveCallStates.Select(x => x.HaltReason).SingleAsync()));
        var admin = await app.Rig.ReadAsync(db => db.Users.Where(x => x.UserName == "quantri").Select(x => x.Id).SingleAsync());
        var entries = await app.Rig.ReadAsync(db => db.ZaloPersonalAuditEntries
            .Where(x => x.Action == "BatGuiTin" || x.Action == "TatGuiTin" || x.Action == "MoLaiGuiTin").ToListAsync());
        Assert.Equal(["BatGuiTin", "MoLaiGuiTin", "TatGuiTin"], entries.Select(x => x.Action).Order(StringComparer.Ordinal));
        Assert.All(entries, x => Assert.Equal((admin, channel, null, null),
            (x.ActorUserId, x.SocialChannelId!.Value, x.TargetUserId, x.DeviceId)));
    }

    [Fact]
    public async Task SwitchCannotBeTurnedOnBeforePairingAgain()   // AC22
    {
        await using var app = await SendApp.StartAsync();
        var channel = app.Rig.Channel;
        var path = $"{Base}/accounts/{channel}/switch";
        async Task<int> SwitchAsync(bool enabled) => (await app.CallAsync(Post, path, app.Admin, new { enabled })).Status;

        Assert.Equal(200, (await app.CallAsync(HttpMethod.Delete, $"/api/zalo-personal/accounts/{channel}", app.Admin)).Status);
        Assert.Equal(404, await SwitchAsync(true));
        Assert.False((await app.Rig.StateAsync()).Enabled);
        Assert.Equal(200, await SwitchAsync(false)); // tắt thì luôn được

        await app.Rig.PairAsync();
        Assert.False((await app.Rig.StateAsync()).Enabled);

        await app.Rig.WriteAsync(db =>
        {
            db.ZaloPersonalPurgeJobs.Add(new ZaloPersonalPurgeJobModel
            { Id = Guid.NewGuid(), SocialChannelId = channel, RequestedByUserId = Guid.NewGuid(), RequestedAt = app.Rig.Now, Cutoff = app.Rig.Now, Status = ZaloPersonalPurgeStatus.Failed });
            return Task.CompletedTask;
        });
        Assert.Equal(404, await SwitchAsync(true));
        await app.Rig.WriteAsync(db => db.ZaloPersonalPurgeJobs.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalPurgeStatus.Done)));
        await app.Rig.WriteAsync(db => db.SocialChannels.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
        Assert.Equal(404, await SwitchAsync(true));
        Assert.False((await app.Rig.StateAsync()).Enabled);
        await app.Rig.WriteAsync(db => db.SocialChannels.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, false)));
        Assert.Equal(200, await SwitchAsync(true));
    }

    [Theory]
    [InlineData("loi-zalo", false, true)]
    [InlineData("loi-zalo-221", false, true)]
    [InlineData("khong-ro-ket-qua", false, false)]
    [InlineData("chua-ban-giao", false, false)]
    [InlineData(null, false, false)]
    [InlineData("loi-zalo-221", true, false)]
    public async Task FirstSwitchOnStartsPausedWhenZaloHasStoppedTheAccount(string? halt, bool rowExists, bool paused)
    {
        await using var app = await SendApp.StartAsync();
        var channel = app.Rig.Channel;
        if (!rowExists) await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteDeleteAsync());
        await app.Rig.WriteAsync(db =>
        {
            db.ZaloPersonalActiveCallStates.Add(new ZaloPersonalActiveCallStateModel
            { SocialChannelId = channel, HaltReason = halt, HaltSeq = 1, HaltAt = app.Rig.Now, UpdatedAt = app.Rig.Now });
            return Task.CompletedTask;
        });

        Assert.Equal(200, (await app.CallAsync(Post, $"{Base}/accounts/{channel}/switch", app.Admin, new { enabled = true })).Status);

        var state = await app.Rig.StateAsync();
        Assert.True(state.Enabled);
        Assert.Equal(paused ? halt : null, state.PauseReason);
        Assert.Equal(paused, state.PausedAt is not null);
    }

    [Fact]
    public async Task AccountListShowsTheSendState()
    {
        await using var app = await SendApp.StartAsync();
        await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ClaimedToday, 7).SetProperty(x => x.Day, ZaloPersonalSendRules.VietnamDay(app.Rig.Now))
            .SetProperty(x => x.PauseReason, "loi-zalo-5").SetProperty(x => x.PausedAt, app.Rig.Now)));

        async Task<JsonElement> SendInfoAsync()
        {
            var (status, body) = await app.CallAsync(Get, "/api/zalo-personal/accounts", app.Admin);
            Assert.Equal(200, status);
            return Assert.Single(Data(body).EnumerateArray().ToArray()).GetProperty("send");
        }

        var send = await SendInfoAsync();
        Assert.Equal((true, 7, 200, "loi-zalo-5", "On"), (send.GetProperty("enabled").GetBoolean(), send.GetProperty("claimedToday").GetInt32(),
            send.GetProperty("dailyLimit").GetInt32(), Text(send, "pauseReason"), Text(send, "mode")));
        Assert.Equal(app.Rig.Now, send.GetProperty("pausedAt").GetDateTime().ToUniversalTime());

        app.Rig.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, (await SendInfoAsync()).GetProperty("claimedToday").GetInt32());

        await app.Rig.WriteAsync(db => db.ZaloPersonalSendStates.ExecuteDeleteAsync());
        send = await SendInfoAsync();
        Assert.Equal((false, 0, JsonValueKind.Null), (send.GetProperty("enabled").GetBoolean(),
            send.GetProperty("claimedToday").GetInt32(), send.GetProperty("pauseReason").ValueKind));
    }

    [Fact]
    public async Task InboxStillSeesAPersonalAccount()        // AC42
    {
        await using var app = await SendApp.StartAsync();
        var conversation = await app.Rig.ConversationAsync();
        await ReceiveAsync(app, "1001", "9200", "Còn chỗ không?", self: false);
        Assert.True((await app.Rig.StateAsync()).Enabled);

        var detail = await app.CallAsync(Get, $"/api/PageMessage/{conversation}", app.Minh);
        Assert.Equal("ZaloPersonalReplyInZalo", Text(Data(detail.Body).GetProperty("replyPolicy"), "reasonCode"));
        var activity = await app.CallAsync(Get, "/api/CrmInbox/channel-activity", app.Minh);
        Assert.Equal(200, activity.Status);
        var row = Assert.Single(Data(activity.Body).EnumerateArray().ToArray());
        Assert.True(row.GetProperty("isZaloPersonal").GetBoolean());
    }

    [Fact]
    public async Task WorkerSettlesEvenWhenSendingIsOffAndTheAccountDisconnected()
    {
        await using var app = await SendApp.StartAsync("Off");
        var conversation = await app.Rig.ConversationAsync();
        await app.Rig.ReadyAsync();
        var attempt = await app.Rig.SendAsync(conversation);
        await app.Rig.ClaimAsync();
        Assert.Equal(200, (await app.CallAsync(HttpMethod.Delete, $"/api/zalo-personal/accounts/{app.Rig.Channel}", app.Admin)).Status);
        app.Rig.Clock.Advance(TimeSpan.FromSeconds(46));

        await new ZaloPersonalSendWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ZaloPersonalSendWorker>.Instance).RunOnceAsync(default);

        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await app.Rig.AttemptAsync(attempt)).Status);
    }

    [Fact]
    public async Task WorkerSkipsPastAFailingAccount()
    {
        var store = new FailingFirstStore();
        await using var services = new ServiceCollection().AddSingleton<IZaloPersonalSendStore>(store).BuildServiceProvider();

        await new ZaloPersonalSendWorker(services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ZaloPersonalSendWorker>.Instance).RunOnceAsync(default);

        Assert.Equal(store.Channels, store.Settled);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)]
    public void WorkerCanBeTurnedOff(string? setting, bool registered)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["ZaloPersonal:Enabled"] = "true", ["ZaloPersonalSend:Worker:Enabled"] = setting }).Build();
        var services = new ServiceCollection().AddZaloPersonal(configuration);

        Assert.Equal(registered, services.Any(x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType == typeof(ZaloPersonalSendWorker)));
    }

    private sealed class FailingFirstStore : IZaloPersonalSendStore
    {
        public Guid[] Channels { get; } = [Guid.NewGuid(), Guid.NewGuid()];
        public List<Guid> Settled { get; } = [];
        public Task<IReadOnlyList<Guid>> ListDueChannelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>(Channels);
        public Task SettleAsync(Guid channelId, CancellationToken ct)
        {
            Settled.Add(channelId);
            return Settled.Count == 1 ? Task.FromException(new InvalidOperationException("hỏng")) : Task.CompletedTask;
        }

        public Task<ZaloPersonalSendView?> GetViewAsync(Guid conversationId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalPersonView?> GetPersonViewAsync(Guid personId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalPersonReply?> CreateForPersonAsync(Guid personId, Guid requestId, string? text, Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReply?> CreateImageAsync(Guid conversationId, Guid requestId, string? text, ZaloPersonalSendUpload image,
            Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]?> GetImageAsync(Guid deviceId, Guid nonce, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReply?> CancelAsync(Guid attemptId, Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct) => throw new NotSupportedException();
        public Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, bool images, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReportStatus> ReportAsync(Guid deviceId, ZaloPersonalSendReport report, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReply?> ConfirmAsync(Guid attemptId, Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ZaloPersonalSendReply?> ResendAsync(Guid attemptId, Guid requestId, Guid staffId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SetSwitchAsync(Guid channelId, bool enabled, Guid adminId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ResumeAsync(Guid channelId, Guid adminId, CancellationToken ct) => throw new NotSupportedException();
    }
}
