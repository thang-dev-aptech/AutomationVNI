# Gửi tin Zalo cá nhân từ CRM (tiện ích 1.17.0), đợt 1 — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nhân viên gõ và gửi tin chữ cho khách hoặc nhóm Zalo cá nhân ngay trong hộp thư CRM; một máy đang mở Zalo Web của tài khoản đó gửi thay, tối đa một lần cho mỗi lượt.

**Architecture:** CRM giữ sổ lượt gửi riêng trong PostgreSQL, mọi thay đổi nằm trong giao dịch khoá dòng `SocialChannels` (cùng khoá với sổ lời gọi chủ động hiện có). Tiện ích hỏi chờ CRM 25 giây để biết "có việc", rồi xin nhận lượt bằng một lời gọi ngắn có mã dùng một lần, trang Zalo gọi Zalo một lần và báo kết quả. Giao diện dùng API gửi riêng, không đi qua đường gửi tin chung.

**Tech Stack:** .NET 10, EF Core, PostgreSQL, xUnit; React, `@tanstack/react-query`, vitest; Chrome MV3, JavaScript thuần, `node --test`, Chromium.

**Spec:** `docs/superpowers/specs/2026-12-25-zalo-gui-tin-design.md`. Đọc cả hai; §, AC và "ràng buộc" trong kế hoạch này trỏ tới bản thiết kế đó.

## Global Constraints

- Hỏi chờ 25 giây; mọi `fetch` của phần nền có phản hồi trong 30 giây; trong lúc chờ không giữ giao dịch hay kết nối cơ sở dữ liệu.
- Máy sẵn sàng: 40 giây từ lúc lần hỏi gần nhất **bắt đầu**. Nhịp báo sống còn tính trong 2 phút.
- Hai lần nhận của một tài khoản cách nhau ≥ 3 giây; ≤ 200 lượt nhận/ngày theo ngày Việt Nam. Hai số này chỉnh được trong cấu hình.
- Tới lượt 30 giây không ai nhận: mọi lượt chờ của tài khoản "Chưa gửi". Chờ tối đa 2 phút. Đã nhận 45 giây không báo cáo: "Chưa rõ". Hạn gọi Zalo 10 giây tính từ trước lúc xin nhận.
- Việc khác của tiện ích bị trả `qua-som` khi có lượt đã nhận hoặc lần nhận gần nhất chưa đủ 15 giây.
- Chữ: 1–2.000 ký tự (`string.Length`, tức đơn vị UTF-16, giống `length` của JavaScript) sau khi bỏ khoảng trắng hai đầu. Không cắt, không chia.
- Nội dung tạm mã hoá, xoá khi "Đã gửi" có mã tin, còn lại xoá sau 24 giờ. Nhật ký máy chủ không có nội dung tin hay mã Zalo của khách.
- Mỗi tài khoản tối đa một lượt "đã nhận"; mỗi hội thoại tối đa một lượt đang mở. Cả hai được bảo đảm bằng chỉ mục duy nhất, không chỉ bằng code.
- Chat ẩn, chat không còn được nhận và người nhận từ chối (mã đã đo) dùng chung lý do `khong-gui-duoc` và câu "Không gửi được vào chat này".
- Danh sách mã lỗi Zalo "chắc chắn không gửi" và "của riêng người nhận" bắt đầu **rỗng**.
- Công tắc tổng `ZaloPersonalSend:Mode`: `Off` (mặc định, giá trị lạ cũng là `Off`), `TestConversations`, `On`.
- Không thêm kỹ thuật giả nhịp người gõ, xoay tài khoản hay né phát hiện.
- Repo công khai: không đưa tên khách, mã Zalo thật, địa chỉ máy nội bộ vào code, test, tài liệu.
- Zalo OA, Messenger, nhận tin, kết bạn, tin cũ giữ nguyên hành vi, trừ thứ tự ưu tiên ở §5.
- Mỗi commit kết thúc bằng dòng `Co-Authored-By` theo quy ước đang dùng của nhánh. Không push, không gộp khi chưa được đồng ý.

## Review Focus

1. **Chữ có ký tự NUL** (dán từ tệp lạ): PostgreSQL từ chối ký tự này, nên tin đã tới khách có thể không ghi được vào CRM. Mong đợi: bỏ ký tự NUL ngay khi tạo lượt. → Task 2.
2. **Khoá mã hoá mất** (máy chủ khởi động lại, không cấu hình nơi lưu khoá) khi lượt đang chờ: không được gửi chữ rỗng hay làm hỏng hàng chờ. Mong đợi: lượt đó "Chưa gửi", lượt sau vẫn chạy. → Task 2.
3. **Qua nửa đêm giờ Việt Nam** khi đã dùng 200 lượt: 00:00 gửi lại được, và lượt đang chờ từ hôm trước tính vào hôm sau. → Task 2.
4. **Bản tin thấy lại khác xuống dòng hay khoảng trắng hai đầu** (`\r\n` thành `\n`): vẫn phải khớp, nếu không lượt kẹt ở "Chưa rõ" và nhân viên gửi lần hai. → Task 3.
5. **Nhân viên chuyển sang hội thoại khác khi tin đang gửi rồi hỏng**: chữ không được rơi vào ô soạn của khách khác. → Task 9.

---

## Khác với bản thiết kế

Người review kế hoạch cần xác nhận các điểm này.

1. **Không đổi luật trả lời hiện có (§4, "Nhận ra Zalo cá nhân").** Bản thiết kế định bỏ mã `ZaloPersonalReplyInZalo` khi cho gửi, nên phải thêm `isZaloPersonal` trước. Kế hoạch này giữ nguyên mã đó và `/api/PageMessage/{id}/send` vẫn trả `Forbid()`; ô soạn mới dùng API riêng. Mã lý do không mất thì huy hiệu, bộ lọc, bảng khách không đổi (AC42), và mọi đường gửi tự động vẫn bị chặn như cũ (ràng buộc 1).
2. **Chưa làm cách khớp thứ 2 của §7 (`clientId`)**. Cách này chỉ dùng nếu số đo cho thấy mã quay lại. Đợt này tiện ích đếm có quay lại hay không (Task 7); có thì làm thêm sau mục đo 3.
3. **Hạn thực ở trang là 9 giây**, vì `preSendReason` đang trừ 1 giây khỏi `ttlMs`. Chặt hơn 10 giây, không đổi luật chung.
4. **"Khách đã nhận" tạo một dòng tin tạm** (mã `crm-<mã lượt>`). Khi thấy lại tin thật thì bỏ dòng tạm và dùng dòng thật. Hội thoại vẫn chỉ có một dòng (AC23).
5. **Khoá ô soạn 10 phút sau khi bị từ chối bằng lý do chung.** AC15 đòi chat ẩn trông giống hệt chat không còn được nhận. Nếu ô soạn vẫn mở sau khi tiện ích từ chối thì hai trường hợp phân biệt được. Vì vậy `mode` là `khong-gui-duoc` trong 10 phút kể từ khi lượt mới nhất của hội thoại kết thúc với lý do đó; sau đó theo trạng thái thật.

## Đường tự động và AI có thể gửi tin (ràng buộc 1, §14)

| Đường | Chỗ chặn hiện có | Sau bản này |
|---|---|---|
| `POST /api/PageMessage/{id}/send` | `PageMessageController.cs:62` `Forbid()` cho kênh Zalo cá nhân | giữ nguyên |
| `PageMessageService.SendAsync` (qua `MessagingGatewayResolver`) | `PageConversationCommands.cs:35` ném lỗi với mọi kênh Zalo | giữ nguyên |
| Tin hẹn giờ: tạo, sửa, tới giờ chạy | `CrmScheduledMessageService.cs:44`, `:72`, `:129` | giữ nguyên |
| Gửi lại của Zalo OA (`ZaloOaOutboundRecovery`) | chỉ đọc bảng lượt gửi của OA | bảng mới tách riêng |
| AI gợi ý, mẫu trả lời nhanh, bảng bên của tiện ích | chỉ trả chữ hoặc ghi chú, nhãn; không gửi | giữ nguyên |
| Lời mời kết bạn (có câu chào) | đường riêng đã có, nhân viên bấm, hạn mức riêng | giữ nguyên |
| **Đường mới** | — | chỉ `ZaloPersonalSendController` được tạo lượt; Task 5 có test quét mã nguồn |

## File Structure

Viết tắt: `Core/` = `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/`; `App/` = `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application/`; `Infra/` = `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure/`; `Api/` = `src/Backend.Api/Modules/PageMessage/ZaloPersonal/Api/`; `T/` = `tests/Backend.Tests/ZaloPersonal/`; `Ext/` = `extensions/zalo/`.

| File | Trách nhiệm |
|---|---|
| Tạo `Core/ZaloPersonalSendAttemptModel.cs` | lượt gửi, các enum |
| Tạo `Core/ZaloPersonalSendStateModel.cs` | trạng thái gửi theo tài khoản; mã đã từ chối |
| Tạo `App/ZaloPersonalSendOptions.cs` | công tắc tổng, hai hạn mức |
| Tạo `App/ZaloPersonalSendRules.cs` | luật thuần: bảng §7, chuẩn hoá chữ, phân loại mã lỗi, so phiên bản |
| Tạo `App/ZaloPersonalSendContracts.cs` | DTO, mã lý do, `IZaloPersonalSendStore`, `IZaloPersonalSendProtector` |
| Tạo `Infra/ZaloPersonalSendGate.cs` | hàm tĩnh cho code khác dùng: tạm dừng, tắt, huỷ lượt chờ, hỏi "vừa gửi chưa" |
| Tạo `Infra/ZaloPersonalSendLedger.cs` | chốt hạn, chốt kết quả, ghi tin, khớp bản tin |
| Tạo `Infra/EfZaloPersonalSendStore.cs`, `Infra/EfZaloPersonalSendStore.Device.cs` | việc của nhân viên và Admin; việc của máy |
| Tạo `Infra/ZaloPersonalSendSignal.cs`, `Infra/ZaloPersonalSendWorker.cs`, `Infra/ZaloPersonalSendProtector.cs` | đánh thức lần hỏi chờ; chốt hạn mỗi 2 giây; mã hoá |
| Tạo `Api/ZaloPersonalSendController.cs` | API nhân viên, Admin, máy |
| Tạo `Ext/send.js` | vòng hỏi chờ và gửi của phần nền |
| Sửa `Ext/core.js`, `hook.js`, `bridge.js`, `background.js`, `manifest.json`, `popup.html`, `README.md`, `scripts/build-extension.mjs` | |
| Tạo `CrmApp/src/features/inbox/components/ZaloPersonalComposer.jsx`, `useZaloPersonalSend.js`, `zaloPersonalSendText.js` | ô soạn, gọi API, chữ hiện |
| Tạo `CrmApp/src/features/settings/components/ZaloSendSwitch.jsx` | công tắc, số lượt, mở lại |

---

### Task 1: Dữ liệu, cấu hình và luật thuần

**Files:**
- Create: hai file `Core/`, `App/ZaloPersonalSendOptions.cs`, `App/ZaloPersonalSendRules.cs`
- Modify: `Core/ZaloPersonalDeviceModel.cs`, `src/Backend.Infrastructure/Data/AppDbContext.cs` (cạnh dòng 144 và 250), `src/Backend.Api/Program.cs` (cạnh dòng cấu hình `ZaloFriendInvites`)
- Create: migration `AddZaloPersonalSend`
- Test: `T/ZaloPersonalSendRulesTests.cs`

**Interfaces — Produces:**

```csharp
public enum ZaloPersonalSendStatus { Waiting = 0, Claimed = 1, Sent = 2, NotSent = 3, Unknown = 4 }
public enum ZaloPersonalSendResolution { None = 0, ConfirmedByStaff = 1, Resent = 2 }
public enum ZaloPersonalSendMatch { None = 0, ZaloMessageId = 1, Content = 2 }

public sealed class ZaloPersonalSendAttemptModel
{
    public Guid Id; public Guid SocialChannelId; public Guid PageConversationId; public Guid RequestId;
    public string Kind = "text";            // chừa chỗ cho ảnh, tối đa 16
    public string? EncryptedText;           // null = đã xoá
    public Guid StaffUserId; public string StaffName;      // tối đa 300
    public long ClientMessageId;            // mili giây Unix, tăng 1 tới khi không trùng trong kênh
    public ZaloPersonalSendStatus Status; public ZaloPersonalSendResolution Resolution; public ZaloPersonalSendMatch MatchedBy;
    public bool IsOpen;                     // đang chặn hội thoại: chờ máy, đã nhận, hoặc chưa rõ chưa gỡ
    public string? Reason; public int? ErrorCode;          // Reason tối đa 40
    public Guid? Nonce; public Guid? DeviceId; public DateTime CreatedAt; public DateTime? ClaimedAt; public DateTime? SettledAt;
    public string? ZaloMessageId; public Guid? MessageId;  // dòng PageMessages của lượt
    public Guid? ResolvedByUserId; public string? ResolvedByName; public Guid? RetryOfAttemptId;
}
public sealed class ZaloPersonalSendStateModel      // khoá chính SocialChannelId, không có nội dung
{
    public Guid SocialChannelId; public bool Enabled; public string? PauseReason; public DateTime? PausedAt;
    public DateOnly? Day; public int ClaimedToday; public DateTime? LastClaimAt; public int UnknownStreak;
    public Guid? TurnAttemptId; public int TurnIdleMs; public DateTime? TurnCheckedAt;
}
public sealed class ZaloPersonalSendRefusedNonceModel { public Guid SocialChannelId; public Guid Nonce; public DateTime CreatedAt; }
// ZaloPersonalDeviceModel thêm: string? ExtensionVersion (20), DateTime? SendPollStartedAt, bool SendPollBusy

public sealed class ZaloPersonalSendOptions   // cấu hình "ZaloPersonalSend"
{ string Mode; Guid[] TestConversationIds; int DailyLimit = 200; int MinGapMs = 3000; string EffectiveMode; bool Allows(Guid conversationId); }

public enum ZaloPersonalSendEvidence { ZaloMessage, NotCalled, Unclear }
public sealed record ZaloPersonalSendVerdict(ZaloPersonalSendStatus Status, bool Changed, bool AttachMessage, bool Audit);
public static class ZaloPersonalSendRules
{
    public static ZaloPersonalSendVerdict Decide(ZaloPersonalSendStatus status, ZaloPersonalSendResolution resolution, bool wasClaimed, ZaloPersonalSendEvidence evidence);
    public static string? Clean(string? text);              // bỏ NUL, bỏ khoảng trắng hai đầu; null khi rỗng hoặc > 2000
    public static bool SameText(string? a, string? b);      // \r\n và \r thành \n, bỏ khoảng trắng hai đầu, Unicode dạng C
    public static readonly IReadOnlySet<int> NotSentCodes, RecipientOnlyCodes;   // rỗng
    public static bool IsCurrentVersion(string? version);   // >= 1.17.0; null hay sai dạng là false
    public static DateOnly VietnamDay(DateTime utc);        // dùng lại cách tính ở EfZaloPersonalStore.ActiveCalls.cs:91
}
```

Chỉ mục của bảng `ZaloPersonalSendAttempts`: duy nhất `(SocialChannelId, RequestId)`; duy nhất `(SocialChannelId, Nonce)` khi có `Nonce`; duy nhất `(SocialChannelId, ClientMessageId)`; duy nhất `(SocialChannelId)` với `"Status" = 1`; duy nhất `(PageConversationId)` với `"IsOpen"`; duy nhất `(MessageId)` khi có; thường `(SocialChannelId, Status, CreatedAt)`. Khoá ngoại: kênh `Cascade`, hội thoại `Restrict` (để không việc dọn nào xoá mất lượt trong im lặng). Không có khoá ngoại tới `PageMessages` và máy, vì hai bảng đó bị xoá theo lô.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Theory] // §7, AC31: mỗi dòng là một ô của bảng. Cột: trạng thái, cách gỡ, từng nhận, bằng chứng → trạng thái, đổi, gắn tin, nhật ký
[InlineData(Claimed, None, true, ZaloMessage, Sent, true, true, false)]
[InlineData(Claimed, None, true, NotCalled, NotSent, true, false, false)]
[InlineData(Claimed, None, true, Unclear, Unknown, true, false, false)]
[InlineData(Unknown, None, true, ZaloMessage, Sent, true, true, false)]
[InlineData(Unknown, None, true, NotCalled, NotSent, true, false, false)]
[InlineData(Unknown, None, true, Unclear, Unknown, false, false, false)]
[InlineData(NotSent, None, true, ZaloMessage, Sent, true, true, false)]
[InlineData(NotSent, None, true, NotCalled, NotSent, false, false, false)]
[InlineData(NotSent, None, true, Unclear, NotSent, false, false, false)]
[InlineData(NotSent, None, false, ZaloMessage, NotSent, false, false, false)]
[InlineData(Sent, ConfirmedByStaff, true, ZaloMessage, Sent, false, true, false)]
[InlineData(Sent, ConfirmedByStaff, true, NotCalled, Sent, false, false, true)]
[InlineData(Sent, ConfirmedByStaff, true, Unclear, Sent, false, false, false)]
[InlineData(Unknown, Resent, true, ZaloMessage, Sent, true, true, false)]
[InlineData(Unknown, Resent, true, NotCalled, Unknown, false, false, false)]
[InlineData(Sent, None, true, NotCalled, Sent, false, false, false)]
[InlineData(Sent, None, true, ZaloMessage, Sent, false, false, false)]
[InlineData(Sent, None, true, Unclear, Sent, false, false, false)]
[InlineData(Unknown, Resent, true, Unclear, Unknown, false, false, false)]
[InlineData(Sent, Resent, true, ZaloMessage, Sent, false, false, false)]
[InlineData(Sent, Resent, true, NotCalled, Sent, false, false, false)]
[InlineData(Sent, Resent, true, Unclear, Sent, false, false, false)]
public void DecideFollowsTheTable(...) => Assert.Equal(new ZaloPersonalSendVerdict(expected, changed, attach, audit), Decide(status, resolution, claimed, evidence));

[Fact] public void CleanKeepsTwoThousandAndRefusesMore()
{
    Assert.Equal(2000, Clean(" " + new string('ệ', 2000) + "\n")!.Length);
    Assert.Null(Clean(new string('a', 2001))); Assert.Null(Clean(" \n ")); Assert.Null(Clean(null));
    Assert.Equal("a\nb😀", Clean("a\0\nb😀"));
}
[Fact] public void SameTextIgnoresLineEndingsAndOuterSpaceOnly()
{ Assert.True(SameText("a\r\nb ", "a\nb")); Assert.False(SameText("a  b", "a b")); Assert.False(SameText("", "")); }
[Theory] // AC35
[InlineData(null, false, false)] [InlineData("la", false, false)] [InlineData("TestConversations", true, false)] [InlineData("On", true, true)]
public void ModeDecidesWhichConversationsMaySend(string? mode, bool listed, bool other) { /* Allows(id trong danh sách) == listed; Allows(id khác) == other */ }
[Theory] [InlineData(null, false)] [InlineData("1.16.0", false)] [InlineData("1.17.0", true)] [InlineData("1.100.0", true)] [InlineData("x", false)]
public void VersionIsCurrent(string? version, bool expected) => Assert.Equal(expected, IsCurrentVersion(version));
[Fact] public void MeasuredCodeListsStartEmpty() { Assert.Empty(NotSentCodes); Assert.Empty(RecipientOnlyCodes); }
```

- [ ] **Step 2: Chạy, phải hỏng vì chưa có kiểu**

Run: `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter "FullyQualifiedName~ZaloPersonalSendRulesTests"`
Expected: lỗi biên dịch, thiếu `ZaloPersonalSendRules`.

- [ ] **Step 3: Viết model, options, luật; cấu hình bảng; đăng ký `Configure<ZaloPersonalSendOptions>(GetSection("ZaloPersonalSend"))`.** `DailyLimit` hoặc `MinGapMs` ≤ 0 thì dùng số mặc định.

- [ ] **Step 4: Tạo migration**

Run: `dotnet ef migrations add AddZaloPersonalSend -p src/Backend.Infrastructure -s src/Backend.Api`
Expected: migration chỉ thêm ba bảng và ba cột của `ZaloPersonalDevices`; không sửa bảng khác.

- [ ] **Step 5: Chạy lại test ở Step 2.** Expected: PASS.

- [ ] **Step 6: Commit** `feat(zalo): thêm sổ lượt gửi tin và luật trạng thái`

---

### Task 2: Tạo, huỷ, nhận và hết hạn lượt gửi

**Files:**
- Create: `App/ZaloPersonalSendContracts.cs`, `Infra/ZaloPersonalSendGate.cs`, `Infra/ZaloPersonalSendLedger.cs`, `Infra/EfZaloPersonalSendStore.cs`, `Infra/EfZaloPersonalSendStore.Device.cs`, `Infra/ZaloPersonalSendSignal.cs`, `Infra/ZaloPersonalSendProtector.cs`
- Modify: `Infra/EfZaloPersonalStore.cs:423` (tách điều kiện "chat đang được nhận" thành hàm dùng chung `ZaloPersonalSendGate.IsReceivedAsync`)
- Test: `T/SendRig.cs`, `T/ZaloPersonalSendQueueTests.cs`

**Interfaces — Consumes:** Task 1. **Produces:**

```csharp
public static class ZaloPersonalSendReasons
{ KhongCoMay="khong-co-may"; BanCu="ban-cu"; ChuaSanSang="chua-san-sang"; ChuaBat="chua-bat"; HetHanMuc="het-han-muc"; TamDung="tam-dung";
  KhongGuiDuoc="khong-gui-duoc"; DangCoTin="dang-co-tin"; SaiNoiDung="sai-noi-dung"; DaXuLy="da-xu-ly"; DaHuy="da-huy"; KhongMayNhan="khong-may-nhan";
  QuaLau="qua-lau"; ChuaGoi="chua-goi"; DaTat="da-tat"; KhongRo="khong-ro"; KhongCoViec="khong-co-viec"; QuaSom="qua-som"; DaDung="da-dung"; }

public sealed record ZaloPersonalSendAttemptView(Guid Id, string Status, string? Reason, string? Text, string StaffName, DateTime CreatedAt, bool CanCancel, bool CanResolve);
// Status: cho-may | da-nhan | da-gui | chua-gui | chua-ro
public sealed record ZaloPersonalSendView(string Mode, string AccountName, string? PauseReason, ZaloPersonalSendAttemptView? Attempt);
// Mode: san-sang | khong-co-may | ban-cu | chua-san-sang | chua-bat | het-han-muc | tam-dung | khong-gui-duoc
public sealed record ZaloPersonalSendReply(string? Error, ZaloPersonalSendView? View);   // Error null = nhận
public sealed record ZaloPersonalSendClaim(Guid AttemptId, string ThreadId, bool IsGroup, string Text, string ClientId, int TtlMs);
public sealed record ZaloPersonalSendClaimReply(ZaloPersonalSendClaim? Claim, string? Reason = null, int? RetryAfterMs = null);
public sealed record ZaloPersonalSendPoll(Guid ChannelId, bool Enabled);

public interface IZaloPersonalSendProtector { string Protect(string text); string? Unprotect(string? value); } // null khi không giải mã được
public interface IZaloPersonalSendStore
{
    Task<ZaloPersonalSendView?> GetViewAsync(Guid conversationId, CancellationToken ct);          // null: không có hội thoại Zalo cá nhân này
    Task<ZaloPersonalSendReply?> CreateAsync(Guid conversationId, Guid requestId, string? text, Guid staffId, CancellationToken ct);
    Task<ZaloPersonalSendReply?> CancelAsync(Guid attemptId, Guid staffId, CancellationToken ct);
    Task<ZaloPersonalSendPoll?> BeginPollAsync(Guid deviceId, bool busy, CancellationToken ct);   // null: máy đã thu hồi
    Task<TimeSpan?> GetWorkDelayAsync(Guid channelId, CancellationToken ct);                      // null: không có việc; 0: nhận được ngay
    Task<ZaloPersonalSendClaimReply?> ClaimAsync(Guid deviceId, Guid nonce, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListDueChannelsAsync(CancellationToken ct);
    Task SettleAsync(Guid channelId, CancellationToken ct);
}
public sealed class ZaloPersonalSendSignal  // singleton, chỉ trong bộ nhớ
{ long Version(Guid channelId); void Raise(Guid channelId); Task WaitAsync(Guid channelId, long since, TimeSpan max, CancellationToken ct); }
internal static class ZaloPersonalSendGate
{ Task<bool> IsReceivedAsync(AppDbContext db, Guid channelId, bool isGroup, string threadId, CancellationToken ct);
  Task CancelWaitingAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct); }
```

`EfZaloPersonalSendStore(AppDbContext db, TimeProvider clock, IOptions<ZaloPersonalSendOptions> options, ZaloPersonalSendLedger ledger, IZaloPersonalSendProtector protector, ZaloPersonalSendSignal signal, IZaloPersonalStore personal)`; `ZaloPersonalSendLedger(AppDbContext db, TimeProvider clock, IZaloPersonalSendProtector protector)`.

`SendRig` (bộ dựng test, PostgreSQL thật, dùng lại `Clock` của `ZaloPersonalActiveCallLedgerTests.cs:15-28`, đưa ra file chung) có sẵn: tài khoản đã ghép, công tắc bật, `Mode = On`, ba nhân viên `Minh`, `Ha`, `Lan`:

```csharp
Task<Guid> ConversationAsync(string peer = "1001", bool group = false);      // chat đang được nhận
Task ReadyAsync(Guid? device = null, bool busy = false);                     // BeginPollAsync
Task<Guid> SendAsync(Guid conversation, string text = "Dạ còn ạ", Guid? staff = null);  // khẳng định được nhận, trả mã lượt
Task<ZaloPersonalSendClaim> ClaimAsync(Guid? device = null, Guid? nonce = null);
Task ReportAsync(Guid nonce, string outcome, string? msgId = null, int? errorCode = null);          // Task 3
Task EchoAsync(Guid conversation, string msgId, string text, DateTime? sentAt = null, bool self = true); // qua ReceiveMessagesAsync, Task 3
Task<ZaloPersonalSendAttemptModel> AttemptAsync(Guid id); Task<List<PageMessageModel>> MessagesAsync(Guid conversation);
```

**Luật bắt buộc**
- Mọi hàm ghi: mở giao dịch, khoá dòng `SocialChannels` (như `LockDeviceAsync`), gọi `ledger.SettleAsync` **và lưu** (`SaveChangesAsync`) trước, rồi mới làm việc của mình; gộp một lần lưu thì EF có thể ghi lượt mới trước lượt cũ và vỡ chỉ mục duy nhất. Khoá kênh trước, hội thoại sau, giống đường nhận tin.
- `CreateAsync`: xét `RequestId` **trước mọi kiểm tra khác**: đã có, cùng hội thoại và cùng người thì trả lượt cũ dù máy đã tắt hay đang tạm dừng; đã có mà khác thì `da-xu-ly`. Chưa có mới kiểm theo thứ tự `chua-bat` (công tắc, công tắc tổng, kênh đã ngắt hay đang xoá) → `tam-dung` → `khong-gui-duoc` (chat không còn được nhận, hoặc lượt mới nhất vừa bị từ chối với lý do này chưa quá 10 phút) → `het-han-muc` (`ClaimedToday` + số lượt chờ ≥ hạn mức) → máy sẵn sàng → `sai-noi-dung` → `dang-co-tin`. Mode của `GetViewAsync` dùng đúng thứ tự này.
- Phân loại khi không có máy sẵn sàng, chỉ xét máy có nhịp báo sống trong 2 phút: có máy đủ phiên bản → `chua-san-sang`; chỉ có bản cũ → `ban-cu`; không có → `khong-co-may`.
- `SettleAsync` theo thứ tự: (1) đã nhận quá 45 giây → "Chưa rõ"; (2) chờ quá 2 phút → "Chưa gửi" `qua-lau`; (3) tính lượt đầu hàng; (4) quá 24 giờ từ `CreatedAt` → xoá nội dung, `IsOpen = false`. Lượt "Chưa rõ" có nội dung không giải mã được xử lý như bước 4 ngay, để hội thoại không bị khoá mà không có nút gỡ.
- Lượt đầu hàng (bước 3), khi không có lượt "đã nhận" và đã đủ 3 giây từ `LastClaimAt`: khác `TurnAttemptId` thì đặt lại `TurnIdleMs = 0`; giống thì cộng thời gian từ `TurnCheckedAt`, **trừ** khi có ít nhất một máy sẵn sàng và mọi máy sẵn sàng đều bận. Đủ 30.000 thì mọi lượt chờ → "Chưa gửi" `khong-may-nhan`.
- `ClaimAsync`: mã đã dùng hoặc nằm trong bảng mã bị từ chối → `da-dung`; có lượt đã nhận hoặc chưa đủ 3 giây → `qua-som` kèm `RetryAfterMs`; rồi kiểm lại như lúc tạo: công tắc, công tắc tổng, tạm dừng, hạn mức; không đạt thì mọi lượt chờ thành "Chưa gửi" với lý do đó (công tắc tổng ở mức chạy thử thì xét từng hội thoại) và trả `khong-co-viec`. Sau đó lấy lượt chờ cũ nhất, bỏ qua và chốt "Chưa gửi" các lượt không còn hợp lệ (chat không còn được nhận: `khong-gui-duoc`; không giải mã được: `chua-goi`) tới khi gặp lượt gửi được. Nhận được thì tăng `ClaimedToday`, đặt `LastClaimAt`, và ghi `SendPollStartedAt = now` cho máy để máy không bị coi là tắt trong lúc gửi. `TtlMs = 10000`.
- Sau khi commit một việc làm hàng chờ đổi, gọi `signal.Raise(channelId)`.
- `IZaloPersonalSendProtector` dùng `IDataProtectionProvider` với mục đích `ZaloPersonal.Send.v1`. Nếu nơi lưu khoá đã được Zalo OA cấu hình thì dùng chung; nếu không, khoá mất khi khởi động lại và nội dung cũ coi như đã xoá.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact] public async Task NoReadyMachineCreatesNothing()                         // AC2
{ var r = await rig.Store().CreateAsync(c, Guid.NewGuid(), "x", rig.Minh, default); Assert.Equal("khong-co-may", r!.Error); Assert.Equal(0, await rig.AttemptCountAsync()); }
[Theory] [InlineData(39, "san-sang")] [InlineData(41, "khong-co-may")]           // AC3, phần CRM
public async Task ReadinessLastsFortySecondsFromPollStart(int seconds, string mode)
[Fact] public async Task ViewTellsOldExtensionFromNotReady()                    // §4: nhịp báo sống 1 phút trước, bản null → ban-cu; 1.17.0 → chua-san-sang; 3 phút trước → khong-co-may
[Fact] public async Task IdleMachineGoneFailsTheWholeQueueWithin35Seconds()      // AC4
{ /* Ready; ba lượt ở ba hội thoại; mỗi 2 giây SettleAsync tới giây 34 */ Assert.All(all, a => { Assert.Equal(NotSent, a.Status); Assert.Equal("khong-may-nhan", a.Reason); });
  await rig.ReadyAsync(); Assert.Equal("khong-co-viec", (await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default))!.Reason); }
[Fact] public async Task BusyMachineDoesNotUseUpTheThirtySeconds()               // AC44: báo bận lại mỗi 25 giây, giây 60 vẫn Waiting, rồi nhận được
[Fact] public async Task ThirtyPressesOnTwoMachinesNeverOverlap()                // AC5
{ /* 30 hội thoại, CreateAsync song song; hai máy nhận song song, đồng hồ tăng 1 giây mỗi vòng */
  Assert.Equal(30, claims.Select(x => x.AttemptId).Distinct().Count()); Assert.All(Gaps(claimTimes), g => Assert.True(g >= TimeSpan.FromSeconds(3))); Assert.Equal(1, maxClaimedAtOnce); }
[Fact] public async Task CancelAndClaimExcludeEachOther()                        // AC6: 20 vòng chạy song song; đúng một bên thắng; huỷ sau khi nhận → "da-xu-ly"
[Fact] public async Task SameRequestTwiceIsOneAttempt()                          // AC9: hai CreateAsync song song cùng RequestId → cùng mã lượt
[Theory] [InlineData("may-tat")] [InlineData("tam-dung")] [InlineData("da-gui")]
public async Task RetryOfTheSameRequestReturnsTheOldAttempt(string since)       // AC9: Error null, cùng mã lượt, tổng 1 lượt
[Fact] public async Task ExpiringOneAndClaimingTheNextWorksInEitherIdOrder()     // lượt cũ quá 45 giây; chạy với Id cũ < Id mới và ngược lại
[Fact] public async Task ConversationHoldsOneOpenAttempt()                       // "dang-co-tin"
[Fact] public async Task TheTwoHundredAndFirstIsRefusedAndMidnightResets()       // AC17, Review Focus 3
{ /* ClaimedToday = 199, một lượt chờ */ Assert.Equal("het-han-muc", error); /* 16:59:59Z → 17:00:00Z */ Assert.Null(errorAfterMidnight); Assert.Equal(1, state.ClaimedToday); }
[Fact] public async Task SecondClaimWaitsThreeSeconds()                          // AC17: "qua-som", RetryAfterMs 3000 − đã qua; GetWorkDelayAsync cùng số
[Fact] public async Task QueueOlderThanTwoMinutesFails()                         // AC45: lượt trước 2 phút vẫn nhận được, lượt quá 2 phút "qua-lau"
[Fact] public async Task ChatNoLongerReceivedIsSkippedWithTheCommonReason()      // AC47: lượt đầu "khong-gui-duoc", cùng lần gọi trả lượt sau
[Fact] public async Task UnreadableTextIsNotSentAndTheNextOneRuns()              // Review Focus 2: đổi protector giữa chừng
[Fact] public async Task UnreadableUnknownDoesNotLockTheConversation()           // Review Focus 2: Unknown, đổi protector → IsOpen false, Status Unknown
[Fact] public async Task NulIsRemovedBeforeSending()                             // Review Focus 1
{ await rig.SendAsync(c, "a\0b"); Assert.Equal("ab", (await rig.ClaimAsync()).Text); }
[Fact] public async Task TextLimitIsCheckedBeforeCreating()                      // AC20: 2.000 ký tự có dấu, biểu tượng, xuống dòng nhận về nguyên văn; 2.001 → "sai-noi-dung", 0 lượt
[Fact] public async Task ReusedNonceIsRefused()                                  // AC28: nhận hai lần cùng mã → lần hai "da-dung"
[Fact] public async Task FortyFiveSecondsWithoutReportIsUnknown()
[Fact] public async Task AfterADayContentIsGoneAndConversationUnlocks()          // AC24, AC39: EncryptedText null, IsOpen false, Status Unknown, tạo lượt mới được
[Fact] public async Task CommonRefusalLocksTheConversationForTenMinutes()        // AC15: 9 phút → Mode "khong-gui-duoc"; 11 phút → "san-sang"; hội thoại khác không bị ảnh hưởng
[Fact] public async Task RecipientComesFromTheConversation()                     // ràng buộc 4: claim.ThreadId == "1001", IsGroup đúng cho cả hai loại
[Fact] public async Task MasterSwitchIsCheckedAgainAtClaim()                     // AC35: đổi Mode sang Off khi đang chờ → 0 lượt được nhận
```

- [ ] **Step 2: Chạy** `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter "FullyQualifiedName~ZaloPersonalSendQueueTests"`. Expected: FAIL, thiếu kiểu.
- [ ] **Step 3: Viết code theo Interfaces và luật ở trên.**
- [ ] **Step 4: Chạy lại.** Expected: PASS. Chạy thêm `--filter "FullyQualifiedName~ZaloPersonalReceiveTests"` vì đã tách hàm. Expected: PASS như trước.
- [ ] **Step 5: Commit** `feat(zalo): tạo, nhận và hết hạn lượt gửi tin`

---

### Task 3: Kết quả, ghi vào hội thoại, khớp bản tin, gỡ tin "Chưa rõ"

**Files:**
- Modify: `Infra/ZaloPersonalSendLedger.cs`, hai file `EfZaloPersonalSendStore`, `App/ZaloPersonalSendContracts.cs`, `App/ZaloPersonalContracts.cs`, `Infra/EfZaloPersonalStore.ActiveCalls.cs`, `src/Backend.Infrastructure/Modules/PageMessage/Infrastructure/PageMessageIngestor.ZaloOa.cs` (trước `transaction.CommitAsync` ở dòng 203, sau `SaveChangesAsync`), `src/Backend.Application/Modules/PageMessage/Application/PageMessageDtos.cs`, `src/Backend.Infrastructure/Modules/PageMessage/Infrastructure/EfPageConversationReadStore.cs` (cạnh dòng 174); `T/ZaloPersonalAuthenticationPipelineTests.cs:59` (`FakeStore` thêm hàm mới của `IZaloPersonalStore`)
- Test: `T/ZaloPersonalSendResultTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record ZaloPersonalSendReport(Guid Nonce, string Outcome, string? MsgId, int? ErrorCode, string? Reason); // Outcome: sent | not-sent | zalo-error | unknown
public enum ZaloPersonalSendReportStatus { Ok, NotFound, Invalid }
// IZaloPersonalSendStore thêm:
Task<ZaloPersonalSendReportStatus> ReportAsync(Guid deviceId, ZaloPersonalSendReport report, CancellationToken ct);  // Ok | NotFound | Invalid
Task<ZaloPersonalSendReply?> ConfirmAsync(Guid attemptId, Guid staffId, CancellationToken ct);
Task<ZaloPersonalSendReply?> ResendAsync(Guid attemptId, Guid requestId, Guid staffId, CancellationToken ct);
// ZaloPersonalSendLedger, gọi trong giao dịch đã khoá kênh:
internal Task ApplyAsync(ZaloPersonalSendAttemptModel attempt, ZaloPersonalSendEvidence evidence, string? zaloMessageId, string? reason, CancellationToken ct);
internal Task RematchAsync(Guid conversationId, CancellationToken ct);
// IZaloPersonalStore thêm: đặt dừng an toàn chung khi gửi tin gặp lỗi Zalo; người gọi đã mở giao dịch và khoá kênh. Bọc HaltAsync (dòng 106).
Task HaltFromSendAsync(Guid channelId, int errorCode, DateTime now, CancellationToken ct);
// ZaloPersonalSendGate thêm: PauseAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct) — đặt tạm dừng (giữ lý do đầu) và CancelWaiting "tam-dung"
// PageMessageResponse thêm: string? SentByStaffName
// PageMessageIngestor thêm tham số cuối: ZaloPersonalSendLedger? personalSend = null
```

**Luật bắt buộc**
- `ApplyAsync` gọi `ZaloPersonalSendRules.Decide`. Chuyển sang "Đã gửi": ghi tin theo cách của `RecordZaloOutboundAsync` (dòng 211–246: `ON CONFLICT DO NOTHING`, giờ của bản tin thấy lại thắng), gọi `ZaloOaConversationReplyState.ApplyAsync`, gán người phụ trách khi `AssignedUserId` null **và** `AssignedTo` trống, xoá nội dung nếu có mã tin.
- **Có mã tin mà nội dung không còn đọc được** (khoá mất, hoặc quá 24 giờ): vẫn chốt "Đã gửi", lưu `ZaloMessageId`, gán người phụ trách; dòng tin đã có thì gắn vào, chưa có thì **không** tạo dòng và `MessageId` để null. Không bao giờ trả lỗi cho tiện ích vì thiếu nội dung.
- Lượt vừa rời trạng thái "đã nhận", hoặc vừa thành "Chưa rõ": gọi `RematchAsync`. Đường nhận tin cũng gọi `RematchAsync` sau khi ghi một tin mới do chính tài khoản gửi.
- `RematchAsync`: trước hết gắn lượt có `ZaloMessageId` nhưng chưa có `MessageId` với dòng tin cùng mã, không cần nội dung. Sau đó khớp theo nội dung: dừng nếu hội thoại có lượt "đã nhận"; xét lượt còn nội dung và là "Chưa rõ", "Khách đã nhận" (chưa có mã tin) hoặc `Resent`, theo `ClaimedAt` tăng dần. Mỗi lượt lấy tin sớm nhất có `IsFromPage`, chưa thuộc lượt nào, mã không bắt đầu bằng `crm-`, `SameText`, `SentAt` trong `[ClaimedAt − 5 giây, ClaimedAt + 60 giây]`.
- Báo cáo có `msgId` mà dòng tin đó đang thuộc lượt khác nhờ khớp nội dung: gỡ khỏi lượt kia. Lượt kia về đúng cách gỡ của nó: `Resent` hoặc `None` → "Chưa rõ" với `IsOpen = false`; `ConfirmedByStaff` → "Đã gửi" với dòng tạm `crm-<mã lượt>`.
- Lượt đang khớp nội dung với tin X rồi có báo cáo `msgId` Y: trỏ sang Y, X trở lại tin thường.
- Chuyển `MessageId` giữa hai lượt: gỡ và lưu trước, rồi mới gán.
- Dòng tạm `crm-<mã lượt>`: `SentAt = ClaimedAt`, `IsFromPage = true`, `SenderName` như tin gửi khác. Khi thay bằng dòng thật: xoá dòng tạm, **đếm lại** `MessageCount` từ bảng tin (không trừ: `ZaloOaConversationReplyState.ApplyAsync` cũng đếm lại) và tính lại `Snippet`, `LastMessageAt` từ tin mới nhất, vì hàm đó không lùi hai trường này. Khi phải dựng lại dòng tạm mà nội dung đã xoá thì lấy chữ của tin vừa gỡ.
- Bộ đếm "Chưa rõ" liên tiếp: chạy `RematchAsync` xong mới đếm; lượt vẫn "Chưa rõ" thì +1, đủ 3 → `PauseAsync("ba-lan-chua-ro")`; "Đã gửi" hoặc "Chưa gửi" từ một lượt đã nhận thì về 0.
- `zalo-error`: mã trong `NotSentCodes` → bằng chứng `NotCalled`, lý do `khong-gui-duoc` nếu thuộc `RecipientOnlyCodes`; mã khác → `Unclear`. Trừ `RecipientOnlyCodes`, luôn `PauseAsync("loi-zalo-<mã>")` và `HaltFromSendAsync`.
- Lý do trong báo cáo `not-sent` chỉ được là `khong-gui-duoc`; mọi chữ khác lưu thành `chua-goi`, không lưu nguyên văn. `Outcome` lạ → `Invalid`.
- Báo cáo mã chưa từng nhận: `not-sent` → ghi vào bảng mã bị từ chối (dọn sau 24 giờ), trả `Ok`; loại khác → `NotFound`. Máy khác với máy đã nhận → `NotFound`. `sent` thiếu mã tin hợp lệ (`^\d{1,30}$`) → coi là `unknown`.
- **Báo cáo lặp** trả `Ok` và thoát **trước** `PauseAsync`, `HaltFromSendAsync` và bộ đếm. `zalo-error` là lặp khi lượt đã có `ErrorCode`; mã lỗi tới lần đầu thì vẫn lưu `ErrorCode` và tạm dừng, kể cả khi lượt đã "Chưa rõ" vì quá 45 giây. `sent` là lặp chỉ khi lượt đã có đúng `ZaloMessageId` đó; mang mã khác trên lượt có `MatchedBy = Content` thì đi tiếp luật "trỏ sang Y" ở trên; mang mã khác trên lượt đã có mã tin từ báo cáo thì giữ mã đầu. `not-sent` và `unknown` là lặp khi `Decide` trả `Changed`, `AttachMessage`, `Audit` đều `false`. `Audit` chỉ ghi một lần cho mỗi lượt: ghi xong đặt `Reason = "trai-xac-nhan"`, đã có thì là lặp.
- `ConfirmAsync` chỉ nhận lượt "Chưa rõ" đang mở. `ResendAsync` chạy đủ các kiểm tra của `CreateAsync` trong **cùng giao dịch**, trừ `dang-co-tin` do chính lượt cũ gây ra; đạt thì đóng lượt cũ (`Resent`, `IsOpen = false`), lưu, rồi mới chèn lượt mới; không đạt thì lượt cũ giữ nguyên. Lượt đã được gỡ → `da-xu-ly`.
- `SentByStaffName` lấy từ lượt có `MessageId` trùng, một truy vấn cho cả trang tin.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Theory] [InlineData(true)] [InlineData(false)]                                  // AC8
public async Task ReportAndEchoInEitherOrderGiveOneRow(bool echoFirst)
{ var m = Assert.Single(await rig.MessagesAsync(c)); Assert.Equal("9001", m.ExternalMessageId); Assert.Equal(m.Id, a.MessageId);
  Assert.Null(a.EncryptedText); Assert.Equal("Minh", detail.Messages.Single().SentByStaffName); Assert.Equal(MessageInboxStatus.Replied, conversation.InboxStatus); Assert.Equal(0, conversation.UnreadCount); }
[Fact] public async Task FirstSuccessfulSenderBecomesAssignee()                  // AC10, AC11, AC12: Minh rồi Hà → Minh; Minh hỏng, Hà được → Hà; đã gán Lan → Lan; AssignedTo chữ cũ "Lan" → không đổi
[Fact] public async Task LostReplyThenEchoBecomesSent()                          // AC7
[Fact] public async Task EchoStoredBeforeUnknownStillMatches()                   // AC29: Echo khi đang "đã nhận", rồi 45 giây → Sent, một dòng
[Fact] public async Task EchoWithOtherLineEndingsMatches()                       // Review Focus 4: gửi "a\r\nb", thấy lại "a\nb"
[Fact] public async Task CustomerSayingTheSameWordsIsNeverMatched()              // AC32: self false → lượt vẫn Unknown, tin vẫn là tin khách
[Fact] public async Task OneEchoGoesToOneAttemptAndMsgIdWins()                   // AC32: lượt 1 chưa rõ, gửi lại lượt 2, thấy tin 9002 → lượt 1; báo cáo lượt 2 msgId 9002 → lượt 2 giữ 9002, lượt 1 về Unknown
[Theory] [InlineData(-6, false)] [InlineData(-5, true)] [InlineData(60, true)] [InlineData(61, false)]
public async Task ContentMatchWindow(int seconds, bool matches)
[Fact] public async Task ConfirmedThenEchoKeepsOneRowAndTheWriter()              // AC23: Hà xác nhận tin của Minh → phụ trách Minh, một dòng, ResolvedByName "Hà"; thấy lại 9001 → vẫn một dòng, mã 9001
[Fact] public async Task ResendAndConfirmRaceHasOneWinner()                      // AC30: 20 vòng song song; tối đa một lượt mới; bên thua "da-xu-ly"
[Fact] public async Task ResendWithoutAMachineLeavesTheOldAttemptUnknown()       // §4: Error "khong-co-may", lượt cũ Unknown, IsOpen true
[Fact] public async Task ResendUsesTheOldTextAndTheNewSender()
[Fact] public async Task LateReportsFollowTheTable()                             // AC31: chạy từng ô của bảng §7 qua ReportAsync thật, gồm "Khách đã nhận" + not-sent → có dòng nhật ký GuiTinTraiXacNhan
[Fact] public async Task UnmeasuredCodePausesAndHalts()                          // AC18: Unknown; PauseReason "loi-zalo-216"; HaltReason "loi-zalo-216"; CreateAsync → "tam-dung"
[Fact] public async Task ThreeUnknownInARowPause()                               // AC33; hai Unknown, một Sent, hai Unknown → không tạm dừng
[Fact] public async Task ThirdUnknownThatMatchesAStoredEchoDoesNotPause()        // bản tin đã có sẵn → Sent, UnknownStreak 0, PauseReason null
[Fact] public async Task NotSentBeforeClaimRefusesThatNonce()                    // AC46: báo cáo trước → claim "da-dung"; lượt vẫn chờ; máy khác nhận được
[Fact] public async Task RepeatedReportChangesNothing()                          // gửi báo cáo hai lần: một dòng, UnknownStreak không tăng hai
[Fact] public async Task RepeatedErrorReportDoesNotPauseAgainAfterResume()        // loi-zalo-216 → Admin mở lại → gửi lại đúng báo cáo: PauseReason null; mã lỗi đến lần đầu sau 45 giây thì vẫn tạm dừng
[Theory] [InlineData("doi-khoa")] [InlineData("qua-24-gio")]
public async Task SentReportWithoutReadableTextStillSettles(string why)          // Ok, Sent, 0 dòng; rồi thấy lại 9001 → một dòng, SentByStaffName "Minh"
[Fact] public async Task MsgIdReplacesAContentMatchedEcho()                      // lượt đang khớp tin X, báo cáo mã Y → MessageId là Y, X không có tên nhân viên
[Fact] public async Task ReplacingTheTemporaryRowKeepsCountAndSnippet()          // MessageCount 1, Snippet là chữ của tin thật
[Fact] public async Task ReportFromAnotherAccountsMachineIsNotFound()            // AC13
```

- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ZaloPersonalSendResultTests"`. Expected: FAIL.
- [ ] **Step 3: Viết code theo luật.**
- [ ] **Step 4: Chạy lại, cộng** `--filter "FullyQualifiedName~ZaloPersonal|FullyQualifiedName~ZaloOa"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(zalo): ghi kết quả gửi tin và khớp bản tin thấy lại`

---

### Task 4: Nối với sổ lời gọi, ngắt kết nối, xoá dữ liệu và nhịp báo sống

**Files:**
- Modify: `Infra/ZaloPersonalSendGate.cs`; `Infra/EfZaloPersonalStore.ActiveCalls.cs` (`DecideGrantAsync` 207–303, dòng 329); `Infra/EfZaloPersonalStore.cs` (`DisconnectLockedAsync` 115, `HeartbeatAsync` 223, `SyncEmptyConversationsAsync` 291); `Infra/ZaloPersonalPurgeWorker.cs` (dòng 118, 243); `App/ZaloPersonalContracts.cs`; `Api/ZaloPersonalController.cs` (`HeartbeatRequest`)
- Test: `T/ZaloPersonalSendIntegrationTests.cs`

**Interfaces — Produces:**

```csharp
// ZaloPersonalSendGate thêm
Task<TimeSpan?> OtherCallsWaitAsync(AppDbContext db, Guid channelId, DateTime now, CancellationToken ct); // null = được; 5 giây khi có lượt đã nhận; còn lại tới đủ 15 giây
Task DisableAsync(AppDbContext db, Guid channelId, string reason, DateTime now, CancellationToken ct);     // Enabled = false, huỷ lượt chờ; giữ ClaimedToday, Day, PauseReason
// HeartbeatAsync(Guid deviceId, string zaloUserId, string? displayName, CancellationToken ct, string? extensionVersion = null)
// HeartbeatRequest(string? ZaloUserId, string? DisplayName = null, string? ExtensionVersion = null)
```

**Luật bắt buộc**
- `DecideGrantAsync`: đặt ngay trước bước kiểm khoảng cách (bước 4), trả `Conflict("qua-som", state, retryAfterMs)`; không đặt dừng an toàn. Áp dụng cho mọi loại lời gọi.
- Dòng 329 (lỗi Zalo của việc khác, không thuộc `IsQuiet`): thêm `PauseAsync("loi-zalo-<mã>")`. Dừng vì `khong-ro-ket-qua` và `chua-ban-giao` không gọi hàm này.
- `ClearHaltAsync` không đụng tạm dừng gửi tin; "Mở lại" (Task 5) không đụng dừng an toàn chung.
- Nhịp báo sống không có phiên bản thì ghi `ExtensionVersion = null` (máy vừa hạ bản cũ).
- Xoá: `DeleteConversationChildrenAsync` xoá lượt theo hội thoại; bước cuối (dòng 118) xoá lượt và mã bị từ chối **theo kênh**. Dòng `ZaloPersonalSendStates` được giữ ở cả hai kiểu xoá.
- `SyncEmptyConversationsAsync`: thêm điều kiện không có lượt gửi nào.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact] public async Task OtherCallsWaitFifteenSecondsAfterASendOnAnyMachine()    // AC37: máy B gửi; máy A (ghép sau cùng) xin tin cũ: giây 0 và 14 → "qua-som", giây 15 → Ok; HaltReason null
[Fact] public async Task OpenSendBlocksOtherCalls()                              // đã nhận 20 giây chưa báo cáo → "qua-som", RetryAfterMs 5000
[Fact] public async Task ZaloErrorElsewherePausesSendingButUnknownDoesNot()      // AC34
[Fact] public async Task ClearingOneStopLeavesTheOther()                         // AC18, §8
[Theory] [InlineData("disconnect")] [InlineData("purge-history")] [InlineData("purge-all")] [InlineData("pause")]
public async Task WaitingAttemptsNeverRunAfterwards(string action)               // AC36: 0 lượt được nhận
[Theory] [InlineData("purge-history")] [InlineData("purge-all")]
public async Task PurgeKeepsTheCounterAndThePause(string kind)                   // AC22: 0 lượt, 0 mã; ghép lại: ClaimedToday 200, PauseReason còn, Enabled false
[Fact] public async Task EmptyConversationWithAnAttemptSurvives()                // AC41
[Fact] public async Task HeartbeatStoresAndClearsTheVersion()
```

- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ZaloPersonalSendIntegrationTests"`. Expected: FAIL.
- [ ] **Step 3: Viết code.**
- [ ] **Step 4: Chạy** `--filter "FullyQualifiedName~ZaloPersonal|FullyQualifiedName~FriendInvite"`. Expected: PASS, gồm mọi test cũ.
- [ ] **Step 5: Commit** `feat(zalo): nối gửi tin với sổ lời gọi, ngắt kết nối và xoá dữ liệu`

---

### Task 5: API, hỏi chờ, việc nền và Cài đặt phía máy chủ

**Files:**
- Create: `Api/ZaloPersonalSendController.cs`, `Infra/ZaloPersonalSendWorker.cs`
- Modify: `Infra/ZaloPersonalRegistration.cs`, `Core/ZaloPersonalAuditEntryModel.cs`, `App/ZaloPersonalContracts.cs` (dòng 8), `Infra/EfZaloPersonalStore.cs` (`GetAccountsAsync` 29), `EfZaloPersonalSendStore.cs`
- Test: `T/ZaloPersonalSendHttpTests.cs`

**Interfaces — Produces** (gốc `api/zalo-personal/send`, phong bì `ApiResponse` như controller hiện có):

| Đường | Ai | Body → 200 | Lỗi |
|---|---|---|---|
| `GET conversations/{id}` | `Admin,ContentManager,Reviewer` | `ZaloPersonalSendView` | 404 |
| `POST conversations/{id}` | như trên | `{requestId, text}` → view | 409 `{reason}` |
| `POST attempts/{id}/cancel`, `/confirm` | như trên | view | 409 `{reason}` |
| `POST attempts/{id}/resend` | như trên | `{requestId}` → view | 409 `{reason}` |
| `POST accounts/{channelId}/switch` | `Admin` | `{enabled}` | 404, gồm cả khi bật cho kênh đã ngắt, đã xoá hoặc còn việc xoá chưa xong |
| `POST accounts/{channelId}/resume` | `Admin` | — | 404 |
| `POST poll` | thẻ máy | `{busy}` → `{work, off}` | 401 |
| `POST claim` | thẻ máy | `{nonce}` → `ZaloPersonalSendClaim` | 409 `{reason, retryAfterMs}` |
| `POST result` | thẻ máy | `ZaloPersonalSendReport` | 400, 404 |

```csharp
// IZaloPersonalSendStore thêm
Task<bool> SetSwitchAsync(Guid channelId, bool enabled, Guid adminId, CancellationToken ct);  // tắt: DisableAsync "da-tat"
Task<bool> ResumeAsync(Guid channelId, Guid adminId, CancellationToken ct);                    // xoá PauseReason, UnknownStreak = 0
// ZaloPersonalAccount thêm: ZaloPersonalSendAccountInfo? Send
public sealed record ZaloPersonalSendAccountInfo(bool Enabled, int ClaimedToday, int DailyLimit, string? PauseReason, DateTime? PausedAt, string Mode);
// ZaloPersonalAuditActions thêm: BatGuiTin, TatGuiTin, MoLaiGuiTin, GuiTinTraiXacNhan (không nội dung, không mã Zalo)
```

**Luật bắt buộc**
- `poll`: `BeginPollAsync`; công tắc của tài khoản hoặc công tắc tổng đang tắt thì trả ngay `off: true`. Lặp tới 25 giây: lấy `signal.Version` → `GetWorkDelayAsync` → bằng 0 thì trả `work: true`; không thì `WaitAsync` với `min(2 giây, thời gian chờ còn lại, hạn 25 giây)`. `busy: true` thì không kiểm việc, chỉ chờ hết 25 giây. Người gọi bỏ kết nối thì dừng ngay. Không mở giao dịch quanh vòng lặp. Mốc 2 giây là để chạy đúng cả khi CRM có nhiều tiến trình.
- `ZaloPersonalSendWorker`: mỗi 2 giây `ListDueChannelsAsync` (kênh có lượt chờ, đã nhận, hoặc còn nội dung quá 24 giờ) rồi `SettleAsync` từng kênh trong phạm vi DI riêng; một kênh lỗi không chặn kênh khác. Tắt được bằng `ZaloPersonalSend:Worker:Enabled` cho test.
- Giới hạn body: 16 KB cho tạo lượt (2.000 ký tự UTF-8), 4 KB cho phần còn lại.
- Nhật ký máy chủ chỉ ghi mã lượt, trạng thái và lý do.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact] public async Task RolesAndTokens()       // AC13, AC14: không đăng nhập → 401; vai trò khác → 403; thẻ máy gọi tạo/huỷ/xác nhận → 401 hoặc 403; nhân viên gọi poll/claim/result → 401 hoặc 403; ContentManager gọi switch/resume → 403; mỗi trường hợp 0 lượt được tạo
[Fact] public async Task SwitchOffRefuses()     // AC13: 409 {"reason":"chua-bat"}
[Fact] public async Task PollWakesWhenAMessageIsPressed()        // AC1, phần CRM: poll đang chờ; tạo lượt; phản hồi work=true trong 1 giây
[Fact] public async Task FiftyIdlePollsHoldNoConnection()        // AC43: chuỗi kết nối MaxPoolSize=4; 50 poll; trong lúc chờ, 20 truy vấn khác đều xong dưới 2 giây; pg_stat_activity không có "idle in transaction"; mọi poll trả trong 30 giây
[Fact] public async Task BusyPollNeverReportsWork()
[Fact] public async Task AbandonedPollStops()                    // huỷ yêu cầu → vòng chờ kết thúc trong 1 giây
[Fact] public async Task LostPollReplyKeepsTheAttempt()          // AC28
[Fact] public async Task HiddenAndNoLongerReceivedLookTheSame()  // AC15: body JSON của GET sau "not-sent"+"khong-gui-duoc" giống hệt sau khi chat rời danh sách, trừ id và giờ
[Fact] public async Task LogsHoldNoTextOrPeer()                  // AC39: thu mọi dòng ILogger của một vòng gửi, một lần lỗi; không có nội dung, không có mã người nhận (test dùng "7300000000000000019")
[Fact] public async Task ScheduledMessagesStayBlocked()          // AC21: tạo hẹn giờ cho hội thoại Zalo cá nhân, cả khi công tắc bật → bị từ chối; /api/PageMessage/{id}/send → 403
[Fact] public void OnlyTheSendControllerCreatesAttempts()        // ràng buộc 1: quét src/**/*.cs; "IZaloPersonalSendStore" và "EfZaloPersonalSendStore" chỉ có ở contracts, store, đăng ký, controller, worker; "new ZaloPersonalSendAttemptModel" chỉ có trong store
[Fact] public async Task SwitchAndResumeAreAudited()
[Fact] public async Task SwitchCannotBeTurnedOnBeforePairingAgain()   // AC22: đã ngắt, đang xoá → 404; ghép lại → Enabled vẫn false
[Fact] public async Task InboxStillSeesAPersonalAccount()        // AC42: bật gửi → replyPolicy.reasonCode vẫn "ZaloPersonalReplyInZalo", isZaloPersonal của dòng kênh vẫn true
```

- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ZaloPersonalSendHttpTests"`. Expected: FAIL.
- [ ] **Step 3: Viết code; đăng ký trong `AddZaloPersonal`** (`AddDataProtection()`, protector, ledger, store, signal singleton, worker).
- [ ] **Step 4: Chạy cả bộ backend:** `dotnet test tests/Backend.Tests/Backend.Tests.csproj`. Expected: PASS, 0 test hỏng (AC25).
- [ ] **Step 5: Commit** `feat(zalo): API gửi tin, hỏi chờ và công tắc theo tài khoản`

---

### Task 6: Tiện ích: trang Zalo gọi Zalo

**Files:**
- Modify: `Ext/core.js` (cạnh 980, 1108, 1264–1333), `Ext/hook.js` (`readiness` 574, `contextFor` 581, `prepare` 590, `finish` 629, `fire` 731, `wrap` 536, lệnh 780), `Ext/bridge.js` (hàm `clean`, 150–176)
- Test: `Ext/test/core.test.mjs`, `Ext/test/hook.test.mjs`

**Interfaces — Produces:**

```js
// core.js
SEND_TASK = 'send-text'; SEND_TEXT_MAX = 2000
chatBase(map)                                   // map.chat[0], cùng luật địa chỉ với friendBase
sendTextUrl({ map, version, isGroup })          // chat: /api/message/sms?nretry=0 · nhóm: /api/group/sendmsg?nretry=0, kèm zpw_ver, zpw_type
sendTextParams({ text, clientId, imei, threadId, isGroup })
  // cá nhân { message, clientId, imei, ttl: 0, toid } · nhóm { message, clientId, ttl: 0, visibility: 0, grid }
readSendReply(keyText, text)                    // → { reason: 'da-gui', msgId } | { reason: 'loi-zalo', errorCode } | { reason: 'loi-giai-ma' | 'sai-du-lieu' }
classifySend(answer)                            // → { outcome: 'sent'|'not-sent'|'zalo-error'|'unknown', msgId?, errorCode?, reason? }
PRE_SEND_REASONS thêm 'phien-bi-ngat'
// tin nhắn phần nền → cầu nối
{ type: 'send-ready', uid }                     // → { ok, reason }: đủ điều kiện §5 hay chưa, không phát gì ra mạng
{ type: 'prepare', task: 'send-text', nonce, uid }
{ type: 'fire', nonce, ttlMs, expectDocId, threadId, isGroup, text, clientId }  // → { phase, reason, msgId?, errorCode? }
```

**Luật bắt buộc**
- `prepare` của `send-text` không biết người nhận; nó kiểm mọi điều kiện còn lại và ghi `prepMono`, `prepWall`. `fire` kiểm thêm: mã chat hợp lệ (`canonicalGroupId` cho nhóm, `validPeerUid` cho cá nhân), khác tài khoản của mình, không ẩn, chữ 1–2.000 ký tự, `clientId` chỉ gồm chữ số.
- Thứ tự trong `fire`: mã hoá trước, rồi gọi lại `preSendReason` và `nativeFetch` trong cùng một bước đồng bộ, như lời mời kết bạn hiện có (dòng 742–767).
- `send-text` bỏ qua kiểm khoảng cách 15 giây và **không** đổi `lastActiveAt`, `lastActiveTask`. Không có giới hạn giờ trong ngày.
- `msgId` nhận chuỗi `^\d{1,30}$` hoặc số nguyên an toàn; số lớn hơn mức an toàn → `sai-du-lieu`, vì đã bị làm tròn.
- `classifySend`: `chat-an` → `not-sent` với `reason: 'khong-gui-duoc'`; các lý do trước phát khác → `chua-goi`. Lý do gốc không rời máy.
- Phiên bị ngắt: `wrap('WebSocket')` nghe thêm `close`. Socket đang giữ khoá đóng với mã 3000 hoặc 3003, hoặc nhận gói `cmd` 3000 → đánh dấu bị ngắt; có socket mới nhận khoá thì bỏ dấu. Dấu hiệu này theo zca-js, phải xác nhận ở mục đo 1.
- Nội dung và mã người nhận không nằm trong sự kiện nào hook phát ra.

- [ ] **Step 1: Viết test hỏng** (dùng `makePage`, `makeBridge`, `NONCE` có sẵn)

```js
test('send-text: đúng địa chỉ và tham số cho cá nhân và nhóm', …)      // giải mã `params` của p.fetches[0], deepEqual với bảng §6; POST; 1 fetch
test('send-text: chữ có dấu, biểu tượng, xuống dòng tới Zalo nguyên văn; 2.001 ký tự không phát', …)          // AC20
test('send-text: quá hạn theo từng đồng hồ thì không phát', …)          // AC26: chỉ tăng mono, rồi chỉ tăng wall → 'het-han', 0 fetch
test('send-text: đổi tài khoản, tab thứ hai, chat vừa ẩn sau prepare thì không phát', …)                      // AC15, AC16: 0 fetch; kể cả khi đổi trong lúc đang mã hoá
test('send-text: một mã chỉ phát một lần', …)                           // fire hai lần → 1 fetch
test('send-text: không bị chặn 15 giây và không làm việc khác bị chặn', …)
test('send-text: msgId chuỗi, số an toàn; số quá lớn, thiếu, sai dạng thì không rõ', …)
test('send-text: mã lỗi ở lớp ngoài và lớp trong', …)                   // loi-zalo + errorCode
test('send-text: mất mạng, hết 15 giây, không giải mã được', …)         // classifySend → unknown
test('send-ready: thiếu từng điều kiện thì chưa sẵn sàng', …)           // khoá, dịch vụ chat, dịch vụ nhóm, mã thiết bị, phiên bản, danh sách ẩn, hai tab, phiên bị ngắt
test('phiên bị ngắt: đóng 3000, 3003 hoặc gói 3000; đóng 1006 thì không; socket mới thì hết', …)               // AC38
test('classifySend: chat ẩn chỉ còn lý do chung', …)                    // AC15
test('send-text: sự kiện và kết quả không chứa chữ, mã người nhận hay mã thiết bị', …)                        // ràng buộc 7
```

- [ ] **Step 2: Chạy** `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs`. Expected: các test mới FAIL, test cũ PASS.
- [ ] **Step 3: Viết code.**
- [ ] **Step 4: Chạy lại.** Expected: PASS tất cả.
- [ ] **Step 5: Commit** `feat(zalo-ext): gọi Zalo gửi tin chữ từ trang đang mở`

---

### Task 7: Tiện ích: vòng hỏi chờ, thứ tự với việc khác, phục hồi

**Files:**
- Create: `Ext/send.js` (nạp bằng `importScripts` ở `background.js:2`, thêm vào `PACKAGE_FILES`)
- Modify: `Ext/core.js`, `Ext/background.js` (`tick` 1597, `activeStep` 2481, sự kiện trang 3096, `onRemoved` 3115, khởi động 3142, `disconnect` 1505, `technicalReport` 2593)
- Test: `Ext/test/core.test.mjs`, `Ext/test/world.mjs`, `Ext/test/chromium.test.mjs`

**Interfaces — Consumes:** Task 5 (đường API), Task 6. **Produces:**

```js
// core.js, thuần
createPageTurn()  // { acquire(kind: 'send'|'other') → Promise<release>, holder(): ''|'send'|'other', changed(): Promise }  — 'send' luôn được trước 'other' đang đợi
sendWakeDecision(phase)   // 'preparing' → 'drop' · 'claiming' → 'not-sent' · 'sending' → 'unknown'
// send.js
chatSendWake()            // chạy vòng nếu chưa chạy
// chrome.storage.local, không có nội dung hay mã khách
chatSendRun: { nonce, link, tabId, docId, phase }
chatSendReports: [{ link, nonce, outcome, msgId?, errorCode?, reason? }]   // tối đa 20
```

**Luật bắt buộc**
- Một vòng: gửi báo cáo chờ → kiểm sẵn sàng → hỏi chờ → nếu có việc: `acquire('send')`, `prepare`, `claim`, `fire`, lưu báo cáo, `release`, gửi báo cáo.
- Kiểm sẵn sàng: đã ghép, không bị chặn, đúng một tab Zalo, đúng UID, biết danh sách ẩn, `send-ready` đạt. **Không** xét `activeHalt`, bàn giao hay `pendingReports` của việc khác. Không có tab Zalo: dừng vòng, đợi `tick` hoặc sự kiện trang. Có tab mà chưa đạt: thử lại sau 10 giây.
- `poll` trả `off`: đợi 30 giây. 404: đợi 10 phút (CRM cũ). Lỗi mạng: lùi dần 2 → 60 giây. 401: `acceptResponse` như các lời gọi khác.
- Cặp của việc khác giữ `acquire('other')` từ trước `prepare` tới hết `finalizeRun` (bọc lời gọi `driveRun` ở dòng 2481).
- Lần hỏi đang mở mà trạng thái bận đổi: huỷ lần hỏi. Vừa bận → mở lần hỏi `busy: true`. Vừa rảnh → thử nhận lượt ngay (`acquire('send')` được trước), rồi mở lần hỏi mới.
- Thời hạn `callCrm`: `poll` 28 giây, `claim` 8 giây, `result` 10 giây. `claim` không có phản hồi hoặc 5xx: không gọi Zalo, báo `not-sent`. `claim` 409: thả chỗ, không báo gì, quay lại hỏi chờ.
- Lời gọi tới trang có thời hạn ở **phần nền**, vì tab bị Chrome đóng băng thì thời hạn trong `bridge.js` cũng không chạy: `send-ready` và `prepare` 6 giây (quá thì thả chỗ, không `claim`), `fire` 22 giây (quá hạn hoặc trả null thì `unknown`, không bao giờ `not-sent`). `release` nằm trong `finally`. Áp dụng thời hạn này cho cả `prepare` (6 giây) và `fire` (22 giây) của `driveRun`, kết quả như khi `sendTab` trả null hiện nay; nếu không, việc khác treo sẽ chặn gửi tin.
- Vòng có việc mà không đi tới `fire` không được hỏi lại ngay: `prepare` hỏng hoặc `claim` 5xx/mất phản hồi thì lùi dần 2 → 60 giây; `claim` 409 thì đợi `retryAfterMs`, tối thiểu 1 giây. Về 0 khi tới được `fire`, khi hỏi chờ trả "không có việc", và khi tab hoặc `docId` đổi, để tải lại trang Zalo là sẵn sàng ngay.
- Lưu `phase` **trước** mỗi bước. Phần nền thức dậy thấy `chatSendRun`: xử lý theo `sendWakeDecision`, không bao giờ gọi Zalo.
- Ngay trước `fire`: liên kết, tab và `docId` phải còn đúng như lúc `prepare`; không thì báo `not-sent`.
- Báo cáo: 200, 404, 400 thì bỏ; còn lại giữ và thử lại. Báo cáo của liên kết cũ thì bỏ.
- Nhịp báo sống thêm `extensionVersion: chrome.runtime.getManifest().version`.
- Số đo cho §11 trong báo cáo kỹ thuật, chỉ là số đếm: `gui_ok`, `gui_khong-goi`, `gui_khong-ro`, `gui_loi_<mã>`, `gui_ma-khop` (mã tin trả về trùng mã trong bản tin thấy lại), `gui_cli-khop` (`clientId` quay lại dưới tên `cliMsgId`).

- [ ] **Step 1: Viết test hỏng cho phần thuần**: `createPageTurn` (gửi tin chen trước ba việc khác đang đợi; không bao giờ có hai người giữ; `release` hai lần vô hại), `sendWakeDecision` (ba pha).
- [ ] **Step 2: Chạy** `node --test extensions/zalo/test/core.test.mjs`. Expected: FAIL. Viết hai hàm. Chạy lại. Expected: PASS.
- [ ] **Step 3: Thêm vào `world.mjs`** CRM giả có `send/poll`, `send/claim`, `send/result` theo đúng bảng ở Task 5, hàm `w.crm.press({ threadId, isGroup, text })`, nhật ký giờ của từng lần gọi, công tắc làm mất phản hồi; Zalo giả có hai đường §6, trả `msgId` rồi phát lại bản tin qua socket.
- [ ] **Step 4: Viết test Chromium hỏng**

```js
test('Chromium 1.17.0: gửi cho cá nhân và nhóm, mỗi lượt một lời gọi')            // AC1: 10 lượt liền nhau, lượt sau bấm ngay khi lượt trước xong; từng lượt ≤ 5 giây
test('Chromium 1.17.0: đang lấy tin cũ thì tin gửi ngay sau cặp đang chạy, và ngược lại')  // AC19: không có prepare của việc khác giữa prepare và kết quả gửi tin; activeHalt null; việc cũ chạy tiếp
test('Chromium 1.17.0: bận 60 giây vẫn sẵn sàng, không quá 5 lần hỏi')             // AC44
test('Chromium 1.17.0: phần nền bị tắt ở từng pha')                               // AC27: claiming → not-sent; sending → unknown; 0 lời gọi Zalo thêm
test('Chromium 1.17.0: mất phản hồi hỏi chờ và mất phản hồi nhận lượt')             // AC28
test('Chromium 1.17.0: trang không trả lời ở prepare, ở fire')                   // prepare: 0 claim, chỗ được thả; fire: báo unknown; sau đó lấy tin cũ và gửi tin đều chạy được
test('Chromium 1.17.0: trang không trả lời fire của tin cũ')                     // chỗ được thả sau 22 giây, tin đang chờ vẫn gửi được
test('Chromium 1.17.0: prepare hỏng hoặc claim 5xx liên tục trong 30 giây')      // không quá 6 lần hỏi chờ và 6 lần xin nhận
test('Chromium 1.17.0: đóng tab, hai tab, phiên bị ngắt thì thôi hỏi chờ')          // AC3, AC38: không có poll mới trong 45 giây; mở lại thì có
test('Chromium 1.17.0: mở tab Zalo thứ hai hoặc đổi tài khoản sau khi nhận lượt')   // AC16: 0 lời gọi, báo not-sent
test('Chromium 1.17.0: dừng an toàn chung bật vẫn gửi được tin')                   // §8
test('Chromium 1.17.0: kho của tiện ích không có chữ hay mã người nhận')            // quét storage.local, storage.session, IndexedDB sau một lượt đang chạy
```

- [ ] **Step 5: Viết `send.js` và phần sửa `background.js`; chạy lại các test 1.17.0.** Expected: PASS.
- [ ] **Step 6: Commit** `feat(zalo-ext): hỏi chờ CRM và gửi tin thay nhân viên`

---

### Task 8: Tiện ích: phiên bản, chữ mô tả, hướng dẫn đo

**Files:** Modify `Ext/manifest.json`, `Ext/popup.html:61,116`, `Ext/README.md` (dòng 3, thêm mục "Gửi tin từ CRM" và "Đo trên Zalo thật")

Chỉ là chữ và số phiên bản, không thêm test.

- [ ] **Step 1: Sửa phiên bản thành `1.17.0` và các câu sau**
  - Mô tả trong manifest: "Chuyển tin từ mọi chat Zalo (trừ chat ẩn) sang CRM. Chỉ gửi tin nhắn và lời mời kết bạn khi nhân viên bấm gửi."
  - `popup.html:61`: "tiện ích chỉ gửi tin khi nhân viên bấm gửi trong CRM và Admin đã bật cho tài khoản này; lời mời kết bạn chỉ gửi khi bạn bấm gửi trong màn Kết bạn."
  - `popup.html:116`: "Chỉ gửi tin khi nhân viên bấm gửi. Không chuyển chat ẩn."
- [ ] **Step 2: README**: ba mức của `ZaloPersonalSend:Mode`, `TestConversationIds`, `DailyLimit`, `MinGapMs`; thứ tự triển khai của §11; sáu mục đo của §11, mỗi mục ghi cách làm, số đếm cần đọc trong báo cáo kỹ thuật, và kết quả nào thì dừng; nguồn tham khảo cách gọi (zca-js, MIT).
- [ ] **Step 3: Chạy** `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs extensions/zalo/test/connect.test.mjs` và lệnh đóng gói trong README. Expected: PASS; gói có `send.js`.
- [ ] **Step 4: Commit** `docs(zalo-ext): 1.17.0, mô tả gửi tin và cách đo`

---

### Task 9: Hộp thư: ô soạn Zalo cá nhân

**Files:**
- Create: `ZaloPersonalComposer.jsx`, `useZaloPersonalSend.js`, `zaloPersonalSendText.js` (trong `CrmApp/src/features/inbox/components/`)
- Modify: `InboxDetail.jsx` (dòng 1049–1056; dòng 926 thêm tên người gửi), `CrmApp/src/features/inbox/api/inboxApi.js`
- Test: `CrmApp/src/test/zaloPersonalSend.test.jsx`

**Interfaces — Consumes:** API Task 5, `messages[].sentByStaffName`. **Produces:**

```js
// inboxApi
zaloSendState(conversationId); zaloSend(conversationId, { requestId, text }); zaloSendCancel(attemptId); zaloSendConfirm(attemptId); zaloSendResend(attemptId, { requestId })
// useZaloPersonalSend(conversationId, { onSent }) → { view, busy, error, send, cancel, confirm, resend }
//   hỏi lại mỗi 2 giây khi lượt là cho-may/da-nhan, còn lại 15 giây; onSent chạy một lần khi một lượt thành da-gui, để tải lại hội thoại
// zaloPersonalSendText.js
modeText(view) → { tone, text, locked, hidden }; reasonText(reason); pauseText(pauseReason)
// <ZaloPersonalComposer conversationId accountName assignedName isMine variables guide onSent />
```

**Chữ hiện** (từ §4; `{A}` là tên tài khoản):

| `mode` | Chữ | Ô soạn |
|---|---|---|
| `san-sang` | ● Zalo của {A} đang mở | mở |
| `khong-co-may` | ○ Zalo của {A} chưa mở ở máy nào, chưa gửi được | khoá |
| `ban-cu` | Cần cập nhật tiện ích trên máy đang mở Zalo | khoá |
| `chua-san-sang` | Zalo của {A} đang mở nhưng chưa sẵn sàng; giữ một tab Zalo và tải lại trang | khoá |
| `chua-bat` | Tài khoản này chưa bật gửi từ CRM + hướng dẫn "Trả lời trong Zalo" hiện có | ẩn |
| `het-han-muc` | Tài khoản này đã gửi đủ số tin hôm nay | khoá |
| `tam-dung` | {lý do}. Admin mở lại trong Cài đặt | khoá |
| `khong-gui-duoc` | Không gửi được vào chat này | khoá |

**Luật bắt buộc**
- Dưới tin gửi từ CRM: "{tên} gửi từ CRM · Đã gửi". Lượt chưa thành tin hiện là một bong bóng ở cuối, không trộn vào danh sách tin.
- "Đang gửi" có nút Huỷ chỉ khi `canCancel`. "Chưa rõ" có "Khách đã nhận" và "Gửi lại" chỉ khi `canResolve`; "Gửi lại" hỏi "Khách có thể nhận hai lần. Vẫn gửi lại?".
- Bấm gửi: xoá ô soạn sau khi CRM nhận. Lượt "Chưa gửi": ô soạn **của đúng hội thoại đó** trống thì đưa chữ về, có chữ thì giữ và hiện nút "Đưa vào ô soạn". Mỗi lượt chỉ tự đưa về một lần.
- Chữ gõ dở giữ theo mã hội thoại, kể cả khi ô bị khoá. Cùng một lần bấm (kể cả gửi lại do lỗi mạng) dùng một `requestId`.
- 409 `da-xu-ly` hiện "Tin này đã được xử lý" và tải lại trạng thái.
- Hiện số ký tự từ 1.800; quá 2.000 thì không gửi được. Có mẫu trả lời nhanh (`QuickReplyInput`); không có nút hẹn giờ, không có AI tự gửi.
- Hướng dẫn cũ ở `InboxDetail.jsx:1053` đổi câu đầu thành "Tài khoản này chưa bật gửi từ CRM."; phần còn lại và nút Mở Zalo Web giữ nguyên.
- Trạng thái chưa tải xong lần đầu, 404 hoặc lỗi: hiện hướng dẫn cũ, không hiện ô soạn (`zaloPersonalUi.test.jsx:183` đang đòi như vậy). Đã tải được rồi mới lỗi: khoá ô soạn, giữ chữ. Chữ bị sửa sau một lần gửi lỗi mạng thì tải lại trạng thái trước: lần đầu đã tạo lượt thì hiện lượt đó và giữ chữ, chưa có mới gửi bằng `requestId` mới.
- Lượt "Chưa rõ" không còn chữ (`text` null): "Không còn nội dung tin này. Kiểm tra trên Zalo trước khi gửi lại." Lượt "Đã gửi" chưa có dòng tin: "Đã gửi. Nội dung sẽ hiện khi Zalo Web gửi lại tin này về CRM."
- Người chỉ đọc vẫn thấy khung "Chế độ Chỉ đọc" như cũ.

- [ ] **Step 1: Viết test hỏng**

```jsx
it.each(BANG_MODE)('mode %s hiện đúng chữ và khoá đúng')                  // tám dòng của bảng trên
it('máy tắt khi đang gõ: ô khoá, chữ còn nguyên')                         // AC2, AC3: trạng thái đổi sau 15 giây
it('bấm gửi hai lần nhanh chỉ gọi API một lần; lỗi mạng rồi gửi lại dùng cùng requestId')   // AC9
it('tin chưa gửi trả chữ về ô trống; ô có chữ mới thì giữ và có nút')       // AC40
it('chuyển hội thoại khi đang gửi: chữ hỏng không rơi vào khách khác; quay lại thì thấy')    // Review Focus 5
it('chưa rõ: xác nhận và gửi lại; 409 da-xu-ly hiện câu đúng và trạng thái mới')            // AC30
it('hiện tên người gửi từ CRM; tin gửi trên điện thoại không có tên')
it('hỏi lại 2 giây khi đang gửi, 15 giây khi rảnh; onSent chạy một lần')
it('2.000 ký tự gửi được, 2.001 không gọi API')                            // AC20
it('người khác phụ trách thì có nhắc và vẫn gửi được')
it('chat ẩn và chat không còn nhận hiện cùng một câu')                      // AC15
it('không có nút hẹn giờ; huy hiệu nguồn vẫn là Zalo cá nhân')              // AC21, AC42
it('gửi lỗi mạng rồi sửa chữ: tải lại trạng thái, lượt đầu đã đi thì không gửi thêm')
it('lượt không còn chữ hiện câu nhắc kiểm tra trên Zalo')
it('chưa tải được trạng thái thì hiện hướng dẫn cũ; lỗi sau khi đã tải thì khoá và giữ chữ')
```

- [ ] **Step 2: Chạy** `cd CrmApp && npx vitest run src/test/zaloPersonalSend.test.jsx`. Expected: FAIL.
- [ ] **Step 3: Viết code.**
- [ ] **Step 4: Chạy** `npx vitest run && npm run lint && npx vite build`. Expected: PASS, gồm `zaloPersonalUi.test.jsx` (hướng dẫn cũ vẫn hiện ở `chua-bat`).
- [ ] **Step 5: Commit** `feat(crm): trả lời Zalo cá nhân trong hộp thư`

---

### Task 10: Cài đặt: công tắc, số lượt, mở lại

**Files:**
- Create: `CrmApp/src/features/settings/components/ZaloSendSwitch.jsx`
- Modify: `ZaloPersonalSettings.jsx` (thẻ tài khoản, cạnh dòng 298), `CrmApp/src/features/settings/api/settingsApi.js` (cạnh dòng 66)
- Test: `CrmApp/src/test/zaloSendSwitch.test.jsx`

**Interfaces — Consumes:** `account.send` (Task 5), `pauseText` (Task 9). **Produces:** `zaloPersonalApi.setSend(channelId, enabled)`, `zaloPersonalApi.resumeSend(channelId)`, `<ZaloSendSwitch account isAdmin onChanged />`.

Hộp xác nhận khi bật: "Zalo có thể hạn chế hoặc khoá tài khoản gửi tin qua công cụ. Hãy báo cho chủ tài khoản trước: khách sẽ thấy tin dưới tên của họ. Bật gửi từ CRM cho {A}?" Tắt không hỏi. Số lượt: "Lượt gửi hôm nay: 12/200". `mode` là `Off`: hiện "Máy chủ chưa bật gửi tin", công tắc khoá; là `TestConversations`: thêm "Đang chạy thử, chỉ một số chat gửi được".

- [ ] **Step 1: Viết test hỏng**: bật phải qua hộp xác nhận, huỷ thì không gọi API; tắt gọi ngay; tài khoản đang tạm dừng hiện lý do và nút "Mở lại", bấm gọi `resumeSend` rồi tải lại; người không phải Admin chỉ thấy trạng thái, không có công tắc và nút; ba mức `mode`; tài khoản đã ngắt hoặc đang xoá không có công tắc; CRM trả thiếu `send` thì không hiện gì.
- [ ] **Step 2: Chạy** `npx vitest run src/test/zaloSendSwitch.test.jsx`. Expected: FAIL.
- [ ] **Step 3: Viết code. Chạy** `npx vitest run && npm run lint && npx vite build`. Expected: PASS.
- [ ] **Step 4: Commit** `feat(crm): bật tắt gửi tin Zalo theo tài khoản`

---

### Task 11: Kiểm toàn bộ và review độc lập

- [ ] **Step 1: Trên commit cuối, cây sạch, chạy** `dotnet build AutomationVNI.slnx`; `dotnet test tests/Backend.Tests/Backend.Tests.csproj`; trong `CrmApp`: `npx vitest run`, `npm run lint`, `npx vite build`; các test `node --test` của tiện ích trừ Chromium. Expected: tất cả đạt. Ghi SHA và số test.
- [ ] **Step 2: Chạy thử cả đường thật với Zalo giả**: CRM thật + tiện ích thật + trang Zalo giả, một tài khoản, `Mode = On`. Gửi một tin cá nhân, một tin nhóm, tắt tab giữa chừng, xoá lịch sử. Expected: đúng §4; chụp màn hình ô soạn ở `san-sang`, `khong-co-may`, "Chưa rõ" và Cài đặt.
- [ ] **Step 3: Review độc lập** theo `AGENTS.md` mục 3: commit SHA, ràng buộc 1–10 ở §9, bảng AC dưới đây, năm mục Review Focus, đường tự động ở bảng trên. Verdict `PASS`/`FAIL` kèm `review_ref`.
- [ ] **Step 4: Review PASS rồi mới chạy cả bộ Chromium của tiện ích** (AC25). Expected: đạt như trước, cộng các test 1.17.0.

Không nằm trong kế hoạch này: đo §11 và bật cho tài khoản thật. Việc đó làm sau khi gộp, công tắc tổng ở `TestConversations`, chỉ với tài khoản và nhóm của trung tâm.

## AC → Task

| AC | Task | AC | Task | AC | Task |
|---|---|---|---|---|---|
| 1 | 5, 7 | 17 | 2 | 33 | 3 |
| 2 | 2, 9 | 18 | 3, 4, 5 | 34 | 4 |
| 3 | 2, 7, 9 | 19 | 7 | 35 | 1, 2 |
| 4 | 2 | 20 | 1, 2, 6, 9 | 36 | 4 |
| 5 | 2 | 21 | 5, 9 | 37 | 4 |
| 6 | 2 | 22 | 4 | 38 | 6, 7, rồi mục đo 1 |
| 7 | 3 | 23 | 3 | 39 | 2, 3, 5 |
| 8 | 3 | 24 | 2 | 40 | 9 |
| 9 | 2, 9 | 25 | 5, 11 | 41 | 4 |
| 10–12 | 3 | 26 | 6 | 42 | 5, 9 |
| 13 | 3, 5 | 27 | 7 | 43 | 5 |
| 14 | 5 | 28 | 2, 5, 7 | 44 | 2, 7 |
| 15 | 5, 6, 9 | 29 | 3 | 45 | 2 |
| 16 | 6, 7 | 30 | 3, 9 | 46 | 3 |
| | | 31, 32 | 1, 3 | 47 | 2 |
