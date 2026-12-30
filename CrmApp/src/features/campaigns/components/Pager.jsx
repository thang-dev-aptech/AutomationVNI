import React from 'react'
import Button from '../../../shared/components/Button'

export default function Pager({ label, page, total, pageSize, onPage }) {
  const pages = Math.max(1, Math.ceil(total / pageSize))
  if (pages <= 1) return null
  return (
    <nav className="crm-campaign-pager" aria-label={label}>
      <Button type="button" variant="secondary" size="sm" disabled={page <= 1} onClick={() => onPage(page - 1)}>Trang trước</Button>
      <span>Trang {page}/{pages}</span>
      <Button type="button" variant="secondary" size="sm" disabled={page >= pages} onClick={() => onPage(page + 1)}>Trang sau</Button>
    </nav>
  )
}
