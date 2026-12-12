// SocialPlatform của backend (src/Backend.Core/Modules/SocialChannel/Enums/SocialChannelEnums.cs).
export const PLATFORM = { Facebook: 1, LinkedIn: 2, Instagram: 3, TikTok: 4, Threads: 5, Zalo: 6 }

const PLATFORM_KEYS = {
  [PLATFORM.Facebook]: 'facebook',
  [PLATFORM.LinkedIn]: 'linkedin',
  [PLATFORM.Instagram]: 'instagram',
  [PLATFORM.TikTok]: 'tiktok',
  [PLATFORM.Threads]: 'threads',
  [PLATFORM.Zalo]: 'zalo',
}

export const PLATFORM_LABELS = {
  messenger: 'Messenger',
  facebook: 'Facebook',
  instagram: 'Instagram',
  linkedin: 'LinkedIn',
  tiktok: 'TikTok',
  threads: 'Threads',
  zalo: 'Zalo OA',
  // Thanh lọc và dãy kênh chưa biết kênh là OA hay cá nhân nên dùng biểu tượng Zalo chung.
  'zalo-any': 'Zalo',
  'zalo-personal': 'Zalo cá nhân',
  generic: 'Mạng xã hội',
}

/** Giá trị SocialPlatform → key logo; giá trị lạ → 'generic'. */
export function platformKeyFromEnum(platform) {
  const key = PLATFORM_KEYS[Number(platform)] || 'generic'
  return key === 'zalo' ? 'zalo-any' : key
}
