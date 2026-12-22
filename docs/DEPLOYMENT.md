# Deployment Guide — VNI Automation

Hướng dẫn triển khai backend + frontend. Xem tổng quan tại [README.md](../Readme.md).

## Prerequisites

- .NET 10 SDK
- Node.js 20+ (build ClientApp). CrmApp cần Node mới hơn, xem [CRM (CrmApp)](#crm-crmapp--trang-tĩnh-riêng)
- Reverse proxy với HTTPS (production)
- Secret manager hoặc env vars (không dùng file config có secret)
- PostgreSQL 19 có hỗ trợ ICU. Với Docker trên VPS, xem [hướng dẫn PostgreSQL](DEPLOY_VPS.md#3-chuẩn-bị-postgresql-và-chạy-app).

## PostgreSQL dev

Từ thư mục gốc, chạy `docker compose -f docker-compose.dev.yml up -d --wait`.
`appsettings.Development.json` trỏ tới `vni_automation` ở `127.0.0.1:5432`.

## Build artifacts

```bash
# Frontend → src/Backend.Api/wwwroot/dist (VITE_CRM_URL trỏ sang hộp thư CRM)
cd ClientApp
npm ci
VITE_CRM_URL="https://crm.auto.vni.edu.vn/inbox" npm run build

# Backend Linux x64 self-contained (chạy từ repository root)
cd ..
dotnet publish src/Backend.Api/Backend.Api.csproj \
  -p:PublishProfile=LinuxX64 \
  -o artifacts/backend-linux-x64
```

Profile này tạo executable `Backend.Api` và mang theo .NET runtime. Không bật trimming/single-file
vì backend dùng EF Core, SkiaSharp và native assets; cần chép **toàn bộ** output cùng nhau.
`appsettings.Production.json` không được đưa vào artifact để tránh đóng gói secret của máy build.

Chạy published app trong môi trường bất kỳ:

```bash
cd artifacts/backend-linux-x64
ASPNETCORE_ENVIRONMENT=Production \
Jwt__SecretKey="YOUR_PRODUCTION_JWT_SECRET_MIN_32_CHARS" \
ConnectionStrings__Default="Host=localhost;Port=5432;Database=vni_automation;Username=vni_app;Password=CHANGE_ME" \
./Backend.Api
```

## Linux x64 self-contained (DirectAdmin)

Đích deploy hiện tại:

```text
/home/vni/domains/auto.vni.edu.vn/publish_output
```

Trước khi chép bản mới, giữ nguyên các file/directory do máy chủ sở hữu như
`appsettings.Production.json`, `Data/`, `Storage/` và `app.log`. Chép toàn bộ nội dung của
`artifacts/backend-linux-x64/` vào thư mục đích, rồi bảo đảm executable bit:

```bash
cd /home/vni/domains/auto.vni.edu.vn/publish_output
chmod +x ./Backend.Api
```

Nếu đây là máy chủ mới, cấu hình secret bằng environment/secret manager hoặc tạo
`appsettings.Production.json` trực tiếp trên máy chủ; không đưa file đó vào Git hay gói publish.

Chạy đúng lệnh vận hành:

```bash
cd /home/vni/domains/auto.vni.edu.vn/publish_output && \
nohup env ASPNETCORE_URLS="http://127.0.0.1:5000" ASPNETCORE_ENVIRONMENT=Production \
  ./Backend.Api > app.log 2>&1 &
```

Kiểm tra process và port sau khi chạy:

```bash
pgrep -af '[/]Backend\.Api([[:space:]]|$)'
curl --fail --show-error --head http://127.0.0.1:5000/
tail -n 100 app.log
```

## CRM (CrmApp) — trang tĩnh riêng

CRM là frontend riêng, build và phát hành độc lập với ClientApp. Backend không phục vụ CRM, nên
phát hành CRM không đụng `src/Backend.Api/wwwroot/dist`.

### Phiên bản Node

`CrmApp/package-lock.json` khoá `jsdom` yêu cầu `^22.22.2 || ^24.15.0 || >=26.0.0`. Dùng Node 24.15
trở lên thuộc dòng 24, Node 22.22.2 trở lên thuộc dòng 22, hoặc Node 26 trở lên. Node 20, 23 và 25
không thoả. Máy build cần thêm `zip` và `unzip`.

Khi nâng Vite, Vitest hoặc jsdom, đối chiếu lại trường `engines` trong lockfile:

```bash
node -v
grep -n '"node": "^22' CrmApp/package-lock.json
```

### Kiểm tra và đóng gói

Chạy từ repository root, trong checkout dành riêng cho việc phát hành:

```bash
npm --prefix CrmApp ci
npm --prefix CrmApp test
npm --prefix CrmApp run lint     # oxlint + kiểm tra CrmApp không import ClientApp
npm --prefix CrmApp run build    # vite build + đóng gói, dừng nếu thiếu file hoặc có file nhạy cảm
unzip -Z1 CrmApp/publish_crm.zip
```

Gói CRM DirectAdmin cần build với URL trang Auto để hiện liên kết quay về:

```bash
VITE_AUTO_URL="https://auto.example/" npm --prefix CrmApp run build
```
Chỉ dùng URL tuyệt đối `http://` hoặc `https://`; để trống thì mục liên kết được ẩn.

Lệnh build ghi đè `CrmApp/dist/`, `CrmApp/publish_crm.zip` và bản sao `publish_crm.zip` ở repository
root (đều nằm trong `.gitignore`). Trước khi chép lên máy chủ, đối chiếu danh sách file trong ZIP:

| Phải có | Không được có |
|---|---|
| `index.html`, `assets/`, `.htaccess`, `proxy.example.php` | `.env*`, `appsettings*`, `proxy.php` |

### Biến môi trường

- CRM luôn gọi API cùng origin qua `/api`, không cần khai báo URL backend lúc build và không cần CORS.
- `VITE_API_TARGET` trong `CrmApp/.env.example` chỉ dùng cho proxy của dev server (`npm run dev`).
- `VITE_CRM_URL` thuộc ClientApp, là URL mà ClientApp mở sang CRM. Biến này không ảnh hưởng gói CRM.
- `VITE_AUTO_URL` thuộc CrmApp, là URL mà mục “Về trang Auto” mở. Khi build Docker Compose/Jenkins, truyền qua `VNI_AUTO_URL`; Jenkins đặt `https://${PUBLIC_HOST}/`.

### Triển khai lên document root của subdomain CRM

| File trên máy chủ | Nguồn | Khi phát hành bản mới |
|---|---|---|
| `index.html`, `assets/`, `.htaccess`, `proxy.example.php`, ảnh tĩnh | ZIP do build sinh | Thay bằng bản trong ZIP |
| `proxy.php` | Máy chủ sở hữu | Giữ nguyên, không chép đè, không xoá |

1. Sao lưu document root hiện tại, gồm cả `proxy.php`.
2. Giải nén ZIP vào document root của subdomain CRM, giữ file ẩn `.htaccess`.
3. Chỉ khi thiết lập máy chủ mới, tạo `proxy.php` từ `proxy.example.php` rồi sửa `$backendUrl` trỏ tới
   backend của môi trường đó. Mẫu đang để `http://127.0.0.1:5000`, tức backend chạy cùng máy chủ.
   Không đưa `proxy.php` vào Git hay gói ZIP. Đây là file riêng của subdomain CRM, đặt ngay trong
   document root của CRM, không phải `api-proxy.example.php` ở repository root.
4. Apache cần bật `mod_rewrite` và cho phép `.htaccess` (`AllowOverride`). `.htaccess` chuyển `/api/*`
   sang `proxy.php`, trả file tĩnh nếu tồn tại, còn lại rơi về `index.html`.

Với reverse proxy khác (Nginx, Caddy), không dùng `.htaccess` và `proxy.php`. Cấu hình tương đương:
`/api/` chuyển tiếp tới backend, các đường dẫn khác fallback về `index.html`.

### Kiểm tra sau khi triển khai

Thay `https://crm.your-staging-host` bằng địa chỉ của môi trường đang kiểm:

```bash
# Deep link phải trả index.html (200, text/html)
curl -sSI https://crm.your-staging-host/inbox

# /api phải đi qua proxy tới backend: 401 khi chưa đăng nhập, không phải index.html
curl -sS -o /dev/null -w '%{http_code} %{content_type}\n' \
  -X POST https://crm.your-staging-host/api/CrmInbox/filter \
  -H 'Content-Type: application/json' -d '{}'

# Đăng nhập sai phải trả JSON lỗi từ backend
curl -sS -i -X POST https://crm.your-staging-host/api/Auth/login \
  -H 'Content-Type: application/json' -d '{"email":"x@example.invalid","password":"x"}'
```

Nếu `/api` trả HTML của `index.html`, kiểm tra `mod_rewrite` và `.htaccess`. Nếu trả 404 hoặc lỗi PHP,
kiểm tra `proxy.php` và `$backendUrl`.

## Production configuration checklist

| Setting | Production value | Ghi chú |
|---------|------------------|---------|
| `ASPNETCORE_ENVIRONMENT` | `Production` | |
| `Jwt:SecretKey` | env / secret manager | **Bắt buộc**, min 32 ký tự |
| `DevSeed:Enabled` | `false` | |
| `Seed:AdminPassword` | empty hoặc tắt seed | |
| `Scheduler:Enabled` | `true` nếu cần auto-publish | Mặc định `false` |
| `SocialPublish:UseRealFacebook` | `true` khi sẵn sàng | Mặc định `false` (mock) |
| `AiProviders:Providers:*:ApiKey` | env per provider | Để trống = mock text |
| `ConnectionStrings:Default` | env / secret manager | **Bắt buộc**, connection string PostgreSQL |
| `ZaloFriendInvites:Mode` | `Off` | Gửi lời mời kết bạn Zalo. `Off` (mặc định), `TestPhones`, `On`; giá trị lạ coi là `Off` |
| `ZaloFriendInvites:TestPhones` | trống | Các số được mời khi ở mức `TestPhones` |

## Secrets (environment variables)

ASP.NET Core nested config dùng `__`:

```bash
export Jwt__SecretKey="YOUR_PRODUCTION_JWT_SECRET"
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=vni_automation;Username=vni_app;Password=CHANGE_ME"

# AI (optional)
export AiProviders__DefaultProvider="9router"
export AiProviders__Providers__9router__ApiKey="YOUR_KEY"
export AiProviders__Providers__openai__ApiKey="YOUR_KEY"

# Facebook publish (optional)
export SocialPublish__UseRealFacebook="true"

# Scheduler
export Scheduler__Enabled="true"
export Scheduler__IntervalSeconds="30"
export Scheduler__BatchSize="10"
```

### Gửi lời mời kết bạn Zalo (tiện ích 1.9.0)

Giữ `Off` cho tới khi đo xong theo `docs/zalo-ket-ban-do-that.md`. Để đo, chỉ mở cho số của trung tâm:

```bash
export ZaloFriendInvites__Mode="TestPhones"
export ZaloFriendInvites__TestPhones__0="SO_CUA_TRUNG_TAM"
```

Muốn ngừng ngay: đặt lại `Off` rồi khởi động lại backend. CRM ngừng cấp phép, lượt đang gửi đứng yên và không mất.

### Chuyển đổi vai trò Viewer

Vai trò Viewer đã được bỏ. Lần triển khai đầu tiên của phiên bản này phải giữ `Seed__ReviewerEmail` đúng email tài khoản demo cũ để seeder nhận diện và khoá tài khoản đó. Nếu bỏ email quá sớm, demo Viewer sẽ được chuyển thành Reviewer như tài khoản Viewer thông thường. Tài khoản demo không còn thuộc Viewer trước khi triển khai sẽ không được chuyển đổi hoặc khoá tự động; kiểm tra và xử lý thủ công nếu cần.

Dừng phiên bản cũ trước khi chạy phiên bản mới. `Seed__ReviewerPassword` không còn được dùng; khuyến nghị xoá biến này ngay khi triển khai. Sau lần chuyển đổi đầu tiên có thể xoá cả email và mật khẩu. Trước khi quay lại bản cũ, phải xoá hoặc để trống `Seed__ReviewerPassword` trong cấu hình hiệu lực: nếu demo đã bị xoá và vẫn có cả email lẫn mật khẩu, bản cũ sẽ tạo lại demo Viewer. Có thể giữ email; khi thiếu mật khẩu, bản cũ chỉ tạo lại role Viewer rỗng và bản mới sẽ xoá role rỗng đó ở lần khởi động tiếp theo.

Nếu bên ngoài cần kiểm tra, Admin tạo tài khoản tạm với vai trò cụ thể và khoá tài khoản sau khi kiểm tra xong. Người dùng được chuyển đổi cần đăng nhập lại.

**Không** đặt token/password trong `appsettings.json` trên server.

## Database migration

Backend tự áp migration khi khởi động. Để chạy thủ công trên database dev:

```bash
cd src/Backend.Api
dotnet tool restore
dotnet ef database update --project ../Backend.Infrastructure --startup-project . -- --environment Development
```

Trước khi cập nhật production, sao lưu PostgreSQL. Nếu dùng sao lưu tích hợp
trên bản self-contained, cài PostgreSQL client 19 trên host để app gọi
`pg_dump`. Xem cách khôi phục bằng `pg_restore` và runbook chuyển từ SQLite
trong [hướng dẫn VPS](DEPLOY_VPS.md#8-dữ-liệu-và-backup).

## HTTPS & reverse proxy

- Terminate TLS tại Nginx/Caddy/IIS
- Forward `X-Forwarded-Proto`, `X-Forwarded-For`
- Cấu hình CORS production: chỉ allow origin FE thật (sửa `Program.cs` policy hoặc env-based)

## File storage

- `FileStorage:RootPath` → volume persistent (vd. `/var/vni/storage`)
- Đảm bảo process có quyền read/write
- **Không** dùng `wwwroot` cho media uploads
- Facebook photo publish cần `MediaAsset.PublicUrl` HTTPS public (CDN) — preview localhost không dùng được

## Facebook production

1. Tạo Facebook App + Page permissions (`pages_manage_posts`, `pages_read_engagement`, …)
2. App review nếu publish public
3. SocialChannel: `ExternalPageId` + Page Access Token (long-lived)
4. `SocialPublish:UseRealFacebook=true`
5. Test: `POST /api/publishlog/{id}/process-real` trước khi bật scheduler

Token `DEV_ENCRYPTED_TOKEN` không bao giờ publish thật.

## Post-deploy verification

```bash
# Health: login
curl -X POST https://your-host/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{"email":"YOUR_ADMIN","password":"YOUR_PASSWORD"}'

# Backend smoke (against staging with mock publish)
BASE_URL=https://your-staging-host ./src/Backend.Api/smoke-test.sh
```

Xem checklist đầy đủ: [`_ai_agent/testing/e2e_checklist.md`](../_ai_agent/testing/e2e_checklist.md).

## Known MVP limitations

Xem [`_ai_agent/testing/production_readiness.md`](../_ai_agent/testing/production_readiness.md).
