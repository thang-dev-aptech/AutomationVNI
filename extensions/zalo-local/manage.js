'use strict'
// Trang quản lý của bản độc lập. Mọi dữ liệu hỏi phần nền qua `call`; trang không giữ gì của phiên cũ.
;(() => {
  const T = globalThis.ZaloTables, { icon } = globalThis.ZaloIcons, { dress, motionToggle } = globalThis.ZaloUi
  const $ = id => document.getElementById(id), view = $('view')
  const send = message => chrome.runtime.sendMessage(message).catch(() => null)
  const PAGES = [['customers', 'users', 'Khách'], ['reminders', 'clock', 'Nhắc việc'], ['replies', 'message', 'Tin mẫu'], ['export', 'inbox', 'Xuất hội thoại'], ['excel', 'upload', 'Nhập, xuất Excel'], ['backup', 'archive', 'Sao lưu'], ['settings', 'tags', 'Cài đặt']]
  const ERRORS = {
    'need-start': 'Chưa bắt đầu với tài khoản Zalo này.', 'hidden-unknown': 'Đang chờ danh sách chat ẩn từ Zalo. Hãy mở tab Zalo, hoặc tải lại tab đó (F5). Trang này tự hiện lại khi có.',
    'not-found': 'Mục này không còn nữa.', invalid: 'Thông tin chưa đúng. Hãy xem lại các ô vừa nhập.', 'duplicate-phone': 'Số điện thoại này đã có ở một khách khác.', 'duplicate-shortcut': 'Mã gõ tắt này đã dùng cho một tin mẫu khác.', 'in-use': 'Thẻ này đi cùng tiện ích nên không đổi tên hay xoá được.',
  }
  /** `turn` tăng mỗi lần xoá màn: câu trả lời của lượt cũ bị bỏ, kể cả khi phiên vẫn như cũ. */
  let state = null, turn = 0, owner = ''
  const LATE = Object.assign(new Error('late'), { code: 'late' })
  const refuse = code => Object.assign(new Error(code), { code })

  // ── Dựng màn ──────────────────────────────────────────────────────────────
  const node = (tag, text, parent, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = text; if (cls) e.className = cls; dress(e); parent?.append(e); return e }
  let toastTimer
  const toast = text => { $('toast').textContent = text; $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => { $('toast').hidden = true }, 6000) }
  const fail = error => { if (error?.code !== 'late') toast(ERRORS[error?.code] || error?.say || 'Chưa làm được. Hãy thử lại.') }
  /** Nút khoá lại tới khi việc xong, để bấm hai lần không thành hai việc. */
  const button = (parent, label, run, cls) => {
    const b = node('button', label, parent, cls); b.type = 'button'
    b.addEventListener('click', async () => { if (b.disabled) return; b.disabled = true; try { await run() } catch (error) { fail(error) } finally { b.disabled = false } })
    return b
  }
  const field = (parent, label, tag = 'input', props = {}) => { const box = node('label', label, parent), input = node(tag, null, box); Object.assign(input, props); return input }
  const check = (parent, label, checked) => { const box = node('label', null, parent, 'check'), input = document.createElement('input'); input.type = 'checkbox'; input.className = 'form-check-input'; input.checked = checked; box.append(input, label); return input }
  const card = title => { const s = node('section', null, view); if (title) node('h2', title, s); return s }
  const link = (parent, text, path) => { const a = node('a', text, parent); a.href = `#${path}`; return a }
  const chip = (parent, tag) => { const c = node('span', null, parent, 'chip'), dot = node('i', null, c); dot.style.background = tag.color; c.append(tag.name); return c }
  const form = (parent, submit) => { const f = node('form', null, parent); f.className = 'card'; f.addEventListener('submit', event => { event.preventDefault(); submit() }); return f }
  const saver = (f, label, run) => { const b = button(f, label, run, 'primary'); b.style.justifySelf = 'start'; return b }
  const save = (blob, name) => { const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 60000) }
  /** Ngày theo giờ Việt Nam, dạng ô nhập ngày. */
  const dayOf = at => new Date(at + 7 * 3600000).toISOString().slice(0, 10)

  // ── Hỏi phần nền ──────────────────────────────────────────────────────────
  const ask = async (op, extra, session) => {
    const answer = await send({ ...extra, type: 'local', op, session })
    if (!answer?.ok) throw refuse(answer?.error || 'unexpected')
    return answer
  }
  const call = async (op, extra = {}) => {
    const mine = turn
    try { const { data } = await ask(op, extra, state?.session || ''); if (mine !== turn) throw LATE; return data } catch (error) {
      if (mine !== turn) throw LATE
      if (error.code === 'account-changed') { setTimeout(() => { if (mine === turn) restart() }, 300); throw LATE }
      throw error
    }
  }
  /**
   * Xuất nhiều lượt trong đúng một phiên. Vừa ẩn chat thì phiên đổi: bỏ hết và gom lại; đổi tài khoản thì dừng.
   * Phiên và tài khoản lấy từ cùng một câu trả lời, nên không bao giờ gom nhầm của tài khoản khác.
   */
  const gather = async run => {
    const owner = state?.account
    for (let round = 0; round < 3; round++) {
      const now = await send({ type: 'get-state' })
      if (!now?.session || now.account !== owner) throw Object.assign(refuse('stopped'), { say: 'Tài khoản Zalo vừa đổi hoặc vừa ngắt nên đã dừng.' })
      try {
        const out = await run((op, extra) => ask(op, extra, now.session).then(answer => answer.data))
        if ((await ask('overview', {}, now.session)).session === now.session) return out
      } catch (error) { if (error.code !== 'account-changed') throw error }
    }
    throw Object.assign(refuse('stopped'), { say: 'Danh sách chat ẩn đang thay đổi liên tục. Hãy thử lại sau ít giây.' })
  }

  // ── Khách ─────────────────────────────────────────────────────────────────
  const filter = { search: '', tagId: '', page: 1 } // giữ khi quay lại danh sách; xoá khi đổi phiên
  const views = {
    async customers(id) {
      if (id) return customer(id)
      const tags = await call('tags.list')
      const head = node('div', null, view, 'line'); node('h1', 'Khách', head, 'grow'); button(head, 'Thêm khách', () => { location.hash = '#customers/new' }, 'primary')
      const bar = node('div', null, view, 'line'), search = node('input', null, bar, 'grow'), select = node('select', null, bar)
      Object.assign(search, { type: 'search', placeholder: 'Tìm theo tên hoặc số', value: filter.search }); search.setAttribute('aria-label', 'Tìm khách')
      select.setAttribute('aria-label', 'Lọc theo thẻ'); select.style.width = 'auto'; node('option', 'Mọi thẻ', select).value = ''
      for (const tag of tags) node('option', `${tag.name} (${tag.customers})`, select).value = tag.id
      select.value = tags.some(tag => tag.id === filter.tagId) ? filter.tagId : ''; filter.tagId = select.value
      const list = card(), pager = node('div', null, view, 'line')
      let asked = 0, timer
      const load = async () => {
        const mine = ++asked, { items, total } = await call('customers.list', filter)
        if (mine !== asked) return
        list.replaceChildren(); pager.replaceChildren()
        if (!items.length) { node('p', filter.search || filter.tagId ? 'Không có khách nào khớp.' : 'Chưa có khách. Khách tự có khi bạn nhận tin cá nhân, hoặc nhập từ file Excel.', list, 'muted'); if (filter.page > 1) { filter.page = 1; await load() } return }
        const table = node('table', null, node('div', null, list, 'scroll')), top = node('tr', null, node('thead', null, table)), body = node('tbody', null, table)
        for (const name of ['Tên', 'Số điện thoại', 'Ngày sinh', 'Thẻ']) node('th', name, top).scope = 'col'
        for (const item of items) {
          const row = node('tr', null, body), first = node('td', null, row)
          if (item.id) link(first, item.displayName || 'Chưa rõ tên', `customers/${item.id}`); else { node('span', `${item.displayName} · bạn bè, chưa có hồ sơ `, first); button(first, 'Tạo hồ sơ', async () => { location.hash = `#customers/${(await call('customers.open', { peerId: item.peerId })).id}` }) }
          node('td', item.phoneE164 || '', row, 'num'); node('td', T.birthdayText(item.birthday), row, 'num')
          const cell = node('td', null, row); for (const tag of item.tags || []) chip(cell, tag)
        }
        const pages = Math.ceil(total / 50); node('span', `${total} khách${pages > 1 ? `, trang ${filter.page}/${pages}` : ''}`, pager, 'muted')
        if (filter.page > 1) button(pager, 'Trang trước', () => { filter.page--; return load() })
        if (filter.page < pages) button(pager, 'Trang sau', () => { filter.page++; return load() })
      }
      const again = () => { filter.page = 1; load().catch(fail) }
      search.addEventListener('input', () => { filter.search = search.value; clearTimeout(timer); timer = setTimeout(again, 250) })
      select.addEventListener('change', () => { filter.tagId = select.value; again() })
      await load()
    },

    async reminders() {
      node('h1', 'Nhắc việc', view)
      const bar = node('div', null, view, 'line'), select = node('select', null, bar); select.setAttribute('aria-label', 'Chọn việc cần xem'); select.style.width = 'auto'
      node('option', 'Hôm nay và quá hạn', select).value = 'today'; node('option', 'Mọi việc chưa xong', select).value = 'open'
      const list = card(); let asked = 0
      const load = async () => {
        const mine = ++asked, items = await call('reminders.list', { due: select.value })
        if (mine !== asked) return
        list.replaceChildren()
        if (!items.length) node('p', select.value === 'today' ? 'Hôm nay không có việc nào.' : 'Không có việc nào chưa xong. Thêm nhắc việc trong hồ sơ của khách.', list, 'muted')
        for (const item of items) { const row = node('div', null, list, 'item line'), text = node('div', null, row, 'grow'); node('p', item.title, text); node('span', `${T.time(item.dueAtUtc)}${item.late ? ', quá hạn' : ''} · `, text, item.late ? 'late' : 'muted'); link(text, item.customerName || 'Chưa rõ tên', `customers/${item.customerId}`); button(row, 'Đã xong', async () => { await call('reminders.done', { id: item.id }); await load() }) }
      }
      select.addEventListener('change', () => load().catch(fail))
      await load()
    },

    async replies() {
      node('h1', 'Tin mẫu', view)
      node('p', 'Đặt mã gõ tắt, ví dụ hp, rồi gõ /hp trong ô chat Zalo. Tiện ích chỉ điền chữ, bạn vẫn là người bấm gửi.', view, 'muted')
      const box = node('div', null, view), list = card('Đã có')
      const edit = item => {
        box.replaceChildren()
        const f = form(box, () => done.click()); node('h2', item ? 'Sửa tin mẫu' : 'Thêm tin mẫu', f)
        const row = node('div', null, f, 'fields')
        const title = field(row, 'Tiêu đề', 'input', { maxLength: 200, value: item?.title || '' }), code = field(row, 'Mã gõ tắt (chữ không dấu và số)', 'input', { maxLength: 21, value: item?.shortcut || '', placeholder: 'hp' }), fallback = field(row, 'Khi không rõ tên khách thì gọi là', 'input', { maxLength: 50, value: item?.fallback || 'bạn' })
        const content = field(f, 'Nội dung', 'textarea', { maxLength: 4000, rows: 6, value: item?.content || '' })
        const vars = node('div', null, f, 'line'); node('span', 'Chèn:', vars, 'muted')
        for (const [name, label] of [['ten_khach', 'Tên khách'], ['ten_nhan_vien', 'Tên người gửi'], ['ten_trang', 'Tên tài khoản Zalo']]) button(vars, label, () => { content.setRangeText(`{${name}}`, content.selectionStart, content.selectionEnd, 'end'); content.focus() })
        const line = node('div', null, f, 'line')
        const done = button(line, 'Lưu tin mẫu', async () => { await call('replies.save', { id: item?.id || null, title: title.value, content: content.value, fallback: fallback.value, shortcut: code.value }); toast('Đã lưu tin mẫu.'); edit(null); await load() }, 'primary')
        if (item) { button(line, 'Bỏ sửa', () => edit(null)); title.focus() }
      }
      const load = async () => {
        const items = await call('replies.list'), rows = node('div')
        for (const item of items) {
          const row = node('div', null, rows, 'item'), line = node('div', null, row, 'line'); node('strong', item.title, line, 'grow'); if (item.shortcut) node('span', `/${item.shortcut}`, line, 'chip')
          button(line, 'Sửa', () => edit(item)); button(line, 'Xoá', async () => { if (confirm(`Xoá tin mẫu "${item.title}"?`)) { await call('replies.delete', { id: item.id }); await load() } })
          node('p', item.content, row, 'muted')
        }
        if (!items.length) node('p', 'Chưa có tin mẫu nào.', rows, 'muted')
        list.replaceChildren(list.firstElementChild, rows)
      }
      edit(null); await load()
    },

    async settings() {
      const [now, tags] = await Promise.all([call('settings.get'), call('tags.list')])
      node('h1', 'Cài đặt', view)
      const f = form(view, () => done.click()); node('h2', 'Người gửi và gõ tắt', f)
      const sender = field(f, 'Tên người gửi trong tin mẫu và ghi chú', 'input', { maxLength: 100, value: now.senderName, placeholder: now.accountName })
      const on = check(f, 'Cho gõ tắt tin mẫu trong ô chat Zalo', now.shortcutsOn)
      const done = saver(f, 'Lưu cài đặt', async () => { await call('settings.save', { senderName: sender.value, shortcutsOn: on.checked }); toast('Đã lưu cài đặt.') })
      const box = card('Thẻ')
      const editor = (parent, tag) => {
        const row = node('div', null, parent, 'item line'), color = node('input', null, row), name = node('input', null, row, 'grow')
        Object.assign(color, { type: 'color', value: tag?.color || '#2867AC' }); color.style.width = '52px'; color.setAttribute('aria-label', 'Màu thẻ')
        Object.assign(name, { maxLength: 100, value: tag?.name || '', placeholder: 'Tên thẻ mới', disabled: !!tag?.system }); name.setAttribute('aria-label', 'Tên thẻ')
        button(row, tag ? 'Lưu' : 'Thêm thẻ', async () => { await call('tags.save', { id: tag?.id || null, name: name.value, color: color.value }); toast('Đã lưu thẻ.'); await load() })
        if (tag && !tag.system) button(row, 'Xoá', async () => { if (confirm(`Xoá thẻ "${tag.name}"? Thẻ được gỡ khỏi ${tag.customers} khách.`)) { await call('tags.delete', { id: tag.id }); await load() } })
        if (tag?.system) node('p', 'Khách có thẻ này không bao giờ nhận tin gửi hàng loạt hay lời mời kết bạn từ tiện ích.', row, 'muted')
      }
      for (const tag of tags) editor(box, tag)
      editor(box, null)
      const danger = card('Xoá dữ liệu')
      node('p', 'Xoá khách, thẻ, ghi chú, nhắc việc, tin mẫu và tin đã lưu của tài khoản này trên máy. Tin trong Zalo không bị ảnh hưởng. Không lấy lại được nếu chưa sao lưu.', danger)
      button(danger, 'Xoá hết dữ liệu của tài khoản này', async () => { if (!confirm('Xoá hết dữ liệu của tài khoản này trên máy?\n\nKhông lấy lại được nếu chưa sao lưu.')) return; const uid = state.account; await ask('wipe', { uid }, state.session); toast('Đã xoá dữ liệu.') }, 'btn-danger').style.justifySelf = 'start'
    },
  }
  /** Vẽ lại hồ sơ sau một thao tác mà giữ chữ đang gõ dở ở các ô khác. `done`: ô vừa được lưu. */
  const redraw = async done => {
    const kept = [...view.querySelectorAll('[data-keep]')].filter(input => input.value !== input.defaultValue && !done.includes(input.dataset.keep)).map(input => [input.dataset.keep, input.value]), mine = turn + 1
    await show()
    if (turn !== mine) return
    for (const [name, value] of kept) { const input = view.querySelector(`[data-keep="${name}"]`); if (input) input.value = value }
    view.focus({ preventScroll: true })
  }
  async function customer(id) {
    const fresh = id === 'new', [c, tags] = await Promise.all([fresh ? { displayName: '', zaloName: '', phoneE164: '', birthday: null, tags: [], notes: [], reminders: [] } : call('customers.get', { id }), call('tags.list')])
    const back = node('p', null, view); link(back, '← Danh sách khách', 'customers')
    node('h1', fresh ? 'Thêm khách' : c.name || 'Chưa rõ tên', view)
    const f = form(view, () => done.click()), row = node('div', null, f, 'fields')
    const name_ = field(row, 'Tên', 'input', { maxLength: 200, value: c.displayName, placeholder: c.zaloName }), phone = field(row, c.hasChat ? 'Số điện thoại' : 'Số điện thoại (bắt buộc)', 'input', { type: 'tel', maxLength: 30, value: c.phoneE164 }), birthday = field(row, 'Ngày sinh (ngày/tháng hoặc ngày/tháng/năm)', 'input', { maxLength: 10, value: T.birthdayText(c.birthday), placeholder: '05/03/1990' })
    for (const [input, name] of [[name_, 'name'], [phone, 'phone'], [birthday, 'birthday']]) { input.dataset.keep = name; input.defaultValue = input.value }
    const done = saver(f, 'Lưu khách', async () => {
      const date = birthday.value.trim() ? T.parseBirthday(birthday.value) : null
      if (birthday.value.trim() && !date) { birthday.focus(); throw Object.assign(refuse('birthday'), { say: 'Ngày sinh chưa đúng. Ví dụ: 05/03 hoặc 05/03/1990.' }) }
      if (phone.value.trim() && !T.parsePhone(phone.value)) { phone.focus(); throw Object.assign(refuse('phone'), { say: 'Số điện thoại chưa đúng. Ví dụ: 0912345678.' }) }
      const saved = await call('customers.save', { id: fresh ? null : id, displayName: name_.value, phone: phone.value, birthday: date })
      toast('Đã lưu khách.')
      if (fresh) location.hash = `#customers/${saved.id}`; else await redraw(['name', 'phone', 'birthday'])
    })
    if (fresh) return
    const own = card('Thẻ'), line = node('div', null, own, 'line')
    for (const tag of c.tags) { const x = button(chip(line, tag), '×', async () => { await call('customers.tag', { id, tagId: tag.id, on: false }); await redraw([]) }); x.setAttribute('aria-label', `Gỡ thẻ ${tag.name}`) }
    const left = tags.filter(tag => !c.tags.some(has => has.id === tag.id)), select = node('select', null, line); select.style.width = 'auto'; select.setAttribute('aria-label', 'Gắn thêm thẻ'); node('option', 'Gắn thêm thẻ', select).value = ''
    for (const tag of left) node('option', tag.name, select).value = tag.id
    select.addEventListener('change', () => { if (select.value) call('customers.tag', { id, tagId: select.value, on: true }).then(() => redraw([])).catch(fail) })

    const jobs = card('Nhắc việc'), add = node('div', null, jobs, 'fields')
    const title = field(add, 'Việc cần làm', 'input', { maxLength: 200 }), at = field(add, 'Lúc (giờ Việt Nam)', 'input', { type: 'datetime-local', value: `${dayOf(Date.now() + 86400000)}T09:00` })
    title.dataset.keep = 'job'
    button(jobs, 'Thêm nhắc việc', async () => { await call('reminders.save', { customerId: id, title: title.value, dueAtUtc: Date.parse(`${at.value}:00+07:00`) }); await redraw(['job']) }).style.justifySelf = 'start'
    for (const item of c.reminders) { const one = node('div', null, jobs, 'item line'), text = node('div', null, one, 'grow'); node('p', item.title, text); node('span', `${T.time(item.dueAtUtc)}${item.done ? ', đã xong' : item.dueAtUtc < Date.now() ? ', quá hạn' : ''}`, text, !item.done && item.dueAtUtc < Date.now() ? 'late' : 'muted'); if (!item.done) button(one, 'Đã xong', async () => { await call('reminders.done', { id: item.id }); await redraw([]) }) }

    const notes = card('Ghi chú'), body = field(notes, 'Ghi chú mới', 'textarea', { maxLength: 4000, rows: 3 })
    body.dataset.keep = 'note'
    button(notes, 'Thêm ghi chú', async () => { await call('notes.add', { customerId: id, body: body.value }); await redraw(['note']) }).style.justifySelf = 'start'
    for (const item of c.notes) { const one = node('div', null, notes, 'item line'), text = node('div', null, one, 'grow'); node('p', item.body, text); node('span', `${item.authorName} · ${T.time(item.createdAt)}`, text, 'muted'); button(one, 'Xoá', async () => { if (confirm('Xoá ghi chú này?')) { await call('notes.delete', { id: item.id }); await redraw([]) } }) }
  }
  Object.assign(views, globalThis.ZaloManageFiles({ view, node, button, field, card, save, call, ask, gather, toast, fail, refuse, dayOf, state: () => state, restart: () => restart() }))

  // ── Chuyển mục, đổi phiên ─────────────────────────────────────────────────
  const place = () => { const [page, id = ''] = location.hash.slice(1).split('/'); return views[page] ? [page, id] : ['customers', ''] }
  /** Xoá màn rồi vẽ lại mục đang mở. */
  async function show() {
    const mine = ++turn, [page, id] = place()
    view.replaceChildren()
    for (const a of $('nav').children) a.dataset.page === page ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current')
    $('account').textContent = state?.connected ? state.accountName || '' : ''
    if (!state) return
    if (!state.session) { node('h1', 'Chưa bắt đầu', view); node('p', 'Mở chat.zalo.me và đăng nhập, rồi bấm Bắt đầu. Nếu vừa đổi tài khoản, đợi vài giây trang này tự hiện lại.', view); const a = node('a', 'Mở trang Bắt đầu', node('p', null, view), 'btn btn-primary'); a.href = 'start.html'; return }
    try { await views[page](id) } catch (error) {
      if (mine !== turn || error.code === 'late') return
      view.replaceChildren(); node('h1', PAGES.find(([name]) => name === page)[2], view); node('p', ERRORS[error.code] || 'Chưa đọc được dữ liệu. Hãy tải lại trang này.', view).setAttribute('role', 'alert')
      if (error.code === 'not-found') link(node('p', null, view), '← Danh sách khách', 'customers')
    }
  }
  let asked = 0
  /** Phiên đổi (đổi tài khoản, vừa ẩn chat) hoặc chưa biết chat ẩn: bỏ mọi thứ đang hiện trước, rồi mới tải lại. */
  const apply = next => {
    const before = state; state = next
    if (before && before.session === next.session && before.known === next.known && before.connected === next.connected) return
    if (owner !== next.account) { owner = next.account; Object.assign(filter, { search: '', tagId: '', page: 1 }) }
    show()
  }
  const restart = async () => { const mine = ++asked, next = await send({ type: 'get-state' }); if (mine !== asked) return; if (!next) { if (!state) node('p', 'Không đọc được trạng thái tiện ích. Hãy tải lại trang này.', view); return } state = null; apply(next) }
  for (const [page, shape, label] of PAGES) { const a = link($('nav'), label, page); a.dataset.page = page; a.prepend(icon(shape, 18)) }
  motionToggle($('motion'), off => { const label = off ? 'Chạy nền động' : 'Dừng nền động'; $('motion').replaceChildren(icon(off ? 'play' : 'pause', 16)); $('motion').title = label; $('motion').setAttribute('aria-label', label) })
  chrome.runtime.onMessage.addListener(message => { if (message?.type === 'state-changed') { ++asked; apply(message.state) } })
  addEventListener('hashchange', () => { show(); view.focus({ preventScroll: true }); scrollTo(0, 0) })
  restart()
})()
