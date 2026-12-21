/**
 * Cổng nối trang CRM với tiện ích "VNI Zalo" (kế hoạch 16/12/2026, mục A1, A3, E).
 *
 * - Chỉ dùng `chrome.runtime.connect(EXTENSION_ID)` (externally_connectable): Chrome gắn origin thật của trang,
 *   tiện ích khác và script khác không đọc được cổng này như với `window.postMessage`.
 * - Cổng chỉ mang trạng thái, tên Zalo, `challenge` và `pairToken`. Không UID, không số điện thoại, không mã thiết bị.
 * - Trang không bao giờ tự xin token: chỉ trả lời `pair-request` do tiện ích gửi sau cú bấm Kết nối trong popup.
 * - Token không bao giờ ghi ra console; lỗi chỉ ghi mã (safeErrorCode).
 */
import { safeErrorCode } from '../../shared/utils/safeErrorLog'

export const BRIDGE_PROTOCOL = 1
export const BRIDGE_PORT_NAME = `vni-crm/${BRIDGE_PROTOCOL}`
export const RECONNECT_MS = 2000

const REQUEST_ID = /^[A-Za-z0-9_-]{8,64}$/
const CHALLENGE = /^[A-Za-z0-9_-]{43}$/
const EXTENSION_ID = /^[a-p]{32}$/

/** ID tiện ích hợp lệ (32 chữ a–p) từ VITE_ZALO_EXTENSION_ID, không có thì null: CRM không thử nối. */
export function readExtensionId(env = import.meta.env) {
  const id = String(env?.VITE_ZALO_EXTENSION_ID || '').trim()
  return EXTENSION_ID.test(id) ? id : null
}

/** Trang Web Store của tiện ích: chỉ nhận https trên chromewebstore.google.com. */
export function readStoreUrl(env = import.meta.env) {
  try {
    const url = new URL(String(env?.VITE_ZALO_EXTENSION_STORE_URL || ''))
    return url.protocol === 'https:' && url.hostname === 'chromewebstore.google.com' ? url.href : null
  } catch {
    return null
  }
}

const isControl = (ch) => { const c = ch.charCodeAt(0); return c < 0x20 || c === 0x7f }
const cleanName = (value) => (typeof value === 'string' ? Array.from(value).filter((ch) => !isControl(ch)).join('').trim().slice(0, 120) : '')

const failureReason = (error) => {
  const status = error?.response?.status
  if (status === 403) return 'no-permission'
  if (status === 429) return 'rate-limited'
  if (status === 401) return 'crm-signed-out'
  return 'crm-error'
}

/**
 * @param {object} deps
 * @param {string|null} deps.extensionId
 * @param {object|undefined} deps.runtime        window.chrome?.runtime
 * @param {boolean} [deps.chromeBrowser]       có window.chrome (họ Chromium); chỉ dùng khi runtime không có connect
 * @param {() => boolean} deps.getCanPair         gợi ý cho popup và chặn sớm; quyết định thật ở backend
 * @param {(challenge: string) => Promise<{pairToken: string}>} deps.requestPairToken
 * @param {(status: 'unavailable'|'unsupported'|'checking'|'not-installed'|'connected') => void} [deps.onStatus]
 * @param {(event: {type: 'pairing'|'paired'|'failed', zaloName: string, reason?: string}) => void} [deps.onEvent]
 */
export function createExtensionBridge({
  extensionId, runtime, chromeBrowser, getCanPair, requestPairToken, requestPanelGrant, onStatus = () => {}, onEvent = () => {},
  setTimer = setTimeout, clearTimer = clearTimeout, doc = typeof document === 'undefined' ? null : document,
  logError = (code) => console.warn('[zalo-extension] lỗi xin token ghép:', code),
}) {
  let port = null
  let ready = false
  let everReady = false
  let stopped = true
  let timer = null
  let panelBusy = false
  let busy = null
  let status = null

  const setStatus = (next) => {
    if (status === next) return
    status = next
    onStatus(next)
  }

  const post = (message) => {
    try { port?.postMessage(message) } catch { /* cổng vừa đứt; tiện ích sẽ hỏi lại */ }
  }

  const sendHello = () => post({ type: 'hello', protocol: BRIDGE_PROTOCOL, canPair: Boolean(getCanPair()) })

  const schedule = () => {
    if (stopped || timer || port) return
    if (doc && doc.visibilityState !== 'visible') return
    timer = setTimer(() => { timer = null; connect() }, RECONNECT_MS)
  }

  const handlePairRequest = async (message) => {
    const requestId = message.requestId
    if (typeof requestId !== 'string' || !REQUEST_ID.test(requestId)) return
    if (typeof message.challenge !== 'string' || !CHALLENGE.test(message.challenge)) return
    const zaloName = cleanName(message.zaloName)
    if (busy) {
      post({ type: 'pair-error', requestId, reason: 'busy' })
      return
    }
    if (!getCanPair()) {
      post({ type: 'pair-error', requestId, reason: 'no-permission' })
      onEvent({ type: 'failed', zaloName, reason: 'no-permission' })
      return
    }
    const sentOn = port
    busy = requestId
    onEvent({ type: 'pairing', zaloName })
    try {
      const result = await requestPairToken(message.challenge)
      const pairToken = result?.pairToken
      if (typeof pairToken !== 'string' || !CHALLENGE.test(pairToken)) throw new Error('bad-token')
      // Cổng đã đổi giữa chừng thì không gửi token sang cổng mới: tiện ích sẽ xin lại.
      if (port === sentOn) post({ type: 'pair-token', requestId, pairToken })
    } catch (error) {
      const reason = failureReason(error)
      logError(safeErrorCode(error))
      if (port === sentOn) post({ type: 'pair-error', requestId, reason })
      onEvent({ type: 'failed', zaloName, reason })
    } finally {
      busy = null
    }
  }

  const handlePanelRequest = async (message) => {
    const { requestId, challenge } = message
    if (typeof requestId !== 'string' || !REQUEST_ID.test(requestId) ||
        typeof challenge !== 'string' || !CHALLENGE.test(challenge)) return
    if (panelBusy) {
      post({ type: 'panel-error', requestId, reason: 'busy' })
      return
    }
    const sentOn = port
    panelBusy = true
    try {
      const result = await requestPanelGrant(challenge)
      if (typeof result?.grant !== 'string' || !CHALLENGE.test(result.grant)) throw new Error('bad-grant')
      if (port === sentOn && ready) post({ type: 'panel-grant', requestId, grant: result.grant })
    } catch (error) {
      if (port === sentOn && ready) post({ type: 'panel-error', requestId, reason: failureReason(error) })
    } finally {
      panelBusy = false
    }
  }

  const onMessage = (message) => {
    if (!message || typeof message !== 'object') return
    if (message.type === 'ready' && message.protocol === BRIDGE_PROTOCOL) {
      ready = true
      everReady = true
      setStatus('connected')
      sendHello()
    } else if (!ready) {
      return
    } else if (message.type === 'panel-request') {
      void handlePanelRequest(message)
    } else if (message.type === 'pair-request') {
      void handlePairRequest(message)
    } else if (message.type === 'paired' && typeof message.requestId === 'string' && REQUEST_ID.test(message.requestId)) {
      onEvent({ type: 'paired', zaloName: cleanName(message.zaloName) })
    }
  }

  const onDisconnect = () => {
    // Đọc lastError để Chrome không báo "Unchecked runtime.lastError" khi chưa cài tiện ích.
    void runtime?.lastError
    port = null
    ready = false
    if (stopped) return
    if (everReady) {
      // Phần nền của tiện ích ngủ: nối lại sau 2 giây khi tab đang hiện.
      setStatus('checking')
      schedule()
    } else {
      setStatus('not-installed')
    }
  }

  function connect() {
    if (stopped || port) return
    try {
      port = runtime.connect(extensionId, { name: BRIDGE_PORT_NAME })
    } catch {
      port = null
      setStatus('not-installed')
      return
    }
    port.onMessage.addListener(onMessage)
    port.onDisconnect.addListener(onDisconnect)
    sendHello()
  }

  const onVisibility = () => {
    if (doc?.visibilityState === 'visible' && !port && !timer) connect()
  }

  return {
    start() {
      if (!stopped) return
      if (!extensionId) {
        setStatus('unavailable')
        return
      }
      if (typeof runtime?.connect !== 'function') {
        // Chrome chưa có tiện ích nào cho phép trang này thì không có runtime.connect: coi là chưa cài.
        // Trình duyệt không phải họ Chromium thì không dùng được tiện ích. Không truyền chromeBrowser: như cũ.
        setStatus(chromeBrowser === true ? 'not-installed' : chromeBrowser === false ? 'unsupported' : 'unavailable')
        return
      }
      stopped = false
      setStatus('checking')
      doc?.addEventListener('visibilitychange', onVisibility)
      connect()
    },
    /** Quyền đổi (Admin vừa cấp) thì báo lại cho popup ngay. */
    clearPanel() { if (ready && port) post({ type: 'panel-clear' }) },
    refreshHello() { if (ready) sendHello() },
    stop() {
      stopped = true
      doc?.removeEventListener('visibilitychange', onVisibility)
      if (timer) clearTimer(timer)
      timer = null
      try { port?.disconnect() } catch { /* đã đứt */ }
      port = null
      ready = false
    },
  }
}
