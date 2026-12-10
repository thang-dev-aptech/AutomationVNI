import { isZaloConversation } from './zaloReply'

/** Khoá hội thoại: tin nhắn và bình luận có thể trùng id nên phải kèm kind. */
export function conversationKey(item) {
  return item?.id ? `${item.kind}:${item.id}` : null
}

/**
 * Chỉ được trả lời khi chi tiết của chính hội thoại đã tải xong và xác nhận:
 * - Messenger: canReply === true, hoặc cửa sổ 24h còn mở và canReply không bị từ chối.
 * - Bình luận: capabilities.canReply === true.
 * Đang tải hoặc lỗi (detail null) thì khoá.
 */
export function canReplyTo(item, detail, loading) {
  if (!item || loading || !detail) return false
  if (item.kind === 1) {
    const conv = detail.conversation
    if (isZaloConversation(item, conv)) {
      return conv?.canReply === true && ['Allowed', 'CheckOnSend', 'DeliveryUncertain'].includes(conv?.replyPolicy?.state) && conv?.replyPolicy?.deliveryState !== 'Sending'
    }
    return conv?.canReply === true || (conv?.isReplyWindowOpen === true && conv?.canReply !== false)
  }
  return detail.thread?.capabilities?.canReply === true
}
