# Extension Zalo cá nhân → CRM

Extension Manifest V3, JavaScript thuần; phạm vi chỉ nhận tin từ các chat được chọn.

## Cài và ghép nối

1. Mở `chrome://extensions`, bật **Chế độ dành cho nhà phát triển** và chọn **Tải tiện ích đã giải nén**.
2. Chọn thư mục `extensions/zalo` trong repository.
3. Trong CRM, Admin tạo mã ghép nối. Mở (hoặc tải lại) Zalo Web bằng tài khoản công việc, rồi bấm biểu tượng tiện ích để mở trang cài đặt.
4. Nhập địa chỉ CRM cùng mã ghép nối rồi chọn **Ghép nối**. Khi chưa nhận dạng được UID và tên từ Zalo, tải lại tab Zalo; extension không đoán tài khoản.
5. Chọn các chat cần đồng bộ. Mặc định không chat nào được chọn. Bỏ chọn có hiệu lực ngay ở trình duyệt.

## Quyền

Extension chỉ có host permission bắt buộc cho `https://chat.zalo.me/*`. Quyền CRM được xin sau khi người dùng nhập địa chỉ: một origin HTTPS, hoặc HTTP trên `localhost`/`127.0.0.1` để phát triển. Khi ngắt kết nối, quyền origin CRM được trả lại. `storage` giữ cấu hình và mã thiết bị trong trusted extension context; hàng đợi tin nằm trong IndexedDB service worker. `alarms` dùng cho heartbeat 1 phút và thử gửi lại. Tên và ID các chat đã thấy được lưu trên máy này để hiện danh sách chọn; ngắt kết nối thì xoá. Không có quyền truy cập tab rộng, không có mã từ xa, `eval` hay API gửi tin Zalo.

Mã thiết bị chỉ được lưu trong `chrome.storage.local` với `TRUSTED_CONTEXTS`, chỉ gửi trong Bearer header tới CRM. Request bỏ credentials, timeout và chặn redirect. Tin của chat chưa chọn không vào hàng đợi hoặc request mạng. Mỗi lần Zalo Web mở lại, tiện ích giữ tin trên máy và chỉ gửi sau khi Zalo trả danh sách chat ẩn mới.

## Kiểm tra

Chạy test thuần và Chromium giả từ repository:

```sh
node --test extensions/zalo/test/*.test.mjs
```

Test Chromium mở trình duyệt headless với hồ sơ tạm, trang Zalo giả và CRM giả trên loopback. Không đăng nhập Zalo hay CRM thật.

## Chưa hỗ trợ

- Chat mã hóa đầu cuối mà trang không giải mã được.
- Tin tới lúc không có tab Zalo nào mở chỉ về CRM khi Zalo Web được mở lại và tự tải tin cũ.
- Danh bạ: chat cá nhân chỉ hiện để chọn sau khi có tin; nhóm chỉ có tên sau khi Zalo tải thông tin nhóm.
- Gửi tin vào Zalo, trả lời từ CRM, tự động gửi hoặc lên lịch gửi.
- Tự đoán UID khi dữ liệu tài khoản chưa xuất hiện trong trang.
