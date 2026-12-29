using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Shared.Middleware;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>
/// Hồ sơ chính chủ (kế hoạch 2026-12-16): bảng quy tắc số và ảnh, chặn dữ liệu cũ theo từng phần, ghi đúng kênh,
/// xoá khi ngắt kênh, chỉ Admin đọc được, nhật ký API không chứa số. Mọi số dưới đây là số giả.
/// </summary>
public sealed class ZaloPersonalProfileTests
{
    private const string FakeFull = "0912 345 678"; // số giả, đúng dạng di động VN
    private const string FakeE164 = "+84912345678";
    private const string Avatar = "https://s120-ava-talk.zadn.vn/a/b/c/avatar.jpg";

    // ── Bảng quy tắc mục 2 ──────────────────────────────────────────────────────
    [Theory]
    [InlineData(null, "missing", null)]
    [InlineData("", "missing", null)]
    [InlineData("   ", "missing", null)]
    [InlineData("0912345678", "full", FakeE164)]
    [InlineData("0912 345 678", "full", FakeE164)]
    [InlineData("0912.345.678", "full", FakeE164)]
    [InlineData("84912345678", "full", FakeE164)]
    [InlineData("+84 912 345 678", "full", FakeE164)]
    [InlineData("+84 (0) 912", "unverified", null)]
    [InlineData("091****678", "hidden", null)]
    [InlineData("0912xxx678", "hidden", null)]
    [InlineData("0912•••678", "hidden", null)]
    [InlineData("0912345678*", "hidden", null)] // còn đủ chữ số nhưng có dấu che: vẫn là ẩn
    [InlineData("XXXXXXXXXX", "hidden", null)]
    [InlineData("0912345678, 0987654321", "unverified", null)] // nhiều số
    [InlineData("0912345678 0987654321", "unverified", null)]
    [InlineData("091234567", "unverified", null)] // thiếu số
    [InlineData("0212345678", "unverified", null)] // số cố định
    [InlineData("84212345678", "unverified", null)]
    [InlineData("0112345678", "unverified", null)] // đầu số di động chỉ 3/5/7/8/9
    [InlineData("0312345678", "full", "+84312345678")] // số giả
    [InlineData("\uFEFF0912345678", "unverified", null)] // JavaScript trim bỏ U+FEFF, .NET thì không: cả hai coi là lạ
    [InlineData("+1 415 555 0100", "unverified", null)] // mã nước khác chưa hỗ trợ: không tự gán +84
    [InlineData("+0912345678", "unverified", null)]
    [InlineData("tel:0912345678", "unverified", null)]
    [InlineData("0912345678 so 1", "unverified", null)]
    [InlineData("٠٩١٢٣٤٥٦٧٨", "unverified", null)] // chữ số không phải ASCII
    [InlineData("0912345678​", "unverified", null)] // ký tự ẩn
    public void PhoneRulesMatchThePlanTable(string? raw, string status, string? e164)
    {
        var result = ZaloPersonalProfileRules.ClassifyPhone(raw);
        Assert.Equal(status, result.Status);
        Assert.Equal(e164, result.E164);
    }

    [Theory]
    [InlineData(Avatar, true)]
    [InlineData("https://s240-ava-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://s75-ava-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://ava-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://s120-ava-grp-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://s160-26-ava-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://s160-26-ava-grp-talk.zadn.vn/x.jpg", true)]
    [InlineData("https://s160-26-7-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://26-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://s160--ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://s1200-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://photo-talk.zadn.vn/x.jpg", false)]
    [InlineData("http://s120-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://s120-ava-talk.zadn.vn.evil.example/x.jpg", false)]
    [InlineData("https://evil.s120-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://user:pass@s120-ava-talk.zadn.vn/x.jpg", false)]
    [InlineData("https://s120-ava-talk.zadn.vn/x.jpg?sig=abc", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/204/x.jpg?key=aB3_x-9&time=1802891962", true)]
    [InlineData("https://s120-26-ava-grp-talk.zadn.vn/204/x.jpg?key=a&time=1802891962", true)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?time=1&key=a", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a&time=x", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a&time=1&zpw_sek=b", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?zpw_sek=b&key=a&time=1", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a&time=1#t", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a&time=1?key=a&time=1", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/x.jpg?key=a&time=1\n", false)]
    [InlineData("https://s120-26-ava-talk.zadn.vn/?key=a&time=1", false)]
    [InlineData("https://la.example.com/x.jpg?key=a&time=1", false)]
    [InlineData("https://s120-ava-talk.zadn.vn/x.jpg#t", false)]
    [InlineData("https://s120-ava-talk.zadn.vn:8443/x.jpg", false)]
    [InlineData("https://S120-AVA-TALK.zadn.vn/x.jpg", false)]
    [InlineData("https://s120-ava-talk.zadn.vn/", false)]
    [InlineData("https://s120-ava-talk.zadn.vn\\@evil.example/x.jpg", false)]
    [InlineData("data:image/png;base64,AAAA", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AvatarAcceptsOnlyExactZaloHostsOverHttpsWithNoParametersButThePhotoSignature(string? url, bool ok)
        => Assert.Equal(ok, ZaloPersonalProfileRules.ValidAvatarUrl(url));

    // ── Ghi vào cơ sở dữ liệu ───────────────────────────────────────────────────
    private static async Task<(EfZaloPersonalStore Store, Guid DeviceId, Guid ChannelId)> PairAsync(AppDbContext db, TimeProvider clock, string uid = "uid-profile")
    {
        var store = new EfZaloPersonalStore(db, clock);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = (await store.PairAsync(code.Code, uid, "Owner", "Device", default))!;
        var deviceId = await db.ZaloPersonalDevices.Where(x => x.SocialChannelId == paired.ChannelId && x.RevokedAt == null).Select(x => x.Id).FirstAsync();
        return (store, deviceId, paired.ChannelId);
    }

    private static ZaloPersonalProfileUpdate Full(DateTime at) => new(new(at, Avatar), new(at, ZaloPersonalPhoneStatus.Full, FakeE164));

    [Fact]
    public async Task EachPartKeepsTheNewestObservationAndRepeatsAreIdempotent()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var (store, deviceId, channelId) = await PairAsync(db, clock);
        var t0 = clock.GetUtcNow().UtcDateTime.AddMinutes(-10);

        Assert.Equal(new ZaloPersonalProfileWriteResult(true, true), await store.UpdateProfileAsync(deviceId, "uid-profile", Full(t0), default));
        var first = await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync();
        Assert.Equal((Avatar, "full", FakeE164, 1), (first.AvatarUrl, first.PhoneStatus, first.PhoneE164, first.Version));

        // Gửi lặp cùng dữ liệu: cùng kết quả, không tăng phiên bản.
        Assert.Equal(new ZaloPersonalProfileWriteResult(true, true), await store.UpdateProfileAsync(deviceId, "uid-profile", Full(t0), default));
        Assert.Equal(1, (await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync()).Version);

        // Số chuyển sang bị che: xoá số cũ.
        var t1 = t0.AddMinutes(1);
        await store.UpdateProfileAsync(deviceId, "uid-profile", new(null, new(t1, ZaloPersonalPhoneStatus.Hidden, null)), default);
        var hidden = await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync();
        Assert.Equal(("hidden", (string?)null, Avatar), (hidden.PhoneStatus, hidden.PhoneE164, hidden.AvatarUrl)); // gói chỉ có số: giữ ảnh

        // Bản đầy đủ đến muộn (mốc cũ hơn) không làm số đã ẩn xuất hiện lại, cũng không đổi ảnh.
        var late = await store.UpdateProfileAsync(deviceId, "uid-profile",
            new(new(t0.AddMinutes(-1), "https://s240-ava-talk.zadn.vn/old.jpg"), new(t0, ZaloPersonalPhoneStatus.Full, FakeE164)), default);
        Assert.Equal(new ZaloPersonalProfileWriteResult(false, false), late);
        var after = await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync();
        Assert.Equal(("hidden", (string?)null, Avatar), (after.PhoneStatus, after.PhoneE164, after.AvatarUrl));

        // Ảnh bị gỡ hoặc ảnh từ miền lạ: không còn ảnh, CRM hiện chữ cái đầu.
        await store.UpdateProfileAsync(deviceId, "uid-profile", new(new(t1.AddMinutes(1), "https://evil.example/a.jpg"), null), default);
        Assert.Null((await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync()).AvatarUrl);

        // Đồng hồ máy khách chạy trước: kéo về giờ máy chủ, bản cập nhật sau vẫn được ghi.
        await store.UpdateProfileAsync(deviceId, "uid-profile", new(null, new(t0.AddYears(5), ZaloPersonalPhoneStatus.Missing, null)), default);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, (await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync()).PhoneObservedAt);
        clock.Advance(TimeSpan.FromSeconds(1));
        await store.UpdateProfileAsync(deviceId, "uid-profile", new(null, new(clock.GetUtcNow().UtcDateTime, ZaloPersonalPhoneStatus.Unverified, null)), default);
        Assert.Equal("unverified", (await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync()).PhoneStatus);

        var account = Assert.Single(await store.GetAccountsAsync(default));
        Assert.Equal(channelId, account.ChannelId);
        Assert.Equal("unverified", account.Profile!.PhoneStatus);
        Assert.Null(account.Profile.PhoneE164);
    }

    [Fact]
    public async Task RevokedDeviceWrongUidAndDisconnectedChannelCannotWriteAndDisconnectClearsTheProfile()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var db = new AppDbContext(database.Options);
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var (store, deviceA, channelA) = await PairAsync(db, clock, "uid-a");
        var (_, deviceB, channelB) = await PairAsync(db, clock, "uid-b");
        var now = clock.GetUtcNow().UtcDateTime;

        // Thiết bị của A không ghi được vào kênh B, kể cả khi gửi UID của B.
        Assert.Null(await store.UpdateProfileAsync(deviceA, "uid-b", Full(now), default));
        Assert.False(await db.ZaloPersonalProfiles.AnyAsync());

        Assert.NotNull(await store.UpdateProfileAsync(deviceA, "uid-a", Full(now), default));
        Assert.NotNull(await store.UpdateProfileAsync(deviceB, "uid-b", Full(now), default));
        Assert.True(await store.RevokeDeviceAsync(deviceA, default));
        Assert.Null(await store.UpdateProfileAsync(deviceA, "uid-a", new(null, new(now.AddMinutes(1), ZaloPersonalPhoneStatus.Hidden, null)), default));
        Assert.Equal("full", (await db.ZaloPersonalProfiles.AsNoTracking().SingleAsync(x => x.SocialChannelId == channelA)).PhoneStatus);

        Assert.True(await store.DisconnectAsync(channelB, default));
        Assert.False(await db.ZaloPersonalProfiles.AnyAsync(x => x.SocialChannelId == channelB));
        Assert.Null(await store.UpdateProfileAsync(deviceB, "uid-b", Full(now.AddMinutes(2)), default));
        var accounts = await store.GetAccountsAsync(default);
        Assert.Null(accounts.Single(x => x.ChannelId == channelB).Profile);
        // Ghép lại B: hồ sơ cũ không quay lại.
        var (_, deviceB2, channelB2) = await PairAsync(db, clock, "uid-b");
        Assert.Equal(channelB, channelB2);
        Assert.Null((await store.GetAccountsAsync(default)).Single(x => x.ChannelId == channelB).Profile);
        Assert.NotNull(await store.UpdateProfileAsync(deviceB2, "uid-b", new(new(now, null), null), default));
    }

    [Fact]
    public async Task ConcurrentWritesAndDisconnectNeverLeaveAProfileOnADisconnectedChannel()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Guid deviceId, channelId;
        await using (var setup = new AppDbContext(database.Options))
            (_, deviceId, channelId) = await PairAsync(setup, TimeProvider.System);
        var now = DateTime.UtcNow;
        var tasks = Enumerable.Range(0, 8).Select(async i =>
        {
            await using var db = new AppDbContext(database.Options);
            var store = new EfZaloPersonalStore(db, TimeProvider.System);
            if (i == 4) return (object?)await store.DisconnectAsync(channelId, default);
            return await store.UpdateProfileAsync(deviceId, "uid-profile", Full(now.AddMilliseconds(i)), default);
        }).ToArray();
        await Task.WhenAll(tasks);
        await using var check = new AppDbContext(database.Options);
        Assert.False(await check.ZaloPersonalProfiles.AnyAsync());
        Assert.False((await check.SocialChannels.SingleAsync(x => x.Id == channelId)).IsActive);
    }

    // ── HTTP: chỉ Admin đọc, kiểm dữ liệu, nhật ký ──────────────────────────────
    [Fact]
    public async Task HttpContractAdminOnlyValidationAndLogsWithoutPhone()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var options = database.Options;
        var host = await new HostBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices(services =>
            {
                services.AddScoped(_ => new AppDbContext(options));
                services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
                services.AddSingleton<TimeProvider>(TimeProvider.System);
                services.AddScoped<IZaloPersonalStore>(sp => new EfZaloPersonalStore(sp.GetRequiredService<AppDbContext>(), TimeProvider.System));
                services.AddScoped<ZaloPersonalService>();
                services.AddAuthentication("TestJwt")
                    .AddScheme<AuthenticationSchemeOptions, RoleJwtHandler>("TestJwt", _ => { })
                    .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
                services.AddAuthorization();
                services.AddZaloPersonalPairerAuthorization();
                services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
            });
            web.Configure(app =>
            {
                app.UseRouting();
                app.UseMiddleware<ApiLogMiddleware>();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            });
        }).StartAsync();
        string token;
        await using (var db = new AppDbContext(options))
        {
            var store = new EfZaloPersonalStore(db, TimeProvider.System);
            var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
            token = (await store.PairAsync(code.Code, "http-uid", "Http", "Device", default))!.DeviceToken;
        }
        var client = host.GetTestClient();
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Task<HttpResponseMessage> Put(object body, string bearer = "")
        {
            var request = new HttpRequestMessage(HttpMethod.Put, "/api/zalo-personal/profile") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer == "" ? token : bearer);
            return client.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Put(new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "missing" } }, "bad")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Put(new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "missing" } }, "admin-jwt")).StatusCode);
        // Sai dạng: không có phần nào, trạng thái lạ, ẩn mà vẫn kèm số, full mà thiếu số, mốc giờ sai, ảnh quá dài.
        foreach (var bad in new object[]
        {
            new { zaloUserId = "http-uid" },
            new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "visible" } },
            new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "hidden", number = FakeFull } },
            new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "full" } },
            new { zaloUserId = "http-uid", phone = new { observedAt = 1000, status = "missing" } },
            new { zaloUserId = "http-uid", avatar = new { observedAt = ms, url = "https://s120-ava-talk.zadn.vn/" + new string('a', 600) } },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await Put(bad)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(new { zaloUserId = "other-uid", phone = new { observedAt = ms, status = "missing" } })).StatusCode);

        // Tiện ích nói full nhưng số bị che: máy chủ kiểm lại và lưu là ẩn.
        Assert.Equal(HttpStatusCode.OK, (await Put(new { zaloUserId = "http-uid", phone = new { observedAt = ms, status = "full", number = "091****678" } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(new { zaloUserId = "http-uid", avatar = new { observedAt = ms, url = Avatar }, phone = new { observedAt = ms + 1, status = "full", number = FakeFull } })).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "staff-jwt");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/zalo-personal/accounts")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-jwt");
        var json = JsonDocument.Parse(await client.GetStringAsync("/api/zalo-personal/accounts")).RootElement;
        var profile = json.GetProperty("data")[0].GetProperty("profile");
        Assert.Equal("full", profile.GetProperty("phoneStatus").GetString());
        Assert.Equal(FakeE164, profile.GetProperty("phoneE164").GetString());
        Assert.Equal(Avatar, profile.GetProperty("avatarUrl").GetString());

        await host.StopAsync();
        host.Dispose();
        await using var logDb = new AppDbContext(options);
        var logs = JsonSerializer.Serialize(await logDb.ApiLogs.AsNoTracking().ToListAsync());
        Assert.DoesNotContain(FakeE164, logs);
        Assert.DoesNotContain(FakeFull, logs);
        Assert.DoesNotContain("zadn.vn", logs);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RoleJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers.Authorization.ToString();
            if (value is not ("Bearer admin-jwt" or "Bearer staff-jwt")) return Task.FromResult(AuthenticateResult.NoResult());
            var role = value == "Bearer admin-jwt" ? "Admin" : "Staff";
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
