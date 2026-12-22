import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { readFileSync } from 'node:fs'
import { crc32, deflateRawSync } from 'node:zlib'
const require = createRequire(import.meta.url)
const sheet = require('../sheet.js')
const fixture = name => readFileSync(new URL(`./fixtures/${name}`, import.meta.url))
const bytes = text => new TextEncoder().encode(text)
const fail = (data, name, code) => assert.rejects(sheet.readSheet(data, name), { message: code })
// Zip không nén.
function xlsxWith(parts) {
  const all = {
    'xl/workbook.xml': '<workbook><sheets><sheet name="A" sheetId="1" r:id="rId1"/></sheets></workbook>',
    'xl/_rels/workbook.xml.rels': '<Relationships><Relationship Id="rId1" Target="worksheets/sheet1.xml"/></Relationships>',
    ...parts,
  }
  const locals = [], centrals = []; let offset = 0
  for (const [path, text] of Object.entries(all)) {
    const name = Buffer.from(path), body = Buffer.from(text), local = Buffer.alloc(30), central = Buffer.alloc(46)
    local.writeUInt32LE(0x04034b50); local.writeUInt32LE(body.length, 18); local.writeUInt32LE(body.length, 22); local.writeUInt16LE(name.length, 26)
    central.writeUInt32LE(0x02014b50); central.writeUInt32LE(crc32(body), 16); central.writeUInt32LE(body.length, 20); central.writeUInt32LE(body.length, 24); central.writeUInt16LE(name.length, 28); central.writeUInt32LE(offset, 42)
    locals.push(local, name, body); centrals.push(central, name); offset += 30 + name.length + body.length
  }
  const directory = Buffer.concat(centrals), end = Buffer.alloc(22), count = Object.keys(all).length
  end.writeUInt32LE(0x06054b50); end.writeUInt16LE(count, 8); end.writeUInt16LE(count, 10); end.writeUInt32LE(directory.length, 12); end.writeUInt32LE(offset, 16)
  return Buffer.concat([...locals, directory, end])
}

test('AC1: Excel giữ dạng chữ, khôi phục số và số dòng', async () => {
  const data = await sheet.readSheet(fixture('khach.xlsx'), 'khach.xlsx')
  const rows = sheet.toRows(data, sheet.guessColumns(data.rows[0].cells))
  assert.deepEqual(rows.map(r => r.phone), ['0901234567', '0901234567', '+84 901.234.567', '02838123456', '0901234567'])
  assert.deepEqual(rows.map(r => r.line), [2, 3, 5, 6, 7])
})
test('CSV BOM, dấu chấm phẩy, xuống dòng trong ô và số khoa học giữ nguyên', async () => {
  const data = await sheet.readSheet(bytes('\ufeff' + fixture('khach.csv').toString()), 'khach.csv')
  assert.deepEqual(sheet.toRows(data, sheet.guessColumns(data.rows[0].cells)), [{ line: 2, name: 'An', phone: '9.01E+08', note: 'dòng một\ndòng hai' }])
})
test('giới hạn và định dạng không hỗ trợ', async () => {
  await fail(bytes('phone\n' + '1\n'.repeat(1001)), 'a.csv', 'qua-nhieu-dong')
  await fail(new Uint8Array(2 * 1024 * 1024 + 1), 'a.csv', 'qua-lon')
  await fail(bytes('x'), 'a.xls', 'khong-doc-duoc')
  await fail(bytes(''), 'a.csv', 'trong')
  const encrypted = Buffer.from(fixture('khach.xlsx')); encrypted.writeUInt16LE(encrypted.readUInt16LE(6) | 1, 6)
  await fail(encrypted, 'a.xlsx', 'khong-doc-duoc')
})
test('zip bung quá 20 MB bị từ chối', async () => {
  const content = Buffer.alloc(20 * 1024 * 1024 + 1, 65), compressed = deflateRawSync(content)
  const name = Buffer.from('xl/workbook.xml'), local = Buffer.alloc(30), central = Buffer.alloc(46), end = Buffer.alloc(22)
  local.writeUInt32LE(0x04034b50); local.writeUInt16LE(8, 8); local.writeUInt32LE(compressed.length, 18); local.writeUInt32LE(content.length, 22); local.writeUInt16LE(name.length, 26)
  central.writeUInt32LE(0x02014b50); central.writeUInt16LE(8, 10); central.writeUInt32LE(compressed.length, 20); central.writeUInt32LE(content.length, 24); central.writeUInt16LE(name.length, 28)
  end.writeUInt32LE(0x06054b50); end.writeUInt16LE(1, 8); end.writeUInt16LE(1, 10); end.writeUInt32LE(central.length + name.length, 12); end.writeUInt32LE(local.length + name.length + compressed.length, 16)
  await fail(Buffer.concat([local, name, compressed, central, name, end]), 'a.xlsx', 'qua-lon')
})
test('chuỗi rỗng dạng thẻ tự đóng không làm lệch hàng, bỏ phần phiên âm', async () => {
  const data = await sheet.readSheet(xlsxWith({
    'xl/sharedStrings.xml': '<sst><si><t>tên</t></si><si><t>phone</t></si><si/><si ><t xml:space="preserve"/></si><si><r><t xml:space="preserve"/></r><r><t>Lan</t></r><rPh sb="0" eb="1"><t>x</t></rPh></si><si><t>0901234567</t></si></sst>',
    'xl/worksheets/sheet1.xml': '<worksheet><sheetData><row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row><row r="2"><c r="A2" t="s"><v>4</v></c><c r="B2" t="s"><v>5</v></c></row><row r="3"><c r="A3" t="s"><v>2</v></c><c r="B3" t="s"><v>5</v></c></row></sheetData></worksheet>',
  }), 'a.xlsx')
  assert.deepEqual(sheet.toRows(data, { name: 0, phone: 1, note: -1 }).map(r => [r.name, r.phone]), [['Lan', '0901234567'], ['0901234567', '0901234567']])
})
test('tệp do thư viện ClosedXML lưu: rich text, số mất số 0, dòng trống, công thức', async () => {
  const data = await sheet.readSheet(fixture('khach-closedxml.xlsx'), 'khach-closedxml.xlsx')
  assert.deepEqual(sheet.toRows(data, sheet.guessColumns(data.rows[0].cells)), [
    { line: 2, name: 'Lan & <An>', phone: '0901234567', note: 'dòng một\ndòng hai' },
    { line: 3, name: '0901234568', phone: '0901234568', note: '' },
    { line: 5, name: 'Bình Minh', phone: '+84 901.234.569', note: '' },
    { line: 6, name: 'Công thức', phone: '0901234570', note: '' },
  ])
})
test('CSV: số dòng theo hàng Excel khi ô có xuống dòng, dòng trống đầu tệp vẫn nhận đúng dấu phân cách', async () => {
  const read = async text => { const data = await sheet.readSheet(bytes(text), 'a.csv'); return sheet.toRows(data, sheet.guessColumns(data.rows[0].cells)).map(r => [r.line, r.name, r.phone]) }
  assert.deepEqual(await read('tên,sđt,ghi chú\r\nAn,0901234567,"một\r\nhai"\r\n\r\nBình,09,\r\n'), [[2, 'An', '0901234567'], [4, 'Bình', '09']])
  assert.deepEqual(await read('\n \nTên;SĐT\nAn;0901234567'), [[4, 'An', '0901234567']])
})
test('tệp hỏng một ký tự (sai CRC) bị từ chối, không trả số sai', async () => {
  const data = xlsxWith({ 'xl/worksheets/sheet1.xml': '<worksheet><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>0901234567</t></is></c></row></sheetData></worksheet>' })
  assert.equal((await sheet.readSheet(data, 'a.xlsx')).rows[0].cells[0].text, '0901234567')
  data[data.indexOf('0901234567') + 9] ^= 1
  await fail(data, 'a.xlsx', 'khong-doc-duoc')
})
test('ô số nguyên viết kèm .0 hoặc số mũ dư số 0 vẫn khôi phục số 0 đầu', async () => {
  const cells = ['901234567.0', '9.012345670E8', '901234567.5'].map((v, i) => `<row r="${i + 2}"><c r="A${i + 2}"><v>${v}</v></c></row>`).join('')
  const data = await sheet.readSheet(xlsxWith({ 'xl/worksheets/sheet1.xml': `<worksheet><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>sđt</t></is></c></row>${cells}</sheetData></worksheet>` }), 'a.xlsx')
  assert.deepEqual(sheet.toRows(data, { name: -1, phone: 0, note: -1 }).map(r => r.phone), ['0901234567', '0901234567', '901234567.5'])
})
test('CSV: chọn dấu phân cách tách được cột số điện thoại, bằng nhau thì ưu tiên chấm phẩy', async () => {
  const read = async text => (await sheet.readSheet(bytes(text), 'a.csv')).rows.map(r => r.cells.map(c => c.text))
  assert.deepEqual(await read('Tên;SĐT;Địa chỉ (xã, huyện, tỉnh, nước)\nAn;0901234567;Hà Nội'), [['Tên', 'SĐT', 'Địa chỉ (xã, huyện, tỉnh, nước)'], ['An', '0901234567', 'Hà Nội']])
  assert.deepEqual(await read('Tên,SĐT,Lớp (A;B;C;D)\nAn,0901234567,A'), [['Tên', 'SĐT', 'Lớp (A;B;C;D)'], ['An', '0901234567', 'A']])
  assert.deepEqual(await read('Người;Số máy (di động, bàn)\nAn;0901234567'), [['Người', 'Số máy (di động, bàn)'], ['An', '0901234567']])
  assert.deepEqual(await read('Tên;SĐT\nAn;"0901234567"'), [['Tên', 'SĐT'], ['An', '0901234567']])
  assert.deepEqual(await read('Khách hàng; đơn vị,Di động\n"An, công ty A",0901234567'), [['Khách hàng; đơn vị', 'Di động'], ['An, công ty A', '0901234567']])
  for (const [a, b] of [[';', ','], [',', ';']]) assert.deepEqual(await read(`Khách${a} đơn vị${b}Di động\nAn${b}0901234567\nBình${b}0987654321`), [[`Khách${a} đơn vị`, 'Di động'], ['An', '0901234567'], ['Bình', '0987654321']])
})
