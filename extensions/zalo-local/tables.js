'use strict'
// Hàm thuần đọc và ghi bảng tính: số điện thoại, ngày sinh, cột, CSV. Dùng ở phần nền, trang quản lý và test Node.
;(() => {
  const DAY = 86400000
  /** Ô xuất ra có thêm dấu ' để Excel không chạy nó như công thức; đọc lại thì bỏ dấu đó. */
  const plain = text => String(text ?? '').replace(/^'(?=[=+\-@\t\r])/, '')
  /** Số di động Việt Nam → '+84…', cùng luật với VietnamesePhoneNormalizer; thêm số mất số 0 đầu do Excel. */
  const parsePhone = text => {
    const raw = plain(text).trim()
    if (!raw || /[^\d\s().+-]/.test(raw)) return null
    let digits = raw.replace(/\D/g, '')
    if (/^84\d{9}$/.test(digits)) digits = digits.slice(2)
    else if (/^0\d{9}$/.test(digits)) digits = digits.slice(1)
    return /^[35789]\d{8}$/.test(digits) ? `+84${digits}` : null
  }
  /** `year` có thể null; 29/02 không năm là hợp lệ. */
  const validBirthday = value => {
    if (!value || typeof value !== 'object') return null
    const { day, month } = value, year = value.year ?? null
    if (![day, month].every(Number.isInteger) || month < 1 || month > 12 || day < 1) return null
    if (year !== null && !(Number.isInteger(year) && year >= 1900 && year <= new Date().getUTCFullYear())) return null
    return day <= new Date(Date.UTC(year ?? 2000, month, 0)).getUTCDate() ? { day, month, year } : null
  }
  const parseBirthday = (text, numeric = false) => {
    const raw = plain(text).trim()
    if (numeric && /^\d{1,5}$/.test(raw)) {
      const date = new Date(Date.UTC(1899, 11, 30) + Number(raw) * DAY)
      return validBirthday({ day: date.getUTCDate(), month: date.getUTCMonth() + 1, year: date.getUTCFullYear() })
    }
    const iso = /^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$/.exec(raw), local = /^(\d{1,2})[-/.](\d{1,2})(?:[-/.](\d{4}))?$/.exec(raw)
    return iso ? validBirthday({ day: +iso[3], month: +iso[2], year: +iso[1] }) : local ? validBirthday({ day: +local[1], month: +local[2], year: local[3] ? +local[3] : null }) : null
  }
  const two = value => String(value).padStart(2, '0')
  const birthdayText = value => value ? `${two(value.day)}/${two(value.month)}${value.year ? `/${value.year}` : ''}` : ''

  const NAMES = {
    name: ['tên', 'họ tên', 'họ và tên', 'tên khách', 'khách hàng', 'name', 'displayname'],
    phone: ['số điện thoại', 'điện thoại', 'sđt', 'sdt', 'số đt', 'phone', 'phonee164', 'mobile'],
    tags: ['thẻ', 'nhãn', 'tag', 'tags'],
    note: ['ghi chú', 'note', 'notes'],
    birthday: ['ngày sinh', 'sinh nhật', 'birthday', 'dob'],
  }
  const fold = text => String(text ?? '').trim().toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd').replace(/\s+/g, ' ')
  /** `header`: chữ hoặc ô `{ text }` của ZaloSheet. Không thấy thì -1. */
  const guessColumns = header => {
    const cells = header.map(cell => fold(typeof cell === 'object' ? cell?.text : cell))
    return Object.fromEntries(Object.entries(NAMES).map(([field, names]) => [field, cells.findIndex(text => names.some(name => fold(name) === text))]))
  }
  const toCsv = rows => `\ufeff${rows.map(row => row.map(value => {
    const text = String(value ?? ''), safe = /^[=+\-@\t\r]/.test(text) ? `'${text}` : text
    return /[",;\r\n]/.test(safe) ? `"${safe.replaceAll('"', '""')}"` : safe
  }).join(',')).join('\r\n')}\r\n`

  const api = { plain, parsePhone, parseBirthday, validBirthday, birthdayText, guessColumns, fold, toCsv }
  globalThis.ZaloTables = api
})()
