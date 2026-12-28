'use strict'
// Gửi tin Zalo cá nhân từ CRM (1.17.0): hỏi chờ → chuẩn bị → nhận lượt → gọi → báo. Nạp bằng importScripts ở đầu background.js,
// nên tên của background.js (load, locked, callCrm…) chỉ được dùng bên trong hàm.
// Chữ và người nhận chỉ nằm trong bộ nhớ từ lúc nhận lượt tới lúc gọi: không vào storage, IndexedDB hay báo cáo kỹ thuật.

// Trang chỉ có một chỗ chuẩn bị: việc khác (driveRun) xin 'other', gửi tin xin 'send'.
const pageTurn = globalThis.ZaloExtensionCore.createPageTurn()
// Thời hạn đặt ở phần nền: tab bị Chrome đóng băng thì thời hạn trong bridge.js cũng không chạy.
const PAGE_PREPARE_MS = 6000, PAGE_FIRE_MS = 22000, PAGE_UPLOAD_MS = 45000, SEND_IMAGE_MS = 20000
const SEND_POLL_MS = 28000, SEND_CLAIM_MS = 8000, SEND_RESULT_MS = 10000
const SEND_NOT_READY_MS = 10000, SEND_OFF_MS = 30000, SEND_OLD_CRM_MS = 600000, SEND_EMPTY_MS = 2000, SEND_MAX_BACKOFF_MS = 60000

let chatSendLoop = null, chatSendAgain = false
let chatSendNap = null // { done, soft }: soft thì sự kiện trang hay tick đánh thức được
let chatSendPollAbort = null // lần hỏi chờ đang mở, mỗi lúc chỉ một
let chatSendQueued = null // chỗ đã xin lúc việc khác đang giữ: { release } khi tới lượt
let chatSendRecovered = false
let chatSendPause = 0, chatSendNetFailures = 0 // CRM tắt, lỗi mạng
let chatSendBack = { page: '', failures: 0, until: 0 } // vòng có việc mà không đi tới fire; `page` = tab|docId

const chatSendSleep = (ms, soft) => new Promise(resolve => {
  const done = () => { clearTimeout(timer); chatSendNap = null; resolve() }
  const timer = setTimeout(done, ms)
  chatSendNap = { done, soft }
})
const chatSendQueue = () => {
  if (chatSendQueued) return
  const queued = chatSendQueued = { release: null }
  pageTurn.acquire('send').then(release => {
    if (chatSendQueued !== queued) return release() // đã thôi đợi
    queued.release = release
    chatSendPollAbort?.abort()
    chatSendNap?.done()
  })
}
const chatSendUnqueue = () => { const queued = chatSendQueued; chatSendQueued = null; queued?.release?.() }

/** Chạy vòng nếu chưa chạy. */
const chatSendWake = () => {
  chatSendAgain = true
  if (chatSendNap?.soft) chatSendNap.done()
  chatSendLoop ??= (async () => {
    try { while (chatSendAgain) { chatSendAgain = false; await chatSendRounds() } } catch { /* tick sau chạy lại */ } finally { chatSendLoop = null }
  })()
}
/** Liên kết vừa đổi hay bị chặn: bỏ lần hỏi đang mở và mọi khoảng chờ của liên kết cũ. */
const chatSendReset = () => {
  chatSendPause = 0; chatSendNetFailures = 0; chatSendBack = { page: '', failures: 0, until: 0 }
  chatSendPollAbort?.abort()
  chatSendNap?.done()
  chatSendWake()
}
const chatSendRounds = async () => {
  if (!chatSendRecovered) { await chatSendRecover(); chatSendRecovered = true }
  try { while (await chatSendRound()) { /* vòng kế */ } } finally { chatSendUnqueue() }
}
/** Một vòng. Trả false khi không còn gì để làm cho tới lần đánh thức sau. */
const chatSendRound = async () => {
  await flushSendReports()
  const ready = await chatSendReady()
  if (ready.stop) return false
  if (!ready.ok) { chatSendUnqueue(); await chatSendSleep(SEND_NOT_READY_MS, true); return true }
  if (ready.page !== chatSendBack.page) chatSendBack = { page: ready.page, failures: 0, until: 0 }
  const { chatSendOldCrm: old } = await chrome.storage.session.get('chatSendOldCrm')
  const paused = Math.max(chatSendPause, old?.link === ready.link ? old.until : 0)
  const wait = Math.max(paused, chatSendBack.until) - Date.now()
  if (wait > 0) { chatSendUnqueue(); await chatSendSleep(wait, paused <= Date.now()); return true }
  const release = chatSendQueued?.release
  if (release) { chatSendQueued = null; await chatSendAttempt(release) } // vừa rảnh: thử nhận lượt ngay
  else await chatSendPoll(ready)
  return true
}
/** Đủ điều kiện hỏi chờ. Cố ý không xét dừng an toàn chung, bàn giao hay báo cáo chờ của việc khác. */
const chatSendReady = async () => {
  const state = await load()
  if (!state.deviceToken || state.blocked) return { stop: true }
  const found = await zaloTabs()
  if (!found.length) return { stop: true }
  if (found.length !== 1) return { ok: false }
  const tabId = found[0].id, uid = state.pairedUid
  // Dò tab không có hạn riêng: tab đông cứng sẽ giữ chỗ của trang mãi.
  if (await within((async () => { await ensureTabs(); return tabs.get(tabId) === uid && await hiddenKnown(state) })(), PAGE_PREPARE_MS) !== true) return { ok: false }
  const docId = (await loadTabDocs())[tabId]?.docId
  if (!docId) return { ok: false }
  const answer = await within(sendTab(tabId, { type: 'send-ready', uid }), PAGE_PREPARE_MS)
  if (answer?.ok !== true) return { ok: false }
  return { ok: true, state, link: await linkOf(state), uid, tabId, docId, page: `${tabId}|${docId}` }
}
const chatSendPoll = async ready => {
  const busy = pageTurn.holder() === 'other'
  const abort = chatSendPollAbort = new AbortController()
  let open = true
  // Đang bận thì xin chỗ luôn (rảnh là được trước việc khác); đang rảnh mà việc khác giữ chỗ thì huỷ để hỏi lại là "bận".
  if (busy) chatSendQueue()
  else (async () => { while (open) { await pageTurn.changed(); if (open && pageTurn.holder() === 'other') abort.abort() } })()
  const started = Date.now()
  const { status, data } = await callCrm(ready.state, 'POST', 'send/poll', { busy }, SEND_POLL_MS, abort.signal)
  open = false
  chatSendPollAbort = null
  if (abort.signal.aborted || !sameLink(await load(), ready.state)) return
  if (status === 401 || status === 403) { await acceptResponse(ready.state, status); return }
  if (status === 404) { await chrome.storage.session.set({ chatSendOldCrm: { link: ready.link, until: Date.now() + SEND_OLD_CRM_MS } }); return }
  if (status !== 200 || !data) { chatSendPause = Date.now() + Math.min(SEND_MAX_BACKOFF_MS, 1000 * 2 ** ++chatSendNetFailures); return }
  chatSendNetFailures = 0
  if (data.off === true) { chatSendPause = Date.now() + SEND_OFF_MS; return }
  if (data.work !== true) {
    if (!busy) chatSendBack = { page: ready.page, failures: 0, until: 0 } // lần hỏi bận không nói gì về việc
    // CRM đang tắt trả ngay: đừng quay vòng. Trang vừa rảnh (chỗ đã xin tới lượt) thì không nghỉ.
    if (Date.now() - started < 1000 && !chatSendQueued?.release) await chatSendSleep(SEND_EMPTY_MS, false)
    return
  }
  if (!busy && !pageTurn.holder()) await chatSendAttempt(await pageTurn.acquire('send'))
}
const chatSendFail = () => {
  const failures = chatSendBack.failures + 1
  chatSendBack = { ...chatSendBack, failures, until: Date.now() + Math.min(SEND_MAX_BACKOFF_MS, 1000 * 2 ** failures) }
}
/** Ngay trước fire: liên kết, tab và tài liệu còn đúng như lúc prepare, và vẫn chỉ một tab Zalo. */
const chatSendStillThere = async run => {
  const found = await zaloTabs()
  if (found.length !== 1 || found[0].id !== run.tabId || tabs.get(run.tabId) !== run.uid || (await loadTabDocs())[run.tabId]?.docId !== run.docId) return false
  const state = await load()
  return !state.blocked && await linkOf(state) === run.link
}
/**
 * Lượt ảnh: tải ảnh từ CRM rồi đưa lên Zalo; khách chưa nhận gì. Trả về null khi xong, hoặc báo cáo "chưa gửi".
 * Ảnh chỉ nằm trong bộ nhớ, như chữ.
 */
const chatSendUpload = async (ready, run, claim) => {
  // Chrome tắt phần nền sau 30 giây không có sự kiện nào; tải lên có thể lâu hơn.
  const awake = setInterval(() => { chrome.runtime.getPlatformInfo().catch(() => {}) }, 20000)
  try {
    if (!await chatSendStillThere({ ...run, uid: ready.uid })) return { outcome: 'not-sent', reason: 'chua-goi' }
    const bytes = await callCrmBytes(ready.state, 'send/image', { nonce: run.nonce }, SEND_IMAGE_MS)
    if (bytes?.length !== claim.image.size) return { outcome: 'not-sent', reason: 'loi-tai-anh' }
    const { threadId, isGroup, text, clientId, ttlMs, image: { extension, width, height, size } } = claim
    const answer = await within(sendTab(run.tabId, {
      type: 'upload', nonce: run.nonce, expectDocId: run.docId, ttlMs, threadId, isGroup, text, clientId, photo: { extension, width, height, size }, data: C.toBase64(bytes),
    }), PAGE_UPLOAD_MS)
    if (answer?.ok === true && answer.phase === 'truoc-phat' && answer.reason === 'san-sang') return null
    // Số đo cho báo cáo kỹ thuật: mã lỗi Zalo trả lúc tải lên.
    await locked(async () => save({ stats: bump((await load()).stats, { [Number.isSafeInteger(answer?.errorCode) ? `gui_anh-loi_${answer.errorCode}` : 'gui_anh-loi']: 1 }) }))
    const verdict = C.classifySend(answer)
    return verdict.outcome === 'not-sent' ? verdict : { outcome: 'not-sent', reason: 'loi-tai-anh' }
  } finally { clearInterval(awake) }
}
/** Giữ chỗ của trang từ trước prepare tới khi có kết quả hoặc không nhận được lượt. */
const chatSendAttempt = async release => {
  try {
    const ready = await chatSendReady() // đếm tab ngay trước prepare
    if (!ready.ok) return
    const run = { nonce: crypto.randomUUID(), link: ready.link, tabId: ready.tabId, docId: ready.docId, phase: 'preparing' }
    // Lưu bước TRƯỚC khi làm: phần nền bị tắt thì lần thức dậy biết được đã đi tới đâu.
    const step = phase => save({ chatSendRun: { ...run, phase } })
    await step('preparing')
    const prepared = await within(sendTab(run.tabId, { type: 'prepare', task: C.SEND_TASK, nonce: run.nonce, uid: ready.uid }), PAGE_PREPARE_MS)
    if (!(prepared?.ok === true && prepared.phase === 'truoc-phat' && prepared.reason === 'san-sang')) { await chatSendFinish(run); chatSendFail(); return }
    await step('claiming')
    const { status, data, raw } = await callCrm(ready.state, 'POST', 'send/claim', { nonce: run.nonce }, SEND_CLAIM_MS)
    if (status === 401) { await chatSendFinish(run); await acceptResponse(ready.state, status); return }
    if (status === 409) { // không được giao. `da-dung`: mã mới của lần này đã bị tiêu mà Zalo chưa được gọi, nên chắc chắn chưa gửi.
      await chatSendFinish(run, raw?.reason === 'da-dung' ? { outcome: 'not-sent', reason: 'chua-goi' } : undefined)
      chatSendBack = { ...chatSendBack, until: Date.now() + Math.max(1000, Number(raw?.retryAfterMs) || 0) }
      return
    }
    const claim = status === 200 ? data : null
    const photo = claim?.image ?? null
    const granted = claim && typeof claim.threadId === 'string' && typeof claim.isGroup === 'boolean' && typeof claim.text === 'string' && typeof claim.clientId === 'string'
      && (photo ? C.validPhoto(photo) && C.validPhotoTtl(claim.ttlMs) : C.validTtl(claim.ttlMs))
    if (granted && photo) {
      await step('uploading')
      const failed = await chatSendUpload(ready, run, claim)
      if (failed) { await chatSendFinish(run, failed); chatSendFail(); return }
    }
    if (granted) await step('sending')
    if (!granted || !await chatSendStillThere({ ...run, uid: ready.uid })) {
      await chatSendFinish(run, { outcome: 'not-sent', reason: 'chua-goi' })
      chatSendFail()
      return
    }
    chatSendBack = { ...chatSendBack, failures: 0, until: 0 }
    const call = chatSendExpect(claim.clientId)
    const { threadId, isGroup, text, clientId, ttlMs } = claim
    // Đã chuyển lệnh: im lặng, quá hạn hay sai dạng đều là "không rõ". Chỉ gửi CRM những gì classifySend trả.
    const answering = sendTab(run.tabId, { type: 'fire', nonce: run.nonce, expectDocId: run.docId, ttlMs, threadId, isGroup, text, clientId, ...(photo ? { photo: true } : {}) })
    const answer = await within(answering, PAGE_FIRE_MS)
    const verdict = C.classifySend(answer)
    await chatSendFinish(run, verdict)
    // Tab đứng quá hạn thì câu trả lời vẫn có thể tới sau. `run` giữ đúng nonce của lần này.
    if (answer === null) answering.then(late => chatSendLate(run, late)).catch(() => {})
    if (verdict.msgId) { call.msgId = verdict.msgId; chatSendMatch() }
  } finally {
    // Lỗi giữa chừng còn để lại lượt dở: xử như phần nền vừa thức dậy.
    try { await chatSendRecover() } finally { release() }
  }
}

// ── Báo cáo ─────────────────────────────────────────────────────────────────
const SEND_COUNTS = { sent: 'gui_ok', 'not-sent': 'gui_khong-goi', unknown: 'gui_khong-ro' }
/** Xoá lượt dở và lưu báo cáo trong cùng một lần ghi. Không có `report` thì chỉ xoá. `clear` false: giữ lượt dở (của lần khác). */
const chatSendFinish = (run, report, clear = true) => locked(async () => {
  const state = await load()
  await save({
    ...(clear ? { chatSendRun: null } : {}),
    ...(report ? {
      chatSendReports: [...(state.chatSendReports || []), { link: run.link, nonce: run.nonce, ...report }].slice(-20),
      stats: bump(state.stats, { [report.outcome === 'zalo-error' ? `gui_loi_${report.errorCode}` : SEND_COUNTS[report.outcome]]: 1 }),
    } : {}),
  })
})
/**
 * Câu trả lời muộn của trang (AC26): chỉ nhận câu "chắc chắn chưa gọi Zalo"; còn lại giữ "không rõ" đã báo.
 * Phần nền bị tắt trước đó thì lời hứa mất theo, lượt cũng ở lại "không rõ".
 */
const chatSendLate = async (run, answer) => {
  const verdict = C.classifySend(answer)
  if (verdict.outcome !== 'not-sent') return
  await chatSendFinish(run, verdict, false)
  chatSendPollAbort?.abort() // vòng kế gửi báo cáo ngay, không đợi hết lần hỏi chờ
  chatSendNap?.done()
  chatSendWake()
}
const chatSendRecover = async () => {
  const { chatSendRun: run } = await load()
  if (!run) return
  const decision = C.sendWakeDecision(run.phase)
  await chatSendFinish(run, decision === 'drop' ? null : decision === 'not-sent' ? { outcome: 'not-sent', reason: 'chua-goi' } : { outcome: 'unknown' })
}
// Một nonce có thể có hai báo cáo ("không rõ" rồi "chưa gửi" tới muộn): chỉ bỏ đúng báo cáo vừa xử.
const chatSendForget = ({ nonce, outcome }) => locked(async () => save({ chatSendReports: ((await load()).chatSendReports || []).filter(report => report.nonce !== nonce || report.outcome !== outcome) }))
const flushSendReports = async () => {
  const state = await load()
  if (!state.chatSendReports?.length) return
  const current = await linkOf(state)
  for (const { link, ...report } of state.chatSendReports) {
    if (link === current) {
      const { status } = await callCrm(state, 'POST', 'send/result', report, SEND_RESULT_MS)
      if (status === 401 || status === 403) { await acceptResponse(state, status); return }
      if (status === 0) return // không tới được CRM: vòng sau thử tiếp
      if (![200, 404, 400].includes(status)) continue // giữ lại, không chặn các báo cáo sau
    }
    await chatSendForget(report)
  }
}

// ── Số đo §11: mã tin và clientId có quay lại trong bản tin thấy lại không. Chỉ đếm, chỉ trong bộ nhớ. ──
const chatSendCalls = [], chatSendEchoes = []
const chatSendExpect = clientId => {
  const call = { clientId, msgId: '', ma: false, cli: false }
  chatSendCalls.push(call)
  if (chatSendCalls.length > 20) chatSendCalls.shift()
  return call
}
const chatSendMatch = () => {
  const counts = {}
  for (const call of chatSendCalls) {
    if (!call.ma && call.msgId && chatSendEchoes.some(m => m.messageId === call.msgId)) { call.ma = true; counts['gui_ma-khop'] = (counts['gui_ma-khop'] || 0) + 1 }
    if (!call.cli && chatSendEchoes.some(m => m.cliMsgId === call.clientId)) { call.cli = true; counts['gui_cli-khop'] = (counts['gui_cli-khop'] || 0) + 1 }
  }
  if (Object.keys(counts).length) countStats(counts).catch(() => {})
}
const chatSendEcho = messages => {
  if (!chatSendCalls.length || !Array.isArray(messages)) return
  for (const m of messages) if (m?.isSelf === true) chatSendEchoes.push({ messageId: m.messageId, cliMsgId: m.cliMsgId })
  chatSendEchoes.splice(0, Math.max(0, chatSendEchoes.length - 50))
  chatSendMatch()
}
