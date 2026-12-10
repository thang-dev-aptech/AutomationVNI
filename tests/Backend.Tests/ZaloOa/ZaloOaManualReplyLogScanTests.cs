using System.Net;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backend.Tests.ZaloOa;

// Part 7: secrets, ids and message text must not leak through logs, ApiLogs or error responses.
public sealed partial class ZaloOaManualReplyApiTests
{
    private const string LeakToken = "secret-access-token-123";
    private const string LeakText = "SECRET-MESSAGE-BODY-7f3a";
    private const string LeakProviderMessage = "ZALO_RAW_PRIVATE_MESSAGE";

    public class LeakTokenProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
            => method!.Name == "GetUsableAccessTokenAsync" ? Task.FromResult<string?>(LeakToken)
                : method.Name == "MarkAccessTokenRejectedAsync" ? Task.CompletedTask : throw new NotSupportedException();
    }

    private sealed class CapturingLoggerProvider(List<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, lines);
        public void Dispose() { }

        private sealed class CapturingLogger(string category, List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var text = category + " " + formatter(state, exception) + " " + exception;
                if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    text += " " + string.Join(" ", values.Select(x => $"{x.Key}={x.Value}"));
                lock (lines) lines.Add(text);
            }
        }
    }

    [Fact]
    public async Task SendFlowsNeverLeakTokenIdsOrMessageTextToLogsApiLogsOrResponses()
    {
        var lines = new List<string>();
        using var root = new TemporaryRoot();
        var direct = await SeedState(TimeSpan.FromHours(1)); var group = await SeedState(TimeSpan.FromDays(30), group: true);
        var handler = new ProviderHandler(direct.Recipient);
        await using var host = NewHost(root, handler, services =>
        {
            services.Replace(ServiceDescriptor.Scoped(_ => System.Reflection.DispatchProxy.Create<IZaloOaOAuthService, LeakTokenProxy>()));
            services.AddLogging(b => b.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(new CapturingLoggerProvider(lines)));
        });
        using var client = host.CreateClient();
        var bodies = new List<string>();
        var forbidden = new List<string> { LeakToken, LeakText, LeakProviderMessage, direct.Recipient, group.Recipient };

        handler.OnGroup = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { error = 0, data = new { group_info = new { group_id = group.Recipient, status = "enabled" } } }) };
        handler.OnPost = (_, _) => Task.FromResult(Ok());
        // Success responses carry the conversation itself; only logs and error responses are scanned.
        Assert.Equal(HttpStatusCode.OK, (await Send(client, direct.Id, Guid.NewGuid(), text: LeakText)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, group.Id, Guid.NewGuid(), text: LeakText)).Status);

        var failing = await SeedState(TimeSpan.FromHours(1)); forbidden.Add(failing.Recipient);
        handler.OnPost = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":-32,\"message\":\"" + LeakProviderMessage + "\"}") });
        var failed = await Send(client, failing.Id, Guid.NewGuid(), text: LeakText);
        Assert.Contains("ZALO_RATE_LIMITED", failed.Body); bodies.Add(failed.Body);

        var uncertain = await SeedState(TimeSpan.FromHours(1)); forbidden.Add(uncertain.Recipient);
        handler.OnPost = (_, _) => throw new TaskCanceledException(LeakText + LeakToken);
        var unclear = await Send(client, uncertain.Id, Guid.NewGuid(), text: LeakText);
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", unclear.Body); bodies.Add(unclear.Body);
        handler.OnPost = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"message\":\"" + LeakProviderMessage + "\"}") });
        bodies.Add((await Send(client, uncertain.Id, Guid.NewGuid(), true, text: LeakText)).Body);

        var groupFail = await SeedState(TimeSpan.FromDays(30), group: true); forbidden.Add(groupFail.Recipient);
        handler.OnGroup = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":-403,\"message\":\"" + LeakProviderMessage + "\"}") };
        bodies.Add((await Send(client, groupFail.Id, Guid.NewGuid(), text: LeakText)).Body);

        string[] sinks;
        await using (var db = new AppDbContext(database.Options))
        {
            var apiLogs = await db.ApiLogs.AsNoTracking().ToListAsync();
            sinks = [.. apiLogs.Select(x => string.Join(" ", x.Endpoint, x.RequestPayload, x.ResponsePayload, x.ErrorMessage))];
        }
        lock (lines) sinks = [.. sinks, .. lines, .. bodies];
        Assert.NotEmpty(lines);
        foreach (var value in forbidden)
            Assert.DoesNotContain(sinks, sink => sink.Contains(value, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-230", "REPLY_WINDOW_CLOSED")][InlineData("-232", "REPLY_WINDOW_CLOSED")]
    [InlineData("-216", "ZALO_ACCESS_TOKEN_INVALID")][InlineData("-220", "ZALO_ACCESS_TOKEN_INVALID")]
    [InlineData("-32", "ZALO_RATE_LIMITED")]
    [InlineData("-211", "ZALO_QUOTA_EXCEEDED")][InlineData("-218", "ZALO_QUOTA_EXCEEDED")]
    [InlineData("-213", "ZALO_RECIPIENT_UNAVAILABLE")][InlineData("-217", "ZALO_RECIPIENT_UNAVAILABLE")]
    [InlineData("-227", "ZALO_RECIPIENT_UNAVAILABLE")][InlineData("-244", "ZALO_RECIPIENT_UNAVAILABLE")]
    [InlineData("-223", "ZALO_PERMISSION_DENIED")][InlineData("-221", "ZALO_PERMISSION_DENIED")]
    [InlineData("-224", "ZALO_PERMISSION_DENIED")][InlineData("-235", "ZALO_PERMISSION_DENIED")]
    [InlineData("-209", "ZALO_PERMISSION_DENIED")][InlineData("-212", "ZALO_PERMISSION_DENIED")]
    [InlineData("-320", "ZALO_PAYMENT_UNAVAILABLE")][InlineData("-321", "ZALO_PAYMENT_UNAVAILABLE")]
    [InlineData("-234", "ZALO_NIGHT_RESTRICTION")]
    [InlineData("-201", "ZALO_INVALID_CONTENT")][InlineData("-210", "ZALO_INVALID_CONTENT")]
    [InlineData("-999", "ZALO_PROVIDER_REJECTED")]
    public async Task ProviderErrorCodeReturnsMappedApiCodeWithoutSavingMessageOrLeakingProviderText(string providerCode, string apiCode)
    {
        var seed = await SeedState(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":" + providerCode + ",\"message\":\"" + LeakProviderMessage + "\"}") }) };
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped(_ => System.Reflection.DispatchProxy.Create<IZaloOaOAuthService, LeakTokenProxy>())));
        using var client = host.CreateClient();
        var result = await Send(client, seed.Id, Guid.NewGuid(), text: LeakText);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.Contains(apiCode, result.Body);
        Assert.DoesNotContain(LeakProviderMessage, result.Body);
        Assert.Equal(1, handler.Posts);
        await using var db = new AppDbContext(database.Options);
        Assert.Equal(0, await db.PageMessages.CountAsync(x => x.PageConversationId == seed.Id));
        Assert.Equal(ZaloOaOutboundStatus.Failed, (await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id)).Status);
    }
}
