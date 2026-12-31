'use strict'
// Màn "Thành viên nhóm": chọn nhóm, xem người trong nhóm, tick từng người rồi gửi lời mời kết bạn.
// Vào màn là mở luôn nhóm đang mở trong Zalo. Trong lúc đợi Zalo, cả bảng được khoá bằng một hộp có nút Dừng.
// Danh sách chỉ có trong lúc màn này mở. Phần nền giữ mã và tên, màn chỉ nói ai được tick. Không có nút chọn cả nhóm.
;(() => {
  const core = globalThis.ZaloExtensionCore, friends = globalThis.ZaloFriends, { say: T } = globalThis.ZaloUi
  const { node, button, ask, PERSON, contactRow, MAX_PEOPLE, MAX_MESSAGE } = friends.shared
  const SHOWN = 100, PING = 20000
  const PROBLEM = {
    'khong-co-nhom': 'Zalo không trả thông tin nhóm này. Có thể tài khoản đã rời nhóm.', 'chua-san-sang': 'Tiện ích đang chuẩn bị dữ liệu, chờ xong rồi thử lại.', 'crm-cu': 'CRM chưa cập nhật bản có phần này. Nhờ quản trị viên cập nhật CRM.',
    'loi-crm': 'Không gọi được CRM, hãy thử lại.', 'het-han-ngay': 'Hôm nay đã dùng hết số lần hỏi Zalo, mai xem tiếp.', 'het-han-gio': 'Giờ này đã dùng hết số lần hỏi Zalo, lát nữa thử lại.', 'khong-phai-may-chinh': 'Máy khác của tài khoản này đang làm việc với Zalo.',
  }
  const TEST_MODE = 'CRM đang ở chế độ thử với vài số điện thoại, chưa mời được người trong nhóm.'
  const problem = reason => PROBLEM[reason] || core.stopText(reason)

  const fresh = key => ({ key, staffId: null, search: '', shown: SHOWN, group: null, message: '', ...draft() })
  const draft = () => ({ view: null, states: null, stateError: '', filter: '', selected: new Set(), consent: false, requestId: crypto.randomUUID(), unsure: false, sending: false, sendError: '', note: '' })
  let s = fresh(''), state = null, ui = null, port = null, ping = 0, retry = 0, loginRetry = 0, stateToken = 0, seq = null, asked = 0, hiddenLogin = true
  let zaloOpen = null // nhóm đang mở trong Zalo, do màn chính báo: { id, name }

  const nameOf = id => s.view?.people.find(person => person.id === id)?.name || ''
  const canPick = person => !!person.name && !person.friend && !!s.states && !s.states.has(person.id)
  const batchOpen = session => ['running', 'paused'].includes(session.current?.batch?.status)

  // ── Cổng tới phần nền ──────────────────────────────────────────────────────────
  function hangUp() { clearInterval(ping); clearTimeout(retry); ++stateToken; const old = port; port = null; old?.disconnect() }
  function dial() {
    hangUp(); s.view = { status: 'loading', reason: '', wait: '', partial: false, left: 0, people: [] }; s.states = null; s.stateError = ''; asked = 0; ui.free = false
    const line = port = chrome.runtime.connect({ name: 'zalo-members' }), { id } = s.group
    line.onMessage.addListener(message => {
      if (line !== port || message?.type !== 'members' || message.groupId !== id) return
      s.view = message; if (message.status === 'gone') s.states = null
      keepSelectable(); drawMembers()
      if (message.people.length > asked) { asked = message.people.length; loadStates() }
    })
    line.onDisconnect.addListener(() => { if (line !== port) return; hangUp(); s.view = { ...s.view, status: 'gone', people: [] }; s.states = null; drawMembers() })
    line.postMessage({ type: 'open', groupId: id })
    ping = setInterval(() => { try { line.postMessage({ type: 'ping' }) } catch { /* cổng vừa đóng */ } }, PING)
    drawMembers()
  }
  // ── Khoá bảng trong lúc đợi Zalo ─────────────────────────────────────────────────
  /** Hộp gốc của trình duyệt (`showModal`) nên phần còn lại của bảng không bấm và không tab tới được. Chỉ hai nút trong hộp mở khoá. */
  function lockBox(root) {
    const box = node('dialog', null, root, 'wait'); box.dataset.part = 'wait'; box.setAttribute('closedby', 'none'); box.setAttribute('aria-labelledby', 'wait-title')
    const title = node('h1', 'Đang hỏi Zalo', box); title.id = 'wait-title'; title.tabIndex = -1; title.autofocus = true
    ui.waitName = node('p', s.group.name, box, 'nm'); ui.waitText = node('p', '', box); ui.waitText.setAttribute('role', 'status')
    ui.waitBar = node('progress', null, box); ui.waitBar.setAttribute('aria-label', T('Đang lấy tên thành viên'))
    ui.waitNext = node('p', '', box, 'muted'); ui.waitNext.setAttribute('aria-live', 'off')
    node('p', 'Bảng tạm khoá để không bấm nhầm làm mất danh sách. Giữ tab Zalo mở.', box, 'muted')
    ui.early = button(box, 'Dùng luôn phần đã có', () => { ui.free = true; drawMembers() })
    button(box, 'Dừng', () => { const { root } = ui; render(root); ui.search.focus() }).dataset.action = 'stop'
    // Trình duyệt vẫn có thể đóng hộp (bấm Esc nhiều lần): coi như mở khoá, việc tải vẫn chạy tiếp ở phía sau.
    box.addEventListener('cancel', event => event.preventDefault())
    box.addEventListener('close', () => { if (ui?.box === box && ui.locked && !box.open) { ui.free = true; drawMembers() } })
    return box
  }
  /** Chỉ khoá khi thật sự đang đợi Zalo trả lời. Đang vướng việc nhân viên phải tự xử lý (tab Zalo, dừng an toàn, CRM) thì không khoá. */
  function drawLock(locked, total) {
    const { box } = ui, { view } = s
    ui.locked = locked
    if (!locked) { if (box.open) box.close(); return }
    say(ui.waitText, total ? `Đã có tên ${total - view.left}/${total} thành viên.` : 'Đang lấy danh sách thành viên.')
    setBar(ui.waitBar, view, total)
    const next = state?.setup?.now?.nextCallAt || 0
    if (next > Date.now()) Object.assign(ui.waitNext.dataset, { until: next, before: 'Hỏi Zalo lần kế tiếp sau', after: 'Đang đợi Zalo trả lời' })
    else { for (const key of ['until', 'before', 'after']) delete ui.waitNext.dataset[key]; ui.waitNext.textContent = T('Đang đợi Zalo trả lời') }
    ui.early.hidden = !view.people.some(person => person.name)
    if (!box.open) box.showModal()
  }
  const setBar = (bar, view, total) => { if (total) { bar.max = total; bar.value = total - view.left } else bar.removeAttribute('value') }

  // ── Đi theo nhóm đang mở trong Zalo ───────────────────────────────────────────────
  /** Màn chính gọi khi vào màn và mỗi khi chat đang mở trong Zalo đổi. Đang tải, đã tick người, đang gửi hay đang gõ ô tìm thì không tự đổi nhóm: chỉ hiện nút. */
  function follow(group) {
    const changed = group && group.id !== zaloOpen?.id
    zaloOpen = group
    if (!ui) return
    const busy = s.group ? s.filter.trim() || s.selected.size || s.sending || ui.locked : s.search.trim() // chữ ở ô tìm nhóm còn lại từ màn trước thì không tính
    if (changed && group.id !== s.group?.id && !busy) return openGroup(group)
    drawOffer()
  }
  function drawOffer() {
    const show = zaloOpen && zaloOpen.id !== s.group?.id
    ui.offer.hidden = !show; if (show && ui.offer.textContent !== `Mở nhóm đang xem trong Zalo: ${zaloOpen.name}`) ui.offer.textContent = `Mở nhóm đang xem trong Zalo: ${zaloOpen.name}`
  }
  const offer = root => { ui.offer = button(root, '', () => openGroup(zaloOpen)); ui.offer.dataset.action = 'follow'; drawOffer() }

  /** Gọi khi màn bị thay: đóng cổng thì phần nền bỏ danh sách và không hỏi Zalo thêm. */
  function close() { hangUp(); clearTimeout(loginRetry); ui = null; zaloOpen = null; s = { ...s, group: null, ...draft() } }

  // ── Trạng thái từng người ở CRM ────────────────────────────────────────────────
  async function loadStates() {
    clearTimeout(retry)
    const token = ++stateToken, group = s.group
    if (!group || !s.view?.people.length || friends.session().unverified) return
    const answer = await ask({ type: 'members-states', groupId: group.id })
    if (token !== stateToken || !ui) return
    if (answer?.ok) { s.states = new Map((answer.data?.items || []).map(item => [item.userId, item.state])); s.stateError = ''; keepSelectable() }
    else {
      s.stateError = answer?.error === 'not-found' ? PROBLEM['crm-cu'] : friends.refusal(answer)
      if (['need-crm', 'forbidden'].includes(answer?.error)) friends.reload(); else retry = setTimeout(loadStates, 10000)
    }
    drawMembers()
  }
  function keepSelectable() {
    const people = new Map((s.view?.people || []).map(person => [person.id, person]))
    for (const id of s.selected) if (!people.has(id) || people.get(id).friend || s.states?.has(id)) s.selected.delete(id)
  }

  /** Gọi mỗi khi tiện ích có trạng thái mới, hoặc màn Kết bạn vừa đọc lại CRM. */
  function update(next) {
    if (next) state = next
    const session = friends.session()
    if (s.key !== session.key) { hangUp(); s = fresh(session.key); if (ui) return render(ui.root) }
    if (session.staffId && session.staffId !== s.staffId) {
      // Người khác đăng nhập CRM: lựa chọn, lời chào và xác nhận là của người trước.
      const changed = s.staffId !== null
      s.staffId = session.staffId
      if (changed) { Object.assign(s, { ...draft(), view: s.view, states: null, message: '', sendError: friends.refusal({ data: { code: 'STAFF_CHANGED' } }) }); if (ui?.message) ui.message.value = '' }
      loadStates()
    } else if (session.seq !== seq || (hiddenLogin && !session.unverified) || (s.group && !s.states && !s.stateError && !session.unverified && s.view?.people.length)) loadStates()
    seq = session.seq; hiddenLogin = session.unverified
    clearTimeout(loginRetry)
    if (!ui) return
    if (session.unverified && session.error && !['need-crm', 'forbidden'].includes(session.error)) loginRetry = setTimeout(() => { if (ui) friends.reload() }, 10000)
    ui.contacts?.(state)
    if (s.group) drawMembers(); else drawGroups()
  }

  // ── Chọn nhóm ──────────────────────────────────────────────────────────────────
  function render(root, next) {
    if (next) state = next
    hangUp(); s = { ...s, group: null, ...draft() }
    root.replaceChildren(); ui = { root }
    const session = friends.session(); if (s.key !== session.key) s = fresh(session.key)
    s.staffId = session.staffId; seq = session.seq
    node('p', 'Bấm mở một nhóm trong Zalo thì màn này tự hiện thành viên của nhóm đó.', root, 'muted'); offer(root)
    const label = node('label', 'Hoặc chọn nhóm ở đây', root); ui.search = node('input', null, label, 'search'); ui.search.type = 'search'; ui.search.placeholder = T('Tìm tên nhóm'); ui.search.maxLength = 100; ui.search.value = s.search
    ui.search.addEventListener('input', () => { s.search = ui.search.value; s.shown = SHOWN; drawGroups() })
    ui.groups = node('div', null, root, 'groups'); ui.groups.dataset.part = 'groups'
    ui.more = button(root, 'Xem thêm', () => { s.shown += SHOWN; drawGroups() }); ui.empty = node('p', '', root, 'muted'); ui.empty.setAttribute('role', 'status')
    drawGroups()
    friends.reload(); if (!session.replies) friends.loadReplies() // bật/tắt và số lời mời còn lại luôn đọc mới khi mở màn
  }
  function drawGroups() {
    const text = core.normalizeQuickReplySearch(s.search.trim()), seen = new Set()
    const groups = (state?.chats || []).filter(chat => chat.isGroup).map(chat => ({ id: core.canonicalGroupId(String(chat.threadId ?? '')), name: chat.name || 'Nhóm chưa rõ tên' }))
      .filter(group => group.id && !seen.has(group.id) && seen.add(group.id) && core.normalizeQuickReplySearch(group.name).includes(text))
    const shown = groups.slice(0, s.shown), mark = JSON.stringify(shown)
    ui.more.hidden = groups.length <= shown.length
    ui.empty.textContent = T(groups.length ? '' : text ? 'Không tìm thấy nhóm nào.' : 'Chưa thấy nhóm nào. Mở Zalo và chờ đồng bộ xong.')
    if (ui.mark === mark) return // trạng thái mới tới liên tục: không dựng lại, để con trỏ và chỗ cuộn đứng yên
    ui.mark = mark
    const at = ui.groups.contains(document.activeElement) ? document.activeElement.dataset.id : null
    ui.groups.replaceChildren(...shown.map(group => { const row = button(null, group.name, () => openGroup(group)); row.dataset.id = group.id; return row }))
    if (at) [...ui.groups.children].find(row => row.dataset.id === at)?.focus()
  }

  // ── Một nhóm ───────────────────────────────────────────────────────────────────
  function openGroup(group) {
    const { root } = ui
    Object.assign(s, draft(), { group })
    root.replaceChildren(); ui = { root, rows: new Map() }
    button(root, 'Chọn nhóm khác', () => { render(root); ui.search.focus() })
    offer(root); ui.box = lockBox(root)
    const title = node('h2', group.name, root); title.tabIndex = -1
    ui.status = node('p', '', root, 'muted'); ui.status.setAttribute('role', 'status')
    ui.bar = node('progress', null, root); ui.bar.setAttribute('aria-label', T('Đang lấy tên thành viên'))
    ui.problem = node('p', '', root, 'warnbox'); ui.problem.setAttribute('role', 'alert'); ui.again = button(root, 'Thử lại', dial)

    const pick = ui.pick = node('section', null, root); pick.dataset.part = 'pick'
    ui.contacts = contactRow(pick)
    const find = node('label', 'Tìm trong nhóm', pick); ui.filter = node('input', null, find, 'search'); ui.filter.type = 'search'; ui.filter.maxLength = 100
    ui.filter.addEventListener('input', () => { s.filter = ui.filter.value; drawRows() })
    ui.people = node('div', null, pick, 'people'); ui.people.dataset.part = 'people'; ui.people.setAttribute('role', 'group'); ui.people.setAttribute('aria-label', T('Thành viên'))
    ui.count = node('p', '', pick, 'muted'); ui.count.setAttribute('role', 'status'); ui.none = button(pick, 'Bỏ chọn', () => { s.selected.clear(); s.note = ''; drawRows(); drawCompose(); ui.filter.focus() })

    const compose = ui.compose = node('section', null, root); compose.dataset.part = 'compose'
    ui.reply = node('select', null, compose); ui.reply.setAttribute('aria-label', T('Tin mẫu'))
    ui.reply.addEventListener('change', () => { const row = ui.reply.value === '' ? null : friends.session().replies?.[Number(ui.reply.value)]; if (row) { s.message = ui.message.value = row.content; s.sendError = '' } ui.reply.value = ''; drawCompose() })
    const label = node('label', 'Lời chào', compose); ui.message = node('textarea', null, label); ui.message.rows = 3; ui.message.maxLength = 2000; ui.message.value = s.message
    ui.message.addEventListener('input', () => { s.message = ui.message.value; s.sendError = ''; drawCompose() })
    ui.preview = node('p', '', compose, 'muted'); ui.tooLong = node('p', '', compose, 'warnbox')
    const consent = node('label', null, compose, 'person'); ui.consent = node('input', null, consent, 'form-check-input'); ui.consent.type = 'checkbox'; node('span', 'Tôi đã chọn từng người và nhóm này có liên quan tới trung tâm', consent)
    ui.consent.addEventListener('change', () => { s.consent = ui.consent.checked; drawCompose() })
    ui.send = button(compose, '', create, 'primary'); ui.send.dataset.action = 'send'
    ui.left = node('p', '', compose, 'muted'); ui.sendNote = node('p', '', compose, 'warnbox'); ui.sendNote.setAttribute('role', 'alert')
    ui.follow = button(compose, 'Xem tiến độ', () => openFriends())
    title.focus(); dial()
  }
  /** Chỉ ghi khi chữ thật sự đổi, để trình đọc màn hình không đọc lại câu cũ. */
  const say = (element, words) => { const text = T(words); if (element.textContent !== text) element.textContent = text; element.hidden = !text }
  function drawMembers() {
    if (!ui?.status) return
    const { view } = s, session = friends.session(), total = view.people.length, loading = view.status === 'loading'
    const waiting = view.wait === 'dang-gui-ket-ban' ? 'Đang gửi lời mời kết bạn, sẽ tải tiếp khi rảnh.' : view.wait === 'dung-an-toan' ? 'Đang dừng an toàn. Về màn chính để gỡ.' : view.wait ? `Đang chờ: ${core.stopText(view.wait)}` : ''
    say(ui.status, session.unverified ? (session.error ? '' : 'Đang hỏi CRM ai đang đăng nhập…') : loading ? waiting || (total ? `${total} thành viên. Đang lấy tên, mỗi lần 50 người.` : 'Đang hỏi Zalo danh sách thành viên, có thể mất một lúc.') : view.status === 'done' ? (total ? `${total} thành viên, không tính bạn.${view.partial ? ' Có người không hiện được.' : ''}` : 'Không có thành viên nào để hiện.') : '')
    ui.bar.hidden = session.unverified || !loading
    setBar(ui.bar, view, total)
    const trouble = session.unverified ? (session.error ? friends.refusal({ error: session.error }) : '') : view.status === 'locked' ? 'Nhóm này khoá xem thành viên, chỉ trưởng nhóm và phó nhóm xem được.' : view.status === 'gone' ? 'Danh sách đã đóng. Bấm Thử lại để tải lại.' : view.status === 'error' ? problem(view.reason) : s.stateError
    say(ui.problem, trouble); ui.again.hidden = session.unverified || !['error', 'gone'].includes(view.status)
    const hide = session.unverified || !total
    if (hide && !ui.pick.hidden && ui.root.contains(document.activeElement)) ui.focused = document.activeElement
    ui.pick.hidden = ui.compose.hidden = hide
    if (!hide && ui.focused) { if (ui.focused.isConnected && document.activeElement === document.body) ui.focused.focus(); ui.focused = null } // đang gõ thì phiên CRM được hỏi lại: trả con trỏ về chỗ cũ
    drawRows(); drawCompose(); drawOffer()
    drawLock(loading && !waiting && !session.unverified && !ui.free, total)
  }
  /** Ảnh tải thẳng từ máy chủ ảnh của Zalo, không kèm địa chỉ trang. Chưa có ảnh hay tải hỏng thì hiện chữ cái đầu. */
  function drawFace(row, person) {
    const url = person.avatar || '', letter = Array.from((person.name || '').trim())[0]?.toLocaleUpperCase('vi') || '?'
    if (row.photo !== url) {
      row.photo = url; row.image = null
      if (url) {
        const image = row.image = document.createElement('img')
        image.alt = ''; image.width = image.height = 32; image.loading = 'lazy'; image.decoding = 'async'; image.referrerPolicy = 'no-referrer'
        image.addEventListener('error', () => { if (row.image === image) { row.image = null; row.face.textContent = row.letter } })
        image.src = url; row.face.replaceChildren(image)
      }
    }
    row.letter = letter
    if (!row.image && row.face.textContent !== letter) row.face.textContent = letter
  }
  /** Mỗi người một hàng, dựng một lần rồi sửa tại chỗ: tên tới dần mà con trỏ và chỗ cuộn không nhảy. */
  function drawRows() {
    const text = core.normalizeQuickReplySearch(s.filter.trim()), ids = new Set(s.view.people.map(person => person.id))
    for (const [id, row] of ui.rows) if (!ids.has(id)) { row.label.remove(); ui.rows.delete(id) }
    for (const person of s.view.people) {
      let row = ui.rows.get(person.id)
      if (!row) {
        const label = node('label', null, ui.people, 'person'), box = node('input', null, label, 'form-check-input'); box.type = 'checkbox'; box.dataset.id = person.id
        row = { label, box, face: node('span', '', label, 'face'), name: node('span', '', label, 'nm'), state: node('span', '', label, 'st') }; row.face.setAttribute('aria-hidden', 'true'); ui.rows.set(person.id, row)
        box.addEventListener('change', () => {
          if (box.checked && s.selected.size >= MAX_PEOPLE) { box.checked = false; s.note = `Mỗi lượt tối đa ${MAX_PEOPLE} người.` } else { s.note = ''; if (box.checked) s.selected.add(person.id); else s.selected.delete(person.id) }
          drawCount(); drawCompose()
        })
      }
      const known = s.states?.get(person.id), able = canPick(person)
      drawFace(row, person)
      row.name.textContent = person.name || (s.view.status === 'loading' ? 'Đang lấy tên…' : '(không có tên)')
      row.state.textContent = person.friend ? PERSON.friend : known ? PERSON[known] || known : s.states ? '' : s.stateError ? 'Chưa rõ' : 'Đang kiểm tra'
      row.box.checked = s.selected.has(person.id); row.box.disabled = !able; row.label.classList.toggle('off', !able)
      row.label.hidden = !!text && !core.normalizeQuickReplySearch(person.name).includes(text)
    }
    drawCount()
  }
  function drawCount() {
    const none = s.filter.trim() && ![...ui.rows.values()].some(row => !row.label.hidden)
    say(ui.count, [none ? 'Không tìm thấy ai.' : '', s.selected.size ? `Đã chọn ${s.selected.size} người.` : '', s.note].filter(Boolean).join(' ')); ui.none.hidden = !s.selected.size
  }

  // ── Soạn và gửi ────────────────────────────────────────────────────────────────
  function drawCompose() {
    const session = friends.session(), { current, replies } = session, ids = [...s.selected], count = ids.length, left = current?.remainingToday ?? 0
    if (ui.replies !== replies) { ui.replies = replies; ui.reply.replaceChildren(); node('option', 'Tin mẫu', ui.reply).value = ''; replies?.forEach((row, index) => { node('option', row.title || row.shortcut || row.content.slice(0, 40), ui.reply).value = String(index) }) }
    ui.reply.hidden = !replies?.length
    const greetings = s.message.trim() ? ids.map(id => ({ id, text: friends.greet(s.message, nameOf(id)) })) : [], long = greetings.filter(x => !x.text || x.text.length > MAX_MESSAGE)
    ui.preview.textContent = greetings.length ? `Xem trước (${greetings[0].text.length}/${MAX_MESSAGE}): ${greetings[0].text}` : ''
    say(ui.tooLong, long.length ? `Lời chào trống hoặc dài quá ${MAX_MESSAGE} ký tự với ${long.length} người: ${long.slice(0, 5).map(x => nameOf(x.id)).join(', ')}${long.length > 5 ? '…' : ''}` : '')
    ui.consent.checked = s.consent; ui.consent.disabled = !s.staffId
    ui.send.textContent = s.sending ? 'Đang tạo lượt…' : `Gửi lời mời cho ${count} người`
    ui.send.disabled = !(count && greetings.length && !long.length && s.consent && !s.sending && s.states && current && current.mode === 'On' && !batchOpen(session))
    ui.left.textContent = !current || current.mode !== 'On' ? '' : `Hôm nay còn: ${left} lời mời.${count > left ? ` Dự kiến mất ${friends.daysNeeded(count, left)} ngày${left ? '' : ', bắt đầu từ mai'}.` : ''}`
    const off = !current || current.mode === 'On' ? '' : current.mode === 'Off' ? 'CRM chưa bật gửi lời mời kết bạn. Nhờ quản trị viên bật.' : TEST_MODE
    say(ui.sendNote, s.sendError || off || (batchOpen(session) && count ? 'Chờ lượt đang gửi xong, hoặc huỷ phần còn lại, rồi mới gửi lượt mới.' : ''))
    ui.follow.hidden = !session.current?.batch
  }
  async function create() {
    if (s.sending || ui.send.disabled) return
    const mine = s, group = s.group, ids = [...s.selected], names = new Map(ids.map(id => [id, nameOf(id)])), live = () => mine === s && s.group === group && s.staffId === body.staffId && !!ui
    const body = { groupId: group.id, memberIds: ids, template: s.message, consent: s.consent, staffId: s.staffId }
    s.sending = true; s.sendError = ''; drawCompose()
    // Cùng mã yêu cầu cho tới khi CRM nhận, kể cả khi đóng bảng lúc chưa rõ kết quả (như màn Kết bạn). Chỉ giữ mã, không giữ người hay lời chào.
    const slot = `memberRequest|${s.key}|${s.staffId}`, held = (await chrome.storage.session.get(slot))[slot]
    if (!live()) return
    if (held && held !== s.requestId) { s.requestId = held; s.unsure = true }
    await chrome.storage.session.set({ [slot]: s.requestId })
    if (!live()) return
    const answer = await ask({ type: 'members-create', clientRequestId: s.requestId, ...body }), code = answer?.data?.code
    if (answer?.ok || code === 'REQUEST_ID_USED') await chrome.storage.session.remove(slot)
    if (!live()) return
    s.sending = false
    if (answer?.ok) {
      // Có thể đây là lượt của lần bấm trước (chưa rõ kết quả): hỏi lại CRM ai đã vào lượt; ai chưa vào thì vẫn còn được chọn.
      s.requestId = crypto.randomUUID(); s.consent = false; s.states = null
      drawMembers(); await friends.reload(); if (!live()) return
      await loadStates(); if (!live()) return
      s.note = s.states && s.selected.size ? 'Những người còn chọn chưa nằm trong lượt này.' : ''; s.unsure = false
      drawMembers(); return
    }
    if (code === 'REQUEST_ID_USED') s.requestId = crypto.randomUUID()
    const bad = ['MESSAGE_LENGTH'].includes(code) ? (answer.data.memberIds || []).map(id => names.get(id)).filter(Boolean) : []
    s.sendError = !answer || answer.error === 'network' ? 'Không rõ CRM đã nhận chưa. Bấm gửi lại được, không tạo lượt thứ hai.' : answer.error === 'stale' ? 'Danh sách thành viên đã đổi. Bấm Thử lại hoặc mở lại nhóm.' : answer.error === 'not-found' ? PROBLEM['crm-cu'] : code === 'TEST_PHONES_ONLY' ? TEST_MODE : friends.refusal(answer) + (bad.length ? ` Người bị quá dài: ${bad.slice(0, 5).join(', ')}${bad.length > 5 ? '…' : ''}` : '')
    drawCompose(); friends.reload(); loadStates()
  }

  let openFriends = () => {}
  globalThis.ZaloMembers = { render, update, close, follow, onFollow: fn => { openFriends = fn } }
})()
