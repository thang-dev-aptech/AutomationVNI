// Phần đo trên Zalo thật: chỉ có số đếm được rời trang, và phần nền dựng lại từng trường.
import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'

const source = name => readFileSync(new URL(`../${name}`, import.meta.url), 'utf8')
const plain = value => JSON.parse(JSON.stringify(value))
/** Trang giả: chạy hẹn giờ ngay khi được hỏi, và phát được mục tài nguyên. */
const pageWorld = () => {
  const sent = [], timers = []; let entries
  const context = vm.createContext({
    URL, setTimeout: fn => timers.push(fn), CustomEvent: class { constructor(type, { detail }) { this.type = type; this.detail = detail } },
    document: { dispatchEvent: event => sent.push(event) },
    PerformanceObserver: class { constructor(fn) { entries = names => fn({ getEntries: () => names.map(name => ({ name })) }) } observe() {} },
  })
  const native = vm.runInContext('JSON.parse', context)
  vm.runInContext(source('measure.js'), context)
  return { context, native, parse: text => vm.runInContext('JSON', context).parse(text), entries: names => entries(names), last: () => { for (const run of timers.splice(0)) run(); return sent.at(-1) } }
}
const background = () => { const context = vm.createContext({ ZaloLocal: {} }); vm.runInContext(source('measured.js'), context); return context.ZaloLocal }
const EMPTY = { oSoanTin: { the: null, contenteditable: null, soLanThay: 0, soLanKhongNhan: 0 }, banBe: { tong: 0, coDob: 0, coSdob: 0, kieuDob: { number: 0, string: 0, khac: 0 } }, tinDen: { tong: 0, coCliMsgId: 0 }, camXuc: { duongDan: [], soLan: 0 } }

test('chi dem khong giu gi', () => {
  const w = pageWorld()
  w.parse(JSON.stringify({ error_code: 0, data: [
    { userId: 'DAU-MA-1', displayName: 'DAU-TEN', phoneNumber: 'DAU-SO', dob: 946684800, sdob: '01/01/2000' },
    { userId: 'DAU-MA-2', zaloName: 'DAU-TEN', dob: 0, sdob: '' }, { userId: 'DAU-MA-3', zaloName: 'DAU-TEN', dob: '2000' }] }))
  w.parse(JSON.stringify({ data: { msgs: [{ msgId: 'DAU-TIN', uidFrom: 'DAU-MA-1', content: 'DAU-NOI-DUNG', cliMsgId: 'DAU-CLI' }, { msgId: 'x', uidFrom: '0', content: 'DAU' }], groupMsgs: [{ msgId: 'y', uidFrom: 'DAU-MA-2' }] } }))
  w.entries(['https://tt-x.example/api/message/reaction?params=DAU-THAM-SO', 'https://tt-x.example/api/DAU123/reaction', 'https://tt-x.example/api/message/sms'])
  const event = w.last()
  assert.equal(event.type, 'vni-local-zalo-measure'); assert.ok(!event.detail.includes('DAU'), event.detail)
  assert.deepEqual(plain(background().cleanMeasure(JSON.parse(event.detail))), { ...EMPTY,
    banBe: { tong: 3, coDob: 2, coSdob: 1, kieuDob: { number: 1, string: 1, khac: 0 } }, tinDen: { tong: 2, coCliMsgId: 1 }, camXuc: { duongDan: ['/api/message/reaction'], soLan: 2 } })
})

test('gia tri la bi bo', () => {
  const { cleanMeasure } = background()
  for (const input of [undefined, null, 'DAU', 7, [], {}]) assert.deepEqual(plain(cleanMeasure(input)), EMPTY)
  const out = plain(cleanMeasure({ DAU: 'DAU', oSoanTin: { the: 'DAU', contenteditable: 'DAU', soLanThay: -1, soLanKhongNhan: 1.5, DAU: 1 }, banBe: { tong: 'DAU', kieuDob: { DAU: 1, number: '1' } }, tinDen: 'DAU',
    camXuc: { duongDan: ['/api/DAU', 'DAU', '/api/a1', 5, '/api/group/reaction', '/api/group/reaction', `/api/${'a'.repeat(41)}`], soLan: Infinity } }))
  assert.deepEqual(out, { ...EMPTY, camXuc: { duongDan: ['/api/group/reaction'], soLan: 0 } })
})

test('JSON.parse giu nguyen ket qua va loi', () => {
  const { context, native, parse } = pageWorld()
  for (const text of ['null', '1', '"x"', '[]', '[null,1]', '{"data":{"data":{"msgs":[null,5,{}]}}}', '{"msgs":[null]}']) assert.deepEqual(plain(parse(text)), JSON.parse(text))
  assert.deepEqual(plain(vm.runInContext('JSON.parse(\'{"a":1}\', (key, value) => key === "a" ? 2 : value)', context)), { a: 2 })
  assert.equal(vm.runInContext('JSON.parse', context).length, native.length)
  assert.throws(() => parse('{hỏng'), error => error.name === 'SyntaxError')
})
