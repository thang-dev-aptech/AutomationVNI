# Extension Zalo cá nhân → CRM

Extension Manifest V3, JavaScript thuần; đưa mọi chat có tin về CRM, trừ chat ẩn. Chỉ gửi tin nhắn khi nhân viên bấm gửi trong CRM (từ bản 1.17.0, mặc định tắt ở CRM, xem mục **Gửi tin từ CRM**) và chỉ gửi lời mời kết bạn khi nhân viên yêu cầu (từ bản 1.9.0, mặc định tắt ở CRM).

## Chạy thử trên máy (backend + CRM + tiện ích)

Cần .NET SDK 10, Node.js, Docker và Chrome. Các lệnh bắt đầu từ thư mục gốc repository.

**1. Backend.** Zalo cá nhân tắt sẵn trong `appsettings.json`, phải bật. Lần đầu chạy một lần (cấu hình lưu ngoài repository, chỉ có tác dụng ở môi trường Development):

```bash
cd src/Backend.Api
dotnet user-secrets set "ZaloPersonal:Enabled" "true"
```

Mỗi lần chạy:

```bash
docker compose -f docker-compose.dev.yml up -d --wait
cd src/Backend.Api
dotnet run
```

API ở `http://localhost:5068`, tự áp migration và tạo tài khoản admin dev khi database còn trống. Lần đầu với database trống, log có một dòng `fail` về bảng `__EFMigrationsHistory`: bình thường, bảng chưa có nên được tạo ngay sau đó.

**2. CRM.** Tạo tệp `CrmApp/.env.local` (không commit) có một dòng:

```
VITE_ZALO_EXTENSION_ID=naapfeeaajikgifjbacbondahhpgdlnh
```

Rồi chạy ở cửa sổ khác:

```bash
cd CrmApp
npm install
npx vite --port 5173 --strictPort
```

Phải là cổng **5173**: `npm run dev` của CrmApp mở cổng 5174, mà bản dev của tiện ích chỉ nhận `http://localhost:5173`. ClientApp cũng dùng 5173 nên không chạy cùng lúc. Đăng nhập bằng tài khoản dev trong [`Readme.md`](../../Readme.md#4-admin-dev-login).

**3. Tiện ích.** Làm theo mục **Cài và kết nối** bên dưới. Khi có bản mới: vào `chrome://extensions` bấm **Tải lại** ở tiện ích, rồi tải lại tab Zalo. Chỉ sửa trong `extensions/zalo` thì không cần chạy lại backend hay CRM.

**4. Kết bạn (tùy chọn).** `ZaloFriendInvites:Mode` mặc định là `Off`. `TestPhones` chỉ mời các số đã khai, `On` mời được cả thành viên nhóm. Hai mức này gửi lời mời **thật** từ tài khoản Zalo đang mở, nên thử `TestPhones` trước, trong `src/Backend.Api`:

```bash
dotnet user-secrets set "ZaloFriendInvites:Mode" "TestPhones"
dotnet user-secrets set "ZaloFriendInvites:TestPhones:0" "SO_DIEN_THOAI_THU"
```

Đổi cấu hình xong phải chạy lại backend.

| Gặp | Kiểm tra |
|-----|----------|
| CRM không có mục Zalo cá nhân, API `/api/zalo-personal/…` trả 404 | Chưa bật `ZaloPersonal:Enabled`, hoặc chưa chạy lại backend |
| Tiện ích không nhận ra CRM | CRM không ở cổng 5173, hoặc thiếu `VITE_ZALO_EXTENSION_ID` (sửa xong phải chạy lại Vite) |
| Màn kết bạn báo "CRM chưa bật gửi lời mời kết bạn" | `ZaloFriendInvites:Mode` còn là `Off` |

**Chạy test** (không cần backend hay Zalo):

```bash
cd extensions/zalo
node --test test/core.test.mjs test/connect.test.mjs test/quickreply-parity.test.mjs test/hook.test.mjs test/sheet.test.mjs test/send.test.mjs
node scripts/build-extension.mjs --check
```

## Cài và kết nối (bản 1.5.1, một nút)

1. Mở `chrome://extensions`, bật **Chế độ dành cho nhà phát triển** và chọn **Tải tiện ích đã giải nén**, chọn thư mục `extensions/zalo`. Bản giải nén có trường `key` nên ID luôn là `naapfeeaajikgifjbacbondahhpgdlnh`; CRM đọc ID này từ `VITE_ZALO_EXTENSION_ID` (xem `CrmApp/.env.example`). Bản phát hành sẽ đi qua Chrome Web Store, ID do Web Store cấp.
2. Bấm biểu tượng tiện ích: popup mở ra (không còn mở tab riêng). Bấm **Kết nối**. Phần nền tự làm các bước:
   - không có tab Zalo thì mở `https://chat.zalo.me/`; đang có đúng một tab thì dùng tab đó. Tiện ích chưa chạy trong tab, chưa thấy tài khoản nào trong tab, hoặc tài khoản đã ghép từ trước, thì tải lại tab một lần (không khi đang có lượt gọi Zalo ở pha gửi). Chưa ghép mà tab đang chạy tốt thì không tải lại, để không mất các tin Zalo đã tải; từ hai tab trở lên thì dừng và báo, không tự đóng tab;
   - chờ đăng nhập Zalo (quét QR) tối đa 3 phút;
   - đang mở sẵn CRM thì tải lại tab đó một lần; chưa có thì mở trang Zalo cá nhân của CRM trong danh sách (nhiều địa chỉ mà không có tab nào đang mở thì hỏi chọn), chờ đăng nhập CRM tối đa 5 phút. Chữ đang gõ dở ở hai trang có thể mất khi tải lại;
   - trang CRM (người có quyền: Admin, hoặc nhân viên được cấp **Ghép Zalo cá nhân**) xin token ghép một lần qua cổng `vni-crm/1`; phần nền đổi token cùng `verifier` của nó lấy mã thiết bị;
   - chờ Zalo tải danh sách chat ẩn (quá 60 giây thì tải lại tab Zalo một lần).
3. Nhân viên ghép một tài khoản Zalo chưa có trong CRM thì popup hiện cảnh báo, phải tick **Tôi hiểu, đây là Zalo dùng cho công việc** rồi mới **Đồng ý và kết nối**. Tài khoản Admin đã ngắt thì nhân viên không bật lại được.
4. Không cần chọn chat: chat nào có tin (cả tin Zalo Web tải lại lúc mở trang) tự được thêm vào danh sách đưa về CRM, trừ chat ẩn. Tối đa 500 chat; quá thì bỏ chat lâu không có tin nhất, chat đó có tin mới thì lại được thêm. Tin cũ hơn 5 phút so với lúc chat được thêm là lịch sử, không tính chưa đọc.
5. Menu **⋯** có **Mở toàn trang**, **Chép báo cáo kỹ thuật** và **Ngắt kết nối** (bấm hai lần). **Gỡ dừng an toàn** vẫn là nút riêng.

Bản giải nén cũ từng ghép với địa chỉ CRM không còn trong danh sách thì tự gửi bàn giao như nút Ngắt rồi về "Chưa nối", popup giải thích và chỉ cần bấm **Kết nối** lại.

## Danh sách địa chỉ CRM và bản phát hành

- Nguồn duy nhất: `crm-origins.json`. Mục `devOnly: true` (localhost) chỉ vào bản dev. Địa chỉ thật phải là `https`, đúng tên miền, không ký tự đại diện, không đường dẫn.
- Sau khi sửa danh sách: `node extensions/zalo/scripts/build-extension.mjs` sinh lại `manifest.json` (`host_permissions`, `externally_connectable`, CSP `connect-src`, `key` của bản dev) và `crm-origins.js`. `--check` báo lỗi nếu chưa sinh lại (test cũng kiểm).
- Bản phát hành: `node extensions/zalo/scripts/build-extension.mjs --release` dựng `extensions/zalo/dist/release/` và `dist/vni-zalo-<phiên bản>.zip`, không có localhost và không có `key`. Script từ chối dựng khi danh sách không có địa chỉ thật.
- Logo, biểu tượng và font hiện là **bản tạm** (xem `assets/README.md`). Trên máy có mạng tới vni.edu.vn, chạy `bash extensions/zalo/scripts/fetch-brand-assets.sh` để chép logo và font thật của trang.

## Quyền

Extension có host permission cho `https://chat.zalo.me/*` và đúng các địa chỉ CRM trong `crm-origins.json`, cấp lúc cài nên không còn hộp hỏi quyền khi kết nối. `externally_connectable` chỉ liệt kê các địa chỉ CRM đó và không khai `ids`, nên tiện ích khác không nối được; phần nền chỉ nhận cổng từ khung chính của tab trên đúng địa chỉ, và luôn gọi API tới `sender.origin` của cổng đã kiểm. Cổng chỉ mang trạng thái, tên Zalo đã bỏ dãy số, `challenge` và token một lần: không UID, không số điện thoại, không mã thiết bị. `storage` giữ cấu hình và mã thiết bị trong trusted extension context; hàng đợi tin nằm trong IndexedDB service worker. `alarms` dùng cho heartbeat 1 phút, thử gửi lại và luồng Kết nối. Không có quyền `tabs`, không có mã từ xa hay `eval`. Lời gọi gửi tin Zalo chỉ chạy cho lượt nhân viên đã bấm gửi trong CRM (mục **Gửi tin từ CRM**).

Mã thiết bị chỉ được lưu trong `chrome.storage.local` với `TRUSTED_CONTEXTS`, chỉ gửi trong Bearer header tới CRM. Request bỏ credentials, timeout và chặn redirect. Tin của chat ẩn không vào hàng đợi hoặc request mạng. Mỗi lần Zalo Web mở lại, tiện ích giữ tin trên máy và chỉ gửi sau khi Zalo trả danh sách chat ẩn mới.

## Kiểm tra

Chạy test thuần và Chromium giả từ repository:

```sh
node --test extensions/zalo/test/*.test.mjs
```

Test Chromium mở trình duyệt headless với hồ sơ tạm, trang Zalo giả và CRM giả trên loopback (bản chép của tiện ích, danh sách CRM thay bằng CRM giả, bỏ `key`). Trang CRM giả nối cổng `vni-crm/1` như CRM thật nên nút **Kết nối** chạy hết luồng. Không đăng nhập Zalo hay CRM thật.

## Đồng bộ ban đầu sau khi ghép (từ bản 1.5.1, sửa ở 1.5.2)

Zalo Web tự tải tin lúc mở trang (tin nhận khi trang đóng, tin của chat đang xem), thường **trước** khi ghép xong. Trước bản 1.5.1, tiện ích bỏ các tin này nên CRM gần như trống tới khi có tin mới.

- Hook giữ tối đa 1.000 tin gần nhất (tổng độ dài JSON của các tin không quá 2.000.000 ký tự; quá thì bỏ tin cũ nhất) **trong bộ nhớ của trang Zalo**, không ghi ra đâu cả. Ghép xong và khi tab đã nhận danh sách chat ẩn, phần nền xin trang phát lại; tin đi lại đường cũ nên chat ẩn vẫn bị lọc, tin đã gửi không vào hàng đợi lần nữa (CRM cũng bỏ trùng). Đổi tài khoản Zalo trên trang thì bộ giữ bị xoá; tin của tài khoản khác không bao giờ được phát lại. Tải lại trang cũng xoá bộ giữ. Tin trang đọc được trước khi biết UID đăng nhập không được giữ để phát lại.
- **Phát lại đúng thứ tự (1.5.2)**: các tin liên tiếp cùng nguồn và cùng lệnh được gộp thành sự kiện tối đa 50 tin; thứ tự nhận được giữ nguyên, không gộp theo nhóm toàn cục.
- **Chỉ phát lại khi tab đã biết danh sách ẩn, không có đơn lưu riêng (1.5.2)**: phần nền chỉ gửi lệnh phát lại tin cho tab khi tab đó đã báo danh sách chat ẩn của đúng UID đã ghép (`hiddenDocs[tab] = { uid, docId }` trong `storage.session`, xoá cùng lúc với mọi đường đóng cổng). Lệnh mang `docId` của tài liệu đó; cầu nối từ chối (`sai-tai-lieu`) lệnh của tài liệu khác trước khi chuyển cho hook, nên tin phát lại đi thẳng qua cổng đã mở, không vào bộ giữ 300 sự kiện. Mỗi lần ghép có một thế hệ `pairGen` (tăng đơn điệu, bộ đếm `lastPairGen` sống qua ngắt kết nối), ghi cùng lệnh lưu với mã thiết bị; trang chỉ phát mỗi thế hệ một lần, phần nền bỏ sự kiện phát lại nếu không còn mã thiết bị, khác UID đã ghép hoặc khác thế hệ (trước cổng và trước mọi ghi trạng thái). Thử lại sau 2, 5, 15, 30, 60, 90 và 119 giây, khi phần nền thức dậy và ngay khi tab nhận danh sách ẩn; hạn 2 phút tính theo `|now - pairedAt|`. Lệnh phát lại không có tin (chỉ để hook báo lại tài khoản) không mang `docId`.
- **Hạn chế**: nếu danh sách chat ẩn không về trong 120 giây sau ghép (và còn lựa chọn chat cũ chờ ở `pairRestore`), tin tải trước khi ghép không được phát lại cho lần ghép đó. Lệnh phát lại cũng chỉ gửi sau khi `pair()` đã quyết định xong `pairRestore` (`pairSettled`; phần nền khởi động lại thì tự coi là đã xong).
- Không thêm lời gọi nào tới Zalo. Chat có tin vào danh sách như mọi khi, nên lịch sử nhóm (mục dưới) vẫn theo giới hạn cũ.
- **Danh sách hội thoại đầy đủ chưa lấy được**: chưa rõ Zalo Web nạp danh sách đó từ đâu (zca-js cho thấy có thể là IndexedDB của trình duyệt hoặc gói đồng bộ protobuf từ điện thoại, cả hai đều không đi qua `JSON.parse`). Báo cáo kỹ thuật có mục `dongBo` để đo trên Zalo thật:
  - `hinhGoi`: dạng các gói trang đọc được (`json`, `worker`, `ws<lệnh>`), chỉ gồm tên trường trùng **chính xác** (phân biệt hoa thường) một tên có thật trong mã zca-js (commit `7d514b9`, khoảng 770 tên, danh sách tĩnh trong `core.js`); khoá khác là `?`; object có nhiều khoá lạ, khoá giống mã (quá 3 chữ số) hoặc hơn 40 khoá chỉ ghi `:map`. Lớp nền phân tích lại từng dòng bằng đúng ngữ pháp của `shapeOf`; dòng sai bị bỏ và cộng vào `hinhGoiKhac` (cùng số dòng cầu nối cắt vượt 150). Không có giá trị nào. **Hệ quả chấp nhận được**: nếu một khoá động trùng nguyên văn một tên trường Zalo (ví dụ khoá là chữ `content`) thì chuỗi đó hiện ra; chuỗi này đã nằm trong danh sách công khai của zca-js nên không tiết lộ thêm gì về người dùng.
  - `khoTrang`: tên cơ sở dữ liệu và kho IndexedDB của trang; chỉ tên trong danh sách cố định (`conversations`, `messages`, `zdb`...) được giữ nguyên, dạng `<tên><dấu><4+ chữ số>` thành `<tên><dấu>#`, mọi tên khác thành `?`, kèm số dòng. Chỉ đếm, không đọc dòng nào.
  - `choDanhSachAnMs`: từ lúc trang bắt đầu tải tới lúc có danh sách chat ẩn (5 lần gần nhất); `chatDauSauGhepGiay`, `tinDauSauGhepGiay`; `treTinMoi` và `treTuZalo` (trung vị, lớn nhất của 30 tin gần nhất).
  - `banGhiKho` (1.5.3): dạng bản ghi của bốn kho `conversation`, `message`, `friend`, `group` trong cơ sở dữ liệu `zdb_#`, mỗi dòng `{ kho, dang, n }`. Đọc tối đa 5 bản ghi mỗi kho và 40 bản ghi cả lượt bằng `getAll` có giới hạn trong giao dịch chỉ đọc, chỉ khi bấm chép báo cáo, trong hạn chót chung 3 giây (quá hạn thì cả `khoTrang` lẫn `banGhiKho` rỗng). Chỉ lấy khoá tầng 1 của bản ghi; khoá chỉ được ghi tên khi đã xác minh (keyPath của kho/index thuộc danh sách tên cố định, hoặc có ở ít nhất 2 mẫu mà mỗi mẫu có từ 3 khoá thuộc danh sách), còn lại là `?`; giá trị chỉ ghi kiểu (`{}`, `[]` hoặc để trống). Bản ghi có dưới 2 khoá xác minh, từ 2 khoá `?`, hơn 40 khoá hoặc khoá dạng mã thì là `map`. `banGhiKhoKhac` là số dòng phần nền bỏ vì sai dạng. Không ghi, không tạo, không nâng phiên bản cơ sở dữ liệu của trang.
  - `truongTin` (1.9.6): tên trường và kiểu (`chu`, `so`, `json`, `ma-hoa`...) của bản ghi trong kho `message`, tối đa 40 tên chỉ gồm chữ cái và `_`, có ở ít nhất hai bản ghi mẫu. Không bao giờ có giá trị.
  - `thanhVien` (1.9.8): đo xem phản hồi hỏi tên nhóm có kèm danh sách thành viên không, tối đa 20 nhóm gần nhất. Mỗi dòng chỉ có số và đúng/sai: `tong`, `trongMemVer`, `trongCurrent`, `conThem`, `khoaXem`, `laQuanTri`; `null` là phản hồi không có trường đó. Không có mã nhóm, mã hay tên thành viên, và không thêm lời gọi Zalo nào. Đóng trình duyệt thì số đo mất. Chưa đo trên Zalo thật.
  - `choAnSauHookMs`, `choAnSauDangNhapMs` (1.5.3): thời gian chờ danh sách ẩn tính từ lúc hook nạp và từ lúc thấy đăng nhập (5 lần gần nhất; mỗi cặp tài liệu và UID chỉ ghi mẫu đầu tiên, cũng áp cho `choDanhSachAnMs`); `taiLaiAnCham`: số lần phần nền tải lại tab Zalo vì quá 60 giây chưa có danh sách ẩn (chỉ tính khi tải lại thành công).

### Danh sách hội thoại có sẵn (từ bản 1.6.0)

Sau khi ghép và đã biết danh sách chat ẩn, trang đọc kho `conversation` trong IndexedDB của Zalo Web và đưa các hội thoại chưa có trong danh sách CRM vào danh sách (cùng đường `PUT chats`, không thêm lời gọi mạng nào tới Zalo, không đổi API của CRM).

- Chỉ đọc cơ sở dữ liệu có tên đúng `zdb_<UID đăng nhập>` của tài khoản đang ghép (không bao giờ đọc DB của tài khoản khác; không có UID đăng nhập thì không đọc), chỉ hai trường `userId` và `isGroup` của mỗi bản ghi (tối đa 600), giao dịch chỉ đọc, hạn chót 3 giây. Không đọc tên, ảnh hay nội dung.
- Chat ẩn (kể cả nhóm ẩn dạng `g<số>`) không bao giờ vào danh sách. Chỉ nhập khi đúng một tab Zalo đang mở và tab đó đã báo danh sách chat ẩn của đúng tài khoản; chỉ nối thêm vào cuối danh sách (không bỏ, không đổi chat đã có), tối đa 500 chat.
- Mỗi lần ghép chỉ đọc một lần. Nếu lần nhập bị bỏ (nhiều tab, chưa biết danh sách ẩn, đang khôi phục lựa chọn) thì không thử lại: ghép lại để nhập lại.
- Chat chỉ có trong danh sách hiện tên là mã chat cho tới khi có tin (tiện ích không chủ động hỏi Zalo tên chat). Khi danh sách có chat loại này mà có từ hai tab Zalo, tiện ích hoãn cả lượt lưu danh sách chat (không gửi danh sách thiếu) cho tới khi chỉ còn một tab.
- **Lời gọi chủ động tới Zalo cho nhóm chưa có tin mới (từ 1.9.6):** nhóm do CRM khôi phục hoặc chỉ có trong danh sách hội thoại được lấy tin cũ và hỏi tên khi nằm trong danh sách 15 nhóm (xem dưới). Ngoài 15 nhóm đó, tiện ích chỉ hỏi tên nhóm đã có tin thật đi qua máy này (`msgSeen`). Bản 1.6.0–1.9.5 không gọi cho nhóm chưa có tin mới, nên máy mới ghép có thể không lấy được tin cũ nào.
- Báo cáo kỹ thuật `dongBo.dsHoiThoai`: chỉ số nguyên và boolean/null (`khopKho`, `soDoc`, `soHopLe`, `soAn`, `soMoi`, `soBoHong`, `boQuaNhieuTab`, `boQuaChuaBietAn`, `boQuaDangKhoiPhuc`, `boQuaSaiTheHe`, `boQuaSaiTaiLieu`, `hoanPutNhieuTab`). Chưa xác minh trên Zalo thật: tên DB có đúng dạng `zdb_<UID>` hay không; nếu không khớp thì `khopKho` là false và không có gì được nhập.

## Lấy lịch sử nhóm (từ bản 1.4.0)

Từ bản 1.4.0 tiện ích lấy tin cũ của **từng nhóm** bằng API HTTP mà Zalo Web dùng (`getrecentv2`/`getoldv2` của dịch vụ `group_cloud_message`, như `getCloudMessage` của zca-js). Mỗi lần hỏi đúng một nhóm, tối đa 50 tin. Phần tự động hỏi tối đa 2 lần mỗi nhóm; muốn cũ hơn thì nhân viên bấm **Lấy thêm tin cũ** (mục dưới).

- **Phần tự động có trần 100 tin mỗi nhóm, tính theo lần cài.** Ngắt kênh, ghép lại hay đổi CRM không đặt lại bộ đếm (nằm trong IndexedDB). Chỉ có hai cách về đầu: gỡ tiện ích rồi cài lại, hoặc Admin bấm **Ngắt và xoá toàn bộ** trong CRM rồi ghép lại (từ 1.9.6, CRM báo qua trường `historyEpoch` của `POST /pair`; mỗi lần xoá chỉ đặt lại một lần và chỉ cho đúng tài khoản đó). Giới hạn 60 lời gọi mỗi giờ và 200 mỗi ngày do CRM đếm, không bị đặt lại.
- **Chat cá nhân không lấy thêm**: Zalo không có API tương tự. Chat cá nhân giữ phần tin cũ đã có từ bản 1.3.0.
- Tiện ích không còn tự gửi lệnh 510/511. Nút "Thử lấy tin cũ" đã bỏ.
- Mọi lời gọi cần **giấy phép của CRM** (`POST active-calls`, dùng một lần, hạn 10 giây): CRM quyết định máy chính, khoảng cách (15 giây cùng máy tính từ lúc cấp lượt trước, 120 giây khác máy), 60 lời gọi mỗi giờ và 200 mỗi ngày (giờ Việt Nam). Tên nhóm cũng đi qua giấy phép này. Trang Zalo kiểm lại hạn phát ngay trước khi gọi.
- **Dừng an toàn**: lời gọi không rõ kết quả, hoặc Zalo báo lỗi, thì CRM dừng mọi lời gọi của kênh. Popup hiện lý do; chỉ bấm "Gỡ dừng an toàn" mới chạy tiếp. "Tạm dừng"/"Tiếp tục" chỉ là lệnh cục bộ, không gỡ được dừng an toàn.
- Không hỏi nhóm ẩn. Chỉ chạy khi **đúng một** tab Zalo đang mở: hãy chỉ mở một tab Zalo trong lúc lấy lịch sử.
- Báo kỹ thuật có `lichSu` (chỉ số đếm và lý do, không có mã nhóm, tên hay nội dung) và ba cờ `coImei` (thấy mã thiết bị trong địa chỉ `getServerInfo` của trang), `coMaTrongKho` (trang có tự lưu mã, chỉ để chẩn đoán), `coDiaChiLichSu`.

**Bước triển khai.** Cập nhật mọi máy đã ghép lên 1.4.0 và tải lại mọi tab Zalo trước khi để tự chạy. CRM không cấp giấy phép cho tới khi mọi máy của kênh đã "bàn giao" (gửi một lần khi cập nhật) và đã qua thời gian chờ sau máy từng chạy 1.3 (tối đa khoảng 25 giờ). Máy không còn dùng thì admin thu hồi trong CRM; trước khi thu hồi một máy 1.3, hãy đóng tab Zalo hoặc cập nhật tiện ích trên máy đó. Popup hiện "Chờ các máy khác cập nhật" trong lúc chờ.

**API cloud** lấy hình dạng từ zca-js (2026-11-27). Nếu Zalo đổi API, tiện ích dừng an toàn (`sai-du-lieu`, `loi-zalo-<mã>`), không lặp. Lần thử thật đầu nên xem `coImei`, `coDiaChiLichSu` và lý do dừng.

**Mã riêng của một nhóm (1.9.10).** Hai mã là câu trả lời về mục đang hỏi chứ không phải lỗi của tài khoản, nên chỉ chốt mục đó rồi sang nhóm sau: `10002` (mục không có lịch sử nhóm để đọc; suy ra từ các thư viện mã nguồn mở, Zalo không công bố nghĩa) và `-69` (Zalo Web gọi là `ERR_STOP_RETRY`: hết tin). Lý do chốt ghi là `zalo-<mã>`, báo cáo đếm ở `tin-cu-het_<mã>`. Nếu `tin-cu-het_10002` bằng số nhóm thì phải xem lại nghĩa của mã. Mọi mã khác vẫn dừng an toàn.

### Nút "Lấy thêm tin cũ" (cho mọi chat từ bản 1.20.0)

Mở ô **Tin cũ** ở bảng bên rồi bấm **Lấy thêm tin cũ**. Không cần mở từng chat, chỉ cần để tab Zalo mở. Bản 1.15.0–1.19.0 chỉ lấy cho nhóm đang mở.

- **Một lần bấm là một đợt:** tối đa 5 lô tin cá nhân, rồi mỗi nhóm CRM đã nhận một trang tối đa 50 tin, nhóm có tin gần đây đi trước. Bấm lần nữa thì lùi tiếp về trước, kể cả từ chỗ phần tự động dừng ở 100 tin.
- **Tin cá nhân:** Zalo trả mỗi lô là tin của nhiều người, không chọn được từng người. Chỗ đã lùi tới dùng chung với nút **Tải thêm chat cũ**; người chưa có trong CRM cũng sẽ hiện.
- **Mỗi lượt vẫn là một lời gọi có giấy phép CRM,** cách nhau 15–20 giây, trong trần 60 lời gọi/giờ và 200 lời gọi/ngày (lô cá nhân tối đa 30/ngày). 40 nhóm mất khoảng 15 phút. Hết lượt thì đợt tự đợi và chạy tiếp. Mỗi trang phải gửi xong về CRM rồi mới hỏi trang sau.
- **Tạm dừng** và **Tiếp tục** dùng chung cho đợt và phần tự động. Tiện ích khởi động lại thì đợt chạy tiếp; ngắt kết nối thì bỏ đợt.
- Nhóm ẩn (kể cả ẩn giữa đợt), nhóm CRM chưa nhận và nhóm đã hết tin thì bỏ qua. Danh sách 15 nhóm và 2 lượt mỗi nhóm của phần tự động không áp dụng cho nút và không bị nút tiêu mất.
- Lô cá nhân lỗi thì chỉ bỏ phần cá nhân của đợt và nói lý do. Zalo báo lỗi khi lấy tin nhóm thì theo luật dừng an toàn chung; nhóm đó bị bỏ qua trong đợt này; gỡ dừng rồi bấm **Tiếp tục** để lấy nốt các nhóm sau.
- Kết bạn sắp tới giờ thì đi trước đợt.
- Sau **Ngắt và xoá lịch sử chat**, CRM vẫn bỏ qua tin có trước mốc xoá, kể cả tin lấy bằng nút này.

## Ảnh đại diện và số điện thoại của tài khoản đã ghép (kế hoạch 16/12/2026)

Tiện ích gửi lên CRM ảnh đại diện và **trạng thái** số điện thoại của chính tài khoản Zalo đang ghép (không phải của khách). Chỉ Admin thấy, trong Cài đặt → Zalo cá nhân.

- **Nguồn:** object `profile` mà Zalo Web tự đọc (`userId`, `avatar`, `phoneNumber`, như `fetchAccountInfo` của zca-js). Chỉ nhận khi `userId` trùng UID đăng nhập; hồ sơ của người khác bị bỏ. Trường nào trang không có thì coi là chưa biết, không xoá dữ liệu cũ.
- **Ảnh:** chỉ HTTPS, đúng máy chủ ảnh theo `AVATAR_HOST` (`core.js`, trùng `ZaloPersonalProfileRules.AvatarHostRegex` ở backend), cổng mặc định, không phần sau `#`, không tham số nào ngoài chữ ký ảnh `?key=…&time=…` của máy chủ ảnh kiểu mới (`s120-26-…`; `AVATAR_SIGNED` ở `core.js`, trùng `SignedQueryRegex` ở backend). Ảnh miền khác bị bỏ và CRM hiện chữ cái đầu. CRM tải ảnh với `referrerPolicy="no-referrer"`.
- **Số:** hook phân loại ngay trong trang (`classifyOwnPhone`, cùng bảng quy tắc với backend): `full`, `hidden` (có ký tự che), `missing` (trống), `unverified` (còn lại). **Chữ số không bao giờ rời trang**: sự kiện DOM, bộ nhớ tiện ích, hàng đợi, báo cáo và request chỉ có trạng thái. Vì kênh DOM giữa trang và tiện ích không riêng tư, `full` được gửi thành `unverified` cho tới khi có đường truyền riêng (kế hoạch mục 3.2). Backend và CRM đã sẵn sàng cho `full` kèm số E.164 (CRM che số, bấm mới hiện).
- **Gửi:** `PUT /api/zalo-personal/profile` của đúng liên kết và UID đang ghép, chỉ khi tab của tài khoản đó đang mở. Mỗi phần giữ lần thấy mới nhất (backend cũng so `observedAt`). CRM chưa có API này (404/405) thì nghỉ 24 giờ; 400/403 thì bỏ bản chờ; lỗi mạng thì thử lại có giãn cách. Lỗi hồ sơ không khoá tin, danh sách ẩn hay ghép nối. Ngắt tài khoản trong CRM xoá hồ sơ; ghép lại không khôi phục.
- **Chưa đối chiếu trên Zalo Web thật** (kế hoạch mục 1): tên trường, miền ảnh và các dạng số mới lấy từ zca-js và dữ liệu giả. Lần thử thật đầu nên xem CRM hiện ảnh hay chữ cái đầu, và trạng thái số.

## Ngắt và xoá lịch sử chat (kế hoạch 16/12/2026)

Trong CRM, Admin (hoặc nhân viên là người ghép duy nhất của tài khoản đó) bấm **Ngắt và xoá lịch sử chat**, qua hai bước và gõ đúng tên tài khoản. CRM ngắt tài khoản, ẩn ngay mọi hội thoại, rồi một tiến trình nền xoá hẳn hội thoại, tin, ghi chú, nhãn, lịch hẹn gửi và liên kết khách của tài khoản đó theo từng lô. Hồ sơ khách, số đã lưu và cơ hội vẫn giữ.

- **Tiện ích không cần sửa gì để xoá:** thiết bị bị thu hồi như ngắt thường (401, tiện ích tự xoá token, danh sách chat, hàng đợi).
- **Ghép lại trong lúc đang xoá:** CRM trả 409 `dang-xoa-lich-su`; popup báo "CRM đang xoá lịch sử chat của tài khoản này. Thử ghép lại sau ít phút." Tiện ích không tự thử lại và không đổi trạng thái đã lưu.
- **Tin cũ hơn lúc xoá:** sau **Ngắt và xoá lịch sử chat**, tin có giờ gửi trước mốc xoá bị bỏ qua (`duplicate`) khi ghép lại, nên lịch sử đã xoá không quay lại. Muốn lấy lại tin cũ thì Admin dùng **Ngắt và xoá toàn bộ** (dưới đây).
- **Bản sao lưu:** bản `pg_dump` giữ 7 ngày. Dữ liệu đã xoá còn trong các bản sao lưu cũ tối đa 7 ngày rồi hết theo vòng giữ; xoá trong CRM không đụng tới bản sao lưu.

### Ngắt và xoá toàn bộ (chỉ Admin)

Xoá như trên, thêm: khách được tạo tự động từ tài khoản này và chỉ có ở tài khoản này (cùng ghi chú, nhắc việc, thẻ, số phụ, cơ hội), lời mời kết bạn, danh sách chat đã chọn và hồ sơ tài khoản. Màn xác nhận hiện số lượng trước khi xoá. Khách nhập tay, khách từ Excel, khách đã gộp với hồ sơ khác nguồn và khách còn liên kết ở Facebook, Zalo OA hay Zalo khác được giữ. CRM giữ mã tài khoản, nhật ký thao tác và sổ đếm lời gọi Zalo.

Ghép lại sau đó được tính như tài khoản mới: tin cũ không bị chặn và tiện ích lấy lại từ đầu (tối đa 15 nhóm, 100 tin mỗi nhóm). Chat cá nhân vẫn không lấy được tin cũ vì Zalo không có API đó.

## Lấy tên nhóm (từ bản 1.3.0)

Zalo Web chỉ tải danh sách nhóm kèm mã, còn tên nhóm nằm trong bộ nhớ của trang, nên tiện ích ít khi thấy tên và hiện "Nhóm chưa rõ tên". Từ bản 1.3.0, khi có nhóm chưa tên, tiện ích nhờ chính trang Zalo hỏi tên giống `getGroupInfo` của zca-js: một lần POST `getmg-v2` tới dịch vụ nhóm của Zalo (chỉ chấp nhận https và `zalo.me` hoặc `*.zalo.me`), tối đa 20 nhóm mỗi lần, dùng cookie của trang. Đây là thêm một loại lời gọi Zalo: dùng chung nhật ký với lịch sử nhóm nên cùng giới hạn (cách nhau ít nhất 15 giây, 60 mỗi giờ, 200 mỗi ngày), mỗi lúc chỉ một lần gọi; từ bản 1.4.0 cũng cần giấy phép của CRM và đi qua cùng một ô chạy với lịch sử. Mã nhóm ẩn không bao giờ được gửi. Mỗi nhóm hỏi một lần rồi nghỉ 24 giờ.

- Khoá phiên (`zpw_enk`) chỉ nằm trong trang; phần nền chỉ gửi mã nhóm sang trang và nhận về tên cùng kết quả `{ok, reason, count}`.
- `zpw_ver` và `zpw_type` lấy từ địa chỉ trang tự gọi (Performance API, chỉ đọc); chưa thấy thì không đoán, chờ lượt sau (`khong-ro-phien-ban`).
- Lỗi nào khác (mạng, Zalo báo lỗi, giải mã, dữ liệu sai) thì dừng hẳn và không tự gọi nữa, popup ghi lý do. Bấm "Thử lấy tên nhóm" để chạy lại; nút này cũng cho phép hỏi lại các nhóm đã hỏi.
- Phần nền bị Chrome tạm dừng giữa lúc gửi: không rõ kết quả, không gửi lại và dừng (`khong-ro-ket-qua`) tới khi bấm "Thử lấy tên nhóm".
- Báo cáo kỹ thuật có `tenNhom` (chỉ số đếm: trạng thái, lý do, số nhóm chưa tên, số lần hỏi, số tên nhận được).

## Chưa hỗ trợ

- Chat mã hóa đầu cuối mà trang không giải mã được.
- Tin tới lúc không có tab Zalo nào mở chỉ về CRM khi Zalo Web được mở lại và tự tải tin cũ.
- Lịch sử chỉ gồm những tin Zalo Web tự tải (mở chat, cuộn lên). Từ bản 1.4.0 tiện ích tự lấy thêm tối đa 100 tin cũ mỗi nhóm, và từ bản 1.15.0 nhân viên bấm lấy thêm được, từ bản 1.20.0 cho mọi chat (xem mục trên).
- Chat cá nhân chỉ có tên khi người kia nhắn; nhóm có tên sau khi Zalo tải thông tin nhóm hoặc sau khi tiện ích hỏi tên nhóm (xem mục trên).
- Tự động gửi hoặc lên lịch gửi tin Zalo; gửi tệp, video hay nhiều ảnh một lúc từ CRM. Trả lời bằng chữ hoặc một ảnh: xem mục Gửi tin từ CRM. Lời mời kết bạn: xem mục Kết bạn.
- Tự đoán UID khi dữ liệu tài khoản chưa xuất hiện trong trang.

## Hạn chế đã biết (chủ dự án chấp nhận ngày 2026-12-12, sau 10 lượt review độc lập)

- Danh sách ẩn vượt 5.000 ID khiến tab bị chặn bảng và không gửi dữ liệu thụ động cho đến khi nhận danh sách đầy đủ trong giới hạn.
- Tab Zalo treo hay bị trình duyệt đóng băng: tiện ích chỉ đợi 3 giây rồi coi là tab chưa rõ tài khoản. Trong lúc đó không tin nào lên CRM (kể cả khi còn tab Zalo khác) và không việc gì được giao cho tab đó; **Ngắt kết nối** và công tắc vẫn dùng được. Nếu không còn tab nào khác, cửa sổ tiện ích nhắc bấm vào tab Zalo đang mở. Tab trả lời lại thì tự dùng tiếp, không phải tải lại.

- Chỉ một tab Zalo: tab thứ hai mở đúng trong khoảng từ lần kiểm tab cuối của phần nền tới lúc gọi (tối đa vài giây) có thể không bị phát hiện kịp; lời gọi đó vẫn có giấy phép và vẫn kiểm chat ẩn (chủ dự án chấp nhận 2026-12-14).

- Mở hai tab Zalo Web cùng một tài khoản, một tab đang tải lại đúng lúc tiện ích quét tab, còn tab kia báo danh sách chat ẩn cũ hơn: chat vừa ẩn có thể bị coi là không ẩn ở tab kia. Nên chỉ mở một tab Zalo Web cho mỗi tài khoản.
- Hai máy cùng ghép một tài khoản Zalo có thể ghi đè danh sách chat của nhau trên CRM; tin bị CRM từ chối được thử lại 5 lần rồi bỏ (có đếm). Mỗi tài khoản chỉ nên ghép trên một máy.
- Lỗi ghi bộ nhớ của Chrome (hết hạn mức) hoặc phần nền bị dừng giữa chừng có thể để dữ liệu chat ẩn nằm tạm trên máy tới lần dọn kế tiếp (mỗi phút); không gửi lên CRM.
- Heartbeat vẫn gửi khi CRM báo sai tài khoản, để thiết bị tự nối lại; heartbeat chỉ mang mã tài khoản Zalo, tên hiển thị (khi đã biết) và số phiên bản tiện ích.


Bản đo bảng bên ghi nhận thụ động tín hiệu mở chat và cấu trúc nhãn.
Bản đo không gửi mã chat, tên, nội dung hay dữ liệu chat ẩn.
Lấy kết quả bằng **Chép báo cáo kỹ thuật**: trong menu ⋯ của cửa sổ nhỏ, hoặc ngay dưới nút Kết nối của bảng bên khi chưa ghép.
Mục `nhanTaiKhoan` cho biết vì sao chưa nhận ra tài khoản Zalo: quyền trên chat.zalo.me, số tab, và từng tab đã gắn tiện ích, có tài khoản hay chưa.

## Bảng bên (bản 1.8.0)

- **Bấm icon tiện ích là mở bảng bên**, không còn popup. Đang ở tab khác thì tiện ích chuyển sang tab Zalo (không có thì mở một tab `https://chat.zalo.me/`). Bảng chỉ có trên tab Zalo; tab rời Zalo hoặc tải trang khác thì bảng của tab đó tắt và chat đang mở bị xoá.
- **Lần đầu sau khi ghép, bảng bị khoá** cho tới khi xong 3 bước: đồng bộ danh sách chat, lấy tin cũ, lấy tên nhóm. Màn khoá hiện tiến độ; trong lúc khoá vẫn bấm được Kết nối CRM, Chép báo cáo, Ngắt kết nối. Ghép lại cùng tài khoản không khoá lại. Nếu bị dừng an toàn trong lúc khoá, màn khoá hiện lý do kèm "Gỡ dừng an toàn" và "Bỏ qua, dùng luôn" (bỏ qua thì mở khoá, ô Tin cũ có cảnh báo).
- **Màn ô chức năng** chia 5 nhóm: Khách hàng (Khách đang chat, Thẻ, Ghi chú, Lịch sử), Tin mẫu, Dữ liệu CRM (Xuất hội thoại, File khách), Đồng bộ (Chat, Tin cũ, Tên nhóm, Chat ẩn), Hệ thống (Kết nối CRM, Chép báo cáo, Ngắt kết nối). Ô tìm lọc theo tên, không phân biệt dấu. Bấm tên nhóm để thu gọn.
- **Tin cũ lấy cho tối đa 15 nhóm.** Nhóm có tin thật đứng trước, rồi tới nhóm có tin gần nhất, rồi nhóm chỉ có trong danh sách hội thoại. Từ 1.9.6, danh sách chưa đủ 15 thì được bổ sung khi có thêm nhóm và lấy tin cũ chạy tiếp; nhóm đã chọn không bị thay, đang tạm dừng hay dừng an toàn thì không tự chạy. Nhóm khác chỉ có tin mà Zalo Web tự tải.
- **Nhận lại tab Zalo (1.9.7):** trang Zalo đổi địa chỉ khi còn phần tải dở thì tiện ích tự nhận lại sau khoảng 1 giây và thử lại vài lần, không đợi Chrome báo tải xong. Bảng bên chỉ theo tab của cửa sổ chứa nó, nên mở CRM ở cửa sổ khác không làm bảng rời tab Zalo.
- **Mở lại tab Zalo (1.9.9):** lệnh phát lại tin chỉ có trong 2 phút sau khi ghép. Ngoài hạn đó, tab nào báo xong danh sách ẩn thì phần nền gửi lệnh `list`: trang tự đọc danh sách chat trong trình duyệt để nhận ra hàng được bấm, không phát danh sách ra ngoài và không gọi Zalo.
- **Bấm chat lúc trang còn tải (1.9.9):** lần bấm gần nhất được giữ tối đa 60 giây trong trang và xét lại một lần khi đã biết danh sách ẩn và danh sách chat. Bấm chỗ khác, gõ phím ngoài ô soạn tin, quay lại tab, đổi địa chỉ hay hàng đã đổi sang chat khác đều bỏ lần bấm đó. Phần nền vừa thức dậy, chưa nhận lại danh sách ẩn, cũng giữ lần bấm theo cách đó: chỉ trong bộ nhớ, không ghi storage.
- **Giữ khách đang chọn (1.17.1):** bấm vào khung hội thoại, gõ phím ngoài ô soạn tin hay quay lại tab không còn khoá các ô khách, miễn là tên chat đã bấm vẫn hiện ở thanh tên phía trên khung hội thoại. Trang kiểm lại mỗi giây; tên đổi thì bỏ khách trong khoảng 1 giây. Vẫn bỏ khi: bấm trong cột danh sách mà không trúng hàng chat đã biết, gõ trong ô tìm kiếm, hoặc không thấy tên chat. Chỉ đọc chữ trên màn hình, không gọi Zalo. Báo cáo đếm ở `moChat`: `giu`, `doiTen`, `khongThayTen`. Hạn chế: chuyển sang chat khác trùng y tên mà không bấm hàng trong danh sách (ví dụ qua thông báo) thì không nhận ra. Vị trí thanh tên và cách cuộn vùng tin chưa đo trên Zalo thật.
- **Chữ trên ô khách (1.9.9):** "Đang chờ tab Zalo", "Bấm một chat trong Zalo" hoặc "Không hiện cho chat này" (chat ẩn hoặc chưa có trong CRM). Đang chờ thì không hiện tên hay dữ liệu nào.
- **Tên chat đọc trên màn hình (1.9.9):** cứ 5 giây, trang đọc tên ở các hàng chat đang hiện (`.conv-item-title__name`) của chat đã biết và không ẩn. Phần nền chỉ điền cho chat đã đồng bộ mà chưa có tên, đếm ở `ten-man-hinh` của báo cáo. CRM điền tên cho hội thoại, định danh và khách đang trống tên hoặc mang mã chat; tên đã có không bị đổi.
- **Tên tài khoản (1.9.9):** hồ sơ chưa có tên thì lấy tên trong gói phiên của trang, gửi kèm nhịp `heartbeat`. CRM chỉ thay tên tạm "Tài khoản Zalo".
- **Thanh tiến độ (1.9.6):** Đồng bộ chat, Tin cũ và Tên nhóm luôn có thanh trên màn khoá và trong màn của từng ô; sau khi mở khoá, đầu màn chính còn hiện thanh của việc chưa xong. Thanh chạy không số nghĩa là đang làm mà chưa biết tổng.
- **Nhịp lời gọi Zalo khoảng 15–20 giây** một lần cùng máy (trước đây khoảng 45–60 giây). CRM cấp lượt kế sớm nhất 15 giây sau lượt trước; giới hạn 60 mỗi giờ, 200 mỗi ngày giữ nguyên. Thời gian khoá xấu nhất ước khoảng 10–11 phút (120 giây chờ sau ghép, cộng 15 nhóm × 2 lời gọi).
- Mở CRM và đăng nhập để xem thông tin khách. Bảng chỉ nhận chat mở bằng cú bấm; chat ẩn không bao giờ hiện khách (mọi ô khách hiện "Không hiện cho chat này").

**Cần thử tay trên Zalo thật trước khi phát hành:** 4 phép thử của 1.7.0; bấm icon trên tab Zalo và tab khác; lên bản từ 1.7.0 (không bị khoá lại nếu đã đồng bộ); thời gian khoá thực tế khi có 15 nhóm.

## Kết bạn theo danh sách (bản 1.9.0)

Ô **Kết bạn** trong nhóm Khách hàng, dùng được cả khi chưa mở chat nào. CRM quyết định tính năng có bật hay không (`ZaloFriendInvites`, mặc định `Off`; xem `docs/DEPLOYMENT.md`).

- **Hai nguồn:** khách CRM có số chính là di động Việt Nam, hoặc tệp Excel `.xlsx`/`.csv` (tối đa 2 MB, 1.000 dòng). Tệp được đọc ngay trên máy; chỉ tên, số và ghi chú được gửi lên CRM. Bấm "Lưu vào CRM" thì số mới thành khách mới, số đã có thì giữ nguyên khách cũ. Chỉ Admin và ContentManager nhập được tệp.
- **Gửi:** chọn người (tối đa 200 một lượt), chọn Tin mẫu hoặc gõ lời chào (tối đa 150 ký tự sau khi thay tên), tick xác nhận những người này đã cho số. CRM giữ danh sách chờ; đóng bảng thì lượt vẫn chạy khi còn một tab Zalo mở.
- **Nhịp:** mỗi người cách nhau khoảng 6,5 giây, không bao giờ dưới 5 giây. Tối đa 30 lời mời mỗi ngày cho một tài khoản Zalo; hết thì mai tự gửi tiếp. Tên nhóm và tin cũ được làm trước, lời gọi của hai việc đó vẫn cách lời gọi kết bạn ít nhất 15 giây.
- **Mỗi số tối đa một lời mời**, kể cả khi bấm hai lần, đổi máy, đổi tài khoản hay gộp khách. Khách có thẻ "Không liên hệ Zalo" không bao giờ được mời.
- **Dừng an toàn:** Zalo trả mã lạ, hoặc không rõ kết quả, thì cả lượt dừng. Nhân viên đọc lý do, bấm "Gỡ dừng an toàn" rồi "Tiếp tục". Người có thể đã nhận lời mời được ghi "Không rõ" và không gửi lại.
- Mạng bị ngắt trước khi Zalo trả lời thì chính Chrome có thể phát lại cùng yêu cầu đó ở tầng mạng. Người nhận là một, lời chào là một; tiện ích coi là không rõ kết quả và dừng.
- **Chat ẩn:** số trùng với một chat ẩn chỉ hiện "Không mời được", giống các nguyên nhân khác.

**Rủi ro:** gửi lời mời hàng loạt có thể khiến Zalo hạn chế hoặc khoá tài khoản. Mức 30 mỗi ngày là số tự đặt, không phải mức Zalo công bố là an toàn. Tiện ích không tìm cách né hệ thống phát hiện của Zalo.

**Phải đo trên Zalo thật trước khi bật:** xem `docs/zalo-ket-ban-do-that.md`.

## Thành viên nhóm (bản 1.10.0)

Ô **Thành viên nhóm** trong nhóm Khách hàng: chọn một nhóm, xem người trong nhóm, tick từng người rồi gửi lời mời kết bạn.

- **Tải danh sách:** một lời gọi `getmg-v2` cho đúng nhóm đang mở, rồi `social/group/members` để lấy tên, mỗi lần tối đa 50 người, dừng ở 500 người. Mỗi lời gọi cần một giấy phép CRM (`group-members`, tối đa 60 mỗi ngày) và cách lời gọi khác ít nhất 15 giây. Nhóm 120 người mất khoảng một phút. Đang gửi lời mời kết bạn thì phần tải nhường, xong lượt mới tải tiếp.
- **Nhóm khoá xem thành viên:** không lấy danh sách, trừ khi tài khoản là trưởng nhóm hoặc phó nhóm. Không đọc được một trong các trường cần để biết điều đó thì coi như khoá. Việc lọc nằm ngay trong trang Zalo.
- **Danh sách chỉ ở trong bộ nhớ** khi màn còn mở. Rời màn, đóng bảng, ngắt kết nối hay đổi tài khoản là mất. Để biết ai đã được mời, tiện ích gửi các mã người đang hiện lên CRM; CRM trả trạng thái và không lưu. Chỉ người được tick và bấm gửi mới được CRM lưu, và không ai tự thành khách hàng.
- **Chat ẩn:** nhóm ẩn không có trong danh sách nhóm. Người thuộc chat ẩn bị bỏ khỏi danh sách trước khi rời trang; màn chỉ nói "Có người không hiện được".
- **Gửi:** không có nút chọn cả nhóm. Tối đa 200 người một lượt, dùng chung lượt gửi, nhịp và mức 30 lời mời mỗi ngày với phần Kết bạn. Người CRM đã ghi là đã mời, đã là bạn, đang trong lượt hoặc có thẻ "Không liên hệ Zalo" không tick được. Người đã là bạn trong danh sách bạn bè (bản 1.13.0) cũng không tick được; người vừa kết bạn sau lần lấy gần nhất thì vẫn tick được, khi gửi Zalo báo đã là bạn và vẫn tính vào mức mỗi ngày. Zalo nhận đúng nguồn "từ danh sách thành viên nhóm" kèm mã nhóm, như khi mời bằng tay trong Zalo Web.
- **Cần CRM:** bản CRM có phần này, và `ZaloFriendInvites:Mode` là `On`. Ở mức `TestPhones` xem được thành viên nhưng không mời được, vì không biết số điện thoại của họ.

Phần này chưa được đo trên Zalo thật. Thử trước với một nhóm nhỏ và một lời mời.

## Ảnh đại diện của khách, nhóm và thành viên (bản 1.11.0)

- **Khách và nhóm:** tiện ích đọc ảnh đang hiện trong danh sách chat của Zalo Web, cùng lúc đọc tên. Từ bản 1.15.1, tiện ích lấy thêm ảnh có sẵn trong các câu trả lời Zalo mà trang đã nhận (danh sách bạn bè, hồ sơ, thông tin nhóm), nên chat chưa cuộn tới cũng có thể có ảnh; ảnh đang hiện trên màn hình được ưu tiên. Không gọi thêm Zalo. Chỉ gửi ảnh của chat đã biết và không ẩn; người có trong danh sách bạn bè nhưng chưa có chat thì không gửi. Đổi tài khoản Zalo thì bỏ ảnh đã nhận; riêng câu trả lời của tài khoản cũ mà trang đọc muộn sau khi đổi thì không phân biệt được, nên ảnh trong đó có thể gắn cho chat trùng người ở tài khoản mới. CRM chỉ lưu đường dẫn; trình duyệt của nhân viên tải ảnh thẳng từ Zalo.
- Chỉ nhận HTTPS từ máy chủ ảnh của Zalo (`ava-talk.zadn.vn`, `ava-grp-talk.zadn.vn`, có hoặc không có cỡ như `s120-`). Tiện ích và CRM cùng kiểm tra.
- **Ảnh có chữ ký (1.20.0):** máy chủ ảnh kiểu mới trả địa chỉ dạng `….jpg?key=…&time=…`, `time` là hạn dùng. Bản trước bỏ mọi địa chỉ có tham số nên phần lớn chat không có ảnh. Cùng một ảnh thì chỉ gửi lại khi hạn mới xa hơn ít nhất 7 ngày; ảnh quá hạn thì CRM hiện chữ cái đầu cho tới lần gửi sau. Cần cập nhật CRM trước, rồi tới tiện ích. Sau khi cập nhật, tiện ích đọc lại danh sách bạn bè một lần. `soChatCoAnh` trong báo cáo là số chat đã có ảnh.
- **Nhóm chưa đặt ảnh:** Zalo Web ghép ảnh vài thành viên. Tiện ích không lấy ảnh ghép; CRM hiện chữ cái đầu.
- **Chat ẩn:** không lấy ảnh.
- **Thành viên nhóm:** ảnh có sẵn trong câu trả lời của Zalo khi xem thành viên, chỉ hiện trong bảng, không lưu và không gửi lên CRM. Riêng ảnh của người đã **nhắn** trong nhóm thì từ bản 1.19.0 được gửi kèm tin, chỉ sau khi người giữ tài khoản đồng ý.
- **Báo cáo kỹ thuật:** `anh-man-hinh` là số ảnh mới nhận; `anh-bo_…` là ảnh bị bỏ (tối đa 8 loại): tên máy chủ lạ, `nhom-ghep` (ảnh ghép của nhóm), `nhieu-anh` (một dòng có nhiều ảnh khác nhau), `sai-dang` (địa chỉ sai dạng). Không có đường dẫn hay tên người.
- Đang mở nhiều tab Zalo thì chưa nhận ảnh mới; còn một tab thì trang gửi lại trong khoảng một phút.
- Cần CRM có migration `AddZaloChatAvatars` (thêm một cột cho phép trống). CRM cũ bỏ qua trường ảnh.
- **Chưa đối chiếu trên Zalo Web thật:** tên máy chủ và cách trang đặt ảnh. Nếu CRM vẫn hiện chữ cái đầu, xem `anh-bo_…` trong báo cáo.

## Giao diện Bootstrap (bản 1.14.0)

- Bảng bên và cửa sổ nhỏ dùng CSS của Bootstrap 5.3.9, chép nguyên bản vào `vendor/` (giấy phép MIT đi kèm). Tiện ích không tải gì từ mạng lúc chạy.
- Thứ tự nạp: Bootstrap, `ui.css` (màu VNI, nền động, hiệu ứng nút và ô nhập), rồi `panel.css` hoặc `popup.css`. `ui.js` gắn lớp Bootstrap cho phần tử dựng bằng JS.
- Nền động có nút dừng ở đầu mọi màn của bảng và trong menu ⋯ của cửa sổ nhỏ; lựa chọn được nhớ. Một phút không có thao tác thì nền tự nghỉ. Máy bật "giảm chuyển động" thì không có chuyển động trang trí.
- CSP chỉ cho ảnh trong gói và ảnh Zalo, nên mũi tên ô chọn và dấu tick là tệp trong `assets/`, không dùng ảnh `data:` của Bootstrap.
- Nâng Bootstrap: thay hai tệp trong `vendor/` bằng bản từ npm và sửa mã băm trong `test/connect.test.mjs`.

## Nhận ra người đã là bạn, tự tải lại khi kết nối (bản 1.13.0)

- **Danh sách bạn bè:** mỗi ngày tiện ích hỏi Zalo một lần (`social/friend/getfriends`), đi trước tên nhóm và tin cũ. Lời gọi cần giấy phép CRM loại `contact-list` (tối đa 5 mỗi ngày) và cách lời gọi khác ít nhất 15 giây. Nút **Cập nhật bạn bè** ở màn Kết bạn và Thành viên nhóm hỏi lại ngay khi tới lượt.
- **Đọc thêm từ trang:** khi nhân viên mở một chat, Zalo Web tự tải hồ sơ của người đó, trong đó có cờ "là bạn". Tiện ích chỉ đọc cờ này, không gọi thêm.
- **Dùng ở đâu:** màn Khách đang chat hiện "Đã là bạn", "Chưa kết bạn" hoặc "Chưa rõ đã kết bạn chưa". Ở màn Thành viên nhóm và Kết bạn, người đã là bạn không chọn được. Khách mà CRM chỉ có số điện thoại, chưa có mã Zalo ở tài khoản này, thì vẫn phải tìm rồi mới biết.
- **Dữ liệu:** phần này chỉ giữ mã người, trong trình duyệt. Từ bản 1.19.0, tên và ảnh bạn bè được đưa lên CRM **sau khi người giữ tài khoản đồng ý** (mục "Đưa bạn bè lên CRM"); chưa đồng ý thì không lên CRM. Trường số điện thoại không bao giờ được gửi. Người thuộc chat ẩn bị bỏ ngay trong trang. Ngắt kết nối thì xoá các mã người đang giữ trong trình duyệt; tên và ảnh đã đưa lên CRM vẫn còn.
- **Khi hỏng:** Zalo báo lỗi hoặc không rõ kết quả thì chỉ ghi lại và đợi hôm sau, không dừng an toàn. Báo cáo kỹ thuật có `banBe`: số người, đã có danh sách chưa, mã lỗi.
- **Bấm Kết nối:** tab Zalo và tab CRM chưa mở thì được mở; tab CRM đang mở được tải lại một lần. Tab Zalo chỉ được tải lại khi tiện ích chưa chạy trong đó, khi chưa thấy tài khoản nào, hoặc khi tài khoản đã ghép từ trước. Riêng tab Zalo có thể tải lại thêm một lần nếu sau 60 giây vẫn chưa thấy danh sách chat ẩn.
- **Cập nhật cả hai, CRM trước rồi tới tiện ích.** CRM cũ thì màn hiện "CRM chưa cập nhật bản có phần này", mọi phần khác vẫn chạy. Không có migration.
- **Chưa thử trên Zalo thật:** địa chỉ, tham số và dạng trả lời của danh sách bạn bè.

## Chat không thấy trong Zalo và ảnh đại diện còn thiếu (bản 1.12.1)

- **Chat chỉ có mã số:** kho của Zalo Web giữ cả chat không còn trong danh sách nhân viên thấy. CRM chỉ tạo hội thoại trống cho chat đã có tên; chat chưa có tên thì chờ tới khi có tên hoặc có tin. Hội thoại trống chỉ mang mã số do bản 1.12.0 tạo bị xoá ở lần gửi danh sách kế tiếp, trừ khi đã có ghi chú, thẻ, người phụ trách, cơ hội bán hàng hoặc thao tác khác ngoài mở xem.
- **Lấy tên và ảnh của chat 1-1:** tên chỉ đọc được ở các dòng đang hiện (ảnh thì từ bản 1.15.1 còn lấy được từ danh sách bạn bè), nên cần cuộn danh sách chat trong Zalo từ trên xuống, chậm rãi, một lượt. Màn **Chat** trong bảng ghi còn bao nhiêu chat chưa có tên.
- **Máy chủ ảnh:** nhận thêm tên máy chủ có số đi sau cỡ ảnh, dạng `s160-26-ava-talk.zadn.vn`. Bản cũ bỏ các ảnh này. Cần cập nhật cả hai, CRM trước rồi mới tới tiện ích: tiện ích chỉ tự gửi lại danh sách một lần ngay sau khi cập nhật.

## Theo nhóm đang mở, khoá khi đợi Zalo, đủ chat trong CRM (bản 1.12.0)

- **Theo nhóm đang mở:** ở màn Thành viên nhóm, bấm mở một nhóm trong Zalo thì bảng tự hiện thành viên của nhóm đó. Bảng không tự đổi khi đã tick người, đang gửi, đang gõ ô tìm hoặc đang khoá; lúc đó chỉ hiện nút để tự bấm đổi. Chat ẩn, chat 1-1 và chat chưa chắc là chat nào thì không theo.
- **Khoá khi đợi Zalo:** trong lúc tải thành viên, một hộp che cả bảng, ghi tiến độ và số giây còn lại. Có hai nút: **Dùng luôn phần đã có** (vẫn tải tiếp) và **Dừng**. Lấy tin cũ, lấy tên nhóm và lượt gửi lời mời chạy nền, không khoá bảng; chuyển sang màn khác không làm chúng dừng.
- **Đủ chat trong CRM:** mỗi chat trong danh sách đã gửi (từ bản 1.12.1: đã có tên) có một hội thoại trong hộp thư, kể cả khi chưa có tin. Hội thoại chưa có tin luôn nằm cuối, không tính là việc mới, không có người phụ trách và không tạo khách cho tới tin đầu tiên của khách. Chat rời danh sách thì hội thoại trống của nó bị xoá hẳn; hội thoại đã có tin, ghi chú, thẻ, người phụ trách, cơ hội bán hàng hoặc đã có người thao tác thì giữ. Cài bản mới xong, tiện ích tự gửi lại danh sách một lần.
- **Ảnh trong chat:** CRM hiện ảnh ngay trong khung hội thoại, bấm để mở ảnh gốc. Ảnh nằm ở máy chủ của Zalo; không tải được thì hiện liên kết thay cho ảnh.
- **Không thêm lời gọi Zalo:** các phần trên chỉ dùng những lời gọi đã có.

## Tải thêm chat cũ (bản 1.16.0)

Zalo Web chỉ giữ một phần lịch sử ("Sử dụng ứng dụng Zalo PC để tìm tin nhắn trước ngày…"). Nút **Tải thêm chat cũ** ở màn **Chat** của bảng bên hỏi máy chủ Zalo để tìm các chat không còn trong danh sách đó.

- **Mỗi lần bấm là một lời gọi.** Lần đầu lấy danh sách nhóm tài khoản còn tham gia (`group/getlg/v4`). Các lần sau lấy từng lô tin cũ của nhiều chat cá nhân, qua kết nối tin nhắn sẵn có của Zalo Web (lệnh 510), lùi dần về trước cho tới khi Zalo không trả thêm.
- **Nhóm cũ:** có trong danh sách chat ngay, tên và ảnh lấy dần bằng việc **Tên nhóm**. Muốn có tin cũ của nhóm thì bấm **Lấy thêm tin cũ** ở ô **Tin cũ**.
- **Chat cá nhân cũ:** hiện ở CRM cùng những tin vừa lấy được. Bạn bè chưa từng nhắn tin thì không có hội thoại.
- **Giới hạn:** cần giấy phép CRM (`group-list` tối đa 5 lần/ngày, `old-messages` tối đa 30 lần/ngày) và nằm trong trần chung 60 lời gọi/giờ, 200 lời gọi/ngày. Zalo báo lỗi thì chỉ báo ở nút, không dừng an toàn; lần bấm kế thử phần còn lại. Hết lượt riêng của nút thì các việc khác vẫn chạy. Tiện ích giữ tối đa 500 chat, đủ rồi thì nút khoá.
- **Chat ẩn:** bị bỏ trong trang Zalo và lọc lại lần nữa ở phần nền; không lên CRM, không vào báo cáo.
- **CRM phải là bản có hai loại giấy phép này.** CRM cũ thì nút báo "CRM cần cập nhật để dùng nút này."
- **Hạn chế đã biết:** chat mà mọi tin lấy được đều do chính tài khoản gửi có thể chỉ hiện mã số thay cho tên. Câu trả lời lệnh 510 của Zalo không kèm mã yêu cầu, nên nếu Zalo Web tự xin tin cũ đúng lúc đó thì tin ấy cũng được tính vào lượt bấm.
- **Chưa thử trên Zalo thật:** Zalo cho lùi về bao xa, và máy chủ có nhận lệnh 510 không kèm mốc ở lần đầu hay không.

## Ngắt rồi kết nối lại (bản 1.15.1)

- Ngắt khi vừa ghép xong và còn chờ danh sách chat ẩn thì bấm **Kết nối** lại là ghép được ngay.
- Hạn chế: CRM trả lời chậm mà bấm **Ngắt** đúng lúc đang ghép dở thì luồng cũ có thể đứng tới khoảng 2 phút và tải lại tab Zalo một lần, rồi mới kết nối lại được.
- Nhóm vừa xuất hiện mà CRM chưa nhận trong danh sách thì bảng chưa mở được; bấm lại nhóm đó sau vài giây.

## Màn chuẩn bị nói rõ đang làm gì (bản 1.10.1)

- Mỗi việc có một dòng cho biết đang làm gì: đọc danh sách chat ẩn, lấy hay gửi danh sách chat, gửi bao nhiêu tin, đang lấy tin của nhóm nào, đang hỏi tên bao nhiêu nhóm.
- Tin cũ chưa tới giờ thì đếm ngược tới lúc bắt đầu (2 phút sau khi ghép). Khi đang chạy, màn đếm ngược tới lần hỏi Zalo kế tiếp.
- Đang vướng tab Zalo (chưa mở, mở nhiều tab, khác tài khoản) hoặc vướng CRM (mất mạng, từ chối, chờ máy khác) thì màn nói lý do, không ghi là đang hỏi.
- Tên nhóm đang lấy chỉ gửi cho trang của tiện ích, chỉ khi đã biết danh sách chat ẩn, và không vào báo cáo kỹ thuật.
- Chrome đặt chữ của trang tiện ích còn 75%; `panel.css` và `popup.css` lấy lại cỡ 14px. Màn Kết nối rộng theo bảng bên thay vì cố định 360px.

## Gửi tin từ CRM (bản 1.17.0)

Nhân viên gõ chữ trong hộp thư CRM và bấm gửi; một máy đang mở Zalo Web của tài khoản đó nhận lượt và gọi Zalo đúng một lần. Gửi chữ (tối đa 2.000 ký tự), hoặc một ảnh từ bản 1.18.0, cho cá nhân hoặc nhóm. Tiện ích không tự tạo tin, không tự gửi lại, và không gửi vào chat ẩn.

**Điều kiện.**

- Trên máy đó có đúng một tab Zalo Web, đúng tài khoản đã ghép, đã biết danh sách chat ẩn. Máy đóng Zalo thì không gửi được.
- Tiện ích từ **1.17.0**. Nhịp báo sống gửi số phiên bản trong manifest; CRM coi bản thấp hơn (hoặc không gửi số) là bản cũ và yêu cầu cập nhật.
- Công tắc tổng ở máy chủ cho phép, và Admin đã bật **Cho phép gửi từ CRM** cho tài khoản đó trong Cài đặt. Ngắt kết nối hoặc xoá dữ liệu thì công tắc của tài khoản tự tắt.

**Cấu hình máy chủ** (mục `ZaloPersonalSend`, đổi xong phải chạy lại backend):

| Khoá | Mặc định | Ý nghĩa |
|------|----------|---------|
| `Mode` | `Off` | `Off`: tắt. `TestConversations`: chỉ gửi vào hội thoại ghi trong `TestConversationIds`. `On`: bật. Giá trị lạ được coi là `Off`. |
| `TestConversationIds` | rỗng | Mã hội thoại **của CRM** (GUID), không phải mã Zalo. |
| `DailyLimit` | 200 | Số lượt được nhận mỗi ngày (giờ Việt Nam) của một tài khoản. |
| `MinGapMs` | 3000 | Khoảng cách giữa hai lần nhận lượt trong cùng một hội thoại. |
| `OtherChatGapMs` | 10000 | Khoảng cách khi đổi sang khách khác (10 giây); không ngắn hơn `MinGapMs`. |

Chạy trên máy phát triển, trong `src/Backend.Api`:

```bash
dotnet user-secrets set "ZaloPersonalSend:Mode" "TestConversations"
dotnet user-secrets set "ZaloPersonalSend:TestConversationIds:0" "MA_HOI_THOAI_CA_NHAN"
dotnet user-secrets set "ZaloPersonalSend:TestConversationIds:1" "MA_HOI_THOAI_NHOM"
```

Mỗi hội thoại sẽ đo phải có một dòng riêng (`:0`, `:1`, `:2`…): một cá nhân, một nhóm, và hội thoại cho từng trường hợp ở mục đo 5. Lấy mã hội thoại: trên tab CRM mở DevTools → Network, bấm vào hội thoại trong hộp thư, mã GUID nằm cuối địa chỉ lời gọi `/api/CrmInbox/message/<GUID>`.

**Khi có lỗi.** Zalo trả một mã lỗi chưa đo thì tin đó là "Chưa rõ", tài khoản tạm dừng gửi và dừng an toàn chung cũng bật. Admin bấm **Mở lại** trong Cài đặt là gửi được tiếp; dừng an toàn chung vẫn gỡ bằng **Gỡ dừng an toàn** trong tiện ích, trên máy ghép mới nhất. Ba lượt liên tiếp "Chưa rõ" cũng làm tài khoản tạm dừng.

**Tab Zalo đứng.** Trang không trả lời trong 22 giây thì tin là "Chưa rõ". Trang tỉnh lại và cho biết chắc là chưa gọi Zalo thì CRM tự đổi thành "Chưa gửi" (lần đó vẫn được đếm vào ba lượt "Chưa rõ" liên tiếp). Vẫn ở "Chưa rõ" khi Chrome đã cho phần nền của tiện ích nghỉ trước lúc trang trả lời, hoặc trang đứng giữa lúc mã hoá rồi quá hạn 20 giây của cầu nối.

**Gửi ảnh (bản 1.18.0).** Mỗi lần một ảnh JPG, PNG hoặc WebP, tối đa 8 MB, có hoặc không kèm chữ; mọi điều kiện, giãn cách và hạn mức như gửi chữ.

- Máy nhận lượt tải ảnh từ CRM, đưa ảnh lên dịch vụ tệp của Zalo (ảnh lớn chia nhiều phần), rồi mới gọi gửi đúng một lần. Hỏng trước lời gọi đó thì chắc chắn khách chưa nhận: tin là "Chưa gửi", gửi lại được ngay, tài khoản không bị tạm dừng.
- Chat ẩn, đổi tài khoản, mở tab Zalo thứ hai hoặc quá hạn đều được kiểm lại trước mỗi phần tải lên và trước lời gọi gửi.
- Máy còn bản cũ vẫn gửi chữ bình thường và không bao giờ được giao lượt ảnh. Không có máy nào từ 1.18.0 thì CRM khoá nút **Ảnh**.
- CRM giữ ảnh đã mã hoá cho tới khi lượt có kết quả (tối đa 24 giờ với lượt "Chưa rõ", để còn "Gửi lại"), rồi xoá. Tiện ích chỉ giữ ảnh trong bộ nhớ.
- Lượt ảnh "Chưa rõ" không tự khớp theo nội dung như chữ, vì hai ảnh khác nhau trông giống nhau với CRM; nhân viên xem Zalo rồi bấm **Khách đã nhận** hoặc **Gửi lại**.

**Cách gọi Zalo** tham khảo [zca-js](https://github.com/RFS-ADRENO/zca-js) 2.4.0 (giấy phép MIT), chỉ xem cách gọi, không nhúng thư viện.

**Thứ tự triển khai:** cập nhật CRM trước, công tắc tổng tắt; cập nhật tiện ích trên các máy; đo; bật cho một tài khoản của trung tâm trong vài ngày; rồi mới bật cho các tài khoản khác.

### Chiến dịch (cùng một tin tới nhiều chat)

Chiến dịch soạn ở CRM và đi qua đúng hàng gửi ở trên: cùng khoảng cách 10 giây giữa hai khách, chỉ gửi khi Zalo của tài khoản đang mở, tin nhân viên gõ tay luôn đi trước. Tiện ích không đổi, không cần cài bản mới.

- Mỗi tài khoản gửi tối đa 150 tin chiến dịch một ngày, nằm trong `DailyLimit` và luôn chừa ít nhất 50 lượt cho nhân viên nhắn tay.
- Khách mang thẻ "Không liên hệ Zalo" không bao giờ nhận tin chiến dịch.
- Công tắc riêng ở máy chủ, đổi xong phải chạy lại backend. `ZaloPersonalSend` vẫn phải cho gửi thì chiến dịch mới chạy.

| Khoá (biến môi trường) | Mặc định | Ý nghĩa |
|------|----------|---------|
| `ZaloCampaign:Mode` (`ZaloCampaign__Mode`) | `Off` | `Off`: tắt. `Groups`: chỉ gửi vào nhóm. `On`: nhóm và từng người. Giá trị lạ được coi là `Off`. |

## Đo trên Zalo thật (gửi tin)

Chưa mục nào dưới đây được thử trên Zalo thật. Chỉ dùng tài khoản và nhóm của chính trung tâm, `Mode` để `TestConversations`. Ghi kết quả đo thì không ghi nội dung tin hay mã Zalo.

**Cách đọc số đếm.** Bấm **Chép báo cáo kỹ thuật** trước và sau mỗi phép thử rồi so mục `soDem` (số cộng dồn; chưa có khoá nào thì là 0):

| Khoá | Ý nghĩa |
|------|---------|
| `gui_ok` | Zalo trả mã tin |
| `gui_khong-goi` | tiện ích chắc chắn chưa gọi Zalo |
| `gui_khong-ro` | đã chuyển lệnh mà không biết kết quả |
| `gui_loi_<mã>` | Zalo trả mã lỗi `<mã>` |
| `gui_anh-loi`, `gui_anh-loi_<mã>` | tải ảnh lên Zalo hỏng (kèm mã lỗi Zalo nếu có); khách chưa nhận gì |
| `gui_ma-khop` | mã tin Zalo trả trùng mã trong bản tin thấy lại |
| `gui_cli-khop` | `clientId` quay lại trong bản tin dưới tên `cliMsgId` |

Hai khoá `-khop` chỉ đếm bản tin tới trực tiếp và đối chiếu trong bộ nhớ của phần nền (20 lượt gửi gần nhất), nên đợi vài giây sau khi gửi rồi chép báo cáo ngay.

**1. Mở một tài khoản trên Zalo Web ở hai máy.**
- Chuẩn bị: Admin đã bật **Cho phép gửi từ CRM** cho tài khoản; hội thoại thử đã ghi trong `TestConversationIds`; máy A có tiện ích 1.17.0 và là máy đã ghép duy nhất đang mở Zalo. Thiếu một điều kiện thì CRM vốn không báo sẵn sàng, phép đo không nói lên gì.
- Làm: trên máy A mở DevTools → Network → WS **trước**, rồi mới tải lại tab Zalo (DevTools chỉ liệt kê kết nối mở trong lúc nó đang mở). Đợi ô soạn CRM báo sẵn sàng, sau đó mới đăng nhập cùng tài khoản trên Zalo Web ở máy B (không cần cài tiện ích). Phần xem máy A có bị đẩy ra không thì đo được ngay; phần kiểm CRM cần đủ bước chuẩn bị.
- Đọc và ghi lại dấu hiệu thấy được: lệnh 3000 kèm `subCmd`, hoặc kết nối đóng kèm mã đóng (DevTools có thể không hiện mã; khi đó ghi là kết nối đóng, không rõ mã). Tiện ích coi phiên bị ngắt khi thấy lệnh 3000 với `subCmd` 0, hoặc kết nối đóng với mã 3000 hay 3003; báo cáo không có số đếm cho việc này, lệnh 3000 có thể hiện ở `dongBo.hinhGoi` với `nguon` là `ws3000.…`. Xem thêm máy A còn nhận tin không, ô soạn CRM còn báo sẵn sàng không.
- Dừng khi: máy A bị đẩy ra mà sau 60 giây CRM vẫn coi máy A sẵn sàng (dấu hiệu ngắt không đúng, phải sửa trước khi bật). Máy A bị đẩy ra hay không thì thiết kế đều chạy được; kết quả quyết định hướng dẫn vận hành (mỗi tài khoản nên có một máy cố định mở Zalo).

**2. Gửi chữ cho cá nhân và cho nhóm.**
- Làm: từ CRM gửi một tin vào hội thoại thử cá nhân và một tin vào nhóm thử.
- Đọc: đợi cả hai tin hiện "Đã gửi" (hai lượt cách nhau ít nhất 10 giây), đợi thêm vài giây, rồi chép báo cáo **trên máy đã gửi** (số đếm riêng từng máy). `gui_ok` và `gui_ma-khop` cùng tăng 2. `gui_ma-khop` còn thiếu thì chép lại một lần nữa trước khi kết luận dừng.
- Dừng khi: không có `msgId` (`gui_khong-ro` tăng dù khách nhận được tin), hoặc mã không trùng (`gui_ok` tăng mà `gui_ma-khop` không tăng). Dừng lại và sửa cách ghi vào CRM (§7 của bản thiết kế) trước khi bật.

**3. `clientId` có quay lại không.**
- Làm: dùng chính các lượt gửi ở mục 2.
- Đọc: `gui_cli-khop`.
- Không phải điều kiện dừng: không tăng thì không làm thêm cách khớp tin theo `clientId`.

**4. Độ dài, xuống dòng, biểu tượng cảm xúc.**
- Làm: gửi một tin đúng 2.000 ký tự, một tin nhiều dòng và một tin có biểu tượng cảm xúc; so trên điện thoại người nhận.
- Đọc: `gui_ok`, `gui_loi_<mã>`, `gui_khong-ro`.
- Dừng khi: tin dài bị Zalo từ chối hoặc bị cắt, hoặc chữ nhận được khác chữ đã gõ. Phải sửa giới hạn hoặc cách gửi trước khi bật.

**5. Mã lỗi.**
- Làm, mỗi trường hợp một tin: người nhận đã chặn; người nhận không nhận tin người lạ; tài khoản đã rời nhóm; nhóm chỉ cho trưởng nhóm gửi. Sau mỗi lần, Admin bấm **Mở lại** là gửi tiếp được; **Gỡ dừng an toàn** trong tiện ích chỉ cần để các việc khác của tiện ích chạy lại.
- Đọc: khoá `gui_loi_<mã>` nào tăng; trên điện thoại người nhận xem tin có tới không.
- Ghi mã vào đâu (hai danh sách trong `ZaloPersonalSendRules.cs` ở mã nguồn backend, nên đổi là phải phát hành bản backend mới):
  - mã đã kiểm là tin chắc chắn không tới: thêm vào `NotSentCodes` (§6 của bản thiết kế);
  - mã đó đồng thời chỉ liên quan một người nhận (bị chặn, không nhận tin người lạ, đã rời nhóm, nhóm chỉ cho trưởng nhóm gửi): thêm cả vào `RecipientOnlyCodes` (§8). Chỉ danh sách này làm tài khoản không bị tạm dừng và không bật dừng an toàn chung.
- Đo xong mục này rồi mới bật rộng: danh sách đang rỗng nên một khách đã chặn là đủ làm tài khoản tạm dừng.

**6. Thời gian từ lúc bấm gửi tới lúc điện thoại nhận.**
- Làm: bấm giờ vài tin, khi tab Zalo đang ở trước và khi ở nền.
- Đọc: đồng hồ bấm tay; báo cáo không đo số này (`treTinMoi`, `treTuZalo` là độ trễ tin về CRM).
- Bản thiết kế không đặt ngưỡng dừng; ghi lại số đo.

**Quan sát thêm trong cùng buổi đo** (dòng nào đọc bằng DevTools → Network → WS thì mở DevTools trước, rồi mới tải lại tab Zalo):

- Kiểu của `msgId`: báo cáo không ghi; phản hồi lạ sẽ hiện thành `gui_khong-ro` dù khách nhận được tin.
- Kiểu của `clientId` và Zalo có trả lại nó thành `cliMsgId` không: đọc `gui_cli-khop`.
- Kết nối tin nhắn nằm trong Worker hay trong trang: DevTools → Network → WS, cột Initiator. Tiện ích chỉ nhận ra phiên bị ngắt trên kết nối của trang.
- `subCmd` của lệnh 3000: đuôi của `nguon` `ws3000.…` trong `dongBo.hinhGoi`, hoặc byte thứ tư của gói trong DevTools (Messages). Tiện ích đang chờ 0.
- Kết nối có tự nối lại sau khi bị cắt: DevTools → Network → WS có kết nối mới, và ô soạn CRM mở lại.
- Tab thứ hai đăng nhập tài khoản khác rồi đóng: đọc `soTabZalo`, `nhanTaiKhoan` trong báo cáo và dòng trạng thái ở CRM; tab còn lại phải tải lại hay không.
- Phần nền sống bao lâu khi đang hỏi chờ: để yên trên 10 phút, không mở DevTools của phần nền (mở ra là giữ nó sống), xem ô soạn CRM còn báo sẵn sàng không.
- Tab bị đóng băng: đóng băng tab Zalo ở `chrome://discards`, xem ô soạn CRM có khoá trong khoảng 60 giây không và tin gửi lúc đó thành trạng thái gì.

**Gửi ảnh (1.18.0), chưa đo.** Địa chỉ và tham số lấy theo zca-js nên phải đo hết các mục này trước khi cho nhân viên dùng.
- Làm: gửi cho cá nhân và cho nhóm thử: một ảnh JPG, một PNG, một WebP, một ảnh trên 3 MB, một ảnh chụp dọc; có và không kèm chữ. So trên điện thoại người nhận: đúng ảnh, đúng chiều, đúng chữ, chỉ một lần.
- Đọc: mỗi ảnh một `gui_ok` và một `gui_ma-khop`; hội thoại CRM có đúng một dòng tin có ảnh.
- Dừng khi: `gui_anh-loi…` hoặc `gui_khong-ro` tăng, khách nhận hai lần, hoặc CRM hiện hai dòng cho một ảnh.

**Chiến dịch, chưa đo.** Giữ `ZaloPersonalSend__Mode=TestConversations` với vài nhóm của trung tâm, nên chiến dịch chỉ chạm được các hội thoại thử. Mục 1–4 để `ZaloCampaign__Mode=Groups`; đạt cả bốn mới bật `Groups` cho mọi người.

1. Ba nhóm nhận tin chữ, rồi tin có ảnh: đúng thứ tự, cách nhau từ 10 giây.
2. Nhân viên gửi tay giữa chừng: tin gõ tay đi trước.
3. Nhóm chỉ cho trưởng nhóm gửi tin: ghi lại mã lỗi Zalo trả về. Mã lạ làm dừng toàn bộ việc gửi của tài khoản tới khi Admin mở lại. Khi chắc tin không tới nhóm, thêm mã vào **cả hai** danh sách "chắc chắn không gửi" và "chỉ liên quan một người nhận". Trước khi đo xong, không đưa nhóm loại này vào chiến dịch.
4. Tắt Zalo giữa chừng rồi mở lại: chiến dịch chờ, rồi gửi tiếp, không ai nhận hai lần.
5. Điều kiện để bật `On`: đo như mục 3 với hai tài khoản của mình, một khách đã chặn tài khoản và một khách không nhận tin người lạ.

## Đưa bạn bè lên CRM (bản 1.19.0)

**Chưa đo gì trên Zalo thật.** Cập nhật CRM trước (có migration), tiện ích sau. CRM bản cũ thì bảng bên không hiện phần này và tiện ích chạy như 1.18.0.

**Hỏi trước.** Màn Chính của bảng bên hiện thẻ "Đưa bạn bè Zalo lên CRM?" với hai nút **Đồng ý đưa lên** và **Không đưa lên**. Chưa bấm thì không gửi gì thêm. Đồng ý kết nối không được tính là đồng ý đưa bạn bè. Lựa chọn thuộc về tài khoản Zalo và do CRM giữ: mọi máy của tài khoản theo cùng lựa chọn, ghép thêm máy không hỏi lại.

**Dữ liệu nào lên, khi nào.** Chỉ sau khi đồng ý:

- tên và ảnh của bạn bè trong tài khoản, gồm cả người chưa có chat. Đọc bằng lời gọi danh sách bạn bè đang có (mỗi ngày một lần hoặc khi bấm **Cập nhật bạn bè**, tối đa 5 lần mỗi ngày, không thêm hạn mức); vừa đồng ý thì tiện ích xin đọc lại một lần;
- ảnh của người đã nhắn trong các nhóm, đi kèm tin, khi trang đã có sẵn ảnh.

Gửi danh sách lên CRM mà lỗi thì tiện ích thử lại vài lần; vẫn lỗi thì công tắc ghi "Chưa gửi được, sẽ thử lại sau" và tiện ích tự đọc lại danh sách sau ít nhất 1 giờ, vẫn trong mức 5 lần mỗi ngày.

Trường số điện thoại không được gửi; tên chỉ là một số điện thoại thì để trống. Chat ẩn bị bỏ ngay trong trang. Mọi nhân viên vào được Inbox của CRM đều xem được. Tên và ảnh bạn bè không lưu trong bộ nhớ của tiện ích. Phần giữ như trước, không cần đồng ý thêm: tên và ảnh của chat đã đồng bộ, tên người gửi trong nhóm.

**Tắt.** Công tắc **Đưa bạn bè lên CRM** ở màn Chính, kèm số người đã gửi và lần gửi cuối. Tắt là máy này ngừng gửi ngay, kể cả khi mất mạng; chưa được CRM xác nhận thì công tắc ghi "Đang chờ xoá trên CRM" và tiện ích tự thử lại. CRM xác nhận thì xoá danh sách bạn bè đã đưa lên và ảnh người gửi trong nhóm đã lưu của tài khoản đó; hội thoại, tin, và tên hay ảnh đã nằm trên hội thoại thì giữ. Nút **Ngắt kết nối** trong tiện ích **không** xoá: muốn xoá thì tắt công tắc trước, hoặc để Admin ngắt kênh trong CRM.

**Trong CRM.** Gõ ít nhất 2 ký tự ở ô tìm của Inbox thì có mục "Bạn bè Zalo" (không phân biệt hoa thường và dấu). Bấm một người chưa có hội thoại rồi gửi một tin chữ; ảnh chỉ gửi được sau tin đó. Mọi điều kiện và hạn mức gửi tin giữ nguyên.

**Giới hạn.**

- Tối đa 5.000 người mỗi tài khoản; nhiều hơn thì chỉ đưa 5.000 người đầu.
- Mọi nhân viên vào được Inbox thấy bạn bè của mọi tài khoản đã đồng ý.
- Người trong nhóm chưa kết bạn mà trang Zalo chưa từng có ảnh thì vẫn hiện chữ cái đầu.
- Người vừa bị ẩn chat hoặc vừa huỷ kết bạn còn tìm được tới lần đọc danh sách sau (tối đa khoảng một ngày, hoặc bấm **Cập nhật bạn bè**). Tin gửi vào chat ẩn vẫn bị trang Zalo chặn.
- Tên bạn tự đặt có chữ kèm số điện thoại (ví dụ "Lan 09...") được gửi nguyên văn; chỉ tên toàn số mới bị bỏ.
- Người chưa từng có trong danh sách CRM đã nhận (chưa kết bạn, hoặc bị ẩn trước danh sách đầu tiên) mà ảnh đã được đọc từ tin nhóm trước lúc bị ẩn thì ảnh đó còn trên CRM tới khi tắt công tắc hoặc ngắt kênh.
- Người đã huỷ kết bạn thì ảnh trong nhóm hiện chữ cái đầu tới khi kết bạn lại. Tắt rồi bật lại công tắc là bắt đầu lại từ đầu, nên tin nhóm mới của người đó (nếu không ẩn) lại có ảnh.
- Khách trả lời trong vài giây giữa lúc Zalo nhận tin và lúc máy báo kết quả thì hội thoại có thể được tự chia cho người khác.
- Zalo trả về đúng 0 bạn thì CRM giữ danh sách cũ, vì không phân biệt được với lỗi. Tắt công tắc để xoá.
- Ô tìm hội thoại vẫn phân biệt dấu và hoa thường; chỉ mục "Bạn bè Zalo" thì không.
- Bạn mới kết trong ngày có thể tới hôm sau mới tìm được, trừ khi bấm **Cập nhật bạn bè**.
- Địa chỉ ảnh của Zalo có thể hết hạn. Khi đó CRM hiện chữ cái đầu tới lần cập nhật sau.
- Nhắn cho nhiều bạn chưa từng trò chuyện có thể bị Zalo hoặc khách coi là làm phiền. Bản này không có gửi hàng loạt.

**Đo trên Zalo thật (chưa làm), bằng một tài khoản, theo thứ tự.**

0. Cập nhật CRM trước, vẫn dùng tiện ích đang cài: nhận và gửi một tin. Đạt mới cài 1.19.0.
1. Danh sách bạn bè có tên và ảnh ở các trường đang dùng hay không (báo cáo kỹ thuật chỉ ghi số người có tên và số người có ảnh). Đây là giả định lớn nhất.
2. Sau khi đồng ý, số ảnh trong hội thoại 1-1 so với trước.
3. Mã người gửi trong nhóm khớp với mã trong danh sách bạn bè.
4. Gửi tin đầu tiên cho một bạn chưa từng nhắn (người biết trước): khách nhận được, CRM có đúng một hội thoại và một tin. Cần bật gửi thật (`ZaloPersonalSend__Mode=On`), vì chế độ thử chỉ cho phép hội thoại đã có sẵn.
