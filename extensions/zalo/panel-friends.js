'use strict'
// Màn "Kết bạn": chọn người, soạn lời chào, theo dõi lượt gửi. Mọi quyền và luật gửi do CRM và phần nền giữ; màn chỉ hỏi và hiện.
// Dựng một lần khi mở, sau đó chỉ sửa từng phần, nên lựa chọn và chữ đang gõ không mất khi có tin nhắn mới hay đổi chat.
;(() => {
  const core = globalThis.ZaloExtensionCore, sheet = globalThis.ZaloSheet, { say: T } = globalThis.ZaloUi
  const MAX_PEOPLE = 200, MAX_MESSAGE = 150, MAX_FILE = 2 * 1024 * 1024, SHOWN = 100
  const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = T(text); if (cls) e.className = cls; globalThis.ZaloUi.dress(e); parent?.append(e); return e }
  const button = (parent, text, fn, cls) => { const b = node('button', text, parent, cls); b.type = 'button'; b.addEventListener('click', fn); return b }
  const send = message => chrome.runtime.sendMessage(message).catch(() => null)

  const ITEM = { queued: 'Chờ', looking: 'Đang tìm', found: 'Đang gửi', sending: 'Đang gửi', invited: 'Đã mời', friend: 'Đã là bạn', not_found: 'Không tìm thấy', unavailable: 'Không mời được', unknown: 'Không rõ', cancelled: 'Đã huỷ' }
  const PERSON = { ...ITEM, none: 'Chưa mời', in_batch: 'Đang trong lượt gửi', no_contact: 'Không liên hệ Zalo' }
  const WAITING = ['queued', 'looking', 'found', 'sending']
  const FAILED = { 'need-crm': 'Mở CRM và đăng nhập để dùng màn này.', forbidden: 'Bạn không có quyền dùng phần này.', locked: 'Tiện ích đang chuẩn bị dữ liệu, chờ xong rồi thử lại.' }
  const SHEET_ERROR = { 'qua-lon': 'Tệp lớn hơn 2 MB.', 'qua-nhieu-dong': 'Tệp có hơn 1.000 dòng, hãy tách nhỏ.', trong: 'Tệp không có dữ liệu.' }
  const REFUSED = {
    CONSENT_REQUIRED: 'Cần tick xác nhận trước khi gửi.', MESSAGE_REQUIRED: 'Lời chào trống hoặc quá dài.', MESSAGE_LENGTH: `Lời chào sau khi thay tên dài quá ${MAX_MESSAGE} ký tự`,
    RECIPIENT_COUNT: `Mỗi lượt từ 1 đến ${MAX_PEOPLE} người.`, NO_RECIPIENT: 'Không còn ai trong danh sách mời được.', TEST_PHONES_ONLY: 'Đang ở chế độ thử, chỉ mời được các số thử. Ngoài danh sách thử',
    FRIEND_INVITE_OFF: 'CRM chưa bật gửi lời mời kết bạn.', BATCH_OPEN: 'Tài khoản Zalo này đang có một lượt gửi chưa xong.', BATCH_STATE: 'Lượt gửi đã đổi trạng thái.', CHANNEL_DISCONNECTED: 'Tài khoản Zalo này vừa ngắt khỏi CRM, hãy kết nối lại.', CUSTOMERS_CHANGED: 'Có khách vừa bị xoá hoặc gộp trong CRM. Bấm gửi lại để bỏ qua những người đó.', GROUP_INVALID: 'Nhóm này không mời được.', MEMBER_INVALID: 'Danh sách có người không mời được, hãy mở lại nhóm.', REQUEST_ID_USED: 'Yêu cầu trước đã được dùng, hãy bấm gửi lại.', STAFF_CHANGED: 'Nhân viên khác vừa đăng nhập CRM, hãy chọn và xác nhận lại.',
  }

  const fresh = key => ({
    key, staffId: null, login: undefined, unverified: true, current: null, currentError: '', seq: null, source: 'crm', excel: null, search: '', items: [], total: 0, page: 0, loaded: false, listError: '', selected: new Map(), dropped: null, known: new Map(),
    message: '', consent: false, requestId: crypto.randomUUID(), unsure: false, sending: false, sendError: '', replies: null, file: null, note: '',
  })
  let s = fresh(''), state = null, ui = null, changed = () => {}, currentToken = 0, listToken = 0, fileToken = 0, selectToken = 0, refreshToken = 0, askSeq = 0, searchTimer = 0, retryTimer = 0

  /** Lệnh kết bạn luôn kèm lần đăng nhập CRM mà màn đang hiện: đã đổi người thì phần nền từ chối, không làm dưới tên người khác. */
  // Chưa biết ai đang đăng nhập thì chỉ được hỏi `friends-current`: việc dở của người trước (vd tệp Excel đang đọc) không chạy tiếp dưới phiên mới.
  const ask = async message => s.unverified && message.type !== 'friends-current' ? { error: 'need-crm' } : send({ ...message, login: s.login ?? null })
  const keyOf = next => next?.connected ? `${next.crmOrigin}|${next.pairedUid}` : ''
  const phoneText = phone => String(phone || '').replace(/^\+84(\d{3})(\d{3})(\d{3})$/, '0$1 $2 $3')
  const dayText = value => { const at = new Date(value); return value && !Number.isNaN(at.getTime()) ? at.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' }) : '' }
  const greet = (message, name) => core.expandQuickReply(message, { customerName: name, employeeName: s.current?.staffName || '', channelName: s.current?.channelName || '' }).trim()
  const expand = name => greet(s.message, name)
  const batchOpen = () => ['running', 'paused'].includes(s.current?.batch?.status)
  const finished = batch => batch.total - WAITING.reduce((sum, status) => sum + (batch.counts?.[status] || 0), 0)
  const refusal = answer => FAILED[answer?.error] || REFUSED[answer?.data?.code] || (answer?.error === 'invalid' ? 'CRM không nhận yêu cầu này.' : 'Không gọi được CRM, hãy thử lại.')
  const namesOf = (ids, people) => { const names = (ids || []).map(id => people.get(id)?.name).filter(Boolean); return names.length ? `: ${names.slice(0, 5).join(', ')}${names.length > 5 ? ` và ${names.length - 5} người khác` : ''}.` : '.' }
  /** Số ngày cần để gửi xong `count` người khi hôm nay còn `left` và mỗi ngày tối đa 30. */
  const daysNeeded = (count, left) => (left > 0 ? 1 : 0) + Math.ceil(Math.max(0, count - left) / 30)

  /** Dòng phụ của ô trên màn chính. */
  function sub() {
    const { current } = s
    if (!current) return s.currentError === 'need-crm' ? 'Mở CRM để dùng' : ''
    const { batch } = current
    if (batch?.status === 'running') return `Đang gửi ${finished(batch)}/${batch.total}`
    if (batch?.status === 'paused') return `Tạm dừng ${finished(batch)}/${batch.total}`
    return current.mode === 'Off' ? 'Chưa bật' : `còn ${current.remainingToday} lời mời hôm nay`
  }

  /** Chưa biết ai đang đăng nhập CRM: ẩn khách, lựa chọn và tiến độ cho tới khi `friends-current` trả lời được. */
  function hide() { ++currentToken; s.unverified = true; s.current = null }
  /** Đăng nhập CRM vừa đổi (đăng xuất, thẻ bị từ chối, thẻ mới): có thể là người khác. */
  function noteLogin(next) {
    const login = next?.friends?.login ?? null, known = s.login !== undefined
    if (login === s.login) return
    s.login = login
    if (known) { hide(); s.seq = null; drawProgress(); drawCompose(); changed() }
  }
  /** CRM từ chối quyền: người đang đăng nhập không phải người đã đọc danh sách, nên bỏ hết dữ liệu đang giữ. */
  function forget() {
    const { seq } = s
    reset(s.key); Object.assign(s, { seq, currentError: 'forbidden' })
    if (ui) { ui.search.value = ui.message.value = ''; drawSource(); drawSheet(); drawList(); drawReplies(); drawProgress(); drawCompose() }
    changed()
  }
  async function loadCurrent() {
    clearTimeout(retryTimer)
    const token = ++currentToken, mine = s
    const answer = await ask({ type: 'friends-current' })
    if (token !== currentToken || mine !== s) return
    // Người khác đăng nhập CRM: phần đang chọn, lời chào và xác nhận là của người trước nên bỏ hết.
    if (answer?.ok && s.staffId && answer.data.staffId !== s.staffId) {
      reset(s.key); Object.assign(s, { current: answer.data, staffId: answer.data.staffId, unverified: false, sendError: REFUSED.STAFF_CHANGED })
      if (ui?.root.isConnected) render(ui.root)
      changed(); return
    }
    const wasOpen = batchOpen(), wasHidden = s.unverified
    if (answer?.ok) { s.current = answer.data; s.staffId = answer.data.staffId; s.currentError = ''; s.unverified = false }
    else {
      s.currentError = answer?.error || 'network'
      if (s.currentError === 'forbidden') return forget()
      if (s.currentError === 'need-crm') hide()
      else if (s.unverified) retryTimer = setTimeout(() => { if (mine === s && ui?.root.isConnected) loadCurrent() }, 10000)
    }
    drawProgress(); drawCompose(); changed()
    if (wasHidden && answer?.ok && ui?.root.isConnected) { loadList(); if (!s.replies) loadReplies() }
    if (wasOpen && !batchOpen()) refreshRows()
  }

  // ── Danh sách bạn bè (dùng chung với màn Thành viên nhóm) ─────────────────────────
  const CONTACT_PROBLEM = {
    'crm-cu': 'CRM chưa cập nhật bản có phần này. Nhờ quản trị viên cập nhật CRM.', 'loi-crm': 'Không gọi được CRM, tiện ích sẽ tự thử lại.', 'het-han-ngay': 'Hôm nay đã dùng hết số lần hỏi Zalo, mai cập nhật tiếp.',
    'het-han-gio': 'Giờ này đã dùng hết số lần hỏi Zalo, tiện ích sẽ tự thử lại.', 'khong-phai-may-chinh': 'Máy khác của tài khoản này đang làm việc với Zalo.', 'chua-san-sang': 'Tiện ích đang chuẩn bị dữ liệu, sẽ tự thử lại.', 'khac-tai-khoan': 'Tab Zalo vừa đổi tài khoản, hãy cập nhật lại.',
  }
  const when = at => new Date(at).toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit' })
  /** Dòng "Danh sách bạn bè" và nút cập nhật. Trả hàm vẽ lại theo trạng thái mới. */
  function contactRow(parent) {
    const box = node('div', null, parent, 'contacts'); box.dataset.part = 'contacts'
    const text = node('p', '', box, 'muted'), problem = node('p', '', box, 'warnbox'); text.setAttribute('role', 'status'); problem.setAttribute('role', 'status')
    // aria-disabled thay cho disabled: vừa bấm xong con trỏ bàn phím vẫn ở nút.
    const again = button(box, '', async () => {
      if (again.getAttribute('aria-disabled') === 'true') return
      again.setAttribute('aria-disabled', 'true')
      const answer = await send({ type: 'contacts-refresh' })
      if (!answer?.ok) { draw(state); say(problem, answer?.reason === 'dang-dung' ? 'Zalo đang dừng an toàn, gỡ dừng rồi cập nhật lại.' : 'Chưa cập nhật được, hãy thử lại.') }
    }); again.dataset.action = 'contacts-refresh'
    const say = (element, words) => { const value = T(words); if (element.textContent !== value) element.textContent = value; element.hidden = !value }
    const draw = next => {
      const contacts = next?.contacts, busy = !!contacts && contacts.status !== 'idle'
      box.hidden = !contacts; if (!contacts) return
      say(text, contacts.at ? `Danh sách bạn bè: ${contacts.count.toLocaleString('vi-VN')} người, lấy lúc ${when(contacts.at)}.` : 'Chưa lấy danh sách bạn bè, nên có thể chưa nhận ra người đã là bạn.')
      say(problem, contacts.error ? CONTACT_PROBLEM[contacts.error] || core.stopText(contacts.error) : '')
      const label = contacts.status === 'running' ? 'Đang cập nhật…' : busy ? 'Đang chờ tới lượt…' : 'Cập nhật bạn bè'
      if (again.textContent !== T(label)) again.textContent = T(label)
      again.setAttribute('aria-disabled', String(busy))
    }
    draw(state)
    return draw
  }

  /** Gọi mỗi khi có trạng thái mới. Chỉ phần tiến độ được vẽ lại. */
  function update(next) {
    const before = state?.contacts
    state = next
    if (ui?.root.isConnected) {
      ui.contacts?.(next)
      // Có danh sách bạn bè mới: hỏi lại các dòng đang hiện, ai đã là bạn thì khoá.
      if (before && next?.contacts && (before.at !== next.contacts.at || before.count !== next.contacts.count) && !s.unverified) refreshRows()
    }
    if (s.key !== keyOf(next)) { reset(keyOf(next)); if (ui?.root.isConnected) render(ui.root, next) }
    noteLogin(next)
    if (!next?.connected || !['done', 'skipped'].includes(next.setup?.status)) return
    const seq = next.friends?.seq ?? 0
    if (seq !== s.seq) { s.seq = seq; loadCurrent() } else drawProgress()
  }
  function reset(key) { ++currentToken; ++listToken; ++fileToken; ++selectToken; clearTimeout(searchTimer); clearTimeout(retryTimer); const { login } = s, same = s.key === key; s = fresh(key); if (same) s.login = login }

  // ── Dựng màn ───────────────────────────────────────────────────────────────────
  function render(root, next) {
    if (next) { state = next; if (s.key !== keyOf(next)) reset(keyOf(next)); noteLogin(next) }
    root.replaceChildren()
    ui = { root }
    ui.alert = node('div', null, root, 'warnbox'); ui.alert.dataset.part = 'alert'
    ui.alertText = node('p', '', ui.alert); ui.clearHalt = button(ui.alert, 'Gỡ dừng an toàn', async () => { if (!state?.halt) return; ui.clearHalt.disabled = true; await send({ type: 'halt-clear', link: state.halt.link, haltSeq: state.halt.haltSeq }); ui.clearHalt.disabled = false })

    ui.progress = node('section', null, root); ui.progress.dataset.part = 'progress'
    ui.progressText = node('p', '', ui.progress); ui.progressReason = node('p', '', ui.progress, 'muted')
    const controls = node('div', null, ui.progress, 'acts-row')
    ui.pause = button(controls, 'Tạm dừng', () => change('pause')); ui.resume = button(controls, 'Tiếp tục', () => change('resume'))
    ui.cancel = button(controls, 'Huỷ phần còn lại', () => { if (confirm(T('Huỷ mọi lời mời chưa gửi trong lượt này?'))) change('cancel') })
    const details = node('details', null, ui.progress); node('summary', 'Xem từng người', details); ui.progressRows = node('div', null, details, 'people')

    const pick = ui.pick = node('section', null, root); pick.dataset.part = 'pick'
    ui.contacts = contactRow(pick)
    const bar = node('div', null, pick, 'acts-row')
    ui.source = node('select', null, bar); ui.source.setAttribute('aria-label', T('Nguồn')); ui.source.addEventListener('change', () => { s.source = ui.source.value; emptyList(); loadList() })
    ui.import = button(bar, 'Nhập Excel', () => ui.file.click()); ui.import.prepend(globalThis.ZaloIcons.icon('upload'))
    ui.file = node('input', null, bar); ui.file.type = 'file'; ui.file.accept = '.xlsx,.csv'; ui.file.hidden = true
    ui.file.addEventListener('change', () => { const file = ui.file.files[0]; if (file) readFile(file); ui.file.value = '' })
    ui.search = node('input', null, pick, 'search'); ui.search.type = 'search'; ui.search.placeholder = T('Tìm tên hoặc số điện thoại'); ui.search.maxLength = 100; ui.search.value = s.search
    ui.search.addEventListener('input', () => { s.search = ui.search.value; clearTimeout(searchTimer); if (s.source === 'excel') return drawList(); ++listToken; ++selectToken; emptyList(); searchTimer = setTimeout(loadList, 300) })
    ui.sheet = node('div', null, pick); ui.sheet.dataset.part = 'sheet'
    // Hai nút riêng: chọn thêm theo bộ lọc đang xem, và bỏ hết mọi người đã chọn (kể cả ở bộ lọc trước). Một ô tick không nói rõ được hai việc này.
    const all = node('div', null, pick, 'acts-row'); ui.all = button(all, '', selectAll); ui.all.dataset.action = 'pick-all'; ui.none = button(all, 'Bỏ chọn', clearSelection); ui.none.dataset.action = 'pick-none'
    ui.rows = node('div', null, pick, 'people'); ui.rows.dataset.part = 'people'
    ui.more = button(pick, 'Xem thêm', () => s.source === 'excel' ? (s.page++, drawList()) : loadList(true))
    ui.listNote = node('p', '', pick, 'muted')

    const compose = ui.compose = node('section', null, root); compose.dataset.part = 'compose'
    ui.reply = node('select', null, compose); ui.reply.setAttribute('aria-label', T('Tin mẫu')); ui.reply.addEventListener('change', () => { const row = s.replies?.[Number(ui.reply.value)]; if (row && ui.reply.value !== '') { s.message = ui.message.value = row.content || ''; s.sendError = '' } ui.reply.value = ''; drawCompose() })
    const label = node('label', 'Lời chào', compose); ui.message = node('textarea', null, label); ui.message.rows = 3; ui.message.maxLength = 2000; ui.message.value = s.message
    ui.message.addEventListener('input', () => { s.message = ui.message.value; s.sendError = ''; drawCompose() })
    ui.preview = node('p', '', compose, 'muted'); ui.tooLong = node('p', '', compose, 'warnbox')
    const consent = node('label', null, compose, 'person'); ui.consent = node('input', null, consent, 'form-check-input'); ui.consent.type = 'checkbox'; ui.consent.checked = s.consent; node('span', 'Những người này đã cho số và biết trung tâm sẽ liên hệ qua Zalo', consent)
    ui.consent.addEventListener('change', () => { s.consent = ui.consent.checked; drawCompose() })
    ui.send = button(compose, '', create, 'primary'); ui.send.dataset.action = 'send'
    ui.left = node('p', '', compose, 'muted'); ui.sendNote = node('p', '', compose, 'warnbox')

    drawSource(); drawSheet(); drawList(); drawReplies(); drawProgress(); drawCompose()
    s.seq = state?.friends?.seq ?? 0
    loadCurrent(); if (!s.unverified) { loadList(); if (!s.replies) loadReplies() } // chưa biết ai đang đăng nhập thì chờ `loadCurrent`
  }

  // ── Tiến độ ────────────────────────────────────────────────────────────────────
  /** Ẩn hay hiện phần chọn và soạn; con trỏ đang gõ trở lại chỗ cũ khi hiện lại. */
  function show() {
    if (s.unverified && !ui.pick.hidden) ui.focused = document.activeElement
    ui.pick.hidden = ui.compose.hidden = s.unverified
    if (!s.unverified && ui.focused) { if (ui.focused.isConnected && document.activeElement === document.body) ui.focused.focus(); ui.focused = null }
  }
  function drawProgress() {
    if (!ui) return
    const { current } = s, batch = current?.batch, halt = state?.halt
    const off = current?.mode === 'Off' ? 'CRM chưa bật gửi lời mời kết bạn. Nhờ quản trị viên bật rồi mở lại màn này.' : ''
    const problem = halt ? core.stopText(halt.reason) : s.currentError ? FAILED[s.currentError] || 'Không đọc được lượt gửi từ CRM.' : off
    ui.alert.hidden = !problem; ui.alertText.textContent = T(problem); ui.clearHalt.hidden = !halt
    ui.progress.hidden = !batch; show()
    if (!batch) { ui.progressText.textContent = ui.progressReason.textContent = ''; ui.progressRows.replaceChildren(); return }
    const count = status => batch.counts?.[status] || 0
    const head = { running: 'Đang gửi', paused: 'Tạm dừng', done: 'Đã xong' }[batch.status] || batch.status
    ui.progressText.textContent = [batch.status === 'cancelled' ? 'Đã huỷ phần còn lại' : `${head} ${finished(batch)}/${batch.total}`, ...['invited', 'friend', 'not_found', 'unavailable', 'unknown', 'cancelled'].filter(count).map(status => `${count(status)} ${ITEM[status].toLowerCase()}`)].join(' · ')
    const paused = batch.status === 'paused', waitsDay = batch.status === 'running' && current.remainingToday === 0
    const wait = batch.status === 'running' && state?.friends?.wait
    ui.progressReason.textContent = paused ? (batch.pauseReason && batch.pauseReason !== 'nhan-vien' ? `Dừng vì: ${core.stopText(batch.pauseReason)}${halt ? '. Gỡ dừng an toàn trước, rồi bấm Tiếp tục' : ''}` : 'Nhân viên đã tạm dừng') : wait ? `Đang chờ: ${core.stopText(wait)}` : waitsDay ? 'Hôm nay đã hết lời mời, mai tự gửi tiếp.' : ''
    ui.progressReason.hidden = !ui.progressReason.textContent
    ui.pause.hidden = batch.status !== 'running'; ui.resume.hidden = !paused; ui.cancel.hidden = !batchOpen()
    ui.resume.disabled = !!halt || current.mode === 'Off'
    ui.progressRows.replaceChildren(...(batch.items || []).map(item => personRow(item.name, `${ITEM[item.status] || item.status}${item.possibleDuplicate ? ' · có thể trùng khách khác' : ''}`)))
  }
  const personRow = (name, status) => { const row = node('div', null, null, 'person'); node('span', name || '(không tên)', row, 'nm'); node('span', status, row, 'st'); return row }
  async function change(action) {
    const id = s.current?.batch?.id, mine = s
    if (!id) return
    for (const b of [ui.pause, ui.resume, ui.cancel]) b.disabled = true
    const answer = await ask({ type: 'friends-batch', id, action })
    if (mine !== s) return
    for (const b of [ui.pause, ui.resume, ui.cancel]) b.disabled = false
    await loadCurrent()
    if (mine !== s) return
    if (!answer?.ok) { ui.progressReason.textContent = T(refusal(answer)); ui.progressReason.hidden = false }
  }

  // ── Danh sách người ────────────────────────────────────────────────────────────
  function drawSource() {
    ui.source.replaceChildren(); node('option', 'Khách CRM', ui.source).value = 'crm'
    if (s.excel) node('option', `Excel: ${s.excel.name}`, ui.source).value = 'excel'
    ui.source.value = s.source
  }
  /** Đổi nguồn hay ô tìm: xoá ngay hàng cũ trên màn, để không tick nhầm người ngoài bộ lọc hay nối trang vào danh sách cũ trong lúc chờ. */
  function emptyList() { s.items = []; s.total = s.page = 0; s.loaded = false; s.listError = ''; drawList() }
  /** Trả lời của CRM có thể tới sai thứ tự: với mỗi người, lần hỏi sau cùng thắng, câu trả lời cũ không mở khoá lại ai. */
  const newest = (rows, seq) => rows.map(row => {
    const last = s.known.get(row.customerId)
    if (last && last.seq > seq) return last.row
    s.known.set(row.customerId, { seq, row }); return row
  })
  async function loadList(more = false) {
    if (more !== true) { clearTimeout(searchTimer); ++selectToken }
    const token = ++listToken, seq = ++askSeq, mine = s, page = more === true ? s.page + 1 : 1
    const answer = await ask(s.source === 'excel' ? { type: 'friends-candidates', ids: s.excel.ids } : { type: 'friends-candidates', search: s.search, page })
    if (token !== listToken || mine !== s) return
    if (!answer?.ok) {
      s.listError = refusal(answer); drawList()
      if (['need-crm', 'forbidden'].includes(answer?.error) && !s.unverified) loadCurrent()
      return
    }
    s.listError = ''; s.page = page; s.loaded = true
    const rows = newest(answer.data.items, seq), shown = new Set(page > 1 ? s.items.map(row => row.customerId) : [])
    s.items = page > 1 ? [...s.items, ...rows.filter(row => !shown.has(row.customerId))] : rows
    s.total = answer.data.total
    keepSelectable(); drawList(); drawCompose()
  }
  /** Lượt gửi vừa đổi: đọc lại trạng thái của mọi người đang hiện (CRM nhận 1.000 mã mỗi lần), giữ nguyên trang và ô tìm. Mất mạng thì tự thử lại. */
  async function refreshRows() {
    const token = ++refreshToken, mine = s, ids = s.items.map(row => row.customerId)
    for (let i = 0; i < ids.length; i += 1000) {
      if (!ui?.root.isConnected) return
      const seq = ++askSeq, answer = await ask({ type: 'friends-candidates', ids: ids.slice(i, i + 1000) })
      if (mine !== s || token !== refreshToken) return
      if (!answer?.ok) {
        if (['need-crm', 'forbidden'].includes(answer?.error)) { if (!s.unverified) loadCurrent(); return }
        s.listError = 'Chưa đọc lại được trạng thái của danh sách, đang thử lại.'; drawListNote()
        setTimeout(() => { if (mine === s && token === refreshToken) refreshRows() }, 10000)
        return
      }
      const now = new Map(newest(answer.data.items, seq).map(row => [row.customerId, row]))
      s.items = s.items.map(row => now.get(row.customerId) || row)
      s.listError = ''; keepSelectable(); drawList(); drawCompose()
    }
  }
  /** Người đã chọn mà nay không mời được nữa thì bỏ chọn; tên mới cũng theo CRM. */
  function keepSelectable() { for (const row of s.items) if (s.selected.has(row.customerId)) { if (row.canInvite) s.selected.set(row.customerId, row); else s.selected.delete(row.customerId) } }
  function matching() {
    if (s.source !== 'excel') return s.items
    const text = core.normalizeQuickReplySearch(s.search.trim()), digits = /^[0-9\s+().-]+$/.test(s.search) ? s.search.replace(/\D/g, '').replace(/^0/, '84') : ''
    return s.items.filter(row => core.normalizeQuickReplySearch(row.name).includes(text) || (digits && row.phone.includes(digits)))
  }
  function drawList() {
    if (!ui) return
    const rows = matching(), total = s.source === 'excel' ? rows.length : s.total
    const shown = s.source === 'excel' ? rows.slice(0, SHOWN * Math.max(1, s.page)) : rows
    ui.rows.replaceChildren(...shown.map(row => {
      const label = node('label', null, null, 'person'), box = node('input', null, label, 'form-check-input'); box.type = 'checkbox'; box.dataset.id = row.customerId; box.checked = s.selected.has(row.customerId)
      box.disabled = !row.canInvite; if (!row.canInvite) label.classList.add('off')
      const text = node('span', null, label, 'nm'); node('span', row.name, text); node('span', phoneText(row.phone), text, 'sub')
      node('span', `${PERSON[row.state] || row.state}${row.stateAt ? ` ${dayText(row.stateAt)}` : ''}`, label, 'st')
      box.addEventListener('change', () => {
        if (box.checked && s.selected.size >= MAX_PEOPLE) { box.checked = false; s.note = `Mỗi lượt tối đa ${MAX_PEOPLE} người.` } else { s.note = ''; if (box.checked) { s.selected.set(row.customerId, row); s.dropped?.delete(row.customerId) } else { s.selected.delete(row.customerId); s.dropped?.add(row.customerId) } }
        drawListNote(); drawCompose()
      })
      return label
    }))
    ui.more.hidden = shown.length >= total; ui.all.textContent = `Chọn tất cả (${total})`
    drawListNote()
  }
  function drawListNote() {
    ui.none.hidden = !s.selected.size
    const empty = s.loaded && !matching().length ? (s.search ? 'Không tìm thấy ai.' : 'Chưa có khách nào có số di động.') : ''
    ui.listNote.textContent = [T(s.listError || empty), s.selected.size ? `Đã chọn ${s.selected.size} người.` : '', s.note].filter(Boolean).join(' ')
  }
  function clearSelection() { ++selectToken; s.selected.clear(); s.note = ''; drawList(); drawCompose() }
  /** Chọn mọi người khớp ô tìm và mời được, tối đa 200. Nguồn CRM: máy chủ tự đi hết danh sách. */
  async function selectAll() {
    const dropped = s.dropped = new Set() // người bị bỏ tick, hoặc vừa vào lượt gửi, trong lúc chờ CRM thì không chọn lại
    const add = rows => { for (const row of rows) if (row.canInvite && !dropped.has(row.customerId) && s.selected.size < MAX_PEOPLE) s.selected.set(row.customerId, row) }
    s.note = ''
    if (s.source === 'excel') add(matching())
    else {
      const mine = s
      loadList() // danh sách đang hiện phải đúng với ô tìm dùng để chọn
      const token = ++selectToken, seq = ++askSeq
      ui.all.disabled = true
      const answer = await ask({ type: 'friends-candidates', search: s.search, all: true })
      ui.all.disabled = false
      if (token !== selectToken || mine !== s) return
      if (answer?.ok) add(newest(answer.data.items, seq)); else s.note = refusal(answer)
      if (answer?.ok && !answer.data.items.length) s.note = 'Không có ai mời được trong danh sách này.'
    }
    if (s.selected.size >= MAX_PEOPLE) s.note = `Mỗi lượt tối đa ${MAX_PEOPLE} người.`
    drawList(); drawCompose()
  }

  // ── Nhập Excel ─────────────────────────────────────────────────────────────────
  async function readFile(file) {
    if (s.file?.saving) return // đang lưu tệp trước: thay tệp lúc này sẽ mất kết quả của lần lưu
    const token = ++fileToken, mine = s, live = () => token === fileToken && mine === s
    s.file = { name: file.name, status: 'Đang đọc tệp…' }; drawSheet()
    try {
      if (file.size > MAX_FILE) throw new Error('qua-lon')
      const data = await sheet.readSheet(new Uint8Array(await file.arrayBuffer()), file.name)
      if (!live()) return
      s.file = { name: file.name, data, columns: sheet.guessColumns(data.rows[0].cells) }
    } catch (error) { if (live()) { s.file = { name: file.name, status: SHEET_ERROR[error.message] || 'Không đọc được tệp này. Dùng tệp .xlsx hoặc .csv (UTF-8).' }; drawSheet() } return }
    if (s.file.columns.phone >= 0) preview(); else drawSheet()
  }
  async function preview() {
    const file = s.file, token = ++fileToken, mine = s
    file.rows = sheet.toRows(file.data, file.columns)
    if (!file.rows.length) { file.status = 'Tệp chỉ có dòng tiêu đề.'; drawSheet(); return }
    file.status = 'Đang kiểm tra với CRM…'; drawSheet()
    const answer = await ask({ type: 'friends-import-preview', rows: file.rows })
    if (token !== fileToken || mine !== s) return
    file.status = answer?.ok ? '' : refusal(answer); file.preview = answer?.ok ? answer.data : null; drawSheet()
  }
  async function commit() {
    const file = s.file, token = ++fileToken, mine = s
    file.status = 'Đang lưu vào CRM…'; file.saving = true; drawSheet()
    const answer = await ask({ type: 'friends-import-commit', rows: file.rows })
    if (token !== fileToken || mine !== s) return
    file.saving = false
    // Mất mạng giữa chừng thì bấm lại được: số đã lưu được tính là khách đã có, không tạo lần hai.
    if (!answer?.ok) { file.status = refusal(answer); drawSheet(); return }
    s.file = null; s.excel = { name: file.name, ids: answer.data.customerIds }; s.source = 'excel'; s.selected.clear(); s.search = ui.search.value = ''
    s.note = `Đã lưu: ${answer.data.created} khách mới, ${answer.data.existing} đã có${answer.data.invalid ? `, bỏ ${answer.data.invalid} dòng sai` : ''}.`
    drawSource(); drawSheet(); emptyList(); drawCompose(); loadList()
  }
  function drawSheet() {
    if (!ui) return
    const file = s.file
    ui.import.disabled = !!file?.saving
    ui.sheet.replaceChildren(); ui.sheet.hidden = !file
    if (!file) return
    node('p', file.name, ui.sheet, 'lb')
    if (file.data && file.columns.phone < 0 || file.picked) {
      const label = node('label', 'Chọn cột số điện thoại', ui.sheet), select = node('select', null, label)
      node('option', 'Chọn cột', select).value = ''
      file.data.rows[0].cells.forEach((cell, index) => { node('option', cell?.text?.trim() || `Cột ${index + 1}`, select).value = String(index) })
      if (file.picked) select.value = String(file.columns.phone)
      select.disabled = !!file.saving
      select.addEventListener('change', () => { if (select.value === '') return; file.picked = true; file.preview = null; file.columns = { ...file.columns, phone: Number(select.value) }; preview() })
    }
    if (file.preview) {
      node('p', `${file.preview.create} khách mới · ${file.preview.existing} đã có · ${file.preview.invalid} dòng sai`, ui.sheet)
      const wrong = file.preview.rows.filter(row => row.status === 'invalid')
      if (wrong.length) { const list = node('div', null, ui.sheet, 'people muted'); for (const row of wrong.slice(0, 20)) node('p', `Dòng ${row.line}: ${row.message || 'không hợp lệ'}`, list); if (wrong.length > 20) node('p', `… và ${wrong.length - 20} dòng khác`, list) }
    }
    if (file.status) node('p', file.status, ui.sheet, 'muted')
    const row = node('div', null, ui.sheet, 'acts-row')
    if (file.preview) { const save = button(row, 'Lưu vào CRM', commit); save.disabled = !!file.saving || !(file.preview.create + file.preview.existing) }
    else if (file.rows?.length && file.status && !file.status.startsWith('Đang')) button(row, 'Thử lại', preview)
    const close = button(row, 'Bỏ tệp này', () => { ++fileToken; s.file = null; drawSheet() }); close.disabled = !!file.saving
  }

  // ── Soạn và gửi ────────────────────────────────────────────────────────────────
  async function loadReplies() {
    const mine = s, answer = await ask({ type: 'friends-replies' })
    if (mine !== s || !answer?.ok) return
    s.replies = (answer.data || []).filter(row => typeof row?.content === 'string' && row.content); drawReplies(); changed()
  }
  function drawReplies() {
    if (!ui) return
    ui.reply.replaceChildren(); node('option', 'Tin mẫu', ui.reply).value = ''
    s.replies?.forEach((row, index) => { node('option', row.title || row.shortcut || row.content.slice(0, 40), ui.reply).value = String(index) })
    ui.reply.hidden = !s.replies?.length
  }
  function drawCompose() {
    if (!ui) return
    const people = [...s.selected.values()], count = people.length, { current } = s, left = current?.remainingToday ?? 0
    const greetings = s.message.trim() ? people.map(row => ({ row, text: expand(row.name) })) : []
    const long = greetings.filter(x => !x.text || x.text.length > MAX_MESSAGE)
    ui.preview.textContent = greetings.length ? `Xem trước (${greetings[0].text.length}/${MAX_MESSAGE}): ${greetings[0].text}` : ''
    ui.tooLong.textContent = long.length ? `Lời chào trống hoặc dài quá ${MAX_MESSAGE} ký tự với ${long.length} người: ${long.slice(0, 5).map(x => x.row.name).join(', ')}${long.length > 5 ? '…' : ''}` : ''
    ui.tooLong.hidden = !long.length
    ui.import.hidden = !current?.canImport
    ui.consent.checked = s.consent; ui.consent.disabled = !s.staffId // chưa biết ai đang đăng nhập thì chưa cho xác nhận
    ui.send.textContent = s.sending ? 'Đang tạo lượt…' : `Gửi lời mời cho ${count} người`
    ui.send.disabled = !(count && greetings.length && !long.length && s.consent && !s.sending && current && current.mode !== 'Off' && !batchOpen())
    ui.left.textContent = !current || current.mode === 'Off' ? '' : `Hôm nay còn: ${left} lời mời.${count > left ? ` Dự kiến mất ${daysNeeded(count, left)} ngày${left ? '' : ', bắt đầu từ mai'}.` : ''}`
    const waiting = batchOpen() && count ? 'Chờ lượt đang gửi xong, hoặc huỷ phần còn lại, rồi mới gửi lượt mới.' : ''
    ui.sendNote.textContent = T(s.sendError || waiting); ui.sendNote.hidden = !ui.sendNote.textContent
  }
  async function create() {
    if (s.sending || ui.send.disabled) return
    const mine = s, people = new Map(s.selected), asked = [...people.keys()], body = { template: s.message, consent: s.consent, staffId: s.staffId }
    s.sending = true; s.sendError = ''; drawCompose()
    // Cùng `requestId` cho tới khi CRM nhận: bấm lại sau lỗi mạng không tạo lượt thứ hai. Mã được giữ ngoài màn (chỉ mã, không có
    // người hay lời chào), để đóng bảng bên lúc chưa rõ kết quả rồi mở lại vẫn dùng đúng mã đó.
    const slot = `friendRequest|${s.key}|${s.staffId}` // mỗi tài khoản, mỗi nhân viên một ô, để người sau không ghi đè mã của người trước
    const held = (await chrome.storage.session.get(slot))[slot]
    if (mine !== s) return
    if (held && held !== s.requestId) { s.requestId = held; s.unsure = true }
    await chrome.storage.session.set({ [slot]: s.requestId })
    if (mine !== s) return
    const answer = await ask({ type: 'friends-create', clientRequestId: s.requestId, customerIds: asked, ...body })
    if (answer?.ok) await chrome.storage.session.remove(slot)
    if (mine !== s) return
    if (answer?.ok) {
      const sent = new Set((answer.data?.items || []).map(item => item.customerId))
      let gone = asked.filter(id => !sent.has(id))
      if (s.unsure && gone.length) {
        // Không biết lượt này do lần bấm nào tạo, nên hỏi lại CRM: ai còn mời được thì giữ lựa chọn, ai không thì bỏ và nói tên.
        const again = await ask({ type: 'friends-candidates', ids: gone })
        if (mine !== s) return
        const able = new Set((again?.ok ? again.data.items : []).filter(row => row.canInvite).map(row => row.customerId))
        gone = again?.ok ? gone.filter(id => !able.has(id)) : []
      }
      for (const id of asked) if (sent.has(id) || gone.includes(id)) { s.selected.delete(id); s.dropped?.add(id) }
      // Khoá ngay người đã vào lượt; trạng thái thật do lần đọc lại từ CRM quyết định.
      const locked = newest([...people.values(), ...s.items].filter(row => sent.has(row.customerId)).map(row => ({ ...row, state: 'in_batch', stateAt: null, canInvite: false })), ++askSeq)
      s.items = s.items.map(row => locked.find(now => now.customerId === row.customerId) || row)
      s.note = (gone.length ? `Đã bỏ ${gone.length} người không còn mời được${namesOf(gone, people)} ` : '') + (s.selected.size ? 'Những người còn chọn chưa nằm trong lượt này.' : '')
      s.sending = false
      s.requestId = crypto.randomUUID(); s.unsure = false; s.consent = false; drawList(); drawCompose()
      await loadCurrent(); if (mine === s) refreshRows(); return
    }
    s.sending = false
    const names = ['MESSAGE_LENGTH', 'TEST_PHONES_ONLY'].includes(answer?.data?.code) ? namesOf(answer.data.customerIds, people) : ''
    if (!answer || answer.error === 'network') s.unsure = true
    s.sendError = !answer || answer.error === 'network' ? 'Không rõ CRM đã nhận chưa. Bấm gửi lại được, không tạo lượt thứ hai.' : refusal(answer) + names
    drawCompose(); loadCurrent()
  }

  // Màn Thành viên nhóm dùng chung phiên đăng nhập, lời chào và cách báo lỗi với màn này.
  const session = () => ({ key: s.key, staffId: s.staffId, unverified: s.unverified, error: s.currentError, current: s.current, replies: s.replies, seq: s.seq })
  globalThis.ZaloFriends = { render, update, sub, session, reload: loadCurrent, loadReplies, greet, refusal, daysNeeded, shared: { node, button, ask, contactRow, PERSON, MAX_PEOPLE, MAX_MESSAGE }, onChange: fn => { changed = fn } }
})()
