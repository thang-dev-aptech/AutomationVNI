import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'

const read = path => readFileSync(new URL(path, import.meta.url), 'utf8')
const context = vm.createContext({})
vm.runInContext(read('../panel-profile.js'), context)
const { say } = context.ZaloPanelProfile
/** Chuỗi trong nháy đơn có chữ CRM, bỏ dòng chú thích. */
const phrases = path => read(path).split('\n').filter(line => !/^\s*(?:\/\/|\*|\/\*)/.test(line)).flatMap(line => [...line.replace(/\s\/\/ .*/, '').matchAll(/'((?:[^'\\]|\\.)*CRM(?:[^'\\]|\\.)*)'/g)].map(match => match[1].replaceAll('\\n', '\n')))
// Không hiện ở bản này: thẻ "Đưa bạn bè lên CRM" (`people: false`). Câu "hai bản" phải gọi tên cả hai.
// Mục đầu: đoạn nằm giữa hai chuỗi, là câu ghép `…`, thử riêng bên dưới.
const SKIP = [/^, `/, /^Để nhân viên tìm/, /Inbox của CRM/, /^Đưa bạn bè/, /^Đang chờ xoá trên CRM$/, /cả bản CRM và bản độc lập/]

test('khong con chu CRM: moi cau cua bang ben deu co cau thay', () => {
  const left = ['../../zalo/panel.js', '../../zalo/panel-home.js', '../../zalo/panel-members.js', '../../zalo/panel-friends.js', '../../zalo/core.js']
    .flatMap(phrases).filter(text => !SKIP.some(skip => skip.test(text)) && say(text).includes('CRM'))
  assert.deepEqual([...new Set(left)], [])
  for (const text of ['Đang gửi 12 tin lên CRM', 'Đang gửi tin lên CRM', 'Đang gửi danh sách chat lên CRM · 3 tin chờ gửi', 'Đang chờ: CRM chưa trả lời. Hãy thử lại sau.', 'CRM chưa trả lời. Hãy thử lại sau. Bấm Tiếp tục để lấy nốt.', 'Tin cá nhân: Chưa kết nối CRM.', '3 chat chưa có tên nên CRM chưa hiện khi chưa có tin. Cuộn chậm danh sách chat trong Zalo từ trên xuống để lấy tên và ảnh.']) assert.ok(!say(text).includes('CRM'), text)
})
test('du lieu cua nguoi dung khong bi doi chu', () => {
  for (const text of ['Khách hỏi giá phần mềm CRM', 'Anh Nam CRM', 'Ghi chú cho Chị CRM', 'Đang chờ: báo giá CRM', 'CRM']) assert.equal(say(text), text)
})
