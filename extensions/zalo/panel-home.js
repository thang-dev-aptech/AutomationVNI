'use strict'
;(() => {
  const root = document.getElementById('panel'), core = globalThis.ZaloExtensionCore, panel = globalThis.ZaloPanel, friends = globalThis.ZaloFriends, { icon } = globalThis.ZaloIcons
  const param = new URLSearchParams(location.search).get('tab')
  const pinned = param !== null && /^\d+$/.test(param) && Number.isSafeInteger(Number(param)) ? Number(param) : null
  let tabId = pinned, state = null, mode = '', lastView = null, stateToken = 0, viewToken = 0
  const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = text; if (cls) e.className = cls; parent.append(e); return e }
  const button = (parent, text, fn, cls) => { const b = node('button', text, parent, cls); b.type = 'button'; b.onclick = fn; return b }
  const send = msg => chrome.runtime.sendMessage(msg).catch(() => null)
  const open = () => state?.connected && ['done', 'skipped'].includes(state.setup?.status)
  const target = s => !s?.connected ? 'connect' : s.setup?.status === 'running' ? 'lock' : ['done', 'skipped'].includes(s.setup?.status) ? 'home' : 'lock'
  const chatScreen = () => mode.startsWith('screen:') && !['screen:connect', 'screen:friends'].includes(mode)
  const invalidate = () => { ++viewToken; lastView = null; panel.load(null, viewToken); if (chatScreen()) root.replaceChildren() } // màn kết nối và màn Kết bạn không có dữ liệu của chat đang mở: giữ nguyên
  const report = async b => { const r = await send({ type: 'technical-report' }); if (r) { await navigator.clipboard.writeText(JSON.stringify(r, null, 2)); b.textContent = 'Đã chép' } }
  const disconnect = () => { if (confirm('Ngắt kết nối tiện ích với CRM?')) send({ type: 'disconnect' }) }
  const clearHalt = () => send({ type: 'halt-clear', link: state.halt.link, haltSeq: state.halt.haltSeq })
  function iframe() { root.replaceChildren(); const frame = node('iframe', null, root); frame.src = 'popup.html?view=panel'; frame.title = 'Kết nối CRM' }
  function header(parent, status) { const h = node('header', null, parent, 'top'); const logo = node('img', null, h, 'logo'); logo.src = 'assets/crm-logo.svg'; logo.alt = ''; node('strong', 'Zalo → CRM', h); node('span', status, h, 'pill') }
  /** Thanh tiến độ gốc của trình duyệt: trình đọc màn hình tự đọc được phần trăm theo nhãn. */
  const progress = (parent, label, value, max) => { if (!(max > 0)) return; const p = node('progress', null, parent); p.max = max; p.value = Math.min(value, max); p.setAttribute('aria-label', label) }
  const oldProgress = parent => { const h = state.setup?.steps?.history; if (h) progress(parent, 'Tiến độ lấy tin cũ', h.done + (h.part || 0), h.total) }
  const namesProgress = parent => { const n = state.setup?.steps?.names; if (n) progress(parent, 'Tiến độ lấy tên nhóm', n.total - n.missing, n.total) }
  function lock() {
    root.replaceChildren(); header(root, state.halt ? 'Dừng an toàn' : 'Đang chuẩn bị')
    const body = node('div', null, root, 'body lock'); node('h1', 'Đang chuẩn bị dữ liệu', body)
    if (Number.isFinite(state.setup?.etaMs)) node('p', `Còn khoảng ${Math.ceil(state.setup.etaMs / 60000)} phút`, body, 'muted')
    const steps = state.setup?.steps || {}, word = v => v === 'done' ? 'Xong' : v === 'waiting' ? 'Chờ' : 'Đang làm'
    const rows = [
      ['1. Đồng bộ chat', word(steps.sync), steps.sync],
      ['2. Tin cũ', steps.history?.state === 'running' ? `${steps.history.done}/${steps.history.total} nhóm · ${state.history?.messages || 0} tin` : word(steps.history?.state), steps.history?.state, oldProgress],
      ['3. Tên nhóm', !steps.names?.missing ? word(steps.names?.state) : steps.names.state === 'done' ? `Đã hỏi hết, còn ${steps.names.missing} nhóm chưa có tên` : `${steps.names.total - steps.names.missing}/${steps.names.total} nhóm`, steps.names?.state, namesProgress],
    ]
    for (const [title, text, value, bar] of rows) { const row = node('div', null, body, `step ${value || 'running'}`); node('span', title, row); node('span', text, row, 'st'); if (value !== 'waiting') bar?.(row) }
    const reason = state.halt?.reason || state.setup?.steps?.stopped
    if (reason) node('p', core.stopText(reason), body, 'warnbox')
    if (state.halt) button(body, 'Gỡ dừng an toàn', clearHalt)
    if (!state.halt && state.history?.status === 'paused') button(body, 'Tiếp tục', () => send({ type: 'history-resume' }))
    if (state.setup?.steps?.stopped) button(body, 'Bỏ qua, dùng luôn', () => send({ type: 'setup-skip', uid: state.pairedUid }))
    const bar = node('div', null, body, 'bar'); button(bar, 'Kết nối', () => { mode = 'screen:connect'; screen('connect') }); const b = button(bar, 'Chép báo cáo', () => report(b)); button(bar, 'Ngắt kết nối', disconnect)
  }
  function applyState(next) {
    if (!next) return
    const previous = state, dest = target(next); state = next; friends.update(next)
    if (dest === 'home' && (mode === 'home' || mode.startsWith('screen:')) && previous?.pairedUid === next.pairedUid) { if (mode === 'home') updateHome(); else if (['screen:chat', 'screen:old', 'screen:names'].includes(mode)) { const focused = root.contains(document.activeElement) ? document.activeElement.textContent : null; screen(mode.slice(7)); if (focused) [...root.querySelectorAll('button')].find(b => b.textContent === focused)?.focus() } return } // màn trạng thái không có ô nhập: vẽ lại tại chỗ
    // iframe kết nối tự nghe state-changed: dựng lại sẽ làm mất bước ghép đang dở.
    if (dest === 'connect' && mode === 'connect') return
    // Đang ở màn Kết nối CRM mở từ màn khoá/màn ô: giữ nguyên khi vẫn cùng UID đã ghép.
    if (mode === 'screen:connect' && next.connected && previous?.pairedUid === next.pairedUid) return
    invalidate(); mode = dest; if (dest === 'connect') iframe(); else if (dest === 'lock') lock(); else { home(); refreshView() }
  }
  // true khi trạng thái hiện giữ là mới (vừa áp, hoặc state-changed mới hơn đã áp); false khi get-state lỗi.
  async function refreshState() {
    const token = ++stateToken, next = await send({ type: 'get-state' })
    if (token !== stateToken) return true
    if (!next) { if (!state) { root.replaceChildren(); node('p', 'Không đọc được trạng thái tiện ích.', root); button(root, 'Thử lại', refresh) } return false }
    applyState(next); return true
  }
  async function refreshView() {
    if (!open() || !(mode === 'home' || mode.startsWith('screen:')) || mode === 'screen:friends') return // màn Kết bạn không đọc gì về chat đang mở
    const token = viewToken, result = await panel.load(tabId, token)
    if (token !== viewToken || !open()) return
    lastView = result
    if (mode === 'home') home(); else if (chatScreen()) screen(mode.slice(7)) // không dựng lại iframe kết nối
  }
  // Chờ trạng thái mới rồi mới đọc khách: trạng thái cũ (vd UID khác đã xong) không được mở đường cho panel-view khi nền đang khoá.
  // Lần làm mới mới hơn (viewToken đổi) tự đọc khách; state-changed đến giữa chừng cũng mới hơn get-state này.
  async function refresh() { invalidate(); const token = viewToken; if (mode === 'home') home(); else if (chatScreen()) screen(mode.slice(7)); if (await refreshState() && token === viewToken) refreshView() } // màn kết nối: không tải lại iframe giữa luồng ghép
  globalThis.ZaloPanelRefresh = refresh
  function screen(id) {
    root.replaceChildren(); const title = ({customer:'Khách đang chat', tags:'Thẻ', notes:'Ghi chú', history:'Lịch sử', replies:'Tin mẫu', chat:'Chat', old:'Tin cũ', names:'Tên nhóm', hidden:'Chat ẩn', connect:'Kết nối CRM', friends:'Kết bạn'})[id] || id
    button(root, title, () => { if (open()) { mode = 'home'; home(); if (!lastView) refreshView() } else { mode = ''; applyState(state) } }, 'head').prepend(icon('back', 18))
    if (id === 'connect') { const f = node('iframe', null, root); f.src = 'popup.html?view=panel'; f.title = title; return }
    const body = node('div', null, root, 'body')
    if (id === 'friends') return friends.render(body, state)
    if (['customer','tags','notes','history'].includes(id)) panel.renderCustomerScreen(body, id, lastView)
    else if (id === 'replies') { if (!['customer', 'group'].includes(lastView?.show)) node('p', 'Không hiện cho chat này', body); else panel.renderRepliesScreen(body, lastView) }
    else if (id === 'hidden') node('p', 'Chat ẩn được lọc và không bao giờ rời trình duyệt.', body)
    else if (id === 'chat') { node('p', `${state.chats?.length || 0} chat · ${state.queueCount || 0} chờ`, body); for (const chat of state.chats || []) node('p', chat.name || '', body) }
    else if (id === 'old') { node('p', `${oldSub()} nhóm đã lấy tin cũ · ${state.history?.messages || 0} tin`, body); oldProgress(body); if (state.history?.status === 'paused' && state.history.reason) node('p', core.stopText(state.history.reason), body, 'warnbox'); button(body, 'Tạm dừng', () => send({ type: 'history-pause' })); button(body, 'Tiếp tục', () => send({ type: 'history-resume' })) }
    else if (id === 'names') { const missing = state.setup?.steps?.names?.missing || 0; node('p', namesAsked() ? (missing ? `Đã hỏi hết. Zalo chưa trả tên cho ${missing} nhóm` : 'Đã có tên mọi nhóm') : `Nhóm chưa có tên: ${namesSub()}`, body); namesProgress(body); button(body, 'Thử lấy tên nhóm', () => send({ type: 'group-names-retry' })) }
  }
  // Nền chặn mở khi seq cũ; bảng làm mới như các thao tác trong panel.js.
  async function crm(page) { if (!lastView || lastView.show === 'blocked') return; const r = await send({ type: 'panel-open-crm', tabId, seq: lastView.seq, ...(page ? { page } : {}) }); if (r?.error === 'stale' || r?.error === 'not-found' || r?.show === 'reload') refresh() }
  const oldSub = () => `${state.history?.groupsDone || 0}/${state.history?.groupsTotal || 0}`
  // Đã hỏi hết chưa chắc đã đủ tên: Zalo có thể không trả tên cho vài nhóm.
  const namesAsked = () => { const n = state.setup?.steps?.names; return n ? n.state === 'done' : state.groupNames?.status === 'done' }
  const namesSub = () => { const n = state.setup?.steps?.names; return n?.missing ? `còn ${n.missing}` : namesAsked() ? 'xong' : n ? 'còn 0' : '' }
  function updateHome() {
    const subs = { friends: friends.sub(), chat: `${state.chats?.length || 0} chat · ${state.queueCount || 0} chờ`, old: oldSub(), names: namesSub(), connect: state.crmName || '' }
    for (const [id, text] of Object.entries(subs)) { const el = root.querySelector(`[data-tile="${id}"] .sub`); if (el) el.textContent = text }
    root.querySelector('[data-tile="old"]')?.classList.toggle('warning', !!state.halt)
    const existing = root.querySelector('[data-tile="halt"]')
    if (!state.halt) existing?.remove()
    else if (existing) existing.querySelector('.sub').textContent = core.stopText(state.halt.reason)
    else { const grid = root.querySelector('[data-tile="disconnect"]')?.parentElement; if (grid) { const tile = button(grid, '', clearHalt, 'tile'); tile.dataset.tile = 'halt'; node('span', null, tile, 'ic').append(icon('shield', 18)); const content = node('span', null, tile); node('span', 'Gỡ dừng an toàn', content, 'lb'); node('span', core.stopText(state.halt.reason), content, 'sub') } }
    root.querySelector('input.search')?.oninput?.() // ô vừa thêm/bớt cũng theo bộ lọc đang gõ
  }
  function home() {
    root.replaceChildren(); header(root, '● Đã kết nối'); const body = node('div', null, root, 'body'); const search = node('input', null, body, 'search'); search.type = 'search'; search.placeholder = 'Tìm chức năng…'
    const blocked = !lastView || ['blocked', 'no-chat', 'not-paired'].includes(lastView.show), data = lastView?.data || {}, c = data.customer
    const groups = [
      ['KHÁCH HÀNG', [['user','Khách đang chat','customer', c?.displayName || (data.kind === 'group' ? 'Nhóm' : (!lastView || lastView.show === 'no-chat') ? 'Chưa mở chat' : 'Chưa có trong CRM')], ['tag','Thẻ','tags',`${c?.tags?.length || 0} thẻ`], ['note','Ghi chú','notes',`${data.notes?.length || 0} ghi chú`], ['clock','Lịch sử','history',''], ['user-plus','Kết bạn','friends',friends.sub()]]],
      ['TIN MẪU', [['message','Tin mẫu','replies','Bấm để chép']]],
      ['DỮ LIỆU CRM', [['inbox','Xuất hội thoại','inbox',''], ['users','File khách','customers',''], ['tags','Nhãn Zalo','disabled','Sắp có']]],
      ['ĐỒNG BỘ', [['refresh','Chat','chat',`${state.chats?.length || 0} chat · ${state.queueCount || 0} chờ`], ['archive','Tin cũ','old',oldSub()], ['group','Tên nhóm','names',namesSub()], ['eye-off','Chat ẩn','hidden','Đang lọc']]],
      ['HỆ THỐNG', [['link','Kết nối CRM','connect',state.crmName || ''], ['copy','Chép báo cáo','report',''], ...(state.halt ? [['shield','Gỡ dừng an toàn','halt',core.stopText(state.halt.reason)]] : []), ['unlink','Ngắt kết nối','disconnect','']]]
    ]
    for (const [name, items] of groups) { const section = node('section', null, body, 'sec'); const heading = button(section, name, () => { section.dataset.collapsed = section.dataset.collapsed ? '' : '1'; search.oninput() }, 'sh'); heading.append(icon('chevron-up', 14)); const grid = node('div', null, section, 'grid'); for (const [shape,label,id,sub] of items) {
      const off = id === 'disabled' || (name === 'KHÁCH HÀNG' && id !== 'friends' && blocked); const tile = button(grid, '', () => { if (off) return; if (id === 'report') return report(tile); if (id === 'disconnect') return disconnect(); if (id === 'halt') return clearHalt(); if (id === 'inbox' || id === 'customers') return crm(id); mode = `screen:${id}`; screen(id) }, `tile${off ? ' off' : ''}${id === 'old' && state.halt ? ' warning' : ''}`)
      tile.dataset.tile = id; node('span', null, tile, 'ic').append(icon(shape, 18)); const content = node('span', null, tile); node('span', label, content, 'lb'); node('span', off && id !== 'disabled' ? 'Không hiện cho chat này' : sub, content, 'sub')
    } }
    // Đọc ô từ DOM mỗi lần lọc: ô Gỡ dừng an toàn có thể được updateHome() thêm sau lần vẽ này.
    search.oninput = () => { for (const tile of body.querySelectorAll('.tile')) tile.hidden = !core.matchFeature(tile.querySelector('.lb')?.textContent || '', search.value); for (const section of body.querySelectorAll('.sec')) { section.hidden = ![...section.querySelectorAll('.tile')].some(t => !t.hidden); section.querySelector('.grid').hidden = !!section.dataset.collapsed && !search.value.trim() } } // thu gọn là lựa chọn của người dùng (data-collapsed); đang tìm thì tạm mở, xoá chữ thì trả về
    const bar = node('div', null, root, 'bar'); button(bar, 'Mở CRM', () => crm()).prepend(icon('external-link')); button(bar, 'Làm mới', refresh).prepend(icon('refresh'))
  }
  friends.onChange(() => { if (mode === 'home' && state) updateHome() })
  chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') { ++stateToken; applyState(message.state) } else if (message?.type === 'panel-changed' && message.tabId === tabId) refresh() })
  chrome.tabs.onActivated.addListener(info => { if (pinned !== null) return; tabId = info.tabId; refresh() })
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') refresh() })
  ;(async () => { if (pinned === null) { const [tab] = await chrome.tabs.query({ active: true, currentWindow: true }).catch(() => []); if (tabId === null) tabId = tab?.id ?? null } await refreshState() })()
})()
