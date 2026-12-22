(() => {
  'use strict'
  const LIMIT = 2 * 1024 * 1024, EXPANDED = 20 * 1024 * 1024
  const error = code => { throw new Error(code) }
  const decode = bytes => new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  const xmlText = value => value.replace(/&(#x[\da-f]+|#\d+|amp|lt|gt|quot|apos);/gi, (_, entity) => {
    const named = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" }
    return entity[0] === '#' ? String.fromCodePoint(entity[1].toLowerCase() === 'x' ? parseInt(entity.slice(2), 16) : Number(entity.slice(1))) : named[entity]
  })
  const attr = (tag, name) => { const m = tag.match(new RegExp('(?:^|\\s)' + name + '\\s*=\\s*(["\'])(.*?)\\1')); return m ? xmlText(m[2]) : '' }
  const texts = xml => [...xml.replace(/<(?:\w+:)?rPh\b[\s\S]*?<\/(?:\w+:)?rPh\s*>/g, '').matchAll(/<(?:\w+:)?t(?:\s[^>]*?)?(?:\/>|>([\s\S]*?)<\/(?:\w+:)?t\s*>)/g)].map(m => xmlText(m[1] || '')).join('')
  const normalizePath = path => { const parts = []; for (const p of path.split('/')) { if (p === '..') parts.pop(); else if (p && p !== '.') parts.push(p) } return parts.join('/') }
  const CRC = Uint32Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n })
  const crc32 = data => { let c = 0xffffffff; for (const b of data) c = CRC[(c ^ b) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0 }
  async function unzip(bytes) {
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength)
    const u16 = n => view.getUint16(n, true), u32 = n => view.getUint32(n, true)
    let end = -1
    for (let i = bytes.length - 22; i >= Math.max(0, bytes.length - 65557); i--) if (u32(i) === 0x06054b50 && i + 22 + u16(i + 20) === bytes.length) { end = i; break }
    if (end < 0 || u16(end + 4) || u16(end + 6) || u16(end + 8) !== u16(end + 10)) error('khong-doc-duoc')
    let pos = u32(end + 16), total = 0
    const files = new Map(), count = u16(end + 10)
    for (let i = 0; i < count; i++) {
      if (u32(pos) !== 0x02014b50) error('khong-doc-duoc')
      const flags = u16(pos + 8), method = u16(pos + 10), crc = u32(pos + 16), size = u32(pos + 24), compressed = u32(pos + 20)
      const nl = u16(pos + 28), el = u16(pos + 30), cl = u16(pos + 32), offset = u32(pos + 42)
      const name = decode(bytes.subarray(pos + 46, pos + 46 + nl))
      pos += 46 + nl + el + cl
      if ((flags & 1) || (method !== 0 && method !== 8) || u32(offset) !== 0x04034b50 || (u16(offset + 6) & 1)) error('khong-doc-duoc')
      total += size
      if (total > EXPANDED) error('qua-lon')
      const start = offset + 30 + u16(offset + 26) + u16(offset + 28)
      if (start + compressed > bytes.length) error('khong-doc-duoc')
      let data = bytes.subarray(start, start + compressed)
      if (method === 8) {
        const reader = new Blob([data]).stream().pipeThrough(new DecompressionStream('deflate-raw')).getReader()
        const chunks = []; let length = 0
        while (true) { const part = await reader.read(); if (part.done) break; length += part.value.length; if (total - size + length > EXPANDED) { await reader.cancel(); error('qua-lon') } chunks.push(part.value) }
        data = new Uint8Array(length); let at = 0; for (const chunk of chunks) { data.set(chunk, at); at += chunk.length }
      }
      if (data.length !== size || files.has(name) || crc32(data) !== crc) error('khong-doc-duoc')
      files.set(name, data)
    }
    return files
  }
  function csv(text) {
    text = text.replace(/^\ufeff/, '')
    if (!text.trim()) error('trong')
    let quote = false, commas = 0, semis = 0, seen = false
    for (let i = 0; i < text.length; i++) { if (text[i] === '"') { if (quote && text[i + 1] === '"') i++; else quote = !quote } else if (!quote && /[\r\n]/.test(text[i])) { if (seen) break } else if (!quote && text[i] === ',') commas++; else if (!quote && text[i] === ';') semis++; if (text[i].trim()) seen = true }
    // Ưu tiên cách tách ra được cột số điện thoại, rồi cách duy nhất đọc được, rồi cách có nhiều hàng đủ cột như tiêu đề hơn, rồi đếm dấu ở tiêu đề.
    const read = separator => { try { const rows = csvRows(text, separator), width = rows[0].cells.length; return { rows, even: width > 1 ? rows.filter(r => r.cells.length === width).length : 0, phone: guessColumns(rows[0].cells).phone >= 0 } } catch (e) { return { error: e, phone: false } } }
    const semi = read(';'), comma = read(',')
    const chosen = semi.phone !== comma.phone ? (semi.phone ? semi : comma)
      : !semi.error !== !comma.error ? (semi.error ? comma : semi)
        : semi.even !== comma.even ? (semi.even > comma.even ? semi : comma)
          : semis && semis >= commas ? semi : comma
    if (chosen.error) throw chosen.error
    return { rows: chosen.rows }
  }
  function csvRows(text, separator) {
    const rows = []
    let value = '', cells = [], line = 1, quoted = false, closed = false
    const addCell = () => { cells.push({ text: value, numeric: false }); value = ''; closed = false }
    const addRow = () => { addCell(); if (cells.some(c => c.text.trim())) rows.push({ line, cells }); cells = []; line++ // hàng như Excel: xuống dòng trong ô không tạo hàng mới
      if (rows.length > 1001) error('qua-nhieu-dong') }
    for (let i = 0; i < text.length; i++) {
      const c = text[i]
      if (quoted) { if (c === '"') { if (text[i + 1] === '"') { value += '"'; i++ } else { quoted = false; closed = true } } else if (c === '\r' || c === '\n') { if (c === '\r' && text[i + 1] === '\n') i++; value += '\n' } else value += c }
      else if (c === '"' && !value && !closed) quoted = true
      else if (c === separator) addCell()
      else if (c === '\r' || c === '\n') { if (c === '\r' && text[i + 1] === '\n') i++; addRow() }
      else { if (closed || c === '"') error('khong-doc-duoc'); value += c }
    }
    if (quoted) error('khong-doc-duoc')
    if (value || cells.length || closed) addRow()
    if (!rows.length) error('trong')
    return rows
  }
  function numberText(value) {
    const match = value.match(/^([+-]?)(\d+)(?:\.(\d*))?[eE]([+-]?\d+)$/)
    if (!match) return value
    const digits = match[2] + (match[3] || ''), point = match[2].length + Number(match[4])
    if (Math.abs(point) > 1000) return value
    return match[1] + (point <= 0 ? '0.' + '0'.repeat(-point) + digits : point >= digits.length ? digits + '0'.repeat(point - digits.length) : digits.slice(0, point) + '.' + digits.slice(point))
  }
  async function xlsx(bytes) {
    const files = await unzip(bytes), get = path => { if (!files.has(path)) error('khong-doc-duoc'); return decode(files.get(path)) }
    const workbook = get('xl/workbook.xml'), sheet = workbook.match(/<(?:\w+:)?sheet\s[^>]*\/?\s*>/)
    if (!sheet) error('trong')
    const id = attr(sheet[0], 'r:id'), rels = get('xl/_rels/workbook.xml.rels')
    const rel = [...rels.matchAll(/<(?:\w+:)?Relationship\s[^>]*\/?\s*>/g)].find(m => attr(m[0], 'Id') === id)
    if (!rel || attr(rel[0], 'TargetMode') === 'External') error('khong-doc-duoc')
    const target = attr(rel[0], 'Target'), path = normalizePath(target.startsWith('/') ? target : 'xl/' + target)
    const shared = files.has('xl/sharedStrings.xml') ? [...get('xl/sharedStrings.xml').matchAll(/<(?:\w+:)?si(?:\s[^>]*?)?(?:\/>|>([\s\S]*?)<\/(?:\w+:)?si\s*>)/g)].map(m => texts(m[1] || '')) : []
    const rows = []; let prior = 0
    for (const row of get(path).matchAll(/<(?:\w+:)?row\b([^>]*?)(?:\/>|>([\s\S]*?)<\/(?:\w+:)?row\s*>)/g)) {
      const line = Number(attr(row[1], 'r')) || prior + 1; prior = line
      const cells = []; let next = 0
      for (const cell of (row[2] || '').matchAll(/<(?:\w+:)?c\b([^>]*?)(?:\/>|>([\s\S]*?)<\/(?:\w+:)?c\s*>)/g)) {
        const ref = attr(cell[1], 'r').match(/^([A-Z]+)/i), type = attr(cell[1], 't'), body = cell[2] || ''
        const index = ref ? [...ref[1].toUpperCase()].reduce((n, c) => n * 26 + c.charCodeAt(0) - 64, 0) - 1 : next
        if (index > 16383) error('khong-doc-duoc')
        const v = body.match(/<(?:\w+:)?v(?:\s[^>]*)?>([\s\S]*?)<\/(?:\w+:)?v\s*>/), raw = v ? xmlText(v[1]) : ''
        const numeric = (!type || type === 'n') && !!raw
        if (type === 's' && (!/^\d+$/.test(raw) || Number(raw) >= shared.length)) error('khong-doc-duoc')
        cells[index] = { text: type === 's' ? shared[Number(raw)] : type === 'inlineStr' ? texts(body) : numeric ? numberText(raw).replace(/\.0*$/, '') : raw, numeric }
        next = index + 1
      }
      if (cells.some(c => c && c.text.trim())) { rows.push({ line, cells: Array.from(cells, c => c || { text: '', numeric: false }) }); if (rows.length > 1001) error('qua-nhieu-dong') }
    }
    if (!rows.length) error('trong')
    return { rows }
  }
  async function readSheet(bytes, name) {
    try {
      if (!(bytes instanceof Uint8Array) || typeof name !== 'string') error('khong-doc-duoc')
      if (bytes.length > LIMIT) error('qua-lon')
      if (!bytes.length) error('trong')
      if (/\.csv$/i.test(name)) return csv(decode(bytes))
      if (/\.xlsx$/i.test(name)) return await xlsx(bytes)
      error('khong-doc-duoc')
    } catch (e) { if (['qua-lon', 'qua-nhieu-dong', 'khong-doc-duoc', 'trong'].includes(e.message)) throw e; error('khong-doc-duoc') }
  }
  function guessColumns(cells) {
    const find = names => cells.findIndex(c => names.includes((c?.text || '').trim().toLowerCase()))
    return { name: find(['tên', 'ten', 'name', 'displayname', 'họ tên']), phone: find(['số điện thoại', 'so dien thoai', 'phone', 'phonee164', 'sđt', 'sdt']), note: find(['ghi chú', 'ghi chu', 'note', 'notes']) }
  }
  function toRows(sheet, columns) {
    return sheet.rows.slice(1).map(row => {
      const cell = index => row.cells[index] || { text: '', numeric: false }
      const p = cell(columns.phone); let phone = p.text.trim()
      if (p.numeric && /^[35789]\d{8}$/.test(phone)) phone = '0' + phone
      return { line: row.line, name: cell(columns.name).text.trim() || phone, phone, note: cell(columns.note).text.replace(/\r\n?/g, '\n').replace(/^[ \t]+|[ \t]+$/g, '') }
    })
  }
  const api = { readSheet, guessColumns, toRows }
  globalThis.ZaloSheet = api
  if (typeof module !== 'undefined' && module.exports) module.exports = api
})()
