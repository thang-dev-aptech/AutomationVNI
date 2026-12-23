/** Trạng thái job xoá lịch sử chat do máy chủ trả: cho, dang-xoa, xong, loi. */
export const PURGE_OPEN = ['cho', 'dang-xoa']
export const purgeOpen = (purge) => Boolean(purge && PURGE_OPEN.includes(purge.status))
/** Lần xoá này xoá cả khách và cơ hội; chỉ Admin được yêu cầu hoặc chạy lại. */
export const purgeEverything = (purge) => purge?.scope === 'toan-bo'
export const purgeFailed = (purge) => purge?.status === 'loi'
