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
| **2. Tiện ích hỏi chờ CRM (đã chọn)** | Một đường cho mọi trường hợp; không cần hạ tầng mới; biết Zalo tắt sau khoảng nửa phút | CRM giữ một kết nối chờ cho mỗi máy |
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
| Admin chưa bật | Tài khoản này chưa bật gửi từ CRM; giữ hướng dẫn "Trả lời trong Zalo" và nút Mở Zalo Web hiện có | ẩn |
| Hết hạn mức ngày | Tài khoản này đã gửi đủ số tin hôm nay | khoá |
| Đang tạm dừng (§8) | Lý do, và "Admin mở lại trong Cài đặt" | khoá |
| Người khác phụ trách | thêm "Minh đang phụ trách" | mở |

Trạng thái tự cập nhật khi hội thoại đang mở; máy tắt thì ô soạn khoá trong tối đa 60 giây.

**Trạng thái một tin**

| Trạng thái | Ý nghĩa | Nhân viên làm được |
|---|---|---|
| Đang gửi | CRM đã nhận, đang chờ máy hoặc chờ Zalo | Huỷ, chỉ khi chưa máy nào nhận |
| Đã gửi | Zalo trả mã tin, hoặc CRM thấy lại chính tin đó | — |
| Chưa gửi | chắc chắn khách chưa nhận: không máy nào nhận trong 30 giây, bị huỷ, hoặc Zalo từ chối | Chữ trở lại ô soạn, sửa rồi gửi lại |
| Chưa rõ | máy đã nhận nhưng không có kết quả chắc chắn | Kiểm tra trên Zalo rồi chọn "Khách đã nhận" hoặc "Gửi lại" |

- Mỗi hội thoại chỉ có một tin đang gửi hoặc chưa rõ. Muốn gửi tin tiếp thì chờ tin trước có kết quả. Đây là quy tắc đang dùng cho Zalo OA.
- **Gỡ một tin "Chưa rõ" [đề xuất]:**
  - "Khách đã nhận": tính là "Đã gửi", ghi tên người xác nhận. Người phụ trách và trạng thái hội thoại đổi như một tin gửi thành công của người đã gõ.
  - "Gửi lại": gửi đúng nội dung cũ, sau khi nhân viên xác nhận khách có thể nhận hai lần. Tin cũ được đóng.
  - Sau 24 giờ không ai xử lý: hội thoại tự mở khoá, tin vẫn ghi là "Chưa rõ", nội dung đã bị xoá nên không gửi lại được.
- Ô soạn đã có chữ mới thì chữ của tin "Chưa gửi" không ghi đè; nó hiện ở tin lỗi kèm nút "Đưa vào ô soạn". **[đề xuất]**
- Tin gửi thẳng trên điện thoại hoặc Zalo Web hiện như hiện nay, không gắn tên nhân viên.
- Mẫu trả lời nhanh dùng được như Zalo OA. Nút hẹn giờ không hiện.

**Cài đặt.** Mỗi tài khoản Zalo cá nhân có thêm: công tắc "Cho phép gửi từ CRM" (chỉ Admin), số tin đã gửi hôm nay, và nút "Mở lại" khi đang tạm dừng (chỉ Admin). Bật công tắc phải qua một hộp xác nhận nêu rủi ro tài khoản bị Zalo hạn chế. Bật, tắt và mở lại đều ghi vào nhật ký tài khoản Zalo hiện có.

## 5. Luồng gửi

```
Nhân viên bấm Gửi
  → CRM kiểm quyền, công tắc, máy sẵn sàng, hạn mức → tạo lượt gửi "chờ máy"
  → một máy đang hỏi chờ nhận lượt (đúng một máy) → lượt "đang gửi"
  → tiện ích kiểm lại tài khoản, chat ẩn, một tab, hạn → gọi Zalo một lần
  → báo kết quả
  → CRM ghi tin vào hội thoại, tên người gõ, người phụ trách nếu còn trống
```

**Máy sẵn sàng.** Tiện ích chỉ hỏi chờ CRM khi đủ mọi điều kiện: có đúng một tab Zalo Web, đúng tài khoản đã ghép, đã biết danh sách chat ẩn, và trang có đủ những gì lời gọi cần (khoá phiên, địa chỉ dịch vụ, phiên bản, mã thiết bị). Thiếu một điều thì không hỏi chờ, nên CRM coi như Zalo chưa mở. Tab còn mở nhưng phiên đã bị Zalo ngắt (có nơi khác đăng nhập) cũng là chưa sẵn sàng. CRM coi một máy là sẵn sàng khi nó đang hỏi chờ hoặc vừa hỏi trong 40 giây gần nhất. **[đề xuất: 40 giây]**

**Máy nào gửi.** Mọi máy đã ghép và đang sẵn sàng đều nhận được lượt. Đây là khác biệt có chủ đích với các lời gọi chủ động hiện có, vốn chỉ dành cho máy ghép mới nhất. Lý do: máy đang mở Zalo có thể không phải máy ghép sau cùng.

**Hạn của lượt gửi [đề xuất]**
- Quá 30 giây chưa máy nào nhận: chuyển "Chưa gửi". Việc nhận và việc hết hạn loại trừ nhau trong cơ sở dữ liệu: lượt đã hết hạn hoặc đã huỷ không bao giờ nhận được nữa.
- Máy đã nhận phải gọi Zalo trong 10 giây; quá hạn thì không gọi và báo "chưa gửi".
- Quá 45 giây từ lúc nhận mà không có báo cáo: chuyển "Chưa rõ". Báo cáo tới muộn vẫn được dùng để chốt lượt.

**Hai loại thẻ.** Phiên đăng nhập CRM tạo, huỷ và xác nhận gửi lại. Thẻ thiết bị chỉ nhận lượt và báo kết quả của đúng kênh mình; không tạo được lượt.

**Thứ tự với các việc khác của tiện ích [đề xuất].** Gửi tin được ưu tiên hơn tin cũ, tên nhóm và kết bạn. Nó chỉ chờ lời gọi đang chạy dở kết thúc, không chờ khoảng cách 15 giây. Các việc khác giữ nguyên khoảng cách đang có giữa chúng với nhau, và phải cách lần gửi tin gần nhất ít nhất 15 giây.

## 6. Gửi tới Zalo

Tham khảo zca-js 2.4.0 (giấy phép MIT, chỉ xem cách gọi, không nhúng thư viện). Chưa chạy thử, phải đo theo §11.

| | Chat cá nhân | Nhóm |
|---|---|---|
| Dịch vụ | `chat` | `group` |
| Đường dẫn | `POST /api/message/sms?nretry=0` | `POST /api/group/sendmsg?nretry=0` |
| Tham số | `message`, `clientId`, `imei`, `ttl: 0`, `toid` | `message`, `clientId`, `ttl: 0`, `visibility: 0`, `grid` |
| Trả về | `msgId` | `msgId` |

Tham số được mã hoá bằng khoá phiên và gửi trong `params`, cùng cách với lời mời kết bạn hiện có. Mỗi lượt gửi gọi Zalo **tối đa một lần**; không tự gọi lại trong bất kỳ trường hợp nào.

**Độ dài:** 1 đến 2.000 ký tự sau khi bỏ khoảng trắng hai đầu, kiểm ở cả CRM và giao diện. Không cắt, không tự chia tin. **[đề xuất, chỉnh theo số đo]**

**Kết quả**

| Tiện ích nhận được | Lượt gửi |
|---|---|
| Thành công kèm `msgId` | Đã gửi |
| Không gọi Zalo (hết hạn, đổi tài khoản, nhiều tab, chat không cho gửi) | Chưa gửi |
| Zalo trả mã lỗi | Chưa gửi; xem thêm §8 |
| Hết giờ, đứt mạng, không giải mã được, thiếu `msgId` | Chưa rõ |

## 7. Ghi vào CRM

- **Một tin, một dòng.** Kết quả gửi và bản tin tiện ích thấy lại có thể tới theo thứ tự bất kỳ. Cả hai mang cùng mã tin Zalo và phải ra đúng một tin trong hội thoại, có tên người gõ.
- **Tin "Chưa rõ" tự được chốt** khi tiện ích thấy lại nó. Ưu tiên khớp theo mã phía máy gửi (`clientId`) nếu số đo cho thấy mã này quay lại trong bản tin (`cliMsgId`). Nếu không thì khớp theo hội thoại, nội dung và thời gian như Zalo OA. Tin đã được xác nhận bằng tay mà sau đó tiện ích mới thấy lại thì vẫn chỉ là một dòng.
- **Người phụ trách:** chỉ ghi khi lượt chuyển sang "Đã gửi" và hội thoại chưa có người phụ trách, kể cả tên cũ dạng chữ. Hai người gửi gần nhau thì lượt thành công trước được ghi. Hội thoại đã được gán tay hoặc tự chia thì giữ nguyên.
- **Trạng thái hội thoại** sau khi gửi: "Đã trả lời", số chưa đọc về 0, như các kênh khác.
- **Nội dung chờ gửi** được mã hoá trong lượt gửi, xoá khi lượt đã chốt. Lượt "Chưa rõ" giữ tối đa 24 giờ. Nhật ký máy chủ không ghi nội dung tin hay mã Zalo của khách.
- Xoá lịch sử và xoá toàn bộ của một tài khoản phải xoá cả lượt gửi. Tài khoản đang xoá hoặc đã ngắt thì không tạo được lượt, và lượt đang chờ bị huỷ.

## 8. Hạn mức và dừng an toàn

**Hạn mức [đề xuất]:** hai tin của cùng tài khoản cách nhau ít nhất 3 giây; tối đa 200 tin mỗi ngày mỗi tài khoản, theo ngày Việt Nam. Cả hai chỉnh được trong cấu hình máy chủ. Đây là số tự đặt, không phải mức Zalo công bố. Hạn mức này tách khỏi mức 60/giờ và 200/ngày của các lời gọi khác, để chat không ăn hết lượt của tin cũ và ngược lại. Không giới hạn giờ trong ngày, vì mỗi tin do một người bấm gửi.

**Tạm dừng gửi của một tài khoản**

| Việc xảy ra | Phản ứng |
|---|---|
| Mã lỗi đã biết là của riêng một người nhận (bị chặn, không còn trong nhóm…) | chỉ tin đó "Chưa gửi" |
| Mã lỗi khác từ Zalo khi gửi tin | tạm dừng gửi của tài khoản; đặt cả dừng an toàn chung hiện có để các việc khác cũng dừng |
| Ba lượt "Chưa rõ" liên tiếp | tạm dừng gửi của tài khoản |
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
5. Chat ẩn không bao giờ được gửi vào. Tiện ích kiểm ngay trước khi gọi Zalo. CRM và nhân viên chỉ thấy lý do chung "Không gửi được vào chat này", không biết là do chat ẩn.
6. Đổi tài khoản Zalo trong trang giữa chừng thì không gửi.
7. Khoá phiên, cookie, mã thiết bị không rời trang Zalo.
8. Zalo OA, Messenger, nhận tin, kết bạn và tin cũ giữ nguyên hành vi, trừ thứ tự ưu tiên ở §5.
9. Lần hỏi chờ không giữ giao dịch hay kết nối cơ sở dữ liệu trong lúc chờ.
10. Một lần `fetch` của phần nền tiện ích phải có phản hồi trong 30 giây, nếu không Chrome có thể tắt phần nền.

## 10. Tiêu chí nghiệm thu đợt 1

| # | Điều kiện | Kết quả phải thấy |
|---|---|---|
| AC1 | Người gõ ở máy B không mở Zalo; máy A đang sẵn sàng | tin tới Zalo giả lập đúng một lần, trong 5 giây ở 95% số lần |
| AC2 | Không máy nào sẵn sàng | API từ chối, 0 lượt gửi được tạo, ô soạn khoá, chữ còn nguyên |
| AC3 | Đóng tab Zalo | ô soạn khoá trong 60 giây |
| AC4 | Máy tắt đúng lúc bấm gửi, chưa nhận lượt | "Chưa gửi" sau 30 giây; máy mở lại không gửi tin đó |
| AC5 | Hai máy cùng sẵn sàng, 50 lượt gửi | mỗi lượt đúng một lời gọi Zalo |
| AC6 | Huỷ và nhận lượt xảy ra cùng lúc | hoặc huỷ và 0 lời gọi, hoặc gửi và báo không huỷ được |
| AC7 | Zalo nhận tin nhưng phản hồi bị mất | "Chưa rõ", không tự gửi lại; thấy lại tin thì thành "Đã gửi" |
| AC8 | Kết quả và bản tin thấy lại tới theo cả hai thứ tự | một dòng tin, có tên người gõ |
| AC9 | Bấm gửi hai lần, hoặc trình duyệt gửi lại cùng yêu cầu | một lượt gửi |
| AC10 | Minh rồi Hà gửi vào hội thoại chưa có người phụ trách | người phụ trách là Minh, cả hai tin ghi đúng người gõ |
| AC11 | Minh gửi thất bại, Hà gửi thành công | người phụ trách là Hà |
| AC12 | Hội thoại đã gán cho Lan, Minh gửi thành công | người phụ trách vẫn là Lan |
| AC13 | Vai trò không được chăm sóc, thẻ thiết bị, hoặc công tắc đang tắt | bị từ chối ở máy chủ, 0 lời gọi Zalo |
| AC14 | Người không phải Admin bật công tắc hoặc mở lại | bị từ chối |
| AC15 | Chat vừa chuyển sang ẩn | 0 lời gọi Zalo; phản hồi không để lộ là chat ẩn |
| AC16 | Đổi tài khoản Zalo, hoặc mở tab Zalo thứ hai, sau khi nhận lượt | 0 lời gọi Zalo, "Chưa gửi" |
| AC17 | Tin thứ 201 trong ngày; hai tin cách nhau dưới 3 giây | tin 201 bị từ chối; tin thứ hai chờ đủ 3 giây |
| AC18 | Zalo trả mã lạ | tin đó "Chưa gửi", tài khoản tạm dừng, lượt sau bị từ chối; Admin mở lại thì gửi được ngay, dù dừng an toàn chung còn bật |
| AC19 | Đang lấy tin cũ hoặc kết bạn thì có tin cần gửi | tin gửi ngay sau lời gọi đang chạy; việc cũ chạy tiếp, không bị tính lỗi |
| AC20 | Tin 2.000 và 2.001 ký tự, có dấu, biểu tượng cảm xúc, xuống dòng | 2.000 gửi nguyên văn; 2.001 bị từ chối trước khi tạo lượt |
| AC21 | Hẹn giờ tin cho hội thoại Zalo cá nhân | vẫn bị từ chối |
| AC22 | Xoá lịch sử tài khoản có lượt gửi | không còn lượt gửi nào của tài khoản |
| AC23 | Tin "Chưa rõ", nhân viên bấm "Khách đã nhận", sau đó tiện ích thấy lại tin | hội thoại mở khoá; một dòng tin; người phụ trách là người đã gõ |
| AC24 | Tin "Chưa rõ" quá 24 giờ | hội thoại mở khoá, nội dung lưu tạm đã xoá, 0 lời gọi Zalo thêm |
| AC25 | Bộ test hiện có của Zalo OA, Messenger, nhận tin, kết bạn, tin cũ | đạt như trước |

## 11. Đo trên Zalo thật trước khi bật

Chỉ dùng tài khoản và nhóm của chính trung tâm, công tắc tổng ở mức **chỉ chat thử**. Kết quả đo không chứa nội dung tin hay mã Zalo.

1. **Mở một tài khoản trên Zalo Web ở hai máy.** zca-js có tín hiệu riêng cho việc có kết nối khác vừa mở, nên có thể máy trước bị đẩy ra. Thiết kế chạy được cả hai trường hợp; kết quả quyết định hướng dẫn vận hành (mỗi tài khoản nên có một máy cố định mở Zalo).
2. Gửi chữ cho cá nhân và nhóm: phản hồi có `msgId`, và mã đó trùng mã trong bản tin thấy lại.
3. `clientId` có quay lại trong bản tin dưới tên `cliMsgId` không.
4. Độ dài tối đa của tin; xuống dòng và biểu tượng cảm xúc có giữ nguyên không.
5. Mã lỗi khi bị người nhận chặn, khi người nhận không nhận tin người lạ, khi đã rời nhóm, khi nhóm chỉ cho trưởng nhóm gửi.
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
- **Zalo đổi lời gọi:** mã lạ thì tạm dừng, không lặp.
- **Zalo Web bị mở trên nhiều máy** có thể làm trạng thái chập chờn; xem mục đo 1.

## 14. Để người làm quyết

- Tên bảng, cột, API; dùng lại bảng lượt gửi của Zalo OA hay tạo bảng riêng, miễn Zalo OA không đổi hành vi.
- Cách đánh thức lần hỏi chờ khi có tin mới, miễn đạt AC1 và ràng buộc 9.
- Cách giao diện biết kết quả, miễn trạng thái đổi trên màn trong 3 giây sau khi CRM có kết quả.
- Chữ chi tiết và vị trí trên màn. Mô tả tiện ích, README và dòng "CRM chỉ nhận tin của tài khoản này" phải sửa cho đúng.
- Thứ tự giao đề xuất: (1) CRM: lượt gửi, luật, API; (2) tiện ích: hỏi chờ và gọi Zalo; (3) giao diện hộp thư và Cài đặt; (4) đo thật rồi bật.
