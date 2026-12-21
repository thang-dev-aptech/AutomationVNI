using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Api;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>
/// Kế hoạch 16/12/2026 "kết nối một nút": token ghép một lần gắn challenge (A3), quyền Ghép Zalo cá nhân (H),
/// cảnh báo khi nhân viên ghép tài khoản mới (H6), nhật ký (H4).
/// </summary>
public sealed class ZaloPersonalOneClickPairingTests
{
    [Fact]
    public async Task AdminTokenNeedsMatchingVerifierIsSingleUseExpiresAndNeverCrossesTheLegacyCodePath()
    {
        await using var rig = await Rig.StartAsync();
        var admin = await rig.CreateUserAsync("Admin");
        using var client = rig.Client(admin, "Admin");

        var permissions = await Data(await client.GetAsync("/api/zalo-personal/me/permissions"));
        Assert.True(permissions.GetProperty("canPair").GetBoolean());
        Assert.True(permissions.GetProperty("isAdmin").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = new string('=', 43) })).StatusCode);

        var (verifier, challenge) = Pkce();
        var token = await rig.PairTokenAsync(client, challenge);
        var (wrongVerifier, _) = Pkce();
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PairAsync(token, wrongVerifier, "uid-admin")).StatusCode);
        // Token chưa bị tiêu khi verifier sai: chủ thật vẫn ghép được.
        var paired = await rig.PairAsync(token, verifier, "uid-admin");
        Assert.Equal(HttpStatusCode.OK, paired.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PairAsync(token, verifier, "uid-admin")).StatusCode);

        // Hết 60 giây.
        var (v2, c2) = Pkce();
        var expired = await rig.PairTokenAsync(client, c2);
        rig.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PairAsync(expired, v2, "uid-admin")).StatusCode);

        // Token không đổi được bằng đường mã cũ; mã cũ không đổi được bằng đường token.
        var (v3, c3) = Pkce();
        var crossToken = await rig.PairTokenAsync(client, c3);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Anonymous.PostAsJsonAsync("/api/zalo-personal/pair",
            new { code = crossToken, zaloUserId = "uid-cross", displayName = "X", deviceName = "B" })).StatusCode);
        var code = (await Data(await client.PostAsync("/api/zalo-personal/pairing-codes", null))).GetProperty("code").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PairAsync(code.PadRight(43, 'A'), v3, "uid-cross")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Anonymous.PostAsJsonAsync("/api/zalo-personal/pair",
            new { code, pairToken = crossToken, verifier = v3, zaloUserId = "uid-cross", displayName = "X", deviceName = "B" })).StatusCode);

        await using var db = rig.Db();
        var device = await db.ZaloPersonalDevices.AsNoTracking().SingleAsync();
        Assert.Equal(admin, device.CreatedByUserId);
        Assert.Empty(await db.ZaloPersonalStaffChannels.ToListAsync());
        var actions = await db.ZaloPersonalAuditEntries.AsNoTracking().OrderBy(x => x.At).ThenBy(x => x.Action).ToListAsync();
        Assert.Contains(actions, x => x.Action == ZaloPersonalAuditActions.Pair && x.ActorUserId == admin && x.NewChannel == true && x.DeviceId == device.Id);
        Assert.DoesNotContain(actions, x => x.Action == ZaloPersonalAuditActions.ConfirmNewAccount);
        Assert.Equal(3, actions.Count(x => x.Action == ZaloPersonalAuditActions.RequestToken));
        // Không lưu token, verifier hay UID ở dạng rõ trong bảng token và nhật ký.
        var stored = JsonSerializer.Serialize(await db.ZaloPersonalPairingCodes.AsNoTracking().ToListAsync()) + JsonSerializer.Serialize(actions);
        Assert.DoesNotContain(token, stored);
        Assert.DoesNotContain(verifier, stored);
        Assert.DoesNotContain("uid-admin", stored);
    }

    [Fact]
    public async Task LegacyCodePathCanBeSwitchedOff()
    {
        await using var rig = await Rig.StartAsync(legacyCodes: false);
        var admin = await rig.CreateUserAsync("Admin");
        using var client = rig.Client(admin, "Admin");
        var code = (await Data(await client.PostAsync("/api/zalo-personal/pairing-codes", null))).GetProperty("code").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Anonymous.PostAsJsonAsync("/api/zalo-personal/pair",
            new { code, zaloUserId = "uid-legacy", displayName = "X", deviceName = "B" })).StatusCode);
        var (verifier, challenge) = Pkce();
        Assert.Equal(HttpStatusCode.OK, (await rig.PairAsync(await rig.PairTokenAsync(client, challenge), verifier, "uid-token")).StatusCode);
    }

    [Fact]
    public async Task StaffNeedAGrantAndGetTheNewAccountWarningButCannotReviveADisconnectedChannel()
    {
        await using var rig = await Rig.StartAsync();
        var admin = await rig.CreateUserAsync("Admin");
        var staff = await rig.CreateUserAsync("ContentManager", "Nhân viên A");
        var viewer = await rig.CreateUserAsync("NoRole");
        using var adminClient = rig.Client(admin, "Admin");
        using var staffClient = rig.Client(staff, "ContentManager");
        var (verifier, challenge) = Pkce();

        // Chưa có quyền.
        Assert.False((await Data(await staffClient.GetAsync("/api/zalo-personal/me/permissions"))).GetProperty("canPair").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/zalo-personal/my-devices")).StatusCode);

        // Chỉ Admin cấp; chỉ ContentManager và Reviewer được cấp.
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = viewer })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = Guid.NewGuid() })).StatusCode);
        var view = await Data(await adminClient.GetAsync("/api/zalo-personal/pairers"));
        Assert.Contains(view.GetProperty("candidates").EnumerateArray(), x => x.GetProperty("userId").GetGuid() == staff);
        Assert.DoesNotContain(view.GetProperty("candidates").EnumerateArray(), x => x.GetProperty("userId").GetGuid() == viewer);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);

        // Cùng phiên đăng nhập (không đăng nhập lại) giờ xin được token.
        Assert.True((await Data(await staffClient.GetAsync("/api/zalo-personal/me/permissions"))).GetProperty("canPair").GetBoolean());
        var token = await rig.PairTokenAsync(staffClient, challenge);

        // Tài khoản Zalo mới: thiếu xác nhận thì 409, không tạo gì, token còn dùng được.
        var unconfirmed = await rig.PairAsync(token, verifier, "uid-staff-new");
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        Assert.Contains("can-xac-nhan-tai-khoan-moi", await unconfirmed.Content.ReadAsStringAsync());
        await using (var db = rig.Db())
        {
            Assert.Empty(await db.ZaloPersonalDevices.ToListAsync());
            Assert.False(await db.SocialChannels.AnyAsync(x => x.ExternalPageId == "uid-staff-new"));
        }
        var confirmed = await rig.PairAsync(token, verifier, "uid-staff-new", confirmNewAccount: true);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var staffChannel = (await Data(confirmed)).GetProperty("channelId").GetGuid();

        // Admin thấy "Ghép bởi" và nhãn mới; bấm "Đã xem" thì nhãn mất.
        var accounts = await adminClient.GetStringAsync("/api/zalo-personal/accounts");
        Assert.Contains("Nhân viên A", accounts);
        Assert.Contains("staffPairing", accounts);
        var account = JsonDocument.Parse(accounts).RootElement.GetProperty("data").EnumerateArray().Single(x => x.GetProperty("channelId").GetGuid() == staffChannel);
        Assert.Equal(staff, account.GetProperty("staffPairing").GetProperty("pairedByUserId").GetGuid());
        Assert.Equal(staff, account.GetProperty("devices")[0].GetProperty("createdByUserId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/zalo-personal/accounts/{staffChannel}/acknowledge", null)).StatusCode);
        account = JsonDocument.Parse(await adminClient.GetStringAsync("/api/zalo-personal/accounts")).RootElement.GetProperty("data")
            .EnumerateArray().Single(x => x.GetProperty("channelId").GetGuid() == staffChannel);
        Assert.Equal(JsonValueKind.Null, account.GetProperty("staffPairing").ValueKind);

        // Thêm máy cho kênh đang hoạt động: không cần xác nhận.
        var (v2, c2) = Pkce();
        Assert.Equal(HttpStatusCode.OK, (await rig.PairAsync(await rig.PairTokenAsync(staffClient, c2), v2, "uid-staff-new")).StatusCode);

        // Nhân viên chỉ thấy thiết bị của mình, không ảnh, không số, không UID; không thấy danh sách mọi tài khoản.
        var (va, ca) = Pkce();
        var adminPair = await rig.PairAsync(await rig.PairTokenAsync(adminClient, ca), va, "uid-admin-owned");
        var adminDevice = await rig.DeviceIdAsync("uid-admin-owned");
        Assert.Equal(HttpStatusCode.OK, adminPair.StatusCode);
        var mine = await staffClient.GetStringAsync("/api/zalo-personal/my-devices");
        Assert.DoesNotContain("uid-staff-new", mine);
        Assert.DoesNotContain("avatar", mine, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phone", mine, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(adminDevice.ToString(), mine);
        Assert.Equal(2, JsonDocument.Parse(mine).RootElement.GetProperty("data").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/zalo-personal/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/zalo-personal/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.DeleteAsync($"/api/zalo-personal/accounts/{staffChannel}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staffClient.DeleteAsync($"/api/zalo-personal/devices/{adminDevice}")).StatusCode);
        var ownDevice = JsonDocument.Parse(mine).RootElement.GetProperty("data")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await staffClient.DeleteAsync($"/api/zalo-personal/devices/{ownDevice}")).StatusCode);

        // Kênh Admin đã ngắt: nhân viên không bật lại (403), kênh vẫn tắt; Admin bật lại được.
        var adminChannel = (await Data(adminPair)).GetProperty("channelId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await adminClient.DeleteAsync($"/api/zalo-personal/accounts/{adminChannel}")).StatusCode);
        var (v3, c3) = Pkce();
        var revive = await rig.PairAsync(await rig.PairTokenAsync(staffClient, c3), v3, "uid-admin-owned", confirmNewAccount: true);
        Assert.Equal(HttpStatusCode.Forbidden, revive.StatusCode);
        Assert.Contains("kenh-da-ngat-can-admin", await revive.Content.ReadAsStringAsync());
        await using (var db = rig.Db())
            Assert.False((await db.SocialChannels.AsNoTracking().SingleAsync(x => x.Id == adminChannel)).IsActive);
        var (v4, c4) = Pkce();
        Assert.Equal(HttpStatusCode.OK, (await rig.PairAsync(await rig.PairTokenAsync(adminClient, c4), v4, "uid-admin-owned")).StatusCode);

        // Nhật ký: đúng người, đúng hành động, không có token, verifier hay UID.
        var audit = await adminClient.GetStringAsync("/api/zalo-personal/audit");
        foreach (var action in new[] { "CapQuyen", "XinToken", "GhepNoi", "XacNhanTaiKhoanMoi", "ThuHoiThietBi", "NgatTaiKhoan", "DaXemTaiKhoanMoi" })
            Assert.Contains(action, audit);
        Assert.DoesNotContain("uid-staff-new", audit);
        Assert.DoesNotContain(token, audit);
        Assert.DoesNotContain(verifier, audit);
        await using (var db = rig.Db())
        {
            Assert.Equal(1, await db.ZaloPersonalAuditEntries.CountAsync(x => x.Action == ZaloPersonalAuditActions.ConfirmNewAccount && x.ActorUserId == staff));
            Assert.Equal(1, await db.ZaloPersonalAuditEntries.CountAsync(x => x.Action == ZaloPersonalAuditActions.GrantPairer && x.TargetUserId == staff));
        }
    }

    [Fact]
    public async Task RevokingTheGrantBlocksTheNextRequestAndUnusedTokensAndCanRevokeDevices()
    {
        await using var rig = await Rig.StartAsync();
        var admin = await rig.CreateUserAsync("Admin");
        var staff = await rig.CreateUserAsync("Reviewer");
        using var adminClient = rig.Client(admin, "Admin");
        using var staffClient = rig.Client(staff, "Reviewer");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);
        var (v1, c1) = Pkce();
        Assert.Equal(HttpStatusCode.OK, (await rig.PairAsync(await rig.PairTokenAsync(staffClient, c1), v1, "uid-r1", confirmNewAccount: true)).StatusCode);
        var (v2, c2) = Pkce();
        var pending = await rig.PairTokenAsync(staffClient, c2);

        // Thu hồi quyền, giữ thiết bị.
        Assert.Equal(HttpStatusCode.OK, (await adminClient.DeleteAsync($"/api/zalo-personal/pairers/{staff}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = c2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PairAsync(pending, v2, "uid-r2", confirmNewAccount: true)).StatusCode);
        await using (var db = rig.Db())
            Assert.Equal(1, await db.ZaloPersonalDevices.CountAsync(x => x.RevokedAt == null));

        // Cấp lại rồi thu hồi luôn thiết bị.
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);
        var revoked = await Data(await adminClient.DeleteAsync($"/api/zalo-personal/pairers/{staff}?revokeDevices=true"));
        Assert.Equal(1, revoked.GetProperty("devicesRevoked").GetInt32());
        await using (var db = rig.Db())
            Assert.Equal(0, await db.ZaloPersonalDevices.CountAsync(x => x.RevokedAt == null));
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.DeleteAsync($"/api/zalo-personal/pairers/{staff}")).StatusCode);

        // Khoá tài khoản: quyền hết tác dụng dù dòng cấp còn.
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);
        await using (var db = rig.Db())
        {
            var user = await db.Users.SingleAsync(x => x.Id == staff);
            user.LockoutEnd = DateTimeOffset.MaxValue;
            await db.SaveChangesAsync();
            var store = new EfZaloPersonalStore(db, rig.Clock);
            Assert.False((await store.GetPermissionsAsync(staff, default)).CanPair);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = c2 })).StatusCode);
    }

    [Fact]
    public async Task ParallelPairsWithTheSameTokenCreateExactlyOneDevice()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var admin = await Rig.CreateUserAsync(database.Options, "Admin");
        string token;
        var (verifier, challenge) = Pkce();
        await using (var db = new AppDbContext(database.Options))
            token = (await new EfZaloPersonalStore(db, TimeProvider.System).CreatePairTokenAsync(admin, challenge, default)).PairToken;
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var db = new AppDbContext(database.Options);
            return await new EfZaloPersonalStore(db, TimeProvider.System)
                .PairWithTokenAsync(token, verifier, "uid-race", "Race", "Browser", false, default);
        })));
        Assert.Equal(1, results.Count(x => x.Status == ZaloPersonalPairStatus.Ok));
        Assert.All(results.Where(x => x.Status != ZaloPersonalPairStatus.Ok), x => Assert.Equal(ZaloPersonalPairStatus.Invalid, x.Status));
        await using var check = new AppDbContext(database.Options);
        Assert.Equal(1, await check.ZaloPersonalDevices.CountAsync());
        Assert.Equal(1, await check.SocialChannels.CountAsync(x => x.ChannelType == SocialChannelType.ZaloPersonal));
    }

    [Fact]
    public async Task PairTokensAreRateLimitedPerSessionAndDeviceTokensAreNotCrmUsers()
    {
        await using var rig = await Rig.StartAsync();
        var admin = await rig.CreateUserAsync("Admin");
        var other = await rig.CreateUserAsync("Admin");
        using var client = rig.Client(admin, "Admin");
        for (var i = 0; i < ZaloPersonalPairingRateLimit.PermitPerMinute; i++)
            await rig.PairTokenAsync(client, Pkce().Challenge);
        Assert.Equal((HttpStatusCode)429, (await client.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = Pkce().Challenge })).StatusCode);
        using var otherClient = rig.Client(other, "Admin");
        var (verifier, challenge) = Pkce();
        var token = await rig.PairTokenAsync(otherClient, challenge);

        var device = await Data(await rig.PairAsync(token, verifier, "uid-device"));
        using var deviceClient = rig.Anonymous;
        deviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device.GetProperty("deviceToken").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge = Pkce().Challenge })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceClient.GetAsync("/api/zalo-personal/me/permissions")).StatusCode);
    }

    [Fact]
    public async Task PurgeEndpointsCheckTheTypedNameTheOwnerAndBlockRepairingUntilDone()
    {
        await using var rig = await Rig.StartAsync();
        var admin = await rig.CreateUserAsync("Admin");
        var staff = await rig.CreateUserAsync("ContentManager", "Nhân viên B");
        var viewer = await rig.CreateUserAsync("NoRole");
        using var adminClient = rig.Client(admin, "Admin");
        using var staffClient = rig.Client(staff, "ContentManager");
        using var viewerClient = rig.Client(viewer, "NoRole");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/zalo-personal/pairers", new { userId = staff })).StatusCode);

        // Nhân viên ghép một tài khoản; Admin ghép thêm máy vào một tài khoản khác của nhân viên đó.
        var (v1, c1) = Pkce();
        var own = await Data(await rig.PairAsync(await rig.PairTokenAsync(staffClient, c1), v1, "uid-staff-a1", confirmNewAccount: true));
        var ownChannel = own.GetProperty("channelId").GetGuid();
        var (v2, c2) = Pkce();
        var shared = await Data(await rig.PairAsync(await rig.PairTokenAsync(staffClient, c2), v2, "uid-staff-b2", confirmNewAccount: true));
        var sharedChannel = shared.GetProperty("channelId").GetGuid();
        var (v3, c3) = Pkce();
        Assert.Equal(HttpStatusCode.OK, (await rig.PairAsync(await rig.PairTokenAsync(adminClient, c3), v3, "uid-staff-b2")).StatusCode);

        // Người không vai trò không có quyền; kênh lạ thì 404; thiếu hoặc sai tên thì 400 và không xoá gì.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{ownChannel}/purge", new { confirmName = "Zalo a1" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{Guid.NewGuid()}/purge", new { confirmName = "x" })).StatusCode);
        var missing = await staffClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{ownChannel}/purge", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("ten-xac-nhan-sai", await missing.Content.ReadAsStringAsync());
        var wrong = await staffClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{ownChannel}/purge", new { confirmName = "zalo a1" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("ten-xac-nhan-sai", await wrong.Content.ReadAsStringAsync());
        await using (var db = rig.Db())
        {
            Assert.Empty(await db.ZaloPersonalPurgeJobs.ToListAsync());
            Assert.True(await db.SocialChannels.Where(x => x.Id == ownChannel).Select(x => x.IsActive).SingleAsync());
        }

        // Có máy do người khác ghép: nhân viên bị từ chối, nhờ Admin.
        var refused = await staffClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{sharedChannel}/purge", new { confirmName = "Zalo b2" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("co-may-cua-nguoi-khac", await refused.Content.ReadAsStringAsync());
        var mine = JsonDocument.Parse(await staffClient.GetStringAsync("/api/zalo-personal/my-devices")).RootElement.GetProperty("data");
        Assert.True(mine.EnumerateArray().Single(x => x.GetProperty("channelId").GetGuid() == ownChannel).GetProperty("canPurge").GetBoolean());
        Assert.False(mine.EnumerateArray().Single(x => x.GetProperty("channelId").GetGuid() == sharedChannel).GetProperty("canPurge").GetBoolean());

        // Chủ duy nhất gõ đúng tên: 202, kênh ngắt, xem được trạng thái.
        var accepted = await staffClient.PostAsJsonAsync($"/api/zalo-personal/accounts/{ownChannel}/purge", new { confirmName = "Zalo a1" });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = await Data(accepted);
        Assert.Equal("cho", job.GetProperty("status").GetString());
        var status = await Data(await staffClient.GetAsync($"/api/zalo-personal/accounts/{ownChannel}/purge"));
        Assert.Equal(job.GetProperty("jobId").GetGuid(), status.GetProperty("jobId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await adminClient.PostAsync($"/api/zalo-personal/purge-jobs/{job.GetProperty("jobId").GetGuid()}/retry", null)).StatusCode);
        // Admin xem trong danh sách tài khoản.
        var account = JsonDocument.Parse(await adminClient.GetStringAsync("/api/zalo-personal/accounts")).RootElement.GetProperty("data")
            .EnumerateArray().Single(x => x.GetProperty("channelId").GetGuid() == ownChannel);
        Assert.Equal("cho", account.GetProperty("purge").GetProperty("status").GetString());
        Assert.Equal("Nhân viên B", account.GetProperty("purge").GetProperty("requestedByName").GetString());

        // Ghép lại khi đang xoá: 409 riêng, token chưa bị tiêu.
        var (v4, c4) = Pkce();
        var token = await rig.PairTokenAsync(adminClient, c4);
        var blocked = await rig.PairAsync(token, v4, "uid-staff-a1", confirmNewAccount: true);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("dang-xoa-lich-su", await blocked.Content.ReadAsStringAsync());
        await using (var db = rig.Db())
            Assert.True(await db.ZaloPersonalPairingCodes.AnyAsync(x => x.Challenge != null && x.UsedAt == null));
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = ZaloPersonalPairingRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, ZaloPersonalPairingRules.ChallengeOf(verifier));
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private PostgresTestDatabase _database = null!;
        private IHost _host = null!;
        public MutableTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero));

        public static async Task<Rig> StartAsync(bool legacyCodes = true)
        {
            var rig = new Rig { _database = await PostgresTestDatabase.CreateAsync() };
            var options = rig._database.Options;
            rig._host = await new HostBuilder().ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
                    { ["ZaloPersonal:LegacyPairingCodes"] = legacyCodes ? "true" : "false" }));
                web.ConfigureServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddSingleton<TimeProvider>(rig.Clock);
                    services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
                    services.AddScoped<ZaloPersonalService>();
                    services.AddAuthentication("TestJwt")
                        .AddScheme<AuthenticationSchemeOptions, UserJwtHandler>("TestJwt", _ => { })
                        .AddScheme<AuthenticationSchemeOptions, ZaloPersonalDeviceAuthenticationHandler>("ZaloPersonalDevice", _ => { });
                    services.AddAuthorization();
                    services.AddZaloPersonalPairerAuthorization();
                    services.AddRateLimiter(ZaloPersonalPairingRateLimit.Configure);
                    services.AddControllers().AddApplicationPart(typeof(ZaloPersonalController).Assembly);
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseRateLimiter();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(e => e.MapControllers());
                });
            }).StartAsync();
            return rig;
        }

        public HttpClient Anonymous => _host.GetTestClient();

        public HttpClient Client(Guid userId, string role)
        {
            var client = _host.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"user.{userId}.{role}");
            return client;
        }

        public AppDbContext Db() => new(_database.Options);

        public Task<Guid> CreateUserAsync(string role, string? name = null) => CreateUserAsync(_database.Options, role, name);

        public static async Task<Guid> CreateUserAsync(DbContextOptions<AppDbContext> options, string role, string? name = null)
        {
            await using var db = new AppDbContext(options);
            var normalized = role.ToUpperInvariant();
            var roleRow = await db.Roles.SingleOrDefaultAsync(x => x.NormalizedName == normalized);
            if (roleRow is null)
            {
                roleRow = new ApplicationRole { Id = Guid.NewGuid(), Name = role, NormalizedName = normalized };
                db.Roles.Add(roleRow);
            }
            var id = Guid.NewGuid();
            var email = $"{id:N}@vni.test";
            db.Users.Add(new ApplicationUser { Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
                FullName = name ?? role, SecurityStamp = Guid.NewGuid().ToString() });
            if (role != "NoRole")
                db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = roleRow.Id });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<string> PairTokenAsync(HttpClient client, string challenge)
        {
            var data = await Data(await client.PostAsJsonAsync("/api/zalo-personal/pair-tokens", new { challenge }));
            var token = data.GetProperty("pairToken").GetString()!;
            Assert.True(ZaloPersonalPairingRules.IsBase64Url32(token));
            return token;
        }

        public async Task<HttpResponseMessage> PairAsync(string token, string verifier, string uid, bool confirmNewAccount = false)
        {
            using var client = _host.GetTestClient();
            return await client.PostAsJsonAsync("/api/zalo-personal/pair", new
            {
                pairToken = token, verifier, zaloUserId = uid, displayName = "Zalo " + uid[^2..], deviceName = "Chrome", confirmNewAccount
            });
        }

        public async Task<Guid> DeviceIdAsync(string uid)
        {
            await using var db = Db();
            return await (from d in db.ZaloPersonalDevices join c in db.SocialChannels on d.SocialChannelId equals c.Id
                          where c.ExternalPageId == uid && d.RevokedAt == null select d.Id).SingleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
            await _database.DisposeAsync();
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>"Bearer user.{id}.{role}": người dùng CRM thật trong cơ sở dữ liệu, vai trò trong claim như JWT thật.</summary>
    private sealed class UserJwtHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var parts = Request.Headers.Authorization.ToString().Split(' ', 2);
            if (parts.Length != 2 || !parts[1].StartsWith("user.", StringComparison.Ordinal)) return Task.FromResult(AuthenticateResult.NoResult());
            var bits = parts[1].Split('.');
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, bits[1]), new Claim(bits[2] == "NoRole" ? "test:no-role" : ClaimTypes.Role, bits[2]) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
