// Format Date / ISO to Vietnam local string YYYY-MM-DDTHH:mm for datetime-local input
export function toVietnamDateTimeLocalString(date) {
  if (!date) return ''
  const d = new Date(date)
  if (isNaN(d.getTime())) return ''
  // Vietnam time is UTC+7
  const utcMs = d.getTime() + d.getTimezoneOffset() * 60000
  const vnDate = new Date(utcMs + 7 * 3600000)
  const pad = (n) => String(n).padStart(2, '0')
  const YYYY = vnDate.getFullYear()
  const MM = pad(vnDate.getMonth() + 1)
  const DD = pad(vnDate.getDate())
  const HH = pad(vnDate.getHours())
  const mm = pad(vnDate.getMinutes())
  return `${YYYY}-${MM}-${DD}T${HH}:${mm}`
}

// Format Vietnam datetime string to UTC Date
export function fromVietnamDateTimeLocalString(str) {
  if (!str) return null
  const [datePart, timePart] = str.split('T')
  if (!datePart || !timePart) return null
  const [y, m, d] = datePart.split('-').map(Number)
  const [h, min] = timePart.split(':').map(Number)
  return new Date(Date.UTC(y, m - 1, d, h - 7, min, 0))
}

// Format "Cửa sổ 24h đóng lúc HH:mm dd/MM" in Vietnam time (UTC+7)
export function formatWindowClosesAt(closesAtStr) {
  if (!closesAtStr) return ''
  const d = new Date(closesAtStr)
  if (isNaN(d.getTime())) return ''
  const utcMs = d.getTime() + d.getTimezoneOffset() * 60000
  const vnDate = new Date(utcMs + 7 * 3600000)
  const pad = (n) => String(n).padStart(2, '0')
  const HH = pad(vnDate.getHours())
  const mm = pad(vnDate.getMinutes())
  const dd = pad(vnDate.getDate())
  const MM = pad(vnDate.getMonth() + 1)
  return `Cửa sổ 24h đóng lúc ${HH}:${mm} ${dd}/${MM}`
}
