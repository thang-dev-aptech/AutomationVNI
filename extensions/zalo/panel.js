'use strict'
const core = globalThis.ZaloExtensionCore, { say } = globalThis.ZaloUi
let root = null
const current = { tabId: null, seq: null }
let loadId = 0
const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = say(String(text)); if (cls) e.className = cls; globalThis.ZaloUi.dress(e); parent.append(e); return e }
const button = (parent, label, action) => { const b = node('button', label, parent); b.type = 'button'; b.addEventListener('click', action); return b }
const section = (title) => { const s = node('section', null, root); if (title) node('h2', title, s); return s }
const send = async (type, extra = {}, { quiet404 = false } = {}) => {
  const tabId = current.tabId, seq = current.seq, id = loadId
  if (tabId == null || seq == null) return null
  let r
  try { r = await chrome.runtime.sendMessage({ type, tabId, seq, ...extra }) } catch { return null }
  if (id !== loadId || tabId !== current.tabId || seq !== current.seq || r?.tabId !== tabId) return null
  if (r.error === 'stale' || r.show === 'reload' || r.seq !== seq) { globalThis.ZaloPanelRefresh?.(); return null }
  // Lượt tự tải khi vẽ màn (Tin mẫu) không làm mới khi 404: làm mới sẽ vẽ lại màn và tự gửi lại, lặp mãi. Thao tác bấm tay vẫn làm mới mỗi lần.
  if (r.error === 'not-found') { if (quiet404) return r; globalThis.ZaloPanelRefresh?.(); return null }
  if (r.error === 'need-crm') { globalThis.ZaloPanelRefresh?.(); return null }
  return r
}
async function load(tabId, viewToken) {
  const id = ++loadId
  current.tabId = tabId; current.seq = null
  if (tabId == null) return null
  let r
  try { r = await chrome.runtime.sendMessage({ type: 'panel-view', tabId }) } catch { return null }
  if (id !== loadId || tabId !== current.tabId || r?.tabId !== tabId) return null
  if (r.show === 'reload' || r.error === 'stale') { globalThis.ZaloPanelRefresh?.(); return null }
  current.seq = r.seq
  return r
}
const FRIEND_TEXT = { yes: 'Đã là bạn', no: 'Chưa kết bạn' }
/** Đã là bạn với tài khoản Zalo này chưa. Đổi thì sửa đúng nhãn này, để ghi chú đang gõ không mất. */
function setFriend(friend) {
  const label = document.querySelector('[data-part="friend"]'), text = FRIEND_TEXT[friend] || 'Chưa rõ đã kết bạn chưa'
  if (!label) return
  if (label.textContent !== text) label.textContent = text
  label.className = friend === 'yes' ? 'pill' : 'muted'; globalThis.ZaloUi.dress(label)
}
function friendLabel(parent, friend) { const line = node('p', null, parent); node('span', '', line).dataset.part = 'friend'; setFriend(friend) }
function renderCustomerScreen(el, screen, view) {
  root = el
  // Giữ đúng các thông báo của thẻ khách 1.7.0 (spec §3.4).
  const messages = { 'not-paired': 'Tiện ích chưa kết nối CRM.', 'no-chat': 'Bấm vào một chat cá nhân trong Zalo để xem khách.', blocked: 'Không hiện cho chat này', 'need-crm': 'Mở CRM và đăng nhập để xem thông tin khách' }
  if (!view || view.waiting) { node('p', 'Đang chờ tab Zalo', root); return }
  if (messages[view.show]) { const s = section(); node('p', messages[view.show], s); if (view.show === 'need-crm') button(s, 'Mở CRM', () => send('panel-open-crm')); return }
  if (view.data?.kind === 'group') { node('p', 'Chat nhóm không có thẻ khách.', root); return }
  if (!view.data?.customer) { const s = section(); node('p', 'Chưa có trong CRM', s); friendLabel(s, view.friend); button(s, 'Mở CRM', () => send('panel-open-crm')); return }
  renderCustomer(view.data, screen, view.friend)
}
function renderRepliesScreen(el, view) { root = el; return renderReplies(view.data || {}) }
function renderCustomer(data, screen, friend) {
  const c = data.customer, s = section('Khách CRM')
  if (screen !== 'customer' && screen !== 'tags') s.hidden = true
  node('p', c.displayName || '', s); if (c.phoneE164) node('p', c.phoneE164, s)
  friendLabel(s, friend)
  button(s, 'Mở trong CRM', () => send('panel-open-crm', { customerId: c.id })).prepend(globalThis.ZaloIcons.icon('external-link'))
  const tags = node('div', null, s); node('span', 'Thẻ: ', tags)
  for (const tag of c.tags || []) { const chip = node('span', tag.name, tags, 'chip'); if (data.canWrite) button(chip, '×', async () => { const r = await send('panel-tag', { customerId: c.id, tagId: tag.id, on: false }); if (r?.ok) globalThis.ZaloPanelRefresh?.() }) }
  if (data.canWrite) button(tags, '+', async () => {
    const r = await send('panel-tags'); if (!r?.ok) return
    const select = node('select', null, tags); node('option', 'Chọn thẻ', select).value = ''
    for (const tag of r.data || []) { const o = node('option', tag.name, select); o.value = tag.id }
    select.addEventListener('change', async () => { if (select.value) { const result = await send('panel-tag', { customerId: c.id, tagId: select.value, on: true }); if (result?.ok) globalThis.ZaloPanelRefresh?.() } })
  })
  const notes = section('Ghi chú'); if (!['customer', 'notes'].includes(screen)) notes.hidden = true
  if (data.canWrite) { const label = node('label', `Ghi chú cho ${c.displayName || ''}`, notes); const input = node('textarea', null, label); input.maxLength = 4000; button(notes, 'Lưu', async () => { const body = input.value.trim(); if (!body) return; const r = await send('panel-note', { customerId: c.id, body }); if (r?.ok) globalThis.ZaloPanelRefresh?.() }) }
  const line = (item) => typeof item === 'string' ? item : [item.createdAt, item.authorName, item.body || item.content || item.title || item.description].filter(Boolean).join(' · ')
  for (const item of (data.notes || []).slice(0, 5)) node('p', line(item), notes)
  const history = section('Lịch sử'); if (!['customer', 'history'].includes(screen)) history.hidden = true; for (const item of (data.timeline || []).slice(0, 10)) node('p', line(item), history)
  const reminders = section('Nhắc việc'); if (screen !== 'customer') reminders.hidden = true; for (const item of data.reminders || []) node('p', line(item), reminders)
}
async function renderReplies(data) {
  const s = section('Tin mẫu'), input = node('input', null, s); input.type = 'search'; input.placeholder = say('Tìm tin mẫu')
  const list = node('div', null, s), status = node('p', '', s, 'muted')
  const r = await send('panel-quick-replies', {}, { quiet404: true })
  if (r?.error === 'not-found') { status.textContent = say('Không tải được tin mẫu.'); return }
  if (!r?.ok) return
  const draw = () => { list.replaceChildren(); const q = core.normalizeQuickReplySearch(input.value)
    for (const reply of r.data || []) { if (!core.normalizeQuickReplySearch([reply.title, reply.shortcut, reply.content].join(' ')).includes(q)) continue
      const row = node('div', null, list, 'reply'); node('p', reply.title || reply.shortcut || '', row); node('p', reply.content || '', row)
      button(row, 'Chép', async () => { try { await navigator.clipboard.writeText(core.expandQuickReply(reply.content || '', { customerName: data.customer?.displayName || '', employeeName: data.staffName, channelName: data.channelName, fallback: reply.fallback })); if (s.isConnected) status.textContent = say('Đã chép, dán vào Zalo để gửi') } catch { if (s.isConnected) status.textContent = say('Không thể chép tin mẫu.') } })
    }
  }; input.addEventListener('input', draw); draw()
}
globalThis.ZaloPanel = { load, setFriend, renderCustomerScreen, renderRepliesScreen }
