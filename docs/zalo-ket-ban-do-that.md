# Đo gửi lời mời kết bạn trên Zalo thật

Hai lời gọi tìm số và mời kết bạn mới chạy với Zalo giả trong bộ test. Đo xong bốn việc dưới đây rồi mới bật cho nhân viên.

## Chuẩn bị

- Các tài khoản Zalo của trung tâm, không dùng số của khách:
  - **A**: ghép với tiện ích.
  - **B**: nhận lời mời, chưa là bạn của A.
  - **C**: đã là bạn của A.
  - **D**: chưa là bạn của A, để thử lời chào dài.
  - **E** (nếu có): một số di động của trung tâm chưa đăng ký Zalo.
- CRM đặt `ZaloFriendInvites:Mode` = `TestPhones` và ghi đúng các số của B, C, D và E, không thêm số nào khác. Cách đặt: `docs/DEPLOYMENT.md`.
- Tiện ích 1.9.0, đúng một tab Zalo Web của A.
- Mỗi số chỉ được mời một lần, nên cần đo lại thì phải dùng số khác.

## Bốn phép đo

| # | Làm gì | Đúng khi | Ghi lại nếu khác |
|---|---|---|---|
| 1 | Màn Kết bạn: chọn khách có số của B, lời chào ngắn, gửi | B nhận đúng một lời mời với đúng lời chào; màn hiện "Đã mời" | Trạng thái trên màn và mã trong lý do dừng |
| 2 | Gửi cho E (không có số này thì ghi "chưa đo") | Màn hiện "Không tìm thấy", lượt không bị dừng | Như trên |
| 3 | B đồng ý kết bạn rồi nhắn cho A một tin | Tin về CRM vào đúng khách đã mời, không tạo khách thứ hai | CRM có một hay hai khách |
| 4 | Hai lượt: gửi cho C; rồi gửi cho D với lời chào đúng 150 ký tự | C: "Đã là bạn", không dừng. D: thấy đủ 150 ký tự | Trạng thái, mã, số chữ D thấy |

## Gửi lại kết quả

- Bấm **Chép báo cáo** trên bảng bên rồi gửi báo cáo đó. Báo cáo không có số điện thoại, lời chào hay mã Zalo.
- Kèm bảng trên với cột "Đúng / Khác". Không gửi số điện thoại, tên hay nội dung chat.

## Sau khi đo

- Bốn phép đều đúng: chủ dự án quyết định đổi sang `On`.
- Có phép khác: để `Off`, sửa tiện ích theo mã ghi được rồi đo lại.
