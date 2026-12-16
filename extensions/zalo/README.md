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

## Lấy lịch sử nhóm (từ bản 1.4.0)

Từ bản 1.4.0 tiện ích lấy tin cũ của **từng nhóm** bằng API HTTP mà Zalo Web dùng (`getrecentv2`/`getoldv2` của dịch vụ `group_cloud_message`, như `getCloudMessage` của zca-js). Mỗi lần hỏi đúng một nhóm, tối đa 50 tin, và tối đa 2 lần mỗi nhóm.

- **Trần 100 tin mỗi nhóm, tính theo lần cài.** Ngắt kênh, ghép lại hay đổi CRM không đặt lại bộ đếm (nằm trong IndexedDB); chỉ gỡ cài đặt tiện ích rồi cài lại mới xoá.
- **Chat cá nhân không lấy thêm**: Zalo không có API tương tự. Chat cá nhân giữ phần tin cũ đã có từ bản 1.3.0.
- Tiện ích không còn tự gửi lệnh 510/511. Nút "Thử lấy tin cũ" đã bỏ.
- Mọi lời gọi cần **giấy phép của CRM** (`POST active-calls`, dùng một lần, hạn 10 giây): CRM quyết định máy chính, khoảng cách (30 giây cùng máy, 120 giây khác máy), 60 lời gọi mỗi giờ và 200 mỗi ngày (giờ Việt Nam). Tên nhóm cũng đi qua giấy phép này. Trang Zalo kiểm lại hạn phát ngay trước khi gọi.
- **Dừng an toàn**: lời gọi không rõ kết quả, hoặc Zalo báo lỗi, thì CRM dừng mọi lời gọi của kênh. Popup hiện lý do; chỉ bấm "Gỡ dừng an toàn" mới chạy tiếp. "Tạm dừng"/"Tiếp tục" chỉ là lệnh cục bộ, không gỡ được dừng an toàn.
- Không hỏi nhóm ẩn. Chỉ chạy khi **đúng một** tab Zalo đang mở: hãy chỉ mở một tab Zalo trong lúc lấy lịch sử.
- Báo kỹ thuật có `lichSu` (chỉ số đếm và lý do, không có mã nhóm, tên hay nội dung) và hai cờ `coImei`, `coDiaChiLichSu`.

**Bước triển khai.** Cập nhật mọi máy đã ghép lên 1.4.0 và tải lại mọi tab Zalo trước khi để tự chạy. CRM không cấp giấy phép cho tới khi mọi máy của kênh đã "bàn giao" (gửi một lần khi cập nhật) và đã qua thời gian chờ sau máy từng chạy 1.3 (tối đa khoảng 25 giờ). Máy không còn dùng thì admin thu hồi trong CRM; trước khi thu hồi một máy 1.3, hãy đóng tab Zalo hoặc cập nhật tiện ích trên máy đó. Popup hiện "Chờ các máy khác cập nhật" trong lúc chờ.

**API cloud chưa chạy thử với tài khoản thật** (hình dạng lấy từ zca-js, 2026-11-27). Nếu Zalo đổi API, tiện ích dừng an toàn (`sai-du-lieu`, `loi-zalo-<mã>`), không lặp. Lần thử thật đầu nên xem `coImei`, `coDiaChiLichSu` và lý do dừng.

## Ảnh đại diện và số điện thoại của tài khoản đã ghép (kế hoạch 16/12/2026)

Tiện ích gửi lên CRM ảnh đại diện và **trạng thái** số điện thoại của chính tài khoản Zalo đang ghép (không phải của khách). Chỉ Admin thấy, trong Cài đặt → Zalo cá nhân.

- **Nguồn:** object `profile` mà Zalo Web tự đọc (`userId`, `avatar`, `phoneNumber`, như `fetchAccountInfo` của zca-js). Chỉ nhận khi `userId` trùng UID đăng nhập; hồ sơ của người khác bị bỏ. Trường nào trang không có thì coi là chưa biết, không xoá dữ liệu cũ.
- **Ảnh:** chỉ HTTPS, đúng miền trong `AVATAR_HOSTS` (`core.js`, trùng `ZaloPersonalProfileRules.AvatarHosts` ở backend), cổng mặc định, không tham số, không phần sau `#`. Ảnh miền khác bị bỏ và CRM hiện chữ cái đầu. CRM tải ảnh với `referrerPolicy="no-referrer"`.
- **Số:** hook phân loại ngay trong trang (`classifyOwnPhone`, cùng bảng quy tắc với backend): `full`, `hidden` (có ký tự che), `missing` (trống), `unverified` (còn lại). **Chữ số không bao giờ rời trang**: sự kiện DOM, bộ nhớ tiện ích, hàng đợi, báo cáo và request chỉ có trạng thái. Vì kênh DOM giữa trang và tiện ích không riêng tư, `full` được gửi thành `unverified` cho tới khi có đường truyền riêng (kế hoạch mục 3.2). Backend và CRM đã sẵn sàng cho `full` kèm số E.164 (CRM che số, bấm mới hiện).
- **Gửi:** `PUT /api/zalo-personal/profile` của đúng liên kết và UID đang ghép, chỉ khi tab của tài khoản đó đang mở. Mỗi phần giữ lần thấy mới nhất (backend cũng so `observedAt`). CRM chưa có API này (404/405) thì nghỉ 24 giờ; 400/403 thì bỏ bản chờ; lỗi mạng thì thử lại có giãn cách. Lỗi hồ sơ không khoá tin, danh sách ẩn hay ghép nối. Ngắt tài khoản trong CRM xoá hồ sơ; ghép lại không khôi phục.
- **Chưa đối chiếu trên Zalo Web thật** (kế hoạch mục 1): tên trường, miền ảnh và các dạng số mới lấy từ zca-js và dữ liệu giả. Lần thử thật đầu nên xem CRM hiện ảnh hay chữ cái đầu, và trạng thái số.

## Lấy tên nhóm (từ bản 1.3.0)

Zalo Web chỉ tải danh sách nhóm kèm mã, còn tên nhóm nằm trong bộ nhớ của trang, nên tiện ích ít khi thấy tên và hiện "Nhóm chưa rõ tên". Từ bản 1.3.0, khi có nhóm chưa tên, tiện ích nhờ chính trang Zalo hỏi tên giống `getGroupInfo` của zca-js: một lần POST `getmg-v2` tới dịch vụ nhóm của Zalo (chỉ chấp nhận https và `zalo.me` hoặc `*.zalo.me`), tối đa 20 nhóm mỗi lần, dùng cookie của trang. Đây là thêm một loại lời gọi Zalo: dùng chung nhật ký với lịch sử nhóm nên cùng giới hạn (cách nhau ít nhất 30 giây, 60 mỗi giờ, 200 mỗi ngày), mỗi lúc chỉ một lần gọi; từ bản 1.4.0 cũng cần giấy phép của CRM và đi qua cùng một ô chạy với lịch sử. Mã nhóm ẩn không bao giờ được gửi. Mỗi nhóm hỏi một lần rồi nghỉ 24 giờ.

- Khoá phiên (`zpw_enk`) chỉ nằm trong trang; phần nền chỉ gửi mã nhóm sang trang và nhận về tên cùng kết quả `{ok, reason, count}`.
- `zpw_ver` và `zpw_type` lấy từ địa chỉ trang tự gọi (Performance API, chỉ đọc); chưa thấy thì không đoán, chờ lượt sau (`khong-ro-phien-ban`).
- Lỗi nào khác (mạng, Zalo báo lỗi, giải mã, dữ liệu sai) thì dừng hẳn và không tự gọi nữa, popup ghi lý do. Bấm "Thử lấy tên nhóm" để chạy lại; nút này cũng cho phép hỏi lại các nhóm đã hỏi.
- Phần nền bị Chrome tạm dừng giữa lúc gửi: không rõ kết quả, không gửi lại và dừng (`khong-ro-ket-qua`) tới khi bấm "Thử lấy tên nhóm".
- Báo cáo kỹ thuật có `tenNhom` (chỉ số đếm: trạng thái, lý do, số nhóm chưa tên, số lần hỏi, số tên nhận được).

## Chưa hỗ trợ

- Chat mã hóa đầu cuối mà trang không giải mã được.
- Tin tới lúc không có tab Zalo nào mở chỉ về CRM khi Zalo Web được mở lại và tự tải tin cũ.
- Lịch sử chỉ gồm những tin Zalo Web tự tải (mở chat, cuộn lên). Từ bản 1.4.0 tiện ích lấy thêm tối đa 100 tin cũ mỗi nhóm (xem mục trên).
- Chat cá nhân chỉ có tên khi người kia nhắn; nhóm có tên sau khi Zalo tải thông tin nhóm hoặc sau khi tiện ích hỏi tên nhóm (xem mục trên).
- Gửi tin vào Zalo, trả lời từ CRM, tự động gửi hoặc lên lịch gửi.
- Tự đoán UID khi dữ liệu tài khoản chưa xuất hiện trong trang.

## Hạn chế đã biết (chủ dự án chấp nhận ngày 2026-12-12, sau 10 lượt review độc lập)

- Chỉ một tab Zalo: tab thứ hai mở đúng trong khoảng từ lần kiểm tab cuối của phần nền tới lúc gọi (tối đa vài giây) có thể không bị phát hiện kịp; lời gọi đó vẫn có giấy phép và vẫn kiểm chat ẩn (chủ dự án chấp nhận 2026-12-14).

- Mở hai tab Zalo Web cùng một tài khoản, một tab đang tải lại đúng lúc tiện ích quét tab, còn tab kia báo danh sách chat ẩn cũ hơn: chat vừa ẩn có thể bị coi là không ẩn ở tab kia. Nên chỉ mở một tab Zalo Web cho mỗi tài khoản.
- Hai máy cùng ghép một tài khoản Zalo có thể ghi đè danh sách chat của nhau trên CRM; tin bị CRM từ chối được thử lại 5 lần rồi bỏ (có đếm). Mỗi tài khoản chỉ nên ghép trên một máy.
- Lỗi ghi bộ nhớ của Chrome (hết hạn mức) hoặc phần nền bị dừng giữa chừng có thể để dữ liệu chat ẩn nằm tạm trên máy tới lần dọn kế tiếp (mỗi phút); không gửi lên CRM.
- Heartbeat vẫn gửi khi CRM báo sai tài khoản, để thiết bị tự nối lại; heartbeat chỉ mang mã tài khoản Zalo.

