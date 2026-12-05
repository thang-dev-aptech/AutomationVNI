# Zalo demo, bong bóng trang, tin nhắn nhanh — thiết kế

Ngày: 2026-12-05. Trạng thái: chờ chủ dự án duyệt.

## Ý định

Chủ dự án muốn CRM inbox có thêm ba thứ:

1. **Demo tích hợp Zalo** chạy hoàn toàn bằng dữ liệu giả (không gọi Zalo thật, không cần token), có cả hội thoại 1-1 lẫn **nhóm** — điểm khác lớn nhất của Zalo so với Messenger.
2. **Hàng bong bóng trang** ngay dưới bộ lọc nguồn: mỗi trang/kênh một bong bóng kèm số tin mới, trang có tin mới nhất đứng đầu, kéo ngang được.
3. **Thiết lập tin nhắn nhanh** để nhân viên trả lời nhanh bằng mẫu soạn sẵn.

## Mục tiêu

- Demo Zalo dùng được trọn luồng inbox hiện có: danh sách, lọc theo nguồn, đã đọc, tag, gán người phụ trách, trả lời, panel khách.
- Hội thoại nhóm hiển thị đúng người gửi từng tin và danh sách thành viên.
- Bong bóng phản ánh đúng số hội thoại chưa đọc theo từng kênh và thứ tự tin mới nhất; bấm để lọc inbox theo kênh.
- Tin nhắn nhanh dùng chung cho cả đội, chèn được vào ô soạn tin bằng `/`.

## Ngoài phạm vi

- Gọi Zalo OA API thật, OAuth/token Zalo, webhook Zalo thật.
- Tính năng riêng của Zalo ngoài nhắn tin văn bản: sticker, file, cuộc gọi, thả cảm xúc, nhắc tên (@mention).
- Tin nhắn nhanh cá nhân (mỗi người một bộ riêng), mẫu theo kênh.
- Thay đổi hành vi Messenger/Facebook hiện có.

## Không được xảy ra (anti-goals)

- Dữ liệu demo Zalo lẫn vào production hoặc gửi ra ngoài. Demo chỉ bật bằng cờ cấu hình, mặc định tắt, giống `CrmMockMessaging:Enabled`.
- Một hội thoại nhóm bị gộp thành "một khách" trong CRM.
- Thêm Zalo làm hỏng quy tắc cửa sổ 24 giờ của Messenger.

## Ràng buộc

- Làm **sau khi R-055 (ARCH-ONION-03) đóng và vào main**. Zalo cần migration, mà INV-4 của R-055 cấm migration trong pha đó.
- Theo onion của pha 03: logic ở `.Application`, EF ở `.Infrastructure`, façade giữ chữ ký; ratchet cạnh/chu trình không được tăng.
- Frontend CRM là `CrmApp` (React). Test frontend dùng Vitest như các test hiện có.
- PCS là nguồn sự thật: mỗi phần một requirement có invariant/AC, evidence theo SHA thật, close gate.

## Các hướng đã cân nhắc (Zalo)

| Hướng | Mô tả | Đánh đổi |
|---|---|---|
| **A. Mở rộng mô hình hội thoại hiện có** (đã chọn) | Thêm `SocialPlatform.Zalo`, `ConversationType` Direct/Group trên `PageConversation`, bảng thành viên nhóm, người gửi theo tin; gateway giả lập | Inbox, đã đọc, tag, tự chia, bong bóng gần như tự áp dụng. Cần migration và chính sách theo nền tảng |
| B. Module Zalo riêng | Bảng hội thoại/tin riêng, thêm nhánh thứ ba vào inbox | Không đụng Messenger nhưng khối lượng gần gấp đôi (UNION, hydrate, đã đọc, tag, chi tiết) |

Chủ dự án chọn **A** (2026-12-05).

## Thiết kế

### Phần 1 — Zalo demo (hướng A)

**Mô hình dữ liệu** (một migration):
- `SocialPlatform.Zalo = 6` (frontend test đã dùng 6 cho Zalo).
- `PageConversation.ConversationType`: `Direct = 0` (mặc định, mọi dòng cũ) | `Group = 1`; thêm `GroupName`, `GroupAvatarUrl` nullable.
- Bảng `PageConversationMember`: `PageConversationId`, `ExternalId`, `DisplayName`, `AvatarUrl`, `JoinedAt`. Chỉ dùng cho nhóm.
- `PageMessage` đã có `SenderExternalId`; thêm `SenderName` nullable để hiển thị người gửi trong nhóm.

**Chính sách theo nền tảng:**
- Quy tắc cửa sổ 24 giờ chuyển thành chính sách (port trong `PageMessage.Application`) chọn theo platform. Facebook giữ nguyên 24 giờ; Zalo demo không giới hạn. `ReplyWindowClosedException` chỉ ném theo chính sách đó.

**Liên kết khách CRM:**
- Hội thoại 1-1 Zalo: như Messenger (`CrmIdentitySource.Message`, khớp chính xác Platform/Channel/ExternalId).
- Hội thoại nhóm: không liên kết hội thoại với một khách. Mỗi tin mới của thành viên (không phải của OA) liên kết **người gửi** thành khách CRM và gợi ý số điện thoại với `sourceMessageId`, cùng quy tắc isNew/echo như Messenger.
- Panel khách của hội thoại nhóm hiển thị danh sách thành viên; chọn một thành viên để xem hồ sơ khách tương ứng.

**Nguồn dữ liệu giả:**
- Cờ `ZaloDemo:Enabled` (mặc định tắt). Khi bật: một kênh "Zalo OA Demo" (SocialChannel platform Zalo), vài hội thoại 1-1 và 2 nhóm mẫu được seed idempotent.
- `ZaloDemoGateway : IMessagingGateway` (Platform Zalo, Mode Mock): gửi tin chỉ ghi vào DB, không gọi mạng; với nhóm, một thành viên ngẫu nhiên "trả lời" sau vài giây qua worker, tái dùng mẫu của `CrmMockMessagingService`.
- Endpoint demo (chỉ khi bật cờ, Admin): "giả lập tin đến" cho hội thoại 1-1 hoặc nhóm, chọn thành viên gửi.
- Tin giả đi qua cùng đường ingest (`PageMessageIngestor`) để thứ tự lưu → tự chia → liên kết → gợi ý số giống production.

**Inbox:**
- `InboxSourceRegistry` thêm nguồn `zalo` (platform Zalo, IncludesMessages). Logo Zalo ở `platformLogoData.js`.
- Danh sách hiển thị tên nhóm + biểu tượng nhóm + số thành viên cho hội thoại nhóm; tên người gửi trên từng tin trong luồng.
- Tự chia áp dụng như hội thoại mới bình thường (cả nhóm).

### Phần 2 — Bong bóng trang

- Backend: `GET /api/CrmInbox/channel-activity` trả cho mỗi kênh đang hoạt động có hội thoại: `socialChannelId`, `name`, `avatarUrl`, `platform`, `unreadConversations`, `lastMessageAt`; sắp `lastMessageAt` giảm dần. "Chưa đọc" dùng đúng định nghĩa `UnreadOnly` của inbox (không viết định nghĩa thứ hai). Gồm cả tin nhắn và bình luận của kênh; quyền xem như inbox.
- Frontend: component `InboxChannelBubbles` đặt ngay dưới `InboxSourceTabs`. Hàng ngang cuộn được (scroll-snap, có nút trái/phải trên desktop), avatar tròn + logo nền tảng nhỏ + badge số chưa đọc (ẩn khi 0, "99+" khi lớn). Bấm = lọc inbox theo `SocialChannelId` (bộ lọc đã có); bấm lại = bỏ lọc. Khi đang lọc theo nguồn, chỉ hiện kênh thuộc nguồn đó.
- Làm mới: theo cùng nhịp làm mới danh sách inbox hiện có (không thêm polling riêng).

### Phần 3 — Tin nhắn nhanh

- Bảng `CrmQuickReply`: `Title`, `Shortcut` (duy nhất, không phân biệt hoa thường), `Content`, `SortOrder`, soft delete, audit.
- Biến hỗ trợ: `{ten_khach}`, `{ten_nhan_vien}`, `{ten_trang}`; biến không có dữ liệu thay bằng chuỗi rỗng. Thay biến ở frontend khi chèn, nội dung vẫn sửa được trước khi gửi.
- API CRUD `api/CrmQuickReply`: đọc cho mọi vai trò xem inbox, ghi cho Admin và ContentManager (vai trò hiện có của CRM).
- Màn thiết lập trong Cài đặt CRM: danh sách, thêm/sửa/xoá, sắp xếp, xem trước.
- Ô soạn tin (Messenger, bình luận, Zalo): gõ `/` mở danh sách lọc theo shortcut/tiêu đề, Enter để chèn; thêm nút mở danh sách.

## Thứ tự và tách requirement

1. Đóng R-055, đưa vào main.
2. **R-A Bong bóng trang** và **R-B Tin nhắn nhanh**: độc lập, song song được.
3. **R-C Zalo demo**: sau cùng (migration, đổi mô hình).

Mỗi requirement có invariant/AC đo được trên PCS. Triển khai giao Codex trực tiếp; Claude Code review độc lập và ghi review evidence.

## Quyết định do điều phối viên đề xuất (chủ dự án có thể sửa)

- Zalo = 6; demo không giới hạn cửa sổ trả lời.
- Nhóm: liên kết từng người gửi thành khách, không liên kết hội thoại.
- Bong bóng lọc theo kênh, tôn trọng nguồn đang chọn, không polling riêng.
- Tin nhắn nhanh dùng chung toàn đội, Admin/ContentManager sửa, biến thay ở frontend.
- Nhân viên trả lời được vào nhóm Zalo (tin gửi vào cả nhóm), giống trả lời hội thoại 1-1.

## Để lại cho người triển khai

- Tên DTO/route cụ thể, cách seed idempotent, cách sắp xếp kéo-thả trong màn thiết lập, chi tiết CSS của hàng bong bóng theo design system `CrmApp`.
