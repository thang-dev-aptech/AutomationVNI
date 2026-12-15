# Tiện ích Zalo: lấy tên nhóm (được cập nhật cho 1.4.0)

Ngày 2026-12-14. Cách hỏi getmg-v2 vẫn được dùng; vận hành hiện hành theo kế hoạch [history phase 2](../plans/2026-12-14-zalo-extension-history-phase2.md).

## Cập nhật 1.4.0

- getmg-v2 dùng chung ô `activeRun`, giấy phép CRM một lần, khoảng cách tối thiểu 30 giây, trần 60/giờ và 200/ngày, cùng `activeHalt` theo kênh với lịch sử nhóm.
- Không còn lời gọi chủ động 510/511, vì vậy tên nhóm không chia sẻ bộ đếm với các lệnh đó. Lịch sử nhóm được hỏi riêng qua getrecentv2/getoldv2, tối đa 100 tin mỗi nhóm; chat cá nhân không lấy thêm.
- Lỗi Zalo hoặc kết quả không rõ tạo dừng an toàn phía CRM. Chỉ gỡ đúng lần dừng bằng `link` và `haltSeq`; không có nút thử lại bỏ qua dừng.
- Những mô tả 1.3.0 còn lại dưới đây ghi lại lịch sử triển khai. Chỗ nào nói về `nameRun`, `groupAskedAt`, `group-names-retry` hoặc nhịp 510/511 đã được thay bởi quy tắc ở kế hoạch phase 2.

## Vấn đề

Popup hiện "Nhóm chưa rõ tên". Tên nhóm chỉ tới tiện ích qua `gridInfoMap` của getmg-v2. Zalo Web liệt kê nhóm bằng getlg/v4 (chỉ mã và phiên bản), giữ tên trong bộ nhớ trang và chỉ gọi getmg-v2 khi nhóm đổi, nên hook gần như không thấy tên.

## Cách làm

Trang tự hỏi tên giống `getGroupInfo` của zca-js:

- POST `<zpw_service_map.group[0]>/api/group/getmg-v2?zpw_ver=..&zpw_type=..`, thân form `params=<mã hoá { gridVerMap: JSON({ [id]: 0 }) }>`, có cookie.
- Mã hoá AES-CBC, khoá là base64 của `zpw_enk`, IV 16 byte 0, PKCS7, kết quả base64. Phản hồi `{ error_code, data }`: giải bằng decodeURIComponent rồi AES-CBC, ra `{ error_code, data: { gridInfoMap } }` (0 đến 2 lớp bọc).
- Hook (thế giới MAIN) lấy khoá và địa chỉ dịch vụ nhóm từ đối tượng đăng nhập mà nó đã nhận ra; khoá chỉ nằm trong bộ nhớ trang. Địa chỉ chỉ nhận khi `https:` và `zalo.me` hoặc `*.zalo.me`. `zpw_ver`/`zpw_type` đọc (chỉ đọc) từ `performance.getEntriesByType('resource')` của máy chủ Zalo, lấy địa chỉ gần nhất có đủ cả hai; không có thì không đoán.
- Lệnh cầu nối `request-group-names` (tối đa 20 mã, chờ 20 giây; kiểm tra trước `dryRun` chờ 5 giây, không gọi mạng). Hook trả `{ ok, reason, count }`. Lý do: `da-gui`, `khong-co-khoa`, `khong-co-dia-chi`, `khong-ro-phien-ban`, `loi-mang`, `loi-zalo-<số>`, `loi-giai-ma`, `sai-du-lieu` (kiểm tra trước thêm `san-sang`; `dang-chay`, `khong-co-hook` do cầu nối).
- Tên đi qua `readObject` và sự kiện `groups` có sẵn rồi vào `learnNames`; CRM nhận tên thật qua PUT chats như mọi lần đổi tên.
- Phần nền (1.3.0): ứng viên là nhóm trong danh bạ hoặc danh sách chat chưa có tên thật (trống, trùng mã, hoặc bắt đầu bằng "Nhóm chưa rõ tên"), không ẩn, chưa hỏi trong 24 giờ (`groupAskedAt`, bỏ mục quá hạn, tối đa 2000). Bản 1.4.0 chuyển sang `activeRun`, giấy phép CRM và `nextCallAt`; không còn bộ đếm 510/511.
- Tự chạy khi đã ghép nối, không bị chặn, có tab đúng tài khoản và đã biết danh sách chat ẩn. Kiểm tra trước chưa sẵn sàng (chưa có khoá, địa chỉ hay phiên bản) thì chờ lượt sau với trạng thái `waiting`, không tính vào giới hạn vì chưa gọi gì.
- Mọi lý do khác `da-gui` sau khi đã gửi thì dừng: `groupNames: { status: 'paused', reason }`, không tự gọi nữa tới khi bấm "Thử lấy tên nhóm" (`group-names-retry`, chỉ từ trang của tiện ích), nút này xoá trạng thái dừng và danh sách đã hỏi.
- Phần nền thức dậy thấy `nameRun` ở pha `sending` (không rõ kết quả): giống lượt thử xin tin cũ, dừng với lý do `khong-ro-ket-qua`, giữ các mã đã ghi là đã hỏi, không gửi lại, và chờ người dùng bấm "Thử lấy tên nhóm".
- Bấm "Thử lấy tên nhóm" (`group-names-retry`) và ngắt kết nối đều xoá `groupAskedAt`; cả hai do người dùng chủ động, và giới hạn tốc độ theo `callLog` vẫn áp dụng (`callLog` không bị xoá khi ngắt kết nối).
- Yêu cầu gửi dạng `application/x-www-form-urlencoded` như zca-js (thân là đối tượng `URLSearchParams`); test máy chủ giả kiểm tra tiêu đề này.
- Báo cáo kỹ thuật: `tenNhom: { status, reason, soNhomChuaTen, soLanHoi, soTenNhanDuoc }`, chỉ số đếm.

## Bất biến

- I1: khoá phiên và mọi dữ liệu khoá không rời trang (không phát ra, không có trong trả lời, bộ nhớ hay báo cáo). Sang trang chỉ có mã nhóm; về chỉ có tên (sự kiện `groups`) và `{ ok, reason, count }`.
- I2: hook không gửi gì mới ngoài đúng một POST getmg-v2 tới máy chủ đã kiểm tra; không endpoint Zalo nào khác, không gửi tin.
- I3: tổng tốc độ 510/511 và getmg-v2 không vượt giới hạn có sẵn (30 giây cộng ngẫu nhiên, 60 mỗi giờ, 200 mỗi ngày); mỗi lúc một lần gọi; không bao giờ có hai lần gọi cách nhau dưới khoảng tối thiểu; kết quả không rõ thì không gửi lại. Không chạy khi lượt thử xin tin cũ đang chạy.
- I4: mã nhóm ẩn không bao giờ gửi tới Zalo hay CRM; xử lý chat ẩn không đổi; mã nhóm ẩn bị xoá khỏi `groupAskedAt`.
- I5: lượt thử xin tin cũ, hàng đợi, ghép nối, chat ẩn giữ nguyên hành vi; test cũ vẫn qua.
- I6: trang Zalo không phải kẻ tấn công (chủ dự án đã chấp nhận): không thêm lớp chống trang giả mạo sự kiện DOM hay prototype.

## Tiêu chí nghiệm thu và test

- AC1 (`test/core.test.mjs`): mã hoá và giải mã AES-CBC khớp Node `aes-256-cbc` IV 0; nội dung form; đọc phản hồi; kiểm tra địa chỉ và phiên bản; chọn ứng viên (chưa tên, không ẩn, chưa hỏi 24 giờ, tối đa 20); dùng chung nhật ký gọi với lượt thử.
- AC2 (`test/chromium.test.mjs`, test thứ ba): nhóm chưa tên có tin thì đúng một POST; máy chủ giả giải mã `params`, thấy `gridVerMap` chỉ có mã nhóm không ẩn; popup hiện tên thật; CRM nhận tên thật qua PUT chats; mã nhóm ẩn không có trong yêu cầu nào. Test chỉ sửa bản chép của `core.js` để cho phép địa chỉ loopback thay cho https và `*.zalo.me`.
- AC3: máy chủ giả trả `error_code: -1` thì `groupNames` dừng với `loi-zalo--1`, không gọi thêm; bấm thử lại thì chạy tiếp. Nhóm mới tới ngay sau một lần gọi thì chưa được hỏi (giới hạn tốc độ dùng chung). Phần nền dậy giữa lúc gửi thì không gửi lại và dừng với `khong-ro-ket-qua`.
- AC4: báo cáo kỹ thuật có `tenNhom` đúng số đếm và không chứa khoá, mã nhóm, tên nhóm, `zpw_enk`; khoá không có trong bộ nhớ.
- AC5: mọi test cũ vẫn qua.
