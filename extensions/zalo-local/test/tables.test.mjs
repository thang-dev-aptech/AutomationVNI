import test from 'node:test'
import assert from 'node:assert/strict'
import '../tables.js'
import '../../zalo/sheet.js'

const T = globalThis.ZaloTables
test('ngay sinh nhieu dang', () => {
  assert.deepEqual(T.parseBirthday('5/3'), { day: 5, month: 3, year: null })
  for (const [text, numeric] of [['05/03/1990'], ['5-3-1990'], ['5.3.1990'], ['1990-03-05'], ['32937', true]]) assert.deepEqual(T.parseBirthday(text, numeric), { day: 5, month: 3, year: 1990 }, text)
  assert.deepEqual(T.parseBirthday('29/02'), { day: 29, month: 2, year: null })
  for (const text of ['31/02', '29/02/2023', '13/13', '0/5', 'abc', '', '5/3/90']) assert.equal(T.parseBirthday(text), null, text)
})
test('so mat so 0', () => {
  for (const text of ['912345678', '0912 345 678', '84912345678', '+84 912.345.678', "'+84912345678"]) assert.equal(T.parsePhone(text), '+84912345678', text)
  for (const text of ['123', '', 'abc', '0112345678', '09123456789']) assert.equal(T.parsePhone(text), null, text)
})
test('cong thuc trong o', () => {
  assert.equal(T.toCsv([['=1+1', '-5', 'a,b', 'nói "ừ"']]), '\ufeff\'=1+1,\'-5,"a,b","nói ""ừ"""\r\n')
})
test('xuat roi nhap lai giong nhau', async () => {
  const rows = [
    { name: 'Nguyễn "Bé" An, Hà Nội', phone: '+84912345678', tags: ['Học viên', 'a, b'], note: 'dòng 1\n=dòng 2', birthday: { day: 5, month: 3, year: 1990 }, createdAt: Date.UTC(2026, 11, 31) },
    { name: '=HYPERLINK("x")', phone: '+84987654321', tags: [], note: '', birthday: { day: 29, month: 2, year: null }, createdAt: Date.UTC(2026, 0, 1) },
  ]
  const sheet = await globalThis.ZaloSheet.readSheet(new TextEncoder().encode(T.toCsv(T.customerTable(rows))), 'khach.csv')
  const back = T.importRows(sheet, T.guessColumns(sheet.rows[0].cells))
  assert.deepEqual(back.map(({ line: _line, phone, ...row }) => ({ ...row, phone: T.parsePhone(phone) })), rows.map(({ createdAt: _at, ...row }) => row))
})
test('ngay sinh doc khong duoc thi bao dung dong', () => {
  const cell = text => ({ text, numeric: false }), sheet = { rows: [{ line: 1, cells: [cell('SĐT'), cell('Ngày sinh')] }, { line: 2, cells: [cell('0912345678'), cell('31/02')] }, { line: 5, cells: [cell('0912345679')] }] }
  assert.deepEqual(T.importRows(sheet, T.guessColumns(sheet.rows[0].cells)).map(({ line, birthday }) => [line, birthday]), [[2, false], [5, null]])
})
