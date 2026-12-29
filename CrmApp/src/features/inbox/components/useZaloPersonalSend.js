import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import { useAuthStore } from '../../../auth/authStore'
import { inboxApi } from '../api/inboxApi'
import { createZaloRequestId } from './zaloReply'
import { IMAGE_TYPES, MAX_IMAGE, PERSON_GONE, cleanText, reasonText } from './zaloPersonalSendText'

const SENDING_MS = 2000
const IDLE_MS = 15000
const NETWORK_ERROR = 'Không kết nối được với CRM. Tin vẫn giữ trong ô soạn, hãy thử lại.'
const ARRIVED = 'Tin trước đã tới CRM. Tin trong ô soạn vẫn giữ, xem tin đó rồi hãy gửi tiếp.'
const UNSURE = 'Chưa chắc tin trước đã tới CRM. Xem lại hội thoại rồi bấm Gửi lần nữa.'
const RETRY_ERROR = 'Không kết nối được với CRM, hãy thử lại.'

// Chỉ giữ trong bộ nhớ, theo mã hội thoại (chưa có hội thoại thì theo người): InboxDetail dựng lại mỗi khi đổi hội thoại,
// và một lần gửi có thể xong sau khi ô soạn đó đã bị gỡ.
const drafts = new Map()
const listeners = new Set()
const sessions = new Set()
const emit = () => listeners.forEach((listener) => listener())
const subscribe = (listener) => { listeners.add(listener); return () => listeners.delete(listener) }

// Khoá người -> khoá hội thoại: links là đã nối; waiting là { to, held }, held khi phải hoãn vì còn yêu cầu chưa có kết quả.
const links = new Map()
const waiting = new Map()
let epoch = 0 // tăng khi đổi người dùng: phản hồi của người trước không được đụng vào kho.

export const draftKey = (conversationId, personId) => conversationId ?? `person:${personId}`
const keyOf = (id) => links.get(id) ?? id
const draftOf = (id) => drafts.get(keyOf(id))

function entryOf(key) {
  const id = keyOf(key)
  // ours: requestId của các lần gửi từ chính trang này. image: { file, url, width, height }; sent: ảnh theo requestId, để xem lại hoặc soạn lại.
  if (!drafts.has(id)) drafts.set(id, { text: '', image: null, sent: new Map(), urls: new Set(), pending: null, ours: new Set(), restored: new Set(), resendIds: new Map() })
  return drafts.get(id)
}

const hasContent = (entry) => Boolean(entry.text.trim() || entry.image || entry.pending)

/** Chuyển lịch sử gửi của `other` sang `keep`. */
function absorb(keep, other) {
  for (const name of ['ours', 'restored', 'urls']) other[name].forEach((value) => keep[name].add(value))
  for (const name of ['sent', 'resendIds']) other[name].forEach((value, key) => keep[name].set(key, value))
  keep.pending ??= other.pending
}

function joinWaiting() {
  for (const [from, pair] of waiting) {
    const { to } = pair
    const source = drafts.get(from)
    const target = drafts.get(to)
    const both = Boolean(source && target) && hasContent(source) && hasContent(target)
    // Còn yêu cầu chưa có kết quả thì chưa ghép: mã và nội dung của nó không được đổi.
    if ((source?.pending || target?.pending) && (pair.held || both)) {
      pair.held = true
      continue
    }
    waiting.delete(from)
    links.set(from, to)
    if (!source) continue
    drafts.delete(from)
    if (!target) {
      drafts.set(to, source)
      continue
    }
    // Nơi đến chưa có gì thì dùng nguyên mục của khoá người: lần gửi đang dở vẫn nhận ra mục của nó.
    const keep = hasContent(target) ? target : source
    if (both) {
      if (source.text.trim() && source.text !== target.text) keep.text = target.text.trim() ? `${target.text}\n${source.text}` : source.text
      keep.image ??= source.image
    }
    absorb(keep, keep === target ? source : target)
    drafts.set(to, keep)
    releaseImages(keep)
  }
  emit()
}

/** Nối nháp của một người bạn vào hội thoại vừa có. Không gửi gì; gọi lại không đổi gì. */
export function linkDraft(personId, conversationId) {
  const from = draftKey(null, personId)
  if (links.get(from) === conversationId) return
  if (waiting.get(from)?.to !== conversationId) waiting.set(from, { to: conversationId, held: false })
  joinWaiting()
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

export const useZaloDraft = (id) => useSyncExternalStore(subscribe, () => draftOf(id)?.text ?? '')
export const useZaloDraftImage = (id) => useSyncExternalStore(subscribe, () => draftOf(id)?.image ?? null)
/** Ảnh của một lượt do chính trang này gửi; tải lại trang thì không còn. */
export const useZaloSentImage = (id, requestId) => useSyncExternalStore(subscribe, () => draftOf(id)?.sent.get(requestId) ?? null)

// Yêu cầu gửi cho một người mà chưa rõ kết quả; còn đang bay thì chưa tính.
const unsure = (entry) => (entry?.pending?.personId && !entry.pending.flying ? entry.pending : null)
/** Của chính khoá này: dùng khi người đó không còn trong danh sách nên ô gửi đã khoá. */
export const useZaloUnsure = (id) => useSyncExternalStore(subscribe, () => unsure(draftOf(id)))
/** Của khoá người đang chờ nối vào hội thoại này. */
export const useZaloStray = (id) => useSyncExternalStore(subscribe, () => {
  for (const [from, { to }] of waiting) {
    const pending = to === id && unsure(drafts.get(from))
    if (pending) return pending
  }
  return null
})

// Đổi người dùng thì không để lại chữ của người trước.
useAuthStore?.subscribe?.((state, previous) => {
  if (state.user?.id === previous.user?.id && state.token) return
  drafts.forEach((entry) => releaseImages(entry, true))
  drafts.clear()
  links.clear()
  waiting.clear()
  epoch += 1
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

export default function useZaloPersonalSend(conversationId, { onSent, personId, onConversation, onLinked } = {}) {
  const key = draftKey(conversationId, personId)
  const [state, setState] = useState({ id: null, view: null, stale: false, error: '' })
  const [busy, setBusy] = useState(false)
  const session = useRef(null)
  const onSentRef = useRef(onSent)
  const onConversationRef = useRef(onConversation)
  const onLinkedRef = useRef(onLinked)
  const told = useRef(null)
  useLayoutEffect(() => {
    onSentRef.current = onSent
    onConversationRef.current = onConversation
    onLinkedRef.current = onLinked
  })

  useEffect(() => {
    let alive = true
    let version = 0
    let timer
    let first = true
    // Khoá "lượt:hasMessage" mà hội thoại đã tải lại đủ, và đang tải.
    const reflected = new Set()
    const loading = new Set()
    const current = { key, personId, alive: () => alive, locked: false, view: null }
    const owner = epoch
    const threadKey = (attempt) => (attempt?.status === 'da-gui' ? `${attempt.id}:${Boolean(attempt.hasMessage)}` : null)
    // "Chưa rõ" còn xử lý được có thể thành "Đã gửi" bất cứ lúc nào: đang xem thì hỏi nhanh như khi đang gửi.
    const watched = () => current.view?.attempt?.status === 'chua-ro' && current.view.attempt.canResolve
    const schedule = () => {
      const fast = isSending(current.view?.attempt) || (watched() && document.visibilityState !== 'hidden')
      clearTimeout(timer)
      timer = setTimeout(() => void current.load(), fast ? SENDING_MS : IDLE_MS)
    }
    const onVisible = () => { if (document.visibilityState !== 'hidden' && watched()) void current.load() }
    // `drop`: chỉ xoá câu lỗi đang hiện nếu nó đúng là câu này.
    const update = (change, drop) => setState((old) => {
      const base = old.id === key ? old : { id: key, view: null, stale: false, error: '' }
      return { ...base, ...(drop && base.error === drop && { error: '' }), ...change }
    })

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
    current.setGone = () => { if (alive) update({ gone: true, stale: false, error: '' }) }
    current.apply = (view) => {
      if (!alive) return
      version += 1
      const attempt = view.attempt
      const entry = draftOf(key)
      const pending = entry?.pending
      let error
      let retried = false
      // Lượt của lần gửi mất phản hồi đã có ở CRM: bỏ requestId đang chờ, lần bấm sau là tin mới.
      if (pending && attempt?.requestId === pending.requestId) {
        entry.pending = null
        error = ''
        if (attempt.status !== 'chua-gui') {
          if (isDraft(entry, pending)) clearDraft(key)
          else error = ARRIVED
        }
      }
      // Lượt gửi lại mất phản hồi mà đã tới: bỏ lỗi mạng.
      entry?.resendIds.forEach((requestId, oldId) => {
        if (requestId !== attempt?.requestId) return
        entry.resendIds.delete(oldId)
        error = ''
      })
      // Lượt này có thể là của yêu cầu đang hoãn ở khoá người: đã có kết quả nên bỏ chờ; chưa gửi thì giữ chữ.
      for (const [from, { to }] of waiting) {
        const source = to === key && drafts.get(from)
        const sent = source && source.pending
        if (!sent || sent.requestId !== attempt?.requestId) continue
        source.pending = null
        retried = true // câu lỗi của lần "Thử lại" trước cũng hết đúng; câu lỗi khác thì giữ.
        if (attempt.status !== 'chua-gui' && isDraft(source, sent)) clearDraft(from)
      }
      joinWaiting()
      current.view = view
      const thread = threadKey(attempt)
      if (first && thread) reflected.add(thread)
      first = false
      const reloading = Boolean(thread) && !reflected.has(thread)
      if (reloading) reload(thread)
      update({ view, stale: false, gone: false, reloading, ...(error !== undefined && { error }) }, retried && RETRY_ERROR)
      schedule()
    }
    // Phản hồi ở đường people: xử lý trạng thái trước (dọn chữ đã gửi), rồi mới nối nháp và chuyển khung.
    current.applyPerson = (data) => {
      current.apply(data.view)
      const id = data.conversationId
      if (!id || owner !== epoch) return
      linkDraft(personId, id)
      if (told.current === id) return
      // Đã rời khung vẫn phải báo người này đã có hội thoại; chỉ việc chuyển khung mới cần khung còn mở.
      onLinkedRef.current?.(id)
      if (!alive) return
      told.current = id
      onConversationRef.current?.(id)
    }
    current.load = async () => {
      clearTimeout(timer)
      version += 1
      const mine = version
      try {
        const data = await (personId ? inboxApi.getZaloPersonSend(personId) : inboxApi.zaloSendState(conversationId))
        if (!alive || mine !== version) return null
        if (!personId) current.apply(data)
        else current.applyPerson(data)
        return personId ? data.view : data
      } catch (error) {
        if (!alive || mine !== version) return null
        const gone = Boolean(personId) && error?.response?.status === 404
        update(gone ? { gone, stale: false } : { stale: true })
        schedule()
        // false: người không còn trong danh sách; null: chưa biết.
        return gone ? false : null
      }
    }
    session.current = current
    sessions.add(current)
    document.addEventListener('visibilitychange', onVisible)
    void current.load()
    return () => { alive = false; sessions.delete(current); clearTimeout(timer); document.removeEventListener('visibilitychange', onVisible) }
  }, [key, conversationId, personId])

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
      else sessions.forEach((other) => { if (keyOf(other.key) === keyOf(current.key)) void other.load() })
    }
  }

  const send = (text, image = null) => run(async (current) => {
    const clean = cleanText(text)
    const entry = entryOf(key)
    const owner = epoch
    let pending = entry.pending
    const latest = current.view?.attempt
    const replaced = pending && latest && latest.id !== pending.beforeId && latest.requestId !== pending.requestId
    // Đã sửa chữ, đổi ảnh, hoặc đã có lượt khác chen vào: hỏi lại trạng thái trước khi quyết định dùng requestId nào.
    if (pending && (pending.text !== clean || pending.image !== image || replaced)) {
      const view = await current.load()
      if (!view) {
        if (view !== false) current.setError(NETWORK_ERROR)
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
    pending ??= { requestId: createZaloRequestId(), text: clean, image, beforeId: current.view?.attempt?.id, personId }
    entry.pending = pending
    entry.ours.add(pending.requestId)
    if (image) entry.sent.set(pending.requestId, image)
    pending.flying = true
    emit()
    try {
      const body = { requestId: pending.requestId, text: clean }
      const result = await (personId ? inboxApi.sendToZaloPerson(personId, body.requestId, clean)
        : image ? inboxApi.zaloSendImage(conversationId, { ...body, image }) : inboxApi.zaloSend(conversationId, body))
      if (entry.pending === pending) entry.pending = null
      // Đã đăng xuất trong lúc chờ thì ô soạn giờ là của người khác.
      if (draftOf(key) === entry && isDraft(entry, pending)) clearDraft(key)
      if (!personId) current.apply(result)
      else {
        // Đã rời khung vẫn phải nối nháp; chỉ việc chuyển khung mới cần khung còn mở.
        if (owner === epoch && result.conversationId) linkDraft(personId, result.conversationId)
        current.applyPerson(result)
      }
      return true
    } catch (error) {
      if (isRefusal(error)) {
        if (entry.pending === pending) entry.pending = null
        // Người không còn trong danh sách: khoá ô gửi, giữ chữ.
        if (personId && error.response.status === 404) {
          current.setGone()
          return false
        }
      } else if (entry.pending !== pending) {
        return true // Một lần hỏi trạng thái đã thấy lượt này.
      }
      throw error
    } finally {
      pending.flying = false
      joinWaiting()
    }
  })

  /** Gửi lại đúng requestId và nội dung của một yêu cầu gửi cho người, không đụng tới ô soạn. */
  const retry = (from) => run(async (current) => {
    const entry = draftOf(from)
    const pending = entry && unsure(entry)
    if (!pending) return false
    const owner = epoch
    pending.flying = true
    emit()
    try {
      const result = await inboxApi.sendToZaloPerson(pending.personId, pending.requestId, pending.text)
      if (entry.pending === pending) entry.pending = null
      if (draftOf(from) === entry && isDraft(entry, pending)) clearDraft(from)
      if (current.personId) {
        if (owner === epoch && result.conversationId) linkDraft(pending.personId, result.conversationId)
        current.applyPerson(result)
      } else {
        joinWaiting()
        void current.load()
      }
      return true
    } catch (error) {
      if (!isRefusal(error)) {
        if (entry.pending !== pending) return true
        current.setError(RETRY_ERROR)
        return false
      }
      if (entry.pending === pending) entry.pending = null
      if (error.response.status !== 404) throw error
      // Khung người thì khoá; khung hội thoại vẫn gửi được nên chỉ báo.
      if (current.personId) current.setGone()
      else current.setError(PERSON_GONE)
      return false
    } finally {
      pending.flying = false
      joinWaiting()
    }
  })

  const cancel = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendCancel(attemptId)); return true })
  const confirm = (attemptId) => run(async (current) => { current.apply(await inboxApi.zaloSendConfirm(attemptId)); return true })
  const resend = (attemptId) => run(async (current) => {
    const { resendIds, ours, sent } = entryOf(key)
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

  const mine = state.id === key
  return {
    gone: mine && Boolean(state.gone), view: mine ? state.view : null, stale: mine && state.stale, error: mine ? state.error : '',
    reloading: mine && state.reloading, busy, send, retry, cancel, confirm, resend,
    clearError: () => session.current?.setError(''),
  }
}
