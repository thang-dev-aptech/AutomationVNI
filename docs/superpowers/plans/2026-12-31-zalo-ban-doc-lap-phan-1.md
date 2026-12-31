# Tiện ích Zalo bản độc lập, phần 1 (Nền) — kế hoạch triển khai

> **Cho agent thực hiện:** dùng superpowers:subagent-driven-development hoặc superpowers:executing-plans, làm từng việc một. Các bước dùng ô `- [ ]` để theo dõi.

**Mục tiêu:** một bản cài riêng của tiện ích Zalo chạy hoàn toàn trong Chrome, không cần CRM: khách, thẻ, ghi chú, nhắc việc, tin mẫu và gõ tắt, thành viên nhóm, Excel, xuất hội thoại, sao lưu.

**Kiến trúc:** code dùng chung gọi CRM qua một cổng `ZaloCrmPort`. Bản CRM đưa `fetch` thật; bản độc lập đưa một "CRM nhỏ" trả về đối tượng `Response` thật từ IndexedDB, nên code đang đọc phản hồi không phải đổi. Một cổng thứ hai trên trang (`ZaloPageGate`) giữ dữ liệu tới khi chắc chắn không có bản CRM. Script đóng gói riêng ghép file dùng chung với `extensions/zalo-local/`.

**Công nghệ:** tiện ích Chrome MV3, JavaScript thuần, IndexedDB, `node --test`, Chromium headless. Không thêm thư viện.

**Thiết kế:** `docs/superpowers/specs/2026-12-31-zalo-ban-doc-lap-design.md`. Kế hoạch lập luận từ bản này; mâu thuẫn thì bản thiết kế thắng.

**Ngoài phần này:** gửi tin, kết bạn, chiến dịch (phần 2); chúc sinh nhật, cảm xúc (phần 3). Phần 1 không phát tin, lời mời hay cảm xúc nào.

## Ràng buộc chung

- Bảy điều ở mục 6 của thiết kế áp cho mọi việc.
- Code dùng chung **không** hỏi "đang là bản nào". Khác biệt chỉ nằm ở `ZaloCrmPort`, `ZaloPageGate`, `ZaloPanelProfile`, manifest và trang riêng. Không có `ZaloPageGate` hay `ZaloPanelProfile.say` thì hành vi như hiện nay.
- Bản CRM: manifest giống hệt, cùng lời gọi CRM và Zalo, không sửa kỳ vọng của test cũ. Chỉ được thêm tên file mới vào danh sách đóng gói.
- Bản độc lập: host duy nhất `https://chat.zalo.me/*`; không có `externally_connectable`; `connect-src 'none'`; ảnh `'self' https://*.zadn.vn`; quyền `storage`, `alarms`, `sidePanel`, `clipboardWrite`, `unlimitedStorage`.
- Mọi bản ghi mang mã tài khoản Zalo (`uid`); mọi truy vấn lọc theo `uid` lấy từ phiên, không lấy từ trang gửi lên.
- Chưa biết danh sách chat ẩn thì mọi thao tác có dữ liệu chat hoặc khách trả lỗi `hidden-unknown`. Ngoại lệ: tin mẫu, cài đặt, xoá dữ liệu, và `GET chats` mà phần nền gọi để khôi phục lựa chọn (Việc 4). Trên đường `ZaloCrmPort.fetch`, `hidden-unknown` là HTTP 503 để `classifyHttp` (`core.js:748`) xếp vào loại thử lại; không dùng 400, 401, 403, 413.
- Mã bản ghi là GUID (`crypto.randomUUID()`), vì bảng bên chỉ nhận GUID.
- Không ghi tên, nội dung, mã chat, số điện thoại vào nhật ký hay báo cáo kỹ thuật.
- Không sửa DOM của trang Zalo, trừ việc thay chữ trong ô soạn tin khi người dùng chọn mẫu gõ tắt. Không kỹ thuật che giấu với Zalo.
- Kho mã công khai: không mã Zalo thật, địa chỉ nội bộ, đường dẫn máy.
- Mỗi việc: viết test cùng code, chạy `node --check` cho file đã sửa, commit. **Cả bộ test chạy một lượt ở Việc 10.**

## Điểm cần soi

1. Bộ gõ tiếng Việt biến `/hocphi` thành `/hôcphi`, `/dd` thành `/đ`: vẫn phải ra gợi ý đúng (Việc 9: `bo go tieng Viet van khop ma`).
2. Bấm Enter hai lần nhanh khi mẫu đang được điền: Enter thứ hai không được gửi chữ `/hp` cho khách (Việc 9: `enter lan hai khong lot`).
3. Ẩn một chat đúng lúc tin của chat đó đang được ghi: tin không được nằm lại trong kho (Việc 4: `an chat trong luc ghi tin`).
4. Gắn thẻ "Không liên hệ Zalo", ẩn chat rồi bỏ ẩn: thẻ phải còn (Việc 4: `the khong lien he song qua an va bo an`).
5. File Excel có ngày sinh viết nhiều kiểu, ô ngày dạng số, số điện thoại mất số 0 đầu: đọc đúng hoặc báo đúng dòng, không ghi sai (Việc 7: `ngay sinh nhieu dang`, `so mat so 0`).

## Bản đồ file

| File | Việc |
|---|---|
| `extensions/zalo/crm-port.js` (mới) | Cổng của bản CRM |
| `extensions/zalo/panel-profile.js` (mới) | Chữ, ô chức năng, trang kết nối của bản CRM |
| `extensions/zalo/background.js`, `hook.js`, `core.js`, `ui.js`, `panel*.js`, `panel.html` | Gọi qua cổng |
| `extensions/zalo-local/crm-port.js` | Cổng của bản độc lập: định tuyến, phiên |
| `extensions/zalo-local/db.js` | Mở kho, bảng, giao dịch |
| `extensions/zalo-local/chats.js`, `customers.js`, `replies.js`, `ledger.js`, `backup.js` | CRM nhỏ, mỗi việc một file |
| `extensions/zalo-local/gate.js` | `ZaloPageGate`, chạy trong trang trước `hook.js` |
| `extensions/zalo-local/shortcut.js`, `shortcut-core.js` | Gõ tắt; phần sau là hàm thuần |
| `extensions/zalo-local/measure.js` | Đếm cho phần đo |
| `extensions/zalo-local/panel-profile.js`, `start.html/js`, `manage.html/js/css`, `tables.js` | Giao diện riêng; `tables.js` là hàm thuần cho CSV và ngày sinh |
| `extensions/zalo-local/build.mjs`, `manifest.json`, `icons/`, `README.md` | Đóng gói |
| `extensions/zalo-local/test/*.test.mjs` | Test Node và Chromium |

---

### Việc 1: Cổng CRM trong code dùng chung

**File:** tạo `extensions/zalo/crm-port.js`; sửa `background.js:2,171,267-272,287,641,657,1018,3418,3442-3458,3510-3523`, `scripts/build-extension.mjs` (`PACKAGE_FILES`); test `extensions/zalo/test/port.test.mjs`.

**Giao diện tạo ra:**

```js
globalThis.ZaloCrmPort = {
  fetch(url, init) {},             // → Promise<Response>; ném lỗi = mất mạng
  pageUrl(origin, path) {},        // → string; path '' | '/inbox' | '/customers' | '/customers/<guid>'
  start(deps, uid) {},             // nút Kết nối / Bắt đầu → Promise<object>
  stop(deps, uid) {},              // nút Ngắt; uid là tài khoản màn hình đang hiện lúc bấm → Promise<void>
  account(uid, deps) {},           // trang báo tài khoản đang mở (không phải tin phát lại) → Promise<void>
  visible(state, knowsHidden) {},  // trạng thái được phép đưa ra màn hình → Promise<state>
  wake(deps) {},                   // mỗi lần phần nền nạp → Promise<void>
  accepts(uid, startedOnly) {},    // có nhận dữ liệu chat của uid không → Promise<boolean>
  replays(tabUid, observedUid) {}, // có bảo tab này báo lại tài khoản không → boolean
  session(state) {},               // phiên của mọi thứ đang hiện → Promise<string>
  hiding(uid) {},                  // ngay TRƯỚC khi ghi `hiddenIds` mới của uid → Promise<void>
  hidden(uid, hidden) {},          // Set mã chat ẩn của uid vừa được áp → Promise<void>
  page(message, deps) {},          // tin từ trang của tiện ích mà background không nhận → Promise<any> | undefined
  tab(message, sender, deps) {},   // như trên, từ script chạy trong tab Zalo
}
deps = { connectFlow, pair, load, save, setPanelAuth(auth), disconnect, forget(uid), hiddenKnown(), hiddenSet(uid), withHidden(uid, fn), openChat(tabId), dropHistoryOf(uid, hidden), announce, technicalReport }
```

- Bản CRM: `fetch` gọi `globalThis.fetch`; `pageUrl` nối chuỗi; `start` trả `deps.connectFlow()` (chính là `connectStartAction`); `stop` gọi `deps.disconnect()`; `visible` trả nguyên `state`; `accepts`, `replays` trả `true`; `session` trả `''`; `wake`, `account`, `hiding`, `hidden` không làm gì; `page`, `tab` trả `undefined`.
- `importScripts('crm-origins.js', 'crm-port.js', 'core.js', 'send.js')`.
- `deps.openChat(tabId)` trả `{ threadId, isGroup, name, seq } | null`, dùng cùng phép kiểm với `panelOpenGroup` (`C.panelView`): chat ẩn hay chưa chắc thì `null`.
- `deps.forget(uid)`: `clearHistory(uid)` rồi, trong `locked`, bỏ mục của uid khỏi `msgSeen`, `listOnly`, `setup`, bỏ `history` nếu là của uid, và bỏ mọi lô của uid trong `storage.session.held` (tin đang giữ chờ danh sách ẩn). Lô đã lấy ra bằng `takeHeld` mà đang phát lại thì dừng: vòng lặp ở `background.js:1258` so một bộ đếm trong bộ nhớ mà `forget` tăng. Bản CRM không gọi hàm này.
- `publicState` lấy `ZaloCrmPort.session(state)` trước khi đọc bất cứ gì và lấy lại sau khi dựng xong toàn bộ; khác nhau thì dựng lại, tối đa 3 lần, rồi trả như lúc chưa biết danh sách ẩn. Ở giữa, nó đọc `knowsHidden` trước, rồi dùng `ZaloCrmPort.visible(await load(), knowsHidden)` cho mọi trường đưa ra. `account` được gọi sau `locked` ở nhánh `data.kind === 'account'` khi `!replay`. `case 'connect-start'` và `case 'disconnect'` truyền `message.uid` vào `start`, `stop`; `panel-home.js:18` gửi kèm `uid: state.account` (bản CRM là `undefined` và bỏ qua).
- `deps.hiddenKnown()` đúng khi có ít nhất một tab đang mở đúng tài khoản đã ghép **và** `hiddenKnown(state)` đúng.
- `deps.setPanelAuth({ token, expiresAt, issuedAt, origin })` ghi `panelAuth` qua `panelWrite`, có kiểm `panelEpoch` và `sameLink` như `background.js:3106-3110`, rồi báo như nhánh thành công của `refreshPanelAuth`.
- **"Chat ẩn" nghĩa là gì** (áp cho cả kế hoạch). Tiện ích chỉ biết một chat bị ẩn khi danh sách mới từ trang tới, nên chat ẩn = chat có trong danh sách gần nhất đã nhận (`hiddenIds`). Từ đó có ba luật, không cần luật nào khác cho lúc tab tải lại:
  1. Mọi chỗ ghi lọc theo danh sách gần nhất. `hiddenIds` nằm trong `storage.session`, nên đóng Chrome là mất: chưa có danh sách của tài khoản trong phiên Chrome này thì không ghi.
  2. Danh sách mới tới thì dọn **mọi** kho, kể cả thứ vừa ghi trong lúc tab tải lại, trước khi bất cứ gì được hiện, xuất, sao lưu (thiết kế, mục 5: "Danh sách chat ẩn đổi thì dọn cả các kho mới").
  3. Đang chưa biết danh sách (tab tải lại, tab đóng) thì không hiện, không xuất, không sao lưu, không khôi phục, không bắt đầu lời gọi Zalo mới. Kết quả của lời gọi đã phát trước đó vẫn được nhận theo luật 1: nó không khác gì kết quả tới một giây trước khi tải lại, và bỏ nó đi thì mất tin và phí lượt đọc.
- `accepts`: chặn dữ liệu của tài khoản không được nhận (chưa bấm Bắt đầu, đã xoá, hay là tab của tài khoản khác). Kiểm trong `locked` ngay trước khi ghi, ở đầu hàm `gate` (`background.js:1010`, gồm `messages`, `groups` và lô phát lại; sai thì bỏ, không vào `held`, không đếm mất) và ở các sự kiện `conversations`, `names`, `friend-flags` (`:873-876,1153-1213`). `open-chat` kiểm ở đầu `applyPanelOpen` (`background.js:107`) bằng `accepts(uid, true)`, chỉ đòi `started`: sự kiện có thể tới trước khi `observed` kịp lưu, còn chuyện đúng tài khoản thì `panelView` đã kiểm. `data.chat == null` (lệnh xoá chat đang mở) được xử lý trước phép kiểm này. Chỗ này không lấy `locked`, vì `noteDoc` giữ khoá trong lúc chờ hàng đợi đó. `finalizeRun` giữ phép kiểm đúng liên kết như hiện nay.
- `dropHiddenLocal` hiện chưa dọn `openChats` và `dongBo` trong `storage.session`, `pairRestore.chats`, `setup[uid].groups`, `historyRound.left` và các dòng của nhóm ẩn trong `historyGroups`, `historyCount`, `historyIds`. Thêm `deps.dropHistoryOf(uid, hidden)` làm việc này trong `locked`; chỉ `ZaloCrmPort.hidden` của bản độc lập gọi. Sổ `calls` không bị đụng tới nên hạn mức không đổi. Test `tai lai tab roi an them mot chat` quét toàn bộ kho và là chuẩn: kho dùng chung nào còn sót mã, tên hay tin của chat ẩn thì dọn thêm ở đúng chỗ này.
- `replayTabs()` (`background.js:1476,3568`) chờ `ensureTabs()` rồi chỉ gửi lệnh tới tab mà `ZaloCrmPort.replays(tabs.get(tab.id) || '', observed.uid)` trả `true`, để lượt báo lại sau khi ghép B không làm tab A giành lại phiên.
- `answered(fn)`: lấy `ZaloCrmPort.session` trước và sau khi `fn` dựng xong câu trả lời, khác nhau thì trả `{ ok: false, session, error: 'account-changed' }`, giống nhau thì gắn thêm `session`. Bọc mọi câu trả lời có tên, mã hay nội dung chat cho trang tiện ích: `panel-view`, `panel-note`, `panel-tag`, `panel-tags`, `panel-quick-replies`, `panel-open-group`, và mọi loại trong `FRIEND_TYPES` (`:3347`). `session` là `''` (bản CRM) thì trả nguyên câu trả lời, không thêm trường.
- Thành viên nhóm (`background.js:2040-2051`): `dropHiddenLocal` gọi `dropMembers()` khi nhóm của `memberView` vừa bị ẩn; `pushMembers` và chỗ nhận kết quả `group-members` (`:2777-2780`) kiểm lại mã nhóm bằng danh sách ẩn mới nhất, nhóm ẩn thì `dropMembers()`. Đây là thay đổi duy nhất chạm cả bản CRM; kết quả giống nhánh có sẵn ở `:2432`, chỉ sớm hơn.
- `deps.withHidden(uid, fn)`: trong **một** `locked`, đọc `hiddenIds[uid]` rồi chờ `fn(Set)`; chưa từng có danh sách thì không gọi `fn`.
- `ZaloCrmPort.hidden(uid, hidden)` được gọi ở cuối `dropHiddenLocal`, tức là **trong** `locked` và **sau** khi `hiddenIds` mới đã ghi: cổng không được gọi lại hàm nào dùng `locked`. `ZaloCrmPort.hiding(uid)` được chờ xong ngay trước `background.js:1238`, cũng trong `locked`.
- `pair()` nhận thêm `expectUid` (bản CRM không truyền): khác `observed.uid` thì trả `{ ok: false, status: 0, errorCode: 'account-changed' }` mà không gọi gì.
- `handleOwnPage` nhánh `default` trả `ZaloCrmPort.page(message, deps)`; listener `onMessage` có nhánh `sender.tab` của trang Zalo (khung chính, địa chỉ khớp `ZALO_URLS`) gọi `ZaloCrmPort.tab`.

**Bước:**

- [ ] Test `port.test.mjs`:
  - `background chi goi mang qua cong`: đọc `background.js`, `send.js`; `/(?<![.\w])fetch\(/` không khớp dòng code nào, và `ZaloCrmPort.fetch(` có đúng 5 chỗ.
  - `cong CRM chuyen nguyen tham so`: thay `globalThis.fetch` bằng hàm ghi lại; `fetch(url, init)` nhận đúng hai tham số cùng tham chiếu; `pageUrl('https://a.vn', '/customers')` là `'https://a.vn/customers'`.
- [ ] Viết `crm-port.js`, thay năm chỗ `fetch`, chỗ mở trang, `connect-start`, `dropHiddenLocal`, hai nhánh tin.
- [ ] `node extensions/zalo/scripts/build-extension.mjs --check` đạt; `git diff --stat` không có `manifest.json`.
- [ ] Commit `refactor(zalo): gom lời gọi CRM vào một cổng`.

### Việc 2: Chữ và ô chức năng của bảng bên thành dữ liệu

**File:** tạo `extensions/zalo/panel-profile.js`; sửa `ui.js`, `panel-home.js:18-21,42-50,300-376`, `panel.js`, `panel-friends.js`, `panel-members.js`, `panel.html` (nạp `panel-profile.js` ngay trước `ui.js`), `PACKAGE_FILES`.

**Giao diện tạo ra:**

```js
globalThis.ZaloPanelProfile = {
  brand, logo,                      // 'Zalo → CRM', 'assets/crm-logo.svg'
  connectPage,                      // 'popup.html?view=panel'
  people: true,                     // có thẻ/công tắc "Đưa bạn bè lên CRM"
  groups(ctx) {},                   // → [[tên nhóm, [[icon, nhãn, id, phụ đề]…]]…]; ctx = { state, view, blocked, subs }
  bar(ctx) {},                      // → [[icon, nhãn, hành động]…]; hành động: 'open-crm' | 'refresh' | 'page:<đường dẫn>'
  notice(ctx) {},                   // → { text, action } | null: dòng nhắc đầu màn chính
  say: null,                        // (text) → text, hoặc null
}
ZaloUi.say(text)                    // profile.say ? profile.say(text) : text
```

- `node()`, `setText()`, `placeholder`, `aria-label`, `title`, `confirm()` trong bốn file bảng bên đều đi qua `ZaloUi.say`. Không đổi câu chữ nào của bản CRM.
- Ô có id `page:<đường dẫn>` gửi `panel-open-crm` với `page` là đường dẫn. `panelAction` nhận `page` thuộc danh sách `ZaloCrmPort.pages` (bản CRM: `['inbox', 'customers']`), thay cho mảng viết cứng ở `background.js:268`.

**Bước:**

- [ ] Test trong `extensions/zalo/test/port.test.mjs`: `o chuc nang cua ban CRM giu nguyen`: `groups()` của profile CRM cho danh sách id đúng thứ tự `customer,tags,notes,history,friends,members,replies,inbox,customers,disabled,chat,old,names,hidden,connect,report,disconnect`, có thêm `halt` trước `disconnect` khi `state.halt`.
- [ ] Sửa code; mở `panel.html` không lỗi cú pháp (`node --check` từng file).
- [ ] Commit `refactor(zalo): tách chữ và ô chức năng của bảng bên`.

### Việc 3: Gói riêng và ở chung với bản CRM

**File:** tạo `extensions/zalo-local/{manifest.json,build.mjs,gate.js,icons/}`, cùng bản tối thiểu của `crm-port.js` (đủ tên hàm; `fetch` trả 404, `visible` trả nguyên `state`, còn lại không làm gì) và `panel-profile.js` (đủ trường, `groups()` trả `[]`) để gói dựng được ngay, Việc 4 và 6 viết tiếp vào đó; sửa `hook.js:14,828,873,906,949`, `core.js` (`PRE_SEND_REASONS`, `STOP_REASONS`), `background.js` (`receivePageEvent`, `publicState`), `panel-home.js` (dòng báo); `.gitignore` thêm `extensions/zalo-local/dist/`; test `extensions/zalo-local/test/build.test.mjs`, `gate.test.mjs`.

**Giao diện tạo ra:**

```js
// build.mjs
export const LOCAL_KEY            // khoá công khai RSA 2048 mới; khoá riêng không lưu ở đâu
export function buildLocal(out)   // → { dir, file, manifest }; dist/local/ và dist/vni-zalo-doc-lap-<version>.zip
// gate.js (MAIN, document_start, sau core.js, trước hook.js)
globalThis.ZaloPageGate = { emit(event, send), allow() }   // allow() → boolean, đồng bộ
```

- Gói độc lập = `PACKAGE_FILES`/`PACKAGE_DIRS` của bản CRM **bỏ** `popup.*`, `crm-origins.js`, `crm-port.js`, `panel-profile.js`, `manifest.json`, `icons/`, rồi thêm file riêng. `crm-origins.js` sinh ra đúng một mục `{ origin: 'https://zalo-local.invalid', name: 'Máy này', openPath: '/' }`.
- Khi đóng gói, trong `hook.js` và `bridge.js`: `crm-zalo-` → `vni-local-zalo-`, `__crmZaloReadHook` → `__vniLocalZaloHook`. Sau khi thay, còn chuỗi `crm-zalo-` hay `__crmZalo` trong bất kỳ file nào trừ `gate.js` thì build báo lỗi.
- Manifest: tên `VNI Zalo cá nhân`, phiên bản `0.1.0`, luôn có `key`. Content script ở việc này: MAIN `core.js, gate.js, hook.js`; ISOLATED `bridge.js`. Việc 9 nối thêm `shortcut-core.js, shortcut.js` sau `bridge.js`; Việc 10 chèn `measure.js` giữa `gate.js` và `hook.js`.
- `build.mjs` có mảng `LOCAL_FILES`; mỗi việc tạo file nào thì thêm file đó. Build báo lỗi khi một file được nhắc trong manifest, `importScripts` hay thẻ `script`/`link` của trang HTML không có trong gói.
- Cổng trang có ba trạng thái:
  - `giữ`: `emit` xếp sự kiện vào bộ nhớ, tối đa 2.000; đầy thì bỏ sự kiện `messages` cũ nhất, không bao giờ bỏ `account` hay `hidden`. `allow()` là `false`.
  - `mở`: chuyển khi `document.readyState === 'complete'` và không thấy bản CRM; phát lại đúng thứ tự.
  - `chặn`: thấy `globalThis.__crmZaloReadHook`, hoặc sự kiện `crm-zalo-event`/`crm-zalo-bridge-ready` trên `document`, ở bất kỳ lúc nào. Xoá mọi thứ đang giữ, phát `{ kind: 'page-blocked', reason: 'hai-ban' }` ngay lúc chuyển và phát lại mỗi lần có `vni-local-zalo-bridge-ready` hoặc bất kỳ `vni-local-zalo-command` nào. Cầu nối luôn gửi `page-start` trước hai thứ đó, cả lúc nạp lẫn khi `renew-doc` (trang đổi địa chỉ tại chỗ), nên báo chặn luôn tới sau lần xoá cờ; ngoài ra chỉ cho `request-result` đi. Không mở lại trong đời trang đó. `allow()` tự kiểm cờ mỗi lần gọi.
- `hook.js`: `const gate = globalThis.ZaloPageGate || { emit: (_, send) => send(), allow: () => true }`. Lệnh tới khi `!gate.allow()` thì trả `hai-ban` (trước phát). Kiểm lại ngay trước ba chỗ gọi Zalo (`nativeSend.call`, hai `nativeFetch.call`); sai thì kết thúc như nhánh lỗi có sẵn ở đúng chỗ đó: trả lại trạng thái bận, dọn `oldWait` và đồng hồ.
- Phần nền giữ `pageBlocked[tabId]` trong `storage.session`, xoá khi tab báo `page-start`; `publicState().pageBlocked` là `'hai-ban'` hoặc `''`. Bảng bên hiện: "Đang bật cả bản CRM và bản độc lập. Hãy tắt một trong hai tiện ích rồi tải lại tab Zalo."

**Bước:**

- [ ] Test `build.test.mjs`: `manifest khong co dau vet CRM` (so cả đối tượng `host_permissions`, `permissions`, `content_security_policy`, không có `externally_connectable`); `ma tien ich khac ban CRM` (`extensionIdOf(LOCAL_KEY) !== extensionIdOf(DEV_KEY)`); `ten su kien da doi het`; `goi CRM khong co file rieng` (`buildRelease` không chứa `gate.js`, `db.js`).
- [ ] Test `gate.test.mjs` (chạy `gate.js` + `hook.js` đã đổi tên trong `vm`, theo cách của `hook.test.mjs`):
  - `giu toi khi tai xong`: phát `account`, `hidden` trước `load` → 0 sự kiện ra; sau `load` → đủ hai, đúng thứ tự.
  - `co ban CRM thi bo het`: đặt cờ trước, nạp cả `bridge.js` thật sau `gate.js` → phần nền giả nhận `page-start` rồi ít nhất một `page-blocked`, không loại sự kiện nào khác; gửi `renew-doc` → cũng vậy, và cờ chặn của tab vẫn bật ở cuối.
  - `ban CRM nap sau`: mở rồi mới phát `crm-zalo-bridge-ready` → `allow()` là `false`; `fire` trả `hai-ban`; `fetch` giả được gọi 0 lần.
  - `day bo nho van giu tai khoan va chat an`.
- [ ] Test Chromium `goi dung duoc va chay duoc`: nạp gói vừa dựng → phần nền không lỗi, `ZaloExtensionCore`, `ZaloCrmPort`, `ZaloCrmOrigins` đều có; mở `panel.html` không lỗi console.
- [ ] Viết code. Commit `feat(zalo-local): gói riêng, nhường khi có bản CRM`.

### Việc 4: Kho trong máy, phiên, đồng bộ

**File:** tạo `extensions/zalo-local/{db.js,chats.js,crm-port.js,start.html,start.js}`; test `extensions/zalo-local/test/local.chromium.test.mjs`; sửa `extensions/zalo/test/world.mjs` (thêm tuỳ chọn `variant: 'local'`: chép gói do `buildLocal` dựng, đổi địa chỉ Zalo sang loopback, không dựng CRM giả, giữ nguyên `crm-origins.js` của gói vì `prepareCopy` ghi danh sách rỗng khi thiếu `crmPort` làm `pair()` trả `bad-origin`; và `variant: 'both'`: nạp hai thư mục qua một `--load-extension`, giữ `key` của cả hai để biết phần nền nào là của bản nào, bật từng bản lúc nào do test chọn; mỗi lời gọi tới Zalo giả ghi được bản đã phát, bằng cách nối `?ban=` khi chép `hook.js` của từng gói).

**Kho** `vni-zalo-local` phiên bản 1 (khoá luôn bắt đầu bằng `uid`):

| Bảng | Khoá | Trường | Chỉ mục |
|---|---|---|---|
| `accounts` | `uid` | `name, token, channelId, historyEpoch, startedAt, started, lastListAt, share, lastBackupAt, settings{ senderName, shortcutsOn }` | |
| `chats` | `uid, key` | `threadId, isGroup, name, selected` | |
| `messages` | `uid, chatKey, messageId` | các trường của `C.pickMessage`, `recalled` | `uid, chatKey, sentAt` |
| `customers` | `uid, id` | `threadId, zaloName, displayName, phoneE164, birthday{ day, month, year }, tagIds, createdAt` | `uid, threadId`; `uid, phoneE164` |
| `tags` | `uid, id` | `name, color, system` | |
| `notes`, `reminders`, `logs` | `uid, id` | `customerId, …` | `uid, customerId` |
| `replies` | `uid, id` | `title, content, fallback, shortcut` | `uid, shortcut` duy nhất |
| `people` | `uid, id` | `name, avatar` | |
| `calls` | `uid, nonce` | `kind, grantedAt, notAfter, outcome, errorCode` | `uid, grantedAt` |
| `guard` | `uid` | `hiddenVersion, hiddenHash, hiding, haltReason, haltSeq, wiping`; sống qua xoá dữ liệu | |
| `blocks` | `uid, peerId` | người có thẻ "Không liên hệ Zalo" | |

**Giao diện tạo ra:**

```js
ZaloLocal.db.run(stores, mode, fn)      // một giao dịch IndexedDB; fn(tx) không được chờ việc ngoài IndexedDB
ZaloLocal.db.guarded(uid, hiddenOf, stores, mode, fn) // fn(tx, isHidden); luật phiên bản ở dưới; hỏng 3 lần, hoặc `guard.hiding` đang bật, thì ném 'hidden-unknown'
ZaloLocal.route(method, path, query, body, account) // → { status, data, errorCode }
ZaloLocal.ensureCustomer(tx, uid, threadId, name)   // → customer; có trong `blocks` thì gắn lại thẻ hệ thống
ZaloLocal.purgeHidden(uid, hidden)      // hidden: Set mã chat ẩn → Promise<void>; một giao dịch: dọn, tăng hiddenVersion nếu hiddenHash đổi, tắt hiding
ZaloLocal.reconcile(deps, want)         // want: { act: 'start' | 'stop' | 'wipe', uid } | undefined → Promise<object>; mọi lượt chạy nối đuôi nhau
ZaloLocal.nameOf(customer)              // displayName || zaloName || phoneE164
ZaloLocal.wipe(uid)                     // xoá mọi dòng của uid trong mọi bảng, trừ `calls` và `guard`
```

- `importScripts` đầu `crm-port.js` riêng, đúng thứ tự: `db.js, tables.js, ledger.js, chats.js, customers.js, replies.js`; việc nào tạo file thì thêm tên vào đây. Các file này chỉ dùng `ZaloExtensionCore` bên trong hàm, vì `core.js` nạp sau.
- **Luật phiên bản danh sách ẩn** (`guarded`), dùng cho mọi đọc ghi có chat hoặc khách, cả ở phần nền lẫn trang quản lý: đọc `guard.hiddenVersion` → lấy tập ẩn bằng `hiddenOf()` → mở giao dịch có cả bảng `guard` → đọc lại phiên bản và cờ `hiding`; phiên bản khác thì bỏ giao dịch và làm lại từ đầu, `hiding` bật thì từ chối. Thứ tự khi danh sách đổi luôn là: `hiding: true` xuống đĩa → ghi `hiddenIds` → dọn, tăng phiên bản, `hiding: false`. Phần nền chết ở bất kỳ chỗ nào giữa chừng thì cờ còn bật và không ai đọc ghi được cho tới khi dọn xong. `hiding` không tạo dòng `guard` cho tài khoản chưa từng bắt đầu. `hiddenHash` là SHA-256 của danh sách đã sắp xếp, để tải lại tab với danh sách y như cũ không làm đổi phiên.
- **Một chỗ đổi phiên** (`reconcile`), chạy tuần tự, được gọi từ `start`, `stop`, `account`, `wake` và op `wipe`. `want.uid` là tài khoản màn hình đang hiện lúc bấm, do trang gửi kèm (`state.account`); khác `observed.uid` lúc phần nền nhận lệnh thì trả `account-changed` và không làm gì:
  1. `guard.wiping` đang bật thì làm nốt bước xoá trước.
  2. `stop`: chỉ khi `want.uid` đang là tài khoản đã ghép: `deps.disconnect()`. Dù thế nào cũng xoá `token`, đặt `started: false` cho đúng `want.uid`. Dữ liệu giữ nguyên.
  3. `wipe`: đặt `guard.wiping: true` → như `stop` → `deps.forget(want.uid)` → `ZaloLocal.wipe(want.uid)`, giao dịch này cũng tắt `wiping`. Tài khoản tạo lại sau đó có `historyEpoch` mới.
  4. Đang ghép với tài khoản khác tài khoản đang mở: `deps.disconnect()` rồi `deps.save({ chatDirectory: [] })`; dữ liệu và `started` của tài khoản cũ giữ nguyên.
  5. Chưa ghép, và (`want.act === 'start'` với `want.uid === observed.uid`, hoặc tài khoản đang mở có `started: true`): `deps.pair({ …, expectUid: observed.uid })`, đọc lại `deps.load()`; tài khoản đổi trong lúc chờ thì quay lại bước 4, tối đa 3 vòng; ý định `start` của A không bao giờ áp cho B.
  6. Đã ghép: đặt `panelAuth`, rồi `deps.withHidden(uid, hidden => purgeHidden(uid, hidden))`. Phải đọc tập ẩn và dọn trong cùng `locked`: `purgeHidden` chỉ được gọi từ đây và từ `ZaloCrmPort.hidden`, nên không lượt nào cầm tập cũ mà tắt được cờ `hiding` của lượt mới. Bước này cũng gỡ cờ `hiding` còn sót từ lần phần nền chết giữa chừng.
- **Bắt đầu lại sau khi xoá là đồng bộ lại từ đầu.** Tin mà trang Zalo đang có (bộ đệm `recent` của `hook.js`) được lấy lại sau cú bấm Bắt đầu mới, như khi tải lại tab; đó là hành vi mong muốn. Điều phải giữ là: từ lúc xoá tới lúc bấm lại, không có gì được ghi.
- `visible(state, knowsHidden)`: `observed.uid !== pairedUid` thì trả `{ observed }`, tức là như chưa ghép; chưa biết danh sách ẩn thì trả `selectedChats` và `chatDirectory` rỗng. Trạng thái đưa ra có thêm `account` (`observed.uid`) và `session` = `<pairGen>.<hiddenVersion>` (`''` khi chưa ghép). `ZaloCrmPort.session` đọc số sau từ `guard`; `hiding` đang bật thì coi như chưa biết danh sách ẩn. Màn hình chỉ nhận câu trả lời `get-state` của lần hỏi mới nhất, và mỗi `state-changed` làm các lần hỏi trước đó hết hiệu lực (`stateToken` ở `panel-home.js:380`; `manage.html` làm y vậy). Vì vậy vừa ẩn một chat là phiên đổi, màn đang hiện bị xoá và câu trả lời cũ bị bỏ. Tải lại tab với danh sách y nguyên thì phiên không đổi: không chat nào mới bị ẩn nên dữ liệu đang hiện vẫn đúng; lúc chưa biết thì `visible` vẫn trả rỗng.
- `accepts(uid)`: chỉ `true` khi `accounts[uid].started` **và** `uid === observed.uid`, và nếu đang ghép thì `uid === pairedUid`. `startedOnly` thì chỉ xét điều đầu. Hai tab hai tài khoản: chỉ tài khoản báo sau cùng được nhận; `replays` chỉ `true` khi tab đã xác nhận đúng `observed.uid`; tab chưa rõ tài khoản thì không, vì nó có thể là A trả lời chậm. `POST pair` ghi `started: true` nên sau cú bấm Bắt đầu, lượt phát lại của trang được nhận đủ. Trước lần Bắt đầu đầu tiên, sau Ngắt và sau Xoá thì không có dữ liệu chat nào được giữ. Bảng bên thấy `session` đổi thì đóng màn con, xoá danh sách đang hiện rồi vẽ lại màn chính; bản CRM không có trường này nên không đổi.
- Cổng giữ `deps` từ lần `wake`; `hiddenOf` của `guarded` ở phần nền là `() => deps.hiddenSet(uid)`.
- `ZaloCrmPort.fetch` bóc đường dẫn sau `/api/zalo-personal/`, tìm tài khoản theo `Authorization` (`pair` không cần), trả `new Response(JSON.stringify({ success, data, message: '', errorCode }), { status })`. Mã sai: 401. Đường dẫn chưa có: 404. `init.signal` đã huỷ: ném lỗi.
- Tham số ghép: `{ origin: 'https://zalo-local.invalid', pairToken: 'local', verifier: 'local', confirmNew: false }`. `pair()` trả `{ ok, status, errorCode }`, không trả mã, nên mã lấy từ `deps.load()` sau đó: `setPanelAuth({ token: deviceToken, expiresAt: Number.MAX_SAFE_INTEGER, issuedAt: pairedAt, origin })`. Chrome mở lại làm mất `panelAuth` trong `storage.session`; `wake` đặt lại y như vậy.
- Đường dẫn của việc này, theo đúng hình dạng CRM giả ở `world.mjs:288-368`:
  - `POST pair` → `{ deviceToken, channelId, historyEpoch }`, giữ `historyEpoch` cũ nếu tài khoản đã có.
  - `GET chats`: chưa có danh sách ẩn vẫn trả đủ chat `selected`, không qua `guarded`. Phần nền giữ ở `pairRestore` rồi lọc trong `applyPairRestore` khi danh sách tới (`background.js:1507-1510,1528-1535`); `visible` vẫn trả rỗng nên không gì được hiện. Từ chối ở đây thì `selectedChats` rỗng, và lần `PUT` sau bỏ chọn gần hết chat của tài khoản.
  - `PUT chats`: chạy trong `guarded`; tên gửi lên rỗng, bằng mã chat, hay là tên tạm của nhóm thì không đè tên đã có; `ensureCustomer` áp cùng luật cho `zaloName`. Đánh dấu `selected`, chat không còn trong danh sách thành `selected: false` nhưng không xoá tin; chat cá nhân thì `ensureCustomer`.
  - `POST messages` (tin của chat ẩn bị bỏ trong giao dịch trả `invalid`; `not-selected` làm phần nền gửi lại) → `[{ messageId, type, status }]`, `status` là `accepted | duplicate | not-selected | invalid`, một dòng cho mỗi tin gửi lên với đúng `messageId`, `type` đã nhận: thiếu dòng nào thì phần nền gửi lại tin đó mãi (`background.js:1344-1357`, `core.js:1783-1792`). `recall` xoá chữ và tệp của tin, đặt `recalled: true`; tin gốc chưa có thì ghi bản rỗng để tin tới muộn không hiện lại nội dung.
  - `PUT profile` → 200. `POST heartbeat` → `{ active: true, people: share }`; `share` là `{ choice: 'dong-y', version: 1 }` ngay khi tạo, vì danh sách bạn không rời máy.
  - `PUT people/friends`: tìm lượt trong `calls` theo nonce, đúng `contact-list`, `grantedAt >= accounts.startedAt`; không có thì 410 `GIAY_PHEP_HET`. **Không** xét `notAfter` (hạn đó chỉ để phát lời gọi) và không cần đã có kết quả. `grantedAt > lastListAt` thì thay toàn bộ `people` và ghi `lastListAt`; bằng hoặc cũ hơn thì trả 200 mà không ghi.
  - `POST send/poll` → `{ off: true }`.
- `purgeHidden`: xoá `chats`, `messages`, `people` của chat ẩn. Khách của chat đó: không có `phoneE164` thì xoá cùng ghi chú, nhắc việc, nhật ký. Có số thì giữ như một dòng danh bạ chỉ gồm thứ người dùng tự nhập: bỏ `threadId`, `zaloName` và `logs`; giữ `displayName`, số, ngày sinh, thẻ, ghi chú, nhắc việc. Vì vậy tên học từ chat hay danh sách bạn chỉ được ghi vào `zaloName`; `displayName` chỉ do người dùng gõ hoặc nhập từ Excel; mọi nơi hiện tên dùng `nameOf`. Phần dọn này là một hàm thuần trên từng dòng (`stripHidden(row)` → dòng mới hoặc `null`), dùng lại ở khôi phục. `blocks` giữ lại. `POST messages`, `PUT chats`, `PUT people/friends`, `ensureCustomer` chạy trong `guarded` và bỏ qua chat ẩn bên trong giao dịch.
- `start.html` nói bốn điều: dữ liệu chỉ nằm trên Chrome này; gỡ tiện ích là mất nên hãy sao lưu; ẩn một chat thì dữ liệu của chat đó trên máy này bị xoá; gửi hàng loạt có thể khiến Zalo hạn chế hoặc khoá tài khoản. Nút **Bắt đầu** khoá khi `accountMissing`, kèm câu cần làm.

**Bước:**

- [ ] Test Chromium:
  - `bat dau khong can CRM` (AC1): vào màn chính; danh sách chat hiện. Ghi mọi yêu cầu mạng qua CDP `Network`: phần nền và trang tiện ích có 0 yêu cầu ngoài `chrome-extension:` và ảnh; yêu cầu do `hook.js` phát chỉ tới máy chủ Zalo giả.
  - `mo lai Chrome van con` (AC2): đóng và mở lại cùng hồ sơ → vẫn là màn chính, `panel-view` trả `customer`, không phải `need-crm`.
  - `chat an chi bao mot lan truoc khi tai xong` (AC16): vào Sẵn sàng; kho không có chat ẩn.
  - `tai lai tab roi an them mot chat`: hai tab cùng tài khoản; giữ kết quả `group-history`, `contact-list` và phản hồi `GET chats`, tải lại một tab, thả cả ba, tab kia phát tin và tên nhóm; rồi trả danh sách ẩn có thêm một chat → tìm mã, tên, tin của chat đó trong toàn bộ `storage.local`, `storage.session` và IndexedDB (trừ `hiddenIds`): 0 kết quả; các chat khác còn đủ tin; lúc chưa có danh sách thì màn hình trống và có 0 lời gọi Zalo mới.
  - `an chat trong luc ghi tin`: `hiddenIds` đổi rồi gọi `ZaloCrmPort.hidden` cùng lúc với `POST messages` của chat đó, giữ giao dịch ở ba chỗ: trước khi đọc phiên bản, sau khi lấy tập ẩn, sau khi ghi → cả ba: 0 tin trong `messages`. Ca giữ `reconcile` ngay trước `purgeHidden` rồi cho danh sách mới tới → danh sách mới phải chờ, kết thúc chat vừa ẩn không còn trong kho. Ca cuối: tắt phần nền sau khi ghi `hiddenIds`, trước khi dọn → `guarded` ở trang quản lý bị từ chối; phần nền nạp lại thì dọn xong và chạy tiếp.
  - `an chat cua khach co so`: khách có số, tên học từ chat, có tin và nhật ký → sau khi ẩn: còn số, ghi chú, thẻ; tên học từ chat không còn ở kho, màn hình, file xuất, bản sao lưu.
  - `the khong lien he song qua an va bo an`.
  - `doi tai khoan khong tron` (AC12): mở sẵn bảng bên (màn thẻ) và `manage.html`, đổi thẳng A → B. Ngay khi B được báo, kể cả lúc chưa có danh sách ẩn của B: cả hai màn không còn tên, chat, khách nào của A. B chưa từng bắt đầu thì hiện nút Bắt đầu; quay lại A thì tự vào lại và còn đủ dữ liệu. Làm lại khi tab A vẫn mở và phát tin, tên nhóm sau khi B được báo, rồi bấm Bắt đầu cho B → `chatDirectory`, kho và màn của B không có gì của A, và B vẫn đang chạy sau khi hai tab đều đã báo xong. Làm lại với `probe` của tab A bị giữ qua lúc ghép B. Lệnh Ngắt bấm lúc hiện A mà tới khi đang là B → B vẫn chạy. Giữ phản hồi `pair` của A rồi đổi sang B → B không được ghép, không có dòng `accounts` nào cho B.
  - `xoa du lieu giu so loi goi`: sau `wipe`, mọi bảng của uid rỗng trừ `calls` và `guard`; `msgSeen`, `listOnly`, bốn kho lịch sử cũ không còn mục của uid; dừng an toàn còn nguyên; bấm Bắt đầu lại vào được và lấy lại tin. Tắt phần nền ngay sau `guard.wiping` → lần nạp sau xoá nốt. Xoá khi `held` còn tin chờ, rồi mới nhận danh sách ẩn; và phát tin mới, tên nhóm mới sau khi xoá, cả trước lẫn sau danh sách ẩn → chưa bấm Bắt đầu thì kho, `held`, `chatDirectory`, `openChats` đều không có gì.
  - `danh sach ban be toi muon`: gửi `PUT people/friends` sau khi giấy phép hết hạn 10 giây và sau khi đã báo `done` → vẫn 200; gửi lại cùng nonce → 200, không nhân đôi; nonce cũ hơn lượt mới → 200 mà danh sách mới còn nguyên.
  - `thu hoi truoc tin goc`: `recall` tới trước, tin gốc tới sau → chữ vẫn rỗng.
  - `doi sang tai khoan cu ngay sau khi mo lai Chrome`: B đã bắt đầu từ trước, có chat đủ tên; đang ghép A thì đóng mở Chrome, đổi sang B, danh sách ẩn của B tới **sau** `pair` → B còn đủ chat `selected`, đủ tên, trừ chat ẩn; thẻ và ghi chú khách cũ mở được từ bảng bên. Chạy với một tab và hai tab Zalo.
  - `hai ban cung bat` (AC11, phần của phần 1): `variant: 'both'`, ba ca: bản độc lập nạp trước; bản CRM nạp trước; đang mở tab chỉ có bản độc lập, bật thêm bản CRM rồi tải lại tab. Bản độc lập báo `hai-ban` và máy chủ Zalo giả nhận 0 lời gọi của nó sau lúc đó; bản CRM vẫn nhận tin và gửi xong một tin xếp bằng `crm.press(...)` (`world.mjs:46`) sau khi chờ ít nhất 10 giây.
- [ ] Viết code. Commit `feat(zalo-local): kho trong máy, phiên và đồng bộ`.

### Việc 5: Sổ lời gọi đọc Zalo

**File:** tạo `extensions/zalo-local/ledger.js`; test `extensions/zalo-local/test/ledger.test.mjs`.

**Giao diện tạo ra:**

```js
ZaloLedger.decide({ calls, halt, kind, nonce, now }) // hàm thuần → { ok: true, notAfter, expire? } | { ok: false, reason, retryAfterMs, expire? }
ZaloLedger.settle({ call, halt, outcome, errorCode }) // hàm thuần → { status, call, halt }
```

Chép luật của `EfZaloPersonalStore.ActiveCalls.cs:216-354`, bỏ phần nhiều máy và kết bạn:

- Loại nhận: `group-history, group-names, group-members, contact-list, group-list, old-messages`; loại khác 400.
- Thứ tự xét: dừng an toàn → lượt đang mở (`notAfter` + 5 + 30 + 30 giây; quá thì chốt `unknown`) → cách lượt trước 15 giây → 60 mỗi giờ → không cấp vắt qua 0 giờ Việt Nam → 200 mỗi ngày → `contact-list` 5, `group-list` 5, `old-messages` 30, `group-members` 60 mỗi ngày → nonce đã dùng.
- Lý do từ chối giữ nguyên chữ: `dung-an-toan`, `dang-co-luot`, `qua-som`, `het-han-gio`, `het-han-ngay`, `da-dung`. Phản hồi 409 có `data: { reason, retryAfterMs, haltReason, haltSeq }`.
- `zalo-error` đặt dừng `loi-zalo-<mã>`; `unknown` đặt `khong-ro-ket-qua`; riêng `C.QUIET_TASKS` chỉ ghi sổ. Báo lại cùng kết quả: 200. Báo kết quả khác, kể cả khi lượt đã bị chốt `unknown` vì quá hạn: 409, `data.reason` là `da-co-ket-qua` (`background.js:2332-2334` đọc `raw.reason` để bỏ báo cáo khỏi hàng chờ; `errorCode` không thay được). Nonce lạ: 404.
- `active-calls/state` → `{ channelId, deviceId, haltReason, haltSeq, haltEffectiveAt: null, handoffDone: true, quietUntil: null, friend: null }`. `handoff` → 200 với dừng hiện tại; `haltReason` gửi kèm thì đặt nếu chưa có. `halt/clear` chỉ gỡ khi `haltSeq` khớp. Không khớp trả 409 `data: { reason: 'dung-moi', haltReason, haltSeq }` của lần dừng hiện tại; đã gỡ rồi thì 409 `data: { reason: 'khong-dung' }` (`background.js:2929-2930`).
- Cấp phép: đọc, quyết định, ghi `calls` trong **một** giao dịch `readwrite` trên `calls` và `guard`. `ttlMs` tính **sau** khi giao dịch xong: `notAfter - Date.now()`, không âm; `notAfter = now + 10000` với `now` lấy trước khi mở giao dịch. Dưới 1.000 thì sổ tự ghi `outcome: 'not-sent'` cho lượt đó rồi vẫn trả 200: `reserveDecision` (`core.js:1611-1622`) đi nhánh `release`, nên để trống thì lượt có thể bị chốt `unknown` và dừng an toàn nhầm. Phần nền có báo thêm `not-sent` (`background.js:2674-2683`) thì sổ trả 200: báo lại cùng kết quả không phải lỗi. Dừng an toàn nằm ở `guard`. Dọn dòng cũ hơn 48 giờ.

**Bước:**

- [ ] Test `ledger.test.mjs`, đồng hồ giả: mỗi lý do một test ở đúng mép (14.999 ms bị từ chối, 15.000 ms được); `ngay theo gio Viet Nam` (16:59:59Z và 17:00:00Z); `luot bo do chot unknown va dung`; `loai im lang khong dung`; `bao lai ket qua`; `bao ket qua sau khi da chot unknown` (409, `data.reason === 'da-co-ket-qua'`).
- [ ] Test Chromium `hai lan xin cung luc chi cap mot`; `luot thu 61 trong gio` (đúng `notAfter + 1 giờ + 5 giây` của lượt cũ nhất vẫn bị từ chối, sau 1 ms mới được cấp); `ghi dia cham thi han ngan lai` (giữ giao dịch 9,5 giây → `ttlMs` dưới 1.000, 0 lời gọi Zalo, lượt trong sổ là `not-sent`, sau 60 giây xin lượt mới được, không dừng an toàn); `bao cao khong ket hang cho` (kết quả tới sau khi đã chốt `unknown` → `pendingReports` rỗng, lượt đọc sau vẫn chạy được sau khi gỡ dừng); `xoa roi bat dau lai khong them luot` (đủ 5 `contact-list` → `wipe` → vẫn `het-han-ngay`).
- [ ] Viết code. Commit `feat(zalo-local): sổ lời gọi đọc Zalo`.

### Việc 6: Khách, thẻ, ghi chú, nhắc việc, tin mẫu

**File:** tạo `extensions/zalo-local/{customers.js,replies.js,panel-profile.js}` và `tables.js` với `parsePhone`, `parseBirthday` (chữ ký ở Việc 7, việc đó thêm phần còn lại); test thêm vào `local.chromium.test.mjs`.

**Đường dẫn bảng bên** (đúng hình dạng `CrmZaloPanelService.cs`):

- `GET panel/chat` → nhóm: `{ kind: 'group', staffName, channelName }`; cá nhân: `{ kind: 'customer', staffName, channelName, canWrite: true, customer{ id, displayName, phoneE164, tags[] }, notes[5], timeline[10], reminders[] }`. Chưa có khách thì `ensureCustomer`. `staffName` = `settings.senderName` hoặc tên Zalo; `channelName` = tên Zalo. `timeline` trộn tin và nhật ký thẻ, mới nhất trước, mỗi dòng `{ createdAt, authorName, body }`; mọi `createdAt` trả cho bảng bên là chữ đọc được theo giờ Việt Nam, vì `panel.js:68` in thẳng. `reminders` chỉ gồm việc chưa xong.
- `GET panel/tags`, `GET panel/quick-replies`, `POST panel/customers/{id}/notes`, `POST|DELETE panel/customers/{id}/tags/{tagId}`.
- `POST panel/friend-invites/member-states` → `{ items: [] }`; `GET …/batches/current` → `{ mode: 'Off', remainingToday: 0, batch: null, canImport: false, staffId: uid, staffName, channelName }`; phần còn lại của `friend-invites` → 409 `FRIEND_INVITE_OFF`.

**Tin trang riêng** `{ type: 'local', op, session, … }` → `{ ok: true, session, data } | { ok: false, session, error }`. `session` gửi lên khác phiên hiện tại thì trả `account-changed` và không làm gì (trừ `overview`, dùng để lấy phiên). Phiên được đọc lại sau khi đọc kho xong: khác lúc đầu thì cũng trả `account-changed`, không kèm dữ liệu. `panel-view` và các thao tác của bảng bên trả kèm `session` theo cùng cách và bảng bên bỏ câu trả lời có `session` khác trạng thái mới nhất. `state-changed` có `session` mới, và `panel-changed`, đều tăng `followToken` (`panel-home.js:137`) rồi hỏi lại nhóm đang mở. Trang nghe `state-changed`: `session` đổi, hoặc trạng thái thành chưa biết chat ẩn, thì xoá nội dung đang hiện trước rồi mới tải lại; mỗi lần xoá thì tăng một bộ đếm lượt của trang, và câu trả lời của yêu cầu gửi ở lượt cũ bị bỏ, kể cả khi `session` vẫn như cũ (tải lại tab với danh sách ẩn y nguyên). Bảng bên áp cùng luật cho mọi câu trả lời này. Test Chromium `an chat khi ho so dang mo`: hồ sơ mở ở cả bảng bên và `manage.html`, giữ một câu trả lời `customers.get`, ẩn chat đó → tên biến mất ở cả hai, câu trả lời tới muộn không hiện lại; làm lại với `get-state` bị giữ sau khi đã đọc danh sách chat, với phản hồi `group-members` và phản hồi `panel-open-group` bị giữ khi ẩn chính nhóm đang xem; làm lại với ca tải lại tab Zalo mà chưa trả danh sách ẩn. `error` thuộc `account-changed, need-start, hidden-unknown, not-found, invalid, duplicate-phone, duplicate-shortcut, in-use`:

| `op` | Vào → ra |
|---|---|
| `overview` | → `{ accountName, customers, dueReminders, backupAgeDays, halted }` |
| `customers.list` | `{ search, tagId, page }` → `{ items, total }`, 50 mỗi trang; tìm cả trong `people` chưa có khách (`{ peerId, displayName }`) |
| `customers.open` | `{ peerId }` → `{ id }` |
| `customers.get` | `{ id }` → khách, thẻ, mọi ghi chú, nhắc việc |
| `customers.save` | `{ id, displayName, phone, birthday }` → `{ id }`; `id: null` là tạo mới, phải có số |
| `customers.tag`, `notes.add`, `notes.delete` | |
| `reminders.list` | `{ due: 'today' \| 'open' }`; hôm nay theo giờ Việt Nam, gồm việc quá hạn |
| `reminders.save`, `reminders.done` | `{ customerId, title, dueAtUtc }`, `{ id }` |
| `tags.list/save/delete` | tên 1–100 ký tự, không trùng, màu `#RRGGBB` |
| `replies.list/save/delete` | `{ id, title, content, fallback, shortcut }` |
| `settings.get/save`, `wipe` | |

- Thẻ "Không liên hệ Zalo" (`system: 'no-contact'`) tạo sẵn; đổi tên, xoá trả `in-use`; gắn và gỡ thẻ này cập nhật `blocks` trong cùng giao dịch.
- Tin mẫu: `title` 1–200, `content` 1–4.000, `fallback` 1–50 (mặc định `bạn`), `shortcut` rỗng hoặc `/^[a-z0-9]{1,20}$/` sau khi đổi chữ thường, không trùng. Biến như hiện nay: `{ten_khach}`, `{ten_nhan_vien}`, `{ten_trang}`; tên trống hoặc toàn chữ số thì dùng `fallback`, cả khi bấm **Chép** ở bảng bên (`panel.js:82` truyền thêm `reply.fallback`, không có thì như cũ).
- `panel-profile.js`: thương hiệu `VNI Zalo cá nhân`; `connectPage: 'start.html'`; `people: false`; nhóm ô: **KHÁCH** (khách đang chat, thẻ, ghi chú, lịch sử, thành viên nhóm), **NHANH** (tin mẫu, `page:replies` Sửa tin mẫu), **DỮ LIỆU** (`page:customers`, `page:reminders`, `page:export`, `page:excel`, `page:backup`), **ĐỒNG BỘ** (như bản CRM), **HỆ THỐNG** (`page:settings`, chép báo cáo, gỡ dừng, ngắt). Ô Kết bạn, Chiến dịch, Sinh nhật, Cảm xúc chưa hiện ở phần này. `notice`: quá 7 ngày chưa sao lưu, hoặc chưa sao lưu lần nào sau 7 ngày dùng.
- `say` đổi mọi câu có "CRM" sang câu đúng với bản này. Ở màn Thành viên nhóm, câu của `mode: 'Off'` thành "Mời kết bạn sẽ có ở bản sau." **Ngắt** giữ dữ liệu; xoá nằm ở trang Cài đặt.

**Bước:**

- [ ] Test Chromium: `gan the viet ghi chu tu bang ben` (AC2: đóng mở Chrome vẫn đủ); `khong con chu CRM` (đi qua mọi màn của bảng bên, `start.html`, mọi trang của `manage.html`: `innerText`, `placeholder`, `title`, `aria-label` không chứa `CRM`); `chua biet chat an thi khong tra khach` (`customers.list` → `hidden-unknown`); `khach tai khoan khac khong sua duoc` (id của A khi đang ở B → `not-found`); `ma go tat trung bi tu choi` (hai lần lưu cùng lúc: một thành công, một `duplicate-shortcut`); `thanh vien nhom xem duoc, khong moi duoc`.
- [ ] Viết code. Commit `feat(zalo-local): khách, thẻ, ghi chú, nhắc việc, tin mẫu`.

### Việc 7: Trang rộng, Excel, xuất hội thoại

**File:** tạo `extensions/zalo-local/{manage.html,manage.js,manage.css}`; sửa `tables.js`; test `extensions/zalo-local/test/tables.test.mjs` và Chromium.

**Giao diện tạo ra:**

```js
ZaloTables.toCsv(rows)              // → string: BOM, CRLF, ô có , " hay xuống dòng thì bọc "; ô bắt đầu = + - @ tab CR thì thêm ' ở đầu
ZaloTables.parseBirthday(text, numeric) // → { day, month, year|null } | null
ZaloTables.parsePhone(text)         // → '+84…' | null
ZaloTables.guessColumns(header)     // → { name, phone, tags, note, birthday } chỉ số cột hoặc -1
op 'customers.import' { rows: [{ line, name, phone, tags[], note, birthday }], commit } // → { create, update, skipped: [{ line, reason }] }
op 'customers.export' { page }      // → { rows, more }
op 'chats.list' {}                  // → [{ key, name, isGroup, messages }]
op 'messages.export' { chatKey, fromDay, toDay, cursor } // → { rows, next }, 2.000 dòng mỗi lượt
```

- `ZaloCrmPort.pages = ['customers', 'replies', 'reminders', 'export', 'excel', 'backup', 'settings']`; `pageUrl(_, path)` → `chrome.runtime.getURL('manage.html') + '#' + path` (`''` thành `#customers`, `/customers/<id>` giữ nguyên). Trang dùng `vendor/bootstrap`, `ui.css`, `icons.js` sẵn có, nghe `hashchange`.
- Xuất nhiều lượt dùng chung một `session`. Trang gom đủ rồi hỏi `overview` ngay trước khi tải file: `session` khác lúc bắt đầu thì bỏ hết và xuất lại, tối đa 3 lần.
- Đọc file bằng `sheet.js` có sẵn. Màn nhập cho sửa cột đoán sai, xem trước, rồi mới ghi. Số đã có thì **bổ sung** thẻ, ghi chú chưa có, ngày sinh còn trống; không ghi đè tên. Cả lượt ghi là một giao dịch.
- Ngày sinh nhận `dd/mm`, `dd/mm/yyyy` (dấu `/`, `-`, `.`), `yyyy-mm-dd`, và số ngày của Excel khi ô là số. `29/02` không năm hợp lệ; `31/02` không.
- File khách: tên, số (`+84…`), thẻ (cách nhau `; `), ghi chú, ngày sinh, ngày tạo. File hội thoại: thời gian (giờ Việt Nam), người gửi, chiều (`Gửi`/`Nhận`), loại, nội dung, liên kết; tin thu hồi ghi `(đã thu hồi)`.

- `sheet.js` chỉ đọc tối đa 2 MB và 1.000 dòng dữ liệu: vượt thì báo rõ giới hạn trước khi nhập, không nhập một phần. README ghi là file xuất trên 1.000 khách phải chia nhỏ khi nhập lại; sao lưu và khôi phục không bị giới hạn này.

**Bước:**

- [ ] Test `tables.test.mjs`: `ngay sinh nhieu dang` (`'5/3'`, `'05/03/1990'`, `'1990-03-05'`, số `32937` → 5/3/1990; `'31/02'`, `'13/13'`, `'abc'` → `null`); `so mat so 0` (`'912345678'`, `'0912 345 678'`, `"'+84912345678"` → `'+84912345678'`; `'123'` → `null`); `cong thuc trong o` (`'=1+1'` → `"'=1+1"`); `xuat roi nhap lai giong nhau`.
- [ ] Test Chromium: `nhap Excel xem truoc roi ghi` (dòng sai báo đúng số dòng, nhập lần hai không tạo thêm khách); `xuat hoi thoai dung chat dung ngay` (mép 0 giờ Việt Nam; chat ẩn không có trong `chats.list` và gọi thẳng khoá của nó trả `not-found`); `an chat giua hai luot xuat` (ẩn chat sau lượt đầu → file không có chat đó, hoặc báo không còn chat); `ten co the HTML hien nguyen chu`.
- [ ] Viết code. Commit `feat(zalo-local): trang quản lý, Excel và xuất hội thoại`.

### Việc 8: Sao lưu và khôi phục

**File:** tạo `extensions/zalo-local/backup.js` (nạp trong `manage.html`, đọc ghi kho trực tiếp vì tin nhắn của phần nền có giới hạn cỡ); test Chromium.

**Giao diện tạo ra:**

```js
ZaloBackup.create(askGate)                 // → Blob; askGate() → Promise<{ uid, hidden, hiddenVersion, startedAt }>
ZaloBackup.inspect(file, { uid })          // → { counts, createdAt, data } hoặc ném { code }: 'bad-file' | 'bad-version' | 'bad-hash' | 'other-account' | 'too-big'
ZaloBackup.restore(data, askGate)          // → { restored, droppedHidden }
op 'backup.gate' {}                        // → { uid, hiddenVersion, hidden: [...], startedAt }, đọc phiên bản trước rồi mới lấy tập ẩn; hoặc hidden-unknown
op 'backup.done' { kind: 'create' | 'restore' }
```

- File: `{ format: 'vni-zalo-doc-lap', version: 1, uid, createdAt, sha256, data }`, `sha256` tính trên `JSON.stringify(data)`. `data` gồm `settings` của tài khoản và mọi bảng trừ `accounts`, `guard`. Tối đa 300 MB. Kiểm **từng dòng** (kiểu, độ dài, `uid` khớp, GUID) trước khi mở giao dịch.
- `restore` hỏi `askGate()` ngay trước khi ghi, rồi trong **một** giao dịch `readwrite` trên mọi bảng: đọc `guard.hiddenVersion` và `accounts.startedAt`, khác câu trả lời của `askGate`, hoặc `guard.hiding` đang bật, thì `tx.abort()` và hỏi lại, tối đa 3 lần, sau đó báo lỗi và không đổi gì. `uid` của câu trả lời khác `uid` lúc người dùng bấm Khôi phục thì dừng ngay với `account-changed`, không hỏi lại. Nhờ vậy đóng trang ngay sau khi giao dịch xong cũng không để lại chat ẩn. Tiếp theo trong cùng giao dịch: đọc `calls`, `blocks`, dừng an toàn, mã khách và số có thẻ "Không liên hệ Zalo" đang có → xoá dòng của `uid` → ghi dữ liệu file đã bỏ chat ẩn, khách qua `stripHidden` → gộp `calls` theo nonce (dòng trên máy thắng), gộp `blocks`, gắn lại thẻ cho người đang có (theo `threadId`, theo số; không có trong file thì giữ lại cả khách đó, sau khi qua cùng hàm `stripHidden`) → bảng `guard` không đụng tới; `accounts` chỉ nhận `settings` từ file. Lỗi bất kỳ thì `tx.abort()`.
- `create` đọc mọi bảng trong **một** giao dịch theo luật `guarded`, dựng file, rồi hỏi lại `askGate()` ngay trước khi tải: `hiddenVersion` khác thì làm lại, chưa biết danh sách ẩn thì báo lỗi.
- `backup.done`: với `restore` thì báo bảng bên làm mới; với `create` ghi `lastBackupAt`. Tính đúng của dữ liệu không phụ thuộc tin này.
- Màn hình: trước khi tải về nhắc "File chứa số điện thoại và nội dung chat"; trước khi khôi phục hiện số lượng và hỏi xác nhận.

**Bước:**

- [ ] Test Chromium:
  - `sao luu roi khoi phuc du`: xoá dữ liệu, khôi phục → số dòng từng bảng bằng lúc sao lưu.
  - `file hong va file tai khoan khac` (AC10): sửa một byte, cắt đôi, đổi `uid`, một dòng sai kiểu ở giữa → đúng mã lỗi; chụp toàn bộ kho trước và sau giống hệt.
  - `hong giua chung khong mat du lieu`: làm một `put` ném lỗi → kho như cũ.
  - `an va gan the sau khi sao luu` (AC13, phần dữ liệu): sau khôi phục, chat ẩn không có trong kho, file xuất hay bản sao lưu mới; người kia vẫn có thẻ.
  - `an chat giua luc hoi va luc ghi`: `purgeHidden` chạy xong sau `backup.gate`, trước khi mở giao dịch; đóng trang ngay khi giao dịch xong, trước `backup.done` → chat đó không có trong kho. Cùng thứ tự với `create` → file không có chat đó. Tắt phần nền giữa lúc ghi `hiddenIds` và lúc dọn → khôi phục bị từ chối, kho như cũ. Chưa biết danh sách ẩn thì `backup.gate` trả `hidden-unknown`. Tải lại tab ngay sau `backup.gate` rồi trả danh sách có thêm một chat ẩn → chat đó không có trong kho và không có trong file.
  - `khoi phuc khong them luot`: 5/5 `contact-list`, khôi phục file lúc 0 → vẫn `het-han-ngay`.
  - `dung an toan con nguyen` (AC20, phần đọc): đặt dừng sau khi sao lưu → khôi phục → cấp phép vẫn `dung-an-toan` cho tới khi gỡ.
- [ ] Viết code. Commit `feat(zalo-local): sao lưu và khôi phục`.

### Việc 9: Gõ tắt tin mẫu trong ô chat Zalo

**File:** tạo `extensions/zalo-local/{shortcut-core.js,shortcut.js}`; sửa `crm-port.js` (`tab`); test `extensions/zalo-local/test/shortcut.test.mjs` và Chromium.

**Giao diện tạo ra:**

```js
ZaloShortcut.codeOf(text)        // '/hôcphi' → 'hocphi'; không phải '/' + 0–20 chữ hoặc số → null
ZaloShortcut.suggest(items, code) // tối đa 8, mã khớp đầu trước rồi theo mã; [] nếu không có
ZaloShortcut.sameText(a, b)      // so sau khi chuẩn hoá xuống dòng, khoảng trắng cứng và xuống dòng cuối
tin 'shortcut-list' { uid }      // → { on, items: [{ id, code, title }] }; uid khác tài khoản đã ghép thì { on: false, items: [] }
tin 'shortcut-fill' { id, uid, chat } // uid: tài khoản của trang; chat: { threadId, isGroup } | null mà script thấy ở sự kiện open-chat gần nhất
                                 // → { ok, text }: uid khác tài khoản đã ghép (xét cả trước và sau khi đọc kho) thì { ok: false }, không trả chữ nào;
                                 // đúng uid thì chỉ điền tên khi deps.openChat(tab) trùng `chat`, còn lại dùng fallback
tin 'shortcut-report' { … }      // số đếm cho Việc 10
phần nền → tab: 'shortcuts-changed'
```

- Ô soạn tin là phần tử đang có con trỏ, là `[contenteditable]` hoặc `textarea`; bỏ qua `input`. Chỉ xét sự kiện `isTrusted` và không `isComposing`.
- Nghe `keydown` ở `window`, pha bắt, đăng ký từ `document_start`. Khi có gợi ý: ↑ ↓ đổi dòng, Enter/Tab chọn, Esc đóng; phím đó bị `preventDefault` + `stopImmediatePropagation`, cả `keypress` và `keyup` đi kèm. Shift+Enter và khi không có gợi ý thì không đụng vào.
- Từ lúc chọn tới lúc xong, **mọi** Enter trong ô bị nuốt. Có chữ điền rồi thì kiểm ngay trước lúc chèn, trong cùng một lượt chạy: vẫn đúng phần tử, vẫn đúng chữ `/mã`, và **bộ đếm chat** chưa đổi từ lúc chọn; khác thì bỏ, không làm gì.
- Bộ đếm chat: `shortcut.js` tự nghe `vni-local-zalo-event` trên `document` và tăng khi gặp `open-chat` hoặc `account`; script giữ `uid` của trang **chỉ** từ sự kiện `account`, tách khỏi `chat`; `ownerUid` không bao giờ đổi `uid`, vì tin giải mã xong muộn còn mang chủ cũ. `open-chat` có `ownerUid` khác `uid` thì `chat` là `null`. Câu trả lời `shortcut-list` của lần hỏi trước lần đổi uid gần nhất bị bỏ. Gặp uid khác thì `chat` về `null`, đóng và xoá danh sách gợi ý đang có rồi hỏi lại. Chưa biết uid thì gõ tắt nghỉ. Sự kiện này tới đồng bộ ngay lúc người dùng bấm, nên không phụ thuộc phần nền; so phần tử và chữ là chưa đủ vì Zalo có thể dùng lại cùng ô cho chat khác. Quá 3 giây không có trả lời thì bỏ và báo.
- Thay chữ: chọn hết nội dung ô rồi `document.execCommand('insertText', false, text)`; `textarea` dùng `setRangeText` + sự kiện `input`. Đọc lại sau hai khung hình bằng `sameText`; bộ đếm chat đã đổi trong lúc chờ thì thôi, không chép; không khớp thì chép `text` vào bộ nhớ tạm và báo "Dán bằng Ctrl+V". Không thử cách khác, không bao giờ phát phím Enter hay bấm nút gửi.
- Danh sách gợi ý nằm trong shadow root đóng, gắn vào `document.documentElement`, đặt phía trên ô bằng `position: fixed`; bấm chuột cũng chọn được mà không làm ô mất con trỏ. Chữ hiện bằng `textContent`.
- Mất ô soạn tin: đang mở chat (`chat` khác `null`) mà 10 giây sau trong trang không có `[contenteditable]` hay `textarea` nào đang hiện thì báo `{ composer: false }` cho phần nền; có lại thì báo `true`. Màn Tin mẫu của bảng bên hiện `state.replyNotice` (chuỗi do `visible` thêm vào, bản CRM không có): "Không thấy ô soạn tin của Zalo. Hãy dùng nút Chép."
- `on: false` khi tắt trong Cài đặt, chưa Bắt đầu, sai tài khoản, hoặc `hai-ban`. Tiện ích vừa được cập nhật (`chrome.runtime.id` mất) thì gỡ mọi listener.
- Phần nền không lưu chữ đang gõ; script không gửi chữ đó đi đâu.

**Bước:**

- [ ] Test `shortcut.test.mjs`: `bo go tieng Viet van khop ma`; `chi khi bat dau bang gach cheo` (`'xin /hp'`, `'/hp nhé'` → `null`); `toi da 8 dong`.
- [ ] Test Chromium, trang giả có ô `contenteditable` và ô `textarea`; bộ xử lý Enter của trang gọi máy chủ Zalo giả:
  - `go hp roi Enter` (AC3): ô chứa đúng mẫu nhiều dòng đã điền tên khách; máy chủ nhận 0 lời gọi gửi. Enter **tiếp theo** thì trang gửi bình thường.
  - `o khong nhan chu` (AC4), chạy cho cả hai loại ô: ô `contenteditable` chặn `beforeinput`; ô `textarea` tự trả lại chữ cũ khi có `input` → bộ nhớ tạm có đúng mẫu, có câu "Dán bằng Ctrl+V", 0 lời gọi.
  - `enter lan hai khong lot`: giữ trả lời `shortcut-fill` 500 ms, bấm Enter ba lần → 0 lời gọi.
  - `doi chat trong luc cho`: giữ nguyên phần tử và chữ `/hp`, bấm sang chat B trước khi trả lời về → ô không bị sửa, không có tên khách A.
  - `phan nen con giu chat cu`: phần nền chưa nhận xong `open-chat` của B khi có `shortcut-fill` → dùng chữ thay thế, không có tên khách A.
  - `cung nhom, khac tai khoan`: A và B cùng mở nhóm G, mẫu của A có tiêu đề và nội dung riêng, phần nền còn ở A khi trang đã là B → tiêu đề và nội dung đó không có trong gợi ý, ô soạn tin hay bộ nhớ tạm; cũng vậy khi B chưa mở chat nào, và khi một tin của A giải mã xong sau `account` của B.
  - `mat o soan tin`: gỡ ô khỏi trang giả → màn Tin mẫu báo dùng nút Chép; `/hp` không có tác dụng gì.
  - `khong ro chat nao thi dung chu thay the`; `chat an thi khong lo ten`; `tat trong Cai dat thi Enter nhu thuong`.
- [ ] Viết code. Commit `feat(zalo-local): gõ tắt tin mẫu trong ô chat`.

### Việc 10: Đo trên Zalo thật, tài liệu, chạy cả bộ, đóng gói

**File:** tạo `extensions/zalo-local/{measure.js,README.md}`; sửa `crm-port.js`; test `extensions/zalo-local/test/measure.test.mjs`.

- `measure.js` (MAIN) bọc `JSON.parse` trước `hook.js`, chỉ đếm; nghe `PerformanceObserver('resource')` để biết đường dẫn trang gọi khi người dùng tự thả cảm xúc. Gửi qua sự kiện `vni-local-zalo-measure`; `shortcut.js` chuyển cho phần nền giữ trong `storage.session`. Không gọi Zalo, không đổi giá trị trả về của `JSON.parse`; lỗi trong phần đếm bị nuốt.
- **Chép báo cáo** ở bản này thêm đúng mục `doLuong`:

```js
{ oSoanTin: { the, contenteditable, soLanThay, soLanKhongNhan },              // the: 'div' | 'textarea' | 'khac'
  banBe: { tong, coDob, coSdob, kieuDob: { number, string, khac } },          // coDob: khác 0 và khác rỗng
  tinDen: { tong, coCliMsgId },                                               // tin của người khác
  camXuc: { duongDan: [/^\/api\/[a-z/]{1,40}$/], soLan } }
```

- Phần nền dựng lại từng trường: chỉ số nguyên không âm và chuỗi trong tập đóng. Chat đang mở đã có sẵn ở `bangBen.moChat`.
- `README.md`: cách cài, cập nhật không mất dữ liệu, sao lưu, điều phần 1 chưa có, bảng ba điểm phải đo và cách đọc `doLuong`. Ba điểm ghi **chưa đo** tới khi có báo cáo thật.

**Bước:**

- [ ] Test `measure.test.mjs`: `chi dem khong giu gi` (đưa tên, số, mã, nội dung đánh dấu → chuỗi JSON của báo cáo không chứa dấu nào); `gia tri la bi bo`; `JSON.parse giu nguyen ket qua va loi`.
- [ ] Commit `docs(zalo-local): hướng dẫn cài và phần đo`; ghi lại SHA.
- [ ] Chạy một lượt trên đúng SHA đó; phải sửa gì thì commit rồi chạy lại phần bị ảnh hưởng và cả bộ `extensions/zalo-local/test/`:
  - `node --test extensions/zalo-local/test/` (gồm Chromium), rồi toàn bộ `extensions/zalo/test/` (AC21).
  - `node extensions/zalo/scripts/build-extension.mjs --check`; so `manifest.json` của bản phát hành CRM trước và sau nhánh: giống hệt.
  - Không động tới backend và CrmApp nên không chạy lại hai bộ đó.
- [ ] `node extensions/zalo-local/build.mjs` ra file zip; giải nén và nạp thử vào Chromium sạch.
- [ ] Giao review độc lập trên commit cuối (AGENTS.md mục 3).

## Đối chiếu tiêu chí nghiệm thu

| AC | Việc | AC | Việc |
|---|---|---|---|
| 1, 2, 12, 16 | 4, 6 | 13 (dữ liệu), 20 (đọc) | 8 |
| 3, 4 | 9 | 21 | 1, 2, 3, 10 |
| 10 | 8 | 5, 6, 7, 18, 19 | phần 3 |
| 11 | 3, 4 | 8, 9, 14, 15, 17; phần gửi của 13 và 20 | phần 2 |
