import React, { useEffect, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from '../../../auth/useAuth'
import Badge from '../../../shared/components/Badge'
import Button from '../../../shared/components/Button'
import Card from '../../../shared/components/Card'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import campaignApi from '../api/campaignApi'
import {
  CANCEL_CONFIRM, OPEN_UNKNOWN, STARTED_ELSEWHERE, campaignStatus, countsByStatus, errorText, itemName, itemStatus, itemStatusText,
  refusalOf, situationText, statusLabel, statusVariant,
} from '../campaignText'
import CampaignImage from './CampaignImage'
import CampaignPreview from './CampaignPreview'
import Pager from './Pager'

const REFRESH_MS = 5000
const FILTERS = [
  { value: null, label: 'Tất cả' },
  { value: 'Sent', label: 'Đã gửi' },
  { value: 'Waiting', label: 'Đang chờ' },
  { value: 'Failed', label: 'Không gửi được' },
  { value: 'Unknown', label: 'Chưa rõ' },
]
// Những lời từ chối mà chỉ sửa chiến dịch mới gỡ được.
const NEEDS_EDIT = ['het-han', 'mat-anh', 'qua-dai']

/** Chi tiết và một trang mục; hỏi lại đều đặn khi trang đang hiện và chiến dịch chưa xong. */
function useLiveCampaign(id, filter, query, page, reloadKey) {
  const [state, setState] = useState({ detail: null, items: null, error: '' })

  useEffect(() => {
    let live = true
    let sent = 0
    let applied = 0
    let timer = null
    const load = async () => {
      const turn = ++sent
      try {
        const [detail, result] = await Promise.all([campaignApi.get(id), campaignApi.items(id, { filter, q: query, page })])
        if (!live || turn < applied) return // phản hồi cũ tới sau không đè phản hồi mới
        applied = turn
        const rows = result?.items ?? result?.rows ?? []
        setState({ detail, items: { rows, total: result?.total ?? rows.length, pageSize: result?.pageSize ?? 50 }, error: '' })
        if (['Done', 'Cancelled'].includes(campaignStatus(detail.status))) clearInterval(timer)
      } catch (failure) {
        if (!live || turn < applied) return
        applied = turn
        // Giữ số cũ, chỉ báo.
        setState((old) => ({ ...old, error: errorText(failure) }))
      }
    }
    const tick = () => { if (!document.hidden) void load() }
    timer = setInterval(tick, REFRESH_MS)
    document.addEventListener('visibilitychange', tick)
    void load()
    return () => {
      live = false
      clearInterval(timer)
      document.removeEventListener('visibilitychange', tick)
    }
  }, [id, filter, query, page, reloadKey])

  return state
}

export default function CampaignDetail({ id }) {
  const navigate = useNavigate()
  const { user, canManage } = useAuth()
  const [filter, setFilter] = useState(null)
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [page, setPage] = useState(1)
  const [reloadKey, setReloadKey] = useState(0)
  const [busy, setBusy] = useState(false)
  const { state: routeState } = useLocation()
  const [notice, setNotice] = useState(() => routeState?.notice ?? '')
  const [confirm, setConfirm] = useState(null) // 'cancel' | 'resume' | 'retry'
  const { detail, items, error } = useLiveCampaign(id, filter, query, page, reloadKey)

  if (!detail) {
    return error
      ? <p className="crm-campaign-alert" role="alert">{error} <Link to="/campaigns">Về danh sách</Link></p>
      : <p role="status">Đang tải…</p>
  }

  const status = campaignStatus(detail.status)
  const counts = countsByStatus(detail.counts)
  const unconfirmed = status === 'Paused' && detail.pauseReason === 'cho-xac-nhan'
  const needsPreview = canManage && (status === 'Draft' || unconfirmed)
  const scheduled = status === 'Active' && detail.situation?.code === 'da-hen'
  const editable = status === 'Draft' || status === 'Paused' || scheduled || (status === 'Done' && detail.retryable > 0)
  const retryable = detail.retryable > 0 && (status === 'Active' || status === 'Done' || (status === 'Paused' && !unconfirmed))
  const skippable = canManage && (status === 'Active' || status === 'Paused')
  const otherSigner = !!detail.signsWithCreator && detail.creatorUserId !== user?.id

  const run = async (action, { retrying = false, leave = false } = {}) => {
    setBusy(true)
    setNotice('')
    try {
      await action()
      if (leave) {
        navigate('/campaigns')
        return
      }
    } catch (failure) {
      const refusal = refusalOf(failure)
      if (retrying && NEEDS_EDIT.includes(refusal?.reason)) {
        navigate(`/campaigns/${id}/edit`, { state: { reason: errorText(failure) } })
        return
      }
      setNotice(errorText(failure))
    }
    // Dù được hay bị từ chối đều tải lại; không tự bấm lại hộ.
    setReloadKey((key) => key + 1)
    setBusy(false)
  }
  const resume = () => run(() => campaignApi.resume(id, detail.version))
  const retry = () => run(() => campaignApi.retry(id, detail.version), { retrying: true })
  const cancel = () => run(() => campaignApi.cancel(id), { leave: status === 'Draft' })
  const askSigner = (kind, action) => (otherSigner ? setConfirm(kind) : void action())
  const choose = (value) => { setFilter(value); setPage(1) }

  return (
    <>
      <p><Link to="/campaigns">← Danh sách chiến dịch</Link></p>
      <div className="crm-campaign-head">
        <div className="crm-campaign-inline">
          <h2>{detail.name}</h2>
          <Badge variant={statusVariant(detail.status)}>{statusLabel(detail)}</Badge>
        </div>
        {canManage && (
          <div className="crm-campaign-inline">
            {status === 'Active' && (
              <Button variant="secondary" disabled={busy} onClick={() => void run(() => campaignApi.pause(id))}>Tạm dừng</Button>
            )}
            {status === 'Paused' && !unconfirmed && (
              <Button disabled={busy} onClick={() => askSigner('resume', resume)}>Tiếp tục</Button>
            )}
            {editable && <Button variant="secondary" disabled={busy} onClick={() => navigate(`/campaigns/${id}/edit`)}>Sửa</Button>}
            {retryable && (
              <Button variant="secondary" disabled={busy} onClick={() => askSigner('retry', retry)}>
                Gửi lại {detail.retryable} tin không gửi được
              </Button>
            )}
            {['Draft', 'Active', 'Paused'].includes(status) && (
              <Button variant="danger" disabled={busy} onClick={() => setConfirm('cancel')}>Huỷ</Button>
            )}
          </div>
        )}
      </div>

      <p data-testid="campaign-situation" role="status">{situationText(detail)}</p>
      {notice && <p className="crm-campaign-alert" role="alert">{notice}</p>}
      {error && <p className="crm-campaign-note" role="alert">{error}. Đang hiện số cũ.</p>}
      <p className="crm-campaign-hint">
        Tài khoản {detail.accountName}
        {(detail.senderName || detail.creatorName) && ` · Người phụ trách ${detail.senderName || detail.creatorName}`}
      </p>

      {needsPreview ? (
        <CampaignPreview campaignId={id} onStarted={() => setReloadKey((key) => key + 1)}
          onElsewhere={() => { setNotice(STARTED_ELSEWHERE); setReloadKey((key) => key + 1) }} />
      ) : (
        <>
          <p data-testid="campaign-counts">
            Đã gửi {counts.Sent} · Đang chờ {counts.Waiting + counts.Sending} · Không gửi được {counts.Failed} · Chưa rõ {counts.Unknown}
          </p>
          {detail.dayLimit != null && (
            <p className="crm-campaign-hint">Hôm nay tài khoản này đã dùng {detail.usedToday}/{detail.dayLimit} tin chiến dịch</p>
          )}
          {detail.hasImage && detail.imageKept !== false && <CampaignImage id={id} version={detail.version} />}

          <Card>
            <div className="crm-campaign-preview">
              <div className="crm-campaign-inline" role="group" aria-label="Lọc">
                {FILTERS.map(({ value, label }) => (
                  <Button key={label} size="sm" variant={filter === value ? 'primary' : 'secondary'}
                    aria-pressed={filter === value} onClick={() => choose(value)}>{label}</Button>
                ))}
              </div>
              <form className="crm-campaign-search" onSubmit={(event) => { event.preventDefault(); setQuery(search.trim()); setPage(1) }}>
                <input type="search" aria-label="Tìm người nhận theo tên" placeholder="Tìm người nhận theo tên"
                  value={search} onChange={(event) => setSearch(event.target.value)} />
                <Button type="submit" variant="secondary" size="sm">Tìm</Button>
              </form>
              {items.rows.length === 0 && <p>Không có dòng nào.</p>}
              <ul className="crm-campaign-rows crm-campaign-items">
                {items.rows.map((row) => (
                  <li key={row.id} data-testid={`campaign-item-${row.id}`}>
                    <strong>{itemName(row)}</strong>
                    <span>{itemStatusText(row)}</span>
                    <span className="crm-campaign-inline">
                      {skippable && itemStatus(row.status) === 'Waiting' && (
                        <Button variant="ghost" size="sm" disabled={busy} aria-label={`Bỏ ${itemName(row)}`}
                          onClick={() => void run(() => campaignApi.skipItem(id, row.id))}>Bỏ</Button>
                      )}
                      {row.conversationId && (
                        <Link to={`/inbox?kind=message&id=${encodeURIComponent(row.conversationId)}`}>Mở hội thoại</Link>
                      )}
                    </span>
                    {itemStatus(row.status) === 'Unknown' && !row.resending && row.conversationId && (
                      <p className="crm-campaign-text">{OPEN_UNKNOWN}</p>
                    )}
                  </li>
                ))}
              </ul>
              <Pager label="Trang người nhận" page={page} total={items.total} pageSize={items.pageSize} onPage={setPage} />
            </div>
          </Card>
        </>
      )}

      {confirm === 'cancel' && (
        <ConfirmDialog title="Huỷ chiến dịch?" variant="danger" confirmLabel="Huỷ chiến dịch" cancelLabel="Không"
          onCancel={() => setConfirm(null)} onConfirm={() => { setConfirm(null); void cancel() }}>
          <p>{CANCEL_CONFIRM}</p>
        </ConfirmDialog>
      )}
      {(confirm === 'resume' || confirm === 'retry') && (
        <ConfirmDialog title={confirm === 'resume' ? 'Tiếp tục chiến dịch?' : 'Gửi lại tin?'} confirmLabel="Vẫn gửi"
          onCancel={() => setConfirm(null)}
          onConfirm={() => { const action = confirm === 'resume' ? resume : retry; setConfirm(null); void action() }}>
          <p>Tin vẫn ký tên {detail.creatorName}.</p>
        </ConfirmDialog>
      )}
    </>
  )
}
