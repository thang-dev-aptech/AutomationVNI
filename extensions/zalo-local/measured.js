'use strict'
// Số đo gửi từ tab Zalo: dựng lại từng trường, chỉ giữ số đếm và chữ trong tập đóng. Nằm trong `storage.session`, tắt Chrome là hết.
;(() => {
  const L = globalThis.ZaloLocal
  const count = value => Number.isSafeInteger(value) && value >= 0 ? value : 0
  const pick = (input, names) => Object.fromEntries(names.map(name => [name, count(input?.[name])]))
  const PATH = /^\/api\/[a-z/]{1,40}$/, PATHS = 10
  /** Hàm thuần. */
  L.cleanMeasure = input => ({
    oSoanTin: {
      the: ['div', 'textarea', 'khac'].includes(input?.oSoanTin?.the) ? input.oSoanTin.the : null,
      contenteditable: typeof input?.oSoanTin?.contenteditable === 'boolean' ? input.oSoanTin.contenteditable : null,
      ...pick(input?.oSoanTin, ['soLanThay', 'soLanKhongNhan']),
    },
    banBe: { ...pick(input?.banBe, ['tong', 'coDob', 'coSdob']), kieuDob: pick(input?.banBe?.kieuDob, ['number', 'string', 'khac']) },
    tinDen: pick(input?.tinDen, ['tong', 'coCliMsgId']),
    camXuc: {
      duongDan: Array.isArray(input?.camXuc?.duongDan) ? [...new Set(input.camXuc.duongDan.filter(path => typeof path === 'string' && PATH.test(path)))].slice(0, PATHS) : [],
      ...pick(input?.camXuc, ['soLan']),
    },
  })
  const saved = async () => (await chrome.storage.session.get('shortcutTabs')).shortcutTabs || {}
  let chain = Promise.resolve()
  /** Ghi báo cáo mới nhất của một tab; `changed` khi tab vừa mất hay vừa có lại ô soạn tin. */
  L.measured = (tabId, message) => {
    const run = chain.then(async () => {
      const tabs = await saved(), old = tabs[tabId], composer = message.composer !== false
      const measure = L.cleanMeasure({ ...(message.doLuong && typeof message.doLuong === 'object' ? message.doLuong : old?.measure), oSoanTin: message.oSoanTin })
      const { [tabId]: _old, ...others } = tabs
      await chrome.storage.session.set({ shortcutTabs: { ...Object.fromEntries(Object.entries(others).slice(-4)), [tabId]: { composer, measure, at: Date.now() } } })
      return { changed: (old?.composer ?? true) !== composer }
    })
    chain = run.catch(() => {})
    return run
  }
  /** Có tab Zalo đang mở mà không thấy ô soạn tin. */
  L.composerGone = async () => {
    const gone = Object.entries(await saved()).filter(([, tab]) => !tab.composer)
    for (const [id] of gone) if (await chrome.tabs.get(Number(id)).catch(() => null)) return true
    return false
  }
  L.measures = async () => L.cleanMeasure(Object.values(await saved()).sort((a, b) => b.at - a.at)[0]?.measure)
})()
