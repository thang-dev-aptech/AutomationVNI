/** Mọi chữ về trạng thái, lý do và lời từ chối của chiến dịch nằm ở đây. */
import { reasonText } from '../inbox/components/zaloPersonalSendText'

// Máy chủ có thể trả enum dạng số hoặc dạng tên; cả hai đều quy về tên.
const CAMPAIGN_STATUSES = ['Draft', 'Active', 'Paused', 'Done', 'Cancelled']
const ITEM_STATUSES = ['Waiting', 'Sending', 'Sent', 'Failed', 'Unknown', 'Skipped', 'Cancelled', 'Expired', 'Excluded']
const named = (names) => (value) => {
  const index = Number(value)
  if (Number.isInteger(index) && index > 0) return names[index - 1] ?? String(value)
  const text = String(value ?? '').toLowerCase()
  return names.find((name) => name.toLowerCase() === text) ?? String(value ?? '')
}
export const campaignStatus = named(CAMPAIGN_STATUSES)
export const itemStatus = named(ITEM_STATUSES)

/** Số mục theo tên trạng thái, từ `counts` của máy chủ. */
export function countsByStatus(counts) {
  const result = Object.fromEntries(ITEM_STATUSES.map((name) => [name, 0]))
  Object.entries(counts ?? {}).forEach(([key, value]) => {
    const name = itemStatus(key)
    if (name in result) result[name] += Number(value) || 0
  })
  return result
}

export const WARNING = 'Gửi nhiều tin giống nhau từ Zalo cá nhân có thể khiến tài khoản bị hạn chế hoặc bị xoá khỏi nhóm. Giới hạn của CRM chỉ giảm rủi ro.'
export const AGREE = 'Tôi đã đọc và đồng ý gửi'
export const STARTED_ELSEWHERE = 'Chiến dịch đã được bắt đầu ở nơi khác. Kiểm tra danh sách người nhận'
export const EDITED_ELSEWHERE = 'Chiến dịch vừa được sửa ở nơi khác. Phần bạn đang soạn chưa được lưu'
export const SKIPS_CLEARED = 'Các mục đã bỏ được chọn lại, hãy bỏ chọn lại nếu cần'
export const GROUPS_ONLY = 'Hiện chỉ gửi được cho nhóm chat'
export const OFF = 'Chiến dịch đang tắt trên máy chủ, nhờ Admin bật'
export const CANCEL_CONFIRM = 'Các tin đang chờ sẽ không gửi nữa. Không chạy lại được.'
export const OPEN_UNKNOWN = 'Mở hội thoại để xác nhận hoặc gửi lại'

// Giờ Việt Nam bất kể múi giờ của máy. Việt Nam không đổi giờ mùa nên bù cố định +07:00.
const OFFSET = 7 * 60 * 60 * 1000
const vietnam = (iso) => new Date(new Date(iso).getTime() + OFFSET).toISOString()
export const toLocalInput = (iso) => (iso ? vietnam(iso).slice(0, 16) : '')
export const fromLocalInput = (value) => (value ? new Date(`${value}:00+07:00`).toISOString() : null)
export const timeOfMinute = (minute) => `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`
export const minuteOfTime = (value) => {
  const [hour, minute] = String(value).split(':').map(Number)
  return hour * 60 + minute
}
export const clock = (iso) => (iso ? vietnam(iso).slice(11, 16) : '')
export const day = (iso) => {
  if (!iso) return ''
  const [year, month, date] = vietnam(iso).slice(0, 10).split('-')
  return `${date}/${month}/${year}`
}
export const isFuture = (iso) => !!iso && new Date(iso).getTime() > Date.now()
const isToday = (iso) => day(iso) === day(new Date().toISOString())

const PAUSE = {
  'dung-an-toan': 'Zalo báo lỗi nên đã dừng. Admin mở lại việc gửi, rồi bấm "Tiếp tục"',
  'cho-xac-nhan': 'Đã sửa, cần xem trước và xác nhận lại',
  'ngat-ket-noi': 'Tài khoản đã ngắt kết nối',
  'nguoi-gui': 'Người phụ trách chiến dịch không còn quyền gửi',
}

/** Một dòng nói vì sao chiến dịch chưa chạy và ai làm gì được. */
export function situationText(detail) {
  const { code, at, name } = detail?.situation ?? {}
  switch (code) {
    case 'nhap': return 'Bản nháp, chưa bắt đầu'
    case 'tam-dung':
      return PAUSE[detail.pauseReason] ?? (detail.pausedByName ? `${detail.pausedByName} đã tạm dừng` : 'Đang tạm dừng')
    case 'xong': return 'Đã xong'
    case 'da-huy': return 'Đã huỷ'
    case 'da-hen': return `Đã hẹn ${clock(at)} ngày ${day(at)}`
    case 'chien-dich-tat': return OFF
    case 'chua-bat': return 'Tài khoản chưa bật gửi tin, nhờ Admin bật'
    case 'ngoai-gio': return `Ngoài giờ gửi, tiếp tục lúc ${clock(at)}`
    case 'het-luot': return 'Hết lượt hôm nay, mai gửi tiếp'
    case 'cho-may': return 'Đang chờ mở Zalo của tài khoản này'
    case 'ban-cu-anh': return 'Cần cập nhật tiện ích để gửi ảnh'
    case 'cho-chien-dich': return `Chờ chiến dịch "${name ?? ''}" gửi xong`
    case 'cho-dong-bo': return 'Đang chờ tiện ích đồng bộ danh sách chat'
    case 'mai-gui-tiep': return 'Các chat còn lại đã có lượt chiến dịch hôm nay, mai gửi tiếp'
    case 'dang-gui': return 'Đang gửi'
    default: return ''
  }
}

const ITEM_REASONS = {
  'bo-chon': 'Đã bỏ chọn',
  'khong-lien-he': 'Khách có thẻ Không liên hệ Zalo',
  'khong-gui-duoc': 'Không gửi được tới chat này',
  'khong-con-chat': 'Hội thoại không còn',
  'qua-dai': 'Tin quá 2.000 ký tự',
}
export function itemReasonText(reason) {
  if (!reason) return ''
  return ITEM_REASONS[reason] ?? reasonText(reason)
}

export function itemStatusText(item) {
  const reason = itemReasonText(item.reason)
  const withReason = (label) => (reason ? `${label}: ${reason}` : label)
  if (item.resentManually) return 'Đã gửi lại bằng tay'
  if (item.resending) return 'Đang gửi lại bằng tay'
  switch (itemStatus(item.status)) {
    case 'Waiting': return 'Đang chờ'
    case 'Sending': return 'Đang gửi'
    case 'Sent':
      if (!item.sentAt) return 'Đã gửi'
      return isToday(item.sentAt) ? `Đã gửi ${clock(item.sentAt)}` : `Đã gửi ${clock(item.sentAt)} ${day(item.sentAt)}`
    case 'Failed': return withReason('Không gửi được')
    case 'Unknown': return 'Chưa rõ'
    case 'Skipped': return withReason('Đã bỏ qua')
    case 'Cancelled': return 'Đã huỷ'
    case 'Expired': return 'Hết hạn'
    case 'Excluded': return withReason('Không đưa vào')
    default: return ''
  }
}

export const itemName = (item) => item.name || (item.conversationId ? 'Chưa có tên' : 'Khách đã xoá')

export function statusLabel(campaign) {
  const status = campaignStatus(campaign.status)
  if (status === 'Active' && isFuture(campaign.startAt)) {
    return `Đã hẹn ${day(campaign.startAt)}`
  }
  return { Draft: 'Nháp', Active: 'Đang gửi', Paused: 'Tạm dừng', Done: 'Xong', Cancelled: 'Đã huỷ' }[status] ?? status
}
export const statusVariant = (status) =>
  ({ Active: 'info', Paused: 'warning', Done: 'success' })[campaignStatus(status)] ?? 'default'

export const whoText = (groups, people) =>
  [groups > 0 && `${groups} nhóm`, people > 0 && `${people} người`].filter(Boolean).join(', ') || '0 người'

export const keptText = ({ groups, people }) => `Giữ ${groups + people} người nhận đã chọn (${whoText(groups, people)})`

export function summaryText(groups, people, estimate, scheduled) {
  const count = groups + people
  const who = whoText(groups, people)
  const days = estimate?.days ?? 0
  if (!count || !days) return who
  if (days > 1) return `${who}, khoảng ${days} ngày`
  return `${who}, ${scheduled ? 'xong trong 1 ngày' : 'xong trong hôm nay'}`
}

const REFUSALS = {
  'chien-dich-tat': OFF,
  'chi-nhom': GROUPS_ONLY,
  'tai-khoan-khong-dung-duoc': 'Tài khoản Zalo này hiện không dùng được',
  'thieu-ten': 'Nhập tên chiến dịch',
  'sai-bien': 'Mẫu có chữ không dùng được',
  'sai-noi-dung': 'Tin phải có từ 1 đến 2.000 ký tự, hoặc kèm một ảnh',
  'sai-anh': 'Chỉ gửi được ảnh JPG, PNG hoặc WebP, tối đa 8 MB. Hãy chọn lại ảnh',
  'sai-gio': 'Giờ bắt đầu phải sớm hơn giờ kết thúc',
  'sai-han-ngung': 'Hạn ngừng phải ở tương lai và sau giờ bắt đầu',
  'khong-co-nguoi-nhan': 'Chưa có người nhận nào',
  'qua-dai': 'Tin quá 2.000 ký tự, hãy rút ngắn mẫu',
  'qua-nhieu-nguoi': 'Tối đa 1.000 người nhận mỗi chiến dịch',
  'sai-nguoi-nhan': 'Có người nhận không gửi được, hãy chọn lại',
  'khach-doi': 'Thông tin khách vừa thay đổi. Bấm lại để thử lần nữa',
  'da-doi': 'Chiến dịch vừa được sửa ở nơi khác, đã tải lại. Kiểm tra rồi bấm lại',
  'khong-sua-duoc': 'Trạng thái hiện tại không cho làm việc này',
  'can-xem-lai': 'Bản nháp đã đổi, đã tải lại. Hãy xem lại trước khi bắt đầu',
  'can-xac-nhan': 'Chiến dịch vừa sửa, hãy xem trước và bấm "Bắt đầu"',
  'dung-an-toan': PAUSE['dung-an-toan'],
  'da-xu-ly': 'Tin này đã được xử lý',
  'het-han': 'Đã quá hạn ngừng gửi, hãy đặt hạn mới',
  'mat-anh': 'Ảnh đã bị xoá, hãy chọn lại ảnh',
  'khong-co-muc': 'Không còn tin này trong chiến dịch',
}

export function refusalText(reason, details) {
  const text = REFUSALS[reason] ?? 'Không làm được, hãy tải lại trang'
  return details?.length ? `${text}: ${details.join(', ')}` : text
}

/** Lời từ chối của máy chủ, hoặc null khi lỗi khác (mạng, 500…). */
export const refusalOf = (error) => (error?.response?.status === 409 ? error.response.data?.data ?? null : null)

export function errorText(error) {
  const refusal = refusalOf(error)
  if (refusal) return refusalText(refusal.reason, refusal.details)
  if (!error?.response) return 'Mất kết nối với CRM, hãy bấm lại'
  if (error.response.status === 404) return 'Không tìm thấy chiến dịch này'
  if (error.response.status === 403) return 'Bạn không có quyền làm việc này'
  return refusalText(null)
}
