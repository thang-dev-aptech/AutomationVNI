# Zalo OA webhook nhận tin và GMF

## Nhận và xác thực

`POST /api/zalo-oa/webhook` là route anonymous. Khi `ZaloOa:Enabled=false`, route guard trả 404. Body tối đa 256 KiB. Thiếu `AppId`, `OaSecretKey` hoặc khóa bảo vệ payload thì trả 503, không ghi hàng đợi.

Chữ ký tính từ byte body nguyên bản:

```text
SHA256(UTF8(app_id) || raw_body || UTF8(timestamp_text) || UTF8(OaSecretKey))
```

So sánh digest hằng thời gian. Tài liệu minh họa `mac = ...` nhưng chưa xác nhận header wire có tiền tố hay không; parser nhận cả hex thuần và `mac=`. Timestamp mili giây phải nằm trong `WebhookMaxAgeMinutes` (mặc định 180) và không quá 5 phút ở tương lai. App ID phải khớp cấu hình; OA phải là kênh Zalo đang active và chưa ngắt. Kênh cần kết nối lại vẫn nhận webhook.

ACK 200 chỉ sau khi hàng được ghi bền. Duplicate cũng 200. Sai chữ ký 401; payload, timestamp hoặc OA không hợp lệ 400; body quá lớn 413; thiếu cấu hình hoặc lỗi lưu 503. Không gọi Zalo hay CRM trên đường ACK.

## Bảng event

| Event | Nhận diện OA / đối tượng | Xử lý |
|---|---|---|
| `user_send_*` | OA từ `recipient.id`, UID từ `sender.id` | Tin Direct khách, liên kết CRM, số điện thoại và bằng chứng tương tác Direct |
| `oa_send_*` | OA từ `sender.id`, UID từ `recipient.id` | Echo Direct, `IsFromPage=true`, không tạo khách/unread |
| `user_send_group_*` | OA từ `oa_id`, nhóm từ `recipient.id`, UID từ `sender.id` | Tin GMF, hội thoại Group, thành viên và khách riêng cho người gửi |
| `oa_send_group_*` | OA từ `oa_id`, nhóm từ `recipient.id` | Echo GMF. Mẫu `sender` chưa có tài liệu; không dùng `sender.id` để phân loại |
| `user_received_message` | OA từ `sender.id`, UID từ `recipient.id` | Đánh dấu đúng tin OA gửi là đã nhận |
| `follow` / `unfollow` | OA từ `oa_id`, UID từ `follower.id` | Upsert/xóa bằng chứng follow; không tạo tin/hội thoại |
| `user_click_chatnow` | OA từ `oa_id`, UID từ `user_id` | Ghi riêng loại bằng chứng chat-now |
| `user_join_group` | OA từ `oa_id`, nhóm từ `group_id`, UID trong `users[]` | Upsert danh sách thành viên đã thấy |
| `anonymous_send_*`, event lạ | OA theo trường có sẵn | Ghi trạng thái ignored, không lưu payload |
| Event yêu cầu dữ liệu cá nhân | OA theo trường có sẵn | Ghi `NeedsReview`, giữ payload mã hóa tối đa 30 ngày để người xử lý nhận diện yêu cầu |

Tên event yêu cầu dữ liệu cá nhân hiện là phỏng đoán theo tên trường hợp, chưa được xác nhận trong mẫu tài liệu chính thức; cần xác minh ở smoke t9.

## Chống trùng và phục hồi

Queue riêng `ZaloOaWebhookEvents` có unique key SHA-256 từ `(OA, event_name, msg_id)`; nếu không có `msg_id`, dùng `(OA, event_name, object_id, timestamp)`. Vì `event_name` nằm trong khóa, `user_received_message` không đè echo gửi đi. Khóa hội thoại riêng giữ worker xử lý tuần tự; worker claim bằng transaction và `FOR UPDATE SKIP LOCKED`, lease hai phút, retry backoff tối đa sáu lần. Event hoàn tất xóa payload đã mã hóa; dead-letter giữ payload tối đa bảy ngày; `NeedsReview` giữ tối đa 30 ngày.

`PageMessages` có unique partial index chỉ cho `Platform=Zalo`, tránh ảnh hưởng dữ liệu Messenger hiện hữu. `ZaloOaVerifiedInteractions` lưu tối đa một thời điểm lớn nhất theo OA + UID + loại Direct/follow/chat-now; dữ liệu nhóm không tạo bằng chứng Direct.

## Hồ sơ và điểm cần xác nhận

Sau khi event đã hoàn tất, hàng đợi hồ sơ riêng có giới hạn và một consumer gọi token adapter rồi API hồ sơ; queue đầy thì bỏ yêu cầu và tin kế tiếp có thể thử lại. Chỉ lấy khi tên còn thiếu hoặc đã quá 24 giờ. Chỉ đọc `display_name`, `avatar` và tên/thành viên nhóm; bỏ qua `shared_info`, không tải URL đính kèm, chỉ lưu URL HTTP/HTTPS. Tài liệu URL hồ sơ: `https://openapi.zalo.me/v3.0/oa/user/detail`, `/v3.0/oa/group/getgroup`, `/v3.0/oa/group/listmember`.

Chưa xác nhận: tiền tố `mac=`; Zalo có retry khi nhận mã khác 200 hay không; mẫu echo nhóm. Smoke kiểm tra đăng ký webhook và các điểm trên được để lại cho t9.
