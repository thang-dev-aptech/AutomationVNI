'use strict'
// Sao lưu và khôi phục, chạy trong trang quản lý: đọc ghi kho trực tiếp vì tin nhắn với phần nền có giới hạn cỡ.
;(() => {
  const { db } = globalThis.ZaloLocal, C = globalThis.ZaloExtensionCore, T = globalThis.ZaloTables
  const FORMAT = 'vni-zalo-doc-lap', VERSION = 1, LIMIT = 300 * 1024 * 1024, ROUNDS = 3
  const TABLES = Object.keys(db.TABLES).filter(name => !['accounts', 'guard'].includes(name)), ALL = Object.keys(db.TABLES)
  const { refuse } = db
  const sha256 = async text => [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text)))].map(byte => byte.toString(16).padStart(2, '0')).join('')

  // ── Luật từng dòng ────────────────────────────────────────────────────────
  const text = (max, min = 0) => value => typeof value === 'string' && value.length >= min && value.length <= max
  const guid = value => typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  const time = value => Number.isSafeInteger(value) && value > 0 && value <= 253402300799999
  const bool = value => typeof value === 'boolean', color = value => typeof value === 'string' && /^#[0-9a-f]{6}$/i.test(value)
  const maybe = check => value => value === undefined || check(value), orNull = check => value => value === null || check(value)
  const ID = text(200, 1), NAME = text(200)
  const RULES = {
    chats: { key: text(220, 1), threadId: ID, isGroup: bool, name: NAME, selected: bool },
    messages: { chatKey: text(220, 1), messageId: text(500, 1), type: value => value === 'message', threadId: ID, isGroup: bool, senderId: ID, senderName: text(300), isSelf: bool, sentAt: time, text: text(1000000), contentKind: text(120), attachments: Array.isArray, recalled: bool, ...Object.fromEntries(['quotedMessageId', 'senderAvatar', 'peopleVersion'].map(name => [name, () => true])) },
    customers: { id: guid, threadId: maybe(ID), zaloName: NAME, displayName: NAME, phoneE164: maybe(value => typeof value === 'string' && T.parsePhone(value) === value), birthday: orNull(value => !!T.validBirthday(value)), tagIds: value => Array.isArray(value) && value.every(guid), createdAt: time },
    tags: { id: guid, name: text(100, 1), color, system: value => ['', 'no-contact'].includes(value) },
    notes: { id: guid, customerId: guid, body: text(4000, 1), authorName: NAME, createdAt: time },
    reminders: { id: guid, customerId: guid, title: text(200, 1), dueAtUtc: time, done: bool, createdAt: time },
    logs: { id: guid, customerId: guid, authorName: NAME, body: text(400), createdAt: time },
    replies: { id: guid, title: text(200, 1), content: text(4000, 1), fallback: text(50, 1), shortcut: maybe(value => typeof value === 'string' && /^[a-z0-9]{1,20}$/.test(value)), createdAt: time },
    people: { id: ID, name: NAME, avatar: text(4000) },
    calls: { nonce: text(200, 1), kind: text(40, 1), grantedAt: time, notAfter: time, outcome: orNull(value => ['not-sent', 'done', 'zalo-error', 'unknown'].includes(value)), errorCode: orNull(Number.isSafeInteger) },
    blocks: { peerId: ID },
  }
  const settingsOk = value => !!value && typeof value === 'object' && text(100)(value.senderName) && bool(value.shortcutsOn)
  /** Dựng lại từng dòng với đúng các trường đã biết. Một dòng sai là cả file bị từ chối. */
  const clean = (data, uid) => {
    if (!data || typeof data !== 'object' || !settingsOk(data.settings)) throw refuse('bad-file')
    const out = { settings: { senderName: data.settings.senderName, shortcutsOn: data.settings.shortcutsOn } }
    for (const name of TABLES) {
      const rows = data[name], rules = Object.entries(RULES[name]), { key } = db.TABLES[name], seen = new Set()
      if (!Array.isArray(rows)) throw refuse('bad-file')
      const once = value => { const id = JSON.stringify(value); if (seen.has(id)) throw refuse('bad-file'); seen.add(id) }
      out[name] = rows.map(row => {
        if (!row || typeof row !== 'object' || row.uid !== uid || !rules.every(([field, check]) => check(row[field]))) throw refuse('bad-file')
        const kept = { uid }
        for (const [field] of rules) if (row[field] !== undefined) kept[field] = row[field]
        once(key.map(field => kept[field]))
        if (name === 'replies' && kept.shortcut) once(['shortcut', kept.shortcut])
        if (name === 'customers') { if (kept.threadId) once(['thread', kept.threadId]); if (kept.phoneE164) once(['phone', kept.phoneE164]) }
        if (name === 'tags' && kept.system) once(['system'])
        // Khoá của chat phải đúng với chat đó, nếu không phép lọc chat ẩn sẽ bị qua mặt.
        if (name === 'chats' && kept.key !== C.chatKey(kept)) throw refuse('bad-file')
        if (name === 'messages') { const picked = C.pickMessage(kept); if (!picked || kept.chatKey !== C.chatKey(kept)) throw refuse('bad-file'); return { ...picked, uid, chatKey: kept.chatKey, recalled: kept.recalled } }
        return kept
      })
    }
    return out
  }
  /** Bỏ mọi thứ của chat đang ẩn, cùng luật với `purgeHidden`. */
  const sift = (data, isHidden) => {
    const out = { ...data }, stripped = new Set()
    out.chats = data.chats.filter(chat => !isHidden(chat))
    out.messages = data.messages.filter(message => !isHidden(message))
    out.people = data.people.filter(person => !isHidden(person.id))
    out.customers = data.customers.map(customer => { if (!customer.threadId || !isHidden(customer.threadId)) return customer; stripped.add(customer.id); return strip(customer) }).filter(Boolean)
    const known = new Set(out.customers.map(customer => customer.id))
    for (const name of ['notes', 'reminders']) out[name] = data[name].filter(row => known.has(row.customerId))
    out.logs = data.logs.filter(row => known.has(row.customerId) && !stripped.has(row.customerId))
    return out
  }
  const strip = customer => { if (!customer.phoneE164) return null; const { threadId: _thread, ...rest } = customer; return { ...rest, zaloName: '' } }
  const count = data => TABLES.reduce((sum, name) => sum + data[name].length, 0)
  /** Mở một giao dịch chỉ khi danh sách ẩn và lần bắt đầu còn đúng như câu trả lời của phần nền; khác thì hỏi lại. */
  const inGate = async (askGate, uid, mode, fn) => {
    const gate = await askGate()
    if (gate.uid !== uid) throw refuse('account-changed')
    return db.run(ALL, mode, async tx => {
      const guard = await db.get(tx, 'guard', uid), account = await db.get(tx, 'accounts', uid)
      if (!guard || !account || guard.hiding || guard.wiping || guard.hiddenVersion !== gate.hiddenVersion || account.startedAt !== gate.startedAt) return null
      return { gate, value: await fn(tx, db.hiddenTest(new Set(gate.hidden)), account) }
    })
  }

  const create = async (askGate, uid) => {
    for (let round = 0; round < ROUNDS; round++) {
      const read = await inGate(askGate, uid, 'readonly', async (tx, isHidden, account) => {
        const data = { settings: { senderName: account.settings.senderName, shortcutsOn: account.settings.shortcutsOn } }
        for (const name of TABLES) data[name] = await db.all(tx, name, uid)
        return sift(data, isHidden)
      })
      if (!read) continue
      let body
      try { body = JSON.stringify(read.value) } catch { throw refuse('too-big') } // dài hơn mức một chuỗi chứa được
      const head = JSON.stringify({ format: FORMAT, version: VERSION, uid, createdAt: Date.now(), sha256: await sha256(body) })
      const blob = new Blob([head.slice(0, -1), ',"data":', body, '}'], { type: 'application/json' })
      if (blob.size > LIMIT) throw refuse('too-big')
      const now = await askGate()
      if (now.uid !== uid) throw refuse('account-changed')
      if (now.hiddenVersion === read.gate.hiddenVersion && now.startedAt === read.gate.startedAt) return blob
    }
    throw refuse('busy')
  }

  const inspect = async (file, { uid }) => {
    if (file.size > LIMIT) throw refuse('too-big')
    let read
    try { read = JSON.parse(await file.text()) } catch { throw refuse('bad-file') }
    if (read?.format !== FORMAT || typeof read.uid !== 'string' || !time(read.createdAt) || !read.data) throw refuse('bad-file')
    if (read.version !== VERSION) throw refuse('bad-version')
    if (await sha256(JSON.stringify(read.data)) !== read.sha256) throw refuse('bad-hash')
    if (read.uid !== uid) throw refuse('other-account')
    const data = clean(read.data, uid)
    return { counts: Object.fromEntries(TABLES.map(name => [name, data[name].length])), createdAt: read.createdAt, data }
  }

  const restore = async (data, askGate, uid) => {
    for (let round = 0; round < ROUNDS; round++) {
      const done = await inGate(askGate, uid, 'readwrite', async (tx, isHidden, account) => {
        const now = {}
        for (const name of ['calls', 'blocks', 'customers', 'tags', 'chats']) now[name] = await db.all(tx, name, uid)
        const kept = sift(data, isHidden), byKey = (rows, field) => new Map(rows.map(row => [row[field], row]))
        const droppedHidden = count(data) - count(kept)

        // Người không muốn liên hệ: lấy cả trên máy lẫn trong file, không bao giờ mất vì khôi phục.
        let system = kept.tags.find(tag => tag.system) || now.tags.find(tag => tag.system)
        if (system && !kept.tags.includes(system)) kept.tags = [...kept.tags, system]
        const old = now.tags.find(tag => tag.system), refused = old ? now.customers.filter(customer => customer.tagIds.includes(old.id)) : []
        const blocks = new Map([...kept.blocks, ...now.blocks].map(row => [row.peerId, row]))
        for (const customer of refused) if (customer.threadId) blocks.set(customer.threadId, { uid, peerId: customer.threadId })
        const customers = byKey(kept.customers, 'id'), byThread = byKey(kept.customers.filter(row => row.threadId), 'threadId'), byPhone = byKey(kept.customers.filter(row => row.phoneE164), 'phoneE164')
        const mark = customer => { const next = customers.get(customer.id); if (system && !next.tagIds.includes(system.id)) customers.set(customer.id, { ...next, tagIds: [...next.tagIds, system.id] }) }
        for (const customer of kept.customers) if (customer.threadId && blocks.has(customer.threadId)) mark(customer)
        for (const customer of refused) {
          const same = [byThread.get(customer.threadId), byPhone.get(customer.phoneE164)].filter(Boolean)
          same.forEach(mark)
          if (same.length) continue
          const alone = customer.threadId && isHidden(customer.threadId) ? strip(customer) : customer
          if (alone) { const id = customers.has(alone.id) ? crypto.randomUUID() : alone.id; customers.set(id, { ...alone, id, tagIds: [system.id] }) }
        }
        // Lượt trên máy thắng. Lượt dở dang chỉ có trong file thì chỉ còn để tính hạn mức, không làm máy này dừng an toàn.
        const calls = new Map([...kept.calls.filter(call => call.notAfter <= Date.now()).map(call => ({ ...call, outcome: call.outcome || 'unknown' })), ...now.calls].map(call => [call.nonce, call]))
        // Chat nào đang được nhận tin là chuyện của máy này, không lấy theo file.
        const chats = byKey(kept.chats.map(chat => ({ ...chat, selected: false })), 'key')
        for (const chat of now.chats) if (chat.selected && !isHidden(chat)) chats.set(chat.key, { ...chats.get(chat.key), ...chat })

        const rows = { ...kept, customers: [...customers.values()], blocks: [...blocks.values()], calls: [...calls.values()], chats: [...chats.values()] }
        for (const name of TABLES) await db.remove(tx, name, db.rangeOf(uid))
        for (const name of TABLES) { const store = tx.objectStore(name); for (const row of rows[name]) store.put(row) } // lỗi của một dòng làm hỏng cả giao dịch
        await db.put(tx, 'accounts', { ...account, settings: data.settings })
        return { restored: count(kept), droppedHidden }
      })
      if (done) return done.value
    }
    throw refuse('busy')
  }
  globalThis.ZaloBackup = { create, inspect, restore }
})()
