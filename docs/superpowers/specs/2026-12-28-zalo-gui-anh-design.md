# Gửi ảnh Zalo cá nhân từ CRM (tiện ích 1.18.0)

Nối tiếp [bản thiết kế gửi chữ](2026-12-25-zalo-gui-tin-design.md), §12. Mọi luật của gửi chữ giữ nguyên nếu dưới đây không nói khác.

## 1. Phạm vi

- Nhân viên chọn **một** ảnh JPG, PNG hoặc WebP từ máy tính, có thể kèm chữ (tối đa 2.000 ký tự), gửi cho khách hoặc nhóm.
- Ảnh tối đa 8 MB.
- Chưa làm: nhiều ảnh một lần, video, tệp, dán ảnh, nén ảnh, xem lại ảnh của người khác đang gửi.

## 2. Luồng

1. CRM nhận ảnh, kiểm định dạng theo byte đầu, mã hoá và giữ tạm trong cơ sở dữ liệu cùng lượt gửi (`Kind = "image"`).
2. Máy đang mở Zalo nhận lượt như với chữ. Phản hồi chỉ có kích thước ảnh, không có ảnh.
3. Đúng máy đó, với đúng mã nhận lượt đó, tải ảnh về một lần làm việc (`POST send/image`).
4. Trang Zalo **tải ảnh lên** dịch vụ tệp của Zalo theo từng phần. Bước này chưa gửi gì cho khách.
5. Trang Zalo gọi **đúng một** lời gọi gửi, mang mã ảnh và chữ.
6. Máy báo kết quả kèm địa chỉ ảnh trên Zalo; CRM ghi một dòng tin có ảnh và xoá ảnh tạm.

Hỏng ở bước 3 hay 4 là "Chưa gửi" (lý do `loi-tai-anh` hoặc `chua-goi`). Chỉ từ bước 5 mới có thể là "Chưa rõ".
Lỗi Zalo ở bước 4 không tạm dừng tài khoản vì chưa phải lời gọi gửi; lỗi ở bước 5 theo đúng luật của chữ.

## 3. Thời hạn

| Mốc | Chữ | Ảnh |
|---|---|---|
| Từ lúc chuẩn bị tới lúc gọi gửi | 10 giây | 80 giây |
| Máy phải báo kết quả sau khi nhận lượt | 45 giây | 120 giây |
| Tải ảnh từ CRM / lên Zalo | – | 20 / 45 giây |

Lượt ảnh kéo dài nên giãn cách 3/10 giây tính từ lúc lượt ảnh **có kết quả**, không phải từ lúc nhận.
Trong lúc đưa ảnh lên, máy không hỏi chờ; CRM vẫn coi máy đó là sẵn sàng tới hết hạn báo kết quả, nên lượt của khách khác vào hàng chờ bình thường.

## 4. Máy dùng bản cũ

- Máy dưới 1.18.0 vẫn gửi chữ như cũ, và không bao giờ được giao hay được báo có việc là lượt ảnh.
- Không máy 1.18.0 nào sẵn sàng: nút ảnh bị khoá và có câu giải thích; lời tạo lượt ảnh bị từ chối (`ban-cu-anh`).

## 5. Khớp với tin thấy lại

- Có mã tin Zalo: khớp theo mã, như chữ.
- Không có mã: ảnh "Chưa rõ" **không** tự khớp theo nội dung, vì một ảnh khác gửi tay trong cùng phút trông giống hệt.
  Chỉ khi nhân viên đã bấm "Khách đã nhận" mới khớp với tin ảnh cùng chữ kèm trong khoảng thời gian của lượt, để không hiện hai dòng.
- Dòng tạm sau "Khách đã nhận" ghi `[Hình ảnh]` và chữ kèm.

## 6. Ràng buộc không được vi phạm

- I1. Ảnh chỉ nằm trong CRM khi lượt còn mở; lượt có kết quả, bị huỷ, bị đóng hoặc quá 24 giờ thì ảnh bị xoá. Không ghi ra thư mục tệp công khai.
- I2. Chỉ máy đang giữ lượt, trong lúc lượt "đã nhận", tải được ảnh.
- I3. Không bao giờ báo "Chưa gửi" khi đã gọi bước 5, và không bao giờ tự gửi lại.
- I4. Ảnh, chữ kèm và người nhận không vào nhật ký, kho của tiện ích hay báo cáo kỹ thuật. Riêng địa chỉ ảnh trên Zalo của lượt đã gửi
  nằm trong báo cáo kết quả chờ CRM nhận (tối đa 20 báo cáo, nhận xong thì xoá), như địa chỉ ảnh của tin thấy lại.
- I5. Chỉ nhân viên bấm mới tạo được lượt ảnh; không đường tự động hay AI nào gọi tới.
- I6. Gửi chữ không đổi hành vi, kể cả với máy bản cũ.
- I7. Chat ẩn bị từ chối trước khi tải ảnh lên Zalo.

## 7. Tiêu chí nghiệm thu

| Mã | Tình huống | Kết quả |
|---|---|---|
| A1 | Gửi ảnh hợp lệ kèm hoặc không kèm chữ | một lượt `image`, ảnh trong CSDL đã mã hoá |
| A2 | GIF, tệp giả đuôi ảnh, rỗng, trên 8 MB, chữ 2.001 ký tự, kích thước sai | bị từ chối, không có lượt, không có ảnh |
| A3 | Chỉ máy 1.17.x sẵn sàng | tạo lượt ảnh bị từ chối `ban-cu-anh`; gửi chữ vẫn được |
| A4 | Hàng chờ có ảnh rồi chữ, máy 1.17.x hỏi | nhận lượt chữ; chỉ còn ảnh thì được báo không có việc |
| A5 | Máy khác, mã khác, lượt đã xong hay chưa nhận | không tải được ảnh |
| A6 | Lượt gửi xong, chưa gửi, huỷ, quá hạn, tắt gửi, "Khách đã nhận", bản tin thấy lại | không còn ảnh của lượt |
| A7 | "Gửi lại" lượt ảnh "Chưa rõ" | lượt mới có đúng ảnh và chữ, lượt cũ không còn ảnh |
| A8 | Báo "đã gửi" kèm địa chỉ ảnh, trước hoặc sau bản tin thấy lại | một dòng tin có ảnh |
| A9 | Ảnh nhận 46 giây chưa báo / 121 giây chưa báo | còn "Đang gửi" / "Chưa rõ" |
| A10 | Ảnh mất 40 giây rồi có lượt cho khách khác | khách sau chờ 10 giây kể từ khi ảnh xong |
| A11 | Ảnh "Chưa rõ" rồi thấy một tin ảnh khác của tài khoản | vẫn "Chưa rõ"; sau "Khách đã nhận" thì còn một dòng |
| A12 | Trang: ảnh lớn hơn một phần | đủ các phần đúng thứ tự, rồi đúng một lời gọi gửi |
| A13 | Trang: một phần lỗi mạng, lỗi Zalo, hoặc không trả mã ảnh | 0 lời gọi gửi, báo "Chưa gửi" |
| A14 | Trang: chat ẩn, đổi tài khoản, quá hạn | 0 lời gọi tải lên hoặc 0 lời gọi gửi |
| A15 | Phần nền bị tắt lúc đang tải ảnh / lúc đã gọi gửi | "Chưa gửi" / "Chưa rõ" |
| A16 | Nhật ký và sự kiện của trang | không có ảnh, chữ kèm, mã người nhận |
| A17 | Giao diện: chọn, xem trước, bỏ ảnh; gửi lỗi mạng rồi gửi lại | cùng `requestId`, không mất ảnh |
| A18 | Chưa đăng nhập, sai vai trò, thẻ máy tạo lượt, thẻ nhân viên tải ảnh | bị từ chối |

## 8. Phải đo trên Zalo thật trước khi cho nhân viên dùng

Tham số tải lên và gửi lấy theo zca-js, **chưa đo**: cá nhân và nhóm; JPG, PNG, WebP; ảnh trên 3 MB (nhiều phần); ảnh dọc; có và
không kèm chữ; bản tin thấy lại có đúng mã tin không. Cỡ mỗi phần lấy từ cài đặt trang đã tải; không thấy thì dùng 3 MB.
