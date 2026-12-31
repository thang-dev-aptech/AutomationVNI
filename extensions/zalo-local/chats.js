'use strict'
// Tài khoản, danh sách chat, tin và danh sách bạn trong máy; cùng hình dạng phản hồi với CRM thật.
;(() => {
  const L = globalThis.ZaloLocal, { db } = L
  const UNNAMED = 'Nhóm chưa rõ tên'
  const PERSONAL = ['customers', 'people', 'blocks', 'tags']
  const ok = (data = null, status = 200) => ({ status, data })
  const no = (status, errorCode, data = null) => ({ status, data, errorCode })
  const realName = (name, threadId) => typeof name === 'string' && name.trim() && name !== threadId && !name.startsWith(UNNAMED) ? name.trim().slice(0, 200) : ''

  // ── Định tuyến ────────────────────────────────────────────────────────────
  const routes = []
  /** `path`: chuỗi hoặc biểu thức chính quy. `run({ account, uid, body, query, match })` trả `{ status, data, errorCode }`. */
  L.on = (method, path, run, open = false) => routes.push({ method, path, run, open })
  L.ops = new Map()
  /** Việc của trang quản lý: `run({ account, uid, message, deps })` trả dữ liệu, hoặc ném lỗi có `code`. `anyHidden`: không có gì về chat hay khách nên không cần danh sách ẩn. */
  L.op = (name, run, options = {}) => L.ops.set(name, { run, ...options })
  const accountOf = async token => token ? (await db.run(['accounts'], 'readonly', tx => db.wait(tx.objectStore('accounts').getAll()))).find(row => row.token === token) || null : null
  L.accountOf = accountOf
  L.route = async (method, path, query, body, account) => {
    for (const item of routes) {
      if (item.method !== method) continue
      const match = typeof item.path === 'string' ? item.path === path : item.path.exec(path)
      if (!match) continue
      if (!account && !item.open) return no(401, 'UNAUTHORIZED')
      try { return await item.run({ account, uid: account?.uid || '', body: body || {}, query, match }) } catch (error) {
        // 503 để phần nền giữ dữ liệu và thử lại; 401 khi tài khoản vừa bị ngắt hay xoá trong lúc yêu cầu đang chạy.
        return error?.code === 'hidden-unknown' ? no(503, 'hidden-unknown') : error?.code === 'gone' ? no(401, 'UNAUTHORIZED') : no(500, 'LOCAL_ERROR')
      }
    }
    return no(404, 'NOT_FOUND')
  }
  const stillIn = async (tx, account) => {
    const row = await db.get(tx, 'accounts', account.uid)
    if (!row || row.token !== account.token) throw db.refuse('gone')
    return row
  }
  /** Một giao dịch thay mặt tài khoản đã xác thực. Ngắt hay xoá chen vào trước thì không ghi gì. */
  L.as = (account, stores, mode, fn) => db.run([...new Set([...stores, 'accounts'])], mode, async tx => fn(tx, await stillIn(tx, account)))
  /** Như trên, cho mọi thứ có chat hoặc khách. */
  L.guardedAs = (account, stores, mode, fn) => db.guarded(account.uid, () => L.hiddenOf(account.uid), [...stores, 'accounts'], mode, async (tx, isHidden) => fn(tx, isHidden, await stillIn(tx, account)))

  // ── Khách của chat cá nhân ────────────────────────────────────────────────
  L.nameOf = customer => customer?.displayName || customer?.zaloName || customer?.phoneE164 || ''
  const systemTag = async (tx, uid) => {
    const found = (await db.all(tx, 'tags', uid)).find(tag => tag.system === 'no-contact')
    if (found) return found
    const tag = { uid, id: crypto.randomUUID(), name: 'Không liên hệ Zalo', color: '#B3261E', system: 'no-contact' }
    await db.put(tx, 'tags', tag)
    return tag
  }
  L.systemTag = systemTag
  /** Cần các bảng `customers, people, blocks, tags`. Tên học được chỉ nằm ở `zaloName`: ẩn chat thì tên đó mất, tên người dùng gõ thì còn. */
  L.ensureCustomer = async (tx, uid, threadId, name) => {
    const [found] = await db.by(tx, 'customers', 'byThread', uid, threadId)
    const known = realName(name, threadId) || (!found?.zaloName && realName((await db.get(tx, 'people', [uid, threadId]))?.name, threadId)) || ''
    if (found) {
      if (!known || known === found.zaloName) return found
      const next = { ...found, zaloName: known }
      await db.put(tx, 'customers', next)
      return next
    }
    const blocked = await db.get(tx, 'blocks', [uid, threadId])
    const customer = { uid, id: crypto.randomUUID(), threadId, zaloName: known, displayName: '', birthday: null, tagIds: blocked ? [(await systemTag(tx, uid)).id] : [], createdAt: Date.now() }
    await db.put(tx, 'customers', customer)
    return customer
  }
  L.PERSONAL = PERSONAL

  // ── Tài khoản ─────────────────────────────────────────────────────────────
  L.on('POST', 'pair', ({ body }) => db.run(['accounts', 'guard', 'tags'], 'readwrite', async tx => {
    const uid = typeof body.zaloUserId === 'string' ? body.zaloUserId : ''
    if (!uid) return no(400, 'VALIDATION_ERROR')
    const old = await db.get(tx, 'accounts', uid), guard = await db.get(tx, 'guard', uid)
    if (guard?.wiping) return no(409, 'PURGE_IN_PROGRESS')
    const row = { uid, channelId: crypto.randomUUID(), historyEpoch: crypto.randomUUID(), startedAt: Date.now(), lastListAt: 0, share: { choice: 'dong-y', version: 1 }, lastBackupAt: 0, settings: { senderName: '', shortcutsOn: true },
      ...old, name: typeof body.displayName === 'string' && body.displayName ? body.displayName.slice(0, 200) : old?.name || 'Tài khoản Zalo', token: `${crypto.randomUUID()}${crypto.randomUUID()}`, started: true }
    await db.put(tx, 'accounts', row)
    if (!guard) await db.put(tx, 'guard', { uid, hiddenVersion: 0, hiddenHash: '', hiding: false, haltReason: null, haltSeq: 0, wiping: false })
    await systemTag(tx, uid)
    return ok({ deviceToken: row.token, channelId: row.channelId, historyEpoch: row.historyEpoch })
  }), true)
  L.on('POST', 'heartbeat', ({ account, body }) => L.as(account, [], 'readwrite', async (tx, row) => {
    if (typeof body.displayName === 'string' && body.displayName && body.displayName !== row.name) await db.put(tx, 'accounts', { ...row, name: body.displayName.slice(0, 200) })
    return ok({ active: true, people: row.share })
  }))
  L.on('PUT', 'profile', () => ok())
  L.on('POST', 'send/poll', () => ok({ off: true }))

  // ── Danh sách chat ────────────────────────────────────────────────────────
  /** Trả đủ cả khi chưa có danh sách ẩn: phần nền giữ lại rồi lọc khi danh sách tới. Từ chối ở đây thì lần lưu sau bỏ chọn gần hết chat. */
  L.on('GET', 'chats', ({ account, uid }) => L.as(account, ['chats'], 'readonly', async tx => ok((await db.all(tx, 'chats', uid)).filter(chat => chat.selected).map(({ threadId, isGroup, name }) => ({ threadId, isGroup, name })))))
  L.on('PUT', 'chats', ({ account, uid, body }) => L.guardedAs(account, ['chats', ...PERSONAL], 'readwrite', async (tx, isHidden) => {
    const C = globalThis.ZaloExtensionCore
    const old = new Map((await db.all(tx, 'chats', uid)).map(chat => [chat.key, chat])), listed = new Set()
    for (const chat of Array.isArray(body.chats) ? body.chats : []) {
      if (typeof chat?.threadId !== 'string' || !chat.threadId || isHidden(chat)) continue
      const { threadId } = chat, isGroup = !!chat.isGroup, key = C.chatKey({ threadId, isGroup }), before = old.get(key)
      const name = realName(chat.name, threadId) || before?.name || threadId
      listed.add(key)
      if (!before?.selected || before.name !== name) await db.put(tx, 'chats', { uid, key, threadId, isGroup, name, selected: true })
      if (!isGroup) await L.ensureCustomer(tx, uid, threadId, name)
    }
    for (const chat of old.values()) if (chat.selected && !listed.has(chat.key)) await db.put(tx, 'chats', { ...chat, selected: false })
    return ok()
  }))

  // ── Tin ───────────────────────────────────────────────────────────────────
  L.on('POST', 'messages', ({ account, uid, body }) => {
    const C = globalThis.ZaloExtensionCore, sent = Array.isArray(body.messages) ? body.messages : []
    return L.guardedAs(account, ['chats', 'messages'], 'readwrite', async (tx, isHidden) => {
      const chosen = new Map(), out = []
      for (const item of sent) {
        // Đúng một dòng cho mỗi tin gửi lên: thiếu thì phần nền gửi lại tin đó mãi.
        const answer = status => out.push({ messageId: item?.messageId, type: item?.type, status })
        const message = C.pickMessage(item)
        if (!message || isHidden(message)) { answer('invalid'); continue }
        const chatKey = C.chatKey(message)
        if (!chosen.has(chatKey)) chosen.set(chatKey, !!(await db.get(tx, 'chats', [uid, chatKey]))?.selected)
        if (!chosen.get(chatKey)) { answer('not-selected'); continue }
        const before = await db.get(tx, 'messages', [uid, chatKey, message.messageId])
        if (message.type !== 'recall') {
          if (before) { answer('duplicate'); continue } // gồm cả tin gốc tới sau lệnh thu hồi: nội dung không hiện lại
          await db.put(tx, 'messages', { ...message, uid, chatKey, recalled: false })
        } else if (before?.recalled) { answer('duplicate'); continue } else await db.put(tx, 'messages', { ...message, ...before, uid, chatKey, type: 'message', text: '', attachments: [], recalled: true })
        answer('accepted')
      }
      return ok(out)
    })
  })

  // ── Danh sách bạn ─────────────────────────────────────────────────────────
  L.on('PUT', 'people/friends', ({ account, uid, body }) => L.guardedAs(account, ['people', 'calls'], 'readwrite', async (tx, isHidden, row) => {
    if (!Array.isArray(body.people)) return no(400, 'VALIDATION_ERROR')
    if (body.version !== row.share.version) return no(409, 'CHUA_DONG_Y', row.share)
    // Hạn của giấy phép chỉ để phát lời gọi: danh sách tới muộn vẫn là danh sách của lượt đó.
    const call = typeof body.nonce === 'string' ? await db.get(tx, 'calls', [uid, body.nonce]) : null
    if (call?.kind !== 'contact-list' || call.grantedAt < row.startedAt) return no(410, 'GIAY_PHEP_HET')
    if (call.grantedAt > (row.lastListAt || 0)) {
      await db.remove(tx, 'people', db.rangeOf(uid))
      for (const person of body.people.slice(0, 5000)) if (typeof person?.id === 'string' && person.id && !isHidden(person.id)) await db.put(tx, 'people', { uid, id: person.id, name: typeof person.name === 'string' ? person.name.slice(0, 200) : '', avatar: typeof person.avatar === 'string' ? person.avatar : '' })
      await db.put(tx, 'accounts', { ...row, lastListAt: call.grantedAt })
    }
    return ok({ count: await db.wait(tx.objectStore('people').count(db.rangeOf(uid))) })
  }))

  // ── Chat ẩn và xoá ────────────────────────────────────────────────────────
  /** Khách của chat bị ẩn: còn số thì giữ thứ người dùng tự nhập, không có số thì bỏ hẳn (null). */
  L.stripHidden = customer => {
    if (!customer.phoneE164) return null
    const { threadId: _thread, ...rest } = customer
    return { ...rest, zaloName: '' }
  }
  const dropBy = (tx, store, uid, customerId) => db.walk(tx.objectStore(store).index('byCustomer').openCursor(IDBKeyRange.only([uid, customerId])), cursor => { cursor.delete(); cursor.continue() })
  L.dropBy = dropBy
  const hashOf = async hidden => [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(JSON.stringify([...hidden].sort()))))].map(byte => byte.toString(16).padStart(2, '0')).join('')
  /** Chỉ được gọi khi đang giữ khoá đã đọc `hidden`, để không lượt nào cầm tập cũ mà tắt cờ của lượt mới. */
  L.purgeHidden = async (uid, hidden) => {
    const hiddenHash = await hashOf(hidden)
    await db.run(['chats', 'messages', 'people', 'customers', 'notes', 'reminders', 'logs', 'guard'], 'readwrite', async tx => {
      const isHidden = db.hiddenTest(hidden), guard = await db.get(tx, 'guard', uid)
      if (!guard) return // chưa từng bắt đầu: chưa có gì để dọn
      const ofKey = key => isHidden({ isGroup: key.startsWith('group:'), threadId: key.slice(key.indexOf(':') + 1) })
      for (const chat of await db.all(tx, 'chats', uid)) if (isHidden(chat)) await db.remove(tx, 'chats', [uid, chat.key])
      const gone = []
      await db.walk(tx.objectStore('messages').openKeyCursor(db.rangeOf(uid)), cursor => {
        const key = cursor.primaryKey[1]
        if (ofKey(key)) gone.push(key)
        cursor.continue([uid, key, []]) // nhảy tới chat kế tiếp
      })
      for (const key of gone) await db.remove(tx, 'messages', db.rangeOf(uid, key))
      for (const person of await db.all(tx, 'people', uid)) if (isHidden(person.id)) await db.remove(tx, 'people', [uid, person.id])
      for (const customer of await db.all(tx, 'customers', uid)) {
        if (!customer.threadId || !isHidden(customer.threadId)) continue
        const kept = L.stripHidden(customer)
        await dropBy(tx, 'logs', uid, customer.id)
        if (kept) { await db.put(tx, 'customers', kept); continue }
        for (const store of ['notes', 'reminders']) await dropBy(tx, store, uid, customer.id)
        await db.remove(tx, 'customers', [uid, customer.id])
      }
      await db.put(tx, 'guard', { ...guard, hiding: false, hiddenHash, hiddenVersion: guard.hiddenVersion + (guard.hiddenHash === hiddenHash ? 0 : 1) })
    })
  }
  L.wipe = uid => db.run(Object.keys(db.TABLES).filter(name => name !== 'calls'), 'readwrite', async tx => {
    for (const [name, { key }] of Object.entries(db.TABLES)) if (!db.KEPT.includes(name)) await db.remove(tx, name, key === 'uid' ? uid : db.rangeOf(uid))
    const guard = await db.get(tx, 'guard', uid)
    if (guard) await db.put(tx, 'guard', { ...guard, wiping: false })
  })
})()
