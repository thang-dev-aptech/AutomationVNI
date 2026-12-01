import React from 'react'

// SocialPlatform của backend (backend/Modules/SocialChannel/Enums/SocialChannelEnums.cs).
export const PLATFORM = { Facebook: 1, LinkedIn: 2, Instagram: 3, TikTok: 4, Threads: 5 }

const PLATFORM_KEYS = {
  [PLATFORM.Facebook]: 'facebook',
  [PLATFORM.LinkedIn]: 'linkedin',
  [PLATFORM.Instagram]: 'instagram',
  [PLATFORM.TikTok]: 'tiktok',
  [PLATFORM.Threads]: 'threads',
}

export const PLATFORM_LABELS = {
  messenger: 'Messenger',
  facebook: 'Facebook',
  instagram: 'Instagram',
  linkedin: 'LinkedIn',
  tiktok: 'TikTok',
  threads: 'Threads',
  generic: 'Mạng xã hội',
}

/** Giá trị SocialPlatform → key logo; giá trị lạ → 'generic'. */
export function platformKeyFromEnum(platform) {
  return PLATFORM_KEYS[Number(platform)] || 'generic'
}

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
 * `name`: messenger | facebook | instagram | linkedin | tiktok | threads | generic.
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
