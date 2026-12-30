import React, { useState } from 'react'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { zaloPersonalApi } from '../api/settingsApi'

const ACTION_TEXT = {
  CapQuyen: 'cấp quyền Ghép Zalo cho',
  ThuHoiQuyen: 'thu hồi quyền Ghép Zalo của',
  XinToken: 'xin token ghép',
  GhepNoi: 'ghép thiết bị',
  XacNhanTaiKhoanMoi: 'xác nhận Zalo mới là Zalo công việc',
  ThuHoiThietBi: 'thu hồi thiết bị',
  NgatTaiKhoan: 'ngắt tài khoản',
  DaXemTaiKhoanMoi: 'đánh dấu đã xem tài khoản mới',
  YeuCauXoaLichSu: 'yêu cầu xoá lịch sử chat',
  XoaLichSuXong: 'đã xoá lịch sử chat',
  YeuCauXoaToanBo: 'yêu cầu xoá toàn bộ dữ liệu tài khoản',
  XoaToanBoXong: 'đã xoá toàn bộ dữ liệu tài khoản',
  BatGuiTin: 'bật gửi tin từ CRM',
  TatGuiTin: 'tắt gửi tin từ CRM',
  MoLaiGuiTin: 'mở lại gửi tin sau khi tạm dừng',
  BatDuaBanBe: 'đồng ý đưa bạn bè Zalo lên CRM',
  TatDuaBanBe: 'tắt đưa bạn bè Zalo lên CRM',
  TaoChienDich: 'tạo chiến dịch gửi tin',
  SuaChienDich: 'sửa chiến dịch gửi tin',
  BatDauChienDich: 'bắt đầu chiến dịch gửi tin',
  TamDungChienDich: 'tạm dừng chiến dịch gửi tin',
  TiepTucChienDich: 'tiếp tục chiến dịch gửi tin',
  GuiLaiChienDich: 'gửi lại tin không gửi được của chiến dịch',
  HuyChienDich: 'huỷ chiến dịch gửi tin',
  // Đã chốt "Khách đã nhận" mà sau đó máy báo chưa gọi Zalo.
  GuiTinTraiXacNhan: 'đã xác nhận khách nhận tin nhưng máy báo chưa gửi',
}

const describe = (entry) => {
  const parts = [entry.actorName || 'Người dùng', ACTION_TEXT[entry.action] || entry.action]
  if (entry.action === 'GuiTinTraiXacNhan') {
    // Đích là người gõ tin, thiết bị là máy nhận lượt: phải ghi nhãn, không thì tên máy đọc như tên người.
    const detail = [entry.targetName && `người gõ: ${entry.targetName}`, entry.deviceName && `máy: “${entry.deviceName}”`].filter(Boolean)
    if (detail.length) parts.push(`(${detail.join('; ')})`)
  } else {
    if (entry.targetName) parts.push(entry.targetName)
    if (entry.deviceName) parts.push(`“${entry.deviceName}”`)
  }
  if (entry.accountDisplayName) parts.push(`(Zalo “${entry.accountDisplayName}”)`)
  if (entry.newChannel) parts.push('· tài khoản mới')
  if (['XoaLichSuXong', 'XoaToanBoXong'].includes(entry.action) && entry.purgeConversations != null)
    parts.push(`· ${entry.purgeConversations} hội thoại, ${entry.purgeMessages ?? 0} tin`)
  return parts.join(' ')
}

/** Nhật ký ai ghép, ai cấp quyền, ai thu hồi. Chỉ tải khi Admin mở khối này. */
export default function ZaloAuditPanel() {
  const [entries, setEntries] = useState(null)
  const [error, setError] = useState('')
  const load = async () => {
    try {
      setEntries(await zaloPersonalApi.audit(100))
      setError('')
    } catch {
      setError('Không tải được nhật ký.')
    }
  }
  return (
    <details className="crm-zalo-personal-block" data-testid="zalo-audit"
      onToggle={(e) => { if (e.currentTarget.open) void load() }}>
      <summary>Nhật ký ghép Zalo</summary>
      {error && <p role="alert" className="crm-account-error">{error}</p>}
      {entries && entries.length === 0 && <p>Chưa có gì.</p>}
      {entries && entries.length > 0 && (
        <ul className="crm-zalo-audit">
          {entries.map((entry, index) => (
            <li key={`${entry.at}-${index}`}><time>{formatVietnamDateTime(entry.at)}</time> {describe(entry)}</li>
          ))}
        </ul>
      )}
    </details>
  )
}
