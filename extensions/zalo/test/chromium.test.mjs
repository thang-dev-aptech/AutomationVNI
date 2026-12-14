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
import { createWorld, delay as sleep, makeGroupHistory, secretMarkers, SECRETS } from './world.mjs'

test('Chromium giả: đường thụ động 1.3 giữ nguyên (mọi chat trừ chat ẩn, hàng đợi bền, 510 thụ động/self/recall, 401, sai UID) và không có gói nào vào WebSocket', { timeout: 300000 }, async t => {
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
      if (req.url === '/api/zalo-personal/active-calls/state') return apiResponse(res, 200, { channelId: 'channel-id', deviceId: 'd', haltReason: null, haltSeq: 0, haltEffectiveAt: null, handoffDone: true, quietUntil: null })
      if (req.url === '/api/zalo-personal/active-calls/handoff' && req.method === 'POST') return apiResponse(res, 200, { haltReason: null, haltSeq: 0 })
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
    assert.equal(socketMessagesFromPage, 0, 'tiện ích không bao giờ gửi gói nào vào WebSocket của Zalo (không còn 510/511)')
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


const LICH_SU_KEYS = ['trangThai', 'lyDo', 'dungChung', 'soNhomCan', 'soNhomXong', 'soLuot', 'tinDaNhan', 'tinVuotMuc', 'tinBoDoDay', 'baoCaoCho', 'coImei', 'coDiaChiLichSu']

// AC2, AC2b, AC3, AC8: ba nhóm (A 120 tin, B 30 tin chưa có tên, C ẩn), hỏi từng nhóm với giấy phép CRM, trần 100, ghép lại không hỏi thêm.
test('Chromium 1.4.0: lịch sử theo nhóm, hai trang, trần 100, khoảng cách 30 giây, riêng tư, ghép lại không hỏi thêm', { timeout: 420000 }, async t => {
  const w = await createWorld()
  try {
    const { crm, zalo } = w
    zalo.groups['1001'] = makeGroupHistory('1001', 120)
    zalo.groups['1002'] = makeGroupHistory('1002', 30)
    zalo.groups['1003'] = makeGroupHistory('1003', 40)
    zalo.names['1002'] = 'Nhóm B thật'
    zalo.l3String = true // L3 dạng chuỗi JSON cho cả hai trang
    await w.launch()
    await w.pair()
    await w.touchGroups(['1001', '1002', '1003'])
    await w.waitFor(async () => (await w.state()).chats.filter(c => c.selected).length === 2 && crm.channel('my-work-uid').chats.length === 2, 'hai nhóm không chọn được vào CRM')
    assert.equal((await w.state()).chats.some(c => c.threadId === '1003'), false, 'nhóm ẩn không vào danh sách')
    await w.startHistory()
    await w.waitFor(async () => (await w.store('history'))?.status === 'done', 'lịch sử không xong', 330000)
    // Thứ tự và nội dung lời gọi Zalo.
    const calls = zalo.active()
    t.diagnostic(`gaps ms: ${calls.slice(1).map((c, i) => c.at - calls[i].at)}`)
    assert.deepEqual(calls.map(c => c.kind), ['names', 'cloud', 'cloud', 'cloud'], 'tên nhóm trước, rồi A hai trang, rồi B')
    assert.deepEqual(calls[0].ids, ['1002'])
    const [a1, a2, b1] = calls.slice(1)
    assert.equal(a1.path, '/api/cm/getrecentv2'); assert.equal(a1.params.groupId, '1001'); assert.equal(a1.params.globalMsgId, '0'); assert.equal(a1.params.src, 1); assert.equal(a1.params.count, 50)
    assert.equal(a1.params.imei, SECRETS.imei); assert.equal(a1.nretry, '0'); assert.deepEqual(a1.params.msgIds, [])
    const lastOfFirst = zalo.groups['1001'][49].msgId
    assert.equal(a2.path, '/api/cm/getoldv2', 'trang 2 dùng getoldv2 theo isOld'); assert.equal(a2.params.groupId, '1001'); assert.equal(a2.params.globalMsgId, lastOfFirst); assert.equal(a2.params.src, 3)
    assert.equal(b1.params.groupId, '1002'); assert.equal(b1.path, '/api/cm/getrecentv2')
    assert.equal(calls.some(c => c.params?.groupId === '1003' || c.ids?.includes('1003')), false, 'nhóm ẩn không được hỏi')
    for (let i = 1; i < calls.length; i++) assert.ok(calls[i].at - calls[i - 1].at >= 30000, `hai lời gọi Zalo cách nhau ${calls[i].at - calls[i - 1].at} ms (< 30 giây)`)
    // Mỗi lời gọi một giấy phép, mỗi giấy phép một kết quả.
    assert.equal(crm.grants.length, 4); assert.equal(crm.results.length, 4)
    assert.deepEqual(crm.grants.map(g => g.kind), ['group-names', 'group-history', 'group-history', 'group-history'])
    assert.deepEqual(crm.results.map(r => r.outcome), ['done', 'done', 'done', 'done'])
    assert.deepEqual(crm.results.map(r => r.nonce), crm.grants.map(g => g.nonce))
    // Tin tới CRM: đúng 100 mã của A (mới nhất) và 30 của B.
    const idsA = crm.accepted.filter(m => m.threadId === '1001' && /^\d{17}$/.test(m.messageId)).map(m => m.messageId)
    const idsB = crm.accepted.filter(m => m.threadId === '1002' && /^\d{17}$/.test(m.messageId)).map(m => m.messageId)
    assert.deepEqual(idsA.sort(), zalo.groups['1001'].slice(0, 100).map(m => m.msgId).sort())
    assert.deepEqual(idsB.sort(), zalo.groups['1002'].map(m => m.msgId).sort())
    assert.equal(crm.accepted.some(m => m.threadId === '1003'), false)
    assert.ok(crm.channel('my-work-uid').chats.some(c => c.threadId === '1002' && c.name === 'Nhóm B thật'), 'tên thật của nhóm B tới CRM')
    // Báo kỹ thuật.
    const report = await w.report()
    assert.deepEqual(Object.keys(report.lichSu).sort(), [...LICH_SU_KEYS].sort())
    assert.equal(report.lichSu.trangThai, 'done'); assert.equal(report.lichSu.soNhomXong, 2); assert.equal(report.lichSu.tinDaNhan, 130); assert.equal(report.lichSu.soLuot, 3)
    assert.equal(report.lichSu.coImei, true); assert.equal(report.lichSu.coDiaChiLichSu, true); assert.equal(report.lichSu.baoCaoCho, 0)
    // AC8: khoá phiên và imei không ở đâu ngoài trang.
    const where = { storage: await w.allStorage(), session: await w.allSession(), report: JSON.stringify(report), crm: JSON.stringify(crm.log), idb: JSON.stringify([await w.idb('queue'), await w.idb('seen'), await w.idb('historyGroups'), await w.idb('historyCount'), await w.idb('historyIds'), await w.idb('historyDone')]) }
    for (const [name, text] of Object.entries(where)) for (const secret of secretMarkers()) assert.equal(text.includes(secret), false, `${secret.slice(0, 12)}… lọt vào ${name}`)
    const ledger = await w.idb('historyGroups')
    assert.deepEqual(Object.fromEntries(ledger.map(g => [g.groupId, [g.calls, g.done, g.doneReason]])), { 1001: [2, true, 'du-100'], 1002: [1, true, 'het-tin'] })
    // AC3: 401, ghép lại cùng UID, Zalo giả đưa thêm 50 tin mới của A: 0 lần gọi cho A, CRM không nhận thêm.
    const histIds = () => crm.accepted.filter(m => /^\d{17}$/.test(m.messageId)).length; const acceptedBefore = histIds(); const callsBefore = zalo.active().length
    for (const token of crm.tokens.keys()) crm.revoke(token)
    await w.run(w.sw, 'tick().then(()=>1)')
    await w.waitFor(async () => (await w.state()).status === 'needs-pair', '401 không đưa về needs-pair')
    assert.equal((await w.idb('historyGroups')).length, 2, 'bốn store lịch sử không bị xoá khi 401')
    crm.channel('my-work-uid').haltReason = null; crm.channel('my-work-uid').quietUntil = 0
    zalo.groups['1001'] = [...makeGroupHistory('1001', 50, 5000000n), ...zalo.groups['1001']]
    await w.pair()
    await w.touchGroups(['1001', '1002'])
    await w.waitFor(async () => (await w.state()).chats.filter(c => c.selected).length === 2, 'ghép lại không khôi phục lựa chọn')
    await w.setStore({ history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
    await w.alarmTicks(6)
    assert.equal(zalo.active().length, callsBefore, 'đã đủ 100 thì ghép lại không được hỏi thêm')
    assert.equal(histIds(), acceptedBefore, 'CRM không nhận thêm tin lịch sử')
    t.diagnostic(`gaps ms: ${calls.slice(1).map((c, i) => c.at - calls[i].at)}`)
  } finally { await w.close() }
})
