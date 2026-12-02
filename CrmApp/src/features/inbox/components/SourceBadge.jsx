import React from 'react'
import { PlatformLogo } from './PlatformLogo'
import { PLATFORM_LABELS } from './platformLogoData'
import { resolveInboxSource } from './sourceBadgeHelpers'

/**
 * Badge tròn nhỏ cho biết nguồn hội thoại.
 * variant="inline" (mặc định): nằm trong dòng, dùng ở bảng/thẻ/drawer cơ hội.
 * variant="overlay": absolute ở góc dưới bên phải avatar (cha phải position:relative) — danh sách inbox.
 */
export function SourceBadge({ item, variant = 'inline' }) {
  const source = resolveInboxSource(item)
  const label = PLATFORM_LABELS[source]

  return (
    <span
      className={`crm-conv-source-badge crm-conv-source-${source}${variant === 'overlay' ? ' crm-conv-source-badge--overlay' : ''}`}
      data-testid={`conv-source-${item.id}`}
      data-source={source}
      title={label}
      aria-label={label}
      role="img"
    >
      <PlatformLogo name={source} />
    </span>
  )
}

export default SourceBadge
