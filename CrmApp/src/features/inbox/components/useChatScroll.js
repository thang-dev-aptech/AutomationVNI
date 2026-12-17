import { useCallback, useLayoutEffect, useRef } from 'react'

const nearBottom = (node) => node.scrollHeight - node.clientHeight - node.scrollTop <= 80
const identity = (entry) => entry?.id ?? entry?.externalMessageId ?? entry?.externalCommentId

export default function useChatScroll({ kind, detail, loading }) {
  const ref = useRef(null)
  const state = useRef({ initialized: false, following: true, last: null, pending: null, smooth: false, loading: false, ignoreScroll: false, top: 0 })
  const entries = kind === 1 ? detail?.conversation?.messages : detail?.thread?.replies
  const ready = kind === 1 ? Boolean(detail?.conversation) : Boolean(detail?.thread)

  const bottom = useCallback((smooth = false) => {
    const node = ref.current
    if (!node) return
    const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
    const behavior = smooth && !reduced ? 'smooth' : 'auto'
    state.current.following = true
    state.current.ignoreScroll = false
    state.current.smooth = behavior === 'smooth'
    if (node.scrollTo) node.scrollTo({ top: node.scrollHeight, behavior })
    else node.scrollTop = node.scrollHeight
    if (behavior === 'auto') state.current.top = node.scrollTop
  }, [])

  const stopFollowing = useCallback(() => {
    const s = state.current
    if (s.smooth && ref.current) ref.current.scrollTo?.({ top: ref.current.scrollTop, behavior: 'auto' })
    s.smooth = false
    s.following = false
  }, [])

  const jumpToHistory = useCallback(() => {
    stopFollowing()
    state.current.ignoreScroll = true
    // Người dùng chủ động nhảy tới tin cũ: lượt gửi đang chờ không còn quyền kéo xuống cuối.
    state.current.pending = null
  }, [stopFollowing])

  const startSend = useCallback(() => {
    state.current.pending = { ids: new Set((entries || []).map(identity)), status: 'sending', arrived: false }
  }, [entries])
  const finishSend = useCallback((status) => {
    const pending = state.current.pending
    if (!pending) return
    if (status !== 'success') {
      state.current.pending = null
      return
    }
    pending.status = status
    if (pending.arrived) {
      bottom(true)
      state.current.pending = null
    }
  }, [bottom])

  useLayoutEffect(() => {
    const node = ref.current
    const s = state.current
    if (!node) return
    if (loading || !ready) {
      s.loading = s.initialized
      return
    }
    const list = entries || []
    const last = identity(list[list.length - 1]) ?? null
    if (!s.initialized) {
      s.initialized = true
      if (kind === 1) bottom()
      else { node.scrollTop = 0; s.following = nearBottom(node) }
    } else {
      // Tải lại thay cả nội dung khung bằng dòng "Đang tải" nên vị trí đọc đã mất: trả lại trước khi xét cuộn.
      if (s.loading) node.scrollTop = s.top
      const pending = s.pending
      if (pending) pending.arrived ||= list.some((entry) => entry.isFromPage && !pending.ids.has(identity(entry)))
      if (pending?.arrived && pending.status === 'success') {
        bottom(true)
        s.pending = null
      } else if (!pending?.arrived && (last !== s.last && last != null || s.loading) && (s.following || s.smooth)) {
        bottom(s.smooth)
      }
    }
    s.last = last
    s.loading = false
  }, [entries, loading, ready, kind, bottom])

  useLayoutEffect(() => {
    const node = ref.current
    if (!node) return undefined
    const onScroll = () => {
      const s = state.current
      if (s.loading) return
      s.top = node.scrollTop
      if (s.ignoreScroll) return
      if (!s.smooth) s.following = nearBottom(node)
      else if (nearBottom(node)) { s.smooth = false; s.following = true }
    }
    const onUserScroll = () => {
      stopFollowing()
      state.current.ignoreScroll = false
      // Lăn hay chạm khi đã ở cuối không sinh sự kiện scroll, nên phải tự xét lại ở đây.
      state.current.following = nearBottom(node)
    }
    const onPointer = () => { state.current.ignoreScroll = false }
    const onKey = (event) => {
      if (['ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End', ' '].includes(event.key)) onUserScroll()
    }
    node.addEventListener('scroll', onScroll)
    node.addEventListener('wheel', onUserScroll, { passive: true })
    node.addEventListener('touchstart', onUserScroll, { passive: true })
    node.addEventListener('keydown', onKey)
    node.addEventListener('pointerdown', onPointer)
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => {
      const s = state.current
      if (s.initialized && !s.loading && (s.following || s.smooth)) bottom(s.smooth)
    })
    observer?.observe(node)
    return () => {
      observer?.disconnect()
      node.removeEventListener('scroll', onScroll)
      node.removeEventListener('wheel', onUserScroll)
      node.removeEventListener('touchstart', onUserScroll)
      node.removeEventListener('keydown', onKey)
      node.removeEventListener('pointerdown', onPointer)
    }
  }, [bottom, stopFollowing])

  return { ref, startSend, finishSend, stopFollowing: jumpToHistory }
}
