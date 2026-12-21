# Thiết kế: bảng bên cạnh Zalo Web và các chức năng CRM đi kèm

Ngày: 2026-12-19. Trạng thái: bản nháp chờ chủ dự án duyệt.

## 1. Mục đích

Nhân viên tư vấn chat với khách ngay trên Zalo Web (chat.zalo.me), vì CRM chỉ hiện tin Zalo cá nhân mà không gửi tin (`zaloReply.js`: "CRM chỉ hiện tin, nhân viên trả lời ngay trong Zalo"). Khi đang chat, nhân viên phải chuyển sang tab CRM để biết người này là ai, ghi chú gì, gắn thẻ gì, hoặc lấy tin mẫu.

Chủ dự án xem các tiện ích Zalo trên thị trường và chọn 6 chức năng, lấy theo bảng so sánh ngày 2026-12-18:

| Số | Chức năng |
|---|---|
| (3) | Thông tin khách trong CRM hiện cạnh khung chat |
| (4) | Ghi chú nhanh và lịch sử hoạt động theo từng chat |
| (5) | Gắn thẻ khách; đưa nhãn Zalo sang thẻ CRM |
| (6) | Xuất và sao lưu một hội thoại |
| (7) | Nhập/xuất danh sách khách cho Excel |
| (8) | Tin mẫu có biến, dùng nhanh khi chat |

(16) lấy thành viên nhóm và (17) kiểm tra số điện thoại có Zalo đã bị chủ dự án bỏ.

Chủ dự án chọn **cách A: bảng bên của Chrome (Side Panel) do tiện ích Zalo mở, cạnh tab Zalo Web.**

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Khi nhân viên mở một chat cá nhân trên Zalo Web, bảng bên tự hiện khách CRM tương ứng, trong vòng vài giây và không cần bấm gì. Bảng gồm tên, SĐT, thẻ, ghi chú, dòng thời gian và nhắc việc.
- Trên bảng bên, nhân viên thêm được ghi chú và gắn hoặc gỡ thẻ.
- Tin mẫu của CRM được thay biến rồi chép vào bộ nhớ tạm bằng một cú bấm. Nhân viên tự dán và tự bấm gửi trong Zalo.
- CRM xuất được một hội thoại ra HTML, TXT hoặc JSON.
- File khách xuất từ CRM mở đúng trong Excel và có thêm cột thẻ và nguồn Zalo.
- Nhãn Zalo được đọc và đưa sang thẻ CRM theo một chiều, nếu phép đo cho thấy đọc được.

**Không làm**
- Không gửi tin, không chèn chữ vào ô soạn tin của Zalo, không bấm hộ.
- Không ghi nhãn ngược vào Zalo.
- Không tạo khách mới từ bảng bên. Bảng chỉ hiện "Chưa có trong CRM" và nút mở CRM.
- Không làm bảng cho nhóm Zalo ở bản đầu. Mở nhóm thì bảng chỉ hiện tin mẫu.
- Không làm file .xlsx thật ở bản đầu.

**Phản mục tiêu.** Có bất kỳ điều nào sau đây thì coi là hỏng, dù các chức năng vẫn chạy:
- Mã, tên hay nội dung của chat ẩn rời trình duyệt, hoặc bảng hiện thông tin cho chat ẩn.
- Có thêm bất kỳ lời gọi Zalo nào, hoặc tiện ích thao tác trên trang Zalo (bấm, gõ, chèn DOM).
- Người không có quyền xem khách trong CRM lại xem được qua bảng bên, hoặc bảng vẫn chạy sau khi người đó đăng xuất hay bị khoá tài khoản CRM.
- Khoá phiên Zalo, cookie hay token CRM bị ghi vào log, báo cáo hoặc bộ nhớ đồng bộ của Chrome.

## 3. Ràng buộc có sẵn

Các ràng buộc này lấy từ chủ dự án và từ code hiện tại:
- **Chat ẩn, mã PIN, `zpw_enk` và cookie Zalo không bao giờ rời trình duyệt.** Mọi đường mới phải lọc bằng `core.isHiddenChat`, kể cả hai dạng mã nhóm `123` và `g123`.
- **Không giả lập thao tác, không gọi API Zalo ngoài các lời gọi CRM đã cấp phép.** Danh sách nhóm ẩn có thể đến chậm hoặc rỗng (xem mục 8). Khi chưa biết danh sách ẩn của tab, bảng không gửi gì lên CRM.
- **Quyền CRM hiện tại theo vai trò, không theo từng khách:**
  - đọc khách: `Admin, ContentManager, Reviewer, Viewer`;
  - ghi ghi chú và thẻ: `Admin, ContentManager, Reviewer`;
  - đọc tin mẫu: vai trò `Readers` trong `CrmQuickReplyController`.
  Bảng bên phải giữ đúng các quyền này.
- **Khách gắn với Zalo qua `CrmCustomerIdentities`** theo bộ (`SocialChannelId`, `Platform`, `ExternalId`). `ExternalId` là UID Zalo của người chat.
- **Thiết bị tiện ích** (`ZaloPersonalDevices`) xác thực bằng token thiết bị, scheme `DeviceScheme`. Token này gắn với kênh Zalo và với người ghép (`CreatedByUserId`), không gắn với người đang ngồi trước máy.
- **CRM nối với tiện ích qua `externally_connectable`**, chỉ với các nguồn trong `crm-origins.json`. CRM bật cầu nối sau khi `zaloPersonalApi.permissions()` thành công.
- **File xuất khách hiện là CSV** gồm id, tên, SĐT, ngày tạo (`EfCrmCustomerCsvQueries`). Nhập khách cũng dùng CSV.

## 4. Các cách đã cân nhắc

| Cách | Mô tả | Được | Mất | Kết quả |
|---|---|---|---|---|
| A | Side Panel của Chrome, trang thuộc tiện ích | Không phải đổi cửa sổ; không sửa trang Zalo | Cần API và cách xác thực mới; dữ liệu khách đi vào tiện ích | **Chủ dự án chọn** |
| B | Chèn khung vào trang Zalo Web | Gắn liền khung chat | Zalo đổi giao diện là hỏng; sửa DOM Zalo dễ bị phát hiện | Loại |
| C | Tab Inbox của CRM tự chuyển theo chat đang mở | Ít việc nhất, dùng lại quyền CRM | Phải chia màn hình | Để dành nếu A không đạt |

## 5. Thiết kế

### 5.1 Nhận ra chat đang mở (đo trước, không đoán)

Hiện chưa biết Zalo Web lộ "chat đang mở" qua đâu. Có thể là URL, trạng thái trong gói JSON, sự kiện đọc tin, hoặc DOM. Làm theo các bước:

1. **Bản đo.** Hook ghi lại những tín hiệu thụ động có thể cho biết chat đang mở, khi nhân viên tự bấm sang chat khác. Báo cáo kỹ thuật chỉ ghi tên tín hiệu, dạng dữ liệu, số lần và độ trễ, không ghi mã chat. Cách này giống hệt cách đã làm với `dongBo` ở bản 1.5.x.
2. **Chủ dự án thử trên Zalo thật** và gửi báo cáo.
3. **Chọn tín hiệu.** Chọn tín hiệu đổi đúng lúc nhân viên mở chat, có mã chat, và không cần thao tác gì thêm. Nếu không có tín hiệu nào đạt thì dừng cách A và quay lại hỏi chủ dự án.

Mã chat đang mở chỉ đi từ hook sang phần nền của tiện ích, rồi lọc qua `isHiddenChat`.

Bảng hiện "Không hiện cho chat này" và không gọi CRM trong các trường hợp sau:
- chat là chat ẩn;
- tab chưa biết danh sách ẩn;
- UID của tab Zalo đang mở khác `pairedUid` (*quyết định của mình*: tránh lộ dữ liệu sang kênh khác khi một trình duyệt mở nhiều tài khoản Zalo);
- chat chưa có trong danh sách chat đã đồng bộ với CRM.

Điều kiện cuối có nghĩa là bảng không làm lộ thêm mã chat nào ngoài những gì đồng bộ đã gửi.

### 5.2 Xác thực bảng bên: thẻ bảng gắn với người đăng nhập CRM

**Đề xuất của mình (chủ dự án sửa được):** bảng bên không dùng token thiết bị để đọc dữ liệu khách.

**Cấp thẻ**
- Tiện ích gửi cho tab CRM **mã thiết bị**, tức Id công khai chứ không phải token, qua cổng `externally_connectable` sẵn có.
- Tab CRM đang đăng nhập gọi API mới `POST /api/zalo-personal/panel-tokens` với mã thiết bị đó, xác thực bằng phiên CRM của người dùng.
- CRM cấp một **thẻ bảng** có các ràng buộc:
  - gắn với người dùng CRM, thiết bị tiện ích và kênh Zalo của thiết bị đó;
  - hết hạn sau 8 giờ;
  - lưu dạng băm trên server.
- Tab CRM chuyển thẻ cho tiện ích qua cổng `externally_connectable` sẵn có.
- Tiện ích giữ thẻ trong `chrome.storage.session`. Bộ nhớ này mất khi đóng trình duyệt, và không dùng `storage.sync`.
- Mỗi cặp (người dùng, thiết bị) chỉ có một thẻ còn hiệu lực. Cấp thẻ mới thì thẻ cũ bị huỷ. Một người dùng có thể giữ thẻ trên nhiều thiết bị (*quyết định của mình*).
- **Gia hạn:** mỗi lần tab CRM kết nối hoặc kết nối lại với tiện ích, và cứ mỗi giờ khi tab CRM còn mở, CRM cấp thẻ mới. Không có tab CRM nào mở thì thẻ hết hạn sau 8 giờ, và bảng báo cần mở CRM (*quyết định của mình*).

**Mỗi lời gọi API bảng bên** gửi cả thẻ bảng lẫn token thiết bị. Server kiểm tra:
- thẻ còn hạn;
- thiết bị chưa bị thu hồi;
- kênh Zalo của thiết bị và của thẻ khớp nhau;
- người dùng còn hoạt động và còn vai trò đủ quyền, đọc lại mỗi lần gọi chứ không lấy từ lúc cấp thẻ.

**Khi thẻ mất hiệu lực**
- JWT của CRM không bị thu hồi khi đăng xuất (`AuthController.Logout` không thu hồi gì). Vì vậy, khi đăng xuất, phía CRM phải gọi thêm API huỷ mọi thẻ bảng của người dùng trên server, rồi báo tiện ích xoá thẻ qua cổng.
- Không có thẻ hợp lệ thì bảng hiện "Mở CRM và đăng nhập để xem thông tin khách".

Lý do chọn cách này:
- Người ngồi trước máy thường không phải người đã ghép thiết bị.
- Ghi chú phải mang tên đúng người viết.
- Quyền phải tắt ngay khi tài khoản CRM bị khoá.

Hai cách đã loại:
- **Dùng token thiết bị kèm quyền của người ghép:** đơn giản hơn, nhưng sai người.
- **Đưa thẳng JWT CRM vào tiện ích:** lộ token có toàn quyền.

### 5.3 API mới cho bảng bên

Các API mới đặt dưới `api/zalo-personal/panel/…` và dùng chung cách xác thực ở mục 5.2. Server luôn suy ra kênh Zalo từ thiết bị, không nhận kênh từ client.

| API | Việc | Quyền |
|---|---|---|
| `GET panel/chat?threadId=&isGroup=` | Trả khách gắn với UID trên kênh này: tên, SĐT, thẻ, 5 ghi chú mới nhất, 10 mục dòng thời gian gần nhất, nhắc việc đang mở. Không có thì trả `notFound`. Nhóm thì trả `group` và không có dữ liệu khách. | đọc khách |
| `POST panel/customers/{id}/notes` | Thêm ghi chú với tác giả là người giữ thẻ | ghi |
| `POST panel/customers/{id}/tags/{tagId}` và `DELETE` | Gắn hoặc gỡ thẻ, dùng lại dịch vụ thẻ hiện có | ghi |
| `GET panel/tags`, `GET panel/quick-replies` | Danh sách thẻ và tin mẫu | đọc |

Ràng buộc cho các API này:
- Mọi `{id}` của khách phải thuộc một identity trên đúng kênh của thiết bị. Không được dùng bảng để sửa khách của kênh khác.
- Các API phải gọi lại dịch vụ CRM hiện có (ghi chú, thẻ, dòng thời gian, tin mẫu), không viết lại logic.
- Mỗi lần ghi phải đi qua audit như ghi từ CRM.

### 5.4 Giao diện bảng bên (tiện ích)

`side_panel.default_path` trỏ tới trang của tiện ích, và chỉ bật khi tab đang ở `chat.zalo.me`.

```
┌ Khách CRM ─────────────── ↗ Mở trong CRM ┐
│ Nguyễn Văn A · 09xx xxx 123               │
│ Thẻ: [IELTS 6.5] [Đã tư vấn] [+]          │
├ Ghi chú ──────────────────────────────────┤
│ [ô nhập ghi chú…]              [Lưu]      │
│ 18/12 Lan: hẹn gọi lại thứ 2              │
├ Lịch sử ──────────────────────────────────┤
│ 17/12 Tin nhắn Zalo · 15/12 Tạo cơ hội    │
├ Tin mẫu ──────────────────────────────────┤
│ 🔍 [tìm…]                                 │
│ Chào {ten_khach}… [Chép]                  │
└───────────────────────────────────────────┘
```

- **Thay biến trong tin mẫu:** dùng chung quy tắc của `expandQuickReply` (`{ten_khach}`, `{ten_nhan_vien}`, `{ten_trang}`). Cần chép hàm này sang tiện ích, hoặc tách ra thành một mô-đun dùng chung, và có test để hai bản cho cùng kết quả.
- **"Chép"** ghi vào bộ nhớ tạm. Bảng báo "Đã chép, dán vào Zalo để gửi".
- **"Mở trong CRM"** mở trang khách trên nguồn CRM đã ghép.

### 5.5 (5) Nhãn Zalo sang thẻ CRM (một chiều, sau khi đo)

Bản ghi hội thoại trong `zdb_<uid>`/`conversation` có trường `label`. Định nghĩa nhãn (tên, màu) chưa rõ nằm ở đâu và có bị mã hoá không.

Cách làm:
1. **Đo trước,** giống mục 5.1, chỉ ghi dạng dữ liệu.
2. **Nếu đọc được tên nhãn,** tiện ích gửi kèm danh sách chat theo dạng (threadId, tên nhãn). Server tạo hoặc gắn thẻ CRM có tiền tố `Zalo: `.
   - Chỉ thêm thẻ, không tự gỡ thẻ do người gắn tay.
   - Gỡ nhãn trên Zalo thì chỉ gỡ thẻ `Zalo: …` do đồng bộ tạo ra.
3. **Nếu không đọc được** (tên bị mã hoá) thì bỏ phần này và báo chủ dự án.

Chat ẩn bị lọc như danh sách chat.

**Đổi API hoặc contract `PUT chats` cần chủ dự án duyệt riêng.** Khi tới bước này sẽ hỏi.

Bản đo ở bước 2 chỉ ghi dạng và tên trường của nhãn, không ghi giá trị, như các lần đo trước. Vì vậy bản đo không cần duyệt riêng. Bước 5 không chặn việc phát hành 1.7.0 (*quyết định của mình*).

### 5.6 (6) Xuất một hội thoại (CRM)

- Trong Inbox CRM, nút "Xuất" trên một hội thoại cho tải HTML, TXT hoặc JSON. Nội dung gồm tin, người gửi, giờ (theo giờ Việt Nam), và tệp đính kèm dưới dạng đường dẫn hoặc tên tệp như đang lưu trong `AttachmentsJson`.
- Không tải ảnh về để nhúng.
- Quyền là đọc khách.
- Chat ẩn không có trong CRM nên tự nhiên không xuất được.
- Mỗi lần xuất được ghi vào audit.

### 5.7 (7) File khách cho Excel (CRM)

- Giữ CSV, thêm BOM UTF-8 để Excel đọc đúng tiếng Việt, và thêm các cột: thẻ (nối bằng `; `), kênh Zalo, tên hiển thị Zalo, lần nhắn cuối.
- File mẫu để nhập khách giữ cột cũ. Bản nhập **bỏ qua** các cột chỉ có trong file xuất, để nhân viên xuất ra, sửa rồi nhập lại vẫn được (*quyết định của mình*).
- Làm .xlsx thật là việc sau, nếu chủ dự án cần.

## 6. Thứ tự giao hàng

Mỗi bước có test và review độc lập riêng:

1. **(7) và (6)**, chỉ trong CRM, ít rủi ro, làm song song được.
2. **Bản đo tiện ích:** chat đang mở và nhãn Zalo. Chủ dự án thử trên Zalo thật.
3. **Thẻ bảng và API bảng bên**, gồm server và cấp thẻ ở phía CRM.
4. **Bảng bên trong tiện ích**, phiên bản 1.7.0.
5. **(5) nhãn Zalo sang thẻ**, nếu phép đo ở bước 2 cho thấy đọc được.

## 7. Để người làm tự quyết

- Tên lớp, tên tệp, cách tách mô-đun dùng chung cho `expandQuickReply`.
- Bố cục chi tiết và CSS của bảng bên, miễn giữ các khối ở mục 5.4.
- Cách lưu thẻ bảng (bảng mới hay cột mới), miễn lưu dạng băm và có hạn.
- Số lượng ghi chú và mục lịch sử trả về, quanh các con số ở mục 5.3.

## 8. Rủi ro đã biết

- **Chưa thử trên Zalo thật với tài khoản có chat ẩn bằng PIN.** Lần thử 1.6.0 ngày 2026-12-18 có danh sách ẩn rỗng. Chủ dự án xác nhận ngày 2026-12-19 rằng tài khoản đó không có chat ẩn, nên kết quả rỗng là đúng. Trước khi phát hành bảng bên, nên thử với một chat được ẩn bằng PIN và kiểm tra chat đó không lên CRM, không hiện trên bảng.
- **Có thể không tìm được tín hiệu "chat đang mở" thụ động** (mục 5.1).
- **Tiện ích chỉ chạy trên Chrome, Edge và Brave.**
