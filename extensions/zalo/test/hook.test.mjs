// Chạy hook.js trong một vm với trang giả: kiểm prepare/fire, hạn phát, nhiều tab, chat ẩn, redirect, mã lỗi.
import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import { readFileSync } from 'node:fs'

const read = name => readFileSync(new URL(`../${name}`, import.meta.url), 'utf8')
const KEY = Buffer.from('0123456789abcdef0123456789abcdef').toString('base64')
const NONCE = n => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const pause = (ms = 5) => new Promise(resolve => setTimeout(resolve, ms))
// BroadcastChannel của Node giữ tiến trình sống tới khi đóng; kênh của hook trong vm không bao giờ đóng,
// nên test dùng bản unref() để `node --test` tự thoát sau khi chạy xong. Việc giao tin giữa các kênh không đổi.
const TestBroadcastChannel = class extends BroadcastChannel { constructor(name) { super(name); this.unref() } }

let pageCount = 0
// Mỗi trang giả một kênh riêng, trừ khi `browser` đặt chung (nhiều tab của một trình duyệt).
const makePage = ({ fetchImpl, indexedDB, panelClock = false, noTitle = false, browser = `rieng-${++pageCount}`, Socket } = {}) => {
  const PageChannel = class extends TestBroadcastChannel { constructor(name) { super(browser ? `${name}|${browser}` : name) } }
  const fake = { mono: 100000, wall: 1_800_000_000_000 }
  const doc = new EventTarget()
  const spies = { preventDefault: 0, stopPropagation: 0, dispatchEvent: 0, click: 0, fetch: 0, xhr: 0, websocket: 0, dom: 0 }
  const dispatch = doc.dispatchEvent.bind(doc)
  doc.dispatchEvent = event => { spies.dispatchEvent++; return dispatch(event) }
  let observer
  let title = ''
  let titlePresent = !noTitle
  Object.defineProperty(doc, 'title', { get: () => title, set: value => { spies.dom++; title = value } })
  doc.querySelector = selector => selector === 'title' && titlePresent ? {} : null
  doc.querySelectorAll = () => []
  const timers = new Map(); let timerId = 0
  const later = (fn, ms, ...args) => { if (!panelClock || (ms !== 300 && ms !== 1400 && ms !== 1500)) return setTimeout(fn, ms, ...args); const id = ++timerId; timers.set(id, { fn, at: fake.mono + ms }); return id }
  const cancel = id => { if (!timers.delete(id)) clearTimeout(id) }
  const advance = ms => { const end = fake.mono + ms; while (true) { const next = [...timers.entries()].sort((a, b) => a[1].at - b[1].at)[0]; if (!next || next[1].at > end) break; fake.mono = Math.max(fake.mono, next[1].at); timers.delete(next[0]); next[1].fn() } fake.mono = end }
  const events = []
  const listeners = []
  const keyListeners = []
  const add = doc.addEventListener.bind(doc)
  doc.addEventListener = (type, fn, options) => { if (type === 'click') listeners.push({ fn, options }); else if (type === 'keydown') keyListeners.push({ fn, options }); else add(type, fn, options) }
  doc.addEventListener('crm-zalo-event', e => events.push(JSON.parse(e.detail)))
  const fetches = []
  const FakeDate = class extends Date { static now() { return fake.wall } }
  const sandbox = {
    document: doc, CustomEvent, Event, EventTarget, BroadcastChannel: PageChannel, crypto: globalThis.crypto, URL, URLSearchParams, TextEncoder, TextDecoder, Uint8Array, Blob, FormData, atob, AbortController, Response, DecompressionStream,
    setTimeout: later, clearTimeout: cancel, setInterval: () => 0, AbortController, atob, btoa, ArrayBuffer, Date: FakeDate, console,
    MutationObserver: class { constructor(fn) { observer = fn } observe() {} },
    XMLHttpRequest: class { open() { spies.xhr++ } }, WebSocket: Socket ?? class { constructor() { spies.websocket++ } },
    performance: { now: () => fake.mono, timeOrigin: 1, getEntriesByType: () => [
      { name: 'https://wpa.chat.zalo.me/api/login/getLoginInfo?imei=IMEI-1234&zpw_ver=645&zpw_type=30' },
    ] },
    ...(indexedDB ? { indexedDB } : {}),
    fetch: (url, init) => { spies.fetch++; fetches.push({ url, init }); return fetchImpl ? fetchImpl(url, init) : Promise.reject(new Error('no fetch')) },
  }
  sandbox.globalThis = sandbox
  vm.createContext(sandbox)
  vm.runInContext(read('core.js'), sandbox)
  const core = vm.runInContext('globalThis.ZaloExtensionCore', sandbox)
  vm.runInContext(read('hook.js'), sandbox)
  let n = 0
  const command = body => { const id = `c${++n}`; doc.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ id, ...body }) })); return id }
  const result = async id => { for (let i = 0; i < 200; i++) { const hit = events.find(e => e.kind === 'request-result' && e.id === id); if (hit) return hit; await pause(2) } throw new Error('no result') }
  const run = async body => result(command(body))
  const login = uid => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { uid, zpw_enk: KEY, zpw_service_map_v3: { group_cloud_message: ['https://g.zalo.me/x'], group: ['https://g.zalo.me'], group_poll: ['https://gp.zalo.me'], friend: ['https://f.zalo.me'], profile: ['https://pr.zalo.me'] } } }))})`, sandbox)
  const hide = ids => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { pin: 'p', threads: ids.map(thread_id => ({ thread_id })) } }))})`, sandbox)
  return { fake, events, fetches, command, result, run, login, hide, core, doc, sandbox, spies, advance, addTitle: () => { titlePresent = true; doc.dispatchEvent(new Event('DOMContentLoaded')) }, title: value => { doc.title = value; observer?.() }, click: (target, isTrusted = true) => listeners.forEach(x => x.fn({ target, isTrusted, preventDefault: () => spies.preventDefault++, stopPropagation: () => spies.stopPropagation++ })), keydown: (target, isTrusted = true) => keyListeners.forEach(x => x.fn({ target, isTrusted })), listeners }
}
const prep = (nonce, extra = {}) => ({ kind: 'prepare', task: 'group-history', nonce, uid: 'me', groupId: '123', cursor: null, isOld: 0, ...extra })
const cloud = async (core, groupMsgs, { outer = 0 } = {}) => {
  const l2 = JSON.stringify({ error_code: 0, data: { error: 0, groupMsgs, lastMsgId: '7316203948576204123', hasMore: 1 } })
  return new Response(JSON.stringify({ error_code: outer, data: await core.aesEncode(KEY, l2) }))
}
const rec = (id, now) => ({ msgId: String(id), ts: String(now - 1000), uidFrom: '555', idTo: '123', msgType: 'webchat', content: 'xin chào', dName: 'An' })

test('hook: prepare rồi fire phát đúng một lời gọi GET getrecentv2, redirect error, không lộ khoá/imei trong sự kiện', async () => {
  let core
  const page = makePage({ fetchImpl: () => cloud(core, [rec(1, 1_800_000_000_000), rec(2, 1_800_000_000_000)]) })
  core = page.core
  page.login('me'); page.hide(['999'])
  const prepared = await page.run(prep(NONCE(1)))
  assert.deepEqual([prepared.ok, prepared.phase, prepared.reason], [true, 'truoc-phat', 'san-sang'])
  assert.equal(page.fetches.length, 0, 'prepare không gọi mạng')
  const fired = await page.run({ kind: 'fire', nonce: NONCE(1), ttlMs: 10000 })
  assert.equal(fired.reason, 'da-gui'); assert.equal(fired.phase, 'sau-phat')
  assert.equal(fired.count, 2); assert.equal(fired.messages.length, 2); assert.equal(fired.next, '7316203948576204123'); assert.equal(fired.hasMore, 1)
  assert.equal(page.fetches.length, 1)
  const { url, init } = page.fetches[0]
  assert.match(url, /^https:\/\/g\.zalo\.me\/api\/cm\/getrecentv2\?/)
  assert.equal(init.redirect, 'error'); assert.equal(init.credentials, 'include'); assert.equal(init.method, 'GET')
  const blob = JSON.stringify(page.events)
  assert.ok(!blob.includes(KEY) && !blob.includes('IMEI-1234'), 'khoá phiên và imei không rời trang')
  // dùng một lần: fire lần hai không có bản chuẩn bị
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(1), ttlMs: 10000 })).reason, 'khac-ban-chuan-bi')
  assert.equal(page.fetches.length, 1)
})

test('hook: getoldv2 khi isOld = 1 và con trỏ vào tham số', async () => {
  let core
  const page = makePage({ fetchImpl: () => cloud(core, []) })
  core = page.core
  page.login('me'); page.hide([])
  const prepared = await page.run(prep(NONCE(2), { cursor: '555', isOld: 1 }))
  assert.equal(prepared.reason, 'san-sang')
  const fired = await page.run({ kind: 'fire', nonce: NONCE(2), ttlMs: 10000 })
  assert.equal(fired.reason, 'da-gui')
  assert.match(page.fetches[0].url, /getoldv2/)
})

test('hook: từ chối trước phát, 0 lần fetch', async () => {
  const page = makePage({ fetchImpl: () => Promise.reject(new Error('x')) })
  const expect = async (body, reason) => { const r = await page.run(body); assert.deepEqual([r.ok, r.phase, r.reason], [false, 'truoc-phat', reason], JSON.stringify(body)) }
  await expect(prep(NONCE(3)), 'khac-tai-khoan') // chưa biết UID
  page.login('me')
  await expect(prep(NONCE(3)), 'chua-biet-chat-an')
  page.hide(['g123'])
  await expect(prep(NONCE(3)), 'chat-an')
  page.hide([]) // danh sách mới của cùng UID
  await expect(prep(NONCE(3), { groupId: 'g123' }), 'sai-lenh')
  await expect(prep(NONCE(3), { cursor: 'abc' }), 'sai-lenh')
  await expect(prep(NONCE(3), { isOld: 2 }), 'sai-lenh')
  await expect(prep(NONCE(3), { uid: 'other' }), 'khac-tai-khoan')
  await expect({ kind: 'request-group-names', ids: ['1'] }, 'sai-lenh') // lệnh tên nhóm kiểu 1.3: không nonce
  await expect({ kind: 'fire', nonce: NONCE(3), ttlMs: 10000 }, 'khac-ban-chuan-bi')
  await expect({ kind: 'fire', ttlMs: 10000 }, 'sai-lenh')
  assert.equal(page.fetches.length, 0)
})

test('hook: hạn phát đo trong trang bằng hai đồng hồ; ttl ngoài khoảng bị từ chối', async () => {
  const page = makePage({ fetchImpl: () => Promise.reject(new Error('x')) })
  page.login('me'); page.hide([])
  await page.run(prep(NONCE(4)))
  page.fake.mono += 9001
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(4), ttlMs: 10000 })).reason, 'het-han')
  await page.run(prep(NONCE(5)))
  page.fake.wall -= 5000 // đồng hồ tường chỉnh lùi
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(5), ttlMs: 10000 })).reason, 'het-han')
  page.fake.wall += 5000
  page.fake.mono += 31000
  await page.run(prep(NONCE(6)))
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(6), ttlMs: 20000 })).reason, 'sai-lenh')
  await page.run(prep(NONCE(7)))
  page.fake.wall += 9500 // máy ngủ: đồng hồ tường vượt hạn
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(7), ttlMs: 10000 })).reason, 'het-han')
  assert.equal(page.fetches.length, 0)
})

test('hook: tài liệu thứ hai hiện diện thì nhiều-tab, cả lúc prepare lẫn lúc fire', async () => {
  const page = makePage({ browser: '', fetchImpl: () => Promise.reject(new Error('x')) })
  page.login('me'); page.hide([])
  await page.run(prep(NONCE(8)))
  const other = new BroadcastChannel('crm-zalo-hook-v1')
  other.postMessage({ hello: 'tai-lieu-khac' })
  await pause(30)
  const fired = await page.run({ kind: 'fire', nonce: NONCE(8), ttlMs: 10000 })
  assert.deepEqual([fired.phase, fired.reason], ['truoc-phat', 'nhieu-tab'])
  assert.equal((await page.run(prep(NONCE(9)))).reason, 'nhieu-tab')
  assert.equal(page.fetches.length, 0)
  other.close()
})

test('hook: lỗi sau phát đều có mã rõ, không phát lại', async () => {
  let core
  const cases = [
    [() => cloud(core, [], { outer: 604 }), 'loi-zalo', 604],
    [() => cloud(core, [], { outer: 10002 }), 'da-gui', 10002], // hết tin của riêng nhóm này, không phải lỗi
    [() => Promise.reject(new Error('net')), 'loi-mang'],
    [() => Promise.resolve(new Response('x', { status: 500 })), 'loi-mang'],
    [() => Promise.resolve(new Response('không phải json')), 'loi-giai-ma'],
    [() => Promise.resolve(new Response(JSON.stringify({ error_code: 0, data: 'AAAA' }))), 'loi-giai-ma'],
    [() => cloud(core, [{ msgId: 'x' }]), 'sai-du-lieu'],
  ]
  for (const [impl, reason, errorCode] of cases) {
    const page = makePage({ fetchImpl: impl })
    core = page.core
    page.login('me'); page.hide([])
    await page.run(prep(NONCE(10)))
    const fired = await page.run({ kind: 'fire', nonce: NONCE(10), ttlMs: 10000 })
    assert.deepEqual([fired.phase, fired.reason, fired.errorCode], ['sau-phat', reason, errorCode])
    assert.equal(page.fetches.length, 1)
  }
})

test('hook: hai lời gọi liền nhau bị chặn qua-som theo thời điểm phát thực tế', async () => {
  let core
  const page = makePage({ fetchImpl: () => cloud(core, []) })
  core = page.core
  page.login('me'); page.hide([])
  await page.run(prep(NONCE(11)))
  assert.equal((await page.run({ kind: 'fire', nonce: NONCE(11), ttlMs: 10000 })).reason, 'da-gui')
  page.fake.mono += 14000
  assert.equal((await page.run(prep(NONCE(12)))).reason, 'qua-som')
  page.fake.mono += 2000
  assert.equal((await page.run(prep(NONCE(12)))).reason, 'san-sang')
})

test('hook: tên nhóm đi qua prepare/fire, tên gắn UID đã chụp', async () => {
  let core
  const names = async () => new Response(JSON.stringify({ error_code: 0, data: await core.aesEncode(KEY, JSON.stringify({ error_code: 0, data: { gridInfoMap: { 123: { name: 'Nhóm A' }, 999: { name: 'Lạ' } } } })) }))
  const page = makePage({ fetchImpl: names })
  core = page.core
  page.login('me'); page.hide([])
  assert.equal((await page.run({ kind: 'prepare', task: 'group-names', nonce: NONCE(13), uid: 'me', ids: ['123'] })).reason, 'san-sang')
  const fired = await page.run({ kind: 'fire', nonce: NONCE(13), ttlMs: 10000 })
  assert.deepEqual([fired.reason, fired.count], ['da-gui', 1])
  assert.equal(page.fetches[0].init.method, 'POST'); assert.equal(page.fetches[0].init.redirect, 'error')
  const groups = page.events.filter(e => e.kind === 'groups' && e.groups?.[0]?.name === 'Nhóm A')
  assert.equal(groups.length, 1)
  assert.equal(groups[0].ownerUid, 'me')
  assert.ok(!JSON.stringify(page.events).includes('Lạ'), 'chỉ nhóm đã hỏi')
})

test('hook: phần đo thành viên hỏng thì lệnh hỏi tên nhóm vẫn thành công', async () => {
  let core
  const names = async () => new Response(JSON.stringify({ error_code: 0, data: await core.aesEncode(KEY, JSON.stringify({ error_code: 0, data: { gridInfoMap: { 123: { name: 'Nhóm A' } } } })) }))
  const page = makePage({ fetchImpl: names })
  core = page.core
  core.memberShapes = () => { throw new Error('do-hong') }
  page.login('me'); page.hide([])
  await page.run({ kind: 'prepare', task: 'group-names', nonce: NONCE(13), uid: 'me', ids: ['123'] })
  const fired = await page.run({ kind: 'fire', nonce: NONCE(13), ttlMs: 10000 })
  assert.deepEqual([fired.ok, fired.reason, fired.count, fired.thanhVien], [true, 'da-gui', 1, []])
})

test('hook: danh sách ẩn gắn UID chủ, account phát trước hidden, không phát khi chưa biết chủ', async () => {
  const page = makePage()
  page.hide(['X']) // chưa biết UID
  assert.equal(page.events.filter(e => e.kind === 'hidden').length, 0)
  page.login('A')
  const kinds = page.events.map(e => e.kind).filter(k => k === 'account' || k === 'hidden')
  assert.deepEqual(kinds.slice(-2), ['account', 'hidden'])
  assert.equal(page.events.findLast(e => e.kind === 'hidden').ownerUid, 'A')
  page.login('B') // đổi chủ: danh sách của A bị huỷ
  const before = page.events.length
  page.doc.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ id: 'r', kind: 'replay' }) }))
  assert.equal(page.events.slice(before).filter(e => e.kind === 'hidden').length, 0)
})

test('hook: hồ sơ chính chủ chỉ phát trạng thái số và ảnh, đúng UID đăng nhập, không đi theo tài khoản khác', async () => {
  const page = makePage()
  const me = (uid, profile) => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { profile: { userId: uid, displayName: 'Tên ' + uid, ...profile } } }))})`, page.sandbox)
  const url = 'https://s120-ava-talk.zadn.vn/a.jpg'
  const profiles = () => page.events.filter(e => e.kind === 'profile')
  me('A', { avatar: url, phoneNumber: '0912 345 678' }) // tới trước thông tin đăng nhập: chưa phát
  me('OTHER', { avatar: 'https://s120-ava-talk.zadn.vn/o.jpg', phoneNumber: '' }) // hồ sơ khác trước đăng nhập: không đè hồ sơ của A
  assert.equal(profiles().length, 0)
  page.login('A')
  assert.deepEqual(profiles().map(e => [e.ownerUid, e.avatar.url, e.phone.status, e.phone.observedAt]), [['A', url, 'full', page.fake.wall]])
  me('A', { avatar: url, phoneNumber: '0912 345 678' }) // lặp lại: không phát
  assert.equal(profiles().length, 1)
  page.fake.wall += 1000
  me('A', { phoneNumber: '091****678' }) // chỉ đổi số: ảnh giữ giờ cũ
  assert.deepEqual([profiles().at(-1).phone, profiles().at(-1).avatar.observedAt], [{ status: 'hidden', observedAt: page.fake.wall }, page.fake.wall - 1000])
  me('FRIEND', { avatar: 'https://s120-ava-talk.zadn.vn/f.jpg', phoneNumber: '0987 654 321' }) // hồ sơ người khác: bỏ
  assert.equal(profiles().length, 2)
  page.login('B') // đổi tài khoản: hồ sơ của A bị huỷ, replay không phát lại
  const before = page.events.length
  page.doc.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ id: 'r', kind: 'replay' }) }))
  assert.equal(page.events.slice(before).filter(e => e.kind === 'profile').length, 0)
  page.login('A') // quay lại A: không có gì của A cũ cho tới khi trang đọc lại hồ sơ
  assert.equal(profiles().length, 2)
  me('A', { phoneNumber: '' })
  assert.deepEqual(profiles().at(-1).phone.status, 'missing')
  assert.equal(profiles().at(-1).avatar, undefined)
  // Không sự kiện nào mang chữ số của số điện thoại (dữ liệu giả).
  assert.doesNotMatch(JSON.stringify(page.events), /912|345|678|987|654|321/)
})

// ── Đồng bộ ban đầu (17/12/2026) ──
test('hook: báo cáo dạng gói chỉ có tên trường và số lượng, không mã chat, PIN hay khoá; không có IndexedDB thì khoTrang rỗng', async () => {
  const page = makePage()
  page.login('me'); page.hide(['5550001234567'])
  vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { groupMsgs: [{ msgId: '7316203948576204123', uidFrom: '555', idTo: '1234567890123', ts: '1', content: 'bí mật', dName: 'An' }] } }))})`, page.sandbox)
  const report = await page.run({ kind: 'shape-report' })
  assert.equal(report.ok, true)
  const dang = report.hinhGoi.map(row => `${row.nguon}|${row.dang}`)
  assert.ok(dang.includes('json|{data{pin,threads[{thread_id}]}}'), dang.join('\n'))
  assert.ok(dang.some(d => d.startsWith('json|{data{groupMsgs[{content,dName,idTo,msgId,?,uidFrom}]}}')), dang.join('\n'))
  assert.ok(report.hinhGoi.every(row => Number.isSafeInteger(row.n) && Number.isSafeInteger(row.t) && Number.isSafeInteger(row.max)))
  assert.deepEqual(report.khoTrang, [])
  const text = JSON.stringify(report)
  for (const secret of [KEY, '5550001234567', '1234567890123', '7316203948576204123', 'bí mật', '"p"']) assert.ok(!text.includes(secret), `lộ ${secret}`)
  // Lệnh của phần nền không đi qua lớp đọc JSON.parse: không thành một dạng gói.
  assert.ok(!dang.some(d => d.includes('kind')), 'lệnh của tiện ích bị đếm như gói của trang')
})

test('hook: giữ tin gần nhất trong trang, chỉ phát lại khi lệnh replay có messages:true đúng gen/uid, không phát lại tin của tài khoản trước', async () => {
  const page = makePage()
  page.login('me')
  const parse = value => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, page.sandbox)
  parse({ data: { groupMsgs: [rec(11, 1_800_000_000_000), rec(12, 1_800_000_000_000)] } })
  const messageEvents = () => page.events.filter(e => e.kind === 'messages')
  assert.equal(messageEvents().length, 1)
  await page.run({ kind: 'replay' }).catch(() => {})
  assert.equal(messageEvents().length, 1, 'replay thường không phát lại tin')
  page.command({ kind: 'replay', messages: true, gen: 5, uid: 'me' })
  await pause(20)
  const replayed = messageEvents().slice(1)
  assert.equal(replayed.length, 1)
  assert.deepEqual(replayed[0].messages.map(m => m.messageId), ['11', '12'])
  assert.equal(replayed[0].ownerUid, 'me')
  assert.equal(replayed[0].replayed, true)
  assert.equal(replayed[0].replayGen, 5, 'sự kiện phát lại mang thế hệ')
  // Cùng thế hệ lần nữa, thế hệ cũ hơn, thế hệ sai kiểu, UID khác: không phát.
  for (const body of [{ gen: 5, uid: 'me' }, { gen: 4, uid: 'me' }, { gen: '9', uid: 'me' }, { uid: 'me' }, { gen: 9, uid: 'other' }, { gen: 9 }]) page.command({ kind: 'replay', messages: true, ...body })
  await pause(20)
  assert.equal(messageEvents().length, 2, 'lệnh trùng/cũ/sai UID không được phát lại')
  page.command({ kind: 'replay', messages: true, gen: 6, uid: 'me' })
  await pause(20)
  assert.equal(messageEvents().length, 3, 'thế hệ mới hơn thì phát')
  assert.equal(messageEvents()[2].replayGen, 6)
  // Sang tài khoản khác trên cùng trang: tin của "me" không bao giờ phát lại.
  page.login('other')
  page.command({ kind: 'replay', messages: true, gen: 7, uid: 'other' })
  await pause(20)
  assert.equal(messageEvents().length, 3, 'phát lại tin của tài khoản trước')
})

test('hook: lệnh replay messages:true không gọi announce — không sinh account/hidden/hook-ready mới', async () => {
  const page = makePage()
  page.login('me')
  page.hide(['X'])
  const parse = value => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, page.sandbox)
  parse({ data: { groupMsgs: [rec(1, 1_800_000_000_000)] } })
  const count = kind => page.events.filter(e => e.kind === kind).length
  const before = { account: count('account'), hidden: count('hidden'), ready: count('hook-ready'), profile: count('profile'), groups: count('groups') }
  for (let i = 0; i < 3; i++) page.command({ kind: 'replay', messages: true, gen: 3, uid: 'me' })
  await pause(20)
  assert.equal(page.events.filter(e => e.kind === 'messages' && e.replayed).length, 1, 'đúng 1 lượt phát tin')
  assert.deepEqual({ account: count('account'), hidden: count('hidden'), ready: count('hook-ready'), profile: count('profile'), groups: count('groups') }, before)
  page.command({ kind: 'replay' }) // không messages: announce như cũ
  await pause(20)
  assert.equal(count('account'), before.account + 1)
  assert.equal(count('hook-ready'), before.ready + 1)
})

test('hook: replay giữ đúng thứ tự nhận — 301 lô một tin phát lại đủ 301 tin theo thứ tự (xen kẽ hai nguồn: test Chromium)', async () => {
  const page = makePage()
  page.login('me')
  const parse = value => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, page.sandbox)
  for (let i = 1; i <= 301; i++) parse({ data: { groupMsgs: [rec(i, 1_800_000_000_000)] } })
  const kept = page.events.filter(e => e.kind === 'messages').flatMap(e => e.messages.map(m => m.messageId))
  const start = page.events.filter(e => e.kind === 'messages').length
  page.command({ kind: 'replay', messages: true, gen: 1, uid: 'me' })
  await pause(20)
  const replay = page.events.filter(e => e.kind === 'messages').slice(start)
  assert.deepEqual(replay.flatMap(e => e.messages.map(m => m.messageId)), kept, 'cùng thứ tự đã nhận, không đảo theo nhóm')
  assert.ok(replay.every(e => e.ownerUid === 'me' && e.replayed === true && e.replayGen === 1 && e.messages.length <= 50))
  assert.ok(kept.includes('301'))
})

test('hook: bộ giữ 1000 tin văn bản toàn dấu " — bỏ tin cũ nhất tới khi tổng JSON ≤ 2.000.000, phát lại đúng tập còn giữ theo thứ tự', async () => {
  const page = makePage()
  page.login('me')
  const parse = value => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, page.sandbox)
  for (let i = 1; i <= 1000; i++) parse({ data: { groupMsgs: [{ ...rec(i, 1_800_000_000_000), content: '"'.repeat(1690) }] } })
  const start = page.events.filter(e => e.kind === 'messages').length
  page.command({ kind: 'replay', messages: true, gen: 1, uid: 'me' })
  await pause(50)
  const replay = page.events.filter(e => e.kind === 'messages').slice(start)
  const messages = replay.flatMap(e => e.messages)
  assert.ok(messages.length > 300 && messages.length < 1000, `giữ ${messages.length} tin`)
  assert.ok(messages.reduce((sum, m) => sum + JSON.stringify(m).length, 0) <= 2_000_000)
  assert.deepEqual(messages.map(m => m.messageId), Array.from({ length: messages.length }, (_, i) => String(1000 - messages.length + 1 + i)))
})

// ── Cầu nối (bridge.js) trong vm với chrome giả ──
const makeBridge = (page = null) => {
  const doc = page?.doc ?? new EventTarget()
  doc.dispatchEvent = doc.dispatchEvent.bind(doc)
  const toHook = [] // lệnh cầu nối chuyển cho hook
  doc.addEventListener('crm-zalo-command', e => toHook.push(JSON.parse(e.detail)))
  const listeners = []
  const sandbox = {
    document: doc, CustomEvent, Event, crypto: globalThis.crypto, performance: { timeOrigin: 5 }, setTimeout, clearTimeout, JSON, Promise, Date, Number, Array, Math,
    chrome: { runtime: { id: 'x', sendMessage: async () => ({ ok: true }), onMessage: { addListener: fn => listeners.push(fn) } } },
  }
  sandbox.globalThis = sandbox
  vm.createContext(sandbox)
  vm.runInContext(read('bridge.js'), sandbox)
  const plain = value => JSON.parse(JSON.stringify(value)) // bỏ khác biệt realm của vm
  const ask = message => new Promise(resolve => listeners[0](message, {}, value => resolve(plain(value))))
  const probe = () => ask({ type: 'probe' })
  const ready = () => doc.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'hook-ready' }) }))
  return { doc, toHook, ask, probe, ready, listeners }
}

test('bridge: lệnh replay messages:true chỉ chuyển cho hook khi đúng docId; chuyển gen số nguyên và uid ≤ 64; replay không messages không cần docId', async () => {
  const b = makeBridge()
  const { docId } = await b.probe()
  assert.deepEqual(await b.ask({ type: 'replay', messages: true, gen: 1, uid: 'u', docId }), { ok: false, reason: 'chua-co-hook' })
  b.ready()
  assert.deepEqual(await b.ask({ type: 'replay', messages: true, gen: 1, uid: 'u', docId: 'doc-cu' }), { ok: false, reason: 'sai-tai-lieu' })
  assert.deepEqual(await b.ask({ type: 'replay', messages: true, gen: 1, uid: 'u' }), { ok: false, reason: 'sai-tai-lieu' }, 'thiếu docId cũng từ chối')
  assert.equal(b.toHook.length, 0, 'tài liệu sai: hook không nhận gì')
  assert.deepEqual(await b.ask({ type: 'replay', messages: true, gen: 7, uid: 'u', docId }), { ok: true, docId })
  assert.equal(b.toHook.length, 1)
  assert.deepEqual({ kind: b.toHook[0].kind, messages: b.toHook[0].messages, gen: b.toHook[0].gen, uid: b.toHook[0].uid }, { kind: 'replay', messages: true, gen: 7, uid: 'u' })
  await b.ask({ type: 'replay', messages: true, gen: 1.5, uid: 'x'.repeat(65), docId })
  assert.ok(!('gen' in b.toHook[1]) && !('uid' in b.toHook[1]), 'gen không nguyên và uid dài bị bỏ')
  // lệnh không có messages: không mang docId, chỉ để hook announce
  assert.deepEqual(await b.ask({ type: 'replay' }), { ok: true, docId })
  assert.equal(b.toHook[2].messages, false)
  assert.ok(!('gen' in b.toHook[2]))
})

test('bridge: số đo thành viên chỉ còn sáu trường số và đúng/sai, mã và tên trang kèm theo bị bỏ', async () => {
  const b = makeBridge()
  b.ready()
  const { docId } = await b.probe()
  const pending = b.ask({ type: 'fire', nonce: NONCE(1), expectDocId: docId, ttlMs: 10000 })
  const id = b.toHook.find(c => c.kind === 'fire').id
  const row = { tong: 57, trongMemVer: 2, trongCurrent: 1, conThem: false, khoaXem: true, laQuanTri: null }
  const thanhVien = [{ ...row, groupId: '1002', ten: 'Người Im Lặng' }, { tong: 'Người Im Lặng', khoaXem: '88800022' }, null, ...Array(30).fill(row)]
  b.doc.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'request-result', id, ok: true, phase: 'sau-phat', reason: 'da-gui', count: 1, thanhVien }) }))
  const out = await pending
  const empty = { tong: null, trongMemVer: null, trongCurrent: null, conThem: null, khoaXem: null, laQuanTri: null }
  assert.deepEqual(out.thanhVien.slice(0, 4), [row, empty, empty, row])
  assert.equal(out.thanhVien.length, 20)
  assert.doesNotMatch(JSON.stringify(out), /Người|888000|1002/)
})

test('bridge: mã mới của trang chỉ nhỉnh hơn mốc đã biết, để trang tới sau vẫn thay được', async () => {
  const b = makeBridge() // timeOrigin = 5
  const { docId } = await b.probe()
  assert.deepEqual(await b.ask({ type: 'renew-doc', docId: 'khac', after: 900 }), { ok: false })
  assert.equal((await b.probe()).docOrigin, 5)
  assert.deepEqual(await b.ask({ type: 'renew-doc', docId, after: 900 }), { ok: true })
  const renewed = await b.probe()
  assert.notEqual(renewed.docId, docId)
  assert.equal(renewed.docOrigin, 901)
  assert.deepEqual(await b.ask({ type: 'renew-doc', docId: renewed.docId }), { ok: true })
  assert.equal((await b.probe()).docOrigin, 902, 'thiếu mốc thì vẫn tăng')
})

test('bridge: báo cáo dạng gói quá 150 dòng thì phần bị cắt cộng vào khac', async () => {
  const b = makeBridge()
  b.ready()
  const pending = b.ask({ type: 'shape-report' })
  const id = b.toHook.find(c => c.kind === 'shape-report').id
  const rows = Array.from({ length: 200 }, () => ({ nguon: 'json', dang: '{data}', n: 1, t: 0, max: 0 }))
  b.doc.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang', hinhGoi: rows, khac: 2, khoTrang: [] }) }))
  const out = await pending
  assert.equal(out.hinhGoi.length, 150)
  assert.equal(out.khac, 52)
})

// ── 1.5.3: dạng bản ghi kho IndexedDB và mốc chờ danh sách ẩn ──
/**
 * IndexedDB giả điều khiển được. dbs: { tên: { stores: { kho: { keyPath, indexes: { tênIndex: keyPath }, records: [...] } } } }.
 * `log` ghi mọi lời gọi: opens, upgrades (onupgradeneeded đã gọi), getAll [{ db, store, limit }], modes (chế độ giao dịch), closed (tên DB đã close()), aborts.
 * opts.manual: tên DB → mở thủ công (test tự gọi fire()); opts.abortTx: tên DB → giao dịch bị huỷ giữa chừng.
 */
const fakeIdb = (dbs, opts = {}) => {
  const log = { opens: [], upgrades: [], getAll: [], modes: [], closed: [], aborts: [], blocked: [], dbs }
  const manual = new Map()
  const timer = fn => setTimeout(fn, 1)
  const makeDb = name => {
    const def = dbs[name]
    const db = { objectStoreNames: Object.keys(def.stores), onversionchange: null, close: () => log.closed.push(name) }
    db.transaction = (names, mode) => {
      log.modes.push(mode)
      const tx = { aborted: false, oncomplete: null, onabort: null, onerror: null }
      tx.abort = () => { tx.aborted = true; log.aborts.push(name); timer(() => tx.onabort?.()) }
      tx.objectStore = storeName => {
        const st = def.stores[storeName]
        const request = (fn, result) => { const r = { result: undefined, onsuccess: null }; timer(() => { if (tx.aborted) return; r.result = result; fn?.(r); r.onsuccess?.() }); return r }
        return {
          keyPath: st.keyPath ?? null,
          indexNames: Object.keys(st.indexes || {}),
          index: indexName => ({ keyPath: st.indexes[indexName] }),
          count: () => opts.hangCount?.includes(storeName) ? { result: undefined, onsuccess: null } : request(null, st.records.length),
          getAll: (_query, limit) => { log.getAll.push({ db: name, store: storeName, limit }); return request(null, st.records.slice(0, limit)) },
        }
      }
      timer(() => timer(() => { if (tx.aborted || opts.hangCount) return; if (opts.abortTx === name) { tx.aborted = true; tx.onabort?.() } else tx.oncomplete?.() }))
      return tx
    }
    return db
  }
  const idb = {
    databases: async () => (opts.listed || Object.keys(dbs)).map(name => ({ name, version: 1 })),
    open: name => {
      log.opens.push(name)
      const request = { result: undefined, onsuccess: null, onerror: null, onblocked: null, onupgradeneeded: null, transaction: { abort: () => log.aborts.push(`upgrade:${name}`) } }
      const succeed = () => { if (!dbs[name]) return request.onerror?.(); request.result = makeDb(name); request.onsuccess?.() }
      const fire = () => {
        if (!dbs[name]) { log.upgrades.push(name); request.result = { objectStoreNames: [] }; request.onupgradeneeded?.(); return request.onerror?.() }
        succeed()
      }
      if (opts.manual?.has(name)) { manual.set(name, { request, fire, block: () => { log.blocked.push(name); request.onblocked?.() } }) } else timer(fire)
      return request
    },
  }
  return { idb, log, manual }
}
const bigDb = records => ({ stores: { conversation: { keyPath: 'userId', records }, message: { records }, friend: { records }, group: { records }, cache: { records: [{ secret: 'x' }] } } })
const people = [
  { userId: 'u-0912345678', name: 'Nguyễn Mai Lan', avatar: 'a', msg: 'nội dung bí mật 1', data: { 'Trần Tuấn Anh': 1 } },
  { userId: 'u-0987654321', name: 'Trần Tuấn Anh', avatar: 'b', msg: 'nội dung bí mật 2', data: { item: 5 } },
]
const SECRETS = ['0912345678', '0987654321', 'Mai Lan', 'Tuấn Anh', 'bí mật', 'item', 'Nguyễn']

test('hook: banGhiKho chỉ có tên trường đã xác minh và kiểu; giao dịch readonly, không tạo/ghi DB, không lộ tên/số/nội dung; không lời gọi mạng', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people), other_db: { stores: { message: { records: people } } } })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  const report = await page.run({ kind: 'shape-report' })
  const byKho = Object.fromEntries(report.banGhiKho.map(row => [row.kho, row]))
  assert.deepEqual(Object.keys(byKho).sort(), ['conversation', 'friend', 'group', 'message'])
  // keyPath userId (từ điển) xác minh; name/avatar/msg/data có ở 2 mẫu, mỗi mẫu ≥3 khoá từ điển (userId, name, avatar, data) → xác minh theo (b); msg không thuộc từ điển → `?`
  // Gộp theo (kho, dạng): hai bản ghi cùng dạng → n = 2 mỗi kho (kho `conversation` có cả keyPath)
  assert.equal(byKho.conversation.dang, '{avatar,data{},msg,name,userId}')
  assert.equal(byKho.conversation.n, 2)
  assert.ok(report.banGhiKho.every(row => core_ok(page.core, row)))
  assert.ok(idb.log.modes.length > 0 && idb.log.modes.every(mode => mode === 'readonly'))
  assert.deepEqual(idb.log.upgrades, [])
  assert.ok(idb.log.getAll.every(call => call.limit <= 5 && call.db === 'zdb_1234567890'), 'chỉ DB zdb_# và ≤5 bản ghi/kho')
  assert.deepEqual([...new Set(idb.log.getAll.map(call => call.store))].sort(), ['conversation', 'friend', 'group', 'message'], 'kho `cache` không bị đọc')
  assert.equal(page.fetches.length, 0)
  assert.equal(idb.log.dbs.zdb_1234567890.stores.conversation.records.length, 2, 'bản ghi không đổi')
  assert.deepEqual(report.khoTrang.map(db => db.name), ['zdb_#', '?'], 'đếm dòng như cũ')
  assert.ok([...new Set(idb.log.closed)].length >= 1 && idb.log.closed.length === idb.log.opens.length, 'mọi kết nối đều đóng')
  const text = JSON.stringify([report, page.events])
  for (const secret of SECRETS) assert.ok(!text.includes(secret), `lộ ${secret}`)
})
const core_ok = (core, row) => core.validRecordShape(row.dang) && Number.isSafeInteger(row.n) && Object.keys(row).sort().join() === 'dang,kho,n'

test('hook: kho friend có mẫu {item:1} → map, báo cáo không có "item"; khoá lạ có ở một mẫu → `?`; tên index lạ không ra', async () => {
  const idb = fakeIdb({ zdb_1234567890: { stores: {
    friend: { records: [{ item: 1 }] },
    group: { indexes: { chiMucLa: 'khongCoTrongTuDien', byName: 'name' }, records: [{ uid: 1, name: 'x', avatar: 'y', item: 1 }, { uid: 2, name: 'z', avatar: 'w', zalo: 2 }] },
    message: { records: [{ data: { item: 1 } }] },
  } } })
  const page = makePage({ indexedDB: idb.idb })
  const report = await page.run({ kind: 'shape-report' })
  assert.deepEqual(report.banGhiKho, [{ kho: 'friend', dang: 'map', n: 1 }, { kho: 'group', dang: '{avatar,name,uid,?}', n: 2 }, { kho: 'message', dang: 'map', n: 1 }].sort((a, b) => 0) && report.banGhiKho)
  const dang = Object.fromEntries(report.banGhiKho.map(row => [row.kho, row.dang]))
  assert.equal(dang.friend, 'map'); assert.equal(dang.message, 'map'); assert.equal(dang.group, '{avatar,name,uid,?}')
  const text = JSON.stringify(report)
  for (const word of ['item', 'zalo"', 'chiMucLa', 'khongCoTrongTuDien', 'byName']) assert.ok(!text.includes(word), `lộ ${word}`)
})

test('hook: ngân sách 40 bản ghi cả lượt, mỗi kho ≤5; DB ngoài zdb_# không bị getAll', async () => {
  const many = Array.from({ length: 10 }, (_, i) => ({ userId: `u${i}`, name: 'n', avatar: 'a' }))
  const idb = fakeIdb({ zdb_1111111: bigDb(many), zdb_2222222: bigDb(many), zdb_3333333: bigDb(many), zdb_4444444: bigDb(many) })
  const page = makePage({ indexedDB: idb.idb })
  const report = await page.run({ kind: 'shape-report' })
  const read = idb.log.getAll.reduce((sum, call) => sum + call.limit, 0)
  assert.ok(read <= 40, `đọc ${read} bản ghi`)
  assert.ok(idb.log.getAll.every(call => call.limit <= 5))
  assert.equal(idb.log.getAll.filter(call => call.db === 'zdb_4444444').length, 0, 'hết ngân sách thì không getAll nữa')
  assert.equal(report.banGhiKho.reduce((sum, row) => sum + row.n, 0), 40)
  assert.equal(report.khoTrang.length, 4)
})

test('hook: DB bị xoá giữa databases() và open(): onupgradeneeded → abort, DB không được tạo lại', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people) }, { listed: ['zdb_1234567890', 'zdb_9999999'] })
  const page = makePage({ indexedDB: idb.idb })
  const report = await page.run({ kind: 'shape-report' })
  assert.deepEqual(idb.log.upgrades, ['zdb_9999999'])
  assert.ok(idb.log.aborts.includes('upgrade:zdb_9999999'), 'giao dịch nâng cấp phải bị huỷ')
  assert.deepEqual(Object.keys(idb.log.dbs), ['zdb_1234567890'], 'DB không được tạo')
  assert.equal(report.khoTrang.length, 1)
  assert.ok(report.banGhiKho.length > 0)
})

test('hook: onversionchange đóng kết nối ngay để trang nâng được phiên bản', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people) })
  const dbs = []
  const open = idb.idb.open
  idb.idb.open = name => { const request = open(name); const done = request.onsuccess; Object.defineProperty(request, 'onsuccess', { set(fn) { this._s = fn }, get() { return () => { this._s(); dbs.push(this.result) } } }); return request }
  const page = makePage({ indexedDB: idb.idb })
  await page.run({ kind: 'shape-report' })
  assert.ok(dbs.length >= 1)
  for (const db of dbs) assert.equal(typeof db.onversionchange, 'function')
  const before = idb.log.closed.length
  dbs[0].onversionchange()
  assert.equal(idb.log.closed.length, before + 1)
})

test('hook: onblocked → quá hạn → onsuccess đến muộn: không getAll, kết nối được đóng, banGhiKho và khoTrang rỗng', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people) }, { manual: new Set(['zdb_1234567890']) })
  const page = makePage({ indexedDB: idb.idb })
  const pending = page.run({ kind: 'shape-report' })
  await pause(20)
  const held = idb.manual.get('zdb_1234567890')
  held.block()
  page.fake.mono += 4000 // quá hạn 3 giây (đồng hồ trong trang)
  const report = await pending
  assert.deepEqual([report.khoTrang, report.banGhiKho], [[], []])
  held.fire() // onsuccess đến muộn
  await pause(30)
  assert.equal(idb.log.getAll.length, 0, 'không getAll sau hạn')
  assert.deepEqual(idb.log.closed, ['zdb_1234567890'], 'kết nối đến muộn phải đóng')
})

test('hook: quá hạn ở onsuccess của DB mở thủ công (không blocked): đóng kết nối, không getAll', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people) }, { manual: new Set(['zdb_1234567890']) })
  const page = makePage({ indexedDB: idb.idb })
  const pending = page.run({ kind: 'shape-report' })
  await pause(20)
  page.fake.mono += 4000
  idb.manual.get('zdb_1234567890').fire()
  const report = await pending
  assert.deepEqual([report.khoTrang, report.banGhiKho], [[], []])
  assert.equal(idb.log.getAll.length, 0)
  assert.deepEqual(idb.log.closed, ['zdb_1234567890'])
})

test('hook: giao dịch bị huỷ giữa chừng → DB đó không có dòng dở dang (khoTrang lẫn banGhiKho)', async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people), zdb_5555555: bigDb(people) }, { abortTx: 'zdb_1234567890' })
  const page = makePage({ indexedDB: idb.idb })
  const report = await page.run({ kind: 'shape-report' })
  assert.equal(report.khoTrang.length, 1, 'chỉ DB không bị huỷ')
  assert.ok(report.banGhiKho.length > 0)
  assert.ok(report.banGhiKho.every(row => row.n <= 2), 'mẫu của DB bị huỷ không lọt vào')
  assert.equal(report.banGhiKho.find(row => row.kho === 'conversation').n, 2)
  assert.equal(idb.log.closed.length, idb.log.opens.length)
})

test('hook: sự kiện hidden mang hookMs và dangNhapMs (đặt lại khi đổi UID đăng nhập, thiếu khi chưa thấy đăng nhập); không mang dữ liệu khác', async () => {
  const page = makePage()
  page.hide(['5']) // chưa biết chủ
  page.fake.mono += 1234.6
  page.login('me')
  page.fake.mono += 800
  page.hide(['7'])
  const hidden = () => page.events.filter(e => e.kind === 'hidden')
  assert.equal(hidden().length, 2, 'danh sách chờ chủ phát khi thấy đăng nhập, rồi danh sách mới')
  assert.deepEqual(Object.keys(hidden()[0]).sort(), ['dangNhapMs', 'hookMs', 'ids', 'kind', 'ownerUid'])
  assert.equal(hidden()[0].hookMs, 100000)
  assert.equal(hidden()[0].dangNhapMs, 101235)
  assert.equal(hidden()[1].dangNhapMs, 101235)
  // đổi UID đăng nhập trong cùng tài liệu → dangNhapMs mới
  page.fake.mono += 5000
  page.login('other'); page.hide(['9'])
  assert.equal(hidden().at(-1).ownerUid, 'other')
  assert.equal(hidden().at(-1).dangNhapMs, 107035)
  assert.equal(hidden().at(-1).hookMs, 100000)
  // phát lại (announce) mang cùng số đo
  page.command({ kind: 'replay' }); await pause(10)
  assert.equal(hidden().at(-1).dangNhapMs, 107035)
  assert.ok(hidden().every(e => Number.isSafeInteger(e.hookMs) && Number.isSafeInteger(e.dangNhapMs)))
})

test('hook: xác minh theo từng kho vật lý — hai DB mỗi DB một kho friend một bản ghi {uid,name,item}, không keyPath/index → cả hai map, không có "item"', async () => {
  const rec = { uid: 'x', name: 'y', item: 1 }
  const idb = fakeIdb({ zdb_1111111: { stores: { friend: { records: [rec] } } }, zdb_2222222: { stores: { friend: { records: [{ ...rec }] } } } })
  const page = makePage({ indexedDB: idb.idb })
  const report = await page.run({ kind: 'shape-report' })
  assert.deepEqual(report.banGhiKho, [{ kho: 'friend', dang: 'map', n: 2 }])
  assert.ok(!JSON.stringify([report, page.events]).includes('item'))
})

test('hook: hết hạn khi count() của một kho ngoài 4 kho mẫu treo — tx bị abort và db.close() ngay, không chờ oncomplete; khoTrang/banGhiKho rỗng', { timeout: 15000 }, async () => {
  const idb = fakeIdb({ zdb_1234567890: bigDb(people) }, { hangCount: ['cache'] })
  const page = makePage({ indexedDB: idb.idb })
  const id = page.command({ kind: 'shape-report' })
  await pause(100)
  assert.deepEqual(idb.log.closed, [], 'chưa hết hạn: chưa đóng')
  let report
  for (let i = 0; i < 100 && !report; i++) { report = page.events.find(e => e.kind === 'request-result' && e.id === id); if (!report) await pause(50) } // timer 3 giây thật trong hook
  assert.ok(report, 'không có kết quả')
  assert.deepEqual([report.khoTrang, report.banGhiKho], [[], []])
  assert.deepEqual(idb.log.aborts, ['zdb_1234567890'], 'tx phải bị abort khi hết hạn')
  assert.ok(idb.log.closed.includes('zdb_1234567890'), 'db.close() phải được gọi')
})

// ── 1.6.0: danh sách hội thoại có sẵn trong trình duyệt ──
const convStore = records => ({ stores: { conversation: { keyPath: 'userId', records }, message: { records: [{ secret: 'tin nhắn bí mật' }] } } })
const convRecords = [
  { userId: '111', isGroup: false, displayName: 'Tên bí mật', avatar: 'a', label: null, numMsg: 2 },
  { userId: 'g123', isGroup: true, displayName: 'Nhóm bí mật', memberIds: ['1', '2'], topMember: 'x' },
  { userId: 'abc', isGroup: false },
]
const replayCmd = (page, gen, uid = 'me') => page.command({ kind: 'replay', messages: true, gen, uid })
const conversationEvents = page => page.events.filter(e => e.kind === 'conversations')

test('hook: replay hợp lệ → chỉ mở zdb_<uid> đúng tên, readonly, getAll ≤600 kho conversation, phát chỉ threadId/isGroup, không mạng', async () => {
  const idb = fakeIdb({ zdb_me: convStore(convRecords), zdb_other: convStore([{ userId: '999', isGroup: false }]) })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 5)
  await pause(40)
  assert.deepEqual(idb.log.opens, ['zdb_me'], 'không mở DB của tài khoản khác')
  assert.deepEqual(idb.log.getAll, [{ db: 'zdb_me', store: 'conversation', limit: 600 }])
  assert.ok(idb.log.modes.length > 0 && idb.log.modes.every(mode => mode === 'readonly'))
  assert.deepEqual(idb.log.upgrades, [])
  assert.equal(idb.log.closed.length, idb.log.opens.length)
  const [event] = conversationEvents(page)
  assert.deepEqual(event, { kind: 'conversations', ownerUid: 'me', replayGen: 5, matched: true, read: 3, bad: 1, chats: [{ threadId: '111', isGroup: false }, { threadId: '123', isGroup: true }] })
  const text = JSON.stringify(page.events)
  for (const secret of ['bí mật', 'topMember', 'memberIds', 'displayName']) assert.ok(!text.includes(secret), `lộ ${secret}`)
  assert.equal(page.fetches.length, 0)
  assert.equal(idb.log.dbs.zdb_me.stores.conversation.records.length, 3, 'DB không đổi')
})

test('hook: chỉ có zdb_<uid khác> → không mở gì, phát matched=false; không có kho conversation → matched=true, rỗng', async () => {
  const other = fakeIdb({ zdb_other: convStore(convRecords) })
  const page = makePage({ indexedDB: other.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 1)
  await pause(30)
  assert.deepEqual(other.log.opens, [])
  assert.deepEqual(conversationEvents(page).map(e => [e.matched, e.chats.length]), [[false, 0]])
  const noStore = fakeIdb({ zdb_me: { stores: { message: { records: [{ a: 1 }] } } } })
  const page2 = makePage({ indexedDB: noStore.idb })
  page2.login('me'); page2.hide([])
  replayCmd(page2, 1)
  await pause(30)
  assert.deepEqual(noStore.log.getAll, [])
  assert.deepEqual(conversationEvents(page2).map(e => [e.matched, e.chats.length]), [[true, 0]])
})

test('hook: tên DB so khớp tuyệt đối — zdb_me2, ZDB_me, zdb_me_ không bị mở', async () => {
  const idb = fakeIdb({ zdb_me2: convStore(convRecords), ZDB_me: convStore(convRecords), zdb_me_: convStore(convRecords) })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 1)
  await pause(30)
  assert.deepEqual(idb.log.opens, [])
})

test('hook: chỉ đọc khi replay messages:true hợp lệ; cùng thế hệ không đọc lại; thế hệ mới đọc lại; uid/gen sai không đọc', async () => {
  const idb = fakeIdb({ zdb_me: convStore(convRecords) })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  await page.run({ kind: 'replay' }).catch(() => {})
  page.command({ kind: 'replay' }); page.command({ kind: 'replay', messages: false, gen: 9, uid: 'me' })
  for (const body of [{ gen: 9, uid: 'other' }, { gen: '9', uid: 'me' }, { uid: 'me' }, { gen: 9 }]) page.command({ kind: 'replay', messages: true, ...body })
  await pause(30)
  assert.deepEqual(idb.log.opens, [], 'chưa có lệnh hợp lệ nào')
  for (let i = 0; i < 3; i++) replayCmd(page, 5)
  await pause(40)
  assert.equal(idb.log.opens.length, 1)
  replayCmd(page, 4); await pause(20)
  assert.equal(idb.log.opens.length, 1, 'thế hệ cũ hơn không đọc')
  replayCmd(page, 6); await pause(40)
  assert.equal(idb.log.opens.length, 2)
  assert.deepEqual(conversationEvents(page).map(e => e.replayGen), [5, 6])
})

test('hook: chỉ có hồ sơ (không có UID đăng nhập) → không đọc IndexedDB', async () => {
  const idb = fakeIdb({ zdb_P: convStore(convRecords) })
  const page = makePage({ indexedDB: idb.idb })
  vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { profile: { userId: 'P', displayName: 'Tên P' } } }))})`, page.sandbox)
  replayCmd(page, 3, 'P')
  await pause(40)
  assert.deepEqual(idb.log.opens, [])
  assert.deepEqual(conversationEvents(page), [])
})

test('hook: hạn chót 3 giây — mở xong sau hạn thì đóng kết nối ngay và không phát', async () => {
  const idb = fakeIdb({ zdb_me: convStore(convRecords) }, { manual: new Set(['zdb_me']) })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 2)
  await pause(20)
  assert.equal(idb.log.opens.length, 1)
  page.fake.mono += 3001
  idb.manual.get('zdb_me').fire()
  await pause(30)
  assert.deepEqual(idb.log.closed, ['zdb_me'])
  assert.deepEqual(idb.log.getAll, [])
  assert.deepEqual(conversationEvents(page), [])
})

test('hook: đổi tài khoản giữa lúc đọc và lúc phát → không phát', async () => {
  const idb = fakeIdb({ zdb_me: convStore(convRecords) }, { manual: new Set(['zdb_me']) })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 2)
  await pause(20)
  page.login('B')
  idb.manual.get('zdb_me').fire()
  await pause(40)
  assert.deepEqual(conversationEvents(page), [])
})

test('hook: DB biến mất giữa databases() và open() → onupgradeneeded abort, không tạo lại, không phát', async () => {
  const idb = fakeIdb({}, { listed: ['zdb_me'] })
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 2)
  await pause(30)
  assert.deepEqual(idb.log.upgrades, ['zdb_me'])
  assert.ok(idb.log.aborts.includes('upgrade:zdb_me'))
  assert.deepEqual(Object.keys(idb.log.dbs), [], 'DB không được tạo')
  assert.deepEqual(conversationEvents(page), [])
})

test('hook: versionchange lúc đọc → đóng kết nối và bỏ kết quả', async () => {
  const idb = fakeIdb({ zdb_me: convStore(convRecords) })
  const open = idb.idb.open
  idb.idb.open = name => {
    const request = open(name)
    Object.defineProperty(request, 'onsuccess', { set(fn) { this._s = fn }, get() { return () => { this._s(); this.result.onversionchange?.() } } })
    return request
  }
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 2)
  await pause(40)
  assert.ok(idb.log.closed.includes('zdb_me'))
  assert.deepEqual(conversationEvents(page), [])
})

test('hook: tên DB đúng nằm cuối danh sách 60 DB vẫn được tìm thấy và nhập', async () => {
  const dbs = Object.fromEntries(Array.from({ length: 59 }, (_, i) => [`zdb_x${i}`, convStore([{ userId: '999', isGroup: false }])]))
  dbs.zdb_me = convStore(convRecords)
  const idb = fakeIdb(dbs)
  const page = makePage({ indexedDB: idb.idb })
  page.login('me'); page.hide([])
  replayCmd(page, 1)
  await pause(60)
  assert.deepEqual(idb.log.opens, ['zdb_me'])
  assert.deepEqual(conversationEvents(page).map(e => [e.matched, e.chats.length]), [[true, 2]])
})


test('panel: chỉ nghe click trusted, không đo khi chưa biết danh sách ẩn', async () => {
  const page = makePage()
  page.login('me')
  const el = { parentElement: null, getAttributeNames: () => ['data-id'], getAttribute: () => '987654321' }
  page.click(el, false)
  page.click(el)
  const result = await page.run({ kind: 'shape-report' })
  assert.equal(result.bangBen.soLanBam, 1)
  assert.equal(result.bangBen.bamChuaBietAn, 1)
  assert.equal(page.listeners[0].options.capture, true); assert.equal(page.listeners[0].options.passive, true)
  assert.ok(!JSON.stringify(result.bangBen).includes('987654321'))
})

// Bộ đo bảng bên: dữ liệu đi qua các đường vào thật của hook.
const panelEl = (attrs = {}, parentElement = null, textContent = '', spies = null) => new Proxy({ parentElement, textContent, getAttributeNames: () => Object.keys(attrs), getAttribute: name => attrs[name], setAttribute: () => { if (spies) spies.dom++ }, click() { if (spies) spies.click++ } }, { set(target, key, value) { if (spies) spies.dom++; target[key] = value; return true } })
const panelSetup = async (chats = [{ userId: '987654321', isGroup: false }], hidden = []) => {
  const idb = fakeIdb({ zdb_me: convStore(chats) })
  const p = makePage({ indexedDB: idb.idb, panelClock: true })
  p.login('me'); p.hide(hidden); replayCmd(p, 1); for (let i = 0; i < 50 && !conversationEvents(p).length; i++) await pause(10)
  assert.ok(conversationEvents(p).length)
  return p
}
const panelReport = async p => (await p.run({ kind: 'shape-report' })).bangBen
const panelParse = (p, value) => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, p.sandbox)
const panelMessage = (p, id, msgId = '11') => panelParse(p, { data: { groupMsgs: [{ ...rec(msgId, p.fake.wall), idTo: id }] } })
const A = () => panelEl({ 'data-id': '987654321' })

test('panel: URL có chat đổi trước mốc quét 1400 vẫn được tính dù callback chốt chạy lúc 1.501 ms', async () => {
  const p = await panelSetup(); p.sandbox.location = { href: 'https://chat.zalo.me/' }; p.click(A()); p.advance(300); p.fake.mono += 700; p.sandbox.location.href = 'https://chat.zalo.me/987654321'; p.advance(400); p.fake.mono += 101; p.advance(0)
  const b = await panelReport(p); assert.equal(b.treUrl.truoc1500, 1); assert.equal(b.treUrlCoChat.truoc1500, 1)
})
test('panel: bấm lần hai hủy lượt quét 1400 của mẫu đầu', async () => {
  const p = await panelSetup(); let scans = 0; p.doc.querySelectorAll = () => { scans++; return [] }; p.click(A()); p.advance(1000); p.click(A()); p.advance(300); const before = scans; p.advance(100)
  assert.equal(scans, before); p.advance(1100); const b = await panelReport(p); assert.equal(b.bamBiThay, 1); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treUrl, { truoc300: 0, truoc1500: 0 })
})
test('panel: tín hiệu title trong hạn và selected sau hạn khi callback chạy muộn', async () => {
  const p = await panelSetup(); p.click(A()); p.fake.mono += 1499; p.title('trong hạn'); p.fake.mono += 2; p.doc.querySelectorAll = () => [A()]; p.fake.mono += 1499; p.advance(0)
  const b = await panelReport(p); assert.equal(b.soLanBam, 1); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treTieuDe, { truoc300: 0, truoc1500: 1 }); assert.deepEqual(b.treChon, { truoc300: 0, truoc1500: 0 }); assert.deepEqual(b.thuocTinhChon, [])
})
test('panel: tin nhóm lúc 1499 ms được tính khi callback chốt chạy muộn', async () => {
  const p = await panelSetup([{ userId: 'g987654321', isGroup: true }]); p.click(A()); p.fake.mono += 1499; panelMessage(p, '987654321'); p.fake.mono += 1501; p.advance(0)
  const b = await panelReport(p); assert.equal(b.soLanBam, 1); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treTin, { truoc300: 0, truoc1500: 1 })
})
test('panel: tin nhóm lúc 1501 ms không được tính khi callback chốt chạy muộn', async () => {
  const p = await panelSetup([{ userId: 'g987654321', isGroup: true }]); p.click(A()); p.fake.mono += 1501; panelMessage(p, '987654321'); p.fake.mono += 1499; p.advance(0)
  const b = await panelReport(p); assert.equal(b.soLanBam, 1); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treTin, { truoc300: 0, truoc1500: 0 })
})
test('panel: thuộc tính selected đọc sau hạn giữa lúc quét không được ghi', async () => {
  const p = await panelSetup(); p.click(A()); p.fake.mono += 1499
  p.doc.querySelectorAll = () => [{ getAttributeNames: () => ['data-id'], getAttribute: () => { p.fake.mono += 2; return '987654321' } }]
  p.advance(0); p.fake.mono += 2; p.advance(0)
  const b = await panelReport(p); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treChon, { truoc300: 0, truoc1500: 0 }); assert.deepEqual(b.thuocTinhChon, [])
})
test('panel: URL đổi sau hạn không tính khi callback chạy muộn', async () => {
  const p = await panelSetup(); p.sandbox.location = { href: 'https://chat.zalo.me/' }; p.click(A()); p.fake.mono += 2100; p.sandbox.location.href = 'https://chat.zalo.me/987654321'; p.fake.mono += 900; p.advance(0)
  const b = await panelReport(p); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treUrl, { truoc300: 0, truoc1500: 0 }); assert.deepEqual(b.treUrlCoChat, { truoc300: 0, truoc1500: 0 })
})
test('panel: tín hiệu đúng 1500 ms vẫn được tính', async () => {
  const p = await panelSetup(); p.click(A()); p.fake.mono += 1500; p.title('đúng hạn'); p.fake.mono += 1500; p.advance(0)
  assert.equal((await panelReport(p)).treTieuDe.truoc1500, 1)
})

test('panel: đọc hội thoại trước khi biết danh sách ẩn, rồi nhận lại cùng UID', async () => {
  const idb = fakeIdb({ zdb_me: convStore([{ userId: '987654321', isGroup: false }]) })
  const p = makePage({ indexedDB: idb.idb, panelClock: true })
  p.login('me'); replayCmd(p, 1); await pause(40)
  assert.equal(conversationEvents(p)[0].chats.length, 1)
  p.login('me'); p.hide([]); p.click(A()); p.advance(1501)
  assert.equal((await panelReport(p)).soLanBamKhopChat, 1)
})
test('panel: title xuất hiện sau khi hook nạp', async () => {
  const idb = fakeIdb({ zdb_me: convStore([{ userId: '987654321', isGroup: false }]) })
  const p = makePage({ indexedDB: idb.idb, panelClock: true, noTitle: true })
  p.login('me'); p.hide([]); replayCmd(p, 1); await pause(40)
  p.addTitle(); p.title('trang ban đầu'); p.click(A()); p.advance(100); p.title('TEST-491'); p.advance(1401)
  const b = await panelReport(p)
  assert.equal(b.treTieuDe.truoc300, 1); assert.doesNotMatch(JSON.stringify(b), /TEST-491/)
})
test('panel 01: thuộc tính tổ tiên và bảo mật tên chat', async () => {
  const p = await panelSetup(); p.click(panelEl({}, panelEl({ 'data-id': 'conv_987654321' }), 'Lan Nguyễn TEST-491')); p.advance(1501)
  const b = await panelReport(p); assert.deepEqual(b.thuocTinhKhop, [{ ten: 'data-id', doSau: 1, n: 1 }]); assert.doesNotMatch(JSON.stringify(b), /987654321|TEST-491/)
})
test('panel 02: tên thuộc tính lạ được ẩn', async () => {
  const p = await panelSetup(); p.click(panelEl({ 'data-khach-test491': '987654321' })); p.advance(1501)
  const b = await panelReport(p); assert.equal(b.thuocTinhLa, 1); assert.deepEqual(b.thuocTinhKhop, []); assert.doesNotMatch(JSON.stringify(b), /test491/)
})
test('panel 03: mã trùng giữa chat cá nhân và nhóm là mơ hồ', async () => {
  const p = await panelSetup([{ userId: '123456789', isGroup: false }, { userId: 'g123456789', isGroup: true }]); p.click(panelEl({ 'data-id': '123456789' })); p.advance(1501)
  const b = await panelReport(p); assert.equal(b.bamMoHo, 1); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 04: đổi title trong 300 ms chỉ ghi số', async () => {
  const p = await panelSetup(); p.click(A()); p.advance(100); p.title('Lan Nguyễn TEST-491 - Zalo'); p.advance(1401)
  const b = await panelReport(p); assert.equal(b.treTieuDe.truoc300, 1); assert.doesNotMatch(JSON.stringify(b), /TEST-491/)
})
test('panel 05: mẫu A bị thay trước khi A bị ẩn', async () => {
  const p = await panelSetup([{ userId: '987654321', isGroup: false }, { userId: '222222222', isGroup: false }]); p.click(A()); p.advance(200); p.click(panelEl({ title: '222222222' })); p.advance(200); p.hide(['987654321']); p.advance(1500)
  const b = await panelReport(p); assert.equal(b.bamBiThay, 1); assert.ok(!b.thuocTinhKhop.some(x => x.ten === 'data-id')); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 06: tin chat khác và chat ẩn không tính', async () => {
  const p = await panelSetup([{ userId: 'g987654321', isGroup: true }], ['g555555555']); p.click(A()); p.advance(100); panelMessage(p, '222222222'); panelMessage(p, '555555555'); p.advance(1500)
  const b = await panelReport(p); assert.equal(b.soLanBamKhopChat, 1); assert.deepEqual(b.treTin, { truoc300: 0, truoc1500: 0 })
})
test('panel 07: tin replay bỏ qua, tin mới đúng chat được tính', async () => {
  const p = await panelSetup([{ userId: 'g987654321', isGroup: true }]); panelMessage(p, '987654321'); p.click(A()); replayCmd(p, 2); await pause(30); assert.ok(p.events.some(e => e.kind === 'messages' && e.replayed)); p.advance(1501)
  let b = await panelReport(p); assert.deepEqual(b.treTin, { truoc300: 0, truoc1500: 0 }); p.click(A()); p.advance(100); panelMessage(p, '987654321', '12'); p.advance(1500)
  b = await panelReport(p); assert.equal(b.treTin.truoc300 + b.treTin.truoc1500, 1)
})
test('panel 08: chưa biết danh sách ẩn', async () => {
  const p = makePage({ panelClock: true }); p.login('me'); p.click(A()); p.advance(1501); const b = await panelReport(p); assert.equal(b.bamChuaBietAn, 1); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 09: đổi UID huỷ mẫu', async () => {
  const p = await panelSetup(); p.click(A()); p.advance(100); p.login('other'); p.advance(1500); const b = await panelReport(p); assert.equal(b.bamBiHuy, 1); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 10: danh sách ẩn mới huỷ mẫu', async () => {
  const p = await panelSetup(); p.click(A()); p.advance(100); p.hide(['987654321']); p.advance(1500); const b = await panelReport(p); assert.equal(b.bamBiHuy, 1); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 11: chat đã ẩn không được đo', async () => {
  const p = await panelSetup([{ userId: '555555555', isGroup: false }], ['555555555']); p.click(panelEl({ 'data-id': '555555555' })); p.advance(1501); const b = await panelReport(p); assert.equal(b.soLanBamKhopChat, 0)
})
test('panel 12: click không trusted bị bỏ qua', async () => {
  const p = await panelSetup(); p.click(A(), false); p.advance(1501); assert.equal((await panelReport(p)).soLanBam, 0)
})
test('panel 13: 600 lần bấm giữ trần bảng', async () => {
  const p = await panelSetup(); for (let i = 0; i < 600; i++) { p.click(A()); p.advance(1501) } const b = await panelReport(p); assert.equal(b.soLanBamKhopChat, 600); assert.ok(b.thuocTinhKhop.length <= 30); assert.ok(b.duongDanSauBam.length <= 20)
})
test('panel 14: listener thụ động và không tác động trong cửa sổ đo', async () => {
  const p = await panelSetup(); const baseline = await panelSetup(); assert.equal(p.listeners[0].options.capture, true); assert.equal(p.listeners[0].options.passive, true)
  const el = panelEl({ 'data-id': '987654321' }, null, '', p.spies)
  const before = { ...p.spies }; for (let i = 0; i < 600; i++) { p.click(el); p.advance(1501) } assert.deepEqual({ ...p.spies, dispatchEvent: before.dispatchEvent }, before); assert.equal(p.spies.dispatchEvent - before.dispatchEvent, 600)
  const d1 = p.spies.dispatchEvent; await panelReport(p); const d2 = baseline.spies.dispatchEvent; await panelReport(baseline); assert.equal(p.spies.dispatchEvent - d1, baseline.spies.dispatchEvent - d2)
})
test('panel 15: JSON nhãn chỉ ghi hình dạng', async () => {
  const p = await panelSetup(); panelParse(p, { labelData: [{ id: 1, text: 'Khách VIP TEST-491', conversations: ['987654321'] }] }); const b = await panelReport(p)
  assert.equal(b.nhan.jsonNhan, 1); assert.equal(b.nhan.coTextChuoi, true); assert.equal(b.nhan.textCoVeMaHoa, false); assert.equal(b.nhan.coDanhSachChat, true); assert.doesNotMatch(JSON.stringify(b), /TEST-491|987654321/)
})

const openEvents = p => p.events.filter(e => e.kind === 'open-chat')
const openRows = (ids, width = 300) => {
  const parent = { parentElement: null, children: [] }
  parent.children = ids.map(id => ({ parentElement: parent, children: [], getAttribute: name => name === 'anim-data-id' ? id : null, getAttributeNames: () => ['anim-data-id'], getBoundingClientRect: () => ({ width }), querySelector: () => null }))
  return parent.children
}
test('open-chat: bấm hàng trong danh sách 4 chat phát đúng một sự kiện có ownerUid và chat', async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const p = await panelSetup(ids.map(userId => ({ userId, isGroup: false })))
  p.click(openRows(ids)[0]); assert.deepEqual(openEvents(p), [{ kind: 'open-chat', ownerUid: 'me', chat: { threadId: ids[0], isGroup: false } }])
  assert.equal((await panelReport(p)).soLanBam, 1); assert.equal((await panelReport(p)).moChat.mo, 1)
})
test('open-chat: chat ẩn dạng g phát chat null, sự kiện không chứa mã chat ẩn', async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const p = await panelSetup(ids.map((userId, i) => ({ userId: i ? userId : `g${userId}`, isGroup: !i })))
  p.hide([ids[0]]); p.click(openRows(ids)[0]); assert.deepEqual(openEvents(p).at(-1), { kind: 'open-chat', ownerUid: 'me', chat: null, blocked: true }); assert.ok(!JSON.stringify(openEvents(p)).includes(ids[0])); assert.equal((await panelReport(p)).moChat.an, 1)
})
test('open-chat: ảnh đại diện, danh sách thiếu hàng, id và anim-data-id mơ hồ xoá lựa chọn', async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const p = await panelSetup(ids.map(userId => ({ userId, isGroup: false })))
  p.click(openRows(ids, 40)[0]); p.click(openRows(ids.slice(0, 2))[0]); p.click(panelEl({ id: ids[0] })); p.click(panelEl({ 'anim-data-id': ids.join(' ') })); p.click(panelEl({})); p.click(panelEl({ 'data-id': ids[0] })); p.click(openRows(ids)[0], false)
  assert.equal(openEvents(p).length, 6); assert.ok(openEvents(p).every(e => e.chat === null)); const b = await panelReport(p); assert.equal(b.moChat.khongPhaiHang, 2); assert.equal(b.moChat.chuaXacMinh, 4)
})
test('open-chat: phần tử con mơ hồ không xét tổ tiên; ô soạn không phát', async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const p = await panelSetup(ids.map(userId => ({ userId, isGroup: false }))); const row = openRows(ids)[0]
  p.click(panelEl({ 'anim-data-id': `${ids[0]} ${ids[1]}` }, row)); p.click({ parentElement: null, closest: () => ({}) }); assert.equal(openEvents(p).length, 1); assert.equal(openEvents(p)[0].chat, null)
})
test('open-chat: chưa biết danh sách ẩn hoặc danh sách của UID khác thì phát chat null', async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const idb = fakeIdb({ zdb_me: convStore(ids.map(userId => ({ userId, isGroup: false }))) }); const p = makePage({ indexedDB: idb.idb, panelClock: true }); p.login('me'); replayCmd(p, 1); for (let i = 0; i < 50 && !conversationEvents(p).length; i++) await pause(10); assert.ok(conversationEvents(p).length); p.click(openRows(ids)[0]); assert.deepEqual(openEvents(p).at(-1), { kind: 'open-chat', ownerUid: 'me', chat: null, blocked: true }); assert.equal((await panelReport(p)).moChat.chuaBietAn, 1)
})
test('open-chat: Enter trong input tìm kiếm phát chat null; tab hiện lại phát chat null', async () => {
  const p = await panelSetup(); p.keydown({ closest: () => null }); p.keydown({ closest: () => ({}) }); p.keydown({ closest: () => null }, false)
  Object.defineProperty(p.doc, 'visibilityState', { value: 'visible' }); p.doc.dispatchEvent(new Event('visibilitychange'))
  assert.equal(openEvents(p).length, 2); assert.ok(openEvents(p).every(e => e.chat === null))
})

// Trang giả có danh sách rộng 300 và thanh tên chat bên phải; `title.textContent` là tên đang hiện.
const heldPage = async () => {
  const ids = ['111111111', '222222222', '333333333', '444444444']; const p = await panelSetup(ids.map(userId => ({ userId, isGroup: false })))
  const box = (left, top, width, height) => () => ({ left, top, width, height, right: left + width, bottom: top + height })
  const rows = openRows(ids); Object.assign(rows[0].parentElement, { isConnected: true, getBoundingClientRect: box(0, 100, 300, 600) })
  for (const row of rows) row.querySelector = selector => selector === '.conv-item-title__name' ? { textContent: ' Khách  An ' } : null
  const title = { isConnected: true, parentElement: null, textContent: 'Khách An', getBoundingClientRect: box(320, 20, 100, 20) }
  p.doc.createTreeWalker = () => { let done = false; return { nextNode: () => done ? null : (done = true, { data: title.textContent, parentElement: title }) } }
  p.sandbox.getComputedStyle = () => ({ overflowY: 'visible' })
  const at = x => { for (const l of p.listeners) l.fn({ target: panelEl({}), isTrusted: true, clientX: x }) }
  const back = () => { Object.defineProperty(p.doc, 'visibilityState', { value: 'visible', configurable: true }); p.doc.dispatchEvent(new Event('visibilitychange')) }
  p.click(rows[0]); assert.equal(openEvents(p).at(-1).chat.threadId, ids[0])
  return { p, ids, title, list: rows[0].parentElement, at, back, count: () => openEvents(p).length }
}
test('open-chat 1.17.1: tên chat còn hiện thì bấm khung hội thoại, gõ phím, quay lại tab không phát gì', async () => {
  const w = await heldPage(); w.at(500); w.p.keydown({ closest: () => null }); w.back()
  assert.equal(w.count(), 1); assert.equal((await panelReport(w.p)).moChat.giu, 3)
  assert.doesNotMatch(JSON.stringify(w.p.events), /Khách/)
})
test('open-chat 1.17.1: tên khác, bấm trong cột danh sách, không rõ toạ độ hoặc gõ ô tìm kiếm thì bỏ', async () => {
  for (const act of [w => { w.title.textContent = 'Khách Bình'; w.p.fake.mono += 2000; w.at(500) }, w => w.at(100), w => w.at(undefined), w => w.p.keydown({ closest: s => s === 'input' ? {} : null })]) {
    const w = await heldPage(); act(w)
    assert.equal(w.count(), 2); assert.equal(openEvents(w.p).at(-1).chat, null); assert.ok(!openEvents(w.p).at(-1).blocked)
  }
})
test('open-chat 1.17.1: Zalo gỡ hoặc giấu danh sách ngay sau cú bấm thì vẫn giữ', async () => {
  for (const act of [w => { w.list.isConnected = false }, w => { w.list.getBoundingClientRect = () => ({ left: 0, right: 0, top: 0, bottom: 0, width: 0, height: 0 }) }]) {
    const w = await heldPage(); act(w); w.p.fake.mono += 2000; w.at(500)
    assert.equal(w.count(), 1)
  }
})
test('open-chat 1.17.1: tên nằm trong vùng cuộn không phải tên chat, kể cả khi chưa đủ dài để cuộn; khung chứa cả ô soạn thì được', async () => {
  for (const [composer, scrollHeight, kept] of [[null, 300, false], [{}, 300, true], [{}, 900, false]]) {
    const w = await heldPage(); w.p.fake.mono += 2000
    w.p.sandbox.getComputedStyle = () => ({ overflowY: 'auto' })
    w.title.parentElement = { parentElement: null, scrollHeight, clientHeight: 300, querySelector: () => composer }
    w.at(500); assert.equal(w.count(), kept ? 1 : 2)
  }
})
test('open-chat 1.17.1: chat đang giữ bị ẩn thì báo chặn dù tên còn hiện', async () => {
  const w = await heldPage(); w.p.hide([w.ids[0]]); w.at(500)
  assert.deepEqual(openEvents(w.p).at(-1), { kind: 'open-chat', ownerUid: 'me', chat: null, blocked: true })
})

test('friend: không có prepare hợp lệ thì fire không phát', async () => {
  const p = makePage(); p.login('me'); p.hide([])
  for (const extra of [{ phone: '+84901234567' }, { message: 'xin chào' }]) {
    const result = await p.run({ kind: 'fire', nonce: NONCE(999), ttlMs: 10000, ...extra })
    assert.equal(result.phase, 'truoc-phat')
  }
  assert.equal(p.fetches.length, 0)
})

test('friend: prepare rồi fire chỉ phát một lần và không lộ số khi lỗi mạng', async () => {
  const p = makePage(); p.fake.wall = Date.parse('2026-12-22T03:00:00Z'); p.login('me'); p.hide([])
  vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { zpw_enk: KEY, zpw_service_map_v3: { friend: ['https://f.zalo.me'] } } }))})`, p.sandbox)
  const nonce = NONCE(998)
  assert.equal((await p.run({ kind: 'prepare', task: 'friend-lookup', nonce, uid: 'me', itemId: NONCE(997) })).reason, 'san-sang')
  assert.equal((await p.run({ kind: 'fire', nonce, ttlMs: 10000, phone: '+84901234567' })).reason, 'loi-mang')
  await p.run({ kind: 'fire', nonce, ttlMs: 10000, phone: '+84901234567' })
  assert.equal(p.fetches.length, 1)
  assert.doesNotMatch(JSON.stringify(p.events), /84901234567|IMEI-1234/)
})

const friendPage = fetchImpl => {
  const p = makePage({ fetchImpl }); p.fake.wall = Date.parse('2026-12-22T03:00:00Z'); p.login('me'); p.hide([])
  return p
}
test('friend: hết giờ hoặc chưa biết chat ẩn không phát', async () => {
  const p = friendPage()
  const prepare = { kind: 'prepare', task: 'friend-request', nonce: NONCE(991), uid: 'me', itemId: NONCE(992), peerUid: '123' }
  assert.equal((await p.run(prepare)).reason, 'san-sang')
  p.fake.wall = Date.parse('2026-12-22T13:00:00Z')
  assert.equal((await p.run({ kind: 'fire', nonce: prepare.nonce, ttlMs: 10000, message: 'xin chào' })).phase, 'truoc-phat')
  assert.equal(p.fetches.length, 0)
  const q = friendPage(); q.login('other')
  assert.notEqual((await q.run({ ...prepare, uid: 'other' })).reason, 'san-sang')
  assert.equal(q.fetches.length, 0)
})

test('friend: chat ẩn trong lúc mã hoá chặn phát', async () => {
  const p = friendPage(); const nonce = NONCE(993)
  assert.equal((await p.run({ kind: 'prepare', task: 'friend-request', nonce, uid: 'me', itemId: NONCE(994), peerUid: '123' })).reason, 'san-sang')
  const id = p.command({ kind: 'fire', nonce, ttlMs: 10000, message: 'xin chào' }); p.hide(['123'])
  assert.equal((await p.result(id)).reason, 'chat-an'); assert.equal(p.fetches.length, 0)
})

// Zalo giả cho hai lời gọi kết bạn: `reply(kind)` trả lớp trong đã giải mã.
const friendWorld = inner => {
  const hold = { wait: null }
  const p = friendPage(async url => { await hold.wait; return new Response(JSON.stringify({ error_code: 0, data: await p.core.aesEncode(KEY, JSON.stringify(inner(String(url)))) })) })
  const b = makeBridge(p); b.ready()
  // Lựa chọn đưa bạn bè đi như thật: phần nền → cầu nối → hook.
  p.background = (uid, version) => {
    let docId
    b.listeners[0]({ type: 'probe' }, {}, answer => { docId = answer.docId })
    b.listeners[0]({ type: 'people-share', uid, version, docId }, {}, () => {})
  }
  let n = 0
  const call = async (task, extra = {}, fire = task === 'friend-lookup' ? { phone: '+84901234567' } : { message: 'Chào Lan' }) => {
    const nonce = NONCE(7000 + ++n), { docId } = await b.probe()
    const ready = await b.ask({ type: 'prepare', task, nonce, uid: 'me', itemId: NONCE(8000 + n), la: 'x', ...(task === 'friend-request' ? { peerUid: '9001' } : {}), ...extra })
    return ready.reason === 'san-sang' ? b.ask({ type: 'fire', nonce, ttlMs: 10000, expectDocId: docId, la: 'x', ...fire }) : ready
  }
  return { p, b, hold, call }
}
const FOUND = { error_code: 0, data: { uid: '9001' } }

test('friend qua cầu nối thật: đủ trường hợp đồng, bỏ trường lạ, đúng địa chỉ và tham số', async () => {
  const w = friendWorld(url => url.includes('sendreq') ? { error_code: 0, data: '' } : FOUND)
  const found = await w.call('friend-lookup')
  assert.deepEqual({ ...found, docId: '', ageMs: 0 }, { ok: true, phase: 'sau-phat', reason: 'da-gui', docId: '', count: 0, ageMs: 0, friendResult: 'found', peerUid: '9001' })
  assert.ok(Number.isSafeInteger(found.ageMs))
  const invited = await w.call('friend-request')
  assert.equal(invited.friendResult, 'invited'); assert.ok(!('peerUid' in invited))
  assert.ok(w.b.toHook.every(c => !('la' in c)))
  assert.deepEqual(w.b.toHook.map(c => [c.kind, 'phone' in c, 'message' in c, 'peerUid' in c]), [['prepare', false, false, false], ['fire', true, false, false], ['prepare', false, false, true], ['fire', false, true, false]])
  const [get, post] = w.p.fetches, url = new URL(get.url), sent = new URL(post.url)
  assert.equal(url.origin + url.pathname, 'https://f.zalo.me/api/friend/profile/get'); assert.equal(get.init.method, 'GET')
  assert.deepEqual(JSON.parse(await w.p.core.aesDecode(KEY, url.searchParams.get('params'))), { phone: '84901234567', avatar_size: 240, language: 'vi', imei: 'IMEI-1234', reqSrc: 40 })
  assert.equal(sent.origin + sent.pathname, 'https://f.zalo.me/api/friend/sendreq'); assert.equal(post.init.method, 'POST'); assert.ok(!sent.searchParams.has('params'))
  assert.deepEqual(JSON.parse(await w.p.core.aesDecode(KEY, post.init.body.get('params'))), { toid: '9001', msg: 'Chào Lan', reqsrc: 30, imei: 'IMEI-1234', language: 'vi', srcParams: '{"uidTo":"9001"}' })
  assert.doesNotMatch(JSON.stringify(w.p.events), /901234567|IMEI-1234|Chào Lan/)
})

test('friend: sai trường ở fire thì không phát; việc cũ kèm số hoặc lời chào bị từ chối', async () => {
  const w = friendWorld(() => FOUND)
  for (const fire of [{}, { phone: '0901234567' }, { phone: '+84901234567', message: 'x' }, { phone: 5 }]) assert.equal((await w.call('friend-lookup', {}, fire)).reason, 'sai-lenh')
  for (const fire of [{}, { message: '' }, { message: 'x'.repeat(151) }, { message: 'x', phone: '+84901234567' }]) assert.equal((await w.call('friend-request', {}, fire)).reason, 'sai-lenh')
  assert.equal((await w.call('group-history', { groupId: '123', isOld: 0 }, { phone: '+84901234567' })).reason, 'sai-lenh')
  assert.equal(w.p.fetches.length, 0)
})

test('friend: đổi tài khoản lúc mã hoá thì không phát; lúc chờ phản hồi tìm thì không trả mã', async () => {
  const early = friendWorld(() => FOUND), { docId } = await early.b.probe()
  await early.b.ask({ type: 'prepare', task: 'friend-lookup', nonce: NONCE(1), uid: 'me', itemId: NONCE(2) })
  const pending = early.b.ask({ type: 'fire', nonce: NONCE(1), ttlMs: 10000, expectDocId: docId, phone: '+84901234567' })
  early.p.login('other')
  assert.equal((await pending).reason, 'khac-tai-khoan'); assert.equal(early.p.fetches.length, 0)
  for (const change of [p => p.login('other'), p => { p.login('other'); p.login('me') }]) {
    const w = friendWorld(() => FOUND); let release
    w.hold.wait = new Promise(resolve => { release = resolve })
    const answer = w.call('friend-lookup')
    for (let i = 0; i < 200 && !w.p.fetches.length; i++) await pause(2)
    assert.equal(w.p.fetches.length, 1)
    change(w.p); release()
    const result = await answer
    assert.equal(result.friendResult, 'found'); assert.ok(!('peerUid' in result))
    assert.doesNotMatch(JSON.stringify(w.p.events), /9001/)
  }
})

test('friend: mã tìm được là chat ẩn, chính mình hoặc thiếu mã thì không gửi được; mã dạng số là sai dữ liệu', async () => {
  // `id` là mã lệnh, có giờ hiện tại nên đôi khi tự chứa chuỗi 9001: bỏ ra trước khi so.
  for (const uid of ['9001', 'me', undefined]) {
    const w = friendWorld(() => ({ error_code: 0, data: { uid } })); w.p.hide(['9001'])
    const result = await w.call('friend-lookup')
    assert.equal(result.friendResult, 'unavailable'); assert.ok(!('peerUid' in result))
    assert.doesNotMatch(JSON.stringify(w.p.events.filter(e => e.kind === 'request-result').map(({ id: _id, ...rest }) => rest)), /9001/)
  }
  const w = friendWorld(() => ({ error_code: 0, data: { uid: 9001 } }))
  assert.equal((await w.call('friend-lookup')).reason, 'sai-du-lieu')
})

test('friend: nhịp trong trang 5 giây cùng loại, tìm rồi mời ngay, việc nhóm sau đó chờ 15 giây', async () => {
  const w = friendWorld(url => url.includes('sendreq') ? { error_code: 0 } : FOUND)
  assert.equal((await w.call('friend-lookup')).ok, true)
  assert.equal((await w.call('friend-request')).ok, true)
  w.p.fake.mono += 4999
  assert.equal((await w.call('friend-lookup')).reason, 'qua-som')
  assert.equal((await w.call('friend-request')).reason, 'qua-som')
  w.p.fake.mono += 1
  assert.equal((await w.call('friend-lookup')).ok, true)
  w.p.fake.mono += 14999
  assert.equal((await w.b.ask({ type: 'prepare', task: 'group-names', nonce: NONCE(3), uid: 'me', ids: ['123'] })).reason, 'qua-som')
  w.p.fake.mono += 1
  assert.equal((await w.b.ask({ type: 'prepare', task: 'group-names', nonce: NONCE(3), uid: 'me', ids: ['123'] })).reason, 'san-sang')
})

test('hook: tab mới mở biết ngay có tab cũ, không đợi nhịp báo 5 giây; không trả lời qua lại', async () => {
  const seen = [], ear = new TestBroadcastChannel('crm-zalo-hook-v1|hai-tab'); ear.onmessage = e => seen.push(e.data)
  const first = makePage({ browser: 'hai-tab' }); first.login('me'); first.hide([])
  await pause(30)
  assert.equal((await first.run(prep(NONCE(8)))).reason, 'san-sang', 'một tab thì chạy được')
  const second = makePage({ browser: 'hai-tab' }); second.login('me'); second.hide([])
  await pause(30)
  for (const page of [first, second]) assert.equal((await page.run(prep(NONCE(9)))).reason, 'nhieu-tab')
  assert.equal(seen.length, 3, 'hai lời chào và một trả lời')
  ear.close()
})

// ── 1.9.9 ──
const listCmd = (page, uid = 'me') => page.command({ kind: 'replay', list: true, uid })
const namedRows = rows => {
  const parent = { parentElement: null, children: [] }
  parent.children = rows.map(([id, name, photos = []]) => {
    const row = { parentElement: parent, children: [], id, getAttribute: key => key === 'anim-data-id' ? row.id : null, getAttributeNames: () => ['anim-data-id'], getBoundingClientRect: () => ({ width: 300 }), querySelectorAll: () => photos.map(src => src.startsWith('nen:') ? { tagName: 'DIV', style: { backgroundImage: `url("${src.slice(4)}")` } } : { tagName: 'IMG', src }), querySelector: selector => selector === '.conv-item-title__name .truncate' ? { textContent: name } : null }
    return row
  })
  return parent.children
}
const nameEvents = p => p.events.filter(e => e.kind === 'names')
const FOUR = ['111111111', '222222222', '333333333', '444444444']
const lateTab = (records = FOUR.map(userId => ({ userId, isGroup: false }))) => {
  const p = makePage({ indexedDB: fakeIdb({ zdb_me: convStore(records) }).idb, panelClock: true })
  p.login('me')
  return p
}

test('1.9.9: lệnh list chỉ học danh sách chat tại trang, không phát danh sách; sai UID thì bỏ', async () => {
  const p = lateTab(); p.hide([])
  p.click(namedRows(FOUR.map(id => [id, '']))[0]); assert.ok(!openEvents(p).some(e => e.chat))
  listCmd(p, 'khac'); await pause(60)
  p.advance(61000) // lần bấm trên đã quá hạn giữ
  listCmd(p); await pause(60)
  assert.equal(conversationEvents(p).length, 0)
  assert.ok(!openEvents(p).some(e => e.chat), 'lần bấm quá 60 giây không được mở lại')
  p.click(namedRows(FOUR.map(id => [id, '']))[0])
  assert.deepEqual(openEvents(p).at(-1).chat, { threadId: FOUR[0], isGroup: false })
})
test('1.9.9: bấm chat trước khi biết danh sách ẩn thì xét lại một lần khi đã biết; chat ẩn vẫn bị chặn', async () => {
  for (const hidden of [[], [FOUR[0]]]) {
    const p = lateTab()
    p.click(namedRows(FOUR.map(id => [id, '']))[0])
    p.hide(hidden); listCmd(p); await pause(60)
    if (hidden.length) assert.ok(openEvents(p).at(-1).blocked && !openEvents(p).some(e => e.chat))
    else assert.deepEqual(openEvents(p).filter(e => e.chat).map(e => e.chat), [{ threadId: FOUR[0], isGroup: false }])
  }
})
test('1.9.9: lần bấm đang chờ bị bỏ khi bấm chỗ khác, gõ phím, hàng đổi sang chat khác hoặc hàng đã rời trang', async () => {
  const cases = {
    'bấm chỗ khác': p => p.click(panelEl({})),
    'gõ phím': p => p.keydown(panelEl({})),
    'hàng dùng lại cho chat khác': (p, row) => { row.id = FOUR[1] },
    'hàng đã rời trang': (p, row) => { row.isConnected = false },
  }
  for (const [name, act] of Object.entries(cases)) {
    const p = lateTab(); const row = namedRows(FOUR.map(id => [id, '']))[0]
    p.click(row); act(p, row)
    p.hide([]); listCmd(p); await pause(60)
    assert.ok(!openEvents(p).some(e => e.chat), name)
    assert.deepEqual(openEvents(p).at(-1), { kind: 'open-chat', ownerUid: 'me', chat: null }, `${name}: bỏ trống, không báo bị chặn`)
  }
})
test('1.9.9: tên trên màn hình chỉ phát cho chat đã biết, không phát chat ẩn; nhóm dùng mã đã bỏ g', async () => {
  const p = lateTab([{ userId: 'g111111111', isGroup: true }, ...FOUR.slice(1).map(userId => ({ userId, isGroup: false }))])
  const rows = namedRows([['g111111111', 'Lớp thử'], [FOUR[1], 'Chị Lan'], [FOUR[2], FOUR[2]], [FOUR[3], 'TEN-AN'], ['999999999', 'Người lạ']])
  p.doc.querySelectorAll = selector => selector === '[anim-data-id]' ? rows : []
  listCmd(p); await pause(60)
  assert.equal(nameEvents(p).length, 0, 'chưa biết danh sách ẩn thì không phát tên')
  p.hide([FOUR[3]]); await pause(10)
  assert.deepEqual(nameEvents(p).at(-1), { kind: 'names', ownerUid: 'me', names: [{ threadId: '111111111', isGroup: true, name: 'Lớp thử' }, { threadId: FOUR[1], isGroup: false, name: 'Chị Lan' }], anhBo: [] })
  assert.ok(!JSON.stringify(p.events).includes('TEN-AN')); assert.ok(!JSON.stringify(p.events).includes('Người lạ'))
})
test('1.11.0: ảnh trong danh sách đi kèm tên; chat ẩn không có ảnh, nhóm ghép ảnh thành viên thì bỏ, máy chủ lạ chỉ ghi tên', async () => {
  const p = lateTab([{ userId: 'g111111111', isGroup: true }, { userId: 'g222222223', isGroup: true }, ...FOUR.slice(1).map(userId => ({ userId, isGroup: false }))])
  const person = n => `https://s120-ava-talk.zadn.vn/${n}.jpg`, group = 'https://s120-ava-grp-talk.zadn.vn/nhom.jpg'
  const rows = namedRows([['g111111111', 'Lớp thử', [group]], ['g222222223', 'Nhóm ghép', [person('tv1'), person('tv2')]], [FOUR[1], 'Chị Lan', ['nen:' + person('lan')]], [FOUR[2], 'Anh Bình', ['https://anh-la.example.com/bi-mat.jpg?u=1']], [FOUR[3], 'TEN-AN', [person('ANH-AN')]]])
  p.doc.querySelectorAll = selector => selector === '[anim-data-id]' ? rows : []
  listCmd(p); await pause(60)
  p.hide([FOUR[3]]); await pause(10)
  const sent = JSON.parse(JSON.stringify(nameEvents(p).at(-1)))
  assert.deepEqual(sent.names.map(row => [row.name, row.avatar]), [['Lớp thử', group], ['Nhóm ghép', undefined], ['Chị Lan', person('lan')], ['Anh Bình', undefined]])
  assert.deepEqual(sent.anhBo, ['nhom-ghep', 'anh-la.example.com'])
  assert.doesNotMatch(JSON.stringify(p.events), /ANH-AN|TEN-AN|bi-mat|tv1/)
})
test('1.15.1: chat chưa hiện trên màn hình lấy ảnh từ danh sách bạn bè, hồ sơ và thông tin nhóm trang đã nhận; chat ẩn và người không có chat thì không', async () => {
  const p = lateTab([{ userId: 'g222222223', isGroup: true }, ...FOUR.map(userId => ({ userId, isGroup: false }))])
  const person = n => `https://s120-ava-talk.zadn.vn/${n}.jpg`, group = 'https://s120-ava-grp-talk.zadn.vn/nhom.jpg'
  p.doc.querySelectorAll = () => []
  panelParse(p, { data: [{ userId: FOUR[0], isFr: 1, avatar: person('ban') }, { userId: FOUR[3], isFr: 1, avatar: person('ANH-AN') }, { userId: '880000001', isFr: 1, avatar: person('NGUOI-LA') }] })
  panelParse(p, { data: { changed_profiles: { [`${FOUR[1]}_0`]: { userId: FOUR[1], avatar: person('ho-so') }, [FOUR[2]]: { avatar: 'https://anh-la.example.com/bi-mat.jpg' } } } })
  panelParse(p, { data: { gridInfoMap: { 222222223: { name: 'Lớp thử', avt: group } } } })
  listCmd(p); await pause(60)
  assert.equal(nameEvents(p).length, 0, 'chưa biết danh sách ẩn thì không phát ảnh')
  p.hide([FOUR[3]]); await pause(10)
  const sent = JSON.parse(JSON.stringify(nameEvents(p)))
  assert.deepEqual(sent.flatMap(event => event.names).map(row => [row.threadId, row.isGroup, row.name, row.avatar]).sort(), [['222222223', true, '', group], [FOUR[0], false, '', person('ban')], [FOUR[1], false, '', person('ho-so')]].sort())
  assert.deepEqual(sent[0].anhBo, ['anh-la.example.com'])
  assert.doesNotMatch(JSON.stringify(p.events), /ANH-AN|NGUOI-LA|bi-mat/)
  // Ảnh đang hiện trong danh sách là ảnh mới nhất: thắng ảnh cũ trong dữ liệu trang.
  p.doc.querySelectorAll = selector => selector === '[anim-data-id]' ? namedRows([[FOUR[0], 'Chị Mai', [person('dang-hien')]]]) : []
  p.hide([FOUR[3], '990000001']); await pause(10)
  const last = JSON.parse(JSON.stringify(nameEvents(p).at(-1))).names.filter(row => row.threadId === FOUR[0])
  assert.deepEqual(last.map(row => row.avatar), [person('dang-hien')])
})
test('1.15.1: đổi tài khoản Zalo thì bỏ ảnh đã nhận của tài khoản cũ', async () => {
  const chats = () => convStore(FOUR.map(userId => ({ userId, isGroup: false })))
  const p = makePage({ indexedDB: fakeIdb({ zdb_me: chats(), zdb_khac: chats() }).idb, panelClock: true }), photo = n => `https://s120-ava-talk.zadn.vn/${n}.jpg`
  p.doc.querySelectorAll = () => []
  p.login('me')
  panelParse(p, { data: [{ userId: FOUR[0], isFr: 1, avatar: photo('ANH-CU') }, { userId: FOUR[2], isFr: 1, avatar: 'https://may-chu-cu.example.com/a.jpg' }] })
  p.login('khac')
  panelParse(p, { data: [{ userId: FOUR[1], isFr: 1, avatar: photo('anh-moi') }] })
  listCmd(p, 'khac'); await pause(60)
  p.hide([]); await pause(10)
  const sent = JSON.parse(JSON.stringify(nameEvents(p)))
  assert.deepEqual(sent.flatMap(event => event.names).map(row => [row.threadId, row.avatar]), [[FOUR[1], photo('anh-moi')]])
  assert.doesNotMatch(JSON.stringify(p.events), /ANH-CU|may-chu-cu/)
})
test('1.9.9: tên tài khoản lấy từ gói phiên khi hồ sơ chưa có tên, và không theo sang tài khoản khác', () => {
  const p = makePage(); p.login('me')
  panelParse(p, { data: { info: { avatar: 'x', name: 'Tên của tôi' }, logged: true, session_chat_valid: true } })
  assert.equal(p.events.filter(e => e.kind === 'account').at(-1).name, 'Tên của tôi')
  p.login('khac')
  assert.deepEqual(p.events.filter(e => e.kind === 'account').at(-1), { kind: 'account', uid: 'khac', name: '', fromLogin: true })
})
test('1.9.9: danh sách trong trình duyệt còn trống thì lệnh list sau đọc lại', async () => {
  const stores = { zdb_me: convStore([]) }
  const p = makePage({ indexedDB: fakeIdb(stores).idb, panelClock: true }); p.login('me'); p.hide([])
  listCmd(p); await pause(60)
  stores.zdb_me = convStore(FOUR.map(userId => ({ userId, isGroup: false })))
  listCmd(p); await pause(60)
  p.click(namedRows(FOUR.map(id => [id, '']))[0])
  assert.deepEqual(openEvents(p).at(-1).chat, { threadId: FOUR[0], isGroup: false })
})

// ── 1.10.0: thành viên của một nhóm ──
const MEMBER_INFO = { totalMember: 4, creatorId: '900', adminIds: [], setting: { lockViewMember: 0 }, memVerList: ['me_1', '9101_5', '9102_0', '9103_0'], currentMems: [{ id: '9101', dName: ' Lan  Anh ', avt: 'ANH' }], hasMoreMember: 0 }
const memberWorld = (info, profiles = {}, code = 0) => {
  const w = friendWorld(url => url.includes('getmg-v2') ? { error_code: code, data: code ? null : { gridInfoMap: { 1001: info } } } : { error_code: 0, data: { profiles } })
  return { ...w, members: (ids = [], groupId = '1001') => w.call('group-members', { groupId, ids }, {}) }
}
const memberParams = async (w, i) => JSON.parse(await w.p.core.aesDecode(KEY, w.p.fetches[i].init.body.get('params')))

test('group-members: hỏi đúng một nhóm rồi hỏi tên đúng người, bỏ chính mình và mọi trường khác', async () => {
  const w = memberWorld(MEMBER_INFO, { 9102: { displayName: 'Bình', avatar: 'ANH', phoneNumber: '84900000000' }, 9999: { displayName: 'Người lạ' } })
  const list = await w.members()
  assert.equal(list.reason, 'da-gui')
  assert.deepEqual(JSON.parse(JSON.stringify(list.nguoiNhom)), { ds: [{ id: '9101', ten: 'Lan Anh' }, { id: '9102', ten: '' }, { id: '9103', ten: '' }], thieu: false })
  assert.equal(new URL(w.p.fetches[0].url).pathname, '/api/group/getmg-v2')
  assert.deepEqual(Object.keys(JSON.parse((await memberParams(w, 0)).gridVerMap)), ['1001'])
  assert.equal((await w.members(['9102', '9103'])).reason, 'qua-som')
  w.p.fake.mono += 16000; w.p.fake.wall += 16000
  const names = await w.members(['9102', '9103'])
  assert.deepEqual(JSON.parse(JSON.stringify(names.nguoiNhom.ds)), [{ id: '9102', ten: 'Bình' }, { id: '9103', ten: '' }])
  const url = new URL(w.p.fetches[1].url)
  assert.equal(url.origin + url.pathname, 'https://pr.zalo.me/api/social/group/members')
  assert.deepEqual(await memberParams(w, 1), { friend_pversion_map: ['9102_0', '9103_0'] })
  assert.doesNotMatch(JSON.stringify([list, names]), /ANH"|84900000000|Người lạ|IMEI-1234/)
  assert.ok(!JSON.stringify(list).includes(KEY))
})

test('group-members: nhóm khoá xem không để lọt mã, tên hay số người ra khỏi trang', async () => {
  const locked = { ...MEMBER_INFO, setting: { lockViewMember: 1 } }
  const { setting, ...noSetting } = MEMBER_INFO
  for (const info of [locked, noSetting, { ...MEMBER_INFO, setting: {} }, { ...locked, creatorId: undefined }, { ...locked, adminIds: undefined }]) {
    const w = memberWorld(info), answer = await w.members()
    assert.deepEqual(JSON.parse(JSON.stringify(answer.nguoiNhom)), { khoa: true })
    assert.doesNotMatch(JSON.stringify([answer, w.p.events]), /910[123]|Lan Anh/)
  }
  for (const extra of [{ creatorId: 'me' }, { adminIds: ['me'] }]) assert.equal((await memberWorld({ ...locked, ...extra }).members()).nguoiNhom.ds.length, 3)
})

test('group-members: chat ẩn không phát hoặc bị bỏ khỏi danh sách; lệnh sai dạng không phát', async () => {
  const w = memberWorld(MEMBER_INFO); w.p.hide(['9102'])
  const answer = await w.members()
  assert.deepEqual(answer.nguoiNhom.ds.map(row => row.id).join(), '9101,9103'); assert.equal(answer.nguoiNhom.thieu, true)
  w.p.fake.mono += 16000; w.p.fake.wall += 16000
  assert.equal((await w.members(['9102'])).reason, 'chat-an')
  w.p.hide(['g1001']); assert.equal((await w.members()).reason, 'chat-an')
  assert.equal(w.p.fetches.length, 1)
  const q = memberWorld(MEMBER_INFO)
  for (const [ids, group] of [[['abc']], [Array.from({ length: 51 }, (_, i) => String(9200 + i))], [[], 'abc'], [[], '']]) assert.equal((await q.members(ids, group)).reason, 'sai-lenh', JSON.stringify([ids.length, group]))
  assert.equal(q.p.fetches.length, 0)
})

test('group-members: Zalo báo hết phạm vi của nhóm thì chỉ là không có nhóm này', async () => {
  for (const code of [10002, -69]) { const answer = await memberWorld(MEMBER_INFO, {}, code).members(); assert.equal(answer.ok, true); assert.deepEqual(JSON.parse(JSON.stringify(answer.nguoiNhom)), { khongCo: true }) }
  assert.equal((await memberWorld(MEMBER_INFO, {}, 114).members()).ok, false)
})

test('friend: mời từ danh sách thành viên mang nguồn nhóm; mã nhóm lạ thì không phát', async () => {
  const w = friendWorld(() => ({ error_code: 0, data: '' }))
  assert.equal((await w.call('friend-request', { groupId: '1001' })).friendResult, 'invited')
  const { reqsrc, srcParams } = JSON.parse(await w.p.core.aesDecode(KEY, w.p.fetches[0].init.body.get('params')))
  assert.deepEqual({ reqsrc, srcParams }, { reqsrc: 21, srcParams: '{"groupid":"1001"}' })
  assert.equal((await w.call('friend-request', { groupId: 'abc' })).reason, 'sai-lenh'); assert.equal(w.p.fetches.length, 1)
})

// ── 1.13.0: danh sách bạn bè ──
const contactWorld = (rows, code = 0) => { const w = friendWorld(() => ({ error_code: code, data: code ? null : rows })); return { ...w, contacts: () => w.call('contact-list', { itemId: undefined }, {}) } }
const flagEvents = p => p.events.filter(e => e.kind === 'friend-flags')
test('contact-list: một lời gọi GET, chỉ mã người ra khỏi trang; bỏ chính mình và chat ẩn', async () => {
  const w = contactWorld([{ userId: '9101', isFr: 1, displayName: 'Lan', phoneNumber: '84900000000' }, { userId: '9102', isFr: 1 }, { userId: '9103', isFr: 0 }, { userId: '9104' }, { userId: 'me', isFr: 1 }]); w.p.hide(['9102'])
  const answer = await w.contacts()
  assert.equal(answer.reason, 'da-gui')
  assert.deepEqual(JSON.parse(JSON.stringify(answer.banBe)), { ds: ['9101', '9104'], du: false }, 'có bạn thuộc chat ẩn thì không nói là đủ')
  const [{ url, init }] = w.p.fetches, at = new URL(url)
  assert.equal(at.origin + at.pathname, 'https://pr.zalo.me/api/social/friend/getfriends'); assert.equal(init.method, 'GET'); assert.equal(init.body, undefined)
  const params = JSON.parse(await w.p.core.aesDecode(KEY, at.searchParams.get('params')))
  assert.deepEqual([params.page, params.count, params.incInvalid], [1, 20000, 1])
  assert.doesNotMatch(JSON.stringify([answer, w.p.events.filter(e => e.kind !== 'hidden')]), /Lan|84900000000|IMEI-1234|"9102"/)
})
test('contact-list: dữ liệu lạ và mã lỗi đều không có danh sách', async () => {
  assert.equal((await contactWorld({ la: 1 }).contacts()).reason, 'sai-du-lieu')
  const refused = await contactWorld([], 114).contacts()
  assert.deepEqual([refused.reason, refused.errorCode], ['loi-zalo', 114]); assert.equal(refused.banBe, undefined)
  assert.deepEqual(JSON.parse(JSON.stringify((await contactWorld([]).contacts()).banBe)), { ds: [], du: false })
  assert.equal((await contactWorld([{ userId: '9101', isFr: 1 }, { userId: 'me' }]).contacts()).banBe.du, true)
})
test('friend-flags: chưa biết chat ẩn thì giữ trong trang; biết rồi mới phát, không có người ẩn, chỉ mã và cờ', () => {
  const p = makePage(); p.login('me')
  panelParse(p, { error_code: 0, data: { changed_profiles: { '9101_0': { userId: '9101', isFr: 1, displayName: 'Lan' }, 9102: { isFr: 0 }, 9103: { isFr: 1 }, 9104: { displayName: 'không có cờ' } } } })
  assert.equal(flagEvents(p).length, 0)
  p.hide(['9103']); panelParse(p, { data: { unchanged_profiles: { 9105: { isFr: 1 } } } })
  assert.deepEqual(flagEvents(p).flatMap(e => JSON.parse(JSON.stringify(e.flags))).sort((a, b) => a.id - b.id), [{ id: '9101', friend: true }, { id: '9102', friend: false }, { id: '9105', friend: true }])
  assert.doesNotMatch(JSON.stringify(flagEvents(p)), /Lan|9103|9104/)
})

const groupListWorld = (data, code = 0) => { const w = friendWorld(() => ({ error_code: code, data })); return { ...w, list: () => w.call('group-list', { itemId: undefined }, {}) } }
test('1.16.0 group-list: một lời gọi GET đúng địa chỉ, chỉ mã nhóm ra khỏi trang, bỏ nhóm ẩn', async () => {
  const w = groupListWorld({ version: '1', gridVerMap: { 9201: '1', 9202: '2', 'la-ma': '3' } }); w.p.hide(['9202'])
  const answer = await w.list()
  assert.deepEqual(JSON.parse(JSON.stringify(answer.nhomCu)), { ds: ['9201'] })
  assert.equal(w.p.fetches.length, 1)
  const [{ url, init }] = w.p.fetches, at = new URL(url)
  assert.equal(at.origin + at.pathname, 'https://gp.zalo.me/api/group/getlg/v4'); assert.equal(init.method, 'GET'); assert.equal(init.body, undefined)
  assert.deepEqual([...at.searchParams.keys()].sort(), ['zpw_type', 'zpw_ver'], 'không kèm imei hay khoá')
  assert.doesNotMatch(JSON.stringify(w.p.events.filter(event => event.kind !== 'hidden')), /9202|IMEI-1234/)
})
test('1.16.0 group-list: mã lỗi và dữ liệu lạ đều không có danh sách; chưa có socket thì không xin tin cũ', async () => {
  const refused = await groupListWorld(null, 221).list()
  assert.deepEqual([refused.ok, refused.errorCode, 'nhomCu' in refused], [false, 221, false])
  for (const data of [{}, { gridVerMap: [] }, { gridVerMap: { x: 1 } }]) { const odd = await groupListWorld(data).list(); assert.deepEqual([odd.ok, 'nhomCu' in odd], [false, false], JSON.stringify(data)) }
  const w = groupListWorld({}), early = await w.call('old-messages', { itemId: undefined, cursor: null }, {})
  assert.deepEqual([early.ok, early.phase, early.reason, w.p.fetches.length], [false, 'truoc-phat', 'khong-co-khoa', 0])
})

// ── Gửi tin chữ (send-text). Mọi mã Zalo dưới đây là mã bịa. ──
const PEER = '700000000001', GROUP = '800000000002'
const SEND_MAP = { chat: ['https://c.zalo.me/x'], group: ['https://g.zalo.me'] }
const session = (page, data) => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data }))})`, page.sandbox)
const sendPage = (inner = () => ({ error_code: 0, data: { msgId: '123456789012345678' } }), options = {}) => {
  const hold = { wait: null }
  const page = makePage({ ...options, fetchImpl: options.fetchImpl ?? (async url => { await hold.wait; return new Response(JSON.stringify({ error_code: 0, data: await page.core.aesEncode(KEY, JSON.stringify(inner(String(url)))) })) }) })
  page.login('me'); session(page, { zpw_enk: KEY, zpw_service_map_v3: SEND_MAP }); page.hide([])
  return Object.assign(page, { hold })
}
let sendCount = 0
const sendPrep = async page => { const nonce = NONCE(20000 + ++sendCount); const ready = await page.run({ kind: 'prepare', task: 'send-text', nonce, uid: 'me' }); return { nonce, ready } }
const fireBody = (nonce, extra = {}) => ({ kind: 'fire', nonce, ttlMs: 10000, threadId: PEER, isGroup: false, text: 'Chào bạn', clientId: '1800000000001', ...extra })
const send = async (page, extra = {}) => { const { nonce, ready } = await sendPrep(page); assert.equal(ready.reason, 'san-sang'); return page.run(fireBody(nonce, extra)) }
const sentParams = async (page, at = 0) => JSON.parse(await page.core.aesDecode(KEY, page.fetches[at].init.body.get('params')))
const refused = (result, reason, note) => assert.deepEqual([result.ok, result.phase, result.reason], [false, 'truoc-phat', reason], note)

test('send-text: đúng địa chỉ và tham số cho cá nhân và nhóm', async () => {
  for (const [isGroup, threadId, address, params] of [
    [false, PEER, 'https://c.zalo.me/api/message/sms', { message: 'Chào bạn', clientId: 1800000000001, imei: 'IMEI-1234', ttl: 0, toid: PEER }],
    [true, GROUP, 'https://g.zalo.me/api/group/sendmsg', { message: 'Chào bạn', clientId: 1800000000001, ttl: 0, visibility: 0, grid: GROUP }],
    [true, `g${GROUP}`, 'https://g.zalo.me/api/group/sendmsg', { message: 'Chào bạn', clientId: 1800000000001, ttl: 0, visibility: 0, grid: GROUP }],
  ]) {
    const page = sendPage()
    const { nonce, ready } = await sendPrep(page)
    assert.equal(ready.reason, 'san-sang'); assert.equal(page.fetches.length, 0, 'prepare không gọi mạng')
    const fired = await page.run(fireBody(nonce, { isGroup, threadId }))
    assert.deepEqual([fired.ok, fired.phase, fired.reason, fired.msgId], [true, 'sau-phat', 'da-gui', '123456789012345678'])
    assert.equal(page.fetches.length, 1)
    const { url, init } = page.fetches[0], sent = new URL(url)
    assert.equal(sent.origin + sent.pathname, address)
    assert.deepEqual(Object.fromEntries(sent.searchParams), { nretry: '0', zpw_ver: '645', zpw_type: '30' })
    assert.deepEqual([init.method, init.credentials, init.redirect, init.cache], ['POST', 'include', 'error', 'no-store'])
    assert.deepEqual(await sentParams(page), params)
  }
})

test('send-text: chữ có dấu, biểu tượng, xuống dòng tới Zalo nguyên văn; 2.001 ký tự không phát', async () => {
  const text = 'Tiếng Việt: ữ ẫ đ\nDòng 2 "nháy" \\ & = +\r\n\t👨‍👩‍👧 🎉'
  const page = sendPage()
  assert.equal((await send(page, { text })).reason, 'da-gui')
  assert.equal((await sentParams(page)).message, text)
  assert.equal((await send(page, { text: 'a'.repeat(2000) })).reason, 'da-gui')
  assert.equal((await sentParams(page, 1)).message.length, 2000)
  for (const bad of ['a'.repeat(2001), '', ' \n\t ', null, 5]) refused(await send(page, { text: bad }), 'sai-lenh', String(bad).slice(0, 10))
  assert.equal(page.fetches.length, 2)
})

test('send-text: mã chat, loại chat, clientId sai dạng hoặc gửi cho chính mình thì không phát', async () => {
  const page = sendPage()
  for (const extra of [{ threadId: 'abc' }, { threadId: '' }, { threadId: 700000000001 }, { threadId: `g${PEER}` }, { isGroup: true, threadId: 'gg1' }, { isGroup: 'false' }, { isGroup: undefined }, { clientId: '' }, { clientId: '12a' }, { clientId: 12 }, { clientId: undefined }, { phone: '+84901234567' }, { message: 'x' }]) refused(await send(page, extra), 'sai-lenh', JSON.stringify(extra))
  const own = sendPage(); own.login('900000000009'); session(own, { zpw_enk: KEY, zpw_service_map_v3: SEND_MAP }); own.hide([])
  const nonce = NONCE(20999)
  assert.equal((await own.run({ kind: 'prepare', task: 'send-text', nonce, uid: '900000000009' })).reason, 'san-sang')
  refused(await own.run(fireBody(nonce, { threadId: '900000000009' })), 'sai-lenh')
  assert.equal(page.fetches.length + own.fetches.length, 0)
})

test('send-text: quá hạn theo từng đồng hồ thì không phát', async () => {
  for (const clock of ['mono', 'wall']) {
    const before = sendPage(), first = await sendPrep(before)
    before.fake[clock] += 9001
    refused(await before.run(fireBody(first.nonce)), 'het-han', `${clock} trước fire`)
    // Quá hạn trong lúc đang mã hoá: lần kiểm lại ngay trước lời gọi phải chặn.
    const during = sendPage(), second = await sendPrep(during)
    const id = during.command(fireBody(second.nonce)); during.fake[clock] += 9001
    refused(await during.result(id), 'het-han', `${clock} lúc mã hoá`)
    assert.equal(before.fetches.length + during.fetches.length, 0, clock)
    const edge = sendPage(), third = await sendPrep(edge)
    edge.fake[clock] += 9000
    assert.equal((await edge.run(fireBody(third.nonce))).reason, 'da-gui', `${clock} đúng 9 giây`)
  }
})

test('send-text: đổi tài khoản, tab thứ hai, chat vừa ẩn sau prepare thì không phát', async () => {
  const changes = [
    ['khac-tai-khoan', page => { page.login('other'); session(page, { zpw_enk: KEY, zpw_service_map_v3: SEND_MAP }) }, {}], // trước fire thì bản chuẩn bị đã bị bỏ cùng tài khoản cũ
    ['chat-an', page => page.hide([PEER]), {}],
    ['chat-an', page => page.hide([`g${GROUP}`]), { isGroup: true, threadId: GROUP }],
    ['chat-an', page => page.hide([GROUP]), { isGroup: true, threadId: `g${GROUP}` }],
    ['nhieu-tab', null, {}],
  ]
  for (const [reason, change, extra] of changes) for (const during of [false, true]) {
    const browser = `gui-${reason}-${++sendCount}`
    const page = sendPage(undefined, { browser })
    const { nonce, ready } = await sendPrep(page)
    assert.equal(ready.reason, 'san-sang')
    let id
    if (change) {
      if (during) id = page.command(fireBody(nonce, extra))
      change(page)
    } else { // tab thứ hai: tin của nó tới bất đồng bộ nên lúc mã hoá phải giữ lời gọi mã hoá lại
      let release
      if (during) {
        const real = page.core.aesEncode, gate = new Promise(resolve => { release = resolve })
        page.core.aesEncode = async (...args) => { await gate; return real(...args) }
        id = page.command(fireBody(nonce, extra))
      }
      makePage({ browser })
      await pause(50)
      release?.()
    }
    refused(id ? await page.result(id) : await page.run(fireBody(nonce, extra)), reason === 'khac-tai-khoan' && !during ? 'khac-ban-chuan-bi' : reason, `${reason} during=${during}`)
    assert.equal(page.fetches.length, 0, `${reason} during=${during}`)
  }
})

test('send-text: một mã chỉ phát một lần', async () => {
  const page = sendPage(), { nonce } = await sendPrep(page)
  const first = page.command(fireBody(nonce)), second = page.command(fireBody(nonce))
  assert.equal((await page.result(first)).reason, 'da-gui')
  refused(await page.result(second), 'khac-ban-chuan-bi')
  refused(await page.run(fireBody(nonce)), 'khac-ban-chuan-bi')
  refused((await page.run({ kind: 'prepare', task: 'send-text', nonce, uid: 'me' })), 'da-dung')
  assert.equal(page.fetches.length, 1)
})

test('send-text: không bị chặn 15 giây và không làm việc khác bị chặn', async () => {
  const names = () => ({ error_code: 0, data: { gridInfoMap: {}, msgId: '5' } })
  const page = sendPage(names)
  page.fake.wall = Date.parse('2026-12-22T18:00:00Z') // 1 giờ sáng giờ Việt Nam: không có giới hạn giờ
  const job = async n => { const ready = await page.run({ kind: 'prepare', task: 'group-names', nonce: NONCE(n), uid: 'me', ids: ['123'] }); return ready.ok ? page.run({ kind: 'fire', nonce: NONCE(n), ttlMs: 10000 }) : ready }
  assert.equal((await job(1)).reason, 'da-gui')
  assert.equal((await send(page)).reason, 'da-gui', 'ngay sau việc khác')
  assert.equal((await send(page)).reason, 'da-gui', 'hai tin liền nhau')
  page.fake.mono += 15000
  assert.equal((await job(2)).reason, 'da-gui', 'việc khác chỉ tính từ việc khác gần nhất')
  assert.equal((await job(3)).reason, 'qua-som')
  // Tin vừa gửi không đẩy lùi mốc của việc khác.
  page.fake.mono += 14000; await send(page); page.fake.mono += 1000
  assert.equal((await job(4)).reason, 'da-gui')
})

test('send-text: đang gửi thì việc khác bị chặn, đang có lời gọi khác thì không gửi chen', async () => {
  const page = sendPage(); let release
  page.hold.wait = new Promise(resolve => { release = resolve })
  const { nonce } = await sendPrep(page)
  const id = page.command(fireBody(nonce))
  await pause(20)
  refused((await page.run({ kind: 'prepare', task: 'group-names', nonce: NONCE(1), uid: 'me', ids: ['123'] })), 'dang-chay')
  refused((await sendPrep(page)).ready, 'dang-chay')
  assert.equal((await page.run({ kind: 'send-ready', uid: 'me' })).reason, 'san-sang', 'đang bận vẫn là máy sẵn sàng')
  release()
  assert.equal((await page.result(id)).reason, 'da-gui')
  assert.equal((await sendPrep(page)).ready.reason, 'san-sang')
})

test('send-text: msgId chuỗi, số an toàn; số quá lớn, thiếu, sai dạng thì không rõ', async () => {
  const run = async inner => { const page = sendPage(() => inner); const result = await send(page); return { result, verdict: page.core.classifySend(result) } }
  for (const [msgId, want] of [['1', '1'], ['9'.repeat(30), '9'.repeat(30)], [7316203948576, '7316203948576']]) {
    for (const inner of [{ error_code: 0, data: { msgId } }, { msgId }]) assert.deepEqual({ ...(await run(inner)).verdict }, { outcome: 'sent', msgId: want })
  }
  for (const inner of [{ error_code: 0, data: { msgId: 2 ** 60 } }, { error_code: 0, data: {} }, { error_code: 0, data: null }, { data: { msgId: '0' } }, { data: { msgId: 0 } }, { data: { msgId: '012' } }, { data: { msgId: -5 } }, { data: { msgId: 1.5 } }, { data: { msgId: '12a' } }, { data: { msgId: '1'.repeat(31) } }]) {
    const { result, verdict } = await run(inner)
    assert.deepEqual([result.ok, result.phase, result.reason, result.msgId], [false, 'sau-phat', 'sai-du-lieu', undefined], JSON.stringify(inner))
    assert.deepEqual({ ...verdict }, { outcome: 'unknown' })
  }
})

test('send-text: mã lỗi ở lớp ngoài và lớp trong', async () => {
  const outer = sendPage(undefined, { fetchImpl: async () => new Response(JSON.stringify({ error_code: 221, error_message: 'chữ lỗi của Zalo' })) })
  const inner = sendPage(() => ({ error_code: -201, error_message: 'chữ lỗi của Zalo', data: null }))
  for (const [page, code] of [[outer, 221], [inner, -201]]) {
    const result = await send(page)
    assert.deepEqual([result.ok, result.phase, result.reason, result.errorCode], [false, 'sau-phat', 'loi-zalo', code])
    assert.deepEqual({ ...page.core.classifySend(result) }, { outcome: 'zalo-error', errorCode: code })
    assert.doesNotMatch(JSON.stringify(page.events), /chữ lỗi/)
    assert.equal(page.fetches.length, 1, 'không tự gọi lại')
  }
})

test('send-text: mất mạng, hết 15 giây, không giải mã được', async () => {
  const cases = {
    'loi-mang': [() => Promise.reject(new Error('x')), async () => new Response('', { status: 500 }), () => { throw new Error('x') }],
    'loi-giai-ma': [async () => new Response('không phải JSON'), async () => new Response(JSON.stringify({ error_code: 0, data: 'AAAA' }))],
    'sai-du-lieu': [async () => new Response('{}'), async () => new Response(JSON.stringify({ error_code: 0 }))],
  }
  for (const [reason, impls] of Object.entries(cases)) for (const fetchImpl of impls) {
    const page = sendPage(undefined, { fetchImpl })
    const result = await send(page)
    assert.deepEqual([result.phase, result.reason], ['sau-phat', reason])
    assert.deepEqual({ ...page.core.classifySend(result) }, { outcome: 'unknown' })
    assert.equal(page.fetches.length, 1)
  }
  // Hạn 15 giây: hẹn giờ của hook chạy trên đồng hồ giả.
  const page = sendPage(undefined, { fetchImpl: (url, init) => new Promise((_, reject) => init.signal.addEventListener('abort', () => reject(new Error('abort')))) })
  const timers = [], real = page.sandbox.setTimeout
  page.sandbox.setTimeout = (fn, ms) => ms === 15000 ? timers.push(fn) : real(fn, ms)
  const { nonce } = await sendPrep(page)
  const id = page.command(fireBody(nonce))
  await pause(20)
  assert.equal(timers.length, 1); timers[0]()
  assert.equal((await page.result(id)).reason, 'loi-mang')
})

test('send-ready: thiếu từng điều kiện thì chưa sẵn sàng', async () => {
  const ask = async (page, uid = 'me') => { const r = await page.run({ kind: 'send-ready', uid }); assert.equal(page.fetches.length, 0); return r.reason }
  const bare = data => { const page = makePage(); session(page, { uid: 'me', ...data }); page.hide([]); return page }
  assert.equal(await ask(bare({ zpw_enk: KEY, zpw_service_map_v3: SEND_MAP })), 'san-sang')
  assert.equal(await ask(bare({ zpw_enk: 'khoá hỏng', zpw_service_map_v3: SEND_MAP })), 'khong-co-khoa')
  assert.equal(await ask(bare({ zpw_enk: KEY, zpw_service_map_v3: { group: SEND_MAP.group } })), 'khong-co-dia-chi', 'thiếu dịch vụ chat')
  assert.equal(await ask(bare({ zpw_enk: KEY, zpw_service_map_v3: { chat: SEND_MAP.chat } })), 'khong-co-dia-chi', 'thiếu dịch vụ nhóm')
  assert.equal(await ask(bare({ zpw_enk: KEY, zpw_service_map_v3: { ...SEND_MAP, chat: ['https://chat.example.com'] } })), 'khong-co-dia-chi', 'địa chỉ không phải Zalo')
  for (const [query, reason] of [['zpw_ver=645&zpw_type=30', 'khong-co-imei'], ['imei=IMEI-1234', 'khong-ro-phien-ban']]) {
    const page = sendPage()
    page.sandbox.performance.getEntriesByType = () => [{ name: `https://wpa.chat.zalo.me/api/login/getServerInfo?${query}` }]
    assert.equal(await ask(page), reason)
  }
  const unknownHidden = makePage(); session(unknownHidden, { uid: 'me', zpw_enk: KEY, zpw_service_map_v3: SEND_MAP })
  assert.equal(await ask(unknownHidden), 'chua-biet-chat-an')
  assert.equal(await ask(sendPage(), 'other'), 'khac-tai-khoan')
  assert.equal(await ask(sendPage(), ''), 'khac-tai-khoan')
  const two = sendPage(undefined, { browser: 'gui-hai-tab' }); makePage({ browser: 'gui-hai-tab' }); await pause(50)
  assert.equal(await ask(two), 'nhieu-tab')
  // Hỏi sẵn sàng không đụng bản chuẩn bị đang giữ.
  const page = sendPage(), { nonce } = await sendPrep(page)
  await page.run({ kind: 'send-ready', uid: 'me' })
  assert.equal((await page.run(fireBody(nonce))).reason, 'da-gui')
})

class FakeSocket extends EventTarget {
  readyState = 1
  send() {}
}
const frame = (cmd, subCmd, body) => { const json = Buffer.from(body === undefined ? '' : JSON.stringify(body)); return new Uint8Array([1, cmd & 255, cmd >> 8, subCmd, ...json]) }
const openSocket = async page => {
  const socket = vm.runInContext('new WebSocket()', page.sandbox)
  socket.dispatchEvent(new MessageEvent('message', { data: frame(1, 1, { key: KEY }) }))
  await pause(10)
  return socket
}
const closeSocket = async (socket, code) => { socket.dispatchEvent(Object.assign(new Event('close'), { code })); await pause(10) }
const packet = async (socket, data) => { socket.dispatchEvent(new MessageEvent('message', { data })); await pause(10) }

test('phiên bị ngắt: đóng 3000, 3003 hoặc gói 3000; đóng 1006 thì không; socket mới thì hết', async () => {
  const ready = async page => (await page.run({ kind: 'send-ready', uid: 'me' })).reason
  const cuts = { 'đóng 3000': s => closeSocket(s, 3000), 'đóng 3003': s => closeSocket(s, 3003), 'gói 3000': s => packet(s, frame(3000, 0, {})), 'gói 3000 rỗng': s => packet(s, frame(3000, 0)) }
  for (const [name, cut] of Object.entries(cuts)) {
    const page = sendPage(undefined, { Socket: FakeSocket })
    const socket = await openSocket(page)
    assert.equal(await ready(page), 'san-sang', name)
    const { nonce } = await sendPrep(page)
    await cut(socket)
    assert.equal(await ready(page), 'phien-bi-ngat', name)
    refused(await page.run(fireBody(nonce)), 'phien-bi-ngat', name)
    refused((await sendPrep(page)).ready, 'phien-bi-ngat', name)
    assert.equal((await page.run({ kind: 'prepare', task: 'group-names', nonce: NONCE(1), uid: 'me', ids: ['123'] })).reason, 'san-sang', 'việc khác như cũ')
    assert.equal(page.fetches.length, 0)
    await openSocket(page)
    assert.equal(await ready(page), 'san-sang', `${name}: socket mới`)
  }
  const page = sendPage(undefined, { Socket: FakeSocket })
  const first = await openSocket(page)
  await closeSocket(first, 1006); await closeSocket(first, 1000)
  assert.equal(await ready(page), 'san-sang', 'đứt mạng thường')
  const second = await openSocket(page)
  await closeSocket(first, 3000); await packet(first, frame(3000, 0, {}))
  assert.equal(await ready(page), 'san-sang', 'socket cũ không còn giữ khoá')
  // Ngắt đúng lúc đang mã hoá.
  const { nonce } = await sendPrep(page)
  let release; const real = page.core.aesEncode, gate = new Promise(resolve => { release = resolve })
  page.core.aesEncode = async (...args) => { await gate; return real(...args) }
  const id = page.command(fireBody(nonce))
  await closeSocket(second, 3000); release()
  refused(await page.result(id), 'phien-bi-ngat')
  assert.equal(page.fetches.length, 0)
})

test('send-text: sự kiện và kết quả không chứa chữ, mã người nhận hay mã thiết bị', async () => {
  for (const inner of [{ error_code: 0, data: { msgId: '42' } }, { error_code: 5 }, { data: {} }]) {
    const page = sendPage(() => inner)
    await send(page, { text: 'nội dung riêng tư' })
    await send(page, { isGroup: true, threadId: GROUP, text: 'nội dung riêng tư' })
    page.hide([PEER]); await send(page, { text: 'nội dung riêng tư' })
    const events = JSON.stringify(page.events.filter(e => e.kind !== 'hidden'))
    for (const secret of ['nội dung riêng tư', PEER, GROUP, 'IMEI-1234', KEY]) assert.ok(!events.includes(secret), `lộ ${secret}`)
  }
})

test('send-text qua cầu nối thật: chỉ chuyển trường đã biết, đúng tài liệu, trả msgId', async () => {
  const page = sendPage(), bridge = makeBridge(page); bridge.ready()
  const { docId } = await bridge.probe()
  const ready = await bridge.ask({ type: 'send-ready', uid: 'me', la: 'x' })
  assert.deepEqual([ready.ok, ready.reason], [true, 'san-sang'])
  const nonce = NONCE(30001)
  assert.equal((await bridge.ask({ type: 'prepare', task: 'send-text', nonce, uid: 'me' })).reason, 'san-sang')
  const fire = { type: 'fire', nonce, ttlMs: 10000, threadId: PEER, isGroup: false, text: 'x'.repeat(2000), clientId: '1800000000001', la: 'x' }
  refused(await bridge.ask({ ...fire, expectDocId: 'doc-cu' }), 'khac-ban-chuan-bi')
  const sent = await bridge.ask({ ...fire, expectDocId: docId })
  assert.deepEqual({ ...sent, docId: '' }, { ok: true, phase: 'sau-phat', reason: 'da-gui', docId: '', count: 0, msgId: '123456789012345678' })
  assert.deepEqual(bridge.toHook.map(c => c.kind), ['send-ready', 'prepare', 'fire'])
  assert.ok(bridge.toHook.every(c => !('la' in c) && !('expectDocId' in c)))
  assert.deepEqual(Object.keys(bridge.toHook[2]).sort(), ['clientId', 'id', 'isGroup', 'kind', 'nonce', 'text', 'threadId', 'ttlMs'])
  // Trường quá dài hoặc sai kiểu bị bỏ ở cầu nối nên trang từ chối; không cắt chữ.
  for (const [n, bad] of [{ text: 'x'.repeat(2001) }, { threadId: '7'.repeat(41) }, { clientId: '1'.repeat(31) }, { isGroup: 'no' }].entries()) {
    const next = NONCE(30010 + n)
    await bridge.ask({ type: 'prepare', task: 'send-text', nonce: next, uid: 'me' })
    refused(await bridge.ask({ ...fire, expectDocId: docId, nonce: next, ...bad }), 'sai-lenh', JSON.stringify(bad).slice(0, 30))
  }
  assert.equal(page.fetches.length, 1)
})

test('bridge: msgId chỉ đi qua khi đúng dạng và lời gọi đã thành công', async () => {
  const b = makeBridge(); b.ready()
  const { docId } = await b.probe()
  const reply = async data => {
    const pending = b.ask({ type: 'fire', expectDocId: docId, nonce: NONCE(1), ttlMs: 10000, threadId: PEER, isGroup: false, text: 'a', clientId: '1' })
    b.doc.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'request-result', id: b.toHook.at(-1).id, ...data }) }))
    return pending
  }
  const ok = { ok: true, phase: 'sau-phat', reason: 'da-gui' }
  assert.equal((await reply({ ...ok, msgId: '42' })).msgId, '42')
  for (const msgId of ['0', '012', 42, '1'.repeat(31), 'x', null]) assert.ok(!('msgId' in await reply({ ...ok, msgId })), String(msgId))
  assert.ok(!('msgId' in await reply({ ok: false, phase: 'sau-phat', reason: 'loi-zalo', errorCode: 1, msgId: '42' })))
})

test('send-text: đã gọi Zalo mà code phía sau ném lỗi thì là không rõ, không phải chưa gửi', async () => {
  const page = sendPage(), { nonce } = await sendPrep(page)
  vm.runInContext("Promise.prototype.finally = () => { throw new Error('trang') }", page.sandbox)
  const result = await page.run(fireBody(nonce))
  assert.deepEqual([result.ok, result.phase, result.reason], [false, 'sau-phat', 'khong-ro'])
  assert.deepEqual({ ...page.core.classifySend(result) }, { outcome: 'unknown' })
  assert.equal(page.fetches.length, 1)
})

test('phiên bị ngắt: gói 3000 chỉ tính khi lệnh con là 0', async () => {
  for (const [subCmd, reason] of [[7, 'san-sang'], [1, 'san-sang'], [0, 'phien-bi-ngat']]) {
    const page = sendPage(undefined, { Socket: FakeSocket })
    await packet(await openSocket(page), frame(3000, subCmd, {}))
    assert.equal((await page.run({ kind: 'send-ready', uid: 'me' })).reason, reason, `lệnh con ${subCmd}`)
  }
})

test('send-text: khoá phiên đổi trong lúc mã hoá thì không phát', async () => {
  const page = sendPage(), { nonce } = await sendPrep(page)
  const id = page.command(fireBody(nonce))
  session(page, { zpw_enk: Buffer.from('fedcba9876543210fedcba9876543210').toString('base64'), zpw_service_map_v3: SEND_MAP })
  refused(await page.result(id), 'khac-ban-chuan-bi')
  assert.equal(page.fetches.length, 0)
})

test('send-text: mã người nhận có số 0 ở đầu không lách được chat ẩn hay tài khoản của mình', async () => {
  const page = sendPage(); page.hide([PEER, GROUP])
  for (const extra of [{ threadId: `0${PEER}` }, { isGroup: true, threadId: `0${GROUP}` }, { isGroup: true, threadId: `g0${GROUP}` }, { threadId: '0' }]) refused(await send(page, extra), 'sai-lenh', JSON.stringify(extra))
  const own = sendPage(); own.login('900000000009'); session(own, { zpw_enk: KEY, zpw_service_map_v3: SEND_MAP }); own.hide([])
  const nonce = NONCE(21999)
  await own.run({ kind: 'prepare', task: 'send-text', nonce, uid: '900000000009' })
  refused(await own.run(fireBody(nonce, { threadId: '0900000000009' })), 'sai-lenh')
  assert.equal(page.fetches.length + own.fetches.length, 0)
})

test('send-text: trường của phản hồi không đọc qua prototype trang đặt', async () => {
  for (const [field, value, inner, reason] of [
    ['msgId', "'999'", { data: {} }, 'sai-du-lieu'],
    ['data', "{ msgId: '999' }", {}, 'sai-du-lieu'],
    ['error', '5', { msgId: '42' }, 'da-gui'],
    ['error_code', '5', { msgId: '42' }, 'da-gui'],
  ]) {
    const page = sendPage(() => inner), { nonce } = await sendPrep(page)
    vm.runInContext(`Object.prototype.${field} = ${value}`, page.sandbox)
    assert.equal((await page.run(fireBody(nonce))).reason, reason, field)
  }
  // Lớp ngoài cũng vậy: phản hồi trống không thành thành công.
  const page = sendPage(undefined, { fetchImpl: async () => new Response('{}') }), { nonce } = await sendPrep(page)
  vm.runInContext("Object.prototype.error_code = 0; Object.prototype.data = { msgId: '999' }", page.sandbox)
  assert.equal((await page.run(fireBody(nonce))).reason, 'sai-du-lieu')
})

test('send-text: đồng hồ lùi thì không phát', async () => {
  for (const clock of ['mono', 'wall']) {
    const page = sendPage(), { nonce } = await sendPrep(page)
    page.fake[clock] -= 1
    refused(await page.run(fireBody(nonce)), 'het-han', clock)
    assert.equal(page.fetches.length, 0, clock)
  }
})

test('send-text: nửa cặp thay thế lẻ không làm hỏng và không đổi ký tự khác', async () => {
  const text = 'trước \ud800 giữa \udc00 sau 🎉', page = sendPage()
  assert.equal((await send(page, { text })).reason, 'da-gui')
  assert.equal((await sentParams(page)).message, text)
})

test('send-text: cầu nối từ chối fire không kèm mã tài liệu', async () => {
  const page = sendPage(), bridge = makeBridge(page); bridge.ready()
  const nonce = NONCE(31001)
  await bridge.ask({ type: 'prepare', task: 'send-text', nonce, uid: 'me' })
  const result = await bridge.ask({ type: 'fire', nonce, ttlMs: 10000, threadId: PEER, isGroup: false, text: 'a', clientId: '1' })
  refused(result, 'khac-ban-chuan-bi')
  assert.deepEqual({ ...page.core.classifySend(result) }, { outcome: 'not-sent', reason: 'chua-goi' })
  assert.deepEqual(bridge.toHook.map(c => c.kind), ['prepare'])
  assert.equal(page.fetches.length, 0)
})

// ── Gửi ảnh (1.18.0). Mọi mã, địa chỉ dưới đây là bịa. ──
const FILE_MAP = { ...SEND_MAP, file: ['https://f.zalo.me/x'] }
const UPLOADED = { finished: 1, photoId: '555666777', normalUrl: 'https://p.zdn.vn/n.jpg', hdUrl: 'https://p.zdn.vn/hd.jpg', thumbUrl: 'https://p.zdn.vn/t.jpg' }
/** `reply(số thứ tự)` là phản hồi của từng lần tải lên; mặc định chỉ phần cuối có mã ảnh. */
const photoPage = ({ chunk, reply = (n, total) => ({ error_code: 0, data: n === total ? UPLOADED : { finished: 0, photoId: '-1' } }), total = 1, map = FILE_MAP } = {}) => {
  const hold = { at: 0, wait: null }
  let uploads = 0
  const page = makePage({ fetchImpl: async url => {
    if (url.includes('/upload?')) { const n = ++uploads; if (hold.at === n) await hold.wait; const inner = reply(n, total); if (inner instanceof Error) throw inner; if (inner instanceof Response) return inner; return new Response(JSON.stringify({ error_code: 0, data: await page.core.aesEncode(KEY, JSON.stringify(inner)) })) }
    return new Response(JSON.stringify({ error_code: 0, data: await page.core.aesEncode(KEY, JSON.stringify({ error_code: 0, data: { msgId: '123456789012345678' } })) }))
  } })
  page.login('me'); session(page, { zpw_enk: KEY, zpw_service_map_v3: map, ...(chunk ? { settings: { features: { sharefile: { chunk_size_file: chunk } } } } : {}) }); page.hide([])
  return Object.assign(page, { hold })
}
const photoBytes = size => new Uint8Array(size).map((_, i) => i % 251)
const uploadBody = (nonce, bytes, extra = {}) => ({ kind: 'upload', nonce, ttlMs: 80000, threadId: PEER, isGroup: false, text: '', clientId: '1800000000001', photo: { extension: 'png', width: 640, height: 480, size: bytes.length }, data: Buffer.from(bytes).toString('base64'), ...extra })
const photoFire = (nonce, extra = {}) => fireBody(nonce, { ttlMs: 80000, text: '', photo: true, ...extra })
const kinds = page => page.fetches.map(({ url }) => new URL(url).pathname.split('/').at(-1))
const uploadParams = async (page, at) => JSON.parse(await page.core.aesDecode(KEY, new URL(page.fetches[at].url).searchParams.get('params')))

test('ảnh: nhiều phần đúng thứ tự và đúng nội dung, rồi đúng một lời gọi gửi (A12)', async () => {
  const bytes = photoBytes(65536 * 2 + 100)
  for (const [isGroup, threadId, kind, type, where] of [[false, PEER, 'message', '2', { toid: PEER }], [true, `g${GROUP}`, 'group', '11', { grid: GROUP }]]) {
    const page = photoPage({ chunk: 65536, total: 3 }), { nonce } = await sendPrep(page)
    const up = await page.run(uploadBody(nonce, bytes, { isGroup, threadId }))
    assert.deepEqual([up.ok, up.phase, up.reason], [true, 'truoc-phat', 'san-sang'])
    assert.deepEqual(kinds(page), ['upload', 'upload', 'upload'])
    const parts = []
    for (let i = 0; i < 3; i++) {
      const { url, init } = page.fetches[i], sent = new URL(url), file = init.body.get('chunkContent')
      assert.equal(sent.origin + sent.pathname, `https://f.zalo.me/api/${kind}/photo_original/upload`)
      assert.deepEqual([sent.searchParams.get('type'), sent.searchParams.get('zpw_ver'), sent.searchParams.get('zpw_type'), init.method, init.credentials], [type, '645', '30', 'POST', 'include'])
      assert.deepEqual(await uploadParams(page, i), { ...where, totalChunk: 3, fileName: 'image.png', clientId: 1800000000001, totalSize: bytes.length, imei: 'IMEI-1234', isE2EE: 0, jxl: 0, chunkId: i + 1 })
      parts.push(Buffer.from(await file.arrayBuffer()))
    }
    assert.ok(Buffer.concat(parts).equals(Buffer.from(bytes)))
    const fired = await page.run(photoFire(nonce, { isGroup, threadId, text: 'Mẫu mới' }))
    assert.deepEqual([fired.ok, fired.phase, fired.msgId, fired.photoUrl, fired.thumbUrl], [true, 'sau-phat', '123456789012345678', UPLOADED.normalUrl, UPLOADED.thumbUrl])
    assert.deepEqual(kinds(page), ['upload', 'upload', 'upload', 'send'])
    const sent = new URL(page.fetches[3].url)
    assert.deepEqual([sent.origin + sent.pathname, sent.searchParams.get('nretry')], [`https://f.zalo.me/api/${kind}/photo_original/send`, '0'])
    assert.deepEqual(await sentParams(page, 3), {
      photoId: '555666777', clientId: '1800000000001', desc: 'Mẫu mới', width: 640, height: 480, ...where, rawUrl: UPLOADED.normalUrl, hdUrl: UPLOADED.hdUrl, thumbUrl: UPLOADED.thumbUrl,
      ...(isGroup ? { oriUrl: UPLOADED.normalUrl } : { normalUrl: UPLOADED.normalUrl }), hdSize: String(bytes.length), zsource: -1, ttl: 0, jcp: '{"convertible":"jxl"}',
    })
    refused(await page.run(photoFire(nonce, { isGroup, threadId })), 'khac-ban-chuan-bi', 'một mã chỉ gửi một lần')
  }
})

test('ảnh: một phần hỏng thì dừng ngay, là "chưa gửi", và fire sau đó cũng không gửi (A13)', async () => {
  const bad = {
    'mất mạng': new Error('net'), 'HTTP 500': new Response('', { status: 500 }), 'lỗi Zalo': { error_code: 114, data: null }, 'sai dạng': { error_code: 0, data: 'x' }, 'không phải JSON': new Response('<html>'),
  }
  for (const [note, answer] of Object.entries(bad)) {
    const page = photoPage({ chunk: 65536, total: 3, reply: n => n === 2 ? answer : { error_code: 0, data: UPLOADED } }), { nonce } = await sendPrep(page)
    const up = await page.run(uploadBody(nonce, photoBytes(65536 * 3)))
    refused(up, 'loi-tai-anh', note)
    assert.equal(up.errorCode, note === 'lỗi Zalo' ? 114 : undefined, note)
    refused(await page.run(photoFire(nonce)), 'sai-lenh', note)
    assert.deepEqual(kinds(page), ['upload', 'upload'], note)
  }
  for (const data of [{ finished: 0, photoId: '-1' }, { ...UPLOADED, photoId: '-1' }, { ...UPLOADED, normalUrl: 'javascript:1' }, {}]) {
    const page = photoPage({ reply: () => ({ error_code: 0, data }) }), { nonce } = await sendPrep(page)
    refused(await page.run(uploadBody(nonce, photoBytes(50))), 'loi-tai-anh', JSON.stringify(data))
  }
  const noMap = photoPage({ map: SEND_MAP }), { nonce } = await sendPrep(noMap)
  refused(await noMap.run(uploadBody(nonce, photoBytes(50))), 'loi-tai-anh')
  assert.equal(noMap.fetches.length, 0)
})

test('ảnh: chat ẩn, đổi tài khoản, quá hạn, sai lệnh thì 0 lời gọi tải lên (A14)', async () => {
  const bytes = photoBytes(50)
  for (const [reason, change, extra] of [
    ['chat-an', page => page.hide([PEER])], ['chat-an', page => page.hide([`g${GROUP}`]), { isGroup: true, threadId: GROUP }],
    ['khac-ban-chuan-bi', page => { page.login('other'); session(page, { zpw_enk: KEY, zpw_service_map_v3: FILE_MAP }) }], ['het-han', page => { page.fake.mono += 79001 }],
    ['sai-lenh', () => {}, { data: 'AAAA' }], ['sai-lenh', () => {}, { photo: { extension: 'gif', width: 1, height: 1, size: 50 } }], ['sai-lenh', () => {}, { ttlMs: 90001 }], ['sai-lenh', () => {}, { text: 'a'.repeat(2001) }],
    ['khac-ban-chuan-bi', () => {}, { nonce: NONCE(29999) }],
  ]) {
    const page = photoPage(), { nonce } = await sendPrep(page)
    change(page)
    refused(await page.run(uploadBody(nonce, bytes, extra)), reason, JSON.stringify(extra ?? reason).slice(0, 60))
    assert.equal(page.fetches.length, 0, reason)
  }
})

test('ảnh: chat vừa ẩn hoặc đổi tài khoản giữa hai phần thì không tải tiếp và không gửi (A14)', async () => {
  for (const [reason, change] of [['chat-an', page => page.hide([PEER])], ['khac-ban-chuan-bi', page => { page.login('other'); session(page, { zpw_enk: KEY, zpw_service_map_v3: FILE_MAP }) }]]) {
    const page = photoPage({ chunk: 65536, total: 2 }), { nonce } = await sendPrep(page)
    let free; page.hold.at = 1; page.hold.wait = new Promise(resolve => { free = resolve })
    const id = page.command(uploadBody(nonce, photoBytes(65536 * 2)))
    await pause(30); change(page); free()
    refused(await page.result(id), reason)
    assert.equal((await page.run(photoFire(nonce))).phase, 'truoc-phat')
    assert.deepEqual(kinds(page), ['upload'])
  }
})

test('ảnh: fire chỉ gửi ảnh đã tải xong, tới đúng chat; chữ và ảnh không lẫn nhau (A14)', async () => {
  const uploadedPage = async () => { const page = photoPage(), { nonce } = await sendPrep(page); assert.equal((await page.run(uploadBody(nonce, photoBytes(50)))).ok, true); return { page, nonce } }
  for (const extra of [{ threadId: '700000000009' }, { isGroup: true }, { photo: undefined, text: 'Chào' }]) {
    const { page, nonce } = await uploadedPage()
    refused(await page.run(photoFire(nonce, extra)), 'sai-lenh', JSON.stringify(extra))
    assert.deepEqual(kinds(page), ['upload'])
  }
  const text = photoPage(), first = await sendPrep(text)
  refused(await text.run(photoFire(first.nonce)), 'sai-lenh', 'chưa tải lên')
  const { page, nonce } = await uploadedPage()
  page.hide([PEER])
  refused(await page.run(photoFire(nonce)), 'chat-an')
  const late = await uploadedPage(); late.page.fake.wall += 79001
  refused(await late.page.run(photoFire(late.nonce)), 'het-han')
  const twice = await uploadedPage()
  refused(await twice.page.run(uploadBody(twice.nonce, photoBytes(50))), 'khac-ban-chuan-bi', 'một mã chỉ tải lên một lần')
  assert.equal(text.fetches.length, 0)
})

// ── Tên, ảnh bạn bè và ảnh người gửi: mặc định không, chỉ khi có lệnh people-share ──
const ANH = 'https://s120-ava-talk.zadn.vn/a/b/c/1/120/p.jpg'
const plain = value => JSON.parse(JSON.stringify(value ?? null))
const share = (p, version = 1, uid = 'me') => p.background ? p.background(uid, version) : p.command({ kind: 'people-share', uid, version })
const PEOPLE = [
  { userId: '9101', isFr: 1, displayName: 'Lan', avatar: ANH, phoneNumber: '84900000000' },
  { userId: '9102', isFr: 1, displayName: 'Ẩn Danh', avatar: ANH },
  { userId: '555', isFr: 1, zaloName: 'An', avatar: ANH },
]
const groupMessage = (p, msgId, extra = {}) => panelParse(p, { data: { groupMsgs: [{ ...rec(msgId, p.fake.wall), ...extra }] } })
const sentMessages = p => p.events.filter(e => e.kind === 'messages').flatMap(e => plain(e.messages))
const friendPhotos = (p, ids = ['555', '9102']) => panelParse(p, { data: ids.map(userId => ({ userId, avatar: ANH })) })

test('people-share: chưa có lệnh thì kết quả và tin không có tên, ảnh', async () => {
  const w = contactWorld(PEOPLE); w.p.hide(['9102'])
  const answer = await w.contacts()
  assert.deepEqual(plain(answer.banBe), { ds: ['9101', '555'], du: false })
  groupMessage(w.p, 1)
  const [message] = sentMessages(w.p)
  assert.ok(!('senderAvatar' in message) && !('peopleVersion' in message))
  assert.doesNotMatch(JSON.stringify([answer, w.p.events.filter(e => e.kind === 'request-result' || e.kind === 'messages')]), /zadn|"Lan"|84900000000/)
})

test('people-share: có lệnh thì trả đúng ba trường, bỏ người ẩn, không có số điện thoại', async () => {
  const w = contactWorld(PEOPLE); w.p.hide(['9102']); share(w.p, 4)
  const answer = await w.contacts()
  assert.deepEqual(plain(answer.banBe), { ds: ['9101', '555'], du: false, nguoi: [{ id: '9101', name: 'Lan', avatar: ANH }, { id: '555', name: 'An', avatar: ANH }], phienBan: 4, cat: false })
  assert.equal(w.p.fetches.length, 1, 'không thêm lời gọi Zalo')
  assert.doesNotMatch(JSON.stringify([answer, w.p.events]), /84900000000|Ẩn Danh/)
})

test('people-share: mọi người ẩn thì nguoi rỗng; Zalo trả 0 dòng thì không có nguoi', async () => {
  const w = contactWorld([PEOPLE[1]]); w.p.hide(['9102']); share(w.p)
  assert.deepEqual(plain((await w.contacts()).banBe.nguoi), [])
  const empty = contactWorld([]); share(empty.p)
  assert.deepEqual(plain((await empty.contacts()).banBe), { ds: [], du: false })
})

test('people-share: lệnh ngừng tới giữa lúc đang hỏi thì kết quả không có nguoi', async () => {
  const w = contactWorld(PEOPLE); share(w.p)
  let release; w.hold.wait = new Promise(resolve => { release = resolve })
  const pending = w.contacts()
  for (let i = 0; i < 200 && !w.p.fetches.length; i++) await pause(2)
  share(w.p, null); release()
  const answer = await pending
  assert.equal(answer.reason, 'da-gui')
  assert.deepEqual(Object.keys(answer.banBe).sort(), ['ds', 'du'])
})

test('people-share: của tài khoản khác hay đã đổi tài khoản thì không kèm gì, quay lại cũng vậy', async () => {
  const other = contactWorld(PEOPLE); share(other.p, 1, 'other')
  assert.equal((await other.contacts()).banBe.nguoi, undefined)
  const p = makePage(); p.login('me'); p.hide([]); share(p)
  p.login('other'); p.hide([]); p.login('me'); p.hide([])
  friendPhotos(p); groupMessage(p, 1)
  assert.ok(sentMessages(p).every(m => !('senderAvatar' in m)))
})

test('people-share: hơn 5.000 người thì gửi 5.000 người đầu và đánh dấu cắt', async () => {
  const w = contactWorld(Array.from({ length: 5001 }, (_, i) => ({ userId: String(100000 + i), isFr: 1, displayName: `B${i}` }))); share(w.p)
  const { banBe } = await w.contacts()
  assert.deepEqual([banBe.nguoi.length, banBe.cat, banBe.nguoi[0].id, banBe.nguoi[4999].id], [5000, true, '100000', '104999'])
})

test('people-share: ảnh người gửi theo nhóm không ẩn; người gửi ẩn hay chưa biết chat ẩn thì không', () => {
  const p = makePage(); p.login('me'); friendPhotos(p); share(p, 2)
  groupMessage(p, 1)
  p.hide(['9102']); groupMessage(p, 2); groupMessage(p, 3, { uidFrom: '9102' }); groupMessage(p, 4, { uidFrom: '0' })
  const byId = Object.fromEntries(sentMessages(p).map(m => [m.messageId, m]))
  assert.ok(!('senderAvatar' in byId[1]), 'chưa biết danh sách chat ẩn')
  assert.deepEqual([byId[2].senderAvatar, byId[2].peopleVersion], [ANH, 2])
  for (const id of [3, 4]) assert.ok(byId[id] && !('senderAvatar' in byId[id]) && !('peopleVersion' in byId[id]), `tin ${id}`)
})

test('people-share: phát lại kèm ảnh theo phiên bản hiện hành, ngừng rồi thì không', () => {
  const p = makePage(); p.login('me'); p.hide([]); friendPhotos(p); share(p, 1); groupMessage(p, 1)
  const replayed = gen => { replayCmd(p, gen); return plain(p.events.filter(e => e.kind === 'messages' && e.replayGen === gen).flatMap(e => e.messages)) }
  share(p, 3)
  assert.deepEqual(replayed(1).map(m => [m.senderAvatar, m.peopleVersion]), [[ANH, 3]])
  share(p, null)
  const [after] = replayed(2)
  assert.ok(after && !('senderAvatar' in after) && !('peopleVersion' in after), 'trang không giữ ảnh trong tin đã nhận')
})

test('people-share: trang tin cũ của nhóm cũng kèm ảnh khi đã đồng ý', async () => {
  let core
  const p = makePage({ fetchImpl: () => cloud(core, [rec(1, 1_800_000_000_000)]) }); core = p.core
  p.login('me'); p.hide([]); friendPhotos(p); share(p, 5)
  await p.run(prep(NONCE(1)))
  const fired = await p.run({ kind: 'fire', nonce: NONCE(1), ttlMs: 10000 })
  assert.deepEqual([fired.messages[0].senderAvatar, fired.messages[0].peopleVersion], [ANH, 5])
})

/** Trang tin cũ bị giữ giữa chừng: trả về { p, fired, release }. */
const heldHistory = async () => {
  let core, release
  const wait = new Promise(resolve => { release = resolve })
  const p = makePage({ fetchImpl: async () => { await wait; return cloud(core, [rec(1, 1_800_000_000_000)]) } }); core = p.core
  p.login('me'); p.hide([]); friendPhotos(p); share(p, 5)
  await p.run(prep(NONCE(1)))
  const fired = p.run({ kind: 'fire', nonce: NONCE(1), ttlMs: 10000 })
  for (let i = 0; i < 200 && !p.fetches.length; i++) await pause(2)
  return { p, fired, release }
}
const noPhoto = value => assert.doesNotMatch(JSON.stringify(plain(value)), /senderAvatar|peopleVersion/)

test('people-share: lệnh ngừng tới giữa lúc đang hỏi tin cũ thì trang tin không kèm ảnh', async () => {
  const { p, fired, release } = await heldHistory()
  share(p, null); release()
  const answer = await fired
  assert.equal(answer.messages.length, 1)
  noPhoto([answer, p.events])
})

test('people-share: đổi tài khoản giữa lúc đang hỏi tin cũ thì không kèm ảnh của tài khoản nào', async () => {
  const { p, fired, release } = await heldHistory()
  p.login('other'); p.hide([]); friendPhotos(p); share(p, 5, 'other'); release()
  noPhoto([await fired, p.events])
})

test('people-share: đổi tài khoản giữa lúc đang hỏi danh sách bạn bè thì không có tên, ảnh', async () => {
  const w = contactWorld(PEOPLE); share(w.p)
  let release; w.hold.wait = new Promise(resolve => { release = resolve })
  const pending = w.contacts()
  for (let i = 0; i < 200 && !w.p.fetches.length; i++) await pause(2)
  w.p.login('other'); w.p.hide([]); share(w.p, 1, 'other'); release()
  const answer = await pending
  assert.doesNotMatch(JSON.stringify([answer, w.p.events.filter(e => e.kind === 'request-result')]), /nguoi|zadn|"Lan"/)
})

test('people-share: tin của tài khoản trước phát muộn không được kèm ảnh của tài khoản đang đăng nhập', async () => {
  const p = sendPage(undefined, { Socket: FakeSocket })
  p.login('me'); p.hide([])
  const socket = await openSocket(p)
  const data = JSON.stringify({ data: { groupMsgs: [rec(1, p.fake.wall)] } })
  // Khung vào trang lúc còn là "me"; giải mã xong thì đã là "other", đã đồng ý và có ảnh của "other".
  socket.dispatchEvent(new MessageEvent('message', { data: frame(521, 0, { encrypt: 0, data }) }))
  p.login('other'); p.hide([]); friendPhotos(p); share(p, 1, 'other')
  await pause(20)
  const events = p.events.filter(e => e.kind === 'messages')
  assert.deepEqual([events.length, events[0]?.ownerUid], [1, 'me'])
  noPhoto(events)
})

test('bridge: lệnh ngừng tới tài liệu đang sống dù mã tài liệu không khớp; lệnh bật thì không; renew-doc tự ngừng trước khi phát lại', async () => {
  const p = makePage(); const b = makeBridge(p); b.ready()
  p.login('me'); p.hide([])
  const commands = []
  p.sandbox.document.addEventListener('crm-zalo-command', event => commands.push(JSON.parse(event.detail)))
  const { docId } = await b.ask({ type: 'probe' })
  for (const stale of ['', undefined, 'doc-cu']) assert.deepEqual(await b.ask({ type: 'people-share', uid: '', version: null, docId: stale }), { ok: true, docId }, `ngừng với mã ${stale}`)
  for (const stale of ['', undefined, 'doc-cu']) assert.equal((await b.ask({ type: 'people-share', uid: 'me', version: 1, docId: stale })).reason, 'sai-tai-lieu', `bật với mã ${stale}`)
  await b.ask({ type: 'people-share', uid: 'me', version: 1, docId })
  friendPhotos(p); commands.length = 0
  assert.deepEqual(await b.ask({ type: 'renew-doc', docId, after: 1 }), { ok: true })
  assert.deepEqual(commands.map(c => c.kind), ['people-share', 'replay'])
  assert.equal(commands[0].version, null)
  groupMessage(p, 1)
  assert.ok(sentMessages(p).every(m => !('senderAvatar' in m)), 'tài liệu vừa đổi mã không còn giữ lựa chọn')
})

test('bridge: people-share chỉ tới hook khi đúng docId; dòng người được dựng lại đúng ba trường', async () => {
  const b = makeBridge()
  const { docId } = await b.probe()
  assert.deepEqual(await b.ask({ type: 'people-share', uid: 'me', version: 1, docId }), { ok: false, reason: 'chua-co-hook', docId })
  b.ready()
  assert.deepEqual(await b.ask({ type: 'people-share', uid: 'me', version: 1, docId: 'doc-cu' }), { ok: false, reason: 'sai-tai-lieu', docId })
  assert.equal(b.toHook.length, 0)
  assert.deepEqual(await b.ask({ type: 'people-share', uid: 'me', version: 2, docId }), { ok: true, docId })
  assert.deepEqual(await b.ask({ type: 'people-share', uid: 'me', version: null, docId }), { ok: true, docId })
  await b.ask({ type: 'people-share', uid: 'x'.repeat(201), version: '2', docId })
  assert.deepEqual(b.toHook.map(c => [c.kind, c.uid, c.version]), [['people-share', 'me', 2], ['people-share', 'me', null], ['people-share', '', null]])
  const answer = async banBe => {
    const pending = b.ask({ type: 'fire', nonce: NONCE(1), expectDocId: docId, ttlMs: 10000 })
    const id = b.toHook.filter(c => c.kind === 'fire').at(-1).id
    b.doc.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'request-result', id, ok: true, phase: 'sau-phat', reason: 'da-gui', banBe }) }))
    return (await pending).banBe
  }
  const rows = [{ id: '1', name: 'L'.repeat(300), avatar: ANH, phoneNumber: '84900000000' }, { id: 2, name: 'số' }, null, { id: '3', name: 7, avatar: `https://x/${'a'.repeat(500)}` }, { id: '4', name: 'B', avatar: 'javascript:alert(1)' }]
  const on = version => b.ask({ type: 'people-share', uid: 'me', version, docId })
  // Cầu nối đang ngừng, hay giữ phiên bản khác: bỏ tên, ảnh, giữ mã.
  assert.deepEqual(await answer({ ds: ['1'], nguoi: [{ id: '1', name: 'A', avatar: ANH }], phienBan: 2 }), { ds: ['1'], du: false })
  await on(3)
  assert.deepEqual(await answer({ ds: ['1'], nguoi: [{ id: '1', name: 'A', avatar: ANH }], phienBan: 2 }), { ds: ['1'], du: false })
  await on(2)
  assert.deepEqual(await answer({ ds: ['1'], du: true, nguoi: rows, phienBan: 2, cat: 1, la: 'x' }),
    { ds: ['1'], du: true, nguoi: [{ id: '1', name: 'L'.repeat(200), avatar: ANH }, { id: '3', name: '', avatar: '' }, { id: '4', name: 'B', avatar: '' }], phienBan: 2, cat: false })
  await on(0)
  const many = await answer({ ds: [], nguoi: Array.from({ length: 5001 }, (_, i) => ({ id: String(i + 1), name: '', avatar: '' })), phienBan: 0, cat: true })
  assert.deepEqual([many.nguoi.length, many.phienBan, many.cat], [5000, 0, true])
  for (const phienBan of [undefined, null, '1', -1, 1.5]) assert.deepEqual(await answer({ ds: [], nguoi: [], phienBan }), { ds: [], du: false }, String(phienBan))
})
