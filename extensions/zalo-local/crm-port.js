'use strict'
importScripts('db.js', 'tables.js', 'chats.js', 'ledger.js', 'customers.js', 'replies.js', 'measured.js')
// Thay cổng CRM của bản dùng chung: mọi thứ nằm trong máy, không có lời gọi mạng nào.
;(() => {
  const L = globalThis.ZaloLocal, { db } = L
  const ORIGIN = 'https://zalo-local.invalid', PREFIX = '/api/zalo-personal/', BACKUP_EVERY = 7 * 24 * 3600000
  let deps = null
  L.hiddenOf = uid => deps.hiddenSet(uid)
  const guardOf = uid => db.run(['guard'], 'readonly', tx => db.get(tx, 'guard', uid))
  const accountRow = uid => db.run(['accounts'], 'readonly', tx => db.get(tx, 'accounts', uid))
  const patch = (store, uid, change) => db.run([store], 'readwrite', async tx => { const row = await db.get(tx, store, uid); if (row) await db.put(tx, store, { ...row, ...change }) })

  // ── Một chỗ đổi phiên ─────────────────────────────────────────────────────
  const halt = uid => patch('accounts', uid, { token: null, started: false })
  const finishWipe = async uid => {
    if ((await deps.load()).pairedUid === uid) await deps.disconnect()
    await halt(uid)
    await deps.forget(uid)
    await L.wipe(uid)
  }
  const authorize = async state => {
    const { panelAuth } = await chrome.storage.session.get('panelAuth')
    if (panelAuth?.token !== state.deviceToken) await deps.setPanelAuth({ token: state.deviceToken, expiresAt: Number.MAX_SAFE_INTEGER, issuedAt: state.pairedAt, origin: ORIGIN })
  }
  /** Gọi khi đang giữ `locked`. Kho riêng dọn sau cùng vì chính nó tắt cờ `hiding`: chết giữa chừng thì lần nạp sau làm lại cả hai. */
  const purge = async (uid, hidden) => {
    await deps.dropHistoryOf(uid, hidden)
    await L.purgeHidden(uid, hidden)
  }
  const settle = async want => {
    for (const row of await db.run(['guard'], 'readonly', tx => db.wait(tx.objectStore('guard').getAll()))) if (row.wiping) await finishWipe(row.uid)
    if (want) {
      const state = await deps.load()
      if (!want.uid || want.uid !== state.observed?.uid) return { ok: false, error: 'account-changed' }
      if (want.act === 'wipe') { await patch('guard', want.uid, { wiping: true }); await finishWipe(want.uid) }
      if (want.act === 'stop') { if (state.deviceToken && state.pairedUid === want.uid) await deps.disconnect(); await halt(want.uid) }
    }
    // Tài khoản có thể đổi trong lúc chờ: mỗi vòng đọc lại từ đầu, và ý định "bắt đầu" chỉ áp cho đúng tài khoản đã bấm.
    for (let round = 0; round < 8; round++) {
      const state = await deps.load(), uid = state.observed?.uid || ''
      if (!uid) break
      if (state.deviceToken && state.pairedUid !== uid) { await deps.disconnect(); await deps.save({ chatDirectory: [] }); continue }
      if (state.deviceToken) { await authorize(state); await deps.withHidden(uid, hidden => purge(uid, hidden)); break }
      if (!(want?.act === 'start' && want.uid === uid) && !(await accountRow(uid))?.started) break
      const { ok, errorCode } = await deps.pair({ origin: ORIGIN, pairToken: 'local', verifier: 'local', confirmNew: false, expectUid: uid })
      if (!ok && errorCode !== 'account-changed') return { ok: false, error: errorCode || 'unexpected' }
    }
    deps.announce()
    L.repliesChanged(deps)
    return { ok: true }
  }
  let chain = Promise.resolve()
  /** Mọi lượt nối đuôi nhau. Không gọi từ trong `locked`. */
  L.reconcile = (given, want) => {
    deps = given
    const run = chain.then(() => settle(want))
    chain = run.catch(() => {})
    return run
  }

  const sessionOf = async state => state.deviceToken && state.observed?.uid === state.pairedUid ? `${state.pairGen}.${(await guardOf(state.pairedUid))?.hiddenVersion || 0}` : ''

  // ── Tin từ trang riêng ────────────────────────────────────────────────────
  const REFUSED = ['need-start', 'hidden-unknown', 'not-found', 'invalid', 'duplicate-phone', 'duplicate-shortcut', 'in-use']
  L.op('wipe', async ({ deps: given, message }) => { const out = await L.reconcile(given, { act: 'wipe', uid: message.uid }); if (!out.ok) throw db.refuse(out.error); return {} }, { anyHidden: true, anyAccount: true })
  /** Phiên được so trước và sau khi đọc kho: đổi tài khoản hay vừa ẩn một chat thì câu trả lời đang dựng bị bỏ. */
  const pageAnswer = async (given, message) => {
    const { run, anyHidden, anyAccount } = L.ops.get(message.op)
    const state = await given.load(), session = await sessionOf(state)
    const no = (error, now = session) => ({ ok: false, session: now, error })
    if (message.op !== 'overview' && (message.session || '') !== session) return no('account-changed')
    if (!session && !anyAccount) return no('need-start')
    const known = async () => anyHidden || await given.hiddenKnown()
    if (!await known()) return no('hidden-unknown')
    try {
      const data = await run({ deps: given, message, uid: state.pairedUid, account: anyAccount ? null : await L.accountOf(state.deviceToken) || (() => { throw db.refuse('need-start') })() })
      const now = await sessionOf(await given.load())
      if (anyAccount) return { ok: true, session: now, data }
      return now !== session ? no('account-changed', now) : await known() ? { ok: true, session, data } : no('hidden-unknown')
    } catch (error) {
      const now = await sessionOf(await given.load())
      return no(now !== session || ['gone', 'account-changed'].includes(error?.code) ? 'account-changed' : REFUSED.includes(error?.code) ? error.code : 'unexpected', now)
    }
  }

  // ── Gõ tắt trong trang Zalo ───────────────────────────────────────────────
  /** Báo mọi tab Zalo hỏi lại danh sách mẫu. */
  L.repliesChanged = async () => {
    for (const tab of await chrome.tabs.query({ url: ZALO_URLS }).catch(() => [])) chrome.tabs.sendMessage(tab.id, { type: 'shortcuts-changed' }, { frameId: 0 }).catch(() => {})
  }
  /** Tài khoản được gõ tắt trong tab này, hoặc null. `uid` là tài khoản trang đang mở, có thể đã khác tài khoản phần nền biết. */
  const typist = async (given, tabId, uid) => {
    const state = await given.load()
    if (!uid || !state.deviceToken || state.pairedUid !== uid || state.observed?.uid !== uid) return null
    const { pageBlocked = {} } = await chrome.storage.session.get('pageBlocked')
    const account = pageBlocked[tabId] ? null : await L.accountOf(state.deviceToken)
    return account?.uid === uid && account.started && account.settings.shortcutsOn ? account : null
  }
  /** Tên khách của chat cá nhân, chỉ khi phần nền và trang cùng thấy đúng một chat đang mở; còn lại là chuỗi rỗng để dùng chữ thay thế. */
  const nameIn = async (given, tabId, account, chat) => {
    const same = async () => { const open = await given.openChat(tabId); return !!open && open.threadId === chat.threadId && open.isGroup === false }
    if (!chat || chat.isGroup !== false || typeof chat.threadId !== 'string' || !await same()) return ''
    const name = await L.guardedAs(account, ['customers'], 'readonly', async (tx, isHidden) => isHidden(chat.threadId) ? '' : L.nameOf((await db.by(tx, 'customers', 'byThread', account.uid, chat.threadId))[0]))
    return await same() ? name : ''
  }
  const shortcuts = {
    'shortcut-list': async (given, tabId, { uid }) => {
      const off = { on: false, items: [] }, account = await typist(given, tabId, uid)
      if (!account) return off
      const items = (await L.as(account, ['replies'], 'readonly', tx => L.listReplies(tx, uid))).filter(reply => reply.shortcut).map(({ id, shortcut, title }) => ({ id, code: shortcut, title }))
      return await typist(given, tabId, uid) ? { on: true, items } : off
    },
    'shortcut-fill': async (given, tabId, { id, uid, chat }) => {
      const account = await typist(given, tabId, uid)
      if (!account) return { ok: false }
      const customerName = await nameIn(given, tabId, account, chat).catch(() => '')
      const reply = (await L.as(account, ['replies'], 'readonly', tx => L.listReplies(tx, uid))).find(row => row.id === id)
      if (!reply || !await typist(given, tabId, uid)) return { ok: false }
      const { staffName, channelName } = L.who(account)
      return { ok: true, text: globalThis.ZaloExtensionCore.expandQuickReply(reply.content, { customerName, employeeName: staffName, channelName, fallback: reply.fallback }) }
    },
    'shortcut-report': async (given, tabId, message) => {
      const out = await L.measured(tabId, message)
      if (out.changed) given.announce()
      return { ok: true }
    },
  }
  const answer = ({ status, data = null, errorCode = null }) => new Response(JSON.stringify({ success: status >= 200 && status < 300, data, message: '', errorCode }), { status, headers: { 'Content-Type': 'application/json' } })

  globalThis.ZaloCrmPort = {
    pages: ['customers', 'replies', 'reminders', 'export', 'excel', 'backup', 'settings'],
    fetch: async (url, init = {}) => {
      const { pathname, searchParams } = new URL(url), headers = new Headers(init.headers)
      const account = await L.accountOf((headers.get('Authorization') || '').replace(/^Bearer /, ''))
      if (init.signal?.aborted) throw new DOMException('Aborted', 'AbortError')
      return answer(await L.route(init.method || 'GET', pathname.startsWith(PREFIX) ? pathname.slice(PREFIX.length) : '', searchParams, init.body ? JSON.parse(init.body) : null, account))
    },
    pageUrl: (_origin, path) => chrome.runtime.getURL(`manage.html#${path.replace(/^\//, '')}`),
    start: (given, uid) => L.reconcile(given, { act: 'start', uid }),
    stop: (given, uid) => L.reconcile(given, { act: 'stop', uid }),
    account: async (_uid, given) => { given.announce(); await L.reconcile(given) }, // báo trước: màn hình bỏ dữ liệu của tài khoản cũ ngay
    visible: async (state, knowsHidden) => {
      const uid = state.observed?.uid || '', row = uid ? await accountRow(uid) : null
      // Đã biết chat nào đang ẩn, từ một tab Zalo đang mở. Chưa biết thì màn hình phải bỏ thứ đang hiện.
      const known = knowsHidden && !(uid && (await guardOf(uid))?.hiding)
      const shown = { account: uid, session: await sessionOf(state), known, backupLate: !!row?.started && Date.now() - Math.max(row.lastBackupAt || 0, row.startedAt) > BACKUP_EVERY }
      if (state.deviceToken && uid !== state.pairedUid) return { observed: state.observed, shown }
      if (await L.composerGone()) shown.replyNotice = 'Không thấy ô soạn tin của Zalo. Hãy dùng nút Chép.'
      if (!known) return { ...state, selectedChats: [], chatDirectory: [], shown }
      return { ...state, shown }
    },
    wake: given => L.reconcile(given),
    accepts: async (uid, startedOnly = false) => {
      if (!uid || !(await accountRow(uid))?.started) return false
      if (startedOnly) return true
      const { observed, deviceToken, pairedUid } = await deps.load()
      return uid === observed?.uid && (!deviceToken || uid === pairedUid)
    },
    /** Tab chưa rõ tài khoản có thể là tài khoản cũ trả lời chậm: không bảo nó báo lại, kẻo nó giành phiên. */
    replays: (tabUid, observedUid) => !!tabUid && tabUid === observedUid,
    session: sessionOf,
    hiding: uid => patch('guard', uid, { hiding: true }),
    hidden: (uid, hidden) => uid ? purge(uid, hidden) : undefined,
    page: (message, given) => message?.type === 'local' && L.ops.has(message.op) ? pageAnswer(given, message) : undefined,
    tab: (message, sender, given) => Object.hasOwn(shortcuts, message?.type) ? shortcuts[message.type](given, sender.tab.id, message).catch(() => ({ ok: false, on: false, items: [] })) : undefined,
    report: async () => ({ doLuong: await L.measures() }),
  }
})()
