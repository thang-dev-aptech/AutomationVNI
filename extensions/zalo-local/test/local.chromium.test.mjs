// Bản độc lập trong Chromium thật với Zalo giả trên 127.0.0.1. Không có CRM nào.
import test from 'node:test'
import assert from 'node:assert/strict'
import { createWorld, delay, makeGroupHistory } from '../../zalo/test/world.mjs'

const GROUPS = { 1001: 'Nhóm A', 1002: 'Nhóm B' }
/** Mở thế giới bản độc lập, mặc định đã bấm Bắt đầu và có hai nhóm trong danh sách chat. */
const local = async (t, { begin = true, groups = GROUPS, setup, ...options } = {}) => {
  const w = await createWorld({ variant: 'local', ...options })
  t.after(w.close)
  w.zalo.groupNames = { ...groups }
  setup?.(w)
  await w.launch()
  if (begin) {
    await w.begin()
    await w.touchGroups(Object.keys(groups))
    await w.waitFor(async () => (await w.rows('chats')).filter(chat => chat.selected).length >= Object.keys(groups).length, 'chưa có đủ chat trong kho')
  }
  return w
}
const person = (uid, name, text, extra = {}) => ({ msgId: String(Date.now()) + Math.floor(Math.random() * 1000), uidFrom: uid, idTo: '0', dName: name, ts: String(Date.now()), msgType: 'webchat', content: text, ...extra })
/** Tin cá nhân tới qua JSON.parse của trang, như tin nhóm của world.mjs. */
const personal = (w, rows) => w.run(w.zaloTab, `JSON.parse(JSON.stringify({ msgs: ${JSON.stringify(rows)} })); 1`)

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
