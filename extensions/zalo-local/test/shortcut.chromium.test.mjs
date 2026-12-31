// Gõ tắt tin mẫu trong ô chat của trang Zalo giả, bằng phím và chuột thật của Chromium.
import test from 'node:test'
import assert from 'node:assert/strict'
import { delay, hide, holding, lacks, local, meet, need, openChat, page, shows, tile, zaloTabId } from './local-world.mjs'

const TEXT = 'Chào {ten_khach},\nHọc phí là 5 triệu.\n\nCảm ơn', filled = name => TEXT.replace('{ten_khach}', name)
const KEYS = { Enter: 13, Tab: 9, Escape: 27, ArrowDown: 40, ArrowUp: 38 }
const press = async (w, key, { repeat = false, up = true, modifiers = 0 } = {}) => {
  const base = { key, code: key, windowsVirtualKeyCode: KEYS[key], modifiers }
  await w.call('Input.dispatchKeyEvent', { type: 'keyDown', ...base, autoRepeat: repeat, ...(key === 'Enter' ? { text: '\r' } : {}) }, w.zaloTab)
  if (up) await w.call('Input.dispatchKeyEvent', { type: 'keyUp', ...base }, w.zaloTab)
}
/** Hai loại ô soạn tin, và bộ xử lý Enter của trang: gọi máy chủ Zalo giả một lần cho mỗi Enter lọt tới. */
const boxes = w => w.run(w.zaloTab, `(() => {
  const make = (tag, id, bottom) => { const el = document.createElement(tag); el.id = id; el.style.cssText = 'position:fixed;left:400px;width:350px;height:60px;border:1px solid;bottom:' + bottom + 'px'; document.body.append(el); return el }
  make('div', 'rich', 100).contentEditable = 'true'; make('textarea', 'area', 10)
  window.__sent = 0; window.__leaked = []
  for (const type of ['keydown', 'keypress', 'keyup']) window.addEventListener(type, e => { window.__leaked.push(type + ':' + e.key); if (type === 'keydown' && e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); window.__sent++; fetch('/api/other/path') } }, true)
  return 1
})()`)
const focus = (w, id) => w.run(w.zaloTab, `document.querySelector('#${id}').focus(); 1`)
/** Chữ trong ô; ô `div` đọc theo từng dòng Chromium đã dựng, vì innerText nhân đôi dòng trống. */
const content = (w, id) => w.run(w.zaloTab, `(el => el.tagName === 'TEXTAREA' ? el.value : [...el.childNodes].map(node => node.textContent).join('\\n').replaceAll('\\u00a0', ' '))(document.querySelector('#${id}'))`)
const type = async (w, id, text) => {
  await w.run(w.zaloTab, `(el => { if (el.tagName === 'TEXTAREA') el.value = ''; else el.textContent = '' })(document.querySelector('#${id}')); window.__leaked.length = 0; 1`)
  await focus(w, id)
  for (const char of text) await w.call('Input.insertText', { text: char }, w.zaloTab)
}
const sent = async w => { await delay(300); assert.equal(await w.run(w.zaloTab, 'window.__sent'), w.zalo.requests.filter(row => row.kind === 'redirect-target').length); return w.run(w.zaloTab, 'window.__sent') }
/** Danh sách gợi ý nằm trong shadow root đóng: chỉ đọc được bằng công cụ của trình duyệt. */
const rows = async w => {
  const { root } = (await w.call('DOM.getDocument', { depth: -1, pierce: true }, w.zaloTab)).result, out = []
  const words = node => node.nodeName === '#text' ? node.nodeValue : (node.children || []).map(words).join(' ')
  const visit = (node, inside) => {
    if (inside && node.attributes?.includes('role')) { const role = node.attributes[node.attributes.indexOf('role') + 1]; if (role !== 'listbox') out.push({ id: node.nodeId, text: words(node), on: (node.attributes[node.attributes.indexOf('class') + 1] || '').includes(' on') }) }
    for (const child of node.children || []) visit(child, inside)
    for (const child of node.shadowRoots || []) if (child.shadowRootType === 'closed') visit(child, true)
  }
  visit(root, false)
  return out
}
const offers = (w, what) => w.waitFor(async () => (await rows(w)).some(row => row.text.includes(what)), async () => `chưa hiện "${what}"; đang hiện ${JSON.stringify(await rows(w))}`)
const quiet = async (w, message) => { await delay(1200); assert.deepEqual(await rows(w), [], message) }
const holds = (w, id, text) => w.waitFor(async () => (await content(w, id)).trimEnd() === text, async () => `ô ${id} đang là ${JSON.stringify(await content(w, id))}`)
const pasted = async w => {
  await w.run(w.zaloTab, `(() => { const el = document.createElement('textarea'); el.id = 'paste'; document.body.append(el); el.focus(); return 1 })()`)
  await w.call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'v', code: 'KeyV', windowsVirtualKeyCode: 86, modifiers: 2, commands: ['paste'] }, w.zaloTab)
  await delay(200)
  return w.run(w.zaloTab, `(() => { const el = document.querySelector('#paste'), text = el.value; el.remove(); return text })()`)
}
const start = async (t, { chat = '100001' } = {}) => {
  const w = await local(t)
  await meet(w, '100001', 'Khách Một'); await meet(w, '100002', 'Khách Hai')
  await need(w, 'replies.save', { title: 'Học phí', content: TEXT, fallback: 'anh/chị', shortcut: 'hp' })
  await need(w, 'replies.save', { title: 'Học bổng', content: 'Có học bổng.', fallback: '', shortcut: 'hb' })
  await boxes(w); await w.call('Page.bringToFront', {}, w.zaloTab)
  if (chat) await openChat(w, chat)
  await delay(500)
  return w
}
const holdFill = w => holding(w, 'ZaloCrmPort', 'tab', { when: "args[0].type === 'shortcut-fill'" })

test('go hp roi Enter', { timeout: 120000 }, async t => {
  const w = await start(t)
  let count = 0
  for (const id of ['rich', 'area']) {
    await type(w, id, '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter')
    await holds(w, id, filled('Khách Một')); assert.equal(await sent(w), count, 'phím chọn mẫu lọt xuống trang')
    assert.deepEqual(await w.run(w.zaloTab, `window.__leaked.filter(x => x.endsWith('Enter'))`), [])
    await delay(700); await press(w, 'Enter'); assert.equal(await sent(w), ++count, 'Enter tiếp theo phải là của trang')
  }
})

test('mui ten, Esc, Tab, chuot, giu phim', { timeout: 120000 }, async t => {
  const w = await start(t), on = async () => (await rows(w)).find(row => row.on)?.text
  await type(w, 'rich', '/'); await offers(w, 'Học phí'); assert.match(await on(), /hb/)
  await press(w, 'ArrowDown'); assert.match(await on(), /hp/); await press(w, 'ArrowDown'); assert.match(await on(), /hb/); await press(w, 'ArrowUp'); assert.match(await on(), /hp/)
  await press(w, 'Tab'); await holds(w, 'rich', filled('Khách Một'))
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Escape'); await quiet(w, 'Esc mà vẫn hiện')
  assert.equal((await content(w, 'rich')).trimEnd(), '/hp'); await press(w, 'Enter'); assert.equal(await sent(w), 1)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter', { modifiers: 8 }); assert.ok((await w.run(w.zaloTab, 'window.__leaked')).includes('keydown:Enter'), 'Shift+Enter là của trang')
  await type(w, 'area', '/hp'); await offers(w, 'Học phí')
  const { model } = (await w.call('DOM.getBoxModel', { nodeId: (await rows(w)).find(row => row.text.includes('Học phí')).id }, w.zaloTab)).result
  for (const kind of ['mousePressed', 'mouseReleased']) await w.call('Input.dispatchMouseEvent', { type: kind, x: model.content[0] + 20, y: model.content[1] + 5, button: 'left', clickCount: 1 }, w.zaloTab)
  await holds(w, 'area', filled('Khách Một')); assert.equal(await w.run(w.zaloTab, 'document.activeElement.id'), 'area')
  // Giữ phím Enter: lần lặp sau khi điền xong vẫn không được gửi tin.
  await type(w, 'area', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter', { up: false }); await holds(w, 'area', filled('Khách Một')); await delay(700)
  for (let i = 0; i < 3; i++) await press(w, 'Enter', { repeat: true, up: false })
  await press(w, 'Enter', { repeat: true }); assert.equal(await sent(w), 1)
  await press(w, 'Enter'); assert.equal(await sent(w), 2)
})

for (const id of ['rich', 'area']) test(`o khong nhan chu: ${id}`, { timeout: 120000 }, async t => {
  const w = await start(t)
  await type(w, id, '/hp'); await offers(w, 'Học phí')
  await w.run(w.zaloTab, `document.querySelector('#${id}').addEventListener('input', e => { if (e.target.id === 'rich') e.target.textContent = '/hp'; else e.target.value = '/hp' }); 1`)
  await press(w, 'Enter'); await offers(w, 'Dán bằng Ctrl+V')
  assert.equal((await content(w, id)).trimEnd(), '/hp'); assert.equal(await sent(w), 0)
  assert.equal(await pasted(w), filled('Khách Một'))
})

test('go tiep ngay sau khi dien thi khong bao nham', { timeout: 120000 }, async t => {
  const w = await start(t)
  await type(w, 'area', '/hp'); await offers(w, 'Học phí')
  await press(w, 'Enter'); await holds(w, 'area', filled('Khách Một')); await w.call('Input.insertText', { text: ' nhé' }, w.zaloTab)
  await quiet(w, 'báo nhầm là Zalo không nhận chữ'); assert.equal(await content(w, 'area'), `${filled('Khách Một')} nhé`)
  assert.ok(!(await pasted(w)).includes('Khách Một'), 'chép đè bộ nhớ tạm')
})

test('enter lan hai khong lot', { timeout: 120000 }, async t => {
  const w = await start(t), hold = await holdFill(w)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await hold.reached()
  for (let i = 0; i < 3; i++) { await delay(150); await press(w, 'Enter') }
  assert.equal(await sent(w), 0); await hold.release()
  await holds(w, 'rich', filled('Khách Một')); assert.equal(await sent(w), 0)
})

test('phan nen khong tra loi thi thoi, Enter dung lai duoc', { timeout: 120000 }, async t => {
  const w = await start(t), hold = await holdFill(w)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await hold.reached()
  await offers(w, 'Chưa lấy được tin mẫu'); await hold.release(); await delay(800)
  assert.equal((await content(w, 'rich')).trimEnd(), '/hp', 'trả lời muộn mà vẫn điền'); assert.equal(await sent(w), 0)
  await press(w, 'Enter'); assert.equal(await sent(w), 1)
})

test('doi chat trong luc cho', { timeout: 120000 }, async t => {
  const w = await start(t), hold = await holdFill(w)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await hold.reached()
  await openChat(w, '100002'); await focus(w, 'rich'); await hold.release(); await delay(1500)
  assert.equal((await content(w, 'rich')).trimEnd(), '/hp'); assert.deepEqual(await rows(w), []); assert.equal(await sent(w), 0)
  assert.ok(!(await pasted(w)).includes('Khách'))
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await holds(w, 'rich', filled('Khách Hai'))
})

test('phan nen con giu chat cu', { timeout: 120000 }, async t => {
  const w = await start(t)
  await w.run(w.sw, `deps.openChat = async () => ({ threadId: '100001', isGroup: false, name: 'Khách Một', seq: 1 }); 1`)
  await openChat(w, '100002'); await delay(500)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await holds(w, 'rich', filled('anh/chị'))
})

test('cung nhom, khac tai khoan', { timeout: 120000 }, async t => {
  const w = await start(t, { chat: '700001' }), mine = w.zalo.uid
  await need(w, 'replies.save', { title: 'MAU-RIENG', content: 'NOI-DUNG-RIENG', fallback: '', shortcut: 'rieng' })
  await type(w, 'rich', '/rieng'); await offers(w, 'MAU-RIENG')
  // Phần nền còn ở A: mọi lần đọc trạng thái của cổng vẫn trả A.
  await w.run(w.sw, `load().then(state => { const kept = structuredClone(state); deps.load = async () => kept; return 1 })`)
  await w.run(w.zaloTab, `window.pushProfile('tai-khoan-b', 'Tài khoản B'); 1`)
  const nothing = async when => {
    await type(w, 'rich', '/rieng'); await quiet(w, when); await press(w, 'Enter'); await delay(500)
    assert.equal((await content(w, 'rich')).trimEnd(), '/rieng', when); assert.ok(!/RIENG/.test(await pasted(w)), when)
  }
  await nothing('B chưa mở chat nào')
  const event = detail => w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('vni-local-zalo-event', { detail: ${JSON.stringify(JSON.stringify(detail))} })); 1`)
  await event({ kind: 'open-chat', ownerUid: 'tai-khoan-b', chat: { threadId: '700001', isGroup: true } }); await nothing('B mở đúng nhóm của A')
  await event({ kind: 'open-chat', ownerUid: mine, chat: { threadId: '700001', isGroup: true } }); await nothing('tin của A giải mã xong sau khi đã sang B')
})

test('mat o soan tin', { timeout: 120000 }, async t => {
  const w = await start(t), notice = 'Không thấy ô soạn tin của Zalo. Hãy dùng nút Chép.'
  const panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await tile(w, panel, 'replies'); await shows(w, panel, 'Học phí là 5 triệu'); await lacks(w, panel, notice)
  await w.call('Page.bringToFront', {}, w.zaloTab)
  await w.run(w.zaloTab, `for (const el of document.querySelectorAll('#rich, #area')) el.remove(); 1`)
  await w.waitFor(async () => (await w.state()).replyNotice === notice, async () => `mất ô soạn tin mà không báo: ${await w.run(w.sw, `chrome.storage.session.get(['shortcutTabs','openChats']).then(x => JSON.stringify(x))`)} ${await w.run(w.zaloTab, 'document.visibilityState')}`, 30000); await shows(w, panel, notice)
  await quiet(w); await boxes(w)
  await w.waitFor(async () => !(await w.state()).replyNotice, 'có lại ô soạn tin mà vẫn báo', 20000); await lacks(w, panel, notice)
})

test('khong ro chat nao, chat nhom, chat vua an', { timeout: 120000 }, async t => {
  const w = await start(t, { chat: null }), fill = async (name, why) => { await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await w.waitFor(async () => (await content(w, 'rich')).trimEnd() === filled(name), async () => `${why}: ${await content(w, 'rich')}`) }
  await fill('anh/chị', 'không rõ chat'); await openChat(w, '700001'); await fill('anh/chị', 'chat nhóm')
  await openChat(w, '100001'); await delay(500); await fill('Khách Một', 'chat cá nhân')
  const hold = await holdFill(w)
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí'); await press(w, 'Enter'); await hold.reached()
  await hide(w, { people: ['100001'] }); await w.waitFor(async () => !(await w.rows('customers')).some(row => row.threadId === '100001'), 'chưa dọn khách vừa ẩn')
  await hold.release(); await delay(1000)
  assert.ok(!(await content(w, 'rich')).includes('Khách Một'), 'chat vừa ẩn mà vẫn lộ tên')
  await fill('anh/chị', 'chat đã ẩn')
})

test('tat trong Cai dat, ngung dung, hai ban', { timeout: 120000 }, async t => {
  const w = await start(t), { senderName } = await need(w, 'settings.get')
  let count = 0
  const plain = async why => { await type(w, 'rich', '/hp'); await quiet(w, why); await press(w, 'Enter'); assert.equal(await sent(w), ++count, why); assert.equal((await content(w, 'rich')).trimEnd(), '/hp', why) }
  await type(w, 'rich', '/hp'); await offers(w, 'Học phí')
  await need(w, 'settings.save', { senderName, shortcutsOn: false }); await plain('đã tắt trong Cài đặt')
  await need(w, 'settings.save', { senderName, shortcutsOn: true }); await delay(500); await type(w, 'rich', '/hp'); await offers(w, 'Học phí')
  await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: '{}' })); 1`); await plain('bản CRM cùng chạy')
})
