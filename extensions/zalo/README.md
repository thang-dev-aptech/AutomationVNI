# Extension Zalo cá nhân → CRM

Extension Manifest V3, JavaScript thuần; chỉ nhận tin, đưa mọi chat có tin về CRM, trừ chat ẩn.

## Cài và ghép nối

1. Mở `chrome://extensions`, bật **Chế độ dành cho nhà phát triển** và chọn **Tải tiện ích đã giải nén**.
2. Chọn thư mục `extensions/zalo` trong repository.
3. Trong CRM, Admin tạo mã ghép nối. Mở (hoặc tải lại) Zalo Web bằng tài khoản công việc, rồi bấm biểu tượng tiện ích để mở trang cài đặt.
4. Nhập địa chỉ CRM cùng mã ghép nối rồi chọn **Ghép nối**. Khi chưa nhận dạng được UID và tên từ Zalo, tải lại tab Zalo; extension không đoán tài khoản.
5. Không cần chọn chat: chat nào có tin (cả tin Zalo Web tải lại lúc mở trang) tự được thêm vào danh sách đưa về CRM, trừ chat ẩn. Tối đa 500 chat; quá thì bỏ chat lâu không có tin nhất, chat đó có tin mới thì lại được thêm. Tin cũ hơn 5 phút so với lúc chat được thêm là lịch sử, không tính chưa đọc.

## Quyền

Extension chỉ có host permission bắt buộc cho `https://chat.zalo.me/*`. Quyền CRM được xin sau khi người dùng nhập địa chỉ: một origin HTTPS, hoặc HTTP trên `localhost`/`127.0.0.1` để phát triển. Khi ngắt kết nối, quyền origin CRM được trả lại. `storage` giữ cấu hình và mã thiết bị trong trusted extension context; hàng đợi tin nằm trong IndexedDB service worker. `alarms` dùng cho heartbeat 1 phút và thử gửi lại. Tên và ID các chat đã thấy được lưu trên máy này để hiện danh sách; ngắt kết nối thì xoá. Không có quyền truy cập tab rộng, không có mã từ xa, `eval` hay API gửi tin Zalo.

Mã thiết bị chỉ được lưu trong `chrome.storage.local` với `TRUSTED_CONTEXTS`, chỉ gửi trong Bearer header tới CRM. Request bỏ credentials, timeout và chặn redirect. Tin của chat ẩn không vào hàng đợi hoặc request mạng. Mỗi lần Zalo Web mở lại, tiện ích giữ tin trên máy và chỉ gửi sau khi Zalo trả danh sách chat ẩn mới.

## Kiểm tra

Chạy test thuần và Chromium giả từ repository:

```sh
node --test extensions/zalo/test/*.test.mjs
```

Test Chromium mở trình duyệt headless với hồ sơ tạm, trang Zalo giả và CRM giả trên loopback. Không đăng nhập Zalo hay CRM thật.

## Thử xin tin cũ (từ bản 1.2.0)

Từ bản 1.2.0, tiện ích có thể gửi lệnh "xin tin cũ" cho Zalo, tối đa 2 lời gọi mỗi phút, 60 mỗi giờ và 200 mỗi ngày (ngày tính theo giờ Việt Nam). Hiện chỉ có nút "Thử lấy tin cũ (2 lần gọi)" trong popup: gửi đúng một lệnh cho chat cá nhân (510) rồi một lệnh cho nhóm (511), cách nhau ít nhất 30 giây, và ghi kết quả vào báo cáo kỹ thuật (`thuTinCu`). Khoá phiên của Zalo không rời khỏi trang; báo cáo chỉ ghi đã thấy khoá hay chưa (`thayKhoaPhien`). Tiện ích không bao giờ gửi tin cho khách.

Bản 1.2.4: sửa lỗi sau khi phần nền ngủ, báo cáo kỹ thuật có thể báo 0 tab Zalo và lượt thử dừng với `khong-co-tab` (cầu nối nạp trước hook nên không nhận ra hook).

## Lấy tên nhóm (từ bản 1.3.0)

Zalo Web chỉ tải danh sách nhóm kèm mã, còn tên nhóm nằm trong bộ nhớ của trang, nên tiện ích ít khi thấy tên và hiện "Nhóm chưa rõ tên". Từ bản 1.3.0, khi có nhóm chưa tên, tiện ích nhờ chính trang Zalo hỏi tên giống `getGroupInfo` của zca-js: một lần POST `getmg-v2` tới dịch vụ nhóm của Zalo (chỉ chấp nhận https và `zalo.me` hoặc `*.zalo.me`), tối đa 20 nhóm mỗi lần, dùng cookie của trang. Đây là thêm một loại lời gọi Zalo: dùng chung nhật ký với 510/511 nên cùng giới hạn (cách nhau ít nhất 30 giây, 60 mỗi giờ, 200 mỗi ngày), mỗi lúc chỉ một lần gọi, không chạy khi đang thử xin tin cũ. Mã nhóm ẩn không bao giờ được gửi. Mỗi nhóm hỏi một lần rồi nghỉ 24 giờ.

- Khoá phiên (`zpw_enk`) chỉ nằm trong trang; phần nền chỉ gửi mã nhóm sang trang và nhận về tên cùng kết quả `{ok, reason, count}`.
- `zpw_ver` và `zpw_type` lấy từ địa chỉ trang tự gọi (Performance API, chỉ đọc); chưa thấy thì không đoán, chờ lượt sau (`khong-ro-phien-ban`).
- Lỗi nào khác (mạng, Zalo báo lỗi, giải mã, dữ liệu sai) thì dừng hẳn và không tự gọi nữa, popup ghi lý do. Bấm "Thử lấy tên nhóm" để chạy lại; nút này cũng cho phép hỏi lại các nhóm đã hỏi.
- Phần nền bị Chrome tạm dừng giữa lúc gửi: không rõ kết quả, không gửi lại và dừng (`khong-ro-ket-qua`) tới khi bấm "Thử lấy tên nhóm".
- Báo cáo kỹ thuật có `tenNhom` (chỉ số đếm: trạng thái, lý do, số nhóm chưa tên, số lần hỏi, số tên nhận được).

## Chưa hỗ trợ

- Chat mã hóa đầu cuối mà trang không giải mã được.
- Tin tới lúc không có tab Zalo nào mở chỉ về CRM khi Zalo Web được mở lại và tự tải tin cũ.
- Lịch sử chỉ gồm những tin Zalo Web tự tải (mở chat, cuộn lên). Bản 1.2.0 mới chỉ thử xin tin cũ, chưa đưa tin cũ đó về CRM theo kế hoạch riêng (xem mục dưới).
- Chat cá nhân chỉ có tên khi người kia nhắn; nhóm có tên sau khi Zalo tải thông tin nhóm hoặc sau khi tiện ích hỏi tên nhóm (xem mục trên).
- Gửi tin vào Zalo, trả lời từ CRM, tự động gửi hoặc lên lịch gửi.
- Tự đoán UID khi dữ liệu tài khoản chưa xuất hiện trong trang.

## Hạn chế đã biết (chủ dự án chấp nhận ngày 2026-12-12, sau 10 lượt review độc lập)

- Khi chạy thử xin tin cũ, một gói trả lời mà chính Zalo Web tự xin trong cùng tab có thể bị tính nhầm là trả lời của tiện ích.

- Mở hai tab Zalo Web cùng một tài khoản, một tab đang tải lại đúng lúc tiện ích quét tab, còn tab kia báo danh sách chat ẩn cũ hơn: chat vừa ẩn có thể bị coi là không ẩn ở tab kia. Nên chỉ mở một tab Zalo Web cho mỗi tài khoản.
- Hai máy cùng ghép một tài khoản Zalo có thể ghi đè danh sách chat của nhau trên CRM; tin bị CRM từ chối được thử lại 5 lần rồi bỏ (có đếm). Mỗi tài khoản chỉ nên ghép trên một máy.
- Lỗi ghi bộ nhớ của Chrome (hết hạn mức) hoặc phần nền bị dừng giữa chừng có thể để dữ liệu chat ẩn nằm tạm trên máy tới lần dọn kế tiếp (mỗi phút); không gửi lên CRM.
- Heartbeat vẫn gửi khi CRM báo sai tài khoản, để thiết bị tự nối lại; heartbeat chỉ mang mã tài khoản Zalo.

