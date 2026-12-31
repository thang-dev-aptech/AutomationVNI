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
      const cliMsgId = isSelf ? idText(msg.cliMsgId) : '' // chỉ để đếm clientId có quay lại không; pickMessage không chép
      const quoted = idText(msg.quote?.globalMsgId)
      const quotedMessageId = quoted && quoted !== '0' && quoted.length <= 500 ? quoted : null
      return {
        type: isRecall ? 'recall' : 'message', messageId, threadId, isGroup: !!isGroup,
        senderId: normalizedSenderId,
        senderName: isSelf ? '' : clip(msg.dName, 300), isSelf, sentAt: Math.max(1, Math.min(253402300799999, Math.trunc(sentAt))),
        text, contentKind: clip(msg.msgType || kind, 120), attachments: attachments.slice(0, 100), quotedMessageId,
        ...(cliMsgId && cliMsgId !== '0' && cliMsgId.length <= 30 ? { cliMsgId } : {}),
      }
    } catch { return null }
  }
  /** Dữ liệu tới từ trang: chỉ chép đúng các trường của hợp đồng gửi CRM, trường lạ không bao giờ vào hàng đợi. */
  const pickMessage = m => {
    if (!m || typeof m !== 'object' || !['message', 'recall'].includes(m.type)) return null
    const [messageId, threadId, senderId] = [m.messageId, m.threadId, m.senderId].map(value => typeof value === 'string' ? value : '')
    if (!messageId || messageId.length > 500 || !threadId || threadId.length > 200 || !senderId || senderId.length > 200) return null
    // Ảnh người gửi (chỉ trang mới gắn, khi đã đồng ý) đi cùng số phiên bản lựa chọn: thiếu hay sai một trong hai thì bỏ cả hai, không để null.
    const photo = m.isGroup === true && Number.isSafeInteger(m.peopleVersion) && m.peopleVersion >= 0 ? chatAvatar(m.senderAvatar, false) : null
    return {
      ...(photo ? { senderAvatar: photo, peopleVersion: m.peopleVersion } : {}),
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
  // ── Hồ sơ chính chủ (kế hoạch 16/12): ảnh đại diện và trạng thái số, KHÔNG chép chữ số ──
  /**
   * Miền ảnh đại diện được nhận, so đúng cả tên miền: cỡ ảnh, rồi có thể thêm số máy chủ (Zalo Web thật dùng cả s120- lẫn s160-26-).
   * Giữ trùng với ZaloPersonalProfileRules.AvatarHostRegex ở backend: ảnh từ miền khác bị bỏ, CRM hiện chữ cái đầu.
   */
  const AVATAR_HOST = /^(?:s\d{1,3}-(?:\d{1,3}-)?)?ava(-grp)?-talk\.zadn\.vn$/
  const PHONE_STATUSES = new Set(['full', 'hidden', 'missing', 'unverified'])
  /**
   * Máy chủ ảnh kiểu mới của Zalo (s120-26-…) ký từng ảnh: `?key=<chữ ký>&time=<hạn, giây>`. Chỉ nhận đúng hai tham số này, đúng thứ tự;
   * chữ ký chỉ mở được chính ảnh đó. Trùng ZaloPersonalProfileRules.SignedQueryRegex ở backend.
   */
  const AVATAR_SIGNED = /\?key=[A-Za-z0-9_-]{1,100}&time=(\d{1,13})$/
  /** Ảnh hợp lệ: HTTPS, đúng miền trong AVATAR_HOST, cổng mặc định, không thông tin đăng nhập, không tham số nào ngoài chữ ký ảnh, không phần sau #. */
  const validAvatarUrl = value => {
    if (typeof value !== 'string' || !value || value.length > 500 || /[\x00-\x20\\\x7f-\uffff]/.test(value) || /[?#]/.test(value.replace(AVATAR_SIGNED, ''))) return false
    try {
      const u = new URL(value)
      return u.protocol === 'https:' && !u.port && !u.username && !u.password && AVATAR_HOST.test(u.hostname)
        && u.pathname.length > 1 && value.startsWith(`https://${u.hostname}/`)
    } catch { return false }
  }
  /**
   * Ảnh của một chat, null khi không hợp lệ. Ảnh nhóm phải ở máy chủ ảnh nhóm và ảnh người thì không: nhóm chưa đặt ảnh được Zalo Web
   * ghép từ ảnh của vài thành viên, không được lấy một trong số đó làm ảnh nhóm. Trùng ZaloPersonalProfileRules.ChatAvatar ở backend.
   */
  const chatAvatar = (value, isGroup) => validAvatarUrl(value) && !!AVATAR_HOST.exec(new URL(value).hostname)[1] === !!isGroup ? value : null
  /** Cùng một ảnh ở các cỡ khác nhau (tên máy chủ s120- hay s160-26-, hoặc mục số ngay trước tên tệp như /120/) hay ở các lần ký khác nhau có cùng khoá, để đổi cỡ, đổi chữ ký không bị coi là đổi ảnh. */
  const avatarKey = url => url ? url.replace(AVATAR_SIGNED, '').replace(/^https:\/\/s\d{1,3}-(?:\d{1,3}-)?/, 'https://').replace(/\/\d{1,3}(?=\/[^/]+$)/, '') : ''
  const AVATAR_RENEW_S = 7 * 24 * 3600
  /** Ảnh vừa thấy có đáng thay ảnh đang giữ không: ảnh khác, hoặc cùng ảnh mà hạn chữ ký xa hơn ít nhất 7 ngày (để ảnh ở CRM không hết hạn, mà không gửi lại mỗi lần Zalo ký). */
  const newerAvatar = (kept, seen) => {
    if (!seen || avatarKey(seen) !== avatarKey(kept)) return !!seen
    const until = url => Number(AVATAR_SIGNED.exec(url)?.[1] ?? Infinity)
    return until(seen) - until(kept) >= AVATAR_RENEW_S
  }
  /** Ảnh trong một dòng của danh sách chat: chỉ nhận khi có đúng một ảnh hợp lệ. `bo` cho báo cáo biết vì sao ảnh bị bỏ:
   * tên máy chủ lạ, hoặc `nhom-ghep` (ảnh thành viên trong dòng nhóm), `nhieu-anh`, `sai-dang` (máy chủ đúng, địa chỉ sai dạng). Không có đường dẫn. */
  const rowAvatar = (urls, isGroup) => {
    const found = new Map(), bo = new Set()
    for (const url of urls) {
      if (chatAvatar(url, isGroup)) { if (!found.has(avatarKey(url))) found.set(avatarKey(url), url) } else {
        const host = avatarHost(url)
        if (host) bo.add(!AVATAR_HOST.test(host) ? host : isGroup && validAvatarUrl(url) ? 'nhom-ghep' : 'sai-dang')
      }
    }
    if (found.size > 1) bo.add('nhieu-anh')
    return { url: found.size === 1 ? [...found.values()][0] : null, bo: [...bo] }
  }
  const avatarHost = url => { try { const u = new URL(url); return u.protocol === 'https:' && /^[a-z0-9.-]{4,80}$/.test(u.hostname) ? u.hostname : '' } catch { return '' } }
  /**
   * Cùng bảng quy tắc với ZaloPersonalProfileRules.ClassifyPhone ở backend, nhưng CHỈ trả trạng thái:
   * chữ số không bao giờ rời hàm này. 'full' ở đây chỉ nghĩa là "trông như một số di động VN", backend mới xác nhận.
   */
  const classifyOwnPhone = raw => {
    if (raw === null || raw === undefined) return 'missing'
    if (typeof raw !== 'string' || raw.includes('\uFEFF')) return 'unverified' // U+FEFF: trim của JS bỏ, của .NET thì không
    const value = raw.trim()
    if (!value) return 'missing'
    if (value.length > 40) return 'unverified'
    if (/[*xX•●·∙⋅…]/.test(value)) return 'hidden'
    if (!/^\+?[0-9](?:[0-9 .\-()]{6,22})[0-9]$/.test(value)) return 'unverified'
    const digits = value.replace(/[^0-9]/g, '')
    const vietnamese = (digits.length === 10 && digits[0] === '0') || (digits.length === 11 && digits.startsWith('84'))
    if (!vietnamese || (value.startsWith('+') && !digits.startsWith('84'))) return 'unverified'
    // Đầu số di động 3/5/7/8/9, như VietnamesePhoneNormalizer ở backend.
    const local = digits.length === 11 ? `0${digits.slice(2)}` : digits
    return '35789'.includes(local[1]) ? 'full' : 'unverified'
  }
  /** Phần hồ sơ đọc được từ object `profile` của trang: chỉ có khoá nào khi trang có trường đó (thiếu trường = chưa biết, không phải xoá). */
  const readOwnProfile = me => {
    const out = {}
    if (Object.hasOwn(me, 'avatar')) out.avatar = validAvatarUrl(me.avatar) ? me.avatar : null
    if (Object.hasOwn(me, 'phoneNumber')) out.phone = classifyOwnPhone(me.phoneNumber)
    return out
  }
  const validObservedAt = v => Number.isSafeInteger(v) && v >= 1577836800000 && v <= 253402300799999
  /**
   * Phần hồ sơ đã kiểm từ một sự kiện 'profile' của trang: ảnh (URL hợp lệ hoặc null) và trạng thái số, mỗi phần kèm giờ thấy.
   * Không có trường nào mang chữ số: phần nền bỏ mọi trường khác của sự kiện.
   */
  const profileParts = event => {
    const out = {}
    const a = event?.avatar
    if (a && typeof a === 'object' && validObservedAt(a.observedAt) && (a.url === null || validAvatarUrl(a.url))) out.avatar = { url: a.url, observedAt: a.observedAt }
    const p = event?.phone
    if (p && typeof p === 'object' && validObservedAt(p.observedAt) && PHONE_STATUSES.has(p.status)) out.phone = { status: p.status, observedAt: p.observedAt }
    return out
  }
  /** Gộp phần mới vào bản chờ gửi của đúng liên kết và UID: mỗi phần giữ lần thấy mới nhất. Bản chờ của liên kết khác bị thay. `rev` tăng khi có đổi. */
  const mergeProfile = (pending, parts, link, uid) => {
    const base = pending && pending.link === link && pending.uid === uid ? pending : { link, uid, rev: 0 }
    const next = { ...base }
    let changed = base !== pending
    for (const key of ['avatar', 'phone']) {
      const part = parts[key]
      if (!part) continue
      const old = base[key]
      if (old && old.observedAt > part.observedAt) continue
      if (old && old.observedAt === part.observedAt && (key === 'avatar' ? old.url === part.url : old.status === part.status)) continue
      next[key] = part
      changed = true
    }
    if (!changed) return pending
    next.rev = (base.rev || 0) + 1
    return next.avatar || next.phone ? next : null
  }
  /**
   * Thân PUT profile. Chữ số không bao giờ tới đây: 'full' (trang có số đầy đủ) gửi thành 'unverified' cho tới khi có đường truyền riêng
   * giữa trang và tiện ích (kế hoạch 16/12, mục 3.2). Backend và CRM đã sẵn cho 'full' kèm số.
   */
  const profileBody = pending => ({
    zaloUserId: pending.uid,
    ...(pending.avatar ? { avatar: { observedAt: pending.avatar.observedAt, url: pending.avatar.url } } : {}),
    ...(pending.phone ? { phone: { observedAt: pending.phone.observedAt, status: pending.phone.status === 'full' ? 'unverified' : pending.phone.status } } : {}),
  })
  // Trang bọc dữ liệu 0 tới 2 lớp: { error_code, data: { error_code, data } }.
  const layersOf = root => [root, root?.data, root?.data?.data].filter(v => v && typeof v === 'object')
  /** Nhận dạng một đối tượng trang vừa đọc, chỉ theo tên trường. Chỉ chép đúng ID và tên, không chép trường khác. */
  const readShape = (root, fallbackUid = '') => {
    const found = {}
    const layers = layersOf(root)
    // UID chuẩn hoá tin: chính object có thông tin đăng nhập thì dùng UID đó, nếu không thì UID đang biết trước khi áp object (fallbackUid).
    for (const data of layers) if (!found.loginUid && typeof data.zpw_enk === 'string' && idText(data.uid)) found.loginUid = idText(data.uid).slice(0, 200)
    const uid = found.loginUid || fallbackUid || ''
    found.uid = uid
    for (const data of layers) {
      // Thông tin đăng nhập cũng chứa khoá phiên (zpw_enk): chỉ dùng để nhận ra đối tượng, không bao giờ chép.
      const me = data.profile
      if (!found.profile && me && typeof me === 'object' && idText(me.userId)) found.profile = { uid: idText(me.userId).slice(0, 200), name: clip(me.displayName || me.zaloName, 200).trim(), ...readOwnProfile(me) }
      // Gói phiên đăng nhập có tên của chính tài khoản nhưng không kèm UID.
      if (!found.selfName && data.logged === true && 'session_chat_valid' in data && typeof data.info?.name === 'string') found.selfName = clip(data.info.name, 200).trim()
      if (!found.groups && data.gridInfoMap && typeof data.gridInfoMap === 'object') {
        found.groups = Object.entries(data.gridInfoMap).slice(0, 1000).map(([id, g]) => ({ id: id.slice(0, 200), name: clip(g?.name, 200).trim() })).filter(g => g.name)
      }
      // Danh sách chat ẩn đi kèm mã PIN: chỉ lấy ID để loại các chat đó.
      if (!found.hidden && Array.isArray(data.threads) && 'pin' in data) found.hidden = data.threads.map(t => idText(t?.thread_id)).filter(Boolean)
      if (!found.messages?.length) found.messages = eventsFromPayload(data, uid)
    }
    return found
  }
  const chatKey = chat => `${chat?.isGroup ? 'group' : 'direct'}:${String(chat?.threadId ?? '')}`
  /** Mọi khoá tương đương của một chat: nhóm mã số có hoặc không có "g" là một nhóm; mã khác (không phải số/g-số) chỉ có đúng khoá của nó. */
  const chatKeyForms = chat => { const id = chat?.isGroup ? canonicalGroupId(String(chat.threadId ?? '')) : ''; return id ? [chatKey({ isGroup: true, threadId: id }), chatKey({ isGroup: true, threadId: `g${id}` })] : [chatKey(chat)] }
  /** Chat ẩn: nhóm theo mã chuẩn (có hoặc không có "g"), chat 1-1 theo mã đúng như danh sách ẩn. Mọi chỗ quyết định chat ẩn dùng hàm này. */
  const isHiddenChat = (hidden, chat) => !!hidden && !!chat && (hidden.has(chat.threadId) || (!!chat.isGroup && isHiddenGroup(hidden, String(chat.threadId ?? ''))))
  const filterSelected = (rows, selected, hidden) => rows.filter(row => row?.threadId && !isHiddenChat(hidden, row) && selected.has(chatKey(row)))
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
      byKey.set(key, { threadId: row.threadId, isGroup: !!row.isGroup, name, lastAt, ...(current?.avatar ? { avatar: current.avatar } : {}) })
    }
    // sort ổn định: chat cùng giờ giữ thứ tự cũ.
    const chats = [...byKey.values()].sort((a, b) => (Number(a.lastAt) || 0) - (Number(b.lastAt) || 0)).slice(-max)
    const changed = chats.length !== old.size || chats.some(chat => old.get(chatKey(chat))?.name !== chat.name)
    return { chats, changed }
  }
  // ── Danh sách hội thoại có sẵn trong trình duyệt (1.6.0) ──
  const CONVERSATION_MAX = 600
  /**
   * Từ bản ghi kho `conversation` của IndexedDB (chỉ hai trường userId, isGroup được đọc): nhóm (isGroup === true, userId dạng g<số> hoặc <số>) → mã đã bỏ "g";
   * chat 1-1 (isGroup === false, userId chuỗi số 1-30 ký tự). Bỏ trùng, tối đa CONVERSATION_MAX. Không đọc, không trả trường nào khác.
   * `read` = số bản ghi xét (trước bỏ trùng), `bad` = số bản ghi sai dạng.
   */
  const conversationChats = records => {
    const input = Array.isArray(records) ? records.slice(0, CONVERSATION_MAX) : []
    const seen = new Set()
    const chats = []
    let bad = 0
    for (const record of input) {
      const userId = record?.userId
      const isGroup = record?.isGroup
      let chat = null
      if (isGroup === true) { const id = canonicalGroupId(userId); if (id) chat = { threadId: id, isGroup: true } }
      else if (isGroup === false && typeof userId === 'string' && /^\d{1,30}$/.test(userId)) chat = { threadId: userId, isGroup: false }
      if (!chat) { bad++; continue }
      const key = chatKey(chat)
      if (seen.has(key)) continue
      seen.add(key)
      chats.push(chat)
    }
    return { chats, read: input.length, bad }
  }
  /**
   * Nối thêm chat chưa có vào `selected` cho tới khi đủ `max`; không bao giờ xoá, đổi thứ tự hay sửa chat có sẵn.
   * Tên chat mới: tên đã biết trong `names` (Map khoá chat → tên, bỏ tên tạm bắt đầu bằng `unnamed`), không thì mã chat. lastAt = 0.
   */
  const fillChats = (selected, rows, max, names, unnamed = UNNAMED_PREFIX_DEFAULT) => {
    const chats = [...selected]
    // Nhóm có thể đã nằm trong danh sách với mã có hoặc không có "g": coi hai dạng là một.
    const forms = chatKeyForms
    const have = new Set(chats.flatMap(forms))
    const added = []
    for (const row of rows) {
      if (chats.length >= max) break
      const key = chatKey(row)
      if (forms(row).some(form => have.has(form))) continue
      forms(row).forEach(form => have.add(form))
      const known = names?.get?.(key)
      const chat = { threadId: row.threadId, isGroup: !!row.isGroup, name: known && known !== row.threadId && !String(known).startsWith(unnamed) ? known : row.threadId, lastAt: 0 }
      chats.push(chat)
      added.push(chat)
    }
    return { chats, added }
  }
  /** Báo cáo danh sách hội thoại: chỉ số nguyên ≥ 0 và khopKho (boolean hoặc null). */
  const LIST_COUNTERS = ['soDoc', 'soHopLe', 'soAn', 'soMoi', 'soBoHong', 'boQuaNhieuTab', 'boQuaChuaBietAn', 'boQuaDangKhoiPhuc', 'boQuaSaiTheHe', 'boQuaSaiTaiLieu', 'hoanPutNhieuTab']
  const cleanListReport = value => ({ khopKho: typeof value?.khopKho === 'boolean' ? value.khopKho : null, ...Object.fromEntries(LIST_COUNTERS.map(key => [key, Number.isSafeInteger(value?.[key]) && value[key] >= 0 ? value[key] : 0])) })
  // ── Đồng bộ ban đầu (17/12/2026): công cụ đo dạng gói. Chỉ tên trường an toàn và số lượng, không bao giờ có giá trị. ──
  // Tên trường có thật trong zca-js (commit 7d514b9, src/models và src/apis): khoá ở đầu dòng/sau { , ; trong khai báo type/interface và object literal,
  // bỏ chú thích, bỏ khoá bắt đầu bằng chữ hoa, khoá 1–2 ký tự, khoá > 40 ký tự hoặc > 3 chữ số. 767 tên. Trích bằng:
  //   node <scratchpad>/extract-fields.mjs <zca-js>/src/src   (một lần; danh sách là hằng tĩnh, không chạy lại lúc chạy)
  // Chỉ khoá trùng CHÍNH XÁC (phân biệt hoa thường) một tên ở đây mới được ghi vào báo cáo; khoá khác là `?`.
  const FIELD_NAMES = new Set(`
    abort accept acceptMember accept_stranger_call accountId accountStatus account_id act action actionId actionType actions actiontime actorId
    addFriendPrivacy addMemberOnly add_friend_via_contact add_friend_via_group add_friend_via_phone add_friend_via_qr addr address adminIds admins
    agent albumId alias allowAddNewOption allowMultiChoices allow_add_new_option allow_multi_choices archived_chat_status artist attach attachment
    attachments avatar avatarPath avatarSize avatarSource avatar_25 avatar_size avt banDuration bank_logo bank_name bank_number banks bannFeature
    batchTimeout bgavatar bin binBank biz bizPkg bkUrl bk_full_avatar bkt block blockFutureInvite blockName blocked blocked_members boardType
    boardVersion board_type body cMsgID callback catalogId catalogName catalogPhoto catalog_id catalog_name catalog_photo cate cateId cate_id
    changed_profiles chatEntries checksum checksumSha childnumber chunkContent chunkId cid cipher_key cliLang cliMsgId cliMsgIdUndo cliMsgType
    clientFileId clientId clientLang client_msg_id client_version closed cmd cmi code collapseId collapseMsgListConfig collapseXItem collapseYItem
    color companions computer_name config_vesion configurable confirmTimeout connected connection contactUid containType content contentType continue
    conv_type conver convers conversationId conversations convertible convsGroup convsUser cookie cookies count countUnread cover createLink
    createTime create_time createdAt createdTime createdTs created_at created_time creator creatorId creatorUid cta_catalog cta_profile ctx
    currency_unit currentMems currentTime cursor customText dName data dataInfo dataUrl data_list decorLog default delInvitaionIds delPhotoIds
    delPhotos deleteMsg deliveredUids delivered_messages delivereds desc description dest destId destType destUid deviceName devices dirtyMedia
    disconnected displayName display_name display_on_recommend_friend display_seen_status dob dpn duration e2ee editTime editorId effectId eid email
    emoji enKeywords enName enable enableMsgHistory enable_add enable_biz_label enable_cate enable_media_store enabled enabledCheckOCR
    enabledMultiLayer encIdentity encSignature encryptParams encrypted_data encrypted_params endTime enk enumerable err errMap error errorMap
    errorMembers error_code error_data error_maps error_message errors eventId eventType exCateIds expiration_date expireTime expiredDuration
    expiredTime expiredTs expired_time ext extInfo extMsgProp extention extra extraData extraInfo fReqInfo fType fail fdata featureId fid fids field
    file fileCount fileData fileExt fileId fileName filePath fileSize fileType fileUrl filename files finished first firstLaunchTime fkey floatMenuPos
    friendId friend_event friend_ids friend_pversion_map from fromD fromUid fss fssInfo fullAvt full_avatar fwLvl gMsgID gdesc gender gid gif globalId
    globalMsgId globalUids global_msg_id gmi gname grCreatorInfo grId grid gridInfoMap gridVerMap grid_message_map grids group groupChatEntries
    groupId groupInfo groupLayoutId groupMediaMsg groupMsgs groupName groupRelateds groupSeens groupSetting groupTopic groupType group_event group_id
    group_link guggy hasMore hasMoreMember has_more hdSize hdUrl headers height hidden hideGroupInfo hideVotePreview holder_name host href icon
    iconPreview iconUrl idInGroup idTo ids image imei incInvalid indentSize index info invPerPage invitations inviterInfo isActive isActivePC
    isActiveWeb isAdd isAnonymous isApprove isBlockFeed isBlocked isDefault isE2EE isEnable isFiltered isFilteredByPhase isFilteredByTimeJoin isFr
    isGroup isGroupLayout isOA isOld isPC isPostSocial isRootDel isSafe isSeen isSeenFriendReq isSelf isValid is_anonymous is_default is_friend
    is_group is_hidden is_hide_vote_preview is_requested is_requesting item itemId itemIds items jcp joinAppr joined jxl key keyword keywords label
    labelData lang language lastActionId lastActionIdOther lastActionTime lastCliMsgId lastGroupId lastId lastMessage lastModified lastMsgId
    lastOnline lastProductId lastTs lastUpdateTime lastUpdateTs last_id last_product_id last_type len limit link link_expired_time list_ts localMsgIds
    lockCreatePoll lockCreatePost lockSendMsg lockViewMember logSrcType logged logo m4aUrl mSTs masterId max maxMember maxMsgId mcount media
    mediaTitle memVerList member memberError memberIds memberPage memberType memberTypes member_avatar_size members membersTypes mentionInfo mentions
    message messages meta metaData metadata method minMsgId modifiedTime more mpage msg msgFinal msgId msgIds msgInfo msgInfos msgJumpId msgType
    msg_type msg_warning_type msgs muteMode muteType myBanks myResp name nameAccBank nameChanged name_eng needPin needResync newAdminId new_options
    new_pin nextPhotoId noiseUids normal normalUrl notify nretry numAccBank num_vote oaInfo oa_status objId objectData offset oldBoardVersion oldTopic
    oldVersion old_messages old_reactions onDeviceStatus onProgress onlines onlyMe optionId option_id option_ids options order oriUrl origin original
    others ownerId ownerStatus owner_id page param params paramsExt parsed partition path payload pendingApprove permission phone phoneNumber
    phonebook_version phones photoId photos pin pinAct pinned pkgId platformType pmsg pollId poll_id poll_type pos preIds predefine preview
    previewThumb prgama price priority processed productId productIds productName product_id product_ids product_name product_photos profile profiles
    properties propertyExt props purpose qmsg qmsgAttach qmsgCliId qmsgId qmsgOwner qmsgTTL qmsgTs qmsgType qrCodeUrl qrPath queries query question
    quick_message_status quote rIcon rMsg rType rawUrl react_list reaction realMsgId reason receive_message recommInfo recommItemType recommItems
    recommSrc recommTime recommType recurrence redirect reference reject rejectMember remindType reminderId removedsGroup repeat repeatData repeatInfo
    reportId reqSrc reqsrc requireId resolve respondedByMe responseMem results retry retryOnClose rmsg role rootMsgId sSrcStr sSrcType saveToFile
    scope sdob search_key_word seen seenUids seen_messages seens senderId senderName senderUid session_chat_valid setTitle setTopicOnly setting
    setting_2FA_status setting_start_page settings short_name shouldParseLinkOrContact show_online_status sid signAdminMsg signal silent size source
    sourceId sourceUrl sources spMtn sp_mtn src srcId srcInteraction srcParams srcReq srcType start startTime status stickerId stickerSpriteUrl
    stickerUrl stickerWebpUrl sticker_id streamUrl stream_icon styles subCmd subType success sucessMembers sugg_gif sugg_guggy sugg_sticker suggestWay
    sync_event systemTime tenor_sticker_map text textKey textProperties threadID threadId threadIds thread_id threads thumb thumbImg thumbUrl
    thumbnail thumbnailUrl time timeout timer times title toId toIds toUid toid token topOut topOutImprTimeOut topOutTimeOut topic topicId topicType
    topics total totalChunk totalConversations totalFrames totalIds totalImage totalItemInGroup totalMember totalPending totalProduct totalSize
    tsJoinGroup tsMsg ttl type typing uid uidFrom uidTo uids uin unchanged_profiles unchangedsGroup unchangeds_profile undo updateId updateMembers
    updateMems updateTime updated_at updated_time upgrade upload_attachment urgency uri url userAgent userId userInfo userKey user_mode user_name
    user_submit username users utils value ver version versionCatalog version_catalog version_list_catalog version_ls_catalog viKeywords video
    videoUrl view_birthday viewerKey visibility voiceUrl voted votedOptionIds voted_option_ids voters votes website weight width word_search writable
    zaloName zalo_name zsource
  `.trim().split(/\s+/))
  const SHAPE_KEY = /^[A-Za-z_][A-Za-z0-9_]{0,39}$/
  /** Khoá giống mã (quá 40 ký tự, ký tự lạ hoặc hơn 3 chữ số) làm cả object thành map. */
  const shapeKey = key => SHAPE_KEY.test(key) && (key.match(/[0-9]/g) || []).length <= 3
  const knownShapeKey = key => FIELD_NAMES.has(key)
  const SHAPE_DEPTH = 4
  const SHAPE_MAX_KEYS = 30
  const SHAPE_MAX_LEN = 300
  const SHAPE_BUDGET = 300
  const SHAPE_ROWS = 150
  /**
   * Dạng của một giá trị trang vừa đọc. Object → `{a,b{…},c[…]}` (khoá xếp theo chữ cái); object có khoá không an toàn hoặc trên 40 khoá
   * → `:map{dạng một giá trị}` (khoá của map không bao giờ được ghi); mảng → `[dạng phần tử object đầu tiên]`; giá trị đơn → chỉ tên khoá.
   * Trả { sig, max }: `max` là mảng hoặc map lớn nhất gặp được. Đi qua tối đa SHAPE_BUDGET nút để không làm chậm trang.
   */
  const shapeOf = root => {
    let max = 0
    let budget = SHAPE_BUDGET
    const walk = (value, left) => {
      if (!value || typeof value !== 'object') return ''
      if (ArrayBuffer.isView(value) || value instanceof ArrayBuffer) return '' // dữ liệu nhị phân: không duyệt từng byte
      if (--budget < 0) return '…'
      if (Array.isArray(value)) {
        max = Math.max(max, value.length)
        if (left <= 0) return '[…]'
        let sample
        for (let i = 0; i < value.length && i < 20; i++) if (value[i] && typeof value[i] === 'object') { sample = value[i]; break }
        return `[${sample ? walk(sample, left - 1) : ''}]`
      }
      const keys = Object.keys(value)
      if (keys.length > 40 || keys.some(key => !shapeKey(key)) || keys.filter(key => !knownShapeKey(key)).length > 1) {
        max = Math.max(max, keys.length)
        if (left <= 0) return ':map'
        let sample
        for (const key of keys.slice(0, 20)) if (value[key] && typeof value[key] === 'object') { sample = value[key]; break }
        return `:map${sample ? walk(sample, left - 1) : ''}`
      }
      if (left <= 0) return '{…}'
      const parts = keys.sort().slice(0, SHAPE_MAX_KEYS).map(key => (knownShapeKey(key) ? key : '?') + walk(value[key], left - 1))
      return `{${parts.join(',')}${keys.length > SHAPE_MAX_KEYS ? ',…' : ''}}`
    }
    let sig = ''
    try { sig = walk(root, SHAPE_DEPTH).replace(/^:/, '') } catch { sig = '' }
    if (sig.length > SHAPE_MAX_LEN) sig = `${sig.slice(0, SHAPE_MAX_LEN - 1)}…`
    return { sig, max }
  }
  const createShapeTable = () => ({ rows: new Map(), other: 0 })
  /** Cộng một lần thấy vào bảng: khoá là nguồn và dạng; `t` là giây kể từ lúc trang mở. Bảng đủ SHAPE_ROWS dòng thì dạng mới chỉ được đếm vào `other`. */
  const noteShape = (table, source, value, t) => {
    const { sig, max } = shapeOf(value)
    if (!sig) return false
    const key = `${source}|${sig}`
    const row = table.rows.get(key)
    if (row) { row.n++; if (max > row.max) row.max = max; return true }
    if (table.rows.size >= SHAPE_ROWS) { table.other++; return true }
    table.rows.set(key, { nguon: source, dang: sig, n: 1, t: Math.max(0, Math.trunc(t) || 0), max })
    return true
  }
  const shapeRows = table => [...table.rows.values()].map(row => ({ ...row })).sort((a, b) => a.t - b.t)
  const SHAPE_SOURCE = /^(json|worker|ws\d{1,4}(\.\d{1,3})?)$/
  const SHAPE_TEXT = /^[A-Za-z0-9_{}[\],:…?]{1,300}$/
  const count = value => Number.isSafeInteger(value) && value >= 0
  const FIELD_LIST = [...FIELD_NAMES]
  /**
   * Bộ phân tích dạng gói theo đúng ngữ pháp của shapeOf. Trả true khi `dang` đúng ngữ pháp và mọi tên trường đọc trọn đều thuộc FIELD_NAMES (hoặc `?`).
   *   gốc  := value | 'map' value                (shapeOf bỏ ':' đầu của gốc)
   *   value := '' | '…' | obj | arr | ':map' value
   *   obj   := '{}' | '{…}' | '{' name value (',' name value)* [',…'] '}'        name := FIELD_NAME | '?'
   *   arr   := '[' value ']'
   * Chữ số chỉ nằm trong một FIELD_NAME. Dòng dài đúng SHAPE_MAX_LEN và kết thúc bằng '…' là dòng bị cắt: hết chuỗi giữa chừng được chấp nhận,
   * tên bị cắt dở phải là tiền tố của một tên thật (hoặc của `?`/`map`).
   */
  const validShape = dang => {
    const cutOff = dang.length === SHAPE_MAX_LEN && dang.endsWith('…')
    const text = cutOff ? dang.slice(0, -1) : dang
    let i = 0
    const END = { end: true }
    const bad = () => { throw new Error('dang') }
    const peek = () => { if (i >= text.length) { if (cutOff) throw END; return '' } return text[i] }
    const prefixOk = part => part === 'map' || 'map'.startsWith(part) || FIELD_LIST.some(name => name.startsWith(part))
    const readName = () => {
      if (peek() === '?') { i++; return }
      const m = /^[A-Za-z_][A-Za-z0-9_]*/.exec(text.slice(i))
      if (!m) bad()
      i += m[0].length
      if (i >= text.length && cutOff) { if (!prefixOk(m[0])) bad(); throw END }
      if (!FIELD_NAMES.has(m[0])) bad()
    }
    const value = () => {
      const c = peek()
      if (c === '{') return obj()
      if (c === '[') { i++; value(); if (peek() !== ']') bad(); i++; return }
      if (c === ':') {
        i++
        for (const ch of 'map') { if (peek() !== ch) bad(); i++ }
        return value()
      }
      if (c === '…') { i++; return }
      // rỗng: giá trị đơn; ký tự kế phải là dấu đóng hoặc phẩy
      if (c !== '' && c !== ',' && c !== '}' && c !== ']') bad()
    }
    const obj = () => {
      i++ // '{'
      if (peek() === '…') { i++; if (peek() !== '}') bad(); i++; return }
      if (peek() === '}') { i++; return }
      for (;;) {
        readName()
        value()
        const c = peek()
        if (c === '}') { i++; return }
        if (c !== ',') bad()
        i++
        if (peek() === '…') { i++; if (peek() !== '}') bad(); i++; return }
      }
    }
    try {
      if (text.startsWith(':')) bad() // shapeOf bỏ ':' đầu của gốc: gốc map là `map`, không bao giờ là `:map`
      if (text.startsWith('map')) { i = 3; value() } else if (cutOff && 'map'.startsWith(text)) throw END
      else value()
      if (i < text.length) bad()
      return !cutOff // dòng dài 300 phải đã bị cắt: cắt mà đã đọc hết thì lạ, bỏ
    } catch (error) { return error === END }
  }
  /** Phần nền kiểm lại bảng từ trang: nguồn trong danh sách, dạng đúng ngữ pháp shapeOf và mọi tên thuộc FIELD_NAMES. Trả { rows, dropped }: dropped là số dòng bị bỏ. */
  const cleanShapes = input => {
    const all = list(input)
    const rows = all.filter(row => row && typeof row === 'object' && SHAPE_SOURCE.test(row.nguon) && typeof row.dang === 'string'
      && SHAPE_TEXT.test(row.dang) && validShape(row.dang) && count(row.n) && count(row.t) && count(row.max))
      .slice(0, SHAPE_ROWS).map(({ nguon, dang, n, t, max }) => ({ nguon, dang, n, t, max }))
    return { rows, dropped: all.length - rows.length }
  }
  // Tên kho/CSDL IndexedDB: chỉ những tên trong danh sách này (phân biệt hoa thường) hoặc <tên><dấu>#; còn lại là `?`.
  const STORE_NAMES = new Set('conversations conversation messages message groups group friends friend users user contacts contact settings setting cache store stores media files file stickers sticker keys key meta info data sync queue logs log zalo zdb db'.split(' '))
  const storageName = name => {
    const raw = String(name ?? '').slice(0, 240)
    if (raw === '?' || STORE_NAMES.has(raw)) return raw
    const long = /^([a-z]{1,12})([_.-])\d{4,}$/.exec(raw)
    if (long && STORE_NAMES.has(long[1])) return `${long[1]}${long[2]}#`
    const done = /^([a-z]{1,12})[_.-]#$/.exec(raw)
    return done && STORE_NAMES.has(done[1]) ? raw : '?'
  }
  const cleanStores = dbs => list(dbs).filter(db => db && typeof db === 'object').slice(0, 20).map(db => ({
    name: storageName(db.name),
    stores: list(db.stores).filter(store => store && typeof store === 'object' && count(store.count)).slice(0, 40).map(store => ({ name: storageName(store.name), count: store.count })),
  }))
  // ── Dạng bản ghi kho IndexedDB (1.5.3): chỉ tầng 1 của bản ghi (khoá trực tiếp = lược đồ của kho), chỉ tên đã xác minh và kiểu `{}` / `[]` / lá. ──
  const RECORD_STORES = new Set(['conversation', 'message', 'friend', 'group'])
  const RECORD_MAX_KEYS = 200
  const RECORD_MAX_ROWS = 40
  const RECORD_MAX_SAMPLES = 40
  const RECORD_PART = /^(?:[A-Za-z_][A-Za-z0-9_]*|\?)(?:\{\}|\[\])?$/
  const recordKind = value => {
    if (!value || typeof value !== 'object') return ''
    if (Array.isArray(value)) return '[]'
    if (ArrayBuffer.isView(value) || value instanceof ArrayBuffer || (typeof Blob !== 'undefined' && value instanceof Blob)) return ''
    return '{}'
  }
  /**
   * Bước 1 (trong trang): lấy tên khoá tầng 1 và kiểu giá trị của MỘT bản ghi; giá trị không bao giờ được giữ.
   * Trả null (không phải object/mảng: bỏ), { array: true }, { map: true } (quá 200 khoá) hoặc { keys: [[khoá, '' | '{}' | '[]'], ...] }.
   */
  const recordKeys = value => {
    try {
      if (!value || typeof value !== 'object') return null
      if (Array.isArray(value)) return { array: true }
      if (recordKind(value) === '') return null
      const keys = []
      for (const key in value) {
        if (!Object.prototype.hasOwnProperty.call(value, key)) continue
        if (keys.length >= RECORD_MAX_KEYS) return { map: true }
        keys.push([key, recordKind(value[key])])
      }
      return { keys }
    } catch { return null }
  }
  /** Tên trường xác minh (a): đoạn đầu của keyPath của kho hoặc của index, chỉ khi thuộc FIELD_NAMES. */
  const verifiedKeys = paths => new Set(list(paths).filter(path => typeof path === 'string').map(path => path.split('.')[0]).filter(name => FIELD_NAMES.has(name)))
  /**
   * Bước 2: từ các mẫu của một kho ra các dòng { dang, n }. Khoá được ghi tên chỉ khi đã xác minh: (a) keyPath của kho/index (`verified`),
   * hoặc (b) thuộc FIELD_NAMES, có ở ≥2 mẫu và mỗi mẫu đó có ≥3 khoá thuộc FIELD_NAMES. Khoá khác là `?`. Bản ghi có <2 khoá xác minh,
   * ≥2 khoá `?`, >40 khoá hoặc khoá dạng mã là `map`.
   */
  const storeShapes = ({ samples, verified }) => {
    const rows = list(samples).filter(sample => sample && typeof sample === 'object').slice(0, RECORD_MAX_SAMPLES)
    const proven = verified instanceof Set ? verified : new Set()
    const fine = sample => Array.isArray(sample.keys) && sample.keys.length <= 40 && sample.keys.every(([key]) => typeof key === 'string' && shapeKey(key))
    const seen = new Map()
    for (const sample of rows) {
      if (!fine(sample)) continue
      const known = sample.keys.map(([key]) => key).filter(knownShapeKey)
      if (known.length >= 3) for (const key of new Set(known)) seen.set(key, (seen.get(key) || 0) + 1)
    }
    const counts = new Map()
    for (const sample of rows) {
      let dang
      if (sample.array) dang = '[]'
      else if (sample.map || !fine(sample)) dang = 'map'
      else {
        const named = []
        const unknown = []
        for (const [key, kind] of sample.keys) {
          if (knownShapeKey(key) && (proven.has(key) || (seen.get(key) || 0) >= 2)) named.push(key + kind)
          else unknown.push(`?${kind}`)
        }
        dang = named.length < 2 || unknown.length >= 2 ? 'map' : `{${[...named.sort(), ...unknown].join(',')}}`
      }
      counts.set(dang, (counts.get(dang) || 0) + 1)
    }
    return [...counts].map(([dang, n]) => ({ dang, n })).sort((a, b) => a.dang < b.dang ? -1 : a.dang > b.dang ? 1 : 0)
  }
  /** Ngữ pháp dạng bản ghi: `map` | `[]` | `{` phần (`,` phần)* `}` với phần := (tên FIELD_NAMES | `?`) [`{}` | `[]`], tối đa 40 phần, tối đa một `?`, không trùng tên. */
  const validRecordShape = dang => {
    if (typeof dang !== 'string' || dang.length > 2000) return false
    if (dang === 'map' || dang === '[]') return true
    if (!dang.startsWith('{') || !dang.endsWith('}')) return false
    const parts = dang.slice(1, -1).split(',')
    if (parts.length > 40) return false
    const names = new Set()
    for (const part of parts) {
      if (!RECORD_PART.test(part)) return false
      const name = part.replace(/(\{\}|\[\])$/, '')
      if (name !== '?' && !FIELD_NAMES.has(name)) return false
      if (names.has(name)) return false
      names.add(name)
    }
    // H2: dạng không phải `map` có ít nhất 2 tên trường đã biết và tối đa 1 `?`
    return parts.filter(part => part.startsWith('?')).length <= 1 && names.size - (names.has('?') ? 1 : 0) >= 2
  }
  /** Phần nền dựng lại đúng { kho, dang, n } từ bản trang gửi; trường thừa bị bỏ. Trả { rows, dropped }. */
  /**
   * Lược đồ kho `message` (1.9.6): tên trường và KIỂU, không bao giờ có giá trị. Chỉ tên thuần chữ cái và `_`, có ở ít nhất 2 bản ghi;
   * kho có hơn 40 tên khác nhau thì coi là khoá theo dữ liệu và bỏ hết. Để biết tin sẵn có trong trình duyệt có đọc được hay đã mã hoá.
   */
  const FIELD_KEY = /^[A-Za-z][A-Za-z_]{0,29}$/
  const FIELD_KINDS = new Set(['rong', 'co', 'so', 'chu-so', 'json', 'ma-hoa', 'chu', '{}', '[]', 'nhi-phan'])
  const FIELD_MAX = 40
  const fieldKind = value => {
    if (value === null || value === undefined || value === '') return 'rong'
    if (typeof value === 'boolean') return 'co'
    if (typeof value === 'number' || typeof value === 'bigint') return 'so'
    if (typeof value === 'object') return recordKind(value) || 'nhi-phan'
    if (typeof value !== 'string') return 'rong'
    if (/^-?\d+$/.test(value)) return 'chu-so'
    if (/^\s*[{[]/.test(value)) return 'json'
    return value.length >= 24 && /^[A-Za-z0-9+/_=-]+$/.test(value) ? 'ma-hoa' : 'chu'
  }
  const fieldRows = records => {
    const seen = new Map()
    for (const record of list(records).slice(0, RECORD_MAX_SAMPLES)) {
      if (recordKind(record) !== '{}') continue
      try {
        for (const key of Object.keys(record).slice(0, RECORD_MAX_KEYS)) {
          if (!FIELD_KEY.test(key)) continue
          const row = seen.get(key) || { n: 0, kieu: new Set() }
          row.n++; row.kieu.add(fieldKind(record[key])); seen.set(key, row)
        }
      } catch { /* bản ghi lạ: bỏ */ }
    }
    if (seen.size > FIELD_MAX) return []
    return [...seen].filter(([, row]) => row.n >= 2).map(([ten, row]) => ({ ten, kieu: [...row.kieu].sort() })).sort((a, b) => a.ten < b.ten ? -1 : 1)
  }
  /** Phần nền dựng lại từ dữ liệu trang gửi: chỉ tên và kiểu đúng khuôn. */
  const cleanFieldRows = input => list(input).filter(row => row && typeof row === 'object' && typeof row.ten === 'string' && FIELD_KEY.test(row.ten))
    .slice(0, FIELD_MAX).map(row => ({ ten: row.ten, kieu: [...new Set(list(row.kieu).filter(kind => FIELD_KINDS.has(kind)))] }))
  const cleanRecordRows = input => {
    const all = list(input)
    const rows = all.filter(row => row && typeof row === 'object' && typeof row.kho === 'string' && RECORD_STORES.has(row.kho)
      && validRecordShape(row.dang) && Number.isSafeInteger(row.n) && row.n >= 1 && row.n <= 1000)
      .slice(0, RECORD_MAX_ROWS).map(({ kho, dang, n }) => ({ kho, dang, n }))
    return { rows, dropped: all.length - rows.length }
  }
  /**
   * Mẫu chờ danh sách ẩn (1.5.3). Đầu vào từ sự kiện `hidden`: docId, uid, docOrigin (timeOrigin của tài liệu), hookMs (lúc hook nạp),
   * dangNhapMs (lúc thấy đăng nhập, có thể thiếu), nhanLuc (Date.now() lúc phần nền nhận). Trả null khi thiếu/sai docId, uid hay docOrigin;
   * ngược lại { key, waited, sauHook?, sauDangNhap? } với số ms nguyên 0 ≤ x < 1 giờ (bằng nhau khi làm tròn vẫn nhận). Số sai chỉ bỏ riêng số đó.
   */
  const hiddenWaitSample = ({ docId, uid, docOrigin, hookMs, dangNhapMs, nhanLuc }) => {
    if (typeof docId !== 'string' || !UUID.test(docId) || typeof uid !== 'string' || !uid || !Number.isFinite(docOrigin) || !Number.isFinite(nhanLuc)) return null
    const since = offset => {
      if (!Number.isSafeInteger(offset) || offset < 0) return undefined
      const ms = Math.round(nhanLuc - (docOrigin + offset)) + 0
      return ms >= 0 && ms < 3600000 ? ms : undefined
    }
    const waited = since(0)
    const sample = { key: `${docId}|${uid}`, waited, sauHook: since(hookMs), sauDangNhap: since(dangNhapMs) }
    return sample.waited === undefined && sample.sauHook === undefined && sample.sauDangNhap === undefined ? null : sample
  }
  /** Dung lượng một tin trong bộ giữ của trang: độ dài JSON (ký tự). */
  const recentSize = message => JSON.stringify(message).length
  /**
   * Bộ giữ tin gần nhất của trang (chỉ trong bộ nhớ trang): thêm một lô `{ owner, source, command?, messages }`, bỏ tin cũ nhất khi quá
   * `maxMessages` tin hoặc `maxChars` ký tự. Lô rỗng thì trả nguyên danh sách. Dung lượng từng tin tính một lần lúc thêm và lưu ở `sizes`.
   */
  const keepRecent = (entries, entry, maxMessages, maxChars) => {
    if (!entry || !list(entry.messages).length) return entries
    const messages = [...entry.messages]
    const next = [...list(entries), { ...entry, messages, sizes: messages.map(message => recentSize(message)) }]
    let total = next.reduce((sum, e) => sum + e.messages.length, 0)
    let size = next.reduce((sum, e) => sum + e.sizes.reduce((s, n) => s + n, 0), 0)
    while (next.length && (total > maxMessages || size > maxChars)) {
      const first = next[0]
      first.messages.shift()
      size -= first.sizes.shift()
      total--
      if (!first.messages.length) next.shift()
    }
    return next
  }
  const latencySummary = values => {
    const sorted = list(values).filter(count).sort((a, b) => a - b)
    if (!sorted.length) return { soLan: 0, trungViMs: null, lonNhatMs: null }
    const mid = sorted.length >> 1
    return { soLan: sorted.length, trungViMs: sorted.length % 2 ? sorted[mid] : Math.round((sorted[mid - 1] + sorted[mid]) / 2), lonNhatMs: sorted[sorted.length - 1] }
  }
  const pushRecent = (values, value, max) => count(value) ? [...list(values), value].slice(-max) : list(values)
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
  // A duplicate delivery can match a durable queued row whose earlier wake-up
  // was lost when the worker stopped. It still needs to wake the queue drain.
  const shouldDrainQueue = (added, candidates) => added > 0 || candidates > 0
  // A durable row must keep getting a wake-up while a temporary readiness gate
  // (tab discovery or the hidden-chat snapshot) is closed.
  const shouldRetryQueue = (queueCount, paired) => Number.isSafeInteger(queueCount) && queueCount > 0 && paired === true
  const hiddenTabsKnown = (tabs, hiddenTabs, pairedUid) => {
    let known = false
    for (const { id, uid } of tabs) {
      if (uid && uid !== pairedUid) continue // a recognized tab for another account cannot block this account
      if (!uid || hiddenTabs[id] !== pairedUid) return false
      known ||= uid === pairedUid
    }
    return known
  }
  // A tab's hidden-list acknowledgement is valid only for the account that
  // owned the tab when it was received. Account switches invalidate it.
  const accountChanged = (previousUid, nextUid) => !!nextUid && previousUid !== nextUid
  const tabEventIsCurrent = (capturedVersion, currentVersion, isOpen) => isOpen === true && capturedVersion === currentVersion
  const handoffRetryDelay = (retryAfterMs, retryAfterHeaderMs = 0) => {
    const requested = Number.isFinite(retryAfterMs) && retryAfterMs > 0 ? retryAfterMs : retryAfterHeaderMs
    return Math.max(30000, Math.min(300000, Number.isFinite(requested) && requested > 0 ? Math.trunc(requested) : 30000))
  }
  // Mã 4xx lạ (ví dụ 404 khi máy chủ tắt tính năng) là lỗi phía máy chủ: giữ tin lại, không bỏ.
  const classifyHttp = status => status >= 200 && status < 300 ? 'success' : status === 401 ? 'reauth' : status === 403 ? 'wrong-account' : status === 400 || status === 413 ? 'split' : 'retry'
  const retryDelay = (attempt, retryAfter = 0) => Math.min(300000, Math.max(Math.max(1000, Number(retryAfter) || 0), 1000 * (2 ** Math.min(8, Math.max(0, attempt)))))
  // Giới hạn tốc độ gọi Zalo (hàm thuần: phần nền giữ nhật ký trong chrome.storage.local). Ngày tính theo giờ Việt Nam (UTC+7).
  const PACE = { MIN_GAP_MS: 15000, JITTER_MS: 5000, HOUR_CAP: 60, DAY_CAP: 200 }
  // Phần nền chờ thêm 0,5 giây để chắc chắn qua mốc 15 giây CRM tính từ lúc cấp, và bớt đúng 0,5 giây độ lệch
  // để khoảng cách vẫn nằm trong 15–20 giây (15,5–20). `scale` chỉ để test rút ngắn độ lệch.
  const PACE_BUFFER_MS = 500
  const livePace = (scale = 1) => ({ ...PACE, MIN_GAP_MS: PACE.MIN_GAP_MS + PACE_BUFFER_MS, JITTER_MS: (PACE.JITTER_MS - PACE_BUFFER_MS) * scale })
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
  const isFriendTask = task => task === 'friend-lookup' || task === 'friend-request'
  /**
   * Nhịp của hai lời gọi kết bạn, theo bảng H2 của kế hoạch 22/12/2026. `pace`: { lookupAt, requestAt, otherAt } là mốc phát thật
   * (hoặc muộn hơn một chút) của lần tìm, lần mời và lời gọi nhóm gần nhất. Khoảng cách cố định, không có số ngẫu nhiên.
   */
  const FRIEND_GAPS = { 'friend-lookup': 6500, 'friend-request': 5500 }
  const OTHER_GAP_MS = PACE.MIN_GAP_MS + PACE_BUFFER_MS
  const since = (at, gap) => Number.isFinite(at) && at > 0 ? at + gap : 0
  const friendNextAt = ({ task, pace, callLog, retryAt = 0, now }) => Math.max(
    nextCallAt(callLog, now, 0, { MIN_GAP_MS: 0, JITTER_MS: 0 }), Number(retryAt) || 0,
    since(task === 'friend-lookup' ? pace?.lookupAt : pace?.requestAt, FRIEND_GAPS[task]), since(pace?.otherAt, OTHER_GAP_MS))
  /** Lời gọi nhóm ngay sau kết bạn vẫn cách 15 giây kể từ lúc PHÁT: `nextActiveAt` và nhật ký chỉ ghi lúc trước khi phát. */
  const groupNextAt = ({ pace, callLog, nextActiveAt = 0, now, live = PACE }) => Math.max(
    nextCallAt(callLog, now, 0, live), Number(nextActiveAt) || 0, since(pace?.lookupAt, OTHER_GAP_MS), since(pace?.requestAt, OTHER_GAP_MS))
  const paceKey = task => task === 'friend-lookup' ? 'lookupAt' : task === 'friend-request' ? 'requestAt' : 'otherAt'
  /** Có kết quả rồi thì sửa mốc tạm: chưa phát thì trả về mốc trước đó; đã phát thì là lúc nhận trừ tuổi, tức lúc phát thật hoặc muộn hơn. */
  const paceAfter = (pace, task, before, answer, receivedAt) => {
    const next = { ...(pace || {}) }, key = paceKey(task)
    if (answer?.phase === 'truoc-phat') { if (before > 0) next[key] = before; else delete next[key] }
    else if (answer?.phase === 'sau-phat' && Number.isSafeInteger(answer.ageMs) && answer.ageMs >= 0) next[key] = Math.max(before || 0, receivedAt - answer.ageMs)
    return next
  }
  const recordCall = (log, now) => ({ calls: [...list(log?.calls).filter(n => Number.isFinite(n) && n >= now - 48 * HOUR_MS), now] })
  /** Mã lỗi khác 0 của Zalo (chỉ là số nguyên), tìm ở tầng ngoài và trong `data` của từng nguồn; không có thì 0. */
  const errorCodeOf = (...sources) => {
    for (const source of sources) for (const value of [source?.error_code, source?.data?.error_code]) {
      if (typeof value === 'number' && Number.isSafeInteger(value) && value !== 0) return value
    }
    return 0
  }
  // ── Hỏi tên nhóm (getmg-v2, giống getGroupInfo của zca-js) ─────────────────────
  const NAME_BATCH = 20
  const ASKED_TTL_MS = 24 * HOUR_MS
  const MAX_ASKED = 2000
  const validGroupId = id => typeof id === 'string' && id.length >= 1 && id.length <= 200 && /^[A-Za-z0-9]+$/.test(id)
  // Chỉ nhận địa chỉ Zalo: https và zalo.me hoặc *.zalo.me. Dòng dưới được test Chromium thay bằng loopback (chỉ test, trên bản chép).
  const groupHostOk = url => url.protocol === 'https:' && (url.hostname === 'zalo.me' || url.hostname.endsWith('.zalo.me'))
  /** Địa chỉ gốc (origin) của dịch vụ nhóm, hoặc '' nếu không hợp lệ. Đường dẫn cố định do tiện ích tự thêm. */
  const groupBase = map => {
    try {
      const url = new URL(String(map?.group?.[0]))
      return groupHostOk(url) && !url.username && !url.password ? url.origin : ''
    } catch { return '' }
  }
  /** zpw_ver và zpw_type mà chính trang đang dùng: lấy ở địa chỉ gần nhất có đủ cả hai. Không đoán. */
  const pickVersion = urls => {
    for (const raw of [...list(urls)].reverse()) {
      try {
        const url = new URL(String(raw))
        const [ver, type] = [url.searchParams.get('zpw_ver'), url.searchParams.get('zpw_type')]
        if (groupHostOk(url) && /^\d{1,6}$/.test(ver || '') && /^\d{1,6}$/.test(type || '')) return { ver, type }
      } catch { /* bỏ qua */ }
    }
    return null
  }
  /** `imei` mà chính trang đang dùng: tham số của địa chỉ getServerInfo hoặc getLoginInfo gần nhất (không phân biệt hoa thường). Zalo Web thật chỉ để lộ nó ở getServerInfo, còn getLoginInfo đã mã hoá tham số. Không đoán. */
  const pickImei = urls => {
    for (const raw of [...list(urls)].reverse()) {
      try {
        const url = new URL(String(raw))
        const imei = url.searchParams.get('imei')
        if (groupHostOk(url) && /get(?:server|login)info/i.test(url.pathname) && /^[A-Za-z0-9_-]{4,100}$/.test(imei || '')) return imei
      } catch { /* bỏ qua */ }
    }
    return ''
  }
  const keyBytes = keyText => {
    if (typeof keyText !== 'string' || !/^[A-Za-z0-9+/]+={0,2}$/.test(keyText)) return null
    try { const bytes = fromBase64(keyText); return [16, 24, 32].includes(bytes.length) ? bytes : null } catch { return null }
  }
  const zeroIv = () => new Uint8Array(16)
  // Từng đoạn một: ảnh vài MB vượt số đối số một lời gọi nhận được.
  const toBase64 = bytes => {
    let binary = ''
    for (let i = 0; i < bytes.length; i += 32768) binary += String.fromCharCode(...bytes.subarray(i, i + 32768))
    return btoa(binary)
  }
  /** AES-CBC, IV 16 byte 0, PKCS7, khoá là base64 của zpw_enk: giống encodeAES của zca-js. Trả về base64 của bản mã. */
  const aesEncode = async (keyText, text) => {
    const bytes = keyBytes(keyText)
    if (!bytes) throw new Error('bad-key')
    const key = await crypto.subtle.importKey('raw', bytes, 'AES-CBC', false, ['encrypt'])
    return toBase64(new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-CBC', iv: zeroIv() }, key, new TextEncoder().encode(text))))
  }
  const aesDecode = async (keyText, data) => {
    const bytes = keyBytes(keyText)
    if (!bytes) throw new Error('bad-key')
    const key = await crypto.subtle.importKey('raw', bytes, 'AES-CBC', false, ['decrypt'])
    return new TextDecoder().decode(await crypto.subtle.decrypt({ name: 'AES-CBC', iv: zeroIv() }, key, fromBase64(decodeURIComponent(String(data)))))
  }
  /** Nội dung form: params=<mã hoá { gridVerMap: JSON({ [id]: 0 }) }>. Chỉ nhận mã nhóm hợp lệ, tối đa NAME_BATCH. */
  const groupNamesBody = async (keyText, ids) => {
    if (!Array.isArray(ids) || !ids.length || ids.length > NAME_BATCH || !ids.every(validGroupId)) throw new Error('bad-ids')
    const grid = Object.fromEntries(ids.map(id => [id, 0]))
    // Trả về đối tượng URLSearchParams: fetch tự đặt application/x-www-form-urlencoded như zca-js.
    return new URLSearchParams({ params: await aesEncode(keyText, JSON.stringify({ gridVerMap: JSON.stringify(grid) })) })
  }
  /** Giải mã phản hồi getmg-v2. Trả về { errorCode } hoặc { payload } (đối tượng đã giải mã). Ném lỗi nếu không giải mã được. */
  const readGroupNames = async (keyText, response) => {
    const outer = errorCodeOf(response)
    if (outer) return { errorCode: outer }
    if (typeof response?.data !== 'string') return { bad: true }
    const payload = parseBig(await aesDecode(keyText, response.data))
    const inner = errorCodeOf(payload)
    return inner ? { errorCode: inner } : { payload }
  }
  /** Chỉ giữ tên của đúng các nhóm đã hỏi, để trang không nhận về nhóm lạ. */
  const namesFor = (payload, ids) => {
    const wanted = new Set(ids)
    const found = layersOf(payload).map(layer => layer.gridInfoMap).find(map => map && typeof map === 'object')
    return { data: { gridInfoMap: Object.fromEntries(Object.entries(found || {}).filter(([id]) => wanted.has(id))) } }
  }
  /**
   * Công cụ đo (1.9.8): phản hồi getmg-v2 của một nhóm có kèm danh sách thành viên không, nhóm có khoá xem thành viên không.
   * Chỉ trả số và đúng/sai; mã và tên thành viên không rời hàm này. null nghĩa là phản hồi không có trường đó, khác với 0.
   */
  const memberShape = (info, ownUid) => {
    const count = value => Array.isArray(value) ? value.length : null
    const flag = value => value === 1 || value === true ? true : value === 0 || value === false ? false : null
    const own = idText(ownUid)
    const creator = idText(info?.creatorId)
    const admins = Array.isArray(info?.adminIds) ? info.adminIds.map(idText) : null
    const isAdmin = own && (creator === own || admins?.includes(own)) ? true : own && creator && admins ? false : null
    return {
      tong: Number.isSafeInteger(info?.totalMember) && info.totalMember >= 0 ? info.totalMember : null,
      trongMemVer: count(info?.memVerList), trongCurrent: count(info?.currentMems), conThem: flag(info?.hasMoreMember),
      khoaXem: flag(info?.setting?.lockViewMember), laQuanTri: isAdmin,
    }
  }
  const MEMBER_ROWS = 20
  const memberShapes = (found, ownUid) => Object.values(found?.data?.gridInfoMap || {}).slice(0, MEMBER_ROWS).map(info => memberShape(info, ownUid))
  /** Dựng lại từng dòng từ số nguyên và đúng/sai: thứ khác do trang gửi thành null. */
  const cleanMemberRows = input => list(input).filter(row => row && typeof row === 'object').slice(-MEMBER_ROWS).map(row => ({
    ...Object.fromEntries(['tong', 'trongMemVer', 'trongCurrent'].map(key => [key, Number.isSafeInteger(row[key]) && row[key] >= 0 && row[key] <= 100000 ? row[key] : null])),
    ...Object.fromEntries(['conThem', 'khoaXem', 'laQuanTri'].map(key => [key, typeof row[key] === 'boolean' ? row[key] : null])),
  }))
  // ── Xem thành viên của một nhóm (1.10.0) ───────────────────────────────────────
  const MEMBER_MAX = 500 // nhiều hơn thì chỉ lấy bấy nhiêu và nói rõ là chưa đủ
  const MEMBER_PAGE = 50
  const memberName = value => typeof value === 'string' ? value.replace(/\s+/g, ' ').trim().slice(0, 100).toWellFormed() : ''
  const memberPhoto = value => { const anh = chatAvatar(value, false); return anh ? { anh } : {} }
  /** Được xem danh sách khi đọc được là nhóm không khoá, hoặc tài khoản là trưởng, phó nhóm. Thiếu trường nào thì coi như khoá. */
  const membersAllowed = (info, ownUid) => { const { khoaXem, laQuanTri } = memberShape(info, ownUid); return khoaXem === false || laQuanTri === true }
  /**
   * Danh sách thành viên trong phản hồi getmg-v2 của đúng một nhóm. Nhóm khoá thì chỉ trả { khoa: true }: không mã, không tên, không số người.
   * Bỏ chính mình và người thuộc chat ẩn; `thieu` là còn người không nằm trong danh sách (Zalo trả thiếu, quá 500, hoặc bị bỏ vì ẩn).
   */
  const readMembers = (info, ownUid, hidden) => {
    if (!info || typeof info !== 'object') return { khongCo: true }
    if (!membersAllowed(info, ownUid)) return { khoa: true }
    const names = new Map(), photos = new Map()
    for (const raw of list(info.memVerList)) { const id = /^(\d{1,30})(?:_\d+)?$/.exec(idText(raw))?.[1]; if (id && !names.has(id)) names.set(id, '') }
    for (const row of list(info.currentMems)) { const id = idText(row?.id); if (validPeerUid(id)) { names.set(id, memberName(row.dName) || memberName(row.zaloName) || names.get(id) || ''); photos.set(id, row.avatar) } }
    names.delete(idText(ownUid))
    const found = names.size
    for (const id of [...names.keys()]) if (hidden?.has(id) || isHiddenGroup(hidden, id)) names.delete(id)
    const total = Number.isSafeInteger(info.totalMember) ? info.totalMember - 1 : 0
    const ds = [...names].slice(0, MEMBER_MAX).map(([id, ten]) => ({ id, ten, ...memberPhoto(photos.get(id)) }))
    return { ds, thieu: info.hasMoreMember === 1 || info.hasMoreMember === true || total > found || ds.length < found }
  }
  /** Nội dung form của social/group/members, như getMemberInGroup của Zalo Web. `_0` là hỏi trọn hồ sơ. */
  const memberProfilesBody = async (keyText, ids) => {
    if (!Array.isArray(ids) || !ids.length || ids.length > MEMBER_PAGE || !ids.every(validPeerUid)) throw new Error('bad-ids')
    return new URLSearchParams({ params: await aesEncode(keyText, JSON.stringify({ friend_pversion_map: ids.map(id => `${id}_0`) })) })
  }
  /** Tên và ảnh của đúng những người vừa hỏi. Người lạ và mọi trường khác (trạng thái, ngày sinh…) bị bỏ ngay trong trang. */
  const readMemberNames = (payload, ids) => {
    const profiles = layersOf(payload).map(layer => layer.profiles).find(map => map && typeof map === 'object') || {}
    return { ds: ids.map(id => { const row = profiles[id] || profiles[`${id}_0`]; return { id, ten: memberName(row?.displayName) || memberName(row?.zaloName), ...memberPhoto(row?.avatar) } }) }
  }
  /** Dựng lại kết quả từ trang: chỉ các trường đã biết, sai dạng thì null. */
  const cleanMembers = input => {
    if (!input || typeof input !== 'object') return null
    if (input.khoa === true) return { khoa: true }
    if (input.khongCo === true) return { khongCo: true }
    if (!Array.isArray(input.ds)) return null
    const seen = new Set()
    const ds = input.ds.slice(0, MEMBER_MAX).filter(row => validPeerUid(row?.id) && !seen.has(row.id) && seen.add(row.id)).map(row => ({ id: row.id, ten: memberName(row.ten), ...memberPhoto(row.anh) }))
    return { ds, thieu: input.thieu === true }
  }
  // Lý do chỉ là hằng số hoặc loi-zalo-<số nguyên>: chuỗi lạ từ trang thành 'khac'.
  const NAME_REASONS = new Set(['da-gui', 'san-sang', 'khong-co-khoa', 'khong-co-dia-chi', 'khong-ro-phien-ban', 'loi-mang', 'loi-giai-ma', 'sai-du-lieu', 'dang-chay', 'khong-co-hook', 'khong-ro-ket-qua', 'khac'])
  const nameReason = value => NAME_REASONS.has(value) || PRE_SEND.has(value) || AFTER_SEND.has(value) || /^loi-zalo--?\d{1,9}$/.test(String(value)) ? String(value) : 'khac'
  /** Lý do CRM từ chối: giữ nguyên mã để màn hiện đúng câu và biết khi nào thử lại; chuỗi không đúng dạng mã thì bỏ. */
  const crmReason = value => /^[a-z0-9-]{1,40}$/.test(String(value)) ? String(value) : 'khac'
  const UNNAMED_PREFIX_DEFAULT = 'Nhóm chưa rõ tên'
  /**
   * Nhóm cần hỏi tên: chưa có tên thật (trống, trùng mã, hoặc tên tạm), không ẩn, chưa hỏi trong 24 giờ qua. Mới có tin nhất trước, tối đa NAME_BATCH.
   * `directory` xếp từ cũ đến mới; `selected` có lastAt.
   */
  const pickNameIds = (directory, selected, hidden, asked, now, unnamed = UNNAMED_PREFIX_DEFAULT, max = NAME_BATCH) => {
    const named = new Set()
    const order = []
    const seen = chat => {
      if (!chat?.isGroup || !chat.threadId) return
      if (chat.name && chat.name !== chat.threadId && !String(chat.name).startsWith(unnamed)) named.add(chat.threadId)
      order.push(chat.threadId)
    }
    ;[...list(selected)].sort((a, b) => (Number(b?.lastAt) || 0) - (Number(a?.lastAt) || 0)).forEach(seen)
    ;[...list(directory)].reverse().forEach(seen)
    return [...new Set(order)].filter(id => validGroupId(id) && !named.has(id) && !hidden.has(id) && !isHiddenGroup(hidden, id) && !(now - (Number(asked?.[id]) || 0) < ASKED_TTL_MS)).slice(0, max)
  }
  /** Bỏ mục hỏi quá 24 giờ, giữ tối đa MAX_ASKED mục mới nhất. */
  const pruneAsked = (asked, now, max = MAX_ASKED) => Object.fromEntries(Object.entries(asked || {})
    .filter(([id, at]) => Number.isFinite(at) && now - at < ASKED_TTL_MS).sort((a, b) => a[1] - b[1]).slice(-max))
  // ── Lịch sử theo nhóm (getrecentv2 / getoldv2 của group_cloud_message, như getCloudMessage của zca-js) ──
  const HISTORY_CAP = 100
  const HISTORY_PAGE = 50
  const HISTORY_MAX_CALLS = 2
  const QUEUE_ROOM = 1950 // dòng queue tối đa lúc mở lượt: trang 50 tin vừa vặn ngưỡng 2.000
  const QUEUE_HISTORY_MAX = 2000
  const TTL_MIN = 1000, TTL_MAX = 10000, PHOTO_TTL_MAX = 90000
  const MIN_TS = Date.UTC(2010, 0, 1)
  /** Mã nhóm chuẩn: chuỗi chữ số 1-30 ký tự; dạng g<chữ số> bỏ đúng một chữ g. Sai dạng thì ''. */
  const canonicalGroupId = value => {
    if (typeof value !== 'string') return ''
    const match = /^g?(\d{1,30})$/.exec(value)
    return match ? match[1] : ''
  }
  /** Nhóm bị ẩn nếu tập ẩn chứa mã chuẩn hoặc g + mã chuẩn (mã `value` có thể ở dạng nào cũng được). */
  const isHiddenGroup = (hidden, value) => {
    const id = canonicalGroupId(value)
    return !!id && !!hidden && (hidden.has(id) || hidden.has(`g${id}`))
  }
  /** Địa chỉ gốc của dịch vụ group_cloud_message, cùng quy tắc với groupBase. */
  const cloudBase = map => {
    try {
      const url = new URL(String(map?.group_cloud_message?.[0]))
      return groupHostOk(url) && !url.username && !url.password ? url.origin : ''
    } catch { return '' }
  }
  const FRIEND_STEP_MS = 6500, FRIEND_MIN_MS = 5000, FRIEND_MESSAGE_MAX = 150
  const validPeerUid = v => typeof v === 'string' && /^\d{1,30}$/.test(v)
  const friendBase = map => {
    try { const url = new URL(String(map?.friend?.[0])); return groupHostOk(url) && !url.username && !url.password ? url.origin : '' } catch { return '' }
  }
  // ── Gửi tin chữ từ CRM (1.17.0): tham số theo sendMessage của zca-js ─────────
  const SEND_TASK = 'send-text', SEND_TEXT_MAX = 2000
  const chatBase = map => {
    try { const url = new URL(String(map?.chat?.[0])); return groupHostOk(url) && !url.username && !url.password ? url.origin : '' } catch { return '' }
  }
  /** Ném lỗi khi trang chưa có địa chỉ dịch vụ. */
  const sendTextUrl = ({ map, version, isGroup }) => {
    const url = new URL(isGroup ? `${groupBase(map)}/api/group/sendmsg` : `${chatBase(map)}/api/message/sms`)
    url.searchParams.set('nretry', '0')
    url.searchParams.set('zpw_ver', version.ver)
    url.searchParams.set('zpw_type', version.type)
    return url.href
  }
  /** `clientId` đi dạng số như zca-js; quá mức an toàn thì giữ chuỗi để không bị làm tròn. */
  const sendTextParams = ({ text, clientId, imei, threadId, isGroup }) => {
    const id = Number.isSafeInteger(Number(clientId)) ? Number(clientId) : clientId
    return isGroup
      ? { message: text, clientId: id, ttl: 0, visibility: 0, grid: threadId }
      : { message: text, clientId: id, imei, ttl: 0, toid: threadId }
  }
  /** Mã Zalo dạng chuẩn: chuỗi số dương, không có số 0 ở đầu. */
  const plainId = value => typeof value === 'string' && /^[1-9]\d{0,29}$/.test(value)
  // Phản hồi được phân tích trong trang: trang có thể đặt sẵn trường trên Object.prototype, nên chỉ đọc trường của chính đối tượng.
  const hasOwn = Object.hasOwn
  const ownField = (object, key) => object && typeof object === 'object' && hasOwn(object, key) ? object[key] : undefined
  /** Mã dạng số quá mức an toàn đã bị làm tròn nên không dùng. */
  const replyId = raw => { const id = Number.isSafeInteger(raw) ? String(raw) : raw; return plainId(id) ? id : '' }
  /** Mở phản hồi đã mã hoá: [data, null] hoặc [null, { reason, errorCode? }]. */
  const openReply = async (keyText, text) => {
    let outer
    try { outer = nativeParse(String(text)) } catch { return [null, { reason: 'loi-giai-ma' }] }
    const outerCode = ownField(outer, 'error_code')
    if (!Number.isSafeInteger(outerCode)) return [null, { reason: 'sai-du-lieu' }]
    if (outerCode !== 0) return [null, { reason: 'loi-zalo', errorCode: outerCode }]
    let data = ownField(outer, 'data')
    if (typeof data === 'string') { try { data = nativeParse(await aesDecode(keyText, data)) } catch { return [null, { reason: 'loi-giai-ma' }] } }
    if (!data || typeof data !== 'object') return [null, { reason: 'sai-du-lieu' }]
    const code = ownField(data, 'error_code') ?? ownField(data, 'error') ?? 0
    if (!Number.isSafeInteger(code)) return [null, { reason: 'sai-du-lieu' }]
    if (code !== 0) return [null, { reason: 'loi-zalo', errorCode: code }]
    return [data, null]
  }
  /** Đọc phản hồi gửi tin chữ hoặc gửi ảnh. */
  const readSendReply = async (keyText, text) => {
    const [data, failed] = await openReply(keyText, text)
    if (failed) return failed
    const msgId = replyId(ownField(ownField(data, 'data'), 'msgId') ?? ownField(data, 'msgId'))
    return msgId ? { reason: 'da-gui', msgId } : { reason: 'sai-du-lieu' }
  }

  // ── Gửi ảnh từ CRM (1.18.0): theo uploadAttachment và sendMessage của zca-js, chưa đo trên Zalo thật ─────────
  // Hai bước: tải ảnh lên dịch vụ tệp của Zalo (khách chưa thấy gì), rồi đúng một lời gọi gửi.
  const PHOTO_MAX = 8 * 1024 * 1024, PHOTO_SIDE = 30000
  const fileBase = map => {
    try { const url = new URL(String(map?.file?.[0])); return groupHostOk(url) && !url.username && !url.password ? url.origin : '' } catch { return '' }
  }
  /** Thông tin ảnh CRM giao kèm lượt. */
  const validPhoto = photo => !!photo && typeof photo === 'object' && ['jpg', 'png', 'webp'].includes(photo.extension)
    && [photo.width, photo.height].every(side => Number.isSafeInteger(side) && side >= 1 && side <= PHOTO_SIDE)
    && Number.isSafeInteger(photo.size) && photo.size >= 1 && photo.size <= PHOTO_MAX
  /** Cỡ mỗi phần theo cài đặt trang đã tải; không thấy hoặc vô lý thì 3 MB. */
  const photoChunkSize = settings => {
    const size = Number(settings?.features?.sharefile?.chunk_size_file)
    return Number.isSafeInteger(size) && size >= 65536 && size <= 64 * 1024 * 1024 ? size : 3 * 1024 * 1024
  }
  const photoUrl = ({ map, version, isGroup, step }) => {
    const base = fileBase(map)
    if (!base) throw new Error('no-file-base')
    const url = new URL(`${base}/api/${isGroup ? 'group' : 'message'}/photo_original/${step}`)
    if (step === 'upload') url.searchParams.set('type', isGroup ? '11' : '2')
    else url.searchParams.set('nretry', '0')
    url.searchParams.set('zpw_ver', version.ver)
    url.searchParams.set('zpw_type', version.type)
    return url
  }
  const uploadPhotoParams = ({ photo, clientId, imei, threadId, isGroup, totalChunk, chunkId }) => ({
    ...(isGroup ? { grid: threadId } : { toid: threadId }), totalChunk, fileName: `image.${photo.extension}`,
    clientId: Number.isSafeInteger(Number(clientId)) ? Number(clientId) : clientId, totalSize: photo.size, imei, isE2EE: 0, jxl: 0, chunkId,
  })
  /** { reason: 'da-gui', uploaded: { photoId, normalUrl, hdUrl, thumbUrl } | null }; null: Zalo còn đợi phần sau. */
  const readUploadReply = async (keyText, text) => {
    const [data, failed] = await openReply(keyText, text)
    if (failed) return failed
    const inner = ownField(data, 'data')
    if (!inner || typeof inner !== 'object') return { reason: 'sai-du-lieu' }
    const photoId = replyId(ownField(inner, 'photoId')), normalUrl = safeUrl(ownField(inner, 'normalUrl'))
    if (!photoId || !normalUrl) return { reason: 'da-gui', uploaded: null }
    return { reason: 'da-gui', uploaded: { photoId, normalUrl, hdUrl: safeUrl(ownField(inner, 'hdUrl')) || normalUrl, thumbUrl: safeUrl(ownField(inner, 'thumbUrl')) || normalUrl } }
  }
  const sendPhotoParams = ({ photo, uploaded, text, clientId, threadId, isGroup }) => ({
    photoId: uploaded.photoId, clientId, desc: text, width: photo.width, height: photo.height, ...(isGroup ? { grid: threadId } : { toid: threadId }),
    rawUrl: uploaded.normalUrl, hdUrl: uploaded.hdUrl, thumbUrl: uploaded.thumbUrl, ...(isGroup ? { oriUrl: uploaded.normalUrl } : { normalUrl: uploaded.normalUrl }),
    hdSize: String(photo.size), zsource: -1, ttl: 0, jcp: '{"convertible":"jxl"}',
  })
  /** Địa chỉ gốc của dịch vụ hồ sơ, nơi Zalo Web hỏi tên thành viên nhóm. */
  const profileBase = map => {
    try { const url = new URL(String(map?.profile?.[0])); return groupHostOk(url) && !url.username && !url.password ? url.origin : '' } catch { return '' }
  }
  // ── Bạn bè của tài khoản (1.13.0) ───────────────────────────────────────────
  // Chỉ lấy mã người và cờ "là bạn"; không chép tên, số điện thoại hay ảnh. Danh sách mã này chỉ nằm trong trình duyệt; tên và ảnh bạn bè (1.19.0, sau khi đồng ý) đi đường riêng.
  const FRIEND_MAX = 20000
  const CONTACT_EVERY_MS = 24 * HOUR_MS
  const contactParams = imei => ({ incInvalid: 1, page: 1, count: FRIEND_MAX, avatar_size: 120, actiontime: 0, imei })
  const contactUrl = (base, version, encrypted) => {
    const url = new URL(`${base}/api/social/friend/getfriends`)
    url.searchParams.set('zpw_ver', version.ver)
    url.searchParams.set('zpw_type', version.type)
    url.searchParams.set('params', encrypted)
    return url.href
  }
  // ── Tải thêm chat cũ (1.16.0) ────────────────────────────────────────────────
  // Hai lời gọi, mỗi lời gọi một giấy phép CRM: `group-list` là danh sách nhóm tài khoản còn tham gia (getAllGroups của zca-js),
  // `old-messages` là một lô tin cũ của nhiều chat cá nhân (requestOldMessages của zca-js) qua socket của chính trang.
  // Hỏng thì chỉ báo ở nút, không dừng an toàn cho các việc khác; danh sách bạn bè cũng vậy.
  const QUIET_TASKS = new Set(['contact-list', 'group-list', 'old-messages'])
  const GROUP_LIST_MAX = 2000
  const OLD_CMD = 510
  const groupListBase = map => {
    try { const url = new URL(String(map?.group_poll?.[0])); return groupHostOk(url) && !url.username && !url.password ? url.origin : '' } catch { return '' }
  }
  const groupListUrl = (base, version) => {
    const url = new URL(`${base}/api/group/getlg/v4`)
    url.searchParams.set('zpw_ver', version.ver)
    url.searchParams.set('zpw_type', version.type)
    return url.href
  }
  /** Phản hồi danh sách nhóm → [mã nhóm], hoặc null khi không đúng dạng. Phản hồi chỉ có mã và số phiên bản, không có tên. */
  const readGroupList = payload => {
    const map = layersOf(payload).map(layer => layer.gridVerMap).find(value => value && typeof value === 'object' && !Array.isArray(value))
    if (!map) return null
    const ids = Object.keys(map), known = [...new Set(ids.map(canonicalGroupId).filter(Boolean))].slice(0, GROUP_LIST_MAX)
    return ids.length && !known.length ? null : known
  }
  /** Gói xin tin cũ của chat cá nhân, đúng định dạng sendWs của zca-js: phiên bản 1, mã lệnh, mã con 1, rồi JSON. */
  const encodeOldRequest = (lastId, reqId) => {
    if (!validCursor(lastId)) return null
    const json = new TextEncoder().encode(JSON.stringify({ first: true, lastId, preIds: [], req_id: String(reqId) }))
    const out = new Uint8Array(4 + json.length)
    out.set([1, OLD_CMD & 255, OLD_CMD >> 8, 1])
    out.set(json, 4)
    return out
  }
  const olderId = (a, b) => !a ? b : !b ? a : BigInt(b) < BigInt(a) ? b : a
  /** Số tin và mã tin cũ nhất trong một gói tin cũ; null khi gói không đúng dạng. */
  const oldPageFacts = payload => {
    const rows = payload?.data?.msgs
    if (!Array.isArray(rows)) return null
    return { tin: rows.length, cuNhat: rows.map(row => idText(row?.msgId)).filter(id => /^[1-9]\d{0,29}$/.test(id)).reduce(olderId, '') }
  }
  /**
   * Lần bấm kế gọi gì: danh sách nhóm trước, rồi từng lô chat cá nhân; null là đã hết. `old` là ô `oldChats`; ô của lần ghép khác coi như chưa có.
   * Danh sách nhóm vừa lỗi (`skipList`) thì lần kế sang chat cá nhân, để một bên hỏng không chặn bên kia.
   */
  const oldChatsStep = (old, link) => {
    const own = old && old.link === link ? old : {}
    return !own.listed && !own.skipList ? 'group-list' : !own.ended ? 'old-messages' : !own.listed ? 'group-list' : null
  }
  /** Trạng thái của nút để hiện. status: idle | waiting | done | error; `ended` là không còn gì để tải. */
  const oldChatsView = (old, link, now) => {
    if (!link) return null
    const own = old?.link === link ? old : null, ended = oldChatsStep(old, link) === null
    const late = !!own && !(now >= own.at && now - own.at < MORE_WAIT_MS)
    if (!own || (late && own.status !== 'waiting')) return { status: 'idle', part: '', added: 0, ended, reason: '' }
    if (own.status === 'waiting') return { status: late ? 'error' : 'waiting', part: own.part, added: 0, ended, reason: late ? 'qua-lau' : '' }
    return { status: own.status, part: own.part, added: own.added || 0, ended, reason: own.reason || '' }
  }
  /** Sau một lô tin cũ: đi tiếp từ tin cũ nhất. Zalo trả lô rỗng là hết (trừ lô đầu tiên: có thể Zalo chưa trả được, cho bấm lại); hai lô liền không lùi thêm được cũng coi là hết, để không hỏi mãi một chỗ. */
  const oldChatsNext = (old, { tin, cuNhat }) => {
    if (!tin) return { cursor: old.cursor ?? null, stuck: 0, ended: !!old.cursor, skipList: false }
    const moved = !!cuNhat && (!old.cursor || BigInt(cuNhat) < BigInt(old.cursor)), stuck = moved ? 0 : (old.stuck || 0) + 1
    return { cursor: moved ? cuNhat : old.cursor ?? null, stuck, ended: stuck >= 2, skipList: false }
  }
  const personId = value => { const id = idText(value).replace(/_0$/, ''); return validPeerUid(id) ? id : '' }
  /** Phản hồi danh sách bạn bè → { ds: [mã], du: đã đủ }, hoặc null khi không đúng dạng. */
  const readFriendIds = payload => {
    const rows = layersOf(payload).find(Array.isArray)
    if (!rows) return null
    const known = rows.slice(0, FRIEND_MAX).filter(row => personId(row?.userId))
    if (rows.length && !known.length) return null
    return { ds: [...new Set(known.filter(row => row.isFr !== 0).map(row => personId(row.userId)))], du: rows.length > 0 && rows.length < FRIEND_MAX }
  }
  // ── Tên, ảnh bạn bè và ảnh người gửi: chỉ rời trang khi chủ tài khoản đã đồng ý (hook.js giữ lựa chọn) ──
  const PEOPLE_MAX = 5000
  /** Tên để hiện: gộp khoảng trắng, bỏ ký tự điều khiển, cắt 200. Chỉ là một số điện thoại thì trống. Trùng ZaloPersonalPeopleRules.IsPhoneOnly ở backend. */
  const personName = value => {
    if (typeof value !== 'string') return ''
    const name = value.replace(/\s+/g, ' ').replace(/\p{Cc}/gu, '').replace(/ {2,}/g, ' ').trim().slice(0, 200).trim().toWellFormed()
    // Số chép từ nơi khác hay bị bọc ký tự ẩn: loại Cf và vài ký tự không hiện thuộc loại khác.
    const shown = name.replace(/[\p{Cf}\u034F\u115F\u1160\u2800\u3164\uFE00-\uFE0F\uFFA0]/gu, '')
    if (!shown.trim()) return ''
    // Chữ số là mọi chữ số thập phân Unicode (loại Nd); ngoặc, dấu cộng, chấm có cả dạng toàn chiều rộng; gạch nối gồm mọi loại gạch và dấu trừ.
    return /^[\p{Nd}\s+.()\p{Pd}\u2212\uFF08\uFF09\uFF0B\uFF0E]+$/u.test(shown) && (shown.match(/\p{Nd}/gu)?.length ?? 0) >= 7 ? '' : name
  }
  /** Danh sách bạn bè → [{ id, name, avatar }], null khi không có dòng nào đọc được. Chỉ đọc đúng các trường dùng tới; số điện thoại không bao giờ được đụng. */
  const readFriendPeople = payload => {
    const rows = layersOf(payload).find(Array.isArray)
    const known = rows ? rows.slice(0, FRIEND_MAX).filter(row => personId(row?.userId)) : []
    if (!known.length) return null
    const people = new Map()
    for (const row of known) {
      const id = personId(row.userId)
      if (row.isFr === 0 || people.has(id)) continue
      people.set(id, { id, name: personName(row.displayName) || personName(row.zaloName), avatar: chatAvatar(row.avatar, false) || '' })
    }
    return [...people.values()]
  }
  /** Lựa chọn đưa bạn bè phần nền báo cho trang: { uid, version }, null khi ngừng hay sai dạng. */
  const validShare = value => typeof value?.uid === 'string' && value.uid && value.uid.length <= 200 && Number.isSafeInteger(value.version) && value.version >= 0
    ? { uid: value.uid, version: value.version } : null
  /** Bản sao các tin, thêm `senderAvatar` và `peopleVersion` cho tin nhóm của người khác. Chat ẩn, chưa biết chat ẩn hay khác tài khoản thì không thêm. */
  const withSenderPhotos = (messages, { share, uid, hidden, photoOf }) => messages.map(message => {
    const { isGroup, isSelf, senderId, threadId } = message
    if (!share || share.uid !== uid || !hidden || !isGroup || isSelf || !senderId || senderId === uid) return message
    if (isHiddenChat(hidden, { threadId, isGroup }) || hidden.has(senderId) || isHiddenGroup(hidden, senderId)) return message
    const photo = chatAvatar(photoOf(senderId), false)
    return photo ? { ...message, senderAvatar: photo, peopleVersion: share.version } : message
  })
  // ── Lựa chọn đưa bạn bè lên CRM, phía phần nền ──
  const SHARE_CHOICES = new Set(['chua-tra-loi', 'dong-y', 'tu-choi'])
  const validShareState = value => SHARE_CHOICES.has(value?.choice) && Number.isSafeInteger(value.version) && value.version >= 0
  /** Khoá của một lần tắt đang chờ CRM xác nhận: mỗi cặp CRM và tài khoản một mục. */
  const offKey = (crmOrigin, uid) => `${crmOrigin} ${uid}`
  /** Phiên bản đang được phép gửi tên, ảnh; null là không gửi. Thiếu hay lệch bất cứ điều gì đều là null. */
  const activeShare = ({ peopleShare: share, peopleOff, uid, link, crmOrigin }) => uid && link && share && share.uid === uid && share.link === link
    && share.choice === 'dong-y' && validShareState(share) && !peopleOff?.[offKey(crmOrigin, uid)] ? share.version : null
  /** Giá trị CRM vừa báo. Cùng liên kết mà phiên bản nhỏ hơn (phản hồi cũ tới muộn), không đổi gì hay sai dạng thì trả `current`. */
  const nextShare = (current, { uid, link, choice, version }) => {
    if (!uid || !link || !validShareState({ choice, version })) return current ?? null
    if (current?.link === link && current.uid === uid && (version < current.version || (version === current.version && choice === current.choice))) return current
    return { uid, link, choice, version }
  }
  /** Bỏ ảnh người gửi của một tin khi không còn đúng phiên bản, hoặc khi ảnh làm tin vượt giới hạn một yêu cầu. */
  const fitPhoto = (row, version, maxBytes) => {
    if (!row || typeof row !== 'object' || (!('senderAvatar' in row) && !('peopleVersion' in row))) return row
    if (version !== null && row.peopleVersion === version && utf8Size([row]) < maxBytes) return row
    const { senderAvatar: _photo, peopleVersion: _version, ...rest } = row
    return rest
  }
  /** Lọc lại danh sách trang đưa ra (script trong tab Zalo giả được): chỉ chép mã, tên, ảnh. */
  const cleanFriendRows = (rows, ownUid) => {
    const people = new Map()
    for (const row of Array.isArray(rows) ? rows : []) {
      if (people.size >= PEOPLE_MAX) break
      const id = row?.id
      if (!validPeerUid(id) || id === ownUid || people.has(id)) continue
      people.set(id, { id, name: personName(row.name), avatar: chatAvatar(row.avatar, false) || '' })
    }
    return [...people.values()]
  }
  /** Cờ "là bạn" trong dữ liệu trang tự tải (hồ sơ của người vừa mở chat, danh sách bạn bè): [{ id, friend }]. */
  const friendFlags = root => {
    const flags = new Map()
    const note = (id, row) => { if (id && row && typeof row === 'object' && (row.isFr === 0 || row.isFr === 1) && flags.size < FRIEND_MAX) flags.set(id, row.isFr === 1) }
    for (const layer of layersOf(root)) {
      if (Array.isArray(layer)) { if (layer[0] && typeof layer[0] === 'object' && 'isFr' in layer[0]) for (const row of layer) note(personId(row?.userId), row) } else {
        for (const map of [layer.changed_profiles, layer.unchanged_profiles]) if (map && typeof map === 'object') for (const [key, row] of Object.entries(map)) note(personId(key) || personId(row?.userId), row)
      }
    }
    return [...flags].map(([id, friend]) => ({ id, friend }))
  }
  /**
   * Địa chỉ ảnh có sẵn trong dữ liệu trang đã nhận (danh sách bạn bè, hồ sơ người vừa mở chat, thông tin nhóm): [{ threadId, isGroup, url }].
   * Danh sách chat trên màn hình chỉ vẽ vài dòng đang hiện, nên chat chưa cuộn tới chỉ có ảnh từ đây. Địa chỉ chưa kiểm, dùng `rowAvatar` để xét.
   */
  const chatPhotos = root => {
    const found = new Map()
    const note = (threadId, isGroup, url) => { if (threadId && typeof url === 'string' && url && found.size < FRIEND_MAX) found.set(chatKey({ threadId, isGroup }), { threadId, isGroup, url }) }
    for (const layer of layersOf(root)) {
      if (Array.isArray(layer)) { if (layer[0] && typeof layer[0] === 'object' && 'userId' in layer[0]) for (const row of layer) note(personId(row?.userId), false, row?.avatar) } else {
        if (layer.changed_profiles && typeof layer.changed_profiles === 'object') for (const [key, row] of Object.entries(layer.changed_profiles)) note(personId(key) || personId(row?.userId), false, row?.avatar)
        if (layer.gridInfoMap && typeof layer.gridInfoMap === 'object') for (const [key, info] of Object.entries(layer.gridInfoMap)) note(canonicalGroupId(key), true, info?.avt || info?.fullAvt)
      }
    }
    return [...found.values()]
  }
  /** Tới lúc hỏi danh sách bạn bè chưa: mỗi ngày một lần, hoặc nhân viên bấm cập nhật (`asked`); `retryAt` là mốc chờ của lần chưa hỏi được. */
  const contactDue = (contacts, uid, now) => {
    if (!uid) return false
    if (contacts?.uid !== uid) return true
    if (now < (contacts.retryAt || 0)) return false
    return !!contacts.asked || !(now >= contacts.triedAt && now - contacts.triedAt < CONTACT_EVERY_MS)
  }
  /** 'yes' | 'no' | '' (chưa rõ). Chỉ nói "chưa kết bạn" khi có cờ riêng của người đó hoặc đã có đủ danh sách. */
  const friendStateOf = (book, id) => book.yes.has(id) ? 'yes' : book.no.has(id) || book.full ? 'no' : ''
  const friendLookupParams = ({ phone, imei }) => ({ phone: phone.replace(/^\+/, ''), avatar_size: 240, language: 'vi', imei, reqSrc: 40 })
  /** Nguồn lời mời ghi đúng như Zalo Web: 21 và mã nhóm khi chọn người từ danh sách thành viên, 30 khi tìm bằng số. */
  const friendRequestParams = ({ peerUid, message, imei, groupId }) => ({ toid: peerUid, msg: message, reqsrc: groupId ? 21 : 30, imei, language: 'vi', srcParams: JSON.stringify(groupId ? { groupid: groupId } : { uidTo: peerUid }) })
  const readFriendReply = async (keyText, text, step) => {
    let outer
    try { outer = nativeParse(String(text)) } catch { return { reason: 'loi-giai-ma' } }
    if (!outer || typeof outer !== 'object' || !Number.isSafeInteger(outer.error_code)) return { reason: 'sai-du-lieu' }
    const classify = code => {
      if (step === 'lookup' && code === 216) return { reason: 'da-gui', friendResult: 'not_found' }
      if (step === 'request' && (code === 225 || code === 222)) return { reason: 'da-gui', friendResult: 'friend' }
      if (step === 'request' && code === 215) return { reason: 'da-gui', friendResult: 'unavailable' }
      return { reason: 'loi-zalo', errorCode: code }
    }
    if (outer.error_code !== 0) return classify(outer.error_code)
    let data = outer.data
    if (typeof data === 'string') { try { data = nativeParse(await aesDecode(keyText, data)) } catch { return { reason: 'loi-giai-ma' } } }
    if (!data || typeof data !== 'object') return { reason: 'sai-du-lieu' }
    const code = data.error_code ?? data.error ?? 0
    if (!Number.isSafeInteger(code)) return { reason: 'sai-du-lieu' }
    if (code !== 0) return classify(code)
    if (step === 'request') return { reason: 'da-gui', friendResult: 'invited' }
    const peerUid = data.data?.uid ?? data.uid
    if (typeof peerUid === 'number') return { reason: 'sai-du-lieu' } // mã dạng số có thể đã bị làm tròn
    return validPeerUid(peerUid) ? { reason: 'da-gui', friendResult: 'found', peerUid } : { reason: 'da-gui', friendResult: 'unavailable' }
  }
  /**
   * Đọc một trường chuỗi số ở dạng GỐC trong văn bản JSON (không qua JSON.parse, nên số 17 chữ số không bị làm tròn).
   * `path` là tên khoá hoặc mảng tên khoá. Chỉ trả giá trị khi nó là chuỗi JSON khớp ^\d{1,30}$; số, chuỗi khác, khoá trùng hoặc JSON hỏng đều là null.
   */
  const scanJson = text => {
    const src = String(text)
    let i = 0
    const space = () => { while (i < src.length && ' \t\n\r'.includes(src[i])) i++ }
    const stringToken = () => {
      const start = i++
      while (i < src.length && src[i] !== '"') { if (src[i] === '\\') i++; i++ }
      if (i >= src.length) throw new Error('json')
      i++
      return nativeParse(src.slice(start, i))
    }
    const value = depth => {
      if (depth > 64) throw new Error('json')
      space()
      const ch = src[i]
      if (ch === '"') return { t: 'str', v: stringToken() }
      if (ch === '{') {
        i++; const entries = []; space()
        if (src[i] === '}') { i++; return { t: 'obj', e: entries } }
        for (;;) {
          space(); if (src[i] !== '"') throw new Error('json')
          const key = stringToken(); space()
          if (src[i++] !== ':') throw new Error('json')
          entries.push([key, value(depth + 1)]); space()
          if (src[i] === ',') { i++; continue }
          if (src[i++] === '}') return { t: 'obj', e: entries }
          throw new Error('json')
        }
      }
      if (ch === '[') {
        i++; space()
        if (src[i] === ']') { i++; return { t: 'arr' } }
        for (;;) {
          value(depth + 1); space()
          if (src[i] === ',') { i++; continue }
          if (src[i++] === ']') return { t: 'arr' }
          throw new Error('json')
        }
      }
      const literal = /^(?:true|false|null|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)/.exec(src.slice(i, i + 400))
      if (!literal) throw new Error('json')
      i += literal[0].length
      return { t: 'lit' }
    }
    const root = value(0)
    space()
    if (i !== src.length) throw new Error('json')
    return root
  }
  const rawStringField = (text, path) => {
    try {
      let node = scanJson(text)
      for (const key of Array.isArray(path) ? path : [path]) {
        if (node.t !== 'obj') return null
        const hits = node.e.filter(([name]) => name === key)
        if (hits.length !== 1) return null
        node = hits[0][1]
      }
      return node.t === 'str' && /^\d{1,30}$/.test(node.v) ? node.v : null
    } catch { return null }
  }
  const recordOk = (rec, now) => {
    if (!rec || typeof rec !== 'object') return false
    if (typeof rec.msgId !== 'string' || !/^\d{1,30}$/.test(rec.msgId)) return false
    const ts = rec.ts
    const n = typeof ts === 'number' ? (Number.isSafeInteger(ts) ? ts : NaN) : typeof ts === 'string' && /^\d{1,16}$/.test(ts) ? Number(ts) : NaN
    if (!(n >= MIN_TS && n <= now + DAY_MS)) return false
    return typeof rec.uidFrom === 'string' && typeof rec.msgType === 'string'
  }
  const flag = v => v === 1 || v === true ? 1 : 0
  const intCode = v => typeof v === 'number' && Number.isSafeInteger(v) ? v : null
  /**
   * Tham số của getrecentv2/getoldv2 (theo getCloudMessage của zca-js). `imei` chỉ nằm trong bộ nhớ trang.
   */
  const cloudParams = ({ groupId, cursor, imei }) => ({ groupId, globalMsgId: cursor ?? '0', count: HISTORY_PAGE, msgIds: [], imei, src: cursor ? 3 : 1 })
  const cloudUrl = (base, isOld, version, encrypted) => {
    const url = new URL(`${base}/api/cm/${isOld === 1 ? 'getoldv2' : 'getrecentv2'}`)
    url.searchParams.set('zpw_ver', version.ver)
    url.searchParams.set('zpw_type', version.type)
    url.searchParams.set('params', encrypted)
    url.searchParams.set('nretry', '0')
    return url.href
  }
  // Câu trả lời về riêng mục được hỏi, không phải lỗi của tài khoản. -69: ERR_STOP_RETRY của Zalo Web, hết tin, đừng hỏi lại.
  // 10002: mục không có lịch sử nhóm để đọc; nghĩa này suy ra từ các thư viện mã nguồn mở, Zalo không công bố.
  // Coi là trang rỗng cuối cùng để chỉ chốt mục đó; `doneReason` ghi mã để sau này còn tìm lại được.
  const CLOUD_END = new Set([10002, -69])
  const cloudFail = n => n === null ? { reason: 'sai-du-lieu' } : CLOUD_END.has(n)
    ? { reason: 'da-gui', messages: [], next: null, hasMore: 0, isOld: 0, isFiltered: 0, count: 0, endCode: n } : { reason: 'loi-zalo', errorCode: n }
  /**
   * Đọc phản hồi cloud, ba lớp (L1 văn bản HTTP, L2 sau AES, L3 nội dung). Mỗi lớp kiểm mã lỗi trước khi đọc lớp kế.
   * Trả { reason: 'da-gui', messages, next, hasMore, isOld, isFiltered, count, endCode? } hoặc { reason: 'loi-zalo', errorCode } | 'loi-giai-ma' | 'sai-du-lieu'.
   */
  const readCloudPage = async (keyText, responseText, groupId, uid, now = Date.now()) => {
    let outer
    try { outer = nativeParse(String(responseText)) } catch { return { reason: 'loi-giai-ma' } }
    if (!outer || typeof outer !== 'object') return { reason: 'sai-du-lieu' }
    const lerr = layer => {
      const code = layer.error_code
      if (code === 0) return null
      return cloudFail(intCode(code))
    }
    let fail = lerr(outer); if (fail) return fail
    if (typeof outer.data !== 'string') return { reason: 'sai-du-lieu' }
    let l2text, l2
    try { l2text = await aesDecode(keyText, outer.data); l2 = parseBig(l2text) } catch { return { reason: 'loi-giai-ma' } }
    if (!l2 || typeof l2 !== 'object') return { reason: 'sai-du-lieu' }
    fail = lerr(l2); if (fail) return fail
    let l3, rawNext
    if (typeof l2.data === 'string') {
      try { l3 = parseBig(l2.data) } catch { return { reason: 'loi-giai-ma' } }
      rawNext = rawStringField(l2.data, 'lastMsgId')
    } else if (l2.data && typeof l2.data === 'object' && !Array.isArray(l2.data)) {
      l3 = l2.data
      rawNext = rawStringField(l2text, ['data', 'lastMsgId'])
    } else return { reason: 'sai-du-lieu' }
    if (!l3 || typeof l3 !== 'object' || Array.isArray(l3)) return { reason: 'sai-du-lieu' }
    if (l3.error !== undefined && l3.error !== 0) return cloudFail(intCode(l3.error))
    const records = l3.groupMsgs
    if (!Array.isArray(records) || records.length > HISTORY_PAGE) return { reason: 'sai-du-lieu' }
    for (const rec of records) {
      if (!recordOk(rec, now)) return { reason: 'sai-du-lieu' }
      if (canonicalGroupId(idText(rec.idTo)) !== groupId) return { reason: 'sai-du-lieu' }
    }
    const messages = eventsFromPayload({ groupMsgs: records }, uid)
    if (messages.length !== records.length) return { reason: 'sai-du-lieu' }
    return { reason: 'da-gui', messages, next: rawNext, hasMore: flag(l3.hasMore), isOld: flag(l3.isOld), isFiltered: flag(l3.isFiltered), count: records.length }
  }

  // ── Kiểm trước phát (hook), danh sách đóng ──────────────────────────────────
  const PRE_SEND_REASONS = ['loi-tai-anh', 'sai-lenh', 'het-han', 'da-dung', 'khac-tai-khoan', 'chua-biet-chat-an', 'nhieu-tab', 'chat-an', 'qua-som', 'khong-co-khoa', 'khong-co-dia-chi', 'khong-co-imei', 'khong-ro-phien-ban', 'dang-chay', 'khac-ban-chuan-bi', 'chua-co-hook', 'phien-bi-ngat', 'hai-ban']
  const PRE_SEND = new Set(PRE_SEND_REASONS)
  const AFTER_SEND_REASONS = ['da-gui', 'loi-mang', 'loi-zalo', 'loi-giai-ma', 'sai-du-lieu', 'khong-ro']
  const AFTER_SEND = new Set(AFTER_SEND_REASONS)
  const preReason = value => PRE_SEND.has(value) ? value : 'sai-lenh'
  const afterReason = value => AFTER_SEND.has(value) ? value : 'khong-ro'
  const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/
  const validNonce = nonce => typeof nonce === 'string' && UUID.test(nonce)
  const validTtl = ttl => Number.isSafeInteger(ttl) && ttl >= TTL_MIN && ttl <= TTL_MAX
  /** Lượt ảnh còn phải tải ảnh về và tải lên trước lời gọi gửi. */
  const validPhotoTtl = ttl => Number.isSafeInteger(ttl) && ttl >= TTL_MIN && ttl <= PHOTO_TTL_MAX
  const validCursor = cursor => cursor === null || (typeof cursor === 'string' && /^\d{1,30}$/.test(cursor))
  const OTHER_DOC_MS = 20000
  /**
   * Kiểm toàn bộ danh sách trước phát. Trả về lý do từ chối (một trong PRE_SEND_REASONS) hoặc null.
   * `c`: { mode: 'prepare'|'fire', task, uid, ownUid, hidden (Set|null), hiddenOwner, ids (nhóm cần hỏi), cursor, isOld,
   *        usedNonces (Set), nonce, preparedNonce, ttlMs, monoAge, wallAge, otherDocAge (ms, null nếu chưa thấy), sinceLastActive (ms, Infinity nếu chưa),
   *        hasKey, hasBase, hasImei, hasVersion, busy }
   * `send-text` thêm `cut` (phiên bị Zalo ngắt) và lúc fire thêm `send`: { threadId, isGroup, text, clientId }.
   * Lượt ảnh: `photo` đúng, `mode` có thêm 'upload' (kiểm như fire, trước mỗi phần tải lên), chữ kèm được trống.
   */
  const preSendReason = c => {
    if (!validNonce(c.nonce)) return 'sai-lenh'
    const ids = Array.isArray(c.ids) ? c.ids : []
    if (c.task === 'group-history') {
      if (ids.length !== 1 || !canonicalGroupId(ids[0]) || ids[0] !== canonicalGroupId(ids[0]) || !validCursor(c.cursor) || (c.isOld !== 0 && c.isOld !== 1)) return 'sai-lenh'
    } else if (c.task === 'group-names') {
      if (!ids.length || ids.length > NAME_BATCH || !ids.every(validGroupId)) return 'sai-lenh'
    } else if (QUIET_TASKS.has(c.task)) {
      if (ids.length || c.groupId || c.itemId || c.peerUid || (c.task === 'old-messages' ? !validCursor(c.cursor) : (c.cursor ?? null) !== null)) return 'sai-lenh'
    } else if (c.task === 'group-members') { // không có `ids` là bước lấy danh sách; có `ids` là bước hỏi tên
      if (!c.groupId || c.groupId !== canonicalGroupId(c.groupId) || ids.length > MEMBER_PAGE || !ids.every(validPeerUid)) return 'sai-lenh'
    } else if (c.task === 'friend-lookup' || c.task === 'friend-request') {
      if (!validNonce(c.itemId) || (c.task === 'friend-request' && !validPeerUid(c.peerUid)) || (c.groupId && c.groupId !== canonicalGroupId(c.groupId))) return 'sai-lenh'
    } else if (c.task === SEND_TASK) { // người nhận chỉ tới ở bước fire
      if (ids.length || c.groupId || c.itemId || c.peerUid || (c.cursor ?? null) !== null) return 'sai-lenh'
    } else return 'sai-lenh'
    const calling = c.mode === 'fire' || c.mode === 'upload'
    if (calling) {
      if (c.nonce !== c.preparedNonce) return 'khac-ban-chuan-bi'
      if (!(c.photo ? validPhotoTtl : validTtl)(c.ttlMs)) return 'sai-lenh'
      const limit = c.ttlMs - 1000
      if (!(c.monoAge >= 0 && c.monoAge <= limit) || !(c.wallAge >= 0 && c.wallAge <= limit)) return 'het-han'
    }
    if (c.usedNonces?.has(c.nonce) && c.mode !== 'fire') return 'da-dung'
    if (!c.uid || c.uid !== c.ownUid) return 'khac-tai-khoan'
    if (!c.hidden || c.hiddenOwner !== c.ownUid) return 'chua-biet-chat-an'
    if (c.otherDocAge !== null && c.otherDocAge !== undefined && c.otherDocAge <= OTHER_DOC_MS) return 'nhieu-tab'
    if (c.task === SEND_TASK) {
      if (c.cut) return 'phien-bi-ngat'
      if (calling) {
        const { threadId, isGroup, text, clientId } = c.send || {}
        const target = isGroup === true ? canonicalGroupId(threadId) : isGroup === false && validPeerUid(threadId) ? threadId : ''
        if (!plainId(target) || target === c.ownUid || typeof text !== 'string' || (!c.photo && !text.trim()) || text.length > SEND_TEXT_MAX || typeof clientId !== 'string' || !/^\d{1,30}$/.test(clientId)) return 'sai-lenh'
        if (c.hidden.has(threadId) || isHiddenGroup(c.hidden, target)) return 'chat-an'
      }
    }
    if (c.task === 'group-members' && isHiddenGroup(c.hidden, c.groupId)) return 'chat-an'
    if (c.task === 'friend-request' ? isHiddenGroup(c.hidden, c.peerUid) || c.peerUid === c.ownUid : c.task === 'group-history' ? isHiddenGroup(c.hidden, ids[0]) : ids.some(id => isHiddenGroup(c.hidden, id) || c.hidden.has(id))) return 'chat-an'
    if (c.task !== SEND_TASK && !(c.sinceLastActive >= (c.task.startsWith('friend-') && c.lastWasFriend ? 0 : PACE.MIN_GAP_MS)) || (c.task.startsWith('friend-') && !(c.sinceSameKind >= FRIEND_MIN_MS))) return 'qua-som' // cùng khoảng cách tối thiểu với phần nền (1.8.0: 15 giây)
    if (!c.hasKey) return 'khong-co-khoa'
    if (!c.hasBase) return 'khong-co-dia-chi'
    if ((c.task === 'group-history' || c.task === 'contact-list' || c.task === SEND_TASK || c.task.startsWith('friend-')) && !c.hasImei) return 'khong-co-imei'
    if (c.task !== 'old-messages' && !c.hasVersion) return 'khong-ro-phien-ban' // gói socket không mang phiên bản
    if (c.busy) return 'dang-chay'
    return null
  }

  // ── Bảng quyết định C3.5 (kết quả fire) và C4 (phản hồi giữ chỗ) ─────────────
  const SOFT_PAUSE = new Set(['qua-som', 'dang-chay'])
  /**
   * Kết quả `fire` của hook → báo CRM và xử lý. `answer` là kết quả từ cầu nối (có thể sai dạng).
   * { outcome: 'not-sent'|'done'|'zalo-error'|'unknown', errorCode?, halt: null|'loi-zalo-<mã>'|'khong-ro-ket-qua', pause: lý do|null, delayMs }
   */
  const classifyFire = answer => {
    const unknown = { outcome: 'unknown', halt: 'khong-ro-ket-qua', pause: null, delayMs: 0 }
    if (!answer || typeof answer !== 'object') return unknown
    const { phase, reason } = answer
    if (phase === 'truoc-phat' && PRE_SEND.has(reason)) return { outcome: 'not-sent', halt: null, pause: SOFT_PAUSE.has(reason) ? null : reason, delayMs: SOFT_PAUSE.has(reason) ? 60000 : 0 }
    if (phase === 'sau-phat' && reason === 'da-gui') return { outcome: 'done', halt: null, pause: null, delayMs: 0 }
    if (phase === 'sau-phat' && reason === 'loi-zalo') {
      const code = intCode(answer.errorCode)
      if (code !== null && code !== 0) return { outcome: 'zalo-error', errorCode: code, halt: `loi-zalo-${code}`, pause: null, delayMs: 0 }
    }
    return unknown
  }
  /**
   * Kết quả `fire` của `send-text` → báo CRM. Chỉ lý do trước phát mới được nói "chưa gửi"; đã gọi Zalo mà không chắc thì là không rõ.
   * Lý do gốc không rời máy: chat ẩn chỉ còn lý do chung. Mã lỗi phải vừa int32 của CRM.
   */
  const classifySend = answer => {
    const { phase, reason, msgId, errorCode } = answer && typeof answer === 'object' ? answer : {}
    if (phase === 'truoc-phat' && PRE_SEND.has(reason)) return { outcome: 'not-sent', reason: reason === 'chat-an' ? 'khong-gui-duoc' : reason === 'loi-tai-anh' ? reason : 'chua-goi' }
    if (phase === 'sau-phat' && reason === 'da-gui' && plainId(msgId)) {
      const photoUrl = safeUrl(answer.photoUrl), thumbUrl = safeUrl(answer.thumbUrl)
      return { outcome: 'sent', msgId, ...(photoUrl ? { photoUrl } : {}), ...(photoUrl && thumbUrl ? { thumbUrl } : {}) }
    }
    if (phase === 'sau-phat' && reason === 'loi-zalo' && intCode(errorCode) && errorCode >= -(2 ** 31) && errorCode < 2 ** 31) return { outcome: 'zalo-error', errorCode }
    return { outcome: 'unknown' }
  }
  // Trang chỉ có một chỗ chuẩn bị: gửi tin và việc khác đi lần lượt, gửi tin đang đợi luôn được trước.
  const createPageTurn = () => {
    const waiting = { send: [], other: [] }
    let holder = '', changed, notify
    const arm = () => { changed = new Promise(resolve => { notify = resolve }) }
    const change = () => { const done = notify; arm(); done() }
    const grant = () => {
      if (holder) return
      const kind = waiting.send.length ? 'send' : 'other'
      const next = waiting[kind].shift()
      if (!next) return
      holder = kind
      let released = false
      next(() => { if (released) return; released = true; holder = ''; grant(); change() })
      change()
    }
    arm()
    return {
      acquire: kind => new Promise(resolve => { waiting[kind === 'send' ? 'send' : 'other'].push(resolve); grant() }),
      holder: () => holder,
      changed: () => changed, // xong ở lần đổi người giữ kế tiếp
    }
  }
  /** Phần nền thức dậy thấy lượt gửi dở: chỉ báo, không bao giờ gọi Zalo. Đã chuyển lệnh sang trang thì không được nói "chưa gửi". */
  const sendWakeDecision = phase => phase === 'preparing' ? 'drop' : phase === 'claiming' || phase === 'uploading' ? 'not-sent' : 'unknown'
  // ── Kết bạn: phần quyết định thuần (H3, H4) ─────────────────────────────────
  const FRIEND_RESULTS = { 'friend-lookup': ['found', 'not_found', 'unavailable'], 'friend-request': ['invited', 'friend', 'unavailable'] }
  /** Như classifyFire, nhưng `done` mà kết quả không thuộc đúng bước thì coi là không rõ. */
  const classifyFriend = (task, answer) => {
    const verdict = classifyFire(answer)
    if (verdict.outcome !== 'done') return verdict
    return FRIEND_RESULTS[task]?.includes(answer.friendResult) ? { ...verdict, friendResult: answer.friendResult } : classifyFire(null)
  }
  /** `friend` trong GET active-calls/state: { itemId, step } hoặc null khi thiếu hay sai dạng. Người chọn từ nhóm có thêm `peerId` và `groupId`. */
  const friendStepOf = data => {
    const f = data?.friend
    if (!validNonce(f?.itemId) || !validNonce(f.batchId) || !['lookup', 'request'].includes(f.step)) return null
    return { itemId: f.itemId, batchId: f.batchId, step: f.step, ...(f.step === 'request' && validPeerUid(f.peerId) ? { peerId: f.peerId, groupId: canonicalGroupId(f.groupId) } : {}) }
  }
  /** Mã Zalo đã tìm được chỉ dùng tiếp khi đúng liên kết, đúng tài khoản và không ẩn. `hidden` null là chưa biết danh sách ẩn. */
  const friendPeer = (entry, { link, uid, hidden }) => entry && link && uid && entry.link === link && entry.uid === uid && validPeerUid(entry.peerUid) && entry.peerUid !== uid &&
    hidden && !hidden.has(entry.peerUid) && !isHiddenGroup(hidden, entry.peerUid) ? entry.peerUid : null
  /** Chờ bao lâu trước khi thử lại một bước kết bạn chưa phát. Luôn lớn hơn 0 để không quay vòng liên tục. */
  const friendDelay = reason => ['nhieu-tab', 'hai-ban'].includes(reason) ? OTHER_DOC_MS : ['qua-som', 'dang-chay', 'het-han', 'chat-an'].includes(reason) ? FRIEND_MIN_MS : 60000
  // C4b: pure activeRun transition decisions, shared by recovery and disconnect paths.
  const detachRunDecision = phase => phase === 'sending' ? 'wait-fire' : 'release'
  const wakeRunDecision = ({ phase, sameLink, historyDone = false } = {}) => {
    if (phase === 'preparing') return 'release'
    if (phase === 'reserving') return sameLink ? 'not-sent' : 'release'
    if (phase === 'sending') {
      if (!sameLink) return 'release'
      return historyDone ? 'done' : 'unknown'
    }
    return 'release'
  }
  const HALT_RE = /^[a-z0-9-]{1,40}$/
  const retryMs = value => Number.isFinite(value) && value >= 0 ? Math.min(Math.max(Math.trunc(value), 1000), 26 * HOUR_MS) : 60000
  /**
   * Phản hồi `POST active-calls` → việc cần làm. `ctx`: { cancelled, q1 } (q1: Q1 đạt sau lần chờ này).
   * kind: 'proceed' | 'not-sent' (giấy phép đã cấp nhưng không dùng) | 'release' (không có giấy phép) | 'reauth'
   */
  const reserveDecision = (status, data, ctx = {}) => {
    const body = data && typeof data === 'object' ? data : null
    if (status === 200) {
      if (body && validTtl(body.ttlMs)) {
        if (ctx.cancelled || !ctx.q1) return { kind: 'not-sent', delayMs: 0 }
        const key = ctx.task === 'friend-lookup' ? 'phone' : ctx.task === 'friend-request' ? 'message' : null
        if (key) {
          const value = body[key]
          if (typeof value !== 'string' || (key === 'phone' ? !/^\+84\d{9}$/.test(value) : !value || value.length > FRIEND_MESSAGE_MAX)) return { kind: 'not-sent', delayMs: 0 }
          return { kind: 'proceed', ttlMs: body.ttlMs, payload: { [key]: value } }
        }
        return { kind: 'proceed', ttlMs: body.ttlMs }
      }
      return { kind: 'release', delayMs: 60000 }
    }
    if (status === 401) return { kind: 'reauth' }
    if (status === 409 && body) {
      switch (body.reason) {
        case 'cho-ban-giao': return { kind: 'release', delayMs: 5 * 60000, waitHandoff: true }
        case 'khong-con-hop-le': case 'da-moi': return { kind: 'release', delayMs: 0 }
        case 'tam-dung': return { kind: 'release', delayMs: 60000 }
        case 'ngoai-gio': case 'qua-som': case 'dang-co-luot': case 'het-han-gio': case 'het-han-ngay': return { kind: 'release', delayMs: retryMs(body.retryAfterMs) }
        case 'khong-phai-may-chinh': return { kind: 'release', delayMs: 0, pause: 'may-khac-dang-chay' }
        case 'dung-an-toan': return { kind: 'release', delayMs: 0, halt: { reason: typeof body.haltReason === 'string' && HALT_RE.test(body.haltReason) ? body.haltReason : 'khong-ro-ket-qua', haltSeq: Number.isSafeInteger(body.haltSeq) && body.haltSeq >= 0 ? body.haltSeq : null } }
        default: return { kind: 'release', delayMs: 60000 }
      }
    }
    return { kind: 'release', delayMs: 60000 }
  }

  // ── Chọn nhóm kế (C2) ────────────────────────────────────────────────────────
  /**
   * `chats`: các lựa chọn nhóm đã được CRM xác nhận ({ threadId, isGroup }). `groups`: { [groupId]: { calls, done } }, `counts`: { [groupId]: số tin }.
   * Trả { next: { crmThreadId, groupId } | null, duplicates: [groupId], needed, finished }.
   */
  const SETUP_GROUPS = 15
  /**
   * Danh sách nhóm được lấy tin cũ: tối đa 15. `have` (đã chốt) luôn giữ nguyên chỗ và thứ tự, chỉ bổ sung vào chỗ trống,
   * nên tổng số nhóm từng được hỏi Zalo không bao giờ vượt trần. Nhóm có tin thật đứng trước, rồi tới `lastAt`, rồi mã nhóm.
   */
  const pickSetupGroups = (chats, hidden, { max = SETUP_GROUPS, have = [], isSeen = () => true } = {}) => {
    const kept = list(have).slice(0, max)
    const rows = new Map()
    for (const chat of list(chats)) {
      if (!chat?.isGroup) continue
      const id = canonicalGroupId(String(chat.threadId ?? ''))
      if (!id || isHiddenGroup(hidden, id)) continue
      if (kept.includes(id)) continue
      const at = Number.isFinite(chat.lastAt) ? chat.lastAt : 0
      const old = rows.get(id)
      rows.set(id, { seen: !!old?.seen || !!isSeen(chat), at: Math.max(at, old?.at ?? at) })
    }
    const more = [...rows].sort(([a, x], [b, y]) => y.seen - x.seen || y.at - x.at || (a < b ? -1 : a > b ? 1 : 0)).map(([id]) => id)
    return [...kept, ...more].slice(0, max)
  }
  const setupSteps = ({ connected, knowsHidden, synced, syncParts = [], restoreProblem, groups, historyPicked, historyPart = 0, namesLeft, namesMissing = namesLeft, namesTotal = 0, halt, historyStatus, historyReason, namesStatus, namesReason }) => {
    const sync = connected && knowsHidden && synced ? 'done' : 'running'
    const history = { state: groups == null ? 'waiting' : historyPicked.needed === 0 ? 'done' : 'running', done: historyPicked.finished, total: historyPicked.needed + historyPicked.finished, part: historyPicked.needed ? historyPart : 0 }
    const names = { state: namesLeft === 0 ? 'done' : 'running', left: namesLeft, missing: namesMissing, total: Math.max(namesTotal, namesMissing) }
    // Bước đồng bộ đếm theo bước con đã xong; chưa xong hẳn thì không bao giờ đầy.
    const syncTotal = syncParts.length || 1
    const syncDone = sync === 'done' ? syncTotal : Math.min(syncTotal - 1, syncParts.filter(Boolean).length)
    const syncAt = sync === 'done' ? -1 : syncParts.findIndex(part => !part) // bước con đang chờ, để màn hình nói rõ đang làm gì
    return { sync, syncDone, syncTotal, syncAt, history, names, done: sync === 'done' && history.state === 'done' && names.state === 'done', stopped: halt?.reason || restoreProblem || (historyStatus === 'paused' && historyReason) || (namesStatus === 'paused' && namesReason) || '' }
  }
  const setupEtaMs = ({ historyLeft, namesLeft, pace = PACE }) => (historyLeft * HISTORY_MAX_CALLS + Math.ceil(namesLeft / NAME_BATCH)) * (pace.MIN_GAP_MS + pace.JITTER_MS / 2)
  const pickHistoryGroup = ({ chats, hidden, groups = {}, counts = {}, cap = HISTORY_CAP, maxCalls = HISTORY_MAX_CALLS, only }) => {
    const byId = new Map()
    const dup = new Set()
    for (const chat of list(chats)) {
      if (!chat?.isGroup) continue
      const groupId = canonicalGroupId(String(chat.threadId ?? ''))
      if (!groupId || (only != null && !only.has(groupId))) continue
      if (byId.has(groupId)) dup.add(groupId)
      else byId.set(groupId, String(chat.threadId))
    }
    const ordered = [...byId.keys()].sort((a, b) => a.length - b.length || (a < b ? -1 : a > b ? 1 : 0))
    let next = null, needed = 0, finished = 0
    for (const groupId of ordered) {
      if (isHiddenGroup(hidden, groupId)) continue // kể cả nhóm đã lấy xong rồi mới bị ẩn
      const g = groups[groupId]
      const done = !!g?.done || dup.has(groupId) || (counts[groupId] || 0) >= cap || (g?.calls || 0) >= maxCalls
      if (done) { finished++; continue }
      needed++
      next ??= { crmThreadId: byId.get(groupId), groupId }
    }
    return { next, duplicates: [...dup].filter(id => !groups[id]?.done), needed, finished }
  }

  // ── Nhân viên bấm "Lấy thêm tin cũ" (1.15.0, cho mọi chat từ 1.20.0) ─────────────────────────────────
  const MORE_WAIT_MS = 10 * 60000 // quá mức này thì bỏ lần bấm: nhân viên không còn đợi
  /** Zalo không còn tin cũ hơn cho nhóm này. Bản ghi trước 1.15.0 không có `ended` thì suy từ lý do chốt, hoặc từ việc không còn con trỏ. */
  const historyEnded = group => !!group && (group.ended === true || /^(?:het-tin|khong-con-tro|zalo-)/.test(group.doneReason || '') || (!!group.done && group.calls > 0 && group.cursor == null))
  // Từ 1.20.0 một lần bấm là một đợt cho mọi chat: `historyRound` = { id, link, uid, status: 'running' | 'paused' | 'done', reason, left: [nhóm còn phải lấy], total,
  // failed: nhóm Zalo báo lỗi, people: lô tin cá nhân còn lại, asked: lô đã lấy, peopleTotal, peopleReason, added: tin nhóm mới, tin: tin cá nhân Zalo trả, at }. Mỗi lượt vẫn là một lời gọi có giấy phép riêng.
  const ROUND_PEOPLE = 5
  const ownRound = (round, link, uid) => round && link && round.link === link && round.uid === uid ? round : null
  /** Nhóm của một đợt: mọi nhóm CRM đã nhận, không ẩn, không trùng mã, chưa hết tin; nhóm vừa có tin đi trước. */
  const roundGroups = ({ chats, hidden, groups = {} }) => {
    const found = new Map(), twice = new Set()
    for (const chat of list(chats)) {
      const id = chat?.isGroup ? canonicalGroupId(String(chat.threadId ?? '')) : ''
      if (!id) continue
      if (found.has(id)) twice.add(id)
      else found.set(id, Number(chat.lastAt) || 0)
    }
    return [...found].filter(([id]) => !twice.has(id) && !isHiddenGroup(hidden, id) && !historyEnded(groups[id])).sort((a, b) => b[1] - a[1]).map(([id]) => id)
  }
  /** Hết việc thì chốt đợt. */
  const settleRound = round => round.left.length || round.people > 0 ? round : { ...round, status: 'done', reason: '' }
  /** Ước tính cho `calls` lượt: mỗi lượt cách nhau một nhịp, và mỗi giờ không quá HOUR_CAP lượt. */
  const roundEtaMs = calls => calls <= 0 ? 0 : Math.floor((calls - 1) / PACE.HOUR_CAP) * HOUR_MS + ((calls - 1) % PACE.HOUR_CAP + 1) * (PACE.MIN_GAP_MS + PACE.JITTER_MS / 2)
  /** Phần của đợt được đưa ra bảng: chỉ có số đếm và lý do. */
  const roundView = (round, link, uid) => {
    const own = ownRound(round, link, uid)
    if (!own) return null
    const { status, reason = '', left, total, failed = 0, people, asked = 0, peopleTotal, peopleReason = '', added = 0, tin = 0 } = own, calls = left.length + people
    return { status, reason, done: total - left.length - failed, total, failed, peopleDone: asked, peopleTotal, peopleReason, added, tin, etaMs: roundEtaMs(calls), overDay: calls > PACE.DAY_CAP }
  }

  // ── Nhận tin lịch sử (C5), hàm thuần dùng trong transaction IndexedDB ───────
  /**
   * Kế hoạch ghi một trang. `existing`: { queueKeys: Set 'messageId|type' đã có trong queue, queueLanes: Map key→lane, seenKeys: Set, historyIds: Set messageId, historyCount, calls (sau khi tăng), queueSize }.
   * `write` sai (Q3) thì chỉ chốt tiến độ. `more`: nhân viên bấm lấy thêm, nhận trọn một trang dù đã đủ 100. Trả { puts, countAfter, overCap, abort, group: { done, doneReason, cursor, isOld, boTrang? }, historyIdsAdd }.
   */
  const planHistoryPage = ({ messages, groupId, crmThreadId, hidden, page, existing, write = true, cap = HISTORY_CAP, maxCalls = HISTORY_MAX_CALLS, maxQueue = QUEUE_HISTORY_MAX, more = false }) => {
    const puts = []
    const idsAdd = []
    let count = existing.historyCount || 0
    const limit = more ? count + HISTORY_PAGE : cap
    let overCap = 0
    const taken = new Set()
    const idsSeen = new Set(existing.historyIds || [])
    if (write) {
      for (const m of list(messages)) {
        if (!m || canonicalGroupId(m.threadId) !== groupId || isHiddenGroup(hidden, m.threadId) || hidden?.has(m.threadId)) continue
        const key = `${m.messageId}|${m.type}`
        if (taken.has(key)) continue
        taken.add(key)
        const inQueue = existing.queueKeys?.has(key)
        const inSeen = existing.seenKeys?.has(key)
        const row = { ...m, threadId: crmThreadId, lane: 'history' }
        if (m.type === 'recall') { if (!inQueue && !inSeen) puts.push(row); continue }
        if (idsSeen.has(m.messageId)) continue
        if (count >= limit) { overCap++; continue }
        idsSeen.add(m.messageId); idsAdd.push(m.messageId); count++
        if (!inQueue && !inSeen) puts.push(row)
      }
    }
    const group = { done: false, doneReason: '', cursor: page.next ?? null, isOld: page.isOld === 1 ? 1 : 0 }
    const finish = reason => { group.done = true; group.doneReason = reason }
    if (write && (existing.queueSize || 0) + puts.length > maxQueue) {
      finish('hang-doi-day')
      group.boTrang = page.count || 0
      return { puts: [], countAfter: existing.historyCount || 0, overCap: 0, abort: true, group, historyIdsAdd: [] }
    }
    if (page.endCode || page.hasMore !== 1 || page.count === 0 || page.next == null) group.ended = true // nhớ riêng, vì lý do chốt nhóm có thể là 'du-100'
    if (count >= cap) finish('du-100')
    else if (page.endCode) finish(`zalo-${page.endCode}`)
    else if ((existing.calls || 0) >= maxCalls) finish('het-luot')
    else if (page.hasMore !== 1) finish('het-tin')
    else if (page.count === 0) finish('het-tin')
    else if (page.next === null || page.next === undefined) finish('khong-con-tro')
    if (more && existing.done && !group.done) finish(existing.doneReason || 'het-luot') // nhóm đã chốt thì phần tự động không lấy lại
    return { puts, countAfter: count, overCap, abort: false, group, historyIdsAdd: idsAdd }
  }

  // ── Tin thu hồi chờ tin gốc, ghép kết quả gửi tin (C6a), thứ tự loại khi đầy (prune) ──
  /** Dòng thu hồi có tin gốc (cùng uid + messageId, không phải thu hồi) còn trong queue: bị giữ lại. */
  const heldRecalls = rows => {
    const originals = new Set(list(rows).filter(r => r.type !== 'recall').map(r => `${r.uid}|${r.messageId}`))
    return new Set(list(rows).filter(r => r.type === 'recall' && originals.has(`${r.uid}|${r.messageId}`)))
  }
  /** Kết quả gửi tin phải khớp số lượng và từng cặp (messageId, type); không khớp thì cả lô là lỗi tạm. Trả Map 'messageId|type' → status hoặc null. */
  const matchSendResults = (batch, results) => {
    if (!Array.isArray(results) || results.length !== batch.length) return null
    const out = new Map()
    for (const r of results) {
      if (!r || typeof r.messageId !== 'string' || typeof r.type !== 'string') return null
      out.set(`${r.messageId}|${r.type}`, r.status)
    }
    if (out.size !== batch.length) return null
    for (const row of batch) if (!out.has(`${row.messageId}|${row.type}`)) return null
    return out
  }
  /** Dòng cần xoá khỏi queue: hết tuổi, rồi quá `max` thì dòng lịch sử cũ nhất trước, sau đó dòng thụ động cũ nhất. Đọc `lane` đúng lúc gọi. */
  const pruneRows = (rows, cutoff, max) => {
    const fresh = list(rows).filter(r => r.createdAt >= cutoff).sort((a, b) => a.createdAt - b.createdAt)
    const stale = list(rows).filter(r => r.createdAt < cutoff)
    let excess = Math.max(0, fresh.length - max)
    const drop = [...stale]
    for (const r of fresh.filter(r => r.lane === 'history')) { if (excess <= 0) break; drop.push(r); excess-- }
    for (const r of fresh.filter(r => r.lane !== 'history')) { if (excess <= 0) break; drop.push(r); excess-- }
    return drop
  }

  // ── Danh sách ẩn gắn với UID chủ (hook) và tài liệu hiện hành của tab (nền) ──
  /**
   * Máy trạng thái danh sách ẩn. `s`: { uid, hidden, hiddenOwner, pending }. `input`: { uid: UID sau khi áp object ('' nếu chưa biết), hidden: mảng|null }.
   * Trả { state, resetGroups, emitHidden }.
   */
  const reduceHidden = (s, input) => {
    let { uid, hidden, hiddenOwner, pending } = s
    const nextUid = input.uid || uid
    const changed = !!uid && !!nextUid && uid !== nextUid
    const first = !uid && !!nextUid
    if (changed) { hidden = null; hiddenOwner = null; pending = null }
    uid = nextUid
    let emitHidden = false
    if (Array.isArray(input.hidden)) {
      if (uid) { hidden = input.hidden; hiddenOwner = uid; pending = null; emitHidden = true } else pending = input.hidden
    } else if (first && pending) { hidden = pending; hiddenOwner = uid; pending = null; emitHidden = true }
    return { state: { uid, hidden, hiddenOwner, pending }, resetGroups: changed, emitHidden }
  }
  /** `tabDocs[tab]` chỉ tiến theo docOrigin: tài liệu cũ tới muộn không đưa lại. Trả { doc, changed }. */
  const nextTabDoc = (current, incoming) => {
    if (!incoming || typeof incoming.docId !== 'string' || !UUID.test(incoming.docId) || !Number.isFinite(incoming.docOrigin)) return { doc: current || null, changed: false }
    if (!current) return { doc: { docId: incoming.docId, docOrigin: incoming.docOrigin }, changed: true }
    if (current.docId === incoming.docId) return { doc: current, changed: false }
    if (incoming.docOrigin > current.docOrigin) return { doc: { docId: incoming.docId, docOrigin: incoming.docOrigin }, changed: true }
    return { doc: current, changed: false }
  }

  // ── Di trú từ 1.3 (C7) ──────────────────────────────────────────────────────
  const OLD_PRE_PROBE = new Set(['khong-co-tab', 'khac-trang', 'qua-som', 'khong-co-socket', 'khac-socket', 'sai-lenh'])
  const OLD_PRE_NAMES = new Set(['khong-co-khoa', 'khong-co-dia-chi', 'khong-ro-phien-ban', 'dang-chay'])
  const migrationReason = text => `di-tru-${String(text).replace(/[^a-z0-9-]/gi, '').toLowerCase().slice(0, 30) || 'khac'}`
  /** Bằng chứng 1.3 trong storage → { hadLegacy, haltReason | null }. */
  const legacyEvidence = state => {
    const s = state || {}
    let reason = null
    if (s.probeRun) reason = `phase-${s.probeRun.phase || 'khac'}`
    else if (s.probe?.status === 'paused' && !OLD_PRE_PROBE.has(s.probe.reason)) reason = s.probe.reason || 'khac'
    else if (s.nameRun?.phase === 'sending') reason = 'dang-hoi-ten'
    else if (s.groupNames?.status === 'paused' && !OLD_PRE_NAMES.has(s.groupNames.reason)) reason = s.groupNames.reason || 'khac'
    const hadLegacy = !!(s.probe || s.probeRun || s.nameRun || s.groupNames || list(s.callLog?.calls).length)
    return { hadLegacy, haltReason: reason === null ? null : migrationReason(reason) }
  }

  // ── Báo kỹ thuật `lichSu` (C9): đúng các khoá này, giá trị chỉ là số, bool hoặc chuỗi enum ──
  const LICH_SU_KEYS = ['trangThai', 'lyDo', 'dungChung', 'soNhomCan', 'soNhomXong', 'soLuot', 'tinDaNhan', 'tinVuotMuc', 'tinBoDoDay', 'baoCaoCho', 'coImei', 'coMaTrongKho', 'coDiaChiLichSu']
  const HISTORY_STATUS = new Set(['idle', 'running', 'paused', 'done'])
  const HISTORY_REASONS = new Set(['', ...PRE_SEND_REASONS, 'may-khac-dang-chay', 'nguoi-dung', 'cho-ban-giao', 'het-nhom', 'khong-ro-ket-qua', 'chua-ban-giao'])
  const num = v => Number.isSafeInteger(v) && v >= 0 ? v : 0
  const lichSuReport = r => ({
    trangThai: HISTORY_STATUS.has(r?.trangThai) ? r.trangThai : 'idle',
    lyDo: HISTORY_REASONS.has(r?.lyDo) || /^(?:loi-zalo--?\d{1,9}|di-tru-[a-z0-9-]{1,30})$/.test(String(r?.lyDo)) ? String(r.lyDo) : 'khac',
    dungChung: r?.dungChung === true, soNhomCan: num(r?.soNhomCan), soNhomXong: num(r?.soNhomXong), soLuot: num(r?.soLuot),
    tinDaNhan: num(r?.tinDaNhan), tinVuotMuc: num(r?.tinVuotMuc), tinBoDoDay: num(r?.tinBoDoDay), baoCaoCho: num(r?.baoCaoCho),
    coImei: r?.coImei === true, coMaTrongKho: r?.coMaTrongKho === true, coDiaChiLichSu: r?.coDiaChiLichSu === true,
  })
  /** Lý do dừng lịch sử hiển thị trong popup/báo cáo: chỉ hằng số hoặc dạng loi-zalo-<số>, di-tru-<chuỗi>. */
  const historyReason = value => HISTORY_REASONS.has(value) || /^(?:loi-zalo--?\d{1,9}|di-tru-[a-z0-9-]{1,30})$/.test(String(value)) ? String(value) : 'khac'
  // ── Kết nối một nút (kế hoạch 16/12/2026, mục A, B, C) ──────────────────────────────
  // Cổng `externally_connectable` giữa trang CRM và phần nền; luồng Kết nối là máy trạng thái thuần để test bằng node --test.
  const BRIDGE_PROTOCOL = 1
  const BRIDGE_PORT = `vni-crm/${BRIDGE_PROTOCOL}`
  const CONNECT_LIMITS = Object.freeze({ zaloLoginMs: 180000, crmLoginMs: 300000, crmCallMs: 30000, permissionWaitMs: 5000, hiddenWaitMs: 60000, reloadWaitMs: 15000, crmStaleMs: 8000, crmReloadMs: 10000 })
  const CONNECT_ACTIVE = new Set(['zalo-tab', 'zalo-account', 'crm', 'choose-crm', 'pairing', 'confirm-new', 'hidden'])
  const B64URL_43 = /^[A-Za-z0-9_-]{43}$/
  const REQUEST_ID = /^[A-Za-z0-9_-]{8,64}$/
  const TOKEN_ERRORS = { 'no-permission': 'no-permission', 'rate-limited': 'rate-limited', 'crm-signed-out': 'crm-signed-out', 'crm-error': 'crm-error' }
  /** Chỉ trang trên đúng origin trong danh sách CRM, khung chính của một tab, đúng tên cổng. Tiện ích khác (có sender.id) bị từ chối. */
  const isAllowedCrmSender = (sender, origins, portName = BRIDGE_PORT) => {
    if (portName !== BRIDGE_PORT || !sender || typeof sender !== 'object') return false
    if (sender.id !== undefined || !sender.tab || sender.frameId !== 0 || typeof sender.origin !== 'string') return false
    try { if (sender.url && new URL(sender.url).origin !== sender.origin) return false } catch { return false }
    return list(origins).some(item => item?.origin === sender.origin)
  }
  const base64Url = bytes => btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '')
  const randomBytes = n => crypto.getRandomValues(new Uint8Array(n))
  /** verifier 32 byte ngẫu nhiên (43 ký tự base64url): không bao giờ rời tiện ích trước lời gọi pair. */
  const makeVerifier = (random = randomBytes) => base64Url(random(32))
  const makeRequestId = (random = randomBytes) => base64Url(random(12))
  /** challenge = base64url(SHA-256(verifier)), như PKCE S256 và ZaloPersonalPairingRules.ChallengeOf ở backend. */
  const challengeOf = async verifier => base64Url(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))))
  /** Tên Zalo đi qua cổng: bỏ ký tự điều khiển và mọi dãy từ 7 chữ số (có thể là số điện thoại). */
  const portZaloName = value => clip(value, 200).replace(/[\u0000-\u001f\u007f]/g, '').replace(/\+?\d(?:[\s.-]?\d){6,}/g, '…').trim().slice(0, 120)
  /** Tin bảng chỉ chở challenge; không UID, mã thiết bị hay nội dung tin. */
  const portMessage = (type, fields = {}) => {
    if (type === 'panel-request') return { type, requestId: String(fields.requestId), challenge: String(fields.challenge) }
    if (type === 'ready') return { type, protocol: BRIDGE_PROTOCOL }
    if (type === 'pair-request') return { type, requestId: String(fields.requestId), challenge: String(fields.challenge), zaloName: portZaloName(fields.zaloName) }
    if (type === 'paired') return { type, requestId: String(fields.requestId), zaloName: portZaloName(fields.zaloName) }
    throw new Error(`port-message:${type}`)
  }
  /** Tin trang CRM gửi qua cổng, đã kiểm dạng; sai dạng thì null. */
  const readPortMessage = message => {
    if (!message || typeof message !== 'object') return null
    if (message.type === 'hello' && message.protocol === BRIDGE_PROTOCOL) return { type: 'hello', canPair: message.canPair === true }
    if (message.type === 'panel-clear') return { type: 'panel-clear' }
    if (typeof message.requestId !== 'string' || !REQUEST_ID.test(message.requestId)) return null
    if (message.type === 'panel-grant' && typeof message.grant === 'string' && B64URL_43.test(message.grant)) return { type: 'panel-grant', requestId: message.requestId, grant: message.grant }
    if (message.type === 'panel-error') return { type: 'panel-error', requestId: message.requestId, reason: Object.hasOwn(TOKEN_ERRORS, message.reason) ? TOKEN_ERRORS[message.reason] : (message.reason === 'busy' ? 'busy' : 'crm-error') }
    if (message.type === 'pair-token' && typeof message.pairToken === 'string' && B64URL_43.test(message.pairToken)) return { type: 'pair-token', requestId: message.requestId, pairToken: message.pairToken }
    if (message.type === 'pair-error') return { type: 'pair-error', requestId: message.requestId, reason: TOKEN_ERRORS[message.reason] || (message.reason === 'busy' ? 'busy' : 'crm-error') }
    return null
  }
  const connectActive = flow => !!flow && CONNECT_ACTIVE.has(flow.step)
  /** Bắt đầu luồng sau cú bấm Kết nối. Đang chạy thì giữ nguyên (bấm hai lần không mở hai luồng). */
  const connectStart = (flow, now, id) => connectActive(flow) ? flow : { id, step: 'zalo-tab', startedAt: now, stepAt: now }
  const enterStep = (flow, step, now, patch = {}) => flow.step === step ? { ...flow, ...patch } : { ...flow, ...patch, step, stepAt: now }
  const failFlow = (flow, error, now) => ({ flow: { ...flow, step: 'error', error, stepAt: now }, actions: [] })
  /**
   * Một nhịp của luồng Kết nối. `facts`: { now, origins, zaloTabs: [{ id, hookReady, uid, complete, docId }], account: { uid, name },
   * paired, pairedUid, ports: [{ origin, canPair }], openOrigins: [origin đang có tab], sending, hiddenKnown }. Trả { flow, actions };
   * hành động do phần nền làm: open-zalo, reload-zalo { tabId }, reload-crm { origin }, open-crm { origin, reload }, request-token { origin }.
   * Mỗi lần bấm Kết nối tải lại tab CRM đúng một lần (chưa có tab thì mở). Tab Zalo cũng vậy, trừ khi chưa ghép mà trang đang chạy tốt: giữ nguyên để không mất tin.
   * Không bao giờ mở tab Zalo thứ hai, không đóng tab, không tải lại khi có lượt gọi ở pha sending (K2, K5).
   */
  const connectStep = (flow, facts) => {
    const f = facts || {}
    const now = f.now
    if (!connectActive(flow)) return { flow, actions: [] }
    const tabs = list(f.zaloTabs)
    if (flow.step === 'hidden') {
      if (f.hiddenKnown) return { flow: { ...flow, step: 'done', stepAt: now }, actions: [] }
      if (now - flow.stepAt <= CONNECT_LIMITS.hiddenWaitMs) return { flow, actions: [] }
      if (!flow.hiddenReloaded && tabs.length === 1 && !f.sending) return { flow: { ...flow, hiddenReloaded: true, stepAt: now }, actions: [{ type: 'reload-zalo', tabId: tabs[0].id, why: 'hidden' }] }
      if (flow.hiddenReloaded || tabs.length !== 1) return { flow: { ...flow, step: 'done', stepAt: now, note: tabs.length > 1 ? 'many-zalo-tabs' : 'hidden-slow' }, actions: [] }
      return { flow, actions: [] }
    }
    if (flow.step === 'confirm-new') return { flow, actions: [] }
    if (flow.step === 'pairing') return now - flow.stepAt > CONNECT_LIMITS.crmCallMs * 2 ? failFlow(flow, 'crm-timeout-call', now) : { flow, actions: [] }
    // 1. Tab Zalo: đúng một tab, hook đã gắn.
    if (tabs.length > 1) return failFlow(flow, 'many-zalo-tabs', now)
    if (!tabs.length) {
      if (!flow.openedZalo) return { flow: { ...enterStep(flow, 'zalo-tab', now), openedZalo: true, stepAt: now }, actions: [{ type: 'open-zalo' }] }
      const next = enterStep(flow, 'zalo-tab', now)
      return now - next.stepAt > CONNECT_LIMITS.zaloLoginMs ? failFlow(next, 'zalo-timeout', now) : { flow: next, actions: [] }
    }
    const tab = tabs[0]
    // Chưa ghép mà trang đang chạy tốt thì không tải lại: trang đang giữ các tin tải từ trước, ghép xong sẽ phát lại cho CRM; tải lại là mất.
    // Tiện ích chạy mà chưa thấy tài khoản thì vẫn tải lại: trang chỉ báo tài khoản lúc nạp, hụt lần đó thì chờ mãi không có.
    // Giữ tab thì nhớ luôn trong luồng: ghép xong giữa chừng, hay tài khoản rỗng trong chốc lát, cũng không quay lại tải.
    const live = tab.hookReady && (!!flow.keptTab || (!!tab.uid && !f.paired))
    if (live && !flow.keptTab) flow = { ...flow, keptTab: true }
    if (!flow.openedZalo && !flow.reloadedTab && !live) {
      // Tab có sẵn: tải lại đúng tab đó một lần, trừ lúc có lượt gọi ở pha sending. Tab do luồng vừa mở thì không cần.
      const next = enterStep(flow, 'zalo-tab', now)
      if (f.sending) return { flow: { ...next, wait: 'sending' }, actions: [] }
      // Tab đang tải dở thì đợi nó xong; đợi mãi không xong (trang kẹt) thì vẫn tải lại.
      if (!tab.hookReady && !tab.complete && now - next.stepAt <= CONNECT_LIMITS.reloadWaitMs) return { flow: { ...next, wait: '' }, actions: [] }
      return { flow: { ...next, reloadedTab: true, reloadedDoc: tab.docId || '', wait: '', stepAt: now }, actions: [{ type: 'reload-zalo', tabId: tab.id }] }
    }
    // Vừa ra lệnh tải lại: trang cũ có thể còn trả lời trong chốc lát, chưa tin nó. Quá hạn mà vẫn là trang cũ thì dùng luôn.
    const oldPage = !!flow.reloadedTab && flow.step === 'zalo-tab' && now - flow.stepAt <= CONNECT_LIMITS.reloadWaitMs && (!tab.docId || tab.docId === flow.reloadedDoc)
    if (!tab.hookReady || oldPage) {
      const next = enterStep(flow, 'zalo-tab', now)
      return now - next.stepAt > CONNECT_LIMITS.zaloLoginMs ? failFlow(next, 'zalo-not-ready', now) : { flow: next, actions: [] }
    }
    // 2. Tài khoản Zalo đã đăng nhập (người dùng quét QR nếu cần).
    const account = f.account
    if (!tab.uid || !account?.uid || account.uid !== tab.uid) {
      const next = enterStep(flow, 'zalo-account', now, { wait: '' })
      return now - next.stepAt > CONNECT_LIMITS.zaloLoginMs ? failFlow(next, 'zalo-login-timeout', now) : { flow: next, actions: [] }
    }
    const zaloName = portZaloName(account.name)
    if (f.paired) return f.pairedUid === account.uid ? { flow: enterStep(flow, 'hidden', now, { zaloName }), actions: [] } : failFlow(flow, 'wrong-account', now)
    // 3. CRM: origin lấy từ cổng đã kiểm, không từ dữ liệu trong tin.
    const known = list(f.origins).map(item => item.origin)
    const ports = list(f.ports).filter(port => known.includes(port.origin))
    let crmOrigin = flow.crmOrigin
    if (!crmOrigin) {
      const seen = [...new Set(ports.map(port => port.origin))]
      if (seen.length > 1) return { flow: enterStep(flow, 'choose-crm', now, { zaloName, choices: seen }), actions: [] }
      // Chưa trang nào nối (mở từ trước khi cài tiện ích): chỉ một CRM đang có tab thì chính là nó, còn lại thì hỏi.
      const opened = known.filter(origin => list(f.openOrigins).includes(origin))
      if (!seen.length && known.length > 1 && opened.length !== 1) return { flow: enterStep(flow, 'choose-crm', now, { zaloName, choices: known }), actions: [] }
      crmOrigin = seen[0] || (opened.length === 1 ? opened[0] : known[0])
      if (!crmOrigin) return failFlow(flow, 'no-crm', now)
    }
    let next = enterStep(flow, 'crm', now, { zaloName, crmOrigin, choices: undefined })
    const port = ports.find(item => item.origin === crmOrigin)
    if (!next.reloadedCrm) {
      // Trang đang nối thì tải lại tại chỗ, không chen lên trước mặt người dùng; chưa nối thì tải lại (hoặc mở) và đưa ra trước để đăng nhập.
      next = { ...next, reloadedCrm: true, openedCrm: !port, stepAt: now }
      return { flow: next, actions: [port ? { type: 'reload-crm', origin: crmOrigin } : { type: 'open-crm', origin: crmOrigin, reload: true }] }
    }
    if (!port) {
      // Tải lại xong mà trang không nối lại (có thể phải đăng nhập lại CRM): đưa tab ra trước.
      if (!next.openedCrm && now - next.stepAt > CONNECT_LIMITS.crmReloadMs) return { flow: { ...next, openedCrm: true, stepAt: now }, actions: [{ type: 'open-crm', origin: crmOrigin, reload: false }] }
      return now - next.stepAt > CONNECT_LIMITS.crmLoginMs ? failFlow(next, 'crm-timeout', now) : { flow: next, actions: [] }
    }
    if (!port.canPair) {
      // Trang vừa nối có thể chưa đọc xong quyền: đợi vài giây trước khi báo thiếu quyền.
      next = { ...next, noPermissionAt: next.noPermissionAt ?? now }
      return now - next.noPermissionAt > CONNECT_LIMITS.permissionWaitMs ? failFlow(next, 'no-permission', now) : { flow: next, actions: [] }
    }
    // 4. Ghép: phần nền gửi pair-request qua cổng, đổi token lấy mã thiết bị.
    return { flow: { ...next, step: 'pairing', stepAt: now, noPermissionAt: undefined }, actions: [{ type: 'request-token', origin: crmOrigin }] }
  }
  /** Kết quả bên ngoài (người dùng, cổng, CRM) đổi luồng thế nào. Sự kiện không hợp với bước hiện tại thì bỏ. */
  const connectEvent = (flow, event, now) => {
    if (!connectActive(flow) || !event) return flow
    switch (event.type) {
      case 'cancel': return { ...flow, step: 'cancelled', stepAt: now }
      case 'choose':
        return flow.step === 'choose-crm' && list(flow.choices).includes(event.origin)
          ? { ...flow, step: 'crm', stepAt: now, crmOrigin: event.origin, choices: undefined } : flow
      case 'confirm-new': return flow.step === 'confirm-new' ? { ...flow, step: 'crm', stepAt: now, confirmNew: true } : flow
      case 'token-error':
        if (flow.step !== 'pairing') return flow
        return event.reason === 'busy' ? { ...flow, step: 'crm', stepAt: now } : { ...flow, step: 'error', stepAt: now, error: TOKEN_ERRORS[event.reason] || 'crm-error' }
      case 'pair-result': {
        if (flow.step !== 'pairing') return flow
        const status = event.status
        if (status >= 200 && status < 300) return { ...flow, step: 'hidden', stepAt: now }
        if (status === 409 && event.errorCode === 'can-xac-nhan-tai-khoan-moi' && !flow.confirmNew) return { ...flow, step: 'confirm-new', stepAt: now }
        // 409 dang-xoa-lich-su: CRM đang xoá lịch sử chat của tài khoản này; không tự thử lại, không đụng trạng thái đã lưu.
        if (status === 409 && event.errorCode === 'dang-xoa-lich-su') return { ...flow, step: 'error', stepAt: now, error: 'purge-in-progress' }
        const error = status === 403 ? (event.errorCode === 'kenh-da-ngat-can-admin' ? 'channel-disabled' : 'no-permission')
          : status === 401 ? 'pair-invalid' : status === 429 ? 'rate-limited' : status === 404 ? 'pair-disabled' : status === 0 ? 'network' : 'pair-failed'
        return { ...flow, step: 'error', stepAt: now, error }
      }
      case 'fail': return { ...flow, step: 'error', stepAt: now, error: String(event.error || 'unexpected') }
      default: return flow
    }
  }

  const PANEL_ATTRS = new Set(`id class href title role name value src alt aria-label aria-labelledby aria-controls aria-describedby aria-selected aria-current data-id data-uid data-key data-index data-testid data-value data-conv-id data-convid data-thread-id data-threadid data-user-id data-userid data-group-id data-groupid data-item-id anim-data-id`.split(' '))
  const PANEL_PATH_WORDS = new Set(`api message messages msg chat chats conversation conversations conv group groups label labels friend friends profile get list sync history recent getmsg getlist info user users setting settings file photo sticker reaction poll board note notes pin ws socket upload download media thread threads`.split(' '))
  for (const name of 'label labels labelData text color emoji conversations offset version'.split(' ')) FIELD_NAMES.add(name)
  const panelPathShape = url => {
    if (typeof url !== 'string') return null
    try {
      const path = new URL(url, 'https://example.invalid').pathname.split('/').filter(Boolean).map(part => PANEL_PATH_WORDS.has(part.toLowerCase()) ? part.toLowerCase() : /^\d+$/.test(part) ? '#' : '*').join('/')
      return path.length + 1 <= 80 ? '/' + path : null
    } catch { return null }
  }
  const validPanelPath = path => typeof path === 'string' && path.length <= 80 && /^\/(?:[^/]+(?:\/[^/]+)*)?$/.test(path) && path.slice(1).split('/').every(x => x === '#' || x === '*' || PANEL_PATH_WORDS.has(x))
  const createPanelProbe = () => ({ moChat: { mo: 0, an: 0, chuaBietAn: 0, khongPhaiHang: 0, chuaXacMinh: 0, giu: 0, doiTen: 0, khongThayTen: 0 }, soLanBam: 0, soLanBamKhopChat: 0, bamChuaBietAn: 0, bamBiHuy: 0, bamBiThay: 0, bamMoHo: 0, thuocTinhLa: 0, thuocTinhKhop: [], thuocTinhChon: [], treUrl: { truoc300: 0, truoc1500: 0 }, treUrlCoChat: { truoc300: 0, truoc1500: 0 }, treTieuDe: { truoc300: 0, truoc1500: 0 }, treChon: { truoc300: 0, truoc1500: 0 }, treTin: { truoc300: 0, truoc1500: 0 }, duongDanSauBam: [], doiUrlKhongBam: 0, doiTieuDeKhongBam: 0, nhan: { soKhoNhan: 0, jsonNhan: 0, coTextChuoi: false, textCoVeMaHoa: false, coDanhSachChat: false, truongNhan: [], duongDanNhan: [] } })
  const panelCount = (rows, row, limit) => { const found = rows.find(r => Object.keys(row).every(k => r[k] === row[k])); if (found) found.n++; else if (rows.length < limit) rows.push({ ...row, n: 1 }) }
  const notePanelClick = (p, sample) => {
    p.soLanBamKhopChat++
    for (const a of sample.attrs || []) { if (!PANEL_ATTRS.has(a.name)) p.thuocTinhLa++; else if (Number.isInteger(a.depth) && a.depth >= 0 && a.depth <= 8) panelCount(p.thuocTinhKhop, { ten: a.name, doSau: a.depth }, 30) }
    for (const name of sample.selectedAttrs || []) { if (!PANEL_ATTRS.has(name)) p.thuocTinhLa++; else panelCount(p.thuocTinhChon, { ten: name }, 30) }
    for (const [key, dest] of Object.entries({ url: 'treUrl', urlHasChat: 'treUrlCoChat', title: 'treTieuDe', selected: 'treChon', messages: 'treTin' })) { const v = sample.signals?.[key]; if (v === 'truoc300' || v === 'truoc1500') p[dest][v]++ }
    for (const path of sample.paths || []) if (validPanelPath(path)) { panelCount(p.duongDanSauBam, { mau: path }, 20); if (path.split('/').some(x => x === 'label' || x === 'labels')) panelCount(p.nhan.duongDanNhan, { mau: path }, 20) }
  }
  const notePanelLabels = (p, value) => {
    const rows = Array.isArray(value?.labelData) ? value.labelData : Array.isArray(value) && value.some(x => x && typeof x === 'object' && 'id' in x && 'text' in x && 'conversations' in x) ? value : null
    if (!rows) return
    p.nhan.jsonNhan++
    for (const row of rows) if (row && typeof row === 'object') { if (typeof row.text === 'string' && row.text.length) p.nhan.coTextChuoi = true; if (typeof row.text === 'string' && /^[A-Za-z0-9+/=]{24,}$/.test(row.text)) p.nhan.textCoVeMaHoa = true; if (Array.isArray(row.conversations)) p.nhan.coDanhSachChat = true }
    if (rows[0] && typeof rows[0] === 'object') for (const key of Object.keys(rows[0])) if (FIELD_NAMES.has(key) && !p.nhan.truongNhan.includes(key) && p.nhan.truongNhan.length < 40) p.nhan.truongNhan.push(key)
  }
  const cleanPanelProbe = input => {
    const value = createPanelProbe(); let dropped = 0
    const num = n => Number.isSafeInteger(n) && n >= 0
    const rows = (src, dest, valid, cap) => { if (!Array.isArray(src)) return; for (const row of src) { if (!valid(row)) { dropped++; continue } if (dest.length < cap) dest.push(row) } }
    for (const key of Object.keys(value)) if (typeof value[key] === 'number' && num(input?.[key])) value[key] = input[key]
    for (const key of Object.keys(value.moChat)) if (num(input?.moChat?.[key])) value.moChat[key] = input.moChat[key]
    for (const key of ['treUrl', 'treUrlCoChat', 'treTieuDe', 'treChon', 'treTin']) for (const t of ['truoc300', 'truoc1500']) if (num(input?.[key]?.[t])) value[key][t] = input[key][t]
    rows(input?.thuocTinhKhop, value.thuocTinhKhop, r => r && PANEL_ATTRS.has(r.ten) && Number.isInteger(r.doSau) && r.doSau >= 0 && r.doSau <= 8 && num(r.n), 30)
    rows(input?.thuocTinhChon, value.thuocTinhChon, r => r && PANEL_ATTRS.has(r.ten) && num(r.n), 30)
    const paths = (src, dst) => rows(src, dst, r => r && validPanelPath(r.mau) && num(r.n), 20)
    paths(input?.duongDanSauBam, value.duongDanSauBam)
    for (const k of ['soKhoNhan', 'jsonNhan']) if (num(input?.nhan?.[k])) value.nhan[k] = input.nhan[k]
    for (const k of ['coTextChuoi', 'textCoVeMaHoa', 'coDanhSachChat']) if (typeof input?.nhan?.[k] === 'boolean') value.nhan[k] = input.nhan[k]
    rows(input?.nhan?.truongNhan, value.nhan.truongNhan, r => FIELD_NAMES.has(r), 40)
    paths(input?.nhan?.duongDanNhan, value.nhan.duongDanNhan)
    value.thuocTinhKhop = value.thuocTinhKhop.map(({ten, doSau, n}) => ({ten, doSau, n})); value.thuocTinhChon = value.thuocTinhChon.map(({ten, n}) => ({ten, n})); for (const table of [value.duongDanSauBam, value.nhan.duongDanNhan]) for (let i = 0; i < table.length; i++) table[i] = { mau: table[i].mau, n: table[i].n }
    return { value, dropped }
  }
/** `fallback` (bản độc lập): dùng thay tên khách khi tên trống hoặc chỉ là một dãy số. */
function expandQuickReply(content, { customerName, employeeName, channelName, fallback } = {}) {
  const values = new Map([
    ['ten_khach', fallback && /^[\d\s+]*$/.test(customerName ?? '') ? fallback : customerName],
    ['ten_nhan_vien', employeeName],
    ['ten_trang', channelName],
  ])
  return content.replace(/\{([^{}]+)\}/g, (token, name) => values.has(name) ? (values.get(name) ?? '') : token)
}

const STOP_REASONS = {
  'nguoi-dung': 'Bạn đã tạm dừng', 'may-khac-dang-chay': 'Máy khác của tài khoản này đang lấy lịch sử', 'het-nhom': 'Đã lấy xong mọi nhóm',
  'khong-co-tab': 'Chưa mở tab Zalo nào', 'nhieu-tab': 'Đang mở nhiều hơn một tab Zalo: hãy đóng bớt, chỉ để một tab', 'chua-biet-chat-an': 'Chưa biết danh sách chat ẩn', 'chat-an': 'Nhóm vừa bị ẩn',
  'khac-tai-khoan': 'Tab Zalo không phải tài khoản đã ghép', 'chua-co-hook': 'Tiện ích chưa gắn được vào tab Zalo (hãy tải lại tab Zalo)',
  'khong-co-khoa': 'Trang Zalo chưa cho tiện ích khoá phiên (hãy tải lại tab Zalo)', 'khong-co-dia-chi': 'Không thấy địa chỉ dịch vụ lịch sử của Zalo', 'khong-co-imei': 'Chưa thấy mã thiết bị của trang Zalo (hãy tải lại tab Zalo, đợi vài giây rồi bấm Tiếp tục)',
  'khong-ro-phien-ban': 'Chưa biết phiên bản gọi của trang Zalo', 'het-han': 'Giấy phép hết hạn trước khi gửi', 'da-dung': 'Giấy phép đã dùng', 'sai-lenh': 'Lệnh không hợp lệ', 'khac-ban-chuan-bi': 'Lệnh không khớp bản chuẩn bị',
  'khong-ro-ket-qua': 'Không rõ kết quả lần gọi trước (tiện ích bị tạm dừng hoặc Zalo không trả lời đúng)', 'chua-ban-giao': 'Có máy cũ bị thu hồi khi chưa cập nhật tiện ích',
  'loi-mang': 'Không gọi được Zalo', 'loi-giai-ma': 'Không giải mã được trả lời của Zalo', 'sai-du-lieu': 'Zalo trả dữ liệu không đúng dạng',
  'hai-ban': 'Đang bật cả bản CRM và bản độc lập. Hãy tắt một trong hai tiện ích rồi tải lại tab Zalo',
}
/** Lý do chưa lấy thêm được tin cũ, nói bằng việc cần làm. Mã khác dùng `stopText`. */
const MORE_TEXT = {
  'qua-lau': 'Đợi quá lâu nên đã bỏ lần bấm này. Hãy bấm lại.', 'cho-lau': 'Tiện ích phải đợi hơn 10 phút nữa mới được hỏi Zalo. Hãy bấm lại sau.', 'chua-san-sang': 'Tiện ích chưa chuẩn bị xong dữ liệu. Hãy đợi rồi bấm lại.',
  'het-han-gio': 'Đã đủ số lần hỏi Zalo trong giờ này. Hãy thử lại sau.', 'het-han-ngay': 'Đã đủ số lần hỏi Zalo hôm nay. Hãy thử lại vào ngày mai.',
  'khong-phai-may-chinh': 'Máy khác của tài khoản này đang hỏi Zalo. Hãy thử lại sau vài phút.', 'cho-ban-giao': 'Đang chờ các máy khác cập nhật tiện ích.',
  'dang-dung': 'Tiện ích đang dừng an toàn. Hãy gỡ dừng ở màn chính trước.', 'dung-an-toan': 'Tiện ích đang dừng an toàn. Hãy gỡ dừng ở màn chính trước.',
  'tam-dung': 'CRM đang tạm dừng tài khoản Zalo này. Hãy hỏi Admin.', 'crm-cu': 'CRM cần cập nhật để dùng nút này.', 'loi-crm': 'CRM chưa trả lời. Hãy thử lại sau.', 'chua-ghep': 'Chưa kết nối CRM.',
}
const moreText = reason => MORE_TEXT[reason] || stopText(reason)
/** Như trên, cho nút "Tải thêm chat cũ". */
const OLD_CHATS_TEXT = {
  'khong-co-khoa': 'Zalo Web chưa nối xong máy chủ tin nhắn. Hãy tải lại tab Zalo, đợi vài giây rồi bấm lại.', 'khong-co-dia-chi': 'Zalo Web đang mất kết nối. Hãy tải lại tab Zalo, đợi vài giây rồi bấm lại.',
  'du-chat': 'Tiện ích đang giữ đủ 500 chat nên không nhận thêm được.',
}
const oldChatsText = reason => OLD_CHATS_TEXT[reason] || moreText(reason)
const stopText = reason => {
  if (reason === 'crm-chua-tra-ds') return 'Chưa lấy được danh sách chat từ CRM. Tiện ích tự thử lại mỗi phút.'
  if (reason === 'ds-crm-khac') return 'Danh sách chat trên CRM có chat chưa có ở máy này. Bấm Bỏ qua, dùng luôn để dùng tiếp.'
  const code = String(reason || '')
  const loi = /^loi-zalo-(-?\d+)$/.exec(code)
  const tru = code.startsWith('di-tru-')
  return `${loi ? `Zalo báo lỗi ${loi[1]}` : tru ? 'Máy này từng gặp lỗi khi chạy bản 1.3' : STOP_REASONS[code] || 'Lỗi khác'} (${code})`
}
const NAME_REASON_TEXT = {
  'khong-co-khoa': 'Trang Zalo chưa cho tiện ích khoá phiên (hãy tải lại tab Zalo)', 'khong-co-dia-chi': 'Không thấy địa chỉ dịch vụ nhóm của Zalo',
  'khong-ro-phien-ban': 'Chưa biết phiên bản gọi của trang Zalo', 'loi-mang': 'Không gọi được Zalo', 'loi-giai-ma': 'Không giải mã được trả lời của Zalo',
  'sai-du-lieu': 'Zalo trả dữ liệu không đúng dạng', 'dang-chay': 'Trang đang bận', 'khong-ro-ket-qua': 'Tiện ích bị Chrome tạm dừng giữa lúc hỏi, không rõ kết quả', 'khong-co-hook': 'Tiện ích chưa gắn được vào trang Zalo (hãy tải lại tab Zalo)',
}
const matchFeature = (label, query) => normalizeQuickReplySearch(label).includes(normalizeQuickReplySearch(query))
function normalizeQuickReplySearch(text) {
  return text.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd')
}


  const matchChatAttr = (value, known) => {
    const found = new Map()
    for (const token of String(value || '').split(/[^A-Za-z0-9]+/)) for (const [key, chat] of known.get(token) || []) {
      const normalized = chat.isGroup ? chatKey({ ...chat, threadId: canonicalGroupId(chat.threadId) }) : key
      found.set(normalized, chat)
    }
    return found.size === 0 ? { kind: 'none' } : found.size === 1 ? { kind: 'one', chat: found.values().next().value } : { kind: 'many' }
  }
  /** Tên đọc từ hàng chat trên màn hình. Trống, trùng mã chat hoặc là một dãy số dài thì không phải tên: trả ''. */
  const screenName = (value, chat) => {
    const name = clip(String(value ?? '').replace(/\s+/g, ' ').trim(), 200).trim()
    const id = String(chat?.threadId ?? '')
    return !name || name === id || name === `g${id}` || `g${name}` === id || /^g?\d{15,}$/.test(name) ? '' : name
  }
  const chatRowOk = ({ width, siblingKeys }) => width >= 200 && new Set(siblingKeys.filter(key => key != null)).size >= 3
  const panelView = ({ paired, uid, pairedUid, hiddenKnown, hiddenOver, hidden, serverChats, chat, hasToken }) => {
    if (!paired) return { show: 'not-paired' }
    // Tab vừa mở: chưa biết tài khoản hoặc danh sách ẩn thì chưa hiện gì, nhưng chỉ là đang chờ, không phải chat bị chặn.
    // Danh sách ẩn vượt giới hạn (hiddenOver) thì chờ thêm cũng không có: đó là bị chặn.
    if (!uid || (uid === pairedUid && !hiddenKnown)) return uid && hiddenOver ? { show: 'blocked' } : { show: 'blocked', waiting: true }
    if (uid !== pairedUid) return { show: 'blocked' }
    if (!chat) return { show: 'no-chat' }
    if (chat.blocked) return { show: 'blocked' }
    if (isHiddenChat(hidden, chat) || !serverChats.has(chatKey(chat))) return { show: 'blocked' }
    if (!hasToken) return { show: 'need-crm' }
    return { show: chat.isGroup ? 'group' : 'customer' }
  }
  const api = { newerAvatar, validShareState, offKey, activeShare, nextShare, fitPhoto, cleanFriendRows, PEOPLE_MAX, personName, readFriendPeople, validShare, withSenderPhotos, toBase64, PHOTO_MAX, fileBase, validPhoto, validPhotoTtl, photoChunkSize, photoUrl, uploadPhotoParams, readUploadReply, sendPhotoParams, SEND_TASK, SEND_TEXT_MAX, chatBase, sendTextUrl, sendTextParams, readSendReply, classifySend, createPageTurn, sendWakeDecision, chatPhotos, MORE_WAIT_MS, historyEnded, ROUND_PEOPLE, ownRound, roundGroups, settleRound, roundEtaMs, roundView, crmReason, FRIEND_MAX, contactParams, contactUrl, readFriendIds, friendFlags, contactDue, friendStateOf, chatAvatar, avatarKey, avatarHost, rowAvatar, screenName, CLOUD_END, MEMBER_MAX, MEMBER_PAGE, membersAllowed, readMembers, memberProfilesBody, readMemberNames, cleanMembers, profileBase, memberShape, memberShapes, cleanMemberRows, FRIEND_STEP_MS, FRIEND_MIN_MS, FRIEND_MESSAGE_MAX, validPeerUid, isFriendTask, friendNextAt, groupNextAt, paceKey, paceAfter, classifyFriend, friendStepOf, friendPeer, friendDelay, friendBase, friendLookupParams, friendRequestParams, readFriendReply, stopText, moreText, oldChatsText, QUIET_TASKS, OLD_CMD, groupListBase, groupListUrl, readGroupList, encodeOldRequest, olderId, oldPageFacts, oldChatsStep, oldChatsView, oldChatsNext, NAME_REASON_TEXT, matchFeature, expandQuickReply, normalizeQuickReplySearch, matchChatAttr, chatRowOk, panelView, PANEL_ATTRS, PANEL_PATH_WORDS, createPanelProbe, notePanelClick, notePanelLabels, panelPathShape, cleanPanelProbe, chatKeyForms, cleanListReport, isHiddenChat, conversationChats, fillChats, CONVERSATION_MAX, SHAPE_ROWS, FIELD_NAMES, SHAPE_MAX_LEN, shapeOf, createShapeTable, noteShape, shapeRows, cleanShapes, storageName, cleanStores, hiddenWaitSample, RECORD_STORES, RECORD_MAX_SAMPLES, recordKeys, verifiedKeys, storeShapes, validRecordShape, cleanRecordRows, fieldRows, cleanFieldRows, keepRecent, latencySummary, pushRecent, HISTORY_CAP, HISTORY_PAGE, HISTORY_MAX_CALLS, QUEUE_ROOM, QUEUE_HISTORY_MAX, PRE_SEND_REASONS, AFTER_SEND_REASONS, LICH_SU_KEYS, canonicalGroupId, isHiddenGroup, cloudBase, rawStringField, cloudParams, cloudUrl, readCloudPage, preReason, afterReason, validNonce, validTtl, validCursor, preSendReason, classifyFire, detachRunDecision, wakeRunDecision, reserveDecision, SETUP_GROUPS, pickSetupGroups, setupSteps, setupEtaMs, pickHistoryGroup, planHistoryPage, heldRecalls, matchSendResults, pruneRows, reduceHidden, nextTabDoc, legacyEvidence, lichSuReport, historyReason, migrationReason, NAME_BATCH, ASKED_TTL_MS, MAX_ASKED, validGroupId, groupHostOk, groupBase, pickVersion, pickImei, keyBytes, aesEncode, aesDecode, groupNamesBody, readGroupNames, namesFor, nameReason, pickNameIds, pruneAsked, errorCodeOf, PACE, PACE_BUFFER_MS, livePace, vnDay, nextCallAt, recordCall, SOCKET_COMMANDS, toBytes, idText, readShape, AVATAR_HOST, PHONE_STATUSES, validAvatarUrl, classifyOwnPhone, readOwnProfile, profileParts, mergeProfile, profileBody, parseBig, readFrame, decodeBody, normalizeMessage, pickMessage, eventsFromPayload, eventsFromSocket, chatKey, filterSelected, includeChats, utf8Size, makeBatches, shouldDrainQueue, shouldRetryQueue, hiddenTabsKnown, accountChanged, tabEventIsCurrent, handoffRetryDelay, classifyHttp, retryDelay, kindOf, BRIDGE_PROTOCOL, BRIDGE_PORT, CONNECT_LIMITS, isAllowedCrmSender, base64Url, makeVerifier, makeRequestId, challengeOf, portZaloName, portMessage, readPortMessage, connectActive, connectStart, connectStep, connectEvent }
  globalThis.ZaloExtensionCore = api
  if (typeof module !== 'undefined' && module.exports) module.exports = api
})()
