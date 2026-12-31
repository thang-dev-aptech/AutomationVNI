import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'

const read = name => readFileSync(new URL(`../${name}`, import.meta.url), 'utf8')
const port = (globals = {}) => { const context = vm.createContext({ ...globals }); vm.runInContext(read('crm-port.js'), context); return context.ZaloCrmPort }

test('background chi goi mang qua cong', () => {
  for (const name of ['background.js', 'send.js']) {
    const direct = read(name).split('\n').filter(line => !line.trim().startsWith('//') && !line.trim().startsWith('*') && /(?<![.\w])fetch\(/.test(line))
    assert.deepEqual(direct, [], name)
  }
  assert.equal(read('background.js').split('ZaloCrmPort.fetch(').length - 1, 5)
})

test('cong CRM chuyen nguyen tham so', async () => {
  const calls = [], answer = {}
  const crm = port({ fetch: (...args) => { calls.push(args); return answer } })
  const init = { method: 'POST' }
  assert.equal(await crm.fetch('https://a.vn/api', init), answer)
  assert.equal(calls.length, 1)
  assert.equal(calls[0].length, 2)
  assert.equal(calls[0][0], 'https://a.vn/api')
  assert.equal(calls[0][1], init)
  assert.equal(crm.pageUrl('https://a.vn', '/customers'), 'https://a.vn/customers')
  assert.equal(crm.pageUrl('https://a.vn', ''), 'https://a.vn')
})

test('cong CRM khong doi gi trong phan nen', async () => {
  const crm = port(), state = { pairedUid: '1' }, seen = []
  assert.equal(await crm.visible(state, false), state)
  assert.equal(await crm.accepts('1', true), true)
  assert.equal(crm.replays('1', '2'), true)
  assert.equal(await crm.session(state), '')
  assert.equal(crm.page({ type: 'local' }, {}), undefined)
  assert.equal(crm.tab({ type: 'x' }, {}, {}), undefined)
  crm.start({ connectFlow: () => seen.push('start') }, '1')
  crm.stop({ disconnect: () => seen.push('stop') }, '1')
  assert.deepEqual(seen, ['start', 'stop'])
  assert.deepEqual([...crm.pages], ['inbox', 'customers'])
})
