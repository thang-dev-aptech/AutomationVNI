import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import { useAuthStore } from '../../../auth/authStore'
import { inboxApi } from '../api/inboxApi'
import { createZaloRequestId } from './zaloReply'
import { IMAGE_TYPES, MAX_IMAGE, cleanText, reasonText } from './zaloPersonalSendText'

const SENDING_MS = 2000
const IDLE_MS = 15000
const NETWORK_ERROR = 'Không kết nối được với CRM. Tin vẫn giữ trong ô soạn, hãy thử lại.'
const ARRIVED = 'Tin trước đã tới CRM. Tin trong ô soạn vẫn giữ, xem tin đó rồi hãy gửi tiếp.'
const UNSURE = 'Chưa chắc tin trước đã tới CRM. Xem lại hội thoại rồi bấm Gửi lần nữa.'

// Chỉ giữ trong bộ nhớ, theo mã hội thoại: InboxDetail dựng lại mỗi khi đổi hội thoại,
// và một lần gửi có thể xong sau khi ô soạn đó đã bị gỡ.
const drafts = new Map()
const listeners = new Set()
const sessions = new Set()
const emit = () => listeners.forEach((listener) => listener())
const subscribe = (listener) => { listeners.add(listener); return () => listeners.delete(listener) }

function entryOf(id) {
  // ours: requestId của các lần gửi từ chính trang này. image: { file, url, width, height }; sent: ảnh theo requestId, để xem lại hoặc soạn lại.
  if (!drafts.has(id)) drafts.set(id, { text: '', image: null, sent: new Map(), urls: new Set(), pending: null, ours: new Set(), restored: new Set(), resendIds: new Map() })
  return drafts.get(id)
}

export function setDraft(id, text) {
  entryOf(id).text = text
  emit()
}

// Mỗi hội thoại nhớ vài ảnh đã gửi gần nhất; địa chỉ tạm của ảnh không ai dùng nữa thì trả lại trình duyệt.
const SENT_IMAGES = 3
function releaseImages(entry, all = false) {
  while (entry.sent.size > SENT_IMAGES) entry.sent.delete(entry.sent.keys().next().value)
  const used = all ? [] : [entry.image?.url, entry.pending?.image?.url, ...[...entry.sent.values()].map((image) => image.url)]
  for (const url of [...entry.urls]) if (!used.includes(url)) { entry.urls.delete(url); URL.revokeObjectURL(url) }
}

export function setDraftImage(id, image) {
  const entry = entryOf(id)
  entry.image = image
  if (image) entry.urls.add(image.url)
  releaseImages(entry)
  emit()
}

/** Đọc ảnh nhân viên chọn. Trả về { image } hoặc { error }. */
export async function readImage(file) {
  if (!IMAGE_TYPES.includes(file.type) || !file.size || file.size > MAX_IMAGE) return { error: reasonText('sai-anh') }
  try {
    const bitmap = await createImageBitmap(file)
    const { width, height } = bitmap
    bitmap.close?.()
    return { image: { file, url: URL.createObjectURL(file), width, height } }
  } catch {
    return { error: 'Không đọc được ảnh này, hãy chọn ảnh khác' }
  }
}

/** Tin chưa gửi tự về ô trống: chỉ lượt do trang này gửi, mỗi lượt một lần. */
export function restoreDraft(id, attempt) {
  const entry = entryOf(id)
  if (!entry.ours.has(attempt.requestId) || entry.restored.has(attempt.id)) return
  entry.restored.add(attempt.id)
  if (entry.text.trim() || entry.image) return
  const image = entry.sent.get(attempt.requestId)
  if (image) setDraftImage(id, image)
  setDraft(id, attempt.text)
}

export const useZaloDraft = (id) => useSyncExternalStore(subscribe, () => drafts.get(id)?.text ?? '')
export const useZaloDraftImage = (id) => useSyncExternalStore(subscribe, () => drafts.get(id)?.image ?? null)
/** Ảnh của một lượt do chính trang này gửi; tải lại trang thì không còn. */
export const useZaloSentImage = (id, requestId) => useSyncExternalStore(subscribe, () => drafts.get(id)?.sent.get(requestId) ?? null)

// Đổi người dùng thì không để lại chữ của người trước.
useAuthStore?.subscribe?.((state, previous) => {
  if (state.user?.id === previous.user?.id && state.token) return
  drafts.forEach((entry) => releaseImages(entry, true))
  drafts.clear()
  emit()
})

/** Ô soạn vẫn đúng là tin này: chưa ai sửa chữ hay đổi ảnh. */
const isDraft = (entry, message) => cleanText(entry.text) === message.text && entry.image === message.image
function clearDraft(id) {
  setDraftImage(id, null)
  setDraft(id, '')
}

export const isSending = (attempt) => attempt?.status === 'cho-may' || attempt?.status === 'da-nhan'

// 4xx là máy chủ đã từ chối; còn lại không biết yêu cầu đã tới hay chưa nên giữ requestId.
const isRefusal = (error) => error?.response?.status >= 400 && error.response.status < 500

export default function useZaloPersonalSend(conversationId, { onSent } = {}) {
  const [state, setState] = useState({ id: null, view: null, stale: false, error: '' })
  const [busy, setBusy] = useState(false)
  const session = useRef(null)
  const onSentRef = useRef(onSent)
  useLayoutEffect(() => { onSentRef.current = onSent })

  useEffect(() => {
    let alive = true
    let version = 0
    let timer
    let first = true
    // Khoá "lượt:hasMessage" mà hội thoại đã tải lại đủ, và đang tải.
    const reflected = new Set()
    const loading = new Set()
    const current = { conversationId, alive: () => alive, locked: false, view: null }
    const threadKey = (attempt) => (attempt?.status === 'da-gui' ? `${attempt.id}:${Boolean(attempt.hasMessage)}` : null)
    // "Chưa rõ" còn xử lý được có thể thành "Đã gửi" bất cứ lúc nào: đang xem thì hỏi nhanh như khi đang gửi.
    const watched = () => current.view?.attempt?.status === 'chua-ro' && current.view.attempt.canResolve
    const schedule = () => {
      const fast = isSending(current.view?.attempt) || (watched() && document.visibilityState !== 'hidden')
      clearTimeout(timer)
      timer = setTimeout(() => void current.load(), fast ? SENDING_MS : IDLE_MS)
    }
    const onVisible = () => { if (document.visibilityState !== 'hidden' && watched()) void current.load() }
    const update = (change) => setState((old) => ({
      ...(old.id === conversationId ? old : { id: conversationId, view: null, stale: false, error: '' }), ...change,
    }))

    // Tải lại hỏng (false) thì lần hỏi sau thử lại.
    const reload = (key) => {
      if (loading.has(key)) return
      loading.add(key)
      Promise.resolve().then(() => onSentRef.current?.()).catch(() => false).then((result) => {
        loading.delete(key)
        if (result === false || !alive) return
        reflected.add(key)
        if (threadKey(current.view?.attempt) === key) update({ reloading: false })
      })
    }

    current.setError = (error) => { if (alive) update({ error }) }
    current.apply = (view) => {
      if (!alive) return
      version += 1
      const attempt = view.attempt
      const entry = drafts.get(conversationId)
      const pending = entry?.pending
      let error
      // Lượt của lần gửi mất phản hồi đã có ở CRM: bỏ requestId đang chờ, lần bấm sau là tin mới.
      if (pending && attempt?.requestId === pending.requestId) {
        entry.pending = null
        error = ''
        if (attempt.status !== 'chua-gui') {
          if (isDraft(entry, pending)) clearDraft(conversationId)
          else error = ARRIVED
        }
      }
      // Lượt gửi lại mất phản hồi mà đã tới: bỏ lỗi mạng.
      entry?.resendIds.forEach((requestId, oldId) => {
        if (requestId !== attempt?.requestId) return
        entry.resendIds.delete(oldId)
        error = ''
      })
      current.view = view
      const key = threadKey(attempt)
      if (first && key) reflected.add(key)
      first = false
      const reloading = Boolean(key) && !reflected.has(key)
      if (reloading) reload(key)
      update({ view, stale: false, reloading, ...(error !== undefined && { error }) })
      schedule()
    }
    current.load = async () => {
      clearTimeout(timer)
      version += 1
      const mine = version
      try {
        const view = await inboxApi.zaloSendState(conversationId)
        if (!alive || mine !== version) return null
        current.apply(view)
        return view
      } catch {
        if (!alive || mine !== version) return null
        update({ stale: true })
        schedule()
        return null
      }
    }
    session.current = current
    sessions.add(current)
    document.addEventListener('visibilitychange', onVisible)
    void current.load()
    return () => { alive = false; sessions.delete(current); clearTimeout(timer); document.removeEventListener('visibilitychange', onVisible) }
  }, [conversationId])

  async function run(action) {
    const current = session.current
    if (!current || current.locked) return false
    current.locked = true
    setBusy(true)
    current.setError('')
    try {
      return await action(current)
    } catch (error) {
      if (!isRefusal(error)) {
        current.setError(NETWORK_ERROR)
        return false
      }
      // 409 chỉ kèm lý do: trạng thái phải hỏi lại.
      await current.load()
      current.setError(error.response.status === 409
        ? reasonText(error.response.data?.data?.reason)
        : error.response.data?.message || 'Không thực hiện được yêu cầu.')
      return false
    } finally {
      current.locked = false
      if (current.alive()) setBusy(false)
      // Đã rời rồi quay lại trong lúc đang gửi: phiên đang mở hỏi lại ngay.
      else sessions.forEach((other) => { if (other.conversationId === current.conversationId) void other.load() })
    }
  }

  const send = (text, image = null) => run(async (current) => {
    const clean = cleanText(text)
    const entry = entryOf(conversationId)
    let pending = entry.pending
    const latest = current.view?.attempt
    const replaced = pending && latest && latest.id !== pending.beforeId && latest.requestId !== pending.requestId
    // Đã sửa chữ, đổi ảnh, hoặc đã có lượt khác chen vào: hỏi lại trạng thái trước khi quyết định dùng requestId nào.
    if (pending && (pending.text !== clean || pending.image !== image || replaced)) {
      const view = await current.load()
      if (!view) {
        current.setError(NETWORK_ERROR)
        return false
      }
      if (entry.pending !== pending) {
        current.setError(ARRIVED)
        return false
      }
      entry.pending = null
      if (view.attempt && view.attempt.id !== pending.beforeId) {
        current.setError(UNSURE)
        return false
      }
      pending = null
    }
    pending ??= { requestId: createZaloRequestId(), text: clean, image, beforeId: current.view?.attempt?.id }
    entry.pending = pending
    entry.ours.add(pending.requestId)
    if (image) entry.sent.set(pending.requestId, image)
    try {
      const body = { requestId: pending.requestId, text: clean }
      const view = await (image ? inboxApi.zaloSendImage(conversationId, { ...body, image }) : inboxApi.zaloSend(conversationId, body))
      if (entry.pending === pending) entry.pending = null
      // Đã đăng xuất trong lúc chờ thì ô soạn giờ là của người khác.
      if (drafts.get(conversationId) === entry && isDraft(entry, pending)) clearDraft(conversationId)
      current.apply(view)
      return true
    } catch (error) {
      if (isRefusal(error)) {
        if (entry.pending === pending) entry.pending = null
      } else if (entry.pending !== pending) {
        return true // Một lần hỏi trạng thái đã thấy lượt này.
      }
      throw error
    }
  })

  const cancel = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendCancel(attemptId)); return true })
  const confirm = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendConfirm(attemptId)); return true })
  const resend = (attemptId) => run(async (current) => {
    const { resendIds, ours, sent } = entryOf(conversationId)
    const requestId = resendIds.get(attemptId) ?? createZaloRequestId()
    resendIds.set(attemptId, requestId)
    ours.add(requestId)
    const image = sent.get(current.view?.attempt?.requestId)
    if (image && current.view.attempt.id === attemptId) sent.set(requestId, image)
    try {
      current.apply(await inboxApi.zaloSendResend(attemptId, { requestId }))
      resendIds.delete(attemptId)
      return true
    } catch (error) {
      if (isRefusal(error)) resendIds.delete(attemptId)
      else if (!resendIds.has(attemptId)) return true // Một lần hỏi trạng thái đã thấy lượt mới.
      throw error
    }
  })

  const mine = state.id === conversationId
  return {
    view: mine ? state.view : null, stale: mine && state.stale, error: mine ? state.error : '',
    reloading: mine && state.reloading, busy, send, cancel, confirm, resend,
    clearError: () => session.current?.setError(''),
  }
}
