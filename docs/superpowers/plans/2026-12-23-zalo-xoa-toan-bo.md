# Xoá toàn bộ dữ liệu của một tài khoản Zalo cá nhân, và lấy đủ tin cũ sau khi ghép lại

**Mục tiêu:** Admin ngắt một tài khoản Zalo cá nhân và xoá mọi dữ liệu của nó trong CRM, kể cả khách chỉ có ở tài khoản đó. Ghép lại sau đó được tính như tài khoản mới, nên tin cũ lấy lại được. Tiện ích lấy tin cũ đủ 15 nhóm và luôn có thanh tiến độ.

**Hiện trạng (đã đọc trong code):**
- "Ngắt và xoá lịch sử chat" tạo `ZaloPersonalPurgeJobs` với `Cutoff`. Sau khi ghép lại, `ReceiveMessagesAsync` trả `duplicate` cho mọi tin gửi trước mốc đó, nên CRM trống. Hành vi này giữ nguyên cho lựa chọn cũ.
- Hộp thư chỉ hiện hội thoại, mà hội thoại chỉ sinh ra khi có tin.
- Tiện ích chốt danh sách nhóm một lần khi lịch sử bắt đầu chạy (khoảng 2 phút sau khi ghép), chỉ gồm nhóm có tin thật (`msgSeen`). Chốt được 0–3 nhóm thì lịch sử chuyển `done` và không bao giờ bổ sung.
- Bộ đếm lịch sử của tiện ích nằm trong IndexedDB, sống qua ngắt và ghép lại.

## Quyết định của chủ dự án (2026-12-23)
1. Tin cũ lấy đủ 15 nhóm, kể cả nhóm chưa có tin mới. Trần 100 tin mỗi nhóm, nhịp gọi và sổ lời gọi giữ nguyên.
2. "Xoá toàn bộ" xoá khách được tạo từ tài khoản đó và chỉ có ở đó, kèm ghi chú và cơ hội. Khách còn liên kết kênh khác thì giữ. Có hiện số lượng trước khi xác nhận.

## Bất biến
- I1. Kênh khác, khách của kênh khác và khách nhập tay hoặc từ Excel không mất dòng nào.
- I2. Sổ lời gọi Zalo (`ZaloPersonalActiveCalls`, `ZaloPersonalActiveCallStates`) sống qua "Xoá toàn bộ": xoá rồi ghép lại không đặt lại giới hạn 60 lời gọi/giờ, 200/ngày, 30 lời mời/ngày, cũng không gỡ trạng thái dừng an toàn. Vì `ActiveCalls` cascade theo thiết bị và kênh, dòng kênh và dòng thiết bị được giữ làm vỏ và xoá tên.
- I3. Chỉ Admin còn hiệu lực dùng được "Xoá toàn bộ" và xem số lượng. Người ghép vẫn chỉ dùng được lựa chọn cũ.
- I4. Lựa chọn cũ không đổi hành vi, kể cả mốc chặn tin cũ và việc giữ khách.
- I5. Không ghi nội dung tin, UID, tên hay số điện thoại vào job, nhật ký, log.
- I6. Chat ẩn không bị gọi lịch sử, không rời trình duyệt.
- I7. Mỗi nhóm tối đa 100 tin và 2 lời gọi cho mỗi lần "tài khoản mới"; tối đa 15 nhóm.

## Máy chủ
- Cột `ZaloPersonalPurgeJobs.Scope varchar(16) NOT NULL DEFAULT 'lich-su'`, giá trị `lich-su` | `toan-bo`; cột `CustomersDeleted int NOT NULL DEFAULT 0`; cột `TracksCustomers bool NOT NULL DEFAULT false` (pha 1 có ghi dấu vết hay không: job tạo từ bản này là `true`; đặt một lần lúc tạo, nâng cấp phạm vi không đổi giá trị này). Bảng `ZaloPersonalPurgeTraces (SocialChannelId, Kind, RefId, ToDelete)`, khoá chính là ba cột đầu, `Kind` là `khach` | `co-hoi`: dấu vết "khách này từng thuộc kênh kia" và tập khách, cơ hội đã được xác nhận xoá. Chỉ có mã, không có dữ liệu cá nhân. Migration `AddZaloPurgeScope`, chỉ thêm.
- Pha 1 của cả hai phạm vi ghi dấu vết `khach` cho mọi khách có liên kết ở kênh và mọi khách của cơ hội sắp bị gỡ nguồn, trước câu `UPDATE` gỡ nguồn, trong cùng giao dịch. Worker ghi thêm lần nữa cho các liên kết còn lại ngay trước khi xoá chúng. Mỗi lần ghi, dấu vết được ghi cho **mọi hồ sơ trong nhóm gộp chưa tách** của khách đó, vì liên kết đang đứng tên hồ sơ giữ lại có thể là của hồ sơ nguồn và sẽ về hồ sơ nguồn khi tách. Nhờ vậy `toan-bo` chạy sau một lần `lich-su` đã xong vẫn tìm ra khách, và `toan-bo` của kênh khác biết khách từng ở kênh này.
- `POST /zalo-personal/accounts/{id}/purge` nhận thêm `scope` (thiếu = `lich-su`; giá trị lạ = 400). `toan-bo` mà không phải Admin = 403.
- `GET /zalo-personal/accounts/{id}/purge-preview` (chỉ Admin): `{ conversations, messages, customers, opportunities, keptCustomers }`.
- Nâng cấp: đang có job `lich-su` chưa xong mà Admin yêu cầu `toan-bo` thì đổi chính job đó thành `toan-bo` (job lỗi thì đưa về chờ). Worker khoá kênh rồi khoá job (`FOR UPDATE`) đầu mỗi lô, cùng thứ tự với pha 1, nên không có lần nào đánh dấu xong theo phạm vi cũ.
- Khách bị xoá khi thoả tất cả, tính trên cả nhóm hồ sơ nối nhau bằng bản ghi gộp chưa tách (`CrmCustomerMergeRecords.IsUndone = false`, truy vấn đệ quy):
  - thuộc kênh này: có liên kết hoặc dấu vết ở kênh này; hoặc là khách mồ côi (cả nhóm không có liên kết hay dấu vết ở bất kỳ kênh nào) tạo trước một job `TracksCustomers = false` của chính kênh này;
  - mọi hồ sơ trong nhóm có `CreatedBy = 'system:identity-link'`;
  - không hồ sơ nào có liên kết (kể cả đã xoá mềm) hoặc dấu vết ở kênh khác;
  - không có cơ hội gắn kênh khác hoặc gắn bình luận; không có dòng mời kết bạn ở kênh khác;
  - chắc chắn không bị mất dấu ở kênh khác: mọi hồ sơ trong nhóm được tạo sau khi mọi job `TracksCustomers = false` của kênh khác đã hoàn tất (`CompletedAt`). Job đó chưa hoàn tất, hoặc khách có trước lúc nó hoàn tất, thì giữ khách, vì không còn gì chứng minh khách chỉ thuộc kênh này. Xét mọi phạm vi (kể cả job đã được nâng cấp). Một điều kiện này che cả liên kết đã xoá lẫn cơ hội đã mất nguồn.
- Pha 1 của `toan-bo` nhận kèm `fingerprint` của bản xem trước (SHA-256 của danh sách mã khách và mã cơ hội sẽ xoá, đã sắp thứ tự), tính lại sau khi đã khoá kênh và trước khi gỡ cơ hội; khác thì 409 `so-lieu-da-doi`, không đổi gì. Thiếu mã này thì 400. So mã chứ không so số lượng: một khách ra khỏi danh sách và một khách khác vào thì số vẫn bằng nhau. Bản xem trước và pha 1 dùng chung một câu truy vấn. Pha 1 chốt mã khách và mã cơ hội sẽ xoá vào dấu vết với cờ `ToDelete`. Worker chỉ xoá khách có cờ mà lúc khoá vẫn thoả điều kiện và mọi cơ hội hiện có của nhóm hồ sơ đều nằm trong tập đã chốt; có cơ hội mới thì giữ nguyên cả nhóm (khách và cơ hội), chỉ gỡ liên kết với kênh.
- Thử lại job lỗi: khoá kênh rồi khoá job, kiểm quyền theo phạm vi thật của job lúc đó. Job `toan-bo` chỉ Admin còn hiệu lực thử lại được, người ghép nhận 403.
- Worker với `toan-bo`, sau khi hết hội thoại và tin mồ côi: mỗi lô tối đa 200 nhóm hồ sơ, khoá mọi hồ sơ của lô bằng một câu `ORDER BY "Id" FOR UPDATE` (cùng thứ tự với gộp/tách), rồi khoá các cơ hội của các hồ sơ đó để cơ hội đang được chuyển sang khách khác không bị xoá theo, kiểm lại điều kiện sau khi khoá, rồi xoá: người theo dõi cơ hội, cơ hội, ghi chú, nhắc việc, thẻ, số phụ, nhật ký khách, bản ghi gộp, liên kết, dòng mời, khách. Hết khách thì bước cuối trong một giao dịch: xoá liên kết còn lại, lời mời kết bạn (`FriendInviteMarks`, `Items`, `Batches`) của kênh, chat đã chọn, hồ sơ, dòng tài khoản nhân viên, thẻ bảng; đổi tên thiết bị và kênh thành "Đã xoá", kênh `IsDeleted = true`, `IsActive = false`; ghi nhật ký.
- Không gắn được mã kênh khác vào khách đang bị xoá: nơi gọi duy nhất của `ClaimIdentityAsync` đã khoá dòng khách `FOR UPDATE` và kiểm tra khách còn tồn tại, nên không cần sửa gì thêm.
- Mốc chặn: lấy job xong gần nhất của kênh; job đó là `toan-bo` thì không chặn tin cũ.
- Trả lời ghép nối thêm `historyEpoch`: mã job `toan-bo` xong gần nhất, hoặc null.
- Danh sách tài khoản không trả kênh đã xoá toàn bộ. Nhân viên ghép lại vẫn nhận `kenh-da-ngat-can-admin`.

## Màn CRM
- Hộp thoại ngắt của Admin thêm nút "Ngắt và xoá toàn bộ". Bước 1 hiện số hội thoại, tin, khách, cơ hội sẽ xoá và số khách được giữ; bước 2 gõ đúng tên. Không tải được số lượng thì không cho đi tiếp. Nói rõ CRM giữ mã tài khoản, nhật ký thao tác và sổ đếm lời gọi Zalo.

## Tiện ích (1.9.6)
- Danh sách nhóm được bổ sung tới đủ 15 khi có thêm nhóm đủ điều kiện; nhóm có tin thật đứng trước, nhóm chỉ có trong danh sách đứng sau. Lịch sử đang `done` vì hết nhóm mà có nhóm mới thì chạy tiếp; đang tạm dừng thì không tự chạy.
- Hỏi tên nhóm: thêm các nhóm trong danh sách 15.
- `historyEpoch` khác null và khác giá trị đã lưu cho UID: xoá bộ đếm lịch sử của UID đó, đưa trạng thái chuẩn bị và lịch sử về đầu. Máy chủ cũ không trả trường này thì giữ nguyên.
- Thanh tiến độ cho cả ba bước: chờ = 0, xong = đầy, đang làm mà chưa biết tổng = thanh chạy không số. Bước "Đồng bộ chat" có bốn bước con. Ngoài màn chuẩn bị, đầu màn chính hiện thanh của việc còn đang chạy. Ghép lại thì bước đồng bộ tính lại nhưng không khoá màn.
- Báo cáo kỹ thuật thêm tên trường và kiểu của kho `message` (không có giá trị), để biết có đọc được tin sẵn có trong trình duyệt cho chat cá nhân hay không.

## Tiêu chí nghiệm thu
- AC1. `toan-bo` trên kênh A: 0 hội thoại, tin, liên kết, lời mời, chat đã chọn, hồ sơ của A; khách tự tạo chỉ có ở A bị xoá cùng ghi chú, nhắc việc, thẻ, số phụ, cơ hội. Khách có liên kết ở B, khách nhập tay và khách từ Excel còn nguyên. Số dòng của kênh B không đổi.
- AC2. Khách tự tạo đã gộp với khách nhập tay (hai chiều, và gộp hai tầng) được giữ.
- AC3. Không có gì đổi sau lúc xác nhận thì số lượng ở bản xem trước bằng đúng số bị xoá; có thay đổi thì chỉ xoá ít hơn, không bao giờ nhiều hơn. Danh sách khách hoặc cơ hội đổi giữa lúc xem và lúc xác nhận thì 409, không có gì bị xoá, kể cả khi số lượng vẫn bằng nhau.
- AC3b. Khách X có ở A và B: `lich-su` ở B rồi `toan-bo` ở A thì X và cơ hội của X còn nguyên. Với lần xoá cũ ở B không có dấu vết: mọi khách tạo trước khi lần đó xong được giữ, dù có hay không có cơ hội; khách tạo sau đó và chỉ có ở A thì bị xoá.
- AC3c. `lich-su` ở A (có và không có dấu vết) rồi `toan-bo` ở A: khách chỉ có ở A bị xoá. Có thêm kênh khác từng xoá không dấu vết thì khách mồ côi được giữ.
- AC3d. X có liên kết ở A và chỉ có cơ hội gắn hội thoại của B: `lich-su` ở B rồi `toan-bo` ở A thì X và cơ hội còn nguyên.
- AC3f. Như AC3d nhưng job của B tạo trước bản này (không dấu vết), được nâng cấp thành `toan-bo` rồi chạy xong: `toan-bo` ở A vẫn giữ X và cơ hội.
- AC3g. X (tự tạo, có ở A và B) gộp vào Y → `lich-su` ở B → tách → `toan-bo` ở A: X và ghi chú còn nguyên.
- Hạn chế chấp nhận: X chỉ có ở A, gộp vào Y chỉ có ở B, `lich-su` ở B, rồi tách: X mang dấu B nên `toan-bo` ở A giữ X lại. Sai về phía giữ; Admin xoá tay được. Màn xác nhận vẫn hiện đúng số khách được giữ.
- AC3e. Cơ hội tạo sau lúc xác nhận, trước khi worker chạy: khách và mọi cơ hội của khách đó được giữ.
- AC4. Người ghép gọi `toan-bo`, xem trước, hoặc thử lại job `toan-bo` đã lỗi (kể cả job vừa được nâng cấp) nhận 403 và không có gì đổi. Admin bị khoá cũng vậy.
- AC5. Sau `toan-bo`, số dòng sổ lời gọi và trạng thái dừng không đổi; ghép lại dùng lại đúng kênh và giới hạn vẫn tính các lời gọi cũ.
- AC6. Ghép lại sau `toan-bo`: tin gửi trước lúc xoá được nhận (`accepted`). Ghép lại sau `lich-su`: vẫn `duplicate`. `lich-su` → `toan-bo`: nhận. `toan-bo` → `lich-su`: chặn.
- AC7. Lỗi giữa chừng ở bước khách: lô lùi hết, thử lại xong thì kết quả như AC1.
- AC8. Yêu cầu `toan-bo` khi job `lich-su` đang chờ, đang chạy hoặc lỗi: kết thúc với kết quả `toan-bo`.
- AC9. Tiện ích: chốt 0 nhóm rồi có 41 nhóm trong danh sách thì lấy đúng 15 nhóm; nhóm ẩn không bị gọi; nhóm thứ 16 không bị gọi; tạm dừng thì không gọi.
- AC10. Tiện ích: `historyEpoch` mới thì bộ đếm của UID đó về 0, UID khác không đổi; ghép lại lần nữa cùng giá trị thì không đặt lại; thiếu trường thì không đổi.
- AC11. Ba thanh tiến độ hiện ở mọi trạng thái của màn chuẩn bị; màn chính có thanh khi còn việc đang chạy và hết khi xong.
- AC12. Báo cáo không chứa giá trị nào của kho `message`, chỉ tên trường dạng chữ và kiểu.
