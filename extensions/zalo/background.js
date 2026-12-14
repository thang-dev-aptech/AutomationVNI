'use strict'
importScripts('core.js')
const C = globalThis.ZaloExtensionCore

const MAX_QUEUE = 5000
const MAX_AGE = 7 * 24 * 60 * 60 * 1000
const MAX_REQUEST = 380 * 1024
const MAX_BATCH = 50
const MAX_CHATS = 500
const MAX_DIRECTORY = 1500
const UNNAMED_GROUP = 'Nhóm chưa rõ tên'

// Chrome có thể tắt phần nền bất kỳ lúc nào: những gì phải sống sót nằm ở storage hoặc IndexedDB, đây chỉ là bản tạm.
const tabs = new Map() // tabId -> uid của trang Zalo đang mở, hỏi lại từ các tab sau mỗi lần thức dậy
let tabsChecked = null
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
const ownerUid = state => state.deviceToken ? state.pairedUid : state.observed?.uid
const setHiddenTab = async (tabId, uid) => {
  const { hiddenTabs = {} } = await chrome.storage.session.get('hiddenTabs')
  if (uid === undefined) delete hiddenTabs[tabId]
  else hiddenTabs[tabId] = uid
  await chrome.storage.session.set({ hiddenTabs })
}
/**
 * Chat có thể bị ẩn từ điện thoại lúc Zalo Web đóng, nên mỗi lần trang mở lại phải đợi danh sách chat ẩn mới rồi mới gửi về CRM.
 * Chỉ tính danh sách của đúng tài khoản đã ghép. Còn một tab của tài khoản đó, hoặc tab chưa rõ tài khoản, đang đợi thì chưa gửi.
 */
const hiddenKnown = async state => {
  await ensureTabs()
  const { hiddenTabs = {} } = await chrome.storage.session.get('hiddenTabs')
  let known = false
  for (const [tabId, uid] of tabs) {
    if (hiddenTabs[tabId] === state.pairedUid) known ||= uid === state.pairedUid
    else if (!uid || uid === state.pairedUid) return false
  }
  return known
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
  const request = indexedDB.open('zalo-crm-inbox', 1)
  request.onupgradeneeded = () => {
    for (const name of ['queue', 'seen']) request.result.createObjectStore(name, { keyPath: ['uid', 'messageId', 'type'] })
  }
  request.onsuccess = () => resolve(request.result)
  request.onerror = () => { dbPromise = null; reject(request.error) }
})
const transact = async action => {
  const db = await openDb()
  return new Promise((resolve, reject) => {
    const tx = db.transaction(['queue', 'seen'], 'readwrite')
    const out = {}
    action(tx.objectStore('queue'), tx.objectStore('seen'), out)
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
  const rows = await queueRows()
  const fresh = rows.filter(row => row.createdAt >= cutoff)
  const drop = [...rows.filter(row => row.createdAt < cutoff), ...fresh.slice(0, Math.max(0, fresh.length - MAX_QUEUE))]
  if (drop.length) { await removeRows(drop); await addDropped(drop.length) }
  const seen = (await readStore('seen', 'getAll')).sort((a, b) => a.createdAt - b.createdAt)
  const old = seen.filter((row, index) => row.createdAt < cutoff || index < seen.length - MAX_QUEUE)
  if (old.length) await transact((_queue, store) => { for (const row of old) store.delete(keyOf(row)) })
}

// ── Trạng thái ──────────────────────────────────────────────────────────────
const isCrmOrigin = url => url.protocol === 'https:' || (url.protocol === 'http:' && ['localhost', '127.0.0.1'].includes(url.hostname))
const safeOrigin = value => {
  try {
    const url = new URL(String(value).trim())
    return url.hostname && !url.username && !url.password && isCrmOrigin(url) ? url.origin : null
  } catch { return null }
}
const permissionFor = origin => ({ origins: [`${origin}/*`] })
const releasePermission = origin => origin ? chrome.permissions.remove(permissionFor(origin)).catch(() => {}) : null

const checkTabs = async () => {
  const found = await chrome.tabs.query({ url: chrome.runtime.getManifest().host_permissions })
  const live = new Map()
  await Promise.all(found.map(async tab => {
    try {
      const answer = await chrome.tabs.sendMessage(tab.id, { type: 'probe' })
      if (answer?.hookReady) live.set(tab.id, answer.uid || '')
    } catch { /* tab mở trước khi cài tiện ích, hoặc đang tải */ }
  }))
  tabs.clear()
  for (const [id, uid] of live) tabs.set(id, uid)
}
const ensureTabs = () => tabsChecked ??= checkTabs().catch(() => { tabsChecked = null })
const statusOf = (state, knowsHidden) => {
  if (!state.deviceToken) return state.needsPair ? 'needs-pair' : 'not-paired'
  if (state.blocked) return 'wrong-account'
  const open = [...tabs.values()].filter(Boolean)
  if (!open.includes(state.pairedUid)) return open.length ? 'wrong-account' : 'no-tab'
  if (!knowsHidden) return 'waiting-hidden'
  return state.netError ? 'offline' : 'connected'
}
const publicState = async () => {
  await ensureTabs()
  const state = await load()
  const [hidden, knowsHidden, queueCount] = [await loadHidden(ownerUid(state)), await hiddenKnown(state), await readStore('queue', 'count').catch(() => 0)]
  const selected = state.selectedChats || []
  const chosen = new Set(selected.map(C.chatKey))
  const directory = (state.chatDirectory || []).filter(chat => !hidden.has(chat.threadId) && !chosen.has(C.chatKey(chat)))
  return {
    status: statusOf(state, knowsHidden), connected: !!state.deviceToken,
    // Trước khi ghép nối: tài khoản đang mở. Sau khi ghép nối: tài khoản đã ghép.
    accountName: state.deviceToken ? state.pairedName : state.observed?.name || '', accountKnown: !!state.observed?.uid,
    crmOrigin: state.crmOrigin || '', queueCount, lastSentAt: state.lastSentAt || null, dropped: state.dropped || 0,
    probe: { status: state.probe?.status || 'idle', reason: state.probe?.reason || '' },
    groupNames: { status: state.groupNames?.status || 'idle', reason: state.groupNames?.reason || '' },
    netError: state.netError || '', selectionPending: !!state.selectionPending,
    chats: [...selected.map(chat => ({ ...chat, selected: true })), ...directory.map(chat => ({ ...chat, selected: false }))],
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
  }, 100)
}

// ── Gọi CRM ─────────────────────────────────────────────────────────────────
/** Không bao giờ ném lỗi; status 0 là không tới được CRM. Mã thiết bị chỉ nằm trong tiêu đề Authorization. */
const callCrm = async (state, method, path, body) => {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), 20000)
  try {
    const headers = { Accept: 'application/json' }
    if (body !== undefined) headers['Content-Type'] = 'application/json'
    if (state.deviceToken) headers.Authorization = `Bearer ${state.deviceToken}`
    const response = await fetch(`${state.crmOrigin}/api/zalo-personal/${path}`, {
      method, headers, body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'omit', redirect: 'error', cache: 'no-store', referrerPolicy: 'no-referrer', signal: controller.signal,
    })
    const json = await response.json().catch(() => null)
    const after = response.headers.get('Retry-After') || ''
    const retryAfter = /^\d+$/.test(after) ? Number(after) * 1000 : Math.max(0, Date.parse(after) - Date.now()) || 0
    return { status: response.status, data: json?.success ? json.data : null, retryAfter }
  } catch { return { status: 0, data: null, retryAfter: 0 } } finally { clearTimeout(timer) }
}
const sameLink = (a, b) => a.deviceToken === b.deviceToken && a.crmOrigin === b.crmOrigin
/** Cập nhật trạng thái kết nối theo phản hồi. Trả về false khi phải ngừng. Phản hồi của lần ghép nối cũ bị bỏ qua. */
const acceptResponse = async (used, status) => {
  const kind = C.classifyHttp(status)
  const ok = await locked(async () => {
    const state = await load()
    if (!sameLink(state, used)) return false
    if (kind === 'reauth') {
      await save({ deviceToken: null, needsPair: true, selectedChats: [], serverChats: [], selectionPending: false, blocked: false, netError: '' })
      await transact((queue, seen) => { queue.clear(); seen.clear() })
      await releasePermission(state.crmOrigin)
      return false
    }
    if (kind === 'wrong-account') { await save({ blocked: true }); return false }
    await save({ blocked: false, netError: kind === 'retry' ? (status ? String(status) : 'NETWORK') : '' })
    return true
  })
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
const pushSelectionOnce = async () => {
  // Danh sách đổi trong lúc đang lưu thì lưu tiếp, để lượt gửi tin không đi trước danh sách có chat của tin đó.
  for (let round = 0; round < 3; round++) {
    // Đọc cùng một lượt khoá với lúc danh sách chat ẩn được cập nhật: tên chat cũng là dữ liệu, không được gửi tên chat vừa ẩn.
    const [state, ready, hidden] = await locked(async () => { const now = await load(); return [now, await hiddenKnown(now), await loadHidden(now.pairedUid)] })
    if (!state.deviceToken || !state.selectionPending) return true
    if (!ready || !canSend(state)) return false
    // Tên tạm của nhóm (bản cũ có thể đã lưu kèm tên người nhắn, kể cả chủ tài khoản) không gửi lên: dùng mã chat.
    const chats = (state.selectedChats || []).filter(chat => !hidden.has(chat.threadId))
      .map(({ threadId, isGroup, name }) => ({ threadId, isGroup, name: !name || name.startsWith(UNNAMED_GROUP) ? threadId : name }))
    const { status } = await callCrm(state, 'PUT', 'chats', { zaloUserId: state.pairedUid, chats })
    if (!await acceptResponse(state, status) || C.classifyHttp(status) !== 'success') return false
    const settled = await locked(async () => {
      const now = await load()
      if (!sameLink(now, state)) return true
      // Chat vừa ẩn trong lúc lưu: không ghi lại mã của nó.
      const hiddenNow = await loadHidden(now.pairedUid)
      const serverChats = chats.filter(chat => !hiddenNow.has(chat.threadId)).map(C.chatKey)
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
  const messages = (Array.isArray(data.messages) ? data.messages : []).map(C.pickMessage).filter(Boolean)
  const added = await locked(async () => {
    if (!await gate(tabId, uid, data)) return 0
    const [state, hidden] = [await load(), await loadHidden(uid)]
    const counts = {}
    for (const m of messages) {
      const key = [m.isGroup ? 'nhom' : 'ca-nhan', m.isSelf ? 'cua-minh' : 'cua-khach', data.source === 'socket' ? 'socket' : 'trang', ...(m.type === 'recall' ? ['thu-hoi'] : [])].join('_')
      counts[key] = (counts[key] || 0) + 1
    }
    const patch = { stats: bump(state.stats, counts) }
    if (state.deviceToken && uid !== state.pairedUid) { await save(patch); return 0 }
    // Tên chat cá nhân lấy từ tin của người kia, không bao giờ lấy tên của chủ tài khoản.
    const names = messages.filter(m => !hidden.has(m.threadId)).flatMap(m => m.isGroup
      ? [{ threadId: m.threadId, isGroup: true, weak: true, name: `${UNNAMED_GROUP}${m.senderName && !m.isSelf ? ` (có ${m.senderName})` : ''}`.slice(0, 200) }]
      : m.isSelf || !m.senderName?.trim() ? [] : [{ threadId: m.threadId, isGroup: false, name: m.senderName.trim().slice(0, 200) }])
    const learned = learnNames(state, names)
    if (!state.deviceToken) { await save({ ...patch, ...learned }); return 0 }
    // Lấy mọi chat: chat có tin (trừ chat ẩn) tự vào danh sách đưa về CRM.
    const next = { ...state, ...learned }
    const { chats, changed } = C.includeChats(next.selectedChats || [], next.chatDirectory || [], messages.filter(m => !hidden.has(m.threadId)), MAX_CHATS, UNNAMED_GROUP)
    if (changed) {
      // Quá giới hạn chat: tin đang chờ của chat bị bỏ được đếm vào số tin bỏ.
      const lost = await applySelection(chats, { ...patch, ...learned })
      if (lost) await save({ dropped: ((await load()).dropped || 0) + lost })
    }
    else await save({ ...patch, ...learned, selectedChats: chats })
    const chosen = C.filterSelected(messages, new Set(chats.map(C.chatKey)), hidden)
    // Tin của chat cũ hơn mọi chat khi danh sách đã đủ 500: không lấy, đếm vào số tin bỏ.
    const skipped = messages.filter(m => !hidden.has(m.threadId)).length - chosen.length
    if (skipped > 0) await save({ dropped: ((await load()).dropped || 0) + skipped })
    if (!chosen.length) return 0
    const { count } = await transact((queue, seen, out) => {
      out.count = 0
      for (const message of chosen) {
        const row = { ...message, uid, createdAt: Date.now(), attempts: 0, nextAttempt: 0 }
        seen.get(keyOf(row)).onsuccess = event => {
          if (event.target.result) return
          queue.get(keyOf(row)).onsuccess = found => { if (!found.target.result) { queue.put(row); out.count++ } }
        }
      }
    })
    return count
  })
  if (added && await readStore('queue', 'count') > MAX_QUEUE) await prune()
  if (added) sendSoon()
  if (messages.some(m => m.isGroup)) nameSoon()
}
/**
 * Tin và danh sách nhóm tới khi tab chưa báo danh sách chat ẩn mới: chỉ giữ trong bộ nhớ phiên (không ghi đĩa),
 * khi danh sách về mới xử lý. Gọi trong `locked`.
 */
const MAX_HELD = 300
// Bộ nhớ phiên của Chrome có hạn mức theo dung lượng: giữ tối đa chừng này ký tự cho mọi tab cộng lại.
const MAX_HELD_CHARS = 3 * 1024 * 1024
const hiddenReady = async (tabId, uid) => ((await chrome.storage.session.get('hiddenTabs')).hiddenTabs || {})[tabId] === uid
const countOf = event => Array.isArray(event?.messages) ? event.messages.length : 0
const addLost = async count => { if (count > 0) await save({ dropped: ((await load()).dropped || 0) + count }) }
const holdEvent = async (tabId, uid, data) => {
  const { held = {} } = await chrome.storage.session.get('held')
  const previous = held[tabId]
  // Tab đổi tài khoản: lô của tài khoản cũ không bao giờ được phát lại.
  let lost = previous && previous.uid !== uid ? previous.events.reduce((sum, event) => sum + countOf(event), 0) : 0
  const events = [...(previous?.uid === uid ? previous.events : []), data]
  const others = Object.entries(held).filter(([id]) => id !== String(tabId)).reduce((sum, [, x]) => sum + JSON.stringify(x).length, 0)
  let size = events.reduce((sum, event) => sum + JSON.stringify(event).length, 0)
  // Bỏ sự kiện cũ nhất khi quá số lượng hoặc dung lượng; số tin bị bỏ được đếm.
  while (events.length && (events.length > MAX_HELD || others + size > MAX_HELD_CHARS)) {
    const old = events.shift()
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
  if (tabId === undefined || await hiddenReady(tabId, uid)) return true
  if (tabs.has(tabId)) await holdEvent(tabId, uid, data)
  else await addLost(countOf(data))
  return false
}
/** Gọi trong `locked`: xoá tên, mã và tin của chat ẩn khỏi danh bạ, danh sách chat, danh sách CRM đã xác nhận và hàng đợi. */
const dropHiddenLocal = async (state, hidden) => {
  const selected = (state.selectedChats || []).filter(chat => !hidden.has(chat.threadId))
  const chatDirectory = (state.chatDirectory || []).filter(chat => !hidden.has(chat.threadId))
  const serverChats = (state.serverChats || []).filter(key => !hidden.has(key.slice(key.indexOf(':') + 1)))
  if (selected.length !== (state.selectedChats || []).length) await applySelection(selected, { chatDirectory, serverChats })
  else if (chatDirectory.length !== (state.chatDirectory || []).length || serverChats.length !== (state.serverChats || []).length) await save({ chatDirectory, serverChats })
  const rows = (await queueRows()).filter(row => hidden.has(row.threadId))
  if (rows.length) await removeRows(rows)
  // Mã nhóm đã hỏi tên cũng là mã chat: chat ẩn thì không giữ lại.
  const asked = Object.entries(state.groupAskedAt || {}).filter(([id]) => !hidden.has(id))
  if (asked.length !== Object.keys(state.groupAskedAt || {}).length) await save({ groupAskedAt: Object.fromEntries(asked) })
  if (state.nameRun?.ids?.some(id => hidden.has(id))) await save({ nameRun: { ...state.nameRun, ids: state.nameRun.ids.filter(id => !hidden.has(id)) } })
}
const sweepHidden = () => locked(async () => {
  const state = await load()
  const uid = ownerUid(state)
  if (!uid) return
  const hidden = await loadHidden(uid)
  if (hidden.size) await dropHiddenLocal(state, hidden)
}).catch(() => {})
/** `replay`: sự kiện giữ lại được phát lại; tab có thể đã đóng nên không ghi lại tab. `gate` vẫn xét lại từng sự kiện. */
const onPageEvent = async (uid, data, tabId, replay = false) => {
  if (!data || typeof data !== 'object') return
  const text = (value, max) => typeof value === 'string' ? value.slice(0, max) : ''
  if (tabId !== undefined && uid && !replay) { await ensureTabs(); tabs.set(tabId, uid) }
  if (data.kind === 'page-start' && tabId !== undefined) { await ensureTabs(); tabs.set(tabId, ''); await locked(() => setHiddenTab(tabId, '')) }
  if (data.kind === 'messages' && uid) await onMessages(uid, data, tabId)
  if (data.kind === 'packet') { await countStats({ [`lenh_${Number(data.command) || 0}`]: 1 }); await countProbe(data.command, tabId, { errorCode: data.errorCode }) }
  if (data.kind === 'messages' && data.source === 'socket' && Array.isArray(data.messages)) await countProbe(data.command, tabId, { tinCount: data.messages.length })
  if (tabId !== undefined && !replay && (data.kind === 'page-start' || (data.kind === 'account' && uid))) await dropProbeTab(tabId, data.kind === 'account' ? uid : undefined)
  if (data.kind === 'session-key-seen' && data.value === true) await chrome.storage.session.set({ thayKhoaPhien: true }) // chỉ true/false, không bao giờ là nội dung khoá
  if (data.kind === 'decode-error') {
    await countStats({ [`loi-giai-ma_${Number(data.command) || 0}_${text(data.error, 40).replace(/[^a-z0-9-]/gi, '') || 'loi'}`]: 1 })
  }
  if (data.kind === 'account' && uid) {
    await locked(async () => {
      const state = await load()
      const name = text(data.name, 200).trim() || (state.observed?.uid === uid ? state.observed.name : '') || 'Tài khoản Zalo'
      const other = state.observed && state.observed.uid !== uid
      await save({
        observed: { uid, name, fromLogin: !!data.fromLogin },
        ...(state.deviceToken && state.pairedUid === uid && name !== 'Tài khoản Zalo' ? { pairedName: name } : {}),
        // Chat của tài khoản này không được hiện cho tài khoản khác.
        ...(other && !state.deviceToken ? { chatDirectory: [] } : {}),
      })
    })
    drain()
  }
  if (data.kind === 'groups' && Array.isArray(data.groups)) {
    let renamed = false
    await locked(async () => {
      if (!uid || !await gate(tabId, uid, data)) return
      const [state, hidden] = [await load(), await loadHidden(uid)]
      if (state.deviceToken && uid !== state.pairedUid) return
      const learned = learnNames(state, data.groups.filter(g => text(g?.id, 200) && text(g?.name, 200) && !hidden.has(g.id))
        .map(g => ({ threadId: g.id, isGroup: true, name: g.name })))
      await save(learned)
      renamed = !!learned.selectedChats
    })
    if (renamed) drain() // tên thật vừa thay tên tạm: CRM cần nhận lại danh sách chat
  }
  if (data.kind === 'hidden' && uid && tabId !== undefined && Array.isArray(data.ids)) {
    const received = data.ids.filter(id => typeof id === 'string' && id).slice(0, 5000)
    let held = []
    let heldLost = 0
    await locked(async () => {
      const { hiddenIds = {}, hiddenTabs = {} } = await chrome.storage.session.get(['hiddenIds', 'hiddenTabs'])
      // Còn tab Zalo khác có thể của tài khoản này (cùng UID, đã báo cho UID này, hoặc đang tải lại nên chưa rõ UID):
      // không biết danh sách nào mới hơn nên coi mọi chat trong cả hai là ẩn. Chỉ khi đây là tab duy nhất mới thay hẳn.
      const alsoReported = [...tabs].some(([id, owner]) => id !== tabId && (hiddenTabs[id] === uid || owner === uid || !owner))
      const ids = alsoReported ? [...new Set([...received, ...(hiddenIds[uid] || [])])] : received
      // Một lần ghi: danh sách chat ẩn mới và tab về trạng thái chờ. Phần nền dừng ở đâu sau đó thì tin của tab này
      // vẫn bị giữ, còn chỗ dọn dở được `sweepHidden` làm lại khi phần nền thức dậy.
      await chrome.storage.session.set({ hiddenIds: { ...hiddenIds, [uid]: ids }, hiddenTabs: { ...hiddenTabs, [tabId]: '' } })
      const state = await load()
      if (!(state.deviceToken && uid !== state.pairedUid)) await dropHiddenLocal(state, new Set(ids)) // danh sách của tài khoản khác thì không đụng dữ liệu
      await setHiddenTab(tabId, uid)
      ;({ events: held, lost: heldLost } = await takeHeld(tabId, uid).catch(() => ({ events: [], lost: 0 })))
    })
    if (heldLost) await locked(() => addLost(heldLost))
    for (const event of held) await onPageEvent(uid, event, tabId, true)
    await pushSelection()
    drain()
    nameSoon()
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
const sendQueue = async () => {
  await ensureTabs()
  let limit = MAX_BATCH
  for (;;) {
    const state = await load()
    if (!canSend(state) || !await hiddenKnown(state)) return // danh sách chat ẩn về thì tự gửi tiếp
    if ((state.retryAt || 0) > Date.now()) return scheduleRetry(state.retryAt)
    // Máy chủ chưa biết lựa chọn mới thì sẽ từ chối tin của chat vừa chọn: đồng bộ lựa chọn trước.
    if (!await pushSelection()) return backOff(0)
    const wanted = await locked(async () => {
      const [now, hidden] = [await load(), await loadHidden(state.pairedUid)]
      if (!sameLink(now, state) || !await hiddenKnown(now)) return null
      const rows = await queueRows()
      const kept = new Set(C.filterSelected(rows, new Set((now.selectedChats || []).map(C.chatKey)), hidden).filter(row => row.uid === state.pairedUid))
      await removeRows(rows.filter(row => !kept.has(row)))
      // Chỉ gửi tin của chat CRM đã xác nhận trong danh sách; chat còn lại đợi lượt lưu danh sách sau.
      const ready = sendableKeys(now)
      const sendable = new Set([...kept].filter(row => ready.has(C.chatKey(row))))
      if (sendable.size < kept.size && !now.selectionPending) await markPending()
      return { sendable, waiting: sendable.size < kept.size }
    })
    if (!wanted) return
    if (wanted.waiting && !wanted.sendable.size) return scheduleRetry(Date.now() + 2000)
    const due = [...wanted.sendable].filter(row => row.nextAttempt <= Date.now())
    if (!due.length) {
      if (wanted.sendable.size) scheduleRetry(Math.min(...[...wanted.sendable].map(row => row.nextAttempt)))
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
    const messages = batch.map(C.pickMessage)
    const { status, data, retryAfter } = await callCrm(state, 'POST', 'messages', { zaloUserId: state.pairedUid, messages })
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
    // CRM không có chat trong danh sách (ví dụ máy khác cùng tài khoản vừa lưu danh sách của nó): lưu lại danh sách rồi thử lại vài lần.
    const refused = new Set(data.filter(x => x?.status === 'not-selected').map(x => x.messageId))
    const giveUp = batch.filter(row => refused.has(row.messageId) && row.attempts >= 4)
    const done = new Set([...data.filter(x => ['accepted', 'duplicate', 'invalid'].includes(x?.status)).map(x => x.messageId), ...giveUp.map(row => row.messageId)])
    if (refused.size > giveUp.length) await locked(markPending)
    const invalid = data.filter(x => x?.status === 'invalid').length + giveUp.length
    await finishRows(batch.filter(row => done.has(row.messageId)))
    await postpone(batch.filter(row => !done.has(row.messageId)), 5000)
    await locked(async () => {
      const now = await load()
      await save({ failures: 0, retryAt: 0, lastSentAt: Date.now(), dropped: (now.dropped || 0) + invalid })
    })
    limit = Math.min(MAX_BATCH, limit * 2)
    announce()
  }
}
const postpone = (rows, least) => rows.length ? transact(queue => {
  for (const row of rows) {
    queue.get(keyOf(row)).onsuccess = event => { // đã bị bỏ chọn trong lúc chờ thì không ghi lại
      if (event.target.result) queue.put({ ...row, attempts: row.attempts + 1, nextAttempt: Date.now() + Math.max(least, C.retryDelay(row.attempts)) })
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
  sending = sendQueue().catch(() => {}).finally(() => {
    sending = null
    announce()
    if (sendAgain) { sendAgain = false; drain() }
  })
  return sending
}

// ── Ghép nối, nhịp sống ─────────────────────────────────────────────────────
const pair = async ({ crmAddress, code }) => {
  const origin = safeOrigin(crmAddress)
  if (!origin) return { ok: false, code: 'bad-origin' }
  const { observed, deviceToken } = await load()
  if (deviceToken) return { ok: false, code: 'already-paired' }
  if (!observed?.uid) return { ok: false, code: 'account-unknown' }
  if (!await chrome.permissions.contains(permissionFor(origin))) return { ok: false, code: 'permission-denied' }
  const { status, data } = await callCrm({ crmOrigin: origin }, 'POST', 'pair', {
    code: String(code || '').trim(), zaloUserId: observed.uid, displayName: observed.name, deviceName: 'Tiện ích Zalo trên Chrome',
  })
  if (status < 200 || status >= 300 || !data?.deviceToken) {
    await releasePermission(origin)
    return { ok: false, code: status === 401 ? 'pair-invalid' : status === 429 ? 'pair-too-many' : status === 404 ? 'pair-disabled' : status ? 'pair-failed' : 'network' }
  }
  await locked(async () => {
    await transact((queue, seen) => { queue.clear(); seen.clear() })
    await save({
      crmOrigin: origin, deviceToken: data.deviceToken, pairedUid: observed.uid, pairedName: observed.name, needsPair: false, blocked: false,
      netError: '', selectedChats: [], serverChats: [], selectionPending: false, failures: 0, retryAt: 0, lastSentAt: null, dropped: 0,
    })
  })
  // Ghép lại máy cũ: lấy lại danh sách chat đang lưu ở CRM, nhưng chỉ khi đã có danh sách chat ẩn mới; nếu chưa thì danh sách tự dựng lại theo tin tới.
  const state = await load()
  const revisionBefore = state.selectionRevision || 0
  const chats = await callCrm(state, 'GET', 'chats')
  if (await acceptResponse(state, chats.status) && Array.isArray(chats.data) && chats.data.length) {
    await locked(async () => {
      const [now, hidden] = [await load(), await loadHidden(state.pairedUid)]
      // Danh sách đã đổi ở máy này (đã có tin) trong lúc chờ thì bỏ phản hồi cũ.
      if (!sameLink(now, state) || now.selectionPending || (now.selectionRevision || 0) !== revisionBefore || !await hiddenKnown(now)) return
      const all = chats.data.map(chat => ({ threadId: String(chat.threadId), isGroup: !!chat.isGroup, name: String(chat.name || '') }))
      const allowed = all.filter(chat => !hidden.has(chat.threadId))
      if (allowed.length === all.length) await save({ selectedChats: all, serverChats: all.map(C.chatKey) })
      else await applySelection(allowed)
    })
  }
  await pushSelection()
  nameSoon()
  announce()
  return { ok: true }
}
const disconnect = async () => {
  await locked(async () => {
    const { crmOrigin } = await load()
    await transact((queue, seen) => { queue.clear(); seen.clear() })
    // Xoá từng khoá trừ observed, stats và callLog: nhật ký gọi Zalo không bao giờ có lúc trống, nên giới hạn tốc độ không bị lách.
    const keep = new Set(['observed', 'stats', 'callLog'])
    await chrome.storage.local.remove(Object.keys(await load()).filter(key => !keep.has(key)))
    await releasePermission(crmOrigin)
  })
  announce()
}
const tick = async () => {
  await sweepHidden()
  tabsChecked = null
  await ensureTabs()
  const state = await load()
  if (state.deviceToken) {
    // Chỉ báo còn sống khi đúng tài khoản đang mở và đã gắn được vào trang, để CRM báo mất kết nối cho đúng.
    if ([...tabs.values()].includes(state.pairedUid)) {
      const { status } = await callCrm(state, 'POST', 'heartbeat', { zaloUserId: state.pairedUid })
      if (await acceptResponse(state, status) && C.classifyHttp(status) === 'success') await drain()
    }
    await prune()
  }
  announce()
}
// ── Thử xin tin cũ (510 rồi 511) ───────────────────────────────────────────
// Nhật ký gọi (callLog) và trạng thái nằm ở storage.local: phần nền ngủ giữa chừng vẫn không gọi sớm hơn giới hạn.
// __testPaceScale chỉ dùng cho test (chỉ phần nền đọc được, trang không chạm tới): nhân độ ngẫu nhiên và thời gian chờ trả lời (mặc định 1).
// Khoảng cách tối thiểu luôn thật: cộng thêm 500 ms dư để độ trễ gửi không làm hook (chặn cố định 30000 ms) từ chối.
const paceScale = () => Number(globalThis.__testPaceScale) > 0 ? Number(globalThis.__testPaceScale) : 1
const scaledPace = () => ({ ...C.PACE, MIN_GAP_MS: C.PACE.MIN_GAP_MS + 500, JITTER_MS: C.PACE.JITTER_MS * paceScale() })
const REPLY_WAIT_MS = 60000
const PROBE_COMMANDS = [510, 511]
const IDLE_PROBE = { status: 'idle', step: 0, results: {}, reason: '' }
let probeTimer = null
// Chờ ngắn thì dùng hẹn giờ thường; chờ dài thì dùng alarm để sống sót khi phần nền ngủ.
const scheduleProbe = dueAt => {
  clearTimeout(probeTimer)
  const wait = Math.max(0, dueAt - Date.now())
  if (wait > 30000) chrome.alarms.create('history', { when: dueAt }).catch(() => {})
  else probeTimer = setTimeout(() => runProbe().catch(() => {}), wait)
}
// Dừng hẳn: không tự gọi lại.
const stopProbe = async (probe, reason) => {
  clearTimeout(probeTimer)
  await save({ probe: { ...probe, status: 'paused', reason }, probeRun: null })
  announce()
}
const runProbe = () => locked(async () => {
  const state = await load()
  const { probe, probeRun } = state
  if (probe?.status !== 'running' || !probeRun) return
  const now = Date.now()
  // Phần nền chết giữa lúc gửi: không biết lệnh đã đi hay chưa, tuyệt đối không gửi lại.
  if (probeRun.phase === 'sending') return stopProbe(probe, 'khong-ro-ket-qua')
  if (now < probeRun.dueAt) return scheduleProbe(probeRun.dueAt)
  if (probeRun.phase === 'listen') {
    if (!(probe.results[probeRun.cmd]?.goiTraVe > 0)) return stopProbe(probe, 'khong-tra-loi')
    const step = probe.step + 1
    if (step >= PROBE_COMMANDS.length) { clearTimeout(probeTimer); await save({ probe: { ...probe, step, status: 'done' }, probeRun: null }); announce(); return }
    const dueAt = C.nextCallAt(state.callLog, now, Math.random(), scaledPace())
    await save({ probe: { ...probe, step }, probeRun: { phase: 'wait', dueAt, tabId: probeRun.tabId, docId: probeRun.docId, socketSeq: probeRun.socketSeq } })
    return scheduleProbe(dueAt)
  }
  // Gọi một lần: kiểm lại giới hạn, ghi nhật ký và trạng thái 'sending' TRƯỚC khi gửi, rồi mới gửi tới tab.
  const again = C.nextCallAt(state.callLog, now, 0, scaledPace())
  if (again > now) { await save({ probeRun: { ...probeRun, dueAt: again } }); return scheduleProbe(again) }
  await ensureTabs()
  if (!canSend(state)) return stopProbe(probe, 'khong-co-tab')
  // Cả hai lệnh đi trên cùng một tab: tab đó đóng, tải lại hay đổi tài khoản thì dừng, không chuyển sang tab khác.
  let tabId = probeRun.tabId
  if (tabId === undefined) tabId = [...tabs].find(([, uid]) => uid === state.pairedUid)?.[0]
  else if (tabs.get(tabId) !== state.pairedUid) return stopProbe(probe, 'tab-dong')
  if (tabId === undefined) return stopProbe(probe, 'khong-co-tab')
  const cmd = PROBE_COMMANDS[probe.step]
  await save({ callLog: C.recordCall(state.callLog, now), probeRun: { phase: 'sending', cmd, tabId, sentAt: now, dueAt: now, docId: probeRun.docId, socketSeq: probeRun.socketSeq } })
  let reason = 'khong-co-hook'
  let docId = probeRun.docId
  let socketSeq = probeRun.socketSeq
  // Lệnh đầu ghi lại trang và socket; lệnh thứ hai buộc phải đúng trang và đúng socket đó (kiểm ngay trong trang, nên không có khoảng hở do khoá).
  const expect = docId === undefined ? {} : { expectDocId: docId, expectSocketSeq: socketSeq }
  try {
    const answer = await chrome.tabs.sendMessage(tabId, { type: 'request-old', cmd, lastId: null, ...expect })
    reason = C.probeReason(answer?.reason)
    if (docId === undefined && reason === 'da-gui') {
      if (typeof answer.docId === 'string' && /^[0-9a-f-]{36}$/.test(answer.docId) && Number.isSafeInteger(answer.socketSeq) && answer.socketSeq > 0) { docId = answer.docId; socketSeq = answer.socketSeq } else reason = 'khac'
    }
  } catch { /* tab đóng hoặc chưa có cầu nối */ }
  const results = { ...probe.results, [cmd]: { gui: reason, goiTraVe: 0, soTin: 0 } }
  if (reason !== 'da-gui') return stopProbe({ ...probe, results }, reason)
  const dueAt = Date.now() + REPLY_WAIT_MS * paceScale()
  await save({ probe: { ...probe, results }, probeRun: { phase: 'listen', cmd, tabId, dueAt, docId, socketSeq } })
  scheduleProbe(dueAt)
}).catch(() => {})
const startProbe = () => locked(async () => {
  const state = await load()
  if (state.probe?.status === 'running') return { ok: false, reason: 'dang-chay' }
  if (!state.deviceToken) return { ok: false, reason: 'chua-ghep' }
  await ensureTabs()
  if (!canSend(state)) return { ok: false, reason: 'khong-co-tab' }
  const dueAt = C.nextCallAt(state.callLog, Date.now(), Math.random(), scaledPace())
  await save({ probe: { status: 'running', step: 0, results: {}, reason: '' }, probeRun: { phase: 'wait', dueAt } })
  scheduleProbe(dueAt)
  announce()
  return { ok: true }
})
// Chỉ đếm gói và tin của đúng tab đã gửi lệnh, đúng lệnh đang thử, trong thời gian chờ trả lời. Zalo báo lỗi thì dừng.
const countProbe = (command, tabId, { tinCount, errorCode } = {}) => locked(async () => {
  const { probe, probeRun } = await load()
  if (probe?.status !== 'running' || probeRun?.phase !== 'listen' || tabId !== probeRun.tabId || Number(command) !== probeRun.cmd) return
  const old = probe.results[probeRun.cmd] || { gui: 'da-gui', goiTraVe: 0, soTin: 0 }
  const next = tinCount === undefined ? { ...old, goiTraVe: old.goiTraVe + 1 } : { ...old, soTin: old.soTin + tinCount }
  const results = { ...probe.results, [probeRun.cmd]: next }
  if (Number.isSafeInteger(errorCode) && errorCode !== 0) return stopProbe({ ...probe, results }, `loi-zalo-${errorCode}`)
  await save({ probe: { ...probe, results } })
})
// Tab đã gửi lệnh đóng, tải lại hoặc báo tài khoản khác với tài khoản đã ghép: dừng lượt thử.
const dropProbeTab = (tabId, keepUid) => locked(async () => {
  const { probe, probeRun, pairedUid } = await load()
  if (probe?.status === 'running' && probeRun?.tabId === tabId && !(keepUid && keepUid === pairedUid)) await stopProbe(probe, 'tab-dong')
})
// ── Hỏi tên nhóm (getmg-v2) ────────────────────────────────────────────────
// Dùng chung callLog và giới hạn tốc độ với lượt thử xin tin cũ: tổng số lần gọi Zalo không vượt giới hạn, mỗi lúc chỉ một lần gọi.
// Ghi nhật ký và nameRun 'sending' TRƯỚC khi gửi. Phần nền chết giữa lúc gửi thì không rõ kết quả: không gửi lại (các mã đã được ghi là đã hỏi).
const IDLE_NAMES = { status: 'idle', reason: '', asks: 0, names: 0 }
let nameTimer = null
let nameBusy = false
let nameSoonTimer = null
const scheduleNames = dueAt => {
  clearTimeout(nameTimer)
  const wait = Math.max(0, dueAt - Date.now())
  if (wait > 30000) chrome.alarms.create('names', { when: dueAt }).catch(() => {})
  else nameTimer = setTimeout(() => runNames().catch(() => {}), wait)
}
// Gom các nhóm mới tới cùng lúc vào một lần hỏi.
const nameSoon = () => { nameSoonTimer ??= setTimeout(() => { nameSoonTimer = null; runNames().catch(() => {}) }, 3000 * paceScale()) }
const nameCandidates = (state, hidden, max = C.NAME_BATCH) => C.pickNameIds(state.chatDirectory, state.selectedChats, hidden, state.groupAskedAt, Date.now(), UNNAMED_GROUP, max)
const askTab = async (tabId, message) => {
  try { return await chrome.tabs.sendMessage(tabId, { type: 'request-group-names', ...message }) } catch { return null }
}
const runNames = async () => {
  if (nameBusy) return
  nameBusy = true
  let asked = false
  try { asked = await namePass() } catch { /* lần sau tự thử lại */ } finally { nameBusy = false }
  if (asked) setTimeout(() => runNames().catch(() => {}), 0) // còn nhóm chưa hỏi thì hẹn giờ cho lần sau
}
/** Một lượt: trả về true nếu vừa gọi Zalo. */
const namePass = async () => {
  let state = await load()
  // Lượt trước dừng giữa chừng lúc gửi: không rõ lệnh đã đi hay chưa, tuyệt đối không gửi lại. Các mã đó đã được ghi là đã hỏi; dừng tới khi người dùng bấm thử lại.
  if (state.nameRun?.phase === 'sending') {
    await locked(async () => { const cur = await load(); await save({ nameRun: null, groupNames: { ...IDLE_NAMES, ...cur.groupNames, status: 'paused', reason: 'khong-ro-ket-qua' } }) })
    announce()
    state = await load()
  }
  const names = { ...IDLE_NAMES, ...state.groupNames }
  if (!state.deviceToken || state.blocked || names.status === 'paused' || state.probe?.status === 'running') return false
  await ensureTabs()
  if (!canSend(state) || !await hiddenKnown(state)) return false
  const ids = await locked(async () => { const now = await load(); return nameCandidates(now, await loadHidden(now.pairedUid)) })
  if (!ids.length) return false
  let now = Date.now()
  if (now < (state.nameDueAt || 0)) { scheduleNames(state.nameDueAt); return false }
  const at = C.nextCallAt(state.callLog, now, state.nameDueAt ? 0 : Math.random(), scaledPace())
  if (at > now) { await locked(() => save({ nameDueAt: at })); scheduleNames(at); return false }
  const tabId = [...tabs].find(([, uid]) => uid === state.pairedUid)?.[0]
  if (tabId === undefined) return false
  // Kiểm tra trước (không gọi mạng, không tính vào giới hạn): trang đã có khoá, địa chỉ và phiên bản chưa. Chưa thì chờ lượt sau, không dừng.
  const ready = await askTab(tabId, { ids, dryRun: true })
  if (!ready?.ok) {
    const reason = C.nameReason(ready?.reason || 'khong-co-hook')
    if (names.status !== 'waiting' || names.reason !== reason) { await locked(() => save({ groupNames: { ...names, status: 'waiting', reason } })); announce() }
    return false
  }
  // Xét lại mọi điều kiện rồi ghi nhật ký và 'sending' trong cùng một lượt khoá, ngay trước khi gửi.
  const send = await locked(async () => {
    const cur = await load()
    now = Date.now()
    if (!sameLink(cur, state) || cur.groupNames?.status === 'paused' || cur.probe?.status === 'running' || !canSend(cur) || tabs.get(tabId) !== cur.pairedUid || !await hiddenKnown(cur)) return null
    if (C.nextCallAt(cur.callLog, now, 0, scaledPace()) > now) return null
    const wanted = new Set(nameCandidates(cur, await loadHidden(cur.pairedUid)))
    const chosen = ids.filter(id => wanted.has(id))
    if (!chosen.length) return null
    await save({
      callLog: C.recordCall(cur.callLog, now), nameDueAt: 0, nameRun: { phase: 'sending', ids: chosen, sentAt: now },
      groupAskedAt: { ...C.pruneAsked(cur.groupAskedAt, now, C.MAX_ASKED - chosen.length), ...Object.fromEntries(chosen.map(id => [id, now])) },
      groupNames: { ...names, status: 'running', reason: '' },
    })
    return chosen
  })
  if (!send) return false
  announce()
  const answer = await askTab(tabId, { ids: send })
  const reason = answer ? C.nameReason(answer.reason) : 'khong-co-hook'
  const count = reason === 'da-gui' && Number.isSafeInteger(answer.count) ? Math.max(0, Math.min(answer.count, C.NAME_BATCH)) : 0
  await locked(async () => {
    const cur = await load()
    const base = { ...IDLE_NAMES, ...cur.groupNames, asks: (cur.groupNames?.asks || 0) + 1, names: (cur.groupNames?.names || 0) + count }
    await save({ nameRun: null, groupNames: reason === 'da-gui' ? { ...base, status: 'idle', reason: '' } : { ...base, status: 'paused', reason } })
  })
  announce()
  return reason === 'da-gui'
}
// Người dùng bấm "Thử lấy tên nhóm": bỏ trạng thái dừng và danh sách đã hỏi, rồi hỏi tiếp theo đúng giới hạn tốc độ.
const retryNames = () => locked(async () => {
  const state = await load()
  if (!state.deviceToken) return { ok: false, reason: 'chua-ghep' }
  if (nameBusy) return { ok: false, reason: 'dang-chay' }
  await save({ groupNames: { ...IDLE_NAMES, ...state.groupNames, status: 'idle', reason: '' }, groupAskedAt: {}, nameDueAt: 0, nameRun: null })
  announce()
  nameSoon()
  return { ok: true }
})
// Chỉ số đếm: không có mã nhóm hay tên nào.
const nameReport = async state => ({
  status: state.groupNames?.status || 'idle', reason: state.groupNames?.reason || '',
  soNhomChuaTen: nameCandidates({ ...state, groupAskedAt: {} }, await loadHidden(ownerUid(state)), Infinity).length,
  soLanHoi: state.groupNames?.asks || 0, soTenNhanDuoc: state.groupNames?.names || 0,
})
const technicalReport = async () => {
  const state = await load()
  await ensureTabs()
  return {
    phienBan: chrome.runtime.getManifest().version, trangThai: statusOf(state, await hiddenKnown(state)), daThayDangNhap: !!state.observed?.fromLogin, daThayTen: !!state.observed && state.observed.name !== 'Tài khoản Zalo',
    soTabZalo: tabs.size, soChatTrongDanhSach: (state.chatDirectory || []).length, soChatDaChon: (state.selectedChats || []).length, soChatAn: (await loadHidden(ownerUid(state))).size,
    dangCho: await readStore('queue', 'count'), daBo: state.dropped || 0, loiMang: state.netError || '', soLanLoiLienTiep: state.failures || 0,
    thuTinCu: state.probe || IDLE_PROBE, tenNhom: await nameReport(state), thayKhoaPhien: !!(await chrome.storage.session.get('thayKhoaPhien')).thayKhoaPhien,
    soDem: Object.fromEntries(Object.entries(state.stats || {}).sort(([a], [b]) => a.localeCompare(b))),
  }
}

const handleOwnPage = async message => {
  switch (message?.type) {
    case 'get-state': return publicState()
    case 'pair': return pair(message)
    case 'disconnect': await disconnect(); return { ok: true }
    case 'technical-report': return technicalReport()
    case 'history-probe': return startProbe()
    case 'group-names-retry': return retryNames()
    default: return undefined
  }
}
chrome.runtime.onMessage.addListener((message, sender, reply) => {
  const ownPage = sender.url?.startsWith(chrome.runtime.getURL(''))
  // Trang Zalo chỉ được đưa dữ liệu vào; ghép nối và báo cáo chỉ nhận từ trang của tiện ích.
  const work = message?.type === 'page-event' && sender.tab
    ? onPageEvent(typeof message.uid === 'string' ? message.uid.slice(0, 200) : '', message.data, sender.tab.id).then(() => ({ ok: true }))
    : ownPage ? handleOwnPage(message) : Promise.resolve(undefined)
  work.then(reply, () => reply({ ok: false, code: 'unexpected' }))
  return true
})
chrome.tabs.onRemoved.addListener(id => {
  locked(async () => { await setHiddenTab(id); await dropHeld(id) }).catch(() => {})
  dropProbeTab(id).catch(() => {})
  if (tabs.delete(id)) { announce(); drain() } // tab vừa đóng có thể là tab đang phải đợi
})
chrome.action.onClicked.addListener(async () => {
  // Mở thành tab: cửa sổ bật nhỏ bị đóng ngay khi Chrome hỏi quyền, làm hỏng bước ghép nối.
  const [open] = await chrome.runtime.getContexts({ contextTypes: ['TAB'] })
  if (open) await chrome.tabs.update(open.tabId, { active: true })
  else await chrome.tabs.create({ url: chrome.runtime.getURL('popup.html') })
})
runNames() // phần nền vừa thức dậy: lượt hỏi tên nhóm đang dở (nếu có) được coi là không rõ kết quả, không gửi lại
runProbe() // phần nền vừa thức dậy: lượt thử đang dở (nếu có) hẹn giờ lại
sweepHidden() // phần nền vừa thức dậy: làm lại phần dọn chat ẩn có thể đang dở
chrome.alarms.get('tick').then(alarm => { if (!alarm) chrome.alarms.create('tick', { periodInMinutes: 1 }) })
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === 'history') runProbe()
  else if (alarm.name === 'names') runNames()
  else if (alarm.name === 'tick') { tick().catch(() => {}); runProbe(); runNames() } // tick cũng đánh thức lượt thử nếu hẹn giờ bị mất lúc phần nền ngủ
  else drain()
})
announce()
