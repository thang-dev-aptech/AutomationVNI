# Kế hoạch: tiện ích Zalo lấy lịch sử đợt 2: hỏi từng nhóm, tối đa 100 tin mỗi nhóm

Ngày 2026-12-14. Nhánh `codex/zalo-extension`, nền là commit 3e5d232 (tiện ích 1.3.0). **Bản 10.** Bảng đối chiếu với các review r1–r9 nằm ở cuối.

## Quyết định của chủ dự án

- **100 tin mỗi chat.**
- **"An toàn tối đa"**, chọn sau review r2:
  - sổ lời gọi và trạng thái dừng an toàn nằm ở CRM;
  - trần cứng;
  - chấp nhận thay đổi lớn.
- **Chấp nhận khoảng hở "một tab"** (2026-12-14, sau review r7): Zalo do người mở, không phải bot, nên việc mở tab thứ hai đúng trong khoảng hở gần như không xảy ra. Xem "Rủi ro đã biết".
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
  - Trạng thái dừng nằm ở CRM (`HaltReason`, `HaltSeq`), có bản sao `activeHalt` trong tiện ích, gắn với liên kết (`link`) đã nhận nó.
  - **Điểm có hiệu lực.** Dừng chặn mọi giấy phép **mới** ngay khi CRM ghi nó.
    - Một giấy phép đã cấp trước lúc đó vẫn có thể phát trong hạn của nó (`NotAfter + SLACK`, tối đa 15 giây sau lúc cấp), và kết quả của nó vẫn được ghi.
    - `haltEffectiveAt = max(HaltAt, NotAfter + SLACK của lượt đang mở nếu có)`. Sau mốc này không còn lời gọi chủ động nào có thể phát.
    - Trường hợp này xảy ra khi dừng đến từ bàn giao của một máy khác (A, mục 3), hoặc từ quy tắc "thu hồi thiết bị chưa bàn giao" (A). Dừng do `result` hoặc `expired` luôn xảy ra khi kênh không còn lượt mở, vì mỗi kênh chỉ có một lượt mở.
  - **Thu hồi thiết bị không thu hồi giấy phép đã cấp.** Nếu giao dịch cấp commit trước giao dịch thu hồi, giấy phép đó vẫn có thể phát trong hạn. Thiết bị đã bị thu hồi không gửi được `result` (401), nên lượt đó sẽ `expired` và đặt dừng `khong-ro-ket-qua`: đúng hướng an toàn.
  - Chỉ nút "Tiếp tục" trong popup gỡ được, và chỉ gỡ đúng lần dừng (`link` + `haltSeq`) mà người dùng đã thấy.
- **I3. Khoá phiên, cookie và `imei` không rời trang Zalo.**
  - Hook chỉ trả về: số đếm, mã lỗi kiểu số nguyên, con trỏ dạng chuỗi số, cờ, và tin đã chuẩn hoá của đúng nhóm được hỏi.
- **I4. Chat ẩn.**
  - Không hỏi lịch sử hay tên của nhóm ẩn. Tin của chat ẩn không lên CRM.
  - Chưa biết danh sách ẩn thì không phát.
  - Chỉ phát khi có **đúng một** tab Zalo của UID đó, để danh sách ẩn mà hook kiểm ngay trước phát là danh sách duy nhất.
    - Phần nền kiểm bằng `chrome.tabs.query` (C3).
    - Hook tự kiểm thêm, đồng bộ ngay trước `fetch`, bằng `BroadcastChannel` giữa các tài liệu Zalo (B1).
    - Giới hạn còn lại: xem mục "Rủi ro đã biết".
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
  - `HaltReason varchar(40) null`, `HaltSeq int not null default 0`, `HaltAt`, `UpdatedAt`;
  - `LegacyQuietUntil timestamptz null`: trước mốc này CRM không cấp giấy phép, vì có thể còn lời gọi của bản 1.3 trong giờ hoặc ngày đó.
- `ZaloPersonalActiveCalls`:
  - `Id`, `SocialChannelId` (FK, cascade), `DeviceId` (FK, cascade), `Nonce uuid`;
  - `Kind varchar(16)`, nhận `group-history` hoặc `group-names`;
  - `GrantedAt`, `NotAfter`;
  - `Outcome varchar(16) null`, nhận `not-sent`, `done`, `zalo-error`, `unknown`, `expired` hoặc `user-cleared`;
  - `ErrorCode int null`, `ResultAt`.
  - Unique `(SocialChannelId, Nonce)`; index `(SocialChannelId, GrantedAt)`.
- `ZaloPersonalHandoffs`:
  - `DeviceId` là PK (FK, cascade);
  - `HadLegacy bool`: máy này từng chạy 1.3;
  - `HaltReason varchar(40) null`, `CompletedAt`.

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
   0. **Bàn giao:**
      - mọi thiết bị chưa thu hồi của kênh phải có dòng `ZaloPersonalHandoffs`. Nếu không → `cho-ban-giao`, `retryAfterMs = 300000`. Thiết bị không còn dùng phải được admin thu hồi bằng nút hiện có trong CRM;
      - `now < LegacyQuietUntil` → `cho-ban-giao`, `retryAfterMs = LegacyQuietUntil - now`.
   1. Không phải thiết bị chưa thu hồi mới nhất (theo `CreatedAt` rồi `Id`) → `khong-phai-may-chinh`.
   2. `HaltReason` khác null → `dung-an-toan`, kèm `haltReason` và `haltSeq`.
   3. Gọi `L` là lời gọi gần nhất có `Outcome` null:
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
3. **`POST active-calls/handoff`** (bàn giao). Mọi thiết bị 1.4.0 gọi một lần, kể cả thiết bị mới cài không có dữ liệu 1.3.
   - Body: `{ hadLegacy: bool, haltReason?: <enum di trú C7> }`.
   - Thiết bị đã có dòng → 200, không làm gì (idempotent, kể cả khi body khác).
   - Nếu chưa:
     - ghi dòng;
     - `haltReason` có → đặt dừng (giữ nguyên nếu đã có);
     - `hadLegacy` đúng → `LegacyQuietUntil = max(LegacyQuietUntil, now + 65 phút, 0 giờ Việt Nam kế tiếp sau now + 65 phút)`. Mọi mốc đều theo đồng hồ CRM.
   - **Không** nhận mốc thời gian từ `callLog` của 1.3. Bản 1.3 ghi mốc trước khi phát và không có hạn phát, nên mốc đó không phải giới hạn trên của giờ phát thật. Thay vào đó, CRM chờ trọn một giờ và sang ngày Việt Nam mới, khi chắc chắn mọi lời gọi 1.3 trước lúc bàn giao đã ra khỏi cửa sổ giờ và ngày.
   - Trả `{ haltReason, haltSeq }`.
4. **`POST active-calls/halt/clear`**, body `{ haltSeq }`. Chỉ thiết bị chính được gọi.
   - `HaltReason` đang null → 409 `khong-dung`.
   - `haltSeq` khác hiện tại → 409 `dung-moi`, kèm `haltReason` và `haltSeq`.
   - Có lượt mở còn trong `NotAfter + SLACK + REPLY + MARGIN` → 409 `dang-co-luot`.
   - Nếu không: lượt mở đã hết hạn được ghi `user-cleared`, `HaltReason = null`, trả 200.
5. **`GET active-calls/state`** trả `{ channelId, deviceId, haltReason, haltSeq, haltEffectiveAt, handoffDone, quietUntil }`, để phần nền biết lần dừng hiện hành khi phản hồi trước bị mất. `handoffDone` là việc **thiết bị này** đã bàn giao.

Không có endpoint đặt dừng riêng. Dừng chỉ được đặt bởi `result` (`zalo-error`, `unknown`), bởi `expired` ở bước 3, và bởi `handoff`.

**Đặt dừng:** `HaltReason = reason`, `HaltSeq += 1`, `HaltAt = now`. Từ lúc đó, bước 2 của `POST active-calls` chặn mọi giấy phép mới. Lượt đang mở (nếu có) theo I2.

**Dữ liệu có sẵn lúc migration.** Thiết bị đã bị thu hồi **trước** khi backend mới chạy không đi qua quy tắc "thu hồi thiết bị chưa bàn giao" bên dưới, nhưng có thể đã chạy 1.3. Vì vậy migration, trong chính nó:
- với mỗi kênh có ít nhất một thiết bị đã có `RevokedAt` lúc migration chạy: tạo dòng state với `HaltReason = 'chua-ban-giao'`, `HaltSeq = 1`, `HaltAt = now()`, và `LegacyQuietUntil` theo cùng công thức như `hadLegacy = true` (A, mục 3), tính bằng `now()` của PostgreSQL lúc migration chạy và giờ `Asia/Ho_Chi_Minh`;
- các kênh khác: không tạo gì (thiết bị chưa thu hồi sẽ tự bàn giao).

**Sửa store hiện có:**
- `RevokeDeviceAsync`: mở transaction, khoá hàng kênh của thiết bị, rồi cập nhật.
- **Thu hồi thiết bị chưa bàn giao.** Ở **mọi** đường thu hồi thiết bị (`RevokeDeviceAsync`, `DisconnectAsync`, và `PairAsync` nếu nó thu hồi thiết bị cũ), trong cùng transaction đã khoá kênh: với mỗi thiết bị bị thu hồi mà chưa có dòng `ZaloPersonalHandoffs`:
  - đặt dừng `chua-ban-giao` (giữ nguyên nếu đã có dừng);
  - cập nhật `LegacyQuietUntil` theo cùng công thức như `hadLegacy = true`.
  - Lý do: bằng chứng 1.3 của thiết bị đó có thể không bao giờ tới được CRM. Coi như nó có lỗi và từng chạy 1.3.
- `PairAsync`: với kênh đã có, khoá hàng kênh **trước khi** đọc hoặc kích hoạt lại (reload kênh sau khoá).
- Ngắt kênh **không** xoá sổ hay state, nên ghép lại cùng UID (dùng lại đúng kênh) vẫn thấy dừng và hạn mức.

### B. Hook và cầu nối

**B1. Dữ liệu cần trong trang.** Chỉ nằm trong bộ nhớ trang, không bao giờ được phát ra.

- `groupKey` (zpw_enk) và `groupMap` đã có.
- Thêm:
  - `cloudBase = C.cloudBase(groupMap)`: lấy `group_cloud_message[0]`, cùng quy tắc `groupHostOk` (https, zalo.me hoặc *.zalo.me);
  - `imei`: đọc tham số `imei` của URL `getLoginInfo` trong `performance.getEntriesByType('resource')`, giống cách `versionOf` đang làm.
- Báo kỹ thuật chỉ có hai cờ `coImei` và `coDiaChiLichSu`, lấy qua dry run.
- **Danh sách ẩn gắn với UID chủ, do hook gắn.**
  - Hook giữ `hidden` cùng `hiddenOwner`. Trong `readObject`, UID được cập nhật **trước** (dòng `found.loginUid` hiện có), rồi mới đọc `found.hidden`; `hiddenOwner = ownUid()` tại lúc đó.
  - `ownUid()` rỗng → giữ danh sách ở `pendingHidden` (chưa có chủ), **không phát**.
  - **Lần xác định chủ đầu tiên** của tài liệu (UID từ rỗng thành A): nếu có `pendingHidden` mà chưa có `hidden` mới hơn, gắn nó đúng một lần: `hidden = pendingHidden`, `hiddenOwner = A`, xoá `pendingHidden`; rồi phát `account` trước, `hidden` sau.
  - **Đổi chủ** (UID từ A khác rỗng sang B): huỷ `hidden`, `hiddenOwner` và `pendingHidden`.
  - Khi `loginUid` đổi: `hidden = null`, `hiddenOwner = null`, xoá bản chuẩn bị. Nếu cùng object có cả UID mới lẫn `hidden`, danh sách đó thuộc UID mới.
  - Sự kiện là `{ kind: 'hidden', ownerUid, ids }`. `announce()` phát `account` **trước** `hidden`, và chỉ phát `hidden` khi `hiddenOwner === ownUid()`.
  - Phần nền chỉ áp `hidden` khi `ownerUid` bằng `pairedUid` hiện tại. Thiếu `ownerUid` → bỏ. Danh sách ẩn của UID khác không bao giờ thay danh sách của UID đang ghép.
- **Kiểm nhiều tab trong trang.**
  - Mỗi hook mở `new BroadcastChannel('crm-zalo-hook-v1')` với `docId` ngẫu nhiên.
  - Hook gửi `{ hello: docId }` ngay khi khởi động (hook chạy ở `document_start`, trước mã của Zalo), rồi gửi lại mỗi 5 giây.
  - Nhận tin của `docId` khác → `otherDocAt = performance.now()`.
  - `prepare` và `fire` từ chối `nhieu-tab` khi `otherDocAt` trong vòng 20 giây gần nhất. Lần kiểm ở `fire` là đồng bộ, cùng nhóm kiểm ngay trước `fetch`.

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
    - lại toàn bộ danh sách trước phát, với `hidden`, `hiddenOwner`, `ownUid()` và `otherDocAt` hiện tại.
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
  - `chua-biet-chat-an` (`hidden` null, hoặc `hiddenOwner !== ownUid()`);
  - `nhieu-tab`;
  - `chat-an` (`groupId` nằm trong `hidden`);
  - `qua-som` (`lastActiveAt` chung, dưới 30 giây);
  - `khong-co-khoa`, `khong-co-dia-chi`, `khong-co-imei`, `khong-ro-phien-ban`;
  - `dang-chay` (một lời gọi khác của hook đang chạy);
  - `khac-ban-chuan-bi` (`fire` với nonce không khớp);
  - `het-han`.
- **Phát.**
  - Ghi `lastActiveAt`, đánh dấu nonce đã dùng.
  - `GET ${cloudBase}/api/cm/${isOld ? 'getoldv2' : 'getrecentv2'}?zpw_ver&zpw_type&params=<AES>&nretry=0`, gọi bằng `nativeFetch`, `credentials: 'include'`, `redirect: 'error'`, timeout 15 giây.
  - `redirect: 'error'` áp cho **cả** getmg-v2 của tên nhóm (sửa lời gọi hiện có ở `hook.js`). Mọi lỗi sau khi `fetch` đã bắt đầu, kể cả lỗi do chuyển hướng, là `loi-mang` → `unknown` → dừng (C3.5). Một giấy phép sinh tối đa một request HTTP.
  - `params` = `{ groupId, globalMsgId: cursor ?? '0', count: 50, msgIds: [], imei, src: cursor ? 3 : 1 }`, theo đúng zca-js.
- **Ba lớp phản hồi** (theo `utils.resolve` và `getCloudMessage` của zca-js):
  - **L1:** văn bản HTTP `{ error_code, error_message, data: <chuỗi mã hoá> }`;
  - **L2:** `data` giải mã thành văn bản `{ error_code, data }`;
  - **L3:** `data` của L2 là object, **hoặc** chuỗi JSON. Nội dung `{ error, groupMsgs, lastMsgId, hasMore, isOld, isFiltered, ... }`.
  - Mỗi lớp được kiểm mã lỗi trước khi đọc lớp kế.
  - `lastMsgId` được đọc bằng `C.rawStringField` trên **văn bản** của L3: nếu L3 là chuỗi thì là chính chuỗi đó, nếu là object thì là văn bản L2 với đường dẫn `['data', 'lastMsgId']`.
- **Kết quả sau phát** (`phase: 'sau-phat'`), đọc bằng `C.readCloudPage(key, responseText, groupId, uid)`, với `uid` là UID đã chụp ở `prepare` (không phải `ownUid()` lúc phản hồi về):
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
    - `messages`: tin đã chuẩn hoá bằng `eventsFromPayload({ groupMsgs }, uid)` với `uid` đã chụp ở `prepare`. Kết quả gắn cùng `uid` đó làm chủ;
    - `next`: `lastMsgId` **chỉ khi** trong văn bản JSON gốc nó là **chuỗi** khớp `^\d{1,30}$`, ngược lại là `null`. Dùng `C.rawStringField(text, 'lastMsgId')`, một bộ quét token JSON nhỏ, không dùng regex trên toàn văn bản;
    - các cờ `hasMore`, `isOld`, `isFiltered`, mỗi cờ là `0` hoặc `1`;
    - `count`.
  - Response của hook dùng `nativeParse`, không đi qua proxy `JSON.parse`, nên không sinh bản sao thụ động.
- **Tên nhóm** dùng cùng khung `prepare`/`fire`, cùng danh sách `truoc-phat` (thay `chat-an` bằng "một id nằm trong `hidden`", so theo mã chuẩn), và cùng cách phân loại `sau-phat`. Phần đọc tên giữ như 1.3.0.

**B3. Cầu nối.**

- Chuyển lệnh và kết quả: `{ ok, reason, phase, errorCode, count, messages, next, hasMore, isOld, isFiltered }`.
- **Chủ của sự kiện (`ownerUid`) do hook gắn, theo thời điểm dữ liệu vào trang**, không theo thời điểm phát:
  - frame socket: chụp `ownUid()` lúc frame vào `enqueue`, truyền giá trị đó cho `eventsFromSocket` và gắn vào sự kiện, kể cả khi giải mã xong sau một lần `await`;
  - `JSON.parse`/Worker: **cùng một UID** quyết định cả `ownerUid` lẫn `senderId`/`isSelf`. Sửa `C.readShape(value, fallbackUid)`: nếu chính object có `loginUid`, dùng nó làm UID chuẩn hoá mọi tin trong object; nếu không thì dùng `fallbackUid` (= `ownUid()` trước khi áp object). `readShape` trả kèm `uid` đã dùng; `readObject` gắn đúng UID đó làm `ownerUid` của sự kiện `messages`;
  - kết quả `prepare`/`fire`: dùng `uid` của lệnh `prepare`. Hook đọc tên nhóm từ phản hồi getmg-v2 bằng `uid` đó, không qua `readObject`;
  - `groups` tích luỹ trong hook được xoá khi `loginUid` đổi, như `hidden`.
- **Cầu nối:**
  - sự kiện có `ownerUid` → giữ nguyên giá trị đó qua mọi lần thử lại `deliver()`;
  - sự kiện **chưa** có `ownerUid` (hook chưa biết UID, ví dụ ngay khi trang vừa tải) → đưa vào `waiting` như 1.3.0, và được gắn UID đầu tiên mà cầu nối biết, đúng như 1.3.0 đang làm. Sau khi gắn thì giữ nguyên;
  - sửa `deliver()` (`bridge.js`): không đọc lại `uid` khi gửi hay khi thử lại, mà dùng giá trị đã gắn;
  - mỗi sự kiện kèm `docId` và `docOrigin = performance.timeOrigin` của tài liệu (tài liệu tải sau có `timeOrigin` lớn hơn).
- **Phần nền, trong khoá:**
  - `tabDocs[tabId] = { docId, docOrigin }` (`storage.session`), chỉ được thay khi `docOrigin` mới **lớn hơn** giá trị đang giữ. Một `hook-ready` của tài liệu cũ tới muộn không thể đưa `tabDocs` quay lại;
  - khi `tabDocs[tabId]` đổi sang tài liệu mới, trạng thái "đã biết danh sách ẩn" của tab đó bị xoá cho tới khi tài liệu mới gửi `hidden`;
  - `hidden` chỉ được nhận, và tab chỉ được đánh dấu đã biết danh sách ẩn, khi `docId === tabDocs[tabId].docId` **và** `ownerUid === pairedUid`;
  - **Phát lại sau khi ghép:** khi `pair()` thành công (và khi phần nền khởi động mà đã ghép), phần nền gửi lệnh `replay` tới tài liệu chính của mọi tab Zalo (`frameId: 0`). Cầu nối chuyển lệnh cho hook, hook chạy `announce()` (phát lại `account` rồi `hidden` đang giữ, kèm `ownerUid`). Các sự kiện phát lại đi qua đúng các kiểm `docId`/`ownerUid` ở trên. Nhờ vậy danh sách ẩn đã có trước lúc ghép không bị mất, kể cả khi Zalo không tự phát lại;
  - **Khôi phục lựa chọn khi ghép phải chờ danh sách ẩn.** Sửa `pair()` (`background.js`, nhánh `GET chats` hiện bỏ kết quả khi chưa biết danh sách ẩn): kết quả `GET chats` được giữ ở `pairRestore = { link, chats }` (storage.local) thay vì bị bỏ. Khi `pairRestore` còn đó:
    - `onMessages()` chỉ đưa tin vào bộ đệm `held` hiện có; không gọi `includeChats`, không `PUT chats`, không ghi queue;
    - khi phần nền nhận `hidden` hợp lệ của tài liệu hiện hành và `pairedUid` (theo các kiểm ở trên), trong **cùng** lần giữ khoá: áp `pairRestore.chats` đã lọc chat ẩn làm `selectedChats` (giữ nguyên `SelectedAt` phía CRM vì không PUT), xoá `pairRestore`, rồi mới giải phóng `held` theo đường thường;
    - `pairRestore.link` khác liên kết hiện tại → bỏ.
  - `messages`, `groups` có UID đã gắn khác `pairedUid` → bỏ, như quy tắc lọc theo UID hiện có.
- **Giới hạn kích thước:** `messages` tối đa 50 **chỉ** áp cho kết quả `fire` của lịch sử. Sự kiện thụ động giữ giới hạn của 1.3.0. `reason` theo enum.
- `hookReady` sai → `chua-co-hook` với `truoc-phat`, và không phát lệnh.
- Đã phát lệnh `fire` mà quá 20 giây không có kết quả → `khong-ro` với `sau-phat`. Lệnh `prepare` hết giờ → `chua-co-hook`, `truoc-phat`, vì `prepare` không bao giờ phát.
- **Bỏ** lệnh `request-old` ở cả hook, cầu nối và phần nền.

### C. Phần nền

**C1. Trạng thái.**

- `storage.local`:
  - `activeRun`: `{ runId, task, phase: 'preparing'|'reserving'|'sending', cancelled, nonce, link, uid, tabId, docId, groupId, crmThreadId | ids, startedAt }`. Đây là **một ô dùng chung**, thay cho `probeRun` và `nameRun`. `link` = `crmOrigin` + `pairedUid` + dấu vân tay `deviceToken` (SHA-256, 8 byte đầu), chụp lúc mở lượt. Mọi giá trị này đều có sẵn trong storage của 1.3, không cần `channelId`.
  - `pendingReports`: danh sách `{ link, nonce, outcome, errorCode }`. Chỉ gửi khi `link` khớp liên kết hiện tại. Liên kết đã đổi (401, ghép lại) thì bỏ mục đó; khi đó CRM sẽ tự `expired` và dừng kênh cũ, đúng hướng an toàn.
  - `handoffs`: map theo `link`, mỗi mục `{ hadLegacy, haltReason, done }`. **Bàn giao là việc của từng thiết bị (từng token).**
    - Mục của liên kết lúc di trú được ghi **ngay** trong C7, trước mọi lời gọi mạng, với bằng chứng 1.3.
    - Mỗi liên kết mới ghép sau đó có mục riêng `{ hadLegacy: false }`, ghi ngay khi ghép.
    - Một mục **chỉ** được gửi bằng đúng token của `link` đó. Không bao giờ gửi bằng token khác, nên bằng chứng không thể sang kênh hay thiết bị khác.
    - **Nút "Ngắt" trong popup chỉ xoá dữ liệu cục bộ** (`disconnect()` hiện có không gọi CRM), nên thiết bị cũ vẫn chưa bị thu hồi ở CRM. Trước khi xoá, nếu mục bàn giao của liên kết hiện tại chưa `done`, phần nền thử gửi nó **một lần** (timeout 5 giây); thành công hay thất bại đều ngắt tiếp.
    - Khi liên kết đổi (ngắt, 401, ghép lại), mục của liên kết cũ bị bỏ. Bằng chứng không mất, vì:
      - thiết bị cũ chưa bàn giao và chưa bị thu hồi → kênh đó nhận `cho-ban-giao` (0 giấy phép) cho tới khi admin thu hồi thiết bị cũ trong CRM;
      - khi admin thu hồi → quy tắc "thu hồi thiết bị chưa bàn giao" (A) đặt dừng `chua-ban-giao` và `LegacyQuietUntil`;
      - 401 nghĩa là thiết bị đã bị thu hồi ở CRM → quy tắc đó đã chạy.
    - Popup hiện "Chờ các máy khác cập nhật — nếu máy cũ không còn dùng, hãy thu hồi nó trong CRM" khi nhận `cho-ban-giao`.
    - Sau mỗi lần ghép, phần nền gọi `GET active-calls/state` để biết `handoffDone` của thiết bị mới và dừng hiện hành của kênh.
  - `activeHalt`: `{ link, reason, haltSeq | null } | null`. Nếu `haltSeq` là null, gọi `GET active-calls/state` để lấy.
    - `activeHalt.link` khác liên kết hiện tại → coi như không có, và xoá khi gặp. Sau khi ghép, phần nền gọi `state` để lấy dừng của kênh mới.
  - `nextActiveAt`.
  - `history`: `{ uid, status: 'idle'|'running'|'paused'|'done', reason, eligibleAt }`.
  - `migratedTo`.
  - `activeRun` và `pendingReports` được **giữ** qua `disconnect()` và 401 (thêm vào danh sách khoá được giữ, cùng `observed`, `stats`, `callLog`). Chỉ bảng C4b được quyền giải phóng ô.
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
- Mỗi lựa chọn có hai mã:
  - `crmThreadId`: `threadId` **chính xác** của lựa chọn trong CRM (có thể là `g123` hoặc `123`);
  - `groupId = C.canonicalGroupId(crmThreadId)`, dùng cho params, ngân sách (`historyGroups`, `historyCount`, `historyIds` đều khoá theo `groupId`) và kiểm ẩn.
- Hai lựa chọn có cùng `groupId` → nhóm `done` với `trung-ma`, 0 lời gọi. Ghi trong báo kỹ thuật.
- Thứ tự theo `groupId` tăng dần.
- Lịch sử **không** gọi `includeChats` và không học thêm chat, nên mọi tin nhận về thuộc nhóm đã được chọn.

**C3. Một lượt chủ động** (`group-history` hoặc `group-names`). Mọi bước đọc rồi ghi đều nằm trong `locked()`.

0. **Trước mọi việc:**
   - di trú (C7);
   - gửi lại `handoff` nếu chưa xong, và `pendingReports` của liên kết hiện tại (idempotent; 404 hoặc `da-co-ket-qua` thì bỏ khỏi danh sách; mục của liên kết khác thì bỏ).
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
   - `queue` không còn dòng `lane: 'history'`;
   - **còn chỗ:** số dòng `queue` hiện có `<= 1.950`, để trang 50 tin vừa vặn trong ngưỡng 2.000. Không đạt → không mở lượt, thử lại ở nhịp sau.
   Đủ điều kiện ("điều kiện mở lượt") thì ghi `activeRun` ở pha `preparing`, chụp `link`, `uid`, `tabId`, `docId`, nhóm, rồi đặt `liveRunId`.
2. **Chuẩn bị.** Gửi `prepare` tới tab.
   - **Mọi callback của `prepare` kiểm chủ trước:** `activeRun.runId === runId`, `nonce` khớp, pha là `preparing`, liên kết chưa đổi. Sai → bỏ callback, **không** sửa `activeRun`, lịch sử hay báo cáo.
   - Kết quả khác `san-sang` → `activeRun = null`. Lịch sử `paused` với lý do đó, trừ `qua-som`/`dang-chay`, hai lý do này chỉ đặt `nextActiveAt` thêm 60 giây.
   - `san-sang` → kiểm **Q1** (dưới đây) rồi chuyển sang `reserving`.
3. **Giữ chỗ.** Gọi `reserveCall()` ngoài khoá; hàm này đọc status và `json.data` cả khi `success` là false. Phản hồi được xử lý trong khoá theo bảng C4.
4. **Đạt** (200 hợp lệ và Q1 đạt, trong cùng lần giữ khoá):
   1. Chỉ với lịch sử: transaction IndexedDB `historyGroups.calls += 1`.
   2. Ghi `storage.local`: `callLog.calls += now`, `nextActiveAt` (jitter lấy một lần), `phase: 'sending'`.
   3. **Xác nhận tab lần cuối**, sau khi bước 1–2 đã ghi xong và ngay trước khi gửi: `chrome.tabs.query` trên mẫu URL Zalo phải trả đúng một tab, là `tabId` đã chụp, và `tabDocs[tabId] === docId`. Sai → không gửi `fire`; chốt `not-sent` theo cùng cách như kết quả `truoc-phat` (`calls` đã tăng giữ nguyên, bảo thủ).
   4. Gửi `fire { nonce, ttlMs }` tới đúng `tabId`.

**Ba câu hỏi tách riêng.** Mỗi câu kiểm trong khoá, sau lần chờ tương ứng.

- **Q1. Được phát tiếp không?** Kiểm sau `prepare` và sau 200, ngay trước khi gửi `fire`. Tất cả phải đúng:
  - `activeRun.runId === runId`, `nonce` khớp, pha đúng như mong đợi, `!cancelled`;
  - `link` và `uid` hiện tại bằng giá trị đã chụp;
  - `activeHalt` của liên kết hiện tại là null;
  - vẫn có **đúng một** tab Zalo, và đó vẫn là `tabId`/`docId` đã chụp;
  - lịch sử: nhóm vẫn thoả C2 **với `calls` trước khi tăng**; tên nhóm: mọi id vẫn không ẩn;
  - với lịch sử: `history.status === 'running'`.
  - **Không** bao gồm điều kiện `activeRun` là null của bước 1.
  - Ở lần kiểm sau 200, bước C3.4.1 (tăng `calls`) và C3.4.2 chạy trong **cùng** lần giữ khoá với Q1, rồi chỉ còn lần xác nhận tab C3.4.3 trước khi gửi `fire`, không có lần chờ nào khác.
- **Q2. Kết quả có thuộc lượt đang chờ không?** Kiểm khi kết quả `fire` về: `activeRun.runId === runId`, `nonce` khớp, pha là `sending`.
  - Sai → bỏ kết quả, không làm gì nữa.
  - Đúng → chốt outcome đúng một lần theo bảng C3.5, **bất kể** nhóm còn đủ điều kiện hay không. Ví dụ: nhóm vừa bị ẩn sau khi phát mà Zalo trả `-69` → vẫn `zalo-error` và dừng.
- **Tiến độ luôn được chốt.** Với mọi trang `da-gui` hợp lệ của đúng lượt và liên kết chưa đổi, C5 **luôn** chạy, kể cả trang có 0 bản ghi hoặc khi Q3 sai. Q3 chỉ quyết định bước 1–3 của C5 (ghi tin). Bước 4–5 (cập nhật `historyGroups`, ghi `historyDone[nonce]`) luôn chạy.
- **Q3. Được ghi tin không?** Chỉ hỏi khi outcome là `done`. Tất cả phải đúng:
  - `link` và `uid` hiện tại bằng giá trị đã chụp;
  - nhóm vẫn được chọn với đúng `crmThreadId` và vẫn không ẩn;
  - `historyDone[nonce]` chưa có.
  - **Không** kiểm `calls < 2` hay `historyCount`; C5 tự áp trần.
  - Sai → outcome vẫn là `done`, không ghi tin nào (bỏ cả trang), nhưng tiến độ vẫn được chốt.
5. **Kết quả, cùng một bảng cho cả hai tác vụ:**

| Kết quả | Báo CRM | Xử lý |
|---|---|---|
| `truoc-phat` với lý do thuộc danh sách đóng | `not-sent` | Lịch sử `paused` với lý do đó, trừ `qua-som`/`dang-chay`, hai lý do này chỉ đặt `nextActiveAt = now + 60 giây`. Tên nhóm như 1.3.0. |
| `sau-phat` + `da-gui` | `done` | Lịch sử: nhận tin (C5). Tên nhóm: như 1.3.0. |
| `sau-phat` + `loi-zalo` | `zalo-error` (kèm mã) | `activeHalt` với `loi-zalo-<mã>`. |
| Mọi trường hợp khác: `sau-phat` khác ở trên, `khong-ro`, `sendMessage` reject, ngoại lệ, kết quả sai dạng | `unknown` | `activeHalt` với `khong-ro-ket-qua`. |

   Kết quả `fire` được chốt theo Q2, rồi Q3, rồi bảng C4b (hàng "kết quả `fire` về").

   Trong **một lần ghi** `storage.local`: `activeRun = null`, đẩy báo cáo (kèm `link` đã chụp) vào `pendingReports`, và `activeHalt` (kèm `link`) nếu có và liên kết chưa đổi. Sau đó mới gửi báo cáo.
   - `haltSeq` lấy từ phản hồi `result`, vốn luôn kèm trạng thái hiện hành. Nếu phản hồi mất thì lấy qua `GET active-calls/state`.

**C4. Phản hồi giữ chỗ.** Mọi nhánh đều kiểm trước: `activeRun?.runId === runId`, `nonce` khớp, pha là `reserving`, và liên kết chưa đổi. Không khớp thì không sửa `activeRun`, lịch sử hay `activeHalt`.
- Nếu là 200 không khớp: đẩy `not-sent` của **chính nonce đó**, kèm `link` mà `reserveCall()` đã chụp, và chỉ khi `link` đó bằng liên kết hiện tại (nếu không thì bỏ; CRM tự `expired`).
- **Vì sao `not-sent` là đúng:** `fire` của nonce N chỉ có thể được gửi từ chính handler 200 của N, sau Q1 và C3.4.3, trong cùng chuỗi xử lý. Mỗi nonce chỉ có một handler 200. Handler đó đã thấy không khớp và dừng, nên N chắc chắn chưa được giao `fire`.

| Phản hồi | `cancelled` | Xử lý |
|---|---|---|
| 200, `ttlMs` từ 1.000 tới 10.000 | sai, và Q1 đạt | Sang C3.4. |
| 200 | đúng, hoặc Q1 hỏng | `activeRun = null`, đẩy `not-sent`. |
| 409 `cho-ban-giao` | bất kỳ | `activeRun = null`, `nextActiveAt = now + 5 phút`. Popup hiện "Chờ các máy khác cập nhật". |
| 409 `qua-som`, `dang-co-luot`, `het-han-gio`, `het-han-ngay` | bất kỳ | `activeRun = null`, `nextActiveAt = now + retryAfterMs`. |
| 409 `khong-phai-may-chinh` | bất kỳ | `activeRun = null`. Lịch sử `paused` với `may-khac-dang-chay`. |
| 409 `dung-an-toan` | bất kỳ | `activeRun = null`, `activeHalt = { link, reason: haltReason, haltSeq }`. |
| 409 `da-dung`, lỗi mạng, 5xx, dữ liệu sai dạng | bất kỳ | `activeRun = null`, `nextActiveAt = now + 60 giây`. |
| 401 | bất kỳ | Theo bảng C4b, rồi nhánh 401. |

**C4b. Bảng chuyển trạng thái duy nhất của `activeRun`.** Mọi nhánh (401, ngắt kênh, ghép, kết quả `fire`, thức dậy) đều đi qua bảng này, trong khoá. Không nơi nào khác được xoá `activeRun`.

| Sự kiện | Pha | Xử lý |
|---|---|---|
| 401 hoặc ngắt kênh | `preparing` | `activeRun = null`. |
| 401 hoặc ngắt kênh | `reserving` | `activeRun = null`. Không đẩy báo cáo (token không còn dùng được). Nếu CRM đã cấp, lượt đó sẽ `expired` và dừng kênh cũ: đúng hướng an toàn. |
| 401 hoặc ngắt kênh | `sending` | **Giữ nguyên** ô. Đợi kết quả `fire` hoặc thức dậy. |
| Kết quả `fire` về, Q2 đạt | `sending` | Liên kết hiện tại **bằng** `activeRun.link`: chốt như C3.5. Liên kết **khác** (kể cả khi chưa ghép, hoặc đã ghép UID khác): `activeRun = null`, không ghi tin, không đẩy báo cáo, không đụng `activeHalt`, queue hay bộ đếm của liên kết hiện tại. CRM của liên kết cũ tự `expired` và dừng kênh đó. |
| Thức dậy (`runId !== liveRunId`) | `preparing` | `activeRun = null`. |
| Thức dậy | `reserving` | `activeRun = null`. Liên kết chưa đổi → đẩy `not-sent` (kèm `link`). |
| Thức dậy | `sending` | Xét liên kết **trước**. Liên kết đã đổi → chỉ `activeRun = null`. Liên kết chưa đổi: có `historyDone[nonce]` (tra bằng `uid` đã chụp) → hoàn tất như `done`; nếu không → `activeHalt { link, khong-ro-ket-qua }` và đẩy `unknown`. |

- Không lượt nào mới được mở khi ô chưa trống. Mở lượt chỉ dựa vào liên kết **hiện tại**.

- **"Tạm dừng" ở pha `reserving`:** đặt `cancelled = true` và lịch sử `paused`. Ô `activeRun` chỉ được giải phóng bởi phản hồi của chính nó, hoặc bởi bước thức dậy. Vì vậy "Tiếp tục" chỉ tạo lượt mới sau khi ô trống.
- **Pha `sending`:** không huỷ. Việc tạm dừng chỉ có hiệu lực sau khi có kết quả.

**C5. Nhận tin lịch sử.** Một transaction IndexedDB phủ `queue`, `seen`, `historyGroups`, `historyCount`, `historyIds`, `historyDone`.

1. Lọc tin:
   - bỏ chat ẩn;
   - bỏ tin không thuộc `groupId`;
   - bỏ bản trùng `(messageId, type)`.
2. Duyệt **theo thứ tự trong phản hồi**, tức từ mới tới cũ như Zalo trả:
   - tin thu hồi → **không** tính vào trần `historyCount`, nhưng vẫn là dòng mới từ trang cloud: `put` với `lane: 'history'` và tính vào phép kiểm 2.000 (bước 3). Nếu cùng khoá đã có dòng thụ động trong `queue` thì giữ dòng đó và lane của nó;
   - tin thường đã có trong `historyIds` → bỏ qua;
   - `historyCount >= 100` → đếm `overCap`;
   - còn lại → `put` vào `queue` với `lane: 'history'` (nếu chưa có trong `queue` hoặc `seen`), ghi `historyIds`, tăng `historyCount`.
   - Mọi tin được ghi với `threadId = activeRun.crmThreadId` (mã chính xác của lựa chọn CRM), sau khi đã xác minh `idTo` chuẩn hoá bằng `groupId`. Nhờ vậy CRM tìm đúng hội thoại cũ và `SelectedAt` không đổi.
3. **Kiểm dung lượng trong chính transaction:** nếu `số dòng queue hiện có + số dòng thực sự thêm > 2.000` thì `abort` transaction. Ca này chỉ xảy ra khi tin thụ động tới thêm trong lúc HTTP đang chờ (vì C3.1 đã đòi `<= 1.950`). **Kết cục duy nhất:**
   - sau `abort`, một transaction riêng ghi `historyDone[nonce]` và `historyGroups[uid, groupId] = { done: true, doneReason: 'hang-doi-day', boTrang: count }`. Nhóm đó **kết thúc**, không hỏi lại trang này; các tin của trang không vào queue;
   - outcome báo CRM là `done` (Zalo đã trả lời hợp lệ);
   - lịch sử vẫn `running` và chuyển sang nhóm kế khi queue có chỗ;
   - worker chết trước khi ghi xong transaction riêng → nhánh thức dậy ở `sending` không thấy `historyDone[nonce]` → `unknown` như hiện có;
   - số tin bị bỏ được cộng vào khoá báo kỹ thuật `tinBoDoDay`.
   - **Sửa `prune()`:** quy tắc hết tuổi (`cutoff`) giữ nguyên. Khi vượt `MAX_QUEUE`, loại dòng `lane: 'history'` (cũ nhất trước) **trước**, rồi mới tới dòng thụ động như hiện nay.
     - Việc chọn và xoá diễn ra trong **cùng một** transaction `readwrite`, đọc `lane` của dòng ngay trong transaction đó, không dùng ảnh chụp đọc trước.
   - **Sửa `onMessages()` (đường thụ động):** trong transaction hiện có (`background.js:311–320`), khi tìm thấy dòng cùng khoá trong `queue` mà dòng đó có `lane: 'history'`, `put` lại dòng với `lane` bỏ đi (thành dòng thụ động). Nhờ vậy một tin vừa tới qua socket không bị `prune()` xoá như dòng lịch sử.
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
- **Tin thu hồi chờ tin gốc.** Trong `sendQueue()`, **trước** khi tạo `due` (`background.js:505`):
  - lấy tập `messageId` của mọi dòng **không phải** thu hồi trong `queue` cùng UID (không lọc theo `nextAttempt`);
  - dòng thu hồi có `messageId` trong tập đó là **dòng bị giữ**, bị loại khỏi `wanted.sendable` trước mọi bước sau;
  - nếu sau khi loại không còn dòng nào gửi được: không POST, không gọi `finishRows`, không đếm vào bỏ; hẹn chạy lại ở `min(nextAttempt)` của các tin gốc liên quan;
  - dòng bị giữ không bao giờ đi vào nhánh "một tin quá lớn" ở dòng 513. Nhánh đó chỉ xét dòng có trong `due`.
  - `C.makeBatches` không đổi.
- **Sửa `postpone()`** (`background.js`, hàm hoãn dòng khi CRM trả `not-selected` hoặc lỗi tạm): lấy dòng từ `event.target.result` (bản hiện hành trong DB) và chỉ cập nhật `attempts`, `nextAttempt`. Không `put` từ ảnh chụp trước POST. Nhờ vậy `lane` đã được nâng thành thụ động trong lúc chờ POST không bị trả về `history`. Các chỗ khác ghi lại dòng sau khi chờ cũng theo quy tắc này.

**C6. Phần nền thức dậy:** theo bảng C4b.

**C7. Di trú, chạy trước mọi runner.** Lặp lại cho tới khi xong; ghi `migratedTo: '1.4.0'` cuối cùng.

1. **Bằng chứng 1.3:**
   - `probeRun` khác null;
   - `probe.status === 'paused'` với lý do **không** thuộc nhóm trước phát của 1.3 (`khong-co-tab`, `khac-trang`, `qua-som`, `khong-co-socket`, `khac-socket`, `sai-lenh`);
   - `nameRun.phase === 'sending'`;
   - `groupNames.status === 'paused'` với lý do **không** thuộc `khong-co-khoa`, `khong-co-dia-chi`, `khong-ro-phien-ban`, `dang-chay`.
   Có một trong các dấu hiệu trên → `activeHalt` (kèm `link`) với `di-tru-<lý do>`, và `handoff.haltReason` giữ lý do đó.
2. `handoff.hadLegacy = true` nếu storage có bất kỳ dấu vết 1.3 nào (`probe`, `probeRun`, `nameRun`, `groupNames`, hoặc `callLog.calls` khác rỗng); ngược lại `false`.
3. **Bàn giao:** `POST active-calls/handoff { hadLegacy, haltReason }` bằng đúng token của mục. Thành công → `done = true`. Lỗi → thử lại ở nhịp sau (C3.0). Liên kết đổi trước khi xong → theo quy tắc `handoffs` ở C1.
   - Chưa ghép lúc di trú → không có mục nào cần gửi; bằng chứng 1.3 chỉ dùng cho `activeHalt` cục bộ và `hadLegacy` của liên kết ghép đầu tiên **trên cùng UID** với `pairedUid` cũ.
4. Xoá `probe`, `probeRun`, `nameRun`. Đặt `history = idle`, `eligibleAt = now + 2 phút`.
5. CRM chỉ cấp giấy phép khi **mọi** thiết bị chưa thu hồi của kênh đã bàn giao, và đã qua `LegacyQuietUntil` (A, bước 0). Trước lúc đó, mọi lượt đều nhận `cho-ban-giao`, nên có 0 giấy phép và 0 lời gọi Zalo.

Giữ `callLog` cục bộ; điều kiện C3.1 vẫn kiểm `C.nextCallAt(callLog)`.

**C8. Bắt đầu, tạm dừng, tiếp tục.**

- **Tự bắt đầu** khi:
  - `migratedTo === '1.4.0'` và `handoff.done`;
  - đã ghép nối;
  - `history.status === 'idle'`;
  - không có `activeHalt`;
  - `now >= eligibleAt`.
- **Hai lệnh khác nhau trong popup:**
  - **"Gỡ dừng an toàn"**, chỉ hiện khi có `activeHalt` của liên kết hiện tại. Popup gửi `{ type: 'halt-clear', link, haltSeq }` với đúng `link` và `haltSeq` **đang hiển thị**. Nút bị tắt khi `haltSeq` chưa biết.
    - Phần nền, trong khoá:
      1. `activeHalt` null, hoặc `activeHalt.link !== link`, hoặc liên kết hiện tại `!== link`, hoặc `activeHalt.haltSeq !== haltSeq` → không gỡ, chỉ cập nhật popup.
      2. Nếu khớp → gọi `halt/clear` với `haltSeq` đó, bằng token của `link` đó.
      3. Khi có phản hồi, kiểm lại trong khoá: liên kết hiện tại vẫn là `link` và `activeHalt` vẫn là `{ link, haltSeq }`. Đúng thì mới xoá `activeHalt`.
         - 409 `dung-moi` → đặt `activeHalt` theo lần dừng mới (cùng `link`).
         - 409 `khong-dung` → xoá `activeHalt`.
         - Lỗi khác → giữ dừng.
  - **"Tiếp tục"**, chỉ hiện khi **không** có `activeHalt` và lịch sử `paused`. Gửi `{ type: 'history-resume' }`. Phần nền chuyển lịch sử sang `running`, không gọi CRM.
- **401 và ngắt kênh:**
  - theo nhánh hiện có;
  - thêm: `activeRun` theo bảng C4b; giữ `pendingReports` (mục của liên kết cũ sẽ bị bỏ khi gặp);
  - **không** xoá bốn store lịch sử.
- **Tên nhóm** đi qua C3. Nút "Thử lấy tên nhóm" bị tắt khi có `activeHalt`.

**C9. Báo kỹ thuật và popup.**

- `thuTinCu` được thay bằng `lichSu`, với **đúng** các khoá sau:
  - `trangThai`, `lyDo`, `dungChung`;
  - `soNhomCan`, `soNhomXong`, `soLuot`, `tinDaNhan`, `tinVuotMuc`, `tinBoDoDay`;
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
  "Gỡ dừng an toàn" với `link` và `haltSeq` đúng → chạy tiếp.
  - Popup hiển thị lần dừng 7, phần nền đã sang lần 8, bấm nút cũ → lần 8 còn nguyên, 0 lần phát.
  - Hai kênh A và B cùng có `haltSeq = 1`. Popup và phản hồi `clear` cũ của A được giữ qua lúc ghép B → B vẫn dừng, 0 lần phát.
  - "Tiếp tục" khi không có dừng → không gọi `halt/clear`.
  - **Dừng trong lúc giấy phép còn hạn:** giữ `fire` của máy B sau 200; máy C mới ghép gửi `handoff` có `haltReason`; thả `fire` trong hạn. Kết quả: tối đa 1 lần HTTP, thời điểm ≤ `haltEffectiveAt` từ `state`; CRM không cấp lượt kế; kết quả của lượt B được ghi.
  - Mất phản hồi 200 của `result` → lấy `haltSeq` qua `state`.
- **AC5a. Hạn phát.**
  - `fire` bị giữ ở cầu nối lâu hơn `TTL + SLACK` → `het-han`.
  - Đồng hồ tường bị chỉnh lùi giữa `prepare` và `fire` → `het-han`.
  - Lệnh tên nhóm kiểu 1.3 không có nonce → `sai-lenh`.
  - Server HTTP giả ghi **0** lần cho cả ba ca.
- **AC2b. Trang thứ hai.** Lần gọi thứ hai bắt đầu với `calls = 1`, kết thúc với `calls = 2`. CRM nhận đủ 100 mã và đúng hai outcome `done`. Thêm ca: ẩn nhóm sau khi phát lần hai rồi trả `-69` → 0 tin được nhận, outcome `zalo-error`, kênh dừng.
- **AC5. Giữ chỗ và tạm dừng.**
  - Tạm dừng ở `reserving`, rồi trả 200 → 0 lần phát, có `not-sent`. Sau đó "Tiếp tục" chạy được lượt kế.
  - Chết ở `reserving` → 0 lần phát.
  - Trả kết quả `fire` cũ sau khi đã 401, ghép UID khác và mở lượt mới → queue, bộ đếm, `activeHalt` và ô chạy của UID mới không đổi.
  - Ngắt kênh ở `sending`, ghép B, giết worker trước khi kết quả `fire` của A về, rồi giao kết quả → queue, `activeHalt`, `pendingReports` và ô chạy của B không đổi bởi lượt A; ở CRM của A, nonce đó thành `expired` và kênh A dừng.
- **AC6. Chat ẩn và nhiều tab.**
  - Hai tab Zalo (kể cả tab chưa trả `probe`) → 0 lần giữ chỗ. Đếm bằng `chrome.tabs.query` trên mẫu URL Zalo, không chỉ các tab đã có hook.
  - Mở tab thứ hai trong lúc giữ chỗ → Q1 hỏng → `not-sent`, 0 lần phát.
  - Mở tab Zalo thứ hai ngay sau Q1, trước khi C3.4.3 chạy → `not-sent`, 0 lần HTTP.
  - Giữ phản hồi từ chối của `prepare` của lượt A qua ngắt kênh và ghép lại; giao nó khi lượt B đang `sending`; B trả `-69` → ô của B còn tới lúc chốt, CRM ghi `zalo-error` cho B, cả hai tác vụ dừng.
  - Đảo thứ tự cả `hook-ready` lẫn `hidden` giữa hai tài liệu cùng tab, cùng UID → `tabDocs` giữ tài liệu mới, tab chỉ sẵn sàng sau `hidden` của tài liệu mới, 0 tin X trong POST.
  - Trì hoãn giải mã một frame của A và phản hồi tên nhóm của A tới sau khi trang đổi sang B → body POST `messages` và PUT `chats` của B không có dữ liệu của A; outcome của nonce tên nhóm vẫn được chốt.
  - Một lô thụ động 51 tin tới trước `account` đầu tiên, sau đó UID và danh sách ẩn hợp lệ → đủ 51 mã tới đúng CRM.
  - Toàn bộ `account`/`hidden` tới **trước** `pair`, giữ nguyên tài liệu, Zalo giả không phát thêm `hidden` → sau khi ghép, tin thường tới CRM, tin của nhóm ẩn không có trong POST.
  - Thứ tự `hidden(X)` → UID A → ghép A, không có lần `hidden` thứ hai → tin thường tới CRM, X không có trong POST, bộ đệm `held` được giải phóng.
  - CRM có sẵn G và H (`SelectedAt` đã biết). Giữ sự kiện `hidden` của `replay`; trả `GET chats` trước; giao một tin G; rồi thả `hidden` → G tới CRM, H vẫn được chọn, `SelectedAt` của cả hai không đổi, không có `PUT chats` nào chỉ chứa G.
  - Phản hồi lịch sử của A tới sau khi trang chuyển sang B (tiện ích vẫn ghép A) → tin lưu ở CRM A có `senderId`/`isSelf` theo UID A (tin của thành viên B không thành tin tự gửi).
  - Một object vừa đổi UID A→B và chứa tin nhóm có `uidFrom = "0"` và tin có `uidFrom = A` → ở CRM B, `senderId`/`isSelf` theo UID B.
  - Giữ `fire` giữa phần nền và hook, mở tab Zalo thứ hai (chưa trả `probe`), chờ tới khi hook tab đầu đã nhận `hello` (test đợi một sự kiện kiểm tra, không đợi theo thời gian), rồi giao `fire` khi còn hạn → `nhieu-tab`, 0 lần HTTP cho cả hai API.
  - Ca cố ý trì hoãn `hello` tới sau `fire`: test ghi lại rằng có 1 lần HTTP, đúng giới hạn đã nêu ở "Rủi ro đã biết". Ca này để xác nhận mô tả giới hạn, không phải lỗi.
  - Tải lại tab cùng UID: sự kiện `hidden` rỗng của tài liệu cũ được giao muộn, sau danh sách mới có X → danh sách mới còn nguyên, không có tin X nào trong body POST `messages`.
  - Sự kiện `messages` của UID A đang chờ thử lại ở cầu nối, rồi trang chuyển sang UID B → sự kiện vẫn mang `sourceUid = A`; body POST `messages` và PUT `chats` của B không có tin hay chat của A.
  - Nhóm bị ẩn giữa `prepare` và `fire` → `chat-an`, 0 lần phát.
  - UID của trang đổi khi danh sách ẩn cũ còn chờ giao → danh sách đó không bị gán cho UID mới.
  - A có nhóm X ẩn và tin X đang chờ. Một object chuyển sang B kèm danh sách ẩn rỗng → danh sách của A không đổi, X của A vẫn bị chặn. Lặp lại với thứ tự cầu nối nạp sau hook.
  - Có mã `g123` và `123` cho cùng một nhóm, qua hai lần ghép → một ngân sách duy nhất, nhóm ẩn ở dạng còn lại vẫn bị chặn.
  - CRM đã có hội thoại `g123`, cloud trả `idTo = "123"` → tin vào đúng hội thoại `g123`, `SelectedAt` giữ nguyên, ngân sách tăng một lần. Hai lựa chọn `g123` và `123` cùng lúc → `trung-ma`, 0 lời gọi.
  - Đếm HTTP thật cho cả lịch sử lẫn tên nhóm.
- **AC7. Hàng đợi.**
  - `queue` có 1.951 dòng → không mở lượt, 0 HTTP.
  - `queue` có 1.950 dòng lúc mở lượt; trong lúc HTTP chờ, 60 tin thụ động tới; trang trả 50 tin có `next` → `abort`, mọi dòng cũ còn nguyên; `historyDone[nonce]` có; nhóm `done` với `hang-doi-day`; outcome `done`; `tinBoDoDay = 50`. Sau đó giải phóng queue, chạy thêm ≥ 5 nhịp → 0 HTTP cho nhóm đó, cursor không đổi, 0 tin của trang đó vào queue.
  - Chuỗi 1.950 dòng thụ động, rồi 50 dòng lịch sử, rồi 3.050 dòng thụ động khi CRM treo. Mở lại CRM → đủ 5.000 mã thụ động tới CRM.
  - Tin gốc và tin thu hồi cùng `messageId`, CRM trả `accepted` cho tin gốc và `not-selected` cho tin thu hồi → dòng thu hồi vẫn chờ. Sau khi thử lại, nội dung cuối ở CRM là bản đã thu hồi.
  - Tin gốc còn 60 giây mới tới giờ thử lại, tin thu hồi tới hạn ngay → nhịp đầu 0 POST, cả hai dòng còn trong queue, số bỏ không đổi. Sau đó hai lần gửi theo thứ tự gốc rồi thu hồi, và nội dung cuối ở CRM là bản đã thu hồi.
  - Tin M tới qua lịch sử trước, rồi qua socket. Ép `prune()` loại ít nhất một dòng lịch sử → M tới CRM đúng một lần.
  - Trang gồm 50 tin thu hồi → 50 dòng `lane: 'history'`; 0 lượt cho nhóm kế khi còn các dòng đó. Lặp ca 1.950 + 50 + 3.050 với 50 dòng thu hồi này → đủ 5.000 mã thụ động tới CRM sau khi mở lại.
  - Tin M (lịch sử) đang nằm trong một POST chưa trả lời; socket giao M; CRM trả `not-selected`; `postpone()` chạy xong; rồi ép `prune()` → M vẫn là dòng thụ động và tới CRM đúng một lần.
  - Trang có bản ghi thiếu `msgId` hoặc `ts` → `sai-du-lieu`, dừng an toàn.
  - Trang đầu rỗng hợp lệ (`groupMsgs: []`, `hasMore: 0`) rồi chạy thêm ≥ 5 nhịp alarm → đúng 1 HTTP, 1 outcome `done`, nhóm `done` với `het-tin`, có `historyDone[nonce]`.
  - Endpoint giả trả 307 tới một đường dẫn thứ hai, cho cả getrecentv2 và getmg-v2 → đường dẫn đầu nhận đúng 1 request, đường dẫn đích nhận 0, outcome `unknown`, kênh dừng, không có lượt chủ động kế.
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
- **AC9b. Bàn giao và đổi kênh.** Dùng đúng storage 1.3 (không có `channelId`).
  - Máy có lỗi 1.3 của kênh A; CRM giả làm mọi request mạng thất bại; bấm **đúng handler "Ngắt" của popup**; ghép UID B; rồi ghép lại A:
    - thiết bị A cũ ở CRM vẫn `RevokedAt = null`, không có dòng bàn giao;
    - kênh B: không có dừng `di-tru-*`, `LegacyQuietUntil` không đổi, thiết bị B có dòng bàn giao `hadLegacy = false`, không nhận bằng chứng của A;
    - kênh A (sau khi ghép lại): `cho-ban-giao`, 0 giấy phép, 0 HTTP Zalo;
    - admin thu hồi thiết bị A cũ bằng endpoint thật → A có dừng `chua-ban-giao` và `LegacyQuietUntil`; sau khi gỡ dừng, vẫn 0 giấy phép trước `LegacyQuietUntil`.
  - Cùng ca nhưng mạng tốt: lần gửi bàn giao trước khi ngắt thành công → A có dừng `di-tru-*` đúng lý do.
  - A đã bàn giao thành công, rồi ghép lại A với `DeviceId` mới → thiết bị mới tự bàn giao, kênh không kẹt ở `cho-ban-giao`, và cấp được giấy phép khi mọi thiết bị chưa thu hồi đã bàn giao.
  - Kiểm từng dòng `ZaloPersonalHandoffs` ở CRM.
- **AC9a. Bàn giao hai máy.** B thức trước A.
  - Trước khi A bàn giao xong: 0 giấy phép, 0 lần gọi HTTP Zalo.
  - A có lỗi 1.3 → kênh dừng.
  - A từng chạy 1.3 (kể cả `callLog` có mốc ở tương lai so với CRM, hoặc một lượt 1.3 phát trễ hơn `SLACK`) → không giấy phép nào trước `LegacyQuietUntil`, tức sau ít nhất 65 phút và sang ngày Việt Nam mới. Máy mới cài 1.4 ghép sau đó không làm `LegacyQuietUntil` dời thêm.
- **AC9. Di trú.** Storage giả lập 1.3.0, với ba trường hợp:
  - `probeRun.phase = 'listen'`;
  - `probe` dừng vì `khong-co-hook`;
  - `groupNames` dừng vì `loi-mang`.
  Mỗi trường hợp → `activeHalt`, `handoff` mang `haltReason` tới CRM giả, `hadLegacy = true`, không tự chạy.
- **AC10. Backend (Testcontainers).**
  - Migration chạy được.
  - **Dữ liệu cũ:** tạo kênh, một thiết bị và thu hồi nó bằng **schema cũ** (trước migration mới), rồi chạy migration, ghép thiết bị B mới, B bàn giao `hadLegacy = false` → kênh có dừng `chua-ban-giao`, `LegacyQuietUntil` theo giờ migration, 0 giấy phép trước mốc đó.
  - Hai request đồng thời từ cùng thiết bị chính → đúng 1 lần 200.
  - Chỉ thiết bị mới nhất được cấp.
  - Khoảng cách 30/120 giây, tính từ `NotAfter + SLACK`.
  - Lời gọi thứ 61, với một lời gọi có `NotAfter + SLACK` đúng bằng `now - 1 giờ`, và 59 lời gọi khác chia trên hai thiết bị → `het-han-gio`.
  - `cho-ban-giao` khi còn thiết bị chưa bàn giao, và khi `now < LegacyQuietUntil`.
  - `handoff` gửi lại → không đổi gì. `hadLegacy = true` → `LegacyQuietUntil` đúng công thức (gồm ca 23:30 giờ Việt Nam). `hadLegacy = false` → không dời.
  - `handoff` có `haltReason` khi đang có lượt mở → lượt đó vẫn nhận `result` được; `haltEffectiveAt = NotAfter + SLACK`; lượt kế bị `dung-an-toan`.
  - `state` và `result` trả về `haltSeq`.
  - `halt/clear` khi không có dừng → `khong-dung`.
  - Kết quả gửi tin có `Type`, theo đúng thứ tự.
  - Không cấp giấy phép vắt qua 0 giờ Việt Nam.
  - Mốc 200/ngày.
  - Lượt mở: trong hạn → `dang-co-luot`; quá hạn → `expired`, kèm dừng `khong-ro-ket-qua`.
  - `result` idempotent; `zalo-error` đặt dừng và tăng `HaltSeq`.
  - `halt/clear`:
    - đúng `haltSeq`;
    - sai `haltSeq` → `dung-moi`;
    - lượt mở hết hạn → `user-cleared`, trên PostgreSQL thật.
  - `handoff` có `haltReason` khi đã có dừng thì giữ nguyên lần dừng cũ.
  - Thu hồi và cấp phép đồng thời, hai thứ tự commit: thu hồi thắng khoá → 0 giấy phép; cấp thắng khoá → đúng 1 giấy phép, thiết bị bị thu hồi nhận 401 ở `result`, lượt đó `expired` và kênh dừng `khong-ro-ket-qua` ở lần cấp kế.
  - Thu hồi thiết bị chưa bàn giao khi đang có lượt mở của thiết bị khác → dừng `chua-ban-giao`, `haltEffectiveAt = NotAfter + SLACK`, lượt kế bị `dung-an-toan`.
  - `state` trả `channelId` và `deviceId`.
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

1. **Backend:** sổ lời gọi, các endpoint của mục A, `Type` trong kết quả gửi tin, khoá trong `RevokeDeviceAsync`/`PairAsync`. Test AC10 và AC11. Lệnh:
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
   - CRM giả cần mọi endpoint của mục A với envelope thật.
   - Lệnh: `~/.local/share/automationvni-review/ext.sh <worktree>`.
7. **Gate đầy đủ** bằng `~/.local/share/automationvni-review/gate.sh`. Cập nhật spec (đổi hướng sang bước 2, trần 100). Version 1.4.0.

## Rủi ro đã biết

- **API cloud chưa chạy thử với tài khoản thật.** Hình dạng request và response lấy từ zca-js (2026-11-27).
  - Nếu Zalo đổi API: hook trả `sai-du-lieu` hoặc `loi-zalo`, dẫn tới dừng an toàn, không lặp.
  - Lần thử thật đầu nên xem `coImei`, `coDiaChiLichSu` và lý do dừng.
- **Ý nghĩa của `-69` ở API cloud.** zca-js ghi `-69` là "hết tin để tải". Kế hoạch vẫn coi mọi mã khác 0 là lỗi để dừng an toàn, và chỉ gọi lần 2 khi `hasMore === 1`.
- **Chat cá nhân không có thêm lịch sử** ngoài phần 510 đã lấy ở 1.3.0.
- **Máy 1.3.0 không dùng sổ lời gọi.** CRM không cấp giấy phép cho tới khi mọi thiết bị của kênh đã bàn giao, và đã qua `LegacyQuietUntil` (tối đa khoảng 25 giờ sau lần bàn giao 1.3 cuối, một lần duy nhất). Máy không còn dùng thì admin thu hồi trong CRM. README ghi: trước khi thu hồi một máy 1.3, đóng tab Zalo hoặc cập nhật tiện ích trên máy đó, vì CRM không dừng được runner 1.3 đang chạy ở máy đã bị thu hồi.
- **Giới hạn còn lại của "một tab" (chủ dự án đã chấp nhận ngày 2026-12-14).**
  - Có hai lớp kiểm: `tabs.query` lần cuối ở phần nền (C3.4.3), và `BroadcastChannel` trong hook ngay trước `fetch`.
  - Khoảng hở: từ lần `tabs.query` cuối tới `fetch`. Trong khoảng này, một tab thứ hai mới mở chỉ bị phát hiện nếu `hello` của nó đã được hook tab đầu xử lý. Không có bảo đảm thời gian cho việc đó.
  - Cận trên của khoảng hở là hạn phát còn lại của giấy phép: tối đa 9 giây tính từ `prepare` (B2), với điều kiện đồng hồ đã nêu. Thường chỉ là thời gian giao một tin nhắn giữa phần nền và trang.
  - Hậu quả trong khoảng hở: lời gọi đó vẫn có giấy phép, vẫn trong hạn mức, và vẫn kiểm ẩn trên danh sách ẩn của tab đầu. Chỉ khác là tab thứ hai có thể có danh sách ẩn mới hơn.
  - Chrome không có cách kiểm số tab nguyên tử cùng `fetch`.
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
| r3 | #10 | Di trú gửi dừng lên CRM qua bàn giao; CRM chờ `LegacyQuietUntil` (thay cho import `callLog`, xem r5 #10); kiểm `nextCallAt` trước lượt đầu (C7, AC9). |
| r3 | #11 | Đếm bảo thủ trên `[GrantedAt, NotAfter + SLACK]`, không cấp vắt qua nửa đêm, hạn phát kiểm bằng hai đồng hồ (A, B2, AC5). |
| r3 | #12 | Bảng C4. `cancelled` giữ ô tới khi phản hồi về. `halt/clear` gắn `haltSeq`. Outcome ≤ 16 ký tự. |
| r3 | #13 | Chỉ phát khi đúng một tab. `hidden` của hook gắn với UID. Kiểm ngay trước `fetch` (I4, B1, B2, AC6). |
| r4 | #1 | `prepare`/`fire`: mốc đơn điệu và mốc tường đặt trong trang trước khi xin giấy phép; `fire` kiểm đồng bộ rồi gọi `fetch`; lệnh thiếu nonce bị từ chối (B2, AC5a). |
| r4 | #2 | Công thức giờ đếm `NotAfter + SLACK >= now - 1 giờ`, tính `retryAfterMs` theo cùng công thức (A, AC10). |
| r4 | #3 | Bàn giao toàn kênh (`cho-ban-giao`). Lý do dừng gửi kèm bàn giao. (Gửi `callLog` theo lô đã thay bằng `LegacyQuietUntil`, r5 #10.) (A, C7, AC9a). |
| r4 | #4 | Popup gửi `haltSeq` đang hiển thị, phần nền so lại hai lần trong khoá, có `GET state` (C8, AC4). |
| r4 | #5 | Tách điều kiện mở lượt khỏi Q1–Q3. Kiểm `runId`/`nonce`/pha/`link`/`uid` ở mọi bước. 401 theo bảng C4b. Mục chờ gắn `link` (C3, C4, C4b). |
| r4 | #6 | Đếm mọi tab Zalo bằng `tabs.query`, kiểm lại sau mỗi lần chờ. UID chụp lúc nhận sự kiện. Hook xoá chuẩn bị khi đổi UID (B1, B3, C3, AC6). |
| r4 | #7 | Mã nhóm chuẩn. Ba lớp phản hồi. Kiểm từng bản ghi trước chuẩn hoá. Số sự kiện phải bằng số bản ghi (B2, AC6, AC7). |
| r4 | #8 | `prune()` loại dòng lịch sử trước dòng thụ động (C5, AC7). |
| r4 | #9 | Kết quả gửi tin có `Type`, ghép theo `(messageId, type)`. Tin thu hồi chờ tin gốc (C6a, AC7). |
| r5 | #1 | Định nghĩa điểm có hiệu lực của dừng: chặn giấy phép mới ngay; giấy phép đã cấp hết hiệu lực ở `haltEffectiveAt`. Bỏ endpoint `halt` riêng (I2, A, AC4). |
| r5 | #2 | `activeHalt` gắn `link`; popup gửi `link` + `haltSeq`; `halt/clear` đòi đang dừng; "Tiếp tục" thường không gọi CRM (C1, C8, AC4). |
| r5 | #3 | Tách Q1 (phát), Q2 (thuộc lượt), Q3 (ghi tin). Q1 dùng `calls` trước khi tăng; Q2 chốt outcome kể cả khi nhóm vừa bị ẩn (C3, AC2b). |
| r5 | #4 | Bảng C4b duy nhất cho 401, ngắt kênh, kết quả `fire`, thức dậy. `activeRun` và `pendingReports` được giữ qua `disconnect()`. Bỏ `orphaned` (C1, C4b, AC5). |
| r5 | #5 | Hook kiểm nhiều tab đồng bộ trước `fetch` bằng `BroadcastChannel`; khoảng hở còn lại ghi rõ, chủ dự án đã chấp nhận (I4, B1, AC6, Rủi ro). |
| r5 | #6 | Hook gắn `ownerUid` cho `hidden`; `account` phát trước `hidden`; phần nền chỉ áp cho đúng UID (B1, B3, AC6). |
| r5 | #7 | Mỗi lựa chọn có `crmThreadId` và `groupId` chuẩn; tin ghi theo `crmThreadId`; trùng mã → `trung-ma` (C2, C5, AC6). |
| r5 | #8 | Giữ tin thu hồi trước khi tạo `due`, xét trên toàn queue; dòng bị giữ không vào `finishRows` (C6a, AC7). |
| r5 | #9 | Đường thụ động nâng dòng lịch sử cùng khoá thành dòng thụ động; `prune()` đọc `lane` trong cùng transaction (C5, AC7). |
| r5 | #10 | Bỏ import mốc 1.3. CRM chờ `LegacyQuietUntil` (≥ 65 phút và sang ngày Việt Nam mới, theo đồng hồ CRM) sau bàn giao của máy từng chạy 1.3 (A, C7, AC9a). |
| r6 | #1 | Thêm lần `tabs.query` cuối sau khi ghi `sending`, sát lúc gửi `fire`. Mô tả lại khoảng hở thật (tới hạn phát còn lại) cho chủ dự án duyệt. Tách AC6 (C3.4.3, Rủi ro, AC6). |
| r6 | #2 | `postpone()` cập nhật từ dòng hiện hành, chỉ đổi `attempts`/`nextAttempt` (C6a, AC7). |
| r6 | #3 | Gắn `docId` và `sourceUid` lúc cầu nối nhận, giữ qua mọi lần thử lại. Chỉ nhận `hidden` của tài liệu hiện hành (B3, AC6). |
| r6 | #4 | Bàn giao theo từng token (xem r7 #3, r8 #1), không gửi sang kênh khác. CRM coi thiết bị bị thu hồi khi chưa bàn giao là có lỗi 1.3 (A, C1, C7, AC9b). |
| r6 | #5 | Tiến độ luôn chốt cho trang hợp lệ, kể cả trang rỗng; Q3 chỉ quyết định ghi tin (C3, AC7). |
| r6 | #6 | `redirect: 'error'` cho cả hai API; lỗi sau khi bắt đầu `fetch` → `unknown` (B2, AC7). |
| r7 | #1 | Mọi callback (`prepare`, giữ chỗ) kiểm `runId`/`nonce`/pha/liên kết trước khi sửa gì. Nêu rõ vì sao `not-sent` của 200 không khớp là đúng (C3.2, C4, AC6). |
| r7 | #2 | Thu hồi không thu hồi giấy phép đã cấp; AC10 tách hai thứ tự commit; dừng do thu hồi thiết bị chưa bàn giao dùng cùng `haltEffectiveAt` (I2, AC10). |
| r7 | #3 | `link` không cần `channelId`. Bàn giao theo từng token, ghi ngay lúc di trú, chỉ gửi bằng đúng token; mất token thì quy tắc thu hồi ở CRM giữ bằng chứng (C1, C7, AC9b). |
| r7 | #4 | Hook gắn chủ theo lúc dữ liệu vào trang (frame, `readObject`, `prepare`); xoá `groups` khi đổi UID (B3, AC6). |
| r7 | #5 | Sự kiện chưa có chủ vẫn vào `waiting` như 1.3.0; giới hạn 50 chỉ cho kết quả lịch sử (B3, AC6). |
| r7 | #6 | `tabDocs` chỉ tiến theo `performance.timeOrigin`; đổi tài liệu thì xoá trạng thái đã biết danh sách ẩn (B3, AC6). |
| r8 | #1 | Nút "Ngắt" chỉ xoá cục bộ; thử gửi bàn giao một lần trước khi ngắt; kênh chờ `cho-ban-giao` tới khi admin thu hồi thiết bị cũ. AC9b dùng đúng handler popup và thu hồi thật (C1, AC9b). |
| r8 | #2 | Migration đặt dừng `chua-ban-giao` và `LegacyQuietUntil` cho kênh có thiết bị đã thu hồi từ trước (A, AC10). |
| r8 | #3 | `readShape` dùng `loginUid` của chính object để chuẩn hoá tin; lịch sử chuẩn hoá bằng UID chụp ở `prepare` (B2, B3, AC6). |
| r8 | #4 | Lệnh `replay` sau khi ghép để hook phát lại `account` và `hidden` (B3, AC6). |
| r8 | #5 | Tin thu hồi từ trang cloud cũng mang `lane: 'history'` và tính vào phép kiểm 2.000 (C5, AC7). |
| r9 | #1 | Hook giữ `pendingHidden` khi chưa biết UID, gắn đúng một lần với UID đầu tiên; đổi chủ thì huỷ (B1, AC6). |
| r9 | #2 | `pairRestore` giữ kết quả `GET chats` tới khi áp được danh sách ẩn; trong lúc đó không `PUT chats`, tin nằm ở `held` (B3, AC6). |
| r9 | #3 | Mở lượt khi queue `<= 1.950`; nếu vẫn `abort` thì một kết cục duy nhất: nhóm `done` với `hang-doi-day`, ghi `historyDone`, báo `done`, đếm `tinBoDoDay` (C3, C5, C9, AC7). |
