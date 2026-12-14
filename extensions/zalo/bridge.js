// Cầu nối giữa trang Zalo và tiện ích. Giữ mã tài khoản của tab này suốt đời trang, vì phần nền có thể bị Chrome cho ngủ bất kỳ lúc nào.
(() => {
  'use strict'
  const MAX_WAITING = 2000
  let hookReady = false
  const docId = crypto.randomUUID() // mỗi lần trang tải có một mã riêng: lệnh thứ hai chỉ đi tiếp nếu vẫn đúng tài liệu này
  let uid = ''
  let waiting = [] // tới trước khi biết là tài khoản nào: chỉ giữ trong bộ nhớ
  let chain = Promise.resolve()
  const pending = new Map() // id lệnh → hàm trả lời
  let commandCount = 0
  const pause = ms => new Promise(resolve => setTimeout(resolve, ms))
  const deliver = async data => {
    for (let attempt = 0; attempt < 4; attempt++) {
      try {
        if ((await chrome.runtime.sendMessage({ type: 'page-event', uid, data }))?.ok) return
      } catch { if (!chrome.runtime?.id) return } // tiện ích vừa được cập nhật: tab cần tải lại
      await pause(500 * 2 ** attempt)
    }
  }
  const forward = data => { chain = chain.then(() => deliver(data)) }
  forward({ kind: 'page-start' }) // trước mọi dữ liệu của trang này
  document.addEventListener('crm-zalo-event', event => {
    let data
    try { data = JSON.parse(String(event.detail || '')) } catch { return }
    if (!data || typeof data !== 'object') return
    hookReady = true // mọi sự kiện đúng dạng từ hook đều chứng tỏ hook đang chạy, kể cả khi hook-ready tới trước lúc cầu nối nghe
    if (data.kind === 'hook-ready') return
    if (data.kind === 'request-result') { pending.get(data.id)?.({ ok: data.ok === true, reason: String(data.reason || '').slice(0, 40), docId, socketSeq: Number.isSafeInteger(data.socketSeq) ? data.socketSeq : 0, count: Number.isSafeInteger(data.count) && data.count >= 0 ? Math.min(data.count, 20) : 0 }); return } // kết quả lệnh: không chuyển cho phần nền như sự kiện thường
    if (['messages', 'groups', 'hidden'].includes(data.kind) && !uid) { waiting = [...waiting, data].slice(-MAX_WAITING); return }
    if (data.kind === 'account' && typeof data.uid === 'string' && data.uid) {
      if (uid && uid !== data.uid) waiting = []
      uid = data.uid
      forward(data)
      for (const held of waiting.splice(0)) forward(held)
      return
    }
    forward(data)
  })
  chrome.runtime.onMessage.addListener((message, _sender, reply) => {
    if (message?.type === 'probe') reply({ hookReady, uid })
    if (message?.type === 'request-old') {
      if (message.expectDocId !== undefined && message.expectDocId !== docId) { reply({ ok: false, reason: 'khac-trang', docId, socketSeq: 0 }); return }
      const id = `${Date.now()}_${++commandCount}`
      const timer = setTimeout(() => { pending.delete(id); reply({ ok: false, reason: 'khong-co-hook' }) }, 5000)
      pending.set(id, result => { clearTimeout(timer); pending.delete(id); reply(result) })
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'request-old', id, cmd: message.cmd, lastId: message.lastId ?? null, ...(Number.isSafeInteger(message.expectSocketSeq) ? { expectSocketSeq: message.expectSocketSeq } : {}) }) }))
      return true // trả lời bất đồng bộ
    }
    if (message?.type === 'request-group-names') {
      const id = `${Date.now()}_${++commandCount}`
      const timer = setTimeout(() => { pending.delete(id); reply({ ok: false, reason: 'khong-co-hook' }) }, message.dryRun === true ? 5000 : 20000) // gọi mạng chờ tối đa 20 giây
      pending.set(id, result => { clearTimeout(timer); pending.delete(id); reply(result) })
      const ids = Array.isArray(message.ids) ? message.ids.slice(0, 21) : []
      document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'request-group-names', id, ids, dryRun: message.dryRun === true }) }))
      return true
    }
  })
  document.dispatchEvent(new Event('crm-zalo-bridge-ready'))
})()
