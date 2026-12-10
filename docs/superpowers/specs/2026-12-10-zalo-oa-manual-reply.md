# Zalo OA: nhân viên trả lời tin từ CRM (t5)

Phạm vi: gửi tin thủ công tới khách Zalo (Direct) hoặc nhóm GMF từ CRM, đối chiếu echo, trạng thái trả lời cho giao diện.
Không gồm tin hẹn giờ, gửi hàng loạt hay chế độ mock: các đường này bị chặn và không bao giờ gọi Zalo.

## 1. Lượt gửi (ZaloOaOutboundAttempts)

Mỗi lần bấm gửi tạo một dòng. Mỗi hội thoại chỉ có tối đa một dòng đang mở (Sending hoặc Uncertain), do chỉ mục unique một phần.

```
            Claim                      Zalo trả message_id
 (none) ───────────► Sending ───────────────────────────────► Sent
                      │  │
   Zalo trả lỗi rõ    │  │ timeout, đứt kết nối, 5xx, body hỏng, thiếu message_id,
   (hoặc từ chối kết  │  │ hoặc tiến trình chết (Sending quá 2 phút)
   nối)               ▼  ▼
                   Failed  Uncertain ── echo khớp / đối chiếu ──► Sent
                              │
                              │ nhân viên xác nhận gửi lại (confirmUncertain)
                              ▼
                          Abandoned ── echo/phản hồi muộn gắn message_id (vẫn Abandoned)
```

- Sent, Failed, Abandoned là trạng thái cuối. Failed cho phép gửi lại ngay, kể cả cùng nội dung.
- Sending quá 2 phút được coi là Uncertain: lúc gửi tiếp, trong worker phục hồi (ghi vào DB), còn API đọc chỉ tính ra và không ghi.
- Abandoned giữ message_id nếu Zalo xác nhận muộn, để echo của tin cũ không hoàn tất nhầm lượt mới.
- Nội dung chỉ lưu dạng mã hoá trong lúc cần ghi PageMessage hoặc xác nhận; được xoá khi lượt hoàn tất, và dọn sau 24 giờ với Abandoned.

### Vì sao từ chối xác nhận muộn (ZALO_UNCERTAIN_ALREADY_RESOLVED)

Xác nhận gửi lại có nghĩa là nhân viên đã nhìn thấy một lượt Uncertain cụ thể và chấp nhận khả năng khách nhận hai lần.
Nếu lượt đó đã có kết quả (echo vừa hoàn tất nó, hoặc người khác đã xác nhận và gửi lại xong) thì khách đã nhận tin, gửi tiếp sẽ gửi trùng.
Vì vậy:

- `confirmUncertain=true` mà hội thoại không có lượt Uncertain: từ chối, 0 lần gọi Zalo.
- `uncertainAttemptId` có giá trị mà khác lượt Uncertain hiện tại: từ chối cùng mã.
- Kiểm tra lặp lại trong transaction của `ConfirmAndClaimAsync`: câu UPDATE có điều kiện (id = lượt đã thấy, trạng thái Uncertain) lấy khoá dòng; nếu echo hoặc người xác nhận trước đã đổi lượt đó, câu UPDATE ảnh hưởng 0 dòng, transaction rollback, không gửi.
- Giao diện đọc `replyPolicy.uncertainAttemptId` (chỉ có khi state = DeliveryUncertain) và gửi kèm khi xác nhận.

## 2. Mã lỗi API (POST /api/PageMessage/{id}/send, HTTP 400)

Mã tạo từ lý do bằng quy tắc PascalCase sang SNAKE_CASE có tiền tố `ZALO_`; riêng cửa sổ đóng là `REPLY_WINDOW_CLOSED`.

| Mã | Ý nghĩa | Gọi Zalo |
|---|---|---|
| ZALO_OA_DISABLED | cờ tắt, thiếu cấu hình hoặc kênh mock | không |
| ZALO_RECONNECT_REQUIRED | OA ngắt kết nối hoặc thiếu token | không |
| ZALO_INVALID_TEXT | rỗng hoặc quá 2.000 ký tự | không |
| ZALO_REPLY_TARGET_INVALID | tin gốc không hợp lệ, đã xoá, của OA hoặc không thuộc hội thoại | không |
| REPLY_NOT_SUPPORTED | kênh khác Zalo không hỗ trợ trả lời một tin cụ thể | không |
| ZALO_CONVERSATION_TYPE_UNKNOWN | không biết là Direct hay nhóm | không |
| ZALO_DIRECT_INTERACTION_UNVERIFIED | thiếu bằng chứng tương tác đúng OA và UID | không |
| REPLY_WINDOW_CLOSED | quá 7 ngày kể từ tương tác mới nhất (hoặc Zalo trả -230, -232) | không (hoặc có, nếu do Zalo) |
| ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED | quá 48 giờ từ tin nhắn của khách, cần `acknowledgeFee` | không |
| ZALO_SEND_IN_PROGRESS | đang có lượt Sending còn mới | không |
| ZALO_DELIVERY_UNCERTAIN | chưa rõ khách nhận chưa; cần echo hoặc xác nhận | có hoặc không |
| ZALO_UNCERTAIN_ALREADY_RESOLVED | lượt Uncertain đã có kết quả, tải lại hội thoại | không |
| ZALO_CONFIRMATION_REQUIRED | không xác định được nhân viên xác nhận | không |
| ZALO_CLIENT_REQUEST_MISMATCH | `clientRequestId` đã dùng với nội dung khác | không |
| ZALO_SENDER_RECORD_FAILED, ZALO_CONFIRMATION_LOG_FAILED | không ghi được người gửi hoặc nhật ký xác nhận | không |
| ZALO_ACCESS_TOKEN_INVALID | Zalo trả -216, -220 | có |
| ZALO_RATE_LIMITED | -32 | có |
| ZALO_QUOTA_EXCEEDED | -211, -218 | có |
| ZALO_RECIPIENT_UNAVAILABLE | -213, -217, -227, -244 | có |
| ZALO_PERMISSION_DENIED | -221, -223, -224, -235, -209, -212 | có |
| ZALO_PAYMENT_UNAVAILABLE | -320, -321 | có |
| ZALO_NIGHT_RESTRICTION | -234 | có |
| ZALO_INVALID_CONTENT | -201, -210 | có |
| ZALO_GROUP_EXPIRED, ZALO_GROUP_NOT_OWNED, ZALO_GROUP_UNAVAILABLE, ZALO_GROUP_CHECK_FAILED | kiểm tra nhóm (getgroup) thất bại | không gọi gửi |
| ZALO_PROVIDER_REJECTED | mã Zalo khác | có |
| MESSAGE_SEND_FAILED | lỗi không lường trước; thông điệp chung, không lộ chi tiết | tuỳ |

Thông điệp gốc của Zalo, token, UID, group_id và nội dung tin không xuất hiện trong response lỗi, log hay ApiLog (có test quét).

## 3. Đối chiếu echo

Zalo gửi webhook `oa_send_text` hoặc `oa_send_group_text` cho tin OA gửi qua API. Echo được ghi vào PageMessages (INSERT ... ON CONFLICT DO NOTHING theo message_id) rồi `SettleByEchoAsync` khoá mọi lượt của hội thoại và chọn lượt theo thứ tự:

1. Lượt đã sở hữu message_id này: đánh dấu Sent (nếu chưa), không đổi gì khi lặp.
2. Lượt Abandoned cũ nhất cùng nội dung chưa có message_id: gắn message_id, không hoàn tất (lượt Abandoned giữ nguyên).
3. Lượt Uncertain (hoặc Sending quá 2 phút) cùng nội dung chưa có message_id, bắt đầu không muộn hơn echo 5 giây: chuyển Sent.

Khớp nội dung bằng SHA-256 của `conversationId + nội dung đã cắt khoảng trắng`. Echo khác nội dung không mở khoá. Một echo không hoàn tất hai lượt cùng nội dung.
Khi một lượt hoàn tất nhờ echo, đối chiếu hay phục hồi, hội thoại được cập nhật bằng cùng một hàm với nhánh gửi thành công (Replied, đã đọc, không kéo lùi nếu khách nhắn mới hơn).
Phản hồi đến sau echo: `ReconcileAsync` tìm echo đã lưu khớp lượt Uncertain nên API trả thành công.
Worker phục hồi (mỗi 30 giây) ghi PageMessage và action log còn thiếu cho lượt Sent, quét theo trang và thứ tự ổn định.

## 4. Trạng thái trả lời cho giao diện

Trường thêm (chỉ Zalo, kênh khác null): `replyPolicy { state, reasonCode, directFeeWarning, deliveryState, uncertainAttemptId }` trên hội thoại PageMessage, dòng danh sách CRM Inbox và khung khách hàng.
state: Allowed, Blocked, CheckOnSend (nhóm), DeliveryUncertain. Tính bằng một dịch vụ đọc theo lô (4 câu SQL cố định cho mọi số hội thoại), dùng `IPageMessageReplyPolicy` như đường gửi, không gọi mạng và không ghi DB.
Direct: `replyWindowClosesAt` = bằng chứng mới nhất + 7 ngày. Nhóm: luôn cho phép, kiểm tra quyền khi gửi.

## Trả lời một tin cụ thể

CRM gửi `replyToMessageId` là ID nội bộ của tin gốc. Tin gốc phải thuộc hội thoại, chưa xoá, là tin khách và có mã tin Zalo. Direct gửi `message.quote_message_id` với mã tin gốc. Nhóm gửi tiền tố `[@user_id] ` trong nội dung và không gửi quote; mã người gửi phải chỉ gồm chữ số. Giới hạn 2.000 ký tự, hash, nội dung mã hoá và tin được ghi đều tính trên nội dung cuối cùng. Lượt Direct lưu mã tin gốc ngay khi claim; phát lại cùng clientRequestId chỉ hợp lệ khi nội dung và tin gốc khớp. Echo và phục hồi điền quote còn thiếu mà không ghi đè quote đã có.

## 5. Nguồn tài liệu Zalo

- Gửi tin tư vấn dạng văn bản (tài liệu "Gửi tin tư vấn dạng văn bản" trên https://developers.zalo.me/, bản lưu t4/docs), endpoint https://openapi.zalo.me/v3.0/oa/message/cs
- Tin nhắn nhóm GMF: https://openapi.zalo.me/v3.0/oa/group/message, getgroup: https://openapi.zalo.me/v3.0/oa/group/getgroup
- Mã lỗi, các tương tác của người dùng với OA, sự kiện OA gửi tin cho người dùng (`oa_send_text`, `oa_send_group_text`): trang tài liệu Zalo OA tương ứng tại https://developers.zalo.me/ (bản lưu trong thư mục docs của runner t4, t5).

## 6. Chưa xác nhận với Zalo thật

- Mẫu payload echo của tin gửi qua API (có đủ `msg_id` và `text` giống tin đã gửi hay không). Đối chiếu hiện dựa vào cả hai.
- Giới hạn độ dài tin nhóm GMF. Hệ thống đang dùng chung giới hạn 2.000 ký tự.
- Mốc 48 giờ miễn phí tính theo loại tương tác nào. Hiện chỉ tin nhắn trực tiếp của khách (DirectMessage) tính vào mốc miễn phí; các tương tác khác (follow, click) chỉ mở cửa sổ 7 ngày và có cảnh báo phí.
- Thứ tự giữa echo và response HTTP, và thời gian chênh tối đa giữa hai sự kiện (đang cho phép lệch 5 giây khi so mốc bắt đầu).
- Hành vi khi trích dẫn tin gốc quá cũ và dạng text trong echo nhóm có nhắc tên chưa được kiểm chứng với Zalo thật.
