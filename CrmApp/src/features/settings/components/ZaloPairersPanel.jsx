import React, { useCallback, useEffect, useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { zaloPersonalApi } from '../api/settingsApi'

const ROLE_TEXT = { ContentManager: 'Quản lý nội dung', Reviewer: 'Chăm sóc khách' }
const nameOf = (person) => person.fullName || person.email || 'Người dùng'
const errorText = (error, fallback) => error?.response?.data?.message || fallback

/** Admin cấp và thu hồi quyền "Ghép Zalo cá nhân" (chỉ ContentManager và Reviewer đang hoạt động). */
export default function ZaloPairersPanel({ onChanged }) {
  const [view, setView] = useState(null)
  const [selected, setSelected] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState(null)

  const load = useCallback(async () => {
    try {
      setView(await zaloPersonalApi.pairers())
      setError('')
    } catch (e) {
      setError(errorText(e, 'Không tải được danh sách người được ghép Zalo.'))
    }
  }, [])

  useEffect(() => {
    const first = setTimeout(() => void load(), 0)
    return () => clearTimeout(first)
  }, [load])

  const run = async (action, fallback) => {
    setBusy(true)
    setError('')
    try {
      await action()
      await load()
      onChanged?.()
    } catch (e) {
      setError(errorText(e, fallback))
    } finally {
      setBusy(false)
    }
  }

  const grant = () => {
    if (!selected) return
    void run(async () => { await zaloPersonalApi.grantPairer(selected); setSelected('') }, 'Không cấp được quyền.')
  }

  const revoke = () => {
    const { userId, revokeDevices } = confirm
    setConfirm(null)
    void run(() => zaloPersonalApi.revokePairer(userId, revokeDevices), 'Không thu hồi được quyền.')
  }

  const pairers = view?.pairers ?? []
  const candidates = view?.candidates ?? []
  return (
    <section className="crm-zalo-personal-block" data-testid="zalo-pairers">
      <h4>Người được ghép Zalo</h4>
      <p>Người có quyền này tự kết nối Zalo của mình bằng tiện ích, không cần mã. Họ chỉ thấy thiết bị do chính mình ghép, không thấy ảnh hay số điện thoại.</p>
      {error && <p role="alert" className="crm-account-error">{error}</p>}
      <div className="crm-zalo-pairer-grant">
        <label>
          <span className="crm-visually-hidden">Người dùng</span>
          <select aria-label="Chọn người được cấp quyền" value={selected} disabled={busy || candidates.length === 0}
            onChange={(e) => setSelected(e.target.value)}>
            <option value="">{candidates.length ? 'Chọn người dùng…' : 'Không còn ai để cấp'}</option>
            {candidates.map((c) => <option key={c.userId} value={c.userId}>{nameOf(c)} ({ROLE_TEXT[c.role] || c.role})</option>)}
          </select>
        </label>
        <Button type="button" size="sm" variant="primary" disabled={busy || !selected} onClick={grant}>Cấp quyền</Button>
      </div>
      {view && pairers.length === 0 && <p>Chưa cấp quyền cho ai. Admin luôn ghép được.</p>}
      {pairers.length > 0 && (
        <ul className="crm-zalo-personal-devices">
          {pairers.map((p) => (
            <li key={p.userId} className="crm-account-row" data-testid={`zalo-pairer-${p.userId}`}>
              <div className="crm-account-person">
                <strong>{nameOf(p)}</strong>
                <small>{ROLE_TEXT[p.role] || p.role || 'Không còn vai trò được cấp'} · cấp lúc {formatVietnamDateTime(p.grantedAt)} · {p.activeDevices} thiết bị đang chạy</small>
              </div>
              <div className="crm-account-actions">
                {!p.userActive && <Badge variant="danger">Tài khoản đã khoá</Badge>}
                <Button type="button" size="sm" variant="secondary" disabled={busy} aria-label={`Thu hồi quyền của ${nameOf(p)}`}
                  onClick={() => setConfirm({ userId: p.userId, name: nameOf(p), devices: p.activeDevices, revokeDevices: true })}>Thu hồi quyền</Button>
              </div>
            </li>
          ))}
        </ul>
      )}
      {confirm && (
        <ConfirmDialog title={`Thu hồi quyền của ${confirm.name}?`} variant="danger" confirmLabel="Thu hồi quyền"
          onCancel={() => setConfirm(null)} onConfirm={revoke}>
          <p>Người này sẽ không ghép thêm được Zalo nào. Token đã xin mà chưa dùng cũng bị từ chối.</p>
          {confirm.devices > 0 && (
            <label className="crm-zalo-checkbox">
              <input type="checkbox" checked={confirm.revokeDevices}
                onChange={(e) => setConfirm({ ...confirm, revokeDevices: e.target.checked })} />
              {' '}Thu hồi luôn {confirm.devices} thiết bị người này đã ghép
            </label>
          )}
        </ConfirmDialog>
      )}
    </section>
  )
}
