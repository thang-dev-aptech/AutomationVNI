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
- Nhịp mới: tiện ích `PACE = { MIN_GAP_MS: 15000, JITTER_MS: 5000, HOUR_CAP: 60, DAY_CAP: 200 }`. CRM cấp lượt cùng máy sớm nhất ở `max(GrantedAt + 15 s, NotAfter + Slack)`.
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

### Task 2: Tiện ích: nhịp 15 giây, 15 nhóm, trạng thái khoá lần đầu

**Files:**
- Modify: `extensions/zalo/core.js:676` (`PACE`), `:1060` (`pickHistoryGroup`), và `api` ở `:1437`.
- Modify: `extensions/zalo/background.js`:
  - `historyPublic` `:424`;
  - `publicState` `:433`;
  - `pickGroup` `:1350`;
  - chỗ chuyển lịch sử sang `running` `:1742`;
  - `technicalReport` `:1832`;
  - `handleOwnPage` `:2128`.
- Test: `extensions/zalo/test/core.test.mjs` (sửa dòng 167, thêm test mới), `extensions/zalo/test/chromium.test.mjs`.

**Interfaces:**
- Produces (core):
  - `SETUP_GROUPS = 15`.
  - `pickSetupGroups(chats: {threadId,isGroup,lastAt}[], hidden, max = SETUP_GROUPS) -> string[]`:
    - trả mã nhóm chuẩn (`canonicalGroupId`), không trùng;
    - bỏ nhóm ẩn (`isHiddenGroup`);
    - xếp `lastAt` giảm dần, trùng thì theo mã tăng dần;
    - lấy tối đa `max` nhóm.
  - `pickHistoryGroup({ ..., only })`: `only` là `Set<string>` hoặc `null`/`undefined`. Khi có `only`, nhóm ngoài tập này bị bỏ hẳn: không tính vào `needed` hay `finished`, không vào `next`, không vào `duplicates`.
  - `setupSteps({ connected, knowsHidden, synced, groups, historyPicked, namesLeft, halt, historyStatus, historyReason, namesStatus, namesReason }) -> { sync, history, names, done, stopped }`:
    - `sync`: `'done'` khi `connected && knowsHidden && synced`, không thì `'running'`.
    - `history`: `{ state: 'waiting'|'running'|'done', done, total }`. `waiting` khi `groups == null`. `done` khi `groups` đã có và `historyPicked.needed === 0`.
    - `names`: `{ state: 'running'|'done', left }`. `done` khi `namesLeft === 0`.
    - `done`: `true` khi cả 3 bước là `'done'`.
    - `stopped`: lý do dừng (`string`, rỗng nếu không dừng). Lấy lần lượt: `halt?.reason`; `historyReason` nếu `historyStatus === 'paused'`; `namesReason` nếu `namesStatus === 'paused'`.
  - `setupEtaMs({ historyLeft, namesLeft, pace = PACE }) -> number`: số lời gọi còn lại là `historyLeft * HISTORY_MAX_CALLS + Math.ceil(namesLeft / NAME_BATCH)`, nhân `pace.MIN_GAP_MS + pace.JITTER_MS / 2`.
- Produces (background):
  - `chrome.storage.local.setup = { [uid]: { status: 'running'|'done'|'skipped', groups: string[]|null, startedAt: number, syncedAt: number } }`.
  - `publicState().setup = { status, steps: setupSteps(...), etaMs }`, hoặc `null` khi chưa ghép.
  - Lệnh mới `{ type: 'setup-skip' }` (chỉ từ trang của tiện ích). Nhận khi `steps.stopped !== ''`; khi đó đặt `status = 'skipped'` và trả `{ ok: true }`. Không dừng thì trả `{ ok: false }`.

- [ ] **Step 1: Viết test core FAIL**

  Thêm vào `test/core.test.mjs`:

  ```js
  test('1.8.0: nhịp 15 giây', () => {
    assert.deepEqual(core.PACE, { MIN_GAP_MS: 15000, JITTER_MS: 5000, HOUR_CAP: 60, DAY_CAP: 200 })
  })
  test('1.8.0: chọn 15 nhóm có tin gần nhất, bỏ nhóm ẩn và cá nhân', () => {
    const chats = Array.from({ length: 20 }, (_, i) => ({ threadId: `g${100 + i}`, isGroup: true, lastAt: i }))
    chats.push({ threadId: 'u1', isGroup: false, lastAt: 999 })
    const hidden = new Set(['g119'])
    const ids = core.pickSetupGroups(chats, hidden)
    assert.equal(ids.length, 15)
    assert.ok(!ids.includes(core.canonicalGroupId('g119')))
    assert.equal(ids[0], core.canonicalGroupId('g118'))
  })
  test('1.8.0: pickHistoryGroup chỉ xét nhóm trong only', () => { /* 3 nhóm, only = 1 nhóm: needed + finished === 1, next.groupId là nhóm đó; only rỗng: next null, needed 0 */ })
  test('1.8.0: setupSteps', () => { /* groups null → history.state 'waiting', done false; đủ 3 điều kiện → done true; halt {reason:'chua-ban-giao'} → stopped 'chua-ban-giao' */ })
  test('1.8.0: setupEtaMs', () => {
    assert.equal(core.setupEtaMs({ historyLeft: 2, namesLeft: 21 }), (2 * 2 + 2) * 17500)
  })
  ```

  Sửa dòng 167 theo `PACE` mới.

  Viết đúng cú pháp trong `test/core.test.mjs`: dùng biến `core` và hàm `canonicalGroupId` như test có sẵn trong tệp. Nếu mã nhóm thử cần tiền tố khác để `canonicalGroupId` nhận, thì sửa mã nhóm thử, không đổi ý của phép kiểm.

- [ ] **Step 2: Chạy, phải FAIL**

  Run: `cd extensions/zalo && node --test test/core.test.mjs`

  Expected: FAIL vì các hàm chưa có và `PACE` cũ.

- [ ] **Step 3: Viết các hàm core theo Interfaces, thêm vào `api`**

- [ ] **Step 4: Nối vào phần nền**

  - `pickGroup` và `historyPublic` truyền `only`. Giá trị là `new Set(setup[uid].groups)` khi `setup[uid]?.groups` là mảng; còn lại là `null`.
  - Tạo `setup[uid] = { status: 'running', groups: null, startedAt: now, syncedAt: 0 }` khi đã ghép mà `setup[uid]` chưa có. Đặt lời gọi trong `publicState` (qua `locked`). Máy lên từ 1.7.0 vì vậy cũng có `setup`.
  - Lúc lịch sử chuyển sang `running` (`:1742`), hoặc ở lần `pickGroup` đầu tiên khi `groups === null`, chụp `groups = pickSetupGroups(sendableGroupChats(state), hidden)`.
  - Chỉ đặt `syncedAt = Date.now()` khi hai điều kiện cùng đúng: `pushSelectionOnce` vừa lưu `selectionPending: false`, và hàng đợi `queue` đếm được 0 ngay sau đó. Đã có `syncedAt` thì không đổi.
  - Khi `setupSteps(...).done` và `status === 'running'`, đặt `status = 'done'`.
  - `technicalReport`: thêm `setup: { status, nhom: groups?.length ?? null, synced: !!syncedAt }`. Không ghi mã nhóm.

- [ ] **Step 5: Test Chromium FAIL rồi PASS**

  Thêm vào `test/chromium.test.mjs`, theo mẫu các test `Chromium 1.7.0 nền:` có sẵn:
  - `Chromium 1.8.0 nền: setup chụp 15 nhóm khi lịch sử bắt đầu và bỏ nhóm thứ 16`:
    - tạo 16 nhóm có tin thật;
    - `setup.groups` có độ dài 15;
    - `pickGroup` không bao giờ trả nhóm có `lastAt` nhỏ nhất.
  - `Chromium 1.8.0 nền: lên từ 1.7.0 khi lịch sử đang chạy nhóm ngoài 15`:
    - lịch sử đang `running` với nhóm thứ 16 đang có `activeRun`;
    - lần chọn kế tiếp không chọn nhóm 16;
    - `activeRun` đang chạy không bị xoá giữa chừng.
  - `Chromium 1.8.0 nền: setup chưa chụp trước eligibleAt`: trước `eligibleAt`, `groups === null` và `steps.history.state === 'waiting'`.
  - `Chromium 1.8.0 nền: ghép lại cùng UID không khoá lại, UID khác thì khoá`.
  - `Chromium 1.8.0 nền: setup-skip chỉ nhận khi đang dừng`:
    - không dừng thì trả `{ok:false}`;
    - có `activeHalt` khớp link thì trả `{ok:true}` và `status === 'skipped'`.

  Run: `$S/ext-full.sh <snapdir> '1\.8\.0 nền'`. Snapdir là bản `git archive` của commit đang làm. Chạy một container mỗi lần.

  Expected: PASS.

- [ ] **Step 6: Chạy toàn bộ test Node, kiểm build, rồi commit**

  Run: `cd extensions/zalo && node --test test/core.test.mjs test/connect.test.mjs test/hook.test.mjs test/quickreply-parity.test.mjs && node scripts/build-extension.mjs --check`

  Commit: `feat(zalo-ext): lấy tin cũ 15 nhóm, nhịp 15 giây, trạng thái khoá lần đầu`.

---

### Task 3: Bấm icon mở bảng, tab rời Zalo

**Files:**
- Modify: `extensions/zalo/manifest.json`: bỏ `action.default_popup`, `version` lên `"1.8.0"`.
- Modify: `extensions/zalo/background.js:2110-2125`: thêm `chrome.action.onClicked`, mở rộng `tabs.onUpdated`.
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
    - sau đó `openChats[id]` không còn, và `panel-view` của tab không trả `customer`.

- [ ] **Step 2: Chạy, phải FAIL**

- [ ] **Step 3: Viết code**
  - `onActionClick(tab)`: nếu `isZaloUrl(tab.url)` thì `chrome.sidePanel.open({ tabId: tab.id }).catch(() => {})`. Phải là câu lệnh đầu tiên, không có `await` trước nó.
  - Nếu không phải tab Zalo: chặn bấm đúp bằng một promise dùng chung (`openingZalo ??= ...finally(() => openingZalo = null)`). Bên trong:
    - `chrome.tabs.query({ url: ZALO_URLS })`;
    - có tab thì `chrome.tabs.update(found.id, { active: true })` và `chrome.windows.update(found.windowId, { focused: true })`;
    - không có thì `chrome.tabs.create({ url: 'https://chat.zalo.me/' })`.
  - `tabs.onUpdated`: khi `change.status === 'loading'` và có `openChats[id]` trong `chrome.storage.session`, gọi `panelEvent(id, () => setOpenChat(id, null))` trước nhánh bật/tắt bảng.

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
  - `panel.js` xuất `globalThis.ZaloPanel = { renderCustomerScreen(el, screen), renderRepliesScreen(el) }`. `screen` thuộc tập `'customer' | 'tags' | 'notes' | 'history'`. Các hàm này vẽ vào `el` thay vì `#panel`, và giữ nguyên `seq`, `send`, `load`, cách bám theo tab đang mở.
  - `panel-home.js` sở hữu `#panel`. Bảng bên có 4 trạng thái:
    - `connect`: chưa ghép, hiện iframe `popup.html?view=panel`;
    - `lock`: `setup.status === 'running'`;
    - `home`;
    - `screen:<id>`.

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
    - không có yêu cầu `panel/chat` nào tới CRM giả.
  - `Chromium 1.8.0: dừng an toàn trên màn khoá có Gỡ dừng an toàn và Bỏ qua, dùng luôn` (AC8):
    - bấm `Bỏ qua, dùng luôn` thì thấy màn ô;
    - ô `Tin cũ` có lớp cảnh báo.
  - `Chromium 1.8.0: hết khoá thì hiện 5 nhóm ô và ô tìm lọc theo tên` (AC7, AC11):
    - thấy 5 tiêu đề `KHÁCH HÀNG`, `TIN MẪU`, `DỮ LIỆU CRM`, `ĐỒNG BỘ`, `HỆ THỐNG`;
    - gõ `ghi chu` thì chỉ còn ô `Ghi chú`.
  - `Chromium 1.8.0: ô Khách đang chat mở màn riêng, quay lại về màn ô`:
    - dòng phụ của ô là tên khách;
    - màn riêng có `← Khách đang chat`, tên, SĐT, thẻ, nút `Mở trong CRM`.
  - `Chromium 1.8.0: đang ở màn khách A rồi bấm chat ẩn` (Review Focus 5):
    - màn riêng hiện `Không hiện cho chat này`;
    - DOM không còn tên khách A;
    - không có `panel-*` nào sau lần bấm.
  - `Chromium 1.8.0: Xuất hội thoại và File khách mở đúng trang CRM`: mở đúng 1 tab, URL kết thúc bằng `/inbox` hoặc `/customers`.
  - `Chromium 1.8.0: chưa ghép thì bảng hiện màn kết nối trong iframe`: có iframe `popup.html?view=panel`, và trong iframe thấy nút `Kết nối`.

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
    - lý do dừng dùng `stopText` của popup. Chuyển `stopText` và `NAME_REASONS` từ `popup.js` sang `core.js` để hai trang dùng chung, và giữ test parity nếu có.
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
