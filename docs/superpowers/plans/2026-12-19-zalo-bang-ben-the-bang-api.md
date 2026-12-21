# Thẻ bảng và API bảng bên (server + CRM) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** CRM cấp cho tiện ích Zalo một thẻ bảng gắn với người đăng nhập CRM, và server có các API `api/zalo-personal/panel/…` để bảng bên đọc khách, thêm ghi chú, gắn/gỡ thẻ, đọc tin mẫu.

**Architecture:** Thẻ bảng được cấp theo kiểu giống token ghép một lần có sẵn: tiện ích gửi `challenge` qua cổng `externally_connectable`, tab CRM (phiên JWT của người dùng) xin một **mã cấp** ngắn hạn, tiện ích đổi mã cấp + `verifier` bằng token thiết bị lấy **thẻ bảng** 8 giờ. API bảng bên dùng một scheme xác thực mới đọc cả token thiết bị lẫn thẻ bảng, đọc lại người dùng và vai trò từ DB mỗi lần gọi, rồi gọi lại dịch vụ CRM có sẵn.

**Tech Stack:** ASP.NET Core 10, EF Core + PostgreSQL (Testcontainers trong test), xUnit; CrmApp React + Vitest.

**Spec:** `docs/superpowers/specs/2026-12-19-zalo-bang-ben-design.md` (mục 3, 5.2, 5.3; mục 6 bước 3). Kết quả đo 1.6.1 không ảnh hưởng plan này.

**Nhánh:** `claude/zalo-bang-ben` (worktree `.claude/worktrees/zalo-bang-ben`). Không push, không mở PR.

## Global Constraints

- Thẻ bảng: gắn với người dùng CRM, thiết bị tiện ích và kênh Zalo của thiết bị; hết hạn sau **8 giờ**; lưu **dạng băm** trên server.
- Mỗi cặp (người dùng, thiết bị) chỉ một thẻ còn hiệu lực; cấp thẻ mới thì thẻ cũ bị huỷ. Một người dùng giữ được thẻ trên nhiều thiết bị.
- Mỗi lời gọi API bảng bên gửi cả thẻ bảng lẫn token thiết bị. Server kiểm: thẻ còn hạn; thiết bị chưa bị thu hồi; kênh của thiết bị và của thẻ khớp; người dùng còn hoạt động và còn vai trò đủ quyền — **đọc lại mỗi lần gọi**.
- Server luôn suy ra kênh Zalo từ thiết bị, không nhận kênh từ client.
- Quyền: đọc khách `Admin,ContentManager,Reviewer,Viewer`; ghi ghi chú và thẻ `Admin,ContentManager,Reviewer`; tin mẫu `Admin,ContentManager,Reviewer,Viewer` (như `CrmQuickReplyController.Readers`); danh sách mọi thẻ `Admin,ContentManager,Reviewer` (như `CrmTagController.List`).
- Mọi `{id}` khách phải thuộc một identity `SocialPlatform.Zalo` trên đúng kênh của thiết bị.
- API gọi lại dịch vụ CRM có sẵn (ghi chú, thẻ, dòng thời gian, nhắc việc, tin mẫu), không viết lại logic. Mỗi lần ghi đi qua audit.
- Đăng xuất CRM: CRM gọi **một** API huỷ, API này trong cùng giao dịch huỷ mọi thẻ **và** mọi mã cấp chưa dùng của người dùng, và ghi mốc huỷ của người dùng. Thẻ chỉ hợp lệ khi mã cấp sinh ra nó được cấp **sau** mốc huỷ gần nhất, nên một lần đổi mã cấp chạy song song với lần huỷ cũng không để lại thẻ sống. Sau đó CRM báo tiện ích xoá thẻ qua cổng.
- JWT của phiên vừa đăng xuất không được xin mã cấp nữa: lời huỷ ghi `jti` của JWT gọi nó vào `ZaloPersonalPanelRevokedSessions`; `POST panel-grants` từ chối (401 `PANEL_SESSION_ENDED`) mọi JWT có `jti` trong bảng này. Đăng nhập lại sinh JWT mới (`jti` mới) nên xin được bình thường.
- **Rủi ro còn lại (cần chủ dự án biết):** nếu chính lời huỷ lỗi mạng, CRM vẫn đăng xuất trên máy (không giữ người dùng lại) và tiện ích trên máy đó vẫn xoá thẻ qua `panel-clear`, nhưng server không biết: thẻ trên **thiết bị khác** của cùng người dùng sống tới hết hạn 8 giờ, và JWT đó xin được mã cấp tới khi hết hạn. Nguyên nhân: `AuthController.Logout` hiện không trạng thái nên server không có cách nào biết lần đăng xuất bị mất. Rủi ro này **cần chủ dự án chấp nhận rõ**; Astra r3 đồng ý xếp là rủi ro còn lại. Muốn chặn triệt để phải làm đăng xuất phía server cho cả CRM — ngoài phạm vi, ghi trong README tiện ích.
- Không ghi thẻ bảng, mã cấp, verifier, token thiết bị hay JWT vào log, audit hoặc response lỗi.
- Không đọc `.env`, `appsettings.Production.json` hay tệp bí mật. Test dùng PostgreSQL Testcontainers cục bộ.

**Lệch so với spec (cần reviewer xác nhận):** spec 5.2 viết tiện ích gửi **mã thiết bị** cho tab CRM. Tiện ích hiện không biết mã thiết bị (`ZaloPersonalPairResult` chỉ có `DeviceToken, ChannelId`), và cổng cố ý không chở mã thiết bị (`core.js` `portMessage`: "Không UID, không số, không mã thiết bị"). Plan dùng mã cấp + verifier như token ghép (`pair-tokens`): CRM không cần biết thiết bị, và thiết bị chứng minh nó giữ token thiết bị lúc đổi lấy thẻ. Các ràng buộc của 5.2 giữ nguyên.

## Review Focus

1. Người dùng bị khoá hoặc đổi mật khẩu (SecurityStamp đổi) sau khi đã có thẻ bảng → lời gọi bảng bên kế tiếp bị 401, không chờ hết 8 giờ.
2. Thẻ bảng của thiết bị A dùng kèm token thiết bị B (cùng hoặc khác kênh) → 401.
3. Viewer gọi API ghi (ghi chú, gắn/gỡ thẻ, danh sách mọi thẻ) → 403; API đọc vẫn 200.
4. `customerId` của khách chỉ có identity trên kênh khác (hoặc identity Facebook) → 404, không ghi gì.
5. Mã cấp dùng lần hai, quá 2 phút, hoặc verifier sai → 401 và không tạo thẻ.

---

### Task 1: Bảng dữ liệu mã cấp và thẻ bảng

**Files:**
- Create: `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/ZaloPersonalPanelGrantModel.cs`
- Create: `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/ZaloPersonalPanelTokenModel.cs`
- Modify: `src/Backend.Application/Data/IAppDbContext.cs`, `src/Backend.Infrastructure/Data/AppDbContext.cs` (DbSet + cấu hình bảng, theo cách các bảng `ZaloPersonal*` khác được cấu hình)
- Create: `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/ZaloPersonalPanelRevocationModel.cs`
- Create: `src/Backend.Core/Modules/PageMessage/Domain/ZaloPersonal/ZaloPersonalPanelRevokedSessionModel.cs`
- Create: migration `AddZaloPersonalPanelTokens` trong `src/Backend.Infrastructure/Migrations/` (**người giám sát tạo** bằng `dotnet-ef`; người làm chỉ viết model + cấu hình)

**Interfaces:**
- Produces:
  - `ZaloPersonalPanelGrantModel { Guid Id; Guid UserId; string Jti; string CodeHash; string Challenge; string SessionVersion; DateTime CreatedAt; DateTime ExpiresAt; DateTime? UsedAt }`
  - `ZaloPersonalPanelTokenModel { Guid Id; Guid UserId; Guid DeviceId; Guid ChannelId; string TokenHash; string SessionVersion; DateTime GrantIssuedAt; DateTime CreatedAt; DateTime ExpiresAt; DateTime? RevokedAt }`
  - `ZaloPersonalPanelRevocationModel { Guid UserId (khoá chính); DateTime RevokedAt }` — mốc huỷ gần nhất của người dùng.
  - `ZaloPersonalPanelRevokedSessionModel { string Jti (khoá chính, ≤64); Guid UserId; DateTime ExpiresAt }` — `ExpiresAt` lấy từ claim `exp` của JWT; dòng quá hạn được xoá khi ghi dòng mới.
  - Bảng `ZaloPersonalPanelGrants` (unique index `CodeHash`), `ZaloPersonalPanelTokens` (unique index `TokenHash`; index `(UserId, DeviceId)`), `ZaloPersonalPanelRevocations`, `ZaloPersonalPanelRevokedSessions`.
  - `SessionVersion` = `Convert.ToHexString(SHA256(SecurityStamp))`, cùng công thức với claim `session_version` trong `JwtTokenService`.

- [ ] **Step 1:** Viết hai model và cấu hình EF (độ dài: `CodeHash`/`TokenHash`/`SessionVersion` 64, `Challenge` 43).
- [ ] **Step 2:** Người giám sát chạy `dotnet ef migrations add AddZaloPersonalPanelTokens` và kiểm migration chỉ tạo bốn bảng + index.
- [ ] **Step 3:** `dotnet build` pass; `dotnet test --filter FullyQualifiedName~Architecture` pass.
- [ ] **Step 4: Commit** `feat(zalo): bảng mã cấp và thẻ bảng bên`

### Task 2: Cấp, đổi, huỷ thẻ bảng và scheme xác thực bảng bên

**Files:**
- Modify: `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application/ZaloPersonalContracts.cs` (thêm hàm store/service)
- Create: `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure/EfZaloPersonalStore.Panel.cs`
- Create: `src/Backend.Application/Modules/Auth/IPanelUserReader.cs` + bản EF trong Infrastructure (theo cách `IUserSessionStampReader` được cài)
- Create: `src/Backend.Api/Modules/PageMessage/ZaloPersonal/Api/ZaloPanelAuthenticationHandler.cs`
- Modify: `ZaloPersonalController.cs` (2 endpoint CRM), `ZaloPersonalPairingRateLimit.cs` (policy mới), `ZaloPersonalRegistration.cs`/`Program.cs` (đăng ký scheme), `ZaloPersonalAuditEntryModel.cs` (`ZaloPersonalAuditActions`)
- Create: `src/Backend.Api/Modules/PageMessage/ZaloPersonal/Api/ZaloPanelController.cs` (chỉ endpoint đổi thẻ ở task này)
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalPanelTokenTests.cs` (dựng `Rig` theo mẫu `ZaloPersonalOneClickPairingTests`: TestServer, `MutableTimeProvider`, `UserJwtHandler`)

**Interfaces:**
- Produces (HTTP):
  - `POST api/zalo-personal/panel-grants` — `[Authorize(Roles = "Admin,ContentManager,Reviewer,Viewer")]`, rate limit `ZaloPersonalPanelGrant` (cùng thông số `PairTokenPolicyName`), body `{ challenge }` (kiểm bằng `ZaloPersonalPairingRules.IsBase64Url32`); lưu `Jti` của JWT trên mã cấp; JWT không có `jti` hoặc `jti` nằm trong `ZaloPersonalPanelRevokedSessions` → 401 `PANEL_SESSION_ENDED` → `ApiResponse.Ok({ grant })`, `grant` là base64url 32 byte, hết hạn **2 phút**. Lưu `SessionVersion` của người dùng lúc cấp.
  - `POST api/zalo-personal/panel/token` — `[Authorize(AuthenticationSchemes = DeviceScheme)]`, body `{ grant, verifier }` → `ApiResponse.Ok({ panelToken, expiresAt })`. Hợp lệ khi: mã cấp tồn tại, `UsedAt == null`, chưa hết hạn, `CreatedAt` của mã cấp **lớn hơn** `RevokedAt` của người dùng (nếu có), `Jti` của mã cấp **không** nằm trong `ZaloPersonalPanelRevokedSessions`, `challenge == base64url(SHA256(verifier))`, người dùng còn tồn tại, không khoá, `SessionVersion` hiện tại bằng lúc cấp, còn ít nhất một vai trò đọc khách. Đánh dấu `UsedAt`, huỷ (`RevokedAt`) mọi thẻ còn hiệu lực của cặp (người dùng, thiết bị), tạo thẻ mới `ExpiresAt = now + 8h`, `GrantIssuedAt` = `CreatedAt` của mã cấp, `ChannelId` = kênh của thiết bị. Sai bất kỳ điều gì → 401 `PANEL_GRANT_INVALID`, không tạo thẻ. Đổi đồng thời cùng một mã cấp chỉ tạo đúng một thẻ.
  - `DELETE api/zalo-personal/panel-tokens/mine` — `[Authorize]` (JWT) → trong một giao dịch: ghi `jti` + `exp` của JWT đang gọi vào `ZaloPersonalPanelRevokedSessions`, ghi/cập nhật `ZaloPersonalPanelRevocations.RevokedAt = now`, đặt `RevokedAt` cho mọi thẻ còn hiệu lực và `UsedAt` cho mọi mã cấp chưa dùng của người gọi; trả `Ok` kể cả khi không có gì.
  - **Tuần tự hoá theo người dùng:** cấp mã cấp, đổi mã cấp và huỷ đều chạy trong một giao dịch EF và mở đầu bằng `SELECT pg_advisory_xact_lock(<khoá 64-bit từ UserId>)` (hằng tiền tố riêng cho bảng bên, ví dụ hai `int` `(0x5A50, hash(UserId))`). Mọi kiểm tra (`jti`, mốc huỷ, `UsedAt`) và ghi đều nằm sau khoá, nên cấp/đổi chạy xen với huỷ hoặc thấy trạng thái trước huỷ và bị huỷ dọn, hoặc thấy trạng thái sau huỷ và bị từ chối.
  - Audit `ZaloPersonalAuditActions.IssuePanelToken = "CapTheBang"` (ActorUserId = người dùng, DeviceId, SocialChannelId) và `RevokePanelTokens = "HuyTheBang"`. Không ghi giá trị thẻ/mã.
- Produces (scheme): hằng `ZaloPanelAuthenticationHandler.SchemeName = "ZaloPanel"`. Đọc `Authorization: Bearer <token thiết bị>` và header `X-Zalo-Panel-Token`. Thành công khi: thiết bị xác thực được (`AuthenticateDeviceAsync`); thẻ tìm theo băm, `RevokedAt == null`, `ExpiresAt > now`, `GrantIssuedAt > RevokedAt` của người dùng (nếu có), `DeviceId` và `ChannelId` khớp thiết bị; `IPanelUserReader` trả người dùng tồn tại, không khoá, `SessionVersion` khớp. Principal có `ClaimTypes.NameIdentifier` = userId, `ClaimTypes.Name` = `UserName ?? Email` (giống JWT để `CreatedBy` như ghi từ CRM), một `ClaimTypes.Role` cho mỗi vai trò đọc từ DB, `channel_id`, `device_id`, `staff_name` = `FullName ?? UserName`. Lỗi → `AuthenticateResult.Fail`, response 401 có mã `PANEL_UNAUTHORIZED`.
- Produces (C#): `Task<(bool Exists, bool Locked, string? SecurityStamp, string UserName, string? FullName, IReadOnlyList<string> Roles)?> IPanelUserReader.FindAsync(Guid userId, CancellationToken ct)`.

- [ ] **Step 1: Viết test thất bại** trong `ZaloPersonalPanelTokenTests`:
  - `GrantThenTokenWorksOnceAndOnlyWithMatchingVerifier` — cấp mã cấp bằng JWT Viewer; đổi với verifier sai → 401; đổi đúng → 200 có `panelToken`; đổi lại cùng mã → 401.
  - `GrantExpiresAfterTwoMinutes` — tiến đồng hồ 121 s → đổi → 401.
  - `NewTokenRevokesOldTokenForSameUserAndDeviceButNotOtherDevice` — hai thiết bị, ba lần đổi; thẻ cũ của thiết bị 1 → 401 trên `GET panel/ping`; thẻ thiết bị 2 vẫn 200.
  - `PanelTokenDiesWhenUserLockedOrStampChangesOrRoleRemoved` — mỗi trường hợp → 401/403 ở lời gọi kế tiếp mà không cấp lại thẻ (khoá → 401; đổi SecurityStamp → 401; bỏ mọi vai trò đọc → 403).
  - `PanelTokenRejectedWithOtherDeviceTokenOrRevokedDeviceOrAfterEightHours`.
  - `LogoutRevokeKillsAllTokensOfUser` — `DELETE panel-tokens/mine` → mọi thẻ của người đó 401; thẻ của người khác vẫn 200.
  - `ParallelRedeemCreatesExactlyOneToken`.
  - `GrantIssuedBeforeRevokeCannotBeRedeemedAfter` — cấp mã cấp, gọi `DELETE panel-tokens/mine`, rồi đổi → 401, không tạo thẻ.
  - `LoggedOutJwtCannotRequestGrantButNewLoginCan` — JWT1 gọi `DELETE panel-tokens/mine`; JWT1 xin mã cấp → 401 `PANEL_SESSION_ENDED`; JWT2 (đăng nhập mới) xin → 200.
  - `RevokeKillsTokensOnEveryDeviceOfUser` — hai thiết bị cùng người dùng có thẻ; huỷ → cả hai 401.
  - `GrantRequestRacingRevokeNeverYieldsRedeemableGrant` — 20 vòng, mỗi vòng chạy song song (JWT1 xin mã cấp, JWT1 huỷ); sau khi cả hai xong, mọi mã cấp vừa xin được đem đổi → 401.
  - `RedeemRacingRevokeLeavesNoLiveToken` — chạy song song 20 lần (đổi, huỷ) với mã cấp cấp trước; sau khi cả hai xong, mọi thẻ vừa tạo (nếu có) → 401 trên `panel/ping`.
  - `AuditHasIssueAndRevokeWithoutSecrets` — audit có `CapTheBang`/`HuyTheBang`; không chuỗi audit nào chứa giá trị thẻ, mã cấp hay verifier.
  Thêm endpoint nhỏ `GET api/zalo-personal/panel/ping` (scheme ZaloPanel, `Roles = "Admin,ContentManager,Reviewer,Viewer"`, trả `{ ok: true }`) để test dùng.
- [ ] **Step 2:** Chạy `dotnet test --filter FullyQualifiedName~ZaloPersonalPanelToken` → FAIL (endpoint chưa có).
- [ ] **Step 3:** Cài store, reader, handler, controller, audit, rate limit như Interfaces.
- [ ] **Step 4:** Chạy lại → PASS; rồi `dotnet test --filter "FullyQualifiedName~ZaloPersonal|FullyQualifiedName~Architecture"` → PASS.
- [ ] **Step 5: Commit** `feat(zalo): cấp và huỷ thẻ bảng bên, scheme xác thực ZaloPanel`

### Task 3: API đọc/ghi của bảng bên

**Files:**
- Create: `src/Backend.Application/Modules/PageMessage/ZaloPersonal/Application/ZaloPanelService.cs` (+ DTO cùng tệp hoặc `ZaloPanelContracts.cs`)
- Modify: `src/Backend.Application/Modules/Crm/Customers/Application/CrmCustomerService.cs` (thêm `DetachTagAsync`), store khách nếu cần hàm xoá mềm link
- Modify: `ZaloPanelController.cs`
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPanelApiTests.cs`

**Interfaces:**
- Consumes: scheme `ZaloPanel` và claim `channel_id`, `staff_name` (Task 2); `ICustomerIdentityStore.FindIdentityAsync(SocialPlatform.Zalo, channelId, threadId)`; `CrmCustomerService.GetAsync/AttachTagAsync/AddLogAsync`; `CrmCustomerCareService.ListNotesAsync/AddNoteAsync/GetTimelineAsync`; `CrmReminderService.ListForCustomerAsync`; `CrmTagService.ListAsync`; `CrmQuickReplyService.ListAsync`.
- Produces (C#): `Task CrmCustomerService.DetachTagAsync(Guid customerId, Guid tagId, CancellationToken ct)` — xoá mềm link còn hiệu lực (`IsDeleted`, `DeletedBy` theo `IUserContext`), không có link thì không làm gì, rồi `AddLogAsync(customerId, "DetachTag", tagId.ToString())`.
- Produces (HTTP, mọi endpoint scheme `ZaloPanel`, rate limit `ZaloPanelApi` 120/phút theo thiết bị):
  - `GET api/zalo-personal/panel/chat?threadId=&isGroup=` — đọc. `threadId` bắt buộc, 1–200 ký tự, chỉ `[A-Za-z0-9_-]`, sai → 400. Trả `ApiResponse.Ok(PanelChatResponse)`:
    - `isGroup=true` → `{ kind: "group", staffName, channelName }`.
    - không có identity Zalo trên kênh hoặc khách đã xoá → `{ kind: "notFound", staffName, channelName }`.
    - có → `{ kind: "customer", staffName, channelName, canWrite, customer: { id, displayName, phoneE164, tags: [{ id, name, color }] }, notes: 5 mới nhất (CreatedAt giảm dần), timeline: 10 mới nhất (At giảm dần), reminders: các nhắc việc `IsCompleted == false` }`.
    - `canWrite` = người gọi có vai trò `Admin|ContentManager|Reviewer`. `channelName` = tên `SocialChannel` của kênh. `staffName` lấy từ claim.
  - `POST api/zalo-personal/panel/customers/{id:guid}/notes` — ghi; body `CreateCrmCustomerNoteRequest`; gọi `AddNoteAsync` (đã tự ghi audit `AddNote`); trả note.
  - `POST api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}` — ghi; `AttachTagAsync` rồi `AddLogAsync(id, "AttachTag", tagId)`.
  - `DELETE api/zalo-personal/panel/customers/{id:guid}/tags/{tagId:guid}` — ghi; `DetachTagAsync`.
  - `GET api/zalo-personal/panel/tags` — `Admin,ContentManager,Reviewer`; `CrmTagService.ListAsync` → `[{ id, name, color }]`.
  - `GET api/zalo-personal/panel/quick-replies` — `Admin,ContentManager,Reviewer,Viewer`; `CrmQuickReplyService.ListAsync`.
  - Kiểm quyền sở hữu: với mọi `{id}`, phải có identity `Platform == Zalo`, `SocialChannelId == channel_id`, `CrmCustomerId == id`, chưa xoá; không có → 404 `NOT_FOUND`, không gọi dịch vụ ghi.

- [ ] **Step 1: Viết test thất bại** trong `ZaloPanelApiTests` (dùng Rig của Task 2 để lấy thẻ; tạo khách + identity Zalo trên kênh của thiết bị):
  - `ChatReturnsCustomerWithTagsNotesTimelineAndOpenReminders` — 7 ghi chú → trả 5 mới nhất; 12 mục dòng thời gian → 10; 1 nhắc việc xong + 1 mở → chỉ 1; tag có `name`, `color`; `canWrite` đúng theo vai trò.
  - `ChatReturnsNotFoundForUnknownThreadAndGroupForGroups`.
  - `ChatRejectsBadThreadId` — `threadId=` rỗng, 201 ký tự, có `/` → 400.
  - `CustomerOfOtherChannelIsNotFoundForEveryWrite` — khách chỉ có identity trên kênh khác: note/tag attach/tag detach → 404 và DB không đổi.
  - `ViewerCanReadButCannotWrite` — Viewer: chat/quick-replies 200; notes/tags/tags-list 403.
  - `NoteAuthorIsPanelUserAndAuditWritten` — `CreatedBy` = UserName của người giữ thẻ (không phải người ghép thiết bị); có log `AddNote`.
  - `AttachDetachTagIsIdempotentAndAudited` — gắn hai lần → một link; gỡ → link xoá mềm; log `AttachTag`/`DetachTag`.
- [ ] **Step 2:** Chạy `dotnet test --filter FullyQualifiedName~ZaloPanelApi` → FAIL.
- [ ] **Step 3:** Cài `ZaloPanelService`, `DetachTagAsync`, controller.
- [ ] **Step 4:** Chạy lại → PASS; rồi `dotnet test --filter "FullyQualifiedName~ZaloPersonal|FullyQualifiedName~Crm|FullyQualifiedName~Architecture"` → PASS.
- [ ] **Step 5: Commit** `feat(zalo): API bảng bên đọc khách, ghi chú, thẻ, tin mẫu`

### Task 4: CRM cấp thẻ qua cổng và huỷ khi đăng xuất

**Files:**
- Modify: `CrmApp/src/features/zaloExtension/extensionBridge.js`, `CrmApp/src/features/zaloExtension/useZaloExtensionBridge.js`
- Modify: `CrmApp/src/features/settings/api/settingsApi.js` (`zaloPersonalApi`)
- Modify: `CrmApp/src/auth/authStore.js` (`logout`)
- Test: `CrmApp/src/test/zaloExtensionBridge.test.js`, `CrmApp/src/test/zaloPanelLogout.test.js` (mới)

**Interfaces:**
- Consumes: HTTP của Task 2.
- Produces (cổng, CRM → tiện ích): `{ type: 'panel-grant', requestId, grant }` (grant khớp `/^[A-Za-z0-9_-]{43}$/`), `{ type: 'panel-error', requestId, reason }` với `reason ∈ 'no-permission' | 'crm-signed-out' | 'rate-limited' | 'crm-error' | 'busy'`, `{ type: 'panel-clear' }`.
- Consumes (cổng, tiện ích → CRM): `{ type: 'panel-request', requestId, challenge }` (challenge khớp regex `CHALLENGE` hiện có).
- Produces (JS): `zaloPersonalApi.createPanelGrant(challenge) → Promise<{ grant }>`, `zaloPersonalApi.revokePanelTokens() → Promise<void>`; `createExtensionBridge({ …, requestPanelGrant })`; bridge có thêm `clearPanel()` gửi `panel-clear` nếu cổng đang mở.

- [ ] **Step 1: Viết test thất bại:**
  - `zaloExtensionBridge.test.js` › `panel-request gọi requestPanelGrant và trả panel-grant trên đúng cổng` — mẫu như ca `pair-request` hiện có; không cần `canPair`.
  - › `panel-request lỗi 401/403/429 thành panel-error crm-signed-out/no-permission/rate-limited` (dùng `failureReason` có sẵn).
  - › `panel-request sai requestId hoặc challenge thì bỏ qua`.
  - › `panel-request khi đang xin panel khác thì panel-error busy` (khoá riêng, không dùng chung `busy` của ghép).
  - › `clearPanel gửi đúng { type: 'panel-clear' } và không gửi khi chưa ready`.
  - `zaloPanelLogout.test.js` › `logout chờ revokePanelTokens xong rồi mới gọi crmAuthApi.logout`.
  - › `revoke lỗi mạng: vẫn gọi crmAuthApi.logout và xoá phiên` (sau đó userId null → hook gửi `clearPanel`, ca dưới).
  - › `useZaloExtensionBridge gọi clearPanel trước stop khi userId thành null`.
- [ ] **Step 2:** `cd CrmApp && npx vitest run src/test/zaloExtensionBridge.test.js src/test/zaloPanelLogout.test.js` → FAIL.
- [ ] **Step 3:** Cài như Interfaces. `requestPanelGrant` truyền `(challenge) => zaloPersonalApi.createPanelGrant(challenge)`. Bridge được bật cho mọi người dùng như hiện nay (đã chạy sau `permissions()`), không phụ thuộc `canPair`.
- [ ] **Step 4:** Chạy lại → PASS; rồi `npx vitest run`, `npm run lint`, `npm run build` trong `CrmApp` → pass.
- [ ] **Step 5: Commit** `feat(crm): cấp thẻ bảng bên qua cổng tiện ích, huỷ khi đăng xuất`

## Kiểm chứng cuối (người giám sát)

- `dotnet build` + `dotnet test` toàn bộ backend (Testcontainers).
- `CrmApp`: `npx vitest run`, `npm run lint`, `npm run build`.
- Review độc lập (Astra) trên SHA cuối, `review_ref` dạng `ZALOPANEL-191226-REVIEW-<sha>-panel-api-astra-r1`.
