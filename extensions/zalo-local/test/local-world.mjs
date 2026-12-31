// Đồ dùng chung cho test Chromium của bản độc lập: Zalo giả trên 127.0.0.1, không có CRM nào.
import { createWorld, delay } from '../../zalo/test/world.mjs'

export { delay }
export const GROUPS = { 700001: 'Nhóm A', 700002: 'Nhóm B', 700004: 'Nhóm D' }
/** Mặc định đã bấm Bắt đầu và có ba nhóm trong danh sách chat. */
export const local = async (t, { begin = true, prepared = true, groups = GROUPS, setup, ...options } = {}) => {
  const w = await createWorld({ variant: 'local', ...options })
  t.after(w.close)
  w.zalo.groupNames = { ...groups }
  setup?.(w)
  await w.launch()
  if (begin) {
    await w.begin()
    await listed(w, Object.entries(groups).map(([id, name]) => ({ id, name, isGroup: true })))
    await w.touchGroups(Object.keys(groups))
    await w.waitFor(async () => (await w.rows('chats')).filter(chat => chat.selected).length >= Object.keys(groups).length, 'chưa có đủ chat trong kho')
    if (prepared) await ready(w, w.zalo.uid, Object.keys(groups))
  }
  return w
}
/** Coi như màn "Đang chuẩn bị dữ liệu" (vài phút lấy tin cũ) đã xong. */
export const ready = (w, uid, groups = []) => w.run(w.sw, `locked(async () => { const { setup = {} } = await chrome.storage.local.get('setup'), state = await load(); await chrome.storage.local.set({ setup: { ...setup, ${JSON.stringify(uid)}: { status: 'done', groups: ${JSON.stringify(groups)}, startedAt: Date.now(), syncedAt: Date.now() } } }); await save({ history: { ...state.history, uid: ${JSON.stringify(uid)}, status: 'done', reason: 'het-nhom' } }); return 1 })`)
/** Ghi vào danh sách chat Zalo Web giữ trong trình duyệt, để trang tải lại vẫn biết các chat này. */
export const listed = (w, chats, tab = w.zaloTab) => w.run(tab, `new Promise((done, fail) => { const q = indexedDB.open('zdb_' + ${JSON.stringify(w.zalo.uid)}); q.onupgradeneeded = () => q.result.createObjectStore('conversation', { keyPath: 'userId' }); q.onerror = () => fail(q.error); q.onsuccess = () => { const tx = q.result.transaction('conversation', 'readwrite'); for (const x of ${JSON.stringify(chats)}) tx.objectStore('conversation').put({ userId: x.id, isGroup: !!x.isGroup, label: null, pinned: 0, displayName: x.name, avatar: '' }); tx.oncomplete = () => { q.result.close(); done(1) } } })`)
let seq = 0
export const person = (uid, name, text, extra = {}) => ({ msgId: `${Date.now()}${++seq}`, uidFrom: uid, idTo: '0', dName: name, ts: String(Date.now()), msgType: 'webchat', content: text, ...extra })
/** Tin cá nhân tới qua JSON.parse của trang, như tin nhóm của world.mjs. */
export const personal = (w, rows) => w.run(w.zaloTab, `JSON.parse(JSON.stringify({ msgs: ${JSON.stringify(rows)} })); 1`)
/** Có khách từ chat cá nhân, trả về dòng khách trong kho. */
export const meet = async (w, uid, name, text = 'xin chào') => {
  await listed(w, [{ id: uid, name }])
  await personal(w, [person(uid, name, text)])
  await w.waitFor(async () => (await w.rows('messages')).some(row => row.threadId === uid && row.text === text), `chưa có tin của ${uid} trong kho`)
  return (await w.rows('customers')).find(row => row.threadId === uid)
}
/** Người dùng ẩn chat trong Zalo: trang nhận danh sách ẩn mới. */
export const hide = async (w, { groups = [], people = [] }) => {
  w.zalo.hiddenIds = ['1003', ...groups]; w.zalo.hiddenPeople = people
  await w.run(w.zaloTab, `JSON.parse(JSON.stringify({ data: { pin: 'x', threads: ${JSON.stringify([...w.zalo.hiddenIds.map(thread_id => ({ is_group: 1, thread_id })), ...people.map(thread_id => ({ is_group: 0, thread_id }))])} } })); 1`)
}
export const need = async (w, op, extra) => { const r = await w.op(op, extra); if (!r.ok) throw new Error(`${op}: ${r.error}`); return r.data }
/** Bấm chuột thật vào một chat trong danh sách của trang Zalo giả; danh sách phải có từ ba chat đã biết thì tiện ích mới nhận là danh sách. */
export const openChat = async (w, id, tab = w.zaloTab) => {
  const point = await w.run(tab, `(() => {
    let list = document.querySelector('#chat-list')
    if (!list) { list = document.createElement('div'); list.id = 'chat-list'; list.style.cssText = 'position:fixed;top:0;left:0;z-index:9;width:300px'; document.body.append(list) }
    for (const id of ${JSON.stringify([...Object.keys(w.zalo.groupNames), String(id)])}) if (!list.querySelector('[anim-data-id="' + id + '"]')) { const row = document.createElement('div'); row.setAttribute('anim-data-id', id); row.style.cssText = 'width:300px;height:35px;background:#eee'; row.innerHTML = '<div class="conv-item-title__name">Chat ' + id + '</div>'; list.append(row) }
    // Thanh tên chat, như Zalo thật: còn thấy tên thì tiện ích mới coi là chat đó còn mở.
    let title = document.querySelector('#chat-title')
    if (!title) { title = document.createElement('div'); title.id = 'chat-title'; title.style.cssText = 'position:fixed;top:0;left:320px;width:300px;height:40px'; document.body.append(title) }
    title.textContent = 'Chat ${id}'
    const r = list.querySelector('[anim-data-id="${id}"]').getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 }
  })()`)
  for (const type of ['mousePressed', 'mouseReleased']) await w.call('Input.dispatchMouseEvent', { type, ...point, button: 'left', clickCount: 1 }, tab)
}
export const zaloTabId = w => w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs[0].id)')
/** Mở một trang của tiện ích, đợi tới khi `document.body` có chữ. */
export const page = async (w, path) => {
  const session = await w.target(`chrome-extension://${w.extId}/${path}`)
  await w.waitFor(async () => (await text(w, session)).trim().length > 0, `trang ${path} không hiện gì`)
  return session
}
export const text = (w, session) => w.run(session, 'document.body?.innerText || ""').catch(() => '')
export const shows = (w, session, what, message = `chưa hiện "${what}"`) => w.waitFor(async () => (await text(w, session)).includes(what), async () => `${message}; đang hiện: ${(await text(w, session)).slice(0, 400)}`)
export const lacks = (w, session, what, message = `vẫn hiện "${what}"`) => w.waitFor(async () => !(await text(w, session)).includes(what), message)
/** Bấm nút hay liên kết có đúng chữ này. */
export const press = (w, session, label) => w.run(session, `(() => { const b = [...document.querySelectorAll('button, a')].find(x => x.innerText.trim() === ${JSON.stringify(label)}); if (!b) throw new Error('không có nút ${label}'); b.click(); return 1 })()`, true)
/** Chép lại nội dung mọi file trang tải về, và tự đồng ý mọi hộp hỏi. */
export const catchFiles = (w, session) => w.run(session, `(() => { window.__files = []; const make = URL.createObjectURL; URL.createObjectURL = blob => { blob.text().then(x => window.__files.push(x)); return make.call(URL, blob) }; window.confirm = () => true; return 1 })()`)
export const files = async (w, session, count = 1) => { await w.waitFor(async () => await w.run(session, 'window.__files.length') >= count, async () => `chưa có file; đang hiện: ${(await text(w, session)).slice(0, 400)}`, 30000); return JSON.parse(await w.run(session, 'JSON.stringify(window.__files)')) }
/** Đưa một file vào ô chọn file. */
export const choose = (w, session, content, name) => w.run(session, `(() => { const input = document.querySelector('input[type=file]'), box = new DataTransfer(); box.items.add(new File([${JSON.stringify(content)}], ${JSON.stringify(name)})); input.files = box.files; input.dispatchEvent(new Event('change')); return 1 })()`)
/** Mở ô trong bảng bên. */
export const tile = async (w, session, id) => {
  await w.waitFor(async () => await w.run(session, `!!document.querySelector('[data-tile="${id}"]:not(.off)')`), async () => `chưa hiện ô ${id}; đang hiện: ${(await text(w, session)).slice(0, 400)}`)
  await w.run(session, `document.querySelector('[data-tile="${id}"]').click(); 1`)
}
/** Giữ câu trả lời của một loại tin nhắn gửi tới phần nền cho tới khi gọi `window.__release()`. */
export const hold = (w, session, test) => w.run(session, `(() => { const send = chrome.runtime.sendMessage.bind(chrome.runtime); let open; const gate = new Promise(done => { open = done }); window.__held = 0; window.__release = open; chrome.runtime.sendMessage = async m => { const answer = await send(m); if ((${test})(m)) { window.__held++; await gate } return answer }; return 1 })()`)
/** Gọi thẳng cổng CRM trong máy, như phần nền gọi. */
export const api = async (w, method, path, body) => JSON.parse(await w.run(w.sw, `load().then(async state => { const r = await ZaloCrmPort.fetch('https://zalo-local.invalid/api/zalo-personal/' + ${JSON.stringify(path)}, { method: '${method}', headers: { Authorization: 'Bearer ' + state.deviceToken }${body ? `, body: ${JSON.stringify(JSON.stringify(body))}` : ''} }); return JSON.stringify({ status: r.status, ...await r.json() }) })`))
/** Toàn bộ kho, trừ sổ lời gọi vì phần nền có thể đang ghi. */
export const dump = async w => Object.fromEntries(await Promise.all(['accounts', 'chats', 'messages', 'customers', 'tags', 'notes', 'reminders', 'logs', 'replies', 'people', 'blocks', 'guard'].map(async name => [name, await w.rows(name)])))
/** Mọi nơi tiện ích giữ dữ liệu, trừ chính danh sách mã chat ẩn. */
export const everything = async w => {
  const { hiddenIds: _hidden, ...session } = JSON.parse(await w.allSession())
  const old = []
  for (const name of JSON.parse(await w.run(w.popup, `new Promise(done => { const r = indexedDB.open('zalo-crm-inbox'); r.onsuccess = () => { const names = [...r.result.objectStoreNames]; r.result.close(); done(JSON.stringify(names)) } })`))) old.push(await w.idb(name))
  return JSON.stringify([await dump(w), await w.rows('calls'), session, JSON.parse(await w.allStorage()), old])
}
export const putRow = (w, table, row) => w.run(w.popup, `new Promise((done, fail) => { const r = indexedDB.open('vni-zalo-local'); r.onsuccess = () => { const tx = r.result.transaction('${table}', 'readwrite'); tx.objectStore('${table}').put(${JSON.stringify(row)}); tx.oncomplete = () => { r.result.close(); done(1) }; tx.onerror = () => fail(tx.error) } })`)
/** Giữ lần gọi đầu tiên của một hàm trong phần nền; `after` thì giữ kết quả, không thì giữ trước khi chạy; `when` (biểu thức của `args`) chọn lần gọi cần giữ. */
export const holding = async (w, path, name, { after = false, when = 'true' } = {}) => {
  const key = `__hold_${name}_${++seq}` // mỗi lần giữ một bộ đếm: hàm có thể bị bọc hai lớp
  await w.run(w.sw, `(() => { const owner = ${path}, real = owner['${name}']; let open; const gate = new Promise(done => { open = done }); globalThis.${key} = { count: 0, open }; owner['${name}'] = async (...args) => { const first = (${when}) && ${key}.count++ === 0; if (first && !${after}) await gate; const out = await real.apply(owner, args); if (first && ${after}) await gate; return out }; return 1 })()`)
  return { reached: () => w.waitFor(async () => await w.run(w.sw, `${key}.count`) > 0, `phần nền chưa gọi ${name}`), release: () => w.run(w.sw, `${key}.open(); 1`) }
}
/** Xoá dữ liệu rồi bấm Bắt đầu lại. */
export const startOver = async w => {
  await need(w, 'wipe')
  await w.waitFor(async () => !(await w.state()).connected, 'xoá xong mà vẫn đang chạy')
  await w.begin()
  await w.waitFor(async () => (await w.state()).known, 'chưa biết chat ẩn sau khi bắt đầu lại')
  await ready(w, w.zalo.uid, Object.keys(w.zalo.groupNames))
}
