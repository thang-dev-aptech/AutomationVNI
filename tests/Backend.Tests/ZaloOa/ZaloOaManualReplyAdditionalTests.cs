using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using Backend.Data;
using Backend.Modules.Crm.MockMessaging.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed partial class ZaloOaManualReplyApiTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
    private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(FixedNow); }

    private async Task<(Guid Id, string Recipient)> SeedReply(TimeSpan age, string evidence = "direct", bool group = false)
    {
        var channel = Guid.NewGuid(); var id = Guid.NewGuid(); var oa = "oa-" + channel; var recipient = "user-" + id;
        await using var db = new AppDbContext(database.Options);
        db.SocialChannels.Add(new SocialChannelModel { Id = channel, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = oa, AccessToken = "", IsActive = true });
        db.PageConversations.Add(new PageConversationModel { Id = id, SocialChannelId = channel, ExternalConversationId = (group ? "zalo-group:" : "zalo-direct:") + recipient, ParticipantExternalId = recipient, ConversationKind = group ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct, CreatedAt = FixedNow - age, LastCustomerMessageAt = FixedNow - age });
        if (!group && evidence != "missing") db.ZaloOaVerifiedInteractions.Add(new ZaloOaVerifiedInteractionModel { Id = Guid.NewGuid(), OaExternalId = evidence == "otheroa" ? "other" : oa, UserExternalId = evidence == "otheruid" ? "other" : recipient, Kind = evidence == "follow" ? ZaloOaVerifiedInteractionKind.Follow : ZaloOaVerifiedInteractionKind.DirectMessage, ProviderOccurredAt = FixedNow - age, CreatedAt = FixedNow - age });
        await db.SaveChangesAsync(); return (id, recipient);
    }

    private ReplyHost NewHost(TemporaryRoot root, ProviderHandler handler, Action<IServiceCollection>? extra = null)
    {
        var values = new Dictionary<string, string?> { ["ZaloOa:Enabled"] = "true", ["ZaloOa:AppId"] = "app", ["ZaloOa:AppSecret"] = "secret", ["ZaloOa:OaSecretKey"] = "oa-secret", ["ZaloOa:CallbackUrl"] = "https://app.test/callback", ["ZaloOa:AuthorizationUrl"] = "https://app.test/auth", ["ZaloOa:FrontendResultUrl"] = "https://app.test/result", ["ZaloOa:KeyRingPath"] = root.Path };
        return new ReplyHost(root.Path, database.ConnectionString, values, handler, true, services => { services.Replace(ServiceDescriptor.Singleton<TimeProvider>(new FixedClock())); extra?.Invoke(services); });
    }

    private static async Task<(HttpStatusCode Status, string Body)> Send(HttpClient client, Guid id, Guid? requestId = null, bool confirm = false, CancellationToken ct = default, string text = "hello", Guid? uncertainAttemptId = null, bool omitClientRequestId = false)
    {
        var payload = new Dictionary<string, object?> { ["text"] = text, ["confirmUncertain"] = confirm, ["uncertainAttemptId"] = uncertainAttemptId };
        if (!omitClientRequestId) payload["clientRequestId"] = requestId ?? Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{id}/send") { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "Admin");
        using var response = await client.SendAsync(request, ct); return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(172800, "direct", 200, "", 1)]
    [InlineData(172801, "direct", 400, "ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED", 0)]
    [InlineData(604800, "direct", 400, "REPLY_WINDOW_CLOSED", 0)]
    [InlineData(1, "missing", 400, "ZALO_DIRECT_INTERACTION_UNVERIFIED", 0)]
    [InlineData(1, "otheroa", 400, "ZALO_DIRECT_INTERACTION_UNVERIFIED", 0)]
    [InlineData(1, "otheruid", 400, "ZALO_DIRECT_INTERACTION_UNVERIFIED", 0)]
    [InlineData(1, "follow", 400, "ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED", 0)]
    public async Task FixedTimeAndEvidenceFailClosed(int seconds, string evidence, int status, string code, int calls)
    {
        var seed = await SeedReply(TimeSpan.FromSeconds(seconds), evidence); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient); await using var host = NewHost(root, handler); using var client = host.CreateClient();
        var result = await Send(client, seed.Id); Assert.Equal(status, (int)result.Status); Assert.Contains(code, result.Body); Assert.Equal(calls, handler.Posts);
    }

    [Fact]
    public async Task ZaloReplyRequiresNonEmptyClientRequestIdBeforeCreatingAttemptOrSending()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient); await using var host = NewHost(root, handler); using var client = host.CreateClient();

        foreach (var requestId in new Guid?[] { null, Guid.Empty })
        {
            var result = await Send(client, seed.Id, requestId, omitClientRequestId: requestId is null);
            Assert.Equal(HttpStatusCode.BadRequest, result.Status);
            Assert.Contains("ZALO_CLIENT_REQUEST_REQUIRED", result.Body);
            Assert.Contains("Thiếu mã yêu cầu gửi tin, hãy tải lại trang rồi gửi lại.", result.Body);
        }

        Assert.Equal(0, handler.Posts);
        await using var db = new AppDbContext(database.Options);
        Assert.Empty(await db.ZaloOaOutboundAttempts.Where(x => x.PageConversationId == seed.Id).ToListAsync());
    }

    [Theory]
    [InlineData("timeout")][InlineData("disconnect")][InlineData("500")][InlineData("bad")][InlineData("missing")]
    public async Task AmbiguousDeliveryBlocksReplayUntilConfirmed(string failure)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        handler.OnPost = (n, ct) => n > 1 ? Task.FromResult(Ok()) : failure switch {
            "timeout" => throw new TaskCanceledException(), "disconnect" => throw new HttpRequestException("broken"),
            "500" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }),
            "bad" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("bad") }),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":0,\"data\":{}}") }) };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var requestId = Guid.NewGuid();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id, requestId)).Body);
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id, requestId)).Body);
        Assert.Contains("ZALO_CLIENT_REQUEST_MISMATCH", (await Send(client, seed.Id, requestId, text: "different")).Body);
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body); Assert.Equal(1, handler.Posts);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid(), true)).Status); Assert.Equal(2, handler.Posts);
        await using var db = new AppDbContext(database.Options);
        Assert.Equal(1, await db.ZaloOaOutboundAttempts.CountAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Abandoned));
        Assert.True(await db.MessageActionLogs.AnyAsync(x => x.PageConversationId == seed.Id && x.PayloadJson == "ConfirmUncertain" && x.ActorUserId != null));
    }

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent("{\"error\":0,\"data\":{\"message_id\":\"mid-1\"}}") };

    [Fact]
    public async Task RefusedConnectionFailedRequestIsIdempotentAndNewRequestCanSend()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        handler.OnPost = (n, _) => n == 1 ? throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)) : Task.FromResult(Ok());
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var requestId = Guid.NewGuid();
        Assert.Contains("ZALO_CONNECTION_FAILED", (await Send(client, seed.Id, requestId)).Body);
        Assert.Contains("ZALO_CONNECTION_FAILED", (await Send(client, seed.Id, requestId)).Body);
        Assert.Contains("ZALO_CLIENT_REQUEST_MISMATCH", (await Send(client, seed.Id, requestId, text: "different")).Body);
        Assert.Equal(1, handler.Posts); Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id, Guid.NewGuid())).Status); Assert.Equal(2, handler.Posts);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task ConcurrentRequestsAcrossHostsSendOnce(bool separateHosts)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); using var root2 = new TemporaryRoot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProviderHandler(seed.Recipient) { OnPost = async (_, _) => { entered.TrySetResult(); await release.Task; return Ok(); } };
        await using var host = NewHost(root, handler); await using var second = NewHost(root2, handler); using var a = host.CreateClient(); using var b = separateHosts ? second.CreateClient() : host.CreateClient();
        var first = Send(a, seed.Id); await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var rest = Enumerable.Range(0, 7).Select(i => Send(i % 2 == 0 ? a : b, seed.Id)).ToArray();
        try { var results = await Task.WhenAll(rest).WaitAsync(TimeSpan.FromSeconds(20)); Assert.All(results, x => Assert.Equal(HttpStatusCode.BadRequest, x.Status)); }
        finally { release.TrySetResult(); }
        Assert.Equal(HttpStatusCode.OK, (await first).Status); Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task RequestCancellationDuringProviderCallStillRecordsSent()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProviderHandler(seed.Recipient) { OnPost = async (_, ct) => { entered.TrySetResult(); await release.Task; Assert.False(ct.IsCancellationRequested); return Ok(); } };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); using var cts = new CancellationTokenSource();
        var send = Send(client, seed.Id, ct: cts.Token); await entered.Task.WaitAsync(TimeSpan.FromSeconds(20)); cts.Cancel(); release.TrySetResult();
        try { await send; } catch (OperationCanceledException) { }
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = new AppDbContext(database.Options);
            if (await db.ZaloOaOutboundAttempts.AnyAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Sent && x.RecordedAt != null) && await db.PageMessages.AnyAsync(x => x.PageConversationId == seed.Id)) { Assert.Equal(1, handler.Posts); return; }
            await Task.Delay(100);
        }
        Assert.Fail("Không ghi đủ trạng thái Sent và PageMessage sau khi client ngắt.");
    }
    public class PortProxy : System.Reflection.DispatchProxy
    {
        public object Target = null!;
        public Func<string, object?[], object?>? Intercept;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            var result = Intercept?.Invoke(method!.Name, args ?? []);
            if (result is not null) return result;
            try { return method!.Invoke(Target, args); }
            catch (System.Reflection.TargetInvocationException ex) { throw ex.InnerException!; }
        }
    }

    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task DatabaseFailuresDoNotExposeErrorsOrChangeProviderCode(bool uncertain)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        handler.OnPost = (_, _) => Task.FromResult(new HttpResponseMessage(uncertain ? HttpStatusCode.InternalServerError : HttpStatusCode.OK) { Content = new StringContent(uncertain ? "{}" : "{\"error\":-32}") });
        await using var host = NewHost(root, handler, services =>
        {
            if (uncertain) services.Replace(ServiceDescriptor.Scoped<IZaloOaOutboundStore>(sp => {
                var proxy = System.Reflection.DispatchProxy.Create<IZaloOaOutboundStore, PortProxy>();
                var state = (PortProxy)(object)proxy; state.Target = new EfZaloOaOutboundStore(sp.GetRequiredService<AppDbContext>());
                state.Intercept = (name, args) => name == "FinishAsync" ? Task.FromException<bool>(new InvalidOperationException("PRIVATE_DATABASE_ERROR")) : null; return proxy; }));
            else {
                var descriptor = services.Last(x => x.ServiceType == typeof(IPageConversationStore));
                services.Replace(ServiceDescriptor.Scoped<IPageConversationStore>(sp => {
                    var proxy = System.Reflection.DispatchProxy.Create<IPageConversationStore, PortProxy>(); var state = (PortProxy)(object)proxy;
                    state.Target = ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!);
                    state.Intercept = (name, args) => name == "AddActionLogAsync" ? Task.FromException(new InvalidOperationException("PRIVATE_DATABASE_ERROR")) : null; return proxy; }));
            }
        });
        using var client = host.CreateClient(); var result = await Send(client, seed.Id);
        Assert.Contains(uncertain ? "ZALO_DELIVERY_UNCERTAIN" : "ZALO_RATE_LIMITED", result.Body);
        Assert.DoesNotContain("PRIVATE_DATABASE_ERROR", result.Body); Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task ClaimUsesNonCancelableTokenAndCancellationDoesNotPreventSending(bool confirm)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); using var cts = new CancellationTokenSource();
        if (confirm) { await using var db = new AppDbContext(database.Options); var channel = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync(); db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel { Id = Guid.NewGuid(), PageConversationId = seed.Id, SocialChannelId = channel, ContentHash = "old", EncryptedContent = "cipher", Status = ZaloOaOutboundStatus.Uncertain, StartedAt = FixedNow, CreatedAt = FixedNow }); await db.SaveChangesAsync(); }
        var handler = new ProviderHandler(seed.Recipient); var observed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped<IZaloOaOutboundStore>(sp => {
            var proxy = System.Reflection.DispatchProxy.Create<IZaloOaOutboundStore, PortProxy>(); var state = (PortProxy)(object)proxy;
            state.Target = new EfZaloOaOutboundStore(sp.GetRequiredService<AppDbContext>());
            state.Intercept = (name, args) => { if (name == (confirm ? "ConfirmAndClaimAsync" : "ClaimAsync")) { observed.TrySetResult((CancellationToken)args[^1]!); cts.Cancel(); } return null; }; return proxy; })));
        using var client = host.CreateClient(); var sending = Send(client, seed.Id, confirm: confirm, ct: cts.Token);
        Assert.False((await observed.Task.WaitAsync(TimeSpan.FromSeconds(20))).CanBeCanceled);
        try { await sending; } catch (OperationCanceledException) { }
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline) { await using var db = new AppDbContext(database.Options); if (await db.ZaloOaOutboundAttempts.AnyAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Sent && x.RecordedAt != null)) { Assert.Equal(1, handler.Posts); return; } await Task.Delay(100); }
        Assert.Fail("Lượt gửi chưa hoàn tất sau huỷ tại claim.");
    }

    [Fact]
    public void ManualGatewayDependencyBoundariesAndResolverFailClosed()
    {
        var assemblies = new[] { typeof(ZaloOaManualReplyService).Assembly, typeof(ZaloOaMessagingGateway).Assembly, typeof(PageMessageController).Assembly };
        void Check(Type port, Type expected)
        {
            var consumers = assemblies.SelectMany(a => a.GetTypes()).Where(t => t.IsClass && !t.IsAbstract && t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == port))).ToArray();
            Assert.Equal(new[] { expected }, consumers);
        }
        Check(typeof(IZaloOaManualGateway), typeof(ZaloOaManualReplyService));
        Check(typeof(IZaloOaMessagingClient), typeof(ZaloOaMessagingGateway));
        Check(typeof(IZaloOaManualReplyService), typeof(PageMessageController));
        var resolver = new MessagingGatewayResolver([], new LiveOnlyModePolicy());
        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(new SocialChannelModel { Platform = SocialPlatform.Zalo }));
    }
    [Theory]
    [InlineData("disabled")][InlineData("-403")][InlineData("-237")][InlineData("500")][InlineData("different")]
    public async Task GroupPermissionFailureNeverCallsSendEndpoint(string kind)
    {
        var seed = await SeedReply(TimeSpan.FromDays(30), group: true); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnGroup = () => kind switch {
            "-403" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":-403}") },
            "-237" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":-237}") },
            "500" => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { error = 0, data = new { group_info = new { group_id = kind == "different" ? "other" : seed.Recipient, status = kind == "disabled" ? "disabled" : "enabled" } } }) } } };
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, seed.Id)).Status); Assert.Equal(0, handler.Posts);
    }

    [Fact]
    public async Task TwoConfirmationsOfUncertainAttemptSendOnlyOnce()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProviderHandler(seed.Recipient) { OnPost = async (n, _) => { if (n == 1) return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }; entered.TrySetResult(); await release.Task; return Ok(); } };
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        Assert.Contains("ZALO_DELIVERY_UNCERTAIN", (await Send(client, seed.Id)).Body);
        var first = Send(client, seed.Id, Guid.NewGuid(), true); await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try { Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, seed.Id, Guid.NewGuid(), true)).Status); }
        finally { release.TrySetResult(); }
        Assert.Equal(HttpStatusCode.OK, (await first).Status); Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public async Task MissingAccessTokenMakesNoProviderRequest()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped<IZaloOaOAuthService, ZaloOaOAuthService>()));
        using var client = host.CreateClient(); Assert.Contains("ZALO_RECONNECT_REQUIRED", (await Send(client, seed.Id)).Body); Assert.Equal(0, handler.Posts);
    }
    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task RealOAuthReconnectAndRejectedTokenStaySafe(bool reconnect)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient) { OnPost = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":-216}") }) };
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Scoped<IZaloOaOAuthService, ZaloOaOAuthService>()));
        using var client = host.CreateClient();
        using (var scope = host.Services.CreateScope())
        {
            var protector = scope.ServiceProvider.GetRequiredService<IZaloOaSecretProtector>();
            await using var db = new AppDbContext(database.Options);
            var channel = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync();
            db.ZaloOaTokens.Add(new ZaloOaTokenModel { Id = Guid.NewGuid(), SocialChannelId = channel, EncryptedAccessToken = protector.ProtectToken("private-token"), EncryptedRefreshToken = protector.ProtectToken("private-refresh"), AccessTokenExpiresAt = FixedNow.AddHours(2), Version = 3, NeedsReconnect = reconnect });
            await db.SaveChangesAsync();
        }
        var response = await Send(client, seed.Id);
        Assert.Contains(reconnect ? "ZALO_RECONNECT_REQUIRED" : "ZALO_ACCESS_TOKEN_INVALID", response.Body);
        Assert.Equal(reconnect ? 0 : 1, handler.Posts);
        if (!reconnect) { await using var db = new AppDbContext(database.Options); var channel = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync(); var token = await db.ZaloOaTokens.SingleAsync(x => x.SocialChannelId == channel); Assert.Equal(FixedNow, token.AccessTokenExpiresAt); Assert.Equal(3, token.Version); }
    }

    [Fact]
    public async Task BothGenericServiceMethodsRejectZaloWithoutGatewayCall()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        using var scope = host.Services.CreateScope(); var service = scope.ServiceProvider.GetRequiredService<PageMessageService>();
        await Assert.ThrowsAsync<ZaloReplyPolicyException>(() => service.SendAsync(seed.Id, new SendPageMessageRequest { Text = "hello" }));
        await Assert.ThrowsAsync<ZaloReplyPolicyException>(() => service.SendWithMessageIdAsync(seed.Id, new SendPageMessageRequest { Text = "hello" }));
        Assert.Equal(0, handler.Posts);
    }

    private sealed class MockMode : IMessagingModePolicy { public MessagingMode ModeFor(SocialChannelModel channel) => MessagingMode.Mock; }

    [Fact]
    public async Task MockModeCannotReachLiveZalo()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler, services => services.Replace(ServiceDescriptor.Singleton<IMessagingModePolicy, MockMode>()));
        using var client = host.CreateClient(); Assert.Contains("ZALO_OA_DISABLED", (await Send(client, seed.Id)).Body); Assert.Equal(0, handler.Posts);
    }

    [Fact]
    public void UnusedReplyPolicyWasRemovedFromConstructors()
    {
        Assert.DoesNotContain(typeof(PageConversationCommands).GetConstructors().SelectMany(x => x.GetParameters()), p => p.ParameterType == typeof(IPageMessageReplyPolicy));
        Assert.DoesNotContain(typeof(PageMessageService).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SelectMany(x => x.GetParameters()), p => p.ParameterType == typeof(IPageMessageReplyPolicy));
    }

    [Fact]
    public void TemporaryKeyRingIsUniqueAndRemoved()
    {
        string first; using (var root = new TemporaryRoot()) { first = root.Path; using var other = new TemporaryRoot(); Assert.NotEqual(first, other.Path); Assert.True(Directory.Exists(first)); }
        Assert.False(Directory.Exists(first));
    }
    [Fact]
    public async Task MockIncomingDoesNotAcceptZaloChannel()
    {
        var seed = await SeedReply(TimeSpan.FromMinutes(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler, services => services.Configure<CrmMockMessagingOptions>(o => o.Enabled = true));
        using var client = host.CreateClient(); using var scope = host.Services.CreateScope();
        var incoming = scope.ServiceProvider.GetRequiredService<CrmMockIncomingService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => incoming.IngestMockCustomerMessageAsync(seed.Id, "hello"));
        Assert.Equal(0, handler.Posts);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task EchoBeforeOrDuringProviderResponseProducesOneMessageAndOneLog(bool concurrent)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProviderHandler(seed.Recipient) { OnPost = async (_, _) => { entered.TrySetResult(); await release.Task; return Ok(); } };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var sending = Send(client, seed.Id);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            using var scope = host.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
            var channel = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == conversation.SocialChannelId);
            var ingest = scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>().IngestAsync(new ZaloOaIncomingMessage(channel.Id, channel.ExternalPageId, ZaloOaIncomingMessageKind.Direct, seed.Recipient, channel.ExternalPageId, null, "hello", null, "mid-1", FixedNow, true, true), default);
            if (concurrent) release.TrySetResult();
            await ingest;
        }
        finally { release.TrySetResult(); }
        Assert.Equal(HttpStatusCode.OK, (await sending).Status);
        await using var check = new AppDbContext(database.Options);
        Assert.Equal(1, await check.PageMessages.CountAsync(x => x.PageConversationId == seed.Id));
        Assert.Equal(1, await check.MessageActionLogs.CountAsync(x => x.PageConversationId == seed.Id && x.ActionType == MessageActionType.Reply));
    }

    [Theory]
    [InlineData("finish")][InlineData("record")][InlineData("log")]
    public async Task RecoveryCompletesIndependentSentStepsOnce(string failure)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        var errors = 0;
        await using var host = NewHost(root, handler, services =>
        {
            if (failure is "finish" or "log") services.Replace(ServiceDescriptor.Scoped<IZaloOaOutboundStore>(sp => {
                var proxy = System.Reflection.DispatchProxy.Create<IZaloOaOutboundStore, PortProxy>(); var state = (PortProxy)(object)proxy;
                state.Target = new EfZaloOaOutboundStore(sp.GetRequiredService<AppDbContext>());
                state.Intercept = (name, args) => {
                    if (failure == "finish" && name == "FinishAsync" && (ZaloOaOutboundStatus)args[1]! == ZaloOaOutboundStatus.Sent && Interlocked.Increment(ref errors) == 1) return Task.FromException<bool>(new InvalidOperationException("db"));
                    if (failure == "log" && name == "RecordSuccessLogAsync" && Interlocked.Increment(ref errors) == 1) return Task.FromException(new InvalidOperationException("db"));
                    return null;
                }; return proxy; }));
            if (failure == "record")
            {
                var descriptor = services.Last(x => x.ServiceType == typeof(IPageMessageEchoRecorder));
                services.Replace(ServiceDescriptor.Scoped<IPageMessageEchoRecorder>(sp => {
                    var proxy = System.Reflection.DispatchProxy.Create<IPageMessageEchoRecorder, PortProxy>(); var state = (PortProxy)(object)proxy;
                    state.Target = descriptor.ImplementationFactory!(sp);
                    state.Intercept = (name, args) => name == "RecordAsync" && Interlocked.Increment(ref errors) == 1 ? Task.FromException<PageConversationResponse>(new InvalidOperationException("db")) : null; return proxy; }));
            }
        });
        using var client = host.CreateClient(); Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status);
        using (var scope = host.Services.CreateScope())
        {
            var recovery = scope.ServiceProvider.GetRequiredService<ZaloOaOutboundRecovery>();
            await recovery.RunAsync(FixedNow.AddMinutes(3), default); await recovery.RunAsync(FixedNow.AddMinutes(4), default);
        }
        await using var check = new AppDbContext(database.Options);
        var row = await check.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id);
        Assert.Equal(ZaloOaOutboundStatus.Sent, row.Status); Assert.NotNull(row.RecordedAt); Assert.NotNull(row.ReplyLoggedAt);
        Assert.Equal(1, await check.PageMessages.CountAsync(x => x.PageConversationId == seed.Id));
        Assert.Equal(1, await check.MessageActionLogs.CountAsync(x => x.PageConversationId == seed.Id && x.ActionType == MessageActionType.Reply && x.Success));
        Assert.Equal(1, handler.Posts);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task RecordingOldSentMessageKeepsNewerSnippetAndUsesGroupRecipient(bool group)
    {
        var seed = await SeedReply(TimeSpan.FromHours(1), group: group); using var root = new TemporaryRoot(); var handler = new ProviderHandler(seed.Recipient);
        await using var host = NewHost(root, handler); using var client = host.CreateClient();
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>(); var conversation = await db.PageConversations.SingleAsync(x => x.Id == seed.Id);
            var channel = await db.SocialChannels.SingleAsync(x => x.Id == conversation.SocialChannelId);
            conversation.LastMessageAt = FixedNow; conversation.Snippet = "newer"; conversation.UnreadCount = 4; await db.SaveChangesAsync();
            var store = scope.ServiceProvider.GetRequiredService<IZaloOaOutboundStore>();
            var claim = await store.ClaimAsync(seed.Id, channel.Id, null, "hash", "cipher", FixedNow.AddMinutes(-5), default);
            await store.FinishAsync(claim.Attempt!.Id, ZaloOaOutboundStatus.Sent, "old-message", "Sent", FixedNow.AddMinutes(-5), default);
            await scope.ServiceProvider.GetRequiredService<IPageMessageEchoRecorder>().RecordAsync(channel, conversation, "old-message", "old", () => { }, default);
        }
        await using var check = new AppDbContext(database.Options);
        var saved = await check.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
        Assert.Equal("newer", saved.Snippet); Assert.Equal(FixedNow, saved.LastMessageAt); Assert.Equal(4, saved.UnreadCount);
        Assert.Equal(seed.Recipient, (await check.PageMessages.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id)).RecipientExternalId);
    }
    [Fact]
    public async Task EchoBeforeUncertainResponseReturnsSuccessAndLogsOnce()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var handler = new ProviderHandler(seed.Recipient); ReplyHost? running = null;
        handler.OnPost = async (_, _) =>
        {
            using var scope = running!.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var conv = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == seed.Id);
            var channel = await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == conv.SocialChannelId);
            await scope.ServiceProvider.GetRequiredService<IZaloOaPageMessageIngestor>().IngestAsync(new ZaloOaIncomingMessage(channel.Id, channel.ExternalPageId, ZaloOaIncomingMessageKind.Direct, seed.Recipient, channel.ExternalPageId, null, "hello", null, "echo-early", FixedNow, true, true), default);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };
        };
        await using var host = NewHost(root, handler); running = host; using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Send(client, seed.Id)).Status);
        await using var check = new AppDbContext(database.Options);
        var row = await check.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id);
        Assert.Equal(ZaloOaOutboundStatus.Sent, row.Status); Assert.Equal("echo-early", row.ProviderMessageId);
        Assert.Equal(1, await check.MessageActionLogs.CountAsync(x => x.PageConversationId == seed.Id && x.ActionType == MessageActionType.Reply));
        Assert.Equal(1, handler.Posts);
    }
    [Fact]
    public async Task LateProviderResponsePreservesAbandonedAttemptAndRecordsMessage()
    {
        var seed = await SeedReply(TimeSpan.FromHours(1)); using var root = new TemporaryRoot();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProviderHandler(seed.Recipient) { OnPost = async (_, _) => { entered.TrySetResult(); await release.Task; return Ok(); } };
        await using var host = NewHost(root, handler); using var client = host.CreateClient(); var sending = Send(client, seed.Id);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            using var scope = host.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var channelId = await db.PageConversations.Where(x => x.Id == seed.Id).Select(x => x.SocialChannelId).SingleAsync();
            var store = scope.ServiceProvider.GetRequiredService<IZaloOaOutboundStore>();
            await store.ExpireSendingAsync(FixedNow.AddMinutes(1), default);
            var uncertainId = (await store.FindOpenAsync(seed.Id, default))!.Id;
            var next = await store.ConfirmAndClaimAsync(seed.Id, channelId, null, ZaloOaOutboundContentHash.Compute(seed.Id, "hello"), "cipher", Guid.NewGuid(), uncertainId, FixedNow.AddMinutes(3), default);
            Assert.Equal(ZaloOaOutboundClaimKind.Claimed, next.Kind);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(HttpStatusCode.OK, (await sending).Status);
        await using var check = new AppDbContext(database.Options);
        var old = await check.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == seed.Id && x.Status == ZaloOaOutboundStatus.Abandoned);
        Assert.Equal("mid-1", old.ProviderMessageId); Assert.NotNull(old.RecordedAt);
        Assert.Equal(1, await check.PageMessages.CountAsync(x => x.PageConversationId == seed.Id));
        Assert.Equal(1, await check.MessageActionLogs.CountAsync(x => x.PageConversationId == seed.Id && x.ActionType == MessageActionType.Reply && x.Success));
    }
}
