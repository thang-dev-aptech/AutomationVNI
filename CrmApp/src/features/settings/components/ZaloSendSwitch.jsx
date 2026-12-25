import React, { useId, useRef, useState } from 'react'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { pauseText } from '../../inbox/components/zaloPersonalSendText'
import { zaloPersonalApi } from '../api/settingsApi'
import { purgeFailed, purgeOpen } from './zaloPurgeStatus'

/**
 * Gửi tin từ CRM của một tài khoản Zalo: công tắc, số lượt hôm nay, mở lại khi tạm dừng (nút chỉ dành cho Admin).
 * Công tắc luôn theo `account.send` của máy chủ; `onChanged(lỗi)` tải lại danh sách và hiện lỗi ở khung cha,
 * vì tài khoản vừa bị ngắt thì khối này biến mất sau khi tải lại.
 */
export default function ZaloSendSwitch({ account, isAdmin, onChanged }) {
  const [asking, setAsking] = useState(false)
  const [busy, setBusy] = useState(false)
  // Ref chặn bấm đúp trước khi React kịp khoá nút.
  const busyRef = useRef(false)
  const offNoteId = useId()
  const { send } = account
  // Máy chủ không cho bật khi đã ngắt hoặc còn việc xoá chưa xong (kể cả xoá lỗi).
  const hidden = !send || !account.isActive || purgeOpen(account.purge) || purgeFailed(account.purge)
  // Không còn bật được thì bỏ luôn câu hỏi đang mở, để nó không tự hiện lại về sau.
  if (asking && (hidden || send.mode === 'Off' || send.enabled)) setAsking(false)
  if (hidden) return null

  const run = async (action, errorFor) => {
    if (busyRef.current) return
    busyRef.current = true
    setBusy(true)
    let message = ''
    try {
      await action()
    } catch (error) {
      message = errorFor(error?.response?.status)
    }
    try {
      await onChanged(message)
    } finally {
      busyRef.current = false
      setBusy(false)
    }
  }

  const setEnabled = (enabled) => void run(() => zaloPersonalApi.setSend(account.channelId, enabled),
    (status) => (status === 404 && enabled
      ? 'Tài khoản này đã ngắt hoặc đang xoá dữ liệu nên không bật gửi được.'
      : 'Không lưu được thay đổi gửi tin. Hãy thử lại.'))
  const resume = () => void run(() => zaloPersonalApi.resumeSend(account.channelId), () => 'Không mở lại được. Hãy thử lại.')

  return (
    <div className="crm-zalo-send">
      {isAdmin ? (
        <label>
          <input type="checkbox" role="switch" checked={send.enabled} disabled={busy || (send.mode === 'Off' && !send.enabled)}
            aria-describedby={send.mode === 'Off' ? offNoteId : undefined}
            aria-label={`Cho phép gửi từ CRM ${account.displayName}`}
            onChange={() => (send.enabled ? setEnabled(false) : setAsking(true))} />
          {' '}Cho phép gửi từ CRM
        </label>
      ) : <span>Gửi từ CRM: {send.enabled ? 'đang bật' : 'đang tắt'}</span>}
      <small>Lượt gửi hôm nay: {send.claimedToday}/{send.dailyLimit}</small>
      {send.mode === 'Off' && <small id={offNoteId}>Máy chủ chưa bật gửi tin</small>}
      {send.mode === 'TestConversations' && <small>Đang chạy thử, chỉ một số chat gửi được</small>}
      {send.pauseReason && (
        <div className="crm-zalo-send-pause">
          <span>{pauseText(send.pauseReason)}</span>
          {isAdmin && (
            <Button type="button" size="sm" variant="secondary" disabled={busy}
              aria-label={`Mở lại gửi tin ${account.displayName}`} onClick={resume}>Mở lại</Button>
          )}
        </div>
      )}
      {asking && (
        <ConfirmDialog title="Bật gửi từ CRM?" confirmLabel="Bật gửi" onCancel={() => setAsking(false)}
          onConfirm={() => { setAsking(false); setEnabled(true) }}>
          <p>Zalo có thể hạn chế hoặc khoá tài khoản gửi tin qua công cụ. Hãy báo cho chủ tài khoản trước: khách sẽ thấy tin dưới tên của họ. Bật gửi từ CRM cho {account.displayName}?</p>
        </ConfirmDialog>
      )}
    </div>
  )
}
