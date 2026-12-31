'use strict'
importScripts('crm-origins.js', 'crm-port.js', 'core.js', 'send.js')
const C = globalThis.ZaloExtensionCore
// Danh sách CRM sinh từ crm-origins.json lúc build (mục A2): chỉ những địa chỉ này nối được cổng và được gọi API.
const ORIGINS = Object.freeze([...(globalThis.ZaloCrmOrigins || [])])
// Địa chỉ tab Zalo lấy từ content_scripts của manifest (bản thật: https://chat.zalo.me/*; test thay bằng Zalo giả trên bản chép).
const ZALO_URLS = chrome.runtime.getManifest().content_scripts?.[0]?.matches || ['https://chat.zalo.me/*']
const knownOrigin = origin => ORIGINS.some(item => item.origin === origin)

const MAX_QUEUE = 5000
const MAX_HIDDEN_IDS = 5000
const MAX_AGE = 7 * 24 * 60 * 60 * 1000
const MAX_REQUEST = 380 * 1024
const MAX_BATCH = 50
const MAX_CHATS = 500
const MAX_DIRECTORY = 1500
const UNNAMED_GROUP = 'Nhóm chưa rõ tên'

// Chrome có thể tắt phần nền bất kỳ lúc nào: những gì phải sống sót nằm ở storage hoặc IndexedDB, đây chỉ là bản tạm.
const tabs = new Map() // tabId -> uid của trang Zalo đang mở, hỏi lại từ các tab sau mỗi lần thức dậy
const reportedAccounts = new Map() // tabId -> UID đã được trang xác nhận; probe không được ghi đè lịch sử chuyển tài khoản
const tabVersions = new Map() // ngăn kết quả probe cũ ghi đè sự kiện trang mở/đóng đến sau
const touchTabVersion = id => tabVersions.set(id, (tabVersions.get(id) || 0) + 1)
let tabsChecked = null
// Tab không trả lời lời hỏi trong hạn (bị đóng băng, treo): vẫn nằm trong `tabs` với tài khoản '' nên cổng chat ẩn đóng, và không lệnh nào đợi nó.
const silentTabs = new Set()
const PROBE_MS = 3000
let retryTimer = null

chrome.storage.local.setAccessLevel({ accessLevel: 'TRUSTED_CONTEXTS' }).catch(() => {})
chrome.storage.session.setAccessLevel({ accessLevel: 'TRUSTED_CONTEXTS' }).catch(() => {})

const load = () => chrome.storage.local.get(null)
const save = values => chrome.storage.local.set(values)
// Mọi thao tác đọc rồi ghi chạy lần lượt, để hai sự kiện cùng lúc không ghi đè kết quả của nhau.
let lockChain = Promise.resolve()
const locked = fn => {
  const run = lockChain.then(fn)
  lockChain = run.catch(() => {})
  return run
}
// Danh sách chat ẩn theo từng tài khoản; mỗi tab Zalo tự báo đã nhận danh sách mới của tài khoản nào hay chưa.
const loadHidden = async uid => new Set(((await chrome.storage.session.get('hiddenIds')).hiddenIds || {})[uid] || [])
// Trạng thái bảng chỉ nằm trong phiên. Mỗi tab có hàng đợi riêng; các lần ghi
// đối tượng dùng chung được tuần tự hoá để không làm mất tab khác.
const tabQueue = new Map(), tabSeq = new Map(), recvSeq = new Map(), appliedSeq = new Map()
const hiddenLatest = new Map(), hiddenRevision = new Map(), panelUids = new Map()
let panelEpoch = 0
let panelRequesting = false
let panelSeq = Date.now() * 1000
let panelWrites = Promise.resolve()
const panelWrite = fn => { const p = panelWrites.then(fn); panelWrites = p.catch(() => {}); return p }
const panelInit = chrome.storage.session.get(['panelSeq', 'panelTabSeq']).then(({ panelSeq: saved, panelTabSeq = {} }) => {
  if (Number.isSafeInteger(saved) && saved >= panelSeq) {
    const offset = saved + 1 - panelSeq
    panelSeq += offset
    for (const [id, seq] of tabSeq) tabSeq.set(id, seq + offset)
  }
  for (const [id, seq] of Object.entries(panelTabSeq)) if (!tabSeq.has(Number(id)) && Number.isSafeInteger(seq)) tabSeq.set(Number(id), seq)
})
const runInTab = (id, fn) => {
  const p = (tabQueue.get(id) || Promise.resolve()).then(() => panelInit).then(fn)
  tabQueue.set(id, p.catch(() => {}))
  return p
}
const bumpPanel = id => {
  const seq = ++panelSeq
  tabSeq.set(id, seq)
  panelWrite(async () => { await panelInit; await chrome.storage.session.set({ panelSeq, panelTabSeq: Object.fromEntries(tabSeq) }) }).catch(() => {})
  chrome.runtime.sendMessage({ type: 'panel-changed', tabId: id, seq }).catch(() => {})
}
const panelEvent = (id, fn) => {
  const received = (recvSeq.get(id) || 0) + 1
  recvSeq.set(id, received)
  bumpPanel(id)
  return runInTab(id, async () => { try { await fn() } finally { appliedSeq.set(id, received) } })
}
// Chat vừa bấm khi phần nền chưa biết danh sách ẩn (vừa thức dậy, hoặc tab Zalo khác đang tải): chỉ nằm trong bộ nhớ, không ghi storage, không hiện.
// Xét lại khi đã biết; mọi lần đặt chat khác của tab đó đều bỏ nó.
const pendingOpen = new Map() // tabId -> { uid, data, at }
const PENDING_OPEN_MS = 60000
const setOpenChat = (id, chat) => { pendingOpen.delete(id); return writeOpenChat(id, chat) }
const writeOpenChat = (id, chat) => panelWrite(async () => {
  const { openChats = {} } = await chrome.storage.session.get('openChats')
  const previous = openChats[id]
  const comparable = previous && !previous.blocked ? { ownerUid: previous.ownerUid, threadId: previous.threadId, isGroup: previous.isGroup } : previous
  if (JSON.stringify(comparable || null) === JSON.stringify(chat || null)) return
  bumpPanel(id)
  if (chat) openChats[id] = chat.blocked ? chat : { ...chat, seq: tabSeq.get(id) }
  else delete openChats[id]
  await chrome.storage.session.set({ openChats })
})
const receivePanelOpen = (id, uid, data) => panelEvent(id, () => applyPanelOpen(id, uid, data, Date.now()))
const retryPendingOpen = () => {
  for (const [id, entry] of [...pendingOpen]) panelEvent(id, async () => {
    if (pendingOpen.get(id) !== entry) return // đã có lần bấm hoặc lần xoá mới hơn
    pendingOpen.delete(id)
    if (Date.now() - entry.at < PENDING_OPEN_MS) await applyPanelOpen(id, entry.uid, entry.data, entry.at)
  }).catch(() => {})
}
// Bảng không tự hỏi lại: tab nào vừa nhận trả lời "đang chờ" thì phải được báo khi có thể đã hết chờ, nếu không nó đứng mãi ở đó.
const waitingViews = new Set()
const hiddenSettled = () => {
  retryPendingOpen()
  for (const id of [...waitingViews]) { waitingViews.delete(id); bumpPanel(id) }
}
const applyPanelOpen = async (id, uid, data, at) => {
  if (!await isCurrentDoc(id, data)) return
  if (data.chat == null) return setOpenChat(id, data.blocked ? { ownerUid: data.ownerUid, blocked: true } : null)
  if (!await ZaloCrmPort.accepts(uid, true)) return // không lấy `locked` ở đây: noteDoc giữ khoá trong lúc chờ hàng đợi này
  const chat = data.chat
  const state = await load()
  const ready = await panelHiddenReady(id, uid, state)
  const hidden = await loadHidden(uid)
  const latest = hiddenLatest.get(uid)
  const possible = typeof chat.threadId === 'string' && chat.threadId.length > 0 && chat.threadId.length <= 200 && typeof chat.isGroup === 'boolean' &&
    state.deviceToken && uid === state.pairedUid && data.ownerUid === uid && (panelUids.get(id) || tabs.get(id)) === uid &&
    !C.isHiddenChat(hidden, chat) && !C.isHiddenChat(latest, chat)
  if (possible && !(ready && latest)) {
    await setOpenChat(id, null)
    pendingOpen.set(id, { uid, data, at })
    return
  }
  const valid = possible && (state.serverChats || []).includes(C.chatKey(chat))
  await setOpenChat(id, valid ? { ownerUid: uid, threadId: chat.threadId, isGroup: chat.isGroup } : { ownerUid: data.ownerUid, blocked: true })
}
const receivePanelHidden = (uid, ids, sourceId) => {
  const incomplete = ids.length > MAX_HIDDEN_IDS
  // Một danh sách có thể đã cũ không bao giờ được mở lại chat trong lúc
  // danh sách vừa nhận còn chờ tới lượt xử lý.
  const latest = new Set([...(hiddenLatest.get(uid) || []), ...ids.filter(id => typeof id === 'string' && id)])
  hiddenLatest.set(uid, latest)
  hiddenRevision.set(uid, (hiddenRevision.get(uid) || 0) + 1)
  const affected = new Set([sourceId, ...[...tabs].filter(([, owner]) => owner === uid).map(([id]) => id), ...[...panelUids].filter(([, owner]) => owner === uid).map(([id]) => id)])
  for (const id of affected) panelEvent(id, async () => {
    const { openChats = {} } = await chrome.storage.session.get('openChats')
    const chat = openChats[id]
    if (chat?.ownerUid === uid && !chat.blocked && (incomplete || C.isHiddenChat(hiddenLatest.get(uid), chat))) await setOpenChat(id, { ownerUid: uid, blocked: true })
  }).catch(() => {})
}
const clearPanelChats = async () => {
  const ids = new Set([...tabs.keys(), ...panelUids.keys(), ...tabQueue.keys()])
  const pending = [...ids].map(id => panelEvent(id, () => setOpenChat(id, null)))
  const { openChats = {} } = await chrome.storage.session.get('openChats')
  for (const key of Object.keys(openChats)) if (!ids.has(Number(key))) pending.push(panelEvent(Number(key), () => setOpenChat(Number(key), null)))
  await Promise.all(pending)
}
// Thẻ chỉ được đọc và ghi trong phiên; thay đổi thẻ làm vô hiệu mọi lượt xem.
const clearPanelAuth = () => {
  panelEpoch += 1
  const pending = [...new Set([...tabs.keys(), ...panelUids.keys(), ...tabQueue.keys(), ...tabSeq.keys()])]
    .map(id => panelEvent(id, () => {}))
  return panelWrite(() => chrome.storage.session.remove('panelAuth')).then(() => { noteFriends(); return Promise.all(pending) })
}
// So sánh và xoá trong cùng hàng đợi ghi với việc cấp thẻ mới.
const clearRejectedPanelAuth = token => panelWrite(async () => {
  const { panelAuth } = await chrome.storage.session.get('panelAuth')
  if (!token || panelAuth?.token !== token) return null
  panelEpoch += 1
  const before = new Map(tabSeq), after = new Map()
  for (const id of new Set([...tabs.keys(), ...panelUids.keys(), ...tabQueue.keys(), ...tabSeq.keys()])) {
    panelEvent(id, () => {}).catch(() => {})
    after.set(id, tabSeq.get(id))
  }
  await chrome.storage.session.remove('panelAuth')
  noteFriends()
  return { before, after }
})
const lastView = new Map()
const panelFetchChat = (state, auth, chat) => {
  const query = new URLSearchParams({ threadId: chat.threadId, isGroup: String(chat.isGroup) })
  return ZaloCrmPort.fetch(`${state.crmOrigin}/api/zalo-personal/panel/chat?${query}`, {
    headers: { Authorization: `Bearer ${state.deviceToken}`, 'X-Zalo-Panel-Token': auth.token },
    credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer',
  })
}
const panelView = async id => {
  const step = await runInTab(id, async () => {
  const seq0 = tabSeq.get(id) || 0
  const state = await load()
  const session = await chrome.storage.session.get(['openChats', 'panelAuth'])
  const uid = panelUids.get(id) || tabs.get(id) || ''
  const chat = (session.openChats || {})[id]
  const ready = await panelHiddenReady(id, uid, state)
  // Đọc sau `ready`: dấu vượt giới hạn và việc đóng cổng nằm trong cùng một lần ghi.
  const hiddenOver = !!((await chrome.storage.session.get('hiddenIncomplete')).hiddenIncomplete || {})[uid]
  const hidden = await loadHidden(uid)
  if ((tabSeq.get(id) || 0) !== seq0 || (appliedSeq.get(id) || 0) !== (recvSeq.get(id) || 0)) return { tabId: id, seq: tabSeq.get(id) || 0, show: 'reload' }
  const latest = hiddenLatest.get(uid)
  const expiresAt = typeof session.panelAuth?.expiresAt === 'string' ? Date.parse(session.panelAuth.expiresAt) : session.panelAuth?.expiresAt
  const view = C.panelView({ paired: !!state.deviceToken, uid, pairedUid: state.pairedUid, hiddenKnown: ready && !!latest, hiddenOver, hidden: new Set([...hidden, ...(latest || [])]), serverChats: new Set(state.serverChats || []), chat, hasToken: !!session.panelAuth?.token && expiresAt > Date.now() && session.panelAuth.origin === state.crmOrigin })
  // Đang chờ danh sách ẩn (tab vừa mở, phần nền vừa thức dậy): không hiện gì, kể cả tên, nhưng cũng không đánh dấu chat là bị chặn.
  if (view.waiting) { waitingViews.add(id); return { tabId: id, seq: seq0, ...view } }
  if (hiddenOver) waitingViews.add(id) // bị chặn tới khi có danh sách đủ: lúc đó báo cho bảng hỏi lại
  else if (pendingOpen.has(id)) { retryPendingOpen(); return { tabId: id, seq: seq0, show: 'blocked', waiting: true } }
  if (chat && !chat.blocked && view.show === 'blocked') {
    await setOpenChat(id, { ownerUid: chat.ownerUid, blocked: true })
    if ((appliedSeq.get(id) || 0) !== (recvSeq.get(id) || 0)) return { tabId: id, seq: tabSeq.get(id) || 0, show: 'reload' }
    return { tabId: id, seq: tabSeq.get(id) || 0, show: 'blocked' }
  }
  const name = (state.chatDirectory || []).find(item => chat && C.chatKey(item) === C.chatKey(chat))?.name
  if (view.show === 'group' || view.show === 'customer') {
    // Không nhường lượt giữa phép kiểm cuối và lúc phát yêu cầu.
    const request = panelFetchChat(state, session.panelAuth, chat)
    if (view.show === 'customer') view.friend = C.friendStateOf(friendBook(state), String(chat.threadId))
    return { request, seq0, view, name, token: session.panelAuth.token }
  }
  return { tabId: id, seq: seq0, ...view, ...(name ? { zaloName: name } : {}) }
  })
  if (!step.request) return step
  let response, data
  try {
    response = await step.request
    data = await response.json().catch(() => null)
  } catch { response = null }
  if (response?.status === 401) {
    const cleared = await clearRejectedPanelAuth(step.token)
    const seq = tabSeq.get(id) || 0
    if (cleared && (cleared.before.get(id) || 0) === step.seq0 && seq === cleared.after.get(id)) return { tabId: id, seq, show: 'need-crm' }
    return { tabId: id, seq, show: 'reload' }
  }
  return runInTab(id, () => {
    const seq = tabSeq.get(id) || 0
    if (seq !== step.seq0 || (appliedSeq.get(id) || 0) !== (recvSeq.get(id) || 0)) return { tabId: id, seq, show: 'reload' }
    if (!response?.ok) return { tabId: id, seq, error: response?.status === 403 ? 'forbidden' : response?.status === 404 ? 'not-found' : 'network' }
    const payload = data?.success ? data.data : data
    lastView.set(id, { seq, customerId: payload?.customer?.id || payload?.customerId || null })
    return { tabId: id, seq, ...step.view, ...(step.name ? { zaloName: step.name } : {}), data: payload }
  })
}
/** Nhóm đang mở trong tab Zalo này, cho màn Thành viên nhóm. Cùng phép kiểm với `panelView` nhưng không gọi CRM: chat ẩn, chat chưa chắc chắn và chat 1-1 đều là null. */
const panelOpenGroup = id => runInTab(id, async () => {
  const seq0 = tabSeq.get(id) || 0
  const state = await load(), uid = panelUids.get(id) || tabs.get(id) || ''
  const { openChats = {}, hiddenIncomplete = {} } = await chrome.storage.session.get(['openChats', 'hiddenIncomplete'])
  const ready = await panelHiddenReady(id, uid, state), hidden = await loadHidden(uid)
  if ((tabSeq.get(id) || 0) !== seq0 || (appliedSeq.get(id) || 0) !== (recvSeq.get(id) || 0)) return { tabId: id, reload: true }
  const latest = hiddenLatest.get(uid), chat = openChats[id]
  const view = C.panelView({ paired: !!state.deviceToken, uid, pairedUid: state.pairedUid, hiddenKnown: ready && !!latest, hiddenOver: !!hiddenIncomplete[uid], hidden: new Set([...hidden, ...(latest || [])]), serverChats: new Set(state.serverChats || []), chat, hasToken: true })
  if (view.waiting) { waitingViews.add(id); return { tabId: id, waiting: true } } // sẽ được báo `panel-changed` khi hết chờ
  if (pendingOpen.has(id)) { retryPendingOpen(); return { tabId: id, waiting: true } }
  const groupId = view.show === 'group' ? C.canonicalGroupId(chat.threadId) : ''
  if (!groupId) return { tabId: id, group: null }
  const name = [...(state.selectedChats || []), ...(state.chatDirectory || [])].find(item => C.chatKey(item) === C.chatKey(chat))?.name
  return { tabId: id, group: { id: groupId, name: name || 'Nhóm chưa rõ tên' } }
})
const panelAction = async message => {
  const id = message.tabId
  const stale = () => ({ tabId: id, seq: tabSeq.get(id) || 0, error: 'stale' })
  const guid = value => typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  const step = await runInTab(id, async () => {
    const seq = tabSeq.get(id) || 0
    const state = await load()
    const session = await chrome.storage.session.get(['openChats', 'panelAuth'])
    const uid = panelUids.get(id) || tabs.get(id) || ''
    const chat = session.openChats?.[id]
    const ready = await panelHiddenReady(id, uid, state)
    const hidden = await loadHidden(uid)
    const latest = hiddenLatest.get(uid)
    const auth = session.panelAuth
    const expiry = typeof auth?.expiresAt === 'string' ? Date.parse(auth.expiresAt) : auth?.expiresAt
    const view = C.panelView({ paired: !!state.deviceToken, uid, pairedUid: state.pairedUid, hiddenKnown: ready && !!latest, hidden: new Set([...hidden, ...(latest || [])]), serverChats: new Set(state.serverChats || []), chat, hasToken: !!auth?.token && auth.origin === state.crmOrigin && expiry > Date.now() })
    if (message.seq !== seq || (tabSeq.get(id) || 0) !== seq || (recvSeq.get(id) || 0) !== (appliedSeq.get(id) || 0)) return stale()
    const write = message.type === 'panel-note' || message.type === 'panel-tag'
    const hasCustomer = !(message.type === 'panel-open-crm' && message.page !== undefined) && message.customerId !== undefined && message.customerId !== null && message.customerId !== ''
    const prior = lastView.get(id)
    if ((write || hasCustomer) && (!guid(message.customerId) || prior?.seq !== seq || prior.customerId !== message.customerId)) return stale()
    if (message.type === 'panel-open-crm') {
      if (message.page !== undefined && !ZaloCrmPort.pages.includes(message.page)) return stale()
      if (hasCustomer && view.show !== 'customer') return stale()
      if (!knownOrigin(state.crmOrigin)) return stale()
      return { openUrl: ZaloCrmPort.pageUrl(state.crmOrigin, message.page !== undefined ? `/${message.page}` : hasCustomer ? `/customers/${message.customerId}` : ''), seq }
    }
    if (message.type === 'panel-quick-replies' ? !['group', 'customer'].includes(view.show) : view.show !== 'customer') return stale()
    let path, method = 'GET', body
    if (message.type === 'panel-tags') path = 'tags'
    else if (message.type === 'panel-quick-replies') path = 'quick-replies'
    else if (message.type === 'panel-note') {
      body = typeof message.body === 'string' ? message.body.trim() : ''
      if (!body || body.length > 4000) return stale()
      path = `customers/${message.customerId}/notes`; method = 'POST'; body = JSON.stringify({ body })
    } else if (message.type === 'panel-tag') {
      if (!guid(message.tagId) || typeof message.on !== 'boolean') return stale()
      path = `customers/${message.customerId}/tags/${message.tagId}`; method = message.on ? 'POST' : 'DELETE'
    } else return stale()
    const headers = { Authorization: `Bearer ${state.deviceToken}`, 'X-Zalo-Panel-Token': auth.token }
    if (body !== undefined) headers['Content-Type'] = 'application/json'
    const request = ZaloCrmPort.fetch(`${state.crmOrigin}/api/zalo-personal/panel/${path}`, { method, headers, body, credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer' })
    return { request, seq, token: auth.token }
  })
  if (step.openUrl) {
    if ((tabSeq.get(id) || 0) !== step.seq) return stale()
    await chrome.tabs.create({ url: step.openUrl })
    return (tabSeq.get(id) || 0) === step.seq ? { tabId: id, seq: step.seq, ok: true } : stale()
  }
  if (!step.request) return step
  let response, data
  try { response = await step.request; data = await response.json().catch(() => null) } catch { response = null }
  if (response?.status === 401) {
    const cleared = await clearRejectedPanelAuth(step.token)
    const seq = tabSeq.get(id) || 0
    return cleared && (cleared.before.get(id) || 0) === step.seq && seq === cleared.after.get(id)
      ? { tabId: id, seq, error: 'need-crm' } : stale()
  }
  if ((tabSeq.get(id) || 0) !== step.seq) return stale()
  return runInTab(id, () => {
    if ((tabSeq.get(id) || 0) !== step.seq || (recvSeq.get(id) || 0) !== (appliedSeq.get(id) || 0)) return stale()
    if (!response?.ok) return { tabId: id, seq: step.seq, error: response?.status === 403 ? 'forbidden' : response?.status === 404 ? 'not-found' : 'network' }
    return { tabId: id, seq: step.seq, ok: true, data: data?.success ? data.data : data }
  })
}
const ownerUid = state => state.deviceToken ? state.pairedUid : state.observed?.uid
// Mốc thời gian của đồng bộ ban đầu (công cụ đo, 17/12/2026), trong storage.session: chỉ số mili giây, không mã hay nội dung.
// Chuỗi riêng, không dùng `locked`, để gọi được cả trong và ngoài lúc giữ khoá. Lỗi ghi thì bỏ qua.
let syncChain = Promise.resolve()
const noteSync = change => { syncChain = syncChain.then(async () => {
  const { dongBo = {} } = await chrome.storage.session.get('dongBo')
  const next = change(dongBo)
  if (next) await chrome.storage.session.set({ dongBo: next })
}).catch(() => {}) }
// Danh sách hội thoại (1.6.0): bộ đếm số nguyên trong storage.session, không mã chat, không tên.
const noteList = (field, add = 1) => noteSync(d => ({ ...d, dsHoiThoai: { ...(d.dsHoiThoai || {}), [field]: ((d.dsHoiThoai || {})[field] || 0) + add } }))
const MAX_LIST_ONLY = 600 // khoá chat chỉ có trong danh sách hội thoại, chưa có tin thật, theo UID
const MAX_MSG_SEEN = 1000 // khoá chat đã có tin thật đi qua máy này, theo UID
/** Thêm khoá vào tập có thứ tự (cũ nhất ở đầu), khoá đã có thì chuyển về cuối, quá `max` thì bỏ khoá cũ nhất. */
const pushKeys = (list, keys, max) => { const set = new Set(list || []); for (const key of keys) { set.delete(key); set.add(key) } return [...set].slice(-max) }
// hiddenDocs[tab] = { uid, docId }: tài liệu đã báo danh sách ẩn của tab. Mọi đường đóng gate (hiddenTabs[tab] đổi khỏi UID) xoá nó trong CÙNG lần ghi.
// `docId` chỉ truyền khi gate mở (uid thật) vì sự kiện `hidden` hợp lệ.
const setHiddenTab = async (tabId, uid, docId) => {
  const { hiddenTabs = {}, hiddenDocs = {} } = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs'])
  const before = hiddenTabs[tabId]
  if (uid === undefined) delete hiddenTabs[tabId]
  else hiddenTabs[tabId] = uid
  if (uid && docId) hiddenDocs[tabId] = { uid, docId }
  else delete hiddenDocs[tabId]
  await chrome.storage.session.set({ hiddenTabs, hiddenDocs })
  // Gate danh sách ẩn đổi thì kết quả panel-view đổi theo (blocked ↔ no-chat): báo bảng bên tải lại, không đổi seq.
  if (before !== hiddenTabs[tabId]) chrome.runtime.sendMessage({ type: 'panel-changed', tabId, seq: tabSeq.get(tabId) || 0 }).catch(() => {})
}
/** Trang báo một bản khác của tiện ích cũng đang chạy trên nó, nên bản này đứng yên. Gọi trong `locked`. */
const setPageBlocked = async (tabId, on) => {
  const { pageBlocked = {} } = await chrome.storage.session.get('pageBlocked')
  if (!!pageBlocked[tabId] === on) return
  if (on) pageBlocked[tabId] = 'hai-ban'
  else delete pageBlocked[tabId]
  await chrome.storage.session.set({ pageBlocked })
  announce()
}
/**
 * Chat có thể bị ẩn từ điện thoại lúc Zalo Web đóng, nên mỗi lần trang mở lại phải đợi danh sách chat ẩn mới rồi mới gửi về CRM.
 * Chỉ tính danh sách của đúng tài khoản đã ghép. Còn một tab của tài khoản đó, hoặc tab chưa rõ tài khoản, đang đợi thì chưa gửi.
 */
const hiddenKnown = async state => {
  await ensureTabs()
  const { hiddenTabs = {} } = await chrome.storage.session.get('hiddenTabs')
  return C.hiddenTabsKnown([...tabs].map(([id, uid]) => ({ id, uid })), hiddenTabs, state.pairedUid)
}
const bump = (stats = {}, counts) => {
  const next = { ...stats }
  for (const [key, count] of Object.entries(counts)) next[key] = (next[key] || 0) + count
  return next
}
const countStats = counts => locked(async () => save({ stats: bump((await load()).stats, counts) }))

// ── Hàng đợi ────────────────────────────────────────────────────────────────
let dbPromise
const openDb = () => dbPromise ??= new Promise((resolve, reject) => {
  const request = indexedDB.open('zalo-crm-inbox', 2)
  request.onupgradeneeded = () => {
    const db = request.result
    for (const name of ['queue', 'seen']) if (!db.objectStoreNames.contains(name)) db.createObjectStore(name, { keyPath: ['uid', 'messageId', 'type'] })
    // Bốn store lịch sử không bao giờ bị xoá khi 401, ngắt kênh hay ghép nối: trần 100 tin tính theo lần cài. Ngoại lệ duy nhất: CRM đã "Xoá toàn bộ" tài khoản (clearHistory).
    for (const [name, keyPath] of [['historyGroups', ['uid', 'groupId']], ['historyCount', ['uid', 'groupId']], ['historyIds', ['uid', 'messageId']], ['historyDone', ['uid', 'nonce']]]) {
      if (!db.objectStoreNames.contains(name)) db.createObjectStore(name, { keyPath })
    }
  }
  request.onsuccess = () => resolve(request.result)
  request.onerror = () => { dbPromise = null; reject(request.error) }
})
const transact = async (action, stores = ['queue', 'seen']) => {
  const db = await openDb()
  return new Promise((resolve, reject) => {
    const tx = db.transaction(stores, 'readwrite')
    const out = {}
    action(tx.objectStore('queue'), tx.objectStore('seen'), out, tx)
    tx.oncomplete = () => resolve(out)
    tx.onerror = () => reject(tx.error)
    tx.onabort = () => reject(tx.error || new Error('db-abort'))
  })
}
const readStore = async (name, method) => {
  const db = await openDb()
  return new Promise((resolve, reject) => {
    const request = db.transaction(name).objectStore(name)[method]()
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(request.error)
  })
}
const keyOf = row => [row.uid, row.messageId, row.type]
const queueRows = async () => (await readStore('queue', 'getAll')).sort((a, b) => a.sentAt - b.sentAt || a.createdAt - b.createdAt)
const removeRows = rows => rows.length ? transact(queue => { for (const row of rows) queue.delete(keyOf(row)) }) : null
const finishRows = rows => transact((queue, seen) => {
  for (const row of rows) {
    queue.delete(keyOf(row))
    seen.put({ uid: row.uid, messageId: row.messageId, type: row.type, createdAt: Date.now() })
  }
})
const addDropped = count => locked(async () => save({ dropped: ((await load()).dropped || 0) + count }))
const prune = async () => {
  const cutoff = Date.now() - MAX_AGE
  // Chọn và xoá trong cùng một transaction, đọc `lane` ngay trong đó: dòng vừa được nâng thành thụ động không bị coi là dòng lịch sử.
  const { dropped } = await transact((queue, _seen, out) => {
    out.dropped = 0
    queue.getAll().onsuccess = event => {
      const drop = C.pruneRows(event.target.result, cutoff, MAX_QUEUE)
      for (const row of drop) queue.delete(keyOf(row))
      out.dropped = drop.length
    }
  })
  if (dropped) await addDropped(dropped)
  const seen = (await readStore('seen', 'getAll')).sort((a, b) => a.createdAt - b.createdAt)
  const old = seen.filter((row, index) => row.createdAt < cutoff || index < seen.length - MAX_QUEUE)
  if (old.length) await transact((_queue, store) => { for (const row of old) store.delete(keyOf(row)) })
}

// ── Trạng thái ──────────────────────────────────────────────────────────────

const checkTabs = async () => {
  const found = await chrome.tabs.query({ url: ZALO_URLS })
  const versions = new Map(found.map(tab => [tab.id, tabVersions.get(tab.id) || 0]))
  const probed = new Map()
  const timedOut = new Map() // tabId -> lời hỏi còn treo cùng trạng thái lúc hỏi
  await Promise.all(found.map(async tab => {
    const before = { uid: tabs.get(tab.id), doc: docMem.get(tab.id) }
    // Hỏng (tab mở trước khi cài tiện ích, đang tải) thì answer null; quá hạn thì cả lời hỏi trả null.
    const asked = chrome.tabs.sendMessage(tab.id, { type: 'probe' }).then(answer => ({ answer }), () => ({ answer: null }))
    const reply = await within(asked, PROBE_MS)
    if (!reply) { timedOut.set(tab.id, { asked, before }); return }
    if (reply.answer?.hookReady) probed.set(tab.id, reply.answer.uid || '')
  }))
  // A tab may close while its probe is pending. Reconcile against Chrome's current
  // tab list, and never let that old probe resurrect an entry removed by onRemoved.
  const current = new Set((await chrome.tabs.query({ url: ZALO_URLS })).map(tab => tab.id))
  for (const tab of found) {
    const id = tab.id
    if (!C.tabEventIsCurrent(versions.get(id), tabVersions.get(id) || 0, current.has(id))) continue
    const late = timedOut.get(id)
    if (late) {
      if (tabs.get(id) !== late.before.uid) continue // sự kiện của tab đã tới trong lúc đợi
      tabs.set(id, '')
      silentTabs.add(id)
      // Gắn sau khi đã ghi '': trả lời tới lúc nào cũng không bị lượt ghi này đè.
      late.asked.then(({ answer }) => noteLateProbe(id, versions.get(id), late.before.doc, answer)).catch(() => {})
      continue
    }
    silentTabs.delete(id)
    if (probed.has(id)) tabs.set(id, probed.get(id))
    else tabs.delete(id)
  }
  for (const id of tabs.keys()) {
    if (!current.has(id) && (tabVersions.get(id) || 0) === (versions.get(id) ?? tabVersions.get(id) ?? 0)) {
      tabs.delete(id)
      silentTabs.delete(id) // tab đã chuyển sang trang khác
    }
  }
  // Dọn hàng của tab đã đóng trong hiddenTabs/tabDocs: đọc rồi ghi trong locked(), như noteDoc/setHiddenTab,
  // để không ghi đè bản mới (vd. noteDoc vừa đặt hiddenTabs[tab] = '' sau khi tải lại) bằng ảnh chụp cũ.
  // Không chờ ở đây: checkTabs có thể chạy từ bên trong locked() (openRun → ensureTabs), chờ sẽ tự khoá.
  // hiddenTabsKnown chỉ xét tab đang mở, nên hàng thừa của tab đã đóng không ảnh hưởng cổng gửi.
  // Danh sách `current` có thể cũ hơn sự kiện đầu của một tab vừa mở (noteDoc vào hàng đợi trước việc dọn này):
  // hỏi lại Chrome ngay trong locked() và chỉ xoá hàng của tab thật sự không còn.
  locked(async () => {
    const live = new Set((await chrome.tabs.query({ url: ZALO_URLS })).map(tab => tab.id))
    const session = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs', 'tabDocs', 'pageBlocked'])
    let sessionChanged = false
    for (const field of ['hiddenTabs', 'hiddenDocs', 'tabDocs', 'pageBlocked']) {
      const rows = session[field] || {}
      for (const key of Object.keys(rows)) {
        const id = Number(key)
        if (!live.has(id) && !current.has(id) && (tabVersions.get(id) || 0) === (versions.get(id) ?? tabVersions.get(id) ?? 0)) {
          delete rows[key]
          sessionChanged = true
        }
      }
      session[field] = rows
    }
    if (sessionChanged) await chrome.storage.session.set({ hiddenTabs: session.hiddenTabs || {}, hiddenDocs: session.hiddenDocs || {}, tabDocs: session.tabDocs || {} })
  }).catch(() => {})
}
/** Tab im lặng nay trả lời: ghi như một lượt hỏi bình thường, trừ khi từ lúc hỏi đã có sự kiện, chuyển trang hay đóng tab. Lời hỏi hỏng muộn thì giữ cổng đóng. */
const noteLateProbe = async (id, version, doc, answer) => {
  if (!answer) return
  const tab = await chrome.tabs.get(id).catch(() => null)
  if (!silentTabs.has(id) || !tabs.has(id) || !C.tabEventIsCurrent(version, tabVersions.get(id) || 0, !!tab && isZaloUrl(tab.url))) return
  if (docMem.get(id) !== doc || (answer.docId && doc && answer.docId !== doc)) return
  silentTabs.delete(id)
  if (!answer.hookReady) { tabs.delete(id); return }
  tabs.set(id, answer.uid || '')
  if ((await load()).peopleShare) await pushShare(id)
  hiddenSettled()
  drain()
  announce()
}
const ensureTabs = () => tabsChecked ??= checkTabs().catch(() => { tabsChecked = null })
const statusOf = (state, knowsHidden) => {
  if (!state.deviceToken) return state.needsPair ? 'needs-pair' : 'not-paired'
  if (state.blocked) return 'wrong-account'
  const open = [...tabs.values()].filter(Boolean)
  if (!open.includes(state.pairedUid)) return open.length ? 'wrong-account' : silentTabs.size ? 'tab-silent' : 'no-tab'
  if (!knowsHidden) return 'waiting-hidden'
  return state.netError ? 'offline' : 'connected'
}
const haltPublic = async state => {
  const link = await linkOf(state)
  return link && state.activeHalt?.link === link ? { link, reason: C.historyReason(state.activeHalt.reason), haltSeq: Number.isSafeInteger(state.activeHalt.haltSeq) ? state.activeHalt.haltSeq : null } : null
}
/** Nhóm đủ điều kiện cho danh sách 15: giữ nhóm đã chốt, bổ sung nhóm mới (nhóm có tin thật trước). */
const setupGroups = (state, hidden, have) => {
  const seen = seenKeys(state)
  return C.pickSetupGroups(sendableGroupChats(state), hidden, { have: have || [], isSeen: chat => seen.has(C.chatKey(chat)) })
}
/** Danh sách nhóm để hiện số: chưa chốt thì là danh sách sẽ chốt nếu bắt đầu lúc này. */
const shownGroups = (state, hidden) => onlyFor(state) || new Set(setupGroups(state, hidden))
const onlyFor = state => {
  const groups = state.setup?.[state.pairedUid]?.groups
  return Array.isArray(groups) ? new Set(groups) : null
}
// Chỉ gọi trong locked để cập nhật trạng thái chuẩn bị theo từng UID.
const refreshSetup = async (state, hidden) => {
  const uid = state.pairedUid
  if (!state.deviceToken || !uid) return null
  const setup = { ...(state.setup || {}) }
  let entry = { ...(setup[uid] || { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 }) }
  if (entry.groups !== null || ['running', 'paused', 'done'].includes(state.history?.status)) entry.groups = setupGroups(state, hidden, entry.groups)
  const knowsHidden = await hiddenKnown(state), restored = state.restoreGen != null && state.restoreGen === state.pairGen && !state.pairRestore
  const syncParts = [knowsHidden, restored, restored && !state.selectionPending, restored && await readStore('queue', 'count') === 0]
  if (!entry.syncedAt && syncParts.every(Boolean)) entry.syncedAt = Date.now()
  setup[uid] = entry
  for (const key of Object.keys(setup).filter(key => key !== uid).sort((a, b) => (setup[a].startedAt || 0) - (setup[b].startedAt || 0)).slice(0, Math.max(0, Object.keys(setup).length - 20))) delete setup[key]
  const scoped = { ...state, setup }
  const meta = await historyMeta(uid)
  const picked = C.pickHistoryGroup({ chats: sendableGroupChats(state), hidden, groups: meta.groups, counts: meta.counts, only: shownGroups(scoped, hidden) })
  const namesLeft = nameCandidates(scoped, hidden, Infinity).length
  // Phần đã xong của nhóm đang lấy dở, để thanh tiến độ nhích theo từng trang tin; chưa xong thì không bao giờ đầy.
  const historyPart = picked.next ? Math.min(0.9, (meta.counts[picked.next.groupId] || 0) / C.HISTORY_CAP) : 0
  const namesMissing = nameCandidates({ ...scoped, groupAskedAt: {} }, hidden, Infinity).length // kể cả nhóm vừa hỏi mà Zalo chưa trả tên
  const nameOk = nameAllowed(scoped)
  const namesTotal = new Set([...(state.chatDirectory || []), ...(state.selectedChats || [])].filter(chat => chat.isGroup && nameOk(chat) && !C.isHiddenChat(hidden, chat)).map(C.chatKey)).size
  const halt = await haltPublic(state)
  const restoreProblem = state.restoreMismatch != null && state.restoreMismatch === state.pairGen ? 'ds-crm-khac' : state.restoreFailedAt > 0 && state.restoreGen !== state.pairGen ? 'crm-chua-tra-ds' : ''
  const steps = C.setupSteps({ connected: true, knowsHidden, synced: !!entry.syncedAt, syncParts, restoreProblem, groups: entry.groups, historyPicked: picked, historyPart, namesLeft, namesMissing, namesTotal, halt, historyStatus: state.history?.status, historyReason: state.history?.reason, namesStatus: state.groupNames?.status, namesReason: state.groupNames?.reason })
  if (steps.done && entry.status === 'running') entry.status = 'done'
  if (JSON.stringify(setup) !== JSON.stringify(state.setup || {})) await save({ setup })
  const startWait = state.history?.status === 'idle' && picked.needed ? Math.max(0, (state.history.eligibleAt || 0) - Date.now()) : 0
  return { uid, status: entry.status, steps, etaMs: startWait + C.setupEtaMs({ historyLeft: picked.needed, namesLeft }) }
}
/** Việc đang diễn ra ngay lúc này, chỉ để màn hình của tiện ích nói rõ; không vào báo cáo kỹ thuật. Tên nhóm chỉ có khi đã biết danh sách chat ẩn. */
const setupNow = async (state, hidden, knowsHidden) => {
  const { status, eligibleAt } = state.history || {}
  const next = status === 'running' && knowsHidden ? (await pickGroup(state, state.pairedUid, hidden)).next : null
  const chat = next && [...(state.selectedChats || []), ...(state.chatDirectory || [])].find(c => c.isGroup && C.canonicalGroupId(String(c.threadId)) === next.groupId && c.name && !c.name.startsWith(UNNAMED_GROUP) && c.name !== String(c.threadId))
  return { startsAt: status === 'idle' ? eligibleAt || 0 : 0, nextCallAt: state.nextActiveAt || 0, group: chat?.name || '',
    wait: await tabProblem(state, knowsHidden) || (state.blocked ? 'crm-tu-choi' : state.netError ? 'crm-mat-mang' : state.waitHandoff ? 'cho-ban-giao' : '') }
}
/** Số tin cũ đã lấy để hiện và để báo cáo: bỏ nhóm đang ẩn, kể cả nhóm bị ẩn sau khi đã lấy. */
const historyMessages = (counts, hidden, only = null) => Object.entries(counts).filter(([id]) => (!only || only.has(id)) && !C.isHiddenGroup(hidden, id)).reduce((sum, [, n]) => sum + n, 0)
const historyPublic = async state => {
  const uid = state.pairedUid
  const meta = uid && state.deviceToken ? await historyMeta(uid).catch(() => ({ groups: {}, counts: {} })) : { groups: {}, counts: {} }
  const hidden = uid ? await loadHidden(uid) : new Set()
  const picked = uid && state.deviceToken ? C.pickHistoryGroup({ chats: sendableGroupChats(state), hidden, groups: meta.groups, counts: meta.counts, only: shownGroups(state, hidden) }) : { needed: 0, finished: 0 }
  return {
    status: state.history?.status || 'idle', reason: C.historyReason(state.history?.reason || ''), groupsTotal: picked.needed + picked.finished, groupsDone: picked.finished,
    messages: historyMessages(meta.counts, hidden, shownGroups(state, hidden)), cancelling: !!state.activeRun?.cancelled && !C.isFriendTask(state.activeRun.task),
  }
}
/** Vì sao lượt gửi đang đứng yên, để màn Kết bạn nói cho nhân viên; '' khi không có gì cản. Cùng các điều kiện của `openRun`. */
const friendWaitReason = async (state, knowsHidden) => !state.deviceToken || !friendRunning ? '' : tabProblem(state, knowsHidden)
const tabProblem = async (state, knowsHidden) => {
  const found = await zaloTabs()
  if (found.length !== 1) return found.length ? 'nhieu-tab' : 'khong-co-tab'
  const uid = tabs.get(found[0].id)
  return !uid ? 'chua-co-hook' : uid !== state.pairedUid ? 'khac-tai-khoan' : knowsHidden ? '' : 'chua-biet-chat-an'
}
/** Người dùng có thể tắt quyền của tiện ích trên chat.zalo.me trong chrome://extensions; khi đó tiện ích không thấy cả tab. */
const zaloAllowed = () => chrome.permissions.contains({ origins: ZALO_URLS }).catch(() => true)
/** Trước khi ghép: vì sao lúc này không tab nào cho thấy tài khoản, để cửa sổ nhỏ nói đúng việc cần làm. Xét tab thật, không dựa vào tài khoản đã thấy lần trước. */
const missingAccountReason = async state => {
  if (state.deviceToken) return ''
  if (!await zaloAllowed()) return 'no-access'
  const found = await zaloTabFacts()
  if (!found.length) return 'no-tab'
  if (state.observed?.uid && found.some(tab => tab.uid === state.observed.uid)) return ''
  if (state.observed?.uid && found.some(tab => tab.uid)) return 'other-account' // đang đổi tài khoản, hoặc tab của tài khoản đã thấy vừa đóng
  if (found.some(tab => silentTabs.has(tab.id))) return 'tab-silent' // đã mở sẵn mà chưa trả lời: tải lại hay mở thêm không phải việc đầu tiên
  if (found.some(tab => tab.hookReady)) return 'not-logged-in'
  return found.some(tab => tab.complete) ? 'reload-tab' : 'loading' // Chrome không gắn tiện ích vào tab đã mở từ trước khi cài
}
/** Dựng xong mà phiên đã đổi (đổi tài khoản, vừa ẩn một chat) thì dựng lại; đổi mãi thì trả như lúc chưa biết danh sách chat ẩn. */
const publicState = async () => {
  for (let round = 0; ; round++) {
    const session = await ZaloCrmPort.session(await load())
    const view = await buildState(round === 3)
    if (round === 3 || session === await ZaloCrmPort.session(await load())) return view
  }
}
const buildState = async hideAll => {
  await ensureTabs()
  let state = await load()
  const accountMissing = await missingAccountReason(state) // hỏi tab trước, để phần trạng thái đọc sau là mới nhất
  let setup = await locked(async () => { const current = await load(); return refreshSetup(current, await loadHidden(ownerUid(current))) })
  const knowsHidden = !hideAll && await hiddenKnown(await load())
  state = await ZaloCrmPort.visible(await load(), knowsHidden)
  const [hidden, queueCount] = [await loadHidden(ownerUid(state)), await readStore('queue', 'count').catch(() => 0)]
  if (!state.deviceToken) setup = null // cổng có thể coi như chưa ghép khi Zalo đang mở tài khoản khác
  if (setup && !setup.steps.done) setup.now = await setupNow(state, hidden, knowsHidden)
  const selected = state.selectedChats || []
  const chosen = new Set(selected.map(C.chatKey))
  const directory = (state.chatDirectory || []).filter(chat => !C.isHiddenChat(hidden, chat) && !chosen.has(C.chatKey(chat)))
  return {
    status: statusOf(state, knowsHidden), connected: !!state.deviceToken, pairedUid: state.deviceToken ? state.pairedUid : '',
    // Trước khi ghép nối: tài khoản đang mở. Sau khi ghép nối: tài khoản đã ghép.
    accountName: state.deviceToken ? state.pairedName : state.observed?.name || '', accountKnown: !!state.observed?.uid, accountMissing,
    crmOrigin: state.crmOrigin || '', queueCount, lastSentAt: state.lastSentAt || null, dropped: state.dropped || 0,
    setup, history: await historyPublic(state), round: await roundPublic(state, knowsHidden), oldChats: await oldPublic(state, knowsHidden), halt: await haltPublic(state), waitHandoff: !!state.waitHandoff,
    groupNames: { status: state.groupNames?.status || 'idle', reason: state.groupNames?.reason || '' },
    friends: { running: !!state.deviceToken && friendRunning, seq: friendSeq, wait: await friendWaitReason(state, knowsHidden),
      login: (await chrome.storage.session.get('panelAuth')).panelAuth?.issuedAt ?? null }, // lần đăng nhập CRM đang dùng: đổi thì màn Kết bạn phải ẩn tới khi CRM xác nhận lại là ai
    contacts: await contactsPublic(state), people: await peoplePublic(state),
    netError: state.netError || '', selectionPending: !!state.selectionPending,
    chats: [...selected.map(chat => ({ ...chat, selected: true })), ...directory.map(chat => ({ ...chat, selected: false }))],
    connect: flowPublic(await readFlow()), crm: crmPublic(), originRemoved: !!state.originRemoved,
    crmName: ORIGINS.find(item => item.origin === state.crmOrigin)?.name || '',
    pageBlocked: Object.values((await chrome.storage.session.get('pageBlocked')).pageBlocked || {})[0] || '',
    ...state.shown, // phần thêm của cổng (tài khoản, phiên); bản CRM không có
  }
}
let announceTimer = null
const announce = () => {
  announceTimer ??= setTimeout(async () => {
    announceTimer = null
    const state = await publicState().catch(() => null)
    if (!state) return
    const calm = ['connected', 'not-paired'].includes(state.status)
    chrome.action.setBadgeText({ text: calm ? '' : '!' }).catch(() => {})
    chrome.action.setBadgeBackgroundColor({ color: '#b3261e' }).catch(() => {})
    chrome.runtime.sendMessage({ type: 'state-changed', state }).catch(() => {}) // không có trang nào đang mở
    pushMembers().catch(() => {})
  }, 100)
}

// ── Gọi CRM ─────────────────────────────────────────────────────────────────
/** Không bao giờ ném lỗi; status 0 là không tới được CRM. Mã thiết bị chỉ nằm trong tiêu đề Authorization. */
const callCrm = async (state, method, path, body, timeoutMs = 20000, signal = null) => {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), timeoutMs)
  signal?.addEventListener('abort', () => controller.abort())
  if (signal?.aborted) controller.abort()
  try {
    const headers = { Accept: 'application/json' }
    if (body !== undefined) headers['Content-Type'] = 'application/json'
    if (state.deviceToken) headers.Authorization = `Bearer ${state.deviceToken}`
    const response = await ZaloCrmPort.fetch(`${state.crmOrigin}/api/zalo-personal/${path}`, {
      method, headers, body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer', signal: controller.signal,
    })
    const json = await response.json().catch(() => null)
    const after = response.headers.get('Retry-After') || ''
    const retryAfter = /^\d+$/.test(after) ? Number(after) * 1000 : Math.max(0, Date.parse(after) - Date.now()) || 0
    const errorCode = typeof json?.errorCode === 'string' ? json.errorCode.slice(0, 60) : ''
    return { status: response.status, data: json?.success ? json.data : null, raw: json?.data ?? null, retryAfter, errorCode }
  } catch { return { status: 0, data: null, raw: null, retryAfter: 0, errorCode: '' } } finally { clearTimeout(timer) }
}
/** Tải nội dung nhị phân. Null: không tải được. */
const callCrmBytes = async (state, path, body, timeoutMs) => {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), timeoutMs)
  try {
    const response = await ZaloCrmPort.fetch(`${state.crmOrigin}/api/zalo-personal/${path}`, {
      method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${state.deviceToken}` }, body: JSON.stringify(body),
      credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer', signal: controller.signal,
    })
    return response.status === 200 ? new Uint8Array(await response.arrayBuffer()) : null
  } catch { return null } finally { clearTimeout(timer) }
}
const sameLink = (a, b) => a.deviceToken === b.deviceToken && a.crmOrigin === b.crmOrigin
/** Cập nhật trạng thái kết nối theo phản hồi. Trả về false khi phải ngừng. Phản hồi của lần ghép nối cũ bị bỏ qua. */
const applyResponseState = async (state, used, status) => {
    const kind = C.classifyHttp(status)
    if (!sameLink(state, used)) return { ok: false, reauth: false }
    if (kind === 'reauth') {
      endShare(state.deviceToken)
      // C4b: 401 giữ ô activeRun ở pha sending (đợi kết quả fire), các pha khác thì giải phóng. pendingReports và bốn store lịch sử được giữ.
      await save({ deviceToken: null, needsPair: true, selectedChats: [], serverChats: [], selectionPending: false, blocked: false, netError: '', handoffs: {}, pairRestore: null, peopleShare: null, peopleSent: null, peopleWait: null, ...(state.activeRun && C.detachRunDecision(state.activeRun.phase) === 'release' ? { activeRun: null } : {}) })
      await transact((queue, seen) => { queue.clear(); seen.clear() })
      await clearFriendUids()
      return { ok: false, reauth: true }
    }
    if (kind === 'wrong-account') {
      await save({ blocked: true })
      if (state.peopleShare) {
        heldList = null
        shareEpoch += 1
        // Danh sách chưa tới được CRM thì tính như gửi hỏng. `state` là bản đọc trước khi bị chặn.
        if (state.peopleWait) await giveUpList({ ...state, blocked: false }, state.peopleWait, Date.now() + PEOPLE_AGAIN_MS)
        pushShare().catch(() => {})
      }
      return { ok: false, reauth: false }
    }
    await save({ blocked: false, netError: kind === 'retry' ? (status ? String(status) : 'NETWORK') : '' })
    return { ok: true, reauth: false }
}
const acceptResponse = async (used, status) => {
  const result = await locked(async () => applyResponseState(await load(), used, status))
  const ok = result.ok
  const kind = C.classifyHttp(status)
  if (kind === 'reauth' && !ok) {
    const current = await load()
    if (!current.deviceToken) { await clearPanelAuth(); await clearPanelChats() }
  }
  announce()
  return ok
}

// ── Danh sách chat đưa về CRM ───────────────────────────────────────────────────────────────
/** Đổi danh sách tại máy này, có hiệu lực ngay trước khi gọi mạng. Gọi trong `locked`. */
const applySelection = async (chats, patch = {}) => {
  const keys = new Set(chats.map(C.chatKey))
  await save({ ...patch, selectedChats: chats, selectionPending: true, selectionRevision: ((await load()).selectionRevision || 0) + 1 })
  const gone = (await queueRows()).filter(row => !keys.has(C.chatKey(row)))
  await removeRows(gone)
  return gone.length
}
/** Gọi trong `locked`: CRM cần nhận lại danh sách chat. */
const markPending = async () => save({ selectionPending: true, selectionRevision: ((await load()).selectionRevision || 0) + 1 })
/** Chat CRM đã xác nhận có trong danh sách (theo lần lưu thành công gần nhất) và vẫn còn trong danh sách ở máy này. */
const sendableKeys = state => {
  const onServer = new Set(state.serverChats || [])
  return new Set((state.selectedChats || []).map(C.chatKey).filter(key => onServer.has(key)))
}
/** Đúng một tab Zalo đang mở và tab đó đã báo danh sách ẩn của đúng UID ghép. Gọi trong `locked`. */
const singleZaloTab = async state => {
  const found = await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])
  if (found.length !== 1) return false
  const { hiddenTabs = {} } = await chrome.storage.session.get('hiddenTabs')
  return hiddenTabs[found[0].id] === state.pairedUid
}
let pushDeferred = false // lượt lưu vừa bị hoãn vì chat chỉ có trong danh sách hội thoại mà chưa chắc chắn một tab (không phải lỗi CRM)
const pushSelectionOnce = async () => {
  pushDeferred = false
  // Danh sách đổi trong lúc đang lưu thì lưu tiếp, để lượt gửi tin không đi trước danh sách có chat của tin đó.
  for (let round = 0; round < 3; round++) {
    // Dựng thân PUT trong cùng một lượt khoá với lúc kiểm danh sách chat ẩn và số tab, ngay trước callCrm (kể cả lần thử lại):
    // tên chat cũng là dữ liệu, không được gửi tên chat vừa ẩn. Có chat chỉ-từ-danh-sách thì không bao giờ gửi thân thiếu: hoãn cả lượt.
    const built = await locked(async () => {
      const now = await load()
      const ready = await hiddenKnown(now)
      if (!now.deviceToken || !now.selectionPending) return { done: true }
      if (!ready || !canSend(now)) return { done: false }
      const hidden = await loadHidden(now.pairedUid)
      const only = new Set((now.listOnly || {})[now.pairedUid] || [])
      const selected = now.selectedChats || []
      if (only.size && selected.some(chat => only.has(C.chatKey(chat))) && !await singleZaloTab(now)) { pushDeferred = true; noteList('hoanPutNhieuTab'); return { done: false } }
      const seen = new Set()
      // Tên tạm của nhóm (bản cũ có thể đã lưu kèm tên người nhắn, kể cả chủ tài khoản) không gửi lên: dùng mã chat.
      const chats = selected.filter(chat => !C.isHiddenChat(hidden, chat) && !seen.has(C.chatKey(chat)) && seen.add(C.chatKey(chat))).slice(0, MAX_CHATS)
        .map(({ threadId, isGroup, name, avatar }) => ({ threadId, isGroup, name: !name || name.startsWith(UNNAMED_GROUP) ? threadId : name, ...(avatar ? { avatarUrl: avatar } : {}) }))
      return { state: now, chats }
    })
    if (built.done !== undefined) return built.done
    const { state, chats } = built
    const { status } = await callCrm(state, 'PUT', 'chats', { zaloUserId: state.pairedUid, chats })
    if (!await acceptResponse(state, status) || C.classifyHttp(status) !== 'success') return false
    const settled = await locked(async () => {
      const now = await load()
      if (!sameLink(now, state)) return true
      // Chat vừa ẩn trong lúc lưu: không ghi lại mã của nó.
      const hiddenNow = await loadHidden(now.pairedUid)
      const serverChats = chats.filter(chat => !C.isHiddenChat(hiddenNow, chat)).map(C.chatKey)
      if (chats.length) noteSync(d => d.ghepLuc && !d.chatDau ? { ...d, chatDau: Date.now() } : null)
      if (now.selectionRevision === state.selectionRevision) { await save({ serverChats, selectionPending: false }); return true }
      await save({ serverChats })
      return false
    })
    if (settled) return true
  }
  return false
}
// Mỗi lần chỉ một lượt lưu danh sách chat: CRM thay cả danh sách, nên lượt cũ về sau sẽ chọn lại chat vừa bỏ.
let pushChain = Promise.resolve(true)
const pushSelection = () => {
  const run = pushChain.then(pushSelectionOnce, pushSelectionOnce)
  pushChain = run.catch(() => false)
  return run
}
// ── Dữ liệu từ trang Zalo ───────────────────────────────────────────────────
const learnNames = (state, rows) => {
  const directory = new Map((state.chatDirectory || []).map(chat => [C.chatKey(chat), chat]))
  let selected = state.selectedChats || []
  let renamed = false
  for (const row of rows) {
    const key = C.chatKey(row)
    if (row.weak && directory.has(key)) continue
    directory.delete(key) // đưa chat vừa có tin xuống cuối, để khi quá dài thì bỏ chat lâu không dùng
    directory.set(key, { threadId: row.threadId, isGroup: row.isGroup, name: row.name })
    if (!row.weak && selected.some(chat => C.chatKey(chat) === key && chat.name !== row.name)) {
      selected = selected.map(chat => C.chatKey(chat) === key ? { ...chat, name: row.name } : chat)
      renamed = true
    }
  }
  return { chatDirectory: [...directory.values()].slice(-MAX_DIRECTORY), ...(renamed ? { selectedChats: selected, selectionPending: true, selectionRevision: (state.selectionRevision || 0) + 1 } : {}) }
}
const onMessages = async (uid, data, tabId) => {
  if (data.replayed !== true) chatSendEcho(data.messages)
  // Chỉ để đếm: gỡ trước khi sự kiện thô có thể bị giữ trong storage.session (holdEvent).
  if (Array.isArray(data.messages)) for (const m of data.messages) if (m && typeof m === 'object') delete m.cliMsgId
  const messages = (Array.isArray(data.messages) ? data.messages : []).map(C.pickMessage).filter(Boolean)
  const added = await locked(async () => {
    // Tin phát lại chỉ nhận khi đúng lần ghép hiện hành: không có mã thiết bị, khác UID đã ghép hoặc khác thế hệ thì bỏ ngay,
    // trước gate và trước mọi ghi (không đổi held, hàng đợi, số tin bỏ hay số đếm). Sự kiện lấy ra từ held cũng đi qua đây.
    if (data.replayed === true) {
      const now = await load()
      if (!now.deviceToken || uid !== now.pairedUid || !Number.isSafeInteger(data.replayGen) || data.replayGen !== now.pairGen) return 0
    }
    if (!await gate(tabId, uid, data)) return 0
    const [state, hidden] = [await load(), await loadHidden(uid)]
    // Đang chờ khôi phục lựa chọn sau khi ghép: không học chat, không PUT chats, không ghi queue. Chỉ giữ tin trong bộ đệm.
    if (state.pairRestore && state.deviceToken && tabId !== undefined) { await holdEvent(tabId, uid, data); return 0 }
    const counts = {}
    for (const m of messages) {
      const key = data.replayed === true ? 'phat-lai-sau-ghep' : [m.isGroup ? 'nhom' : 'ca-nhan', m.isSelf ? 'cua-minh' : 'cua-khach', data.source === 'socket' ? 'socket' : 'trang', ...(m.type === 'recall' ? ['thu-hoi'] : [])].join('_')
      counts[key] = (counts[key] || 0) + 1
    }
    const patch = { stats: bump(state.stats, counts) }
    if (state.deviceToken && uid !== state.pairedUid) { await save(patch); return 0 }
    // Bằng chứng tin thật (kể cả tin phát lại): chỉ chat có khoá ở đây mới được tiện ích chủ động hỏi Zalo; có tin thật thì không còn là chat chỉ-từ-danh-sách.
    if (state.deviceToken && messages.length) {
      const keys = [...new Set(messages.filter(m => !C.isHiddenChat(hidden, m)).flatMap(C.chatKeyForms))] // mọi dạng mã tương đương của nhóm
      if (keys.length) {
        patch.msgSeen = { ...(state.msgSeen || {}), [uid]: pushKeys((state.msgSeen || {})[uid], keys, MAX_MSG_SEEN) }
        const only = (state.listOnly || {})[uid] || []
        if (only.some(key => keys.includes(key))) patch.listOnly = { ...(state.listOnly || {}), [uid]: only.filter(key => !keys.includes(key)) }
      }
    }
    // Tên chat cá nhân lấy từ tin của người kia, không bao giờ lấy tên của chủ tài khoản.
    const names = messages.filter(m => !C.isHiddenChat(hidden, m)).flatMap(m => m.isGroup
      ? [{ threadId: m.threadId, isGroup: true, weak: true, name: `${UNNAMED_GROUP}${m.senderName && !m.isSelf ? ` (có ${m.senderName})` : ''}`.slice(0, 200) }]
      : m.isSelf || !m.senderName?.trim() ? [] : [{ threadId: m.threadId, isGroup: false, name: m.senderName.trim().slice(0, 200) }])
    const learned = learnNames(state, names)
    if (!state.deviceToken) { await save({ ...patch, ...learned }); return 0 }
    // Lấy mọi chat: chat có tin (trừ chat ẩn) tự vào danh sách đưa về CRM.
    const next = { ...state, ...learned }
    const { chats, changed } = C.includeChats(next.selectedChats || [], next.chatDirectory || [], messages.filter(m => !C.isHiddenChat(hidden, m)), MAX_CHATS, UNNAMED_GROUP)
    if (changed) {
      // Quá giới hạn chat: tin đang chờ của chat bị bỏ được đếm vào số tin bỏ.
      const lost = await applySelection(chats, { ...patch, ...learned })
      if (lost) await save({ dropped: ((await load()).dropped || 0) + lost })
    }
    else await save({ ...patch, ...learned, selectedChats: chats })
    const chosen = C.filterSelected(messages, new Set(chats.map(C.chatKey)), hidden)
    // Tin của chat cũ hơn mọi chat khi danh sách đã đủ 500: không lấy, đếm vào số tin bỏ.
    const skipped = messages.filter(m => !C.isHiddenChat(hidden, m)).length - chosen.length
    if (skipped > 0) await save({ dropped: ((await load()).dropped || 0) + skipped })
    if (!chosen.length) return 0
    const { count } = await transact((queue, seen, out) => {
      out.count = 0
      for (const message of chosen) {
        const row = { ...message, uid, createdAt: Date.now(), attempts: 0, nextAttempt: 0 }
        seen.get(keyOf(row)).onsuccess = event => {
          if (event.target.result) return
          queue.get(keyOf(row)).onsuccess = found => {
            const existing = found.target.result
            if (!existing) { queue.put(row); out.count++ }
            else if (existing.lane === 'history') { const { lane: _lane, ...passive } = existing; queue.put(passive) } // tin vừa tới qua socket: không bị prune() xoá như dòng lịch sử
          }
        }
      }
    })
    return count
  })
  if (added && await readStore('queue', 'count') > MAX_QUEUE) await prune()
  // Even when this event is a duplicate, the matching queue row may be a
  // durable row left behind before its earlier wake-up ran (for example when
  // the same passive message arrives through JSON.parse and the socket).
  if (C.shouldDrainQueue(added, messages.length)) sendSoon()
  if (messages.some(m => m.isGroup)) activeSoon()
}
/**
 * Tin và danh sách nhóm tới khi tab chưa báo danh sách chat ẩn mới: chỉ giữ trong bộ nhớ phiên (không ghi đĩa),
 * khi danh sách về mới xử lý. Gọi trong `locked`.
 */
const MAX_HELD = 300
// Bộ nhớ phiên của Chrome có hạn mức theo dung lượng: giữ tối đa chừng này ký tự cho mọi tab cộng lại.
const MAX_HELD_CHARS = 3 * 1024 * 1024
const hiddenReady = async (tabId, uid) => ((await chrome.storage.session.get('hiddenTabs')).hiddenTabs || {})[tabId] === uid
// Bảng bên: tab này đã có danh sách ẩn đầy đủ VÀ mọi tab của tài khoản đã ghép cũng vậy. Một tab báo danh sách
// vượt giới hạn (hay đang tải lại) thì mọi tab cùng tài khoản đều bị chặn bảng, vì danh sách cũ của tab khác có thể thiếu chat vừa ẩn.
const panelHiddenReady = async (tabId, uid, state) => await hiddenReady(tabId, uid) && uid === state.pairedUid && await hiddenKnown(state)
// Tài liệu hiện hành của từng tab (storage.session): chỉ tiến theo docOrigin, tài liệu cũ tới muộn không đưa lại.
const loadTabDocs = async () => (await chrome.storage.session.get('tabDocs')).tabDocs || {}
const docMem = new Map(), navSeq = new Map(), goneDocs = new Map(), seenDocs = new Map()
// seenOrigin: docOrigin lớn nhất nhận được từ lần tải trang gần nhất. goneOrigin: mốc chỉ tăng, docOrigin lớn nhất của mọi
// tài liệu đã rời trang; invalidateDoc ghi mốc này xuống storage để worker mới (Map rỗng) cũng từ chối sự kiện muộn của chúng.
const seenOrigin = new Map(), goneOrigin = new Map()
const rememberDoc = (map, id, docId) => {
  const docs = map.get(id) || new Set()
  docs.delete(docId); docs.add(docId)
  if (docs.size > 20) docs.delete(docs.values().next().value)
  map.set(id, docs)
}
const isCurrentDoc = async (tabId, data) => {
  if (typeof data?.docId !== 'string' || goneDocs.get(tabId)?.has(data.docId)) return false
  if (docMem.has(tabId)) return docMem.get(tabId) !== '' && docMem.get(tabId) === data.docId
  return (await loadTabDocs())[tabId]?.docId === data.docId
}
/** Gọi trong `locked`. Tài liệu mới của tab thì trạng thái "đã biết danh sách ẩn" của tab bị xoá cho tới khi tài liệu mới gửi hidden. */
const noteDoc = async (tabId, data, recvNav) => {
  const docs = await loadTabDocs()
  const { doc, changed } = C.nextTabDoc(docs[tabId], { docId: data?.docId, docOrigin: data?.docOrigin })
  if ((navSeq.get(tabId) || 0) !== recvNav || goneDocs.get(tabId)?.has(data?.docId)) return
  if (!changed) return
  docMem.set(tabId, doc.docId)
  await panelEvent(tabId, () => setOpenChat(tabId, null))
  docs[tabId] = doc
  const { hiddenTabs = {}, hiddenDocs = {} } = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs'])
  hiddenTabs[tabId] = ''
  delete hiddenDocs[tabId]
  await chrome.storage.session.set({ tabDocs: docs, hiddenTabs, hiddenDocs })
}
/**
 * Chrome báo `loading` cả khi trang chỉ đổi địa chỉ tại chỗ (history.pushState), nên `onTabUpdated` có thể đã bỏ nhầm tài liệu đang sống.
 * Tải xong mà tab chưa có tài liệu nào thì tài liệu đang trả lời là tài liệu sống: bảo nó lấy mã mới, từ đó mọi quy tắc như một trang vừa tải.
 * Không so với `goneDocs`: phần nền vừa ngủ dậy thì không biết mã cũ. Trang mới đang tới thật mà bị đổi mã thì chỉ báo lại thêm một lần.
 */
const renewLiveDoc = async tabId => {
  const seq = navSeq.get(tabId)
  const current = async () => docMem.has(tabId) ? docMem.get(tabId) : (await loadTabDocs())[tabId]?.docId
  if (await current() !== '') return
  const answer = await sendTab(tabId, { type: 'probe' })
  if (typeof answer?.docId !== 'string' || navSeq.get(tabId) !== seq || await current() !== '') return
  const after = Math.max((await loadTabDocs())[tabId]?.docOrigin || 0, goneOrigin.get(tabId) || 0)
  if (navSeq.get(tabId) !== seq) return
  const renewed = await sendTab(tabId, { type: 'renew-doc', docId: answer.docId, after })
  if (renewed?.ok) await countStats({ 'doi-ma-trang': 1 })
}
/**
 * Không chỉ dựa vào "complete": trang còn một khung con tải mãi không xong thì Chrome chỉ báo `loading`, và tab sẽ kẹt ở "chờ danh sách ẩn".
 * Chrome báo `loading` lúc trang mới đã thay trang cũ, nên một giây sau thì tài liệu trả lời thường là tài liệu đang sống. Nếu nó lại
 * đang rời đi thì cũng không sao: mã mới của nó chỉ nhỉnh hơn mốc cũ, trang tới sau vẫn thay được.
 * Thử lại vài lần vì trang có thể đang bận; phần nền ngủ giữa chừng thì `resumeLiveDocs` làm tiếp lúc thức dậy.
 */
const RENEW_WAITS = [1000, 3000, 8000, 20000]
const renewTimers = new Map() // tab → { timer, attempt }
const renewSoon = (tabId, attempt = 0) => {
  const waiting = renewTimers.get(tabId)
  if (waiting) { waiting.attempt = Math.min(waiting.attempt, attempt); return } // trang đổi địa chỉ dồn dập không được đẩy lùi mãi lần thử
  if (attempt >= RENEW_WAITS.length) return
  const entry = { attempt }
  entry.timer = setTimeout(async () => {
    const lost = async () => (docMem.has(tabId) ? docMem.get(tabId) : (await loadTabDocs())[tabId]?.docId) === ''
    let again = false
    try {
      const tab = await chrome.tabs.get(tabId)
      if (isZaloUrl(tab.url) && await lost()) { await renewLiveDoc(tabId); again = true }
    } catch { /* tab đã đóng */ }
    if (renewTimers.get(tabId) !== entry) return
    renewTimers.delete(tabId)
    if (again) renewSoon(tabId, entry.attempt + 1) // lần sau tự dừng nếu tài liệu mới đã được nhận
  }, RENEW_WAITS[attempt])
  renewTimers.set(tabId, entry)
}
const resumeLiveDocs = async () => {
  for (const [id, doc] of Object.entries(await loadTabDocs())) if (doc?.docId === '') renewSoon(Number(id))
}
const invalidateDoc = async (tabId, seq) => {
  const docs = await loadTabDocs()
  const { hiddenTabs = {}, hiddenDocs = {} } = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs'])
  if (navSeq.get(tabId) !== seq || docMem.get(tabId) !== '') return
  docs[tabId] = { docOrigin: Math.max(docs[tabId]?.docOrigin ?? 0, goneOrigin.get(tabId) || 0), docId: '' }
  hiddenTabs[tabId] = ''
  delete hiddenDocs[tabId]
  await chrome.storage.session.set({ tabDocs: docs, hiddenTabs, hiddenDocs })
}
const countOf = event => Array.isArray(event?.messages) ? event.messages.length : 0
const addLost = async count => { if (count > 0) await save({ dropped: ((await load()).dropped || 0) + count }) }
const holdEvent = async (tabId, uid, received) => {
  // Bộ giữ nằm trong chrome.storage.session: không để ảnh người gửi vào đó, chỉ giữ tin.
  const data = Array.isArray(received.messages) ? { ...received, messages: received.messages.map(noPhoto) } : received
  const { held = {} } = await chrome.storage.session.get('held')
  const previous = held[tabId]
  // Tab đổi tài khoản: lô của tài khoản cũ không bao giờ được phát lại.
  let lost = previous && previous.uid !== uid ? previous.events.reduce((sum, event) => sum + countOf(event), 0) : 0
  const events = [...(previous?.uid === uid ? previous.events : []), data]
  const others = Object.entries(held).filter(([id]) => id !== String(tabId)).reduce((sum, [, x]) => sum + JSON.stringify(x).length, 0)
  let size = events.reduce((sum, event) => sum + JSON.stringify(event).length, 0)
  // Bỏ sự kiện cũ nhất khi quá số lượng hoặc dung lượng; số tin bị bỏ được đếm.
  // Sự kiện không có tin (vd. danh sách nhóm báo lại sau khi ghép) bị bỏ trước, để không đẩy tin ra khỏi bộ giữ.
  while (events.length && (events.length > MAX_HELD || others + size > MAX_HELD_CHARS)) {
    const noMessages = events.findIndex(event => !countOf(event))
    const [old] = events.splice(noMessages >= 0 ? noMessages : 0, 1)
    size -= JSON.stringify(old).length
    lost += countOf(old)
  }
  held[tabId] = { uid, events }
  // Ghi lỗi thì bộ đệm cũ vẫn nguyên: chỉ sự kiện mới bị mất.
  try { await chrome.storage.session.set({ held }) } catch { lost = countOf(data) }
  await addLost(lost)
}
const takeHeld = async (tabId, uid) => {
  const { held = {} } = await chrome.storage.session.get('held')
  const lot = held[tabId]
  if (!lot) return { events: [], lost: 0 }
  delete held[tabId]
  await chrome.storage.session.set({ held })
  if (lot.uid === uid) return { events: lot.events, lost: 0 }
  // Tab đã sang tài khoản khác: lô của tài khoản cũ không được phát lại, chỉ đếm (sau khi dọn chat ẩn xong).
  return { events: [], lost: lot.events.reduce((sum, event) => sum + countOf(event), 0) }
}
/** Tab đóng trước khi báo danh sách chat ẩn: tin đang giữ bị bỏ (Zalo Web mở lại sẽ tải lại) và được đếm. */
const dropHeld = async tabId => {
  const { held = {} } = await chrome.storage.session.get('held')
  if (!held[tabId]) return
  const lost = held[tabId].events.reduce((sum, event) => sum + countOf(event), 0)
  delete held[tabId]
  await chrome.storage.session.set({ held })
  await addLost(lost)
}
/**
 * Gọi trong `locked`, ngay trước khi ghi gì từ sự kiện của tab: tab chưa báo danh sách chat ẩn mới (vừa mở hoặc vừa tải lại)
 * thì giữ sự kiện trong bộ nhớ phiên; tab đã đóng thì bỏ và đếm. Trả về true khi được xử lý tiếp.
 */
const gate = async (tabId, uid, data) => {
  if (!await ZaloCrmPort.accepts(uid)) return false
  if (tabId !== undefined && !await isCurrentDoc(tabId, data)) { await addLost(countOf(data)); return false } // tài liệu cũ tới muộn
  if (tabId === undefined || await hiddenReady(tabId, uid)) return true
  if (tabs.has(tabId)) await holdEvent(tabId, uid, data)
  else await addLost(countOf(data))
  return false
}
/** Gọi trong `locked`: xoá tên, mã và tin của chat ẩn khỏi danh bạ, danh sách chat, danh sách CRM đã xác nhận và hàng đợi. */
const dropHiddenLocal = async (state, hidden) => {
  const selected = (state.selectedChats || []).filter(chat => !C.isHiddenChat(hidden, chat))
  const chatDirectory = (state.chatDirectory || []).filter(chat => !C.isHiddenChat(hidden, chat))
  const serverChats = (state.serverChats || []).filter(key => !C.isHiddenChat(hidden, { isGroup: key.startsWith('group:'), threadId: key.slice(key.indexOf(':') + 1) }))
  if (selected.length !== (state.selectedChats || []).length) await applySelection(selected, { chatDirectory, serverChats })
  else if (chatDirectory.length !== (state.chatDirectory || []).length || serverChats.length !== (state.serverChats || []).length) await save({ chatDirectory, serverChats })
  const rows = (await queueRows()).filter(row => C.isHiddenChat(hidden, row))
  if (rows.length) await removeRows(rows)
  // Bằng chứng tin và khoá chỉ-từ-danh-sách cũng là mã chat: chat ẩn thì không giữ lại.
  const owner = ownerUid(state)
  for (const field of ['msgSeen', 'listOnly']) {
    const keys = (state[field] || {})[owner] || []
    const kept = keys.filter(key => !C.isHiddenChat(hidden, { isGroup: key.startsWith('group:'), threadId: key.slice(key.indexOf(':') + 1) }))
    if (kept.length !== keys.length) await save({ [field]: { ...(state[field] || {}), [owner]: kept } })
  }
  // Mã Zalo của người vừa tìm thấy: vào danh sách ẩn thì không giữ lại.
  const friendUids = await loadFriendUids()
  const friendKept = Object.entries(friendUids).filter(([, row]) => !hidden.has(row.peerUid) && !C.isHiddenGroup(hidden, row.peerUid))
  if (friendKept.length !== Object.keys(friendUids).length) await chrome.storage.session.set({ friendUids: Object.fromEntries(friendKept) })
  // Mã bạn bè cũng vậy. Danh sách đang giữ không còn là đủ: chat bỏ ẩn sau này không được hiện nhầm "Chưa kết bạn".
  const book = friendBook(state), isHidden = id => hidden.has(id) || C.isHiddenGroup(hidden, id)
  if ([...book.yes, ...book.no].some(isHidden)) await save({ ...bookPart(state.pairedUid, [...book.yes].filter(id => !isHidden(id)), [...book.no].filter(id => !isHidden(id))), ...contactPart(state, { full: false }) })
  // Mã nhóm đã hỏi tên cũng là mã chat: chat ẩn thì không giữ lại.
  const asked = Object.entries(state.groupAskedAt || {}).filter(([id]) => !hidden.has(id) && !C.isHiddenGroup(hidden, id))
  if (asked.length !== Object.keys(state.groupAskedAt || {}).length) await save({ groupAskedAt: Object.fromEntries(asked) })
  const oldGroups = state.oldChats?.groups || [], oldKept = oldGroups.filter(id => !C.isHiddenGroup(hidden, id))
  if (oldKept.length !== oldGroups.length) await save({ oldChats: { ...state.oldChats, groups: oldKept } })
  if (memberView && memberView.uid === owner && C.isHiddenGroup(hidden, memberView.groupId)) dropMembers()
  if (state.nameRun?.ids?.some(id => hidden.has(id) || C.isHiddenGroup(hidden, id))) await save({ nameRun: { ...state.nameRun, ids: state.nameRun.ids.filter(id => !hidden.has(id) && !C.isHiddenGroup(hidden, id)) } })
  await ZaloCrmPort.hidden(owner, hidden)
}
const sweepHidden = () => locked(async () => {
  const state = await load()
  const uid = ownerUid(state)
  if (!uid) return
  const hidden = await loadHidden(uid)
  if (hidden.size) await dropHiddenLocal(state, hidden)
}).catch(() => {})
/**
 * Danh sách hội thoại đọc từ IndexedDB của trang (1.6.0). Mọi điều kiện kiểm và mọi ghi nằm trong CÙNG một `locked`: đúng thế hệ ghép, đúng UID,
 * đúng tài liệu đã báo danh sách ẩn, đúng MỘT tab Zalo, không đang khôi phục. Sai điều kiện thì bỏ (đếm lý do), không giữ và không thử lại trong thế hệ đó.
 * Chỉ nối thêm chat chưa có vào cuối danh sách (không bỏ, không đổi chat có sẵn), tên tạm là mã chat; không ghi queue, không tạo tin.
 */
const onConversations = async (uid, data, tabId) => {
  let apply = false
  await locked(async () => {
    if (!await ZaloCrmPort.accepts(uid)) return
    const state = await load()
    const skip = field => { noteList(field); return null }
    if (!state.deviceToken || uid !== state.pairedUid || data.ownerUid !== uid || !Number.isSafeInteger(data.replayGen) || data.replayGen !== state.pairGen) return skip('boQuaSaiTheHe')
    if (state.pairRestore || state.pairSettled === false) return skip('boQuaDangKhoiPhuc')
    const { hiddenTabs = {}, hiddenDocs = {} } = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs'])
    if (hiddenTabs[tabId] !== uid) return skip('boQuaChuaBietAn')
    if (!await isCurrentDoc(tabId, data) || hiddenDocs[tabId]?.uid !== uid || typeof data.docId !== 'string' || hiddenDocs[tabId]?.docId !== data.docId) return skip('boQuaSaiTaiLieu')
    const found = await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])
    if (found.length !== 1 || found[0].id !== tabId) return skip('boQuaNhieuTab')
    // Kiểm lại từng chat ở đây, không tin hook: cùng quy tắc với core.conversationChats.
    const parsed = C.conversationChats((Array.isArray(data.chats) ? data.chats : []).slice(0, C.CONVERSATION_MAX).map(chat => ({ userId: chat?.threadId, isGroup: chat?.isGroup })))
    const hidden = await loadHidden(uid)
    const visible = parsed.chats.filter(chat => !C.isHiddenChat(hidden, chat))
    const names = new Map((state.chatDirectory || []).map(chat => [C.chatKey(chat), chat.name]))
    const { chats, added } = C.fillChats(state.selectedChats || [], visible, MAX_CHATS, names, UNNAMED_GROUP)
    const count = value => Number.isSafeInteger(value) && value >= 0 ? value : 0
    noteSync(d => ({ ...d, dsHoiThoai: { ...(d.dsHoiThoai || {}), khopKho: data.matched === true, soDoc: count(data.read), soHopLe: parsed.chats.length, soAn: parsed.chats.length - visible.length, soMoi: added.length, soBoHong: parsed.bad + count(data.bad) } }))
    if (!added.length) return
    const only = pushKeys((state.listOnly || {})[uid], added.map(C.chatKey), MAX_LIST_ONLY)
    await applySelection(chats, { listOnly: { ...(state.listOnly || {}), [uid]: only } })
    apply = true
  })
  if (apply) { await pushSelection(); drain() }
}
/** `replay`: sự kiện giữ lại được phát lại; tab có thể đã đóng nên không ghi lại tab. `gate` vẫn xét lại từng sự kiện. */
const onPageEvent = async (uid, data, tabId, replay = false, eventVersion = tabVersions.get(tabId) || 0, hiddenEventRevision = 0, recvNav = navSeq.get(tabId) || 0) => {
  if (!data || typeof data !== 'object') return
  const text = (value, max) => typeof value === 'string' ? value.slice(0, max) : ''
  if (tabId !== undefined && !replay) {
    // Mỗi sự kiện mang docId và docOrigin của tài liệu gửi nó. Tài liệu cũ tới muộn thì bỏ; tài liệu mới hơn thì thay và tab về trạng thái chưa biết danh sách ẩn.
    await locked(() => noteDoc(tabId, data, recvNav))
    if (!await isCurrentDoc(tabId, data)) return docMem.get(tabId) === '' ? 'gone' : undefined // chưa có tài liệu nào thay: cầu nối thử lại, có thể nó sắp được cấp mã mới
  }
  if (tabId !== undefined && !replay && data.kind !== 'open-chat' && (uid || data.kind === 'page-start')) {
    await ensureTabs()
    const currentTab = await chrome.tabs.get(tabId).catch(() => null)
    if (C.tabEventIsCurrent(eventVersion, tabVersions.get(tabId) || 0, !!currentTab)) {
      tabs.set(tabId, uid || '')
      silentTabs.delete(tabId)
      if (data.kind === 'page-start') {
        reportedAccounts.delete(tabId)
        await locked(() => setHiddenTab(tabId, ''))
      } else if (data.kind === 'account' && uid) {
        const previousUid = reportedAccounts.get(tabId) || ''
        reportedAccounts.set(tabId, uid)
        if (C.accountChanged(previousUid, uid)) await locked(() => setHiddenTab(tabId, ''))
      }
    }
  }
  if (['page-start', 'page-blocked'].includes(data.kind) && tabId !== undefined && !replay) await locked(() => setPageBlocked(tabId, data.kind === 'page-blocked'))
  if (data.kind === 'messages' && uid) await onMessages(uid, await receivedPhotos(data), tabId)
  if (data.kind === 'conversations' && uid && tabId !== undefined && !replay) await onConversations(uid, data, tabId)
  if (data.kind === 'packet') await countStats({ [`lenh_${Number(data.command) || 0}`]: 1 })
  if (data.kind === 'session-key-seen' && data.value === true) await chrome.storage.session.set({ thayKhoaPhien: true }) // chỉ true/false, không bao giờ là nội dung khoá
  if (data.kind === 'decode-error') {
    await countStats({ [`loi-giai-ma_${Number(data.command) || 0}_${text(data.error, 40).replace(/[^a-z0-9-]/gi, '') || 'loi'}`]: 1 })
  }
  if (data.kind === 'account' && uid) {
    await locked(async () => {
      const state = await load()
      const name = text(data.name, 200).trim() || (state.observed?.uid === uid ? state.observed.name : '') || 'Tài khoản Zalo'
      const other = state.observed && state.observed.uid !== uid
      if (state.deviceToken && state.pairedUid !== uid) await clearFriendUids()
      await save({
        observed: { uid, name, fromLogin: !!data.fromLogin },
        ...(state.deviceToken && state.pairedUid === uid && name !== 'Tài khoản Zalo' ? { pairedName: name } : {}),
        // Chat của tài khoản này không được hiện cho tài khoản khác.
        ...(other && !state.deviceToken ? { chatDirectory: [] } : {}),
      })
    })
    if (!replay) await ZaloCrmPort.account(uid, deps)
    if (tabId !== undefined && !replay) {
      await dropListOfOtherAccount(uid)
      if ((await load()).peopleShare) pushShare(tabId).catch(() => {}) // tài liệu mới hay vừa đổi tài khoản: trang không còn lựa chọn
    }
    drain()
  }
  if (data.kind === 'groups' && Array.isArray(data.groups)) {
    let renamed = false
    await locked(async () => {
      if (!uid || !await gate(tabId, uid, data)) return
      const [state, hidden] = [await load(), await loadHidden(uid)]
      if (state.deviceToken && uid !== state.pairedUid) return
      const learned = learnNames(state, data.groups.filter(g => text(g?.id, 200) && text(g?.name, 200) && !hidden.has(g.id) && !C.isHiddenGroup(hidden, g.id))
        .map(g => ({ threadId: g.id, isGroup: true, name: g.name })))
      await save(learned)
      renamed = !!learned.selectedChats
    })
    if (renamed) drain() // tên thật vừa thay tên tạm: CRM cần nhận lại danh sách chat
  }
  // Tên trên màn hình chỉ điền cho chat đã có trong danh sách mà chưa có tên; tên lấy từ tin hoặc từ nhóm thì giữ nguyên.
  // Ảnh thì lấy ảnh đang hiện, vì chỉ có nguồn này; dòng không có ảnh không xoá ảnh cũ.
  // Chưa đủ điều kiện thì bỏ, không giữ lại: trang gửi lại mỗi phút.
  if (data.kind === 'friend-flags' && uid && tabId !== undefined && !replay && data.ownerUid === uid && Array.isArray(data.flags)) {
    const changed = await locked(async () => {
      if (!await isCurrentDoc(tabId, data) || !await hiddenReady(tabId, uid) || !await ZaloCrmPort.accepts(uid)) return false
      const [state, hidden] = [await load(), await loadHidden(uid)]
      if (!state.deviceToken || uid !== state.pairedUid || state.pairRestore) return false
      return learnFriends(state, data.flags.slice(0, C.FRIEND_MAX).filter(row => typeof row?.friend === 'boolean' && typeof row.id === 'string' && !hidden.has(row.id) && !C.isHiddenGroup(hidden, row.id)))
    })
    if (changed) announceFriends().catch(() => {})
  }
  if (data.kind === 'names' && uid && tabId !== undefined && !replay && data.ownerUid === uid && Array.isArray(data.names)) {
    let filled = false
    await locked(async () => {
      if (!await isCurrentDoc(tabId, data) || !await hiddenReady(tabId, uid) || !await ZaloCrmPort.accepts(uid)) return
      const [state, hidden] = [await load(), await loadHidden(uid)]
      if (!state.deviceToken || uid !== state.pairedUid || state.pairRestore) return
      const names = new Map(), photos = new Map()
      for (const row of data.names.slice(0, 300)) {
        if (!text(row?.threadId, 200)) continue
        const name = C.screenName(text(row.name, 200), row), photo = C.chatAvatar(row.avatar, !!row.isGroup)
        for (const key of C.chatKeyForms({ threadId: row.threadId, isGroup: !!row.isGroup })) { if (name) names.set(key, name); if (photo) photos.set(key, photo) }
      }
      // Đang mở nhiều tab Zalo thì lượt lưu danh sách có thể bị hoãn và giữ tin lại phía sau: để ảnh cho lần trang gửi lại.
      if (photos.size && !await singleZaloTab(state)) photos.clear()
      const rows = (state.selectedChats || []).filter(chat => !C.isHiddenChat(hidden, chat) && (!chat.name || chat.name === chat.threadId || chat.name.startsWith(UNNAMED_GROUP)) && names.has(C.chatKey(chat)))
        .map(({ threadId, isGroup }) => ({ threadId, isGroup, name: names.get(C.chatKey({ threadId, isGroup })) }))
      const learned = rows.length ? learnNames(state, rows) : {}
      let changed = 0
      const selectedChats = (learned.selectedChats || state.selectedChats || []).map(chat => {
        const photo = C.isHiddenChat(hidden, chat) ? null : photos.get(C.chatKey(chat))
        if (!C.newerAvatar(chat.avatar, photo)) return chat
        changed += 1
        return { ...chat, avatar: photo }
      })
      // Tên máy chủ hoặc lý do của ảnh bị bỏ (không có đường dẫn) vào số đếm của báo cáo, để biết cần nhận thêm máy chủ nào.
      const old = Object.keys(state.stats || {}).filter(key => key.startsWith('anh-bo_'))
      const dropped = [...new Set((Array.isArray(data.anhBo) ? data.anhBo.slice(0, 8) : []).map(host => C.avatarHost(`https://${text(host, 80)}/`)).filter(Boolean))]
        .map(host => `anh-bo_${host}`).filter(key => !old.includes(key)).slice(0, Math.max(0, 8 - old.length))
      if (!rows.length && !changed && !dropped.length) return
      await save({ ...learned, ...(changed ? { selectedChats, selectionPending: true, selectionRevision: (state.selectionRevision || 0) + 1 } : {}),
        stats: bump(state.stats, { ...(rows.length ? { 'ten-man-hinh': rows.length } : {}), ...(changed ? { 'anh-man-hinh': changed } : {}), ...Object.fromEntries(dropped.map(key => [key, 1])) }) })
      filled = !!rows.length || !!changed
    })
    if (filled) drain()
  }
  // Hồ sơ chính chủ: chỉ từ tài liệu hiện hành, đúng UID đang ghép. Lỗi ở đây không được chặn tin, danh sách ẩn hay ghép nối.
  if (data.kind === 'profile' && uid && tabId !== undefined && !replay && data.ownerUid === uid) {
    try { if (await noteProfile(uid, data)) sendProfile() } catch { /* bỏ qua hồ sơ, không ảnh hưởng phần khác */ }
  }
  // Chỉ nhận danh sách ẩn của tài liệu hiện hành và đúng UID đang ghép (chưa ghép thì UID đang quan sát); thiếu ownerUid thì bỏ.
  if (data.kind === 'hidden' && uid && tabId !== undefined && Array.isArray(data.ids) && data.ownerUid === uid) {
    const revision = hiddenEventRevision
    const nhanLuc = Date.now()
    const incomplete = data.ids.length > MAX_HIDDEN_IDS
    const received = data.ids.filter(id => typeof id === 'string' && id).slice(0, MAX_HIDDEN_IDS)
    let held = []
    let heldLost = 0
    let forgetSeq = 0
    let accepted = false
    await locked(async () => {
      const pre = await load()
      if (uid !== ownerUid(pre) || !await isCurrentDoc(tabId, data)) return
      accepted = true
      const { hiddenIds = {}, hiddenTabs = {}, hiddenDocs = {}, hiddenIncomplete = {} } = await chrome.storage.session.get(['hiddenIds', 'hiddenTabs', 'hiddenDocs', 'hiddenIncomplete'])
      // Còn tab Zalo khác có thể của tài khoản này (cùng UID, đã báo cho UID này, hoặc đang tải lại nên chưa rõ UID):
      // không biết danh sách nào mới hơn nên coi mọi chat trong cả hai là ẩn. Chỉ khi đây là tab duy nhất mới thay hẳn.
      const alsoReported = [...tabs].some(([id, owner]) => id !== tabId && (hiddenTabs[id] === uid || owner === uid || !owner))
      const ids = alsoReported ? [...new Set([...received, ...(hiddenIds[uid] || [])])] : received
      if (hiddenRevision.get(uid) === revision) hiddenLatest.set(uid, new Set(ids))
      // Một lần ghi: danh sách chat ẩn mới và tab về trạng thái chờ. Phần nền dừng ở đâu sau đó thì tin của tab này
      // vẫn bị giữ, còn chỗ dọn dở được `sweepHidden` làm lại khi phần nền thức dậy.
      const { [tabId]: _closed, ...docsKept } = hiddenDocs
      const gates = { ...hiddenTabs, [tabId]: '' }
      // Danh sách vượt giới hạn: danh sách cũ của mọi tab khác cùng UID có thể thiếu chat vừa ẩn, nên đóng gate của tất cả
      // và ghi dấu theo UID (storage.session, còn qua đóng tab và phần nền khởi động lại). Gate của UID chỉ mở lại khi có
      // danh sách đủ từ chính tài liệu đã báo vượt giới hạn, hoặc từ tài liệu mới (chưa có lúc ghi dấu và bắt đầu tải sau lúc đó).
      const flag = hiddenIncomplete[uid]
      // Tài liệu đã có lúc ghi dấu (flag.docs) luôn là cũ, không dựa vào đồng hồ (đồng hồ hệ thống có thể bị chỉnh lùi).
      // Chỉ tài liệu chưa từng thấy lúc đó mới so docOrigin với lúc ghi dấu.
      const stillIncomplete = incomplete || (!!flag && data.docId !== flag.docId &&
        ((flag.docs || []).includes(data.docId) || !(Number(data.docOrigin) > flag.at)))
      if (incomplete) {
        // Mọi tài liệu hiện hành, không cắt bớt (tabDocs chỉ giữ tài liệu của tab đang mở; tài liệu đã đóng không gửi được sự kiện nữa).
        const docs = [...new Set(Object.values(await loadTabDocs()).map(doc => doc?.docId).filter(id => typeof id === 'string'))]
        hiddenIncomplete[uid] = { docId: data.docId, at: Date.now(), docs }
        for (const [id, gate] of Object.entries(gates)) if (gate === uid) { gates[id] = ''; delete docsKept[id] }
      } else if (!stillIncomplete) delete hiddenIncomplete[uid]
      await ZaloCrmPort.hiding(uid)
      await chrome.storage.session.set({ hiddenIds: { ...hiddenIds, [uid]: ids }, hiddenTabs: gates, hiddenDocs: docsKept, hiddenIncomplete })
      if (incomplete) for (const id of Object.keys(hiddenTabs)) if (hiddenTabs[id] === uid && Number(id) !== tabId) chrome.runtime.sendMessage({ type: 'panel-changed', tabId: Number(id), seq: tabSeq.get(Number(id)) || 0 }).catch(() => {})
      const state = await load()
      if (!(state.deviceToken && uid !== state.pairedUid)) await dropHiddenLocal(state, new Set(ids)) // danh sách của tài khoản khác thì không đụng dữ liệu
      if (stillIncomplete) return // danh sách vượt giới hạn (ở tab này hoặc tab khác cùng UID): không mở gate cho tới khi nhận danh sách đủ mới hơn
      await setHiddenTab(tabId, uid, data.docId) // mở gate và ghi tài liệu đã báo danh sách ẩn (cho lệnh phát lại tin)
      // Công cụ đo: từ lúc trang bắt đầu tải (docOrigin) tới lúc nhận danh sách ẩn, và (1.5.3) tách theo lúc hook nạp / lúc thấy đăng nhập.
      // `nhanLuc` chụp trước khoá. Chỉ mẫu ĐẦU TIÊN được nhận cho mỗi cặp (tài liệu, UID); phát lại từ announce() không ghi thêm.
      const sample = C.hiddenWaitSample({ docId: data.docId, uid, docOrigin: data.docOrigin, hookMs: data.hookMs, dangNhapMs: data.dangNhapMs, nhanLuc })
      if (sample) noteSync(d => {
        if ((d.anDa || []).includes(sample.key)) return null
        return { ...d, anDa: [...(d.anDa || []), sample.key].slice(-10), an: C.pushRecent(d.an, sample.waited, 5),
          anSauHook: C.pushRecent(d.anSauHook, sample.sauHook, 5), anSauDangNhap: C.pushRecent(d.anSauDangNhap, sample.sauDangNhap, 5) }
      })
      // Khôi phục lựa chọn đã chờ danh sách ẩn: áp trong cùng lần giữ khoá, trước khi giải phóng tin đang giữ.
      await applyPairRestore(new Set(ids))
      forgetSeq = forgotten.get(uid) || 0
      ;({ events: held, lost: heldLost } = await takeHeld(tabId, uid).catch(() => ({ events: [], lost: 0 })))
    })
    if (accepted) {
      if (heldLost) await locked(() => addLost(heldLost))
      for (const event of held) {
        if ((forgotten.get(uid) || 0) !== forgetSeq) break // tài khoản vừa bị xoá: phần còn lại của lô không được phát
        await onPageEvent(uid, event, tabId, true)
      }
      hiddenSettled()
      replayMessages().catch(() => {}) // tab này vừa biết danh sách ẩn: nếu còn trong hạn sau ghép thì phát lại tin cho nó
      await pushSelection()
      drain()
      activeSoon()
    }
  }
  announce()
}

// ── Gửi về CRM ──────────────────────────────────────────────────────────────
const scheduleRetry = at => {
  clearTimeout(retryTimer)
  const wait = Math.max(500, at - Date.now())
  retryTimer = setTimeout(drain, wait) // nhanh khi phần nền còn thức; báo thức bên dưới lo lúc nó đã ngủ
  chrome.alarms.create('retry', { when: Date.now() + Math.max(30000, wait) }).catch(() => {})
}
const canSend = state => state.deviceToken && !state.blocked && [...tabs.values()].includes(state.pairedUid)
const retryQueuedWhenReady = async state => {
  const count = await readStore('queue', 'count').catch(() => 0)
  if (C.shouldRetryQueue(count, !!state.deviceToken)) scheduleRetry(Date.now() + 30000)
}
const sendQueue = async () => {
  await ensureTabs()
  let limit = MAX_BATCH
  for (;;) {
    const state = await load()
    if (!canSend(state) || !await hiddenKnown(state)) { await retryQueuedWhenReady(state); return } // còn tin thì báo thức thử lại nếu cổng tạm thời chưa sẵn sàng
    if ((state.retryAt || 0) > Date.now()) return scheduleRetry(state.retryAt)
    // Máy chủ chưa biết lựa chọn mới thì sẽ từ chối tin của chat vừa chọn: đồng bộ lựa chọn trước.
    if (!await pushSelection()) return pushDeferred ? scheduleRetry(Date.now() + 30000) : backOff(0) // hoãn vì nhiều tab: không tính là lỗi CRM
    const wanted = await locked(async () => {
      const [now, hidden] = [await load(), await loadHidden(state.pairedUid)]
      if (!sameLink(now, state) || !await hiddenKnown(now)) return null
      const rows = await queueRows()
      const kept = new Set(C.filterSelected(rows, new Set((now.selectedChats || []).map(C.chatKey)), hidden).filter(row => row.uid === state.pairedUid))
      await removeRows(rows.filter(row => !kept.has(row)))
      // Chỉ gửi tin của chat CRM đã xác nhận trong danh sách; chat còn lại đợi lượt lưu danh sách sau.
      const ready = sendableKeys(now)
      // Tin thu hồi chờ tin gốc còn trong queue (cùng UID, không lọc theo nextAttempt): dòng bị giữ, loại khỏi mọi bước sau.
      const held = C.heldRecalls([...kept])
      const sendable = new Set([...kept].filter(row => ready.has(C.chatKey(row)) && !held.has(row)))
      if (sendable.size + held.size < kept.size && !now.selectionPending) await markPending()
      const originals = new Set([...held].map(row => row.messageId))
      const holdUntil = [...kept].filter(row => row.type !== 'recall' && originals.has(row.messageId)).map(row => row.nextAttempt)
      return { sendable, waiting: sendable.size + held.size < kept.size, held: held.size, holdUntil }
    })
    if (!wanted) return
    if (wanted.waiting && !wanted.sendable.size) return scheduleRetry(Date.now() + 2000)
    // Ảnh người gửi được xét TRƯỚC khi chia lô: ảnh không được làm một tin vượt giới hạn rồi bị tính là tin bỏ.
    const { out: photoVersion } = await withShare((version, now) => sameLink(now, state) ? version : null)
    const due = [...wanted.sendable].filter(row => row.nextAttempt <= Date.now()).map(row => C.fitPhoto(row, photoVersion, MAX_REQUEST))
    if (!due.length) {
      const times = [...[...wanted.sendable].map(row => row.nextAttempt), ...(wanted.held ? wanted.holdUntil : [])]
      if (times.length) scheduleRetry(Math.min(...times))
      return
    }
    // CRM lỗi liên tiếp thì gửi từng tin, để một tin hỏng không chặn mãi các tin khác.
    const isolate = (state.failures || 0) >= 3
    const [batch] = C.makeBatches(due, isolate ? 1 : limit, MAX_REQUEST)
    if (!batch) { await finishRows(due); await addDropped(due.length); continue } // một tin quá lớn so với giới hạn của CRM
    // Xét lại ngay trước khi gửi: chat có thể vừa bị bỏ chọn hoặc vừa thành chat ẩn trong lúc chuẩn bị lô.
    const stillAllowed = await locked(async () => {
      const now = await load()
      if (!sameLink(now, state) || !await hiddenKnown(now)) return null
      return C.filterSelected(batch, sendableKeys(now), await loadHidden(now.pairedUid)).length === batch.length
    })
    if (stillAllowed === null) return
    if (!stillAllowed) continue
    // Kiểm lại phiên bản ngay lúc gửi: lựa chọn có thể vừa đổi trong lúc chuẩn bị lô.
    const { out: posted } = await withShare((version, now) => callCrm(state, 'POST', 'messages', {
      zaloUserId: state.pairedUid, messages: batch.map(row => C.pickMessage(C.fitPhoto(row, sameLink(now, state) ? version : null, MAX_REQUEST))),
    }))
    const { status, data, retryAfter } = await posted
    if (!await acceptResponse(state, status)) return
    const kind = C.classifyHttp(status)
    if (kind === 'split') {
      if (batch.length > 1) limit = Math.floor(batch.length / 2)
      else { await finishRows(batch); await addDropped(1); limit = MAX_BATCH }
      continue
    }
    if (kind === 'retry' || !Array.isArray(data)) {
      if (isolate && status !== 0 && status !== 429) await postpone(batch, 60000) // nhường cho tin khác thử trước
      return backOff(retryAfter)
    }
    // Kết quả ghép theo cặp (messageId, type) và phải khớp số lượng; không khớp thì cả lô là lỗi tạm.
    const results = C.matchSendResults(batch, data)
    if (!results) {
      if (isolate && status !== 0 && status !== 429) await postpone(batch, 60000)
      return backOff(retryAfter)
    }
    const rowKey = row => `${row.messageId}|${row.type}`
    // CRM không có chat trong danh sách (ví dụ máy khác cùng tài khoản vừa lưu danh sách của nó): lưu lại danh sách rồi thử lại vài lần.
    const refused = batch.filter(row => results.get(rowKey(row)) === 'not-selected')
    const giveUp = refused.filter(row => row.attempts >= 4)
    const done = new Set([...batch.filter(row => ['accepted', 'duplicate', 'invalid'].includes(results.get(rowKey(row)))).map(rowKey), ...giveUp.map(rowKey)])
    if (refused.length > giveUp.length) await locked(markPending)
    const invalid = batch.filter(row => results.get(rowKey(row)) === 'invalid').length + giveUp.length
    const accepted = batch.filter(row => results.get(rowKey(row)) === 'accepted')
    if (accepted.length) {
      const at = Date.now()
      // Trễ tin mới: từ lúc tin vào hàng đợi tới lúc CRM nhận, và từ giờ gửi trên Zalo (chỉ tin trong 10 phút) tới lúc CRM nhận. Bỏ dòng lịch sử nhóm.
      const passive = accepted.filter(row => row.lane !== 'history')
      noteSync(d => {
        let next = d.ghepLuc && !d.tinDau ? { ...d, tinDau: at } : { ...d }
        for (const row of passive) {
          next.treGui = C.pushRecent(next.treGui, at - row.createdAt, 30)
          if (at - row.sentAt >= 0 && at - row.sentAt < 600000) next.treZalo = C.pushRecent(next.treZalo, at - row.sentAt, 30)
        }
        return next
      })
    }
    await finishRows(batch.filter(row => done.has(rowKey(row))))
    await postpone(batch.filter(row => !done.has(rowKey(row))), 5000)
    await locked(async () => {
      const now = await load()
      await save({ failures: 0, retryAt: 0, lastSentAt: Date.now(), dropped: (now.dropped || 0) + invalid })
    })
    limit = Math.min(MAX_BATCH, limit * 2)
    announce()
    activeSoon() // dòng lịch sử vừa gửi xong thì nhóm kế được phép mở lượt (không đợi nhịp một phút)
  }
}
// Lấy dòng hiện hành trong DB và chỉ đổi attempts, nextAttempt: lane đã được nâng thành thụ động trong lúc chờ POST không bị trả về 'history'.
const postpone = (rows, least) => rows.length ? transact(queue => {
  for (const row of rows) {
    queue.get(keyOf(row)).onsuccess = event => { // đã bị bỏ chọn trong lúc chờ thì không ghi lại
      const current = event.target.result
      if (current) queue.put({ ...current, attempts: (current.attempts || 0) + 1, nextAttempt: Date.now() + Math.max(least, C.retryDelay(current.attempts || 0)) })
    }
  }
}) : null
const backOff = async retryAfter => {
  const retryAt = await locked(async () => {
    const failures = ((await load()).failures || 0) + 1
    const at = Date.now() + C.retryDelay(failures, retryAfter)
    await save({ failures, retryAt: at })
    return at
  })
  scheduleRetry(retryAt)
}
// Đợi một nhịp để gom các tin tới cùng lúc vào một lô.
let soonTimer = null
const sendSoon = () => { soonTimer ??= setTimeout(() => { soonTimer = null; drain() }, 400) }
let sending = null
let sendAgain = false
const drain = () => {
  if (sending) { sendAgain = true; return sending }
  sending = sendQueue().catch(async () => {
    // Lỗi bất ngờ trong drain không được làm một dòng đã ghi bền nằm yên mãi.
    await retryQueuedWhenReady(await load().catch(() => ({})))
  }).finally(() => {
    sending = null
    announce()
    if (sendAgain) { sendAgain = false; drain() }
  })
  return sending
}

// ── Ghép nối, nhịp sống ─────────────────────────────────────────────────────
/**
 * Đổi token ghép một lần (trang CRM xin qua cổng) cùng verifier lấy mã thiết bị (mục A3). `origin` luôn là `sender.origin`
 * của cổng đã kiểm, không lấy từ nội dung tin. Trả { ok, status, errorCode }; mã thiết bị không bao giờ rời phần nền.
 */
const pair = async ({ origin, pairToken, verifier, confirmNew, expectUid }) => {
  if (!knownOrigin(origin)) return { ok: false, status: 0, errorCode: 'bad-origin' }
  const { observed, deviceToken } = await load()
  if (deviceToken) return { ok: false, status: 0, errorCode: 'already-paired' }
  if (!observed?.uid) return { ok: false, status: 0, errorCode: 'account-unknown' }
  if (expectUid !== undefined && expectUid !== observed.uid) return { ok: false, status: 0, errorCode: 'account-changed' }
  const { status, data, errorCode } = await callCrm({ crmOrigin: origin }, 'POST', 'pair', {
    pairToken, verifier, zaloUserId: observed.uid, displayName: observed.name, deviceName: 'Tiện ích Zalo trên Chrome',
    ...(confirmNew ? { confirmNewAccount: true } : {}),
  }, C.CONNECT_LIMITS.crmCallMs)
  if (status < 200 || status >= 300 || !data?.deviceToken) return { ok: false, status: status >= 200 && status < 300 ? 502 : status, errorCode }
  const link = await makeLink(origin, observed.uid, data.deviceToken)
  const epoch = typeof data.historyEpoch === 'string' && /^[0-9a-f-]{36}$/i.test(data.historyEpoch) ? data.historyEpoch : null
  let myGen = null // thế hệ của lần ghép này (để chỉ settle đúng lần này)
  await locked(async () => {
    await transact((queue, seen) => { queue.clear(); seen.clear() })
    await clearFriendUids()
    const old = await load()
    // Bằng chứng 1.3 chỉ dùng cho liên kết ghép đầu tiên trên cùng UID với tài khoản cũ.
    const legacy = old.legacyPending?.uid === observed.uid ? old.legacyPending : null
    // CRM đã "Xoá toàn bộ" tài khoản này từ lần ghép trước: tin cũ không còn ở CRM, nên bộ đếm lịch sử của riêng UID này về đầu.
    const wiped = epoch !== null && (old.historyEpochs || {})[observed.uid] !== epoch
    if (wiped) await clearHistory(observed.uid)
    const setup = { ...(old.setup || {}) }
    if (wiped) delete setup[observed.uid]
    else if (setup[observed.uid]) setup[observed.uid] = { ...setup[observed.uid], syncedAt: 0 } // thanh "Đồng bộ chat" tính lại, không khoá lại màn
    // Thế hệ ghép tăng đơn điệu qua mọi lần ngắt (lastPairGen nằm trong danh sách giữ lại); pairedAt chỉ để tính hạn 2 phút phát lại tin.
    const pairGen = (Number.isSafeInteger(old.lastPairGen) ? old.lastPairGen : 0) + 1
    myGen = pairGen
    endedToken = '' // ghép mới: CRM có thể cấp lại đúng mã cũ
    await save({
      restoreGen: 0, restoreMismatch: 0, restoreFailedAt: 0, restoreTryAt: 0,
      pairGen, lastPairGen: pairGen, pairedAt: Date.now(), pairSettled: false, // pairSettled: chưa quyết định xong pairRestore; replayMessages chờ
      crmOrigin: origin, deviceToken: data.deviceToken, pairedUid: observed.uid, pairedName: observed.name, needsPair: false, blocked: false,
      netError: '', selectedChats: [], serverChats: [], selectionPending: false, failures: 0, retryAt: 0, lastSentAt: null, dropped: 0, pairRestore: null,
      handoffRetryAt: 0, friendRetryAt: 0, profilePending: null, profileRetryAt: 0, profileFailures: 0, profileUnsupported: null,
      handoffs: { [link]: { hadLegacy: !!legacy?.hadLegacy, haltReason: legacy?.haltReason ?? null, done: false } },
      activeHalt: legacy?.haltReason ? { link, reason: legacy.haltReason, haltSeq: null } : null,
      ...(legacy ? { legacyPending: null } : {}),
      setup, ...(wiped ? { historyEpochs: { ...(old.historyEpochs || {}), [observed.uid]: epoch } } : {}),
      history: !wiped && old.history?.uid === observed.uid ? old.history : { ...IDLE_HISTORY, uid: observed.uid, eligibleAt: Date.now() + 120000 },
    })
  })
  try {
    await restoreFromCrm(myGen, true)
  } finally {
    // Đã quyết định xong pairRestore (đặt, áp, không có dữ liệu hoặc lỗi): mở cho phát lại tin, chỉ khi vẫn là lần ghép này.
    await locked(async () => { const now = await load(); if (now.deviceToken && now.pairGen === myGen && now.pairSettled === false) await save({ pairSettled: true }) }).catch(() => {})
    replayMessages().catch(() => {})
  }
  noteSync(d => ({ ghepLuc: Date.now(), ...(d.dsHoiThoai ? { dsHoiThoai: d.dsHoiThoai } : {}) }))
  await pushSelection()
  await learnActiveState()
  // Đồng bộ ban đầu: trang phát lại tin đã thấy trước lúc ghép (chỉ của tài khoản đang mở); tin đi lại đường cũ nên chat ẩn vẫn bị lọc.
  replayTabs() // như trước 1.5.1: hook báo lại tài khoản, danh sách ẩn, hồ sơ (lệnh không có tin, không mang docId)
  replayMessages().catch(() => {})
  for (const delay of REPLAY_RETRIES_MS) setTimeout(() => { replayMessages().catch(() => {}) }, delay)
  activeSoon()
  announce()
  return { ok: true, status }
}
const restoreComparison = (state, chats, hidden, gen, patch = {}) => {
  const keys = new Set((state.selectedChats || []).map(C.chatKey))
  const missing = chats.some(chat => !C.isHiddenChat(hidden, chat) && !keys.has(C.chatKey(chat)))
  return { ...patch, ...(missing ? { restoreMismatch: gen } : { restoreGen: gen }), restoreFailedAt: 0 }
}
const restoreFromCrm = async (gen, pairing = false) => {
  const state = await locked(async () => {
    const current = await load()
    if (!current.deviceToken || current.pairGen !== gen) return null
    await save({ restoreTryAt: Date.now() })
    return current
  })
  if (!state) return 'stale'
  const chats = await callCrm(state, 'GET', 'chats')
  let reauth = false
  const result = await locked(async () => {
    const now = await load()
    if (!now.deviceToken || now.pairGen !== gen || !sameLink(now, state)) return 'stale'
    const response = await applyResponseState(now, state, chats.status)
    if (response.reauth) { reauth = true; return 'stale' }
    if (!response.ok || chats.status < 200 || chats.status >= 300 || !Array.isArray(chats.data)) {
      await save({ restoreFailedAt: Date.now() }); return 'failed'
    }
    const all = chats.data.map(chat => ({ threadId: String(chat.threadId), isGroup: !!chat.isGroup, name: String(chat.name || '') }))
    if (!await hiddenKnown(now)) {
      if (pairing && all.length) await save({ pairRestore: { link: await linkOf(now), revision: state.selectionRevision || 0, chats: all } })
      return 'deferred'
    }
    const hidden = await loadHidden(now.pairedUid)
    if (!(now.selectedChats || []).length && !now.selectionPending && (now.selectionRevision || 0) === (state.selectionRevision || 0)) {
      await applyChatsRestore(now, all, hidden, { restoreGen: gen, restoreFailedAt: 0 }); return 'ok'
    }
    const patch = restoreComparison(now, all, hidden, gen)
    await save(patch)
    return patch.restoreMismatch === gen ? 'mismatch' : 'ok'
  })
  if (reauth) { const current = await load(); if (!current.deviceToken) { await clearPanelAuth(); await clearPanelChats() } }
  announce()
  return result
}
const applyChatsRestore = async (now, all, hidden, patch = {}) => {
  const allowed = all.filter(chat => !C.isHiddenChat(hidden, chat))
  if (allowed.length === all.length) await save({ ...patch, selectedChats: all, serverChats: all.map(C.chatKey) })
  else await applySelection(allowed, patch)
}
const applyPairRestore = async hidden => {
  const state = await load()
  const restore = state.pairRestore
  if (!restore) return
  if (!state.deviceToken || restore.link !== await linkOf(state)) return save({ pairRestore: null })
  if (!state.selectionPending && (state.selectionRevision || 0) === restore.revision) return applyChatsRestore(state, restore.chats, hidden, { pairRestore: null, restoreGen: state.pairGen, restoreFailedAt: 0 })
  await save(restoreComparison(state, restore.chats, hidden, state.pairGen, { pairRestore: null }))
}
let restoreBusy = false
const ensureRestore = async () => {
  const state = await load()
  if (!state.deviceToken || (state.restoreGen != null && state.restoreGen === state.pairGen) || (state.restoreMismatch != null && state.restoreMismatch === state.pairGen) || state.pairRestore || state.pairSettled === false || Date.now() - (state.restoreTryAt || 0) < 60000 || restoreBusy) return
  restoreBusy = true
  try { await restoreFromCrm(state.pairGen) } finally { restoreBusy = false }
}
/** Gửi lệnh `replay` (không tin) tới tài liệu chính của mọi tab Zalo: hook phát lại account rồi hidden. */
const replayTabs = async () => {
  try {
    await ensureTabs()
    const uid = (await load()).observed?.uid || ''
    for (const tab of await chrome.tabs.query({ url: ZALO_URLS })) if (ZaloCrmPort.replays(tabs.get(tab.id) || '', uid)) chrome.tabs.sendMessage(tab.id, { type: 'replay' }, { frameId: 0 }).catch(() => {})
  } catch { /* không có tab */ }
}
// Phát lại tin sau khi ghép, không có trạng thái riêng: mỗi lần chỉ đọc deviceToken, pairGen, pairedAt và hiddenTabs/hiddenDocs.
// Hạn 2 phút tính theo |now - pairedAt| (đồng hồ lùi vẫn còn hạn tới khi lệch quá 2 phút). Gọi lại nhiều lần vô hại: trang chỉ phát mỗi thế hệ một lần.
// Race: lệnh thế hệ a tới trang sau ghép b>a thì trang bỏ (a<b) hoặc phát a rồi phần nền bỏ (a ≠ pairGen); không có deviceToken thì không gửi;
// worker chết sau khi bridge chuyển lệnh thì lượt sau gửi lại cùng thế hệ và trang bỏ; tab đổi UID thì uid trong lệnh ≠ UID của trang.
const REPLAY_WINDOW_MS = 120000
const REPLAY_RETRIES_MS = [2000, 5000, 15000, 30000, 60000, 90000, 119000]
/** Chỉ gửi cho tab đã biết danh sách ẩn của đúng UID ghép: hiddenTabs[tab] === pairedUid và hiddenDocs[tab] khớp { uid, docId }; lệnh mang docId đó. */
const REPLAY_SEND_MS = 3000
/**
 * Với MỖI tab: đọc lại toàn bộ điều kiện và gửi lệnh trong cùng một `locked`, nên không có lần ghi đóng cổng nào (noteDoc, đổi tài khoản,
 * đóng tab, nhánh hidden, ngắt kết nối, pair) chen vào giữa lúc kiểm và lúc gửi. Không bao giờ gọi từ trong `locked` (sẽ tự khoá).
 * Cầu nối trả lời ngay; vẫn đặt hạn ngắn để tab treo không giữ khoá mãi (hết hạn = thất bại, lượt thử lại sau lo).
 */
const replayMessages = async () => {
  for (const tab of await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])) {
    await locked(async () => {
      const state = await load()
      if (!state.deviceToken || !state.pairedUid) return
      const fresh = Number.isSafeInteger(state.pairGen) && Number.isFinite(state.pairedAt) && Math.abs(Date.now() - state.pairedAt) < REPLAY_WINDOW_MS
      // Cùng điều kiện với onMessages: còn pairRestore thì phần nền giữ mọi tin của tab (bộ giữ có trần), nên chưa gửi cho tab nào. Gọi lại sau khi applyPairRestore xoá nó (nhánh hidden).
      if (fresh && (state.pairRestore || state.pairSettled === false)) return // pairSettled === false: pair() còn đang hỏi CRM danh sách chat cũ, chưa biết có pairRestore hay không (undefined = đã xong, trạng thái từ 1.5.1)
      const { hiddenTabs = {}, hiddenDocs = {} } = await chrome.storage.session.get(['hiddenTabs', 'hiddenDocs'])
      const doc = hiddenDocs[tab.id]
      if (hiddenTabs[tab.id] !== state.pairedUid || doc?.uid !== state.pairedUid || typeof doc.docId !== 'string' || !doc.docId) return
      // Ngoài hạn sau ghép (tab đóng rồi mở lại): không phát lại tin, chỉ bảo trang tự đọc danh sách chat để nhận ra chat được bấm.
      const message = { type: 'replay', ...(fresh ? { messages: true, gen: state.pairGen } : { list: true }), uid: state.pairedUid, docId: doc.docId }
      const send = chrome.tabs.sendMessage(tab.id, message, { frameId: 0 }).catch(() => null)
      await Promise.race([send, new Promise(resolve => setTimeout(resolve, REPLAY_SEND_MS))])
    }).catch(() => {})
  }
}
const disconnect = async () => {
  // Trang ngừng kèm tên, ảnh trước lần chờ mạng đầu tiên, kể cả khi bàn giao bên dưới bị treo.
  const stopped = endShare((await load()).deviceToken)
  await clearPanelAuth()
  await clearPanelChats()
  // Nút "Ngắt" chỉ xoá cục bộ: thử gửi bàn giao của liên kết hiện tại một lần (5 giây) trước khi xoá, thành công hay thất bại đều ngắt tiếp.
  try {
    const state = await load()
    const link = state.deviceToken ? await linkOf(state) : null
    if (link && state.handoffs?.[link] && !state.handoffs[link].done) {
      const entry = state.handoffs[link]
      await callCrm(state, 'POST', 'active-calls/handoff', { hadLegacy: !!entry.hadLegacy, ...(entry.haltReason ? { haltReason: entry.haltReason } : {}) }, 5000)
    }
  } catch { /* vẫn ngắt */ }
  await sendOff(5000).catch(() => false) // lần tắt đang chờ: thử một lần trước khi xoá mã máy; hỏng thì giữ tới lần ghép lại
  await locked(async () => {
    const { activeRun } = await load()
    await transact((queue, seen) => { queue.clear(); seen.clear() })
    await clearFriendUids()
    // Xoá từng khoá trừ những khoá phải sống qua ngắt kênh: nhật ký gọi Zalo không bao giờ có lúc trống, ô activeRun và báo cáo chờ vẫn phải chốt, bốn store lịch sử nằm ở IndexedDB.
    const keep = new Set(['observed', 'stats', 'callLog', 'friendPace', 'activeRun', 'pendingReports', 'migratedTo', 'history', 'legacyPending', 'lastPairGen', 'msgSeen', 'listOnly', 'msgSeenMigrated', 'setup', 'historyEpochs', 'peopleOff'])
    await chrome.storage.local.remove(Object.keys(await load()).filter(key => !keep.has(key)))
    if (activeRun && C.detachRunDecision(activeRun.phase) === 'release') await save({ activeRun: null }) // C4b: ngắt kênh chỉ giữ ô ở pha sending
  })
  await clearPanelChats()
  // Luồng Kết nối đã xong hay lỗi thì bỏ, để popup về "Chưa nối"; luồng đang chạy giữ nguyên.
  // Riêng bước "hidden" là của lần ghép vừa ngắt (đã ghép, chỉ còn chờ danh sách ẩn): giữ lại thì lần bấm Kết nối sau không ghép được.
  const flow = await readFlow()
  if (flow && (!C.connectActive(flow) || flow.step === 'hidden')) await writeFlow(null)
  await stopped
  announce()
}
// ── Hồ sơ chính chủ (ảnh, trạng thái số) ───────────────────────────────────────
// Chỉ một bản chờ gửi (profilePending) gắn với liên kết và UID. Không bao giờ có chữ số: core.profileParts chỉ chép ảnh và trạng thái.
// CRM chưa có PUT profile (404/405) thì nghỉ 24 giờ cho liên kết đó. 403 hay 400 thì bỏ bản chờ, không khoá cả tiện ích như các lời gọi khác.
const PROFILE_PAUSE_MS = 24 * 3600000
let profileBusy = false
const noteProfile = (uid, data) => locked(async () => {
  const state = await load()
  if (!state.deviceToken || state.pairedUid !== uid) return false
  const parts = C.profileParts(data)
  const link = await linkOf(state)
  const merged = C.mergeProfile(state.profilePending || null, parts, link, uid)
  if (merged === (state.profilePending || null)) return false
  await save({ profilePending: merged })
  return true
})
const sendProfile = async () => {
  if (profileBusy) return
  profileBusy = true
  try {
    for (let round = 0; round < 3; round++) {
      const state = await load()
      const pending = state.profilePending
      if (!state.deviceToken || !pending) return
      const link = await linkOf(state)
      if (pending.link !== link || pending.uid !== state.pairedUid) {
        await locked(async () => { if ((await load()).profilePending?.rev === pending.rev) await save({ profilePending: null }) })
        return
      }
      const now = Date.now()
      if (state.profileUnsupported?.link === link && state.profileUnsupported.until > now) return
      if ((state.profileRetryAt || 0) > now) return
      // Chỉ gửi khi tab của đúng tài khoản đang mở: tài khoản khác đang mở thì đợi.
      if (![...tabs.values()].includes(state.pairedUid)) return
      const { status, retryAfter } = await callCrm(state, 'PUT', 'profile', C.profileBody(pending), 10000)
      if (status === 401) { await acceptResponse(state, status); return }
      const kind = C.classifyHttp(status)
      const done = await locked(async () => {
        const fresh = await load()
        if (!sameLink(fresh, state)) return true
        if (status === 404 || status === 405) { await save({ profileUnsupported: { link, until: Date.now() + PROFILE_PAUSE_MS } }); return true }
        if (kind === 'retry') {
          const failures = (fresh.profileFailures || 0) + 1
          await save({ profileFailures: failures, profileRetryAt: Date.now() + C.retryDelay(failures, retryAfter) })
          return true
        }
        // Thành công, 400, 403: bản đã gửi xong việc. Có phần mới tới trong lúc gửi (rev khác) thì gửi tiếp.
        const same = fresh.profilePending?.rev === pending.rev && fresh.profilePending?.link === pending.link
        await save({ profileFailures: 0, profileRetryAt: 0, profileUnsupported: null, ...(same ? { profilePending: null } : {}) })
        return same
      })
      if (done) return
    }
  } catch { /* lần sau thử lại */ } finally { profileBusy = false }
}
const tick = async () => {
  await sweepHidden()
  tabsChecked = null
  await ensureTabs()
  hiddenSettled() // tab khác vừa rời Zalo thì không còn phải đợi nó
  const state = await load()
  if (state.deviceToken) {
    await flushOff() // lần tắt đang chờ đi trước mọi việc khác với CRM
    // Chỉ báo còn sống khi đúng tài khoản đang mở và đã gắn được vào trang, để CRM báo mất kết nối cho đúng.
    if ([...tabs.values()].includes(state.pairedUid)) {
      const named = state.pairedName && state.pairedName !== 'Tài khoản Zalo'
      const { status, data } = await callCrm(state, 'POST', 'heartbeat', { zaloUserId: state.pairedUid, extensionVersion: chrome.runtime.getManifest().version, ...(named ? { displayName: state.pairedName } : {}) })
      if (await acceptResponse(state, status) && C.classifyHttp(status) === 'success') {
        if (data?.people) await noteShare(state, data.people)
        else if (data) await forgetShare(state)
        if ((await load()).peopleShare) await pushShare()
        await drain()
      }
      await sendProfile()
      replayMessages().catch(() => {}) // lệnh trước có thể đã rơi mất; trang đã đọc danh sách rồi thì bỏ qua
    }
    await prune()
  }
  chatSendWake()
  announce()
}
// ── Lời gọi chủ động: lịch sử theo nhóm và tên nhóm ─────────────────────────────
// Mọi lời gọi cần giấy phép của CRM (POST active-calls) và đi qua MỘT ô activeRun trong storage.local. Mọi bước đọc rồi ghi nằm trong locked().
// __testPaceScale chỉ dùng cho test (chỉ phần nền đọc được): nhân độ ngẫu nhiên của khoảng cách giữa hai lần gọi (mặc định 1). Khoảng cách tối thiểu luôn thật.
const paceScale = () => Number(globalThis.__testPaceScale) > 0 ? Number(globalThis.__testPaceScale) : 1
const scaledPace = () => C.livePace(paceScale())
const IDLE_HISTORY = { uid: '', status: 'idle', reason: '', eligibleAt: 0 }
const IDLE_NAMES = { status: 'idle', reason: '', asks: 0, names: 0 }
const MIGRATED = '1.4.0'
let liveRunId = null // chỉ trong bộ nhớ: ô activeRun có runId khác là của lần chạy trước đã chết
let activeBusy = false
let activeTimer = null
let activeSoonTimer = null
let friendRunning = false // CRM vừa trả `friend` cho liên kết này; phần nền không tự đếm người còn lại
let friendSeq = Date.now() // tăng khi một bước kết bạn kết thúc hoặc lượt đổi trạng thái; bắt đầu từ đồng hồ để không lùi khi phần nền ngủ dậy
let friendWake = false
const noteFriends = () => { friendSeq += 1; announce() }
const setFriendRunning = on => { if (friendRunning !== on) { friendRunning = on; noteFriends() } }
// Mã Zalo của người vừa tìm thấy: { [itemId]: { link, uid, peerUid } }, chỉ trong storage.session, mọi lần ghi nằm trong `locked`.
const loadFriendUids = async () => (await chrome.storage.session.get('friendUids')).friendUids || {}
const clearFriendUids = () => { dropMembers(); return chrome.storage.session.remove('friendUids') } // đổi tài khoản, ngắt kết nối: bỏ luôn danh sách thành viên đang xem
const dropFriendUid = async itemId => {
  const { [itemId]: gone, ...rest } = await loadFriendUids()
  if (gone) await chrome.storage.session.set({ friendUids: rest })
}
/** Danh sách ẩn dùng cho kết bạn, gồm cả bản vừa nhận còn chờ xử lý. null = chưa biết, khác với danh sách rỗng. */
const friendHidden = async state => await hiddenKnown(state) ? latestHidden(state.pairedUid) : null
/** Danh sách ẩn gần nhất đã nhận, gồm cả bản còn chờ xử lý. */
const latestHidden = async uid => new Set([...await loadHidden(uid), ...(hiddenLatest.get(uid) || [])])
/** Mã Zalo của một dòng nếu còn dùng được ngay lúc này (H4), không thì null. */
const friendPeerOf = async (state, itemId, link, uid) => {
  const entry = (await loadFriendUids())[itemId]
  return C.friendPeer(entry, { link, uid, hidden: await friendHidden(state) })
}
/** Chỉ hoãn kết bạn, không đụng lịch của tên nhóm và tin cũ. Luôn chờ ít nhất 1 giây để không quay vòng. */
const friendWait = (state, ms) => ({ friendRetryAt: Math.max(state.friendRetryAt || 0, Date.now() + Math.max(1000, ms || 0)) })
const wakeFriends = () => { friendWake = true; runActive().catch(() => {}) }

// ── Bạn bè của tài khoản đang ghép (1.13.0) ──
// Chỉ giữ mã người, trong storage.local của trình duyệt này (tên và ảnh đưa lên CRM sau khi đồng ý không được lưu ở đây). Ngắt kết nối thì `disconnect` xoá cả hai khoá.
// contacts: { uid, at, count, full, error, triedAt, asked, retryAt }; contactIds: { uid, yes: 'mã,mã', no: 'mã,mã' }.
const CONTACT_FRESH_MS = 3 * 24 * 3600000 // lấy lỗi nhiều ngày thì không còn dựa vào danh sách để nói "Chưa kết bạn"
const CONTACT_NO_MAX = 3000 // người được báo riêng là "chưa là bạn" trong lúc chưa có đủ danh sách
const contactsOf = state => state.pairedUid && state.contacts?.uid === state.pairedUid ? state.contacts : { uid: state.pairedUid } // chưa ghép thì cả hai đều trống, không được coi là khớp
// askedFor: lượt đọc (nonce) mà lời hẹn đọc lại này thay cho; lời hẹn khác đặt đè thì bỏ.
const contactPart = (state, patch) => ({ contacts: { ...contactsOf(state), ...('asked' in patch && { askedFor: '' }), ...patch } })
const friendBook = state => {
  const own = !!state.pairedUid && state.contactIds?.uid === state.pairedUid ? state.contactIds : {}
  const split = value => new Set(typeof value === 'string' && value ? value.split(',') : [])
  const { at, full } = contactsOf(state)
  return { yes: split(own.yes), no: split(own.no), full: !!full && Date.now() - at < CONTACT_FRESH_MS }
}
const bookPart = (uid, yes, no) => ({ contactIds: { uid, yes: [...yes].join(','), no: [...no].slice(-CONTACT_NO_MAX).join(',') } })
/** Chat 1-1 đang mở trong tab: đã là bạn chưa. Đổi thì báo riêng cho bảng, để không vẽ lại cả thẻ khách. */
const announceFriends = async () => {
  const state = await load(), book = friendBook(state)
  const { openChats = {} } = await chrome.storage.session.get('openChats')
  for (const [id, chat] of Object.entries(openChats)) if (chat && !chat.blocked && !chat.isGroup && chat.ownerUid === state.pairedUid) chrome.runtime.sendMessage({ type: 'friend-changed', tabId: Number(id), friend: C.friendStateOf(book, String(chat.threadId)) }).catch(() => {})
  pushMembers().catch(() => {})
  announce()
}
/** Ghi thêm cờ của từng người. Gọi trong `locked`; trả true khi có gì đổi. */
const learnFriends = async (state, rows) => {
  const { yes, no } = friendBook(state)
  let changed = false
  for (const { id, friend } of rows) {
    if (!C.validPeerUid(id) || id === state.pairedUid) continue
    const [into, from] = friend ? [yes, no] : [no, yes]
    if (into.has(id) && !from.has(id)) continue
    into.add(id); from.delete(id); changed = true
  }
  if (changed) await save(bookPart(state.pairedUid, yes, no))
  return changed
}
const CONTACT_SOON = new Set(['qua-som', 'dang-chay', 'dang-co-luot', 'het-han', 'nhieu-tab', 'hai-ban', 'khac-ban-chuan-bi'])
/** Lần hỏi danh sách bạn bè chưa phát được: hẹn lại riêng nó, không đụng tên nhóm và tin cũ. CRM bản cũ thì đợi hôm sau. */
const contactPatch = (state, reason, ms = 0) => {
  const now = Date.now()
  if (reason === 'crm-cu') return contactPart(state, { error: reason, triedAt: now, asked: false, retryAt: 0 })
  if (CONTACT_SOON.has(reason)) return contactPart(state, { retryAt: now + Math.max(60000, ms || 0) })
  return contactPart(state, { error: reason, retryAt: now + Math.max(reason === 'khong-phai-may-chinh' ? 3600000 : 5 * 60000, ms || 0) }) // máy phụ: CRM không nói phải chờ bao lâu
}
const contactsPublic = async state => {
  if (!state.deviceToken) return null
  const own = contactsOf(state), running = state.activeRun?.task === 'contact-list'
  return { count: friendBook(state).yes.size, at: own.at || 0, error: own.error || '', status: running ? 'running' : own.asked ? 'waiting' : 'idle' }
}
/** Nhân viên bấm "Cập nhật bạn bè". Vẫn qua giấy phép của CRM (tối đa 5 lần mỗi ngày) và chờ đúng nhịp. */
const contactsRefresh = async () => {
  const out = await locked(async () => {
    const state = await load()
    if (!state.deviceToken) return { ok: false, reason: 'chua-ghep' }
    if (state.activeHalt) return { ok: false, reason: 'dang-dung' }
    await save(contactPart(state, { asked: true, retryAt: 0, error: '' }))
    return { ok: true }
  })
  announce()
  if (out.ok) wakeFriends()
  return out
}

// ── Đưa bạn bè lên CRM (1.19.0) ──
// Lựa chọn thuộc về tài khoản, do CRM giữ: ở đây chỉ có bản CRM báo gần nhất (peopleShare) và các lần tắt chưa được xác nhận (peopleOff).
// Chưa chắc đang đồng ý thì không gửi gì. Tên, ảnh bạn bè chỉ nằm trong `heldList` (bộ nhớ): không vào storage, nhật ký hay báo cáo.
const PEOPLE_RETRY_MS = [5000, 15000, 45000]
const PEOPLE_AGAIN_MS = 3600000 // đọc lại danh sách chưa tới được CRM: sau ít nhất 1 giờ
const peopleRetryScale = () => Number(globalThis.__testPeopleRetryScale) > 0 ? Number(globalThis.__testPeopleRetryScale) : 1
let heldList = null // { link, uid, version, nonce, people, cut }: danh sách đang gửi
let endedToken = '' // mã máy vừa mất hiệu lực: coi như chưa đồng ý, kể cả khi còn nằm trong storage
let offClicks = 0 // đã bấm tắt mà chưa kịp ghi: coi như đã tắt
let shareEpoch = 0 // tăng sau mỗi thay đổi lựa chọn, để không gửi theo bản đọc trước thay đổi
/** Phiên bản đang được phép gửi tên, ảnh; null là không. */
const currentShare = (state, link) => !link || offClicks || state.deviceToken === endedToken || state.blocked ? null
  : C.activeShare({ peopleShare: state.peopleShare, peopleOff: state.peopleOff, uid: state.pairedUid, link, crmOrigin: state.crmOrigin })
/** Đọc lựa chọn rồi gọi `send` ngay trong cùng nhịp đồng bộ: không có thay đổi nào chen được vào giữa. Trả { out: kết quả của send }. */
const withShare = async send => {
  for (;;) {
    const epoch = shareEpoch
    const state = await load()
    const link = await linkOf(state)
    if (epoch === shareEpoch) return { out: send(currentShare(state, link), state, link) }
  }
}
const noPhoto = message => C.fitPhoto(message, null, Infinity)
/** Tin vừa từ trang tới: đang không chia sẻ thì bỏ ảnh người gửi ngay, không để vào hàng đợi (script trong tab giả được sự kiện). */
const receivedPhotos = async data => {
  if (!Array.isArray(data.messages) || data.messages.every(message => noPhoto(message) === message)) return data
  const { out: version } = await withShare(value => value)
  return version === null ? { ...data, messages: data.messages.map(noPhoto) } : data
}
/** Báo lựa chọn cho trang (`only`: một tab). `version: null` là ngừng kèm tên, ảnh; lệnh ngừng không cần biết mã tài liệu. */
const pushShare = async only => {
  const ids = only === undefined ? (await zaloTabs().catch(() => [])).map(tab => tab.id) : [only]
  await Promise.all(ids.map(async id => {
    if (!tabs.get(id)) await ensureTabs() // phần nền vừa thức dậy: hỏi các tab xong mới biết tab thuộc tài khoản nào
    const docId = docMem.get(id) ?? (await loadTabDocs())[id]?.docId
    const { out } = await withShare((version, state) => {
      const uid = tabs.get(id) || ''
      // Chưa biết tài khoản của tab thì không đoán là phải ngừng; trang báo tài khoản là được báo ngay. Lệnh ngừng cho mọi tab thì gửi luôn.
      if (version !== null && !uid) return null
      const share = uid && uid === state.pairedUid ? version : null
      // Trang đổi địa chỉ tại chỗ thì phần nền tạm không biết mã tài liệu mà trang vẫn sống: lệnh ngừng vẫn gửi, lệnh bật thì không.
      if (share !== null && !docId) return null
      return sendTab(id, { type: 'people-share', uid, version: share, docId })
    })
    // Tab im lặng chỉ có thể nhận lệnh ngừng (tài khoản ''): gửi để nó thấy khi tỉnh lại, không đợi.
    if (!silentTabs.has(id)) await within(out, 3000)
  }))
}
/** Liên kết vừa hết (bấm Ngắt, hay CRM trả 401). Phần đầu chạy đồng bộ, trước mọi lần chờ mạng. */
const endShare = token => {
  endedToken = token || ''
  heldList = null
  shareEpoch += 1
  return pushShare().catch(() => {})
}
const sentOf = state => state.peopleSent?.uid === state.pairedUid ? state.peopleSent : { uid: state.pairedUid, at: 0, count: 0, cut: false, error: '' }
const dropWait = (state, nonce) => state.peopleWait?.nonce === nonce ? { peopleWait: null } : {}
/** Mọi giá trị lựa chọn CRM trả về đi qua đây: nhịp báo sống, 200 và 409 của people/share, 409 của people/friends. */
const noteShare = async (used, value) => {
  const next = await locked(async () => {
    const state = await load()
    const link = await linkOf(state)
    if (!link || link !== await linkOf(used) || state.deviceToken === endedToken) return null
    const current = state.peopleShare ?? null
    const share = C.nextShare(current, { uid: state.pairedUid, link, choice: value?.choice, version: value?.version })
    if (share === current) return null
    const patch = { peopleShare: share }
    if (current?.link !== link || current.version !== share.version) {
      patch.peopleSent = null // số của phiên bản trước
      // CRM chỉ cấp giấy phép đọc danh sách cho máy chính: máy chính phải tự xin, dù bật ở máy nào. Mỗi phiên bản một lần.
      if (share.choice === 'dong-y' && !state.peopleOff?.[C.offKey(state.crmOrigin, state.pairedUid)]) Object.assign(patch, contactPart(state, { asked: true, retryAt: 0 }))
    }
    if (share.choice !== 'dong-y' || state.peopleWait && state.peopleWait.version !== share.version) patch.peopleWait = null
    if (heldList && (share.choice !== 'dong-y' || heldList.version !== share.version)) heldList = null
    await save(patch)
    shareEpoch += 1
    return share
  })
  if (!next) return
  await pushShare()
  announce()
  if (next.choice === 'dong-y') wakeFriends()
}
/** CRM bản cũ (nhịp báo sống không có `people`): quên lựa chọn đã ghi, chạy như 1.18.0. */
const forgetShare = async used => {
  const had = await locked(async () => {
    const state = await load()
    if (!sameLink(state, used) || !state.peopleShare && !state.peopleWait) return false
    heldList = null
    await save({ peopleShare: null, peopleWait: null })
    shareEpoch += 1
    return true
  })
  if (had) await pushShare()
}
/** Gửi lần tắt đang chờ của liên kết này. Trả true khi không còn gì chờ. Mạng lỗi thì giữ nguyên, lần sau thử lại. */
const sendOff = async timeoutMs => {
  const state = await load()
  const key = C.offKey(state.crmOrigin, state.pairedUid)
  const at = state.peopleOff?.[key]
  if (!state.deviceToken || !at) return !at
  const { status, data } = await callCrm(state, 'PUT', 'people/share', { zaloUserId: state.pairedUid, choice: 'tu-choi' }, timeoutMs)
  if (status === 401) await acceptResponse(state, status)
  if (status !== 200 || !C.validShareState(data)) return false
  const agreed = await locked(async () => {
    const now = await load()
    const link = await linkOf(now)
    const patch = {}
    if (now.peopleOff?.[key] === at) { const { [key]: _done, ...rest } = now.peopleOff; patch.peopleOff = rest }
    // Một lần ghi: không lúc nào activeShare thấy đã hết chờ tắt mà lựa chọn vẫn là bản đồng ý cũ.
    if (link && link === await linkOf(state)) Object.assign(patch, { peopleShare: C.nextShare(now.peopleShare, { uid: now.pairedUid, link, ...data }), peopleSent: null, peopleWait: null })
    // Máy khác đã bật lại trong lúc chờ: phiên bản đó tới khi còn chờ tắt nên chưa ai xin đọc danh sách cho nó.
    const unread = patch.peopleShare?.choice === 'dong-y' && !(patch.peopleOff ?? now.peopleOff)?.[key]
    if (unread) Object.assign(patch, contactPart(now, { asked: true, retryAt: 0 }))
    await save(patch)
    shareEpoch += 1
    return unread
  })
  await pushShare()
  announce()
  if (agreed) wakeFriends()
  return true
}
let offFlight = null
const flushOff = () => offFlight ??= sendOff(10000).catch(() => false).finally(() => { offFlight = null })
/** Công tắc "Đưa bạn bè lên CRM" của bảng bên. `version`: phiên bản màn đang hiện. */
const peopleShareAction = async ({ uid, on, version }) => {
  const state = await load()
  if (!state.deviceToken) return { ok: false, reason: 'chua-ghep' }
  if (typeof on !== 'boolean' || uid !== state.pairedUid) return { ok: false, reason: 'da-doi' }
  const key = C.offKey(state.crmOrigin, uid)
  if (!on) {
    // Ghi ý định tắt và bỏ danh sách đang giữ TRƯỚC khi gọi mạng.
    offClicks += 1
    heldList = null
    shareEpoch += 1
    try {
      await locked(async () => save({ peopleOff: { ...(await load()).peopleOff, [key]: Date.now() } }))
    } finally { offClicks -= 1; shareEpoch += 1 }
    await pushShare()
    announce()
    // Gửi riêng cho lần bấm này: lượt thử lại đang bay (nếu có) không xác nhận được mục vừa ghi.
    await sendOff(10000).catch(() => false)
    return (await load()).peopleOff?.[key] ? { ok: false, reason: 'loi-crm' } : { ok: true }
  }
  if (state.peopleOff?.[key] || state.blocked || state.peopleShare?.link !== await linkOf(state)) return { ok: false, reason: 'loi-crm' }
  if (!Number.isSafeInteger(version) || version < 0) return { ok: false, reason: 'da-doi' }
  const reply = await callCrm(state, 'PUT', 'people/share', { zaloUserId: uid, choice: 'dong-y', version }, 10000)
  if (reply.status === 401) { await acceptResponse(state, reply.status); return { ok: false, reason: 'chua-ghep' } }
  if (reply.status === 409 && C.validShareState(reply.raw)) { await noteShare(state, reply.raw); return { ok: false, reason: 'da-doi' } }
  if (reply.status !== 200 || !C.validShareState(reply.data)) return { ok: false, reason: 'loi-crm' }
  await noteShare(state, reply.data)
  const { out: now } = await withShare(value => value)
  return now === null ? { ok: false, reason: 'da-doi' } : { ok: true }
}
/** Danh sách đã đọc mà không tới được CRM: ghi lỗi và hẹn đọc lại trong hạn mức đang có; đã đổi liên kết, tài khoản hay lựa chọn thì chỉ xoá dấu. Gọi trong `locked`. */
const giveUpList = async (state, wait, retryAt) => {
  const link = await linkOf(state)
  if (link !== wait.link || state.pairedUid !== wait.uid || currentShare(state, link) !== wait.version) return save(dropWait(state, wait.nonce))
  await save({ ...dropWait(state, wait.nonce), peopleSent: { ...sentOf(state), error: 'chua-gui-duoc' }, ...contactPart(state, { asked: true, retryAt, askedFor: wait.nonce }) })
}
/** Phần nền vừa khởi động mà còn dấu `peopleWait`: danh sách đã mất cùng bộ nhớ. */
let peopleRecovered = null
const recoverPeople = () => peopleRecovered ??= locked(async () => {
  const state = await load()
  if (state.peopleWait && !heldList) await giveUpList(state, state.peopleWait, state.peopleWait.at + PEOPLE_AGAIN_MS)
}).catch(error => { peopleRecovered = null; throw error }) // lỗi ghi: lượt sau làm lại, không kẹt mọi lời gọi chủ động
/** Tab sang tài khoản khác: bỏ danh sách đang giữ. */
const dropListOfOtherAccount = async uid => {
  const job = heldList
  if (!job || job.uid === uid) return
  heldList = null
  await locked(async () => giveUpList(await load(), job, Date.now() + PEOPLE_AGAIN_MS))
}
/** Gửi cả danh sách trong một yêu cầu; lỗi tạm thì thử lại 3 lần. Trước mỗi lần, liên kết, tài khoản và phiên bản phải còn đúng như lúc giữ. */
const sendPeople = async job => {
  for (let attempt = 0; heldList === job; attempt++) {
    const hidden = new Set([...await loadHidden(job.uid), ...(hiddenLatest.get(job.uid) || [])])
    const people = job.people.filter(person => !hidden.has(person.id) && !C.isHiddenGroup(hidden, person.id))
    const { out } = await withShare((version, state, link) => heldList !== job || link !== job.link || state.pairedUid !== job.uid || version !== job.version ? null
      : { state, reply: callCrm(state, 'PUT', 'people/friends', { zaloUserId: job.uid, version, nonce: job.nonce, people }, 60000) })
    if (!out) break
    const { status, data, raw } = await out.reply
    const sentNow = () => ({ peopleSent: { uid: job.uid, at: Date.now(), count: Number.isSafeInteger(data?.count) ? data.count : people.length, cut: job.cut, error: '', coTen: people.filter(p => p.name).length, coAnh: people.filter(p => p.avatar).length } })
    if (heldList !== job) {
      // Đã bỏ cuộc (ví dụ CRM trả 403 cho lời gọi khác) mà CRM vẫn nhận đúng lượt này: không cần đọc lại nữa.
      if (status === 200) await locked(async () => {
        const state = await load()
        if (contactsOf(state).askedFor !== job.nonce || await linkOf(state) !== job.link || state.pairedUid !== job.uid || state.peopleShare?.version !== job.version) return
        await save({ ...sentNow(), ...contactPart(state, { asked: false, retryAt: 0 }) })
        announce()
      })
      return
    }
    if (status === 200) {
      await locked(async () => {
        const state = await load()
        if (heldList !== job || await linkOf(state) !== job.link) return
        await save({ ...dropWait(state, job.nonce), ...sentNow() })
      })
      break
    }
    if (status === 401) { heldList = null; await acceptResponse(out.state, status); return }
    if (status === 409) {
      heldList = null
      await noteShare(out.state, raw)
      await locked(async () => save(dropWait(await load(), job.nonce)))
      return
    }
    if (status === 400 || status === 410 || attempt >= PEOPLE_RETRY_MS.length) {
      await locked(async () => {
        if (heldList !== job) return
        const state = await load()
        // 410 mà đã có lần đọc mới đang được yêu cầu (lựa chọn đổi lúc đang đọc): để lần đó chạy, không hẹn đè một giờ, không báo lỗi.
        // Không lặp được: cấp giấy phép là hạ `asked`, nên lần đọc đó mà cũng 410 thì theo luật một giờ.
        if (status === 410 && contactsOf(state).asked) await save(dropWait(state, job.nonce))
        else await giveUpList(state, job, Date.now() + PEOPLE_AGAIN_MS)
      })
      break
    }
    await new Promise(resolve => setTimeout(resolve, PEOPLE_RETRY_MS[attempt] * peopleRetryScale()))
  }
  if (heldList === job) heldList = null
  announce()
}
/** Phần của công tắc trong publicState. null: CRM chưa báo (bản cũ). */
const peoplePublic = async state => {
  const link = await linkOf(state)
  const share = state.peopleShare
  if (!link || share?.link !== link) return null
  const sent = sentOf(state)
  return {
    choice: share.choice, version: share.version, pendingOff: !!state.peopleOff?.[C.offKey(state.crmOrigin, state.pairedUid)],
    // Hết lượt là chuyện đang diễn ra, đi trước lỗi gửi cũ (một lần đọc thành công mới xoá nó, rồi mới có thể gửi lỗi tiếp).
    count: sent.count, at: sent.at, cut: sent.cut, error: share.choice === 'dong-y' && contactsOf(state).error === 'het-han-ngay' ? 'het-han-ngay' : sent.error, sending: !!heldList,
  }
}

// ── Xem thành viên của nhóm nhân viên vừa mở (1.10.0) ──
// Kết quả chỉ nằm trong bộ nhớ phần nền và gắn với cổng của màn đang mở: đóng màn, mở nhóm khác, đổi tài khoản, ngắt kết nối hay phần nền ngủ là mất.
// { id, port, link, uid, groupId, status: 'loading' | 'done' | 'locked' | 'error', reason, listed, people: Map mã → tên, photos: Map mã → ảnh, left: [mã chưa có tên], partial, yielding }
let memberView = null
const MEMBER_REASONS = new Set(['', 'chua-san-sang', 'khong-co-nhom', 'crm-cu', 'loi-crm', 'het-han-ngay', 'het-han-gio', 'khong-phai-may-chinh', 'dung-an-toan', 'cho-ban-giao'])
let memberSeq = 0
const closedPorts = new WeakSet()
const postTo = (port, message) => { try { port.postMessage(message) } catch { /* màn vừa đóng */ } }
const dropMembers = () => { memberSeq += 1; const view = memberView; memberView = null; if (view) postTo(view.port, { type: 'members', groupId: view.groupId, status: 'gone', reason: '', people: [] }) }
const memberVisible = (view, hidden) => id => view.people.has(id) && !hidden.has(id) && !C.isHiddenGroup(hidden, id)
/** Vì sao chưa tải tiếp, để màn nói cho nhân viên; '' khi chỉ đang chờ nhịp. */
const memberWait = async (view, state) => view.status !== 'loading' ? '' : state.activeHalt ? 'dung-an-toan' : await tabProblem(state, await hiddenKnown(state)) || (view.yielding ? 'dang-gui-ket-ban' : '')
const pushMembers = async () => {
  const view = memberView
  if (!view) return
  const state = await load(), hidden = await friendHidden(state), wait = await memberWait(view, state)
  if (memberView !== view) return
  if (hidden && C.isHiddenGroup(hidden, view.groupId)) return dropMembers()
  const { yes } = friendBook(state)
  const people = hidden ? [...view.people.keys()].filter(memberVisible(view, hidden)).map(id => ({ id, name: view.people.get(id), ...(yes.has(id) ? { friend: true } : {}), ...(view.photos.has(id) ? { avatar: view.photos.get(id) } : {}) })) : []
  postTo(view.port, { type: 'members', groupId: view.groupId, status: view.status, reason: view.reason, wait, partial: view.partial, left: view.left.length, people })
}
const openMembers = async (port, value) => {
  dropMembers()
  const seq = memberSeq, state = await load(), link = await linkOf(state), hidden = await friendHidden(state), groupId = C.canonicalGroupId(value)
  if (seq !== memberSeq || closedPorts.has(port)) return
  const known = [...(state.selectedChats || []), ...(state.chatDirectory || [])].some(chat => chat.isGroup && C.canonicalGroupId(String(chat.threadId ?? '')) === groupId)
  const reason = !link || !['done', 'skipped'].includes(state.setup?.[state.pairedUid]?.status) ? 'chua-san-sang' : !hidden ? 'chua-biet-chat-an' : !groupId || !known || C.isHiddenGroup(hidden, groupId) ? 'khong-co-nhom' : ''
  memberView = { id: crypto.randomUUID(), port, link, uid: state.pairedUid, groupId: groupId || String(value).slice(0, 40), status: reason ? 'error' : 'loading', reason, listed: false, people: new Map(), photos: new Map(), left: [], partial: false, yielding: false }
  pushMembers().catch(() => {})
  if (!reason) wakeFriends()
}
chrome.runtime.onConnect.addListener(port => {
  if (port.name !== 'zalo-members') return
  if (port.sender?.id !== chrome.runtime.id || !port.sender.url?.startsWith(chrome.runtime.getURL('panel.html'))) { port.disconnect(); return }
  port.onMessage.addListener(message => { if (message?.type === 'open' && typeof message.groupId === 'string') openMembers(port, message.groupId).catch(() => {}) }) // `ping` chỉ để Chrome không cho phần nền ngủ khi màn còn mở
  port.onDisconnect.addListener(() => { closedPorts.add(port); if (memberView?.port === port) { memberSeq += 1; memberView = null } })
})
const memberFail = (run, reason) => { if (memberView?.id === run.viewId) { memberView.status = 'error'; memberView.reason = reason } }
/** Lỗi khi tải thành viên chỉ dừng màn này; lý do tạm thời thì tự thử lại, không đụng tới tên nhóm và tin cũ. */
const memberPatch = (state, run, reason, ms) => ['qua-som', 'dang-chay', 'dang-co-luot', 'het-han', 'nhieu-tab', 'hai-ban'].includes(reason) ? softDelay(state, Math.max(5000, ms || 0)) : (memberFail(run, reason), {})
const takeMembers = (view, data, ids) => {
  if (!data || data.khongCo) { view.status = 'error'; view.reason = 'khong-co-nhom'; return }
  if (data.khoa) { view.status = 'locked'; view.people.clear(); view.photos.clear(); view.left = []; return }
  if (!ids.length) { view.listed = true; view.partial = data.thieu; view.people = new Map(data.ds.map(row => [row.id, row.ten])); view.left = data.ds.filter(row => !row.ten).map(row => row.id) }
  else {
    const asked = new Set(ids)
    for (const row of data.ds) if (row.ten && asked.has(row.id) && view.people.has(row.id)) view.people.set(row.id, row.ten)
    view.left = view.left.filter(id => !asked.has(id))
  }
  for (const row of data.ds) if (row.anh && view.people.has(row.id)) view.photos.set(row.id, row.anh)
  if (!view.left.length) view.status = 'done'
}

const fingerprints = new Map()
const tokenFingerprint = async token => {
  if (!fingerprints.has(token)) {
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(token)))
    fingerprints.set(token, [...digest.slice(0, 8)].map(b => b.toString(16).padStart(2, '0')).join(''))
  }
  return fingerprints.get(token)
}
const makeLink = async (origin, uid, token) => `${origin}|${uid}|${await tokenFingerprint(token)}`
const linkOf = async state => state.deviceToken ? makeLink(state.crmOrigin, state.pairedUid, state.deviceToken) : null
const tokenFor = (state, link) => state.deviceToken && link ? state : null

const scheduleActive = at => {
  clearTimeout(activeTimer)
  const wait = Math.max(0, at - Date.now())
  // Keep a live-worker timer for prompt progress and an alarm as the durable
  // wake-up if Chrome suspends the service worker before the timer fires.
  // `openRun` rechecks nextActiveAt, so duplicate wake-ups cannot bypass pacing.
  chrome.alarms.clear('active').catch(() => {})
  activeTimer = setTimeout(() => runActive().catch(() => {}), wait)
  if (wait > 30000) chrome.alarms.create('active', { when: at }).catch(() => {})
}
const activeSoon = () => { activeSoonTimer ??= setTimeout(() => { activeSoonTimer = null; runActive().catch(() => {}) }, 3000 * paceScale()) }
const sendTab = async (tabId, message) => { try { return await chrome.tabs.sendMessage(tabId, message, { frameId: 0 }) } catch { return null } }
const zaloTabs = () => chrome.tabs.query({ url: ZALO_URLS })
/** Quá hạn thì null, như khi sendTab không tới được trang. */
const within = (promise, ms) => {
  let timer
  return Promise.race([promise, new Promise(resolve => { timer = setTimeout(resolve, ms, null) })]).finally(() => clearTimeout(timer))
}
const pageResult = answer => answer && typeof answer === 'object' ? answer : null
/** Chat đã có tin thật đi qua máy này (msgSeen của UID ghép). Hỏi tên chỉ xét chat này, nhóm trong danh sách 15 và nhóm vừa lấy bằng nút Tải thêm chat cũ. */
const seenKeys = state => new Set((state.msgSeen || {})[state.pairedUid] || [])
const nameAllowed = state => {
  const seen = seenKeys(state), picked = new Set([...onlyFor(state) || [], ...state.oldChats && state.oldChats.uid === state.pairedUid ? state.oldChats.groups || [] : []])
  return chat => seen.has(C.chatKey(chat)) || (!!chat.isGroup && picked.has(C.canonicalGroupId(String(chat.threadId ?? ''))))
}
const nameCandidates = (state, hidden, max = C.NAME_BATCH) => {
  const allowed = nameAllowed(state)
  return C.pickNameIds((state.chatDirectory || []).filter(allowed), (state.selectedChats || []).filter(allowed), hidden, state.groupAskedAt, Date.now(), UNNAMED_GROUP, max)
}

// IndexedDB: đọc tiến độ lịch sử của một UID.
const readAll = async (name, uid) => (await readStore(name, 'getAll')).filter(row => row.uid === uid)
const historyMeta = async uid => {
  const [groups, counts] = [await readAll('historyGroups', uid), await readAll('historyCount', uid)]
  return { groups: Object.fromEntries(groups.map(g => [g.groupId, g])), counts: Object.fromEntries(counts.map(c => [c.groupId, c.count])) }
}
/** Nhóm CRM đã nhận. Lấy tin cũ còn bị chặn bởi danh sách 15 nhóm (`onlyFor`), nên nhóm chỉ có trong danh sách hội thoại cũng nằm ở đây. */
const sendableGroupChats = state => { const keys = sendableKeys(state); return (state.selectedChats || []).filter(chat => chat.isGroup && keys.has(C.chatKey(chat))) }
const pickGroup = async (state, uid, hidden) => {
  const meta = await historyMeta(uid)
  return { ...C.pickHistoryGroup({ chats: sendableGroupChats(state), hidden, groups: meta.groups, counts: meta.counts, only: onlyFor(state) }), meta }
}
/** Xoá bộ đếm lịch sử của đúng một UID; UID khác giữ nguyên. */
const clearHistory = async uid => {
  const db = await openDb()
  await new Promise((resolve, reject) => {
    const names = ['historyGroups', 'historyCount', 'historyIds', 'historyDone'], tx = db.transaction(names, 'readwrite')
    for (const name of names) tx.objectStore(name).delete(IDBKeyRange.bound([uid], [uid, []]))
    tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('db-abort'))
  })
}
const putGroupDone = (uid, groupId, reason, extra = {}) => new Promise((resolve, reject) => {
  openDb().then(db => {
    const tx = db.transaction(['historyGroups'], 'readwrite')
    const store = tx.objectStore('historyGroups')
    store.get([uid, groupId]).onsuccess = event => store.put({ calls: 0, cursor: null, isOld: 0, ...(event.target.result || {}), uid, groupId, done: true, doneReason: reason, ...extra })
    tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('db-abort'))
  }, reject)
})
const incrementCalls = (uid, groupId, cursor, isOld) => new Promise((resolve, reject) => {
  openDb().then(db => {
    const tx = db.transaction(['historyGroups'], 'readwrite')
    const store = tx.objectStore('historyGroups')
    store.get([uid, groupId]).onsuccess = event => { const old = event.target.result || { uid, groupId, calls: 0, cursor: null, isOld: 0, done: false, doneReason: '' }; store.put({ ...old, calls: (old.calls || 0) + 1, cursor: old.cursor ?? cursor ?? null, isOld: old.isOld ?? isOld ?? 0 }) }
    tx.oncomplete = () => resolve(); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error || new Error('db-abort'))
  }, reject)
})
const hasHistoryDone = async (uid, nonce) => new Promise((resolve, reject) => openDb().then(db => { const r = db.transaction('historyDone').objectStore('historyDone').get([uid, nonce]); r.onsuccess = () => resolve(!!r.result); r.onerror = () => reject(r.error) }, reject))

/** C5. Một transaction phủ queue, seen và bốn store lịch sử. Trả { abort, plan } hoặc { already }. */
const recordHistoryPage = (run, page, messages, hidden, write) => new Promise((resolve, reject) => {
  const { uid, groupId, crmThreadId, nonce } = run
  const rows = messages.map(C.pickMessage).filter(Boolean)
  openDb().then(db => {
    const tx = db.transaction(['queue', 'seen', 'historyGroups', 'historyCount', 'historyIds', 'historyDone'], 'readwrite')
    const st = Object.fromEntries(['queue', 'seen', 'historyGroups', 'historyCount', 'historyIds', 'historyDone'].map(name => [name, tx.objectStore(name)]))
    const found = { queueKeys: new Set(), seenKeys: new Set(), historyIds: new Set() }
    let group, count = 0, queueSize = 0, already = false, pendingReads = 0
    let outcome = null
    const read = (request, fn) => { pendingReads++; request.onsuccess = () => { fn(request.result); if (--pendingReads === 0) decide() } }
    const decide = () => {
      if (already) { outcome = { already: true }; return }
      const plan = C.planHistoryPage({ messages: rows, groupId, crmThreadId, hidden, page, write, more: !!run.roundId, existing: { ...found, historyCount: count, calls: group?.calls || 0, queueSize, done: !!group?.done, doneReason: group?.doneReason } })
      if (plan.abort) { outcome = { abort: true, plan }; tx.abort(); return }
      const now = Date.now()
      for (const row of plan.puts) st.queue.put({ ...row, uid, createdAt: now, attempts: 0, nextAttempt: 0 })
      for (const messageId of plan.historyIdsAdd) st.historyIds.put({ uid, messageId, groupId })
      st.historyCount.put({ uid, groupId, count: plan.countAfter })
      st.historyGroups.put({ calls: 0, ...(group || {}), uid, groupId, cursor: plan.group.cursor, isOld: plan.group.isOld, done: plan.group.done, doneReason: plan.group.doneReason, ...(plan.group.ended ? { ended: true } : {}) })
      st.historyDone.put({ uid, nonce, at: now })
      outcome = { plan }
    }
    read(st.historyDone.get([uid, nonce]), value => { already = !!value })
    read(st.historyGroups.get([uid, groupId]), value => { group = value })
    read(st.historyCount.get([uid, groupId]), value => { count = value?.count || 0 })
    read(st.queue.count(), value => { queueSize = value })
    for (const row of rows) {
      const key = [uid, row.messageId, row.type]
      const tag = `${row.messageId}|${row.type}`
      read(st.queue.get(key), value => { if (value) found.queueKeys.add(tag) })
      read(st.seen.get(key), value => { if (value) found.seenKeys.add(tag) })
      read(st.historyIds.get([uid, row.messageId]), value => { if (value) found.historyIds.add(row.messageId) })
    }
    tx.oncomplete = () => resolve(outcome)
    tx.onabort = async () => {
      if (!outcome?.abort) return reject(tx.error || new Error('db-abort'))
      // Hàng đợi đầy: nhóm kết thúc, trang không vào queue. Transaction riêng chỉ ghi historyDone và nhóm.
      try {
        if (!run.roundId) await putGroupDone(uid, groupId, 'hang-doi-day', { cursor: outcome.plan.group.cursor, isOld: outcome.plan.group.isOld })
        await new Promise((ok, bad) => { const t = db.transaction(['historyDone'], 'readwrite'); t.objectStore('historyDone').put({ uid, nonce, at: Date.now() }); t.oncomplete = ok; t.onerror = () => bad(t.error) })
        resolve(outcome)
      } catch (error) { reject(error) }
    }
    tx.onerror = () => {}
  }, reject)
})

// ── C7. Di trú từ 1.3 ─────────────────────────────────────────────────────────
/**
 * 1.6.0, một lần: gieo bằng chứng tin cho chat đã chọn từ trước. Ở 1.5.x, GET restore dựng chat KHÔNG có lastAt; chỉ tin thật mới đặt lastAt > 0.
 * Vậy chỉ chat có lastAt > 0 (và không thuộc listOnly) được coi đã có tin; chat chỉ đến từ GET restore phải đợi tin thật.
 */
const migrateSeen = () => locked(async () => {
  const state = await load()
  if (state.msgSeenMigrated) return
  const patch = { msgSeenMigrated: true }
  if (state.deviceToken && state.pairedUid) {
    const only = new Set((state.listOnly || {})[state.pairedUid] || [])
    const keys = (state.selectedChats || []).filter(chat => Number(chat.lastAt) > 0 && !only.has(C.chatKey(chat))).map(C.chatKey)
    if (keys.length) patch.msgSeen = { ...(state.msgSeen || {}), [state.pairedUid]: pushKeys((state.msgSeen || {})[state.pairedUid], keys, MAX_MSG_SEEN) }
  }
  await save(patch)
})
const migrate = () => locked(async () => {
  const state = await load()
  if (state.migratedTo === MIGRATED) return
  const evidence = C.legacyEvidence(state)
  const patch = { migratedTo: MIGRATED }
  const uid = state.pairedUid || state.observed?.uid || ''
  if (state.deviceToken) {
    const link = await linkOf(state)
    patch.handoffs = { ...(state.handoffs || {}), [link]: { hadLegacy: evidence.hadLegacy, haltReason: evidence.haltReason, done: false } }
    if (evidence.haltReason && !state.activeHalt) patch.activeHalt = { link, reason: evidence.haltReason, haltSeq: null }
  } else if (evidence.hadLegacy) patch.legacyPending = { uid, hadLegacy: true, haltReason: evidence.haltReason }
  await chrome.storage.local.remove(['probe', 'probeRun', 'nameRun'])
  await save({ ...patch, groupNames: { ...IDLE_NAMES }, history: { ...IDLE_HISTORY, uid, eligibleAt: Date.now() + 120000 } })
})

// ── Báo cáo chờ, bàn giao, trạng thái dừng ────────────────────────────────────
const setHaltFrom = async (link, data) => {
  const reason = typeof data?.haltReason === 'string' && /^[a-z0-9-]{1,40}$/.test(data.haltReason) ? data.haltReason : null
  const seq = Number.isSafeInteger(data?.haltSeq) && data.haltSeq >= 0 ? data.haltSeq : null
  await locked(async () => {
    const state = await load()
    if (!state.deviceToken || await linkOf(state) !== link) return
    if (reason && (!state.activeHalt || state.activeHalt.link !== link || (seq !== null && state.activeHalt.haltSeq !== seq))) await save({ activeHalt: { link, reason, haltSeq: seq } })
    else if (!reason && state.activeHalt?.link === link && seq !== null && state.activeHalt.haltSeq !== null && seq !== state.activeHalt.haltSeq) { /* CRM không còn dừng: để người dùng gỡ hoặc `state` quyết định */ }
  })
}
/** Lấy `handoffDone`, dừng hiện hành và việc kết bạn kế của kênh qua GET state. Trả { link, itemId, step } hoặc null. */
const learnActiveState = async () => {
  const state = await load()
  const link = await linkOf(state)
  if (!link) { setFriendRunning(false); return null }
  const { status, data } = await callCrm(state, 'GET', 'active-calls/state')
  if (!await acceptResponse(state, status) || !data) return null
  await locked(async () => {
    const now = await load()
    if (await linkOf(now) !== link) return
    const patch = {}
    if (data.handoffDone === true && now.handoffs?.[link]) patch.handoffs = { ...now.handoffs, [link]: { ...now.handoffs[link], done: true } }
    if (typeof data.haltReason === 'string' && data.haltReason) patch.activeHalt = { link, reason: data.haltReason.slice(0, 40), haltSeq: Number.isSafeInteger(data.haltSeq) ? data.haltSeq : null }
    const quietUntil = typeof data.quietUntil === 'number' ? data.quietUntil : Date.parse(data.quietUntil || '')
    if (Number.isFinite(quietUntil) && quietUntil > Date.now()) {
      patch.waitHandoff = true
      patch.quietUntil = quietUntil
      patch.nextActiveAt = Math.max(now.nextActiveAt || 0, quietUntil)
    } else if (data.quietUntil == null || (Number.isFinite(quietUntil) && quietUntil <= Date.now())) {
      patch.waitHandoff = false
      patch.quietUntil = null
      // CRM may end the quiet period early. Remove only the delay that came
      // from that period; retain ordinary backoff and call pacing.
      // Chỉ gỡ khi CRM đã từng báo quietUntil. Chờ 5 phút sau 409 cho-ban-giao (máy khác chưa bàn giao,
      // state trả quietUntil null) không phải từ thời gian chờ đó, nên giữ nguyên (C4).
      const quietDelayAt = now.quietUntil || 0
      if (now.waitHandoff && quietDelayAt && (now.nextActiveAt || 0) <= quietDelayAt) {
        patch.nextActiveAt = C.nextCallAt(now.callLog, Date.now(), 0, scaledPace())
      }
    }
    if (Object.keys(patch).length) await save(patch)
  })
  await setHaltFrom(link, data)
  if (await linkOf(await load()) !== link) return null
  const step = C.friendStepOf(data)
  setFriendRunning(!!step)
  return step ? { ...step, link } : null
}
/** C3.0: gửi lại handoff và báo cáo chờ của liên kết hiện tại. Trả true khi không còn gì chờ. */
const flushPending = async () => {
  let state = await load()
  const link = await linkOf(state)
  if (!link) return true
  const entry = state.handoffs?.[link]
  if (entry && !entry.done) {
    if ((state.handoffRetryAt || 0) > Date.now()) { scheduleActive(state.handoffRetryAt); return false }
    const { status, data, raw, retryAfter } = await callCrm(state, 'POST', 'active-calls/handoff', { hadLegacy: !!entry.hadLegacy, ...(entry.haltReason ? { haltReason: entry.haltReason } : {}) })
    if (!await acceptResponse(state, status)) return false
    if (status !== 200) {
      const retryAt = Date.now() + C.handoffRetryDelay(raw?.retryAfterMs, retryAfter)
      await locked(async () => {
        const now = await load()
        if (await linkOf(now) === link && now.handoffs?.[link] && !now.handoffs[link].done) await save({ handoffRetryAt: retryAt })
      })
      scheduleActive(retryAt)
      return false
    }
    await locked(async () => {
      const now = await load()
      if (await linkOf(now) === link && now.handoffs?.[link]) await save({ handoffs: { ...now.handoffs, [link]: { ...now.handoffs[link], done: true } }, handoffRetryAt: 0 })
    })
    await setHaltFrom(link, data)
  }
  state = await load()
  const mine = (state.pendingReports || []).filter(r => r.link === link)
  if ((state.pendingReports || []).length !== mine.length) await locked(async () => { const now = await load(); await save({ pendingReports: (now.pendingReports || []).filter(r => r.link === link) }) })
  for (const report of mine) {
    const fresh = await load()
    if (await linkOf(fresh) !== link) return true
    // Mã Zalo không nằm trong báo cáo đã lưu: xét lại ngay trước MỖI lần gửi, kể cả gửi lại (H4). Thiếu mã thì CRM đưa dòng về chờ.
    const peerId = report.itemId && report.friendResult === 'found' ? await friendPeerOf(fresh, report.itemId, link, report.uid) : null
    const { status, data, raw } = await callCrm(fresh, 'POST', 'active-calls/result', {
      nonce: report.nonce, outcome: report.outcome, ...(Number.isSafeInteger(report.errorCode) ? { errorCode: report.errorCode } : {}),
      ...(report.friendResult ? { friendResult: report.friendResult } : {}), ...(peerId ? { peerId } : {}),
    })
    if (!await acceptResponse(fresh, status)) return false
    const reason = raw?.reason
    // 400 cho báo cáo kết bạn: gửi lại cũng không được nhận, giữ lại thì chặn mọi việc khác. CRM tự chốt khi giấy phép hết hạn.
    if (status === 200 || status === 404 || (status === 409 && reason === 'da-co-ket-qua') || (status === 400 && report.itemId)) {
      await locked(async () => {
        const now = await load()
        await save({ pendingReports: (now.pendingReports || []).filter(r => !(r.link === link && r.nonce === report.nonce)) })
        // Còn dùng mã cho bước mời kế tiếp: vừa tìm thấy và CRM đã có mã, hoặc lời mời chưa phát. Còn lại thì bỏ mã.
        if (report.itemId && !(status === 200 && (peerId || report.outcome === 'not-sent'))) await dropFriendUid(report.itemId)
      })
      if (report.itemId) noteFriends()
      await setHaltFrom(link, status === 404 || status === 400 ? null : (data || raw))
    } else return false
  }
  return ((await load()).pendingReports || []).length === 0 && !((await load()).handoffs?.[link] && !(await load()).handoffs[link].done)
}

// ── C4b. Thức dậy: ô activeRun của lần chạy đã chết ───────────────────────────
const wakeRun = () => locked(async () => {
  const state = await load()
  const run = state.activeRun
  if (!run || run.runId === liveRunId) return
  const link = await linkOf(state)
  const same = !!link && link === run.link
  const historyDone = same && run.phase === 'sending' && run.task === 'group-history' && await hasHistoryDone(run.uid, run.nonce)
  const decision = C.wakeRunDecision({ phase: run.phase, sameLink: same, historyDone })
  if (decision === 'release') return save({ activeRun: null })
  if (decision === 'not-sent' || decision === 'done') return save({ activeRun: null, pendingReports: pushReport(state, run, decision), ...(decision === 'done' ? roundGroupDone(state, run) : {}) })
  await save({ activeRun: null, ...(run.task === 'contact-list' ? contactPart(state, { error: 'khong-ro-ket-qua' }) : { ...(C.QUIET_TASKS.has(run.task) ? {} : { activeHalt: { link, reason: 'khong-ro-ket-qua', haltSeq: null } }), ...pressFail(state, run, 'khong-ro-ket-qua') }), pendingReports: pushReport(state, run, 'unknown') })
})

// ── C3. Một lượt chủ động ─────────────────────────────────────────────────────
const stillOwn = (state, run, phase) => state.activeRun?.runId === run.runId && state.activeRun.nonce === run.nonce && state.activeRun.phase === phase
/** Q1: được phát tiếp không? Gọi trong locked. `before` là số lượt (calls) trước khi tăng. */
const q1 = async (state, run, phase, peerUid = null) => {
  if (!stillOwn(state, run, phase) || state.activeRun.cancelled) return false
  if (!state.deviceToken || await linkOf(state) !== run.link || state.pairedUid !== run.uid || state.blocked) return false
  if (state.activeHalt?.link === run.link) return false
  const found = await zaloTabs()
  const docs = await loadTabDocs()
  if (found.length !== 1 || found[0].id !== run.tabId || docs[run.tabId]?.docId !== run.docId) return false
  if (C.isFriendTask(run.task)) return friendReady(state, run, peerUid)
  if (run.task === 'group-members') { const now = await friendHidden(state); return !!now && memberView?.id === run.viewId && !C.isHiddenGroup(now, run.groupId) } // màn đã đóng thì thôi
  const hidden = await loadHidden(run.uid)
  // Lượt nhân viên bấm không theo trần của phần tự động (100 tin, 2 lượt), chỉ cần đợt còn chạy và nhóm vẫn được phép.
  if (run.roundId) {
    if (state.historyRound?.id !== run.roundId || state.historyRound.status !== 'running') return false
    const known = await friendHidden(state)
    return run.task === 'old-messages' ? !!known : String(roundChat(state, known, run.groupId)?.threadId ?? '') === run.crmThreadId
  }
  if (run.oldId) return state.oldChats?.id === run.oldId && state.oldChats.status === 'waiting' && (state.selectedChats || []).length < MAX_CHATS && !!await friendHidden(state)
  if (run.task === 'group-history') {
    if (state.history?.status !== 'running') return false
    const meta = await historyMeta(run.uid)
    const g = meta.groups[run.groupId]
    const chosen = sendableGroupChats(state).find(chat => String(chat.threadId) === run.crmThreadId)
    return !!chosen && !C.isHiddenGroup(hidden, run.groupId) && !g?.done && (meta.counts[run.groupId] || 0) < C.HISTORY_CAP && (g?.calls || 0) < C.HISTORY_MAX_CALLS
  }
  if (run.task === 'contact-list') return true
  return run.ids.every(id => !hidden.has(id) && !C.isHiddenGroup(hidden, id))
}
/** Phần riêng của kết bạn: đã biết danh sách ẩn; bước mời thì mã phải đúng là mã đã đưa cho trang ở `prepare`. */
const friendReady = async (state, run, peerUid) => {
  if (run.task === 'friend-request') return !!peerUid && await friendPeerOf(state, run.itemId, run.link, run.uid) === peerUid
  return !!await friendHidden(state)
}
/** Báo cáo kết bạn chỉ thêm mã dòng, UID đang ghép và kết quả; không có số, lời chào hay mã Zalo của khách. */
const pushReport = (state, run, outcome, errorCode, friendResult) => [...(state.pendingReports || []), {
  link: run.link, nonce: run.nonce, outcome, ...(Number.isSafeInteger(errorCode) ? { errorCode } : {}),
  ...(run.itemId ? { itemId: run.itemId, uid: run.uid, ...(friendResult ? { friendResult } : {}) } : {}),
}]
/** Quyết định mở lượt. `friend` là việc kết bạn CRM vừa trả. Trả { run, peerUid, memberIds } hoặc { at } (chờ tới) hoặc null. Gọi trong locked. */
const openRun = async friend => {
  const state = await load()
  const now = Date.now()
  if (!state.deviceToken || state.blocked || state.migratedTo !== MIGRATED || state.activeRun) return null
  const link = await linkOf(state)
  if (state.activeHalt && state.activeHalt.link !== link) await save({ activeHalt: null })
  else if (state.activeHalt) return null
  const entry = state.handoffs?.[link]
  if (entry && !entry.done) return null
  if ((state.pendingReports || []).length) return null
  await ensureTabs()
  const found = await zaloTabs()
  if (found.length !== 1 || tabs.get(found[0].id) !== state.pairedUid || !await hiddenKnown(state)) return null
  const tabId = found[0].id
  const docId = (await loadTabDocs())[tabId]?.docId
  if (!docId) return null
  const hidden = await loadHidden(state.pairedUid)
  const base = { runId: crypto.randomUUID(), phase: 'preparing', cancelled: false, nonce: crypto.randomUUID(), link, uid: state.pairedUid, tabId, docId, startedAt: now }
  const ids = state.groupNames?.status === 'paused' ? [] : nameCandidates(state, hidden)
  let run = null, peerUid = null, memberIds = []
  const takeMemberTurn = () => {
    memberIds = view.listed ? view.left.slice(0, C.MEMBER_PAGE) : [] // mã người không vào ô activeRun
    run = { ...base, task: 'group-members', groupId: view.groupId, viewId: view.id }
  }
  // Nhân viên đang ngồi chờ danh sách này nên nó đi trước tên nhóm và tin cũ, nhưng nhường lượt kết bạn sắp tới giờ gửi.
  // Chỉ nhường trong khoảng cách 15 giây giữa hai loại lời gọi: lượt cứ lỗi rồi hẹn lại sau 60 giây thì không giữ màn này mãi.
  const view = memberView?.status === 'loading' && memberView.link === link ? memberView : null
  const friendSoon = friend?.link === link && C.friendNextAt({ task: `friend-${friend.step}`, pace: state.friendPace, callLog: state.callLog, retryAt: state.friendRetryAt, now }) <= now + 15000
  if (view) view.yielding = friendSoon
  if (view && C.isHiddenGroup(await friendHidden(state), view.groupId)) dropMembers()
  else if (view && !view.yielding) takeMemberTurn()
  const older = !run && C.oldChatsView(state.oldChats, link, now)?.status === 'waiting' ? state.oldChats : null
  // Đợt lấy tin cũ có thể dài hàng chục phút nên nhường người kết bạn sắp tới giờ; kết bạn chỉ 30 người mỗi ngày nên đợt không bị giữ mãi.
  const round = !run && !older && C.ownRound(state.historyRound, link, state.pairedUid)?.status === 'running' && !friendSoon ? state.historyRound : null
  if (run) { /* đã có việc */ }
  // Nhân viên vừa bấm và đang đợi: đi trước việc tự động, chỉ một lượt.
  else if (older) {
    if ((state.selectedChats || []).length >= MAX_CHATS) { await save({ oldChats: { ...older, status: 'error', reason: 'du-chat', at: now } }); return { at: now + 1000 } } // vừa đủ chỗ trong lúc đợi
    if ((await queueRows()).length > C.QUEUE_ROOM) return null
    const step = C.oldChatsStep(older, link)
    if (!step) { await save({ oldChats: { ...older, status: 'done', added: 0, at: now } }); return { at: now + 1000 } }
    run = { ...base, task: step, oldId: older.id, ...(step === 'old-messages' ? { cursor: older.cursor ?? null } : {}) }
  }
  // Danh sách bạn bè đi trước tên nhóm và tin cũ: chỉ một lời gọi mỗi ngày, mà nhãn "Đã là bạn" cần có sớm.
  else if (C.contactDue(state.contacts, state.pairedUid, now)) run = { ...base, task: 'contact-list' }
  else if (ids.length) run = { ...base, task: 'group-names', ids }
  else if (round) {
    const step = await openRound(state, base, round)
    if (step.at) return step
    run = step.run || null
    if (!run) return null // gửi xong tin đang chờ thì nhịp kế tự chạy
  }
  else if (state.history?.status === 'running' && state.history.uid === state.pairedUid) {
    const queue = await queueRows()
    if (queue.some(row => row.lane === 'history') || queue.length > C.QUEUE_ROOM) return null
    if (onlyFor(state) === null) { await refreshSetup(state, hidden); state.setup = (await load()).setup }
    const picked = await pickGroup(state, state.pairedUid, hidden)
    for (const groupId of picked.duplicates) await putGroupDone(state.pairedUid, groupId, 'trung-ma')
    if (picked.duplicates.length) return { at: now + 1000 }
    if (!picked.next) {
      if (picked.needed === 0 && !state.selectionPending && (picked.finished > 0 || onlyFor(state) !== null)) await save({ history: { ...state.history, status: 'done', reason: 'het-nhom' } })
    } else {
      const g = picked.meta.groups[picked.next.groupId]
      run = { ...base, task: 'group-history', groupId: picked.next.groupId, crmThreadId: picked.next.crmThreadId, cursor: g?.cursor ?? null, isOld: g?.isOld ?? 0 }
    }
  }
  // Đã nhường kết bạn mà lượt này lại thuộc tên nhóm hay tin cũ thì kết bạn chưa chạy được: không nhường nữa.
  if (view?.yielding && run && memberView === view) { view.yielding = false; takeMemberTurn() }
  // Kết bạn chỉ khi tên nhóm và tin cũ không còn việc. Bước mời mà máy này không còn mã Zalo thì tìm lại đúng người đó.
  if (!run && friend?.link === link) {
    // Người chọn từ nhóm: CRM đưa sẵn mã. Mã đang ẩn thì `friendPeerOf` không trả, máy hỏi "tìm" và CRM tự bỏ người đó.
    if (friend.peerId) await chrome.storage.session.set({ friendUids: { ...await loadFriendUids(), [friend.itemId]: { link, uid: state.pairedUid, peerUid: friend.peerId } } })
    peerUid = friend.step === 'request' ? await friendPeerOf(state, friend.itemId, link, state.pairedUid) : null
    run = { ...base, task: peerUid ? 'friend-request' : 'friend-lookup', itemId: friend.itemId, batchId: friend.batchId, ...(peerUid && friend.groupId ? { groupId: friend.groupId } : {}) }
  }
  if (!run) return null
  // Decide whether any work remains before applying the call gap. In
  // particular, the last completed group should move history to `done`
  // immediately; a rate limit applies to the next Zalo request, not to local
  // bookkeeping that confirms there is no next request.
  const gapAt = C.isFriendTask(run.task)
    ? Math.max(C.friendNextAt({ task: run.task, pace: state.friendPace, callLog: state.callLog, retryAt: state.friendRetryAt, now }), state.waitHandoff ? state.nextActiveAt || 0 : 0)
    : C.groupNextAt({ pace: state.friendPace, callLog: state.callLog, nextActiveAt: state.nextActiveAt, now, live: scaledPace() })
  if (run.oldId && gapAt > older.at + C.MORE_WAIT_MS) { await save(morePart(state, run, { status: 'error', reason: 'cho-lau' })); return { at: now + 1000 } } // chắc chắn không kịp thì báo ngay
  if (gapAt > now) return { at: gapAt }
  liveRunId = run.runId
  await save({ activeRun: run })
  return { run, peerUid, memberIds }
}
// ── Nhân viên bấm "Lấy thêm tin cũ" (1.20.0: một đợt cho mọi chat) ──
const roundPart = (state, run, patch) => run.roundId && state.historyRound?.id === run.roundId ? { historyRound: C.settleRound({ ...state.historyRound, at: Date.now(), ...patch }) } : {}
/** Một nhóm đã qua lượt của nó trong đợt này, có tin hay không. */
const roundGroupDone = (state, run, added = 0) => run.roundId && state.historyRound?.id === run.roundId ? roundPart(state, run, { left: state.historyRound.left.filter(id => id !== run.groupId), added: (state.historyRound.added || 0) + added }) : {}
/** Dừng đợt để nhân viên xem; việc còn lại giữ nguyên cho lúc bấm Tiếp tục. */
const roundPause = (state, run, reason) => roundPart(state, run, { status: 'paused', reason })
/** Bỏ phần cá nhân của đợt, vẫn lấy tin nhóm. */
const roundNoPeople = (state, run, reason) => roundPart(state, run, { people: 0, peopleReason: reason })
/** Đã hỏi Zalo mà không được. Nhóm hỏng ra khỏi đợt này: để lại thì Tiếp tục sẽ hỏi đúng nhóm đó trước và dừng mãi một chỗ. */
const roundFail = (state, run, reason) => run.task === 'old-messages' ? roundNoPeople(state, run, reason)
  : roundPart(state, run, { status: 'paused', reason, left: (state.historyRound?.left || []).filter(id => id !== run.groupId), failed: (state.historyRound?.failed || 0) + 1 })
/** Lý do tự hết: giữ đợt và tự thử lại. */
const ROUND_RETRY = new Set(['qua-som', 'dang-chay', 'dang-co-luot', 'het-han', 'nhieu-tab', 'hai-ban', 'ngoai-gio', 'het-han-gio', 'tam-dung', 'cho-ban-giao', 'loi-crm', 'dung-an-toan'])
/** Chưa gọi được Zalo. `pause`: lý do không tự hết. Luôn lùi ít nhất 5 giây để không quay vòng; trần ngày riêng của lô cá nhân không lùi giờ gọi chung. */
const roundWait = (state, run, reason, ms, pause = reason === 'crm-cu' ? reason : null) => {
  if (reason === 'chat-an' && run.groupId) return { ...softDelay(state, 5000), ...roundGroupDone(state, run) } // trang biết nhóm vừa ẩn trước phần nền
  if (ROUND_RETRY.has(reason)) return softDelay(state, Math.max(5000, ms || 0))
  // Máy khác đang hỏi Zalo thì phần nào cũng phải đợi, không riêng gì lô cá nhân.
  if (run.task === 'old-messages' && pause !== 'may-khac-dang-chay') return { ...softDelay(state, 5000), ...roundNoPeople(state, run, reason) }
  return { ...softDelay(state, Math.max(5000, ms || 0)), ...(pause ? roundPause(state, run, pause) : {}) }
}
/** Chat nhóm đúng mã này mà CRM đã nhận và không ẩn; hai chat trùng mã thì không biết gửi vào đâu nên không lấy. */
const roundChat = (state, hidden, groupId) => {
  if (!hidden) return null // chưa biết nhóm nào đang ẩn
  const found = C.isHiddenGroup(hidden, groupId) ? [] : sendableGroupChats(state).filter(chat => C.canonicalGroupId(String(chat.threadId)) === groupId)
  return found.length === 1 ? found[0] : null
}
/** Ô `oldChats` của đúng lần ghép này: chỗ nhớ đã lùi tới tin cá nhân nào, dùng chung với nút Tải thêm chat cũ. */
const ownOldChats = (state, link) => state.oldChats?.link === link && state.oldChats.uid === state.pairedUid ? state.oldChats : { link, uid: state.pairedUid, groups: [] }
/** Lượt kế của đợt: lô cá nhân trước, rồi từng nhóm. Trả { run }, { at } khi vừa bỏ qua hết phần còn lại, hoặc {} khi phải đợi. Gọi trong locked. */
const openRound = async (state, base, round) => {
  const hidden = await friendHidden(state), rows = await queueRows()
  if (!hidden || rows.some(row => row.lane === 'history') || rows.length > C.QUEUE_ROOM) return {}
  const old = ownOldChats(state, base.link)
  if (round.people > 0 && !old.ended) return { run: { ...base, task: 'old-messages', roundId: round.id, cursor: old.cursor ?? null } }
  const { groups } = await historyMeta(state.pairedUid), left = [...round.left]
  // Nhóm vừa bị ẩn, vừa bị gỡ, hoặc phần tự động vừa lấy hết tin: bỏ qua.
  while (left.length && (!roundChat(state, hidden, left[0]) || C.historyEnded(groups[left[0]]))) left.shift()
  if (round.people > 0 || left.length !== round.left.length) await save({ historyRound: C.settleRound({ ...round, ...(round.people > 0 ? { people: 0, peopleTotal: round.asked || 0 } : {}), left, at: Date.now() }) })
  if (!left.length) return { at: Date.now() + 1000 }
  const group = groups[left[0]]
  return { run: { ...base, task: 'group-history', roundId: round.id, groupId: left[0], crmThreadId: String(roundChat(state, hidden, left[0]).threadId), cursor: group?.cursor ?? null, isOld: group?.isOld ?? 0 } }
}
const historyMore = async () => {
  const out = await locked(async () => {
    const state = await load(), link = await linkOf(state), hidden = await friendHidden(state)
    const reason = !link ? 'chua-ghep' : state.activeHalt?.link === link ? 'dang-dung' : !['done', 'skipped'].includes(state.setup?.[state.pairedUid]?.status) ? 'chua-san-sang'
      : !hidden ? 'chua-biet-chat-an' : ''
    if (reason) return { ok: false, reason }
    const own = C.ownRound(state.historyRound, link, state.pairedUid)
    if (own?.status === 'running') return { ok: true } // bấm hai lần vẫn là một đợt
    if (own?.status === 'paused') { await save({ historyRound: { ...own, status: 'running', reason: '', at: Date.now() } }); return { ok: true, wake: true } }
    const left = C.roundGroups({ chats: sendableGroupChats(state), hidden, groups: (await historyMeta(state.pairedUid)).groups }), people = ownOldChats(state, link).ended ? 0 : C.ROUND_PEOPLE
    await save({ historyRound: C.settleRound({ id: crypto.randomUUID(), link, uid: state.pairedUid, status: 'running', reason: '', left, total: left.length, people, peopleTotal: people, asked: 0, failed: 0, peopleReason: '', added: 0, tin: 0, at: Date.now() }) })
    return { ok: true, wake: true }
  })
  announce()
  if (out.wake) wakeFriends()
  return { ok: out.ok, ...(out.reason ? { reason: out.reason } : {}) }
}
const roundPublic = async (state, knowsHidden) => {
  const link = await linkOf(state), view = C.roundView(state.historyRound, link, state.pairedUid)
  if (view?.status !== 'running') return view
  return { ...view, nextCallAt: state.nextActiveAt || 0, wait: state.activeHalt?.link === link ? 'dang-dung' : await tabProblem(state, knowsHidden) }
}
/** Một lô tin cá nhân của đợt. Tin tự vào hàng đợi như mọi sự kiện tin; ở đây chỉ nhớ đã lùi tới đâu. */
const takeRoundPeople = (state, run, got) => {
  if (!got) return roundFail(state, run, 'khac-tai-khoan')
  const old = ownOldChats(state, run.link), next = C.oldChatsNext(old, got), round = state.historyRound, asked = (round?.asked || 0) + 1
  // Zalo trả lô trống thì thôi, kể cả khi chưa chắc đã hết: không hỏi lại một chỗ năm lần.
  const people = next.ended || !got.tin ? 0 : Math.max(0, (round?.people || 0) - 1)
  return { oldChats: { status: 'idle', at: 0, ...old, ...next }, ...roundPart(state, run, { people, asked, ...(people ? {} : { peopleTotal: asked }), tin: (round?.tin || 0) + got.tin }), stats: bump(state.stats, { 'chat-cu_goi': 1, 'chat-cu_tin': got.tin }) }
}
// ── Lần bấm "Tải thêm chat cũ" ──
const morePart = (state, run, patch) => run.oldId && state.oldChats?.id === run.oldId ? { oldChats: { ...state.oldChats, at: Date.now(), ...patch } } : {}
/** Zalo không trả được cho lần bấm này. Danh sách nhóm hỏng thì lần bấm kế sang chat cá nhân, và ngược lại. */
const pressFail = (state, run, reason) => run.roundId ? roundFail(state, run, reason) : morePart(state, run, { status: 'error', reason, ...(run.oldId ? { skipList: run.task === 'group-list' } : {}) })
/** Danh sách nhóm không gọi được trong hôm nay hoặc trong trang này: lần bấm kế sang chat cá nhân, không kẹt ở nhóm. */
const LIST_SKIP = new Set(['khong-co-dia-chi', 'het-han-ngay'])
const MORE_RETRY = new Set(['qua-som', 'dang-chay', 'dang-co-luot', 'het-han', 'nhieu-tab', 'hai-ban'])
/** Chưa gọi được Zalo: lý do tạm thời thì giữ lần bấm và tự thử lại; lý do khác thì báo ngay. Không đụng trạng thái của phần tự động. */
const moreWait = (state, run, reason, ms) => MORE_RETRY.has(reason) ? softDelay(state, Math.max(5000, ms || 0))
  // Hết trần ngày riêng của nút Tải thêm chat cũ: không lùi giờ gọi chung, vì tên nhóm, tin cũ và thành viên nhóm vẫn còn lượt.
  // Nếu thật ra là hết trần chung thì việc kế tiếp tự nhận cùng lý do và tự đợi.
  : { ...(run.oldId && reason === 'het-han-ngay' ? {} : softDelay(state, ms || 0)), ...(run.task === 'group-list' && LIST_SKIP.has(reason) ? pressFail(state, run, reason) : morePart(state, run, { status: 'error', reason })) }
// ── Nhân viên bấm "Tải thêm chat cũ" (1.16.0) ──
// Một lần bấm là đúng một lời gọi: danh sách nhóm trước, rồi từng lô chat cá nhân. Ô `oldChats` nhớ đã tới đâu; ngắt kết nối thì bỏ.
const oldChatsMore = async () => {
  const out = await locked(async () => {
    const state = await load(), link = await linkOf(state), hidden = await friendHidden(state)
    const reason = !link ? 'chua-ghep' : state.activeHalt?.link === link ? 'dang-dung' : !['done', 'skipped'].includes(state.setup?.[state.pairedUid]?.status) ? 'chua-san-sang'
      : !hidden ? 'chua-biet-chat-an' : (state.selectedChats || []).length >= MAX_CHATS ? 'du-chat' : ''
    if (reason) return { ok: false, reason }
    if (C.oldChatsView(state.oldChats, link, Date.now()).status === 'waiting') return { ok: true } // bấm hai lần vẫn là một lượt
    const own = ownOldChats(state, link)
    const step = C.oldChatsStep(own, link)
    if (!step) return { ok: true } // đã hết: nút đang khoá, không hỏi Zalo nữa
    await save({ oldChats: { ...own, id: crypto.randomUUID(), status: 'waiting', part: step === 'group-list' ? 'groups' : 'people', added: 0, reason: '', at: Date.now() } })
    return { ok: true, wake: true }
  })
  announce()
  if (out.wake) wakeFriends()
  return { ok: out.ok, ...(out.reason ? { reason: out.reason } : {}) }
}
const oldPublic = async (state, knowsHidden) => {
  const view = C.oldChatsView(state.oldChats, await linkOf(state), Date.now())
  if (!view) return null
  return { ...view, full: (state.selectedChats || []).length >= MAX_CHATS, ...(view.status === 'waiting' ? { nextCallAt: state.nextActiveAt || 0, wait: await tabProblem(state, knowsHidden) } : {}) }
}
/** Kết quả một lời gọi của nút. Gọi trong `locked`. `known` là khoá các chat đã có ngay trước khi gọi. Trả phần ghi vào kho; `push` là có nhóm mới cần đưa lên CRM. */
const takeOldChats = async (state, run, answer, known) => {
  const count = counts => ({ stats: bump(state.stats, counts) })
  const hidden = await friendHidden(state)
  const got = run.task === 'group-list' ? answer.nhomCu : answer.chatCu
  if (!got || !hidden) return { patch: pressFail(state, run, got ? 'chua-biet-chat-an' : 'khac-tai-khoan') }
  if (run.task === 'old-messages') {
    // Chat mới do sự kiện tin tự thêm vào danh sách; ở đây chỉ đếm để báo cho nhân viên.
    const added = got.ds.filter(threadId => threadId !== run.uid && !C.isHiddenChat(hidden, { threadId, isGroup: false }) && !known.has(C.chatKey({ threadId, isGroup: false }))).length
    return { patch: { ...morePart(state, run, { status: 'done', added, reason: '', ...C.oldChatsNext(state.oldChats, got) }), ...count({ 'chat-cu_goi': 1, 'chat-cu_tin': got.tin, 'chat-cu_moi': added }) } }
  }
  const rows = got.ds.filter(id => C.canonicalGroupId(id) === id && !C.isHiddenGroup(hidden, id)).map(threadId => ({ threadId, isGroup: true }))
  const names = new Map((state.chatDirectory || []).map(chat => [C.chatKey(chat), chat.name]))
  const { chats, added } = C.fillChats(state.selectedChats || [], rows, MAX_CHATS, names, UNNAMED_GROUP)
  if (added.length) await applySelection(chats, { listOnly: { ...(state.listOnly || {}), [run.uid]: pushKeys((state.listOnly || {})[run.uid], added.map(C.chatKey), MAX_LIST_ONLY) } })
  return { push: added.length > 0, patch: { ...morePart(state, run, { status: 'done', added: added.length, reason: '', listed: true, skipList: false, groups: rows.map(row => row.threadId).slice(0, MAX_CHATS) }), ...count({ 'chat-cu_nhom': rows.length, 'chat-cu_nhom-moi': added.length }) } }
}
const releaseRun = async (patch = {}) => save({ activeRun: null, ...patch })
const softDelay = (state, ms) => ({ nextActiveAt: Math.max(state.nextActiveAt || 0, Date.now() + ms) })
/** Xử lý lý do trước phát: lịch sử paused (trừ qua-som/dang-chay), tên nhóm như 1.3. */
const preSendPatch = (state, run, verdict, reason) => {
  if (run.roundId) return roundWait(state, run, reason, verdict.delayMs || 60000, verdict.pause)
  if (run.oldId) return moreWait(state, run, reason, 60000)
  if (run.task === 'group-history') return verdict.pause ? { history: { ...state.history, status: 'paused', reason: verdict.pause } } : softDelay(state, verdict.delayMs || 60000)
  const waiting = ['khong-co-khoa', 'khong-co-dia-chi', 'khong-ro-phien-ban', 'dang-chay', 'qua-som'].includes(reason)
  return { ...softDelay(state, 60000), groupNames: { ...IDLE_NAMES, ...state.groupNames, status: waiting ? 'waiting' : 'paused', reason: C.nameReason(reason) } }
}
/** `peerUid` và nội dung CRM trả (`payload`) chỉ là biến cục bộ, không vào ô activeRun. Trả false khi ô không còn là của lượt này. */
const driveRun = async (run, peerUid = null, memberIds = []) => {
  const friend = C.isFriendTask(run.task), member = run.task === 'group-members', contact = run.task === 'contact-list', press = !!(run.roundId || run.oldId), retry = run.roundId ? roundWait : moreWait
  const common = { type: 'prepare', task: run.task, nonce: run.nonce, uid: run.uid }
  if (contact && (await load()).peopleShare) await pushShare(run.tabId)
  const answer = pageResult(await within(sendTab(run.tabId, run.task === 'group-history' ? { ...common, groupId: run.groupId, cursor: run.cursor, isOld: run.isOld }
    : member ? { ...common, groupId: run.groupId, ids: memberIds } : contact ? common : run.oldId || run.task === 'old-messages' ? { ...common, cursor: run.cursor ?? null }
    : friend ? { ...common, itemId: run.itemId, ...(run.task === 'friend-request' ? { peerUid, ...(run.groupId ? { groupId: run.groupId } : {}) } : {}) } : { ...common, ids: run.ids }), PAGE_PREPARE_MS))
  const reason = answer && answer.phase === 'truoc-phat' ? answer.reason : 'chua-co-hook'
  let state0 = null // liên kết đã kiểm trong khoá; giữ chỗ phải dùng đúng bản này, vì có thể vừa ghép sang CRM khác
  const next = await locked(async () => {
    const state = await load()
    if (!stillOwn(state, run, 'preparing') || await linkOf(state) !== run.link) return 'stale' // không sửa gì
    if (answer?.ok !== true || reason !== 'san-sang') {
      const verdict = C.classifyFire({ phase: 'truoc-phat', reason: C.preReason(reason) })
      await releaseRun(friend ? friendWait(state, C.friendDelay(C.preReason(reason))) : member ? memberPatch(state, run, C.preReason(reason)) : contact ? contactPatch(state, C.preReason(reason)) : preSendPatch(state, run, verdict, C.preReason(reason)))
      return 'stop'
    }
    if (!await q1(state, run, 'preparing', peerUid)) { await releaseRun(friend ? friendWait(state, C.friendDelay('qua-som')) : contact ? contactPatch(state, 'qua-som') : press ? retry(state, run, 'qua-som', 5000) : {}); return 'stop' }
    await save({ activeRun: { ...state.activeRun, phase: 'reserving' } })
    state0 = state
    return 'reserve'
  })
  if (next !== 'reserve') return next !== 'stale'
  // Giữ chỗ ngoài khoá; phản hồi xử lý trong khoá theo bảng C4.
  const reply = await callCrm(state0, 'POST', 'active-calls', { kind: run.task, nonce: run.nonce, ...(friend ? { itemId: run.itemId } : {}) })
  const body = reply.status === 200 ? reply.data : reply.raw
  let before = 0 // mốc nhịp trước lượt này, trả lại nếu cuối cùng không phát
  let rejected = false
  const known = new Set() // chat đã có lúc gọi, để đếm chat mới của nút Tải thêm chat cũ; chỉ ở bộ nhớ
  const fire = await locked(async () => {
    const state = await load()
    if (!stillOwn(state, run, 'reserving') || await linkOf(state) !== run.link) {
      // Không khớp: nếu CRM đã cấp (200), nonce này chắc chắn chưa được giao fire: báo not-sent cho đúng link đã chụp.
      if (reply.status === 200 && validReserve(body) && state.deviceToken && await linkOf(state) === run.link) await save({ pendingReports: pushReport(state, run, 'not-sent') })
      return null
    }
    const ready = reply.status === 200 ? await q1(state, run, 'reserving', peerUid) : false
    const decision = C.reserveDecision(reply.status, body, { task: run.task, cancelled: state.activeRun.cancelled, q1: ready })
    if (decision.kind === 'reauth') { rejected = true; return null }
    if (decision.kind === 'not-sent') {
      // `ready` mà vẫn không phát: CRM trả số hoặc lời chào sai dạng, chờ lâu hơn vì thử lại ngay cũng vậy.
      await releaseRun({ pendingReports: pushReport(state, run, 'not-sent'), ...(friend ? friendWait(state, ready ? 60000 : C.friendDelay('qua-som')) : contact ? contactPatch(state, 'qua-som') : press ? retry(state, run, 'qua-som', 5000) : {}) })
      return null
    }
    if (decision.kind === 'release') {
      const refused = reply.status === 409 && typeof body?.reason === 'string' ? C.crmReason(body.reason) : [400, 404].includes(reply.status) ? 'crm-cu' : 'loi-crm'
      const patch = friend ? friendWait(state, decision.pause ? 60000 : decision.delayMs) : member ? memberPatch(state, run, refused, decision.delayMs) : contact ? contactPatch(state, refused, decision.delayMs) : press ? retry(state, run, decision.halt ? 'dung-an-toan' : reply.status === 200 ? 'qua-som' : refused, decision.delayMs, decision.pause) : softDelay(state, decision.delayMs || 0)
      if (decision.waitHandoff) patch.nextActiveAt = Date.now() + decision.delayMs
      if (decision.pause && !friend && !member && !contact && !press) patch.history = { ...state.history, status: 'paused', reason: decision.pause }
      if (decision.halt) patch.activeHalt = { link: run.link, reason: decision.halt.reason, haltSeq: decision.halt.haltSeq }
      if (reply.status === 200) patch.pendingReports = pushReport(state, run, 'not-sent') // 200 sai dạng: nonce đã được cấp, fire chưa bao giờ gửi
      if (decision.waitHandoff) patch.waitHandoff = true
      await releaseRun(patch)
      if (contact) friendWake = true // chưa gọi Zalo lần nào: làm luôn việc kế, đừng bắt tin cũ và tên nhóm đợi nhịp sau
      return null
    }
    // Đạt: ghi calls, nhật ký, nextActiveAt trước khi gửi (C3.4).
    const at = Date.now()
    // `calls` là số lượt của phần tự động: lượt nhân viên bấm không được tiêu mất.
    if (run.task === 'group-history' && !run.roundId) await incrementCalls(run.uid, run.groupId, run.cursor, run.isOld)
    const log = C.recordCall(state.callLog, at)
    before = state.friendPace?.[C.paceKey(run.task)] || 0
    const patch = { callLog: log, nextActiveAt: C.nextCallAt(log, at, Math.random(), scaledPace()), friendPace: { ...state.friendPace, [C.paceKey(run.task)]: at }, activeRun: { ...state.activeRun, phase: 'sending', ttlMs: decision.ttlMs }, waitHandoff: false }
    if (run.task === 'group-names') {
      patch.groupAskedAt = { ...C.pruneAsked(state.groupAskedAt, at, C.MAX_ASKED - run.ids.length), ...Object.fromEntries(run.ids.map(id => [id, at])) }
      patch.groupNames = { ...IDLE_NAMES, ...state.groupNames, status: 'running', reason: '' }
    }
    if (contact) Object.assign(patch, contactPart(state, { triedAt: at, asked: false, retryAt: 0 })) // ghi trước khi gửi: phần nền chết giữa chừng cũng không hỏi lại trong ngày
    // Dấu phục hồi, ghi cùng lần: đang đồng ý thì danh sách lần này phải tới được CRM.
    const shared = contact ? currentShare(state, run.link) : null
    if (shared !== null) patch.peopleWait = { link: run.link, uid: run.uid, version: shared, nonce: run.nonce, at }
    await save(patch)
    if (run.oldId) for (const chat of state.selectedChats || []) known.add(C.chatKey(chat))
    // Xác nhận tab lần cuối, ngay trước khi gửi fire.
    const tabsNow = await zaloTabs()
    const docs = await loadTabDocs()
    if (tabsNow.length !== 1 || tabsNow[0].id !== run.tabId || docs[run.tabId]?.docId !== run.docId || (friend && !await friendReady(await load(), run, peerUid))) {
      const cur = await load()
      await releaseRun({ pendingReports: pushReport(cur, run, 'not-sent'), friendPace: C.paceAfter(cur.friendPace, run.task, before, { phase: 'truoc-phat' }, 0), ...(friend ? friendWait(cur, C.friendDelay('qua-som')) : contact ? { ...contactPart(cur, { asked: true, retryAt: at + 60000 }), ...dropWait(cur, run.nonce) } : {}), ...(run.task === 'group-names' ? { groupNames: { ...IDLE_NAMES, ...cur.groupNames, status: 'idle' } } : {}) })
      return null
    }
    return { ttlMs: decision.ttlMs, ...decision.payload }
  })
  if (rejected) await acceptResponse(state0, 401) // hàm này tự xếp hàng vào `locked`, gọi bên trong thì hai bên chờ nhau mãi
  announce()
  // Kết bạn chạy tiếp ngay trong vòng của runActive, vòng đó tự gửi báo cáo chờ; gửi thêm ở đây sẽ thành hai lần.
  if (!fire) { if (!friend) flushPending().catch(() => {}); return true }
  const result = pageResult(await within(sendTab(run.tabId, { type: 'fire', nonce: run.nonce, expectDocId: run.docId, ...fire }), PAGE_FIRE_MS))
  await finalizeRun(run, result, before, memberIds, known)
  return true
}
const validReserve = body => C.validTtl(body?.ttlMs)
/** Q2, Q3 và bảng C3.5. */
const finalizeRun = async (run, answer, before = 0, memberIds = [], known = new Set()) => {
  const receivedAt = Date.now()
  const friend = C.isFriendTask(run.task)
  const verdict = friend ? C.classifyFriend(run.task, answer) : C.classifyFire(answer)
  let friendsChanged = false, pushChats = false, list = null
  await locked(async () => {
    const state = await load()
    if (!stillOwn(state, run, 'sending')) return // Q2: không thuộc lượt đang chờ
    const link = await linkOf(state)
    const friendPace = C.paceAfter(state.friendPace, run.task, before, answer, receivedAt)
    if (!link || link !== run.link) { await releaseRun({ friendPace, ...dropWait(state, run.nonce) }); return } // liên kết đã đổi: chỉ giữ nhịp của trình duyệt, CRM cũ tự expired
    const patch = { friendPace, pendingReports: pushReport(state, run, verdict.outcome, verdict.errorCode, verdict.friendResult), ...dropWait(state, run.nonce) }
    // Danh sách bạn bè chỉ để hiện nhãn: Zalo báo lỗi thì ghi lại và đợi hôm sau, không dừng mọi việc khác. Nút Tải thêm chat cũ cũng chỉ báo ở nút.
    if (verdict.halt && !C.QUIET_TASKS.has(run.task)) patch.activeHalt = { link, reason: verdict.halt, haltSeq: null }
    if (friend) {
      if (verdict.outcome === 'not-sent') Object.assign(patch, friendWait(state, C.friendDelay(answer?.reason)))
      // Trang chỉ kèm mã khi đã biết danh sách ẩn. Mã đang ẩn thì không giữ; `friendPeerOf` xét lại ở mỗi lần dùng.
      const entry = { link, uid: run.uid, peerUid: answer?.peerUid }
      if (verdict.friendResult === 'found' && C.friendPeer(entry, { link, uid: run.uid, hidden: new Set([...await loadHidden(run.uid), ...(hiddenLatest.get(run.uid) || [])]) })) {
        await chrome.storage.session.set({ friendUids: { ...await loadFriendUids(), [run.itemId]: entry } })
      }
      // Zalo báo người này đã là bạn: nhớ luôn, không đợi danh sách ngày mai.
      const met = verdict.friendResult === 'friend' ? (await loadFriendUids())[run.itemId]?.peerUid : ''
      if (met && await learnFriends(state, [{ id: met, friend: true }])) friendsChanged = true
    } else if (run.task === 'contact-list') {
      if (verdict.outcome === 'not-sent') Object.assign(patch, contactPart(state, { asked: true, retryAt: Date.now() + 60000 }))
      else if (verdict.outcome !== 'done') Object.assign(patch, contactPart(state, { error: verdict.halt }))
      else if (!answer.banBe) Object.assign(patch, contactPart(state, { error: 'khac-tai-khoan' }))
      else {
        const hidden = await loadHidden(run.uid)
        const ids = answer.banBe.ds.filter(id => C.validPeerUid(id) && id !== run.uid && !hidden.has(id) && !C.isHiddenGroup(hidden, id))
        Object.assign(patch, contactPart(state, { at: receivedAt, full: answer.banBe.du === true && ids.length === answer.banBe.ds.length, error: '' }), bookPart(run.uid, ids, []))
        friendsChanged = true
        // Tên, ảnh chỉ nhận khi trang đọc đúng phiên bản đang đồng ý; lọc lại từng dòng vì script trong tab giả được.
        const { nguoi, phienBan, cat } = answer.banBe
        const version = currentShare(state, link)
        if (version !== null && phienBan === version && Array.isArray(nguoi)) {
          list = heldList = { link, uid: run.uid, version, nonce: run.nonce, people: C.cleanFriendRows(nguoi, run.uid), cut: cat === true || nguoi.length > C.PEOPLE_MAX }
          patch.peopleWait = { link, uid: run.uid, version, nonce: run.nonce, at: receivedAt }
        } else if (version !== null && answer.banBe.ds.length && state.peopleWait?.nonce === run.nonce && !contactsOf(state).asked) {
          // Đang đồng ý mà trang không đưa tên (chưa nhận lựa chọn, hay đọc theo phiên bản khác): đọc lại sau. Zalo trả 0 dòng thì giữ lịch cũ.
          Object.assign(patch.contacts, { asked: true, askedFor: '', retryAt: receivedAt + PEOPLE_AGAIN_MS })
        }
      }
    } else if (run.oldId || run.task === 'old-messages') {
      if (verdict.outcome === 'not-sent') Object.assign(patch, (run.roundId ? roundWait : moreWait)(state, run, answer?.reason, verdict.delayMs, verdict.pause))
      else if (verdict.outcome !== 'done') {
        // Trang nói rõ hơn "không rõ kết quả" (mất mạng, không giải mã được…) thì báo đúng lý do đó.
        const why = verdict.outcome === 'zalo-error' ? verdict.halt : C.nameReason(answer?.reason || 'khong-ro-ket-qua')
        Object.assign(patch, pressFail(state, run, ['khac', 'khong-ro'].includes(why) ? 'khong-ro-ket-qua' : why), { stats: bump(state.stats, { [`chat-cu_loi_${why}`]: 1 }) })
      } else if (run.roundId) Object.assign(patch, takeRoundPeople(state, run, answer.chatCu))
      else {
        const taken = await takeOldChats(state, run, answer, known)
        Object.assign(patch, taken.patch); pushChats = !!taken.push
      }
    } else if (run.task === 'group-members') {
      if (memberView?.id === run.viewId && C.isHiddenGroup(await latestHidden(run.uid), memberView.groupId)) dropMembers()
      else if (verdict.outcome === 'not-sent') Object.assign(patch, memberPatch(state, run, answer?.reason, verdict.delayMs))
      else if (verdict.outcome !== 'done') memberFail(run, verdict.halt)
      else if (memberView?.id === run.viewId) takeMembers(memberView, C.cleanMembers(answer.nguoiNhom), memberIds) // màn đã đóng: bỏ kết quả
    } else if (run.task === 'group-history') {
      if (verdict.outcome === 'done') {
        const hidden = await loadHidden(run.uid)
        const chosen = sendableGroupChats(state).some(chat => String(chat.threadId) === run.crmThreadId)
        const writeOk = state.pairedUid === run.uid && chosen && !C.isHiddenGroup(hidden, run.groupId) && !await hasHistoryDone(run.uid, run.nonce)
        const page = { next: typeof answer.next === 'string' ? answer.next : null, hasMore: answer.hasMore === 1 ? 1 : 0, isOld: answer.isOld === 1 ? 1 : 0, count: Number.isSafeInteger(answer.count) ? answer.count : 0, endCode: Number.isSafeInteger(answer.errorCode) ? answer.errorCode : 0 }
        const shared = currentShare(state, link)
        const messages = (Array.isArray(answer.messages) ? answer.messages : []).slice(0, C.HISTORY_PAGE).map(message => shared === null ? noPhoto(message) : message)
        const out = await recordHistoryPage(run, page, messages, hidden, writeOk)
        const h = { ...(state.history || IDLE_HISTORY) }
        if (out && !out.already) {
          h.tinVuotMuc = (h.tinVuotMuc || 0) + (out.plan.overCap || 0)
          if (out.abort) h.tinBoDoDay = (h.tinBoDoDay || 0) + (out.plan.group.boTrang || 0)
          if (!writeOk || out.abort) h.tinBoQua = (h.tinBoQua || 0) + (messages.length)
        }
        patch.history = h
        // Hàng đợi đầy hay nhóm vừa bị gỡ thì đợt bỏ qua nhóm này; con trỏ còn đó cho lần bấm sau.
        Object.assign(patch, roundGroupDone(state, run, out?.plan && !out.abort ? out.plan.puts.filter(row => row.type !== 'recall').length : 0))
        if (page.endCode) patch.stats = bump(state.stats, { [`tin-cu-het_${page.endCode}`]: 1 }) // Zalo trả "hết tin" bằng mã
      } else if (run.roundId) Object.assign(patch, verdict.outcome === 'not-sent' ? roundWait(state, run, answer?.reason, verdict.delayMs, verdict.pause) : roundFail(state, run, verdict.halt))
      else if (verdict.pause) patch.history = { ...state.history, status: 'paused', reason: verdict.pause }
      else if (verdict.outcome === 'not-sent') Object.assign(patch, softDelay(state, verdict.delayMs))
    } else {
      const base = { ...IDLE_NAMES, ...state.groupNames }
      const members = verdict.outcome === 'done' ? C.cleanMemberRows(answer.thanhVien) : []
      if (members.length) noteSync(d => ({ ...d, thanhVien: C.cleanMemberRows([...(d.thanhVien || []), ...members]) }))
      if (verdict.outcome === 'done') patch.groupNames = { ...base, status: 'idle', reason: '', asks: base.asks + 1, names: base.names + (Number.isSafeInteger(answer.count) ? Math.min(answer.count, C.NAME_BATCH) : 0) }
      else if (verdict.outcome === 'not-sent') patch.groupNames = { ...base, status: 'waiting', reason: C.nameReason(answer?.reason) }
      else patch.groupNames = { ...base, status: 'paused', reason: verdict.outcome === 'zalo-error' ? C.nameReason(`loi-zalo-${verdict.errorCode}`) : 'khong-ro-ket-qua' }
    }
    await releaseRun(patch)
  })
  if (list) sendPeople(list).catch(() => {}) // không đợi: thử lại kéo dài hàng chục giây
  if (friendsChanged) announceFriends().catch(() => {})
  announce()
  if (pushChats) pushSelection().then(drain).catch(() => {}) // không đợi: báo kết quả cho CRM trước
  await flushPending().catch(() => {})
  // A successful history page may have just written durable rows to IndexedDB.
  // Wake the passive sender now; `activeSoon()` only schedules the next active
  // call and must not leave history rows waiting for the next heartbeat.
  if (run.task === 'group-history' && verdict.outcome === 'done') sendSoon()
  if (!friend) activeSoon()
}

/** Danh sách 15 còn chỗ và có thêm nhóm: bổ sung, rồi chạy tiếp nếu lịch sử đã dừng vì hết nhóm. Đang tạm dừng hay dừng an toàn thì không tự chạy. */
const extendHistory = () => locked(async () => {
  const state = await load()
  const link = await linkOf(state), entry = state.setup?.[state.pairedUid]
  if (!link || !Array.isArray(entry?.groups) || state.selectionPending || state.history?.uid !== state.pairedUid) return
  const hidden = await loadHidden(state.pairedUid)
  const groups = setupGroups(state, hidden, entry.groups)
  const patch = groups.length === entry.groups.length ? {} : { setup: { ...state.setup, [state.pairedUid]: { ...entry, groups } } }
  const { history, activeHalt } = state
  if (history.status === 'done' && history.reason === 'het-nhom' && activeHalt?.link !== link && (await pickGroup({ ...state, ...patch }, state.pairedUid, hidden)).needed > 0) patch.history = { ...history, status: 'running', reason: '' }
  if (Object.keys(patch).length) await save(patch)
})
const autoStart = () => locked(async () => {
  const state = await load()
  const link = await linkOf(state)
  if (!link || state.migratedTo !== MIGRATED || state.history?.status !== 'idle' || state.activeHalt?.link === link || !state.handoffs?.[link]?.done) return
  if (Date.now() >= (state.history.eligibleAt || 0)) {
    const setup = { ...(state.setup || {}) }
    const entry = { ...(setup[state.pairedUid] || { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 }) }
    entry.groups = setupGroups(state, await loadHidden(state.pairedUid), entry.groups)
    setup[state.pairedUid] = entry
    await save({ setup, history: { ...state.history, uid: state.pairedUid, status: 'running', reason: '' } })
  }
})
/** Trả true khi nên chọn việc tiếp ngay (vừa xong một bước kết bạn): bước mời đi liền sau bước tìm, không chờ 3 giây. */
const activeStep = async () => {
  await ensureRestore()
  await migrateSeen()
  await migrate()
  await recoverPeople()
  await wakeRun()
  await autoStart()
  await extendHistory()
  const pending = await flushPending()
  // State có thể đổi do admin thu hồi máy cũ hoặc một thiết bị khác đặt dừng.
  // Đồng bộ trước khi mở lượt để quietUntil/haltReason chặn cục bộ, không chờ xin permit.
  const linked = await load()
  const next = linked.deviceToken ? await learnActiveState() : null
  if (!pending) {
    // Kết quả kết bạn chưa tới được CRM: thử lại sớm, vì quá hạn thì CRM coi là không rõ và dừng cả lượt.
    if ((await load()).pendingReports?.some(report => report.itemId)) scheduleActive(Date.now() + 10000)
    return false
  }
  const plan = await locked(() => openRun(next))
  if (!plan) return false
  if (plan.at) { scheduleActive(plan.at); return false }
  // Giữ chỗ của trang từ trước prepare tới hết finalizeRun, để gửi tin không chen vào giữa cặp.
  const release = await pageTurn.acquire('other')
  let own
  try { own = await driveRun(plan.run, plan.peerUid, plan.memberIds) } finally { release() }
  if (C.isFriendTask(plan.run.task)) return own
  const state = await load()
  if (state.nextActiveAt) scheduleActive(state.nextActiveAt)
  return false
}
const runActive = async () => {
  if (activeBusy) return
  activeBusy = true
  // Mỗi vòng kết bạn đều kết thúc bằng một lời gọi thật hoặc một mốc chờ ít nhất 1 giây, nên vòng lặp luôn dừng ở `plan.at`.
  try { do friendWake = false; while (await activeStep() || friendWake) } catch { /* nhịp sau thử lại */ } finally { activeBusy = false; announce() }
}

// ── Lệnh của popup ────────────────────────────────────────────────────────────
// Một cặp nút cho cả phần tự động lẫn đợt nhân viên bấm. Phần tự động đã xong thì không đánh dấu tạm dừng vì đợt.
const historyPause = () => locked(async () => {
  const state = await load()
  const round = C.ownRound(state.historyRound, await linkOf(state), state.pairedUid), running = round?.status === 'running'
  const patch = {
    ...(running ? { historyRound: { ...round, status: 'paused', reason: 'nguoi-dung', at: Date.now() } } : {}),
    ...(running && state.history?.status === 'done' ? {} : { history: { ...(state.history || IDLE_HISTORY), status: 'paused', reason: 'nguoi-dung' } }),
  }
  if (state.activeRun && !state.activeRun.oldId && !C.isFriendTask(state.activeRun.task) && ['preparing', 'reserving'].includes(state.activeRun.phase)) patch.activeRun = { ...state.activeRun, cancelled: true }
  await save(patch)
  announce()
  return { ok: true }
})
const historyResume = () => locked(async () => {
  const state = await load()
  const link = await linkOf(state)
  if (!link) return { ok: false, reason: 'chua-ghep' }
  if (state.activeHalt?.link === link) return { ok: false, reason: 'dang-dung' }
  const round = C.ownRound(state.historyRound, link, state.pairedUid)
  await save({
    ...(state.history?.status === 'paused' ? { history: { ...state.history, status: 'running', reason: '' } } : {}),
    ...(round?.status === 'paused' ? { historyRound: { ...round, status: 'running', reason: '', at: Date.now() } } : {}),
  })
  announce()
  activeSoon()
  return { ok: true }
})
const haltClear = async ({ link, haltSeq }) => {
  const step1 = await locked(async () => {
    const state = await load()
    const cur = await linkOf(state)
    if (!state.activeHalt || state.activeHalt.link !== link || cur !== link || state.activeHalt.haltSeq !== haltSeq || !Number.isSafeInteger(haltSeq)) return null
    return state
  })
  if (!step1) { announce(); return { ok: false, reason: 'dung-moi' } }
  const { status, raw } = await callCrm(step1, 'POST', 'active-calls/halt/clear', { haltSeq })
  if (!await acceptResponse(step1, status)) return { ok: false, reason: 'ket-noi' }
  const out = await locked(async () => {
    const state = await load()
    if (await linkOf(state) !== link || state.activeHalt?.link !== link || state.activeHalt.haltSeq !== haltSeq) return { ok: false, reason: 'dung-moi' }
    if (status === 200) { await save({ activeHalt: null }); return { ok: true } }
    if (status === 409 && raw?.reason === 'dung-moi') { await save({ activeHalt: { link, reason: String(raw.haltReason || 'khong-ro-ket-qua').slice(0, 40), haltSeq: Number.isSafeInteger(raw.haltSeq) ? raw.haltSeq : null } }); return { ok: false, reason: 'dung-moi' } }
    if (status === 409 && raw?.reason === 'khong-dung') { await save({ activeHalt: null }); return { ok: true } }
    return { ok: false, reason: raw?.reason || 'loi' }
  })
  announce()
  if (out.ok) activeSoon()
  return out
}
// Người dùng bấm "Thử lấy tên nhóm": bỏ trạng thái dừng và danh sách đã hỏi, rồi hỏi tiếp theo đúng giới hạn tốc độ.
const retryNames = () => locked(async () => {
  const state = await load()
  if (!state.deviceToken) return { ok: false, reason: 'chua-ghep' }
  if (state.activeHalt) return { ok: false, reason: 'dang-dung' }
  if (state.activeRun) return { ok: false, reason: 'dang-chay' }
  await save({ groupNames: { ...IDLE_NAMES, ...state.groupNames, status: 'idle', reason: '' }, groupAskedAt: {} })
  announce()
  activeSoon()
  return { ok: true }
})
// ── Báo kỹ thuật: chỉ số đếm, không có mã nhóm hay tên nào ──────────────────────
const nameReport = async state => ({
  status: state.groupNames?.status || 'idle', reason: state.groupNames?.reason || '',
  soNhomChuaTen: nameCandidates({ ...state, groupAskedAt: {} }, await loadHidden(ownerUid(state)), Infinity).length,
  soLanHoi: state.groupNames?.asks || 0, soTenNhanDuoc: state.groupNames?.names || 0,
})
const historyReport = async state => {
  const uid = state.pairedUid || ''
  const link = await linkOf(state)
  const meta = uid ? await historyMeta(uid) : { groups: {}, counts: {} }
  const hidden = await loadHidden(ownerUid(state))
  const picked = uid ? C.pickHistoryGroup({ chats: sendableGroupChats(state), hidden, groups: meta.groups, counts: meta.counts, only: shownGroups(state, hidden) }) : { needed: 0, finished: 0 }
  const halt = link && state.activeHalt?.link === link ? state.activeHalt.reason : ''
  const history = state.history || IDLE_HISTORY
  await ensureTabs()
  const readiness = await askReadiness()
  return C.lichSuReport({
    trangThai: history.status, lyDo: halt || history.reason || '', dungChung: !!halt,
    soNhomCan: picked.needed + picked.finished, soNhomXong: picked.finished,
    soLuot: Object.values(meta.groups).filter(g => !C.isHiddenGroup(hidden, g.groupId)).reduce((sum, g) => sum + (g.calls || 0), 0), tinDaNhan: historyMessages(meta.counts, hidden),
    tinVuotMuc: history.tinVuotMuc || 0, tinBoDoDay: history.tinBoDoDay || 0, baoCaoCho: (state.pendingReports || []).length, ...readiness,
  })
}
/** Các cờ coImei, coMaTrongKho và coDiaChiLichSu, lấy qua dry run của hook (không gọi mạng). */
const askReadiness = async () => {
  const state = await load()
  const tab = [...tabs].find(([, uid]) => uid === state.pairedUid)?.[0]
  if (tab === undefined) return {}
  const answer = await sendTab(tab, { type: 'request-group-names', dryRun: true })
  return { coImei: answer?.coImei === true, coMaTrongKho: answer?.coMaTrongKho === true, coDiaChiLichSu: answer?.coDiaChiLichSu === true }
}
/** Vì sao chưa nhận ra tài khoản, cho báo cáo kỹ thuật: chỉ có/không và từ trong danh sách cố định, không UID, mã trang hay địa chỉ. */
const accountReport = async state => {
  const docs = await loadTabDocs()
  const found = await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])
  return {
    daGhep: !!state.deviceToken, coQuyenZalo: await zaloAllowed(), thieu: await missingAccountReason(state), soTab: found.length,
    tab: await Promise.all(found.slice(0, 5).map(async tab => {
      const answer = await within(sendTab(tab.id, { type: 'probe' }), PROBE_MS)
      const current = docMem.has(tab.id) ? docMem.get(tab.id) : docs[tab.id]?.docId
      return {
        taiXong: tab.status === 'complete', cauNoi: !!answer, hook: answer?.hookReady === true, trangCoTaiKhoan: !!answer?.uid, nenCoTaiKhoan: !!tabs.get(tab.id),
        maTrang: current === undefined ? 'chua-co' : current === '' ? 'da-bo' : !answer ? 'khong-ro' : answer.docId !== current ? 'khac' : 'dung',
      }
    })),
  }
}
const technicalReport = async () => {
  await ensureTabs()
  const state = await load()
  const hidden = await loadHidden(ownerUid(state))
  return {
    nhanTaiKhoan: await accountReport(state),
    phienBan: chrome.runtime.getManifest().version, trangThai: statusOf(state, await hiddenKnown(state)), daThayDangNhap: !!state.observed?.fromLogin, daThayTen: !!state.observed && state.observed.name !== 'Tài khoản Zalo',
    soTabZalo: tabs.size, soChatTrongDanhSach: (state.chatDirectory || []).length, soChatCoAnh: (state.selectedChats || []).filter(chat => chat.avatar).length, soChatDaChon: (state.selectedChats || []).length, soChatAn: hidden.size,
    dangCho: await readStore('queue', 'count'), daBo: state.dropped || 0, loiMang: state.netError || '', soLanLoiLienTiep: state.failures || 0,
    setup: state.deviceToken && state.setup?.[state.pairedUid] ? { status: state.setup[state.pairedUid].status, nhom: state.setup[state.pairedUid].groups?.filter(id => !C.isHiddenGroup(hidden, id)).length ?? null, xong: (await historyPublic(state)).groupsDone, synced: !!state.setup[state.pairedUid].syncedAt } : null,
    lichSu: await historyReport(state), tenNhom: await nameReport(state), thayKhoaPhien: !!(await chrome.storage.session.get('thayKhoaPhien')).thayKhoaPhien,
    soDem: Object.fromEntries(Object.entries(state.stats || {}).sort(([a], [b]) => a.localeCompare(b))),
    // Đưa bạn bè lên CRM: chỉ lựa chọn, số đếm và mã lỗi.
    ...(state.peopleShare ? { chiaSe: { luaChon: state.peopleShare.choice, choTat: !!state.peopleOff?.[C.offKey(state.crmOrigin, state.pairedUid)], coTen: state.peopleSent?.coTen || 0, coAnh: state.peopleSent?.coAnh || 0, loi: state.peopleSent?.error || '' } } : {}),
    dongBo: await syncReport(state), banBe: state.deviceToken ? { soNguoi: friendBook(state).yes.size, daCoDanhSach: friendBook(state).full, loi: C.nameReason(contactsOf(state).error || ''), dangCho: !!contactsOf(state).asked } : null,
    xemThanhVien: memberView && { trangThai: memberView.status, lyDo: MEMBER_REASONS.has(memberView.reason) ? memberView.reason : C.nameReason(memberView.reason), soNguoi: memberView.people.size, chuaCoTen: memberView.left.length, thieu: memberView.partial }, // chỉ số lượng
    ...await ZaloCrmPort.report(),
  }
}
/** Công cụ đo đồng bộ ban đầu: mốc thời gian (giây/mili giây) và dạng gói trang đã đọc (chỉ tên trường an toàn, số lượng), tên kho IndexedDB của trang kèm số dòng. */
const syncReport = async state => {
  const { dongBo: d = {} } = await chrome.storage.session.get('dongBo')
  const seconds = (from, to) => Number.isSafeInteger(from) && Number.isSafeInteger(to) && to >= from ? Math.round((to - from) / 1000) : null
  const owner = ownerUid(state)
  const tab = [...tabs].find(([, uid]) => uid && uid === owner)?.[0] ?? [...tabs.keys()].find(id => !silentTabs.has(id))
  const shapes = tab === undefined ? null : await within(sendTab(tab, { type: 'shape-report' }), PROBE_MS)
  const cleaned = C.cleanShapes(shapes?.hinhGoi)
  const records = C.cleanRecordRows(shapes?.banGhiKho)
  const panel = C.cleanPanelProbe(shapes?.bangBen)
  return {
    bangBen: panel.value, bangBenKhac: panel.dropped, thanhVien: C.cleanMemberRows(d.thanhVien),
    ghepCachDayGiay: seconds(d.ghepLuc, Date.now()), chatDauSauGhepGiay: seconds(d.ghepLuc, d.chatDau), tinDauSauGhepGiay: seconds(d.ghepLuc, d.tinDau),
    choDanhSachAnMs: (d.an || []).filter(Number.isSafeInteger), treTinMoi: C.latencySummary(d.treGui), treTuZalo: C.latencySummary(d.treZalo),
    hinhGoi: cleaned.rows, hinhGoiKhac: (Number.isSafeInteger(shapes?.khac) && shapes.khac >= 0 ? shapes.khac : 0) + cleaned.dropped, khoTrang: C.cleanStores(shapes?.khoTrang),
    banGhiKho: records.rows, banGhiKhoKhac: records.dropped, truongTin: C.cleanFieldRows(shapes?.truongTin), dsHoiThoai: C.cleanListReport(d.dsHoiThoai),
    choAnSauHookMs: (d.anSauHook || []).filter(Number.isSafeInteger), choAnSauDangNhapMs: (d.anSauDangNhap || []).filter(Number.isSafeInteger), taiLaiAnCham: Number.isSafeInteger(d.taiLaiAnCham) && d.taiLaiAnCham >= 0 ? d.taiLaiAnCham : 0,
  }
}

// ── Kết nối một nút (kế hoạch 16/12/2026, mục A, B, C) ──────────────────────────────
// Cổng `externally_connectable` từ trang CRM. Chỉ nhận trang trên đúng origin trong danh sách, khung chính, đúng tên cổng.
// Cổng chỉ mang trạng thái, tên Zalo (đã bỏ dãy số), challenge và token một lần; không UID, không mã thiết bị (K7, K8).
const crmPorts = new Set()
let connectLive = false // có luồng đang chạy: sự kiện trang và tab thì đẩy luồng đi tiếp
let pairingInFlight = null // id luồng đang đổi token; phần nền ngủ dậy giữa chừng thì xin token lại
const readFlow = async () => (await chrome.storage.session.get('connectFlow')).connectFlow || null
const writeFlow = async flow => {
  connectLive = C.connectActive(flow)
  await chrome.storage.session.set({ connectFlow: flow })
  if (connectLive) chrome.alarms.create('connect-flow', { periodInMinutes: 0.5 }).catch(() => {})
  else chrome.alarms.clear('connect-flow').catch(() => {})
  announce()
}
const postPort = (entry, message) => { try { entry.port.postMessage(message); return true } catch { return false } }
chrome.runtime.onConnectExternal.addListener(port => {
  if (!C.isAllowedCrmSender(port.sender, ORIGINS, port.name)) { try { port.disconnect() } catch { /* đã đứt */ } return }
  const entry = { port, origin: port.sender.origin, tabId: port.sender.tab.id, hello: false, canPair: false, waits: new Map() }
  crmPorts.add(entry)
  port.onMessage.addListener(raw => {
    const message = C.readPortMessage(raw)
    if (!message) return
    if (message.type === 'hello') {
      entry.hello = true
      entry.canPair = message.canPair
      announce()
      advanceSoon()
      refreshPanelAuth(entry).catch(() => {})
      return
    }
    if (message.type === 'panel-clear') {
      load().then(state => { if (entry.origin === state.crmOrigin) return clearPanelAuth() }).catch(() => {})
      return
    }
    // Trả lời cho yêu cầu không do phần nền mở (requestId lạ) thì bỏ (T5).
    const wait = entry.waits.get(message.requestId)
    if (wait) { entry.waits.delete(message.requestId); wait(message) }
  })
  port.onDisconnect.addListener(() => {
    crmPorts.delete(entry)
    for (const wait of entry.waits.values()) wait(null)
    entry.waits.clear()
    announce()
    advanceSoon()
  })
  postPort(entry, C.portMessage('ready'))
})
/** Cổng dùng được. Tab CRM vừa được ra lệnh tải lại thì cổng của trang cũ bị bỏ qua trong `crmStaleMs`. */
const portsSeen = () => [...crmPorts].filter(entry => entry.hello && !(entry.staleUntil > Date.now()))
/** Cấp thẻ cho bảng bên, chỉ khi từ lúc xin (`epoch`) chưa có ai xoá thẻ và vẫn đúng liên kết đó. */
const grantPanelAuth = (auth, state, epoch) => panelWrite(async () => {
  if (epoch !== panelEpoch) return
  const current = await load()
  if (epoch !== panelEpoch || !sameLink(current, state)) return
  await chrome.storage.session.set({ panelAuth: auth })
  if (epoch !== panelEpoch) return
  for (const id of new Set([...tabs.keys(), ...panelUids.keys(), ...tabQueue.keys(), ...tabSeq.keys()])) panelEvent(id, () => {}).catch(() => {})
  noteFriends() // có thể là người khác đăng nhập: màn Kết bạn đọc lại
})
const refreshPanelAuth = async entry => {
  if (panelRequesting || !entry?.hello) return
  panelRequesting = true
  const epoch = panelEpoch
  try {
    const state = await load()
    if (!state.deviceToken || entry.origin !== state.crmOrigin) return
    const { panelAuth } = await chrome.storage.session.get('panelAuth')
    const expiry = typeof panelAuth?.expiresAt === 'string' ? Date.parse(panelAuth.expiresAt) : panelAuth?.expiresAt
    const issued = typeof panelAuth?.issuedAt === 'string' ? Date.parse(panelAuth.issuedAt) : panelAuth?.issuedAt
    if (panelAuth?.token && panelAuth.origin === entry.origin && issued > Date.now() - 55 * 60000 && expiry > Date.now() + 10 * 60000) return
    const verifier = C.makeVerifier()
    const challenge = await C.challengeOf(verifier)
    if (epoch !== panelEpoch) return
    const requestId = C.makeRequestId()
    const answer = await new Promise(resolve => {
      const timer = setTimeout(() => { entry.waits.delete(requestId); resolve(null) }, C.CONNECT_LIMITS.crmCallMs)
      entry.waits.set(requestId, message => { clearTimeout(timer); resolve(message) })
      if (!postPort(entry, C.portMessage('panel-request', { requestId, challenge }))) { clearTimeout(timer); entry.waits.delete(requestId); resolve(null) }
    })
    if (answer?.type !== 'panel-grant' || epoch !== panelEpoch) return
    const result = await callCrm(state, 'POST', 'panel/token', { grant: answer.grant, verifier }, C.CONNECT_LIMITS.crmCallMs)
    const data = result.data
    if (result.status !== 200 || typeof data?.panelToken !== 'string' || !data.panelToken || !data.expiresAt || epoch !== panelEpoch) return
    await grantPanelAuth({ token: data.panelToken, expiresAt: data.expiresAt, issuedAt: Date.now(), origin: entry.origin }, state, epoch)
  } finally { panelRequesting = false }
}
const crmPublic = () => {
  const seen = portsSeen()
  return {
    origins: ORIGINS.map(item => ({ origin: item.origin, name: item.name })),
    seen: ORIGINS.filter(item => seen.some(entry => entry.origin === item.origin))
      .map(item => ({ origin: item.origin, name: item.name, canPair: seen.some(entry => entry.origin === item.origin && entry.canPair) })),
  }
}
const flowPublic = flow => flow ? {
  step: flow.step, error: flow.error || '', note: flow.note || '', zaloName: flow.zaloName || '', crmOrigin: flow.crmOrigin || '',
  choices: Array.isArray(flow.choices) ? flow.choices : [], wait: flow.wait || '', startedAt: flow.startedAt || 0, reloaded: !!flow.reloadedTab, crmShown: !!flow.openedCrm,
} : null
/** Tab Zalo thật trong Chrome, kèm hook đã gắn chưa và UID trang báo (hỏi lại tab chưa có trong bảng). */
const zaloTabFacts = async () => {
  const found = await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])
  const docs = await loadTabDocs()
  return Promise.all(found.map(async tab => {
    const base = { id: tab.id, complete: tab.status === 'complete', docId: (docMem.has(tab.id) ? docMem.get(tab.id) : docs[tab.id]?.docId) || '' }
    if (silentTabs.has(tab.id)) return { ...base, hookReady: false, uid: '' }
    if (tabs.has(tab.id)) return { ...base, hookReady: true, uid: tabs.get(tab.id) || '' }
    const answer = await within(sendTab(tab.id, { type: 'probe' }), PROBE_MS)
    return { ...base, hookReady: !!answer?.hookReady, uid: answer?.hookReady && typeof answer.uid === 'string' ? answer.uid : '' }
  }))
}
/** Các CRM đang có tab mở, kể cả trang mở từ trước khi cài tiện ích (chưa nối cổng). */
const openOrigins = async () => {
  const found = await Promise.all(ORIGINS.map(item => chrome.tabs.query({ url: `${item.origin}/*` }).catch(() => [])))
  return ORIGINS.filter((_, index) => found[index].length).map(item => item.origin)
}
/** Tải lại một tab CRM; cổng của trang cũ không còn được tin. */
const reloadCrmTab = async tabId => {
  for (const entry of crmPorts) if (entry.tabId === tabId) entry.staleUntil = Date.now() + C.CONNECT_LIMITS.crmStaleMs
  await chrome.tabs.reload(tabId).catch(() => {})
}
/** Tab CRM đang nối (ưu tiên tab có quyền ghép): tải lại tại chỗ, không đổi tab đang xem. */
const reloadCrm = async origin => {
  const live = portsSeen().filter(entry => entry.origin === origin)
  const entry = live.find(item => item.canPair) || live[0]
  if (entry) await reloadCrmTab(entry.tabId)
}
const openCrm = async (origin, reload = false) => {
  const item = ORIGINS.find(entry => entry.origin === origin)
  if (!item) return
  const found = await chrome.tabs.query({ url: `${origin}/*` }).catch(() => [])
  const open = found.find(tab => tab.active) || found[0]
  if (open) {
    if (reload) await reloadCrmTab(open.id)
    await chrome.tabs.update(open.id, { active: true }).catch(() => {})
    await chrome.windows.update(open.windowId, { focused: true }).catch(() => {})
  } else await chrome.tabs.create({ url: `${origin}${item.openPath || '/'}` }).catch(() => {})
}
const runAction = async (action, flow) => {
  if (action.type === 'open-zalo') await chrome.tabs.create({ url: ZALO_URLS[0].replace(/\*$/, '') }).catch(() => {})
  else if (action.type === 'reload-zalo') {
    // K5: không tải lại khi có lượt gọi ở pha sending (connectStep đã xét; xét lại ngay trước khi làm).
    if ((await load()).activeRun?.phase !== 'sending') {
      let reloaded = true
      await chrome.tabs.reload(action.tabId).catch(() => { reloaded = false })
      // Chỉ đếm lần tải lại do chờ danh sách ẩn quá hạn (core.connectStep, bước hidden) và đã tải lại thật.
      if (reloaded && action.why === 'hidden') noteSync(d => ({ ...d, taiLaiAnCham: (Number.isSafeInteger(d.taiLaiAnCham) ? d.taiLaiAnCham : 0) + 1 }))
    }
  } else if (action.type === 'open-crm') await openCrm(action.origin, action.reload)
  else if (action.type === 'reload-crm') await reloadCrm(action.origin)
  else if (action.type === 'request-token') exchangeToken(flow.id, action.origin)
}
let advancing = null
let advanceAgain = false
let advanceTimer = null
const advanceSoon = () => { if (connectLive) { clearTimeout(advanceTimer); advanceTimer = setTimeout(advanceConnect, 150) } }
/** Một nhịp của luồng: gom sự thật hiện tại, hỏi core.connectStep, lưu bước mới rồi làm các hành động nó trả. */
const advanceConnect = () => {
  if (advancing) { advanceAgain = true; return advancing }
  advancing = (async () => {
    let flow = await readFlow()
    if (!C.connectActive(flow)) { connectLive = false; chrome.alarms.clear('connect-flow').catch(() => {}); return }
    connectLive = true
    if (flow.step === 'pairing' && pairingInFlight !== flow.id) flow = C.connectEvent(flow, { type: 'token-error', reason: 'busy' }, Date.now())
    await ensureTabs()
    const state = await load()
    const facts = {
      now: Date.now(), origins: ORIGINS, zaloTabs: await zaloTabFacts(), account: state.observed || null,
      paired: !!state.deviceToken, pairedUid: state.pairedUid || '', sending: state.activeRun?.phase === 'sending',
      ports: portsSeen().map(entry => ({ origin: entry.origin, canPair: entry.canPair })), openOrigins: await openOrigins(),
      hiddenKnown: state.deviceToken ? await hiddenKnown(state) : false,
    }
    const { flow: next, actions } = C.connectStep(flow, facts)
    const stored = await readFlow()
    if (stored?.id !== flow.id) return // luồng vừa bị bỏ hoặc thay trong lúc gom sự thật: không ghi đè
    if (JSON.stringify(next) !== JSON.stringify(stored)) await writeFlow(next)
    for (const action of actions) await runAction(action, next)
    // Đang chạy thì nhìn lại sau 2 giây cho tới khi xong; báo thức 30 giây đánh thức phần nền nếu nó ngủ.
    if (C.connectActive(next)) { clearTimeout(advanceTimer); advanceTimer = setTimeout(advanceConnect, 2000) }
  })().catch(() => {}).finally(() => {
    advancing = null
    if (advanceAgain) { advanceAgain = false; advanceConnect() }
  })
  return advancing
}
/** Sự kiện bên ngoài (người dùng, cổng, CRM) đổi luồng; chỉ áp cho đúng luồng đang chạy. */
const flowEvent = async (flowId, event) => {
  const flow = await readFlow()
  if (!flow || (flowId && flow.id !== flowId)) return flow
  const next = C.connectEvent(flow, event, Date.now())
  if (next !== flow) await writeFlow(next)
  advanceSoon()
  return next
}
/**
 * Bước 4 của luồng: verifier chỉ nằm trong bộ nhớ hàm này. Gửi pair-request qua đúng cổng, chờ token tối đa 30 giây,
 * rồi gọi pair tới `sender.origin` của cổng đó. Thành công thì báo `paired` qua cổng để trang Cài đặt tải lại ngay.
 */
const exchangeToken = async (flowId, origin) => {
  if (pairingInFlight) return
  pairingInFlight = flowId
  try {
    const entry = portsSeen().find(item => item.origin === origin && item.canPair)
    if (!entry) { await flowEvent(flowId, { type: 'token-error', reason: 'busy' }); return }
    const verifier = C.makeVerifier()
    const challenge = await C.challengeOf(verifier)
    const requestId = C.makeRequestId()
    const zaloName = (await readFlow())?.zaloName || ''
    const answer = await new Promise(resolve => {
      const timer = setTimeout(() => { entry.waits.delete(requestId); resolve({ type: 'timeout' }) }, C.CONNECT_LIMITS.crmCallMs)
      entry.waits.set(requestId, message => { clearTimeout(timer); resolve(message) })
      if (!postPort(entry, C.portMessage('pair-request', { requestId, challenge, zaloName }))) { clearTimeout(timer); entry.waits.delete(requestId); resolve(null) }
    })
    if (!answer) { await flowEvent(flowId, { type: 'token-error', reason: 'busy' }); return } // cổng đứt: chờ trang nối lại
    if (answer.type === 'timeout') { await flowEvent(flowId, { type: 'fail', error: 'crm-timeout-call' }); return }
    if (answer.type === 'pair-error') { await flowEvent(flowId, { type: 'token-error', reason: answer.reason }); return }
    const flow = await readFlow()
    if (!flow || flow.id !== flowId || flow.step !== 'pairing') return // người dùng đã huỷ: token không dùng, tự hết hạn sau 60 giây
    const result = await pair({ origin: entry.origin, pairToken: answer.pairToken, verifier, confirmNew: !!flow.confirmNew })
    await flowEvent(flowId, { type: 'pair-result', status: result.ok ? 200 : result.status, errorCode: result.errorCode || '' })
    if (result.ok) {
      await save({ originRemoved: false })
      postPort(entry, C.portMessage('paired', { requestId, zaloName: (await load()).pairedName || zaloName }))
    }
  } catch { await flowEvent(flowId, { type: 'fail', error: 'unexpected' }) } finally {
    if (pairingInFlight === flowId) pairingInFlight = null
    advanceSoon()
  }
}
const connectStartAction = async () => {
  const flow = await readFlow()
  const next = C.connectStart(flow, Date.now(), C.makeRequestId())
  if (next !== flow) await writeFlow(next)
  connectLive = true
  advanceConnect()
  return { ok: true, connect: flowPublic(next) }
}
/**
 * Bản giải nén cũ có thể đã ghép với địa chỉ CRM không còn trong danh sách (mục G): gửi bàn giao như nút Ngắt,
 * rồi về "Chưa nối" với lời giải thích. Bản Web Store có ID khác nên không gặp trường hợp này.
 */
const dropUnknownOrigin = async () => {
  const state = await load()
  if (!state.deviceToken || knownOrigin(state.crmOrigin)) return
  await disconnect()
  await save({ originRemoved: true })
  announce()
}
readFlow().then(flow => {
  connectLive = C.connectActive(flow)
  if (connectLive) advanceConnect()
}).catch(() => {})
dropUnknownOrigin().catch(() => {})
// Địa chỉ có thuộc tab Zalo không: so tiền tố với các mẫu ZALO_URLS (bản thật: https://chat.zalo.me/).
const isZaloUrl = url => typeof url === 'string' && ZALO_URLS.some(pattern => url.startsWith(pattern.replace(/\*$/, '')))
let openingZalo = null
const onActionClick = tab => {
  if (isZaloUrl(tab.url)) return chrome.sidePanel.open({ tabId: tab.id }).catch(() => {})
  openingZalo ??= (async () => {
    const [found] = await chrome.tabs.query({ url: ZALO_URLS })
    if (found) {
      await chrome.tabs.update(found.id, { active: true })
      await chrome.windows.update(found.windowId, { focused: true })
    } else await chrome.tabs.create({ url: 'https://chat.zalo.me/' })
  })().finally(() => { openingZalo = null })
  return openingZalo
}
globalThis.onActionClick = onActionClick
chrome.action.onClicked.addListener(onActionClick)
const configurePanel = async () => {
  await chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: false })
  await chrome.sidePanel.setOptions({ enabled: false })
  const found = await chrome.tabs.query({ url: ZALO_URLS })
  await Promise.all(found.map(tab => chrome.sidePanel.setOptions({ tabId: tab.id, path: 'panel.html', enabled: true })))
}
configurePanel().catch(() => {})
chrome.runtime.onInstalled.addListener(details => {
  configurePanel().catch(() => {})
  // Bản mới: gửi lại danh sách chat một lần, vì CRM có thể còn hiện mã số cho chat mà tiện ích đã biết tên.
  if (details?.reason === 'update') locked(async () => {
    await chrome.storage.local.remove('historyMore') // ô của nút theo từng nhóm, bỏ từ 1.20.0
    const state = await load()
    if (!state.deviceToken || state.pairRestore || state.pairSettled === false || !state.selectedChats?.length) return
    // Bản trước 1.20.0 bỏ mọi ảnh có chữ ký: đọc lại danh sách bạn bè ngay, không đợi tới lượt của ngày hôm sau.
    const oldPhotos = /^1\.(?:\d|1\d)\./.test(details.previousVersion || '') && contactsOf(state).triedAt
    await save({ selectionPending: true, selectionRevision: (state.selectionRevision || 0) + 1, ...(oldPhotos ? contactPart(state, { triedAt: 0 }) : {}) })
  }).then(() => drain()).catch(() => {})
})
chrome.runtime.onStartup.addListener(() => { configurePanel().catch(() => {}) })
/** Listener `tabs.onUpdated`, đặt tên để test gọi trực tiếp được với tabId và `change` tự dựng. */
const onTabUpdated = (id, change) => {
  if (change.status === 'loading') {
    for (const docId of seenDocs.get(id) || []) rememberDoc(goneDocs, id, docId)
    const current = docMem.get(id)
    if (current) rememberDoc(goneDocs, id, current)
    seenDocs.delete(id)
    goneOrigin.set(id, Math.max(goneOrigin.get(id) || 0, seenOrigin.get(id) || 0))
    seenOrigin.delete(id)
    docMem.set(id, '')
    const seq = (navSeq.get(id) || 0) + 1
    navSeq.set(id, seq)
    panelEvent(id, () => setOpenChat(id, null)).catch(() => {})
    locked(() => invalidateDoc(id, seq)).catch(() => {})
    renewSoon(id)
    if (!change.url) chrome.tabs.get(id).then(tab => chrome.sidePanel.setOptions(isZaloUrl(tab.url) ? { tabId: id, path: 'panel.html', enabled: true } : { tabId: id, enabled: false })).catch(() => {})
  }
  if (change.url) {
    chrome.sidePanel.setOptions(isZaloUrl(change.url) ? { tabId: id, path: 'panel.html', enabled: true } : { tabId: id, enabled: false }).catch(() => {})
  }
  if (change.status === 'complete') renewLiveDoc(id).catch(() => {})
  if (change.status === 'complete' || change.url) { advanceSoon(); chatSendWake() }
}
chrome.tabs.onUpdated.addListener(onTabUpdated)

// ── Màn "Kết bạn" của bảng bên ──────────────────────────────────────────────────
const FRIEND_GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const friendGuid = value => typeof value === 'string' && FRIEND_GUID.test(value)
const FRIEND_TYPES = ['friends-replies', 'friends-candidates', 'friends-import-preview', 'friends-import-commit', 'friends-create', 'friends-current', 'friends-batch', 'members-states', 'members-create']
const friendText = (value, max) => typeof value === 'string' ? value.slice(0, max) : ''
/** Ô trong tệp Excel: dài quá thì rút ngắn nhưng luôn còn hơn `max` ký tự, để CRM báo dòng sai thay vì lưu thiếu chữ.
 * U+0085 là dấu xuống dòng mà .NET cắt ở hai đầu còn `trim()` thì không, nên đổi thành \n trước. */
const friendCell = (value, max) => {
  const text = typeof value === 'string' ? value.replaceAll('\0', '').replaceAll('\u0085', '\n').trim() : ''
  return text.length > max ? text.slice(0, max).toWellFormed() + '…' : text
}
/** Chỉ chép trường đã biết; sai dạng thì null. CRM kiểm lại toàn bộ. */
const friendRequestOf = message => {
  const ids = value => Array.isArray(value) && value.length <= 1000 && value.every(id => friendGuid(id)) ? value : null
  switch (message.type) {
    case 'friends-candidates': {
      if (message.ids !== undefined) return ids(message.ids) && { method: 'POST', path: 'candidates', body: { ids: message.ids } }
      if (message.all === true) return { method: 'POST', path: 'candidates', body: { search: friendText(message.search, 200), all: true } }
      if (message.tagId != null && !friendGuid(message.tagId)) return null
      return { method: 'POST', path: 'candidates', body: { search: friendText(message.search, 200), tagId: message.tagId ?? null, page: Number.isSafeInteger(message.page) && message.page > 0 ? message.page : 1 } }
    }
    case 'friends-import-preview': case 'friends-import-commit': {
      if (!Array.isArray(message.rows) || !message.rows.length || message.rows.length > 1000) return null
      const rows = message.rows.map(row => ({ line: Number.isSafeInteger(row?.line) ? row.line : 0, name: friendCell(row?.name, 1000), phone: friendCell(row?.phone, 1000), note: friendCell(row?.note, 5000) }))
      return { method: 'POST', path: message.type === 'friends-import-commit' ? 'import/commit' : 'import/preview', body: { rows } }
    }
    case 'friends-create':
      if (!friendGuid(message.clientRequestId) || !friendGuid(message.staffId) || !ids(message.customerIds)) return null
      return { method: 'POST', path: 'batches', body: { clientRequestId: message.clientRequestId, customerIds: message.customerIds, template: friendText(message.template, 2000), consent: message.consent === true, staffId: message.staffId } }
    case 'friends-replies': return { method: 'GET', root: true, path: 'quick-replies' } // Tin mẫu không thuộc chat nào nên không cần chat đang mở
    case 'friends-current': return { method: 'GET', path: 'batches/current' }
    case 'friends-batch':
      return friendGuid(message.id) && ['pause', 'resume', 'cancel'].includes(message.action) ? { method: 'POST', path: `batches/${message.id}/${message.action}` } : null
    default: return null
  }
}
/**
 * Hai yêu cầu của màn thành viên nhóm. Phần nền tự lấy mã và tên từ danh sách đang giữ: màn chỉ nói ai được tick,
 * nên người ngoài danh sách, người thuộc chat ẩn hay nhóm đã đóng không vào được yêu cầu gửi CRM.
 */
const memberRequestOf = async message => {
  const state = await load(), hidden = await friendHidden(state), view = memberView
  if (!view || !hidden || view.uid !== state.pairedUid || view.groupId !== message.groupId || C.isHiddenGroup(hidden, view.groupId)) return null
  const visible = memberVisible(view, hidden)
  if (message.type === 'members-states') { const userIds = [...view.people.keys()].filter(visible); return userIds.length ? { method: 'POST', path: 'member-states', body: { userIds } } : null }
  const ids = Array.isArray(message.memberIds) ? [...new Set(message.memberIds)] : []
  if (!friendGuid(message.clientRequestId) || !friendGuid(message.staffId) || !ids.length || ids.length > 200 || !ids.every(id => visible(id) && view.people.get(id) && !friendBook(state).yes.has(id))) return null
  return { method: 'POST', path: 'member-batches', body: { clientRequestId: message.clientRequestId, groupThreadId: view.groupId, members: ids.map(id => ({ userId: id, name: view.people.get(id) })), template: friendText(message.template, 2000), consent: message.consent === true, staffId: message.staffId } }
}
/** Khách mà CRM biết mã Zalo và đã là bạn: đánh dấu ngay trên máy này để không mời lại. CRM không nhận danh sách bạn bè. */
const markFriends = async (data, all) => {
  if (!Array.isArray(data?.items)) return data
  const { yes } = friendBook(await load())
  const items = data.items.map(({ zaloIds, ...row }) => Array.isArray(zaloIds) && zaloIds.some(id => yes.has(id)) && (row.canInvite || row.state === 'none') ? { ...row, state: 'friend', stateAt: null, canInvite: false } : row)
  return { ...data, items: all ? items.filter(row => row.canInvite) : items }
}
const friendsAction = async message => {
  const member = message.type.startsWith('members-'), request = member ? await memberRequestOf(message) : friendRequestOf(message)
  if (!request) return { error: member ? 'stale' : 'invalid' }
  const state = await load()
  if (!state.deviceToken || !knownOrigin(state.crmOrigin)) return { error: 'need-crm' }
  if (state.blocked) return { error: 'forbidden' }
  if (!['done', 'skipped'].includes(state.setup?.[state.pairedUid]?.status)) return { error: 'locked' }
  const { panelAuth: auth } = await chrome.storage.session.get('panelAuth')
  const expiry = typeof auth?.expiresAt === 'string' ? Date.parse(auth.expiresAt) : auth?.expiresAt
  if (!auth?.token || auth.origin !== state.crmOrigin || !(expiry > Date.now())) return { error: 'need-crm' }
  if ('login' in message && message.login !== auth.issuedAt) return { error: 'need-crm' } // màn đang hiện cho lần đăng nhập khác
  // Tạm dừng, huỷ: chặn ngay bước chưa phát của đúng lượt đó ở máy này, không đợi CRM trả lời.
  if (message.type === 'friends-batch' && message.action !== 'resume') await locked(async () => {
    const { activeRun } = await load()
    if (C.isFriendTask(activeRun?.task) && activeRun.batchId.toLowerCase() === message.id.toLowerCase() && ['preparing', 'reserving'].includes(activeRun.phase)) await save({ activeRun: { ...activeRun, cancelled: true } })
  })
  let response, json
  try {
    response = await ZaloCrmPort.fetch(`${state.crmOrigin}/api/zalo-personal/panel/${request.root ? '' : 'friend-invites/'}${request.path}`, {
      method: request.method, body: request.body === undefined ? undefined : JSON.stringify(request.body),
      headers: { Authorization: `Bearer ${state.deviceToken}`, 'X-Zalo-Panel-Token': auth.token, ...(request.body === undefined ? {} : { 'Content-Type': 'application/json' }) },
      credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer', signal: AbortSignal.timeout(30000),
    })
    json = await response.json().catch(() => null)
  } catch { response = null }
  if (response?.status === 401) { await clearRejectedPanelAuth(auth.token); return { error: 'need-crm' } }
  if (!sameLink(await load(), state)) return { error: 'need-crm' } // đã ngắt hay ghép lại trong lúc chờ: kết quả không thuộc liên kết này
  if (response?.ok && json?.success) {
    if (['friends-create', 'members-create', 'friends-batch'].includes(message.type)) {
      if (message.type !== 'friends-batch' || message.action === 'resume') await locked(() => save({ friendRetryAt: 0 }))
      noteFriends()
      wakeFriends()
    }
    return { ok: true, data: message.type === 'friends-candidates' ? await markFriends(json.data, message.all === true) : json.data }
  }
  const code = typeof json?.errorCode === 'string' && /^[A-Z_]{1,40}$/.test(json.errorCode) ? json.errorCode : ''
  const customerIds = Array.isArray(json?.data?.customerIds) ? json.data.customerIds.filter(id => friendGuid(id)).slice(0, 1000) : undefined
  const memberIds = Array.isArray(json?.data?.memberIds) ? json.data.memberIds.filter(id => C.validPeerUid(id)).slice(0, 200) : undefined
  const error = response?.status === 403 ? 'forbidden' : member && response?.status === 404 ? 'not-found' /* CRM chưa có phần này */ : response?.status === 409 ? 'conflict' : response?.status >= 400 && response.status < 500 ? 'invalid' : 'network'
  return { error, data: { code, ...(customerIds ? { customerIds } : {}), ...(memberIds ? { memberIds } : {}) } }
}

const handleOwnPage = async message => {
  switch (message?.type) {
    case 'get-state': return publicState()
    case 'setup-skip': {
      const result = await locked(async () => {
        const state = await load()
        if (!state.deviceToken || message.uid !== state.pairedUid || state.setup?.[message.uid]?.status !== 'running') return { ok: false }
        const current = await refreshSetup(state, await loadHidden(message.uid))
        if (!current?.steps.stopped || current.status !== 'running') return { ok: false }
        const fresh = await load()
        await save({ setup: { ...fresh.setup, [message.uid]: { ...fresh.setup[message.uid], status: 'skipped' } } })
        return { ok: true }
      })
      announce()
      return result
    }
    case 'connect-start': return ZaloCrmPort.start(deps, message.uid)
    case 'connect-cancel': await flowEvent('', { type: 'cancel' }); return { ok: true }
    case 'connect-choose': await flowEvent('', { type: 'choose', origin: String(message.origin || '') }); return { ok: true }
    case 'connect-confirm-new': await flowEvent('', { type: 'confirm-new' }); return { ok: true }
    case 'connect-dismiss': {
      const flow = await readFlow()
      if (flow && !C.connectActive(flow)) await writeFlow(null)
      await save({ originRemoved: false })
      return { ok: true }
    }
    case 'disconnect': await ZaloCrmPort.stop(deps, message.uid); return { ok: true }
    case 'technical-report': return technicalReport()
    case 'group-names-retry': return retryNames()
    case 'contacts-refresh': return contactsRefresh()
    case 'people-share': return peopleShareAction(message)
    case 'history-pause': return historyPause()
    case 'history-resume': return historyResume()
    case 'history-more': return historyMore()
    case 'old-chats-more': return oldChatsMore()
    case 'halt-clear': return haltClear(message)
    default: return ZaloCrmPort.page(message, deps)
  }
}
/** Câu trả lời có tên, mã hay nội dung chat: phiên đổi trong lúc dựng thì bỏ, vì nó thuộc tài khoản hay danh sách chat ẩn trước đó. */
const answered = async fn => {
  const session = await ZaloCrmPort.session(await load())
  const out = await fn()
  const now = await ZaloCrmPort.session(await load())
  if (now !== session) return { ok: false, session: now, error: 'account-changed' }
  return session && out && typeof out === 'object' ? { ...out, session } : out
}

// ── Việc phần nền cho cổng CRM mượn ─────────────────────────────────────────────
const forgotten = new Map() // uid → số lần bị xoá dữ liệu, để dừng lô tin đang phát lại
/** Quên mọi thứ kho dùng chung giữ về một tài khoản. Sổ lời gọi Zalo và nhịp gọi giữ nguyên. */
const forget = async uid => {
  forgotten.set(uid, (forgotten.get(uid) || 0) + 1)
  await clearHistory(uid)
  await locked(async () => {
    const state = await load()
    const without = field => { const { [uid]: _gone, ...rest } = state[field] || {}; return rest }
    await save({ msgSeen: without('msgSeen'), listOnly: without('listOnly'), setup: without('setup'), ...(state.history?.uid === uid ? { history: null } : {}) })
    const { held = {} } = await chrome.storage.session.get('held')
    await chrome.storage.session.set({ held: Object.fromEntries(Object.entries(held).filter(([, lot]) => lot.uid !== uid)) })
  })
}
/** Phần `dropHiddenLocal` không dọn: ô nhớ của các đợt lấy tin và bốn kho lịch sử. Gọi trong `locked`. Sổ lời gọi không đổi nên hạn mức giữ nguyên. */
const dropHistoryOf = async (uid, hidden) => {
  const isHidden = id => hidden.has(id) || C.isHiddenGroup(hidden, id)
  await panelWrite(async () => {
    const { openChats = {} } = await chrome.storage.session.get('openChats')
    const gone = Object.entries(openChats).filter(([, chat]) => chat?.ownerUid === uid && !chat.blocked && C.isHiddenChat(hidden, chat))
    if (!gone.length) return
    for (const [id] of gone) { openChats[id] = { ownerUid: uid, blocked: true }; bumpPanel(Number(id)) }
    await chrome.storage.session.set({ openChats })
  })
  const state = await load(), patch = {}
  if (state.pairedUid === uid && state.pairRestore?.chats) patch.pairRestore = { ...state.pairRestore, chats: state.pairRestore.chats.filter(chat => !C.isHiddenChat(hidden, chat)) }
  if (Array.isArray(state.setup?.[uid]?.groups)) patch.setup = { ...state.setup, [uid]: { ...state.setup[uid], groups: state.setup[uid].groups.filter(id => !isHidden(id)) } }
  if (state.historyRound?.uid === uid) patch.historyRound = C.settleRound({ ...state.historyRound, left: state.historyRound.left.filter(id => !isHidden(id)) })
  if (Object.keys(patch).length) await save(patch)
  const names = ['historyGroups', 'historyCount', 'historyIds']
  await transact((_queue, _seen, _out, tx) => {
    for (const name of names) tx.objectStore(name).openCursor(IDBKeyRange.bound([uid], [uid, []])).onsuccess = event => {
      const cursor = event.target.result
      if (!cursor) return
      if (isHidden(cursor.value.groupId)) cursor.delete()
      cursor.continue()
    }
  }, ['queue', 'seen', ...names])
}
/** Chat đang mở trong tab, cùng phép kiểm với bảng bên: chat ẩn hay chưa chắc chắn thì null. */
const openChatOf = id => runInTab(id, async () => {
  const seq = tabSeq.get(id) || 0
  const state = await load(), uid = panelUids.get(id) || tabs.get(id) || ''
  const { openChats = {}, hiddenIncomplete = {} } = await chrome.storage.session.get(['openChats', 'hiddenIncomplete'])
  const ready = await panelHiddenReady(id, uid, state), latest = hiddenLatest.get(uid), chat = openChats[id]
  const view = C.panelView({ paired: !!state.deviceToken, uid, pairedUid: state.pairedUid, hiddenKnown: ready && !!latest, hiddenOver: !!hiddenIncomplete[uid], hidden: await latestHidden(uid), serverChats: new Set(state.serverChats || []), chat, hasToken: true })
  if ((tabSeq.get(id) || 0) !== seq || (appliedSeq.get(id) || 0) !== (recvSeq.get(id) || 0) || pendingOpen.has(id) || !['group', 'customer'].includes(view.show)) return null
  const name = [...(state.selectedChats || []), ...(state.chatDirectory || [])].find(item => C.chatKey(item) === C.chatKey(chat))?.name || ''
  return { threadId: chat.threadId, isGroup: chat.isGroup, name, seq }
})
const deps = {
  connectFlow: connectStartAction, pair, load, save, disconnect, forget, announce, technicalReport, dropHistoryOf, openChat: openChatOf,
  setPanelAuth: async auth => { const epoch = panelEpoch; return grantPanelAuth(auth, await load(), epoch) },
  /** Có tab của đúng tài khoản đã ghép và mọi tab như vậy đã báo danh sách chat ẩn. */
  hiddenKnown: async () => { const state = await load(); return await hiddenKnown(state) && [...tabs.values()].includes(state.pairedUid) },
  /** Danh sách ẩn gần nhất đã nhận trong phiên Chrome này; chưa từng nhận thì null. */
  hiddenSet: async uid => ((await chrome.storage.session.get('hiddenIds')).hiddenIds || {})[uid] ? latestHidden(uid) : null,
  /** Chờ `fn(tập ẩn)` trong một lần giữ khoá, để không danh sách mới nào chen vào giữa. Chưa từng có danh sách thì không gọi. */
  withHidden: (uid, fn) => locked(async () => {
    const ids = ((await chrome.storage.session.get('hiddenIds')).hiddenIds || {})[uid]
    return ids ? fn(new Set(ids)) : undefined
  }),
}
/** Nhánh `page-event` của listener onMessage, đặt tên để test gửi sự kiện của một tài liệu tự dựng. Mọi câu lệnh trước `onPageEvent` đều đồng bộ. */
const receivePageEvent = (message, sender) => {
  const id = sender.tab.id
  const uid = typeof message.uid === 'string' ? message.uid.slice(0, 200) : ''
  const data = message.data
  const recvNav = navSeq.get(id) || 0
  if (typeof data?.docId === 'string' && data.docId) {
    rememberDoc(seenDocs, id, data.docId)
    if (Number.isFinite(data.docOrigin)) seenOrigin.set(id, Math.max(seenOrigin.get(id) || 0, data.docOrigin))
  }
  if (data?.kind === 'open-chat') receivePanelOpen(id, uid, data).catch(() => {})
  if (data?.kind === 'account' && uid && !goneDocs.get(id)?.has(data.docId)) { // trang đã rời báo muộn thì không được đổi chủ bảng bên
    const previous = panelUids.get(id) || tabs.get(id) || ''
    panelUids.set(id, uid)
    if (previous !== uid) panelEvent(id, async () => {
      const { openChats = {} } = await chrome.storage.session.get('openChats')
      if (openChats[id] && openChats[id].ownerUid !== uid) await setOpenChat(id, null)
    }).catch(() => {})
  }
  if (data?.kind === 'hidden' && uid && data.ownerUid === uid && Array.isArray(data.ids)) receivePanelHidden(uid, data.ids, id)
  if (data?.kind !== 'open-chat') touchTabVersion(sender.tab.id)
  const version = tabVersions.get(sender.tab.id)
  return onPageEvent(uid, message.data, sender.tab.id, false, version, hiddenRevision.get(uid) || 0, recvNav).then(result => {
    if (result === 'gone') { renewSoon(id); return { ok: false, gone: true } }
    if (['account', 'page-start', 'hook-ready', 'hidden'].includes(message.data?.kind)) { advanceSoon(); chatSendWake() }
    if (message.data?.kind === 'page-start') replayMessages().catch(() => {}) // vô hại: tab mới chưa biết danh sách ẩn thì chưa gửi (hook-ready không bao giờ tới đây: cầu nối nuốt nó)
    return { ok: true }
  })
}
chrome.runtime.onMessage.addListener((message, sender, reply) => {
  const ownPage = sender.url?.startsWith(chrome.runtime.getURL(''))
  // Trang Zalo chỉ được đưa dữ liệu vào; ghép nối và báo cáo chỉ nhận từ trang của tiện ích.
  let work
  if (message?.type === 'page-event' && sender.tab) work = receivePageEvent(message, sender)
  else if (['panel-view', 'panel-open-group', 'panel-tags', 'panel-quick-replies', 'panel-note', 'panel-tag', 'panel-open-crm'].includes(message?.type)) {
    work = sender.id === chrome.runtime.id && sender.url?.startsWith(chrome.runtime.getURL('panel.html')) && Number.isInteger(message.tabId)
      ? (message.type === 'panel-open-crm' ? panelAction(message) : answered(() => message.type === 'panel-view' ? panelView(message.tabId) : message.type === 'panel-open-group' ? panelOpenGroup(message.tabId) : panelAction(message))) : Promise.resolve(undefined)
  } else if (FRIEND_TYPES.includes(message?.type)) {
    work = sender.id === chrome.runtime.id && sender.url?.startsWith(chrome.runtime.getURL('panel.html')) ? answered(() => friendsAction(message)) : Promise.resolve(undefined)
  } else if (ownPage) work = handleOwnPage(message)
  else work = sender.id === chrome.runtime.id && sender.tab && sender.frameId === 0 && isZaloUrl(sender.url) ? (async () => ZaloCrmPort.tab(message, sender, deps))() : Promise.resolve(undefined)
  work.then(reply, () => reply({ ok: false, code: 'unexpected' }))
  return true
})
chrome.tabs.onRemoved.addListener(id => {
  runInTab(id, async () => {
    const { openChats = {} } = await chrome.storage.session.get('openChats')
    if (openChats[id]) await setOpenChat(id, null)
    await panelWrite(async () => {
      tabSeq.delete(id); recvSeq.delete(id); appliedSeq.delete(id); tabQueue.delete(id); panelUids.delete(id); lastView.delete(id)
      await chrome.storage.session.set({ panelSeq, panelTabSeq: Object.fromEntries(tabSeq) })
    })
  }).catch(() => {})
  panelUids.delete(id)
  pendingOpen.delete(id); waitingViews.delete(id)
  touchTabVersion(id)
  clearTimeout(renewTimers.get(id)?.timer)
  renewTimers.delete(id)
  tabs.delete(id)
  silentTabs.delete(id)
  reportedAccounts.delete(id)
  locked(async () => {
    await setHiddenTab(id); await setPageBlocked(id, false); await dropHeld(id)
    const docs = await loadTabDocs(); delete docs[id]; await chrome.storage.session.set({ tabDocs: docs })
    // Trong khoá, sau mọi noteDoc đã xếp hàng của tab này, để chúng không ghi lại mục vừa xoá.
    for (const map of [docMem, navSeq, goneDocs, seenDocs, seenOrigin, goneOrigin]) map.delete(id)
  }).catch(() => {})
  if (friendRunning) activeSoon() // đang chờ vì mở hai tab Zalo: đóng bớt thì gửi tiếp, không đợi nhịp 1 phút
  announce(); drain() // tab vừa đóng có thể là tab đang phải đợi
  hiddenSettled()
  advanceSoon()
  chatSendWake() // đóng bớt còn một tab thì hỏi chờ lại
})
// Ngắt kết nối, ghép lại, mã thiết bị bị thu hồi hay sai tài khoản: bỏ ngay lần hỏi chờ của liên kết cũ.
chrome.storage.onChanged.addListener((changes, area) => { if (area === 'local' && (changes.deviceToken || changes.blocked)) chatSendReset() })
ZaloCrmPort.wake(deps).catch(() => {})
runActive() // phần nền vừa thức dậy: di trú, rồi ô activeRun của lần chạy trước (nếu có) theo bảng C4b
resumeLiveDocs().catch(() => {}) // tab Zalo đang chờ nhận lại lúc phần nền ngủ
sweepHidden() // phần nền vừa thức dậy: làm lại phần dọn chat ẩn có thể đang dở
chatSendWake() // lượt gửi dở của lần chạy trước được báo trước, rồi mới hỏi chờ
// Worker mới không thể có pair() đang chạy dở (pair() sống trong bộ nhớ worker cũ), nên pairSettled === false lúc này là còn sót: đặt true trước khi phát lại, nếu không không bao giờ phát lại.
load().then(async state => {
  if (!state.deviceToken) return
  if (state.peopleShare) pushShare().catch(() => {}) // trang còn mở có thể đang giữ lựa chọn cũ
  flushOff().catch(() => {})
  const gen = state.pairGen
  if (state.pairSettled === false) await locked(async () => { const now = await load(); if (now.deviceToken && now.pairGen === gen && now.pairSettled === false) await save({ pairSettled: true }) })
  await ensureRestore()
  await locked(async () => { const current = await load(); await refreshSetup(current, await loadHidden(ownerUid(current))) })
  replayTabs(); replayMessages().catch(() => {})
}).catch(() => {})
chrome.alarms.get('tick').then(alarm => { if (!alarm) chrome.alarms.create('tick', { periodInMinutes: 1 }) })
chrome.alarms.create('panel-refresh', { periodInMinutes: 60 }).catch(() => {})
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === 'panel-refresh') {
    load().then(state => { const entry = portsSeen().find(item => item.origin === state.crmOrigin); if (entry) return refreshPanelAuth(entry) }).catch(() => {})
  }
  else if (alarm.name === 'connect-flow') advanceConnect()
  else if (alarm.name === 'active') runActive()
  else if (alarm.name === 'tick') { tick().catch(() => {}); runActive() } // tick cũng đánh thức lượt chủ động nếu hẹn giờ bị mất lúc phần nền ngủ
  else drain()
})
announce()
