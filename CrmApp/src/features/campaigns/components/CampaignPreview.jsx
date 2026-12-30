import React, { useCallback, useEffect, useRef, useState } from 'react'
import Button from '../../../shared/components/Button'
import Card from '../../../shared/components/Card'
import campaignApi from '../api/campaignApi'
import {
  AGREE, WARNING, countsByStatus, errorText, isFuture, itemName, itemReasonText, refusalOf, refusalText, summaryText,
} from '../campaignText'
import useItems from '../useItems'
import CampaignImage from './CampaignImage'
import Pager from './Pager'

/** Xem đúng bản nháp máy chủ đang giữ rồi mới được bấm "Bắt đầu". */
export default function CampaignPreview({ campaignId, onStarted, onBack, onLoaded }) {
  const [detail, setDetail] = useState(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [query, setQuery] = useState('')
  const [applied, setApplied] = useState('')
  const [page, setPage] = useState(1)
  const [excludedPage, setExcludedPage] = useState(1)
  // Bỏ chọn giữ nguyên khi đổi trang, tìm hay tải lại: chỉ có thể gửi ít đi, không tự gửi thêm cho người đã bỏ.
  const [skipped, setSkipped] = useState(() => new Set())
  const [agreed, setAgreed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const loaded = useRef(onLoaded)
  useEffect(() => { loaded.current = onLoaded })

  const recipients = useItems(campaignId, 'Waiting', applied, page, reloadKey)
  const excluded = useItems(campaignId, 'Excluded', '', excludedPage, reloadKey)

  useEffect(() => {
    let live = true
    campaignApi.get(campaignId)
      .then((value) => {
        if (!live) return
        setDetail(value)
        loaded.current?.(value)
      })
      .catch((failure) => { if (live) setError(errorText(failure)) })
    return () => { live = false }
  }, [campaignId, reloadKey])

  const search = useCallback(() => { setApplied(query.trim()); setPage(1) }, [query])

  const start = async () => {
    setBusy(true)
    setError('')
    try {
      await campaignApi.start(campaignId, detail.version, [...skipped])
      onStarted?.()
    } catch (failure) {
      const refusal = refusalOf(failure)
      if (refusal?.reason === 'can-xem-lai' || refusal?.reason === 'da-doi') {
        setAgreed(false)
        setDetail(null)
        setPage(1)
        setExcludedPage(1)
        setReloadKey((key) => key + 1)
      }
      setError(refusal ? refusalText(refusal.reason, refusal.details) : errorText(failure))
    } finally {
      setBusy(false)
    }
  }

  const waiting = detail ? countsByStatus(detail.counts).Waiting : 0
  const selected = Math.max(0, waiting - skipped.size)
  const groupsOnly = !!recipients.rows?.length && recipients.rows.every((row) => row.isGroup)
  const scheduled = isFuture(detail?.startAt)
  const reachable = detail?.estimate?.reachable

  return (
    <Card title="Xem trước">
      {error && <p className="crm-campaign-alert" role="alert">{error}</p>}
      {!detail && <p role="status">Đang tải…</p>}
      {detail && (
        <div className="crm-campaign-preview">
          <p className="crm-campaign-summary" data-testid="campaign-summary">
            {summaryText(selected, groupsOnly, detail.estimate, scheduled)}
          </p>
          {detail.stopAfter && reachable != null && reachable < selected && (
            <p className="crm-campaign-note">Chỉ kịp khoảng {reachable} người</p>
          )}
          {detail.hasImage && detail.imageKept !== false && <CampaignImage id={campaignId} version={detail.version} />}

          <div className="crm-campaign-search">
            <input type="search" aria-label="Tìm người nhận theo tên" placeholder="Tìm người nhận theo tên" value={query}
              onChange={(event) => setQuery(event.target.value)}
              onKeyDown={(event) => { if (event.key === 'Enter') { event.preventDefault(); search() } }} />
            <Button type="button" variant="secondary" size="sm" onClick={search}>Tìm</Button>
            {skipped.size > 0 && (
              <Button type="button" variant="ghost" size="sm" onClick={() => setSkipped(new Set())}>
                Chọn lại {skipped.size} người đã bỏ
              </Button>
            )}
          </div>
          {recipients.error && <p className="crm-campaign-alert" role="alert">{recipients.error}</p>}
          <ul className="crm-campaign-rows">
            {recipients.rows?.map((row) => (
              <li key={row.id}>
                <label>
                  <input type="checkbox" checked={!skipped.has(row.id)}
                    onChange={() => setSkipped((old) => {
                      const next = new Set(old)
                      if (!next.delete(row.id)) next.add(row.id)
                      return next
                    })} />
                  <strong>{itemName(row)}</strong>
                </label>
                <p className="crm-campaign-text">{row.text || '(chỉ gửi ảnh)'}</p>
              </li>
            ))}
          </ul>
          <Pager label="Trang người nhận" page={page} total={recipients.total} pageSize={recipients.pageSize} onPage={setPage} />

          {excluded.rows?.length > 0 && (
            <section aria-label="Bị bỏ ra">
              <h3>Bị bỏ ra ({excluded.total})</h3>
              <ul className="crm-campaign-rows">
                {excluded.rows.map((row) => (
                  <li key={row.id}>
                    <strong>{itemName(row)}</strong>
                    <span>{itemReasonText(row.reason)}</span>
                  </li>
                ))}
              </ul>
              <Pager label="Trang bị bỏ ra" page={excludedPage} total={excluded.total} pageSize={excluded.pageSize} onPage={setExcludedPage} />
            </section>
          )}

          <p className="crm-campaign-note">{WARNING}</p>
          <label className="crm-campaign-agree">
            <input type="checkbox" checked={agreed} onChange={(event) => setAgreed(event.target.checked)} />
            {AGREE}
          </label>
        </div>
      )}
      <div className="crm-campaign-actions">
        {onBack && <Button type="button" variant="secondary" disabled={busy} onClick={onBack}>Quay lại sửa</Button>}
        <Button type="button" variant="accent" isLoading={busy} disabled={!detail || !agreed || selected < 1} onClick={() => void start()}>
          Bắt đầu
        </Button>
      </div>
    </Card>
  )
}
