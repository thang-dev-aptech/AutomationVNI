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
