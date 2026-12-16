/** Trạng thái job xoá lịch sử chat do máy chủ trả: cho, dang-xoa, xong, loi. */
export const PURGE_OPEN = ['cho', 'dang-xoa']
export const purgeOpen = (purge) => Boolean(purge && PURGE_OPEN.includes(purge.status))
export const purgeFailed = (purge) => purge?.status === 'loi'
