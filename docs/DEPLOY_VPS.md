# Deploy VNI Automation lên VPS bằng Docker

Deploy **1 image duy nhất**: `Backend.Api.dll` (.NET 10) phục vụ cả API lẫn React SPA. Docker build SPA vào `src/Backend.Api/wwwroot/dist` ở stage frontend rồi đưa vào `wwwroot/dist` của image runtime. Một domain HTTPS cho tất cả — web, `/api/*`, `/api/meta/callback`, `/api/threads/callback`.

File liên quan: [`Dockerfile`](../Dockerfile), [`docker-compose.yml`](../docker-compose.yml), [`.dockerignore`](../.dockerignore), [`.env.example`](../.env.example).

---

## 1. Chuẩn bị VPS

- Docker Engine + Docker Compose plugin
- PostgreSQL 19 có hỗ trợ ICU, chạy trên host VPS
- Một domain đã trỏ A record về IP của VPS
- Reverse proxy có TLS (nginx hoặc Caddy) — **bắt buộc**, không phải tuỳ chọn: Threads OAuth từ chối mọi redirect URI không phải HTTPS

## 2. Lấy code và tạo file env

```bash
git clone https://github.com/thang-dev-aptech/AutomationVNI.git
cd AutomationVNI
cp .env.example .env.production
```

Mở `.env.production` và điền. Bắt buộc phải có:

| Biến | Ghi chú |
|---|---|
| `Jwt__SecretKey` | Sinh mới: `openssl rand -base64 48` |
| `ConnectionStrings__Default` | Kết nối PostgreSQL. Thay `CHANGE_ME` bằng mật khẩu của role `vni_app` |
| `Seed__AdminPassword` | Mật khẩu admin đăng nhập lần đầu |
| `MetaOAuth__AppId` / `AppSecret` | App Dashboard → App settings → Basic |
| `ThreadsOAuth__AppId` / `AppSecret` | **Cùng trang đó nhưng kéo xuống** phần Threads App ID — là cặp khác |
| `*__RedirectUri`, `*__FrontendSuccessUri`, `*__FrontendErrorUri` | Thay `<domain>` bằng domain thật |
| `AiProviders__Providers__openai__ApiKey` | Xem mục AI bên dưới |

`.env.production` đã nằm trong `.gitignore` — kiểm tra lại bằng `git check-ignore -v .env.production` trước khi commit bất cứ thứ gì.

## 3. Chuẩn bị PostgreSQL và chạy app

### Tạo role và database

Mở `sudo -u postgres psql -X -v ON_ERROR_STOP=1` trên VPS và chạy một lần. Lệnh
`\password` hỏi mật khẩu tương tác để mật khẩu không nằm trong lệnh SQL gõ tay.

```sql
CREATE ROLE vni_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;
\password vni_app
CREATE DATABASE vni_automation
    OWNER vni_app
    ENCODING 'UTF8'
    LOCALE_PROVIDER icu
    ICU_LOCALE 'vi-VN'
    TEMPLATE template0;
REVOKE CONNECT ON DATABASE vni_automation FROM PUBLIC;
```

`vni_app` sở hữu database riêng để EF tạo schema và collation khi chạy migration.
ICU `vi-VN` cung cấp quy tắc chữ hoa/thường cho `lower()` và thứ tự tiếng Việt
cho sắp xếp. `TEMPLATE template0` cho phép đặt locale khác template mặc định.
Migration `PostgresBaseline` tạo collation `vi_icu` dùng khi sắp xếp A→Z.

### Cho phép kết nối từ Docker bridge

Compose ánh xạ `host.docker.internal` tới địa chỉ `host-gateway` của Docker. Xác định
địa chỉ đích và subnet nguồn. Với lần cài mới, chạy
`docker compose --env-file .env.production create --build app` để tạo container
và mạng Compose mà chưa khởi động app. Dùng cùng project Compose và volume
trong suốt quá trình triển khai.

```bash
docker run --rm --add-host host.docker.internal:host-gateway postgres:19 \
  getent ahostsv4 host.docker.internal
docker network ls --filter label=com.docker.compose.network=default
docker network inspect automationvni_default --format '{{range .IPAM.Config}}{{.Subnet}}{{println}}{{end}}'
```

Thay `automationvni_default` bằng tên mạng của project trong danh sách nếu tên khác.

Ví dụ nếu `host.docker.internal` trỏ tới `172.17.0.1` và network Compose là
`172.18.0.0/16`, giữ các địa chỉ nghe đang dùng và thêm `172.17.0.1` vào
`listen_addresses` trong `postgresql.conf`. Thêm dòng sau vào `pg_hba.conf` trước
các rule tổng quát có thể khớp cùng kết nối. Thay subnet ví dụ bằng subnet thực tế.

```conf
# postgresql.conf
listen_addresses = 'localhost,172.17.0.1'

# pg_hba.conf
host    vni_automation    vni_app    172.18.0.0/16    scram-sha-256
```

Khởi động lại PostgreSQL để áp dụng `listen_addresses`. Nếu VPS dùng firewall,
chỉ cho phép cổng 5432 từ subnet Docker cần truy cập. Sau khi cấu hình
`.env.production` và có image app, dùng `psql` trong network của app để kiểm tra.
Nhập mật khẩu của `vni_app` khi được hỏi. Kết quả mong đợi là `vni_app | t`.

```bash
docker compose --env-file .env.production run --rm --no-deps --entrypoint psql app \
  -h host.docker.internal -p 5432 -U vni_app -d vni_automation -W \
  -c "SELECT current_user, lower('ĐÀ NẴNG') = 'đà nẵng';"
```

### Chạy app

Với hệ thống đang dùng SQLite, thực hiện [runbook cutover](#cutover-từ-sqlite)
trước khi khởi động image PostgreSQL lần đầu.

```bash
docker compose --env-file .env.production up -d --build
```

Cờ `--env-file` nạp `.env.production` khi Compose nội suy các biến như
`APP_BIND` và `APP_PORT`. Service `app` nạp file này vào môi trường container.
App dừng khởi động nếu thiếu `Jwt__SecretKey` hoặc `ConnectionStrings__Default`.

Container mặc định lắng nghe ở `127.0.0.1:8080` — chỉ loopback. Chưa dựng reverse proxy và cần vào bằng IP để test thì đặt `APP_BIND=0.0.0.0` trong `.env.production` (lúc đó là HTTP trần, Threads OAuth sẽ không chạy).

## 4. Reverse proxy + TLS

Caddy là cách ngắn nhất vì tự xin và gia hạn Let's Encrypt. `/etc/caddy/Caddyfile`:

```caddy
your-domain.com {
    reverse_proxy 127.0.0.1:8080
}
```

Nếu dùng nginx, nhớ forward 2 header sau — app đọc chúng để dựng đúng URL `https://` cho callback OAuth. Thiếu chúng thì redirect URI sinh ra sẽ là `http://` và Meta từ chối:

```nginx
proxy_set_header X-Forwarded-Proto $scheme;
proxy_set_header X-Forwarded-For   $proxy_add_x_forwarded_for;
```

## 5. Đăng ký URI trong Meta App Dashboard

Hai danh sách **tách biệt**, khai nhầm chỗ sẽ báo lỗi `1349168` (URL bị chặn):

- **Threads** → Settings → **URL gọi lại chuyển hướng**: `https://your-domain.com/api/threads/callback`
- **Facebook Login** → Settings → **Valid OAuth Redirect URIs**: `https://your-domain.com/api/meta/callback`

Khớp tuyệt đối từng ký tự, không thêm `/` ở cuối. Trong Threads Settings nhớ bật **Web OAuth Login**.

App Settings → Basic → **App Domains**: `your-domain.com`.

## 6. Kiểm tra sau deploy

```bash
docker compose logs -f app          # không có exception
docker compose ps                   # healthcheck = healthy
```

- Mở `https://your-domain.com/` → thấy giao diện
- Đăng nhập bằng `Seed__AdminEmail` / `Seed__AdminPassword`
- **Platforms → + Connect → Meta** → chọn Page → quay về thấy connection
- **Platforms → + Connect → Threads** → xem mục 9 nếu lỗi

## 7. Tự động deploy bằng Jenkins + GitHub webhook

### Webhook

GitHub repo → Settings → Webhooks → Add webhook:

- **Payload URL**: `http://<ip-jenkins>:8081/github-webhook/` — **bắt buộc có dấu `/` cuối**. Thiếu nó Jenkins trả 302, mà GitHub không đi theo redirect và 302 còn biến `POST` thành `GET`, nên payload không bao giờ tới nơi.
- **Content type**: `application/json`
- **Events**: Just the push event

Sự kiện `ping` trả **405 là bình thường** — plugin GitHub của Jenkins chỉ xử lý `push`. Miễn là 405 chứ không phải 403 hay redirect về `/login` thì endpoint đang hoạt động đúng. Chỉ cần quan tâm delivery của `push` trả 200.

### Cấu hình job
- Dùng **Pipeline script from SCM**, trỏ tới repository AutomationVNI và đường dẫn `Jenkinsfile`. Job checkout theo tham số `BRANCH`. Chỉ build nhánh tin cậy vì agent có quyền Docker.
- Gắn nhãn `docker-host` cho agent Linux kết nối Docker host chạy preview. Agent cần Git, Docker CLI, Docker Compose hỗ trợ `up --wait`, và quyền truy cập socket Docker. Các bộ kiểm thử chạy trong container tạm.
- Job mặc định chạy kiểm thử, sau đó build hai image AutomationVNI và CRM có tag theo build/commit. Dùng `PUBLIC_HOST` và `CRM_HOST` cho hai domain preview. Nginx, AutomationVNI và CRM cùng tham gia `NGINX_NETWORK` (mặc định `vni-ielts-edge`). Chỉ backend tham gia thêm `SHARED_DB_NETWORK` (mặc định `vni-ielts_default`). Hai network do stack dùng chung quản lý và cần có trên Docker host khi deploy.

### Cài mới hoặc cập nhật preview
- Dùng Jenkins credential loại **Secret file**, mặc định ID `vni-automation-env`. Cấu hình `Jwt__SecretKey` như trong `.env.example`. Tạo thêm credential loại **Secret text** với ID `vni-automation-preview-db-password`, chứa mật khẩu riêng của role PostgreSQL preview trên một dòng (ví dụ sinh bằng `openssl rand -hex 24`). Để tạo tài khoản app quản trị đầu tiên, khai báo thêm `Seed__AdminEmail` và `Seed__AdminPassword`.
- Với `DEPLOY=true`, stage **Start infrastructure** tìm service PostgreSQL đang chạy của Compose project `SHARED_PG_PROJECT` (mặc định `vni-ielts`) trên `SHARED_DB_NETWORK`. Jenkins dùng tài khoản bootstrap bên trong container để tạo role và database riêng `vni_automation_preview` nếu thiếu.
- Sau khi build, pipeline gán kết nối preview tới tên container PostgreSQL đã chọn trên network dùng chung, cổng `5432`. Một truy vấn bằng `psql` từ image ứng viên kiểm tra quyền truy cập trước khi thay container. Với host mới, database đích phải rỗng; nếu tìm thấy app đang dùng một database khác hay volume cũ, pipeline dừng để giữ dữ liệu hiện có.
- Pipeline dùng lại role và database preview khi chạy lại. Mật khẩu role đang tồn tại được giữ nguyên. Jenkins chặn thay đổi chuỗi kết nối của container hiện có, kể cả thay đổi mật khẩu. Nếu cần xoay mật khẩu, dùng quy trình riêng để đồng bộ PostgreSQL, cấu hình app đang chạy và Jenkins Secret text trước khi chạy lại pipeline.
- Reverse proxy mặc định trỏ AutomationVNI vào `127.0.0.1:8080` và CRM vào `127.0.0.1:8150`. Nginx trong Docker dùng chung network trỏ tới container `vni-automation:8080` và `vni-automation-crm:80`.
- Pipeline đợi hai container healthy và kiểm tra API qua CRM. Khi quay lại image cũ, kiểm tra tương thích schema trước khi khởi động.

## 8. Dữ liệu và backup

PostgreSQL lưu dữ liệu trên host VPS. Volume `vni-data` gắn tại `/app/Data` giữ
các bản `pg_dump` trong `/app/Data/backups` và file SQLite cũ dùng để quay lại.
Volume `vni-storage` giữ file upload ở `/app/Storage/Files`.

Bản `.dump` được tạo định kỳ hoặc bằng `POST /api/Backup` với tài khoản Admin.
Sao chép bản sao và file upload ra ngoài VPS theo lịch. Để khôi phục, tạo một
database rỗng riêng, ví dụ `vni_restore`, với cùng owner, encoding và ICU locale
như mục 3, rồi chép bản `.dump` tới nơi chạy PostgreSQL client 19.

```bash
pg_restore --exit-on-error --no-owner --no-privileges \
  -h localhost -p 5432 -U vni_app -W -d vni_restore /path/to/backup.dump
```

### Cutover từ SQLite

1. Sau khi chủ dự án phê duyệt, thông báo bảo trì, tạm dừng deploy tự động và
   gắn tag riêng cho image SQLite đang chạy. Chuẩn bị database PostgreSQL rỗng
   theo mục 3.

   ```bash
   sqlite_image=$(docker inspect --format '{{.Image}}' vni-automation)
   docker image tag "$sqlite_image" vni-automation:pre-postgres
   ```

2. Dừng app để ngừng mọi lượt ghi vào SQLite.

   ```bash
   docker compose --env-file .env.production stop app
   ```

3. Chép SQLite ra khỏi volume. Ví dụ chép thư mục `Data` của container đã dừng
   để giữ cả file SQLite phụ nếu có. Giữ nguyên volume và bản lưu, dùng một bản
   sao riêng làm đầu vào cho công cụ.

   ```bash
   sqlite_backup="/opt/vni-automation/sqlite-cutover-$(date +%Y%m%d-%H%M%S)"
   install -d -m 700 "$sqlite_backup"
   docker cp vni-automation:/app/Data/. "$sqlite_backup/"
   ```

4. Chạy công cụ chuyển dữ liệu trên bản sao SQLite vào PostgreSQL rỗng.
   Từ thư mục gốc của repo, tạo thư mục làm việc riêng và nhập mật khẩu
   `vni_app` đã đặt ở mục 3. Dùng image SDK để build và chạy công cụ trên VPS.

   ```bash
   sqlite_work="${sqlite_backup}-work"
   install -d -m 700 "$sqlite_work"
   cp "$sqlite_backup/vni_automation.db" "$sqlite_work/"
   for suffix in -wal -shm; do
     if [ -f "$sqlite_backup/vni_automation.db$suffix" ]; then
       cp "$sqlite_backup/vni_automation.db$suffix" "$sqlite_work/"
     fi
   done
   (cd "$sqlite_work" && sha256sum vni_automation.db > source.sha256)
   read -rsp 'Mật khẩu PostgreSQL của vni_app: ' pg_password
   printf '\n'
   pg_password="${pg_password//\\/\\\\}"
   pg_password="${pg_password//:/\\:}"
   (umask 077; printf 'host.docker.internal:5432:vni_automation:vni_app:%s\n' "$pg_password" > "$sqlite_work/pgpass")
   unset pg_password

   copy_exit=0
   docker run --rm --add-host host.docker.internal:host-gateway \
     --network automationvni_default --user "$(id -u):$(id -g)" \
     --mount "type=bind,src=$PWD,dst=/repo,readonly" \
     --mount "type=bind,src=$sqlite_work,dst=/work" \
     --env DOTNET_CLI_HOME=/work --env NUGET_PACKAGES=/work/nuget --env PGPASSFILE=/work/pgpass \
     --workdir /repo mcr.microsoft.com/dotnet/sdk:10.0 \
     dotnet run --project tools/Backend.DataMigration --artifacts-path /work/build -- \
       --source /work/vni_automation.db \
       --target 'Host=host.docker.internal;Port=5432;Database=vni_automation;Username=vni_app' \
       --report /work/report.json || copy_exit=$?
   rm -- "$sqlite_work/pgpass"
   (cd "$sqlite_work" && sha256sum --check source.sha256)
   printf 'Data migration exit code: %s\n' "$copy_exit"
   ```

   Dùng tên mạng Compose đã xác định ở mục 3 và một đường dẫn báo cáo mới
   cho mỗi lần chuyển. Exit `2` báo đích đã có dữ liệu, `3` báo migration
   mới nhất của SQLite không đúng, `4` báo đối chiếu lệch.
5. Đọc `"$sqlite_work/report.json"`. Chỉ tiếp tục khi công cụ exit `0`,
   SHA-256 của bản sao giữ nguyên và số dòng, checksum của mọi bảng chuyển
   đều khớp. Xem `droppedSourceColumns` và `droppedSourceTables` để biết phần
   schema SQLite bỏ qua cùng số dòng khác NULL theo cột. Các cột chỉ có ở
   đích được liệt kê trong `targetOnlyColumns` và giữ giá trị mặc định của
   PostgreSQL khi COPY. `normalizedTextColumns` đếm các dòng payload API log
   có ký tự NUL được lưu dưới dạng `\u0000` để PostgreSQL đọc được. Công cụ
   dừng nếu cột cần chuyển đổi đã có chuỗi escape đó.
6. Lưu cấu hình SQLite hiện tại ở nơi bảo mật, rồi sửa `.env.production` để
   `ConnectionStrings__Default` trỏ tới PostgreSQL theo mục 2–3.
   Luồng Jenkins preview dùng database riêng. Đối với cutover của instance đã có dữ liệu, giữ file cấu hình đã kiểm chứng và dùng lệnh deploy thủ công bên dưới.
7. Deploy image mới bằng `docker compose --env-file .env.production up -d --build app`.
8. Kiểm tra đăng nhập, danh sách kênh, inbox và lịch đăng trong cửa sổ bảo trì.
   Mở lại lưu lượng và deploy tự động sau khi chủ dự án xác nhận smoke test đạt.

### Quay lại SQLite

Quyết định quay lại trong cửa sổ smoke test. Dữ liệu đã ghi vào PostgreSQL
sau cutover sẽ mất khi quay lại SQLite.

1. Dừng app PostgreSQL và khôi phục cấu hình SQLite cũ trong `.env.production`
   (ví dụ `ConnectionStrings__Default=Data Source=/app/Data/vni_automation.db`).
   Thực hiện rollback thủ công và giữ deploy Jenkins ở chế độ chỉ build cho đến khi preview dùng lại PostgreSQL.
2. Gắn lại tag Compose cho image đã lưu và khởi động với cùng volume `vni-data`.
   File SQLite gốc vẫn ở trong volume, dùng lại trực tiếp.

   ```bash
   docker image tag vni-automation:pre-postgres vni-automation:latest
   docker compose --env-file .env.production up -d --no-build --force-recreate app
   ```

3. Kiểm tra lại đăng nhập, danh sách kênh, inbox và lịch đăng trước khi mở lưu lượng.

## 9. Lỗi Threads thường gặp

| Mã | Nguyên nhân | Xử lý |
|---|---|---|
| `4476002` | Dùng Meta App ID thay vì Threads App ID | Lấy đúng cặp ở phần "Threads App ID" |
| `1349168` | Redirect URI chưa whitelist, hoặc khai nhầm sang Facebook Login | Thêm vào **Threads → URL gọi lại chuyển hướng** |
| `1349245` | Tài khoản chưa accept lời mời tester | App Dashboard → App roles → Threads Testers → mời; rồi app Threads → Settings → Account → Website permissions → Invites → Accept. Admin app cũng phải mời riêng |

## 10. Còn thiếu để user thường dùng được

Deploy xong app vẫn ở **Development mode** — chỉ tester connect được. Để mở cho mọi người:

- [ ] Trang **Privacy Policy** public — chưa có
- [ ] **Data Deletion** callback — chưa có endpoint
- [ ] **Business Verification** (Meta Business Manager → Security Center) — cần giấy phép kinh doanh
- [ ] Submit **App Review** kèm screencast cho từng permission, rồi chuyển app sang Live

---

## Ghi chú kỹ thuật

- **AI text provider**: `appsettings.json` mặc định là `9router` trỏ `http://127.0.0.1:20128` — chỉ có trên máy dev, trong container sẽ fail. `.env.example` vì vậy đặt `AiProviders__DefaultProvider=openai`. Muốn giữ 9router thì phải trỏ nó sang endpoint public.
- **Font**: image cài `fonts-dejavu-core` để ImageSharp overlay chữ lên ảnh chạy được headless.
- **Token lưu plaintext**: `SocialChannelModel.AccessToken` chưa mã hoá (TODO ở `SocialPublishService`). Lộ database là lộ toàn bộ quyền đăng bài — cân nhắc trước khi chạy production thật.
- **Scale**: khi tải file lớn, cân nhắc chuyển file sang object storage.
