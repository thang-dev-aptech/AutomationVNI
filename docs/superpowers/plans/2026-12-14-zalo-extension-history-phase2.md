# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2: hỏi từng nhóm, tối đa 100 tin mỗi nhóm

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0). **Bản 4.** Bảng đối chiếu với các review r1, r2, r3 nằm ở cuối.

## Quyết định của chủ dự án

- **100 tin mỗi chat.**
- **"An toàn tối đa"**, chọn sau review r2:
  - sổ lời gọi và trạng thái dừng an toàn nằm ở CRM;
  - trần cứng;
  - chấp nhận thay đổi lớn.
- **"Đổi sang hỏi từng nhóm"**, chọn sau review r3:
  - lấy lịch sử nhóm bằng API HTTP mà Zalo Web dùng cho từng nhóm, tức `getrecentv2`/`getoldv2` của dịch vụ `group_cloud_message`, như `getCloudMessage` của zca-js (bản ngày 2026-11-27, được nhúng);
  - mỗi lần hỏi đúng một nhóm, tối đa 50 tin;
  - câu trả lời gắn đúng với câu hỏi, có sẵn con trỏ `lastMsgId` và cờ `hasMore`.
  - **Chat cá nhân giữ số tin đã có**: 510 của bản 1.3.0 đã lấy 116 tin. Zalo không có API tương tự cho chat cá nhân.
  - Tiện ích **không còn chủ động gửi 510/511**. Nút "Thử lấy tin cũ" và lệnh `request-old` bị bỏ.

Lý do đổi hướng: 510/511 trả tin trộn mọi chat, không có mã tương quan và không có dấu kết thúc. Ba vòng review cho thấy việc tự tiến con trỏ trên 510/511 không chứng minh được là an toàn.

Thiết kế gốc: `docs/superpowers/specs/2026-12-12-zalo-extension-history-fetch-design.md`. Kế hoạch này thay **bước 1** (phân trang 510/511) bằng **bước 2** (lấy lịch sử theo nhóm qua HTTP) của thiết kế đó, với trần 100 tin. Điều khiển từ xa trên CRM lùi sang đợt sau.

## Giữ nguyên (invariant)

- **I1. Mọi lời gọi chủ động cần giấy phép CRM** (mục A). Có hai loại lời gọi chủ động: `group-history` (getrecentv2/getoldv2) và `group-names` (getmg-v2).
  - Giấy phép có `nonce` do tiện ích tạo, chỉ dùng một lần, và có hạn phát.
  - Hạn phát được hook kiểm ngay trước `fetch` bằng **cả** đồng hồ đơn điệu lẫn đồng hồ tường.
  - CRM quyết định thiết bị chính, khoảng cách, 60 lời gọi mỗi giờ và 200 mỗi ngày (giờ Việt Nam). Các mốc này được tính bảo thủ trên toàn khoảng có thể phát.
  - Mỗi lúc chỉ có một lượt mở trên toàn kênh, và chỉ một ô `activeRun` trên máy.
  - Hook không phát hai lời gọi chủ động cách nhau dưới 30 giây.
- **I2. Đã có thể phát mà không rõ kết quả, hoặc Zalo báo lỗi, thì dừng an toàn mọi lời gọi chủ động trên toàn kênh.**
  - Trạng thái dừng nằm ở CRM (`HaltReason`, `HaltSeq`), có bản sao `activeHalt` trong tiện ích.
  - Chỉ nút "Tiếp tục" trong popup gỡ được, và chỉ gỡ đúng lần dừng mà người dùng đã thấy.
- **I3. Khoá phiên, cookie và `imei` không rời trang Zalo.**
  - Hook chỉ trả về: số đếm, mã lỗi kiểu số nguyên, con trỏ dạng chuỗi số, cờ, và tin đã chuẩn hoá của đúng nhóm được hỏi.
- **I4. Chat ẩn.**
  - Không hỏi lịch sử hay tên của nhóm ẩn. Tin của chat ẩn không lên CRM.
  - Chưa biết danh sách ẩn thì không phát.
  - Chỉ phát khi có **đúng một** tab Zalo của UID đó, để danh sách ẩn mà hook kiểm ngay trước phát là danh sách duy nhất.
- **I5. Đường ghi và chưa đọc giữ nguyên.**
  - Tin đi hàng đợi và `POST messages` hiện có. CRM bỏ tin trùng theo `(SocialChannelId, ExternalMessageId)`.
  - Quy tắc chưa đọc không đổi: tin được tính là mới khi `SentAt >= SelectedAt - 5 phút` và không phải tin thu hồi (`PageMessageIngestor.ZaloOa.cs:58`). Tin lịch sử gửi sau mốc đó mà CRM chưa có sẽ được tính là mới, đúng ý.
- **I6. Tin mới không bị chặn, không bị mất.**
  - Đường thụ động (socket, `JSON.parse`, Worker) giữ nguyên như 1.3.0, kể cả khi Zalo Web tự gọi getrecentv2 lúc người dùng mở nhóm.
  - Lịch sử chỉ nhận vào hàng đợi khi tổng số dòng sau khi nhận ≤ 2.000. Nhờ vậy `prune()` (ngưỡng 5.000) không bao giờ vì lịch sử mà xoá tin khác.
  - Không xin nhóm kế khi hàng đợi còn dòng lịch sử.
- **I7. Phạm vi đe doạ đã chốt:** trang Zalo không tấn công tiện ích.
- **I8. Phân quyền.**
  - Endpoint mới dùng scheme thiết bị. Kênh được suy từ thiết bị.
  - Trong transaction, sau khi khoá hàng kênh, phải xác thực lại bằng `AuthenticateDeviceAsyncByUid`, như `ReplaceChatsAsync`.
  - Thu hồi, ngắt kênh và ghép nối lấy cùng khoá hàng kênh.

## Thiết kế

### A. CRM backend: sổ lời gọi chủ động

**Bảng** (một migration mới):

- `ZaloPersonalActiveCallStates`: một dòng mỗi kênh.
  - `SocialChannelId` là PK, đồng thời FK (cascade).
  - `HaltReason varchar(40) null`, `HaltSeq int not null default 0`, `HaltAt`, `UpdatedAt`.
- `ZaloPersonalActiveCalls`:
  - `Id`, `SocialChannelId` (FK, cascade), `DeviceId` (FK, cascade), `Nonce uuid`;
  - `Kind varchar(16)`, nhận `group-history`, `group-names` hoặc `legacy`;
  - `GrantedAt`, `NotAfter`;
  - `Outcome varchar(16) null`, nhận `not-sent`, `done`, `zalo-error`, `unknown`, `expired`, `user-cleared` hoặc `legacy`;
  - `ErrorCode int null`, `ResultAt`.
  - Unique `(SocialChannelId, Nonce)`; index `(SocialChannelId, GrantedAt)`.
- `ZaloPersonalLegacyImports`: `DeviceId` là PK, kèm `ImportedAt`.

**Hằng số:**
- `TTL` = 10 giây;
- `SLACK` = 5 giây, để phủ thời gian truyền lệnh tới trang;
- `REPLY` = 30 giây (bằng timeout của hook cộng cầu nối);
- `MARGIN` = 30 giây;
- khoảng cách 30 giây nếu cùng thiết bị, 120 giây nếu khác thiết bị.

Lời gọi `X` được coi là **có thể phát** trong khoảng `[X.GrantedAt, X.NotAfter + SLACK]`.

**Khung chung:**
1. Mở transaction.
2. `SELECT … FOR UPDATE` hàng kênh.
3. `AuthenticateDeviceAsyncByUid`. Trả null thì 401.
4. Tạo dòng state nếu chưa có.

Thời gian lấy từ `clock`. Envelope: 200 `{ success: true, data }`; 409 `{ success: false, data: { reason, retryAfterMs?, haltReason?, haltSeq? } }`, với `retryAfterMs` là số nguyên ms tương đối.

1. **`POST active-calls`**, body `{ kind: 'group-history'|'group-names', nonce: uuid }`. Kiểm tra theo thứ tự:
   1. Không phải thiết bị chưa thu hồi mới nhất (theo `CreatedAt` rồi `Id`) → `khong-phai-may-chinh`.
   2. `HaltReason` khác null → `dung-an-toan`, kèm `haltReason` và `haltSeq`.
   3. Gọi `L` là lời gọi gần nhất có `Kind != 'legacy'` và `Outcome` null:
      - `now < L.NotAfter + SLACK + REPLY + MARGIN` → `dang-co-luot`;
      - nếu không → `L.Outcome = 'expired'`, rồi **đặt dừng** `khong-ro-ket-qua` (xem dưới) và trả `dung-an-toan`.
   4. Gọi `P` là lời gọi gần nhất. Cần `now >= P.NotAfter + SLACK + 30 giây` nếu cùng thiết bị, hoặc `+ 120 giây` nếu khác. Không đạt → `qua-som`.
   5. **Giờ**, bảo thủ: đếm các lời gọi có `NotAfter + SLACK > now + TTL - 1 giờ`. Nếu ≥ 60 → `het-han-gio`.
   6. **Ngày:**
      - nếu `now + TTL + SLACK` vượt 0 giờ Việt Nam kế tiếp → `qua-som` tới 0 giờ + 1 giây;
      - đếm các lời gọi có `NotAfter + SLACK >= 0 giờ Việt Nam hôm nay`. Nếu ≥ 200 → `het-han-ngay`.
   7. `nonce` đã có → `da-dung`.
   8. Ghi dòng mới, dọn các dòng cũ hơn 48 giờ, trả 200 `{ ttlMs: 10000 }`.
2. **`POST active-calls/result`**, body `{ nonce, outcome: 'not-sent'|'done'|'zalo-error'|'unknown', errorCode? }`.
   - Lời gọi phải thuộc đúng thiết bị và kênh. Không thấy → 404.
   - Cùng `outcome` gửi lại → 200. Khác `outcome` đã ghi (kể cả `expired`) → 409 `da-co-ket-qua`.
   - `zalo-error` → đặt dừng `loi-zalo-<errorCode>`. `unknown` → đặt dừng `khong-ro-ket-qua`.
3. **`POST active-calls/halt`**, body `{ reason }`, với `reason` thuộc enum di trú (C7).
   - Đặt dừng khi `HaltReason` đang null. Nếu đã có thì giữ nguyên.
   - Trả `{ haltSeq }`.
4. **`POST active-calls/halt/clear`**, body `{ haltSeq }`. Chỉ thiết bị chính được gọi.
   - `haltSeq` khác hiện tại → 409 `dung-moi`, kèm `haltReason` và `haltSeq`.
   - Có lượt mở còn trong `NotAfter + SLACK + REPLY + MARGIN` → 409 `dang-co-luot`.
   - Nếu không: lượt mở đã hết hạn được ghi `user-cleared`, `HaltReason = null`, trả 200.
5. **`POST active-calls/legacy`**, body `{ times: [epochMs] }`, tối đa 250 phần tử. Đây là `callLog` của bản 1.3.
   - Thiết bị đã import (theo `ZaloPersonalLegacyImports`) → 200, không làm gì.
   - Nếu chưa:
     - ghi các mốc trong 25 giờ qua và không ở tương lai thành dòng `Kind = 'legacy'`, `Outcome = 'legacy'`, `GrantedAt = NotAfter = mốc`;
     - ghi `ZaloPersonalLegacyImports`;
     - trả 200.
   - Các dòng này được tính vào giờ, ngày và khoảng cách.

**Đặt dừng:** `HaltReason = reason`, `HaltSeq += 1`, `HaltAt = now`.

**Sửa store hiện có:**
- `RevokeDeviceAsync`: mở transaction, khoá hàng kênh của thiết bị, rồi cập nhật.
- `PairAsync`: với kênh đã có, khoá hàng kênh **trước khi** đọc hoặc kích hoạt lại (reload kênh sau khoá).
- Ngắt kênh **không** xoá sổ hay state, nên ghép lại cùng UID (dùng lại đúng kênh) vẫn thấy dừng và hạn mức.

### B. Hook và cầu nối

**B1. Dữ liệu cần trong trang.** Chỉ nằm trong bộ nhớ trang, không bao giờ được phát ra.

- `groupKey` (zpw_enk) và `groupMap` đã có.
- Thêm:
  - `cloudBase = C.cloudBase(groupMap)`: lấy `group_cloud_message[0]`, cùng quy tắc `groupHostOk` (https, zalo.me hoặc *.zalo.me);
  - `imei`: đọc tham số `imei` của URL `getLoginInfo` trong `performance.getEntriesByType('resource')`, giống cách `versionOf` đang làm.
- Báo kỹ thuật chỉ có hai cờ `coImei` và `coDiaChiLichSu`, lấy qua dry run.
- **Danh sách ẩn gắn với UID:** khi `loginUid` đổi, hook đặt `hidden = null` cho tới khi nhận danh sách mới.

**B2. Lệnh `request-group-history`:** `{ id, nonce, uid, groupId, cursor, isOld, ttlRemainingMs, wallNotAfter, dryRun }`.

- **Hạn phát:**
  - lúc nhận lệnh, hook đặt `monoDeadline = performance.now() + ttlRemainingMs`;
  - hết hạn khi `performance.now() > monoDeadline` **hoặc** `Date.now() > wallNotAfter`.
- **Danh sách đóng các lý do trước phát** (trả `phase: 'truoc-phat'`). Mỗi lý do được kiểm **hai lần**: lúc nhận lệnh, và sau khi mã hoá xong, ngay trước `fetch`.
  - `sai-lenh`:
    - `groupId` không khớp `validGroupId`;
    - `cursor` không phải `null` và cũng không phải chuỗi khớp `^\d{1,30}$`;
    - `isOld` không thuộc `0` hoặc `1`.
  - `het-han`;
  - `da-dung`;
  - `khac-tai-khoan` (`uid !== ownUid()`);
  - `chua-biet-chat-an`;
  - `chat-an` (`groupId` nằm trong `hidden`);
  - `qua-som` (`lastActiveAt` chung, dưới 30 giây);
  - `khong-co-khoa`, `khong-co-dia-chi`, `khong-co-imei`, `khong-ro-phien-ban`;
  - `dang-chay` (một lời gọi khác của hook đang chạy);
  - `san-sang`: dry run, không phát.
- **Phát.**
  - Ghi `lastActiveAt`, đánh dấu nonce đã dùng.
  - `GET ${cloudBase}/api/cm/${isOld ? 'getoldv2' : 'getrecentv2'}?zpw_ver&zpw_type&params=<AES>&nretry=0`, gọi bằng `nativeFetch`, `credentials: 'include'`, timeout 15 giây.
  - `params` = `{ groupId, globalMsgId: cursor ?? '0', count: 50, msgIds: [], imei, src: cursor ? 3 : 1 }`, theo đúng zca-js.
- **Kết quả sau phát** (`phase: 'sau-phat'`), đọc bằng `C.readCloudPage(key, responseText)`:
  - HTTP không ok, lỗi mạng hoặc timeout → `loi-mang`.
  - `error_code` ngoài khác 0 → `loi-zalo`, kèm `errorCode`.
  - Giải mã hoặc parse hỏng → `loi-giai-ma`.
  - Payload có `error` khác 0 → `loi-zalo`, kèm `errorCode = error`.
  - Kiểm cấu trúc, sai thì `sai-du-lieu`:
    - payload không có mảng `groupMsgs`;
    - hoặc có hơn 50 phần tử;
    - hoặc có bản ghi mà nhóm (`idTo`) khác `groupId`.
  - Đạt → `da-gui`, trả về:
    - `messages`: tin đã chuẩn hoá bằng `eventsFromPayload({ groupMsgs }, ownUid())`;
    - `next`: `lastMsgId` **chỉ khi** trong văn bản JSON gốc nó là **chuỗi** khớp `^\d{1,30}$`, ngược lại là `null`. Dùng `C.rawStringField(text, 'lastMsgId')`, một bộ quét token JSON nhỏ, không dùng regex trên toàn văn bản;
    - các cờ `hasMore`, `isOld`, `isFiltered`, mỗi cờ là `0` hoặc `1`;
    - `count`.
  - Response của hook dùng `nativeParse`, không đi qua proxy `JSON.parse`, nên không sinh bản sao thụ động.
- **`request-group-names`** dùng cùng khung: `nonce`, hạn phát hai đồng hồ, kiểm hai lần, cùng danh sách `truoc-phat` (thay `chat-an` bằng "một id nằm trong `hidden`"), và cùng cách phân loại `sau-phat`.

**B3. Cầu nối.**

- Chuyển lệnh và kết quả: `{ ok, reason, phase, errorCode, count, messages, next, hasMore, isOld, isFiltered }`.
  - Giới hạn: `messages` tối đa 50; `reason` theo enum.
- `hookReady` sai → `chua-co-hook` với `truoc-phat`, và không phát lệnh.
- Đã phát lệnh mà quá 20 giây không có kết quả → `khong-ro` với `sau-phat`.
- **Bỏ** lệnh `request-old` ở cả hook, cầu nối và phần nền.

### C. Phần nền

**C1. Trạng thái.**

- `storage.local`:
  - `activeRun`: `{ runId, task, phase: 'reserving'|'sending', cancelled, nonce, groupId, t0Wall, t0Mono, ttlMs }`. Đây là **một ô dùng chung**, thay cho `probeRun` và `nameRun`.
  - `pendingReports`: danh sách `{ nonce, outcome, errorCode }`.
  - `pendingHalt`: lý do di trú chưa báo được.
  - `activeHalt`: `{ reason, haltSeq } | null`.
  - `nextActiveAt`.
  - `history`: `{ uid, status: 'idle'|'running'|'paused'|'done', reason, eligibleAt }`.
  - `migratedTo`.
- IndexedDB (tăng version):
  - `historyGroups`, khoá `[uid, groupId]`: `{ calls, cursor, isOld, done, doneReason }`;
  - `historyCount`, khoá `[uid, groupId]`;
  - `historyIds`, khoá `[uid, messageId]`;
  - `historyDone`, khoá `[uid, nonce]`.
  - **Bốn store này không bị xoá** khi 401, ngắt kênh, ghép nối hay nâng cấp. Chúng chỉ mất khi gỡ cài đặt tiện ích. Nhờ vậy trần 100 đúng cho **một lần cài**, kể cả khi ghép lại.
  - Hai store `queue` và `seen` vẫn được xoá như hiện nay.
- `liveRunId` chỉ nằm trong bộ nhớ.

**C2. Chọn nhóm kế.**

- Nhóm phải thoả đủ các điều kiện sau:
  - nằm trong `sendableKeys(state)` (đã chọn và CRM đã xác nhận);
  - không ẩn theo tập đã hợp nhất của UID;
  - `historyGroups` chưa `done`;
  - `historyCount < 100`;
  - `calls < 2`.
- Thứ tự theo `threadId` tăng dần.
- Lịch sử **không** gọi `includeChats` và không học thêm chat, nên mọi tin nhận về thuộc nhóm đã được chọn.

**C3. Một lượt chủ động** (`group-history` hoặc `group-names`). Mọi bước đọc rồi ghi đều nằm trong `locked()`.

0. **Trước mọi việc:**
   - di trú (C7);
   - gửi lại `pendingHalt` và `pendingReports` (idempotent; 404 hoặc `da-co-ket-qua` thì bỏ khỏi danh sách).
   - Còn mục chờ thì không giữ chỗ mới.
1. **Điều kiện chung:**
   - `activeRun` là null;
   - `activeHalt` là null;
   - `now >= max(nextActiveAt, C.nextCallAt(callLog, now, 0, pace))`;
   - đã ghép nối;
   - có **đúng một** tab Zalo của UID, và `hiddenKnown`.
   **Điều kiện riêng của lịch sử:**
   - `history.status === 'running'`;
   - có nhóm kế (C2), nếu không còn nhóm nào thì `done`;
   - `queue` không còn dòng `lane: 'history'`.
   Đủ điều kiện thì ghi `activeRun` ở pha `reserving` và đặt `liveRunId`.
2. **Giữ chỗ.** `t0Wall = Date.now()` và `t0Mono = performance.now()` được lấy trước khi gửi. Gọi `reserveCall()`, ngoài khoá; hàm này đọc status và `json.data` cả khi `success` là false.
3. **Phản hồi.** Xử lý trong khoá, theo bảng C4.
4. **Đạt (200 hợp lệ và kiểm lại bước 1 đạt):**
   1. Transaction IndexedDB: `historyGroups.calls += 1`.
   2. Ghi `storage.local`: `callLog += now`, `nextActiveAt` (jitter lấy một lần), `phase: 'sending'`.
   3. Gửi lệnh với `ttlRemainingMs = ttlMs - (performance.now() - t0Mono) - 1000` và `wallNotAfter = t0Wall + ttlMs`. Nếu `ttlRemainingMs <= 0` thì không gửi, xử lý như `het-han`.
5. **Kết quả, cùng một bảng cho cả hai tác vụ:**

| Kết quả | Báo CRM | Xử lý |
|---|---|---|
| `truoc-phat` với lý do thuộc danh sách đóng | `not-sent` | Lịch sử `paused` với lý do đó, trừ `qua-som`/`dang-chay`, hai lý do này chỉ đặt `nextActiveAt = now + 60 giây`. Tên nhóm như 1.3.0. |
| `sau-phat` + `da-gui` | `done` | Lịch sử: nhận tin (C5). Tên nhóm: như 1.3.0. |
| `sau-phat` + `loi-zalo` | `zalo-error` (kèm mã) | `activeHalt` với `loi-zalo-<mã>`. |
| Mọi trường hợp khác: `sau-phat` khác ở trên, `khong-ro`, `sendMessage` reject, ngoại lệ, kết quả sai dạng | `unknown` | `activeHalt` với `khong-ro-ket-qua`. |

   Trong **một lần ghi** `storage.local`: `activeRun = null`, đẩy báo cáo vào `pendingReports`, và `activeHalt` nếu có. Sau đó mới gửi báo cáo.
   - `activeHalt.haltSeq` được lấy từ phản hồi của `result`, hoặc từ 409 `dung-an-toan` kế tiếp.

**C4. Phản hồi giữ chỗ.** Mọi nhánh đều kiểm trước: `activeRun?.runId === runId` và `sameLink`. Không khớp thì bỏ phản hồi, và nếu là 200 thì đẩy `not-sent` của nonce vào `pendingReports`.

| Phản hồi | `cancelled` | Xử lý |
|---|---|---|
| 200, `ttlMs` từ 1.000 tới 10.000 | sai, và kiểm lại bước 1 đạt | Sang C3.4. |
| 200 | đúng, hoặc kiểm lại bước 1 hỏng | `activeRun = null`, đẩy `not-sent`. |
| 409 `qua-som`, `dang-co-luot`, `het-han-gio`, `het-han-ngay` | bất kỳ | `activeRun = null`, `nextActiveAt = now + retryAfterMs`. |
| 409 `khong-phai-may-chinh` | bất kỳ | `activeRun = null`. Lịch sử `paused` với `may-khac-dang-chay`. |
| 409 `dung-an-toan` | bất kỳ | `activeRun = null`, `activeHalt = { reason: haltReason, haltSeq }`. |
| 409 `da-dung`, lỗi mạng, 5xx, dữ liệu sai dạng | bất kỳ | `activeRun = null`, `nextActiveAt = now + 60 giây`. |
| 401 | bất kỳ | `activeRun = null`, rồi nhánh 401. |

- **"Tạm dừng" ở pha `reserving`:** đặt `cancelled = true` và lịch sử `paused`. Ô `activeRun` chỉ được giải phóng bởi phản hồi của chính nó, hoặc bởi bước thức dậy. Vì vậy "Tiếp tục" chỉ tạo lượt mới sau khi ô trống.
- **Pha `sending`:** không huỷ. Việc tạm dừng chỉ có hiệu lực sau khi có kết quả.

**C5. Nhận tin lịch sử.** Một transaction IndexedDB phủ `queue`, `seen`, `historyGroups`, `historyCount`, `historyIds`, `historyDone`.

1. Lọc tin:
   - bỏ chat ẩn;
   - bỏ tin không thuộc `groupId`;
   - bỏ bản trùng `(messageId, type)`.
2. Duyệt **theo thứ tự trong phản hồi**, tức từ mới tới cũ như Zalo trả:
   - tin thu hồi → nhận như đường thường, không tính vào trần;
   - tin thường đã có trong `historyIds` → bỏ qua;
   - `historyCount >= 100` → đếm `overCap`;
   - còn lại → `put` vào `queue` với `lane: 'history'` (nếu chưa có trong `queue` hoặc `seen`), ghi `historyIds`, tăng `historyCount`.
3. **Kiểm dung lượng trong chính transaction:** nếu `số dòng queue hiện có + số dòng thực sự thêm > 2.000` thì `abort` transaction. Kết quả: lịch sử `paused` với `hang-doi-day`, không có gì được ghi, và `calls` của nhóm đã tăng (bảo thủ).
4. Cập nhật `historyGroups`:
   - `done` (kèm lý do) khi:
     - `historyCount >= 100` (`du-100`);
     - `calls >= 2` (`het-luot`);
     - `hasMore !== 1` (`het-tin`);
     - `count === 0` (`het-tin`);
     - `next === null` (`khong-con-tro`).
   - Nếu không: `cursor = next`, `isOld`.
5. Ghi `historyDone[nonce]`.

Sau transaction mới ghi `storage.local`. Nếu chết giữa hai bước, lúc thức (pha `sending`) mà thấy `historyDone[nonce]` thì hoàn tất như `done`, không dừng.

**C6. Phần nền thức dậy** (`activeRun.runId !== liveRunId`):
- `reserving` → `activeRun = null`, đẩy `not-sent`.
- `sending` → có `historyDone[nonce]` thì hoàn tất như `done`; nếu không thì `activeHalt` với `khong-ro-ket-qua`, đẩy `unknown`.

**C7. Di trú, chạy trước mọi runner.** Lặp lại cho tới khi xong; ghi `migratedTo: '1.4.0'` cuối cùng.

1. **Bằng chứng 1.3:**
   - `probeRun` khác null;
   - `probe.status === 'paused'` với lý do **không** thuộc nhóm trước phát của 1.3 (`khong-co-tab`, `khac-trang`, `qua-som`, `khong-co-socket`, `khac-socket`, `sai-lenh`);
   - `nameRun.phase === 'sending'`;
   - `groupNames.status === 'paused'` với lý do **không** thuộc `khong-co-khoa`, `khong-co-dia-chi`, `khong-ro-phien-ban`, `dang-chay`.
   Có một trong các dấu hiệu trên → `activeHalt` với `di-tru-<lý do>`, và `pendingHalt` để gửi `POST active-calls/halt`.
2. `POST active-calls/legacy` với `callLog`. Phải thành công mới qua bước 3.
3. Xoá `probe`, `probeRun`, `nameRun`. Đặt `history = idle`, `eligibleAt = now + 2 phút`.

Giữ `callLog` cục bộ; điều kiện C3.1 vẫn kiểm `C.nextCallAt(callLog)`.

**C8. Bắt đầu, tạm dừng, tiếp tục.**

- **Tự bắt đầu** khi:
  - `migratedTo === '1.4.0'`;
  - đã ghép nối;
  - `history.status === 'idle'`;
  - không có `activeHalt`;
  - `now >= eligibleAt`.
- **"Tiếp tục":**
  1. Nếu có `activeHalt`: gọi `halt/clear` với `haltSeq` đã lưu.
     - Nhận 409 `dung-moi` → cập nhật `activeHalt` theo lần dừng mới, rồi báo trong popup.
     - Lỗi khác → báo trong popup, giữ dừng.
  2. Xoá `activeHalt`. Lịch sử `paused` thì chuyển sang `running`.
- **401:**
  - theo nhánh hiện có;
  - thêm: `activeRun = null`, giữ `activeHalt` và `pendingReports`;
  - **không** xoá bốn store lịch sử.
- **Tên nhóm** đi qua C3. Nút "Thử lấy tên nhóm" bị tắt khi có `activeHalt`.

**C9. Báo kỹ thuật và popup.**

- `thuTinCu` được thay bằng `lichSu`, với **đúng** các khoá sau:
  - `trangThai`, `lyDo`, `dungChung`;
  - `soNhomCan`, `soNhomXong`, `soLuot`, `tinDaNhan`, `tinVuotMuc`;
  - `baoCaoCho`, `coImei`, `coDiaChiLichSu`.
- Giá trị chỉ là số, bool, hoặc chuỗi thuộc enum.
- Popup: dòng tiến độ ("Lịch sử nhóm: 9/16 nhóm xong · 812 tin"), lý do bằng tiếng Việt, và nút "Tạm dừng"/"Tiếp tục". Bỏ nút "Thử lấy tin cũ".
- Giữ handler message `probe` để dò tab. Lệnh popup mới chỉ nhận qua `handleOwnPage`.
- Phiên bản 1.4.0. README ghi:
  - hành vi;
  - trần 100 theo lần cài;
  - chat cá nhân không lấy thêm;
  - **bước triển khai:** cập nhật mọi máy đã ghép lên 1.4.0 và tải lại mọi tab Zalo trước khi để tự chạy;
  - chỉ mở **một** tab Zalo trong lúc lấy lịch sử.

## Acceptance criteria

- **AC1. Core (unit test).**
  - `rawStringField`:
    - `lastMsgId` dạng chuỗi;
    - dạng số 17 chữ số (phải trả null);
    - chuỗi không phải số;
    - khoá trùng tên lồng trong object con;
    - JSON có escape.
  - `readCloudPage` đi từ văn bản mã hoá thật (dùng `aesEncode` của core):
    - `error_code` ngoài;
    - `error` trong payload;
    - giải mã hỏng;
    - thiếu `groupMsgs`;
    - 51 phần tử;
    - bản ghi khác nhóm;
    - trang hợp lệ.
  - `cloudBase` (host hợp lệ và không hợp lệ).
  - Bảng quyết định C3.5 và C4.
  - Hàm nhận tin của C5, gồm trần, trùng, thu hồi và dung lượng.
  - Chọn nhóm kế.
  - Danh sách đóng các lý do trước phát.
- **AC2. Chromium, luồng chính.**
  - Zalo giả có 3 nhóm:
    - A có 120 tin (2 trang, `hasMore` = 1 rồi 1);
    - B có 30 tin (`hasMore` = 0);
    - C bị ẩn.
  - Kết quả mong đợi:
    - A được gọi đúng 2 lần, lần 2 dùng `globalMsgId` bằng `lastMsgId` lần 1 và đúng URL theo `isOld`;
    - B được gọi 1 lần;
    - C được gọi 0 lần;
    - CRM nhận đúng 100 mã của A và 30 mã của B.
  - Thời điểm phát thực tế, đo ở server HTTP giả, cách nhau ≥ 30 giây theo đồng hồ test.
  - Có nhóm chưa tên đang chờ, và hai loại lời gọi không chồng nhau.
  - Mỗi lần phát đi sau đúng một giấy phép, và mỗi giấy phép có đúng một kết quả.
- **AC3. Trần qua ghép lại.** A đã đủ 100 → 401, rồi ghép lại cùng UID → Zalo giả đưa 50 mã mới của A → 0 lần gọi cho A, CRM nhận thêm 0 tin.
- **AC4. Dừng an toàn.** Mỗi tình huống sau dẫn tới `activeHalt`, `HaltReason` đúng ở CRM giả, và **0** lần phát HTTP qua ≥ 5 nhịp alarm khi còn cả nhóm chờ lịch sử lẫn nhóm chờ tên:
  - `error_code -69` ngoài;
  - `error` trong payload;
  - giải mã hỏng sau phát;
  - getmg-v2 trả `-69`;
  - cầu nối `khong-ro` sau khi hook đã phát;
  - phần nền chết ở `sending`.
  "Tiếp tục" với `haltSeq` đúng → chạy tiếp. `haltSeq` cũ sau một lỗi mới → `dung-moi`, không phát.
- **AC5. Giữ chỗ và tạm dừng.**
  - Tạm dừng ở `reserving`, rồi trả 200 → 0 lần phát, có `not-sent`. Sau đó "Tiếp tục" chạy được lượt kế.
  - Chết ở `reserving` → 0 lần phát.
  - 200 tới sau khi `ttlRemainingMs <= 0` → 0 lần phát.
  - Hook nhận lệnh khi `Date.now()` đã quá `wallNotAfter`, hoặc đồng hồ đơn điệu đã quá hạn → `het-han`, 0 lần phát.
- **AC6. Chat ẩn và nhiều tab.**
  - Hai tab Zalo cùng UID → 0 lần giữ chỗ.
  - Nhóm bị ẩn **trong lúc hook đang mã hoá** (cùng tab) → `chat-an`, 0 lần phát.
  - UID của trang đổi → `hidden` của hook về null → `chua-biet-chat-an`.
- **AC7. Hàng đợi.**
  - `queue` có 1.990 dòng → nhận trang 50 tin bị `abort`, `hang-doi-day`, mọi dòng cũ còn nguyên.
  - Không xin nhóm kế khi còn dòng lịch sử.
- **AC8. Riêng tư.**
  - `lichSu` khớp **chính xác** danh sách khoá.
  - Secret-marker trong khoá phiên và `imei` không có trong:
    - sự kiện và kết quả của cầu nối;
    - `storage.local`;
    - IndexedDB;
    - báo cáo;
    - body của các request tới CRM.
- **AC9. Di trú.** Storage giả lập 1.3.0, với ba trường hợp:
  - `probeRun.phase = 'listen'`;
  - `probe` dừng vì `khong-co-hook`;
  - `groupNames` dừng vì `loi-mang`.
  Mỗi trường hợp → `activeHalt`, `POST halt` tới CRM giả, `legacy` được import, không tự chạy. Ngoài ra, `callLog` có 200 mốc trong ngày → không giữ chỗ trước hạn.
- **AC10. Backend (Testcontainers).**
  - Migration chạy được.
  - Hai request đồng thời từ cùng thiết bị chính → đúng 1 lần 200.
  - Chỉ thiết bị mới nhất được cấp.
  - Khoảng cách 30/120 giây, tính từ `NotAfter + SLACK`.
  - Lời gọi thứ 61 theo cách đếm bảo thủ.
  - Không cấp giấy phép vắt qua 0 giờ Việt Nam.
  - Mốc 200/ngày.
  - Lượt mở: trong hạn → `dang-co-luot`; quá hạn → `expired`, kèm dừng `khong-ro-ket-qua`.
  - `result` idempotent; `zalo-error` đặt dừng và tăng `HaltSeq`.
  - `halt/clear`:
    - đúng `haltSeq`;
    - sai `haltSeq` → `dung-moi`;
    - lượt mở hết hạn → `user-cleared`, trên PostgreSQL thật.
  - `halt` khi đã có dừng thì giữ nguyên.
  - `legacy`: chỉ import một lần, bỏ mốc ngoài 25 giờ, và các mốc được tính vào hạn mức.
  - Thu hồi đồng thời với cấp phép → không cấp.
  - Ngắt rồi ghép lại cùng UID → dừng vẫn còn.
  - Body sai → 400. Không xác thực → 401. `nonce` trùng → `da-dung`.
  - Dọn dòng cũ hơn 48 giờ.
- **AC11. Ingestor (backend thật).** Gồm các tin:
  - một tin đúng mốc `SelectedAt - 5 phút`;
  - một tin trước mốc đó;
  - một tin sau `SelectedAt`;
  - một tin trùng;
  - một tin thu hồi.
  Kiểm số chưa đọc và nội dung lưu cuối cùng.
- **AC12. `reserveCall()` thật** với envelope 409 của mọi lý do. Dữ liệu sai dạng → không phát.
- **AC13.** Toàn bộ test cũ vẫn pass: core, Chromium, backend, CrmApp vitest, lint và build. Test cũ của lượt thử 510/511 được bỏ hoặc thay cho phù hợp.

## Các bước (mỗi bước một commit, viết test trước)

1. **Backend:** sổ lời gọi, năm endpoint, khoá trong `RevokeDeviceAsync`/`PairAsync`. Test AC10 và AC11. Lệnh:
   - `dotnet build AutomationVNI.slnx`;
   - `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter ZaloPersonal`;
   - rồi chạy cả bộ.
2. **Core:** `cloudBase`, `rawStringField`, `readCloudPage`, các bảng quyết định, hàm nhận tin, chọn nhóm, enum (AC1). Bỏ `encodeOldRequest`/`probeReason` nếu không còn dùng. Lệnh: `node --test extensions/zalo/test/core.test.mjs`.
3. **Hook và cầu nối** (B1–B3), gồm bỏ `request-old`.
4. **Phần nền** (C1–C8):
   - ô `activeRun` dùng chung, và chuyển tên nhóm sang dùng nó;
   - `reserveCall()`, các danh sách chờ;
   - các store IndexedDB, di trú.
5. **Popup, báo kỹ thuật** (C9), README.
6. **Chromium** (AC2–AC9, AC12).
   - Zalo giả cần:
     - getrecentv2/getoldv2 có mã hoá AES như getmg giả hiện có;
     - nhiều nhóm;
     - lỗi ngoài và lỗi trong payload;
     - ghi thời điểm nhận thực tế.
   - CRM giả cần năm endpoint với envelope thật.
   - Lệnh: `~/.local/share/automationvni-review/ext.sh <worktree>`.
7. **Gate đầy đủ** bằng `~/.local/share/automationvni-review/gate.sh`. Cập nhật spec (đổi hướng sang bước 2, trần 100). Version 1.4.0.

## Rủi ro đã biết

- **API cloud chưa chạy thử với tài khoản thật.** Hình dạng request và response lấy từ zca-js (2026-11-27).
  - Nếu Zalo đổi API: hook trả `sai-du-lieu` hoặc `loi-zalo`, dẫn tới dừng an toàn, không lặp.
  - Lần thử thật đầu nên xem `coImei`, `coDiaChiLichSu` và lý do dừng.
- **Ý nghĩa của `-69` ở API cloud.** zca-js ghi `-69` là "hết tin để tải". Kế hoạch vẫn coi mọi mã khác 0 là lỗi để dừng an toàn, và chỉ gọi lần 2 khi `hasMore === 1`.
- **Chat cá nhân không có thêm lịch sử** ngoài phần 510 đã lấy ở 1.3.0.
- **Máy 1.3.0 không dùng sổ lời gọi.** Đã có bước triển khai trong README; hiện chỉ có một máy demo.
- **Trần tính theo lần cài.** Gỡ cài đặt rồi cài lại thì có thể lấy thêm tối đa 100 tin mới mỗi nhóm.
- **Chi phí.** Tối đa 2 lời gọi mỗi nhóm; với 16 nhóm là khoảng 32 lời gọi, mất khoảng 30–50 phút.

## Đối chiếu finding

| Review | # | Cách xử lý |
|---|---|---|
| r1–r3 | Mọi finding về phân trang 510/511: r1 #2, #3, #10 (phần con trỏ); r2 #1, #2; r3 #2–#5, #14 | Đổi sang API HTTP theo nhóm. Câu trả lời gắn với câu hỏi, con trỏ là `lastMsgId` dạng chuỗi gốc, có `hasMore`. Không còn chủ động gửi 510/511. |
| r1 | #1, #4, #5, #7 | Sổ CRM và giấy phép (A). `calls` ghi trước khi gửi (C3.4). Dừng chung (I2). Di trú (C7). |
| r2 | #3, #4, #5, #9 | Giấy phép dùng một lần, hai đồng hồ; danh sách đóng `truoc-phat`; `cancelled` và `runId`; khoá kênh rồi xác thực lại. |
| r2 | #6, #7, #8, #10 | Hook kiểm ẩn hai lần, chỉ một tab; nhận tin trong một transaction; không đổi thứ tự hàng đợi; I5 viết đúng quy tắc thật. |
| r3 | #1 | Một bảng kết quả cho cả hai tác vụ. Đọc lỗi ngoài và lỗi trong payload. Báo cáo chờ và dừng ghi cùng một lần (C3.5). AC4. |
| r3 | #6 | Bốn store lịch sử không bị xoá khi 401 hay ghép lại. AC3. |
| r3 | #7 | Kiểm dung lượng sau nhận, trong chính transaction (C5.3). AC7. |
| r3 | #8 | Chỉ hỏi nhóm trong `sendableKeys`, không học chat mới, bỏ tin khác nhóm (C2, C5). |
| r3 | #9 | Không đổi `makeBatches` hay thứ tự hàng đợi. Lịch sử tối đa 50 dòng mỗi lần và chỉ xin khi hết dòng lịch sử, nên tin mới chờ tối đa một lô. |
| r3 | #10 | Di trú gửi dừng lên CRM; import `callLog` 1.3 vào sổ; kiểm `nextCallAt` trước lượt đầu (C7, AC9). |
| r3 | #11 | Đếm bảo thủ trên `[GrantedAt, NotAfter + SLACK]`, không cấp vắt qua nửa đêm, hạn phát kiểm bằng hai đồng hồ (A, B2, AC5). |
| r3 | #12 | Bảng C4. `cancelled` giữ ô tới khi phản hồi về. `halt/clear` gắn `haltSeq`. Outcome ≤ 16 ký tự. |
| r3 | #13 | Chỉ phát khi đúng một tab. `hidden` của hook gắn với UID. Kiểm ngay trước `fetch` (I4, B1, B2, AC6). |
