# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2 (tối đa 100 tin lịch sử mỗi chat)

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0). Đây là **bản 2** của kế hoạch, viết lại theo review ZALO-141226-REVIEW-2a3a806-history-phase2-plan-r1. Bảng đối chiếu từng finding nằm ở cuối.

Thiết kế gốc đã được duyệt: `docs/superpowers/specs/2026-12-12-zalo-extension-history-fetch-design.md`. Kế hoạch này làm **bước 1** của thiết kế đó, với các thay đổi sau:

- `TARGET_PER_CHAT` = **100**, do chủ dự án chốt, và là **trần cứng**: tiện ích không đưa quá 100 tin lịch sử mỗi chat lên CRM (mục C4).
- **Bỏ bước 2** (`getrecentv2`). Lý do: thử thật cho thấy 511 trả 667 tin nhóm trong một trang.
- **Lùi mục 3 (tiến độ và nút điều khiển trên CRM) sang đợt sau.** Đợt này chỉ điều khiển trong popup và báo tiến độ qua "báo kỹ thuật". Lý do: pause/resume từ xa đòi hỏi tuần tự hoá phiên bản điều khiển (review r1, finding 6), nên tách ra cho gọn. Không cần đếm tin phía CRM (finding 9), vì tiện ích tự đếm.
- **Thêm sổ lời gọi ở CRM** (mục A). Mọi lời gọi chủ động tới Zalo phải được máy chủ cho phép trước khi gửi, nên hạn mức tính chung cho mọi máy, kể cả khi cài lại.

Lấy tên cho chat cá nhân chưa có tên **không** thuộc kế hoạch này.

## Kết quả thử thật làm nền (bản 1.3.0, 2026-12-14)

- 510 trả 3 gói, 116 tin. 511 trả 14 gói, 667 tin, đều trong cửa sổ nghe 60 giây.
- Hỏi tên nhóm (getmg-v2): 2 lần hỏi, nhận 15 tên. CRM demo có 717 tin trong 23 hội thoại.

## Giữ nguyên (invariant)

- **I1. Một nguồn hạn mức cho mọi lời gọi chủ động.**
  - "Lời gọi chủ động" là 510, 511 và getmg-v2 do tiện ích phát.
  - Trước mỗi lời gọi, phải giữ chỗ thành công ở sổ lời gọi CRM (mục A). Máy chủ là nơi quyết định khoảng cách tối thiểu, 60 lời gọi mỗi giờ và 200 mỗi ngày theo giờ Việt Nam, tính chung cho cả kênh.
  - Tiện ích thêm phần ngẫu nhiên 0–30 giây và giới hạn cục bộ như hiện nay.
  - Mỗi lúc toàn kênh chỉ một máy được gọi, mỗi máy chỉ một lời gọi đang chờ trả lời.
  - Trong trang, hook từ chối phát nếu lần phát chủ động trước, của bất kỳ loại nào, mới cách dưới 30 giây.
- **I2. Lỗi an toàn chặn mọi việc, cho tới khi người dùng xử lý.**
  - Lỗi Zalo, kết quả không rõ, không trả lời, hoặc đổi tài khoản thì đặt `activeHalt`, một trạng thái dừng chung.
  - Khi `activeHalt` đang bật, cả lịch sử lẫn hỏi tên nhóm đều không gửi gì. Chỉ nút "Tiếp tục" trong popup xoá được nó.
  - Không có thao tác nào tự thử lại.
- **I3. Khoá phiên và cookie không rời trang Zalo.** 510/511 vẫn đi qua `request-old` trên socket đã nhận khoá. Hook và cầu nối chỉ phát số đếm, mã tin (chuỗi số) và khoá chat của chat **không ẩn**.
- **I4. Chat ẩn:** nội dung, mã chat và mã tin của chat ẩn không lên CRM, không vào báo cáo, và không bao giờ được dùng làm `lastId`.
  - Chưa biết danh sách chat ẩn (`hiddenKnown` sai) thì không xin trang nào.
- **I5. Tin lịch sử đi đúng đường ghi hiện có:** hàng đợi, rồi `POST messages`.
  - CRM bỏ tin trùng theo `(SocialChannelId, ExternalMessageId)`.
  - Tin cũ hơn lúc chọn chat không tính là chưa đọc (`PageMessageIngestor.ZaloOa.cs:58`, `PersonalNewMessageGrace`).
  - Thu hồi (recall) vẫn cập nhật đúng tin như hiện nay. Đây là ngoại lệ đã có chủ ý.
- **I6. Tin mới không bị chặn hay bị bỏ.**
  - Trần 100 chỉ áp cho tin thuộc trang lịch sử **đã xác nhận là của tiện ích xin** (mục B). Mọi gói 510/511 khác, kể cả do Zalo Web tự xin, vẫn đi đường thụ động như hiện nay, không bị chặn.
  - Tin không thuộc lịch sử được gửi trước tin lịch sử.
  - Còn tin lịch sử trong hàng đợi thì không xin trang kế.
- **I7. Phạm vi đe doạ đã chốt:** trang Zalo không tấn công tiện ích. Zalo Web có thể **chạy song song** (tự xin 510/511), và kế hoạch phải xử lý điều đó.
- **I8. Phân quyền:**
  - Endpoint sổ lời gọi xác thực bằng mã thiết bị, cùng scheme với heartbeat.
  - Kênh được suy từ thiết bị đã xác thực, không nhận từ client.
  - Thiết bị bị thu hồi hoặc kênh bị ngắt thì bị từ chối như hiện nay.

## Thiết kế

### A. CRM backend: sổ lời gọi chủ động

- **Bảng mới `ZaloPersonalActiveCalls`:**
  - cột: `Id uuid` PK, `SocialChannelId uuid` FK tới kênh (cascade), `DeviceId uuid` FK tới thiết bị (cascade), `Kind varchar(16)`, `CreatedAt timestamptz`;
  - index `(SocialChannelId, CreatedAt)`;
  - thêm migration mới, không sửa migration cũ.
- **`POST api/zalo-personal/active-calls`**, xác thực bằng thiết bị (scheme `ZaloPersonalDevice`). Body: `{ kind }`, với `kind` thuộc `old-510`, `old-511`, `group-names`. Giá trị khác trả 400.
- **Xử lý trong một transaction.** Khoá hàng kênh bằng `SELECT … FOR UPDATE`, rồi kiểm tra theo thứ tự:
  1. Thiết bị phải là thiết bị chưa thu hồi **mới nhất** của kênh, theo `CreatedAt` rồi `Id`. Nếu không → 409 `{ reason: 'khong-phai-may-chinh' }`.
  2. Khoảng cách tới lời gọi gần nhất của kênh:
     - ≥ 30 giây nếu cùng thiết bị;
     - ≥ 120 giây nếu khác thiết bị, để phủ cửa sổ nghe 60 giây của máy cũ.
     - Không đạt → 409 `{ reason: 'qua-som', retryAt }`.
  3. Đã có ≥ 60 lời gọi trong 1 giờ qua → 409 `het-han-gio`, `retryAt` = lời gọi cũ nhất trong giờ + 1 giờ.
  4. Đã có ≥ 200 lời gọi từ 0 giờ hôm nay, giờ Việt Nam (UTC+7) → 409 `het-han-ngay`, `retryAt` = 0 giờ hôm sau, giờ Việt Nam.
  5. Ghi một dòng, xoá các dòng của kênh cũ hơn 48 giờ, rồi trả 200 `{ ok: true }`.
- **Thời gian** lấy từ clock/TimeProvider mà store hiện dùng, hoặc thêm `TimeProvider` theo DI nếu chưa có, để test được mốc 0 giờ Việt Nam.
- **Ngắt kênh và thu hồi:**
  - kênh bị ngắt (`IsActive = false`) hoặc thiết bị bị thu hồi thì bị từ chối ở bước xác thực;
  - dòng cũ giữ lại tới khi bị dọn sau 48 giờ, nên ghép lại ngay vẫn bị tính hạn mức.
- **Không đổi:** heartbeat, `GET`/`PUT chats` và các endpoint khác.

### B. Hook và cầu nối: xác nhận gói trả lời

- **Thông tin trang tính trên mảng gốc.**
  - Với mỗi frame có `cmd` 510 hoặc 511, hook gọi hàm core mới `C.oldPageInfo(cmd, subCmd, payload, hiddenIds, ownUid)` trên `data.msgs` (510) hoặc `data.groupMsgs` (511) **trước** khi chuẩn hoá. Đây là đúng đường dẫn mà `eventsFromSocket` đang đọc; dùng chung một hàm truy cập.
  - Hàm trả về `{ shape, total, visible, minId, minChat, badIds }`:
    - `shape: 'ok'` khi mảng tồn tại, kể cả rỗng;
    - `'thieu-mang'` khi không có mảng;
    - `'loi-zalo'` khi có `error_code` khác 0;
    - `'loi-giai-ma'` khi giải mã lỗi.
  - Mã phân trang là `msgId` của bản ghi gốc. Không dùng `content.globalMsgId`, nên bản ghi thu hồi dùng mã của chính nó.
  - Mã hợp lệ phải là **chuỗi** khớp `^\d{1,30}$`. Mã kiểu number hoặc chuỗi dài hơn 30 chữ số bị tính vào `badIds`.
  - `minId` là mã nhỏ nhất, so bằng `BigInt`, chỉ xét bản ghi hợp lệ của chat không ẩn. Kết quả giữ nguyên dạng chuỗi.
  - `minChat` là `C.chatKey` (loại chat cộng mã thread) của bản ghi đó.
  - Khoá thread tính bằng cùng hàm mà `eventsFromSocket` dùng.
  - Chưa biết danh sách ẩn (`hidden === null`) thì trả `hiddenKnown: false` và không tính `minId`.
- **Sự kiện mới, một sự kiện mỗi frame 510/511:** `{ kind: 'old-page', command, subCmd, via: 'ws'|'worker', socketSeq, info, messages }`.
  - `socketSeq` là số thứ tự của **kênh nhận frame**; frame từ Worker có `socketSeq` = 0.
  - `messages` là kết quả chuẩn hoá như hiện nay.
  - Bỏ hai sự kiện `packet` và `messages` riêng lẻ cho 510/511, để phần nền quyết định cho cả frame cùng lúc. Các lệnh khác giữ nguyên.
- **Nhận biết trang tự xin.**
  - Hook bọc `NativeWebSocket.prototype.send`, chỉ đọc 4 byte đầu: `cmd` là uint16 LE ở byte 1–2, `subCmd` ở byte 3. Với Blob thì đọc bất đồng bộ.
  - Lần gửi 510/511 **không phải** của tiện ích thì phát `{ kind: 'page-old-request', command, socketSeq }`, không kèm nội dung.
  - Lần gửi của tiện ích được đánh dấu bằng cờ đồng bộ bao quanh `keySocket.send`.
- **Chặn chung trong trang.** Hook giữ `lastActiveAt` chung cho `request-old` và `request-group-names`. Hai lần phát cách nhau dưới 30 giây thì từ chối `qua-som`.
  - Mốc được ghi ngay trước `keySocket.send` và ngay trước `fetch`.
  - Việc mã hoá getmg-v2 xảy ra trước khi ghi mốc.
- **Kết quả `request-old`** trả thêm `socketSeq` và `docId` của lần gửi (đã có), để phần nền gắn cửa sổ nghe.
- **Cầu nối** chuyển nguyên các sự kiện mới. Không thêm trường nào khác.

### C. Phần nền: bộ chạy lịch sử

**C1. Trạng thái lưu (`storage.local`).**

- `history`:
  - `{ uid, status: 'idle'|'running'|'paused'|'done', reason, pauseRequested, eligibleAt, kinds: { 511: Kind, 510: Kind }, zeroStreak, counters }`;
  - `Kind = { cursor: string|null, cursorChat: string|null, attempts, pages, done, doneReason }`;
  - `counters` là các số đếm cho báo cáo: `admitted`, `overCap`, `foreignFrames`, `pageRequests`.
- `historyRun`:
  - `{ phase: 'wait'|'reserving'|'sending'|'listen', cmd, tabId, docId, socketSeq, sentAt, attemptCursor, frames, info }`;
  - `info` gom kết quả các frame đã nhận trong cửa sổ.
- `historyCounts`: `{ [chatKey]: số tin lịch sử đã nhận, tối đa 100 }`, tối đa 3000 khoá. Khi đã đủ 3000 khoá, chat mới bị coi như đã đủ.
- `activeHalt`: `{ reason, at } | null`. Đây là trạng thái dừng chung với hỏi tên nhóm.
- `nextActiveAt`: thời điểm sớm nhất cho lời gọi chủ động kế tiếp, dùng chung cho cả hai tác vụ.
  - Được tính **một lần** khi giữ chỗ thành công: `max(now + MIN_GAP + jitter, C.nextCallAt(callLog))`.
  - Nhờ đó phần ngẫu nhiên không bị tính lại mỗi lần kiểm tra.

**C2. Một trang (511 trước, xong mới tới 510).**

Mọi bước đọc rồi ghi storage đều nằm trong `locked()`.

1. **`wait`.** Chỉ đi tiếp khi tất cả điều kiện sau đúng:
   - `activeHalt` rỗng;
   - `history.status === 'running'` và chưa có `pauseRequested`;
   - tab đúng tài khoản và `hiddenKnown`;
   - `nameRun.phase` không thuộc `reserving`, `sending`, `listen`;
   - `now >= nextActiveAt`;
   - hàng đợi không còn dòng `lane: 'history'`;
   - `cursorChat` (nếu có) không nằm trong danh sách ẩn. Nếu nằm trong đó thì `paused` với `con-tro-chat-an`.
   - Đủ điều kiện thì ghi `phase: 'reserving'`.
2. **`reserving`.** POST `active-calls` với `kind` là `old-511` hoặc `old-510`, ngoài khoá, timeout 10 giây.
   - 409 `qua-som`, `het-han-gio` hoặc `het-han-ngay` → `nextActiveAt = retryAt`, về `wait`.
   - 409 `khong-phai-may-chinh` → `paused` với `may-khac-dang-chay`.
   - Lỗi mạng hoặc 5xx → `nextActiveAt = now + 60 giây`, về `wait`. Chưa có lời gọi Zalo nào nên an toàn.
   - 401 → đi theo nhánh 401 hiện có (C6).
3. **Sau 200, trong khoá, kiểm lại toàn bộ điều kiện của bước 1.**
   - Nếu không còn đúng thì về `wait`. Chỗ đã giữ bị bỏ phí, đó là hướng an toàn.
   - Nếu còn đúng, ghi trong **cùng một lần ghi**: `callLog += now`, `nextActiveAt`, `kinds[cmd].attempts += 1`, `attemptCursor = cursor`, `phase: 'sending'`.
   - Sau đó gửi `request-old` với `expectSocketSeq` của tab hiện tại.
4. **Kết quả gửi.**
   - `da-gui` → `phase: 'listen'`, lưu `socketSeq` và `docId` của lần gửi.
   - Các lý do khác (`qua-som`, `khong-co-socket`, `khac-socket`, …) → `paused` với lý do đó. Không có `activeHalt` vì frame chưa rời trang.
5. **`listen` kéo dài cố định 60 giây** (`REPLY_WAIT_MS`). Một frame `old-page` được tính là **của lượt** khi thoả cả bốn điều kiện:
   - `via === 'ws'`;
   - cùng `tabId`, `docId` và `socketSeq` với lần gửi;
   - `command === cmd`;
   - `subCmd === 1`.
   Frame của lượt: tin của nó đi đường lịch sử, có trần (C4), và `info` được gom lại.
6. **Hết cửa sổ: chốt kết quả, cursor, trạng thái và `pauseRequested` trong một lần ghi.**
   - Không có frame nào của lượt → `activeHalt` với `khong-tra-loi`.
   - Có frame `loi-zalo` → `activeHalt` với `loi-zalo-<mã>`.
   - Có frame `thieu-mang`, `loi-giai-ma`, `badIds > 0` hoặc `hiddenKnown: false` → `paused` với `sai-cau-truc`, giữ nguyên cursor.
   - Trong cửa sổ có gói lạ (C3) → `paused` với `goi-ngoai-luot`, giữ nguyên cursor.
   - Tổng `total` bằng 0 → loại này `done`, `het-tin`.
   - Có bản ghi nhưng không có `minId` (chỉ toàn chat ẩn) → `done`, `khong-con-tro`.
   - `cursor` khác null và `minId` không nhỏ hơn `cursor` (so bằng BigInt) → `done`, `khong-cu-hon`.
   - Còn lại → `cursor = minId`, `cursorChat = minChat`, `pages += 1`. Nếu lượt này không nhận thêm tin nào dưới trần thì `zeroStreak += 1`, ngược lại đặt về 0.
   - Sau đó, nếu `zeroStreak >= 3` → `done`, `da-du`. Nếu `attempts >= MAX_ATTEMPTS_PER_KIND = 20` → `done`, `het-luot`.
   - `pauseRequested` → `paused` với `nguoi-dung-tam-dung`, sau khi đã chốt kết quả trang.
   - Cả hai loại `done` → `history.status = 'done'`.

**C3. Gói lạ: dừng phân trang, tin vẫn được nhận.**

- Khi `history.status === 'running'`, các trường hợp sau được coi là gói lạ:
  - frame `old-page` cùng loại (510/511) nhưng không thoả điều kiện "của lượt", vì đến ngoài cửa sổ, từ Worker, khác socket hoặc khác trang;
  - sự kiện `page-old-request` (trang tự xin).
- Với gói lạ:
  - tin trong frame đi **đường thụ động, không có trần**, như hiện nay;
  - đếm `foreignFrames` hoặc `pageRequests`;
  - đang ở `listen`: kết quả cửa sổ bị bỏ, kết thúc như bước 6 với `goi-ngoai-luot`;
  - đang ở `wait`: `paused` với `goi-ngoai-luot`.
- Không chạy lịch sử thì gói 510/511 đi thụ động như bản 1.3.0.
- Socket nối lại hoặc trang tải lại trong lúc `listen` thì kết quả cửa sổ bị bỏ, `paused` với `khac-socket` hoặc `khac-trang`, cursor giữ nguyên.

**C4. Trần 100 tin mỗi chat (chỉ cho tin của lượt).**

- Tin thường của một frame thuộc lượt, sau bộ lọc chat ẩn và bộ lọc hiện có, chỉ được thêm vào hàng đợi khi `historyCounts[chatKey] < 100`.
  - `historyCounts` chỉ tăng khi dòng **thật sự mới**, tức chưa có trong `queue` lẫn `seen`.
  - Dòng được thêm có `lane: 'history'`.
  - Tin vượt trần bị bỏ và đếm `overCap`.
- Tin thu hồi luôn được nhận và không tính vào trần.
- Tin nhận qua đường khác (cmd 501/521 …, hoặc 510/511 thụ động) không tính vào trần và không bị trần chặn.
- `queueRows()` xếp dòng không phải `lane: 'history'` trước, rồi tới thứ tự `sentAt` như cũ. Nhờ đó tin mới đi trước tin lịch sử trong mỗi lô (`MAX_BATCH` = 50).
- Tin đã lên CRM trước bản 1.4.0 không được đếm, nên một chat có thể có quá 100 tin cũ trên CRM. Điều này được chấp nhận.

**C5. Bắt đầu, tạm dừng, tiếp tục.**

- **Tự bắt đầu** khi tất cả điều kiện sau đúng:
  - đã ghép nối và có tab đúng tài khoản;
  - `history.status === 'idle'`;
  - `activeHalt` rỗng;
  - `now >= history.eligibleAt`.
- `eligibleAt` = thời điểm ghép nối hoặc cài/nâng cấp + 2 phút. Thiếu thì đặt khi phần nền thức dậy.
- **Popup:**
  - "Tạm dừng" khi đang chạy:
    - đang ở `wait` hoặc `reserving` → dừng ngay;
    - đang ở `listen` → đặt `pauseRequested`, chốt ở bước 6.
  - "Tiếp tục" khi `paused` hoặc khi có `activeHalt`:
    - xoá `activeHalt`;
    - đặt `running`;
    - `eligibleAt = now`;
    - đi tiếp từ cursor đã lưu (lượt mới được tính vào `attempts`).
  - "Lấy lại lịch sử" khi đã `done` → đặt lại `kinds`, `zeroStreak` và `historyCounts`. Trần lượt bắt đầu lại từ 0; hạn mức máy chủ vẫn áp dụng.
- **Hỏi tên nhóm** cũng đọc `activeHalt`:
  - kiểm tra trước dry run, sau dry run và trước khi gửi;
  - giữ chỗ `group-names` theo cùng luồng `reserving`;
  - không chạy khi lịch sử đang ở `reserving`, `sending` hoặc `listen`;
  - nút "Thử lấy tên nhóm" bị tắt khi có `activeHalt`.
  - Lỗi của tên nhóm (`loi-zalo-*`, kết quả không rõ) đặt `activeHalt`, thay cho dừng riêng như bản 1.3.0.

**C6. Bảng chuyển trạng thái.**

| Sự kiện | Xử lý |
|---|---|
| Phần nền thức dậy, `historyRun.phase = 'reserving'`, không có lượt sống trong bộ nhớ | Về `wait`, `nextActiveAt = now + 60 giây`. Chưa gọi Zalo. |
| Thức dậy ở `sending` | `activeHalt` với `khong-ro-ket-qua`. Giữ nguyên `attempts` (đã tính) và cursor. Không gửi lại. |
| Thức dậy ở `listen` | Nghe tiếp tới `sentAt + REPLY_WAIT_MS` với `info` đã lưu, rồi chốt như bước 6. Cầu nối gửi sự kiện bằng `chrome.runtime.sendMessage`, vốn đánh thức phần nền, nên gói không bị mất. Mỗi frame được gom vào `historyRun.info` ngay khi tới, trong `locked()`. Không gửi lại. |
| Nâng cấp từ 1.3.x | Nếu `probeRun.phase` là `sending` hoặc `listen` → `activeHalt` với `khong-ro-ket-qua`. Xoá `probe`/`probeRun`. `nameRun` ở `sending` → `activeHalt`. `history` = `idle`, `eligibleAt = now + 2 phút`. |
| Cài lại (storage trống) | Như máy mới. Hạn mức vẫn đúng nhờ sổ lời gọi ở máy chủ. Có thể gửi lại tới 100 tin mỗi chat; CRM bỏ tin trùng. |
| 401 | Theo nhánh hiện có. Xoá thêm `history`, `historyRun`, `historyCounts`. Giữ `activeHalt` nếu đang có. |
| Tài khoản trong tab khác `history.uid` | Không gửi. Khi ghép lại với UID mới thì `history` mới (`idle`, `eligibleAt` mới), `historyCounts` rỗng. |
| Máy khác được ghép cùng kênh | Máy cũ nhận 409 `khong-phai-may-chinh` → `paused` với `may-khac-dang-chay`. Máy mới phải cách lời gọi cuối của máy cũ ≥ 120 giây. |

**Phát hiện "không có lượt sống".**

- Khi vào `reserving`, phần nền tạo `runId` ngẫu nhiên. Mã này được ghi vào `historyRun` và vào biến module `liveRunId`, vốn chỉ nằm trong bộ nhớ.
- Khi xử lý (alarm, sự kiện, khởi động), nếu `historyRun.phase` là `reserving` hoặc `sending` mà `historyRun.runId !== liveRunId`, thì phần nền đã chết giữa hai bước đó, và áp dụng các dòng ở bảng trên. Pha `wait` và `listen` an toàn khi thức dậy.
- `nameRun` dùng cùng cơ chế. Hiện ở 3e5d232, chỉ pha `sending` được coi là chết, do pha đó không bao giờ tồn tại qua một nhịp alarm.

**C7. Báo kỹ thuật và popup.**

- `thuTinCu` được thay bằng `lichSu`, với **đúng** các khoá sau:
  - `trangThai`, `lyDo`, `dungChung` (lý do của `activeHalt` hoặc `''`);
  - `nhom` và `caNhan`, mỗi khoá là `{ soLuot, soTrang, xong, lyDoXong }`;
  - `soChatCoTin`, `soChatDu100`, `tinDaNhan`, `tinVuotMuc`, `goiNgoaiLuot`, `trangTuXin`.
- Giá trị chỉ là số, bool, hoặc chuỗi thuộc enum lý do.
- Popup có một dòng tiến độ, ví dụ: "Lịch sử: đang lấy nhóm, lượt 4/20 · 9 chat đã đủ 100 tin". Lý do dừng hiện bằng tiếng Việt.
- Phiên bản 1.4.0. README có mục ngắn mô tả hành vi và giới hạn.
- Giữ handler message `type: 'probe'`, vì nó dùng để dò tab và UID. Chỉ bỏ nút và handler `history-probe`.
- Lệnh popup mới (`history-pause`, `history-resume`, `history-restart`) chỉ nhận qua `handleOwnPage`.
- Phải sửa: hook, bridge, xử lý tab đóng, alarm, popup, báo kỹ thuật, danh sách export của core.

## Acceptance criteria

- **AC1. Core (unit test).**
  - `C.oldPageInfo` với các fixture:
    - mã dạng chuỗi lớn hơn 2^53;
    - chuỗi 31 chữ số;
    - mã kiểu number;
    - bản ghi thu hồi (dùng `msgId` của chính nó);
    - thiếu mảng;
    - frame lỗi không có `data` dạng chuỗi;
    - mảng rỗng;
    - chỉ toàn chat ẩn;
    - `hidden === null`.
  - Bảng quyết định của bước 6, mỗi nhánh một case.
  - Hàm nhận tin theo trần: đúng 100, trùng không đếm, thu hồi không đếm, quá 3000 khoá.
  - `nextActiveAt` giữ được phần ngẫu nhiên.
  - Thứ tự `queueRows`.
  - Enum lý do.
- **AC2. Chromium, luồng chính.**
  - Zalo giả trả 3 trang 511 rồi một trang rỗng, và 2 trang 510 rồi một trang không cũ hơn.
  - `lastId` lần lượt là `null`, rồi `minId` của trang trước.
  - Thời điểm phát **thực tế**, đo ở server WebSocket giả và server HTTP getmg giả, cách nhau ≥ 30 giây theo đồng hồ test.
  - Có một nhóm chưa tên đang chờ hỏi, và hai loại lời gọi không bao giờ chồng nhau.
  - CRM giả nhận đúng một lần giữ chỗ trước mỗi lần phát.
  - Kết thúc ở `done`.
- **AC3. Trần.**
  - Một trang có 150 tin của nhóm A và 2 tin của nhóm B → CRM nhận đúng 100 tin của A và 2 tin của B.
  - Tin mới (cmd 501) của A trong lúc chạy vẫn lên CRM, và đi trước tin lịch sử trong lô.
  - Tin thu hồi một tin của A, kể cả tin nằm ngoài 100, vẫn lên CRM.
  - Ba lượt liền không có tin mới dưới trần → `done` với `da-du`, đúng 3 lần phát thêm.
- **AC4. Dừng chung.**
  - 511 trả `error_code -69` → `activeHalt` với `loi-zalo--69`.
  - Qua ≥ 5 nhịp alarm, trong thời gian dài hơn 2 lần khoảng cách tối thiểu, có nhóm chưa tên đang chờ: **0** lần phát WebSocket và **0** lần phát HTTP.
  - Lỗi khi hỏi tên nhóm → lịch sử cũng không phát.
  - Bấm "Tiếp tục" → chạy tiếp từ cursor đã lưu.
- **AC5. Phần nền chết.**
  - Đóng service worker ở `reserving`, trước khi phát → không phát gì, về `wait`.
  - Đóng ngay sau khi phát → `activeHalt` với `khong-ro-ket-qua`, không gửi lại.
  - Đóng trong `listen`, sau khi đã có frame → thức dậy, chốt đúng kết quả, không gửi lại, cursor chuyển đúng.
  - Với `attempts = 19`: chết rồi "Tiếp tục" → đúng 1 lần phát, rồi `done` với `het-luot`. Không có lần phát thứ 21.
- **AC6. Gói lạ.**
  - Mỗi tình huống sau đều dẫn tới `paused` với `goi-ngoai-luot`, cursor không đổi, và tin của gói vẫn lên CRM:
    - trang tự gửi 511 trên cùng socket trong cửa sổ;
    - frame 511 đến từ Worker;
    - frame 511 đến muộn, sau cửa sổ.
  - Socket nối lại ở trang cuối → `khac-socket`, cursor không đổi.
  - Không chạy lịch sử thì gói 511 tự xin vẫn lên CRM, không có trần.
- **AC7. Chat ẩn.**
  - Tin của chat ẩn không lên CRM.
  - Có fixture trong đó bản ghi ẩn có mã nhỏ nhất: mã đó không bao giờ xuất hiện trong `lastId`.
  - `hiddenKnown` sai → 0 lần giữ chỗ.
  - `cursorChat` bị ẩn sau đó → `con-tro-chat-an`, không phát.
- **AC8. Hàng đợi.** CRM treo `POST messages` → không giữ chỗ trang kế. CRM chạy lại → lô đầu có tin mới đứng trước.
- **AC9. Riêng tư.**
  - Trường `lichSu` khớp **chính xác** danh sách khoá ở C7.
  - Secret-marker không có trong:
    - sự kiện của cầu nối;
    - dump `storage.local`;
    - báo cáo;
    - body của lời gọi giữ chỗ và heartbeat.
- **AC10. Backend, Testcontainers.**
  - Migration chạy được.
  - Hai yêu cầu song song từ hai thiết bị cùng kênh: đúng 1 lần 200.
  - Khoảng cách 30 giây cùng thiết bị và 120 giây khác thiết bị.
  - Lời gọi thứ 61 trong giờ → `het-han-gio`.
  - Mốc 200/ngày trước và sau 0 giờ Việt Nam.
  - Thiết bị cũ → `khong-phai-may-chinh`.
  - Thiết bị bị thu hồi hoặc chưa xác thực → 401.
  - `kind` sai → 400.
  - Kênh A không tính chung với kênh B.
  - Dọn dòng cũ hơn 48 giờ.
- **AC11. Nâng cấp.** Storage giả lập bản 1.3.0 với `probeRun.phase = 'sending'` → `activeHalt`, khoá `probe` bị xoá, không tự chạy.
- **AC12. Máy chủ từ chối.**
  - 409 `khong-phai-may-chinh` → không phát.
  - 409 `qua-som` kèm `retryAt` → không phát trước `retryAt`.
  - Lỗi mạng ở bước giữ chỗ → không phát.
- **AC13.** Toàn bộ test cũ vẫn pass: core, Chromium, backend, CrmApp vitest, lint và build.

## Các bước (mỗi bước một commit, viết test trước)

1. **Backend sổ lời gọi** (mục A, AC10). Lệnh:
   - `dotnet build AutomationVNI.slnx`;
   - `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter ZaloPersonal`;
   - rồi chạy cả bộ.
2. **Core:** `oldPageInfo`, quyết định bước 6, hàm nhận tin theo trần, `nextActiveAt`, enum lý do (AC1). Lệnh: `node --test extensions/zalo/test/core.test.mjs`.
3. **Hook và cầu nối** (mục B).
4. **Phần nền, popup, báo kỹ thuật** (mục C), kể cả cập nhật cho hỏi tên nhóm.
5. **Chromium** (AC2–AC9, AC11, AC12).
   - Zalo giả cần: phát frame từ Worker, phát gói muộn, mô phỏng trang tự gửi 511, nối lại socket, và ghi thời điểm nhận thực tế.
   - CRM giả cần endpoint `active-calls`.
   - Lệnh: `~/.local/share/automationvni-review/ext.sh <worktree>`.
6. **Gate đầy đủ** bằng `~/.local/share/automationvni-review/gate.sh`. Cập nhật README và spec (ghi rõ các thay đổi so với thiết kế gốc), version 1.4.0.

## Rủi ro đã biết

- **Ngữ nghĩa `lastId` chưa kiểm chứng.** Chưa rõ trang kế bắt đầu từ tin cũ hơn `lastId` hay gồm cả nó. Điều kiện `khong-cu-hon` và trần 20 lượt mỗi loại chặn vòng lặp; CRM bỏ tin trùng.
- **Chưa biết Zalo Web có tự xin 510/511 thường xuyên không.**
  - Nếu có, bộ chạy sẽ hay dừng với `goi-ngoai-luot`. Đây là hướng an toàn.
  - Số đếm `trangTuXin` và `goiNgoaiLuot` trong báo kỹ thuật cho biết điều này ở lần thử thật đầu.
- **Không có mã tương quan và không có dấu kết thúc loạt gói.**
  - zca-js chỉ đọc frame `cmd 510/511, subCmd 1`, không đối chiếu `req_id`.
  - Vì vậy kế hoạch dựa vào bốn điều: socket, cửa sổ thời gian, không có yêu cầu cạnh tranh, và việc dừng khi có gói lạ.
- **Máy chạy bản 1.3.0 không biết sổ lời gọi.**
  - Nó vẫn có thể tự hỏi tên nhóm (tối đa 20 mã, 1 lần mỗi 24 giờ mỗi nhóm) mà không giữ chỗ.
  - Hiện chỉ có một máy demo, nhánh chưa đẩy lên. Hướng dẫn trong README: cập nhật mọi máy lên 1.4.0 trước khi bật.
- **Chi phí.** Tối đa 20 lượt mỗi loại, tức 40 lời gọi. Mỗi lượt gồm 60 giây nghe cộng 30–60 giây cách quãng, nên tổng khoảng 60–80 phút. Không chạm mốc 60 lời gọi mỗi giờ.
- **Trang Zalo phải mở suốt lúc chạy.** Tải lại trang thì dừng, chờ bấm "Tiếp tục".

## Đối chiếu finding review r1

| # | Cách xử lý |
|---|---|
| 1 | Sổ lời gọi ở máy chủ (A). Chỉ thiết bị mới nhất được gọi. Khác thiết bị phải cách 120 giây. Áp dụng cho cả getmg-v2. Máy 1.3.0 ghi ở mục rủi ro. AC10, AC12. |
| 2 | Xác nhận frame theo `via`, `socketSeq`, `docId`, `cmd`, `subCmd` (B, C2.5). Nhận biết trang tự xin. Gói lạ → dừng, cursor giữ nguyên, tin vẫn nhận (C3). AC6. |
| 3 | `oldPageInfo` tính trên mảng gốc, dùng `msgId` chuỗi, so bằng BigInt, phân biệt các dạng lỗi (B). AC1. |
| 4 | `attempts` tách khỏi `pages`, ghi cùng `callLog` và `sending` trong một lần (C2.3). Chốt kết quả cùng pause (C2.6). AC5. |
| 5 | `activeHalt` chung. Kiểm tra lại sau giữ chỗ và sau dry run. Dùng chung `nextActiveAt`. Hook chặn theo thời điểm phát thật (B). AC4, AC2. |
| 6 | Bỏ điều khiển từ CRM khỏi đợt này. Pause trong popup được chốt ở cuối cửa sổ (C5). |
| 7 | Bảng chuyển trạng thái C6. Hạn mức nằm ở máy chủ nên cài lại vẫn đúng. AC11. |
| 8 | Trần cứng 100 tin cho tin của lượt (C4). Tiện ích tự đếm, không phụ thuộc `GET chats`. AC3. |
| 9 | Không còn đếm phía CRM. |
| 10 | `hiddenKnown` bắt buộc, cursor chỉ từ chat không ẩn, kiểm `cursorChat`, chặn khi hàng đợi còn tin lịch sử, tin mới đi trước (I4, I6, C4). AC7, AC8. |
| 11 | Không còn endpoint admin và giao diện CRM trong đợt này. Endpoint mới dùng scheme thiết bị (I8). |
| 12 | Giữ message `probe` dò tab, chỉ bỏ `history-probe` (C7). |
| 13 | AC4 qua nhiều nhịp alarm, AC9 dùng danh sách khoá chính xác, ước tính thời gian đã tính cửa sổ nghe, AC10 có mốc 0 giờ Việt Nam. |
