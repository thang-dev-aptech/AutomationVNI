import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'

export const isZaloConversation = (item, conversation) => item?.platform === 6 || conversation?.replyPolicy != null
/** Tài khoản Zalo cá nhân nhận tin qua tiện ích Chrome: CRM chỉ hiện tin, nhân viên trả lời ngay trong Zalo. */
export const isZaloPersonal = (item, conversation) =>
  (conversation?.replyPolicy ?? item?.replyPolicy)?.reasonCode === 'ZaloPersonalReplyInZalo'
export const isZaloGroup = (conversation) => conversation?.conversationKind === 1

const blockedReasons = {
  ZaloOaDisabled: 'Kênh Zalo OA hiện chưa được bật.',
  ReconnectRequired: 'Vui lòng kết nối lại Zalo OA để gửi tin.',
  ReplyWindowClosed: 'Đã hết hạn trả lời khách trên Zalo.',
  DirectInteractionUnverified: 'Chưa xác nhận được tương tác của khách với Zalo OA.',
  ConversationTypeUnknown: 'Chưa xác định được loại hội thoại Zalo.',
  GmfOaNotGroupLeader: 'Zalo OA không phải trưởng nhóm này.',
  GmfSendPermissionMissing: 'Zalo OA chưa có quyền gửi tin vào nhóm này.',
}

export function zaloReplyNotice(conversation) {
  const policy = conversation?.replyPolicy
  if (!policy || !['Allowed', 'Blocked', 'CheckOnSend', 'DeliveryUncertain'].includes(policy.state) || policy.state === 'Blocked') {
    return { tone: 'danger', title: 'Chưa thể gửi tin', text: (policy?.state === 'Blocked' && blockedReasons[policy.reasonCode]) || 'Hiện chưa gửi được tin cho khách này.' }
  }
  if (policy.deliveryState === 'Sending') return { tone: 'info', title: 'Đang gửi tin trước…', text: 'Vui lòng chờ gửi xong.' }
  if (policy.state === 'DeliveryUncertain' || policy.deliveryState === 'Uncertain') return { tone: 'warning', title: 'Chưa rõ khách đã nhận tin trước chưa', text: 'Hãy kiểm tra trên Zalo trước khi gửi lại.' }
  if (policy.directFeeWarning) return { tone: 'warning', title: 'Tin gửi lúc này có thể bị tính phí', text: 'Khách nhắn lần cuối đã hơn 48 giờ.' }
  if (isZaloGroup(conversation)) return { tone: 'info', title: 'Nhóm Zalo', text: 'Tin sẽ gửi vào nhóm, mọi thành viên đều thấy.' }
  if (conversation?.replyWindowClosesAt) return { tone: 'info', title: 'Hạn trả lời', text: `Trả lời được đến ${formatVietnamDateTime(conversation.replyWindowClosesAt)}` }
  return null
}

// randomUUID không có trong một số trình duyệt HTTP LAN, nhưng getRandomValues vẫn an toàn.
export function createZaloRequestId() {
  const crypto = globalThis.crypto
  if (typeof crypto?.randomUUID === 'function') return crypto.randomUUID()
  if (typeof crypto?.getRandomValues !== 'function') throw new Error('Không thể tạo mã gửi tin')
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 0x0f) | 0x40
  bytes[8] = (bytes[8] & 0x3f) | 0x80
  const hex = Array.from(bytes, (value) => value.toString(16).padStart(2, '0')).join('')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}
