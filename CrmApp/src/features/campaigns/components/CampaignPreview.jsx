import React, { useCallback, useEffect, useRef, useState } from 'react'
import Button from '../../../shared/components/Button'
import Card from '../../../shared/components/Card'
import campaignApi from '../api/campaignApi'
import {
  AGREE, SKIPS_CLEARED, WARNING, errorText, isFuture, itemName, itemReasonText, refusalOf, refusalText, summaryText, whoText,
} from '../campaignText'
import useItems from '../useItems'
import CampaignImage from './CampaignImage'
import Pager from './Pager'

// Tự đọc lại tối đa chừng này lần khi hai phản hồi lệch phiên bản, sau đó chờ người dùng bấm.
const MAX_AUTO_RELOADS = 3

/** Xem đúng bản nháp máy chủ đang giữ rồi mới được bấm "Bắt đầu". */
export default function CampaignPreview({ campaignId, onStarted, onElsewhere, onBack, onLoaded }) {
  const [detail, setDetail] = useState(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [query, setQuery] = useState('')
  const [applied, setApplied] = useState('')
  const [page, setPage] = useState(1)
  const [excludedPage, setExcludedPage] = useState(1)
  // Mã mục → có phải nhóm. Giữ khi đổi trang hay tìm; xoá khi nháp đã đổi, vì mục được tạo lại với mã mới.
  const [skipped, setSkipped] = useState(() => new Map())
  const [agreed, setAgreed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [autoReloads, setAutoReloads] = useState(0)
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

  // Đọc lại từ đầu: lựa chọn và lời đồng ý cũ thuộc về bản nháp trước.
  const reload = () => {
    setSkipped(new Map())
    setAgreed(false)
    setDetail(null)
    setPage(1)
    setExcludedPage(1)
    setReloadKey((key) => key + 1)
  }

  // Danh sách của đúng lần tải này, không phải dòng còn sót của bản nháp trước.
  const loadedList = recipients.loadedKey === reloadKey
  const loadedExcluded = excluded.loadedKey === reloadKey
  // Chi tiết và danh sách là hai lần hỏi: có người lưu nháp ở giữa thì chúng thuộc hai phiên bản, không được bắt đầu.
  const mixed = !!detail && ((loadedList && recipients.version !== detail.version)
    || (loadedExcluded && excluded.version !== detail.version))
  const listed = loadedList && !mixed
  if (mixed && autoReloads < MAX_AUTO_RELOADS) {
    setAutoReloads(autoReloads + 1)
    setError(skipped.size > 0 ? `${refusalText('can-xem-lai')}. ${SKIPS_CLEARED}` : refusalText('can-xem-lai'))
    reload()
  }

  const search = useCallback(() => { setApplied(query.trim()); setPage(1) }, [query])

  const start = async () => {
    setBusy(true)
    setError('')
    try {
      await campaignApi.start(campaignId, detail.version, [...skipped.keys()])
      onStarted?.()
    } catch (failure) {
      const refusal = refusalOf(failure)
      if (refusal?.reason === 'khong-sua-duoc') {
        onElsewhere?.()
        return
      }
      let message = refusal ? refusalText(refusal.reason, refusal.details) : errorText(failure)
      if (refusal?.reason === 'can-xem-lai' || refusal?.reason === 'da-doi') {
        if (skipped.size > 0) message = `${message}. ${SKIPS_CLEARED}`
        reload()
      }
      setError(message)
    } finally {
      setBusy(false)
    }
  }

  const skippedGroups = [...skipped.values()].filter(Boolean).length
  const skippedPeople = skipped.size - skippedGroups
  const groups = Math.max(0, (detail?.recipients?.groups ?? 0) - skippedGroups)
  const people = Math.max(0, (detail?.recipients?.people ?? 0) - skippedPeople)
  const selected = groups + people
  const scheduled = isFuture(detail?.startAt)
  const reachable = detail?.estimate?.reachable

  return (
    <Card title="Xem trước">
      {error && <p className="crm-campaign-alert" role="alert">{error}</p>}
      {!detail && <p role="status">Đang tải…</p>}
      {detail && (
        <div className="crm-campaign-preview">
          <p className="crm-campaign-summary" data-testid="campaign-summary">
            {summaryText(groups, people, detail.estimate, scheduled)}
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
              <Button type="button" variant="ghost" size="sm" onClick={() => setSkipped(new Map())}>
                Chọn lại {whoText(skippedGroups, skippedPeople)} đã bỏ
              </Button>
            )}
          </div>
          {mixed && (
            <div className="crm-campaign-inline">
              <span>Bản nháp đang được sửa ở nơi khác</span>
              <Button type="button" variant="secondary" size="sm" onClick={reload}>Tải lại</Button>
            </div>
          )}
          {recipients.error && <p className="crm-campaign-alert" role="alert">{recipients.error}</p>}
          <ul className="crm-campaign-rows">
            {listed && recipients.rows?.map((row) => (
              <li key={row.id}>
                <label>
                  <input type="checkbox" checked={!skipped.has(row.id)}
                    onChange={() => setSkipped((old) => {
                      const next = new Map(old)
                      if (!next.delete(row.id)) next.set(row.id, !!row.isGroup)
                      return next
                    })} />
                  <strong>{itemName(row)}</strong>
                </label>
                <p className="crm-campaign-text">{row.text || '(chỉ gửi ảnh)'}</p>
              </li>
            ))}
          </ul>
          <Pager label="Trang người nhận" page={page} total={recipients.total} pageSize={recipients.pageSize} onPage={setPage} />

          {excluded.error && <p className="crm-campaign-alert" role="alert">{excluded.error}</p>}
          {loadedExcluded && !mixed && excluded.rows?.length > 0 && (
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
        <Button type="button" variant="accent" isLoading={busy} disabled={!detail || !listed || !agreed || selected < 1} onClick={() => void start()}>
          Bắt đầu
        </Button>
      </div>
    </Card>
  )
}
