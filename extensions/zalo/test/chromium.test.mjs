import test from 'node:test'
import assert from 'node:assert/strict'
import http from 'node:http'
import { spawn } from 'node:child_process'
import { createCipheriv, createDecipheriv, createHash, randomBytes, webcrypto } from 'node:crypto'
import { cpSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import zlib from 'node:zlib'

test('Chromium giả: lấy mọi chat trừ chat ẩn, hàng đợi bền, 510/self/recall, 401 và sai UID', { timeout: 300000 }, async t => {
  const key = randomBytes(32)
  const secretMarker = 'SESSION-KEY-MUST-STAY-IN-PAGE'
  const pinMarker = 'PIN-MUST-STAY-IN-PAGE'
  const privateIds = ['peer-hidden', 'friend-1']
  let crmDown = false
  const messageRequests = []
  const apiBodies = []
  const zaloRequests = []
  const sockets = new Set()
  let socketMessagesFromPage = 0
  const clientFrames = [] // khung nhị phân trang gửi lên máy chủ Zalo giả: { cmd, body, at }
  let answerMode = 'ok' // 'ok' | 'silent' | 'error' (Zalo trả error_code -69)
  let nextStatus = 200
  let failId = ''
  let refuseOnce = ''
  let accepted = []
  let portCount = 0
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const packet = (cmd, body, subCmd = 0) => Buffer.concat([Buffer.from([1, cmd & 255, (cmd >> 8) & 255, subCmd]), Buffer.from(JSON.stringify(body))])
  const wsFrame = bytes => {
    if (bytes.length < 126) return Buffer.concat([Buffer.from([0x82, bytes.length]), bytes])
    if (bytes.length < 65536) return Buffer.concat([Buffer.from([0x82, 126, bytes.length >> 8, bytes.length & 255]), bytes])
    throw new Error('fixture frame too large')
  }
  const seal = async object => {
    const iv = randomBytes(16), aad = randomBytes(16)
    const cryptoKey = await webcrypto.subtle.importKey('raw', key, 'AES-GCM', false, ['encrypt'])
    const ciphertext = await webcrypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: aad, tagLength: 128 }, cryptoKey, zlib.deflateSync(JSON.stringify(object)))
    return { encrypt: 2, data: encodeURIComponent(Buffer.concat([iv, aad, Buffer.from(ciphertext)]).toString('base64')) }
  }
  const sendSocket = async (cmd, value) => {
    const body = cmd === 1 ? value : await seal(value)
    for (const socket of sockets) if (!socket.destroyed) socket.write(wsFrame(packet(cmd, body)))
  }
  const apiResponse = (res, status, data, errorCode = null) => {
    res.writeHead(status, { 'content-type': 'application/json', 'access-control-allow-origin': '*', 'access-control-allow-headers': 'authorization,content-type', 'access-control-allow-methods': 'GET,POST,PUT,OPTIONS' })
    res.end(JSON.stringify({ success: status >= 200 && status < 300, data, message: '', errorCode }))
  }
  const crm = http.createServer((req, res) => {
    if (crmDown) return req.socket.destroy()
    if (req.method === 'OPTIONS') { res.writeHead(204, { 'access-control-allow-origin': '*', 'access-control-allow-headers': 'authorization,content-type', 'access-control-allow-methods': 'GET,POST,PUT,OPTIONS' }); return res.end() }
    let raw = ''; req.on('data', chunk => { raw += chunk }); req.on('end', () => {
      let body = null; try { if (raw) body = JSON.parse(raw) } catch {}
      if (req.url === '/api/zalo-personal/pair' && req.method === 'POST') { apiBodies.push(body); return apiResponse(res, 200, { deviceToken: 'fake-device-token', channelId: 'channel-id' }) }
      if (req.url === '/api/zalo-personal/chats' && req.method === 'GET') return apiResponse(res, 200, [])
      if (req.url === '/api/zalo-personal/chats' && req.method === 'PUT') { apiBodies.push(body); putBodies.push(body); if (holdPut) return holdPut.then(() => apiResponse(res, 200, { count: body?.chats?.length || 0 })); return apiResponse(res, 200, { count: body?.chats?.length || 0 }) }
      if (req.url === '/api/zalo-personal/heartbeat' && req.method === 'POST') { apiBodies.push(body); return apiResponse(res, 200, { active: true }) }
      if (req.url === '/api/zalo-personal/messages' && req.method === 'POST') {
        apiBodies.push(body); messageRequests.push(body)
        if (failId && body?.messages?.some(m => m.messageId === failId)) return apiResponse(res, 500, null, 'TEST_500')
        if (nextStatus !== 200) { const status = nextStatus; nextStatus = 200; return apiResponse(res, status, null, `TEST_${status}`) }
        const refuse = id => { if (id !== refuseOnce) return false; refuseOnce = ''; return true }
        const results = (body?.messages || []).map(m => ({ messageId: m.messageId, status: refuse(m.messageId) ? 'not-selected' : 'accepted' }))
        for (const message of body?.messages || []) if (results.find(r => r.messageId === message.messageId).status === 'accepted') accepted.push(message)
        return apiResponse(res, 200, results)
      }
      return apiResponse(res, 404, null, 'NOT_FOUND')
    })
  })
  const page = `<!doctype html><meta charset="utf-8"><title>Zalo giả</title><pre id="result"></pre><script>
    window.wsCount=0; window.workerCount=0; window.postCount=0;
    const ws = new WebSocket('ws://127.0.0.1:${0}/fixture'); window.ws=ws; ws.binaryType='arraybuffer'; ws.onmessage=()=>{window.wsCount++};
    for (const path of ['/login', '/friends', '/me', '/groups', '/hidden']) fetch(path).then(r=>r.text()).then(t=>JSON.parse(t));
    const w=new Worker('/fixture-worker.js'); w.onmessage=()=>window.workerCount++;
    window.pushProfile=(uid,name)=>{JSON.parse(JSON.stringify({error_code:0,data:{uid,zpw_enk:'${secretMarker}'}}));JSON.parse(JSON.stringify({data:{profile:{userId:uid,displayName:name}}}))};
    window.pushParsedMessage=(message)=>JSON.parse(JSON.stringify({msgs:[message]}));
    window.pushMsgs=(cmd,msgs)=>fetch('/fixture-push',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({cmd,msgs})});
    window.safeState=()=>({wsCount,workerCount,wsInstance:ws instanceof WebSocket,workerInstance:w instanceof Worker,postCount});
  </script>`
  let hiddenIds = ['peer-hidden']
  let holdPut = null
  const putBodies = []
  let loginUid = 'my-work-uid'
  let holdHidden = null // đặt một promise để giả Zalo trả danh sách chat ẩn chậm
  const zalo = http.createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); return res.end(page.replace('127.0.0.1:0', `127.0.0.1:${zalo.address()?.port || 0}`)) }
    const fixtures = {
      '/login': { error_code: 0, data: { error_code: 0, data: { uid: loginUid, zpw_enk: secretMarker, zpw_ws: ['wss://x'] } } },
      // Danh bạ cũng có uid và hồ sơ của người khác: không được nhận nhầm là tài khoản đang mở.
      '/friends': { data: { uid: 'friend-1', profiles: { 'friend-1': { userId: 'friend-1', displayName: 'Bạn bè' } } } },
      '/me': { error_code: 0, data: { profile: { userId: 'my-work-uid', displayName: 'Tài khoản công việc', phoneNumber: secretMarker } } },
      '/groups': { data: { gridInfoMap: { 'group-unselected': { name: 'Nhóm chưa chọn', totalMember: 4 }, 'group-selected': { name: 'Nhóm được chọn', totalMember: 5 } } } },
      '/hidden': { error_code: 0, data: { pin: pinMarker, threads: hiddenIds.map(thread_id => ({ is_group: 0, thread_id })) } },
    }
    if (req.url === '/hidden') await holdHidden
    if (fixtures[req.url]) { zaloRequests.push(req.url); res.writeHead(200, { 'content-type': 'application/json' }); return res.end(JSON.stringify(fixtures[req.url])) }
    if (req.url === '/fixture-worker.js') { res.writeHead(200, { 'content-type': 'text/javascript' }); return res.end(`setTimeout(()=>postMessage({data:{msgs:[{msgId:'worker-message',uidFrom:'peer-selected',idTo:'my-work-uid',dName:'Khách chọn',ts:'1765424000000',msgType:'webchat',content:'từ worker'}]}}),1000)`) }
    if (req.url === '/fixture-push' && req.method === 'POST') {
      let raw = ''; req.on('data', c => raw += c); req.on('end', async () => { const x = JSON.parse(raw); for (const m of x.msgs) await sendSocket(x.cmd, { data: { [x.field || 'msgs']: [m] } }); res.writeHead(204); res.end() }); return
    }
    zaloRequests.push(req.url); res.writeHead(404); res.end()
  })
  zalo.on('upgrade', async (req, socket) => {
    socket.on('error', () => {}); socket.on('data', async data => {
      if ((data[0] & 0x0f) >= 8) return
      socketMessagesFromPage++
      // Giải mask khung nhị phân của trình duyệt (chỉ gói nhỏ, độ dài < 126).
      if ((data[0] & 0x0f) !== 2 || !(data[1] & 0x80) || (data[1] & 0x7f) >= 126) return
      const size = data[1] & 0x7f; const mask = data.subarray(2, 6)
      const payload = Buffer.from(data.subarray(6, 6 + size).map((byte, i) => byte ^ mask[i % 4]))
      const cmd = payload[1] | payload[2] << 8
      const frame = { cmd, body: JSON.parse(payload.subarray(4).toString()), at: Date.now() }
      clientFrames.push(frame)
      if (answerMode === 'silent' || ![510, 511].includes(cmd) || socket.destroyed) return
      const reply = answerMode === 'error' ? { error_code: -69, data: null } : cmd === 510
        ? { data: { msgs: [{ msgId: 'old-probe-510', uidFrom: 'peer-b', idTo: 'my-work-uid', dName: 'Khách B', ts: '1765424000200', msgType: 'webchat', content: 'text-old-probe-510' }] } }
        : { data: { groupMsgs: [{ msgId: 'old-probe-511', uidFrom: 'member-1', idTo: 'group-b', dName: 'Thành viên', ts: '1765424000201', msgType: 'webchat', content: 'group-old-probe-511' }],
          msgs: [{ msgId: 'old-probe-hidden', uidFrom: 'peer-hidden', idTo: 'my-work-uid', dName: 'Chat ẩn', ts: '1765424000202', msgType: 'webchat', content: 'text-old-probe-hidden' }] } }
      socket.write(wsFrame(packet(cmd, await seal(reply))))
    }); sockets.add(socket); socket.on('close', () => sockets.delete(socket))
    const accept = createHash('sha1').update(req.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64')
    socket.write(`HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`)
    socket.write(wsFrame(packet(1, { key: key.toString('base64') }, 1)))
    socket.write(wsFrame(packet(501, await seal({ data: { msgs: [
      { msgId: 'before-selection', uidFrom: 'peer-selected', idTo: 'my-work-uid', dName: 'Khách chọn', ts: '1765424000000', msgType: 'webchat', content: 'chưa chọn' },
      { msgId: 'unselected-before', uidFrom: 'peer-unselected', idTo: 'my-work-uid', dName: 'Khách không chọn', ts: '1765424000001', msgType: 'webchat', content: 'không chuyển' },
      { msgId: 'hidden-before', uidFrom: 'peer-hidden', idTo: 'my-work-uid', dName: 'Chat ẩn', ts: '1765424000002', msgType: 'webchat', content: 'ẩn' },
    ] } }))))
  })
  const listen = async server => new Promise(resolve => server.listen(0, '127.0.0.1', () => { portCount++; resolve(server.address().port) }))
  let crmPort, zaloPort, root, extension, profile, manifestPath, manifest, binary
  try {
    crmPort = await listen(crm); zaloPort = await listen(zalo)
    root = mkdtempSync(join(tmpdir(), 'zalo-extension-e2e-')); extension = join(root, 'extension'); profile = join(root, 'profile')
    cpSync(fileURLToPath(new URL('..', import.meta.url)), extension, { recursive: true, filter: file => !file.includes('/test') })
    manifestPath = join(extension, 'manifest.json')
    manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
    const fakeZalo = `http://127.0.0.1:${zaloPort}/*`
    // The headless test grants this loopback-only test origin up front so Chrome's
    // permission prompt cannot block; production still requests the exact origin in the popup.
    manifest.host_permissions = [fakeZalo, 'http://127.0.0.1/*']
    manifest.optional_host_permissions = [`http://127.0.0.1/*`]
    manifest.content_scripts.forEach(script => { script.matches = [fakeZalo] })
    writeFileSync(manifestPath, JSON.stringify(manifest))
    binary = existsSync('/usr/lib/chromium/chromium') ? '/usr/lib/chromium/chromium' : (existsSync('/usr/bin/chromium') ? '/usr/bin/chromium' : 'chromium')
  } catch (error) {
    process.stderr.write(`${error?.stack || error}\n`)
    crm.closeAllConnections?.(); zalo.closeAllConnections?.()
    crm.close(); zalo.close()
    for (const socket of sockets) socket.destroy()
    if (root) rmSync(root, { recursive: true, force: true, maxRetries: 5 })
    throw error
  }
  let browser; let cdp; let call; let run; let zaloSession; let popupSession; let extId
  const launch = async () => {
    browser = spawn(binary, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--disable-dev-shm-usage', '--remote-debugging-port=0', `--user-data-dir=${profile}`, `--disable-extensions-except=${extension}`, `--load-extension=${extension}`, '--disable-features=DisableLoadExtensionCommandLineSwitch', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
    const debugUrl = await new Promise((resolve, reject) => {
      let stderr = ''; const timer = setTimeout(() => reject(new Error(`Chromium CDP timeout: ${stderr.slice(-300)}`)), 18000)
      browser.stderr.on('data', data => { stderr += data; const match = stderr.match(/DevTools listening on (ws:\/\/\S+)/); if (match) { clearTimeout(timer); resolve(match[1]) } })
      browser.once('error', reject)
    })
    cdp = new WebSocket(debugUrl); await new Promise((resolve, reject) => { cdp.onopen = resolve; cdp.onerror = reject })
    let nextId = 0; const pending = new Map()
    cdp.onmessage = event => { const data = JSON.parse(event.data); if (pending.has(data.id)) { pending.get(data.id)(data); pending.delete(data.id) } }
    call = (method, params = {}, sessionId) => new Promise(resolve => { const id = ++nextId; pending.set(id, resolve); cdp.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) })) })
    const target = async url => { const created = await call('Target.createTarget', { url }); const attached = await call('Target.attachToTarget', { targetId: created.result.targetId, flatten: true }); return attached.result.sessionId }
    run = async (session, expression, userGesture = false) => {
      const result = await call('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture }, session)
      if (result.error) throw new Error(result.error.message)
      return result.result?.result?.value
    }
    extId = [...createHash('sha256').update(extension).digest('hex').slice(0, 32)].map(c => String.fromCharCode(97 + parseInt(c, 16))).join('')
    zaloSession = await target(`http://127.0.0.1:${zaloPort}/`)
    await delay(1500)
    return target(`chrome-extension://${extId}/popup.html`)
  }
  const waitFor = async (fn, message, timeout = 12000) => {
    const until = Date.now() + timeout
    while (Date.now() < until) { if (await fn()) return; await delay(200) }
    const notice = popupSession ? await run(popupSession, "document.querySelector('#notice')?.textContent").catch(() => '') : ''
    assert.fail(`${message}${notice ? `; popup=${notice}` : ''}`)
  }
  const openZaloTab = async () => (await call('Target.createTarget', { url: `http://127.0.0.1:${zaloPort}/` })).result.targetId
  const openPopup = async () => {
    popupSession = await target(`chrome-extension://${extId}/popup.html`)
    await delay(300)
  }
  const getPopupState = () => run(popupSession, "chrome.runtime.sendMessage({type:'get-state'}).then(x=>JSON.stringify({...x, selectedChats: x.chats.filter(c=>c.selected)}))")
  const row = name => `[...document.querySelectorAll('#chat-list li')].find(x=>x.textContent.includes(${JSON.stringify(name)}))`
    const sleepWorker = async () => { await call('ServiceWorker.enable', {}, popupSession); await call('ServiceWorker.stopAllWorkers', {}, popupSession); await delay(300) }
  const clickUi = (selector) => run(popupSession, `document.querySelector(${JSON.stringify(selector)}).click()`, true)
  const closeBrowser = async () => {
    try { cdp?.close() } catch {}
    try { browser?.kill('SIGKILL') } catch {}
    await delay(500)
  }
  try {
    popupSession = await launch()
    await waitFor(async () => (await run(popupSession, "document.querySelector('#account-name').textContent"))?.includes('Tài khoản công việc'), 'không nhận dạng được UID/tên từ hồ sơ giả')
    assert.equal((await getPopupState()).includes(secretMarker), false)
    await run(popupSession, `document.querySelector('#crm-address').value='http://127.0.0.1:${crmPort}'; document.querySelector('#pair-code').value='FAKE-PAIR-CODE'`)
    await clickUi('#pair-button')
    await waitFor(async () => (await run(popupSession, "document.querySelector('#status').textContent")) === 'Đã nối', 'ghép nối CRM giả không thành công')
    assert.equal(apiBodies[0].zaloUserId, 'my-work-uid')
    assert.equal(apiBodies[0].displayName, 'Tài khoản công việc')
    assert.deepEqual(JSON.parse(await getPopupState()).selectedChats, [], 'tin tới trước khi ghép nối không vào danh sách')
    assert.equal(messageRequests.length, 0, 'tin tới trước khi ghép nối không được gửi')

    const emit = async (cmd, messages, field = 'msgs') => {
      const response = await fetch(`http://127.0.0.1:${zaloPort}/fixture-push`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ cmd, msgs: messages, field }) })
      assert.ok(response.ok)
    }
    const names = { 'peer-selected': 'Khách chọn', 'peer-unselected': 'Khách không chọn', 'peer-hidden': 'Chat ẩn' }
    const msg = (id, threadId, extra = {}) => ({ msgId: id, uidFrom: threadId, idTo: 'my-work-uid', dName: names[threadId] || `Khách ${threadId}`, ts: '1765424000100', msgType: 'webchat', content: `text-${id}`, ...extra })
    const groupMsg = (id, groupId, extra = {}) => ({ msgId: id, uidFrom: 'member-1', idTo: groupId, dName: 'Thành viên', ts: '1765424000100', msgType: 'webchat', content: `group-${id}`, ...extra })
    const got = id => accepted.filter(m => m.messageId === id).length
    const sent = id => messageRequests.some(r => r.messages?.some(m => m.messageId === id))
    const listed = async threadId => JSON.parse(await getPopupState()).selectedChats.some(c => c.threadId === threadId)

    // CRM mất mạng khi chat đầu tiên có tin: chat tự vào danh sách ngay ở máy này và được báo cho CRM trước tin đầu tiên.
    crmDown = true
    await emit(501, [msg('while-down', 'peer-selected')])
    await waitFor(async () => { const x = JSON.parse(await getPopupState()); return x.status === 'offline' && x.queueCount === 1 && x.selectionPending }, 'mất mạng thì phải giữ tin và danh sách chat')
    await waitFor(() => run(popupSession, `!!${row('Khách chọn')}`), 'chat vừa có tin phải hiện trong danh sách')
    crmDown = false
    await waitFor(() => got('while-down') === 1, 'có mạng lại mà tin không được gửi', 40000)
    const order = apiBodies.findIndex(b => b.chats?.some(c => c.threadId === 'peer-selected' && c.name === 'Khách chọn'))
    assert.ok(order >= 0 && order < apiBodies.findIndex(b => b.messages?.some(m => m.messageId === 'while-down')), 'phải báo danh sách chat trước khi gửi tin')

    // Tin nhóm: tên nhóm lấy từ danh sách nhóm của Zalo.
    await emit(521, [groupMsg('selected-group-message', 'group-selected')], 'groupMsgs')
    await waitFor(() => accepted.some(m => m.messageId === 'selected-group-message' && m.threadId === 'group-selected' && m.isGroup && m.senderId === 'member-1'), 'không nhận tin nhóm 521')
    assert.ok(putBodies.at(-1).chats.some(c => c.threadId === 'group-selected' && c.isGroup && c.name === 'Nhóm được chọn'), 'tên nhóm phải lấy từ danh sách nhóm')

    const doubleSeen = msg('socket-and-page', 'peer-selected')
    await run(zaloSession, `window.pushParsedMessage(${JSON.stringify(doubleSeen)})`)
    await emit(501, [doubleSeen])
    await waitFor(() => got('socket-and-page') === 1, 'tin không về')
    await delay(700)
    assert.equal(messageRequests.filter(r => r.messages?.some(m => m.messageId === 'socket-and-page')).length, 1, 'một tin thấy hai lần chỉ gửi một lần')

    // Lưu danh sách chat lần trước còn chờ CRM thì lần sau phải đợi, để CRM không nhận hai danh sách sai thứ tự.
    let releasePut
    holdPut = new Promise(resolve => { releasePut = resolve })
    const putsBefore = putBodies.length
    await emit(501, [msg('first-of-a', 'peer-a')])
    await waitFor(() => putBodies.length === putsBefore + 1, 'không lưu danh sách chat')
    await emit(501, [msg('first-of-b', 'peer-b')])
    await delay(800)
    assert.equal(putBodies.length, putsBefore + 1, 'đã gửi danh sách mới khi danh sách cũ còn chờ')
    holdPut = null; releasePut()
    await waitFor(() => got('first-of-a') === 1 && got('first-of-b') === 1, 'tin của chat mới không về')
    assert.ok(['peer-a', 'peer-b'].every(id => putBodies.at(-1).chats.some(c => c.threadId === id)), 'danh sách cuối cùng phải có cả hai chat mới')
    assert.ok(apiBodies.findIndex(b => b.chats?.some(c => c.threadId === 'peer-b')) < apiBodies.findIndex(b => b.messages?.some(m => m.messageId === 'first-of-b')), 'tin của chat mới đi trước danh sách có chat đó')

    // CRM trả not-selected (ví dụ máy khác cùng tài khoản vừa ghi đè danh sách): lưu lại danh sách rồi gửi lại, không bỏ tin.
    const putsBeforeRefuse = putBodies.length
    refuseOnce = 'refused-once'
    await emit(501, [msg('refused-once', 'peer-selected')])
    await waitFor(() => got('refused-once') === 1, 'tin bị CRM từ chối một lần thì phải được gửi lại', 40000)
    assert.ok(putBodies.length > putsBeforeRefuse, 'phải lưu lại danh sách chat trước khi gửi lại')

    // Chrome cho phần nền ngủ: tin tới sau đó vẫn phải về, không cần tải lại trang Zalo.
    await sleepWorker()
    await emit(501, [msg('after-worker-sleep', 'peer-selected')])
    await waitFor(() => got('after-worker-sleep') === 1, 'phần nền ngủ dậy thì mất tin')

    // Nhiều gói cùng lúc không được làm mất tin hay số đếm.
    const beforeBurst = messageRequests.length
    const burst = Array.from({ length: 30 }, (_, i) => msg(`burst-${i}`, 'peer-selected', { ts: String(1765424001000 + i) }))
    await Promise.all(burst.map(m => emit(501, [m])))
    await waitFor(() => burst.every(m => got(m.msgId) === 1), 'mất tin khi tới dồn dập')
    assert.ok(messageRequests.length - beforeBurst <= 5, 'tin tới cùng lúc phải được gom lô')

    // Một tin làm CRM lỗi mãi không chặn tin khác; mọi chat đều về, trừ chat ẩn.
    failId = 'retry-after-restart'
    await emit(501, [msg('retry-after-restart', 'peer-selected')])
    await waitFor(() => sent('retry-after-restart'), 'không có POST message')
    await waitFor(async () => { const x = JSON.parse(await getPopupState()); return x.status === 'offline' && x.queueCount === 1 }, 'không giữ hàng đợi khi CRM trả 500')
    await emit(501, [msg('behind-a-broken-one', 'peer-selected'), msg('other-chat', 'peer-unselected'), msg('hidden-after', 'peer-hidden')])
    await emit(521, [groupMsg('other-group', 'group-unselected')], 'groupMsgs')
    await waitFor(() => got('behind-a-broken-one') === 1 && got('other-chat') === 1 && got('other-group') === 1, 'một tin làm CRM lỗi mãi đã chặn các tin sau, hoặc chat khác không về', 60000)
    assert.equal(got('retry-after-restart'), 0)
    assert.equal(sent('hidden-after'), false, 'tin của chat ẩn đã bị gửi')
    assert.equal(await listed('peer-hidden'), false, 'chat ẩn không được vào danh sách')
    assert.equal(await run(popupSession, `!!${row('Chat ẩn')}`), false, 'chat ẩn không được hiện')
    for (const body of apiBodies) for (const secret of [secretMarker, pinMarker, ...privateIds]) assert.equal(JSON.stringify(body).includes(secret), false, `request rò rỉ ${secret}`)
    const stored = await run(popupSession, "chrome.storage.local.get(null).then(x=>JSON.stringify(x))")
    for (const secret of [secretMarker, pinMarker, 'peer-hidden', 'hidden-after']) assert.equal(stored.includes(secret), false, `máy này lưu ${secret}`)
    assert.equal((await getPopupState()).includes('fake-device-token'), false, 'giao diện không nhận mã thiết bị')
    assert.ok(zaloRequests.every(path => ['/login', '/friends', '/me', '/groups', '/hidden', '/favicon.ico'].includes(path)), `extension không tự gọi API Zalo: ${JSON.stringify(zaloRequests)}`)
    const report = await run(popupSession, "chrome.runtime.sendMessage({type:'technical-report'}).then(x=>JSON.stringify(x))")
    for (const value of ['my-work-uid', 'Khách', 'Nhóm được', 'retry-after-restart', 'peer-', '127.0.0.1']) assert.equal(report.includes(value), false, `báo cáo kỹ thuật chứa ${value}`)
    assert.match(report, /"lenh_501":\d+/)
    assert.match(report, /"daThayDangNhap":true/)
    assert.deepEqual(Object.keys(JSON.parse(report).soDem).filter(k => k.startsWith('loi-giai-ma')), [])
    const page1 = JSON.parse(await run(zaloSession, 'JSON.stringify(window.safeState())'))
    assert.ok(page1.wsInstance && page1.workerInstance && page1.wsCount > 0, 'WebSocket/Worker của trang phải hoạt động như cũ')

    // Chat bị ẩn từ điện thoại lúc Chrome đóng: tin của nó về trước danh sách chat ẩn mới thì cũng không được gửi.
    assert.equal(await listed('group-selected'), true)
    await closeBrowser()
    failId = ''
    hiddenIds = ['peer-hidden', 'group-selected']
    let releaseHidden
    holdHidden = new Promise(resolve => { releaseHidden = resolve })
    const requestsBefore = messageRequests.length
    popupSession = await launch()
    await waitFor(async () => JSON.parse(await getPopupState() || '{}').status === 'waiting-hidden', 'chưa có danh sách chat ẩn thì phải chờ')
    const queuedAtLaunch = JSON.parse(await getPopupState()).queueCount
    await emit(521, [groupMsg('hidden-while-closed', 'group-selected', { ts: '1765424002000' })], 'groupMsgs')
    await emit(501, [msg('while-waiting-hidden', 'peer-selected')])
    await delay(1500)
    assert.equal(messageRequests.length, requestsBefore, 'chưa biết chat nào ẩn thì không gửi tin nào')
    assert.equal(JSON.parse(await getPopupState()).queueCount, queuedAtLaunch, 'chưa biết chat nào ẩn thì tin chỉ được giữ trong bộ nhớ, không vào hàng đợi trên đĩa')
    // Danh sách của một tài khoản khác ở tab khác không mở được chặn cho tài khoản đã ghép.
    const [waiting, release] = [holdHidden, releaseHidden]
    holdHidden = null; hiddenIds = ['of-another-account']; loginUid = 'another-account'
    const otherTab = await openZaloTab()
    await delay(2500)
    assert.equal(messageRequests.length, requestsBefore, 'danh sách chat ẩn của tài khoản khác đã mở chặn')
    await call('Target.closeTarget', { targetId: otherTab })
    hiddenIds = ['peer-hidden', 'group-selected']; loginUid = 'my-work-uid'
    release(); await waiting
    await waitFor(() => got('while-waiting-hidden') === 1, 'có danh sách chat ẩn rồi thì tin đang chờ phải được gửi', 40000)
    assert.equal(sent('hidden-while-closed'), false, 'tin của chat vừa ẩn đã bị gửi')
    assert.equal(await listed('group-selected'), false, 'chat vừa ẩn phải tự ra khỏi danh sách')
    assert.equal(putBodies.at(-1).chats.some(c => c.threadId === 'group-selected'), false, 'CRM phải biết chat vừa ẩn không còn trong danh sách')
    assert.equal((await run(popupSession, "chrome.storage.local.get(null).then(x=>JSON.stringify(x))")).includes('group-selected'), false, 'máy này còn lưu mã chat vừa ẩn')
    await waitFor(() => got('retry-after-restart') === 1, 'hàng đợi không phục hồi sau khi mở lại trình duyệt', 100000)
    await waitFor(async () => (JSON.parse(await getPopupState() || '{}').selectedChats || []).some(c => c.threadId === 'peer-selected'), 'danh sách chat phải còn sau khi mở lại')
    await emit(510, [msg('old-510', 'peer-selected')])
    await emit(501, [msg('own-message', 'peer-selected', { uidFrom: '0', idTo: 'peer-selected', dName: 'Tôi' }), msg('recall-event', 'peer-selected', { content: { deleteMsg: 1, globalMsgId: 1234567890123 } })])
    await waitFor(() => got('old-510') === 1 && accepted.some(m => m.messageId === 'own-message' && m.isSelf && m.threadId === 'peer-selected') && accepted.some(m => m.messageId === '1234567890123' && m.type === 'recall'), 'thiếu 510, tin của mình hoặc thu hồi bằng mã gốc')
    // Lượt thử xin tin cũ: chưa bấm thì trang không được gửi gói nào vào Zalo.
    assert.equal(socketMessagesFromPage, 0, 'không gửi gói nào vào Zalo khi chưa bấm thử')
    await run(popupSession, "chrome.runtime.sendMessage({type:'get-state'}).then(()=>1)")
    const swInfo = (await call('Target.getTargets')).result.targetInfos.find(x => x.type === 'service_worker' && x.url.startsWith(`chrome-extension://${extId}/`))
    assert.ok(swInfo, 'không thấy service worker của tiện ích')
    const swSession = (await call('Target.attachToTarget', { targetId: swInfo.targetId, flatten: true })).result.sessionId
    await run(swSession, 'globalThis.__testPaceScale = 0.01') // chỉ test: rút độ ngẫu nhiên và 60 giây chờ trả lời xuống 1%; khoảng cách 30 giây giữa hai lệnh vẫn thật
    const storeGet = async key => JSON.parse(await run(popupSession, `chrome.storage.local.get(${JSON.stringify(key)}).then(x=>JSON.stringify(x[${JSON.stringify(key)}]??null))`))
    const probeStart = () => run(popupSession, "Promise.all([chrome.runtime.sendMessage({type:'history-probe'}),chrome.runtime.sendMessage({type:'history-probe'})]).then(x=>JSON.stringify(x))")
    const probeStartOne = async () => JSON.parse(await run(popupSession, "chrome.runtime.sendMessage({type:'history-probe'}).then(x=>JSON.stringify(x))"))
    // Mỗi lượt sau lượt đầu: mở socket mới trong mọi tab Zalo (hook chặn 30 giây theo từng socket) và xoá nhật ký gọi, để khỏi chờ 30 giây thật.
    const openSockets = async () => {
      for (const info of (await call('Target.getTargets')).result.targetInfos.filter(x => x.type === 'page' && x.url.startsWith(`http://127.0.0.1:${zaloPort}/`))) {
        const session = (await call('Target.attachToTarget', { targetId: info.targetId, flatten: true })).result.sessionId
        await run(session, `window.extraWs = new WebSocket('ws://127.0.0.1:${zaloPort}/fixture2'); window.extraWs.binaryType = 'arraybuffer'; new Promise(r => window.extraWs.addEventListener('open', r))`)
      }
      await delay(800) // khoá phiên của socket mới tới hook
    }
    const freshRun = async mode => {
      await openSockets()
      await run(popupSession, "chrome.storage.local.set({probe:{status:'idle',step:0,results:{},reason:''},callLog:{calls:[]}}).then(()=>1)")
      answerMode = mode; clientFrames.length = 0
    }
    // Lượt 1: trả lời đủ. Hai lệnh cách nhau đủ 30 giây thật.
    const first = JSON.parse(await probeStart())
    assert.deepEqual(first, [{ ok: true }, { ok: false, reason: 'dang-chay' }], 'bấm hai lần liền chỉ được một lượt thử')
    await waitFor(async () => (await storeGet('probe')).status === 'done', 'lượt thử không xong', 100000)
    assert.deepEqual(clientFrames.map(f => f.cmd), [510, 511], 'server phải nhận đúng 510 rồi 511')
    for (const frame of clientFrames) { assert.equal(frame.body.first, true); assert.equal(frame.body.lastId, null); assert.deepEqual(frame.body.preIds, []); assert.match(frame.body.req_id, /^crm_/) }
    assert.ok(clientFrames[1].at - clientFrames[0].at >= 30000, 'hai lệnh phải cách nhau ít nhất 30 giây')
    await waitFor(() => got('old-probe-510') === 1 && got('old-probe-511') === 1, 'tin cũ của lượt thử không về CRM')
    assert.equal(got('old-probe-hidden'), 0, 'tin của chat ẩn trong gói tin cũ vẫn phải bị lọc')
    const probeReport = await run(popupSession, "chrome.runtime.sendMessage({type:'technical-report'}).then(x=>JSON.stringify(x))")
    const parsedReport = JSON.parse(probeReport)
    assert.equal(parsedReport.thuTinCu.status, 'done')
    assert.ok(parsedReport.thuTinCu.results[510].goiTraVe >= 1 && parsedReport.thuTinCu.results[511].goiTraVe >= 1)
    assert.equal(parsedReport.thuTinCu.results[510].gui, 'da-gui')
    assert.equal(parsedReport.thayKhoaPhien, true)
    for (const secret of [key.toString('base64'), secretMarker, pinMarker, 'peer-', 'my-work-uid']) assert.equal(probeReport.includes(secret), false, `báo cáo lượt thử chứa ${secret}`)
    assert.equal((await run(popupSession, "chrome.storage.local.get(null).then(x=>JSON.stringify(x))")).includes(key.toString('base64')), false, 'khoá phiên không được lưu')
    // Zalo báo lỗi cho 510: dừng ngay, không gửi 511.
    await freshRun('error')
    assert.deepEqual(await probeStartOne(), { ok: true })
    await waitFor(async () => (await storeGet('probe')).status === 'paused', 'lượt thử không dừng khi Zalo báo lỗi', 20000)
    assert.equal((await storeGet('probe')).reason, 'loi-zalo--69')
    await delay(1500)
    assert.deepEqual(clientFrames.map(f => f.cmd), [510], 'Zalo báo lỗi thì chỉ được một khung')
    // Không trả lời: dừng hẳn, không gọi bước kế tiếp.
    await freshRun('silent')
    assert.deepEqual(await probeStartOne(), { ok: true })
    await waitFor(async () => (await storeGet('probe')).status === 'paused', 'lượt thử không dừng khi server im lặng', 20000)
    assert.equal((await storeGet('probe')).reason, 'khong-tra-loi')
    await delay(1500)
    assert.deepEqual(clientFrames.map(f => f.cmd), [510], 'khi không có trả lời chỉ được gửi một khung')
    // Trang nối lại WebSocket giữa 510 và 511: lệnh thứ hai bị hook từ chối, không gửi gì.
    await freshRun('ok')
    assert.deepEqual(await probeStartOne(), { ok: true })
    await waitFor(async () => (await storeGet('probeRun'))?.phase === 'wait' && (await storeGet('probe')).step === 1, 'lệnh 510 chưa xong', 20000)
    await openSockets()
    // Rút thời gian chờ 30 giây (chỉ test): đặt hạn là bây giờ, xoá nhật ký, rồi đánh thức lượt thử.
    await run(popupSession, "chrome.storage.local.get('probeRun').then(x=>chrome.storage.local.set({probeRun:{...x.probeRun,dueAt:Date.now()},callLog:{calls:[]}})).then(()=>1)")
    await run(swSession, 'runProbe().then(()=>1)')
    await waitFor(async () => (await storeGet('probe')).status === 'paused', 'nối lại socket mà lượt thử không dừng', 20000)
    assert.equal((await storeGet('probe')).reason, 'khac-socket')
    assert.deepEqual(clientFrames.map(f => f.cmd), [510], 'bị từ chối thì không gửi 511')
    // Tab đã gửi lệnh bị đóng trong lúc chờ trả lời: dừng, không chuyển sang tab khác.
    await freshRun('silent')
    await run(swSession, 'globalThis.__testPaceScale = 1')
    assert.deepEqual(await probeStartOne(), { ok: true })
    await waitFor(async () => (await storeGet('probeRun'))?.phase === 'listen', 'lượt thử chưa gửi lệnh', 20000)
    const probeTab = (await storeGet('probeRun')).tabId
    // Trang đã tải lại (mã tài liệu khác): cầu nối từ chối ngay, không gửi khung nào.
    const staleDoc = JSON.parse(await run(swSession, `chrome.tabs.sendMessage(${probeTab}, { type: 'request-old', cmd: 511, lastId: null, expectDocId: '00000000-0000-4000-8000-000000000000' }).then(x => JSON.stringify({ ok: x.ok, reason: x.reason }))`))
    assert.deepEqual(staleDoc, { ok: false, reason: 'khac-trang' })
    assert.deepEqual(clientFrames.map(f => f.cmd), [510], 'khac-trang thì không gửi khung mới')
    await run(popupSession, `chrome.tabs.remove(${probeTab}).then(()=>1)`)
    await waitFor(async () => (await storeGet('probe')).status === 'paused', 'đóng tab mà lượt thử không dừng', 20000)
    assert.equal((await storeGet('probe')).reason, 'tab-dong')
    assert.deepEqual(clientFrames.map(f => f.cmd), [510])
    await run(swSession, 'globalThis.__testPaceScale = 0.01')
    // Mở lại một tab Zalo cho phần còn lại của bài test.
    zaloSession = (await call('Target.attachToTarget', { targetId: await openZaloTab(), flatten: true })).result.sessionId
    await waitFor(async () => JSON.parse(await getPopupState()).status === 'connected', 'tab Zalo mở lại không nối được', 30000)
    // Chat mới chỉ có tin của mình: tên tạm là mã chat, không lấy tên chủ tài khoản.
    await emit(501, [msg('own-first', 'peer-new', { uidFrom: '0', idTo: 'peer-new', dName: 'Tôi' })])
    await waitFor(() => got('own-first') === 1, 'tin đầu tiên do mình gửi trong chat mới không về')
    assert.ok(putBodies.at(-1).chats.some(c => c.threadId === 'peer-new' && c.name === 'peer-new'), 'tên tạm phải là mã chat')
    assert.equal(await run(popupSession, `!!${row('Tôi')}`), false, 'không lấy tên của chủ tài khoản đặt cho chat')

    await run(zaloSession, "window.pushProfile('different-uid','Tài khoản khác')")
    await waitFor(async () => JSON.parse(await getPopupState()).status === 'wrong-account', 'không nhận ra tài khoản đã đổi')
    await emit(501, [msg('wrong-uid-message', 'peer-selected')]); await delay(700)
    assert.equal(sent('wrong-uid-message'), false, 'sai tài khoản không gửi tin')
    await run(zaloSession, "window.pushProfile('my-work-uid','Tài khoản công việc')")
    await waitFor(async () => JSON.parse(await getPopupState()).status === 'connected', 'đúng tài khoản lại thì phải nối lại')

    nextStatus = 401
    await emit(501, [msg('unauthorized-message', 'peer-selected')])
    await waitFor(async () => { const x = JSON.parse(await getPopupState()); return x.status === 'needs-pair' && x.queueCount === 0 && !x.connected }, '401 không xoá mã và hàng đợi')
    assert.equal((await run(popupSession, "chrome.storage.local.get(null).then(x=>JSON.stringify(x))")).includes('fake-device-token'), false)
    assert.equal(socketMessagesFromPage, 6, 'chỉ có đúng 6 khung xin tin cũ của các lượt thử (2 + 1 + 1 + 1 + 1), không gói nào khác vào Zalo')
    t.diagnostic(`Fake CRM received ${accepted.length} messages; extension POST requests ${messageRequests.length}`)
  } finally {
    await closeBrowser()
    for (const socket of sockets) socket.destroy()
    await new Promise(resolve => { crm.closeAllConnections?.(); crm.close(resolve) })
    await new Promise(resolve => { zalo.closeAllConnections?.(); zalo.close(resolve) })
    rmSync(root, { recursive: true, force: true, maxRetries: 5 })
  }
})

// Phần nền ngủ thì danh sách tab được dựng lại bằng cách hỏi cầu nối. Nếu cầu nối chạy trước hook (thứ tự nạp giữa hai thế giới không được đảm bảo) thì tab vẫn phải được nhận ra.
test('Chromium giả: hook nạp sau cầu nối, phần nền ngủ dậy vẫn thấy tab Zalo', { timeout: 120000 }, async () => {
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const server = http.createServer((_req, res) => { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<!doctype html><title>zalo</title>') })
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve))
  const port = server.address().port
  const root = mkdtempSync(join(tmpdir(), 'zalo-extension-order-'))
  const extension = join(root, 'extension')
  cpSync(fileURLToPath(new URL('..', import.meta.url)), extension, { recursive: true, filter: file => !file.includes('/test') })
  const manifestPath = join(extension, 'manifest.json')
  const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
  const fakeZalo = `http://127.0.0.1:${port}/*`
  manifest.host_permissions = [fakeZalo]
  manifest.optional_host_permissions = []
  manifest.content_scripts.forEach(script => { script.matches = [fakeZalo]; if (script.world === 'MAIN') script.run_at = 'document_end' }) // hook nạp sau cầu nối
  writeFileSync(manifestPath, JSON.stringify(manifest))
  const binary = existsSync('/usr/lib/chromium/chromium') ? '/usr/lib/chromium/chromium' : (existsSync('/usr/bin/chromium') ? '/usr/bin/chromium' : 'chromium')
  const browser = spawn(binary, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--disable-dev-shm-usage', '--remote-debugging-port=0', `--user-data-dir=${join(root, 'profile')}`, `--disable-extensions-except=${extension}`, `--load-extension=${extension}`, '--disable-features=DisableLoadExtensionCommandLineSwitch', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
  let cdp
  try {
    const debugUrl = await new Promise((resolve, reject) => {
      let stderr = ''; const timer = setTimeout(() => reject(new Error(`Chromium CDP timeout: ${stderr.slice(-300)}`)), 18000)
      browser.stderr.on('data', data => { stderr += data; const match = stderr.match(/DevTools listening on (ws:\/\/\S+)/); if (match) { clearTimeout(timer); resolve(match[1]) } })
      browser.once('error', reject)
    })
    cdp = new WebSocket(debugUrl); await new Promise((resolve, reject) => { cdp.onopen = resolve; cdp.onerror = reject })
    let nextId = 0; const pending = new Map()
    cdp.onmessage = event => { const data = JSON.parse(event.data); if (pending.has(data.id)) { pending.get(data.id)(data); pending.delete(data.id) } }
    const call = (method, params = {}, sessionId) => new Promise(resolve => { const id = ++nextId; pending.set(id, resolve); cdp.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) })) })
    const target = async url => { const created = await call('Target.createTarget', { url }); return (await call('Target.attachToTarget', { targetId: created.result.targetId, flatten: true })).result.sessionId }
    const run = async (session, expression) => {
      const result = await call('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }, session)
      if (result.error) throw new Error(result.error.message)
      return result.result?.result?.value
    }
    const extId = [...createHash('sha256').update(extension).digest('hex').slice(0, 32)].map(c => String.fromCharCode(97 + parseInt(c, 16))).join('')
    const zaloSession = await target(`http://127.0.0.1:${port}/`)
    await delay(1500)
    await run(zaloSession, "JSON.parse(JSON.stringify({error_code:0,data:{uid:'u1',zpw_enk:'k'}})); 1") // hook nghe JSON.parse: trang báo tài khoản
    await delay(1000)
    const popupSession = await target(`chrome-extension://${extId}/popup.html`)
    await delay(800)
    const tabCount = async () => JSON.parse(await run(popupSession, "chrome.runtime.sendMessage({type:'technical-report'}).then(JSON.stringify)")).soTabZalo
    assert.ok(await tabCount() >= 1, 'trước khi phần nền ngủ phải thấy tab Zalo')
    const worker = (await call('Target.getTargets')).result.targetInfos.find(x => x.type === 'service_worker' && x.url.startsWith(`chrome-extension://${extId}/`))
    assert.ok(worker, 'không thấy service worker của tiện ích')
    await call('Target.closeTarget', { targetId: worker.targetId })
    await delay(3000)
    assert.ok(await tabCount() >= 1, 'phần nền ngủ dậy phải vẫn thấy tab Zalo')
  } finally {
    try { cdp?.close() } catch {}
    try { browser.kill('SIGKILL') } catch {}
    await delay(500)
    await new Promise(resolve => { server.closeAllConnections?.(); server.close(resolve) })
    rmSync(root, { recursive: true, force: true, maxRetries: 5 })
  }
})

// Hỏi tên nhóm: trang Zalo giả có khoá phiên hợp lệ, dịch vụ nhóm giả giải mã yêu cầu như Zalo thật và trả tên đã mã hoá.
test('Chromium giả: hỏi tên nhóm một lần, tên thật tới CRM, lỗi thì dừng, bấm thử lại thì chạy tiếp', { timeout: 240000 }, async t => {
  const delay = ms => new Promise(resolve => setTimeout(resolve, ms))
  const key = randomBytes(32)
  const keyText = key.toString('base64')
  const realNames = { g1unnamed: 'Tên thật một', g2unnamed: 'Tên thật hai', g3unnamed: 'Tên thật ba' }
  let mode = 'ok'
  const posts = [] // yêu cầu getmg-v2 giả máy chủ nhận: { ids, search, method }
  const crmBodies = []
  const puts = []
  const crm = http.createServer((req, res) => {
    const send = (status, data) => { res.writeHead(status, { 'content-type': 'application/json', 'access-control-allow-origin': '*', 'access-control-allow-headers': 'authorization,content-type', 'access-control-allow-methods': 'GET,POST,PUT,OPTIONS' }); res.end(JSON.stringify({ success: status < 300, data, message: '', errorCode: null })) }
    if (req.method === 'OPTIONS') return send(204, null)
    let raw = ''; req.on('data', c => { raw += c }); req.on('end', () => {
      let body = null; try { if (raw) body = JSON.parse(raw) } catch {}
      crmBodies.push(body)
      if (req.url.endsWith('/pair')) return send(200, { deviceToken: 'fake-device-token', channelId: 'c' })
      if (req.url.endsWith('/chats') && req.method === 'GET') return send(200, [])
      if (req.url.endsWith('/chats') && req.method === 'PUT') { puts.push(body); return send(200, { count: body?.chats?.length || 0 }) }
      if (req.url.endsWith('/heartbeat')) return send(200, { active: true })
      if (req.url.endsWith('/messages')) return send(200, (body?.messages || []).map(m => ({ messageId: m.messageId, status: 'accepted' })))
      send(404, null)
    })
  })
  const seal = object => { const c = createCipheriv('aes-256-cbc', key, Buffer.alloc(16)); return Buffer.concat([c.update(JSON.stringify(object), 'utf8'), c.final()]).toString('base64') }
  const open = text => { const d = createDecipheriv('aes-256-cbc', key, Buffer.alloc(16)); return Buffer.concat([d.update(text, 'base64'), d.final()]).toString('utf8') }
  const zalo = http.createServer((req, res) => {
    const url = new URL(req.url, 'http://x')
    const port = zalo.address().port
    const json = value => { res.writeHead(200, { 'content-type': 'application/json' }); res.end(JSON.stringify(value)) }
    if (url.pathname === '/') {
      res.writeHead(200, { 'content-type': 'text/html' })
      return res.end(`<!doctype html><meta charset="utf-8"><title>Zalo giả</title><script>
        for (const path of ['/login?zpw_ver=645&zpw_type=30', '/me', '/hidden']) fetch(path).then(r => r.text()).then(x => JSON.parse(x))
        window.pushGroups = ids => JSON.parse(JSON.stringify({ groupMsgs: ids.map(id => ({ msgId: 'm-' + id, uidFrom: 'member1', idTo: id, dName: 'Thành viên', ts: '1765424000100', msgType: 'webchat', content: 'x' })) }))
      </script>`)
    }
    if (url.pathname === '/login') return json({ error_code: 0, data: { error_code: 0, data: { uid: 'acuid', zpw_enk: keyText, zpw_service_map_v3: { group: [`http://127.0.0.1:${port}`] } } } })
    if (url.pathname === '/me') return json({ error_code: 0, data: { profile: { userId: 'acuid', displayName: 'Tài khoản AC' } } })
    if (url.pathname === '/hidden') return json({ error_code: 0, data: { pin: 'p', threads: [{ is_group: 1, thread_id: 'hidden1' }] } })
    if (url.pathname === '/api/group/getmg-v2' && req.method === 'POST') {
      let raw = ''; req.on('data', c => { raw += c }); req.on('end', () => {
        const ids = Object.keys(JSON.parse(JSON.parse(open(new URLSearchParams(raw).get('params'))).gridVerMap))
        posts.push({ ids, search: url.search, method: req.method, raw, contentType: String(req.headers['content-type'] || '') })
        if (mode === 'error') return json({ error_code: -1, data: null })
        json({ error_code: 0, data: seal({ error_code: 0, data: { gridInfoMap: Object.fromEntries(ids.map(id => [id, { name: realNames[id], totalMember: 3 }])) } }) })
      })
      return
    }
    res.writeHead(404); res.end()
  })
  const listen = server => new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve(server.address().port)))
  const [crmPort, zaloPort] = [await listen(crm), await listen(zalo)]
  const root = mkdtempSync(join(tmpdir(), 'zalo-extension-names-'))
  const extension = join(root, 'extension')
  cpSync(fileURLToPath(new URL('..', import.meta.url)), extension, { recursive: true, filter: file => !file.includes('/test') })
  // Chỉ test, trên bản chép: cho phép địa chỉ loopback thay cho https và *.zalo.me. Bản thật của tiện ích không đổi.
  const corePath = join(extension, 'core.js')
  const coreText = readFileSync(corePath, 'utf8')
  const relaxed = coreText.replace(/^ {2}const groupHostOk = .*$/m, "  const groupHostOk = url => url.protocol === 'http:' && url.hostname === '127.0.0.1'")
  assert.notEqual(relaxed, coreText, 'không thay được dòng groupHostOk')
  writeFileSync(corePath, relaxed)
  const manifestPath = join(extension, 'manifest.json')
  const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
  const fakeZalo = `http://127.0.0.1:${zaloPort}/*`
  manifest.host_permissions = [fakeZalo, 'http://127.0.0.1/*']
  manifest.optional_host_permissions = ['http://127.0.0.1/*']
  manifest.content_scripts.forEach(script => { script.matches = [fakeZalo] })
  writeFileSync(manifestPath, JSON.stringify(manifest))
  const binary = existsSync('/usr/lib/chromium/chromium') ? '/usr/lib/chromium/chromium' : (existsSync('/usr/bin/chromium') ? '/usr/bin/chromium' : 'chromium')
  const browser = spawn(binary, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--disable-dev-shm-usage', '--remote-debugging-port=0', `--user-data-dir=${join(root, 'profile')}`, `--disable-extensions-except=${extension}`, `--load-extension=${extension}`, '--disable-features=DisableLoadExtensionCommandLineSwitch', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
  let cdp
  try {
    const debugUrl = await new Promise((resolve, reject) => {
      let stderr = ''; const timer = setTimeout(() => reject(new Error(`Chromium CDP timeout: ${stderr.slice(-300)}`)), 18000)
      browser.stderr.on('data', data => { stderr += data; const match = stderr.match(/DevTools listening on (ws:\/\/\S+)/); if (match) { clearTimeout(timer); resolve(match[1]) } })
      browser.once('error', reject)
    })
    cdp = new WebSocket(debugUrl); await new Promise((resolve, reject) => { cdp.onopen = resolve; cdp.onerror = reject })
    let nextId = 0; const pending = new Map()
    cdp.onmessage = event => { const data = JSON.parse(event.data); if (pending.has(data.id)) { pending.get(data.id)(data); pending.delete(data.id) } }
    const call = (method, params = {}, sessionId) => new Promise(resolve => { const id = ++nextId; pending.set(id, resolve); cdp.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) })) })
    const target = async url => { const created = await call('Target.createTarget', { url }); return (await call('Target.attachToTarget', { targetId: created.result.targetId, flatten: true })).result.sessionId }
    const run = async (session, expression, userGesture = false) => {
      const result = await call('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture }, session)
      if (result.error) throw new Error(result.error.message)
      return result.result?.result?.value
    }
    const waitFor = async (fn, message, timeout = 15000) => {
      const until = Date.now() + timeout
      while (Date.now() < until) { if (await fn()) return; await delay(200) }
      assert.fail(message)
    }
    const extId = [...createHash('sha256').update(extension).digest('hex').slice(0, 32)].map(c => String.fromCharCode(97 + parseInt(c, 16))).join('')
    const zaloSession = await target(`http://127.0.0.1:${zaloPort}/`)
    await delay(1500)
    const popup = await target(`chrome-extension://${extId}/popup.html`)
    await delay(500)
    const state = async () => JSON.parse(await run(popup, "chrome.runtime.sendMessage({type:'get-state'}).then(x=>JSON.stringify(x))"))
    const store = async name => JSON.parse(await run(popup, `chrome.storage.local.get(${JSON.stringify(name)}).then(x=>JSON.stringify(x[${JSON.stringify(name)}]??null))`))
    const report = async () => run(popup, "chrome.runtime.sendMessage({type:'technical-report'}).then(x=>JSON.stringify(x))")
    const nameOf = async id => (await state()).chats.find(c => c.threadId === id)?.name
    await state() // đánh thức phần nền
    const worker = (await call('Target.getTargets')).result.targetInfos.find(x => x.type === 'service_worker' && x.url.startsWith(`chrome-extension://${extId}/`))
    assert.ok(worker, 'không thấy service worker')
    const sw = (await call('Target.attachToTarget', { targetId: worker.targetId, flatten: true })).result.sessionId
    await run(sw, 'globalThis.__testPaceScale = 0.01') // chỉ test: rút độ ngẫu nhiên và thời gian gom nhóm; khoảng cách 30 giây giữa hai lần gọi vẫn thật
    const clearPace = () => run(popup, "chrome.storage.local.set({callLog:{calls:[]},nameDueAt:0}).then(()=>1)")

    await waitFor(async () => (await run(popup, "document.querySelector('#account-name').textContent"))?.includes('Tài khoản AC'), 'không nhận ra tài khoản')
    await run(popup, `document.querySelector('#crm-address').value='http://127.0.0.1:${crmPort}'; document.querySelector('#pair-code').value='CODE'`)
    await run(popup, "document.querySelector('#pair-button').click()", true)
    await waitFor(async () => (await state()).status === 'connected', 'ghép nối không thành công')

    // AC2: nhóm chưa tên (và một nhóm ẩn) có tin: đúng một POST, chỉ mã nhóm không ẩn.
    await run(zaloSession, "window.pushGroups(['g1unnamed', 'hidden1']); 1")
    await waitFor(() => posts.length >= 1, 'tiện ích không hỏi tên nhóm')
    await waitFor(async () => (await nameOf('g1unnamed')) === realNames.g1unnamed, 'popup không hiện tên thật')
    await waitFor(() => puts.some(body => body?.chats?.some(c => c.threadId === 'g1unnamed' && c.name === realNames.g1unnamed)), 'CRM không nhận tên thật của nhóm')
    assert.equal(posts.length, 1)
    assert.deepEqual(posts[0].ids, ['g1unnamed'])
    assert.match(posts[0].contentType, /^application\/x-www-form-urlencoded/, 'phải gửi dạng form như zca-js')
    assert.equal(posts[0].search, '?zpw_ver=645&zpw_type=30', 'phiên bản lấy từ địa chỉ trang tự gọi')
    assert.equal(puts.some(body => body?.chats?.some(c => c.threadId === 'g1unnamed' && c.name.startsWith('Nhóm chưa rõ tên'))), false, 'không gửi tên tạm lên CRM')
    for (const text of [JSON.stringify(posts), JSON.stringify(crmBodies)]) assert.equal(text.includes('hidden1'), false, 'mã nhóm ẩn lọt vào yêu cầu')
    await waitFor(async () => (await store('groupNames'))?.status === 'idle', 'trạng thái sau lần hỏi đầu')
    // AC4: báo cáo chỉ có số đếm.
    const first = await report()
    assert.deepEqual({ ...JSON.parse(first).tenNhom }, { status: 'idle', reason: '', soNhomChuaTen: 0, soLanHoi: 1, soTenNhanDuoc: 1 })
    for (const secret of [keyText, 'g1unnamed', 'hidden1', 'Tên thật', 'acuid', 'zpw_enk', '127.0.0.1']) assert.equal(first.includes(secret), false, `báo cáo chứa ${secret}`)
    assert.equal((await run(popup, "chrome.storage.local.get(null).then(x=>JSON.stringify(x))")).includes(keyText), false, 'khoá phiên không được lưu')
    assert.equal(await run(popup, `chrome.storage.session.get(null).then(x=>JSON.stringify(x)).then(s=>s.includes(${JSON.stringify(keyText)}))`), false, 'khoá phiên không được lưu ở bộ nhớ phiên')

    // Giới hạn tốc độ dùng chung: nhóm mới tới ngay sau lần hỏi vừa rồi thì chưa được hỏi.
    mode = 'error'
    await run(zaloSession, "window.pushGroups(['g2unnamed']); 1")
    await delay(3000)
    assert.equal(posts.length, 1, 'phải chờ đủ khoảng cách 30 giây giữa hai lần gọi Zalo')
    // AC3: Zalo báo lỗi -1 thì dừng, không gọi thêm.
    await clearPace()
    await run(sw, 'runNames().then(()=>1)')
    await waitFor(async () => (await store('groupNames'))?.status === 'paused', 'Zalo báo lỗi mà không dừng', 20000)
    assert.equal((await store('groupNames')).reason, 'loi-zalo--1')
    assert.equal(posts.length, 2)
    await waitFor(async () => /đã dừng.*loi-zalo--1/.test(await run(popup, "document.querySelector('#group-names-status').textContent")), 'popup không báo đã dừng')
    await run(zaloSession, "window.pushGroups(['g3unnamed']); 1")
    await clearPace()
    await delay(3000)
    await run(sw, 'runNames().then(()=>1)')
    await delay(1000)
    assert.equal(posts.length, 2, 'đã dừng thì không tự gọi nữa')
    assert.equal((await state()).groupNames.status, 'paused')
    // Bấm thử lại: bỏ dừng, hỏi lại hai nhóm chưa có tên.
    mode = 'ok'
    await clearPace()
    await run(popup, "document.querySelector('#group-names-button').click()", true)
    await waitFor(() => posts.length === 3, 'bấm thử lại mà không hỏi', 20000)
    assert.deepEqual([...posts[2].ids].sort(), ['g2unnamed', 'g3unnamed'])
    await waitFor(async () => (await nameOf('g2unnamed')) === realNames.g2unnamed && (await nameOf('g3unnamed')) === realNames.g3unnamed, 'tên nhóm sau khi thử lại')
    assert.equal((await store('groupNames')).status, 'idle')
    const last = JSON.parse(await report()).tenNhom
    assert.deepEqual({ ...last }, { status: 'idle', reason: '', soNhomChuaTen: 0, soLanHoi: 3, soTenNhanDuoc: 3 })
    for (const body of [...posts.map(p => p.raw), ...crmBodies.map(b => JSON.stringify(b))]) assert.equal(body.includes('hidden1'), false)
    // Phần nền dậy lúc đang ở 'sending' (không rõ kết quả): không gửi lại, mã đó coi như đã hỏi, dừng tới khi bấm thử lại.
    await run(popup, `chrome.storage.local.set({callLog:{calls:[]},nameDueAt:0,nameRun:{phase:'sending',ids:['g9unnamed'],sentAt:Date.now()},groupAskedAt:{g9unnamed:Date.now()}}).then(()=>1)`)
    await run(zaloSession, "window.pushGroups(['g9unnamed']); 1")
    await waitFor(async () => (await store('nameRun')) === null, 'nameRun dở dang không được dọn')
    await delay(2000)
    assert.equal(posts.length, 3, 'không rõ kết quả thì không gửi lại')
    assert.deepEqual([(await store('groupNames')).status, (await store('groupNames')).reason], ['paused', 'khong-ro-ket-qua'], 'không rõ kết quả thì dừng, chờ người dùng bấm thử lại')
    assert.ok('g9unnamed' in (await store('groupAskedAt')), 'mã đã hỏi vẫn được giữ')
    t.diagnostic(`getmg-v2 POST: ${posts.length}`)
  } finally {
    try { cdp?.close() } catch {}
    try { browser.kill('SIGKILL') } catch {}
    await delay(500)
    await new Promise(resolve => { crm.closeAllConnections?.(); crm.close(resolve) })
    await new Promise(resolve => { zalo.closeAllConnections?.(); zalo.close(resolve) })
    rmSync(root, { recursive: true, force: true, maxRetries: 5 })
  }
})
