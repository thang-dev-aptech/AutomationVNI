import React, { useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { purgeOpen } from './zaloPurgeStatus'


/** Dòng trạng thái: đang xoá (kèm số đã xoá), xong (lúc nào, ai), lỗi (nút Thử lại). */
export function PurgeStatus({ purge, busy, onRetry, testId }) {
  if (!purge) return null
  if (purgeOpen(purge)) {
    const done = purge.conversationsDeleted + purge.messagesDeleted > 0
      ? ` Đã xoá ${purge.conversationsDeleted} hội thoại, ${purge.messagesDeleted} tin.` : ''
    return <p className="crm-zalo-purge-status" data-testid={testId}><Badge variant="warning">Đang xoá lịch sử…</Badge>{done && <small>{done}</small>}</p>
  }
  if (purge.status === 'xong') {
    return (
      <p className="crm-zalo-purge-status" data-testid={testId}>
        <small>Đã xoá lịch sử chat lúc {formatVietnamDateTime(purge.completedAt)}{purge.requestedByName ? ` bởi ${purge.requestedByName}` : ''}.</small>
      </p>
    )
  }
  return (
    <p className="crm-zalo-purge-status" data-testid={testId}>
      <Badge variant="danger">Xoá chưa xong</Badge>{' '}
      {onRetry && <Button type="button" size="sm" variant="secondary" disabled={busy} onClick={onRetry}>Thử lại</Button>}
    </p>
  )
}

/**
 * Hai bước: cảnh báo rồi gõ đúng tên tài khoản. `counts` chỉ Admin có; người ghép thấy câu chung.
 * `othersWarning`: người ghép được nhắc hội thoại đang giao cho người khác cũng biến mất.
 */
export function PurgeDialog({ name, disconnects, counts, othersWarning, onCancel, onConfirm }) {
  const [step, setStep] = useState(1)
  const title = disconnects ? `Ngắt và xoá lịch sử chat của ${name}?` : `Xoá lịch sử chat của ${name}?`
  if (step === 1) {
    return (
      <ConfirmDialog key="purge-1" title={title} variant="danger" confirmLabel="Tiếp tục" onCancel={onCancel} onConfirm={() => setStep(2)}>
        {disconnects && <p>Mọi thiết bị của tài khoản sẽ ngừng gửi tin.</p>}
        <p>Toàn bộ hội thoại, tin nhắn, ghi chú nội bộ, nhãn và lịch sử thao tác trên các hội thoại của tài khoản này sẽ bị xoá khỏi CRM và không lấy lại được. Tin trong Zalo không bị đụng tới. Hồ sơ khách và cơ hội bán hàng vẫn giữ.</p>
        {counts
          ? <p data-testid="zalo-purge-counts">Sắp xoá {counts.conversations} hội thoại, {counts.messages} tin.</p>
          : <p>Sẽ xoá toàn bộ lịch sử chat của tài khoản này.</p>}
        {othersWarning && <p>Hội thoại của tài khoản này sẽ biến mất khỏi CRM với mọi người, kể cả hội thoại đang giao cho người khác.</p>}
      </ConfirmDialog>
    )
  }
  return (
    <ConfirmDialog key="purge-2" title={title} variant="danger" confirmLabel="Xoá vĩnh viễn" requireText={name} onCancel={onCancel} onConfirm={onConfirm}>
      <p>Bước cuối. Sau khi bấm Xoá vĩnh viễn, lịch sử chat của tài khoản này không lấy lại được.</p>
    </ConfirmDialog>
  )
}
