import React from 'react'
import { PLATFORM_LABELS } from './platformLogoData'

import messengerLogo from '../../../assets/platforms/messenger.svg'
import facebookLogo from '../../../assets/platforms/facebook.svg'
import instagramLogo from '../../../assets/platforms/instagram.png'
import linkedinLogo from '../../../assets/platforms/linkedin.png'
import tiktokLogo from '../../../assets/platforms/tiktok.png'
import threadsLogo from '../../../assets/platforms/threads.svg'

// Logo chính thức tải từ trang brand của từng hãng (xem src/assets/platforms/SOURCES.md).
const LOGO_SRC = {
  messenger: messengerLogo,
  facebook: facebookLogo,
  instagram: instagramLogo,
  linkedin: linkedinLogo,
  tiktok: tiktokLogo,
  threads: threadsLogo,
}

/**
 * Logo nền tảng dùng chung cho SourceBadge (inbox/cơ hội), rail lọc nền tảng và Kênh liên lạc.
 * `name`: messenger | facebook | instagram | linkedin | tiktok | threads | zalo | zalo-personal | zalo-any | generic.
 * Zalo OA dùng chữ "OA", Zalo cá nhân dùng hình người, thay cho logo hãng.
 * Nền tảng có logo chính thức hiển thị file gốc của hãng; 'generic' là biểu tượng quả địa cầu trung tính.
 */
export function PlatformLogo({ name = 'generic' }) {
  const key = PLATFORM_LABELS[name] ? name : 'generic'
  const src = LOGO_SRC[key]
  if (src) {
    return (
      <img
        src={src}
        alt=""
        aria-hidden="true"
        draggable="false"
        data-testid={`platform-logo-${key}`}
        style={{ width: '100%', height: '100%', objectFit: 'contain', display: 'block' }}
      />
    )
  }
  if (key === 'zalo') {
    return (
      <svg viewBox="0 0 24 24" width="100%" height="100%" aria-hidden="true" data-testid="platform-logo-zalo">
        <circle cx="12" cy="12" r="12" fill="#0068FF" />
        <text x="12" y="16.4" textAnchor="middle" fontSize="12" fontWeight="800" letterSpacing="-0.4" fill="#fff">OA</text>
      </svg>
    )
  }
  if (key === 'zalo-any') {
    return (
      <svg viewBox="0 0 24 24" width="100%" height="100%" aria-hidden="true" data-testid="platform-logo-zalo-any">
        <circle cx="12" cy="12" r="12" fill="#0068FF" />
        <text x="12" y="16.8" textAnchor="middle" fontSize="14" fontWeight="800" fill="#fff">Z</text>
      </svg>
    )
  }
  if (key === 'zalo-personal') {
    return (
      <svg viewBox="0 0 24 24" width="100%" height="100%" aria-hidden="true" data-testid="platform-logo-zalo-personal">
        <circle cx="12" cy="12" r="12" fill="#0068FF" />
        <circle cx="12" cy="9" r="3.4" fill="#fff" />
        <path d="M5.6 18.4c.6-3.4 3.1-5 6.4-5s5.8 1.6 6.4 5z" fill="#fff" />
      </svg>
    )
  }
  return (
    <svg
      viewBox="0 0 24 24"
      width="100%"
      height="100%"
      aria-hidden="true"
      data-testid={`platform-logo-${key}`}
    >
      <circle cx="12" cy="12" r="12" fill="#64748B" />
      <circle cx="12" cy="12" r="5.2" fill="none" stroke="#fff" strokeWidth="1.4" />
      <path d="M6.8 12h10.4M12 6.8c1.8 1.6 1.8 8.8 0 10.4M12 6.8c-1.8 1.6-1.8 8.8 0 10.4" fill="none" stroke="#fff" strokeWidth="1.2" />
    </svg>
  )
}

export default PlatformLogo
