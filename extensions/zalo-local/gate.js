// Cổng trang của bản độc lập, chạy trong trang Zalo ngay trước hook.js. Hai bản tiện ích cùng chạy trên một trang thì bản này đứng yên:
// không đưa dữ liệu ra, không gọi Zalo. Lúc trang chưa tải xong thì chưa biết có bản CRM hay không, nên giữ sự kiện lại.
(() => {
  'use strict'
  const MAX = 2000
  const KEPT = ['account', 'hidden'] // mất một trong hai thì phần nền không biết đang là ai, hay chat nào phải chừa ra
  let held = [], state = 'giu'
  const report = () => document.dispatchEvent(new CustomEvent('vni-local-zalo-event', { detail: '{"kind":"page-blocked","reason":"hai-ban"}' }))
  const block = () => { if (state === 'chan') return; state = 'chan'; held = []; report() }
  /** Cờ của bản CRM có thể xuất hiện mà không có sự kiện nào, nên xem lại ở mỗi lần hỏi. */
  const blocked = () => { if (globalThis.__crmZaloReadHook) block(); return state === 'chan' }
  const open = () => {
    if (blocked() || state !== 'giu' || document.readyState !== 'complete') return
    state = 'mo'
    for (const { send } of held.splice(0)) send()
  }
  const hold = (event, send) => {
    held.push({ kind: event.kind, send })
    if (held.length <= MAX) return
    const old = held.findIndex(item => item.kind === 'messages'), next = old >= 0 ? old : held.findIndex(item => !KEPT.includes(item.kind))
    if (next >= 0) held.splice(next, 1)
  }
  globalThis.ZaloPageGate = {
    /** Kết quả của một lệnh luôn được đi: phần nền đang đợi nó. */
    emit: (event, send) => { if (event.kind === 'request-result') send(); else if (!blocked()) state === 'mo' ? send() : hold(event, send) },
    allow: () => !blocked() && state === 'mo',
  }
  for (const name of ['crm-zalo-event', 'crm-zalo-bridge-ready']) document.addEventListener(name, block)
  // Cầu nối báo `page-start` (phần nền xoá cờ chặn của tab) trước hai sự kiện này, nên báo lại ở đây là luôn tới sau.
  for (const name of ['vni-local-zalo-bridge-ready', 'vni-local-zalo-command']) document.addEventListener(name, () => { if (blocked()) report() })
  document.addEventListener('readystatechange', open)
  open()
})()
