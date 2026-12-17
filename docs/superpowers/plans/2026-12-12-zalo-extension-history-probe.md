# Tiện ích Zalo: bộ giới hạn tốc độ và bản thử "xin tin cũ" — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tiện ích gửi được đúng một lệnh 510 (chat cá nhân) và một lệnh 511 (nhóm) qua websocket của trang Zalo Web, đi qua bộ giới hạn tốc độ, rồi ghi kết quả vào báo cáo kỹ thuật để chủ dự án thử trên Zalo thật.

**Architecture:** Bộ giới hạn tốc độ là hàm thuần trong `core.js`. Phần nền (`background.js`) là nơi duy nhất quyết định khi nào được gọi. Lệnh đi theo đường `background → bridge.js → sự kiện DOM → hook.js`. Hook gửi gói trên đúng socket đã nhận khoá phiên (cmd 1), và tự chặn thêm một lớp nếu hai lần gửi cách nhau dưới 30 giây. Gói trả về đi theo đường nghe thụ động hiện có.

**Tech Stack:** Chrome MV3 (service worker, content script MAIN world), JS thuần, `node --test`, Chromium thật qua Playwright container.

**Spec:** `docs/superpowers/specs/2026-12-12-zalo-extension-history-fetch-design.md`. Đợt này làm mục 2 (giới hạn tốc độ), mục "Rủi ro: thử trên Zalo thật", và AC1, AC3, AC6. Đợt 2 (bước 1 đầy đủ, bước 2, tiến độ lưu ở CRM, nút trong CRM) sẽ lập kế hoạch sau khi có kết quả thử.

## Global Constraints

- Làm trong worktree `/work/projects/AutomationVNI/.claude/worktrees/zalo-extension`, nhánh `codex/zalo-extension`. Không push, không merge, không mở PR.
- Không gọi Zalo thật, không đăng nhập Zalo. Chỉ test bằng Zalo giả có sẵn trong `extensions/zalo/test/chromium.test.mjs`.
- Giá trị giới hạn (lấy nguyên từ spec): `MIN_GAP_MS = 30000`, `JITTER_MS = 30000`, `HOUR_CAP = 60`, `DAY_CAP = 200`. Ngày tính theo giờ Việt Nam (UTC+7). Mỗi lần chỉ một lời gọi.
- Khoá phiên (`key` của cmd 1, `zpw_enk`) không bao giờ được rời trang: không đưa vào `emit`, không lưu, không đưa vào báo cáo. Báo cáo chỉ được ghi giá trị true/false.
- Chỉ chấp nhận cmd 510 và 511, `subCmd 1`. `lastId` là `null` hoặc chuỗi chỉ gồm chữ số.
- Gói gửi đi đúng định dạng của zca-js `sendWs`: byte 0 = version 1, byte 1–2 = cmd (little-endian), byte 3 = subCmd, sau đó là JSON `{"first":true,"lastId":<lastId>,"preIds":[],"req_id":"crm_<n>"}`.
- Lời nhắn, chú thích và README viết bằng tiếng Việt, đúng giọng hiện có. Đổi dòng đầu của `hook.js` ("Chỉ nghe: không gửi gói…") thành mô tả đúng: chỉ gửi lệnh xin tin cũ khi phần nền yêu cầu, không gửi tin.
- `manifest.json` lên `"version": "1.2.0"`. Phần mô tả vẫn phải nói "Không gửi tin vào Zalo".
- Lệnh test: `node --test extensions/zalo/test/core.test.mjs` và `~/.local/share/automationvni-review/ext.sh /work/projects/AutomationVNI/.claude/worktrees/zalo-extension`.
- Commit message kết thúc bằng `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

## Review Focus

- **Bấm nút thử hai lần liên tiếp**, hoặc mở popup ở hai cửa sổ: chỉ được có một lượt thử. Lượt thứ hai trả `dang-chay`, hoặc chờ đủ khoảng cách. Test nằm ở Task 3.
- **Service worker ngủ giữa chừng** sau khi gửi 510 nhưng trước 511: bộ đếm và thời điểm gọi lần trước đã lưu ở `chrome.storage.local`, nên khi thức dậy không được gửi 511 sớm hơn 30 giây. Test (hàm thuần) nằm ở Task 1.
- **Trang chưa có socket nhận khoá** (ví dụ socket của Zalo chạy trong Worker): hook không gửi gì, trả `khong-co-socket`. Lượt thử kết thúc mà không thử lại. Test nằm ở Task 2.
- **Socket đóng, hoặc không có trả lời sau 60 giây**: kết quả là `khong-tra-loi`, trạng thái dừng hẳn, không tự gọi lại. Test nằm ở Task 3.
- **Tin cũ trả về có tin của chat ẩn**: vẫn bị lọc như tin thụ động. Đường đi không đổi, nên chỉ cần kiểm chứng gói trả về đi qua `onMessages` như cũ. Test nằm ở Task 3.

---

### Task 1: Bộ giới hạn tốc độ trong `core.js`

**Files:**
- Modify: `extensions/zalo/core.js` (thêm hàm, xuất qua `api`)
- Test: `extensions/zalo/test/core.test.mjs`

**Interfaces:**
- Produces:
  - `PACE = { MIN_GAP_MS: 30000, JITTER_MS: 30000, HOUR_CAP: 60, DAY_CAP: 200 }`
  - `vnDay(ms: number) -> string`: trả `'YYYY-MM-DD'` theo UTC+7.
  - `nextCallAt(log: { calls: number[] }, now: number, rand: number) -> number`
    - `log.calls` là danh sách thời điểm đã gọi, tăng dần. `rand` nằm trong [0,1).
    - Trả về thời điểm sớm nhất được gọi, là giá trị lớn nhất trong các mốc:
      - `now`;
      - lần gọi cuối + `MIN_GAP_MS` + `floor(rand * JITTER_MS)`;
      - khi đã đủ 60 lời gọi trong 3 600 000 ms trước `now`: lời gọi thứ 60 tính từ cuối + 3 600 000;
      - khi đã đủ 200 lời gọi trong ngày VN của `now`: 0:00 giờ VN của ngày kế tiếp.
  - `recordCall(log, now) -> { calls: number[] }`: thêm `now`, bỏ các mốc cũ hơn 48 giờ.
  - Cả bốn tên được xuất trong `api`.

- [ ] **Step 1: Viết test hỏng** trong `core.test.mjs`, test `'giới hạn tốc độ gọi Zalo'`:
  - `nextCallAt({calls: []}, T, 0) === T`
  - `nextCallAt({calls: [T]}, T + 1000, 0) === T + 30000`
  - `nextCallAt({calls: [T]}, T + 1000, 0.5) === T + 45000`
  - Mô phỏng: lặp 100 lần `t = nextCallAt(log, t, Math.random()); log = recordCall(log, t)`. Bắt đầu từ `T = Date.UTC(2026, 11, 12, 1, 0)`, tức 8:00 giờ VN. Kiểm tra:
    - mọi cặp liền nhau cách nhau ≥ 30000;
    - mọi cửa sổ 3 600 000 ms chứa ≤ 60 lần;
    - mỗi `vnDay` có ≤ 200 lần.
  - 200 lần gọi trong ngày `2026-12-12` VN, `now = Date.UTC(2026, 11, 12, 15, 0)`: kết quả là `Date.UTC(2026, 11, 12, 17, 0)` (0:00 VN ngày 13).
  - `vnDay(Date.UTC(2026, 11, 12, 17, 0)) === '2026-12-13'` và `vnDay(Date.UTC(2026, 11, 12, 16, 59)) === '2026-12-12'`.
  - `recordCall` bỏ mốc cũ hơn 48 giờ.
- [ ] **Step 2:** `node --test extensions/zalo/test/core.test.mjs` → test mới FAIL (`nextCallAt is not a function`).
- [ ] **Step 3:** Cài `PACE`, `vnDay`, `nextCallAt`, `recordCall` trong `core.js`, xuất qua `api`.
- [ ] **Step 4:** Chạy lại → tất cả PASS (9 test cũ + 1 mới).
- [ ] **Step 5:** Commit `feat(zalo-extension): bộ giới hạn tốc độ gọi Zalo`.

### Task 2: Hook gửi lệnh xin tin cũ khi được yêu cầu

**Files:**
- Modify: `extensions/zalo/core.js` (thêm `encodeOldRequest`)
- Modify: `extensions/zalo/hook.js`, `extensions/zalo/bridge.js`
- Test: `extensions/zalo/test/core.test.mjs`

**Interfaces:**
- Produces (core):
  - `encodeOldRequest(cmd: 510|511, lastId: string|null, reqId: string) -> Uint8Array | null`
  - Trả `null` khi `cmd` không phải 510 hoặc 511, hoặc khi `lastId` không phải `null` hay chuỗi `/^\d{1,30}$/`.
  - `readFrame(encodeOldRequest(...))` phải đọc lại ra đúng cmd, subCmd 1 và body.
- Produces (bridge):
  - Nghe `chrome.runtime.onMessage` với `{ type: 'request-old', cmd, lastId }`.
  - Phát sự kiện DOM `crm-zalo-command`, với `detail` là JSON `{ kind: 'request-old', id, cmd, lastId }`.
  - Chờ sự kiện `crm-zalo-event` có `kind: 'request-result'` và cùng `id`, tối đa 5 giây, rồi trả kết quả đó qua `reply`. Hết giờ thì trả `{ ok: false, reason: 'khong-co-hook' }`.
  - Sự kiện `request-result` không được chuyển tiếp cho background như sự kiện thường.
- Produces (hook):
  - Nghe `crm-zalo-command`.
  - Chọn socket là socket mới nhất đã nhận gói cmd 1 có `key`, và có `readyState === 1`.
  - Phát `{ kind: 'request-result', id, ok, reason }`. Giá trị của `reason`:
    - `'da-gui'`: đã gửi;
    - `'khong-co-socket'`: không có socket phù hợp;
    - `'qua-som'`: lần gửi trước của hook chưa đủ 30000 ms;
    - `'sai-lenh'`: `encodeOldRequest` trả `null`.
  - Hook còn phát `{ kind: 'session-key-seen', value: true }` đúng một lần, khi `readObject` gặp một object có thuộc tính `zpw_enk` kiểu chuỗi. Chỉ phát giá trị true/false, không phát nội dung khoá.

- [ ] **Step 1: Viết test hỏng** `'mã hoá lệnh xin tin cũ giống zca-js'`:
  - `encodeOldRequest(510, null, 'crm_1')` cho các byte `[1, 254, 1, 1]`, rồi đến JSON. Lưu ý 510 = 0x01FE, little-endian.
  - `readFrame(...)` đọc ra `{ cmd: 510, subCmd: 1, body: { first: true, lastId: null, preIds: [], req_id: 'crm_1' } }`.
  - `encodeOldRequest(511, '123', 'x')` đọc ra cmd 511 và `lastId: '123'`.
  - `encodeOldRequest(501, null, 'x') === null` và `encodeOldRequest(510, 'abc', 'x') === null`.
- [ ] **Step 2:** Chạy core test → FAIL.
- [ ] **Step 3:** Cài `encodeOldRequest`. Sửa hook và bridge theo Interfaces.
  - Trong hook, đánh dấu socket nhận khoá ở chỗ đang có `keys.set(channel, ...)`. Chỉ nhận `channel` là instance của WebSocket gốc, không nhận Worker.
  - Gửi bằng `socket.send(bytes)` của chính socket đó.
  - Mọi lỗi đều phải bọc `quiet`, không được làm hỏng trang.
- [ ] **Step 4:** Chạy core test → PASS.
- [ ] **Step 5:** Commit `feat(zalo-extension): hook gửi lệnh xin tin cũ khi phần nền yêu cầu`.

### Task 3: Lượt thử trong phần nền, nút trong popup, báo cáo kỹ thuật

**Files:**
- Modify: `extensions/zalo/background.js`, `extensions/zalo/popup.html`, `extensions/zalo/popup.js`, `extensions/zalo/manifest.json` (version 1.2.0), `extensions/zalo/README.md`
- Test: `extensions/zalo/test/chromium.test.mjs`

**Interfaces:**
- Consumes: `C.nextCallAt`, `C.recordCall` (Task 1); `chrome.tabs.sendMessage(tabId, { type: 'request-old', cmd, lastId })` (Task 2).
- Produces:
  - Lệnh `{ type: 'history-probe' }` trong `handleOwnPage`. Nó khởi động lượt thử và trả ngay `{ ok: true }`, hoặc `{ ok: false, reason: 'dang-chay' | 'chua-ghep' | 'khong-co-tab' }`.
  - Lưu ở `chrome.storage.local`:
    - `callLog: { calls: number[] }`;
    - `probe: { status: 'idle'|'running'|'done'|'paused', step: 0|1|2, results: { 510?: Result, 511?: Result }, reason: string }`;
    - `Result = { gui: reason, goiTraVe: number, soTin: number }`.
- Lượt thử:
  - Chỉ chạy khi đã ghép, và có tab Zalo đúng `pairedUid` (`canSend`).
  - Gọi lần lượt 510 rồi 511, mỗi lần với `lastId: null`.
  - Trước mỗi lần gọi phải chờ tới `nextCallAt(callLog, Date.now(), Math.random())`. Dùng `chrome.alarms` tên `'history'` khi phải chờ trên 30 giây, để vượt được lúc service worker ngủ.
  - `recordCall` được ghi **trước** khi gửi lệnh tới tab.
  - Sau khi gửi được (`da-gui`), đếm các sự kiện `packet` có cùng `command` và số tin của chúng trong 60 giây. Đếm bằng cách cộng vào `probe.results` tại chỗ xử lý `data.kind === 'packet'` và `'messages'`. Hook cần gắn `command` vào sự kiện `messages` từ socket.
  - Hết 60 giây mà `goiTraVe === 0`: `probe.status = 'paused'`, `reason = 'khong-tra-loi'`, không gọi bước kế tiếp.
  - Kết quả gửi khác `da-gui`: `paused`, với `reason` là chính kết quả đó.
  - Xong cả hai lệnh: `status = 'done'`.
- `technicalReport` thêm:
  - `thuTinCu: probe` (đã có `results`);
  - `thayKhoaPhien: boolean`, lấy từ sự kiện `session-key-seen`, lưu trong `chrome.storage.session`.
- Popup:
  - Thêm nút `history-probe-button`, nhãn "Thử lấy tin cũ (2 lần gọi)", đặt cạnh nút báo cáo. Nút chỉ hiện khi đã ghép.
  - Thêm dòng `probe-status` hiện trạng thái: "Đang thử…", "Xong", hoặc "Đã dừng: <lý do>".
  - Đổi chữ ở `.eyebrow` từ "CHỈ NHẬN TIN" thành "KHÔNG GỬI TIN".
- README: thêm mục ngắn. Từ bản 1.2.0, tiện ích có thể gửi lệnh "xin tin cũ" cho Zalo, tối đa 2 lời gọi mỗi phút, 60 mỗi giờ và 200 mỗi ngày. Tiện ích không bao giờ gửi tin cho khách.

- [ ] **Step 1: Viết phần test Chromium hỏng.** Thêm vào test hiện có, sau đoạn kiểm tra 510 thụ động.
  - Fake server websocket ở `chromium.test.mjs` cần làm được những việc sau:
    - gửi khung cmd 1 `{ key }` ngay khi trang kết nối (nếu chưa có);
    - giải mask và đọc khung client gửi lên;
    - khi nhận đúng cmd 510 hoặc 511, trả về một gói cùng cmd chứa tin `old-probe-510` (của `peer-b`) hoặc `old-probe-511`. Với 511, thêm một tin của chat ẩn `peer-hidden`.
  - Popup gửi `{type:'history-probe'}`. Gọi lần hai ngay sau đó phải trả `reason: 'dang-chay'`.
  - Để test không phải chờ 30 giây thật: phần nền đọc `globalThis.__testPaceScale`. Đặt giá trị này qua CDP `Runtime.evaluate` trong service worker. Nó nhân `MIN_GAP_MS`, `JITTER_MS` và 60 giây chờ trả lời với một hệ số. Test đặt `0.01`. Mặc định là 1. Ghi chú trong code rằng biến này chỉ dùng cho test.
  - Kiểm tra:
    - server nhận đúng 2 khung, theo thứ tự 510 rồi 511, mỗi khung `{first:true,lastId:null,preIds:[]}` có `req_id` bắt đầu bằng `crm_`;
    - khoảng cách giữa hai khung ≥ 30000 × 0.01;
    - CRM giả nhận `old-probe-510` và `old-probe-511`, không nhận tin của `peer-hidden`;
    - `technical-report.thuTinCu.status === 'done'` và `results[510].goiTraVe >= 1`;
    - chuỗi JSON của báo cáo không chứa giá trị key mà server giả đã gửi (AC6).
  - Thêm một trường hợp: server giả không trả lời cho lần thử thứ hai, sau khi reset `probe`. Kết quả phải là `status 'paused'` và `reason 'khong-tra-loi'`, và server chỉ nhận 1 khung.
- [ ] **Step 2:** `~/.local/share/automationvni-review/ext.sh /work/projects/AutomationVNI/.claude/worktrees/zalo-extension` → FAIL ở đoạn mới.
- [ ] **Step 3:** Cài phần nền, popup, README và manifest theo Interfaces.
- [ ] **Step 4:** Chạy lại cả core test lẫn Chromium → PASS.
- [ ] **Step 5:** Đóng gói zip vào `/work/outbox/AutomationVNI/zalo-extension/zalo-extension.zip`. Ghi đè bản cũ; zip từ thư mục `extensions/zalo` và bỏ thư mục `test/`, như các bản trước.
- [ ] **Step 6:** Commit `feat(zalo-extension): lượt thử xin tin cũ có giới hạn tốc độ (v1.2.0)`.

### Sau khi xong

- Người điều phối giao review độc lập (Sol), kèm `review_ref` `ZALO-121226-REVIEW-<sha>-history-probe`.
- Gửi chủ dự án link zip và cách thử: tải lại tiện ích, mở Zalo Web, bấm "Thử lấy tin cũ", đợi khoảng 2 phút, rồi gửi lại báo cáo kỹ thuật.
