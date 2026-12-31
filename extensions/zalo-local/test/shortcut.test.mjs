// Phần tính toán của gõ tắt: mã đang gõ, gợi ý, so chữ đã điền.
import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'

const context = vm.createContext({})
vm.runInContext(readFileSync(new URL('../shortcut-core.js', import.meta.url), 'utf8'), context)
const { codeOf, suggest, sameText } = context.ZaloShortcut
const plain = value => JSON.parse(JSON.stringify(value))

test('bo go tieng Viet van khop ma', () => {
  for (const [typed, code] of [['/hôcphi', 'hocphi'], ['/HP', 'hp'], ['/đk1', 'dk1'], ['/hộc', 'hoc'], ['/hp\n', 'hp'], ['/', '']]) assert.equal(codeOf(typed), code, typed)
  assert.equal(codeOf('/hộc'.normalize('NFD')), 'hoc')
})

test('chi khi bat dau bang gach cheo', () => {
  for (const typed of ['xin /hp', '/hp nhé', 'hp', '', ' /hp', '/hp ', '//hp', '/hp\nxin', `/${'a'.repeat(21)}`, null, undefined]) assert.equal(codeOf(typed), null, String(typed))
})

test('toi da 8 dong', () => {
  const items = Array.from({ length: 12 }, (_, i) => ({ id: String(i), code: `hp${String.fromCharCode(108 - i)}`, title: 'x' }))
  assert.deepEqual(plain(suggest(items, 'hp')).map(item => item.code), ['hpa', 'hpb', 'hpc', 'hpd', 'hpe', 'hpf', 'hpg', 'hph'])
  const mixed = ['ahp', 'hp2', 'xhp', 'hp'].map(code => ({ id: code, code, title: 'x' }))
  assert.deepEqual(plain(suggest(mixed, 'hp')).map(item => item.code), ['hp', 'hp2', 'ahp', 'xhp'])
  assert.deepEqual(plain(suggest(mixed, 'zz')), [])
})

test('so chu da dien', () => {
  assert.ok(sameText('Chào\u00a0bạn\r\nHọc phí\n', 'Chào bạn\nHọc phí'))
  assert.ok(sameText('Chào bạn\n\n\nHọc phí', 'Chào bạn\n\nHọc phí'), 'dòng trống trong ô nhiều dòng')
  assert.ok(!sameText('/hp', 'Chào bạn'))
  assert.ok(!sameText('Chào bạnHọc phí', 'Chào bạn\nHọc phí'))
})
