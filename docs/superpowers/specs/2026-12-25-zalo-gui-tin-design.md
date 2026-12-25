# Thiết kế: gửi tin Zalo cá nhân từ CRM (tiện ích 1.17.0)

Ngày: 2026-12-25. Dựa trên `main` ở `0f80575` (tiện ích 1.16.0).
Ký hiệu **[đề xuất]**: lựa chọn của người thiết kế, có thể đổi khi duyệt. Phần không có ký hiệu là yêu cầu đã chốt hoặc hiện trạng của code.

## 1. Mục đích

Một tài khoản Zalo cá nhân có thể do nhiều nhân viên cùng quản lý. Hiện CRM chỉ nhận tin của các tài khoản này; muốn trả lời, nhân viên phải mở đúng Zalo đó. Bản này cho nhân viên trả lời ngay trong hộp thư CRM, kể cả khi máy của họ không mở Zalo. Tiện ích trên một máy đang mở Zalo Web của tài khoản đó gửi thay.

| Câu hỏi | Quyết định |
|---|---|
| Ai gõ | nhân viên, trong hộp thư CRM; không cần tự mở Zalo |
| Khi nào gửi được | chỉ khi CRM phát hiện tài khoản đang mở Zalo Web ở một máy đã ghép |
| Zalo không mở | khoá ô soạn; không giữ tin để tự gửi về sau |
| Ai được gửi | mọi vai trò chăm sóc hiện có (`Admin`, `ContentManager`, `Reviewer`); Admin bật cho từng tài khoản, mặc định tắt |
| Khách thấy ai | tài khoản Zalo khách đang chat, dù ai gõ |
| CRM tính cho ai | người đầu tiên gửi thành công, nếu hội thoại chưa có người phụ trách |
| Người khác gửi vào hội thoại đã có người phụ trách | được, có nhắc; người phụ trách không đổi |
| Đường tới máy mở Zalo | tiện ích hỏi chờ CRM, mỗi lần khoảng 25 giây (§3, cách 2) |
| Nội dung | đợt 1: chữ, cho chat cá nhân và nhóm; đợt 2: ảnh |

**Quyết định cũ được thay.** Thiết kế kết bạn (`2026-12-22-zalo-ket-ban-design.md` §1, §2) ghi "không gửi tin nhắn thường". Bản này cho một ngoại lệ: tin do một nhân viên gõ và bấm gửi cho một hội thoại. Các điều cấm khác của thiết kế đó vẫn giữ.

## 2. Phạm vi

**Đợt 1 (bản này):** gửi chữ; trạng thái "Zalo đang mở"; công tắc theo tài khoản; ghi người gõ và người phụ trách; hạn mức và dừng an toàn.

**Đợt 2 (kế hoạch riêng, sau khi đợt 1 đã đo và chạy ổn):** gửi ảnh, xem §12.

**Để sau:** tệp, video, trích dẫn tin, nhắc tên trong nhóm, thu hồi tin, nhắn cho người chưa có hội thoại trong CRM.

**Không bao giờ làm**
- Không gửi hàng loạt, không hẹn giờ, không để quy tắc tự động hay AI tự bấm gửi qua đường này.
- Không giả nhịp người gõ, không xoay tài khoản hay máy để vượt hạn mức, không vượt captcha hay cảnh báo của Zalo.
- Không lưu cookie, khoá phiên hay mã thiết bị Zalo ở CRM.

## 3. Các cách đã xét

**Đưa tin từ CRM tới máy đang mở Zalo**

| Cách | Được | Mất |
|---|---|---|
| 1. Trang CRM báo thẳng tiện ích trong cùng Chrome | Ít việc nhất, nhanh khi cùng máy | Người gõ ở máy khác phải chờ nhịp kiểm tra một phút |
| **2. Tiện ích hỏi chờ CRM (đã chọn)** | Một đường cho mọi trường hợp; không cần hạ tầng mới; biết Zalo tắt trong dưới một phút | CRM giữ một kết nối chờ cho mỗi máy |
| 3. WebSocket | Nhanh nhất | Thêm hạ tầng CRM chưa có, cần Chrome 116 trở lên |

**Đưa tin vào Zalo**

| Cách | Kết luận |
|---|---|
| **Gọi đúng lời gọi mà Zalo Web dùng, từ trang `chat.zalo.me` đang mở (đã chọn)** | Cùng cách với lời mời kết bạn hiện có |
| Giả thao tác gõ trên giao diện Zalo | Loại: làm nhảy chat của người đang ngồi máy đó, dễ hỏng khi giao diện đổi |
| Máy chủ CRM đăng nhập Zalo (chạy zca-js) | Loại: phải giữ phiên đăng nhập của nhân viên trên máy chủ, và có thể đẩy Zalo Web của họ ra |

## 4. Nhân viên thấy gì

```
┌ Chị Hoa · Zalo cá nhân: Lan ───────────────────────────────┐
│  Chị Hoa: Lớp tối còn chỗ không em?                  19:02 │
│                    Dạ còn ạ, em gửi lịch nhé.        19:03 │
│                                    Minh gửi từ CRM · Đã gửi │
├─────────────────────────────────────────────────────────────┤
│ ● Zalo của Lan đang mở            Minh đang phụ trách       │
│ [ Nhập tin nhắn…                               ] [ Gửi ]   │
└─────────────────────────────────────────────────────────────┘
```

**Dòng trạng thái và ô soạn**

| Tình huống | Hiện | Ô soạn |
|---|---|---|
| Có máy sẵn sàng | ● Zalo của Lan đang mở | mở |
| Không có máy nào | ○ Zalo của Lan chưa mở ở máy nào, chưa gửi được | khoá, chữ gõ dở vẫn giữ |
| Máy đang mở Zalo nhưng tiện ích bản cũ | Cần cập nhật tiện ích trên máy đang mở Zalo | khoá |
| Tiện ích đủ mới nhưng chưa sẵn sàng (hai tab Zalo, phiên bị ngắt, trang chưa tải xong) | Zalo của Lan đang mở nhưng chưa sẵn sàng; giữ một tab Zalo và tải lại trang | khoá |
| Admin chưa bật | Tài khoản này chưa bật gửi từ CRM; giữ hướng dẫn "Trả lời trong Zalo" và nút Mở Zalo Web hiện có | ẩn |
| Hết hạn mức ngày | Tài khoản này đã gửi đủ số tin hôm nay | khoá |
| Đang tạm dừng (§8) | Lý do, và "Admin mở lại trong Cài đặt" | khoá |
| Chat không còn được nhận vào CRM, vì bất kỳ lý do gì | Không gửi được vào chat này | khoá, chữ gõ dở vẫn giữ |
| Người khác phụ trách | thêm "Minh đang phụ trách" | mở |

Để phân biệt hai trường hợp trên, nhịp báo sống của tiện ích phải kèm số phiên bản; hiện nó chỉ có mã và tên tài khoản. Không có số phiên bản là bản cũ. "Đang mở" ở hai trường hợp này nghĩa là có nhịp báo sống trong 2 phút gần nhất, vì nhịp gửi mỗi phút một lần.

Trạng thái tự cập nhật khi hội thoại đang mở; máy tắt thì ô soạn khoá trong tối đa 60 giây (40 giây ở §5, cộng nhịp giao diện hỏi lại không quá 15 giây).

**Trạng thái một tin**

| Trạng thái | Ý nghĩa | Nhân viên làm được |
|---|---|---|
| Đang gửi | tin đang chờ máy ("chờ máy") hoặc máy đang gửi ("đã nhận") | Huỷ, chỉ khi chưa máy nào nhận |
| Đã gửi | Zalo trả mã tin, hoặc CRM thấy lại chính tin đó | — |
| Chưa gửi | chắc chắn khách chưa nhận: không máy nào nhận lượt, bị huỷ, máy chưa gọi Zalo, hoặc Zalo trả một mã đã đo là "không gửi" (§6) | Chữ trở lại ô soạn, sửa rồi gửi lại |
| Chưa rõ | máy đã nhận nhưng không có kết quả chắc chắn, kể cả khi Zalo trả mã lỗi chưa đo | Kiểm tra trên Zalo rồi chọn "Khách đã nhận" hoặc "Gửi lại" |

- Mỗi hội thoại chỉ có một tin đang gửi hoặc chưa rõ. Muốn gửi tin tiếp thì chờ tin trước có kết quả. Đây là quy tắc đang dùng cho Zalo OA.
- **Gỡ một tin "Chưa rõ" [đề xuất]:**
  - "Khách đã nhận": tính là "Đã gửi", ghi tên người xác nhận. Người phụ trách và trạng thái hội thoại đổi như một tin gửi thành công của người đã gõ.
  - "Gửi lại": gửi đúng nội dung cũ, sau khi nhân viên xác nhận khách có thể nhận hai lần. Người bấm là người gửi của lượt mới. Đóng lượt cũ và tạo lượt mới là một việc: nếu chưa tạo được lượt mới (không có máy, hết hạn mức…) thì lượt cũ vẫn "Chưa rõ".
  - Hai người bấm cùng lúc, hoặc bấm đúng lúc tin vừa được chốt: chỉ một việc có hiệu lực, người còn lại thấy "Tin này đã được xử lý" và trạng thái mới.
  - Sau 24 giờ không ai xử lý: hội thoại tự mở khoá, tin vẫn ghi là "Chưa rõ", cả hai nút đều mất vì nội dung tạm đã bị xoá. Tiện ích thấy lại tin sau đó và khớp được bằng mã thì vẫn thành "Đã gửi".
- Ô soạn đã có chữ mới thì chữ của tin "Chưa gửi" không ghi đè; nó hiện ở tin lỗi kèm nút "Đưa vào ô soạn". **[đề xuất]**
- Tin gửi thẳng trên điện thoại hoặc Zalo Web hiện như hiện nay, không gắn tên nhân viên.
- Mẫu trả lời nhanh dùng được như Zalo OA. Nút hẹn giờ không hiện.
- **Nhận ra Zalo cá nhân.** Giao diện hiện nhận ra loại tài khoản này bằng mã lý do "không trả lời được từ CRM". Khi cho gửi thì mã đó mất, và huy hiệu nguồn, bảng khách, ô soạn sẽ coi nhầm là Zalo OA. Trường `isZaloPersonal` hiện chỉ có ở dòng hoạt động của kênh. API phải thêm trường này vào mục hộp thư và chi tiết hội thoại, rồi giao diện chuyển sang dùng nó, **trước khi** đổi luật trả lời. Luật "không trả lời được" đang đặt ở ba file (`EfCrmInboxQueries.cs`, `EfPageConversationReadStore.cs`, `ZaloReplyStateReader.cs`) và phải đổi cùng lúc.

**Cài đặt.** Mỗi tài khoản Zalo cá nhân có thêm: công tắc "Cho phép gửi từ CRM" (chỉ Admin), số tin đã gửi hôm nay, và nút "Mở lại" khi đang tạm dừng (chỉ Admin). Bật công tắc phải qua một hộp xác nhận nêu rủi ro tài khoản bị Zalo hạn chế. Bật, tắt và mở lại đều ghi vào nhật ký tài khoản Zalo hiện có.

## 5. Luồng gửi

```
Nhân viên bấm Gửi
  → CRM kiểm quyền, công tắc, máy sẵn sàng, hạn mức → tạo lượt "chờ máy"
  → CRM báo "có việc" cho máy đang hỏi chờ (không kèm nội dung)
  → máy rảnh: trang Zalo kiểm điều kiện, ghi mốc giờ → máy xin nhận lượt
  → CRM giao cho đúng một máy → lượt "đã nhận"
  → trang Zalo kiểm lại tài khoản, chat ẩn, một tab, hạn 10 giây → gọi Zalo một lần
  → báo kết quả
  → CRM ghi tin vào hội thoại, tên người gõ, người phụ trách nếu còn trống
```

**Tên trạng thái.** Trên màn chỉ có "Đang gửi". Trong tài liệu này, từ đây trở đi tách làm hai: **chờ máy** (chưa máy nào nhận) và **đã nhận** (một máy đang giữ, chưa có kết quả).

**Máy sẵn sàng.** Tiện ích chỉ hỏi chờ CRM khi đủ mọi điều kiện: có đúng một tab Zalo Web, đúng tài khoản đã ghép, đã biết danh sách chat ẩn, và trang có đủ những gì lời gọi cần (khoá phiên, địa chỉ dịch vụ, phiên bản, mã thiết bị). Thiếu một điều thì không hỏi chờ, nên CRM coi máy là chưa sẵn sàng. Tab còn mở nhưng phiên đã bị Zalo ngắt (có nơi khác đăng nhập) cũng là chưa sẵn sàng; tiện ích hiện chưa nhận ra việc này, dấu hiệu phải đo ở §11. CRM coi một máy là sẵn sàng trong 40 giây kể từ lúc lần hỏi gần nhất **bắt đầu**. **[đề xuất: 40 giây]**

**Hỏi chờ và nhận lượt là hai lời gọi riêng**
- Lần hỏi chờ chỉ trả lời "có việc" hoặc "không có việc", không bao giờ kèm nội dung. Trả lời bị mất hoặc tới muộn thì không mất gì.
- CRM chỉ báo "có việc" khi lượt đầu hàng đã nhận được ngay (đủ khoảng cách ở §8, tài khoản không có lượt nào "đã nhận").
- Máy đang bận lời gọi khác vẫn hỏi chờ để giữ trạng thái sẵn sàng, và nói rõ là đang bận. Khi đó CRM không báo việc, để tránh hỏi đi hỏi lại liên tục. Rảnh thì máy huỷ lần hỏi "đang bận", thử nhận lượt ngay, rồi mở lần hỏi mới ở trạng thái rảnh. Nếu không huỷ, tin kế tiếp có thể phải chờ tới 25 giây.
- Lời gọi nhận lượt là một yêu cầu ngắn, mang mã dùng một lần. Mỗi tài khoản có tối đa **một** lượt "đã nhận", dù có bao nhiêu máy.

**Hạn 10 giây.** Trang Zalo ghi mốc giờ **trước** khi máy xin nhận lượt, bằng cả đồng hồ chạy đều và giờ hệ thống. Ngay trước lời gọi Zalo, trong cùng một bước không chờ gì ở giữa, trang kiểm lại cả hai. Quá 10 giây ở một trong hai thì không gọi và báo "chưa gọi". Vì vậy máy ngủ giữa chừng rồi thức dậy không gửi tin cũ.

**Phần nền tiện ích bị tắt giữa chừng.** Mã dùng một lần và bước đang làm được lưu trước mỗi bước. Khi chạy lại, tiện ích không bao giờ gọi Zalo cho lượt cũ. Chưa chuyển lệnh sang trang thì báo "chưa gọi"; đã chuyển mà không có kết quả thì báo "không rõ". Phản hồi nhận lượt bị mất cũng xử lý như vậy: không gọi, báo "chưa gọi" theo mã dùng một lần. Nếu báo cáo này tới trước lời gọi nhận lượt thì CRM ghi nhớ mã và từ chối lời gọi nhận tới sau.

**Máy nào gửi.** Mọi máy đã ghép và đang sẵn sàng đều nhận được lượt. Đây là khác biệt có chủ đích với các lời gọi chủ động hiện có, vốn chỉ dành cho máy ghép mới nhất. Lý do: máy đang mở Zalo có thể không phải máy ghép sau cùng.

**Hạn của lượt gửi ở CRM [đề xuất]**
- Các lượt chờ của một tài khoản xếp hàng theo giờ bấm gửi. Một lượt "tới lượt" khi nó đứng đầu hàng và đã nhận được ngay.
- Khi có ít nhất một máy sẵn sàng và mọi máy sẵn sàng đều báo bận thì thời gian đó không tính vào 30 giây dưới đây.
- Tới lượt mà 30 giây không máy nào nhận: lượt đó **và mọi lượt đang chờ khác** của tài khoản chuyển "Chưa gửi".
- Lượt nào chờ quá 5 phút từ lúc bấm gửi cũng chuyển "Chưa gửi". Với giãn cách 10 giây ở §8, 5 phút đủ cho khoảng 25–30 khách khác nhau trong hàng chờ.
- Việc nhận, việc huỷ và việc hết hạn loại trừ nhau trong cơ sở dữ liệu: lượt đã hết hạn hoặc đã huỷ không bao giờ nhận được nữa.
- Tạm dừng, tắt công tắc, ngắt kết nối hay xoá dữ liệu: mọi lượt đang chờ chuyển "Chưa gửi" ngay. Lượt "đã nhận" vẫn chờ kết quả.
- Lúc giao lượt, CRM kiểm lại công tắc, tạm dừng, hạn mức và chat còn được nhận vào CRM. Chat không còn được nhận thì lượt chuyển "Chưa gửi" với lý do chung ở §6.
- Quá 45 giây từ lúc nhận mà không có báo cáo: chuyển "Chưa rõ". Báo cáo tới muộn vẫn được dùng theo §7.

**Hai loại thẻ.** Phiên đăng nhập CRM tạo, huỷ và xác nhận gửi lại. Thẻ thiết bị chỉ nhận lượt và báo kết quả của đúng kênh mình; không tạo được lượt.

**Thứ tự với các việc khác của tiện ích [đề xuất]**
- Gửi tin được ưu tiên hơn tin cũ, tên nhóm và kết bạn.
- Các việc đó chạy theo cặp "chuẩn bị" rồi "gọi", và trang chỉ có một chỗ chuẩn bị. Trên một máy, cặp của gửi tin và cặp của việc khác **loại trừ nhau theo cả hai chiều**: gửi tin chờ cặp đang chạy kết thúc, và việc khác không được "chuẩn bị" từ lúc gửi tin bắt đầu chuẩn bị tới lúc có kết quả hoặc không nhận được lượt. Phần nền tiện ích khởi động lại thì bỏ chặn. CRM từ chối thì đã muộn, vì việc khác chuẩn bị trước khi xin phép. Gửi tin không chờ khoảng cách 15 giây.
- Các việc khác giữ nguyên khoảng cách đang có giữa chúng với nhau. CRM không cấp phép cho chúng khi tài khoản có lượt "đã nhận", hoặc lần nhận gần nhất chưa đủ 15 giây, ở **bất kỳ máy nào**. CRM trả lý do "quá sớm" hiện có; tiện ích hẹn lại, không tính là lỗi.
- Lời gọi khác đang chạy ở **máy khác** không chặn gửi tin.

## 6. Gửi tới Zalo

Tham khảo zca-js 2.4.0 (giấy phép MIT, chỉ xem cách gọi, không nhúng thư viện). Chưa chạy thử, phải đo theo §11.

| | Chat cá nhân | Nhóm |
|---|---|---|
| Dịch vụ | `chat` | `group` |
| Đường dẫn | `POST /api/message/sms?nretry=0` | `POST /api/group/sendmsg?nretry=0` |
| Tham số | `message`, `clientId`, `imei`, `ttl: 0`, `toid` | `message`, `clientId`, `ttl: 0`, `visibility: 0`, `grid` |
| Trả về | `msgId` | `msgId` |

Tham số được mã hoá bằng khoá phiên và gửi trong `params`, cùng cách với lời mời kết bạn hiện có. `clientId` được lưu trong lượt gửi. Mỗi lượt gửi gọi Zalo **tối đa một lần**; không tự gọi lại trong bất kỳ trường hợp nào.

**Độ dài:** 1 đến 2.000 ký tự sau khi bỏ khoảng trắng hai đầu, kiểm ở cả CRM và giao diện. Không cắt, không tự chia tin. **[đề xuất, chỉnh theo số đo]**

**Kết quả**

| Tiện ích nhận được | Lượt gửi |
|---|---|
| Thành công kèm `msgId` | Đã gửi |
| Chưa gọi Zalo (hết hạn, đổi tài khoản, nhiều tab, chat không cho gửi) | Chưa gửi |
| Mã lỗi **đã đo** là chắc chắn không gửi | Chưa gửi; xem thêm §8 |
| Mã lỗi chưa đo | Chưa rõ, và tạm dừng theo §8 |
| Hết giờ, đứt mạng, không giải mã được, thiếu `msgId` | Chưa rõ |

Danh sách mã "chắc chắn không gửi" ban đầu **rỗng**, chỉ thêm mã đã đo (§11).

**Một lý do chung.** Chat ẩn, chat không còn được nhận vào CRM, và người nhận từ chối (mã đã đo) dùng cùng một mã lý do và cùng câu "Không gửi được vào chat này". Áp dụng cho báo cáo của tiện ích, phản hồi API, nhật ký và giao diện.

## 7. Ghi vào CRM

- **Một tin, một dòng.** Kết quả gửi và bản tin tiện ích thấy lại có thể tới theo thứ tự bất kỳ. Cả hai mang cùng mã tin Zalo và phải ra đúng một tin trong hội thoại, có tên người gõ.
- **Bằng chứng tới sau.** Mọi thay đổi dưới đây là cập nhật có điều kiện trên trạng thái hiện tại:

| Trạng thái hiện tại | Có `msgId`, hoặc thấy lại tin | Báo "chưa gọi" hoặc mã "chắc chắn không gửi" | Báo "không rõ" |
|---|---|---|---|
| Đã nhận | Đã gửi | Chưa gửi | Chưa rõ |
| Chưa rõ (kể cả quá 24 giờ) | Đã gửi | Chưa gửi | giữ nguyên |
| Chưa gửi, đã từng có máy nhận | Đã gửi | giữ nguyên | giữ nguyên |
| Đã gửi nhờ "Khách đã nhận" | giữ, gắn mã tin vào đúng dòng đó | giữ quyết định của nhân viên, ghi nhật ký | giữ nguyên |
| Đã đóng do "Gửi lại" | lượt cũ thành Đã gửi; khách nhận hai tin thì hội thoại hiện hai dòng | giữ nguyên | giữ nguyên |
| Đã gửi | giữ nguyên | giữ nguyên | giữ nguyên |

  Lượt chưa từng có máy nhận thì không khớp với bản tin nào.
- **Khớp bản tin thấy lại với lượt gửi.** Chỉ xét tin mà máy chủ xác định là do **chính tài khoản đó gửi đi**; tin của khách không bao giờ khớp, dù trùng nội dung. Thứ tự:
  1. Cùng mã tin Zalo.
  2. Cùng `clientId`, nếu số đo cho thấy mã này quay lại trong bản tin (`cliMsgId`).
  3. Cùng hội thoại, cùng nội dung, và giờ Zalo ghi trên tin nằm trong khoảng từ 5 giây trước tới 60 giây sau lúc nhận lượt. **[đề xuất]** Cách này chỉ dùng cho lượt "Chưa rõ", "Khách đã nhận" hoặc "đã đóng do Gửi lại", khi nội dung tạm còn, và khi hội thoại không có lượt nào "đã nhận". Nhiều lượt cùng khớp thì lấy lượt được nhận sớm nhất.
- Một bản tin thuộc tối đa một lượt, một lượt có tối đa một bản tin. Nếu báo cáo có `msgId` tới sau và khác với tin đã khớp theo nội dung thì `msgId` thắng, tin kia trở lại là tin thường.
- **Khớp cả bản tin đã tới trước.** Bản tin có thể vào CRM trước khi lượt thành "Chưa rõ", và lần gửi lại bản tin đó bị bỏ như tin trùng. Vì vậy mỗi khi một lượt thành "Chưa rõ", hoặc lượt "đã nhận" của hội thoại được chốt, CRM phải khớp lại với các bản tin **đã lưu** chưa thuộc lượt nào.
- **Người phụ trách:** chỉ ghi khi lượt chuyển sang "Đã gửi" và hội thoại chưa có người phụ trách, kể cả tên cũ dạng chữ. Hai người gửi gần nhau thì lượt thành công trước được ghi. Hội thoại đã được gán tay hoặc tự chia thì giữ nguyên.
- **Trạng thái hội thoại** sau khi gửi: "Đã trả lời", số chưa đọc về 0, như các kênh khác.
- **Nội dung tạm** được mã hoá trong lượt gửi. Xoá ngay khi "Đã gửi" bằng `msgId` hoặc bản tin thấy lại. Các trường hợp khác giữ tối đa 24 giờ từ lúc bấm gửi, để lấy lại chữ và để khớp tin. Nhật ký máy chủ không ghi nội dung tin hay mã Zalo của khách.
- **Xoá dữ liệu.** Xoá lịch sử và xoá toàn bộ của một tài khoản phải xoá mọi lượt gửi của tài khoản, tìm theo tài khoản chứ không chỉ theo hội thoại. Giữ lại hai thứ không có nội dung: số lượt đã dùng theo ngày và trạng thái tạm dừng. Nếu không, xoá rồi ghép lại sẽ thành cách vượt hạn mức.
- **Ngắt kết nối hoặc xoá dữ liệu** thì công tắc của tài khoản tự tắt; ghép lại phải do Admin bật lại. Tài khoản đang xoá hoặc đã ngắt thì không tạo được lượt.
- **Hội thoại trống.** Việc dọn hội thoại trống hiện có phải bỏ qua hội thoại đã có lượt gửi, để không xoá mất lượt đang chờ hoặc chưa rõ.

## 8. Hạn mức và dừng an toàn

**Hạn mức [đề xuất]:** hai lần nhận lượt liên tiếp của cùng tài khoản cách nhau ít nhất **10 giây** khi là hai hội thoại khác nhau, và 3 giây khi vẫn là một hội thoại; tính ở CRM từ lúc nhận lượt trước, chung cho mọi máy và mọi nhân viên; tối đa 200 lượt được nhận mỗi ngày mỗi tài khoản, theo ngày Việt Nam. Khi bấm gửi, CRM cộng cả các lượt đang chờ để từ chối sớm. Các số này chỉnh được trong cấu hình máy chủ. Hàng chờ vẫn theo đúng thứ tự bấm gửi: tin bấm trước đi trước, không có tin nào chen lên vì khác giãn cách. Mốc 10 giây do chủ dự án chốt, để hai nhân viên chăm hai khách bằng một tài khoản không gửi sát nhau; trong lúc chờ, người gõ thấy còn khoảng bao nhiêu giây. Các số còn lại là số tự đặt, không phải mức Zalo công bố. Hạn mức này tách khỏi mức 60/giờ và 200/ngày của các lời gọi khác, để chat không ăn hết lượt của tin cũ và ngược lại. Không giới hạn giờ trong ngày, vì mỗi tin do một người bấm gửi.

**Tạm dừng gửi của một tài khoản**

| Việc xảy ra | Phản ứng |
|---|---|
| Mã lỗi đã đo là của riêng một người nhận (bị chặn, không còn trong nhóm…) | chỉ tin đó "Chưa gửi" |
| Mọi mã lỗi khác từ Zalo khi gửi tin | tin đó "Chưa rõ" nếu mã chưa đo; tạm dừng gửi của tài khoản; đặt cả dừng an toàn chung hiện có để các việc khác cũng dừng |
| Ba lượt liên tiếp của tài khoản kết thúc là "Chưa rõ" | tạm dừng gửi của tài khoản |
| Việc khác (tin cũ, kết bạn…) gặp **lỗi Zalo** làm bật dừng an toàn chung | tạm dừng gửi của tài khoản |
| Dừng an toàn chung bật vì lý do khác (không rõ kết quả, chưa bàn giao) | không ảnh hưởng gửi tin |

- **Hai trạng thái tách nhau, mỗi bên một chỗ gỡ.** Gửi tin chỉ nhìn "tạm dừng gửi" của tài khoản. Admin bấm "Mở lại" trong Cài đặt là gửi được ngay, dù dừng an toàn chung còn bật. Dừng an toàn chung vẫn gỡ trong tiện ích, trên máy ghép mới nhất, như hiện nay; "Mở lại" không đụng tới nó. **[đề xuất]**
- Danh sách mã "của riêng một người nhận" ban đầu **rỗng** và chỉ thêm mã đã đo (§11).
- Vì danh sách này rỗng lúc đầu, khách đầu tiên đã chặn tài khoản sẽ làm tài khoản tạm dừng. Do đó mục đo 5 phải làm trước khi bật rộng.
- Mở lại không tự gửi tin nào.

**Công tắc tổng ở máy chủ**, cùng kiểu với kết bạn: **tắt** (mặc định), **chỉ chat thử** (chỉ các hội thoại ghi trong cấu hình), **bật**. Gửi được khi cả công tắc tổng và công tắc của tài khoản đều cho phép.

## 9. Ràng buộc không được vi phạm

1. Không có lượt gửi nào nếu không có một nhân viên đã đăng nhập, đủ vai trò, bấm gửi. Tin hẹn giờ và tự động cho kênh này vẫn bị chặn ở máy chủ.
2. Một lượt gửi gọi Zalo tối đa một lần, trên tối đa một máy.
3. "Chưa gửi" chỉ dùng khi chắc chắn chưa tới khách. Có nghi ngờ thì là "Chưa rõ".
4. Chỉ gửi vào hội thoại đã có của đúng tài khoản, và chat đó đang được nhận vào CRM. Mã người nhận do máy chủ lấy từ hội thoại, không nhận từ trình duyệt.
5. Chat ẩn không bao giờ được gửi vào. Tiện ích kiểm ngay trước khi gọi Zalo. CRM và nhân viên chỉ thấy lý do chung ở §6, không biết là do chat ẩn.
6. Đổi tài khoản Zalo trong trang giữa chừng thì không gửi.
7. Khoá phiên, cookie, mã thiết bị không rời trang Zalo.
8. Zalo OA, Messenger, nhận tin, kết bạn và tin cũ giữ nguyên hành vi, trừ thứ tự ưu tiên và khoảng cách sau khi gửi tin ở §5.
9. Lần hỏi chờ không giữ giao dịch hay kết nối cơ sở dữ liệu trong lúc chờ.
10. Một lần `fetch` của phần nền tiện ích phải có phản hồi trong 30 giây, nếu không Chrome có thể tắt phần nền.

## 10. Tiêu chí nghiệm thu đợt 1

| # | Điều kiện | Kết quả phải thấy |
|---|---|---|
| AC1 | Người gõ ở máy B không mở Zalo; máy A đang sẵn sàng | tin tới Zalo giả lập đúng một lần, trong 5 giây ở 95% số lần, kể cả khi tin này được bấm ngay sau khi tin trước của cùng hội thoại vừa gửi xong; tin cho khách khác thì theo AC48 |
| AC2 | Không máy nào sẵn sàng | API từ chối, 0 lượt gửi được tạo, ô soạn khoá, chữ còn nguyên |
| AC3 | Đóng tab Zalo | ô soạn khoá trong 60 giây |
| AC4 | Máy đang rảnh tắt đúng lúc bấm gửi, chưa nhận lượt; có thêm hai tin ở hội thoại khác cùng chờ | cả ba "Chưa gửi" trong 35 giây tính từ lúc tới lượt (thêm tối đa 10 giây nếu tài khoản vừa gửi cho khách khác); máy mở lại không gửi tin nào |
| AC5 | Hai máy cùng sẵn sàng, 30 lượt bấm cùng lúc ở 30 hội thoại | mỗi lượt đúng một lời gọi Zalo; không lúc nào có hai lượt "đã nhận"; hai lần nhận cách nhau từ 10 giây |
| AC6 | Huỷ và nhận lượt xảy ra cùng lúc | hoặc huỷ và 0 lời gọi, hoặc gửi và báo không huỷ được |
| AC7 | Zalo nhận tin nhưng phản hồi bị mất | "Chưa rõ", không tự gửi lại; thấy lại tin thì thành "Đã gửi" |
| AC8 | Kết quả và bản tin thấy lại tới theo cả hai thứ tự | một dòng tin, có tên người gõ |
| AC9 | Bấm gửi hai lần, hoặc trình duyệt gửi lại cùng yêu cầu | một lượt gửi |
| AC10 | Minh rồi Hà gửi vào hội thoại chưa có người phụ trách | người phụ trách là Minh, cả hai tin ghi đúng người gõ |
| AC11 | Minh gửi thất bại, Hà gửi thành công | người phụ trách là Hà |
| AC12 | Hội thoại đã gán cho Lan, Minh gửi thành công | người phụ trách vẫn là Lan |
| AC13 | Vai trò không được chăm sóc, thẻ thiết bị, hoặc công tắc đang tắt | bị từ chối ở máy chủ, 0 lời gọi Zalo |
| AC14 | Người không phải Admin bật công tắc hoặc mở lại | bị từ chối |
| AC15 | Chat vừa chuyển sang ẩn | 0 lời gọi Zalo; báo cáo, phản hồi API và chữ trên màn giống hệt trường hợp chat không còn được nhận |
| AC16 | Đổi tài khoản Zalo, hoặc mở tab Zalo thứ hai, sau khi nhận lượt | 0 lời gọi Zalo, "Chưa gửi" |
| AC17 | Tin thứ 201 trong ngày; hai tin liền nhau ở cùng một hội thoại, cách nhau dưới 3 giây | tin 201 bị từ chối; tin thứ hai chờ đủ 3 giây |
| AC18 | Zalo trả mã chưa đo | tin đó "Chưa rõ", dừng an toàn chung bật, tài khoản tạm dừng, lượt sau bị từ chối; Admin mở lại thì gửi được ngay, dù dừng an toàn chung còn bật |
| AC19 | Đang lấy tin cũ hoặc kết bạn thì có tin cần gửi | tin gửi ngay sau khi cặp chuẩn bị và gọi đang chạy kết thúc; việc cũ chạy tiếp, không bị tính lỗi. Chiều ngược lại: tới giờ lấy tin cũ khi gửi tin đang chờ nhận lượt thì tin vẫn gửi được |
| AC20 | Tin 2.000 và 2.001 ký tự, có dấu, biểu tượng cảm xúc, xuống dòng | 2.000 gửi nguyên văn; 2.001 bị từ chối trước khi tạo lượt |
| AC21 | Hẹn giờ tin cho hội thoại Zalo cá nhân | vẫn bị từ chối |
| AC22 | Xoá lịch sử tài khoản có lượt gửi, đã dùng 200 lượt và đang tạm dừng, rồi ghép lại | không còn lượt gửi nào của tài khoản; số đã dùng và tạm dừng vẫn còn; công tắc đang tắt |
| AC23 | Tin "Chưa rõ", nhân viên bấm "Khách đã nhận", sau đó tiện ích thấy lại tin | hội thoại mở khoá; một dòng tin; người phụ trách là người đã gõ |
| AC24 | Tin "Chưa rõ" quá 24 giờ | hội thoại mở khoá, nội dung lưu tạm đã xoá, 0 lời gọi Zalo thêm |
| AC25 | Bộ test hiện có của Zalo OA, Messenger, nhận tin, kết bạn, tin cũ | đạt như trước |
| AC26 | Máy nhận lượt rồi ngủ hoặc bị treo quá 10 giây; thử riêng từng đồng hồ | 0 lời gọi Zalo; cuối cùng là "Chưa gửi" (có thể hiện "Chưa rõ" trước khi báo cáo tới) |
| AC27 | Phần nền tiện ích bị tắt: trước khi chuyển lệnh sang trang; sau khi chuyển mà chưa có kết quả | cuối cùng lần lượt là "Chưa gửi" và "Chưa rõ"; chạy lại không gọi Zalo cho lượt cũ |
| AC28 | Phản hồi của lần hỏi chờ, hoặc của lần nhận lượt, bị mất | mất lần hỏi: lượt vẫn chờ và nhận được ở lần sau; mất lần nhận: 0 lời gọi Zalo |
| AC29 | Bản tin thấy lại vào CRM trước khi lượt thành "Chưa rõ" | lượt tự thành "Đã gửi", một dòng tin |
| AC30 | Hai người cùng bấm "Gửi lại"; hoặc một người "Gửi lại", một người "Khách đã nhận" | một việc có hiệu lực, tối đa một lượt mới; người kia thấy "Tin này đã được xử lý" |
| AC31 | Báo cáo muộn cho từng ô của bảng trạng thái ở §7 | đúng như bảng |
| AC32 | Hai lượt cùng nội dung trong một hội thoại, một lượt "Chưa rõ" đã gửi lại, một bản tin thấy lại; và khách nhắn đúng câu đó trong 60 giây | bản tin gắn đúng một lượt; lượt có `msgId` luôn giữ đúng tin của nó; tin của khách vẫn là tin của khách |
| AC33 | Ba lượt liên tiếp "Chưa rõ" | tài khoản tạm dừng, lượt sau bị từ chối |
| AC34 | Tin cũ hoặc kết bạn gặp lỗi Zalo; rồi thử dừng an toàn chung vì "không rõ kết quả" | trường hợp đầu gửi tin tạm dừng; trường hợp sau vẫn gửi được |
| AC35 | Công tắc tổng "tắt", "chỉ chat thử" | tắt: từ chối mọi hội thoại; chỉ chat thử: chỉ hội thoại trong cấu hình gửi được |
| AC36 | Tạm dừng, tắt công tắc, ngắt kết nối hoặc xoá dữ liệu khi có lượt đang chờ | lượt đang chờ không bao giờ được nhận; 0 lời gọi Zalo |
| AC37 | Vừa gửi tin ở máy B, máy A (máy ghép mới nhất) xin lấy tin cũ | bị từ chối "quá sớm" tới khi đủ 15 giây; dừng an toàn chung không bật |
| AC38 | Phiên Zalo Web bị ngắt vì đăng nhập nơi khác, tab vẫn mở | CRM coi máy là chưa sẵn sàng trong 60 giây |
| AC39 | Sau khi "Đã gửi"; sau 24 giờ với trạng thái khác; tìm trong nhật ký máy chủ | không còn nội dung tạm; nhật ký không có nội dung hay mã Zalo của khách |
| AC40 | Tin "Chưa gửi" khi ô soạn đã có chữ mới | chữ mới còn nguyên; chữ cũ lấy lại được bằng nút |
| AC41 | Hội thoại chưa có tin nào, có lượt gửi, rồi chat rời danh sách | hội thoại và lượt gửi còn nguyên |
| AC42 | Bật gửi cho một tài khoản cá nhân | huy hiệu nguồn, bộ lọc và bảng khách vẫn là Zalo cá nhân |
| AC43 | 50 máy cùng hỏi chờ, không có việc | không máy nào giữ giao dịch hay kết nối cơ sở dữ liệu trong lúc chờ; mọi lần hỏi có phản hồi trong 30 giây |
| AC44 | Máy bận 60 giây với việc khác trong khi có tin chờ | máy vẫn được coi là sẵn sàng; tin không bị "Chưa gửi" mà gửi khi máy rảnh; số lần hỏi chờ không quá 5 lần trong 60 giây |
| AC45 | Hàng chờ dài hơn 5 phút | lượt quá 5 phút thành "Chưa gửi", 0 lời gọi Zalo cho các lượt đó; các lượt trước vẫn gửi bình thường |
| AC46 | Báo "chưa gọi" tới CRM trước lời gọi nhận lượt mang cùng mã | lời gọi nhận bị từ chối; lượt vẫn chờ, máy khác nhận được |
| AC47 | Chat thôi được nhận vào CRM khi lượt đang chờ | lượt "Chưa gửi" với lý do chung, 0 lời gọi Zalo |
| AC48 | Hai nhân viên bấm gửi cho hai khách khác nhau của cùng một tài khoản, cách nhau dưới 10 giây | tin bấm trước đi trước; tin sau được nhận sau tin trước từ 10 giây, dù ở máy nào; trong lúc chờ, trạng thái cho biết còn khoảng bao nhiêu giây; hai tài khoản khác nhau không phải chờ nhau |

## 11. Đo trên Zalo thật trước khi bật

Chỉ dùng tài khoản và nhóm của chính trung tâm, công tắc tổng ở mức **chỉ chat thử**. Kết quả đo không chứa nội dung tin hay mã Zalo.

1. **Mở một tài khoản trên Zalo Web ở hai máy.** zca-js có tín hiệu riêng cho việc có kết nối khác vừa mở, nên có thể máy trước bị đẩy ra. Thiết kế chạy được cả hai trường hợp; kết quả quyết định hướng dẫn vận hành (mỗi tài khoản nên có một máy cố định mở Zalo). Ghi lại dấu hiệu khi phiên bị ngắt: theo zca-js là lệnh 3000, hoặc kết nối đóng với mã 3000 hay 3003. AC38 dựa vào dấu hiệu này.
2. Gửi chữ cho cá nhân và nhóm: phản hồi có `msgId`, và mã đó trùng mã trong bản tin thấy lại.
3. `clientId` có quay lại trong bản tin dưới tên `cliMsgId` không.
4. Độ dài tối đa của tin; xuống dòng và biểu tượng cảm xúc có giữ nguyên không.
5. Mã lỗi khi bị người nhận chặn, khi người nhận không nhận tin người lạ, khi đã rời nhóm, khi nhóm chỉ cho trưởng nhóm gửi. Với mỗi mã, kiểm trên điện thoại người nhận xem tin có tới không; chỉ mã chắc chắn không tới mới vào danh sách ở §6.
6. Thời gian từ lúc bấm gửi tới lúc điện thoại nhận.

Mục 1 đo được ngay, không cần chờ code. Mục 2 không đạt (không có `msgId`, hoặc mã không trùng) thì dừng lại và sửa §7 trước khi bật.

**Thứ tự triển khai:** cập nhật CRM trước, công tắc tổng tắt; cập nhật tiện ích trên các máy; đo; bật cho một tài khoản của trung tâm trong vài ngày; rồi mới bật cho các tài khoản khác.

## 12. Đợt 2: ảnh (định hướng, chưa phải đặc tả)

- jpg, png, webp; mỗi lần gửi một ảnh, có thể kèm chữ.
- Theo zca-js: tải ảnh lên dịch vụ `file` theo từng phần, nhận `photoId` và địa chỉ ảnh, rồi một lời gọi để gửi.
- Ảnh nằm tạm ở CRM, chỉ máy đã nhận lượt tải được, xoá sau khi chốt.
- Đợt 1 chỉ cần chừa chỗ: lượt gửi có loại nội dung, hiện chỉ có "chữ". Không làm trước phần nào khác.

## 13. Rủi ro

- **Tài khoản bị Zalo hạn chế hoặc khoá.** zca-js cảnh báo rõ việc này. Hạn mức và dừng an toàn làm giảm rủi ro, không loại bỏ được.
- **Chiều nhận cũng cần Zalo đang mở.** Không máy nào mở thì tin khách chưa vào CRM ngay. Muốn trực cả ngày thì cần một máy luôn mở Zalo Web của tài khoản đó.
- **Người khác nói dưới tên chủ tài khoản.** Khách không biết ai gõ. CRM luôn ghi người gõ; chủ tài khoản cần được báo trước khi Admin bật.
- **Zalo đổi lời gọi:** mã chưa đo thì "Chưa rõ" và tạm dừng, không lặp.
- **Zalo Web bị mở trên nhiều máy** có thể làm trạng thái chập chờn; xem mục đo 1.
- **Khớp theo nội dung có thể nhầm** khi cùng một câu được gửi bằng tay trên điện thoại trong vòng một phút quanh lượt "Chưa rõ". Nếu `clientId` quay lại trong bản tin thì bỏ cách khớp này.
- **Chat nhiều làm việc khác chậm lại**, vì tin cũ và kết bạn phải chờ 15 giây sau mỗi tin gửi.

## 14. Để người làm quyết

- Tên bảng, cột, API. Nên tạo **bảng lượt gửi riêng** thay vì dùng lại bảng của Zalo OA: việc hết hạn của bảng đó quét mọi tài khoản, và luật trạng thái ở đây khác.
- Kế hoạch phải liệt kê mọi đường tự động và AI có thể gọi dịch vụ gửi tin, và chỉ ra chỗ chặn từng đường (ràng buộc 1).
- Cách đánh thức lần hỏi chờ khi có tin mới, miễn đạt AC1 và ràng buộc 9.
- Cách giao diện biết kết quả, miễn trạng thái đổi trên màn trong 3 giây sau khi CRM có kết quả.
- Chữ chi tiết và vị trí trên màn. Mô tả tiện ích, README và dòng "CRM chỉ nhận tin của tài khoản này" phải sửa cho đúng.
- Thứ tự giao đề xuất: (1) CRM: lượt gửi, luật, API; (2) tiện ích: hỏi chờ và gọi Zalo; (3) giao diện hộp thư và Cài đặt; (4) đo thật rồi bật.
