const PAUSED = 'Đã tạm dừng gửi để giữ an toàn cho tài khoản'
const REFUSED = 'Không gửi được vào chat này'

export function pauseText(pauseReason) {
  if (pauseReason === 'loi-zalo') return 'Zalo trả lỗi nên đã tạm dừng gửi'
  const code = /^loi-zalo-(-?\d+)$/.exec(pauseReason ?? '')?.[1]
  if (code) return `Zalo trả lỗi (mã ${code}) nên đã tạm dừng gửi`
  if (pauseReason === 'ba-lan-chua-ro') return 'Ba tin liên tiếp chưa rõ kết quả nên đã tạm dừng gửi'
  return PAUSED
}

const reasons = {
  'da-huy': 'Đã huỷ trước khi gửi',
  'khong-may-nhan': 'Không máy nào nhận tin để gửi',
  'qua-lau': 'Chờ quá lâu nên không gửi',
  'chua-goi': 'Máy chưa gửi tin tới Zalo',
  'da-tat': 'Tài khoản đã tắt gửi từ CRM',
  'chua-bat': 'Tài khoản này chưa bật gửi từ CRM',
  'tam-dung': 'Tài khoản đang tạm dừng gửi',
  'khong-co-may': 'Zalo chưa mở ở máy nào',
  'ban-cu': 'Cần cập nhật tiện ích trên máy đang mở Zalo',
  'chua-san-sang': 'Zalo đang mở nhưng chưa sẵn sàng',
  'het-han-muc': 'Tài khoản này đã gửi đủ số tin hôm nay',
  'khong-gui-duoc': REFUSED,
  'dang-co-tin': 'Hội thoại này còn một tin chưa có kết quả',
  'sai-noi-dung': 'Tin phải có từ 1 đến 2.000 ký tự',
  'da-xu-ly': 'Tin này đã được xử lý',
  'ban-cu-anh': 'Muốn gửi ảnh, hãy cập nhật tiện ích trên máy đang mở Zalo',
  'sai-anh': 'Chỉ gửi được ảnh JPG, PNG hoặc WebP, tối đa 8 MB',
  'loi-tai-anh': 'Chưa tải được ảnh lên Zalo, khách chưa nhận gì',
  'rut-lai': 'Đã nhường cho tin của nhân viên',
  'khong-lien-he': 'Khách có thẻ Không liên hệ Zalo',
}

export const campaignWaitingText = (name) => `Tin của chiến dịch “${name}” đang chờ. Tin bạn gửi sẽ đi trước.`

export const NO_NAME = 'Bạn Zalo chưa có tên'
export const PERSON_GONE = 'Người này không còn trong danh sách bạn bè Zalo đã đưa lên CRM.'

export const reasonText = (reason) => reasons[reason] ?? 'Tin chưa được gửi'

/** Dòng trạng thái phía trên ô soạn theo `mode` của máy chủ. */
export function modeText(view) {
  const name = view?.accountName ?? ''
  const locked = (text, tone = 'warning') => ({ tone, text, locked: true, hidden: false })
  switch (view?.mode) {
    case 'san-sang': return { tone: 'success', text: `● Zalo của ${name} đang mở`, locked: false, hidden: false }
    case 'khong-co-may': return locked(`○ Zalo của ${name} chưa mở ở máy nào, chưa gửi được`)
    case 'ban-cu': return locked('Cần cập nhật tiện ích trên máy đang mở Zalo')
    case 'chua-san-sang': return locked(`Zalo của ${name} đang mở nhưng chưa sẵn sàng; giữ một tab Zalo và tải lại trang`)
    case 'chua-bat': return { tone: 'info', text: 'Tài khoản này chưa bật gửi từ CRM', locked: true, hidden: true }
    case 'het-han-muc': return locked('Tài khoản này đã gửi đủ số tin hôm nay')
    case 'tam-dung': return locked(`${pauseText(view.pauseReason)}. Admin mở lại trong Cài đặt`, 'danger')
    case 'khong-gui-duoc': return locked(REFUSED, 'danger')
    default: return locked('Chưa gửi được từ CRM')
  }
}

export const MAX_TEXT = 2000

export const IMAGE_TYPES = ['image/jpeg', 'image/png', 'image/webp']
export const MAX_IMAGE = 8 * 1024 * 1024

// Đúng cách máy chủ đếm: bỏ NUL rồi cắt khoảng trắng như .NET (khác trim() ở U+0085, U+FEFF); độ dài là đơn vị UTF-16.
const EDGE_SPACE = /^[\t-\r\x85\p{Zs}\u2028\u2029]+|[\t-\r\x85\p{Zs}\u2028\u2029]+$/gu
export const cleanText = (text) => String(text ?? '').replaceAll('\0', '').replace(EDGE_SPACE, '')
