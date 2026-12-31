// Bản độc lập trong Chromium thật với Zalo giả trên 127.0.0.1. Không có CRM nào.
import test from 'node:test'
import assert from 'node:assert/strict'
import { delay, local, person, personal } from './local-world.mjs'

test('goi dung duoc va chay duoc', { timeout: 90000 }, async t => {
  const w = await local(t, { begin: false })
  assert.equal(await w.run(w.sw, '!!(globalThis.ZaloExtensionCore && globalThis.ZaloCrmPort && globalThis.ZaloCrmOrigins && globalThis.ZaloLocal)'), true)
  const panel = await w.target('about:blank'), errors = []
  await w.call('Runtime.enable', {}, panel)
  const seen = w.cdp.onmessage
  w.cdp.onmessage = event => { const data = JSON.parse(event.data); if (data.method === 'Runtime.exceptionThrown') errors.push(data.params.exceptionDetails.exception?.description); seen(event) }
  await w.call('Page.navigate', { url: `chrome-extension://${w.extId}/panel.html` }, panel)
  await delay(2000)
  assert.deepEqual(errors, [])
  assert.ok((await w.run(panel, 'document.body.innerText')).length > 0)
})

test('bat dau khong can CRM', { timeout: 120000 }, async t => {
  const w = await local(t)
  await personal(w, [person('khach-1', 'Khách Một', 'xin chào')])
  await w.waitFor(async () => (await w.rows('customers')).some(row => row.threadId === 'khach-1'), 'chưa có khách từ chat cá nhân')
  await w.waitFor(async () => (await w.rows('messages')).some(row => row.text === 'xin chào'), 'chưa có tin trong kho')
  assert.equal(w.crm.log.length, 0)
})
