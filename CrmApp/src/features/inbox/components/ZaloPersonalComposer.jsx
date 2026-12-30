import React, { useEffect, useRef, useState } from 'react'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import Icon from '../../../shared/components/Icon'
import QuickReplyInput from './QuickReplyInput'
import useZaloPersonalSend, {
  draftKey, isSending, readImage, restoreDraft, setDraft, setDraftImage, useZaloDraft, useZaloDraftImage, useZaloSentImage,
  useZaloStray, useZaloUnsure,
} from './useZaloPersonalSend'
import { IMAGE_TYPES, MAX_TEXT, PERSON_GONE, campaignWaitingText, cleanText, modeText, reasonText } from './zaloPersonalSendText'

const COUNT_FROM = 1800
const PHOTO_LATER = 'Gửi một tin chữ trước, sau đó mới gửi ảnh được'
const LOST = 'Mất kết nối với CRM, chưa gửi được'

/** Đếm lùi giữa hai lần hỏi máy chủ; không xuống dưới 1. */
function WaitingText({ attempt }) {
  const seconds = attempt.status === 'cho-may' && attempt.waitSeconds > 0 ? attempt.waitSeconds : 0
  const [clock, setClock] = useState({ attempt, passed: 0 })
  if (clock.attempt !== attempt) setClock({ attempt, passed: 0 })
  useEffect(() => {
    if (!seconds) return undefined
    const timer = setInterval(() => setClock((old) => ({ ...old, passed: old.passed + 1 })), 1000)
    return () => clearInterval(timer)
  }, [attempt, seconds])
  return seconds ? `Đang chờ tới lượt, còn khoảng ${Math.max(1, seconds - clock.passed)} giây` : 'Đang gửi…'
}

// Lượt chiến dịch còn chờ máy nhường chỗ cho tin gõ tay, nên không khoá ô soạn.
const campaignWaiting = (attempt) => attempt?.status === 'cho-may' && !!attempt.campaignName

function describe({ status, reason, text, hasMessage, campaignName }) {
  if (campaignWaiting({ status, campaignName })) return [campaignWaitingText(campaignName), '']
  if (status === 'da-gui') {
    if (reason === 'trai-xac-nhan') return ['Đã gửi', 'Máy báo chưa gửi tin này, trái với xác nhận "Khách đã nhận". Kiểm tra lại trên Zalo.']
    // Câu chờ dòng tin đã tự mở đầu bằng "Đã gửi".
    return hasMessage ? ['Đã gửi', ''] : ['', 'Đã gửi. Nội dung sẽ hiện khi Zalo Web gửi lại tin này về CRM.']
  }
  if (status === 'chua-gui') return ['Chưa gửi', reasonText(reason)]
  if (status === 'chua-ro') {
    return ['Chưa rõ', text == null
      ? 'Không còn nội dung tin này. Kiểm tra trên Zalo trước khi gửi lại.'
      : 'Mở Zalo xem tin đã tới khách chưa trước khi gửi lại.']
  }
  return ['Đang gửi', '']
}

/** Yêu cầu gửi cho người bạn mà CRM chưa trả lời. */
function Unsure({ pending, busy, onRetry }) {
  return (
    <div className="crm-zalo-reply-notice crm-zalo-unsure" data-tone="warning" data-testid="zalo-send-unsure">
      <span>Chưa chắc tin này đã tới CRM: {pending.text}</span>
      <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={onRetry}>Thử lại</Button>
    </div>
  )
}

const appended = (draft, text) => draft === text || draft.endsWith(`\n${text}`)

function Attempt({ attempt, draft, draftImage, image, busy, reloading, onCancel, onConfirm, onResend, onRestore }) {
  const { status, text } = attempt
  // Đã có dòng tin và hội thoại đã tải lại thì dòng tin thay cho bong bóng.
  if (status === 'da-gui' && attempt.reason !== 'trai-xac-nhan' && attempt.hasMessage && !reloading) return null
  const [title, note] = describe(attempt)
  const isImage = attempt.kind === 'image'
  // Ảnh chỉ còn trong bộ nhớ của trang đã gửi: tải lại trang thì phải chọn lại.
  const lost = isImage && !image && status === 'chua-gui'
  const canRestore = status === 'chua-gui' && text != null && (image ? image !== draftImage : text !== '' && !appended(draft, text))
  return (
    <div className="crm-zalo-send-attempt" data-status={status} data-testid="zalo-send-attempt">
      {isImage && (image ? <img src={image.url} alt="Ảnh gửi khách" /> : <em>[Hình ảnh]</em>)}
      {text && <p className="crm-message-text">{text}</p>}
      {title && <strong>{isSending(attempt) && !campaignWaiting(attempt) ? <WaitingText attempt={attempt} /> : title}</strong>}
      {note && <span>{note}</span>}
      {lost && <span>Muốn gửi lại thì chọn lại ảnh.</span>}
      <div className="crm-zalo-send-attempt__actions">
        {isSending(attempt) && attempt.canCancel && <Button variant="secondary" size="sm" disabled={busy} onClick={onCancel}>Huỷ</Button>}
        {status === 'chua-ro' && attempt.canResolve && <>
          <Button variant="secondary" size="sm" disabled={busy} onClick={onConfirm}>Khách đã nhận</Button>
          <Button variant="secondary" size="sm" disabled={busy} onClick={onResend}>Gửi lại</Button>
        </>}
        {canRestore && <Button variant="secondary" size="sm" disabled={busy} onClick={onRestore}>Đưa vào ô soạn</Button>}
      </div>
    </div>
  )
}

// Nơi dùng đặt key={draftKey(conversationId, personId)} để đổi người thì dựng lại cả khung.
export default function ZaloPersonalComposer({ conversationId, personId, onConversation, onLinked, accountName, assignedName, isMine, variables, guide, onSent, narrow }) {
  const { view, gone, stale, busy, reloading, error, send, retry, cancel, confirm, resend, clearError } =
    useZaloPersonalSend(conversationId, { onSent, personId, onConversation, onLinked })
  const key = draftKey(conversationId, personId)
  const draft = useZaloDraft(key)
  const image = useZaloDraftImage(key)
  const sentImage = useZaloSentImage(key, view?.attempt?.requestId)
  const own = useZaloUnsure(key)
  const stray = useZaloStray(key)
  const [imageError, setImageError] = useState('')
  const picker = useRef(null)
  const [resendFor, setResendFor] = useState(null)
  const attempt = view?.attempt

  useEffect(() => {
    if (attempt?.status === 'chua-gui' && attempt.text != null) restoreDraft(key, attempt)
  }, [key, attempt])

  // Người không còn trong danh sách thì ô soạn của họ khoá, chỉ còn gửi lại yêu cầu chưa rõ kết quả.
  const pending = personId ? (gone ? own : null) : stray
  const unsure = pending && <Unsure pending={pending} busy={busy} onRetry={() => void retry(personId ? key : draftKey(null, pending.personId))} />
  const alert = error && <div className="crm-zalo-reply-notice" data-tone="danger" role="alert">{error}</div>

  // Chưa biết trạng thái (đang tải, 404, lỗi): giữ hướng dẫn cũ.
  // Riêng khung người, câu "đang kiểm tra" không được đứng mãi khi lần hỏi đầu đã hỏng.
  if (!view && !gone) {
    return (
      <>
        {unsure}{alert}
        {personId && stale
          ? <div className="crm-zalo-send-status" data-tone="warning" data-testid="zalo-send-status" role="status"><span>{LOST}</span></div>
          : guide}
      </>
    )
  }

  const mode = gone
    ? { tone: 'danger', text: PERSON_GONE, locked: true, hidden: false }
    : modeText({ ...view, accountName: view.accountName || accountName })
  const locked = gone || stale || mode.locked
  // Chat chưa có hội thoại chỉ nhận tin chữ.
  const imageReady = !personId && view?.imageReady === true
  const length = cleanText(draft).length
  // Máy chủ chỉ cho một tin đang mở mỗi hội thoại.
  const open = (isSending(attempt) && !campaignWaiting(attempt)) || (attempt?.status === 'chua-ro' && attempt.canResolve)
  const canSend = !locked && !busy && !open && length <= MAX_TEXT && (image ? imageReady : length > 0)
  const pick = async (event) => {
    const file = event.target.files?.[0]
    event.target.value = '' // chọn lại đúng tệp vừa bỏ vẫn có sự kiện
    if (!file) return
    const picked = await readImage(file)
    setImageError(picked.error ?? '')
    if (picked.image) setDraftImage(key, picked.image)
  }
  const restore = () => {
    if (sentImage) setDraftImage(key, sentImage)
    if (attempt.text && !appended(draft, attempt.text)) setDraft(key, draft.trim() ? `${draft}\n${attempt.text}` : attempt.text)
  }

  return (
    <>
      {/* Luôn có mặt để trình đọc màn hình đọc khi đổi; không chứa số giây đếm lùi. */}
      <div className="crm-visually-hidden" role="status" data-testid="zalo-send-announce">
        {attempt && describe(attempt).filter(Boolean).join('. ')}
      </div>
      {attempt && (
        <Attempt
          attempt={attempt}
          draft={draft}
          draftImage={image}
          image={sentImage}
          busy={busy}
          reloading={reloading}
          onCancel={() => void cancel(attempt.id)}
          onConfirm={() => void confirm(attempt.id)}
          onResend={() => setResendFor(attempt.id)}
          onRestore={restore}
        />
      )}
      {unsure}
      {alert}
      {/* Khung người chưa có hội thoại không có hướng dẫn trả lời: chưa bật gửi thì hiện lý do với ô soạn khoá. */}
      {mode.hidden && !personId ? guide : (
        <>
          <div className="crm-zalo-send-status" data-tone={stale ? 'warning' : mode.tone} data-testid="zalo-send-status" role="status">
            <span>{stale && !gone ? LOST : mode.text}</span>
            {assignedName && !isMine && <span className="crm-zalo-send-status__owner">{assignedName} đang phụ trách</span>}
          </div>
          {image && (
            <div className="crm-zalo-send-image" data-testid="zalo-send-image">
              <img src={image.url} alt="Ảnh sắp gửi" />
              <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => setDraftImage(key, null)}>Bỏ ảnh</Button>
            </div>
          )}
          {imageError && <div className="crm-zalo-reply-notice" data-tone="danger" role="alert">{imageError}</div>}
          {image && !locked && !imageReady && <div className="crm-zalo-reply-notice" data-tone="warning">{reasonText('ban-cu-anh')}</div>}
          {personId && !locked && <div className="crm-zalo-reply-notice" data-tone="info">{PHOTO_LATER}</div>}
          <form
            className={`crm-chat-input-box${narrow ? ' crm-chat-input-box--compact' : ''}`}
            data-testid="zalo-send-form"
            onSubmit={(event) => { event.preventDefault(); if (canSend) void send(draft, image) }}
          >
            <QuickReplyInput
              placeholder={image ? 'Chữ gửi kèm ảnh (không bắt buộc)…' : 'Nhập tin nhắn…'}
              value={draft}
              onChange={(value) => { setDraft(key, value); if (error) clearError() }}
              disabled={locked || busy}
              variables={variables}
            />
            <div className={narrow ? 'crm-reply-toolbar' : 'crm-reply-toolbar crm-reply-toolbar--inline'}>
              {length >= COUNT_FROM && (
                <span className="crm-zalo-send-count" data-over={length > MAX_TEXT} data-testid="zalo-send-count">
                  {length}/{MAX_TEXT}{length > MAX_TEXT && ' · Quá dài, chưa gửi được'}
                </span>
              )}
              <input ref={picker} type="file" accept={IMAGE_TYPES.join(',')} hidden onChange={(event) => void pick(event)} data-testid="zalo-send-file" />
              <Button
                type="button"
                variant="secondary"
                size={narrow ? 'lg' : 'md'}
                disabled={locked || busy || !imageReady}
                title={personId && !locked ? PHOTO_LATER : !locked && !imageReady ? reasonText('ban-cu-anh') : 'Chọn một ảnh từ máy, tối đa 8 MB'}
                icon={<Icon name="image" size={16} />}
                onClick={() => picker.current?.click()}
                data-testid="btn-zalo-image"
              >
                {image ? 'Đổi ảnh' : 'Ảnh'}
              </Button>
              <Button type="submit" variant={narrow ? 'accent' : 'primary'} size={narrow ? 'lg' : 'md'} isLoading={busy} disabled={!canSend} icon={<Icon name="send" size={16} />} data-testid="btn-zalo-send">
                Gửi
              </Button>
            </div>
          </form>
        </>
      )}
      {resendFor && resendFor === attempt?.id && attempt.canResolve && (
        <ConfirmDialog
          title="Gửi lại tin cho khách?"
          variant="danger"
          confirmLabel="Vẫn gửi lại"
          onCancel={() => setResendFor(null)}
          onConfirm={() => { setResendFor(null); void resend(resendFor) }}
        >
          <p>Khách có thể nhận hai lần. Vẫn gửi lại?</p>
        </ConfirmDialog>
      )}
    </>
  )
}
