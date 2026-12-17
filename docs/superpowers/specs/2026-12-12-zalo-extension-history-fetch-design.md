# Tiện ích Zalo: lấy tin cũ có giới hạn tốc độ

Ngày: 2026-12-12; hướng hiện hành được duyệt ngày 2026-12-14, triển khai ở bản 1.4.0.

## Hướng hiện hành (thay thế thiết kế cũ bên dưới)

- Lịch sử chỉ lấy theo từng nhóm qua HTTP `getrecentv2`/`getoldv2` của `group_cloud_message`, mỗi trang tối đa 50 tin và tối đa 100 tin cho mỗi nhóm trong một lần cài tiện ích. Cursor `lastMsgId` và `hasMore` gắn với đúng phản hồi của đúng nhóm.
- Không chủ động gửi lệnh WebSocket 510/511. Chúng chỉ còn được giải mã nếu Zalo Web tự nhận chúng như đường thụ động hiện có. Chat cá nhân không lấy thêm lịch sử; nút và lệnh "Thử lấy tin cũ" đã bị bỏ.
- Mọi lời gọi chủ động (lịch sử nhóm và lấy tên nhóm) cần giấy phép một lần từ CRM trước khi phát. Khoảng cách tối thiểu 30 giây, trần 60 mỗi giờ và 200 mỗi ngày theo giờ Việt Nam; chỉ một lượt hoạt động trên kênh.
- CRM giữ sổ lượt, handoff khi nâng cấp và trạng thái dừng an toàn theo kênh. Lỗi Zalo hoặc kết quả không rõ chặn lượt mới cho tới khi người dùng gỡ đúng `haltSeq` đang thấy. Giấy phép đã cấp vẫn có hiệu lực tới `NotAfter + 5 giây`; sau đó không còn request nào có thể phát.
- Chat ẩn, UID, một tab Zalo, hạn phát kép (đồng hồ đơn điệu và tường), riêng tư của khoá phiên/IMEI, hàng đợi và đường ghi tin tuân theo invariant cùng các AC trong [kế hoạch history phase 2](../plans/2026-12-14-zalo-extension-history-phase2.md). Bảng "Đối chiếu finding" ở kế hoạch là một phần của quyết định thiết kế.
- `extensions/zalo/manifest.json` phải giữ version `1.4.0` cho hướng này.

Phần dưới đây được giữ làm lịch sử của đề xuất 2026-12-12; các nội dung về việc chủ động phát 510/511, phân trang theo loại chat, trần 20 tin và điều khiển CRM cũ đã bị thay thế, không phải hành vi cần triển khai.

## Bối cảnh

Tiện ích Zalo cá nhân (v1.1.9) hiện chỉ nghe thụ động: nó đọc gói tin mà trang Zalo Web tự nhận. Khi gắn vào một tài khoản, CRM gần như trống vì trang chỉ tải ít tin cũ. Chủ dự án muốn tiện ích tận dụng cách zca-js gọi Zalo, nhưng dùng chính phiên Zalo Web đang đăng nhập (không đăng nhập giả, không chạy zca-js trên máy chủ). Ưu tiên số một: **không để tài khoản bị Zalo khoá vì gọi nhiều**. Mục tiêu là lấy vài tin cuối của mỗi chat, không cần toàn bộ lịch sử.

Đã đối chiếu mã zca-js (`src/apis/listen.ts`, `src/apis/getCloudMessage.ts`, `src/utils.ts`):

- `requestOldMessages`: gửi qua websocket của Zalo gói `cmd 510` (chat cá nhân) hoặc `511` (nhóm), `subCmd 1`, dữ liệu `{ first: true, lastId, preIds: [] }`. Gói gửi đi là JSON thường, có header 4 byte (version, cmd, subCmd), **không cần khoá phiên**. Zalo trả về tin cũ của nhiều chat trong một gói. Tiện ích đã giải mã được gói trả về này (`core.SOCKET_COMMANDS`).
- `getCloudMessage` (chỉ cho nhóm): gọi `GET {group_cloud_message}/api/cm/getrecentv2`, tham số mã hoá AES bằng khoá phiên (`secretKey`/`zpw_enk`), `count` tối đa 50. Hàm cũ `getGroupChatHistory` đã bị Zalo bỏ.
- README của zca-js cảnh báo rằng dùng API này có thể làm tài khoản bị khoá.

## Đã chọn

Gọi Zalo ngay trong trang Zalo Web (cách A). Đã loại hai cách khác:

- Tự bấm mở từng chat (cách B): màn hình nhân viên bị nhảy chat, và khách sẽ thấy "đã xem".
- Chạy zca-js trên máy chủ bằng cookie (cách C): chủ dự án không muốn đăng nhập giả, và thông tin đăng nhập không được rời trình duyệt.

## Thiết kế

### 1. Lấy lịch sử theo hai bước

**Bước 1: xin tin cũ qua websocket (không cần khoá).**

- `hook.js` giữ tham chiếu tới websocket chính của trang (đã có sẵn chỗ bọc `WebSocket`). Khi background yêu cầu, hook gửi đúng một gói 510 hoặc 511 qua socket đó.
- Mỗi lần gửi là một trang tin. Trang đầu dùng `lastId: null`. Các trang sau dùng mã tin cũ nhất của trang trước, đi dần từ mới đến cũ.
- Gói trả về đi theo đường nghe thụ động hiện có: giải mã, chuyển cho background, gửi lên CRM. Không có đường ghi dữ liệu thứ hai.
- 510 và 511 có hai con trỏ riêng. Mỗi loại dừng khi xảy ra một trong các điều sau:
  - trang trả về rỗng, hoặc không có tin nào cũ hơn trang trước;
  - mọi chat thuộc loại đó trong danh sách đều đã có ít nhất `TARGET_PER_CHAT = 20` tin trong CRM;
  - đã gửi `MAX_PAGES_PER_KIND = 30` trang.

**Bước 2: tin nhóm qua API đám mây (chỉ làm nếu thử thấy được).**

- Chỉ áp dụng cho nhóm còn dưới 20 tin sau bước 1. Mỗi nhóm gọi `getrecentv2` một lần với `count: 20`.
- Điều kiện: lấy được khoá phiên từ trang một cách ổn định, không phải sửa hay vá mã của Zalo. Không lấy được thì bỏ bước 2. Chat đó sẽ có tin khi có tin mới.
- Khoá chỉ nằm trong bộ nhớ của trang, không bao giờ được gửi tới background, CRM hay ghi log.

Chat cá nhân vẫn chưa có tin sau bước 1 thì để nguyên. Tiện ích không gọi riêng từng chat cá nhân.

### 2. Giới hạn tốc độ (phần chính)

Mọi lời gọi tới Zalo, của cả hai bước, đi qua **một hàng chờ duy nhất trong background**. Hook không tự gửi khi chưa có lệnh. Mỗi lệnh chỉ cho phép đúng một lần gửi.

| Quy tắc | Giá trị |
|---|---|
| Số lời gọi chạy cùng lúc | 1, không bao giờ song song |
| Khoảng cách giữa hai lời gọi | 30 giây + ngẫu nhiên 0–30 giây |
| Trần mỗi giờ | 60 lời gọi |
| Trần mỗi ngày (theo giờ Việt Nam) | 200 lời gọi; hết thì chờ sang ngày sau |
| Mỗi chat ở bước 2 | Tối đa 1 lần, cả khi cài lại tiện ích |
| Thứ tự ở bước 2 | Chat có tin gần nhất được lấy trước |

Bộ đếm giờ và ngày được lưu ở `chrome.storage.local`, nên khởi động lại service worker không đặt lại bộ đếm. CRM cũng giữ một bản tiến độ (mục 3), nên cài lại tiện ích không làm lại từ đầu.

**Dừng hẳn** (chuyển sang trạng thái `paused`, ghi lý do) khi gặp một trong các trường hợp:

- Zalo trả lỗi khác 0, HTTP khác 200, hoặc mã lỗi giới hạn (ví dụ `-69`);
- websocket đóng, hoặc Zalo báo phiên bị đăng nhập ở nơi khác;
- tài khoản trong trang khác tài khoản đã ghép;
- 3 lần liên tiếp không nhận được trả lời trong 60 giây;
- trang Zalo bị đóng hoặc tải lại khi đang chờ trả lời.

Sau khi dừng hẳn, tiện ích chỉ chạy tiếp khi admin bấm "Tiếp tục". Không tự thử lại.

Tiện ích không làm gì để giả dạng hay che lời gọi. Khoảng cách ngẫu nhiên chỉ để rải tải đều, không nhằm qua mặt Zalo.

### 3. Tiến độ và điều khiển

- **CRM** lưu trạng thái lấy lịch sử của từng tài khoản Zalo đã ghép, gồm:
  - trạng thái: `running`, `paused` hoặc `done`;
  - lý do dừng;
  - con trỏ và số trang của 510 và 511;
  - danh sách nhóm đã xong bước 2;
  - số lời gọi trong ngày và ngày tính.
- **Heartbeat** của tiện ích gửi lên tiến độ. Câu trả lời của heartbeat mang theo lệnh tạm dừng hoặc tiếp tục của admin.
- **GET `/chats`** trả thêm số tin CRM đang có cho mỗi chat (tối đa 20), để tiện ích biết chat nào đã đủ.
- **Popup** của tiện ích hiện tiến độ (ví dụ "Đã đủ tin: 120/400 chat") cùng nút Tạm dừng / Tiếp tục.
- **Trang cài đặt Zalo của CRM** hiện cùng dòng tiến độ, lý do dừng nếu có, và nút Tạm dừng / Tiếp tục.
- **Mặc định**: tài khoản mới ghép sẽ bắt đầu lấy lịch sử sau 2 phút. Admin có thể tạm dừng bất cứ lúc nào.

### 4. Giữ nguyên

- Tin mới vẫn được nghe thụ động như v1.1.9. Hàng chờ lấy lịch sử không chặn tin mới.
- Tin lịch sử được đánh dấu đã đọc theo quy tắc hiện có (`PersonalNewMessageGrace`). Không tạo chưa đọc giả.
- CRM không xoá tin đã nhận. Tin bị thu hồi vẫn bị thay nội dung bằng "Tin nhắn đã được thu hồi" như hiện nay. Chủ dự án đã xác nhận.
- Chat ẩn không bao giờ được lấy lịch sử. Mọi quy tắc lọc chat ẩn hiện có vẫn áp dụng.
- Không gửi tin cho khách, không gửi hàng loạt.

## Invariant

1. Mỗi lời gọi tới Zalo phải đi qua hàng chờ. Không bao giờ có hai lời gọi chạy cùng lúc, và không vượt trần phút, giờ, ngày.
2. Gặp lỗi hoặc dấu hiệu bất thường thì dừng hẳn, không tự thử lại.
3. Khoá phiên và cookie không rời trang Zalo.
4. Tin lịch sử không tạo chưa đọc, và không làm mất hay ghi đè tin đã có (trừ việc thu hồi như hiện nay).
5. Chat ẩn không được lấy lịch sử, và tin của chat ẩn không được gửi lên CRM.

## Acceptance criteria

- **AC1.** Giả lập 100 lần cần gọi. Khoảng cách giữa hai lần gọi liền nhau luôn ≥ 30 giây. Trong một giờ không quá 60 lần, trong một ngày không quá 200 lần. Lần gọi thứ 201 trong ngày chỉ chạy sau 0:00 giờ Việt Nam.
- **AC2.** Khi Zalo trả về `error_code != 0` (hoặc websocket đóng), trạng thái thành `paused` kèm lý do, và trong 10 phút sau không có lời gọi nào. Bấm "Tiếp tục" thì gọi lại.
- **AC3.** Trong thử nghiệm Chromium với Zalo giả, gói 510 được gửi qua đúng socket của trang, đúng định dạng của zca-js. Tin trong gói trả về được lưu vào CRM với trạng thái đã đọc.
- **AC4.** Chat đã có ≥ 20 tin trong CRM thì không bị gọi ở bước 2. Nhóm đã xong bước 2 thì không bị gọi lại sau khi cài lại tiện ích.
- **AC5.** Chat ẩn không xuất hiện trong lời gọi nào, và tin của nó không được gửi lên CRM.
- **AC6.** Không có lời gọi, log hay thông điệp nào mang khoá phiên ra ngoài trang.
- **AC7.** Admin bấm Tạm dừng trong CRM thì tiện ích ngừng gọi chậm nhất sau một nhịp heartbeat.

## Rủi ro và việc cần làm trước

- **Thử trên Zalo thật (do chủ dự án làm):** tôi làm một bản tiện ích thử chỉ gửi 1 gói 510 và 1 gói 511, rồi báo kết quả lên trang chẩn đoán. Mục đích:
  - xác nhận Zalo Web nhận lệnh và trả tin;
  - xem gói trả về có giống gói 510/511 mà tiện ích đang thấy;
  - kiểm tra có lấy được khoá cho bước 2 hay không.

  Bản thử này cũng đi qua hàng chờ và tuân theo mọi giới hạn ở mục 2.
- **Zalo có thể đổi giao thức:** khi đó tiện ích nhận lỗi và dừng hẳn. CRM không bị ảnh hưởng.
- **Tài khoản vẫn có thể bị khoá dù đã giới hạn:** các mức giới hạn đã chọn thận trọng. Admin có thể hạ trần trong mã nếu muốn chậm hơn nữa.
- `hook.js` hiện ghi "Chỉ nghe: không gửi gói". Thiết kế này đổi điều đó. README và trang hướng dẫn cài đặt phải nói rõ tiện ích sẽ gửi lệnh "xin tin cũ".
