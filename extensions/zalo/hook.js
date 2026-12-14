// Chạy trong trang Zalo Web. Chỉ nghe, trừ hai việc khi phần nền yêu cầu: gửi lệnh xin tin cũ (cmd 510/511) và hỏi tên nhóm (một lần POST getmg-v2, như getGroupInfo của zca-js). Không gửi tin, không sửa dữ liệu trang nhận được.
(() => {
  'use strict'
  try {
    const core = globalThis.ZaloExtensionCore
    delete globalThis.ZaloExtensionCore
    if (!core || globalThis.__crmZaloReadHook) return
    Object.defineProperty(globalThis, '__crmZaloReadHook', { value: true })
    const stringify = JSON.stringify
    // Bản gốc, lưu trước khi trang kịp bọc: hỏi tên nhóm dùng fetch gốc và không đi qua lớp đọc JSON.parse bên dưới.
    const nativeFetch = globalThis.fetch
    const nativeParse = JSON.parse
    const quiet = fn => { try { fn() } catch { /* không được làm hỏng trang */ } }
    const emit = event => quiet(() => document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: stringify(event) })))
    const emitMessages = (messages, source, command) => { if (messages.length) emit({ kind: 'messages', source, messages, ...(command ? { command } : {}) }) }

    // Mã tài khoản nằm ở thông tin đăng nhập, tên nằm ở hồ sơ: hai gói về riêng, không theo thứ tự cố định.
    let loginUid = ''
    let profile = null
    let groups = []
    let hidden = null
    const account = () => {
      const uid = loginUid || profile?.uid || ''
      return uid ? { kind: 'account', uid, name: profile?.uid === uid ? profile.name : '', fromLogin: !!loginUid } : null
    }
    const emitAccount = () => { const value = account(); if (value) emit(value) }
    const ownUid = () => loginUid || profile?.uid || ''
    // Báo hook đã chạy và phát lại những gì đã biết. Gọi hai lần: ngay khi hook khởi động (cầu nối có thể đã nạp trước) và khi cầu nối báo sẵn sàng (cầu nối có thể nạp sau). Thứ tự nạp giữa hai thế giới không được đảm bảo.
    const announce = () => {
      emit({ kind: 'hook-ready' })
      if (hidden) emit({ kind: 'hidden', ids: hidden })
      emitAccount()
      if (groups.length) emit({ kind: 'groups', groups })
    }
    document.addEventListener('crm-zalo-bridge-ready', announce)
    announce()
    // Chỉ báo true/false: nội dung khoá phiên không bao giờ rời khỏi trang.
    let sessionKeySeen = false
    // Khoá và địa chỉ dịch vụ nhóm lấy từ thông tin đăng nhập; chỉ nằm trong bộ nhớ trang, không bao giờ được phát ra.
    let groupKey = ''
    let groupMap = null
    const readObject = value => {
      for (const layer of [value, value?.data, value?.data?.data]) {
        if (layer && typeof layer === 'object' && typeof layer.zpw_enk === 'string') { groupKey = layer.zpw_enk; groupMap = layer.zpw_service_map_v3 || layer.zpw_service_map || null }
      }
      if (!sessionKeySeen && [value, value?.data, value?.data?.data].some(v => v && typeof v === 'object' && typeof v.zpw_enk === 'string')) { sessionKeySeen = true; emit({ kind: 'session-key-seen', value: true }) }
      const found = core.readShape(value, ownUid())
      const before = stringify(account())
      if (found.loginUid) { if (loginUid && loginUid !== found.loginUid) profile = null; loginUid = found.loginUid }
      if (found.profile) profile = found.profile
      if (found.hidden) { hidden = found.hidden; emit({ kind: 'hidden', ids: hidden }) }
      if (stringify(account()) !== before) emitAccount()
      if (found.groups?.length) { groups = [...groups, ...found.groups].slice(-1000); emit({ kind: 'groups', groups: found.groups }) }
      return found.messages || []
    }

    // Khoá chỉ nằm trong bộ nhớ của trang. Giữ đúng thứ tự: gói có khoá xử lý xong trước gói cần khoá.
    const keys = new WeakMap()
    const NativeWebSocket = globalThis.WebSocket
    const socketSeq = new WeakMap() // số thứ tự tăng dần, gán lúc socket nhận khoá phiên
    let seqCount = 0
    let keySocket = null // socket mới nhất đã nhận khoá phiên (chỉ WebSocket của trang, không phải Worker)
    const chains = new WeakMap()
    const enqueue = (data, channel, source) => {
      const next = (chains.get(channel) || Promise.resolve()).then(async () => {
        const frame = core.readFrame(data instanceof Blob ? await data.arrayBuffer() : data)
        if (!frame) return
        if (frame.cmd === 1 && frame.subCmd === 1 && typeof frame.body?.key === 'string') { keys.set(channel, frame.body.key); socketSeq.set(channel, ++seqCount); quiet(() => { if (typeof NativeWebSocket === 'function' && channel instanceof NativeWebSocket) keySocket = channel }); return }
        if (!core.SOCKET_COMMANDS.has(frame.cmd) || typeof frame.body?.data !== 'string') return
        try {
          const payload = await core.decodeBody(frame.body, keys.get(channel))
          const messages = core.eventsFromSocket(frame.cmd, payload, ownUid())
          const errorCode = core.errorCodeOf(frame.body, payload) // chỉ số nguyên: phần nền dừng lượt thử khi Zalo báo lỗi
          emit({ kind: 'packet', command: frame.cmd, ...(errorCode ? { errorCode } : {}) })
          emitMessages(messages, 'socket', frame.cmd)
        } catch (error) {
          emit({ kind: 'decode-error', command: frame.cmd, error: String(error?.message || error?.name || 'decode').slice(0, 40) })
        }
      }).catch(() => {})
      chains.set(channel, next)
    }
    const wrap = (name, listen) => quiet(() => {
      const Original = globalThis[name]
      if (typeof Original !== 'function') return
      globalThis[name] = new Proxy(Original, {
        construct(target, args, newTarget) {
          const instance = Reflect.construct(target, args, newTarget)
          quiet(() => instance.addEventListener('message', event => quiet(() => listen(event.data, instance))))
          return instance
        },
      })
    })
    wrap('WebSocket', (data, socket) => enqueue(data, socket, 'socket'))
    wrap('Worker', (value, worker) => {
      if (core.toBytes(value) || value instanceof Blob) enqueue(value, worker, 'socket')
      else if (value && typeof value === 'object') emitMessages(readObject(value), 'page')
    })
    // Hỏi tên nhóm: một lần POST tới dịch vụ nhóm của Zalo (địa chỉ đã kiểm tra), giải mã rồi đưa tên qua đường đọc dữ liệu thường. Chỉ trả { ok, reason, count }.
    let askingNames = false
    const versionOf = () => core.pickVersion(performance.getEntriesByType('resource').map(entry => entry.name))
    const askGroupNames = async (ids, dryRun) => {
      if (!core.keyBytes(groupKey)) return { reason: 'khong-co-khoa' }
      const base = core.groupBase(groupMap)
      if (!base) return { reason: 'khong-co-dia-chi' }
      const version = versionOf()
      if (!version) return { reason: 'khong-ro-phien-ban' }
      if (!Array.isArray(ids) || !ids.length || ids.length > core.NAME_BATCH || !ids.every(core.validGroupId)) return { reason: 'sai-du-lieu' }
      if (dryRun) return { reason: 'san-sang' }
      if (askingNames) return { reason: 'dang-chay' }
      askingNames = true
      try {
        const body = await core.groupNamesBody(groupKey, ids)
        let response
        const controller = new AbortController()
        const timer = setTimeout(() => controller.abort(), 15000)
        try {
          const reply = await nativeFetch.call(globalThis, `${base}/api/group/getmg-v2?zpw_ver=${version.ver}&zpw_type=${version.type}`, { method: 'POST', body, credentials: 'include', signal: controller.signal })
          if (!reply.ok) return { reason: 'loi-mang' }
          response = nativeParse(await reply.text())
        } catch { return { reason: 'loi-mang' } } finally { clearTimeout(timer) }
        let decoded
        try { decoded = await core.readGroupNames(groupKey, response) } catch { return { reason: 'loi-giai-ma' } }
        if (decoded.errorCode) return { reason: `loi-zalo-${decoded.errorCode}` }
        if (!decoded.payload) return { reason: 'sai-du-lieu' }
        const found = core.namesFor(decoded.payload, ids)
        readObject(found) // tên đi theo sự kiện 'groups' như mọi nguồn khác
        return { reason: 'da-gui', count: Object.keys(found.data.gridInfoMap).length }
      } catch { return { reason: 'loi-giai-ma' } } finally { askingNames = false }
    }
    // Lệnh xin tin cũ từ phần nền (qua cầu nối). Gửi trên đúng socket đã nhận khoá phiên; tự chặn (cố định 30000 ms) nếu hai lần gửi trên cùng một socket cách nhau dưới 30 giây.
    const lastSentAt = new WeakMap() // theo từng socket
    let reqCount = 0
    document.addEventListener('crm-zalo-command', event => quiet(() => {
      let command
      try { command = JSON.parse(String(event.detail || '')) } catch { return }
      if (command && command.kind === 'request-group-names' && typeof command.id === 'string' && command.id.length <= 100) {
        askGroupNames(command.ids, command.dryRun === true).then(answer => emit({ kind: 'request-result', id: command.id, ok: answer.reason === 'da-gui' || answer.reason === 'san-sang', reason: answer.reason, count: answer.count || 0 }))
        return
      }
      if (!command || command.kind !== 'request-old' || typeof command.id !== 'string' || command.id.length > 100) return
      const result = reason => emit({ kind: 'request-result', id: command.id, ok: reason === 'da-gui', reason, socketSeq: socketSeq.get(keySocket) || 0 })
      try {
        const bytes = core.encodeOldRequest(command.cmd, command.lastId ?? null, `crm_${++reqCount}`)
        if (!bytes) return result('sai-lenh')
        if (!keySocket || keySocket.readyState !== 1) return result('khong-co-socket')
        // Lệnh thứ hai phải đi trên đúng socket đã gửi lệnh thứ nhất (trang có thể đã nối lại).
        if (command.expectSocketSeq !== undefined && command.expectSocketSeq !== socketSeq.get(keySocket)) return result('khac-socket')
        if (Date.now() - (lastSentAt.get(keySocket) || 0) < 30000) return result('qua-som')
        lastSentAt.set(keySocket, Date.now())
        keySocket.send(bytes)
        result('da-gui')
      } catch { result('khong-co-socket') }
    }))
    // Trang tự giải mã phản hồi HTTP rồi gọi JSON.parse: đọc kết quả ở đó nên không cần tới khoá phiên.
    JSON.parse = new Proxy(JSON.parse, {
      apply(target, self, args) {
        const result = Reflect.apply(target, self, args)
        if (result && typeof result === 'object') quiet(() => emitMessages(readObject(result), 'page'))
        return result
      },
    })
  } catch { /* không được làm hỏng trang */ }
})()
