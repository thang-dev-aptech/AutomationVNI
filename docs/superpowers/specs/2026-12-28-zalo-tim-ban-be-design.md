# Tìm bạn bè Zalo để nhắn từ CRM, và ảnh người gửi trong hội thoại

Ngày: 2026-12-28. Nền: `031b6ee` (tiện ích 1.17.0). Bản tiện ích dự kiến: 1.18.0.

## 1. Mục đích

1. Nhân viên tìm được người đã kết bạn với một tài khoản Zalo cá nhân mà chưa từng nhắn tin, và gửi tin đầu tiên ngay trong CRM.
2. Hội thoại Zalo cá nhân trong CRM hiện ảnh người gửi, cả trong nhóm lẫn chat 1-1.
3. Người giữ tài khoản Zalo được báo rõ trước, và không có tên hay ảnh bạn bè nào rời trình duyệt trước khi người đó đồng ý.

**Không làm trong đợt này:** gửi ảnh; gửi hàng loạt; nhắn cho người chưa kết bạn; đưa số điện thoại lên CRM; đưa cả danh sách thành viên nhóm lên CRM; giới hạn Inbox theo từng tài khoản.

## 2. Hiện trạng và nguyên nhân

| Việc | Hiện nay | Nguồn |
|---|---|---|
| Tìm bạn chưa nhắn | Ô tìm của Inbox chỉ tìm trong hội thoại đã có, và phân biệt dấu, hoa thường | `EfCrmInboxQueries` (đường `/CrmInbox/filter`) |
| Danh sách bạn bè | Tiện ích hỏi Zalo mỗi ngày một lần, chỉ giữ mã người trong trình duyệt | `readFriendIds` trong `core.js`; `contactIds` trong `background.js` |
| Ảnh người gửi trong nhóm | Luôn trống: máy chủ chỉ đọc ảnh từ bảng thành viên của Zalo OA, còn tiện ích không gửi ảnh người gửi | `EfPageConversationReadStore.GetAsync`; `pickMessage` trong `core.js` |
| Ảnh chat 1-1 | Đường đi đã có, nhưng ít ảnh tới nơi: ảnh chỉ nằm trong bộ nhớ của tab và mất khi tải lại, danh sách bạn bè chỉ được hỏi một lần mỗi ngày | `notePhotos` trong `hook.js` |

Dòng cuối là nguyên nhân khả dĩ nhất đọc từ code, chưa được chứng minh trên máy thật. Mục 9 có phép đo cho nó.

**Thay đổi quy định:** README của tiện ích đang ghi "Tên, số điện thoại và danh sách bạn bè không lên CRM" và ảnh thành viên nhóm "không gửi lên CRM". Bản này đổi thành: tên và ảnh bạn bè, cùng ảnh của người đã gửi tin trong nhóm, được đưa lên CRM **sau khi người giữ tài khoản đồng ý**. Trường số điện thoại vẫn không bao giờ được gửi.

**Phần giữ như 1.17.0, không cần đồng ý thêm:** tên và ảnh của những **chat đã được đồng bộ** (`PUT chats`), và **tên** người gửi trong nhóm. Người giữ tài khoản đã đồng ý các phần đó khi kết nối. Phần **mới**, chỉ chạy sau khi đồng ý, là: (a) danh sách bạn bè, gồm cả người chưa có chat; (b) ảnh người gửi trong nhóm.

## 3. Các cách đã xét

| Cách | Kết luận |
|---|---|
| **1. Đưa tên và ảnh bạn bè lên CRM** | **Chọn.** Tìm được từ mọi máy, kể cả khi Zalo đang tắt, và bổ sung được ảnh |
| 2. Chỉ tìm trong bảng bên của tiện ích | Chỉ dùng được trên máy đang mở Zalo đó |
| 3. Chủ tài khoản chọn từng người được lên CRM | Phải chọn tay, dễ sót khách |

## 4. Thông báo trước

### 4.1. Tài khoản đang kết nối

Sau khi cập nhật, bảng bên hiện một thẻ ở đầu màn Chính:

> **Đưa bạn bè Zalo lên CRM?**
> Để nhân viên tìm và nhắn cho người đã kết bạn, tiện ích sẽ gửi lên CRM:
> - tên và ảnh của tất cả bạn bè trong tài khoản này;
> - ảnh của người đã nhắn trong các nhóm.
>
> Mọi nhân viên vào được Inbox của CRM đều xem được. Không gửi số điện thoại, không gửi chat ẩn.
> Nếu tài khoản có bạn bè riêng tư, hãy ẩn chat với họ trong Zalo trước, hoặc bấm "Không đưa lên".
>
> [Đồng ý đưa lên] [Không đưa lên]

- Chưa bấm thì không gửi gì, và mọi phần khác của tiện ích chạy như cũ. Thẻ còn đó tới khi có lựa chọn.
- Biểu tượng tiện ích không nhấp nháy và không mở cửa sổ mới để nhắc.

### 4.2. Kết nối mới

Màn xác nhận kết nối có thêm một dòng trong danh sách "Khi kết nối": *"nếu bạn đồng ý ở bước sau, tên và ảnh bạn bè cũng được đưa vào CRM"*. Lựa chọn thật vẫn nằm ở thẻ 4.1. Đồng ý kết nối không được tính là đồng ý đưa bạn bè.

### 4.3. Lựa chọn thuộc về tài khoản, do CRM giữ

- CRM lưu một lựa chọn cho mỗi tài khoản: `chưa trả lời`, `đồng ý` hoặc `từ chối`, kèm một **số phiên bản** tăng thêm 1 mỗi lần đổi. Tiện ích nhận hai giá trị này trong trả lời của nhịp báo sống (`heartbeat`).
- Mọi máy của cùng tài khoản theo cùng lựa chọn. Ghép thêm máy thì **không hỏi lại**; máy mới hiện ngay công tắc theo lựa chọn đang có. Máy đang ghép với tài khoản nào thì đổi được lựa chọn của tài khoản đó.
- CRM ngắt cả kênh thì lựa chọn trở về `chưa trả lời`; ghép lại phải hỏi lại. Số phiên bản vẫn tăng tiếp, không quay về 0.
- Dữ liệu mới (danh sách bạn bè, ảnh người gửi) luôn mang số phiên bản lúc nó được đọc. CRM giữ khoá kênh, rồi kiểm máy, tài khoản, lựa chọn và số phiên bản trong cùng giao dịch ghi. Lệch phiên bản thì không ghi, kể cả khi lựa chọn hiện tại lại là `đồng ý`. Vì vậy dữ liệu gửi dở từ trước lần tắt không sống lại được.

### 4.4. Đổi ý

Màn Chính luôn có công tắc **"Đưa bạn bè lên CRM"** kèm số người đã gửi và lần gửi cuối.

- **Tắt:** máy này ngừng gửi ngay lúc bấm, kể cả khi mất mạng. Ý định tắt được lưu trên máy theo tài khoản và thử lại tới khi CRM xác nhận, kể cả sau khi phần nền bị tắt rồi chạy lại. Trong lúc chờ, công tắc ghi "Đang chờ xoá trên CRM". Các máy khác ngừng khi CRM đã xác nhận.
- **CRM xác nhận tắt:** xoá mọi dòng của tài khoản trong `ZaloPersonalPeople` trong cùng giao dịch đổi lựa chọn. Hội thoại, tin, và tên hay ảnh đã nằm trên hội thoại thì giữ.
- CRM ghi nhật ký mỗi lần đổi: tài khoản, máy, giờ. Nhật ký không có tên bạn bè.

### 4.5. Ngắt kết nối

| Việc | Dữ liệu bạn bè trên CRM |
|---|---|
| Nút "Ngắt" trong tiện ích (chỉ xoá trên máy đó, như hiện nay) | Còn. Màn Ngắt có thêm dòng: "Bạn bè đã đưa lên vẫn còn trên CRM. Muốn xoá thì tắt công tắc trước." |
| Admin thu hồi một máy, tài khoản còn máy khác | Còn |
| CRM ngắt cả kênh, "Ngắt và xoá lịch sử", "Ngắt và xoá toàn bộ" | Xoá hết trong `DisconnectLockedAsync`; hai việc xoá dọn lại một lần nữa ở bước đầu, phòng khi kênh đã ngắt từ trước |

## 5. Nhân viên dùng thế nào

1. Gõ ít nhất 2 ký tự vào ô tìm của Inbox. Dưới danh sách hội thoại có mục **"Bạn bè Zalo"**: ảnh, tên, và tên tài khoản Zalo đang kết bạn với người đó.
2. Mục này tìm không phân biệt hoa thường và dấu: "nguyen" ra "Nguyễn". Tối đa 20 người; nhiều hơn thì có dòng "Gõ thêm để thu hẹp".
3. Bạn **đã có hội thoại** vẫn hiện, kèm chữ "Đã có hội thoại"; bấm vào thì mở hội thoại đó. Nhờ vậy tìm "nguyen" vẫn ra người này sau tin đầu tiên, dù ô tìm hội thoại còn phân biệt dấu. Hội thoại đã nằm trong danh sách phía trên thì không lặp lại ở mục này.
4. Bạn chưa có hội thoại: bấm vào thì khung chat trống mở ra với ô soạn và dòng trạng thái như thường (Zalo đang mở, chưa mở, chưa bật gửi...). Chỉ bấm xem thì **không** ghi gì vào CRM.
5. Bấm gửi: hội thoại được tạo và tin vào hàng chờ trong cùng một bước, rồi khung chat chuyển sang hội thoại thật. CRM từ chối tin thì không tạo hội thoại và giữ nguyên chữ đã gõ.

Mục này theo bộ lọc tài khoản đang chọn trong Inbox. Bộ lọc không gồm chat 1-1 của Zalo cá nhân thì mục này ẩn. Chỉ vai trò được gửi tin (Admin, ContentManager, Reviewer) mới thấy.

Các quy định gửi tin giữ nguyên: Admin bật từng tài khoản, chỉ gửi khi Zalo đang mở, cách 10 giây giữa hai khách, 200 tin mỗi ngày, người gửi được đầu tiên là người phụ trách.

## 6. Dữ liệu và đường đi

### 6.1. Bảng mới

`ZaloPersonalPeople`:

| Cột | Ý nghĩa |
|---|---|
| `Id` | Mã riêng của CRM; giao diện và URL chỉ dùng mã này, không dùng mã Zalo |
| `SocialChannelId`, `ZaloUserId` | Duy nhất theo cặp |
| `Name` | Tên hiển thị, tối đa 200 ký tự; trống được |
| `SearchName` | Tên viết thường, bỏ dấu (dùng `VietnameseTextHelper`) |
| `AvatarUrl` | Chỉ nhận địa chỉ qua `ZaloPersonalProfileRules.ChatAvatar`; địa chỉ khác thì lưu trống |
| `IsFriend` | Là bạn **theo danh sách đọc được gần nhất** |
| `UpdatedAt` | Giờ cập nhật |

`ZaloPersonalPeopleShares`, một dòng mỗi tài khoản: lựa chọn, số phiên bản, giờ và máy đổi gần nhất, giờ cấp phép của danh sách gần nhất đã nhận. Dòng này được giữ khi ngắt kênh để số phiên bản không quay lại.

### 6.2. Bạn bè

**Đọc.** Dùng lại lời gọi `getfriends` hiện có, trong hạn mức `contact-list` hiện có (5 mỗi ngày, kể cả nút "Cập nhật bạn bè"). Trang Zalo đọc thêm tên và ảnh, bỏ người thuộc chat ẩn ngay trong trang, và chỉ chép ba trường mã, tên, ảnh ra ngoài. Tên chỉ là một số điện thoại thì để trống.

Tên và ảnh chỉ được đưa ra khỏi trang khi lựa chọn đang là `đồng ý`; nếu không, trang chỉ trả mã người như 1.17.0. Vừa đồng ý thì tiện ích xin hỏi lại danh sách một lần trong hạn mức trên. Hết lượt thì đợi hôm sau và nói rõ ở công tắc.

**Giữ tạm.** Phần nền giữ tên và ảnh trong `chrome.storage.session` tới khi CRM nhận, không ghi xuống đĩa. Tắt công tắc, ngắt kết nối hoặc đổi tài khoản thì xoá. Mất trước khi gửi kịp (đóng trình duyệt) thì đợi lần đọc sau.

**Gửi.** Cả danh sách đi trong **một** yêu cầu, không chia phần, nên không có trạng thái nhận dở. Trần là 20.000 người như trần đọc hiện nay, thân yêu cầu tối đa 8 MB. Yêu cầu mang: số phiên bản lựa chọn, mã giấy phép của lời gọi `contact-list` đã đọc ra danh sách, và cờ `đủ`.

**Nhận.** CRM so giờ cấp giấy phép (do CRM ghi) với danh sách gần nhất đã nhận. Cũ hơn thì bỏ, nên hai máy gửi ngược thứ tự không làm danh sách cũ quay lại. Gửi lại đúng giấy phép đó thì trả như lần đầu.

| Danh sách đọc được | CRM làm gì |
|---|---|
| `đủ`: có ít nhất một dòng, dưới trần, mọi dòng đều đọc được mã. Người bị bỏ vì chat ẩn **không** làm mất cờ này | Thêm, cập nhật; ai vắng mặt thì bỏ `IsFriend`. Sau khi lọc mà rỗng thì bỏ hết |
| Không `đủ` | Chỉ thêm và cập nhật |
| Zalo trả 0 dòng, hoặc không đọc được | Tiện ích không gửi; CRM giữ như cũ |

Cờ `đủ` này khác `contactIds.full` hiện có (cờ cũ mất khi có người bị ẩn, và vẫn giữ nghĩa cũ cho phần Kết bạn).

Người bị bỏ `IsFriend` mà không có ảnh dùng cho tin nhóm nào thì bị xoá dòng; có thì giữ dòng, bỏ tên.

**Điền ảnh.** CRM điền ảnh cho hội thoại 1-1 **đang chưa có ảnh** của người đó. Không ghi đè ảnh đã có, và không sửa khách hàng hay định danh khách.

### 6.3. Ảnh người gửi trong nhóm

- Khi đọc một tin nhóm, trang Zalo kèm ảnh người gửi nếu đã có sẵn. Không gọi Zalo để tìm ảnh.
- Trang chỉ kèm ảnh khi đã đồng ý, **nhóm không ẩn, và chính người gửi không thuộc chat ẩn**. Chưa biết danh sách chat ẩn thì không kèm.
- Ảnh đi cùng số phiên bản. Trước khi gửi, phần nền bỏ ảnh nếu công tắc đã tắt hoặc phiên bản đã đổi. CRM gặp ảnh sai phiên bản thì bỏ ảnh và vẫn lưu tin.
- CRM lưu ảnh theo người, không theo tin: một tin sau này có ảnh thì mọi bong bóng cũ của người đó cũng hiện ảnh. Khi đọc hội thoại, CRM lấy ảnh theo mã người gửi trong cùng tài khoản. Zalo OA giữ cách cũ.

### 6.4. API

Tất cả nằm dưới `/api/zalo-personal`. Tên, mã Zalo và từ khoá tìm **chỉ nằm trong thân yêu cầu**, vì URL được ghi vào nhật ký truy cập.

| Đường | Xác thực | Việc |
|---|---|---|
| `PUT people/share` | Máy; kênh suy từ máy | Đổi lựa chọn, trả phiên bản mới. Đổi sang giá trị đang có thì không tăng phiên bản |
| `PUT people/friends` | Máy; kênh suy từ máy | Nhận danh sách. Chưa đồng ý hoặc lệch phiên bản: **409** `CHUA_DONG_Y` |
| `POST people/search` | Nhân viên gửi được tin | `{ q, channelId? }` → tối đa 20 dòng, cờ còn nữa, `conversationId` nếu đã có hội thoại |
| `GET send/people/{personId}` | Nhân viên gửi được tin | Trạng thái cho khung chat trống; không ghi gì |
| `POST send/people/{personId}` | Nhân viên gửi được tin | `{ requestId, text }` → gửi tin đầu tiên, trả `conversationId` |

Không dùng mã 403 cho "chưa đồng ý", vì tiện ích đang hiểu 403 là sai tài khoản và sẽ dừng cả việc nhận tin.

### 6.5. Gửi tin đầu tiên

`POST send/people/{personId}`, trong một giao dịch giữ khoá kênh:

1. Người đó phải là `IsFriend` của một kênh Zalo cá nhân còn hoạt động. Không thì 404.
2. `requestId` đã có lượt gửi: trả đúng lượt và `conversationId` cũ. Mất phản hồi rồi bấm lại không tạo tin thứ hai.
3. Đã có hội thoại `zalo-direct:<mã>`: xử lý như gửi vào hội thoại thường.
4. Chưa có: kiểm mọi điều kiện gửi **trước**, đạt mới thêm hội thoại (tên, ảnh lấy từ `ZaloPersonalPeople`) cùng lượt gửi. Bị từ chối thì không thêm gì. Hội thoại dùng cùng khoá duy nhất với đường đồng bộ và đường nhận tin; chưa tạo khách và chưa tự chia, giống hội thoại trống hiện nay.

**Điều kiện "chat gửi được"** dùng chung ở ba chỗ (xem trạng thái, tạo lượt, máy nhận lượt): chat đã đồng bộ, **hoặc** chat 1-1 với người đang `IsFriend`. Mất tư cách bạn trước khi máy nhận lượt thì lượt thành "Chưa gửi", lý do `khong-gui-duoc`.

`IsFriend` là trạng thái lần đọc gần nhất, có thể cũ tới một ngày. Trang Zalo **không** kiểm lại tình bạn lúc phát, chỉ kiểm tài khoản và chat ẩn như hiện nay. Người vừa huỷ kết bạn thì Zalo tự quyết định, và lỗi trả về đi theo đường xử lý lỗi gửi đang có.

Người nhận do CRM quyết định, nên tiện ích 1.17.0 vẫn phát được lượt này nếu CRM đã có danh sách từ một máy mới hơn cùng tài khoản.

### 6.6. Tin đầu tiên quay về và phản hồi của khách

Tiện ích tự thêm chat mới vào danh sách đồng bộ khi thấy tin. Nhưng máy khác cùng tài khoản có thể ghi đè danh sách đó ngay sau, và CRM sẽ từ chối tin của chat này. Vì vậy:

- **Cổng nhận tin** được nới đúng một trường hợp: chat 1-1 mà hội thoại **đã có lượt gửi từ CRM** thì luôn được nhận. Không mở cho mọi bạn bè.
- Kết quả gửi và bản tin quay về có thể tới theo thứ tự nào cũng được; chúng ghép theo mã tin Zalo như 1.17.0, ra một dòng tin.
- **Người phụ trách:** khách trả lời khi hội thoại chưa có ai phụ trách, mà đã có lượt gửi được máy nhận hoặc đã gửi, thì người gửi lượt đó phụ trách, không tự chia cho người khác. Quy tắc này áp dụng cho mọi hội thoại Zalo cá nhân.

## 7. Bất biến

1. Danh sách bạn bè và ảnh người gửi trong nhóm (phần mới ở mục 2) không rời trang Zalo khi lựa chọn chưa là `đồng ý`. CRM cũng không ghi chúng nếu chưa đồng ý hoặc lệch phiên bản.
2. Trường số điện thoại của bạn bè không rời trang Zalo.
3. Tại lúc đọc, người thuộc chat ẩn không có trong danh sách bạn bè, và ảnh của họ không đi kèm tin nhóm. Trang Zalo không phát tin vào chat ẩn.
4. Mọi lời gọi Zalo vẫn qua giấy phép và hạn mức đang có. Tính năng này chỉ thêm tối đa một lần đọc danh sách sau mỗi lần đồng ý.
5. Đường mới không gửi được cho người ngoài danh sách bạn bè gần nhất của đúng tài khoản đó.
6. Một người với một tài khoản chỉ có một hội thoại, kể cả khi hai nhân viên cùng gửi tin đầu tiên.
7. Báo cáo kỹ thuật, nhật ký CRM và URL không có tên, ảnh, mã Zalo của bạn bè, hay từ khoá tìm.
8. CRM mới chạy được với tiện ích 1.17.0 như trước. CRM lên trước, tiện ích sau.

## 8. Tiêu chí nghiệm thu

| # | Đầu vào | Kết quả mong đợi | Kiểm bằng |
|---|---|---|---|
| 1 | Chưa trả lời; danh sách bạn bè vừa được đọc; có tin nhóm | Cả hai biên trang → phần nền và phần nền → CRM: không có tên, ảnh bạn bè, ảnh người gửi | Chromium |
| 2 | CRM nhận danh sách, hoặc tin kèm ảnh, khi chưa đồng ý | Danh sách: 409; tin vẫn lưu, ảnh bị bỏ; 0 dòng trong `ZaloPersonalPeople` | Backend |
| 3 | Đồng ý | CRM có đủ bạn với tên, ảnh. Dữ liệu mẫu có số điện thoại: số đó không có ở cả hai biên | Chromium, backend |
| 4 | Máy A đọc danh sách ở phiên bản 1; máy B tắt rồi bật (phiên bản 3); A mới gửi | 409, 0 dòng được ghi; ảnh trong hàng đợi tin của A cũng bị bỏ | Backend, Chromium |
| 5 | Một bạn thuộc chat ẩn; người đó cũng nhắn trong một nhóm không ẩn | Không có trong danh sách; tin nhóm không kèm ảnh | Node, Chromium |
| 6 | Tắt công tắc khi mất mạng, phần nền bị tắt rồi chạy lại, có mạng lại | Không gửi gì trong lúc chờ; sau đó CRM xoá đúng dòng của tài khoản đó, tài khoản khác và hội thoại còn nguyên, có 1 dòng nhật ký | Chromium, backend |
| 7 | Hai danh sách tới ngược thứ tự cấp phép; cùng một danh sách gửi hai lần | Danh sách mới hơn thắng; lần gửi lại không đổi gì | Backend |
| 8 | Danh sách: `đủ` thiếu một người; không `đủ`; `đủ` nhưng rỗng sau lọc; Zalo trả 0 dòng | Bỏ đúng người đó; không bỏ ai; bỏ hết; không có yêu cầu nào | Node, backend |
| 9 | Tìm "nguyen" với bạn tên "Nguyễn A", trước và sau tin đầu tiên | Cả hai lần đều có đúng một dòng; lần sau bấm vào mở hội thoại. Đổi bộ lọc sang tài khoản khác: 0 dòng | Backend, vitest |
| 10 | Bấm vào một người rồi thoát; gửi khi tài khoản tạm dừng | Số hội thoại không đổi | Backend, vitest |
| 11 | Gửi tin đầu tiên, mất phản hồi, gửi lại cùng `requestId` | 1 hội thoại, 1 lượt gửi, cùng `conversationId` | Backend, vitest |
| 12 | Hai nhân viên cùng gửi tin đầu tiên | 1 hội thoại, 1 lượt; người thứ hai nhận `dang-co-tin` | Backend, chạy đồng thời |
| 13 | Người không còn là bạn: lúc gửi; sau khi xếp hàng nhưng trước khi máy nhận | 404; "Chưa gửi" với `khong-gui-duoc`, máy không nhận được lượt | Backend |
| 14 | Kết quả gửi tới trước, và bản tin quay về tới trước; mỗi trường hợp có máy B ghi đè danh sách chat xen giữa | 1 hội thoại, 1 dòng tin đúng mã Zalo; phản hồi của khách được nhận | Backend |
| 15 | Khách trả lời trước khi có kết quả gửi | Người gửi phụ trách, không tự chia | Backend |
| 16 | Tin nhóm từ người có ảnh, sau một tin cũ không ảnh | Cả hai bong bóng có ảnh; nhóm Zalo OA không đổi | Backend |
| 17 | Từng dòng trong bảng ở mục 4.5 | Đúng như bảng | Backend |
| 18 | Gọi mọi API mới bằng: không đăng nhập, sai vai trò, mã máy vào đường nhân viên và ngược lại, máy đã thu hồi | 401 hoặc 403, không ghi gì | Backend |
| 19 | Chạy hết các đường với tên, mã và ảnh mẫu, cả khi lỗi | Nhật ký, audit và báo cáo kỹ thuật không chứa giá trị mẫu | Backend, Chromium |
| 20 | Đếm lời gọi Zalo khi: đồng ý, tắt bật nhiều lần, phần nền bị tắt giữa chừng | Không vượt hạn mức; mỗi giấy phép tối đa một lời gọi | Chromium |
| 21 | Yêu cầu của tiện ích 1.17.0 (không có trường mới) | Nhận tin, gửi tin, nhịp báo sống như cũ | Backend |

## 9. Đo trên Zalo thật

Đo bằng một tài khoản, theo thứ tự:

0. Cập nhật CRM trước, **vẫn dùng tiện ích 1.17.0**: nhận và gửi một tin. Đạt mới cài 1.18.0.
1. Danh sách bạn bè có tên và ảnh ở các trường đang dùng hay không. Báo cáo chỉ ghi số người có tên và số người có ảnh. **Đây là giả định lớn nhất:** trên Zalo thật mới xác nhận được mã người.
2. Sau khi đồng ý, số ảnh trong hội thoại 1-1 so với trước (lần đo cũ: 11 ảnh trên khoảng 70 chat).
3. Mã người gửi trong nhóm khớp với mã trong danh sách bạn bè.
4. Gửi tin đầu tiên cho một bạn chưa từng nhắn (người biết trước): khách nhận được, CRM có đúng một hội thoại và một tin.

Tin đầu tiên cần `ZaloPersonalSend__Mode=On`, vì chế độ thử chỉ cho phép hội thoại đã có sẵn.

## 10. Hạn chế

- Mọi nhân viên vào được Inbox thấy bạn bè của mọi tài khoản đã đồng ý. Inbox hiện không giới hạn theo tài khoản.
- Người trong nhóm chưa kết bạn mà trang Zalo chưa từng có ảnh thì vẫn hiện chữ cái đầu.
- Người vừa bị ẩn chat hoặc vừa huỷ kết bạn còn tìm được trong CRM tới lần đọc danh sách sau (tối đa khoảng một ngày, hoặc bấm "Cập nhật bạn bè"). Tin gửi vào chat ẩn vẫn bị trang Zalo chặn.
- Tên bạn bè do người giữ tài khoản đặt có thể chứa số điện thoại bên cạnh chữ (ví dụ "Lan 09..."). Tên đó được gửi nguyên văn; chỉ tên toàn số mới bị bỏ.
- Zalo trả về đúng 0 bạn thì CRM giữ danh sách cũ, vì không phân biệt được với lỗi. Tắt công tắc để xoá.
- Ô tìm hội thoại vẫn phân biệt dấu và hoa thường như hiện nay; chỉ mục "Bạn bè Zalo" thì không.
- Bạn mới kết trong ngày có thể tới hôm sau mới tìm được, trừ khi bấm "Cập nhật bạn bè".
- Địa chỉ ảnh của Zalo có thể hết hạn. Khi đó CRM hiện chữ cái đầu tới lần cập nhật sau.
- Nhắn cho nhiều bạn chưa từng trò chuyện có thể bị Zalo hoặc khách coi là làm phiền. Bản này không có gửi hàng loạt.
