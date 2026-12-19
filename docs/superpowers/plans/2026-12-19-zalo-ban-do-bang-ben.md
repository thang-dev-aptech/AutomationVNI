# Tiện ích Zalo 1.6.1: bản đo cho bảng bên cạnh — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Đo trên Zalo thật để trả lời hai câu hỏi trước khi viết bảng bên cạnh:
1. Tiện ích có biết thụ động người dùng đang mở chat nào không? Nếu có thì qua dấu hiệu nào, và trễ bao lâu?
2. Dữ liệu trang có cho đọc nhãn Zalo không: tên nhãn và danh sách chat gắn nhãn?

**Architecture:**
- Hook (MAIN world) thêm bộ đo `panelProbe`. Bộ đo chỉ nghe sự kiện của chính người dùng: `click` có `isTrusted`, `popstate`, `hashchange`, việc đổi `<title>`, và các mục `performance` có sẵn.
- Bộ đo so với tập id chat hook đã biết. Kết quả chỉ giữ **số đếm, cờ đúng/sai, và tên lấy từ danh sách cố định**.
- Kết quả đi theo đường `shape-report` có sẵn: hook → bridge → background. Background dựng lại báo cáo bằng `core.cleanPanelProbe`, rồi đặt vào `dongBo.bangBen` của báo cáo kỹ thuật.

**Tech Stack:** Chrome MV3, JS thuần, `node --test`, Chromium thật chạy qua container Playwright.

**Spec:** `docs/superpowers/specs/2026-12-19-zalo-bang-ben-design.md`. Plan này làm mục 5.1, phần đo của mục 5.5, và bước 2 của mục 6.

## Global Constraints

- Ranh giới dữ liệu, giữ nguyên văn:
  - "Chat ẩn, mã PIN, khoá phiên (`zpw_enk`) và cookie Zalo không bao giờ rời trình duyệt, và không vào log, báo cáo hay request."
  - "Không giả lập thao tác để né hệ thống phát hiện của Zalo. Không gọi thẳng API Zalo ngoài các lời gọi đã có giấy phép CRM. Không gửi tin vào Zalo."
- Bộ đo **chỉ nghe**:
  - không gọi `preventDefault`/`stopPropagation`/`dispatchEvent`/`click()`;
  - không ghi DOM của Zalo;
  - không thêm `fetch`, XHR, `WebSocket` hay lớp bọc mạng nào;
  - không đọc thêm IndexedDB (không mở kho mới, không đọc bản ghi kho nhãn).
- **Mọi chuỗi trong `bangBen` phải thuộc một danh sách cố định trong `core`.** Báo cáo không bao giờ chứa id, tên, số điện thoại, nội dung, tiêu đề, URL hay giá trị thuộc tính. Ba danh sách cố định:
  - `PANEL_ATTRS`, tên thuộc tính: `id`, `class`, `href`, `title`, `role`, `name`, `value`, `src`, `alt`, `aria-label`, `aria-labelledby`, `aria-controls`, `aria-describedby`, `aria-selected`, `aria-current`, `data-id`, `data-uid`, `data-key`, `data-index`, `data-testid`, `data-value`, `data-conv-id`, `data-convid`, `data-thread-id`, `data-threadid`, `data-user-id`, `data-userid`, `data-group-id`, `data-groupid`, `data-item-id`, `anim-data-id`.
    - Tên ngoài danh sách chỉ làm tăng `thuocTinhLa`.
  - `PANEL_PATH_WORDS`, từ được giữ trong mẫu đường dẫn: `api`, `message`, `messages`, `msg`, `chat`, `chats`, `conversation`, `conversations`, `conv`, `group`, `groups`, `label`, `labels`, `friend`, `friends`, `profile`, `get`, `list`, `sync`, `history`, `recent`, `getmsg`, `getlist`, `info`, `user`, `users`, `setting`, `settings`, `file`, `photo`, `sticker`, `reaction`, `poll`, `board`, `note`, `notes`, `pin`, `ws`, `socket`, `upload`, `download`, `media`, `thread`, `threads`.
    - Mỗi đoạn đường dẫn ra đúng một trong ba thứ: từ trong danh sách (so không phân biệt hoa thường, ghi chữ thường); `#` nếu đoạn toàn số; `*` trong mọi trường hợp khác (cả `v2`, `lananh`, `ab12cd34`).
  - `FIELD_NAMES` có sẵn, dùng cho tên trường nhãn. Thêm `label`, `labels`, `labelData`, `text`, `color`, `emoji`, `conversations`, `offset`, `version` nếu chưa có.
- Chat ẩn:
  - **Chỉ đo khi** danh sách ẩn đã biết và thuộc đúng UID đang đăng nhập (`hs.hidden` khác null và `hs.hiddenOwner === ownUid()`, như điều kiện ở `hook.js:234`).
  - Mỗi lần bấm, bộ đo chụp `{ owner, hiddenGen, chat }`:
    - `hiddenGen` là bộ đếm, tăng mỗi khi `hs.hidden` hoặc `hs.hiddenOwner` đổi;
    - `chat` là `{ isGroup, threadId }` của chat được bấm.
  - Trước khi cộng kết quả ở mốc 1.500 ms, bộ đo **kiểm lại**. Huỷ mẫu và chỉ tăng `bamBiHuy` nếu một trong ba điều xảy ra:
    - UID đã đổi;
    - `hiddenGen` đã đổi;
    - `core.isHiddenChat(hs.hidden, chat)` nay đúng.
  - **Mỗi lúc chỉ có một mẫu chờ.** Lần bấm mới **huỷ** mẫu đang chờ và các timer của nó, không cộng gì từ mẫu đó, và tăng `bamBiThay`.
- Phiên bản `manifest.json` là `1.6.1`. Không đổi quyền hay CSP.
- Kết quả đo chỉ ở trong bộ nhớ của hook. Không ghi `chrome.storage`.

## Review Focus

1. **Tên thuộc tính tự đặt có thể chứa dữ liệu**, ví dụ `data-khach-lan`. Báo cáo không có tên đó; chỉ `thuocTinhLa` tăng. Test thuộc Task 1.
2. **Đường dẫn có chữ định danh**, ví dụ `/chat/lananh` hoặc `/label/ab12cd34`. Mẫu ra `/chat/*` và `/label/*`. Background bỏ mẫu bẩn do bridge đưa vào. Test thuộc Task 1 và Task 2.
3. **Danh sách ẩn đến muộn, đổi UID, hoặc chat bị ẩn trong cửa sổ 1.500 ms.** Không dòng khớp nào tăng. Test thuộc Task 1.
4. **Tiêu đề trang có tên khách**, ví dụ `Lan Nguyễn - Zalo`. Báo cáo chỉ đếm. Test thuộc Task 1.
5. **Bấm rất nhiều lần** (≥ 600). Các bảng có trần và bộ nhớ không phình. Test thuộc Task 1.

---

### Task 1: Bộ đo trong hook và bộ lọc trong core

**Files:**
- Modify: `extensions/zalo/core.js`:
  - thêm `PANEL_ATTRS`, `PANEL_PATH_WORDS`, `createPanelProbe`, `notePanelClick`, `notePanelLabels`, `panelPathShape`, `cleanPanelProbe`;
  - đưa các hàm và danh sách đó vào `api`;
  - thêm tên trường nhãn vào `FIELD_NAMES`.
- Modify: `extensions/zalo/hook.js`:
  - giữ `knownTokens` và `hiddenGen`;
  - gắn listener chỉ nghe;
  - gọi `notePanelLabels` trong proxy `JSON.parse` (cạnh `noteShape('json', …)`);
  - trả `bangBen` trong câu trả lời `shape-report` (cạnh `hinhGoi`, khoảng dòng 132).
- Modify (nếu cần): `extensions/zalo/test/world.mjs`.
- Test: `extensions/zalo/test/core.test.mjs`, `extensions/zalo/test/hook.test.mjs`.

**Interfaces:**
- Produces, trong `core`:
  - `createPanelProbe()`: trả trạng thái rỗng theo dạng `bangBen` bên dưới.
  - `notePanelClick(probe, sample)`: ghi một lần bấm đã khớp và đã qua bước kiểm lại. `sample` gồm:
    - `attrs: [{ name, depth }]`: thuộc tính trên phần tử bấm và tối đa 8 tổ tiên mà giá trị chứa một id đã biết.
    - `selectedAttrs: [name]`: thuộc tính chứa id đã biết trên phần tử đang chọn. Phần tử đang chọn là phần tử có `aria-selected="true"`, có `aria-current`, hoặc có class chứa `selected`/`active`.
    - `signals: { url, urlHasChat, title, selected, messages }`: mỗi khoá là `'truoc300'`, `'truoc1500'` hoặc `null`, tức mốc đầu tiên thấy tín hiệu.
      - `url`: `location.href` đã đổi.
      - `urlHasChat`: `location.href` mới chứa id đã biết.
      - `title`: `<title>` đã đổi.
      - `selected`: phần tử đang chọn chứa id đã biết.
      - `messages`: hook đã emit `kind:'messages'` **có tin thuộc đúng chat của mẫu**. Lô đó phải đúng `ownerUid` đã chụp và không phải lô phát lại (`replayed`). Chat của mẫu cũng phải chưa ẩn. Lô của chat khác, kể cả chat ẩn, không tính.
    - `paths: [string]`: kết quả `panelPathShape` của các mục `performance.getEntriesByType('resource')` có `startTime` trong 1.500 ms sau lần bấm.
  - `notePanelLabels(probe, value)`: nhận object vừa qua `JSON.parse`. Nhận diện object có mảng `labelData`, hoặc mảng object có đủ `id`, `text`, `conversations`. Khi khớp thì cộng `nhan.jsonNhan` và đặt cờ:
    - `coTextChuoi`: đúng khi có mục nhãn mà `text` là chuỗi không rỗng.
    - `textCoVeMaHoa`: đúng khi có `text` khớp `/^[A-Za-z0-9+/=]{24,}$/`.
    - `coDanhSachChat`: đúng khi `conversations` là mảng.
    - `truongNhan`: tên khoá của mục nhãn đầu tiên, chỉ giữ tên thuộc `FIELD_NAMES`.
  - `panelPathShape(url: string): string | null`. Bỏ origin, query và fragment, rồi đổi từng đoạn theo quy tắc `PANEL_PATH_WORDS`. Dài quá 80 ký tự thì trả `null`.
  - `cleanPanelProbe(input): { value, dropped }`. **Dựng object mới**, chỉ chép khoá đã biết. Số phải là số nguyên ≥ 0. Mỗi chuỗi phải thuộc đúng danh sách cố định, mẫu đường dẫn phải đúng ngữ pháp `PANEL_PATH_WORDS`/`#`/`*`. Dòng sai thì bỏ và tăng `dropped`. Cắt theo trần.
- Dạng `bangBen`, trong đó mỗi `tre…` là `{ truoc300, truoc1500 }`:
  ```js
  {
    soLanBam, soLanBamKhopChat, bamChuaBietAn, bamBiHuy, bamBiThay, bamMoHo, thuocTinhLa,
    thuocTinhKhop: [{ ten, doSau, n }],          // ≤ 30 dòng, ten ∈ PANEL_ATTRS, doSau 0..8
    thuocTinhChon: [{ ten, n }],                 // ≤ 30 dòng
    treUrl, treUrlCoChat, treTieuDe, treChon, treTin,
    duongDanSauBam: [{ mau, n }],                // ≤ 20 dòng
    doiUrlKhongBam, doiTieuDeKhongBam,           // số lần đổi ngoài cửa sổ sau bấm
    nhan: { soKhoNhan, jsonNhan, coTextChuoi, textCoVeMaHoa, coDanhSachChat, truongNhan: [ten], duongDanNhan: [{ mau, n }] }
  }
  ```
  - `soKhoNhan`: số tên kho IndexedDB khớp `/label|tag/i`, lấy từ danh sách kho mà `shape-report` vốn đã liệt kê. Không đọc bản ghi.
  - `duongDanNhan`: các mẫu trong `duongDanSauBam` hoặc trong mục `resource` có đoạn `label`/`labels`.
- `knownTokens` trong hook: một `Map<token, Map<chatKey, { isGroup, threadId }>>`, tối đa 5.000 chat.
  - Hook nạp map từ `read.chats` của sự kiện `conversations` và từ chat của `messages`.
  - Token của một chat:
    - `threadId` nguyên văn;
    - với nhóm có mã số thì thêm cả `canonicalGroupId` và dạng `g` + mã.
  - Chỉ nhận token dài ≥ 6.
  - Khoá trong map con là `core.chatKey(chat)`. Khoá này dùng để phân biệt chat; còn để kiểm ẩn thì dùng `core.isHiddenChat`.
- Cách dò khi bấm:
  - Tách giá trị từng thuộc tính (hoặc URL) theo `/[^A-Za-z0-9]+/` và tra từng token trong `knownTokens`.
  - Chat của mẫu là chat khớp ở **độ sâu nhỏ nhất**.
  - Mẫu **mơ hồ** khi ở độ sâu đó có hơn một chat khác nhau, hoặc một token ứng với hơn một chat. Gặp mẫu mơ hồ thì huỷ mẫu và tăng `bamMoHo`.
  - Chat của mẫu đang ẩn thì huỷ, không đếm gì.
  - `attrs` chỉ gồm thuộc tính khớp đúng chat của mẫu.

- [ ] **Step 1: Viết test core (đang fail)**
  - `panelPathShape`:
    - `'https://x.zalo.me/api/message/123456789/get?zpw_enk=abc'` → `'/api/message/#/get'`;
    - `'/chat/lananh'` → `'/chat/*'`;
    - `'/label/ab12cd34'` → `'/label/*'`;
    - `'/api/v2/getmsg'` → `'/api/*/getmsg'`.
  - `cleanPanelProbe`:
    - bỏ `ten: 'data-khach-test491'`, `ten: 'x'.repeat(41)`, `n: -1`, `mau: '/chat/test491x'`, `mau: '/a?b'`, trường nhãn `tenKhach`, và khoá lạ ở gốc (`{ ..., idChat: '987654321' }`);
    - `dropped` tăng đúng bằng số dòng bị bỏ (khoá lạ ở gốc không tính vào `dropped`, chỉ bị bỏ qua);
    - 50 dòng `thuocTinhKhop` hợp lệ vào thì ra 30;
    - `JSON.stringify(value)` không chứa `987654321` hay `TEST-491` (dữ liệu thử dùng tên `Lan Nguyễn TEST-491`, thuộc tính `data-khach-test491`, đường dẫn `/chat/test491x`);
    - tập khoá của `value` (kể cả khoá lồng trong `nhan`) đúng bằng tập khoá của schema.
  - `notePanelLabels`:
    - `{"labelData":[{"id":1,"text":"Khách VIP TEST-491","conversations":["987654321"]}]}` → `jsonNhan 1`, `coTextChuoi true`, `textCoVeMaHoa false`, `coDanhSachChat true`, và JSON của probe không chứa `TEST-491` hay `987654321`;
    - `text: 'VIP'` → `coTextChuoi true`, `textCoVeMaHoa false`;
    - `text: 'QUJDREVGR0hJSktMTU5PUFFSU1RVVg=='` → `textCoVeMaHoa true`.
- [ ] **Step 2:** Chạy `node --test extensions/zalo/test/core.test.mjs`. Kỳ vọng: FAIL.
- [ ] **Step 3:** Viết phần core cho đúng Interfaces.
- [ ] **Step 4: Viết test hook (đang fail) trên trang giả `world.mjs`**
  - Nếu `world.mjs` thiếu thì dựng tối thiểu:
    - phần tử có `getAttributeNames`, `getAttribute`, `parentElement`, `<title>`;
    - `document.addEventListener` ghi lại option;
    - hàm `userClick(el)` phát sự kiện `isTrusted: true`;
    - bộ đếm gián điệp cho `preventDefault`, `stopPropagation`, `dispatchEvent`, `click`, `fetch`, `XMLHttpRequest.prototype.open`, `WebSocket` (khởi tạo), và các lần ghi DOM.
  - Các ca chung đều làm trước bước sau: có danh sách ẩn rỗng đúng UID, rồi phát `conversations` chứa chat `987654321`.
  - `<div data-id="conv_987654321"><span>Lan Nguyễn TEST-491</span></div>`, `userClick(span)`, chờ qua 1.500 ms, rồi hỏi `shape-report`:
    - `thuocTinhKhop` = `[{ ten: 'data-id', doSau: 1, n: 1 }]`;
    - JSON không chứa `987654321` hay `TEST-491`.
  - `<div data-khach-test491="987654321">` → `thuocTinhLa` là 1, `thuocTinhKhop` rỗng, JSON không chứa `test491`.
  - Có chat 1-1 `123456789` và nhóm `123456789`. Bấm `<div data-id="123456789">` → `bamMoHo` là 1, `soLanBamKhopChat` là 0.
  - Đổi `document.title` thành `Lan Nguyễn TEST-491 - Zalo` 100 ms sau bấm → `treTieuDe.truoc300` là 1, JSON không chứa `TEST-491`.
  - Bấm chat A (0 ms), bấm chat B (200 ms), phát `hidden` chứa A (400 ms), chờ qua 1.700 ms → `bamBiThay` là 1, và không dòng đếm nào của A tăng. Chỉ B được cộng, nếu B qua bước kiểm lại.
  - Đang đo chat A thì phát `messages` của chat B (không ẩn) và của chat ẩn C → `treTin` không tăng.
  - Đang đo chat A thì phát `messages` của A với `replayed: true` → `treTin` không tăng. Phát lô mới của A → `treTin.truoc300` hoặc `treTin.truoc1500` là 1.
  - Chưa có danh sách ẩn mà bấm → `bamChuaBietAn` là 1, `soLanBamKhopChat` là 0.
  - Đổi UID trong cửa sổ 1.500 ms → `bamBiHuy` là 1, `soLanBamKhopChat` là 0.
  - Phát `hidden` chứa `987654321` trong cửa sổ → `bamBiHuy` là 1.
  - Chat `555555555` đã ẩn từ trước: bấm phần tử `data-id="555555555"` → `soLanBamKhopChat` không đổi.
  - Click không trusted → `soLanBam` không đổi.
  - 600 lần bấm → `thuocTinhKhop.length ≤ 30`, `duongDanSauBam.length ≤ 20`.
  - Sau toàn bộ test:
    - listener đã gắn với `{ capture: true, passive: true }`;
    - trong mọi cửa sổ từ `userClick` tới mốc 1.500 ms, khi test không phát dữ liệu nào vào hook, mọi bộ đếm gián điệp đều tăng 0;
    - gọi `shape-report` trên hook đã đo 600 lần bấm làm `dispatchEvent` tăng đúng bằng mức của một hook chưa có lần bấm nào cho cùng yêu cầu. Đó là các sự kiện giao thức trả báo cáo sẵn có (`hook.js:14`), không thêm sự kiện nào.
- [ ] **Step 5:** Chạy `node --test extensions/zalo/test/hook.test.mjs`. Kỳ vọng: FAIL.
- [ ] **Step 6:** Viết phần hook.
  - Hai mốc đo dùng `setTimeout(…, 300)` và `setTimeout(…, 1500)`.
  - Theo dõi `<title>` bằng `MutationObserver` (chỉ quan sát).
  - Theo dõi URL bằng cách so `location.href` tại các mốc, cộng `popstate` và `hashchange`.
  - Mỗi lúc chỉ có tối đa 1 mẫu đang chờ. Lần bấm mới huỷ mẫu cũ cùng timer của nó, như ở Global Constraints.
- [ ] **Step 7:** Chạy `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs`. Kỳ vọng: PASS, kể cả test cũ.
- [ ] **Step 8:** Commit: `feat(zalo): bộ đo thụ động cho chat đang mở và nhãn Zalo`.

### Task 2: Đưa kết quả vào báo cáo kỹ thuật, bản 1.6.1

**Files:**
- Modify: `extensions/zalo/bridge.js`, khoảng dòng 47–52: chuyển `data.bangBen` nếu là object thường. Background kiểm.
- Modify: `extensions/zalo/background.js`, `syncReport` khoảng dòng 1610–1625: thêm `bangBen` và `bangBenKhac` từ `C.cleanPanelProbe(shapes?.bangBen)`.
- Modify: `extensions/zalo/manifest.json` (`version` thành `1.6.1`) và `extensions/zalo/README.md`. README thêm 3 dòng: bản đo làm gì, không gửi gì đi, cách sao báo cáo.
- Test: `extensions/zalo/test/chromium.test.mjs`.

**Interfaces:**
- Consumes: `core.cleanPanelProbe` và dạng `bangBen` của Task 1.
- Produces: báo cáo kỹ thuật có `dongBo.bangBen` (object đã dựng lại) và `dongBo.bangBenKhac` (số dòng bị bỏ).

- [ ] **Step 1: Viết test Chromium (đang fail)**
  - `Chromium 1.6.1: báo cáo kỹ thuật có bangBen, không có id hay tên`:
    - trên trang Zalo giả: nạp danh sách chat, nạp danh sách ẩn rỗng đúng UID;
    - `page.click` (trusted) vào phần tử mang id chat thử, đổi tiêu đề thành tên chat thử;
    - lấy báo cáo kỹ thuật từ popup;
    - kỳ vọng: `dongBo.bangBen.soLanBamKhopChat ≥ 1`, `phienBan === '1.6.1'`, và JSON báo cáo không chứa id chat thử, tên chat thử hay tiêu đề.
  - `Chromium 1.6.1: bangBen bẩn từ trang bị bỏ`:
    - hook giả trả `bangBen` có `thuocTinhKhop: [{ ten: 'data-khach-test491', doSau: 0, n: 1 }]`, `duongDanSauBam: [{ mau: '/chat/test491x', n: 1 }]` và khoá lạ `idChat: '987654321'`;
    - kỳ vọng: `bangBenKhac ≥ 2`, và JSON báo cáo không chứa `test491` hay `987654321`.
- [ ] **Step 2:** Chạy `~/.local/share/automationvni-review/ext.sh "$PWD"` từ gốc worktree. Kỳ vọng: 2 test mới FAIL. Các test lệch giờ đã biết thì không tính.
- [ ] **Step 3:** Sửa bridge, background, manifest, README.
- [ ] **Step 4:** Chạy lại `ext.sh`. Kỳ vọng: 2 test mới PASS. Chạy `node extensions/zalo/scripts/build-extension.mjs --check`. Kỳ vọng: PASS.
- [ ] **Step 5:** Commit: `feat(zalo): 1.6.1 đưa số đo bảng bên vào báo cáo kỹ thuật`.

### Task 3: Kiểm tra toàn bộ

- [ ] Chạy `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs extensions/zalo/test/connect.test.mjs`. Kỳ vọng: PASS.
- [ ] Chạy toàn bộ Chromium bằng `ext.sh`. Kỳ vọng: PASS, trừ test lệch giờ đã biết. Test nào lệch thì ghi tên và chạy riêng lại một lần.
- [ ] Chỉ khi review độc lập PASS: đóng gói zip 1.6.1 bằng `build-extension.mjs` và đặt vào `/work/outbox/AutomationVNI/zalo-extension/`.

## Hướng dẫn thử cho chủ dự án (gửi kèm zip)

1. Cài 1.6.1, mở Zalo Web như thường. Chờ tới khi popup báo đã đồng bộ.
2. Bấm mở lần lượt khoảng 10 chat khác nhau, có cả nhóm. Mở thêm 2 chat bằng ô tìm kiếm.
3. Nếu tài khoản có dùng nhãn (Phân loại), mở danh sách lọc theo một nhãn.
4. Mở popup tiện ích, sao chép báo cáo kỹ thuật, gửi lại.
