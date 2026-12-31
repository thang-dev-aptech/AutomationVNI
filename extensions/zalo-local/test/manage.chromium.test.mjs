// Khách, tin mẫu, nhập và xuất: bảng bên và trang quản lý của bản độc lập trong Chromium thật.
import test from 'node:test'
import assert from 'node:assert/strict'
import { catchFiles, choose, delay, files, hide, hold, lacks, local, meet, need, openChat, page, press, shows, text, tile, zaloTabId } from './local-world.mjs'

test('gan the viet ghi chu tu bang ben', { timeout: 180000 }, async t => {
  const w = await local(t)
  const { id } = await meet(w, '100001', 'Khách Một')
  const tag = await need(w, 'tags.save', { name: 'Học viên', color: '#2867AC' })
  let panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await openChat(w, '100001')
  await tile(w, panel, 'customer')
  await shows(w, panel, 'Khách Một')
  await press(w, panel, '+')
  await w.waitFor(async () => await w.run(panel, `!!document.querySelector('option[value="${tag.id}"]')`), 'chưa có danh sách thẻ')
  await w.run(panel, `(() => { const s = document.querySelector('select'); s.value = '${tag.id}'; s.dispatchEvent(new Event('change')) })(); 1`)
  await shows(w, panel, 'Gắn thẻ "Học viên"')
  await w.run(panel, "document.querySelector('textarea').value = 'Hẹn gọi lại'; 1")
  await press(w, panel, 'Lưu')
  await shows(w, panel, 'Hẹn gọi lại')
  await w.restartBrowser()
  assert.equal((await w.state()).connected, true)
  await w.waitFor(async () => (await w.state()).known, 'chưa biết chat ẩn sau khi mở lại')
  panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await openChat(w, '100001')
  await tile(w, panel, 'customer')
  for (const what of ['Khách Một', 'Học viên', 'Hẹn gọi lại']) await shows(w, panel, what)
  const saved = await need(w, 'customers.get', { id })
  assert.deepEqual([saved.tags.map(x => x.name), saved.notes.map(x => x.body)], [['Học viên'], ['Hẹn gọi lại']])
})

test('khong con chu CRM', { timeout: 180000 }, async t => {
  const w = await local(t)
  await meet(w, '100001', 'Khách Một')
  const seen = async (session, where) => {
    await delay(700)
    const found = await w.run(session, `[document.title, document.body.innerText, ...[...document.querySelectorAll('*')].flatMap(e => ['placeholder', 'title', 'aria-label'].map(name => e.getAttribute(name) || ''))].filter(x => x.includes('CRM')).join(' | ').slice(0, 300)`)
    assert.equal(found, '', where)
  }
  await seen(w.popup, 'start.html')
  const panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await openChat(w, '100001')
  await w.waitFor(async () => await w.run(panel, `!!document.querySelector('[data-tile="customer"]:not(.off)')`), 'ô khách còn khoá')
  await seen(panel, 'màn chính')
  for (const id of ['customer', 'tags', 'notes', 'history', 'members', 'replies', 'chat', 'old', 'names', 'hidden']) {
    await tile(w, panel, id); await seen(panel, id)
    await w.run(panel, "[...document.querySelectorAll('button')].find(b => b.classList.contains('head')).click(); 1")
  }
  const manage = await page(w, 'manage.html')
  for (const path of ['customers', 'customers/new', `customers/${(await w.rows('customers'))[0].id}`, 'reminders', 'replies', 'export', 'excel', 'backup', 'settings']) { await w.run(manage, `location.hash = '#${path}'; 1`); await seen(manage, path); assert.ok((await w.run(manage, "document.querySelector('#view').innerText")).length > 5, path) }
})

test('chua biet chat an thi khong tra khach, id la va ma trung bi tu choi', { timeout: 180000 }, async t => {
  const w = await local(t)
  const mine = await meet(w, '100001', 'Khách Một')
  const both = await Promise.all([1, 2].map(n => w.op('replies.save', { title: `Mẫu ${n}`, content: 'Chào {ten_khach}', fallback: '', shortcut: 'HP' })))
  assert.deepEqual(both.map(r => r.ok ? 'ok' : r.error).sort(), ['duplicate-shortcut', 'ok'])
  // Đổi sang tài khoản khác: mã khách của tài khoản trước không dùng được.
  w.zalo.uid = 'tai-khoan-b'; w.zalo.name = 'Tài khoản B'
  await w.run(w.zaloTab, "window.pushProfile('tai-khoan-b', 'Tài khoản B'); 1")
  await w.waitFor(async () => (await w.state()).account === 'tai-khoan-b', 'chưa nhận tài khoản B')
  await w.call('Page.reload', {}, w.zaloTab); await w.call('Page.reload', {}, w.popup); await delay(1500)
  await w.begin()
  await w.waitFor(async () => (await w.state()).known, 'chưa biết chat ẩn của B')
  for (const [op, extra] of [['customers.get', { id: mine.id }], ['customers.save', { id: mine.id, displayName: 'Đổi tên' }], ['notes.add', { customerId: mine.id, body: 'x' }]]) assert.equal((await w.op(op, extra)).error, 'not-found', op)
  assert.equal((await need(w, 'customers.list')).total, 0)
  // Mở lại Chrome mà Zalo chưa trả danh sách ẩn: không có khách nào ra màn hình.
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await w.restartBrowser()
  assert.equal((await w.op('customers.list')).error, 'hidden-unknown')
  const manage = await page(w, 'manage.html')
  await shows(w, manage, 'Đang chờ danh sách chat ẩn')
  release()
  await shows(w, manage, 'Chưa có khách')
})

test('thanh vien nhom xem duoc, khong moi duoc', { timeout: 180000 }, async t => {
  const w = await local(t, { setup: w => { w.zalo.groupInfo['700001'] = { totalMember: 2, creatorId: '88800011', adminIds: [], hasMoreMember: 0, setting: { lockViewMember: 0 }, memVerList: ['88800011_0', '88800022_1'], currentMems: [{ id: '88800022', dName: 'Người Im Lặng' }] } } })
  const panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await openChat(w, '700001')
  await tile(w, panel, 'members')
  await shows(w, panel, 'Người Im Lặng')
  await shows(w, panel, 'Mời kết bạn sẽ có ở bản sau')
})

test('nhap Excel xem truoc roi ghi', { timeout: 180000 }, async t => {
  const w = await local(t), manage = await page(w, 'manage.html#excel')
  await catchFiles(w, manage)
  const sheet = 'Họ tên,SĐT,Thẻ,Ghi chú,Ngày sinh\r\nAn,0912345678,Học viên; Hà Nội,Gọi buổi tối,05/03/1990\r\nBình,123,,,\r\n<b>Chi</b>,0987654321,,,31/02\r\n<img src=x onerror=alert(1)>,0987654322,,,29/02\r\n'
  const bring = async () => { await choose(w, manage, sheet, 'khach.csv'); await shows(w, manage, 'Xem trước'); await press(w, manage, 'Xem trước') }
  await bring()
  await shows(w, manage, 'Sẽ thêm 2 khách, bổ sung 0 khách, bỏ 2 dòng.')
  const preview = await text(w, manage)
  assert.ok(preview.includes('Dòng 3: số điện thoại sai') && preview.includes('Dòng 4: ngày sinh sai'), preview)
  assert.equal((await w.rows('customers')).length, 0)
  await press(w, manage, 'Ghi 2 khách')
  await shows(w, manage, 'Đã thêm 2 khách')
  await bring()
  await shows(w, manage, 'Sẽ thêm 0 khách, bổ sung 2 khách')
  await press(w, manage, 'Ghi 2 khách')
  await shows(w, manage, 'bổ sung 2 khách.')
  assert.equal((await w.rows('customers')).length, 2)
  assert.equal((await w.rows('notes')).length, 1)
  // Ghi chú dài hơn một ô 4.000 chữ: giữ đủ, đúng thứ tự, nhập lại không thêm trùng.
  const long = 'a'.repeat(4000) + 'b'.repeat(4000) + 'c'.repeat(1000), one = [{ line: 2, name: 'Dài', phone: '0911222333', tags: '', note: long, birthday: '' }]
  for (let i = 0; i < 2; i++) await need(w, 'customers.import', { rows: one, commit: true })
  const longId = (await w.rows('customers')).find(row => row.phoneE164 === '+84911222333').id
  assert.deepEqual((await w.rows('notes')).filter(row => row.customerId === longId).sort((a, b) => a.createdAt - b.createdAt).map(row => row.body[0] + row.body.length), ['a4000', 'b4000', 'c1000'])
  // Tên có thẻ HTML hiện nguyên chữ, trong file ra thì công thức không chạy.
  await w.run(manage, "location.hash = '#customers'; 1")
  await shows(w, manage, '<img src=x onerror=alert(1)>')
  assert.equal(await w.run(manage, "document.querySelectorAll('#view img').length"), 0)
  await w.run(manage, "location.hash = '#excel'; 1"); await shows(w, manage, 'Tải danh sách khách')
  await press(w, manage, 'Tải danh sách khách')
  const [csv] = await files(w, manage)
  assert.ok(csv.includes(`An,'+84912345678,"Học viên; Hà Nội",Gọi buổi tối,05/03/1990`), csv)
})

test('xuat hoi thoai dung chat dung ngay', { timeout: 180000 }, async t => {
  const w = await local(t)
  await meet(w, '100001', 'Khách Một')
  const at = (time, content) => ({ msgId: `x-${time}`, uidFrom: 'member-1', idTo: '700001', dName: 'Thành viên', ts: String(Date.parse(time)), msgType: 'webchat', content })
  await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([at('2026-12-09T23:59:59+07:00', 'hôm trước'), at('2026-12-10T00:00:00+07:00', 'đầu ngày'), at('2026-12-10T23:59:59+07:00', 'cuối ngày'), at('2026-12-11T00:00:00+07:00', 'hôm sau')])}); 1`)
  await w.waitFor(async () => (await w.rows('messages')).filter(row => row.chatKey === 'group:700001').length >= 5, 'chưa đủ tin')
  const day = { fromDay: '2026-12-10', toDay: '2026-12-10' }
  assert.deepEqual((await need(w, 'messages.export', { chatKey: 'group:700001', ...day })).rows.map(row => row.text), ['đầu ngày', 'cuối ngày'])
  const manage = await page(w, 'manage.html#export')
  await catchFiles(w, manage); await shows(w, manage, 'Tải file về')
  const pick = () => w.run(manage, `(() => { document.querySelector('select').value = 'group:700001'; const [a, b] = document.querySelectorAll('input[type=date]'); a.value = '2026-12-01'; b.value = '2026-12-31' })(); 1`)
  await pick(); await press(w, manage, 'Tải file về')
  const [csv] = await files(w, manage)
  assert.ok(csv.includes('hôm trước') && csv.includes('hôm sau') && !csv.includes('xin chào'), csv)
  // Ẩn chat sau lượt đọc đầu: file đang dựng bị bỏ, lượt gom lại không còn chat đó.
  await pick(); await hold(w, manage, "m => m.op === 'messages.export'")
  await press(w, manage, 'Tải file về')
  await w.waitFor(async () => await w.run(manage, 'window.__held') === 1, 'chưa giữ được lượt xuất')
  await hide(w, { groups: ['700001'] })
  await w.waitFor(async () => !(await w.rows('messages')).some(row => row.chatKey === 'group:700001'), 'chưa dọn chat vừa ẩn')
  await w.run(manage, 'window.__release(); 1')
  await shows(w, manage, 'Mục này không còn nữa')
  assert.equal((await files(w, manage)).length, 1)
  assert.equal((await w.op('messages.export', { chatKey: 'group:700001', ...day })).error, 'not-found')
  assert.ok(!(await need(w, 'chats.list')).some(chat => chat.key === 'group:700001'))
})

test('an chat khi ho so dang mo', { timeout: 180000 }, async t => {
  const w = await local(t)
  const { id } = await meet(w, '100001', 'Khách Một')
  const panel = await page(w, `panel.html?tab=${await zaloTabId(w)}`)
  await openChat(w, '100001'); await tile(w, panel, 'customer'); await shows(w, panel, 'Khách Một')
  const manage = await page(w, `manage.html#customers/${id}`)
  await shows(w, manage, 'Khách Một')
  await hold(w, manage, "m => m.op === 'customers.get'")
  await w.run(manage, "location.hash = '#customers'; 1"); await shows(w, manage, 'Thêm khách')
  await w.run(manage, `location.hash = '#customers/${id}'; 1`)
  await w.waitFor(async () => await w.run(manage, 'window.__held') === 1, 'chưa giữ được hồ sơ')
  await hide(w, { people: ['100001'] })
  await lacks(w, panel, 'Khách Một', 'bảng bên còn tên khách vừa ẩn')
  await w.waitFor(async () => !(await w.rows('customers')).length, 'kho còn khách vừa ẩn')
  await w.run(manage, 'window.__release(); 1'); await delay(1000)
  assert.ok(!(await text(w, manage)).includes('Khách Một'))
  await shows(w, manage, 'Mục này không còn nữa')
  assert.ok(!(await w.allSession()).includes('Khách Một') && !(await w.allStorage()).includes('Khách Một'))
  // Tải lại tab mà Zalo chưa trả danh sách ẩn: màn hình phải trống lại.
  await meet(w, '100002', 'Khách Hai')
  await w.run(manage, "location.hash = '#customers'; 1"); await shows(w, manage, 'Khách Hai')
  let release; w.zalo.holdHidden = new Promise(done => { release = done })
  await w.call('Page.reload', {}, w.zaloTab)
  await lacks(w, manage, 'Khách Hai', 'trang quản lý còn khách khi chưa biết chat ẩn')
  release()
  await shows(w, manage, 'Khách Hai')
})
