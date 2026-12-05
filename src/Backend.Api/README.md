# VNI Automation — Backend API

.NET 10 Web API cho hệ thống tự động hóa nội dung và đăng bài mạng xã hội (mock MVP).

## Tech stack

- .NET 10 Web API
- ASP.NET Core Identity + JWT
- PostgreSQL 19 + Entity Framework Core (code-first)
- Repository pattern + module controllers
- Local file storage (`Storage/Files`, **không** dùng `wwwroot`)
- Background scheduler cho bài `Scheduled`
- Mock pipelines: text/image/render generation, Facebook publish

## Yêu cầu

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Docker Engine và Docker Compose để chạy PostgreSQL dev
- `python3` (cho `smoke-test.sh`)

## Chạy backend

```bash
# Chạy từ thư mục gốc repository.
docker compose -f docker-compose.dev.yml up -d --wait
cd src/Backend.Api
dotnet restore
dotnet run
```

`appsettings.Development.json` có sẵn connection string cho database
`vni_automation` ở `127.0.0.1:5432`. API ở `http://localhost:5068` theo cấu
hình Development trong `Properties/launchSettings.json`.

## Publish Linux production

Profile `LinuxX64` tạo bản Linux x64 self-contained, vì vậy máy chủ không cần cài .NET 10.
Toàn bộ file trong output phải được chép cùng nhau; không chỉ chép riêng executable `Backend.Api`.

```bash
# Chạy từ thư mục gốc repository
dotnet publish src/Backend.Api/Backend.Api.csproj \
  -p:PublishProfile=LinuxX64 \
  -o artifacts/backend-linux-x64
```

`appsettings.Production.json` được cố ý loại khỏi artifact vì chứa cấu hình/secret riêng của
máy chủ. Hướng dẫn chép artifact, giữ dữ liệu và chạy bằng `nohup` nằm tại
[`docs/DEPLOYMENT.md`](../../docs/DEPLOYMENT.md#linux-x64-self-contained-directadmin).

## Database migration

```bash
cd src/Backend.Api
dotnet tool restore
dotnet ef migrations add <TenMigration> --project ../Backend.Infrastructure --startup-project . -- --environment Development
dotnet ef database update --project ../Backend.Infrastructure --startup-project . -- --environment Development
```

Backend tự áp migration khi khởi động. Hai lệnh EF trên dùng khi tạo migration
mới hoặc cần cập nhật database dev thủ công.

## FileStorage

Backend mặc định lưu file ngoài `wwwroot`, với `FileStorage:RootPath` là
`Storage/Files` tương đối với ContentRoot. `src/Backend.Api/appsettings.Production.json` không ghi đè
`RootPath` trong repository hiện tại; production có thể vẫn override bằng cấu hình ngoài repo.

`LocalFileStorageService.ExistsAsync` và `OpenReadAsync` thực hiện `File.Exists` và constructor
`FileStream` đồng bộ trước khi trả `Task`. Vì vậy `StorageReadTimeout` chỉ giới hạn thời gian
sau khi lời gọi storage đã trả `Task`; nó không cắt được syscall đồng bộ đang kẹt. Repository
và máy dev hiện chưa chứng minh production đang dùng ổ mạng: `findmnt` trên máy dev không có
NFS/CIFS, và không có thông tin truy cập máy production thật trong repo.

Nếu production đặt `RootPath` trên NFS hoặc SMB, cấu hình timeout ở mount/OS thay vì giả định
ứng dụng sẽ cắt được syscall:

- NFS: xem xét các tùy chọn mount `soft`, `timeo`, `retrans` theo chính sách vận hành và phiên
  bản client; không sao chép giá trị dev vào production nếu chưa được xác nhận.
- SMB/CIFS: cấu hình timeout/retry ở mount hoặc client theo chính sách vận hành; giá trị cụ thể
  phụ thuộc kernel, `mount.cifs` và hạ tầng máy chủ.

Các giá trị timeout mount đang dùng trên production chưa được xác minh trong repository này.

## Dev seed

Bật trong `appsettings.Development.json`:

```json
"DevSeed": { "Enabled": true, ... }
```

Production (`appsettings.json`): **`DevSeed.Enabled` phải là `false`**.

Seed idempotent tạo:

| Entity | ID mặc định |
|--------|-------------|
| SocialChannel | `00000000-0000-0000-0000-000000000001` |
| PageContext | `00000000-0000-0000-0000-000000000002` |
| Category | `00000000-0000-0000-0000-000000000003` |

Cần `ASPNETCORE_ENVIRONMENT=Development` để seed + dev password có hiệu lực.

### Login admin dev (chỉ local)

| Field | Value |
|-------|-------|
| Email | `admin@vni.local` |
| Password | `Admin@123` |

**Chỉ dùng cho môi trường dev.** Không deploy password này lên production.

```bash
POST /api/auth/login
{ "email": "admin@vni.local", "password": "Admin@123" }
```

## Elasticsearch remote logging

App dùng `ILogger` chuẩn ASP.NET Core (console theo `Logging` trong appsettings). Khi bật
`ES_LOGGING_ENABLED=true`, một `ILoggerProvider` phụ enqueue log rồi ship nền qua Elasticsearch
`_bulk` — **không** thay thế console logging.

### Biến môi trường

| Biến | Ý nghĩa |
|------|---------|
| `ES_LOGGING_ENABLED` | `true`/`false` — tắt = chỉ log local |
| `ES_URL` | Base URL ES (vd. `https://debug.bacteriumtrench.dpdns.org`) |
| `ES_USER` | Basic auth user (mặc định `elastic`) |
| `ES_PASSWORD` | Basic auth password |
| `CF_ACCESS_CLIENT_ID` | Cloudflare Access service token id |
| `CF_ACCESS_CLIENT_SECRET` | Cloudflare Access service token secret |
| `LOG_SERVICE_NAME` | Field `service` (vd. `automationvni`) |
| `LOG_ENV` | Field `environment` (`dev` / `production`) |
| `LOG_LEVEL_TO_ES` | Mức tối thiểu ship: `INFO` (mặc định), `DEBUG`, `WARN`, … |

Mỗi biến trên đọc theo thứ tự: **biến môi trường thật trước** (luôn override nếu có), rồi
fallback về **`appsettings.Production.json`** (đã `.gitignore`, không commit) dùng ĐÚNG TÊN PHẲNG
ở trên làm key gốc — ví dụ:

```json
{
  "ES_LOGGING_ENABLED": true,
  "ES_URL": "https://debug.bacteriumtrench.dpdns.org",
  "ES_PASSWORD": "...",
  "CF_ACCESS_CLIENT_ID": "...",
  "CF_ACCESS_CLIENT_SECRET": "..."
}
```

Không đặt bất kỳ giá trị thật nào ở `appsettings.json` gốc hay `appsettings.Development.json` —
hai file đó có commit vào git.

Index: `app-logs-YYYY.MM.DD` (UTC). Document gồm `@timestamp`, `level`, `service`,
`environment`, `message`, `logger`, và `error.*` khi có exception. Secret field
(`password`, `token`, `authorization`, …) bị redact.

Shipper: queue có trần, batch ≤50 hoặc mỗi 5s, timeout 5s, retry backoff rồi drop —
lỗi ES chỉ ghi stderr, không làm crash app. Flush còn lại khi shutdown.

### Kiểm tra nhanh (Kibana)

```bash
# Điền secret vào .env (đã có trong .gitignore), rồi:
set -a && source .env && set +a
chmod +x scripts/send-test-elasticsearch-logs.sh
./scripts/send-test-elasticsearch-logs.sh
```

Script gửi 1 document mỗi mức DEBUG→CRITICAL. Trong Kibana: index pattern `app-logs-*`,
lọc `service` + message chứa `send-test-elasticsearch-logs`.

Hoặc bật logging trên app rồi tạo traffic:

```bash
export ES_LOGGING_ENABLED=true
# …các ES_*/CF_ACCESS_*/LOG_* khác…
dotnet run --project src/Backend.Api/Backend.Api.csproj
```

## AI text generation (OpenAI-compatible)

Provider-agnostic config tại `AiProviders`. Mặc định: `9router`. Fallback mock khi **không có ApiKey** hoặc AI call lỗi.

### Cấu hình (không commit key thật)

`appsettings.json` chứa BaseUrl/model; `ApiKey` để trống.

### Set API key — 9router

```bash
dotnet user-secrets set "AiProviders:Providers:9router:ApiKey" "YOUR_KEY"
```

Hoặc env:

```bash
export AiProviders__Providers__9router__ApiKey="YOUR_KEY"
```

### Set API key — OpenAI

```bash
dotnet user-secrets set "AiProviders:Providers:openai:ApiKey" "YOUR_KEY"
```

### Đổi provider mặc định

```bash
dotnet user-secrets set "AiProviders:DefaultProvider" "openai"
```

Hoặc sửa `AiProviders:DefaultProvider` trong config (`9router` | `openai`).

### Test endpoint (auth required)

```bash
POST /api/ai/test-text-generation
Authorization: Bearer <token>
Content-Type: application/json

{
  "title": "Tuyển sinh 2026",
  "category": "Tuyển sinh",
  "brandContext": "VNI Automation",
  "tone": "Thân thiện, chuyên nghiệp"
}
```

- Có ApiKey → gọi AI thật, `source: "ai"`.
- Không có ApiKey → trả mock preview + hướng dẫn set key.

Pipeline `generationjob/{id}/process` (text) tự dùng AI khi key có; ngược lại giữ mock (smoke test pass không cần key).

## Facebook publish (real / mock)

Mặc định `SocialPublish:UseRealFacebook = false` — smoke test và dev luôn dùng **mock publish**.

### Bật Facebook publish thật

```bash
dotnet user-secrets set "SocialPublish:UseRealFacebook" "true"
```

Hoặc env: `SocialPublish__UseRealFacebook=true`

### Chuẩn bị SocialChannel

| Field | Giá trị |
|-------|---------|
| `Platform` | `Facebook` (1) |
| `ExternalPageId` | Facebook Page ID |
| `AccessToken` | Page Access Token (user-secrets, không commit) |

```bash
# Cập nhật token qua API hoặc DB — không log/commit token
PUT /api/socialchannel/{id}
```

**Lưu ý token:**
- `DEV_ENCRYPTED_TOKEN` (dev seed) → **không** gọi Facebook thật, fallback mock.
- Token encryption chưa có — `AccessToken` lưu plain trong DB; TODO khi có encryption service.
- Không trả `AccessToken` trong API response (đã ẩn).

### Media URL cho photo publish

Facebook `/photos` cần **HTTPS public URL**. Preview local (`localhost`) không dùng được → fallback `/feed` text-only.

Đặt `MediaAsset.PublicUrl` = URL public (CDN/ngrok) nếu muốn đăng kèm ảnh.

### Endpoints

| Endpoint | Mô tả |
|----------|--------|
| `POST /api/publishlog/{id}/process` | Mock khi `UseRealFacebook=false`; real khi bật + token hợp lệ |
| `POST /api/publishlog/{id}/process-real` | Force real Facebook (Admin/ContentManager) |

Lỗi token/permission → `Post.Status = NeedFix`. Transient → `Failed` + retry.

## Meta OAuth — Connect Facebook / Instagram / Groups

Đồng bộ theo **tài khoản Meta** (`SocialConnection`): Pages, Instagram Business, Groups (best-effort) vào `SocialChannel`.

### Cấu hình Meta Developer

1. Tạo app Meta (Business), bật **Facebook Login** hoặc **Facebook Login for Business**
2. Valid OAuth Redirect URI: `http://localhost:5068/api/meta/callback`
3. **Nếu dùng Facebook Login for Business** (thường mặc định với app Business):
   - Vào **Facebook Login for Business → Configurations → Create configuration**
   - Token type: **User access token**
   - Assets: Pages (và Instagram nếu cần)
   - Permissions: `pages_show_list`, `pages_read_engagement`, `pages_manage_posts` (+ IG nếu cần)
   - Copy **Config ID** → set `MetaOAuth:ConfigId` (bắt buộc — thiếu sẽ lỗi "Nội dung này hiện không hiển thị" sau login)
4. User test phải là Admin/Developer/Tester của app (Development mode)
5. Client OAuth Login + Web OAuth Login = **ON**; Enforce HTTPS = OFF khi dev localhost

### Secrets (user-secrets — không commit)

```bash
dotnet user-secrets set "MetaOAuth:AppId" "YOUR_META_APP_ID"
dotnet user-secrets set "MetaOAuth:AppSecret" "YOUR_META_APP_SECRET"
dotnet user-secrets set "MetaOAuth:ConfigId" "YOUR_LOGIN_CONFIG_ID"
```

Production env:

```bash
export MetaOAuth__AppId="..."
export MetaOAuth__AppSecret="..."
export MetaOAuth__ConfigId="..."
export MetaOAuth__RedirectUri="https://api.yourdomain.com/api/meta/callback"
export MetaOAuth__FrontendSuccessUri="https://app.yourdomain.com/platforms?metaConnected=success"
export MetaOAuth__FrontendErrorUri="https://app.yourdomain.com/platforms?metaConnected=error"
```

### Endpoints

| Endpoint | Auth | Mô tả |
|----------|------|--------|
| `GET /api/meta/connect-url` | Admin, ContentManager | Trả `{ url }` redirect Meta OAuth |
| `GET /api/meta/callback` | Anonymous | `/me` + Pages + Groups → upsert connection/channels → redirect FE |
| `GET /api/socialconnection` | Admin, ContentManager, Viewer | Tài khoản + kênh con (Page/IG/Group) |
| `DELETE /api/socialconnection/{id}` | Admin, ContentManager | Soft disconnect account + tắt channels |

Frontend: **+ Connect → Meta** trên `/platforms`. Re-sync = OAuth lại (làm mới token).

Callback **không** ghi ApiLog. Upsert theo `Platform + ExternalPageId`, gắn `SocialConnectionId`.

Publish Group: chưa hỗ trợ (sync/hiển thị trước).

## Smoke test

```bash
# Terminal 1
cd src/Backend.Api && dotnet run

# Terminal 2 (từ thư mục gốc repository)
chmod +x src/Backend.Api/smoke-test.sh   # một lần
./src/Backend.Api/smoke-test.sh
```

Biến môi trường tùy chọn: `BASE_URL`, `ADMIN_EMAIL`, `ADMIN_PASSWORD`, `DEFAULT_CHANNEL_ID`, `DEFAULT_CATEGORY_ID`.

Script **không in** JWT token hay password ra console.

Flow: login → verify seed channel → create post → text/image/render mock → approve → publish mock → verify Published + media preview.

## File storage

| Setting | Mặc định |
|---------|----------|
| `FileStorage:RootPath` | `Storage/Files` (relative to project root) |
| Upload | `POST /api/mediaasset/upload` |
| Preview | `GET /api/mediaasset/{id}/preview` (anonymous) |
| Download | `GET /api/mediaasset/{id}/download` |

File lưu ngoài `wwwroot`. Không commit thư mục upload vào git nếu chứa dữ liệu thật.

## Scheduler

| Setting | Production default | Development |
|---------|-------------------|-------------|
| `Scheduler:Enabled` | `false` | `true` |
| `IntervalSeconds` | `30` | `30` |
| `BatchSize` | `10` | `10` |

Manual trigger: `POST /api/publishlog/process-due` (Admin/ContentManager).

## Endpoint chính

| Nhóm | Endpoint |
|------|----------|
| Auth | `POST /api/auth/login`, `POST /api/auth/register` |
| Post | CRUD + workflow: `submit-review`, `approve`, `schedule`, `publish-now` |
| Generation | `queue-text/image/render`, `generationjob/{id}/process` |
| Media | `upload`, `preview`, `download` |
| Publish | `publishlog/{id}/process`, `process-real`, `process-due` |
| Reference | `socialchannel`, `pagecontext`, `category` |

Chi tiết: `backend.http` (REST Client).

## Quy ước kỹ thuật

- **Không FK constraint** ở database — chỉ cột `Guid` tham chiếu logic; repository tự validate.
- **Không wwwroot** cho file media — dùng `Storage/Files` + API preview/download.
- **Soft delete** mặc định (`IsDeleted`).
- **ApiLog** sanitize password/token/secret trong request/response payload.

## Secrets — user-secrets & environment

**Không commit secret thật** vào `appsettings.json` hoặc git.

### User secrets (local dev)

```bash
cd src/Backend.Api
dotnet user-secrets set "Jwt:SecretKey" "your-local-jwt-secret-min-32-chars"
dotnet user-secrets set "Seed:AdminPassword" "YourLocalAdminPassword"
```

User secrets override `appsettings.*.json` khi chạy local.

### Environment variables (production / CI)

ASP.NET Core dùng `__` (double underscore) cho nested keys:

```bash
export Jwt__SecretKey="production-secret-min-32-chars"
# Seed admin (optional — production leave empty)
export Seed__AdminEmail="admin@company.com"
export Seed__AdminPassword="YOUR_ADMIN_PASSWORD"
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=vni_automation;Username=vni_app;Password=CHANGE_ME"

# AI provider keys
export AiProviders__Providers__9router__ApiKey="YOUR_KEY"
export AiProviders__Providers__openai__ApiKey="YOUR_KEY"
export AiProviders__DefaultProvider="9router"

# Facebook publish (optional)
export SocialPublish__UseRealFacebook="true"
```

### Checklist production

- [ ] `DevSeed.Enabled = false`
- [ ] `Scheduler.Enabled` bật chỉ khi cần auto-publish
- [ ] `Jwt:SecretKey` từ env/secrets (không để trống)
- [ ] `ConnectionStrings:Default` từ env/secrets (bắt buộc)
- [ ] `Seed:AdminPassword` rỗng hoặc tắt seed admin
- [ ] Không log token/password (ApiLog đã redact)

## Package vulnerabilities

Chạy kiểm tra:

```bash
dotnet list package --vulnerable
```

Ghi nhận hiện tại (transitive, chưa có bản fix an toàn trong scope MVP):

| Package | Severity | Ghi chú |
|---------|----------|---------|
| `SixLabors.ImageSharp` | Moderate | Đã nâng `3.1.12`; theo dõi advisory |
| `Microsoft.OpenApi` | High | Transitive từ `Microsoft.AspNetCore.OpenApi` |

TODO: nâng `Microsoft.AspNetCore.OpenApi` khi bản patch fix OpenApi transitive.

## Cấu trúc thư mục

```
src/Backend.Api/
  Modules/          # API modules (Post, MediaAsset, PublishLog, ...)
  Shared/           # Middleware và HTTP helpers
  Storage/Files/    # Uploaded/generated media (gitignored nội dung)
  smoke-test.sh     # E2E mock test
  backend.http      # REST Client examples
```

`AppDbContext`, migrations và `IdentitySeeder` nằm ở `src/Backend.Infrastructure/`.
