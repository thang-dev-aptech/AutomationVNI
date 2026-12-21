# Bỏ vai trò Viewer — kế hoạch triển khai

**Mục tiêu:** Bỏ hẳn vai trò `Viewer` khỏi toàn hệ thống (backend, CrmApp, ClientApp). Hệ thống chỉ còn ba vai trò: `Admin`, `ContentManager`, `Reviewer`.

**Quyết định của chủ dự án (2026-12-21):**
- Bỏ Viewer vì "app là CRM thì cần chỉ xem làm gì".
- Các tài khoản đang là Viewer chuyển sang `Reviewer`.
- Bỏ ở toàn hệ thống, cả phần nội dung (ClientApp: thư viện media, kết nối kênh), không chỉ CRM.
- Tài khoản demo cho bên thứ ba (cấu hình `SeedSettings.ReviewerEmail`, trước đây seed với vai trò Viewer cho TikTok App Review) bị **khoá** và seeder không tạo nó nữa. Nếu cần cho bên ngoài kiểm tra, Admin tự tạo tài khoản tạm.

**Cách làm:** chuyển đổi dữ liệu ở `IdentitySeeder` (chạy khi khởi động, sau `MigrateBackendDatabaseAsync`, trước khi app nhận request — `Program.cs:257-263`), không dùng EF migration. Lý do: chỉ seeder đọc được `ReviewerEmail` để nhận ra tài khoản demo, và phải khoá demo **trước** khi chuyển các Viewer còn lại sang Reviewer.

## Invariants

1. Không có tài khoản nào được thêm quyền ngoài quyết định trên: chỉ người đang có vai trò Viewer mới được thêm Reviewer; tài khoản demo không bao giờ có Reviewer.
2. Tài khoản demo bị khoá (`LockoutEnd = DateTimeOffset.MaxValue`, đổi `SecurityStamp`) trước bất kỳ bước chuyển vai trò nào; JWT cũ của nó mất hiệu lực qua kiểm tra session stamp hiện có (`IUserSessionStampReader`).
3. Mọi người dùng bị đổi vai trò đều được đổi `SecurityStamp` (JWT cũ mang claim Viewer không dùng tiếp; thẻ bảng bên cũ cũng hỏng vì gắn SecurityStamp).
4. Chuyển đổi idempotent: chạy seeder nhiều lần cho cùng kết quả; không lỗi khi role Viewer đã không còn, khi `ReviewerEmail` trống, hoặc khi tài khoản demo không tồn tại (không tạo mới).
5. Sau khi chạy: bảng role không còn `Viewer`; không người dùng nào còn vai trò Viewer.
6. Quyền của Admin/ContentManager/Reviewer trên mọi endpoint không đổi (chỉ bỏ chữ `Viewer` khỏi danh sách `Roles`).
7. Admin không thể tạo/gán vai trò Viewer qua API quản lý tài khoản (`UserAdministrationService.AccountRoles`) — gửi `Viewer` → lỗi validation như vai trò không hợp lệ hiện có.
8. Không đọc `.env`, `appsettings.Production.json` hay tệp bí mật; không log email/mật khẩu tài khoản demo ngoài mức log hiện có.

## Acceptance criteria

- AC1: DB có user V (Viewer), user D (Viewer, email = ReviewerEmail), user R (Reviewer), user A (Admin). Chạy `IdentitySeeder.SeedAsync` → V có đúng vai trò Reviewer (không còn Viewer); D bị khoá (`LockoutEnd = MaxValue`), không có vai trò nào (gỡ Viewer, **không** thêm Reviewer); R, A giữ nguyên vai trò và SecurityStamp; SecurityStamp của V và D đổi; role `Viewer` không còn trong `AspNetRoles`.
- AC2: Chạy `SeedAsync` lần hai → không lỗi, không đổi gì thêm (SecurityStamp V, D giữ như sau lần 1).
- AC3: `ReviewerEmail` trống, có user V (Viewer) → V thành Reviewer; không tạo user demo.
- AC4: `ReviewerEmail` có giá trị nhưng chưa có user đó → không tạo user demo (khác hành vi cũ).
- AC5: User V vừa là Viewer vừa là Reviewer → chỉ còn Reviewer, không trùng.
- AC6: JWT cấp cho user mang vai trò Viewer trước khi chuyển → sau chuyển bị 401 (stamp đổi) ở một endpoint CRM đọc.
- AC7: POST tạo tài khoản / đổi vai trò với `role = "Viewer"` → 400 như vai trò không hợp lệ.
- AC8: Không còn chuỗi `"Viewer"` trong `[Authorize(Roles=...)]`, hằng `Readers`/`ReaderRoles`, `UserAdministrationService.AccountRoles`, `IdentitySeeder.DefaultRoles` (trừ hằng tên vai trò cũ dùng cho chuyển đổi), và README API. Kiểm bằng `git grep -n "Viewer" -- src` chỉ còn hằng chuyển đổi và chú thích lịch sử.
- AC9: CrmApp: không còn tuỳ chọn Viewer khi tạo/sửa tài khoản; mặc định vai trò khi tạo mới là `Reviewer`; bỏ nhánh "Chế độ Chỉ đọc (Viewer)"; `useAuth` không còn `isViewer` (hoặc luôn false) — các nút ghi hiển thị theo `canCare`/vai trò thật như hiện có. Vitest, lint, build (`vite build`) pass.
- AC10: ClientApp: bỏ `VIEWER` khỏi `shared/auth/permissions.js` và mọi chỗ dùng; build/lint/test của ClientApp pass.
- AC11: Toàn bộ test backend pass; ma trận vai trò (`CrmEndpointRoleMatrixTests`, `CrmEndpointRoleSuccessMatrixTests`) cập nhật: bỏ cột/hàng Viewer; nếu ma trận có luật kiểm "Viewer chỉ đọc" thì thay bằng luật kiểm chuỗi `Viewer` không xuất hiện trong mọi `Roles`.

## Task 1 — Backend: chuyển đổi dữ liệu trong seeder

**Files:** `src/Backend.Infrastructure/Data/IdentitySeeder.cs`, `src/Backend.Application/Shared/JwtSettings.cs` (chỉ sửa chú thích `SeedSettings.ReviewerEmail`: nay là tài khoản demo cũ cần khoá), test mới `tests/Backend.Tests/Modules/Users/IdentitySeederViewerRemovalTests.cs` (Testcontainers PostgreSQL theo mẫu test Users hiện có).

- `DefaultRoles = ["Admin", "ContentManager", "Reviewer"]`; `const string LegacyViewerRole = "Viewer"`.
- Thứ tự trong `SeedAsync`: tạo role mặc định → seed Admin → `RetireLegacyDemoAsync` (nếu `ReviewerEmail` có giá trị và user tồn tại: khoá, gỡ Viewer, đổi SecurityStamp; không tạo user) → `MigrateViewersAsync` (mỗi user trong Viewer: thêm Reviewer nếu chưa có, gỡ Viewer, đổi SecurityStamp; dùng `UserManager`) → nếu role Viewer tồn tại và không còn user nào thì xoá role.
- Bỏ dòng seed user demo với vai trò Viewer.
- Lỗi `IdentityResult` không thành công → `InvalidOperationException` như mẫu hiện có (không ghi mật khẩu).
- Test: AC1–AC6.

## Task 2 — Backend: bỏ Viewer khỏi quyền endpoint và quản lý tài khoản

**Files:** mọi controller trong `git grep -l "Viewer" -- src/Backend.Api` (Crm Customers/Inbox/Opportunities/OpportunityStage/QuickReplies/Reminders/MockMessaging, MediaFolder, SocialConnection, Users chú thích), `src/Backend.Application/Modules/Users/Application/UserAdministrationService.cs`, chú thích `ZaloPersonalPairingContracts.cs:52`, `src/Backend.Api/README.md`, các test trong `tests/Backend.Tests` có chữ Viewer.

- Xoá `Viewer` khỏi danh sách `Roles` / hằng `Readers`; không thêm/bớt vai trò khác.
- `AccountRoles = ["Admin", "ContentManager", "Reviewer"]`.
- Test: những ca kiểm "Viewer đọc được" → đổi thành Reviewer đọc được (giữ ý nghĩa: vai trò thấp nhất còn lại đọc được); những ca kiểm "Viewer bị 403 khi ghi" → xoá hoặc đổi thành ca "vai trò Viewer (claim cũ) bị 403 ở cả đọc" ở một endpoint đại diện; thêm AC7.
- Ma trận vai trò: AC11.

## Task 3 — CrmApp và ClientApp

**Files:** `CrmApp/src/auth/useAuth.js`, `CrmApp/src/layouts/CrmLayout.jsx` (vai trò mặc định khi không có role: không hiện "Viewer"; hiện nhãn trung tính, ví dụ "Chưa có vai trò"), `CrmApp/src/features/settings/components/UserAccountsSettings.jsx`, `CrmApp/src/features/settings/SettingsFeature.jsx`, `CrmApp/src/features/inbox/components/InboxDetail.jsx`, `ScheduledMessageList.jsx`, `OpportunitiesFeature.jsx` (chú thích), test CrmApp có chữ Viewer; `ClientApp/src/shared/auth/permissions.js` và chỗ dùng.

- Test CrmApp dùng vai trò Viewer để kiểm "ẩn nút ghi": đổi sang người dùng không có vai trò ghi (roles rỗng) nếu ý nghĩa còn đúng, hoặc xoá nếu chỉ kiểm Viewer.
- Chạy: `npx vitest run`, `npm run lint`, `npx vite build` trong CrmApp; lệnh test/lint/build tương ứng của ClientApp.

## Kiểm chứng chung

- `git grep -n "Viewer" -- src CrmApp/src ClientApp/src tests` chỉ còn: hằng `LegacyViewerRole`, test chuyển đổi, và chú thích lịch sử có chủ đích.
- Toàn bộ `dotnet test tests/Backend.Tests/Backend.Tests.csproj` pass.

## Ngoài phạm vi / ghi chú

- Nhánh bảng bên chưa merge (`claude/zalo-bang-ben`, `claude/zalo-ban-do`) có thêm `Viewer` trong `CrmZaloPanelController.Readers`, `ZaloPanelController.ReaderRoles`, `ZaloPersonalController` panel-grants và test. Sau khi nhánh này được duyệt, sửa riêng trên các nhánh đó (cùng quy tắc: xoá Viewer khỏi danh sách).
- Người dùng bị chuyển phải đăng nhập lại (SecurityStamp đổi).
