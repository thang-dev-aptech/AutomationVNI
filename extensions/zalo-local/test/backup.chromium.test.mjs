// Sao lưu và khôi phục của bản độc lập trong Chromium thật.
import test from 'node:test'
import assert from 'node:assert/strict'
import { api, catchFiles, choose, dump, files, hide, holding, local, meet, need, page, press, putRow, shows, startOver } from './local-world.mjs'

/** Trang quản lý kèm cách hỏi phần nền y như trang tự hỏi. `__stop` là số lần hỏi được đi thẳng trước khi giữ câu trả lời lại. */
const backupPage = async w => {
  const s = await page(w, 'manage.html#backup')
  await catchFiles(w, s)
  await w.run(s, `(() => {
    window.__asked = 0; window.__stop = Infinity; window.__wait = new Promise(done => { window.__go = done })
    window.__gate = async () => { const now = await chrome.runtime.sendMessage({ type: 'get-state' }), r = await chrome.runtime.sendMessage({ type: 'local', op: 'backup.gate', session: now.session }); if (!r.ok) throw Object.assign(new Error(r.error), { code: r.error }); if (++window.__asked > window.__stop) await window.__wait; return r.data }
    window.__try = run => run().then(value => ({ value }), error => ({ code: error.code || error.name }))
    window.__sign = async data => JSON.stringify({ format: 'vni-zalo-doc-lap', version: 1, uid: ${JSON.stringify(w.zalo.uid)}, createdAt: Date.now(), sha256: [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(JSON.stringify(data))))].map(x => x.toString(16).padStart(2, '0')).join(''), data })
    return 1
  })()`)
  return s
}
const uidOf = w => JSON.stringify(w.zalo.uid)
const create = (w, s) => w.run(s, `ZaloBackup.create(__gate, ${uidOf(w)}).then(blob => blob.text())`)
const inspect = (w, s, body) => w.run(s, `__try(() => ZaloBackup.inspect(new File([${JSON.stringify(body)}], 'x.json'), { uid: ${uidOf(w)} }).then(x => x.counts))`)
const restore = (w, s, body) => w.run(s, `__try(async () => ZaloBackup.restore((await ZaloBackup.inspect(new File([${JSON.stringify(body)}], 'x.json'), { uid: ${uidOf(w)} })).data, __gate, ${uidOf(w)}))`)
const sign = (w, s, data) => w.run(s, `__sign(${JSON.stringify(data)})`)
/** Xin một lượt đọc Zalo cho tới khi câu trả lời là câu cuối cùng: lượt của phần nền chen vào thì đợi. */
const refusal = async (w, kind) => {
  let out
  await w.waitFor(async () => { out = await api(w, 'POST', 'active-calls', { kind, nonce: `thu-${Math.random()}` }); assert.notEqual(out.status, 200, 'không được cấp thêm lượt'); return !['qua-som', 'dang-co-luot'].includes(out.data.reason) }, 'sổ lời gọi không trả lời dứt khoát', 80000)
  return out.data.reason
}

test('sao luu roi khoi phuc du', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w)
  const { id } = await meet(w, '100001', 'Khách Một')
  const tag = await need(w, 'tags.save', { name: 'Học viên', color: '#2867AC' })
  await need(w, 'customers.save', { id, displayName: 'Tên tôi đặt', phone: '0912345678', birthday: { day: 5, month: 3, year: null } })
  await need(w, 'customers.tag', { id, tagId: tag.id, on: true })
  await need(w, 'notes.add', { customerId: id, body: 'Gọi buổi tối' })
  await need(w, 'reminders.save', { customerId: id, title: 'Gọi lại', dueAtUtc: Date.now() })
  await need(w, 'replies.save', { title: 'Học phí', content: 'Chào {ten_khach}', fallback: 'bạn', shortcut: 'hp' })
  await need(w, 'settings.save', { senderName: 'Người Gửi', shortcutsOn: false })
  const before = await dump(w)
  await press(w, s, 'Tải bản sao lưu về')
  const [body] = await files(w, s)
  await shows(w, s, 'Đã sao lưu hôm nay')
  await startOver(w)
  for (const name of ['notes', 'reminders', 'replies']) assert.equal((await w.rows(name)).length, 0, name)
  await shows(w, s, 'Chưa sao lưu lần nào')
  await choose(w, s, body, 'sao-luu.json')
  await shows(w, s, 'Khôi phục từ file này')
  await press(w, s, 'Khôi phục từ file này')
  await shows(w, s, 'Đã khôi phục')
  const after = await dump(w), plain = rows => rows.map(row => JSON.stringify(row, Object.keys(row).sort())).sort()
  for (const name of ['customers', 'tags', 'notes', 'reminders', 'logs', 'replies', 'messages']) assert.deepEqual(plain(after[name]), plain(before[name]), name)
  assert.deepEqual(after.accounts[0].settings, { senderName: 'Người Gửi', shortcutsOn: false })
  for (const chat of before.chats) assert.ok(after.chats.some(row => row.key === chat.key), chat.key)
})

test('file hong va file tai khoan khac', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w)
  await meet(w, '100001', 'Khách Một')
  const body = await create(w, s), file = JSON.parse(body), before = await dump(w)
  const cases = {
    'một byte đổi': [body.replace('Khách Một', 'Khách Mốt'), 'bad-hash'],
    'cắt đôi': [body.slice(0, body.length / 2), 'bad-file'],
    'tài khoản khác': [JSON.stringify({ ...file, uid: 'nguoi-khac' }), 'other-account'],
    'phiên bản khác': [JSON.stringify({ ...file, version: 2 }), 'bad-version'],
    'file khác': ['{"a":1}', 'bad-file'],
    'dòng sai kiểu': [await sign(w, s, { ...file.data, messages: file.data.messages.map((row, i) => i === 1 ? { ...row, sentAt: 'hôm qua' } : row) }), 'bad-file'],
    'dòng của người khác': [await sign(w, s, { ...file.data, customers: file.data.customers.map(row => ({ ...row, uid: 'nguoi-khac' })) }), 'bad-file'],
    'khoá chat giả': [await sign(w, s, { ...file.data, messages: file.data.messages.map(row => ({ ...row, chatKey: 'group:khac' })) }), 'bad-file'],
    'thiếu bảng': [await sign(w, s, { ...file.data, notes: undefined }), 'bad-file'],
  }
  for (const [name, [text, code]] of Object.entries(cases)) assert.equal((await restore(w, s, text)).code, code, name)
  await choose(w, s, cases['tài khoản khác'][0], 'x.json')
  await shows(w, s, 'Bản sao lưu này của tài khoản Zalo khác')
  assert.deepEqual(await dump(w), before)
  assert.ok((await inspect(w, s, body)).value.customers === 1)
})

test('hong giua chung khong mat du lieu', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w)
  await meet(w, '100001', 'Khách Một')
  const body = await create(w, s)
  await need(w, 'replies.save', { title: 'Mẫu mới', content: 'x', fallback: '', shortcut: 'moi' })
  const before = await dump(w)
  await w.run(s, `(() => { const put = IDBObjectStore.prototype.put; window.__put = put; let n = 0; IDBObjectStore.prototype.put = function (row) { if (++n === 4) throw new Error('hong'); return put.call(this, row) }; return 1 })()`)
  assert.ok((await restore(w, s, body)).code)
  assert.deepEqual(await dump(w), before)
  await w.run(s, 'IDBObjectStore.prototype.put = window.__put; 1')
  assert.ok((await restore(w, s, body)).value.restored > 0)
  assert.equal((await w.rows('replies')).length, 0)
})

test('an va gan the sau khi sao luu', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w)
  await meet(w, '100001', 'Khách Một', 'tin của một'); const two = await meet(w, '100002', 'Khách Hai')
  const body = await create(w, s)
  const system = (await need(w, 'tags.list')).find(tag => tag.system)
  await need(w, 'customers.tag', { id: two.id, tagId: system.id, on: true })
  await hide(w, { people: ['100001'] })
  await w.waitFor(async () => !(await w.rows('customers')).some(row => row.threadId === '100001'), 'chưa dọn chat vừa ẩn')
  const done = await restore(w, s, body)
  assert.ok(done.value?.droppedHidden > 0, JSON.stringify(done))
  const store = JSON.stringify(await dump(w)), again = await create(w, s), sheet = JSON.stringify((await need(w, 'customers.export', { page: 1 })).rows)
  for (const where of [store, again, sheet]) for (const mark of ['100001', 'Khách Một', 'tin của một']) assert.ok(!where.includes(mark), mark)
  const kept = (await w.rows('customers')).find(row => row.threadId === '100002')
  assert.deepEqual(kept.tagIds, [system.id])
  assert.deepEqual((await w.rows('blocks')).map(row => row.peerId), ['100002'])
  // Ẩn người có thẻ "Không liên hệ Zalo": file chỉ còn mã ở dấu chặn, không còn gì khác của họ.
  await hide(w, { people: ['100001', '100002'] })
  await w.waitFor(async () => !(await w.rows('customers')).some(row => row.threadId === '100002'), 'chưa dọn người có thẻ')
  const last = await create(w, s)
  assert.equal(last.split('100002').length - 1, 1, last.slice(0, 600)); assert.ok(last.includes('"peerId":"100002"') && !last.includes('Khách Hai'))
})

test('an chat giua luc hoi va luc ghi', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w)
  await meet(w, '100001', 'Khách Một', 'tin của một'); await meet(w, '100002', 'Khách Hai', 'tin của hai')
  const body = await create(w, s)
  /** Chạy `run` tới lúc câu trả lời của phần nền bị giữ, cho danh sách ẩn đổi và dọn xong, rồi thả. */
  const between = async (run, change) => {
    await w.run(s, `(() => { window.__asked = 0; window.__stop = 0; window.__wait = new Promise(done => { window.__go = done }); window.__out = null; __try(${run}).then(x => { window.__out = x }); return 1 })()`)
    await w.waitFor(async () => await w.run(s, 'window.__asked') === 1, 'chưa hỏi phần nền')
    const version = (await w.rows('guard'))[0].hiddenVersion
    await change()
    await w.waitFor(async () => { const [guard] = await w.rows('guard'); return guard.hiddenVersion > version && !guard.hiding }, 'chưa dọn xong')
    await w.run(s, 'window.__stop = Infinity; window.__go(); 1')
    await w.waitFor(async () => !!await w.run(s, 'window.__out'), 'chưa xong lượt đang giữ')
    return w.run(s, 'window.__out')
  }
  const file = `new File([${JSON.stringify(body)}], 'x.json')`
  const restored = await between(`async () => ZaloBackup.restore((await ZaloBackup.inspect(${file}, { uid: ${uidOf(w)} })).data, __gate, ${uidOf(w)})`, () => hide(w, { people: ['100001'] }))
  assert.ok(restored.value, JSON.stringify(restored))
  assert.ok(!JSON.stringify(await dump(w)).includes('100001'))
  const made = await between(`async () => (await ZaloBackup.create(__gate, ${uidOf(w)})).text()`, () => hide(w, { people: ['100001', '100002'] }))
  for (const mark of ['100001', '100002', 'tin của hai']) assert.ok(!made.value.includes(mark), mark)

  // Phần nền chết giữa lúc ghi danh sách ẩn mới và lúc dọn: không ai đọc ghi được cho tới khi dọn xong.
  await hide(w, {})
  await meet(w, '100003', 'Khách Ba', 'tin của ba')
  const before = await dump(w), hold = await holding(w, 'ZaloLocal', 'purgeHidden')
  await w.run(s, 'window.__gate().then(gate => { window.__old = gate; return 1 })') // trang đã cầm câu trả lời cũ
  await hide(w, { people: ['100003'] })
  await hold.reached()
  for (const run of [`ZaloBackup.create(async () => window.__old, ${uidOf(w)})`, `ZaloBackup.inspect(${file}, { uid: ${uidOf(w)} }).then(x => ZaloBackup.restore(x.data, async () => window.__old, ${uidOf(w)}))`]) assert.equal((await w.run(s, `__try(() => ${run})`)).code, 'busy')
  for (const name of ['messages', 'customers', 'chats']) assert.deepEqual((await dump(w))[name], before[name], name)
  await w.restartWorker()
  await w.waitFor(async () => (await w.op('backup.gate')).ok, 'phần nền nạp lại mà chưa dọn xong', 30000)
  assert.ok(!JSON.stringify(await dump(w)).includes('100003'))

  // Tải lại tab ngay sau khi hỏi, rồi Zalo trả danh sách có thêm một chat ẩn.
  await meet(w, '100004', 'Khách Bốn', 'tin của bốn')
  const late = await create(w, s)
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await between(`async () => ZaloBackup.restore((await ZaloBackup.inspect(new File([${JSON.stringify(late)}], 'x.json'), { uid: ${uidOf(w)} })).data, __gate, ${uidOf(w)})`, async () => {
    w.zalo.hiddenPeople = ['100003', '100004']
    await w.call('Page.reload', {}, w.zaloTab)
    await w.waitFor(async () => (await w.op('backup.gate')).error === 'hidden-unknown', 'chưa biết chat ẩn mà vẫn cho sao lưu')
    release()
  })
  assert.ok(!JSON.stringify(await dump(w)).includes('100004'))
  assert.ok(!(await create(w, s)).includes('100004'))
})

test('khoi phuc khong them luot, dung an toan con nguyen', { timeout: 180000 }, async t => {
  const w = await local(t), s = await backupPage(w), { uid } = w.zalo
  await meet(w, '100001', 'Khách Một')
  const file = JSON.parse(await create(w, s)), call = (nonce, extra) => ({ uid, nonce, kind: 'contact-list', grantedAt: Date.now() - 120000, notAfter: Date.now() - 110000, outcome: 'done', errorCode: null, ...extra })
  // Lượt bỏ dở nằm trong file chỉ còn để tính hạn mức, không làm máy này dừng an toàn.
  const body = await sign(w, s, { ...file.data, calls: [call('do-dang', { kind: 'group-history', outcome: null })] })
  for (let i = 0; i < 5; i++) await putRow(w, 'calls', call(`cu-${i}`))
  assert.ok((await restore(w, s, body)).value)
  assert.equal((await w.rows('calls')).find(row => row.nonce === 'do-dang').outcome, 'unknown')
  assert.equal(await refusal(w, 'contact-list'), 'het-han-ngay')
  const [guard] = await w.rows('guard')
  assert.equal(guard.haltReason, null)
  await putRow(w, 'guard', { ...guard, haltReason: 'khong-ro-ket-qua', haltSeq: guard.haltSeq + 1 })
  assert.ok((await restore(w, s, body)).value)
  assert.equal(await refusal(w, 'group-history'), 'dung-an-toan')
  assert.equal((await api(w, 'POST', 'active-calls/halt/clear', { haltSeq: guard.haltSeq + 1 })).status, 200)
  assert.equal(await refusal(w, 'contact-list'), 'het-han-ngay')
})
