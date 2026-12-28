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
| Tìm bạn chưa nhắn | Ô tìm của Inbox chỉ tìm trong hội thoại đã có | `EfPageConversationReadStore.FilterAsync` |
| Danh sách bạn bè | Tiện ích hỏi Zalo mỗi ngày một lần, chỉ giữ mã người trong trình duyệt | `readFriendIds` trong `core.js`; `contactIds` trong `background.js` |
| Ảnh người gửi trong nhóm | Luôn trống: máy chủ chỉ đọc ảnh từ bảng thành viên của Zalo OA, còn tiện ích không gửi ảnh người gửi | `EfPageConversationReadStore.GetAsync`; `pickMessage` trong `core.js` |
| Ảnh chat 1-1 | Đường đi đã có, nhưng ít ảnh tới nơi: ảnh chỉ nằm trong bộ nhớ của tab và mất khi tải lại, danh sách bạn bè chỉ được hỏi một lần mỗi ngày | `notePhotos` trong `hook.js` |

Dòng cuối là nguyên nhân khả dĩ nhất đọc từ code, chưa được chứng minh trên máy thật. Mục 9 có phép đo cho nó.

**Thay đổi quy định:** README của tiện ích đang ghi "Tên, số điện thoại và danh sách bạn bè không lên CRM" và ảnh thành viên nhóm "không gửi lên CRM". Bản này đổi thành: tên và ảnh bạn bè, cùng ảnh của người đã gửi tin trong nhóm, được đưa lên CRM **sau khi người giữ tài khoản đồng ý**. Số điện thoại vẫn không bao giờ được gửi.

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

### 4.3. Đổi ý

Màn Chính luôn có công tắc **"Đưa bạn bè lên CRM"** kèm số người đã gửi và lần gửi cuối.

- Tắt: tiện ích ngừng gửi và CRM xoá danh sách bạn bè cùng ảnh người gửi của tài khoản đó. Hội thoại và tin đã có được giữ, kể cả tên và ảnh đã nằm trên hội thoại.
- CRM không xoá được ngay (mất mạng): công tắc hiện "Đang chờ xoá trên CRM" và tiện ích thử lại tới khi được.
- Lựa chọn gắn với tài khoản Zalo. Ngắt kết nối, đổi tài khoản hoặc ghép máy khác thì phải hỏi lại.
- CRM ghi nhật ký mỗi lần bật và tắt: tài khoản, máy, giờ. Nhật ký không có tên bạn bè.

### 4.4. Nhiều máy cùng một tài khoản

Lựa chọn được lưu ở CRM theo tài khoản, nên mọi máy theo cùng một lựa chọn. Máy đã được ghép với tài khoản nào thì được đổi lựa chọn của tài khoản đó.

## 5. Nhân viên dùng thế nào

1. Gõ ít nhất 2 ký tự vào ô tìm của Inbox. Dưới danh sách hội thoại có mục **"Bạn bè Zalo chưa nhắn tin"**: ảnh, tên, và tên tài khoản Zalo đang kết bạn với người đó.
2. Tìm không phân biệt hoa thường và dấu: "nguyen" ra "Nguyễn". Tối đa 20 người; nhiều hơn thì có dòng "Gõ thêm để thu hẹp".
3. Người đã có hội thoại với tài khoản đó không hiện ở mục này, vì đã nằm trong danh sách hội thoại. Một người là bạn của hai tài khoản thì hiện hai dòng.
4. Bấm vào một người: khung chat trống mở ra với ô soạn và dòng trạng thái như hội thoại thường (Zalo đang mở, chưa mở, chưa bật gửi...). Chỉ bấm xem thì **không** tạo hội thoại.
5. Bấm gửi: hội thoại được tạo và tin vào hàng chờ trong cùng một bước, rồi khung chat chuyển sang hội thoại thật. CRM từ chối tin (chưa bật, tạm dừng, sai nội dung...) thì không tạo hội thoại và giữ nguyên chữ đã gõ.

Mục này chỉ hiện khi bộ lọc của Inbox đang cho xem Zalo cá nhân, và chỉ cho vai trò được gửi tin (Admin, ContentManager, Reviewer).

Các quy định gửi tin giữ nguyên: Admin bật từng tài khoản, chỉ gửi khi Zalo đang mở, cách 10 giây giữa hai khách, 200 tin mỗi ngày, người gửi được đầu tiên là người phụ trách.

## 6. Dữ liệu và đường đi

### 6.1. Bảng mới `ZaloPersonalPeople`

| Cột | Ý nghĩa |
|---|---|
| `SocialChannelId`, `ZaloUserId` | Khoá chính |
| `Name` | Tên hiển thị, tối đa 200 ký tự; trống được với người chỉ có ảnh |
| `SearchName` | Tên viết thường, bỏ dấu, dùng để tìm |
| `AvatarUrl` | Chỉ nhận địa chỉ qua `ZaloPersonalProfileRules.ChatAvatar`; ngoài danh sách máy chủ ảnh cho phép thì lưu trống |
| `IsFriend` | Có trong danh sách bạn bè lần gần nhất |
| `UpdatedAt` | Giờ cập nhật |

Lựa chọn ở mục 4 (chưa trả lời, đồng ý, từ chối, giờ chọn, máy chọn) nằm trong một bảng nhỏ theo tài khoản, `ZaloPersonalPeopleConsents`.

Ngắt kết nối và "Xoá toàn bộ" đều xoá các dòng của tài khoản trong cả hai bảng.

### 6.2. Bạn bè

- Dùng lại lời gọi `getfriends` hiện có (tối đa mỗi ngày một lần tự động, cùng nút "Cập nhật bạn bè"). **Không thêm lời gọi Zalo nào.**
- Trang Zalo đọc thêm tên và ảnh của từng người, bỏ người thuộc chat ẩn ngay trong trang, rồi mới đưa cho phần nền.
- Phần nền giữ tên và ảnh tạm trong lúc gửi. Gửi xong hoặc bị từ chối thì xoá, chỉ còn mã người như hiện nay.
- Vừa đồng ý mà danh sách hôm nay đã hỏi rồi: tiện ích xin hỏi lại một lần theo giấy phép `contact-list` hiện có (tối đa 5 mỗi ngày). Hết lượt thì đợi hôm sau và nói rõ trên công tắc.
- Gửi theo phần, mỗi phần tối đa 500 người. Chỉ khi CRM nhận đủ mọi phần của một lần gửi thì người không còn trong danh sách mới bị bỏ `IsFriend`. Đứt giữa chừng thì danh sách cũ được giữ.
- Danh sách rỗng hoặc đọc không được thì không gửi, để không xoá nhầm.
- Nhận xong, CRM điền tên và ảnh cho hội thoại 1-1 đang thiếu, theo đúng quy tắc hiện có (`FillMissingNamesAsync`, `UpdateAvatarsAsync`): tên đã có thì không ghi đè.

### 6.3. Ảnh người gửi trong nhóm

- Khi gửi một tin nhóm lên CRM, tiện ích kèm ảnh người gửi **nếu trang Zalo đã có sẵn**. Không gọi Zalo để tìm ảnh.
- CRM lưu ảnh theo người, không theo tin. Chỉ cần một tin sau này có ảnh là mọi bong bóng cũ của người đó cũng hiện ảnh.
- Khi đọc hội thoại, CRM lấy ảnh theo mã người gửi trong cùng tài khoản. Zalo OA giữ cách cũ.
- Chưa đồng ý ở mục 4 thì tiện ích không kèm ảnh, và máy chủ bỏ ảnh nếu vẫn nhận được.

### 6.4. API

| Đường | Ai gọi | Việc |
|---|---|---|
| `GET /people/consent`, `PUT /people/consent` | Tiện ích (mã máy) | Đọc và đổi lựa chọn. Chuyển sang từ chối thì xoá dữ liệu trong cùng giao dịch |
| `PUT /people/friends` | Tiện ích (mã máy) | Một phần của danh sách. Chưa đồng ý: 403 `CHUA_DONG_Y`, không lưu gì |
| `GET /people/search?q=` | Nhân viên | Tối đa 20 bạn chưa có hội thoại |
| `GET /send/people/{channelId}/{zaloUserId}` | Nhân viên | Dòng trạng thái cho khung chat trống |
| `POST /send/people/{channelId}/{zaloUserId}` | Nhân viên | Tạo hội thoại nếu chưa có, rồi đưa tin vào hàng chờ, trong một giao dịch giữ khoá kênh |

Người nhận luôn được kiểm ở máy chủ: phải là bạn (`IsFriend`) của đúng tài khoản đó. Mã người do trình duyệt đưa lên không đủ để gửi cho người lạ.

### 6.5. Vì sao cổng "chat đang nhận" phải nới

Hiện nay chỉ gửi được vào chat có trong danh sách tiện ích đã đồng bộ. Bạn chưa nhắn tin chưa có trong đó. Cổng **gửi** được nới thành: chat đã đồng bộ, **hoặc** chat 1-1 với người đang là bạn. Cổng **nhận tin** giữ nguyên: khi tin đầu tiên được gửi, trang Zalo thấy tin đó, tiện ích tự thêm chat vào danh sách như với mọi chat mới. Trang Zalo vẫn kiểm chat ẩn ở từng lượt gửi như hiện nay.

## 7. Bất biến

1. Không có tên hay ảnh nào của bạn bè hoặc người gửi trong nhóm rời trình duyệt trước khi người giữ tài khoản đồng ý. Máy chủ cũng từ chối nếu chưa có đồng ý.
2. Số điện thoại của bạn bè không rời trang Zalo.
3. Người thuộc chat ẩn không rời trang Zalo, và không gửi được tin vào chat ẩn.
4. Không thêm lời gọi Zalo ngoài lời gọi danh sách bạn bè và gửi tin đang có, trong hạn mức đang có.
5. Không gửi được cho người không phải bạn qua đường mới.
6. Một người với một tài khoản chỉ có một hội thoại, kể cả khi hai nhân viên cùng gửi tin đầu tiên.
7. Báo cáo kỹ thuật và nhật ký không có tên, ảnh, hay mã của bạn bè.
8. Tiện ích bản cũ và CRM mới vẫn chạy với nhau như trước. CRM mới lên trước, tiện ích sau.

## 8. Tiêu chí nghiệm thu

| # | Đầu vào | Kết quả mong đợi | Kiểm bằng |
|---|---|---|---|
| 1 | Tài khoản đang ghép, chưa chọn, danh sách bạn bè vừa được đọc | 0 yêu cầu `PUT /people/friends`; tin nhóm không có ảnh người gửi | Chromium |
| 2 | Máy chủ nhận danh sách hoặc ảnh người gửi khi chưa đồng ý | Danh sách: 403; ảnh: bỏ, tin vẫn được lưu. Bảng `ZaloPersonalPeople` không có dòng nào | Backend |
| 3 | Bấm "Đồng ý" | CRM có đủ bạn bè với tên và ảnh; không có số điện thoại trong nội dung gửi | Chromium, backend |
| 4 | Có một bạn thuộc chat ẩn | Người đó không có trong nội dung gửi | Node, Chromium |
| 5 | Tắt công tắc | Dòng của tài khoản đó bị xoá, tài khoản khác và hội thoại còn nguyên; có nhật ký | Backend |
| 6 | Hai phần trên ba tới nơi rồi mất mạng | Không ai bị bỏ `IsFriend` | Backend |
| 7 | Tìm "nguyen" với bạn tên "Nguyễn A", chưa có hội thoại | Có một dòng; sau khi có hội thoại thì không còn | Backend, vitest |
| 8 | Bấm vào một người rồi thoát | Số hội thoại không đổi | Vitest, backend |
| 9 | Gửi tin đầu tiên | Đúng 1 hội thoại, 1 lượt gửi; khung chat chuyển sang hội thoại đó | Backend, vitest |
| 10 | Hai nhân viên cùng gửi tin đầu tiên | 1 hội thoại; người thứ hai nhận lý do `dang-co-tin` | Backend, chạy đồng thời |
| 11 | Gửi khi tài khoản tạm dừng | Bị từ chối, không có hội thoại mới | Backend |
| 12 | `POST` với mã người không phải bạn, hoặc bạn của tài khoản khác | 404, không có lượt gửi | Backend |
| 13 | Tin nhóm từ người có ảnh, sau một tin cũ không ảnh | Cả hai bong bóng có ảnh; nhóm Zalo OA không đổi | Backend |
| 14 | Ngắt kết nối, hoặc xoá toàn bộ | Hai bảng mới không còn dòng của tài khoản | Backend |
| 15 | Tiện ích 1.17.0 với CRM mới | Nhận tin và gửi tin như cũ | Backend: yêu cầu cũ không có trường mới |

## 9. Đo trên Zalo thật

Đo bằng một tài khoản, theo thứ tự:

1. Danh sách bạn bè có tên và ảnh ở các trường đang dùng hay không. Báo cáo chỉ ghi số người có tên và số người có ảnh. **Đây là giả định lớn nhất:** trên Zalo thật mới xác nhận được mã người.
2. Sau khi đồng ý, số ảnh trong hội thoại 1-1 so với trước (lần đo cũ: 11 ảnh trên khoảng 70 chat).
3. Mã người gửi trong nhóm khớp với mã trong danh sách bạn bè.
4. Gửi tin đầu tiên cho một bạn chưa từng nhắn (người biết trước): khách nhận được, CRM có đúng một hội thoại và một tin.

Tin đầu tiên cần `ZaloPersonalSend__Mode=On`, vì chế độ thử chỉ cho phép hội thoại đã có sẵn.

## 10. Hạn chế

- Mọi nhân viên vào được Inbox thấy bạn bè của mọi tài khoản đã đồng ý. Inbox hiện không giới hạn theo tài khoản.
- Người trong nhóm chưa kết bạn mà trang Zalo chưa từng có ảnh thì vẫn hiện chữ cái đầu.
- Bạn mới kết trong ngày có thể tới hôm sau mới tìm được, trừ khi bấm "Cập nhật bạn bè".
- Địa chỉ ảnh của Zalo có thể hết hạn. Khi đó CRM hiện chữ cái đầu tới lần cập nhật sau.
- Nhắn cho nhiều bạn chưa từng trò chuyện có thể bị Zalo hoặc khách coi là làm phiền. Bản này không có gửi hàng loạt.
