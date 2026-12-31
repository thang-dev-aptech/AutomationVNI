# Thiết kế: tiện ích Zalo bản độc lập (không cần CRM)

Ngày: 2026-12-31. Trạng thái: chờ duyệt. Nền: tiện ích Zalo → CRM 1.20.0 trên `main` (`71b2d1e1`).

## 1. Vì sao và cho ai

Một người dùng, trên một máy, quản lý tài khoản Zalo cá nhân ngay cạnh Zalo Web mà không cần CRM. Người này đã quen một tiện ích Zalo có thanh ô chức năng cạnh khung chat (ZChat), nên bố cục và cách dùng càng gần càng tốt. Không dùng tên, logo hay code của sản phẩm khác.

**Mục tiêu**

1. Cài vào, mở Zalo Web, bấm **Bắt đầu** là dùng được. Không máy chủ, không tài khoản riêng.
2. Đủ các chức năng của bản CRM mà một người dùng một mình cần (bảng ở mục 4).
3. Thêm ba chức năng: gõ tắt tin mẫu, thả cảm xúc nhanh, chúc sinh nhật.
4. Bản nối CRM chạy y như cũ.

**Không làm đợt này:** AI trả lời, cảnh báo cổ phiếu, làm mờ tin, nền tối và đổi màu, gửi tệp hay bảng lương, vào/rời nhóm hàng loạt, dùng chung nhiều máy, bản điện thoại.

**Phản mục tiêu:** tìm cách né hệ thống phát hiện của Zalo; gửi dữ liệu ra ngoài máy; hai bản code Zalo phải sửa song song.

## 2. Các cách đã cân nhắc

| Cách | Được | Mất | Kết quả |
|---|---|---|---|
| 1. Dùng chung phần Zalo, thay CRM bằng một "CRM nhỏ" chạy trong tiện ích | Zalo đổi thì sửa một chỗ; luật giới hạn và dừng an toàn đã thử được giữ | Phải tách chỗ gọi CRM trong code đang chạy | **Chọn** |
| 2. Chép cả thư mục thành tiện ích mới rồi sửa | Không đụng bản CRM | Mỗi lần Zalo đổi phải sửa hai nơi, dễ lệch | Loại |
| 3. Cài CRM thu nhỏ lên máy người dùng | Dùng lại máy chủ | Không còn gói gọn trong tiện ích | Loại |

Vị trí trên màn hình:

| Chức năng | Vị trí |
|---|---|
| Gõ tắt tin mẫu | Ngay trong ô soạn tin của Zalo Web |
| Cảm xúc nhanh và mọi chức năng khác | Bảng bên của Chrome |
| Bảng dài (khách, chiến dịch, tin mẫu, sinh nhật, sao lưu) | Bảng bên mở một trang rộng của tiện ích trong tab mới |

Gõ tắt là **ngoại lệ duy nhất** của luật "không chèn gì vào trang Zalo". Không chức năng nào khác được dựa vào ngoại lệ này.

## 3. Người dùng thấy gì

```
BẢNG BÊN                                    TRONG Ô CHAT ZALO
┌──────────────────────────────────────┐    ┌───────────────────────────────┐
│ VNI Zalo cá nhân            ● Sẵn sàng│    │ /hp   Học phí khoá tháng 3    │
│ 🔍 Tìm chức năng…                     │    │ /hpo  Học phí online          │
│ Đang chat: Nguyễn Văn A   [thẻ] [thẻ] │    ├───────────────────────────────┤
│ KHÁCH      Thẻ · Ghi chú · Lịch sử    │    │ /hp|                          │
│ NHANH      Cảm xúc · Tin mẫu          │    └───────────────────────────────┘
│ GỬI        Chiến dịch · Sinh nhật (3) │     Enter hoặc Tab: thay bằng nội dung
│ KẾT BẠN    Theo danh sách · Từ nhóm   │     mẫu. Người dùng tự bấm gửi.
│ DỮ LIỆU    Khách · Excel · Sao lưu    │
│ ĐỒNG BỘ    Chat · Tin cũ · Tên nhóm   │
│ Hôm nay: 42/200 tin · 5/30 lời mời    │
└──────────────────────────────────────┘
```

Màn đầu tiên nói rõ: dữ liệu chỉ nằm trên Chrome này, gỡ tiện ích là mất, và gửi hàng loạt có thể khiến Zalo hạn chế hoặc khoá tài khoản.

## 4. Chức năng

| Bản CRM | Bản độc lập |
|---|---|
| Khách đang chat, thẻ, ghi chú, lịch sử | Giữ, lưu trong máy |
| Nhắc việc trên hồ sơ khách | Giữ: thêm, đánh dấu xong, xem việc tới hạn hôm nay trong tiện ích |
| Tin mẫu | Giữ; thêm, sửa, xoá ngay trong tiện ích; thêm mã gõ tắt |
| Kết bạn theo danh sách, thành viên nhóm, kết bạn từ nhóm | Giữ nguyên luật (mục 5) |
| Chiến dịch theo nhóm, theo thẻ, từng người; mẫu có biến; một ảnh | Giữ: xem trước từng người, hẹn giờ, khung giờ, tạm dừng, sửa, huỷ, bỏ qua từng dòng. Lượt "Chưa rõ" xử lý ngay trong chi tiết chiến dịch bằng **Khách đã nhận** hoặc **Gửi lại**. Giữ nút **Gửi lại các tin không gửi được**, chỉ cho mục chắc chắn chưa gửi và **chưa từng** "Chưa rõ". Biến tên người gửi lấy tên hiển thị Zalo, sửa được trong Cài đặt, chốt lúc xem trước |
| Tìm bạn bè Zalo | Tìm để gắn thẻ, ghi chú, sửa ngày sinh. Chiến dịch chỉ chọn được chat đã có, như luật hiện nay |
| Xuất hội thoại (đang mở trang CRM) | Xuất trong máy ra CSV: thời gian, người gửi, chiều tin, loại, nội dung, liên kết. Chọn một chat và khoảng ngày |
| File khách (đang mở trang CRM) | Nhập `.xlsx`/`.csv`; xuất CSV: tên, số, thẻ, ghi chú, ngày sinh, ngày tạo |
| Đồng bộ chat, "Tải thêm chat cũ" (danh sách chat), "Lấy thêm tin cũ" (tin trong chat), tên nhóm, ảnh đại diện, lọc chat ẩn | Giữ cả từng nút riêng |
| Chép báo cáo kỹ thuật, ngắt và xoá dữ liệu | Giữ |
| Trả lời từng người từ hộp thư CRM | **Bỏ**: nhắn thẳng trong Zalo Web |
| Tài khoản nhân viên, phân quyền, nhật ký chung, nhiều máy | **Bỏ**: cần máy chủ |

### 4.1 Gõ tắt tin mẫu

- Mã gồm 1–20 chữ không dấu hoặc số, không trùng nhau.
- Chỉ xét khi ô soạn tin bắt đầu bằng `/`. Danh sách gợi ý lọc theo phần đã gõ, tối đa 8 dòng; Enter hoặc Tab để chọn, Esc để thôi.
- Chọn xong thì thay toàn bộ phần `/mã` bằng nội dung đã điền biến. Không biết tên khách thì dùng chữ thay thế đặt trong mẫu.
- **Không bao giờ tự gửi.** Phím Enter dùng để chọn mẫu không được lọt xuống Zalo.
- Sau khi thay, đọc lại ô. Không đúng nội dung mong đợi thì dừng, chép mẫu vào bộ nhớ tạm và báo "Dán bằng Ctrl+V".
- Bảng bên luôn có nút **Chép** cho từng mẫu. Sau này Zalo đổi giao diện làm mất ô soạn tin thì gõ tắt tự nghỉ và bảng báo dùng nút Chép.
- Chữ đang gõ không được lưu hay đưa vào báo cáo. Có công tắc tắt.

### 4.2 Cảm xúc nhanh

- Bảng hiện 10 tin gần nhất của chat đang mở và tối đa 6 biểu tượng người dùng chọn sẵn. Bấm một biểu tượng là thả vào đúng tin đó.
- Mỗi cú bấm là tối đa một lời gọi. Không thả hàng loạt, không tự thả.
- Cần cả mã tin và mã tin phía máy khách; tin thiếu một trong hai thì nút bị khoá.
- Cú bấm mang theo mã chat và mã tin đang hiện. Đổi chat giữa lúc bảng hiện và lúc bấm thì không gọi Zalo; so theo mã, không so theo tên. Không xác minh được chat nào đang mở lúc bấm (ví dụ vừa mở chat từ thông báo) thì khoá nút và nhắc bấm lại vào chat.
- Giãn cách tối thiểu 3 giây, tối đa 100 lượt mỗi ngày.

### 4.3 Chúc sinh nhật

- Ngày sinh lấy từ danh sách bạn bè Zalo; người dùng sửa hoặc nhập thêm được cho từng khách, và ngày nhập tay được ưu tiên. Không có ngày và tháng thì bỏ qua người đó.
- Mặc định **tắt**. Khi bật: chọn mẫu, giờ bắt đầu (mặc định 08:00), rồi xác nhận **một lần** sau khi xem danh sách hôm nay. Từ hôm sau tự gửi khi Zalo Web đang mở, không cần mở bảng hay duyệt lại. Bảng luôn hiện ai sẽ nhận hôm nay và bỏ được từng người.
- Mỗi người tối đa một lời chúc mỗi năm, kể cả tắt rồi bật lại hay khôi phục từ bản sao lưu.
- Bỏ qua chat ẩn, người có thẻ "Không liên hệ Zalo", người không còn là bạn.
- Chỉ gửi trong ngày sinh, từ giờ đã chọn tới 21:00. Lỡ ngày thì **không gửi bù**, chỉ hiện "Hôm qua chưa chúc" để người dùng tự nhắn.
- Sinh ngày 29/2: năm không nhuận thì chúc ngày 28/2.
- Tối đa 50 lời chúc mỗi ngày. Nhiều hơn thì ưu tiên người có tin nhắn gần đây nhất, rồi theo tên. Bảng hiện đúng những người sẽ nhận, và phần còn lại ở mục "Vượt mức hôm nay"; bỏ một người thì người kế tiếp được đưa lên.
- Mỗi ngày làm mới danh sách bạn bè trước lời chúc đầu tiên và chỉ dùng danh sách lấy trong ngày. Lấy không được thì hoãn, thử lại theo nhịp đọc sẵn có tới 21:00; vẫn không được thì không gửi. Trang báo có người huỷ kết bạn thì bỏ ngay. Người huỷ kết bạn sau lần làm mới mà trang không báo vẫn có thể nhận lời chúc hôm đó; chấp nhận.

### 4.4 Sao lưu và khôi phục

- Một nút tải về một file gồm khách, thẻ, ghi chú, tin mẫu, chiến dịch, tin nhắn đã lưu và sổ đã gửi. Màn hình nhắc file chứa số điện thoại và nội dung chat.
- Quá 7 ngày chưa sao lưu thì bảng nhắc.
- Khôi phục: kiểm file, hiện số lượng, hỏi xác nhận, rồi thay toàn bộ dữ liệu của đúng tài khoản Zalo đó trong một lượt. Hỏng giữa chừng thì dữ liệu cũ còn nguyên.
- Trước khi ghi, bỏ mọi chat đang ẩn khỏi dữ liệu khôi phục. Chưa biết danh sách chat ẩn thì chưa cho khôi phục. Thẻ "Không liên hệ Zalo" được gộp: người đang có thẻ này vẫn giữ, dù file cũ không có.
- Dừng an toàn đang có trên máy được giữ nguyên, kể cả khi file cũ không có. Chỉ nút **Gỡ dừng an toàn** mới gỡ được; khi chưa gỡ thì **Tiếp tục** bị từ chối.
- Sổ đã gửi được **gộp**, không thay: không thể dùng khôi phục để có thêm lượt trong ngày hay gửi lại người đã nhận. Chiến dịch đã huỷ hoặc đã xong trên máy thì giữ nguyên như vậy, dù file cũ ghi đang chạy: huỷ là vĩnh viễn. Dấu huỷ còn lại cả sau khi xoá dữ liệu. Chiến dịch còn chạy được thì khôi phục ở trạng thái tạm dừng; chúc sinh nhật khôi phục ở trạng thái tắt.

## 5. Cách làm bên trong

```
Trang Zalo ── core.js + hook.js + bridge.js ── background.js + send.js     (dùng chung)
                                                     │
                                          cổng CRM (một chỗ gọi duy nhất)
                                     ┌───────────────┴───────────────┐
                                bản CRM: fetch                bản độc lập: CRM nhỏ
                                                              luật + IndexedDB
```

- Hiện các lời gọi CRM nằm ở năm chỗ trong `background.js`: `callCrm`, `callCrmBytes` và ba chỗ `fetch` của bảng bên. Gom vào một **cổng CRM** có ba hợp đồng riêng, giữ đúng dạng mà code hiện nay đang đọc:

  | Hợp đồng | Trả về |
  |---|---|
  | JSON (`callCrm`) | `{ status, data, raw, retryAfter, errorCode }` |
  | Ảnh (`callCrmBytes`) | `Uint8Array` đúng số byte, hoặc `null` |
  | Bảng bên (khách, thẻ, ghi chú, tin mẫu, kết bạn, thành viên) | đối tượng có `status`, `ok` và `json()`; có nhánh lỗi 401, 403, 404, 409 kèm các mã xung đột, và mất kết nối |

- Thay chỗ gọi mạng là chưa đủ, vì code còn chặn trước khi gọi khi thiếu địa chỉ CRM hoặc mã bảng. Cổng vì vậy cũng cấp **phiên**: bản CRM lấy từ ghép nối như cũ; bản độc lập tạo phiên trong máy theo mã tài khoản Zalo khi bấm Bắt đầu, và xoá khi xoá dữ liệu. Việc "mở trang CRM" cũng đi qua cổng: bản độc lập mở trang rộng của tiện ích.
- Phần dùng chung **không** rẽ nhánh theo "đang là bản nào". Khác biệt nằm ở cổng, manifest và các trang.
- File riêng của bản độc lập ở `extensions/zalo-local/`; script đóng gói ghép với file dùng chung ra một gói riêng.
- CRM nhỏ chia theo việc: khách và thẻ; tin mẫu; tin nhắn; sổ lời gọi; hàng gửi và chiến dịch; kết bạn; sinh nhật; sao lưu. Mỗi phần một file.
- Danh sách chat ẩn đổi thì dọn cả các kho mới (tin, hội thoại, người nhận chiến dịch, hàng chờ), không chỉ các kho hiện có.
- Kho là IndexedDB riêng, mọi bản ghi mang mã tài khoản Zalo. Đăng nhập tài khoản khác thì thấy dữ liệu của tài khoản đó, không trộn. Xin thêm quyền `unlimitedStorage` để Chrome không giới hạn 10 MB và không tự dọn.
- Ảnh trong tin nhắn chỉ lưu đường dẫn, có thể hết hạn. Ảnh của chiến dịch lưu trong máy tới khi chiến dịch kết thúc.
- Manifest riêng: tên, mã tiện ích và biểu tượng riêng; chỉ có quyền trên `chat.zalo.me`; không có địa chỉ CRM; `connect-src 'none'` cho trang tiện ích; ảnh chỉ từ chính gói (`'self'`) và `*.zadn.vn`. Script đóng gói hiện sinh quyền từ danh sách CRM, từ chối danh sách rỗng và bỏ `key` ở bản phát hành, nên bản độc lập có đầu ra riêng, luôn mang khoá công khai cố định của nó. Lời gọi tới Zalo vẫn do phần chạy trong trang Zalo thực hiện.
- **Hai bản cùng bật trên một Chrome.** Hai bản hiện sẽ dùng chung một cờ và chung tên sự kiện trên trang, nên bản nạp trước có thể làm bản kia không chạy. Vì vậy:
  - Bản độc lập có cờ, tên sự kiện và tên kênh giữa các tab (`BroadcastChannel`) riêng, sinh lúc đóng gói. Kênh phải tách vì bản CRM dùng nó để đếm số tab Zalo và từ chối gửi khi thấy hai.
  - Mã tài khoản và danh sách chat ẩn chỉ tới một lần, có thể trước khi trang tải xong. Vì vậy bản độc lập nghe từ đầu (`document_start`) nhưng chỉ **giữ trong bộ nhớ của trang**. Kiểm cờ CRM lúc bắt đầu, kiểm lại khi trang tải xong, rồi mới chuyển dữ liệu sang phần nền hay nhận lệnh. Trước mỗi lời gọi Zalo kiểm lại lần nữa.
  - Thấy bản CRM (kể cả 1.20.0, qua cờ hoặc sự kiện của nó) thì bỏ dữ liệu đang giữ, dừng mọi việc và báo "Hãy tắt một trong hai tiện ích". Bản CRM chạy như thường.
  - Bản CRM bật thêm khi tab đang mở chỉ có mặt trên trang sau khi tab tải lại; mốc nhận ra là lần tải lại đó.

### Sổ lời gọi và giới hạn

Sổ được ghi **trước** khi gọi Zalo và nằm trên đĩa. Chrome tắt giữa chừng thì lượt đó là "Chưa rõ": vẫn tính vào hạn mức và không tự gửi lại.

| Việc | Giới hạn mỗi tài khoản (ngày theo giờ Việt Nam) |
|---|---|
| Tin nhắn, tính chung mọi loại | 200 mỗi ngày; 3 giây trong cùng chat; 10 giây khi đổi chat |
| Tin chiến dịch, nằm trong 200 | 150 mỗi ngày; mỗi chat một tin mỗi ngày |
| Lời chúc sinh nhật, nằm trong 200 | 50 mỗi ngày; đi trước chiến dịch |
| Kết bạn | 60 lần tra số và 30 lời mời mỗi ngày; cách nhau ít nhất 5 giây |
| Cảm xúc | 100 mỗi ngày; cách nhau ít nhất 3 giây |
| Đọc tin cũ, tên nhóm, thành viên | Như bản CRM |

Giới hạn là hằng số trong code đợt này, không có ô chỉnh. Tin người dùng tự gõ trong Zalo Web không đi qua tiện ích nên **không** được tính; bảng ghi rõ điều đó.

**Mỗi người tối đa một lời mời.** Có hai dấu, ghi trước khi phát lời mời, còn lại sau khi xoá dữ liệu và được gộp khi khôi phục:

- theo số điện thoại, tính chung mọi tài khoản Zalo trên Chrome này;
- theo cặp (tài khoản đang dùng, mã người nhận). Dấu này bắt được người mời từ nhóm, không có số, rồi được mời lại theo số: sau bước tra số, có mã người nhận thì kiểm trước khi mời.

**Dừng an toàn** tách theo loại, giữ luật hiện nay:

| Loại | Dừng khi |
|---|---|
| Kết bạn | Ngay lần đầu Zalo trả mã lạ hoặc không rõ kết quả |
| Tin nhắn, chiến dịch, sinh nhật | Zalo trả mã lạ, hoặc ba lượt "Chưa rõ" liên tiếp |
| Cảm xúc | Ngay lần đầu Zalo trả mã lạ hoặc không rõ kết quả |

Mã lạ ở bất kỳ loại nào dừng cả ba loại. Người dùng đọc lý do rồi bấm **Gỡ dừng an toàn**. Lượt kết bạn hoặc chiến dịch đang dở vẫn tạm dừng cho tới khi bấm **Tiếp tục** riêng.

Ngay trước mỗi lượt tự gửi, kiểm lại: chat không ẩn, người nhận không có thẻ "Không liên hệ Zalo", đúng tài khoản, còn trong khung giờ, còn hạn mức.

## 6. Điều không được vi phạm

1. Không dữ liệu nào rời máy, trừ lời gọi tới Zalo và file người dùng tự tải về.
2. Chat ẩn không bao giờ được lưu, hiện, xuất, sao lưu hay nhận tin tự động. Chưa biết danh sách chat ẩn thì không làm việc nào liên quan tới chat.
3. Gõ tắt không bao giờ tự gửi tin.
4. Mỗi lượt gửi, lời mời, cảm xúc phát tới người nhận tối đa một lần (tải ảnh lên trước đó không tính); "Chưa rõ" không tự gửi lại.
5. Không vượt giới hạn ở mục 5 vì mở lại Chrome, bấm đúp, khôi phục hay xoá rồi bắt đầu lại. "Xoá dữ liệu" giữ lại sổ lời gọi, chỉ gồm mã, dấu băm của số đã mời và thời điểm. Gỡ hẳn tiện ích thì sổ mất; chấp nhận.
6. Người có thẻ "Không liên hệ Zalo" không nhận chiến dịch, lời chúc hay lời mời.
7. Gói bản CRM không đổi hành vi: cùng manifest, cùng lời gọi, toàn bộ test hiện có vẫn đạt.

## 7. Tiêu chí nghiệm thu

| # | Tình huống | Kết quả phải thấy |
|---|---|---|
| 1 | Chrome mới, chỉ cài bản độc lập, mở Zalo Web, bấm Bắt đầu | Danh sách chat hiện, chưa từng ghép CRM. Phần nền và trang tiện ích không gọi mạng, trừ tải ảnh Zalo; phần chạy trong trang chỉ gọi các địa chỉ trong danh sách cho phép sẵn có ở `core.js`, đếm riêng với lưu lượng của Zalo Web |
| 2 | Gắn thẻ, viết ghi chú, tắt mở lại Chrome | Dữ liệu còn đủ |
| 3 | Gõ `/hp` rồi Enter | Ô chứa đúng nội dung mẫu đã điền tên; không lời gọi gửi tin nào |
| 4 | Gõ `/hp` khi ô soạn tin không nhận chữ thay thế | Báo dán bằng Ctrl+V; bộ nhớ tạm có đúng mẫu |
| 5 | Bấm cảm xúc hai cú liền; bấm sau khi đã đổi sang chat khác trùng tên, cả bằng danh sách chat lẫn bằng thông báo | Một lời gọi, đúng tin đã chọn; hai ca đổi chat: không lời gọi nào |
| 6 | Có 3 người sinh hôm nay: một chat ẩn, một có thẻ "Không liên hệ Zalo" | Chỉ người thứ ba nhận, đúng một lần, kể cả khi tắt mở lại Chrome |
| 7 | Mở Zalo sau ngày sinh một hôm | Không gửi; hiện trong "Hôm qua chưa chúc" |
| 8 | Chiến dịch 3 nhóm; ngắt phần nền sau khi đã phát tin nhóm 2 và trước khi ghi kết quả, rồi mở lại | Zalo không báo lại tin đó: nhóm 2 "Chưa rõ". Zalo báo lại đúng tin: "Đã gửi". Cả hai ca: tổng số lần phát tới nhóm 2 là 1, nhóm 3 vẫn được gửi |
| 9 | Đã 200 tin, rồi khôi phục bản sao lưu lúc 0 tin | Vẫn 200/200, không gửi thêm |
| 10 | Khôi phục file hỏng, hoặc file của tài khoản khác | Bị từ chối, dữ liệu cũ nguyên vẹn |
| 11 | Bật cả hai bản: bản độc lập nạp trước, bản CRM nạp trước, và bật thêm bản thứ hai khi tab đang mở | Cả ba ca: bản độc lập không gọi Zalo từ lúc nhận ra và báo tắt bớt; bản CRM vẫn nhận và gửi tin thành công sau ít nhất hai nhịp 5 giây |
| 12 | Đổi sang tài khoản Zalo khác | Không thấy khách, tin hay hàng chờ của tài khoản trước |
| 13 | Sao lưu → ẩn một chat, gắn thẻ "Không liên hệ Zalo" cho một người → khôi phục → xuất dữ liệu và tiếp tục chiến dịch | Chat ẩn không có trong kho hay file xuất; cả hai đều không nhận tin |
| 14 | Mời một số từ tài khoản A, xoá dữ liệu, đổi sang tài khoản B, mời lại số đó | Không có lời mời thứ hai. Cũng vậy khi mời người đó từ nhóm, xoá dữ liệu, rồi mời lại theo số trên cùng tài khoản |
| 15 | Chrome chưa từng ghép CRM: mở khách, tạo lượt kết bạn, gửi chiến dịch có ảnh | Cả ba chạy đến hết, không gặp "cần kết nối CRM" |
| 16 | Mã tài khoản và danh sách chat ẩn chỉ tới một lần, trước khi trang tải xong | Vẫn vào Sẵn sàng, chat ẩn vẫn được lọc |
| 17 | Sao lưu khi chiến dịch còn người chờ → huỷ → khôi phục | Chiến dịch vẫn là "Đã huỷ", không có nút Tiếp tục, không phát tin |
| 18 | Người có sinh nhật bị huỷ kết bạn trước lần làm mới trong ngày; và ca không lấy được danh sách bạn bè | Không gửi trong cả hai ca |
| 19 | 60 người cùng sinh nhật, thời điểm chat biết trước; bỏ người hạng 10 trước giờ gửi | Bảng hiện và người thực nhận đều đúng là hạng 1–9 và 11–51 |
| 20 | Sao lưu → Zalo trả mã lạ làm dừng an toàn → khôi phục → bấm Tiếp tục | Bị từ chối, 0 lời gọi, cho tới khi bấm Gỡ dừng an toàn |
| 21 | Đóng gói bản CRM | Manifest giống hệt; mọi bộ test cũ đạt |

## 8. Phải đo trên Zalo thật trước

Chưa có bằng chứng cho ba điểm sau. Đo bằng tài khoản thử, chỉ ghi cấu trúc, không ghi tên hay nội dung. Đo trên dữ liệu **gốc** của Zalo, vì code hiện nay bỏ mã tin phía máy khách của tin đến và chỉ giữ mã, tên, ảnh của bạn bè.

1. Ô soạn tin của Zalo Web là loại gì và có nhận chữ thay thế không.
2. Danh sách bạn bè có thật sự trả ngày sinh không, dạng nào, bao nhiêu người có.
3. Lời gọi thả cảm xúc và mã trả về; tin của người khác có kèm mã tin phía máy khách không; có biết chắc mã chat đang mở lúc bấm không, kể cả khi mở từ thông báo.

Điểm nào không đạt thì chức năng đó ghi là **đang bị chặn** và báo lại chủ dự án quyết định; không tự thay bằng cách khác rồi coi là xong. Riêng ngày sinh vẫn chạy được với ngày nhập tay hoặc từ Excel.

## 9. Thứ tự giao

1. **Nền:** cổng CRM, kho trong máy, khách/thẻ/ghi chú, tin mẫu và gõ tắt, thành viên nhóm, Excel, sao lưu. Kèm phần đo ở mục 8.
2. **Gửi:** sổ lời gọi, kết bạn, chiến dịch.
3. **Thêm:** chúc sinh nhật, cảm xúc nhanh.

Mỗi phần ra một bản cài dùng được. Cài bằng thư mục giải nén, mã tiện ích cố định nên cập nhật không mất dữ liệu. Nếu sau này đưa lên cửa hàng Chrome thì mã sẽ khác: chuyển bằng sao lưu và khôi phục.

## 10. Để người làm tự quyết

Tên bảng và khoá trong IndexedDB, cách chia hàm, kiểu dáng chi tiết theo bộ giao diện hiện có, dạng file sao lưu (miễn có số phiên bản và mã kiểm).
