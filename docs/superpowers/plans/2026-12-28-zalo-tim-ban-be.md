# Tìm bạn bè Zalo từ CRM và ảnh người gửi (tiện ích 1.19.0) – Kế hoạch triển khai

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nhân viên tìm và nhắn được người đã kết bạn Zalo mà chưa có hội thoại, hội thoại nhóm hiện ảnh người gửi, và không có gì rời trình duyệt trước khi người giữ tài khoản đồng ý.

**Architecture:** CRM giữ lựa chọn chia sẻ kèm số phiên bản cho mỗi tài khoản; mọi việc ghi dữ liệu mới kiểm lựa chọn và phiên bản dưới khoá hàng kênh. Tiện ích dùng lại lời gọi `getfriends` sẵn có, chỉ chép tên và ảnh khi trang đã được báo là đồng ý, rồi gửi một yêu cầu thay toàn bộ danh sách. Tin đầu tiên tạo hội thoại, dòng chat đồng bộ và lượt gửi trong một giao dịch, nên các cổng nhận lượt và nhận tin hiện có giữ nguyên.

**Tech Stack:** .NET 10, EF Core, PostgreSQL; React (vitest, oxlint); tiện ích Chrome MV3 (node --test, Playwright Chromium).

**Spec:** `docs/superpowers/specs/2026-12-28-zalo-tim-ban-be-design.md`. Người làm đọc cả hai. "AC n" và "BB n" bên dưới là tiêu chí ở mục 8 và bất biến ở mục 7 của spec.

## Global Constraints

- CRM mới chạy được với tiện ích 1.17.0 và 1.18.0 (AC 21); không đổi nghĩa trường đang có, chỉ thêm trường trống được.
- Không thêm loại lời gọi Zalo, không thêm hạn mức: chỉ dùng `contact-list` hiện có, 5 lần mỗi ngày.
- Tối đa 5.000 người mỗi danh sách; tên tối đa 200 ký tự; ảnh tối đa 500 ký tự và phải qua `chatAvatar(url, false)` / `ZaloPersonalProfileRules.ChatAvatar(url, false)`.
- Trường số điện thoại không được chép ở bất kỳ bước nào; tên chỉ là một số điện thoại thì để trống.
- Tên, mã Zalo, ảnh, từ khoá tìm: không nằm trong URL, nhật ký, audit hay báo cáo kỹ thuật (BB 7). Tham số action chứa chúng là lớp thường, không phải `record`.
- Tên và ảnh bạn bè không vào `chrome.storage` (cả `local` lẫn `session`). Riêng ảnh người gửi được đi cùng tin trong hàng đợi IndexedDB và trong bộ giữ tin tạm đang có.
- Không dùng 403 cho "chưa đồng ý".
- Giao diện tiếng Việt, dùng đúng câu chữ trong spec. Code và commit theo giọng "tôi – bạn"; không ghi đường dẫn máy, URL nội bộ hay mã Zalo thật vào tệp nào.
- Mỗi việc: viết test trước, thấy đỏ, sửa, thấy xanh, commit. Không push, không merge.
- Không chạy bài Chromium cùng lúc với `dotnet test`.
- Mẫu lệnh test: backend `dotnet test tests/Backend.Tests --filter "FullyQualifiedName~<Lớp>"`; tiện ích `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs`; CRM `npm --prefix CrmApp test -- --run <tệp>`.

## Review Focus

1. Từ khoá chứa `%`, `_` hoặc `\`: được tìm như chữ thường, không ra cả danh sách (Task 4).
2. Tên trên Zalo ở dạng Unicode tách dấu (NFD), nhân viên gõ dạng dựng sẵn: vẫn tìm ra (Task 4).
3. Tài khoản Zalo hoặc CRM trong trình duyệt đổi khi danh sách đang chờ gửi lại: danh sách bị bỏ, không gửi sang liên kết mới (Task 8).
4. Gõ nhanh: kết quả của từ khoá cũ về muộn không đè kết quả của từ khoá mới (Task 11).
5. Công tắc bị tắt trong lúc nhân viên đang soạn tin đầu tiên: bấm gửi thì báo rõ, chữ đã gõ còn nguyên (Task 12).

---

### Task 1: Lựa chọn chia sẻ ở CRM

**Files:**
- Create: `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/ZaloPersonalPersonModel.cs`, `ZaloPersonalPeopleShareModel.cs` (cùng thư mục)
- Create: `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application/ZaloPersonalPeopleContracts.cs`
- Create: `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure/EfZaloPersonalPeopleStore.cs`, `ZaloPersonalPeopleGate.cs` (cùng thư mục)
- Create: `src/Backend.Api/Modules/PageMessage/ZaloPersonal/Api/ZaloPersonalPeopleController.cs`
- Modify: `AppDbContext.cs`, `ZaloPersonalSendAttemptModel.cs`, `ZaloPersonalRegistration.cs`, `ZaloPersonalController.cs` (`Heartbeat`), `EfZaloPersonalStore.cs` (`DisconnectLockedAsync`), `EfZaloPersonalStore.Purge.cs` (`RequestPurgeAsync`), `ZaloPersonalAuditActions`
- Migration: `AddZaloPersonalPeople` (hai bảng mới và cột `FromPersonId`)
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalPeopleShareTests.cs`, `PeopleRig.cs` (dựng trên `SendRig`)

**Interfaces:**
- Produces:

```csharp
public enum ZaloPersonalShareChoice { Unanswered = 0, Agreed = 1, Declined = 2 }
// ZaloPersonalPeopleShares: khoá chính SocialChannelId
//   Choice, long Version, DateTime? ChangedAt, Guid? ChangedByDeviceId, DateTime? LastListGrantedAt
// ZaloPersonalPeople: Id, SocialChannelId, ZaloUserId(30), Name(200), SearchName(200), AvatarUrl(500)?, IsFriend, PhotoBlocked, UpdatedAt
//   duy nhất (SocialChannelId, ZaloUserId); cascade theo SocialChannels
// ZaloPersonalSendAttempts.FromPersonId: Guid?, KHÔNG có khoá ngoại (dòng người bị xoá thì lượt vẫn giữ mã)

public sealed record ZaloPersonalShareState(string Choice, long Version); // "chua-tra-loi" | "dong-y" | "tu-choi"
public enum ZaloPersonalPeopleStatus { Ok, NotDevice, Conflict, LicenceGone }
public sealed record ZaloPersonalShareReply(ZaloPersonalPeopleStatus Status, ZaloPersonalShareState? State);

public interface IZaloPersonalPeopleStore
{
    Task<ZaloPersonalShareState?> GetShareAsync(Guid deviceId, string zaloUserId, CancellationToken ct);
    Task<ZaloPersonalShareReply> SetShareAsync(Guid deviceId, string zaloUserId, bool agree, long? version, CancellationToken ct);
}

internal static class ZaloPersonalPeopleGate
{
    // Người gọi đã giữ khoá hàng kênh. Chưa có dòng lựa chọn: ("chua-tra-loi", 0).
    static Task<ZaloPersonalPeopleShareModel?> ShareAsync(AppDbContext db, Guid channelId, CancellationToken ct);
    static Task<bool> AcceptsAsync(AppDbContext db, Guid channelId, long version, CancellationToken ct); // Agreed và đúng phiên bản
    static Task ResetAsync(AppDbContext db, Guid channelId, CancellationToken ct); // xoá người, về Unanswered, Version + 1, cột khác trống
}
```

- HTTP: `POST heartbeat` trả thêm `people: { choice, version }`. `PUT people/share` thân `{ zaloUserId, choice: "dong-y" | "tu-choi", version }` → 200 `{ choice, version }`; lệch phiên bản khi bật → 409 `LECH_PHIEN_BAN`, `data = { choice, version }`; không đúng máy/tài khoản → 403 như các đường máy khác; `choice` lạ hoặc bật mà thiếu `version` → 400.

Quy tắc `SetShareAsync` (giao dịch, khoá hàng kênh, xác thực lại máy sau khi khoá):
- Bật: phiên bản phải khớp, không thì `Conflict`. Đang `Agreed` thì trả nguyên trạng, không tăng. Còn lại: `Agreed`, `Version + 1`, audit `PeopleShareOn`.
- Tắt: luôn `Declined`, luôn `Version + 1`, xoá mọi dòng `ZaloPersonalPeople` của kênh; audit `PeopleShareOff` chỉ khi trước đó không phải `Declined`.
- Audit ghi mã kênh và mã máy; người thực hiện là người đã ghép máy đó (theo cách `RevokeDevice` đang lấy dữ liệu của máy), không có dữ liệu bạn bè.
- `ResetAsync` gọi trong `DisconnectLockedAsync` và gọi lại vô điều kiện ở đầu `RequestPurgeAsync` sau bước ngắt. Kênh chưa từng có dòng lựa chọn thì không tạo dòng.

- [ ] **Step 1: Viết test đỏ** (`ZaloPersonalPeopleShareTests`), mỗi test một điều:
  - `Heartbeat_reports_unanswered_then_choice`: chưa có dòng → `("chua-tra-loi", 0)`; sau bật → `("dong-y", 1)`; thân cũ của 1.17.0 (không trường mới) vẫn 200 và `active = true` (AC 21).
  - `Enable_needs_current_version`: bật ở phiên bản 0 → 1; bật lại bằng 0 → Conflict kèm `("dong-y", 1)`.
  - `Lost_enable_cannot_undo_newer_disable` (AC 6b): A bật (0→1), B tắt (→2), A gửi lại bật bằng 0 → Conflict, vẫn `tu-choi`.
  - `Late_enable_loses_to_disable_from_declined` (AC 6c): đang `tu-choi` phiên bản v; tắt lần nữa → v+1; bật bằng v → Conflict.
  - `Disable_deletes_only_that_account` (AC 6): hai kênh có người; tắt một → kênh kia và mọi hội thoại còn nguyên; đúng 1 dòng audit, tắt lần hai không thêm audit.
  - `Disconnect_and_purges_reset_choice` (AC 17): theo từng dòng bảng 4.5: thu hồi máy cuối → còn người; ngắt kênh, hai loại xoá → 0 người, `chua-tra-loi`, phiên bản tăng, các cột khác trống; xoá trên kênh đã ngắt từ trước mà còn người (chèn tay) → vẫn sạch.
  - `Share_endpoint_rejects_wrong_caller` (AC 18, qua HTTP, cùng cách `SendApp.cs`): không thẻ, thẻ nhân viên, máy đã thu hồi → 401/403, không đổi gì.
- [ ] **Step 2: Chạy, thấy đỏ.** `--filter "FullyQualifiedName~ZaloPersonalPeopleShareTests"`
- [ ] **Step 3: Viết mã theo Interfaces và quy tắc trên, tạo migration.** Migration chỉ thêm bảng và cột, không sửa dữ liệu cũ.
- [ ] **Step 4: Chạy lại, thấy xanh; chạy thêm** `~ZaloPersonal`.
- [ ] **Step 5: Commit** `feat(zalo): CRM giữ lựa chọn đưa bạn bè lên CRM theo tài khoản`

### Task 2: Nhận danh sách bạn bè

**Files:**
- Modify: `ZaloPersonalPeopleContracts.cs`, `EfZaloPersonalPeopleStore.cs`, `ZaloPersonalPeopleController.cs`
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalPeopleListTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:

```csharp
public sealed class ZaloPersonalFriendRow { public string? Id { get; init; } public string? Name { get; init; } public string? Avatar { get; init; } }
public sealed record ZaloPersonalFriendsReply(ZaloPersonalPeopleStatus Status, int Count, ZaloPersonalShareState? State);
Task<ZaloPersonalFriendsReply> ReplaceFriendsAsync(Guid deviceId, string zaloUserId, long version, Guid nonce,
    IReadOnlyList<ZaloPersonalFriendRow> people, CancellationToken ct);
```

- HTTP `PUT people/friends`, thân `{ zaloUserId, version, nonce, people: [{ id, name, avatar }] }`, giới hạn thân 8 MB. 200 `{ count }`; 409 `CHUA_DONG_Y` kèm `data = { choice, version }`; 410 `GIAY_PHEP_HET` khi không thấy nonce đúng kênh, đúng máy, loại `contact-list`; 400 khi quá 5.000 dòng, mã không phải 1–30 chữ số, mã trùng, tên quá 200.

Trình tự trong một giao dịch: khoá kênh → xác thực lại máy → `AcceptsAsync` → tra nonce → so `GrantedAt` với `LastListGrantedAt`: cũ hơn hoặc bằng thì trả 200 với số bạn hiện có, không ghi. Mới hơn thì:
1. Người trong danh sách: thêm hoặc cập nhật tên, `SearchName`, ảnh (ảnh không hợp lệ → trống, kể cả khi trước đó có), `IsFriend = true`, `PhotoBlocked = false`.
2. Ai đang `IsFriend` mà vắng: `IsFriend = false`, `Name`, `SearchName` và `AvatarUrl` trống, `PhotoBlocked = true`. Người chưa từng là bạn (chỉ có ảnh từ tin nhóm) thì giữ nguyên.
3. Hội thoại `zalo-direct:<mã>` của kênh đang chưa có `ParticipantAvatarUrl`: điền ảnh. Không đụng bảng khách và định danh khách.
4. `LastListGrantedAt = GrantedAt`.

`SearchName` = `VietnameseTextHelper.StripDiacritics(name)` rồi gộp khoảng trắng. Đặt trong một hàm `ZaloPersonalPeopleRules.SearchText(string?)` để Task 4 dùng cùng hàm. Tên được cắt khoảng trắng; tên mà **toàn chuỗi** chỉ gồm chữ số, khoảng trắng và dấu `+ . - ( )`, có ít nhất 7 chữ số, thì lưu trống (lớp chặn thứ hai sau tiện ích, cùng quy tắc với `personName` ở Task 7). Không dùng `ClassifyPhone`: hàm đó coi mọi chữ `x` là dấu che nên sẽ xoá tên "Xuân".

- [ ] **Step 1: Viết test đỏ:**
  - `Not_agreed_is_409_and_writes_nothing` (AC 2): chưa trả lời, từ chối, và sai phiên bản sau tắt-bật (AC 4: đọc ở phiên bản 1, hiện là 3) → Conflict, 0 dòng.
  - `Agreed_list_is_stored` (AC 3): 2 bạn → đủ tên, ảnh, `SearchName`; tên "0912 345 678" lưu trống; "Xuân", "Alex", "Lan 0912345678" giữ nguyên; thân có trường `phoneNumber` thừa → giá trị đó không có ở cột nào.
  - `Older_licence_never_wins` (AC 7): danh sách cấp phép sau tới trước; danh sách cũ tới sau → 200, không đổi; gửi lại đúng danh sách mới → 200 cùng `count`, `UpdatedAt` không đổi.
  - `Every_list_replaces_all` (AC 8): lần 1 P, Q; lần 2 chỉ Q → P trống cả `Name`, `SearchName`, `AvatarUrl` và có `PhotoBlocked`; lần 3 rỗng → không còn bạn; lần sau có lại P → hết `PhotoBlocked`, ảnh theo danh sách.
  - `Licence_must_match_device_channel_kind`: nonce của máy khác, kênh khác, loại `group-list`, nonce lạ → LicenceGone, không ghi.
  - `Fills_only_missing_direct_avatars`: hội thoại chưa ảnh → có; đã có ảnh → giữ; nhóm và khách hàng không đổi.
  - `Five_thousand_ok_five_thousand_one_rejected` (AC 8b, HTTP): 5.000 người tên 200 chữ có dấu, ảnh 500 ký tự → 200; 5.001 → 400.
  - `Concurrent_disable_wins` : chạy đua `ReplaceFriendsAsync` với tắt bằng `RaceAsync` → dù thứ tự nào, sau cùng 0 dòng.
  - `Friends_endpoint_rejects_wrong_caller` (AC 18).
- [ ] **Step 2: Chạy, thấy đỏ. Step 3: Viết mã. Step 4: Chạy, thấy xanh.** Ghi 5.000 người bằng một câu lệnh theo lô (`unnest`), không lưu từng dòng.
- [ ] **Step 5: Commit** `feat(zalo): CRM nhận danh sách bạn bè theo giấy phép đã cấp`

### Task 3: Ảnh người gửi trong nhóm

**Files:**
- Modify: `ZaloPersonalContracts.cs` (`ZaloPersonalIncomingMessage`), `EfZaloPersonalStore.cs` (`ReceiveMessagesAsync`), `ZaloPersonalPeopleGate.cs`, `EfPageConversationReadStore.cs` (`GetAsync`)
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalSenderPhotoTests.cs`

**Interfaces:**
- Consumes: Task 1, 2.
- Produces: hai trường trống được ở cuối tin nhận vào: `string? SenderAvatar`, `long? PeopleVersion` (JSON `senderAvatar`, `peopleVersion`). `ZaloPersonalPeopleGate.StorePhotosAsync(AppDbContext db, Guid deviceId, string zaloUserId, Guid channelId, IReadOnlyList<(string SenderId, string Url, long Version, long SentAt)> photos, DateTime now, CancellationToken ct)`.

Cách làm: sau vòng nhận tin, gom ảnh của các tin nhóm hợp lệ, thuộc chat đang nhận, không phải của mình, mã người gửi là 1–30 chữ số, ảnh qua `ChatAvatar`, kết quả `accepted` hoặc `duplicate` (không tính tin bị mốc xoá chặn); mỗi người lấy ảnh của tin mới nhất. Mở giao dịch riêng: khoá kênh, xác thực lại máy, kiểm `AcceptsAsync`, bỏ người `PhotoBlocked`, thêm hoặc cập nhật `AvatarUrl` (người mới: `IsFriend = false`, tên trống). Ảnh không đạt thì chỉ bỏ ảnh đó, kết quả từng tin không đổi. Tin đã lưu trước đó nên ảnh sai không bao giờ làm mất tin hay làm cả lô bị gửi lại. Không có ảnh nào thì không mở giao dịch.

`GetAsync`: với nhóm của kênh `ZaloPersonal`, ảnh lấy từ `ZaloPersonalPeople` theo mã người gửi của chính kênh đó. Zalo OA giữ nguyên bảng cũ.

- [ ] **Step 1: Viết test đỏ:**
  - `Photo_shows_on_old_and_new_bubbles` (AC 16): tin cũ không ảnh, tin mới có ảnh → cả hai `SenderAvatarUrl` có ảnh; nhóm Zalo OA trả như trước.
  - `Message_kept_photo_dropped` (AC 2, 4, 6d): chưa đồng ý, sai phiên bản, đã tắt → tin `accepted`, 0 dòng người.
  - `Hidden_person_photo_never_returns` (AC 8a): B được cấp phép; A nhận tin nhóm có ảnh P; danh sách của B không có P; A gửi tin → tin lưu, không ảnh ở bong bóng nào; danh sách mới hơn có P → ảnh theo danh sách, tin nhóm sau đó cập nhật được ảnh.
  - `Bad_photo_is_ignored`: miền lạ, ảnh nhóm, quá 500 ký tự, tin 1-1, tin của mình, `type = recall`, mã người gửi 31 ký tự hoặc có chữ → không ghi, vẫn trả `accepted`; gửi lại đúng lô đó → `duplicate`, không lỗi.
  - `Same_person_other_account_not_mixed`: cùng mã người ở hai kênh → mỗi kênh ảnh riêng.
- [ ] **Step 2–4: đỏ, viết mã, xanh**; chạy thêm `~ZaloPersonal` và các test của `EfPageConversationReadStore`.
- [ ] **Step 5: Commit** `feat(zalo): hiện ảnh người gửi trong nhóm Zalo cá nhân`

### Task 4: Tìm bạn bè

**Files:**
- Modify: `ZaloPersonalPeopleContracts.cs`, `EfZaloPersonalPeopleStore.cs`, `ZaloPersonalPeopleController.cs`
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalPeopleSearchTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed record ZaloPersonalPersonRow(Guid PersonId, string Name, string? AvatarUrl, Guid ChannelId, string AccountName, Guid? ConversationId);
public sealed record ZaloPersonalPeoplePage(IReadOnlyList<ZaloPersonalPersonRow> Items, bool More);
Task<ZaloPersonalPeoplePage> SearchAsync(string query, Guid? channelId, CancellationToken ct);
```

- HTTP `POST people/search`, `[Authorize(Roles = "Admin,ContentManager,Reviewer")]`, thân `{ q, channelId? }`; `q` sau khi cắt khoảng trắng dài 2–100, không thì 400. Không trả mã Zalo.

Lọc: `IsFriend`, kênh `ZaloPersonal` đang hoạt động và chưa xoá, lựa chọn `Agreed`, `SearchName` chứa `SearchText(q)` đã thoát `%`, `_`, `\`. Sắp theo `SearchName` rồi `Id`; lấy 21 để biết còn nữa. `ConversationId` là hội thoại `zalo-direct:<mã>` chưa xoá của cùng kênh.

- [ ] **Step 1: Viết test đỏ:**
  - `Finds_without_accents_before_and_after_conversation` (AC 9): "nguyen" và "NGUYỄN" ra "Nguyễn A" đúng một dòng, `ConversationId` null rồi có giá trị; tên lưu dạng NFD vẫn ra.
  - `Channel_filter_and_cap` (AC 9): kênh khác → 0 dòng; 21 người khớp → 20 dòng, `More = true`; 20 người → `More = false`.
  - `Wildcards_are_literal`: `"%%"`, `"__"`, `"\\\\"` → 0 dòng khi không tên nào chứa.
  - `Never_lists_non_friends`: người đã bị bỏ, người chỉ có ảnh từ nhóm, kênh đã ngắt → 0 dòng.
  - `Search_endpoint_rejects_wrong_caller` (AC 18): không đăng nhập, vai trò khác, thẻ máy → 401/403.
  - `Nothing_sensitive_is_logged` (AC 19): thu nhật ký (cách `ZaloPersonalSendHttpTests` đang làm) khi gọi mọi đường `people/*` thành công, 400, 409, 410 → không có tên, mã, ảnh, từ khoá mẫu.
- [ ] **Step 2–4: đỏ, viết mã, xanh. Step 5: Commit** `feat(zalo): tìm bạn bè Zalo trong CRM`

### Task 5: Gửi tin đầu tiên cho một người bạn

**Files:**
- Modify: `ZaloPersonalSendContracts.cs`, `EfZaloPersonalSendStore.cs`, `ZaloPersonalSendController.cs`, `EfZaloPersonalStore.cs` (tách câu `INSERT … ON CONFLICT` tạo hội thoại 1-1 thành hàm dùng chung nếu cần)
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalSendPeopleTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed record ZaloPersonalPersonView(Guid? ConversationId, string Name, string? AvatarUrl, ZaloPersonalSendView View);
public sealed record ZaloPersonalPersonReply(string? Error, Guid? ConversationId, ZaloPersonalSendView? View);
Task<ZaloPersonalPersonView?> GetPersonViewAsync(Guid personId, CancellationToken ct);
Task<ZaloPersonalPersonReply?> CreateForPersonAsync(Guid personId, Guid requestId, string? text, Guid staffId, CancellationToken ct);
// InsertAsync nhận thêm Guid? fromPersonId
```

- HTTP: `GET send/people/{personId:guid}` → 200 `{ conversationId, name, avatarUrl, view }` hoặc 404. `POST send/people/{personId:guid}` thân `{ requestId, text }` (lớp `SendRequest`), giới hạn 16 KB → 200 `{ conversationId, view }`; từ chối → 409 cùng dạng `Refused` hiện có; 404 khi không gửi được cho người này.

Thứ tự trong `CreateForPersonAsync` đúng spec 6.5:
0. Tìm kênh: từ dòng người; dòng người đã bị xoá (tắt công tắc) thì từ lượt có cùng `requestId` và `FromPersonId`; không có cả hai → null.
1. Trong `InChannelAsync`: có lượt cùng `requestId` trong kênh → đúng `staffId` và `FromPersonId == personId` thì trả lượt cũ và hội thoại của nó, không thì `da-xu-ly`.
2. Đọc lại người dưới khoá: `IsFriend`, kênh còn hoạt động, không có việc xoá đang chạy; không thì null.
3. Hội thoại đã có thì khoá hàng đó. `ModeAsync` (bỏ điều kiện chat đã đồng bộ, vì là bạn) → nội dung (`Clean`) → không có lượt mở. Chưa có hội thoại thì `Target.ConversationId = Guid.Empty`: không có lượt nào, và chế độ `TestConversations` từ chối `chua-bat`.
4. Ghi: hội thoại nếu chưa có (`INSERT … ON CONFLICT … DO NOTHING` như câu ở `SyncEmptyConversationsAsync`, giữ nguyên điều kiện của chỉ mục duy nhất, chạy trong giao dịch đang mở; rồi đọc lại và khoá; tên là tên người, trống thì mã, như đường nhận tin; ảnh từ dòng người), dòng chat đồng bộ nếu chưa có (`SelectedAt = Now`, tên, ảnh), rồi `InsertAsync(..., fromPersonId: personId)`. Không tạo khách, không chia người.
   Đường nhận tin cũng khoá hàng kênh trước, rồi kiểm dòng chat, rồi mới khoá hội thoại (`PageMessageIngestor.IngestCoreAsync`), nên hai bên xếp hàng và cùng thứ tự khoá: kênh trước, hội thoại sau. `ReceiveMessagesAsync` lọc theo danh sách chat chụp từ trước khoá đó; giữ nguyên cách này.

- [ ] **Step 1: Viết test đỏ:**
  - `Viewing_writes_nothing` (AC 10); `Refusals_write_nothing` (AC 10): tạm dừng, chưa bật, không có máy, hết hạn mức, nội dung trống hoặc quá 2.000 → đúng lý do, 0 hội thoại, 0 dòng chat, 0 lượt.
  - `First_message_creates_all_and_device_can_claim`: 1 hội thoại chưa ai phụ trách, 0 khách, 1 dòng chat, 1 lượt có `FromPersonId`; máy nhận được lượt đúng mã người.
  - `Same_request_returns_same_attempt` (AC 11, 13): gửi lại `requestId` → cùng lượt, cùng hội thoại; vẫn vậy sau khi người đó hết là bạn và sau khi công tắc tắt; nhân viên khác hoặc người khác cùng `requestId` → `da-xu-ly`.
  - `Not_a_friend_is_404` (AC 13): hết là bạn, kênh ngắt, đang xoá, mã lạ → null, không ghi.
  - `Two_staff_race_makes_one` (AC 12) bằng `RaceAsync`: 1 hội thoại, 1 lượt; người thứ hai `dang-co-tin`.
  - `Incoming_message_race_makes_one_conversation` (BB 6), hai thứ tự, kiểm kết quả từng tin: `ReceiveMessagesAsync` đã chụp danh sách chat trước khi có dòng chat → `not-selected` như hiện nay (tiện ích thử lại), rồi gửi tạo 1 hội thoại; gửi trước rồi mới nhận → tin được nhận vào đúng hội thoại đó. Chạy đua bằng `RaceAsync` → luôn 1 hội thoại, không khoá chéo.
  - `Result_and_echo_any_order` (AC 14): kết quả trước rồi tin quay về, và ngược lại → 1 hội thoại, 1 dòng tin đúng mã; khách trả lời → được nhận, chưa đọc tăng, người gửi phụ trách. (Phần máy B ghi đè danh sách ở Task 6.)
  - `Test_mode_refuses_new_people`: `TestConversations` → `chua-bat`.
  - `People_send_endpoints_reject_wrong_caller` (AC 18) và nhật ký không có tên, chữ mẫu (AC 19).
- [ ] **Step 2–4: đỏ, viết mã, xanh**; chạy thêm `~ZaloPersonalSend`. **Step 5: Commit** `feat(zalo): gửi tin đầu tiên cho bạn bè Zalo từ CRM`

### Task 6: Hội thoại thiếu dòng chat, và giữ chat mới

**Files:**
- Modify: `EfZaloPersonalSendStore.cs` (`ModeAsync`, `CreateAsync`, `ResendAsync`), `EfZaloPersonalStore.cs` (`ReplaceChatsAsync`)
- Test: thêm vào `ZaloPersonalSendPeopleTests.cs`

**Interfaces:**
- Produces: `private Task<Guid?> FriendToAdmitAsync(Target target, CancellationToken ct)`: chat 1-1, chưa có dòng đồng bộ, người đó đang `IsFriend` → mã người; còn lại null. `private Task AdmitAsync(Target target, Guid personId, CancellationToken ct)`: ghi lại dòng chat. Task 5 dùng chung `AdmitAsync`.

Quy tắc: `ModeAsync` chỉ trả `khong-gui-duoc` khi chat chưa đồng bộ **và** `FriendToAdmitAsync` là null; khoá 10 phút sau khi Zalo từ chối giữ nguyên. Lúc tạo lượt chữ, ảnh, gửi lại: mọi kiểm tra xong mới `AdmitAsync` và đặt `FromPersonId`. Từ chối thì không ghi dòng chat.

`ReplaceChatsAsync`: dòng 1-1 vắng trong danh sách mới được giữ khi hội thoại `zalo-direct:<ThreadId>` của kênh có lượt `FromPersonId != null` và (`IsOpen` hoặc `CreatedAt >= now - 24 giờ`).

- [ ] **Step 1: Viết test đỏ:**
  - `Other_device_sync_keeps_new_chat` (AC 14): máy B ghi đè giữa chừng, ở cả hai thứ tự kết quả/tin quay về → chat còn, khách trả lời được nhận.
  - `Kept_only_24_hours_and_only_for_people_attempts` (AC 15): sau 24 giờ và không còn lượt mở → bị bỏ; quá 24 giờ mà lượt còn mở → giữ; chat thường có lượt vừa huỷ → bị bỏ.
  - `Friend_conversation_without_chat_row_sends_again` (AC 15b): `GetViewAsync` và `GetPersonViewAsync` sẵn sàng; gửi chữ → có dòng chat, `FromPersonId`, máy nhận được. Không còn là bạn → `khong-gui-duoc`, không ghi dòng chat.
  - `Resend_readmits_text_and_image` (AC 15c): chữ và ảnh; ảnh với máy 1.17.0 → `ban-cu-anh`, 0 dòng chat mới, lượt cũ còn mở.
  - `Group_without_chat_row_still_refused`.
- [ ] **Step 2–4: đỏ, viết mã, xanh**; chạy toàn bộ `~ZaloPersonal`. **Step 5: Commit** `feat(zalo): giữ chat mới và gửi lại được cho bạn bè thiếu dòng chat`

### Task 7: Trang Zalo đọc tên, ảnh khi đã đồng ý

**Files:**
- Modify: `extensions/zalo/core.js`, `hook.js`, `bridge.js`
- Test: `extensions/zalo/test/core.test.mjs`, `hook.test.mjs`

**Interfaces:**
- Produces trong `core.js`:
  - `PEOPLE_MAX = 5000`
  - `personName(value)`: gộp khoảng trắng, cắt 200, `toWellFormed`; toàn `+ . - ( )`, khoảng trắng và ≥ 7 chữ số → `''`.
  - `readFriendPeople(payload)` → `null` khi 0 dòng hoặc không dòng nào đọc được; còn lại `[{ id, name, avatar }]`, đúng tên trường của `PUT people/friends` nên không phải đổi tên ở bước nào (`avatar` là địa chỉ hợp lệ hoặc `''`), không trùng mã, bỏ `isFr === 0`. Tên: `displayName`, trống thì `zaloName`.
  - `validShare(value)` → `{ uid, version }` hoặc null.
  - `withSenderPhotos(messages, { share, uid, hidden, photoOf })` → bản sao; thêm `senderAvatar`, `peopleVersion` cho tin nhóm không phải của mình, khi `share.uid === uid`, `hidden` đã biết, nhóm không ẩn, người gửi không ẩn, và có ảnh.
  - `pickMessage` chép thêm `senderAvatar` (qua `chatAvatar(…, false)`) và `peopleVersion` (số nguyên ≥ 0), chỉ khi có đủ cả hai và là tin nhóm.
- Lệnh vào trang: `{ kind: 'people-share', uid, version }`, `version: null` là ngừng. Bridge chuyển từ tin `{ type: 'people-share', uid, version, docId }` của phần nền, trả `{ ok, docId }`; sai `docId` thì từ chối.
- Kết quả `contact-list` thêm `banBe.nguoi` (tối đa 5.000 dòng), `banBe.phienBan`, `banBe.cat` (Zalo trả nhiều hơn 5.000), chỉ khi `share` đang có hiệu lực lúc **đọc** kết quả. Trang và bridge đều dựng lại từng dòng đúng ba trường.

`share` ở trang mặc định null và về null khi đổi tài khoản, nên trang vừa tải không kèm gì tới khi phần nền báo. `recent` giữ tin không có ảnh; ảnh được gắn lúc phát và lúc phát lại (`replayRecent`), và cho cả kết quả `group-history`. Ảnh lấy từ `photoBook` khi `photoOwner` là tài khoản hiện tại. Lọc chat ẩn dùng đúng tập `hidden` mà `banBe.ds` đang dùng. Tin của chat ẩn vẫn đi từ trang sang phần nền và bị lọc ở đó như 1.17.0, chỉ là không bao giờ kèm ảnh; việc này không đổi luồng tin đang có.

- [ ] **Step 1: Viết test đỏ:**
  - core: `personName` với "0912 345 678", "+84 912-345-678", "Lan 0912345678" (giữ), tên 300 chữ; `readFriendPeople` với 0 dòng, mọi dòng hỏng, một dòng hỏng, trùng mã, ảnh miền lạ, dòng có `phoneNumber` (kết quả không chứa số đó); `withSenderPhotos` với từng điều kiện tắt; `pickMessage` với tin 1-1, thiếu phiên bản, ảnh miền lạ.
  - hook (AC 1, 3, 5, 8): chưa có lệnh `people-share` → sự kiện tin và kết quả không có tên, ảnh; có lệnh → có, bỏ người ẩn; người ẩn nhắn trong nhóm không ẩn → không ảnh; mọi người ẩn → `nguoi: []`; Zalo trả 0 dòng → không có `nguoi`; lệnh `version: null` tới giữa lúc đang hỏi → kết quả không có `nguoi`; đổi tài khoản → về null; 5.001 dòng → 5.000 và `cat: true`; phát lại có ảnh theo phiên bản hiện hành.
- [ ] **Step 2–4: đỏ, viết mã, xanh. Step 5: Commit** `feat(zalo-ext): trang Zalo đọc tên và ảnh bạn bè khi đã đồng ý`

### Task 8: Phần nền giữ lựa chọn và gửi danh sách

**Files:**
- Modify: `extensions/zalo/background.js`, `core.js` (hàm thuần cho trạng thái), `test/world.mjs` (CRM giả: `heartbeat.people`, `PUT people/share`, `PUT people/friends` theo đúng quy tắc Task 1–2, cờ `crm.people = { enabled, delay, fail }`)
- Test: `core.test.mjs`, `chromium.test.mjs` (nhóm bài tên bắt đầu bằng `1.19`)

**Interfaces:**
- `chrome.storage.local`:
  - `peopleShare: { uid, link, choice, version }` – giá trị CRM báo gần nhất.
  - `peopleOff: { [crmOrigin + ' ' + uid]: at }` – các lần tắt đang chờ CRM xác nhận, mỗi cặp CRM và tài khoản một mục; nằm trong `keep` của `disconnect`. Chỉ xoá đúng mục vừa được xác nhận.
  - `peopleSent: { uid, at, count, cut, error }` – chỉ số đếm, giờ, mã lỗi.
  - `peopleWait: { link, uid, version, nonce, at }` – đang có một lần đọc danh sách chưa tới CRM.
- Trong `core.js`: `activeShare({ peopleShare, peopleOff, uid, link, crmOrigin })` → `version` khi đúng tài khoản, đúng liên kết, `dong-y` và không có mục `peopleOff` của cặp đó, còn lại `null`; `nextShare(current, { uid, link, choice, version })` → trạng thái mới, hoặc `current` khi cùng liên kết mà phiên bản nhỏ hơn; `fitPhoto(row, version, maxBytes)` → bản sao bỏ `senderAvatar`, `peopleVersion` khi khác phiên bản, hoặc khi `utf8Size([row]) >= maxBytes`; không có ảnh thì trả nguyên dòng.
- Tin nội bộ từ bảng bên: `{ type: 'people-share', uid, on, version }` → `{ ok, reason? }`, `reason`: `da-doi` | `loi-crm` | `chua-ghep`.
- `publicState().people`: `null` khi CRM chưa báo (bản cũ), còn lại `{ choice, version, pendingOff, count, at, cut, error, sending }`.

Quy tắc:
- Nhịp báo sống trả `people` → lưu; đổi so với trước thì báo trang ngay. **Mọi** phản hồi có lựa chọn (nhịp báo sống, 200 và 409 của `people/share`, 409 của `people/friends`) đều đi qua một hàm `noteShare(state0, value)`: trong `locked()`, bỏ khi liên kết đã đổi, rồi áp `nextShare`. Khi lần áp đó đưa máy này sang một phiên bản `dong-y` mà nó chưa từng ghi nhận, dù bật ở máy này hay máy khác, thì cùng lần ghi đặt `contactPart(state, { asked: true, retryAt: 0 })`: CRM chỉ cấp giấy phép cho máy chính, nên máy chính phải tự xin. Mỗi phiên bản chỉ đặt một lần. Nội dung 409 lấy từ `callCrm(...).raw`.
- `pushShare(tabId)` gửi `activeShare` cho trang: khi trang báo tài khoản, khi lựa chọn đổi, và ngay trước `prepare` của `contact-list`.
- **Bật:** `PUT people/share` với phiên bản đang hiện. 200 → `noteShare`, báo trang. 409 → lưu giá trị mới, trả `da-doi`, không tự thử lại.
- **Tắt:** ghi `peopleOff` và bỏ danh sách đang giữ **trước**, báo trang `version: null`, rồi mới gọi CRM. Lỗi mạng thì giữ `peopleOff`, thử lại ở mỗi `tick`, trước khi làm việc khác với CRM. 200 → trong **một lần ghi**: lưu lựa chọn `tu-choi` và phiên bản CRM trả về, xoá mục `peopleOff` đó, `peopleSent`, `peopleWait`; nhờ vậy không có lúc nào `activeShare` quay lại phiên bản đồng ý cũ. Bấm bật khi `peopleOff` còn → từ chối `loi-crm`.
- **Mất liên kết:** hàm `endShare(token)` chạy đồng bộ: ghi mã máy vừa mất hiệu lực vào biến bộ nhớ `endedToken`, bỏ `held`, rồi báo `version: null` cho mọi trang Zalo đang mở. `pushShare` và chỗ gửi danh sách coi `state.deviceToken === endedToken` là chưa đồng ý, nên sự kiện tài khoản tới giữa chừng không bật lại được. Gọi ở hai nơi: đầu `disconnect`, trước lần chờ mạng đầu tiên (chỉ có `load()` để lấy mã máy đứng trước); và nhánh `reauth` của `applyResponseState`, là đường duy nhất xoá mã máy khi CRM trả 401. Trang giữ nguyên lựa chọn khi mã Zalo không đổi nên phải báo cả hai trường hợp.
- `disconnect`: có mục `peopleOff` của liên kết này thì gửi một lần (5 giây) trước khi xoá mã máy; hỏng thì giữ để gửi khi ghép lại đúng tài khoản và CRM đó.
- **Dấu phục hồi:** lúc lượt `contact-list` chuyển sang `sending` mà `activeShare` khác null thì ghi `peopleWait` trong đúng lần ghi đó. `finalizeRun` xoá dấu này khi lượt không mang về danh sách (Zalo lỗi, 0 dòng, không phát), và nhánh `releaseRun` ngay sau khi ghi `sending` (tab hoặc tài liệu vừa đổi, chưa phát) cũng xoá trong cùng lần ghi; các lỗi ấy theo lịch đang có.
- **Gửi danh sách:** kết quả `contact-list` có `nguoi` và `phienBan === activeShare` → giữ `held` trong biến bộ nhớ `{ link, uid, version, nonce, people, cut }` (`people` là `banBe.nguoi`, `cut` là `banBe.cat`), gửi ngay. Lọc thêm người thuộc danh sách ẩn mới nhất mà phần nền biết. Lỗi tạm: thử lại 3 lần, cách 5, 15, 45 giây. Trước mỗi lần, liên kết, tài khoản và phiên bản phải còn đúng như lúc giữ; khác thì bỏ. 200 → `peopleSent`, xoá `peopleWait`. 409 → lưu lựa chọn, bỏ. 400, 410, hết 3 lần → `error: 'chua-gui-duoc'`, bỏ, và `save(contactPart(state, { asked: true, retryAt: now + 1 giờ }))` trong `locked()`.
- Phần nền khởi động mà có `peopleWait` nhưng không có `held` → cùng xử lý như hết 3 lần, mốc là `peopleWait.at + 1 giờ`; `wakeRun()` vẫn kết thúc nonce cũ là `unknown`, lần đọc lại xin giấy phép mới. `peopleWait` khác liên kết, tài khoản hoặc phiên bản hiện tại thì chỉ xoá. CRM từ chối vì hết lượt trong ngày thì đi theo đường `het-han-ngay` đang có.
- `sendQueue`: áp `fitPhoto` cho `due` **trước** `makeBatches`, để ảnh không làm tin vượt giới hạn rồi bị tính là tin bỏ; kiểm lại phiên bản lần nữa lúc `pickMessage` ngay trước `callCrm`. `messageId`, `type`, `uid` không đổi nên việc xác nhận và xoá dòng như cũ. `recordHistoryPage` và `onMessages` không đổi.
- Nhật ký `console` và báo cáo kỹ thuật chỉ thêm số đếm: số người có tên, số có ảnh, lựa chọn, đang chờ tắt, mã lỗi.

- [ ] **Step 1: Viết test đỏ** (Node cho hàm thuần; Chromium cho luồng). Node: `fitPhoto` rồi `makeBatches` với một tin ngắn hơn giới hạn 20 byte khi chưa có ảnh → vẫn có 1 lô, không ảnh, với cả phiên bản đúng và phiên bản cũ; `nextShare`, `activeShare` theo từng điều kiện. Bài Chromium:
  - AC 1: chưa trả lời, có tin nhóm và danh sách → soi mọi sự kiện trang và mọi yêu cầu tới CRM: không có tên, ảnh mẫu; tin vẫn tới CRM.
  - AC 3: đồng ý → thân `PUT people/friends` thật có `id`, `name`, `avatar` đủ cho từng người; số điện thoại mẫu không có ở cả hai biên.
  - AC 4, 6d: phiên bản đổi ở máy khác khi tin có ảnh đang trong hàng đợi → tin tới CRM không có ảnh cũ; sau nhịp kế tiếp trang ngừng kèm ảnh.
  - AC 5: người ẩn nhắn trong nhóm thường.
  - AC 6: tắt khi CRM không trả lời, dừng service worker, chạy lại, CRM trả lời → không có dữ liệu mới nào trong lúc chờ, rồi đúng một trạng thái `tu-choi`.
  - AC 8b: 5.001 bạn cùng lúc có tin đang chờ → CRM nhận 5.000, tin không mất, `cut = true`.
  - Phản hồi bật bị giữ lại, tắt xong rồi mới trả; có tin nhóm ngay sau đó, trước nhịp kế tiếp → không ảnh, lựa chọn vẫn `tu-choi`.
  - A tắt khi mất mạng rồi ngắt; ghép B, tắt B; dừng service worker; ghép lại A → CRM nhận lệnh tắt của A, danh sách của A bị xoá.
  - Giữ nguyên tab Zalo rồi có tin nhóm → sự kiện trang không có ảnh, trong ba trường hợp: bấm Ngắt; CRM thu hồi máy (401); bấm Ngắt mà lời gọi bàn giao đang treo và trang báo lại tài khoản.
  - AC 8c, hai mốc: dừng service worker **sau `fire`, trước `finalizeRun`**, và sau `finalizeRun` trước khi CRM nhận → có đúng một lần đọc lại, không hỏi lại trước 1 giờ (chỉnh đồng hồ bằng cách ghi `retryAt` như các bài đang có), `chrome.storage` không chứa tên, ảnh mẫu.
  - AC 20: đồng ý, tắt bật nhiều lần, dừng service worker → mỗi nonce đã cấp có nhiều nhất một lần `getfriends` (CRM giả ghi nonce, trang giả ghi nonce của từng `fire`), và tổng trong ngày ≤ 5. Trang giả gắn từng yêu cầu HTTP `getfriends` nhận được với nonce đang phát: mỗi nonce có 0 hoặc 1 yêu cầu. Ép tới lần xin thứ sáu → CRM từ chối, không có yêu cầu nào, công tắc báo hết lượt.
  - Tài liệu của tab đổi sau khi có giấy phép, trước `fire` → không còn `peopleWait`, hẹn lại sau một phút như cũ.
  - Hai máy: máy chính vừa đọc danh sách chỉ có mã, máy phụ bấm đồng ý → sau nhịp báo sống của máy chính, máy chính xin giấy phép và CRM nhận danh sách trong ngày; nhịp sau cùng phiên bản không xin thêm.
  - Đổi liên kết khi danh sách đang chờ gửi lại → CRM mới không nhận gì.
  - CRM bản cũ (nhịp báo sống không có `people`) → không có yêu cầu `people/*`, `publicState().people === null`.
- [ ] **Step 2–4: đỏ, viết mã, xanh.** Chạy từng bài Chromium theo tên bằng trình chạy có giới hạn RAM. **Step 5: Commit** `feat(zalo-ext): giữ lựa chọn chia sẻ và gửi danh sách bạn bè`

### Task 9: Thẻ hỏi, công tắc, README, bản 1.19.0

**Files:**
- Modify: `extensions/zalo/panel-home.js`, tệp CSS của bảng bên, `popup.html`, `popup.js`, `manifest.json` (1.19.0), `README.md`, câu "không gửi về CRM" trong chú thích `core.js` và `background.js` đã cũ
- Test: `chromium.test.mjs`, bài kiểm số bản trong `core.test.mjs` nếu có

Nội dung:
- `pendingOff` được xét trước tiên: luôn vẽ công tắc ở trạng thái tắt với "Đang chờ xoá trên CRM", kể cả khi `choice` còn là `chua-tra-loi`.
- Thẻ ở đầu màn Chính (trên ô tìm chức năng) khi `people.choice === 'chua-tra-loi'` và không `pendingOff`: chữ đúng nguyên văn spec 4.1, hai nút. Không nhấp nháy, không mở cửa sổ.
- Công tắc **"Đưa bạn bè lên CRM"** (nút `role="switch"`, `aria-checked`) khi đã trả lời. Dòng trạng thái, theo thứ tự ưu tiên: `pendingOff` → "Đang chờ xoá trên CRM"; hết lượt trong ngày (`error: 'het-han-ngay'`) → "Hôm nay đã hết lượt đọc danh sách, mai thử lại"; lỗi gửi → "Chưa gửi được, sẽ thử lại sau"; `cut` → "Đã gửi 5.000 người · Chỉ đưa 5.000 người đầu"; đã gửi → "Đã gửi {n} người · {giờ}"; còn lại → "Đang đợi đọc danh sách bạn bè".
- `da-doi` → "Lựa chọn vừa được đổi ở máy khác. Xem lại rồi bấm lần nữa."; `loi-crm` → "Chưa đổi được, hãy thử lại."
- `people === null` → không hiện gì.
- Cập nhật tại chỗ trong `updateHome()`; nút đang chọn không mất chỗ đứng của bàn phím.
- Màn xác nhận kết nối (`popup.html`, danh sách "Khi kết nối") và **cả hai** đường xác nhận Ngắt (`confirm` ở `panel-home.js`, thông báo lần bấm đầu ở `popup.js`, giữ cảnh báo số tin đang chờ): thêm đúng câu ở spec 4.2 và 4.5.
- README: sửa hai câu quy định cũ nêu ở spec mục 2, thêm mục 1.19.0 (dữ liệu nào lên, khi nào, tắt thế nào, giới hạn ở spec mục 10, phép đo mục 9).

- [ ] **Step 1: Bài Chromium đỏ:** thẻ hiện khi chưa trả lời, bấm "Không đưa lên" → công tắc tắt; bấm "Đồng ý đưa lên" → công tắc bật, có số người; `da-doi` vẽ lại đúng lựa chọn mới; chờ xoá hiện đúng chữ sau khi tải lại bảng, kể cả khi bấm "Không đưa lên" lúc mất mạng từ trạng thái chưa trả lời; báo cáo kỹ thuật không có tên, mã, ảnh mẫu (AC 19); gửi hỏng rồi hết lượt trong ngày, và `cut` rồi hết lượt → công tắc ghi hết lượt; Ngắt từ bảng bên và từ popup đều hiện câu ở spec 4.5.
- [ ] **Step 2–4: đỏ, viết mã, xanh**; chạy lại toàn bộ test Node của tiện ích. **Step 5: Commit** `feat(zalo-ext): hỏi trước khi đưa bạn bè lên CRM (1.19.0)`

### Task 10: Khung gửi dùng được cho người chưa có hội thoại

**Files:**
- Modify: `CrmApp/src/features/inbox/api/inboxApi.js`, `components/useZaloPersonalSend.js`, `components/ZaloPersonalComposer.jsx`, `components/zaloPersonalSendText.js`
- Test: `CrmApp/src/test/zaloPersonSend.test.jsx`; `zaloPersonalSend.test.jsx` giữ nguyên và phải xanh

**Interfaces:**
- `inboxApi.searchZaloPeople(q, channelId, signal)`, `getZaloPersonSend(personId)`, `sendToZaloPerson(personId, requestId, text)`.
- `useZaloPersonalSend(conversationId, { onSent, personId, onConversation })`: khoá là `draftKey(conversationId, personId)` = `conversationId ?? 'person:' + personId`, dùng cho **mọi** chỗ đang nhận `conversationId` làm khoá: nháp, ảnh nháp, ảnh đã gửi, effect tạo phiên, `ours`, `pending`, `restoreDraft`. Có `personId` thì đọc và gửi qua hai đường `people`; khi phản hồi có `conversationId` thì `linkDraft(personId, conversationId)` rồi gọi `onConversation(conversationId)` đúng một lần. `linkDraft(personId, conversationId)` được xuất ra để nơi khác gọi (Task 11, 12). Nó nối khoá `person:<id>` vào khoá hội thoại trong kho nháp: từ đó mọi chỗ đọc hay ghi bằng khoá người đều tới cùng một mục với khoá hội thoại, nên khung đang mở ở khoá nào cũng thấy cùng chữ, và không cần biết nhân viên mở hội thoại từ dòng nào. Khi nối:
    - Nơi đến chưa có gì thì dùng nguyên mục của khoá người (chữ, ảnh, `ours`, `pending`, `sent`).
    - Cả hai đều có nội dung (chữ, ảnh hoặc `pending`) và **ít nhất một bên còn `pending`** (đang gửi hay chưa rõ kết quả): chưa nối, hai mục giữ riêng nguyên vẹn; tự nối khi không bên nào còn `pending`. Nhờ vậy mã và nội dung của từng yêu cầu không đổi, và chữ của tin đã gửi được dọn khỏi mục của nó trước khi ghép, không lẫn vào tin sau.
      Trong lúc hoãn, kho nháp vẫn nhớ cặp khoá. Khung của hội thoại hiện một dòng riêng cho yêu cầu chưa rõ kết quả ở khoá người (không hiện khi yêu cầu còn đang bay): "Chưa chắc tin này đã tới CRM: {chữ}" và nút "Thử lại". Nút này gửi đúng `requestId` và nội dung cũ qua `sendToZaloPerson(personId, …)`, không đụng tới chữ trong ô soạn. Khi yêu cầu đó có kết quả thì ẩn dòng này; chỉ nối khi cả hai khoá hết `pending`, kể cả khi `POST` trả 404. `POST` đó trả 404 thì bỏ `pending`, chữ được giữ và nối như chữ thường.
    - Cả hai có chữ khác nhau, không bên nào còn `pending`: giữ cả hai, chữ của nơi đến, xuống dòng, chữ chuyển tới.
    - Không bao giờ tự gửi; gọi lại không nhân đôi chữ; đổi người dùng thì xoá cả các mối nối.
- `ZaloPersonalComposer` nhận `personId`, `onConversation`; nơi dùng đặt `key` là khoá trên để đổi người thì dựng lại cả khung; có `personId` thì nút ảnh khoá, kèm câu "Gửi một tin chữ trước, sau đó mới gửi ảnh được".
- 404 ở đường `people`: "Người này không còn trong danh sách bạn bè Zalo đã đưa lên CRM." Chữ giữ nguyên, ô gửi khoá. Riêng khi còn một yêu cầu chưa rõ kết quả (`pending`) thì có nút "Thử lại" gửi đúng `requestId` và nội dung đó, kể cả khi `GET` trả 404; chính `POST` đó trả 404 thì mới bỏ `pending` và khoá.

- [ ] **Step 1: Viết test đỏ:** gõ ở A, chuyển thẳng sang B khi `GET` của A còn treo → ô của B trống, `POST` mang mã của B, quay lại A còn chữ; gửi thành công → `onConversation` một lần, nháp trống ở cả hai khoá (AC 10b); mất phản hồi rồi bấm lại → cùng `requestId` (AC 11); mất phản hồi, `GET` sau đó 404, bấm "Thử lại" → cùng `requestId`, chuyển được sang hội thoại; 409 `tam-dung` → chữ còn; 404 → câu trên, chữ còn; nút ảnh khoá có câu giải thích kể cả khi `imageReady`; tin không gửi được sau khi đã chuyển hội thoại → chữ về ô soạn của hội thoại thật; `linkDraft` khi cả hai khoá có chữ → còn nguyên cả hai phần, gọi lại không nhân đôi; hai khoá đang chờ `R1` và `R2` → nối không gửi gì, mỗi lần thử lại dùng đúng mã và nội dung ban đầu, cả hai có kết quả thì nối nốt; giữ phản hồi `POST(X)` ở khung người, gõ `Y` ở hội thoại, gọi `linkDraft`, rồi `X` thành công → ô soạn còn đúng `Y`, nối không phát `POST`, lần Gửi kế tiếp chỉ gửi `Y`; cùng tình huống nhưng `POST(X)` lỗi mạng và CRM chưa có `R`, mở lại từ dòng hội thoại → không có `POST` tự động, có dòng "Thử lại", bấm thì gửi đúng một `POST` với `(R, X)` qua đường `people`, thành công → dòng biến mất, ô soạn còn đúng `Y`.
- [ ] **Step 2–4: đỏ, viết mã, xanh; lint. Step 5: Commit** `feat(crm): khung gửi Zalo dùng được cho bạn chưa có hội thoại`

### Task 11: Mục "Bạn bè Zalo" trong Inbox

**Files:**
- Create: `CrmApp/src/features/inbox/components/ZaloPeopleResults.jsx`, `useZaloPeopleSearch.js`
- Modify: `InboxFeature.jsx`, `InboxFeature.css`
- Test: `CrmApp/src/test/zaloPeopleSearch.test.jsx`

**Interfaces:**
- `showsZaloPeople(filters, canSend)` → boolean: có quyền gửi (Admin, ContentManager, Reviewer, không chỉ đọc), từ khoá sau cắt ≥ 2 ký tự, `kind` không phải bình luận, `source` trống hoặc `zalo`, `zaloKind` không phải `oa`.
- `useZaloPeopleSearch({ q, channelId, enabled })` → `{ items, more, error }`; đợi 300 ms, huỷ yêu cầu cũ, kết quả được lưu kèm cặp `(q, channelId)` của nó và chỉ trả ra khi cả hai khớp ngay trong lần vẽ hiện tại (không đợi effect), nên đổi từ khoá hay đổi tài khoản thì dòng cũ biến mất ngay; tắt thì trả rỗng ngay. Kết quả về có dòng mang cả `personId` và `conversationId` thì gọi `linkDraft` cho từng dòng ngay lúc nhận, **trước** khi bỏ dòng trùng. Trả thêm `linkConversation(personId, conversationId)`: ghi mã hội thoại vào dòng đang giữ của người đó, và vào kết quả đang trên đường về nếu dòng ấy còn trống mã (Task 12 dùng).
- `<ZaloPeopleResults items more error shownConversationIds selectedPersonId onSelect />`.

Vị trí: dưới danh sách hội thoại, vùng cuộn riêng cao tối đa 40% cột, để luôn thấy khi có nhiều hội thoại khớp. Mỗi dòng là nút: ảnh (hỏng thì chữ cái đầu, dùng thành phần ảnh đang có), tên, tên tài khoản, "Đã có hội thoại" nếu có. Bỏ dòng có hội thoại đang nằm trong danh sách phía trên. `more` → "Gõ thêm để thu hẹp". Không có ai → không hiện mục. Lỗi → "Chưa tìm được bạn bè Zalo".

- [ ] **Step 1: Viết test đỏ** (AC 9): 1 ký tự → không gọi; 2 ký tự → gọi với đúng `channelId`; vai trò khác, nguồn Facebook, loại OA, chỉ bình luận → không gọi; `more` hiện câu; hội thoại đã có ở trên không lặp; kết quả cũ về muộn bị bỏ; A đã hiện kết quả → đổi bộ lọc sang tài khoản B, cùng từ khoá, phản hồi của B bị giữ → dòng của A không còn ngay ở lần vẽ đó, cả trong 300 ms chờ; từ khoá không nằm trong URL yêu cầu.
- [ ] **Step 2–4: đỏ, viết mã, xanh; lint. Step 5: Commit** `feat(crm): tìm bạn bè Zalo trong Inbox`

### Task 12: Khung chat trống và chuyển sang hội thoại thật

**Files:**
- Create: `CrmApp/src/features/inbox/components/ZaloPersonDraft.jsx`
- Modify: `InboxFeature.jsx`, `InboxFeature.css`
- Test: thêm vào `zaloPeopleSearch.test.jsx`

**Interfaces:**
- Consumes: Task 10, 11.
- `<ZaloPersonDraft person onBack onConversation variables narrow />`: đầu khung (nút quay lại trên màn hẹp, ảnh, tên, tên tài khoản), vùng tin trống ghi "Chưa có tin nhắn nào", `ZaloPersonalComposer` với `personId`.
- `InboxFeature`: state `selectedPerson`; `openConversation(id)` tách từ đoạn dựng `targetItem` của liên kết sâu trong `loadList`, dùng chung cho cả hai.

Quy tắc:
- Bấm dòng có `conversationId` → `openConversation`. Dòng chưa có → `selectedPerson`, bỏ `selectedItem`, màn hẹp sang khung chat, cột khách hàng trống.
- Đang có `selectedPerson` thì `loadList` không tự chọn hội thoại nào. Kiểm bằng ref cập nhật ngay trong hàm chọn người, đọc **sau** `await`, ngay trước `autoSelect`; chọn người cũng bỏ `id` khỏi URL và đặt `invalidatedDeepLinkIdRef` như khi đổi nguồn.
- Chọn một hội thoại, đổi nguồn, đổi tài khoản, hoặc đổi bộ lọc sang OA hay chỉ bình luận (bộ lọc mới không còn gồm chat 1-1 Zalo cá nhân) → bỏ `selectedPerson`. Đổi từ khoá thì giữ.
- `onConversation(id)` → `linkConversation(personId, id)` trước, rồi mở hội thoại thật nếu người đó vẫn đang được chọn, rồi tải lại danh sách nền. Nhờ vậy sau tin đầu tiên người đó chỉ có một dòng bấm được (AC 9), dù từ khoá giữ nguyên.
- Chữ gõ dở cho một người khi chưa có hội thoại phải hiện trong hội thoại thật do đồng nghiệp vừa tạo, dù mở từ dòng bạn bè hay từ dòng hội thoại phía trên: `linkDraft` ở Task 11 đã lo, không thêm đường chuyển nháp thứ hai.
- Đổi nguồn hoặc tài khoản mà danh sách mới chưa về: danh sách hội thoại không vẽ dòng thuộc nguồn hay tài khoản khác với bộ lọc hiện tại, nên không bấm hay đánh dấu đã đọc nhầm được. Mở rộng về "Tất cả" thì giữ các dòng như hiện nay.
- `loadList` tiền cảnh chụp `selectSeqRef` ngay khi bắt đầu. Khi danh sách trả về mà số đã đổi: vẫn cập nhật danh sách, nhưng bỏ toàn bộ phần đổi lựa chọn, kể cả nhánh chọn `null` khi danh sách rỗng, và không đánh dấu đã đọc. Quy tắc này áp cho cả hội thoại thật lẫn `selectedPerson`.
- Admin chưa bật gửi (`chua-bat`): khung người hiện lý do cùng ô soạn khoá, đúng spec 5.4. `modeText('chua-bat')` đang là `hidden`, và `guide` do `InboxDetail` truyền riêng, nên `ZaloPersonDraft` phải tự truyền `guide`.
- Một số thứ tự `selectSeqRef` tăng ở mọi thao tác chọn người, chọn hội thoại, quay lại, đổi phạm vi. `openConversation` nhớ số này trước `getMessage` và kiểm lại sau đó, trước khi đổi khung hay đánh dấu đã đọc; lệch thì bỏ. Tải hội thoại lỗi thì giữ khung hiện tại và cho thử lại; không gửi lại tin.

- [ ] **Step 1: Viết test đỏ:** bấm người chưa có hội thoại rồi thoát → không có yêu cầu ghi nào (AC 10); gửi xong → khung chuyển sang hội thoại, nút ảnh mở (AC 10b); người đã có hội thoại → mở đúng hội thoại (AC 9); đổi sang hội thoại khác khi đang gửi → không bị kéo về; danh sách tải lại khi đang xem người → vẫn ở khung đó; bắt đầu tải → chọn người → danh sách mới trả về → vẫn đúng khung, không có yêu cầu đánh dấu đã đọc; đổi loại sang OA → khung đóng; bấm A (đã có hội thoại, chi tiết đang tải) rồi bấm B → B vẫn mở, không có yêu cầu đánh dấu đã đọc cho A; danh sách của từ khoá đang tải → mở A từ mục bạn bè → danh sách trả về chỉ có B chưa đọc, hoặc rỗng → A vẫn mở, không đánh dấu đã đọc B; danh sách có hội thoại A chưa đọc → đổi sang tài khoản B, giữ phản hồi B → không còn dòng A để bấm, không có yêu cầu đánh dấu đã đọc; tìm "Nguyễn", gửi tin đầu cho A, danh sách nền trả về có A, từ khoá giữ nguyên → đúng một dòng bấm được cho A; gõ chữ cho A chưa gửi, sang B, đồng nghiệp tạo hội thoại với A, tìm lại, cả hai danh sách đều trả về A nên chỉ còn dòng hội thoại phía trên, bấm dòng đó → chữ còn nguyên trong hội thoại thật, không có `POST` gửi tin (và một ca bấm từ dòng bạn bè khi danh sách trên không có A); `chua-bat` → thấy lý do, ô soạn khoá; công tắc tắt giữa chừng → báo và giữ chữ.
- [ ] **Step 2–4: đỏ, viết mã, xanh**; chạy cả bộ vitest, lint, build. **Step 5: Commit** `feat(crm): nhắn tin đầu tiên cho bạn bè Zalo ngay trong Inbox`

## Kiểm chứng cuối

- [ ] Toàn bộ test backend, CrmApp (test, lint, build), test Node của tiện ích, rồi cả bộ Chromium chạy riêng, trên đúng commit cuối.
- [ ] Bảng AC 1–21 → tên test, ghi trong báo cáo cho người review.
- [ ] Review độc lập toàn nhánh (`ZALO-1190-REVIEW-<sha>-people`): authorization, ranh giới dữ liệu giữa tài khoản, migration, giao dịch và khoá, cả 8 bất biến. Sửa lỗi chặn rồi review lại.
- [ ] Đóng gói 1.19.0 từ commit đã review; danh sách tệp giống 1.18.0.
- [ ] Đo trên Zalo thật theo spec mục 9, CRM cập nhật trước. Chưa đo thì ghi là chưa đo.
