import React, { useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { purgeEverything, purgeOpen } from './zaloPurgeStatus'

/** Dòng trạng thái: đang xoá (kèm số đã xoá), xong (lúc nào, ai), lỗi (nút Thử lại). */
export function PurgeStatus({ purge, busy, onRetry, testId }) {
  if (!purge) return null
  const everything = purgeEverything(purge)
  if (purgeOpen(purge)) {
    const done = purge.conversationsDeleted + purge.messagesDeleted + (purge.customersDeleted ?? 0) > 0
      ? ` Đã xoá ${purge.conversationsDeleted} hội thoại, ${purge.messagesDeleted} tin${everything ? `, ${purge.customersDeleted ?? 0} khách` : ''}.` : ''
    return <p className="crm-zalo-purge-status" data-testid={testId}><Badge variant="warning">{everything ? 'Đang xoá toàn bộ…' : 'Đang xoá lịch sử…'}</Badge>{done && <small>{done}</small>}</p>
  }
  if (purge.status === 'xong') {
    return (
      <p className="crm-zalo-purge-status" data-testid={testId}>
        <small>{everything ? 'Đã xoá toàn bộ dữ liệu cũ' : 'Đã xoá lịch sử chat'} lúc {formatVietnamDateTime(purge.completedAt)}{purge.requestedByName ? ` bởi ${purge.requestedByName}` : ''}.</small>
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

/**
 * "Ngắt và xoá toàn bộ", chỉ Admin. `preview` là số vừa hỏi máy chủ; máy chủ từ chối nếu số đã đổi lúc xác nhận.
 */
export function WipeDialog({ name, disconnects, preview, onCancel, onConfirm }) {
  const [step, setStep] = useState(1)
  const title = disconnects ? `Ngắt và xoá toàn bộ ${name}?` : `Xoá toàn bộ ${name}?`
  if (step === 1) {
    return (
      <ConfirmDialog key="wipe-1" title={title} variant="danger" confirmLabel="Tiếp tục" onCancel={onCancel} onConfirm={() => setStep(2)}>
        {disconnects && <p>Mọi thiết bị của tài khoản sẽ ngừng gửi tin.</p>}
        <p>Sẽ xoá khỏi CRM và không lấy lại được:</p>
        <ul data-testid="zalo-wipe-counts">
          <li>{preview.conversations} hội thoại, {preview.messages} tin nhắn</li>
          <li>{preview.customers} hồ sơ khách chỉ có ở tài khoản này, kèm ghi chú và lịch nhắc</li>
          <li>{preview.opportunities} cơ hội bán hàng của các khách đó</li>
          <li>Danh sách kết bạn và chat đã chọn của tài khoản này</li>
        </ul>
        <p>Số hồ sơ khách tính cả hồ sơ đã gộp và hồ sơ đã xoá trước đây. Giữ lại {preview.keptCustomers} hồ sơ vì khách còn ở kênh khác, do người nhập, hoặc chưa chắc chỉ thuộc tài khoản này.</p>
        <p>CRM vẫn giữ mã tài khoản, nhật ký thao tác và sổ lời gọi Zalo để giới hạn an toàn không bị tính lại từ đầu. Tin trong Zalo không bị đụng tới. Kết nối lại thì được coi như tài khoản mới và nhận lại tin cũ.</p>
      </ConfirmDialog>
    )
  }
  return (
    <ConfirmDialog key="wipe-2" title={title} variant="danger" confirmLabel="Xoá vĩnh viễn" requireText={name} onCancel={onCancel} onConfirm={onConfirm}>
      <p>Bước cuối. Sau khi bấm Xoá vĩnh viễn, {preview.customers} hồ sơ khách, {preview.opportunities} cơ hội và toàn bộ lịch sử chat của tài khoản này không lấy lại được.</p>
    </ConfirmDialog>
  )
}
