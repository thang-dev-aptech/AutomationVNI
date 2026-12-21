'use strict'
const $ = id => document.getElementById(id)
// Trạng thái kênh khi đã ghép: [chữ trên viên, màu viên, gợi ý dưới tên Zalo].
const STATUS = {
  connected: ['Đã nối', 'green', ''],
  'no-tab': ['Chưa thấy tab Zalo', 'orange', 'Hãy mở chat.zalo.me. Tin chỉ về CRM khi tab Zalo đang mở.'],
  'wrong-account': ['Sai tài khoản', 'orange', 'Zalo đang mở không phải tài khoản đã ghép, hoặc CRM đã ngừng tài khoản này. Hãy mở đúng tài khoản. Muốn ghép tài khoản khác thì ngắt kết nối trước.'],
  'waiting-hidden': ['Đang chờ Zalo', 'blue', 'Tiện ích đợi Zalo tải xong danh sách chat ẩn rồi mới chuyển tin, để không chuyển nhầm.'],
  offline: ['Không tới được CRM', 'orange', 'Tin đang được giữ trên máy này và sẽ tự gửi lại.'],
}
// Lỗi của luồng Kết nối: một câu nói rõ cần làm gì (mục C).
const FLOW_ERRORS = {
  'many-zalo-tabs': 'Đang mở nhiều tab Zalo. Hãy đóng bớt, chỉ để một tab chat.zalo.me, rồi bấm Thử lại.',
  'zalo-timeout': 'Tab Zalo chưa mở xong sau 3 phút. Hãy mở chat.zalo.me rồi bấm Thử lại.',
  'zalo-not-ready': 'Tiện ích chưa gắn được vào tab Zalo sau 3 phút. Hãy tải lại tab chat.zalo.me rồi bấm Thử lại.',
  'zalo-login-timeout': 'Hết 3 phút chờ đăng nhập Zalo. Hãy đăng nhập Zalo trên tab chat.zalo.me rồi bấm Thử lại.',
  'wrong-account': 'Zalo đang mở không phải tài khoản đã ghép. Hãy mở đúng tài khoản, hoặc ngắt kết nối trước khi ghép tài khoản khác.',
  'no-crm': 'Tiện ích chưa có địa chỉ CRM nào. Hãy cập nhật tiện ích.',
  'crm-timeout': 'Hết 5 phút chờ đăng nhập CRM. Hãy đăng nhập CRM rồi bấm Thử lại.',
  'crm-timeout-call': 'CRM không trả lời. Hãy kiểm tra mạng rồi bấm Thử lại.',
  'no-permission': 'Tài khoản CRM này chưa có quyền Ghép Zalo cá nhân. Hãy nhờ Admin cấp.',
  'rate-limited': 'Thử quá nhiều lần. Hãy đợi một phút rồi bấm Thử lại.',
  'crm-signed-out': 'CRM vừa đăng xuất. Hãy đăng nhập CRM rồi bấm Thử lại.',
  'crm-error': 'CRM chưa tạo được mã ghép. Hãy bấm Thử lại.',
  'channel-disabled': 'Tài khoản Zalo này đã bị Admin ngắt. Hãy nhờ Admin kết nối lại.',
  'purge-in-progress': 'CRM đang xoá lịch sử chat của tài khoản này. Thử ghép lại sau ít phút.',
  'pair-invalid': 'Mã ghép một lần đã hết hạn. Hãy bấm Thử lại.',
  'pair-disabled': 'CRM chưa bật tính năng ghép này. Hãy báo Admin.',
  network: 'Không tới được CRM. Hãy kiểm tra mạng rồi bấm Thử lại.',
}
const ERRORS = { 'already-paired': 'Tiện ích đã được ghép nối.' }
// Bước đang chạy → dòng trong danh sách bước (Tab Zalo, Tài khoản Zalo, Quyền CRM, Ghép nối, Danh sách chat ẩn).
const STEP_INDEX = { 'zalo-tab': 0, 'zalo-account': 1, crm: 2, 'choose-crm': 2, pairing: 3, 'confirm-new': 3, hidden: 4, done: 5 }
const ACTIVE_STEPS = new Set(['zalo-tab', 'zalo-account', 'crm', 'choose-crm', 'pairing', 'confirm-new', 'hidden'])
// Lý do dừng hoặc tạm dừng lịch sử: giải thích bằng tiếng Việt, kèm mã gốc trong ngoặc để chủ dự án còn báo lại.
const STOP_REASONS = {
  'nguoi-dung': 'Bạn đã tạm dừng', 'may-khac-dang-chay': 'Máy khác của tài khoản này đang lấy lịch sử', 'het-nhom': 'Đã lấy xong mọi nhóm',
  'nhieu-tab': 'Đang mở nhiều hơn một tab Zalo: hãy đóng bớt, chỉ để một tab', 'chua-biet-chat-an': 'Chưa biết danh sách chat ẩn', 'chat-an': 'Nhóm vừa bị ẩn',
  'khac-tai-khoan': 'Tab Zalo không phải tài khoản đã ghép', 'chua-co-hook': 'Tiện ích chưa gắn được vào tab Zalo (hãy tải lại tab Zalo)',
  'khong-co-khoa': 'Trang Zalo chưa cho tiện ích khoá phiên (hãy tải lại tab Zalo)', 'khong-co-dia-chi': 'Không thấy địa chỉ dịch vụ lịch sử của Zalo', 'khong-co-imei': 'Chưa thấy mã thiết bị của trang Zalo (hãy tải lại tab Zalo)',
  'khong-ro-phien-ban': 'Chưa biết phiên bản gọi của trang Zalo', 'het-han': 'Giấy phép hết hạn trước khi gửi', 'da-dung': 'Giấy phép đã dùng', 'sai-lenh': 'Lệnh không hợp lệ', 'khac-ban-chuan-bi': 'Lệnh không khớp bản chuẩn bị',
  'khong-ro-ket-qua': 'Không rõ kết quả lần gọi trước (tiện ích bị tạm dừng hoặc Zalo không trả lời đúng)', 'chua-ban-giao': 'Có máy cũ bị thu hồi khi chưa cập nhật tiện ích',
  'loi-mang': 'Không gọi được Zalo', 'loi-giai-ma': 'Không giải mã được trả lời của Zalo', 'sai-du-lieu': 'Zalo trả dữ liệu không đúng dạng',
}
const stopText = reason => {
  const code = String(reason || '')
  const loi = /^loi-zalo-(-?\d+)$/.exec(code)
  const tru = code.startsWith('di-tru-')
  return `${loi ? `Zalo báo lỗi ${loi[1]}` : tru ? 'Máy này từng gặp lỗi khi chạy bản 1.3' : STOP_REASONS[code] || 'Lỗi khác'} (${code})`
}
const historyText = (history, halt) => {
  if (!history) return ''
  const progress = `Lịch sử nhóm: ${history.groupsDone}/${history.groupsTotal} nhóm xong · ${history.messages} tin`
  if (halt) return `${progress}. Đã dừng an toàn: ${stopText(halt.reason)}`
  if (history.status === 'running') return `${progress}${history.cancelling ? ' (đang tạm dừng…)' : ''}`
  if (history.status === 'paused') return `${progress}. Đã tạm dừng: ${stopText(history.reason)}`
  if (history.status === 'done') return `${progress}. Xong`
  return history.groupsTotal ? `${progress}. Sắp bắt đầu` : ''
}
// Hỏi tên nhóm: lý do chờ hoặc dừng, kèm mã gốc trong ngoặc.
const NAME_REASONS = {
  'khong-co-khoa': 'Trang Zalo chưa cho tiện ích khoá phiên (hãy tải lại tab Zalo)', 'khong-co-dia-chi': 'Không thấy địa chỉ dịch vụ nhóm của Zalo',
  'khong-ro-phien-ban': 'Chưa biết phiên bản gọi của trang Zalo', 'loi-mang': 'Không gọi được Zalo', 'loi-giai-ma': 'Không giải mã được trả lời của Zalo',
  'sai-du-lieu': 'Zalo trả dữ liệu không đúng dạng', 'dang-chay': 'Trang đang bận', 'khong-ro-ket-qua': 'Tiện ích bị Chrome tạm dừng giữa lúc hỏi, không rõ kết quả', 'khong-co-hook': 'Tiện ích chưa gắn được vào trang Zalo (hãy tải lại tab Zalo)',
}
const nameText = names => {
  const code = String(names?.reason || '')
  const loi = /^loi-zalo-(-?\d+)$/.exec(code)
  const why = `${loi ? `Zalo báo lỗi ${loi[1]}` : NAME_REASONS[code] || 'Lỗi khác'} (${code})`
  return names?.status === 'running' ? 'Tên nhóm: đang lấy…' : names?.status === 'paused' ? `Tên nhóm: đã dừng: ${why}` : names?.status === 'waiting' ? `Tên nhóm: chưa lấy được, sẽ thử lại: ${why}` : ''
}
const explain = code => ERRORS[code] || 'Chưa thực hiện được. Hãy thử lại.'
const send = message => chrome.runtime.sendMessage(message)
const notice = text => { $('notice').textContent = text }
let panelTabId = null
let panelTabQuery = 0
const updatePanelButton = async () => {
  const query = ++panelTabQuery
  panelTabId = null
  $('open-panel-button').hidden = true
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true }).catch(() => [])
  if (query !== panelTabQuery) return
  // Cùng mẫu địa chỉ Zalo với content_scripts của manifest (bản thật: https://chat.zalo.me/*).
  const patterns = chrome.runtime.getManifest().content_scripts?.[0]?.matches || ['https://chat.zalo.me/*']
  const isZalo = typeof tab?.url === 'string' && patterns.some(pattern => tab.url.startsWith(pattern.replace(/\*$/, '')))
  if (!isZalo || !Number.isInteger(tab.id)) return
  panelTabId = tab.id
  $('open-panel-button').hidden = false
}
$('open-panel-button').addEventListener('click', () => {
  if (panelTabId !== null) chrome.sidePanel.open({ tabId: panelTabId }).catch(() => notice('Không mở được bảng bên.'))
})
chrome.tabs.onActivated.addListener(updatePanelButton)
chrome.tabs.onUpdated.addListener(updatePanelButton)
updatePanelButton()
const setText = (id, value) => { if ($(id).textContent !== value) $(id).textContent = value }
const keyOf = chat => `${chat.isGroup ? 'group' : 'direct'}:${chat.threadId}`
let state = null

// Chưa biết tên thì tên tạm là mã chat: không hiện mã ra giao diện.
const nameOf = chat => chat.name && chat.name !== chat.threadId ? chat.name : chat.isGroup ? 'Nhóm chưa rõ tên' : 'Chat cá nhân chưa rõ tên'
const chatRow = chat => {
  const row = document.createElement('li')
  row.className = 'chat-row'
  row.dataset.key = keyOf(chat)
  const title = document.createElement('span')
  title.className = 'chat-label'
  const name = document.createElement('span')
  const kind = document.createElement('span')
  kind.className = 'chat-type'
  kind.textContent = chat.isGroup ? 'Nhóm' : 'Cá nhân'
  title.append(name, kind)
  row.append(title)
  return row
}
// Giữ nguyên các dòng đang có, để tin mới về không làm mất vị trí cuộn.
const renderChats = () => {
  const query = $('chat-search').value.trim().toLocaleLowerCase('vi')
  const all = state.chats.filter(chat => chat.selected)
  const chats = all.filter(chat => nameOf(chat).toLocaleLowerCase('vi').includes(query))
    .sort((a, b) => nameOf(a).localeCompare(nameOf(b), 'vi'))
  const box = $('chat-list')
  const rows = new Map([...box.children].map(row => [row.dataset.key, row]))
  const keep = new Set(chats.map(keyOf))
  for (const [key, row] of rows) if (!keep.has(key)) { row.remove(); rows.delete(key) }
  for (const chat of chats) {
    const row = rows.get(keyOf(chat)) || box.appendChild(chatRow(chat))
    const name = row.querySelector('.chat-label').firstChild
    if (name.textContent !== nameOf(chat)) name.textContent = nameOf(chat)
  }
  const order = chats.map(chat => [...box.children].find(row => row.dataset.key === keyOf(chat)))
  if (order.some((row, index) => box.children[index] !== row)) box.append(...order)
  $('chat-empty').hidden = chats.length > 0
  setText('chat-empty', query ? 'Không có chat nào khớp.' : 'Chưa có chat nào có tin. Tin mới sẽ tự về CRM.')
  setText('chat-summary', all.length
    ? `Đang đưa ${all.length} chat về CRM. Chat nào có tin sẽ tự được thêm, trừ chat ẩn.`
    : 'Mọi chat có tin (trừ chat ẩn) sẽ tự được đưa về CRM.')
}
const hostOf = origin => { try { return new URL(origin).host } catch { return origin || '' } }
const initialOf = name => (String(name || '').trim().match(/\p{L}/u)?.[0] || 'Z').toLocaleUpperCase('vi')
const crmNameOf = origin => state?.crm?.origins?.find(item => item.origin === origin)?.name || hostOf(origin)
// Nút vừa bấm thì quay ngay (dưới 100 ms), trước khi phần nền trả lời.
let pressed = false
const flowOf = next => next.connect && next.connect.step !== 'cancelled' ? next.connect : null
const pill = (label, tone) => { setText('status', label); $('status').dataset.tone = tone }
/** Đích CRM đang nói tới: luồng đã chọn, rồi tab CRM đang thấy, rồi địa chỉ duy nhất trong danh sách. */
const crmTarget = next => {
  const flow = flowOf(next)
  if (flow?.crmOrigin) return flow.crmOrigin
  const seen = next.crm?.seen || []
  if (seen.length === 1) return seen[0].origin
  if (!seen.length && next.crm?.origins?.length === 1) return next.crm.origins[0].origin
  return ''
}
const stepLine = (flow, next) => {
  const name = flow.zaloName || next.accountName || ''
  const crm = crmNameOf(flow.crmOrigin)
  switch (flow.step) {
    case 'zalo-tab': return flow.wait === 'sending' ? 'Đang đợi một lượt gọi Zalo kết thúc rồi mới tải lại tab Zalo.' : 'Đang mở tab Zalo và chờ tiện ích gắn vào…'
    case 'zalo-account': return 'Hãy đăng nhập Zalo trên tab chat.zalo.me (quét mã QR). Tiện ích chờ tối đa 3 phút.'
    case 'crm': {
      const seen = (next.crm?.seen || []).find(item => item.origin === flow.crmOrigin)
      return seen ? 'Đang kiểm tra quyền trên CRM…' : `Hãy đăng nhập ${crm} trên tab vừa mở. Tiện ích chờ tối đa 5 phút.`
    }
    case 'choose-crm': return 'Chọn CRM để kết nối.'
    case 'pairing': return `Đang ghép Zalo “${name}” vào ${crm}…`
    case 'hidden': return 'Đã ghép. Đang chờ Zalo tải danh sách chat ẩn…'
    default: return ''
  }
}
const renderSteps = flow => {
  const at = STEP_INDEX[flow?.step] ?? -1
  for (const item of $('steps').children) {
    const index = Number(item.dataset.index)
    item.dataset.state = index < at ? 'done' : index === at ? 'active' : 'todo'
  }
}
const renderChoices = flow => {
  const box = $('choose-list')
  const choices = flow?.step === 'choose-crm' ? flow.choices : []
  $('choose-section').hidden = !choices.length
  const key = choices.join('|')
  if (box.dataset.key === key) return
  box.dataset.key = key
  box.replaceChildren(...choices.map(origin => {
    const button = document.createElement('button')
    button.type = 'button'
    button.className = 'secondary'
    button.dataset.origin = origin
    const name = document.createElement('span')
    name.textContent = crmNameOf(origin)
    const host = document.createElement('span')
    host.className = 'muted'
    host.textContent = hostOf(origin)
    button.append(name, host)
    button.addEventListener('click', () => send({ type: 'connect-choose', origin }).then(refresh, () => notice(explain())))
    return button
  }))
}
const renderConnect = next => {
  const flow = flowOf(next)
  const active = !!flow && ACTIVE_STEPS.has(flow.step)
  const failed = flow?.step === 'error'
  const confirming = flow?.step === 'confirm-new'
  const button = $('connect-button')
  // Đã ghép (kể cả đang chờ chat ẩn sau khi ghép) thì không còn nút chính; cần ghép lại thì nút là Kết nối lại.
  const showButton = !confirming && (active || !next.connected)
  $('connect-section').hidden = !showButton && !active
  button.hidden = !showButton
  const busy = active || pressed
  button.setAttribute('aria-busy', String(busy))
  button.disabled = busy
  setText('connect-label', busy ? 'Đang kết nối…' : failed ? 'Thử lại' : next.status === 'needs-pair' ? 'Kết nối lại' : 'Kết nối')
  $('cancel-button').hidden = !active || confirming
  $('steps').hidden = !active
  renderSteps(flow)
  renderChoices(flow)
  $('confirm-section').hidden = !confirming
  if (confirming) setText('confirm-title', `Tài khoản Zalo “${flow.zaloName || next.accountName}” chưa có trong CRM`)
  else $('confirm-check').checked = false
  $('confirm-button').disabled = !$('confirm-check').checked
  let line = ''
  if (active) line = stepLine(flow, next)
  else if (failed) line = FLOW_ERRORS[flow.error] || 'Chưa kết nối được. Hãy bấm Thử lại.'
  else if (flow?.step === 'done' && flow.note === 'many-zalo-tabs') line = 'Đã nối. Đang mở nhiều tab Zalo: hãy đóng bớt, chỉ để một tab, để tin về CRM.'
  else if (flow?.step === 'done' && flow.note === 'hidden-slow') line = 'Đã nối. Zalo tải danh sách chat ẩn chậm; tin sẽ về CRM khi Zalo tải xong.'
  else if (next.originRemoved && !next.connected) line = 'Địa chỉ CRM tiện ích từng ghép không còn trong danh sách mới, nên tiện ích đã ngắt. Hãy bấm Kết nối.'
  else if (next.status === 'needs-pair') line = 'CRM đã thu hồi thiết bị này. Bấm Kết nối lại để ghép lại.'
  else if (!next.connected) {
    const target = crmTarget(next)
    const seen = (next.crm?.seen || []).find(item => item.origin === target)
    if (seen && !seen.canPair) line = 'Tài khoản CRM này chưa có quyền Ghép Zalo cá nhân. Hãy nhờ Admin cấp.'
    else if (target && next.accountName) line = `Ghép Zalo “${next.accountName}” vào ${crmNameOf(target)}`
    else if ((next.crm?.origins || []).length > 1 && !(next.crm?.seen || []).length) line = 'Bấm Kết nối, rồi chọn CRM.'
  }
  setText('connect-line', line)
  return { active, failed }
}
const renderPill = (next, flowState) => {
  const flow = flowOf(next)
  if (flowState.active || pressed) return pill('Đang nối…', 'blue')
  if (flowState.failed) return pill('Chưa nối được', 'red')
  if (next.connected) {
    if (next.halt) return pill('Dừng an toàn', 'red')
    const [label, tone] = STATUS[next.status] || ['Cần chú ý', 'orange']
    return pill(label, tone)
  }
  if (next.status === 'needs-pair') return pill('Cần ghép lại', 'orange')
  const target = crmTarget(next)
  const seen = (next.crm?.seen || []).find(item => item.origin === target)
  if (seen) return pill(seen.canPair ? 'Sẵn sàng' : 'Cần quyền', seen.canPair ? 'blue' : 'orange')
  return pill(flow?.step === 'done' ? 'Đã nối' : 'Chưa nối', 'gray')
}
const renderCrm = next => {
  if (next.connected) {
    setText('crm-name', next.crmName || hostOf(next.crmOrigin))
    setText('crm-hint', `${hostOf(next.crmOrigin)} · Đã ghép`)
    return
  }
  const target = crmTarget(next)
  if (!target) {
    const count = next.crm?.origins?.length || 0
    setText('crm-name', count ? `${count} địa chỉ CRM` : 'Chưa có địa chỉ CRM')
    setText('crm-hint', (next.crm?.seen || []).length ? 'Đang mở nhiều CRM: hãy chọn một khi kết nối.' : 'Chưa mở')
    return
  }
  const seen = (next.crm?.seen || []).find(item => item.origin === target)
  setText('crm-name', crmNameOf(target))
  setText('crm-hint', `${hostOf(target)} · ${seen ? seen.canPair ? 'Có quyền ghép' : 'Chưa có quyền Ghép Zalo cá nhân' : 'Chưa mở hoặc chưa đăng nhập'}`)
}
const render = next => {
  state = next
  if (pressed && next.connect && ACTIVE_STEPS.has(next.connect.step)) pressed = false
  const flowState = renderConnect(next)
  renderPill(next, flowState)
  const accountName = next.accountName || ''
  setText('account-name', accountName || 'Chưa nhận ra tài khoản')
  setText('zalo-initial', initialOf(accountName))
  const hint = next.connected ? STATUS[next.status]?.[2] || '' : next.accountKnown ? 'Đã thấy tài khoản trên tab Zalo' : 'Chưa thấy tab Zalo đã đăng nhập'
  setText('tab-hint', hint)
  renderCrm(next)
  setText('queue-count', String(next.queueCount))
  setText('last-sent', next.lastSentAt ? new Date(next.lastSentAt).toLocaleString('vi-VN', { dateStyle: 'short', timeStyle: 'short' }) : 'Chưa gửi')
  setText('dropped', String(next.dropped))
  $('metrics').hidden = !next.connected
  $('chat-section').hidden = !next.connected
  $('history-section').hidden = !next.connected
  $('disconnect-button').hidden = !next.connected
  const halted = !!next.halt
  $('halt-banner').hidden = !next.connected || !halted
  setText('halt-text', halted ? `Đã dừng an toàn: ${stopText(next.halt.reason)}. Tin mới vẫn về CRM; chỉ việc lấy lịch sử nhóm dừng lại.` : '')
  const toggle = $('history-toggle-button')
  toggle.hidden = !next.connected || halted || !['running', 'paused'].includes(next.history?.status)
  toggle.textContent = next.history?.status === 'running' ? 'Tạm dừng lấy lịch sử' : 'Tiếp tục lấy lịch sử'
  $('halt-clear-button').hidden = !next.connected || !halted
  $('halt-clear-button').disabled = !Number.isSafeInteger(next.halt?.haltSeq) // chưa biết lần dừng nào thì chưa gỡ được
  setText('history-status', next.connected ? historyText(next.history, next.halt) : '')
  setText('halt-status', next.waitHandoff ? 'Chờ các máy khác cập nhật. Nếu máy cũ không còn dùng, hãy thu hồi nó trong CRM.' : '')
  $('group-names-button').hidden = !next.connected
  $('group-names-button').disabled = halted
  setText('group-names-status', nameText(next.groupNames))
  if (next.connected) renderChats()
}
const refresh = async () => { try { render(await send({ type: 'get-state' })) } catch { notice('Không đọc được trạng thái tiện ích.') } }

if (new URLSearchParams(location.search).get('view') === 'tab') document.body.classList.add('tab-view')
// Nút Kết nối là bước đồng ý (T5): chỉ cú bấm này mới mở luồng ghép. Nút quay ngay, rồi mới hỏi phần nền.
$('connect-button').addEventListener('click', async () => {
  if (pressed) return
  pressed = true
  notice('')
  if (state) render(state)
  try {
    const result = await send({ type: 'connect-start' })
    if (!result?.ok) notice(explain(result?.code))
  } catch { notice(explain()) } finally { pressed = false; await refresh() }
})
$('cancel-button').addEventListener('click', async () => {
  await send({ type: 'connect-cancel' }).catch(() => null)
  notice('Đã huỷ kết nối. Chưa có gì được ghép.')
  await refresh()
})
$('confirm-check').addEventListener('change', () => { $('confirm-button').disabled = !$('confirm-check').checked })
$('confirm-button').addEventListener('click', async () => {
  if (!$('confirm-check').checked) return
  $('confirm-button').disabled = true
  await send({ type: 'connect-confirm-new' }).catch(() => notice(explain()))
  $('confirm-check').checked = false
  await refresh()
})
$('confirm-cancel').addEventListener('click', async () => {
  await send({ type: 'connect-cancel' }).catch(() => null)
  $('confirm-check').checked = false
  notice('Đã huỷ. Tài khoản Zalo này chưa được ghép.')
  await refresh()
})
// Menu "⋯": mở toàn trang, chép báo cáo, ngắt kết nối.
const closeMenu = () => { $('menu').hidden = true; $('menu-button').setAttribute('aria-expanded', 'false') }
$('menu-button').addEventListener('click', event => {
  event.stopPropagation()
  const open = $('menu').hidden
  $('menu').hidden = !open
  $('menu-button').setAttribute('aria-expanded', String(open))
})
document.addEventListener('click', event => { if (!$('menu').contains(event.target) && event.target !== $('menu-button')) { closeMenu(); reset() } })
document.addEventListener('keydown', event => { if (event.key === 'Escape') { closeMenu(); reset() } })
$('open-tab-button').addEventListener('click', () => {
  closeMenu()
  chrome.tabs.create({ url: chrome.runtime.getURL('popup.html?view=tab') }).catch(() => notice(explain()))
})
$('chat-search').addEventListener('input', () => { if (state) renderChats() })
// Ngắt kết nối xoá cả tin đang chờ: bấm lần hai mới làm.
let confirming = null
$('disconnect-button').addEventListener('click', async () => {
  const button = $('disconnect-button')
  if (!confirming) {
    button.textContent = 'Bấm lần nữa để ngắt'
    button.classList.add('danger-confirm')
    notice(state?.queueCount ? `Ngắt kết nối sẽ xoá ${state.queueCount} tin đang chờ gửi.` : 'Ngắt kết nối sẽ dừng đưa tin về CRM.')
    confirming = setTimeout(reset, 6000)
    return
  }
  reset()
  closeMenu()
  const result = await send({ type: 'disconnect' }).catch(() => null)
  notice(result?.ok ? 'Đã ngắt kết nối và xoá tin đang chờ trên máy này.' : explain())
  await refresh()
})
function reset() {
  clearTimeout(confirming)
  confirming = null
  $('disconnect-button').textContent = 'Ngắt kết nối'
  $('disconnect-button').classList.remove('danger-confirm')
}
$('history-toggle-button').addEventListener('click', async () => {
  const button = $('history-toggle-button')
  button.disabled = true // chặn bấm đúp
  // "Tiếp tục" không gọi CRM; nếu đang có dừng an toàn thì nút này không hiện, chỉ có "Gỡ dừng an toàn".
  const result = await send({ type: state?.history?.status === 'running' ? 'history-pause' : 'history-resume' }).catch(() => null)
  notice(result?.ok ? '' : explain())
  button.disabled = false
  await refresh()
})
$('halt-clear-button').addEventListener('click', async () => {
  const halt = state?.halt
  if (!halt || !Number.isSafeInteger(halt.haltSeq)) return
  $('halt-clear-button').disabled = true
  // Gửi đúng liên kết và lần dừng đang hiển thị: phần nền không gỡ nếu đã sang lần dừng khác.
  const result = await send({ type: 'halt-clear', link: halt.link, haltSeq: halt.haltSeq }).catch(() => null)
  notice(result?.ok ? 'Đã gỡ dừng an toàn. Lịch sử sẽ chạy tiếp theo đúng giới hạn tốc độ.' : result?.reason === 'dung-moi' ? 'Đã có lần dừng mới hơn. Hãy xem lý do mới rồi bấm lại nếu muốn gỡ.' : result?.reason === 'dang-co-luot' ? 'Đang có một lời gọi chưa kết thúc. Hãy đợi ít phút rồi thử lại.' : explain())
  await refresh()
})
$('group-names-button').addEventListener('click', async () => {
  $('group-names-button').disabled = true // chặn bấm đúp
  const result = await send({ type: 'group-names-retry' }).catch(() => null)
  notice(result?.ok ? 'Sẽ lấy tên nhóm theo đúng giới hạn tốc độ gọi Zalo (cách nhau ít nhất 30 giây).' : result?.reason === 'dang-chay' ? 'Đang có một lời gọi chạy, hãy đợi.' : result?.reason === 'dang-dung' ? 'Đang dừng an toàn: hãy gỡ dừng trước.' : explain())
  $('group-names-button').disabled = false
  await refresh()
})
$('report-button').addEventListener('click', async () => {
  closeMenu()
  try {
    await navigator.clipboard.writeText(JSON.stringify(await send({ type: 'technical-report' }), null, 2))
    notice('Đã chép báo cáo kỹ thuật. Báo cáo không có nội dung tin, tên, ID hay địa chỉ CRM.')
  } catch { notice('Không chép được báo cáo kỹ thuật.') }
})
chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') render(message.state) })
refresh()
