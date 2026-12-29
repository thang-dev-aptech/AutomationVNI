# Lấy thêm tin cũ cho mọi chat (tiện ích Zalo 1.20.0)

Trạng thái: chủ dự án đã duyệt ngày 29/12/2026.

## Mục đích

Nút **Lấy thêm tin cũ** (1.15.0) bắt nhân viên mở từng nhóm và không có tin của chat cá nhân. Bản này: bấm một lần thì chạy cho mọi chat, như lần đồng bộ đầu.

## Cách làm

- **Đã chọn:** một "đợt" gồm nhiều lượt. Mỗi lượt vẫn là một lời gọi Zalo có giấy phép CRM riêng, đi qua đúng đường của nút cũ (nhóm) và của nút "Tải thêm chat cũ" (cá nhân).
- **Không chọn – lấy hết lịch sử trong một lần bấm:** hết 200 lượt một ngày và chiếm chỗ mọi việc khác.
- **Không chọn – nới danh sách 15 nhóm của phần tự động:** lần kết nối đầu sẽ lâu hơn nhiều cho mọi người.

Một đợt gồm:

1. Tối đa 5 lô tin cá nhân. Mỗi lô là một lời gọi `old-messages`, trả tin của nhiều chat 1-1 cùng lúc; không chọn được từng người. Con trỏ dùng chung với nút **Tải thêm chat cũ**.
2. Mỗi nhóm CRM đã nhận một trang, tối đa 50 tin, đi tiếp từ con trỏ đã lưu. Nhóm đã hết tin và nhóm ẩn thì bỏ qua. Nhóm có tin gần đây đi trước.

## Bất biến

- I1. Mỗi lời gọi Zalo có đúng một giấy phép CRM; nhịp 15–20 giây, 60 lượt mỗi giờ, 200 lượt mỗi ngày, 30 lô cá nhân mỗi ngày giữ nguyên.
- I2. Chat ẩn không gọi, không gửi; chưa biết danh sách ẩn thì không gọi.
- I3. Đợt không tiêu lượt và không đổi trạng thái của phần tự động (100 tin, 2 lượt, 15 nhóm).
- I4. Zalo báo lỗi khi lấy tin nhóm thì dừng an toàn như cũ. Lỗi ở lô cá nhân chỉ bỏ phần cá nhân của đợt.
- I5. Đợt chỉ thuộc đúng lần ghép và đúng tài khoản đã bấm.
- I6. Không thêm quyền, không thêm loại lời gọi, không đổi CRM.

## Điều kiện nghiệm thu

| Mã | Điều kiện |
| --- | --- |
| A1 | Bấm một lần khi không mở chat nào: mỗi nhóm chưa hết tin có đúng một lời gọi `group-history`, kể cả nhóm ngoài 15 nhóm của phần tự động; tối đa 5 lời gọi `old-messages`; tin tới CRM. |
| A2 | Bấm lần hai khi đợt đang chạy: không thêm lượt. Bấm khi đợt đã xong: đi tiếp từ con trỏ cũ. |
| A3 | Nhóm ẩn, kể cả ẩn giữa đợt, không có lời gọi nào. |
| A4 | Nhóm đã hết tin không được hỏi lại. Không còn gì để lấy: báo đã hết, không gọi Zalo. |
| A5 | Tạm dừng: không phát lượt mới. Tiếp tục: làm nốt, không lặp nhóm đã xong. Dùng chung một cặp nút với phần tự động. |
| A6 | Tiện ích khởi động lại giữa đợt thì đợt chạy tiếp; lượt không rõ kết quả thì không tự gọi lại. |
| A7 | Lô cá nhân lỗi, hết trần ngày riêng hoặc mất kết nối: bỏ phần cá nhân, nói lý do, vẫn lấy tin nhóm. |
| A8 | CRM từ chối tạm thời hoặc hết lượt chung: đợt giữ nguyên và tự chạy tiếp khi được phép. |
| A9 | Zalo báo lỗi khi lấy tin nhóm: dừng an toàn, đợt tạm dừng, nhóm lỗi ra khỏi đợt này; gỡ dừng rồi bấm Tiếp tục thì chạy nốt các nhóm sau. |
| A10 | Kết bạn sắp tới giờ thì đi trước đợt; đợt không chặn kết bạn. |
| A11 | Ghép sang CRM khác hoặc ngắt kết nối: đợt cũ không chạy và không hiện. |
| A12 | Bảng hiện số nhóm và số lô đã xong trên tổng số, thời gian ước tính, lý do đang đợi; trạng thái không chứa mã hay tên chat. |
