import React, { useEffect, useState } from 'react'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import Icon from '../../../shared/components/Icon'
import QuickReplyInput from './QuickReplyInput'
import useZaloPersonalSend, { isSending, restoreDraft, setDraft, useZaloDraft } from './useZaloPersonalSend'
import { MAX_TEXT, cleanText, modeText, reasonText } from './zaloPersonalSendText'

const COUNT_FROM = 1800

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

function describe({ status, reason, text, hasMessage }) {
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

const appended = (draft, text) => draft === text || draft.endsWith(`\n${text}`)

function Attempt({ attempt, draft, busy, reloading, onCancel, onConfirm, onResend, onRestore }) {
  const { status, text } = attempt
  // Đã có dòng tin và hội thoại đã tải lại thì dòng tin thay cho bong bóng.
  if (status === 'da-gui' && attempt.reason !== 'trai-xac-nhan' && attempt.hasMessage && !reloading) return null
  const [title, note] = describe(attempt)
  return (
    <div className="crm-zalo-send-attempt" data-status={status} data-testid="zalo-send-attempt">
      {text != null && <p className="crm-message-text">{text}</p>}
      {title && <strong>{isSending(attempt) ? <WaitingText attempt={attempt} /> : title}</strong>}
      {note && <span>{note}</span>}
      <div className="crm-zalo-send-attempt__actions">
        {isSending(attempt) && attempt.canCancel && <Button variant="secondary" size="sm" disabled={busy} onClick={onCancel}>Huỷ</Button>}
        {status === 'chua-ro' && attempt.canResolve && <>
          <Button variant="secondary" size="sm" disabled={busy} onClick={onConfirm}>Khách đã nhận</Button>
          <Button variant="secondary" size="sm" disabled={busy} onClick={onResend}>Gửi lại</Button>
        </>}
        {status === 'chua-gui' && text != null && !appended(draft, text) && <Button variant="secondary" size="sm" disabled={busy} onClick={onRestore}>Đưa vào ô soạn</Button>}
      </div>
    </div>
  )
}

export default function ZaloPersonalComposer({ conversationId, accountName, assignedName, isMine, variables, guide, onSent, narrow }) {
  const { view, stale, busy, reloading, error, send, cancel, confirm, resend, clearError } = useZaloPersonalSend(conversationId, { onSent })
  const draft = useZaloDraft(conversationId)
  const [resendFor, setResendFor] = useState(null)
  const attempt = view?.attempt

  useEffect(() => {
    if (attempt?.status === 'chua-gui' && attempt.text != null) restoreDraft(conversationId, attempt)
  }, [conversationId, attempt])

  // Chưa biết trạng thái (đang tải, 404, lỗi): giữ hướng dẫn cũ.
  if (!view) return guide

  const mode = modeText({ ...view, accountName: view.accountName || accountName })
  const locked = stale || mode.locked
  const length = cleanText(draft).length
  // Máy chủ chỉ cho một tin đang mở mỗi hội thoại.
  const open = isSending(attempt) || (attempt?.status === 'chua-ro' && attempt.canResolve)
  const canSend = !locked && !busy && !open && length > 0 && length <= MAX_TEXT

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
          busy={busy}
          reloading={reloading}
          onCancel={() => void cancel(attempt.id)}
          onConfirm={() => void confirm(attempt.id)}
          onResend={() => setResendFor(attempt.id)}
          onRestore={() => setDraft(conversationId, draft.trim() ? `${draft}\n${attempt.text}` : attempt.text)}
        />
      )}
      {error && <div className="crm-zalo-reply-notice" data-tone="danger" role="alert">{error}</div>}
      {mode.hidden ? guide : (
        <>
          <div className="crm-zalo-send-status" data-tone={stale ? 'warning' : mode.tone} data-testid="zalo-send-status" role="status">
            <span>{stale ? 'Mất kết nối với CRM, chưa gửi được' : mode.text}</span>
            {assignedName && !isMine && <span className="crm-zalo-send-status__owner">{assignedName} đang phụ trách</span>}
          </div>
          <form
            className={`crm-chat-input-box${narrow ? ' crm-chat-input-box--compact' : ''}`}
            data-testid="zalo-send-form"
            onSubmit={(event) => { event.preventDefault(); if (canSend) void send(draft) }}
          >
            <QuickReplyInput
              placeholder="Nhập tin nhắn…"
              value={draft}
              onChange={(value) => { setDraft(conversationId, value); if (error) clearError() }}
              disabled={locked || busy}
              variables={variables}
            />
            <div className={narrow ? 'crm-reply-toolbar' : 'crm-reply-toolbar crm-reply-toolbar--inline'}>
              {length >= COUNT_FROM && (
                <span className="crm-zalo-send-count" data-over={length > MAX_TEXT} data-testid="zalo-send-count">
                  {length}/{MAX_TEXT}{length > MAX_TEXT && ' · Quá dài, chưa gửi được'}
                </span>
              )}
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
