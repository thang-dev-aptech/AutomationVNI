'use strict'
// Phần tính toán của gõ tắt tin mẫu: không đụng tới trang, không gọi gì.
;(() => {
  const SHOWN = 8
  /** Chữ trong ô, bỏ khác biệt do trình duyệt thêm vào khi dựng ô soạn tin. */
  const plain = text => String(text ?? '').replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ').replace(/[\u200b\ufeff]/g, '').replace(/\n+$/, '')
  /** Mã đang gõ. Bộ gõ tiếng Việt có thể đã thêm dấu vào mã, nên bỏ dấu trước khi so. */
  const codeOf = text => {
    const bare = plain(text).normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/đ/g, 'd')
    return /^\/[a-z0-9]{0,20}$/.test(bare) ? bare.slice(1) : null
  }
  const suggest = (items, code) => {
    const byCode = (a, b) => a.code < b.code ? -1 : a.code > b.code ? 1 : 0
    const first = items.filter(item => item.code.startsWith(code)).sort(byCode)
    const rest = items.filter(item => !item.code.startsWith(code) && item.code.includes(code)).sort(byCode)
    return [...first, ...rest].slice(0, SHOWN)
  }
  /** Ô soạn tin nhiều dòng trả một dòng trống thành hai hay ba dấu xuống dòng, tuỳ cách trang dựng: chỉ so có xuống dòng hay không. */
  const lines = text => plain(text).replace(/\n{2,}/g, '\n')
  const sameText = (a, b) => lines(a) === lines(b)
  globalThis.ZaloShortcut = { codeOf, suggest, sameText }
})()
