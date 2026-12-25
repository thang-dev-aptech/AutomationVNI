import React, { useCallback, useEffect, useRef, useState } from 'react'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import { useAuth } from '../../../auth/useAuth'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { useZaloExtensionStore } from '../../zaloExtension/zaloExtensionStore'
import { zaloPersonalApi } from '../api/settingsApi'
import ZaloAuditPanel from './ZaloAuditPanel'
import ZaloExtensionStatus from './ZaloExtensionStatus'
import ZaloPairersPanel from './ZaloPairersPanel'
import { PurgeDialog, PurgeStatus, WipeDialog } from './ZaloPurgeHistory'
import ZaloSendSwitch from './ZaloSendSwitch'
import { purgeEverything, purgeFailed, purgeOpen } from './zaloPurgeStatus'

const OFFLINE_AFTER_MS = 2 * 60 * 1000
const REFRESH_MS = 30 * 1000
const PAIRING_REFRESH_MS = 5 * 1000
const PURGE_REFRESH_MS = 5 * 1000
const errorText = (error, fallback) => error?.response?.data?.message || fallback
const deviceIds = (accounts) => accounts.flatMap((account) => account.devices.map((device) => device.id))

const PHONE_TEXT = {
  hidden: 'Zalo đã ẩn số',
  missing: 'Zalo chưa cung cấp số',
  unverified: 'Chưa xác minh được số',
}
const initialsOf = (name) => String(name || '').trim().split(/\s+/).filter(Boolean).slice(-2).map((word) => word[0]).join('').toUpperCase() || 'Z'
// +84912345678 → "+84 912 345 678"; che thì chỉ giữ 3 số cuối.
const groupE164 = (e164) => e164.replace(/^\+84(\d{3})(\d{3})(\d+)$/, '+84 $1 $2 $3')
const maskE164 = (e164) => `+84 ••• ••• ${e164.slice(-3)}`

/** Ảnh, số và giờ xác nhận của chính tài khoản Zalo (chỉ Admin thấy). Số đầy đủ bị che, bấm mới hiện; đổi tài khoản hay đóng mục thì che lại. */
function AccountProfile({ account }) {
  const profile = account.profile
  const avatarUrl = profile?.avatarUrl && profile.avatarUrl.startsWith('https://') ? profile.avatarUrl : null
  // Lỗi ảnh và lần bấm "Hiện số" gắn với đúng ảnh, đúng số: ảnh hay số đổi thì tự về mặc định (ảnh thử lại, số che lại).
  const [failedUrl, setFailedUrl] = useState(null)
  const [revealedKey, setRevealedKey] = useState(null)
  const avatarFailed = failedUrl === avatarUrl
  const full = profile?.phoneStatus === 'full' && profile.phoneE164
  const phoneKey = full ? `${account.channelId}|${profile.phoneE164}` : null
  const revealed = phoneKey !== null && revealedKey === phoneKey
  return (
    <div className="crm-zalo-personal-profile" data-testid={`zalo-profile-${account.channelId}`}>
      {avatarUrl && !avatarFailed
        ? <img className="crm-zalo-personal-avatar" src={avatarUrl} alt="" referrerPolicy="no-referrer" loading="lazy" onError={() => setFailedUrl(avatarUrl)} />
        : <span className="crm-zalo-personal-avatar" aria-hidden="true">{initialsOf(account.displayName)}</span>}
      <div className="crm-zalo-personal-phone">
        {!profile ? <small>Chưa nhận thông tin ảnh và số từ tiện ích</small>
          : full ? (
            <span>
              <span data-testid="zalo-profile-phone">{revealed ? groupE164(profile.phoneE164) : maskE164(profile.phoneE164)}</span>{' '}
              <Button type="button" size="sm" variant="secondary" aria-pressed={revealed} onClick={() => setRevealedKey(revealed ? null : phoneKey)}>
                {revealed ? 'Ẩn số' : 'Hiện số'}
              </Button>
            </span>
          )
          : <span data-testid="zalo-profile-phone">{PHONE_TEXT[profile.phoneStatus] || 'Chưa có thông tin số'}</span>}
        {profile?.updatedAt && <small>Xác nhận gần nhất: {formatVietnamDateTime(profile.updatedAt)}</small>}
      </div>
    </div>
  )
}

function DeviceRow({ device, now, busy, onRevoke }) {
  const online = device.lastSeenAt && now - new Date(device.lastSeenAt).getTime() <= OFFLINE_AFTER_MS
  // Ghép xong mà quá 2 phút vẫn chưa có tín hiệu nào cũng là chưa kết nối được.
  const neverConnected = !device.lastSeenAt && now - new Date(device.createdAt).getTime() > OFFLINE_AFTER_MS
  return (
    <li className="crm-account-row" data-testid={`zalo-device-${device.id}`}>
      <div className="crm-account-person">
        <strong>{device.name}</strong>
        {device.createdByName && <small data-testid="zalo-device-paired-by">Ghép bởi {device.createdByName} lúc {formatVietnamDateTime(device.createdAt)}</small>}
        {device.revokedAt ? <small>Thu hồi lúc {formatVietnamDateTime(device.revokedAt)}</small>
          : !device.lastSeenAt ? <small>{neverConnected ? `Ghép lúc ${formatVietnamDateTime(device.createdAt)}, chưa nhận tín hiệu nào` : 'Chưa có tín hiệu'}</small>
          : <small>{online ? 'Tín hiệu gần nhất' : 'Nhận lần cuối'}: {formatVietnamDateTime(device.lastSeenAt)}</small>}
      </div>
      {!device.revokedAt && (
        <div className="crm-account-actions">
          {device.createdByLocked && <Badge variant="warning">Người ghép đã bị khoá</Badge>}
          {device.lastSeenAt && <Badge variant={online ? 'success' : 'danger'}>{online ? 'Đang kết nối' : 'Mất kết nối'}</Badge>}
          {neverConnected && <Badge variant="danger">Chưa kết nối</Badge>}
          <Button type="button" size="sm" variant="secondary" disabled={busy} aria-label={`Thu hồi ${device.name}`} onClick={onRevoke}>Thu hồi</Button>
        </div>
      )}
    </li>
  )
}

/** Quản lý tài khoản Zalo cá nhân đã ghép với tiện ích Chrome. `initial` là lần tải SettingsFeature dùng để quyết định hiện tab. */
export default function ZaloPersonalSettings({ initial, active = true, onDisabled }) {
  const { isAdmin } = useAuth()
  const [snapshot, setSnapshot] = useState(initial)
  const [loadError, setLoadError] = useState(initial.error ? 'Không tải được danh sách tài khoản Zalo.' : '')
  const [actionError, setActionError] = useState('')
  const [notice, setNotice] = useState('')
  const [pairing, setPairing] = useState(null)
  const [confirm, setConfirm] = useState(null)
  const [purge, setPurge] = useState(null)
  const [wipe, setWipe] = useState(null)
  const [busy, setBusy] = useState(false)
  const purging = snapshot.accounts?.some((account) => purgeOpen(account.purge)) ?? false
  const mountedRef = useRef(true)
  const requestRef = useRef(0)
  const pairingRef = useRef(null)
  const wipingRef = useRef(new Map())
  const pairedTick = useZaloExtensionStore((state) => state.pairedTick)

  useEffect(() => {
    mountedRef.current = true
    return () => { mountedRef.current = false }
  }, [])

  const showPairing = useCallback((next) => {
    pairingRef.current = next
    setPairing(next)
  }, [])

  const refresh = useCallback(async () => {
    const request = ++requestRef.current
    const isCurrent = () => mountedRef.current && request === requestRef.current
    let next = null
    try {
      next = await zaloPersonalApi.accounts()
      if (!isCurrent()) return
      setSnapshot(next)
      setLoadError('')
      // Xoá toàn bộ xong thì tài khoản biến mất khỏi danh sách: phải nói rõ là đã xong, không để người dùng tự đoán.
      const gone = [...wipingRef.current].filter(([id]) => !next.accounts.some((account) => account.channelId === id)).map(([, name]) => `“${name}”`)
      wipingRef.current = new Map(next.accounts.filter((account) => purgeOpen(account.purge) && purgeEverything(account.purge))
        .map((account) => [account.channelId, account.displayName]))
      if (gone.length > 0) setNotice(`Đã xoá xong toàn bộ dữ liệu của ${gone.join(', ')}.`)
    } catch (error) {
      if (!isCurrent()) return
      if (error?.response?.status === 404) { onDisabled?.(); return } // máy chủ vừa tắt tính năng
      // Giờ vẫn phải chạy tiếp, nếu không thiết bị cũ sẽ hiện “Đang kết nối” mãi khi CRM mất mạng.
      setSnapshot((prev) => ({ ...prev, now: Date.now() + prev.clockOffset }))
      setLoadError('Không tải được danh sách tài khoản Zalo.')
    }
    const waiting = pairingRef.current
    if (!waiting) return
    const paired = next?.accounts.find((account) => account.devices.some((device) => !waiting.known.includes(device.id)))
    if (paired) {
      showPairing(null)
      // Nêu tên tài khoản: Admin khác có thể vừa ghép một tài khoản khác bằng mã của họ.
      setNotice(`Đã ghép nối thiết bị mới cho “${paired.displayName}”. Mọi chat có tin, trừ chat ẩn, sẽ tự về CRM.`)
    } else if (Date.now() + waiting.clockOffset >= new Date(waiting.expiresAt).getTime()) {
      showPairing(null)
      setNotice('Mã ghép nối đã hết hạn. Hãy tạo mã mới.')
    }
  }, [showPairing, onDisabled])

  // `initial` có từ lúc mở Cài đặt nên có thể đã cũ: mở mục này thì hỏi lại ngay.
  useEffect(() => {
    if (!active) return undefined
    const first = setTimeout(() => void refresh(), 0)
    return () => clearTimeout(first)
  }, [active, refresh])

  useEffect(() => {
    if (!active) return undefined
    const timer = setInterval(() => { if (document.visibilityState === 'visible') void refresh() },
      pairing ? PAIRING_REFRESH_MS : purging ? PURGE_REFRESH_MS : REFRESH_MS)
    return () => clearInterval(timer)
  }, [active, pairing, purging, refresh])

  // Tiện ích báo đã ghép xong: tải lại ngay thay vì chờ 30 giây.
  useEffect(() => {
    if (pairedTick === 0) return undefined
    const t = setTimeout(() => void refresh(), 0)
    return () => clearTimeout(t)
  }, [pairedTick, refresh])

  const run = async (action, fallback) => {
    setBusy(true)
    setActionError('')
    setNotice('')
    try {
      await action()
    } catch (error) {
      if (mountedRef.current) setActionError(errorText(error, fallback))
    } finally {
      if (mountedRef.current) setBusy(false)
    }
  }

  const createCode = () => run(async () => {
    // Danh sách thiết bị trước khi có mã: thiết bị lạ xuất hiện sau đó nghĩa là đã ghép xong.
    const before = await zaloPersonalApi.accounts()
    const code = await zaloPersonalApi.createPairingCode()
    if (!mountedRef.current) return
    requestRef.current += 1
    setSnapshot(before)
    setLoadError('')
    showPairing({ ...code, known: deviceIds(before.accounts), clockOffset: before.clockOffset })
  }, 'Không tạo được mã ghép nối.')

  const copyCode = async () => {
    try {
      await navigator.clipboard.writeText(pairing.code)
      setNotice('Đã sao chép mã ghép nối.')
    } catch {
      setNotice('Trình duyệt không cho phép sao chép. Hãy chọn và chép mã bằng tay.')
    }
  }

  const confirmPurge = () => {
    const { id, name } = purge
    setPurge(null)
    void run(async () => {
      await zaloPersonalApi.purge(id, name)
      setNotice(`Đang xoá lịch sử chat của “${name}”. Hội thoại đã ẩn khỏi CRM.`)
      await refresh()
    }, 'Không xoá được lịch sử chat.')
  }

  const openWipe = (account) => run(async () => {
    const preview = await zaloPersonalApi.purgePreview(account.channelId)
    if (mountedRef.current) setWipe({ id: account.channelId, name: account.displayName, disconnects: account.isActive, preview })
  }, 'Không đếm được dữ liệu sẽ xoá nên chưa thể xoá. Hãy thử lại.')

  const confirmWipe = () => {
    const { id, name, preview } = wipe
    setWipe(null)
    void run(async () => {
      await zaloPersonalApi.purgeEverything(id, name, preview)
      wipingRef.current.set(id, name)
      setNotice(`Đang xoá toàn bộ dữ liệu của “${name}”. Hội thoại đã ẩn khỏi CRM.`)
      await refresh()
    }, 'Không xoá được tài khoản.')
  }

  const retryPurge = (jobId) => run(async () => { await zaloPersonalApi.retryPurge(jobId); await refresh() }, 'Không thử lại được.')

  const confirmAction = () => {
    const { kind, id } = confirm
    setConfirm(null)
    void run(async () => {
      if (kind === 'device') await zaloPersonalApi.revokeDevice(id)
      else await zaloPersonalApi.disconnect(id)
      await refresh()
    }, kind === 'device' ? 'Không thu hồi được thiết bị.' : 'Không ngắt được tài khoản.')
  }

  const sendChanged = async (message) => {
    setActionError(message)
    await refresh()
  }

  const { accounts, now } = snapshot
  return (
    <section data-testid="settings-zalo-personal-pane">
      <header className="crm-account-settings-header">
        <div>
          <h3>Zalo cá nhân</h3>
          <p>Nhận tin từ tài khoản Zalo của trung tâm qua tiện ích Chrome. Mọi chat có tin sẽ tự được đưa về CRM, trừ chat ẩn trong Zalo.</p>
        </div>
        <div className="crm-account-actions">
          <Button type="button" size="sm" variant="secondary" disabled={busy} onClick={() => void refresh()}>Tải lại</Button>
        </div>
      </header>
      <ZaloExtensionStatus />
      <details className="crm-zalo-personal-legacy" data-testid="zalo-legacy-pairing">
        <summary>Cách cũ (nhập mã), cho tiện ích bản trước 1.5</summary>
        <Button type="button" size="sm" variant="secondary" disabled={busy} onClick={createCode}>Tạo mã ghép nối</Button>
      </details>

      {(actionError || loadError) && <p role="alert" className="crm-account-error">{actionError || loadError}</p>}
      <p role="status" className="crm-zalo-personal-notice">{notice}</p>

      {pairing && (
        <div className="crm-account-form-wrap" data-testid="zalo-pairing-code">
          <h4>Mã ghép nối</h4>
          <div className="crm-zalo-personal-code">
            <code>{pairing.code}</code>
            <Button type="button" size="sm" variant="secondary" onClick={copyCode}>Sao chép mã</Button>
          </div>
          <p>Mã dùng một lần, hết hạn lúc {formatVietnamDateTime(pairing.expiresAt)}.</p>
          <ol>
            <li>Mở Zalo Web bằng tài khoản công việc trên máy đã cài tiện ích.</li>
            <li>Bấm biểu tượng tiện ích, nhập địa chỉ CRM <strong>{window.location.origin}</strong> và mã ở trên.</li>
            <li>Chọn các chat cần đưa về CRM.</li>
          </ol>
        </div>
      )}

      {accounts.length === 0 && !loadError && <p>Chưa có tài khoản Zalo nào. Hãy cài tiện ích, mở Zalo Web rồi bấm Kết nối trong tiện ích.</p>}
      {accounts.map((account) => {
        const devices = account.devices.filter((device) => !device.revokedAt)
        const revoked = account.devices.filter((device) => device.revokedAt)
        return (
          <article key={account.channelId} className="crm-zalo-personal-account" aria-label={account.displayName}>
            <div className="crm-account-settings-header">
              <div>
                <h4>{account.displayName}</h4>{!account.isActive && <Badge variant="default">Đã ngắt</Badge>}
                {account.staffPairing && (
                  <span className="crm-zalo-staff-new" data-testid={`zalo-staff-new-${account.channelId}`}>
                    <Badge variant="warning">Mới, do nhân viên ghép</Badge>{' '}
                    <small>{account.staffPairing.pairedByName || 'Nhân viên'} ghép lúc {formatVietnamDateTime(account.staffPairing.pairedAt)}</small>{' '}
                    <Button type="button" size="sm" variant="secondary" disabled={busy}
                      onClick={() => void run(async () => { await zaloPersonalApi.acknowledge(account.channelId); await refresh() }, 'Không lưu được.')}>Đã xem</Button>
                  </span>
                )}
              </div>
              {!(purgeOpen(account.purge) && purgeEverything(account.purge)) && (
                <div className="crm-account-actions">
                  {account.isActive && !purgeOpen(account.purge) && (
                    <Button type="button" size="sm" variant="danger" disabled={busy} aria-label={`Ngắt tài khoản ${account.displayName}`}
                      onClick={() => setConfirm({ kind: 'account', id: account.channelId, name: account.displayName })}>Ngắt tài khoản</Button>
                  )}
                  {(account.isActive || account.conversationCount > 0 || account.messageCount > 0) && !purgeOpen(account.purge) && !purgeFailed(account.purge) && (
                    <Button type="button" size="sm" variant="danger" disabled={busy}
                      aria-label={`${account.isActive ? 'Ngắt và xoá lịch sử chat' : 'Xoá lịch sử chat'} ${account.displayName}`}
                      onClick={() => setPurge({ id: account.channelId, name: account.displayName, disconnects: account.isActive,
                        counts: { conversations: account.conversationCount ?? 0, messages: account.messageCount ?? 0 } })}>
                      {account.isActive ? 'Ngắt và xoá lịch sử chat' : 'Xoá lịch sử chat'}
                    </Button>
                  )}
                  {!(purgeFailed(account.purge) && purgeEverything(account.purge)) && (
                    <Button type="button" size="sm" variant="danger" disabled={busy}
                      aria-label={`${account.isActive ? 'Ngắt và xoá toàn bộ' : 'Xoá toàn bộ'} ${account.displayName}`}
                      onClick={() => void openWipe(account)}>
                      {account.isActive ? 'Ngắt và xoá toàn bộ' : 'Xoá toàn bộ'}
                    </Button>
                  )}
                </div>
              )}
            </div>
            <PurgeStatus purge={account.purge} busy={busy} testId={`zalo-purge-${account.channelId}`}
              onRetry={account.purge ? () => void retryPurge(account.purge.jobId) : undefined} />
            {account.isActive && active && <AccountProfile account={account} />}
            <ZaloSendSwitch account={account} isAdmin={isAdmin} onChanged={sendChanged} />
            {devices.length > 0 ? (
              <ul className="crm-zalo-personal-devices">
                {devices.map((device) => <DeviceRow key={device.id} device={device} now={now} busy={busy}
                  onRevoke={() => setConfirm({ kind: 'device', id: device.id, name: device.name })} />)}
              </ul>
            ) : <p>Không còn thiết bị nào, tin mới sẽ không về CRM.</p>}
            {revoked.length > 0 && (
              <details>
                <summary>Thiết bị đã thu hồi ({revoked.length})</summary>
                <ul className="crm-zalo-personal-devices">{revoked.map((device) => <DeviceRow key={device.id} device={device} now={now} />)}</ul>
              </details>
            )}
          </article>
        )
      })}

      <ZaloPairersPanel onChanged={() => void refresh()} />
      <ZaloAuditPanel />

      {confirm && (
        <ConfirmDialog
          title={confirm.kind === 'device' ? `Thu hồi ${confirm.name}?` : `Ngắt tài khoản ${confirm.name}?`}
          variant="danger"
          confirmLabel={confirm.kind === 'device' ? 'Thu hồi' : 'Ngắt tài khoản'}
          onCancel={() => setConfirm(null)}
          onConfirm={confirmAction}
        >
          <p>{confirm.kind === 'device'
            ? 'Thiết bị này sẽ ngừng gửi tin về CRM ngay. Muốn dùng lại phải ghép nối bằng mã mới.'
            : 'Mọi thiết bị của tài khoản sẽ ngừng gửi tin và danh sách chat đang đưa về CRM bị xoá. Tin đã nhận vẫn còn trong CRM. Muốn xoá luôn lịch sử chat, dùng nút Ngắt và xoá lịch sử chat.'}</p>
        </ConfirmDialog>
      )}
      {purge && <PurgeDialog name={purge.name} disconnects={purge.disconnects} counts={purge.counts}
        onCancel={() => setPurge(null)} onConfirm={confirmPurge} />}
      {wipe && <WipeDialog name={wipe.name} disconnects={wipe.disconnects} preview={wipe.preview}
        onCancel={() => setWipe(null)} onConfirm={confirmWipe} />}
    </section>
  )
}
