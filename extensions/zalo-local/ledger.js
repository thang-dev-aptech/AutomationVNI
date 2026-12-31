'use strict'
// Sổ lời gọi đọc Zalo trong máy: cùng luật với CRM thật (EfZaloPersonalStore.ActiveCalls), bỏ phần nhiều máy và kết bạn.
;(() => {
  const SECOND = 1000, HOUR = 3600 * SECOND, DAY = 24 * HOUR
  const TTL = 10 * SECOND, SLACK = 5 * SECOND, OPEN_AFTER = SLACK + 60 * SECOND, SPACING = 15 * SECOND, KEEP = 48 * HOUR
  const HOUR_LIMIT = 60, DAY_LIMIT = 200
  /** Loại được nhận; số là trần riêng mỗi ngày. */
  const KINDS = { 'group-history': 0, 'group-names': 0, 'group-members': 60, 'contact-list': 5, 'group-list': 5, 'old-messages': 30 }
  const OUTCOMES = ['not-sent', 'done', 'zalo-error', 'unknown']
  const quiet = kind => globalThis.ZaloExtensionCore.QUIET_TASKS.has(kind)
  /** 0 giờ Việt Nam gần nhất, không sau `at`. */
  const midnight = at => Math.floor((at + 7 * HOUR) / DAY) * DAY - 7 * HOUR
  const latest = calls => calls.reduce((best, call) => !best || call.grantedAt > best.grantedAt ? call : best, null)

  /** `halt`: { haltReason, haltSeq }. Hàm thuần. */
  const settle = ({ call, halt, outcome, errorCode = null }) => {
    if (!call) return { status: 404, call: null, halt }
    if (call.outcome) return { status: call.outcome === outcome ? 200 : 409, call, halt }
    const reason = quiet(call.kind) ? null : outcome === 'zalo-error' ? (Number.isSafeInteger(errorCode) ? `loi-zalo-${errorCode}` : 'loi-zalo') : outcome === 'unknown' ? 'khong-ro-ket-qua' : null
    return { status: 200, call: { ...call, outcome, errorCode: Number.isSafeInteger(errorCode) ? errorCode : null }, halt: reason ? { haltReason: reason, haltSeq: (halt.haltSeq || 0) + 1 } : halt }
  }

  /** `calls`: mọi dòng của tài khoản trong 48 giờ. `expire`: lượt bỏ dở vừa chốt, phải ghi kể cả khi bị từ chối. Hàm thuần. */
  const decide = ({ calls, halt, kind, nonce, now }) => {
    let expire, rows = calls, left = halt
    const no = (reason, retryAfterMs = null) => ({ ok: false, reason, retryAfterMs: retryAfterMs === null ? null : Math.ceil(retryAfterMs), halt: left, ...(expire ? { expire } : {}) })
    if (left.haltReason) return no('dung-an-toan')
    const open = latest(calls.filter(call => !call.outcome))
    if (open) {
      if (now < open.notAfter + OPEN_AFTER) return no('dang-co-luot', open.notAfter + OPEN_AFTER - now)
      const closed = settle({ call: open, halt: left, outcome: 'unknown' })
      expire = closed.call; left = closed.halt
      rows = calls.map(call => call === open ? expire : call)
      if (left.haltReason) return no('dung-an-toan')
    }
    const last = latest(rows)
    if (last) {
      const next = Math.max(last.grantedAt + SPACING, last.notAfter + SLACK)
      if (now < next) return no('qua-som', next - now)
    }
    const ends = rows.map(call => call.notAfter).sort((a, b) => b - a)
    if (ends.length >= HOUR_LIMIT && ends[HOUR_LIMIT - 1] >= now - HOUR - SLACK) return no('het-han-gio', ends[HOUR_LIMIT - 1] + SLACK + HOUR - now + 1)
    const today = midnight(now), tomorrow = today + DAY, untilTomorrow = tomorrow + SECOND - now
    if (now + TTL + SLACK > tomorrow) return no('qua-som', untilTomorrow)
    const inDay = rows.filter(call => call.notAfter >= today - SLACK)
    if (inDay.length >= DAY_LIMIT || (KINDS[kind] && inDay.filter(call => call.kind === kind).length >= KINDS[kind])) return no('het-han-ngay', untilTomorrow)
    if (rows.some(call => call.nonce === nonce)) return no('da-dung')
    return { ok: true, notAfter: now + TTL, halt: left, ...(expire ? { expire } : {}) }
  }
  const api = { decide, settle, KINDS, OUTCOMES, KEEP, TTL }
  globalThis.ZaloLedger = api
  const L = globalThis.ZaloLocal
  if (!L?.on) return // chỉ có hai hàm thuần khi chạy trong test Node

  const { db } = L
  const ok = (data = null) => ({ status: 200, data })
  const no = (status, errorCode, data = null) => ({ status, data, errorCode })
  const STORES = ['calls', 'guard']
  const haltOf = guard => ({ haltReason: guard?.haltReason || null, haltSeq: guard?.haltSeq || 0 })
  const setHalt = async (tx, uid, guard, halt) => { if (halt.haltReason !== guard.haltReason || halt.haltSeq !== guard.haltSeq) await db.put(tx, 'guard', { ...guard, uid, haltReason: halt.haltReason, haltSeq: halt.haltSeq }) }
  const record = (account, nonce, outcome, errorCode) => L.as(account, STORES, 'readwrite', async tx => {
    const guard = await db.get(tx, 'guard', account.uid), before = await db.get(tx, 'calls', [account.uid, nonce])
    const out = settle({ call: before, halt: haltOf(guard), outcome, errorCode })
    if (out.call && out.call !== before) await db.put(tx, 'calls', out.call)
    await setHalt(tx, account.uid, guard, out.halt)
    return out
  })

  L.on('POST', 'active-calls', async ({ account, uid, body }) => {
    const { kind, nonce } = body
    if (!Object.hasOwn(KINDS, kind) || typeof nonce !== 'string' || !nonce) return no(400, 'VALIDATION_ERROR')
    const now = Date.now()
    const out = await L.as(account, STORES, 'readwrite', async tx => {
      const guard = await db.get(tx, 'guard', uid)
      const answer = decide({ calls: await db.all(tx, 'calls', uid), halt: haltOf(guard), kind, nonce, now })
      if (answer.expire) await db.put(tx, 'calls', answer.expire)
      await setHalt(tx, uid, guard, answer.halt)
      if (!answer.ok) return answer
      await db.put(tx, 'calls', { uid, nonce, kind, grantedAt: now, notAfter: answer.notAfter, outcome: null, errorCode: null })
      await db.walk(tx.objectStore('calls').index('byGranted').openCursor(IDBKeyRange.bound([uid], [uid, now - KEEP], false, true)), cursor => { cursor.delete(); cursor.continue() })
      return answer
    })
    if (!out.ok) return no(409, 'ACTIVE_CALL_REFUSED', { reason: out.reason, retryAfterMs: out.retryAfterMs, ...out.halt })
    const ttlMs = Math.max(0, out.notAfter - Date.now())
    // Ghi đĩa quá chậm: phần nền sẽ không phát, nên chốt luôn, kẻo lượt bị coi là không rõ kết quả rồi dừng an toàn nhầm.
    if (ttlMs < SECOND) await record(account, nonce, 'not-sent')
    return ok({ ttlMs })
  })
  L.on('POST', 'active-calls/result', async ({ account, body }) => {
    if (typeof body.nonce !== 'string' || !OUTCOMES.includes(body.outcome)) return no(400, 'VALIDATION_ERROR')
    const { status, halt } = await record(account, body.nonce, body.outcome, body.errorCode)
    return status === 200 ? ok(halt) : status === 404 ? no(404, 'NOT_FOUND') : no(409, 'ACTIVE_CALL_DA_CO_KET_QUA', { reason: 'da-co-ket-qua', ...halt })
  })
  L.on('GET', 'active-calls/state', ({ account, uid }) => L.as(account, ['guard'], 'readonly', async tx => ok({ channelId: account.channelId, deviceId: account.channelId, ...haltOf(await db.get(tx, 'guard', uid)), haltEffectiveAt: null, handoffDone: true, quietUntil: null, friend: null })))
  L.on('POST', 'active-calls/handoff', ({ account, uid, body }) => L.as(account, ['guard'], 'readwrite', async tx => {
    const guard = await db.get(tx, 'guard', uid)
    let halt = haltOf(guard)
    if (!halt.haltReason && typeof body.haltReason === 'string' && body.haltReason) halt = { haltReason: body.haltReason.slice(0, 40), haltSeq: halt.haltSeq + 1 }
    await setHalt(tx, uid, guard, halt)
    return ok({ ...halt, handoffDone: true, quietUntil: null })
  }))
  L.on('POST', 'active-calls/halt/clear', ({ account, uid, body }) => L.as(account, ['guard'], 'readwrite', async tx => {
    const guard = await db.get(tx, 'guard', uid), halt = haltOf(guard)
    if (!halt.haltReason) return no(409, 'ACTIVE_CALL_KHONG_DUNG', { reason: 'khong-dung' })
    if (body.haltSeq !== halt.haltSeq) return no(409, 'ACTIVE_CALL_DUNG_MOI', { reason: 'dung-moi', ...halt })
    await setHalt(tx, uid, guard, { haltReason: null, haltSeq: halt.haltSeq })
    return ok({ cleared: true })
  }))
})()
