# Chiến dịch gửi tin Zalo cá nhân — kế hoạch triển khai

> **Cho agent thực hiện:** dùng superpowers:subagent-driven-development hoặc superpowers:executing-plans, làm từng việc một. Các bước dùng ô `- [ ]` để theo dõi.

**Mục tiêu:** nhân viên soạn một chiến dịch, xem trước, xác nhận; CRM tự nhả từng tin vào hàng gửi Zalo cá nhân đang có.

**Kiến trúc:** ba bảng mới (chiến dịch, mục, ảnh). Mỗi mục được giao thành một lượt `ZaloPersonalSendAttempts` bình thường mang `CampaignItemId`. Mọi việc chạy trong khung khoá kênh `EfZaloPersonalSendStore.InChannelAsync` đã có: sau khi chốt hạn và sau khi làm việc, một lớp duy nhất chuyển kết quả lượt thành trạng thái mục. Nhịp nền 2 giây hiện có giao lượt kế tiếp. Tiện ích không đổi.

**Công nghệ:** .NET 10, EF Core/PostgreSQL, React (CrmApp), vitest. Không thêm thư viện.

**Thiết kế:** `docs/superpowers/specs/2026-12-29-zalo-chien-dich-design.md`. Kế hoạch lập luận từ bản này; mâu thuẫn thì bản thiết kế thắng.

## Ràng buộc chung

- Bảy bất biến ở §10 của thiết kế áp cho mọi việc dưới đây.
- Hạn: 150 tin chiến dịch mỗi tài khoản mỗi ngày giờ Việt Nam, nằm trong `DailyLimit` (200); luôn chừa ít nhất 50 cho tin gõ tay. 1 tin chiến dịch mỗi hội thoại mỗi ngày. Tối đa 1.000 người nhận. Chữ sau khi ghép 1–2.000 ký tự. Ảnh theo `ZaloPersonalSendRules.ImageExtension` (JPG/PNG/WebP ≤ 8 MB). Giờ gửi mặc định 08:00–21:00. Nháp giữ 24 giờ; ảnh giữ 24 giờ sau khi xong; chat chưa đồng bộ chờ 24 giờ; không máy nhận thì nghỉ 60 giây.
- `ZaloCampaign:Mode` = `Off` (mặc định, cả khi giá trị lạ) | `Groups` | `On`.
- Xem: Admin, ContentManager, Reviewer. Sửa: Admin, ContentManager. Kiểm ở máy chủ.
- Không thêm lời gọi Zalo nào, không giả nhịp gõ, không tự đổi chữ, không tự chạy tiếp sau khi Zalo báo lỗi.
- Không ghi nội dung tin, tên khách, mã Zalo vào nhật ký. Lớp yêu cầu có nội dung là `class`, không phải `record`. Tìm theo tên đi bằng POST, không để tên trong URL.
- Hành vi gửi tay không đổi, trừ việc đi trước lượt chiến dịch đang chờ. Test gửi tay hiện có phải đạt mà không sửa kỳ vọng.
- Kho mã công khai: không ghi mã Zalo thật, địa chỉ nội bộ, đường dẫn máy vào code, tài liệu, commit.
- Trong mỗi việc: viết test cùng code, `dotnet build` / `npx vite build` đạt, commit. **Cả bộ test chạy một lượt ở Việc 13**, không chạy sau từng việc.

## Điểm cần soi

1. Hai người cùng bấm "Bắt đầu", "Tiếp tục" hoặc "Tạm dừng" một lúc: chỉ một thay đổi có hiệu lực, không giao hai lượt (Việc 7: `ConcurrentStartsDispatchOnce`).
2. Sửa mẫu khi một tin đang ở máy: tin đó đi với chữ cũ đúng một lần, mục không nhận thêm chữ mới (Việc 7: `EditWhileClaimedNeverResends`).
3. Máy chủ tắt qua cả hạn ngừng: mở lại thì mục còn chờ "Hết hạn", không tin nào đi (Việc 5: `RestartAfterDeadlineSendsNothing`).
4. Qua 0 giờ Việt Nam, tin đầu ngày là tin **gõ tay**: số tin chiến dịch hôm qua không được tính sang hôm nay (Việc 3: `ManualFirstClaimOfTheDayResetsCampaignCount`).
5. Tên khách có biểu tượng cảm xúc, xuống dòng hoặc rất dài làm một người vượt 2.000 ký tự: chỉ người đó bị bỏ ra, những người khác vẫn gửi (Việc 6: `OnlyTheOverlongRecipientIsExcluded`).

## Cấu trúc file

Viết tắt: `CORE` = `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal`, `APP` = `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application`, `INF` = `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure`, `API` = `src/Backend.Api/Modules/PageMessage/ZaloPersonal/Api`, `T` = `tests/Backend.Tests/ZaloPersonal`, `FE` = `CrmApp/src/features/campaigns`.

| File | Trách nhiệm |
|---|---|
| `CORE/ZaloCampaignModels.cs` (mới) | ba thực thể, hai enum |
| `APP/ZaloCampaignOptions.cs`, `APP/ZaloCampaignTemplate.cs`, `APP/ZaloCampaignRules.cs` (mới) | công tắc; ghép mẫu; giờ gửi, hạn, ước tính (thuần, không CSDL) |
| `APP/ZaloCampaignContracts.cs` (mới) | mã lý do, khung nhìn, `IZaloCampaignStore` |
| `INF/ZaloCampaignLedger.cs` (mới) | **nơi duy nhất** đổi kết quả lượt thành trạng thái mục; hết việc, hết hạn, dọn |
| `INF/EfZaloPersonalSendStore.Campaign.cs` (mới) | chọn mục kế tiếp, giao lượt, kiểm lại lúc máy nhận |
| `INF/EfZaloCampaignStore.cs`, `.Actions.cs`, `.Read.cs` (mới) | nháp và người nhận; hành động; danh sách, chi tiết |
| `INF/ZaloCampaignGate.cs` (mới) | ngắt kết nối, xoá khách, xoá dữ liệu kênh |
| `API/ZaloCampaignController.cs` (mới) | đường API |
| `FE/…` (mới) | màn hình |

---

### Việc 1: Luật thuần

**File:** tạo `APP/ZaloCampaignOptions.cs`, `APP/ZaloCampaignTemplate.cs`, `APP/ZaloCampaignRules.cs`; test `T/ZaloCampaignRulesTests.cs`.

**Tạo ra:**

```csharp
public sealed class ZaloCampaignOptions            // mục cấu hình "ZaloCampaign"
{ public const string Off="Off", Groups="Groups", On="On"; public string Mode {get;set;} = Off;
  public string EffectiveMode {get;}               // lạ => Off, không phân biệt hoa thường
  public bool Allows(bool isGroup); }

public static class ZaloCampaignTemplate
{ public static IReadOnlyList<string> UnknownTokens(string template);   // nguyên cả ngoặc: "{ten_khachh}", không lặp
  public static string Render(string template, string? name, string fallback, string staffName, string accountName);
  public static string? RealName(string? name);    // null khi trống hoặc chỉ gồm chữ số
  public static bool UsesStaffName(string template); }

public static class ZaloCampaignRules
{ public const int MaxRecipients=1000, DayLimit=150, KeptForManual=50, DefaultFrom=480, DefaultTo=1260;
  public static int LimitFor(int dailyLimit);      // Clamp(dailyLimit - 50, 0, 150)
  public static bool InHours(DateTime utc, int from, int to);           // from <= phút VN < to
  public static DateTime NextOpening(DateTime utc, int from, int to);   // utc nếu đang trong giờ
  public static DateTime DayStartUtc(DateTime utc);                     // 0 giờ VN của ngày đó, theo UTC
  public static ZaloCampaignEstimate Estimate(int count, DateTime startUtc, int from, int to, int usedToday, DateTime nowUtc, DateTime? stopUtc, int limit); }
public sealed record ZaloCampaignEstimate(int Days, int Reachable);
```

- `Render` ghép một lượt bằng một `Regex.Replace`; giá trị biến không được ghép tiếp. Dấu `{` lẻ hoặc `{}` là chữ thường; `{x}` với `x` không rỗng, không chứa ngoặc, khác ba biến là chữ sai (kể cả `{ ten_khach }`).
- `Estimate`: 15 giây mỗi tin. Mỗi ngày gửi được `min(limit còn lại của ngày, số phút còn trong giờ × 4)`; `limit còn lại` = `limit`, riêng ngày của `nowUtc` là `max(0, limit - usedToday)` (trừ **trước** khi lấy `min`). `limit <= 0`, `count <= 0` hoặc `from >= to` → `Days = 0, Reachable = 0`, trả ngay, không vào vòng lặp ngày. `Days` = số ngày có gửi kể từ ngày gửi đầu tiên; `Reachable` = số tin kịp trước `stopUtc` (không đặt thì bằng `count`).

- [ ] **Viết test** với các khẳng định:

```csharp
UnknownTokens("Chào {ten_khachh} {ten_khach} {ten_khachh}") == ["{ten_khachh}"]
UnknownTokens("giá { 5 } {} {") == ["{ 5 }"]
Render("Chào {ten_khach}, {ten_nhan_vien} - {ten_trang}", "{ten_trang}", "bạn", "Lan", "TS1") == "Chào {ten_trang}, Lan - TS1"   // C6
Render("Chào {ten_khach}", "  ", "bạn", …) == "Chào bạn";  Render(…, "0901234567890", …) == "Chào bạn"                            // C5
RealName(" An ") == "An"; RealName("123") == null
new ZaloCampaignOptions{Mode="bat"}.EffectiveMode == "Off"; Mode "groups": Allows(true) && !Allows(false)
LimitFor(200) == 150; LimitFor(500) == 150; LimitFor(100) == 50; LimitFor(20) == 0
// giờ Việt Nam = UTC+7
InHours(2027-02-06T01:00Z, 480, 1260); !InHours(2027-02-06T00:59Z, …); !InHours(2027-02-06T14:00Z, …)
NextOpening(2027-02-06T14:00Z, 480, 1260) == 2027-02-07T01:00Z
DayStartUtc(2026-12-31T17:00Z) == 2026-12-31T17:00Z; DayStartUtc(2026-12-31T16:59Z) == 2026-12-30T17:00Z
Estimate: bắt đầu 08:00 VN, used 0, limit 150: 24 → Days 1; 310 → 3; 600 → 4
Estimate: 310, dừng cùng ngày 08:10 VN → Reachable 40; như vậy với usedToday 100 → vẫn 40; usedToday 130 → 20; usedToday 200 → 0
Estimate: limit 0, không hạn dừng → Days 0, Reachable 0
```

- [ ] **Viết code**, build, commit `feat(zalo): luật ghép mẫu và giờ gửi của chiến dịch`.

### Việc 2: Bảng dữ liệu

**File:** tạo `CORE/ZaloCampaignModels.cs`; sửa `CORE/ZaloPersonalSendAttemptModel.cs`, `CORE/ZaloPersonalSendStateModel.cs`, `src/Backend.Infrastructure/Data/AppDbContext.cs`; migration `AddZaloCampaigns`; test `T/ZaloCampaignSchemaTests.cs`.

**Tạo ra:**

```csharp
public enum ZaloCampaignStatus { Draft=1, Active=2, Paused=3, Done=4, Cancelled=5 }
public enum ZaloCampaignItemStatus { Waiting=1, Sending=2, Sent=3, Failed=4, Unknown=5, Skipped=6, Cancelled=7, Expired=8, Excluded=9 }

public class ZaloCampaignModel {
  Guid Id, SocialChannelId, RequestId; string Name /*200*/; ZaloCampaignStatus Status; string? PauseReason /*40*/; string? PausedByName /*200*/;
  string Template /*text*/; string FallbackName /*100*/; bool HasImage;
  Guid CreatorUserId; string CreatorName; string AccountName;      // chốt lúc tạo, dùng cho {ten_nhan_vien}, {ten_trang}
  Guid SenderUserId; string SenderName;                            // người chịu trách nhiệm hiện tại
  DateTime? StartAt; int FromMinute, ToMinute; DateTime? StopAfter;
  int Version; DateTime CreatedAt, UpdatedAt; DateTime? FinishedAt; }

public class ZaloCampaignItemModel {
  Guid Id, CampaignId, SocialChannelId, PageConversationId; bool IsGroup; int Position; string? Name /*300*/;
  ZaloCampaignItemStatus Status; string? Reason /*40*/; Guid? AttemptId; bool EverUnknown, ResentManually, Gone;
  DateTime? FirstUnreceivedAt, SentAt; }

public class ZaloCampaignImageModel { Guid CampaignId /*khoá chính*/; string Extension; int Width, Height, Size; byte[] EncryptedContent; }

// ZaloPersonalSendAttemptModel thêm:
Guid? CampaignItemId;   // cả lượt chiến dịch lẫn lượt "Gửi lại" bằng tay của mục đó
bool IsCampaign;        // chỉ lượt do chiến dịch giao
// ZaloPersonalSendStateModel thêm:
int CampaignClaimedToday; DateTime? CampaignNotBefore;
```

- Chỉ mục: duy nhất `(CreatorUserId, RequestId)`; `(SocialChannelId, Status)` ở chiến dịch và ở mục; duy nhất `(CampaignId, PageConversationId)`; lượt gửi có chỉ mục `CampaignItemId` lọc `IS NOT NULL`.
- Mục và ảnh: khoá ngoại tới chiến dịch, xoá theo. `PageConversationId`, `CampaignItemId`, `AttemptId` **không** có khoá ngoại: xoá hội thoại hay dữ liệu kênh không được bị chặn.
- Cột mới có mặc định `false`/`0`, nên dữ liệu gửi tay cũ giữ nghĩa.

- [ ] **Viết test:** `OneItemPerConversation` (thêm hai mục cùng hội thoại → `DbUpdateException`), `DeletingACampaignRemovesItemsAndImage`, `ExistingAttemptsAreNotCampaign` (lượt tạo bằng `SendRig.SendAsync` có `IsCampaign == false`, `CampaignItemId == null`).
- [ ] **Viết thực thể, cấu hình EF**, tạo migration bằng `dotnet ef migrations add AddZaloCampaigns` với đúng project/startup như các migration trước; xem lại file sinh ra chỉ có ba bảng, bốn cột và chỉ mục ở trên.
- [ ] Build, commit `feat(zalo): bảng chiến dịch`.

### Việc 3: Hàng gửi và sổ gửi biết lượt chiến dịch

**File:** sửa `INF/EfZaloPersonalSendStore.cs`, `INF/EfZaloPersonalSendStore.Device.cs`, `INF/ZaloPersonalSendGate.cs`, `INF/ZaloPersonalSendLedger.cs`, `src/Backend.Infrastructure/Modules/PageMessage/ZaloOa/Infrastructure/ZaloOaConversationReplyState.cs`, phần nhận tin `PageMessageIngestor` (chỗ gọi `ApplyAsync` rồi `RematchAsync` cho tin cá nhân), `APP/ZaloPersonalSendContracts.cs`; test `T/ZaloCampaignAttemptTests.cs`, thêm vào `T/SendRig.cs`.

**Dùng:** cột của Việc 2.

**Tạo ra:**

```csharp
// ZaloPersonalSendReasons
public const string RutLai = "rut-lai";            // lượt chiến dịch chưa máy nào nhận, rút lại; mục về hàng chờ
public const string KhongLienHe = "khong-lien-he";
// ZaloPersonalSendGate
public static Task<int> WithdrawCampaignAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct);  // Waiting && IsCampaign → NotSent/RutLai/đóng
// ZaloPersonalSendLedger
internal Task<bool> IsCampaignEchoAsync(Guid conversationId, string externalMessageId, string? text, string? attachmentsJson, DateTime sentAt, CancellationToken ct);
// ZaloOaConversationReplyState
public static Task TouchAsync(AppDbContext db, Guid conversationId, string text, DateTime sentAt, DateTime now, CancellationToken ct);
// EfZaloPersonalSendStore
private Task<ZaloPersonalSendAttemptModel> InsertAsync(Target target, Guid requestId, string text, string kind, Guid staffId,
    string staffName, Guid? retryOf, Guid? fromPersonId, CancellationToken ct, Guid? campaignItemId = null, bool isCampaign = false);
// SendRig
Task<ZaloPersonalSendAttemptModel> CampaignAttemptAsync(Guid conversationId, string text, bool image = false, Guid? itemId = null); // chèn thẳng một lượt chờ IsCampaign
```

Quyết định:

- **Tin tay đi trước.** `InsertAsync` với `isCampaign == false` gọi `WithdrawCampaignAsync` trước khi thêm lượt. Trong `ModeAsync` số đang chờ không tính lượt chiến dịch. Các chỗ kiểm "hội thoại đang có lượt mở" của `CreateAsync`, `CreateForPersonAsync` và gửi ảnh bỏ qua lượt `IsCampaign && Waiting`; lượt chiến dịch đã nhận hoặc "Chưa rõ" vẫn chặn như tin thường.
- **"Gửi lại"** (`ResendAsync`): lượt mới mang `CampaignItemId` của lượt cũ, `IsCampaign = false`; nếu mục còn thì đặt `item.AttemptId = lượt mới` trong cùng giao dịch.
- **Đếm lúc nhận.** Một hàm `CountClaim(state, now, isCampaign)`: đổi ngày thì đặt **cả hai** số về 0 rồi mới cộng.
- **Không gán người, không "Đã trả lời".** Trong sổ, lượt `IsCampaign` bỏ `AssignIfFreeAsync`, và dùng `TouchAsync` thay `ApplyAsync`; áp ở cả `AttachAsync` và `ConfirmAsync`. `TouchAsync` = `ApplyAsync` trừ `InboxStatus`, `LastReadAtUtc`, `UnreadCount`; hai hàm dùng chung phần còn lại, không chép.
- **Khớp lại.** Ứng viên của `RematchAsync` thêm: `IsCampaign && NotSent && ClaimedAt != null` (cả ảnh). Ảnh "Chưa rõ" vẫn chỉ khớp sau khi nhân viên xác nhận, như hiện nay. Thứ tự khớp: lượt tay trước, rồi lượt chiến dịch "Chưa rõ" và đã xác nhận, lượt chiến dịch `NotSent` sau cùng; trong mỗi nhóm theo `ClaimedAt`. Tin gõ tay giữ nguyên điều kiện.
- **Lượt tay giữ chỗ bản tin.** Trong `RematchAsync`, bản tin là của lượt tay khi hội thoại có lượt gửi tay từ CRM đã được máy nhận, chưa có mã tin, đang `Claimed`, "Chưa rõ" (**cả ảnh chưa xác nhận**) hoặc đã xác nhận, mà khớp giờ và chữ (hay ảnh cùng chữ kèm). Lượt tay `NotSent` không giữ chỗ. **Lượt tay chỉ có chữ không giữ chỗ và không khớp theo nội dung với bản tin có ảnh khi một lượt ảnh chiến dịch của hội thoại khớp bản tin đó** (đã được máy nhận, chưa có mã tin, cùng khoảng giờ, cùng chữ kèm, trạng thái nào cũng tính, kể cả ảnh "Chưa rõ" chưa xác nhận); không có lượt ảnh chiến dịch như vậy thì gửi tay khớp y như hiện nay. **Lượt chiến dịch chỉ có chữ không bao giờ khớp theo nội dung với bản tin có ảnh**, ở cả `RematchAsync` lẫn `IsCampaignEchoAsync` (chung một hàm so nội dung). Lượt chiến dịch, dù trạng thái nào, không được lấy bản tin đang bị giữ chỗ **theo nội dung**; bản tin để chưa gắn tới khi lượt tay có mã hoặc được xác nhận. Khớp theo đúng mã tin thì không bị ảnh hưởng. **Lượt đổi thì khớp lại ngay**, một quy tắc cho mọi loại lượt: ở cuối `ApplyAsync`, trạng thái hoặc mã tin của lượt vừa đổi (tay hay chiến dịch, chữ hay ảnh, từ bất kỳ trạng thái nào) thì gọi `RematchAsync` trong cùng giao dịch; thay nhánh `freed` bằng điều kiện rộng hơn này. Lượt rời `Claimed` vẫn đi qua `LeftClaimedAsync` như cũ, không gọi hai lần. Bằng chứng khớp theo nội dung thì không gọi lại, vì đang ở trong chính `RematchAsync`.
- **Bản tin thấy lại tới trước.** `IsCampaignEchoAsync` đúng khi hội thoại có lượt `IsCampaign` mà: cùng `ZaloMessageId`; hoặc `ClaimedAt != null`, `ZaloMessageId == null`, còn nội dung, giờ tin trong cùng khoảng như `RematchAsync`, và cùng loại: lượt chữ với bản tin không có ảnh và cùng chữ, lượt ảnh với bản tin có ảnh và cùng chữ kèm. Khoảng giờ và so chữ/ảnh tách thành hàm dùng chung với `RematchAsync`. Thứ tự quyết định: (1) lượt nào trong hội thoại đã giữ đúng mã tin này thì theo lượt đó, chiến dịch → đúng, gửi tay → sai; (2) không ai giữ mã thì có lượt chiến dịch khớp theo nội dung → đúng, **kể cả khi một lượt tay cũng khớp**: lúc này chưa biết tin của ai nên chỉ `TouchAsync`; khi sổ xác định được là của lượt tay (có mã, khớp lại, hoặc "Khách đã nhận") thì `AttachAsync`/`ConfirmAsync` của lượt tay mới đặt "Đã trả lời", xoá chưa đọc và gán người, như hiện nay; (3) còn lại → sai. Đường nhận tin: đúng thì `TouchAsync`, sai thì `ApplyAsync` như cũ. Tin gửi thẳng từ điện thoại trùng chữ trong cùng khoảng giờ là sai số thiết kế §9 đã chấp nhận.

- [ ] **Viết test:**

| Test | Khẳng định |
|---|---|
| `ManualSendWithdrawsTheWaitingCampaignAttempt` (cùng và khác hội thoại; chữ, ảnh, gửi cho bạn bè) | tin tay tạo được, lượt chiến dịch `NotSent/rut-lai`, máy nhận tin tay trước (C9) |
| `ClaimedCampaignAttemptBlocksOnlyItsConversation` | cùng hội thoại: `dang-co-tin`; khác hội thoại: tạo được |
| `WaitingCampaignAttemptIsNotCountedAgainstManualQuota` | `DailyLimit=1`, có 1 lượt chiến dịch chờ → vẫn tạo được tin tay |
| `ManualFirstClaimOfTheDayResetsCampaignCount` | hôm qua 7; sau lượt tay đầu hôm nay `CampaignClaimedToday == 0`, `ClaimedToday == 1` |
| `CampaignNeverAssignsOrMarksReplied` — {chữ, ảnh} × {kết quả trước, bản tin trước, kết quả mất rồi "Khách đã nhận"} | hội thoại `New`, chưa ai phụ trách, 2 chưa đọc, `LastReadAtUtc` không đổi; đoạn xem trước và giờ tin cuối đã đổi; đúng 1 dòng tin (C18) |
| `OwnPhoneMessageStillMarksReplied` | tin tự gửi khác chữ, hoặc ngoài khoảng giờ → `Replied`, chưa đọc 0 |
| `ManualSendOfTheSameTextStillMarksReplied` | lượt chiến dịch `NotSent`, nhân viên gửi tay đúng chữ đó từ CRM trong 60 giây; {bản tin trước, kết quả trước, kết quả mất} → `Replied`, được gán người, dòng tin thuộc lượt tay |
| `ClosedManualAttemptDoesNotClaimTheCampaignEcho` | nhân viên gửi tay "Cảm ơn", máy báo chưa gọi (`NotSent`); trong 60 giây chiến dịch gửi cùng chữ vào hội thoại đó; {bản tin trước, kết quả trước} → số chưa đọc, trạng thái giữ nguyên, dòng tin thuộc lượt chiến dịch (C18) |
| `ManualResendOwnsItsEcho` | lượt chiến dịch A "Chưa rõ", bấm "Gửi lại" trong 60 giây thành lượt tay B; bản tin về khi B còn `Claimed`, báo cáo của B mất, B hết hạn → dòng tin thuộc B, mục `Sent` với `ResentManually`, A không giữ dòng nào, hội thoại gửi tiếp được |
| `UnconfirmedManualPhotoIsNotCampaignProof` — bản tin tới {khi lượt tay `Claimed`, sau khi thành "Chưa rõ"} | lượt ảnh chiến dịch A `NotSent`; ngay sau đó gửi tay ảnh khác cùng không chữ kèm, mất báo cáo → A vẫn `NotSent`, mục vẫn gửi lại được, bản tin chưa gắn; bấm "Khách đã nhận" ở lượt tay → bản tin thuộc lượt tay |
| `AmbiguousEchoWaitsForTheLedger` | ảnh chiến dịch A tới khách nhưng máy báo `NotSent`; máy đang giữ ảnh tay B cùng chữ kèm thì bản tin của A về → còn 2 chưa đọc; rồi {B báo `NotSent` → vẫn 2 chưa đọc, trạng thái giữ nguyên, bản tin thuộc A; B hết hạn thành "Chưa rõ" (A còn `NotSent`) rồi báo cáo muộn `NotSent` → A thành `Sent` ngay, không cần thêm bản tin nào; B báo gửi được kèm mã của bản tin → `Replied`, 0 chưa đọc, thuộc B} (C14, C18) |
| `ExactIdWinsOverSameContent` | ảnh chiến dịch đã báo mã X (chưa có dòng tin), nhân viên gửi tay cùng ảnh cùng chữ, rồi bản tin X tới → số chưa đọc và trạng thái giữ nguyên, X thuộc lượt chiến dịch |
| `ClaimedNotSentCampaignIsMatchedByContent` (chữ, ảnh) và `ManualNotSentIsNotMatched` | lượt chiến dịch → `Sent`; lượt tay giữ `NotSent` |
| `ManualTextNeverTakesACampaignPhoto` | ảnh chiến dịch A kèm chữ "Cảm ơn" bị báo `NotSent`; máy nhận lượt tay B chỉ có chữ "Cảm ơn"; bản tin ảnh của A về, rồi B hết hạn → A `Sent` giữ bản tin ảnh, B "Chưa rõ", 2 chưa đọc còn nguyên, trạng thái hội thoại không đổi (C14, C18); không có lượt chiến dịch nào thì kết quả khớp của B như trước khi có chức năng này |
| `CampaignTextNeverTakesAManualPhoto` | lượt chiến dịch A chỉ có chữ "Cảm ơn" báo `NotSent`; ảnh gửi tay B kèm "Cảm ơn" cũng báo `NotSent`; bản tin ảnh của B về → A vẫn `NotSent`, mục không thành `Sent`; bản tin đi qua `ApplyAsync` như trước khi có chức năng này: 0 chưa đọc (C14, C18) |
| `LateNotSentReportMatchesAStoredPhoto` | một lượt ảnh chiến dịch hết hạn thành "Chưa rõ" → bản tin ảnh thật về → báo cáo muộn "chưa gọi": ngay sau báo cáo lượt là `Sent`, giữ bản tin đó, 2 chưa đọc còn nguyên (C14, C18) |
| `ResendOfACampaignAttemptIsManual` | lượt mới `IsCampaign == false`, `CampaignItemId` giữ nguyên, được gán người và "Đã trả lời" |

- [ ] **Viết code**, build, commit `feat(zalo): lượt gửi của chiến dịch trong hàng gửi`.

### Việc 4: Kết quả lượt thành trạng thái mục

**File:** tạo `INF/ZaloCampaignLedger.cs`, `INF/ZaloCampaignGate.cs` (`LockItemsAsync`); sửa `INF/EfZaloPersonalSendStore.cs` (`InChannelAsync`, `ListDueChannelsAsync`), `INF/EfZaloPersonalStore.cs` (`ReplaceChatsAsync`); test `T/ZaloCampaignLedgerTests.cs`, tạo `T/CampaignRig.cs`.

**Tạo ra:**

```csharp
internal sealed class ZaloCampaignLedger(AppDbContext db, TimeProvider clock)
{ internal Task<bool> SyncAsync(Guid channelId, CancellationToken ct);      // true: có thay đổi
  internal Task AdvanceAsync(Guid channelId, CancellationToken ct);
  internal IQueryable<Guid> DueChannels(DateTime now);
  internal static Task WithdrawAsync(AppDbContext db, Guid campaignId, CancellationToken ct);
  internal static Task PauseAsync(AppDbContext db, ZaloCampaignModel campaign, string reason, string? byName, DateTime now, CancellationToken ct); }
public static class ZaloCampaignPause { NguoiDung="nguoi-dung", DungAnToan="dung-an-toan", NgatKetNoi="ngat-ket-noi", NguoiGui="nguoi-gui", ChoXacNhan="cho-xac-nhan" }
// CampaignRig (bọc SendRig): GroupAsync(n), DirectAsync(n), CampaignAsync(conversations, template?, image?, startAt?, stopAfter?, status=Active),
//   TickAsync() (SettleAsync của kênh), ItemsAsync(campaignId), CampaignAsync(id)
```

`InChannelAsync`: khoá kênh → `beforeSync` nếu có (chỉ Việc 6 dùng) → **khoá mục của kênh** → chốt hạn → `SyncAsync` + `AdvanceAsync` → `ChangeTracker.Clear` → việc của người gọi → `SyncAsync` + `AdvanceAsync` → bỏ ảnh → commit. Kênh không có chiến dịch thì **phần đồng bộ chiến dịch** (`SyncAsync` + `AdvanceAsync`) thoát ngay sau một truy vấn; khung khoá vẫn gọi việc của người gọi đúng một lần, kể cả khi đó là việc tạo chiến dịch đầu tiên. `SyncAsync` trả thay đổi thì tính vào `changed`.

**Khoá mục của kênh**: `ZaloCampaignGate.LockItemsAsync(db, channelIds, ct)` (lớp tạo ở việc này, Việc 8 thêm hàm) = `pg_advisory_xact_lock(hashtextextended(channelId::text, 731250))` cho từng kênh, xếp theo `Id`. Một khoá thay cho thứ tự khoá giữa từng dòng mục: **mọi** đường ghi `ZaloCampaignItems` lấy nó trước lần ghi mục đầu tiên. Thứ tự chung của mọi đường: kênh → khách → khoá mục → hội thoại, lượt, mục; đường nào không cần khoá ở giữa thì bỏ qua, không đường nào lấy ngược.

**`SyncAsync`** — với mỗi mục: chỉ dòng đầu của bảng xét **mọi** lượt có `CampaignItemId == item.Id`. Các dòng còn lại chỉ xét đúng lượt mà `item.AttemptId` đang trỏ tới; kết quả `NotSent`, `Unknown` của lượt cũ không bao giờ đổi mục:

| Điều kiện, xét từ trên xuống | Mục |
|---|---|
| có bất kỳ lượt `Sent` | `Sent` từ **mọi** trạng thái; nhiều lượt cùng `Sent` thì chọn theo thứ tự cố định: lượt gửi lại bằng tay mới nhất, rồi lượt `AttemptId` đang trỏ tới, rồi lượt nhận sớm nhất; `AttemptId` = chính lượt đó, để sau này sổ thu lại bằng chứng thì còn nhận ra; `SentAt` = giờ nhận lượt đó; `ResentManually` = lượt đó không phải `IsCampaign`. Lượt chiến dịch **khác** của mục còn chờ máy thì xoá trong cùng giao dịch |
| mục `Sending` mà lượt không còn | `Failed` / `khong-con-chat` |
| lượt `Unknown`, mục `Sending` hoặc `Sent` | `Unknown`, `EverUnknown = true` |
| lượt `NotSent`, đã nhận (`ClaimedAt != null`) hoặc là lượt gửi lại bằng tay; mục `Sending`, `Unknown`, `Sent` | `Failed`, lý do của lượt |
| lượt `NotSent`, chưa nhận, `IsCampaign`, mục `Sending`: `da-huy` → `Skipped`; `khong-lien-he` → `Skipped`; `chua-goi` → `Failed`; mục `Gone` → `Failed`/`khong-con-chat` | |
| như trên, lý do còn lại | `Waiting`, `AttemptId = null`, **xoá lượt đó** (riêng `khong-gui-duoc` thì giữ lượt, vì `PickAsync` cần mốc của nó để chờ 10 phút); lý do `khong-may-nhan` hoặc `qua-lau` thì `CampaignNotBefore = now + 60 giây` |
| lượt còn chờ hoặc đã nhận | giữ nguyên: lượt chiến dịch thì mục là `Sending`; lượt "Gửi lại" bằng tay thì mục vẫn `Unknown` tới khi lượt đó có kết quả, và không giữ chiến dịch lại |

Mục đã được bấm gửi lại hàng loạt có `AttemptId = null` nên không bị lượt cũ kéo về "Không gửi được", nhưng bằng chứng "đã gửi" của lượt cũ vẫn có tác dụng.

**Rút lượt** (`WithdrawAsync`): chỉ mục đang `Sending` mà lượt `AttemptId` của nó là `IsCampaign` và `Status == Waiting`: xoá lượt đó, mục → `Waiting` (mục `Gone` → thẳng `Failed/khong-con-chat`), `AttemptId = null`, ngay trong giao dịch đang chạy (không đợi `SyncAsync`). Lượt đã nhận, lượt đã đóng (ví dụ `da-huy`) và mục đã có kết quả để nguyên.

**Tạm dừng** (`PauseAsync`): **mọi** chỗ chuyển sang `Paused`, với bất kỳ lý do nào (nhân viên, dừng an toàn, mất quyền, ngắt kết nối, sửa), đều qua hàm này: đặt trạng thái, lý do, tăng `Version`, rồi `WithdrawAsync`. Hai luật cho chiến dịch **đã** `Paused`: (a) lý do mới là `cho-xac-nhan` (sửa) thì **luôn** thay lý do cũ; (b) lý do khác thì không làm gì, không tăng, nên không bao giờ ghi đè `cho-xac-nhan`. Đường sửa: `UpdateAsync` tăng `Version`, `PauseAsync(cho-xac-nhan)` không tăng thêm. Test `EditingAPausedCampaignNeedsConfirmation`: dừng tay → sửa mẫu → `/resume` với phiên bản mới → `can-xac-nhan`, máy hỏi nhận không có tin; dừng an toàn xảy ra sau khi sửa vẫn giữ `cho-xac-nhan`; phiên bản chỉ tăng một. Nhờ vậy sau "Tiếp tục" luôn là lượt mới mang tên người vừa bấm.

**`AdvanceAsync`**, theo thứ tự:
0. Mục `Gone` đang `Waiting`, ở chiến dịch **bất kỳ trạng thái nào**, → `Failed/khong-con-chat`. Một quy tắc cho mọi đường đưa mục về `Waiting` (rút lượt, xếp lại sau `da-huy`, "Tiếp tục"), nên bước 4 không bị mục đã xoá giữ lại. 
   **Đồng hồ mất đồng bộ** nằm trọn ở bước này, là chỗ duy nhất đặt mốc và cho hết hạn, xét mục `Waiting` của chiến dịch `Active` đã tới `StartAt`: chat đang được nhận (`ZaloPersonalSendGate.ReceivedChats`) → `FirstUnreceivedAt = null`; không được nhận mà mốc trống → `now`; không được nhận và mốc đã quá 24 giờ → `Failed/khong-gui-duoc`, **trừ khi** `StopAfter` đã qua và không muộn hơn `FirstUnreceivedAt + 24 giờ`: khi đó để nguyên cho bước 2 chuyển `Expired` (hạn nào tới trước thì theo hạn đó, dù máy chủ tắt qua cả hai). Ghi theo tập, chỉ ghi dòng đổi giá trị. Chạy mỗi nhịp của kênh có chiến dịch `Active`, kể cả khi không máy nào mở, công tắc tắt, ngoài giờ hay hết hạn mức. `EfZaloPersonalStore.ReplaceChatsAsync` cũng xoá mốc cho các chat **vừa thêm lại**, trong cùng giao dịch, sau `LockItemsAsync` (đường này đã giữ khoá kênh), để không lỡ đợt nhận lại nằm giữa hai nhịp. Chat được nhận lại sau mốc 24 giờ nhưng trước khi có nhịp nào xét thì mục **gửi tiếp**: thiết kế ghi "quá 24 giờ vẫn vậy thì không gửi được", mà lúc xét chat đã được nhận.
1. Kênh có `PauseReason`: chiến dịch `Active` có `StartAt <= now` → `Paused/dung-an-toan`. Đây là chỗ duy nhất làm việc này; `ResumeAsync` cũng đi qua khung chung nên Admin mở lại sớm tới đâu thì chiến dịch vẫn đã dừng.
2. `StopAfter <= now` (`Active` hoặc `Paused`, trừ `cho-xac-nhan`): rút lượt đang chờ của chiến dịch, mục `Waiting` → `Expired`.
3. Chiến dịch `Cancelled`: mục `Waiting` → `Cancelled`, xoá ảnh.
4. `Active` hoặc `Paused` (**cả** `cho-xac-nhan`, để mục hỏng sau khi sửa không kẹt lại) không còn mục `Waiting`/`Sending` → `Done`, `FinishedAt = now`.
5. `Done` quá 24 giờ → xoá ảnh (giữ `HasImage`). `Draft` có `UpdatedAt` quá 24 giờ → xoá cả chiến dịch.

`DueChannels` = kênh có chiến dịch `Active`; hoặc mục `Sending`; hoặc mục chưa `Sent` có lượt `Sent`; hoặc mục `Sent` có lượt gửi lại bằng tay `Sent` mà lượt mới nhất trong số đó khác `AttemptId` (lượt thắng theo bảng trên đã đổi); hoặc mục `Sent` mà lượt `AttemptId` không còn `Sent`, dù mục còn lượt `Sent` khác hay không (tìm từ phía lượt `Unknown` có `CampaignItemId`; đồng bộ xong thì mục trỏ sang lượt `Sent` còn lại hoặc rời `Sent`, nên không bị chọn lại mãi); hoặc việc của bước 2, 3, 5 đang chờ; hoặc chiến dịch `Paused` không còn mục `Waiting`/`Sending` (bước 4, ví dụ sau khi xoá khách cuối). `ListDueChannelsAsync` gộp thêm các kênh này.

- [ ] **Viết test:** một `[Theory]` phủ từng dòng của bảng `SyncAsync`; và

| Test | Khẳng định |
|---|---|
| `LateProofAfterRetryPreventsASecondSend` | mục `Failed` được đưa về `Waiting`, bằng chứng của lượt cũ tới → `Sent`, tick tiếp không giao (C14) |
| `LateProofWhileTheRetryIsWaitingForADevice` | lượt A hôm qua `NotSent`, gửi lại tạo lượt B đang chờ, bằng chứng của A tới → máy hỏi nhận thì không có việc, B bị xoá, mục `Sent` (C14) |
| `OldFailureDoesNotTouchTheRetry` | lượt A đã nhận rồi `NotSent`, vẫn còn trong sổ; gửi lại tạo lượt B → tick nhiều lần, mục vẫn `Sending` với B; máy nhận được B và gửi xong → `Sent`, khách nhận đúng 1 tin |
| `EverUnknownSurvivesLaterNotSent` | Chưa rõ → máy báo chưa gửi → `Failed`, `EverUnknown` vẫn đúng |
| `ReleasedProofTurnsTheItemUnknownEvenWhenDone` | chiến dịch `Done`, sổ lấy lại dòng tin cho lượt khác có đúng mã; {`AttemptId` còn nguyên, đã bấm gửi lại nên `AttemptId` trống trước khi bằng chứng tới} → `ListDueChannelsAsync` có kênh này, mục `Unknown`, chiến dịch vẫn `Done` |
| `StaffCancelSkipsTheItem` | huỷ trong hội thoại → `Skipped`, tick tiếp không giao (C29) |
| `FailedManualResendIsFailedNotResent` | "Chưa rõ" → "Gửi lại" → không gửi được → `Failed`, `ResentManually == false` (C30) |
| `ManualResendKeepsTheItemUnknownUntilItSettles` | lượt gửi lại chờ → đã nhận: mục `Unknown`, `Resending`; rồi `Sent` với `ResentManually`, hoặc `Unknown` nếu lại chưa rõ |
| `LosingTheResendEvidenceFallsBackToTheCampaignAttempt` | chiến dịch `Done`, A và B cùng `Sent`, mục trỏ tới B; lượt khác nhận đúng mã bản tin B đang giữ nên B về "Chưa rõ"; chạy `RunOnceAsync` → mục vẫn `Sent`, `AttemptId == A`, `ResentManually` tắt; nhịp sau không còn chọn kênh này |
| `ManualResendWinsWhenBothWereSent` — {bằng chứng A trước, B trước; chiến dịch `Done`, bằng chứng của B vào qua đường nhận tin}, chạy qua `RunOnceAsync` chứ không gọi thẳng `TickAsync` | A "Chưa rõ", gửi lại thành B; cả hai có mã riêng → `AttemptId == B`, `ResentManually`, và giữ nguyên sau thêm một nhịp |
| `ConfirmMakesTheItemSent` | "Khách đã nhận" → `Sent` (C15) |
| `HaltPausesRunningCampaignsAndResumeDoesNotRestart` — {mã lỗi Zalo, ba lần chưa rõ, dừng từ đường gọi khác} | `Paused/dung-an-toan`; Admin `ResumeAsync` rồi tick: vẫn `Paused`, không lượt mới; chiến dịch hẹn ngày mai vẫn `Active` (C16) |
| `DeadlineExpiresWaitingItems`, `DoneIgnoresUnknown`, `ImageIsDeletedADayAfterDone`, `UnusedDraftIsDeletedAfterADay` | như tên |

- [ ] **Viết code**, build, commit `feat(zalo): trạng thái mục chiến dịch theo kết quả gửi`.

### Việc 5: Giao từng tin

**File:** tạo `INF/EfZaloPersonalSendStore.Campaign.cs`; sửa `INF/EfZaloPersonalSendStore.cs` (tham số dựng, `SettleAsync`), `INF/EfZaloPersonalSendStore.Device.cs` (`ClaimAsync`), `src/Backend.Api/Program.cs` (`Configure<ZaloCampaignOptions>(GetSection("ZaloCampaign"))` cạnh hai dòng cấu hình Zalo), `T/SendRig.cs`; test `T/ZaloCampaignDispatchTests.cs`.

**Tạo ra:**

```csharp
// tham số dựng thêm hai tham số bắt buộc: IPanelUserReader users, IOptions<ZaloCampaignOptions> campaignOptions
internal sealed record CampaignPick(ZaloCampaignItemModel? Item, string? Text, IReadOnlyList<Guid> Gone, IReadOnlyList<Guid> NoContact,
    bool OnlyUnreceivedLeft, bool OnlyTomorrowLeft);
internal Task<CampaignPick> PickAsync(ZaloCampaignModel campaign, DateTime now, CancellationToken ct);   // chỉ đọc
private Task<bool> DispatchAsync(Guid channelId, CancellationToken ct);   // true: có lượt mới hoặc có mục, chiến dịch đổi trạng thái
private Task<bool> PauseUnauthorizedAsync(Guid channelId, DateTime now, CancellationToken ct);   // true: có chiến dịch vừa bị dừng
private Task<string?> CampaignRefusalAsync(ZaloPersonalSendAttemptModel attempt, ZaloPersonalSendStateModel state, DateTime now, CancellationToken ct);
internal static readonly string[] CampaignRoles = ["Admin", "ContentManager"];
```

`SettleAsync(channelId, ct)` gọi `InChannelAsync(channelId, async () => (true, await DispatchAsync(channelId, ct)), ct)`. Chỉ nhịp nền giao lượt chiến dịch.

**`DispatchAsync`** — việc đầu tiên, trước mọi điều kiện dừng ở dưới (kể cả không có máy, công tắc tắt, đang có lượt chờ): `PauseUnauthorizedAsync`: mọi chiến dịch `Active`, **kể cả đã hẹn mà chưa tới giờ**, mà người chịu trách nhiệm bị khoá hoặc không còn vai trò trong `CampaignRoles` → `Paused/nguoi-gui`, lưu lại; mở khoá người đó về sau không tự chạy tiếp. Sau đó dừng khi: `ZaloCampaign` `Off`; gửi tin `Off`; công tắc tài khoản tắt; đang tạm dừng; kênh không còn hoạt động hoặc đang xoá; kênh có **bất kỳ** lượt `Waiting`/`Claimed`; `CampaignNotBefore > now`; `CampaignClaimedToday >= LimitFor(DailyLimit)` hoặc `ClaimedToday >= DailyLimit` (tính theo ngày hiện tại); không có máy sẵn sàng. Rồi duyệt chiến dịch `Active`, `StartAt <= now`, đang trong giờ, chưa quá hạn, xếp theo `StopAfter` (null cuối), `StartAt`, `CreatedAt`:

- Có ảnh mà không máy nào gửi được ảnh → bỏ qua chiến dịch này.
- `PickAsync` trả mục đầu tiên giao được; ghi `Gone` → `Failed/khong-con-chat` và xoá tên; `NoContact` → `Skipped/khong-lien-he`; mục có chat không được nhận thì chỉ bỏ qua, đồng hồ 24 giờ là việc của `AdvanceAsync`. Test: `EachOutageCountsItsOwnDay` (hai mục A, B; A mất đồng bộ 1 giờ rồi nhận lại, nhịp đó chọn B; quá 24 giờ từ mốc đầu A mất đồng bộ lần nữa → A vẫn chờ, chỉ `Failed` sau đủ 24 giờ của đợt hai; lặp lại với đợt nhận lại nằm trọn trong lúc công tắc gửi tắt, trong lúc ngoài giờ, và nằm giữa hai lần lưu danh sách chat liên tiếp không có nhịp nào ở giữa); `OutOfSyncExpiresWithoutAnyDevice` (không hạn ngừng, A mất đồng bộ, mọi máy tắt, hơn 24 giờ → `RunOnceAsync`: A `Failed/khong-gui-duoc`, chiến dịch `Done`); `TheEarlierDeadlineWins` (máy chủ tắt qua cả hạn ngừng lẫn mốc 24 giờ, một nhịp `RunOnceAsync` khi mở lại: hạn ngừng tới trước → `Expired`; mốc 24 giờ tới trước → `Failed/khong-gui-duoc`).
- Có mục: `InsertAsync(… requestId: Guid.NewGuid()` cho **mỗi** lượt (không dùng mã của mục: lượt cũ còn giữ lại để đối chiếu)`, staffId: SenderUserId, staffName: SenderName, campaignItemId, isCampaign: true)`, chép ảnh bằng một câu `INSERT … SELECT` vào `ZaloPersonalSendImages`, mục → `Sending` với `AttemptId`. Trả `true`. Mỗi lần nhiều nhất một lượt.

**`PickAsync`** đọc theo lô, số truy vấn không phụ thuộc số mục. Bỏ qua tạm thời mục: từng người khi mức là `Groups`; `ZaloPersonalSend` không `Allows`; hội thoại có lượt đang mở; hội thoại đã dùng lượt hôm nay (`UsedTodayAsync`, một hàm cho cả `PickAsync` và `CampaignRefusalAsync`): có lượt `IsCampaign` với `ClaimedAt >= DayStartUtc`, **kể cả `NotSent`** vì bằng chứng "đã gửi" có thể về muộn; chỉ bỏ qua lượt `NotSent` của **chính mục này**, để bấm "Gửi lại" trong ngày vẫn chạy; lượt mới nhất là `khong-gui-duoc` trong 10 phút. Thẻ "Không liên hệ Zalo" (`CrmTagSystemKeys.ZaloNoContact`) xét ở `CrmTagLinks` của hội thoại và `CrmCustomerTagLinks` của khách có danh tính `(SocialChannelId, ParticipantExternalId)`. Chữ lấy từ `ZaloCampaignTemplate.Render` với tên đã chốt.

**`ClaimAsync`**: với lượt `IsCampaign`, `CampaignRefusalAsync` kiểm lại trước khi giao. Việc đầu tiên là khoá dòng mục (`SELECT … FROM "ZaloCampaignItems" WHERE "Id" = … FOR UPDATE`) rồi mới đọc `Gone`, và giữ khoá tới lúc commit: xoá khách xong trước thì máy không nhận được, xoá khách tới sau thì chờ. Đường nhận tin đã khoá dòng `SocialChannels` trước khi đối soát, nên bằng chứng không thể chen vào giữa `SyncAsync` và lúc ghi `Claimed`; giữ nguyên khoá đó. "Lúc giao tin" đối với thẻ "Không liên hệ Zalo" là lúc đọc thẻ trong giao dịch này: thẻ lưu xong trước đó thì không gửi, thẻ lưu sau đó coi như gắn sau khi đã giao; không thêm khoá vào đường gắn thẻ. Trả `khong-lien-he` khi có thẻ; `rut-lai` khi mục không còn `Sending` với đúng `AttemptId` này, mục `Gone`, chiến dịch không còn `Active`, ngoài giờ, quá hạn, mức công tắc không cho, `CampaignClaimedToday >= LimitFor(DailyLimit)` (đúng hàm và ngày Việt Nam mà `DispatchAsync` dùng), hoặc `UsedTodayAsync` đúng. Quyền của người chịu trách nhiệm **không** xét ở đây: `ClaimAsync` gọi `PauseUnauthorizedAsync` ngay sau khi xác minh máy còn thuộc kênh, trước nhánh `DaDung` của nonce, trước khi đọc hàng chờ và trước mọi nhánh trả sớm (`qua-som`, máy không gửi được ảnh, từ chối cả kênh). Vì vậy tới vòng duyệt thì lượt của người mất quyền đã được rút; có dừng chiến dịch thì tính vào `changed`. Quyền được xét ở mỗi nhịp và mỗi lần máy hỏi nhận; khoá rồi mở lại giữa hai lần xét thì coi như không có gì xảy ra. Có lý do thì `MarkNotSent` rồi xét lượt sau trong hàng.

- [ ] **Viết test:**

| Test | Khẳng định |
|---|---|
| `NeverMoreThanOneOpenCampaignAttempt` | 10 mục, tick 3 lần giữa mỗi bước, gửi hết: lúc nào cũng ≤ 1 lượt chờ/đã nhận; mỗi hội thoại đúng 1 tin; hai lần nhận cách ≥ 10 giây (C8) |
| `WithdrawnItemIsSentExactlyOnceLater` | sau tin tay, mục được giao lại và gửi đúng 1 lần (C9) |
| `StopsAt150AndManualStillWorks`; `ContinuesNextMorning` | đủ 150: không giao, tin tay tạo và nhận được; 00:30 chưa giao, 08:00 giao (C10) |
| `LoweredLimitWithdrawsAQueuedAttempt` | đã nhận 50 lượt chiến dịch, lượt 51 đang chờ; dựng lại kho với `DailyLimit=100` → máy hỏi: không giao lượt đó, mục về `Waiting`; tin tay vẫn nhận được |
| `OneCampaignMessagePerConversationPerDay` | C11. Ca 1: máy nhận lượt của chiến dịch A rồi báo `NotSent`, máy hỏi nhận cho B, rồi bằng chứng của A mới tới → B không giao tới hôm sau, A thành `Sent` và không gửi lại được, khách nhận đúng 1 tin trong ngày. Ca 2: chưa có bằng chứng nào của A, đã qua khoảng cách giữa hai lần gửi, bấm "Gửi lại" ở A → A giao được ngay trong ngày |
| `RespectsStartHoursAndDeadline`, `RestartAfterDeadlineSendsNothing` | C12 |
| `ClaimedNotSentIsNotDispatchedAgain`, `UnknownIsNotDispatchedAgain` | tick qua 3 ngày, không lượt mới (C13, C15) |
| `NoContactTagAddedLater` — {thẻ khách, thẻ hội thoại, thẻ hội thoại nhóm} × {trước khi giao, khi lượt đang chờ máy} | không tin, `Skipped` (C17) |
| `ResumesAfterZaloWasClosed`, `ResumesAfterRestart` (kho dựng lại từ đầu) | không hội thoại nào có 2 tin (C19, C20) |
| `LockedSenderPausesTheCampaign` (bị khoá; mất vai trò; cả khi lượt đang chờ máy; cả khi không máy nào mở: khoá → tick → mở khoá → nối máy → tick; cả khi máy hỏi trước nhịp nền: khoá → `ClaimAsync` → mở khoá → tick, với {hỏi được ngay, còn phải chờ khoảng cách nên trả `qua-som`, máy 1.17 và lượt ảnh, nonce đã dùng nên trả `DaDung`}; cả khi chiến dịch mới hẹn: khoá → tick trước giờ → mở khoá → tới giờ hẹn) | `Paused/nguoi-gui`, không lượt mới tới khi có người bấm "Tiếp tục" (C22) |
| `ImageCampaignWaitsForANewerExtensionWithoutBlockingOthers` | máy 1.17: chiến dịch chữ tạo sau vẫn chạy; máy 1.18: ảnh đi đúng, ảnh tạm bị xoá khi xong (C24, C31) |
| `ModeOffDispatchesNothing`, `GroupsModeLeavesDirectItemsWaiting` | C26 |
| `UnreceivedChatsWaitAndThenContinue`, `UnreceivedForADayFails` | C28; không chặn chiến dịch sau |
| `EarliestDeadlineGoesFirst`, `BlockedCampaignDoesNotBlockTheNext` | §8 |
| `BacksOffAMinuteWhenNoDeviceClaims` | trong 60 giây không có lượt mới |
| `OpenOrRecentlyRefusedConversationIsSkippedForNow` | mục khác được giao trước; lượt chiến dịch bị từ chối `khong-gui-duoc` lúc máy hỏi, hội thoại nhận lại ngay: 9 phút sau chưa giao, 11 phút sau giao đúng 1 lần |
| `PurgeInProgressDispatchesNothing` | C23, phần giao |

- [ ] **Viết code**, build, commit `feat(zalo): giao từng tin của chiến dịch`.

### Việc 6: Nháp, người nhận, xem trước

**File:** tạo `APP/ZaloCampaignContracts.cs`, `INF/EfZaloCampaignStore.cs`; sửa `INF/ZaloPersonalRegistration.cs`, `INF/EfZaloPersonalSendStore.cs` (mở `InChannelAsync` ở mức `internal`); test `T/ZaloCampaignDraftTests.cs`.

`EfZaloPersonalSendStore` đăng ký bằng chính lớp; `IZaloPersonalSendStore` trỏ về cùng thể hiện trong scope. `EfZaloCampaignStore` nhận lớp này và chạy **mọi** thao tác ghi trong `InChannelAsync`.

**Tạo ra:**

```csharp
public sealed class ZaloCampaignForm {   // class: có nội dung
  Guid RequestId, ChannelId; string Name, Template, FallbackName; Guid[] GroupIds, DirectIds, TagIds;
  DateTime? StartAt; int FromMinute, ToMinute; DateTime? StopAfter; bool KeepImage; int? Version; }
public sealed record ZaloCampaignResult<T>(string? Error, T? Value, IReadOnlyList<string>? Details = null);
public interface IZaloCampaignStore {
  Task<ZaloCampaignSetup> SetupAsync(CancellationToken ct);   // Mode, tài khoản {ChannelId, Name, Enabled}, hạn mức
  Task<IReadOnlyList<ZaloCampaignRecipient>> RecipientsAsync(Guid channelId, bool groups, string? q, CancellationToken ct);  // {ConversationId, Name, AvatarUrl}, tối đa 1000
  Task<IReadOnlyList<ZaloCampaignTag>> TagsAsync(Guid channelId, CancellationToken ct);  // {Id, Name, Count hội thoại 1-1}
  Task<ZaloCampaignResult<Guid>> CreateAsync(ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId, CancellationToken ct);
  Task<ZaloCampaignResult<Guid>> UpdateAsync(Guid id, ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId, CancellationToken ct);
  /* Việc 7 thêm phần còn lại */ }
```

Mã từ chối: `chien-dich-tat`, `chi-nhom`, `tai-khoan-khong-dung-duoc`, `thieu-ten`, `sai-bien` (`Details` = các chữ sai), `sai-noi-dung`, `sai-anh`, `sai-gio`, `sai-han-ngung`, `khong-co-nguoi-nhan`, `qua-dai`, `qua-nhieu-nguoi`, `sai-nguoi-nhan`, `da-doi`, `khong-sua-duoc`.

- `CreateAsync`: cùng `(userId, RequestId)` → trả mã cũ, không tạo thêm. Hai yêu cầu song song khác kênh không chung khoá: vi phạm đúng chỉ mục duy nhất `(CreatorUserId, RequestId)` thì huỷ giao dịch, đọc lại và trả mã đã có (test `SameRequestOnTwoChannelsReturnsOneDraft`); lỗi khác vẫn ném. Kênh phải là Zalo cá nhân, đang hoạt động, không có việc xoá đang chạy.
- Người chọn đích danh (`GroupIds`, `DirectIds`) sai kênh, sai loại, không được nhận, hoặc `ZaloPersonalSend` không `Allows` → `sai-nguoi-nhan`, không tạo gì. Mức `Groups` mà có `DirectIds` hoặc `TagIds` → `chi-nhom`.
- Người theo thẻ mà không gửi được → dòng `Excluded/khong-gui-duoc`; mang thẻ "Không liên hệ Zalo" (chọn bằng cách nào cũng vậy) → `Excluded/khong-lien-he`; chữ ghép xong không gửi được → `Excluded/qua-dai`. Hàm kiểm chữ dùng chung nhận thêm "có ảnh hay không": không ảnh thì theo `Clean` (1–2.000), có ảnh thì theo `CleanCaption` (0–2.000, được để trống). Mẫu trống mà không có ảnh → `sai-noi-dung`, không tạo gì.
- Một hội thoại một mục. Thứ tự: nhóm, từng người, rồi theo thẻ xếp theo tên. Quá 1.000 mục kể cả dòng bị bỏ → `qua-nhieu-nguoi`.
- Tên chốt: nhóm lấy tên nhóm; 1-1 lấy `CrmCustomers.DisplayName` rồi `ParticipantName`; mỗi bước qua `RealName`. Thiếu thì lưu `null`.
- **Chốt người nhận và xoá khách không chen nhau** (tạo, và sửa người nhận của `Draft`): tìm người nhận → khoá các khách liên quan `SELECT "Id" FROM "CrmCustomers" WHERE "Id" = ANY(…) AND NOT "IsDeleted" ORDER BY "Id" FOR KEY SHARE` (cách của `EfFriendInviteStore.cs:159`; xoá mềm và xoá hẳn đều giữ `FOR UPDATE` trên dòng này) → **tìm lại** người nhận và tên → ghi mục. So ánh xạ hội thoại → khách của hai lần tìm: khách mất, đổi hay mới xuất hiện (kể cả với hội thoại chọn đích danh hoặc theo thẻ hội thoại) đều trả `da-doi`, không lưu gì. Lần tìm đầu và câu khoá khách chạy **trước** `SyncAsync`/`AdvanceAsync` đầu tiên, qua tham số tuỳ chọn `beforeSync` của `InChannelAsync` (gọi ngay sau khi khoá kênh, trước mọi câu ghi mục); lần tìm lại nằm trong việc của người gọi. Thứ tự khoá: kênh → khách → mục, giống việc xoá dữ liệu kênh.
- `UpdateAsync` đòi đúng `Version` (`da-doi` nếu lệch) rồi tăng `Version`. `Draft`: thay được cả người nhận. `Active` chưa tới `StartAt`, `Paused`, hoặc `Done` còn mục gửi lại được (chỉ có mục `Excluded/qua-dai` thì không đủ): chỉ đổi mẫu, chữ thay tên, ảnh, giờ, hạn; người nhận gửi lên bị bỏ qua; trạng thái → `Paused/cho-xac-nhan`. Còn lại → `khong-sua-duoc`. Sửa một chiến dịch `Done` thì trong cùng giao dịch đưa luôn các mục gửi lại được về `Waiting` bằng hàm `RequeueFailedAsync` (khớp lại một lần, `SyncAsync`, rồi mới lấy mục; Việc 7 dùng lại). Mục được đưa về `Waiting` thì `AttemptId = null` và `FirstUnreceivedAt = null`, để có đủ 24 giờ chờ mới. Hàm này nhận mẫu, chữ thay tên và có ảnh hay không làm tham số: khi sửa thì lấy **toàn bộ** mục gửi lại được, kể cả `Failed/qua-dai`, và xét độ dài bằng **mẫu trong yêu cầu sửa**; chỉ nút "Gửi lại" mới xét bằng mẫu đang lưu. Vì vậy tập người sẽ nhận **luôn** là các mục `Waiting`, cho xem trước, bỏ chọn, xét độ dài lẫn lúc bắt đầu. Sau khi sửa, mục `Waiting` và `Excluded/qua-dai` được xét lại độ dài. Sửa (không phải `Draft`) mà có mục để xét nhưng **tất cả** đều quá dài → từ chối `qua-dai`, không lưu gì, để chiến dịch không kết thúc mà hết đường sửa. Không có mục nào để xét (máy đang giữ mục cuối) thì vẫn sửa được.
- `KeepImage` giữ ảnh cũ; ảnh cũ đã bị xoá thì `sai-anh`. Ảnh mã hoá bằng `IZaloPersonalSendProtector`.

- [ ] **Viết test:** `CreatesOneItemPerConversation` (3 nhóm, 2 khách theo thẻ, một khách chọn hai cách → 5 mục, C1); `RejectsForeignUnreceivedOrTooMany` (3 trường hợp, bảng chiến dịch rỗng, C2); `SameRequestCreatesOneCampaign` (cả khi hai yêu cầu song song, C3); `UnknownVariableIsNamed` (`Details == ["{ten_khachh}"]`, C4); `MissingOrNumericNamesUseTheFallback` (C5); `NamesAreFrozenAtPreview` (đổi tên khách rồi gửi: chữ gửi bằng chữ đã xem, C7); `ConversationTagOrCustomerTagMatches`; `NoContactGroupIsExcluded`; `OnlyTheOverlongRecipientIsExcluded`; `StaleVersionIsRefused`; `ModeOffAndGroupsRefuse` (C26); `TestModeOffersOnlyTestConversations`; `DeletionRacingADraftLeavesNoName` ({tạo, sửa người nhận} × {xoá xong trước, tạo xong trước}, điểm chờ giữa lúc đọc người nhận và ghi mục: không mục `Waiting` nào mang tên khách đã xoá; đặt ở `ZaloCampaignCleanupTests` của Việc 8); `ThousandRecipientsUseAFixedNumberOfQueries` (đếm lệnh bằng `DbCommandInterceptor`: 10 và 1.000 người cùng số câu `SELECT`).
- [ ] **Viết code**, build, commit `feat(zalo): soạn và xem trước chiến dịch`.

### Việc 7: Hành động, danh sách, chi tiết

**File:** tạo `INF/EfZaloCampaignStore.Actions.cs`, `INF/EfZaloCampaignStore.Read.cs`; sửa `APP/ZaloCampaignContracts.cs`, `CORE/ZaloPersonalAuditEntryModel.cs`, `INF/EfZaloPersonalSendStore.Campaign.cs` (`SituationAsync`); test `T/ZaloCampaignActionTests.cs`, `T/ZaloCampaignReadTests.cs`.

**Tạo ra** (thêm vào `IZaloCampaignStore`):

```csharp
Task<ZaloCampaignResult<Guid>?> StartAsync(Guid id, int version, IReadOnlyCollection<Guid> skipItemIds, Guid userId, CancellationToken ct);
Task<ZaloCampaignResult<Guid>?> PauseAsync(Guid id, Guid userId, CancellationToken ct);
Task<ZaloCampaignResult<Guid>?> ResumeAsync(Guid id, int version, Guid userId, CancellationToken ct);   // version lấy nguyên từ yêu cầu, không đọc bản hiện tại thay vào
Task<ZaloCampaignResult<Guid>?> CancelAsync(Guid id, Guid userId, CancellationToken ct);
Task<ZaloCampaignResult<Guid>?> SkipItemAsync(Guid id, Guid itemId, Guid userId, CancellationToken ct);
Task<ZaloCampaignResult<Guid>?> RetryFailedAsync(Guid id, int version, Guid userId, CancellationToken ct);
Task<IReadOnlyList<ZaloCampaignListRow>> ListAsync(CancellationToken ct);     // mới nhất trước, 200 dòng
Task<ZaloCampaignDetail?> GetAsync(Guid id, CancellationToken ct);
Task<ZaloCampaignItems?> ItemsAsync(Guid id, string? filter, string? q, int page, CancellationToken ct);   // 50 dòng mỗi trang
Task<ZaloCampaignPicture?> ImageAsync(Guid id, CancellationToken ct);         // {byte[] Content, string ContentType}
// null = không có chiến dịch này
public sealed record ZaloCampaignSituation(string Code, DateTime? At, string? Name);
// ZaloCampaignDetail: Id, Name, ChannelId, AccountName, Status, PauseReason, PausedByName, Template, FallbackName, HasImage, ImageKept,
//   StartAt, FromMinute, ToMinute, StopAfter, Version, CreatorName, SenderName, SignsWithCreator, Counts (theo trạng thái), Retryable,
//   UsedToday, DayLimit, Situation, Estimate
// dòng mục: Id, ConversationId, Name, IsGroup, Status, Reason, SentAt, ResentManually, Resending, Text
//   Resending: mục Unknown mà lượt AttemptId là lượt gửi lại bằng tay còn chờ hoặc đã nhận
```

Thêm mã: `can-xem-lai`, `can-xac-nhan`, `dung-an-toan`, `da-xu-ly`, `het-han`, `mat-anh`, `khong-co-muc`.

- **Gửi lại được** (`Retryable`), một biểu thức dùng chung: `Failed && !EverUnknown && !Gone`.
- **Trạng thái nguồn**, xét dưới khoá kênh, trước mọi điều kiện khác (gọi thẳng API cũng không vượt được):

| Hành động | Làm khi | Thành công, không đổi gì | Còn lại |
|---|---|---|---|
| Bắt đầu | `Draft`, `Paused/cho-xac-nhan` | `Active` cùng `version` | `Done` → `khong-co-nguoi-nhan`; khác → `khong-sua-duoc` |
| Tạm dừng | `Active` | `Paused` | `khong-sua-duoc` |
| Tiếp tục | `Paused` trừ `cho-xac-nhan` | `Active` cùng `version` | `Paused/cho-xac-nhan` → `can-xac-nhan`; khác (kể cả `Draft`) → `khong-sua-duoc` |
| Huỷ | `Draft`, `Active`, `Paused` | `Cancelled` | `khong-sua-duoc` |
| Bỏ một người | `Active`, `Paused` | — | `da-xu-ly` |
| Gửi lại | `Active`, `Paused` trừ `cho-xac-nhan`, `Done` | — | `khong-sua-duoc` |

- `StartAsync`: `version` lệch → `can-xem-lai`. Kiểm lại công tắc, mức `Groups`, giờ, hạn ngừng còn ở tương lai, ảnh còn. `skipItemIds` → `Excluded/bo-chon`. Không còn mục `Waiting` nào sau khi bỏ chọn → `khong-co-nguoi-nhan`, không lưu gì; không bao giờ tự lấy thêm mục khác. `StartAt` trống hoặc đã qua → `now`. Người bấm thành `Sender*`; `CreatorName` không đổi.
- `PauseAsync`: gọi `ZaloCampaignLedger.PauseAsync(nguoi-dung)`.
- `ResumeAsync`: `version` lệch → `da-doi`, không làm gì: yêu cầu cũ bị phát lại sau một lần dừng mới không mở lại chiến dịch (test `ReplayedResumeDoesNotUndoALaterPause`: tiếp tục → người khác dừng → phát lại đúng yêu cầu cũ → vẫn `Paused`, máy hỏi nhận không có tin). Tài khoản còn tạm dừng gửi → `dung-an-toan`; kênh không hoạt động → `tai-khoan-khong-dung-duoc`; công tắc `Off` → `chien-dich-tat`. Người bấm thành `Sender*`; `FirstUnreceivedAt` của mọi mục chờ về `null`.
- `CancelAsync`: `Draft` → xoá hẳn; khác → `Cancelled`, rút lượt đang chờ; được cả khi công tắc `Off`.
- `SkipItemAsync`: `Waiting` → `Skipped`; `Sending` mà lượt còn chờ → `MarkNotSent(da-huy)`; khác → `da-xu-ly`.
- `RetryFailedAsync`: `version` lệch → `da-doi`, không làm gì; làm được thì tăng `Version`. Nhờ vậy một lần bấm bị phát lại, kể cả sau lần bấm của người khác, không tạo thêm lượt. Quá hạn → `het-han`; có ảnh mà ảnh đã xoá → `mat-anh`. Gọi `RequeueFailedAsync`: `ZaloPersonalSendLedger.RematchAsync` cho hội thoại của các mục có lượt còn nội dung, rồi `SyncAsync`, rồi mới lấy mục; mục → `Waiting`, `AttemptId = null`; Mục mà chữ ghép theo mẫu **hiện tại** quá dài thì không lấy: vẫn `Failed`, lý do `qua-dai`, nên vẫn sửa mẫu rồi gửi lại được. Không lấy được mục nào mà có mục quá dài → trả `qua-dai`, không lưu gì. Xét độ dài là hàm dùng chung ở Việc 6 (biết có ảnh hay không). `Done` → `Active`, xoá `FinishedAt`, người bấm thành `Sender*`.
- `SituationAsync` dùng chính `PickAsync`, để dòng trạng thái không nói khác việc giao. Xét lần lượt: `nhap`, `tam-dung`, `xong`, `da-huy`, `da-hen` (At), `chien-dich-tat`, `chua-bat`, `ngoai-gio` (At), `het-luot`, `cho-may`, `ban-cu-anh`, `cho-chien-dich` (Name: chiến dịch xếp trước đang có mục giao được hoặc đang gửi), `cho-dong-bo`, `mai-gui-tiep`, `dang-gui`.
- `Text` của một mục chỉ có khi mục sẽ nhận tin với mẫu hiện tại (`Waiting`). `q` so tên không phân biệt hoa thường.
- Nhật ký: `TaoChienDich`, `SuaChienDich`, `BatDauChienDich`, `TamDungChienDich`, `TiepTucChienDich`, `GuiLaiChienDich`, `HuyChienDich`; chỉ người, giờ, kênh.

- [ ] **Viết test:**

| Test | Khẳng định |
|---|---|
| `EditedDraftCannotBeStartedFromAnOldWindow` | `can-xem-lai`, không lượt nào (C27) |
| `ConcurrentStartsDispatchOnce` | 2 `StartAsync` cùng `version` + 2 tick song song → cả hai thành công, 1 lượt, 1 dòng nhật ký |
| `ActionsRespectTheSourceState` (`[Theory]`, mỗi hành động × mỗi trạng thái) | đúng bảng trên; riêng `ResumeAsync` trên `Draft` đã tới giờ rồi tick: vẫn `Draft`, không lượt nào |
| `PauseWithdrawsWaitingButLetsClaimedFinish` | §4 |
| `PauseAndResumeKeepsASkippedItemSkipped` | A bị huỷ trong hội thoại, còn B: tạm dừng → tiếp tục → A vẫn `Skipped`, chỉ B nhận tin (C29) |
| `EditedTemplateReachesOnlyTheRemaining`, `EditWhileClaimedNeverResends` | C25 |
| `RetryTakesEachFailedItemOnce` | bấm hai lần cùng `version` → mỗi mục 1 lượt mới, lần hai `da-doi`; bấm A, thất bại, bấm B, thất bại, phát lại A → không lượt mới; không lấy `EverUnknown`, `Gone`, `Unknown`, `Sent` (C14, C15, C30) |
| `RetryStartsANewUnreceivedDay` — {bấm gửi lại, sửa rồi bắt đầu} | mục hỏng vì chat mất đồng bộ quá 24 giờ, gửi lại khi chat chưa nhận lại → tick: vẫn `Waiting`; chat đồng bộ xong → gửi 1 lần |
| `RetryRematchesFirst` | bản tin đã lưu chứng minh đã gửi → mục `Sent`, không giao lại (C14) |
| `RetryNeedsAFreshDeadlineAndImage`, `EditedDoneCampaignResendsOnlyFailedOnes` | §4 |
| `DeselectingEveryoneNeverPullsInOthers` | tạm dừng, A `Failed`, B `Waiting`; sửa, bỏ chọn B, bắt đầu → `khong-co-nguoi-nhan`, A vẫn `Failed`, không lượt nào |
| `LastItemFailingAfterAnEditCanStillBeRetried` | máy đang giữ mục cuối, tạm dừng, sửa giờ, máy báo chưa gửi → chiến dịch `Done`, sửa tiếp được, xem trước có đúng mục đó, bắt đầu thì gửi |
| `RetryAfterAnEditChecksTheLength` | tạm dừng, A `Failed`, sửa mẫu làm riêng A quá 2.000, B gửi xong, bấm gửi lại → trả `qua-dai`, A vẫn `Failed`, không lượt nào; thêm C `Failed` vừa độ dài → chỉ C được gửi, A `Failed/qua-dai`, chiến dịch xong; sửa mẫu ngắn lại → A có trong xem trước, bắt đầu thì A nhận đúng 1 tin, C không nhận thêm |
| `ImageOnlyCampaignIsSentWithoutText` — {tạo, sửa giờ, gửi lại} | ảnh, mẫu trống: người nhận là `Waiting`, máy nhận ảnh với chữ rỗng |
| `ExcludedAloneDoesNotReopenADoneCampaign` | A `Sent`, B `Excluded/qua-dai`, `Done` → sửa bị `khong-sua-duoc` |
| `EditMakingEveryoneOverlongIsRefused` — {đã hẹn, tạm dừng, `Done` còn `Failed`} | `qua-dai`; mẫu, trạng thái và mọi mục như trước |
| `EditedDoneCampaignExcludesTheNowOverlongOne` | hai mục `Failed`, mẫu mới làm A quá 2.000 → xem trước: A `Excluded/qua-dai`, B có chữ; chỉ B nhận |
| `ResumeBeforeSyncDoesNotFailItems` | tạm dừng 3 ngày, danh sách chat rỗng → không mục nào `Failed`; đồng bộ xong thì gửi (C28) |
| `ResumerBecomesTheSenderButTheSignatureStays` (cả khi A có lượt đang chờ máy lúc bị khoá, rồi B bấm "Tiếp tục" trước khi máy hỏi) | lượt mang tên người mới, không còn lượt nào mang tên A; chữ vẫn tên người tạo |
| `ResumeIsRefusedWhileTheAccountIsHalted` | C16 |
| `CancelWorksWhenModeIsOff`, `SkippedItemIsNotSent` | §5, §4 |
| `EverySituationHasItsCode` (`[Theory]`, mỗi mã một dòng) | §4 |
| `AuditHasNoContent` | mục nhật ký không chứa chữ mẫu, tên khách |

- [ ] **Viết code**, build, commit `feat(zalo): điều khiển và theo dõi chiến dịch`.

### Việc 8: Ngắt kết nối và xoá dữ liệu

**File:** sửa `INF/ZaloCampaignGate.cs`, `INF/EfZaloPersonalStore.cs` (`DisconnectLockedAsync`), `INF/ZaloPersonalPurgeWorker.cs` (`DeleteConversationChildrenAsync`, khối kết thúc), `src/Backend.Infrastructure/Modules/Crm/Customers/Infrastructure/EfCrmCustomerDeleteStore.cs`; test `T/ZaloCampaignCleanupTests.cs`.

**Tạo ra:**

```csharp
internal static class ZaloCampaignGate
{ public static Task PauseAllAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct);         // Active → Paused/ngat-ket-noi, kể cả đã hẹn
  public static Task ForgetConversationsAsync(AppDbContext db, Guid[] conversationIds, CancellationToken ct);
  public static Task ForgetCustomerAsync(AppDbContext db, Guid customerId, CancellationToken ct);
  public static Task<int> DeleteAllAsync(AppDbContext db, Guid channelId, CancellationToken ct); }
```

- `Forget…` ghi thẳng: `Name = null`, `Gone = true`; `Waiting` và `Excluded` → `Failed/khong-con-chat`. Mục `Sending` để `SyncAsync` chốt: lượt đang chờ bị `CampaignRefusalAsync` từ chối vì `Gone`.
- `ForgetCustomerAsync` tìm hội thoại 1-1 qua `CrmCustomerIdentities (SocialChannelId, ExternalId)` và phải chạy **trước** khi danh tính bị xoá, ở cả xoá mềm và xoá hẳn. Không khoá kênh: đường xoá khách khoá khách trước, thêm khoá kênh sẽ ngược thứ tự. Thứ tự khoá: đường gửi kênh → khoá mục; đường xoá khách → khoá mục của mọi kênh có danh tính của khách (`LockItemsAsync`, xếp theo `Id`), lấy **ngay sau** khi khoá khách và trước mọi lần ghi khác của việc xoá; `ForgetConversationsAsync`, `PauseAllAsync`, `DeleteAllAsync` cũng lấy khoá mục trước khi ghi. Đường gửi không khoá khách; đường tạo nháp khoá kênh → khách → mục; đường xoá khách không bao giờ khoá kênh, nên không đường nào chờ vòng nhau. `ForgetCustomerAsync` chạy sau khi đã giữ `FOR UPDATE` trên dòng khách.
- `DeleteAllAsync` chạy trong khối kết thúc xoá dữ liệu, cùng giao dịch với việc xoá lượt gửi; dòng `ZaloPersonalSendStates` giữ nguyên.

- [ ] **Viết test:** `DisconnectPausesUnfinishedCampaigns`; `PurgeRemovesCampaignsAndKeepsTodayCount` (xoá lịch sử và xoá toàn bộ: không lượt mới từ lúc yêu cầu, ba bảng rỗng, `CampaignClaimedToday` còn nguyên sau khi ghép lại, C23); `DeletingACustomerForgetsTheName` (xoá mềm, xoá hẳn; mục chờ → `Failed`; mục đã gửi giữ `Sent`, tên trống); `DeletionWhileWaitingForADeviceStopsTheSend`; `DeletionRacingAClaimIsSerialized` (giữ giao dịch xoá khách chưa commit rồi cho máy nhận: máy phải chờ và không nhận được chữ); `DeletingTheLastCustomerFinishesAPausedCampaign` (chiến dịch ảnh `Paused`, không hạn, một mục chờ; xoá khách → `RunOnceAsync`: `Done`; thêm 24 giờ → `RunOnceAsync`: ảnh đã xoá); `DeletionThenPauseStillFinishes` (chiến dịch ảnh không hạn, mục cuối `Sending` với lượt còn chờ máy; xoá khách → tạm dừng ngay → mục `Failed/khong-con-chat`, chiến dịch `Done`; thêm 24 giờ → `RunOnceAsync`: ảnh đã xoá); `DeletionRacingADraftLeavesNoName` (mô tả ở Việc 6; gồm ca xoá khách commit **sau** lần tìm đầu, **trước** lúc khoá khách, với người chọn đích danh → `da-doi`, không lưu gì); `DeletionAndDraftDoNotDeadlock` (kênh có mục cũ của khách đang `Sending` với lượt vừa hết hạn; xoá khách và tạo nháp cho chính khách đó chạy song song: cả hai kết thúc, không lỗi `40P01`); `DeletionAndAdvanceDoNotDeadlock` (khách có mục chờ A, B ở hai chiến dịch cùng hết hạn của một kênh, `Id` của A nhỏ hơn B nhưng chiến dịch của B được xử lý trước; xoá khách và một nhịp chạy song song, lặp 20 lần, cả hai thứ tự: đều kết thúc, không lỗi `40P01`, không mục nào còn tên); `OtherAccountsAreUntouched`.
- [ ] **Viết code**, build, commit `feat(zalo): dọn chiến dịch khi ngắt hoặc xoá`.

### Việc 9: Đường API

**File:** tạo `API/ZaloCampaignController.cs`; test `T/ZaloCampaignApiTests.cs` (dùng `SendApp`).

`[Route("api/zalo-personal/campaigns")]`: nằm dưới tiền tố đã được chặn khi `ZaloPersonal:Enabled=false` và đã được bỏ khỏi nhật ký API.

| Đường | Vai trò |
|---|---|
| `GET setup`, `GET ""`, `GET {id}`, `POST {id}/items/search {filter,q,page}`, `GET {id}/image` | xem |
| `POST recipients/search {channelId,groups,q}`, `GET recipients/tags?channelId=` | sửa |
| `POST ""`, `PUT {id}`: multipart, trường `data` (JSON của `ZaloCampaignForm`) và `image` tuỳ chọn | sửa |
| `POST {id}/start {version,skipItemIds}`, `/pause`, `/resume {version}`, `/cancel`, `/retry {version}`, `/items/{itemId}/skip` | sửa |

Theo quy ước của `ZaloPersonalSendController`: `ApiResponse`, `UserId()`, giới hạn cỡ yêu cầu như đường gửi ảnh. Từ chối: 409, mã `ZALO_CAMPAIGN_REFUSED`, `Data = { reason, details }`. Không có chiến dịch: 404. Ảnh trả kèm `Cache-Control: no-store` và `X-Content-Type-Options: nosniff`.

- [ ] **Viết test:** `ReviewerCanReadButNotChange` (từng đường sửa → 403, C21; từng đường xem → 200); `OutsiderGetsNothing` (403); `FullRunThroughHttp` (tạo multipart có ảnh → xem mục → bắt đầu → máy nhận → báo đã gửi → chi tiết có 1 đã gửi); `RefusalCarriesReasonAndDetails` (`sai-bien`, `["{ten_khachh}"]`); `DisabledZaloPersonalIs404`; `LogsHaveNoContent` (chữ mẫu và tên khách không có trong nhật ký ứng dụng).
- [ ] **Viết code**, build, commit `feat(zalo): API chiến dịch`.

### Việc 10: Chiến dịch trong hội thoại

**File:** sửa `APP/ZaloPersonalSendContracts.cs` (`ZaloPersonalSendAttemptView` thêm tham số cuối `string? CampaignName = null`), `INF/EfZaloPersonalSendStore.cs` (`ViewAsync`), lớp phản hồi tin của hội thoại (thêm `CampaignName`), `EfPageConversationReadStore.cs`, `CrmApp/src/features/inbox/components/InboxDetail.jsx`, ô soạn Zalo cá nhân và `zaloPersonalSendText.js`; test `T/ZaloCampaignReadTests.cs`, `CrmApp/src/test/zaloPersonalSend.test.jsx`.

- Nhãn chỉ có ở lượt `IsCampaign` mà chiến dịch còn trong CRM. Tin: "Chiến dịch: <tên>" cạnh nhãn người gửi hiện có.
- Ô soạn: lượt chiến dịch **đang chờ máy** không khoá nút Gửi; dòng chữ: "Tin của chiến dịch “<tên>” đang chờ. Tin bạn gửi sẽ đi trước." kèm nút "Huỷ" đã có. Lượt đã nhận hoặc "Chưa rõ" giữ hành vi hiện nay.
- `zaloPersonalSendText.js` thêm chữ cho `rut-lai` ("Đã nhường cho tin của nhân viên") và `khong-lien-he` ("Khách có thẻ Không liên hệ Zalo").

- [ ] **Viết test:** backend `MessageShowsItsCampaign` (có tên; sau "Gửi lại" thì không; chiến dịch bị xoá thì không); frontend: gửi được khi lượt chiến dịch đang chờ; không gửi được khi đã nhận; nhãn hiện đúng.
- [ ] **Viết code**, build cả hai phía, commit `feat(crm): nhãn chiến dịch trong hội thoại`.

### Việc 11: Màn danh sách, tạo, xem trước

**File:** tạo `CrmApp/src/modules/campaigns/CampaignsPage.jsx`, `FE/api/campaignApi.js`, `FE/campaignText.js`, `FE/CampaignsFeature.jsx`, `FE/components/{CampaignList,CampaignForm,RecipientPicker,CampaignPreview}.jsx`, `FE/campaigns.css`; sửa `CrmApp/src/App.jsx`, `CrmApp/src/layouts/CrmLayout.jsx`, `CrmApp/src/features/settings/components/ZaloAuditPanel.jsx` (chữ cho 7 hành động); test `CrmApp/src/test/campaigns.test.jsx`.

**Tạo ra:** `campaignApi` có đúng một hàm cho mỗi đường ở Việc 9; `situationText(detail)`, `itemStatusText(item)`, `refusalText(reason, details)` trong `campaignText.js` là chỗ duy nhất chứa chữ. Lý do lạ hiện "Không làm được, hãy tải lại trang".

- Đường: `/campaigns`, `/campaigns/new`, `/campaigns/:id`, `/campaigns/:id/edit`. Mục "Chiến dịch" ở thanh bên cho ba vai trò xem; Reviewer không thấy nút tạo hay nút điều khiển.
- Chữ trên màn, chữ các dòng trạng thái và lời cảnh báo lấy nguyên văn ở §4 của thiết kế. Thêm: `chien-dich-tat` "Chiến dịch đang tắt trên máy chủ, nhờ Admin bật"; `mai-gui-tiep` "Các chat còn lại đã có lượt chiến dịch hôm nay, mai gửi tiếp"; `cho-xac-nhan` "Đã sửa, cần xem trước và xác nhận lại"; `ngat-ket-noi` "Tài khoản đã ngắt kết nối"; `nguoi-gui` "Người phụ trách chiến dịch không còn quyền gửi".
- Mức `Groups`: hai cách chọn từng người bị khoá, có chữ "Hiện chỉ gửi được cho nhóm chat".
- "Chọn mẫu có sẵn" lấy từ `quickReplyApi.list()`. Ảnh kiểm bằng `readImage` đang có. Giờ nhập và hiện theo giờ Việt Nam bất kể múi giờ máy.
- "Xem trước" gửi `POST` lần đầu, `PUT` kèm `version` từ lần hai; đổi tài khoản thì bỏ nháp cũ và dùng `requestId` mới. Lỗi mạng: giữ nguyên biểu mẫu, bấm lại dùng cùng `requestId`.
- Xem trước: danh sách chia trang từ máy chủ, tìm theo tên, bỏ chọn từng dòng (giữ khi đổi trang hay tìm), phần bị bỏ ra kèm lý do. "Bắt đầu" khoá tới khi tích ô đồng ý và còn ít nhất một người. `can-xem-lai` thì tải lại bản xem trước và bỏ dấu tích.
- Dùng `Button`, `Card`, `Badge`, `ConfirmDialog`, `Avatar`, `SearchableSelect`, `Icon` có sẵn. Màn 360 px không cuộn ngang.

- [ ] **Viết test:** tạo rồi xem trước gửi đúng dữ liệu; `sai-bien` hiện `{ten_khachh}`; "Bắt đầu" khoá khi chưa tích; bỏ chọn ở trang 1, sang trang 2 rồi bắt đầu → `skipItemIds` có dòng đó; `can-xem-lai` bỏ dấu tích; `Groups` khoá chọn từng người; Reviewer không có nút tạo; lỗi mạng rồi bấm lại dùng cùng `requestId`; giờ 08:00 VN gửi lên là `01:00Z`; mỗi mã trạng thái và mã từ chối có chữ riêng.
- [ ] **Viết code**, `npm run lint` và `npx vite build` đạt, commit `feat(crm): tạo và xem trước chiến dịch`.

### Việc 12: Màn chi tiết

**File:** tạo `FE/components/CampaignDetail.jsx`; sửa `FE/CampaignsFeature.jsx`; test `CrmApp/src/test/campaignDetail.test.jsx`.

- Tải lại mỗi 5 giây khi trang đang hiện và chiến dịch chưa xong; phản hồi cũ tới sau không đè phản hồi mới; mất mạng thì giữ số cũ và báo.
- Nút theo trạng thái: "Tạm dừng", "Tiếp tục", "Sửa", "Gửi lại N tin không gửi được", "Huỷ" (hỏi lại bằng `ConfirmDialog`: "Các tin đang chờ sẽ không gửi nữa. Không chạy lại được."), "Bỏ" ở từng dòng đang chờ, "Mở hội thoại" ở mọi dòng còn hội thoại.
- "Tiếp tục" hoặc "Gửi lại" khi `SignsWithCreator` và người bấm khác người tạo: `ConfirmDialog` "Tin vẫn ký tên <tên người tạo>."
- `het-han`, `mat-anh` hoặc `qua-dai` khi gửi lại: mở phần sửa kèm lý do. Dòng "Chưa rõ" có chữ "Mở hội thoại để xác nhận hoặc gửi lại". `Resending` hiện "Đang gửi lại bằng tay"; `ResentManually` hiện "Đã gửi lại bằng tay". Mục không còn tên hiện "Khách đã xoá", hoặc "Chưa có tên" khi hội thoại còn.

- [ ] **Viết test:** đúng nút theo từng trạng thái và vai trò; nút gửi lại kèm `version` đang hiện, gặp `da-doi` thì tải lại chi tiết và không tự bấm lại; `mat-anh` mở phần sửa; hỏi lại khi tên ký khác; bộ lọc gọi máy chủ đúng tham số; phản hồi cũ không đè.
- [ ] **Viết code**, lint, build, commit `feat(crm): theo dõi chiến dịch`.

### Việc 13: Tài liệu, chạy toàn bộ, review

**File:** sửa `extensions/zalo/README.md` (mục gửi tin: chiến dịch dùng chung hàng gửi, hạn 150, các việc phải đo ở §11) và tài liệu cấu hình đang liệt kê `ZaloPersonalSend__Mode` (thêm `ZaloCampaign__Mode`, mặc định `Off`).

- [ ] Viết tài liệu, commit `docs(zalo): công tắc và cách đo chiến dịch`.
- [ ] Chạy một lượt, trên commit cuối, song song phần độc lập: `dotnet test tests/Backend.Tests`; trong `CrmApp`: `npm test`, `npm run lint`, `npx vite build`; `node --test extensions/zalo/test/*.test.mjs` trừ bộ Chromium (tiện ích không đổi; xác nhận bằng `git diff --stat main -- extensions/zalo` chỉ có README).
- [ ] Sửa lỗi trong một đợt, chạy lại.
- [ ] Review độc lập trên commit cuối (người review không phải người viết code), theo §3 của `AGENTS.md`, soi: tiền tố khoá kênh → hội thoại, 7 bất biến, bảng dưới, migration trên dữ liệu có sẵn, quyền, tin gõ tay không đổi.

## Tiêu chí → việc

| C | Việc | C | Việc | C | Việc | C | Việc |
|---|---|---|---|---|---|---|---|
| C1–C5 | 6 (C4, C5 cả 1) | C12 | 4, 5 | C19, C20 | 5 | C27 | 7 |
| C6 | 1 | C13 | 5 | C21 | 9 | C28 | 5, 7 |
| C7 | 6 | C14, C15 | 4, 7 (cả 5) | C22 | 5 | C29 | 4 |
| C8 | 5 | C16 | 4, 7 | C23 | 5, 8 | C30 | 4, 7 |
| C9 | 3, 5 | C17 | 5 | C24, C31 | 5 | | |
| C10, C11 | 5 | C18 | 3 | C25 | 7; C26: 5, 6 | | |

Đo trên Zalo thật (§11) là việc sau khi gộp và cần chủ dự án bật công tắc; kế hoạch này không bật công tắc nào.
