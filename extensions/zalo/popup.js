'use strict'
const $ = id => document.getElementById(id)
const STATUS = {
  connected: ['Đã nối', ''],
  'not-paired': ['Chưa nối', ''],
  'no-tab': ['Chưa thấy tab Zalo', 'Hãy mở chat.zalo.me. Nếu tab đã mở sẵn thì tải lại tab đó. Tin chỉ về CRM khi tab Zalo đang mở.'],
  'wrong-account': ['Sai tài khoản', 'Zalo đang mở không phải tài khoản đã ghép, hoặc CRM đã ngừng tài khoản này. Tin đang không được chuyển.'],
  'waiting-hidden': ['Đang chờ Zalo', 'Tiện ích đợi Zalo tải xong danh sách chat ẩn rồi mới chuyển tin, để không chuyển nhầm. Nếu chờ quá 1 phút, hãy đóng các tab Zalo thừa rồi tải lại tab còn lại.'],
  offline: ['Không tới được CRM', 'Tin đang được giữ trên máy này và sẽ tự gửi lại.'],
  'needs-pair': ['Cần ghép lại', 'CRM đã thu hồi thiết bị này. Hãy xin Admin mã ghép nối mới.'],
}
const ERRORS = {
  'bad-origin': 'Địa chỉ CRM phải bắt đầu bằng https://', 'permission-denied': 'Bạn chưa cho phép tiện ích kết nối tới địa chỉ CRM này.',
  'account-unknown': 'Chưa nhận ra tài khoản Zalo. Hãy tải lại tab Zalo rồi thử lại.', 'pair-invalid': 'Mã ghép nối sai hoặc đã hết hạn. Hãy xin Admin mã mới.',
  'pair-too-many': 'Thử quá nhiều lần. Hãy đợi vài phút.', 'pair-disabled': 'CRM chưa bật tính năng này, hoặc địa chỉ chưa đúng.', network: 'Không tới được CRM. Hãy kiểm tra địa chỉ và mạng.',
  'already-paired': 'Tiện ích đã được ghép nối.',
}
const PROBE_REASONS = {
  'dang-chay': 'Đang có một lượt thử chạy.', 'chua-ghep': 'Hãy ghép nối với CRM trước.', 'khong-co-tab': 'Hãy mở tab Zalo của đúng tài khoản đã ghép.',
  'khong-tra-loi': 'Zalo không trả lời', 'khong-co-socket': 'trang Zalo chưa sẵn sàng (hãy tải lại tab Zalo)', 'khong-co-hook': 'chưa gắn được vào tab Zalo (hãy tải lại tab Zalo)',
  'qua-som': 'gửi quá sớm', 'sai-lenh': 'lệnh không hợp lệ',
}
// Lý do dừng: giải thích bằng tiếng Việt, kèm mã gốc trong ngoặc để chủ dự án còn báo lại.
const STOP_REASONS = {
  'khong-co-socket': 'Không tìm thấy kết nối Zalo trong trang (có thể Zalo chạy kết nối trong worker)', 'khong-tra-loi': 'Zalo không trả lời trong 60 giây',
  'tab-dong': 'Tab Zalo bị đóng hoặc tải lại giữa chừng', 'khong-ro-ket-qua': 'Tiện ích bị Chrome tạm dừng giữa lúc gửi, không rõ kết quả',
  'khac-trang': 'Trang Zalo đã tải lại', 'khac-socket': 'Zalo đã kết nối lại', 'qua-som': 'Gọi quá sớm, đã chặn',
  'khong-co-hook': 'Tiện ích chưa gắn được vào trang, hãy tải lại tab Zalo', 'khong-co-tab': 'Không thấy tab Zalo của đúng tài khoản đã ghép',
}
const stopText = reason => {
  const code = String(reason || '')
  const loi = /^loi-zalo-(-?\d+)$/.exec(code)
  return `${loi ? `Zalo báo lỗi ${loi[1]}` : STOP_REASONS[code] || 'Lỗi khác'} (${code})`
}
const probeText = probe => probe?.status === 'running' ? 'Đang thử…' : probe?.status === 'done' ? 'Xong' : probe?.status === 'paused' ? `Đã dừng: ${stopText(probe.reason)}` : ''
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
const render = next => {
  state = next
  const [label, hint] = STATUS[next.status] || ['Cần chú ý', '']
  setText('status', label)
  setText('account-name', next.accountName || 'Chưa nhận ra tài khoản')
  setText('tab-hint', hint || (next.accountKnown ? '' : 'Mở hoặc tải lại tab chat.zalo.me để tiện ích nhận ra tài khoản.'))
  if (!$('crm-address').value) $('crm-address').value = next.crmOrigin
  setText('queue-count', String(next.queueCount))
  setText('last-sent', next.lastSentAt ? new Date(next.lastSentAt).toLocaleString('vi-VN', { dateStyle: 'short', timeStyle: 'short' }) : 'Chưa gửi')
  setText('dropped', String(next.dropped))
  $('pair-section').hidden = next.connected
  $('chat-section').hidden = !next.connected
  $('disconnect-button').hidden = !next.connected
  $('history-probe-button').hidden = !next.connected
  $('history-probe-button').disabled = next.probe?.status === 'running'
  setText('probe-status', probeText(next.probe))
  $('group-names-button').hidden = !next.connected
  setText('group-names-status', nameText(next.groupNames))
  if (next.connected) renderChats()
}
const refresh = async () => { try { render(await send({ type: 'get-state' })) } catch { notice('Không đọc được trạng thái tiện ích.') } }

$('chat-search').addEventListener('input', () => { if (state) renderChats() })
$('pair-form').addEventListener('submit', async event => {
  event.preventDefault()
  const crmAddress = $('crm-address').value.trim()
  let origin
  try {
    const url = new URL(crmAddress)
    if (url.protocol === 'https:' || (url.protocol === 'http:' && ['localhost', '127.0.0.1'].includes(url.hostname))) origin = url.origin
  } catch { /* báo bên dưới */ }
  if (!origin) return notice(explain('bad-origin'))
  if (!state?.accountKnown) return notice(explain('account-unknown'))
  $('pair-button').disabled = true
  try {
    // Phải gọi ngay trong lúc bấm nút, Chrome mới cho hỏi quyền.
    if (!await chrome.permissions.request({ origins: [`${origin}/*`] })) return notice(explain('permission-denied'))
    notice('Đang ghép nối…')
    const result = await send({ type: 'pair', crmAddress, code: $('pair-code').value })
    if (!result?.ok) return notice(explain(result?.code))
    $('pair-code').value = ''
    notice('Đã ghép nối. Mọi chat có tin, trừ chat ẩn, sẽ tự về CRM.')
  } catch { notice(explain()) } finally { $('pair-button').disabled = false; await refresh() }
})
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
$('history-probe-button').addEventListener('click', async () => {
  $('history-probe-button').disabled = true // chặn bấm đúp; phần nền cũng tự từ chối lượt thứ hai
  const result = await send({ type: 'history-probe' }).catch(() => null)
  notice(result?.ok ? 'Đã bắt đầu thử. Mất khoảng 2 phút: giữ tab Zalo mở, xong thì chép báo cáo kỹ thuật.' : (PROBE_REASONS[result?.reason] || explain()))
  await refresh()
})
$('group-names-button').addEventListener('click', async () => {
  $('group-names-button').disabled = true // chặn bấm đúp
  const result = await send({ type: 'group-names-retry' }).catch(() => null)
  notice(result?.ok ? 'Sẽ lấy tên nhóm theo đúng giới hạn tốc độ gọi Zalo (cách nhau ít nhất 30 giây).' : result?.reason === 'dang-chay' ? 'Đang lấy tên nhóm, hãy đợi.' : explain())
  $('group-names-button').disabled = false
  await refresh()
})
$('report-button').addEventListener('click', async () => {
  try {
    await navigator.clipboard.writeText(JSON.stringify(await send({ type: 'technical-report' }), null, 2))
    notice('Đã chép báo cáo kỹ thuật. Báo cáo không có nội dung tin, tên, ID hay địa chỉ CRM.')
  } catch { notice('Không chép được báo cáo kỹ thuật.') }
})
chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') render(message.state) })
refresh()
