import React, { useCallback, useEffect, useRef, useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { useZaloExtensionStore } from '../../zaloExtension/zaloExtensionStore'
import { zaloPersonalApi } from '../api/settingsApi'
import ZaloExtensionStatus from './ZaloExtensionStatus'
import { PurgeDialog, PurgeStatus } from './ZaloPurgeHistory'
import { purgeEverything, purgeOpen } from './zaloPurgeStatus'

const OFFLINE_AFTER_MS = 2 * 60 * 1000
const REFRESH_MS = 30 * 1000
const PURGE_REFRESH_MS = 5 * 1000
/** Gom máy theo tài khoản Zalo (channelId), giữ thứ tự xuất hiện. */
const accountsOf = (devices) => {
  const map = new Map()
  for (const d of devices) {
    const key = d.channelId || d.accountDisplayName
    if (!map.has(key)) map.set(key, { channelId: d.channelId, name: d.accountDisplayName, active: d.accountActive, canPurge: d.canPurge, purge: d.purge, live: [] })
    if (!d.revokedAt) map.get(key).live.push(d)
  }
  return [...map.values()]
}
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
  const [purge, setPurge] = useState(null)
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

  const purging = data?.devices.some((d) => purgeOpen(d.purge)) ?? false
  useEffect(() => {
    if (!active) return undefined
    const first = setTimeout(() => void refresh(), 0)
    return () => clearTimeout(first)
  }, [active, refresh])
  useEffect(() => {
    if (!active) return undefined
    const timer = setInterval(() => { if (document.visibilityState === 'visible') void refresh() }, purging ? PURGE_REFRESH_MS : REFRESH_MS)
    return () => clearInterval(timer)
  }, [active, purging, refresh])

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

  const act = async (action, fallback) => {
    setBusy(true)
    setError('')
    setNotice('')
    try {
      await action()
      await refresh()
    } catch (e) {
      if (mountedRef.current) setError(e?.response?.data?.message || fallback)
    } finally {
      if (mountedRef.current) setBusy(false)
    }
  }
  const confirmPurge = () => {
    const { channelId, name } = purge
    setPurge(null)
    void act(async () => {
      await zaloPersonalApi.purge(channelId, name)
      setNotice(`Đang xoá lịch sử chat của “${name}”. Hội thoại đã ẩn khỏi CRM.`)
    }, 'Không xoá được lịch sử chat.')
  }

  const devices = data?.devices ?? []
  const accounts = accountsOf(devices)
  const revoked = devices.filter((d) => d.revokedAt)
  const now = data?.now ?? 0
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
      {data && devices.length === 0 && <p>Bạn chưa ghép thiết bị nào.</p>}
      {accounts.map((account) => (
        <article key={account.channelId || account.name} className="crm-zalo-personal-account" aria-label={account.name}
          data-testid={`my-zalo-account-${account.channelId}`}>
          <div className="crm-account-settings-header">
            <div><h4>{account.name}</h4></div>
            {account.canPurge && !purgeOpen(account.purge) && account.purge?.status !== 'loi' && (account.active || account.purge?.status !== 'xong') && (
              <Button type="button" size="sm" variant="danger" disabled={busy}
                aria-label={`${account.active ? 'Ngắt và xoá lịch sử chat' : 'Xoá lịch sử chat'} ${account.name}`}
                onClick={() => setPurge({ channelId: account.channelId, name: account.name, disconnects: account.active })}>
                {account.active ? 'Ngắt và xoá lịch sử chat' : 'Xoá lịch sử chat'}
              </Button>
            )}
          </div>
          {account.canPurge === false && <small data-testid="my-zalo-purge-ask-admin">Có máy do người khác ghép. Nhờ Admin xoá lịch sử.</small>}
          <PurgeStatus purge={account.purge} busy={busy} testId={`my-zalo-purge-${account.channelId}`}
            onRetry={account.canPurge && account.purge && !purgeEverything(account.purge) ? () => void act(() => zaloPersonalApi.retryPurge(account.purge.jobId), 'Không thử lại được.') : undefined} />
          {account.live.length > 0 && (
            <ul className="crm-zalo-personal-devices">
              {account.live.map((d) => {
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
        </article>
      ))}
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
      {purge && <PurgeDialog name={purge.name} disconnects={purge.disconnects} othersWarning
        onCancel={() => setPurge(null)} onConfirm={confirmPurge} />}
    </section>
  )
}
