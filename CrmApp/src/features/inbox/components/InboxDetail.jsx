import React, { useState, useEffect, useLayoutEffect, useCallback, useRef } from 'react'
import { useNavigate } from 'react-router-dom'
import Button from '../../../shared/components/Button'
import Badge from '../../../shared/components/Badge'
import Icon from '../../../shared/components/Icon'
import Avatar from '../../../shared/components/Avatar'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { inboxApi } from '../api/inboxApi'
import { scheduledMessageApi } from '../api/scheduledMessageApi'
import { opportunityApi } from '../../opportunities/api/opportunityApi'
import { toast } from '../../../shared/utils/toast'
import { useAuth } from '../../../auth/useAuth'
import MessageAttachments from './MessageAttachments'
import ScheduleMessagePopover from './ScheduleMessagePopover'
import ScheduledMessageList from './ScheduledMessageList'
import ActionMenu from '../../../shared/components/ActionMenu'
import { whiteTextBackground } from '../../../shared/utils/color'
import SearchableSelect from '../../../shared/components/SearchableSelect'
import QuickReplyInput from './QuickReplyInput'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { canReplyTo, conversationKey } from './inboxDetailHelpers'
import { isZaloConversation, isZaloGroup, isZaloPersonal, zaloReplyNotice, createZaloRequestId } from './zaloReply'
import useChatScroll from './useChatScroll'
import ZaloMembersDialog from './ZaloMembersDialog'
import ZaloPersonalComposer from './ZaloPersonalComposer'
import { safeHttpUrl } from '../../../shared/utils/safeUrl'

function useNarrowInbox() {
  const read = () =>
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(max-width: 900px)').matches
  const [narrow, setNarrow] = useState(read)
  useEffect(() => {
    if (typeof window.matchMedia !== 'function') return undefined
    const mq = window.matchMedia('(max-width: 900px)')
    const apply = () => setNarrow(mq.matches)
    apply()
    mq.addEventListener?.('change', apply)
    return () => mq.removeEventListener?.('change', apply)
  }, [])
  return narrow
}

const STATUS_OPTIONS = [
  { value: 1, label: 'Mới', variant: 'danger' },
  { value: 2, label: 'Đang xử lý', variant: 'warning' },
  { value: 3, label: 'Đã trả lời', variant: 'success' },
  { value: 4, label: 'Bỏ qua', variant: 'default' },
]

function sameSender(first, second, isGroup) {
  if (!first || !second || first.isFromPage || second.isFromPage) return false
  if (first.senderExternalId && second.senderExternalId) return first.senderExternalId === second.senderExternalId
  const a = first.senderName?.trim()
  const b = second.senderName?.trim()
  if (a && b) return a === b
  return !isGroup && !first.senderExternalId && !second.senderExternalId && !a && !b
}

function QuotedMessage({ quote, channelName, onJump }) {
  if (!quote) return null
  if (!quote.available) return <div className="crm-message-quote crm-message-quote--unavailable">Trả lời một tin trước đó</div>
  const sender = quote.isFromPage ? (channelName || 'VNI') : (quote.senderName || 'Khách hàng')
  return (
    <button type="button" className="crm-message-quote" onClick={() => onJump(quote.messageId)}>
      <strong>{sender}</strong><span className="crm-message-quote__text">{quote.text || 'Tin nhắn'}</span>
    </button>
  )
}

/**
 * Nháp, AI, ghi chú, hẹn giờ và cơ hội sống theo đúng một hội thoại: đổi khoá thì dựng lại từ đầu,
 * callback cũ của hội thoại trước không còn component để cập nhật.
 *
 * Lệnh hẹn giờ/tạo cơ hội hoàn tất sau khi đã rời hội thoại thì tăng số lần của đúng khoá đó: nếu
 * người dùng đã quay lại, bản dựng mới tải lại dữ liệu từ máy chủ thay vì hiện trạng thái cũ.
 */
export const InboxDetail = (props) => {
  const key = conversationKey(props.item) || 'none'
  const [lateWrites, setLateWrites] = useState({})
  return (
    <InboxDetailBody
      key={key}
      {...props}
      lateWrites={lateWrites[key] || 0}
      onLateWrite={() => setLateWrites((prev) => ({ ...prev, [key]: (prev[key] || 0) + 1 }))}
    />
  )
}

const InboxDetailBody = ({
  item,
  lateWrites,
  onLateWrite,
  detail,
  loading = false,
  users = [],
  tags = [],
  canCare,
  isReadOnly,
  onBack,
  onSendReply,
  onRefreshDetail,
  onPersonalSent,
  onAddNote,
  onChangeStatus,
  onAssign,
  onAttachTag,
  onDetachTag,
  onOpenCustomerPanel,
  mockMessaging = false,
  onMockIncoming,
}) => {
  const [replyText, setReplyText] = useState('')
  const [zaloError, setZaloError] = useState('')
  const [zaloNetworkError, setZaloNetworkError] = useState(false)
  const [confirmation, setConfirmation] = useState(null)
  const [pendingDelivery, setPendingDelivery] = useState(null)
  const [replyTarget, setReplyTarget] = useState(null)
  const replyTargetRef = useRef(null)
  const replyInputRef = useRef(null)
  const sendLockRef = useRef(false)
  const confirmationRef = useRef(null)
  const requestRef = useRef(null)
  const changeReplyTarget = (target) => {
    replyTargetRef.current = target
    setReplyTarget(target)
  }
  const replyTextRef = useRef(replyText)
  const refreshRef = useRef(onRefreshDetail)
  useLayoutEffect(() => {
    replyTextRef.current = replyText
    refreshRef.current = onRefreshDetail
  })
  const [mockBusy, setMockBusy] = useState(false)
  const [sending, setSending] = useState(false)
  const [noteOpen, setNoteOpen] = useState(false)
  const [membersOpen, setMembersOpen] = useState(false)
  const [noteText, setNoteText] = useState('')
  const [tagSelectOpen, setTagSelectOpen] = useState(false)
  const [aiLoading, setAiLoading] = useState(false)
  const [aiError, setAiError] = useState(null)
  const chatScroll = useChatScroll({ kind: item?.kind, detail, loading })
  const messageRefs = useRef(new Map())
  const highlightTimerRef = useRef(null)
  const [highlightedMessage, setHighlightedMessage] = useState(null)
  useEffect(() => () => clearTimeout(highlightTimerRef.current), [])
  const jumpToMessage = (messageId) => {
    const target = messageRefs.current.get(messageId)
    if (!target) return
    chatScroll.stopFollowing()
    const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
    target.scrollIntoView?.({ behavior: reduced ? 'auto' : 'smooth', block: 'center' })
    setHighlightedMessage(messageId)
    clearTimeout(highlightTimerRef.current)
    highlightTimerRef.current = setTimeout(() => setHighlightedMessage(null), 1200)
  }

  // false sau khi rời hội thoại: kết quả trễ không được hiện như thể thuộc hội thoại mới.
  const mountedRef = useRef(true)
  useEffect(() => {
    mountedRef.current = true
    return () => {
      mountedRef.current = false
    }
  }, [])

  // Lỗi của lệnh đã gửi vẫn phải báo, nhưng khi đã rời hội thoại thì ghi rõ tên người nhận.
  const withRecipient = (msg) =>
    mountedRef.current ? msg : `${item?.displayName || 'Hội thoại trước'}: ${msg}`

  const navigate = useNavigate()
  const [openOpportunity, setOpenOpportunity] = useState(null)
  const [, setLoadingOpportunity] = useState(false)
  const [creatingOpportunity, setCreatingOpportunity] = useState(false)

  // Scheduled messages state
  const [scheduledMessages, setScheduledMessages] = useState([])
  const [scheduleModalOpen, setScheduleModalOpen] = useState(false)
  const [editingScheduleMessage, setEditingScheduleMessage] = useState(null)
  const [savingSchedule, setSavingSchedule] = useState(false)

  const [exportOpen, setExportOpen] = useState(false)
  const auth = useAuth()
  const effectiveCanCare = canCare !== undefined ? canCare : auth.canCare
  const effectiveIsReadOnly = isReadOnly !== undefined ? isReadOnly : auth.isReadOnly
  const narrow = useNarrowInbox()
  const canSuggestAi = effectiveCanCare && !effectiveIsReadOnly

  // Load scheduled messages for message conversation. Chỉ nhận phản hồi của lần tải mới nhất: lần tải lúc mở
  // và lần tải lại sau lệnh ghi có thể về không theo thứ tự.
  const scheduleReqRef = useRef(0)
  const itemId = item?.id ?? null
  const itemKind = item?.kind
  const isZalo = itemKind === 1 && isZaloConversation(item, detail?.conversation)
  const deliveryState = detail?.conversation?.replyPolicy?.deliveryState
  useEffect(() => {
    if (!isZalo || !['Sending', 'Uncertain'].includes(deliveryState)) return undefined
    let timer
    const update = () => {
      clearInterval(timer)
      if (document.visibilityState === 'visible') {
        timer = setInterval(() => { void refreshRef.current?.({ background: true }) }, 10000)
      }
    }
    update()
    document.addEventListener('visibilitychange', update)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', update)
    }
  }, [isZalo, deliveryState, itemId])

  useEffect(() => {
    if (!pendingDelivery) return
    const messages = detail?.conversation?.messages || []
    const arrived = messages.some((message) => {
      const id = message.id || message.externalMessageId
      const expected = pendingDelivery.groupMention
        ? `@${pendingDelivery.targetName} ${pendingDelivery.text}` : pendingDelivery.text
      return id && !pendingDelivery.ids.has(id) && message.isFromPage && message.text?.trim() === expected
    })
    if (!arrived) return
    let active = true
    queueMicrotask(() => {
      if (!active) return
      if (requestRef.current?.id === pendingDelivery.requestId) requestRef.current = null
      const sameTarget = (replyTargetRef.current?.id ?? null) === pendingDelivery.targetId
      if (sameTarget && pendingDelivery.targetId) {
        replyTargetRef.current = null
        setReplyTarget(null)
      }
      if (replyTextRef.current.trim() === pendingDelivery.text && sameTarget) {
        replyTextRef.current = ''
        setReplyText('')
        setZaloError('')
        if (confirmationRef.current?.text === pendingDelivery.text
            && (confirmationRef.current?.target?.id ?? null) === pendingDelivery.targetId) {
          confirmationRef.current = null
          setConfirmation(null)
        }
        toast.success('Tin trước đã tới khách.')
      }
      setPendingDelivery(null)
    })
    return () => { active = false }
  }, [detail, pendingDelivery])
  const loadScheduledMessages = useCallback(async () => {
    const req = ++scheduleReqRef.current
    if (!itemId || itemKind !== 1 || effectiveIsReadOnly || isZalo) {
      setScheduledMessages([])
      return
    }
    let list = []
    try {
      const data = await scheduledMessageApi.listByConversation(itemId)
      list = Array.isArray(data) ? data : []
    } catch {
      list = []
    }
    if (req === scheduleReqRef.current && mountedRef.current) setScheduledMessages(list)
  }, [itemId, itemKind, effectiveIsReadOnly, isZalo])

  useEffect(() => {
    let active = true
    async function load() {
      await loadScheduledMessages()
      if (!active) return
    }
    void load()
    return () => {
      active = false
    }
  }, [loadScheduledMessages, lateWrites])

  useEffect(() => {
    if (!itemId) return undefined
    let active = true
    async function checkOpp() {
      setLoadingOpportunity(true)
      try {
        const opp = await opportunityApi.byConversation(
          itemKind === 2 ? 'comment' : 'message',
          itemId,
        )
        if (!active) return
        if (opp && (opp.status === 1 || !opp.status) && !opp.isArchived) {
          setOpenOpportunity(opp)
        } else {
          setOpenOpportunity(null)
        }
      } catch {
        if (active) setOpenOpportunity(null)
      } finally {
        if (active) setLoadingOpportunity(false)
      }
    }
    async function run() {
      await checkOpp()
    }
    void run()
    return () => {
      active = false
    }
  }, [itemId, itemKind, lateWrites])

  const handleCreateOpportunity = async () => {
    if (creatingOpportunity || !item?.id || effectiveIsReadOnly) return
    setCreatingOpportunity(true)
    try {
      const res = await opportunityApi.fromConversation({
        kind: item.kind === 2 ? 'comment' : 'message',
        id: item.id,
      })
      toast.success(withRecipient('Đã tạo cơ hội từ hội thoại'))
      if (mountedRef.current) setOpenOpportunity(res)
      else onLateWrite()
    } catch (err) {
      toast.error(withRecipient(err?.response?.data?.message || err?.message || 'Không thể tạo cơ hội'))
    } finally {
      setCreatingOpportunity(false)
    }
  }

  const handleViewOpportunity = () => {
    if (openOpportunity?.id) {
      navigate(`/tasks?opportunity=${openOpportunity.id}`)
    }
  }

  if (!item) {
    return (
      <div className="crm-chat-pane" style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', color: 'var(--crm-text-muted)' }}>
        <p>Chọn một hội thoại hoặc bình luận để xem nội dung chi tiết</p>
      </div>
    )
  }

  const isMessage = item.kind === 1
  const conv = isMessage ? detail?.conversation : null
  const thread = !isMessage ? detail?.thread : null
  const isGroup = isZalo && isZaloGroup(conv)
  const zaloPersonal = isZalo && isZaloPersonal(item, conv)
  const zaloNotice = isZalo && !zaloPersonal && !loading ? zaloReplyNotice(conv) : null

  const replyVariables = {
    customerName: conv?.participantName || thread?.authorName || item.displayName,
    employeeName: auth.user?.displayName || auth.user?.userName,
    channelName: conv?.channelName || thread?.channelName || item.channelName,
  }
  const assignedUserId = conv?.assignedUserId || item?.assignedUserId
  const assignedName = conv?.assignedTo || item?.assignedTo

  // N2: chưa có dữ liệu xác nhận (đang tải hoặc lỗi) thì khoá. Xem canReplyTo.
  const canSend = !effectiveIsReadOnly && canReplyTo(item, detail, loading)

  const isWindowClosed = Boolean(
    !loading &&
      detail &&
      isMessage &&
      (conv?.isReplyWindowOpen === false || conv?.canReply === false),
  )

  const handleSuggestAi = async () => {
    if (aiLoading || !canSuggestAi) return
    setAiLoading(true)
    setAiError(null)
    try {
      const res = await inboxApi.suggestReply(item.kind, item.id)
      if (!mountedRef.current) return
      const draft = res?.draft || res?.data?.draft || (typeof res === 'string' ? res : '')
      if (draft) {
        setReplyText(draft)
      }
    } catch (err) {
      if (!mountedRef.current) return
      const msg = err?.response?.data?.message || err?.message || 'Không thể tạo bản nháp gợi ý từ AI'
      setAiError(msg)
      toast.error(msg)
    } finally {
      setAiLoading(false)
    }
  }

  const openConfirmation = (snapshot) => {
    confirmationRef.current = snapshot
    setConfirmation(snapshot)
  }

  const sendZalo = async (snapshot) => {
    if (sendLockRef.current) return
    sendLockRef.current = true
    setSending(true)
    setZaloError('')
    const confirmAttemptId = snapshot.confirmUncertain ? snapshot.uncertainAttemptId : null
    const previous = requestRef.current
    let id
    try {
      id = previous?.retryable && previous.text === snapshot.text && previous.confirmAttemptId === confirmAttemptId
        && previous.targetId === (snapshot.target?.id ?? null)
        ? previous.id : createZaloRequestId()
    } catch {
      sendLockRef.current = false
      setSending(false)
      setZaloError('Không thể chuẩn bị gửi tin. Vui lòng thử lại.')
      return
    }
    requestRef.current = { id, text: snapshot.text, confirmAttemptId, targetId: snapshot.target?.id ?? null, retryable: false }
    const sentMessageIds = new Set((conv?.messages || []).map((message) => message.id || message.externalMessageId).filter(Boolean))
    const options = { clientRequestId: id }
    if (snapshot.target) options.replyToMessageId = snapshot.target.id
    if (snapshot.fee) options.acknowledgeFee = true
    if (snapshot.confirmUncertain) {
      options.confirmUncertain = true
      options.uncertainAttemptId = snapshot.uncertainAttemptId
    }
    chatScroll.startSend()
    try {
      await onSendReply(snapshot.text, item, options)
      chatScroll.finishSend('success')
      requestRef.current = null
      if (mountedRef.current) {
        if (replyTextRef.current.trim() === snapshot.text && (replyTargetRef.current?.id ?? null) === (snapshot.target?.id ?? null)) {
          replyTextRef.current = ''
          setReplyText('')
        }
        if (snapshot.target && replyTargetRef.current?.id === snapshot.target.id) changeReplyTarget(null)
        setPendingDelivery(null)
      }
    } catch (err) {
      chatScroll.finishSend('error')
      const status = err?.response?.status
      const code = err?.response?.data?.errorCode
      const uncertainNetwork = !err?.notSent && (!err?.response || status === 408 || status >= 500)
      if (requestRef.current?.id === id) {
        if (uncertainNetwork) requestRef.current.retryable = true
        else requestRef.current = null
      }
      let message = err?.notSent ? err.message : (err?.response?.data?.message || 'Không thể gửi tin. Vui lòng thử lại.')
      if (uncertainNetwork) message = 'Mất kết nối khi gửi, chưa rõ tin đã đi chưa. Bấm gửi lại với cùng nội dung sẽ không tạo tin trùng.'
      else if (code === 'ZALO_UNCERTAIN_ALREADY_RESOLVED') message = 'Tin trước đã có kết quả. Hãy xem lại hội thoại trước khi gửi tiếp.'
      else if (code === 'ZALO_SEND_IN_PROGRESS') message = 'Một tin khác đang được gửi, hãy chờ giây lát.'
      else if (code === 'ZALO_DELIVERY_UNCERTAIN') message = 'Chưa rõ khách đã nhận tin hay chưa. Hãy kiểm tra trên Zalo trước khi gửi lại.'
      else if (code === 'ZALO_REPLY_TARGET_INVALID') message = 'Tin bạn muốn trả lời không còn hợp lệ. Hãy kiểm tra rồi gửi lại.'
      if (!mountedRef.current) {
        toast.error(withRecipient(message))
        return
      }
      setZaloNetworkError(uncertainNetwork)
      if (code === 'ZALO_REPLY_TARGET_INVALID' && replyTargetRef.current?.id === snapshot.target?.id) changeReplyTarget(null)
      if (uncertainNetwork || code === 'ZALO_DELIVERY_UNCERTAIN') {
        setPendingDelivery({ text: snapshot.text, ids: sentMessageIds, requestId: id,
          targetId: snapshot.target?.id ?? null, targetName: snapshot.target?.name, groupMention: Boolean(snapshot.target && snapshot.group) })
      }
      if (code === 'ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED' && !snapshot.fee) {
        openConfirmation({ ...snapshot, fee: true })
      } else if ((code !== 'ZALO_DELIVERY_UNCERTAIN' || !err?.zaloRefreshSucceeded)
          && !(uncertainNetwork && err?.zaloRefreshSucceeded && err.zaloDeliveryState != null)) {
        setZaloError(message)
      }
    } finally {
      sendLockRef.current = false
      if (mountedRef.current) setSending(false)
    }
  }

  const handleSend = async (e) => {
    e.preventDefault()
    const text = replyText.trim()
    if (!text || sending || sendLockRef.current || confirmationRef.current || effectiveIsReadOnly || !canSend) return
    if (isZalo) {
      setZaloError('')
      if (!isGroup && text.length > 2000) {
        setZaloError(`Tin nhắn có ${text.length} ký tự. Tối đa 2.000 ký tự.`)
        return
      }
      const policy = conv?.replyPolicy
      if (policy?.state === 'DeliveryUncertain' && !policy.uncertainAttemptId) {
        setZaloError('Chưa xác định được tin trước. Hãy tải lại hội thoại và kiểm tra trên Zalo.')
        return
      }
      const snapshot = {
        text,
        fee: Boolean(policy?.directFeeWarning),
        confirmUncertain: policy?.state === 'DeliveryUncertain',
        uncertainAttemptId: policy?.uncertainAttemptId ?? null,
        target: replyTargetRef.current,
        group: isGroup,
      }
      if (snapshot.fee || snapshot.confirmUncertain) openConfirmation(snapshot)
      else await sendZalo(snapshot)
      return
    }
    setSending(true)
    chatScroll.startSend()
    try {
      await onSendReply(text, item)
      chatScroll.finishSend('success')
      setReplyText('')
    } catch (err) {
      chatScroll.finishSend('error')
      const msg = 'Lỗi gửi phản hồi: ' + (err?.response?.data?.message || err?.message)
      if (mountedRef.current) alert(msg)
      else toast.error(withRecipient(msg))
    } finally {
      setSending(false)
    }
  }

  const handleOpenScheduleModal = () => {
    if (!canSend || effectiveIsReadOnly || !isMessage) return
    setEditingScheduleMessage(null)
    setScheduleModalOpen(true)
  }

  const handleOpenEditSchedule = (msg) => {
    if (effectiveIsReadOnly) return
    setEditingScheduleMessage(msg)
    setScheduleModalOpen(true)
  }

  const handleConfirmSchedule = async ({ text, scheduledAtUtc }) => {
    // Quyền trả lời có thể đã đổi trong lúc modal mở.
    if (!editingScheduleMessage && !canSend) {
      toast.error('Hội thoại chưa xác nhận được quyền trả lời, chưa hẹn giờ gửi')
      return
    }
    setSavingSchedule(true)
    try {
      if (editingScheduleMessage) {
        await scheduledMessageApi.update(editingScheduleMessage.id, { text, scheduledAtUtc })
        toast.success(withRecipient('Đã cập nhật tin hẹn giờ'))
      } else {
        await scheduledMessageApi.create({
          pageConversationId: item.id,
          text,
          scheduledAtUtc,
        })
        toast.success(withRecipient('Đã hẹn giờ gửi tin'))
        setReplyText('')
      }
      setScheduleModalOpen(false)
      setEditingScheduleMessage(null)
      if (mountedRef.current) await loadScheduledMessages()
      else onLateWrite()
    } catch (err) {
      toast.error(withRecipient(err?.response?.data?.message || err?.message || 'Không thể lưu tin hẹn giờ'))
    } finally {
      setSavingSchedule(false)
    }
  }

  const handleCancelSchedule = async (id) => {
    try {
      await scheduledMessageApi.cancel(id)
      toast.success(withRecipient('Đã huỷ tin hẹn giờ'))
      if (mountedRef.current) await loadScheduledMessages()
      else onLateWrite()
    } catch (err) {
      toast.error(withRecipient(err?.response?.data?.message || err?.message || 'Không thể huỷ tin hẹn giờ'))
    }
  }

  const handleSaveNote = async () => {
    if (!noteText.trim()) return
    try {
      await onAddNote(noteText.trim(), item)
      setNoteText('')
      setNoteOpen(false)
    } catch (err) {
      const msg = 'Lỗi lưu ghi chú: ' + (err?.response?.data?.message || err?.message)
      if (mountedRef.current) alert(msg)
      else toast.error(withRecipient(msg))
    }
  }

  const handleStatusChange = async (e) => {
    const newStatus = parseInt(e.target.value, 10)
    if (newStatus && onChangeStatus) {
      await onChangeStatus(newStatus, item)
    }
  }

  const handleAssignChange = async (e) => {
    const userId = e.target.value || null
    const selectedUser = users.find((u) => u.id === userId)
    const userName = selectedUser ? (selectedUser.displayName || selectedUser.userName) : null
    if (onAssign) {
      await onAssign(userId, userName, item)
    }
  }

  const handleAttachTagSelect = async (e) => {
    const tagId = e.target.value
    if (tagId && onAttachTag) {
      await onAttachTag(tagId, item)
      setTagSelectOpen(false)
    }
  }

  // Active tags attached to this item
  const currentTags = detail?.tags || item.tags || []
  const availableTags = tags.filter((t) => !currentTags.some((ct) => ct.id === t.id))

  return (
    <div className="crm-chat-pane" data-testid="inbox-detail-pane">
      {/* Header */}
      <div className="crm-chat-header" style={{ flexWrap: 'wrap', gap: '12px' }}>
        {isMessage && auth.canCare && (
          <div>
            <button type="button" onClick={() => setExportOpen(!exportOpen)} aria-expanded={exportOpen}>Xuất</button>
            {exportOpen && <div role="menu">
              {[["html", "HTML (xem trên trình duyệt)"], ["txt", "TXT"], ["json", "JSON"]].map(([format, label]) => (
                <button type="button" role="menuitem" key={format} onClick={async () => {
                  setExportOpen(false)
                  try {
                    const { blob, fileName } = await inboxApi.exportMessage(item.id, format)
                    const url = URL.createObjectURL(blob)
                    const link = document.createElement('a')
                    link.href = url
                    link.download = fileName
                    document.body.appendChild(link)
                    link.click()
                    link.remove()
                    URL.revokeObjectURL(url)
                  } catch (err) {
                    toast.error('Không xuất được hội thoại: ' + (err?.response?.data?.message || err?.message))
                  }
                }}>{label}</button>
              ))}
            </div>}
          </div>
        )}
        <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
          {/* Mobile Back Button */}
          {onBack && (
            <button
              type="button"
              onClick={onBack}
              data-testid="btn-back-to-list"
              className="crm-back-to-list"
              aria-label="Quay lại danh sách"
            >
              {narrow ? '←' : '← Danh sách'}
            </button>
          )}

          <div>
            <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
              <h3 style={{ margin: 0, fontSize: '16px', fontWeight: '700' }} data-testid="detail-display-name">
                {item.displayName || 'Khách hàng'}
              </h3>
              <Badge variant={isMessage ? 'primary' : 'default'} size="sm">
                <><Icon name={isMessage ? 'message' : 'note'} size={12} /> {isMessage ? 'Tin nhắn' : 'Bình luận'}</>
              </Badge>
              {zaloPersonal && <Badge variant="info" size="sm">Zalo cá nhân</Badge>}
              {isGroup && <Badge variant="info" size="sm">Nhóm Zalo</Badge>}
            </div>
            <div style={{ fontSize: '13px', color: 'var(--crm-text-muted)', marginTop: '2px', display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
              <span>Kênh: <strong className="crm-channel-name">{item.channelName || 'Facebook'}</strong></span>
              <span>•</span>
              <span>Thời gian: {formatVietnamDateTime(item.lastCustomerActivityAt)}</span>
              {isMessage && zaloPersonal && isGroup && (
                <>
                  <span>•</span>
                  <button type="button" className="crm-link-btn" onClick={() => setMembersOpen(true)}>Thành viên</button>
                  {membersOpen && <ZaloMembersDialog conversationId={item.id} onClose={() => setMembersOpen(false)} />}
                </>
              )}

              {narrow && onOpenCustomerPanel && (
                <button
                  type="button"
                  onClick={onOpenCustomerPanel}
                  data-testid="toggle-customer-panel"
                  aria-label="Mở hồ sơ"
                  title="Mở hồ sơ"
                  className="crm-open-profile"
                >
                  <Icon name="user" size={18} />
                </button>
              )}

              {/* Hồ sơ khách mở từ nút Mở hồ sơ trong cột hồ sơ. */}
            </div>
          </div>
        </div>

        {/* Care Action Bar: Status, Assign, Note, Reminder, Tag */}
        <div className="crm-chat-actions" data-testid="care-actions">
          {narrow && canCare ? (
            <ActionMenu
              triggerLabel="Thao tác hội thoại"
              triggerTestId="inbox-actions-menu"
              trigger={<span aria-hidden="true">⋯</span>}
              // handleCreateOpportunity đọc mountedRef sau khi await: body unmount theo key hội thoại thì gọi onLateWrite, không setState.
              // oxlint-disable-next-line react/refs
              items={[
                { type: 'header', label: 'Trạng thái', key: 'status-h' },
                ...STATUS_OPTIONS.map((st) => ({
                  key: `status-${st.value}`,
                  label: st.label,
                  onSelect: () => onChangeStatus?.(st.value, item),
                })),
                { type: 'header', label: 'Phụ trách', key: 'assign-h' },
                {
                  key: 'assign-none',
                  label: 'Chưa gán',
                  onSelect: () => onAssign?.(null, null, item),
                },
                ...users.map((u) => ({
                  key: `assign-${u.id}`,
                  label: u.displayName || u.userName,
                  onSelect: () => onAssign?.(u.id, u.displayName || u.userName, item),
                })),
                { key: 'note', label: 'Ghi chú', onSelect: () => setNoteOpen(true) },
                { key: 'tag', label: 'Tag', onSelect: () => setTagSelectOpen(true) },
                openOpportunity
                  ? { key: 'view-opp', label: 'Xem cơ hội', onSelect: handleViewOpportunity }
                  : !effectiveIsReadOnly && {
                      key: 'create-opp',
                      label: 'Tạo cơ hội',
                      onSelect: handleCreateOpportunity,
                    },
              ].filter(Boolean)}
            />
          ) : (
            canCare && (
            <>
              <SearchableSelect
                className="crm-form-input"
                style={{ fontSize: '12px', padding: '6px 10px', width: 'auto', cursor: 'pointer' }}
                value={item.status || 1}
                onChange={handleStatusChange}
                data-testid="select-change-status"
                aria-label="Trạng thái"
              >
                {STATUS_OPTIONS.map((st) => (
                  <option key={st.value} value={st.value}>
                    {st.label}
                  </option>
                ))}
              </SearchableSelect>

              <SearchableSelect
                className="crm-form-input"
                style={{ fontSize: '12px', padding: '6px 10px', width: 'auto', cursor: 'pointer' }}
                value={item.assignedUserId || ''}
                onChange={handleAssignChange}
                data-testid="select-assign-user"
                aria-label="Phụ trách"
              >
                <option value="">Chưa gán</option>
                {users.map((u) => (
                  <option key={u.id} value={u.id}>
                    {u.displayName || u.userName}
                  </option>
                ))}
              </SearchableSelect>

              <Button
                variant="secondary"
                size="sm"
                onClick={() => setNoteOpen(!noteOpen)}
                data-testid="btn-add-note"
              >
                Ghi chú
              </Button>

              <Button
                variant="ghost"
                size="sm"
                onClick={() => setTagSelectOpen(!tagSelectOpen)}
                data-testid="btn-toggle-tag-select"
              >
                <Icon name="tag" size={16} /> Thêm tag
              </Button>

              {openOpportunity ? (
                <Button
                  variant="outline"
                  size="sm"
                  onClick={handleViewOpportunity}
                  data-testid="btn-view-opportunity"
                  title="Xem cơ hội đang mở"
                >
                  <Icon name="target" size={16} /> Xem cơ hội
                </Button>
              ) : (
                !effectiveIsReadOnly && (
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={handleCreateOpportunity}
                    isLoading={creatingOpportunity}
                    data-testid="btn-create-opportunity"
                    title="Tạo cơ hội từ hội thoại này"
                  >
                    + Tạo cơ hội
                  </Button>
                )
              )}
            </>
            )
          )}
          {!narrow && onOpenCustomerPanel && (
            <Button
              variant="secondary"
              size="sm"
              onClick={onOpenCustomerPanel}
              data-testid="toggle-customer-panel"
              aria-label="Mở hồ sơ"
              title="Mở hồ sơ"
            >
              <Icon name="user" size={14} /> Mở hồ sơ
            </Button>
          )}
        </div>
      </div>

      {/* Tag Chips Bar */}
      <div style={{ padding: '8px 20px', background: 'var(--crm-surface-subtle)', borderBottom: '1px solid var(--crm-border)', display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }} data-testid="detail-tags-bar">
        <span style={{ fontSize: '12px', fontWeight: 600, color: 'var(--crm-text-muted)' }}>Tag:</span>
        {currentTags.length === 0 ? (
          <span style={{ fontSize: '12px', color: 'var(--crm-text-muted)' }}>Chưa có tag</span>
        ) : (
          currentTags.map((t) => (
            <span
              key={t.id}
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                gap: '4px',
                fontSize: '11px',
                padding: '2px 8px',
                borderRadius: '4px',
                backgroundColor: whiteTextBackground(t.color || '#607D8B'),
                color: '#FFFFFF',
                fontWeight: 600,
              }}
              data-testid={`tag-badge-${t.id}`}
            >
              {t.name}
              {canCare && onDetachTag && (
                <button
                  type="button"
                  onClick={() => onDetachTag(t.id, item)}
                  style={{
                    background: 'none',
                    border: 'none',
                    color: '#FFFFFF',
                    cursor: 'pointer',
                    padding: 0,
                    marginLeft: '2px',
                    fontSize: '12px',
                    fontWeight: 700,
                  }}
                  title="Gỡ tag"
                  data-testid={`btn-detach-tag-${t.id}`}
                >
                  ×
                </button>
              )}
            </span>
          ))
        )}

        {/* Tag Selection Dropdown */}
        {tagSelectOpen && canCare && (
          <SearchableSelect
            className="crm-form-input"
            style={{ fontSize: '11px', padding: '4px 8px', width: 'auto', cursor: 'pointer' }}
            onChange={handleAttachTagSelect}
            defaultValue=""
            data-testid="select-attach-tag"
          >
            <option value="" disabled>Chọn tag để gắn...</option>
            {availableTags.map((t) => (
              <option key={t.id} value={t.id}>
                + {t.name}
              </option>
            ))}
          </SearchableSelect>
        )}
      </div>

      {/* Internal Note Panel */}
      {noteOpen && canCare && (
        <div style={{ padding: '12px 20px', background: 'var(--crm-warning-light)', borderBottom: '1px solid var(--crm-border)' }} data-testid="inbox-note-panel">
          <div style={{ display: 'flex', gap: '8px' }}>
            <input
              type="text"
              className="crm-chat-input"
              placeholder="Nhập ghi chú nội bộ cho hội thoại/bình luận này..."
              value={noteText}
              onChange={(e) => setNoteText(e.target.value)}
              data-testid="input-note-text"
            />
            <Button variant="primary" size="sm" onClick={handleSaveNote} data-testid="btn-save-note">
              Lưu
            </Button>
          </div>
          {(conv?.internalNote || thread?.internalNote) && (
            <div style={{ fontSize: '12px', color: 'var(--crm-text-muted)', marginTop: '6px' }}>
              Ghi chú hiện tại: <em>{conv?.internalNote || thread?.internalNote}</em>
            </div>
          )}
        </div>
      )}

      {/* Messages Thread Body */}
      <div ref={chatScroll.ref} className="crm-chat-messages" data-testid="chat-messages">
        {loading ? (
          <div style={{ textAlign: 'center', padding: '32px', color: 'var(--crm-text-muted)' }}>
            Đang tải nội dung chi tiết...
          </div>
        ) : isMessage ? (
          /* Messenger Thread */
          conv?.messages && conv.messages.length > 0 ? (
            conv.messages.map((m, index) => {
              const isOutgoing = m.isFromPage
              const previous = conv.messages[index - 1]
              const next = conv.messages[index + 1]
              const firstInRun = !sameSender(previous, m, isGroup)
              const lastInRun = !sameSender(m, next, isGroup)
              const name = isGroup ? (m.senderName?.trim() || 'Thành viên nhóm') : (conv.participantName || item.displayName || 'Khách hàng')
              const avatar = isGroup ? m.senderAvatarUrl : conv.participantAvatarUrl
              const id = m.id || m.externalMessageId
              const body = (
                <div className={`crm-msg-bubble ${isOutgoing ? 'crm-msg-outgoing' : 'crm-msg-incoming'}${highlightedMessage === m.id ? ' crm-message-highlight' : ''}`}
                  data-testid={`msg-bubble-${id}`}>
                  {isGroup && !isOutgoing && firstInRun && <div className="crm-msg-sender">{name}</div>}
                  <QuotedMessage quote={m.quoted} channelName={conv.channelName} onJump={jumpToMessage} />
                  <MessageAttachments json={m.attachmentsJson} text={m.text} />
                  {m.text && <p className="crm-message-text">{m.text}</p>}
                  {isOutgoing && m.sentByStaffName && <span className="crm-message-sent-by">{m.sentByStaffName} gửi từ CRM · Đã gửi</span>}
                  {isOutgoing && m.campaignName && <span className="crm-message-sent-by">Chiến dịch: {m.campaignName}</span>}
                  <span className="crm-message-time" style={{ textAlign: isOutgoing ? 'right' : 'left' }}>{formatVietnamDateTime(m.sentAt)}</span>
                </div>
              )
              return (
                <div
                  key={id}
                  ref={(element) => { if (element && m.id) messageRefs.current.set(m.id, element); else if (m.id) messageRefs.current.delete(m.id) }}
                  className={`crm-thread-item crm-message-row ${isOutgoing ? 'crm-message-row--out' : 'crm-message-row--in'}`}
                  data-direction={isOutgoing ? 'out' : 'in'}
                >
                  {!isOutgoing && <div className="crm-message-avatar-slot" aria-hidden="true">{lastInRun && <Avatar url={avatar} name={name} size={28} className="crm-message-avatar" />}</div>}
                  {body}
                  {isZalo && !isOutgoing && canSend && m.id && (
                    <button type="button" className="crm-message-reply" aria-label={`Trả lời tin của ${name}`} title="Trả lời"
                      onClick={() => { changeReplyTarget({ id: m.id, name, text: m.text || 'Tệp đính kèm' }); replyInputRef.current?.focus() }}>
                      <Icon name="reply" size={16} />
                    </button>
                  )}
                </div>
              )
            })
          ) : (
            <div style={{ textAlign: 'center', color: 'var(--crm-text-muted)', padding: '24px' }}>
              Chưa có tin nhắn trong hội thoại này
            </div>
          )
        ) : (
          /* Comment Thread */
          <div className="crm-comment-thread">
            {/* Post Preview Info */}
            {thread?.postMessage && (
              <div
                className="crm-thread-item crm-comment-post"
                data-direction="context"
                style={{
                  background: 'var(--crm-surface)',
                  border: '1px solid var(--crm-border)',
                  borderRadius: 'var(--crm-radius-md)',
                  padding: '12px 16px',
                  marginBottom: '16px',
                }}
                data-testid="comment-post-preview"
              >
                <div style={{ fontSize: '12px', fontWeight: 600, color: 'var(--crm-primary)', marginBottom: '4px' }}>
                  Bài viết gốc:
                </div>
                <div style={{ fontSize: '13px', color: 'var(--crm-text)' }}>{thread.postMessage}</div>
                {safeHttpUrl(thread.postPermalinkUrl) && (
                  <a
                    href={safeHttpUrl(thread.postPermalinkUrl)}
                    target="_blank"
                    rel="noreferrer"
                    style={{ fontSize: '12px', color: 'var(--crm-primary)', marginTop: '4px', display: 'inline-block' }}
                  >
                    Xem bài viết trên Facebook <Icon name="external-link" size={12} />
                  </a>
                )}
              </div>
            )}

            {/* Main Customer Comment */}
            <div
              className="crm-thread-item crm-msg-bubble crm-msg-incoming crm-comment-main"
              data-direction="in"
              style={{ width: '100%', maxWidth: '100%', marginBottom: '12px' }}
              data-testid="main-comment-bubble"
            >
              <div style={{ fontWeight: 700, fontSize: '13px', marginBottom: '4px', color: 'var(--crm-primary)' }}>
                {thread?.authorName || item.displayName || 'Khách hàng'}
              </div>
              <p style={{ margin: 0 }}>{thread?.message || item.snippet}</p>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '11px', marginTop: '6px', opacity: 0.8 }}>
                <span>{formatVietnamDateTime(thread?.commentedAt || item.lastCustomerActivityAt)}</span>
                <span><Icon name="thumbs-up" size={12} /> {thread?.likeCount || 0} lượt thích</span>
              </div>
            </div>

            {/* Replies List */}
            {thread?.replies && thread.replies.length > 0 && (
              <div className="crm-comment-replies" style={{ paddingLeft: '24px', display: 'flex', flexDirection: 'column', gap: '8px' }}>
                <div style={{ fontSize: '12px', fontWeight: 600, color: 'var(--crm-text-muted)' }}>
                  Các câu trả lời ({thread.replies.length}):
                </div>
                {thread.replies.map((rep) => (
                  <div
                    key={rep.id || rep.externalCommentId}
                    className={`crm-thread-item crm-msg-bubble ${rep.isFromPage ? 'crm-msg-outgoing' : 'crm-msg-incoming'}`}
                    data-direction={rep.isFromPage ? 'out' : 'in'}
                    style={{ maxWidth: '85%' }}
                    data-testid={`comment-reply-${rep.id}`}
                  >
                    <div style={{ fontWeight: 600, fontSize: '12px', marginBottom: '2px' }}>
                      {rep.authorName || (rep.isFromPage ? 'Fanpage' : 'Khách')}
                    </div>
                    <p style={{ margin: 0 }}>{rep.message}</p>
                    <span style={{ display: 'block', fontSize: '10px', marginTop: '4px', opacity: 0.8, textAlign: 'right' }}>
                      {formatVietnamDateTime(rep.commentedAt)}
                    </span>
                  </div>
                ))}
              </div>
            )}
          </div>
        )}
      </div>

      {/* Scheduled Messages List */}
      {isMessage && !isZalo && scheduledMessages.length > 0 && (
        <ScheduledMessageList
          messages={scheduledMessages}
          onEdit={handleOpenEditSchedule}
          onCancel={handleCancelSchedule}
          isReadOnly={effectiveIsReadOnly}
        />
      )}

      {/* Footer / Reply Area */}
      <div className="crm-chat-footer">
        {effectiveIsReadOnly ? (
          <div className="crm-readonly-notice" data-testid="readonly-notice">
            <Icon name="lock" size={14} /> Chế độ Chỉ đọc — Thao tác trả lời và chỉnh sửa bị vô hiệu hoá
          </div>
        ) : zaloPersonal ? (
          <ZaloPersonalComposer
            key={item.id}
            conversationId={item.id}
            accountName={conv?.channelName || item.channelName}
            assignedName={assignedName}
            isMine={Boolean(auth.user?.id) && assignedUserId === auth.user.id}
            variables={replyVariables}
            narrow={narrow}
            onSent={() => (onPersonalSent ?? onRefreshDetail)?.()}
            guide={(
              <div className="crm-zalo-reply-notice crm-zalo-personal-guide" data-tone="info" data-testid="zalo-personal-reply-guide">
                <div>
                  <strong>Trả lời trong Zalo</strong>
                  <p>Tài khoản này chưa bật gửi từ CRM. Hãy trả lời trên điện thoại hoặc Zalo Web, tin bạn gửi sẽ hiện lại ở đây khi Zalo Web đang mở.</p>
                </div>
                <a href="https://chat.zalo.me/" target="_blank" rel="noopener noreferrer">Mở Zalo Web</a>
              </div>
            )}
          />
        ) : (
          <>
            {/* TẠM THỜI (demo): Messenger giả */}
            {mockMessaging && item?.kind === 1 && !isZalo && canCare && (
              <div className="crm-mock-banner" data-testid="mock-messaging-banner">
                <span className="crm-mock-banner-text">
                  <Icon name="sparkles" size={14} /> Chế độ tin nhắn mẫu: tin gửi không tới Facebook, khách mẫu sẽ tự trả lời sau vài giây.
                </span>
                <button
                  type="button"
                  className="crm-mock-banner-btn"
                  data-testid="btn-mock-incoming"
                  disabled={mockBusy}
                  onClick={async () => {
                    setMockBusy(true)
                    try {
                      await onMockIncoming?.(item)
                    } catch (err) {
                      toast.error('Không tạo được tin khách mẫu: ' + (err?.response?.data?.message || err?.message))
                    } finally {
                      if (mountedRef.current) setMockBusy(false)
                    }
                  }}
                >
                  <Icon name="message" size={14} /> {mockBusy ? 'Đang tạo…' : 'Giả lập khách nhắn'}
                </button>
              </div>
            )}

            {/* 24h locked banner when window is confirmed closed */}
            {zaloNotice && (
              <div className="crm-zalo-reply-notice" data-testid="zalo-reply-notice" data-tone={zaloNotice.tone} role={zaloNotice.tone === 'info' ? undefined : 'status'}>
                {zaloNotice.tone === 'info' ? (
                  <><strong>{zaloNotice.title}:</strong>{' '}{zaloNotice.title === 'Nhóm Zalo' ? 'mọi thành viên đều thấy tin này' : zaloNotice.text.replace(/^Trả lời được /, '')}</>
                ) : <><strong>{zaloNotice.title}</strong><p>{zaloNotice.text}</p></>}
              </div>
            )}
            {!isZalo && isWindowClosed && (
              <div
                style={{
                  padding: '12px 16px',
                  marginBottom: '10px',
                  backgroundColor: '#FEF2F2',
                  border: '1px solid #FCA5A5',
                  borderRadius: 'var(--crm-radius-md)',
                  color: '#991B1B',
                }}
                data-testid="reply-locked-24h"
              >
                <div style={{ display: 'flex', alignItems: 'center', gap: '8px', fontWeight: 700, fontSize: '14px', marginBottom: '4px' }}>
                  <Icon name="alert" size={16} />
                  <span>Khoá gửi tin nhắn (Quá 24 giờ)</span>
                </div>
                <p style={{ margin: 0, fontSize: '13px', lineHeight: 1.5 }}>
                  Đã quá cửa sổ 24 giờ kể từ tin nhắn cuối của khách hàng. Theo chính sách của Meta (Standard Messaging 24-hour RESPONSE window), trang không thể gửi thêm tin nhắn trả lời tự do cho khách.
                </p>
              </div>
            )}

            {zaloError && !(zaloNetworkError && deliveryState != null) && (
              <div className="crm-zalo-reply-notice crm-zalo-send-error" data-tone="danger" role="alert" data-testid="zalo-send-error">
                <span>{zaloError}</span>
                <button type="button" onClick={() => setZaloError('')} aria-label="Đóng thông báo"><Icon name="close" size={16} /></button>
              </div>
            )}

            {/* AI suggest error toast banner */}
            {aiError && (
              <div
                className="crm-toast-error"
                data-testid="ai-suggest-toast"
                style={{
                  padding: '8px 12px',
                  marginBottom: '10px',
                  backgroundColor: '#FEF2F2',
                  border: '1px solid #FCA5A5',
                  borderRadius: 'var(--crm-radius-sm)',
                  color: '#991B1B',
                  fontSize: '13px',
                  display: 'flex',
                  justifyContent: 'space-between',
                  alignItems: 'center',
                }}
              >
                <span>{aiError}</span>
                <button
                  type="button"
                  onClick={() => setAiError(null)}
                  style={{ background: 'none', border: 'none', cursor: 'pointer', color: '#991B1B', fontWeight: 'bold' }}
                  aria-label="Đóng thông báo"
                >
                  ×
                </button>
              </div>
            )}

            {/* Reply Form */}
            {isZalo && replyTarget && (
              <div className="crm-zalo-reply-target" data-testid="zalo-reply-target">
                <div className="crm-zalo-reply-target__content">
                  <strong>{isGroup ? 'Nhắc tên' : 'Trả lời'} {replyTarget.name}</strong>
                  <span>{isGroup ? `Nhóm Zalo chưa hỗ trợ trích dẫn, tin sẽ bắt đầu bằng @${replyTarget.name}` : replyTarget.text}</span>
                </div>
                <button type="button" className="crm-zalo-reply-target__clear" aria-label="Bỏ trả lời tin gốc" onClick={() => { changeReplyTarget(null); replyInputRef.current?.focus() }}><Icon name="close" size={16} /></button>
              </div>
            )}
            <form
              onSubmit={handleSend}
              className={`crm-chat-input-box${narrow ? ' crm-chat-input-box--compact' : ''}`}
              data-testid="reply-form"
            >
              <QuickReplyInput
                placeholder={
                  isZalo
                    ? loading ? 'Đang tải thông tin hội thoại...' : !canSend ? 'Chưa thể gửi tin cho khách này' : isGroup ? 'Nhập nội dung gửi vào nhóm Zalo...' : 'Nhập nội dung trả lời khách trên Zalo...'
                    : isMessage
                    ? isWindowClosed
                      ? 'Cửa sổ 24 giờ đã đóng — không thể gửi tin nhắn'
                      : loading
                        ? 'Đang tải thông tin hội thoại...'
                        : 'Nhập nội dung phản hồi tin nhắn Messenger...'
                    : loading
                      ? 'Đang tải thông tin bình luận...'
                      : 'Nhập câu trả lời bình luận Facebook...'
                }
                value={replyText}
                textareaRef={replyInputRef}
                onEscape={replyTarget ? () => changeReplyTarget(null) : undefined}
                onChange={(value) => { replyTextRef.current = value; setReplyText(value); if (isZalo) setZaloError('') }}
                disabled={!canSend || sending}
                variables={replyVariables}
              />
              <div className={narrow ? 'crm-reply-toolbar' : 'crm-reply-toolbar crm-reply-toolbar--inline'}>
                {canSuggestAi && (
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    onClick={handleSuggestAi}
                    isLoading={aiLoading}
                    disabled={aiLoading}
                    data-testid="btn-ai-suggest"
                    aria-label="AI gợi ý"
                    title="AI gợi ý trả lời (chỉ tạo bản nháp)"
                    className={narrow ? 'crm-icon-btn' : ''}
                  >
                    <Icon name="sparkles" size={16} /> {narrow ? null : 'AI gợi ý'}
                  </Button>
                )}
                {isMessage && !isZalo && !effectiveIsReadOnly && (
                  <Button
                    type="button"
                    variant="secondary"
                    size="md"
                    disabled={!canSend || sending}
                    onClick={handleOpenScheduleModal}
                    data-testid="btn-schedule-send"
                    aria-label="Hẹn giờ gửi"
                    title="Hẹn giờ gửi tin nhắn"
                    className={narrow ? 'crm-icon-btn' : ''}
                  >
                    <Icon name="clock" size={16} /> {narrow ? null : 'Hẹn giờ gửi'}
                  </Button>
                )}
                <Button
                  type="submit"
                  variant={narrow ? 'accent' : 'primary'}
                  size={narrow ? 'lg' : 'md'}
                  isLoading={sending}
                  disabled={!canSend || sending}
                  icon={<Icon name="send" size={16} />}
                  data-testid="btn-send-reply"
                >
                  {narrow ? 'Gửi' : 'Trả lời'}
                </Button>
              </div>
            </form>
          </>
        )}
      </div>

      {confirmation && (
        <ConfirmDialog
          title={confirmation.confirmUncertain ? 'Gửi lại tin cho khách?' : 'Tin này có thể bị tính phí'}
          variant={confirmation.confirmUncertain ? 'danger' : 'primary'}
          confirmLabel={confirmation.confirmUncertain ? 'Vẫn gửi' : 'Đồng ý và gửi'}
          onCancel={() => { confirmationRef.current = null; setConfirmation(null) }}
          onConfirm={() => {
            const snapshot = confirmationRef.current
            if (!snapshot || sendLockRef.current) return
            confirmationRef.current = null
            setConfirmation(null)
            void sendZalo(snapshot)
          }}
        >
          {confirmation.confirmUncertain && <p>Khách có thể nhận tin hai lần. Hãy kiểm tra trên Zalo trước khi gửi lại.</p>}
          {confirmation.fee && <p>Khách nhắn lần cuối đã hơn 48 giờ nên Zalo có thể tính phí tin này.</p>}
        </ConfirmDialog>
      )}

      {/* Schedule Message Popover/Modal */}
      {isMessage && !isZalo && !effectiveIsReadOnly && (
        <ScheduleMessagePopover
          isOpen={scheduleModalOpen}
          onClose={() => {
            setScheduleModalOpen(false)
            setEditingScheduleMessage(null)
          }}
          onConfirm={handleConfirmSchedule}
          replyWindowClosesAt={conv?.replyWindowClosesAt || item?.replyWindowClosesAt}
          initialText={editingScheduleMessage ? editingScheduleMessage.text : replyText}
          initialScheduledAt={editingScheduleMessage ? editingScheduleMessage.scheduledAtUtc : null}
          isEdit={Boolean(editingScheduleMessage)}
          isLoading={savingSchedule}
        />
      )}
    </div>
  )
}

export default InboxDetail
