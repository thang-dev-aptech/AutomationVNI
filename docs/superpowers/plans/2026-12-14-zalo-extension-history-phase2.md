# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2 (trần 100 tin lịch sử mỗi chat)

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0). **Bản 3**, viết lại theo hai review:
- ZALO-141226-REVIEW-2a3a806-history-phase2-plan-r1;
- ZALO-141226-REVIEW-df2b670-history-phase2-plan-r2.

Bảng đối chiếu từng finding nằm ở cuối.

**Quyết định của chủ dự án (2026-12-14), sau review r2, là "an toàn tối đa":**
- giữ sổ lời gọi trên CRM, để chặn cả trường hợp hai máy dùng chung một tài khoản;
- trần cứng 100 tin;
- chấp nhận thay đổi lớn hơn ở cả CRM lẫn tiện ích.

Thiết kế gốc đã được duyệt: `docs/superpowers/specs/2026-12-12-zalo-extension-history-fetch-design.md`. Kế hoạch này làm **bước 1** của thiết kế đó, với các thay đổi sau:

- `TARGET_PER_CHAT` = **100**, là **trần cứng cho mỗi chat trong một lần cài tiện ích** (C5).
  - Bộ đếm nằm trong IndexedDB của tiện ích. Cài lại tiện ích hoặc đổi máy thì bộ đếm bắt đầu lại từ 0, nên mỗi lần cài lại thêm tối đa 100 tin mới cho mỗi chat. CRM vẫn bỏ tin trùng theo mã.
  - Cài lại là thao tác thủ công, hiếm. Quyết định này được ghi rõ trong README.
- **Bỏ bước 2** (`getrecentv2`).
- **Lùi điều khiển từ xa trên CRM** (nút pause/resume, dòng tiến độ) sang đợt sau. Đợt này điều khiển trong popup.
- **Thêm sổ lời gọi chủ động ở CRM** (mục A). Sổ này giữ cấp phép, kết quả từng lời gọi và trạng thái dừng an toàn theo kênh.

Lấy tên cho chat cá nhân chưa có tên **không** thuộc kế hoạch này.

## Kết quả thử thật làm nền (bản 1.3.0, 2026-12-14)

- 510 trả 3 gói, 116 tin. 511 trả 14 gói, 667 tin, tất cả trong cửa sổ nghe 60 giây.
- Hỏi tên nhóm: 2 lần, nhận 15 tên. CRM demo có 717 tin trong 23 hội thoại.

## Giữ nguyên (invariant)

- **I1. Một nguồn cấp phép cho mọi lời gọi chủ động** (510, 511 và getmg-v2 do tiện ích phát).
  - Mỗi lời gọi cần một **giấy phép** do CRM cấp:
    - mỗi giấy phép có `nonce` do tiện ích tạo;
    - chỉ dùng một lần;
    - có hạn phát 10 giây, và hook kiểm tra hạn ngay trước khi phát.
  - CRM quyết định thiết bị chính, khoảng cách, 60 lời gọi mỗi giờ và 200 mỗi ngày (giờ Việt Nam) cho toàn kênh.
  - Mỗi lúc chỉ có một lượt đang mở trên toàn kênh. Mỗi máy chỉ có một ô `activeRun` dùng chung cho lịch sử và tên nhóm.
  - Hook từ chối phát nếu lần phát chủ động trước, của bất kỳ loại nào, mới cách dưới 30 giây.
- **I2. Đã có thể phát mà kết quả không rõ, hoặc Zalo báo lỗi, thì dừng an toàn cho cả hai tác vụ, trên mọi máy của kênh.**
  - Trạng thái dừng nằm ở CRM (`HaltReason`), có bản sao ở `activeHalt` trong tiện ích.
  - Chỉ người dùng bấm "Tiếp tục" trong popup mới gỡ được.
  - Không có gì tự thử lại.
- **I3. Khoá phiên và cookie không rời trang Zalo.** Hook và cầu nối chỉ phát:
  - số đếm;
  - mã lỗi kiểu số nguyên;
  - mã tin dạng chuỗi số;
  - mã thread của chat **không ẩn**;
  - tin đã chuẩn hoá như hiện nay.
- **I4. Chat ẩn.**
  - Nội dung, mã chat và mã tin của chat ẩn không lên CRM, không vào báo cáo, và không bao giờ làm `lastId`.
  - Mã chat ẩn cũng không nằm trong danh sách hỏi tên.
  - Chưa biết danh sách ẩn thì không phát gì.
- **I5. Đường ghi và chưa đọc giữ nguyên.**
  - Tin lịch sử đi đúng hàng đợi và `POST messages` hiện có. CRM bỏ tin trùng theo `(SocialChannelId, ExternalMessageId)`.
  - Quy tắc chưa đọc **không đổi**: một tin được tính là mới khi `SentAt >= SelectedAt - 5 phút` và không phải tin thu hồi (`PageMessageIngestor.ZaloOa.cs:58`).
  - Hệ quả có chủ ý: tin lịch sử gửi sau lúc chọn chat (hoặc trong 5 phút trước đó) mà CRM chưa có sẽ được tính là mới, vì nhân viên chưa thấy. Tin cũ hơn mốc đó không tạo chưa đọc.
  - Tin thu hồi vẫn cập nhật tin như hiện nay.
- **I6. Tin mới không bị chặn, không bị mất.**
  - Trần chỉ áp cho tin trong **cửa sổ sạch của lượt mình xin** (C3).
  - Mọi gói 510/511 khác, và mọi lệnh khác, đi đường thụ động như bản 1.3.0.
  - Tin lịch sử không bao giờ được nhận vào khi việc đó có thể khiến `prune()` xoá tin khác.
- **I7. Phạm vi đe doạ đã chốt:** trang Zalo không tấn công tiện ích. Zalo Web có thể chạy song song, tự xin 510/511, và kế hoạch xử lý điều đó.
- **I8. Phân quyền.**
  - Endpoint mới dùng scheme thiết bị `ZaloPersonalDevice`. Kênh được suy từ thiết bị.
  - Trong transaction, sau khi khoá hàng kênh, phải xác thực lại thiết bị bằng `AuthenticateDeviceAsyncByUid`, cùng mẫu với `ReplaceChatsAsync`.
  - Thu hồi thiết bị, ngắt kênh và ghép nối đều lấy cùng khoá hàng kênh, nên tuần tự với việc cấp phép.

## Thiết kế

### A. CRM backend: sổ lời gọi chủ động

**Bảng mới** (một migration mới, không sửa migration cũ):

- `ZaloPersonalActiveCallStates`: một dòng cho mỗi kênh.
  - `SocialChannelId` là PK, đồng thời FK tới kênh (cascade).
  - `HaltReason varchar(40) null`, `HaltAt timestamptz null`, `UpdatedAt`.
- `ZaloPersonalActiveCalls`:
  - `Id uuid` PK;
  - `SocialChannelId` (FK, cascade), `DeviceId` (FK, cascade);
  - `Nonce uuid`;
  - `Kind varchar(16)`, nhận `old-510`, `old-511` hoặc `group-names`;
  - `GrantedAt`, `NotAfter`;
  - `Outcome varchar(16) null`, `ErrorCode int null`, `ResultAt null`.
  - Ràng buộc unique `(SocialChannelId, Nonce)`; index `(SocialChannelId, GrantedAt)`.

**Hằng số:**
- `TTL` = 10 giây;
- `LISTEN` = 60 giây;
- `MARGIN` = 30 giây;
- khoảng cách 30 giây nếu cùng thiết bị, 120 giây nếu khác thiết bị;
- 60 lời gọi mỗi giờ, 200 mỗi ngày (UTC+7).

**Khung chung của cả ba endpoint (scheme thiết bị):**
1. Mở transaction.
2. `SELECT "Id" FROM "SocialChannels" WHERE "Id" = {channelId} FOR UPDATE`.
3. `AuthenticateDeviceAsyncByUid(deviceId, uid)`. Trả null thì trả 401.
4. Tạo dòng `ZaloPersonalActiveCallStates` nếu chưa có.

Thời gian lấy từ `clock` (TimeProvider) của store.

**Hợp đồng JSON:** dùng cùng envelope `{ success, data }` mà controller đang dùng.
- Từ chối: HTTP 409 với `{ success: false, data: { reason, retryAfterMs?, haltReason? } }`.
- `retryAfterMs` là số nguyên ms tương đối, để tránh lệch đồng hồ.
- Nếu helper hiện có không trả được `data` khi thất bại, thì dựng object trực tiếp.

1. **`POST active-calls`**, body `{ kind, nonce }`, với `nonce` là uuid. Sai dạng thì trả 400. Sau khung chung, kiểm tra theo thứ tự:
   1. Thiết bị phải là thiết bị chưa thu hồi **mới nhất** của kênh, theo `CreatedAt` rồi `Id`. Không phải → `khong-phai-may-chinh`.
   2. `HaltReason` khác null → `dung-an-toan`, kèm `haltReason`.
   3. Gọi `L` là lời gọi gần nhất của kênh. Nếu `L.Outcome` là null:
      - `now < L.NotAfter + LISTEN + MARGIN` → `dang-co-luot`, kèm `retryAfterMs`;
      - nếu không → đặt `HaltReason = 'khong-ro-ket-qua'`, `L.Outcome = 'het-han-bao'`, rồi trả `dung-an-toan`.
   4. Khoảng cách: `now >= L.NotAfter + 30 giây` nếu cùng thiết bị, `+ 120 giây` nếu khác. Không đạt → `qua-som`.
   5. Số lời gọi của kênh trong 1 giờ qua ≥ 60 → `het-han-gio`. Từ 0 giờ Việt Nam hôm nay ≥ 200 → `het-han-ngay`.
   6. Cùng `nonce` đã có → `da-dung`.
   7. Nếu qua hết: ghi dòng mới (`GrantedAt = now`, `NotAfter = now + TTL`), xoá dòng của kênh cũ hơn 48 giờ, rồi trả 200 `{ success: true, data: { ttlMs: 10000 } }`.
2. **`POST active-calls/result`**, body `{ nonce, outcome, errorCode? }`, với `outcome` thuộc `not-sent`, `done`, `zalo-error`, `unknown`.
   - Lời gọi phải thuộc đúng thiết bị và kênh. Không thấy → 404, tiện ích coi như đã xong.
   - Cùng `outcome` gửi lại → 200 (idempotent). Khác `outcome` đã ghi → 409 `da-co-ket-qua`.
   - `zalo-error` → `HaltReason = 'loi-zalo-<errorCode>'`. `unknown` → `HaltReason = 'khong-ro-ket-qua'`.
3. **`POST active-calls/halt/clear`**, khi người dùng bấm "Tiếp tục".
   - Chỉ thiết bị chính được gọi.
   - Nếu `L.Outcome` là null mà vẫn trong `NotAfter + LISTEN + MARGIN` → 409 `dang-co-luot`.
   - Nếu không: lời gọi mở đã hết hạn được ghi `Outcome = 'nguoi-dung-xac-nhan'`, rồi `HaltReason = null` và trả 200.

**Sửa store hiện có:**
- `RevokeDeviceAsync`: mở transaction, khoá hàng kênh của thiết bị, rồi mới cập nhật.
- `PairAsync`: khi kênh đã tồn tại, khoá hàng kênh trước khi thêm thiết bị.
- `DisconnectAsync`: đã khoá, giữ nguyên.
- Dòng sổ và `HaltReason` **không** bị xoá khi ngắt kênh, nên ghép lại cùng UID (dùng lại đúng kênh) vẫn thấy trạng thái dừng và hạn mức.

### B. Hook và cầu nối

**B1. Gắn nhãn tại nguồn.** Với mỗi frame có `cmd` 510 hoặc 511, hook đọc tất cả những điều sau **trước** guard `body.data` hiện có:

- `receivedAt`: lấy lúc sự kiện `message` tới, truyền vào `enqueue`;
- `via`: `'ws'` hoặc `'worker'`;
- `socketSeq` của kênh nhận;
- `frameSeq`: bộ đếm riêng của hook cho frame 510/511, tăng dần;
- `uid = ownUid()` tại lúc nhận;
- `errorCode`: dùng `core.errorCodeOf(frame.body, null)`, nên frame lỗi không có `data` dạng chuỗi vẫn ra sự kiện.

Sự kiện phát ra là `{ kind: 'old-page', uid, frameSeq, receivedAt, command, subCmd, via, socketSeq, own, info, messages }`:

- `own`: `nonce` của lượt hook đang mở nếu frame thuộc lượt (B3), ngược lại là null.
- `info` = `C.oldPageInfo(cmd, payload, hiddenIds)`, gồm:
  - `shape`: `ok`, `thieu-mang`, `loi-zalo` hoặc `loi-giai-ma`;
  - `errorCode`, `total`, `visible`, `badIds`;
  - `threads`: tối đa 500 phần tử `[isGroup, threadId, minId]`, chỉ cho thread **không ẩn** theo danh sách của hook.
- Quy tắc tính `info`:
  - Mảng là `data.msgs` cho 510 và `data.groupMsgs` cho 511, cùng hàm truy cập với `eventsFromSocket`.
  - Mã là `msgId` gốc, phải là **chuỗi** khớp `^\d{1,30}$`. Kiểu number hoặc chuỗi dài hơn 30 chữ số tính vào `badIds`.
  - So sánh bằng BigInt, nhưng giữ nguyên dạng chuỗi.
  - Khi `hidden === null`: `threads = []`, `hiddenKnown: false`.
- Bỏ hai sự kiện `packet` và `messages` riêng lẻ cho 510/511. Các lệnh khác giữ nguyên.

**B2. Bản sao qua `JSON.parse`.**

- Một object mà trang parse có dạng 510/511 nếu `C.isOldPayload` thấy mảng `msgs` hoặc `groupMsgs` ở gốc hoặc ở `.data`.
- Với object như vậy, hook làm ba bước:
  1. chờ mọi chuỗi giải mã socket đang dở (`await Promise.all` các promise trong `chains`);
  2. bỏ những bản ghi có `msgId` nằm trong tập `recentOldIds`. Đây là tập ID đã thấy trong frame 510/511 của socket, giữ 10 phút, tối đa 20.000 mục;
  3. phát phần còn lại theo đường `page` như cũ.
- Lý do đúng thứ tự: hook gắn listener lúc khởi tạo socket, trước `onmessage` của trang, nên frame đã vào chuỗi trước khi trang kịp parse.
- Nhờ vậy dữ liệu của frame đã nhận diện chỉ có một đường nhập, còn tin thụ động độc lập vẫn đi qua.

**B3. Lượt của hook và kiểm tra trước phát.**

- Lệnh `request-old` mang: `{ id, cmd, lastId, nonce, notAfter, uid, expectSocketSeq, cursorThread }`.
- Hook từ chối theo **danh sách đóng các lý do trước phát** dưới đây. Mỗi lý do được kiểm ngay trước `keySocket.send` và trả về khi chưa gọi `send`:
  - `sai-lenh`;
  - `het-han` (`Date.now() > notAfter`);
  - `da-dung` (nonce đã dùng);
  - `khac-tai-khoan` (`uid !== ownUid()`);
  - `khong-co-socket`;
  - `khac-socket`;
  - `chua-biet-chat-an` (`hidden === null`);
  - `chat-an` (`cursorThread` nằm trong `hidden`);
  - `qua-som` (`lastActiveAt` chung, dưới 30 giây);
  - `trang-dang-xin` (trang tự gửi cùng `cmd` trong 120 giây qua);
  - `chua-yen` (có frame cùng `cmd` từ bất kỳ kênh nào trong 60 giây qua);
  - `dang-nghe` (lượt trước của hook chưa đóng).
- Gửi được thì:
  - ghi `lastActiveAt`;
  - đánh dấu nonce đã dùng;
  - mở lượt `{ nonce, cmd, socket, sentAt, contested: false, frames: [] }`;
  - trả `da-gui`.
- **Một frame thuộc lượt** khi thoả cả năm điều kiện:
  - `via === 'ws'`;
  - đúng socket;
  - `command === cmd`;
  - `subCmd === 1`;
  - `sentAt <= receivedAt <= sentAt + 60 giây`, và lượt chưa bị `contested`.
- **Nhận biết trang tự xin.**
  - Hook bọc `NativeWebSocket.prototype.send` và đọc 4 byte đầu: `cmd` là uint16 LE ở byte 1–2, `subCmd` ở byte 3. Blob thì đọc bất đồng bộ.
  - Cờ đồng bộ đánh dấu lần gửi của chính hook.
  - Trang gửi 510/511 thì:
    - ghi `lastPageRequestAt[cmd]`;
    - phát `{ kind: 'page-old-request', command }`;
    - nếu đang có lượt cùng `cmd` thì đặt `contested = true`.
- **Đóng lượt** lúc `sentAt + 60 giây`. Hook phát `{ kind: 'old-window', nonce, frameSeqs, contested, errorCodes }`, với tối đa 200 phần tử mỗi mảng. Sau đó các frame tới đều có `own = null`.
- **`request-group-names`** mang thêm `nonce`, `notAfter`, `uid`.
  - Lý do trước phát:
    - các lý do hiện có;
    - `het-han`, `da-dung`, `khac-tai-khoan`;
    - `chua-biet-chat-an`;
    - `chat-an` (một id nằm trong `hidden`);
    - `qua-som`.
  - Các lý do này được kiểm **lại** sau `await groupNamesBody(...)`, ngay trước `fetch`.
  - Ghi `lastActiveAt` ngay trước `fetch`.
  - Sau khi `fetch` đã bắt đầu, mọi kết quả khác `da-gui` là kết quả sau phát: `loi-mang`, `loi-giai-ma`, `sai-du-lieu`, `loi-zalo-*`.
- **Kết quả trả về** gồm `{ ok, reason, phase: 'truoc-phat'|'sau-phat', socketSeq, count }`. Phần nền chỉ tin `truoc-phat` khi `reason` thuộc danh sách đóng.

**B4. Cầu nối.**

- Mỗi sự kiện được chuyển kèm `uid` và `docId` **chụp lúc nhận** (không đọc lại lúc giao).
- `hookReady` sai → trả `chua-co-hook` với `phase: 'truoc-phat'`, và **không** phát lệnh.
- Đã phát lệnh mà hết 5 giây (hoặc 20 giây với tên nhóm) không có kết quả → trả `khong-ro` với `phase: 'sau-phat'`.
- `expectDocId` sai → `khac-trang`, `truoc-phat`.
- Giữ nguyên cơ chế giao lại 4 lần. Phần nền tự khử trùng theo `(docId, frameSeq)`.

### C. Phần nền

**C1. Trạng thái.**

- `storage.local`:
  - `activeRun`: `{ runId, epoch, task: 'history'|'names', phase: 'reserving'|'sending'|'listen', nonce, notAfter, cmd, tabId, docId, socketSeq, sentAt, cursorAtSend }`. Đây là **một ô dùng chung**, thay cho `probeRun` và `nameRun`.
  - `pendingReport`: danh sách `{ nonce, outcome, errorCode }` chưa gửi được lên CRM.
  - `activeHalt`: `{ reason, at } | null`.
  - `nextActiveAt`.
  - `history`: `{ uid, epoch, status: 'idle'|'running'|'paused'|'done', reason, pauseRequested, eligibleAt, kinds: { 511: Kind, 510: Kind } }`, với `Kind = { cursor, cursorThread, cursorIsGroup, attempts, pages, zeroStreak, done, doneReason }`.
  - `migratedTo`.
- IndexedDB: tăng version DB và thêm bốn store:
  - `historyStage`, khoá `[uid, nonce, docId, frameSeq]`: tin và `info` của frame thuộc lượt;
  - `historyCount`, khoá `[uid, chatKey]`;
  - `historyIds`, khoá `[uid, messageId]`;
  - `historyWindow`, khoá `[uid, nonce]`: kết quả đã chốt của một cửa sổ.
- Biến module `liveRunId` chỉ nằm trong bộ nhớ.

**C2. Một lượt chủ động.** Dùng chung cho lịch sử và tên nhóm. Mọi bước đọc rồi ghi đều nằm trong `locked()`.

0. **Trước mọi việc:**
   - chạy di trú (C7);
   - gửi lại `pendingReport` (idempotent; lỗi thì để lần sau).
   - Còn `pendingReport` thì không giữ chỗ mới.
1. **Điều kiện chung:**
   - `activeRun` là null;
   - `activeHalt` là null;
   - `now >= nextActiveAt`;
   - đã ghép nối, có tab đúng `uid`, và `hiddenKnown`.
   **Điều kiện riêng của lịch sử:**
   - `history.status === 'running'`, không có `pauseRequested`;
   - loại đang chạy có `attempts < 20`. Đủ 20 thì `done` với `het-luot`, kể cả ngay sau khi resume;
   - `cursorThread` không nằm trong tập ẩn đã hợp nhất của `uid` (so bằng `threadId`). Có thì `paused` với `con-tro-chat-an`;
   - IndexedDB `queue` không còn dòng `lane: 'history'`.
   Đủ điều kiện thì tạo `runId` và `nonce`, ghi `activeRun` ở pha `reserving` kèm `epoch = history.epoch`, rồi gán `liveRunId = runId`.
2. **Giữ chỗ** bằng `POST active-calls`, ngoài khoá. Gọi qua hàm riêng `reserveCall()`, hàm này đọc cả status lẫn `json.data` khi `success` là false. `t0 = Date.now()` được lấy trước khi gửi.
3. **Xử lý phản hồi, trong khoá.** Trước hết, nếu `activeRun?.runId !== runId`, hoặc `epoch` khác, hoặc `!sameLink` → bỏ phản hồi.
   - **200** với `ttlMs` hợp lệ (1.000–10.000):
     - kiểm **lại** toàn bộ bước 1, trừ điều kiện `activeRun` là null;
     - hỏng → `activeRun = null`, thêm `{ nonce, 'not-sent' }` vào `pendingReport`;
     - đạt → trong **một lần ghi**: `callLog += now`, `nextActiveAt = max(now + MIN_GAP + jitter (lấy một lần), C.nextCallAt(logMoi, now, 0, pace))`, `attempts += 1` (lịch sử), `cursorAtSend`, `phase: 'sending'`, `notAfter = t0 + ttlMs`.
   - **409:**
     - `qua-som`, `dang-co-luot`, `het-han-gio`, `het-han-ngay` → `nextActiveAt = now + retryAfterMs`, `activeRun = null`;
     - `khong-phai-may-chinh` → lịch sử `paused` với `may-khac-dang-chay`; tên nhóm bỏ lượt này;
     - `dung-an-toan` → `activeHalt = { reason: haltReason }`;
     - `da-dung` → `activeRun = null`.
   - **401** → nhánh 401 hiện có.
   - **Lỗi mạng, 5xx, hoặc dữ liệu sai dạng** → `nextActiveAt = now + 60 giây`, `activeRun = null`. Chưa phát nên an toàn.
4. **Gửi lệnh** tới tab (`chrome.tabs.sendMessage`) với `nonce`, `notAfter`, `uid`, `expectDocId`, `expectSocketSeq` và `cursorThread`.
5. **Kết quả gửi.**
   - `da-gui`:
     - lịch sử → `phase: 'listen'`, kèm `sentAt` và `socketSeq`;
     - tên nhóm → xử lý như 1.3.0, rồi báo `done`, hoặc `zalo-error` với `loi-zalo-*`.
   - `truoc-phat` với lý do thuộc danh sách đóng → `activeRun = null`, báo `not-sent`. Lịch sử `paused` với lý do đó; tên nhóm theo cách xử lý hiện có.
   - Mọi trường hợp khác → `activeHalt = { reason: 'khong-ro-ket-qua' }`, báo `unknown`. Gồm: `sau-phat`, `khong-ro`, `sendMessage` bị reject, ngoại lệ, và cả `loi-mang` của tên nhóm.
6. **Tạm dừng từ popup:**
   - pha `reserving` → `history.epoch += 1` và `paused`, nên phản hồi 200 cũ sẽ bị bỏ ở bước 3;
   - pha `sending` hoặc `listen` → `pauseRequested`, được chốt ở C3.

**C3. Đóng cửa sổ lịch sử.**

- Frame `old-page` có `own === activeRun.nonce` và `uid` đúng: được ghi vào `historyStage` bằng `put` (idempotent theo `frameSeq`). Tin của frame đó **chưa** vào hàng đợi.
- Frame 510/511 khác (`own` null): tin đi thụ động ngay, như 1.3.0.
  - Nếu lịch sử đang `running`, đếm `foreignFrames`. Ở pha `wait`, tạm dừng với `goi-ngoai-luot`.
  - Sự kiện `page-old-request` cũng vậy, đếm `pageRequests`.
- Cửa sổ được đóng khi đã nhận `old-window` của đúng nonce **và** `historyStage` có đủ mọi `frameSeq` mà nó liệt kê. Xử lý theo thứ tự:
  1. Có `errorCodes` → `activeHalt` với `loi-zalo-<mã>`, báo `zalo-error`. Tin đã stage được nhận **theo trần**. Cursor không đổi.
  2. `contested` → tin đã stage đi **thụ động, không trần**. Lịch sử `paused` với `goi-ngoai-luot`. Cursor không đổi. Báo `done`.
  3. Không có frame nào → `activeHalt` với `khong-tra-loi`, báo `unknown`.
  4. Có frame `thieu-mang` hoặc `loi-giai-ma`, hoặc `badIds > 0`, hoặc `hiddenKnown: false`, hoặc có bản ghi mã `>= cursor` khi cursor khác null → tin nhận theo trần, `paused` với `sai-cau-truc`, cursor không đổi, báo `done`.
  5. Trường hợp thường → nhận tin theo trần (C5), rồi tính cursor:
     - Từ `threads` của các frame, bỏ thread nằm trong tập ẩn đã hợp nhất, chọn `minId` nhỏ nhất (BigInt).
     - `total` bằng 0 → `done` với `het-tin`.
     - Có bản ghi mà không còn thread hợp lệ → `done` với `khong-con-tro`.
     - `minId >= cursor` → `done` với `khong-cu-hon`.
     - Còn lại → `cursor`, `cursorThread` và `cursorIsGroup` mới, `pages += 1`.
     - `zeroStreak` (**theo từng loại**) tăng nếu lượt này không nhận thêm tin nào dưới trần, ngược lại đặt về 0. Đạt 3 → `done` với `da-du`. `attempts >= 20` → `done` với `het-luot`.
     - Báo `done`.
- **Ghi kết quả.** Bước nhận tin, `historyWindow[nonce]` và việc xoá stage nằm trong **một transaction IndexedDB**. Sau đó mới ghi `storage.local` (cursor, trạng thái, `activeRun = null`, `pauseRequested` thành `paused`).
  - Nếu phần nền chết giữa hai bước, lần thức sau thấy `historyWindow[nonce]` thì chỉ hoàn tất phần `storage.local` từ đó, không nhận lại tin.
- Quá `sentAt + 60 giây + 90 giây` mà chưa đóng được cửa sổ (thiếu `old-window` hoặc thiếu frame) → nhận theo trần phần đã stage, `activeHalt` với `khong-ro-ket-qua`, báo `unknown`.
- Socket đổi, trang tải lại, hoặc `uid` đổi trong lúc `listen` → cũng là `khong-ro-ket-qua`.

**C4. Phần nền thức dậy** (`activeRun.runId !== liveRunId`).

| Pha | Xử lý |
|---|---|
| `reserving` | `activeRun = null`, báo `not-sent` theo nonce (404 coi như xong), `nextActiveAt = now + 60 giây`. |
| `sending` | `activeHalt` với `khong-ro-ket-qua`, báo `unknown`. `attempts` đã tính. Cursor không đổi. |
| `listen` | Đặt `liveRunId = runId` và nghe tiếp. Việc đóng cửa sổ dựa vào `old-window` và số `frameSeq` (C3), nên frame mất sẽ bị phát hiện. |

**C5. Nhận tin theo trần.** Một transaction IndexedDB phủ `queue`, `seen`, `historyStage`, `historyCount`, `historyIds`, `historyWindow`.

1. Lấy tin đã stage của nonce. Bỏ chat ẩn theo tập đã hợp nhất. Bỏ bản trùng `(messageId, type)`.
2. Nếu `queue` đang có hơn 2.000 dòng → không nhận gì, xoá stage, lịch sử `paused` với `hang-doi-day`, cursor không đổi. Cách này tránh để `prune()` (ngưỡng 5.000) xoá tin khác.
3. Tin thu hồi được `put` vào hàng đợi như đường thường, không tính vào trần.
4. Tin thường được sắp **theo `messageId` giảm dần** (BigInt), tức tin mới nhất trước. Với từng tin:
   - đã có trong `historyIds` → bỏ qua;
   - `historyCount >= 100` → đếm `overCap`;
   - còn lại → `put` vào `queue` với `lane: 'history'` (nếu chưa có trong `queue` hoặc `seen`), ghi `historyIds`, tăng `historyCount`.
5. `historyCount` tối đa 3.000 khoá cho mỗi `uid`. Chat mới khi đã đủ khoá được coi là đã đủ tin.

**C6. Hàng đợi.**

- `queueRows()` và `prune()` **giữ nguyên**.
- Chỉ đổi thứ tự trong `C.makeBatches()`: dòng không phải `lane: 'history'` trước, rồi tới thứ tự `sentAt` như cũ.
  - Ngoại lệ: các dòng cùng `messageId` luôn dùng lane của dòng lịch sử nếu có, và giữ thứ tự cũ giữa chúng. Nhờ vậy tin thu hồi không bao giờ đi trước tin gốc khác loại.
- `lane` không đi lên CRM, vì `pickMessage` đã bỏ trường này.

**C7. Di trú, chạy trước mọi runner** (một lần, ghi `migratedTo: '1.4.0'` trong cùng lần ghi):

- `probeRun.phase` là `sending` hoặc `listen` → `activeHalt` với `khong-ro-ket-qua`.
- `probe.status === 'paused'` với lý do `loi-zalo-*`, `khong-ro-ket-qua` hoặc `khong-tra-loi` → `activeHalt` với lý do đó.
- `nameRun.phase === 'sending'`, hoặc `groupNames.status === 'paused'` với lý do `loi-zalo-*`, `khong-ro-ket-qua` hoặc `loi-mang` → `activeHalt`.
- Xoá `probe`, `probeRun`, `nameRun`. `history = idle`, `eligibleAt = now + 2 phút`.
- Ở bản 1.3.0, các lời gọi chưa được ghi vào sổ CRM. Bản 1.4.0 dựa vào `callLog` cục bộ (vẫn giữ) và vào sổ CRM từ nay về sau.

**C8. Bắt đầu, tạm dừng, tiếp tục.**

- **Tự bắt đầu** khi:
  - đã ghép nối và có tab đúng tài khoản;
  - `history.status === 'idle'`;
  - không có `activeHalt`;
  - `now >= eligibleAt`.
- `eligibleAt` = lúc ghép nối hoặc lúc cài/nâng cấp + 2 phút.
- **"Tiếp tục"** (một nút):
  1. Gọi `halt/clear` nếu có `activeHalt`. Thất bại (409 `dang-co-luot` hoặc lỗi mạng) thì báo trong popup và giữ nguyên dừng.
  2. Xoá `activeHalt`.
  3. Nếu lịch sử đang `paused`: `epoch += 1`, `running`, xoá `pauseRequested`.
- Không có nút "Lấy lại lịch sử" ở đợt này.
- **Hỏi tên nhóm** đi qua C2. Nút "Thử lấy tên nhóm" bị tắt khi có `activeHalt`.
- **401** theo nhánh hiện có. Thêm: xoá `history` và `activeRun`, giữ `activeHalt`. Dữ liệu IndexedDB lịch sử được xoá cùng `queue`/`seen` như hiện nay.
- **Tài khoản đổi:** `history.uid` khác UID ghép nối mới thì đặt lại `history`. Bộ đếm IndexedDB theo `uid` nên không lẫn.

**C9. Báo kỹ thuật và popup.**

- `thuTinCu` được thay bằng `lichSu`, với **đúng** các khoá sau:
  - `trangThai`, `lyDo`, `dungChung`;
  - `nhom` và `caNhan`, mỗi khoá là `{ soLuot, soTrang, xong, lyDoXong }`;
  - `soChatCoTin`, `soChatDu100`, `tinDaNhan`, `tinVuotMuc`, `goiNgoaiLuot`, `trangTuXin`, `baoCaoCho`.
- Giá trị chỉ là số, bool, hoặc chuỗi thuộc enum.
- Popup có một dòng tiến độ, lý do bằng tiếng Việt, và các nút "Tạm dừng" / "Tiếp tục".
- Giữ handler message `type: 'probe'`, vì nó dùng để dò tab. Bỏ nút và handler `history-probe`.
- Lệnh popup mới chỉ nhận qua `handleOwnPage`.
- Phiên bản 1.4.0. README ghi:
  - hành vi;
  - trần theo lần cài;
  - **bước triển khai:** cập nhật tiện ích trên **mọi** máy đã ghép và tải lại mọi tab Zalo **trước** khi để 1.4.0 tự chạy, vì 1.3.0 không dùng sổ lời gọi.

## Acceptance criteria

- **AC1. Core (unit test).**
  - `oldPageInfo` với các fixture:
    - mã dạng chuỗi lớn hơn 2^53;
    - 31 chữ số;
    - mã kiểu number;
    - bản ghi thu hồi;
    - thiếu mảng;
    - frame lỗi không có `data` (vẫn có `errorCode`);
    - mảng rỗng;
    - chỉ toàn chat ẩn;
    - `hidden === null`.
  - `isOldPayload`.
  - Bảng quyết định của C3, mỗi nhánh một case.
  - Sắp xếp và nhận theo trần.
  - `makeBatches` với lane và với cặp cùng `messageId`.
  - `nextActiveAt` giữ được phần ngẫu nhiên.
  - Enum lý do và danh sách đóng các lý do trước phát.
- **AC2. Chromium, luồng chính.**
  - Zalo giả trả 3 trang 511 rồi một trang rỗng, và 2 trang 510 rồi một trang không cũ hơn.
  - `lastId` lần lượt là `null`, rồi `minId`.
  - Đo thời điểm phát **thực tế** ở server WebSocket giả và server HTTP getmg giả:
    - cách nhau ≥ 30 giây theo đồng hồ test;
    - có một nhóm chưa tên đang chờ, và hai loại lời gọi không bao giờ chồng nhau.
  - CRM giả: mỗi lần phát đi sau đúng một lần cấp phép, và mỗi lần cấp phép có đúng một kết quả.
  - Kết thúc ở `done`.
- **AC3. Trần.**
  - Một cửa sổ có 150 tin của nhóm A (thứ tự frame bị đảo) và 2 tin của B → CRM nhận đúng **tập** 100 mã lớn nhất của A và 2 tin của B.
  - Cùng 150 mã xuất hiện cả qua `JSON.parse` của trang → vẫn đúng tập đó.
  - Tin 501 của A trong lúc chạy vẫn lên CRM, và nằm ở lô trước tin lịch sử khi có hơn 50 dòng chờ.
  - Tin thu hồi một tin của A vẫn lên CRM.
  - Ba lượt liền không có tin mới → `done` với `da-du`, đúng 3 lần phát thêm.
  - Chết ngay sau transaction IndexedDB → không nhận lại tin, cursor được chốt đúng.
- **AC4. Dừng an toàn.** Mỗi tình huống sau phải dẫn tới **0** lần phát WebSocket và **0** lần phát HTTP qua ≥ 5 nhịp alarm, trong thời gian dài hơn 2 lần khoảng cách tối thiểu, khi có nhóm chưa tên đang chờ:
  - 511 trả `-69`;
  - tên nhóm `loi-mang` sau khi `fetch`;
  - cầu nối trả `khong-ro` sau khi hook đã phát (giả lập mất ACK);
  - socket đổi trong lúc `listen`;
  - đổi UID trong lúc `listen`.
  Bấm "Tiếp tục" → `halt/clear` → chạy tiếp từ cursor.
- **AC5. Phần nền chết và tạm dừng.**
  - Chết ở `reserving` → không phát, báo `not-sent`.
  - Chết ngay sau khi phát → `activeHalt`, không gửi lại.
  - Chết ở `listen` sau khi đã có frame → đóng cửa sổ đúng.
  - Giết phần nền **sau khi ghi lượt 20** rồi "Tiếp tục" → 0 lần phát, `done` với `het-luot`.
  - Tạm dừng rồi tiếp tục trong lúc giữ chỗ còn chờ, sau đó trả 200 cũ → 0 lần phát từ giấy phép đó.
- **AC6. Gói lạ.**
  - Mỗi tình huống sau đều dẫn tới cursor không đổi, tin của gói lên CRM (không trần), và 0 lần phát thêm cho tới khi bấm "Tiếp tục":
    - trang tự gửi 511 trong cửa sổ;
    - frame 511 từ Worker;
    - frame sau cửa sổ;
    - gói của lượt N đến trong cửa sổ N+1 với mã `>= cursor`, dùng một chat đã đủ 100.
  - Trang tự gửi 511 trong 120 giây trước khi phát → `trang-dang-xin`, không phát.
  - Có frame 511 trong 60 giây trước khi phát → `chua-yen`.
- **AC7. Chat ẩn.**
  - Có fixture trong đó bản ghi ẩn có mã nhỏ nhất: mã đó không bao giờ là `lastId`.
  - Hai tab báo danh sách ẩn khác nhau → dùng tập hợp nhất.
  - Chat bị ẩn giữa lúc cấp phép và lúc phát, kể cả trong lúc mã hoá getmg-v2 → `chat-an`, không phát.
  - `hidden === null` → 0 lần cấp phép.
- **AC8. Hàng đợi.**
  - Có hơn 50 dòng chờ → mã của tin mới thật sự tới CRM ở lô đầu.
  - `queue` hơn 2.000 dòng lúc đóng cửa sổ → `hang-doi-day`, không có dòng nào bị `prune()`.
  - CRM treo → không cấp phép trang kế.
- **AC9. Riêng tư.**
  - `lichSu` khớp **chính xác** danh sách khoá ở C9.
  - Secret-marker không có trong:
    - sự kiện của cầu nối;
    - dump `storage.local` và IndexedDB stage;
    - báo cáo;
    - body của các request tới `active-calls`.
- **AC10. Backend (Testcontainers).**
  - Migration chạy được.
  - Hai request đồng thời **từ cùng thiết bị chính** → đúng 1 lần 200.
  - Hai thiết bị: chỉ thiết bị mới nhất được cấp.
  - Khoảng cách 30 giây và 120 giây.
  - Lời gọi thứ 61 trong giờ.
  - Mốc 200/ngày trước và sau 0 giờ Việt Nam.
  - Lượt mở chưa có kết quả:
    - trong hạn → `dang-co-luot`;
    - quá hạn → `dung-an-toan` với `khong-ro-ket-qua`.
  - `result` idempotent; `zalo-error` đặt `HaltReason`.
  - `halt/clear`, và trường hợp bị từ chối khi lượt đang mở.
  - Thu hồi thiết bị **đồng thời** với cấp phép (hai transaction, thu hồi commit trước) → không cấp.
  - Ngắt kênh rồi ghép lại cùng UID → `HaltReason` vẫn còn.
  - `kind`/`nonce` sai → 400. Không xác thực → 401. `nonce` trùng → `da-dung`.
  - Dọn dòng cũ hơn 48 giờ.
- **AC11. Ingestor (test backend thật), ghi lại I5.** Với các tin:
  - một tin trước `SelectedAt - 5 phút`;
  - một tin sau `SelectedAt`;
  - một tin trùng;
  - một tin thu hồi.
  Số chưa đọc và nội dung lưu cuối cùng đúng như quy tắc hiện có.
- **AC12. Nâng cấp.** Storage giả lập bản 1.3.0, với ba trường hợp:
  - `probeRun.phase = 'sending'`;
  - `probe` dừng vì `loi-zalo--69`;
  - `groupNames` dừng vì `khong-ro-ket-qua`.
  Mỗi trường hợp → `activeHalt`, khoá cũ bị xoá, không tự chạy.
- **AC13. Từ chối qua `reserveCall()` thật** (CRM giả trả envelope 409):
  - `khong-phai-may-chinh` → không phát;
  - `qua-som` kèm `retryAfterMs` → không phát trước hạn;
  - `dung-an-toan` → `activeHalt`;
  - dữ liệu sai dạng → không phát.
- **AC14.** Toàn bộ test cũ vẫn pass: core, Chromium, backend, CrmApp vitest, lint và build.

## Các bước (mỗi bước một commit, viết test trước)

1. **Backend:** sổ lời gọi, ba endpoint, khoá trong `RevokeDeviceAsync`/`PairAsync`, test AC10 và AC11. Lệnh:
   - `dotnet build AutomationVNI.slnx`;
   - `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter ZaloPersonal`;
   - rồi chạy cả bộ.
2. **Core:** `oldPageInfo`, `isOldPayload`, bảng quyết định C3, nhận tin theo trần, `makeBatches`, `nextActiveAt`, các enum (AC1). Lệnh: `node --test extensions/zalo/test/core.test.mjs`.
3. **Hook và cầu nối** (B1–B4).
4. **Phần nền:**
   - ô `activeRun` dùng chung, và chuyển tên nhóm sang dùng nó;
   - `reserveCall()`, `pendingReport`;
   - các store IndexedDB, đóng cửa sổ, di trú (C1–C8).
5. **Popup và báo kỹ thuật** (C9), README.
6. **Chromium** (AC2–AC9, AC12, AC13).
   - Zalo giả cần:
     - phát frame từ Worker và gói muộn;
     - mô phỏng trang tự gửi;
     - nối lại socket;
     - bản sao qua `JSON.parse`;
     - ghi thời điểm nhận thực tế.
   - CRM giả cần ba endpoint `active-calls` với envelope thật.
   - Lệnh: `~/.local/share/automationvni-review/ext.sh <worktree>`.
7. **Gate đầy đủ** bằng `~/.local/share/automationvni-review/gate.sh`. Cập nhật spec, ghi rõ các thay đổi so với thiết kế gốc. Version 1.4.0.

## Rủi ro đã biết

- **Không có mã tương quan.**
  - zca-js chỉ đọc frame `510/511 subCmd 1`, không đối chiếu `req_id`, và không có dấu kết thúc loạt gói.
  - Cách phân biệt của kế hoạch:
    - socket và thời gian;
    - 60 giây im lặng trước khi phát (`chua-yen`);
    - 120 giây không có yêu cầu của trang (`trang-dang-xin`);
    - phát hiện trang tự gửi trong lúc nghe;
    - mã `>= cursor`.
  - **Phần còn sót:** một gói của lượt cũ đến sau hơn 60 giây im lặng trên cùng socket, mà mọi mã của nó đều nhỏ hơn cursor. Gói đó sẽ bị tính vào lượt mới.
    - Không gây khoảng trống tin: cursor là giá trị nhỏ nhất trên hợp của hai lượt.
    - Không vượt hạn mức: mọi lần phát vẫn qua giấy phép CRM.
    - Hậu quả xấu nhất là bỏ lỡ một tín hiệu "không trả lời", nên phát thêm tối đa một trang trong giới hạn 20 lượt.
- **Ngữ nghĩa `lastId` chưa kiểm chứng.** Điều kiện `khong-cu-hon`, giới hạn 20 lượt, và việc CRM bỏ tin trùng chặn được vòng lặp.
- **Chưa biết Zalo Web có tự xin 510/511 thường xuyên không.** Nếu có, bộ chạy sẽ hay dừng. Số đếm `trangTuXin` cho biết điều này ở lần thử thật đầu.
- **Máy 1.3.0 không dùng sổ lời gọi.** README ghi rõ bước cập nhật mọi máy và tải lại tab trước khi bật. Hiện chỉ có một máy demo.
- **Chi phí.** Tối đa 40 lời gọi lịch sử, khoảng 60–90 phút. Một lượt chiếm khoảng 60 giây nghe, 60 giây im lặng bắt buộc, và khoảng cách cấp phép, nhưng các khoảng này trùng nhau một phần.
- **CRM không tới được** → không có lời gọi chủ động nào. Đây là hướng an toàn. Tin thụ động vẫn được xếp hàng như cũ.

## Đối chiếu finding

| Review | # | Cách xử lý |
|---|---|---|
| r1 | 1 | Giấy phép CRM theo kênh. Chỉ thiết bị chính được cấp. Khác thiết bị phải cách 120 giây. Áp dụng cho cả getmg-v2 (A, AC10). |
| r1 | 2 | Hook xác định lượt tại nguồn, kiểm `chua-yen` và `trang-dang-xin`, phát hiện trang tự gửi, gói lạ thì dừng (B3, C3, AC6). |
| r1 | 3 | `oldPageInfo` tính trên mảng gốc, mã là chuỗi, so bằng BigInt, phân biệt các dạng lỗi (B1, AC1). |
| r1 | 4 | `attempts` ghi cùng `sending`. Trần được kiểm ở bước 1 và bước 3 (C2, AC5). |
| r1 | 5 | `activeHalt` có ở CRM và cục bộ, một ô `activeRun`, hook chặn theo thời điểm phát thật (I2, B3, C2, AC4). |
| r1 | 6 | Lùi điều khiển từ xa. `epoch` vô hiệu hoá lượt cũ (C2.6). |
| r1 | 7 | Di trú C7, bảng thức dậy C4, trạng thái dừng giữ ở CRM qua lần ghép lại (A). |
| r1 | 8 | Trần cứng theo lần cài, tự đếm trong IndexedDB (C5). |
| r1 | 9–11 | Không còn đếm phía CRM hay endpoint admin. Endpoint mới xác thực lại trong khoá (I8). |
| r1 | 12–13 | Giữ message `probe`. AC chi tiết hơn. |
| r2 | 1 | Hook đóng lượt bằng `old-window`, kiểm `chua-yen`/`trang-dang-xin`, trần áp **lúc đóng** cửa sổ nên gói tranh chấp đi thụ động không trần. Phần còn sót và hậu quả ghi ở mục rủi ro. AC6. |
| r2 | 2 | Nhãn `uid`, `docId`, `frameSeq` và `receivedAt` gắn tại nguồn. Khử trùng theo `frameSeq`. Thiếu frame thì `khong-ro-ket-qua`. Bản sao `JSON.parse` chỉ có một đường nhập. `errorCode` được đọc trước guard (B1, B2, B4, C3). |
| r2 | 3 | Giấy phép có nonce dùng một lần và hạn phát kiểm trong hook. Lượt mở và trạng thái dừng lưu ở CRM. `halt/clear` (A, B3). |
| r2 | 4 | Danh sách đóng các lý do trước phát, mọi kết quả khác thì `activeHalt`, di trú lý do dừng của 1.3 (B3, C2.5, C7, AC4, AC12). |
| r2 | 5 | Kiểm `attempts` ở bước 1 và 3, `runId`/`epoch`/`sameLink` cho mọi callback, pause ở từng pha (C2, AC5). |
| r2 | 6 | So bằng `threadId` với tập hợp nhất, hook kiểm lại ngay trước `send`/`fetch` (kể cả sau khi mã hoá), lệnh gắn với `uid`/`docId`/`socketSeq` (B3, C2, AC7). |
| r2 | 7 | Bộ đếm, ID và hàng đợi cùng một transaction IndexedDB. Trần theo lần cài. Chọn 100 mã lớn nhất. `historyWindow` chống nhận lại (C5, AC3). |
| r2 | 8 | Giữ nguyên `queueRows`/`prune`, ưu tiên ở `makeBatches`, giữ nhóm cùng `messageId`, ngưỡng 2.000 (C6, AC8). |
| r2 | 9 | Khoá kênh rồi xác thực lại. Thu hồi và ghép nối lấy cùng khoá. Envelope 409 rõ ràng, có parser riêng `reserveCall()` (A, AC10, AC13). |
| r2 | 10 | I5 viết lại theo quy tắc thật và hệ quả có chủ ý. AC11 test backend thật. |
| r2 | không chặn | `zeroStreak` theo từng loại; `nextCallAt` gọi đủ tham số. |
