# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2 (tối đa khoảng 100 tin mỗi chat)

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0).

Thiết kế gốc đã được duyệt: `docs/superpowers/specs/2026-12-12-zalo-extension-history-fetch-design.md`. Kế hoạch này làm **bước 1** và **mục 3 (tiến độ và điều khiển)** của thiết kế đó. Có hai thay đổi đã được chủ dự án chốt:

- `TARGET_PER_CHAT` = **100**, thay cho 20.
- **Bỏ bước 2** (`getrecentv2`). Lý do: thử thật ngày 2026-12-14 cho thấy 511 trả 667 tin nhóm chỉ trong một trang, nên chưa cần thêm loại lời gọi mới.

Lấy tên cho chat cá nhân chưa có tên cũng **không** thuộc kế hoạch này.

## Kết quả thử thật làm nền (bản 1.3.0, 2026-12-14)

- 510 trả 3 gói, 116 tin. 511 trả 14 gói, 667 tin.
- Hỏi tên nhóm (getmg-v2): 2 lần hỏi, nhận 15 tên.
- CRM demo có 717 tin trong 23 hội thoại. Không có lỗi, không tin bị bỏ.

## Giữ nguyên (invariant)

- **I1.** Mọi lời gọi tới Zalo (510, 511, getmg-v2) đi chung một `callLog` và `C.nextCallAt(scaledPace())`:
  - cách nhau ≥ 30 giây + ngẫu nhiên 0–30 giây;
  - tối đa 60 lời gọi mỗi giờ, 200 mỗi ngày theo giờ Việt Nam;
  - mỗi lúc chỉ có **một** lời gọi đang chờ trả lời, của bất kỳ loại nào;
  - `callLog` được ghi **trước** khi gửi. Phần nền thức dậy ở pha `sending` thì không gửi lại, mà dừng với lý do `khong-ro-ket-qua`.
- **I2.** Gặp lỗi thì dừng hẳn (`paused` kèm lý do) và không tự thử lại. Chỉ chạy tiếp khi người dùng bấm "Tiếp tục" trong popup, hoặc admin bấm "Tiếp tục" trong CRM.
- **I3.** Khoá phiên và cookie không rời trang Zalo. Lệnh 510/511 vẫn đi qua đường hiện có: `request-old`, cùng socket đã nhận khoá, hook tự chặn khi hai lần gửi trên cùng socket cách nhau dưới 30 giây.
- **I4.** Chat ẩn không xuất hiện trong lời gọi nào. Tin của chat ẩn không được gửi lên CRM. Mọi bộ lọc chat ẩn hiện có giữ nguyên.
- **I5.** Tin lịch sử đi theo đường nghe thụ động hiện có (giải mã → `onMessages` → hàng đợi → `POST messages`). Không có đường ghi thứ hai. CRM tự bỏ tin trùng theo mã tin, không tạo chưa đọc giả (`PersonalNewMessageGrace`), và không xoá hay ghi đè tin đã có.
- **I6.** Tin mới vẫn được nghe và gửi như hiện nay. Việc lấy lịch sử không chặn hàng đợi tin mới.
- **I7.** Phạm vi đe doạ đã chốt: trang Zalo không tấn công tiện ích. Không thêm phòng thủ chống trang giả sự kiện DOM hay vá prototype.
- **I8.** Endpoint mới của CRM theo đúng phân quyền hiện có:
  - endpoint cho tiện ích xác thực bằng mã thiết bị;
  - endpoint cho admin dùng cùng quyền với `DELETE accounts/{channelId}`;
  - một thiết bị chỉ đọc và ghi trạng thái của đúng kênh Zalo của nó.

## Thiết kế

### A. Tiện ích: bộ chạy lịch sử (thay cho lượt thử 2 lời gọi)

- **Thay `probe`.**
  - Trạng thái mới lưu ở `storage.local`: `history = { status: 'idle'|'running'|'paused'|'done', reason, kinds: { 510: Kind, 511: Kind }, startedAt, updatedAt }`, với `Kind = { cursor: string|null, pages: number, done: boolean, doneReason: string }`.
  - Pha chạy lưu ở `historyRun = { phase: 'wait'|'sending'|'listen', cmd, tabId, docId, socketSeq, dueAt, sentAt, minId }`.
  - Bỏ nút "Thử lấy tin cũ" và dữ liệu `probe` cũ. Khi nâng cấp, xoá `probe`/`probeRun` khỏi storage.
- **Thứ tự.** Làm 511 (nhóm) trước, rồi 510 (cá nhân). Mỗi loại có con trỏ riêng.
- **Một trang.**
  1. Gửi `request-old` với `cmd` và `lastId = cursor` (trang đầu là `null`).
  2. Chờ trả lời `REPLY_WAIT_MS` = 60 giây, như hiện nay.
  3. Trong thời gian chờ, mỗi tin `source: 'socket'` có `command === cmd` từ đúng `tabId` cập nhật `minId`, là mã tin nhỏ nhất theo số. Mã tin là chuỗi chữ số, nên so bằng `BigInt` (xem `C.minMessageId`).
  4. Hết thời gian chờ:
     - không có gói trả lời nào → lỗi `khong-tra-loi`, dừng hẳn;
     - có gói mà `minId` rỗng (trang rỗng) → loại này `done`, `doneReason: 'het-tin'`;
     - `minId` không nhỏ hơn `cursor` cũ → `done`, `doneReason: 'khong-cu-hon'`;
     - còn lại thì `cursor = minId`, `pages += 1`.
- **Dừng một loại (`done`)** khi xảy ra một trong các điều sau:
  - trang rỗng, hoặc không cũ hơn trang trước;
  - `pages >= MAX_PAGES_PER_KIND = 30`;
  - mọi chat thuộc loại đó (nhóm với 511, cá nhân với 510), không ẩn, có trong `chatDirectory` hoặc `selectedChats`, đều có `messageCount >= 100`. Số này lấy từ `GET /chats` (mục B), làm mới trước mỗi trang.
- **Cả hai loại `done`** → `history.status = 'done'`.
- **Lỗi → `paused` kèm lý do.** Giữ nguyên các lý do của lượt thử: `khong-co-tab`, `tab-dong`, `khac-trang`, `khac-socket`, `khong-co-hook`, `loi-zalo-<mã>`, `khong-tra-loi`, `khong-ro-ket-qua`, `qua-som`, `khong-co-socket`, `sai-lenh`, `khac`. Thêm `admin-tam-dung` và `nguoi-dung-tam-dung`.
  - Mỗi lượt chạy gắn với một trang (`docId`) và một socket (`socketSeq`).
  - Trang Zalo tải lại, hoặc socket nối lại, thì dừng với `khac-trang` hoặc `khac-socket`.
  - Khi "Tiếp tục", lượt chạy gắn với trang hiện tại và đi tiếp từ `cursor` đã lưu, không làm lại từ đầu.
- **Bắt đầu.**
  - Tự bắt đầu khi đã ghép nối, có tab đúng tài khoản, chưa có `history` (`idle`), và đã ghép nối hoặc cài bản mới được ≥ 2 phút.
  - Trạng thái `done` không tự chạy lại. Người dùng bấm "Lấy lại lịch sử" thì đặt lại con trỏ và chạy lại từ đầu, vẫn theo giới hạn tốc độ.
- **Tạm dừng và tiếp tục.**
  - Popup có nút "Tạm dừng" khi đang chạy, "Tiếp tục" khi đã dừng, "Lấy lại lịch sử" khi đã xong.
  - Tạm dừng khi đang ở pha `listen`: vẫn đếm nốt các gói về trong cửa sổ đó, rồi dừng mà không gửi trang tiếp.
- **Chung giới hạn với tên nhóm.**
  - Bỏ điều kiện "tên nhóm không chạy khi lượt thử đang chạy".
  - Thay bằng loại trừ lẫn nhau: tên nhóm không gửi khi `historyRun.phase` là `sending` hoặc `listen`, và bộ chạy lịch sử không gửi khi `nameRun.phase` là `sending`.
  - Cả hai kiểm tra trong `locked()` trước khi ghi `callLog`.
- **Báo kỹ thuật.** Thay `thuTinCu` bằng `lichSu`: `status`, `reason`, `pages` và `done` của từng loại, `soChatDu`/`soChatTong` theo từng loại. Chỉ ghi số đếm, không ghi mã hay tên chat.
- **Popup.** Một dòng tiến độ, ví dụ: "Lịch sử: đang lấy nhóm, trang 4/30 · Đã đủ 100 tin: 9/16 nhóm, 2/7 chat cá nhân". Lý do dừng hiện bằng tiếng Việt.
- **Phiên bản 1.4.0.** README có mục ngắn mô tả hành vi và giới hạn.

### B. CRM backend

- **Bảng mới `ZaloPersonalHistoryStates`**, một dòng cho mỗi kênh Zalo (`SocialChannelId`, khoá chính và khoá ngoại tới kênh, xoá theo kênh). Các cột:
  - `Status varchar(16)`, `Reason varchar(40)`;
  - `ProgressJson jsonb`, tối đa 4 KB, gồm `pages` và `done` của 510/511, `soChatDu`/`soChatTong` mỗi loại;
  - `PauseRequested bool not null default false`, `ResumeSeq int not null default 0`;
  - `UpdatedAt timestamptz`.
  Thêm migration mới. Không sửa migration cũ.
- **`POST heartbeat`** nhận thêm trường tuỳ chọn `history { status, reason, progress }`.
  - Kiểm tra: `status` thuộc 4 giá trị cho phép; `reason` ≤ 40 ký tự, chỉ gồm `[a-z0-9-]`; `progress` chỉ chứa số nguyên không âm và bool trong đúng các khoá đã định, quá giới hạn thì trả 400.
  - Lưu vào dòng của kênh mà thiết bị thuộc về.
  - Trả thêm `historyPauseRequested: bool`.
- **`GET chats`** trả thêm `messageCount` cho mỗi chat. Đây là số tin CRM đang có của hội thoại tương ứng, chặn ở **100**: đếm bằng `LIMIT 100` hoặc `LEAST(count, 100)`, không đếm toàn bộ bảng.
- **Admin:**
  - `POST accounts/{channelId}/history/pause` đặt `PauseRequested = true`;
  - `POST accounts/{channelId}/history/resume` đặt `PauseRequested = false` và tăng `ResumeSeq` lên 1.
  - Cả hai dùng cùng quyền với `DELETE accounts/{channelId}`.
- **`GET accounts`** trả thêm trạng thái lịch sử của mỗi tài khoản: `status`, `reason`, `progress`, `pauseRequested`, `updatedAt`.
- **Cột thêm `ResumeSeq int not null default 0`.** Mỗi lần admin bấm resume, server tăng số này lên 1. Heartbeat trả `historyPauseRequested` và `historyResumeSeq`.
- **Tiện ích dùng hai giá trị đó như sau:**
  - `historyPauseRequested` bật → `paused` với `admin-tam-dung`, áp dụng chậm nhất ở heartbeat kế tiếp (mỗi phút);
  - `historyResumeSeq` lớn hơn số tiện ích đã lưu (`lastResumeSeq`) và cờ pause đang tắt → lưu số mới, rồi nếu đang `paused` (bất kể lý do) thì chạy tiếp từ con trỏ;
  - lần heartbeat đầu sau khi ghép nối hoặc cài bản mới: chỉ lưu `lastResumeSeq`, không coi đó là lệnh tiếp tục.

### C. CRM giao diện (`ZaloPersonalSettings.jsx`)

- Mỗi tài khoản có:
  - một dòng tiến độ, cùng nội dung với popup;
  - lý do dừng (tiếng Việt), khi có;
  - nút "Tạm dừng" hoặc "Tiếp tục".
- Chỉ admin thấy nút, theo cùng điều kiện với nút ngắt kết nối hiện có.

## Acceptance criteria

- **AC1.** Unit test core:
  - `C.minMessageId` so đúng bằng BigInt và bỏ qua giá trị không phải chuỗi số;
  - quyết định trang kế (`het-tin`, `khong-cu-hon`, chuyển con trỏ, `MAX_PAGES_PER_KIND`);
  - điều kiện "đủ 100 tin" bỏ qua chat ẩn;
  - giới hạn tốc độ chung vẫn đúng.
- **AC2.** Chromium với Zalo giả:
  - Zalo giả trả 3 trang 511 rồi 1 trang rỗng, và 2 trang 510 rồi trang không cũ hơn.
  - Tiện ích gửi đúng thứ tự: 511 (`lastId: null`), 511 (mã nhỏ nhất trang 1), … rồi 510.
  - Mỗi lần gửi cách nhau ≥ MIN_GAP thật (dùng `__testPaceScale` như test cũ chỉ cho phần ngẫu nhiên và thời gian chờ).
  - Không có hai lời gọi chồng nhau, kể cả khi đồng thời có nhóm chưa tên cần hỏi tên.
  - Kết thúc ở `done`.
- **AC3.** `GET chats` trả `messageCount >= 100` cho mọi nhóm → 511 dừng với `done` sau tối đa 1 trang, không gửi thêm.
- **AC4.** Zalo giả trả `error_code -69` → `paused` với `loi-zalo--69`. Không có lời gọi nào trong cửa sổ pacing kế tiếp. "Tiếp tục" chạy tiếp từ con trỏ đã lưu.
- **AC5.** Admin pause qua API → heartbeat kế tiếp trả `historyPauseRequested: true` → tiện ích `paused` với `admin-tam-dung` và không gửi thêm. Admin resume → tiện ích chạy tiếp.
- **AC6.** Phần nền bị dừng (đóng target service worker) giữa pha `sending` → khi thức dậy, trạng thái là `paused` với `khong-ro-ket-qua`, không gửi lại.
- **AC7.** Chat ẩn: tin của chat ẩn trong trang lịch sử không lên CRM, và mã của nó không có trong yêu cầu nào.
- **AC8.** Báo kỹ thuật có `lichSu` chỉ gồm số đếm. Không có khoá phiên, mã hay tên chat (mở rộng kiểm tra secret-marker hiện có).
- **AC9.** Backend:
  - test Testcontainers cho migration;
  - heartbeat có `history` hợp lệ được lưu, `history` sai định dạng bị từ chối 400;
  - thiết bị của kênh A không đọc hay ghi được trạng thái kênh B;
  - endpoint admin pause/resume cần đúng quyền (không quyền thì 403);
  - `messageCount` chặn ở 100;
  - resume tăng `ResumeSeq` đúng 1 và heartbeat trả số mới.
- **AC10.** Giao diện CRM: test vitest hiện dòng tiến độ và lý do dừng. Nút pause/resume gọi đúng endpoint và chỉ hiện cho admin.
- **AC11.** Toàn bộ test cũ vẫn pass: core, Chromium, backend, CrmApp vitest, lint và build.

## Các bước (mỗi bước một commit, viết test trước)

1. **Backend: bảng, migration, store, contracts.** Gồm heartbeat mở rộng, `messageCount`, endpoint admin, `GET accounts` mở rộng. Test AC9. Lệnh: `dotnet build AutomationVNI.slnx`, `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter ZaloPersonal`, rồi chạy cả bộ.
2. **CRM giao diện.** Test AC10. Lệnh: trong `CrmApp` chạy `npx vitest run`, `npm run lint`, `npx vite build`.
3. **Tiện ích core.** `minMessageId`, `nextPageDecision`, `chatsFull`, và các lý do mới trong bộ lọc lý do. Test AC1 bằng `node --test extensions/zalo/test/core.test.mjs`.
4. **Tiện ích phần nền, popup, báo kỹ thuật, heartbeat.** Thay bộ thử bằng bộ chạy lịch sử. Bỏ nút "Thử lấy tin cũ". Thêm loại trừ lẫn nhau với tên nhóm.
5. **Test Chromium.** AC2–AC8: sửa test cũ của lượt thử thành test bộ chạy lịch sử. Fake CRM có `GET chats` với `messageCount` và heartbeat có cờ pause/resume. Lệnh: `~/.local/share/automationvni-review/ext.sh <worktree>`.
6. **Gate đầy đủ.** Chạy `~/.local/share/automationvni-review/gate.sh` từ gốc worktree. Cập nhật README và spec (ghi rõ hai thay đổi so với thiết kế gốc), version 1.4.0.

## Rủi ro đã biết

- **Ngữ nghĩa `lastId` của Zalo chưa kiểm chứng.** Chưa rõ trang kế bắt đầu từ tin cũ hơn `lastId`, hay gồm cả `lastId`. Điều kiện "không cũ hơn → dừng" ngăn vòng lặp vô hạn. Tin trùng đã có CRM bỏ.
- **Chi phí lời gọi.** Mỗi loại tối đa 30 trang, nên tối đa 60 lời gọi, mất khoảng 45–60 phút do khoảng cách giữa các lần gọi.
- **Trang Zalo phải mở suốt lúc chạy.** Tải lại trang thì dừng với `khac-trang`, chờ bấm "Tiếp tục".
- **Chat không bao giờ đủ 100 tin.** Chat có ít hơn 100 tin từ trước tới nay chỉ dừng khi hết trang hoặc chạm trần 30 trang. Đây là hành vi chấp nhận được.
