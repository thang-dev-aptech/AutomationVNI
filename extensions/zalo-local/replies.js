'use strict'
// Tin mẫu và phần Kết bạn chưa có ở bản này.
;(() => {
  const L = globalThis.ZaloLocal, { db } = L
  const ok = (data = null) => ({ status: 200, data })
  const publicOf = ({ id, title, content, fallback, shortcut }) => ({ id, title, content, fallback, shortcut: shortcut || '' })
  const listOf = async (tx, uid) => (await db.all(tx, 'replies', uid)).map(publicOf).sort((a, b) => a.title.localeCompare(b.title, 'vi'))
  L.listReplies = listOf
  L.FALLBACK = 'bạn'

  L.op('replies.list', ({ account, uid }) => L.as(account, ['replies'], 'readonly', tx => listOf(tx, uid)), { anyHidden: true })
  L.op('replies.save', ({ account, uid, message, deps }) => L.as(account, ['replies'], 'readwrite', async tx => {
    const [title, content, fallback, shortcut] = [message.title, message.content, message.fallback, message.shortcut].map(value => typeof value === 'string' ? value.trim() : '')
    const code = shortcut.toLowerCase().replace(/^\//, '')
    if (!title || title.length > 200 || !content || content.length > 4000 || fallback.length > 50 || (code && !/^[a-z0-9]{1,20}$/.test(code))) throw db.refuse('invalid')
    const old = message.id ? await db.get(tx, 'replies', [uid, String(message.id)]) : null
    if (message.id && !old) throw db.refuse('not-found')
    if (code && (await db.by(tx, 'replies', 'byShortcut', uid, code)).some(reply => reply.id !== old?.id)) throw db.refuse('duplicate-shortcut')
    const { shortcut: _old, ...kept } = old || { uid, id: crypto.randomUUID(), createdAt: Date.now() }
    const reply = { ...kept, title, content, fallback: fallback || L.FALLBACK, ...(code ? { shortcut: code } : {}) } // mã trống thì không có trường, để chỉ mục duy nhất bỏ qua
    await db.put(tx, 'replies', reply)
    return { id: reply.id }
  }).then(out => { L.repliesChanged?.(deps); return out }), { anyHidden: true })
  L.op('replies.delete', ({ account, uid, message, deps }) => L.as(account, ['replies'], 'readwrite', async tx => {
    if (!await db.get(tx, 'replies', [uid, String(message.id)])) throw db.refuse('not-found')
    await db.remove(tx, 'replies', [uid, String(message.id)])
    return {}
  }).then(out => { L.repliesChanged?.(deps); return out }), { anyHidden: true })

  L.on('GET', 'panel/quick-replies', ({ account, uid }) => L.as(account, ['replies'], 'readonly', async tx => ok(await listOf(tx, uid))))

  // Mời kết bạn sẽ có ở phần 2: màn Thành viên nhóm vẫn xem được, không mời được.
  L.on('POST', 'panel/friend-invites/member-states', () => ok({ items: [] }))
  L.on('GET', 'panel/friend-invites/batches/current', ({ account, uid }) => L.as(account, [], 'readonly', (_tx, row) => ok({ mode: 'Off', remainingToday: 0, batch: null, canImport: false, staffId: uid, ...L.who(row) })))
  L.on('GET', /^panel\/friend-invites\//, () => ({ status: 409, data: null, errorCode: 'FRIEND_INVITE_OFF' }))
  L.on('POST', /^panel\/friend-invites\//, () => ({ status: 409, data: null, errorCode: 'FRIEND_INVITE_OFF' }))
})()
