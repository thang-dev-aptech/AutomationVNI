'use strict'
;(() => {
  const root = document.getElementById('panel'), core = globalThis.ZaloExtensionCore, panel = globalThis.ZaloPanel, friends = globalThis.ZaloFriends, members = globalThis.ZaloMembers, { icon } = globalThis.ZaloIcons, { say } = globalThis.ZaloUi, profile = globalThis.ZaloPanelProfile
  const param = new URLSearchParams(location.search).get('tab')
  const pinned = param !== null && /^\d+$/.test(param) && Number.isSafeInteger(Number(param)) ? Number(param) : null
  const FOLLOW_DELAY = 800
  let tabId = pinned, state = null, mode = '', lastView = null, moreError = '', chatsError = '', stateToken = 0, viewToken = 0, followToken = 0
  const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = say(text); if (cls) e.className = cls; globalThis.ZaloUi.dress(e); parent.append(e); return e }
  const button = (parent, text, fn, cls) => { const b = node('button', text, parent, cls); b.type = 'button'; b.onclick = fn; return b }
  const send = msg => chrome.runtime.sendMessage(msg).catch(() => null)
  /** Mọi lần thay màn đều qua đây: rời màn thành viên là bỏ danh sách và ngừng hỏi Zalo. */
  const clear = () => { members.close(); root.replaceChildren() }
  const open = () => state?.connected && ['done', 'skipped'].includes(state.setup?.status)
  const target = s => !s?.connected ? 'connect' : s.setup?.status === 'running' ? 'lock' : ['done', 'skipped'].includes(s.setup?.status) ? 'home' : 'lock'
  const chatScreen = () => mode.startsWith('screen:') && !['screen:connect', 'screen:friends', 'screen:members'].includes(mode)
  const invalidate = () => { ++viewToken; ++followToken; lastView = null; moreError = chatsError = ''; panel.load(null, viewToken); if (chatScreen()) clear() } // màn kết nối, Kết bạn và Thành viên nhóm không có dữ liệu của chat đang mở: giữ nguyên
  const report = async b => { const r = await send({ type: 'technical-report' }); if (r) { await navigator.clipboard.writeText(JSON.stringify(r, null, 2)); b.textContent = 'Đã chép'; setTimeout(() => { b.textContent = 'Chép báo cáo' }, 3000) } }
  const disconnect = () => { if (confirm(say('Ngắt kết nối tiện ích với CRM?\n\nDữ liệu đã đưa về CRM vẫn còn. Muốn xoá thì nhờ Admin vào CRM, mục Cài đặt → Zalo cá nhân.\n\nBạn bè đã đưa lên vẫn còn trên CRM. Muốn xoá thì tắt công tắc trước.'))) send({ type: 'disconnect', uid: state?.account }) }
  const clearHalt = () => send({ type: 'halt-clear', link: state.halt.link, haltSeq: state.halt.haltSeq })
  function iframe() { clear(); header(root, 'Chưa kết nối'); const frame = node('iframe', null, root); frame.src = profile.connectPage; frame.title = say('Kết nối CRM') }
  function header(parent, status) { const h = node('header', null, parent, 'top'); const logo = node('img', null, h, 'logo'); logo.src = profile.logo; logo.alt = ''; node('strong', profile.brand, h); node('span', status, h, 'pill'); motionButton(h) }
  /** Nền động chạy mãi nên đầu bảng luôn có nút dừng; máy xin giảm chuyển động thì không có gì để dừng, CSS ẩn nút. */
  const motionButton = parent => { const b = button(parent, '', () => {}); globalThis.ZaloUi.motionToggle(b, off => { const label = off ? 'Chạy nền động' : 'Dừng nền động'; b.replaceChildren(icon(off ? 'play' : 'pause', 16)); b.title = say(label); b.setAttribute('aria-label', say(label)) }) }
  /** Thanh tiến độ gốc của trình duyệt: trình đọc màn hình tự đọc được phần trăm theo nhãn. Chưa biết tổng thì không đặt `value`: thanh chạy không số. */
  const setBar = (p, task) => {
    const [value, max] = task.state === 'done' ? [1, 1] : task.state === 'waiting' ? [0, 1] : task.max > 0 ? [Math.min(task.value, task.max), task.max] : []
    p.setAttribute('aria-label', say(`Tiến độ: ${task.label}`))
    if (max) { p.max = max; p.value = value } else p.removeAttribute('value')
  }
  /** Dòng chữ, hoặc đồng hồ đếm ngược `{ until, before, after }`: tới giờ thì đổi sang `after`. Đồng hồ không được đọc to mỗi giây. */
  const setText = (e, value) => {
    const timer = typeof value === 'object' && value
    if (timer) { Object.assign(e.dataset, { until: timer.until, before: timer.before, after: timer.after }); e.setAttribute('aria-live', 'off'); tick(e) }
    else { for (const key of ['until', 'before', 'after']) delete e.dataset[key]; e.removeAttribute('aria-live'); const text = say(value || ''); if (e.textContent !== text) e.textContent = text }
  }
  const tick = e => {
    const left = Math.ceil((Number(e.dataset.until) - Date.now()) / 1000)
    const text = left > 0 ? `${say(e.dataset.before)} ${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}` : say(e.dataset.after)
    if (e.textContent !== text) e.textContent = text
  }
  setInterval(() => root.querySelectorAll('[data-until]').forEach(tick), 1000)
  const SYNC_NOW = ['Đang đọc danh sách chat ẩn từ Zalo để chừa ra', 'Đang lấy danh sách chat đã lưu ở CRM', 'Đang gửi danh sách chat lên CRM']
  const TAB_WAITS = ['khong-co-tab', 'nhieu-tab', 'chua-co-hook', 'khac-tai-khoan']
  const WAIT_TEXT = {
    'dang-dung': 'Tiện ích đang dừng an toàn. Gỡ dừng ở màn chính thì tự chạy tiếp.',
    'chua-co-hook': 'Đang chờ tab Zalo tải xong. Nếu quá 1 phút, hãy tải lại tab Zalo.',
    'crm-tu-choi': 'CRM đang từ chối máy này, có thể tài khoản Zalo đã bị ngừng. Hãy hỏi Admin.',
    'crm-mat-mang': 'CRM chưa nhận được yêu cầu. Tin được giữ trên máy này và tiện ích tự thử lại.',
    'cho-ban-giao': 'Chờ các máy khác cập nhật. Nếu máy cũ không còn dùng, hãy thu hồi nó trong CRM.',
  }
  /** Ba việc chuẩn bị, dùng chung cho màn chuẩn bị, đầu màn chính và từng màn con. `state`: waiting | running | done; `now`: đang làm gì. */
  const tasks = () => {
    const { sync, syncDone = 0, syncTotal = 0, syncAt = -1, history: h, names: n, stopped } = state.setup?.steps || {}, now = state.setup?.now || {}, waiting = state.queueCount || 0
    const word = v => v === 'done' ? 'Xong' : v === 'waiting' ? 'Sắp bắt đầu' : 'Đang làm'
    const paused = state.history?.status === 'paused', halted = !!(state.halt || stopped), asking = !halted && !now.wait // đang vướng tab Zalo thì không nói là đang hỏi
    const noChats = sync !== 'done' && !n?.total && n?.state !== 'running' // chưa có danh sách chat thì "không thiếu tên nào" chưa phải là xong
    const old = h?.state || 'waiting', names = noChats ? 'waiting' : n?.state || 'waiting'
    const queue = waiting ? `${waiting} tin` : 'tin'
    const syncNow = (syncAt === 0 && TAB_WAITS.includes(now.wait)) || (syncAt === 2 && now.wait === 'nhieu-tab') ? 'Chờ tab Zalo' : syncAt > 0 && ['crm-tu-choi', 'crm-mat-mang'].includes(now.wait) ? 'Chờ CRM'
      : syncAt === 1 && stopped ? '' : syncAt === 3 ? `Đang gửi ${queue} lên CRM` : SYNC_NOW[syncAt]
    return [
      { id: 'chat', label: 'Đồng bộ chat', state: sync || 'running', value: syncDone, max: syncTotal, text: sync === 'done' ? 'Xong' : syncTotal ? `${syncDone}/${syncTotal} bước` : word(sync),
        now: sync === 'done' ? '' : [syncNow, waiting && !syncNow?.includes(queue) && `${waiting} tin chờ gửi`].filter(Boolean).join(' · ') },
      { id: 'old', label: 'Tin cũ', state: old, value: (h?.done || 0) + (h?.part || 0), max: h?.total || 0, text: old === 'running' ? `${h.done}/${h.total} nhóm · ${state.history?.messages || 0} tin${paused ? ' · tạm dừng' : ''}` : word(old),
        now: halted || paused ? '' : old === 'waiting' && now.startsAt ? { until: now.startsAt, before: 'Bắt đầu sau', after: 'Đang chờ tới lượt' } : old === 'running' && asking && now.group ? `Đang lấy tin của nhóm: ${now.group}` : '' },
      { id: 'names', label: 'Tên nhóm', state: names, value: n ? n.total - n.missing : 0, max: n?.total || 0, text: noChats ? word('waiting') : !n?.missing ? word(names) : names === 'done' ? `Đã hỏi hết, còn ${n.missing} nhóm chưa có tên` : `${n.total - n.missing}/${n.total} nhóm`,
        now: halted ? '' : noChats ? 'Chờ có danh sách chat' : names === 'running' && asking ? `Đang hỏi Zalo tên của ${n.left || n.missing} nhóm` : '' },
    ]
  }
  /** Nhịp hỏi Zalo chung cho tin cũ và tên nhóm. */
  const paceLine = list => state.halt || state.setup?.steps?.stopped || !state.setup?.now?.nextCallAt || state.setup.now.wait || !list.some(task => task.id !== 'chat' && task.state === 'running') ? ''
    : { until: state.setup.now.nextCallAt, before: 'Hỏi Zalo lần kế tiếp sau', after: 'Đang hỏi Zalo' }
  const waitLine = () => {
    const code = state.setup?.now?.wait
    if (!code || code === 'chua-biet-chat-an' || state.halt || state.setup.steps.stopped) return '' // bước đầu của Đồng bộ chat đã nói việc này
    return WAIT_TEXT[code] || `Đang chờ: ${core.stopText(code)}`
  }
  // Đã hỏi hết tên mà Zalo chưa trả đủ: thanh dừng ở phần đã có, không vẽ đầy.
  const drawBar = (bar, task) => setBar(bar, task.id === 'names' && task.state === 'done' && task.value < task.max ? { ...task, state: 'running' } : task)
  const taskBar = (parent, task) => drawBar(node('progress', null, parent), task)
  function drawRow(row, task) {
    row.className = `card step ${task.state}`
    setText(row.querySelector('.st'), task.text); drawBar(row.querySelector('progress'), task); setText(row.querySelector('.now'), task.now)
  }
  const taskRow = (parent, task, title = task.label) => { const row = node('div', null, parent); row.dataset.task = task.id; node('span', title, row); node('span', '', row, 'st'); node('progress', null, row); node('p', '', row, 'now'); drawRow(row, task) }
  const screenBar = (parent, id) => { if (state.setup) taskBar(parent, tasks().find(task => task.id === id)) }
  /** Đầu màn chính: việc nào chưa xong thì hiện thanh; xong hết thì ẩn và báo một câu cho trình đọc màn hình. */
  function drawWork() {
    const box = root.querySelector('[data-part="work"]'); if (!box) return
    const left = state.setup ? tasks().filter(task => task.state !== 'done') : [], list = box.querySelector('.rows'), note = box.querySelector('[role="status"]')
    const had = list.childElementCount > 0
    list.replaceChildren(); for (const task of left) taskRow(list, task)
    list.hidden = !left.length; setText(note, left.length ? waitLine() : had ? 'Đã đồng bộ xong' : note.textContent)
  }
  /** Dựng một lần rồi cập nhật tại chỗ: trạng thái tới liên tục, vẽ lại cả màn sẽ mất nút đang chọn và đọc lại từ đầu. */
  function lock() {
    if (!root.querySelector('[data-part="lock"]')) {
      clear(); header(root, '')
      const body = node('div', null, root, 'body lock'); body.dataset.part = 'lock'; node('h1', 'Đang chuẩn bị dữ liệu', body)
      for (const part of ['eta', 'pace']) node('p', '', body, 'muted').dataset.part = part
      tasks().forEach((task, index) => taskRow(body, task, `${index + 1}. ${task.label}`))
      node('div', null, body, 'acts').dataset.part = 'acts'
      const bar = node('div', null, root, 'bar'); button(bar, 'Kết nối', () => { mode = 'screen:connect'; screen('connect') }); const b = button(bar, 'Chép báo cáo', () => report(b)); button(bar, 'Ngắt kết nối', disconnect)
    }
    const part = id => root.querySelector(`[data-part="${id}"]`), list = tasks(), eta = state.setup?.etaMs
    setText(root.querySelector('.pill'), state.halt ? 'Dừng an toàn' : 'Đang chuẩn bị')
    setText(part('eta'), Number.isFinite(eta) && eta > 0 ? `Còn khoảng ${Math.ceil(eta / 60000)} phút. Hãy để tab Zalo mở.` : 'Hãy để tab Zalo mở.')
    setText(part('pace'), paceLine(list))
    for (const task of list) drawRow(root.querySelector(`[data-task="${task.id}"]`), task)
    const stopped = state.setup?.steps?.stopped, reason = state.halt?.reason || stopped, wait = waitLine(), resume = !state.halt && state.history?.status === 'paused'
    const acts = part('acts'), key = JSON.stringify([reason, wait, !!state.halt, resume, !!stopped]); if (acts.dataset.key === key) return
    acts.dataset.key = key; acts.replaceChildren()
    if (reason || wait) node('p', reason ? core.stopText(reason) : wait, acts, 'warnbox')
    if (state.halt) button(acts, 'Gỡ dừng an toàn', clearHalt)
    if (resume) button(acts, 'Tiếp tục', () => send({ type: 'history-resume' }))
    if (stopped) button(acts, 'Bỏ qua, dùng luôn', () => send({ type: 'setup-skip', uid: state.pairedUid }))
  }
  /** Hai bản tiện ích cùng chạy: báo ở trên mọi màn, vì lúc đó không có dữ liệu nào tới. */
  function drawBlocked(reason) {
    const box = document.getElementById('page-blocked')
    if (!reason) return box?.remove()
    if (box) return
    const next = document.createElement('p'); next.id = 'page-blocked'; next.className = 'warnbox'; next.setAttribute('role', 'alert'); next.textContent = 'Đang bật cả bản CRM và bản độc lập. Hãy tắt một trong hai tiện ích rồi tải lại tab Zalo.'; root.before(next)
  }
  /** Câu báo ở màn Tin mẫu; bản CRM không có nên dòng này luôn ẩn. */
  function drawReplyNotice() {
    const line = root.querySelector('[data-part="reply-notice"]')
    if (line) { line.textContent = state.replyNotice || ''; line.hidden = !state.replyNotice }
  }
  function applyState(next) {
    if (!next) return
    drawBlocked(next.pageBlocked)
    const previous = state, dest = target(next); state = next; friends.update(next); members.update(next); drawReplyNotice()
    // Bản độc lập: đổi phiên (vừa ẩn một chat) hoặc chưa biết chat ẩn thì mọi thứ đang hiện phải bỏ. Bản CRM không có hai trường này.
    const same = previous?.pairedUid === next.pairedUid && previous?.session === next.session && previous?.known === next.known
    if (dest === 'home' && (mode === 'home' || mode.startsWith('screen:')) && same) { if (mode === 'home') updateHome(); else if (mode === 'screen:old') drawOld(); else if (mode === 'screen:chat') drawChat(); else if (mode === 'screen:names') { const focused = root.contains(document.activeElement) ? document.activeElement.textContent : null; screen(mode.slice(7)); if (focused) [...root.querySelectorAll('button')].find(b => b.textContent === focused)?.focus() } return } // màn trạng thái không có ô nhập: vẽ lại tại chỗ
    // iframe kết nối tự nghe state-changed: dựng lại sẽ làm mất bước ghép đang dở.
    if (dest === 'connect' && mode === 'connect') return
    // Đang ở màn Kết nối CRM mở từ màn khoá/màn ô: giữ nguyên khi vẫn cùng UID đã ghép.
    if (mode === 'screen:connect' && next.connected && same) return
    invalidate(); mode = dest; if (dest === 'connect') iframe(); else if (dest === 'lock') lock(); else { home(); refreshView() }
  }
  // true khi trạng thái hiện giữ là mới (vừa áp, hoặc state-changed mới hơn đã áp); false khi get-state lỗi.
  async function refreshState() {
    const token = ++stateToken, next = await send({ type: 'get-state' })
    if (token !== stateToken) return true
    if (!next) { if (!state) { clear(); node('p', 'Không đọc được trạng thái tiện ích.', root); button(root, 'Thử lại', refresh) } return false }
    applyState(next); return true
  }
  /** Màn Thành viên nhóm chỉ cần biết nhóm nào đang mở trong Zalo. Bấm lướt qua nhiều nhóm thì đợi nhóm cuối, để không hỏi Zalo thừa. */
  async function followGroup(delay = 0) {
    const token = ++followToken, current = () => token === followToken && mode === 'screen:members'
    if (delay) { await new Promise(done => setTimeout(done, delay)); if (!current()) return }
    const answer = tabId == null ? null : await send({ type: 'panel-open-group', tabId })
    if (!current() || answer?.tabId !== tabId || answer.waiting || answer.session !== undefined && answer.session !== state.session) return
    if (answer.reload) return followGroup(FOLLOW_DELAY)
    members.follow(answer.group)
  }
  /** Lượt bấm đang đợi gì: tab Zalo, nhịp hỏi Zalo, hay hàng tin đang gửi. */
  const waitText = press => press.wait ? WAIT_TEXT[press.wait] || `Đang chờ: ${core.stopText(press.wait)}` : press.nextCallAt > Date.now() ? { until: press.nextCallAt, before: 'Hỏi Zalo sau', after: 'Đang hỏi Zalo' } : state.queueCount ? 'Đang gửi các tin đang chờ về CRM trước' : 'Đang hỏi Zalo'
  /** Đợt "Lấy thêm tin cũ" đã làm được bao nhiêu. */
  const roundCount = round => {
    if (!round || !(round.total + round.peopleTotal)) return ''
    const parts = [round.peopleTotal ? `${round.peopleDone}/${round.peopleTotal} lô tin cá nhân` : '', round.total ? `${round.done}/${round.total} nhóm` : ''].filter(Boolean).join(' · ')
    const got = [round.added ? `${round.added} tin nhóm mới` : '', round.tin ? `${round.tin} tin cá nhân` : ''].filter(Boolean).join(', ')
    const eta = round.status !== 'running' ? '' : round.overDay ? ' Nhiều hơn 200 lượt một ngày nên sẽ chạy tiếp vào hôm sau.' : ` Còn khoảng ${Math.ceil(round.etaMs / 60000)} phút.`
    return `${parts}.${got ? ` Đã lấy ${got}.` : ''}${round.failed ? ` Bỏ qua ${round.failed} nhóm vì Zalo không trả được tin.` : ''}${eta}`
  }
  /** Đợt đang làm gì hoặc vì sao dừng: chữ, hoặc đồng hồ đếm ngược. */
  const roundLine = round => {
    if (moreError) return core.moreText(moreError)
    if (!round) return 'Mỗi lần bấm lấy thêm tối đa 50 tin cũ cho mỗi nhóm và 5 lô tin của các chat cá nhân. Không cần mở từng chat, chỉ cần để tab Zalo mở.'
    if (round.status === 'running') return !round.wait && round.nextCallAt - Date.now() > 10 * 60000 ? `Đã đủ số lần hỏi Zalo. Tiện ích tự chạy tiếp lúc ${new Date(round.nextCallAt).toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' })}.` : waitText(round)
    if (round.status === 'paused') return round.reason === 'nguoi-dung' ? 'Đang tạm dừng. Bấm Tiếp tục để lấy nốt.' : `${core.moreText(round.reason)} Bấm Tiếp tục để lấy nốt.`
    return round.total + round.peopleTotal ? 'Đã xong. Bấm lần nữa để lấy tin cũ hơn.' : 'Đã hết tin cũ của mọi chat.'
  }
  const askMore = async () => {
    const token = viewToken; if (root.querySelector('[data-part="more"] button')?.getAttribute('aria-disabled') === 'true') return
    moreError = ''; const out = await send({ type: 'history-more' })
    if (token !== viewToken) return
    moreError = out?.ok ? '' : out?.reason || 'loi-crm'; drawOld()
  }
  /** Dựng một lần rồi cập nhật tại chỗ, để nút đang chọn và dòng trạng thái không bị thay mới. */
  function renderOld(body) {
    body.dataset.part = 'old'
    node('p', '', body).dataset.part = 'old-sum'; if (state.setup) node('progress', null, body)
    node('p', '', body, 'warnbox').dataset.part = 'old-stop'
    const auto = node('div', null, body, 'acts-row')
    button(auto, 'Tạm dừng', () => send({ type: 'history-pause' })); button(auto, 'Tiếp tục', () => { moreError = ''; send({ type: 'history-resume' }) })
    const box = node('section', null, body, 'card more'); box.dataset.part = 'more'
    node('h2', 'Tin cũ của mọi chat', box); node('p', '', box).dataset.part = 'more-count'
    button(box, 'Lấy thêm tin cũ', askMore, 'primary'); node('p', '', box, 'muted').setAttribute('role', 'status'); node('p', '', box, 'muted').dataset.part = 'more-people'
    drawOld()
  }
  function drawOld() {
    const part = id => root.querySelector(`[data-part="${id}"]`), box = part('more'); if (!box) return
    setText(part('old-sum'), `${oldSub()} nhóm đã lấy tin cũ · ${state.history?.messages || 0} tin`)
    const bar = part('old').querySelector('progress'); if (bar && state.setup) drawBar(bar, tasks().find(task => task.id === 'old'))
    const stop = state.history?.status === 'paused' && state.history.reason ? core.stopText(state.history.reason) : ''
    part('old-stop').hidden = !stop; setText(part('old-stop'), stop)
    const round = state.round, count = roundCount(round), people = round?.peopleReason ? `Tin cá nhân: ${core.oldChatsText(round.peopleReason)}` : ''
    part('more-count').hidden = !count; setText(part('more-count'), count)
    part('more-people').hidden = !people; setText(part('more-people'), people)
    box.querySelector('button').setAttribute('aria-disabled', String(round?.status === 'running')) // không dùng `disabled`: nút đang chọn sẽ mất chỗ đứng của bàn phím
    setText(box.querySelector('[role="status"]'), roundLine(round))
  }
  /** Lần bấm "Tải thêm chat cũ" đang tới đâu: chữ, hoặc đồng hồ đếm ngược. */
  const chatsLine = old => {
    if (chatsError) return core.oldChatsText(chatsError)
    if (old?.status === 'waiting') return waitText(old)
    if (old?.status === 'error') return core.oldChatsText(old.reason)
    if (old?.full) return core.oldChatsText('du-chat')
    const people = old?.part === 'people'
    const got = old?.status !== 'done' ? '' : old.added ? `Đã thêm ${old.added} ${people ? 'chat cá nhân' : 'nhóm'} cũ.${people ? '' : ' Tên và ảnh sẽ hiện dần.'}` : people ? 'Lô tin này không có chat cá nhân nào mới.' : 'Không có nhóm nào còn thiếu.'
    const next = old?.ended ? 'Zalo không trả thêm chat nào cũ hơn.' : !got ? 'Mỗi lần bấm hỏi Zalo một lần: lần đầu lấy các nhóm cũ, các lần sau lấy chat cá nhân cũ.' : people ? 'Bấm lần nữa để lấy chat cũ hơn.' : 'Bấm lần nữa để lấy chat cá nhân cũ.'
    return [got, next].filter(Boolean).join(' ')
  }
  const askChats = async () => {
    const token = viewToken; if (root.querySelector('[data-part="old-chats"] button')?.getAttribute('aria-disabled') === 'true') return
    chatsError = ''; const out = await send({ type: 'old-chats-more' })
    if (token !== viewToken) return
    chatsError = out?.ok ? '' : out?.reason || 'loi-crm'; drawChat()
  }
  /** Dựng một lần rồi cập nhật tại chỗ như màn Tin cũ. */
  function renderChat(body) {
    body.dataset.part = 'chat'
    node('p', '', body).dataset.part = 'chat-sum'; if (state.setup) node('progress', null, body)
    const box = node('section', null, body, 'card more'); box.dataset.part = 'old-chats'
    node('h2', 'Chat cũ', box); button(box, 'Tải thêm chat cũ', askChats, 'primary'); node('p', '', box, 'muted').setAttribute('role', 'status')
    node('div', null, body).dataset.part = 'chat-names'
    drawChat()
  }
  function drawChat() {
    const part = id => root.querySelector(`[data-part="${id}"]`), box = part('old-chats'); if (!box) return
    const chats = state.chats || [], old = state.oldChats, names = part('chat-names'), key = JSON.stringify(chats.map(chat => [chat.threadId, chat.name]))
    setText(part('chat-sum'), `${chats.length} chat · ${state.queueCount || 0} chờ`)
    const bar = part('chat').querySelector('progress'); if (bar && state.setup) drawBar(bar, tasks().find(task => task.id === 'chat'))
    box.querySelector('button').setAttribute('aria-disabled', String(old?.status === 'waiting' || !!old?.ended || !!old?.full))
    setText(box.querySelector('[role="status"]'), chatsLine(old))
    if (names.dataset.key !== key) { names.dataset.key = key; names.replaceChildren(); chatNames(names, chats) }
  }
  async function refreshView() {
    if (mode === 'screen:members' && open()) return followGroup(FOLLOW_DELAY)
    if (!open() || !(mode === 'home' || mode.startsWith('screen:')) || mode === 'screen:friends') return // màn này không đọc gì về chat đang mở
    const token = viewToken, result = await panel.load(tabId, token)
    if (token !== viewToken || !open()) return
    lastView = result
    if (mode === 'home') home(); else if (chatScreen() && !['screen:old', 'screen:chat'].includes(mode)) screen(mode.slice(7)) // không dựng lại iframe kết nối; màn Tin cũ và màn Chat không dùng phần khách
  }
  // Chờ trạng thái mới rồi mới đọc khách: trạng thái cũ (vd UID khác đã xong) không được mở đường cho panel-view khi nền đang khoá.
  // Lần làm mới mới hơn (viewToken đổi) tự đọc khách; state-changed đến giữa chừng cũng mới hơn get-state này.
  async function refresh() { invalidate(); const token = viewToken; if (mode === 'home') home(); else if (chatScreen()) screen(mode.slice(7)); if (await refreshState() && token === viewToken) refreshView() } // màn kết nối: không tải lại iframe giữa luồng ghép
  globalThis.ZaloPanelRefresh = refresh
  function screen(id) {
    clear(); const title = ({customer:'Khách đang chat', tags:'Thẻ', notes:'Ghi chú', history:'Lịch sử', replies:'Tin mẫu', chat:'Chat', old:'Tin cũ', names:'Tên nhóm', hidden:'Chat ẩn', connect:'Kết nối CRM', friends:'Kết bạn', members:'Thành viên nhóm'})[id] || id
    const line = node('div', null, root, 'head-line')
    button(line, title, () => { if (open()) { mode = 'home'; home(); if (!lastView) refreshView() } else { mode = ''; applyState(state) } }, 'head').prepend(icon('back', 18)); motionButton(line)
    if (id === 'connect') { const f = node('iframe', null, root); f.src = profile.connectPage; f.title = say(title); return }
    const body = node('div', null, root, 'body')
    if (id === 'friends') return friends.render(body, state)
    if (id === 'members') { members.render(body, state); followGroup(); return }
    if (['customer','tags','notes','history'].includes(id)) panel.renderCustomerScreen(body, id, lastView)
    else if (id === 'replies') { if (!['customer', 'group'].includes(lastView?.show)) node('p', lockedText(), body); else { node('p', '', body, 'muted').dataset.part = 'reply-notice'; drawReplyNotice(); panel.renderRepliesScreen(body, lastView) } }
    else if (id === 'hidden') node('p', 'Chat ẩn được lọc và không bao giờ rời trình duyệt.', body)
    else if (id === 'chat') renderChat(body)
    else if (id === 'old') renderOld(body)
    else if (id === 'names') { const missing = state.setup?.steps?.names?.missing || 0; node('p', namesAsked() ? (missing ? `Đã hỏi hết. Zalo chưa trả tên cho ${missing} nhóm` : 'Đã có tên mọi nhóm') : `Nhóm chưa có tên: ${namesSub()}`, body); screenBar(body, 'names'); button(body, 'Thử lấy tên nhóm', () => send({ type: 'group-names-retry' })) }
  }
  // Nền chặn mở khi seq cũ; bảng làm mới như các thao tác trong panel.js.
  async function crm(page) { if (!lastView || lastView.show === 'blocked') return; const r = await send({ type: 'panel-open-crm', tabId, seq: lastView.seq, ...(page ? { page } : {}) }); if (r?.error === 'stale' || r?.error === 'not-found' || r?.show === 'reload') refresh() }
  // Kho của Zalo Web có cả chat không còn trong danh sách nhân viên thấy; chat đó không có tên, và CRM chưa hiện khi chưa có tin.
  const chatNames = (body, chats) => {
    const named = chats.filter(chat => chat.name && chat.name !== chat.threadId && !chat.name.startsWith('Nhóm chưa rõ tên'))
    if (named.length < chats.length) node('p', `${chats.length - named.length} chat chưa có tên nên CRM chưa hiện khi chưa có tin. Cuộn chậm danh sách chat trong Zalo từ trên xuống để lấy tên và ảnh. Chat Zalo Web còn lưu mà bạn không thấy trong danh sách thì vẫn không có tên.`, body, 'muted')
    for (const chat of named) node('p', chat.name, body)
  }
  const oldSub = () => `${state.history?.groupsDone || 0}/${state.history?.groupsTotal || 0}`
  // Đã hỏi hết chưa chắc đã đủ tên: Zalo có thể không trả tên cho vài nhóm.
  const namesAsked = () => { const n = state.setup?.steps?.names; return n ? n.state === 'done' : state.groupNames?.status === 'done' }
  const namesSub = () => { const n = state.setup?.steps?.names; return n?.missing ? `còn ${n.missing}` : namesAsked() ? 'xong' : n ? 'còn 0' : '' }
  /* Đưa bạn bè lên CRM (1.19.0): thẻ hỏi khi chưa trả lời; công tắc khi đã trả lời hoặc đang chờ xoá. */
  let agreeing = false, declining = false, peopleTurn = 0 // lời bật và lời tắt đang chờ trả lời; số của lần bấm mới nhất
  let peopleNote = null // câu báo sau một lần bấm, chỉ còn đúng khi lựa chọn chưa đổi tiếp
  const peopleKey = p => JSON.stringify([state.pairedUid, p?.choice, p?.version, p?.pendingOff])
  const sentWhen = at => {
    const date = new Date(at), time = date.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' })
    return date.toDateString() === new Date().toDateString() ? time : `${time} ${date.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' })}`
  }
  const shareLine = p => p.pendingOff ? 'Đang chờ xoá trên CRM' : p.choice !== 'dong-y' ? ''
    : p.error === 'het-han-ngay' ? 'Hôm nay đã hết lượt đọc danh sách, mai thử lại' : p.error ? 'Chưa gửi được, sẽ thử lại sau'
    : p.cut ? `Đã gửi ${p.count.toLocaleString('vi-VN')} người · Chỉ đưa 5.000 người đầu` : p.at ? `Đã gửi ${p.count.toLocaleString('vi-VN')} người · ${sentWhen(p.at)}` : 'Đang đợi đọc danh sách bạn bè'
  /* Một lần bấm chỉ được là một câu trả lời: không để Enter lặp hay cú bấm thứ hai thành lựa chọn ngược lại. */
  const SETTLE_MS = 700
  let settledAt = 0 // công tắc vừa thay thẻ: chưa nhận bấm, kẻo cú bấm đang dở rơi trúng nó
  const choiceButton = (parent, text, fn, cls) => {
    const b = button(parent, text, event => { if (event.detail <= 1) fn() }, cls) // detail > 1: cú thứ hai của bấm đúp
    b.onkeydown = event => { if (event.repeat && (event.key === 'Enter' || event.key === ' ')) event.preventDefault() }
    return b
  }
  /* Lời từ chối luôn được nhận, kể cả khi lời bật còn chờ CRM; lời bật thì đợi mọi lời trước xong. */
  async function answerPeople(on) {
    if (declining || on && agreeing) return
    const turn = ++peopleTurn
    on ? agreeing = true : declining = true
    try {
      peopleNote = null; drawPeople()
      await sendPeopleChoice(on, turn)
    } finally { on ? agreeing = false : declining = false; drawPeople() }
  }
  async function sendPeopleChoice(on, turn) {
    const reply = await send({ type: 'people-share', uid: state.pairedUid, on, version: state.people.version })
    await refreshState() // vẽ theo lựa chọn và phiên bản mới; không tự gửi lại
    if (turn !== peopleTurn) return // đã bấm tiếp: câu báo của lần này không còn đúng
    const p = state.people
    // Tắt mà CRM chưa xác nhận thì ý định đã được giữ: dòng "Đang chờ xoá" đã nói đủ.
    const text = reply?.ok || reply?.reason === 'chua-ghep' || (!on && p?.pendingOff) ? '' : reply?.reason === 'da-doi' ? 'Lựa chọn vừa được đổi ở máy khác. Xem lại rồi bấm lần nữa.' : 'Chưa đổi được, hãy thử lại.'
    peopleNote = text ? { text, key: peopleKey(p) } : null
  }
  function buildCard(box) {
    const card = node('section', null, box); node('h2', 'Đưa bạn bè Zalo lên CRM?', card)
    node('p', 'Để nhân viên tìm và nhắn cho người đã kết bạn, tiện ích sẽ gửi lên CRM:', card)
    const list = node('ul', null, card); for (const item of ['tên và ảnh của tất cả bạn bè trong tài khoản này;', 'ảnh của người đã nhắn trong các nhóm.']) node('li', item, list)
    node('p', 'Mọi nhân viên vào được Inbox của CRM đều xem được. Không gửi trường số điện thoại (nhưng tên bạn tự đặt có thể chứa số), không gửi chat ẩn.', card)
    node('p', 'Nếu tài khoản có bạn bè riêng tư, hãy ẩn chat với họ trong Zalo trước, hoặc bấm "Không đưa lên".', card)
    // Hai nút giống hệt nhau, không chọn sẵn: người giữ tài khoản phải tự quyết.
    const acts = node('div', null, card, 'acts-row'); choiceButton(acts, 'Đồng ý đưa lên', () => answerPeople(true)); choiceButton(acts, 'Không đưa lên', () => answerPeople(false)).dataset.refuses = 'true'
  }
  function buildSwitch(box) {
    const section = node('section', null, box), toggle = choiceButton(section, '', () => { if (Date.now() >= settledAt) answerPeople(toggle.getAttribute('aria-checked') !== 'true') }, 'switch')
    section.tabIndex = -1; section.setAttribute('aria-label', say('Đưa bạn bè lên CRM')) // chỗ đứng của bàn phím sau khi trả lời thẻ: Enter ở đây không làm gì
    toggle.classList.remove('btn-outline-primary'); toggle.setAttribute('role', 'switch'); toggle.setAttribute('aria-describedby', 'people-status people-note')
    node('span', 'Đưa bạn bè lên CRM', toggle); node('span', null, toggle, 'track').setAttribute('aria-hidden', 'true')
    const status = node('p', '', section, 'muted'); status.id = 'people-status'; status.dataset.part = 'status'; status.setAttribute('role', 'status')
  }
  /** Cập nhật tại chỗ; chỉ dựng lại khi đổi giữa thẻ và công tắc. */
  function drawPeople() {
    const box = root.querySelector('[data-part="people"]'); if (!box) return
    const p = profile.people ? state.people : null, kind = !p ? '' : !p.pendingOff && p.choice === 'chua-tra-loi' ? 'card' : 'switch'
    if (box.dataset.kind !== kind) {
      const held = box.contains(document.activeElement)
      if (box.dataset.kind === 'card' && kind === 'switch') settledAt = Date.now() + SETTLE_MS
      box.dataset.kind = kind; box.replaceChildren()
      if (kind) {
        kind === 'card' ? buildCard(box) : buildSwitch(box)
        const note = node('p', '', box.firstElementChild, 'muted'); note.id = 'people-note'; note.dataset.part = 'note'; note.setAttribute('role', 'status')
        // Nút vừa bấm không còn nữa: giữ bàn phím ở khung, không phải ở công tắc.
        if (held) { const section = box.firstElementChild; section.tabIndex = -1; section.focus() }
      }
    }
    if (!kind) return
    if (kind === 'switch') {
      const toggle = box.querySelector('[role="switch"]'), on = !p.pendingOff && p.choice === 'dong-y'
      toggle.setAttribute('aria-checked', String(on)); toggle.dataset.refuses = String(on) // đang bật thì bấm là tắt
      setText(box.querySelector('[data-part="status"]'), shareLine(p))
    }
    // aria-disabled chứ không disabled: nút đang chọn vẫn giữ bàn phím trong lúc chờ CRM.
    for (const b of box.querySelectorAll('button')) b.setAttribute('aria-disabled', String(declining || agreeing && b.dataset.refuses !== 'true'))
    setText(box.querySelector('[data-part="note"]'), peopleNote?.key === peopleKey(p) ? peopleNote.text : '')
  }
  /** Phụ đề của các ô theo trạng thái, không theo chat đang mở. */
  const tileSubs = () => ({ friends: friends.sub(), chat: `${state.chats?.length || 0} chat · ${state.queueCount || 0} chờ`, old: oldSub(), names: namesSub(), connect: state.crmName || '', halt: state.halt ? core.stopText(state.halt.reason) : '' })
  const homeContext = () => ({ state, view: lastView, blocked: !lastView || ['blocked', 'no-chat', 'not-paired'].includes(lastView.show), subs: tileSubs() })
  function drawNotice() {
    const box = root.querySelector('[data-part="notice"]'), next = profile.notice(homeContext()), key = JSON.stringify(next); if (!box || box.dataset.key === key) return
    box.dataset.key = key; box.replaceChildren(); box.hidden = !next
    if (next) button(box, next.text, () => act(next.action))
  }
  function updateHome() {
    const subs = tileSubs()
    for (const [id, text] of Object.entries(subs)) { const el = root.querySelector(`[data-tile="${id}"] .sub`); if (el) el.textContent = say(text) }
    drawWork(); drawPeople(); drawNotice()
    root.querySelector('[data-tile="old"]')?.classList.toggle('warning', !!state.halt)
    const existing = root.querySelector('[data-tile="halt"]')
    if (!state.halt) existing?.remove()
    else if (!existing) { const grid = root.querySelector('[data-tile="disconnect"]')?.parentElement; if (grid) { const tile = button(grid, '', clearHalt, 'tile'); tile.dataset.tile = 'halt'; node('span', null, tile, 'ic').append(icon('shield', 18)); const content = node('span', null, tile); node('span', 'Gỡ dừng an toàn', content, 'lb'); node('span', core.stopText(state.halt.reason), content, 'sub') } }
    root.querySelector('input.search')?.oninput?.() // ô vừa thêm/bớt cũng theo bộ lọc đang gõ
  }
  /** Vì sao ô khách đang khoá: chờ trang Zalo, chưa bấm chat nào, hay chat không được hiện. */
  const lockedText = () => !lastView || lastView.waiting ? 'Đang chờ tab Zalo' : lastView.show === 'no-chat' ? 'Bấm một chat trong Zalo' : lastView.show === 'not-paired' ? 'Chưa kết nối CRM' : 'Không hiện cho chat này'
  const NEEDS_CHAT = ['customer', 'tags', 'notes', 'history'] // ô chỉ dùng được khi đang mở một chat
  const act = action => action === 'refresh' ? refresh() : action === 'open-crm' ? crm() : profile.openPage ? profile.openPage(action.slice('page:'.length)) : crm(action.slice('page:'.length))
  function home() {
    clear(); header(root, '● Đã kết nối'); const body = node('div', null, root, 'body'); node('div', null, body).dataset.part = 'people'; drawPeople(); const search = node('input', null, body, 'search'); search.type = 'search'; search.placeholder = say('Tìm chức năng…')
    node('div', null, body, 'warnbox').dataset.part = 'notice'; drawNotice()
    const work = node('div', null, body, 'work'); work.dataset.part = 'work'; node('div', null, work, 'rows'); node('p', '', work, 'muted').setAttribute('role', 'status'); drawWork()
    const context = homeContext(), groups = profile.groups(context)
    for (const [name, items] of groups) { const section = node('section', null, body, 'sec'); const heading = button(section, name, () => { section.dataset.collapsed = section.dataset.collapsed ? '' : '1'; search.oninput() }, 'sh'); heading.append(icon('chevron-up', 14)); const grid = node('div', null, section, 'grid'); for (const [shape,label,id,sub] of items) {
      const off = id === 'disabled' || (NEEDS_CHAT.includes(id) && context.blocked); const tile = button(grid, '', () => { if (off) return; if (id === 'report') return report(tile); if (id === 'disconnect') return disconnect(); if (id === 'halt') return clearHalt(); if (id === 'inbox' || id === 'customers') return crm(id); if (id.startsWith('page:')) return act(id); mode = `screen:${id}`; screen(id) }, `tile${off ? ' off' : ''}${id === 'old' && state.halt ? ' warning' : ''}`)
      tile.dataset.tile = id; node('span', null, tile, 'ic').append(icon(shape, 18)); const content = node('span', null, tile); node('span', label, content, 'lb'); node('span', off && id !== 'disabled' ? lockedText() : sub, content, 'sub')
    } }
    // Đọc ô từ DOM mỗi lần lọc: ô Gỡ dừng an toàn có thể được updateHome() thêm sau lần vẽ này.
    search.oninput = () => { for (const tile of body.querySelectorAll('.tile')) tile.hidden = !core.matchFeature(tile.querySelector('.lb')?.textContent || '', search.value); for (const section of body.querySelectorAll('.sec')) { section.hidden = ![...section.querySelectorAll('.tile')].some(t => !t.hidden); section.querySelector('.grid').hidden = !!section.dataset.collapsed && !search.value.trim() } } // thu gọn là lựa chọn của người dùng (data-collapsed); đang tìm thì tạm mở, xoá chữ thì trả về
    const bar = node('div', null, root, 'bar'); for (const [shape, label, action] of profile.bar(context)) button(bar, label, () => act(action)).prepend(icon(shape))
  }
  friends.onChange(() => { if (mode === 'home' && state) updateHome(); members.update() })
  members.onFollow(() => { mode = 'screen:friends'; screen('friends') })
  chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') { ++stateToken; applyState(message.state) } else if (message?.type === 'panel-changed' && message.tabId === tabId) refresh(); else if (message?.type === 'friend-changed' && message.tabId === tabId) { if (lastView) lastView.friend = message.friend; panel.setFriend(message.friend) } })
  // Chỉ theo tab của cửa sổ chứa bảng: CRM mở hay được đưa lên ở cửa sổ khác không được kéo bảng rời tab Zalo.
  let ownWindow = null
  const early = new Map() // cửa sổ → tab được chọn trong lúc chưa biết bảng thuộc cửa sổ nào
  chrome.tabs.onActivated.addListener(info => { if (pinned !== null) return; if (ownWindow === null) { early.set(info.windowId, info.tabId); return } if (info.windowId !== ownWindow) return; tabId = info.tabId; refresh() })
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') refresh() })
  ;(async () => { if (pinned === null) { const [tab] = await chrome.tabs.query({ active: true, currentWindow: true }).catch(() => []); ownWindow = tab?.windowId ?? null; if (tabId === null) tabId = early.get(ownWindow) ?? tab?.id ?? null } await refreshState() })()
})()
