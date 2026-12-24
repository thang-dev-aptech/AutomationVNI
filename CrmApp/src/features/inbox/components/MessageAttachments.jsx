import React, { useMemo, useState } from 'react'
import { ATTACHMENT_LABELS, readAttachments } from './messageAttachments'

/** Ảnh nhỏ trước; hỏng thì thử ảnh gốc; hỏng cả hai thì còn dòng chữ để mở. Khung có cỡ cố định nên ảnh tải xong không đẩy khung chat. */
function Picture({ item, label }) {
  const sources = [...new Set([item.preview, item.kind === 'video' ? null : item.url].filter(Boolean))]
  const [failed, setFailed] = useState(0)
  const src = sources[failed]
  const content = src
    ? <img src={src} alt={item.title || label} width="220" height="220" loading="lazy" decoding="async" referrerPolicy="no-referrer" onError={() => setFailed((count) => count + 1)} />
    : <span className="crm-message-file">{item.url ? `${label}: bấm để mở` : `${label}: không tải được`}</span>
  return (
    <>
      {item.url
        ? <a className="crm-message-picture" href={item.url} target="_blank" rel="noopener noreferrer" title="Mở trong thẻ mới">{content}</a>
        : <span className="crm-message-picture">{content}</span>}
      {src && item.kind === 'video' && <span className="crm-message-kind">Video: bấm vào ảnh để xem</span>}
    </>
  )
}

export default function MessageAttachments({ json, text }) {
  const items = useMemo(() => readAttachments(json), [json])
  if (items.length === 0) return null
  return (
    <div className="crm-message-attachments" data-testid="message-attachments">
      {items.map((item, index) => {
        const label = ATTACHMENT_LABELS[item.kind]
        const key = `${index}-${item.url || item.preview || ''}`
        if (item.kind === 'image' || (item.preview && item.kind !== 'link')) return <Picture key={key} item={item} label={label} />
        // Tên tệp đã nằm trong chữ của tin thì không lặp lại.
        const name = item.title && item.title !== text?.trim() ? `${label}: ${item.title}` : label
        return item.url
          ? <a key={key} className="crm-message-file" href={item.url} target="_blank" rel="noopener noreferrer">{name}</a>
          : <span key={key} className="crm-message-file">{name}</span>
      })}
    </div>
  )
}
