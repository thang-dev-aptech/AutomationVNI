import { describe, expect, it, vi } from 'vitest'
import { BRIDGE_PORT_NAME, RECONNECT_MS, createExtensionBridge, readExtensionId, readStoreUrl } from '../features/zaloExtension/extensionBridge'

const ID = 'abcdefghijklmnopabcdefghijklmnop'
const CHALLENGE = 'A'.repeat(43)
const TOKEN = 'T'.repeat(43)

const fakeRuntime = () => {
  const ports = []
  const runtime = {
    lastError: undefined,
    connect: vi.fn((id, info) => {
      const listeners = { message: [], disconnect: [] }
      const port = {
        id, name: info.name, sent: [], disconnected: false,
        postMessage: (m) => port.sent.push(m),
        disconnect: () => { port.disconnected = true },
        onMessage: { addListener: (f) => listeners.message.push(f) },
        onDisconnect: { addListener: (f) => listeners.disconnect.push(f) },
        emit: (m) => listeners.message.forEach((f) => f(m)),
        drop: () => listeners.disconnect.forEach((f) => f()),
      }
      ports.push(port)
      return port
    }),
  }
  return { runtime, ports }
}

const timers = () => {
  const queue = []
  return {
    setTimer: (fn, ms) => { queue.push({ fn, ms }); return queue.length },
    clearTimer: () => {},
    run: () => { const item = queue.shift(); item?.fn(); return item },
    queue,
  }
}

const doc = (state = 'visible') => {
  const listeners = []
  return { visibilityState: state, addEventListener: (_, f) => listeners.push(f), removeEventListener: () => {}, fire: () => listeners.forEach((f) => f()) }
}

const flush = async () => { for (let i = 0; i < 5; i++) await Promise.resolve() }

const make = (over = {}) => {
  const { runtime, ports } = fakeRuntime()
  const t = timers()
  const events = []
  const statuses = []
  const logs = []
  const bridge = createExtensionBridge({
    extensionId: ID, runtime, getCanPair: () => true, requestPairToken: vi.fn(async () => ({ pairToken: TOKEN })),
    onStatus: (s) => statuses.push(s), onEvent: (e) => events.push(e), setTimer: t.setTimer, clearTimer: t.clearTimer,
    doc: doc(), logError: (code) => logs.push(code), ...over,
  })
  return { bridge, runtime, ports, t, events, statuses, logs }
}

describe('đọc cấu hình tiện ích', () => {
  it('chỉ nhận ID 32 chữ a-p và link Web Store https', () => {
    expect(readExtensionId({ VITE_ZALO_EXTENSION_ID: ID })).toBe(ID)
    expect(readExtensionId({ VITE_ZALO_EXTENSION_ID: 'xyz' })).toBeNull()
    expect(readExtensionId({})).toBeNull()
    expect(readStoreUrl({ VITE_ZALO_EXTENSION_STORE_URL: 'https://chromewebstore.google.com/detail/x/' + ID })).toContain('chromewebstore.google.com')
    expect(readStoreUrl({ VITE_ZALO_EXTENSION_STORE_URL: 'http://chromewebstore.google.com/x' })).toBeNull()
    expect(readStoreUrl({ VITE_ZALO_EXTENSION_STORE_URL: 'https://evil.example/x' })).toBeNull()
  })
})

describe('cổng nối CRM với tiện ích', () => {
  it('không có ID thì không thử nối, báo chưa cấu hình', () => {
    const a = make({ extensionId: null, chromeBrowser: true })
    a.bridge.start()
    expect(a.runtime.connect).not.toHaveBeenCalled()
    expect(a.statuses).toEqual(['unavailable'])
    expect(a.t.queue).toHaveLength(0)
  })

  it('Chrome chưa có runtime.connect (chưa cài tiện ích) thì báo chưa cài, không nối, không hẹn giờ', () => {
    for (const runtime of [undefined, {}]) {
      const b = make({ runtime, chromeBrowser: true })
      b.bridge.start()
      expect(b.runtime.connect).not.toHaveBeenCalled()
      expect(b.statuses).toEqual(['not-installed'])
      expect(b.t.queue).toHaveLength(0)
    }
  })

  it('trình duyệt không phải họ Chromium thì báo không hỗ trợ, không nối, không hẹn giờ', () => {
    const c = make({ runtime: undefined, chromeBrowser: false })
    c.bridge.start()
    expect(c.runtime.connect).not.toHaveBeenCalled()
    expect(c.statuses).toEqual(['unsupported'])
    expect(c.t.queue).toHaveLength(0)
  })

  it('không truyền chromeBrowser mà thiếu runtime thì như cũ: chưa cấu hình', () => {
    const d = make({ runtime: undefined })
    d.bridge.start()
    expect(d.statuses).toEqual(['unavailable'])
  })

  it('nối bằng tên cổng có phiên bản, chào kèm canPair; chưa từng ready mà đứt thì báo chưa cài', () => {
    const a = make()
    a.bridge.start()
    expect(a.runtime.connect).toHaveBeenCalledWith(ID, { name: BRIDGE_PORT_NAME })
    expect(a.ports[0].sent).toEqual([{ type: 'hello', protocol: 1, canPair: true }])
    a.ports[0].drop()
    expect(a.statuses).toEqual(['checking', 'not-installed'])
    expect(a.t.queue).toHaveLength(0)
  })

  it('tiện ích ready rồi đứt (phần nền ngủ) thì nối lại sau 2 giây', () => {
    const a = make()
    a.bridge.start()
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    expect(a.statuses).toEqual(['checking', 'connected'])
    expect(a.ports[0].sent.at(-1)).toEqual({ type: 'hello', protocol: 1, canPair: true })
    a.ports[0].drop()
    expect(a.statuses.at(-1)).toBe('checking')
    expect(a.t.run().ms).toBe(RECONNECT_MS)
    expect(a.ports).toHaveLength(2)
    a.ports[1].emit({ type: 'ready', protocol: 1 })
    expect(a.statuses.at(-1)).toBe('connected')
  })

  it('bỏ qua tin trước ready, tin sai phiên bản và pair-request méo', async () => {
    const a = make()
    a.bridge.start()
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00001', challenge: CHALLENGE })
    a.ports[0].emit({ type: 'ready', protocol: 2 })
    await flush()
    expect(a.statuses).toEqual(['checking'])
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'pair-request', requestId: 'bad id!', challenge: CHALLENGE })
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00001', challenge: 'short' })
    a.ports[0].emit(null)
    a.ports[0].emit('chuỗi')
    await flush()
    expect(a.bridge).toBeTruthy()
    expect(a.ports[0].sent.filter((m) => m.type !== 'hello')).toEqual([])
  })

  it('trả token cho đúng requestId, chặn yêu cầu chồng nhau và không ghi token ra console', async () => {
    let release
    const requestPairToken = vi.fn(() => new Promise((resolve) => { release = () => resolve({ pairToken: TOKEN }) }))
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})
    const log = vi.spyOn(console, 'log').mockImplementation(() => {})
    const a = make({ requestPairToken })
    a.bridge.start()
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00001', challenge: CHALLENGE, zaloName: 'Zalo\u0007 Tư vấn' })
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00002', challenge: CHALLENGE })
    await flush()
    expect(a.ports[0].sent).toContainEqual({ type: 'pair-error', requestId: 'req-00002', reason: 'busy' })
    release()
    await flush()
    expect(requestPairToken).toHaveBeenCalledTimes(1)
    expect(requestPairToken).toHaveBeenCalledWith(CHALLENGE)
    expect(a.ports[0].sent).toContainEqual({ type: 'pair-token', requestId: 'req-00001', pairToken: TOKEN })
    expect(a.events[0]).toEqual({ type: 'pairing', zaloName: 'Zalo Tư vấn' })
    const printed = [...warn.mock.calls, ...log.mock.calls].flat().map(String).join(' ')
    expect(printed).not.toContain(TOKEN)
    warn.mockRestore(); log.mockRestore()
  })

  it('không có quyền thì từ chối ngay, không xin token; lỗi máy chủ chỉ ghi mã lỗi', async () => {
    const a = make({ getCanPair: () => false })
    a.bridge.start()
    expect(a.ports[0].sent[0]).toEqual({ type: 'hello', protocol: 1, canPair: false })
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00001', challenge: CHALLENGE })
    await flush()
    expect(a.ports[0].sent).toContainEqual({ type: 'pair-error', requestId: 'req-00001', reason: 'no-permission' })

    const error = Object.assign(new Error('fail ' + TOKEN), { response: { status: 429 } })
    const b = make({ requestPairToken: vi.fn(async () => { throw error }) })
    b.bridge.start()
    b.ports[0].emit({ type: 'ready', protocol: 1 })
    b.ports[0].emit({ type: 'pair-request', requestId: 'req-00003', challenge: CHALLENGE })
    await flush()
    expect(b.ports[0].sent).toContainEqual({ type: 'pair-error', requestId: 'req-00003', reason: 'rate-limited' })
    expect(b.logs.join(' ')).not.toContain(TOKEN)
    expect(b.events.at(-1)).toMatchObject({ type: 'failed', reason: 'rate-limited' })
  })

  it('cổng đổi giữa lúc xin token thì không gửi token sang cổng mới', async () => {
    let release
    const a = make({ requestPairToken: () => new Promise((resolve) => { release = () => resolve({ pairToken: TOKEN }) }) })
    a.bridge.start()
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'pair-request', requestId: 'req-00001', challenge: CHALLENGE })
    await flush()
    a.ports[0].drop()
    a.t.run()
    release()
    await flush()
    expect(a.ports[0].sent.some((m) => m.type === 'pair-token')).toBe(false)
    expect(a.ports[1].sent.some((m) => m.type === 'pair-token')).toBe(false)
  })

  it('báo paired lên CRM và nối lại khi tab hiện lại', () => {
    const d = doc('hidden')
    const a = make({ doc: d })
    a.bridge.start()
    a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'paired', requestId: 'req-00001', zaloName: 'Zalo Tư vấn' })
    expect(a.events).toContainEqual({ type: 'paired', zaloName: 'Zalo Tư vấn' })
    a.ports[0].drop()
    expect(a.t.queue).toHaveLength(0)
    d.visibilityState = 'visible'
    d.fire()
    expect(a.ports).toHaveLength(2)
    a.bridge.stop()
    expect(a.ports[1].disconnected).toBe(true)
  })
})

describe('cổng bảng bên', () => {
  it('panel-request gọi requestPanelGrant và trả panel-grant trên đúng cổng', async () => {
    const requestPanelGrant = vi.fn(async () => ({ grant: TOKEN }))
    const a = make({ requestPanelGrant, getCanPair: () => false }); a.bridge.start(); a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: CHALLENGE }); await flush()
    expect(requestPanelGrant).toHaveBeenCalledWith(CHALLENGE)
    expect(a.ports[0].sent).toContainEqual({ type: 'panel-grant', requestId: 'req-00001', grant: TOKEN })
    const invalid = make({ requestPanelGrant: async () => ({ grant: 'invalid' }) })
    invalid.bridge.start(); invalid.ports[0].emit({ type: 'ready', protocol: 1 })
    invalid.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: CHALLENGE })
    await flush()
    expect(invalid.ports[0].sent).toContainEqual({ type: 'panel-error', requestId: 'req-00001', reason: 'crm-error' })
    let release
    const changing = make({ requestPanelGrant: () => new Promise((resolve) => { release = resolve }) })
    changing.bridge.start(); changing.ports[0].emit({ type: 'ready', protocol: 1 })
    changing.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: CHALLENGE })
    changing.ports[0].drop(); changing.t.run(); changing.ports[1].emit({ type: 'ready', protocol: 1 })
    release({ grant: TOKEN }); await flush()
    expect(changing.ports.flatMap((port) => port.sent).some((message) => message.type === 'panel-grant')).toBe(false)
  })
  it('panel-request lỗi 401/403/429 thành panel-error crm-signed-out/no-permission/rate-limited', async () => {
    for (const [status, reason] of [[401, 'crm-signed-out'], [403, 'no-permission'], [429, 'rate-limited'], [500, 'crm-error']]) {
      const a = make({ requestPanelGrant: async () => { throw { response: { status } } } }); a.bridge.start(); a.ports[0].emit({ type: 'ready', protocol: 1 })
      a.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: CHALLENGE }); await flush()
      expect(a.ports[0].sent).toContainEqual({ type: 'panel-error', requestId: 'req-00001', reason })
    }
  })
  it('panel-request sai requestId hoặc challenge thì bỏ qua', async () => {
    const requestPanelGrant = vi.fn(); const a = make({ requestPanelGrant }); a.bridge.start(); a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'panel-request', requestId: 'bad!', challenge: CHALLENGE }); a.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: 'bad' })
    await flush(); expect(requestPanelGrant).not.toHaveBeenCalled()
  })
  it('panel-request khi đang xin panel khác thì panel-error busy', async () => {
    let release; const a = make({ requestPanelGrant: () => new Promise((resolve) => { release = resolve }) }); a.bridge.start(); a.ports[0].emit({ type: 'ready', protocol: 1 })
    a.ports[0].emit({ type: 'panel-request', requestId: 'req-00001', challenge: CHALLENGE }); a.ports[0].emit({ type: 'panel-request', requestId: 'req-00002', challenge: CHALLENGE })
    expect(a.ports[0].sent).toContainEqual({ type: 'panel-error', requestId: 'req-00002', reason: 'busy' }); release({ grant: TOKEN }); await flush()
  })
  it("clearPanel gửi đúng { type: 'panel-clear' } và không gửi khi chưa ready", () => {
    const a = make(); a.bridge.start(); a.bridge.clearPanel(); expect(a.ports[0].sent.some((m) => m.type === 'panel-clear')).toBe(false)
    a.ports[0].emit({ type: 'ready', protocol: 1 }); a.bridge.clearPanel(); expect(a.ports[0].sent.at(-1)).toEqual({ type: 'panel-clear' })
  })
})
