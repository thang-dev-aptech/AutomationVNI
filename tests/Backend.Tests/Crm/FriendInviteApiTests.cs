using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Modules.Crm.Customers;
using Backend.Modules.Crm.FriendInvites;
using Backend.Modules.Crm.Tags;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Tests.ZaloPersonal;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.Crm;

public sealed partial class FriendInviteApiTests
{
    private const string Base = "/api/zalo-personal/panel/friend-invites";

    /// <summary>Một kênh Zalo đã ghép, một nhân viên có thẻ bảng, mức gửi "On" trừ khi test đổi.</summary>
    private sealed class Panel : IAsyncDisposable
    {
        public required ZaloPersonalPanelTokenTests.Rig Rig { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid UserId { get; init; }
        public required Guid ChannelId { get; init; }
        private HttpClient Admin { get; init; } = null!;
        private string Device { get; init; } = "";

        public static async Task<Panel> StartAsync(string role = "Admin", string mode = "On", string name = "Cô Lan")
        {
            var rig = await ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true);
            rig.FriendInvites.Mode = mode;
            return await AddAsync(rig, "uid-friend-1", role, name);
        }

        /// <summary>Ghép thêm một tài khoản Zalo khác trong cùng CRM.</summary>
        public Task<Panel> OtherChannelAsync() => AddAsync(Rig, "uid-friend-2", "Admin", "Cô Mai");

        /// <summary>Nhân viên khác, cùng tài khoản Zalo.</summary>
        public async Task<HttpClient> ColleagueAsync(string role)
        {
            var id = await Rig.CreateUserAsync(role);
            return Client(Rig, Device, await Rig.TokenAsync(Rig.Client(id, role), Device));
        }

        public HttpClient DeviceOnly() => Client(Rig, Device, null);

        private static async Task<Panel> AddAsync(ZaloPersonalPanelTokenTests.Rig rig, string uid, string role, string name)
        {
            var admin = rig.Client(await rig.CreateUserAsync("Admin"), "Admin");
            var device = await rig.DeviceAsync(admin, uid);
            var userId = await rig.CreateUserAsync(role, name);
            var token = await rig.TokenAsync(rig.Client(userId, role), device);
            await using var db = rig.Db();
            var channelId = await db.SocialChannels.Where(x => x.ExternalPageId == uid).Select(x => x.Id).SingleAsync();
            return new Panel { Rig = rig, Http = Client(rig, device, token), UserId = userId, ChannelId = channelId, Admin = admin, Device = device };
        }

        private static HttpClient Client(ZaloPersonalPanelTokenTests.Rig rig, string device, string? token)
        {
            var client = rig.Anonymous;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device);
            if (token is not null) client.DefaultRequestHeaders.Add("X-Zalo-Panel-Token", token);
            return client;
        }

        public async Task<Guid> CustomerAsync(string name, string? phone, bool deleted = false)
        {
            await using var db = Rig.Db();
            var row = new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = name, PhoneE164 = phone, CreatedAt = DateTime.UtcNow, IsDeleted = deleted };
            db.CrmCustomers.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public async Task TagNoContactAsync(Guid customerId)
        {
            await using var db = Rig.Db();
            var tagId = await db.CrmTags.Where(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact).Select(x => x.Id).SingleAsync();
            db.CrmCustomerTagLinks.Add(new CrmCustomerTagLinkModel { Id = Guid.NewGuid(), CrmCustomerId = customerId, CrmTagId = tagId, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        public async Task MarkAsync(Guid customerId, string phone, Guid? itemId = null)
        {
            await using var db = Rig.Db();
            db.FriendInviteMarks.Add(new FriendInviteMarkModel { PhoneE164 = phone, CrmCustomerId = customerId, SocialChannelId = ChannelId,
                ItemId = itemId ?? Guid.NewGuid(), Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        public Task<HttpResponseMessage> CreateAsync(IEnumerable<Guid> ids, string template = "Chào {ten_khach}", Guid? requestId = null, bool consent = true)
            => Http.PostAsJsonAsync(Base + "/batches", new { clientRequestId = requestId ?? Guid.NewGuid(), customerIds = ids, template, consent, staffId = UserId });

        public Task<HttpResponseMessage> ActAsync(Guid batchId, string action) => Http.PostAsync($"{Base}/batches/{batchId}/{action}", null);

        public async Task<Dictionary<Guid, string>> StatesAsync(object? query = null)
            => (await DataAsync(await Http.PostAsJsonAsync(Base + "/candidates", query ?? new { }))).GetProperty("items").EnumerateArray()
                .ToDictionary(x => x.GetProperty("customerId").GetGuid(), x => x.GetProperty("state").GetString()!);

        public async ValueTask DisposeAsync() => await Rig.DisposeAsync();
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await BodyAsync(response)).GetProperty("data");
    }

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal(code, body.GetProperty("errorCode").GetString());
        return body.GetProperty("data");
    }

    private static object Rows(params (string? Name, string? Phone, string? Note)[] rows)
        => new { rows = rows.Select((x, i) => new { line = i + 2, name = x.Name, phone = x.Phone, note = x.Note }) };

    // ---- Quyền ----

    [Fact]
    public async Task Import_Reviewer_IsForbidden_ForPreviewAndCommit()
    {
        await using var p = await Panel.StartAsync("Reviewer");
        var body = Rows(("An", "0901234567", null));
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Http.PostAsJsonAsync(Base + "/import/preview", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Http.PostAsJsonAsync(Base + "/import/commit", body)).StatusCode);
        await using (var db = p.Rig.Db()) Assert.Equal(0, await db.CrmCustomers.CountAsync());

        using var manager = await p.ColleagueAsync("ContentManager");
        // Màn Kết bạn dựa vào đây để ẩn nút nhập và xem trước lời chào.
        var mine = await DataAsync(await p.Http.GetAsync(Base + "/batches/current"));
        Assert.Equal((false, "Cô Lan"), (mine.GetProperty("canImport").GetBoolean(), mine.GetProperty("staffName").GetString()));
        await using (var db = p.Rig.Db())
            Assert.Equal(await db.SocialChannels.Where(x => x.Id == p.ChannelId).Select(x => x.PageName).SingleAsync(), mine.GetProperty("channelName").GetString());
        Assert.True((await DataAsync(await manager.GetAsync(Base + "/batches/current"))).GetProperty("canImport").GetBoolean());
        await DataAsync(await manager.PostAsJsonAsync(Base + "/import/preview", body));
        // Reviewer vẫn chọn và gửi được khách của CRM.
        var id = await p.CustomerAsync("Bình", "+84901234568");
        await DataAsync(await p.CreateAsync([id]));
    }

    [Fact]
    public async Task DeviceTokenAlone_CannotListImportOrCreate()
    {
        await using var p = await Panel.StartAsync();
        using var device = p.DeviceOnly();
        var id = await p.CustomerAsync("An", "+84901234567");
        HttpResponseMessage[] responses =
        [
            await device.PostAsJsonAsync(Base + "/candidates", new { }),
            await device.PostAsJsonAsync(Base + "/import/preview", Rows(("An", "0901234567", null))),
            await device.PostAsJsonAsync(Base + "/import/commit", Rows(("An", "0901234567", null))),
            await device.PostAsJsonAsync(Base + "/batches", new { clientRequestId = Guid.NewGuid(), customerIds = new[] { id }, template = "Chào", consent = true }),
            await device.GetAsync(Base + "/batches/current"),
            await device.PostAsync($"{Base}/batches/{Guid.NewGuid()}/resume", null),
        ];
        Assert.All(responses, x => Assert.Equal(HttpStatusCode.Unauthorized, x.StatusCode));
        await using var db = p.Rig.Db();
        Assert.Equal(0, await db.FriendInviteBatches.CountAsync());
    }

    // ---- Nhập danh sách ----

    [Fact]
    public async Task Preview_FourPhoneForms_OneCreateTwoDuplicateOneInvalid()
    {
        await using var p = await Panel.StartAsync();
        // Tiện ích đã thêm lại số 0 cho ô kiểu số 901234567.
        var data = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/preview",
            Rows(("An", "0901234567", null), ("An", "0901234567", null), ("An", "+84901234567", null), ("Cố định", "02838123456", null))));
        Assert.Equal(["create", "invalid", "invalid", "invalid"], data.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("status").GetString()));
        Assert.Equal([null, "Trùng số trong file", "Trùng số trong file", "Số điện thoại không hợp lệ"],
            data.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("message").GetString()));
        Assert.Equal([2, 3, 4, 5], data.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("line").GetInt32()));
        Assert.Equal((1, 0, 3), (data.GetProperty("create").GetInt32(), data.GetProperty("existing").GetInt32(), data.GetProperty("invalid").GetInt32()));
        await using var db = p.Rig.Db();
        Assert.Equal(0, await db.CrmCustomers.CountAsync());
    }

    [Fact]
    public async Task Import_PhoneCellWithOtherText_IsInvalid_SeparatorsAreAccepted()
    {
        await using var p = await Panel.StartAsync();
        var body = Rows(("Máy lẻ", "09012345 ext 67", null), ("Hai số", "0901234 / 567", null), ("Cộng", "090123+4567", null),
            ("Cách", "0901 234 568", null), ("Ngoặc", "(090) 123-4569", null), ("Ký tự ẩn", "090.123.4570\u200e", null));
        var preview = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/preview", body));
        Assert.Equal(["invalid", "invalid", "invalid", "create", "create", "create"],
            preview.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("status").GetString()));
        await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/commit", body));
        await using var db = p.Rig.Db();
        Assert.Equal(["+84901234568", "+84901234569", "+84901234570"],
            await db.CrmCustomers.OrderBy(x => x.PhoneE164).Select(x => x.PhoneE164).ToListAsync());
    }

    [Fact]
    public async Task Import_ExistingPhone_KeepsNameAndNote_AndReturnsExistingCustomerOnce()
    {
        await using var p = await Panel.StartAsync();
        var old = await p.CustomerAsync("Tên trong CRM", "+84901234567");
        await using (var db = p.Rig.Db())
        {
            db.CrmCustomerNotes.Add(new CrmCustomerNoteModel { Id = Guid.NewGuid(), CrmCustomerId = old, Body = "Ghi chú cũ", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var data = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/commit",
            Rows(("Tên khác", "0901234567", "Ghi chú mới"), ("Tên khác nữa", "+84 901 234 567", null), ("Khách mới", "0912345678", "Từ hội thảo"))));
        Assert.Equal((1, 1, 1), (data.GetProperty("created").GetInt32(), data.GetProperty("existing").GetInt32(), data.GetProperty("invalid").GetInt32()));
        var ids = data.GetProperty("customerIds").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Equal(old, ids[0]);

        await using var check = p.Rig.Db();
        Assert.Equal(2, await check.CrmCustomers.CountAsync());
        Assert.Equal("Tên trong CRM", (await check.CrmCustomers.SingleAsync(x => x.Id == old)).DisplayName);
        Assert.Equal("Ghi chú cũ", (await check.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == old)).Body);
        Assert.Equal("Từ hội thảo", (await check.CrmCustomerNotes.SingleAsync(x => x.CrmCustomerId == ids[1])).Body);
        // Nhật ký chỉ có số đếm.
        var log = await check.CrmCustomerActionLogs.SingleAsync(x => x.ActionType == "ZaloFriendImport");
        Assert.Equal("created=1;existing=1;invalid=1", log.PayloadJson);

        // Nguồn "Excel: <tệp>" đọc lại đúng các khách đó, theo thứ tự trong tệp.
        var list = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/candidates", new { ids }));
        Assert.Equal(ids, list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("customerId").GetGuid()));
    }

    [Fact]
    public async Task Import_MissingName_UsesPhoneAsName()
    {
        await using var p = await Panel.StartAsync();
        await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/commit", Rows((null, "+84 901.234.567", null), ("  ", "0912345678", null))));
        await using var db = p.Rig.Db();
        Assert.Equal(["0901234567", "0912345678"], await db.CrmCustomers.OrderBy(x => x.DisplayName).Select(x => x.DisplayName).ToListAsync());
    }

    [Fact]
    public async Task Import_BadRows_AreInvalidRows_AndSizeIsLimited()
    {
        await using var p = await Panel.StartAsync();
        var data = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/import/commit",
            Rows((new string('a', 201), "0901234567", null), ("An", null, null), ("Bình", "0912345678", new string('n', 5001)), ("Chi\0", "0987654321", "x\0y"))));
        Assert.Equal((1, 3), (data.GetProperty("created").GetInt32(), data.GetProperty("invalid").GetInt32()));
        await using (var db = p.Rig.Db()) Assert.Equal("Chi", (await db.CrmCustomers.SingleAsync()).DisplayName);

        await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/import/preview", Rows()), HttpStatusCode.BadRequest, "IMPORT_ROWS");
        await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/import/preview",
            Rows(Enumerable.Repeat<(string?, string?, string?)>(("An", "0901234567", null), 1001).ToArray())), HttpStatusCode.BadRequest, "IMPORT_ROWS");
        await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/import/preview", new { rows = new object?[] { null } }), HttpStatusCode.BadRequest, "IMPORT_ROWS");
    }

    [Fact]
    public async Task Import_SameFileTwiceAtOnce_CreatesEachCustomerOnce()
    {
        await using var p = await Panel.StartAsync();
        var body = Rows(("An", "0901234567", null), ("Bình", "0912345678", null));
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => p.Http.PostAsJsonAsync(Base + "/import/commit", body)));
        var ids = new HashSet<string>();
        foreach (var reply in replies) ids.Add((await DataAsync(reply)).GetProperty("customerIds").GetRawText());
        Assert.Single(ids);
        await using var db = p.Rig.Db();
        Assert.Equal(2, await db.CrmCustomers.CountAsync());
    }

    // ---- Danh sách khách ----

    [Fact]
    public async Task Candidates_ReturnsOnlyNamePhoneAndInviteState()
    {
        await using var p = await Panel.StartAsync();
        var id = await p.CustomerAsync("Trần Thị B", "+84912345678");
        await p.CustomerAsync("Không số", null);
        await p.CustomerAsync("Số cố định", "+842838123456");
        await p.CustomerAsync("Đã xoá", "+84912345679", deleted: true);
        var data = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/candidates", new { }));
        Assert.Equal(["items", "total"], data.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(1, data.GetProperty("total").GetInt32());
        var item = Assert.Single(data.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(["canInvite", "customerId", "name", "phone", "state", "stateAt", "zaloIds"], item.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal((id, "Trần Thị B", "+84912345678", "none"), (item.GetProperty("customerId").GetGuid(), item.GetProperty("name").GetString(),
            item.GetProperty("phone").GetString(), item.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Candidates_SearchTagAndPaging()
    {
        await using var p = await Panel.StartAsync();
        var an = await p.CustomerAsync("Nguyễn An", "+84912345678");
        var percent = await p.CustomerAsync("Giảm 50% học phí", "+84987654321");
        await p.TagNoContactAsync(percent);
        Guid tagId;
        await using (var db = p.Rig.Db()) tagId = await db.CrmTags.Where(x => x.SystemKey == CrmTagSystemKeys.ZaloNoContact).Select(x => x.Id).SingleAsync();

        Assert.Equal([an], (await p.StatesAsync(new { search = "nguyễn" })).Keys);
        Assert.Equal([an], (await p.StatesAsync(new { search = "0912 345" })).Keys);
        Assert.Equal([an], (await p.StatesAsync(new { search = "+84912345678" })).Keys);
        Assert.Equal([percent], (await p.StatesAsync(new { search = "%" })).Keys);
        Assert.Equal([percent], (await p.StatesAsync(new { tagId })).Keys);
        Assert.Empty(await p.StatesAsync(new { search = "không có ai" }));

        await using (var db = p.Rig.Db())
        {
            db.CrmCustomers.AddRange(Enumerable.Range(0, 60).Select(i => new CrmCustomerModel
                { Id = Guid.NewGuid(), DisplayName = "Nhiều " + i, PhoneE164 = $"+8490000{i:0000}", CreatedAt = p.Rig.Clock.GetUtcNow().UtcDateTime }));
            await db.SaveChangesAsync();
        }
        var first = await p.StatesAsync(new { search = "Nhiều" });
        var second = await p.StatesAsync(new { search = "Nhiều", page = 2 });
        Assert.Equal((50, 10), (first.Count, second.Count));
        Assert.Empty(first.Keys.Intersect(second.Keys));
        Assert.Equal(60, (await p.StatesAsync(new { search = "Nhiều", all = true })).Count);

        // Nguồn Excel ở mức tối đa: 1.000 mã trong một yêu cầu; hơn thì từ chối. Không có đường GET nào nhận số qua URL.
        var ids = Enumerable.Range(0, 999).Select(_ => Guid.NewGuid()).Append(an).ToList();
        Assert.Equal([an], (await p.StatesAsync(new { ids })).Keys);
        await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/candidates", new { ids = ids.Append(Guid.NewGuid()) }), HttpStatusCode.BadRequest, "TOO_MANY_IDS");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await p.Http.GetAsync(Base + "/candidates?search=0912345678")).StatusCode);
    }

    [Fact]
    public async Task Candidates_StateFollowsMarksItemsTagAndMerge()
    {
        await using var p = await Panel.StartAsync();
        var c = new Dictionary<string, Guid>();
        var n = 0;
        foreach (var name in new[] { "queued", "looking", "not_found", "unavailable", "unknown", "cancelled", "sending", "invited", "friend", "blocked", "newphone", "kept" })
            c[name] = await p.CustomerAsync(name, $"+8490100{n++:0000}");
        var phones = new Dictionary<string, string>();
        await using (var db = p.Rig.Db())
        {
            foreach (var row in await db.CrmCustomers.ToListAsync()) phones[row.DisplayName] = row.PhoneE164!;
            var open = new FriendInviteBatchModel { Id = Guid.NewGuid(), SocialChannelId = p.ChannelId, ClientRequestId = Guid.NewGuid(), Status = FriendBatchStatus.Paused, CreatedAt = DateTime.UtcNow };
            db.FriendInviteBatches.Add(open);
            foreach (var status in new[] { "queued", "looking", "not_found", "unavailable", "unknown", "cancelled", "sending", "invited", "friend" })
            {
                var item = new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = open.Id, SocialChannelId = p.ChannelId, CrmCustomerId = c[status],
                    PhoneE164 = phones[status], Message = "Chào", Status = status, CreatedAt = DateTime.UtcNow };
                db.FriendInviteItems.Add(item);
                if (status is "sending" or "invited" or "friend")
                    db.FriendInviteMarks.Add(new FriendInviteMarkModel { PhoneE164 = item.PhoneE164, CrmCustomerId = item.CrmCustomerId!.Value, SocialChannelId = p.ChannelId, ItemId = item.Id, Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
            }
            // Đã không tìm thấy với số cũ, nay đổi số thì chọn lại được.
            db.FriendInviteItems.Add(new FriendInviteItemModel { Id = Guid.NewGuid(), BatchId = open.Id, SocialChannelId = p.ChannelId, CrmCustomerId = c["newphone"],
                PhoneE164 = "+84999999999", Message = "Chào", Status = "not_found", CreatedAt = DateTime.UtcNow });
            // Hồ sơ gốc đã mời, gộp hai lần vào "kept".
            var (middle, source) = (Guid.NewGuid(), Guid.NewGuid());
            db.CrmCustomerMergeRecords.AddRange(
                new CrmCustomerMergeRecordModel { Id = Guid.NewGuid(), KeptCustomerId = c["kept"], MergedCustomerId = middle, CreatedAt = DateTime.UtcNow },
                new CrmCustomerMergeRecordModel { Id = Guid.NewGuid(), KeptCustomerId = middle, MergedCustomerId = source, CreatedAt = DateTime.UtcNow });
            db.FriendInviteMarks.Add(new FriendInviteMarkModel { PhoneE164 = "+84999999998", CrmCustomerId = source, SocialChannelId = p.ChannelId, ItemId = Guid.NewGuid(), Nonce = Guid.NewGuid(), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        await p.TagNoContactAsync(c["blocked"]);

        var states = await p.StatesAsync();
        Assert.Equal(new Dictionary<string, string>
        {
            ["queued"] = "in_batch", ["looking"] = "in_batch", ["sending"] = "in_batch", ["not_found"] = "not_found", ["unavailable"] = "unavailable",
            ["unknown"] = "unknown", ["cancelled"] = "none", ["invited"] = "invited", ["friend"] = "friend", ["blocked"] = "no_contact",
            ["newphone"] = "none", ["kept"] = "invited",
        }, c.ToDictionary(x => x.Key, x => states[x.Value]));
        var list = (await DataAsync(await p.Http.PostAsJsonAsync(Base + "/candidates", new { }))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["cancelled", "newphone", "not_found", "unavailable", "unknown"],
            list.Where(x => x.GetProperty("canInvite").GetBoolean()).Select(x => x.GetProperty("name").GetString()).Order(StringComparer.Ordinal));

        // Hoàn tác gộp thì hồ sơ giữ lại không còn mang dấu.
        await using (var db = p.Rig.Db())
            await db.CrmCustomerMergeRecords.Where(x => x.KeptCustomerId == c["kept"]).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsUndone, true));
        Assert.Equal("none", (await p.StatesAsync(new { ids = new[] { c["kept"] } }))[c["kept"]]);
    }

    // ---- Tạo lượt ----

    [Fact]
    public async Task Create_WithoutConsent_Returns400()
    {
        await using var p = await Panel.StartAsync();
        var id = await p.CustomerAsync("An", "+84901234567");
        await RefusedAsync(await p.CreateAsync([id], consent: false), HttpStatusCode.BadRequest, "CONSENT_REQUIRED");
        var missing = await p.Http.PostAsJsonAsync(Base + "/batches", new { clientRequestId = Guid.NewGuid(), customerIds = new[] { id }, template = "Chào", staffId = p.UserId });
        await RefusedAsync(missing, HttpStatusCode.BadRequest, "CONSENT_REQUIRED");
        await using var db = p.Rig.Db();
        Assert.Equal(0, await db.FriendInviteBatches.CountAsync());
    }

    [Fact]
    public async Task Create_StoresConfirmerAndTimeFromSession_IgnoringBody()
    {
        await using var p = await Panel.StartAsync("Reviewer");
        var id = await p.CustomerAsync("Chị B", "+84901234567");
        var data = await DataAsync(await p.Http.PostAsJsonAsync(Base + "/batches", new
        {
            clientRequestId = Guid.NewGuid(), customerIds = new[] { id, id, Guid.NewGuid() }, template = " Chào {ten_khach}, em là {ten_nhan_vien} ở {ten_trang}. {la} ", consent = true, staffId = p.UserId,
            createdByUserId = Guid.NewGuid(), createdByName = "Người khác", staffName = "Người khác", consentConfirmedAt = "2020-01-01T00:00:00Z", socialChannelId = Guid.NewGuid()
        }));
        await using var db = p.Rig.Db();
        var batch = await db.FriendInviteBatches.SingleAsync();
        Assert.Equal((p.UserId, "Cô Lan", p.ChannelId, "running"), (batch.CreatedByUserId, batch.CreatedByName, batch.SocialChannelId, batch.Status));
        Assert.Equal(p.Rig.Clock.GetUtcNow().UtcDateTime, batch.ConsentConfirmedAt);
        var item = await db.FriendInviteItems.SingleAsync();
        var channel = await db.SocialChannels.Where(x => x.Id == p.ChannelId).Select(x => x.PageName).SingleAsync();
        Assert.Equal((id, "+84901234567", $"Chào Chị B, em là Cô Lan ở {channel}. {{la}}", "queued"), (item.CrmCustomerId, item.PhoneE164, item.Message, item.Status));
        // Màn tiến độ không cần số hay lời chào.
        Assert.Equal(["customerId", "id", "name", "possibleDuplicate", "status", "statusAt"],
            data.GetProperty("items")[0].EnumerateObject().Select(x => x.Name).Order());
        Assert.DoesNotContain("901234567", data.GetRawText());
    }

    [Fact]
    public async Task Candidates_All_FindsInvitablePeopleBehindManyInvitedOnes_UpToOneBatch()
    {
        await using var p = await Panel.StartAsync();
        var now = p.Rig.Clock.GetUtcNow().UtcDateTime;
        // 1.001 khách mới sửa gần nhất đều đã mời; 205 khách mời được nằm sau cùng.
        var done = Enumerable.Range(0, 1001).Select(i => new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = "Đã mời " + i, PhoneE164 = $"+8490{i:0000000}", CreatedAt = now }).ToList();
        var free = Enumerable.Range(0, 205).Select(i => new CrmCustomerModel { Id = Guid.NewGuid(), DisplayName = "Còn " + i, PhoneE164 = $"+8491{i:0000000}", CreatedAt = now.AddDays(-1 - i) }).ToList();
        await using (var db = p.Rig.Db())
        {
            db.CrmCustomers.AddRange(done); db.CrmCustomers.AddRange(free);
            db.FriendInviteMarks.AddRange(done.Select(x => new FriendInviteMarkModel { PhoneE164 = x.PhoneE164!, CrmCustomerId = x.Id, SocialChannelId = p.ChannelId, ItemId = Guid.NewGuid(), Nonce = Guid.NewGuid(), CreatedAt = now }));
            await db.SaveChangesAsync();
        }
        Assert.Equal(free.Take(200).Select(x => x.Id).ToHashSet(), (await p.StatesAsync(new { all = true })).Keys.ToHashSet());
        Assert.Empty(await p.StatesAsync(new { search = "Đã mời", all = true }));
    }

    [Fact]
    public async Task Create_ConfirmedByAnotherStaff_Returns409_AndCreatesNothing()
    {
        await using var p = await Panel.StartAsync();
        var id = await p.CustomerAsync("An", "+84901234567");
        var colleague = await p.ColleagueAsync("Admin");
        object Body(Guid? staffId) => new { clientRequestId = Guid.NewGuid(), customerIds = new[] { id }, template = "Chào", consent = true, staffId };
        Assert.Equal(p.UserId, (await DataAsync(await p.Http.GetAsync(Base + "/batches/current"))).GetProperty("staffId").GetGuid());
        await RefusedAsync(await colleague.PostAsJsonAsync(Base + "/batches", Body(p.UserId)), HttpStatusCode.Conflict, "STAFF_CHANGED");
        await RefusedAsync(await p.Http.PostAsJsonAsync(Base + "/batches", Body(null)), HttpStatusCode.Conflict, "STAFF_CHANGED");
        await using (var db = p.Rig.Db()) Assert.Empty(await db.FriendInviteBatches.ToListAsync());
        await DataAsync(await p.Http.PostAsJsonAsync(Base + "/batches", Body(p.UserId)));
    }

    [Fact]
    public async Task Create_SameClientRequestIdConcurrently_CreatesOneBatch()
    {
        await using var p = await Panel.StartAsync();
        var ids = new[] { await p.CustomerAsync("An", "+84901234567"), await p.CustomerAsync("Bình", "+84901234568") };
        for (var round = 0; round < 5; round++)
        {
            var requestId = Guid.NewGuid();
            var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => p.CreateAsync(ids, requestId: requestId)));
            var batches = new HashSet<Guid>();
            foreach (var reply in replies) batches.Add((await DataAsync(reply)).GetProperty("id").GetGuid());
            var batchId = Assert.Single(batches);
            await using var db = p.Rig.Db();
            Assert.Equal(1, await db.FriendInviteBatches.CountAsync(x => x.ClientRequestId == requestId));
            Assert.Equal(2, await db.FriendInviteItems.CountAsync(x => x.BatchId == batchId));
            await DataAsync(await p.ActAsync(batchId, "cancel"));
        }
    }

    [Fact]
    public async Task Create_ClientRequestIdOfAnotherUserOrChannel_Returns409()
    {
        await using var p = await Panel.StartAsync();
        var id = await p.CustomerAsync("An", "+84901234567");
        var requestId = Guid.NewGuid();
        await DataAsync(await p.CreateAsync([id], requestId: requestId));
        using var colleague = await p.ColleagueAsync("Reviewer");
        object Body(Guid staffId) => new { clientRequestId = requestId, customerIds = new[] { id }, template = "Chào", consent = true, staffId };
        var colleagueId = (await DataAsync(await colleague.GetAsync(Base + "/batches/current"))).GetProperty("staffId").GetGuid();
        await RefusedAsync(await colleague.PostAsJsonAsync(Base + "/batches", Body(colleagueId)), HttpStatusCode.Conflict, "REQUEST_ID_USED");
        var other = await p.OtherChannelAsync();
        await RefusedAsync(await other.Http.PostAsJsonAsync(Base + "/batches", Body(other.UserId)), HttpStatusCode.Conflict, "REQUEST_ID_USED");
    }

    [Fact]
    public async Task Create_WhileAnotherBatchIsOpen_Returns409()
    {
        await using var p = await Panel.StartAsync();
        var ids = new[] { await p.CustomerAsync("An", "+84901234567"), await p.CustomerAsync("Bình", "+84901234568") };
        var first = (await DataAsync(await p.CreateAsync([ids[0]]))).GetProperty("id").GetGuid();
        await RefusedAsync(await p.CreateAsync([ids[1]]), HttpStatusCode.Conflict, "BATCH_OPEN");
        await DataAsync(await p.ActAsync(first, "pause"));
        await RefusedAsync(await p.CreateAsync([ids[1]]), HttpStatusCode.Conflict, "BATCH_OPEN");
        await DataAsync(await p.ActAsync(first, "cancel"));

        // Hai yêu cầu khác nhau bấm cùng lúc: đúng một lượt được mở.
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => p.CreateAsync([ids[1]])));
        Assert.Equal(1, replies.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.Equal(5, replies.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        // Tài khoản Zalo khác không bị ảnh hưởng.
        await DataAsync(await (await p.OtherChannelAsync()).CreateAsync([ids[0]]));
    }

    [Fact]
    public async Task Create_SkipsNoContactTagAndAlreadyMarked()
    {
        await using var p = await Panel.StartAsync();
        var ok = await p.CustomerAsync("Mời được", "+84901234567");
        var tagged = await p.CustomerAsync("Không liên hệ", "+84901234568");
        var marked = await p.CustomerAsync("Đã mời", "+84901234569");
        var changedPhone = await p.CustomerAsync("Đã mời bằng số cũ", "+84901234570");
        var samePhone = await p.CustomerAsync("Trùng số", "+84901234567");
        await p.TagNoContactAsync(tagged);
        await p.MarkAsync(Guid.NewGuid(), "+84901234569");
        await p.MarkAsync(changedPhone, "+84901234571");
        await RefusedAsync(await p.CreateAsync([tagged, marked, changedPhone]), HttpStatusCode.BadRequest, "NO_RECIPIENT");

        var data = await DataAsync(await p.CreateAsync([tagged, ok, marked, changedPhone, samePhone]));
        Assert.Equal(1, data.GetProperty("total").GetInt32());
        Assert.Equal(ok, data.GetProperty("items")[0].GetProperty("customerId").GetGuid());
    }

    [Fact]
    public async Task Create_MessageOver150Chars_Returns400WithCustomerIds()
    {
        await using var p = await Panel.StartAsync();
        var shortName = await p.CustomerAsync("An", "+84901234567");
        var longName = await p.CustomerAsync("Annn", "+84901234568");
        var template = "{ten_khach}" + new string('x', 148);
        var data = await RefusedAsync(await p.CreateAsync([shortName, longName], template), HttpStatusCode.BadRequest, "MESSAGE_LENGTH");
        Assert.Equal([longName], data.GetProperty("customerIds").EnumerateArray().Select(x => x.GetGuid()));
        await using (var db = p.Rig.Db()) Assert.Equal(0, await db.FriendInviteBatches.CountAsync());
        await DataAsync(await p.CreateAsync([shortName], template)); // đúng 150 ký tự
    }

    [Fact]
    public async Task Create_RecipientAndTemplateLimits()
    {
        await using var p = await Panel.StartAsync();
        var id = await p.CustomerAsync("An", "+84901234567");
        await RefusedAsync(await p.CreateAsync([]), HttpStatusCode.BadRequest, "RECIPIENT_COUNT");
        await RefusedAsync(await p.CreateAsync(Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())), HttpStatusCode.BadRequest, "RECIPIENT_COUNT");
        await RefusedAsync(await p.CreateAsync([id], "   "), HttpStatusCode.BadRequest, "MESSAGE_REQUIRED");
        await RefusedAsync(await p.CreateAsync([id], requestId: Guid.Empty), HttpStatusCode.BadRequest, "REQUEST_ID_REQUIRED");
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("")]
    [InlineData("Onn")]
    public async Task Create_ModeOff_Returns409(string mode)
    {
        await using var p = await Panel.StartAsync(mode: mode);
        var id = await p.CustomerAsync("An", "+84901234567");
        await RefusedAsync(await p.CreateAsync([id]), HttpStatusCode.Conflict, "FRIEND_INVITE_OFF");
        Assert.Equal("Off", (await DataAsync(await p.Http.GetAsync(Base + "/batches/current"))).GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Create_TestPhonesMode_RejectsOtherPhones()
    {
        await using var p = await Panel.StartAsync(mode: "TestPhones");
        p.Rig.FriendInvites.TestPhones = ["0901234567"];
        var test = await p.CustomerAsync("Máy thử", "+84901234567");
        var real = await p.CustomerAsync("Khách thật", "+84901234568");
        var data = await RefusedAsync(await p.CreateAsync([test, real]), HttpStatusCode.Conflict, "TEST_PHONES_ONLY");
        Assert.Equal([real], data.GetProperty("customerIds").EnumerateArray().Select(x => x.GetGuid()));
        await DataAsync(await p.CreateAsync([test]));
    }

    // ---- Tiến độ và điều khiển ----

    [Fact]
    public async Task Current_ReturnsProgressAndRemainingOfThisChannelToday()
    {
        await using var p = await Panel.StartAsync();
        var empty = await DataAsync(await p.Http.GetAsync(Base + "/batches/current"));
        Assert.Equal(("On", 30, JsonValueKind.Null), (empty.GetProperty("mode").GetString(), empty.GetProperty("remainingToday").GetInt32(), empty.GetProperty("batch").ValueKind));

        var other = await p.OtherChannelAsync();
        // Đồng hồ của rig là 10:00 giờ Việt Nam ngày 16/12; đầu ngày là 17:00 UTC ngày 15/12.
        var midnight = new DateTime(2026, 12, 15, 17, 0, 0, DateTimeKind.Utc);
        await using (var db = p.Rig.Db())
        {
            var devices = await db.ZaloPersonalDevices.ToDictionaryAsync(x => x.SocialChannelId, x => x.Id);
            void Call(Guid channel, string kind, DateTime at) => db.ZaloPersonalActiveCalls.Add(new ZaloPersonalActiveCallModel
                { Id = Guid.NewGuid(), SocialChannelId = channel, DeviceId = devices[channel], Nonce = Guid.NewGuid(), Kind = kind, GrantedAt = at, NotAfter = at.AddSeconds(5), Outcome = "done" });
            Call(p.ChannelId, "friend-request", midnight);
            Call(p.ChannelId, "friend-request", midnight.AddHours(2));
            Call(p.ChannelId, "friend-request", midnight.AddSeconds(-1));
            Call(p.ChannelId, "friend-lookup", midnight.AddHours(3));
            Call(other.ChannelId, "friend-request", midnight.AddHours(4));
            await db.SaveChangesAsync();
        }
        await DataAsync(await p.CreateAsync([await p.CustomerAsync("An", "+84901234567"), await p.CustomerAsync("Bình", "+84901234568")]));
        await using (var db = p.Rig.Db())
            await db.FriendInviteItems.Where(x => x.Position == 0).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "invited"));

        var data = await DataAsync(await p.Http.GetAsync(Base + "/batches/current"));
        Assert.Equal(28, data.GetProperty("remainingToday").GetInt32());
        var batch = data.GetProperty("batch");
        Assert.Equal((2, "running"), (batch.GetProperty("total").GetInt32(), batch.GetProperty("status").GetString()));
        Assert.Equal((1, 1), (batch.GetProperty("counts").GetProperty("invited").GetInt32(), batch.GetProperty("counts").GetProperty("queued").GetInt32()));
        Assert.Equal(["An", "Bình"], batch.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(JsonValueKind.Null, (await DataAsync(await other.Http.GetAsync(Base + "/batches/current"))).GetProperty("batch").ValueKind);
    }

    [Fact]
    public async Task PauseResumeCancel_OnlyOnOwnChannel_AndOnlyFromValidStates()
    {
        await using var p = await Panel.StartAsync();
        var statuses = new[] { "queued", "looking", "found", "sending", "invited" };
        var ids = new List<Guid>();
        for (var i = 0; i < statuses.Length; i++) ids.Add(await p.CustomerAsync("K" + i, $"+8490123456{i}"));
        var id = (await DataAsync(await p.CreateAsync(ids))).GetProperty("id").GetGuid();
        await using (var db = p.Rig.Db())
            for (var i = 0; i < statuses.Length; i++)
            {
                var status = statuses[i];
                await db.FriendInviteItems.Where(x => x.Position == i).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status));
            }

        var other = await p.OtherChannelAsync();
        foreach (var action in new[] { "pause", "resume", "cancel" })
            await RefusedAsync(await other.ActAsync(id, action), HttpStatusCode.NotFound, "NOT_FOUND");

        var paused = await DataAsync(await p.ActAsync(id, "pause"));
        Assert.Equal(("paused", "nhan-vien"), (paused.GetProperty("status").GetString(), paused.GetProperty("pauseReason").GetString()));
        await DataAsync(await p.ActAsync(id, "pause")); // bấm lại không lỗi
        p.Rig.FriendInvites.Mode = "Off";
        await RefusedAsync(await p.ActAsync(id, "resume"), HttpStatusCode.Conflict, "FRIEND_INVITE_OFF");
        p.Rig.FriendInvites.Mode = "On";
        var resumed = await DataAsync(await p.ActAsync(id, "resume"));
        Assert.Equal(("running", JsonValueKind.Null), (resumed.GetProperty("status").GetString(), resumed.GetProperty("pauseReason").ValueKind));

        p.Rig.FriendInvites.Mode = "Off"; // tắt rồi vẫn huỷ được
        var cancelled = await DataAsync(await p.ActAsync(id, "cancel"));
        Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(["cancelled", "cancelled", "cancelled", "sending", "invited"], cancelled.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("status").GetString()));
        p.Rig.FriendInvites.Mode = "On";
        await RefusedAsync(await p.ActAsync(id, "resume"), HttpStatusCode.Conflict, "BATCH_STATE");
        await RefusedAsync(await p.ActAsync(id, "pause"), HttpStatusCode.Conflict, "BATCH_STATE");
    }
}
