# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2: hỏi từng nhóm, tối đa 100 tin mỗi nhóm

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0). **Bản 5.** Bảng đối chiếu với các review r1–r4 nằm ở cuối.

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
- `ZaloPersonalLegacyImports`:
  - `DeviceId` là PK, kèm `ImportedAt`;
  - `Complete bool`;
  - `ReceivedBatches int[]`, các số lô đã nhận.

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
   0. **Bàn giao:** mọi thiết bị chưa thu hồi của kênh phải có dòng `ZaloPersonalLegacyImports` với `Complete = true`. Nếu không → `cho-ban-giao`. Thiết bị không còn dùng phải được admin thu hồi bằng nút hiện có trong CRM.
   1. Không phải thiết bị chưa thu hồi mới nhất (theo `CreatedAt` rồi `Id`) → `khong-phai-may-chinh`.
   2. `HaltReason` khác null → `dung-an-toan`, kèm `haltReason` và `haltSeq`.
   3. Gọi `L` là lời gọi gần nhất có `Kind != 'legacy'` và `Outcome` null:
      - `now < L.NotAfter + SLACK + REPLY + MARGIN` → `dang-co-luot`;
      - nếu không → `L.Outcome = 'expired'`, rồi **đặt dừng** `khong-ro-ket-qua` (xem dưới) và trả `dung-an-toan`.
   4. Gọi `P` là lời gọi gần nhất. Cần `now >= P.NotAfter + SLACK + 30 giây` nếu cùng thiết bị, hoặc `+ 120 giây` nếu khác. Không đạt → `qua-som`.
   5. **Giờ**, bảo thủ: lượt mới có thể phát sớm nhất tại `now`. Đếm các lời gọi có `NotAfter + SLACK >= now - 1 giờ` (dấu `>=` ở biên). Nếu ≥ 60 → `het-han-gio`. `retryAfterMs = (NotAfter + SLACK của lời gọi thứ 60 tính từ mới nhất) + 1 giờ - now + 1`.
   6. **Ngày:**
      - nếu `now + TTL + SLACK` vượt 0 giờ Việt Nam kế tiếp → `qua-som` tới 0 giờ + 1 giây;
      - đếm các lời gọi có `NotAfter + SLACK >= 0 giờ Việt Nam hôm nay`. Nếu ≥ 200 → `het-han-ngay`.
   7. `nonce` đã có → `da-dung`.
   8. Ghi dòng mới, dọn các dòng cũ hơn 48 giờ, trả 200 `{ ttlMs: 10000 }`.
2. **`POST active-calls/result`**, body `{ nonce, outcome: 'not-sent'|'done'|'zalo-error'|'unknown', errorCode? }`.
   - Lời gọi phải thuộc đúng thiết bị và kênh. Không thấy → 404.
   - Cùng `outcome` gửi lại → 200. Khác `outcome` đã ghi (kể cả `expired`) → 409 `da-co-ket-qua`.
   - Mọi phản hồi, kể cả khi gửi lại, kèm `{ haltReason, haltSeq }` hiện hành.
   - `zalo-error` → đặt dừng `loi-zalo-<errorCode>`. `unknown` → đặt dừng `khong-ro-ket-qua`.
3. **`POST active-calls/halt`**, body `{ reason }`, với `reason` thuộc enum di trú (C7).
   - Đặt dừng khi `HaltReason` đang null. Nếu đã có thì giữ nguyên.
   - Trả `{ haltReason, haltSeq }`.
   - Dùng khi thiết bị đã bàn giao xong mà gặp lý do di trú muộn. Thường thì `haltReason` đi kèm lô bàn giao.
4. **`POST active-calls/halt/clear`**, body `{ haltSeq }`. Chỉ thiết bị chính được gọi.
   - `haltSeq` khác hiện tại → 409 `dung-moi`, kèm `haltReason` và `haltSeq`.
   - Có lượt mở còn trong `NotAfter + SLACK + REPLY + MARGIN` → 409 `dang-co-luot`.
   - Nếu không: lượt mở đã hết hạn được ghi `user-cleared`, `HaltReason = null`, trả 200.
5. **`POST active-calls/legacy`** (bàn giao). Mọi thiết bị 1.4.0 gọi **một lần**, kể cả thiết bị mới ghép không có dữ liệu 1.3.
   - Body: `{ batch, times: [epochMs], haltReason?, last: bool }`, với `times` tối đa 250 phần tử.
   - Đây là `callLog.calls` của 1.3, gửi theo lô số 0, 1, 2, … Mỗi lô idempotent theo `(DeviceId, batch)`.
   - Mốc trong 25 giờ qua và không ở tương lai được ghi thành dòng `Kind = 'legacy'`, `Outcome = 'legacy'`, `GrantedAt = NotAfter = mốc`. Mốc cũ hơn không ảnh hưởng hạn mức nên bỏ.
   - `haltReason` thuộc enum di trú → đặt dừng (giữ nguyên nếu đã có).
   - `last: true` và đã nhận đủ các lô từ 0 tới `batch` → `Complete = true`.
   - Thiết bị đã `Complete` → 200, không làm gì.
   - Các dòng legacy được tính vào giờ, ngày và khoảng cách.
6. **`GET active-calls/state`** trả `{ haltReason, haltSeq, handoffDone }`, để phần nền biết lần dừng hiện hành khi phản hồi trước bị mất.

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
- **Danh sách ẩn gắn với UID:** khi `loginUid` đổi, hook đặt `hidden = null`, xoá bản chuẩn bị, và chờ danh sách mới.

**B2. Hai bước: `prepare` rồi `fire`.** Dùng chung cho lịch sử và tên nhóm.

- **`prepare`**, gửi **trước khi** xin giấy phép, có dạng `{ id, kind: 'prepare', task: 'group-history'|'group-names', nonce (uuid), uid, groupId | ids, cursor, isOld }`.
  - Hook kiểm toàn bộ danh sách trước phát dưới đây.
  - Mã hoá params, dựng URL và body, rồi giữ chúng trong bộ nhớ theo `nonce`. Mỗi tài liệu giữ tối đa một bản chuẩn bị; bản mới thay bản cũ.
  - Ghi `prepMono = performance.now()` và `prepWall = Date.now()`.
  - Trả `truoc-phat` với `san-sang`, hoặc với lý do từ chối.
- **`fire`**, gửi sau khi có giấy phép, có dạng `{ id, kind: 'fire', nonce, ttlMs }`. Thiếu `nonce` hoặc `ttlMs` không phải số nguyên hữu hạn trong khoảng 1.000–10.000 → `sai-lenh`.
  - Hook kiểm lại **đồng bộ**, không có `await` giữa lúc kiểm và lúc gọi `fetch`:
    - nonce khớp bản chuẩn bị;
    - `performance.now() - prepMono <= ttlMs - 1000`;
    - `0 <= Date.now() - prepWall <= ttlMs - 1000`;
    - lại toàn bộ danh sách trước phát, với `hidden` và `ownUid()` hiện tại.
  - Mốc `prepMono` có trước cả POST xin giấy phép, nên khoảng đo được luôn dài hơn khoảng thực tính từ lúc CRM cấp. Hạn được đo trong chính trang, không phụ thuộc thời gian giao lệnh.
  - Đồng hồ tường lùi → hiệu số âm → từ chối. Máy ngủ → đồng hồ tường vượt hạn → từ chối.
  - Bản chuẩn bị bị xoá ngay khi `fire` (dùng một lần).
- **Lệnh `request-group-names` kiểu 1.3** (chỉ có `ids`/`dryRun`) → `sai-lenh` nếu không phải dry run.

Chi tiết params của lịch sử: `{ groupId, cursor, isOld }`.

- **Danh sách đóng các lý do trước phát** (trả `phase: 'truoc-phat'`). Kiểm ở `prepare` và kiểm lại ở `fire`.
  - `sai-lenh`:
    - `groupId` không ở dạng chuẩn. Mã nhóm chuẩn là chuỗi chữ số 1–30 ký tự; dạng `g<chữ số>` được bỏ đúng một chữ `g`. Mọi so khớp ẩn, ngân sách, `sendableKeys` và params đều dùng mã chuẩn (`C.canonicalGroupId`). Kiểm ẩn coi nhóm là ẩn nếu tập ẩn chứa `id` **hoặc** `g` + `id`;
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
  - `khac-ban-chuan-bi` (`fire` với nonce không khớp);
  - `het-han`.
- **Phát.**
  - Ghi `lastActiveAt`, đánh dấu nonce đã dùng.
  - `GET ${cloudBase}/api/cm/${isOld ? 'getoldv2' : 'getrecentv2'}?zpw_ver&zpw_type&params=<AES>&nretry=0`, gọi bằng `nativeFetch`, `credentials: 'include'`, timeout 15 giây.
  - `params` = `{ groupId, globalMsgId: cursor ?? '0', count: 50, msgIds: [], imei, src: cursor ? 3 : 1 }`, theo đúng zca-js.
- **Ba lớp phản hồi** (theo `utils.resolve` và `getCloudMessage` của zca-js):
  - **L1:** văn bản HTTP `{ error_code, error_message, data: <chuỗi mã hoá> }`;
  - **L2:** `data` giải mã thành văn bản `{ error_code, data }`;
  - **L3:** `data` của L2 là object, **hoặc** chuỗi JSON. Nội dung `{ error, groupMsgs, lastMsgId, hasMore, isOld, isFiltered, ... }`.
  - Mỗi lớp được kiểm mã lỗi trước khi đọc lớp kế.
  - `lastMsgId` được đọc bằng `C.rawStringField` trên **văn bản** của L3: nếu L3 là chuỗi thì là chính chuỗi đó, nếu là object thì là văn bản L2 với đường dẫn `['data', 'lastMsgId']`.
- **Kết quả sau phát** (`phase: 'sau-phat'`), đọc bằng `C.readCloudPage(key, responseText, groupId)`:
  - HTTP không ok, lỗi mạng hoặc timeout → `loi-mang`.
  - `error_code` của L1 hoặc L2 khác 0, hoặc `error` của L3 khác 0 → `loi-zalo`, kèm mã đó.
  - Giải mã hoặc parse hỏng ở bất kỳ lớp nào → `loi-giai-ma`.
  - Kiểm cấu trúc, sai thì `sai-du-lieu`:
    - payload không có mảng `groupMsgs`;
    - hoặc có hơn 50 phần tử;
    - hoặc có bản ghi mà nhóm (`idTo` chuẩn hoá) khác `groupId`;
    - hoặc có bản ghi **trước chuẩn hoá** sai dạng, tức không thoả một trong các điều kiện sau:
      - `msgId` là chuỗi chữ số 1–30 ký tự;
      - `ts` là số nguyên (hoặc chuỗi số) trong khoảng từ 2010-01-01 tới `Date.now() + 1 ngày`;
      - `uidFrom` là chuỗi;
      - `msgType` là chuỗi;
    - hoặc số sự kiện sau `eventsFromPayload` khác số bản ghi. Không được để bản ghi bị bỏ im lặng hay bị gán `Date.now()`.
  - Đạt → `da-gui`, trả về:
    - `messages`: tin đã chuẩn hoá bằng `eventsFromPayload({ groupMsgs }, ownUid())`;
    - `next`: `lastMsgId` **chỉ khi** trong văn bản JSON gốc nó là **chuỗi** khớp `^\d{1,30}$`, ngược lại là `null`. Dùng `C.rawStringField(text, 'lastMsgId')`, một bộ quét token JSON nhỏ, không dùng regex trên toàn văn bản;
    - các cờ `hasMore`, `isOld`, `isFiltered`, mỗi cờ là `0` hoặc `1`;
    - `count`.
  - Response của hook dùng `nativeParse`, không đi qua proxy `JSON.parse`, nên không sinh bản sao thụ động.
- **Tên nhóm** dùng cùng khung `prepare`/`fire`, cùng danh sách `truoc-phat` (thay `chat-an` bằng "một id nằm trong `hidden`", so theo mã chuẩn), và cùng cách phân loại `sau-phat`. Phần đọc tên giữ như 1.3.0.

**B3. Cầu nối.**

- Chuyển lệnh và kết quả: `{ ok, reason, phase, errorCode, count, messages, next, hasMore, isOld, isFiltered }`.
- Mỗi sự kiện được chuyển cho phần nền kèm `uid` và `docId` **chụp lúc nhận** (biến `uid` của cầu nối ở thời điểm sự kiện tới), không đọc lại lúc giao. Phần nền chỉ áp danh sách ẩn cho đúng UID đã chụp.
  - Giới hạn: `messages` tối đa 50; `reason` theo enum.
- `hookReady` sai → `chua-co-hook` với `truoc-phat`, và không phát lệnh.
- Đã phát lệnh `fire` mà quá 20 giây không có kết quả → `khong-ro` với `sau-phat`. Lệnh `prepare` hết giờ → `chua-co-hook`, `truoc-phat`, vì `prepare` không bao giờ phát.
- **Bỏ** lệnh `request-old` ở cả hook, cầu nối và phần nền.

### C. Phần nền

**C1. Trạng thái.**

- `storage.local`:
  - `activeRun`: `{ runId, task, phase: 'preparing'|'reserving'|'sending', cancelled, orphaned, nonce, link, uid, tabId, docId, groupId | ids, startedAt }`. Đây là **một ô dùng chung**, thay cho `probeRun` và `nameRun`. `link` là `channelId` cộng dấu vân tay `deviceToken` (SHA-256, 8 byte đầu) chụp lúc mở lượt.
  - `pendingReports`: danh sách `{ link, nonce, outcome, errorCode }`. Chỉ gửi khi `link` khớp liên kết hiện tại. Liên kết đã đổi (401, ghép lại) thì bỏ mục đó; khi đó CRM sẽ tự `expired` và dừng kênh cũ, đúng hướng an toàn.
  - `handoff`: `{ link, nextBatch, done }`, là tiến độ bàn giao.
  - `activeHalt`: `{ reason, haltSeq | null } | null`. Nếu `haltSeq` là null, gọi `GET active-calls/state` để lấy.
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
   Đủ điều kiện ("điều kiện mở lượt") thì ghi `activeRun` ở pha `preparing`, chụp `link`, `uid`, `tabId`, `docId`, nhóm, rồi đặt `liveRunId`.
2. **Chuẩn bị.** Gửi `prepare` tới tab.
   - Kết quả khác `san-sang` → `activeRun = null`. Lịch sử `paused` với lý do đó, trừ `qua-som`/`dang-chay`, hai lý do này chỉ đặt `nextActiveAt` thêm 60 giây.
   - `san-sang` → kiểm **điều kiện tiếp tục** (dưới đây) rồi chuyển sang `reserving`.
3. **Giữ chỗ.** Gọi `reserveCall()` ngoài khoá; hàm này đọc status và `json.data` cả khi `success` là false. Phản hồi được xử lý trong khoá theo bảng C4.
4. **Đạt** (200 hợp lệ và điều kiện tiếp tục đạt):
   1. Chỉ với lịch sử: transaction IndexedDB `historyGroups.calls += 1`.
   2. Ghi `storage.local`: `callLog.calls += now`, `nextActiveAt` (jitter lấy một lần), `phase: 'sending'`.
   3. Gửi `fire { nonce, ttlMs }` tới đúng `tabId`.

**Điều kiện tiếp tục** được kiểm sau mỗi lần chờ (`prepare`, 200, kết quả `fire`), trong khoá. Tất cả phải đúng:
- `activeRun.runId === runId`, `nonce` khớp, pha đúng như mong đợi, `!cancelled`, `!orphaned`;
- `link` và `uid` hiện tại bằng giá trị đã chụp;
- `activeHalt` là null;
- vẫn có **đúng một** tab Zalo, và đó vẫn là `tabId`/`docId` đã chụp;
- nhóm vẫn đủ điều kiện ở C2, hoặc mọi id tên nhóm vẫn không ẩn;
- với lịch sử: `history.status === 'running'`.
- **Không** bao gồm điều kiện `activeRun` là null của bước 1.
5. **Kết quả, cùng một bảng cho cả hai tác vụ:**

| Kết quả | Báo CRM | Xử lý |
|---|---|---|
| `truoc-phat` với lý do thuộc danh sách đóng | `not-sent` | Lịch sử `paused` với lý do đó, trừ `qua-som`/`dang-chay`, hai lý do này chỉ đặt `nextActiveAt = now + 60 giây`. Tên nhóm như 1.3.0. |
| `sau-phat` + `da-gui` | `done` | Lịch sử: nhận tin (C5). Tên nhóm: như 1.3.0. |
| `sau-phat` + `loi-zalo` | `zalo-error` (kèm mã) | `activeHalt` với `loi-zalo-<mã>`. |
| Mọi trường hợp khác: `sau-phat` khác ở trên, `khong-ro`, `sendMessage` reject, ngoại lệ, kết quả sai dạng | `unknown` | `activeHalt` với `khong-ro-ket-qua`. |

   Kết quả `fire` chỉ được áp khi `activeRun.runId === runId`, `nonce` khớp và pha là `sending`. Tin được ghi vào IndexedDB với `uid` **đã chụp**. Nếu `orphaned` (401 hoặc ngắt kênh xảy ra trong lúc gửi), không nhận tin và không gửi báo cáo, chỉ giải phóng ô.

   Trong **một lần ghi** `storage.local`: `activeRun = null`, đẩy báo cáo (kèm `link`) vào `pendingReports`, và `activeHalt` nếu có. Sau đó mới gửi báo cáo.
   - `haltSeq` lấy từ phản hồi `result`, vốn luôn kèm trạng thái hiện hành. Nếu phản hồi mất thì lấy qua `GET active-calls/state`.

**C4. Phản hồi giữ chỗ.** Mọi nhánh đều kiểm trước: `activeRun?.runId === runId` và `sameLink`. Không khớp thì bỏ phản hồi, và nếu là 200 thì đẩy `not-sent` của nonce vào `pendingReports`.

| Phản hồi | `cancelled` | Xử lý |
|---|---|---|
| 200, `ttlMs` từ 1.000 tới 10.000 | sai, và điều kiện tiếp tục đạt | Sang C3.4. |
| 200 | đúng, hoặc điều kiện tiếp tục hỏng | `activeRun = null`, đẩy `not-sent`. |
| 409 `cho-ban-giao` | bất kỳ | `activeRun = null`, `nextActiveAt = now + 5 phút`. Popup hiện "Chờ các máy khác cập nhật". |
| 409 `qua-som`, `dang-co-luot`, `het-han-gio`, `het-han-ngay` | bất kỳ | `activeRun = null`, `nextActiveAt = now + retryAfterMs`. |
| 409 `khong-phai-may-chinh` | bất kỳ | `activeRun = null`. Lịch sử `paused` với `may-khac-dang-chay`. |
| 409 `dung-an-toan` | bất kỳ | `activeRun = null`, `activeHalt = { reason: haltReason, haltSeq }`. |
| 409 `da-dung`, lỗi mạng, 5xx, dữ liệu sai dạng | bất kỳ | `activeRun = null`, `nextActiveAt = now + 60 giây`. |
| 401 | bất kỳ | `activeRun = null`, rồi nhánh 401. |

- **401 hoặc ngắt kênh theo pha của `activeRun`:**
  - `preparing`/`reserving` → giải phóng ô ngay. Phản hồi tới sau sẽ không khớp `runId`.
  - `sending` → `orphaned = true`. Ô được giải phóng khi kết quả `fire` về, hoặc khi phần nền thức dậy.
  - Không lượt nào mới được mở cho tới khi ô trống.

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
   - **Sửa `prune()`:** quy tắc hết tuổi (`cutoff`) giữ nguyên. Khi vượt `MAX_QUEUE`, loại dòng `lane: 'history'` (cũ nhất trước) **trước**, rồi mới tới dòng thụ động như hiện nay.
   - `historyCount` không được trả lại cho dòng bị loại. Đây là hướng bảo thủ.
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

**C6a. Kết quả gửi tin, sửa đường gửi hiện có.**

- `ZaloPersonalMessageResult` thêm `Type` (lấy từ tin vào). Backend trả kết quả theo đúng thứ tự tin vào.
- `sendQueue()` ghép kết quả với dòng theo cặp `(messageId, type)`, và kiểm số lượng khớp. Nếu không khớp thì coi cả lô là lỗi tạm và thử lại.
- Tin thu hồi **không** được đưa vào lô khi còn tin gốc cùng `messageId` trong `queue` (kể cả tin gốc chưa tới giờ thử lại). Hàm `C.makeBatches` loại các dòng đó khỏi `due`.

**C6. Phần nền thức dậy** (`activeRun.runId !== liveRunId`):
- `preparing` → `activeRun = null`.
- `reserving` → `activeRun = null`, đẩy `not-sent` (kèm `link`).
- `sending` → có `historyDone[nonce]` thì hoàn tất như `done`; nếu không thì `activeHalt` với `khong-ro-ket-qua`, đẩy `unknown`.

**C7. Di trú, chạy trước mọi runner.** Lặp lại cho tới khi xong; ghi `migratedTo: '1.4.0'` cuối cùng.

1. **Bằng chứng 1.3:**
   - `probeRun` khác null;
   - `probe.status === 'paused'` với lý do **không** thuộc nhóm trước phát của 1.3 (`khong-co-tab`, `khac-trang`, `qua-som`, `khong-co-socket`, `khac-socket`, `sai-lenh`);
   - `nameRun.phase === 'sending'`;
   - `groupNames.status === 'paused'` với lý do **không** thuộc `khong-co-khoa`, `khong-co-dia-chi`, `khong-ro-phien-ban`, `dang-chay`.
   Có một trong các dấu hiệu trên → `activeHalt` với `di-tru-<lý do>`. Lý do này cũng đi kèm lô bàn giao.
2. **Bàn giao:** gửi `callLog.calls` (cấu trúc thật là `{ calls: [...] }`) theo lô 250 mốc qua `POST active-calls/legacy`, lô cuối có `last: true` và `haltReason` (nếu có).
   - Lưu `handoff.nextBatch` sau mỗi lô thành công, để gửi tiếp được khi bị gián đoạn.
   - Thiết bị không có dữ liệu 1.3 vẫn gửi một lô rỗng `last: true`.
3. Xoá `probe`, `probeRun`, `nameRun`. Đặt `history = idle`, `eligibleAt = now + 2 phút`.
4. CRM chỉ cấp giấy phép khi **mọi** thiết bị chưa thu hồi của kênh đã bàn giao xong (A, bước 0). Trước lúc đó, mọi lượt đều nhận `cho-ban-giao`, nên có 0 giấy phép và 0 lời gọi Zalo.

Giữ `callLog` cục bộ; điều kiện C3.1 vẫn kiểm `C.nextCallAt(callLog)`.

**C8. Bắt đầu, tạm dừng, tiếp tục.**

- **Tự bắt đầu** khi:
  - `migratedTo === '1.4.0'` và `handoff.done`;
  - đã ghép nối;
  - `history.status === 'idle'`;
  - không có `activeHalt`;
  - `now >= eligibleAt`.
- **"Tiếp tục":**
  - Popup gửi `{ type: 'history-resume', haltSeq }` với đúng `haltSeq` **đang hiển thị**.
  - Nút bị tắt khi `haltSeq` chưa biết.
  - Phần nền, trong khoá:
    1. Nếu `activeHalt` hiện tại có `haltSeq` khác giá trị popup gửi → không gỡ, chỉ cập nhật popup.
    2. Nếu khớp → gọi `halt/clear` với `haltSeq` đó.
    3. Khi có phản hồi, kiểm lại trong khoá rằng `activeHalt.haltSeq` vẫn bằng giá trị đó, rồi mới xoá.
       - 409 `dung-moi` → đặt `activeHalt` theo lần dừng mới.
       - Lỗi khác → giữ dừng.
    4. Lịch sử `paused` thì chuyển sang `running`.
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
  "Tiếp tục" với `haltSeq` đúng → chạy tiếp.
  - Popup hiển thị lần dừng 7, phần nền đã sang lần 8, bấm nút cũ → lần 8 còn nguyên, 0 lần phát.
  - Mất phản hồi 200 của `result` → lấy `haltSeq` qua `state`.
- **AC5a. Hạn phát.**
  - `fire` bị giữ ở cầu nối lâu hơn `TTL + SLACK` → `het-han`.
  - Đồng hồ tường bị chỉnh lùi giữa `prepare` và `fire` → `het-han`.
  - Lệnh tên nhóm kiểu 1.3 không có nonce → `sai-lenh`.
  - Server HTTP giả ghi **0** lần cho cả ba ca.
- **AC5. Giữ chỗ và tạm dừng.**
  - Tạm dừng ở `reserving`, rồi trả 200 → 0 lần phát, có `not-sent`. Sau đó "Tiếp tục" chạy được lượt kế.
  - Chết ở `reserving` → 0 lần phát.
  - Trả kết quả `fire` cũ sau khi đã 401, ghép UID khác và mở lượt mới → queue, bộ đếm, `activeHalt` và ô chạy của UID mới không đổi.
- **AC6. Chat ẩn và nhiều tab.**
  - Hai tab Zalo (kể cả tab chưa trả `probe`) → 0 lần giữ chỗ. Đếm bằng `chrome.tabs.query` trên mẫu URL Zalo, không chỉ các tab đã có hook.
  - Mở tab thứ hai trong lúc giữ chỗ → điều kiện tiếp tục hỏng → `not-sent`, 0 lần phát.
  - Nhóm bị ẩn giữa `prepare` và `fire` → `chat-an`, 0 lần phát.
  - UID của trang đổi khi danh sách ẩn cũ còn chờ giao → danh sách đó không bị gán cho UID mới.
  - Có mã `g123` và `123` cho cùng một nhóm, qua hai lần ghép → một ngân sách duy nhất, nhóm ẩn ở dạng còn lại vẫn bị chặn.
  - Đếm HTTP thật cho cả lịch sử lẫn tên nhóm.
- **AC7. Hàng đợi.**
  - `queue` có 1.990 dòng → nhận trang 50 tin bị `abort`, `hang-doi-day`, mọi dòng cũ còn nguyên.
  - Chuỗi 1.950 dòng thụ động, rồi 50 dòng lịch sử, rồi 3.050 dòng thụ động khi CRM treo. Mở lại CRM → đủ 5.000 mã thụ động tới CRM.
  - Tin gốc và tin thu hồi cùng `messageId`, CRM trả `accepted` cho tin gốc và `not-selected` cho tin thu hồi → dòng thu hồi vẫn chờ. Sau khi thử lại, nội dung cuối ở CRM là bản đã thu hồi.
  - Trang có bản ghi thiếu `msgId` hoặc `ts` → `sai-du-lieu`, dừng an toàn.
  - L3 dạng chuỗi JSON → đọc đúng con trỏ.
  - Không xin nhóm kế khi còn dòng lịch sử.
- **AC8. Riêng tư.**
  - `lichSu` khớp **chính xác** danh sách khoá.
  - Secret-marker trong khoá phiên và `imei` không có trong:
    - sự kiện và kết quả của cầu nối;
    - `storage.local`;
    - IndexedDB;
    - báo cáo;
    - body của các request tới CRM.
- **AC9a. Bàn giao hai máy.** B thức trước A.
  - Trước khi A bàn giao xong: 0 giấy phép, 0 lần gọi HTTP Zalo.
  - A có lỗi 1.3 → kênh dừng.
  - A có hơn 250 mốc hợp lệ → được import đủ qua nhiều lô.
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
  - Lời gọi thứ 61, với một lời gọi có `NotAfter + SLACK` đúng bằng `now - 1 giờ`, và 59 lời gọi khác chia trên hai thiết bị → `het-han-gio`.
  - `cho-ban-giao` khi còn thiết bị chưa bàn giao.
  - Lô `legacy` gửi lại, lô thiếu, `last` → `Complete`.
  - `state` và `result` trả về `haltSeq`.
  - Kết quả gửi tin có `Type`, theo đúng thứ tự.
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
- **Máy 1.3.0 không dùng sổ lời gọi.** CRM không cấp giấy phép cho tới khi mọi thiết bị của kênh đã bàn giao. Máy không còn dùng thì admin thu hồi trong CRM.
- **Chẩn đoán từ xa:** popup và báo kỹ thuật hiện `cho-ban-giao` khi phải chờ.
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
| r4 | #1 | `prepare`/`fire`: mốc đơn điệu và mốc tường đặt trong trang trước khi xin giấy phép; `fire` kiểm đồng bộ rồi gọi `fetch`; lệnh thiếu nonce bị từ chối (B2, AC5a). |
| r4 | #2 | Công thức giờ đếm `NotAfter + SLACK >= now - 1 giờ`, tính `retryAfterMs` theo cùng công thức (A, AC10). |
| r4 | #3 | Bàn giao toàn kênh (`cho-ban-giao`). `callLog.calls` gửi theo lô có thể gửi lại. Lý do dừng gửi kèm lô bàn giao (A, C7, AC9a). |
| r4 | #4 | Popup gửi `haltSeq` đang hiển thị, phần nền so lại hai lần trong khoá, có `GET state` (C8, AC4). |
| r4 | #5 | Tách điều kiện mở lượt khỏi điều kiện tiếp tục. Kiểm `runId`/`nonce`/pha/`link`/`uid` ở mọi bước. `orphaned` khi 401. Mục chờ gắn `link` (C3, C4). |
| r4 | #6 | Đếm mọi tab Zalo bằng `tabs.query`, kiểm lại sau mỗi lần chờ. UID chụp lúc nhận sự kiện. Hook xoá chuẩn bị khi đổi UID (B1, B3, C3, AC6). |
| r4 | #7 | Mã nhóm chuẩn. Ba lớp phản hồi. Kiểm từng bản ghi trước chuẩn hoá. Số sự kiện phải bằng số bản ghi (B2, AC6, AC7). |
| r4 | #8 | `prune()` loại dòng lịch sử trước dòng thụ động (C5, AC7). |
| r4 | #9 | Kết quả gửi tin có `Type`, ghép theo `(messageId, type)`. Tin thu hồi chờ tin gốc (C6a, AC7). |
