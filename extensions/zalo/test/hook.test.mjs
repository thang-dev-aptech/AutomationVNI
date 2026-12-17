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

const makePage = ({ fetchImpl } = {}) => {
  const fake = { mono: 100000, wall: 1_800_000_000_000 }
  const doc = new EventTarget()
  doc.dispatchEvent = doc.dispatchEvent.bind(doc)
  const events = []
  doc.addEventListener('crm-zalo-event', e => events.push(JSON.parse(e.detail)))
  const fetches = []
  const FakeDate = class extends Date { static now() { return fake.wall } }
  const sandbox = {
    document: doc, CustomEvent, Event, EventTarget, BroadcastChannel: TestBroadcastChannel, crypto: globalThis.crypto, URL, URLSearchParams, TextEncoder, TextDecoder, Uint8Array, Blob, Response, DecompressionStream,
    setTimeout, clearTimeout, setInterval: () => 0, AbortController, atob, btoa, ArrayBuffer, Date: FakeDate, console,
    performance: { now: () => fake.mono, timeOrigin: 1, getEntriesByType: () => [
      { name: 'https://wpa.chat.zalo.me/api/login/getLoginInfo?imei=IMEI-1234&zpw_ver=645&zpw_type=30' },
    ] },
    fetch: (url, init) => { fetches.push({ url, init }); return fetchImpl ? fetchImpl(url, init) : Promise.reject(new Error('no fetch')) },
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
  const login = uid => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { uid, zpw_enk: KEY, zpw_service_map_v3: { group_cloud_message: ['https://g.zalo.me/x'], group: ['https://g.zalo.me'] } } }))})`, sandbox)
  const hide = ids => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify({ data: { pin: 'p', threads: ids.map(thread_id => ({ thread_id })) } }))})`, sandbox)
  return { fake, events, fetches, command, result, run, login, hide, core, doc, sandbox }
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
  const page = makePage({ fetchImpl: () => Promise.reject(new Error('x')) })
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
    [() => cloud(core, [], { outer: -69 }), 'loi-zalo', -69],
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
  page.fake.mono += 29000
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
const makeBridge = () => {
  const doc = new EventTarget()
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
