# Thiết kế: gửi lời mời kết bạn Zalo theo danh sách (tiện ích 1.9.0)

Ngày: 2026-12-22. Nối tiếp `2026-12-21-zalo-bang-ben-kieu-zchat-design.md` (1.8.0, PR #40 và #41). Hai PR đó đã gộp vào main ngày 2026-12-22.

## 1. Mục đích và các quyết định

Nhân viên đang gửi từng lời mời kết bạn bằng tay. Bản này để nhân viên chọn một danh sách, bấm gửi một lần, tiện ích gửi thay từ chính tài khoản Zalo của họ, CRM nhớ ai đã được mời.

| Câu hỏi | Quyết định (2026-12-22) |
|---|---|
| Vì sao | nhân viên không phải gửi từng lời mời bằng tay |
| Rủi ro với tài khoản Zalo | có, xem §11; vì vậy có giới hạn mỗi ngày, nhịp gửi và dừng an toàn |
| Nguồn danh sách | khách trong CRM, và Excel nhập trong tiện ích |
| Giao diện | màn riêng trong tiện ích: ô chọn, ô tìm kiếm, nút nhập Excel số điện thoại |
| Số trong Excel | tạo khách mới trong CRM (hướng A) |
| Nhịp gửi | cách nhau 5–10 giây một người |
| Nơi giữ danh sách chờ | CRM giữ (cách 1), cùng các mặc định: 30 lời mời/ngày/tài khoản, xác nhận đồng ý, loại thẻ "Không liên hệ Zalo", mỗi người mời một lần |

**Quyết định cũ được thay.** Spec 1.8.0 §2 ghi "không gửi tin, không gửi hàng loạt, không tự kết bạn"; spec 1.7.0 ghi "Không tạo khách mới từ bảng bên". Bản này cho đúng hai ngoại lệ: gửi lời mời kết bạn kèm lời chào, và tạo khách từ Excel. **Không gửi tin nhắn thường** vẫn giữ nguyên.

## 2. Phạm vi

**Làm:** màn "Kết bạn"; nhập `.xlsx`/`.csv`; hàng chờ và sổ kết quả ở CRM; hai lời gọi Zalo mới; nối mã Zalo của khách với hồ sơ CRM.

**Không làm**
- Không gửi tin nhắn, không tự nhắn sau khi được đồng ý kết bạn, không huỷ kết bạn, không quét danh bạ hay thành viên nhóm.
- Không hẹn giờ gửi, không trang quản lý riêng trong CRM (để bản sau; dữ liệu đã đủ).

**Không bao giờ làm (phản mục tiêu).** Chức năng này không tìm cách che việc nó là tự động:
- không nhịp giả làm người, không xoay vòng nhiều tài khoản hay nhiều máy để vượt mức, không giả thiết bị;
- không vượt captcha hay cảnh báo, không tự chạy tiếp sau khi Zalo báo lỗi ngoài dự kiến;
- không dò mức chặn của Zalo để chỉnh số 30.

**Nhịp gửi 5–10 giây một người.** Đây là giới hạn tốc độ, không phải cách giả làm người, nên dùng nhịp **đều**, không ngẫu nhiên:
- tiện ích bắt đầu người kế sau người trước 6,5 giây;
- hai lời mời liên tiếp không bao giờ cách nhau dưới 5 giây, CRM và trang Zalo cùng kiểm;
- Zalo hoặc mạng chậm thì có thể quá 10 giây; không gửi dồn để bù;
- lời gọi tìm và lời gọi mời của **cùng một người** đi liền nhau, không chờ thêm;
- giữa lời gọi kết bạn và các lời gọi khác (tin cũ, tên nhóm) vẫn giữ 15 giây như cũ.

Mức 30 lời mời mỗi ngày không đổi, nên gửi đủ 30 người mất khoảng 3–5 phút.

## 3. Các cách đã xét

| Cách | Được | Mất |
|---|---|---|
| **1. CRM giữ hàng chờ (đã chọn)** | Đóng Chrome không mất hàng chờ (mở lại Zalo thì gửi tiếp); hai nhân viên không mời trùng; có sổ để xem lại | Thêm bảng, migration, API |
| 2. Tiện ích giữ hàng chờ | Ít việc hơn | Gỡ tiện ích là mất; dễ mời trùng |
| 3. Mở hồ sơ để nhân viên tự bấm | Không gửi tự động | Không đáp ứng mục đích |

## 4. Luồng sử dụng

```
← Kết bạn
[ Nguồn: Khách CRM ▾ ] [ 🔍 Tìm tên / SĐT ] [ 📥 Nhập Excel ]
[ Chọn tất cả (42) ] [ Bỏ chọn ]
☑ Trần Thị B     0912 345 678   Chưa mời
☐ Lê C           0987 654 321   Đã mời 20/12
Lời chào  [ Tin mẫu ▾ ]
[ Chào chị Trần Thị B, em là … (xem trước)          ]
☐ Những người này đã cho số và biết trung tâm sẽ liên hệ qua Zalo
[ Gửi lời mời cho 1 người ]         Hôm nay còn: 28 lời mời
─────────────────────────────────────────────
Đang gửi 3/10 · 2 đã mời · 1 không tìm thấy   [ Tạm dừng ] [ Huỷ phần còn lại ]
```

1. Ô "Kết bạn" nằm trong nhóm KHÁCH HÀNG, dùng được khi bảng đã mở khoá, kể cả khi chưa mở chat nào hoặc đang mở chat ẩn. Các ô khác của nhóm này vẫn mờ như hiện nay; màn Kết bạn không đọc hay hiện gì về chat đang mở.
2. **Ô chọn nguồn:** "Khách CRM" (khách có **số chính** là di động VN hợp lệ; số phụ không dùng) hoặc "Excel: <tên tệp>" (tệp vừa nhập trong phiên này). Danh sách lấy từ CRM theo trang; ô tìm chạy ở CRM theo tên hoặc số.
3. **Nhập Excel:** xem §5.
4. Nhân viên chọn người, chọn lời chào, tick xác nhận, bấm gửi. Nút gửi mờ khi thiếu một trong ba. Mỗi lượt tối đa 200 người; quá 30 người thì màn ghi rõ dự kiến mất mấy ngày.
5. CRM tạo lượt gửi. Mỗi tài khoản Zalo chỉ có một lượt đang mở; muốn gửi lượt mới thì chờ xong hoặc huỷ phần còn lại.
6. Mỗi người trong lượt có một trạng thái: chờ, đang tìm, đang gửi, đã mời, đã là bạn, không tìm thấy, không mời được, không rõ, đã huỷ.

## 5. Nhập Excel

- Nhận `.xlsx` (trang tính đầu) và `.csv` UTF-8, tối đa 2 MB và 1.000 dòng. Tiện ích đọc tệp trên máy bằng API có sẵn của Chrome; không nạp thư viện từ mạng, không tải tệp gốc lên đâu cả.
- Tự nhận cột theo tiêu đề như phần nhập CSV của CRM (Tên, Số điện thoại, Ghi chú). Không nhận ra cột số thì cho nhân viên chọn cột.
- **Excel hay làm mất số 0 đầu:** ô kiểu số có 9 chữ số bắt đầu bằng 3/5/7/8/9 được thêm lại số 0. Trong `.xlsx`, số hiện dạng `9.01E+08` được đọc từ giá trị gốc của ô. Tệp `.csv` đã lưu thành `9.01E+08` thì mất chữ số thật, nên báo dòng sai.
- Thiếu tên, hoặc tệp không có cột Tên, thì dùng số điện thoại làm tên (phần nhập CSV hiện nay báo lỗi ca này).
- Tiện ích gửi các dòng (tên, số, ghi chú) lên CRM để **xem trước**: bao nhiêu khách mới, bao nhiêu đã có, bao nhiêu dòng sai kèm lý do. Nhân viên bấm "Lưu vào CRM" thì mới tạo khách.
- Số đã có trong CRM (số chính) thì dùng khách cũ, **không ghi đè** tên hay ghi chú.
- Sau khi lưu, nguồn chuyển sang "Excel: <tên tệp>", gồm cả khách mới và khách đã có, mỗi khách đúng một lần. (Phần nhập CSV hiện nay chỉ đếm rồi bỏ qua số trùng, nên cần trả thêm mã khách cũ.)
- Quyền nhập giữ như CRM hiện nay: `Admin`, `ContentManager`, cho cả bước xem trước lẫn bước lưu. `Reviewer` không thấy nút nhập, nhưng vẫn gửi được cho khách CRM.

## 6. Gửi tới Zalo

Mỗi người cần tối đa hai lời gọi, đều chạy trong trang `chat.zalo.me` đang mở như các lời gọi hiện có (theo zca-js, cần đo lại trên Zalo thật, §10):

1. `friend/profile/get`: tìm tài khoản theo số.
2. `friend/sendreq`: gửi lời mời kèm lời chào.

**Ai được làm gì.** CRM hiện có hai loại thẻ và bản này giữ đúng ranh giới đó:
- *Thẻ bảng bên* (gắn với một nhân viên và vai trò): xem danh sách, nhập Excel, tạo / tạm dừng / tiếp tục / huỷ lượt. Người xác nhận đồng ý lấy từ thẻ, không nhận từ request.
- *Thẻ thiết bị*: chỉ thực thi dòng chờ đã được duyệt của đúng kênh mình. Không gọi được API danh sách hay API tạo lượt.

**Giấy phép.** Thêm hai loại `friend-lookup` và `friend-request` vào sổ `active-calls`, luôn kèm mã dòng chờ. CRM chỉ trả số điện thoại (bước tìm) hoặc lời chào (bước mời) **cùng với giấy phép**, cho đúng dòng đó. Vì vậy trang nhận dữ liệu này ở lệnh gọi chứ không ở bước chuẩn bị, và phải kiểm lại tài khoản, chat ẩn, hạn giấy phép ngay trước khi gọi. CRM **không bao giờ gửi mã Zalo ngược về**: tiện ích tự giữ mã tìm được theo mã dòng; mất mã (gỡ tiện ích, đổi máy) thì tìm lại, tính vào mức 60. Kết quả báo về phải khớp dòng, bước, thiết bị và nonce. Mọi luật cũ áp dụng nguyên vẹn: chỉ máy chính, đúng một tab Zalo, 60 mỗi giờ, 200 mỗi ngày, dừng an toàn. Riêng khoảng cách 15 giây được thay bằng nhịp ở §2 giữa hai lời gọi kết bạn, và chỉ khi CRM đã nhận kết quả của lời gọi trước. Thêm luật riêng, đếm theo ngày Việt Nam và theo tài khoản Zalo:
- tối đa **30** giấy phép `friend-request` mỗi ngày;
- tối đa **60** giấy phép `friend-lookup` mỗi ngày, để danh sách nhiều số sai không biến thành việc dò số;
- chỉ trong 8:00–20:00 giờ Việt Nam, và giấy phép phải hết hạn trước 20:00, để không làm phiền khách ngoài giờ.

Lời gọi lấy tên nhóm và tin cũ được ưu tiên trước.

**Kiểm lại ngay lúc cấp phép.** Dòng chờ giữ số đã được xác nhận. Trước mỗi giấy phép, CRM kiểm các điều sau; sai một điều thì huỷ dòng (hoặc tạm dừng lượt, với điều cuối):
- khách còn tồn tại, chưa bị gộp vào khách khác, và số chính vẫn đúng là số đã xác nhận. Đã đổi thì huỷ, nhân viên phải chọn lại;
- khách không có thẻ "Không liên hệ Zalo";
- người tạo lượt vẫn còn hoạt động và còn vai trò được gửi. Không còn thì tạm dừng cả lượt. Thẻ bảng hết hạn bình thường không ảnh hưởng.

**Bước tìm chạy trọn trong trang Zalo.** Trang kiểm đúng tài khoản và đã biết danh sách chat ẩn, gọi tìm, lọc kết quả, rồi mới trả ra ngoài. Mã Zalo được trả ra khi và chỉ khi mời được. Mã thuộc chat ẩn, mã của chính mình, hoặc phản hồi thiếu mã đều trả chung một kết quả "không mời được", không kèm lý do. Tài khoản và danh sách chat ẩn được kiểm **lại sau khi Zalo trả lời**, trước khi đưa kết quả ra; đã đổi tài khoản hoặc mất danh sách trong lúc chờ thì không trả mã, người đó trở lại chờ. Ngay trước khi phát lời mời, trang kiểm thêm lần nữa.

**Kết quả từng người**

| Zalo trả về | Trạng thái | Lượt gửi |
|---|---|---|
| Thành công | đã mời | chạy tiếp |
| 216 khi tìm | không tìm thấy | chạy tiếp |
| 225 khi mời | đã là bạn | chạy tiếp |
| 215 khi mời | không mời được | chạy tiếp |
| 222 khi mời (họ đã mời mình trước) | đã là bạn | chạy tiếp |
| Mã khác, hoặc mã trên nhưng sai bước; captcha; cảnh báo | người này: không mời được | **dừng an toàn** cả tài khoản |
| Có giấy phép nhưng trang từ chối trước khi gọi (ví dụ vừa mở tab Zalo thứ hai) | trở lại chờ | chờ như các lời gọi hiện có |
| Không rõ kết quả (mất mạng, tắt tab giữa chừng) | không rõ | **dừng an toàn** cả tài khoản |

- Dừng an toàn dùng chung cho cả tài khoản. Khi dừng xảy ra, lượt kết bạn đồng thời chuyển sang **tạm dừng**. "Gỡ dừng an toàn" cho các việc khác chạy lại, nhưng lượt kết bạn vẫn tạm dừng cho tới khi nhân viên bấm "Tiếp tục".
- Mã nghiệp vụ (216, 225, 215, 222, đúng bước) được phân loại trong tiện ích trước khi báo sổ, và báo là lời gọi đã xong. Nếu báo là lỗi Zalo thì sổ hiện nay sẽ dừng.

**Mỗi người một lần.** Khoá hiện có của sổ chỉ theo từng kênh, và sổ tự xoá dòng cũ hơn 48 giờ, nên không đủ. Cần một **dấu đã mời** riêng, lưu vĩnh viễn:
- duy nhất theo số điện thoại trên toàn CRM (ràng buộc ở cơ sở dữ liệu), ghi trong cùng giao dịch với giấy phép `friend-request`. Hai tài khoản tranh cùng một số thì chỉ một bên được cấp;
- lưu độc lập với hồ sơ: đổi số, gộp hay xoá khách không làm mất dấu;
- thêm hai luật: một khách chỉ được mời một lần dù đổi số chính, và một mã Zalo chỉ được mời một lần trên mỗi kênh dù hai số cùng ra một người.

- **đi theo khách khi gộp:** hồ sơ được giữ lại kế thừa dấu của hồ sơ nguồn, nên không mời lại được bằng số khác.

**Khi nào dấu được gỡ.** Căn cứ là lệnh gọi đã được giao cho trang Zalo hay chưa:

| Tình huống | Dấu | Người đó |
|---|---|---|
| Chứng minh được **chưa giao lệnh** (tiện ích chưa ghi trạng thái "sắp giao lệnh"), hoặc trang báo đã từ chối trước khi gọi; và CRM còn nhận kết quả của đúng giấy phép đó | gỡ | trở lại chờ |
| **Đã giao lệnh** mà thiếu kết quả | giữ | không rõ, dừng an toàn |
| **Không chứng minh được** đã giao hay chưa (Chrome tắt sát lúc giao lệnh) | giữ | không rõ, dừng an toàn |
| CRM đã chốt giấy phép là hết hạn, dù sau đó có báo gì | giữ | không rõ, dừng an toàn |

Báo cáo "chưa gọi" chỉ gỡ dấu do chính giấy phép (nonce) đó tạo ra. Báo cáo lặp hoặc tới muộn của giấy phép cũ không gỡ dấu của lần cấp sau. "Không tìm thấy" và "đã huỷ" khi chưa có dấu thì chọn lại được.

**Nối hồ sơ.** Khi nhận mã Zalo từ bước tìm, CRM gắn mã đó vào **đúng khách đã chọn**. Hàm nối hiện có luôn tạo khách mới khi chưa thấy mã, nên cần một thao tác gắn vào khách cho trước, an toàn khi tin nhắn của họ tới cùng lúc. Nếu mã đã thuộc khách khác thì không đổi, chỉ hiện "có thể trùng khách"; không tự gộp.

## 7. Lời chào

- Chọn từ Tin mẫu của CRM hoặc gõ tay. Thay biến bằng đúng bộ luật Tin mẫu hiện có, với tên khách của từng người.
- CRM lưu nội dung cuối cùng cho từng người lúc tạo lượt gửi; sửa Tin mẫu sau đó không ảnh hưởng.
- Tối đa 150 ký tự sau khi thay biến (số này cần đo lại, §10). Người nào vượt thì màn báo trước khi gửi, không cắt ngầm.

## 8. Ràng buộc không được vi phạm

- **K1.** Khoá phiên, cookie, `imei` không rời trang Zalo và không vào log, báo cáo hay request CRM.
- **K2. Chat ẩn.** Mã Zalo của chat ẩn không bao giờ rời trình duyệt, không có trong kết quả tìm, dữ liệu nối hồ sơ, báo cáo hay request nào, và không có lời mời nào tới chat ẩn. (Cầu nối 1.8.0 đưa danh sách ẩn từ trang sang phần nền của tiện ích để lọc; phần này vẫn trong trình duyệt và giữ nguyên.) Nhân viên và CRM chỉ thấy "không mời được", cùng kết quả với nhiều nguyên nhân khác, nên không kết luận được số đó là chat ẩn. Chưa biết danh sách chat ẩn thì chưa gọi.
- **K3.** Không có giấy phép thì không gọi. Không có đường nào gọi hai API này ngoài sổ `active-calls`.
- **K4.** Mỗi số điện thoại **tối đa một** lời mời được phát, kể cả khi bấm hai lần, hai máy, hai tài khoản, khởi động lại, mất mạng, đổi số hay gộp khách. Có thể là không lời mời nào (giấy phép hết hạn trước khi gọi).
- **K5.** Thẻ "Không liên hệ Zalo" được kiểm lúc tạo lượt **và** ngay lúc cấp giấy phép, nên gắn thẻ giữa chừng vẫn chặn được. Thẻ được tạo sẵn; CRM nhận nó bằng mã cố định, không theo tên.
- **K6.** Mỗi lượt lưu ai gửi, lúc nào, và ai đã xác nhận đồng ý. Không tick thì CRM từ chối (400), không chỉ chặn ở giao diện.
- **K7.** Số điện thoại, lời chào và mã Zalo không vào báo cáo kỹ thuật, `netError`, thống kê hay log; chỉ có số đếm và mã lỗi dạng số. Lỗi từ hai lời gọi mới không bao giờ được chuyển nguyên văn (URL có chứa tham số). Số điện thoại chỉ đi qua: danh sách khách (§4), xem trước/lưu Excel (§5), giấy phép tìm (§6). Mã Zalo mời được chỉ đi một chiều, một lần: kết quả tìm gửi về CRM. Lời chào chỉ đi qua: tạo lượt (§4) và giấy phép mời.
- **K8.** Ngắt kết nối hoặc đổi tài khoản thì lượt gửi dừng; không gửi từ tài khoản khác.

**Quyền xem rộng hơn 1.7.0.** Hiện thẻ bảng bên chỉ đọc được khách thuộc kênh Zalo đang ghép. Màn Kết bạn cần danh sách mọi khách có số. Vai trò được gửi (`Admin`, `ContentManager`, `Reviewer`) vốn đã xem được danh sách này trong CRM, nên không ai thấy thêm dữ liệu mới, nhưng thẻ bảng bên giờ có quyền rộng hơn. Giới hạn bằng API riêng: chỉ trả tên, số, trạng thái mời; 50 dòng mỗi trang; có giới hạn tần suất.

## 9. Tiêu chí nghiệm thu

| # | Tình huống | Kết quả | Kiểm bằng |
|---|---|---|---|
| AC1 | Excel có `0901234567`, ô số `901234567`, `+84901234567`, `02838123456` | ba dòng đầu cùng ra `+84901234567` (hai dòng sau báo trùng trong tệp), dòng cuối báo sai | unit, tệp `.xlsx` thật do Excel/LibreOffice lưu, và một tệp `.csv` |
| AC2 | Excel có số đã có trong CRM với tên khác | không tạo khách mới; tên và ghi chú cũ giữ nguyên; khách cũ có mặt đúng một lần trong nguồn Excel | backend |
| AC3 | Chưa tick xác nhận | nút gửi mờ; gọi thẳng API nhận 400 | Chromium + backend |
| AC4a | Bấm gửi hai lần nhanh | một lượt gửi | backend + Chromium |
| AC4b | Hai kênh cùng xin `friend-request` cho một số, đồng thời | đúng một giấy phép | backend (đồng thời) |
| AC4c | Xin lại sau khi sổ 48 giờ đã dọn; sau khi khách bị gộp; sau khi đổi số chính | không cấp | backend |
| AC4d | Hai số khác nhau tìm ra cùng một mã Zalo trên một kênh | một giấy phép; đúng một `sendreq` tới Zalo giả | backend + Chromium |
| AC4e | Khách A đã mời qua số X, gộp vào B, B chọn lại với số chính Y từ kênh khác | không cấp | backend |
| AC5 | `friend-request` thứ 31, `friend-lookup` thứ 61 trong ngày | không cấp; hôm sau từ 8:00, khi máy và tab sẵn sàng, chạy tiếp | backend |
| AC6 | 216, 225, 215, 222 | trạng thái đúng bảng §6, lượt chạy tiếp, không dừng an toàn | unit + Chromium |
| AC7 | Mã lạ; 216 trả về ở bước mời; mất mạng sau khi phát | dừng an toàn. Gỡ dừng: tên nhóm / tin cũ chạy lại, kết bạn vẫn dừng cho tới khi bấm Tiếp tục | Chromium |
| AC8 | Đóng tab Zalo ngay sau khi phát `sendreq` | người đó "không rõ", không bao giờ gửi lại | Chromium |
| AC9a | Mã tìm được là chat ẩn | không có `sendreq`; không request nào về CRM chứa mã đó | Chromium |
| AC9b | Chat chuyển sang ẩn giữa bước tìm và bước mời | không có `sendreq`; từ lúc chuyển sang ẩn, không request hay phản hồi CRM nào chứa mã đó | Chromium |
| AC9c | Chưa biết danh sách chat ẩn; tài khoản Zalo vừa đổi | không có `profile/get` hay `sendreq` tới Zalo | Chromium |
| AC9d | Đổi tài khoản, hoặc mất danh sách ẩn, trong lúc chờ Zalo trả lời bước tìm | không trả mã ra khỏi trang, không có `sendreq`, người đó trở lại chờ | Chromium |
| AC10 | Khi người đó đang chờ: gắn thẻ "Không liên hệ Zalo", đổi số chính, hoặc gộp khách | không cấp phép, trạng thái "đã huỷ" | backend |
| AC10b | Người tạo lượt bị khoá hoặc mất vai trò | lượt tạm dừng, không cấp phép | backend |
| AC11 | Xin phép lúc 19:59:00, 19:59:55 và 07:59:59 giờ Việt Nam | chỉ 19:59:00 được cấp | backend |
| AC11b | CRM cấp phép hợp lệ nhưng phản hồi tới trang sau 20:00 | không có lời gọi nào tới Zalo | Chromium |
| AC16a | 10 người liên tiếp, Zalo giả trả lời ngay | các `sendreq` cách nhau từ 5 đến 10 giây | Chromium |
| AC16b | Xin `friend-request` thứ hai sau lời mời trước 4,9 giây và 5,0 giây | 4,9: từ chối; 5,0: cấp | backend |
| AC16c | Zalo giả trả lời bước tìm chậm 4 giây cho người đầu, nhanh cho người sau | hai `sendreq` vẫn cách ít nhất 5 giây | Chromium |
| AC16d | Tin cũ hoặc tên nhóm ngay sau một lời gọi kết bạn, và ngược lại | vẫn cách ít nhất 15 giây | backend + Chromium |
| AC12a | Người đã mời nhắn tới sau khi tìm | tin gắn vào khách đã chọn, không sinh khách mới | backend |
| AC12b | Họ đã nhắn từ trước, mã đang thuộc khách khác | không đổi gì, hiện "có thể trùng khách" | backend |
| AC12c | Tin tới đồng thời với kết quả tìm | mã thuộc đúng một khách, không lỗi | backend (đồng thời) |
| AC13a | `Reviewer` gọi xem trước hoặc lưu Excel | 403 | backend |
| AC13b | Thẻ thiết bị gọi API danh sách, nhập, tạo lượt | 401/403 | backend |
| AC13c | Thẻ thiết bị của kênh A xin phép hoặc báo kết quả cho dòng của kênh B | từ chối | backend |
| AC14a | Khởi động lại Chrome khi chưa cấp phép cho người kế | chạy tiếp từ người kế | Chromium |
| AC14b | Khởi động lại sau khi **đã giao lệnh** `friend-request` cho trang, chưa có kết quả | người đó "không rõ", dừng an toàn, không gửi lại | Chromium |
| AC14c | Khởi động lại sau khi CRM đã ghi kết quả | chạy tiếp từ người kế, không gửi lại | Chromium |
| AC14d | Có giấy phép, Chrome tắt khi tiện ích **chưa ghi** "sắp giao lệnh"; hoặc trang từ chối trước khi gọi; CRM còn nhận kết quả | người đó trở lại chờ, sau đó được mời đúng một lần | backend + Chromium |
| AC14f | Chrome tắt ngay trước, và ngay sau, dòng giao lệnh (đã ghi "sắp giao lệnh") | cả hai: "không rõ", giữ dấu, dừng an toàn; tổng số `sendreq` tối đa một | Chromium |
| AC14e | Báo cáo "chưa gọi" tới sau khi CRM đã chốt hết hạn, hoặc lặp lại sau khi đã có giấy phép mới | dấu không bị gỡ | backend |
| AC15 | Chạy thành công và chạy lỗi với giá trị đánh dấu cho số, lời chào, mã Zalo, `imei`, `zpw_enk`, cookie | báo cáo kỹ thuật và log không có giá trị nào; `imei`, `zpw_enk`, cookie không có trong thông điệp qua cầu nối hay request CRM | Chromium |

## 10. Việc phải đo trên Zalo thật trước khi bật

Hai API lấy từ mã zca-js, **chưa chạy thử**. Đo bằng hai tài khoản của chính trung tâm, không dùng số khách:
- hình dạng phản hồi khi tìm thấy, không tìm thấy, và khi mời thành công;
- mã Zalo từ `friend/profile/get` có trùng mã chat khi người đó nhắn tới không (AC12 dựa vào điều này);
- mã lỗi khi đã là bạn, và độ dài tối đa của lời chào.

Công tắc ở CRM có ba mức: **tắt** (mặc định), **chỉ số thử** (chỉ gửi được tới các số ghi trong cấu hình, dùng để đo), và **bật**. Chỉ bật khi đo xong.

## 11. Rủi ro

- **Tài khoản nhân viên bị Zalo hạn chế hoặc khoá**, mất quyền vào lịch sử chat. Mức 30 mỗi ngày là số tự đặt, không phải mức an toàn được Zalo công bố. Nhịp 5–10 giây nhanh hơn nhịp 15–20 giây của các lời gọi khác, nên rủi ro này tăng.
- **Liên hệ khi chưa có đồng ý** có thể trái quy định bảo vệ dữ liệu cá nhân và chống tin rác. Ô xác nhận chỉ ghi lại lời khai của nhân viên, không chứng minh khách đã đồng ý. Trung tâm nên hỏi người phụ trách pháp lý.
- **Zalo đổi API:** mã lạ thì dừng an toàn, không lặp.
- **Đọc `.xlsx` tự viết:** tệp có mật khẩu hoặc `.xls` cũ sẽ báo không đọc được và gợi ý lưu lại dạng `.xlsx`/`.csv`.

## 12. Để người làm quyết

Tên bảng và cột, hình dạng API, cách chia tệp trong tiện ích, chữ chi tiết trên màn, cách phân trang. Tên tiện ích và README phải bỏ chữ "chỉ nhận".

Thứ tự giao đề xuất: (1) CRM: bảng, luật giấy phép, API; (2) nhập Excel; (3) hai lời gọi Zalo; (4) màn Kết bạn; (5) đo thật rồi bật.
