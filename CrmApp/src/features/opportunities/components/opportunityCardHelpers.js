/**
 * Format relative activity time in Vietnam timezone:
 * "Hôm nay 10:34", "Hôm qua", "Chưa có hoạt động", hoặc ngày tháng nếu lâu hơn.
 */
export function formatRelativeVietnamActivity(dateStr) {
  if (!dateStr) return 'Chưa có hoạt động'
  try {
    const d = new Date(dateStr)
    if (isNaN(d.getTime())) return 'Chưa có hoạt động'

    const optionsDate = { timeZone: 'Asia/Ho_Chi_Minh', year: 'numeric', month: '2-digit', day: '2-digit' }
    const optionsTime = { timeZone: 'Asia/Ho_Chi_Minh', hour: '2-digit', minute: '2-digit', hour12: false }

    const now = new Date()
    const nowParts = new Intl.DateTimeFormat('en-CA', optionsDate).format(now) // YYYY-MM-DD
    const targetParts = new Intl.DateTimeFormat('en-CA', optionsDate).format(d) // YYYY-MM-DD

    const nowDate = new Date(nowParts + 'T00:00:00Z')
    const targetDate = new Date(targetParts + 'T00:00:00Z')
    const diffDays = Math.round((nowDate - targetDate) / (1000 * 60 * 60 * 24))

    const timeStr = new Intl.DateTimeFormat('vi-VN', optionsTime).format(d)

    if (diffDays === 0) {
      return `Hôm nay ${timeStr}`
    } else if (diffDays === 1) {
      return 'Hôm qua'
    } else if (diffDays > 1 && diffDays <= 7) {
      return `${diffDays} ngày trước`
    } else {
      return new Intl.DateTimeFormat('vi-VN', optionsDate).format(d)
    }
  } catch {
    return 'Chưa có hoạt động'
  }
}
