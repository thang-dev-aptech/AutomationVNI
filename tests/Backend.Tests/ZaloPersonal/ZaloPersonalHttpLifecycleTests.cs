using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Backend.Shared.PageMessage;
using Backend.Shared.SocialPublish;
using Backend.Shared.Middleware;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloPersonalHttpLifecycleTests
{
    [Fact]
    public async Task AdminPairingDeviceUidRevocationAndApiLogsUseSafeBoundaries()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var options = database.Options;
        var userId = Guid.NewGuid();
        var host = await new HostBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices(services =>
            {
                services.AddScoped(_ => new AppDbContext(options));
                services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.Configure<SocialPublishOptions>(_ => { });
                services.AddScoped<IFacebookPageMessagingProvider>(_ => null!);
                services.AddScoped<IConversationAssignmentPort, NoopAssignment>();
                services.AddScoped<IConversationCustomerLinkPort, NoopCustomerLink>();
                services.AddScoped<PageMessageIngestor>();
                services.AddScoped<IZaloOaPageMessageIngestor>(sp => sp.GetRequiredService<PageMessageIngestor>());
                services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
                services.AddScoped<IZaloPersonalPeopleStore, EfZaloPersonalPeopleStore>();
                services.AddScoped<ZaloPersonalService>();
                services.AddAuthentication("TestJwt")
                    .AddScheme<AuthenticationSchemeOptions, TestJwtHandler>("TestJwt", _ => { })
                    .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
                services.AddAuthorization();
                services.AddZaloPersonalPairerAuthorization();
                services.AddRateLimiter(ZaloPersonalPairingRateLimit.Configure);
                services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
            });
            web.Configure(app =>
            {
                app.Use(async (context, next) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Ip", out var ip))
                        context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                    await next(context);
                });
                app.UseRouting();
                app.UseMiddleware<ApiLogMiddleware>();
                app.UseRateLimiter();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });
        }).StartAsync();
        using var client = host.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");

        var codeResponse = await client.PostAsync("/api/zalo-personal/pairing-codes", null);
        Assert.Equal(HttpStatusCode.OK, codeResponse.StatusCode);
        var codePayload = JsonDocument.Parse(await codeResponse.Content.ReadAsStringAsync());
        var code = codePayload.RootElement.GetProperty("data").GetProperty("code").GetString()!;
        Assert.True(code.Length >= 16);
        var typedCode = $" {code[..8].ToLowerInvariant()}-{code[8..]} ";
        var body = new { code = typedCode, zaloUserId = "pipeline-uid", displayName = "Pipeline User", deviceName = "Browser" };
        var pairedResponse = await client.PostAsJsonAsync("/api/zalo-personal/pair", body);
        Assert.Equal(HttpStatusCode.OK, pairedResponse.StatusCode);
        var pairPayload = JsonDocument.Parse(await pairedResponse.Content.ReadAsStringAsync());
        var token = pairPayload.RootElement.GetProperty("data").GetProperty("deviceToken").GetString()!;
        var channelId = pairPayload.RootElement.GetProperty("data").GetProperty("channelId").GetGuid();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "manager-jwt");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/zalo-personal/pairing-codes", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/zalo-personal/devices/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/zalo-personal/accounts/{Guid.NewGuid()}")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var accounts = await client.GetStringAsync("/api/zalo-personal/accounts");
        Assert.Contains(channelId.ToString(), accounts);
        Assert.DoesNotContain(code, accounts);
        Assert.DoesNotContain(token, accounts);
        string tokenHash;
        string codeHash;
        using (var db = new AppDbContext(options))
        {
            var saved = await db.ZaloPersonalDevices.AsNoTracking().SingleAsync();
            Assert.NotEqual(token, saved.TokenHash);
            Assert.Equal(64, saved.TokenHash.Length);
            tokenHash = saved.TokenHash;
            codeHash = await db.ZaloPersonalPairingCodes.AsNoTracking().Select(x => x.CodeHash).SingleAsync();
        }
        Assert.DoesNotContain(tokenHash, accounts);
        Assert.DoesNotContain(codeHash, accounts);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var emptyChats = await client.GetStringAsync("/api/zalo-personal/chats");
        Assert.Contains("[]", emptyChats);
        Assert.DoesNotContain(tokenHash, emptyChats);
        Assert.DoesNotContain(codeHash, emptyChats);
        var replaceChats = await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid",
            chats = new[] { new { threadId = "selected-1", isGroup = false, name = "Selected" } }
        });
        Assert.Equal(HttpStatusCode.OK, replaceChats.StatusCode);
        var selectedChats = await client.GetStringAsync("/api/zalo-personal/chats");
        Assert.Contains("selected-1", selectedChats);
        Assert.DoesNotContain(tokenHash, selectedChats);
        Assert.DoesNotContain(codeHash, selectedChats);
        var incoming = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "message", messageId = "incoming-mid-1", threadId = "selected-1", isGroup = false,
                senderId = "customer-uid", senderName = "Customer", isSelf = false,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "private body",
                contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Equal(HttpStatusCode.OK, incoming.StatusCode);
        Assert.Contains("accepted", await incoming.Content.ReadAsStringAsync());
        using (var db = new AppDbContext(options))
        {
            var saved = await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "incoming-mid-1");
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == saved.PageConversationId);
            Assert.Equal("private body", saved.Text);
            // Hội thoại có từ lúc gửi danh sách chat nên mang tên chat trong Zalo, không phải tên người gửi.
            Assert.Equal("Selected", conversation.ParticipantName);
            Assert.Equal(1, conversation.UnreadCount);
        }
        using (var db = new AppDbContext(options))
        {
            var selectedAt = await db.ZaloPersonalSelectedChats.AsNoTracking().Select(x => x.SelectedAt).SingleAsync();
            var historical = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
            {
                zaloUserId = "pipeline-uid",
                messages = new[] { new
                {
                    type = "message", messageId = "historical-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false,
                    sentAt = new DateTimeOffset(selectedAt.AddMinutes(-6), TimeSpan.Zero).ToUnixTimeMilliseconds(),
                    text = "history", contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null
                } }
            });
            Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
            var tardyNew = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
            {
                zaloUserId = "pipeline-uid",
                messages = new[] { new
                {
                    type = "message", messageId = "tardy-new-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false,
                    sentAt = new DateTimeOffset(selectedAt.AddMinutes(1), TimeSpan.Zero).ToUnixTimeMilliseconds(),
                    text = "late arrival", contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null
                } }
            });
            Assert.Equal(HttpStatusCode.OK, tardyNew.StatusCode);
            // Tiện ích tự thêm chat khi thấy tin đầu tiên rồi mới báo CRM: tin ngay trước lúc chọn vẫn là tin mới.
            var justBefore = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
            {
                zaloUserId = "pipeline-uid",
                messages = new[] { new
                {
                    type = "message", messageId = "just-before-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false,
                    sentAt = new DateTimeOffset(selectedAt.AddMinutes(-1), TimeSpan.Zero).ToUnixTimeMilliseconds(),
                    text = "first live message", contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null
                } }
            });
            Assert.Equal(HttpStatusCode.OK, justBefore.StatusCode);
        }
        using (var db = new AppDbContext(options))
        {
            var historical = await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "historical-mid");
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == historical.PageConversationId);
            Assert.True(historical.IsRead);
            Assert.False((await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "just-before-mid")).IsRead);
            Assert.Equal(3, conversation.UnreadCount);
        }
        var selfMessage = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "message", messageId = "self-mid", threadId = "selected-1", isGroup = false,
                senderId = "pipeline-uid", senderName = "Me", isSelf = true,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "sent elsewhere", contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Equal(HttpStatusCode.OK, selfMessage.StatusCode);
        var duplicate = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "message", messageId = "self-mid", threadId = "selected-1", isGroup = false,
                senderId = "pipeline-uid", senderName = "Me", isSelf = true,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "sent elsewhere", contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Contains("duplicate", await duplicate.Content.ReadAsStringAsync());
        using (var db = new AppDbContext(options))
        {
            var self = await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "self-mid");
            var conversation = await db.PageConversations.AsNoTracking().SingleAsync(x => x.Id == self.PageConversationId);
            Assert.True(self.IsFromPage);
            Assert.Equal("selected-1", self.RecipientExternalId);
            // Đã trả lời trên Zalo thì hội thoại là đã đọc, như khi trả lời trong CRM.
            Assert.Equal(0, conversation.UnreadCount);
            Assert.NotNull(conversation.LastPageMessageAt);
        }
        var recallBefore = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "recall", messageId = "recalled-before-mid", threadId = "selected-1", isGroup = false,
                senderId = "customer-uid", senderName = "Customer", isSelf = false,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = (string?)null, contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Equal(HttpStatusCode.OK, recallBefore.StatusCode);
        var lateOriginal = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "message", messageId = "recalled-before-mid", threadId = "selected-1", isGroup = false,
                senderId = "customer-uid", senderName = "Customer", isSelf = false,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "must stay hidden", contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Contains("duplicate", await lateOriginal.Content.ReadAsStringAsync());
        var recallExisting = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "recall", messageId = "incoming-mid-1", threadId = "selected-1", isGroup = false,
                senderId = "customer-uid", senderName = "Customer", isSelf = false,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = (string?)null, contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Equal(HttpStatusCode.OK, recallExisting.StatusCode);
        using (var db = new AppDbContext(options))
        {
            Assert.Equal("Tin nhắn đã được thu hồi", (await db.PageMessages.AsNoTracking()
                .SingleAsync(x => x.ExternalMessageId == "recalled-before-mid")).Text);
            var recalled = await db.PageMessages.AsNoTracking().SingleAsync(x => x.ExternalMessageId == "incoming-mid-1");
            Assert.Equal("Tin nhắn đã được thu hồi", recalled.Text);
            Assert.Null(recalled.AttachmentsJson);
        }
        var mixedBatch = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new object[]
            {
                new { type = "invalid-kind", messageId = "bad-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false, sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    text = "bad", contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null },
                new { type = "message", messageId = "mixed-good-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false, sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    text = "good", contentKind = "text", attachments = Array.Empty<object>(), quotedMessageId = (string?)null }
            }
        });
        Assert.Equal(HttpStatusCode.OK, mixedBatch.StatusCode);
        var mixedJson = await mixedBatch.Content.ReadAsStringAsync();
        Assert.Contains("invalid", mixedJson);
        Assert.Contains("accepted", mixedJson);

        var notSelected = await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "pipeline-uid",
            messages = new[] { new
            {
                type = "message", messageId = "unselected-mid", threadId = "not-selected", isGroup = false,
                senderId = "customer-uid", senderName = "Customer", isSelf = false,
                sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "discard", contentKind = "text",
                attachments = Array.Empty<object>(), quotedMessageId = (string?)null
            } }
        });
        Assert.Equal(HttpStatusCode.OK, notSelected.StatusCode);
        Assert.Contains("not-selected", await notSelected.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/zalo-personal/messages", new
        {
            zaloUserId = "different-uid", messages = Array.Empty<object>()
        })).StatusCode);
        using (var db = new AppDbContext(options))
            Assert.False(await db.PageMessages.AnyAsync(x => x.ExternalMessageId == "unselected-mid"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "", isGroup = false, name = "Empty id" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "nul\0id", isGroup = false, name = "NUL" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = new string('t', 301), isGroup = false, name = "Long id" } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = new[] { new { threadId = "thread", isGroup = false, name = new string('n', 201) } }
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = new string('u', 201) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/zalo-personal/chats", new
        {
            zaloUserId = "pipeline-uid", chats = Enumerable.Range(0, 501).Select(i => new { threadId = $"t-{i}", isGroup = false, name = "Chat" }).ToArray()
        })).StatusCode);
        var mismatch = await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = "wrong-uid" });
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.StatusCode);
        using (var db = new AppDbContext(options))
            Assert.Null(await db.ZaloPersonalDevices.Select(x => x.LastSeenAt).SingleAsync());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var secondDeviceCode = await client.PostAsync("/api/zalo-personal/pairing-codes", null);
        var secondCodeJson = JsonDocument.Parse(await secondDeviceCode.Content.ReadAsStringAsync());
        using var secondPairRequest = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-personal/pair")
        {
            Content = JsonContent.Create(new
            {
                code = secondCodeJson.RootElement.GetProperty("data").GetProperty("code").GetString(),
                zaloUserId = "pipeline-uid", displayName = "Pipeline User", deviceName = "Second device"
            })
        };
        secondPairRequest.Headers.Add("X-Test-Ip", "203.0.113.10");
        var secondPair = await client.SendAsync(secondPairRequest);
        var secondToken = JsonDocument.Parse(await secondPair.Content.ReadAsStringAsync())
            .RootElement.GetProperty("data").GetProperty("deviceToken").GetString()!;
        using (var firstDeviceClient = host.GetTestClient())
        using (var secondDeviceClient = host.GetTestClient())
        {
            firstDeviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            secondDeviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secondToken);
            var simultaneous = new
            {
                zaloUserId = "pipeline-uid",
                messages = new[] { new
                {
                    type = "message", messageId = "two-device-mid", threadId = "selected-1", isGroup = false,
                    senderId = "customer-uid", senderName = "Customer", isSelf = false,
                    sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), text = "one row", contentKind = "text",
                    attachments = Array.Empty<object>(), quotedMessageId = (string?)null
                } }
            };
            await Task.WhenAll(firstDeviceClient.PostAsJsonAsync("/api/zalo-personal/messages", simultaneous),
                secondDeviceClient.PostAsJsonAsync("/api/zalo-personal/messages", simultaneous));
        }
        using (var db = new AppDbContext(options))
            Assert.Equal(1, await db.PageMessages.CountAsync(x => x.ExternalMessageId == "two-device-mid"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var conversationId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/CrmInbox/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/CrmInbox/channel-activity")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/CrmInbox/filter", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/CrmInbox/message/{conversationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/CrmInbox/message/{conversationId}/customer")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/Campaign")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/Campaign/{conversationId}")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var replay = await client.PostAsJsonAsync("/api/zalo-personal/pair", body);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var deviceId = await ReadDeviceIdAsync(options);
        var revoked = await client.DeleteAsync($"/api/zalo-personal/devices/{deviceId}");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/zalo-personal/heartbeat", new { zaloUserId = "pipeline-uid" })).StatusCode);

        const string expiredCode = "ABCD2345EFGH6789";
        using (var db = new AppDbContext(options))
        {
            db.ZaloPersonalPairingCodes.Add(new Backend.Modules.PageMessage.Domain.ZaloPersonal.ZaloPersonalPairingCodeModel
            {
                Id = Guid.NewGuid(), CodeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expiredCode))),
                CreatedByUserId = userId, ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "none");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = expiredCode, zaloUserId = "expired", displayName = "x", deviceName = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "x" })).StatusCode);
        // Đã dùng 4 lượt ở trên (ghép, dùng lại, hết hạn, thiếu trường).
        for (var attempt = 4; attempt < ZaloPersonalPairingRateLimit.PermitPerMinute; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "wrong", zaloUserId = "wrong", displayName = "x", deviceName = "x" })).StatusCode);
        Assert.Equal((HttpStatusCode)429,
            (await client.PostAsJsonAsync("/api/zalo-personal/pair", new { code = "wrong-again", zaloUserId = "wrong", displayName = "x", deviceName = "x" })).StatusCode);
        // Người khác (địa chỉ khác) vẫn ghép nối được khi một địa chỉ đã hết lượt.
        using (var otherCaller = new HttpRequestMessage(HttpMethod.Post, "/api/zalo-personal/pair")
               { Content = JsonContent.Create(new { code = "wrong", zaloUserId = "wrong", displayName = "x", deviceName = "x" }) })
        {
            otherCaller.Headers.Add("X-Test-Ip", "203.0.113.9");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(otherCaller)).StatusCode);
        }

        await host.StopAsync();
        host.Dispose();
        using var logDb = new AppDbContext(options);
        var logs = await logDb.ApiLogs.AsNoTracking().ToListAsync();
        Assert.NotEmpty(logs);
        var serializedLogs = JsonSerializer.Serialize(logs);
        Assert.DoesNotContain(code, serializedLogs);
        Assert.DoesNotContain(token, serializedLogs);
        Assert.DoesNotContain(tokenHash, serializedLogs);
        Assert.DoesNotContain(codeHash, serializedLogs);
        Assert.DoesNotContain("private body", serializedLogs);
        Assert.DoesNotContain("pipeline-uid", serializedLogs);
        Assert.DoesNotContain("incoming-mid-1", serializedLogs);
        Assert.All(logs, entry =>
        {
            Assert.DoesNotContain(code, entry.Endpoint ?? string.Empty);
            Assert.DoesNotContain(token, entry.Endpoint ?? string.Empty);
            Assert.DoesNotContain(code, entry.ErrorMessage ?? string.Empty);
            Assert.DoesNotContain(token, entry.ErrorMessage ?? string.Empty);
            Assert.Null(entry.RequestPayload);
            Assert.Null(entry.ResponsePayload);
            Assert.DoesNotContain(token, entry.UserAgent ?? string.Empty);
        });
    }

    private static async Task<Guid> ReadDeviceIdAsync(DbContextOptions<AppDbContext> options)
    {
        await using var db = new AppDbContext(options);
        return await db.ZaloPersonalDevices.OrderBy(x => x.CreatedAt).Select(x => x.Id).FirstAsync();
    }

    private sealed class TestJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers.Authorization.ToString();
            if (value is not ("Bearer admin-jwt" or "Bearer manager-jwt")) return Task.FromResult(AuthenticateResult.NoResult());
            var role = value == "Bearer admin-jwt" ? "Admin" : "ContentManager";
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class NoopAssignment : IConversationAssignmentPort
    {
        public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class NoopCustomerLink : IConversationCustomerLinkPort
    {
        public Task<Guid> LinkParticipantAsync(Backend.Modules.SocialChannel.Enums.SocialPlatform platform,
            Guid socialChannelId, string participantExternalId, string? participantName, string? avatarUrl,
            CancellationToken ct) => Task.FromResult(Guid.Empty);

        public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId,
            CancellationToken ct) => Task.CompletedTask;
    }
}
