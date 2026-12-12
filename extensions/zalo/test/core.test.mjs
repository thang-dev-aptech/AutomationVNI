import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { readFileSync } from 'node:fs'

const require = createRequire(import.meta.url)
const core = require('../core.js')

test('Manifest chỉ xin quyền Zalo cần thiết và CSP không nạp mã từ xa', () => {
  const manifest = JSON.parse(readFileSync(new URL('../manifest.json', import.meta.url), 'utf8'))
  assert.equal(manifest.manifest_version, 3)
  assert.deepEqual(manifest.permissions, ['storage', 'alarms'])
  assert.deepEqual(manifest.host_permissions, ['https://chat.zalo.me/*'])
  assert.deepEqual(manifest.optional_host_permissions, ['https://*/*', 'http://localhost/*', 'http://127.0.0.1/*'])
  assert.doesNotMatch(manifest.content_security_policy.extension_pages, /unsafe-eval|unsafe-inline/)
})

test('normalizes messages, long ids, self senders, attachments and recall origin id', () => {
  const uid = '1234567890123456789012345678901234567890'
  const msg = core.normalizeMessage({
    msgId: '98765432101234567890', uidFrom: '0', idTo: uid, dName: 'Tôi', ts: '1765424000000',
    msgType: 'chat.photo', content: { href: 'https://cdn.example/p.png', thumb: 'javascript:bad', title: 'ảnh' },
  }, false, uid)
  assert.equal(msg.messageId, '98765432101234567890')
  assert.equal(msg.threadId, uid)
  assert.equal(msg.isSelf, true)
  assert.equal(msg.senderName, '')
  assert.equal(msg.attachments[0].url, 'https://cdn.example/p.png')
  assert.equal(msg.attachments[0].thumbnailUrl, null)

  const recall = core.normalizeMessage({ msgId: 'event', uidFrom: 'peer', idTo: 'mine', dName: 'Tôi', ts: 1765424000000, content: { deleteMsg: true, globalMsgId: 'original' } }, false, 'mine')
  assert.equal(recall.type, 'recall')
  assert.equal(recall.messageId, 'original')
  assert.equal(recall.text, '')
  assert.equal(core.normalizeMessage({ msgId: 'event', content: { deleteMsg: true } }, false, 'mine'), null)
  assert.equal(core.normalizeMessage({ msgId: 'm'.repeat(501), uidFrom: 'peer', dName: 'peer', ts: 1 }, false, 'mine'), null)
})

test('filters before enqueue and builds only bounded batches', () => {
  const selected = new Set(['direct:peer'])
  const hidden = new Set(['secret'])
  const rows = [
    { threadId: 'peer', isGroup: false, messageId: '1', text: 'ok' },
    { threadId: 'other', isGroup: false, messageId: '2', text: 'no' },
    { threadId: 'secret', isGroup: false, messageId: '3', text: 'hidden' },
  ]
  assert.deepEqual(core.filterSelected(rows, selected, hidden).map(x => x.messageId), ['1'])
  const many = Array.from({ length: 65 }, (_, i) => ({ messageId: String(i), sentAt: i, text: 'x'.repeat(4000) }))
  const batches = core.makeBatches(many, 50, 400 * 1024)
  assert.ok(batches.every(b => b.length <= 50 && core.utf8Size(b) < 400 * 1024))
  assert.equal(batches.flat().length, many.length)
})

test('classifies retry statuses, split statuses, credentials and backoff', () => {
  for (const status of [0, 404, 408, 429, 500, 503]) assert.equal(core.classifyHttp(status), 'retry')
  for (const status of [400, 413]) assert.equal(core.classifyHttp(status), 'split')
  assert.equal(core.classifyHttp(401), 'reauth')
  assert.equal(core.classifyHttp(403), 'wrong-account')
  assert.equal(core.classifyHttp(200), 'success')
  assert.equal(core.retryDelay(3, 1000), 8000)
  assert.equal(core.retryDelay(8, 600000), 300000)
  assert.equal(core.retryDelay(2, 12000), 12000)
})

test('decodes packet frames and safely ignores malformed frames', () => {
  const frame = Buffer.from([1, 0x09, 0x02, 0, ...Buffer.from('{"data":{"msgs":[]}}')])
  assert.equal(core.readFrame(frame).cmd, 521)
  assert.equal(core.readFrame(new Uint8Array([0, 1, 2])), null)
  assert.deepEqual(core.eventsFromSocket(521, { data: { groupMsgs: [] } }), [])
  assert.equal(core.parseBig('{"id":98765432101234567890}').id, '98765432101234567890')
})

test('nhận ra tài khoản, nhóm và chat ẩn theo đúng cấu trúc của Zalo, không chép trường bí mật', () => {
  const login = core.readShape({ error_code: 0, data: { data: { uid: 'me', zpw_enk: 'KHOÁ' } } })
  assert.equal(login.loginUid, 'me')
  assert.deepEqual(core.readShape({ data: { profile: { userId: 'me', displayName: 'Tôi', phoneNumber: 'SỐ' } } }).profile, { uid: 'me', name: 'Tôi' })
  const friends = core.readShape({ data: { uid: 'friend', profiles: { friend: { userId: 'friend', displayName: 'Bạn' } } } })
  assert.equal(friends.loginUid ?? friends.profile, undefined)
  const hidden = core.readShape({ data: { pin: 'PIN', threads: [{ is_group: 0, thread_id: 'a' }, { is_group: 1, thread_id: 'b' }] } })
  assert.deepEqual(hidden.hidden, ['a', 'b'])
  assert.doesNotMatch(JSON.stringify([login, hidden]), /KHOÁ|PIN/)
  assert.deepEqual(core.readShape({ data: { gridInfoMap: { g: { name: ' Lớp ' }, x: {} } } }).groups, [{ id: 'g', name: 'Lớp' }])
})

test('mã số đã mất độ chính xác thì bỏ, không gửi mã sai', () => {
  const base = { uidFrom: 'peer', idTo: 'me', dName: 'A', ts: '1', msgType: 'webchat', content: 'x' }
  assert.equal(core.normalizeMessage({ ...base, msgId: 98765432101234567890 }), null)
  assert.equal(core.normalizeMessage({ ...base, msgId: 123 }).messageId, '123')
  assert.equal(core.normalizeMessage({ ...base, msgId: '1', content: { deleteMsg: 1, globalMsgId: 98765432101234567890 } }), null)
})

test('bản ghi đi vào hàng đợi chỉ còn đúng các trường của hợp đồng', () => {
  const good = { type: 'message', messageId: 'm', threadId: 't', isGroup: false, senderId: 's', senderName: 'Lan', isSelf: false, sentAt: 5, text: 'x', contentKind: 'webchat', attachments: [{ kind: 'link', url: 'https://a.test/', thumbnailUrl: null, title: 'T' }], quotedMessageId: null }
  const extra = { ...good, zpw_enk: 'SECRET', __proto__: { y: 1 }, attachments: [{ ...good.attachments[0], cookie: 'SECRET' }, { kind: 'link', url: 'javascript:alert(1)', title: '' }, null] }
  const picked = core.pickMessage(extra)
  assert.deepEqual(Object.keys(picked).sort(), Object.keys(good).sort())
  assert.equal(JSON.stringify(picked).includes('SECRET'), false)
  assert.deepEqual(picked.attachments[0], good.attachments[0])
  assert.equal(picked.attachments[1].url, null)
  for (const bad of [null, 'x', { ...good, messageId: { a: 1 } }, { ...good, type: 'other' }, { ...good, threadId: '' }]) assert.equal(core.pickMessage(bad), null)
})

test('includeChats: lấy mọi chat có tin, tên tạm là mã chat, quá giới hạn thì bỏ chat có tin cũ nhất', () => {
  const U = 'Nhóm chưa rõ tên'
  const directory = [{ threadId: 'p1', isGroup: false, name: 'Khách A' }, { threadId: 'g1', isGroup: true, name: `${U} (có B)` }]
  const first = core.includeChats([], directory, [
    { threadId: 'p1', isGroup: false, sentAt: 30 }, { threadId: 'g1', isGroup: true, sentAt: 10 }, { threadId: 'p2', isGroup: false, sentAt: 20 }, { threadId: 'p1', isGroup: false, sentAt: 5 },
  ], 3, U)
  assert.equal(first.changed, true)
  assert.deepEqual(first.chats, [
    { threadId: 'g1', isGroup: true, name: 'g1', lastAt: 10 }, // tên tạm của nhóm không gửi lên CRM
    { threadId: 'p2', isGroup: false, name: 'p2', lastAt: 20 },
    { threadId: 'p1', isGroup: false, name: 'Khách A', lastAt: 30 }, // tin lịch sử tới sau không làm lùi giờ
  ])
  // Chỉ đổi thứ tự: không cần báo CRM.
  const again = core.includeChats(first.chats, directory, [{ threadId: 'g1', isGroup: true, sentAt: 40 }], 3, U)
  assert.equal(again.changed, false)
  assert.deepEqual(again.chats.map(c => c.threadId), ['p2', 'p1', 'g1'])
  // Có tên thật thì thay tên tạm.
  const named = core.includeChats(again.chats, [{ threadId: 'p2', isGroup: false, name: 'Khách B' }], [{ threadId: 'p2', isGroup: false, sentAt: 50 }], 3, U)
  assert.equal(named.changed, true)
  assert.equal(named.chats.at(-1).name, 'Khách B')
  // Nhóm và chat cá nhân cùng mã là hai chat khác nhau; quá 3 chat thì bỏ chat có tin cũ nhất (p1, lúc 30).
  const full = core.includeChats(named.chats, [], [{ threadId: 'p2', isGroup: true, sentAt: 60 }], 3, U)
  assert.equal(full.changed, true)
  assert.deepEqual(full.chats.map(c => `${c.isGroup ? 'g' : 'p'}:${c.threadId}`), ['g:g1', 'p:p2', 'g:p2'])
  // Tin lịch sử của chat mới (cũ hơn mọi chat) không đẩy chat đang có tin ra ngoài.
  const old = core.includeChats(full.chats, [], [{ threadId: 'p9', isGroup: false, sentAt: 1 }], 3, U)
  assert.equal(old.changed, false)
  assert.deepEqual(old.chats.map(c => c.threadId), ['g1', 'p2', 'p2'])
})

test('giới hạn tốc độ gọi Zalo', () => {
  const T = Date.UTC(2026, 11, 12, 1, 0)
  assert.deepEqual(core.PACE, { MIN_GAP_MS: 30000, JITTER_MS: 30000, HOUR_CAP: 60, DAY_CAP: 200 })
  assert.equal(core.nextCallAt({ calls: [] }, T, 0), T)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1000, 0), T + 30000)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1000, 0.5), T + 45000)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0.5, { ...core.PACE, MIN_GAP_MS: 300, JITTER_MS: 300 }), T + 450)
  // Mô phỏng 100 lần gọi liên tiếp.
  let log = { calls: [] }; let t = T; const times = []
  for (let i = 0; i < 100; i++) { t = core.nextCallAt(log, t, Math.random()); log = core.recordCall(log, t); times.push(t) }
  for (let i = 1; i < times.length; i++) assert.ok(times[i] - times[i - 1] >= 30000)
  for (let i = 0; i < times.length; i++) assert.ok(times.filter(x => x >= times[i] && x < times[i] + 3600000).length <= 60)
  const perDay = {}; for (const x of times) perDay[core.vnDay(x)] = (perDay[core.vnDay(x)] || 0) + 1
  assert.ok(Object.values(perDay).every(n => n <= 200))
  // Đủ 60 lời gọi trong một giờ: chờ tới khi lời gọi thứ 60 từ cuối ra khỏi cửa sổ.
  const hour = { calls: Array.from({ length: 60 }, (_, i) => T + i * 1000) }
  assert.equal(core.nextCallAt(hour, T + 61000, 0), T + 3600000)
  // Đủ 200 lời gọi trong ngày VN: chờ tới 0:00 giờ VN hôm sau.
  const base = Date.UTC(2026, 11, 12, 3, 0)
  const day = { calls: Array.from({ length: 200 }, (_, i) => base + i * 60000) }
  assert.equal(core.nextCallAt(day, Date.UTC(2026, 11, 12, 15, 0), 0), Date.UTC(2026, 11, 12, 17, 0))
  assert.equal(core.vnDay(Date.UTC(2026, 11, 12, 17, 0)), '2026-12-13')
  assert.equal(core.vnDay(Date.UTC(2026, 11, 12, 16, 59)), '2026-12-12')
  // recordCall bỏ mốc cũ hơn 48 giờ.
  const rec = core.recordCall({ calls: [T - 49 * 3600000, T - 47 * 3600000] }, T)
  assert.deepEqual(rec.calls, [T - 47 * 3600000, T])
})

test('mã hoá lệnh xin tin cũ giống zca-js', () => {
  const a = core.encodeOldRequest(510, null, 'crm_1')
  assert.deepEqual([...a.subarray(0, 4)], [1, 254, 1, 1])
  assert.deepEqual(core.readFrame(a), { cmd: 510, subCmd: 1, body: { first: true, lastId: null, preIds: [], req_id: 'crm_1' } })
  const b = core.readFrame(core.encodeOldRequest(511, '123', 'x'))
  assert.equal(b.cmd, 511)
  assert.equal(b.body.lastId, '123')
  assert.equal(core.encodeOldRequest(501, null, 'x'), null)
  assert.equal(core.encodeOldRequest(510, 'abc', 'x'), null)
  assert.equal(core.encodeOldRequest(510, 123, 'x'), null)
  assert.equal(core.encodeOldRequest(510, '1'.repeat(31), 'x'), null)
})

test('chỉ nhận lý do và mã lỗi hợp lệ từ trang', () => {
  for (const reason of ['da-gui', 'khong-co-socket', 'qua-som', 'sai-lenh', 'khong-co-hook', 'khac-trang', 'khac-socket']) assert.equal(core.probeReason(reason), reason)
  for (const reason of ['loi-gi-do', '', undefined, null, 5, { x: 1 }, 'SECRET-KEY']) assert.equal(core.probeReason(reason), 'khac')
  assert.equal(core.errorCodeOf({ error_code: 0, data: 'x' }, { error_code: -69 }), -69)
  assert.equal(core.errorCodeOf({}, { error_code: 0, data: { error_code: 12 } }), 12)
  assert.equal(core.errorCodeOf({}, { data: { msgs: [] } }), 0)
  for (const bad of ['-69', 1.5, NaN, Infinity, null, {}, 2 ** 60]) assert.equal(core.errorCodeOf({ error_code: bad }), 0)
})
