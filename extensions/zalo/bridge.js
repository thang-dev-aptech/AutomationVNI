// Cầu nối giữa trang Zalo và tiện ích. Giữ mã tài khoản của tab này suốt đời trang, vì phần nền có thể bị Chrome cho ngủ bất kỳ lúc nào.
(() => {
  'use strict'
  // Không dùng core.js ở đây: Chrome không nạp lại cùng một tệp cho thế giới ISOLATED khi mục MAIN cùng giai đoạn đã nạp nó (đo bằng test Chromium),
  // nên cầu nối chỉ kiểm dạng của lý do; danh sách đóng do phần nền kiểm bằng core (C.preReason/C.afterReason/C.classifyFire).
  const MAX_WAITING = 2000
  const MAX_RESULT_MESSAGES = 50 // chỉ áp cho kết quả lịch sử; sự kiện thụ động giữ giới hạn của 1.3.0
  const MAX_PHOTO_BASE64 = Math.ceil(8 * 1024 * 1024 / 3) * 4
  let hookReady = false
  let docId = crypto.randomUUID() // mỗi lần trang tải có một mã riêng; lệnh `renew-doc` đổi mã khi trang còn sống mà phần nền tưởng đã rời
  let docOrigin = performance.timeOrigin // tài liệu tải sau có timeOrigin lớn hơn: phần nền chỉ cho tài liệu hiện hành đi tiếp
  let uid = ''
  let waiting = [] // tới trước khi biết là tài khoản nào: chỉ giữ trong bộ nhớ
  let chain = Promise.resolve()
  const pending = new Map() // id lệnh → hàm trả lời
  let commandCount = 0
  // Lựa chọn đưa bạn bè phần nền đang bật cho tài liệu này: { uid, version }. Chỉ lấy từ lệnh của phần nền: script trong trang tự phát
  // được lệnh tới hook, nên tên, ảnh bạn bè và ảnh người gửi chỉ qua cầu nối khi khớp lựa chọn giữ ở đây.
  let sharing = null
  const allowed = (version, owner) => !!sharing && version === sharing.version && (!owner || owner === sharing.uid)
  /** Bỏ riêng ảnh người gửi không khớp lựa chọn; nội dung tin giữ nguyên. */
  const gatePhotos = (messages, owner) => messages.map(message => {
    if (!message || typeof message !== 'object' || !('senderAvatar' in message || 'peopleVersion' in message) || allowed(message.peopleVersion, owner)) return message
    const { senderAvatar: _photo, peopleVersion: _version, ...rest } = message
    return rest
  })
  const pause = ms => new Promise(resolve => setTimeout(resolve, ms))
  // `uid` của lần gửi được chốt lúc đưa vào hàng đợi: thử lại không đọc lại UID hiện tại.
  const deliver = async (data, sendUid) => {
    let gone = false
    for (let attempt = 0; attempt < 4; attempt++) {
      try {
        const answer = await chrome.runtime.sendMessage({ type: 'page-event', uid: sendUid, data })
        if (answer?.ok) return
        gone = answer?.gone === true
      } catch { if (!chrome.runtime?.id) return } // tiện ích vừa được cập nhật: tab cần tải lại
      await pause(500 * 2 ** attempt)
      if (gone) data = { ...data, docId, docOrigin } // trong lúc chờ có thể đã được cấp mã mới
    }
  }
  const forward = data => {
    const sendUid = typeof data.ownerUid === 'string' && data.ownerUid ? data.ownerUid : data.kind === 'account' ? data.uid : uid
    const stamped = { ...data, docId, docOrigin }
    if (Array.isArray(data.messages)) stamped.messages = gatePhotos(data.messages, data.ownerUid)
    chain = chain.then(() => deliver(stamped, sendUid))
  }
  forward({ kind: 'page-start' }) // trước mọi dữ liệu của trang này
  const OWNED = ['open-chat', 'messages', 'groups', 'hidden', 'profile', 'conversations', 'names', 'friend-flags']
  const clean = data => {
    const phase = data.phase === 'sau-phat' ? 'sau-phat' : 'truoc-phat'
    const shaped = typeof data.reason === 'string' && /^[a-z0-9-]{1,40}$/.test(data.reason) ? data.reason : null
    const reason = shaped ?? (phase === 'sau-phat' ? 'khong-ro' : 'sai-lenh')
    const ok = data.ok === true && (phase === 'sau-phat' ? reason === 'da-gui' : reason === 'san-sang')
    const out = { ok, phase, reason, docId, count: Number.isSafeInteger(data.count) && data.count >= 0 ? Math.min(data.count, 50) : 0 }
    if (Number.isSafeInteger(data.ageMs) && data.ageMs >= 0) out.ageMs = data.ageMs
    if (['found', 'not_found', 'unavailable', 'friend', 'invited'].includes(data.friendResult)) out.friendResult = data.friendResult
    if (data.friendResult === 'found' && typeof data.peerUid === 'string' && /^\d{1,30}$/.test(data.peerUid)) out.peerUid = data.peerUid
    if (Number.isSafeInteger(data.errorCode) && data.errorCode !== 0) out.errorCode = data.errorCode
    if (ok && phase === 'sau-phat' && typeof data.msgId === 'string' && /^[1-9]\d{0,29}$/.test(data.msgId)) out.msgId = data.msgId
    if (out.msgId) for (const key of ['photoUrl', 'thumbUrl']) if (typeof data[key] === 'string' && data[key].length <= 1000 && /^https?:\/\//.test(data[key])) out[key] = data[key]
    if (ok && phase === 'sau-phat' && Array.isArray(data.messages)) {
      out.messages = gatePhotos(data.messages.slice(0, MAX_RESULT_MESSAGES).filter(m => m && typeof m === 'object'), data.ownerUid)
      out.next = typeof data.next === 'string' && /^\d{1,30}$/.test(data.next) ? data.next : null
      for (const flag of ['hasMore', 'isOld', 'isFiltered']) out[flag] = data[flag] === 1 ? 1 : 0
    }
    // Số đo thành viên: dựng lại đúng sáu trường số và đúng/sai ngay tại đây, để mã hay tên không bao giờ rời trang.
    if (ok && phase === 'sau-phat' && Array.isArray(data.thanhVien)) {
      const count = value => Number.isSafeInteger(value) && value >= 0 && value <= 100000 ? value : null, flag = value => typeof value === 'boolean' ? value : null
      out.thanhVien = data.thanhVien.slice(0, 20).map(row => ({
        tong: count(row?.tong), trongMemVer: count(row?.trongMemVer), trongCurrent: count(row?.trongCurrent),
        conThem: flag(row?.conThem), khoaXem: flag(row?.khoaXem), laQuanTri: flag(row?.laQuanTri),
      }))
    }
    // Người trong nhóm nhân viên đang mở: dựng lại đúng mã và tên; nhóm khoá thì chỉ còn một chữ "khoá".
    if (ok && phase === 'sau-phat' && data.nguoiNhom && typeof data.nguoiNhom === 'object') {
      const { khoa, khongCo, ds, thieu } = data.nguoiNhom
      out.nguoiNhom = khoa === true ? { khoa: true } : khongCo === true || !Array.isArray(ds) ? { khongCo: true }
        : { ds: ds.slice(0, 500).filter(row => /^\d{1,30}$/.test(typeof row?.id === 'string' ? row.id : '')).map(row => ({ id: row.id, ten: text(row.ten, 100), ...(row.anh ? { anh: text(row.anh, 500) } : {}) })), thieu: thieu === true }
    }
    // Danh sách bạn bè: mã người và cờ "đã đủ". Đã đồng ý thì thêm tên, ảnh: dựng lại từng dòng đúng ba trường, phải kèm số phiên bản.
    if (ok && phase === 'sau-phat' && Array.isArray(data.banBe?.ds)) {
      const { ds, du, nguoi, phienBan, cat } = data.banBe, isId = id => typeof id === 'string' && /^\d{1,30}$/.test(id)
      out.banBe = { ds: ds.slice(0, 20000).filter(isId), du: du === true }
      if (Array.isArray(nguoi) && Number.isSafeInteger(phienBan) && allowed(phienBan, data.ownerUid)) Object.assign(out.banBe, {
        nguoi: nguoi.slice(0, 5000).filter(row => isId(row?.id)).map(row => ({
          id: row.id, name: text(row.name, 200).toWellFormed(),
          avatar: typeof row.avatar === 'string' && row.avatar.length <= 500 && /^https:\/\/[^\s]+$/.test(row.avatar) ? row.avatar : '',
        })),
        phienBan, cat: cat === true,
      })
    }
    // Tải thêm chat cũ: chỉ mã chat, số tin và mã tin cũ nhất.
    const idsOf = (value, max) => value.slice(0, max).filter(id => typeof id === 'string' && /^\d{1,30}$/.test(id))
    if (ok && phase === 'sau-phat' && Array.isArray(data.nhomCu?.ds)) out.nhomCu = { ds: idsOf(data.nhomCu.ds, 2000) }
    if (ok && phase === 'sau-phat' && Array.isArray(data.chatCu?.ds)) out.chatCu = { ds: idsOf(data.chatCu.ds, 2000), tin: Number.isSafeInteger(data.chatCu.tin) && data.chatCu.tin >= 0 ? data.chatCu.tin : 0, cuNhat: idsOf([data.chatCu.cuNhat], 1)[0] || '' }
    if (typeof data.coImei === 'boolean') out.coImei = data.coImei
    if (typeof data.coMaTrongKho === 'boolean') out.coMaTrongKho = data.coMaTrongKho
    if (typeof data.coDiaChiLichSu === 'boolean') out.coDiaChiLichSu = data.coDiaChiLichSu
    // Báo cáo dạng gói (công cụ đo): chỉ chuyển mảng và số; phần nền kiểm từng dòng bằng core.cleanShapes/cleanStores.
    // Dòng bị cắt vì quá 150 được cộng vào `khac`.
    let khac = Number.isSafeInteger(data.khac) && data.khac >= 0 ? data.khac : null
    if (Array.isArray(data.hinhGoi)) { out.hinhGoi = data.hinhGoi.slice(0, 150); if (data.hinhGoi.length > 150) khac = (khac || 0) + data.hinhGoi.length - 150 }
    if (data.bangBen && typeof data.bangBen === 'object' && !Array.isArray(data.bangBen)) out.bangBen = data.bangBen
    if (Array.isArray(data.khoTrang)) out.khoTrang = data.khoTrang.slice(0, 20)
    if (Array.isArray(data.truongTin)) out.truongTin = data.truongTin.slice(0, 40) // phần nền dựng lại { ten, kieu } bằng core.cleanFieldRows
    if (Array.isArray(data.banGhiKho)) out.banGhiKho = data.banGhiKho.slice(0, 100) // phần nền dựng lại đúng { kho, dang, n } bằng core.cleanRecordRows
    if (khac !== null) out.khac = khac
    return out
  }
  document.addEventListener('crm-zalo-event', event => {
    let data
    try { data = JSON.parse(String(event.detail || '')) } catch { return }
    if (!data || typeof data !== 'object') return
    hookReady = true // mọi sự kiện đúng dạng từ hook đều chứng tỏ hook đang chạy, kể cả khi hook-ready tới trước lúc cầu nối nghe
    if (data.kind === 'hook-ready') return
    if (data.kind === 'request-result') { pending.get(data.id)?.(clean(data)); return } // kết quả lệnh: không chuyển cho phần nền như sự kiện thường
    if (OWNED.includes(data.kind)) {
      if (typeof data.ownerUid === 'string' && data.ownerUid) { forward(data); return } // chủ do hook gắn: giữ nguyên qua mọi lần thử lại
      if (!uid) { waiting = [...waiting, data].slice(-MAX_WAITING); return } // chưa có chủ: đợi UID đầu tiên cầu nối biết
      forward({ ...data, ownerUid: uid })
      return
    }
    if (data.kind === 'account' && typeof data.uid === 'string' && data.uid) {
      if (uid && uid !== data.uid) waiting = []
      uid = data.uid
      forward(data)
      for (const held of waiting.splice(0)) forward({ ...held, ownerUid: uid })
      return
    }
    forward(data)
  })
  /** Gửi lệnh vào trang và đợi kết quả. `onTimeout` là câu trả lời khi hết giờ. */
  const command = (reply, body, ms, onTimeout) => {
    const id = `${Date.now()}_${++commandCount}`
    const timer = setTimeout(() => { pending.delete(id); reply(onTimeout) }, ms)
    pending.set(id, result => { clearTimeout(timer); pending.delete(id); reply(result) })
    document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ ...body, id }) }))
  }
  const before = (reason, extra = {}) => ({ ok: false, phase: 'truoc-phat', reason, docId, count: 0, ...extra })
  const text = (value, max) => typeof value === 'string' ? value.slice(0, max) : ''
  chrome.runtime.onMessage.addListener((message, _sender, reply) => {
    if (message?.type === 'probe') { reply({ hookReady, uid, docId, docOrigin }); return }
    if (message?.type === 'renew-doc') {
      // Trang đổi địa chỉ tại chỗ: Chrome vẫn báo "loading" nên phần nền đã bỏ mã cũ. Đổi mã rồi báo lại từ đầu như một trang vừa tải.
      if (message.docId !== docId) { reply({ ok: false }); return }
      docId = crypto.randomUUID()
      sharing = null
      // Chỉ nhỉnh hơn mốc phần nền đang giữ, không lấy giờ hiện tại: nếu trang này đang rời đi thì trang mới (timeOrigin là lúc bắt đầu
      // điều hướng, có thể trước lệnh này) vẫn phải lớn hơn để thay được nó.
      docOrigin = Math.max(docOrigin, Number.isFinite(message.after) ? message.after : 0) + 1
      forward({ kind: 'page-start' })
      // Mã mới là như một trang vừa tải: hook bỏ lựa chọn đang giữ (trước khi phát lại), phần nền báo lại khi trang báo tài khoản.
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'people-share', id: `share_${++commandCount}`, uid: '', version: null }) }))
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'replay', id: `renew_${++commandCount}` }) }))
      reply({ ok: true })
      return
    }
    if (message?.type === 'people-share') { // lựa chọn đưa bạn bè; `version: null` là ngừng
      const version = Number.isSafeInteger(message.version) && message.version >= 0 ? message.version : null
      if (version === null) sharing = null // ngừng: bỏ trước mọi kiểm tra và trước khi báo trang
      // Lệnh bật phải đúng tài liệu. Lệnh ngừng thì tài liệu đang sống nhận luôn: phần nền có thể không còn biết mã của nó.
      if (version !== null && message.docId !== docId) { reply({ ok: false, reason: 'sai-tai-lieu', docId }); return }
      if (!hookReady) { reply({ ok: false, reason: 'chua-co-hook', docId }); return }
      const uid = typeof message.uid === 'string' && message.uid.length <= 200 ? message.uid : ''
      sharing = version === null ? null : { uid, version }
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'people-share', id: `share_${++commandCount}`, uid, version }) }))
      reply({ ok: true, docId })
      return
    }
    if (message?.type === 'replay') {
      // Lệnh phát lại tin chỉ tới đúng tài liệu đã báo danh sách ẩn: docId cũ (tài liệu trước của tab) thì từ chối, hook không nhận.
      if ((message.messages === true || message.list === true) && message.docId !== docId) { reply({ ok: false, reason: 'sai-tai-lieu' }); return }
      if (!hookReady) { reply({ ok: false, reason: 'chua-co-hook' }); return }
      const body = { kind: 'replay', id: `replay_${++commandCount}`, messages: message.messages === true }
      if (!body.messages && message.list === true) { body.list = true; if (typeof message.uid === 'string' && message.uid.length <= 64) body.uid = message.uid }
      if (body.messages) {
        if (Number.isSafeInteger(message.gen)) body.gen = message.gen
        if (typeof message.uid === 'string' && message.uid.length <= 64) body.uid = message.uid
      }
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify(body) }))
      reply({ ok: true, docId })
      return
    }
    if (message?.type === 'shape-report') {
      if (!hookReady) { reply(before('chua-co-hook')); return }
      command(reply, { kind: 'shape-report' }, 5000, before('chua-co-hook'))
      return true
    }
    if (message?.type === 'send-ready') {
      if (!hookReady) { reply(before('chua-co-hook')); return }
      command(reply, { kind: 'send-ready', uid: text(message.uid, 200) }, 5000, before('chua-co-hook'))
      return true
    }
    if (message?.type === 'prepare') {
      if (!hookReady) { reply(before('chua-co-hook')); return }
      const ids = Array.isArray(message.ids) ? message.ids.slice(0, 51).map(id => text(id, 201)) : [] // hơn 50 thì trang từ chối
      const body = {
        kind: 'prepare', task: text(message.task, 20), nonce: text(message.nonce, 40), uid: text(message.uid, 200), groupId: text(message.groupId, 40), ids,
        cursor: message.cursor === null || message.cursor === undefined ? null : text(message.cursor, 40), isOld: message.isOld,
      }
      if (typeof message.itemId === 'string' && message.itemId.length <= 40) body.itemId = message.itemId
      if (typeof message.peerUid === 'string' && /^\d{1,30}$/.test(message.peerUid)) body.peerUid = message.peerUid
      command(reply, body, 5000, before('chua-co-hook')) // prepare không bao giờ phát ra mạng
      return true
    }
    if (message?.type === 'upload') { // tải ảnh lên Zalo, chưa gửi cho khách: im lặng hay quá hạn vẫn là "trước phát"
      if (!hookReady || message.expectDocId !== docId) { reply(before(hookReady ? 'khac-ban-chuan-bi' : 'chua-co-hook')); return }
      const { width, height, size, extension } = message.photo && typeof message.photo === 'object' ? message.photo : {}
      command(reply, {
        kind: 'upload', nonce: text(message.nonce, 40), ttlMs: message.ttlMs, threadId: text(message.threadId, 41), isGroup: message.isGroup === true,
        text: typeof message.text === 'string' && message.text.length <= 2000 ? message.text : null, clientId: text(message.clientId, 31),
        photo: { width, height, size, extension: text(extension, 10) }, data: typeof message.data === 'string' && message.data.length <= MAX_PHOTO_BASE64 ? message.data : null,
      }, 43000, before('loi-tai-anh'))
      return true
    }
    if (message?.type === 'fire') {
      // Gửi tin bắt buộc nêu tài liệu đã chuẩn bị; các việc khác như cũ.
      const sending = ['threadId', 'isGroup', 'text', 'clientId', 'photo'].some(key => message[key] !== undefined)
      if (!hookReady || ((sending || message.expectDocId !== undefined) && message.expectDocId !== docId)) { reply(before(hookReady ? 'khac-ban-chuan-bi' : 'chua-co-hook')); return }
      const body = { kind: 'fire', nonce: text(message.nonce, 40), ttlMs: message.ttlMs }
      if (message.phone !== undefined) body.phone = typeof message.phone === 'string' && message.phone.length <= 20 ? message.phone : null
      if (message.message !== undefined) body.message = typeof message.message === 'string' && message.message.length <= 150 ? message.message : null
      // Gửi tin (send-text). Quá dài hay sai kiểu thì thành null để trang từ chối, không cắt.
      const short = (value, max) => typeof value === 'string' && value.length <= max ? value : null
      if (message.threadId !== undefined) body.threadId = short(message.threadId, 40)
      if (message.isGroup !== undefined) body.isGroup = typeof message.isGroup === 'boolean' ? message.isGroup : null
      if (message.text !== undefined) body.text = short(message.text, 2000)
      if (message.clientId !== undefined) body.clientId = short(message.clientId, 30)
      if (message.photo !== undefined) body.photo = message.photo === true
      command(reply, body, 20000, { ok: false, phase: 'sau-phat', reason: 'khong-ro', docId, count: 0 })
      return true
    }
    if (message?.type === 'request-group-names') { // kiểu 1.3 (không có giấy phép): chỉ còn dry run để đọc cờ sẵn sàng
      if (message.dryRun !== true) { reply(before('sai-lenh')); return }
      if (!hookReady) { reply(before('chua-co-hook')); return }
      command(reply, { kind: 'request-group-names', dryRun: true }, 5000, before('chua-co-hook'))
      return true
    }
  })
  document.dispatchEvent(new Event('crm-zalo-bridge-ready'))
})()
