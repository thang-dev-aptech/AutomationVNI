// Cầu nối giữa trang Zalo và tiện ích. Giữ mã tài khoản của tab này suốt đời trang, vì phần nền có thể bị Chrome cho ngủ bất kỳ lúc nào.
(() => {
  'use strict'
  const MAX_WAITING = 2000
  let hookReady = false
  let uid = ''
  let waiting = [] // tới trước khi biết là tài khoản nào: chỉ giữ trong bộ nhớ
  let chain = Promise.resolve()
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
    if (data.kind === 'hook-ready') { hookReady = true; return }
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
  })
  document.dispatchEvent(new Event('crm-zalo-bridge-ready'))
})()
