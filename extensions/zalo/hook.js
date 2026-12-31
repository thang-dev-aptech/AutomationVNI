// Chạy trong trang Zalo Web. Chỉ nghe, trừ hai loại lời gọi chủ động khi phần nền yêu cầu và đã có giấy phép của CRM: lịch sử một nhóm (getrecentv2/getoldv2, như getCloudMessage của zca-js) và tên nhóm (getmg-v2). Từ 1.17.0 thêm gửi một tin chữ nhân viên bấm gửi trên CRM (send-text). Mỗi lời gọi đi hai bước prepare rồi fire. Không tự gửi tin, không sửa dữ liệu trang nhận được, không bao giờ phát ra khoá phiên, cookie hay imei.
(() => {
  'use strict'
  try {
    const core = globalThis.ZaloExtensionCore
    delete globalThis.ZaloExtensionCore
    if (!core || globalThis.__crmZaloReadHook) return
    Object.defineProperty(globalThis, '__crmZaloReadHook', { value: true })
    const stringify = JSON.stringify
    // Bản gốc, lưu trước khi trang kịp bọc: lời gọi chủ động dùng fetch gốc và không đi qua lớp đọc JSON.parse bên dưới.
    const nativeFetch = globalThis.fetch
    const nativeParse = JSON.parse
    const quiet = fn => { try { fn() } catch { /* không được làm hỏng trang */ } }
    // Cổng trang của bản độc lập (nhường khi có bản CRM trên cùng trang). Bản CRM không có cổng: mọi thứ đi thẳng.
    const gate = globalThis.ZaloPageGate || { emit: (_event, send) => send(), allow: () => true }
    delete globalThis.ZaloPageGate
    const emit = event => quiet(() => { const detail = stringify(event); gate.emit(event, () => document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail }))) })
    // Tin gần nhất của trang (đồng bộ ban đầu, 17/12/2026): chỉ nằm trong bộ nhớ trang, phát lại khi phần nền ghép xong và đã biết danh sách ẩn
    // (lệnh replay có messages: true, mang thế hệ ghép `gen` và UID). Mỗi thế hệ chỉ phát một lần; đổi tài khoản thì xoá.
    const RECENT_MESSAGES = 1000
    const RECENT_CHARS = 2000000
    let recent = []
    let replayedGen = 0
    const emitMessages = (messages, source, command, ownerUid) => {
      if (!messages.length) return
      quiet(() => { messages.forEach(rememberChat); if (pendingPanel && ownerUid === pendingPanel.owner && ownUid() === pendingPanel.owner && !core.isHiddenChat(new Set(hs.hidden || []), pendingPanel.chat) && messages.some(m => core.chatKey(m) === core.chatKey(pendingPanel.chat))) markPanel('messages') })
      emit({ kind: 'messages', source, messages: addPhotos(messages, ownerUid), ...(command ? { command } : {}), ...(ownerUid ? { ownerUid } : {}) })
      if (ownerUid) quiet(() => { recent = core.keepRecent(recent, { owner: ownerUid, source, ...(command ? { command } : {}), messages }, RECENT_MESSAGES, RECENT_CHARS) })
    }
    // Đưa bạn bè lên CRM: mặc định không. Chỉ phần nền bật (lệnh people-share), đổi tài khoản là tắt. `recent` giữ tin không ảnh;
    // ảnh gắn lúc phát, theo lựa chọn đang có lúc đó.
    let share = null
    const addPhotos = (messages, ownerUid) => {
      if (!share || !ownerUid || ownerUid !== ownUid()) return messages
      return core.withSenderPhotos(messages, {
        share, uid: ownerUid, hidden: hs.hidden && hs.hiddenOwner === ownerUid ? new Set(hs.hidden) : null,
        photoOf: id => photoOwner === ownerUid ? photoBook.get(core.chatKey({ threadId: id, isGroup: false }))?.url : undefined,
      })
    }
    /** Phát lại đúng thứ tự nhận: gộp các mục LIÊN TIẾP cùng (nguồn, lệnh) thành sự kiện tối đa 50 tin. Không gọi announce(). */
    const replayRecent = (gen, uid) => {
      const owner = ownUid()
      if (!owner || typeof gen !== 'number' || !Number.isSafeInteger(gen) || gen <= replayedGen || uid !== owner) return false
      replayedGen = gen
      let group = null
      const flush = () => { if (group?.messages.length) { const { key: _key, ...rest } = group; emit({ kind: 'messages', ...rest, messages: addPhotos(rest.messages, owner), ownerUid: owner, replayed: true, replayGen: gen }) } group = null }
      for (const entry of recent) {
        if (entry.owner !== owner) continue
        const key = `${entry.source}\u0000${entry.command || ''}`
        if (group && group.key !== key) flush()
        if (!group) group = { key, source: entry.source, ...(entry.command ? { command: entry.command } : {}), messages: [] }
        for (const message of entry.messages) {
          if (group.messages.length === 50) { flush(); group = { key, source: entry.source, ...(entry.command ? { command: entry.command } : {}), messages: [] } }
          group.messages.push(message)
        }
      }
      flush()
      return true
    }
    // Công cụ đo (17/12/2026): đếm dạng gói trang đọc được (chỉ tên trường an toàn và số lượng, core.shapeOf). Chỉ trả khi phần nền hỏi báo cáo kỹ thuật.
    const shapes = core.createShapeTable()
    const panel = core.createPanelProbe()
    const openedAt = performance.now()
    const noteShape = (source, value) => quiet(() => { core.noteShape(shapes, source, value, (performance.now() - openedAt) / 1000) })
    /**
     * Tên cơ sở dữ liệu IndexedDB của trang, số dòng mỗi kho, và (1.5.3) dạng bản ghi của bốn kho conversation/message/friend/group trong DB `zdb_#`:
     * tối đa 5 bản ghi mỗi kho, 40 bản ghi cả lượt (getAll có giới hạn, cùng giao dịch readonly); chỉ tên khoá tầng 1 và kiểu, không giữ giá trị.
     * Một hạn chót chung `ctl.deadline`: quá hạn thì đóng kết nối, huỷ giao dịch và bỏ mọi kết quả. Đóng kết nối ngay, nhường khi trang cần nâng phiên bản.
     */
    const storageCensus = async ctl => {
      if (typeof indexedDB === 'undefined' || typeof indexedDB.databases !== 'function') return { khoTrang: [], banGhiKho: [] }
      const late = () => ctl.expired || performance.now() >= ctl.deadline
      const out = []
      const merged = new Map() // (kho, dang) -> { kho, dang, n }: cộng sau khi từng kho vật lý đã ra dòng
      let budget = core.RECORD_MAX_SAMPLES
      let messageFields = [] // tên trường và kiểu của kho message, không có giá trị
      for (const info of (await indexedDB.databases()).slice(0, 20)) {
        if (late()) return { khoTrang: [], banGhiKho: [] }
        const wantRecords = core.storageName(info.name) === 'zdb_#'
        const part = await new Promise(resolve => {
          let request
          let abandoned = false
          try { request = indexedDB.open(info.name) } catch { return resolve(null) }
          request.onupgradeneeded = () => { try { request.transaction.abort() } catch {} } // không bao giờ tạo hay nâng cơ sở dữ liệu của trang
          request.onerror = () => resolve(null)
          request.onblocked = () => { abandoned = true; resolve(null) } // onsuccess đến muộn chỉ đóng kết nối
          request.onsuccess = () => {
            const db = request.result
            db.onversionchange = () => db.close()
            if (abandoned || late()) { db.close(); return resolve(null) }
            const live = { db, tx: null }
            ctl.live.add(live) // bộ xử lý hết hạn huỷ giao dịch và đóng kết nối này ngay
            const settle = value => { ctl.live.delete(live); resolve(value) }
            try {
              const names = [...db.objectStoreNames].slice(0, 40)
              panel.nhan.soKhoNhan += names.filter(name => /label|tag/i.test(name)).length
              if (!names.length) { db.close(); return settle({ rows: [], samples: [] }) }
              const tx = db.transaction(names, 'readonly')
              live.tx = tx
              const rows = names.map(name => ({ name, count: 0 }))
              const samples = [] // { kho, keys, paths }
              rows.forEach((row, i) => {
                const store = tx.objectStore(names[i])
                const q = store.count(); q.onsuccess = () => { row.count = q.result }
                const kho = core.storageName(names[i])
                if (!wantRecords || !core.RECORD_STORES.has(kho) || budget <= 0 || late()) return
                const limit = Math.min(5, budget)
                budget -= limit
                const paths = []
                try {
                  if (typeof store.keyPath === 'string') paths.push(store.keyPath)
                  for (const indexName of [...store.indexNames].slice(0, 20)) { const path = store.index(indexName).keyPath; if (typeof path === 'string') paths.push(path) }
                } catch {}
                const all = store.getAll(null, limit)
                all.onsuccess = () => {
                  if (late()) { try { tx.abort() } catch {} return }
                  const records = (Array.isArray(all.result) ? all.result : []).slice(0, limit)
                  samples.push({ kho, paths, keys: records.map(record => core.recordKeys(record)).filter(Boolean) })
                  if (kho === 'message' && !messageFields.length) messageFields = core.fieldRows(records)
                  budget += limit - records.length // trả lại phần chưa dùng
                }
              })
              tx.oncomplete = () => { db.close(); settle(late() ? null : { rows, samples }) }
              tx.onerror = tx.onabort = () => { db.close(); settle(null) } // kết quả dở dang: không dùng
            } catch { try { db.close() } catch {} settle(null) }
          }
        })
        if (!part) continue
        out.push({ name: core.storageName(info.name), stores: part.rows.map(store => ({ name: core.storageName(store.name), count: store.count })) })
        // Xác minh theo TỪNG kho vật lý (DB + kho): không gộp mẫu hay keyPath/index giữa các DB.
        for (const sample of part.samples) for (const row of core.storeShapes({ samples: sample.keys, verified: core.verifiedKeys(sample.paths) })) {
          const key = `${sample.kho}\u0000${row.dang}`
          const old = merged.get(key)
          if (old) old.n += row.n; else merged.set(key, { kho: sample.kho, dang: row.dang, n: row.n })
        }
      }
      if (late()) return { khoTrang: [], banGhiKho: [] }
      return { khoTrang: core.cleanStores(out), banGhiKho: [...merged.values()].slice(0, 40), truongTin: messageFields }
    }
    const shapeReport = async id => {
      const ctl = { deadline: performance.now() + 3000, expired: false, live: new Set() }
      const expire = () => { ctl.expired = true; for (const { db, tx } of [...ctl.live]) { try { tx?.abort() } catch {} try { db.close() } catch {} } ctl.live.clear() }
      panel.nhan.soKhoNhan = 0
      let found = { khoTrang: [], banGhiKho: [] }
      let timer
      try {
        const got = await Promise.race([storageCensus(ctl), new Promise(resolve => { timer = setTimeout(() => { expire(); resolve(null) }, 3000) })])
        if (got && !ctl.expired) found = got
      } catch { /* mọi lỗi: để rỗng */ }
      clearTimeout(timer)
      emit({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang', bangBen: panel, hinhGoi: core.shapeRows(shapes), khac: shapes.other, khoTrang: found.khoTrang, banGhiKho: found.banGhiKho, truongTin: found.truongTin || [] })
    }

    /**
     * Danh sách hội thoại đã có sẵn trong trình duyệt (1.6.0): chỉ đọc DB tên ĐÚNG `zdb_${uid}`, kho `conversation`, readonly, tối đa CONVERSATION_MAX bản ghi,
     * và từ mỗi bản ghi chỉ lấy hai trường `userId`, `isGroup` (không tên, không ảnh, không trường nào khác). Không tạo/nâng/ghi DB của trang.
     * Một hạn chót chung `ctl.deadline`: quá hạn thì huỷ giao dịch, đóng kết nối và bỏ kết quả. Trả null nếu không có kết quả dùng được.
     */
    const readConversations = async (uid, ctl) => {
      if (typeof indexedDB === 'undefined' || typeof indexedDB.databases !== 'function') return null
      const late = () => ctl.expired || performance.now() >= ctl.deadline
      const name = `zdb_${uid}`
      const listed = await indexedDB.databases() // tìm tên đúng trong cả danh sách, không cắt
      if (late()) return null
      if (!listed.some(info => info?.name === name)) return { matched: false, records: [] }
      return new Promise(resolve => {
        let request
        let abandoned = false
        try { request = indexedDB.open(name) } catch { return resolve(null) }
        request.onupgradeneeded = () => { try { request.transaction.abort() } catch {} } // DB biến mất giữa databases() và open(): không tạo lại
        request.onerror = () => resolve(null)
        request.onblocked = () => { abandoned = true; resolve(null) }
        request.onsuccess = () => {
          const db = request.result
          if (abandoned || late()) { db.close(); return resolve(null) }
          const live = { db, tx: null }
          ctl.live.add(live)
          const settle = value => { ctl.live.delete(live); resolve(value) }
          db.onversionchange = () => { try { db.close() } catch {} settle(null) } // nhường cho trang nâng phiên bản, bỏ kết quả
          try {
            if (![...db.objectStoreNames].includes('conversation')) { db.close(); return settle({ matched: true, records: [] }) }
            const tx = db.transaction(['conversation'], 'readonly')
            live.tx = tx
            let records = []
            const all = tx.objectStore('conversation').getAll(null, core.CONVERSATION_MAX)
            all.onsuccess = () => {
              if (late()) { try { tx.abort() } catch {} return }
              records = (Array.isArray(all.result) ? all.result : []).slice(0, core.CONVERSATION_MAX).map(record => ({ userId: record?.userId, isGroup: record?.isGroup }))
            }
            tx.oncomplete = () => { db.close(); settle(late() ? null : { matched: true, records }) }
            tx.onerror = tx.onabort = () => { try { db.close() } catch {} settle(null) }
          } catch { try { db.close() } catch {} settle(null) }
        }
      })
    }
    // Mỗi thế hệ ghép đọc đúng một lần (đặt lúc bắt đầu đọc); phần nền bỏ lần nhập thì không thử lại trong thế hệ đó.
    let listedGen = 0
    const loadConversations = async uid => {
      const ctl = { deadline: performance.now() + 3000, expired: false, live: new Set() }
      const expire = () => { ctl.expired = true; for (const { db, tx } of [...ctl.live]) { try { tx?.abort() } catch {} try { db.close() } catch {} } ctl.live.clear() }
      let found = null
      let timer
      try { found = await Promise.race([readConversations(uid, ctl), new Promise(resolve => { timer = setTimeout(() => { expire(); resolve(null) }, 3000) })]) } catch { /* mọi lỗi: không phát */ }
      clearTimeout(timer)
      if (!found || ctl.expired || loginUid !== uid) return null // đổi tài khoản giữa lúc đọc và lúc phát: bỏ
      const read = core.conversationChats(found.records)
      read.chats.forEach(rememberChat)
      return { ...read, matched: found.matched === true }
    }
    const emitConversations = async (gen, uid) => {
      if (!uid || loginUid !== uid || gen <= listedGen) return // chỉ UID đăng nhập thật, không dùng hồ sơ
      listedGen = gen
      const read = await loadConversations(uid)
      if (!read) return
      emit({ kind: 'conversations', ownerUid: uid, replayGen: gen, matched: read.matched, read: read.read, bad: read.bad, chats: read.chats })
      if (read.matched && read.chats.length) listReady(uid)
    }
    /** Tab mở lại sau khi đã ghép: đọc danh sách chat chỉ để nhận ra hàng được bấm và tên trên màn hình, không phát danh sách ra ngoài. Danh sách còn trống (Zalo chưa ghi xong) thì nhịp phút sau đọc lại. */
    let listBusy = false
    const learnList = async uid => {
      if (!uid || loginUid !== uid || listKnown === uid || listBusy) return
      listBusy = true
      try { const read = await loadConversations(uid); if (read?.matched && read.chats.length) listReady(uid) } finally { listBusy = false }
    }

    // Mã tài khoản nằm ở thông tin đăng nhập, tên nằm ở hồ sơ: hai gói về riêng, không theo thứ tự cố định.
    let loginUid = ''
    let loginAt = null // performance.now() lúc thấy UID đăng nhập hiện tại (đặt lại khi đổi UID)
    let profile = null
    let selfName = '' // tên trong gói phiên đăng nhập, dùng khi hồ sơ chưa có tên
    let groups = []
    // Ảnh và trạng thái số của chính chủ: chỉ phát khi UID của hồ sơ trùng UID đăng nhập. Không bao giờ giữ hay phát chữ số.
    const early = new Map() // uid -> hồ sơ đọc được trước khi biết UID đăng nhập
    let mine = null // { uid, avatar?: { url, observedAt }, phone?: { status, observedAt } }
    // Danh sách ẩn gắn với UID chủ (core.reduceHidden). Chưa biết chủ thì giữ ở pending, không phát.
    let hs = { uid: '', hidden: null, hiddenOwner: null, pending: null }
    let hiddenGen = 0
    const knownTokens = new Map()
    const knownChats = new Set()
    let listKnown = '' // UID đã đọc xong danh sách chat trong trình duyệt
    let pendingPanel = null
    const rememberChat = chat => {
      if (!chat || typeof chat.threadId !== 'string') return
      const key = core.chatKey(chat)
      if (!knownChats.has(key) && knownChats.size >= 5000) return
      knownChats.add(key)
      const id = chat.isGroup ? core.canonicalGroupId(chat.threadId) : ''
      for (const token of new Set([chat.threadId, ...(id ? [id, `g${id}`] : [])])) {
        if (token.length < 6) continue
        if (!knownTokens.has(token)) knownTokens.set(token, new Map())
        knownTokens.get(token).set(key, { isGroup: !!chat.isGroup, threadId: chat.threadId })
      }
    }
    const matches = value => {
      const result = new Map()
      for (const token of String(value || '').split(/[^A-Za-z0-9]+/)) for (const [key, chat] of knownTokens.get(token) || []) result.set(key, chat)
      return result
    }
    const panelExpired = () => performance.now() - pendingPanel.start > 1500
    const markPanel = (key, now = performance.now()) => { if (!pendingPanel || now - pendingPanel.start > 1500) return false; if (!pendingPanel.signals[key]) pendingPanel.signals[key] = now - pendingPanel.start <= 300 ? 'truoc300' : 'truoc1500'; return true }
    const checkPanel = () => {
      if (!pendingPanel || panelExpired()) return
      const href = globalThis.location?.href || ''
      if (href !== pendingPanel.href) { const now = performance.now(); markPanel('url', now); if (matches(href).has(core.chatKey(pendingPanel.chat))) markPanel('urlHasChat', now) }
      const selected = document.querySelectorAll?.('[aria-selected="true"], [aria-current], [class*="selected"], [class*="active"]') || []
      for (const el of selected) for (const name of el.getAttributeNames()) if (matches(el.getAttribute(name)).has(core.chatKey(pendingPanel.chat))) { const now = performance.now(); if (!markPanel('selected', now)) return; if (!pendingPanel.selectedAttrs.includes(name)) pendingPanel.selectedAttrs.push(name) }
    }
    const rowTitle = row => row.querySelector('.conv-item-title__name .truncate') || row.querySelector('.conv-item-title__name')
    const inComposer = target => !!target?.closest?.('[contenteditable=""],[contenteditable="true"],textarea')
    // Chat đang chọn cho bảng bên. Chỉ giữ khi tên của nó còn hiện ở thanh tên chat, tức ngoài cột danh sách và ngoài vùng cuộn của tin.
    // Không chắc thì bỏ: thà người dùng bấm lại còn hơn ghi chú, thẻ vào nhầm khách. Tên chỉ so trong trang, không phát ra ngoài.
    let openNow = null // { chat, ownerUid, name, list, edge, at, seen, asked, el }
    const TITLE_WAIT_MS = 1500 // Zalo cần một lúc mới vẽ xong thanh tên sau khi bấm hàng
    const plain = value => String(value || '').replace(/\s+/g, ' ').trim()
    // Vùng tin: khung đang cuộn được, kể cả khi có ô nhập bên trong. Chat ngắn chưa có gì để cuộn, hoặc khung lớn giấu phần tràn, cũng là vùng tin,
    // trừ khi nó chứa cả ô soạn: đó là vỏ ngoài của khung hội thoại.
    const inMessages = el => {
      const scrolls = /auto|scroll|overlay/.test(getComputedStyle(el).overflowY), over = el.scrollHeight > el.clientHeight + 1
      if (scrolls && over) return true
      return (scrolls || (over && el.clientHeight > 150)) && !el.querySelector('[contenteditable=""],[contenteditable="true"],textarea')
    }
    const isTitle = (el, name, edge) => {
      if (!el?.isConnected || plain(el.textContent) !== name) return false
      const box = el.getBoundingClientRect()
      if (!(box.width > 0 && box.height > 0 && box.left >= edge - 1 && box.top >= 0 && box.top < 120)) return false
      for (let up = el.parentElement; up && up !== document.body; up = up.parentElement) if (inMessages(up)) return false
      return true
    }
    // Mép phải cột danh sách. Zalo gỡ hoặc giấu danh sách lúc tìm kiếm thì dùng mép đo lần gần nhất.
    const listEdge = () => {
      if (openNow.list.isConnected) openNow.edge = openNow.list.getBoundingClientRect().right || openNow.edge
      return openNow.edge
    }
    const titleShown = () => {
      const { name, el } = openNow, edge = listEdge()
      if (!name || !(edge > 0)) return false
      if (isTitle(el, name, edge)) return true
      const walker = document.createTreeWalker(document.body, 4) // 4 = chỉ nút chữ
      for (let node = walker.nextNode(), n = 0; node && n < 20000; node = walker.nextNode(), n++) {
        const text = plain(node.data)
        if (!text || !name.startsWith(text) || /^(SCRIPT|STYLE)$/.test(node.parentElement?.tagName)) continue
        for (let up = node.parentElement, i = 0; up && i < 3; up = up.parentElement, i++) if (isTitle(up, name, edge)) { openNow.el = up; return true }
      }
      return false
    }
    // Danh sách ẩn hoặc tài khoản đổi trong lúc giữ chat: báo chặn như lúc bấm hàng.
    const openAllowed = () => openNow.ownerUid === ownUid() && !!hs.hidden && hs.hiddenOwner === openNow.ownerUid && !core.isHiddenChat(new Set(hs.hidden), openNow.chat)
    // Người dùng vừa thao tác ngoài hàng chat: còn đúng chat thì giữ, không thì bỏ.
    const settleOpenChat = () => {
      if (!openNow) return clearOpenChat()
      if (!openAllowed()) return clearOpenChat(true)
      openNow.asked = true
      if (titleShown()) { openNow.seen = true; panel.moChat.giu++; return }
      if (!openNow.seen && performance.now() - openNow.at < TITLE_WAIT_MS) return // watchOpenChat quyết định khi hết hạn chờ
      panel.moChat.khongThayTen++; clearOpenChat()
    }
    // Zalo có thể đổi chat mà không qua hàng nào (thông báo, nút nhắn tin trong hồ sơ). Đã từng thấy tên thì mất tên là bỏ.
    const watchOpenChat = () => quiet(() => {
      if (!openNow) return
      if (!openAllowed()) return clearOpenChat(true)
      if (!openNow.seen && !openNow.asked && performance.now() - openNow.at > 10000) return // không tìm ra tên: thôi quét, đợi thao tác kế tiếp
      if (titleShown()) { openNow.seen = true; return }
      if (performance.now() - openNow.at < TITLE_WAIT_MS || !(openNow.seen || openNow.asked)) return
      panel.moChat[openNow.seen ? 'doiTen' : 'khongThayTen']++; clearOpenChat()
    })
    quiet(() => setInterval(watchOpenChat, 1000))
    const clearOpenChat = (blocked = false) => { openNow = null; emit({ kind: 'open-chat', ownerUid: ownUid(), chat: null, ...(blocked ? { blocked: true } : {}) }) }
    // Trang vừa tải cần vài giây mới biết danh sách ẩn và danh sách chat. Lần bấm rơi vào lúc đó được giữ (tối đa 60 giây) và xét lại một lần khi đã biết;
    // mọi thao tác sau đó của người dùng đều bỏ nó, để không bao giờ mở nhầm chat.
    let waitingClick = null // { target, row, attr, href, at }
    const panelReady = () => !!hs.hidden && !!ownUid() && hs.hiddenOwner === ownUid() && listKnown === ownUid()
    const retryClick = () => quiet(() => {
      if (!waitingClick || !panelReady()) return
      const { target, row, attr, href, at } = waitingClick
      waitingClick = null
      if (performance.now() - at > 60000 || target.isConnected === false || row.getAttribute('anim-data-id') !== attr || (globalThis.location?.href || '') !== href) return clearOpenChat() // không chắc còn đúng chat: bỏ trống để người dùng bấm lại, không báo là bị chặn
      openFrom(target)
    })
    const openFrom = (target, x) => {
      let found = { kind: 'none' }; let row = null; let depth = 0
      for (let el = target; el && depth <= 8; el = el.parentElement, depth++) {
        found = core.matchChatAttr(el.getAttribute?.('anim-data-id'), knownTokens)
        if (found.kind !== 'none') { row = el; break }
      }
      if (found.kind !== 'one') {
        if (found.kind === 'none' && inComposer(target)) return
        // Bên phải cột danh sách là khung hội thoại. Bấm trong cột mà không ra chat nào thì có thể vừa mở chat khác, kể cả trùng tên: bỏ.
        if (found.kind === 'none' && openNow && listEdge() > 0 && x > listEdge()) return settleOpenChat()
        panel.moChat.chuaXacMinh++; clearOpenChat(); return
      }
      let valid = false; let parent = row.parentElement
      for (let i = 0; parent && i < 3; i++, parent = parent.parentElement) {
        const siblingKeys = Array.from(parent.children || []).slice(0, 60).map(child => {
          const element = child.getAttribute?.('anim-data-id') != null ? child : child.querySelector?.('[anim-data-id]')
          const match = core.matchChatAttr(element?.getAttribute?.('anim-data-id'), knownTokens)
          return match.kind === 'one' ? core.chatKey({ ...match.chat, threadId: match.chat.isGroup ? core.canonicalGroupId(match.chat.threadId) : match.chat.threadId }) : null
        })
        if (core.chatRowOk({ width: row.getBoundingClientRect?.().width || 0, siblingKeys })) { valid = true; break }
      }
      if (!valid) { panel.moChat.khongPhaiHang++; clearOpenChat(); return }
      const chat = found.chat; const ownerUid = ownUid()
      if (!hs.hidden || hs.hiddenOwner !== ownerUid) { panel.moChat.chuaBietAn++; clearOpenChat(true); return }
      if (core.isHiddenChat(new Set(hs.hidden), chat)) { panel.moChat.an++; clearOpenChat(true); return }
      panel.moChat.mo++
      openNow = { chat, ownerUid, name: plain(rowTitle(row)?.textContent), list: parent, edge: parent.getBoundingClientRect?.().right || 0, at: performance.now(), seen: false, asked: false, el: null }
      for (const wait of [100, 400, 1000]) setTimeout(watchOpenChat, wait) // thấy tên càng sớm thì càng sớm nhận ra lúc nó đổi
      emit({ kind: 'open-chat', ownerUid, chat: { threadId: chat.isGroup ? core.canonicalGroupId(chat.threadId) : chat.threadId, isGroup: chat.isGroup } })
    }
    quiet(() => document.addEventListener('click', event => quiet(() => {
      if (!event.isTrusted) return
      const target = event.target
      let row = target
      for (let depth = 0; row && depth <= 8 && row.getAttribute?.('anim-data-id') == null; depth++) row = row.parentElement
      const attr = row?.getAttribute?.('anim-data-id')
      if (attr != null || !inComposer(target)) waitingClick = attr != null && !panelReady() ? { target, row, attr, href: globalThis.location?.href || '', at: performance.now() } : null
      openFrom(target, event.clientX)
    }), { capture: true, passive: true }))
    // ── Tên chat đọc từ danh sách đang hiện trên màn hình: không gọi Zalo, không đọc chat ẩn ──
    const sentNames = new Map()
    let namesAt = -Infinity
    // Ảnh có sẵn trong dữ liệu trang đã nhận, cho các chat chưa hiện trên màn hình. Chỉ nằm trong trang; lúc phát mới lọc chat ẩn và chat lạ.
    let photoBook = new Map(), photoHosts = new Set(), photoOwner = ''
    const notePhotos = value => {
      const owner = ownUid()
      if (photoOwner !== owner) { photoBook = new Map(); photoHosts = new Set(); photoOwner = owner }
      if (!owner) return
      for (const { threadId, isGroup, url } of core.chatPhotos(value)) {
        const key = core.chatKey({ threadId, isGroup }), photo = core.rowAvatar([url], isGroup)
        for (const host of photo.bo) if (photoHosts.size < 8) photoHosts.add(host)
        if (photo.url && (photoBook.has(key) || photoBook.size < core.FRIEND_MAX)) photoBook.set(key, { threadId, isGroup, url: photo.url })
      }
    }
    const scanNames = (all = false) => quiet(() => {
      const ownerUid = ownUid()
      if (!ownerUid || !hs.hidden || hs.hiddenOwner !== ownerUid || !knownTokens.size) return
      const now = performance.now()
      const again = all || now - namesAt >= 60000
      if (again) { sentNames.clear(); namesAt = now } // gửi lại định kỳ: phần nền bỏ tên tới lúc nó chưa sẵn sàng
      const hidden = new Set(hs.hidden)
      const names = [], droppedHosts = new Set()
      for (const row of Array.from(document.querySelectorAll('[anim-data-id]')).slice(0, 300)) {
        const found = core.matchChatAttr(row.getAttribute('anim-data-id'), knownTokens)
        if (found.kind !== 'one' || core.isHiddenChat(hidden, found.chat)) continue
        const { isGroup } = found.chat
        const threadId = isGroup ? core.canonicalGroupId(found.chat.threadId) || found.chat.threadId : found.chat.threadId
        const name = core.screenName(rowTitle(row)?.textContent, { threadId, isGroup })
        const key = core.chatKey({ threadId, isGroup })
        // Ảnh đang hiện trong chính dòng đó: thẻ img hoặc ảnh nền. Không gọi thêm Zalo.
        const photo = core.rowAvatar(Array.from(row.querySelectorAll('img, [style*="background"]')).slice(0, 12)
          .map(el => el.tagName === 'IMG' ? el.src : /url\(["']?([^"')]+)/.exec(el.style.backgroundImage)?.[1]).filter(Boolean), isGroup)
        const sent = `${name}\n${core.avatarKey(photo.url)}`
        if (photo.url && photoOwner === ownerUid) { photoBook.set(key, { threadId, isGroup, url: photo.url }); sentNames.set(`anh ${key}`, core.avatarKey(photo.url)) } // ảnh đang hiện là ảnh mới nhất
        if ((!name && !photo.url) || sentNames.get(key) === sent) continue
        sentNames.set(key, sent)
        for (const host of photo.bo) droppedHosts.add(host)
        names.push({ threadId, isGroup, name, ...(photo.url ? { avatar: photo.url } : {}) })
      }
      for (const [key, { threadId, isGroup, url }] of photoOwner === ownerUid ? photoBook : []) {
        const chat = [...knownTokens.get(threadId)?.values() || []].find(row => row.isGroup === isGroup)
        if (!chat || core.isHiddenChat(hidden, chat) || core.isHiddenChat(hidden, { threadId, isGroup }) || sentNames.get(`anh ${key}`) === core.avatarKey(url)) continue
        sentNames.set(`anh ${key}`, core.avatarKey(url))
        names.push({ threadId, isGroup, name: '', avatar: url })
      }
      if (again) for (const host of photoHosts) droppedHosts.add(host)
      for (let at = 0; at < Math.max(names.length, droppedHosts.size ? 1 : 0); at += 300) emit({ kind: 'names', ownerUid, names: names.slice(at, at + 300), anhBo: at ? [] : [...droppedHosts].slice(0, 8) })
    })
    quiet(() => setInterval(() => scanNames(), 5000))
    const listReady = uid => { if (loginUid !== uid) return; listKnown = uid; scanNames(true); retryClick() }
    quiet(() => document.addEventListener('keydown', event => quiet(() => { if (!event.isTrusted || inComposer(event.target)) return; waitingClick = null; if (event.target?.closest?.('input')) clearOpenChat(); else settleOpenChat() }), { capture: true, passive: true }))
    quiet(() => document.addEventListener('visibilitychange', () => quiet(() => { if (document.visibilityState === 'visible') { waitingClick = null; settleOpenChat() } }), { capture: true, passive: true }))
    quiet(() => document.addEventListener('click', event => quiet(() => {
      if (!event.isTrusted) return
      panel.soLanBam++
      if (pendingPanel) { clearTimeout(pendingPanel.t300); clearTimeout(pendingPanel.t1400); clearTimeout(pendingPanel.t1500); pendingPanel = null; panel.bamBiThay++ }
      if (!hs.hidden || hs.hiddenOwner !== ownUid()) { panel.bamChuaBietAn++; return }
      const attrs = []; let nearest = null; let depth = 0
      for (let el = event.target; el && depth <= 8; el = el.parentElement, depth++) for (const name of el.getAttributeNames?.() || []) {
        const found = matches(el.getAttribute(name)); if (!found.size) continue
        if (!nearest) nearest = { depth, found: new Map() }
        if (nearest.depth === depth) for (const [key, chat] of found) nearest.found.set(key, chat)
        attrs.push({ name, depth, found })
      }
      if (!nearest) return
      if (nearest.found.size !== 1) { panel.bamMoHo++; return }
      const [key, chat] = nearest.found.entries().next().value
      if (core.isHiddenChat(new Set(hs.hidden), chat)) return
      const sample = { owner: ownUid(), gen: hiddenGen, chat, start: performance.now(), href: globalThis.location?.href || '', attrs: attrs.filter(a => a.found.has(key)).map(({ name, depth }) => ({ name, depth })), selectedAttrs: [], signals: {}, paths: [] }
      pendingPanel = sample
      sample.t300 = setTimeout(() => quiet(checkPanel), 300)
      sample.t1400 = setTimeout(() => quiet(checkPanel), 1400)
      sample.t1500 = setTimeout(() => quiet(() => {
        checkPanel(); pendingPanel = null
        if (ownUid() !== sample.owner || hiddenGen !== sample.gen || core.isHiddenChat(new Set(hs.hidden || []), chat)) { panel.bamBiHuy++; return }
        sample.paths = performance.getEntriesByType('resource').filter(e => e.startTime >= sample.start && e.startTime <= sample.start + 1500).map(e => core.panelPathShape(e.name)).filter(Boolean)
        core.notePanelClick(panel, sample)
      }), 1500)
    }), { capture: true, passive: true }))
    const observeTitle = () => quiet(() => { const title = document.querySelector('title'); if (title) new MutationObserver(() => { if (pendingPanel) markPanel('title'); else panel.doiTieuDeKhongBam++ }).observe(title, { childList: true, subtree: true, characterData: true }) })
    if (document.querySelector('title')) observeTitle()
    else document.addEventListener('DOMContentLoaded', observeTitle, { once: true })
    quiet(() => { for (const type of ['popstate', 'hashchange']) globalThis.addEventListener(type, () => { if (pendingPanel) checkPanel(); else panel.doiUrlKhongBam++ }) })
    const account = () => {
      const uid = loginUid || profile?.uid || ''
      return uid ? { kind: 'account', uid, name: (profile?.uid === uid ? profile.name : '') || (loginUid ? selfName : ''), fromLogin: !!loginUid } : null
    }
    const emitAccount = () => { const value = account(); if (value) emit(value) }
    const ownUid = () => loginUid || profile?.uid || ''
    const emitProfile = () => {
      if (!mine || !loginUid || mine.uid !== loginUid || !(mine.avatar || mine.phone)) return
      emit({ kind: 'profile', ownerUid: loginUid, ...(mine.avatar ? { avatar: mine.avatar } : {}), ...(mine.phone ? { phone: mine.phone } : {}) })
    }
    /** Ghi phần hồ sơ vừa đọc; đổi giá trị thì lấy giờ mới, trùng giá trị thì giữ giờ cũ. Trả về true nếu có đổi. */
    const noteSelf = found => {
      const keys = ['avatar', 'phone'].filter(key => Object.hasOwn(found, key))
      if (!keys.length || (loginUid && found.uid !== loginUid)) return false // hồ sơ của người khác: không đụng hồ sơ chính chủ
      // Chưa biết UID đăng nhập: giữ riêng từng UID (tối đa 5) để hồ sơ của người khác không đè hồ sơ chính chủ.
      let record = loginUid ? mine : early.get(found.uid)
      if (!record || record.uid !== found.uid) {
        record = { uid: found.uid }
        if (loginUid) mine = record
        else { early.delete(found.uid); early.set(found.uid, record); if (early.size > 5) early.delete(early.keys().next().value) }
      }
      let changed = false
      for (const key of keys) {
        const value = key === 'avatar' ? { url: found.avatar } : { status: found.phone }
        const old = record[key]
        if (old && (key === 'avatar' ? old.url === value.url : old.status === value.status)) continue
        record[key] = { ...value, observedAt: Date.now() }
        changed = true
      }
      return changed
    }
    const emitHidden = () => { if (hs.hidden && hs.hiddenOwner && hs.hiddenOwner === ownUid()) emit({ kind: 'hidden', ownerUid: hs.hiddenOwner, ids: hs.hidden, hookMs: Math.round(openedAt), ...(loginAt !== null ? { dangNhapMs: loginAt } : {}) }) }
    // Báo hook đã chạy và phát lại những gì đã biết: account trước, hidden sau. Gọi khi hook khởi động, khi cầu nối báo sẵn sàng và khi phần nền yêu cầu `replay`.
    const announce = () => {
      emit({ kind: 'hook-ready' })
      emitAccount()
      emitHidden()
      emitProfile()
      if (groups.length) emit({ kind: 'groups', ownerUid: ownUid(), groups })
      scanNames(true)
    }
    document.addEventListener('crm-zalo-bridge-ready', announce)

    // ── Nhiều tab: các tài liệu Zalo báo cho nhau, để lời gọi chủ động chỉ chạy khi chỉ có một tài liệu ──
    const hookDoc = crypto.randomUUID()
    let otherDocAt = null
    quiet(() => {
      const channel = new BroadcastChannel('crm-zalo-hook-v1')
      const hello = (extra = {}) => quiet(() => channel.postMessage({ hello: hookDoc, ...extra }))
      channel.onmessage = event => {
        const data = event.data
        if (!data || typeof data.hello !== 'string' || data.hello === hookDoc) return
        otherDocAt = performance.now()
        if (data.first === true) hello() // tab vừa mở: trả lời ngay để nó biết có tab này, không đợi nhịp 5 giây
      }
      hello({ first: true })
      setInterval(() => hello(), 5000)
    })
    announce()

    // Chỉ báo true/false: nội dung khoá phiên không bao giờ rời khỏi trang.
    let sessionKeySeen = false
    // Khoá và địa chỉ dịch vụ lấy từ thông tin đăng nhập; chỉ nằm trong bộ nhớ trang, không bao giờ được phát ra.
    let groupKey = ''
    let groupMap = null
    let chunkSize = core.photoChunkSize(null) // cỡ mỗi phần khi tải ảnh lên
    let prepared = null // bản chuẩn bị duy nhất của tài liệu này
    // Cờ "là bạn" trang tự tải: chưa biết danh sách ẩn thì giữ lại trong trang, chat ẩn thì không bao giờ phát.
    let flags = new Map(), flagsOwner = ''
    const noteFlags = value => {
      const owner = ownUid()
      if (flagsOwner !== owner) { flags = new Map(); flagsOwner = owner }
      if (!owner) return
      for (const row of core.friendFlags(value)) if (row.id !== owner && (flags.has(row.id) || flags.size < core.FRIEND_MAX)) flags.set(row.id, row.friend)
      if (!flags.size || !hs.hidden || hs.hiddenOwner !== owner) return
      const hidden = new Set(hs.hidden)
      const rows = [...flags].filter(([id]) => !hidden.has(id) && !core.isHiddenGroup(hidden, id)).map(([id, friend]) => ({ id, friend }))
      flags = new Map()
      if (rows.length) emit({ kind: 'friend-flags', ownerUid: owner, flags: rows })
    }
    const readObject = value => {
      for (const layer of [value, value?.data, value?.data?.data]) {
        if (layer && typeof layer === 'object' && typeof layer.zpw_enk === 'string') { groupKey = layer.zpw_enk; chunkSize = core.photoChunkSize(layer.settings ?? layer.setttings); groupMap = layer.zpw_service_map_v3 || layer.zpw_service_map || null }
      }
      if (!sessionKeySeen && [value, value?.data, value?.data?.data].some(v => v && typeof v === 'object' && typeof v.zpw_enk === 'string')) { sessionKeySeen = true; emit({ kind: 'session-key-seen', value: true }) }
      const before = stringify(account())
      const uidBefore = ownUid()
      const found = core.readShape(value, uidBefore)
      // Cập nhật UID trước, rồi mới đọc danh sách ẩn của chính object này.
      let selfChanged = false
      if (found.loginUid) {
        if (loginUid && loginUid !== found.loginUid) { profile = null; selfName = '' }
        if (mine && mine.uid !== found.loginUid) mine = null // hồ sơ của tài khoản trước không bao giờ đi theo tài khoản mới
        if (!loginUid) { mine = early.get(found.loginUid) || mine; selfChanged = !!mine } // hồ sơ tới trước thông tin đăng nhập: giờ mới đủ điều kiện phát
        early.clear()
        if (loginUid !== found.loginUid) loginAt = Math.round(performance.now())
        loginUid = found.loginUid
      }
      if (found.selfName) selfName = found.selfName
      if (found.profile) { profile = { uid: found.profile.uid, name: found.profile.name }; if (noteSelf(found.profile)) selfChanged = true }
      const reduced = core.reduceHidden(hs, { uid: ownUid(), hidden: found.hidden || null })
      if (hs.hidden !== reduced.state.hidden || hs.hiddenOwner !== reduced.state.hiddenOwner) hiddenGen++
      hs = reduced.state
      if (share && ownUid() && share.uid !== ownUid()) share = null
      if (reduced.resetGroups) { groups = []; prepared = null; recent = []; knownTokens.clear(); knownChats.clear(); listKnown = ''; waitingClick = null; sentNames.clear(); photoBook.clear() }
      const accountChanged = stringify(account()) !== before
      if (accountChanged) emitAccount()
      if (reduced.emitHidden) { emitHidden(); scanNames(true); retryClick() }
      if (selfChanged) emitProfile()
      if (found.groups?.length) { groups = [...groups, ...found.groups].slice(-1000); emit({ kind: 'groups', ownerUid: ownUid(), groups: found.groups }) }
      noteFlags(value)
      notePhotos(value)
      return { messages: found.messages || [], uid: found.uid }
    }

    // Khoá chỉ nằm trong bộ nhớ của trang. Giữ đúng thứ tự: gói có khoá xử lý xong trước gói cần khoá.
    const keys = new WeakMap()
    const chains = new WeakMap()
    const NativeWebSocket = globalThis.WebSocket
    const nativeSend = NativeWebSocket?.prototype?.send
    let keySocket = null // socket mới nhất của trang đã nhận khoá phiên; không bao giờ là Worker
    let oldWait = null // { socket, page(messages, payload), error(code), bad() }: đang đợi các gói tin cũ vừa xin
    // Phiên bị Zalo ngắt (nơi khác mở Zalo Web): nhớ socket đang giữ khoá lúc đó, socket mới nhận khoá thì dấu tự hết.
    // Dấu hiệu theo zca-js (lệnh 3000, đóng 3000/3003), chưa đo trên Zalo thật.
    let cutSocket = null
    const sessionCut = () => !!cutSocket && cutSocket === keySocket
    const enqueue = (data, channel, source) => {
      const owner = ownUid() // chủ của dữ liệu là UID lúc frame vào trang, không phải lúc giải mã xong
      const next = (chains.get(channel) || Promise.resolve()).then(async () => {
        const raw = data instanceof Blob ? await data.arrayBuffer() : data
        const head = core.toBytes(raw)
        if (channel === keySocket && head?.[0] === 1 && (head[1] | head[2] << 8) === 3000 && head[3] === 0) cutSocket = channel // gói này có thể không có thân JSON
        const frame = core.readFrame(raw)
        if (!frame) return
        if (frame.cmd === 1 && frame.subCmd === 1 && typeof frame.body?.key === 'string') { keys.set(channel, frame.body.key); if (typeof NativeWebSocket === 'function' && channel instanceof NativeWebSocket) keySocket = channel; return }
        const waiting = frame.cmd === core.OLD_CMD && frame.subCmd === 1 && oldWait?.socket === channel ? oldWait : null
        if (!core.SOCKET_COMMANDS.has(frame.cmd) || typeof frame.body?.data !== 'string') {
          // Công cụ đo: lệnh khác chỉ được giải mã để đếm dạng, không phát tin.
          const source = `ws${frame.cmd}.${frame.subCmd}`
          if (typeof frame.body?.data !== 'string') { waiting?.error(core.errorCodeOf(frame.body)); return noteShape(source, frame.body) }
          try { noteShape(source, await core.decodeBody(frame.body, keys.get(channel))) } catch { noteShape(source, { loi_giai_ma: 1 }) }
          return
        }
        try {
          const payload = await core.decodeBody(frame.body, keys.get(channel))
          noteShape(`ws${frame.cmd}`, payload)
          const messages = core.eventsFromSocket(frame.cmd, payload, owner)
          const errorCode = core.errorCodeOf(frame.body, payload) // chỉ số nguyên
          emit({ kind: 'packet', command: frame.cmd, ...(errorCode ? { errorCode } : {}) })
          emitMessages(messages, source, frame.cmd, owner)
          if (errorCode) waiting?.error(errorCode); else waiting?.page(messages, payload)
        } catch (error) {
          waiting?.bad()
          emit({ kind: 'decode-error', command: frame.cmd, error: String(error?.message || error?.name || 'decode').slice(0, 40) })
        }
      }).catch(() => {})
      chains.set(channel, next)
    }
    // Đi cùng hàng với các gói của socket đó: đóng ngay sau gói khoá vẫn được tính.
    const closed = (code, socket) => {
      if (code !== 3000 && code !== 3003) return
      chains.set(socket, (chains.get(socket) || Promise.resolve()).then(() => { if (socket === keySocket) cutSocket = socket }))
    }
    const wrap = (name, listen, onClose) => quiet(() => {
      const Original = globalThis[name]
      if (typeof Original !== 'function') return
      globalThis[name] = new Proxy(Original, {
        construct(target, args, newTarget) {
          const instance = Reflect.construct(target, args, newTarget)
          quiet(() => instance.addEventListener('message', event => quiet(() => listen(event.data, instance))))
          if (onClose) quiet(() => instance.addEventListener('close', event => quiet(() => onClose(event.code, instance))))
          return instance
        },
      })
    })
    wrap('WebSocket', (data, socket) => enqueue(data, socket, 'socket'), closed)
    wrap('Worker', (value, worker) => {
      if (core.toBytes(value) || value instanceof Blob) enqueue(value, worker, 'socket')
      else if (value && typeof value === 'object') { noteShape('worker', value); const read = readObject(value); emitMessages(read.messages, 'page', undefined, read.uid) }
    })

    // ── Lời gọi chủ động: prepare rồi fire ──────────────────────────────────────
    const resourceUrls = () => performance.getEntriesByType('resource').map(entry => entry.name)
    const versionOf = () => core.pickVersion(resourceUrls())
    // Mã thiết bị chỉ nằm trong bộ nhớ trang. Nghe từ đầu vì bảng tài nguyên của trang có thể đầy hoặc bị trang xoá.
    let seenImei = ''
    let seenImeiAt = -Infinity
    let imeiWatch = null
    // Trình duyệt báo theo lúc tải xong, nên so theo lúc bắt đầu: yêu cầu cũ về muộn không được đè mã mới hơn.
    const noteImei = entries => { for (const entry of entries) { const imei = core.pickImei([entry.name]); if (imei && entry.startTime >= seenImeiAt) { seenImei = imei; seenImeiAt = entry.startTime } } }
    quiet(() => { imeiWatch = new PerformanceObserver(found => quiet(() => noteImei(found.getEntries()))); imeiWatch.observe({ type: 'resource', buffered: true }) })
    // Mã nghe được luôn mới hơn hoặc bằng mã trong bảng: bảng đầy thì chỉ còn địa chỉ cũ, có thể của tài khoản trước.
    const imeiOf = () => { quiet(() => noteImei(imeiWatch?.takeRecords() || [])); return seenImei || core.pickImei(resourceUrls()) }
    // Chỉ để chẩn đoán: trang có tự lưu mã không. Không đọc giá trị ra ngoài và không dùng để gọi.
    const imeiStored = () => { try { return !!globalThis.localStorage?.getItem('z_uuid') } catch { return false } }
    const used = new Set() // nonce đã phát (giữ gần nhất)
    let lastActiveAt = -Infinity
    let lastActiveTask = ''
    const friendAt = { 'friend-lookup': -Infinity, 'friend-request': -Infinity }
    let busy = false
    let oldCount = 0
    const markUsed = nonce => { used.add(nonce); if (used.size > 200) used.delete(used.values().next().value) }
    const readiness = task => task === 'old-messages' ? { hasKey: !!keySocket && keys.has(keySocket), hasBase: keySocket?.readyState === 1 && typeof nativeSend === 'function', hasImei: true, hasVersion: true } : ({
      hasKey: !!core.keyBytes(groupKey),
      hasBase: task === core.SEND_TASK ? !!core.chatBase(groupMap) && !!core.groupBase(groupMap) : task.startsWith('friend-') ? !!core.friendBase(groupMap) : task === 'contact-list' ? !!core.profileBase(groupMap) : task === 'group-list' ? !!core.groupListBase(groupMap) : task === 'group-members' ? !!core.groupBase(groupMap) && !!core.profileBase(groupMap) : task === 'group-history' ? !!core.cloudBase(groupMap) : !!core.groupBase(groupMap),
      hasImei: !!imeiOf(),
      hasVersion: !!versionOf(),
    })
    // Dựng dữ liệu cho core.preSendReason từ lệnh và trạng thái trang hiện tại.
    const contextFor = (mode, task, command, record) => ({
      mode, task, nonce: command.nonce, uid: record?.uid ?? command.uid, ownUid: ownUid(), hidden: hs.hidden ? new Set(hs.hidden) : null, hiddenOwner: hs.hiddenOwner,
      itemId: command.itemId, peerUid: command.peerUid, groupId: command.groupId, ids: task === 'group-history' ? [command.groupId] : command.ids, cursor: command.cursor === undefined ? null : command.cursor, isOld: command.isOld,
      usedNonces: used, preparedNonce: record?.nonce, ttlMs: command.ttlMs,
      photo: !!command.photo, cut: sessionCut(), send: { threadId: command.threadId, isGroup: command.isGroup, text: command.text, clientId: command.clientId },
      monoAge: record ? performance.now() - record.prepMono : NaN, wallAge: record ? Date.now() - record.prepWall : NaN,
      otherDocAge: otherDocAt === null ? null : performance.now() - otherDocAt,
      sinceLastActive: performance.now() - lastActiveAt, lastWasFriend: lastActiveTask.startsWith('friend-'), sinceSameKind: performance.now() - (friendAt[task] ?? -Infinity), busy, ...readiness(task),
    })
    const refuse = (id, reason) => emit({ kind: 'request-result', id, ok: false, phase: 'truoc-phat', reason: core.preReason(reason) })
    const prepare = async (command, id) => {
      const task = command.task
      const stub = { nonce: command.nonce, uid: command.uid, groupId: command.groupId, ids: command.ids, cursor: command.cursor, isOld: command.isOld, itemId: command.itemId, peerUid: command.peerUid }
      if (typeof command.uid !== 'string' || (!['group-history', 'group-names', 'group-members', 'contact-list', 'group-list', 'old-messages', 'friend-lookup', 'friend-request', core.SEND_TASK].includes(task))) return refuse(id, 'sai-lenh')
      const prepMono = performance.now()
      const prepWall = Date.now()
      const reason = core.preSendReason(contextFor('prepare', task, stub, null))
      if (reason) return refuse(id, reason)
      if (task.startsWith('friend-') || task === 'old-messages' || task === core.SEND_TASK) {
        prepared = { ...stub, task, prepMono, prepWall, photo: null, uploaded: null }
        return emit({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang' })
      }
      let url, init
      try {
        const version = versionOf()
        if (task === 'group-history') {
          const encrypted = await core.aesEncode(groupKey, stringify(core.cloudParams({ groupId: command.groupId, cursor: command.cursor ?? null, imei: imeiOf() })))
          url = core.cloudUrl(core.cloudBase(groupMap), command.isOld, version, encrypted)
          init = { method: 'GET' }
        } else if (task === 'contact-list') {
          url = core.contactUrl(core.profileBase(groupMap), version, await core.aesEncode(groupKey, stringify(core.contactParams(imeiOf()))))
          init = { method: 'GET' }
        } else if (task === 'group-list') {
          url = core.groupListUrl(core.groupListBase(groupMap), version)
          init = { method: 'GET' }
        } else if (task === 'group-members' && command.ids?.length) {
          url = `${core.profileBase(groupMap)}/api/social/group/members?zpw_ver=${version.ver}&zpw_type=${version.type}`
          init = { method: 'POST', body: await core.memberProfilesBody(groupKey, command.ids) }
        } else {
          const body = await core.groupNamesBody(groupKey, task === 'group-members' ? [command.groupId] : command.ids)
          url = `${core.groupBase(groupMap)}/api/group/getmg-v2?zpw_ver=${version.ver}&zpw_type=${version.type}`
          init = { method: 'POST', body }
        }
      } catch { return refuse(id, 'sai-lenh') }
      prepared = { nonce: command.nonce, task, uid: command.uid, groupId: command.groupId, itemId: command.itemId, peerUid: command.peerUid, ids: task === 'group-history' ? [command.groupId] : command.ids, cursor: command.cursor ?? null, isOld: command.isOld, url, init, prepMono, prepWall }
      emit({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang' })
    }
    const result = (id, fields) => emit({ kind: 'request-result', id, phase: 'sau-phat', ageMs: Math.max(0, Math.floor(performance.now() - lastActiveAt)), ...fields })
    // Sau khi fetch đã bắt đầu: mọi lỗi đều là loi-mang / loi-giai-ma / loi-zalo, không bao giờ phát lại.
    const finish = async (record, id, request, controller) => {
      try {
        let text
        try {
          const reply = await request
          if (!reply.ok) return result(id, { ok: false, reason: 'loi-mang' })
          text = await reply.text()
        } catch { return result(id, { ok: false, reason: 'loi-mang' }) }
        if (record.task === core.SEND_TASK) {
          const decoded = await core.readSendReply(record.key, text)
          const sent = decoded.reason === 'da-gui' && record.uploaded ? { photoUrl: record.uploaded.normalUrl, thumbUrl: record.uploaded.thumbUrl } : {}
          return result(id, { ok: decoded.reason === 'da-gui', ...decoded, ...sent, ageMs: undefined }) // gửi tin không tính vào nhịp của việc khác
        }
        if (record.task.startsWith('friend-')) {
          const decoded = await core.readFriendReply(groupKey, text, record.task === 'friend-lookup' ? 'lookup' : 'request')
          if (decoded.reason !== 'da-gui') return result(id, { ok: false, ...decoded })
          if (decoded.friendResult === 'found') {
            if (record.uid !== ownUid() || !hs.hidden || hs.hiddenOwner !== ownUid()) delete decoded.peerUid
            else if (decoded.peerUid === ownUid() || core.isHiddenGroup(new Set(hs.hidden), decoded.peerUid)) { delete decoded.peerUid; decoded.friendResult = 'unavailable' }
          }
          return result(id, { ok: true, ...decoded })
        }
        if (record.task === 'group-history') {
          const page = await core.readCloudPage(groupKey, text, record.groupId, record.uid)
          if (page.reason !== 'da-gui') return result(id, { ok: false, reason: page.reason, ...(page.errorCode ? { errorCode: page.errorCode } : {}) })
          return result(id, { ok: true, reason: 'da-gui', count: page.count, messages: addPhotos(page.messages, record.uid), next: page.next, hasMore: page.hasMore, isOld: page.isOld, isFiltered: page.isFiltered, ...(page.endCode ? { errorCode: page.endCode } : {}) })
        }
        let response
        try { response = nativeParse(text) } catch { return result(id, { ok: false, reason: 'loi-giai-ma' }) }
        let decoded
        try { decoded = await core.readGroupNames(groupKey, response) } catch { return result(id, { ok: false, reason: 'loi-giai-ma' }) }
        const members = record.task === 'group-members'
        if (decoded.payload && record.uid === ownUid()) notePhotos(decoded.payload)
        // Mã riêng của một nhóm (như lúc lấy tin cũ): chỉ nhóm này không xem được, không phải lỗi tài khoản.
        if (members && core.CLOUD_END.has(decoded.errorCode)) return result(id, { ok: true, reason: 'da-gui', count: 0, nguoiNhom: { khongCo: true }, errorCode: decoded.errorCode })
        if (decoded.errorCode) return result(id, { ok: false, reason: 'loi-zalo', errorCode: decoded.errorCode })
        if (!decoded.payload) return result(id, { ok: false, reason: 'sai-du-lieu' })
        if (record.task === 'contact-list') {
          const list = core.readFriendIds(decoded.payload)
          if (!list) return result(id, { ok: false, reason: 'sai-du-lieu' })
          if (record.uid !== ownUid() || !hs.hidden || hs.hiddenOwner !== ownUid()) return result(id, { ok: true, reason: 'da-gui', count: 0 })
          const hidden = new Set(hs.hidden)
          const shown = list.ds.filter(peer => !hidden.has(peer) && !core.isHiddenGroup(hidden, peer))
          // Có bạn thuộc chat ẩn thì danh sách không còn đủ: không được dùng nó để nói ai "Chưa kết bạn".
          const banBe = { ds: shown.filter(peer => peer !== record.uid), du: list.du && shown.length === list.ds.length }
          // Tên, ảnh: xét lựa chọn lúc ĐỌC kết quả, nên lệnh ngừng tới giữa lúc đang hỏi vẫn chặn được.
          const people = share?.uid === record.uid ? core.readFriendPeople(decoded.payload) : null
          if (people) {
            const visible = people.filter(person => person.id !== record.uid && !hidden.has(person.id) && !core.isHiddenGroup(hidden, person.id))
            Object.assign(banBe, { nguoi: visible.slice(0, core.PEOPLE_MAX), phienBan: share.version, cat: visible.length > core.PEOPLE_MAX })
          }
          return result(id, { ok: true, reason: 'da-gui', count: 0, banBe })
        }
        if (record.task === 'group-list') {
          const ids = core.readGroupList(decoded.payload)
          if (!ids) return result(id, { ok: false, reason: 'sai-du-lieu' })
          // Trang đã đổi tài khoản, hoặc danh sách ẩn chưa biết: không đưa mã nào ra ngoài.
          if (record.uid !== ownUid() || !hs.hidden || hs.hiddenOwner !== ownUid()) return result(id, { ok: true, reason: 'da-gui', count: 0 })
          const hidden = new Set(hs.hidden), shown = ids.filter(groupId => !core.isHiddenGroup(hidden, groupId))
          for (const threadId of shown) rememberChat({ threadId, isGroup: true })
          return result(id, { ok: true, reason: 'da-gui', count: 0, nhomCu: { ds: shown } })
        }
        if (members) {
          // Trang đã đổi tài khoản, hoặc danh sách ẩn chưa biết: không đưa ai ra ngoài.
          if (record.uid !== ownUid() || !hs.hidden || hs.hiddenOwner !== ownUid()) return result(id, { ok: true, reason: 'da-gui', count: 0, nguoiNhom: { khongCo: true } })
          const nguoiNhom = record.ids?.length ? core.readMemberNames(decoded.payload, record.ids)
            : core.readMembers(core.namesFor(decoded.payload, [record.groupId]).data.gridInfoMap[record.groupId], record.uid, new Set(hs.hidden))
          return result(id, { ok: true, reason: 'da-gui', count: 0, nguoiNhom })
        }
        const found = core.namesFor(decoded.payload, record.ids)
        // Tên đi theo sự kiện 'groups' của UID đã chụp ở prepare, không qua readObject.
        const named = core.readShape(found, record.uid).groups || []
        if (named.length && record.uid === ownUid()) groups = [...groups, ...named].slice(-1000)
        if (record.uid === ownUid()) for (const row of named) rememberChat({ threadId: row.id, isGroup: true }) // có ảnh thì gửi được ảnh, dù nhóm chưa hiện trên màn hình
        if (named.length) emit({ kind: 'groups', ownerUid: record.uid, groups: named })
        let thanhVien = [] // chỉ là số đo: đo lỗi thì lệnh hỏi tên vẫn thành công
        try { thanhVien = core.memberShapes(found, record.uid) } catch { /* bỏ số đo */ }
        return result(id, { ok: true, reason: 'da-gui', count: Object.keys(found.data.gridInfoMap).length, thanhVien })
      } catch { result(id, { ok: false, reason: 'loi-giai-ma' }) } finally { busy = false; controller.abort() }
    }
    /**
     * Xin một lô tin cũ của các chat cá nhân qua socket của chính trang. Zalo trả nhiều gói liền nhau nên đợi tới khi im 1,5 giây (tối đa 15 giây).
     * Nội dung tin đi đường tin thường (sự kiện `messages`, có lọc chat ẩn ở phần nền); ở đây chỉ báo số tin, mã tin cũ nhất và mã các chat không ẩn.
     */
    const askOld = (record, id) => {
      if (!gate.allow()) { busy = false; return refuse(id, 'hai-ban') } // từ đây tới lúc gửi không có await
      const socket = keySocket, bytes = core.encodeOldRequest(record.cursor, `crm_${++oldCount}`)
      let tin = 0, cuNhat = '', quietTimer = null, limit = null
      const peers = new Set()
      const end = fields => {
        if (oldWait !== waiting) return
        oldWait = null; busy = false; clearTimeout(quietTimer); clearTimeout(limit)
        result(id, fields)
      }
      const done = () => {
        const own = record.uid === ownUid() && !!hs.hidden && hs.hiddenOwner === ownUid(), hidden = new Set(hs.hidden)
        end({ ok: true, reason: 'da-gui', count: 0, ...(own ? { chatCu: { ds: [...peers].filter(peer => !core.isHiddenChat(hidden, { threadId: peer, isGroup: false })), tin, cuNhat } } : {}) })
      }
      const waiting = {
        socket,
        page: (messages, payload) => {
          const facts = core.oldPageFacts(payload)
          if (!facts) return end({ ok: false, reason: 'sai-du-lieu' })
          tin += facts.tin; cuNhat = core.olderId(cuNhat, facts.cuNhat)
          for (const message of messages) if (!message.isGroup) peers.add(message.threadId)
          clearTimeout(quietTimer); quietTimer = setTimeout(done, 1500)
        },
        error: code => end(code ? { ok: false, reason: 'loi-zalo', errorCode: code } : { ok: false, reason: 'sai-du-lieu' }),
        bad: () => end({ ok: false, reason: 'loi-giai-ma' }),
      }
      oldWait = waiting
      limit = setTimeout(() => quietTimer ? done() : end({ ok: false, reason: 'loi-mang' }), 15000)
      try { nativeSend.call(socket, bytes) } catch { end({ ok: false, reason: 'loi-mang' }) }
    }
    // Kiểm lại và gọi fetch trong cùng một lượt chạy đồng bộ: không có await giữa lúc kiểm và lúc gọi.
    const fire = async (command, id) => {
      const record = prepared
      if (!record || command.nonce !== record.nonce) return refuse(id, core.validNonce(command.nonce) ? 'khac-ban-chuan-bi' : 'sai-lenh')
      prepared = null // dùng một lần
      // Lượt ảnh chỉ gửi ảnh đã tải lên xong, tới đúng chat đã tải; lượt chữ không bao giờ mang ảnh.
      const photo = record.photo
      if (!!command.photo !== !!photo || (photo && (!record.uploaded || command.threadId !== photo.threadId || command.isGroup !== photo.isGroup))) return refuse(id, 'sai-lenh')
      const reason = core.preSendReason(contextFor('fire', record.task, { ...command, groupId: record.groupId, ids: record.ids, cursor: record.cursor, isOld: record.isOld, uid: record.uid, itemId: record.itemId, peerUid: record.peerUid }, record))
      if (reason) return refuse(id, reason)
      const friend = record.task.startsWith('friend-')
      if (!friend && (command.phone !== undefined || command.message !== undefined)) return refuse(id, 'sai-lenh')
      if (friend && (record.task === 'friend-lookup' ? typeof command.phone !== 'string' || !/^\+84\d{9}$/.test(command.phone) || command.message !== undefined : typeof command.message !== 'string' || !command.message || command.message.length > 150 || command.phone !== undefined)) return refuse(id, 'sai-lenh')
      busy = true
      markUsed(record.nonce)
      if (record.task === core.SEND_TASK) return fireSend(command, id, record)
      if (friend) {
        try {
          const version = versionOf()
          const params = record.task === 'friend-lookup' ? core.friendLookupParams({ phone: command.phone, imei: imeiOf() }) : core.friendRequestParams({ peerUid: record.peerUid, message: command.message, imei: imeiOf(), groupId: record.groupId })
          const encrypted = await core.aesEncode(groupKey, stringify(params))
          const url = new URL(`${core.friendBase(groupMap)}/api/friend/${record.task === 'friend-lookup' ? 'profile/get' : 'sendreq'}`)
          url.searchParams.set('zpw_ver', version.ver); url.searchParams.set('zpw_type', version.type)
          if (record.task === 'friend-lookup') { url.searchParams.set('params', encrypted); record.init = { method: 'GET' } }
          else record.init = { method: 'POST', body: new URLSearchParams({ params: encrypted }) }
          record.url = url.href
        } catch { busy = false; return refuse(id, 'sai-lenh') }
        const again = core.preSendReason({ ...contextFor('fire', record.task, { ...command, uid: record.uid, itemId: record.itemId, peerUid: record.peerUid, groupId: record.groupId }, record), busy: false })
        const hour = new Date(Date.now() + 7 * 3600000).getUTCHours()
        if (again || hour < 8 || hour >= 20) { busy = false; return refuse(id, again || 'het-han') }
      }
      lastActiveAt = performance.now()
      lastActiveTask = record.task
      if (friend) friendAt[record.task] = lastActiveAt
      if (record.task === 'old-messages') return askOld(record, id)
      call(record, id)
    }
    const call = (record, id) => {
      if (!gate.allow()) { busy = false; return refuse(id, 'hai-ban') }
      const controller = new AbortController()
      const timer = setTimeout(() => controller.abort(), 15000)
      let request
      try {
        record.called = true // từ đây không còn được nói "chưa gọi"
        request = nativeFetch.call(globalThis, record.url, { ...record.init, credentials: 'include', redirect: 'error', cache: 'no-store', signal: controller.signal })
      } catch { request = Promise.reject(new Error('fetch')) }
      finish(record, id, request, controller).finally(() => clearTimeout(timer))
    }
    /**
     * Lượt ảnh: tải ảnh lên dịch vụ tệp của Zalo. Khách chưa thấy gì, nên mọi kết quả ở đây đều là "trước phát".
     * Không tiêu bản chuẩn bị: `fire` sau đó mới tiêu, và chỉ gửi được tới đúng chat đã tải ảnh lên.
     */
    const upload = async (command, id) => {
      const record = prepared
      if (!record || record.task !== core.SEND_TASK || command.nonce !== record.nonce || record.photo) return refuse(id, 'khac-ban-chuan-bi')
      const { photo, threadId, isGroup, clientId } = command
      if (busy) return refuse(id, 'dang-chay')
      if (!core.validPhoto(photo) || typeof command.data !== 'string') return refuse(id, 'sai-lenh')
      record.photo = { ...photo, threadId, isGroup } // dùng một lần, kể cả khi hỏng
      busy = true
      const controller = new AbortController(), timer = setTimeout(() => controller.abort(), 40000)
      const failed = errorCode => emit({ kind: 'request-result', id, ok: false, phase: 'truoc-phat', reason: 'loi-tai-anh', errorCode })
      const stop = () => !gate.allow() ? 'hai-ban' : prepared !== record ? 'khac-ban-chuan-bi' : core.preSendReason({ ...contextFor('upload', record.task, { ...command, uid: record.uid }, record), busy: false })
      try {
        const first = stop()
        if (first) return refuse(id, first)
        const bytes = Uint8Array.from(atob(command.data), char => char.charCodeAt(0))
        if (bytes.length !== photo.size) return refuse(id, 'sai-lenh')
        const key = groupKey, target = isGroup ? core.canonicalGroupId(threadId) : threadId, totalChunk = Math.ceil(bytes.length / chunkSize), size = chunkSize
        let uploaded = null
        for (let chunkId = 1; chunkId <= totalChunk; chunkId++) {
          const url = core.photoUrl({ map: groupMap, version: versionOf(), isGroup, step: 'upload' })
          url.searchParams.set('params', await core.aesEncode(key, stringify(core.uploadPhotoParams({ photo, clientId, imei: imeiOf(), threadId: target, isGroup, totalChunk, chunkId }))))
          const body = new FormData()
          body.append('chunkContent', new Blob([bytes.subarray((chunkId - 1) * size, chunkId * size)], { type: 'application/octet-stream' }), `image.${photo.extension}`)
          const again = groupKey !== key ? 'khac-ban-chuan-bi' : stop()
          if (again) return refuse(id, again)
          const reply = await nativeFetch.call(globalThis, url.href, { method: 'POST', body, credentials: 'include', redirect: 'error', cache: 'no-store', signal: controller.signal })
          if (!reply.ok) return failed()
          const read = await core.readUploadReply(key, await reply.text())
          if (read.reason !== 'da-gui') return failed(read.errorCode)
          uploaded = read.uploaded
        }
        if (!uploaded) return failed()
        record.uploaded = uploaded
        emit({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang' })
      } catch { failed() } finally { clearTimeout(timer); busy = false }
    }
    // Gửi tin: mã hoá xong mới kiểm lại, rồi gọi ngay. Không đụng lastActiveAt/lastActiveTask và không có giới hạn giờ.
    const fireSend = async (command, id, record) => {
      try {
        const { threadId, isGroup, text, clientId } = command
        record.key = groupKey
        const target = isGroup ? core.canonicalGroupId(threadId) : threadId
        const params = record.uploaded ? core.sendPhotoParams({ photo: record.photo, uploaded: record.uploaded, text, clientId, threadId: target, isGroup })
          : core.sendTextParams({ text, clientId, imei: imeiOf(), threadId: target, isGroup })
        const encrypted = await core.aesEncode(record.key, stringify(params))
        record.url = record.uploaded ? core.photoUrl({ map: groupMap, version: versionOf(), isGroup, step: 'send' }).href : core.sendTextUrl({ map: groupMap, version: versionOf(), isGroup })
        record.init = { method: 'POST', body: new URLSearchParams({ params: encrypted }) }
      } catch { busy = false; return refuse(id, 'sai-lenh') }
      const again = core.preSendReason({ ...contextFor('fire', record.task, { ...command, uid: record.uid }, record), busy: false })
      if (again) { busy = false; return refuse(id, again) }
      if (groupKey !== record.key) { busy = false; return refuse(id, 'khac-ban-chuan-bi') } // đã mã hoá bằng khoá của phiên trước
      try { call(record, id) } catch (error) {
        if (!record.called) { busy = false; throw error }
        result(id, { ok: false, reason: 'khong-ro', ageMs: undefined })
      }
    }
    // Phần nền hỏi trước khi chờ việc: đủ điều kiện gửi hay chưa. Không giữ bản chuẩn bị, không gọi mạng; đang bận vẫn là sẵn sàng.
    const sendReady = (command, id) => {
      const reason = core.preSendReason({ ...contextFor('prepare', core.SEND_TASK, { nonce: crypto.randomUUID(), uid: command.uid }, null), busy: false })
      if (reason) return refuse(id, reason)
      emit({ kind: 'request-result', id, ok: true, phase: 'truoc-phat', reason: 'san-sang' })
    }
    const dryRun = id => {
      const names = readiness('group-names')
      const history = readiness('group-history')
      const reason = !names.hasKey ? 'khong-co-khoa' : !names.hasBase ? 'khong-co-dia-chi' : !names.hasVersion ? 'khong-ro-phien-ban' : 'san-sang'
      emit({ kind: 'request-result', id, ok: reason === 'san-sang', phase: 'truoc-phat', reason, coImei: history.hasImei, coMaTrongKho: imeiStored(), coDiaChiLichSu: history.hasBase })
    }
    document.addEventListener('crm-zalo-command', event => quiet(() => {
      let command
      try { command = nativeParse(String(event.detail || '')) } catch { return } // lệnh của tiện ích không đi qua lớp đọc JSON.parse
      if (!command || typeof command.id !== 'string' || command.id.length > 100) return
      const id = command.id
      if (command.kind !== 'people-share' && !gate.allow()) return refuse(id, 'hai-ban')
      switch (command.kind) {
        case 'prepare': prepare(command, id).catch(() => refuse(id, 'sai-lenh')); return
        case 'fire': fire(command, id).catch(() => refuse(id, 'sai-lenh')); return
        case 'upload': upload(command, id).catch(() => refuse(id, 'loi-tai-anh')); return
        case 'send-ready': sendReady(command, id); return
        case 'people-share': share = core.validShare(command); return
        case 'replay': if (command.messages === true) { if (replayRecent(command.gen, command.uid)) emitConversations(command.gen, command.uid).catch(() => {}) } else if (command.list === true) learnList(command.uid).catch(() => {}); else announce(); return
        case 'shape-report': shapeReport(id).catch(() => {}); return
        case 'request-group-names': // kiểu 1.3 (không giấy phép): chỉ còn dry run
          if (command.dryRun === true) dryRun(id)
          else refuse(id, 'sai-lenh')
          return
        default: return
      }
    }))
    // Trang tự giải mã phản hồi HTTP rồi gọi JSON.parse: đọc kết quả ở đó nên không cần tới khoá phiên.
    JSON.parse = new Proxy(JSON.parse, {
      apply(target, self, args) {
        const result = Reflect.apply(target, self, args)
        if (result && typeof result === 'object') { noteShape('json', result); quiet(() => core.notePanelLabels(panel, result)); quiet(() => { const read = readObject(result); emitMessages(read.messages, 'page', undefined, read.uid) }) }
        return result
      },
    })
  } catch { /* không được làm hỏng trang */ }
})()
