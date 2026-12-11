import { isZaloPersonal } from './zaloReply'

// Giá trị SocialPlatform của backend (src/Backend.Core/Modules/SocialChannel/Enums/SocialChannelEnums.cs).
const PLATFORM_INSTAGRAM = 3
const PLATFORM_ZALO = 6

const MESSAGE_KIND = 1

export const INBOX_SOURCES = {
  MESSENGER: 'messenger',
  FACEBOOK: 'facebook',
  INSTAGRAM: 'instagram',
  ZALO: 'zalo',
  ZALO_PERSONAL: 'zalo-personal',
}

/**
 * Nguồn của một item inbox:
 * - Instagram: kênh có Platform = Instagram (tin nhắn hoặc bình luận).
 * - Messenger: tin nhắn của kênh Facebook.
 * - Facebook: bình luận của kênh Facebook.
 * - Zalo: tin nhắn của Zalo OA hoặc của tài khoản Zalo cá nhân (một người hoặc nhóm).
 */
export function resolveInboxSource(item) {
  if (Number(item?.platform) === PLATFORM_INSTAGRAM) return INBOX_SOURCES.INSTAGRAM
  if (Number(item?.platform) === PLATFORM_ZALO) return isZaloPersonal(item) ? INBOX_SOURCES.ZALO_PERSONAL : INBOX_SOURCES.ZALO
  return item?.kind === MESSAGE_KIND ? INBOX_SOURCES.MESSENGER : INBOX_SOURCES.FACEBOOK
}
