'use strict'
// Gõ tắt tin mẫu trong ô chat Zalo: ngoại lệ duy nhất của luật "không chèn gì vào trang Zalo".
// Chỉ thay chữ trong ô soạn tin sau khi người dùng chọn một mẫu; không bao giờ phát phím Enter hay bấm nút gửi, và chữ đang gõ không rời trang.
;(() => {
  const { codeOf, suggest, sameText } = globalThis.ZaloShortcut
  const EDITABLE = '[contenteditable=""],[contenteditable="true"],[contenteditable="plaintext-only"]'
  const FILL_MS = 3000, LOOK_MS = 2000, GONE_MS = 10000
  const life = new AbortController(), pause = ms => new Promise(done => setTimeout(done, ms))
  let uid = '' // chỉ lấy từ sự kiện `account`: tin giải mã xong muộn còn mang chủ cũ
  let chat = null, turn = 0 // `turn` đổi mỗi khi đổi chat hay tài khoản; Zalo có thể dùng lại cùng một ô cho chat khác
  let on = false, items = [], asked = 0, blocked = false
  let menu = null // { box, code, list, index }
  let filling = null // { box, typed, turn, wrote }
  const eaten = new Set() // phím đã bị nuốt mà chưa thấy nhả

  /** Tiện ích vừa được cập nhật thì đoạn mã này mồ côi: gỡ hết, tab dùng lại được sau khi tải lại. */
  const alive = () => {
    if (chrome.runtime?.id) return true
    life.abort(); close(); host?.remove()
    return false
  }
  const send = async message => { try { return await chrome.runtime.sendMessage(message) } catch { return null } }

  // ── Ô soạn tin ────────────────────────────────────────────────────────────
  const boxOf = el => el?.tagName === 'TEXTAREA' ? el : el?.isContentEditable ? el.closest?.(EDITABLE) || null : null
  const composer = () => boxOf(document.activeElement)
  const read = box => box.tagName === 'TEXTAREA' ? box.value : box.innerText
  const write = (box, text) => {
    if (box.tagName === 'TEXTAREA') {
      box.setRangeText(text, 0, box.value.length, 'end')
      box.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }))
      return
    }
    getSelection().selectAllChildren(box)
    document.execCommand('insertText', false, text)
  }
  const copy = async text => {
    try { await navigator.clipboard.writeText(text); return true } catch { /* trang không cho: dùng lệnh chép cũ */ }
    let done = false
    const put = event => { event.clipboardData.setData('text/plain', text); event.preventDefault(); event.stopImmediatePropagation(); done = true }
    window.addEventListener('copy', put, { capture: true })
    try { document.execCommand('copy') } catch { /* không chép được: báo ở dưới */ }
    window.removeEventListener('copy', put, { capture: true })
    return done
  }

  // ── Danh sách gợi ý và câu báo, trong shadow root đóng ────────────────────
  let host = null, view = null, noteTimer = 0
  const CSS = `:host { all: initial }
    .box { font: 14px/1.4 system-ui, sans-serif; color: #1c2430; background: #fff; border: 1px solid #c9d1dc; border-radius: 8px; box-shadow: 0 6px 24px rgb(0 0 0 / .18); overflow: hidden }
    .row { display: flex; gap: 10px; padding: 8px 12px; cursor: pointer }
    .row.on { background: #e5efff }
    .code { flex: none; font-weight: 600; color: #0b57c2 }
    .title { overflow: hidden; text-overflow: ellipsis; white-space: nowrap }
    .note { padding: 8px 12px }`
  const stage = box => {
    if (!host) {
      host = document.createElement('div')
      view = host.attachShadow({ mode: 'closed' })
      const sheet = new CSSStyleSheet(); sheet.replaceSync(CSS); view.adoptedStyleSheets = [sheet]
      // Bấm trong danh sách không làm ô soạn tin mất con trỏ, và trang không thấy cú bấm này.
      for (const type of ['pointerdown', 'mousedown', 'mouseup', 'pointerup', 'click']) view.addEventListener(type, event => { event.stopPropagation(); if (type === 'mousedown') event.preventDefault() })
    }
    const area = box.getBoundingClientRect(), width = Math.min(420, Math.max(240, area.width))
    host.style.cssText = `all:initial;position:fixed;z-index:2147483647;left:${Math.max(8, Math.min(area.left, innerWidth - width - 8))}px;bottom:${Math.max(8, innerHeight - area.top + 6)}px;width:${width}px`
    if (!host.isConnected) document.documentElement.append(host)
    const frame = document.createElement('div'); frame.className = 'box'
    view.replaceChildren(frame)
    return frame
  }
  const part = (parent, className, text) => { const el = document.createElement('div'); el.className = className; el.textContent = text; parent.append(el); return el }
  const draw = () => {
    const frame = stage(menu.box)
    frame.setAttribute('role', 'listbox')
    menu.list.forEach((item, index) => {
      const row = part(frame, index === menu.index ? 'row on' : 'row', '')
      row.setAttribute('role', 'option'); row.setAttribute('aria-selected', String(index === menu.index))
      part(row, 'code', `/${item.code}`); part(row, 'title', item.title)
      row.addEventListener('click', event => { if (event.isTrusted && menu?.list[index] === item) choose(item) })
    })
  }
  const close = () => { menu = null; clearTimeout(noteTimer); host?.remove() }
  const note = (box, text) => { close(); part(stage(box), 'note', text).setAttribute('role', 'status'); noteTimer = setTimeout(close, 6000) }

  /** Dựng lại gợi ý theo chữ đang có trong ô. */
  const look = box => {
    if (filling && !filling.wrote) return
    filling = null // đã điền xong mà có chữ mới: người dùng gõ tiếp, thôi đọc lại
    const code = on && uid && !blocked && box && box === composer() ? codeOf(read(box)) : null
    const list = code === null ? [] : suggest(items, code)
    if (!list.length) { if (menu) close(); return }
    // Gõ thêm thì về dòng đầu; danh sách mẫu tải lại giữa chừng thì giữ dòng đang chọn.
    const kept = menu?.box === box && menu.code === code ? list.findIndex(item => item.id === menu.list[menu.index]?.id) : -1
    clearTimeout(noteTimer)
    menu = { box, code, list, index: Math.max(0, kept) }
    draw()
  }

  // ── Điền mẫu ──────────────────────────────────────────────────────────────
  const frames = () => Promise.race([new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))), pause(500)])
  const choose = async item => {
    const { box } = menu, job = { box, typed: read(box), turn }
    close()
    filling = job
    try {
      const answer = await Promise.race([send({ type: 'shortcut-fill', id: item.id, uid, chat }), pause(FILL_MS)])
      // Từ đây tới lúc chèn không có lượt chờ nào.
      if (filling !== job || job.turn !== turn || composer() !== box || read(box) !== job.typed) return
      if (!answer?.ok || typeof answer.text !== 'string') { note(box, 'Chưa lấy được tin mẫu. Hãy thử lại, hoặc dùng nút Chép trong bảng bên.'); return }
      write(box, answer.text)
      job.wrote = true
      await frames()
      if (filling !== job || job.turn !== turn) return
      const took = sameText(read(box), answer.text)
      seen[took ? 'soLanThay' : 'soLanKhongNhan']++
      if (!took) note(box, await copy(answer.text) ? 'Zalo không nhận chữ. Đã chép mẫu, hãy xoá ô rồi Dán bằng Ctrl+V.' : 'Zalo không nhận chữ. Hãy dùng nút Chép trong bảng bên.')
      report(box)
    } finally { if (filling === job) filling = null }
  }

  // ── Phím ──────────────────────────────────────────────────────────────────
  const swallow = event => { event.preventDefault(); event.stopImmediatePropagation() }
  const listen = (target, type, fn) => target.addEventListener(type, event => { if (alive()) fn(event) }, { capture: true, signal: life.signal })
  listen(window, 'keydown', event => {
    if (!event.isTrusted || event.isComposing) return
    const { key } = event, box = boxOf(event.target)
    if (event.repeat && eaten.has(key)) return swallow(event) // còn giữ phím vừa chọn mẫu: không để lần lặp lọt xuống trang
    eaten.delete(key)
    if (!box) return
    const eat = () => { eaten.add(key); swallow(event) }
    if (filling?.box === box && key === 'Enter') return eat()
    if (menu?.box !== box || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return
    if (codeOf(read(box)) !== menu.code) return close() // trang tự đổi chữ trong ô mà không báo
    if (key === 'ArrowDown' || key === 'ArrowUp') {
      eat(); menu.index = (menu.index + (key === 'ArrowDown' ? 1 : menu.list.length - 1)) % menu.list.length; draw()
    } else if (key === 'Enter' || key === 'Tab') { eat(); choose(menu.list[menu.index]) } else if (key === 'Escape') { eat(); close() }
  })
  listen(window, 'keypress', event => { if (event.isTrusted && eaten.has(event.key)) swallow(event) })
  listen(window, 'keyup', event => { if (event.isTrusted && eaten.delete(event.key)) swallow(event) })
  for (const type of ['input', 'compositionend']) listen(window, type, event => { if (event.isTrusted) look(boxOf(event.target)) })
  listen(window, 'focusout', event => { if (menu && boxOf(event.target) === menu.box) close() })
  listen(window, 'blur', event => { if (event.target === window) eaten.clear() })
  listen(window, 'resize', () => { if (menu) draw() })

  // ── Tài khoản và chat của trang ───────────────────────────────────────────
  const ask = async () => {
    const mine = ++asked, who = uid
    if (!who || blocked) return
    let answer = null
    for (let i = 0; i < 3 && !answer; i++) { if (i) await pause(1000); answer = await send({ type: 'shortcut-list', uid: who }) }
    if (mine !== asked || who !== uid || blocked) return
    on = answer?.on === true
    items = on && Array.isArray(answer.items) ? answer.items : []
    look(composer())
  }
  const moved = () => { turn++; filling = null; if (host?.isConnected) close() }
  const sameChat = (a, b) => !!a && !!b && a.threadId === b.threadId && a.isGroup === b.isGroup
  listen(document, 'vni-local-zalo-event', event => {
    let data
    try { data = JSON.parse(String(event.detail || '')) } catch { return }
    if (data?.kind === 'page-blocked') { blocked = true; on = false; items = []; moved() }
    if (data?.kind === 'account' && typeof data.uid === 'string' && data.uid && data.uid !== uid) {
      uid = data.uid; chat = null; on = false; items = []
      moved(); ask()
    }
    if (data?.kind === 'open-chat') {
      const next = data.chat && data.ownerUid === uid && typeof data.chat.threadId === 'string' ? { threadId: data.chat.threadId, isGroup: data.chat.isGroup === true } : null
      if (sameChat(next, chat)) return // báo lại đúng chat đang mở thì chưa đổi gì
      chat = next; moved()
    }
  })
  chrome.runtime.onMessage.addListener(message => { if (message?.type === 'shortcuts-changed' && alive()) ask() })

  // ── Báo cho phần nền: còn thấy ô soạn tin không, và các số đếm ────────────
  const seen = { the: null, contenteditable: null, soLanThay: 0, soLanKhongNhan: 0 }
  let composerSeen = true, missingSince = 0
  const report = box => {
    if (box) {
      seen.the = box.tagName === 'TEXTAREA' ? 'textarea' : box.tagName === 'DIV' ? 'div' : 'khac'
      seen.contenteditable = box.tagName !== 'TEXTAREA'
    }
    return send({ type: 'shortcut-report', composer: composerSeen, oSoanTin: seen })
  }
  const watch = () => {
    if (!alive()) return clearInterval(timer)
    if (!chat || blocked || document.visibilityState !== 'visible') { missingSince = 0; return }
    const box = [...document.querySelectorAll(`${EDITABLE},textarea`)].find(el => el.checkVisibility({ visibilityProperty: true }))
    if (box) missingSince = 0; else missingSince ||= Date.now()
    const now = !!box || (Date.now() - missingSince < GONE_MS && composerSeen)
    const fresh = !!box && !seen.the
    if (now === composerSeen && !fresh) return
    composerSeen = now
    report(box)
  }
  const timer = setInterval(watch, LOOK_MS)
  report(null) // trang mới: bỏ câu báo còn lại của trang trước
  listen(document, 'vni-local-zalo-measure', event => {
    let doLuong
    try { doLuong = JSON.parse(String(event.detail || '')) } catch { return }
    send({ type: 'shortcut-report', composer: composerSeen, oSoanTin: seen, doLuong })
  })
})()
