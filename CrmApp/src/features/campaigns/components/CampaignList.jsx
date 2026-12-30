import React, { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import Badge from '../../../shared/components/Badge'
import Card from '../../../shared/components/Card'
import Icon from '../../../shared/components/Icon'
import campaignApi from '../api/campaignApi'
import { countsByStatus, errorText, statusLabel, statusVariant } from '../campaignText'

/** Đã gửi / tổng số người thật sự được đưa vào chiến dịch. */
function progress(row) {
  if (row.total != null) return `${row.sent ?? 0}/${row.total}`
  const counts = countsByStatus(row.counts)
  const total = Object.entries(counts).reduce((sum, [name, value]) => (name === 'Excluded' ? sum : sum + value), 0)
  return `${counts.Sent}/${total}`
}

export default function CampaignList({ canManage }) {
  const [rows, setRows] = useState(null)
  const [error, setError] = useState('')

  useEffect(() => {
    let live = true
    campaignApi.list()
      .then((list) => { if (live) setRows(list) })
      .catch((failure) => { if (live) setError(errorText(failure)) })
    return () => { live = false }
  }, [])

  return (
    <>
      <div className="crm-campaign-head">
        <h2>Chiến dịch</h2>
        {canManage && (
          <Link className="crm-campaign-create" to="/campaigns/new">
            <Icon name="plus" size={16} /> Tạo chiến dịch
          </Link>
        )}
      </div>
      {error && <p className="crm-campaign-alert" role="alert">{error}</p>}
      {!rows && !error && <p role="status">Đang tải…</p>}
      {rows && rows.length === 0 && <p>Chưa có chiến dịch nào.</p>}
      {rows && rows.length > 0 && (
        <Card>
          <ul className="crm-campaign-list">
            {rows.map((row) => (
              <li key={row.id}>
                <Link to={`/campaigns/${row.id}`}>
                  <strong>{row.name}</strong>
                  <span>{row.accountName}</span>
                  <Badge variant={statusVariant(row.status)}>{statusLabel(row)}</Badge>
                  <span>{progress(row)}</span>
                  <span>{row.creatorName}</span>
                </Link>
              </li>
            ))}
          </ul>
        </Card>
      )}
    </>
  )
}
