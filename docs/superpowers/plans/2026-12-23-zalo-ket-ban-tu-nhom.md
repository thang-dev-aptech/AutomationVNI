# Xem thành viên nhóm và kết bạn từ nhóm, ngay trong tiện ích Zalo

**Mục tiêu:** Trong bảng bên của tiện ích, nhân viên chọn một nhóm, xem danh sách thành viên, tick những người muốn mời rồi gửi lời mời kết bạn.

**Cách làm:** Danh sách thành viên chỉ tải khi nhân viên mở nhóm và chỉ giữ trong bộ nhớ của trình duyệt. CRM chỉ nhận tên và mã Zalo của người được tick. Lời mời chạy qua lượt gửi, giấy phép và giới hạn đang có của phần Kết bạn.

**Thay cho:** Việc 3 của `2026-12-23-zalo-thanh-vien-nhom.md`. Không còn lưu cả danh sách thành viên vào CRM. Hai điểm được đổi so với kế hoạch đó và kế hoạch `2026-12-22-zalo-ket-ban.md`:
- Thành viên được mời kết bạn khi nhân viên tự tick chọn. Trước đây không cho phép.
- Người được mời có thể chưa cho số. Câu xác nhận phải nói đúng điều đó, không dùng lại câu "đã cho số".

## Màn hình
1. Mục "Thành viên nhóm" ở màn chính của bảng bên: danh sách nhóm, có ô tìm.
2. Chọn nhóm: tên, vai trò (trưởng, phó), trạng thái (bạn bè, đã mời, chưa mời), ô tìm, ô tick. Hiện "đã tải/tổng số".
3. Nút "Gửi kết bạn (n)": ô lời chào, câu xác nhận, số lời mời còn lại hôm nay, rồi mới gửi.
4. Tiến độ, tạm dừng và huỷ dùng màn Kết bạn đang có.

## Bất biến
- I1. Không lời mời nào đi mà không có nhân viên tick từng người và xác nhận. Không có chế độ tự mời cả nhóm hay tự mời người mới vào.
- I2. Giữ nguyên giới hạn: 30 lời mời một ngày cho cả tài khoản (tính chung với khách từ CRM và Excel), 08:00–20:00, cách nhau 5–10 giây, 60 lời gọi/giờ và 200/ngày. Không thêm kỹ thuật che việc gửi tự động.
- I3. Nhóm khoá xem thành viên chỉ tải khi tài khoản là trưởng hoặc phó nhóm. Không đọc được cờ khoá hoặc vai trò thì coi là khoá. Lọc ngay trong trang Zalo.
- I4. Người không được tick: mã và tên không vào CRM, `chrome.storage`, log hay báo cáo kỹ thuật.
- I5. Mỗi người tối đa một lời mời trên một tài khoản Zalo, kể cả khi người đó cũng là khách có số điện thoại đã được mời.
- I6. Thành viên được mời không tự thành khách hàng.
- I7. Nhóm và chat ẩn bằng PIN không hiện và không bị hỏi. Khoá phiên, cookie, `imei` không rời trang.
- I8. "Xoá toàn bộ" xoá hết lượt gửi và dấu đã mời của kênh. Kênh khác không đổi.
- I9. Lỗi tải thành viên không làm dừng việc đồng bộ tin, trừ lỗi đang kích hoạt dừng an toàn chung.

## Việc 1. CRM
**Tệp:** `FriendInviteModels.cs`, `AppDbContext.cs`, migration `AddFriendInviteMembers`, `FriendInviteService.cs`, `EfFriendInviteStore.cs`, `EfFriendCallPort.cs`, `EfZaloPersonalStore.ActiveCalls.cs`, `ZaloPersonalPurgeWorker.cs`, controller.

- `FriendInviteItems`: `CrmCustomerId` và `PhoneE164` cho phép trống; thêm `MemberName varchar(300)`, `GroupThreadId varchar(200)`. Ràng buộc: hoặc có đủ khách và số, hoặc có đủ `PeerId` và `GroupThreadId`.
- Bảng `FriendInviteMemberMarks`, khoá `(SocialChannelId, PeerId)`: `ItemId`, `Nonce`, `CreatedAt`.
- `POST friend-invites/member-batches`: `{ clientRequestId, groupThreadId, members: [{ userId, name }], template, consent, staffId }`, 1–200 người. Dòng tạo ra ở trạng thái `found`, nên không tốn lượt tìm số.
- `POST friend-invites/member-states`: nhận tối đa 500 mã, trả mã nào đã mời. Không lưu, không ghi mã vào log.
- Loại giấy phép `group-members`: trần riêng 60 lời gọi/ngày, nằm trong trần chung.

- [ ] Test: người đã mời qua số điện thoại thì không mời lại qua nhóm, và ngược lại; hai yêu cầu cùng lúc chỉ ra một lời mời.
- [ ] Test: lời mời thứ 31 trong ngày bị từ chối dù trộn cả hai nguồn; chế độ `Off` và chế độ số thử từ chối lượt từ nhóm.
- Việc kế tiếp mà CRM trả cho tiện ích có kèm mã Zalo khi là thành viên nhóm, vì người này không qua bước tìm số. Tiện ích không dùng được mã (chat vừa bị ẩn) thì xin bước tìm, CRM bỏ người đó và đi tiếp.
- Mã nhóm chỉ kiểm đúng dạng, không bắt nhóm đã có trong CRM: nhóm chưa có tin nào thì CRM chưa biết, và mã này chỉ để ghi lại nguồn.
- [ ] Test: mã nhóm sai dạng, chính tài khoản, mã người sai dạng, thiếu xác nhận đều bị từ chối.
- [ ] Test: báo cáo gửi lại không tạo dấu thứ hai; "chưa gửi" gỡ đúng dấu của giấy phép đó.
- [ ] Test: cả hai kiểu xoá; migration chạy trên dữ liệu có sẵn; không tạo khách mới.

## Việc 2. Tiện ích
**Tệp:** `core.js`, `hook.js`, `bridge.js`, `background.js`, tạo `panel-members.js`, `panel-home.js`, `panel-friends.js`, `manifest.json` 1.10.0, README, test.

- `core.membersAllowed(info, ownUid)`: chỉ đúng khi đọc được `lockViewMember` và nhóm không khoá, hoặc tài khoản là `creatorId` hay nằm trong `adminIds`.
- `group-members` bước `list`: `getmg-v2` cho đúng một nhóm. Bước `profile`: `social/group/members`, tối đa 50 mã mỗi lời gọi. Mỗi lời gọi một giấy phép. Dừng ở 500 người.
- Kết quả giữ trong bộ nhớ phần nền, mất khi đổi tài khoản, ngắt kết nối hoặc trình duyệt đóng.

- [ ] Test: nhóm khoá không có mã nào trong sự kiện, kho hay báo cáo; ba tổ hợp thiếu trường đều coi là khoá.
- [ ] Test: 120 người cần một lời gọi `list` và ba lời gọi `profile`; đóng màn giữa chừng thì không gọi tiếp.
- [ ] Test: đổi tài khoản giữa lúc tải thì bỏ kết quả; đang gửi kết bạn thì việc tải nhường.
- [ ] Test: trạng thái bạn bè và đã mời thì không tick được; chỉ người được tick có trong yêu cầu gửi CRM.
- [ ] Giao diện: tra `modern-web-guidance` trước khi viết; dùng được bằng bàn phím; nhóm trống, khoá, lỗi, một phần đều có câu riêng.

## Việc 3. Kiểm chứng
- [ ] Đủ test backend, Node, Chromium (ba phần, có giới hạn RAM), build. Review độc lập trên commit thật.
- [ ] Đo trên Zalo thật với một nhóm nhỏ: danh sách đủ người, rồi gửi đúng một lời mời tới tài khoản của người trong trung tâm.

**Chưa đo, có thể làm đổi kế hoạch:** `social/group/members` có trả tên và cờ bạn bè không; tham số nguồn của lời mời khi kết bạn từ nhóm (`reqsrc` hiện là 30, dùng cho người tìm bằng số). Phải xem Zalo Web tự gửi giá trị nào rồi dùng đúng giá trị đó.

## Không làm
- Mời cả nhóm bằng một nút, hoặc tự mời theo lịch.
- Tải thành viên của nhóm khoá khi không quản trị nhóm.
- Lấy số điện thoại của thành viên, xuất danh sách ra tệp, nhắn tin cho thành viên.
