// Đo trên Zalo thật để làm phần sau: chỉ đếm, không giữ tên, mã, số điện thoại hay nội dung nào. Chạy trước hook.js để đếm được cả lời đọc của tiện ích.
(() => {
  'use strict'
  const PATH = /^\/api\/[a-z/]{1,40}$/, WAIT_MS = 3000
  const stringify = JSON.stringify
  const seen = { banBe: { tong: 0, coDob: 0, coSdob: 0, kieuDob: { number: 0, string: 0, khac: 0 } }, tinDen: { tong: 0, coCliMsgId: 0 }, camXuc: { duongDan: [], soLan: 0 } }
  let waiting = false
  const changed = () => {
    if (waiting) return
    waiting = true
    setTimeout(() => { waiting = false; document.dispatchEvent(new CustomEvent('vni-local-zalo-measure', { detail: stringify(seen) })) }, WAIT_MS)
  }
  const real = value => value !== undefined && value !== null && value !== 0 && value !== '' && value !== '0'
  const friends = rows => {
    if (rows.length < seen.banBe.tong || !rows.length || !rows.every(row => row && typeof row === 'object' && row.userId && ('zaloName' in row || 'displayName' in row))) return
    const dates = rows.map(row => row.dob).filter(real), kind = type => dates.filter(value => typeof value === type).length
    const number = kind('number'), string = kind('string')
    seen.banBe = { tong: rows.length, coDob: dates.length, coSdob: rows.filter(row => real(row.sdob)).length, kieuDob: { number, string, khac: dates.length - number - string } }
    changed()
  }
  const messages = rows => {
    const others = rows.filter(row => row?.msgId && real(row.uidFrom)) // '0' là tin của chính mình
    if (!others.length) return
    seen.tinDen.tong += others.length
    seen.tinDen.coCliMsgId += others.filter(row => real(row.cliMsgId)).length
    changed()
  }
  const count = value => {
    for (let layer = value, depth = 0; layer && typeof layer === 'object' && depth < 3; layer = layer.data, depth++) {
      if (Array.isArray(layer)) return friends(layer)
      for (const field of ['msgs', 'groupMsgs']) if (Array.isArray(layer[field])) messages(layer[field])
    }
  }
  JSON.parse = new Proxy(JSON.parse, {
    apply(target, self, args) {
      const out = Reflect.apply(target, self, args)
      try { count(out) } catch { /* phần đo không bao giờ được làm hỏng trang */ }
      return out
    },
  })
  try {
    new PerformanceObserver(list => {
      for (const { name } of list.getEntries()) {
        const path = new URL(name).pathname
        if (!path.includes('reaction')) continue
        seen.camXuc.soLan++
        if (PATH.test(path) && !seen.camXuc.duongDan.includes(path) && seen.camXuc.duongDan.length < 10) seen.camXuc.duongDan.push(path)
        changed()
      }
    }).observe({ type: 'resource', buffered: true })
  } catch { /* trình duyệt không cho nghe: bỏ mục cảm xúc */ }
})()
