// Đồng bộ, chat ẩn, đổi tài khoản và sổ lời gọi của bản độc lập trong Chromium thật.
import test from 'node:test'
import assert from 'node:assert/strict'
import { api, delay, dump, everything, hide, holding, lacks, listed, local, meet, need, openChat, page, person, personal, putRow, ready, shows, tile, zaloTabId } from './local-world.mjs'
import { makeGroupHistory } from '../../zalo/test/world.mjs'

const groupMsg = (id, text, extra = {}) => ({ msgId: `${Date.now()}${Math.floor(Math.random() * 1000)}`, uidFrom: 'member-1', idTo: id, dName: 'Thành viên', ts: String(Date.now()), msgType: 'webchat', content: text, ...extra })
const push = (w, tab, rows) => w.run(tab, `window.pushGroupMsgs(${JSON.stringify(rows)}); 1`)
const known = w => w.waitFor(async () => (await w.state()).known, 'chưa biết chat ẩn')
const says = async (w, chat, text) => w.waitFor(async () => (await w.rows('messages')).some(row => row.threadId === chat && row.text === text), `kho chưa có "${text}"`)
const switchTo = async (w, uid, name) => { w.zalo.uid = uid; w.zalo.name = name; await w.run(w.zaloTab, `window.pushProfile(${JSON.stringify(uid)}, ${JSON.stringify(name)}); 1`) }
/** Dấu không được còn ở đâu cả; còn thì chỉ ra chỗ. */
const gone = (all, marks) => { for (const mark of marks) assert.ok(!all.includes(mark), `còn ${mark}: …${all.slice(Math.max(0, all.indexOf(mark) - 160), all.indexOf(mark) + 60)}…`) }
const reload = async w => { await w.call('Page.reload', {}, w.zaloTab); await delay(1500) }

test('khong goi mang nao ngoai trang Zalo', { timeout: 120000 }, async t => {
  const w = await local(t, { begin: false }), seen = { ext: [], page: [] }
  const panel = await w.target('about:blank'), before = w.cdp.onmessage
  w.cdp.onmessage = event => { const m = JSON.parse(event.data); if (m.method === 'Network.requestWillBeSent') seen[m.sessionId === w.zaloTab ? 'page' : 'ext'].push(m.params.request.url); before(event) }
  for (const s of [w.sw, w.popup, w.zaloTab, panel]) await w.call('Network.enable', {}, s)
  await w.begin(); await listed(w, [{ id: '700001', name: 'Nhóm A', isGroup: true }]); await w.touchGroups(['700001'])
  await meet(w, '100001', 'Khách Một')
  await w.call('Page.navigate', { url: `chrome-extension://${w.extId}/panel.html` }, panel); await w.call('Page.reload', {}, w.zaloTab); await delay(4000)
  assert.ok(seen.ext.length && seen.page.length, 'không ghi được yêu cầu nào')
  assert.deepEqual(seen.ext.filter(url => !/^(chrome-extension|data|blob):/.test(url)), [])
  assert.deepEqual(seen.page.filter(url => !url.startsWith(`http://127.0.0.1:${w.zalo.port}/`) && !/^(chrome-extension|data|blob):/.test(url)), [])
  assert.equal(w.crm.log.length, 0)
})

test('chat an chi bao mot lan truoc khi tai xong', { timeout: 120000 }, async t => {
  const w = await local(t, { begin: false, setup: w => { w.zalo.hiddenIds = ['1003', '700004']; w.zalo.hiddenPeople = ['100009'] } })
  await push(w, w.zaloTab, [groupMsg('700004', 'KIN-NHOM'), groupMsg('700001', 'thường')]); await personal(w, [person('100009', 'Người Kín', 'KIN-RIENG')])
  await w.begin(); await known(w)
  await push(w, w.zaloTab, [groupMsg('700004', 'KIN-NHOM-2')]); await personal(w, [person('100009', 'Người Kín', 'KIN-RIENG-2')])
  await says(w, '700001', 'thường'); await delay(2500)
  const all = await everything(w)
  gone(all, ['KIN-', 'Người Kín', '100009', '700004', 'Nhóm D'])
})

test('tai lai tab roi an them mot chat', { timeout: 180000 }, async t => {
  const w = await local(t, { prepared: false, setup: w => { for (const id of ['700001', '700002', '700004']) w.zalo.groups[id] = makeGroupHistory(id, 5) } })
  await meet(w, '100001', 'Khách Một', 'tin của một')
  let cloud; w.zalo.holdCloud = new Promise(done => { cloud = done })
  await w.startHistory(); await w.waitFor(async () => { await w.alarmTicks(1); return w.zalo.cloud().length > 0 }, 'chưa xin tin cũ', 60000)
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await w.call('Page.reload', {}, w.zaloTab)
  await w.waitFor(async () => !(await w.state()).known, 'tải lại tab mà màn hình vẫn coi là đã biết')
  const calls = w.zalo.requests.length, blank = await w.state()
  assert.deepEqual([blank.chats?.length || 0, (await w.op('customers.list')).error], [0, 'hidden-unknown'])
  cloud()
  await delay(1000); await push(w, w.zaloTab, [groupMsg('700002', 'KIN-MOI'), groupMsg('700001', 'còn thấy')]); await personal(w, [person('100001', 'Khách Một', 'KIN-RIENG')])
  await w.alarmTicks(3)
  assert.equal(w.zalo.requests.length, calls, 'chưa biết chat ẩn mà vẫn gọi Zalo')
  w.zalo.hiddenIds = ['1003', '700002']; w.zalo.hiddenPeople = ['100001']; release()
  await known(w); await says(w, '700001', 'còn thấy'); await delay(2500)
  const all = await everything(w)
  gone(all.replace(/\bp-\d+-\d+/g, ''), ['KIN-', 'tin của một', 'Khách Một', '100001', '700002', 'Nhóm B', 'lich-su-700002']) // `p-<nhóm>-<giờ>` là mã tin do Zalo giả đặt
  assert.deepEqual((await w.rows('chats')).filter(chat => chat.selected).map(chat => chat.key).sort(), ['group:700001', 'group:700004'])
})

for (const [name, place] of [['truoc khi doc phien ban', 'dau'], ['sau khi lay tap an', 'giua'], ['ngay sau khi ghi', 'cuoi']]) test(`an chat trong luc ghi tin: ${name}`, { timeout: 120000 }, async t => {
  const w = await local(t)
  const hold = place === 'giua' ? await holding(w, 'ZaloLocal', 'hiddenOf', { after: true }) : await holding(w, 'ZaloLocal.db', 'guarded', { after: place === 'cuoi' })
  const sent = api(w, 'POST', 'messages', { messages: [{ type: 'message', messageId: 'dang-ghi', threadId: '700002', isGroup: true, senderId: 'member-1', senderName: 'Thành viên', isSelf: false, sentAt: Date.now(), text: 'KIN', contentKind: 'webchat', attachments: [] }] })
  await hold.reached(); if (place === 'cuoi') await says(w, '700002', 'KIN')
  await hide(w, { groups: ['700002'] })
  await w.waitFor(async () => (await w.rows('guard'))[0].hiddenVersion > 1 && !(await w.rows('chats')).some(chat => chat.key === 'group:700002'), 'chưa dọn chat vừa ẩn')
  await hold.release()
  const { status, data } = await sent
  assert.deepEqual([status, data[0].status], [200, place === 'cuoi' ? 'accepted' : 'invalid'])
  assert.ok(!(await w.rows('messages')).some(row => row.threadId === '700002'))
})

test('danh sach an moi doi luot don dang chay, phan nen chet giua chung', { timeout: 120000 }, async t => {
  const w = await local(t)
  const hold = await holding(w, 'ZaloLocal', 'purgeHidden')
  await w.run(w.sw, 'ZaloCrmPort.wake(deps).catch(() => {}); 1'); await hold.reached()
  await hide(w, { groups: ['700002'] }); await delay(800); await hold.release()
  await w.waitFor(async () => !(await w.rows('chats')).some(chat => chat.key === 'group:700002'), 'lượt dọn cũ thắng danh sách mới')
  await delay(1500) // hết các lượt dọn còn xếp hàng
  const again = await holding(w, 'ZaloLocal', 'purgeHidden', { when: "args[1].has('700004')" })
  await hide(w, { groups: ['700002', '700004'] }); await again.reached()
  assert.equal((await w.rows('guard'))[0].hiding, true)
  assert.equal((await api(w, 'PUT', 'chats', { chats: [] })).status, 503)
  await w.restartWorker()
  await w.waitFor(async () => !(await w.rows('guard'))[0].hiding && !(await w.rows('chats')).some(chat => chat.key === 'group:700004'), 'phần nền nạp lại mà chưa dọn nốt', 30000)
  let last
  await w.waitFor(async () => (last = await w.op('customers.list')).ok, async () => `dọn xong mà trang quản lý vẫn bị khoá: ${JSON.stringify(last)}`)
})

test('an chat cua khach co so, the khong lien he song qua an va bo an', { timeout: 180000 }, async t => {
  const w = await local(t), system = (await need(w, 'tags.list')).find(tag => tag.system)
  const one = await meet(w, '100001', 'Khách Một', 'tin của một'), two = await meet(w, '100002', 'Khách Hai')
  await need(w, 'customers.save', { id: one.id, displayName: '', phone: '0912345678', birthday: null })
  await need(w, 'notes.add', { customerId: one.id, body: 'Ghi chú tôi viết' })
  for (const { id } of [one, two]) await need(w, 'customers.tag', { id, tagId: system.id, on: true })
  await hide(w, { people: ['100001', '100002'] })
  await w.waitFor(async () => (await w.rows('customers')).length === 1, 'chưa dọn khách vừa ẩn')
  const detail = await need(w, 'customers.get', { id: one.id })
  assert.deepEqual([detail.name, detail.phoneE164, detail.notes.map(note => note.body), detail.tags.map(tag => tag.id)], ['+84912345678', '+84912345678', ['Ghi chú tôi viết'], [system.id]])
  assert.equal((await w.rows('logs')).length, 0)
  const { blocks, ...rest } = await dump(w), all = JSON.stringify([rest, await need(w, 'customers.export', { page: 1 })])
  gone(all, ['Khách Một', 'Khách Hai', 'tin của một', '100001', '100002'])
  assert.equal(blocks.length, 2)
  await hide(w, {}); await delay(800)
  const back = await meet(w, '100002', 'Khách Hai', 'chào lại')
  assert.deepEqual(back.tagIds, [system.id])
})

test('doi tai khoan khong tron', { timeout: 240000 }, async t => {
  const w = await local(t), mine = w.zalo.uid, mineName = w.zalo.name
  await meet(w, '100001', 'Khách Một'); await need(w, 'tags.save', { name: 'Thẻ của A', color: '#2867AC' })
  const panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`), manage = await page(w, 'manage.html')
  await openChat(w, '100001'); await tile(w, panel, 'tags'); await shows(w, manage, 'Khách Một')
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await switchTo(w, 'tai-khoan-b', 'Tài khoản B')
  for (const s of [panel, manage]) for (const mark of ['Khách Một', 'Thẻ của A', 'Nhóm A']) await lacks(w, s, mark)
  assert.equal((await w.op('customers.list')).error, 'need-start')
  release(); await reload(w)
  // Tab cũ của A vẫn phát tin và tên sau khi B được báo: không thứ gì vào kho của B.
  await w.begin('Tài khoản B'); await known(w)
  await delay(1500)
  const rowsOf = async uid => JSON.stringify(Object.values(await dump(w)).flat().filter(row => row.uid === uid))
  for (const mark of ['Khách Một', '100001', 'Thẻ của A', 'xin chào']) assert.ok(!(await rowsOf('tai-khoan-b')).includes(mark), mark)
  assert.ok((await rowsOf(mine)).includes('Khách Một'))
  // Lệnh Ngắt bấm lúc màn hình còn hiện A: B vẫn chạy.
  await w.sendMessage({ type: 'disconnect', uid: mine }); assert.equal((await w.state()).connected, true)
  // Quay lại A thì tự vào, không phải bấm Bắt đầu; nhưng A vừa bị ngắt nên phải bấm.
  await switchTo(w, mine, mineName); await reload(w)
  await w.begin(mineName); await known(w)
  await shows(w, manage, 'Khách Một')
  // Lần này B đang bật: chuyển qua lại thì tự vào.
  await switchTo(w, 'tai-khoan-b', 'Tài khoản B'); await reload(w)
  await w.waitFor(async () => { const s = await w.state(); return s.connected && s.account === 'tai-khoan-b' }, 'B không tự vào lại')
  await lacks(w, manage, 'Khách Một')
})

test('dang ghep cho A thi doi sang B', { timeout: 120000 }, async t => {
  const w = await local(t, { begin: false })
  const hold = await holding(w, 'ZaloCrmPort', 'fetch')
  await w.waitFor(async () => (await w.state()).account === w.zalo.uid, 'chưa nhận tài khoản A')
  w.run(w.popup, "document.querySelector('#start').click(); 1", true)
  await hold.reached(); await switchTo(w, 'tai-khoan-b', 'Tài khoản B')
  await w.waitFor(async () => (await w.store('observed'))?.uid === 'tai-khoan-b', 'chưa nhận tài khoản B')
  await hold.release(); await delay(2500)
  assert.equal((await w.state()).connected, false)
  assert.ok(!(await w.rows('accounts')).some(row => row.uid === 'tai-khoan-b'))
})

test('doi sang tai khoan cu ngay sau khi mo lai Chrome', { timeout: 240000 }, async t => {
  const w = await local(t), mine = w.zalo.uid, mineName = w.zalo.name
  const { id } = await meet(w, '100001', 'Khách Một'); await need(w, 'notes.add', { customerId: id, body: 'Ghi chú cũ' })
  const before = (await w.rows('chats')).filter(chat => chat.uid === mine).sort((a, b) => a.key < b.key ? -1 : 1)
  await switchTo(w, 'tai-khoan-b', 'Tài khoản B'); await reload(w); await w.begin('Tài khoản B'); await known(w)
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  w.zalo.uid = mine; w.zalo.name = mineName; w.zalo.hiddenIds = ['1003', '700004']
  await w.restartBrowser()
  await w.waitFor(async () => { const s = await w.state(); return s.connected && s.account === mine }, 'A không tự vào lại')
  release(); await known(w); await delay(2500)
  const after = (await w.rows('chats')).filter(chat => chat.uid === mine).sort((a, b) => a.key < b.key ? -1 : 1)
  assert.deepEqual(after, before.filter(chat => chat.key !== 'group:700004'))
  assert.deepEqual((await need(w, 'customers.get', { id })).notes.map(note => note.body), ['Ghi chú cũ'])
})

test('xoa du lieu giu so loi goi', { timeout: 240000 }, async t => {
  const w = await local(t), { uid } = w.zalo
  await meet(w, '100001', 'Khách Một', 'TRUOC-XOA')
  const call = { uid, kind: 'contact-list', grantedAt: Date.now() - 120000, notAfter: Date.now() - 110000, outcome: 'done', errorCode: null }
  for (let i = 0; i < 5; i++) await putRow(w, 'calls', { ...call, nonce: `cu-${i}` })
  await putRow(w, 'guard', { ...(await w.rows('guard'))[0], haltReason: 'loi-zalo-1', haltSeq: 4 })
  // Phần nền chết ngay sau khi ghi cờ xoá: lần nạp sau xoá nốt.
  const hold = await holding(w, 'ZaloLocal', 'wipe')
  const { session, account } = await w.state()
  w.run(w.popup, `chrome.runtime.sendMessage(${JSON.stringify({ type: 'local', op: 'wipe', session, uid: account })}).catch(() => {}); 1`)
  await hold.reached(); await w.restartWorker()
  await w.waitFor(async () => !(await w.rows('accounts')).length, 'chưa xoá nốt', 30000)
  const empty = async () => { for (const [name, rows] of Object.entries(await dump(w))) if (name !== 'guard') assert.deepEqual(rows, [], name) }
  await empty()
  assert.equal((await w.rows('calls')).filter(row => row.nonce.startsWith('cu-')).length, 5)
  const [guard] = await w.rows('guard'); assert.deepEqual([guard.haltReason, guard.haltSeq, guard.wiping], ['loi-zalo-1', 4, false])
  // Chưa bấm Bắt đầu thì không giữ gì, kể cả khi trang tải lại và danh sách ẩn tới sau.
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await reload(w); await push(w, w.zaloTab, [groupMsg('700001', 'SAU-XOA')]); await personal(w, [person('100001', 'Khách Một', 'SAU-XOA')]); await delay(500); release(); await delay(1500)
  await push(w, w.zaloTab, [groupMsg('700001', 'SAU-XOA-2')]); await delay(1500)
  await empty()
  const all = await everything(w)
  gone(all, ['TRUOC-XOA', 'SAU-XOA', 'Khách Một', '100001', 'Nhóm A'])
  await w.begin(); await known(w); await says(w, '700001', 'SAU-XOA-2')
  assert.equal((await api(w, 'POST', 'active-calls', { kind: 'contact-list', nonce: 'thu' })).data.reason, 'dung-an-toan')
  await api(w, 'POST', 'active-calls/halt/clear', { haltSeq: 4 })
  // Vừa bắt đầu lại, tiện ích có thể đã tự xin một lượt; qua khoảng cách 15 giây thì luật mỗi ngày mới lên tiếng.
  let turn = 0
  await w.waitFor(async () => (await api(w, 'POST', 'active-calls', { kind: 'contact-list', nonce: `thu-2-${turn++}` })).data.reason === 'het-han-ngay', 'xoá dữ liệu mà hạn mức trong ngày tính lại', 60000)
  assert.ok((await w.rows('calls')).filter(row => row.kind === 'contact-list').length === 5)
})

test('danh sach ban be toi muon, thu hoi truoc tin goc', { timeout: 120000 }, async t => {
  const w = await local(t), { uid } = w.zalo, now = Date.now()
  const call = (nonce, at) => putRow(w, 'calls', { uid, nonce, kind: 'contact-list', grantedAt: at, notAfter: at + 10000, outcome: 'done', errorCode: null })
  await putRow(w, 'accounts', { ...(await w.rows('accounts'))[0], startedAt: now - 600000, lastListAt: 0 })
  await call('cu', now - 300000); await call('moi', now - 200000)
  const send = (nonce, ...people) => api(w, 'PUT', 'people/friends', { nonce, version: 1, people: people.map(id => ({ id, name: `Bạn ${id}`, avatar: '' })) })
  const names = async () => (await w.rows('people')).map(row => row.id).sort()
  assert.equal((await send('moi', '200001', '200002')).status, 200); assert.deepEqual(await names(), ['200001', '200002'])
  assert.equal((await send('moi', '200001', '200002')).status, 200); assert.deepEqual(await names(), ['200001', '200002'])
  assert.equal((await send('cu', '200003')).status, 200); assert.deepEqual(await names(), ['200001', '200002'])
  assert.equal((await send('la', '200003')).status, 410)
  const base = { messageId: 'tin-goc', threadId: '700001', isGroup: true, senderId: 'member-1', senderName: 'Thành viên', isSelf: false, sentAt: now, contentKind: 'webchat', attachments: [] }
  const post = message => api(w, 'POST', 'messages', { messages: [message] }).then(out => out.data[0])
  assert.deepEqual(await post({ ...base, type: 'recall', text: '' }), { messageId: 'tin-goc', type: 'recall', status: 'accepted' })
  assert.deepEqual(await post({ ...base, type: 'message', text: 'đã rút lại' }), { messageId: 'tin-goc', type: 'message', status: 'duplicate' })
  const row = (await w.rows('messages')).find(x => x.messageId === 'tin-goc')
  assert.deepEqual([row.text, row.recalled], ['', true])
})

test('so loi goi: xin cung luc, ghi dia cham, bao cao muon', { timeout: 180000 }, async t => {
  const w = await local(t, { prepared: false, setup: w => { w.zalo.groups['700001'] = makeGroupHistory('700001', 5) } }), { uid } = w.zalo
  const slow = await w.run(w.sw, `(() => { const real = ZaloLocal.as; globalThis.__slow = 0; ZaloLocal.as = async (account, stores, mode, fn) => { const out = await real(account, stores, mode, fn); if (out?.notAfter && globalThis.__slow++ === 0) await new Promise(done => setTimeout(done, 9500)); return out }; return 1 })()`)
  assert.equal(slow, 1)
  await w.startHistory()
  await w.waitFor(async () => { await w.alarmTicks(1); return (await w.rows('calls')).some(row => row.outcome === 'not-sent') }, 'lượt ghi chậm không được chốt', 60000)
  assert.equal(w.zalo.cloud().length, 0)
  assert.equal((await w.rows('guard'))[0].haltReason, null)
  // Dọn đường rồi xin hai lượt cùng lúc.
  await ready(w, uid); await delay(1500)
  await w.run(w.popup, `new Promise(done => { const r = indexedDB.open('vni-zalo-local'); r.onsuccess = () => { const tx = r.result.transaction('calls', 'readwrite'); tx.objectStore('calls').clear(); tx.oncomplete = () => { r.result.close(); done(1) } } })`)
  const both = await Promise.all(['m', 'h'].map(nonce => api(w, 'POST', 'active-calls', { kind: 'group-history', nonce })))
  assert.deepEqual(both.map(out => out.status).sort(), [200, 409])
  assert.equal(both.find(out => out.status === 409).data.reason, 'dang-co-luot')
  // Kết quả tới sau khi lượt đã bị chốt không rõ: không kẹt trong hàng chờ.
  const won = (await w.rows('calls'))[0]
  await putRow(w, 'calls', { ...won, outcome: 'unknown' })
  await w.run(w.sw, `locked(async () => { const state = await load(); await save({ pendingReports: [{ link: await linkOf(state), nonce: ${JSON.stringify(won.nonce)}, outcome: 'done' }] }); return 1 })`)
  await w.waitFor(async () => { await w.alarmTicks(1); return !(await w.store('pendingReports'))?.length }, 'báo cáo kẹt trong hàng chờ', 30000)
})

test('hai ban cung bat', { timeout: 240000 }, async t => {
  const w = await local(t, { variant: 'both', begin: false, popupPage: 'popup.html', setup: w => { w.crm.send.on = true } })
  const mine = () => w.zalo.requests.filter(row => (row.search || '').includes('ban=local')).length
  await w.pair(); await w.touchGroups(['700001'])
  await w.waitFor(async () => w.crm.channel(w.zalo.uid).chats.length > 0, 'bản CRM không nhận chat', 30000)
  const start = await w.target(`chrome-extension://${w.localId}/panel.html`)
  await shows(w, start, 'Đang bật cả bản CRM và bản độc lập')
  await w.waitFor(() => w.crm.send.polls.length > 0, 'bản CRM chưa hỏi việc gửi', 30000)
  await delay(10000)
  const attempt = w.crm.press({ threadId: '700001', isGroup: true, text: 'gửi thử' })
  await w.waitFor(() => attempt.status === 'sent', () => `bản CRM không gửi được: ${attempt.status}`, 30000)
  await reload(w); await shows(w, start, 'Đang bật cả bản CRM và bản độc lập'); await delay(3000)
  assert.equal(mine(), 0)
})
