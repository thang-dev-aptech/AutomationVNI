'use strict'
// Khách, thẻ, ghi chú, nhắc việc, nhập và xuất: cho bảng bên (đường dẫn CRM) và cho trang quản lý (op).
;(() => {
  const L = globalThis.ZaloLocal, T = globalThis.ZaloTables, { db } = L
  const HOUR = 3600000, DAY = 24 * HOUR, PAGE = 50, EXPORT_PAGE = 500, EXPORT_MESSAGES = 2000, NOTE_MAX = 4000
  const CARE = [...L.PERSONAL, 'chats', 'notes', 'reminders', 'logs']
  const ok = (data = null) => ({ status: 200, data })
  const no = (status, errorCode) => ({ status, data: null, errorCode })
  const text = value => typeof value === 'string' ? value.trim() : ''
  const when = at => new Date(at).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh', day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })
  /** 0 giờ Việt Nam của ngày chứa `at`. */
  const midnight = at => Math.floor((at + 7 * HOUR) / DAY) * DAY - 7 * HOUR
  const authorOf = row => row.settings?.senderName || row.name
  L.who = row => ({ staffName: authorOf(row), channelName: row.name })

  // ── Phần chung ────────────────────────────────────────────────────────────
  const need = async (tx, store, uid, id) => await db.get(tx, store, [uid, String(id)]) || (() => { throw db.refuse('not-found') })()
  const tagMap = async (tx, uid) => new Map((await db.all(tx, 'tags', uid)).map(tag => [tag.id, tag]))
  const tagsOf = (customer, tags) => (customer.tagIds || []).map(id => tags.get(id)).filter(Boolean).map(({ id, name, color, system }) => ({ id, name, color, ...(system ? { system } : {}) }))
  const addNote = (tx, uid, row, customerId, body, createdAt = Date.now()) => db.put(tx, 'notes', { uid, id: crypto.randomUUID(), customerId, body, authorName: authorOf(row), createdAt })
  /** Gắn hay gỡ một thẻ, kèm nhật ký. Thẻ hệ thống đi cùng `blocks`, để ẩn rồi bỏ ẩn chat vẫn còn. */
  const setTag = async (tx, uid, row, customer, tag, on) => {
    const had = customer.tagIds.includes(tag.id)
    if (had === on) return customer
    const next = { ...customer, tagIds: on ? [...customer.tagIds, tag.id] : customer.tagIds.filter(id => id !== tag.id) }
    await db.put(tx, 'customers', next)
    if (tag.system === 'no-contact' && customer.threadId) on ? await db.put(tx, 'blocks', { uid, peerId: customer.threadId }) : await db.remove(tx, 'blocks', [uid, customer.threadId])
    await db.put(tx, 'logs', { uid, id: crypto.randomUUID(), customerId: customer.id, authorName: authorOf(row), body: `${on ? 'Gắn' : 'Gỡ'} thẻ "${tag.name}"`, createdAt: Date.now() })
    return next
  }
  const newest = (a, b) => b.createdAt - a.createdAt

  // ── Bảng bên ──────────────────────────────────────────────────────────────
  const lineOf = ({ id, authorName, body, createdAt }) => ({ id, authorName, body, createdAt: when(createdAt) }) // bảng bên in thẳng `createdAt`
  L.on('GET', 'panel/chat', ({ account, uid, query }) => {
    const C = globalThis.ZaloExtensionCore, threadId = query.get('threadId') || '', isGroup = query.get('isGroup') === 'true'
    return L.guardedAs(account, [...CARE, 'messages'], 'readwrite', async (tx, isHidden, row) => {
      if (!threadId || isHidden({ threadId, isGroup })) return no(404, 'NOT_FOUND')
      if (isGroup) return ok({ kind: 'group', ...L.who(row) })
      const chatKey = C.chatKey({ threadId, isGroup })
      const customer = await L.ensureCustomer(tx, uid, threadId, (await db.get(tx, 'chats', [uid, chatKey]))?.name)
      const notes = (await db.by(tx, 'notes', 'byCustomer', uid, customer.id)).sort(newest), logs = await db.by(tx, 'logs', 'byCustomer', uid, customer.id)
      const said = []
      await db.walk(tx.objectStore('messages').index('bySent').openCursor(db.rangeOf(uid, chatKey), 'prev'), cursor => { said.push(cursor.value); if (said.length === 10) return false; cursor.continue() })
      const timeline = [...logs, ...said.map(m => ({ id: m.messageId, authorName: m.isSelf ? row.name : m.senderName, body: m.recalled ? '(đã thu hồi)' : m.text || 'Ảnh hoặc tệp', createdAt: m.sentAt }))].sort(newest).slice(0, 10)
      const reminders = (await db.by(tx, 'reminders', 'byCustomer', uid, customer.id)).filter(item => !item.done).sort((a, b) => a.dueAtUtc - b.dueAtUtc)
      return ok({
        kind: 'customer', ...L.who(row), canWrite: true,
        customer: { id: customer.id, displayName: L.nameOf(customer), phoneE164: customer.phoneE164 || '', tags: tagsOf(customer, await tagMap(tx, uid)) },
        notes: notes.slice(0, 5).map(lineOf), timeline: timeline.map(lineOf), reminders: reminders.map(item => ({ id: item.id, title: item.title, createdAt: when(item.dueAtUtc) })),
      })
    })
  })
  L.on('GET', 'panel/tags', ({ account, uid }) => L.as(account, ['tags'], 'readonly', async tx => ok((await db.all(tx, 'tags', uid)).map(({ id, name, color }) => ({ id, name, color })))))
  L.on('POST', /^panel\/customers\/([0-9a-f-]{36})\/notes$/i, ({ account, uid, body, match }) => L.guardedAs(account, CARE, 'readwrite', async (tx, _isHidden, row) => {
    const customer = await db.get(tx, 'customers', [uid, match[1]]), note = text(body.body)
    if (!customer) return no(404, 'NOT_FOUND')
    if (!note || note.length > NOTE_MAX) return no(400, 'VALIDATION_ERROR')
    await addNote(tx, uid, row, customer.id, note)
    return ok()
  }))
  for (const [method, on] of [['POST', true], ['DELETE', false]]) L.on(method, /^panel\/customers\/([0-9a-f-]{36})\/tags\/([0-9a-f-]{36})$/i, ({ account, uid, match }) => L.guardedAs(account, CARE, 'readwrite', async (tx, _isHidden, row) => {
    const customer = await db.get(tx, 'customers', [uid, match[1]]), tag = await db.get(tx, 'tags', [uid, match[2]])
    if (!customer || !tag) return no(404, 'NOT_FOUND')
    await setTag(tx, uid, row, customer, tag, on)
    return ok()
  }))

  // ── Trang quản lý ─────────────────────────────────────────────────────────
  /** Việc đọc ghi khách: luôn theo luật danh sách ẩn. */
  const care = (name, mode, run, stores = CARE) => L.op(name, ({ account, uid, message }) => L.guardedAs(account, stores, mode, (tx, isHidden, row) => run({ tx, uid, message, isHidden, row })))
  const due = async (tx, uid) => { const end = midnight(Date.now()) + DAY; return (await db.all(tx, 'reminders', uid)).filter(item => !item.done && item.dueAtUtc < end) }

  care('overview', 'readonly', async ({ tx, uid, row }) => ({
    accountName: row.name, customers: await db.wait(tx.objectStore('customers').count(db.rangeOf(uid))), dueReminders: (await due(tx, uid)).length,
    backupAgeDays: row.lastBackupAt ? Math.floor((Date.now() - row.lastBackupAt) / DAY) : null, halted: !!(await db.get(tx, 'guard', uid))?.haltReason,
  }))
  care('customers.list', 'readonly', async ({ tx, uid, message }) => {
    const search = T.fold(message.search), digits = text(message.search).replace(/\D/g, '').replace(/^(?:0|84)/, ''), tags = await tagMap(tx, uid)
    const customers = await db.all(tx, 'customers', uid)
    const hit = (name, phone = '') => !search || T.fold(name).includes(search) || (digits.length >= 3 && phone.includes(digits))
    const found = customers.filter(c => (!message.tagId || c.tagIds.includes(message.tagId)) && hit(`${c.displayName} ${c.zaloName}`, c.phoneE164)).map(c => ({ id: c.id, displayName: L.nameOf(c), zaloName: c.zaloName, phoneE164: c.phoneE164 || '', birthday: c.birthday, tags: tagsOf(c, tags) }))
    // Bạn bè chưa có hồ sơ chỉ hiện khi tìm theo tên.
    if (search && !message.tagId) {
      const known = new Set(customers.map(c => c.threadId))
      for (const person of await db.all(tx, 'people', uid)) if (!known.has(person.id) && person.name && hit(person.name)) found.push({ peerId: person.id, displayName: person.name })
    }
    found.sort((a, b) => !a.displayName - !b.displayName || a.displayName.localeCompare(b.displayName, 'vi'))
    const page = Number.isSafeInteger(message.page) && message.page > 0 ? message.page : 1
    return { items: found.slice((page - 1) * PAGE, page * PAGE), total: found.length }
  })
  care('customers.open', 'readwrite', async ({ tx, uid, message, isHidden }) => {
    const person = await need(tx, 'people', uid, message.peerId)
    if (isHidden(person.id)) throw db.refuse('not-found')
    return { id: (await L.ensureCustomer(tx, uid, person.id, person.name)).id }
  })
  care('customers.get', 'readonly', async ({ tx, uid, message }) => {
    const c = await need(tx, 'customers', uid, message.id)
    const [notes, reminders] = [await db.by(tx, 'notes', 'byCustomer', uid, c.id), await db.by(tx, 'reminders', 'byCustomer', uid, c.id)]
    return {
      id: c.id, name: L.nameOf(c), displayName: c.displayName, zaloName: c.zaloName, phoneE164: c.phoneE164 || '', birthday: c.birthday, hasChat: !!c.threadId, createdAt: c.createdAt, tags: tagsOf(c, await tagMap(tx, uid)),
      notes: notes.sort(newest).map(({ id, body, authorName, createdAt }) => ({ id, body, authorName, createdAt })),
      reminders: reminders.sort((a, b) => a.done - b.done || a.dueAtUtc - b.dueAtUtc).map(({ id, title, dueAtUtc, done }) => ({ id, title, dueAtUtc, done })),
    }
  })
  care('customers.save', 'readwrite', async ({ tx, uid, message }) => {
    const old = message.id ? await need(tx, 'customers', uid, message.id) : null
    const displayName = text(message.displayName), phone = text(message.phone) ? T.parsePhone(message.phone) : '', birthday = message.birthday ? T.validBirthday(message.birthday) : null
    // Không có chat thì số là thứ duy nhất nhận ra khách này.
    if (displayName.length > 200 || phone === null || (message.birthday && !birthday) || (!phone && !old?.threadId)) throw db.refuse('invalid')
    if (phone && (await db.by(tx, 'customers', 'byPhone', uid, phone)).some(c => c.id !== old?.id)) throw db.refuse('duplicate-phone')
    const { phoneE164: _phone, ...kept } = old || { uid, id: crypto.randomUUID(), zaloName: '', tagIds: [], createdAt: Date.now() }
    await db.put(tx, 'customers', { ...kept, displayName, birthday, ...(phone ? { phoneE164: phone } : {}) })
    return { id: kept.id }
  })
  care('customers.tag', 'readwrite', async ({ tx, uid, row, message }) => { await setTag(tx, uid, row, await need(tx, 'customers', uid, message.id), await need(tx, 'tags', uid, message.tagId), message.on === true); return {} })
  care('notes.add', 'readwrite', async ({ tx, uid, row, message }) => {
    const customer = await need(tx, 'customers', uid, message.customerId), body = text(message.body)
    if (!body || body.length > NOTE_MAX) throw db.refuse('invalid')
    await addNote(tx, uid, row, customer.id, body)
    return {}
  })
  care('notes.delete', 'readwrite', async ({ tx, uid, message }) => { await need(tx, 'notes', uid, message.id); await db.remove(tx, 'notes', [uid, message.id]); return {} })
  care('reminders.list', 'readonly', async ({ tx, uid, message }) => {
    const items = message.due === 'today' ? await due(tx, uid) : (await db.all(tx, 'reminders', uid)).filter(item => !item.done), out = []
    for (const { id, customerId, title, dueAtUtc } of items.sort((a, b) => a.dueAtUtc - b.dueAtUtc)) out.push({ id, customerId, title, dueAtUtc, late: dueAtUtc < Date.now(), customerName: L.nameOf(await db.get(tx, 'customers', [uid, customerId])) })
    return out
  })
  care('reminders.save', 'readwrite', async ({ tx, uid, message }) => {
    const customer = await need(tx, 'customers', uid, message.customerId), title = text(message.title), { dueAtUtc } = message
    if (!title || title.length > 200 || !Number.isSafeInteger(dueAtUtc) || dueAtUtc <= 0 || dueAtUtc > 253402300799999) throw db.refuse('invalid')
    const id = crypto.randomUUID()
    await db.put(tx, 'reminders', { uid, id, customerId: customer.id, title, dueAtUtc, done: false, createdAt: Date.now() })
    return { id }
  })
  care('reminders.done', 'readwrite', async ({ tx, uid, message }) => { await db.put(tx, 'reminders', { ...await need(tx, 'reminders', uid, message.id), done: true }); return {} })

  care('tags.list', 'readonly', async ({ tx, uid }) => {
    const counts = new Map()
    for (const c of await db.all(tx, 'customers', uid)) for (const id of c.tagIds) counts.set(id, (counts.get(id) || 0) + 1)
    return (await db.all(tx, 'tags', uid)).map(({ id, name, color, system }) => ({ id, name, color, system: !!system, customers: counts.get(id) || 0 })).sort((a, b) => a.name.localeCompare(b.name, 'vi'))
  })
  const nameTaken = async (tx, uid, name, id) => (await db.all(tx, 'tags', uid)).some(tag => tag.id !== id && tag.name.trim().toLowerCase() === name.toLowerCase())
  care('tags.save', 'readwrite', async ({ tx, uid, message }) => {
    const old = message.id ? await need(tx, 'tags', uid, message.id) : { uid, id: crypto.randomUUID(), system: '' }, name = text(message.name)
    if (!name || name.length > 100 || !/^#[0-9a-f]{6}$/i.test(message.color) || await nameTaken(tx, uid, name, old.id)) throw db.refuse('invalid')
    if (old.system && name !== old.name) throw db.refuse('in-use')
    await db.put(tx, 'tags', { ...old, name, color: message.color.toUpperCase() })
    return { id: old.id }
  })
  care('tags.delete', 'readwrite', async ({ tx, uid, message }) => {
    const tag = await need(tx, 'tags', uid, message.id)
    if (tag.system) throw db.refuse('in-use')
    for (const c of await db.all(tx, 'customers', uid)) if (c.tagIds.includes(tag.id)) await db.put(tx, 'customers', { ...c, tagIds: c.tagIds.filter(id => id !== tag.id) })
    await db.remove(tx, 'tags', [uid, tag.id])
    return {}
  })

  // ── Nhập và xuất ──────────────────────────────────────────────────────────
  /** Số đã có thì chỉ bổ sung; dòng sai thì bỏ, kèm lý do. `commit: false` là xem trước, chạy đúng luật đó mà không ghi. */
  care('customers.import', 'readwrite', async ({ tx, uid, row, message }) => {
    const rows = Array.isArray(message.rows) ? message.rows : [], commit = message.commit === true
    if (!rows.length || rows.length > 1000) throw db.refuse('invalid')
    const tags = new Map((await db.all(tx, 'tags', uid)).map(tag => [tag.name.trim().toLowerCase(), tag])), seen = new Set(), out = { create: 0, update: 0, skipped: [] }
    for (const item of rows) {
      const skip = reason => out.skipped.push({ line: item?.line, reason })
      const phone = T.parsePhone(item?.phone), name = text(item?.name), note = text(item?.note), names = (Array.isArray(item?.tags) ? item.tags : []).map(text).filter(Boolean), birthday = item?.birthday ? T.validBirthday(item.birthday) : null
      if (!phone) { skip('so-sai'); continue }
      if (seen.has(phone)) { skip('so-lap'); continue }
      if (name.length > 200) { skip('ten-dai'); continue }
      if (item.birthday === false || (item.birthday && !birthday)) { skip('ngay-sinh-sai'); continue }
      if (names.some(tag => tag.length > 100)) { skip('the-dai'); continue }
      seen.add(phone)
      const [found] = await db.by(tx, 'customers', 'byPhone', uid, phone)
      found ? out.update++ : out.create++
      if (!commit) continue
      let customer = found ? { ...found, birthday: found.birthday || birthday, displayName: found.displayName || (found.zaloName ? '' : name) } : { uid, id: crypto.randomUUID(), zaloName: '', displayName: name, phoneE164: phone, birthday, tagIds: [], createdAt: Date.now() }
      await db.put(tx, 'customers', customer)
      for (const label of names) {
        let tag = tags.get(label.toLowerCase())
        if (!tag) { tag = { uid, id: crypto.randomUUID(), name: label, color: '#2867AC', system: '' }; tags.set(label.toLowerCase(), tag); await db.put(tx, 'tags', tag) }
        customer = await setTag(tx, uid, row, customer, tag, true)
      }
      const old = (await db.by(tx, 'notes', 'byCustomer', uid, customer.id)).sort((a, b) => a.createdAt - b.createdAt).map(item => item.body)
      // Ghi chú dài được cắt khúc: so từng khúc để nhập lại không thêm trùng, mỗi khúc lệch 1 ms để giữ thứ tự.
      const parts = [], now = Date.now()
      for (let at = 0; at < note.length; at += NOTE_MAX) parts.push(note.slice(at, at + NOTE_MAX))
      if (old.join('\n') !== note && !parts.every(part => old.includes(part))) for (const [i, part] of parts.entries()) await addNote(tx, uid, row, customer.id, part, now + i)
    }
    return out
  })
  care('customers.export', 'readonly', async ({ tx, uid, message }) => {
    const page = Number.isSafeInteger(message.page) && message.page > 0 ? message.page : 1, all = await db.all(tx, 'customers', uid), tags = await tagMap(tx, uid), rows = []
    for (const c of all.slice((page - 1) * EXPORT_PAGE, page * EXPORT_PAGE)) {
      const notes = (await db.by(tx, 'notes', 'byCustomer', uid, c.id)).sort((a, b) => a.createdAt - b.createdAt)
      rows.push({ name: c.displayName || c.zaloName || '', phone: c.phoneE164 || '', tags: tagsOf(c, tags).map(tag => tag.name), note: notes.map(item => item.body).join('\n'), birthday: c.birthday, createdAt: c.createdAt })
    }
    return { rows, more: all.length > page * EXPORT_PAGE }
  })
  const chatOf = key => ({ isGroup: key.startsWith('group:'), threadId: key.slice(key.indexOf(':') + 1) })
  care('chats.list', 'readonly', async ({ tx, uid, isHidden }) => {
    const named = new Map((await db.all(tx, 'customers', uid)).filter(c => c.threadId).map(c => [c.threadId, L.nameOf(c)])), out = []
    for (const chat of await db.all(tx, 'chats', uid)) {
      if (isHidden(chat)) continue
      const messages = await db.wait(tx.objectStore('messages').count(db.rangeOf(uid, chat.key)))
      if (messages) out.push({ key: chat.key, isGroup: chat.isGroup, name: (!chat.isGroup && named.get(chat.threadId)) || (chat.name === chat.threadId ? '' : chat.name) || 'Chưa rõ tên', messages })
    }
    return out.sort((a, b) => a.name.localeCompare(b.name, 'vi'))
  }, [...CARE, 'messages'])
  care('messages.export', 'readonly', async ({ tx, uid, message, isHidden }) => {
    const { chatKey, fromDay, toDay, cursor: after } = message
    const from = Date.parse(`${fromDay}T00:00:00+07:00`), to = Date.parse(`${toDay}T00:00:00+07:00`) + DAY
    if (typeof chatKey !== 'string' || !/^\d{4}-\d\d-\d\d$/.test(fromDay) || !/^\d{4}-\d\d-\d\d$/.test(toDay) || !(from < to)) throw db.refuse('invalid')
    if (isHidden(chatOf(chatKey)) || !await db.get(tx, 'chats', [uid, chatKey])) throw db.refuse('not-found')
    const rows = [], range = IDBKeyRange.bound([uid, chatKey, from], [uid, chatKey, to], false, true)
    let next = null, moved = !after
    await db.walk(tx.objectStore('messages').index('bySent').openCursor(range), cursor => {
      if (!moved) { moved = true; if (cursor.key[2] < after.sentAt || (cursor.key[2] === after.sentAt && indexedDB.cmp(cursor.primaryKey[2], after.messageId) < 0)) return cursor.continuePrimaryKey([uid, chatKey, after.sentAt], [uid, chatKey, after.messageId]) }
      const m = cursor.value
      if (rows.length === EXPORT_MESSAGES) { next = { sentAt: m.sentAt, messageId: m.messageId }; return false }
      rows.push({ sentAt: m.sentAt, senderName: m.senderName, isSelf: m.isSelf, contentKind: m.contentKind, text: m.recalled ? '(đã thu hồi)' : m.text, links: (m.attachments || []).map(item => item.url).filter(Boolean) })
      cursor.continue()
    })
    return { rows, next }
  }, [...CARE, 'messages'])

  // ── Cài đặt ───────────────────────────────────────────────────────────────
  L.op('settings.get', ({ account }) => L.as(account, [], 'readonly', (_tx, row) => ({ accountName: row.name, senderName: row.settings.senderName, shortcutsOn: row.settings.shortcutsOn })), { anyHidden: true })
  L.op('settings.save', ({ account, message, deps }) => L.as(account, [], 'readwrite', async (tx, row) => {
    const senderName = text(message.senderName)
    if (senderName.length > 100 || typeof message.shortcutsOn !== 'boolean') throw db.refuse('invalid')
    await db.put(tx, 'accounts', { ...row, settings: { ...row.settings, senderName, shortcutsOn: message.shortcutsOn } })
    return {}
  }).then(out => { L.repliesChanged?.(deps); return out }), { anyHidden: true })

  // ── Sao lưu ───────────────────────────────────────────────────────────────
  /** Phiên bản được đọc trước tập ẩn: trang so lại phiên bản trong giao dịch, nên không bao giờ dùng một tập đã cũ. */
  L.op('backup.gate', async ({ account, uid, deps }) => {
    const guard = await db.run(['guard'], 'readonly', tx => db.get(tx, 'guard', uid)), hidden = await deps.hiddenSet(uid)
    if (!hidden || guard?.hiding) throw db.refuse('hidden-unknown')
    return { uid, hiddenVersion: guard?.hiddenVersion || 0, hidden: [...hidden], startedAt: account.startedAt }
  })
  L.op('backup.done', async ({ account, message, deps }) => {
    if (message.kind === 'create') await L.as(account, [], 'readwrite', (tx, row) => db.put(tx, 'accounts', { ...row, lastBackupAt: Date.now() }))
    else {
      L.repliesChanged?.(deps)
      const { openChats = {} } = await chrome.storage.session.get('openChats')
      for (const id of Object.keys(openChats)) chrome.runtime.sendMessage({ type: 'panel-changed', tabId: Number(id) }).catch(() => {})
    }
    deps.announce()
    return {}
  }, { anyHidden: true })
})()
