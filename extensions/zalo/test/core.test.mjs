import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { readFileSync } from 'node:fs'

const require = createRequire(import.meta.url)
const core = require('../core.js')

test('nhịp kết bạn: từng ô của bảng H2, sàn cùng loại khi có loại khác xen giữa, và mức giờ, ngày', () => {
  const now = Date.UTC(2026, 0, 1, 4)
  const next = (step, pace, extra = {}) => core.friendNextAt({ task: `friend-${step}`, pace, callLog: { calls: [] }, now, ...extra })
  assert.equal(next('lookup', { lookupAt: now, requestAt: now + 1 }), now + 6500)
  assert.equal(next('request', { lookupAt: now, requestAt: now }), now + 5500)
  assert.equal(next('request', { lookupAt: now }), now, 'tìm rồi mời cùng người: không chờ')
  assert.equal(next('lookup', { requestAt: now }), now, 'mời rồi tìm người kế: chỉ chịu nhịp tìm')
  assert.equal(next('lookup', { lookupAt: now - 4000, requestAt: now - 100 }), now + 2500, 'có lời mời xen giữa vẫn tính từ lần tìm trước')
  assert.equal(next('lookup', { otherAt: now }), now + 15500)
  assert.equal(next('request', undefined), now)
  assert.equal(next('request', {}, { retryAt: now + 30000 }), now + 30000)
  assert.equal(next('lookup', {}, { callLog: { calls: Array(60).fill(now - 1000) } }), now - 1000 + 3600000)
  assert.equal(next('lookup', {}, { callLog: { calls: Array.from({ length: 200 }, (_, i) => now - 7200000 - i) } }), Date.UTC(2026, 0, 1, 17))
})
test('lời gọi nhóm sau kết bạn cách 15 giây kể từ lúc phát thật', () => {
  const now = Date.UTC(2026, 0, 1, 4), live = core.livePace(0)
  const next = (pace, extra = {}) => core.groupNextAt({ pace, callLog: { calls: [] }, now, live, ...extra })
  assert.equal(next({}), now)
  assert.equal(next({ lookupAt: now - 5000, requestAt: now }), now + 15500)
  assert.equal(next({ lookupAt: now, requestAt: now - 5000 }), now + 15500)
  assert.equal(next({ otherAt: now }), now, 'hai lời gọi nhóm theo luật cũ (nhật ký và nextActiveAt)')
  // Lịch cũ ghi trước khi phát 2 giây: mốc phát thật thắng.
  assert.equal(next({ requestAt: now }, { callLog: { calls: [now - 2000] }, nextActiveAt: now + 13500 }), now + 15500)
  assert.equal(next({ requestAt: now }, { nextActiveAt: now + 20000 }), now + 20000)
})
test('mốc nhịp sau khi có kết quả: phát thật thì lấy tuổi, chưa phát thì trả mốc cũ, không có kết quả thì giữ mốc tạm', () => {
  const pace = { lookupAt: 100000, requestAt: 5000, otherAt: 1 }
  assert.deepEqual(core.paceAfter(pace, 'friend-lookup', 90000, { phase: 'sau-phat', ageMs: 300 }, 102300), { ...pace, lookupAt: 102000 })
  assert.deepEqual(core.paceAfter(pace, 'friend-lookup', 90000, { phase: 'truoc-phat', reason: 'het-han' }, 102300), { ...pace, lookupAt: 90000 })
  assert.deepEqual(core.paceAfter(pace, 'friend-lookup', 0, { phase: 'truoc-phat', reason: 'het-han' }, 102300), { requestAt: 5000, otherAt: 1 })
  assert.deepEqual(core.paceAfter(pace, 'friend-lookup', 90000, null, 102300), pace)
  assert.deepEqual(core.paceAfter(pace, 'friend-lookup', 90000, { phase: 'sau-phat' }, 102300), pace)
  assert.deepEqual(core.paceAfter({}, 'group-names', 0, { phase: 'sau-phat', ageMs: 0 }, 7), { otherAt: 7 })
})
test('kết quả kết bạn phải thuộc đúng bước, sai bước coi là không rõ và dừng', () => {
  const done = friendResult => ({ phase: 'sau-phat', reason: 'da-gui', friendResult })
  for (const [task, good] of [['friend-lookup', ['found', 'not_found', 'unavailable']], ['friend-request', ['invited', 'friend', 'unavailable']]]) {
    for (const result of ['found', 'not_found', 'unavailable', 'invited', 'friend', undefined, 'x']) {
      const verdict = core.classifyFriend(task, done(result))
      if (good.includes(result)) assert.deepEqual([verdict.outcome, verdict.friendResult, verdict.halt], ['done', result, null])
      else assert.deepEqual([verdict.outcome, verdict.halt], ['unknown', 'khong-ro-ket-qua'])
    }
  }
  assert.equal(core.classifyFriend('friend-request', { phase: 'sau-phat', reason: 'loi-zalo', errorCode: 216 }).halt, 'loi-zalo-216')
  assert.equal(core.classifyFriend('friend-request', { phase: 'truoc-phat', reason: 'het-han' }).outcome, 'not-sent')
  assert.equal(core.classifyFriend('friend-request', null).outcome, 'unknown')
})
test('mã Zalo chỉ dùng tiếp khi đúng liên kết, đúng tài khoản, đã biết danh sách ẩn và không ẩn', () => {
  const entry = { link: 'L', uid: 'me', peerUid: '123' }
  const peer = (over = {}, row = entry) => core.friendPeer(row, { link: 'L', uid: 'me', hidden: new Set(), ...over })
  assert.equal(peer(), '123')
  assert.equal(peer({ link: 'M' }), null)
  assert.equal(peer({ link: null }), null)
  assert.equal(peer({ uid: 'other' }), null)
  assert.equal(peer({ hidden: null }), null, 'chưa biết danh sách ẩn')
  assert.equal(peer({ hidden: new Set(['123']) }), null)
  assert.equal(peer({}, null), null)
  assert.equal(peer({}, { ...entry, peerUid: 123 }), null)
  assert.equal(peer({ uid: '123' }, { ...entry, uid: '123' }), null, 'chính mình')
})
test('việc kế CRM trả: sai dạng thì không làm gì; chờ thử lại luôn lớn hơn 0', () => {
  const itemId = '0f8fad5b-d9cb-469f-a165-70867728950e'
  assert.deepEqual(core.friendStepOf({ friend: { itemId, batchId: itemId, step: 'lookup', phone: 'x' } }), { itemId, batchId: itemId, step: 'lookup' })
  for (const bad of [null, {}, { friend: null }, { friend: { itemId: 'x', batchId: itemId, step: 'lookup' } }, { friend: { itemId, step: 'lookup' } }, { friend: { itemId, batchId: itemId, step: 'send' } }]) assert.equal(core.friendStepOf(bad), null)
  for (const reason of ['qua-som', 'nhieu-tab', 'khong-co-imei', 'la', undefined]) assert.ok(core.friendDelay(reason) >= 5000)
})

test('Manifest chỉ xin quyền Zalo và đúng các địa chỉ CRM trong danh sách, CSP không nạp mã từ xa', () => {
  const manifest = JSON.parse(readFileSync(new URL('../manifest.json', import.meta.url), 'utf8'))
  const origins = JSON.parse(readFileSync(new URL('../crm-origins.json', import.meta.url), 'utf8')).map(item => item.origin)
  assert.equal(manifest.manifest_version, 3)
  assert.deepEqual(manifest.permissions, ['storage', 'alarms', 'sidePanel', 'clipboardWrite'])
  assert.deepEqual(manifest.host_permissions, ['https://chat.zalo.me/*', ...origins.map(origin => `${origin}/*`)])
  assert.equal(manifest.optional_host_permissions, undefined)
  assert.deepEqual(manifest.externally_connectable, { matches: origins.map(origin => `${origin}/*`) })
  assert.equal(manifest.action.default_popup, undefined)
  assert.equal(manifest.version, '1.20.0')
  // Dấu * chỉ có ở một chỗ: ảnh đại diện từ máy chủ ảnh của Zalo. Mã, kết nối và mọi thứ khác vẫn phải ghi đúng địa chỉ.
  const csp = manifest.content_security_policy.extension_pages, images = "img-src 'self' https://*.zadn.vn; "
  assert.equal(csp.split(images).length, 2)
  assert.doesNotMatch(csp.replace(images, ''), /unsafe-eval|unsafe-inline|https:\/\/\*|\*/)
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

test('duplicate passive event wakes drain for an existing durable queue row', () => {
  assert.equal(core.shouldDrainQueue(0, 1), true, 'duplicate candidate still wakes a pending queue row')
  assert.equal(core.shouldDrainQueue(1, 1), true, 'newly queued event wakes the drain')
  assert.equal(core.shouldDrainQueue(0, 0), false, 'irrelevant event does not wake the drain')
  assert.equal(core.shouldRetryQueue(1, true), true, 'queued row gets a durable wake-up while readiness is temporarily closed')
  assert.equal(core.shouldRetryQueue(0, true), false, 'empty queue needs no retry alarm')
  assert.equal(core.shouldRetryQueue(1, false), false, 'disconnected queue waits for the next pair event')
  assert.equal(core.handoffRetryDelay(4000), 30000, 'handoff retry has a 30 second minimum')
  assert.equal(core.handoffRetryDelay(90000), 90000, 'handoff retry honors server retryAfterMs')
  assert.equal(core.handoffRetryDelay(900000, 120000), 300000, 'handoff retry is capped at five minutes')
})

test('hidden-list readiness ignores known tabs for other accounts but waits for unknown or unacknowledged tabs', () => {
  assert.equal(core.hiddenTabsKnown([{ id: 1, uid: 'my-work-uid' }], { 1: 'my-work-uid' }, 'my-work-uid'), true)
  assert.equal(core.hiddenTabsKnown([{ id: 1, uid: 'my-work-uid' }, { id: 2, uid: 'another-account' }], { 1: 'my-work-uid' }, 'my-work-uid'), true)
  assert.equal(core.hiddenTabsKnown([{ id: 1, uid: 'my-work-uid' }, { id: 2, uid: '' }], { 1: 'my-work-uid', 2: '' }, 'my-work-uid'), false)
  assert.equal(core.hiddenTabsKnown([{ id: 1, uid: 'my-work-uid' }, { id: 2, uid: 'my-work-uid' }], { 1: 'my-work-uid', 2: '' }, 'my-work-uid'), false)
  assert.equal(core.hiddenTabsKnown([{ id: 2, uid: 'another-account' }], {}, 'my-work-uid'), false)
})

test('closed-tab events invalidate in-flight tab probes', () => {
  assert.equal(core.tabEventIsCurrent(4, 4, true), true)
  assert.equal(core.tabEventIsCurrent(4, 5, false), false, 'a close event makes an earlier probe stale')
  assert.equal(core.tabEventIsCurrent(4, 5, true), false, 'a newer document event supersedes the earlier probe')
  assert.equal(core.tabEventIsCurrent(4, 4, false), false, 'a probe cannot keep a tab that is no longer open')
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
  // Có trường số thì chỉ giữ trạng thái, không bao giờ giữ chữ số; chuỗi lạ là chưa xác minh.
  assert.deepEqual(core.readShape({ data: { profile: { userId: 'me', displayName: 'Tôi', phoneNumber: 'SỐ' } } }).profile, { uid: 'me', name: 'Tôi', phone: 'unverified' })
  assert.deepEqual(core.readShape({ data: { profile: { userId: 'me', displayName: 'Tôi' } } }).profile, { uid: 'me', name: 'Tôi' })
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
  assert.deepEqual(core.PACE, { MIN_GAP_MS: 15000, JITTER_MS: 5000, HOUR_CAP: 60, DAY_CAP: 200 })
  assert.equal(core.nextCallAt({ calls: [] }, T, 0), T)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1000, 0), T + 15000)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1000, 0.5), T + 17500)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0.5, { ...core.PACE, MIN_GAP_MS: 300, JITTER_MS: 300 }), T + 450)
  // Nhịp phần nền thật: 15,5 giây tới dưới 20 giây, không bao giờ vượt 20 giây
  assert.deepEqual(core.livePace(), { ...core.PACE, MIN_GAP_MS: 15500, JITTER_MS: 4500 })
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0, core.livePace()), T + 15500)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0.9999, core.livePace()), T + 19999)
  assert.ok(core.nextCallAt({ calls: [T] }, T + 1, 0.99999999, core.livePace()) <= T + 20000)
  assert.equal(core.livePace(0.01).JITTER_MS, 45)
  // Mô phỏng 100 lần gọi liên tiếp.
  let log = { calls: [] }; let t = T; const times = []
  for (let i = 0; i < 100; i++) { t = core.nextCallAt(log, t, Math.random()); log = core.recordCall(log, t); times.push(t) }
  for (let i = 1; i < times.length; i++) assert.ok(times[i] - times[i - 1] >= 15000)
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

test('chỉ nhận mã lỗi hợp lệ từ trang', () => {
  assert.equal(core.errorCodeOf({ error_code: 0, data: 'x' }, { error_code: -69 }), -69)
  assert.equal(core.errorCodeOf({}, { error_code: 0, data: { error_code: 12 } }), 12)
  assert.equal(core.errorCodeOf({}, { data: { msgs: [] } }), 0)
  for (const bad of ['-69', 1.5, NaN, Infinity, null, {}, 2 ** 60]) assert.equal(core.errorCodeOf({ error_code: bad }), 0)
})

// ── Hỏi tên nhóm (getmg-v2) ────────────────────────────────────────────────
const { createCipheriv, createDecipheriv } = await import('node:crypto')
const nameKey = Buffer.from('0123456789abcdef0123456789abcdef')
const nameKeyText = nameKey.toString('base64')

test('AES-CBC mã hoá và giải mã khớp zca-js (khoá base64, IV 0, PKCS7)', async () => {
  const text = JSON.stringify({ gridVerMap: JSON.stringify({ 123: 0 }) })
  const cipher = createCipheriv('aes-256-cbc', nameKey, Buffer.alloc(16))
  const expected = Buffer.concat([cipher.update(text, 'utf8'), cipher.final()]).toString('base64')
  assert.equal(await core.aesEncode(nameKeyText, text), expected)
  assert.equal(await core.aesDecode(nameKeyText, expected), text)
  assert.equal(await core.aesDecode(nameKeyText, encodeURIComponent(expected)), text, 'phản hồi có thể bị mã hoá %')
  const decipher = createDecipheriv('aes-256-cbc', nameKey, Buffer.alloc(16))
  assert.equal(Buffer.concat([decipher.update(await core.aesEncode(nameKeyText, 'tiếng Việt'), 'base64'), decipher.final()]).toString('utf8'), 'tiếng Việt')
  await assert.rejects(core.aesEncode('SESSION-KEY-NOT-BASE64', 'x'))
  await assert.rejects(core.aesEncode(Buffer.alloc(10).toString('base64'), 'x'), 'độ dài khoá lạ')
  assert.equal(core.keyBytes('SESSION-KEY-NOT-BASE64'), null)
})

test('nội dung hỏi tên nhóm: đúng dạng form, chỉ mã hợp lệ, tối đa 20', async () => {
  const body = await core.groupNamesBody(nameKeyText, ['111', 'abc'])
  const params = new URLSearchParams(body)
  assert.deepEqual([...params.keys()], ['params'])
  const plain = JSON.parse(await core.aesDecode(nameKeyText, params.get('params')))
  assert.deepEqual(Object.keys(plain), ['gridVerMap'])
  assert.deepEqual(JSON.parse(plain.gridVerMap), { 111: 0, abc: 0 })
  for (const bad of [[], ['a-b'], ['a'.repeat(201)], [1], Array.from({ length: 21 }, (_, i) => `g${i}`), 'abc']) await assert.rejects(core.groupNamesBody(nameKeyText, bad))
})

test('đọc phản hồi getmg-v2: giải mã, mã lỗi, dữ liệu sai', async () => {
  const seal = object => ({ error_code: 0, data: encodeURIComponent(createCipher(JSON.stringify(object))) })
  const createCipher = text => { const c = createCipheriv('aes-256-cbc', nameKey, Buffer.alloc(16)); return Buffer.concat([c.update(text, 'utf8'), c.final()]).toString('base64') }
  const ok = await core.readGroupNames(nameKeyText, seal({ error_code: 0, data: { gridInfoMap: { g1: { name: 'Nhóm Một' }, other: { name: 'Lạ' } } } }))
  assert.deepEqual(core.namesFor(ok.payload, ['g1']), { data: { gridInfoMap: { g1: { name: 'Nhóm Một' } } } })
  assert.deepEqual(core.readShape(core.namesFor(ok.payload, ['g1'])).groups, [{ id: 'g1', name: 'Nhóm Một' }])
  assert.deepEqual(await core.readGroupNames(nameKeyText, { error_code: -1, data: null }), { errorCode: -1 })
  assert.deepEqual(await core.readGroupNames(nameKeyText, seal({ error_code: -69, data: null })), { errorCode: -69 }, 'mã lỗi getmg-v2 sau giải mã được giữ nguyên để chốt dừng CRM')
  assert.deepEqual(await core.readGroupNames(nameKeyText, seal({ error_code: 114, data: null })), { errorCode: 114 })
  assert.deepEqual(await core.readGroupNames(nameKeyText, { error_code: 0, data: { a: 1 } }), { bad: true })
  await assert.rejects(core.readGroupNames(nameKeyText, { error_code: 0, data: 'AAAA' }))
  assert.deepEqual(core.namesFor({ data: { data: { gridInfoMap: { g1: { name: 'Hai lớp' } } } } }, ['g1']).data.gridInfoMap, { g1: { name: 'Hai lớp' } })
})

test('đo thành viên nhóm (1.9.9): chỉ số và đúng/sai, thiếu trường là null, không lộ mã hay tên', () => {
  const info = {
    name: 'Nhóm bí mật', totalMember: 120, creatorId: '7001', adminIds: ['7002'], hasMoreMember: 1, setting: { lockViewMember: 1 },
    memVerList: ['7001_0', '7002_3', '7003_1'], currentMems: [{ id: '7001', dName: 'Tên Riêng' }],
  }
  const row = { tong: 120, trongMemVer: 3, trongCurrent: 1, conThem: true, khoaXem: true, laQuanTri: false }
  assert.deepEqual(core.memberShape(info, '7003'), row)
  assert.equal(core.memberShape(info, '7001').laQuanTri, true, 'trưởng nhóm')
  assert.equal(core.memberShape(info, '7002').laQuanTri, true, 'phó nhóm')
  assert.equal(core.memberShape({ ...info, adminIds: undefined }, '7003').laQuanTri, null, 'thiếu danh sách phó nhóm thì chưa biết')
  assert.equal(core.memberShape(info, '').laQuanTri, null, 'chưa biết tài khoản mình thì chưa biết')
  assert.equal(core.memberShape({ ...info, setting: { lockViewMember: 0 } }, '7003').khoaXem, false)
  assert.equal(core.memberShape({ ...info, setting: undefined }, '7003').khoaXem, null, 'thiếu setting thì không được coi là mở')
  assert.equal(core.memberShape({ ...info, setting: { lockViewMember: 'x' } }, '7003').khoaXem, null)
  const empty = { tong: null, trongMemVer: null, trongCurrent: null, conThem: null, khoaXem: null, laQuanTri: null }
  for (const bad of [null, undefined, {}, 'x']) assert.deepEqual(core.memberShape(bad, '7003'), empty)
  assert.equal(core.memberShape({ ...info, memVerList: [] }, '7003').trongMemVer, 0, 'rỗng khác với không có')
  const rows = core.memberShapes({ data: { gridInfoMap: { 9001: info } } }, '7003')
  assert.deepEqual(rows, [row])
  assert.doesNotMatch(JSON.stringify(rows), /900|700|bí mật|Riêng/)
  // Phần nền không tin trang: chữ, số âm, trường lạ đều không qua.
  assert.deepEqual(core.cleanMemberRows([row, { ...row, tong: '7001', khoaXem: 'Tên Riêng', la: 'x' }, 'x', null]), [row, { ...row, tong: null, khoaXem: null }])
  assert.equal(core.cleanMemberRows(Array.from({ length: 25 }, () => row)).length, 20)
  assert.deepEqual(core.cleanMemberRows(undefined), [])
})

test('địa chỉ dịch vụ nhóm và phiên bản gọi: chỉ zalo.me qua https, không đoán', () => {
  assert.equal(core.groupBase({ group: ['https://group-wpa.chat.zalo.me/x/y'] }), 'https://group-wpa.chat.zalo.me')
  assert.equal(core.groupBase({ group: ['https://zalo.me'] }), 'https://zalo.me')
  for (const bad of ['http://group.chat.zalo.me', 'https://evilzalo.me', 'https://zalo.me.evil.com', 'https://user:pw@a.zalo.me', 'không phải địa chỉ', undefined]) assert.equal(core.groupBase({ group: [bad] }), '')
  assert.equal(core.groupBase(null), '')
  const urls = ['https://a.zalo.me/x?zpw_ver=600&zpw_type=30', 'https://a.zalo.me/y?zpw_ver=645&zpw_type=30', 'https://evil.com/z?zpw_ver=1&zpw_type=2', 'https://a.zalo.me/only?zpw_ver=9']
  assert.deepEqual(core.pickVersion(urls), { ver: '645', type: '30' }, 'lấy địa chỉ gần nhất có đủ cả hai và đúng máy chủ Zalo')
  assert.equal(core.pickVersion(['https://a.zalo.me/x?zpw_ver=abc&zpw_type=30', 'https://evil.com/?zpw_ver=1&zpw_type=2']), null)
  assert.equal(core.pickVersion([]), null)
})

test('chọn nhóm cần hỏi tên: chưa tên, không ẩn, chưa hỏi trong 24 giờ, tối đa 20', () => {
  const now = Date.UTC(2026, 11, 14)
  const unnamed = 'Nhóm chưa rõ tên'
  const directory = [
    { threadId: 'gNamed', isGroup: true, name: 'Có tên' }, { threadId: 'gTemp', isGroup: true, name: `${unnamed} (có An)` }, { threadId: 'gSame', isGroup: true, name: 'gSame' },
    { threadId: 'gHidden', isGroup: true, name: unnamed }, { threadId: 'gAsked', isGroup: true, name: unnamed }, { threadId: 'gOld', isGroup: true, name: unnamed },
    { threadId: 'direct1', isGroup: false, name: 'direct1' }, { threadId: 'g-bad', isGroup: true, name: unnamed },
  ]
  const selected = [{ threadId: 'gNamed', isGroup: true, name: 'gNamed', lastAt: 5 }, { threadId: 'gSel', isGroup: true, name: '', lastAt: 9 }]
  const asked = { gAsked: now - 3600000, gOld: now - 25 * 3600000 }
  const ids = core.pickNameIds(directory, selected, new Set(['gHidden']), asked, now)
  assert.deepEqual([...ids].sort(), ['gOld', 'gSame', 'gSel', 'gTemp'], 'gNamed có tên thật ở danh bạ nên bỏ, gAsked vừa hỏi, gHidden ẩn, gOld hỏi quá 24 giờ thì hỏi lại')
  assert.equal(ids[0], 'gSel', 'chat mới có tin nhất trước')
  const many = Array.from({ length: 30 }, (_, i) => ({ threadId: `g${i}`, isGroup: true, name: unnamed }))
  assert.equal(core.pickNameIds(many, [], new Set(), {}, now).length, 20)
  assert.equal(core.pickNameIds(many, [], new Set(), {}, now, unnamed, Infinity).length, 30)
  const pruned = core.pruneAsked({ a: now - 25 * 3600000, b: now - 1000, c: now - 2000, d: now - 3000 }, now, 2)
  assert.deepEqual(Object.keys(pruned).sort(), ['b', 'c'])
})

test('lý do hỏi tên nhóm chỉ là hằng số hoặc loi-zalo-<số>', () => {
  for (const ok of ['da-gui', 'khong-co-khoa', 'loi-zalo--1', 'loi-zalo-114', 'san-sang']) assert.equal(core.nameReason(ok), ok)
  for (const bad of ['loi-zalo-abc', 'tên nhóm Bí Mật', '', undefined, 'loi-zalo-1234567890123']) assert.equal(core.nameReason(bad), 'khac')
})

test('hỏi tên nhóm và lịch sử dùng chung nhật ký gọi', () => {
  const now = 1_000_000_000_000
  const log = core.recordCall({ calls: [] }, now)
  assert.ok(core.nextCallAt(log, now + 1000, 0) >= now + core.PACE.MIN_GAP_MS, 'lần gọi tên nhóm ngay sau một lần gọi trước phải chờ đủ khoảng cách')
  const both = core.recordCall(log, now + core.PACE.MIN_GAP_MS)
  assert.deepEqual(both.calls, [now, now + core.PACE.MIN_GAP_MS])
  const hour = { calls: Array.from({ length: core.PACE.HOUR_CAP }, (_, i) => now + i * 31000) }
  assert.ok(core.nextCallAt(hour, now + 59 * 31000, 0) >= now + 3600000, 'đủ 60 lần trong một giờ (cả hai loại gọi) thì phải chờ')
})

// ── Lịch sử theo nhóm (đợt 2) ──────────────────────────────────────────────
const NOW = Date.UTC(2026, 11, 14, 8)
const rec = (id, group = '123', extra = {}) => ({ msgId: String(id), ts: String(NOW - 1000 * Number(id)), uidFrom: '555', idTo: group, msgType: 'webchat', content: 'xin chào', dName: 'An', ...extra })
const cloudResponse = async (l3, { outer = 0, inner = 0, asText = false, rawL2 } = {}) => {
  const l2 = rawL2 ?? JSON.stringify({ error_code: inner, data: asText ? JSON.stringify(l3) : l3 })
  return JSON.stringify({ error_code: outer, error_message: 'ok', data: await core.aesEncode(nameKeyText, l2) })
}

test('canonicalGroupId và isHiddenGroup: chỉ chữ số 1-30 ký tự, bỏ đúng một chữ g', () => {
  assert.equal(core.canonicalGroupId('123'), '123')
  assert.equal(core.canonicalGroupId('g123'), '123')
  for (const bad of ['gg123', '', 'g', 'abc', '1'.repeat(31), 123, null, '12 3', 'G12']) assert.equal(core.canonicalGroupId(bad), '')
  assert.equal(core.canonicalGroupId('9'.repeat(30)), '9'.repeat(30))
  assert.equal(core.isHiddenGroup(new Set(['g123']), '123'), true)
  assert.equal(core.isHiddenGroup(new Set(['123']), 'g123'), true)
  assert.equal(core.isHiddenGroup(new Set(['124']), '123'), false)
  assert.equal(core.isHiddenGroup(new Set(['abc']), 'abc'), false)
})

test('cloudBase: chỉ https và zalo.me, lấy group_cloud_message[0]', () => {
  assert.equal(core.cloudBase({ group_cloud_message: ['https://group-cloud.chat.zalo.me/x', 'https://b.zalo.me'] }), 'https://group-cloud.chat.zalo.me')
  assert.equal(core.cloudBase({ group_cloud_message: ['https://zalo.me'] }), 'https://zalo.me')
  for (const bad of ['http://x.zalo.me', 'https://evilzalo.me', 'https://zalo.me.evil.com', 'https://u:p@x.zalo.me', 'không phải url']) assert.equal(core.cloudBase({ group_cloud_message: [bad] }), '')
  assert.equal(core.cloudBase({ group: ['https://x.zalo.me'] }), '')
  assert.equal(core.cloudBase(null), '')
})

test('rawStringField: đọc con trỏ ở dạng gốc, không làm tròn, không nhầm khoá lồng', () => {
  assert.equal(core.rawStringField('{"lastMsgId":"7316203948576204123","a":1}', 'lastMsgId'), '7316203948576204123')
  assert.equal(core.rawStringField('{"lastMsgId":73162039485762041,"a":1}', 'lastMsgId'), null, 'số 17 chữ số: không dùng')
  assert.equal(core.rawStringField('{"lastMsgId":"abc"}', 'lastMsgId'), null)
  assert.equal(core.rawStringField('{"x":{"lastMsgId":"111"},"y":1}', 'lastMsgId'), null, 'khoá chỉ ở object con')
  assert.equal(core.rawStringField('{"x":{"lastMsgId":"111"},"lastMsgId":"222"}', 'lastMsgId'), '222')
  assert.equal(core.rawStringField('{"data":{"lastMsgId":"333"},"lastMsgId":"9"}', ['data', 'lastMsgId']), '333')
  assert.equal(core.rawStringField('{"lastMsgId":"1","lastMsgId":"2"}', 'lastMsgId'), null, 'khoá trùng: mơ hồ')
  assert.equal(core.rawStringField('{"s":"a\\"lastMsgId\\":\\"5\\"","lastMsgId":"44"}', 'lastMsgId'), '44', 'escape trong chuỗi')
  assert.equal(core.rawStringField('{"\\u006castMsgId":"66"}', 'lastMsgId'), '66', 'khoá có escape')
  assert.equal(core.rawStringField('{"lastMsgId":"1"} x', 'lastMsgId'), null)
  assert.equal(core.rawStringField('{"lastMsgId":"1"', 'lastMsgId'), null)
  assert.equal(core.rawStringField('', 'lastMsgId'), null)
  assert.equal(core.rawStringField(`{"lastMsgId":"${'1'.repeat(31)}"}`, 'lastMsgId'), null)
  assert.equal(core.rawStringField('[1,2,{"a":[true,null,-1.5e3]},"x"]', 'lastMsgId'), null)
})

test('readCloudPage: trang hợp lệ (L3 là object và là chuỗi JSON), con trỏ gốc, cờ 0/1', async () => {
  const payload = { error: 0, groupMsgs: [rec(1), rec(2, 'g123' === 'x' ? '' : '123')], lastMsgId: '7316203948576204123', hasMore: 1, isOld: 0, isFiltered: false }
  for (const asText of [false, true]) {
    const page = await core.readCloudPage(nameKeyText, await cloudResponse(payload, { asText }), '123', 'me', NOW)
    assert.equal(page.reason, 'da-gui')
    assert.equal(page.count, 2)
    assert.equal(page.next, '7316203948576204123')
    assert.deepEqual([page.hasMore, page.isOld, page.isFiltered], [1, 0, 0])
    assert.equal(page.messages.length, 2)
    assert.equal(page.messages[0].threadId, '123')
    assert.equal(page.messages[0].isGroup, true)
  }
  const numeric = await core.readCloudPage(nameKeyText, await cloudResponse({ ...payload, lastMsgId: undefined }, { rawL2: '{"error_code":0,"data":{"error":0,"groupMsgs":[],"lastMsgId":73162039485762041,"hasMore":1}}' }), '123', 'me', NOW)
  assert.equal(numeric.next, null)
  assert.equal(numeric.hasMore, 1)
})

test('readCloudPage: UID đã chụp quyết định tin của mình, không phải UID lúc phản hồi về', async () => {
  const body = await cloudResponse({ error: 0, groupMsgs: [rec(1, '123', { uidFrom: '0' }), rec(2, '123', { uidFrom: 'A' })], lastMsgId: '5', hasMore: 0 })
  const page = await core.readCloudPage(nameKeyText, body, '123', 'A', NOW)
  assert.deepEqual(page.messages.map(m => [m.isSelf, m.senderId]), [[true, 'A'], [true, 'A']])
  const other = await core.readCloudPage(nameKeyText, body, '123', 'B', NOW)
  assert.deepEqual(other.messages.map(m => [m.isSelf, m.senderId]), [[true, 'B'], [false, 'A']])
})

test('readCloudPage: các nhánh lỗi', async () => {
  const good = { error: 0, groupMsgs: [rec(1)], lastMsgId: '5', hasMore: 1 }
  const read = (text, group = '123') => core.readCloudPage(nameKeyText, text, group, 'me', NOW)
  assert.deepEqual(await read(await cloudResponse(good, { outer: 604 })), { reason: 'loi-zalo', errorCode: 604 })
  // 10002 và -69 là câu trả lời về riêng mục này: trang rỗng cuối cùng, ở cả ba lớp.
  for (const code of [10002, -69]) for (const text of [await cloudResponse(good, { outer: code }), await cloudResponse(good, { inner: code }), await cloudResponse({ ...good, error: code })]) {
    assert.deepEqual(await read(text), { reason: 'da-gui', messages: [], next: null, hasMore: 0, isOld: 0, isFiltered: 0, count: 0, endCode: code })
  }
  assert.deepEqual(await read(await cloudResponse(good, { inner: 114 })), { reason: 'loi-zalo', errorCode: 114 })
  assert.deepEqual(await read(await cloudResponse({ ...good, error: 7 })), { reason: 'loi-zalo', errorCode: 7 })
  assert.equal((await read(await cloudResponse(good, { outer: 'x' }))).reason, 'sai-du-lieu')
  assert.equal((await read('không phải json')).reason, 'loi-giai-ma')
  assert.equal((await read(JSON.stringify({ error_code: 0, data: '!!!không phải base64!!!' }))).reason, 'loi-giai-ma')
  assert.equal((await read(JSON.stringify({ error_code: 0, data: await core.aesEncode(nameKeyText, 'không phải json') }))).reason, 'loi-giai-ma')
  assert.equal((await core.readCloudPage('KHOÁ SAI', await cloudResponse(good), '123', 'me', NOW)).reason, 'loi-giai-ma')
  assert.equal((await read(JSON.stringify({ error_code: 0, data: 5 }))).reason, 'sai-du-lieu')
  assert.equal((await read(await cloudResponse({ error: 0, lastMsgId: '5' }))).reason, 'sai-du-lieu', 'thiếu groupMsgs')
  assert.equal((await read(await cloudResponse({ ...good, groupMsgs: Array.from({ length: 51 }, (_, i) => rec(i + 1)) }))).reason, 'sai-du-lieu', '51 phần tử')
  assert.equal((await read(await cloudResponse({ ...good, groupMsgs: [rec(1), rec(2, '999')] }))).reason, 'sai-du-lieu', 'khác nhóm')
  for (const bad of [{ msgId: undefined }, { msgId: 'abc' }, { msgId: 12 }, { ts: undefined }, { ts: '1' }, { ts: String(NOW + 3 * 86400000) }, { ts: 1.5 }, { uidFrom: 5 }, { msgType: undefined }]) {
    assert.equal((await read(await cloudResponse({ ...good, groupMsgs: [{ ...rec(1), ...bad }] }))).reason, 'sai-du-lieu', JSON.stringify(bad))
  }
  assert.equal((await read(await cloudResponse({ ...good, groupMsgs: [rec(1, 'g123')] }))).reason, 'da-gui', 'idTo dạng g<mã> vẫn cùng nhóm')
  assert.equal((await read(await cloudResponse({ ...good, groupMsgs: [] }))).count, 0)
})

test('lệnh gọi cloud: tham số và địa chỉ đúng như getCloudMessage', () => {
  assert.deepEqual(core.cloudParams({ groupId: '1', cursor: null, imei: 'I' }), { groupId: '1', globalMsgId: '0', count: 50, msgIds: [], imei: 'I', src: 1 })
  assert.deepEqual(core.cloudParams({ groupId: '1', cursor: '99', imei: 'I' }), { groupId: '1', globalMsgId: '99', count: 50, msgIds: [], imei: 'I', src: 3 })
  const url = new URL(core.cloudUrl('https://x.zalo.me', 1, { ver: '645', type: '30' }, 'a+b/c='))
  assert.equal(url.pathname, '/api/cm/getoldv2')
  assert.equal(url.searchParams.get('params'), 'a+b/c=')
  assert.equal(url.searchParams.get('nretry'), '0')
  assert.equal(new URL(core.cloudUrl('https://x.zalo.me', 0, { ver: '1', type: '2' }, 'p')).pathname, '/api/cm/getrecentv2')
})

const baseCtx = () => ({
  mode: 'prepare', task: 'group-history', nonce: '11111111-2222-4333-8444-555555555555', uid: 'me', ownUid: 'me', hidden: new Set(['999']), hiddenOwner: 'me',
  ids: ['123'], cursor: null, isOld: 0, usedNonces: new Set(), otherDocAge: null, sinceLastActive: Infinity, hasKey: true, hasBase: true, hasImei: true, hasVersion: true, busy: false,
})
test('preSendReason: danh sách đóng các lý do trước phát, đúng thứ tự', () => {
  assert.equal(core.preSendReason(baseCtx()), null)
  const t = (patch, expected) => assert.equal(core.preSendReason({ ...baseCtx(), ...patch }), expected, JSON.stringify(patch, (_k, v) => v instanceof Set ? [...v] : v))
  t({ nonce: 'x' }, 'sai-lenh'); t({ ids: ['gg1'] }, 'sai-lenh'); t({ ids: ['g123'] }, 'sai-lenh'); t({ ids: [] }, 'sai-lenh'); t({ cursor: 'abc' }, 'sai-lenh'); t({ cursor: 5 }, 'sai-lenh'); t({ isOld: 2 }, 'sai-lenh'); t({ isOld: '1' }, 'sai-lenh'); t({ task: 'khac' }, 'sai-lenh')
  t({ cursor: '123' }, null); t({ isOld: 1 }, null)
  t({ usedNonces: new Set(['11111111-2222-4333-8444-555555555555']) }, 'da-dung')
  t({ ownUid: 'other' }, 'khac-tai-khoan'); t({ uid: '' }, 'khac-tai-khoan')
  t({ hidden: null }, 'chua-biet-chat-an'); t({ hiddenOwner: 'other' }, 'chua-biet-chat-an'); t({ hiddenOwner: null }, 'chua-biet-chat-an')
  t({ otherDocAge: 19999 }, 'nhieu-tab'); t({ otherDocAge: 20001 }, null)
  t({ hidden: new Set(['g123']) }, 'chat-an'); t({ hidden: new Set(['123']) }, 'chat-an')
  t({ sinceLastActive: 14999 }, 'qua-som'); t({ sinceLastActive: 15000 }, null)
  t({ hasKey: false }, 'khong-co-khoa'); t({ hasBase: false }, 'khong-co-dia-chi'); t({ hasImei: false }, 'khong-co-imei'); t({ hasVersion: false }, 'khong-ro-phien-ban'); t({ busy: true }, 'dang-chay')
  // fire
  const fire = { mode: 'fire', preparedNonce: '11111111-2222-4333-8444-555555555555', ttlMs: 10000, monoAge: 100, wallAge: 100 }
  t(fire, null); t({ ...fire, preparedNonce: 'a' }, 'khac-ban-chuan-bi'); t({ ...fire, ttlMs: undefined }, 'sai-lenh'); t({ ...fire, ttlMs: 999 }, 'sai-lenh'); t({ ...fire, ttlMs: 10001 }, 'sai-lenh'); t({ ...fire, ttlMs: 5000.5 }, 'sai-lenh')
  t({ ...fire, monoAge: 9001 }, 'het-han'); t({ ...fire, monoAge: 9000 }, null); t({ ...fire, wallAge: -1 }, 'het-han'); t({ ...fire, wallAge: 9001 }, 'het-han')
  t({ ...fire, usedNonces: new Set([fire.preparedNonce]) }, null) // nonce của chính bản chuẩn bị: fire dùng một lần nhờ xoá bản chuẩn bị
  t({ ...fire, hidden: new Set(['123']) }, 'chat-an')
  // tên nhóm
  const names = { task: 'group-names', ids: ['abc', 'g5'], hasImei: false }
  t(names, null); t({ ...names, ids: ['999'] }, 'chat-an'); t({ ...names, ids: ['x'.repeat(201)] }, 'sai-lenh'); t({ ...names, ids: Array.from({ length: 21 }, (_, i) => `a${i}`) }, 'sai-lenh')
  assert.ok(core.PRE_SEND_REASONS.every(r => core.preReason(r) === r))
  assert.equal(core.preReason('SECRET'), 'sai-lenh')
  assert.equal(core.afterReason('SECRET'), 'khong-ro')
})

test('classifyFire: một bảng cho cả lịch sử lẫn tên nhóm (C3.5)', () => {
  assert.deepEqual(core.classifyFire({ phase: 'truoc-phat', reason: 'chat-an' }), { outcome: 'not-sent', halt: null, pause: 'chat-an', delayMs: 0 })
  assert.deepEqual(core.classifyFire({ phase: 'truoc-phat', reason: 'qua-som' }), { outcome: 'not-sent', halt: null, pause: null, delayMs: 60000 })
  assert.deepEqual(core.classifyFire({ phase: 'truoc-phat', reason: 'dang-chay' }), { outcome: 'not-sent', halt: null, pause: null, delayMs: 60000 })
  assert.equal(core.classifyFire({ phase: 'truoc-phat', reason: 'la-hoac' }).outcome, 'unknown')
  assert.equal(core.classifyFire({ phase: 'sau-phat', reason: 'da-gui' }).outcome, 'done')
  assert.deepEqual(core.classifyFire({ phase: 'sau-phat', reason: 'loi-zalo', errorCode: -69 }), { outcome: 'zalo-error', errorCode: -69, halt: 'loi-zalo--69', pause: null, delayMs: 0 })
  for (const bad of [undefined, 0, '5', 1.5, NaN]) assert.equal(core.classifyFire({ phase: 'sau-phat', reason: 'loi-zalo', errorCode: bad }).outcome, 'unknown')
  for (const reason of ['loi-mang', 'loi-giai-ma', 'sai-du-lieu', 'khong-ro']) assert.deepEqual(core.classifyFire({ phase: 'sau-phat', reason }), { outcome: 'unknown', halt: 'khong-ro-ket-qua', pause: null, delayMs: 0 })
  for (const bad of [null, undefined, 'x', 5, {}, { phase: 'truoc-phat' }, { phase: 'sau-phat', reason: 'chat-an' }]) assert.deepEqual(core.classifyFire(bad), { outcome: 'unknown', halt: 'khong-ro-ket-qua', pause: null, delayMs: 0 })
})

test('activeRun C4b: quyết định ngắt và thức dậy theo link, pha, historyDone', () => {
  for (const phase of ['preparing', 'reserving', 'sending', 'unknown']) {
    assert.equal(core.detachRunDecision(phase), phase === 'sending' ? 'wait-fire' : 'release', phase)
  }
  assert.equal(core.wakeRunDecision({ phase: 'preparing', sameLink: true }), 'release')
  assert.equal(core.wakeRunDecision({ phase: 'reserving', sameLink: true }), 'not-sent')
  assert.equal(core.wakeRunDecision({ phase: 'reserving', sameLink: false }), 'release')
  assert.equal(core.wakeRunDecision({ phase: 'sending', sameLink: false }), 'release')
  assert.equal(core.wakeRunDecision({ phase: 'sending', sameLink: true, historyDone: true }), 'done')
  assert.equal(core.wakeRunDecision({ phase: 'sending', sameLink: true, historyDone: false }), 'unknown')
  assert.equal(core.wakeRunDecision({ phase: 'other', sameLink: true }), 'release')
})

test('historyReason: giữ nguyên lý do dừng hợp lệ do CRM đặt', () => {
  assert.equal(core.historyReason('khong-ro-ket-qua'), 'khong-ro-ket-qua')
  assert.equal(core.historyReason('chua-ban-giao'), 'chua-ban-giao')
})

test('reserveDecision: bảng phản hồi giữ chỗ (C4)', () => {
  const ok = { ttlMs: 10000 }
  assert.deepEqual(core.reserveDecision(200, ok, { q1: true }), { kind: 'proceed', ttlMs: 10000 })
  assert.equal(core.reserveDecision(200, ok, { q1: false }).kind, 'not-sent')
  assert.equal(core.reserveDecision(200, ok, { q1: true, cancelled: true }).kind, 'not-sent')
  for (const bad of [{ ttlMs: 999 }, { ttlMs: 10001 }, { ttlMs: '5000' }, {}, null]) assert.deepEqual(core.reserveDecision(200, bad, { q1: true }), { kind: 'release', delayMs: 60000 })
  const r = (reason, extra = {}) => core.reserveDecision(409, { reason, ...extra }, {})
  assert.deepEqual(r('cho-ban-giao', { retryAfterMs: 300000 }), { kind: 'release', delayMs: 300000, waitHandoff: true })
  assert.equal(r('qua-som', { retryAfterMs: 45000 }).delayMs, 45000)
  assert.equal(r('dang-co-luot', { retryAfterMs: 20000 }).delayMs, 20000)
  assert.equal(r('het-han-gio', { retryAfterMs: 1234567 }).delayMs, 1234567)
  assert.equal(r('het-han-ngay', { retryAfterMs: 'x' }).delayMs, 60000)
  assert.equal(r('het-han-ngay', { retryAfterMs: 5 }).delayMs, 1000)
  assert.equal(r('het-han-ngay', { retryAfterMs: 9e12 }).delayMs, 26 * 3600000)
  assert.equal(r('khong-phai-may-chinh').pause, 'may-khac-dang-chay')
  assert.deepEqual(r('dung-an-toan', { haltReason: 'loi-zalo--69', haltSeq: 7 }).halt, { reason: 'loi-zalo--69', haltSeq: 7 })
  assert.deepEqual(r('dung-an-toan', { haltReason: 'BẨN!', haltSeq: -1 }).halt, { reason: 'khong-ro-ket-qua', haltSeq: null })
  for (const reason of ['da-dung', 'la', undefined]) assert.equal(r(reason).delayMs, 60000)
  assert.equal(core.reserveDecision(401, null, {}).kind, 'reauth')
  for (const status of [0, 500, 503, 400, 404, 429]) assert.deepEqual(core.reserveDecision(status, null, {}), { kind: 'release', delayMs: 60000 })
  assert.deepEqual(core.reserveDecision(409, null, {}), { kind: 'release', delayMs: 60000 })
})

test('pickHistoryGroup: điều kiện, thứ tự theo mã chuẩn, trùng mã', () => {
  const chats = [{ threadId: 'g300', isGroup: true }, { threadId: '20', isGroup: true }, { threadId: 'p1', isGroup: false }, { threadId: '100', isGroup: true }, { threadId: 'g100', isGroup: true }, { threadId: 'abc', isGroup: true }, { threadId: '40', isGroup: true }, { threadId: '50', isGroup: true }]
  const pick = (extra = {}) => core.pickHistoryGroup({ chats, hidden: new Set(['g40']), groups: {}, counts: {}, ...extra })
  let r = pick()
  assert.deepEqual(r.next, { crmThreadId: '20', groupId: '20' })
  assert.deepEqual(r.duplicates, ['100'])
  assert.equal(r.needed, 3) // 20, 50, 300 (100 trùng mã = done, 40 ẩn không tính)
  r = pick({ groups: { 20: { done: true } } })
  assert.equal(r.next.groupId, '50')
  r = pick({ groups: { 20: { calls: 2 }, 50: { calls: 1 } }, counts: { 300: 100 } })
  assert.equal(r.next.groupId, '50', 'calls < 2 vẫn được')
  r = pick({ groups: { 20: { calls: 2 }, 50: { calls: 2 } }, counts: { 300: 100 } })
  assert.equal(r.next, null)
  assert.equal(r.needed, 0)
  assert.equal(pick({ hidden: new Set(['20', '50', '300', '40']) }).next, null)
  assert.equal(core.pickHistoryGroup({ chats: [{ threadId: 'g123', isGroup: true }], hidden: new Set(), groups: {}, counts: {} }).next.crmThreadId, 'g123')
  const hiddenLater = core.pickHistoryGroup({ chats: [{ threadId: '123', isGroup: true }, { threadId: '124', isGroup: true }], hidden: new Set(['g123']), groups: { 123: { done: true }, 124: { done: true } }, counts: {} })
  assert.deepEqual([hiddenLater.needed, hiddenLater.finished], [0, 1]) // nhóm ẩn sau khi lấy xong thì không đếm
})

const emptyExisting = (extra = {}) => ({ queueKeys: new Set(), seenKeys: new Set(), historyIds: new Set(), historyCount: 0, calls: 1, queueSize: 0, ...extra })
const msg = (id, extra = {}) => ({ type: 'message', messageId: String(id), threadId: '123', isGroup: true, senderId: 's', sentAt: 1, text: 't', ...extra })
test('planHistoryPage: trần 100, trùng, thu hồi, thứ tự trả về, mã CRM', () => {
  const page = { next: '77', hasMore: 1, isOld: 0, count: 50 }
  const many = Array.from({ length: 50 }, (_, i) => msg(i + 1))
  let plan = core.planHistoryPage({ messages: many, groupId: '123', crmThreadId: 'g123', hidden: new Set(), page, existing: emptyExisting() })
  assert.equal(plan.puts.length, 50)
  assert.ok(plan.puts.every(r => r.lane === 'history' && r.threadId === 'g123'))
  assert.deepEqual(plan.group, { done: false, doneReason: '', cursor: '77', isOld: 0 })
  assert.equal(plan.countAfter, 50)
  // đã có 70 → chỉ nhận 30, 20 vượt mức, đủ 100 thì done
  plan = core.planHistoryPage({ messages: many, groupId: '123', crmThreadId: '123', hidden: new Set(), page, existing: emptyExisting({ historyCount: 70, calls: 2 }) })
  assert.equal(plan.puts.length, 30)
  assert.equal(plan.overCap, 20)
  assert.equal(plan.group.doneReason, 'du-100')
  assert.deepEqual(plan.puts.map(r => r.messageId).slice(0, 2), ['1', '2'], 'giữ thứ tự phản hồi (mới tới cũ)')
  // trùng historyIds, trùng trong trang, đã có trong queue/seen
  plan = core.planHistoryPage({ messages: [msg(1), msg(1), msg(2), msg(3), msg(4)], groupId: '123', crmThreadId: '123', hidden: new Set(), page: { ...page, count: 5 }, existing: emptyExisting({ historyIds: new Set(['1']), queueKeys: new Set(['2|message']), seenKeys: new Set(['3|message']) }) })
  assert.deepEqual(plan.puts.map(r => r.messageId), ['4'])
  assert.deepEqual(plan.historyIdsAdd, ['2', '3', '4'], 'tin đã có trong queue/seen vẫn tính vào trần nhưng không ghi lại')
  assert.equal(plan.countAfter, 3)
  // thu hồi: không tính trần, vẫn put; có sẵn dòng thụ động thì giữ
  const recalls = [msg(5, { type: 'recall' }), msg(6, { type: 'recall' })]
  plan = core.planHistoryPage({ messages: recalls, groupId: '123', crmThreadId: '123', hidden: new Set(), page: { ...page, count: 2 }, existing: emptyExisting({ historyCount: 100, queueKeys: new Set(['6|recall']) }) })
  assert.deepEqual(plan.puts.map(r => r.messageId), ['5'])
  assert.equal(plan.countAfter, 100)
  assert.equal(plan.group.doneReason, 'du-100')
  // nhóm khác / chat ẩn bị bỏ
  plan = core.planHistoryPage({ messages: [msg(1, { threadId: '999' }), msg(2)], groupId: '123', crmThreadId: '123', hidden: new Set(['g123']), page, existing: emptyExisting() })
  assert.equal(plan.puts.length, 0)
})

test('planHistoryPage: dung lượng queue và lý do kết thúc nhóm', () => {
  const page = { next: '5', hasMore: 1, isOld: 1, count: 3 }
  const three = [msg(1), msg(2), msg(3)]
  const run = (existing, p = page, write = true, messages = three) => core.planHistoryPage({ messages, groupId: '123', crmThreadId: '123', hidden: new Set(), page: p, existing: emptyExisting(existing), write })
  let plan = run({ queueSize: 1998 })
  assert.equal(plan.abort, true)
  assert.deepEqual(plan.group, { done: true, doneReason: 'hang-doi-day', cursor: '5', isOld: 1, boTrang: 3 })
  assert.equal(plan.puts.length, 0)
  assert.equal(run({ queueSize: 1997 }).abort, false)
  assert.equal(run({}).group.isOld, 1)
  assert.equal(run({ calls: 2 }).group.doneReason, 'het-luot')
  // Trang hai bị Zalo trả mã riêng của nhóm: chốt kèm mã, giữ số tin của trang đầu.
  for (const endCode of [10002, -69]) {
    const end = core.planHistoryPage({ messages: [], groupId: '123', crmThreadId: '123', hidden: new Set(), page: { next: null, hasMore: 0, isOld: 0, count: 0, endCode }, existing: emptyExisting({ historyCount: 50, calls: 2 }) })
    assert.deepEqual([end.group.done, end.group.doneReason, end.countAfter, end.puts], [true, `zalo-${endCode}`, 50, []])
  }
  assert.equal(run({}, { ...page, hasMore: 0 }).group.doneReason, 'het-tin')
  assert.equal(run({}, { next: '5', hasMore: 1, isOld: 0, count: 0 }, true, []).group.doneReason, 'het-tin')
  assert.equal(run({}, { ...page, next: null }).group.doneReason, 'khong-con-tro')
  // trang rỗng hợp lệ
  plan = run({}, { next: null, hasMore: 0, isOld: 0, count: 0 }, true, [])
  assert.deepEqual([plan.group.done, plan.group.doneReason, plan.puts.length], [true, 'het-tin', 0])
  // Q3 sai: không ghi tin nhưng vẫn chốt tiến độ, không abort dù queue đầy
  plan = run({ queueSize: 2000 }, page, false)
  assert.deepEqual([plan.abort, plan.puts.length, plan.countAfter, plan.group.cursor, plan.group.done], [false, 0, 0, '5', false])
})

test('heldRecalls, matchSendResults, pruneRows (C6a, C5.3)', () => {
  const rows = [
    { uid: 'u', messageId: 'a', type: 'message' }, { uid: 'u', messageId: 'a', type: 'recall' },
    { uid: 'u', messageId: 'b', type: 'recall' }, { uid: 'v', messageId: 'a', type: 'recall' },
  ]
  assert.deepEqual([...core.heldRecalls(rows)].map(r => `${r.uid}${r.messageId}`), ['ua'])
  const batch = [{ messageId: 'a', type: 'message' }, { messageId: 'a', type: 'recall' }]
  const good = [{ messageId: 'a', type: 'recall', status: 'not-selected' }, { messageId: 'a', type: 'message', status: 'accepted' }]
  assert.equal(core.matchSendResults(batch, good).get('a|message'), 'accepted')
  assert.equal(core.matchSendResults(batch, good).get('a|recall'), 'not-selected')
  assert.equal(core.matchSendResults(batch, good.slice(1)), null)
  assert.equal(core.matchSendResults(batch, [good[0], { messageId: 'a', type: 'recall', status: 'x' }]), null)
  assert.equal(core.matchSendResults(batch, [{ messageId: 'a', status: 'accepted' }, good[0]]), null, 'thiếu type')
  assert.equal(core.matchSendResults(batch, null), null)
  const q = [
    ...Array.from({ length: 3 }, (_, i) => ({ messageId: `p${i}`, createdAt: 10 + i })),
    ...Array.from({ length: 2 }, (_, i) => ({ messageId: `h${i}`, createdAt: 1 + i, lane: 'history' })), { messageId: 'old', createdAt: -5 },
  ]
  assert.deepEqual(core.pruneRows(q, 0, 4).map(r => r.messageId), ['old', 'h0'], 'hết tuổi, rồi dòng lịch sử cũ nhất')
  assert.deepEqual(core.pruneRows(q, 0, 2).map(r => r.messageId), ['old', 'h0', 'h1', 'p0'], 'hết lịch sử mới tới thụ động')
  assert.deepEqual(core.pruneRows(q, 0, 10).map(r => r.messageId), ['old'])
})

test('reduceHidden: danh sách ẩn gắn đúng UID chủ', () => {
  const s0 = { uid: '', hidden: null, hiddenOwner: null, pending: null }
  let r = core.reduceHidden(s0, { uid: '', hidden: ['X'] })
  assert.deepEqual(r.state, { uid: '', hidden: null, hiddenOwner: null, pending: ['X'] })
  assert.equal(r.emitHidden, false)
  r = core.reduceHidden(r.state, { uid: 'A', hidden: null })
  assert.deepEqual(r.state, { uid: 'A', hidden: ['X'], hiddenOwner: 'A', pending: null })
  assert.equal(r.emitHidden, true, 'lần xác định chủ đầu tiên: gắn pending một lần')
  r = core.reduceHidden(r.state, { uid: 'A', hidden: null })
  assert.equal(r.emitHidden, false)
  // đổi chủ A -> B: huỷ
  const changed = core.reduceHidden(r.state, { uid: 'B', hidden: null })
  assert.deepEqual(changed.state, { uid: 'B', hidden: null, hiddenOwner: null, pending: null })
  assert.equal(changed.resetGroups, true)
  // cùng object có UID mới và hidden → thuộc UID mới
  const both = core.reduceHidden(r.state, { uid: 'B', hidden: [] })
  assert.deepEqual(both.state, { uid: 'B', hidden: [], hiddenOwner: 'B', pending: null })
  // hidden mới hơn pending thì pending bỏ
  const early = core.reduceHidden(s0, { uid: '', hidden: ['old'] })
  const newer = core.reduceHidden(early.state, { uid: 'A', hidden: ['new'] })
  assert.deepEqual(newer.state.hidden, ['new'])
  assert.equal(newer.state.pending, null)
  // hidden của A không bị đổi bởi object chuyển sang B kèm hidden rỗng cho B: chủ là B
  assert.equal(core.reduceHidden({ uid: 'A', hidden: ['X'], hiddenOwner: 'A', pending: null }, { uid: 'B', hidden: [] }).state.hiddenOwner, 'B')
})

test('nextTabDoc: tài liệu chỉ tiến theo docOrigin', () => {
  const a = { docId: '11111111-2222-4333-8444-555555555551', docOrigin: 100 }
  const b = { docId: '11111111-2222-4333-8444-555555555552', docOrigin: 200 }
  assert.deepEqual(core.nextTabDoc(undefined, a), { doc: a, changed: true })
  assert.deepEqual(core.nextTabDoc(a, b), { doc: b, changed: true })
  assert.deepEqual(core.nextTabDoc(b, a), { doc: b, changed: false }, 'tài liệu cũ tới muộn')
  assert.deepEqual(core.nextTabDoc(b, b), { doc: b, changed: false })
  assert.equal(core.nextTabDoc(a, { docId: 'x', docOrigin: 999 }).changed, false)
  assert.equal(core.nextTabDoc(a, { docId: b.docId, docOrigin: 'z' }).changed, false)
})

test('accountChanged: chuyển tài khoản làm mất hiệu lực xác nhận danh sách ẩn cũ', () => {
  assert.equal(core.accountChanged('A', 'B'), true)
  assert.equal(core.accountChanged('B', 'A'), true)
  assert.equal(core.accountChanged('A', 'A'), false)
  assert.equal(core.accountChanged('', 'A'), true)
  assert.equal(core.accountChanged('A', ''), false)
})

test('legacyEvidence: ba ca di trú và máy sạch', () => {
  assert.deepEqual(core.legacyEvidence({ probeRun: { phase: 'listen' } }), { hadLegacy: true, haltReason: 'di-tru-phase-listen' })
  assert.deepEqual(core.legacyEvidence({ probe: { status: 'paused', reason: 'khong-co-hook' } }), { hadLegacy: true, haltReason: 'di-tru-khong-co-hook' })
  assert.deepEqual(core.legacyEvidence({ groupNames: { status: 'paused', reason: 'loi-mang' } }), { hadLegacy: true, haltReason: 'di-tru-loi-mang' })
  assert.deepEqual(core.legacyEvidence({ nameRun: { phase: 'sending' } }), { hadLegacy: true, haltReason: 'di-tru-dang-hoi-ten' })
  assert.deepEqual(core.legacyEvidence({ probe: { status: 'paused', reason: 'qua-som' } }), { hadLegacy: true, haltReason: null }, 'lý do trước phát: không phải bằng chứng lỗi')
  assert.deepEqual(core.legacyEvidence({ groupNames: { status: 'paused', reason: 'khong-co-khoa' } }), { hadLegacy: true, haltReason: null })
  assert.deepEqual(core.legacyEvidence({ callLog: { calls: [1] } }), { hadLegacy: true, haltReason: null })
  assert.deepEqual(core.legacyEvidence({ callLog: { calls: [] }, deviceToken: 'x' }), { hadLegacy: false, haltReason: null })
  assert.deepEqual(core.legacyEvidence(undefined), { hadLegacy: false, haltReason: null })
})

test('lichSuReport: đúng các khoá, giá trị chỉ là số, bool hoặc enum', () => {
  const report = core.lichSuReport({ trangThai: 'SECRET', lyDo: 'tên nhóm Bí Mật', dungChung: 'yes', soNhomCan: 5, soNhomXong: -1, soLuot: 1.5, tinDaNhan: 812, tinVuotMuc: '3', tinBoDoDay: NaN, baoCaoCho: 2, coImei: true, coDiaChiLichSu: 1, extra: 'X', groupId: '123' })
  assert.deepEqual(Object.keys(report).sort(), [...core.LICH_SU_KEYS].sort())
  assert.deepEqual(report, { trangThai: 'idle', lyDo: 'khac', dungChung: false, soNhomCan: 5, soNhomXong: 0, soLuot: 0, tinDaNhan: 812, tinVuotMuc: 0, tinBoDoDay: 0, baoCaoCho: 2, coImei: true, coMaTrongKho: false, coDiaChiLichSu: false })
  assert.equal(core.lichSuReport({ trangThai: 'paused', lyDo: 'loi-zalo--69' }).lyDo, 'loi-zalo--69')
  assert.equal(core.lichSuReport({ lyDo: 'nhieu-tab' }).lyDo, 'nhieu-tab')
  assert.equal(core.lichSuReport({ lyDo: 'di-tru-loi-mang' }).lyDo, 'di-tru-loi-mang')
  assert.equal(core.historyReason('IMEI-123'), 'khac')
})

test('readShape: UID của chính object quyết định chuẩn hoá tin, nếu không thì UID đang biết', () => {
  const payload = { groupMsgs: [rec(1, '5', { uidFrom: '0' }), rec(2, '5', { uidFrom: 'A' })] }
  const changed = core.readShape({ data: { uid: 'B', zpw_enk: 'K', ...payload } }, 'A')
  assert.equal(changed.uid, 'B')
  assert.deepEqual(changed.messages.map(m => [m.senderId, m.isSelf]), [['B', true], ['A', false]])
  const plain = core.readShape({ data: payload }, 'A')
  assert.equal(plain.uid, 'A')
  assert.deepEqual(plain.messages.map(m => [m.senderId, m.isSelf]), [['A', true], ['A', true]])
  assert.equal(core.readShape({ data: payload }).uid, '')
})

test('pickImei: chỉ lấy ở địa chỉ getServerInfo hoặc getLoginInfo của zalo.me, không đoán', () => {
  // Zalo Web thật: getServerInfo có imei, getLoginInfo thì tham số đã mã hoá.
  assert.equal(core.pickImei(['https://wpa.chat.zalo.me/api/login/getServerInfo?imei=SRV-1234&type=30', 'https://wpa.chat.zalo.me/api/login/getLoginInfo?params=xyz&type=30']), 'SRV-1234')
  assert.equal(core.pickImei(['https://evil.com/api/login/getServerInfo?imei=ABCD1234']), '')
  const urls = ['https://wpa.chat.zalo.me/api/login/getLoginInfo?zpw_ver=1&imei=OLD-1234', 'https://other.zalo.me/x?imei=NOPE-1234', 'https://wpa.chat.zalo.me/api/login/getLoginInfo?zpw_ver=1&imei=NEW-5678']
  assert.equal(core.pickImei(urls), 'NEW-5678')
  assert.equal(core.pickImei(urls.slice(0, 2)), 'OLD-1234')
  assert.equal(core.pickImei(['https://evil.com/api/login/getLoginInfo?imei=ABCD1234', 'https://wpa.chat.zalo.me/api/login/getLoginInfo?imei=bad%20value']), '')
  assert.equal(core.pickImei([]), '')
})

// ── Hồ sơ chính chủ: ảnh và trạng thái số (dữ liệu giả, không có số thật) ──
const FAKE_FULL = '0912 345 678'
test('hồ sơ chính chủ: phân loại số chỉ trả trạng thái, cùng bảng quy tắc với backend', () => {
  const cases = [
    [FAKE_FULL, 'full'], ['+84 912 345 678', 'full'], ['84912345678', 'full'], ['091.234.5678', 'full'], ['(091) 234-5678', 'unverified'],
    ['091****678', 'hidden'], ['+84 9xx xxx 678', 'hidden'], ['0912•••678', 'hidden'],
    [null, 'missing'], [undefined, 'missing'], ['', 'missing'], ['   ', 'missing'],
    ['+1 415 555 0100', 'unverified'], ['0912345678 so 1', 'unverified'], ['0912345678, 0987654321', 'unverified'],
    ['091234567', 'unverified'], ['0212345678', 'unverified'], ['84212345678', 'unverified'], ['0112345678', 'unverified'], ['0312345678', 'full'], ['\uFEFF0912345678', 'unverified'], ['٠٩١٢٣٤٥٦٧٨', 'unverified'], ['0912\u200b345678', 'unverified'], ['9'.repeat(41), 'unverified'], [912345678, 'unverified'], [{}, 'unverified'],
  ]
  for (const [raw, status] of cases) assert.equal(core.classifyOwnPhone(raw), status, JSON.stringify(raw))
})

test('hồ sơ chính chủ: ảnh chỉ nhận HTTPS đúng miền, không tham số; thiếu trường là chưa biết', () => {
  const ok = 'https://s120-ava-talk.zadn.vn/a/b/c.jpg'
  assert.equal(core.validAvatarUrl(ok), true)
  for (const bad of [ok + '?sig=1', ok + '#x', 'http://s120-ava-talk.zadn.vn/a.jpg', 'https://s120-ava-talk.zadn.vn:443/a.jpg', 'https://s120-ava-talk.zadn.vn:8443/a.jpg',
    'https://u:p@s120-ava-talk.zadn.vn/a.jpg', 'https://S120-ava-talk.zadn.vn/a.jpg', 'https://s120-ava-talk.zadn.vn.evil.test/a.jpg', 'https://evil.test/s120-ava-talk.zadn.vn/a.jpg',
    'https://s120-ava-talk.zadn.vn/', 'https://s120-ava-talk.zadn.vn/a b.jpg', 'https://s120-ava-talk.zadn.vn/ả.jpg', 'https://s120-ava-talk.zadn.vn/' + 'a'.repeat(500), '', null, 1])
    assert.equal(core.validAvatarUrl(bad), false, String(bad))
  assert.deepEqual(core.readOwnProfile({ avatar: ok, phoneNumber: FAKE_FULL }), { avatar: ok, phone: 'full' })
  assert.deepEqual(core.readOwnProfile({ avatar: 'https://evil.test/a.jpg' }), { avatar: null })
  assert.deepEqual(core.readOwnProfile({ displayName: 'x' }), {})
  assert.doesNotMatch(JSON.stringify(core.readShape({ data: { profile: { userId: 'me', displayName: 'Tôi', phoneNumber: FAKE_FULL } } })), /912|345|678/)
})

test('hồ sơ chính chủ: bản chờ gửi giữ lần thấy mới nhất từng phần, đúng liên kết, thân PUT không có chữ số', () => {
  const t = 1_800_000_000_000
  const url = 'https://s240-ava-talk.zadn.vn/x.jpg'
  // Phần nền chỉ chép ảnh và trạng thái: số hay trường lạ trong sự kiện bị bỏ.
  const parts = core.profileParts({ kind: 'profile', ownerUid: 'A', avatar: { url, observedAt: t, extra: 1 }, phone: { status: 'full', observedAt: t, number: FAKE_FULL }, number: FAKE_FULL })
  assert.deepEqual(parts, { avatar: { url, observedAt: t }, phone: { status: 'full', observedAt: t } })
  assert.deepEqual(core.profileParts({ avatar: { url: 'https://evil.test/a.jpg', observedAt: t }, phone: { status: 'ẩn', observedAt: t } }), {})
  assert.deepEqual(core.profileParts({ avatar: { url, observedAt: 5 }, phone: { status: 'hidden', observedAt: 1.5 } }), {})
  const p1 = core.mergeProfile(null, parts, 'L1', 'A')
  assert.equal(p1.rev, 1)
  assert.equal(core.mergeProfile(p1, parts, 'L1', 'A'), p1) // lặp lại: không đổi
  const older = core.mergeProfile(p1, { phone: { status: 'hidden', observedAt: t - 1 } }, 'L1', 'A')
  assert.equal(older, p1) // cũ hơn: bỏ
  const p2 = core.mergeProfile(p1, { phone: { status: 'hidden', observedAt: t + 1 } }, 'L1', 'A')
  assert.deepEqual([p2.rev, p2.phone.status, p2.avatar.url], [2, 'hidden', url])
  const other = core.mergeProfile(p2, { phone: { status: 'missing', observedAt: t } }, 'L2', 'A') // liên kết khác: thay hẳn
  assert.deepEqual([other.link, other.avatar, other.phone.status], ['L2', undefined, 'missing'])
  assert.equal(core.mergeProfile(p2, {}, 'L2', 'B'), null)
  const body = core.profileBody(p1)
  assert.deepEqual(body, { zaloUserId: 'A', avatar: { observedAt: t, url }, phone: { observedAt: t, status: 'unverified' } }) // 'full' chưa có đường truyền riêng
  assert.doesNotMatch(JSON.stringify(body), /\d{6,}(?!\d*\b)|912|345 678/)
})

// ── Đồng bộ ban đầu (17/12/2026): công cụ đo dạng gói và bộ giữ tin gần nhất ──
test('shapeOf: chỉ tên trường an toàn, không giá trị; khoá giống mã thành map; giới hạn độ sâu và độ dài', () => {
  const hidden = { error_code: 0, data: { pin: '9876', threads: [{ is_group: 1, thread_id: '5550001234567' }, { is_group: 0, thread_id: '5550007654321' }] } }
  const a = core.shapeOf(hidden)
  assert.equal(a.sig, '{data{pin,threads[{is_group,thread_id}]},error_code}')
  assert.equal(a.max, 2)
  // gridInfoMap khoá bằng mã nhóm: chỉ còn "map" và dạng một giá trị, không mã nào.
  const groups = { data: { gridInfoMap: { 1234567890123: { name: 'Nhóm bí mật', totalMember: 3 }, 2234567890123: { name: 'Khác', totalMember: 4 } } } }
  const g = core.shapeOf(groups)
  assert.equal(g.sig, '{data{gridInfoMap:map{name,totalMember}}}')
  assert.equal(g.max, 2)
  // Khoá có dấu, khoảng trắng, quá dài hoặc nhiều chữ số đều làm cả object thành map.
  for (const key of ['Anh Tuấn', 'u12345', 'x'.repeat(41), 'a-b', '0912345678']) assert.match(core.shapeOf({ [key]: { v: 1 } }).sig, /^map/)
  assert.equal(core.shapeOf({ u123: 1 }).sig, '{?}')
  assert.equal(core.shapeOf({ members: { MaiLan: 1 } }).sig, '{members{?}}')
  assert.equal(core.shapeOf({ members: { Can: 1 } }).sig, '{members{?}}', 'Can viết hoa không phải tên trường')
  assert.equal(core.shapeOf({ members: { To: 1 } }).sig, '{members{?}}')
  assert.equal(core.shapeOf({ A_N: 1 }).sig, '{?}')
  assert.equal(core.shapeOf({ members: { Content: 1 } }).sig, '{members{?}}', 'phân biệt hoa thường')
  const mapped = core.shapeOf({ members: { MaiLan: 1, TuanAnh: 2 } }).sig
  assert.match(mapped, /map/)
  assert.doesNotMatch(mapped, /MaiLan|TuanAnh/)
  assert.equal(core.shapeOf({ maiLan: 1 }).sig, '{?}')
  assert.equal(core.shapeOf({ lan: 1 }).sig, '{?}')
  assert.equal(core.shapeOf({ An: 1 }).sig, '{?}', 'tên riêng 2 chữ cái không là token')
  assert.doesNotMatch(core.shapeOf({ Linh: 1, An: 2 }).sig, /Linh|An/)
  assert.equal(core.shapeOf({ msgId: 1, uidFrom: 'x', content: 'y' }).sig, '{content,msgId,uidFrom}')
  assert.equal(core.shapeOf({ msgId: 1, uidFrom: 'x', idTo: 'z', dName: 'n', content: 'y', type: 1 }).sig, '{content,dName,idTo,msgId,type,uidFrom}')
  assert.equal(core.shapeOf({ ts: 1 }).sig, '{?}', 'khoá 2 ký tự không vào danh sách')
  assert.ok(['msgId', 'uidFrom', 'idTo', 'dName', 'content', 'type'].every(key => core.FIELD_NAMES.has(key)))
  assert.ok([...core.FIELD_NAMES].every(key => /^[a-z_]/.test(key) && key.length > 2), 'không có khoá chữ hoa đầu hoặc 1–2 ký tự')
  // Mảng giá trị đơn, giá trị đơn, null: không chép gì.
  assert.equal(core.shapeOf({ ids: ['5550001234567'], code: 5, text: 'xin chào', data: null }).sig, '{code,data,ids[],text}')
  assert.equal(core.shapeOf('chuỗi').sig, '')
  assert.equal(core.shapeOf(null).sig, '')
  // Sâu quá 4 lớp thì dừng; quá 30 khoá thì cắt; dài quá 300 ký tự thì cắt.
  assert.equal(core.shapeOf({ data: { msg: { message: { content: { type: 1 } } } } }).sig, '{data{msg{message{content{…}}}}}')
  const wide = Object.fromEntries([...core.FIELD_NAMES].filter(key => key.length === 3).slice(0, 35).map(key => [key, 1]))
  assert.match(core.shapeOf(wide).sig, /,…\}$/)
  assert.ok(core.shapeOf({ data: Object.fromEntries(Array.from({ length: 30 }, (_, i) => [`conversations_data_${i}`, { user: { group: 1 } }])) }).sig.length <= 300)
  // Không có giá trị nào lọt ra, kể cả số dài.
  const all = JSON.stringify([a, g, core.shapeOf({ data: { msgs: [{ msgId: '7316203948576204123', content: 'nội dung', uidFrom: '0' }] } })])
  assert.doesNotMatch(all, /\d{4,}|nội dung|Nhóm bí mật|9876/)
  // Object lớn: chỉ đi qua tối đa vài trăm nút.
  // Dữ liệu nhị phân (tin của Worker): không duyệt từng byte.
  const started = Date.now()
  assert.equal(core.shapeOf({ type: 'x', data: new Uint8Array(5_000_000) }).sig, '{data,type}')
  assert.ok(Date.now() - started < 50, 'duyệt từng byte của dữ liệu nhị phân')
  const big = { data: { msgs: Array.from({ length: 100000 }, () => ({ a: { b: { c: 1 } } })) } }
  assert.equal(core.shapeOf(big).max, 100000)
})

test('noteShape và shapeRows: đếm theo nguồn và dạng, giữ lần thấy đầu, trần số dòng; cleanShapes chỉ nhận dạng an toàn', () => {
  const table = core.createShapeTable()
  assert.equal(core.noteShape(table, 'json', { data: { pin: 'x', threads: [] } }, 3), true)
  assert.equal(core.noteShape(table, 'json', { data: { pin: 'y', threads: [{ thread_id: '1' }, { thread_id: '2' }] } }, 9), true)
  assert.equal(core.noteShape(table, 'json', 'không phải object', 9), false)
  core.noteShape(table, 'ws501', { data: { msgs: [] } }, 5)
  const rows = core.shapeRows(table)
  assert.deepEqual(rows.map(r => [r.nguon, r.n, r.t]), [['json', 1, 3], ['ws501', 1, 5], ['json', 1, 9]], 'xếp theo lần thấy đầu')
  const threads = rows.filter(r => r.dang.includes('threads'))
  assert.equal(threads.length, 2, 'mảng rỗng và mảng có phần tử là hai dạng khác nhau')
  assert.equal(threads.find(r => r.dang.includes('thread_id')).max, 2)
  const names = [...core.FIELD_NAMES]
  for (let i = 0; i < core.SHAPE_ROWS + 20; i++) core.noteShape(table, 'json', { data: { [names[i]]: 1 } }, 1)
  assert.equal(core.shapeRows(table).length, core.SHAPE_ROWS)
  assert.ok(table.other > 0)
  // Phần nền kiểm lại: nguồn lạ, ký tự lạ, số dài, số đếm hỏng đều bị bỏ.
  const { rows: clean, dropped: droppedRows } = core.cleanShapes([
    { nguon: 'json', dang: '{data{pin,threads[{thread_id}]}}', n: 2, t: 3, max: 1 },
    { nguon: 'ws601.1', dang: 'loi_giai_ma', n: 1, t: 0, max: 0 },
    { nguon: 'json', dang: '{u1234567}', n: 1, t: 0, max: 0 },
    { nguon: 'json', dang: '{"a":"b"}', n: 1, t: 0, max: 0 },
    { nguon: 'json', dang: '{MaiLan}', n: 1, t: 0, max: 0 },
    { nguon: 'evil', dang: '{data}', n: 1, t: 0, max: 0 },
    { nguon: 'json', dang: '{data}', n: -1, t: 0, max: 0 },
    'rác',
  ])
  assert.deepEqual(clean, [
    { nguon: 'json', dang: '{data{pin,threads[{thread_id}]}}', n: 2, t: 3, max: 1 },
  ])
  assert.equal(droppedRows, 7)
  const many = core.cleanShapes(Array.from({ length: 500 }, () => ({ nguon: 'json', dang: '{data}', n: 1, t: 0, max: 0 })))
  assert.equal(many.rows.length, core.SHAPE_ROWS)
  assert.equal(many.dropped, 350)
})

test('storageName và cleanStores: chỉ tên kho trong danh sách, dạng <tên><dấu># cho số dài, còn lại là ?', () => {
  const table = { TeamSales: '?', 'ĐỗA2': '?', 'Nhóm Bán Hàng': '?', db_3fa9c1e2b7d84a60_v2: '?', zdb_1234567890: 'zdb_#', 'cache.v12': '?', conversations: 'conversations',
    A_N: '?', group_123: '?', 'friends.group': '?', zdb_1234567890123_messages: '?', messages: 'messages', '?': '?', 'zdb_#': 'zdb_#', 'msg_99999999': '?', 'db-12345': 'db-#', 'Conversations': '?' }
  for (const [input, expected] of Object.entries(table)) {
    assert.equal(core.storageName(input), expected, input)
    assert.equal(core.storageName(core.storageName(input)), core.storageName(input), `idempotent: ${input}`)
  }
  assert.equal(core.storageName('a'.repeat(100)), '?')
  assert.equal(core.storageName(undefined), '?')
  assert.doesNotMatch(core.storageName('Tin nhắn của Tuấn <x>'), /Tin|Tuấn|nhắn/)
  const dbs = core.cleanStores([
    { name: 'zdb_1234567890123', stores: [{ name: 'conversations', count: 42 }, { name: 'msg_99999999', count: 7 }, { name: 'x', count: -1 }] },
    { name: 'khác', stores: 'không phải mảng' },
    null,
  ])
  assert.deepEqual(dbs, [
    { name: 'zdb_#', stores: [{ name: 'conversations', count: 42 }, { name: '?', count: 7 }] },
    { name: '?', stores: [] },
  ])
  assert.doesNotMatch(JSON.stringify(dbs), /\d{4,}/)
})

test('cleanShapes: bộ phân tích đúng ngữ pháp shapeOf; vòng noteShape → cleanShapes giữ nguyên dòng', () => {
  const row = dang => ({ nguon: 'json', dang, n: 1, t: 0, max: 0 })
  // khoá `?` được phép; tên lạ bị bỏ; khac tăng
  const mixed = core.cleanShapes([row('{data{?,msgId}}'), row('{data{MaiLan}}'), row('{123}'), row('{data{msgId1234}}'), row('{members{?}}'), row('map{content}'), row('{a,}'), row('{data'), row('')])
  assert.deepEqual(mixed.rows.map(r => r.dang), ['{data{?,msgId}}', '{members{?}}', 'map{content}'])
  assert.equal(mixed.dropped, 6)
  // đầu vào khac=2 ở phần nền: 2 + dòng bỏ (ở background); ở đây kiểm số dòng bỏ
  assert.equal(core.cleanShapes([row('{data}'), row('{MaiLan}')]).dropped, 1)
  assert.equal(core.cleanShapes([row('{123}')]).dropped, 1)
  assert.equal(core.cleanShapes([row('{123}')]).rows.length, 0)
  // gốc map: shapeOf bỏ ':' đầu nên chỉ nhận `map...`; `:map` ở gốc bị bỏ và cộng vào khac, `:map` lồng trong khoá vẫn nhận
  const rootMap = core.cleanShapes([row(':map'), row(':map{data}'), row('map'), row('map{data}'), row('map[{content}]'), row('{data:map{content}}'), row('[:map{data}]')])
  assert.deepEqual(rootMap.rows.map(r => r.dang), ['map', 'map{data}', 'map[{content}]', '{data:map{content}}', '[:map{data}]'])
  assert.equal(rootMap.dropped, 2)
  assert.equal(core.shapeOf({ gridInfoMap: { 1234567890123: { name: 'a' } } }).sig, '{?:map{name}}'.replace('?', 'gridInfoMap'))
  assert.equal(core.shapeOf({ 1234567890123: { name: 'a' } }).sig, 'map{name}')
  // dòng bị cắt ở SHAPE_MAX_LEN: đủ 300 ký tự, kết thúc bằng …
  const base = `{data${',data'.repeat(55)}${',?'.repeat(6)}` // 292 ký tự hợp lệ
  assert.equal(base.length, 292)
  const negative = `${base},MaiLan…`
  assert.equal(negative.length, 300)
  assert.equal(core.cleanShapes([row(negative)]).rows.length, 0, 'tên riêng bị cắt dở')
  assert.equal(core.cleanShapes([row(negative)]).dropped, 1)
  const positive = `${base},conten…`
  assert.equal(positive.length, 300)
  assert.equal(core.cleanShapes([row(positive)]).rows.length, 1, 'tiền tố của content là tên bị cắt hợp lệ')
  assert.equal(core.cleanShapes([row(`${base},123456…`)]).rows.length, 0, 'chữ số không phải tiền tố tên')
  assert.equal(core.cleanShapes([row(`${base},data{MaiLan…`)]).rows.length, 0, 'tên đã đọc trọn mà lạ')
  // vòng: 30 object mẫu đi qua noteShape rồi cleanShapes giữ nguyên dòng
  const samples = [
    { error_code: 0, data: { pin: 'x', threads: [{ is_group: 1, thread_id: '5550001234567' }] } },
    { data: { gridInfoMap: { 1234567890123: { name: 'a', totalMember: 3 } } } },
    { members: { MaiLan: 1 } }, { members: { MaiLan: 1, TuanAnh: 2 } }, { A_N: 1 }, { ts: 1, type: 2 }, [], [{ msgId: 1 }], [[{ content: 'x' }]],
    { data: { msg: { user: { id: { e: 1 } } } } }, { msgs: [{ a: { b: { c: 1 } } }] }, { x: [] }, {}, { data: {} }, { data: { list: [{}] } },
    Object.fromEntries(Array.from({ length: 35 }, (_, i) => [`msg${i}`, 1])),
    Object.fromEntries(Array.from({ length: 45 }, (_, i) => [`k${i}`, { user: 1 }])),
    { data: Object.fromEntries(Array.from({ length: 30 }, (_, i) => [`conversations_data_${i}`, { user: { group: 1 } }])) },
    { data: [{ members: [{ msgId: 1, content: { type: [1] } }] }] },
    { Tuan: { An: { Linh: 1 } } }, { u123: { v: 1 } }, { 'a-b': { c: 1 } }, { content: { data: { message: { text: { type: 1 } } } } },
    { type: 'x', data: new Uint8Array(10) }, { a: null, b: undefined, c: 1 }, { data: { msgs: Array.from({ length: 5 }, () => ({ a: { b: 1 } })) } },
    { data: Object.fromEntries([...core.FIELD_NAMES].slice(0, 30).map(key => [key, { data: { content: 1 } }])) },
    { data: Object.fromEntries([...core.FIELD_NAMES].slice(0, 12).map(key => [key, { data: { content: [{ msgId: 1 }] } }])) },
    { data: { a: { b: { c: { d: { e: 1 } } } } } }, { gridInfoMap: { MaiLan: { Tuan: 1 }, An: { Linh: 2 } } },
  ]
  assert.ok(samples.length >= 30)
  const table = core.createShapeTable()
  for (const sample of samples) core.noteShape(table, 'json', sample, 1)
  const noted = core.shapeRows(table)
  assert.ok(noted.length >= 20)
  const cleaned = core.cleanShapes(noted)
  assert.deepEqual(cleaned.rows.map(r => r.dang), noted.map(r => r.dang), 'mọi dòng shapeOf sinh ra phải qua cleanShapes')
  assert.equal(cleaned.dropped, 0)
  assert.ok(noted.some(r => r.dang.length === 300 && r.dang.endsWith('…')), 'có dòng bị cắt trong mẫu')
})

test('keepRecent: giữ tin gần nhất theo số tin và số ký tự, bỏ lô cũ nhất trước', () => {
  const m = (id, text = 'x') => ({ type: 'message', messageId: String(id), threadId: 't', senderId: 's', text })
  let list = []
  list = core.keepRecent(list, { owner: 'A', source: 'page', messages: [m(1), m(2)] }, 3, 100000)
  list = core.keepRecent(list, { owner: 'A', source: 'socket', command: 501, messages: [m(3), m(4)] }, 3, 100000)
  assert.deepEqual(list.flatMap(e => e.messages.map(x => x.messageId)), ['2', '3', '4'])
  list = core.keepRecent(list, { owner: 'A', source: 'page', messages: [m(5), m(6), m(7), m(8)] }, 3, 100000)
  assert.deepEqual(list.flatMap(e => e.messages.map(x => x.messageId)), ['6', '7', '8'])
  // Theo dung lượng: tin quá to đẩy các tin cũ ra.
  list = core.keepRecent(list, { owner: 'A', source: 'page', messages: [m(9, 'y'.repeat(5000))] }, 100, 5100)
  assert.deepEqual(list.flatMap(e => e.messages.map(x => x.messageId)), ['9'])
  // Lô rỗng không thêm gì; lô tự nó quá to thì chỉ giữ phần cuối.
  assert.equal(core.keepRecent(list, { owner: 'A', messages: [] }, 3, 100000), list)
  assert.deepEqual(core.keepRecent([], { owner: 'A', messages: [m(1, 'z'.repeat(9000)), m(2)] }, 10, 6000).flatMap(e => e.messages.map(x => x.messageId)), ['2'])
})

test('keepRecent: thước dung lượng là độ dài JSON, bỏ tin cũ nhất đến khi tổng ≤ trần', () => {
  const quote = i => ({ type: 'message', messageId: String(i).padStart(5, '0'), threadId: 't', senderId: 's', text: '"'.repeat(1690) })
  let list = []
  for (let i = 1; i <= 1000; i++) list = core.keepRecent(list, { owner: 'A', source: 'page', messages: [quote(i)] }, 1000, 2_000_000)
  const kept = list.flatMap(e => e.messages)
  const total = kept.reduce((sum, m) => sum + JSON.stringify(m).length, 0)
  assert.ok(total <= 2_000_000, `tổng ${total}`)
  assert.ok(kept.length < 1000 && kept.length > 500)
  assert.deepEqual(kept.map(m => m.messageId), Array.from({ length: kept.length }, (_, i) => String(1000 - kept.length + 1 + i).padStart(5, '0')), 'giữ tin mới nhất, đúng thứ tự')
  // một tin thêm vào thì tin cũ nhất ra đúng thước JSON
  const sizes = kept.map(m => JSON.stringify(m).length)
  assert.ok(list.every(e => e.sizes.length === e.messages.length && e.sizes.every(n => n > 1690)))
  assert.equal(sizes.length, kept.length)
})

test('latencySummary và pushRecent: số lần, trung vị và lớn nhất; chỉ giữ N giá trị gần nhất', () => {
  assert.deepEqual(core.latencySummary([]), { soLan: 0, trungViMs: null, lonNhatMs: null })
  assert.deepEqual(core.latencySummary([300, 100, 200]), { soLan: 3, trungViMs: 200, lonNhatMs: 300 })
  assert.deepEqual(core.latencySummary([100, 400]), { soLan: 2, trungViMs: 250, lonNhatMs: 400 })
  assert.deepEqual(core.pushRecent([1, 2, 3], 4, 3), [2, 3, 4])
  assert.deepEqual(core.pushRecent(undefined, 7, 3), [7])
  assert.deepEqual(core.pushRecent([1], -5, 3), [1], 'giá trị âm hoặc không phải số nguyên thì bỏ')
  assert.deepEqual(core.pushRecent([1], 1.5, 3), [1])
})

// ── 1.5.3: dạng bản ghi kho IndexedDB ──
const recordRows = (records, verified = []) => core.storeShapes({ samples: records.map(r => core.recordKeys(r)).filter(Boolean), verified: core.verifiedKeys(verified) })

test('recordKeys/storeShapes: chỉ tầng 1; giá trị object/mảng chỉ ghi kiểu, không liệt kê khoá con; không lộ tên người, số điện thoại, nội dung', () => {
  const record = { uid: '0912345678', name: 'Mai Lan', avatar: 'u', data: { 'Tuấn Anh': 1, item: 2 }, items: ['bí mật'] }
  // Một mẫu: data/items chưa xác minh → hai khoá `?` → map
  const rows = recordRows([record])
  assert.deepEqual(rows, [{ dang: 'map', n: 1 }])
  // keyPath/index xác minh data, items → chỉ tên khoá và kiểu
  const verified = recordRows([record, { ...record, uid: '0987654321', name: 'Tuấn Anh' }], ['data', 'items'])
  assert.deepEqual(verified, [{ dang: '{avatar,data{},items[],name,uid}', n: 2 }])
  const text = JSON.stringify([rows, verified])
  for (const secret of ['0912345678', '0987654321', 'Mai Lan', 'Tuấn Anh', 'bí mật', 'item"', 'item:']) assert.ok(!text.includes(secret), `lộ ${secret}`)
})

test('recordKeys/storeShapes: khoá tên người, khoá mã, >200 khoá và khoá đơn lẻ đều thành map', () => {
  assert.deepEqual(recordRows([{ MaiLan: 1, TuanAnh: 2 }]), [{ dang: 'map', n: 1 }])
  assert.deepEqual(recordRows([{ 123456789: {} }]), [{ dang: 'map', n: 1 }])
  assert.deepEqual(recordRows([Object.fromEntries(Array.from({ length: 250 }, (_, i) => [`name${i % 3}k${i}`, i]))]), [{ dang: 'map', n: 1 }])
  assert.deepEqual(core.recordKeys(Object.fromEntries(Array.from({ length: 250 }, (_, i) => [`k${i}`, i]))), { map: true })
  // {data:{item:1}}: một khoá → map; `item` không bao giờ xuất hiện
  const single = recordRows([{ data: { item: 1 } }], ['data'])
  assert.deepEqual(single, [{ dang: 'map', n: 1 }])
  assert.ok(!JSON.stringify(single).includes('item'))
  assert.deepEqual(recordRows([{ item: 1 }]), [{ dang: 'map', n: 1 }])
  // mảng, lá, null
  assert.deepEqual(recordRows([[1, 2], 'chuỗi', null, 7, new Uint8Array(4), new ArrayBuffer(2)]), [{ dang: '[]', n: 1 }])
})

test('storeShapes: khoá chỉ được ghi tên khi xác minh (a) keyPath/index hoặc (b) ở ≥2 mẫu mỗi mẫu ≥3 khoá thuộc từ điển', () => {
  // (b) item chỉ có ở 1 mẫu → `?`; zalo cũng 1 mẫu → `?`; mỗi bản ghi chỉ có 1 khoá `?`
  const rows = recordRows([{ uid: 1, name: 'a', avatar: 'b', item: 1 }, { uid: 2, name: 'c', avatar: 'd', zalo: 2 }])
  assert.deepEqual(rows, [{ dang: '{avatar,name,uid,?}', n: 2 }])
  assert.ok(!JSON.stringify(rows).includes('item') && !JSON.stringify(rows).includes('zalo'))
  // (b) cần ≥3 khoá từ điển trong mỗi mẫu: hai mẫu chỉ có 2 khoá từ điển → không xác minh
  assert.deepEqual(recordRows([{ uid: 1, name: 'a' }, { uid: 2, name: 'b' }]), [{ dang: 'map', n: 2 }])
  // (a) keyPath thuộc từ điển được giữ dù chỉ một mẫu, miễn bản ghi có ≥2 khoá xác minh; keyPath ngoài từ điển và tên index lạ không ra
  const keyed = core.storeShapes({ samples: [core.recordKeys({ userId: 9, uid: 8, other: 1 })], verified: core.verifiedKeys(['userId', 'uid.sub', 'khongCoTrongTuDien', ['x']]) })
  assert.deepEqual(keyed, [{ dang: '{uid,userId,?}', n: 1 }])
  assert.deepEqual([...core.verifiedKeys(['userId', 'uid.sub', 'khongCoTrongTuDien', 5, null])].sort(), ['uid', 'userId'])
  // > 40 khoá → map; 2 khoá lạ → map
  const wide = Object.fromEntries(Array.from({ length: 41 }, (_, i) => [`k${i % 1000}x`, i]))
  assert.deepEqual(recordRows([wide]), [{ dang: 'map', n: 1 }])
  assert.deepEqual(recordRows([{ uid: 1, name: 'a', avatar: 'b', lạ1: 1, la2: 2 }]), [{ dang: 'map', n: 1 }])
  // giá trị kiểu object/mảng/lá của khoá đã xác minh
  assert.deepEqual(recordRows([{ uid: 1, name: { first: 'x' }, avatar: [1] }], ['uid', 'name', 'avatar']), [{ dang: '{avatar[],name{},uid}', n: 1 }])
})

test('cleanRecordRows: phần nền dựng lại đúng { kho, dang, n }; kho ngoài 4 tên, dạng sai ngữ pháp/tên lạ, n sai, trường thừa → bỏ, cộng vào dropped; ≤40 dòng', () => {
  const ok = { kho: 'conversation', dang: '{avatar,name,uid,?}', n: 3, noiDung: 'tin nhắn bí mật', ten: 'Mai Lan' }
  const out = core.cleanRecordRows([ok, { kho: 'message', dang: 'map', n: 1 }, { kho: 'friend', dang: '[]', n: 2 }, { kho: 'group', dang: '{name,uid}', n: 1000 }])
  assert.deepEqual(out.rows, [
    { kho: 'conversation', dang: '{avatar,name,uid,?}', n: 3 }, { kho: 'message', dang: 'map', n: 1 }, { kho: 'friend', dang: '[]', n: 2 }, { kho: 'group', dang: '{name,uid}', n: 1000 },
  ])
  assert.equal(out.dropped, 0)
  const bad = [
    { kho: 'conversations', dang: 'map', n: 1 }, { kho: 'zdb_#', dang: 'map', n: 1 }, { kho: 'message', dang: '{MaiLan,uid}', n: 1 }, { kho: 'message', dang: '{name,uid{a}}', n: 1 },
    { kho: 'message', dang: '{uid,uid}', n: 1 }, { kho: 'message', dang: '{?,?}', n: 1 }, { kho: 'message', dang: '{}', n: 1 }, { kho: 'message', dang: '{name,uid}', n: 0 }, { kho: 'message', dang: '{name,uid}', n: 1001 },
    { kho: 'message', dang: '{name,uid}', n: 1.5 }, { kho: 'message', dang: '{name,uid}', n: '2' }, { kho: 'message', dang: 'Mai Lan', n: 1 }, { kho: 'message', dang: ':map', n: 1 }, { kho: 'message', dang: '{uid:1,name}', n: 1 },
    null, 'x', { kho: 'message', n: 1 },
  ]
  const cleaned = core.cleanRecordRows(bad)
  assert.deepEqual(cleaned.rows, [])
  assert.equal(cleaned.dropped, bad.length)
  const many = Array.from({ length: 55 }, () => ({ kho: 'group', dang: 'map', n: 1 }))
  const cut = core.cleanRecordRows(many)
  assert.equal(cut.rows.length, 40); assert.equal(cut.dropped, 15)
  assert.deepEqual(core.cleanRecordRows(undefined), { rows: [], dropped: 0 })
  // Dạng đầu ra của storeShapes luôn qua được bộ lọc nền
  for (const row of recordRows([{ uid: 1, name: 'a', avatar: 'b', x: 1 }, { uid: 1, name: { a: 1 }, avatar: [], y: 1 }], ['name'])) assert.ok(core.validRecordShape(row.dang), row.dang)
})

test('hiddenWaitSample: số đo từ lúc tải, từ lúc hook nạp, từ lúc đăng nhập; số sai chỉ bỏ riêng số đó; bằng nhau khi làm tròn vẫn nhận; sai docId/uid/docOrigin → null', () => {
  const docId = '12345678-1234-4234-8234-123456789abc'
  const base = { docId, uid: 'u1', docOrigin: 1_000_000.4, hookMs: 20, dangNhapMs: 5000, nhanLuc: 1_000_000 + 7000 }
  assert.deepEqual(core.hiddenWaitSample(base), { key: `${docId}|u1`, waited: 7000, sauHook: 6980, sauDangNhap: 2000 })
  assert.equal(core.hiddenWaitSample({ ...base, nhanLuc: 1_000_000.4 + 5000 }).sauDangNhap, 0, 'bằng nhau')
  assert.equal(core.hiddenWaitSample({ ...base, nhanLuc: 1_000_000.4 + 5000 - 0.4 }).sauDangNhap, 0, 'bằng nhau khi làm tròn')
  const noLogin = core.hiddenWaitSample({ ...base, dangNhapMs: undefined })
  assert.equal(noLogin.sauDangNhap, undefined); assert.equal(noLogin.sauHook, 6980)
  assert.equal(core.hiddenWaitSample({ ...base, hookMs: -1 }).sauHook, undefined)
  assert.equal(core.hiddenWaitSample({ ...base, hookMs: 1.5 }).sauHook, undefined)
  assert.equal(core.hiddenWaitSample({ ...base, dangNhapMs: 9000 }).sauDangNhap, undefined, 'đăng nhập sau lúc nhận: âm → bỏ')
  assert.equal(core.hiddenWaitSample({ ...base, nhanLuc: 1_000_000 + 3_700_000 }), null, 'quá 1 giờ: mọi số đều bỏ')
  for (const bad of [{ docId: 'x' }, { docId: undefined }, { uid: '' }, { docOrigin: undefined }, { docOrigin: 'a' }, { nhanLuc: undefined }]) assert.equal(core.hiddenWaitSample({ ...base, ...bad }), null, JSON.stringify(bad))
  assert.equal(core.hiddenWaitSample({ ...base, hookMs: undefined, dangNhapMs: undefined }).waited, 7000, 'thiếu hookMs/dangNhapMs vẫn có số `waited`')
})

test('validRecordShape/cleanRecordRows: ràng buộc H2 ở phần nền — cần ≥2 tên đã biết, ≤1 `?`, ≤40 khoá', () => {
  const rows = dang => core.cleanRecordRows([{ kho: 'friend', dang, n: 1 }])
  assert.equal(rows('{item}').rows.length, 0); assert.equal(rows('{item}').dropped, 1)
  assert.equal(rows('{?,?,name,uid}').rows.length, 0)
  assert.equal(rows('{?,name}').rows.length, 0, 'chỉ 1 tên đã biết')
  assert.equal(rows('{name}').rows.length, 0)
  assert.equal(rows('{item,name}').rows.length, 1)
  assert.equal(rows('{name,uid,?}').rows.length, 1)
  assert.equal(rows('map').rows.length, 1); assert.equal(rows('[]').rows.length, 1)
  const many = names => `{${names.join(',')}}`
  const known = [...core.FIELD_NAMES].slice(0, 41)
  assert.equal(rows(many(known.slice(0, 40))).rows.length, 1)
  assert.equal(rows(many(known)).rows.length, 0, '41 khoá')
})

// ── 1.6.0: danh sách hội thoại có sẵn trong trình duyệt ──
test('conversationChats: chỉ lấy userId/isGroup hợp lệ, nhóm bỏ chữ g, bỏ trùng, sai dạng được đếm, không trả trường nào khác', () => {
  const records = [
    { userId: '111', isGroup: false, displayName: 'Tên bí mật', avatar: 'a', memberIds: ['1'], label: null },
    { userId: 'g123', isGroup: true, displayName: 'Nhóm bí mật', topMember: 'x' },
    { userId: '456', isGroup: true },
    { userId: 'g123', isGroup: true }, // trùng
    { userId: '111', isGroup: false }, // trùng
    { userId: 'abc1', isGroup: false }, // chứa chữ
    { userId: '777', isGroup: 'true' }, // sai kiểu
    { userId: 888, isGroup: false }, // số, không phải chuỗi
    { userId: 'g', isGroup: true }, { userId: 'gg1', isGroup: true }, { userId: '9'.repeat(31), isGroup: false }, null, 'x',
  ]
  const out = core.conversationChats(records)
  assert.deepEqual(out.chats, [{ threadId: '111', isGroup: false }, { threadId: '123', isGroup: true }, { threadId: '456', isGroup: true }])
  assert.equal(out.read, records.length)
  assert.equal(out.bad, 8)
  assert.ok(!JSON.stringify(out).includes('bí mật'))
  for (const chat of out.chats) assert.deepEqual(Object.keys(chat).sort(), ['isGroup', 'threadId'])
  assert.deepEqual(core.conversationChats(undefined), { chats: [], read: 0, bad: 0 })
})

test('conversationChats: tối đa 600 bản ghi', () => {
  const records = Array.from({ length: 700 }, (_, i) => ({ userId: String(1000 + i), isGroup: false }))
  const out = core.conversationChats(records)
  assert.equal(out.chats.length, 600)
  assert.equal(out.read, 600)
})

test('isHiddenChat: nhóm ẩn theo mã có hoặc không có g, chat 1-1 theo đúng mã', () => {
  const hidden = new Set(['g123', '777'])
  assert.equal(core.isHiddenChat(hidden, { threadId: '123', isGroup: true }), true)
  assert.equal(core.isHiddenChat(hidden, { threadId: 'g123', isGroup: true }), true)
  assert.equal(core.isHiddenChat(new Set(['123']), { threadId: 'g123', isGroup: true }), true)
  assert.equal(core.isHiddenChat(hidden, { threadId: '123', isGroup: false }), false, 'chat 1-1 trùng số với nhóm ẩn thì không ẩn')
  assert.equal(core.isHiddenChat(hidden, { threadId: '777', isGroup: false }), true)
  assert.equal(core.isHiddenChat(hidden, { threadId: '777', isGroup: true }), true, 'nhóm: mã trần cũng tính là ẩn (an toàn)')
  assert.equal(core.isHiddenChat(null, { threadId: '1', isGroup: false }), false)
  const rows = [{ threadId: '123', isGroup: true }, { threadId: '5', isGroup: false }]
  assert.deepEqual(core.filterSelected(rows, new Set(rows.map(core.chatKey)), hidden), [rows[1]], 'filterSelected cũng loại nhóm ẩn theo mã g')
})

test('fillChats: giữ nguyên chat có sẵn, chỉ nối thêm cho tới khi đủ max, không đổi tên chat có sẵn', () => {
  const selected = [{ threadId: '1', isGroup: false, name: 'Mai', lastAt: 50 }, { threadId: '2', isGroup: true, name: 'Nhóm Hai', lastAt: 40 }]
  const rows = [{ threadId: '1', isGroup: false }, { threadId: '3', isGroup: false }, { threadId: '4', isGroup: true }, { threadId: '5', isGroup: true }]
  const names = new Map([['group:4', 'Nhóm Bốn'], ['group:5', 'Nhóm chưa rõ tên (có A)'], ['direct:1', '1']])
  const out = core.fillChats(selected, rows, 4, names, 'Nhóm chưa rõ tên')
  assert.deepEqual(out.chats.slice(0, 2), selected)
  assert.deepEqual(out.chats.slice(2), [{ threadId: '3', isGroup: false, name: '3', lastAt: 0 }, { threadId: '4', isGroup: true, name: 'Nhóm Bốn', lastAt: 0 }])
  assert.equal(out.added.length, 2)
  const full = core.fillChats(selected, rows, 2, names)
  assert.deepEqual([full.chats, full.added], [selected, []], 'đã đủ: không thêm, không bỏ')
  assert.equal(selected.length, 2, 'không sửa mảng đầu vào')
})

test('cleanListReport: chỉ số nguyên không âm và boolean/null', () => {
  const out = core.cleanListReport({ khopKho: 'có', soDoc: 3, soMoi: -1, soAn: 1.5, soHopLe: '2', hoanPutNhieuTab: 4, tenChat: 'x' })
  assert.equal(out.khopKho, null)
  assert.deepEqual([out.soDoc, out.soMoi, out.soAn, out.soHopLe, out.hoanPutNhieuTab], [3, 0, 0, 0, 4])
  assert.ok(!('tenChat' in out))
  assert.equal(core.cleanListReport({ khopKho: true }).khopKho, true)
  for (const value of Object.values(core.cleanListReport(undefined))) assert.ok(value === null || Number.isSafeInteger(value))
})

test('chatKeyForms: nhóm số có/không g là cùng một nhóm; mã khác và chat 1-1 chỉ có khoá của mình', () => {
  assert.deepEqual(core.chatKeyForms({ threadId: '123', isGroup: true }), ['group:123', 'group:g123'])
  assert.deepEqual(core.chatKeyForms({ threadId: 'g123', isGroup: true }), ['group:123', 'group:g123'])
  assert.deepEqual(core.chatKeyForms({ threadId: 'group-selected', isGroup: true }), ['group:group-selected'])
  assert.deepEqual(core.chatKeyForms({ threadId: '123', isGroup: false }), ['direct:123'])
  assert.equal(core.isHiddenChat(new Set(['g123']), { threadId: '123', isGroup: true }) && core.isHiddenChat(new Set(['123']), { threadId: 'g123', isGroup: true }), true)
})

// ── Bản đo bảng bên cạnh 1.6.1 ──────────────────────────────────────────────
const panelKeys = value => Object.keys(value).sort().map(key => value[key] && typeof value[key] === 'object' && !Array.isArray(value[key]) ? `${key}{${panelKeys(value[key]).join(',')}}` : key)

test('panelPathShape: giữ từ trong danh sách, # cho số, * cho mọi thứ khác', () => {
  assert.equal(core.panelPathShape('https://x.zalo.me/api/message/123456789/get?zpw_enk=abc'), '/api/message/#/get')
  assert.equal(core.panelPathShape('/chat/lananh'), '/chat/*')
  assert.equal(core.panelPathShape('/label/ab12cd34'), '/label/*')
  assert.equal(core.panelPathShape('/api/v2/getmsg'), '/api/*/getmsg')
  assert.equal(core.panelPathShape('/API/Labels#frag'), '/api/labels')
  assert.equal(core.panelPathShape(`/api/${'a'.repeat(90)}`), '/api/*')
  assert.equal(core.panelPathShape(`/${'api/'.repeat(30)}`), null, 'dài quá 80 ký tự')
})

test('cleanPanelProbe: dựng lại object, bỏ dòng bẩn, cắt theo trần, không lộ dữ liệu khách', () => {
  const clean = core.createPanelProbe()
  assert.deepEqual(core.cleanPanelProbe(clean), { value: clean, dropped: 0 })
  const dirty = {
    ...clean, soLanBam: 3, idChat: '987654321',
    thuocTinhKhop: [{ ten: 'data-id', doSau: 1, n: 2 }, { ten: 'data-khach-test491', doSau: 0, n: 1 }, { ten: 'x'.repeat(41), doSau: 0, n: 1 }, { ten: 'id', doSau: 0, n: -1 }, { ten: 'id', doSau: 9, n: 1 }],
    duongDanSauBam: [{ mau: '/chat/*', n: 1 }, { mau: '/chat/test491x', n: 1 }, { mau: '/a?b', n: 1 }],
    nhan: { ...clean.nhan, truongNhan: ['text', 'tenKhach'], duongDanNhan: [{ mau: '/label/#', n: 2 }] },
  }
  const { value, dropped } = core.cleanPanelProbe(dirty)
  assert.equal(dropped, 7)
  assert.deepEqual(value.thuocTinhKhop, [{ ten: 'data-id', doSau: 1, n: 2 }])
  assert.deepEqual(value.duongDanSauBam, [{ mau: '/chat/*', n: 1 }])
  assert.deepEqual(value.nhan.truongNhan, ['text'])
  assert.equal(value.soLanBam, 3)
  const text = JSON.stringify(value)
  assert.ok(!text.includes('987654321') && !text.includes('TEST-491') && !text.toLowerCase().includes('test491'))
  assert.deepEqual(panelKeys(value), panelKeys(core.createPanelProbe()))
  const many = core.cleanPanelProbe({ ...clean, thuocTinhKhop: Array.from({ length: 50 }, (_, i) => ({ ten: 'data-id', doSau: i % 9, n: 1, ...(i < 9 ? {} : { ten: 'class' }) })) })
  assert.ok(many.value.thuocTinhKhop.length <= 30)
  assert.deepEqual(core.cleanPanelProbe(null).value, clean)
  assert.deepEqual(core.cleanPanelProbe('x').value, clean)
})

test('notePanelLabels: chỉ giữ cờ và tên trường an toàn', () => {
  const probe = core.createPanelProbe()
  core.notePanelLabels(probe, { labelData: [{ id: 1, text: 'Khách VIP TEST-491', conversations: ['987654321'] }] })
  assert.equal(probe.nhan.jsonNhan, 1)
  assert.equal(probe.nhan.coTextChuoi, true)
  assert.equal(probe.nhan.textCoVeMaHoa, false)
  assert.equal(probe.nhan.coDanhSachChat, true)
  assert.ok(!JSON.stringify(probe).includes('TEST-491') && !JSON.stringify(probe).includes('987654321'))
  const vip = core.createPanelProbe()
  core.notePanelLabels(vip, [{ id: 2, text: 'VIP', conversations: [] }])
  assert.deepEqual([vip.nhan.jsonNhan, vip.nhan.coTextChuoi, vip.nhan.textCoVeMaHoa], [1, true, false])
  const coded = core.createPanelProbe()
  core.notePanelLabels(coded, { labelData: [{ id: 3, text: 'QUJDREVGR0hJSktMTU5PUFFSU1RVVg==', conversations: 'x' }] })
  assert.deepEqual([coded.nhan.textCoVeMaHoa, coded.nhan.coDanhSachChat], [true, false])
  const other = core.createPanelProbe()
  for (const value of [null, 5, 'x', {}, { labelData: 'x' }, [{ id: 1 }], [{ id: 1, text: 'a' }]]) core.notePanelLabels(other, value)
  assert.equal(other.nhan.jsonNhan, 0)
})

test('notePanelClick: cộng dòng khớp, tên lạ chỉ tăng thuocTinhLa, bảng có trần', () => {
  const probe = core.createPanelProbe()
  core.notePanelClick(probe, {
    attrs: [{ name: 'data-id', depth: 1 }, { name: 'data-khach-test491', depth: 0 }], selectedAttrs: ['aria-selected', 'data-khach-test491'],
    signals: { url: 'truoc300', urlHasChat: null, title: 'truoc1500', selected: 'truoc300', messages: null },
    paths: ['/api/message/#/get', '/label/*', '/labels', '/chat/test491x'],
  })
  assert.equal(probe.soLanBamKhopChat, 1)
  assert.deepEqual(probe.thuocTinhKhop, [{ ten: 'data-id', doSau: 1, n: 1 }])
  assert.deepEqual(probe.thuocTinhChon, [{ ten: 'aria-selected', n: 1 }])
  assert.equal(probe.thuocTinhLa, 2)
  assert.deepEqual([probe.treUrl, probe.treTieuDe, probe.treChon, probe.treTin], [{ truoc300: 1, truoc1500: 0 }, { truoc300: 0, truoc1500: 1 }, { truoc300: 1, truoc1500: 0 }, { truoc300: 0, truoc1500: 0 }])
  assert.deepEqual(probe.duongDanSauBam.map(row => row.mau), ['/api/message/#/get', '/label/*', '/labels'])
  assert.deepEqual(probe.nhan.duongDanNhan.map(row => row.mau), ['/label/*', '/labels'])
  assert.ok(!JSON.stringify(probe).toLowerCase().includes('test491'))
  for (let i = 0; i < 700; i++) core.notePanelClick(probe, { attrs: [{ name: PANEL_ATTR_SAMPLE[i % PANEL_ATTR_SAMPLE.length], depth: i % 9 }], paths: [`/${['api', 'chat', 'label', 'get', 'list'].map((_, j) => ['api', 'chat', 'label', 'get', 'list'][(i + j) % 5]).slice(0, 1 + (i % 5)).join('/')}/${i}/${i % 7 ? '*' : '#'}`] })
  assert.ok(probe.thuocTinhKhop.length <= 30 && probe.duongDanSauBam.length <= 20 && probe.nhan.duongDanNhan.length <= 20)
})
const PANEL_ATTR_SAMPLE = ['id', 'class', 'href', 'title', 'role', 'data-id', 'data-uid', 'aria-label', 'name', 'value']

test('panel: FIELD_NAMES có labels, danh sách cố định đủ', () => {
  assert.ok(core.FIELD_NAMES.has('labels') && core.FIELD_NAMES.has('labelData'))
  assert.ok(core.PANEL_ATTRS.has('data-conv-id') && core.PANEL_PATH_WORDS.has('getmsg') && !core.PANEL_PATH_WORDS.has('v2'))
})

test('panel port: panel-request chỉ có type, requestId, challenge', () => {
  assert.deepEqual(core.portMessage('panel-request', { requestId: 'abcdefgh', challenge: 'abc', extra: 1 }), { type: 'panel-request', requestId: 'abcdefgh', challenge: 'abc' })
})
test('panel port: đọc panel-grant/panel-error/panel-clear, sai dạng thì null', () => {
  const requestId = 'abcdefgh'; const grant = 'a'.repeat(43)
  assert.deepEqual(core.readPortMessage({ type: 'panel-grant', requestId, grant }), { type: 'panel-grant', requestId, grant })
  assert.equal(core.readPortMessage({ type: 'panel-grant', requestId, grant: grant.slice(1) }), null)
  assert.deepEqual(core.readPortMessage({ type: 'panel-error', requestId, reason: 'unknown' }), { type: 'panel-error', requestId, reason: 'crm-error' })
  assert.deepEqual(core.readPortMessage({ type: 'panel-error', requestId, reason: 'busy' }), { type: 'panel-error', requestId, reason: 'busy' })
  assert.deepEqual(core.readPortMessage({ type: 'panel-clear' }), { type: 'panel-clear' })
})
test('matchChatAttr: không token khớp → none; một chat → one kèm chat; hai chat → many; g123 và 123 cùng là một chat → one', () => {
  const a = { threadId: '123', isGroup: true }, b = { threadId: '456', isGroup: false }
  const known = new Map([['123', new Map([['group:123', a]])], ['g123', new Map([['group:g123', { ...a, threadId: 'g123' }]])], ['456', new Map([['direct:456', b]])]])
  assert.equal(core.matchChatAttr('x', known).kind, 'none')
  assert.deepEqual(core.matchChatAttr('123', known), { kind: 'one', chat: a })
  assert.equal(core.matchChatAttr('123 456', known).kind, 'many')
  assert.equal(core.matchChatAttr('123 g123', known).kind, 'one')
})
test('panelView: từng nhánh theo đúng thứ tự', () => {
  const chat = { threadId: '123', isGroup: true }; const v = { paired: true, uid: 'a', pairedUid: 'a', hiddenKnown: true, hidden: new Set(), serverChats: new Set(['group:123']), chat, hasToken: true }
  for (const [patch, expected] of [[{ paired: false }, 'not-paired'], [{ uid: 'b' }, 'blocked'], [{ hiddenKnown: false }, 'blocked'], [{ chat: null }, 'no-chat'], [{ chat: { blocked: true } }, 'blocked'], [{ hidden: new Set(['g123']) }, 'blocked'], [{ serverChats: new Set() }, 'blocked'], [{ hasToken: false }, 'need-crm'], [{}, 'group'], [{ chat: { threadId: '9', isGroup: false }, serverChats: new Set(['direct:9']) }, 'customer']]) assert.equal(core.panelView({ ...v, ...patch }).show, expected)
})
test('panelView: tab vừa mở là đang chờ, chat thật sự bị chặn thì không', () => {
  const v = { paired: true, uid: 'a', pairedUid: 'a', hiddenKnown: true, hidden: new Set(), serverChats: new Set(['direct:9']), chat: { threadId: '9', isGroup: false }, hasToken: true }
  for (const patch of [{ uid: '' }, { hiddenKnown: false }, { hiddenKnown: false, chat: null }]) assert.deepEqual(core.panelView({ ...v, ...patch }), { show: 'blocked', waiting: true })
  // Danh sách ẩn vượt giới hạn: bị chặn, không phải đang chờ; chưa rõ tài khoản thì vẫn là đang chờ.
  assert.deepEqual(core.panelView({ ...v, hiddenKnown: false, hiddenOver: true }), { show: 'blocked' })
  assert.deepEqual(core.panelView({ ...v, uid: '', hiddenKnown: false, hiddenOver: true }), { show: 'blocked', waiting: true })
  for (const patch of [{ uid: 'b' }, { uid: 'b', hiddenKnown: false }, { chat: { blocked: true } }, { hidden: new Set(['9']) }, { serverChats: new Set() }]) assert.deepEqual(core.panelView({ ...v, ...patch }), { show: 'blocked' })
})
test('screenName: gọn khoảng trắng, bỏ mã chat và dãy số dài', () => {
  const chat = { threadId: '123456', isGroup: true }
  assert.equal(core.screenName('  Chị \n Lan ', chat), 'Chị Lan')
  assert.equal(core.screenName('0912345678', chat), '0912345678')
  assert.equal(core.screenName('x'.repeat(500), chat).length, 200)
  for (const value of ['', '   ', null, undefined, '123456', 'g123456', '1234567890123456789', 'g1234567890123456789']) assert.equal(core.screenName(value, chat), '')
})
test('readShape: tên của mình từ gói phiên chỉ lấy khi đã đăng nhập', () => {
  const info = { avatar: 'ANH', name: ' Tôi ' }
  assert.equal(core.readShape({ data: { info, logged: true, session_chat_valid: true } }).selfName, 'Tôi')
  for (const data of [{ info, logged: false, session_chat_valid: true }, { info, logged: true }, { info: { name: 5 }, logged: true, session_chat_valid: true }]) assert.ok(!core.readShape({ data }).selfName)
})
test('chatRowOk: rộng 200 và 3 khoá khác nhau thì true; rộng 199, hoặc 3 khoá trùng nhau, hoặc 2 khoá + null thì false', () => {
  assert.equal(core.chatRowOk({ width: 200, siblingKeys: ['a', 'b', 'c'] }), true)
  for (const [width, siblingKeys] of [[199, ['a', 'b', 'c']], [200, ['a', 'a', 'a']], [200, ['a', 'b', null]]]) assert.equal(core.chatRowOk({ width, siblingKeys }), false)
})


test('1.8.0: nhịp, chọn nhóm và tiến độ', () => {
  const T = 1_800_000_000_000
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0), T + 15000)
  assert.equal(core.nextCallAt({ calls: [T] }, T + 1, 0.9999), T + 19999)
  const chats = Array.from({ length: 20 }, (_, i) => ({ threadId: String(i), isGroup: true, lastAt: i }))
  chats.push({ threadId: '20', isGroup: true }, { threadId: '21', isGroup: true, lastAt: 18 }, { threadId: '99', isGroup: false, lastAt: 100 })
  assert.deepEqual(core.pickSetupGroups(chats, new Set(['19'])), ['18', '21', ...Array.from({ length: 13 }, (_, i) => String(17 - i))])
  // 1.9.6: nhóm đã chốt giữ nguyên chỗ, nhóm có tin thật đứng trước nhóm chỉ có trong danh sách, không bao giờ quá 15.
  assert.deepEqual(core.pickSetupGroups(chats, new Set(), { max: 4, have: ['3'], isSeen: c => c.threadId === '0' }), ['3', '0', '19', '18'])
  assert.deepEqual(core.pickSetupGroups(chats, new Set(), { max: 2, have: ['5', '4'], isSeen: () => true }), ['5', '4'])
  assert.deepEqual(core.pickSetupGroups([], new Set(), { have: ['5'] }), ['5'])
  const rows = [1, 2, 3].map(i => ({ threadId: String(i), isGroup: true })).concat({ threadId: 'g3', isGroup: true })
  const pick = only => core.pickHistoryGroup({ chats: rows, hidden: new Set(), only })
  assert.deepEqual(pick(new Set(['1'])), { next: { crmThreadId: '1', groupId: '1' }, duplicates: [], needed: 1, finished: 0 })
  assert.deepEqual(pick(new Set()), { next: null, duplicates: [], needed: 0, finished: 0 })
  assert.equal(pick(null).needed + pick(null).finished, 3)
  assert.deepEqual(pick(null).duplicates, ['3'])
  const args = { connected: true, knowsHidden: true, synced: true, groups: null, historyPicked: { needed: 0, finished: 0 }, namesLeft: 0 }
  assert.equal(core.setupSteps(args).history.state, 'waiting')
  // 1.10.1: bước con đầu tiên chưa xong, để màn chuẩn bị nói rõ đang làm gì; xong hết thì -1.
  assert.equal(core.setupSteps(args).syncAt, -1)
  assert.equal(core.setupSteps({ ...args, synced: false, syncParts: [true, false, false, true] }).syncAt, 1)
  assert.equal(core.setupSteps({ ...args, synced: false, syncParts: [true, true, true, false] }).syncAt, 3)
  assert.equal(core.setupSteps(args).done, false)
  args.groups = []
  assert.equal(core.setupSteps(args).history.state, 'done')
  assert.equal(core.setupSteps(args).done, true)
  assert.equal(core.setupSteps(args).stopped, '')
  assert.equal(core.setupSteps({ ...args, halt: { reason: 'chua-ban-giao' } }).stopped, 'chua-ban-giao')
  assert.equal(core.setupSteps({ ...args, historyStatus: 'paused', historyReason: 'nhieu-tab' }).stopped, 'nhieu-tab')
  assert.equal(core.setupSteps({ ...args, restoreProblem: 'crm-chua-tra-ds', historyStatus: 'paused', historyReason: 'nhieu-tab' }).stopped, 'crm-chua-tra-ds')
  assert.equal(core.setupSteps({ ...args, restoreProblem: 'ds-crm-khac' }).stopped, 'ds-crm-khac')
  assert.equal(core.setupSteps({ ...args, restoreProblem: 'ds-crm-khac', halt: { reason: 'chua-ban-giao' } }).stopped, 'chua-ban-giao')
  const syncing = core.setupSteps({ ...args, synced: false, syncParts: [true, false, true, false] })
  assert.deepEqual([syncing.sync, syncing.syncDone, syncing.syncTotal], ['running', 2, 4])
  const partial = core.setupSteps({ ...args, groups: ['1'], historyPicked: { needed: 2, finished: 1 }, historyPart: 0.4, namesLeft: 2, namesMissing: 3, namesTotal: 5 })
  assert.deepEqual(partial.history, { state: 'running', done: 1, total: 3, part: 0.4 })
  assert.deepEqual(partial.names, { state: 'running', left: 2, missing: 3, total: 5 }) // nhóm đã hỏi mà chưa có tên không được tính là xong
  assert.equal(core.setupSteps({ ...args, groups: [], historyPart: 0.4 }).history.part, 0)
  assert.equal(core.setupSteps({ ...args, namesLeft: 3 }).names.total, 3)
  assert.equal(core.setupEtaMs({ historyLeft: 2, namesLeft: 21 }), 6 * 17500)
})

test('1.8.0: tìm chức năng không phân biệt dấu', () => {
  assert.equal(core.matchFeature('Ghi chú', 'ghi chu'), true)
  assert.equal(core.matchFeature('Tin mẫu', 'ghi chu'), false)
  assert.equal(core.matchFeature('Thẻ', ''), true)
  assert.equal(core.stopText('crm-chua-tra-ds'), 'Chưa lấy được danh sách chat từ CRM. Tiện ích tự thử lại mỗi phút.')
  assert.equal(core.stopText('ds-crm-khac'), 'Danh sách chat trên CRM có chat chưa có ở máy này. Bấm Bỏ qua, dùng luôn để dùng tiếp.')
})

test('friend: địa chỉ, tham số và mã định danh', () => {
  assert.equal(core.friendBase({ friend: ['https://api.zalo.me/path'] }), 'https://api.zalo.me')
  for (const url of ['http://zalo.me', 'https://evilzalo.me', 'https://zalo.me.evil.test']) assert.equal(core.friendBase({ friend: [url] }), '')
  assert.deepEqual(core.friendLookupParams({ phone: '+84901234567', imei: 'i' }), { phone: '84901234567', avatar_size: 240, language: 'vi', imei: 'i', reqSrc: 40 })
  assert.deepEqual(core.friendRequestParams({ peerUid: '123', message: 'hi', imei: 'i' }), { toid: '123', msg: 'hi', reqsrc: 30, imei: 'i', language: 'vi', srcParams: '{"uidTo":"123"}' })
  assert.equal(core.validPeerUid('123'), true); assert.equal(core.validPeerUid('1'.repeat(31)), false); assert.equal(core.validPeerUid(123), false)
})

test('friend: giấy phép và lý do từ chối', () => {
  assert.deepEqual(core.reserveDecision(200, { ttlMs: 10000, phone: '+84901234567' }, { q1: true, task: 'friend-lookup' }), { kind: 'proceed', ttlMs: 10000, payload: { phone: '+84901234567' } })
  assert.notEqual(core.reserveDecision(200, { ttlMs: 10000 }, { q1: true, task: 'friend-request' }).kind, 'proceed')
  for (const reason of ['khong-con-hop-le', 'da-moi']) assert.equal(core.reserveDecision(409, { reason }, {}).delayMs, 0)
  assert.equal(core.reserveDecision(409, { reason: 'tam-dung' }, {}).delayMs, 60000)
  assert.equal(core.reserveDecision(409, { reason: 'ngoai-gio', retryAfterMs: 3000 }, {}).delayMs, 3000)
})

test('friend: mã Zalo phân loại theo từng bước', async () => {
  for (const [step, codes] of [['lookup', { 216: 'not_found' }], ['request', { 0: 'invited', 215: 'unavailable', 222: 'friend', 225: 'friend' }]]) {
    for (const code of [0, 216, 225, 222, 215]) {
      const text = JSON.stringify(code ? { error_code: code } : { error_code: 0, data: {} })
      const result = await core.readFriendReply('', text, step)
      if (codes[code]) assert.equal(result.friendResult, codes[code])
      else if (code) assert.deepEqual(result, { reason: 'loi-zalo', errorCode: code })
      else assert.equal(result.friendResult, 'unavailable')
    }
  }
})

test('friend: nhịp cùng loại 5 giây và khác nhóm 15 giây', () => {
  const base = { mode: 'prepare', task: 'friend-lookup', nonce: '00000000-0000-4000-8000-000000000001', itemId: '00000000-0000-4000-8000-000000000002', uid: 'me', ownUid: 'me', hidden: new Set(), hiddenOwner: 'me', otherDocAge: null, usedNonces: new Set(), hasKey: true, hasBase: true, hasImei: true, hasVersion: true, busy: false }
  for (const task of ['friend-lookup', 'friend-request']) {
    const c = { ...base, task, peerUid: '123', lastWasFriend: true, sinceLastActive: 0 }
    assert.equal(core.preSendReason({ ...c, sinceSameKind: 4999 }), 'qua-som')
    assert.equal(core.preSendReason({ ...c, sinceSameKind: 5000 }), null)
    assert.equal(core.preSendReason({ ...c, lastWasFriend: false, sinceLastActive: 14999, sinceSameKind: 5000 }), 'qua-som')
    assert.equal(core.preSendReason({ ...c, lastWasFriend: false, sinceLastActive: 15000, sinceSameKind: 5000 }), null)
  }
})

test('1.9.6: lược đồ kho tin chỉ có tên trường và kiểu, không lộ giá trị', () => {
  const secret = 'Nội dung bí mật 0901234567'
  const record = extra => ({ msgId: '17123456789', content: secret, sendDttm: 1700000000000, body: '{"a":1}', enc: 'QUJDREVGR0hJSktMTU5PUFFSU1Q=', on: true, none: null, obj: { [secret]: 1 }, arr: [secret], u8412: secret, ...extra })
  const rows = core.fieldRows([record({ only: secret }), record()])
  assert.deepEqual(Object.fromEntries(rows.map(r => [r.ten, r.kieu.join()])), { arr: '[]', body: 'json', content: 'chu', enc: 'ma-hoa', msgId: 'chu-so', none: 'rong', obj: '{}', on: 'co', sendDttm: 'so' })
  assert.ok(!JSON.stringify(rows).includes('bí mật'))
  // Kho khoá theo dữ liệu (quá 40 tên khác nhau) thì bỏ hết.
  const many = Object.fromEntries(Array.from({ length: 50 }, (_, i) => ['k' + 'abcdefghij'[i % 10] + 'abcde'[Math.floor(i / 10)], 1]))
  assert.deepEqual(core.fieldRows([many, many]), [])
  assert.deepEqual(core.cleanFieldRows([{ ten: 'content', kieu: ['chu', secret], giaTri: secret }, { ten: secret, kieu: ['chu'] }, null]), [{ ten: 'content', kieu: ['chu'] }])
})

test('members: quá 500 người thì cắt và báo thiếu; dữ liệu lạ từ trang bị bỏ', () => {
  const info = { totalMember: 601, setting: { lockViewMember: 0 }, memVerList: Array.from({ length: 600 }, (_, i) => `${1000 + i}_0`) }
  const { ds, thieu } = core.readMembers(info, '5', new Set())
  assert.equal(ds.length, 500); assert.equal(thieu, true)
  assert.equal(core.readMembers({ ...info, totalMember: 3, memVerList: ['5_0', '1000_0', '1001_0'] }, '5', new Set()).thieu, false)
  assert.equal(core.cleanMembers({ ds: 'x' }), null); assert.equal(core.cleanMembers(null), null)
  assert.deepEqual(core.cleanMembers({ ds: [{ id: '7', ten: 'A', avt: 'x' }, { id: '7', ten: 'B' }, { id: 'x', ten: 'C' }], la: 1 }), { ds: [{ id: '7', ten: 'A' }], thieu: false })
  assert.deepEqual(core.cleanMembers({ khoa: true, ds: [{ id: '7' }] }), { khoa: true })
})

test('members: bước mời từ CRM mang mã người và mã nhóm; mã sai dạng thì để trống', () => {
  const itemId = '11111111-1111-4111-8111-111111111111', friend = { itemId, batchId: itemId, step: 'request', peerId: '9101', groupId: '1001' }
  assert.deepEqual(core.friendStepOf({ friend }), { itemId, batchId: itemId, step: 'request', peerId: '9101', groupId: '1001' })
  assert.equal(core.friendStepOf({ friend: { ...friend, groupId: 'x' } }).groupId, '')
  assert.ok(!('peerId' in core.friendStepOf({ friend: { ...friend, peerId: 'x' } })))
})

test('1.11.0: ảnh chat chỉ từ máy chủ ảnh của Zalo, đúng loại người hay nhóm', () => {
  const person = 'https://s120-ava-talk.zadn.vn/a/b.jpg', group = 'https://s75-ava-grp-talk.zadn.vn/a/b.jpg'
  assert.equal(core.chatAvatar(person, false), person); assert.equal(core.chatAvatar(group, true), group)
  assert.equal(core.chatAvatar('https://ava-talk.zadn.vn/b.jpg', false), 'https://ava-talk.zadn.vn/b.jpg')
  for (const [url, isGroup] of [[person, true], [group, false], ['http://s120-ava-talk.zadn.vn/a.jpg', false], [person + '?t=1', false], ['https://s120-ava-talk.zadn.vn.example.com/a.jpg', false], ['https://x-s120-ava-talk.zadn.vn/a.jpg', false], ['data:image/png;base64,AA', false], [null, false]]) assert.equal(core.chatAvatar(url, isGroup), null, String(url))
  assert.equal(core.avatarKey(person), core.avatarKey(person.replace('s120', 's240'))); assert.notEqual(core.avatarKey(person), core.avatarKey(group)); assert.equal(core.avatarKey(undefined), '')
  assert.deepEqual(core.rowAvatar([person, person.replace('s120', 's240')], false), { url: person, bo: [] })
  assert.deepEqual(core.rowAvatar([person, person.replace('b.jpg', 'c.jpg')], false), { url: null, bo: ['nhieu-anh'] }, 'hai ảnh khác nhau thì không đoán')
  assert.deepEqual(core.rowAvatar([person], true), { url: null, bo: ['nhom-ghep'] }, 'ảnh thành viên không thành ảnh nhóm')
  assert.deepEqual(core.rowAvatar([person + '?t=1'], false), { url: null, bo: ['sai-dang'] })
  const sized = n => `https://s${n}-ava-talk.zadn.vn/0/a/7/4/${n}/abc.jpg`
  assert.deepEqual(core.rowAvatar([sized(120), sized(240)], false), { url: sized(120), bo: [] }, 'cỡ ảnh nằm cả trong đường dẫn')
  assert.notEqual(core.avatarKey(sized(120)), core.avatarKey(sized(120).replace('abc', 'abd')))
  // Zalo Web thật có cả máy chủ mang số sau cỡ ảnh: vẫn là ảnh đại diện, và cùng ảnh đó với dạng ngắn.
  const numbered = person.replace('s120-', 's160-26-')
  assert.deepEqual(core.rowAvatar([numbered, person], false), { url: numbered, bo: [] })
  assert.equal(core.chatAvatar(numbered, true), null, 'ảnh người không thành ảnh nhóm')
  assert.ok(core.chatAvatar(group.replace(/\/\/(?:s\d+-)?/, '//s160-26-'), true))
  for (const host of ['s160-26-7-ava-talk', '26-ava-talk', 's160--ava-talk', 's160-2600-ava-talk']) assert.equal(core.validAvatarUrl(`https://${host}.zadn.vn/a.jpg`), false, host)
  assert.deepEqual(core.rowAvatar(['https://la.example.com/x.jpg?khoa=1', 'data:,x'], false), { url: null, bo: ['la.example.com'] })
})

test('1.20.0: nhận ảnh có chữ ký của máy chủ ảnh kiểu mới, đúng hai tham số key và time', () => {
  const signed = (time = 1802891962, key = 'aB3_x-9') => `https://s120-26-ava-talk.zadn.vn/204/abc.jpg?key=${key}&time=${time}`
  const group = 'https://s120-26-ava-grp-talk.zadn.vn/204/abc.jpg?key=a&time=1802891962'
  assert.equal(core.chatAvatar(signed(), false), signed()); assert.equal(core.chatAvatar(group, true), group); assert.equal(core.chatAvatar(signed(), true), null)
  const bare = signed().split('?')[0]
  for (const query of ['?key=a', '?time=1', '?time=1&key=a', '?key=&time=1', '?key=a&time=', '?key=a&time=x', '?key=a&time=1&zpw_sek=b', '?zpw_sek=b&key=a&time=1', '?key=a%20&time=1', '?key=a&time=1#x', '?key=a&time=1?key=a&time=1'])
    assert.equal(core.validAvatarUrl(bare + query), false, query)
  assert.equal(core.validAvatarUrl('https://la.example.com/a.jpg?key=a&time=1'), false)
  // Ký lại hay đổi cỡ vẫn là một ảnh; tệp khác là ảnh khác.
  assert.deepEqual(core.rowAvatar([signed(), signed(1802999999, 'khac').replace('s120', 's240')], false), { url: signed(), bo: [] })
  assert.notEqual(core.avatarKey(signed()), core.avatarKey(signed().replace('abc', 'abd')))
})

test('1.20.0: cùng một ảnh chỉ gửi lại khi hạn chữ ký xa hơn ít nhất 7 ngày', () => {
  const at = time => `https://s120-26-ava-talk.zadn.vn/204/abc.jpg?key=k&time=${time}`, now = 1802891962, day = 86400, plain = 'https://s120-ava-talk.zadn.vn/a.jpg'
  assert.equal(core.newerAvatar(undefined, at(now)), true); assert.equal(core.newerAvatar(at(now), undefined), false); assert.equal(core.newerAvatar(undefined, null), false)
  assert.equal(core.newerAvatar(at(now), at(now)), false); assert.equal(core.newerAvatar(at(now), at(now + 7 * day - 1)), false)
  assert.equal(core.newerAvatar(at(now), at(now + 7 * day)), true); assert.equal(core.newerAvatar(at(now + 7 * day), at(now)), false, 'không lùi về hạn cũ')
  assert.equal(core.newerAvatar(at(now), at(now).replace('abc', 'abd')), true); assert.equal(core.newerAvatar(plain, plain.replace('s120', 's240')), false)
})

test('1.11.0: danh sách chat giữ ảnh khi lên lại; ảnh thành viên chỉ nhận ảnh người hợp lệ', () => {
  const avatar = 'https://s120-ava-talk.zadn.vn/a.jpg'
  const { chats } = core.includeChats([{ threadId: '7', isGroup: false, name: 'A', avatar }], [{ threadId: '7', isGroup: false, name: 'A', lastAt: 5 }], new Set())
  assert.equal(chats.find(chat => chat.threadId === '7').avatar, avatar)
  const info = { totalMember: 3, setting: { lockViewMember: 0 }, memVerList: ['5_0', '7_0', '8_0'], currentMems: [{ id: '7', dName: 'A', avatar }, { id: '8', dName: 'B', avatar: 'https://la.example.com/b.jpg' }] }
  assert.deepEqual(core.readMembers(info, '5', new Set()).ds, [{ id: '7', ten: 'A', anh: avatar }, { id: '8', ten: 'B' }])
  assert.deepEqual(core.cleanMembers({ ds: [{ id: '7', ten: 'A', anh: avatar }, { id: '8', ten: 'B', anh: 'https://la.example.com/b.jpg' }] }).ds, [{ id: '7', ten: 'A', anh: avatar }, { id: '8', ten: 'B' }])
})

test('1.13.0: hỏi danh sách bạn bè mỗi ngày một lần, bấm cập nhật thì hỏi lại, mốc chờ được giữ, đổi tài khoản là hỏi mới', () => {
  const now = Date.UTC(2026, 0, 2), hour = 3600000, due = extra => core.contactDue({ uid: 'me', triedAt: now - hour, ...extra }, 'me', now)
  assert.equal(core.contactDue(undefined, 'me', now), true); assert.equal(core.contactDue(undefined, '', now), false)
  assert.equal(due({}), false); assert.equal(due({ asked: true }), true); assert.equal(due({ asked: true, retryAt: now + 1 }), false)
  assert.equal(due({ triedAt: now - 24 * hour }), true); assert.equal(due({ triedAt: now + hour }), true, 'đồng hồ bị vặn lùi')
  assert.equal(due({ uid: 'khac' }), true)
})
test('1.13.0: chỉ nói "chưa kết bạn" khi có cờ riêng hoặc đã có đủ danh sách', () => {
  const book = (yes, no, full) => ({ yes: new Set(yes), no: new Set(no), full })
  assert.equal(core.friendStateOf(book(['1'], [], false), '1'), 'yes'); assert.equal(core.friendStateOf(book([], [], false), '1'), '')
  assert.equal(core.friendStateOf(book([], ['1'], false), '1'), 'no'); assert.equal(core.friendStateOf(book([], [], true), '1'), 'no')
})
test('1.13.0: lý do CRM từ chối giữ nguyên mã, chuỗi lạ thành "khac"', () => {
  for (const code of ['dang-co-luot', 'het-han-ngay', 'het-han-gio', 'khong-phai-may-chinh', 'dung-an-toan']) assert.equal(core.crmReason(code), code)
  for (const bad of ['Có chữ', 'a b', '<b>', '', 'x'.repeat(41), null]) assert.ok(['khac', 'null'].includes(core.crmReason(bad)))
})

// ── 1.15.0: nhân viên bấm "Lấy thêm tin cũ" ──
test('1.15.0 planHistoryPage `more`: nhóm đã đủ 100 vẫn nhận trọn một trang, giữ trạng thái đã chốt, nhớ con trỏ và lúc hết tin', () => {
  const many = Array.from({ length: 50 }, (_, i) => msg(i + 1))
  const plan = (page, existing, more = true) => core.planHistoryPage({ messages: many, groupId: '123', crmThreadId: 'g123', hidden: new Set(), page: { next: '77', hasMore: 1, isOld: 1, count: 50, ...page }, more, existing: emptyExisting({ historyCount: 100, calls: 3, done: true, doneReason: 'du-100', ...existing }) })
  let out = plan({}, {})
  assert.deepEqual([out.puts.length, out.countAfter, out.overCap], [50, 150, 0])
  assert.deepEqual(out.group, { done: true, doneReason: 'du-100', cursor: '77', isOld: 1 })
  assert.equal(plan({}, {}, false).puts.length, 0) // phần tự động vẫn dừng ở 100
  assert.equal(plan({ hasMore: 0 }, {}).group.ended, true)
  assert.equal(plan({ next: null }, {}).group.ended, true)
  assert.equal(plan({ next: null, hasMore: 0, count: 0, endCode: -69 }, {}).group.ended, true)
  // Chốt vì hết lượt khi mới có 60 tin: lấy thêm không mở lại phần tự động.
  out = plan({}, { historyCount: 20, calls: 1, doneReason: 'het-luot' })
  assert.deepEqual([out.group.done, out.group.doneReason, out.countAfter], [true, 'het-luot', 70])
  // Nhóm phần tự động chưa lấy: bấm một lần rồi phần tự động đi tiếp trang sau.
  out = plan({}, { historyCount: 0, calls: 1, done: false, doneReason: '' })
  assert.deepEqual(out.group, { done: false, doneReason: '', cursor: '77', isOld: 1 })
})
test('1.15.0 historyEnded: đọc được cả bản ghi của bản cũ', () => {
  const g = extra => ({ calls: 2, cursor: '77', done: true, doneReason: 'du-100', ...extra })
  assert.deepEqual([undefined, g(), g({ doneReason: 'het-luot' }), { calls: 1, cursor: null, done: false, doneReason: '' }, { calls: 0, cursor: null, done: true, doneReason: 'trung-ma' }].map(core.historyEnded), [false, false, false, false, false])
  assert.deepEqual([g({ ended: true }), g({ doneReason: 'het-tin' }), g({ doneReason: 'zalo-10002' }), g({ doneReason: 'khong-con-tro' }), g({ cursor: null })].map(core.historyEnded), [true, true, true, true, true])
})
test('1.20.0 roundGroups: mọi nhóm CRM đã nhận trừ nhóm ẩn, trùng mã và đã hết tin; nhóm vừa có tin đi trước', () => {
  const g = (threadId, lastAt) => ({ threadId, isGroup: true, lastAt })
  const many = Array.from({ length: 40 }, (_, i) => g(String(7000 + i), i + 1))
  assert.equal(core.roundGroups({ chats: many, hidden: new Set() }).length, 40, 'không bị giới hạn 15 nhóm')
  const chats = [g('1001', 5), g('g1002', 9), g('1003', 7), g('1004', 1), g('1005', 3), g('g1005', 4), { threadId: '555', isGroup: false, lastAt: 99 }, g('1006')]
  const groups = { 1004: { done: true, doneReason: 'het-tin' }, 1001: { done: true, doneReason: 'du-100', cursor: '7', calls: 2 } }
  assert.deepEqual(core.roundGroups({ chats, hidden: new Set(['1003']), groups }), ['1002', '1001', '1006'])
})
test('1.20.0 roundView: chỉ của đúng lần ghép và đúng tài khoản, chỉ có số đếm; hết việc thì chốt', () => {
  const round = { id: 'x', link: 'L', uid: 'U', status: 'running', reason: '', left: ['1001', '1002'], total: 5, failed: 1, people: 3, asked: 2, peopleTotal: 5, added: 40, tin: 60, at: 1 }
  for (const [link, uid] of [['M', 'U'], ['L', 'V'], ['', 'U'], [null, undefined]]) assert.equal(core.roundView(round, link, uid), null)
  assert.equal(core.roundView(null, 'L', 'U'), null)
  assert.deepEqual(core.roundView(round, 'L', 'U'), { status: 'running', reason: '', done: 2, total: 5, failed: 1, peopleDone: 2, peopleTotal: 5, peopleReason: '', added: 40, tin: 60, etaMs: 5 * 17500, overDay: false })
  assert.equal(core.settleRound(round), round)
  assert.equal(core.settleRound({ ...round, left: [] }).status, 'running')
  assert.deepEqual(['status', 'reason'].map(key => core.settleRound({ ...round, status: 'paused', reason: 'nguoi-dung', left: [], people: 0 })[key]), ['done', ''])
  assert.deepEqual([0, 1, 60, 61].map(core.roundEtaMs), [0, 17500, 1050000, 3617500])
  assert.equal(core.roundView({ ...round, left: Array(201).fill('1'), total: 201, people: 0 }, 'L', 'U').overDay, true)
})

test('1.16.0: gói xin tin cũ đúng định dạng, con trỏ lạ thì không tạo gói', () => {
  const bytes = core.encodeOldRequest('123', 'crm_1')
  assert.deepEqual([...bytes.slice(0, 4)], [1, 254, 1, 1])
  assert.deepEqual(JSON.parse(new TextDecoder().decode(bytes.slice(4))), { first: true, lastId: '123', preIds: [], req_id: 'crm_1' })
  assert.equal(JSON.parse(new TextDecoder().decode(core.encodeOldRequest(null, 'x').slice(4))).lastId, null)
  for (const odd of ['abc', '-1', '1e5']) assert.equal(core.encodeOldRequest(odd, 'x'), null, odd)
})
test('1.16.0: thứ tự các lần bấm Tải thêm chat cũ', () => {
  const step = old => core.oldChatsStep({ link: 'a', ...old }, 'a')
  assert.equal(core.oldChatsStep(null, 'a'), 'group-list')
  assert.equal(core.oldChatsStep(undefined, undefined), 'group-list', 'chưa ghép: hai bên cùng trống không phải là cùng một ô')
  assert.equal(core.oldChatsStep({ link: 'khac', listed: true, ended: true }, 'a'), 'group-list', 'ô của lần ghép khác không tính')
  assert.equal(step({ listed: true }), 'old-messages')
  assert.equal(step({ skipList: true }), 'old-messages', 'danh sách nhóm vừa hỏng')
  assert.equal(step({ ended: true, skipList: true }), 'group-list', 'hết chat cá nhân thì thử lại danh sách nhóm')
  assert.equal(step({ listed: true, ended: true }), null)
  // Con trỏ chỉ lùi về tin cũ hơn; lô rỗng là hết; hai lô liền không lùi được cũng là hết.
  assert.deepEqual({ ...core.oldChatsNext({}, { tin: 3, cuNhat: '90' }) }, { cursor: '90', stuck: 0, ended: false, skipList: false })
  assert.deepEqual({ ...core.oldChatsNext({ cursor: '90' }, { tin: 0, cuNhat: '' }) }, { cursor: '90', stuck: 0, ended: true, skipList: false })
  assert.equal(core.oldChatsNext({}, { tin: 0, cuNhat: '' }).ended, false, 'lô đầu tiên rỗng thì vẫn cho bấm lại')
  const once = core.oldChatsNext({ cursor: '90' }, { tin: 3, cuNhat: '95' })
  assert.deepEqual([once.cursor, once.ended, core.oldChatsNext({ ...once }, { tin: 3, cuNhat: '90' }).ended], ['90', false, true])
})
test('1.16.0: trạng thái của nút Tải thêm chat cũ', () => {
  const view = (old, now = 1000) => core.oldChatsView(old && { link: 'a', at: 0, ...old }, 'a', now)
  assert.equal(core.oldChatsView(null, null, 0), null)
  assert.equal(view(null).status, 'idle')
  assert.equal(view({ status: 'waiting', part: 'groups' }).status, 'waiting')
  assert.deepEqual([view({ status: 'waiting' }, core.MORE_WAIT_MS).status, view({ status: 'waiting' }, core.MORE_WAIT_MS).reason], ['error', 'qua-lau'])
  const done = view({ status: 'done', part: 'people', added: 4, listed: true, ended: true })
  assert.deepEqual([done.status, done.added, done.ended], ['done', 4, true])
  const later = view({ status: 'done', added: 4, listed: true, ended: true }, core.MORE_WAIT_MS)
  assert.deepEqual([later.status, later.ended], ['idle', true], 'kết quả cũ không hiện mãi, nhưng vẫn nhớ là đã hết')
})

test('send-text: hằng số, địa chỉ và tham số', () => {
  assert.deepEqual([core.SEND_TASK, core.SEND_TEXT_MAX], ['send-text', 2000])
  const map = { chat: ['https://c.zalo.me/x/y'], group: ['https://g.zalo.me/z'] }
  assert.equal(core.chatBase(map), 'https://c.zalo.me')
  for (const bad of [null, {}, { chat: [] }, { chat: ['http://c.zalo.me'] }, { chat: ['https://zalo.me.evil.test'] }, { chat: ['https://u:p@c.zalo.me'] }]) assert.equal(core.chatBase(bad), '')
  const version = { ver: '1', type: '2' }
  assert.equal(core.sendTextUrl({ map, version, isGroup: false }), 'https://c.zalo.me/api/message/sms?nretry=0&zpw_ver=1&zpw_type=2')
  assert.equal(core.sendTextUrl({ map, version, isGroup: true }), 'https://g.zalo.me/api/group/sendmsg?nretry=0&zpw_ver=1&zpw_type=2')
  assert.throws(() => core.sendTextUrl({ map: {}, version, isGroup: false }))
  const args = { text: 'a', clientId: '9', imei: 'I', threadId: '5' }
  assert.deepEqual(core.sendTextParams({ ...args, isGroup: false }), { message: 'a', clientId: 9, imei: 'I', ttl: 0, toid: '5' })
  assert.deepEqual(core.sendTextParams({ ...args, isGroup: true }), { message: 'a', clientId: 9, ttl: 0, visibility: 0, grid: '5' })
})

test('send-text: clientId đi dạng số khi còn an toàn, quá mức thì giữ chuỗi', () => {
  const sent = clientId => core.sendTextParams({ text: 'a', clientId, imei: 'I', threadId: '5', isGroup: false }).clientId
  assert.equal(sent('9007199254740991'), 9007199254740991)
  for (const big of ['9007199254740992', '9'.repeat(30)]) assert.equal(sent(big), big)
})

test('classifySend: chat ẩn chỉ còn lý do chung', () => {
  const verdict = answer => ({ ...core.classifySend(answer) })
  assert.deepEqual(verdict({ phase: 'truoc-phat', reason: 'chat-an' }), { outcome: 'not-sent', reason: 'khong-gui-duoc' })
  assert.ok(core.PRE_SEND_REASONS.includes('phien-bi-ngat'))
  for (const reason of core.PRE_SEND_REASONS.filter(r => r !== 'chat-an' && r !== 'loi-tai-anh')) assert.deepEqual(verdict({ phase: 'truoc-phat', reason }), { outcome: 'not-sent', reason: 'chua-goi' }, reason)
  assert.deepEqual(verdict({ phase: 'truoc-phat', reason: 'loi-tai-anh', errorCode: 5 }), { outcome: 'not-sent', reason: 'loi-tai-anh' })
  assert.deepEqual(verdict({ phase: 'sau-phat', reason: 'da-gui', msgId: '7' }), { outcome: 'sent', msgId: '7' })
  assert.deepEqual(verdict({ phase: 'sau-phat', reason: 'da-gui', msgId: '7', photoUrl: 'https://p/a.jpg', thumbUrl: 'javascript:1' }), { outcome: 'sent', msgId: '7', photoUrl: 'https://p/a.jpg' })
  assert.deepEqual(verdict({ phase: 'sau-phat', reason: 'loi-zalo', errorCode: -5 }), { outcome: 'zalo-error', errorCode: -5 })
})

test('classifySend: không chắc chưa gọi thì là không rõ', () => {
  const unknown = [null, undefined, 'x', {}, { phase: 'truoc-phat' }, { phase: 'truoc-phat', reason: 'la-hoac' }, { phase: 'sau-phat', reason: 'chat-an' },
    ...['khong-ro', 'loi-mang', 'loi-giai-ma', 'sai-du-lieu'].map(reason => ({ phase: 'sau-phat', reason })),
    ...[undefined, '0', '012', 7, '1'.repeat(31)].map(msgId => ({ phase: 'sau-phat', reason: 'da-gui', msgId })),
    ...[undefined, 0, '5', 1.5, 2 ** 31, -(2 ** 31) - 1].map(errorCode => ({ phase: 'sau-phat', reason: 'loi-zalo', errorCode }))]
  for (const answer of unknown) assert.deepEqual({ ...core.classifySend(answer) }, { outcome: 'unknown' }, JSON.stringify(answer))
})

test('lượt dùng trang: gửi tin chen trước ba việc khác đang đợi, không bao giờ có hai người giữ', async () => {
  const turn = core.createPageTurn(), order = []
  let holding = 0
  const job = async (kind, name) => {
    const release = await turn.acquire(kind)
    holding++; assert.equal(holding, 1, `${name} giữ cùng lúc với người khác`); assert.equal(turn.holder(), kind)
    order.push(name)
    await new Promise(resolve => setImmediate(resolve))
    holding--; release(); release() // gọi hai lần vô hại
  }
  const first = await turn.acquire('other')
  const jobs = [job('other', 'a'), job('other', 'b'), job('other', 'c'), job('send', 'gửi')]
  assert.equal(turn.holder(), 'other')
  first(); first()
  await Promise.all(jobs)
  assert.deepEqual(order, ['gửi', 'a', 'b', 'c'])
  assert.equal(turn.holder(), '')
})

test('lượt dùng trang: release hai lần không thả chỗ của người sau, changed() báo mỗi lần đổi người giữ', async () => {
  const turn = core.createPageTurn()
  let seen = turn.changed()
  const first = await turn.acquire('other')
  await seen
  const second = turn.acquire('other')
  seen = turn.changed()
  first()
  await seen
  const release = await second
  first()
  assert.equal(turn.holder(), 'other', 'release cũ không được thả chỗ của lượt sau')
  release()
  assert.equal(turn.holder(), '')
})

test('phần nền thức dậy giữa lượt gửi: theo pha, không bao giờ gọi Zalo', () => {
  assert.equal(core.sendWakeDecision('preparing'), 'drop')
  assert.equal(core.sendWakeDecision('claiming'), 'not-sent')
  assert.equal(core.sendWakeDecision('sending'), 'unknown')
  assert.equal(core.sendWakeDecision('la'), 'unknown', 'pha lạ thì không được nói là chưa gửi')
})

test('tin của mình giữ cliMsgId để đếm, pickMessage không đưa trường đó vào hàng đợi', () => {
  const raw = { msgId: '900', cliMsgId: '1700000000123', uidFrom: '0', idTo: '42', ts: '1700000000000', msgType: 'webchat', content: 'x' }
  const mine = core.normalizeMessage(raw, false, 'me')
  assert.equal(mine.cliMsgId, '1700000000123')
  assert.equal('cliMsgId' in core.pickMessage(mine), false)
  assert.equal('cliMsgId' in core.normalizeMessage({ ...raw, uidFrom: '77' }, false, 'me'), false, 'tin của khách không cần')
})

// ── Gửi ảnh (1.18.0) ──
test('ảnh: thông tin CRM giao phải đủ và hợp lý; cỡ mỗi phần lấy từ cài đặt trang', () => {
  const photo = { extension: 'jpg', width: 640, height: 480, size: 100 }
  assert.ok(core.validPhoto(photo))
  for (const bad of [null, {}, { ...photo, extension: 'gif' }, { ...photo, width: 0 }, { ...photo, height: 1.5 }, { ...photo, size: 0 }, { ...photo, size: core.PHOTO_MAX + 1 }, { ...photo, width: '640' }]) assert.equal(core.validPhoto(bad), false, JSON.stringify(bad))
  const size = value => core.photoChunkSize({ features: { sharefile: { chunk_size_file: value } } })
  assert.deepEqual([size(1048576), size('1048576'), size(10), size(undefined), core.photoChunkSize(null)], [1048576, 1048576, 3145728, 3145728, 3145728])
  assert.deepEqual([core.validPhotoTtl(80000), core.validPhotoTtl(90001), core.validTtl(80000)], [true, false, false])
})
test('ảnh: mã hoá base64 ảnh nhiều MB không vỡ', () => {
  const bytes = new Uint8Array(5 * 1024 * 1024 + 7).map((_, i) => i * 31)
  assert.equal(core.toBase64(bytes), Buffer.from(bytes).toString('base64'))
})
test('ảnh: phần nền bị tắt lúc đang tải ảnh là "chưa gửi", đã gọi gửi thì "không rõ"', () => {
  assert.deepEqual(['preparing', 'claiming', 'uploading', 'sending'].map(core.sendWakeDecision), ['drop', 'not-sent', 'not-sent', 'unknown'])
})

// ── Tên, ảnh bạn bè và ảnh người gửi (chỉ khi chủ tài khoản đã đồng ý) ──
const ANH = 'https://s120-ava-talk.zadn.vn/a/b/c/1/120/p.jpg'
const ANH_NHOM = 'https://s120-ava-grp-talk.zadn.vn/a/b/c/1/120/g.jpg'

test('tên người: gộp khoảng trắng, bỏ ký tự điều khiển, cắt 200; chỉ là số điện thoại thì trống', () => {
  assert.equal(core.PEOPLE_MAX, 5000)
  assert.equal(core.personName('  Lan \n\t Anh '), 'Lan Anh')
  assert.equal(core.personName('L\u0000a\u0007n\u0085'), 'Lan')
  for (const phone of ['0912 345 678', '+84 912-345-678', '(028) 3812.3456',
    // Trùng ví dụ của ZaloPersonalPeopleListTests (IsPhoneOnly): ký tự ẩn loại Cf không cứu được một số điện thoại.
    '\u202A+84 912 345 678\u202C', '\u200B0912\u200B345678\uFEFF', '\u00010912 345 678']) assert.equal(core.personName(phone), '', JSON.stringify(phone))
  // Gạch ngang dài, chữ số toàn chiều rộng và ký tự không hiện (ngoài loại Cf). Trùng Phone_only_names_in_disguise ở backend.
  for (const phone of ['0912\u2013345\u2013678', '0912\u2014345 678', '\u221284 912 345 678', '\uFF10\uFF19\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16\uFF17\uFF18', '\uFF08\uFF10\uFF19\uFF11\uFF09 234\uFF0E5678',
    '0912\uFE0F345678', '\u31640912345678', '0912\u034F345678', '\u28000912 345 678']) assert.equal(core.personName(phone), '', JSON.stringify(phone))
  for (const name of ['Lan \u2013 0912345678', 'Nhà 12\u201314', 'Lan\u3164 0912345678', 'Kho \uFF11\uFF12\uFF13\uFF14\uFF15\uFF16\uFF17', '\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16', '12\u201334', 'Lan \u2764\uFE0F 2']) assert.equal(core.personName(name), name, JSON.stringify(name))
  // Chữ số Ả Rập-Ấn, Devanagari và chữ số toán học (ngoài BMP), trùng ví dụ của bên CRM.
  for (const phone of ['\u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669', '\u0966\u0967\u0968\u0969\u096A\u096B\u096C\u096D\u096E\u096F',
    '\u{1D7CE}\u{1D7CF}\u{1D7D0}\u{1D7D1}\u{1D7D2}\u{1D7D3}\u{1D7D4}']) assert.equal(core.personName(phone), '', JSON.stringify(phone))
  for (const name of ['\u0660\u0661\u0662\u0663\u0664\u0665', 'Lan \u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667', '\u0966\u0967\u0968\u0969\u096A\u096B\u096C Lan']) assert.equal(core.personName(name), name)
  assert.equal(core.personName('Lan 0912345678'), 'Lan 0912345678')
  assert.equal(core.personName('\u202ALan 0912345678\u202C'), '\u202ALan 0912345678\u202C')
  assert.equal(core.personName('\u200B123456'), '\u200B123456')
  assert.equal(core.personName('Xuân'), 'Xuân')
  assert.equal(core.personName('\u200B\u202A'), '', 'chỉ toàn ký tự ẩn thì coi như không có tên')
  assert.equal(core.personName('a'.repeat(300)).length, 200)
  assert.equal(core.personName(`${'a'.repeat(199)}😀`), `${'a'.repeat(199)}\uFFFD`, 'cắt giữa cặp surrogate vẫn ra chuỗi hợp lệ')
  for (const bad of [undefined, null, 123, {}, ['Lan']]) assert.equal(core.personName(bad), '')
})

test('danh sách người: chỉ mã, tên, ảnh; không bao giờ chép số điện thoại', () => {
  const rows = [
    { userId: '9101_0', displayName: 'Lan', zaloName: 'Lan Zalo', avatar: ANH, phoneNumber: '84912345678', isFr: 1 },
    { userId: '9102', displayName: '', zaloName: 'Minh', avatar: 'https://evil.example/a.jpg' },
    { userId: '9103', displayName: '0912 345 678', avatar: ANH_NHOM },
    { userId: '9104', displayName: 'không phải bạn', isFr: 0 },
    { userId: '9101', displayName: 'trùng mã' },
    { userId: 'khong-phai-ma', displayName: 'dòng hỏng' },
    null,
  ]
  const people = core.readFriendPeople({ data: rows })
  assert.deepEqual(people, [{ id: '9101', name: 'Lan', avatar: ANH }, { id: '9102', name: 'Minh', avatar: '' }, { id: '9103', name: '', avatar: '' }])
  assert.doesNotMatch(JSON.stringify(people), /84912345678|0912/)
  assert.equal(core.readFriendPeople([]), null, '0 dòng')
  assert.equal(core.readFriendPeople([{ la: 1 }, null]), null, 'mọi dòng hỏng')
  assert.equal(core.readFriendPeople({ la: 1 }), null)
  assert.deepEqual(core.readFriendPeople([{ userId: '9104', isFr: 0 }]), [])
})

test('lựa chọn đưa bạn bè: chỉ nhận uid chuỗi và phiên bản số nguyên không âm', () => {
  assert.deepEqual(core.validShare({ uid: 'me', version: 0, la: 1 }), { uid: 'me', version: 0 })
  for (const bad of [null, undefined, 'x', {}, { uid: 'me' }, { uid: 'me', version: null }, { uid: 'me', version: '1' }, { uid: 'me', version: 1.5 }, { uid: 'me', version: -1 }, { uid: '', version: 1 }, { uid: 5, version: 1 }, { uid: 'x'.repeat(201), version: 1 }]) assert.equal(core.validShare(bad), null, JSON.stringify(bad))
})

test('ảnh người gửi: chỉ tin nhóm của người khác, không ẩn, đúng tài khoản và đã đồng ý', () => {
  const message = { type: 'message', messageId: '1', threadId: '123', isGroup: true, senderId: '555', isSelf: false }
  const base = { share: { uid: 'me', version: 3 }, uid: 'me', hidden: new Set(), photoOf: () => ANH }
  const one = (m = message, extra = {}) => core.withSenderPhotos([m], { ...base, ...extra })[0]
  assert.deepEqual(one(), { ...message, senderAvatar: ANH, peopleVersion: 3 })
  assert.ok(!('senderAvatar' in message), 'trả bản sao')
  for (const [why, m, extra] of [
    ['chưa đồng ý', message, { share: null }],
    ['khác tài khoản', message, { uid: 'other' }],
    ['chưa biết chat ẩn', message, { hidden: null }],
    ['nhóm ẩn', message, { hidden: new Set(['123']) }],
    ['người gửi ẩn', message, { hidden: new Set(['555']) }],
    ['tin 1-1', { ...message, isGroup: false }, {}],
    ['tin của mình', { ...message, isSelf: true }, {}],
    ['không có ảnh', message, { photoOf: () => undefined }],
    ['ảnh miền lạ', message, { photoOf: () => 'https://evil.example/a.jpg' }],
    ['ảnh nhóm', message, { photoOf: () => ANH_NHOM }],
  ]) assert.deepEqual(one(m, extra), m, why)
})

test('pickMessage: ảnh người gửi và phiên bản đi cùng nhau, đúng kiểu, chỉ tin nhóm', () => {
  const message = { type: 'message', messageId: '1', threadId: '123', isGroup: true, senderId: '555', sentAt: 1, senderAvatar: ANH, peopleVersion: 0 }
  const picked = core.pickMessage(message)
  assert.deepEqual([picked.senderAvatar, picked.peopleVersion], [ANH, 0])
  for (const extra of [{ isGroup: false }, { peopleVersion: undefined }, { peopleVersion: null }, { peopleVersion: '1' }, { peopleVersion: 1.5 }, { peopleVersion: -1 },
    { senderAvatar: undefined }, { senderAvatar: null }, { senderAvatar: '' }, { senderAvatar: 'https://evil.example/a.jpg' }, { senderAvatar: ANH_NHOM }]) {
    const out = core.pickMessage({ ...message, ...extra })
    assert.ok(!('senderAvatar' in out) && !('peopleVersion' in out), JSON.stringify(extra))
  }
})

test('chia sẻ bạn bè: fitPhoto bỏ ảnh khi lệch phiên bản hoặc không còn lựa chọn, và không để ảnh làm tin thành quá lớn', () => {
  const bare = { messageId: '1', isGroup: true, content: 'x'.repeat(100) }
  const limit = core.utf8Size([bare]) + 20
  const photo = { ...bare, senderAvatar: 'https://s120-ava-talk.zadn.vn/a/b/c/1/120/p.jpg', peopleVersion: 3 }
  for (const version of [3, 2, null]) {
    const row = core.fitPhoto(photo, version, limit)
    assert.ok(!('senderAvatar' in row) && !('peopleVersion' in row), `phiên bản ${version}`)
    assert.equal(core.makeBatches([row], 50, limit).length, 1)
  }
  assert.equal(core.fitPhoto(photo, 3, 1e6), photo, 'đúng phiên bản và còn chỗ thì giữ nguyên')
  assert.equal(core.fitPhoto(bare, null, 10), bare, 'không có ảnh thì trả nguyên dòng')
  const forged = core.fitPhoto({ ...bare, senderAvatar: photo.senderAvatar, peopleVersion: null }, null, 1e6)
  assert.ok(!('senderAvatar' in forged), 'không có lựa chọn thì bỏ, kể cả khi phiên bản bị giả là null')
  assert.ok('senderAvatar' in photo, 'dòng gốc không bị sửa')
})

test('chia sẻ bạn bè: activeShare chỉ có giá trị khi đúng tài khoản, liên kết, đã đồng ý và không chờ tắt', () => {
  const peopleShare = { uid: 'me', link: 'L', choice: 'dong-y', version: 4 }
  const base = { peopleShare, peopleOff: undefined, uid: 'me', link: 'L', crmOrigin: 'https://crm' }
  assert.equal(core.activeShare(base), 4)
  assert.equal(core.activeShare({ ...base, peopleShare: { ...peopleShare, version: 0 } }), 0)
  for (const change of [{ peopleShare: undefined }, { uid: 'khac' }, { uid: undefined }, { link: 'M' }, { link: null },
    { peopleShare: { ...peopleShare, choice: 'tu-choi' } }, { peopleShare: { ...peopleShare, choice: 'chua-tra-loi' } },
    { peopleShare: { ...peopleShare, version: '4' } }, { peopleOff: { 'https://crm me': 1 } }]) {
    assert.equal(core.activeShare({ ...base, ...change }), null, JSON.stringify(change))
  }
  assert.equal(core.activeShare({ ...base, peopleOff: { 'https://crm khac': 1, 'https://khac me': 1 } }), 4, 'lần tắt của cặp khác không tính')
})

test('chia sẻ bạn bè: nextShare giữ bản mới hơn của cùng liên kết và bỏ giá trị sai dạng', () => {
  const current = { uid: 'me', link: 'L', choice: 'tu-choi', version: 4 }
  const next = value => core.nextShare(current, { uid: 'me', link: 'L', ...value })
  assert.equal(next({ choice: 'dong-y', version: 3 }), current, 'trả lời cũ tới muộn')
  assert.equal(next({ choice: 'tu-choi', version: 4 }), current, 'không đổi thì trả đúng bản đang có')
  assert.deepEqual(next({ choice: 'dong-y', version: 5 }), { uid: 'me', link: 'L', choice: 'dong-y', version: 5 })
  assert.deepEqual(next({ link: 'M', choice: 'dong-y', version: 1 }), { uid: 'me', link: 'M', choice: 'dong-y', version: 1 })
  for (const value of [{ choice: 'co', version: 9 }, { choice: 'dong-y' }, { choice: 'dong-y', version: -1 }, { choice: 'dong-y', version: 1.5 }]) assert.equal(next(value), current, JSON.stringify(value))
  assert.equal(core.nextShare(undefined, { uid: 'me', link: 'L', choice: 'x', version: 1 }), null)
})

test('chia sẻ bạn bè: cleanFriendRows lọc lại từng dòng trang đưa ra, không bao giờ chép số điện thoại', () => {
  const photo = 'https://s120-ava-talk.zadn.vn/a/b/c/1/120/p.jpg'
  const rows = [
    { id: '1', name: 'Lan', avatar: photo, phoneNumber: '84900000000' },
    { id: '1', name: 'Trùng' },
    { id: 'me', name: 'Chính tôi' }, { id: '2', name: '0900 000 000', avatar: 'https://evil.example/a.jpg' },
    { id: 'abc', name: 'Mã sai' }, { id: '3'.repeat(31) }, null, 'x', { id: '4' },
  ]
  assert.deepEqual(core.cleanFriendRows(rows, '77'), [{ id: '1', name: 'Lan', avatar: photo }, { id: '2', name: '', avatar: '' }, { id: '4', name: '', avatar: '' }])
  assert.deepEqual(core.cleanFriendRows(rows, '1').map(row => row.id), ['2', '4'])
  assert.equal(core.cleanFriendRows(Array.from({ length: 5001 }, (_, i) => ({ id: String(i + 1) })), 'me').length, 5000)
  assert.deepEqual(core.cleanFriendRows('x', 'me'), [])
})
