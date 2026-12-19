# Tiện ích Zalo 1.6.1: bản đo cho bảng bên cạnh — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trả lời hai câu hỏi bằng số đo trên Zalo thật, rồi mới viết bảng bên cạnh.
1. Tiện ích có thể biết thụ động người dùng đang mở chat nào không? Dấu hiệu nào làm được?
2. Có đọc được nhãn Zalo (tên nhãn, chat nào gắn nhãn) từ dữ liệu trang không?

**Architecture:**
- Hook (MAIN world) thêm bộ đo `panelProbe`. Bộ đo chỉ nghe sự kiện của chính người dùng: `click` với `isTrusted`, `popstate`, `hashchange`, đổi `<title>`. Nó so khớp với tập id chat hook đã biết, và chỉ giữ **đếm, cờ đúng/sai và tên thuộc tính hoặc tên trường đã lọc**.
- Kết quả đi theo đường `shape-report` có sẵn (hook → bridge → background). Background kiểm lại bằng `core.cleanPanelProbe` rồi đặt vào `dongBo.bangBen` của báo cáo kỹ thuật. Chủ dự án sao chép báo cáo như các lần trước.

**Tech Stack:** Chrome MV3, JS thuần, `node --test`, Chromium thật qua container Playwright.

**Spec:** `docs/superpowers/specs/2026-12-19-zalo-bang-ben-design.md`: mục 5.1, 5.5 (phần đo) và bước 2 của mục 6.

## Global Constraints

- Ranh giới dữ liệu giữ nguyên nguyên văn:
  - "Chat ẩn, mã PIN, khoá phiên (`zpw_enk`) và cookie Zalo không bao giờ rời trình duyệt, và không vào log, báo cáo hay request."
  - "Không giả lập thao tác để né hệ thống phát hiện của Zalo. Không gọi thẳng API Zalo ngoài các lời gọi đã có giấy phép CRM. Không gửi tin vào Zalo."
- Bộ đo **chỉ nghe**:
  - không `preventDefault` hoặc `stopPropagation`;
  - không `dispatchEvent`, không `click()`, không sửa DOM của Zalo;
  - không thêm `fetch` hoặc `WebSocket` nào;
  - không đọc thêm IndexedDB ngoài lần đọc `shape-report` đã có.
- Báo cáo `bangBen` **không bao giờ chứa id, tên, số điện thoại, nội dung, URL đầy đủ hay giá trị thuộc tính**. Chỉ được chứa:
  - số nguyên không âm;
  - `true`/`false`;
  - tên thuộc tính hoặc tên trường khớp `/^[a-z][a-z0-9_-]{0,39}$/i` (thuộc tính) hoặc thuộc `core.FIELD_NAMES` (trường);
  - mẫu đường dẫn đã thay số và mảnh dài bằng `#` hoặc `*`, khớp `/^[a-z0-9/_\-.#*]{1,80}$/i`.
- Chat ẩn bị loại khỏi tập id dùng để so khớp. Bấm vào một chat ẩn thì không đếm gì.
- Tăng phiên bản `manifest.json` lên `1.6.1`. Không đổi quyền hay CSP của manifest.
- Không lưu kết quả đo xuống `chrome.storage.local`. Chỉ giữ trong bộ nhớ của hook và trả khi được hỏi, như `hinhGoi`.

## Review Focus

1. **Giá trị thuộc tính chứa id kèm chữ khác**, ví dụ `data-id="conv_123456789"` hoặc `href="#/chat/123456789"`. Báo cáo chỉ được có tên thuộc tính `data-id` hoặc `href`, không có giá trị. Test gắn vào Task 1.
2. **Tiêu đề trang có tên khách**, ví dụ `(2) Lan Nguyễn - Zalo`. Báo cáo chỉ được đếm số lần đổi, không có chuỗi tiêu đề. Test gắn vào Task 1.
3. **Bấm hàng loạt** (≥ 500 lần) hoặc trang chạy lâu. Bảng đếm phải có trần (tối đa 30 dòng thuộc tính, 20 mẫu đường dẫn) và không phình bộ nhớ. Test gắn vào Task 1.
4. **Trang giả gửi báo cáo bẩn qua bridge**, ví dụ tên thuộc tính dài 200 ký tự, chuỗi có chữ số dài hoặc số âm. Background phải bỏ dòng đó và tăng `bangBenKhac`. Test gắn vào Task 2.
5. **Bấm vào chat ẩn** (id thuộc danh sách ẩn). Không dòng đếm nào tăng. Test gắn vào Task 1.

---

### Task 1: Bộ đo trong hook và bộ lọc trong core

**Files:**
- Modify: `extensions/zalo/core.js`, thêm `createPanelProbe`, `notePanelClick`, `panelPathShape`, `cleanPanelProbe` và đưa vào `api`.
- Modify: `extensions/zalo/hook.js`:
  - giữ tập id chat đã biết;
  - gắn listener nghe;
  - trả `bangBen` trong câu trả lời `shape-report` (cạnh `hinhGoi` ở khoảng dòng 132).
- Test: `extensions/zalo/test/core.test.mjs`, `extensions/zalo/test/hook.test.mjs`.

**Interfaces:**
- Produces, trong `core`:
  - `createPanelProbe()`: trả object trạng thái rỗng. Mọi dòng của bảng là `{ ..., n }`.
  - `notePanelClick(probe, { attrs, selectedAttrs, urlChanged, titleChanged, emittedMessages, paths })`: ghi một lần bấm đã khớp. Trong đó:
    - `attrs`: `[{ name, depth }]` là các thuộc tính trên phần tử bấm và tối đa 8 tổ tiên có giá trị chứa id đã biết. `depth` là 0 đến 8.
    - `selectedAttrs`: tên thuộc tính khớp id trên phần tử có `aria-selected="true"`, `aria-current` hoặc class chứa `selected`/`active`. Đo 300 ms và 1.500 ms sau lần bấm.
    - `urlChanged`, `titleChanged`: boolean trong 1.500 ms sau bấm.
    - `emittedMessages`: số lần hook emit `kind:'messages'` trong 1.500 ms sau bấm.
    - `paths`: mẫu đường dẫn của các mục `performance.getEntriesByType('resource')` có `startTime` trong 1.500 ms sau bấm. Hook đã dùng nguồn này ở `resourceUrls` và không bọc `fetch`; không thêm lớp bọc nào.
  - `panelPathShape(url: string): string | null`. Quy tắc:
    - bỏ origin, `?` và `#`;
    - đoạn toàn số thành `#`;
    - đoạn dài hơn 24 ký tự hoặc chứa 6 chữ số liền nhau thành `*`;
    - kết quả không khớp mẫu ở Global Constraints thì trả `null`.
  - `cleanPanelProbe(input): { value, dropped }`. Kiểm lại toàn bộ theo Global Constraints, cắt theo trần.
- Dạng `bangBen` cuối cùng:
  ```js
  {
    soLanBam, soLanBamKhopChat,                  // số nguyên
    thuocTinhKhop: [{ ten, doSau, n }],          // ≤ 30 dòng
    thuocTinhChon: [{ ten, n }],                 // ≤ 30 dòng
    doiUrlSauBam, doiTieuDeSauBam, tinSauBam,    // số lần
    duongDanSauBam: [{ mau, n }],                // ≤ 20 dòng
    urlCoIdChat, tieuDeDoi,                      // số lần URL mới chứa id đã biết; số lần đổi tiêu đề
    nhan: { khoCoTenNhan, soBanGhi, truongNhan: [ten], tenDocDuoc, coDanhSachChat, duongDanNhan: [{ mau, n }] }
  }
  ```
- Phần `nhan` lấy từ ba nguồn:
  - Kho IndexedDB có tên khớp `/label|tag|nhan/i`, đọc trong lần `shape-report` sẵn có: tên trường thuộc `FIELD_NAMES` (thêm `label`, `labels`, `labelData`, `text`, `color`, `emoji`, `conversations`, `offset`, `version` vào `FIELD_NAMES` nếu chưa có).
    - `tenDocDuoc`: đúng khi ít nhất một trường `text`/`name` là chuỗi có khoảng trắng hoặc chữ có dấu, và không khớp `/^[A-Za-z0-9+/=]{24,}$/`.
    - `coDanhSachChat`: đúng khi `conversations` là mảng.
  - Kết quả `JSON.parse` mà proxy sẵn có đã thấy (cạnh `noteShape('json', …)`): object có mảng `labelData`, hoặc mảng object có đủ `id`, `text`, `conversations`. Áp cùng quy tắc `tenDocDuoc`/`coDanhSachChat`, và đếm `soBanGhi`.
  - Mẫu đường dẫn của mục `resource` chứa `label`.
- Hook giữ `knownChats`:
  - là `Set` dạng `core.chatKeyForms`, tối đa 5.000 khoá;
  - nạp từ `read.chats` của sự kiện `conversations` và `threadId` của `messages`;
  - trừ mọi dạng khoá của id trong `hs.hidden`;
  - chỉ khớp id dài ≥ 6 ký tự, so theo token: tách giá trị thuộc tính bằng `/[^A-Za-z0-9]+/`.

- [ ] **Step 1: Viết test core (đang fail)**
  - `panelPathShape('https://x.zalo.me/api/message/123456789/get?zpw_enk=abc')` → `'/api/message/#/get'`.
  - Đoạn `abcdefghijklmnopqrstuvwxyz` → `*`.
  - Kết quả không bao giờ chứa `zpw_enk` hay chữ số liền ≥ 6.
  - `cleanPanelProbe` bỏ:
    - `ten` dài 41 ký tự;
    - `ten` chứa `123456`;
    - `n: -1`;
    - `mau` có `?`;
    - trường nhãn không thuộc `FIELD_NAMES`.
  - Mỗi dòng bị bỏ làm `dropped` tăng 1.
  - Trần: 50 dòng `thuocTinhKhop` vào thì ra 30.
  - `JSON.stringify(cleanPanelProbe(x).value)` không chứa giá trị nào lấy từ input là id (dùng id mẫu `987654321`).
- [ ] **Step 2:** Chạy `node --test extensions/zalo/test/core.test.mjs`. Kỳ vọng: FAIL.
- [ ] **Step 3:** Viết 4 hàm trong core và thêm tên trường nhãn vào `FIELD_NAMES`.
- [ ] **Step 4: Viết test hook (đang fail), dùng trang giả của `world.mjs`**
  - Nếu trang giả chưa có `document` và sự kiện có `isTrusted`, dựng tối thiểu trong `world.mjs`: phần tử có `getAttributeNames`/`getAttribute`/`parentElement`, `<title>`, và `addEventListener` của `document` phát sự kiện với `isTrusted: true` khi test gọi hàm `userClick(el)`.
  - Phát `conversations` có chat `987654321`. Tạo `<div data-id="conv_987654321"><span>Lan</span></div>`, gửi `click` trusted vào `span`. Hỏi `shape-report`:
    - `bangBen.thuocTinhKhop` = `[{ ten: 'data-id', doSau: 1, n: 1 }]`;
    - JSON báo cáo không chứa `987654321` và `Lan`.
  - Đổi `document.title` thành `Lan Nguyễn - Zalo` sau bấm → `doiTieuDeSauBam: 1`, JSON không chứa `Lan`.
  - Chat ẩn `555555555` (đặt qua đường `hidden` sẵn có) có phần tử `data-id="555555555"`. Bấm vào → `soLanBamKhopChat` không đổi.
  - Sự kiện `click` không trusted → `soLanBam` không đổi.
  - `JSON.parse('{"labelData":[{"id":1,"text":"Khách VIP","conversations":["987654321"]}]}')` → `nhan.tenDocDuoc === true`, `nhan.coDanhSachChat === true`, `nhan.soBanGhi === 1`. JSON báo cáo không chứa `Khách VIP` và `987654321`.
  - 600 lần bấm vào 600 phần tử có tên thuộc tính khác nhau → `thuocTinhKhop.length ≤ 30`.
  - Listener được gắn với `{ capture: true, passive: true }`. Sau bấm, `event.defaultPrevented === false`.
- [ ] **Step 5:** Chạy `node --test extensions/zalo/test/hook.test.mjs`. Kỳ vọng: FAIL.
- [ ] **Step 6:** Viết phần hook.
  - Lần đo 300 ms và 1.500 ms dùng `setTimeout`.
  - Đổi tiêu đề dùng `MutationObserver` trên `<title>`.
  - Đổi URL so `location.href` cũ và mới tại 2 mốc đó, cộng thêm `popstate`/`hashchange`.
  - Mẫu đường dẫn lấy từ `performance.getEntriesByType('resource')`, như ở Interfaces.
- [ ] **Step 7:** Chạy `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs`. Kỳ vọng: PASS, kể cả test cũ.
- [ ] **Step 8:** Commit: `feat(zalo): bộ đo thụ động cho chat đang mở và nhãn Zalo`.

### Task 2: Đưa kết quả qua bridge vào báo cáo kỹ thuật, bản 1.6.1

**Files:**
- Modify: `extensions/zalo/bridge.js`, khoảng dòng 47–52: chuyển `data.bangBen` nếu là object. Chỉ chuyển object; không tự kiểm, background kiểm.
- Modify: `extensions/zalo/background.js`, trong `syncReport` khoảng dòng 1610–1625: thêm `bangBen` và `bangBenKhac` từ `C.cleanPanelProbe(shapes?.bangBen)`.
- Modify: `extensions/zalo/manifest.json` (`version` → `1.6.1`), `extensions/zalo/README.md`.
  - README thêm 3 dòng: bản đo làm gì, không gửi gì đi, cách sao báo cáo.
- Test: `extensions/zalo/test/chromium.test.mjs`, thêm một test mới.

**Interfaces:**
- Consumes: `core.cleanPanelProbe` và dạng `bangBen` của Task 1.
- Produces: báo cáo kỹ thuật có `dongBo.bangBen` (object đã lọc) và `dongBo.bangBenKhac` (số dòng bị bỏ).

- [ ] **Step 1: Viết test Chromium (đang fail)**
  - Tên test: `Chromium 1.6.1: báo cáo kỹ thuật có bangBen, không có id hay tên`.
  - Trên trang Zalo giả hiện có: nạp danh sách chat, bấm (bằng `page.click` của Playwright, tức trusted) vào phần tử mang id của một chat, đổi tiêu đề. Mở popup, lấy báo cáo kỹ thuật.
  - Kỳ vọng:
    - `dongBo.bangBen.soLanBamKhopChat ≥ 1`;
    - chuỗi JSON báo cáo không chứa id chat thử, tên chat thử hay tiêu đề;
    - `phienBan === '1.6.1'`.
  - Thêm ca bridge nhận `bangBen` bẩn: `thuocTinhKhop: [{ ten: 'x'.repeat(200), doSau: 0, n: 1 }]` → `bangBenKhac ≥ 1`, dòng đó không có trong báo cáo.
- [ ] **Step 2:** Chạy `~/.local/share/automationvni-review/ext.sh "$PWD"` từ gốc worktree. Kỳ vọng: test mới FAIL. Các test lệch giờ đã biết, ghi trong ghi nhớ máy ảo, không tính.
- [ ] **Step 3:** Sửa bridge, background, manifest, README.
- [ ] **Step 4:** Chạy lại `ext.sh`. Kỳ vọng: test mới PASS, các test khác như trước. Chạy `node extensions/zalo/scripts/build-extension.mjs --check`. Kỳ vọng: PASS.
- [ ] **Step 5:** Commit: `feat(zalo): 1.6.1 đưa số đo bảng bên vào báo cáo kỹ thuật`.

### Task 3: Kiểm tra toàn bộ

- [ ] Chạy `node --test extensions/zalo/test/core.test.mjs extensions/zalo/test/hook.test.mjs extensions/zalo/test/connect.test.mjs`. Kỳ vọng: PASS.
- [ ] Chạy `ext.sh` toàn bộ Chromium. Kỳ vọng: PASS, trừ test lệch giờ đã biết. Nếu có, ghi tên test đó và chạy riêng lại một lần.
- [ ] Đóng gói zip 1.6.1 bằng `build-extension.mjs`. Đặt vào `/work/outbox/AutomationVNI/zalo-extension/` sau khi review độc lập PASS.

## Hướng dẫn thử cho chủ dự án (gửi kèm bản zip)

1. Cài bản 1.6.1, mở Zalo Web như thường lệ.
2. Bấm mở lần lượt khoảng 10 chat khác nhau, có cả nhóm. Thêm 2 lần mở chat bằng ô tìm kiếm.
3. Nếu tài khoản có dùng nhãn (Phân loại), mở danh sách theo một nhãn.
4. Mở popup tiện ích, bấm sao chép báo cáo kỹ thuật, gửi lại.
