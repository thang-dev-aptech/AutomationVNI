# Tiện ích Zalo 1.8.0: bảng bên kiểu ZChat — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bấm icon mở thẳng bảng bên. Bảng bên có giao diện ô chức năng kiểu ZChat và màn khoá lần đầu. Tin cũ chỉ lấy cho 15 nhóm, mỗi lời gọi cách nhau khoảng 15 giây.

**Architecture:**
- **CRM** đổi một quy tắc cấp lượt: cùng máy thì cách 15 giây tính từ lúc cấp lượt trước.
- **Tiện ích**, phần logic thuần (`core.js`): thêm chọn 15 nhóm, tính tiến độ và tính thời gian còn lại.
- **Tiện ích**, phần nền (`background.js`): giữ trạng thái `setup` theo UID, xử lý bấm icon, xoá chat đang mở khi tab rời Zalo.
- **Tiện ích**, bảng bên: viết lại thành 3 màn (khoá, ô, màn riêng). Màn kết nối nhúng `popup.html?view=panel` trong iframe.

**Tech Stack:**
- Chrome MV3 bằng JS thuần, không có bước build mã. Test bằng `node:test` và Playwright Chromium chạy trong Docker.
- .NET 10 với xUnit, dùng PostgreSQL Testcontainers.

**Spec:** `docs/superpowers/specs/2026-12-21-zalo-bang-ben-kieu-zchat-design.md`. Bản trước: `docs/superpowers/specs/2026-12-19-zalo-bang-ben-design.md`.

## Global Constraints

- Không chèn DOM, không bấm hộ, không gõ, không gửi tin vào Zalo. Không thêm loại lời gọi Zalo mới.
- Mã, tên và nội dung của chat ẩn không rời trình duyệt. Chat ẩn hoặc chat chưa rõ thì mọi ô khách hiện đúng chữ `Không hiện cho chat này`, và không gửi `panel-*`.
- Không ghi khoá phiên Zalo, cookie hay token CRM vào log, báo cáo hoặc `chrome.storage.sync`.
- Giữ nguyên các giới hạn sau:
  - trần 100 tin mỗi nhóm (`HISTORY_CAP`);
  - 60 lời gọi mỗi giờ, 200 lời gọi mỗi ngày theo giờ Việt Nam;
  - 120 giây giữa hai máy khác nhau;
  - chờ 120 giây sau khi ghép rồi mới lấy tin cũ (`eligibleAt`).
- Nhịp mới (chủ dự án chọn 2026-12-21: "Theo khoảng 15-20 giây"): tiện ích `PACE = { MIN_GAP_MS: 15000, JITTER_MS: 5000, HOUR_CAP: 60, DAY_CAP: 200 }`; phần nền dùng `livePace()` = tối thiểu 15,5 giây, độ lệch 4,5 giây, nên mọi khoảng nằm trong 15,5–20 giây. Quy tắc "mỗi khoảng khác khoảng trước ít nhất 1 giây" (`MIN_CHANGE_MS`) **chưa được chủ dự án duyệt nên chưa làm**. CRM cấp lượt cùng máy sớm nhất ở `max(GrantedAt + 15 s, NotAfter + Slack)`.
- Ranh giới người gửi giữ như 1.7.0: lệnh `panel-*` chỉ nhận từ `panel.html`; iframe `popup.html?view=panel` chỉ được lệnh của trang tiện ích (`get-state`, `connect-*`, `disconnect`, `technical-report`, `halt-clear`, `setup-skip`…).
- Số nhóm lấy tin cũ: `SETUP_GROUPS = 15`, chọn theo `lastAt` giảm dần, trùng `lastAt` thì xếp theo mã nhóm tăng dần.
- Phiên bản: `manifest.json` lên `1.8.0`. `permissions` giữ đúng `['storage', 'alarms', 'sidePanel', 'clipboardWrite']`, không thêm `tabs`.
- Màu lấy từ `CrmApp/src/index.css`:
  - nền `#F5F7FB`, mặt ô `#FFFFFF`, viền `#E4E7EC`;
  - chính `#2867AC`, đậm `#1C4B7E`, nhạt `#EAF2FB`;
  - cam `#BD570A`, xanh lá `#067647`, cảnh báo `#B54708`, lỗi `#B42318`.
- Chữ trên giao diện lấy đúng theo bản mẫu `/work/outbox/AutomationVNI/zalo-extension/mau-bang-ben-1.8.0.html` và bảng ô ở spec §3.4.
- Không push, không mở PR, không merge khi chủ dự án chưa đồng ý. Không đọc `.env` hay tệp bí mật.
- Commit kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Nếu Terra viết code, thêm dòng `Co-Authored-By: Codex gpt-6.1-terra <noreply@openai.com>`.

## Review Focus

1. **Lên bản từ 1.7.0 khi lịch sử đang chạy cho nhóm thứ 16 trở đi.** Lần chọn kế tiếp phải bỏ nhóm đó và không cắt ngang lời gọi đang chạy. Test ở Task 2.
2. **Chụp 15 nhóm lúc chưa đủ nhóm có tin thật** (trước khi hết `eligibleAt`). Không được chụp danh sách rỗng rồi coi là xong; chỉ chụp lúc lịch sử bắt đầu chạy. Test ở Task 2.
3. **Ngắt kết nối rồi ghép lại cùng UID khi `setup` đã `done`.** Không khoá lại. Đổi sang UID khác thì khoá cho UID mới. Test ở Task 2.
4. **Nhấn icon hai lần nhanh trên tab không phải Zalo, không có tab Zalo.** Chỉ mở đúng 1 tab Zalo. Test ở Task 3.
5. **Bảng đang ở màn riêng của khách A, nhân viên bấm sang chat ẩn.** Màn riêng phải quay về trạng thái "Không hiện cho chat này" ngay, không giữ dữ liệu khách A. Test ở Task 4.

---

## File Structure

| Tệp | Vai trò |
|---|---|
| `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure/EfZaloPersonalStore.ActiveCalls.cs` | quy tắc 15 giây cùng máy |
| `tests/Backend.Tests/ZaloPersonal/ZaloPersonalActiveCallLedgerTests.cs` | test khoảng cách |
| `extensions/zalo/core.js` | `PACE` mới, `pickSetupGroups`, `setupSteps`, `setupEtaMs`, tham số `only` của `pickHistoryGroup`, `matchFeature` |
| `extensions/zalo/background.js` | trạng thái `setup`, `setup-skip`, `publicState().setup`, `action.onClicked`, xoá chat khi tab tải trang |
| `extensions/zalo/manifest.json` | bỏ `default_popup`, version 1.8.0 |
| `extensions/zalo/panel.html`, `panel.css` | khung 3 màn, màu CRM |
| `extensions/zalo/panel-home.js` (mới) | thanh trên, ô tìm, ô chức năng, màn khoá, điều hướng màn riêng, thanh nút dưới |
| `extensions/zalo/panel.js` | giữ logic khách/tin mẫu 1.7.0, vẽ vào màn riêng thay vì `#panel` |
| `extensions/zalo/popup.js`, `popup.css` | chế độ `?view=panel` |
| `extensions/zalo/test/core.test.mjs`, `test/chromium.test.mjs` | test |
| `extensions/zalo/README.md` | ghi nhịp và 15 nhóm |
| `extensions/zalo/scripts/build-extension.mjs` | thêm `panel-home.js` nếu danh sách tệp liệt kê tay |

Task 1 làm trên nhánh mới `claude/zalo-nhip-15s` tách từ `main`, trong worktree `.claude/worktrees/zalo-nhip-15s`. Task 2–5 làm trên `claude/zalo-ban-do`.

---

### Task 1: CRM cấp lượt cùng máy sau 15 giây kể từ lúc cấp

**Files:**
- Modify: `src/Backend.Infrastructure/Modules/PageMessage/ZaloPersonal/Infrastructure/EfZaloPersonalStore.ActiveCalls.cs:18,155-161`
- Test: `tests/Backend.Tests/ZaloPersonal/ZaloPersonalActiveCallLedgerTests.cs:191-220`
- Modify: `extensions/zalo/README.md:77`. Đổi câu "khoảng cách (30 giây cùng máy, 120 giây khác máy)" thành "khoảng cách (15 giây cùng máy tính từ lúc cấp lượt trước, 120 giây khác máy)". Đổi luôn "cách nhau ít nhất 30 giây" ở dòng 107 thành "cách nhau ít nhất 15 giây".

**Interfaces:**
- Produces: CRM trả `qua-som` kèm `RetryAfterMs`, như hiện nay. Không đổi contract.

- [ ] **Step 1: Đổi test `Spacing_Is30SecondsSameDeviceAnd120OtherDevice_MeasuredFromNotAfterPlusSlack` thành `Spacing_Is15SecondsFromGrantSameDevice_And120OtherDevice_FromNotAfterPlusSlack`**

  Phần cùng máy: lượt đầu cấp lúc t0. `Advance(14 s)` thì `GrantAsync(first)` trả `Reason == "qua-som"` và `RetryAfterMs == 1000`. `Advance(1 s)` thì `Status == Ok`. Phần khác máy giữ nguyên các mốc `t1 + 15 + 119` (qua-som, 1000) và `t1 + 15 + 120` (Ok). Sửa chú thích cho khớp.

- [ ] **Step 2: Chạy, phải FAIL**

  Run: `export DOTNET_ROOT=$HOME/.dotnet PATH=$HOME/.dotnet:$PATH; dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter "FullyQualifiedName~ZaloPersonalActiveCallLedgerTests.Spacing"`

  Expected: FAIL, vì lượt sau 15 giây vẫn bị trả `qua-som`.

- [ ] **Step 3: Sửa store**

  - Thay `SameDeviceGap` bằng `private static readonly TimeSpan SameDeviceSpacing = TimeSpan.FromSeconds(15);`.
  - Ở bước 4, chọn thêm `x.GrantedAt`.
  - Cùng máy: `next = Max(latest.GrantedAt + SameDeviceSpacing, latest.NotAfter + Slack)`.
  - Khác máy: giữ `latest.NotAfter + Slack + OtherDeviceGap`.
  - Sửa chú thích bước 4.

- [ ] **Step 4: Chạy lại cả lớp test ledger và HTTP, phải PASS**

  Run: `dotnet test tests/Backend.Tests/Backend.Tests.csproj --filter "FullyQualifiedName~ZaloPersonalActiveCall"`

  Expected: PASS. Test nào còn dựa vào mốc 45 giây thì sửa mốc cho khớp quy tắc mới, không nới phép kiểm.

- [ ] **Step 5: Chạy toàn bộ backend và commit**

  Run: `dotnet test tests/Backend.Tests/Backend.Tests.csproj`. Expected: 0 failed.

  Commit: `feat(crm): cấp lượt gọi Zalo cùng máy sau 15 giây kể từ lúc cấp`.

---

### Task 2: Tiện ích: nhịp 15–20 giây, 15 nhóm, trạng thái khoá lần đầu

**Files:**
- Modify: `extensions/zalo/core.js:676-690` (`PACE`, `nextCallAt`), `:1060` (`pickHistoryGroup`), và `api` ở `:1437`.
- Modify: `extensions/zalo/background.js`:
  - `historyPublic` `:424`, `publicState` `:433`;
  - `autoStart` `:1738-1742` (chụp nhóm cùng lần chuyển lịch sử sang `running`);
  - `disconnect` `:1200-1222` (thêm `setup` vào `keep`);
  - `nameCandidates` `:1337`, `pickGroup` `:1350`, chỗ chọn lượt `:1595-1606`, chỗ chuyển lịch sử sang `running` `:1742`;
  - `historyReport` `:1827`, `technicalReport` `:1852`;
  - `handleOwnPage` `:2128` (lệnh `setup-skip`).
- Test: `extensions/zalo/test/core.test.mjs` (sửa test `PACE`/`nextCallAt` ở `:165-175`, thêm test mới), `extensions/zalo/test/chromium.test.mjs`.

**Interfaces:**
- Produces (core):
  - `PACE = { MIN_GAP_MS: 15000, JITTER_MS: 5000, MIN_CHANGE_MS: 1000, HOUR_CAP: 60, DAY_CAP: 200 }`.
  - `nextCallAt(log, now, rand, pace = PACE)`: khoảng `gap = pace.MIN_GAP_MS + Math.floor(rand * pace.JITTER_MS)`. Nếu nhật ký có ít nhất 2 lời gọi, `prev = calls[n-1] - calls[n-2]`. Khi `Math.abs(gap - prev) < pace.MIN_CHANGE_MS` thì dời `gap`:
    - ưu tiên `prev + MIN_CHANGE_MS` nếu giá trị này không vượt `MIN_GAP_MS + JITTER_MS`;
    - không thì `prev - MIN_CHANGE_MS`, nhưng không dưới `MIN_GAP_MS`.

    Trần giờ và ngày giữ như cũ. `pace` không có `MIN_CHANGE_MS` thì coi là 0, để các test cũ dùng `pace` tự đặt vẫn đúng.
  - `SETUP_GROUPS = 15`.
  - `pickSetupGroups(chats, hidden, max = SETUP_GROUPS) -> string[]`:
    - chỉ lấy hàng `isGroup`, đổi sang mã `canonicalGroupId`, bỏ mã rỗng và trùng;
    - bỏ nhóm ẩn (`isHiddenGroup`);
    - `lastAt` không phải số hữu hạn thì coi là 0;
    - xếp `lastAt` giảm dần, trùng thì theo mã tăng dần; lấy tối đa `max`.
  - `pickHistoryGroup({ ..., only })`: `only` là `Set<string>` các mã chuẩn, hoặc `null`/`undefined` (giữ hành vi cũ). Khi có `only`, nhóm ngoài tập bị bỏ **trước** mọi bước: không vào `byId`, `duplicates`, `needed`, `finished`, `next`.
  - `setupSteps({ connected, knowsHidden, synced, restoreProblem, groups, historyPicked, namesLeft, halt, historyStatus, historyReason, namesStatus, namesReason }) -> { sync, history, names, done, stopped }`:
    - `sync`: `'done'` khi `connected && knowsHidden && synced`, không thì `'running'`;
    - `history`: `{ state, done, total }`, trong đó `done` = `historyPicked.finished`, `total` = `needed + finished`:
      - `state = 'waiting'` khi `groups == null`;
      - `state = 'done'` khi `groups` là mảng (kể cả rỗng) và `historyPicked.needed === 0`;
      - các trường hợp còn lại `state = 'running'`;
    - `names`: `{ state, left }`, `state = 'done'` khi `namesLeft === 0`, không thì `'running'`;
    - `done`: cả 3 bước là `'done'`;
    - `stopped`: lấy lý do đầu tiên có giá trị trong thứ tự sau:
      1. `halt?.reason`;
      2. `restoreProblem` nếu khác rỗng;
      3. `historyReason` nếu `historyStatus === 'paused'`;
      4. `namesReason` nếu `namesStatus === 'paused'`;
      5. không có thì `''`.
  - `setupEtaMs({ historyLeft, namesLeft, pace = PACE }) -> number`:
    - số lời gọi = `historyLeft * HISTORY_MAX_CALLS + Math.ceil(namesLeft / NAME_BATCH)`;
    - kết quả = số lời gọi × `(pace.MIN_GAP_MS + pace.JITTER_MS / 2)`.
- Produces (background):
  - `chrome.storage.local.setup = { [uid]: { status: 'running'|'done'|'skipped', groups: string[]|null, startedAt: number, syncedAt: number } }`.
    - Giữ khi ngắt kết nối.
    - Tối đa 20 UID. Vượt thì bỏ bản ghi có `startedAt` cũ nhất, nhưng không bỏ UID đang ghép.
  - `refreshSetup(state, hidden) -> Promise<publicSetup|null>`, chạy trong `locked`. Đây là chỗ duy nhất đổi `setup[uid]`:
    1. Chưa ghép (`!deviceToken` hoặc thiếu `pairedUid`): trả `null`.
    2. Chưa có `setup[uid]`: tạo `{ status: 'running', groups: null, startedAt: now, syncedAt: 0 }`.
    3. Chụp nhóm khi `groups === null` và `history.status` là `running`, `paused` hoặc `done`. Gán `groups = pickSetupGroups(sendableGroupChats(state), hidden)`, có thể là mảng rỗng. Đây là đường cho máy lên từ 1.7.0. Máy mới được chụp ở `autoStart` (xem Step 4). **Không** chụp chỉ vì đã qua `eligibleAt`: lúc đó có thể vẫn đang chờ bàn giao, nên danh sách có thể còn rỗng.
    4. `syncedAt === 0` và đủ cả 5 điều kiện sau thì đặt `syncedAt = now`:
       - có `deviceToken`;
       - `restoreGen === pairGen && !pairRestore`, tức lần ghép **này** đã đối chiếu xong danh sách chat với CRM (xem `restoreFromCrm` dưới). **Không** dùng `pairSettled`: cờ đó chỉ mở cửa phát lại tin, nó thành `true` cả khi `GET chats` lỗi (`:1137`) hay khi worker mới dọn cờ sót (`:2206`);
       - đã biết danh sách ẩn;
       - `!selectionPending`;
       - hàng đợi đếm được 0.

       Không đòi phải có một lần PUT. Tài khoản chưa có chat, hoặc khôi phục danh sách cũ không đổi, thì không có gì để gửi. Khôi phục có chat ẩn thì `applySelection` đặt `selectionPending: true`, nên phải PUT xong bản đã lọc.
    5. Tính `historyPicked = C.pickHistoryGroup({ ..., only })` và `namesLeft = nameCandidates(state, hidden, Infinity).length`. Dùng `groupAskedAt` thật, không xoá như báo cáo.
    6. `setupSteps(...).done` và `status === 'running'`: đặt `status = 'done'`.
    7. Trả `{ uid, status, steps, etaMs }`.
  - **Bằng chứng đã đối chiếu danh sách chat với CRM.** Bốn trường mới trong `chrome.storage.local`:
    - `restoreGen: number`: bằng `pairGen` của lần ghép đã đối chiếu xong;
    - `restoreMismatch: number`: bằng `pairGen` khi CRM có chat mà máy này không có (xem chế độ so sánh);
    - `restoreFailedAt: number`: lúc `GET chats` lỗi gần nhất, 0 khi chưa lỗi;
    - `restoreTryAt: number`: lúc bắt đầu lần hỏi gần nhất, chỉ để giãn nhịp thử lại.

    `pair()` ghi cả bốn trường bằng 0 trong cùng lần lưu ở `:1109`. `const disconnect` (`:1200`) xoá cả bốn nhờ **không** thêm chúng vào `keep` (`:1216`).
  - `restoreFromCrm(gen) -> Promise<'ok'|'mismatch'|'deferred'|'failed'|'stale'>`: tách khối `GET chats` ở `pair()` (`:1121-1134`) ra hàm này; `pair()` gọi nó, giữ nguyên `finally` đặt `pairSettled`. Trước khi gọi CRM, trong `locked`: nếu vẫn `deviceToken && pairGen === gen` thì ghi `restoreTryAt = now` và giữ `state = await load()` làm mốc so sánh, không thì trả `'stale'`. Sau khi có phản hồi:
    - **Tách `acceptResponse` (`:488`).** Thân trong `locked` ở `:491-501` thành hàm không khoá `applyResponseState(now, used, status) -> Promise<{ ok: boolean, reauth: boolean }>`: nhận `now` đã `load()`, giữ nguyên các nhánh `reauth` (xoá token, hàng đợi như `:495-497`), `wrong-account` và `netError`. `acceptResponse` gọi lại nó trong `locked` của chính mình, rồi giữ nguyên phần dọn sau khoá (`:503-507`), nên các chỗ gọi khác không đổi hành vi.
    - `restoreFromCrm` **không** gọi `acceptResponse`. Sau `callCrm`, mọi nhánh dưới, **kể cả nhánh lỗi**, chạy trong **một** lần `locked`, theo thứ tự:
      1. `now = await load()`; nếu không đủ `now.deviceToken && now.pairGen === gen && sameLink(now, state)` thì không ghi gì, trả `'stale'`. Nhờ vậy phản hồi muộn của lần ghép A không ghi gì vào trạng thái kết nối hay khôi phục của lần ghép B, kể cả khi B dùng lại đúng token và origin.
      2. `r = await applyResponseState(now, state, chats.status)`. `r.reauth`: trả `'stale'` (token đã bị xoá như cũ); sau khi ra khỏi khoá, `restoreFromCrm` chạy đúng phần dọn `clearPanelAuth`/`clearPanelChats` như `:503-506`.
      3. `!r.ok`, hoặc `chats.status` không thuộc 200–299, hoặc `chats.data` không phải mảng: ghi `restoreFailedAt: Date.now()` (số, không phải biến `now`), trả `'failed'`. Phải kiểm mã 2xx riêng vì `applyResponseState` trả `ok: true` cho 500 (chỉ ghi `netError`), còn `callCrm` (`:483`) vẫn lấy `data` khi phong bì JSON có `success: true` bất kể mã HTTP.
      4. Các nhánh còn lại như dưới.

      Ra khỏi khoá thì gọi `announce()` một lần.
    - Chưa biết danh sách ẩn (`!await hiddenKnown(now)`):
      - lần hỏi từ `pair()` mà `data` có chat: lưu `pairRestore` như cũ (`:1131`), trả `'deferred'`;
      - các trường hợp khác: không ghi gì, trả `'deferred'`; `ensureRestore` hỏi lại sau.
    - **Chế độ khôi phục** khi máy chưa có gì để mất: `selectedChats` rỗng, `!selectionPending`, và `selectionRevision` không đổi so với lúc bắt đầu. Áp như `pair()` hiện nay bằng `applyChatsRestore(now, all, hidden, { restoreGen: gen, restoreFailedAt: 0 })`. `data` rỗng cũng đi nhánh này. Trả `'ok'`.
    - **Chế độ so sánh** trong mọi trường hợp còn lại, tức máy đã có danh sách riêng (máy lên từ 1.7.0, hay có tin về trước khi kịp thử lại). Chế độ này **không bao giờ đổi `selectedChats`, `serverChats`, hàng đợi, và không sinh PUT**:
      - `missing` = các khoá `C.chatKey` của hàng CRM trả về, bỏ hàng ẩn (`C.isHiddenChat(hidden, row)`), mà không có trong khoá của `selectedChats`;
      - `missing` rỗng: một lần `save({ restoreGen: gen, restoreFailedAt: 0 })`, trả `'ok'`. Máy có thêm chat CRM chưa có thì không sao: lần PUT kế tiếp sẽ gửi;
      - `missing` không rỗng: một lần `save({ restoreMismatch: gen, restoreFailedAt: 0 })`, trả `'mismatch'`.
  - `applyChatsRestore(now, all, hidden, patch = {})` (`:1151`): `patch` được ghi **cùng lần lưu** với danh sách chat. Nhánh không có chat ẩn thì `save({ ...patch, selectedChats, serverChats })`; nhánh có chat ẩn thì `applySelection(allowed, patch)`, vì `applySelection` (`:513`) đã ghi `patch` cùng lần lưu với `selectedChats`.
  - `applyPairRestore(hidden)` (`:1157`) không còn hai lần ghi tách nhau. Mỗi nhánh dưới là **đúng một** lần lưu có `pairRestore: null`:
    - mất `deviceToken` hoặc `restore.link` khác liên kết hiện tại (ghép khác): `save({ pairRestore: null })`, không ghi `restoreGen`;
    - cùng liên kết, danh sách ở máy không đổi (`!selectionPending`, `selectionRevision === restore.revision`): `applyChatsRestore(state, restore.chats, hidden, { pairRestore: null, restoreGen: state.pairGen, restoreFailedAt: 0 })`;
    - cùng liên kết nhưng danh sách ở máy đã đổi: chạy phép so sánh của chế độ so sánh trên `restore.chats`, rồi ghi `{ pairRestore: null, restoreGen }` hoặc `{ pairRestore: null, restoreMismatch }` trong một lần lưu.

    Worker chết trước lần lưu đó thì `pairRestore` vẫn còn, nên worker mới vẫn áp lại được khi danh sách ẩn về.
  - `ensureRestore()`: chạy ở alarm `active` (qua `activeStep`) và một lần khi phần nền khởi động, **sau** đoạn dọn `pairSettled` ở `:2202-2206`. Gọi `restoreFromCrm(pairGen)` khi đủ cả 6 điều kiện:
    - có `deviceToken`;
    - `restoreGen !== pairGen` và `restoreMismatch !== pairGen`;
    - không có `pairRestore`;
    - `pairSettled !== false`, tức `pair()` không còn đang chạy trong worker này;
    - `now - (restoreTryAt || 0) >= 60000`;
    - biến trong bộ nhớ `restoreBusy` đang tắt (chặn hai lần chạy chồng nhau).

    Cách này phủ 3 trường hợp:
    - `GET` lần đầu lỗi: thử lại mỗi phút;
    - worker chết giữa lúc `pair()` đang hỏi CRM: worker mới dọn `pairSettled` rồi hỏi lại;
    - máy lên từ 1.7.0 (không có `restoreGen`): hỏi lại một lần, ở chế độ so sánh.
  - `setupSteps` nhận thêm `restoreProblem`:
    - `'crm-chua-tra-ds'` khi `restoreFailedAt > 0 && restoreGen !== pairGen`;
    - `'ds-crm-khac'` khi `restoreMismatch === pairGen`;
    - không có thì `''`.

    Khác rỗng thì nó là `stopped`, xếp ngay sau `halt?.reason`, nên màn khoá có `Bỏ qua, dùng luôn` thay vì khoá mãi.
  - `onlyFor(state) -> Set<string>|null`: trả `new Set(setup[pairedUid].groups)` khi `groups` là mảng, còn lại `null`. `pickGroup`, `historyPublic`, `historyReport` và `refreshSetup` đều dùng hàm này.
  - `publicState().setup` là kết quả `refreshSetup`. `publicState().history` tính trong phạm vi `onlyFor`: `groupsTotal`, `groupsDone`, và `messages` chỉ cộng `counts` của nhóm trong tập.
  - `technicalReport`:
    - giữ các tổng trọn đời hiện có;
    - thêm `setup: { status, nhom: groups?.length ?? null, xong: historyPicked.finished, synced: !!syncedAt }`;
    - `soNhomCan`/`soNhomXong` tính theo `onlyFor`;
    - không ghi mã nhóm.
  - Lệnh `{ type: 'setup-skip', uid }`, chỉ từ trang của tiện ích. Chạy trong `locked`. Trả `{ ok: true }` và đặt `status = 'skipped'` chỉ khi đủ cả 4 điều kiện:
    - `uid === pairedUid`;
    - có `deviceToken`;
    - `setup[uid].status === 'running'`;
    - `refreshSetup` cho `steps.stopped !== ''`.

    Thiếu điều kiện nào thì trả `{ ok: false }`.

- [ ] **Step 1: Viết test core FAIL**

  ```js
  // Quy tắc MIN_CHANGE_MS (khác lần trước ≥ 1 giây) chờ chủ dự án duyệt. Chưa duyệt thì bỏ MIN_CHANGE_MS khỏi PACE và bỏ hai assert cuối; hai assert đầu đứng độc lập.
  test('1.8.0: PACE và khoảng 15–20 giây khác lần trước ít nhất 1 giây', () => {
    assert.deepEqual(core.PACE, { MIN_GAP_MS: 15000, JITTER_MS: 5000, MIN_CHANGE_MS: 1000, HOUR_CAP: 60, DAY_CAP: 200 })
    const T = 1_800_000_000_000
    assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0), T + 15000)
    assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0.9999), T + 19999)
    // lần trước cách 17 000: rand cho 17 400 → dời thành 18 000
    assert.equal(core.nextCallAt({ calls: [T - 17000, T] }, T + 1, 0.48), T + 18000)
    // lần trước cách 19 500: 19 900 → không lên được 20 500 → 18 500
    assert.equal(core.nextCallAt({ calls: [T - 19500, T] }, T + 1, 0.98), T + 18500)
  })
  test('1.8.0: chọn 15 nhóm theo lastAt, bỏ nhóm ẩn, cá nhân, thiếu lastAt về cuối', () => {
    // 20 nhóm lastAt 0..19, một nhóm không có lastAt, một nhóm trùng lastAt với nhóm khác; nhóm 19 ẩn
    // khẳng định danh sách 15 mã đúng thứ tự đầy đủ (deepEqual), nhóm ẩn và chat cá nhân không có mặt
  })
  test('1.8.0: pickHistoryGroup chỉ xét nhóm trong only', () => {
    // 3 nhóm A, B, C; C trùng mã với một hàng khác; only = {A}: needed + finished === 1, next là A, duplicates rỗng
    // only = new Set(): next null, needed 0, finished 0; only = null: như cũ
  })
  test('1.8.0: setupSteps', () => {
    // groups null → history.state 'waiting', done false
    // groups [] và needed 0 → history 'done'
    // connected+knowsHidden+synced, needed 0, namesLeft 0 → done true, stopped ''
    // halt {reason:'chua-ban-giao'} → stopped 'chua-ban-giao'; historyStatus 'paused' reason 'nhieu-tab' → 'nhieu-tab'
    // restoreProblem 'crm-chua-tra-ds', không halt, history paused 'nhieu-tab' → 'crm-chua-tra-ds'; restoreProblem 'ds-crm-khac' → 'ds-crm-khac'; có halt → vẫn là lý do của halt
  })
  test('1.8.0: setupEtaMs', () => {
    assert.equal(core.setupEtaMs({ historyLeft: 2, namesLeft: 21 }), (2 * 2 + 2) * 17500)
  })
  ```

  Sửa các test cũ của `PACE` và `nextCallAt` ở `core.test.mjs:165-175` cho khớp `PACE` mới. Test dùng `pace` tự đặt thì giữ nguyên.

  Viết đúng cú pháp của `test/core.test.mjs`: dùng biến `core` như các test có sẵn. Nếu `canonicalGroupId` cần tiền tố khác cho mã nhóm thử, sửa mã nhóm thử nhưng giữ ý của phép kiểm. Phần chú thích trong khối trên phải được viết thành assertion đầy đủ.

- [ ] **Step 2: Chạy, phải FAIL**

  Run: `cd extensions/zalo && node --test test/core.test.mjs`. Expected: FAIL.

- [ ] **Step 3: Viết các hàm core theo Interfaces, thêm vào `api`**

- [ ] **Step 4: Nối vào phần nền theo Interfaces (background)**

  - `autoStart` (`:1738-1742`, trong `locked`): ở **cùng một lần `save`** chuyển `history.status` sang `'running'`, nếu `setup[pairedUid]` thiếu hoặc `groups === null` thì ghi luôn `groups = pickSetupGroups(sendableGroupChats(state), hidden)`. `autoStart` chạy từ alarm qua `activeStep`, nên vẫn chụp đúng lúc qua `eligibleAt`, dù không có bảng mở hay hàng đợi xả. Nó cũng chỉ chạy khi bàn giao đã xong.
  - Ở chỗ chọn lượt (`:1595-1606`), trước `pickGroup`: nếu `groups === null` mà `history.status` khác `'idle'`, gọi phần chụp của `refreshSetup` (bước 3) ngay trong khoá này rồi chọn tiếp. Không trả `null` mãi.
  - Điều kiện `finished > 0` ở `:1602` thay bằng: `picked.needed === 0 && !state.selectionPending && (picked.finished > 0 || onlyFor(state) !== null)`.
  - `activeRun` đang chạy không bị đụng tới. Lượt đó kết thúc và báo cáo như cũ; lần chọn kế tiếp mới áp `only`.
  - Tách `restoreFromCrm` khỏi `pair()`, ghi `restoreGen` ở `applyPairRestore`, gọi `ensureRestore` ở `activeStep` và lúc khởi động như phần Interfaces.
  - Gọi `refreshSetup` ở ba chỗ: trong `publicState`, sau mỗi lần hàng đợi rút xong (chỗ `announce()` sau khi gửi), và khi phần nền khởi động.

- [ ] **Step 5: Test Chromium FAIL rồi PASS**

  Thêm theo mẫu các test `Chromium 1.7.0 nền:`:
  - `Chromium 1.8.0 nền: chụp 15 nhóm khi tới eligibleAt và không chọn nhóm thứ 16`:
    - 16 nhóm có tin thật;
    - trước `eligibleAt`: `groups === null`, `steps.history.state === 'waiting'`, và không có lượt nào được giữ chỗ;
    - qua `eligibleAt` chỉ nhờ alarm `active`, không mở bảng và không xả hàng đợi: `history.status === 'running'` và `setup.groups` có độ dài 15, cùng được ghi ở một lần lưu;
    - kiểm qua mọi lần giữ chỗ (`reservation`): không lần nào chọn nhóm có `lastAt` nhỏ nhất.
  - `Chromium 1.8.0 nền: lên từ 1.7.0, lịch sử đang chạy nhóm ngoài 15`:
    - dựng trạng thái 1.7.0 (không có `setup`, `history.status === 'running'`), với `activeRun` cho nhóm thứ 16;
    - lượt đó vẫn kết thúc và báo kết quả bình thường;
    - **lần giữ chỗ kế tiếp** không phải nhóm 16.
  - `Chromium 1.8.0 nền: lên từ 1.7.0 đã het-nhom thì mở khoá`, với 3 trường hợp:
    - `history.status === 'done'` và 15 nhóm đã xong: `setup.status` thành `'done'` sau `refreshSetup`;
    - không có nhóm nào: `groups` là `[]`, bước tin cũ `'done'`;
    - mọi nhóm trong tập đã thành nhóm ẩn: bước tin cũ `'done'`.
  - `Chromium 1.8.0 nền: qua eligibleAt khi bàn giao chưa xong thì chưa chụp`: `groups` vẫn `null`; bàn giao xong thì được chụp.
  - `Chromium 1.8.0 nền: tài khoản rỗng và ghép lại danh sách không đổi vẫn mở bước đồng bộ`:
    - (a) CRM trả danh sách rỗng, không có tin mới;
    - (b) CRM trả danh sách cũ, không có chat ẩn, không có tin mới;
    - cả hai trường hợp: `syncedAt > 0` mà không có PUT nào, và `serverChats` bằng danh sách đã lọc;
    - (c) danh sách khôi phục có một chat ẩn: có đúng một PUT, PUT đó không chứa chat ẩn, rồi `syncedAt > 0`.
    - cả (a), (b), (c): `restoreGen === pairGen`.
  - `Chromium 1.8.0 nền: đối chiếu danh sách với CRM lỗi, dở dang, chờ, hay từ 1.7.0`, mỗi trường hợp là một test con:
    - **lỗi:** `GET chats` trả HTTP 500 với thân `{"success":true,"data":[]}`. Sau khi `pair()` xong: `restoreGen !== pairGen`, `pairSettled === true` nhưng `syncedAt === 0`, `restoreFailedAt > 0`, `steps.stopped === 'crm-chua-tra-ds'`. Dời đồng hồ thêm 60 giây, CRM giả trả danh sách rỗng, chạy alarm `active`: có đúng một `GET chats` mới, rồi `restoreGen === pairGen` và `syncedAt > 0`.
    - **lỗi rồi dời chưa đủ 60 giây:** alarm `active` chạy mà không có `GET chats` mới.
    - **dở dang:** dựng trạng thái như worker chết giữa `pair()` (`pairSettled: false`, `restoreGen: 0`, `selectedChats: []`, không có `pairRestore`), khởi động lại service worker: `pairSettled` thành `true`, có đúng một `GET chats`, rồi `restoreGen === pairGen`.
    - **chờ danh sách ẩn:** CRM trả 2 chat khi tab chưa gửi danh sách ẩn. Lúc đó `pairRestore` có, `restoreGen !== pairGen`, `syncedAt === 0`. Tab gửi danh sách ẩn rỗng: `pairRestore === null`, `restoreGen === pairGen`, `syncedAt > 0`, không có PUT.
    - **chờ danh sách ẩn, ghi một lần:** bọc `chrome.storage.local.set` để ghi lại mọi lần gọi. Lần gọi có `pairRestore: null` cũng có `restoreGen` và `selectedChats` (hoặc `selectionPending: true` khi có chat ẩn); không lần gọi nào có `restoreGen === pairGen` mà thiếu danh sách chat đã áp. Liên kết khác (giả `restore.link` khác): lần gọi chỉ có `pairRestore: null`, `restoreGen` không đổi.
    - **từ 1.7.0, khớp:** dựng trạng thái 1.7.0 đã ghép, không có `restoreGen` và `setup`, `pairSettled` là `true` hoặc không có, `selectionPending: false`, `history.status === 'running'`. Có 16 nhóm với `lastAt` khác nhau, `serverChats` bằng các khoá đó, `msgSeen[pairedUid]` có tin của cả 16 nhóm, hàng đợi có 2 tin. CRM giả trả đúng 16 nhóm đó, không có `lastAt`, và giữ treo mọi lời gửi tin cho tới khi test thả. Khởi động lại service worker.
      - Ngay sau lần đối chiếu (chờ `restoreGen === pairGen`), trước khi thả lời gửi tin:
        - có đúng một `GET chats` và không có PUT;
        - `selectedChats` bằng hệt bản trước, kể cả `lastAt`;
        - hàng đợi vẫn đúng 2 tin đó;
        - `setup.groups` là 15 nhóm có `lastAt` lớn nhất;
        - `syncedAt === 0`, vì hàng đợi chưa rút hết.
      - Thả lời gửi tin, chờ hàng đợi rút hết: `syncedAt > 0`, vẫn không có PUT.
    - **từ 1.7.0, CRM khác máy:** như trên, nhưng CRM giả trả thêm một nhóm máy không có và một hàng là chat ẩn. Kết quả:
      - không có PUT; `selectedChats`, `serverChats` và hàng đợi không đổi;
      - `restoreMismatch === pairGen`, `steps.stopped === 'ds-crm-khac'`;
      - alarm `active` sau 60 giây không hỏi lại;
      - `setup-skip` trả `{ ok: true }`.
    - **từ 1.7.0, CRM chỉ thiếu chat của máy hay chỉ thêm chat ẩn:** `restoreGen === pairGen`, không có PUT nào do việc đối chiếu.
    - **ghép lại trong lúc đang hỏi:** CRM giả giữ treo `GET chats` của lần ghép 1; ngắt rồi ghép lại (lần ghép 2); thả phản hồi của lần 1. `restoreGen` không bằng `pairGen` của lần 1, và không có thay đổi `selectedChats` nào từ phản hồi đó.
    - **lỗi muộn của lần ghép cũ:** CRM giả giữ treo `GET chats` của lần ghép A; ngắt rồi ghép B, để B đối chiếu xong (`restoreGen` của B bằng `pairGen` của B); thả phản hồi của A dưới dạng 500. B dùng lại đúng `deviceToken` và `crmOrigin` của A (CRM giả trả cùng token). `restoreFailedAt`, `restoreGen`, `restoreMismatch` và `netError` của B không đổi, `steps.stopped` của B vẫn rỗng, và `setup-skip` vẫn trả `{ ok: false }`.
  - `Chromium 1.8.0 nền: đẩy chat khi hàng đợi còn tin, khởi động lại, rút hết thì synced`:
    - đẩy danh sách chat thành công khi `queue` còn 3 tin;
    - khởi động lại service worker;
    - rút hết hàng đợi mà không đổi lựa chọn chat;
    - kết quả: `setup[uid].syncedAt > 0`.
  - `Chromium 1.8.0 nền: ngắt rồi ghép lại cùng UID không khoá; UID khác thì khoá`. Sau khi ngắt, `setup` của UID cũ vẫn còn.
  - `Chromium 1.8.0 nền: nhóm chưa tên đang trong 24 giờ nghỉ không giữ khoá`: `groupAskedAt[id] = now - 1h`, nên `steps.names.state === 'done'`.
  - `Chromium 1.8.0 nền: setup-skip`:
    - không dừng: trả `{ok:false}`;
    - `uid` của UID trước đó: trả `{ok:false}`;
    - có `activeHalt` khớp link và đúng UID: trả `{ok:true}` và `status === 'skipped'`.

  Run: `$S/ext-full.sh <snapdir> '1\.8\.0 nền'`, một container mỗi lần. Expected: PASS.

- [ ] **Step 6: Chạy toàn bộ test Node, kiểm build, rồi commit**

  Run: `cd extensions/zalo && node --test test/core.test.mjs test/connect.test.mjs test/hook.test.mjs test/quickreply-parity.test.mjs && node scripts/build-extension.mjs --check`

  Chạy thêm các test Chromium `1\.4\.0|lịch sử|tên nhóm`, vì các test này dựa vào nhịp cũ. Mốc thời gian trong test sửa theo nhịp mới, không nới phép kiểm.

  Commit: `feat(zalo-ext): lấy tin cũ 15 nhóm, nhịp 15–20 giây, trạng thái khoá lần đầu`.

---

### Task 3: Bấm icon mở bảng, tab rời Zalo

**Files:**
- Modify: `extensions/zalo/manifest.json`: bỏ `action.default_popup`, `version` lên `"1.8.0"`.
- Modify: `extensions/zalo/background.js:2110-2125`: thêm `chrome.action.onClicked`, mở rộng `tabs.onUpdated`.
- Modify: `extensions/zalo/background.js:683-696` (`docMem`, `navSeq`, `goneDocs`, `seenDocs`, `isCurrentDoc`, `noteDoc`, thêm `invalidateDoc`) `:811-816` (`onPageEvent` nhận `recvNav`) và `:2155` (ghi `recvNav`, `seenDocs` lúc nhận).
- Test: `test/core.test.mjs:17`, test `Chromium 1.7.0: manifest và cấu hình bảng bên mặc định` (`chromium.test.mjs:2452`), và test mới.

**Interfaces:**
- Produces: `onActionClick(tab)`, hàm ở tầng trên cùng của `background.js`, được export cho test qua `globalThis` theo cách các test hiện có gọi hàm nền.

- [ ] **Step 1: Sửa và viết test FAIL**
  - `core.test.mjs:17`: `assert.equal(manifest.action.default_popup, undefined)` và `assert.equal(manifest.version, '1.8.0')`.
  - Test 2452: giữ `openPanelOnActionClick === false`, không có `side_panel.default_path`, bảng tắt mặc định và bật cho tab Zalo.
  - Test mới `Chromium 1.8.0: bấm icon trên tab Zalo mở bảng ngay`:
    - thay `chrome.sidePanel.open` bằng hàm ghi lại lời gọi;
    - gọi `onActionClick({ id, url: 'https://chat.zalo.me/', windowId })`;
    - lời gọi được ghi **đồng bộ**: kiểm ngay sau lệnh gọi, chưa qua `await` nào;
    - tham số là `{ tabId: id }`.
  - Test mới `Chromium 1.8.0: bấm icon trên tab khác chuyển sang tab Zalo, không có thì mở một tab`:
    - có tab Zalo: tab đó `active`, số tab không đổi;
    - không có tab Zalo: gọi `onActionClick` hai lần liền nhau, kết quả có đúng 1 tab `https://chat.zalo.me/`.
  - Test mới `Chromium 1.8.0: tab Zalo tải trang khác xoá chat đang mở`:
    - mở chat khách trên tab Zalo;
    - `page.goto('https://example.com/')`, hoặc một URL thử mà world có phục vụ;
    - sau đó `openChats[id]` không còn, và `panel-view` của tab không trả `customer`;
    - `await chrome.sidePanel.getOptions({ tabId: id })` có `enabled === false`;
    - thứ tự: việc xoá chat được xếp hàng trước mọi lần đọc storage bất đồng bộ trong listener. Kiểm bằng cách ghi lại thứ tự gọi;
    - một sự kiện `open-chat` mang **đúng `docId` cũ** gửi tới sau khi điều hướng: chờ handler của nó chạy xong (theo chuỗi `panelEvent`), rồi kiểm `openChats[id]` vẫn trống và `panel-view` không trả `customer`;
    - sau đó một tài liệu Zalo mới (`docOrigin` lớn hơn) vẫn mở được chat khách như thường.
  - Test mới `Chromium 1.8.0: điều hướng khi locked đang bận vẫn chặn open-chat của tài liệu cũ`:
    - mở chat khách trên tab Zalo;
    - đưa vào `locked` một tác vụ treo (promise chỉ thả khi test gọi), qua cách test gọi hàm nền;
    - phát sự kiện `loading` cho tab, rồi gửi `open-chat` mang **đúng `docId` cũ** và chat khách;
    - chờ chuỗi `panelEvent` của tab xả hết, **trong lúc `locked` vẫn treo**: `openChats[id]` không có, và `panel-view` của tab không trả `customer`;
    - thả `locked`: sau khi khoá xả hết, `tabDocs[id].docId === ''`, và `openChats[id]` vẫn không có.
  - Test mới `Chromium 1.8.0: tài liệu chưa kịp ghi mà đã rời trang không mở lại được`:
    - xoá `tabDocs` của tab (chưa từng ghi tài liệu nào), giữ `locked` treo;
    - gửi một `page-start` của tài liệu A, để `noteDoc(A)` nằm chờ khoá;
    - phát `loading` cho tab, rồi gửi `open-chat` của A mang chat khách;
    - chờ chuỗi `panelEvent` xả hết, rồi thả `locked` và chờ khoá xả hết: `docMem` không phải A, `tabDocs[id]?.docId` không phải A, `openChats[id]` không có, `panel-view` không trả `customer`;
    - gửi `page-start` rồi `open-chat` của tài liệu B (`docOrigin` lớn hơn): B mở được chat khách, và `tabDocs[id].docId === B` sau khi khoá xả hết, tức `invalidateDoc` đang chờ không đè B.
  - Test mới `Chromium 1.8.0: sự kiện muộn của tài liệu cũ hơn không che tài liệu vừa rời`:
    - xoá `tabDocs` của tab, giữ `locked` treo;
    - gửi `page-start` của A (để `noteDoc(A)` chờ khoá), rồi một sự kiện muộn của tài liệu Z cũ hơn (`docOrigin` nhỏ hơn A);
    - phát `loading`, thả `locked`, chờ khoá xả hết;
    - gửi `open-chat` muộn của A mang chat khách: `openChats[id]` không có, `panel-view` không trả `customer`, `tabDocs[id]?.docId` không phải A.
  - Test mới `Chromium 1.8.0: tài liệu mới được nhận trong lúc chờ khoá thì không bị xoá`:
    - giữ `locked` treo, phát `loading`, rồi gửi sự kiện của tài liệu mới (`docOrigin` lớn hơn) để `noteDoc` vào hàng chờ khoá;
    - thả `locked`: `tabDocs[id].docId` là `docId` mới, và `open-chat` của tài liệu mới vẫn mở được chat khách.
  - Test mới `Chromium 1.8.0: đăng ký listener bấm icon`: `chrome.action.onClicked.hasListeners() === true`.

- [ ] **Step 2: Chạy, phải FAIL**

- [ ] **Step 3: Viết code**
  - `onActionClick(tab)`: nếu `isZaloUrl(tab.url)` thì `chrome.sidePanel.open({ tabId: tab.id }).catch(() => {})`. Phải là câu lệnh đầu tiên, không có `await` trước nó.
  - Nếu không phải tab Zalo: chặn bấm đúp bằng một promise dùng chung (`openingZalo ??= ...finally(() => openingZalo = null)`). Bên trong:
    - `chrome.tabs.query({ url: ZALO_URLS })`;
    - có tab thì `chrome.tabs.update(found.id, { active: true })` và `chrome.windows.update(found.windowId, { focused: true })`;
    - không có thì `chrome.tabs.create({ url: 'https://chat.zalo.me/' })`.
  - **Cổng tài liệu trong bộ nhớ.** Thêm cạnh `loadTabDocs` (`:683`) ba `Map` sống trong worker:
    - `docMem`: tabId → `docId` hiện hành, `''` là "đã rời trang";
    - `navSeq`: tabId → số lần tab bắt đầu tải trang mới;
    - `goneDocs`: tabId → `Set` các `docId` đã rời trang, giữ tối đa 20 mã mới nhất mỗi tab;
    - `seenDocs`: tabId → `Set` mọi `docId` **nhận** được kể từ lần tải trang gần nhất (không chỉ mã cuối), cũng tối đa 20.
  - Ghi nhận lúc nhận: trong listener `chrome.runtime.onMessage` (`:2148`), nhánh `page-event`, ngay sau `const data` (`:2155`) và trước mọi lệnh khác, đều là câu lệnh đồng bộ chạy trước khi sự kiện vào bất kỳ hàng đợi nào (`receivePanelOpen`, `onPageEvent`, `locked`):
    - `const recvNav = navSeq.get(id) || 0`;
    - nếu `typeof data?.docId === 'string' && data.docId` thì thêm `data.docId` vào `seenDocs[id]`.

    `recvNav` được truyền qua `onPageEvent` (tham số thứ 7 mới, đường phát lại `:929` không truyền vì không gọi `noteDoc`) tới `noteDoc(tabId, data, recvNav)` ở `:816`.
  - `isCurrentDoc(tabId, data)`:
    - `goneDocs.get(tabId)?.has(data.docId)` thì trả `false`;
    - có `docMem.has(tabId)` thì trả `docMem.get(tabId) !== '' && docMem.get(tabId) === data.docId`, **không** đọc storage;
    - còn lại đọc storage như cũ. Worker mới có các `Map` rỗng nên dùng storage, mà storage đã được ghi bởi `invalidateDoc` trước khi worker cũ chết.
  - `noteDoc(tabId, data, recvNav)` (`:686`): sau `await loadTabDocs()` và `nextTabDoc`, ngay trước `docMem.set`, kiểm lại **đồng bộ**: `(navSeq.get(tabId) || 0) !== recvNav` (sự kiện nhận trước một lần tải trang, tức của tài liệu đã rời) hoặc `goneDocs.get(tabId)?.has(data.docId)` thì return, không ghi gì. Khi `changed` thì `docMem.set(tabId, doc.docId)` ở câu lệnh kế tiếp, trước `await` đầu tiên sau đó.
  - `tabs.onUpdated`, khi `change.status === 'loading'`, theo đúng thứ tự, tất cả trước mọi `await`:
    1. Chuyển mọi mã trong `seenDocs[id]` cùng `docMem.get(id)` (nếu có và khác `''`) vào `goneDocs[id]`, rồi làm rỗng `seenDocs[id]`; `docMem.set(id, '')`; `const seq = (navSeq.get(id) || 0) + 1; navSeq.set(id, seq)`. Từ đây, mọi handler `open-chat` hay `noteDoc` của tài liệu vừa rời, dù đã nằm chờ trong `panelEvent` hay `locked`, đều bị từ chối khi tới lượt.
    2. `panelEvent(id, () => setOpenChat(id, null))`. `setOpenChat` với chat không có sẵn coi như không làm gì. Handler `open-chat` nào đã chạy trước bước 1 thì kết quả của nó bị lệnh này xoá.
    3. `locked(() => invalidateDoc(id, seq))`, với `seq` là hằng đã chụp ở bước 1. `invalidateDoc(tabId, seq)` là hàm mới, đặt cạnh `noteDoc`, chỉ để ghi xuống storage:
      - `navSeq.get(tabId) !== seq` (đã có lần điều hướng mới hơn, lần đó sẽ tự ghi) hoặc `docMem.get(tabId) !== ''` (một tài liệu mới đã được `noteDoc` nhận trong lúc chờ khoá): không làm gì, để không đè tài liệu mới;
      - không thì đặt `tabDocs[tabId] = { docOrigin: tabDocs[tabId]?.docOrigin ?? 0, docId: '' }`;
      - đặt `hiddenTabs[tabId] = ''` và xoá `hiddenDocs[tabId]`, giống `noteDoc`.

      Từ đó `isCurrentDoc` từ chối mọi sự kiện mang `docId` cũ, cả trong worker này (nhờ `goneDocs`/`docMem`) lẫn worker sau (nhờ storage). Tài liệu mới có `docOrigin` lớn hơn vẫn được `nextTabDoc` (`core.js:1174`) nhận. Sự kiện của tài liệu đã rời bị bỏ, đúng như cách `isCurrentDoc` vẫn bỏ sự kiện của tài liệu cũ hiện nay.

      Hạn chế đã biết:
      - Zalo quay lại từ bfcache với đúng tài liệu cũ: bảng bị chặn tới khi tải lại trang. Đây là hướng an toàn.
      - Một tài liệu chưa gửi sự kiện nào trước lúc rời trang, rồi có sự kiện tới muộn sau `loading`: tiện ích không biết mã của nó nên có thể nhận tạm. Sự kiện đầu tiên của tài liệu mới (`docOrigin` lớn hơn) sẽ thay nó và xoá chat đang mở (`noteDoc` `:690`).
    - Nếu không có `change.url`, vì Chrome không cho biết URL của trang ngoài quyền host, thì xác định lại bằng `chrome.tabs.get(id)`. `tab.url` không có hoặc không phải Zalo thì `setOptions({ tabId: id, enabled: false })`.
    - Chỉ bật bảng cho tab được xác định rõ là Zalo.

- [ ] **Step 4: Chạy lại Task 3 cùng các test `1\.7\.0` cũ của bảng, phải PASS**

  Run: `$S/ext-full.sh <snapdir> '1\.8\.0: bấm|tải trang khác|manifest|1\.7\.0'`

- [ ] **Step 5: Commit**

  Commit: `feat(zalo-ext): bấm icon mở bảng bên, tab rời Zalo xoá chat đang mở`.

---

### Task 4: Giao diện bảng bên kiểu ZChat và màn khoá

**Files:**
- Create: `extensions/zalo/panel-home.js`.
- Modify: `extensions/zalo/panel.html`, `panel.css`, `panel.js`, `popup.js:306`, `popup.css`, `core.js` (`matchFeature`), `background.js:215-219` (`panel-open-crm` nhận `page`).
- Test: `test/core.test.mjs`, `test/chromium.test.mjs`.

**Interfaces:**
- Consumes:
  - `publicState().setup`, `status`, `history`, `groupNames`, `halt`, `queueCount`, `lastSentAt`, `chats`, `crmName` (Task 2), lấy qua `{ type: 'get-state' }`;
  - thông báo trạng thái mà popup đang nghe;
  - `panel-view` và các `panel-*` của 1.7.0.
- Produces:
  - `core.matchFeature(label: string, query: string) -> boolean`: dùng `normalizeQuickReplySearch` cho cả hai vế; `query` rỗng thì trả `true`.
  - `panel-open-crm` nhận thêm `page: 'inbox' | 'customers'`. Có `page` thì mở `${crmOrigin}/inbox` hoặc `${crmOrigin}/customers` và bỏ qua `customerId`. Giá trị khác thì trả `stale`.
  - **Một bộ điều khiển duy nhất ở `panel-home.js` sở hữu `#panel` và mọi lần làm mới.**
    - Bỏ khỏi `panel.js` ba listener: `chrome.runtime.onMessage` (`panel-changed`), `chrome.tabs.onActivated` và `visibilitychange` (`panel.js:70-73`), cùng lệnh tự chạy `load()` ở cuối tệp.
    - Bộ điều khiển nghe thêm `state-changed` (`background.js:457`, gửi kèm `state`). Kết quả của lần `get-state` nào bắt đầu trước thông báo đó thì bỏ (đếm bằng `stateToken`). Mỗi lần nhận, nó tính trạng thái đích từ `state` đi kèm: `connect` (chưa ghép), `lock` (`setup.status === 'running'`) hoặc "mở" (`done`/`skipped`).
      - Đích là "mở", bảng đang ở `home` hoặc `screen:*`, và `pairedUid` không đổi so với lần trước: **giữ nguyên màn đang mở**. Không tăng `viewToken`, không xoá DOM; chỉ cập nhật dòng phụ của ô và trạng thái đầu bảng. Bản nháp ghi chú đang gõ còn nguyên.
      - Các trường hợp còn lại (đổi sang `connect` hay `lock`, đổi `pairedUid`, hay đang ở `connect`/`lock` mà nay mở): chuyển trạng thái, tăng `viewToken`, xoá DOM màn riêng ngay. Đích "mở" từ `connect`/`lock` thì vào `home`.
    - Bộ điều khiển đăng ký lại ba listener đó, giữ `current.tabId` và `?tab=N` như cũ.
    - Bộ điều khiển có 4 trạng thái:
      - `connect`: chưa ghép, hiện iframe `popup.html?view=panel`;
      - `lock`: `setup.status === 'running'`;
      - `home`;
      - `screen:<id>`.
  - **Điều kiện được hỏi khách (local).** Bộ điều khiển chỉ gửi `panel-view` khi đủ cả hai điều kiện:
    - trạng thái là `home` hoặc `screen:*`;
    - `get-state` cho thấy đã ghép và `setup.status` là `done` hoặc `skipped`.

    Ở `connect` và `lock`, mọi sự kiện làm mới chỉ cập nhật `get-state`, không gửi `panel-view` hay `panel-*`.
  - **Huỷ dữ liệu khách cũ.** Mỗi lần nhận `panel-changed`, đổi tab, hay đổi trạng thái:
    - tăng `viewToken`, xoá bộ nhớ đệm khách (`lastView`) và DOM của màn riêng ngay lập tức, trước khi hỏi lại;
    - phản hồi `panel-view` hoặc `panel-*` mang `viewToken` cũ thì bỏ, không vẽ. Việc này làm thêm, cơ chế `seq` của 1.7.0 vẫn giữ.
  - `panel.js` xuất `globalThis.ZaloPanel = { load(tabId, viewToken) -> Promise<view|null>, renderCustomerScreen(el, screen, view), renderRepliesScreen(el, view) }`.
    - `screen` thuộc tập `'customer' | 'tags' | 'notes' | 'history'`.
    - Các hàm vẽ vào `el` thay vì `#panel`, giữ `seq`, `send` và các phép kiểm stale như cũ.
  - Ranh giới gửi lệnh giữ nguyên:
    - iframe `popup.html?view=panel` chỉ gửi lệnh trang riêng (`get-state`, `connect-*`, `disconnect`, `technical-report`, `halt-clear`, `setup-skip`);
    - `panel-*` chỉ nhận từ `panel.html` (`background.js:2170-2175`).
  - `stopText` chuyển sang `core.js`, kèm bảng chữ hiển thị đặt tên mới là `NAME_REASON_TEXT`. Giữ nguyên `NAME_REASONS` của core, vì đó là tập kiểm hợp lệ (`core.js:776`). `stopText('crm-chua-tra-ds')` trả đúng chữ `Chưa lấy được danh sách chat từ CRM. Tiện ích tự thử lại mỗi phút.` `stopText('ds-crm-khac')` trả đúng chữ `Danh sách chat trên CRM có chat chưa có ở máy này. Bấm Bỏ qua, dùng luôn để dùng tiếp.`

- [ ] **Step 1: Test core FAIL**

  ```js
  test('1.8.0: tìm chức năng không phân biệt dấu', () => {
    assert.equal(core.matchFeature('Ghi chú', 'ghi chu'), true)
    assert.equal(core.matchFeature('Tin mẫu', 'ghi chu'), false)
    assert.equal(core.matchFeature('Thẻ', ''), true)
  })
  ```

- [ ] **Step 2: Test Chromium FAIL**

  Theo mẫu `Chromium 1.7.0: trang khách, chép tin mẫu…`:
  - `Chromium 1.8.0: màn khoá hiện 3 bước, chặn ô khách, vẫn có Kết nối, Chép báo cáo, Ngắt` (AC6):
    - `setup.status = 'running'`;
    - thấy chữ `Đang chuẩn bị dữ liệu`, `1. Đồng bộ chat`, `2. Tin cũ`, `3. Tên nhóm`;
    - không có ô `Khách đang chat`;
    - ghi lại mọi `chrome.runtime.sendMessage` của trang bảng bằng cách bọc hàm trong trang trước khi nạp script, và mọi yêu cầu tới CRM giả: không có `panel-view`, `panel-*` hay `panel/chat`, kể cả sau khi đổi tab, phát `panel-changed` và `visibilitychange`;
    - từ màn khoá, bấm được `Kết nối` (mở màn iframe), `Chép báo cáo` (bộ nhớ tạm có báo cáo) và `Ngắt kết nối` (sau `confirm`, trạng thái chưa ghép).
  - `Chromium 1.8.0: dừng an toàn trên màn khoá có Gỡ dừng an toàn và Bỏ qua, dùng luôn` (AC8):
    - bấm `Gỡ dừng an toàn` thì gửi đúng `{ type: 'halt-clear', link, haltSeq }`;
    - bấm `Bỏ qua, dùng luôn` thì thấy màn ô;
    - ô `Tin cũ` có lớp cảnh báo.
  - `Chromium 1.8.0: hết khoá thì hiện 5 nhóm ô và ô tìm lọc theo tên` (AC7, AC11):
    - thấy 5 tiêu đề `KHÁCH HÀNG`, `TIN MẪU`, `DỮ LIỆU CRM`, `ĐỒNG BỘ`, `HỆ THỐNG`;
    - gõ `ghi chu` thì chỉ còn ô `Ghi chú`.
  - `Chromium 1.8.0: ô Khách đang chat mở màn riêng, quay lại về màn ô`:
    - dòng phụ của ô là tên khách;
    - màn riêng có `← Khách đang chat`, tên, SĐT, thẻ, nút `Mở trong CRM`.
  - `Chromium 1.8.0: đang ở màn khách A rồi bấm chat ẩn` (Review Focus 5):
    - CRM giả giữ treo phản hồi `panel/chat` của khách A;
    - bấm chat ẩn, rồi mới thả phản hồi của A;
    - tên khách A biến khỏi DOM ngay khi nhận `panel-changed`, trước khi thả phản hồi;
    - màn riêng hiện `Không hiện cho chat này`;
    - sau lần bấm, chỉ được có lần đọc `panel-view` cục bộ (trả `blocked`). Không có `panel-tags`, `panel-quick-replies`, `panel-note`, `panel-tag` hay `panel-open-crm`, và không có yêu cầu CRM nào cho chat ẩn;
    - thả phản hồi của A xong, DOM vẫn không có tên A (không vẽ lại).
  - Sửa hai test cũ `Chromium 1.7.0: trang khách, chép tin mẫu, ghi chú, gỡ thẻ…` (`chromium.test.mjs:2214`) và `Chromium 1.7.0: phản hồi ghi chú và tin mẫu cũ không thay khách mới` (`:2425`):
    - đặt `setup` là `done` trước;
    - đi qua màn ô rồi vào màn riêng tương ứng;
    - giữ nguyên mọi phép kiểm phản hồi cũ và stale.
  - `Chromium 1.8.0: Xuất hội thoại và File khách mở đúng trang CRM`: mở đúng 1 tab, URL kết thúc bằng `/inbox` hoặc `/customers`.
  - `Chromium 1.8.0: chưa ghép thì bảng hiện màn kết nối trong iframe`:
    - có iframe `popup.html?view=panel`, và trong iframe thấy nút `Kết nối`;
    - bấm `Kết nối` trong iframe thì chạy hết luồng ghép với CRM giả, như test ghép hiện có;
    - sau khi ghép, bảng tự chuyển sang `lock`, chỉ nhờ `state-changed`: không đổi tab, không `visibilitychange`, không bấm chat.
  - `Chromium 1.8.0: thông báo trạng thái không đẩy người dùng khỏi màn Ghi chú`:
    - `setup` là `done`, vào màn `Ghi chú`, gõ một bản nháp;
    - phần nền `announce()` vì một việc không liên quan (ví dụ hàng đợi rút xong), UID không đổi: vẫn ở màn `Ghi chú`, ô nhập còn đúng bản nháp;
    - sau đó ngắt kết nối: ngay khi nhận `state-changed`, bảng sang `connect`, màn `Ghi chú` và bản nháp biến khỏi DOM.
  - `Chromium 1.8.0: khoá tự mở khi setup xong`: phần nền đổi `setup.status` từ `running` sang `done` rồi `announce()`. Bảng chuyển sang màn ô mà không cần đổi tab, `visibilitychange` hay bấm chat.

- [ ] **Step 3: Viết giao diện**
  - **Bố cục, chữ và màu** theo bản mẫu `mau-bang-ben-1.8.0.html` (màn 1–5) và bảng ô ở spec §3.4.
  - **Icon:** dùng ký tự emoji như bản mẫu. Không tải ảnh hay font ngoài. CSP của manifest không đổi.
  - **Dòng phụ của ô:** chỉ lấy từ `get-state` và lần `panel-view` gần nhất. Không gọi CRM chỉ để vẽ ô.
  - **Chat ẩn hoặc chưa rõ:** ô khách thêm lớp `off`, dòng phụ là `Không hiện cho chat này`, bấm không làm gì.
  - **Ô `Gỡ dừng an toàn`** chỉ hiện khi `halt`, và gửi `{ type: 'halt-clear', link, haltSeq }` như popup.
  - **Ô `Ngắt kết nối`** gọi `confirm('Ngắt kết nối tiện ích với CRM?')`, rồi gửi `{ type: 'disconnect' }`.
  - **Ô `Chép báo cáo`** gửi `technical-report` rồi chép vào bộ nhớ tạm như popup, báo `Đã chép`.
  - **Màn khoá:**
    - thời gian còn lại lấy từ `setup.etaMs`, làm tròn lên theo phút: `Còn khoảng N phút`;
    - lý do dừng dùng `core.stopText`. Chuyển từ `popup.js` sang cùng mọi bảng tra mà nó dùng, rồi cho popup gọi bản trong core.
  - **`popup.js` với `?view=panel`:**
    - thêm lớp `panel-view` cho `body`;
    - `popup.css` giấu `#menu-button`, `#open-panel-button`, `#chat-section`, `#history-section`, `#metrics` và `.top`;
    - luồng ghép giữ nguyên.

- [ ] **Step 4: Chạy test core và các test Chromium `1\.8\.0|1\.7\.0`, phải PASS**

  Chạy từng container một. Test nào fail thì chạy lại riêng trước khi kết luận là flake, và ghi lại trong báo cáo.

- [ ] **Step 5: Commit**

  Commit: `feat(zalo-ext): bảng bên kiểu ZChat với ô chức năng và màn khoá lần đầu`.

---

### Task 5: README, kiểm toàn bộ, zip bản dev

**Files:**
- Modify: `extensions/zalo/README.md`. Thêm mục "Bản 1.8.0":
  - bấm icon để mở bảng;
  - bảng khoá lần đầu và lối "Bỏ qua, dùng luôn";
  - tin cũ chỉ lấy cho 15 nhóm có tin gần nhất lúc bắt đầu, nhóm khác chỉ có tin Zalo Web tự tải;
  - nhịp 15–20 giây;
  - danh sách thử tay ở spec §4.

- [ ] **Step 1: Chạy toàn bộ test Node, `build-extension.mjs --check`, rồi toàn bộ test Chromium (một container)**

  Expected: 0 fail. Fail lẻ thì chạy lại riêng và ghi rõ trong báo cáo.

- [ ] **Step 2: Commit README**

  Commit: `docs(zalo-ext): ghi bản 1.8.0`.

- [ ] **Step 3: Zip bản dev**

  Đóng gói tiền tố `zalo/` theo cách đã làm với 1.7.0, ra tệp `/work/outbox/AutomationVNI/zalo-extension/zalo-extension-1.8.0.zip`.
