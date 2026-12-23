# Danh sách thành viên nhóm Zalo cá nhân trong CRM

**Mục tiêu:** Mở một nhóm Zalo trong Hộp thư CRM thì xem được danh sách thành viên kèm tên, gồm cả người không nằm trong danh sách nhóm nhưng tài khoản này đã thấy qua tin nhắn.

**Cách làm:** Đo trước trên Zalo thật bằng phản hồi đang có, không thêm lời gọi. Sau đó hiện người đã thấy qua tin nhắn. Cuối cùng thêm một loại lời gọi có giấy phép CRM để lấy tên những người chưa từng nhắn.

**Công nghệ:** tiện ích Chrome MV3 (`extensions/zalo`), .NET và PostgreSQL (`src/`), React (`CrmApp`).

## Hiện trạng (đã đọc trong code)
- `core.normalize` lấy tên người gửi từ `dName` của tin; Hộp thư hiện tên đó, thiếu thì ghi "Thành viên nhóm" (`InboxDetail.jsx`). Không có danh sách thành viên cho Zalo cá nhân; bảng `ZaloOaGroupMembers` chỉ do luồng Zalo OA ghi.
- Lời gọi `getmg-v2` (loại `group-names`) chỉ chạy cho nhóm chưa có tên. Tiện ích chỉ giữ tên nhóm và bỏ phần còn lại của phản hồi.
- Theo mã nguồn zca-js, phản hồi đó còn có `memVerList`, `currentMems` (có `dName`), `hasMoreMember`, `totalMember`, `creatorId`, `adminIds`, `setting.lockViewMember`. Tên theo mã lấy ở `{profile[0]}/api/social/group/members`. **Chưa đo trên Zalo thật.**
- Giới hạn chung hiện có: cách ít nhất 15 giây, 60 lời gọi/giờ, 200/ngày, một thiết bị, một tab.

## "Người không hiện trong danh sách" gồm những ai
| Trường hợp | Xử lý |
|---|---|
| Danh sách Zalo tải về mới có một phần (`hasMoreMember`) | Lấy đủ, tối đa 500 người mỗi nhóm |
| Đã nhắn tin rồi rời nhóm, hoặc có tin mà không có trong danh sách | Hiện với nhãn "Thấy qua tin nhắn, không có trong danh sách nhóm" |
| Trưởng nhóm khoá xem thành viên, tài khoản này **là** trưởng hoặc phó nhóm | Lấy như nhóm thường, vì Zalo cho tài khoản này xem |
| Trưởng nhóm khoá xem thành viên, tài khoản này **không** là trưởng hay phó nhóm | Chỉ hiện người đã nhắn tin và ghi "Nhóm này khoá xem thành viên". Không lấy mã hay tên những người còn lại, kể cả khi phản hồi của Zalo có kèm |

Lý do của dòng cuối: đó là lựa chọn riêng tư của trưởng nhóm, và những người đó chưa tương tác với tài khoản này. Muốn xem đủ thì nhờ trưởng nhóm đặt tài khoản làm phó nhóm.

## Bất biến
- I1. Mọi lời gọi chủ động có giấy phép CRM, tính chung vào các giới hạn hiện có. Không tăng trần, không giảm khoảng cách.
- I2. Nhóm khoá xem thành viên mà tài khoản không quản trị: không mã hay tên người chưa nhắn tin nào rời trang Zalo, vào log, báo cáo hoặc CRM.
- I3. Không đọc được `lockViewMember`, hoặc không xác định được vai trò, thì coi như nhóm đang khoá.
- I4. Nhóm ẩn bằng PIN không bị hỏi và không được gửi về. Khoá phiên, cookie và `imei` không rời trang.
- I5. Thành viên không tự thành khách hàng, không vào danh sách kết bạn, không vào tệp xuất.
- I6. Tin cũ và tên nhóm luôn đi trước thành viên. Lỗi ở phần này không làm dừng việc đồng bộ tin.
- I7. "Xoá lịch sử" và "Xoá toàn bộ" đều xoá hết thành viên của kênh. Kênh khác không đổi.
- I8. Ai đọc được hội thoại thì đọc được thành viên của nhóm đó, không rộng hơn.

## Điểm dễ sai cần có test
1. Nhóm đổi từ mở sang khoá sau khi đã lưu: lần cập nhật sau xoá những người chưa nhắn tin.
2. Tài khoản mất quyền phó nhóm: xử lý như dòng trên.
3. Hai người trùng tên: phân biệt theo mã, không gộp.
4. Zalo trả thiếu tên: hiện "Chưa rõ tên", không hỏi lại liên tục.
5. Nhóm trên 500 người: dừng ở 500 và ghi "500/1.200", không báo là đủ.

---

## Việc 1. Đo trên Zalo thật (không thêm lời gọi)
**Tệp:** `extensions/zalo/core.js`, `hook.js`, `background.js`, `README.md`, `test/core.test.mjs`, `test/chromium.test.mjs`.

**Tạo ra:** `core.memberShape(info, ownUid) → { tong, trongMemVer, trongCurrent, conThem, khoaXem: true|false|null, laQuanTri: true|false|null }`, chỉ gồm số và đúng/sai.

- [ ] Test `memberShape`: phản hồi mẫu cho đúng sáu trường; thiếu `setting` thì `khoaXem === null`; `JSON.stringify` kết quả không chứa mã hay tên nào trong mẫu.
- [ ] Đọc từ phản hồi `getmg-v2` sẵn có và đưa vào báo cáo kỹ thuật ở `dongBo.thanhVien`, tối đa 20 dòng, không có mã nhóm.
- [ ] Test Chromium: báo cáo có số liệu, số lời gọi Zalo không đổi.
- [ ] Commit, review độc lập, gửi bản đo cho chủ dự án.

**Mốc dừng:** cần báo cáo có ít nhất một nhóm thường và một nhóm khoá xem thành viên. Nếu không còn nhóm nào chưa có tên thì bản đo không thu được số liệu; khi đó xin chủ dự án cho hỏi lại **một** lần, có giấy phép `group-names`. Nếu `memVerList` không có hoặc rỗng ở nhóm thường thì dừng Việc 3 và báo lại; Việc 2 không phụ thuộc kết quả đo.

## Việc 2. Hiện người đã thấy qua tin nhắn
**Tệp:** tạo `ZaloPersonalGroupMemberQueries.cs` cạnh `EfZaloPersonalStore.cs`; sửa controller hội thoại, `InboxDetail.jsx`; test backend và CRM tương ứng.

**Tạo ra:** `GET .../conversations/{id}/zalo-members` → `{ locked: bool|null, total: int|null, listed: int, members: [{ userId, displayName, avatarUrl, role, source: "danh-sach"|"tin-nhan", lastSeenAt }] }`. Dùng đúng bộ lọc quyền của API chi tiết hội thoại.

- [ ] Test backend: ba người gửi trong nhóm cho ba dòng `tin-nhan`; người đổi tên lấy tên mới nhất; hai người trùng tên vẫn là hai dòng; hội thoại 1-1 trả 404; người không đọc được hội thoại nhận cùng mã lỗi như API chi tiết.
- [ ] Viết truy vấn từ `PageMessages`, không thêm bảng. Lần đầu lấy 100 người, "Xem thêm" lấy lại từ đầu với số lớn hơn để không sót người khi danh sách đổi giữa hai lần tải. Tìm theo tên.
- [ ] Test CRM rồi làm khung "Thành viên" trong chi tiết nhóm: có ô tìm, trạng thái tải, trống và lỗi.
- [ ] Chạy đủ test backend và CRM, lint, build; commit.

## Việc 3. Lấy tên người chưa từng nhắn (chỉ làm khi Việc 1 cho kết quả tốt)

### 3a. Máy chủ
**Tệp:** model `ZaloPersonalGroupMemberModel`, `ZaloPersonalGroupStateModel`, `AppDbContext`, migration chỉ thêm `AddZaloPersonalGroupMembers`, `EfZaloPersonalStore.ActiveCalls.cs`, `ZaloPersonalController.cs`, `ZaloPersonalPurgeWorker.cs`.

**Tạo ra:**
- Bảng thành viên, khoá duy nhất `(SocialChannelId, GroupThreadId, UserExternalId)`: `DisplayName varchar(300)`, `AvatarUrl`, `Role`, `LastListedAt`.
- Bảng trạng thái nhóm, khoá duy nhất `(SocialChannelId, GroupThreadId)`: `Locked`, `TotalMember`, `Complete` (lần tải gần nhất có đủ mọi người không), `AppliedGrantAt` (lúc cấp giấy phép của lần đọc đã ghi), `RefreshedAt`.
- Loại giấy phép `group-members`, thêm trần riêng 60 lời gọi/ngày nằm trong trần chung 200.
- `PUT /api/zalo-personal/groups/{threadId}/members` (xác thực bằng thiết bị): `{ nonce, locked, isAdmin, total, complete, members }`, tối đa 500 người. `nonce` là giấy phép `group-members` của bước `list` đã đọc nhóm đó.
- Thứ tự các lần đọc tính theo **lúc máy chủ cấp giấy phép**, không theo giờ của tiện ích. Máy chủ chỉ ghi khi giấy phép thuộc đúng kênh và thiết bị còn hiệu lực, cấp sau `AppliedGrantAt` của nhóm và cấp sau lần xoá gần nhất của kênh. Kiểm và ghi trong một giao dịch, giữ khoá hàng kênh như nhận tin và xoá.
- Gửi lại **cùng giấy phép** với lần đã ghi (bước `profile` bổ sung tên, hoặc gửi lại vì mất mạng) chỉ được điền tên và ảnh đang trống của người đã có dòng. Không thêm, không xoá người, không ghi đè hay làm trống giá trị đã có, nên thứ tự tới không quan trọng.
- Danh sách chỉ được lưu khi `isAdmin = true`, hoặc khi `locked = false` và `isAdmin = false`. **Mọi tổ hợp khác**, kể cả `locked = false` mà `isAdmin = null`, là nhóm bị hạn chế (I3).
- Mỗi lần đọc mới **thay cả danh sách** của nhóm, kể cả khi `complete = false`: không bao giờ lưu quá 500 người mỗi nhóm. Người vắng mặt mà từng nhắn vẫn hiện nhờ nguồn tin nhắn.

- [ ] Test giấy phép: lời gọi thứ 61 trong ngày bị từ chối nhưng `group-history` vẫn được cấp; đủ 200 lời gọi chung thì mọi loại bị từ chối.
- [ ] Test ghi: đủ chín tổ hợp `locked` × `isAdmin` (true, false, null) trên nhóm đã có dòng từ trước. Nhóm bị hạn chế thì xoá các dòng đã lưu của nhóm và ghi trạng thái, **kể cả khi yêu cầu có kèm `members`**; phần kèm theo bị bỏ, không lưu, không ghi nhật ký.
- [ ] Test thứ tự, cả hai chiều: đọc lúc mở rồi đọc lúc khoá, bản mở tới sau thì bị từ chối và danh sách vẫn trống; bản mở tới trước thì bản khoá xoá nó. Bản đọc trước khi "Xoá lịch sử" hoặc "Xoá toàn bộ" mà tới sau thì bị từ chối dù thiết bị còn hiệu lực.
- [ ] Test ghi: thiết bị của kênh khác hoặc đã thu hồi không ghi được; giấy phép của nhóm, kênh hay thiết bị khác bị từ chối; hai lần tải một phần, mỗi lần 500 người khác nhau, thì còn đúng 500 dòng; gửi lại cùng nội dung không tạo dòng trùng; bản `list` gửi lại tới sau bản `profile` cùng giấy phép thì tên vừa bổ sung vẫn còn.
- [ ] Test xoá: cả hai kiểu xoá đều hết thành viên và trạng thái của kênh, kênh khác còn nguyên.
- [ ] API ở Việc 2 gộp hai nguồn theo mã, ưu tiên tên trong danh sách. Trả riêng `current` (số người trong danh sách nhóm đã tải), `seenOnly` (số người chỉ thấy qua tin nhắn) và `complete`; test nhóm 10 người có 4 người cũ từng nhắn không bao giờ ra 13/10.

### 3b. Tiện ích
**Tệp:** `core.js`, `hook.js`, `bridge.js`, `background.js`, giao diện bảng bên, README, test.

**Tạo ra:** việc `group-members` có hai bước, **mỗi lời gọi Zalo** xin một giấy phép riêng và kiểm khoảng cách trước khi phát (120 mã thiếu tên là ba lời gọi, ba giấy phép):
1. `list`: `getmg-v2` cho tối đa 20 nhóm trong danh sách 15 nhóm hiện có. Lọc nhóm khoá **ngay trong trang**, trước khi phát sự kiện.
2. `profile`: `social/group/members`, tối đa 50 mã mỗi lần, chỉ hỏi mã chưa có tên.

- [ ] Test `core.membersAllowed(info, ownUid)`: chỉ đúng khi nhóm không khoá, hoặc tài khoản là `creatorId` hay nằm trong `adminIds`; thiếu trường thì sai.
- [ ] Test phần nền: 120 mã thiếu tên thì ba lời gọi, ba giấy phép, cách nhau ít nhất 15 giây.
- [ ] Test hook: nhóm khoá không có mã thành viên nào trong sự kiện, kho hay báo cáo; địa chỉ `profile` phải là https thuộc `zalo.me`; chuyển hướng bị chặn.
- [ ] Test phần nền: thứ tự tên nhóm, tin cũ, thành viên; mỗi nhóm làm mới sau 7 ngày; mã Zalo không trả tên chỉ hỏi lại sau 7 ngày; phần nền ngủ giữa chừng không gọi trùng; kết bạn đang chạy thì nhường.
- [ ] Zalo báo lỗi thì chỉ dừng việc này, trừ các lỗi đang kích hoạt dừng an toàn chung: giữ nguyên luật dừng hiện có.
- [ ] Bảng bên thêm dòng tiến độ "Thành viên nhóm" bằng `<progress>`, không khoá màn chính.
- [ ] Chạy đủ Node và Chromium (ba phần, có giới hạn RAM); commit.

### 3c. Giao diện CRM
- [ ] Khung "Thành viên" hiện `current/total` và số người chỉ thấy qua tin nhắn thành hai con số riêng, nhãn trưởng nhóm và phó nhóm. Nhãn "Không còn trong danh sách nhóm" chỉ dùng khi `complete = true`; tải một phần thì ghi "Thấy qua tin nhắn", và câu báo nhóm khoá kèm cách mở: nhờ trưởng nhóm đặt tài khoản làm phó nhóm.
- [ ] Test ba trạng thái: đủ, một phần (`500/1.200`), khoá.

## Kết thúc
- [ ] Review độc lập trên commit thật cho từng việc: quyền đọc, ranh giới dữ liệu, migration, lời gọi Zalo thật.
- [ ] Đo trên một nhóm thật nhỏ trước, đọc báo cáo rồi mới mở cho đủ 15 nhóm.
- [ ] Push hoặc mở PR chỉ khi chủ dự án đồng ý.

## Thời gian lấy dự kiến
Hỏi 15 nhóm tốn 1 lời gọi, cộng 1 lời gọi cho mỗi 50 người chưa có tên. Ví dụ 15 nhóm, mỗi nhóm 100 người chưa trùng nhau: 31 lời gọi, ít nhất khoảng 8 phút. Nhóm lớn có thể kéo sang ngày sau vì trần 60 lời gọi/ngày.

## Không làm
- Lấy danh sách của nhóm khoá khi tài khoản không quản trị nhóm.
- Tự tạo khách, tự kết bạn hay nhắn tin cho thành viên.
- Số điện thoại của thành viên.
