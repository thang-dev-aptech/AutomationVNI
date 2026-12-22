# Kết bạn Zalo theo danh sách (tiện ích 1.9.0) — Implementation Plan

**Goal:** Nhân viên chọn khách từ CRM hoặc Excel, bấm một lần, tiện ích gửi lời mời kết bạn cách nhau 5–10 giây một người, CRM bảo đảm mỗi số tối đa một lời mời.

**Architecture:** CRM giữ lượt gửi, dòng chờ và dấu "đã mời". Sổ `active-calls` hiện có cấp giấy phép cho hai loại lời gọi mới và là đường duy nhất tới Zalo. Tiện ích xin giấy phép, trang `chat.zalo.me` gọi API, bảng bên có màn "Kết bạn".

**Tech Stack:** .NET 10, EF Core, PostgreSQL, xUnit + Testcontainers; Chrome MV3 bằng JS thuần, `node:test`, Chromium trong Docker qua `ext-safe.sh`.

**Spec:** `docs/superpowers/specs/2026-12-22-zalo-ket-ban-design.md`. Mã AC và K trong plan này là của spec đó. Người làm đọc cả hai.

## Global Constraints

- Mức gửi, theo ngày Việt Nam và theo kênh: 30 `friend-request`, 60 `friend-lookup`; giấy phép phải hết hạn trong 08:00–20:00. Mức chung giữ nguyên: 60 lời gọi mỗi giờ, 200 mỗi ngày.
- Nhịp: `FRIEND_STEP_MS = 6500` giữa hai lần bắt đầu tìm; `FRIEND_MIN_MS = 5000` là sàn giữa hai lời gọi cùng loại, kiểm ở CRM, phần nền và trang. Không dùng số ngẫu nhiên. Lời gọi khác loại (kết bạn ↔ tin cũ/tên nhóm) cách 15 giây như cũ.
- Mỗi lượt tối đa 200 người; mỗi trang danh sách 50 dòng; tệp tối đa 2 MB và 1.000 dòng; lời chào sau thay biến tối đa 150 ký tự.
- Không thêm quyền vào `manifest.json`. Không thêm thư viện ngoài vào tiện ích.
- Không có kỹ thuật che việc gửi tự động (spec §2). Không tự chạy tiếp sau dừng an toàn.
- Không số điện thoại, lời chào, mã Zalo, `imei`, `zpw_enk` hay cookie trong log, `netError`, `stats`, báo cáo kỹ thuật. Lỗi từ hai lời gọi mới chỉ thành mã hằng hoặc số nguyên.
- Số điện thoại và lời chào không ghi vào `chrome.storage`; chỉ nằm trong bộ nhớ từ lúc có giấy phép tới lúc giao `fire`.
- `PageMessage` không được tham chiếu `Crm` (`ModuleBoundaryTests`). Chiều `Crm → PageMessage` được phép.
- Test không gọi Zalo thật. Không đọc `.env` hay tệp bí mật.
- Sau mỗi task: commit, rồi một người khác review độc lập; đạt mới sang task sau.

## Review Focus

1. **Báo cáo gửi lại sau khi chat chuyển sang ẩn.** Tìm thành công, CRM không trả lời, chat thành ẩn, hàng `pendingReports` gửi lại: không payload nào được chứa mã Zalo đó. Test ở Task 5.
2. **Khách bị gộp rồi hoàn tác gộp.** Luật "một khách một lần" phải đúng ở cả hai trạng thái, kể cả gộp dây chuyền A→B→C. Test ở Task 2.
3. **Nhân viên mở tab Zalo thứ hai giữa lượt.** Người đang xử lý trở lại chờ, không mất lượt mời, và đóng tab thừa thì chạy tiếp. Test ở Task 5.
4. **Excel có cột số ở dạng chữ kèm dấu cách, dấu chấm, `+84`, và dòng trống ở giữa.** Vẫn đọc đúng, số dòng báo lỗi khớp với số dòng nhân viên thấy trong Excel. Test ở Task 3.
5. **Đóng màn Kết bạn khi đang gửi.** Lượt vẫn chạy; mở lại thấy đúng tiến độ, không tạo lượt thứ hai. Test ở Task 6.

---

## Hợp đồng xuyên suốt (mọi task đọc)

Đường đi của một lời gọi: CRM cấp phép → phần nền → cầu nối → trang → Zalo → trang → cầu nối → phần nền → CRM. Cầu nối (`bridge.js:108`, `:120`) và `reserveDecision` hiện chỉ chuyển các trường cũ, nên mọi trường dưới đây phải được thêm **tường minh** ở từng chặng.

### H1. Trường ở từng chặng

| Chặng | `friend-lookup` | `friend-request` | Task sửa |
|---|---|---|---|
| Nền → CRM `active-calls` | `kind, nonce, itemId` | `kind, nonce, itemId` | 5 |
| CRM → nền (200) | `ttlMs, phone` | `ttlMs, message` | 2 |
| `reserveDecision` → `driveRun` | `{ kind:'proceed', ttlMs, payload:{ phone } }` | `{ …, payload:{ message } }`; thiếu hoặc sai dạng → `release` + báo `not-sent` | 4 |
| Nền → trang `prepare` | `task, nonce, uid, itemId` | thêm `peerUid` | 4 (cầu nối), 5 (nơi gọi) |
| Nền → trang `fire` | `nonce, ttlMs, expectDocId, phone` | `nonce, ttlMs, expectDocId, message` | 4 (cầu nối), 5 (nơi gọi) |
| Trang → nền | `phase, reason, ageMs, errorCode?, friendResult?, peerUid?` | `phase, reason, ageMs, errorCode?, friendResult?` | 4 |
| Nền → CRM `active-calls/result` | `nonce, outcome, errorCode?, friendResult?, peerId?` | `nonce, outcome, errorCode?, friendResult?` | 5 |

`payload` chỉ là biến cục bộ của `driveRun`. Cầu nối kiểm kiểu và độ dài, bỏ trường lạ; `fire` của task cũ có `phone`/`message` thì bị từ chối `sai-lenh`.

### H2. Nhịp

Nhóm A: `friend-lookup`, `friend-request`. Nhóm B: `group-history`, `group-names`. Mỗi lần xin phải đạt **đồng thời hai điều kiện**: (1) với lời gọi gần nhất của tài khoản, theo ba dòng đầu; (2) với lời gọi **cùng loại** gần nhất, dù có lời gọi khác xen giữa, theo dòng "tìm → tìm" hoặc "mời → mời".

| Trước → sau | Khoảng cách tối thiểu |
|---|---|
| B → B, A → B, B → A | luật 15 giây hiện có, không đổi |
| tìm → mời của cùng dòng | 0, sau khi có kết quả tìm |
| tìm → tìm | 5.000 ms giữa hai lần tìm |
| mời → tìm (người kế) | 0 so với lời mời, sau khi có kết quả; vẫn chịu "tìm → tìm" |
| mời → mời | 5.000 ms giữa hai lần mời |

| Nơi | Đo từ | Ghi chú |
|---|---|---|
| CRM | `GrantedAt`. Hai truy vấn: lời gọi cuối của kênh, và giấy phép cuối của loại đang xin. Chỉ dùng luật A→A khi lời gọi cuối đã có `ResultAt` và cùng thiết bị. Còn mở thì `dang-co-luot` như cũ, dù đã qua 5 giây hay 10 giây | trần cứng |
| Phần nền | `friendPace = { lookupAt, requestAt, otherAt }` ở `storage.local` (chỉ mốc thời gian). Lưu tạm ngay trước `sendTab(fire)`; khi có kết quả thì thay bằng `lúc nhận − ageMs`, tức mốc phát thật hoặc muộn hơn một chút | tìm cách 6.500 ms, mời cách 5.500 ms. Chờ xong mới gửi `prepare`, để không tiêu hạn 10 giây của giấy phép |
| Trang | `performance.now()` ngay trước `nativeFetch`, theo từng loại | kiểm ở cả `prepare` và `fire`; mọi kết quả `sau-phat` (cả nhóm B) kèm `ageMs` = số ms từ lúc phát. Trang vừa tải lại không có mốc, nền đã giữ mốc phát thật nên vẫn đúng sàn; mất kết quả thì đã dừng an toàn |

`openRun` tính lịch theo loại việc sắp chạy: việc nhóm A dùng `friendPace` cùng trần giờ/ngày của `callLog`; việc nhóm B dùng `max(nextCallAt, nextActiveAt, max(lookupAt, requestAt) + 15.000)`: hai mốc cũ tính từ trước khi phát, nên phải thêm mốc phát thật của nhóm A. Sau khi phát việc nhóm A, `driveRun` không ghi lịch 15 giây lên việc nhóm A kế tiếp nhưng vẫn ghi `nextActiveAt` cho nhóm B. Hoãn do CRM trả về cho nhóm A nằm ở `friendRetryAt`, không đụng nhóm B.

**Một nơi duy nhất đặt hẹn giờ.** `scheduleActive` xoá hẹn trước đó, và phần đuôi `activeStep` hiện luôn hẹn theo `nextActiveAt` (lịch nhóm B), nên sẽ ghi đè lịch 6,5 giây. Task 5 sửa phần đuôi đó: sau `driveRun` và sau khi báo cáo được CRM nhận, gọi lại phép chọn việc và hẹn theo mốc nó trả về cho đúng loại việc kế (đã gồm trần giờ/ngày, `friendRetryAt`). `finalizeRun` không tự hẹn cho nhóm A. Mốc bằng hoặc trước hiện tại thì chạy ngay.

### H3. Trạng thái và phục hồi

| Mốc ghi bền cuối cùng của tiện ích khi Chrome tắt | Mở lại làm gì | CRM | Dòng về |
|---|---|---|---|
| `preparing` | bỏ lượt, không báo | chưa có giấy phép | giữ nguyên |
| `reserving` (kể cả CRM đã cấp mà phản hồi mất) | báo `not-sent` | 404 nếu chưa cấp; đã cấp thì gỡ dấu đúng nonce | tìm: `queued`; mời: `found` |
| `sending` (trước hay sau `sendTab`) | báo `unknown`, dừng an toàn | giữ dấu, dừng | tìm: `queued`; mời: `unknown` |
| đã ghi `pendingReports` | gửi lại báo cáo | tác dụng đúng một lần: lặp cùng outcome trả 200, khác outcome trả 409 `da-co-ket-qua` | theo kết quả |
| CRM đã chốt hết hạn trước khi báo cáo tới | bỏ báo cáo khi nhận `da-co-ket-qua` | giữ nguyên quyết định cũ | mời: `unknown` |

- `friendUids` nằm ở `storage.session`, mất khi tắt Chrome. Dòng `found` mà nền không còn mã thì tìm lại: `ReserveAsync` cho phép `friend-lookup` với dòng `queued` **hoặc** `found`.
- Sổ có hai đường tự đóng lời gọi mà không qua báo cáo: hết hạn (`expired`), chốt ở bước 3 của `DecideGrantAsync` và, riêng lời gọi kết bạn, ở cả `GetActiveCallStateAsync` vì người cuối của lượt không còn ai xin phép tiếp, và `ClearHaltAsync` (`user-cleared`). Cả hai phải gọi `CompleteAsync` với outcome đó, **trong cùng giao dịch**, để dòng không mắc ở `looking`/`sending`: tìm về `queued`, mời về `unknown` và giữ dấu. Báo cáo `not-sent` tới sau đó không đổi gì.
- `q1` có nhánh riêng cho nhóm A (nhánh hiện có đọc `run.ids`, không dùng được): giữ các kiểm chung về lượt, liên kết, tab, tài liệu, nonce; thêm `hiddenKnown(state)`; với lời mời thì lấy mã của đúng dòng từ `friendUids` và kiểm không ẩn. Chạy ở cả `preparing` và lúc nhận giấy phép.
- `finalizeRun` có nhánh riêng cho nhóm A; không rơi vào nhánh tên nhóm.
- Sau dừng an toàn, lượt ở CRM là `paused`. Chỉ `resume` của nhân viên mới đưa về `running`.

### H4. Mã Zalo về CRM

Chỉ kèm `peerId` khi, **ngay lúc dựng từng request, kể cả gửi lại**, tất cả đều đúng: liên kết và UID trùng với lúc tìm; `hiddenKnown(state)` là `true`; mã không ẩn theo danh sách vừa đọc. Thiếu một điều thì gửi `found` không kèm `peerId`; CRM đưa dòng về `queued`. Danh sách rỗng mà chưa `hiddenKnown` tính là **chưa biết**.

---

## File Structure

| Tệp | Vai trò |
|---|---|
| `src/Backend.Core/Modules/Crm/FriendInvites/FriendInviteModels.cs` (mới) | Lượt, dòng chờ, dấu đã mời, hằng trạng thái |
| `src/Backend.Application/Modules/Crm/FriendInvites/Application/` (mới) | `FriendInviteService`, `FriendInviteOptions`, `FriendInviteMessage`, DTO, `IFriendInviteStore` |
| `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application/IFriendCallPort.cs` (mới) | Cổng để sổ hỏi CRM mà không phụ thuộc module Crm |
| `src/Backend.Infrastructure/Modules/Crm/FriendInvites/Infrastructure/` (mới) | `EfFriendInviteStore`, `EfFriendCallPort` |
| `.../EfZaloPersonalStore.ActiveCalls.cs` | Luật cấp phép và kết quả cho hai loại mới |
| `src/Backend.Api/Modules/Crm/FriendInvites/Api/FriendInviteController.cs` (mới) | API cho thẻ bảng bên |
| `extensions/zalo/sheet.js` (mới) | Đọc `.xlsx` và `.csv`, hàm thuần |
| `extensions/zalo/core.js`, `hook.js` | Hai lời gọi Zalo, kiểm trước phát, phân loại mã |
| `extensions/zalo/background.js` | Nhịp, chọn việc, báo cáo, API bảng cho màn Kết bạn |
| `extensions/zalo/panel-friends.js` (mới) | Màn Kết bạn |

---

### Task 1: CRM giữ lượt gửi, danh sách và nhập Excel

**Files:**
- Create: `FriendInviteModels.cs`, thư mục `Crm/FriendInvites` ở Application và Infrastructure, `FriendInviteController.cs` (đường dẫn ở bảng trên), migration `AddZaloFriendInvites`
- Modify: `AppDbContext.cs`, nơi đăng ký DI của module Crm, `Program.cs` (options), `CrmTagModels.cs` và dịch vụ xoá thẻ, `CrmCustomerCareService.cs` (tách phần kiểm một dòng nhập để dùng chung)
- Test: `tests/Backend.Tests/Crm/FriendInviteApiTests.cs`, `tests/Backend.Tests/Crm/FriendInviteMessageTests.cs`

**Interfaces — Produces:**

```csharp
public static class FriendInviteStatus { // cột string, tối đa 16 ký tự
  public const string Queued="queued", Looking="looking", Found="found", Sending="sending", Invited="invited",
    Friend="friend", NotFound="not_found", Unavailable="unavailable", Unknown="unknown", Cancelled="cancelled"; }
public static class FriendBatchStatus { public const string Running="running", Paused="paused", Done="done", Cancelled="cancelled"; }

FriendInviteBatchModel : BaseEntity { Guid SocialChannelId; Guid CreatedByUserId; string CreatedByName; Guid ClientRequestId;
  string Status; string? PauseReason; DateTime ConsentConfirmedAt; }
FriendInviteItemModel : BaseEntity { Guid BatchId; Guid SocialChannelId; Guid CrmCustomerId; string PhoneE164; string Message;
  int Position; string Status; string? PeerId; bool PossibleDuplicate; DateTime? StatusAt; }
FriendInviteMarkModel { string PhoneE164 /*khoá chính*/; Guid CrmCustomerId; Guid SocialChannelId; string? PeerId; Guid ItemId; Guid Nonce; DateTime CreatedAt; }

public sealed class FriendInviteOptions { public string Mode {get;set;} = "Off"; /* Off | TestPhones | On */ public string[] TestPhones {get;set;} = []; }
public static string FriendInviteMessage.Expand(string template, string customerName, string staffName, string channelName);
```

Ràng buộc cơ sở dữ liệu:
- lượt: duy nhất `ClientRequestId`; duy nhất `SocialChannelId` khi `Status` là `running` hoặc `paused`;
- dấu: duy nhất `(SocialChannelId, PeerId)` khi `PeerId` khác null;
- dấu **không** có khoá ngoại cascade tới khách, lượt hay kênh; sống lâu hơn cả ba;
- `CrmTags.SystemKey` (string?, duy nhất khi khác null). Migration đặt `zalo-no-contact` cho thẻ chưa xoá trùng tên "Không liên hệ Zalo", không có thì tạo mới. Thẻ có `SystemKey` không xoá được (409), đổi tên và màu thì được.

API, tất cả dưới `api/zalo-personal/panel/friend-invites`, scheme `ZaloPanel`, giới hạn `PanelApiPolicyName`, kênh lấy từ claim `channel_id`:

| Đường | Vai trò | Vào → ra |
|---|---|---|
| `POST /candidates` `{search,tagId,page}` (chỉ đọc; POST để số trong ô tìm không vào URL) | Admin, ContentManager, Reviewer | `{ items:[{customerId,name,phone,state,stateAt}], total }`, 50 dòng |
| `POST /candidates` `{ids}` | như trên | tối đa 1.000 mã, cho nguồn Excel |
| `POST /import/preview` | Admin, ContentManager | `{rows:[{line,name,phone,note}]}` → `{rows:[{line,status:create\|existing\|invalid,message}], create, existing, invalid}` |
| `POST /import/commit` | Admin, ContentManager | cùng body → `{created, existing, invalid, customerIds}` |
| `POST /batches` | cả ba | `{clientRequestId, customerIds, template, consent}` → lượt |
| `GET /batches/current` | cả ba | `{ mode, remainingToday, batch: {id,status,pauseReason,total,counts,items}\|null }` |
| `POST /batches/{id}/pause`, `/resume`, `/cancel` | cả ba | lượt |

`state` của khách: `none`, `invited`, `friend`, `not_found`, `unavailable`, `unknown`, `in_batch`, `no_contact`.

- [ ] **Step 1: Viết test hỏng.** `FriendInviteMessageTests`: dùng lại các cặp vào/ra của test `expandQuickReply` trong `extensions/zalo/test/core.test.mjs`, gồm `{ten_khach}`, `{ten_nhan_vien}`, `{ten_trang}` và biến lạ giữ nguyên. `FriendInviteApiTests`, dựng theo `ZaloPersonalPanelTokenTests.Rig.StartAsync(panelApi: true)`:
  - `Import_ExistingPhone_KeepsNameAndNote_AndReturnsExistingCustomerOnce` (AC2; tệp có số đó hai lần thì dòng sau `invalid`)
  - `Preview_FourPhoneForms_OneCreateTwoDuplicateOneInvalid` (AC1, đúng bốn số của spec)
  - `Import_MissingName_UsesPhoneAsName`
  - `Import_Reviewer_IsForbidden_ForPreviewAndCommit` (AC13a)
  - `DeviceTokenAlone_CannotListImportOrCreate` (AC13b)
  - `Create_WithoutConsent_Returns400` (AC3); `Create_StoresConfirmerAndTimeFromSession_IgnoringBody` (K6: body giả tên và mã người khác)
  - `Create_SameClientRequestIdConcurrently_CreatesOneBatch` (AC4a: 8 request cùng lúc, cùng một `id` trả về)
  - `Create_WhileAnotherBatchIsOpen_Returns409`
  - `Create_SkipsNoContactTagAndAlreadyMarked` và `Create_MessageOver150Chars_Returns400WithCustomerIds`
  - `Create_ModeOff_Returns409`; `Create_TestPhonesMode_RejectsOtherPhones`
  - `SystemTag_CannotBeDeleted_ButCanBeRenamed`
  - `Candidates_ReturnsOnlyNamePhoneAndInviteState` (so đúng tập khoá JSON)
- [ ] **Step 2: Chạy, xác nhận hỏng.** `~/.dotnet/dotnet test tests/Backend.Tests --filter "FullyQualifiedName~FriendInvite"`. Expected: FAIL vì chưa có kiểu/endpoint.
- [ ] **Step 3: Viết model, migration, service, controller** theo interface trên. Người xác nhận lấy từ claim, không từ body. Nhập dùng `VietnamesePhoneNormalizer.TryNormalize` và giao dịch như `CommitCsvAsync`; ghi nhật ký `ZaloFriendImport` với số đếm. Không ghi số hay lời chào vào nhật ký.
- [ ] **Step 4: Chạy lại, cùng `ModuleBoundaryTests` và test nhập CSV cũ.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(crm): lượt gửi lời mời kết bạn Zalo và nhập danh sách`.

### Task 2: Giấy phép, dấu đã mời và nối hồ sơ

**Files:**
- Create: `IFriendCallPort.cs`, `EfFriendCallPort.cs`, migration `AddFriendCallItem` (cột `ItemId` của sổ, để báo kết quả tìm lại đúng dòng)
- Modify: `EfZaloPersonalStore.ActiveCalls.cs`, `ZaloPersonalContracts.cs`, `ZaloPersonalController.cs` (DTO cấp phép và kết quả), `ICustomerIdentityStore` + `CustomerIdentityLinking.cs`
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalFriendCallTests.cs`, bổ sung `ZaloPersonalActiveCallHttpTests.cs`

**Interfaces:**
- Consumes: bảng và hằng của Task 1; H1 (dòng CRM), H2 (dòng CRM), H3.
- Produces:

```csharp
public sealed record FriendCallPayload(string? Phone, string? Message);
public sealed record FriendCallDecision(FriendCallPayload? Payload, string? Refusal); // Refusal: "khong-con-hop-le" | "tam-dung" | "da-moi"
public sealed record FriendCallNext(Guid ItemId, string Step); // "lookup" | "request"; port tự tính, PageMessage không đọc model Crm
public interface IFriendCallPort { // mọi hàm chạy trong giao dịch và khoá kênh do sổ mở, cùng DbContext
  Task<FriendCallNext?> NextAsync(Guid channelId, CancellationToken ct);           // dòng kế của lượt running
  Task<FriendCallDecision> ReserveAsync(Guid channelId, Guid itemId, string kind, Guid nonce, DateTime now, CancellationToken ct);
  Task CompleteAsync(Guid channelId, Guid itemId, string kind, Guid nonce, string outcome, string? friendResult, string? peerId, DateTime now, CancellationToken ct);
  Task PauseForHaltAsync(Guid channelId, string reason, DateTime now, CancellationToken ct); } // reason: "dung-an-toan" | "doi-ket-noi"
Task<bool> CustomerIdentityLinking.AttachAsync(Guid customerId, SocialPlatform platform, Guid channelId, string externalId, CancellationToken ct); // false: mã thuộc khách khác
```

HTTP (thẻ thiết bị):
- `POST active-calls` nhận thêm `itemId` (bắt buộc với hai loại mới, cấm với loại cũ) → `{ ttlMs, phone }` hoặc `{ ttlMs, message }`.
- `POST active-calls/result` nhận thêm `friendResult`: tìm `found|not_found|unavailable`; mời `invited|friend|unavailable`; và `peerId` chỉ khi `found`.
- `GET active-calls/state` trả thêm `friend: { itemId, step: "lookup"|"request" } | null`.

Luật cấp phép, theo thứ tự, thêm vào `DecideGrantAsync`:
1. Các bước 0–3 giữ nguyên điều kiện và thứ tự, nhưng khi bước 3 tự đóng lời gọi hết hạn thì phải gọi `CompleteAsync(…, "expired")` trong cùng giao dịch (H3). `ClearHaltAsync` cũng vậy với `"user-cleared"`.
2. **Khoảng cách** (bước 4): theo bảng H2, dòng CRM.
3. Mức giờ và ngày chung giữ nguyên; thêm mức 30/60 theo loại (`het-han-ngay`).
4. Giờ: giờ Việt Nam ≥ 08:00:00 và `now + Ttl ≤ 20:00:00`, không thì `ngoai-gio` kèm `retryAfterMs` tới 08:00 gần nhất phía sau (07:59:59 → 1.000 ms, cùng ngày; 20:00 → 08:00 hôm sau).
5. `ReserveAsync`: khoá dòng khách `FOR UPDATE` rồi kiểm spec §6 "Kiểm lại ngay lúc cấp phép". Với `friend-request`, ghi dấu bằng `INSERT … ON CONFLICT DO NOTHING`; 0 dòng thì `da-moi`.

Luật "một khách một lần": từ chối nếu có dấu mà `CrmCustomerId` là khách này hoặc là khách đã gộp vào khách này, đi theo `CrmCustomerMergeRecordModel` có `IsUndone = false` tới hết chuỗi. Không sửa dấu khi gộp, nên hoàn tác gộp tự đúng.

Bảng kết quả trong `CompleteAsync`:

| Loại, outcome | Dòng | Dấu |
|---|---|---|
| lookup `done` + `found` + `peerId` | `found`, nối hồ sơ | — |
| lookup `done` + `found`, thiếu `peerId` (tiện ích đã mất mã) | `queued` | — |
| lookup `done` + `not_found` / `unavailable` | tương ứng | — |
| lookup `not-sent`, `unknown`, `expired`, `user-cleared` | `queued` | — |
| lookup / request `zalo-error` | `unavailable` | request: giữ |
| request `done` + `invited` / `friend` / `unavailable` | tương ứng | giữ |
| request `not-sent` | `found` | gỡ, chỉ khi `Nonce` khớp |
| request `unknown`, `expired`, `user-cleared` | `unknown` | giữ |

Mọi chỗ gọi `SetHalt` gọi `PauseForHaltAsync` trong cùng giao dịch. Thu hồi thiết bị, ngắt kênh, hoặc ghép một thiết bị vào kênh cũng tạm dừng lượt (K8), nên ngắt ở phía tiện ích rồi ghép lại không tự gửi tiếp. Hết dòng `queued`/`found`/đang chạy thì lượt thành `done`.

- [ ] **Step 1: Viết test hỏng** trong `ZaloPersonalFriendCallTests` (dựng theo `Rig` và `Clock` của `ZaloPersonalActiveCallLedgerTests`):
  - `FriendRequest_AfterPrevious_4900ms_Refused_5000ms_Granted` (AC16b)
  - `SameKindFloor_HoldsWithOtherKindBetween`: mời₁ → tìm₂ → mời₂, và tìm₁ → mời₁ → tìm₂; 4.900 ms từ chối, 5.000 ms cấp
  - `CallClosedByExpiry_Or_ClearHalt_SettlesItemAndKeepsMark`: kiểm dòng, dấu, báo cáo `not-sent` tới muộn, và lượt sau `resume`
  - `RepeatedResult_HasOneEffect`
  - `Request_RightAfterItsOwnLookupResult_IsGranted`; `Friend_AfterGroupCall_And_Reverse_Needs15Seconds` (AC16d, tham số `group-history` và `group-names`)
  - `PreviousFriendCallWithoutResult_KeepsTheOldOpenCallRule`
  - `Request31_And_Lookup61_AreRefused_ThenGrantedNextDayAt8am` (AC5): rải giấy phép qua nhiều giờ trong ngày để không chạm trần 60 mỗi giờ; kiểm cả lý do `het-han-ngay` và lần cấp lại hôm sau
  - `HourCap_59Used_LookupTakes60th_RequestWaitsThenContinuesSameItem`
  - `OpenFriendCall_BlocksAfter5sAnd10s_ThenExpiresAndHalts`
  - `Hours_195900_Granted_195955_And_075959_Refused` (AC11), kiểm cả `retryAfterMs`
  - `UnpairOrRepair_PausesBatch` (K8)
  - `TwoChannels_SamePhone_Concurrently_OneGrant` (AC4b, 20 vòng; hai kết nối PostgreSQL riêng, kiểm cả hai giao dịch đều kết thúc sạch)
  - `Mark_SurvivesLedgerCleanup_Merge_AndPhoneChange` (AC4c); `SamePeerOnOneChannel_OneGrant` (AC4d)
  - `MergedCustomer_WithNewPhone_OtherChannel_Refused` (AC4e), thêm chuỗi A→B→C và hoàn tác gộp (Review Focus 2)
  - `WhileQueued_TagAdded_PhoneChanged_OrMerged_Cancels` (AC10); `CreatorLockedOrRoleLost_PausesBatch` (AC10b)
  - `Attach_FirstLookup_ThenMessage_UsesChosenCustomer`; `PeerOwnedByOther_FlagsPossibleDuplicate`; `MessageAndLookupConcurrently_OneIdentity_AndLedgerCommits` (AC12a–c; hai `DbContext`, xác nhận giao dịch của sổ vẫn commit)
  - `OtherChannelDevice_CannotReserveOrReport` (AC13c)
  - `NotSent_ReleasesOwnMark_LateOrRepeatedNotSent_DoesNot` (AC14d, AC14e)
  - `Halt_PausesBatch_ClearHalt_DoesNotResume`
  - HTTP: `itemId` thiếu hoặc thừa → 400; `friendResult` sai bước → 400; phản hồi `friend-request` không có `phone` hay `peerId`
- [ ] **Step 2: Chạy, xác nhận hỏng.** `~/.dotnet/dotnet test tests/Backend.Tests --filter "FullyQualifiedName~FriendCall|FullyQualifiedName~ActiveCall"`.
- [ ] **Step 3: Viết cổng, luật cấp phép, kết quả, nối hồ sơ.** `AttachAsync` dùng `INSERT … ON CONFLICT DO NOTHING` rồi đọc chủ sở hữu và trả `true/false`. Không dựa vào ngoại lệ trùng khoá của EF: ngoại lệ làm hỏng giao dịch đang mở của sổ.
- [ ] **Step 4: Chạy lại cùng `ModuleBoundaryTests`, `ZaloPersonal*`, test gộp khách.** Expected: PASS, test sổ cũ không sửa.
- [ ] **Step 5: Kiểm đột biến:** bỏ `ON CONFLICT` guard, bỏ kiểm `Nonce` khi gỡ dấu, bỏ kiểm chuỗi gộp; mỗi lần đúng test tương ứng phải hỏng. Khôi phục.
- [ ] **Step 6: Commit** `feat(crm): giấy phép kết bạn, dấu đã mời và nối hồ sơ Zalo`.

### Task 3: Đọc Excel trong tiện ích

**Files:**
- Create: `extensions/zalo/sheet.js`, `extensions/zalo/test/sheet.test.mjs`, `extensions/zalo/test/fixtures/khach.xlsx` (lưu từ LibreOffice), `khach.csv`

**Interfaces — Produces** (`globalThis.ZaloSheet`, cũng `module.exports` như `core.js`):

```js
readSheet(bytes: Uint8Array, name: string) -> Promise<{ rows: Array<{ line: number, cells: Array<{ text: string, numeric: boolean }> }> }>
// ném Error với message là một trong: 'qua-lon' | 'qua-nhieu-dong' | 'khong-doc-duoc' | 'trong'
guessColumns(headerCells) -> { name: number, phone: number, note: number }   // -1 nếu không thấy
toRows(sheet, columns) -> Array<{ line, name, phone, note }>
```

`.xlsx`: đọc thư mục trung tâm của zip, giải nén `deflate-raw` bằng `DecompressionStream`, phân tích `workbook.xml`, `sharedStrings.xml` và trang đầu. Dùng bộ đọc thẻ XML nhỏ, không `DOMParser` (để chạy được trong Node và service worker). Cộng dồn byte sau giải nén, quá 20 MB thì `qua-lon`. `line` là số dòng Excel (thuộc tính `r`). Tên cột theo danh sách tiêu đề của `ParseCsvRowsAsync`.

- [ ] **Step 1: Viết test hỏng:**
  - tệp thật có `0901234567` dạng chữ, `901234567` dạng số, `+84 901.234.567`, `02838123456`: `phone` ra lần lượt `0901234567`, `0901234567`, `+84 901.234.567`, `02838123456` (AC1; CRM chuẩn hoá tiếp)
  - ô số có định dạng khoa học trả đủ chữ số; `.csv` có `9.01E+08` giữ nguyên chuỗi (CRM sẽ báo sai)
  - dòng trống ở giữa: `line` vẫn khớp Excel (Review Focus 4)
  - BOM UTF-8, dấu `;` làm phân cách, ô có ngoặc kép chứa xuống dòng
  - 1.001 dòng → `qua-nhieu-dong`; 2 MB + 1 byte → `qua-lon`; zip bung ra quá 20 MB → `qua-lon`; `.xls` và tệp có mật khẩu → `khong-doc-duoc`
- [ ] **Step 2: Chạy** `node --test extensions/zalo/test/sheet.test.mjs`. Expected: FAIL.
- [ ] **Step 3: Viết `sheet.js`.** Chỉ thêm `0` cho ô `numeric` có đúng 9 chữ số, bắt đầu bằng 3/5/7/8/9.
- [ ] **Step 4: Chạy lại.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(zalo-ext): đọc danh sách số từ Excel và CSV`.

### Task 4: Hai lời gọi Zalo trong trang

**Files:**
- Modify: `extensions/zalo/core.js`, `extensions/zalo/hook.js`, `extensions/zalo/bridge.js` (chuyển các trường mới)
- Test: `extensions/zalo/test/core.test.mjs`, `extensions/zalo/test/hook.test.mjs`

**Interfaces — Consumes:** H1, H2 (dòng Trang), H4. **Produces (`core`):**

```js
FRIEND_STEP_MS = 6500; FRIEND_MIN_MS = 5000; FRIEND_MESSAGE_MAX = 150
friendBase(map) -> string            // như cloudBase, đọc map.friend[0]; chỉ https zalo.me / *.zalo.me
friendLookupParams({ phone, imei }) -> { phone: '84…', avatar_size: 240, language: 'vi', imei, reqSrc: 40 }
friendRequestParams({ peerUid, message, imei }) -> { toid, msg, reqsrc: 30, imei, language: 'vi', srcParams: JSON.stringify({ uidTo: peerUid }) }
readFriendReply(keyText, text, step) -> Promise<{ reason: 'da-gui', friendResult, peerUid? } | { reason: 'loi-zalo', errorCode } | { reason: 'loi-giai-ma' | 'sai-du-lieu' }>
validPeerUid(v) -> boolean           // /^\d{1,30}$/
```

Địa chỉ: `GET /api/friend/profile/get?zpw_ver&zpw_type&params`; `POST /api/friend/sendreq?zpw_ver&zpw_type` với body `params`. Mã theo bước: tìm 216 → `not_found`; mời 225 và 222 → `friend`, 215 → `unavailable`, 0 → `invited`. Mã khác, hoặc mã đúng nhưng sai bước → `loi-zalo`.

Lệnh cho trang:
- `prepare { task, nonce, uid, itemId, peerUid? }`: `peerUid` chỉ với `friend-request`.
- `fire { nonce, ttlMs, expectDocId, phone? , message? }`.

`fire` của hai loại mới: kiểm `preSendReason` → đánh dấu bận, đốt nonce → `await` mã hoá → kiểm lại **đồng bộ** tài khoản, chat ẩn, một tab, hạn giấy phép, giờ < 20:00 → `nativeFetch`. Kiểm lại hỏng thì trả lý do `truoc-phat` và không đốt nhịp. Sau khi Zalo trả lời bước tìm, kiểm lại UID và danh sách ẩn: đổi thì trả `da-gui` với `friendResult: 'found'` nhưng **không kèm mã**, nên CRM đưa dòng về `queued` (bảng Task 2); mã ẩn, mã của chính mình, hoặc thiếu mã thì `unavailable` không kèm mã.

`preSendReason` nhận hai task mới và áp nhịp theo H2, dòng Trang; `reserveDecision` nhận `payload` theo H1, và bốn lý do 409 mới đều thành `release`, không dừng an toàn: `ngoai-gio` chờ `retryAfterMs`; `khong-con-hop-le` và `da-moi` chờ 0 (xét ngay người kế); `tam-dung` chờ 60.000 ms. Cầu nối chuyển đúng các trường H1.

- [ ] **Step 1: Viết test hỏng** ở `core.test.mjs` (tham số, địa chỉ từ chối host lạ và `http:`, bảng mã đủ mười tổ hợp mã × bước, `validPeerUid`, từng ô của bảng H2, `reserveDecision` với `payload` đúng, thiếu, sai dạng, và đủ bốn lý do mới) và `hook.test.mjs`:
  - lệnh đi qua `bridge.js` thật: trang nhận đủ trường H1, trường lạ bị bỏ, kết quả về đủ trường
  - gọi đúng một `fetch` mỗi `fire`; `fire` lặp cùng nonce không gọi thêm; `fire` không có `prepare` hợp lệ → 0 `fetch`, cho cả hai loại (K3)
  - chat chuyển sang ẩn trong lúc mã hoá → 0 `fetch` (AC9b phần trang)
  - danh sách ẩn chưa biết, UID đổi → 0 `fetch` (AC9c); UID đổi hoặc mất danh sách khi đang chờ phản hồi tìm → kết quả không có `peerUid` (AC9d)
  - mã tìm được là chat ẩn → `unavailable`, sự kiện phát ra không chứa mã (AC9a phần trang)
  - giấy phép tới sau 20:00 → 0 `fetch` (AC11b); nhịp 4.999 và 5.000 ms
  - lỗi mạng có URL chứa số → sự kiện chỉ có `loi-mang` (K7)
- [ ] **Step 2: Chạy** `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs`. Expected: FAIL.
- [ ] **Step 3: Viết.** `readObject` của `JSON.parse` không được thấy phản hồi hai lời gọi này: dùng `nativeParse` như `getmg-v2`.
- [ ] **Step 4: Chạy lại.** Expected: PASS, test cũ không sửa.
- [ ] **Step 5: Commit** `feat(zalo-ext): tìm theo số và gửi lời mời kết bạn trong trang Zalo`.

### Task 5: Phần nền chạy lượt gửi

**Files:**
- Modify: `extensions/zalo/background.js`, `extensions/zalo/test/world.mjs` (CRM giả và Zalo giả cho hai API), `extensions/zalo/test/chromium.test.mjs`

**Interfaces:**
- Consumes: HTTP của Task 1–2, lệnh của Task 4, toàn bộ H1–H4.
- Produces, thông điệp chỉ nhận từ `panel.html`, không cần chat đang mở: `friends-candidates`, `friends-import-preview`, `friends-import-commit`, `friends-create`, `friends-current`, `friends-batch { id, action: 'pause'|'resume'|'cancel' }`. Đi qua hàm riêng `friendsAction`, không dùng `panelAction` (hàm đó đòi chat và `seq`). `friendsAction` kiểm: người gửi là `panel.html`, đã ghép, không `blocked`, khoá lần đầu đã xong, `crmOrigin` hợp lệ, thẻ bảng còn hạn và đúng kênh; 401 thì xoá thẻ như `panelAction` và trả `need-crm`; liên kết đổi trong lúc chờ thì bỏ kết quả. Trả `{ ok, data }` hoặc `{ error: 'need-crm'|'forbidden'|'conflict'|'invalid'|'network'|'locked', data? }`. `state-changed` có thêm `friends: { running: boolean, seq: number }`: `running` là CRM vừa trả `friend`, `seq` tăng mỗi khi một bước kết bạn kết thúc hoặc lượt đổi trạng thái, để màn Kết bạn biết lúc cần đọc lại `friends-current`. Nền không tự đếm số người còn lại; CRM là nơi duy nhất biết.

Hành vi:
- `openRun`: sau tên nhóm và tin cũ. Chỉ khi không còn nhóm nào cần hỏi tên và tin cũ không còn nhóm kế (hoặc đang tạm dừng), và `active-calls/state` trả `friend`, mở lượt `friend-lookup` hoặc `friend-request`. Bước `request` mà `friendUids[itemId]` không còn thì mở `friend-lookup` cho dòng đó.
- Nhịp theo H2, phục hồi theo H3, mã Zalo theo H4. Bước mời chạy ngay sau bước tìm, không qua `activeSoon` 3 giây.
- `friendUids` nằm ở `chrome.storage.session`; xoá mã khi nó vào danh sách ẩn, khi dòng kết thúc, khi đổi UID hoặc ngắt kết nối. `callLog`, `activeRun` chỉ giữ `itemId`, không giữ số, lời chào, mã Zalo.
- `pendingReports` chỉ lưu `{ link, nonce, outcome, errorCode?, itemId, friendResult }`. Lúc gửi mới lấy `peerId` từ `friendUids` theo H4.
- Bốn lý do `release` mới (Task 4) ghi vào `friendRetryAt`: chỉ lượt kết bạn bị hoãn, tên nhóm và tin cũ không bị ảnh hưởng.
- Khoá lần đầu chưa xong thì mọi `friends-*` trả `locked`.

- [ ] **Step 1: Mở rộng `world.mjs`:** Zalo giả ghi `{ kind: 'friend-lookup'|'friend-request', at }`, cho đặt mã trả về và độ trễ theo số; CRM giả áp đúng H2, mức ngày, dấu theo nonce, bảng kết quả Task 2. Thêm `w.restartBrowser()`: tắt hẳn Chromium rồi mở lại **cùng hồ sơ**, nên mất `storage.session`.
- [ ] **Step 2: Viết test hỏng**, tên bắt đầu `Chromium 1.9.0 nền:`:
  - `10 người, các lời mời cách nhau 5–10 giây` (AC16a): chạy bằng bộ hẹn giờ thật, test không gọi `runActive()` hay gửi sự kiện đánh thức; đo cả tìm → mời cùng người (dưới 3 giây) và người này → người kế; `tìm chậm rồi nhanh vẫn cách ít nhất 5 giây` (AC16c); `phát chậm 2 giây sau khi cấp, rồi tải lại trang: hai sendreq thực vẫn cách ít nhất 5 giây, và lời gọi nhóm B kế vẫn cách 15 giây` (cố định độ lệch để lịch cũ rơi trước giây 17, đo tại Zalo giả); `xen với tên nhóm và với tin cũ, cả hai chiều, vẫn cách 15 giây` (AC16d, bốn phép đo)
  - `216, 225, 215, 222 thì chạy tiếp, không dừng` (AC6)
  - `mã lạ, 216 ở bước mời, mất mạng sau phát đều dừng; gỡ dừng thì tên nhóm và tin cũ chạy lại, kết bạn chờ tới khi bấm Tiếp tục` (AC7)
  - `hai số cùng ra một mã Zalo thì đúng một sendreq` (AC4d)
  - `chưa biết danh sách ẩn hoặc đổi tài khoản thì không gọi; mất danh sách lúc đang tìm thì dòng về chờ, 0 sendreq` (AC9c, AC9d)
  - `ngắt kết nối rồi ghép tài khoản khác: không sendreq nào từ tài khoản mới` (K8)
  - `friends-* từ popup.html, từ trang Zalo, hoặc khi thẻ hết hạn thì bị từ chối`
  - `đóng tab ngay sau khi phát thì không rõ và không gửi lại` (AC8)
  - `mã ẩn không có trong request nào về CRM` và `chuyển sang ẩn giữa hai bước` (AC9a, AC9b)
  - `báo cáo tìm gửi lại không mang mã khi chat đã ẩn, và khi nền chưa biết danh sách ẩn; dòng về chờ, 0 sendreq` (Review Focus 1, H4)
  - phục hồi, mỗi ca một test, dùng `restartBrowser()`, và kiểm **cả** số `sendreq` cuối cùng, trạng thái dòng, dấu và trạng thái dừng:
    - tắt khi chưa cấp cho người kế → chạy tiếp, mỗi người đúng **một** `sendreq` (AC14a)
    - tắt ở `reserving` sau khi CRM đã cấp lời mời → dấu được gỡ, tìm lại, người đó cuối cùng nhận đúng **một** (AC14d)
    - tắt ngay trước `sendTab` khi đã ghi `sending` → **0** `sendreq`, `unknown`, dừng (AC14f)
    - tắt khi trang đã nhận lệnh nhưng chưa phát (trang giả giữ lại trước `fetch`) → **0** `sendreq`, `unknown`, dừng (AC14f)
    - tắt khi Zalo giả đã nhận `sendreq` mà nền chưa có kết quả → **một** `sendreq`, `unknown`, dừng (AC14b, AC14f)
    - ba ca trên: gỡ dừng rồi bấm Tiếp tục cũng không gửi lại người đó
    - tắt sau khi CRM ghi kết quả → người kế chạy tiếp, người trước vẫn đúng **một** (AC14c)
  - `chat thành ẩn sau prepare, trước khi nhận giấy phép mời: báo not-sent, dấu đúng nonce được gỡ, 0 sendreq`
  - `CRM cấp trước 20:00, phản hồi tới sau 20:00: 0 lời gọi tới Zalo, CRM nhận not-sent đúng nonce` (AC11b, qua cầu nối thật)
  - `mở tab Zalo thứ hai giữa lượt thì chờ, đóng đi thì gửi tiếp` (Review Focus 3)
  - AC15, chạy cả thành công lẫn lỗi, kiểm theo từng nơi: báo cáo kỹ thuật, log, `netError`, `stats`, `storage.local` và `storage.session` không có số, lời chào (riêng `friendUids` được có mã Zalo); `imei`, `zpw_enk`, cookie không có trong thông điệp cầu nối và request CRM; cầu nối chỉ có số và lời chào ở lệnh `fire`
- [ ] **Step 3: Chạy** `ext-safe.sh "$PWD" '^Chromium 1\.9\.0 nền' 1800`. Expected: FAIL.
- [ ] **Step 4: Viết phần nền.** Chờ điều kiện trong test, không nghỉ cố định.
- [ ] **Step 5: Chạy lại nhóm trên và `'Chromium 1\.4\.0|Chromium 1\.8\.0 nền'`.** Expected: PASS.
- [ ] **Step 6: Kiểm đột biến:** bỏ sàn 5 giây; trả phần đuôi `activeStep` về hẹn theo `nextActiveAt`; bỏ kiểm `hiddenKnown` ở H4; bỏ chuyển `phone` ở cầu nối; coi `sending` là `not-sent` khi thức dậy. Đúng test tương ứng phải hỏng. Khôi phục.
- [ ] **Step 7: Commit** `feat(zalo-ext): phần nền gửi lời mời theo lượt của CRM`.

**Bổ sung sau review vòng 1 của Task 5–6:**
- `friend` trong `active-calls/state` có thêm `batchId`; `activeRun` giữ mã này, nên tạm dừng hay huỷ chỉ chặn bước đang chờ của đúng lượt đó.
- `batches/current` trả `staffId`; `friends-create` gửi lại `staffId`. Thiếu hoặc khác người đang đăng nhập thì CRM trả 409 `STAFF_CHANGED`, màn bỏ phần đang soạn.
- `candidates` nhận `all: true` cho nút "Chọn tất cả": CRM đi hết danh sách và trả tối đa 200 người mời được.
- `storage.session['friendRequest|<CRM|UID>|<staffId>']` chỉ giữ mã yêu cầu đang chưa rõ kết quả, để mở lại bảng vẫn dùng đúng mã đó.
- Giữ chỗ dùng đúng bản cấu hình đã kiểm trong khoá; 401 lúc giữ chỗ xử lý ngoài khoá.

### Task 6: Màn Kết bạn

**Files:**
- Create: `extensions/zalo/panel-friends.js`
- Modify: `panel.html` (nạp `sheet.js`, `panel-friends.js` trước `panel-home.js`), `panel-home.js`, `panel.css`, `test/chromium.test.mjs`

**Interfaces — Consumes:** thông điệp `friends-*` của Task 5, `ZaloSheet` của Task 3. **Produces:** `globalThis.ZaloFriends = { render(root), update(state) }`.

Hành vi theo spec §4–§5 và bản phác ở đó. Thêm:
- ô `['🤝','Kết bạn','friends', <"còn N lời mời hôm nay" | "Đang gửi a/b" | "Chưa bật">]` trong nhóm KHÁCH HÀNG; không bị `blocked` làm mờ (các ô khác của nhóm vẫn mờ như cũ);
- `mode === 'screen:friends'` không bị vẽ lại khi có `state-changed`, `panel-changed`, đổi chat; chỉ gọi `update()` cho phần tiến độ, nên lựa chọn, ô tìm và lời chào đang gõ không mất;
- `clientRequestId` tạo khi mở phần soạn, đổi sau khi tạo lượt thành công; bấm lại sau lỗi mạng dùng lại mã cũ;
- "Chọn tất cả" chọn các dòng khớp bộ lọc và mời được, tối đa 200;
- mọi chữ lấy từ dữ liệu đặt bằng `textContent`.

- [ ] **Step 1: Viết test hỏng**, tên bắt đầu `Chromium 1.9.0 màn Kết bạn:`:
  - `nút gửi mờ tới khi đủ người, lời chào và tick` (AC3)
  - `mở được khi chưa mở chat và khi đang ở chat ẩn, không gửi panel-view`
  - `bấm gửi hai lần nhanh chỉ một lượt` (AC4a)
  - `nhập Excel: xem trước, lưu, nguồn chuyển sang tệp` (dùng `DOM.setFileInputFiles` với `khach.xlsx`)
  - `Reviewer không thấy nút nhập`
  - `đổi chat khi đang soạn không mất lựa chọn`
  - `đóng màn khi đang gửi, mở lại thấy tiến độ` (Review Focus 5)
  - `tên khách chứa thẻ HTML hiện nguyên văn`
  - `dừng an toàn: hiện lý do, cần Gỡ dừng rồi Tiếp tục`
- [ ] **Step 2: Chạy** `ext-safe.sh "$PWD" '^Chromium 1\.9\.0 màn' 1200`. Expected: FAIL.
- [ ] **Step 3: Viết màn.** Màu và kiểu dùng lại `panel.css`.
- [ ] **Step 4: Chạy lại, cùng `'Chromium 1\.8\.0'`.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(zalo-ext): màn Kết bạn trong bảng bên`.

### Task 7: Bản 1.9.0, kiểm toàn bộ, hướng dẫn đo thật

**Files:**
- Modify: `extensions/zalo/manifest.json` (`version` 1.9.0; `name` "VNI Zalo → CRM"; `description` bỏ "Không gửi tin vào Zalo", ghi "Không tự gửi tin nhắn; gửi lời mời kết bạn khi nhân viên yêu cầu"), `README.md`, `popup.html` (câu "chỉ nhận"), `docs/DEPLOYMENT.md` (cấu hình `ZaloFriendInvites`), `~/.local/share/automationvni-review/ext-safe.sh`
- Create: `docs/zalo-ket-ban-do-that.md`

- [ ] **Step 1: README và hướng dẫn đo.** Hướng dẫn liệt kê bốn phép đo ở spec §10, chạy ở mức `TestPhones` với hai tài khoản của trung tâm. Người đo gửi lại báo cáo kỹ thuật, không gửi số hay nội dung.
- [ ] **Step 2: Chia bộ Chromium để chạy nhanh hơn.** Thêm `SHARD=i/n` cho `ext-safe.sh` (dùng `--test-shard` nếu áp được cho một tệp, không thì chia theo mẫu tên), tên container riêng, mỗi container 2 GB và 2 CPU, tối đa 2 container cùng lúc, và chỉ chạy khi máy còn trống ít nhất 5 GB RAM. Kiểm tổng số test của các phần bằng số test khi chạy liền.
- [ ] **Step 3: Chạy toàn bộ:** test Node của tiện ích, `build-extension.mjs --check`, `~/.dotnet/dotnet test` cho toàn bộ backend, và bộ Chromium hai phần. Expected: 0 fail.
- [ ] **Step 4: Commit** `docs(zalo-ext): ghi bản 1.9.0`, rồi review cuối toàn nhánh `origin/main..HEAD`.
- [ ] **Step 5: Đóng gói** `zalo-extension-1.9.0.zip` từ commit đã PASS, cùng bộ tệp như 1.8.0 thêm `sheet.js` và `panel-friends.js`. Mức cấu hình ở mọi môi trường vẫn là `Off`.

---

## Thứ tự và phụ thuộc

Task 1 → 2 → 5 → 6 → 7. Task 3 và 4 không phụ thuộc Task 1–2 nên làm song song được. Không giao cùng một tệp cho hai agent cùng lúc.
