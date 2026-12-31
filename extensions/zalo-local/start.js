'use strict'
;(() => {
  const $ = id => document.getElementById(id), send = message => chrome.runtime.sendMessage(message).catch(() => null)
  /** Chưa thấy tài khoản Zalo nào: việc cần làm. */
  const MISSING = {
    'tab-silent': 'Tab Zalo đang mở chưa trả lời. Hãy bấm vào tab đó.',
    'no-access': 'Chrome đang chặn tiện ích trên chat.zalo.me. Vào chrome://extensions → Chi tiết → Quyền truy cập trang web, bật chat.zalo.me rồi tải lại tab Zalo.',
    'no-tab': 'Chưa mở tab Zalo. Hãy mở chat.zalo.me và đăng nhập.',
    'reload-tab': 'Tab Zalo đã mở từ trước khi cài hoặc cập nhật tiện ích. Hãy tải lại tab Zalo (F5).',
    'not-logged-in': 'Tab Zalo chưa đăng nhập. Hãy đăng nhập; nếu đã đăng nhập rồi thì tải lại tab Zalo (F5).',
    'other-account': 'Tab Zalo đang mở một tài khoản khác. Hãy đợi vài giây; nếu tên chưa đổi thì tải lại tab Zalo (F5).',
    loading: 'Đang chờ tab Zalo tải xong…',
  }
  let state = null, busy = false, turn = 0
  const draw = () => {
    if (!state) return
    const missing = state.connected ? '' : MISSING[state.accountMissing] || (state.accountMissing || !state.accountKnown ? MISSING['no-tab'] : '')
    $('account').textContent = missing || `Zalo đang mở: ${state.accountName || 'Tài khoản Zalo'}`
    $('account').classList.toggle('missing', !!missing)
    $('start').hidden = state.connected
    $('start').disabled = busy || !!missing
    if (state.connected) $('note').textContent = 'Đã bắt đầu. Bấm biểu tượng tiện ích khi đang ở tab Zalo để mở bảng bên.'
  }
  const refresh = async () => { const mine = ++turn, next = await send({ type: 'get-state' }); if (mine === turn && next) { state = next; draw() } }
  $('start').addEventListener('click', async () => {
    busy = true; $('note').textContent = 'Đang chuẩn bị…'; draw()
    const result = await send({ type: 'connect-start', uid: state.account })
    busy = false
    $('note').textContent = result?.ok ? '' : result?.error === 'account-changed' ? 'Zalo vừa đổi sang tài khoản khác. Hãy xem lại tên rồi bấm lần nữa.' : 'Chưa bắt đầu được. Hãy thử lại.'
    draw(); refresh()
  })
  chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') { ++turn; state = message.state; draw() } })
  refresh()
})()
