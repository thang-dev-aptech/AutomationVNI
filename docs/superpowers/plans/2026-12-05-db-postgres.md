# DB-POSTGRES-01 — Kế hoạch triển khai

> Thực thi: Codex làm trực tiếp từng task trong worktree `AutomationVNI-wt/postgres`, nhánh `db/postgres`. Claude Code
> review độc lập sau mỗi task. Nguồn sự thật cho contract là PCS `AutomationVNI` R-060
> (`72d76b6f-7571-48c7-b502-a1b22ab2e9a5`), AC-1..AC-6.

**Goal:** chuyển toàn bộ app (production, dev, test) từ SQLite sang PostgreSQL bản mới nhất, không mất dữ liệu,
không đổi hành vi.

**Architecture:** Npgsql chỉ nằm ở `Backend.Infrastructure`. Bộ migration mới chỉ gồm một migration nền
`PostgresBaseline`. Collation ICU thay cho collation tự cài trên SQLite. Một converter toàn cục ép mọi `DateTime` về
UTC. Test chạy Postgres thật bằng Testcontainers, mỗi lớp test có một database riêng sao từ template. Chuyển dữ liệu
dùng một công cụ riêng (ADO SQLite → Npgsql binary COPY).

**Tech Stack:** .NET 10, EF Core 10, Npgsql.EntityFrameworkCore.PostgreSQL 10.x, Testcontainers.PostgreSql, xUnit,
Docker, PostgreSQL major mới nhất (kiểm lúc làm).

**Spec:** `docs/superpowers/specs/2026-12-05-db-postgres-design.md`. Đọc spec trước khi làm.

## Global Constraints

- Không đổi schema nghiệp vụ: không thêm hoặc bỏ cột, không thêm FK. Namespace giữ nguyên.
- Assembly production không tham chiếu `Microsoft.Data.Sqlite*` hay `Microsoft.EntityFrameworkCore.Sqlite*`. Npgsql
  chỉ ở Infrastructure. Application chỉ dùng EF Core và EF Relational.
- Mọi `DateTime` lưu `timestamp with time zone` dưới dạng UTC. Không bật `Npgsql.EnableLegacyTimestampBehavior`.
- Tên collation: `vi_icu` (`icu`, `vi-VN`, deterministic) và `ci_icu` (`icu`, `und-u-ks-level2`, nondeterministic).
- Gate test: `compare-trx.py --baseline docs/arch/db-postgres/baseline.trx --rename-map docs/arch/db-postgres/rename-map.txt`
  exit 0, 0 fail, 0 skip.
- Không đọc `.env.production` hay `appsettings.Production.json`. Không đụng file DB gốc trong
  `backend/Data` hay `src/Backend.Api/Data`: chỉ dùng bản sao.
- Không push, không merge. Commit do coordinator làm (Codex không ghi được `.git`).
- Log và artifact đặt ở `~/.local/share/pcs-runner/db-postgres/` (không đặt ở `/tmp`, vì là tmpfs dễ đầy).

## Review Focus

1. Cột `DateTime` cố ý lưu giờ Việt Nam: converter sẽ coi giá trị đó là UTC. Bảng rà 67 thuộc tính (AC-3) phải chỉ
   ra từng cột, kèm test riêng cho cột lưu giờ địa phương nếu có.
2. Chuỗi rỗng và NULL trong unique index có filter: SQLite và Postgres đều coi NULL là khác nhau, nhưng filter viết
   lại sai tên cột thì index biến mất mà không báo lỗi. Có test kiểm mọi filter tham chiếu đúng cột có thật (Task 1,
   bước 1).
3. Guid chữ thường hoặc chữ hoa trong dữ liệu SQLite cũ: công cụ chuyển phải parse được cả hai (Task 3, test chuyển
   kiểu).
4. Ngày giờ SQLite lưu ở nhiều định dạng (`yyyy-MM-dd HH:mm:ss`, có hoặc không có `.fffffff`, có hoặc không có
   offset): bộ chuyển kiểu phải nhận đủ (Task 3).
5. Mất kết nối Docker khi chạy test: bộ test phải fail rõ ràng, không skip (Task 1, fixture).

---

### Task 0 (coordinator): Baseline test

- [ ] Chép `~/.local/share/pcs-runner/arch-onion-05b/review-4018ce8/t.trx` (1256 pass ở 4018ce8) vào
  `docs/arch/db-postgres/baseline.trx`. Tạo `docs/arch/db-postgres/rename-map.txt` rỗng. Commit.

### Task 1: Provider Postgres, model, migration nền và test trên Postgres (AC-1, AC-2, AC-3)

Một task duy nhất, vì đổi provider làm hỏng ngay mọi test SQLite: không thể review riêng phần đổi provider khi
không có test xanh. Bên trong task nên chia nhiều commit nhỏ theo các bước dưới.

**Files:**
- Modify: `src/Backend.Infrastructure/Backend.Infrastructure.csproj` (bỏ Sqlite, thêm Npgsql EF 10.x)
- Modify: `src/Backend.Infrastructure/Data/PersistenceRegistration.cs`, `src/Backend.Infrastructure/Data/AppDbContext.cs`
  (collation, `HasFilter`, `HasColumnType`, bỏ `SqliteVietnameseCollation`, `ConfigureConventions` cho `DateTime`)
- Modify: `src/Backend.Infrastructure/Modules/Crm/QuickReplies/Infrastructure/CrmQuickReplyConfiguration.cs` (`ci_icu`)
- Modify: `src/Backend.Application/Modules/SocialChannel/PageOrdering.cs` (`VietnameseCollation = "vi_icu"`)
- Modify: 4 chỗ bắt `SqliteException`: `CampaignGenerationService`, `FullMediaPipelineService`, `EfCrmOpportunityStore`,
  `EfCrmQuickReplyStore`
- Create: `src/Backend.Infrastructure/Data/DbErrors.cs`, `src/Backend.Infrastructure/Data/UtcDateTimeConverter.cs`
- Move: `src/Backend.Infrastructure/Migrations/*` → `docs/arch/sqlite-migrations-archive/` (git mv, không compile)
- Create: `src/Backend.Infrastructure/Migrations/<ts>_PostgresBaseline.cs` (+ Designer, ModelSnapshot) bằng `dotnet ef migrations add`
- Modify: `src/Backend.Api/appsettings.json`, `appsettings.Development.json` (connection string Postgres dev, không secret thật)
- Create: `docker-compose.dev.yml` (service `postgres` cổng `127.0.0.1:5432`, volume `vni-pg-dev`)
- Create: `tests/Backend.Tests/Infrastructure/PostgresTestDatabase.cs` (fixture), `tests/Backend.Tests/Data/Postgres/*Tests.cs`
- Modify: `tests/Backend.Tests/Backend.Tests.csproj` (bỏ Sqlite, thêm Testcontainers.PostgreSql), 98 file test đang
  dùng `UseSqlite`, `ProjectLayerTests.cs`, `EfModelDriftTests.cs`
- Modify: `src/Backend.Infrastructure/Shared/Backup/DatabaseBackupService.cs` và test của nó. `VACUUM INTO` không chạy
  trên Postgres, nên phần sao lưu phải đổi luôn trong task này (bước 7).

**Interfaces (Produces):**
- `public static class DbErrors { public static bool IsUniqueViolation(DbUpdateException ex); }`: true khi
  `ex.InnerException is PostgresException { SqlState: "23505" }`.
- `internal sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>` (và bản `DateTime?`), đăng ký trong
  `AppDbContext.ConfigureConventions`. Ghi: `Utc` giữ nguyên, `Unspecified` thì `SpecifyKind(Utc)`, `Local` thì
  `ToUniversalTime()`. Đọc: `SpecifyKind(Utc)`.
- `public sealed class PostgresTestDatabase : IAsyncLifetime`, với `DbContextOptions<AppDbContext> Options` và
  `string ConnectionString`. Một `PostgreSqlContainer` dùng chung cho cả lần chạy (static lazy). Template
  `vni_template` được migrate một lần, rồi mỗi instance tạo `CREATE DATABASE t_<guid> TEMPLATE vni_template` và
  `DROP … WITH (FORCE)` khi dispose. Docker không chạy thì ném lỗi, không skip.
- Hằng `PageOrdering.VietnameseCollation = "vi_icu"`.

- [ ] **Bước 1, test trước:** viết `tests/Backend.Tests/Data/Postgres/PostgresBehaviorTests.cs` với các ca (a)–(f)
  đúng như AC-3, cộng thêm `AllIndexFiltersReferenceExistingColumns` (duyệt `IEntityType.GetIndexes()`, parse các
  định danh trong ngoặc kép của `GetFilter()`, rồi assert từng định danh là tên cột của entity). Viết thêm ca âm cho
  `ProjectLayerTests`: XML giả có `Microsoft.EntityFrameworkCore.Sqlite` trong Application thì detector báo vi phạm.
- [ ] **Bước 2:** chạy hai test trên và xác nhận chúng fail (chưa có fixture hoặc chưa có Npgsql).
- [ ] **Bước 3:** đổi provider, collation, filter, kiểu cột và converter; thêm `DbErrors` và sửa 4 chỗ bắt lỗi.
  `vi_lower` map sang `lower`. Sửa các comment còn nói về SQLite (`SQLITE_BUSY`, TEXT Guid, …) cho đúng sự thật
  mới, nhưng giữ nguyên logic chạy tuần tự (spec 5.5).
- [ ] **Bước 4:** `git mv` các migration cũ sang archive, rồi `dotnet ef migrations add PostgresBaseline --project
  src/Backend.Infrastructure --startup-project src/Backend.Api`. Kiểm migration có `CREATE COLLATION` cho cả hai
  collation (qua `modelBuilder.HasCollation`).
- [ ] **Bước 5:** viết fixture. Chuyển 98 file test sang fixture, chỉ đổi phần dựng context: giữ nguyên tên test và
  assert. Viết lại `EfModelDriftTests` theo `HasPendingModelChanges()`. Đổi tên
  `UserWriteDuringHeldAiCall_NoSqliteBusy` thành `UserWriteDuringHeldAiCall_NotBlocked` và thêm dòng đó vào
  `rename-map.txt`.
- [ ] **Bước 6:** rà 67 thuộc tính `DateTime` và 2 chỗ dùng `DateTime.Now`. Ghi bảng kết quả vào
  `docs/arch/db-postgres/datetime-audit.md` (thuộc tính, nơi gán, UTC hay giờ VN, có cần xử lý không).
- [ ] **Bước 7:** `DatabaseBackupService` chuyển sang `pg_dump -Fc` theo spec 5.6 (mật khẩu truyền qua biến
  `PGPASSWORD` của tiến trình con). Test chạy sao lưu trên database của fixture rồi `pg_restore` vào database rỗng,
  số dòng phải bằng nhau. Cần `pg_dump` trên máy dev: nếu máy không có, chạy `pg_dump` bên trong container
  Testcontainers bằng `ExecAsync` (chỉ trong test).
- [ ] **Bước 8:** cập nhật `ProjectLayerTests` theo AC-1.
- [ ] **Bước 9, verify:** `docker compose -f docker-compose.dev.yml up -d`, rồi:
  - `dotnet build AutomationVNI.slnx`: 0 lỗi;
  - `dotnet test tests/Backend.Tests --logger "trx;LogFileName=…"`: 0 fail, 0 skip;
  - `compare-trx.py …`: exit 0;
  - `dotnet ef migrations list`: đúng 1 migration;
  - quét `UseSqlite|SqliteConnection` trong `tests/Backend.Tests` và `src/`: phải ra rỗng.
- [ ] **Bước 10:** báo cáo cho coordinator commit (Codex không commit được).

### Task 2: Docker, compose, tài liệu deploy (AC-5)

**Files:** `Dockerfile` (cài `postgresql-client-<major>` từ PGDG ở stage runtime), `docker-compose.yml`
(`extra_hosts: host.docker.internal:host-gateway`, giữ volume `vni-data`), `.env.example`, `docs/DEPLOY_VPS.md`
(tạo role và database, `listen_addresses`/`pg_hba` cho dải mạng Docker, runbook cutover và quay lại theo spec
5.10), `src/Backend.Api/README.md`, `Readme.md`.

**Interfaces (Consumes):** `DatabaseBackupService` ở Task 1, bước 7.

- [ ] **Bước 1:** sửa các file trên.
- [ ] **Bước 2, verify (không VPS):**
  - `docker build -t vni-automation:pg .`;
  - dựng `docker network` tạm cùng container `postgres:<major>`, chạy image 2 lần với
    `ConnectionStrings__Default` trỏ vào đó và `Jwt__SecretKey` ngẫu nhiên:
    - lần 1 áp `PostgresBaseline`, lần 2 không còn migration chờ;
    - `GET /` và `/api/news-public/zalo-feed` đều 200;
  - trong container: `pg_dump --version` có major ≥ major server;
  - gọi `POST` sao lưu (theo `BackupController`, dùng token admin dev seed) và kiểm file `.dump` được tạo;
  - `docker logs` và `docker top` không chứa mật khẩu.
- [ ] **Bước 3:** báo cáo cho coordinator commit.

### Task 3: Công cụ chuyển dữ liệu (AC-4)

**Files:** `tools/Backend.DataMigration/Backend.DataMigration.csproj` (thêm vào slnx; tham chiếu Infrastructure để
chạy migration nền; có `Microsoft.Data.Sqlite`; **không** được Backend.Api tham chiếu), `Program.cs`,
`SqliteToPostgresCopier.cs`, `ValueConversions.cs`, `VerificationReport.cs`; test ở
`tests/Backend.Tests/Tools/DataMigration/`.

**Interfaces:**
- CLI `dotnet run --project tools/Backend.DataMigration -- --source <sqlite-file> --target "<npgsql-conn>" --report <path.json>`.
  Exit 0 khi khớp hết; exit 2 khi đích không rỗng; exit 3 khi nguồn sai migration; exit 4 khi đối chiếu lệch.
- `static object? ValueConversions.Convert(object? sqliteValue, NpgsqlDbType target)`: Guid nhận cả chữ hoa lẫn chữ
  thường; bool nhận 0/1; ngày nhận các định dạng ở Review Focus #4, kết quả là `DateTime` UTC; bytea nhận `byte[]`.
- Migration cuối mong đợi của nguồn: lấy từ tên file mới nhất trong `docs/arch/sqlite-migrations-archive/`, hardcode
  thành hằng `ExpectedSqliteMigration`.

- [ ] **Bước 1:** viết test chuyển kiểu (bảng các ca ở Review Focus #3 và #4, NULL đi qua giữ NULL) và test từ chối
  khi đích không rỗng. Chạy để thấy fail.
- [ ] **Bước 2:** cài đặt công cụ theo spec 5.9:
  - mở nguồn bằng `Mode=ReadOnly`;
  - COPY binary từng bảng trong một transaction;
  - gọi `setval` cho các sequence;
  - checksum bằng md5 trên chuỗi ghép theo thứ tự khóa chính, tính cùng một công thức trên dữ liệu đã chuyển kiểu
    của nguồn và trên dữ liệu đọc lại từ đích.
- [ ] **Bước 3, verify:**
  - chép DB dev vào `~/.local/share/pcs-runner/db-postgres/copy.db` và ghi sha256;
  - dùng container Postgres tạm làm đích; chạy công cụ: exit 0, báo cáo khớp;
  - chạy lại vào cùng đích: exit 2;
  - so sha256 của bản sao: không đổi;
  - khởi động app vào đích: không còn migration chờ, đăng nhập bằng tài khoản dev seed được, số kênh trả về bằng số
    kênh trên SQLite.
- [ ] **Bước 4:** báo cáo cho coordinator commit.

### Task 4 (coordinator, chỉ khi chủ dự án cho phép): Cutover production (AC-6)

Làm theo runbook trong `docs/DEPLOY_VPS.md`. Agent không đọc secret. Kết quả ghi evidence `manual`.
