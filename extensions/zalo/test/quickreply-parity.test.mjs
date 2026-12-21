import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { expandQuickReply, normalizeQuickReplySearch } from '../../../CrmApp/src/features/inbox/components/quickReplyText.js'
const core = createRequire(import.meta.url)('../core.js')
test('quick reply parity với CrmApp', () => {
  for (const text of ['{ten_khach} {ten_nhan_vien} {ten_trang}', '{ten_khach} {ten_trang}', '{abc}', '{{ten_khach}}', '', 'không biến']) assert.equal(core.expandQuickReply(text, { customerName: 'Lan', employeeName: 'An' }), expandQuickReply(text, { customerName: 'Lan', employeeName: 'An' }))
  for (const text of ['Đặt Lịch', 'Ưu đãi', '']) assert.equal(core.normalizeQuickReplySearch(text), normalizeQuickReplySearch(text))
})
