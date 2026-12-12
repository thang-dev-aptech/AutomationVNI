(() => {
  'use strict'
  const MAX_TEXT = 512 * 1024
  // Giữ bản gốc: JSON.parse của trang bị hook.js bọc, tiện ích tự giải mã không được đi qua lớp bọc đó.
  const nativeParse = JSON.parse
  const list = value => Array.isArray(value) ? value : []
  // Số vượt độ chính xác của JavaScript đã sai từ lúc trang đọc: bỏ, không gửi mã sai.
  const idText = value => typeof value === 'number' ? (Number.isSafeInteger(value) ? String(value) : '') : typeof value === 'string' ? value : ''
  const clip = (value, max) => String(value ?? '').replaceAll('\0', '').slice(0, max)
  const toBytes = value => {
    if (value instanceof ArrayBuffer) return new Uint8Array(value)
    if (ArrayBuffer.isView(value)) return new Uint8Array(value.buffer, value.byteOffset, value.byteLength)
    return null
  }
  const parseBig = text => nativeParse(String(text).replace(/"(?:[^"\\]|\\.)*"|-?\d{16,}(?![\d.eE])/g, m => m[0] === '"' ? m : `"${m}"`))
  const readFrame = value => {
    try {
      const bytes = toBytes(value)
      if (!bytes || bytes.length < 6 || bytes[0] !== 1) return null
      const text = new TextDecoder().decode(bytes.subarray(4))
      if (!text.startsWith('{')) return null
      return { cmd: bytes[1] | bytes[2] << 8, subCmd: bytes[3], body: nativeParse(text) }
    } catch { return null }
  }
  const fromBase64 = value => Uint8Array.from(atob(value), c => c.charCodeAt(0))
  const inflate = async bytes => {
    const format = bytes[0] === 0x1f && bytes[1] === 0x8b ? 'gzip' : 'deflate'
    return new Uint8Array(await new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream(format))).arrayBuffer())
  }
  const decodeBody = async (body, key) => {
    if (typeof body?.data !== 'string' || ![0, 1, 2, 3].includes(body.encrypt)) return null
    if (body.encrypt === 0) return parseBig(body.data)
    let bytes = fromBase64(body.encrypt === 1 ? body.data : decodeURIComponent(body.data))
    if (body.encrypt !== 1) {
      if (!key) throw new Error('missing-key')
      if (bytes.length < 48) throw new Error('short-frame')
      const cryptoKey = await crypto.subtle.importKey('raw', fromBase64(key), 'AES-GCM', false, ['decrypt'])
      bytes = new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: bytes.slice(0, 16), additionalData: bytes.slice(16, 32), tagLength: 128 }, cryptoKey, bytes.slice(32)))
    }
    return parseBig(new TextDecoder().decode(body.encrypt === 3 ? bytes : await inflate(bytes)))
  }
  const kindOf = raw => {
    const s = String(raw ?? '').toLowerCase()
    if (/photo|image|picture/.test(s)) return 'image'
    if (/video/.test(s)) return 'video'
    if (/voice|audio|record/.test(s)) return 'audio'
    if (/sticker|gif/.test(s)) return 'sticker'
    if (/file|doc|attach/.test(s)) return 'file'
    if (/link|url|recommended/.test(s)) return 'link'
    if (/location|map/.test(s)) return 'location'
    return 'other'
  }
  const safeUrl = value => {
    try { const u = new URL(String(value)); return String(value).length <= 1000 && (u.protocol === 'http:' || u.protocol === 'https:') ? u.href : null } catch { return null }
  }
  const normalizeMessage = (msg, isGroup = false, ownUid = '') => {
    try {
      if (!msg || typeof msg !== 'object') return null
      const content = msg.content && typeof msg.content === 'object' ? msg.content : {}
      const isRecall = Object.hasOwn(content, 'deleteMsg')
      const messageId = idText(isRecall ? content.globalMsgId : msg.msgId)
      if (!messageId || messageId === '0') return null
      const senderId = idText(msg.uidFrom)
      const isSelf = senderId === '0' || (!!ownUid && senderId === String(ownUid))
      const threadId = isGroup || isSelf ? idText(msg.idTo) : senderId
      if (!threadId || threadId === '0') return null
      const normalizedSenderId = isSelf ? String(ownUid || senderId) : senderId
      if (!normalizedSenderId) return null
      if (messageId.length > 500 || threadId.length > 200 || normalizedSenderId.length > 200 || messageId.includes('\0') || threadId.includes('\0') || normalizedSenderId.includes('\0')) return null
      const sentAt = Number(msg.ts) || Date.now()
      const originalText = typeof msg.content === 'string' ? msg.content : (content.text || content.description || content.title || '')
      const text = isRecall ? '' : clip(originalText, MAX_TEXT)
      let kind = kindOf(msg.msgType)
      const rawUrl = content.href || content.url
      const rawThumb = content.thumb
      if (kind === 'other' && rawUrl) kind = 'link'
      if (kind === 'other' && (content.latitude !== undefined || content.lat !== undefined)) kind = 'location'
      const rawTitle = String(content.title ?? content.fileName ?? content.name ?? '')
      const title = rawTitle.length <= 500 ? clip(rawTitle, 500) : ''
      const attachments = !isRecall && (rawUrl || rawThumb || title || kind !== 'other')
        ? [{ kind, url: safeUrl(rawUrl), thumbnailUrl: safeUrl(rawThumb), title }]
        : []
      const quoted = idText(msg.quote?.globalMsgId)
      const quotedMessageId = quoted && quoted !== '0' && quoted.length <= 500 ? quoted : null
      return {
        type: isRecall ? 'recall' : 'message', messageId, threadId, isGroup: !!isGroup,
        senderId: normalizedSenderId,
        senderName: isSelf ? '' : clip(msg.dName, 300), isSelf, sentAt: Math.max(1, Math.min(253402300799999, Math.trunc(sentAt))),
        text, contentKind: clip(msg.msgType || kind, 120), attachments: attachments.slice(0, 100), quotedMessageId,
      }
    } catch { return null }
  }
  /** Dữ liệu tới từ trang: chỉ chép đúng các trường của hợp đồng gửi CRM, trường lạ không bao giờ vào hàng đợi. */
  const pickMessage = m => {
    if (!m || typeof m !== 'object' || !['message', 'recall'].includes(m.type)) return null
    const [messageId, threadId, senderId] = [m.messageId, m.threadId, m.senderId].map(value => typeof value === 'string' ? value : '')
    if (!messageId || messageId.length > 500 || !threadId || threadId.length > 200 || !senderId || senderId.length > 200) return null
    return {
      type: m.type, messageId, threadId, isGroup: m.isGroup === true, senderId, senderName: clip(m.senderName, 300), isSelf: m.isSelf === true,
      sentAt: Math.max(1, Math.min(253402300799999, Math.trunc(Number(m.sentAt) || Date.now()))), text: clip(m.text, MAX_TEXT), contentKind: clip(m.contentKind, 120),
      attachments: list(m.attachments).slice(0, 100).filter(a => a && typeof a === 'object')
        .map(a => ({ kind: clip(a.kind, 60), url: safeUrl(a.url), thumbnailUrl: safeUrl(a.thumbnailUrl), title: clip(a.title, 500) })),
      quotedMessageId: typeof m.quotedMessageId === 'string' && m.quotedMessageId.length <= 500 ? m.quotedMessageId : null,
    }
  }
  const eventsFromPayload = (data, ownUid = '') => [
    ...list(data?.msgs).map(m => normalizeMessage(m, false, ownUid)),
    ...list(data?.groupMsgs).map(m => normalizeMessage(m, true, ownUid)),
  ].filter(Boolean)
  const SOCKET_COMMANDS = new Set([501, 510, 511, 521, 551])
  const eventsFromSocket = (cmd, payload, ownUid = '') => SOCKET_COMMANDS.has(Number(cmd)) ? eventsFromPayload(payload?.data, ownUid) : []
  // Trang bọc dữ liệu 0 tới 2 lớp: { error_code, data: { error_code, data } }.
  const layersOf = root => [root, root?.data, root?.data?.data].filter(v => v && typeof v === 'object')
  /** Nhận dạng một đối tượng trang vừa đọc, chỉ theo tên trường. Chỉ chép đúng ID và tên, không chép trường khác. */
  const readShape = (root, ownUid = '') => {
    const found = {}
    for (const data of layersOf(root)) {
      // Thông tin đăng nhập cũng chứa khoá phiên (zpw_enk): chỉ dùng để nhận ra đối tượng, không bao giờ chép.
      if (!found.loginUid && typeof data.zpw_enk === 'string' && idText(data.uid)) found.loginUid = idText(data.uid).slice(0, 200)
      const me = data.profile
      if (!found.profile && me && typeof me === 'object' && idText(me.userId)) found.profile = { uid: idText(me.userId).slice(0, 200), name: clip(me.displayName || me.zaloName, 200).trim() }
      if (!found.groups && data.gridInfoMap && typeof data.gridInfoMap === 'object') {
        found.groups = Object.entries(data.gridInfoMap).slice(0, 1000).map(([id, g]) => ({ id: id.slice(0, 200), name: clip(g?.name, 200).trim() })).filter(g => g.name)
      }
      // Danh sách chat ẩn đi kèm mã PIN: chỉ lấy ID để loại các chat đó.
      if (!found.hidden && Array.isArray(data.threads) && 'pin' in data) found.hidden = data.threads.map(t => idText(t?.thread_id)).filter(Boolean)
      if (!found.messages?.length) found.messages = eventsFromPayload(data, ownUid)
    }
    return found
  }
  const chatKey = chat => `${chat?.isGroup ? 'group' : 'direct'}:${String(chat?.threadId ?? '')}`
  const filterSelected = (rows, selected, hidden) => rows.filter(row => row?.threadId && !hidden.has(row.threadId) && selected.has(chatKey(row)))
  /**
   * Lấy mọi chat: thêm chat vừa có tin vào danh sách, xếp theo giờ tin mới nhất (`lastAt`), quá `max` thì bỏ chat có tin cũ nhất.
   * Chưa biết tên thì tạm dùng mã chat: CRM coi tên trùng mã là chưa có tên và điền sau. Tên tạm của nhóm (bắt đầu bằng `unnamed`) không gửi lên.
   */
  const includeChats = (selected, directory, rows, max, unnamed) => {
    const names = new Map(directory.map(chat => [chatKey(chat), chat.name]))
    const old = new Map(selected.map(chat => [chatKey(chat), chat]))
    const byKey = new Map(old)
    for (const row of rows) {
      const key = chatKey(row)
      const current = byKey.get(key)
      const known = current?.name
      const seen = names.get(key)
      const name = known && known !== row.threadId ? known : seen && !seen.startsWith(unnamed) ? seen : row.threadId
      const lastAt = Math.max(Number(current?.lastAt) || 0, Number(row.sentAt) || 0)
      byKey.set(key, { threadId: row.threadId, isGroup: !!row.isGroup, name, lastAt })
    }
    // sort ổn định: chat cùng giờ giữ thứ tự cũ.
    const chats = [...byKey.values()].sort((a, b) => (Number(a.lastAt) || 0) - (Number(b.lastAt) || 0)).slice(-max)
    const changed = chats.length !== old.size || chats.some(chat => old.get(chatKey(chat))?.name !== chat.name)
    return { chats, changed }
  }
  const utf8Size = value => new TextEncoder().encode(JSON.stringify(value)).byteLength
  const makeBatches = (rows, maxCount = 50, maxBytes = 400 * 1024) => {
    const sorted = [...rows].sort((a, b) => a.sentAt - b.sentAt || a.messageId.localeCompare(b.messageId))
    const batches = []; let batch = []
    for (const row of sorted) {
      const candidate = [...batch, row]
      if (batch.length && (candidate.length > maxCount || utf8Size(candidate) >= maxBytes)) { batches.push(batch); batch = [] }
      if (utf8Size([row]) >= maxBytes) continue
      batch.push(row)
    }
    if (batch.length) batches.push(batch)
    return batches
  }
  // Mã 4xx lạ (ví dụ 404 khi máy chủ tắt tính năng) là lỗi phía máy chủ: giữ tin lại, không bỏ.
  const classifyHttp = status => status >= 200 && status < 300 ? 'success' : status === 401 ? 'reauth' : status === 403 ? 'wrong-account' : status === 400 || status === 413 ? 'split' : 'retry'
  const retryDelay = (attempt, retryAfter = 0) => Math.min(300000, Math.max(Math.max(1000, Number(retryAfter) || 0), 1000 * (2 ** Math.min(8, Math.max(0, attempt)))))
  // Giới hạn tốc độ gọi Zalo (hàm thuần: phần nền giữ nhật ký trong chrome.storage.local). Ngày tính theo giờ Việt Nam (UTC+7).
  const PACE = { MIN_GAP_MS: 30000, JITTER_MS: 30000, HOUR_CAP: 60, DAY_CAP: 200 }
  const VN_OFFSET = 7 * 3600000, HOUR_MS = 3600000, DAY_MS = 86400000
  const vnDay = ms => new Date(ms + VN_OFFSET).toISOString().slice(0, 10)
  // `pace` chỉ để test rút ngắn thời gian chờ; mặc định là PACE.
  const nextCallAt = (log, now, rand, pace = PACE) => {
    const calls = list(log?.calls).filter(n => Number.isFinite(n))
    let at = now
    if (calls.length) at = Math.max(at, calls[calls.length - 1] + pace.MIN_GAP_MS + Math.floor(rand * pace.JITTER_MS))
    const recent = calls.filter(n => n > now - HOUR_MS)
    if (recent.length >= PACE.HOUR_CAP) at = Math.max(at, recent[recent.length - PACE.HOUR_CAP] + HOUR_MS)
    const today = vnDay(now)
    if (calls.filter(n => vnDay(n) === today).length >= PACE.DAY_CAP) at = Math.max(at, (Math.floor((now + VN_OFFSET) / DAY_MS) + 1) * DAY_MS - VN_OFFSET)
    return at
  }
  const recordCall = (log, now) => ({ calls: [...list(log?.calls).filter(n => Number.isFinite(n) && n >= now - 48 * HOUR_MS), now] })
  /** Gói xin tin cũ đúng định dạng sendWs của zca-js: version 1, cmd (little-endian), subCmd 1, rồi JSON. Chỉ cmd 510 (chat cá nhân) và 511 (nhóm). */
  const encodeOldRequest = (cmd, lastId, reqId) => {
    if (cmd !== 510 && cmd !== 511) return null
    if (lastId !== null && !(typeof lastId === 'string' && /^\d{1,30}$/.test(lastId))) return null
    const json = new TextEncoder().encode(JSON.stringify({ first: true, lastId, preIds: [], req_id: String(reqId) }))
    const out = new Uint8Array(4 + json.length)
    out.set([1, cmd & 255, cmd >> 8, 1])
    out.set(json, 4)
    return out
  }
  // Chỉ những hằng số này được lưu hoặc vào báo cáo: mọi chuỗi khác từ trang đều thành 'khac'.
  const PROBE_REASONS = new Set(['da-gui', 'khong-co-socket', 'qua-som', 'sai-lenh', 'khong-co-hook', 'khac-trang', 'khac-socket'])
  const probeReason = value => PROBE_REASONS.has(value) ? value : 'khac'
  /** Mã lỗi khác 0 của Zalo (chỉ là số nguyên), tìm ở tầng ngoài và trong `data` của từng nguồn; không có thì 0. */
  const errorCodeOf = (...sources) => {
    for (const source of sources) for (const value of [source?.error_code, source?.data?.error_code]) {
      if (typeof value === 'number' && Number.isSafeInteger(value) && value !== 0) return value
    }
    return 0
  }
  const api = { probeReason, errorCodeOf, encodeOldRequest, PACE, vnDay, nextCallAt, recordCall, SOCKET_COMMANDS, toBytes, idText, readShape, parseBig, readFrame, decodeBody, normalizeMessage, pickMessage, eventsFromPayload, eventsFromSocket, chatKey, filterSelected, includeChats, utf8Size, makeBatches, classifyHttp, retryDelay, kindOf }
  globalThis.ZaloExtensionCore = api
  if (typeof module !== 'undefined' && module.exports) module.exports = api
})()
