'use strict'
const core = globalThis.ZaloExtensionCore
const root = document.getElementById('panel')
const current = { tabId: null, seq: null }
let loadId = 0
const param = new URLSearchParams(location.search).get('tab')
const pinned = param !== null && /^\d+$/.test(param) && Number.isSafeInteger(Number(param)) ? Number(param) : null
const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = String(text); if (cls) e.className = cls; parent.append(e); return e }
const button = (parent, label, action) => { const b = node('button', label, parent); b.type = 'button'; b.addEventListener('click', action); return b }
const section = (title) => { const s = node('section', null, root); if (title) node('h2', title, s); return s }
const send = async (type, extra = {}) => {
  const tabId = current.tabId, seq = current.seq
  if (tabId == null || seq == null) return null
  let r
  try { r = await chrome.runtime.sendMessage({ type, tabId, seq, ...extra }) } catch { return null }
  if (tabId !== current.tabId || seq !== current.seq || r?.tabId !== tabId) return null
  if (r.error === 'stale' || r.error === 'not-found' || r.show === 'reload' || r.seq !== seq) { load(); return null }
  if (r.error === 'need-crm') { load(); return null }
  return r
}
const clear = () => { current.seq = null; root.replaceChildren(); root.textContent = 'Đang tải…' }
async function load() {
  const id = ++loadId; clear()
  if (current.tabId == null) { root.textContent = 'Bấm vào một chat cá nhân trong Zalo để xem khách.'; return }
  let r
  try { r = await chrome.runtime.sendMessage({ type: 'panel-view', tabId: current.tabId }) } catch { if (id === loadId) root.textContent = 'Không thể tải thông tin.'; return }
  if (id !== loadId || r?.tabId !== current.tabId) return
  if (r.show === 'reload' || r.error === 'stale') { load(); return }
  current.seq = r.seq; root.replaceChildren()
  if (r.zaloName) node('p', `Chat Zalo: ${r.zaloName}`, root, 'muted')
  const messages = { 'not-paired': 'Tiện ích chưa kết nối CRM.', 'no-chat': 'Bấm vào một chat cá nhân trong Zalo để xem khách.', blocked: 'Không hiện cho chat này', 'need-crm': 'Mở CRM và đăng nhập để xem thông tin khách' }
  if (messages[r.show]) { const s = section(); node('p', messages[r.show], s); if (r.show === 'need-crm') button(s, 'Mở CRM', () => send('panel-open-crm')); return }
  if (r.error === 'not-found') { const s = section(); node('p', 'Chưa có trong CRM', s); button(s, 'Mở CRM', () => send('panel-open-crm')); return }
  const data = r.data || {}
  if (data.kind === 'notFound') { const s = section(); node('p', 'Chưa có trong CRM', s); button(s, 'Mở CRM', () => send('panel-open-crm')) }
  if (data.kind === 'customer' && data.customer) renderCustomer(data)
  if (['group', 'notFound', 'customer'].includes(data.kind)) renderReplies(data)
  else if (!data.kind) node('p', 'Không thể tải thông tin.', root)
}
function renderCustomer(data) {
  const c = data.customer, s = section('Khách CRM')
  node('p', c.displayName || '', s); if (c.phoneE164) node('p', c.phoneE164, s)
  button(s, '↗ Mở trong CRM', () => send('panel-open-crm', { customerId: c.id }))
  const tags = node('div', null, s); node('span', 'Thẻ: ', tags)
  for (const tag of c.tags || []) { const chip = node('span', tag.name, tags, 'chip'); if (data.canWrite) button(chip, '×', async () => { const r = await send('panel-tag', { customerId: c.id, tagId: tag.id, on: false }); if (r?.ok) load() }) }
  if (data.canWrite) button(tags, '+', async () => {
    const r = await send('panel-tags'); if (!r?.ok) return
    const select = node('select', null, tags); node('option', 'Chọn thẻ', select).value = ''
    for (const tag of r.data || []) { const o = node('option', tag.name, select); o.value = tag.id }
    select.addEventListener('change', async () => { if (select.value) { const result = await send('panel-tag', { customerId: c.id, tagId: select.value, on: true }); if (result?.ok) load() } })
  })
  const notes = section('Ghi chú')
  if (data.canWrite) { const label = node('label', `Ghi chú cho ${c.displayName || ''}`, notes); const input = node('textarea', null, label); input.maxLength = 4000; button(notes, 'Lưu', async () => { const body = input.value.trim(); if (!body) return; const r = await send('panel-note', { customerId: c.id, body }); if (r?.ok) load() }) }
  const line = (item) => typeof item === 'string' ? item : [item.createdAt, item.authorName, item.body || item.content || item.title || item.description].filter(Boolean).join(' · ')
  for (const item of (data.notes || []).slice(0, 5)) node('p', line(item), notes)
  const history = section('Lịch sử'); for (const item of (data.timeline || []).slice(0, 10)) node('p', line(item), history)
  const reminders = section('Nhắc việc'); for (const item of data.reminders || []) node('p', line(item), reminders)
}
async function renderReplies(data) {
  const s = section('Tin mẫu'), input = node('input', null, s); input.type = 'search'; input.placeholder = 'Tìm tin mẫu'
  const list = node('div', null, s), status = node('p', '', s, 'muted')
  const r = await send('panel-quick-replies'); if (!r?.ok) return
  const draw = () => { list.replaceChildren(); const q = core.normalizeQuickReplySearch(input.value)
    for (const reply of r.data || []) { if (!core.normalizeQuickReplySearch([reply.title, reply.shortcut, reply.content].join(' ')).includes(q)) continue
      const row = node('div', null, list, 'reply'); node('p', reply.title || reply.shortcut || '', row); node('p', reply.content || '', row)
      button(row, 'Chép', async () => { try { await navigator.clipboard.writeText(core.expandQuickReply(reply.content || '', { customerName: data.customer?.displayName || '', employeeName: data.staffName, channelName: data.channelName })); if (s.isConnected) status.textContent = 'Đã chép, dán vào Zalo để gửi' } catch { if (s.isConnected) status.textContent = 'Không thể chép tin mẫu.' } })
    }
  }; input.addEventListener('input', draw); draw()
}
chrome.runtime.onMessage.addListener(message => { if (message?.type === 'panel-changed' && message.tabId === current.tabId) load() })
chrome.tabs.onActivated.addListener(info => { if (pinned !== null) return; current.tabId = info.tabId; load() })
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') load() })
;(async () => { if (pinned !== null) current.tabId = pinned; else { const id = loadId; const [tab] = await chrome.tabs.query({ active: true, currentWindow: true }); if (id !== loadId) return; current.tabId = tab?.id ?? null } load() })()
