import { expect, it } from 'vitest'
import { expandQuickReply } from '../features/inbox/components/quickReplyText'

it('thay ba biến và mọi lần lặp bằng dữ liệu của hội thoại', () => {
  expect(expandQuickReply(
    'Chào {ten_khach}, {ten_nhan_vien} từ {ten_trang}.\nCảm ơn {ten_khach}!',
    { customerName: 'An', employeeName: 'Lan', channelName: 'Tuyển sinh' },
  )).toBe('Chào An, Lan từ Tuyển sinh.\nCảm ơn An!')
})

it('để rỗng biến thiếu dữ liệu và giữ nguyên biến lạ', () => {
  expect(expandQuickReply('{ten_khach}/{ten_nhan_vien}/{ten_trang}/{ma_lop}/{toString}', {
    employeeName: null,
  })).toBe('///{ma_lop}/{toString}')
})

it('không thay lần hai khi tên chứa cú pháp biến', () => {
  expect(expandQuickReply('{ten_khach} và {ten_trang}', {
    customerName: '{ten_trang}', channelName: 'Trang A',
  })).toBe('{ten_trang} và Trang A')
})
