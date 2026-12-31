// Dụng cụ dùng chung cho test Chromium 1.4.0: CRM giả (sổ lời gọi chủ động theo hợp đồng backend thật), Zalo giả (đăng nhập, danh sách ẩn,
// getrecentv2/getoldv2/getmg-v2 mã hoá AES) và trình duyệt thật nạp tiện ích. Không gọi Zalo hay CRM thật: mọi địa chỉ là 127.0.0.1.
import assert from 'node:assert/strict'
import http from 'node:http'
import { spawn } from 'node:child_process'
import { createCipheriv, createDecipheriv, createHash, randomBytes, randomUUID, webcrypto } from 'node:crypto'
import { cpSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import zlib from 'node:zlib'
import { fileURLToPath } from 'node:url'
import { DEV_KEY } from '../scripts/build-extension.mjs'
import { buildLocal, LOCAL_KEY } from '../../zalo-local/build.mjs'

export const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
export const SECRETS = { sessionKey: randomBytes(32), imei: 'IMEI-SECRET-MARKER-98765' }
const KEY_TEXT = SECRETS.sessionKey.toString('base64')
export const secretMarkers = () => [KEY_TEXT, SECRETS.imei]

const seal = (key, object) => { const c = createCipheriv('aes-256-cbc', key, Buffer.alloc(16)); return Buffer.concat([c.update(typeof object === 'string' ? object : JSON.stringify(object), 'utf8'), c.final()]).toString('base64') }
const open = (key, text) => { const d = createDecipheriv('aes-256-cbc', key, Buffer.alloc(16)); return Buffer.concat([d.update(text, 'base64'), d.final()]).toString('utf8') }
const CORS = { 'access-control-allow-origin': '*', 'access-control-allow-headers': 'authorization,content-type,x-zalo-panel-token', 'access-control-allow-methods': 'GET,POST,PUT,DELETE,OPTIONS' }

/** CRM giả. Mô hình đủ để kiểm hành vi của tiện ích; các ràng buộc sâu (giờ, ngày, khoá hàng, migration) do test backend phủ. */
const createCrm = () => {
  const crm = {
    channels: new Map(), tokens: new Map(), log: [], grants: [], results: [], messages: [], accepted: [], handoffBodies: [], clears: [], reserveResponses: [], profiles: [], profileStatus: 200,
    down: false, holdChats: null, failMessages: 0, holdReserve: null, forceReserve: null, forceResult: null, dropResultResponse: false, failHandoff: false, holdHandoff: null, ttlMs: 10000, requireHandoffs: true,
    server: null, port: 0, pairTokens: createPairTokens(), panelGrants: createPairTokens(), panelTokens: new Set(), extId: '',
    panelStatus: 200, panelHold: null, panelHoldFor: null, panelChats: new Map(), panelTags: [], panelReplies: [], panelRepliesStatus: 200, panelTagStatus: 200,
    // Lượt kết bạn: batch { id, uid, status, items: [{ id, phone, status, peer, tries }] }; marks: người đã nhận hoặc có thể đã nhận lời mời.
    batch: null, marks: [], friendPanel: [], friendPanelReply: null, friendPanelAfter: null, staffId: randomUUID(), requestsPerDay: 30, holdResult: null, holdGrant: null, nextPhones: [], friendPeople: [], friendMode: 'On', memberStates: {}, noMembers: false, canImport: true, friendRequests: new Map(),
    // contactList: CRM đã có loại giấy phép 'contact-list' chưa (false: bản cũ, trả 400). zaloIds: mã khách -> mã Zalo mà CRM biết.
    contactList: false, zaloIds: {}, refuseKind: {}, // refuseKind: loại lời gọi -> lý do 409
    contactsPerDay: Infinity,
    // Đưa bạn bè lên CRM, theo ZaloPersonalPeopleController và EfZaloPersonalPeopleStore. Mặc định tắt: nhịp báo sống không có `people`
    // và `people/*` trả 404 như CRM bản cũ. fail / failShare / failFriends: mã lỗi trả thay (hoặc 'drop' = đứt kết nối), chưa xử lý gì.
    // holdShare, holdFriends: xử lý xong rồi mới giữ phản hồi.
    people: { enabled: false, delay: 0, fail: 0, failShare: 0, failFriends: 0, holdShare: null, holdFriends: null, lists: [], audit: [], gone: [] },
  }
  // ── Gửi tin từ CRM (1.17.0): send/poll, send/claim, send/result theo hợp đồng ZaloPersonalSendController. Mặc định tắt: 404 như CRM bản cũ.
  const sending = crm.send = {
    on: false, off: false, pollMs: 25000, gapMs: 3000, otherGapMs: 10000, lastClaim: null, claimStatus: 0, holdClaim: null, drop: { poll: 0, claim: 0 },
    attempts: [], claims: [], results: [], images: [], polls: [], refused: new Set(), lastClaimAt: 0, open: 0, maxOpen: 0, waiters: new Set(),
  }
  const wake = () => { for (const notify of [...sending.waiters]) notify() }
  /** Nhân viên bấm Gửi: lượt "chờ máy". */
  crm.press = ({ threadId, isGroup = false, text, photo = null }) => { // photo: { bytes, extension, width, height } (1.18.0)
    const attempt = { id: randomUUID(), threadId, isGroup, text, photo, clientId: String(1700000000000 + sending.attempts.length), status: 'waiting', nonce: null, pressedAt: Date.now(), doneAt: 0 }
    sending.attempts.push(attempt); wake()
    return attempt
  }
  // Như CRM thật: lượt đứng đầu cùng hội thoại với lượt nhận trước thì chờ 3 giây, khác hội thoại thì 10 giây; hàng trống tính mức 3 giây.
  const head = () => sending.attempts.find(a => a.status === 'waiting')
  const gapLeft = () => {
    const last = sending.lastClaim, next = head()
    if (!last) return 0
    const same = !next || (next.threadId === last.threadId && next.isGroup === last.isGroup)
    return Math.max(0, sending.lastClaimAt + (same ? sending.gapMs : sending.otherGapMs) - Date.now())
  }
  const workDelay = () => !head() || sending.attempts.some(a => a.status === 'claimed') ? null : gapLeft()
  // Phản hồi bị mất: đã có đầu trả lời rồi mới ngắt, nếu không Chrome tự phát lại ở tầng mạng.
  const loseResponse = res => { res.writeHead(200, { 'content-length': '999', ...CORS }); res.write('{'); setTimeout(() => res.socket?.destroy(), 50) }
  const sendRoute = async (req, res, path, body) => {
    if (!sending.on) return send(res, 404, null, 'NOT_FOUND')
    if (path === 'send/poll') {
      const poll = { at: Date.now(), busy: body.busy === true, endedAt: 0, work: false }
      sending.polls.push(poll); sending.open++; sending.maxOpen = Math.max(sending.maxOpen, sending.open)
      let gone = false
      const closed = () => { if (poll.endedAt) return; gone = true; poll.endedAt = Date.now(); sending.open--; wake() }
      res.on('close', closed)
      const reply = data => { if (gone) return; closed(); return send(res, 200, data) }
      if (sending.off) return reply({ work: false, off: true })
      const until = poll.at + sending.pollMs
      while (!gone && Date.now() < until) {
        const wait = poll.busy ? null : workDelay()
        if (wait === 0) {
          if (sending.drop.poll > 0) { sending.drop.poll--; closed(); return loseResponse(res) }
          poll.work = true
          return reply({ work: true, off: false })
        }
        await new Promise(resolve => {
          const timer = setTimeout(done, Math.max(1, Math.min(wait ?? until, until - Date.now())))
          function done() { clearTimeout(timer); sending.waiters.delete(done); resolve() }
          sending.waiters.add(done)
        })
      }
      return reply({ work: false, off: false })
    }
    if (path === 'send/claim') {
      const claim = { at: Date.now(), nonce: body.nonce, reply: '' }
      sending.claims.push(claim)
      const refuse = (reason, retryAfterMs = null) => { claim.reply = reason; return send(res, 409, { reason, retryAfterMs }, 'ZALO_SEND_REFUSED') }
      if (sending.claimStatus === 409) return refuse('qua-som', 5000)
      if (sending.claimStatus) { claim.reply = String(sending.claimStatus); return send(res, sending.claimStatus, null, 'TEST') }
      if (sending.refused.has(body.nonce) || sending.attempts.some(a => a.nonce === body.nonce)) return refuse('da-dung')
      const gap = gapLeft()
      if (gap > 0 || sending.attempts.some(a => a.status === 'claimed')) return refuse('qua-som', gap > 0 ? gap : 1000)
      const attempt = head()
      if (!attempt) return refuse('khong-co-viec')
      sending.lastClaimAt = Date.now(); sending.lastClaim = attempt; claim.reply = 'ok'
      Object.assign(attempt, { status: 'claimed', nonce: body.nonce, claimedAt: sending.lastClaimAt })
      if (sending.holdClaim) await sending.holdClaim // đã giao lượt, phản hồi còn trên đường
      if (sending.drop.claim > 0) { sending.drop.claim--; return loseResponse(res) }
      return send(res, 200, { attemptId: attempt.id, threadId: attempt.threadId, isGroup: attempt.isGroup, text: attempt.text, clientId: attempt.clientId, ttlMs: attempt.photo ? 80000 : crm.ttlMs,
        ...(attempt.photo ? { image: { extension: attempt.photo.extension, width: attempt.photo.width, height: attempt.photo.height, size: attempt.photo.bytes.length } } : {}) })
    }
    // Chỉ máy đang giữ lượt "đã nhận" lấy được ảnh.
    if (path === 'send/image') {
      const attempt = sending.attempts.find(a => a.nonce === body.nonce && a.status === 'claimed' && a.photo)
      sending.images.push({ at: Date.now(), nonce: body.nonce, ok: !!attempt })
      if (!attempt) return send(res, 404, null, 'NOT_FOUND')
      res.writeHead(200, { 'content-type': 'application/octet-stream', ...CORS }); return res.end(attempt.photo.bytes)
    }
    if (path === 'send/result') {
      sending.results.push({ at: Date.now(), ...body })
      const attempt = sending.attempts.find(a => a.nonce === body.nonce)
      if (!attempt) {
        if (body.outcome !== 'not-sent') return send(res, 404, null, 'NOT_FOUND')
        sending.refused.add(body.nonce); return send(res, 200, { accepted: true })
      }
      attempt.status = body.outcome; attempt.doneAt = Date.now(); wake()
      return send(res, 200, { accepted: true })
    }
    return send(res, 404, null, 'NOT_FOUND')
  }
  const channelOf = uid => { if (!crm.channels.has(uid)) crm.channels.set(uid, { uid, haltReason: null, haltSeq: 0, devices: new Map(), chats: [], calls: [], quietUntil: 0, share: { choice: 'chua-tra-loi', version: 0 }, friends: [], lastListAt: 0 }); return crm.channels.get(uid) }
  /** Đổi lựa chọn như CRM thật: tắt thì luôn được, luôn tăng phiên bản và xoá danh sách; bật thì phải đúng phiên bản. */
  const applyShare = (ch, agree, version) => {
    if (agree) {
      if (version !== ch.share.version) return false
      if (ch.share.choice === 'dong-y') return true
    }
    const before = ch.share.choice
    ch.share = { choice: agree ? 'dong-y' : 'tu-choi', version: ch.share.version + 1 }
    ch.shareAt = Date.now()
    if (!agree) ch.friends = []
    if (agree || before !== 'tu-choi') crm.people.audit.push({ uid: ch.uid, action: agree ? 'on' : 'off' })
    return true
  }
  /** Máy khác cùng tài khoản bấm công tắc. */
  crm.setShare = (uid, agree) => { const ch = channelOf(uid); applyShare(ch, agree, ch.share.version); return { ...ch.share } }
  const peopleRoute = async (req, res, path, body, ch, token) => {
    const options = crm.people
    if (!options.enabled) return send(res, 404, null, 'NOT_FOUND')
    if (options.delay) await delay(options.delay)
    const fail = options.fail || (path === 'people/share' ? options.failShare : options.failFriends)
    if (fail === 'drop') return req.socket.destroy()
    if (fail) return send(res, fail, null, `TEST_${fail}`)
    if (body?.zaloUserId !== ch.uid) return send(res, 403, null, 'FORBIDDEN')
    if (path === 'people/share') {
      const agree = body.choice === 'dong-y'
      if (!agree && body.choice !== 'tu-choi' || agree && !Number.isSafeInteger(body.version)) return send(res, 400, null, 'VALIDATION_ERROR')
      const done = applyShare(ch, agree, body.version), share = { ...ch.share }
      if (options.holdShare) await options.holdShare
      return done ? send(res, 200, share) : send(res, 409, share, 'LECH_PHIEN_BAN')
    }
    const rows = body.people, ids = new Set()
    if (!Number.isSafeInteger(body.version) || typeof body.nonce !== 'string' || !Array.isArray(rows) || rows.length > 5000
      || !rows.every(row => /^\d{1,30}$/.test(row?.id) && !ids.has(row.id) && ids.add(row.id) && (row.name == null || row.name.length <= 200 && !row.name.includes('\0')))) return send(res, 400, null, 'VALIDATION_ERROR')
    if (ch.share.choice !== 'dong-y' || ch.share.version !== body.version) return send(res, 409, { ...ch.share }, 'CHUA_DONG_Y')
    const call = ch.calls.find(c => c.nonce === body.nonce && c.token === token && c.kind === 'contact-list')
    // Như CRM thật: giấy phép cấp trước lần đổi lựa chọn gần nhất thì không còn giá trị.
    if (!call || call.grantedAt < ch.shareAt) { options.gone.push(body.nonce); return send(res, 410, null, 'GIAY_PHEP_HET') }
    if (call.grantedAt > ch.lastListAt) { ch.friends = rows; ch.lastListAt = call.grantedAt; options.lists.push({ uid: ch.uid, version: body.version, nonce: body.nonce, people: rows }) }
    const reply = { count: ch.friends.length }
    if (options.holdFriends) await options.holdFriends
    return send(res, 200, reply)
  }
  crm.channel = channelOf
  const send = (res, status, data, errorCode = null) => { res.writeHead(status, { 'content-type': 'application/json', ...CORS }); res.end(JSON.stringify({ success: status >= 200 && status < 300, data, message: '', errorCode })) }
  const reserveReply = (res, status, data, errorCode = null) => { crm.reserveResponses.push({ status, data }); return send(res, status, data, errorCode) }
  const setHalt = (ch, reason) => { if (crm.batch?.uid === ch.uid && crm.batch.status === 'running') { crm.batch.status = 'paused'; crm.batch.pauseReason = reason } if (ch.haltReason) return; ch.haltReason = reason; ch.haltSeq += 1 }
  crm.setHalt = (uid, reason) => setHalt(channelOf(uid), reason)
  crm.revoke = token => { const info = crm.tokens.get(token); if (info) { const dev = channelOf(info.uid).devices.get(token); dev.revoked = true; if (!dev.handoff) { setHalt(channelOf(info.uid), 'chua-ban-giao'); channelOf(info.uid).quietUntil = Date.now() + 65 * 60000 } } }
  const expireOpen = ch => { const open = ch.calls.find(c => !c.outcome); if (open && Date.now() > open.grantedAt + 10000 + 5000 + 30000 + 30000) { open.outcome = 'expired'; settleFriend(open, 'expired'); if (open.kind !== 'contact-list') setHalt(ch, 'khong-ro-ket-qua') } }
  // ── Kết bạn: bảng kết quả và nhịp H2 như backend (kế hoạch 22/12/2026, Task 2) ──
  const DONE = ['invited', 'friend', 'not_found', 'unavailable', 'unknown', 'cancelled']
  /** Nhân viên bấm Gửi cho các số này; dòng giữ đúng thứ tự. */
  crm.startFriends = (uid, phones, template = 'Chào bạn, trung tâm VNI đây ạ', people = []) => {
    crm.batch = { id: randomUUID(), uid, status: 'running', pauseReason: null, template, items: phones.map((phone, i) => ({ id: randomUUID(), customerId: people[i]?.customerId ?? randomUUID(), name: people[i]?.name ?? `Người ${i}`, phone, status: 'queued', peer: null, tries: 0 })) }
    return crm.batch
  }
  const friendStep = ch => {
    const batch = crm.batch
    if (batch?.uid !== ch.uid || batch.status !== 'running' || ch.haltReason) return null
    const item = batch.items.find(row => !DONE.includes(row.status))
    return item ? { itemId: item.id, batchId: crm.batch.id, step: item.status === 'found' ? 'request' : 'lookup', ...(item.member && item.status === 'found' ? { peerId: item.peer, groupId: item.groupId } : {}) } : null
  }
  const settleFriend = (call, outcome, result, peerId) => {
    const item = call.itemId && crm.batch?.items.find(row => row.id === call.itemId)
    if (!item) return
    if (call.kind === 'friend-lookup') {
      item.status = outcome === 'zalo-error' ? 'unavailable' : outcome !== 'done' ? 'queued' : result !== 'found' ? result : peerId ? 'found' : 'queued'
      item.peer = item.status === 'found' ? peerId : null
    } else if (outcome === 'not-sent') { item.status = 'found'; crm.marks = crm.marks.filter(mark => mark.nonce !== call.nonce) }
    else item.status = outcome === 'done' ? result : outcome === 'zalo-error' ? 'unavailable' : 'unknown'
    finishFriends()
  }
  const finishFriends = () => { if (crm.batch.status === 'running' && crm.batch.items.every(row => DONE.includes(row.status))) crm.batch.status = 'done' }
  // Đúng hình dạng FriendBatchDto, FriendCandidateDto và CrmRowImportResult của CRM: không có số điện thoại trong lượt gửi.
  const batchView = batch => batch && { id: batch.id, status: batch.status, pauseReason: batch.pauseReason ?? null, total: batch.items.length,
    counts: batch.items.reduce((sum, row) => ({ ...sum, [row.status]: (sum[row.status] || 0) + 1 }), {}),
    items: batch.items.map(row => ({ id: row.id, customerId: row.customerId, name: row.name, status: row.status, statusAt: null, possibleDuplicate: false })) }
  const candidate = person => {
    const mark = crm.marks.find(x => x.phone === person.phone), state = person.state || (mark ? 'invited' : 'none')
    return { customerId: person.customerId, name: person.name, phone: person.phone, state, stateAt: null, canInvite: !mark && !['no_contact', 'in_batch', 'friend'].includes(state), ...(crm.contactList ? { zaloIds: crm.zaloIds[person.customerId] || [] } : {}) }
  }
  const importRows = rows => rows.map(row => {
    const digits = row.phone.replace(/\D/g, '').replace(/^0/, '84'), phone = `+${digits}`
    const status = !/^84[35789]\d{8}$/.test(digits) ? 'invalid' : crm.friendPeople.some(x => x.phone === phone) ? 'existing' : 'create'
    return { ...row, phone, status, message: status === 'invalid' ? 'Số điện thoại không hợp lệ' : null }
  })
  const friendPanelRoute = (ch, uid, action, body, reply) => {
    if (action === 'candidates') {
      const text = (body.search || '').toLowerCase(), digits = !/^[0-9\s+().-]+$/.test(text) ? '' : text.replace(/\D/g, '').replace(/^0/, '84')
      const rows = body.ids ? body.ids.map(id => crm.friendPeople.find(x => x.customerId === id)).filter(Boolean) : crm.friendPeople.filter(x => x.name.toLowerCase().includes(text) || (digits && x.phone.includes(digits)))
      if (body.all) return reply(200, { items: rows.map(candidate).filter(x => x.canInvite).slice(0, 200), total: rows.length })
      return reply(200, { items: (body.ids ? rows : rows.slice((body.page - 1) * 50, body.page * 50)).map(candidate), total: rows.length })
    }
    if (action === 'import/preview' || action === 'import/commit') {
      if (!crm.canImport) return reply(403, null)
      const rows = [], ids = new Set()
      for (const raw of body.rows) {
        const row = importRows([raw])[0]
        if (row.status === 'create' && rows.some(x => x.phone === row.phone)) row.status = 'existing'
        rows.push(row)
        if (action === 'import/commit' && row.status === 'create') crm.friendPeople.push({ customerId: randomUUID(), name: row.name, phone: row.phone })
        const person = crm.friendPeople.find(x => x.phone === row.phone); if (person) ids.add(person.customerId)
      }
      const count = status => rows.filter(x => x.status === status).length
      if (action === 'import/preview') return reply(200, { rows: rows.map(x => ({ line: x.line, status: x.status, message: x.message })), create: count('create'), existing: count('existing'), invalid: count('invalid') })
      return reply(200, { created: count('create'), existing: count('existing'), invalid: count('invalid'), customerIds: [...ids] })
    }
    if (action.startsWith('member-')) {
      if (crm.noMembers) return reply(404, null, 'NOT_FOUND')
      const stateOf = id => crm.batch?.uid === uid && crm.batch.items.some(row => row.peer === id && !DONE.includes(row.status)) ? 'in_batch' : crm.memberStates[id] || (crm.marks.some(mark => mark.peer === id) ? 'invited' : '')
      if (action === 'member-states') return reply(200, { items: body.userIds.map(userId => ({ userId, state: stateOf(userId) })).filter(row => row.state) })
      if (body.staffId !== crm.staffId) return reply(409, null, 'STAFF_CHANGED')
      if (!body.consent) return reply(400, null, 'CONSENT_REQUIRED')
      if (crm.friendMode !== 'On') return reply(409, null, crm.friendMode === 'Off' ? 'FRIEND_INVITE_OFF' : 'TEST_PHONES_ONLY')
      const again = crm.friendRequests.get(body.clientRequestId)
      if (again) return reply(200, batchView(again))
      if (['running', 'paused'].includes(crm.batch?.status)) return reply(409, null, 'BATCH_OPEN')
      const people = body.members.filter(row => !stateOf(row.userId))
      if (!people.length) return reply(400, null, 'NO_RECIPIENT')
      const batch = crm.startFriends(uid, people.map(() => null), body.template, people.map(row => ({ customerId: null, name: row.name })))
      batch.items.forEach((row, i) => Object.assign(row, { customerId: null, member: true, status: 'found', peer: people[i].userId, groupId: body.groupThreadId }))
      crm.friendRequests.set(body.clientRequestId, batch)
      return reply(200, batchView(batch))
    }
    if (action === 'batches/current') return reply(200, { mode: crm.friendMode, remainingToday: Math.max(0, crm.requestsPerDay - ch.calls.filter(c => c.kind === 'friend-request' && c.outcome !== 'not-sent').length), batch: batchView(crm.batch?.uid === uid ? crm.batch : null), canImport: crm.canImport, staffId: crm.staffId, staffName: 'Cô Lan', channelName: 'Trung tâm VNI' })
    if (action === 'batches') {
      if (body.staffId !== crm.staffId) return reply(409, null, 'STAFF_CHANGED')
      if (!body.consent) return reply(400, null, 'CONSENT_REQUIRED')
      if (crm.friendMode === 'Off') return reply(409, null, 'FRIEND_INVITE_OFF')
      const again = crm.friendRequests.get(body.clientRequestId)
      if (again) return reply(200, batchView(again))
      if (['running', 'paused'].includes(crm.batch?.status)) return reply(409, null, 'BATCH_OPEN')
      const people = body.customerIds.map(id => crm.friendPeople.find(x => x.customerId === id)).filter(x => x && candidate(x).canInvite)
      if (crm.friendPeople.length && !people.length) return reply(400, null, 'NO_RECIPIENT')
      const batch = crm.startFriends(uid, people.length ? people.map(x => x.phone) : crm.nextPhones, body.template, people)
      crm.friendRequests.set(body.clientRequestId, batch)
      return reply(200, batchView(batch))
    }
    const change = action.match(/^batches\/([^/]+)\/(pause|resume|cancel)$/)
    if (!change || crm.batch?.id !== change[1].toLowerCase()) return reply(404, null, 'NOT_FOUND')
    if (change[2] === 'cancel') { for (const row of crm.batch.items) if (['queued', 'found'].includes(row.status)) row.status = 'cancelled' }
    crm.batch.status = { pause: 'paused', resume: 'running', cancel: 'cancelled' }[change[2]]
    crm.batch.pauseReason = change[2] === 'pause' ? 'nhan-vien' : null
    return reply(200, batchView(crm.batch))
  }
  /** Lý do từ chối theo nhịp, hoặc null. Đo từ lúc cấp, như CRM thật. */
  const friendGap = (ch, kind) => {
    const last = ch.calls.at(-1), same = ch.calls.findLast(call => call.kind === kind)
    const wait = Math.max(last && !last.itemId ? last.grantedAt + 15000 - Date.now() : 0, same ? same.grantedAt + 5000 - Date.now() : 0)
    return wait > 0 ? { reason: 'qua-som', retryAfterMs: wait } : null
  }
  crm.server = http.createServer((req, res) => {
    if (req.method === 'OPTIONS') { res.writeHead(204, CORS); return res.end() }
    if (crm.down) return req.socket.destroy()
    let raw = ''; req.on('data', c => { raw += c }); req.on('end', async () => {
      let body = null; try { if (raw) body = JSON.parse(raw) } catch {}
      if (req.method === 'GET' && !req.url.startsWith('/api/')) { res.writeHead(200, { 'content-type': 'text/html' }); return res.end(crmPage(crm.extId)) }
      const path = req.url.replace(/^\/api\/zalo-personal\//, '')
      const token = (req.headers.authorization || '').replace('Bearer ', '')
      crm.log.push({ method: req.method, path, body, at: Date.now() })
      if (path === 'pair-tokens' && req.method === 'POST') return send(res, 200, { pairToken: crm.pairTokens.issue(body?.challenge), expiresAt: new Date(Date.now() + 60000).toISOString() })
      if (path === 'panel-grants' && req.method === 'POST') return send(res, 200, { grant: crm.panelGrants.issue(body?.challenge) })
      if (path === 'pair' && req.method === 'POST') {
        if (!crm.pairTokens.claim(body?.pairToken, body?.verifier)) return send(res, 401, null, 'PAIRING_INVALID')
        const t = crm.reuseToken || `tok-${crm.tokens.size + 1}-${randomUUID().slice(0, 8)}`
        const ch = channelOf(body.zaloUserId)
        crm.tokens.set(t, { uid: body.zaloUserId }); ch.devices.set(t, { revoked: false, handoff: null, createdAt: Date.now() })
        return send(res, 200, { deviceToken: t, channelId: `channel-${body.zaloUserId}`, ...(crm.historyEpoch === undefined ? {} : { historyEpoch: crm.historyEpoch }) })
      }
      const info = crm.tokens.get(token)
      const dev = info && channelOf(info.uid).devices.get(token)
      if (!info || dev.revoked) return send(res, 401, null, 'UNAUTHORIZED')
      const ch = channelOf(info.uid)
      if (path === 'panel/token' && req.method === 'POST') {
        if (crm.panelHold) await crm.panelHold
        if (!crm.panelGrants.claim(body?.grant, body?.verifier)) return send(res, 401, null, 'PANEL_GRANT_INVALID')
        const panelToken = randomBytes(32).toString('base64url')
        crm.panelTokens.add(panelToken)
        return send(res, 200, { panelToken, expiresAt: new Date(Date.now() + 8 * 3600000).toISOString() })
      }
      if (path.startsWith('panel/')) {
        // Chụp dữ liệu trước khi giữ phản hồi để mô phỏng phản hồi cũ.
        const replies = crm.panelReplies
        const hold = crm.panelHoldFor?.(path, req.method) || crm.panelHold
        if (hold) await hold
        if (!crm.panelTokens.has(req.headers['x-zalo-panel-token'])) return send(res, 401, null, 'PANEL_UNAUTHORIZED')
        if (crm.panelStatus !== 200) return send(res, crm.panelStatus, null, 'PANEL_ERROR')
        const url = new URL(req.url, 'http://localhost')
        if (url.pathname.endsWith('/panel/chat') && req.method === 'GET') {
          const group = url.searchParams.get('isGroup') === 'true'
          return send(res, 200, group ? { kind: 'group', staffName: 'Nhân viên', channelName: 'Kênh' } : crm.panelChats.get(url.searchParams.get('threadId')) || { kind: 'notFound', staffName: 'Nhân viên', channelName: 'Kênh' })
        }
        if (path === 'panel/tags' && req.method === 'GET') return send(res, 200, crm.panelTags)
        if (path === 'panel/quick-replies' && req.method === 'GET') return crm.panelRepliesStatus !== 200 ? send(res, crm.panelRepliesStatus, null, 'PANEL_ERROR') : send(res, 200, replies)
        if (path.startsWith('panel/friend-invites/')) {
          const action = path.slice('panel/friend-invites/'.length)
          crm.friendPanel.push({ action, method: req.method, body, uid: info.uid })
          if (crm.friendPanelReply) return send(res, crm.friendPanelReply.status, crm.friendPanelReply.data ?? null, crm.friendPanelReply.errorCode ?? null)
          // `friendPanelAfter`: chen vào sau khi CRM đã xử lý, để giữ phản hồi lại hoặc làm mất nó (trả { status }).
          return friendPanelRoute(ch, info.uid, action, body, async (status, data, code = null) => {
            const lost = await crm.friendPanelAfter?.(action)
            return lost ? send(res, lost.status, null) : send(res, status, data, code)
          })
        }
        if (/^panel\/customers\/[^/]+\/notes$/.test(path) && req.method === 'POST') return send(res, 200, { body: body?.body })
        if (/^panel\/customers\/[^/]+\/tags\/[^/]+$/.test(path) && ['POST', 'DELETE'].includes(req.method)) return crm.panelTagStatus !== 200 ? send(res, crm.panelTagStatus, null, 'PANEL_ERROR') : send(res, 200, {})
        return send(res, 404, null, 'NOT_FOUND')
      }
      if (path === 'heartbeat') return send(res, 200, { active: true, ...(crm.people.enabled ? { people: { ...ch.share } } : {}) })
      if (path === 'people/share' || path === 'people/friends') return peopleRoute(req, res, path, body, ch, token)
      if (path.startsWith('send/') && req.method === 'POST') return sendRoute(req, res, path, body)
      if (path === 'chats' && req.method === 'GET') { if (crm.holdChats) await crm.holdChats; if (crm.failChats) { res.writeHead(500, { 'content-type': 'application/json', 'access-control-allow-origin': '*' }); return res.end(JSON.stringify({ success: true, data: [] })) } return send(res, 200, ch.chats) } // holdChats: promise để trả danh sách chat chậm
      if (path === 'profile' && req.method === 'PUT') {
        crm.profiles.push({ uid: info.uid, body, raw, at: Date.now() })
        if (crm.profileStatus !== 200) return send(res, crm.profileStatus, null, `TEST_${crm.profileStatus}`)
        return send(res, 200, { avatarApplied: !!body?.avatar, phoneApplied: !!body?.phone })
      }
      if (path === 'chats' && req.method === 'PUT') { ch.chats = body.chats; return send(res, 200, { count: body.chats.length }) }
      if (path === 'messages' && req.method === 'POST') {
        crm.messages.push(body)
        if (crm.holdMessages) await crm.holdMessages
        if (crm.failMessages) return send(res, crm.failMessages, null, 'TEST_FAIL')
        const results = body.messages.map(m => {
          const selected = ch.chats.some(c => c.threadId === m.threadId)
          if (!selected) return { messageId: m.messageId, status: 'not-selected', type: m.type }
          const key = `${info.uid}|${m.messageId}|${m.type}`
          const dup = crm.accepted.some(a => a.key === key)
          if (!dup) crm.accepted.push({ key, uid: info.uid, ...m })
          return { messageId: m.messageId, status: dup ? 'duplicate' : 'accepted', type: m.type }
        })
        return send(res, 200, results)
      }
      if (path === 'active-calls/state') return send(res, 200, { channelId: `channel-${info.uid}`, deviceId: token, haltReason: ch.haltReason, haltSeq: ch.haltSeq, haltEffectiveAt: null, handoffDone: !!dev.handoff, quietUntil: ch.quietUntil || null, friend: (expireOpen(ch), friendStep(ch)) })
      if (path === 'active-calls/handoff' && req.method === 'POST') {
        if (crm.holdHandoff) await crm.holdHandoff
        if (crm.failHandoff) return send(res, 503, null, 'TEST_503')
        crm.handoffBodies.push({ uid: info.uid, token, body })
        if (!dev.handoff) {
          dev.handoff = { hadLegacy: !!body.hadLegacy, haltReason: body.haltReason || null }
          if (body.haltReason) setHalt(ch, body.haltReason)
          if (body.hadLegacy) ch.quietUntil = Math.max(ch.quietUntil, Date.now() + 65 * 60000)
        }
        return send(res, 200, { haltReason: ch.haltReason, haltSeq: ch.haltSeq })
      }
      if (path === 'active-calls' && req.method === 'POST') {
        const sendLeft = sending.lastClaimAt + 15000 - Date.now()
        if (sending.attempts.some(a => a.status === 'claimed') || sendLeft > 0) return reserveReply(res, 409, { reason: 'qua-som', retryAfterMs: Math.max(1000, sendLeft) }, 'ACTIVE_CALL_REFUSED')
        if (body.kind === 'contact-list' && ch.calls.filter(c => c.kind === body.kind && c.outcome !== 'not-sent').length >= crm.contactsPerDay) return reserveReply(res, 409, { reason: 'het-han-ngay', retryAfterMs: 3600000 }, 'ACTIVE_CALL_REFUSED')
        if (crm.refuseKind[body.kind]) return reserveReply(res, 409, { reason: crm.refuseKind[body.kind], retryAfterMs: crm.refuseAfterMs || 5000 }, 'ACTIVE_CALL_REFUSED')
        if (body.kind === 'contact-list' && !crm.contactList) return send(res, 400, null, 'VALIDATION')
        if (['group-list', 'old-messages'].includes(body.kind) && crm.noOldChats) return send(res, 400, null, 'VALIDATION') // CRM bản trước 1.16.0
        if (crm.holdReserve) await crm.holdReserve
        if (crm.forceReserve) return reserveReply(res, crm.forceReserve.status, crm.forceReserve.data, crm.forceReserve.errorCode || null)
        expireOpen(ch)
        if (crm.requireHandoffs && [...ch.devices.values()].some(d => !d.revoked && !d.handoff)) return reserveReply(res, 409, { reason: 'cho-ban-giao', retryAfterMs: 300000 }, 'ACTIVE_CALL_CHO_BAN_GIAO')
        if (Date.now() < ch.quietUntil) return reserveReply(res, 409, { reason: 'cho-ban-giao', retryAfterMs: ch.quietUntil - Date.now() }, 'ACTIVE_CALL_CHO_BAN_GIAO')
        if (ch.haltReason) return reserveReply(res, 409, { reason: 'dung-an-toan', haltReason: ch.haltReason, haltSeq: ch.haltSeq }, 'ACTIVE_CALL_DUNG_AN_TOAN')
        if (ch.calls.some(c => !c.outcome)) return reserveReply(res, 409, { reason: 'dang-co-luot', retryAfterMs: 5000 }, 'ACTIVE_CALL_DANG_CO_LUOT')
        if (ch.calls.some(c => c.nonce === body.nonce)) return reserveReply(res, 409, { reason: 'da-dung' }, 'ACTIVE_CALL_DA_DUNG')
        const friend = String(body.kind).startsWith('friend-')
        const refuse = data => reserveReply(res, 409, data, 'ACTIVE_CALL_REFUSED')
        if (!friend && ch.calls.at(-1)?.itemId && Date.now() < ch.calls.at(-1).grantedAt + 15000) return refuse({ reason: 'qua-som', retryAfterMs: ch.calls.at(-1).grantedAt + 15000 - Date.now() })
        const item = friend ? crm.batch?.items.find(row => row.id === body.itemId) : null
        if (friend) {
          if (item?.member && body.kind === 'friend-lookup' && item.status === 'found') { item.status = 'cancelled'; finishFriends(); return refuse({ reason: 'khong-con-hop-le' }) }
          const step = body.kind === 'friend-lookup' ? ['queued', 'found'] : ['found']
          if (crm.batch?.uid !== ch.uid || crm.batch.status !== 'running' || !step.includes(item?.status)) return refuse({ reason: 'khong-con-hop-le' })
          const early = friendGap(ch, body.kind)
          if (early) return refuse(early)
          if (body.kind === 'friend-request') {
            if (ch.calls.filter(c => c.kind === body.kind && c.outcome !== 'not-sent').length >= crm.requestsPerDay) return refuse({ reason: 'het-han-ngay', retryAfterMs: 3600000 })
            if (crm.marks.some(mark => (item.phone && mark.phone === item.phone) || mark.peer === item.peer)) { item.status = 'cancelled'; finishFriends(); return refuse({ reason: 'da-moi' }) }
            crm.marks.push({ nonce: body.nonce, phone: item.phone, peer: item.peer })
          }
          item.status = body.kind === 'friend-lookup' ? 'looking' : 'sending'; item.tries += 1
        }
        const call = { nonce: body.nonce, kind: body.kind, token, grantedAt: Date.now(), outcome: null, ...(friend ? { itemId: body.itemId } : {}) }
        ch.calls.push(call); crm.grants.push({ uid: info.uid, ...call })
        if (friend && crm.holdGrant) await crm.holdGrant(body.kind)
        return reserveReply(res, 200, { ttlMs: crm.ttlMs, ...(friend ? (body.kind === 'friend-lookup' ? { phone: item.phone } : { message: crm.batch.template }) : {}) })
      }
      if (path === 'active-calls/result' && req.method === 'POST') {
        if (crm.forceResult) return send(res, crm.forceResult.status, crm.forceResult.data, crm.forceResult.errorCode || null)
        if (crm.holdResult) await crm.holdResult
        const call = ch.calls.find(c => c.nonce === body.nonce && c.token === token)
        if (!call) return send(res, 404, null, 'NOT_FOUND')
        if (call.itemId && body.outcome === 'done' && !body.friendResult) return send(res, 400, null, 'VALIDATION')
        if (call.outcome && call.outcome !== body.outcome) return send(res, 409, { reason: 'da-co-ket-qua' }, 'ACTIVE_CALL_DA_CO_KET_QUA')
        if (!call.outcome) {
          call.outcome = body.outcome; crm.results.push({ uid: info.uid, nonce: body.nonce, outcome: body.outcome, errorCode: body.errorCode ?? null, ...(call.itemId ? { itemId: call.itemId, friendResult: body.friendResult ?? null, peerId: body.peerId ?? null } : {}) })
          settleFriend(call, body.outcome, body.friendResult, body.peerId)
          // Như CRM thật: danh sách bạn bè hỏng thì chỉ ghi vào sổ.
          const quiet = ['contact-list', 'group-list', 'old-messages'].includes(call?.kind)
          if (body.outcome === 'zalo-error' && !quiet) setHalt(ch, `loi-zalo-${body.errorCode}`)
          if (body.outcome === 'unknown' && !quiet) setHalt(ch, 'khong-ro-ket-qua')
        }
        if (crm.dropResultResponse) return req.socket.destroy()
        return send(res, 200, { haltReason: ch.haltReason, haltSeq: ch.haltSeq })
      }
      if (path === 'active-calls/halt/clear' && req.method === 'POST') {
        crm.clears.push(body)
        if (!ch.haltReason) return send(res, 409, { reason: 'khong-dung' }, 'ACTIVE_CALL_KHONG_DUNG')
        if (body.haltSeq !== ch.haltSeq) return send(res, 409, { reason: 'dung-moi', haltReason: ch.haltReason, haltSeq: ch.haltSeq }, 'ACTIVE_CALL_DUNG_MOI')
        ch.haltReason = null
        return send(res, 200, { cleared: true })
      }
      send(res, 404, null, 'NOT_FOUND')
    })
  })
  return crm
}

const pageHtml = port => `<!doctype html><meta charset="utf-8"><title>Zalo giả</title><script>
  window.boot = async () => {
    for (const path of ['/api/login/getServerInfo?imei=${SECRETS.imei}&type=30', '/api/login/getLoginInfo?params=da-ma-hoa&zpw_ver=645&zpw_type=30', '/me', '/groups', '/hidden']) {
      try { const t = await (await fetch(path)).text(); JSON.parse(t) } catch {}
    }
  }
  window.boot()
  window.pushProfile = (uid, name, extra = {}) => { JSON.parse(JSON.stringify({ error_code: 0, data: { uid, zpw_enk: '${KEY_TEXT}' } })); JSON.parse(JSON.stringify({ data: { profile: { userId: uid, displayName: name, ...extra } } })) }
  window.pushGroupMsgs = (list) => JSON.parse(JSON.stringify({ groupMsgs: list }))
  // WebSocket giả chỉ mở khi test gọi (nguồn tin thứ hai: socket); máy chủ Zalo giả gửi khoá rồi các gói mã hoá qua zalo.pushSocket.
  window.openSocket = () => new Promise(resolve => { const ws = new WebSocket('ws://127.0.0.1:${port}/ws'); window.__ws = ws; ws.binaryType = 'arraybuffer'; ws.onopen = () => resolve(1) })
  // Kho hội thoại giả của Zalo Web (IndexedDB zdb_<uid>, kho conversation khoá userId); kho message có nội dung bí mật mà tiện ích không được đọc.
  window.seedConversations = (uid, records) => new Promise((resolve, reject) => {
    const q = indexedDB.open('zdb_' + uid)
    q.onupgradeneeded = () => { const s = q.result.createObjectStore('conversation', { keyPath: 'userId' }); for (const r of records) s.put(r); q.result.createObjectStore('message', { autoIncrement: true }).put({ secret: 'TIN-NHAN-BI-MAT' }) }
    q.onsuccess = () => { q.result.close(); resolve(1) }
    q.onerror = () => reject(q.error)
  })
  window.pushHidden = (ids) => JSON.parse(JSON.stringify({ data: { pin: 'x', threads: ids.map(thread_id => ({ is_group: 1, thread_id })) } }))
</script>`

/** Zalo giả: đăng nhập, hồ sơ, tên nhóm, danh sách ẩn, getrecentv2/getoldv2 và getmg-v2. Mọi yêu cầu tới API chủ động được ghi lại kèm thời điểm nhận thực tế. */
const createZalo = () => {
  const zalo = {
    uid: 'my-work-uid', name: 'Tài khoản công việc', hiddenIds: ['1003'], groupNames: { 1001: 'Nhóm A' }, // id nhóm -> tên đã có sẵn trong /groups
    groups: {}, // id -> mảng tin, mới tới cũ
    requests: [], groupInfo: {}, names: {}, contacts: [], photos: {}, friendNames: {}, onContacts: null, contactCode: 0, // names: id -> tên thật của getmg-v2
    cloudRefuse: null, cloudMode: 'ok', namesMode: 'ok', cloudDelay: 0, holdCloud: null, l3String: false, hasMoreFlags: null, pageOverride: null,
    secondPath: [], server: null, port: 0, profileExtra: {}, // profileExtra: trường thêm của hồ sơ chính chủ (ảnh, số giả)
    holdHidden: null, people: {}, friendDelay: () => 0, holdFriend: null, // people: số '84…' -> { uid, lookup?: mã lỗi tìm, request?: mã lỗi mời, drop?: 'lookup' | 'request' }
    hiddenPeople: [], groupList: [], groupListError: 0, // groupList: mã nhóm tài khoản còn tham gia (getlg/v4)
    oldMessages: [], oldPage: 4, oldMode: 'ok', // oldMessages: tin cũ của chat cá nhân, mới tới cũ; oldMode: 'ok' | 'im-lang' | 'loi'
    sends: [], uploads: [], holdUpload: null, uploadCode: 0, holdSend: null, sendCode: 0, sendSeq: 0, // gửi tin chữ: mỗi yêu cầu nhận được là một dòng của `sends`
    sockets: new Set(), // holdHidden: một promise để trả danh sách chat ẩn chậm
  }
  const json = (res, value, status = 200) => { res.writeHead(status, { 'content-type': 'application/json' }); res.end(JSON.stringify(value)) }
  zalo.server = http.createServer(async (req, res) => {
    const url = new URL(req.url, 'http://x')
    const origin = `http://127.0.0.1:${zalo.port}`
    if (url.pathname === '/') { res.writeHead(200, { 'content-type': 'text/html' }); return res.end(pageHtml(zalo.port)) }
    if (url.pathname === '/api/login/getServerInfo' && url.searchParams.has('cham')) return setTimeout(() => json(res, { error_code: 0, data: {} }), Number(url.searchParams.get('cham')))
    if (url.pathname === '/api/login/getServerInfo') return json(res, { error_code: 0, data: {} }) // như Zalo Web thật: chỉ địa chỉ này có imei
    if (url.pathname === '/api/login/getLoginInfo') return json(res, { error_code: 0, data: { error_code: 0, data: { uid: zalo.uid, zpw_enk: KEY_TEXT, zpw_service_map_v3: { chat: [origin], group_cloud_message: [origin], group: [origin], group_poll: [origin], friend: [origin], profile: [origin], file: [origin] } } } })
    if (url.pathname === '/chua-dang-nhap') { res.writeHead(200, { 'content-type': 'text/html' }); return res.end('<!doctype html><title>Zalo giả chưa đăng nhập</title>') }
    if (url.pathname === '/me') return json(res, { error_code: 0, data: { profile: { userId: zalo.uid, displayName: zalo.name, ...zalo.profileExtra } } })
    if (url.pathname === '/groups') return json(res, { data: { gridInfoMap: Object.fromEntries(Object.entries(zalo.groupNames).map(([id, name]) => [id, { name, totalMember: 3 }])) } })
    if (url.pathname === '/hidden') { if (zalo.holdHidden) await zalo.holdHidden; return json(res, { error_code: 0, data: { pin: 'x', threads: [...zalo.hiddenIds.map(thread_id => ({ is_group: 1, thread_id })), ...zalo.hiddenPeople.map(thread_id => ({ is_group: 0, thread_id }))] } }) }
    if (url.pathname === '/api/group/getlg/v4') {
      zalo.requests.push({ kind: 'group-list', at: Date.now(), search: url.search, method: req.method })
      return json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, zalo.groupListError ? { error_code: zalo.groupListError, data: null } : { error_code: 0, data: { version: '1', gridVerMap: Object.fromEntries(zalo.groupList.map(id => [id, '1'])) } }) })
    }
    if (url.pathname === '/api/cm/getrecentv2' || url.pathname === '/api/cm/getoldv2') {
      const params = JSON.parse(open(SECRETS.sessionKey, url.searchParams.get('params')))
      const entry = { kind: 'cloud', path: url.pathname, at: Date.now(), params, search: url.search, nretry: url.searchParams.get('nretry'), cookie: !!req.headers.cookie }
      zalo.requests.push(entry)
      if (zalo.cloudDelay) await delay(zalo.cloudDelay)
      if (zalo.holdCloud) await zalo.holdCloud
      if (zalo.cloudMode === 'redirect') { res.writeHead(307, { location: '/api/other/path' }); return res.end() }
      if (zalo.cloudMode === 'outer-error') return json(res, { error_code: 604, error_message: 'x', data: null })
      if (zalo.cloudMode === 'garbage') return json(res, { error_code: 0, data: 'bm90LWFlcy1kYXRh' })
      const reply = inner => json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, { error_code: 0, data: zalo.l3String ? JSON.stringify(inner) : inner }) })
      const refused = zalo.cloudRefuse?.[params.groupId] // mã Zalo trả riêng cho mục này, trong lớp đã mã hoá như Zalo thật
      if (refused) return json(res, { error_code: 0, error_message: 'Successful.', data: seal(SECRETS.sessionKey, { error_code: refused, error_message: 'Successful.', data: null }) })
      if (zalo.cloudMode === 'inner-error') return reply({ error: 604 })
      const all = zalo.groups[params.groupId] || []
      const cursor = params.globalMsgId === '0' ? null : params.globalMsgId
      const rest = cursor ? all.filter(m => BigInt(m.msgId) < BigInt(cursor)) : all
      let page = rest.slice(0, 50)
      if (zalo.cloudMode === 'bad-record') page = page.map((m, i) => i === 0 ? { ...m, msgId: undefined } : m)
      if (typeof zalo.pageOverride === 'function') {
        const override = zalo.pageOverride(params, page, entry)
        if (override) return reply(override)
      } else if (zalo.pageOverride) return reply(zalo.pageOverride)
      const hasMore = rest.length > page.length ? 1 : 0
      return reply({ error: 0, groupMsgs: page, lastMsgId: page.length ? String(page[page.length - 1].msgId) : '0', hasMore, isOld: hasMore, isFiltered: 0 })
    }
    if (url.pathname === '/api/friend/profile/get' || url.pathname === '/api/friend/sendreq') {
      const lookup = url.pathname.endsWith('get')
      let raw = ''; for await (const chunk of req) raw += chunk
      const params = JSON.parse(open(SECRETS.sessionKey, lookup ? url.searchParams.get('params') : new URLSearchParams(raw).get('params')))
      const kind = lookup ? 'friend-lookup' : 'friend-request'
      const person = lookup ? zalo.people[params.phone] : Object.values(zalo.people).find(row => row.uid === params.toid)
      zalo.requests.push({ kind, at: Date.now(), uid: zalo.uid, ...(lookup ? { phone: params.phone } : { peer: params.toid, message: params.msg, reqsrc: params.reqsrc, srcParams: params.srcParams }) })
      const nth = zalo.requests.filter(row => row.kind === kind).length
      if (zalo.friendDelay(kind, nth)) await delay(zalo.friendDelay(kind, nth))
      if (zalo.holdFriend) await zalo.holdFriend(kind)
      if (person?.drop === (lookup ? 'lookup' : 'request')) { res.writeHead(200, { 'content-length': '999', 'access-control-allow-origin': '*' }); res.write('{'); return setTimeout(() => req.socket.destroy(), 50) } // đã có đầu trả lời: nếu ngắt trước đó, chính Chrome phát lại ngay ở tầng mạng (đo được hai yêu cầu cùng mili giây)
      const code = lookup ? (person ? person.lookup || 0 : 216) : person?.request || 0
      if (code) return json(res, { error_code: code, error_message: 'x', data: null })
      return json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, { error_code: 0, data: lookup ? { uid: person.uid, display_name: 'TEN-ZALO-KHONG-GUI' } : '' }) })
    }
    if (url.pathname === '/api/social/friend/getfriends') {
      zalo.requests.push({ kind: 'contacts', at: Date.now(), params: JSON.parse(open(SECRETS.sessionKey, url.searchParams.get('params'))) })
      await zalo.onContacts?.()
      if (zalo.contactCode) return json(res, { error_code: zalo.contactCode, error_message: 'x', data: null })
      return json(res, { error_code: 0, data: seal(SECRETS.sessionKey, { error_code: 0, data: zalo.contacts.map(userId => ({ userId, isFr: 1, displayName: zalo.friendNames[userId] ?? 'TEN-BAN-KHONG-GUI', phoneNumber: '84900000099', ...(zalo.photos[userId] ? { avatar: zalo.photos[userId] } : {}) })) }) })
    }
    if (url.pathname === '/api/social/group/members' && req.method === 'POST') {
      let raw = ''; for await (const chunk of req) raw += chunk
      const ids = JSON.parse(open(SECRETS.sessionKey, new URLSearchParams(raw).get('params'))).friend_pversion_map.map(value => value.replace(/_0$/, ''))
      zalo.requests.push({ kind: 'profiles', at: Date.now(), ids })
      if (zalo.holdProfiles) await zalo.holdProfiles
      return json(res, { error_code: 0, data: seal(SECRETS.sessionKey, { error_code: 0, data: { profiles: Object.fromEntries(ids.map(id => [id, { displayName: `Người ${id}`, avatar: `https://s120-ava-talk.zadn.vn/ANH-KHONG-GUI-${id}.jpg` }])) } }) })
    }
    if (url.pathname === '/api/message/sms' || url.pathname === '/api/group/sendmsg') {
      let raw = ''; for await (const chunk of req) raw += chunk
      const params = JSON.parse(open(SECRETS.sessionKey, new URLSearchParams(raw).get('params')))
      const isGroup = url.pathname === '/api/group/sendmsg', msgId = String(7000000000000 + ++zalo.sendSeq)
      zalo.sends.push({ at: Date.now(), isGroup, threadId: isGroup ? params.grid : params.toid, text: params.message, clientId: String(params.clientId), msgId, uid: zalo.uid })
      if (zalo.holdSend) await zalo.holdSend
      if (zalo.sendCode) return json(res, { error_code: zalo.sendCode, error_message: 'x', data: null })
      json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, { error_code: 0, data: { msgId: Number(msgId) } }) })
      // Zalo phát lại chính tin vừa gửi qua socket (chỉ khi test đã mở socket).
      const echo = [{ msgId, cliMsgId: String(params.clientId), uidFrom: '0', idTo: isGroup ? params.grid : params.toid, ts: String(Date.now()), msgType: 'webchat', content: params.message }]
      await zalo.pushSocket(isGroup ? 521 : 501, { data: isGroup ? { groupMsgs: echo } : { msgs: echo } })
      return
    }
    const photoStep = /^\/api\/(message|group)\/photo_original\/(upload|send)$/.exec(url.pathname)
    if (photoStep && req.method === 'POST') {
      const chunks = []; for await (const chunk of req) chunks.push(chunk)
      const raw = Buffer.concat(chunks), isGroup = photoStep[1] === 'group'
      if (photoStep[2] === 'upload') {
        const params = JSON.parse(open(SECRETS.sessionKey, url.searchParams.get('params')))
        // Thân multipart đúng một phần: giữa dòng trống đầu tiên và dấu kết thúc.
        const boundary = /boundary=(.+)$/.exec(req.headers['content-type'])[1], start = raw.indexOf('\r\n\r\n') + 4, end = raw.lastIndexOf(`\r\n--${boundary}--`)
        const call = { at: Date.now(), isGroup, type: url.searchParams.get('type'), threadId: isGroup ? params.grid : params.toid, params, head: raw.subarray(0, start).toString('latin1'), bytes: raw.subarray(start, end) }
        zalo.uploads.push(call)
        if (zalo.holdUpload) await zalo.holdUpload
        if (zalo.uploadCode) return json(res, { error_code: zalo.uploadCode, error_message: 'x', data: null })
        const photoId = 9000000000000 + zalo.uploads.length, done = params.chunkId === params.totalChunk
        const data = done ? { photoId, normalUrl: `https://photo.zadn.vn/n/${photoId}.jpg`, hdUrl: `https://photo.zadn.vn/h/${photoId}.jpg`, thumbUrl: `https://photo.zadn.vn/t/${photoId}.jpg`, chunkId: params.chunkId, finished: true } : { photoId: -1, chunkId: params.chunkId, finished: false }
        return json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, { error_code: 0, data }) })
      }
      const params = JSON.parse(open(SECRETS.sessionKey, new URLSearchParams(raw.toString()).get('params'))), msgId = String(7000000000000 + ++zalo.sendSeq)
      zalo.sends.push({ at: Date.now(), photo: true, isGroup, threadId: isGroup ? params.grid : params.toid, text: params.desc, clientId: String(params.clientId), msgId, uid: zalo.uid, params })
      if (zalo.holdSend) await zalo.holdSend
      if (zalo.sendCode) return json(res, { error_code: zalo.sendCode, error_message: 'x', data: null })
      return json(res, { error_code: 0, error_message: '', data: seal(SECRETS.sessionKey, { error_code: 0, data: { msgId: Number(msgId) } }) })
    }
    if (url.pathname === '/api/other/path') { zalo.requests.push({ kind: 'redirect-target', path: url.pathname, at: Date.now() }); return json(res, { error_code: 0 }) }
    if (url.pathname === '/api/group/getmg-v2' && req.method === 'POST') {
      let raw = ''; req.on('data', c => { raw += c }); req.on('end', () => {
        const ids = Object.keys(JSON.parse(JSON.parse(open(SECRETS.sessionKey, new URLSearchParams(raw).get('params'))).gridVerMap))
        zalo.requests.push({ kind: 'names', path: url.pathname, at: Date.now(), ids, search: url.search })
        if (zalo.namesMode === 'redirect') { res.writeHead(307, { location: '/api/other/path' }); return res.end() }
        if (zalo.namesMode === 'error') return json(res, { error_code: 0, data: seal(SECRETS.sessionKey, { error_code: -69, data: null }) })
        json(res, { error_code: 0, data: seal(SECRETS.sessionKey, { error_code: 0, data: { gridInfoMap: Object.fromEntries(ids.map(id => [id, { name: zalo.names[id] || `Tên ${id}`, totalMember: 3, ...zalo.groupInfo[id] }])) } }) })
      })
      return
    }
    res.writeHead(404); res.end()
  })
  const wsFrame = bytes => Buffer.concat([Buffer.from(bytes.length < 126 ? [0x82, bytes.length] : [0x82, 126, bytes.length >> 8, bytes.length & 255]), bytes])
  const packet = (cmd, body, subCmd = 0) => Buffer.concat([Buffer.from([1, cmd & 255, (cmd >> 8) & 255, subCmd]), Buffer.from(JSON.stringify(body))])
  const sealSocket = async object => {
    const iv = randomBytes(16), aad = randomBytes(16)
    const cryptoKey = await webcrypto.subtle.importKey('raw', SECRETS.sessionKey, 'AES-GCM', false, ['encrypt'])
    const ciphertext = await webcrypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: aad, tagLength: 128 }, cryptoKey, zlib.deflateSync(JSON.stringify(object)))
    return { encrypt: 2, data: encodeURIComponent(Buffer.concat([iv, aad, Buffer.from(ciphertext)]).toString('base64')) }
  }
  zalo.server.on('upgrade', (req, socket) => {
    socket.on('error', () => {})
    let pending = Buffer.alloc(0)
    // Gói trang gửi lên (luôn có mặt nạ). Chỉ trả lời gói xin tin cũ 510; Zalo thật cũng trả nhiều gói không kèm mã yêu cầu.
    socket.on('data', async chunk => {
      pending = Buffer.concat([pending, chunk])
      while (pending.length >= 6) {
        const long = (pending[1] & 127) === 126, head = long ? 4 : 2
        if (long && pending.length < 8) return
        const size = long ? pending.readUInt16BE(2) : pending[1] & 127
        if (pending.length < head + 4 + size) return
        const mask = pending.subarray(head, head + 4), body = Buffer.from(pending.subarray(head + 4, head + 4 + size)).map((b, i) => b ^ mask[i % 4])
        const binary = (pending[0] & 15) === 2; pending = pending.subarray(head + 4 + size)
        if (!binary || body.readUInt16LE(1) !== 510) continue
        const params = JSON.parse(body.subarray(4).toString('utf8'))
        zalo.requests.push({ kind: 'old-messages', at: Date.now(), params, header: [...body.subarray(0, 4)] })
        if (zalo.oldMode === 'im-lang') continue
        if (zalo.oldMode === 'loi') { socket.write(wsFrame(packet(510, await sealSocket({ error_code: 221, data: null }), 1))); continue }
        const rows = zalo.oldMessages.filter(m => !params.lastId || BigInt(m.msgId) < BigInt(params.lastId)).slice(0, zalo.oldPage), half = Math.ceil(rows.length / 2)
        for (const msgs of rows.length ? [rows.slice(0, half), rows.slice(half)] : [[]]) socket.write(wsFrame(packet(510, await sealSocket({ error_code: 0, data: { msgs } }), 1)))
      }
    })
    zalo.sockets.add(socket); socket.on('close', () => zalo.sockets.delete(socket))
    const accept = createHash('sha1').update(req.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64')
    socket.write(`HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`)
    socket.write(wsFrame(packet(1, { key: KEY_TEXT }, 1)))
  })
  /** Gửi một gói mã hoá tới mọi socket đang mở (vd. cmd 501 với { data: { msgs: [...] } }). */
  zalo.pushSocket = async (cmd, value) => { const frame = wsFrame(packet(cmd, await sealSocket(value))); for (const socket of zalo.sockets) if (!socket.destroyed) socket.write(frame) }
  zalo.cloud = () => zalo.requests.filter(r => r.kind === 'cloud')
  zalo.friend = kind => zalo.requests.filter(r => kind ? r.kind === `friend-${kind}` : r.kind.startsWith('friend-'))
  zalo.active = () => zalo.requests.filter(r => r.kind === 'cloud' || r.kind === 'names')
  return zalo
}

/** Tin nhóm của Zalo giả: `count` tin, mã giảm dần (mới tới cũ), 17 chữ số và khác nhau giữa các nhóm (CRM bỏ trùng theo mã tin của cả kênh). */
export const makeGroupHistory = (groupId, count, offset = 0n) => Array.from({ length: count }, (_, i) => ({
  msgId: String(BigInt(groupId) * 10n ** 13n + offset + BigInt(count - i)), uidFrom: 'member-1', idTo: groupId, dName: 'Thành viên', ts: String(Date.now() - i * 60000), msgType: 'webchat', content: `lich-su-${groupId}-${i}`,
}))

const extensionHex = key => createHash('sha256').update(Buffer.from(key, 'base64')).digest('hex').slice(0, 32)

/**
 * Bản chép của tiện ích cho test (không đụng bản thật): Zalo và CRM thay bằng máy chủ giả trên 127.0.0.1, bỏ `key`
 * để ID tiện ích tính từ đường dẫn bản chép như mọi bản giải nén khác. `edit(manifest)` sửa thêm nếu test cần.
 */
export const prepareCopy = ({ extension, zaloPort, crmPort, edit, local = false, key = '' }) => {
  const manifestPath = join(extension, 'manifest.json'); const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
  const fakeZalo = `http://127.0.0.1:${zaloPort}/*`
  const crmOrigin = crmPort ? `http://127.0.0.1:${crmPort}` : null
  if (key) manifest.key = key
  else delete manifest.key
  manifest.host_permissions = [fakeZalo, ...(crmOrigin ? [`${crmOrigin}/*`] : [])]
  if (!local) manifest.externally_connectable = { matches: crmOrigin ? [`${crmOrigin}/*`] : ['http://127.0.0.1:1/*'] }
  if (!local) manifest.content_security_policy = { extension_pages: `default-src 'self'; script-src 'self'; object-src 'none'; base-uri 'none'; img-src 'self' https://*.zadn.vn; connect-src ${crmOrigin || "'none'"}` }
  manifest.content_scripts.forEach(script => { script.matches = [fakeZalo] })
  edit?.(manifest)
  writeFileSync(manifestPath, JSON.stringify(manifest))
  if (!local) writeFileSync(join(extension, 'crm-origins.js'), `'use strict'\nglobalThis.ZaloCrmOrigins = Object.freeze(${JSON.stringify(crmOrigin ? [{ origin: crmOrigin, name: 'CRM giả', openPath: '/settings?tab=zalo-personal' }] : [])}.map(Object.freeze))\n`)
  return [...(key ? extensionHex(key) : createHash('sha256').update(extension).digest('hex').slice(0, 32))].map(c => String.fromCharCode(97 + parseInt(c, 16))).join('')
}

/**
 * Trang Cài đặt CRM giả: nối cổng `vni-crm/1` tới tiện ích như extensionBridge.js của CRM, xin token ghép qua API giả
 * khi phần nền gửi pair-request. Ghi mọi tin qua cổng vào window.portLog để test quét (không UID, không số).
 */
export const crmPage = extId => `<!doctype html><meta charset="utf-8"><title>CRM giả</title><script>
  window.portLog = []; window.canPair = true
  const connect = () => {
    const port = chrome.runtime.connect(${JSON.stringify(extId)}, { name: 'vni-crm/1' })
    port.onMessage.addListener(async message => {
      window.portLog.push(message)
      if (message.type === 'ready') port.postMessage({ type: 'hello', protocol: 1, canPair: window.canPair })
      if (message.type === 'pair-request') {
        const response = await fetch('/api/zalo-personal/pair-tokens', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ challenge: message.challenge }) })
        const json = await response.json()
        port.postMessage(json.success ? { type: 'pair-token', requestId: message.requestId, pairToken: json.data.pairToken } : { type: 'pair-error', requestId: message.requestId, reason: 'crm-error' })
      }
      if (message.type === 'panel-request') {
        const response = await fetch('/api/zalo-personal/panel-grants', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ challenge: message.challenge }) })
        const json = await response.json()
        port.postMessage(json.success ? { type: 'panel-grant', requestId: message.requestId, grant: json.data.grant } : { type: 'panel-error', requestId: message.requestId, reason: 'crm-error' })
      }
    })
    port.onDisconnect.addListener(() => setTimeout(connect, 500))
  }
  connect()
</script>`

/** Đổi token một lần: token 43 ký tự, nhớ challenge; pair chỉ nhận khi base64url(SHA-256(verifier)) khớp, dùng một lần. */
export const createPairTokens = () => {
  const tokens = new Map()
  return {
    issue: challenge => { const token = randomBytes(32).toString('base64url'); tokens.set(token, challenge); return token },
    claim: (token, verifier) => {
      const challenge = tokens.get(token)
      tokens.delete(token)
      return !!challenge && typeof verifier === 'string' && createHash('sha256').update(verifier).digest('base64url') === challenge
    },
  }
}

const listen = server => new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve(server.address().port)))

/** Dựng thế giới: hai máy chủ giả + một Chromium (headless) đã nạp bản chép của tiện ích với địa chỉ Zalo thay bằng loopback (chỉ trên bản chép). */
export const createWorld = async (options = {}) => {
  const crm = createCrm(); const zalo = createZalo()
  crm.port = await listen(crm.server); zalo.port = await listen(zalo.server)
  const root = mkdtempSync(join(tmpdir(), 'zalo-extension-e2e-'))
  const profile = join(root, 'profile'), variant = options.variant || 'crm', both = variant === 'both'
  /** Một bản chép đã sửa cho test; `ban` ghi tên bản vào mỗi lời gọi Zalo để biết bản nào đã phát. */
  const prepare = (extension, local) => {
    // Chỉ test, trên bản chép: groupHostOk chấp nhận loopback http. Bản thật không đổi (core.test.mjs kiểm riêng).
    const corePath = join(extension, 'core.js'); const coreText = readFileSync(corePath, 'utf8')
    const relaxed = coreText.replace(/^ {2}const groupHostOk = .*$/m, "  const groupHostOk = url => url.protocol === 'http:' && url.hostname === '127.0.0.1'")
    assert.notEqual(relaxed, coreText, 'không thay được dòng groupHostOk')
    if (options.relax !== false) writeFileSync(corePath, relaxed)
    // Chỉ test, trên bản chép: giờ Việt Nam mà trang kiểm trước khi kết bạn lấy từ __testHour (mặc định 10 giờ), để test chạy được cả ban đêm.
    const hookPath = join(extension, 'hook.js'); const hookText = readFileSync(hookPath, 'utf8')
    let daytime = hookText.replace('new Date(Date.now() + 7 * 3600000).getUTCHours()', '(globalThis.__testHour ?? 10)')
    assert.notEqual(daytime, hookText, 'không thay được dòng kiểm giờ kết bạn')
    if (both) {
      const tagged = daytime.replace(/(nativeFetch\.call\(globalThis, )(record\.url|url\.href)/g, `$1$2 + ($2.includes('?') ? '&' : '?') + 'ban=${local ? 'local' : 'crm'}'`)
      assert.notEqual(tagged, daytime, 'không gắn được tên bản vào lời gọi Zalo')
      daytime = tagged
    }
    writeFileSync(hookPath, daytime)
    return prepareCopy({ extension, zaloPort: zalo.port, crmPort: local ? 0 : crm.port, local, key: both ? (local ? LOCAL_KEY : DEV_KEY) : '', edit: options.edit })
  }
  let extension = '', extId = '', localId = ''
  if (variant !== 'crm') { extension = buildLocal(root).dir; extId = localId = prepare(extension, true) }
  if (variant !== 'local') {
    extension = join(root, 'extension')
    cpSync(fileURLToPath(new URL('..', import.meta.url)), extension, { recursive: true, filter: file => !file.includes('/test') })
    extId = prepare(extension, false)
  }
  crm.extId = extId
  const folders = (both ? [join(root, 'local'), extension] : [extension]).join(',')
  const popupPage = options.popupPage || (variant === 'local' ? 'start.html' : 'popup.html')
  const binary = existsSync('/usr/lib/chromium/chromium') ? '/usr/lib/chromium/chromium' : (existsSync('/usr/bin/chromium') ? '/usr/bin/chromium' : 'chromium')
  const w = { crm, zalo, root, extension, profile, binary, options, localId }
  w.extId = extId
  w.launch = async () => {
    w.browser = spawn(binary, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--disable-dev-shm-usage', '--remote-debugging-port=0', `--user-data-dir=${profile}`, `--disable-extensions-except=${folders}`, `--load-extension=${folders}`, '--disable-features=DisableLoadExtensionCommandLineSwitch', `--host-resolver-rules=MAP *.zadn.vn ~NOTFOUND${options.initialUrl ? ', MAP example.com ~NOTFOUND' : ''}`, options.initialUrl || 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
    const debugUrl = await new Promise((resolve, reject) => {
      let stderr = ''; const timer = setTimeout(() => reject(new Error(`Chromium CDP timeout: ${stderr.slice(-300)}`)), 20000)
      w.browser.stderr.on('data', data => { stderr += data; const match = stderr.match(/DevTools listening on (ws:\/\/\S+)/); if (match) { clearTimeout(timer); resolve(match[1]) } })
      w.browser.once('error', reject)
    })
    w.cdp = new WebSocket(debugUrl); await new Promise((resolve, reject) => { w.cdp.onopen = resolve; w.cdp.onerror = reject })
    let nextId = 0; const pending = new Map()
    w.cdp.onmessage = event => { const data = JSON.parse(event.data); if (pending.has(data.id)) { pending.get(data.id)(data); pending.delete(data.id) } }
    w.call = (method, params = {}, sessionId) => new Promise(resolve => { const id = ++nextId; pending.set(id, resolve); w.cdp.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) })) })
    w.attach = async targetId => (await w.call('Target.attachToTarget', { targetId, flatten: true })).result.sessionId
    w.target = async url => { const created = await w.call('Target.createTarget', { url }); return w.attach(created.result.targetId) }
    w.run = async (session, expression, userGesture = false) => {
      const result = await w.call('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture }, session)
      if (result.error) throw new Error(result.error.message)
      if (result.result?.exceptionDetails) throw new Error(`${expression.slice(0, 80)} -> ${result.result.exceptionDetails.exception?.description || result.result.exceptionDetails.text}`)
      return result.result?.result?.value
    }
    // Mở lại cùng hồ sơ: Chrome có lúc tự khôi phục tab Zalo cũ. Dùng tab đó, vì hai tab Zalo thì tiện ích đứng chờ.
    const zaloUrl = `http://127.0.0.1:${zalo.port}/`, restored = async () => (await w.call('Target.getTargets')).result.targetInfos.filter(t => t.type === 'page' && t.url.startsWith(zaloUrl))
    if (w.launched) await delay(1500)
    const old = w.launched ? await restored() : []
    w.launched = true
    w.zaloTab = old.length ? await w.attach(old[0].targetId) : await w.target(zaloUrl)
    for (const extra of old.slice(1)) await w.call('Target.closeTarget', { targetId: extra.targetId })
    await delay(1500)
    w.popup = await w.target(`chrome-extension://${extId}/${popupPage}`)
    for (let i = 0; i < 50; i++) { await delay(200); if (await w.run(w.popup, '!!globalThis.chrome?.runtime?.sendMessage').catch(() => false)) break }
    await w.attachWorker()
  }
  w.attachWorker = async () => {
    await w.state() // đánh thức phần nền
    const info = (await w.call('Target.getTargets')).result.targetInfos.find(x => x.type === 'service_worker' && x.url.startsWith(`chrome-extension://${extId}/`))
    assert.ok(info, 'không thấy service worker của tiện ích')
    w.sw = await w.attach(info.targetId)
    await w.run(w.sw, `globalThis.__testPaceScale = ${options.paceScale ?? 0.01}`) // chỉ rút độ ngẫu nhiên; khoảng cách tối thiểu 15 giây luôn thật
  }
  /** Cho phần nền ngủ rồi đánh thức: bộ nhớ trong (liveRunId...) mất, storage và IndexedDB còn. */
  w.restartWorker = async () => {
    await w.call('ServiceWorker.enable', {}, w.popup); await w.call('ServiceWorker.stopAllWorkers', {}, w.popup); await delay(500)
    await w.attachWorker()
  }
  w.close = async () => {
    try { w.cdp?.close() } catch {}
    try { w.browser?.kill('SIGKILL') } catch {}
    await delay(500)
    await new Promise(resolve => { crm.server.closeAllConnections?.(); crm.server.close(resolve) })
    for (const socket of zalo.sockets) socket.destroy() // ổ cắm WebSocket đã tách khỏi máy chủ http nên closeAllConnections không đóng được
    await new Promise(resolve => { zalo.server.closeAllConnections?.(); zalo.server.close(resolve) })
    rmSync(root, { recursive: true, force: true, maxRetries: 5 })
  }
  w.relaunch = async () => { try { w.cdp?.close() } catch {}; try { w.browser?.kill('SIGKILL') } catch {}; await delay(800); await w.launch() }
  /** Tắt hẳn Chromium rồi mở lại cùng hồ sơ: mất storage.session và bộ nhớ, còn storage.local và IndexedDB. */
  w.killBrowser = async () => { try { w.cdp?.close() } catch {}; try { w.browser?.kill('SIGKILL') } catch {}; await delay(800) }
  w.restartBrowser = async () => { await w.killBrowser(); await w.launch() }
  /** Bản độc lập: bấm Bắt đầu trên trang Bắt đầu, không có CRM nào. */
  w.begin = async (name = zalo.name) => {
    await w.waitFor(async () => w.run(w.popup, `document.querySelector('#account').textContent.includes(${JSON.stringify(name)}) && !document.querySelector('#start').disabled`), 'trang Bắt đầu không nhận ra tài khoản')
    await w.run(w.popup, "document.querySelector('#start').click()", true)
    await w.waitFor(async () => (await w.state()).connected, 'bấm Bắt đầu mà chưa vào được', 30000)
  }
  /** Mọi dòng của một bảng trong kho riêng của bản độc lập. */
  w.rows = async name => JSON.parse(await w.run(w.popup, `new Promise((res,rej)=>{const r=indexedDB.open('vni-zalo-local');r.onerror=()=>rej(r.error);r.onsuccess=()=>{const db=r.result;if(!db.objectStoreNames.contains('${name}')){db.close();return res('[]')}const q=db.transaction('${name}').objectStore('${name}').getAll();q.onsuccess=()=>{db.close();res(JSON.stringify(q.result))}}})`))
  /** Trang riêng gửi việc cho phần nền kèm phiên hiện tại. */
  w.op = async (op, extra = {}) => { const { session, account } = await w.state(); return w.sendMessage({ type: 'local', op, session, uid: account, ...extra }) }
  w.waitFor = async (fn, message, timeout = 15000) => {
    const until = Date.now() + timeout
    while (Date.now() < until) { if (await fn()) return; await delay(200) }
    let extra = ''
    try { extra = ` | activeRun=${JSON.stringify(await w.store('activeRun'))} nextActiveAt=${JSON.stringify(await w.store('nextActiveAt'))} pendingReports=${JSON.stringify(await w.store('pendingReports'))} halt=${JSON.stringify(await w.store('activeHalt'))} history=${JSON.stringify(await w.store('history'))} session=${JSON.stringify(await w.allSession())}` } catch {}
    extra += ` | crm=${JSON.stringify(crm.log.filter(r => r.path.startsWith('active-calls')).map(r => [r.method, r.path]))} grants=${crm.grants.length} zalo=${zalo.requests.map(r => r.kind)} halt=${JSON.stringify([...crm.channels.values()].map(c => c.haltReason))}`
    assert.fail(`${typeof message === 'function' ? await message() : message}${extra}`)
  }
  w.state = async () => JSON.parse(await w.run(w.popup, "chrome.runtime.sendMessage({type:'get-state'}).then(x=>JSON.stringify(x))"))
  w.report = async () => JSON.parse(await w.run(w.popup, "chrome.runtime.sendMessage({type:'technical-report'}).then(x=>JSON.stringify(x))"))
  w.store = async key => JSON.parse(await w.run(w.popup, `chrome.storage.local.get(${JSON.stringify(key)}).then(x=>JSON.stringify(x[${JSON.stringify(key)}]??null))`))
  w.setStore = values => w.run(w.popup, `chrome.storage.local.set(${JSON.stringify(values)}).then(()=>1)`)
  w.allStorage = () => w.run(w.popup, 'chrome.storage.local.get(null).then(x=>JSON.stringify(x))')
  w.allSession = () => w.run(w.popup, 'chrome.storage.session.get(null).then(x=>JSON.stringify(x))')
  w.idb = async name => JSON.parse(await w.run(w.popup, `new Promise((res,rej)=>{const r=indexedDB.open('zalo-crm-inbox');r.onerror=()=>rej(r.error);r.onsuccess=()=>{const q=r.result.transaction('${name}').objectStore('${name}').getAll();q.onsuccess=()=>res(JSON.stringify(q.result))}})`))
  w.idbPut = (name, rows) => w.run(w.popup, `new Promise((res,rej)=>{const r=indexedDB.open('zalo-crm-inbox');r.onerror=()=>rej(r.error);r.onsuccess=()=>{const tx=r.result.transaction('${name}','readwrite');const s=tx.objectStore('${name}');for(const row of ${JSON.stringify(rows)})s.put(row);tx.oncomplete=()=>res(1)}})`)
  w.sendMessage = message => run(w, message)
  w.pair = async (uidName = 'Tài khoản công việc') => {
    await w.waitFor(async () => (await w.run(w.popup, "document.querySelector('#account-name').textContent"))?.includes(uidName), `không nhận ra tài khoản (popup=${await w.run(w.popup, "document.querySelector('#account-name').textContent")}; trang=${await w.run(w.zaloTab, 'JSON.stringify(performance.getEntriesByType("resource").map(e=>e.name))')})`)
    // Một nút: phần nền mở tab CRM giả, trang nối cổng, xin token, phần nền đổi token + verifier lấy mã thiết bị.
    await w.run(w.popup, "document.querySelector('#connect-button').click()", true)
    await w.waitFor(async () => (await w.state()).connected, async () => `ghép nối không thành công (luồng=${JSON.stringify((await w.state()).connect)})`, 30000)
  }
  /** Mỗi nhóm có một tin thụ động (JSON.parse của trang) để vào danh sách chọn; CRM đã nhận PUT chats thì nhóm "sendable". */
  w.touchGroups = ids => w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify(ids.map(id => ({ msgId: `p-${id}-${Date.now()}`, uidFrom: 'member-1', idTo: id, dName: 'Thành viên', ts: String(Date.now()), msgType: 'webchat', content: 'x' })))}); 1`)
  w.alarmTicks = async (n = 5) => { for (let i = 0; i < n; i++) { await w.run(w.sw, 'runActive().then(()=>1)'); await delay(500) } }
  w.openZaloTab = async () => (await w.call('Target.createTarget', { url: `http://127.0.0.1:${zalo.port}/` })).result.targetId
  w.closeTab = targetId => w.call('Target.closeTarget', { targetId })
  w.startHistory = () => w.setStore({ history: { uid: zalo.uid, status: 'running', reason: '', eligibleAt: 0 } })
  return w
}
const run = (w, message) => w.run(w.popup, `chrome.runtime.sendMessage(${JSON.stringify(message)}).then(x=>JSON.stringify(x))`).then(JSON.parse)
export { run as sendOwn }
