// send.js chạy trong vm với phần nền giả và đồng hồ giả: các nhánh khó dựng bằng Chromium, chạy trong vài mili giây.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import vm from 'node:vm'

const core = createRequire(import.meta.url)('../core.js')
const source = name => readFileSync(new URL(`../${name}`, import.meta.url), 'utf8')
const background = source('background.js')
// Lấy đúng mã thật của background.js cho phần send.js dựa vào.
const WITHIN = background.match(/^const within = [\s\S]*?^}$/m)[0]
const ON_CHANGED = background.split('\n').find(line => line.startsWith('chrome.storage.onChanged.addListener'))

const LINK = 'https://crm.test|me|token'
const CLAIM = { attemptId: 'a1', threadId: '42', isGroup: false, text: 'chào', clientId: '1700000000000', ttlMs: 10000 }
const flush = async () => { for (let i = 0; i < 20; i++) await new Promise(setImmediate) }

/** `crm[path]` trả { status, data, raw } hay một promise; không trả lời thì treo tới khi bị huỷ. */
const world = ({ store = {}, crm = {} } = {}) => {
  let now = 1000000, timerId = 0, uuid = 0
  const timers = new Map(), calls = [], page = [], session = {}, listeners = []
  const data = { deviceToken: 'token', crmOrigin: 'https://crm.test', pairedUid: 'me', ...store }
  const w = { data, session, calls, page, crm, tabHang: false, auth: [] }
  const load = async () => structuredClone(data)
  const context = {
    ZaloExtensionCore: core, C: core, AbortController, structuredClone,
    crypto: { randomUUID: () => `nonce-${++uuid}` },
    Date: { now: () => now },
    setTimeout: (fn, ms, ...args) => { timers.set(++timerId, { at: now + ms, fn: () => fn(...args) }); return timerId },
    clearTimeout: id => timers.delete(id),
    chrome: { storage: { session: { get: async key => ({ [key]: session[key] }), set: async values => Object.assign(session, values) }, onChanged: { addListener: fn => listeners.push(fn) } } },
    load, save: async values => { Object.assign(data, structuredClone(values)) },
    locked: (() => { let chain = Promise.resolve(); return fn => { const run = chain.then(fn); chain = run.catch(() => {}); return run } })(),
    linkOf: async state => state.deviceToken ? `${state.crmOrigin}|${state.pairedUid}|${state.deviceToken}` : null,
    sameLink: (a, b) => a.deviceToken === b.deviceToken && a.crmOrigin === b.crmOrigin,
    acceptResponse: async (state, status) => { w.auth.push(status); if (status === 401) await w.change({ deviceToken: null }) },
    bump: (stats = {}, counts) => Object.entries(counts).reduce((sum, [key, n]) => ({ ...sum, [key]: (sum[key] || 0) + n }), stats),
    countStats: async () => {},
    zaloTabs: async () => [{ id: 1 }],
    tabs: new Map([[1, 'me']]),
    ensureTabs: () => w.tabHang ? new Promise(() => {}) : Promise.resolve(),
    hiddenKnown: async () => true,
    loadTabDocs: async () => ({ 1: { docId: 'doc' } }),
    sendTab: async (tabId, message) => {
      page.push(message)
      if (message.type === 'fire' && w.onFire) return w.onFire(message)
      if (message.type === 'send-ready' || message.type === 'prepare') return { ok: true, phase: 'truoc-phat', reason: 'san-sang' }
      return { ok: true, phase: 'sau-phat', reason: 'da-gui', msgId: '7001' }
    },
    callCrm: (state, method, path, body, timeoutMs, signal) => {
      const call = { path, body, at: now, aborted: false }
      calls.push(call)
      const gone = { status: 0, data: null, raw: null }
      return new Promise(resolve => {
        signal?.addEventListener('abort', () => { call.aborted = true; resolve(gone) })
        const reply = w.crm[path]?.(body, call)
        // Trễ mạng 5 ms: không có thì một vòng quay gấp không bao giờ nhường đồng hồ.
        if (reply !== undefined) context.setTimeout(() => resolve({ data: null, raw: null, ...reply }), 5)
      })
    },
  }
  vm.createContext(context)
  vm.runInContext(`${WITHIN}\n${source('send.js')}\n${ON_CHANGED}`, context)
  Object.assign(w, vm.runInContext('({ chatSendWake, chatSendReset, pageTurn })', context))
  w.change = async values => {
    Object.assign(data, values)
    for (const listener of listeners) listener(Object.fromEntries(Object.entries(values).map(([key, newValue]) => [key, { newValue }])), 'local')
  }
  w.run = async (ms = 100) => {
    const until = now + ms
    for (;;) {
      await flush()
      const next = [...timers].filter(([, timer]) => timer.at <= until).sort((a, b) => a[1].at - b[1].at)[0]
      if (!next) break
      timers.delete(next[0]); now = next[1].at; next[1].fn()
    }
    now = until
    await flush()
  }
  w.of = path => calls.filter(call => call.path === path)
  w.fires = () => page.filter(message => message.type === 'fire')
  return w
}
const ok = data => ({ status: 200, data })
const idle = ok({ work: false, off: false })
/** CRM báo có việc đúng một lần, các lần hỏi sau treo. */
const workOnce = () => { let done = false; return () => done ? undefined : (done = true, ok({ work: true, off: false })) }

test('việc khác giữ trang và CRM trả lời ngay: không quay vòng, rảnh là xin nhận ngay dù đang nghỉ', async () => {
  const w = world({ crm: { 'send/poll': () => idle, 'send/claim': () => ({ status: 409, raw: { reason: 'khong-co-viec' } }) } })
  const free = await w.pageTurn.acquire('other')
  w.chatSendWake()
  await w.run(6500)
  assert.ok(w.of('send/poll').length <= 4, `${w.of('send/poll').length} lần hỏi trong 6,5 giây`)
  assert.ok(w.of('send/poll').every(call => call.body.busy))
  free() // chỉ cho đồng hồ chạy 0,1 giây: lần nghỉ 2 giây phải bị cắt
  await w.run()
  assert.equal(w.of('send/claim').length, 1)
})

test('rảnh giữa lúc lần hỏi "bận" còn mở: huỷ và xin nhận ngay', async () => {
  const w = world({ crm: { 'send/claim': () => ({ status: 409, raw: { reason: 'khong-co-viec' } }) } })
  const free = await w.pageTurn.acquire('other')
  w.chatSendWake()
  await w.run()
  free()
  await w.run()
  assert.equal(w.of('send/poll')[0].aborted, true)
  assert.equal(w.of('send/claim').length, 1)
})

test('ghép lại giữa lúc nhận lượt và gọi: 0 lần fire, báo cáo của liên kết cũ bị bỏ', async () => {
  const w = world({ crm: { 'send/poll': workOnce() } })
  w.crm['send/claim'] = () => { w.data.deviceToken = 'token-moi'; return ok(CLAIM) }
  w.chatSendWake()
  await w.run(5000)
  assert.equal(w.fires().length, 0)
  assert.deepEqual(w.data.chatSendReports, [])
  assert.equal(w.of('send/result').length, 0)
})

test('báo cáo của liên kết cũ bị bỏ, không gửi', async () => {
  const w = world({ store: { chatSendReports: [{ link: 'https://old|me|x', nonce: 'cu', outcome: 'sent', msgId: '1' }] } })
  w.chatSendWake()
  await w.run()
  assert.deepEqual(w.data.chatSendReports, [])
  assert.equal(w.of('send/result').length, 0)
})

test('CRM tắt gửi: 30 giây mới hỏi lại', async () => {
  const w = world({ crm: { 'send/poll': () => ok({ work: false, off: true }) } })
  w.chatSendWake()
  await w.run(29000)
  assert.equal(w.of('send/poll').length, 1)
  await w.run(1500)
  assert.equal(w.of('send/poll').length, 2)
})

test('CRM bản cũ (404): 10 phút mới hỏi lại, mốc nằm trong storage.session', async () => {
  const w = world({ crm: { 'send/poll': () => ({ status: 404 }) } })
  w.chatSendWake()
  await w.run(599000)
  w.chatSendWake()
  await w.run()
  assert.equal(w.of('send/poll').length, 1)
  assert.equal(w.session.chatSendOldCrm.link, LINK)
  await w.run(2000)
  assert.equal(w.of('send/poll').length, 2)
})

test('401 ở lần hỏi chờ: xử như mọi lời gọi khác rồi thôi hỏi', async () => {
  const w = world({ crm: { 'send/poll': () => ({ status: 401 }) } })
  w.chatSendWake()
  await w.run(120000)
  assert.deepEqual(w.auth, [401])
  assert.equal(w.of('send/poll').length, 1)
})

const report = (nonce, extra = {}) => ({ link: LINK, nonce, outcome: 'sent', msgId: '1', ...extra })

test('một báo cáo hỏng mãi không chặn các báo cáo sau', async () => {
  const w = world({ store: { chatSendReports: [report('a'), report('b')] }, crm: { 'send/result': body => ({ status: body.nonce === 'a' ? 500 : 200 }) } })
  w.chatSendWake()
  await w.run()
  assert.deepEqual(w.of('send/result').map(call => call.body.nonce), ['a', 'b'])
  assert.deepEqual(w.data.chatSendReports.map(row => row.nonce), ['a'])
})

test('không tới được CRM thì dừng gửi báo cáo, giữ cả hai', async () => {
  const w = world({ store: { chatSendReports: [report('a'), report('b')] }, crm: { 'send/result': () => ({ status: 0 }) } })
  w.chatSendWake()
  await w.run()
  assert.deepEqual(w.of('send/result').map(call => call.body.nonce), ['a'])
  assert.equal(w.data.chatSendReports.length, 2)
})

test('ngắt kết nối huỷ ngay lần hỏi đang mở và không mở lần mới', async () => {
  const w = world()
  w.chatSendWake()
  await w.run()
  assert.equal(w.of('send/poll').length, 1)
  await w.change({ deviceToken: null })
  await w.run(120000)
  assert.equal(w.of('send/poll')[0].aborted, true)
  assert.equal(w.of('send/poll').length, 1)
})

test('claim 409 da-dung: báo chưa gửi, không fire; 409 khác không báo gì', async () => {
  for (const [reason, reports] of [['da-dung', [{ nonce: 'nonce-1', outcome: 'not-sent', reason: 'chua-goi' }]], ['qua-som', []], ['khong-co-viec', []]]) {
    const w = world({ crm: { 'send/poll': workOnce(), 'send/claim': () => ({ status: 409, raw: { reason, retryAfterMs: 5000 } }), 'send/result': () => ({ status: 200 }) } })
    w.chatSendWake()
    await w.run(6000)
    assert.equal(w.fires().length, 0, reason)
    assert.deepEqual(w.of('send/result').map(call => ({ ...call.body })), reports, reason) // body sinh trong vm: chép sang đây để so
  }
})

test('tab đông cứng lúc dò: coi là chưa sẵn sàng sau 6 giây và thả chỗ', async () => {
  const w = world({ crm: { 'send/claim': () => ok(CLAIM) } })
  w.crm['send/poll'] = () => { w.tabHang = true; return ok({ work: true, off: false }) }
  w.chatSendWake()
  await w.run()
  assert.equal(w.pageTurn.holder(), 'send')
  await w.run(6001)
  assert.equal(w.pageTurn.holder(), '')
  assert.equal(w.of('send/claim').length, 0)
})

test('lần hỏi "bận" không có việc không đặt lại thời gian lùi', async () => {
  // Trả lời nhận lượt sai dạng: vòng có việc mà không đi tới fire.
  const w = world({ crm: { 'send/poll': body => body.busy ? idle : ok({ work: true, off: false }), 'send/claim': () => ok({}), 'send/result': () => ok({}) } })
  w.chatSendWake()
  await w.run()
  assert.equal(w.of('send/claim').length, 1) // lùi 2 giây
  const free = await w.pageTurn.acquire('other')
  await w.run(2500)
  assert.ok(w.of('send/poll').some(call => call.body.busy))
  free()
  await w.run()
  assert.equal(w.of('send/claim').length, 2)
  await w.run(3000) // lần hỏng thứ hai phải lùi 4 giây, không quay về 2 giây
  assert.equal(w.of('send/claim').length, 2)
  await w.run(2000)
  assert.equal(w.of('send/claim').length, 3)
})

// ── Câu trả lời của trang tới sau hạn 22 giây (AC26) ──
const HELD = { phase: 'truoc-phat', reason: 'het-han', ok: false }
/** Mỗi lần fire treo; `answer[i](câu trả lời)` thả lần thứ i. */
const frozen = (options = {}) => {
  const answer = []
  const w = world({ ...options, crm: { 'send/claim': () => ok(CLAIM), 'send/result': () => ({ status: 200 }), 'send/poll': workOnce(), ...options.crm } })
  w.onFire = () => new Promise(resolve => answer.push(resolve))
  return { w, answer }
}
const reported = w => w.of('send/result').map(call => `${call.body.nonce} ${call.body.outcome} ${call.body.reason ?? ''}`.trim())

test('tab đứng quá 22 giây rồi trả "chưa gọi": báo thêm "chưa gửi" đúng nonce đó', async () => {
  const { w, answer } = frozen()
  w.chatSendWake()
  await w.run(30000)
  assert.deepEqual(reported(w), ['nonce-1 unknown'])
  answer[0](HELD)
  await w.run()
  assert.deepEqual(reported(w), ['nonce-1 unknown', 'nonce-1 not-sent chua-goi'])
  assert.deepEqual(w.data.chatSendReports, [])
  assert.equal(w.fires().length, 1)
})

test('trả lời muộn mà có thể đã gọi Zalo (đã gửi, lỗi, không rõ, mất trang): vẫn chỉ "không rõ"', async () => {
  for (const late of [{ phase: 'sau-phat', reason: 'da-gui', msgId: '7001' }, { phase: 'sau-phat', reason: 'loi-zalo', errorCode: 5 }, { phase: 'sau-phat', reason: 'khong-ro' }, { phase: 'truoc-phat', reason: 'la' }, null]) {
    const { w, answer } = frozen()
    w.chatSendWake()
    await w.run(30000)
    answer[0](late)
    await w.run()
    assert.deepEqual(reported(w), ['nonce-1 unknown'], JSON.stringify(late))
  }
})

test('CRM chưa tới được khi câu muộn về: giữ cả hai báo cáo và gửi đúng thứ tự', async () => {
  let online = false
  const { w, answer } = frozen({ crm: { 'send/result': () => ({ status: online ? 200 : 0 }) } })
  w.chatSendWake()
  await w.run(30000)
  answer[0](HELD)
  await w.run()
  assert.deepEqual(w.data.chatSendReports.map(row => row.outcome), ['unknown', 'not-sent'])
  online = true
  const before = w.of('send/result').length
  w.chatSendReset()
  await w.run()
  assert.deepEqual(reported(w).slice(before), ['nonce-1 unknown', 'nonce-1 not-sent chua-goi'])
  assert.deepEqual(w.data.chatSendReports, [])
})

test('câu muộn của lượt cũ không đụng lượt đang gửi', async () => {
  let polls = 0
  const { w, answer } = frozen({ crm: { 'send/poll': () => ++polls <= 2 ? ok({ work: true, off: false }) : undefined } })
  w.chatSendWake()
  await w.run(23000)
  assert.equal(w.fires().length, 2)
  answer[0](HELD)
  await w.run()
  assert.deepEqual(w.data.chatSendReports.map(row => `${row.nonce} ${row.outcome}`), ['nonce-1 not-sent']) // đi sau khi lượt này xong
  assert.equal(w.data.chatSendRun.nonce, 'nonce-2') // lượt dở của lần sau còn nguyên
  answer[1]({ phase: 'sau-phat', reason: 'da-gui', msgId: '7002' })
  await w.run()
  assert.deepEqual(reported(w), ['nonce-1 unknown', 'nonce-1 not-sent chua-goi', 'nonce-2 sent'])
})

test('phần nền bị tắt giữa chừng: chỉ "không rõ", không bao giờ "chưa gửi"', async () => {
  for (const ms of [5000, 30000]) { // tắt trước và sau hạn 22 giây
    const first = frozen()
    first.w.chatSendWake()
    await first.w.run(ms)
    const second = world({ store: first.w.data, crm: { 'send/result': () => ({ status: 200 }) } })
    second.chatSendWake()
    await second.run(1000)
    assert.ok([...reported(first.w), ...reported(second)].every(row => row === 'nonce-1 unknown'), `${ms}`)
    assert.ok(reported(first.w).length + reported(second).length >= 1)
    assert.equal(second.fires().length, 0)
  }
})
