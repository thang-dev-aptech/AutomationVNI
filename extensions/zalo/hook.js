// Chạy trong trang Zalo Web. Chỉ nghe: không gửi gói, không gọi API, không sửa dữ liệu trang nhận được.
(() => {
  'use strict'
  try {
    const core = globalThis.ZaloExtensionCore
    delete globalThis.ZaloExtensionCore
    if (!core || globalThis.__crmZaloReadHook) return
    Object.defineProperty(globalThis, '__crmZaloReadHook', { value: true })
    const stringify = JSON.stringify
    const quiet = fn => { try { fn() } catch { /* không được làm hỏng trang */ } }
    const emit = event => quiet(() => document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: stringify(event) })))
    const emitMessages = (messages, source) => { if (messages.length) emit({ kind: 'messages', source, messages }) }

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
    // Cầu nối nạp sau hook: phát lại những gì đã biết.
    document.addEventListener('crm-zalo-bridge-ready', () => {
      emit({ kind: 'hook-ready' })
      if (hidden) emit({ kind: 'hidden', ids: hidden })
      emitAccount()
      if (groups.length) emit({ kind: 'groups', groups })
    })
    const readObject = value => {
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
    const chains = new WeakMap()
    const enqueue = (data, channel, source) => {
      const next = (chains.get(channel) || Promise.resolve()).then(async () => {
        const frame = core.readFrame(data instanceof Blob ? await data.arrayBuffer() : data)
        if (!frame) return
        if (frame.cmd === 1 && frame.subCmd === 1 && typeof frame.body?.key === 'string') { keys.set(channel, frame.body.key); return }
        if (!core.SOCKET_COMMANDS.has(frame.cmd) || typeof frame.body?.data !== 'string') return
        try {
          const messages = core.eventsFromSocket(frame.cmd, await core.decodeBody(frame.body, keys.get(channel)), ownUid())
          emit({ kind: 'packet', command: frame.cmd })
          emitMessages(messages, 'socket')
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
