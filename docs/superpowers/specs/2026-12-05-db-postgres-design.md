# DB-POSTGRES-01 — Chuyển CSDL từ SQLite sang PostgreSQL

Ngày: 2026-12-05 · Trạng thái: chờ chủ dự án duyệt · Base: nhánh `arch/api-src` (PR #22, 4018ce8)

## 1. Mục đích và lý do

App đang dùng một file SQLite (`/app/Data/vni_automation.db` trên Docker volume). Chủ dự án muốn chuyển sang
PostgreSQL bản mới nhất để tận dụng hạ tầng CSDL sẵn có trên server. App dùng **database riêng**, và chủ dự án
**chấp nhận dừng app một lúc** để chuyển dữ liệu (xác nhận 2026-12-05).

Code hiện có nhiều chỗ né giới hạn của SQLite: một writer duy nhất (`SQLITE_BUSY`), không lưu múi giờ, Guid lưu
dạng TEXT chữ hoa, không có `APPLY`, và collation tiếng Việt phải tự cài. Chuyển sang Postgres bỏ được các giới
hạn đó, nhưng chỉ an toàn khi test chạy trên chính Postgres.

## 2. Mục tiêu, không phải mục tiêu, phản mục tiêu

**Mục tiêu**
- Production, dev và test đều dùng PostgreSQL. Code production không còn tham chiếu SQLite.
- Toàn bộ dữ liệu hiện có được chuyển sang Postgres, không mất dòng nào. Có bước đối chiếu số dòng và checksum
  từng bảng.
- Hành vi nghiệp vụ giữ nguyên: bộ test hiện có (1256) vẫn pass, chạy trên Postgres.
- Sao lưu trong app (`BackupController`, `DatabaseBackupWorker`) vẫn chạy, chuyển sang `pg_dump`.

**Không phải mục tiêu**
- Không đổi schema nghiệp vụ, không thêm hoặc bỏ cột, không thêm FK. Quy ước "không FK constraint" vẫn giữ.
- Không tận dụng tính năng mới của Postgres (FTS, jsonb, pgvector) trong lượt này.
- Không chạy nhiều instance app.

**Phản mục tiêu** (nếu xảy ra thì coi là thất bại, dù code chạy)
- Mất hoặc lệch dữ liệu: token kênh, tài khoản người dùng, lịch đăng.
- Giờ bị lệch: `DateTime` đọc lên sai múi giờ, lịch đăng chạy sai giờ.
- Thứ tự A→Z tiếng Việt, tìm kiếm có dấu, hoặc quy tắc trùng shortcut tin nhắn nhanh (không phân biệt hoa
  thường) bị đổi.
- Không quay lại được SQLite khi cutover gặp sự cố.

## 3. Ràng buộc

- .NET 10 và EF Core 10. Provider: `Npgsql.EntityFrameworkCore.PostgreSQL` 10.x.
- Postgres: bản major mới nhất tại thời điểm triển khai. Kiểm lại lúc làm, khả năng cao là 18 hoặc 19.
  Client `pg_dump` trong image phải cùng major hoặc mới hơn server.
- Kiến trúc 4 project (R-059) giữ nguyên:
  - Npgsql chỉ nằm ở `Backend.Infrastructure`.
  - `Backend.Application` vẫn chỉ được dùng EF Core và EF Relational.
  - `ProjectLayerTests` được cập nhật để cấm `Microsoft.Data.Sqlite` và `*.Sqlite` trong mọi assembly
    production.
- Deploy vẫn qua Jenkins → `docker compose --env-file .env.production up -d --build`. Jenkins không chạy test.
- Secret: connection string Postgres đặt trong `.env.production` trên VPS. Agent không đọc file đó.

## 4. Các hướng đã cân nhắc

| Hướng | Mô tả | Đánh đổi |
|---|---|---|
| **A (đã chọn)** | Chỉ dùng Postgres. Test chạy trên Postgres thật bằng Testcontainers. | Test chậm hơn và cần Docker. Bù lại, test phát hiện đúng lỗi production (múi giờ, collation, mã lỗi trùng khóa). |
| B | Giữ song song SQLite (dev, test) và Postgres (prod). | Phải duy trì hai bộ migration và hai nhánh cấu hình mãi về sau. |
| C | Production dùng Postgres, test vẫn SQLite. | Nhanh, nhưng test pass không chứng minh production chạy đúng. |

Chủ dự án chọn A ngày 2026-12-05.

## 5. Thiết kế

### 5.1 Provider và migration

- `PersistenceRegistration` đổi `UseSqlite` thành `UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__EFMigrationsHistory"))`.
- Bỏ gói `Microsoft.EntityFrameworkCore.Sqlite` khỏi Infrastructure.
- **Bộ migration mới:**
  - Dời 70 migration SQLite (141 file) sang `docs/arch/sqlite-migrations-archive/` để lưu lịch sử. Thư mục này
    không compile. Git vẫn giữ lịch sử của chúng.
  - Sinh một migration nền duy nhất `PostgresBaseline` từ model hiện tại.
  - Lần chạy đầu trên database rỗng, `MigrateAsync()` lúc khởi động tạo toàn bộ schema như hiện nay.
- Collation ICU khai báo trong model, nằm trong migration nền:
  - `vi_icu`: `provider=icu, locale='vi-VN', deterministic=true`, thay collation SQLite "VI".
  - `ci_icu`: `provider=icu, locale='und-u-ks-level2', deterministic=false`, thay `NOCASE` cho
    `CrmQuickReply.Shortcut`. Unique index trên cột dùng collation không tất định vẫn chặn trùng không phân
    biệt hoa thường, đúng như hành vi hiện tại.
- `vi_lower`: trên Postgres, `lower()` xử lý đúng chữ có dấu khi database dùng locale UTF-8 hoặc ICU.
  - `VietnameseDbFunctions.ViLower` được map sang hàm `lower` có sẵn qua `HasDbFunction(...).HasName("lower")`.
  - Bỏ `SqliteVietnameseCollation.Register`.
  - `PageOrdering.VietnameseCollation` đổi thành `"vi_icu"`.
- `HasFilter` (17 chỗ) viết lại theo cú pháp Postgres: định danh trong ngoặc kép, boolean là `false`/`true`.
  - Ví dụ: `"IsDeleted" = false AND "Status" IN (0, 1)`.
  - Một test mới quét model để đảm bảo mọi filter tham chiếu đúng tên cột có thật.
- `HasColumnType("TEXT")` đổi sang `text`. `BLOB` đổi sang `bytea` (cột `Embedding`).

### 5.2 Kiểu dữ liệu

| SQLite | Postgres | Ghi chú |
|---|---|---|
| Guid (TEXT chữ hoa) | `uuid` | Bỏ các chỗ lọc Guid trong bộ nhớ chỉ để né TEXT, nếu test chứng minh còn đúng. |
| bool (INTEGER 0/1) | `boolean` | |
| `DateTime` (TEXT) | `timestamp with time zone` | Xem 5.3 |
| `DateTimeOffset` (Identity `LockoutEnd`) | `timestamp with time zone` | Npgsql chỉ nhận offset 0, nên chuẩn hóa về UTC trước khi ghi. |
| `long SimHash` | `bigint` | |
| `decimal` | `numeric` | |
| `byte[]` | `bytea` | |

### 5.3 Thời gian

Rủi ro lớn nhất. Core có 67 thuộc tính `DateTime`. Npgsql từ chối ghi `DateTime` có `Kind=Unspecified` hoặc
`Kind=Local` vào `timestamptz`.

- **Quyết định (điều phối viên, chủ dự án có thể sửa):** mọi `DateTime` lưu dưới dạng UTC trong `timestamptz`.
- Một `ValueConverter` toàn cục áp qua `ConfigureConventions`:
  - khi ghi: `Unspecified` coi là UTC (đúng với dữ liệu SQLite hiện tại, vốn ghi từ `UtcNow`); `Local` đổi sang
    UTC;
  - khi đọc: luôn trả `Kind=Utc`.
- Không bật `Npgsql.EnableLegacyTimestampBehavior`.
- Rà các chỗ đang sửa offset thủ công vì SQLite: `NewsPublicController` (`published_at`), `PageMetricsController`,
  `UsersService` (lọc `LockoutEnd` phía CLR). Giữ nguyên hành vi đầu ra (chuỗi có offset), bỏ chỗ né nếu test
  chứng minh không còn cần.
- Nếu có cột nào đang cố ý lưu giờ Việt Nam thay vì UTC, converter sẽ hiểu sai cột đó. Người triển khai phải rà
  các chỗ gán giá trị cho từng thuộc tính `DateTime`, rồi ghi kết quả rà vào PR. Cột nào lưu giờ địa phương thì
  chuyển đổi tường minh và có test riêng.
- 2 chỗ dùng `DateTime.Now` được rà riêng. Nếu chúng được lưu xuống CSDL thì đổi sang `UtcNow` hoặc
  `TimeProvider`.

### 5.4 Lỗi trùng khóa

- Thêm helper `DbErrors.IsUniqueViolation(DbUpdateException)` ở Infrastructure. Helper kiểm
  `PostgresException.SqlState == "23505"`.
- Bốn chỗ đang bắt `SqliteException` đổi sang dùng helper:
  - `CampaignGenerationService`
  - `FullMediaPipelineService`
  - `EfCrmOpportunityStore` (2 chỗ)
  - `EfCrmQuickReplyStore`
- Lỗi NOT NULL hoặc CHECK vẫn không được nuốt, giữ đúng ngữ nghĩa đang có (chỉ bỏ qua lỗi trùng khóa).

### 5.5 Đồng thời

- Các chỗ chạy tuần tự để tránh `SQLITE_BUSY` (worker cào tin, PageMetrics) **giữ nguyên trong lượt này**.
  Sửa sang chạy song song là việc khác, không nằm trong phạm vi.
- Cập nhật comment cho đúng sự thật mới.
- Test `UserWriteDuringHeldAiCall_NoSqliteBusy` đổi tên và giữ ý nghĩa: người dùng ghi trong lúc gọi AI không
  bị chặn.

### 5.6 Sao lưu

- `DatabaseBackupService` đổi từ `VACUUM INTO` sang chạy tiến trình `pg_dump -Fc`.
  - Tham số lấy từ connection string; mật khẩu truyền qua `PGPASSWORD` trong môi trường của tiến trình con,
    không đưa vào dòng lệnh.
  - File đầu ra `.dump` nằm cùng thư mục backup hiện tại.
- Quy tắc giữ số bản, worker và controller giữ nguyên.
- Image runtime cài `postgresql-client-<major>` từ kho PGDG.
- Tài liệu có lệnh khôi phục bằng `pg_restore`.

### 5.7 Test (hướng A)

- Thêm `Testcontainers.PostgreSql`. Một container Postgres dùng chung cho cả lần chạy test.
- Fixture `PostgresTestDatabase`:
  - tạo một database template đã migrate một lần;
  - mỗi lớp test tạo database riêng bằng `CREATE DATABASE … TEMPLATE …`, rồi xóa khi xong.
  - Cách này nhanh hơn `EnsureCreated` từng lớp và các lớp không ảnh hưởng nhau.
- Thay 98 file test đang dùng `SqliteConnection(":memory:")` + `UseSqlite` + `EnsureCreated` bằng fixture.
  Đây là sửa cơ học: mỗi file chỉ đổi phần dựng context, không đổi assert.
- Test chuyên cho SQLite được viết lại theo đúng ý định của chúng:
  - `EfModelDriftTests` kiểm model khớp migration nền bằng `HasPendingModelChanges`.
  - Test sao lưu chạy `pg_dump` trên database test.
- Test mới:
  - thứ tự A→Z tiếng Việt;
  - tìm kiếm có dấu không phân biệt hoa thường;
  - shortcut trùng khác hoa thường bị chặn;
  - lưu và đọc `DateTime` ở các `Kind` khác nhau;
  - lỗi trùng khóa được nhận diện.
- Gate so sánh TRX: dùng `compare-trx.py` với baseline lấy ở base. Mọi test cũ phải còn, chỉ được thêm test hoặc
  đổi tên theo rename-map.
- Nếu Docker không chạy, bộ test **fail rõ ràng**, không âm thầm skip.

### 5.8 Dev local

- Thêm `docker-compose.dev.yml` chỉ có service Postgres (cổng `127.0.0.1:5432`, volume riêng).
- `appsettings.Development.json` trỏ tới đó (mật khẩu dev, không phải secret thật).
- Hướng dẫn trong README.

### 5.9 Công cụ chuyển dữ liệu (một lần)

- Project riêng `tools/Backend.DataMigration`. Đây là project duy nhất còn tham chiếu `Microsoft.Data.Sqlite`,
  không vào image production.
- Đọc SQLite bằng ADO thuần và ghi Postgres bằng `COPY … (FORMAT binary)` của Npgsql, theo kiểu cột của bảng
  đích. Không đi qua EF model nên không phụ thuộc cấu hình model.
- Trình tự:
  1. Kiểm SQLite nguồn đang ở đúng migration cuối của bộ cũ. Nếu lệch thì dừng.
  2. Kiểm database đích rỗng. Nếu đã có dữ liệu thì dừng.
  3. Chạy migration nền trên đích.
  4. Mỗi bảng nghiệp vụ và bảng Identity (trừ `__EFMigrationsHistory`, bảng này do migration nền tự ghi): chuyển
     kiểu (TEXT Guid → uuid, 0/1 → boolean, chuỗi ngày → timestamptz theo UTC, BLOB → bytea), rồi COPY.
  5. Cập nhật sequence (`setval`) cho bảng có khóa tăng tự động (ví dụ claims của Identity).
  6. Đối chiếu: số dòng từng bảng, cộng checksum trên khóa chính và một số cột quan trọng. Ghi báo cáo, sai một
     dòng thì exit ≠ 0.
- Chạy thử trên bản sao DB dev trên máy này. Các cột cùng dòng không được đổi giá trị, trừ phần chuẩn hóa định
  dạng.

### 5.10 Deploy và cutover

- `docker-compose.yml`:
  - giữ volume `vni-data` mount ở `/app/Data`: thư mục backup `pg_dump` nằm ở đó, và file SQLite cũ được giữ
    nguyên làm bản để quay lại;
  - `.env.example` thêm `ConnectionStrings__Default=Host=…;Port=5432;Database=vni_automation;Username=vni_app;Password=…`.
- Nơi đặt Postgres. Đề xuất của điều phối viên, chủ dự án xác nhận:
  - nếu server đã có Postgres bản mới nhất: tạo database `vni_automation` và role `vni_app` riêng trên đó.
    Container app nối tới qua `host.docker.internal` (`extra_hosts: host-gateway`). Cấu hình `listen_addresses`
    và `pg_hba` cho dải mạng Docker;
  - nếu chưa: thêm service `postgres:<major>` vào compose, có volume riêng và healthcheck, app `depends_on`.
- Runbook cutover (chủ dự án hoặc agent làm trên VPS, chỉ khi được phép):
  1. Thông báo dừng.
  2. `docker compose stop app`.
  3. Chép file SQLite ra khỏi volume (bản lưu để quay lại).
  4. Chạy công cụ chuyển dữ liệu.
  5. Đọc báo cáo đối chiếu.
  6. Sửa `.env.production`.
  7. Deploy image mới.
  8. Smoke test: đăng nhập, danh sách kênh, inbox, lịch đăng.
- **Quay lại:** đổi `.env.production` về SQLite và chạy image cũ (tag cũ). File SQLite không bị đụng tới. Dữ
  liệu ghi vào Postgres sau cutover sẽ mất khi quay lại, nên phải quyết định quay lại trong cửa sổ smoke test.

## 6. Thứ tự triển khai (đề xuất cho plan)

1. Provider, model và migration nền: 5.1–5.4, cùng cập nhật `ProjectLayerTests`.
2. Hạ tầng test Postgres và chuyển 98 file test: 5.7. Gate: 1256+ test pass, compare-trx exit 0.
3. Sao lưu `pg_dump`, Dockerfile, compose, dev compose, tài liệu: 5.6, 5.8, 5.10. Gate: `docker build` và
   `docker run` với Postgres tạm.
4. Công cụ chuyển dữ liệu, chạy thử trên bản sao DB dev: 5.9.
5. Cutover production: làm riêng, cần chủ dự án cho phép.

Bước 1–4 là một PR (hoặc 2 PR: 1–3 và 4). Bước 5 không có code.

## 7. Phần để người triển khai tự quyết

- Tên lớp và vị trí file của fixture test, helper lỗi và converter.
- Cách gom 98 file test (base class hay `IClassFixture`), miễn chỉ sửa phần dựng context.
- Danh sách cột cụ thể đưa vào checksum đối chiếu, miễn có khóa chính và các cột token, trạng thái, thời gian.

## 8. Câu hỏi mở

- Server hiện có Postgres chưa, và là bản nào? Câu trả lời quyết định chọn nhánh nào ở mục 5.10. Không ảnh
  hưởng bước 1–4.
