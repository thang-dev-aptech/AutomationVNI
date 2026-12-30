# Thiết kế: chiến dịch gửi tin Zalo cá nhân

Ngày 2026-12-29. Dựa trên `2026-12-25-zalo-gui-tin-design.md` (gửi tin), `2026-12-28-zalo-gui-anh-design.md` (gửi ảnh) và `2026-12-22-zalo-ket-ban-design.md` (kết bạn theo danh sách).

Ký hiệu **[đề xuất]**: do người viết chọn, chủ dự án có thể đổi khi duyệt.

## 1. Mục đích

Nhân viên tuyển sinh cần gửi một thông báo tới nhiều nơi mà không phải mở từng chat:

- **Báo khoá học mới** vào nhiều nhóm chat Zalo (nhóm của công ty, nhóm tuyển sinh chung), cùng nội dung, thường kèm một ảnh.
- **Chúc mừng năm mới** cho từng khách, có tên riêng, vào giờ đã hẹn.

Đợt gửi thật đầu tiên nên nhắm Tết Âm lịch (6/2/2027), sau khi đã đo với vài nhóm.

**Quyết định cũ được thay.** Bản gửi tin §2 ghi "không gửi hàng loạt, không hẹn giờ, không để quy tắc tự động bấm gửi qua đường này". Bản này cho đúng một ngoại lệ: chiến dịch do một nhân viên soạn, xem trước và xác nhận. Tin gõ tay vẫn theo quy định cũ. Lời chúc sinh nhật tự động là bản thiết kế riêng, làm sau và dùng lại hàng gửi này.

## 2. Phạm vi

**Làm**
- Màn "Chiến dịch" trong CRM: tạo, xem trước, hẹn giờ, theo dõi, tạm dừng, sửa mẫu, huỷ.
- Người nhận: nhóm chat Zalo, khách theo thẻ, và chọn từng người; đều là hội thoại CRM đang nhận của **một** tài khoản Zalo.
- Mẫu chữ có biến, kèm tối đa một ảnh.

**Không làm trong bản này**
- Sinh nhật; tệp, video, nhiều ảnh; thống kê ai trả lời; chiến dịch chạy trên nhiều tài khoản; gửi cho bạn bè Zalo chưa từng có hội thoại trong CRM; nhập Excel; nhắc tên trong nhóm.

**Không bao giờ làm**
- Không giả nhịp người gõ, không tự đổi chữ để tránh bị nhận ra là gửi hàng loạt.
- Không xoay nhiều tài khoản hay nhiều máy để vượt hạn mức, không dò mức chặn của Zalo.
- Không vượt captcha hay cảnh báo, không tự chạy tiếp sau khi Zalo báo lỗi.

## 3. Các cách đã xét

| Cách | Được | Mất |
|---|---|---|
| **A. CRM giữ chiến dịch, đưa từng tin vào hàng gửi đang có (chủ dự án đã chọn)** | Dùng lại hạn mức, chống gửi trùng, dừng an toàn; tắt máy không mất danh sách; sinh nhật dùng chung được | Nhiều việc ở CRM nhất |
| B. Tiện ích giữ danh sách | Ít việc ở CRM | Phụ thuộc một máy, người khác không theo dõi được |
| C. Mở rộng tin hẹn giờ của Messenger | Có sẵn hẹn giờ | Mỗi người một tin rời, không tạm dừng hay xem kết quả cả đợt |

Theo cách A, tiện ích **không phải đổi**: máy đang chạy bản 1.18.0 trở lên gửi được chiến dịch có ảnh, 1.17.0 trở lên gửi được chiến dịch chỉ có chữ.

## 4. Nhân viên thấy gì

Mục mới "Chiến dịch" trên thanh bên của CRM.

**Danh sách**

```
Chiến dịch                                             [+ Tạo chiến dịch]
Khai giảng khoá tháng 3   Tuyển sinh 1   Đang gửi    9/24    Lan
Chúc Tết                  Tuyển sinh 1   Đã hẹn 6/2  0/310   Minh
Lịch thi thử              Tuyển sinh 2   Xong        40/42   Lan
```

**Tạo chiến dịch**

```
Tên            [Khai giảng khoá tháng 3        ]
Tài khoản      [Tuyển sinh 1 v]
Gửi tới        ( Nhóm chat 24 )  ( Theo thẻ 0 )  ( Chọn từng người 0 )
Mẫu            [Chào {ten_khach}, ...           ]  [Chọn mẫu có sẵn]
               Chèn: {ten_khach} {ten_nhan_vien} {ten_trang}
Khi thiếu tên  [bạn]
Ảnh            [Chọn 1 ảnh]
Bắt đầu        (o) Ngay   ( ) Lúc [08:00 06/02/2027]
Gửi trong giờ  [08:00] đến [21:00] mỗi ngày
Ngừng gửi sau  [không đặt]
                                              [Xem trước]
```

**Xem trước** hiện:
- số người sẽ nhận, và thời gian dự kiến: "24 nhóm, xong trong hôm nay" hoặc "310 người, khoảng 3 ngày";
- danh sách người nhận với **đúng chữ** từng người sẽ nhận, tìm được, bỏ chọn được từng dòng;
- những người bị bỏ ra và lý do: thẻ "Không liên hệ Zalo", không gửi được tới chat này, tin quá 2.000 ký tự;
- nếu "Ngừng gửi sau" tới sớm hơn thời gian dự kiến: "Chỉ kịp khoảng N người";
- lời cảnh báo: "Gửi nhiều tin giống nhau từ Zalo cá nhân có thể khiến tài khoản bị hạn chế hoặc bị xoá khỏi nhóm. Giới hạn của CRM chỉ giảm rủi ro." Phải tích "Tôi đã đọc và đồng ý gửi" mới bấm được "Bắt đầu".

Bấm "Xem trước" là lưu một **bản nháp** ở máy chủ: danh sách, tên từng người, mẫu, ảnh và giờ. "Bắt đầu" chạy đúng bản nháp vừa xem; nếu bản nháp đã bị sửa ở nơi khác thì từ chối và mời xem lại. Nháp không dùng tới bị xoá sau 24 giờ.

**Chi tiết một chiến dịch**

```
Khai giảng khoá tháng 3       Đang gửi       [Tạm dừng] [Huỷ]
Đã gửi 9 · Đang chờ 13 · Không gửi được 1 · Chưa rõ 1
Hôm nay tài khoản này đã dùng 40/150 tin chiến dịch
Lọc: Tất cả | Đã gửi | Đang chờ | Không gửi được | Chưa rõ
  Nhóm Tuyển sinh miền Bắc    Đã gửi 09:12       [Mở hội thoại]
  Nhóm GV toàn quốc           Không gửi được     [Mở hội thoại]
```

Dòng trạng thái luôn nói **vì sao chưa chạy** và ai làm gì được:

| Tình huống | Chữ |
|---|---|
| Chưa tới giờ hẹn | Đã hẹn 08:00 ngày 06/02/2027 |
| Ngoài giờ gửi | Ngoài giờ gửi, tiếp tục lúc 08:00 |
| Không máy nào mở Zalo | Đang chờ mở Zalo của tài khoản này |
| Có ảnh mà máy chạy bản cũ | Cần cập nhật tiện ích để gửi ảnh |
| Đủ 150 tin, hoặc tài khoản đủ 200 tin | Hết lượt hôm nay, mai gửi tiếp |
| Chỉ còn mục mà chat chưa được đồng bộ lại (vừa ghép lại máy) | Đang chờ tiện ích đồng bộ danh sách chat |
| Chiến dịch khác của tài khoản đang gửi | Chờ chiến dịch "…" gửi xong |
| Công tắc gửi tin của tài khoản đang tắt | Tài khoản chưa bật gửi tin, nhờ Admin bật |
| Tạm dừng do người | … đã tạm dừng |
| Tạm dừng do dừng an toàn | Zalo báo lỗi nên đã dừng. Admin mở lại việc gửi, rồi bấm "Tiếp tục" |

**Hành động**
- **Tạm dừng / Tiếp tục.** Tin máy đã nhận vẫn gửi xong; không giao tin mới.
- **Sửa mẫu, ảnh, giờ gửi, hạn ngừng:** khi đã hẹn, đang tạm dừng, hoặc đã xong mà còn mục "Không gửi được". Áp cho người chưa gửi; phải xem trước và xác nhận lại. Không thêm được người nhận.
- **Bỏ một người đang chờ.**
- **Gửi lại các tin không gửi được:** chỉ cho mục "Không gửi được", không bao giờ cho mục "Chưa rõ". Một lần bấm đưa mỗi mục về hàng chờ đúng một lần. Mục từng "Chưa rõ" không bao giờ nằm trong nút này. Đã quá hạn ngừng hoặc ảnh đã bị xoá thì CRM mở phần sửa để đặt hạn mới hoặc chọn lại ảnh trước.
- **Huỷ:** các mục đang chờ thành "Đã huỷ". Không chạy lại được.
- Mục **"Chưa rõ"** gỡ trong hội thoại bằng hai nút đã có ("Khách đã nhận", "Gửi lại"). Sau "Gửi lại", mục theo kết quả của **lượt mới**: chỉ hiện "Đã gửi lại bằng tay" khi lượt mới đã gửi được.

Trong hội thoại, tin chiến dịch là một tin thường mang tên người tạo, có thêm nhãn nhỏ "Chiến dịch: <tên>" chừng nào chiến dịch còn trong CRM.

## 5. Quyền

| Việc | Vai trò |
|---|---|
| Xem danh sách, chi tiết | Admin, ContentManager, Reviewer |
| Tạo, sửa, tạm dừng, tiếp tục, bỏ người, gửi lại, huỷ | Admin, ContentManager **[đề xuất]** |
| Bật gửi tin của tài khoản, mở lại sau dừng an toàn | Admin, như hiện nay |

- Reviewer vẫn gửi tay được như hiện nay, chỉ không tạo được chiến dịch. Trong hội thoại, ai huỷ được một tin đang chờ thì cũng huỷ được tin chiến dịch đang chờ ở đó; người ấy thành "Đã bỏ qua" và chiến dịch không gửi lại.
- Người tạo bị khoá tài khoản CRM hoặc mất vai trò tạo thì chiến dịch tạm dừng. Người bấm "Tiếp tục" trở thành người chịu trách nhiệm: các tin sau đó mang tên người này trong CRM. Chữ `{ten_nhan_vien}` trong tin vẫn là tên người tạo đã chốt; khi hai tên khác nhau, nút "Tiếp tục" báo rõ "Tin vẫn ký tên …" để người bấm sửa mẫu nếu muốn.
- Ghi nhật ký: tạo, sửa, tạm dừng, tiếp tục, gửi lại, huỷ; ai làm và lúc nào, không ghi nội dung tin.

**Công tắc tổng** `ZaloCampaign__Mode`: `Off` (mặc định), `Groups` (chỉ nhóm chat) hoặc `On` (cả nhóm và từng người). Đang `Off`: không tạo, không giao tin mới; vẫn xem và huỷ được. Chỉ chuyển sang `On` sau khi đã đo các mã lỗi của khách 1-1 (§11); lúc `Groups` thì mục từng người đã có sẽ chờ. Chiến dịch chỉ chạy khi cả công tắc này, `ZaloPersonalSend__Mode` và công tắc của tài khoản đều cho phép. `ZaloPersonalSend__Mode=TestConversations` thì chỉ chọn được các hội thoại thử; dùng chế độ này để đo ở §11.

## 6. Người nhận

- Một chiến dịch thuộc đúng **một** tài khoản Zalo. Mỗi hội thoại có tối đa một mục trong một chiến dịch, kể cả khi được chọn bằng nhiều cách.
- **Nhóm chat:** hội thoại nhóm mà CRM đang nhận.
- **Theo thẻ:** hội thoại 1-1 của tài khoản đó, khi khách của hội thoại mang thẻ, hoặc chính hội thoại mang thẻ. Chọn nhiều thẻ là "có ít nhất một thẻ".
- **Chọn từng người:** hội thoại 1-1 tìm theo tên.
- Chỉ hội thoại mà cổng gửi tin hiện có đang nhận mới vào được. Chat ẩn, chat khách đã chặn không bị lộ lý do riêng: chỉ hiện "Không gửi được tới chat này".
- **Thẻ "Không liên hệ Zalo"** ở khách hoặc ở hội thoại (kể cả hội thoại nhóm): bỏ ra lúc tạo, và **kiểm lại ngay trước khi giao từng tin**.
- Danh sách được chốt lúc bấm "Xem trước". Khách được gắn thẻ sau đó không tự vào chiến dịch.
- Tối đa 1.000 người nhận mỗi chiến dịch **[đề xuất]**.

## 7. Mẫu

- Ba biến như mẫu trả lời nhanh: `{ten_khach}`, `{ten_nhan_vien}` (người tạo chiến dịch), `{ten_trang}` (tên tài khoản). Chọn được mẫu trả lời nhanh có sẵn để bắt đầu.
- Với nhóm chat, `{ten_khach}` là tên nhóm.
- Có dấu ngoặc nhọn chứa tên không thuộc ba biến trên thì không cho tạo và chỉ rõ chữ sai.
- **Tên khách** lấy theo thứ tự: tên trong hồ sơ khách CRM, rồi tên trong hội thoại. Tên trống hoặc chỉ là mã số Zalo được coi là thiếu; dùng chữ ở ô "Khi thiếu tên" (mặc định "bạn").
- Tên được chốt cùng danh sách. Chữ được ghép ở máy chủ bằng **một** hàm dùng chung cho xem trước và lúc gửi, nên khách nhận đúng chữ đã xem. Giá trị của biến chứa dấu ngoặc nhọn thì giữ nguyên văn, không ghép tiếp.
- Độ dài sau khi ghép theo giới hạn gửi tin hiện có: 1 đến 2.000 ký tự. Có ảnh thì chữ được để trống.
- Ảnh theo đúng luật ảnh hiện có (JPG, PNG, WebP, tối đa 8 MB), gửi cùng chữ kèm. Ảnh được mã hoá khi lưu.

## 8. Cách gửi

**Nhả từng tin.** Máy chủ giữ danh sách và chỉ tạo **một** lượt gửi mỗi lần cho một tài khoản, khi cổng gửi tin hiện có báo sẵn sàng và tài khoản không còn lượt nào đang chờ hoặc đang gửi. Vì vậy hạn chờ 5 phút, giãn cách 10 giây, hạn 200 tin mỗi ngày và dừng an toàn hiện có áp dụng nguyên vẹn, và danh sách dài không làm nghẽn hàng gửi.

**Chọn tin kế tiếp** cho một tài khoản, theo thứ tự:
1. Chiến dịch đang chạy, đã tới giờ, đang trong giờ gửi, chưa quá hạn ngừng.
2. Trong số đó, chiến dịch có hạn ngừng sớm nhất đi trước (không đặt hạn thì sau cùng), rồi tới giờ bắt đầu sớm hơn. Chiến dịch sau chỉ được giao khi chiến dịch trước không còn mục nào giao được **lúc này**. Chiến dịch có ảnh mà không máy nào gửi được ảnh, hoặc chỉ còn mục đang chờ đồng bộ chat, không chặn chiến dịch sau.
3. Mục theo thứ tự trong danh sách, bỏ qua tạm thời mục mà hội thoại đang có lượt mở (tin gõ tay hoặc "Chưa rõ"), đã nhận tin chiến dịch trong ngày, vừa bị từ chối trong 10 phút, hoặc chat chưa được đồng bộ.

**Tin gõ tay đi trước.** Khi nhân viên bấm gửi mà tài khoản có một lượt chiến dịch **đang chờ máy**, lượt đó được rút lại và mục trở về hàng chờ, trong cùng giao dịch. Lượt chiến dịch máy đã nhận thì gửi xong rồi mới tới tin gõ tay.

**Hạn mức**

| Mức | Giá trị |
|---|---|
| Tin chiến dịch mỗi tài khoản mỗi ngày (giờ Việt Nam) | 150 **[đề xuất]**, nằm trong 200 tin chung |
| Còn dành cho tin gõ tay | ít nhất 50 |
| Tin chiến dịch tới một hội thoại mỗi ngày, tính mọi chiến dịch | 1, cho cả nhóm và khách **[đề xuất]** |
| Giãn cách giữa hai hội thoại | 10 giây, như hiện nay, nhịp đều |

- Số 150 đếm lúc máy nhận lượt, cùng chỗ và cùng ngày với số 200, và được giữ khi xoá dữ liệu tài khoản.
- Tin nhân viên bấm "Gửi lại" trong hội thoại tính là tin gõ tay.
- Gửi 150 tin mất khoảng 30–40 phút khi Zalo luôn mở. 600 người mất ít nhất 4 ngày.

**Giờ gửi [đề xuất]:** mặc định 08:00–21:00 giờ Việt Nam, đổi được theo từng chiến dịch, giờ đầu nhỏ hơn giờ cuối trong cùng ngày. Cần có vì hạn mức mở lại lúc 0 giờ: không có giờ gửi thì phần còn lại sẽ đi lúc nửa đêm.

**Mỗi mục được tự giao cho máy tối đa một lần.** Kết quả của lượt gửi quyết định mục:

| Lượt gửi | Mục |
|---|---|
| Chưa máy nào nhận: bị rút cho tin gõ tay, quá lâu, không máy nhận, hết hạn mức, tạm dừng, chưa bật | về hàng chờ, tự giao lại sau |
| Chưa máy nào nhận: chat hiện không được nhận vào CRM | chờ và kiểm lại; quá 24 giờ vẫn vậy thì "Không gửi được" |
| Chưa máy nào nhận: hội thoại không còn, chữ hoặc ảnh không đọc được | Không gửi được |
| Chưa máy nào nhận: nhân viên bấm huỷ trong hội thoại | Đã bỏ qua; không giao lại |
| Máy đã nhận, "Chưa gửi" vì bất kỳ lý do gì | Không gửi được; không tự giao lại |
| "Chưa rõ" | Chưa rõ; không tự giao lại |
| "Đã gửi", kể cả bằng chứng tới muộn sau khi mục đã là "Không gửi được" hay "Chưa rõ" | Đã gửi |

Lý do không tự giao lại mục máy đã nhận: bằng chứng "đã gửi" có thể tới sau báo cáo "chưa gửi", tự giao lại sẽ thành gửi hai lần. Để bằng chứng tới muộn có tác dụng, với **riêng lượt chiến dịch** máy đã nhận mà "Chưa gửi", CRM cũng khớp với bản tin thấy lại theo nội dung và khoảng giờ như lượt "Chưa rõ"; ảnh thì khớp khi cùng là ảnh và cùng chữ kèm. Hiện nay việc khớp này chỉ xét lượt "Chưa rõ" và lượt nhân viên đã xác nhận. Nút "Gửi lại các tin không gửi được" khớp lại một lần trước khi lấy mục. Cách khớp của tin gõ tay không đổi.

Chat chưa được nhận phải **chờ** chứ không hỏng ngay, vì ngắt kết nối xoá danh sách chat đang nhận, và danh sách chỉ đầy lại sau khi tiện ích đồng bộ. Tính là hỏng ngay thì bấm "Tiếp tục" sớm sẽ làm hỏng cả danh sách trong vài giây.

Không máy nào nhận dù máy báo sẵn sàng thì chờ ít nhất 60 giây rồi mới giao lại, để không tạo lượt liên tục.

**Dừng an toàn.** Khi việc gửi của tài khoản bị tạm dừng (Zalo báo lỗi, hoặc ba lần "Chưa rõ" liên tiếp), mọi chiến dịch **đang chạy** của tài khoản chuyển sang tạm dừng. Admin mở lại việc gửi thì chiến dịch **không** tự chạy; phải có người bấm "Tiếp tục".

**Hết việc.** Không còn mục chờ hoặc đang gửi thì chiến dịch "Xong"; mục "Chưa rõ" không giữ chiến dịch lại. Quá hạn ngừng thì mục còn chờ thành "Hết hạn". Bấm gửi lại các tin không gửi được đưa chiến dịch "Xong" về "Đang gửi".

## 9. Ghi vào CRM

- **Người phụ trách:** tin chiến dịch không bao giờ đặt hay đổi người phụ trách.
- **Trạng thái hội thoại:** tin chiến dịch cập nhật đoạn xem trước và giờ tin cuối, nhưng **không** chuyển sang "Đã trả lời", không đưa số chưa đọc về 0, không đánh dấu đã đọc. Nếu không, câu hỏi khách vừa gửi sẽ biến khỏi việc cần làm mà chưa ai trả lời.
- Hai luật trên đúng với cả ba đường ghi: kết quả từ máy, bản tin tiện ích thấy lại, và nút "Khách đã nhận"; tới theo thứ tự bất kỳ.
- **Bản tin thấy lại tới trước kết quả.** Đường nhận tin hiện đánh dấu "Đã trả lời" trước khi biết tin thuộc lượt nào, và không hoàn lại được. Vì vậy trước khi đánh dấu, nó phải kiểm: hội thoại có lượt chiến dịch máy đã nhận mà chưa chốt được, trong khoảng giờ khớp, và bản tin cùng chữ (hoặc cùng là ảnh với cùng chữ kèm) thì coi là tin chiến dịch. Ảnh có kết quả bị mất cũng theo luật này. Chấp nhận sai trong trường hợp nhân viên tự gửi đúng nội dung đó từ điện thoại trong cùng phút.
- "Gửi lại" trong hội thoại là tin gõ tay, nên theo luật của tin gõ tay.
- Một tin vẫn là đúng một dòng trong hội thoại, như bản gửi tin §7.
- **Xoá dữ liệu:** xoá lịch sử hoặc xoá toàn bộ của một tài khoản thì xoá mọi chiến dịch, mục và ảnh của tài khoản đó, và không giao tin nào từ lúc việc xoá bắt đầu. Ngắt kết nối thì chiến dịch chưa xong chuyển sang tạm dừng. Xoá một hội thoại hoặc một khách thì xoá tên đã chốt; mục chưa gửi thành "Không gửi được".
- Ảnh của chiến dịch bị xoá khi chiến dịch xong đã 24 giờ hoặc bị huỷ. Sau đó muốn gửi lại các tin không gửi được thì phải chọn lại ảnh.
- Nhật ký máy chủ không ghi nội dung tin, tên khách hay mã Zalo.

## 10. Bất biến và tiêu chí nghiệm thu

**Bất biến**
1. Không tin chiến dịch nào ra khỏi CRM ngoài hàng gửi hiện có. Không có lời gọi Zalo mới.
2. Hệ thống không tự giao một mục cho máy quá một lần.
3. Không vượt 150 tin chiến dịch và 200 tin tổng mỗi tài khoản mỗi ngày, kể cả khi nhiều người bấm cùng lúc hoặc xoá rồi ghép lại tài khoản.
4. Người mang thẻ "Không liên hệ Zalo" lúc giao tin thì không nhận tin.
5. Chiến dịch không thay đổi người phụ trách, trạng thái và số chưa đọc của hội thoại.
6. Hành vi gửi tay hiện có giữ nguyên, kể cả cách khớp bản tin thấy lại, trừ việc được đi trước lượt chiến dịch đang chờ.
7. Quyền kiểm ở máy chủ, không chỉ ở giao diện.

**Tiêu chí**

| Mã | Tình huống | Kết quả |
|---|---|---|
| C1 | Tạo với 3 nhóm và 2 khách theo thẻ, một khách được chọn hai cách | đúng 5 mục, mỗi hội thoại một mục |
| C2 | Chọn hội thoại của tài khoản khác, hội thoại không nhận, hoặc quá 1.000 người | máy chủ từ chối, không tạo gì |
| C3 | Cùng yêu cầu tạo được gửi hai lần | một chiến dịch |
| C4 | Mẫu có `{ten_khachh}` | từ chối, chỉ ra `{ten_khachh}` |
| C5 | Khách không tên, hoặc tên chỉ là mã số | chữ dùng ô "Khi thiếu tên" |
| C6 | Tên khách là `{ten_trang}` | khách nhận nguyên văn chữ đó, không ghép tiếp |
| C7 | Xem trước rồi gửi, trong lúc đó tên khách trong CRM bị đổi | chữ gửi đúng chữ đã xem |
| C8 | Chiến dịch 10 mục, máy sẵn sàng | không lúc nào có hơn một lượt chiến dịch đang chờ hoặc đang gửi của tài khoản |
| C9 | Có lượt chiến dịch đang chờ, nhân viên bấm gửi tay (cùng hoặc khác hội thoại) | tin tay được tạo và được giao trước; mục về hàng chờ, sau đó gửi đúng một lần |
| C10 | Đã nhận 150 lượt chiến dịch trong ngày | không giao thêm; gửi tay vẫn được; qua 0 giờ và vào giờ gửi thì chạy tiếp |
| C11 | Hai chiến dịch cùng một nhóm, cùng ngày | nhóm nhận một tin; tin kia sang hôm sau |
| C12 | Trước giờ hẹn, ngoài giờ gửi, quá hạn ngừng | không giao; quá hạn thì mục còn lại "Hết hạn" |
| C13 | Máy đã nhận rồi báo "chưa gửi" | mục "Không gửi được", không tự giao lại |
| C14 | Mục "Không gửi được" rồi bản tin thấy lại chứng minh đã gửi | mục "Đã gửi"; nút gửi lại không lấy mục này |
| C15 | Kết quả "Chưa rõ" | không tự giao lại; nút gửi lại không lấy mục này; "Khách đã nhận" thì mục "Đã gửi" |
| C16 | Zalo báo lỗi | việc gửi và mọi chiến dịch đang chạy của tài khoản tạm dừng; Admin mở lại thì chiến dịch vẫn dừng tới khi bấm "Tiếp tục" |
| C17 | Khách bị gắn thẻ "Không liên hệ Zalo" sau khi chiến dịch bắt đầu | không nhận tin; mục "Đã bỏ qua" |
| C18 | Gửi thành công (chữ, và ảnh) vào hội thoại chưa có người phụ trách, đang có 2 tin chưa đọc | vẫn chưa có người phụ trách, vẫn 2 tin chưa đọc, trạng thái giữ nguyên; đúng với cả hai thứ tự tới, khi kết quả bị mất, và khi bấm "Khách đã nhận" |
| C19 | Tắt Zalo giữa chừng, hôm sau mở lại | tiếp tục từ mục chưa gửi, không mục nào gửi hai lần |
| C20 | Máy chủ khởi động lại giữa lúc giao | như C19 |
| C21 | Reviewer gọi thẳng API tạo hoặc huỷ | 403 |
| C22 | Người tạo bị khoá tài khoản CRM | chiến dịch tạm dừng, không giao thêm |
| C23 | Xoá dữ liệu tài khoản khi chiến dịch đang chạy | không giao thêm; không còn chiến dịch, mục, ảnh; số đã dùng trong ngày còn nguyên |
| C24 | Chiến dịch có ảnh, chỉ có máy bản 1.17 | không giao; hiện "Cần cập nhật tiện ích để gửi ảnh" |
| C25 | Tạm dừng, sửa mẫu, tiếp tục | người đã nhận không nhận lại; người còn lại nhận chữ mới |
| C26 | `ZaloCampaign__Mode=Off`, rồi `Groups` | `Off`: không tạo, không giao, gửi tay không đổi; `Groups`: chọn hay giao tin cho từng người đều bị từ chối ở máy chủ |
| C27 | Bản nháp bị sửa ở cửa sổ khác rồi bấm "Bắt đầu" ở cửa sổ cũ | từ chối, không gửi gì |
| C28 | Bấm "Tiếp tục" khi danh sách chat đang nhận còn trống sau khi ghép lại máy | không mục nào hỏng; gửi tiếp khi chat được đồng bộ |
| C29 | Nhân viên huỷ tin chiến dịch đang chờ trong hội thoại | mục "Đã bỏ qua", không giao lại |
| C30 | Mục "Chưa rõ", bấm "Gửi lại" trong hội thoại, lượt mới không gửi được | mục "Không gửi được", không phải "Đã gửi lại"; nút gửi lại hàng loạt không lấy mục này |
| C31 | Chiến dịch ảnh không có máy gửi được, chiến dịch chữ tạo sau | chiến dịch chữ vẫn chạy |

## 11. Đo trên Zalo thật trước khi bật cho mọi người

Dùng `ZaloPersonalSend__Mode=TestConversations` với vài nhóm của công ty, nên chiến dịch chỉ chạm được các hội thoại thử. Mục 1–4 để `ZaloCampaign__Mode=Groups`; mục 5 để `On` cùng chế độ thử đó:

1. Ba nhóm nhận tin chữ, rồi tin có ảnh; đúng thứ tự, cách nhau từ 10 giây.
2. Nhân viên gửi tay giữa chừng: tin tay đi trước.
3. **Nhóm chỉ cho trưởng nhóm gửi tin.** Zalo trả một mã lỗi mà CRM chưa biết. Mã lạ hiện làm **dừng toàn bộ việc gửi của tài khoản** tới khi Admin mở lại. Đo mã này. Khi chắc tin không tới nhóm, thêm mã vào **cả hai** danh sách "chắc chắn không gửi" và "chỉ liên quan một người nhận"; thiếu một trong hai thì mục thành "Chưa rõ" và ba mục liên tiếp vẫn dừng tài khoản. Trước khi đo xong, không đưa nhóm loại này vào chiến dịch.
4. Tắt Zalo giữa chừng rồi mở lại.

Đạt bốn mục trên thì bật `Groups`.

5. **Điều kiện để bật `On` (gửi từng người):** đo như mục 3 với hai tài khoản của mình, cho khách đã chặn tài khoản và khách không nhận tin người lạ. Nếu không đo, một khách đã chặn là đủ làm dừng cả đợt chúc Tết.

## 12. Rủi ro

- **Tài khoản bị hạn chế hoặc khoá, bị xoá khỏi nhóm.** Gửi nhiều tin giống nhau là điều Zalo và quản trị nhóm để ý. Hạn mức giảm rủi ro, không loại bỏ. Con số 150 và 200 là lựa chọn của dự án, không phải mức Zalo công bố.
- **Nhóm khoá gửi tin** dừng cả tài khoản cho tới khi đo được mã lỗi (§11).
- **Zalo phải mở.** Chúc Tết 310 người cần khoảng ba ngày có Zalo mở trong giờ gửi; nên hẹn bắt đầu trước Tết hoặc chia cho nhiều nhân viên, mỗi người chúc khách của tài khoản mình.
- **Việc khác của tiện ích phải nhường.** Lấy tin cũ và kết bạn theo danh sách cần 15 giây yên sau mỗi tin, nên gần như dừng trong lúc chiến dịch gửi liên tục (30–40 phút cho 150 tin), rồi tự chạy tiếp.
- **Tin "Chưa rõ" chặn gửi tay** trong chính hội thoại đó tới khi có người gỡ hoặc đủ 24 giờ, như hiện nay.

## 13. Để người làm quyết

Tên bảng, tên đường API, nhịp chạy nền, cách chia thành phần giao diện, chỉ mục, và cách nối kết quả lượt gửi sang mục. Yêu cầu: chỉ một nơi chuyển kết quả lượt gửi thành trạng thái mục, vì nhiều đường hiện nay đổi trạng thái lượt bằng câu lệnh ghi thẳng.
