import { safeHttpUrl } from '../../../shared/utils/safeUrl'

const KINDS = ['image', 'sticker', 'video', 'audio', 'file', 'link', 'location']

export const ATTACHMENT_LABELS = {
  image: 'Hình ảnh', sticker: 'Nhãn dán', video: 'Video', audio: 'Tin thoại', file: 'Tệp', link: 'Liên kết', location: 'Vị trí', other: 'Tệp đính kèm',
}

const text = (value) => (typeof value === 'string' ? value.trim() : '')

const kindOf = (item) => {
  const type = text(item.type).toLowerCase()
  if (KINDS.includes(type)) return type
  if (item.image_data) return 'image'
  if (item.video_data) return 'video'
  const mime = text(item.mime_type).toLowerCase()
  const fromMime = ['image', 'video', 'audio'].find((kind) => mime.startsWith(`${kind}/`))
  return fromMime || (mime || item.file_url ? 'file' : 'other')
}

/**
 * Đọc `attachmentsJson` của một tin thành danh sách để vẽ. Nhận cả dạng Zalo (mảng có `payload`) và dạng Facebook
 * (`{ data: [{ image_data | video_data | file_url }] }`). Chỉ giữ địa chỉ http/https; dữ liệu hỏng thì coi như không có tệp.
 */
export function readAttachments(json) {
  if (!json) return []
  let root
  try { root = typeof json === 'string' ? JSON.parse(json) : json } catch { return [] }
  const items = Array.isArray(root) ? root : root?.data
  if (!Array.isArray(items)) return []
  return items.filter((item) => item && typeof item === 'object').map((item) => {
    const payload = item.payload && typeof item.payload === 'object' ? item.payload : {}
    const kind = kindOf(item)
    const url = safeHttpUrl(item.image_data?.url || item.video_data?.url || item.file_url || payload.url || item.url) || null
    const preview = safeHttpUrl(payload.thumbnail_url || item.image_data?.preview_url || item.video_data?.preview_url) || null
    return { kind, url, preview, title: text(payload.title) || text(item.name) }
  })
}
