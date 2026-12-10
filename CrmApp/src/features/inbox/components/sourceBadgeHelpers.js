// Giá trị SocialPlatform của backend (src/Backend.Core/Modules/SocialChannel/Enums/SocialChannelEnums.cs).
const PLATFORM_INSTAGRAM = 3
const PLATFORM_ZALO = 6

const MESSAGE_KIND = 1

export const INBOX_SOURCES = {
  MESSENGER: 'messenger',
  FACEBOOK: 'facebook',
  INSTAGRAM: 'instagram',
  ZALO: 'zalo',
}

/**
 * Nguồn của một item inbox:
 * - Instagram: kênh có Platform = Instagram (tin nhắn hoặc bình luận).
 * - Messenger: tin nhắn của kênh Facebook.
 * - Facebook: bình luận của kênh Facebook.
 * - Zalo: tin nhắn của Zalo OA (một người hoặc nhóm).
 */
export function resolveInboxSource(item) {
  if (Number(item?.platform) === PLATFORM_INSTAGRAM) return INBOX_SOURCES.INSTAGRAM
  if (Number(item?.platform) === PLATFORM_ZALO) return INBOX_SOURCES.ZALO
  return item?.kind === MESSAGE_KIND ? INBOX_SOURCES.MESSENGER : INBOX_SOURCES.FACEBOOK
}
