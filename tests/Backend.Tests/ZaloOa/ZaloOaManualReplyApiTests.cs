using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Backend.Data;
using Backend.Modules.Crm;
using Backend.Modules.Crm.Assignment;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.Integration;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloOa;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Modules.PageMessage.ZaloOa.Infrastructure;
using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users;
using Backend.Shared.Repositories;
using Backend.Shared.SocialPublish;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloOa;

public sealed partial class ZaloOaManualReplyApiTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Theory]
    [InlineData(1, false, false, "Admin", true, "None", false, 200, "", 1)]
    [InlineData(167, false, false, "Admin", true, "None", false, 400, "ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED", 0)]
    [InlineData(167, true, false, "Reviewer", true, "None", false, 200, "", 1)]
    [InlineData(169, true, false, "Admin", true, "None", false, 400, "REPLY_WINDOW_CLOSED", 0)]
    [InlineData(720, false, true, "Admin", true, "None", false, 200, "", 1)]
    [InlineData(1, false, false, "NoRole", true, "None", false, 403, "", 0)]
    [InlineData(1, false, false, "Admin", false, "None", false, 400, "ZALO_OA_DISABLED", 0)]
    [InlineData(1, false, false, "Admin", true, "Inactive", false, 400, "ZALO_RECONNECT_REQUIRED", 0)]
    [InlineData(1, false, false, "Admin", true, "Sending", false, 400, "ZALO_SEND_IN_PROGRESS", 0)]
    [InlineData(1, false, false, "Admin", true, "Uncertain", false, 400, "ZALO_DELIVERY_UNCERTAIN", 0)]
    [InlineData(1, false, false, "Admin", true, "Uncertain", true, 200, "", 1)]
    public async Task ManualReplyEnforcesPolicyAndAuthorization(int hours, bool acknowledge, bool group,
        string role, bool enabled, string existingState, bool confirm, int status, string error, int sends)
    {
        var channelId = Guid.NewGuid(); var conversationId = Guid.NewGuid();
        var oa = "oa-" + channelId.ToString("N"); var recipient = "recipient-" + conversationId.ToString("N");
        var past = DateTime.UtcNow.AddHours(-hours);
        await using (var db = new AppDbContext(database.Options))
        {
            db.SocialChannels.Add(new SocialChannelModel { Id = channelId, Platform = SocialPlatform.Zalo, PageName = "OA", ExternalPageId = oa, AccessToken = "", IsActive = existingState != "Inactive" });
            db.PageConversations.Add(new PageConversationModel { Id = conversationId, SocialChannelId = channelId, ExternalConversationId = "conversation-" + conversationId, ParticipantExternalId = recipient, ConversationKind = group ? ZaloConversationKind.GmfGroup : ZaloConversationKind.Direct, LastCustomerMessageAt = past, LastMessageAt = past, CreatedAt = past });
            if (!group) db.ZaloOaVerifiedInteractions.Add(new ZaloOaVerifiedInteractionModel { Id = Guid.NewGuid(), OaExternalId = oa, UserExternalId = recipient, Kind = ZaloOaVerifiedInteractionKind.DirectMessage, ProviderOccurredAt = past, CreatedAt = past });
            if (existingState is "Sending" or "Uncertain") db.ZaloOaOutboundAttempts.Add(new ZaloOaOutboundAttemptModel {
                Id = Guid.NewGuid(), PageConversationId = conversationId, SocialChannelId = channelId,
                ContentHash = "old", EncryptedContent = "cipher", Status = existingState == "Sending" ? ZaloOaOutboundStatus.Sending : ZaloOaOutboundStatus.Uncertain,
                StartedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var handler = new ProviderHandler(recipient);
        using var root = new TemporaryRoot();
        var values = new Dictionary<string, string?> { ["ZaloOa:Enabled"] = enabled.ToString(), ["ZaloOa:AppId"] = "app", ["ZaloOa:AppSecret"] = "secret", ["ZaloOa:CallbackUrl"] = "https://app.test/callback", ["ZaloOa:AuthorizationUrl"] = "https://app.test/auth", ["ZaloOa:FrontendResultUrl"] = "https://app.test/result", ["ZaloOa:KeyRingPath"] = root.Path };
        var options = database.Options;
        await using var host = new ReplyHost(root.Path, database.ConnectionString, values, handler, enabled);
        using var client = host.CreateClient();
        var requestId = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{conversationId}/send") { Content = JsonContent.Create(new { text = "  xin chào  ", acknowledgeFee = acknowledge, confirmUncertain = confirm, clientRequestId = requestId }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, body);
        if (error.Length > 0) Assert.Contains(error, body);
        Assert.Equal(sends, handler.Posts);
        if (sends == 1)
        {
            Assert.Equal(group ? "/v3.0/oa/group/message" : "/v3.0/oa/message/cs", handler.Path);
            Assert.Contains(group ? "group_id" : "user_id", handler.Body);
            Assert.Contains(recipient, handler.Body);
            Assert.Contains("xin ch", handler.Body);
            using var repeat = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{conversationId}/send") { Content = JsonContent.Create(new { text = "xin chào", clientRequestId = requestId }) };
            repeat.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
            using var repeated = await client.SendAsync(repeat);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            using var mismatch = new HttpRequestMessage(HttpMethod.Post, $"/api/PageMessage/{conversationId}/send") { Content = JsonContent.Create(new { text = "khác", clientRequestId = requestId }) };
            mismatch.Headers.Authorization = new AuthenticationHeaderValue("Test", role);
            using var mismatched = await client.SendAsync(mismatch);
            Assert.Equal(HttpStatusCode.BadRequest, mismatched.StatusCode);
            Assert.Contains("ZALO_CLIENT_REQUEST_MISMATCH", await mismatched.Content.ReadAsStringAsync());
            Assert.Equal(1, handler.Posts);
            await using var db = new AppDbContext(options);
            Assert.Equal(1, await db.PageMessages.CountAsync(x => x.PageConversationId == conversationId));
            Assert.Equal(confirm ? 2 : 1, await db.MessageActionLogs.CountAsync(x => x.PageConversationId == conversationId && x.ActionType == MessageActionType.Reply && x.Success));
            if (confirm)
            {
                var attempt = await db.ZaloOaOutboundAttempts.AsNoTracking().SingleAsync(x => x.PageConversationId == conversationId && x.ReplacesAttemptId != null);
                Assert.NotNull(attempt.ConfirmedByUserId);
                Assert.True(await db.MessageActionLogs.AnyAsync(x => x.PageConversationId == conversationId && x.PayloadJson == "ConfirmUncertain" && x.ActorUserId == attempt.ConfirmedByUserId));
            }
        }
    }

    private sealed class TemporaryRoot : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("zalo-manual-host-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class ReplyHost(string root, string connection, Dictionary<string, string?> values, ProviderHandler handler, bool enabled, Action<IServiceCollection>? configure = null)
        : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            values[HostDefaults.EnvironmentKey] = "Testing";
            values[HostDefaults.ContentRootKey] = root;
            values["ConnectionStrings:Default"] = connection;
            values["Jwt:SecretKey"] = "manual-reply-test-secret-key-32-chars";
            values["DevSeed:Enabled"] = "false";
            values["Seed:AdminEmail"] = "";
            values["Seed:ReviewerEmail"] = "";
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(values));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                if (enabled)
                {
                    services.Replace(ServiceDescriptor.Scoped(_ => System.Reflection.DispatchProxy.Create<IZaloOaOAuthService, OAuthProxy>()));
                    services.Replace(ServiceDescriptor.Singleton<IZaloOaMessagingClient>(new ZaloOaMessagingClient(new HttpClient(handler))));
                }
                configure?.Invoke(services);
                services.AddAuthentication(options => { options.DefaultAuthenticateScheme = "Test"; options.DefaultChallengeScheme = "Test"; options.DefaultForbidScheme = "Test"; })
                    .AddScheme<AuthenticationSchemeOptions, RoleHandler>("Test", _ => { });
            });
        }
    }

    public class OAuthProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name == "GetUsableAccessTokenAsync" ? Task.FromResult<string?>("token") : throw new NotSupportedException();
    }

    private sealed class ProviderHandler(string recipient) : HttpMessageHandler
    {
        public int Posts; public string? Path; public string? Body;
        public Func<int, CancellationToken, Task<HttpResponseMessage>>? OnPost;
        public Func<HttpResponseMessage>? OnGroup;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && OnGroup is not null) return OnGroup();
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { error = 0, data = new { group_info = new { group_id = recipient, status = "enabled" } } }) };
            var number = Interlocked.Increment(ref Posts); Path = request.RequestUri!.AbsolutePath; Body = await request.Content!.ReadAsStringAsync(ct);
            if (OnPost is not null) return await OnPost(number, ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"error":0,"data":{"message_id":"mid-1"}}""", Encoding.UTF8, "application/json") };
        }
    }

    private sealed class RoleHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers.Authorization.ToString().Replace("Test ", "");
            var claims = new[] { new Claim(ClaimTypes.Name, "actor"), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(role == "NoRole" ? "test:no-role" : ClaimTypes.Role, role) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }
}
