import React, { useCallback, useEffect, useRef, useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { useZaloExtensionStore } from '../../zaloExtension/zaloExtensionStore'
import { zaloPersonalApi } from '../api/settingsApi'
import ZaloExtensionStatus from './ZaloExtensionStatus'

const OFFLINE_AFTER_MS = 2 * 60 * 1000
const REFRESH_MS = 30 * 1000
const initialsOf = (name) => String(name || '').trim().split(/\s+/).filter(Boolean).slice(-2).map((word) => word[0]).join('').toUpperCase() || 'Z'

/**
 * Mục rút gọn cho người có quyền "Ghép Zalo cá nhân": chỉ thiết bị do chính mình ghép.
 * Không ảnh, không số điện thoại, không UID (K10): chỉ chữ cái đầu và tên tài khoản.
 */
export default function MyZaloPersonal({ active = true, onDisabled }) {
  const [data, setData] = useState(null)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [confirm, setConfirm] = useState(null)
  const [busy, setBusy] = useState(false)
  const pairedTick = useZaloExtensionStore((state) => state.pairedTick)
  const mountedRef = useRef(true)
  useEffect(() => { mountedRef.current = true; return () => { mountedRef.current = false } }, [])

  const refresh = useCallback(async () => {
    try {
      const next = await zaloPersonalApi.myDevices()
      if (!mountedRef.current) return
      setData(next)
      setError('')
    } catch (e) {
      if (!mountedRef.current) return
      if (e?.response?.status === 404 || e?.response?.status === 403) { onDisabled?.(); return }
      setError('Không tải được thiết bị của bạn.')
    }
  }, [onDisabled])

  useEffect(() => {
    if (!active) return undefined
    const first = setTimeout(() => void refresh(), 0)
    const timer = setInterval(() => { if (document.visibilityState === 'visible') void refresh() }, REFRESH_MS)
    return () => { clearTimeout(first); clearInterval(timer) }
  }, [active, refresh])

  useEffect(() => {
    if (pairedTick === 0) return undefined
    const t = setTimeout(() => { setNotice('Đã ghép xong. Tin mới của Zalo này sẽ về CRM.'); void refresh() }, 0)
    return () => clearTimeout(t)
  }, [pairedTick, refresh])

  const revoke = async () => {
    const { id } = confirm
    setConfirm(null)
    setBusy(true)
    try {
      await zaloPersonalApi.revokeDevice(id)
      await refresh()
    } catch {
      setError('Không thu hồi được thiết bị.')
    } finally {
      setBusy(false)
    }
  }

  const devices = data?.devices ?? []
  const live = devices.filter((d) => !d.revokedAt)
  const revoked = devices.filter((d) => d.revokedAt)
  const now = data?.now ?? Date.now()
  return (
    <section data-testid="settings-zalo-personal-mine">
      <header className="crm-account-settings-header">
        <div>
          <h3>Zalo cá nhân của tôi</h3>
          <p>Admin đã cho bạn quyền Ghép Zalo cá nhân. Chỉ kết nối Zalo dùng cho công việc; Admin thấy thiết bị bạn ghép và có thể ngắt.</p>
        </div>
        <Button type="button" size="sm" variant="secondary" disabled={busy} onClick={() => void refresh()}>Tải lại</Button>
      </header>
      <ZaloExtensionStatus />
      {error && <p role="alert" className="crm-account-error">{error}</p>}
      <p role="status" className="crm-zalo-personal-notice">{notice}</p>
      {data && live.length === 0 && <p>Bạn chưa ghép thiết bị nào.</p>}
      {live.length > 0 && (
        <ul className="crm-zalo-personal-devices">
          {live.map((d) => {
            const online = d.lastSeenAt && now - new Date(d.lastSeenAt).getTime() <= OFFLINE_AFTER_MS
            return (
              <li key={d.id} className="crm-account-row" data-testid={`my-zalo-device-${d.id}`}>
                <span className="crm-zalo-personal-avatar" aria-hidden="true">{initialsOf(d.accountDisplayName)}</span>
                <div className="crm-account-person">
                  <strong>{d.accountDisplayName}</strong>
                  <small>{d.name} · ghép lúc {formatVietnamDateTime(d.createdAt)}{d.lastSeenAt ? ` · tín hiệu ${formatVietnamDateTime(d.lastSeenAt)}` : ''}</small>
                </div>
                <div className="crm-account-actions">
                  {!d.accountActive ? <Badge variant="default">Admin đã ngắt tài khoản</Badge>
                    : d.lastSeenAt ? <Badge variant={online ? 'success' : 'danger'}>{online ? 'Đang kết nối' : 'Mất kết nối'}</Badge>
                    : <Badge variant="default">Chưa có tín hiệu</Badge>}
                  <Button type="button" size="sm" variant="secondary" disabled={busy} aria-label={`Thu hồi ${d.name}`}
                    onClick={() => setConfirm({ id: d.id, name: d.name })}>Thu hồi</Button>
                </div>
              </li>
            )
          })}
        </ul>
      )}
      {revoked.length > 0 && (
        <details>
          <summary>Thiết bị đã thu hồi ({revoked.length})</summary>
          <ul className="crm-zalo-personal-devices">
            {revoked.map((d) => <li key={d.id} className="crm-account-row"><div className="crm-account-person"><strong>{d.accountDisplayName}</strong><small>{d.name} · thu hồi lúc {formatVietnamDateTime(d.revokedAt)}</small></div></li>)}
          </ul>
        </details>
      )}
      {confirm && (
        <ConfirmDialog title={`Thu hồi ${confirm.name}?`} variant="danger" confirmLabel="Thu hồi"
          onCancel={() => setConfirm(null)} onConfirm={() => void revoke()}>
          <p>Thiết bị này sẽ ngừng gửi tin về CRM ngay. Muốn dùng lại phải bấm Kết nối trong tiện ích.</p>
        </ConfirmDialog>
      )}
    </section>
  )
}
