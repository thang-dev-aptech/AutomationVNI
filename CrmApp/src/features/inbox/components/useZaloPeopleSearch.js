import { useCallback, useEffect, useRef, useState } from 'react'
import { inboxApi } from '../api/inboxApi'
import { ZALO_KIND, ZALO_SOURCE } from './zaloKindFilter'
import { linkDraft } from './useZaloPersonalSend'

const WAIT_MS = 300
const EMPTY = { items: [], more: false, error: false }
const COMMENT_KIND = 2

/** Có hiện mục "Bạn bè Zalo" với bộ lọc này không. Giới hạn 2–100 ký tự là của máy chủ. */
export function showsZaloPeople(filters, canSend) {
  const length = filters.keyword?.trim().length ?? 0
  return canSend && length >= 2 && length <= 100 && filters.kind !== COMMENT_KIND
    && (!filters.source || filters.source === ZALO_SOURCE) && filters.zaloKind !== ZALO_KIND.OA
}

/** Ghi mã hội thoại vào những dòng còn trống mã. */
const withConversations = (items, ids) => items.map((item) => (
  !item.conversationId && ids.has(item.personId) ? { ...item, conversationId: ids.get(item.personId) } : item
))

export default function useZaloPeopleSearch({ q, channelId, enabled }) {
  const keyword = q?.trim() ?? ''
  const [result, setResult] = useState({ q: null, channelId: null, ...EMPTY })
  // Mã hội thoại có được trong lúc đang chờ kết quả: máy chủ có thể đã đọc trước khi hội thoại được tạo.
  const inFlight = useRef(null)
  // Đổi cặp đang hỏi thì bỏ kết quả lỗi: quay lại cặp cũ không được hiện lại câu lỗi của lần trước.
  const asked = `${enabled}\0${channelId}\0${keyword}`
  const [seenAsked, setSeenAsked] = useState(asked)
  if (seenAsked !== asked) {
    setSeenAsked(asked)
    if (result.error) setResult({ q: null, channelId: null, ...EMPTY })
  }

  useEffect(() => {
    if (!enabled) return undefined
    const controller = new AbortController()
    const linked = new Map()
    inFlight.current = linked
    const done = (change) => {
      if (controller.signal.aborted) return
      if (inFlight.current === linked) inFlight.current = null
      setResult({ q: keyword, channelId, ...EMPTY, ...change })
    }
    const timer = setTimeout(async () => {
      try {
        const data = await inboxApi.searchZaloPeople(keyword, channelId, controller.signal)
        if (controller.signal.aborted) return
        const items = withConversations(data.items, linked)
        // Trước khi bỏ dòng trùng với danh sách phía trên: nháp của người đó phải theo sang hội thoại.
        for (const { personId, conversationId } of items) if (personId && conversationId) linkDraft(personId, conversationId)
        done({ items, more: Boolean(data.more) })
      } catch {
        done({ error: true })
      }
    }, WAIT_MS)
    return () => { controller.abort(); clearTimeout(timer) }
  }, [keyword, channelId, enabled])

  const linkConversation = useCallback((personId, conversationId) => {
    inFlight.current?.set(personId, conversationId)
    const ids = new Map([[personId, conversationId]])
    setResult((old) => ({ ...old, items: withConversations(old.items, ids) }))
  }, [])

  // So ngay trong lần vẽ này: đổi từ khoá hay tài khoản thì dòng cũ không được hiện thêm lần nào.
  const { items, more, error } = enabled && result.q === keyword && result.channelId === channelId ? result : EMPTY
  return { items, more, error, linkConversation }
}
