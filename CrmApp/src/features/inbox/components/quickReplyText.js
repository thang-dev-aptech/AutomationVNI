export function expandQuickReply(content, { customerName, employeeName, channelName } = {}) {
  const values = new Map([
    ['ten_khach', customerName],
    ['ten_nhan_vien', employeeName],
    ['ten_trang', channelName],
  ])
  return content.replace(/\{([^{}]+)\}/g, (token, name) => values.has(name) ? (values.get(name) ?? '') : token)
}

export function normalizeQuickReplySearch(text) {
  return text.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd')
}

export function quickReplyToken(text, cursor) {
  const match = /(?:^|\s)\/([\p{L}\p{M}\p{N}_-]*)$/u.exec(text.slice(0, cursor))
  if (!match) return null
  const query = match[1]
  const suffix = /^[\p{L}\p{M}\p{N}_-]*/u.exec(text.slice(cursor))[0]
  return { start: cursor - query.length - 1, end: cursor + suffix.length, query }
}
