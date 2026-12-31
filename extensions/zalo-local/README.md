# VNI Zalo cá nhân: bản độc lập

Tiện ích Chrome quản lý khách, thẻ, ghi chú, nhắc việc và tin mẫu cho một tài khoản Zalo cá nhân. Không dùng CRM, không có máy chủ: mọi dữ liệu nằm trong Chrome trên máy này. Phần đọc trang Zalo dùng chung với `extensions/zalo` (bản CRM); phần riêng nằm trong thư mục này.

## Cài

```bash
node extensions/zalo-local/build.mjs
```

Lệnh tạo `extensions/zalo-local/dist/local` (nạp thẳng vào Chrome) và file `.zip` để gửi cho người dùng.

1. Giải nén file `.zip` vào một thư mục cố định, ví dụ `Tài liệu/vni-zalo`. Đừng xoá hay đổi chỗ thư mục này về sau.
2. Mở `chrome://extensions`, bật **Chế độ dành cho nhà phát triển**, bấm **Tải tiện ích đã giải nén** và chọn thư mục đó.
3. Mở `https://chat.zalo.me`, đăng nhập. Tab Zalo mở sẵn từ trước thì tải lại.
4. Bấm biểu tượng tiện ích để mở bảng bên, rồi bấm **Bắt đầu**.

Không bật cùng lúc với bản CRM trên một Chrome. Lỡ bật cả hai thì bản này đứng yên và báo tắt một trong hai.

## Cập nhật mà không mất dữ liệu

1. Vào **Sao lưu** và tải một bản về trước.
2. Giải nén bản mới **đè lên đúng thư mục cũ**.
3. Ở `chrome://extensions`, bấm nút tải lại của tiện ích, rồi tải lại tab Zalo.

**Đừng bấm Xoá tiện ích.** Chrome xoá luôn toàn bộ dữ liệu khi tiện ích bị gỡ.

## Sao lưu

- Bảng bên nhắc khi hơn 7 ngày chưa sao lưu. File sao lưu có tên, số điện thoại và ghi chú của khách, không mã hoá: cất như giấy tờ khách hàng.
- Khôi phục chỉ nhận file của đúng tài khoản Zalo đang dùng. Tin nhắn và thông tin lấy từ chat đang ẩn không có trong file sao lưu và không được đưa trở lại. Khách đã lưu số điện thoại thì phần bạn tự nhập (tên, số, ngày sinh, thẻ, ghi chú, nhắc việc) vẫn còn và vẫn vào file. Riêng người đã gắn thẻ **Không liên hệ Zalo** thì file còn giữ mã Zalo, để máy mới không liên hệ lại họ.
- Muốn sang máy khác thì sao lưu ở máy cũ, cài và bấm **Bắt đầu** ở máy mới, rồi khôi phục.
- File Excel nhập vào tối đa 2 MB và 1.000 khách. File xuất có trên 1.000 khách phải chia nhỏ khi nhập lại; sao lưu và khôi phục không bị giới hạn này.

## Gõ tắt tin mẫu

Đặt mã cho mẫu trong trang **Tin mẫu**, ví dụ `hp`. Trong ô chat Zalo gõ `/hp`, chọn bằng Enter, Tab hoặc chuột; Esc để thôi. Tiện ích chỉ thay chữ trong ô, **không bao giờ tự gửi**: đọc lại rồi tự bấm Enter.

- Tên khách chỉ được điền khi biết chắc đang mở đúng chat cá nhân đó. Chat nhóm hoặc chưa rõ chat thì dùng chữ thay thế của mẫu.
- Zalo không nhận chữ thì mẫu được chép sẵn, dán bằng Ctrl+V.
- Tắt được trong **Cài đặt**.

## Chưa có ở bản này

- Gửi tin, gửi hàng loạt và mời kết bạn: phần 2.
- Chúc sinh nhật và thả cảm xúc nhanh: phần 3.

## Ba điểm phải đo trên Zalo thật

Dùng tài khoản thử vài phút, mở vài chat, gõ tắt một mẫu, tự thả một cảm xúc, rồi bấm **Chép báo cáo** và xem mục `doLuong`. Mục này chỉ có số đếm, không có tên, mã hay nội dung.

| Điểm | Đọc ở đâu | Kết quả |
|---|---|---|
| Ô soạn tin có nhận chữ thay thế không | `oSoanTin`: `the` là loại ô, `soLanThay` là số lần nhận, `soLanKhongNhan` là số lần không nhận | **Chưa đo** |
| Danh sách bạn bè có ngày sinh không | `banBe`: `tong` người, bao nhiêu người có `dob` hoặc `sdob`, `kieuDob` là kiểu dữ liệu | **Chưa đo** |
| Thả cảm xúc: đường dẫn, mã tin phía máy khách, chat đang mở | `camXuc.duongDan`, `tinDen.coCliMsgId` so với `tinDen.tong`, và `bangBen.moChat` | **Chưa đo** |

Điểm nào không đạt thì chức năng dựa vào nó phải dừng lại để quyết định, không tự thay bằng cách khác.

## Chạy test

```bash
node --test extensions/zalo-local/test/*.test.mjs
```

Các file `*.chromium.test.mjs` cần Chromium và chạy với một trang Zalo giả trên máy; không file nào gọi Zalo thật.
