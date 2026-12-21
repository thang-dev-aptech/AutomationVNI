# Bỏ vai trò Viewer — kế hoạch triển khai

**Mục tiêu:** Bỏ hẳn vai trò `Viewer` khỏi toàn hệ thống (backend, CrmApp, ClientApp). Hệ thống chỉ còn ba vai trò: `Admin`, `ContentManager`, `Reviewer`.

**Quyết định của chủ dự án (2026-12-21):**
- Bỏ Viewer vì "app là CRM thì cần chỉ xem làm gì".
- Các tài khoản đang là Viewer chuyển sang `Reviewer`.
- Bỏ ở toàn hệ thống, cả phần nội dung (ClientApp: thư viện media, kết nối kênh), không chỉ CRM.
- Tài khoản demo cho bên thứ ba (cấu hình `SeedSettings.ReviewerEmail`, trước đây seed với vai trò Viewer cho TikTok App Review) bị **khoá** và seeder không tạo nó nữa. Nếu cần cho bên ngoài kiểm tra, Admin tự tạo tài khoản tạm.

**Cách làm:** chuyển đổi dữ liệu ở `IdentitySeeder` (chạy khi khởi động, sau `MigrateBackendDatabaseAsync`, trước khi app nhận request — `Program.cs:257-263`), không dùng EF migration. Lý do: chỉ seeder đọc được `ReviewerEmail` để nhận ra tài khoản demo.

**Chuyển đổi một lần, nguyên tử:** toàn bộ phần ghi của `SeedAsync` chạy trong **một** transaction (`AppDbContext.Database.BeginTransactionAsync`), mở đầu bằng `SELECT pg_advisory_xact_lock(772019845501)` — cùng khoá với `EfUserAdministrationStore.AcquireAdministrationLockAsync`, nên hai instance khởi động cùng lúc hoặc thao tác quản trị tài khoản không chạy xen nhau. `UserManager`/`RoleManager` trong cùng scope dùng chung `AppDbContext` nên các lần lưu của chúng nằm trong transaction này. Dấu hiệu "chưa chuyển đổi" là **role `Viewer` còn tồn tại**: bước chuyển chỉ xử lý thành viên của role này, và xoá role ở cuối cùng transaction. Vì thế:
- dừng giữa chừng → rollback toàn bộ, lần khởi động sau làm lại từ đầu (không có trạng thái "đã gỡ Viewer nhưng chưa đổi stamp");
- sau khi commit, role không còn → các lần sau không làm gì, không tra email nữa, nên một tài khoản thật dùng lại địa chỉ demo sau này không bị khoá.

## Invariants

1. Không tài khoản nào được thêm quyền ngoài quyết định trên: chỉ thành viên role Viewer (không phải demo) mới được thêm Reviewer. Tài khoản demo không có vai trò nào sau chuyển đổi (gỡ **mọi** vai trò, kể cả Reviewer/Admin nếu có).
2. Demo được nhận ra **chỉ** khi: role Viewer còn tồn tại, user là thành viên role Viewer, và email chuẩn hoá trùng `ReviewerEmail` chuẩn hoá (`UserManager.NormalizeEmail`). Demo bị khoá (`LockoutEnabled = true`, `LockoutEnd = DateTimeOffset.MaxValue`) và đổi `SecurityStamp`; JWT cũ của nó mất hiệu lực qua kiểm tra session stamp/khoá hiện có (`Program.cs:107-112`, `JwtTokenService` `session_version`).
3. Mọi người dùng bị đổi vai trò hoặc bị khoá đều đổi `SecurityStamp` đúng một lần, trong cùng transaction với thay đổi vai trò. Người không bị đổi giữ nguyên stamp.
4. Idempotent và an toàn đồng thời: chạy lại, hoặc hai lần `SeedAsync` song song trên cùng DB, cho cùng kết quả; không lỗi khi role Viewer đã không còn, khi `ReviewerEmail` trống, hoặc khi không có user demo (không tạo mới).
5. Sau khi chạy: bảng role không còn `Viewer`; không người dùng nào còn vai trò Viewer.
6. Quyền của Admin/ContentManager/Reviewer và của principal không có vai trò trên mọi endpoint không đổi: chỉ xoá chữ `Viewer` khỏi danh sách `Roles`, **không thêm Reviewer vào chỗ nào Viewer từng có mà Reviewer chưa có** (ví dụ `SocialConnectionController` `Admin,ContentManager,Viewer` → `Admin,ContentManager`; ClientApp `platforms`). Hệ quả có chủ đích: tài khoản Viewer cũ sau khi thành Reviewer mất quyền xem mục kết nối kênh/Platforms như mọi Reviewer.
7. Admin không thể tạo/gán vai trò Viewer qua API quản lý tài khoản (`UserAdministrationService.AccountRoles`) — gửi `Viewer` → lỗi validation như vai trò không hợp lệ hiện có.
8. Giao diện CrmApp không hiện nút ghi cho người không có quyền chăm sóc: `isReadOnly` được định nghĩa dương là `!canCare` (trước đây `isViewer && !canCare`), nên người không vai trò vẫn bị ẩn nút ghi như Viewer trước đây.
9. Không đọc `.env`, `appsettings.Production.json` hay tệp bí mật; không log email/mật khẩu demo.

## Acceptance criteria

- AC1: DB có V (Viewer), VA (Viewer + Admin), VR (Viewer + Reviewer), D (Viewer + Reviewer, email = ReviewerEmail khác hoa thường), R (Reviewer), A (Admin), N (không vai trò). Chạy `IdentitySeeder.SeedAsync` → V = {Reviewer}; VA = {Admin, Reviewer}; VR = {Reviewer} (không trùng); D = {} và `LockoutEnabled = true`, `LockoutEnd = MaxValue`; R, A, N giữ vai trò và SecurityStamp; stamp của V, VA, VR, D đổi; `AspNetRoles` không còn `Viewer`.
- AC2: Chạy `SeedAsync` lần hai → không lỗi, không đổi gì (vai trò và stamp mọi user giống sau lần 1).
- AC3 (email dùng lại): sau AC1, xoá D, tạo user thường E (Reviewer) với email = ReviewerEmail, chạy `SeedAsync` → E không bị khoá, không đổi vai trò/stamp (role Viewer đã không còn).
- AC4: `ReviewerEmail` trống, có V (Viewer) → V = {Reviewer}; không tạo user demo. `ReviewerEmail` có giá trị nhưng không có user → không tạo user demo (khác hành vi cũ). Demo tồn tại nhưng **không** thuộc Viewer (ví dụ Admin đã đổi thành Reviewer trước đó) → không đụng tới (ghi chú vận hành, xem Task 4).
- AC5 (nguyên tử): fixture thêm một `SaveChangesInterceptor` vào `AppDbContext` của test, ném lỗi khi lưu thay đổi xoá role `Viewer` (bước cuối). Dữ liệu AC1 → `SeedAsync` ném lỗi; đọc lại bằng scope mới: mọi user giữ nguyên vai trò, stamp, trạng thái khoá như trước; role Viewer còn. Gỡ interceptor, chạy lại → kết quả như AC1.
- AC6 (đồng thời): hai `SeedAsync` song song (hai scope, cùng DB Testcontainers) trên dữ liệu AC1 → cả hai hoàn tất không lỗi; kết quả như AC1; stamp mỗi user bị đổi chỉ khác stamp ban đầu và giống nhau giữa sau-lần-1 và sau-cả-hai (không đổi hai lần).
- AC7 (JWT thật): dựng host `WebApplicationFactory<Program>` trên một DB test riêng theo mẫu `JwtSessionInvalidationPipelineTests` (host chạy `IdentitySeeder` lúc khởi động, nên dữ liệu legacy phải được tạo **sau** khi host đã khởi động): tạo role Viewer + user V (Viewer) + demo D (Viewer, email = ReviewerEmail cấu hình của fixture), đăng nhập lấy JWT thật của V và D, gọi một endpoint CRM đọc mà Viewer từng được phép (ví dụ quick replies) → **403** (bản mới không còn cho Viewer, JWT vẫn hợp lệ); gọi `IdentitySeeder.SeedAsync(host.Services)` trên cùng DB → cùng JWT của V và D ở cùng endpoint → **401** (stamp đổi/khoá); đăng nhập lại: V thành công và JWT mới gọi endpoint Reviewer được, D đăng nhập bị từ chối (khoá).
- AC8: POST tạo tài khoản / đổi vai trò với `role = "Viewer"` → 400 như vai trò không hợp lệ.
- AC9: `git grep -nwi viewer -- src tests` (theo ranh giới từ, không khớp `Reviewer`) chỉ còn: hằng `LegacyViewerRole`, test chuyển đổi, chú thích lịch sử có chủ đích. Không còn `Viewer` trong `[Authorize(Roles=...)]`, hằng `Readers`, `AccountRoles`, `DefaultRoles`, README API.
- AC10 (test quyền backend): mọi test hiện có "Viewer bị 403 khi ghi" **không bị xoá**: đổi principal thành người đã xác thực nhưng không có vai trò ghi tương ứng (Reviewer nếu endpoint chỉ cho Admin/ContentManager; người không vai trò nếu endpoint cho cả Reviewer) và vẫn kỳ vọng 403. Test "Viewer đọc được" → đổi sang Reviewer đọc được **chỉ ở endpoint Reviewer vốn đã đọc được**; ở endpoint Reviewer không được (ví dụ SocialConnection) → test Reviewer 403. Ca 401 (JWT hết hiệu lực) tách riêng khỏi 403. Ma trận `CrmEndpointRoleMatrixTests`/`CrmEndpointRoleSuccessMatrixTests`: bỏ Viewer khỏi danh sách vai trò; thêm luật: không `Roles` nào chứa `Viewer`.
- AC11 (CrmApp): không còn tuỳ chọn Viewer khi tạo/sửa tài khoản; vai trò mặc định khi tạo mới là `Reviewer`; `useAuth` không còn `isViewer`; `isReadOnly = !canCare`. Test: `roles = []` → `isReadOnly = true` và `RoleGuard` ẩn nút ghi; `ScheduledMessageList` không hiện thao tác tin chờ; `OpportunityCard` `draggable=false`; không phát request ghi khi bấm (nếu có nút). `roles = ['Reviewer']` → `isReadOnly = false`. Vitest, lint, `vite build` pass.
- AC12 (ClientApp): bỏ `VIEWER` khỏi `permissions.js`, `routeRoles.js`, `dashboardLayout.js`. Kỳ vọng sau khi bỏ: `platforms` = [Admin, ContentManager]; `jobs`/`comments`/`messages` = [Admin, ContentManager, Reviewer]; ô Platforms ở dashboard ẩn với Reviewer; các hàm trong `permissions.js` trả như cũ cho Admin/ContentManager/Reviewer. Test mỗi vai trò × mỗi route/hàm. test/lint/build ClientApp pass.
- AC13: toàn bộ test backend pass.

## Task 1 — Backend: chuyển đổi dữ liệu trong seeder

**Files:** `src/Backend.Infrastructure/Data/IdentitySeeder.cs`, `src/Backend.Application/Shared/JwtSettings.cs` (chú thích `SeedSettings.ReviewerEmail/ReviewerPassword`: nay chỉ dùng để nhận ra demo cũ khi chuyển đổi; mật khẩu không còn dùng), test mới `tests/Backend.Tests/Modules/Users/IdentitySeederViewerRemovalTests.cs` (Testcontainers PostgreSQL theo mẫu test Users hiện có) và test AC7 (theo mẫu `JwtSessionInvalidationPipelineTests`).

- `DefaultRoles = ["Admin", "ContentManager", "Reviewer"]`; `public const string LegacyViewerRole = "Viewer"`.
- `SeedAsync`: lấy `AppDbContext` cùng scope → `BeginTransactionAsync` → `pg_advisory_xact_lock(772019845501)` → tạo role mặc định còn thiếu → seed Admin (như cũ) → `RetireViewerRoleAsync` → commit.
- `RetireViewerRoleAsync`: `FindByNameAsync(LegacyViewerRole)`; null → return. Lấy `GetUsersInRoleAsync`. Với mỗi user: nếu `ReviewerEmail` có giá trị và `user.NormalizedEmail == NormalizeEmail(ReviewerEmail.Trim())` → gỡ mọi vai trò (`GetRolesAsync` + `RemoveFromRolesAsync`), `SetLockoutEnabledAsync(true)`, `SetLockoutEndDateAsync(MaxValue)`; ngược lại → `AddToRoleAsync(Reviewer)` nếu chưa có, `RemoveFromRoleAsync(Viewer)`. Sau đó `UpdateSecurityStampAsync`. Cuối cùng `DeleteAsync(role Viewer)`.
- Bỏ seed user demo. Mọi `IdentityResult` không thành công → `InvalidOperationException` (không chứa mật khẩu, không chứa email demo).
- Test: AC1–AC7.

## Task 2 — Backend: bỏ Viewer khỏi quyền endpoint và quản lý tài khoản

**Files:** mọi controller trong `git grep -lw Viewer -- src/Backend.Api` (Crm Customers/Inbox/Opportunities/OpportunityStage/QuickReplies/Reminders/MockMessaging, MediaFolder, SocialConnection, Users chú thích), `src/Backend.Application/Modules/Users/Application/UserAdministrationService.cs`, chú thích `ZaloPersonalPairingContracts.cs:52`, `src/Backend.Api/README.md`, các test trong `tests/Backend.Tests` có từ Viewer.

- Xoá `Viewer` khỏi danh sách `Roles` / hằng `Readers`; không thêm vai trò khác (invariant 6).
- `AccountRoles = ["Admin", "ContentManager", "Reviewer"]`.
- Test: AC8, AC10.

## Task 3 — CrmApp và ClientApp

**Files:** `CrmApp/src/auth/useAuth.js`, `CrmApp/src/auth/RoleGuard.jsx` (nếu cần), `CrmApp/src/layouts/CrmLayout.jsx` (khi không có role: nhãn trung tính "Chưa có vai trò", không hiện "Viewer"), `CrmApp/src/features/settings/components/UserAccountsSettings.jsx`, `CrmApp/src/features/settings/SettingsFeature.jsx`, `CrmApp/src/features/inbox/components/InboxDetail.jsx` (banner "Chỉ đọc" nếu còn: hiện theo `isReadOnly`, chữ không nhắc Viewer), `ScheduledMessageList.jsx`, `OpportunitiesFeature.jsx`, test CrmApp có từ Viewer; `ClientApp/src/shared/auth/permissions.js`, `ClientApp/src/app/router/routeRoles.js`, `ClientApp/src/modules/dashboard/utils/dashboardLayout.js` và test.

- Rà **mọi** nơi dùng `isReadOnly` (`git grep -n isReadOnly -- CrmApp/src`) — các nơi này giữ nguyên cách dùng; chỉ định nghĩa trong `useAuth` đổi (invariant 8).
- Test CrmApp dùng Viewer để kiểm "ẩn nút ghi" → đổi sang `roles = []`, giữ nguyên kỳ vọng.
- Test: AC11, AC12. Chạy: `npx vitest run`, `npm run lint`, `npx vite build` trong CrmApp; `npm test`, `npm run lint`, `npm run build` trong ClientApp.

## Task 4 — Tài liệu vận hành

**Files:** `docs/DEPLOYMENT.md` (mục biến `Seed__ReviewerEmail/ReviewerPassword`), `src/Backend.Api/appsettings.json` (chỉ đối chiếu; giữ khoá rỗng), README API.

- Ghi: vai trò Viewer đã bỏ; lần triển khai đầu tiên của bản này **phải giữ nguyên** `Seed__ReviewerEmail` đúng email demo cũ để seeder nhận ra và khoá demo (nếu bỏ biến sớm, demo bị chuyển thành Reviewer như Viewer thường). Sau lần đó có thể xoá cả hai biến; `ReviewerPassword` không còn dùng.
- Ghi: triển khai theo kiểu dừng bản cũ rồi chạy bản mới. **Trước khi quay lại bản cũ**: bỏ hoặc để trống `Seed__ReviewerPassword` trong cấu hình hiệu lực (bản cũ chỉ tạo demo khi có cả email lẫn mật khẩu — `IdentitySeeder.cs:42` cũ; nếu demo đã bị xoá mà còn mật khẩu, bản cũ tạo lại demo với vai trò Viewer). Có thể giữ email. Khi đó bản cũ chỉ tạo lại role Viewer rỗng; bản mới lần sau xoá lại role rỗng đó. Khuyến nghị xoá `Seed__ReviewerPassword` ngay khi triển khai bản này vì bản mới không dùng nó.
- Ghi: cần cho bên ngoài kiểm tra → Admin tạo tài khoản tạm với vai trò cụ thể và khoá sau khi xong.

## Kiểm chứng chung

- `git grep -nwi viewer -- src tests CrmApp/src ClientApp/src docs/DEPLOYMENT.md` chỉ còn: `LegacyViewerRole`, test chuyển đổi, chú thích lịch sử có chủ đích, và mục ghi chú chuyển đổi trong DEPLOYMENT. Tìm thêm `isViewer`, `ROLES.VIEWER`, `ReviewerPassword` để phân loại.
- Toàn bộ `dotnet test tests/Backend.Tests/Backend.Tests.csproj` pass.

## Ngoài phạm vi / ghi chú

- Nhánh bảng bên chưa merge (`claude/zalo-bang-ben`, `claude/zalo-ban-do`) có thêm `Viewer` trong `CrmZaloPanelController.Readers`, `ZaloPanelController.ReaderRoles`, `ZaloPersonalController` panel-grants và test. Sau khi nhánh này được duyệt, sửa riêng trên các nhánh đó (cùng quy tắc: xoá Viewer khỏi danh sách).
- Người dùng bị chuyển phải đăng nhập lại (SecurityStamp đổi).
