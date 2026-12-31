'use strict'
// Giao diện chung của bảng bên và cửa sổ nhỏ: gắn lớp Bootstrap cho phần tử dựng bằng JS, nền động và nút dừng nền.
;(() => {
  const OWN_BUTTONS = ['tile', 'sh', 'head'] // nút có kiểu riêng trong panel.css
  const EXTRA = { muted: ['text-secondary'], warnbox: ['alert', 'alert-warning'], pill: ['badge', 'rounded-pill'], people: ['list-group', 'list-group-flush'], person: ['list-group-item'], sec: ['card'], wait: ['shadow-lg', 'ui-enter'] }
  /** Thêm lớp Bootstrap theo thẻ và lớp sẵn có; lớp cũ giữ nguyên. */
  function dress(e) {
    const list = e.classList, tag = e.localName
    for (const [name, extra] of Object.entries(EXTRA)) if (list.contains(name)) list.add(...extra)
    if (tag === 'button') list.add('btn', ...(list.contains('primary') ? ['btn-primary'] : OWN_BUTTONS.some(name => list.contains(name)) ? [] : ['btn-outline-primary']))
    else if (tag === 'select') list.add('form-select')
    else if (tag === 'textarea' || (tag === 'input' && !list.contains('form-check-input'))) list.add('form-control')
    else if (tag === 'section') list.add('card')
    return e
  }

  // Nền chạy lâu hơn 5 giây nên phải có chỗ dừng. Lựa chọn nằm trong localStorage của tiện ích, dùng chung cho mọi trang của nó.
  const KEY = 'ui-motion', root = document.documentElement, toggles = new Map()
  let idle = false, idleTimer
  const isOff = () => { try { return localStorage.getItem(KEY) === 'off' } catch { return false } }
  function draw() {
    const off = isOff()
    root.dataset.motion = off ? 'off' : idle ? 'idle' : 'on'
    for (const [button, paint] of toggles) if (button.isConnected) paint(off)
  }
  /** Gắn việc dừng/chạy nền vào một nút. `paint(off)` vẽ lại nút. Nút phải ở trên trang rồi; nút cũ đã rời trang được bỏ ngay. */
  function motionToggle(button, paint) {
    button.classList.add('motion-toggle')
    button.addEventListener('click', () => { try { localStorage.setItem(KEY, isOff() ? 'on' : 'off') } catch { /* trình duyệt chặn kho: chỉ không nhớ được */ } draw() })
    for (const old of toggles.keys()) if (!old.isConnected) toggles.delete(old)
    toggles.set(button, paint)
    paint(isOff())
    return button
  }
  // Bảng bên mở cả ngày: một phút không ai rê chuột hay gõ phím ở đây thì nền tự nghỉ, có thao tác lại chạy tiếp.
  const IDLE_MS = 60_000
  function wake() {
    clearTimeout(idleTimer); idleTimer = setTimeout(() => { idle = true; draw() }, IDLE_MS)
    if (idle) { idle = false; draw() }
  }
  for (const type of ['pointermove', 'pointerdown', 'keydown', 'focus']) addEventListener(type, wake, { passive: true })
  addEventListener('storage', event => { if (event.key === KEY || event.key === null) draw() })

  const layer = document.createElement('div')
  layer.className = 'bg-motion'; layer.setAttribute('aria-hidden', 'true')
  layer.append(...[1, 2, 3].map(() => document.createElement('i')))
  document.body.prepend(layer)
  draw(); wake()
  /** Câu chữ của bản đang chạy. Trang không nạp `panel-profile.js` thì giữ nguyên. */
  const say = text => { const change = globalThis.ZaloPanelProfile?.say; return change && typeof text === 'string' ? change(text) : text }
  globalThis.ZaloUi = Object.freeze({ dress, motionToggle, say })
})()
