'use strict'
// Kho trong máy của bản độc lập. Mọi khoá bắt đầu bằng `uid`; không file nào khác tự mở kho này.
;(() => {
  const NAME = 'vni-zalo-local', VERSION = 1
  /** Bảng: khoá và các chỉ mục `[tên, đường dẫn, duy nhất]`. */
  const TABLES = {
    accounts: { key: 'uid' },
    chats: { key: ['uid', 'key'] },
    messages: { key: ['uid', 'chatKey', 'messageId'], indexes: [['bySent', ['uid', 'chatKey', 'sentAt']]] },
    customers: { key: ['uid', 'id'], indexes: [['byThread', ['uid', 'threadId']], ['byPhone', ['uid', 'phoneE164']]] },
    tags: { key: ['uid', 'id'] },
    notes: { key: ['uid', 'id'], indexes: [['byCustomer', ['uid', 'customerId']]] },
    reminders: { key: ['uid', 'id'], indexes: [['byCustomer', ['uid', 'customerId']]] },
    logs: { key: ['uid', 'id'], indexes: [['byCustomer', ['uid', 'customerId']]] },
    replies: { key: ['uid', 'id'], indexes: [['byShortcut', ['uid', 'shortcut'], true]] },
    people: { key: ['uid', 'id'] },
    calls: { key: ['uid', 'nonce'], indexes: [['byGranted', ['uid', 'grantedAt']]] },
    guard: { key: 'uid' },
    blocks: { key: ['uid', 'peerId'] },
  }
  /** Sổ lời gọi giữ hạn mức trong ngày, `guard` giữ dừng an toàn: không bị xoá theo dữ liệu. */
  const KEPT = ['calls', 'guard']
  let opening = null
  const open = () => opening ??= new Promise((resolve, reject) => {
    const request = indexedDB.open(NAME, VERSION)
    request.onupgradeneeded = () => {
      for (const [name, { key, indexes = [] }] of Object.entries(TABLES)) {
        const store = request.result.createObjectStore(name, { keyPath: key })
        for (const [index, path, unique = false] of indexes) store.createIndex(index, path, { unique })
      }
    }
    request.onsuccess = () => {
      const db = request.result
      db.onversionchange = db.onclose = () => { opening = null; db.close() }
      resolve(db)
    }
    request.onerror = () => { opening = null; reject(request.error) }
  })
  const wait = request => new Promise((resolve, reject) => { request.onsuccess = () => resolve(request.result); request.onerror = () => reject(request.error) })
  /** Lỗi có mã, để cổng và trang riêng trả đúng câu. */
  const refuse = code => Object.assign(new Error(code), { code })
  /** Một giao dịch. `fn` chỉ được chờ yêu cầu của chính kho này; ném lỗi thì cả giao dịch bị bỏ. */
  const run = async (stores, mode, fn) => {
    const tx = (await open()).transaction(stores, mode)
    const done = new Promise((resolve, reject) => { tx.oncomplete = resolve; tx.onabort = tx.onerror = () => reject(tx.error || refuse('aborted')) })
    done.catch(() => {})
    let value
    try { value = await fn(tx) } catch (error) { try { tx.abort() } catch { /* đã tự bỏ */ } throw error }
    await done
    return value
  }
  /** Mọi dòng của một tài khoản, hoặc các dòng có khoá bắt đầu bằng `[uid, ...rest]`. */
  const rangeOf = (uid, ...rest) => IDBKeyRange.bound([uid, ...rest], [uid, ...rest, []])
  const get = (tx, store, key) => wait(tx.objectStore(store).get(key))
  const put = (tx, store, row) => wait(tx.objectStore(store).put(row))
  const remove = (tx, store, key) => wait(tx.objectStore(store).delete(key))
  const all = (tx, store, uid, ...rest) => wait(tx.objectStore(store).getAll(rangeOf(uid, ...rest)))
  const by = (tx, store, index, uid, ...rest) => wait(tx.objectStore(store).index(index).getAll(IDBKeyRange.only([uid, ...rest])))
  /** Đi lần lượt qua con trỏ; `visit(cursor)` trả `false` để dừng. */
  const walk = (request, visit) => new Promise((resolve, reject) => {
    request.onerror = () => reject(request.error)
    request.onsuccess = () => {
      const cursor = request.result
      if (!cursor) return resolve()
      try { if (visit(cursor) === false) return resolve() } catch (error) { return reject(error) }
    }
  })
  /** Phép kiểm chat ẩn trên một tập mã: nhận mã người, mã nhóm, hoặc `{ threadId, isGroup }`. */
  const hiddenTest = hidden => what => {
    const C = globalThis.ZaloExtensionCore
    return typeof what === 'string' ? hidden.has(what) || C.isHiddenGroup(hidden, what) : C.isHiddenChat(hidden, what)
  }
  const STALE = Symbol('stale')
  /**
   * Đọc hay ghi thứ có chat hoặc khách. Danh sách ẩn đổi theo thứ tự: `hiding` xuống đĩa → `hiddenIds` → dọn và tăng `hiddenVersion`,
   * nên lấy phiên bản, rồi tập ẩn, rồi kiểm lại phiên bản trong giao dịch là đủ để không bao giờ ghi theo một tập đã cũ.
   */
  const guarded = async (uid, hiddenOf, stores, mode, fn) => {
    for (let round = 0; round < 3; round++) {
      const before = await api.db.run(['guard'], 'readonly', tx => get(tx, 'guard', uid))
      if (before?.hiding) break
      const hidden = await hiddenOf()
      if (!hidden) break
      const out = await api.db.run([...new Set([...stores, 'guard'])], mode, async tx => {
        const now = await get(tx, 'guard', uid)
        if (now?.hiding) throw refuse('hidden-unknown')
        if ((now?.hiddenVersion || 0) !== (before?.hiddenVersion || 0)) return STALE
        return fn(tx, hiddenTest(hidden))
      })
      if (out !== STALE) return out
    }
    throw refuse('hidden-unknown')
  }
  const api = globalThis.ZaloLocal = globalThis.ZaloLocal || {}
  api.db = { NAME, TABLES, KEPT, run, guarded, refuse, rangeOf, wait, get, put, remove, all, by, walk, hiddenTest }
})()
