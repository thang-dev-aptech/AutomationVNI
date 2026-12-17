/**
 * Mô tả lỗi để ghi console mà không lộ dữ liệu nhạy cảm: lỗi Axios mang cả config.headers.Authorization,
 * nên chỉ trả mã HTTP hoặc mã lỗi (ví dụ ERR_NETWORK), không bao giờ trả cả đối tượng lỗi.
 */
export function safeErrorCode(err) {
  const status = err?.response?.status
  if (typeof status === 'number') return `HTTP ${status}`
  if (typeof err?.code === 'string' && err.code) return err.code
  return 'unknown'
}
