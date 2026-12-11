const MAX_URL_LENGTH = 2048

/**
 * Trả lại chính chuỗi nếu là URL http/https tuyệt đối, ngược lại trả null.
 * Từ chối "//host/...", đường dẫn tương đối, javascript:/data:/file:..., khoảng trắng đầu và URL quá dài.
 * Dùng trước mọi src/href lấy từ dữ liệu bên ngoài.
 */
export function safeHttpUrl(value) {
  if (typeof value !== 'string' || value.length === 0 || value.length > MAX_URL_LENGTH) return null
  if (!/^https?:\/\//i.test(value)) return null
  try {
    const parsed = new URL(value)
    return parsed.protocol === 'http:' || parsed.protocol === 'https:' ? value : null
  } catch {
    return null
  }
}
