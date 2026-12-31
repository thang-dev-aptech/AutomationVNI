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

test('o chuc nang cua ban CRM giu nguyen', () => {
  const context = vm.createContext({})
  vm.runInContext(read('panel-profile.js'), context)
  const profile = context.ZaloPanelProfile
  const ids = state => profile.groups({ state, view: null, blocked: true, subs: {} }).flatMap(([, items]) => [...items].map(item => item[2]))
  const usual = 'customer,tags,notes,history,friends,members,replies,inbox,customers,disabled,chat,old,names,hidden,connect,report,disconnect'
  assert.equal(ids({}).join(), usual)
  assert.equal(ids({ halt: { reason: 'x' } }).join(), usual.replace(',disconnect', ',halt,disconnect'))
  assert.equal([...profile.bar({})].map(item => item[2]).join(), 'open-crm,refresh')
  assert.equal(profile.notice({}), null)
  assert.equal(profile.say, null)
})
