// Cổng trang: gate.js, hook.js và bridge.js lấy từ gói đã dựng, chạy trong vm với trang giả.
import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { buildLocal } from '../build.mjs'

const out = mkdtempSync(join(tmpdir(), 'zalo-local-gate-'))
test.after(() => rmSync(out, { recursive: true, force: true }))
const { dir } = buildLocal(out)
const read = name => readFileSync(join(dir, name), 'utf8')
const KEY = Buffer.from('0123456789abcdef0123456789abcdef').toString('base64')
const NONCE = '00000000-0000-4000-8000-000000000001'
const pause = (ms = 5) => new Promise(resolve => setTimeout(resolve, ms))
const until = async (check, what) => { for (let i = 0; i < 300; i++) { const hit = check(); if (hit) return hit; await pause() } throw new Error(what) }

const makePage = ({ crmFirst = false, bridge = false } = {}) => {
  const doc = new EventTarget(), events = [], fetches = [], sent = [], listeners = []
  Object.assign(doc, { readyState: 'loading', title: '', querySelector: () => null, querySelectorAll: () => [] })
  doc.addEventListener('vni-local-zalo-event', event => events.push(JSON.parse(event.detail)))
  const Channel = class extends BroadcastChannel { constructor(name) { super(`${name}|${Math.random()}`); this.unref() } }
  const base = () => ({ document: doc, CustomEvent, Event, EventTarget, BroadcastChannel: Channel, crypto: globalThis.crypto, URL, URLSearchParams, TextEncoder, TextDecoder, Uint8Array, ArrayBuffer, Blob, FormData, atob, btoa, AbortController, Response, DecompressionStream,
    setTimeout: (fn, ms) => { const timer = setTimeout(fn, ms); timer.unref?.(); return timer }, clearTimeout, setInterval: () => 0, console, MutationObserver: class { observe() {} }, XMLHttpRequest: class { open() {} }, WebSocket: class {},
    performance: { now: () => performance.now(), timeOrigin: 1, getEntriesByType: () => [{ name: 'https://wpa.chat.zalo.me/api/login/getLoginInfo?imei=IMEI-1&zpw_ver=645&zpw_type=30' }] },
    fetch: (url, init) => { fetches.push({ url, init }); return Promise.reject(new Error('no fetch')) } })
  const page = base(); page.globalThis = page; vm.createContext(page)
  if (crmFirst) vm.runInContext("Object.defineProperty(globalThis, '__crmZaloReadHook', { value: true })", page)
  vm.runInContext(read('core.js'), page); vm.runInContext(read('gate.js'), page)
  const gate = vm.runInContext('ZaloPageGate', page)
  vm.runInContext(read('hook.js'), page)
  if (bridge) {
    const side = { ...base(), chrome: { runtime: { id: 'x', sendMessage: async message => { sent.push(message.data); return { ok: true } }, onMessage: { addListener: fn => listeners.push(fn) } } } }
    side.globalThis = side; vm.createContext(side); vm.runInContext(read('bridge.js'), side)
  }
  const feed = value => vm.runInContext(`JSON.parse(${JSON.stringify(JSON.stringify(value))})`, page)
  let n = 0
  return {
    doc, events, fetches, sent, gate, page,
    kinds: () => events.map(event => event.kind),
    load: () => { doc.readyState = 'complete'; doc.dispatchEvent(new Event('readystatechange')) },
    login: uid => feed({ data: { uid, zpw_enk: KEY, zpw_service_map_v3: { group_cloud_message: ['https://g.zalo.me/x'], group: ['https://g.zalo.me'], group_poll: ['https://gp.zalo.me'], friend: ['https://f.zalo.me'], profile: ['https://pr.zalo.me'], chat: ['https://c.zalo.me'], file: ['https://fl.zalo.me'] } } }),
    hide: ids => feed({ data: { pin: 'p', threads: ids.map(thread_id => ({ thread_id })) } }),
    run: async body => { const id = `c${++n}`; doc.dispatchEvent(new CustomEvent('vni-local-zalo-command', { detail: JSON.stringify({ id, ...body }) })); return until(() => events.find(event => event.kind === 'request-result' && event.id === id), 'không có kết quả') },
    ask: message => new Promise(resolve => listeners.forEach(fn => fn(message, {}, resolve))),
  }
}

test('giu toi khi tai xong', () => {
  const page = makePage()
  page.login('me'); page.hide(['999'])
  assert.deepEqual(page.events, [])
  assert.equal(page.gate.allow(), false)
  page.load()
  assert.deepEqual(page.kinds().filter(kind => ['account', 'hidden'].includes(kind)), ['account', 'hidden'])
  assert.equal(page.gate.allow(), true)
  page.hide(['999', '888'])
  assert.deepEqual(page.events.findLast(event => event.kind === 'hidden').ids.toSorted(), ['888', '999'])
})

test('co ban CRM thi bo het', async () => {
  const page = makePage({ crmFirst: true, bridge: true })
  page.login('me'); page.hide([]); page.load()
  const blocked = () => page.sent.lastIndexOf(page.sent.findLast(data => data.kind === 'page-blocked')) > page.sent.lastIndexOf(page.sent.findLast(data => data.kind === 'page-start'))
  await until(blocked, 'chưa báo chặn')
  await pause(30)
  assert.equal(page.sent[0].kind, 'page-start')
  assert.deepEqual([...new Set(page.sent.map(data => data.kind))], ['page-start', 'page-blocked'])
  const { docId } = page.sent[0]
  page.sent.length = 0
  assert.equal((await page.ask({ type: 'renew-doc', docId, after: 5 })).ok, true)
  await until(blocked, 'chưa báo chặn lại')
  await pause(30)
  assert.equal(page.sent[0].kind, 'page-start'); assert.notEqual(page.sent[0].docId, docId)
  assert.deepEqual([...new Set(page.sent.map(data => data.kind))], ['page-start', 'page-blocked'])
  assert.equal(page.fetches.length, 0)
})

test('ban CRM nap sau', async () => {
  const page = makePage()
  page.login('me'); page.hide([]); page.load()
  assert.equal((await page.run({ kind: 'prepare', task: 'group-history', nonce: NONCE, uid: 'me', groupId: '123', cursor: null, isOld: 0 })).reason, 'san-sang')
  page.doc.dispatchEvent(new CustomEvent('crm-zalo-bridge-ready'))
  assert.equal(page.gate.allow(), false)
  assert.equal(page.events.at(-1).kind, 'page-blocked')
  const fired = await page.run({ kind: 'fire', nonce: NONCE, ttlMs: 10000 })
  assert.deepEqual([fired.ok, fired.phase, fired.reason], [false, 'truoc-phat', 'hai-ban'])
  assert.equal(page.fetches.length, 0)
  const count = page.kinds().filter(kind => kind !== 'page-blocked' && kind !== 'request-result').length
  page.hide(['777'])
  assert.equal(page.kinds().filter(kind => kind !== 'page-blocked' && kind !== 'request-result').length, count)
})

test('chi co co cua ban CRM, khong co su kien nao, giua luc ma hoa thi cung khong goi', async () => {
  const page = makePage()
  page.login('me'); page.hide([]); page.load()
  assert.equal((await page.run({ kind: 'prepare', task: 'send-text', nonce: NONCE, uid: 'me' })).reason, 'san-sang')
  const answer = page.run({ kind: 'fire', nonce: NONCE, ttlMs: 10000, threadId: '555', isGroup: false, text: 'xin chào', clientId: '1800000000000' })
  vm.runInContext("Object.defineProperty(globalThis, '__crmZaloReadHook', { value: true })", page.page) // lệnh đã qua lần kiểm đầu, đang mã hoá
  const { phase, reason } = await answer
  assert.deepEqual([phase, reason, page.fetches.length], ['truoc-phat', 'hai-ban', 0])
})

test('day bo nho van giu tai khoan va chat an', () => {
  const page = makePage(), out = []
  const put = (kind, n) => page.gate.emit({ kind }, () => out.push(`${kind}${n}`))
  put('account', 0); put('hidden', 0)
  for (let n = 0; n < 2500; n++) put('messages', n)
  put('groups', 0)
  page.load()
  assert.equal(out.length + page.events.length, 2000) // gồm cả sự kiện của chính hook.js
  assert.deepEqual([out[0], out[1], out.at(-1), out.at(-2)], ['account0', 'hidden0', 'groups0', 'messages2499'])
})
