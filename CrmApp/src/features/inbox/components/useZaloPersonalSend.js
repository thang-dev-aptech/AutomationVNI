import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import { useAuthStore } from '../../../auth/authStore'
import { inboxApi } from '../api/inboxApi'
import { createZaloRequestId } from './zaloReply'
import { cleanText, reasonText } from './zaloPersonalSendText'

const SENDING_MS = 2000
const IDLE_MS = 15000
const NETWORK_ERROR = 'Không kết nối được với CRM. Chữ vẫn giữ, hãy thử lại.'

// Chỉ giữ trong bộ nhớ, theo mã hội thoại: InboxDetail dựng lại mỗi khi đổi hội thoại,
// và một lần gửi có thể xong sau khi ô soạn đó đã bị gỡ.
const drafts = new Map()
const listeners = new Set()
const emit = () => listeners.forEach((listener) => listener())
const subscribe = (listener) => { listeners.add(listener); return () => listeners.delete(listener) }

function entryOf(id) {
  if (!drafts.has(id)) drafts.set(id, { text: '', pending: null, restored: new Set(), resendIds: new Map() })
  return drafts.get(id)
}

export function setDraft(id, text) {
  entryOf(id).text = text
  emit()
}

/** Đưa chữ của tin chưa gửi về ô trống, mỗi lượt một lần. */
export function restoreDraft(id, attemptId, text) {
  const entry = entryOf(id)
  if (entry.restored.has(attemptId)) return
  entry.restored.add(attemptId)
  if (!entry.text.trim()) setDraft(id, text)
}

export const useZaloDraft = (id) => useSyncExternalStore(subscribe, () => drafts.get(id)?.text ?? '')

// Đổi người dùng thì không để lại chữ của người trước.
useAuthStore?.subscribe?.((state, previous) => {
  if (state.user?.id === previous.user?.id && state.token) return
  drafts.clear()
  emit()
})

export const isSending = (attempt) => attempt?.status === 'cho-may' || attempt?.status === 'da-nhan'

// 4xx là máy chủ đã từ chối; còn lại không biết yêu cầu đã tới hay chưa nên giữ requestId.
const isRefusal = (error) => error?.response?.status >= 400 && error.response.status < 500

export default function useZaloPersonalSend(conversationId, { onSent } = {}) {
  const [state, setState] = useState({ id: null, view: null, stale: false, error: '' })
  const [busy, setBusy] = useState(false)
  const [syncing, setSyncing] = useState(false)
  const session = useRef(null)
  const onSentRef = useRef(onSent)
  useLayoutEffect(() => { onSentRef.current = onSent })

  useEffect(() => {
    let alive = true
    let version = 0
    let timer
    let delay = IDLE_MS
    let seen = null
    const current = { alive: () => alive, locked: false, view: null }
    const schedule = () => { clearTimeout(timer); timer = setTimeout(() => void current.load(), delay) }
    const update = (change) => setState((old) => ({
      ...(old.id === conversationId ? old : { id: conversationId, view: null, stale: false, error: '' }), ...change,
    }))

    current.setError = (error) => { if (alive) update({ error }) }
    current.apply = (view) => {
      if (!alive) return
      version += 1
      const attempt = view.attempt
      const sent = attempt?.status === 'da-gui'
      if (!seen) {
        seen = new Set(sent ? [attempt.id] : [])
      } else if (sent && !seen.has(attempt.id)) {
        seen.add(attempt.id)
        setSyncing(true)
        Promise.resolve(onSentRef.current?.()).catch(() => {}).finally(() => { if (alive) setSyncing(false) })
      }
      const entry = drafts.get(conversationId)
      // Lượt của lần gửi lỗi mạng hoá ra đã hỏng: lần bấm sau là một lần gửi mới.
      if (entry?.pending && attempt?.status === 'chua-gui' && attempt.id !== entry.pending.beforeId
        && attempt.text === entry.pending.text) entry.pending = null
      current.view = view
      delay = isSending(attempt) ? SENDING_MS : IDLE_MS
      update({ view, stale: false })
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
    void current.load()
    return () => { alive = false; clearTimeout(timer) }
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
    }
  }

  const send = (text) => run(async (current) => {
    const clean = cleanText(text)
    const entry = entryOf(conversationId)
    let pending = entry.pending
    if (pending && pending.text !== clean) {
      const view = await current.load()
      if (!view) {
        current.setError(NETWORK_ERROR)
        return false
      }
      entry.pending = null
      const attempt = view.attempt
      if (attempt && attempt.id !== pending.beforeId && (attempt.text == null || attempt.text === pending.text)) {
        current.setError('Tin trước đã tới CRM. Chữ vẫn giữ, xem tin đó rồi hãy gửi tiếp.')
        return false
      }
      pending = null
    }
    pending ??= { requestId: createZaloRequestId(), text: clean, beforeId: current.view?.attempt?.id }
    entry.pending = pending
    try {
      const view = await inboxApi.zaloSend(conversationId, { requestId: pending.requestId, text: clean })
      if (entry.pending === pending) entry.pending = null
      if (cleanText(entry.text) === clean) setDraft(conversationId, '')
      current.apply(view)
      return true
    } catch (error) {
      if (isRefusal(error)) entry.pending = null
      throw error
    }
  })

  const cancel = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendCancel(attemptId)); return true })
  const confirm = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendConfirm(attemptId)); return true })
  const resend = (attemptId) => run(async (current) => {
    const { resendIds } = entryOf(conversationId)
    const requestId = resendIds.get(attemptId) ?? createZaloRequestId()
    resendIds.set(attemptId, requestId)
    try {
      current.apply(await inboxApi.zaloSendResend(attemptId, { requestId }))
      resendIds.delete(attemptId)
      return true
    } catch (error) {
      if (isRefusal(error)) resendIds.delete(attemptId)
      throw error
    }
  })

  const mine = state.id === conversationId
  return {
    view: mine ? state.view : null, stale: mine && state.stale, error: mine ? state.error : '',
    busy, syncing, send, cancel, confirm, resend,
    clearError: () => session.current?.setError(''),
  }
}
