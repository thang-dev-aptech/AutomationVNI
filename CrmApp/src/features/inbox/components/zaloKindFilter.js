// Bộ lọc "Zalo cá nhân" trong mục Zalo của Hộp thư: tách Zalo cá nhân (ghép qua tiện ích) khỏi Zalo OA.
// Giá trị gửi lên API khớp InboxZaloKinds ở backend.
export const ZALO_SOURCE = 'zalo'
export const ZALO_KIND = Object.freeze({ OA: 'oa', PERSONAL: 'personal' })

/** Loại Zalo đang lọc; chỉ có nghĩa khi đang ở nguồn Zalo. */
export const zaloKindOf = (filters) => (filters?.source === ZALO_SOURCE && filters?.zaloKind) || null

const matchesKind = (row, kind) => (kind === ZALO_KIND.PERSONAL ? Boolean(row?.isZaloPersonal) : !row?.isZaloPersonal)

/** Bong bóng kênh của mục Zalo, chỉ giữ kênh đúng loại đang lọc. */
export const channelsOfKind = (rows, kind) => (kind && Array.isArray(rows) ? rows.filter((row) => matchesKind(row, kind)) : rows)

/**
 * Chuẩn hoá bộ lọc mới: rời nguồn Zalo thì bỏ loại Zalo; bật loại Zalo mà trang đang chọn
 * khác loại thì bỏ trang, để danh sách không rỗng vì hai điều kiện trái nhau.
 */
export const scopeZaloKind = (next, channelActivity) => {
  if (next?.source !== ZALO_SOURCE) return next?.zaloKind ? { ...next, zaloKind: null } : next
  const kind = next.zaloKind || null
  if (!kind || !next.socialChannelId) return next
  const rows = channelActivity?.source === ZALO_SOURCE ? channelActivity.rows : null
  const row = Array.isArray(rows) ? rows.find((item) => item.socialChannelId === next.socialChannelId) : null
  return row && !matchesKind(row, kind) ? { ...next, socialChannelId: null } : next
}
