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
import { createPairTokens, createWorld, crmPage, delay as sleep, makeGroupHistory, prepareCopy, secretMarkers, SECRETS, sendOwn } from './world.mjs'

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
  const pairTokens = createPairTokens()
  const pairTokenBodies = []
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
      if (req.method === 'GET' && !req.url.startsWith('/api/')) { res.writeHead(200, { 'content-type': 'text/html' }); return res.end(crmPage(extId)) }
      if (req.url === '/api/zalo-personal/pair-tokens' && req.method === 'POST') { pairTokenBodies.push(body); return apiResponse(res, 200, { pairToken: pairTokens.issue(body?.challenge), expiresAt: new Date(Date.now() + 60000).toISOString() }) }
      if (req.url === '/api/zalo-personal/pair' && req.method === 'POST') {
        apiBodies.push(body)
        if (!pairTokens.claim(body?.pairToken, body?.verifier)) return apiResponse(res, 401, null, 'PAIRING_INVALID')
        return apiResponse(res, 200, { deviceToken: 'fake-device-token', channelId: 'channel-id' })
      }
      if (req.url === '/api/zalo-personal/chats' && req.method === 'GET') return apiResponse(res, 200, [])
      if (req.url === '/api/zalo-personal/chats' && req.method === 'PUT') { apiBodies.push(body); putBodies.push(body); if (holdPut) return holdPut.then(() => apiResponse(res, 200, { count: body?.chats?.length || 0 })); return apiResponse(res, 200, { count: body?.chats?.length || 0 }) }
      if (req.url === '/api/zalo-personal/active-calls/state') return apiResponse(res, 200, { channelId: 'channel-id', deviceId: 'd', haltReason: null, haltSeq: 0, haltEffectiveAt: null, handoffDone: true, quietUntil: null })
      if (req.url === '/api/zalo-personal/active-calls/handoff' && req.method === 'POST') return apiResponse(res, 200, { haltReason: null, haltSeq: 0 })
      if (req.url === '/api/zalo-personal/heartbeat' && req.method === 'POST') { apiBodies.push(body); return apiResponse(res, 200, { active: true }) }
      if (req.url === '/api/zalo-personal/messages' && req.method === 'POST') {
        apiBodies.push(body); messageRequests.push(body)
        if (holdMessages) {
          const wait = holdMessages; holdMessages = null
          return wait.then(() => { accepted.push(...body.messages); apiResponse(res, 200, body.messages.map(m => ({ messageId: m.messageId, status: 'accepted', type: m.type }))) })
        }
        if (failId && body?.messages?.some(m => m.messageId === failId)) return apiResponse(res, 500, null, 'TEST_500')
        if (nextStatus !== 200) { const status = nextStatus; nextStatus = 200; return apiResponse(res, status, null, `TEST_${status}`) }
        const refuse = id => { if (id !== refuseOnce) return false; refuseOnce = ''; return true }
        const results = (body?.messages || []).map(m => ({ messageId: m.messageId, status: refuse(m.messageId) ? 'not-selected' : 'accepted', type: m.type }))
        for (const message of body?.messages || []) if (results.find(r => r.messageId === message.messageId).status === 'accepted') accepted.push(message)
        return apiResponse(res, 200, results)
      }
      return apiResponse(res, 404, null, 'NOT_FOUND')
    })
  })
  const page = `<!doctype html><meta charset="utf-8"><title>Zalo giả</title><pre id="result"></pre><script>
    window.wsCount=0; window.workerCount=0; window.postCount=0;
    const ws = new WebSocket('ws://127.0.0.1:${0}/fixture'); window.ws=ws; ws.binaryType='arraybuffer'; ws.onmessage=()=>{window.wsCount++};
    // Tin đầu tiên phải tới trước khi biết tài khoản (tin tới sau đó được giữ và phát lại khi ghép, đúng thiết kế), nên chờ khung 501 và tin worker rồi mới đăng nhập.
    const login=()=>{ if (window.wsCount<2||window.workerCount<1) return setTimeout(login,20); setTimeout(()=>{ for (const path of ['/login', '/friends', '/me', '/groups', '/hidden']) fetch(path).then(r=>r.text()).then(t=>JSON.parse(t)) },300) }; login();
    const w=new Worker('/fixture-worker.js'); w.onmessage=()=>window.workerCount++;
    window.pushProfile=(uid,name)=>{JSON.parse(JSON.stringify({error_code:0,data:{uid,zpw_enk:'${secretMarker}'}}));JSON.parse(JSON.stringify({data:{profile:{userId:uid,displayName:name}}}))};
    window.pushParsedMessage=(message)=>JSON.parse(JSON.stringify({msgs:[message]}));
    window.pushMsgs=(cmd,msgs)=>fetch('/fixture-push',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({cmd,msgs})});
    window.safeState=()=>({wsCount,workerCount,wsInstance:ws instanceof WebSocket,workerInstance:w instanceof Worker,postCount});
  </script>`
  let hiddenIds = ['peer-hidden']
  let holdPut = null
  let holdMessages = null // giữ phản hồi của lời gọi tin kế tiếp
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
  let crmPort, zaloPort, root, extension, profile, manifestPath, manifest, binary, extId
  try {
    crmPort = await listen(crm); zaloPort = await listen(zalo)
    root = mkdtempSync(join(tmpdir(), 'zalo-extension-e2e-')); extension = join(root, 'extension'); profile = join(root, 'profile')
    cpSync(fileURLToPath(new URL('..', import.meta.url)), extension, { recursive: true, filter: file => !file.includes('/test') })
    manifestPath = join(extension, 'manifest.json')
    extId = prepareCopy({ extension, zaloPort, crmPort })
    manifest = JSON.parse(readFileSync(manifestPath, 'utf8'))
    binary = existsSync('/usr/lib/chromium/chromium') ? '/usr/lib/chromium/chromium' : (existsSync('/usr/bin/chromium') ? '/usr/bin/chromium' : 'chromium')
  } catch (error) {
    process.stderr.write(`${error?.stack || error}\n`)
    crm.closeAllConnections?.(); zalo.closeAllConnections?.()
    crm.close(); zalo.close()
    for (const socket of sockets) socket.destroy()
    if (root) rmSync(root, { recursive: true, force: true, maxRetries: 5 })
    throw error
  }
  let browser; let cdp; let call; let run; let zaloSession; let popupSession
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
    zaloSession = await target(`http://127.0.0.1:${zaloPort}/`)
    await delay(1500)
    return target(`chrome-extension://${extId}/popup.html`)
  }
  const waitFor = async (fn, message, timeout = 12000) => {
    const until = Date.now() + timeout
    while (Date.now() < until) { if (await fn()) return; await delay(200) }
    const notice = popupSession ? await run(popupSession, "document.querySelector('#notice')?.textContent").catch(() => '') : ''
    assert.fail(`${typeof message === 'function' ? await message() : message}${notice ? `; popup=${notice}` : ''}`)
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
    assert.equal(await run(popupSession, "document.querySelector('#connect-label').textContent"), 'Kết nối')
    assert.equal(pairTokenBodies.length, 0, 'chưa bấm Kết nối thì không xin token (T5)')
    // Trang giả chỉ đăng nhập sau khi các tin đầu đã tới, nên tới đây chúng chắc chắn tới trước khi ghép.
    await waitFor(async () => (await run(zaloSession, 'window.workerCount')) >= 1, 'tin worker trước khi ghép chưa tới')
    // Một nút: phần nền mở tab CRM giả, trang nối cổng vni-crm/1, xin token; phần nền đổi token + verifier lấy mã thiết bị.
    await clickUi('#connect-button')
    assert.equal(await run(popupSession, "document.querySelector('#connect-button').getAttribute('aria-busy')"), 'true', 'nút quay ngay sau cú bấm')
    await waitFor(async () => (await run(popupSession, "document.querySelector('#status').textContent")) === 'Đã nối', async () => `ghép nối CRM giả không thành công (luồng=${await run(popupSession, "chrome.runtime.sendMessage({type:'get-state'}).then(x=>JSON.stringify(x.connect))")})`, 30000)
    assert.equal(apiBodies[0].zaloUserId, 'my-work-uid')
    assert.equal(apiBodies[0].displayName, 'Tài khoản công việc')
    assert.match(apiBodies[0].verifier, /^[A-Za-z0-9_-]{43}$/)
    assert.equal(apiBodies[0].code, undefined)
    assert.match(pairTokenBodies[0].challenge, /^[A-Za-z0-9_-]{43}$/)
    const crmTarget = (await call('Target.getTargets')).result.targetInfos.find(x => x.type === 'page' && x.url.startsWith(`http://127.0.0.1:${crmPort}/`))
    assert.ok(crmTarget, 'phần nền không mở tab CRM')
    assert.equal(new URL(crmTarget.url).pathname + new URL(crmTarget.url).search, '/settings?tab=zalo-personal')
    const crmSession = (await call('Target.attachToTarget', { targetId: crmTarget.targetId, flatten: true })).result.sessionId
    const portLog = JSON.parse(await run(crmSession, 'JSON.stringify(window.portLog)'))
    assert.deepEqual(portLog.map(m => m.type).filter(type => type !== 'ready'), ['pair-request', 'paired'])
    const portText = JSON.stringify(portLog)
    for (const secret of ['my-work-uid', 'fake-device-token', apiBodies[0].verifier, secretMarker]) assert.equal(portText.includes(secret), false, `cổng nối lộ ${secret}`)
    assert.doesNotMatch(portText, /\d{7}/, 'cổng nối không mang dãy số dài')
    { const st = JSON.parse(await getPopupState()); assert.deepEqual(st.selectedChats, [], `tin tới trước khi ghép nối không vào danh sách: ${JSON.stringify({ selected: st.selectedChats, chats: st.chats?.length, status: st.status })}`) }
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
    // Let the page JSON.parse event reach durable state before sending its duplicate
    // over the socket; otherwise the test depends on which async bridge event wins.
    await waitFor(async () => {
      if (messageRequests.some(r => r.messages?.some(m => m.messageId === 'socket-and-page'))) return true
      return run(popupSession, `new Promise(resolve=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const q=r.result.transaction('queue').objectStore('queue').get(['my-work-uid','socket-and-page','message']);q.onsuccess=()=>resolve(!!q.result)}})`)
    }, 'JSON.parse passive message did not reach queue or CRM')
    await emit(501, [doubleSeen])
    await waitFor(() => got('socket-and-page') === 1, async () => {
      const local = await run(popupSession, `Promise.all([chrome.storage.session.get(['held','hiddenTabs','tabDocs']),new Promise(resolve=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const tx=r.result.transaction(['queue','seen']);const q=tx.objectStore('queue').getAll();const s=tx.objectStore('seen').getAll();tx.oncomplete=()=>resolve({queue:q.result.filter(x=>x.messageId==='socket-and-page'),seen:s.result.filter(x=>x.messageId==='socket-and-page')})}})]).then(JSON.stringify)`)
      const gates = await run(popupSession, `Promise.all([chrome.storage.local.get(['blocked','selectionPending','selectedChats','serverChats','retryAt','activeHalt','pairRestore','deviceToken']),chrome.storage.session.get(['hiddenTabs','tabDocs']),chrome.tabs.query({url:${JSON.stringify(`http://127.0.0.1:${zaloPort}/*`)}})]).then(([s,session,tabs])=>JSON.stringify({blocked:!!s.blocked,selectionPending:!!s.selectionPending,selectedChats:s.selectedChats,serverChats:s.serverChats,retryAt:s.retryAt||0,activeHalt:s.activeHalt||null,pairRestore:!!s.pairRestore,paired:!!s.deviceToken,tabs:tabs.map(t=>({id:t.id,uid:session.hiddenTabs?.[t.id]||'',doc:session.tabDocs?.[t.id]||null}))}))`)
      const publicState = await getPopupState()
      return `tin không về; queue/seen/held/doc/hidden=${local}; gates=${gates}; public=${publicState}; posts=${JSON.stringify(messageRequests.filter(r=>r.messages?.some(m=>m.messageId==='socket-and-page')))}; accepted=${got('socket-and-page')}`
    })
    assert.equal(messageRequests.filter(r => r.messages?.some(m => m.messageId === 'socket-and-page')).length, 1, 'một tin thấy hai lần chỉ gửi một lần')

    // Lưu danh sách chat lần trước còn chờ CRM thì lần sau phải đợi, để CRM không nhận hai danh sách sai thứ tự.
    let releasePut
    holdPut = new Promise(resolve => { releasePut = resolve })
    const putsBefore = putBodies.length
    await emit(501, [msg('first-of-a', 'peer-a')])
    await waitFor(() => putBodies.length === putsBefore + 1, 'không lưu danh sách chat')
    await emit(501, [msg('first-of-b', 'peer-b')])
    await waitFor(async () => listed('peer-b'), 'tin thứ hai chưa cập nhật lựa chọn cục bộ')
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
    let releaseMessages; holdMessages = new Promise(resolve => { releaseMessages = resolve })
    await Promise.all(burst.map(m => emit(501, [m])))
    // Giữ phản hồi đầu tới khi cả 30 tin đã nằm trong hàng đợi (tin đang gửi vẫn còn đó): số lời gọi không còn tuỳ máy nhanh chậm.
    await waitFor(async () => await run(popupSession, `new Promise(resolve=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const q=r.result.transaction('queue').objectStore('queue').getAll();q.onsuccess=()=>resolve(q.result.filter(row=>row.messageId.startsWith('burst-')).length)}})`) === burst.length, 'chưa đủ 30 tin trong hàng đợi', 30000)
    releaseMessages()
    await waitFor(() => burst.every(m => got(m.msgId) === 1), 'mất tin khi tới dồn dập')
    // Một lời gọi đang bị giữ, phần còn lại đi chung một lô.
    assert.ok(messageRequests.length - beforeBurst <= 2, `tin tới cùng lúc phải được gom lô (${messageRequests.length - beforeBurst} lời gọi)`)
    assert.deepEqual(burst.map(m => got(m.msgId)), burst.map(() => 1), 'mỗi tin đúng một lần')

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
    await waitFor(async () => run(popupSession, `chrome.storage.session.get('held').then(x=>Object.values(x.held||{}).some(h=>h.events?.some(e=>JSON.stringify(e).includes('while-waiting-hidden'))))`), 'tin chưa vào bộ đệm khi chờ danh sách ẩn')
    assert.equal(messageRequests.length, requestsBefore, 'chưa biết chat nào ẩn thì không gửi tin nào')
    assert.equal(JSON.parse(await getPopupState()).queueCount, queuedAtLaunch, 'chưa biết chat nào ẩn thì tin chỉ được giữ trong bộ nhớ, không vào hàng đợi trên đĩa')
    // Danh sách của một tài khoản khác ở tab khác không mở được chặn cho tài khoản đã ghép.
    const [waiting, release] = [holdHidden, releaseHidden]
    holdHidden = null; hiddenIds = ['of-another-account']; loginUid = 'another-account'
    const otherTab = await openZaloTab()
    await waitFor(async () => run(popupSession, `chrome.tabs.query({url:${JSON.stringify(`http://127.0.0.1:${zaloPort}/*`)}}).then(t=>t.length>=2)`), 'tab thứ hai chưa xuất hiện trong chrome.tabs.query')
    assert.equal(messageRequests.length, requestsBefore, 'danh sách chat ẩn của tài khoản khác đã mở chặn')
    await call('Target.closeTarget', { targetId: otherTab })
    hiddenIds = ['peer-hidden', 'group-selected']; loginUid = 'my-work-uid'
    release(); await waiting
    await waitFor(() => got('while-waiting-hidden') === 1, async () => {
      const snapshot = await run(popupSession, `Promise.all([chrome.storage.local.get(['pairRestore','selectionPending','selectionRevision','selectedChats','serverChats','deviceToken','retryAt','blocked']),chrome.storage.session.get(['held','hiddenTabs','tabDocs']),new Promise(resolve=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const q=r.result.transaction('queue').objectStore('queue').getAll();q.onsuccess=()=>resolve(q.result.filter(x=>x.messageId==='while-waiting-hidden').map(({uid,messageId,type,threadId,isGroup,lane,attempts,nextAttempt})=>({uid,messageId,type,threadId,isGroup,lane,attempts,nextAttempt})))}})]).then(([local,session,queue])=>JSON.stringify({local:{...local,pairRestore:local.pairRestore||null},session,queue}))`)
      return `có danh sách chat ẩn rồi thì tin đang chờ phải được gửi | state=${snapshot}; requests=${JSON.stringify(messageRequests.filter(r=>r.messages?.some(m=>m.messageId==='while-waiting-hidden')))}; accepted=${got('while-waiting-hidden')}; hiddenIds=${JSON.stringify(hiddenIds)}; loginUid=${loginUid}`
    }, 40000)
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
    await waitFor(async () => JSON.parse(await getPopupState()).status === 'waiting-hidden', 'đổi lại tài khoản phải chờ danh sách ẩn mới')
    await emit(501, [msg('right-uid-before-hidden', 'peer-selected')]); await delay(700)
    assert.equal(sent('right-uid-before-hidden'), false, 'không gửi tin khi danh sách ẩn của tài khoản chưa được làm mới')
    await run(zaloSession, "fetch('/hidden').then(r=>r.text()).then(t=>JSON.parse(t)).then(()=>1)")
    await waitFor(async () => JSON.parse(await getPopupState()).status === 'connected', 'đúng tài khoản và danh sách ẩn mới thì phải nối lại')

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
  const extId = prepareCopy({ extension, zaloPort: port, edit: manifest => manifest.content_scripts.forEach(script => { if (script.world === 'MAIN') script.run_at = 'document_end' }) }) // hook nạp sau cầu nối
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
    const zaloSession = await target(`http://127.0.0.1:${port}/`)
    await delay(1500)
    await run(zaloSession, "JSON.parse(JSON.stringify({error_code:0,data:{uid:'u1',zpw_enk:'k'}})); 1") // hook nghe JSON.parse: trang báo tài khoản
    await delay(1000)
    const popupSession = await target(`chrome-extension://${extId}/popup.html`)
    await delay(800)
    const tabCount = async () => JSON.parse(await run(popupSession, "chrome.runtime.sendMessage({type:'technical-report'}).then(JSON.stringify)")).soTabZalo
    // Chờ theo điều kiện thay vì nghỉ cố định: máy bận thì trang/popup nạp chậm hơn 1-2 giây.
    const until = async (fn, ms = 15000) => { const end = Date.now() + ms; for (;;) { try { if (await fn()) return true } catch {} if (Date.now() > end) return false; await delay(300) } }
    assert.ok(await until(async () => await tabCount() >= 1), 'trước khi phần nền ngủ phải thấy tab Zalo')
    const worker = (await call('Target.getTargets')).result.targetInfos.find(x => x.type === 'service_worker' && x.url.startsWith(`chrome-extension://${extId}/`))
    assert.ok(worker, 'không thấy service worker của tiện ích')
    await call('Target.closeTarget', { targetId: worker.targetId })
    await delay(3000)
    assert.ok(await until(async () => await tabCount() >= 1), 'phần nền ngủ dậy phải vẫn thấy tab Zalo')
  } finally {
    try { cdp?.close() } catch {}
    try { browser.kill('SIGKILL') } catch {}
    await delay(500)
    await new Promise(resolve => { server.closeAllConnections?.(); server.close(resolve) })
    rmSync(root, { recursive: true, force: true, maxRetries: 5 })
  }
})


const LICH_SU_KEYS = ['trangThai', 'lyDo', 'dungChung', 'soNhomCan', 'soNhomXong', 'soLuot', 'tinDaNhan', 'tinVuotMuc', 'tinBoDoDay', 'baoCaoCho', 'coImei', 'coMaTrongKho', 'coDiaChiLichSu']

// AC2, AC2b, AC3, AC8: ba nhóm (A 120 tin, B 30 tin chưa có tên, C ẩn), hỏi từng nhóm với giấy phép CRM, trần 100, ghép lại không hỏi thêm.
test('Chromium 1.4.0: lịch sử theo nhóm, hai trang, trần 100, khoảng cách 15 giây, riêng tư, ghép lại không hỏi thêm', { timeout: 420000 }, async t => {
  const w = await createWorld()
  try {
    const { crm, zalo } = w
    zalo.groups['1001'] = makeGroupHistory('1001', 120)
    zalo.groups['1002'] = makeGroupHistory('1002', 30)
    zalo.groups['1003'] = makeGroupHistory('1003', 40)
    zalo.names['1002'] = 'Nhóm B thật'
    zalo.groupInfo['1002'] = { totalMember: 57, creatorId: '88800011', adminIds: [], hasMoreMember: 0, setting: { lockViewMember: 1 }, memVerList: ['88800011_0', '88800022_1'], currentMems: [{ id: '88800022', dName: 'Người Im Lặng' }] }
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
    for (let i = 1; i < calls.length; i++) assert.ok(calls[i].at - calls[i - 1].at >= 15000, `hai lời gọi Zalo cách nhau ${calls[i].at - calls[i - 1].at} ms (< 15 giây)`)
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
    // 1.9.8: báo cáo có số đo thành viên của nhóm vừa hỏi tên (vẫn đúng bốn lời gọi ở trên); mã và tên thành viên không rời trang.
    assert.deepEqual(report.dongBo.thanhVien, [{ tong: 57, trongMemVer: 2, trongCurrent: 1, conThem: false, khoaXem: true, laQuanTri: false }])
    for (const [name, text] of Object.entries(where)) assert.doesNotMatch(text, /888000|Người Im Lặng/, `thành viên lọt vào ${name}`)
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

// ── Dựng nhanh: n nhóm đã chọn và được CRM xác nhận ───────────────────────────────────────────────────
const setupGroups = async ({ ids = ['1001'], counts = {}, named = ids, world = {} } = {}) => {
  const w = await createWorld(world)
  const { zalo, crm } = w
  zalo.groupNames = Object.fromEntries(named.map(id => [id, `Nhóm ${id}`]))
  for (const id of ids) zalo.groups[id] = makeGroupHistory(id, counts[id] ?? 30)
  await w.launch()
  await w.pair()
  await w.touchGroups(ids)
  await w.waitFor(async () => (await w.state()).chats.filter(c => c.selected).length === ids.length && crm.channel('my-work-uid').chats.length === ids.length, 'các nhóm chưa được CRM xác nhận')
  return w
}
const haltOf = w => w.crm.channel('my-work-uid')
const quietFor = async (w, ticks = 5) => { const before = w.zalo.active().length; const grants = w.crm.grants.length; await w.alarmTicks(ticks); await sleep(1500); assert.equal(w.zalo.active().length, before, 'dừng an toàn mà vẫn phát HTTP'); assert.equal(w.crm.grants.length, grants, 'dừng an toàn mà vẫn xin giấy phép') }

// AC4: mỗi tình huống dẫn tới dừng an toàn, 0 lần phát thêm; gỡ dừng chạy tiếp; popup cũ không gỡ nhầm lần dừng mới.
for (const mode of [
  { name: 'error_code 604 ngoài', set: z => { z.cloudMode = 'outer-error' }, halt: 'loi-zalo-604', outcome: 'zalo-error' },
  { name: 'error 604 trong payload', set: z => { z.cloudMode = 'inner-error' }, halt: 'loi-zalo-604', outcome: 'zalo-error' },
  { name: 'giải mã hỏng sau khi phát', set: z => { z.cloudMode = 'garbage' }, halt: 'khong-ro-ket-qua', outcome: 'unknown' },
  { name: 'Zalo treo quá 15 giây (loi-mang)', set: z => { z.cloudDelay = 17000 }, halt: 'khong-ro-ket-qua', outcome: 'unknown' },
  { name: 'bản ghi thiếu msgId (sai-du-lieu)', set: z => { z.cloudMode = 'bad-record' }, halt: 'khong-ro-ket-qua', outcome: 'unknown' },
  { name: '307 chuyển hướng (redirect error)', set: z => { z.cloudMode = 'redirect' }, halt: 'khong-ro-ket-qua', outcome: 'unknown', redirect: true },
]) {
  test(`Chromium 1.4.0: dừng an toàn khi ${mode.name}`, { timeout: 120000 }, async () => {
    const w = await setupGroups({ ids: ['1001', '1002'] })
    try {
      const { zalo, crm } = w
      mode.set(zalo)
      await w.setStore({ setup: { 'my-work-uid': { status: 'done', groups: ['1001', '1002'], startedAt: Date.now(), syncedAt: Date.now() } } })
      await w.startHistory()
      await w.waitFor(() => haltOf(w).haltReason, 'CRM không ghi dừng an toàn', 60000)
      assert.equal(haltOf(w).haltReason, mode.halt)
      assert.deepEqual(crm.results.map(r => r.outcome), [mode.outcome])
      await w.waitFor(async () => (await w.store('activeHalt'))?.reason === mode.halt, 'tiện ích không có activeHalt')
      assert.equal((await w.store('activeRun')), null)
      const first = zalo.cloud()
      assert.equal(first.length, 1, 'đúng một request HTTP cho một giấy phép')
      if (mode.redirect) assert.equal(zalo.requests.filter(r => r.kind === 'redirect-target').length, 0, 'không đi theo chuyển hướng')
      await quietFor(w)
      const report = await w.report()
      assert.equal(report.lichSu.dungChung, true)
      assert.equal(report.lichSu.lyDo, mode.halt)
      // Gỡ dừng đúng link + haltSeq: chạy tiếp (sau khoảng cách 30 giây).
      const halt = (await w.state()).halt
      assert.ok(Number.isSafeInteger(halt.haltSeq))
      zalo.cloudMode = 'ok'; zalo.cloudDelay = 0
      const cleared = await w.run(w.popup, `chrome.runtime.sendMessage({type:'halt-clear',link:${JSON.stringify(halt.link)},haltSeq:${halt.haltSeq}}).then(JSON.stringify)`)
      assert.deepEqual(JSON.parse(cleared), { ok: true })
      assert.equal(haltOf(w).haltReason, null); assert.equal(await w.store('activeHalt'), null)
      if (mode.name.startsWith('error_code')) { await w.setStore({ history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } }); await w.waitFor(() => zalo.cloud().length >= 2, 'gỡ dừng mà không chạy tiếp', 70000) }
    } finally { await w.close() }
  })
}

test('Chromium 1.4.0: dừng an toàn khi getmg-v2 trả -69 hoặc 307, lịch sử cũng không phát (AC4, AC7)', { timeout: 120000 }, async () => {
  for (const mode of ['error', 'redirect']) {
    // Set the failure mode before pairing can trigger the automatic name lookup.
    const w = await createWorld()
    try {
      const { zalo, crm } = w
      zalo.namesMode = mode
      zalo.groupNames = { 1001: 'Nhóm 1001' } // 1002 chưa có tên
      zalo.groups['1001'] = makeGroupHistory('1001', 30)
      zalo.groups['1002'] = makeGroupHistory('1002', 30)
      await w.launch(); await w.pair(); await w.touchGroups(['1001', '1002'])
      await w.waitFor(() => crm.channel('my-work-uid').chats.length === 2, 'CRM chưa xác nhận hai nhóm')
      await w.startHistory()
      await w.waitFor(() => crm.channel('my-work-uid').haltReason, 'CRM không ghi dừng', 60000)
      assert.equal(crm.channel('my-work-uid').haltReason, mode === 'error' ? 'loi-zalo--69' : 'khong-ro-ket-qua')
      assert.equal(crm.results.length, 1, 'một kết quả cho giấy phép getmg-v2')
      assert.equal(crm.results[0].outcome, mode === 'error' ? 'zalo-error' : 'unknown')
      if (mode === 'error') assert.equal(crm.results[0].errorCode, -69, 'giữ nguyên mã lỗi Zalo trong outcome gửi CRM')
      assert.deepEqual(zalo.active().map(r => r.kind), ['names'], 'chỉ một lời gọi tên nhóm, lịch sử không phát')
      if (mode === 'redirect') assert.equal(zalo.requests.filter(r => r.kind === 'redirect-target').length, 0)
      await quietFor(w)
    } finally { await w.close() }
  }
})

test('Chromium 1.4.0: phần nền chết ở pha sending thì dừng an toàn; mất phản hồi result thì lấy haltSeq qua state (AC4)', { timeout: 120000 }, async () => {
  const w = await setupGroups({ ids: ['1001', '1002'] })
  try {
    const { zalo, crm } = w
    zalo.cloudDelay = 6000
    await w.startHistory()
    await w.waitFor(() => zalo.cloud().length === 1, 'chưa phát', 40000)
    assert.equal((await w.store('activeRun')).phase, 'sending')
    await w.restartWorker() // chết lúc đang chờ kết quả
    crm.dropResultResponse = true // CRM ghi kết quả nhưng phản hồi bị mất
    await w.waitFor(() => haltOf(w).haltReason === 'khong-ro-ket-qua', 'thức dậy ở sending mà không dừng', 40000)
    assert.deepEqual(crm.results.map(r => r.outcome), ['unknown'])
    crm.dropResultResponse = false
    await w.waitFor(async () => (await w.store('activeHalt'))?.reason === 'khong-ro-ket-qua', 'không có activeHalt')
    await w.alarmTicks(3)
    await w.waitFor(async () => Number.isSafeInteger((await w.store('activeHalt'))?.haltSeq), 'không lấy được haltSeq qua state')
    assert.equal((await w.store('activeHalt')).haltSeq, haltOf(w).haltSeq)
    assert.equal((await w.store('activeRun')), null)
    await w.waitFor(async () => ((await w.store('pendingReports')) || []).length === 0, 'báo cáo chờ phải được gửi lại')
    await quietFor(w)
    assert.equal(zalo.cloud().length, 1)
  } finally { await w.close() }
})

test('Chromium 1.4.0: gỡ dừng đúng lần dừng; popup cũ, link lạ và "Tiếp tục" khi không dừng không gỡ nhầm (AC4)', { timeout: 90000 }, async () => {
  const w = await setupGroups({ ids: ['1001'] })
  try {
    const { zalo, crm } = w
    const ch = haltOf(w)
    // Dựng dừng lần 7 ở CRM và ở máy, rồi CRM sang lần 8.
    const current = await w.run(w.sw, 'load().then(s => linkOf(s))')
    ch.haltReason = 'khong-ro-ket-qua'; ch.haltSeq = 7
    await w.setStore({ activeHalt: { link: current, reason: 'khong-ro-ket-qua', haltSeq: 7 }, history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
    ch.haltSeq = 8
    assert.equal((await w.state()).halt.haltSeq, 7)
    const send = (link, haltSeq) => w.run(w.popup, `chrome.runtime.sendMessage({type:'halt-clear',link:${JSON.stringify(link)},haltSeq:${haltSeq}}).then(JSON.stringify)`).then(JSON.parse)
    assert.equal((await send(current, 7)).ok, false) // CRM trả dung-moi, máy chuyển sang lần 8
    assert.equal(crm.clears.length, 1)
    assert.equal((await w.store('activeHalt')).haltSeq, 8)
    assert.equal((await send(current, 7)).ok, false) // popup cũ: không tới CRM
    assert.equal(crm.clears.length, 1, 'nút cũ không được gọi CRM')
    assert.equal((await send('http://khac|my-work-uid|0000', 8)).ok, false)
    assert.equal(crm.clears.length, 1)
    assert.equal(ch.haltReason, 'khong-ro-ket-qua')
    assert.deepEqual(await w.run(w.popup, "chrome.runtime.sendMessage({type:'history-resume'}).then(JSON.stringify)").then(JSON.parse), { ok: false, reason: 'dang-dung' })
    await quietFor(w)
    assert.deepEqual(await send(current, 8), { ok: true })
    assert.equal(crm.clears.length, 2); assert.equal(await w.store('activeHalt'), null)
    // Không có dừng: "Tiếp tục" không gọi halt/clear.
    await w.run(w.popup, "chrome.runtime.sendMessage({type:'history-resume'}).then(JSON.stringify)")
    assert.equal(crm.clears.length, 2)
  } finally { await w.close() }
})

// AC5a và một phần AC6: hạn phát, đồng hồ tường lùi, lệnh kiểu 1.3, tab thứ hai. Lệnh gửi thẳng tới cầu nối của tab, không qua CRM: server Zalo giả phải ghi 0 request.
test('Chromium 1.4.0: hook từ chối khi hết hạn, đồng hồ lùi, lệnh thiếu nonce hoặc kiểu 1.3, tab thứ hai (AC5a, AC6)', { timeout: 120000 }, async () => {
  const w = await setupGroups({ ids: ['1001'] })
  try {
    const { zalo } = w
    const tabId = await w.run(w.sw, "chrome.tabs.query({}).then(t=>t.find(x=>x.url?.startsWith('http://127.0.0.1:'+" + zalo.port + "))?.id)")
    const tab = message => w.run(w.sw, `chrome.tabs.sendMessage(${tabId}, ${JSON.stringify(message)}).then(JSON.stringify)`).then(JSON.parse)
    // Hook chỉ giữ một bản chuẩn bị. Lượt danh sách bạn bè hằng ngày của phần nền cũng gửi `prepare`, rơi vào lúc chờ bên dưới thì thay mất
    // bản của bài này: coi như hôm nay đã hỏi, và đợi lượt đang chạy dở xong.
    await w.setStore({ contacts: { uid: 'my-work-uid', triedAt: Date.now(), asked: false, retryAt: 0 } })
    await w.waitFor(async () => !await w.run(w.sw, 'activeBusy'), 'phần nền chưa xong lượt đang chạy')
    const nonce = () => crypto.randomUUID()
    const prepare = n => tab({ type: 'prepare', task: 'group-history', nonce: n, uid: 'my-work-uid', groupId: '1001', cursor: null, isOld: 0 })
    // Sẵn sàng thì prepare trả san-sang (chưa phát gì).
    let n = nonce(); let reply = await prepare(n)
    assert.deepEqual([reply.phase, reply.reason], ['truoc-phat', 'san-sang'])
    // 1. fire bị giữ lâu hơn hạn.
    await sleep(3500)
    reply = await tab({ type: 'fire', nonce: n, ttlMs: 2000 }); assert.deepEqual([reply.phase, reply.reason], ['truoc-phat', 'het-han'])
    // 2. đồng hồ tường chỉnh lùi giữa prepare và fire.
    n = nonce(); assert.equal((await prepare(n)).reason, 'san-sang')
    await w.run(w.zaloTab, 'window.__realNow = Date.now; Date.now = () => window.__realNow() - 600000; 1')
    reply = await tab({ type: 'fire', nonce: n, ttlMs: 10000 }); assert.equal(reply.reason, 'het-han')
    await w.run(w.zaloTab, 'Date.now = window.__realNow; 1')
    // 3. nonce lạ / thiếu / lệnh kiểu 1.3 không giấy phép.
    n = nonce(); assert.equal((await prepare(n)).reason, 'san-sang')
    reply = await tab({ type: 'fire', nonce: nonce(), ttlMs: 10000 }); assert.equal(reply.reason, 'khac-ban-chuan-bi')
    assert.equal((await prepare(nonce())).reason, 'san-sang')
    reply = await tab({ type: 'fire', ttlMs: 10000 }); assert.equal(reply.reason, 'sai-lenh')
    reply = await tab({ type: 'request-group-names', ids: ['1001'] }); assert.equal(reply.reason, 'sai-lenh')
    reply = await tab({ type: 'prepare', task: 'group-history', nonce: nonce(), uid: 'my-work-uid', groupId: 'abc;', cursor: null, isOld: 0 }); assert.equal(reply.reason, 'sai-lenh')
    reply = await tab({ type: 'prepare', task: 'group-history', nonce: nonce(), uid: 'my-work-uid', groupId: '1001', cursor: '12x', isOld: 0 }); assert.equal(reply.reason, 'sai-lenh')
    reply = await tab({ type: 'prepare', task: 'group-history', nonce: nonce(), uid: 'my-work-uid', groupId: '1003', cursor: null, isOld: 0 }); assert.equal(reply.reason, 'chat-an')
    reply = await tab({ type: 'prepare', task: 'group-history', nonce: nonce(), uid: 'khac-uid', groupId: '1001', cursor: null, isOld: 0 }); assert.equal(reply.reason, 'khac-tai-khoan')
    // 4. tab Zalo thứ hai: hook của tab đầu nghe hello rồi từ chối ở fire (chờ tới khi hook đã nhận hello, không phụ thuộc thời gian của lệnh).
    n = nonce(); assert.equal((await prepare(n)).reason, 'san-sang')
    const second = await w.openZaloTab()
    await w.waitFor(async () => w.run(w.sw, `chrome.tabs.query({url:${JSON.stringify(`http://127.0.0.1:${zalo.port}/*`)}}).then(async ts=>{const t=ts.find(x=>x.id!==${tabId});if(!t)return false;const p=await chrome.tabs.sendMessage(t.id,{type:'probe'}).catch(()=>null);return p?.hookReady===true})`), 'tab thứ hai chưa nạp cầu nối/hook')
    reply = await tab({ type: 'fire', nonce: n, ttlMs: 10000 }); assert.equal(reply.reason, 'nhieu-tab')
    assert.equal(zalo.active().length, 0, 'không ca nào được phát ra HTTP')
    await w.closeTab(second)
    // 5. dry run giữ nguyên và chỉ trả cờ.
    reply = await tab({ type: 'request-group-names', dryRun: true }); assert.equal(reply.coImei, true); assert.equal(reply.coDiaChiLichSu, true)
    assert.equal(JSON.stringify(reply).includes(SECRETS.imei), false)
  } finally { await w.close() }
})

// AC5, AC6: giữ chỗ bị giữ lại; tạm dừng; tab thứ hai mở trong lúc giữ chỗ; hai tab thì 0 giữ chỗ.
test('Chromium 1.4.0: tạm dừng và tab thứ hai ở pha reserving thì 0 lần phát, có not-sent (AC5, AC6)', { timeout: 150000 }, async () => {
  const w = await setupGroups({ ids: ['1001'] })
  try {
    const { zalo, crm } = w
    const holdReserve = () => { let release; crm.holdReserve = new Promise(r => { release = r }); return () => { crm.holdReserve = null; release() } }
    // a) Tạm dừng ở reserving rồi trả 200: 0 lần phát, not-sent, rồi "Tiếp tục" chạy được.
    let release = holdReserve()
    await w.startHistory()
    await w.waitFor(async () => (await w.store('activeRun'))?.phase === 'reserving', 'không tới reserving')
    await w.run(w.popup, "chrome.runtime.sendMessage({type:'history-pause'}).then(JSON.stringify)")
    release()
    await w.waitFor(async () => (await w.store('activeRun')) === null, 'ô activeRun không được giải phóng sau 200')
    await w.waitFor(() => crm.results.length === 1, 'chưa báo not-sent')
    assert.equal(crm.results[0].outcome, 'not-sent'); assert.equal(zalo.active().length, 0)
    assert.equal((await w.store('history')).status, 'paused')
    await w.run(w.popup, "chrome.runtime.sendMessage({type:'history-resume'}).then(JSON.stringify)")
    await w.waitFor(() => zalo.cloud().length === 1, 'tiếp tục mà không chạy lượt kế', 40000)
    await w.waitFor(() => crm.results.length === 2 && crm.results[1].outcome === 'done', 'lượt kế không xong')
    await w.waitFor(async () => (await w.idb('queue')).length === 0, async () => {
      const snapshot = await w.run(w.sw, `Promise.all([chrome.storage.local.get(['selectedChats','serverChats','selectionPending','retryAt','deviceToken','blocked','pairRestore','activeHalt','nextActiveAt']),chrome.storage.session.get(['hiddenTabs','held']),new Promise(resolve=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const q=r.result.transaction('queue').objectStore('queue').getAll();q.onsuccess=()=>resolve(q.result)}})]).then(([local,session,queue])=>JSON.stringify({local,session,queue:queue.map(({uid,messageId,type,threadId,isGroup,lane,attempts,nextAttempt})=>({uid,messageId,type,threadId,isGroup,lane,attempts,nextAttempt})),dueNow:queue.filter(x=>x.nextAttempt<=Date.now()).length,heldRecallIds:ZaloExtensionCore.heldRecalls(queue).map(x=>x.messageId)}))`)
      return `hàng lịch sử của lượt trước chưa được gửi hết | state=${snapshot}; CRM messages=${JSON.stringify(crm.messages.map(x=>x.messages?.map(m=>({messageId:m.messageId,type:m.type,threadId:m.threadId}))))}; accepted=${JSON.stringify(crm.accepted.map(m=>({messageId:m.messageId,type:m.type,threadId:m.threadId})))}`
    })
    // b) Tab thứ hai mở trong lúc giữ chỗ: Q1 hỏng, not-sent, 0 lần phát thêm; hai tab thì 0 giữ chỗ.
    zalo.groups['1001'] = makeGroupHistory('1001', 30, 9000n) // còn gì để xin: đặt lại nhóm chưa xong
    await w.idbPut('historyGroups', [{ uid: 'my-work-uid', groupId: '1001', calls: 0, cursor: null, isOld: 0, done: false, doneReason: '' }])
    await w.idbPut('historyCount', [{ uid: 'my-work-uid', groupId: '1001', count: 0 }])
    await w.setStore({ nextActiveAt: 0, callLog: { calls: [] }, history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
    const cloudBefore = zalo.cloud().length
    release = holdReserve()
    await w.waitFor(async () => {
      if ((await w.store('activeRun'))?.phase === 'reserving') return true
      await w.run(w.sw, 'runActive().then(()=>1)')
      return (await w.store('activeRun'))?.phase === 'reserving'
    }, 'không tới reserving lần hai sau khoảng cách gọi chủ động đã lên lịch', 90000)
    const second = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, `chrome.tabs.query({url:${JSON.stringify(`http://127.0.0.1:${zalo.port}/*`)}}).then(t=>t.length)`)) >= 2, 'tab thứ hai chưa xuất hiện trong chrome.tabs.query')
    release()
    await w.waitFor(() => crm.results.length === 3, 'chưa báo kết quả lượt ba')
    assert.equal(crm.results[2].outcome, 'not-sent'); assert.equal(zalo.cloud().length, cloudBefore)
    const grants = crm.grants.length
    await w.alarmTicks(5)
    assert.equal(crm.grants.length, grants, 'hai tab thì không giữ chỗ')
    assert.equal(zalo.cloud().length, cloudBefore)
    await w.closeTab(second)
  } finally { await w.close() }
})

// AC7: trang đầu rỗng hợp lệ; mã g123 (CRM) với idTo "123" (cloud); hàng đợi đầy.
test('Chromium 1.4.0: trang rỗng hợp lệ đúng 1 HTTP; CRM g1004 với idTo 1004 vào đúng hội thoại, ngân sách theo mã chuẩn (AC6, AC7)', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm rỗng', 1004: 'Nhóm g' }
    zalo.groups['1001'] = []
    zalo.groups['1004'] = makeGroupHistory('1004', 12)
    await w.launch(); await w.pair()
    await w.touchGroups(['1001', 'g1004']) // CRM giữ mã g1004; cloud sẽ trả idTo "1004"
    await w.waitFor(async () => crm.channel('my-work-uid').chats.length === 2, 'CRM chưa nhận danh sách')
    assert.deepEqual(crm.channel('my-work-uid').chats.map(c => c.threadId).sort(), ['1001', 'g1004'])
    await w.startHistory()
    await w.waitFor(async () => {
      await w.run(w.sw, 'runActive().then(()=>1)')
      return (await w.store('history'))?.status === 'done'
    }, 'lịch sử không xong', 170000)
    await w.alarmTicks(5)
    assert.equal(zalo.cloud().filter(r => r.params.groupId === '1001').length, 1, 'trang rỗng: đúng một HTTP')
    assert.equal(zalo.cloud().filter(r => r.params.groupId === '1004').length, 1)
    assert.equal(zalo.cloud().find(r => r.params.groupId === '1004').params.groupId, '1004', 'params dùng mã chuẩn, không có g')
    const ledger = Object.fromEntries((await w.idb('historyGroups')).map(g => [g.groupId, [g.calls, g.doneReason]]))
    assert.deepEqual(ledger, { 1001: [1, 'het-tin'], 1004: [1, 'het-tin'] })
    assert.equal((await w.idb('historyDone')).length, 2)
    const grantsByNonce = new Map(crm.grants.map(grant => [grant.nonce, grant.kind]))
    const historyResults = crm.results.filter(result => grantsByNonce.get(result.nonce) === 'group-history')
    assert.ok(crm.grants.every(grant => ['group-history', 'group-names'].includes(grant.kind)), `không có giấy phép ngoài hai loại hợp đồng: ${JSON.stringify(crm.grants.map(g=>g.kind))}`)
    assert.deepEqual(crm.results.map(result => result.nonce).sort(), crm.grants.map(grant => grant.nonce).sort(), 'mọi kết quả phải khớp đúng một giấy phép')
    assert.equal(historyResults.length, 2, `hai nhóm lịch sử, mỗi nhóm một giấy phép; grants=${JSON.stringify(crm.grants.map(g=>({kind:g.kind,nonce:g.nonce})))}`)
    assert.deepEqual(historyResults.map(r => r.outcome), ['done', 'done'])
    const namesGrants = crm.grants.filter(grant => grant.kind === 'group-names')
    const namesRequests = zalo.requests.filter(request => request.kind === 'names')
    assert.equal(namesRequests.length, namesGrants.length, `lượt hỏi tên phải khớp request Zalo; grants=${namesGrants.length}, requests=${namesRequests.length}`)
    const mine = crm.accepted.filter(m => /^\d{17}$/.test(m.messageId))
    assert.equal(mine.length, 12); assert.ok(mine.every(m => m.threadId === 'g1004'), 'tin vào đúng hội thoại g1004 của CRM')
    assert.deepEqual(crm.channel('my-work-uid').chats.map(c => c.threadId).sort(), ['1001', 'g1004'], 'SelectedAt không đổi: không PUT lại danh sách khác')
  } finally { await w.close() }
})

const queueTemplate = async w => { const rows = await w.idb('queue'); assert.ok(rows.length >= 1, 'cần một dòng mẫu'); return rows[0] }
const fillQueue = async (w, total) => { const tpl = await queueTemplate(w); const have = (await w.idb('queue')).length; await w.idbPut('queue', Array.from({ length: total - have }, (_, i) => ({ ...tpl, messageId: `q-${Date.now()}-${i}`, createdAt: Date.now() + i, sentAt: tpl.sentAt + i + 1 }))) }
test('Chromium 1.4.0: hàng đợi 1.951 dòng thì không mở lượt; 1.950 dòng + tin thụ động tới giữa chừng thì abort, nhóm kết thúc hang-doi-day (AC7)', { timeout: 180000 }, async () => {
  const w = await setupGroups({ ids: ['1001'], counts: { 1001: 50 }, world: {} })
  try {
    const { zalo, crm } = w
    crm.failMessages = 500 // dòng nằm lại hàng đợi
    await w.touchGroups(['1001'])
    await w.waitFor(async () => (await w.idb('queue')).length >= 1, 'chưa có dòng mẫu')
    await w.waitFor(async () => {
      const state = await w.state()
      return crm.channel('my-work-uid').chats.some(c => c.threadId === '1001') && state.chats.some(c => c.threadId === '1001' && c.selected) && !state.selectionPending
    }, 'CRM chưa xác nhận nhóm lịch sử tại extension')
    await fillQueue(w, 1951)
    await w.startHistory()
    await w.alarmTicks(5)
    assert.equal(crm.grants.length, 0, '1.951 dòng thì không giữ chỗ'); assert.equal(zalo.active().length, 0)
    // Bớt còn 1.950 dòng.
    const rows = await w.idb('queue')
    await w.run(w.popup, `new Promise(res=>{const r=indexedDB.open('zalo-crm-inbox');r.onsuccess=()=>{const tx=r.result.transaction('queue','readwrite');tx.objectStore('queue').delete(${JSON.stringify([rows.at(-1).uid, rows.at(-1).messageId, rows.at(-1).type])});tx.oncomplete=()=>res(1)}})`)
    assert.equal((await w.idb('queue')).length, 1950)
    let releaseCloud
    zalo.holdCloud = new Promise(resolve => { releaseCloud = resolve })
    await w.run(w.sw, 'runActive(); 1')
    await w.waitFor(() => zalo.cloud().length === 1, 'không phát với 1.950 dòng', 30000)
    // Trong lúc HTTP chờ, 60 tin thụ động tới.
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify(Array.from({ length: 60 }, (_, i) => ({ msgId: `passive-overflow-${i}`, uidFrom: 'member-1', idTo: '1001', dName: 'Thành viên', ts: String(Date.now() + i), msgType: 'webchat', content: 'x' })))}); 1`)
    await w.waitFor(async () => (await w.idb('queue')).length === 2010, async () => `60 tin thụ động không vào hàng đợi | queue=${(await w.idb('queue')).length}; queuedPassive=${JSON.stringify((await w.idb('queue')).filter(r=>String(r.messageId).startsWith('passive-overflow-')).length)}; session=${JSON.stringify(await w.allSession())}; doc=${JSON.stringify(await w.store('activeRun'))}; history=${JSON.stringify(await w.store('history'))}`)
    releaseCloud(); zalo.holdCloud = null
    await w.waitFor(async () => (await w.idb('historyDone')).length === 1, 'trang không được chốt', 30000)
    const ledger = (await w.idb('historyGroups'))[0]
    assert.equal(ledger.done, true); assert.equal(ledger.doneReason, 'hang-doi-day')
    assert.equal((await w.idb('queue')).length, 2010, 'mọi dòng cũ còn nguyên, trang bị bỏ')
    assert.equal((await w.idb('queue')).filter(r => r.lane === 'history').length, 0)
    await w.waitFor(() => crm.results.length === 1, 'chưa báo kết quả')
    assert.equal(crm.results[0].outcome, 'done')
    assert.equal((await w.report()).lichSu.tinBoDoDay, 50)
    zalo.cloudDelay = 0; crm.failMessages = 0
    await w.alarmTicks(6)
    assert.equal(zalo.cloud().length, 1, 'nhóm đã kết thúc: 0 HTTP thêm'); assert.equal(crm.grants.length, 1)
  } finally { await w.close() }
})

// AC9, AC9a: storage 1.3 -> di trú: dừng cục bộ, handoff mang haltReason và hadLegacy, CRM chờ LegacyQuietUntil, 0 giấy phép, không tự chạy.
for (const legacy of [
  { name: 'probeRun.phase = listen', seed: { probeRun: { phase: 'listen', tabId: 1, step: 1 }, probe: { status: 'running', step: 1, results: {}, reason: '' } } },
  { name: 'probe dừng vì khong-co-hook', seed: { probe: { status: 'paused', step: 1, results: {}, reason: 'khong-co-hook' } } },
  { name: 'groupNames dừng vì loi-mang', seed: { groupNames: { status: 'paused', reason: 'loi-mang', asks: 1, names: 0 } } },
]) {
  test(`Chromium 1.4.0: di trú từ 1.3 (${legacy.name}) dừng an toàn và bàn giao (AC9, AC9a)`, { timeout: 90000 }, async () => {
    const w = await createWorld()
    try {
      const { zalo, crm } = w
      zalo.groupNames = { 1001: 'A' }; zalo.groups['1001'] = makeGroupHistory('1001', 10)
      await w.launch()
      await w.waitFor(async () => (await w.state()).accountKnown, 'chưa nhận ra tài khoản')
      // Dựng storage của 1.3.0: chưa di trú, có dấu vết 1.3.
      await w.run(w.popup, `chrome.storage.local.remove(['migratedTo','history','groupNames']).then(()=>chrome.storage.local.set(${JSON.stringify({ ...legacy.seed, callLog: { calls: [Date.now() - 3600000] } })})).then(()=>1)`)
      await w.restartWorker()
      await w.waitFor(async () => (await w.store('migratedTo')) === '1.4.0', 'chưa di trú')
      assert.equal(await w.store('probe'), null); assert.equal(await w.store('probeRun'), null); assert.equal(await w.store('nameRun'), null)
      await w.pair()
      await w.touchGroups(['1001'])
      await w.waitFor(async () => {
        const state = await w.state()
        return crm.channel('my-work-uid').chats.some(c => c.threadId === '1001') && state.chats.some(c => c.threadId === '1001' && c.selected) && !state.selectionPending
      }, 'CRM chưa xác nhận nhóm sau bàn giao')
      await w.waitFor(() => crm.handoffBodies.length >= 1, 'không gửi handoff', 20000)
      const body = crm.handoffBodies[0].body
      assert.equal(body.hadLegacy, true)
      assert.match(body.haltReason || '', /^di-tru-[a-z0-9-]{1,30}$/, 'lý do dừng di trú đi kèm handoff')
      await w.waitFor(() => haltOf(w).haltReason?.startsWith('di-tru-'), 'CRM không dừng kênh')
      const halt = await w.store('activeHalt')
      assert.ok(halt?.reason.startsWith('di-tru-'))
      const quietUntil = haltOf(w).quietUntil
      assert.ok(quietUntil > Date.now(), 'CRM phải giữ LegacyQuietUntil ở tương lai')
      await w.setStore({ history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
      await w.alarmTicks(5)
      assert.equal(crm.grants.length, 0); assert.equal(zalo.active().length, 0); assert.equal((await w.store('activeRun')), null)
      assert.equal((await w.store('history')).status, 'running') // không tự dừng ngoài activeHalt; openRun bị chặn bởi activeHalt
      // Sau khi gỡ dừng, CRM vẫn giữ cho tới LegacyQuietUntil (hadLegacy): cho-ban-giao, 0 giấy phép.
      const state = await w.state()
      await w.run(w.popup, `chrome.runtime.sendMessage({type:'halt-clear',link:${JSON.stringify(state.halt.link)},haltSeq:${state.halt.haltSeq}}).then(JSON.stringify)`)
      assert.ok((await w.store('nextActiveAt')) >= quietUntil, 'runner phải chờ tới hết LegacyQuietUntil')
      assert.equal(crm.grants.length, 0, 'trước LegacyQuietUntil không có giấy phép'); assert.equal(zalo.active().length, 0)
      assert.equal((await w.state()).waitHandoff, true)
      // Advance the fake CRM and scheduler together to model the quiet deadline.
      haltOf(w).quietUntil = 0
      await w.setStore({ nextActiveAt: 0 })
      await w.run(w.sw, 'runActive().then(()=>1)')
      await w.waitFor(() => crm.log.some(r => r.path === 'active-calls' && r.method === 'POST'), 'chưa hỏi giấy phép sau khi gỡ dừng', 30000)
      await w.waitFor(() => crm.grants.length === 1, 'runner không tiếp tục sau khi CRM xác nhận hết LegacyQuietUntil', 30000)
      assert.equal((await w.store('waitHandoff')), false)
    } finally { await w.close() }
  })
}

// AC9b: nút "Ngắt" chỉ xoá cục bộ; bằng chứng 1.3 của kênh A không sang kênh B; ghép lại A thì chờ bàn giao tới khi admin thu hồi máy cũ.
test('Chromium 1.4.0: ngắt kênh khi CRM hỏng bàn giao, ghép UID khác rồi ghép lại (AC9b)', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    await w.launch()
    await w.waitFor(async () => (await w.state()).accountKnown, 'chưa nhận ra tài khoản')
    await w.run(w.popup, `chrome.storage.local.remove(['migratedTo','history','groupNames']).then(()=>chrome.storage.local.set(${JSON.stringify({ probeRun: { phase: 'listen', tabId: 1, step: 1 }, callLog: { calls: [Date.now() - 600000] } })})).then(()=>1)`)
    await w.restartWorker()
    await w.waitFor(async () => (await w.store('migratedTo')) === '1.4.0', 'chưa di trú')
    crm.failHandoff = true // mọi lần bàn giao thất bại
    await w.pair()
    const tokenA = [...crm.tokens.keys()][0]
    await w.alarmTicks(2)
    await w.waitFor(() => crm.log.filter(r => r.path === 'active-calls/handoff' && r.method === 'POST').length >= 1, 'handoff lỗi chưa được thử')
    const firstHandoffFailureCount = crm.log.filter(r => r.path === 'active-calls/handoff' && r.method === 'POST').length
    const handoffRetryAt = await w.store('handoffRetryAt')
    assert.ok(handoffRetryAt >= Date.now() + 25000, `handoff lỗi cần backoff bền tối thiểu 30 giây; retryAt=${handoffRetryAt}`)
    for (let i = 0; i < 3; i++) await w.run(w.sw, 'runActive().then(()=>1)')
    await sleep(3500)
    assert.equal(crm.log.filter(r => r.path === 'active-calls/handoff' && r.method === 'POST').length, firstHandoffFailureCount, 'worker wakes không được bỏ qua handoff backoff')
    // Bấm đúng nút "Ngắt" của popup (hai lần, như giao diện đòi).
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.waitFor(async () => !(await w.state()).connected, 'ngắt không xong')
    const chA = crm.channel('my-work-uid')
    assert.equal(chA.devices.get(tokenA).revoked, false, 'máy cũ vẫn chưa bị thu hồi ở CRM'); assert.equal(chA.devices.get(tokenA).handoff, null)
    // Ghép UID B.
    zalo.uid = 'uid-b'; zalo.name = 'Tài khoản B'
    await w.run(w.zaloTab, "window.pushProfile('uid-b','Tài khoản B'); 1")
    await w.waitFor(async () => (await w.state()).accountName === 'Tài khoản B', 'chưa thấy tài khoản B')
    crm.failHandoff = false
    // Zalo serves a fresh /hidden response for each account. The switch invalidates A's snapshot,
    // so model B's distinct response before the one-button connection can pass the hidden gate.
    zalo.hiddenIds = ['2003']
    await w.run(w.zaloTab, "window.pushHidden(['2003']); 1")
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('uid-b'), 'hook chưa báo danh sách ẩn mới cho tài khoản B')
    assert.deepEqual(JSON.parse(await w.run(w.popup, "chrome.storage.session.get('hiddenIds').then(x=>JSON.stringify(x.hiddenIds['uid-b']))")), ['2003'], 'danh sách ẩn mới phải thuộc UID B')
    await w.pair('Tài khoản B')
    await w.waitFor(() => crm.handoffBodies.some(h => h.uid === 'uid-b'), 'B không bàn giao', 20000)
    const forB = crm.handoffBodies.find(h => h.uid === 'uid-b').body
    assert.equal(forB.hadLegacy, false); assert.equal(forB.haltReason, undefined)
    assert.equal(crm.channel('uid-b').haltReason, null); assert.equal(crm.channel('uid-b').quietUntil, 0)
    // Ngắt B, ghép lại A.
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.waitFor(async () => !(await w.state()).connected, 'ngắt B không xong')
    zalo.uid = 'my-work-uid'; zalo.name = 'Tài khoản công việc'
    // Let the account event reach the background before the hidden snapshot. These are separate
    // Zalo responses in production; emitting both synchronously can race the async runtime listener.
    await w.run(w.zaloTab, "window.pushProfile('my-work-uid','Tài khoản công việc'); 1")
    await w.waitFor(async () => (await w.state()).accountName === 'Tài khoản công việc', 'chưa thấy tài khoản A')
    assert.equal((await w.store('history')).uid, 'uid-b', 'khi chưa ghép lại, lịch sử cũ vẫn được gắn với UID B')
    await w.run(w.zaloTab, "window.pushHidden(['1003']); 1")
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('my-work-uid'), 'hook chưa báo lại danh sách ẩn cho tài khoản A')
    await w.pair()
    assert.equal((await w.store('history')).uid, 'my-work-uid', 'ghép lại phải khởi tạo lịch sử cho UID A, không dùng UID B')
    await w.touchGroups(['1001'])
    await w.waitFor(async () => {
      const state = await w.state()
      return crm.channel('my-work-uid').chats.some(c => c.threadId === '1001') && state.chats.some(c => c.threadId === '1001' && c.selected) && !state.selectionPending
    }, 'CRM chưa xác nhận nhóm khi ghép lại A')
    assert.equal(chA.devices.get(tokenA).revoked, false, 'máy cũ vẫn chưa bị admin thu hồi')
    assert.equal(crm.grants.length, 0, 'không có giấy phép khi thiết bị cũ chưa được thu hồi')
    assert.equal(zalo.active().length, 0)
    // Không poll state/handoff liên tục sau khi bàn giao của thiết bị hiện tại đã hoàn tất.
    const handoffCallsAfterDone = crm.log.filter(r => r.path === 'active-calls/handoff' && r.method === 'POST').length
    await sleep(3500)
    assert.equal(crm.log.filter(r => r.path === 'active-calls/handoff' && r.method === 'POST').length, handoffCallsAfterDone)
    // Admin thu hồi máy cũ. GET state phải đồng bộ halt và LegacyQuietUntil
    // trước khi runner xin permit; cả hai đều chặn cục bộ.
    crm.revoke(tokenA)
    assert.equal(chA.haltReason, 'chua-ban-giao'); assert.ok(chA.quietUntil > Date.now())
    const reservePostsBeforeRevoke = crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length
    await w.setStore({ nextActiveAt: 0, callLog: { calls: [] }, activeHalt: null, history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
    await w.run(w.sw, 'runActive().then(()=>1)')
    await w.waitFor(async () => (await w.store('activeHalt'))?.reason === 'chua-ban-giao' && (await w.store('waitHandoff')), 'GET state chưa đồng bộ halt và LegacyQuietUntil')
    assert.equal(crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length, reservePostsBeforeRevoke, 'halt/quietUntil từ state phải chặn trước khi xin permit')
    const stateAfterRevoke = await w.state()
    assert.equal(stateAfterRevoke.halt?.reason, 'chua-ban-giao', 'popup phải hiện dừng an toàn do thu hồi')
    assert.equal(stateAfterRevoke.waitHandoff, true, 'popup phải hiện chờ LegacyQuietUntil')
    assert.ok((await w.store('nextActiveAt')) >= chA.quietUntil, 'state phải giữ runner chờ tới hết LegacyQuietUntil')
    await w.waitFor(async () => (await w.run(w.popup, 'document.querySelector("#halt-status").textContent')).includes('Chờ các máy khác cập nhật'), 'popup không hiện thời gian chờ')
    assert.equal(await w.run(w.popup, 'document.querySelector("#halt-clear-button").hidden'), false, 'popup phải hiện nút Gỡ dừng an toàn')
    await w.run(w.popup, 'document.querySelector("#halt-clear-button").click()', true)
    await w.waitFor(async () => (await w.store('activeHalt')) === null, 'popup không gỡ được dừng theo haltSeq đã học')
    assert.equal(chA.haltReason, null, 'CRM đã gỡ dừng, nhưng LegacyQuietUntil vẫn còn hiệu lực')
    assert.equal((await w.state()).waitHandoff, true, 'popup phải tiếp tục hiện thời gian chờ sau khi gỡ dừng')
    assert.ok((await w.run(w.popup, 'document.querySelector("#halt-status").textContent')).includes('Chờ các máy khác cập nhật'), 'gỡ halt không được ẩn LegacyQuietUntil khỏi popup')
    await w.run(w.sw, 'runActive().then(()=>1)')
    await sleep(500)
    assert.equal(crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length, reservePostsBeforeRevoke, 'runner không xin permit trước LegacyQuietUntil')
    assert.equal(crm.grants.length, 0, 'CRM vẫn giữ chặn an toàn theo LegacyQuietUntil')
    assert.equal(zalo.active().length, 0, 'không gọi Zalo trước khi CRM cho phép')
  } finally { await w.close() }
})

// AC12: reserveCall() thật với envelope 409 của mọi lý do; dữ liệu sai dạng thì không phát.
test('Chromium 1.4.0: mọi phản hồi giữ chỗ không phải 200 hợp lệ thì 0 lần phát (AC12)', { timeout: 120000 }, async () => {
  const w = await setupGroups({ ids: ['1001'] })
  try {
    const { zalo, crm } = w
    const cases = [
      ['cho-ban-giao', 409, { reason: 'cho-ban-giao', retryAfterMs: 300000 }, async w => assert.equal((await w.state()).waitHandoff, true)],
      ['qua-som', 409, { reason: 'qua-som', retryAfterMs: 4000 }, async w => assert.ok((await w.store('nextActiveAt')) > Date.now())],
      ['dang-co-luot', 409, { reason: 'dang-co-luot', retryAfterMs: 4000 }],
      ['het-han-gio', 409, { reason: 'het-han-gio', retryAfterMs: 4000 }],
      ['het-han-ngay', 409, { reason: 'het-han-ngay', retryAfterMs: 4000 }],
      ['da-dung', 409, { reason: 'da-dung' }],
      ['khong-phai-may-chinh', 409, { reason: 'khong-phai-may-chinh' }, async w => assert.equal((await w.store('history')).reason, 'may-khac-dang-chay')],
      ['dung-an-toan', 409, { reason: 'dung-an-toan', haltReason: 'khong-ro-ket-qua', haltSeq: 3 }, async w => assert.equal((await w.store('activeHalt')).haltSeq, 3)],
      ['500', 500, null],
      ['200 thiếu ttlMs', 200, {}],
      ['200 ttlMs quá lớn', 200, { ttlMs: 999999 }],
      ['200 ttlMs là chuỗi', 200, { ttlMs: '10000' }],
    ]
    const clearRunnerWakeups = () => w.run(w.sw, "clearTimeout(activeTimer); activeTimer=null; clearTimeout(activeSoonTimer); activeSoonTimer=null; chrome.alarms.clear('active').then(()=>1)")
    for (const [name, status, data, extra] of cases) {
      // Isolate each response from a delayed timer or alarm left by the previous case.
      await clearRunnerWakeups()
      await w.setStore({ nextActiveAt: 0, callLog: { calls: [] }, activeHalt: null, activeRun: null, pendingReports: [], waitHandoff: false, history: { uid: 'my-work-uid', status: 'running', reason: '', eligibleAt: 0 } })
      crm.forceReserve = { status, data, errorCode: status === 409 ? 'ACTIVE_CALL_X' : null }
      const before = crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length
      await w.waitFor(async () => {
        if (crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length > before) return true
        await w.run(w.sw, 'runActive().then(()=>1)')
        return crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST').length > before
      }, `${name}: không xin giấy phép`, 30000)
      await w.waitFor(async () => (await w.store('activeRun')) === null, `${name}: ô không được giải phóng`, 20000)
      assert.equal(zalo.active().length, 0, `${name}: không được phát HTTP`)
      if (extra) await extra(w)
      assert.equal(crm.grants.length, 0)
    }
  } finally { await w.close() }
})

// AC2b: trang thứ hai vẫn chốt kết quả sau khi nhóm bị ẩn giữa request và response.
test('Chromium 1.4.0: trang hai bị ẩn rồi Zalo trả 604 vẫn chốt zalo-error, không nhận tin trang đó (AC2b, AC6)', { timeout: 120000 }, async () => {
  const w = await setupGroups({ ids: ['1001'], counts: { 1001: 120 } })
  try {
    const { zalo, crm } = w
    zalo.cloudDelay = 1200
    zalo.pageOverride = params => params.globalMsgId === '0' ? null : { error: 604 }
    await w.startHistory()
    await w.waitFor(() => zalo.cloud().length === 2, 'chưa có request trang hai', 90000)
    await w.run(w.zaloTab, "window.pushHidden(['1001']); 1")
    await w.waitFor(() => crm.results.length === 2, 'kết quả của hai giấy phép chưa chốt', 30000)
    assert.deepEqual(crm.results.map(r => r.outcome), ['done', 'zalo-error'])
    assert.equal(crm.channel('my-work-uid').haltReason, 'loi-zalo-604')
    assert.equal(crm.accepted.filter(m => /^\d{17}$/.test(m.messageId)).length, 50, 'chỉ 50 tin trang đầu được nhận')
    const ledger = (await w.idb('historyGroups'))[0]
    assert.equal(ledger.calls, 2)
    assert.equal((await w.store('activeRun')), null)
    await quietFor(w)
    assert.equal(zalo.cloud().length, 2)
  } finally { await w.close() }
})

// Hồ sơ chính chủ (kế hoạch 16/12): chỉ ảnh và trạng thái số đi tới CRM, không chữ số nào rời trang; A→B→A không gửi chéo; CRM cũ (404) và 403 không chặn phần khác.
test('Chromium: hồ sơ chính chủ gửi ảnh và trạng thái số, không lộ chữ số, không gửi chéo tài khoản, lỗi hồ sơ không chặn tin', { timeout: 180000 }, async () => {
  const w = await createWorld()
  const AVATAR_A = 'https://s120-ava-talk.zadn.vn/fake/a.jpg'
  const AVATAR_B = 'https://s240-ava-talk.zadn.vn/fake/b.jpg'
  const FAKE_PHONE = '0912 345 678' // số giả
  const DIGITS = /0?912\s?345\s?678|912345678/
  try {
    const { zalo, crm } = w
    zalo.profileExtra = { avatar: AVATAR_A, phoneNumber: FAKE_PHONE }
    await w.launch()
    await w.run(w.zaloTab, "window.__ev = []; document.addEventListener('crm-zalo-event', e => window.__ev.push(String(e.detail))); 1")
    await w.pair()
    await w.waitFor(() => crm.profiles.length >= 1, 'chưa gửi hồ sơ sau khi ghép', 20000)
    const first = crm.profiles[0]
    assert.equal(first.uid, 'my-work-uid')
    assert.deepEqual([first.body.zaloUserId, first.body.avatar.url, first.body.phone.status], ['my-work-uid', AVATAR_A, 'unverified']) // 'full' chưa có đường truyền riêng
    assert.ok(Number.isSafeInteger(first.body.avatar.observedAt) && Number.isSafeInteger(first.body.phone.observedAt))
    await w.waitFor(async () => (await w.store('profilePending')) === null, 'bản chờ chưa được xoá sau khi CRM nhận')

    // Đổi số thành dạng che: một PUT mới với 'hidden', ảnh giữ nguyên.
    await w.run(w.zaloTab, `window.pushProfile('my-work-uid', 'Tài khoản công việc', { phoneNumber: '091****678' }); 1`)
    await w.waitFor(() => crm.profiles.some(p => p.body.phone?.status === 'hidden'), 'chưa gửi trạng thái số đã ẩn')

    // Sang tài khoản B trên cùng tab: không gửi gì của B cho liên kết A.
    const beforeB = crm.profiles.length
    await w.run(w.zaloTab, `window.pushProfile('uid-b', 'Tài khoản B', { avatar: '${AVATAR_B}', phoneNumber: '0987 654 321' }); 1`)
    await w.waitFor(async () => (await w.store('observed'))?.uid === 'uid-b', 'chưa thấy tài khoản B')
    await w.run(w.sw, 'tick().then(()=>1)')
    await sleep(1500)
    assert.equal(crm.profiles.length, beforeB, 'không được gửi hồ sơ khi tài khoản đang mở khác tài khoản đã ghép')
    // Quay lại A: chỉ hồ sơ A mới đọc được gửi, không mang ảnh của B.
    await w.run(w.zaloTab, `window.pushProfile('my-work-uid', 'Tài khoản công việc', { avatar: '${AVATAR_A}', phoneNumber: '' }); 1`)
    await w.waitFor(() => crm.profiles.some(p => p.body.phone?.status === 'missing'), 'chưa gửi hồ sơ A sau khi quay lại')
    assert.ok(crm.profiles.every(p => p.uid === 'my-work-uid' && p.body.zaloUserId === 'my-work-uid' && !p.raw.includes(AVATAR_B)), 'hồ sơ B bị gửi chéo')

    // CRM cũ chưa có PUT profile (404): nghỉ, không khoá tiện ích, tin vẫn đi.
    crm.profileStatus = 404
    const before404 = crm.profiles.length
    await w.run(w.zaloTab, `window.pushProfile('my-work-uid', 'Tài khoản công việc', { phoneNumber: '091****678' }); 1`)
    await w.waitFor(async () => (await w.store('profileUnsupported'))?.until > Date.now(), 'không ghi nhận CRM chưa hỗ trợ')
    assert.equal(crm.profiles.length, before404 + 1)
    await w.run(w.zaloTab, `window.pushProfile('my-work-uid', 'Tài khoản công việc', { phoneNumber: '' }); 1`)
    await w.run(w.sw, 'tick().then(()=>1)')
    await sleep(1500)
    assert.equal(crm.profiles.length, before404 + 1, 'đang nghỉ 24 giờ thì không gọi lại')
    // 403: bỏ bản chờ, không đặt blocked như các lời gọi khác.
    crm.profileStatus = 403
    await w.setStore({ profileUnsupported: null })
    await w.run(w.zaloTab, `window.pushProfile('my-work-uid', 'Tài khoản công việc', { phoneNumber: '091****678' }); 1`)
    await w.waitFor(() => crm.profiles.length > before404 + 1, 'chưa thử gửi lại sau khi hết nghỉ')
    await w.waitFor(async () => (await w.store('profilePending')) === null, '403 phải bỏ bản chờ')
    assert.notEqual(await w.store('blocked'), true, 'lỗi hồ sơ không được khoá tiện ích')
    // Sau khi đổi tài khoản, tin chờ danh sách chat ẩn của A như mọi khi (hành vi có sẵn, không liên quan hồ sơ).
    await w.run(w.zaloTab, "window.pushHidden(['1003']); 1")
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('my-work-uid'), 'chưa nhận lại danh sách ẩn của A')
    const messagesBefore = crm.messages.length
    await w.touchGroups(['1001'])
    await w.waitFor(() => crm.messages.length > messagesBefore, 'tin không đi sau lỗi hồ sơ', 20000)

    // Không chữ số nào của số giả rời trang: sự kiện DOM, storage, session, mọi thân gửi CRM.
    await w.run(w.zaloTab, "document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ id: 'r1', kind: 'replay' }) })); 1")
    await sleep(300)
    const domEvents = JSON.parse(await w.run(w.zaloTab, 'JSON.stringify(window.__ev)'))
    assert.ok(domEvents.some(e => e.includes('"kind":"profile"')), 'không thấy sự kiện profile')
    const everything = [...domEvents, await w.allStorage(), await w.allSession(), JSON.stringify(crm.log), JSON.stringify(crm.profiles.map(p => p.raw))].join('\n')
    assert.doesNotMatch(everything, DIGITS)
    assert.doesNotMatch(everything, /0987\s?654\s?321|987654321/)
    for (const secret of secretMarkers()) assert.ok(!everything.includes(secret), 'lộ bí mật phiên')
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — tin Zalo Web tải trước khi ghép lên CRM ngay sau khi ghép, chat ẩn không lọt, không trùng, không gọi thêm Zalo; tin mới về trong vài giây; báo cáo đo', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1002: 'Nhóm B', 1003: 'Nhóm ẩn' } // 1003 là chat ẩn (zalo.hiddenIds)
    await w.launch()
    await loggedIn(w) // tin tới trước khi biết UID đăng nhập không được hook giữ để phát lại
    // Kho IndexedDB giả của trang: công cụ đo chỉ được đếm dòng, không đọc nội dung.
    await w.run(w.zaloTab, "new Promise(r=>{const q=indexedDB.open('zdb_1234567890');q.onupgradeneeded=()=>{const s=q.result.createObjectStore('conversations');s.put({secret:'noi-dung-kho'},'a');s.put({secret:'noi-dung-kho'},'b')};q.onsuccess=()=>{q.result.close();r(1)}})")
    // Trước khi ghép: Zalo Web tự tải tin của ba nhóm (một nhóm ẩn) và một chat cá nhân.
    const now = Date.now()
    const g = (id, n) => ({ msgId: `${id}000000${n}`, uidFrom: 'member-1', idTo: String(id), dName: 'Thành viên', ts: String(now - 3600000 + n), msgType: 'webchat', content: `truoc-ghep-${id}-${n}` })
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([g(1001, 1), g(1001, 2), g(1002, 1), g(1003, 1)])}); 1`)
    await w.run(w.zaloTab, `JSON.parse(${JSON.stringify(JSON.stringify({ data: { msgs: [{ msgId: '77000001', uidFrom: 'peer-7', idTo: '0', dName: 'Khách Bảy', ts: String(now - 1800000), msgType: 'webchat', content: 'truoc-ghep-ca-nhan' }] } }))}); 1`)
    await sleep(800)
    assert.equal(crm.messages.length, 0, 'chưa ghép thì không gửi gì')

    await w.pair()
    const pairedAt = Date.now()
    const want = ['10010000001', '10010000002', '10020000001', '77000001']
    await w.waitFor(() => want.every(id => crm.accepted.some(m => m.messageId === id)), () => `tin tải trước khi ghép chưa lên CRM: ${JSON.stringify(crm.accepted.map(m => m.messageId))}`, 20000)
    const firstAt = Date.now() - pairedAt
    assert.ok(firstAt < 15000, `quá chậm: ${firstAt} ms sau khi ghép`)
    // Chat ẩn không lọt: không tin, không mã trong danh sách chat, không nội dung ở bất kỳ request nào.
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'))
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.deepEqual(new Set(crm.channel('my-work-uid').chats.map(c => c.threadId)), new Set(['1001', '1002', 'peer-7']))
    assert.equal(crm.channel('my-work-uid').chats.find(c => c.threadId === '1002').name, 'Nhóm B')
    assert.equal(crm.channel('my-work-uid').chats.find(c => c.threadId === 'peer-7').name, 'Khách Bảy')
    // Không gửi trùng: mỗi tin chỉ một lần trong mọi POST messages.
    const posted = crm.messages.flatMap(b => b.messages.map(m => m.messageId))
    for (const id of want) assert.equal(posted.filter(x => x === id).length, 1, `tin ${id} gửi ${posted.filter(x => x === id).length} lần`)
    // Không thêm lời gọi nào tới Zalo (lịch sử nhóm chỉ được chạy sau 120 giây, tên nhóm đã có sẵn).
    assert.deepEqual(zalo.active(), [])

    // Phần nền ngủ dậy (replay thường) thì không phát lại tin lần nữa.
    // Chờ hàng đợi được xác nhận hết trước khi ngủ: nếu worker chết giữa lúc CRM đã nhận POST và lúc xoá dòng khỏi hàng đợi thì tin gửi lại
    // (at-least-once, như mọi lần gửi từ trước 1.5.1; CRM bỏ trùng). Đo được: CRM nhận POST trước khi hàng đợi trống vài mili giây.
    await w.waitFor(async () => (await w.idb('queue')).length === 0, 'hàng đợi chưa được xác nhận hết', 15000)
    await w.restartWorker()
    await sleep(2000)
    assert.equal(crm.messages.flatMap(b => b.messages).length, posted.length, 'phát lại tin khi phần nền ngủ dậy')

    // Đường tin mới: đã kết nối thì tin mới về CRM trong vài giây.
    const sentAt = Date.now()
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([{ ...g(1002, 9), ts: String(sentAt) }])}); 1`)
    await w.waitFor(() => crm.accepted.some(m => m.messageId === '10020000009'), 'tin mới không về CRM', 10000)
    const live = Date.now() - sentAt
    assert.ok(live < 5000, `tin mới về sau ${live} ms`)

    // Báo cáo kỹ thuật: mốc thời gian, dạng gói, kho của trang; không mã, nội dung hay khoá.
    const report = await w.report()
    const d = report.dongBo
    assert.ok(Number.isSafeInteger(d.tinDauSauGhepGiay) && d.tinDauSauGhepGiay <= 15, JSON.stringify(d))
    assert.ok(Number.isSafeInteger(d.chatDauSauGhepGiay), JSON.stringify(d))
    assert.ok(d.choDanhSachAnMs.length >= 1 && d.choDanhSachAnMs.every(Number.isSafeInteger))
    assert.ok(d.treTinMoi.soLan >= 1 && d.treTinMoi.lonNhatMs < 60000, JSON.stringify(d.treTinMoi))
    assert.ok(d.hinhGoi.some(r => r.nguon === 'json' && r.dang.includes('threads[{is_group,thread_id}]')), JSON.stringify(d.hinhGoi))
    assert.ok(d.hinhGoi.some(r => r.nguon === 'json' && r.dang.includes('gridInfoMap:map{name,totalMember}')), JSON.stringify(d.hinhGoi))
    assert.deepEqual(d.khoTrang, [{ name: 'zdb_#', stores: [{ name: 'conversations', count: 2 }] }])
    const text = JSON.stringify(report)
    for (const secret of [...secretMarkers(), '1003', '1001', 'peer-7', 'truoc-ghep', 'Khách Bảy', 'Nhóm', 'noi-dung-kho', 'my-work-uid']) assert.ok(!text.includes(secret), `báo cáo lộ ${secret}`)
  } finally { await w.close() }
})

test('Chromium: 1.5.3 — banGhiKho chỉ dạng bản ghi (không tên/số/nội dung), DB không đổi; mẫu chờ danh sách ẩn chỉ ghi lần đầu; taiLaiAnCham chỉ tăng khi tải lại vì chờ ẩn thành công; báo cáo không thêm lời gọi Zalo/CRM', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1003: 'Nhóm ẩn' }
    await w.launch()
    await loggedIn(w)
    // Kho IndexedDB giả: bản ghi chứa tên người, số điện thoại, nội dung tin.
    await w.run(w.zaloTab, `new Promise(r=>{const q=indexedDB.open('zdb_1234567890');q.onupgradeneeded=()=>{const d=q.result
      const c=d.createObjectStore('conversation',{keyPath:'userId'});c.createIndex('byName','displayName')
      c.put({userId:'u-0912345678',displayName:'Nguyễn Mai Lan',avatar:'a',lastMessage:{text:'bí-mật-1'},zzTuyChinh:1});c.put({userId:'u-0987654321',displayName:'Trần Tuấn Anh',avatar:'b',lastMessage:{text:'bí-mật-2'},zzKhac:2})
      const m=d.createObjectStore('message',{autoIncrement:true});m.put({msgId:'7316203948576204123',content:'nội dung tin thật',uidFrom:'0912345678',ts:'1'});m.put({msgId:'7316203948576204124',content:'tin hai',uidFrom:'0987654321',ts:'2'})
      d.createObjectStore('cache').put({secret:'khong-doc'},'k')};q.onsuccess=()=>{q.result.close();r(1)}})`)
    await w.pair()
    await w.waitFor(async () => ((await w.report()).dongBo.choDanhSachAnMs || []).length >= 1, 'chưa có mẫu chờ danh sách ẩn', 30000)
    const idbState = () => w.run(w.zaloTab, `new Promise(r=>{const q=indexedDB.open('zdb_1234567890');q.onsuccess=()=>{const d=q.result;const tx=d.transaction(['conversation','message'],'readonly');const out={version:d.version,names:[...d.objectStoreNames]};let n=0;for(const s of ['conversation','message']){const a=tx.objectStore(s).count();a.onsuccess=()=>{out[s]=a.result;if(++n===2){d.close();r(JSON.stringify(out))}}}}})`)
    const report = await w.report()
    const d = report.dongBo
    assert.equal(await idbState(), JSON.stringify({ version: 1, names: ['cache', 'conversation', 'message'], conversation: 2, message: 2 }), 'DB của trang không đổi')
    const kho = Object.fromEntries(d.banGhiKho.map(row => [row.kho, row]))
    assert.deepEqual(Object.keys(kho).sort(), ['conversation', 'message'], JSON.stringify(d.banGhiKho))
    assert.equal(d.banGhiKhoKhac, 0)
    // conversation: keyPath userId, index displayName, và avatar/lastMessage (≥2 mẫu, ≥3 khoá từ điển) xác minh; zz… là `?` (mỗi mẫu một khoá)
    assert.deepEqual(kho.conversation, { kho: 'conversation', dang: '{avatar,displayName,lastMessage{},userId,?}', n: 2 })
    assert.deepEqual(kho.message, { kho: 'message', dang: '{content,msgId,uidFrom,?}', n: 2 })
    assert.ok(d.banGhiKho.every(row => Object.keys(row).sort().join() === 'dang,kho,n'))
    // Mẫu chờ danh sách ẩn: một mẫu cho mỗi (tài liệu, UID), tách theo hook/đăng nhập, không lớn hơn mốc từ lúc tải trang.
    for (const key of ['choAnSauHookMs', 'choAnSauDangNhapMs', 'choDanhSachAnMs']) assert.ok(d[key].length >= 1 && d[key].every(Number.isSafeInteger), `${key}: ${JSON.stringify(d[key])}`)
    assert.ok(d.choAnSauHookMs[0] <= d.choDanhSachAnMs[0] && d.choAnSauDangNhapMs[0] <= d.choAnSauHookMs[0] + 1, JSON.stringify([d.choAnSauHookMs, d.choAnSauDangNhapMs, d.choDanhSachAnMs]))
    const first = [d.choAnSauHookMs.length, d.choAnSauDangNhapMs.length, d.choDanhSachAnMs.length]
    // Phát lại hidden (announce) không ghi thêm mẫu.
    await w.run(w.zaloTab, "document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ id: 'r1', kind: 'replay' }) })); 1")
    await w.run(w.zaloTab, "window.pushHidden(['1003']); 1")
    await sleep(800)
    const again = (await w.report()).dongBo
    assert.deepEqual([again.choAnSauHookMs.length, again.choAnSauDangNhapMs.length, again.choDanhSachAnMs.length], first, 'phát lại hidden không được thêm mẫu')
    // taiLaiAnCham: chỉ tăng khi hành động tải lại do chờ ẩn (why:'hidden') VÀ tab.reload thành công.
    assert.equal(again.taiLaiAnCham, 0)
    const tabId = Number(await w.run(w.sw, "(async () => { const tabs = await chrome.tabs.query({}); return tabs.find(t => /127\\.0\\.0\\.1/.test(t.url || '') && !/chrome-extension/.test(t.url))?.id })()"))
    assert.ok(tabId > 0, 'không tìm thấy tab Zalo giả')
    await w.run(w.sw, `runAction({ type: 'reload-zalo', tabId: 999999, why: 'hidden' }, {}).then(() => 1)`) // tải lại thất bại
    await w.run(w.sw, `runAction({ type: 'reload-zalo', tabId: ${tabId} }, {}).then(() => 1)`) // nhánh khác (tab mở trước khi cài): không tính
    assert.equal((await w.report()).dongBo.taiLaiAnCham, 0, 'thất bại hoặc nhánh khác không được tăng')
    await w.run(w.sw, `runAction({ type: 'reload-zalo', tabId: ${tabId}, why: 'hidden' }, {}).then(() => 1)`)
    await w.waitFor(async () => (await w.report()).dongBo.taiLaiAnCham === 1, 'tải lại do chờ ẩn chưa được đếm', 20000)
    // Báo cáo không thêm lời gọi Zalo giả và không có PUT/POST mới lên CRM giả.
    await sleep(1500)
    const crmBefore = crm.log.length
    const activeBefore = JSON.stringify(zalo.active())
    const logged = await w.report()
    await w.report()
    assert.equal(crm.log.length, crmBefore, 'báo cáo gửi thêm gì lên CRM')
    assert.equal(JSON.stringify(zalo.active()), activeBefore)
    const text = JSON.stringify(logged)
    for (const secret of [...secretMarkers(), 'Mai Lan', 'Tuấn Anh', '0912345678', '0987654321', 'bí-mật', 'nội dung tin', 'tin hai', '7316203948576204123', 'khong-doc', 'zzTuyChinh', 'zzKhac', 'byName', 'my-work-uid']) assert.ok(!text.includes(secret), `báo cáo lộ ${secret}`)
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — lần phát lại đầu sau khi ghép bị từ chối vẫn thử lại, tin tải trước lên CRM trong 15 giây, mỗi tin một lần, chat ẩn không lọt', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1003: 'Nhóm ẩn' } // 1003 là chat ẩn (zalo.hiddenIds)
    await w.launch()
    await loggedIn(w) // tin tới trước khi biết UID đăng nhập không được hook giữ để phát lại
    const now = Date.now()
    const g = (id, n) => ({ msgId: `${id}000000${n}`, uidFrom: 'member-1', idTo: String(id), dName: 'Thành viên', ts: String(now - 3600000 + n), msgType: 'webchat', content: `truoc-ghep-${id}-${n}` })
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([g(1001, 1), g(1001, 2), g(1003, 1)])}); 1`)
    await sleep(800)
    assert.equal(crm.messages.length, 0, 'chưa ghép thì không gửi gì')
    // Trong phần nền: từ chối lần gửi đầu tiên có messages:true tới tab (giả lập tab chưa nhận được lệnh), các lần sau chạy bản gốc.
    await w.run(w.sw, `(() => { const orig = chrome.tabs.sendMessage.bind(chrome.tabs); globalThis.__rejected = 0; chrome.tabs.sendMessage = (...args) => { if (args[1]?.messages === true && globalThis.__rejected === 0) { globalThis.__rejected = 1; return Promise.reject(new Error('giả lập: tab từ chối')) } return orig(...args) }; return 1 })()`)
    await w.pair()
    const pairedAt = Date.now()
    assert.equal(await w.run(w.sw, 'globalThis.__rejected'), 1, 'lần gửi đầu chưa bị từ chối')
    const want = ['10010000001', '10010000002']
    await w.waitFor(() => want.every(id => crm.accepted.some(m => m.messageId === id)), () => `tin tải trước khi ghép chưa lên CRM: ${JSON.stringify(crm.accepted.map(m => m.messageId))}`, 20000)
    const late = Date.now() - pairedAt
    assert.ok(late < 15000, `quá chậm: ${late} ms sau khi ghép`)
    await sleep(3000)
    const posted = crm.messages.flatMap(b => b.messages.map(m => m.messageId))
    for (const id of want) assert.equal(posted.filter(x => x === id).length, 1, `tin ${id} gửi ${posted.filter(x => x === id).length} lần`)
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'))
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.deepEqual(zalo.active(), [])
  } finally { await w.close() }
})

// ── Đồng bộ ban đầu, vòng 5: phát lại chỉ khi tab đã biết danh sách ẩn, thế hệ ghép, tài liệu hiện hành ──
/** Dữ liệu có nhắc tới nhóm `id` không: mã trần, dạng g<mã>, trong nội dung, hoặc mã tin của syncMsg (<mã> + 7 số). Không khớp nhầm khi giờ gửi hay mã ngẫu nhiên tình cờ chứa các số đó. */
const mentions = (value, id) => new RegExp(`(?<![0-9a-z])g?${id}(?:\\d{7})?(?![0-9a-z])`, 'i').test(JSON.stringify(value ?? ''))
const syncMsg = (id, n, now = Date.now()) => ({ msgId: `${id}${String(n).padStart(7, '0')}`, uidFrom: 'member-1', idTo: String(id), dName: 'Thành viên', ts: String(now - 3600000 + n), msgType: 'webchat', content: `truoc-ghep-${id}-${n}` })
test('mentions: bắt mọi dạng mã nhóm, không nhầm với giờ gửi', () => {
  for (const leak of [{ threadId: '1003' }, { threadId: 'g1003' }, { ids: ['1001', '1003'] }, { groupId: 1003 }, { 1003: true }, { messageId: '10030000001' }, { content: 'truoc-ghep-1003-1' }]) assert.ok(mentions(leak, '1003'), JSON.stringify(leak))
  for (const fine of [{ sentAt: 1797990371003 }, { sentAt: '1797991003000' }, { nonce: 'ab1003cd' }, { threadId: '11003' }, null]) assert.ok(!mentions(fine, '1003'), JSON.stringify(fine))
})
/** Chặn (ở MAIN world, trước cầu nối) sự kiện tin phát lại có replayGen đúng bằng window.__block; thả bằng releaseHeld. */
const installBlocker = w => w.run(w.zaloTab, `(() => {
  window.__held = []; window.__block = 0; window.__ev2 = []
  document.addEventListener('crm-zalo-event', e => {
    window.__ev2.push(e.detail)
    let d; try { d = JSON.parse(e.detail) } catch { return }
    if (window.__block && d.replayed === true && d.replayGen === window.__block) { window.__held.push(e.detail); e.stopImmediatePropagation() }
  }, true)
  return 1 })()`)
const releaseHeld = w => w.run(w.zaloTab, `(() => { window.__block = 0; const held = window.__held.splice(0); for (const detail of held) document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail })); return held.length })()`)
const redispatch = (w, list) => w.run(w.zaloTab, `(() => { for (const detail of ${JSON.stringify(list)}) document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail })); return 1 })()`)
/** Đợi trang đăng nhập xong (phần nền đã biết tài khoản) rồi mới đẩy tin: tin tới trước khi biết UID không được hook giữ để phát lại. */
const loggedIn = w => w.waitFor(async () => (await w.store('observed'))?.uid === 'my-work-uid', 'trang chưa đăng nhập', 30000)
const postedCount = (crm, id) => crm.messages.flatMap(b => b.messages.map(m => m.messageId)).filter(x => x === id).length

test('Chromium: đồng bộ ban đầu — ghép TRƯỚC khi danh sách ẩn về, 301 lô xen kẽ hai nguồn lên CRM đủ, đúng thứ tự, chat ẩn không lọt, dropped = 0', { timeout: 240000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    let release
    zalo.holdHidden = new Promise(resolve => { release = resolve }) // Zalo giả trì hoãn gói danh sách ẩn
    zalo.groupNames = { 1001: 'Nhóm A', 1003: 'Nhóm ẩn' }
    await w.launch()
    await installBlocker(w)
    await loggedIn(w)
    await w.run(w.zaloTab, 'window.openSocket()')
    const now = Date.now()
    const normal = []
    for (let i = 1; i <= 301; i++) {
      if (i % 2) { const m = syncMsg(1001, i, now); normal.push(m.msgId); await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([m])}); 1`) }
      else {
        const m = { msgId: `5000${i}`, uidFrom: `peer-${i}`, idTo: 'my-work-uid', dName: `Khách ${i}`, ts: String(now - 3600000 + i), msgType: 'webchat', content: `truoc-ghep-socket-${i}` }
        normal.push(m.msgId); await zalo.pushSocket(501, { data: { msgs: [m] } })
        await w.waitFor(async () => (await w.run(w.zaloTab, `window.__ev2.some(d => d.includes('"${m.msgId}"'))`)), `gói socket ${i} chưa tới hook`, 10000)
      }
      if (i === 150) await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([syncMsg(1003, 1, now)])}); 1`) // chat ẩn
    }
    // Tín hiệu xác định: sự kiện cuối cùng (tin cuối đã đẩy) đã nằm trong bộ giữ. Phần nền xử lý tuần tự nên mọi sự kiện trước nó đã xong,
    // và lô cũ nhất đã bị đẩy khỏi bộ giữ (trần 300), tin đó chỉ còn lấy lại được nhờ phát lại.
    const lastId = normal[normal.length - 1]
    await w.waitFor(async () => JSON.stringify((JSON.parse(await w.allSession())).held || {}).includes(`"${lastId}"`), 'sự kiện cuối chưa vào bộ giữ', 60000)
    await w.pair()
    assert.equal(crm.messages.length, 0, 'chưa biết danh sách ẩn thì không gửi')
    release()
    await w.waitFor(() => normal.every(id => crm.accepted.some(m => m.messageId === id)), () => `chưa lên CRM: ${normal.filter(id => !crm.accepted.some(m => m.messageId === id)).length}/301 tin`, 120000)
    await sleep(2000)
    const posted = crm.messages.flatMap(b => b.messages.map(m => m.messageId))
    for (const id of normal) assert.equal(posted.filter(x => x === id).length, 1, `tin ${id} gửi ${posted.filter(x => x === id).length} lần`)
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'), 'tin chat ẩn lọt')
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.equal((await w.store('dropped')) || 0, 0, 'có tin bị bỏ')
    // Đúng thứ tự nhận: dãy tin phát lại bằng dãy tin thật đã tới hook (kể cả chat ẩn, bị lọc ở phần nền).
    const events = (await w.run(w.zaloTab, 'JSON.stringify(window.__ev2)').then(JSON.parse)).map(JSON.parse).filter(e => e.kind === 'messages')
    const ids = list => list.flatMap(e => e.messages.map(m => m.messageId))
    const live = events.filter(e => !e.replayed), replayed = events.filter(e => e.replayed === true)
    assert.deepEqual(ids(replayed), ids(live), 'phát lại sai thứ tự hoặc thiếu tin')
    assert.ok(replayed.length > 300, `chỉ ${replayed.length} sự kiện phát lại: các lô xen kẽ không được gộp sai`)
    assert.ok(replayed.every(e => e.replayGen === 1))
    assert.deepEqual(zalo.cloud(), []) // không có lời gọi lịch sử; tên nhóm có thể được hỏi (getmg-v2, đã có từ 1.3) vì tên nhóm tới sau tin
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — sự kiện phát lại của lần ghép A tới muộn bị bỏ: sau ngắt không POST nào, ghép B cùng UID chỉ nhận tin của B mỗi tin một lần', { timeout: 240000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1002: 'Nhóm B', 1003: 'Nhóm ẩn' }
    await w.launch()
    await installBlocker(w)
    await loggedIn(w)
    const now = Date.now()
    const list = [syncMsg(1001, 1, now), syncMsg(1001, 2, now), syncMsg(1002, 1, now), syncMsg(1003, 1, now)]
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify(list)}); 1`)
    await sleep(800)
    const want = [list[0].msgId, list[1].msgId, list[2].msgId]
    // Lần ghép A: giữ sự kiện phát lại (thế hệ 1) tại trang cho tới khi đã ngắt.
    await w.run(w.zaloTab, 'window.__block = 1; 1')
    await w.pair()
    await w.waitFor(async () => (await w.run(w.zaloTab, 'window.__held.length')) > 0, async () => `trang chưa phát lại tin cho lần ghép A: ${await w.run(w.zaloTab, 'JSON.stringify(window.__ev2.map(d => { const e = JSON.parse(d); return [e.kind, e.replayed, e.replayGen, e.messages?.length] }))')} gen=${await w.store('pairGen')}`, 20000)
    await w.run(w.sw, 'disconnect().then(() => 1)') // ngắt ngay sau ghép, luồng Kết nối còn ở bước chờ danh sách ẩn: huỷ để ghép lại được
    await w.sendMessage({ type: 'connect-cancel' }); await w.sendMessage({ type: 'connect-dismiss' })
    assert.equal(crm.messages.length, 0, 'POST tin trước khi thả')
    const heldA = JSON.parse(await w.run(w.zaloTab, 'JSON.stringify(window.__held)'))
    assert.ok(heldA.length >= 1)
    await releaseHeld(w) // thả sau ngắt: không có mã thiết bị
    await sleep(2500)
    assert.equal(crm.messages.length, 0, 'không POST nào sau khi ngắt')
    assert.ok(!(await w.store('stats'))?.['phat-lai-sau-ghep'], 'sự kiện tới muộn còn được đếm')
    assert.equal(await w.store('pairGen'), null)
    assert.equal(await w.store('lastPairGen'), 1, 'bộ đếm thế hệ sống qua ngắt')
    // Lần ghép B cùng UID: thế hệ mới; sự kiện của A thả lại sau khi B đã ghép cũng bị bỏ.
    await w.pair()
    assert.equal(await w.store('pairGen'), 2)
    await w.waitFor(() => want.every(id => crm.accepted.some(m => m.messageId === id)), () => `lần ghép B chưa lên CRM: ${JSON.stringify(crm.accepted.map(m => m.messageId))}`, 30000)
    await sleep(2000)
    const statsB = (await w.store('stats'))['phat-lai-sau-ghep']
    assert.equal(statsB, list.length, 'chỉ tin phát lại của lần B được nhận')
    await redispatch(w, heldA)
    await sleep(2500)
    assert.equal((await w.store('stats'))['phat-lai-sau-ghep'], statsB, 'sự kiện của lần A lọt vào lần B')
    // Lô phát lại của thế hệ A nằm trong `held` (storage.session) rồi được lấy ra (takeHeld) dưới thế hệ B: bị bỏ, không vào hàng đợi, không POST, không đổi số tin bỏ.
    const tabId = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs[0].id)')
    const sess = JSON.parse(await w.allSession())
    const docId = sess.hiddenDocs[tabId].docId
    const stale = { ...JSON.parse(heldA[0]), docId, docOrigin: sess.tabDocs[tabId].docOrigin, messages: [{ ...JSON.parse(heldA[0]).messages[0], messageId: 'held-gen-a-1' }] }
    assert.equal(stale.replayGen, 1)
    const droppedBefore = (await w.store('dropped')) || 0
    const postsBefore = crm.messages.length
    await w.run(w.sw, `chrome.storage.session.set({ held: { [${tabId}]: { uid: 'my-work-uid', events: [${JSON.stringify(stale)}] } } }).then(() => 1)`)
    await w.run(w.zaloTab, "window.pushHidden(['1003']); 1") // danh sách ẩn mới: phần nền lấy bộ giữ ra
    await w.waitFor(async () => !Object.keys(JSON.parse(await w.allSession()).held || {}).length, 'bộ giữ chưa được lấy ra', 15000)
    await sleep(2500)
    assert.equal(postedCount(crm, 'held-gen-a-1'), 0, 'lô thế hệ A lấy từ bộ giữ lọt lên CRM')
    assert.equal(crm.messages.length, postsBefore, 'có POST mới')
    assert.equal((await w.store('stats'))['phat-lai-sau-ghep'], statsB, 'lô thế hệ A được đếm')
    assert.equal((await w.store('dropped')) || 0, droppedBefore, 'số tin bỏ đổi')
    assert.ok(!(await w.idb('queue')).some(row => row.messageId === 'held-gen-a-1'), 'lô thế hệ A vào hàng đợi')
    for (const id of want) assert.equal(postedCount(crm, id), 1, `tin ${id} gửi ${postedCount(crm, id)} lần`)
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'))
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.deepEqual(zalo.cloud(), []) // ghép lại làm mất tên nhóm đã học nên có thể hỏi tên (getmg-v2, đã có từ 1.3); không có lời gọi lịch sử
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — thế hệ ghép tăng đơn điệu khi Date.now cố định bằng nhau hoặc lùi, lần nào cũng phát lại tin', { timeout: 300000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1002: 'Nhóm B', 1003: 'Nhóm ẩn' }
    await w.launch()
    await loggedIn(w)
    const now = Date.now()
    const list = [syncMsg(1001, 1, now), syncMsg(1001, 2, now), syncMsg(1002, 1, now)]
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify(list)}); 1`)
    await sleep(800)
    // Đồng hồ phần nền: cố định (hai lần ghép cùng giá trị) rồi lùi 30 giây.
    await w.run(w.sw, `(() => { globalThis.__realNow = Date.now.bind(Date); globalThis.__fixed = ${now}; Date.now = () => globalThis.__fixed ?? globalThis.__realNow(); return 1 })()`)
    const pairedAts = []
    const rounds = [{ at: now }, { at: now }, { at: now - 30000 }]
    for (const [i, round] of rounds.entries()) {
      await w.run(w.sw, `globalThis.__fixed = ${round.at}; 1`)
      await w.pair()
      assert.equal(await w.store('pairGen'), i + 1)
      pairedAts.push(await w.store('pairedAt'))
      await w.waitFor(() => list.every(m => postedCount(crm, m.msgId) === i + 1), () => `vòng ${i + 1}: tin chưa được phát lại (${list.map(m => postedCount(crm, m.msgId))})`, 30000)
      await sleep(1500)
      assert.equal((await w.store('stats'))['phat-lai-sau-ghep'], list.length * (i + 1), `vòng ${i + 1}: số tin phát lại được nhận`)
      for (const m of list) assert.equal(postedCount(crm, m.msgId), i + 1)
      if (i < rounds.length - 1) { await w.run(w.sw, 'disconnect().then(() => 1)'); assert.equal(await w.store('lastPairGen'), i + 1) }
    }
    assert.equal(pairedAts[0], pairedAts[1], 'hai lần ghép cùng một giá trị Date.now')
    assert.ok(pairedAts[2] < pairedAts[1], 'đồng hồ lùi')
    await w.run(w.sw, 'Date.now = globalThis.__realNow; 1')
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — lệnh phát lại mang docId cũ bị cầu nối từ chối; tab đổi tài khoản A→B→A không gửi lệnh cho tới khi danh sách ẩn mới của A về', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo } = w
    zalo.groupNames = { 1001: 'Nhóm A' }
    await w.launch()
    await installBlocker(w)
    await loggedIn(w)
    await w.pair()
    const tabId = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs[0].id)')
    const session = async () => JSON.parse(await w.allSession())
    await w.waitFor(async () => (await session()).hiddenDocs?.[tabId]?.uid === 'my-work-uid', 'chưa có hiddenDocs của tab')
    const docId = (await session()).hiddenDocs[tabId].docId
    assert.ok(typeof docId === 'string' && docId)
    const sendReplay = (body) => w.run(w.sw, `chrome.tabs.sendMessage(${tabId}, { type: 'replay', messages: true, uid: 'my-work-uid', ...${JSON.stringify(body)} }, { frameId: 0 })`)
    const replayEvents = async gen => (await w.run(w.zaloTab, 'JSON.stringify(window.__ev2)').then(JSON.parse)).map(JSON.parse).filter(e => e.kind === 'messages' && e.replayGen === gen)
    // Tài liệu cũ (docId khác): cầu nối từ chối, hook không nhận. Lệnh đúng docId (đối chứng) thì tới hook.
    await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([syncMsg(1001, 5)])}); 1`)
    await sleep(500)
    assert.deepEqual(await sendReplay({ gen: 98, docId: 'tai-lieu-cu' }), { ok: false, reason: 'sai-tai-lieu' })
    await sleep(300)
    assert.equal((await replayEvents(98)).length, 0, 'hook nhận lệnh của tài liệu cũ')
    assert.deepEqual(await sendReplay({ gen: 99, docId }), { ok: true, docId })
    await w.waitFor(async () => (await replayEvents(99)).length > 0, 'đối chứng: lệnh đúng docId không tới hook')
    // A → B → A: gate đóng, hiddenDocs bị xoá; lượt thử lại không gửi lệnh messages:true.
    await w.run(w.sw, `(() => { const orig = chrome.tabs.sendMessage.bind(chrome.tabs); globalThis.__sends = []; chrome.tabs.sendMessage = (...args) => { if (args[1]?.messages === true) globalThis.__sends.push(args[1].docId); return orig(...args) }; return 1 })()`)
    await w.run(w.zaloTab, "window.pushProfile('other-uid', 'Tài khoản khác'); window.pushProfile('my-work-uid', 'Tài khoản công việc'); 1")
    await w.waitFor(async () => { const s = await session(); return s.hiddenTabs?.[tabId] === '' && !s.hiddenDocs?.[tabId] }, async () => `gate chưa đóng: ${JSON.stringify(await session())}`, 15000)
    for (let i = 0; i < 3; i++) { await w.run(w.sw, 'replayMessages().then(() => 1)'); await sleep(300) }
    assert.deepEqual(await w.run(w.sw, 'globalThis.__sends'), [], 'gửi lệnh khi chưa có danh sách ẩn mới')
    await w.run(w.zaloTab, "window.pushHidden(['1003']); 1")
    await w.waitFor(async () => (await w.run(w.sw, 'globalThis.__sends.length')) > 0, 'sau khi danh sách ẩn về không gửi lệnh', 15000)
    assert.ok((await w.run(w.sw, 'globalThis.__sends')).every(id => id === docId), 'docId đổi sau A→B→A')
    assert.equal((await session()).hiddenDocs[tabId].docId, docId)
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — hai tab cùng UID, ghép lại có pairRestore: không gửi lệnh phát lại tin cho tab nào khi phần nền còn giữ tin; đủ 301 tin, chat ẩn vắng, dropped = 0', { timeout: 300000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1003: 'Nhóm ẩn' }
    await w.launch() // tab A biết danh sách ẩn ngay
    await loggedIn(w)
    await w.run(w.zaloTab, 'window.openSocket()')
    // Tab A không được báo lại danh sách ẩn của mình trong lúc chờ (chặn ở MAIN world): chỉ danh sách của tab B mới gỡ pairRestore.
    await w.run(w.zaloTab, "window.__ev2 = []; window.__blockHidden = false; document.addEventListener('crm-zalo-event', e => { window.__ev2.push(e.detail); if (window.__blockHidden && e.detail.includes('\"kind\":\"hidden\"')) e.stopImmediatePropagation() }, true); 1")
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('my-work-uid'), 'tab A chưa biết danh sách ẩn')
    const now = Date.now()
    const normal = []
    for (let i = 1; i <= 301; i++) {
      if (i % 2) { const m = syncMsg(1001, i, now); normal.push(m.msgId); await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([m])}); 1`) }
      else {
        const m = { msgId: `5000${i}`, uidFrom: `peer-${i}`, idTo: 'my-work-uid', dName: `Khách ${i}`, ts: String(now - 3600000 + i), msgType: 'webchat', content: `truoc-ghep-socket-${i}` }
        normal.push(m.msgId); await zalo.pushSocket(501, { data: { msgs: [m] } })
        await w.waitFor(async () => (await w.run(w.zaloTab, `window.__ev2.some(d => d.includes('"${m.msgId}"'))`)), `gói socket ${i} chưa tới hook`, 10000)
      }
      if (i === 150) await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([syncMsg(1003, 1, now)])}); 1`) // chat ẩn
    }
    await sleep(1500)
    // Tab B cùng UID, danh sách ẩn bị Zalo giả trì hoãn.
    let release
    zalo.holdHidden = new Promise(resolve => { release = resolve })
    await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'ensureTabs().then(() => tabs.size)')) === 2, 'phần nền chưa thấy tab B')
    // CRM còn danh sách chat cũ: pair() đặt pairRestore vì chưa mọi tab biết danh sách ẩn. Gọi pair() trực tiếp (luồng Kết nối đòi đúng một tab Zalo).
    crm.channel('my-work-uid').chats = [{ threadId: '1001', isGroup: true, name: 'Nhóm A' }]
    const verifier = randomBytes(32).toString('base64url')
    const pairToken = crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
    await w.run(w.zaloTab, 'window.__blockHidden = true; 1')
    const result = await w.run(w.sw, `pair({ origin: ${JSON.stringify(`http://127.0.0.1:${crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} })`)
    assert.equal(result.ok, true, JSON.stringify(result))
    assert.ok(await w.store('pairRestore'), 'pairRestore chưa được đặt: kịch bản không đúng')
    await sleep(3000) // đủ thời gian để lệnh phát lại (nếu bị gửi sai) tới tab A trước khi danh sách ẩn của B về
    release()
    await w.run(w.zaloTab, 'window.__blockHidden = false; 1')
    await w.waitFor(() => normal.every(id => crm.accepted.some(m => m.messageId === id)), () => `chưa lên CRM: ${normal.filter(id => !crm.accepted.some(m => m.messageId === id)).length}/301 tin`, 120000)
    await sleep(2000)
    const posted = crm.messages.flatMap(b => b.messages.map(m => m.messageId))
    for (const id of normal) assert.equal(posted.filter(x => x === id).length, 1, `tin ${id} gửi ${posted.filter(x => x === id).length} lần`)
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'), 'tin chat ẩn lọt')
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.equal((await w.store('dropped')) || 0, 0, 'có tin bị bỏ')
    assert.equal(await w.store('pairRestore'), null)
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — tab B mở trong lúc pair() còn chờ GET chats: không phát lại tin cho tab A trước khi pairRestore được quyết định; đủ 301 tin, chat ẩn vắng, dropped = 0', { timeout: 300000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A', 1003: 'Nhóm ẩn' }
    await w.launch()
    await loggedIn(w)
    await w.run(w.zaloTab, 'window.openSocket()')
    // Giữ mọi sự kiện tin phát lại tại cầu nối; chặn tab A báo lại danh sách ẩn (chỉ danh sách của B mới gỡ pairRestore).
    await w.run(w.zaloTab, "window.__ev2 = []; window.__held = []; window.__holdReplay = true; window.__blockHidden = false; document.addEventListener('crm-zalo-event', e => { window.__ev2.push(e.detail); if (window.__blockHidden && e.detail.includes('\"kind\":\"hidden\"')) { e.stopImmediatePropagation(); return } if (window.__holdReplay && e.detail.includes('\"replayed\":true')) { window.__held.push(e.detail); e.stopImmediatePropagation() } }, true); 1")
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('my-work-uid'), 'tab A chưa biết danh sách ẩn')
    const now = Date.now()
    const normal = []
    for (let i = 1; i <= 301; i++) {
      if (i % 2) { const m = syncMsg(1001, i, now); normal.push(m.msgId); await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([m])}); 1`) }
      else {
        const m = { msgId: `5000${i}`, uidFrom: `peer-${i}`, idTo: 'my-work-uid', dName: `Khách ${i}`, ts: String(now - 3600000 + i), msgType: 'webchat', content: `truoc-ghep-socket-${i}` }
        normal.push(m.msgId); await zalo.pushSocket(501, { data: { msgs: [m] } })
        await w.waitFor(async () => (await w.run(w.zaloTab, `window.__ev2.some(d => d.includes('"${m.msgId}"'))`)), `gói socket ${i} chưa tới hook`, 10000)
      }
      if (i === 150) await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([syncMsg(1003, 1, now)])}); 1`)
    }
    await sleep(1500)
    let releaseHidden, releaseChats
    zalo.holdHidden = new Promise(resolve => { releaseHidden = resolve })
    crm.holdChats = new Promise(resolve => { releaseChats = resolve })
    crm.channel('my-work-uid').chats = [{ threadId: '1001', isGroup: true, name: 'Nhóm A' }]
    const verifier = randomBytes(32).toString('base64url')
    const pairToken = crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
    await w.run(w.zaloTab, 'window.__blockHidden = true; 1')
    // pair() chạy ngầm: đã lưu mã thiết bị nhưng còn chờ GET chats.
    await w.run(w.sw, `globalThis.__pairR = null; pair({ origin: ${JSON.stringify(`http://127.0.0.1:${crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} }).then(r => { globalThis.__pairR = r }); 1`)
    await w.waitFor(async () => !!(await w.store('deviceToken')) && crm.log.some(r => r.path === 'chats' && r.method === 'GET'), 'pair() chưa tới bước GET chats')
    // Tab B mở trong lúc chờ: page-start của nó gọi replayMessages() cho mọi tab.
    await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'ensureTabs().then(() => tabs.size)')) === 2, 'phần nền chưa thấy tab B')
    await sleep(3000)
    assert.equal(await w.run(w.zaloTab, 'window.__held.length'), 0, 'đã phát lại tin cho tab A khi pair() chưa quyết định pairRestore')
    assert.equal(await w.store('pairSettled'), false)
    releaseChats()
    await w.waitFor(async () => !!(await w.store('pairRestore')), 'pairRestore chưa được đặt: kịch bản không đúng')
    assert.equal(await w.store('pairSettled'), true)
    assert.equal(await w.run(w.zaloTab, 'window.__held.length'), 0, 'phát lại tin trước khi pairRestore được giải quyết')
    await w.run(w.zaloTab, 'window.__holdReplay = false; 1')
    await releaseHeld(w)
    releaseHidden() // danh sách ẩn của tab B về
    await w.run(w.zaloTab, 'window.__blockHidden = false; 1')
    await w.waitFor(() => normal.every(id => crm.accepted.some(m => m.messageId === id)), () => `chưa lên CRM: ${normal.filter(id => !crm.accepted.some(m => m.messageId === id)).length}/301 tin`, 120000)
    await sleep(2000)
    const posted = crm.messages.flatMap(b => b.messages.map(m => m.messageId))
    for (const id of normal) assert.equal(posted.filter(x => x === id).length, 1, `tin ${id} gửi ${posted.filter(x => x === id).length} lần`)
    assert.ok(!crm.accepted.some(m => m.threadId === '1003'), 'tin chat ẩn lọt')
    assert.ok(!crm.log.some(r => mentions(r.body, '1003')), 'mã chat ẩn rời trình duyệt')
    assert.equal((await w.store('dropped')) || 0, 0, 'có tin bị bỏ')
    assert.equal(await w.store('pairRestore'), null)
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — phần nền khởi động lại khi pairSettled = false thì đặt true (không có pair() nào đang chạy)', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.pair()
    await w.waitFor(async () => (await w.store('pairSettled')) !== false, 'ghép xong phải đã settle') // pair() còn vài lời gọi CRM sau khi đã có mã thiết bị
    await w.setStore({ pairSettled: false })
    await w.restartWorker()
    await w.waitFor(async () => (await w.store('pairSettled')) === true, 'pairSettled vẫn false sau khi phần nền khởi động lại', 20000)
  } finally { await w.close() }
})

test('Chromium: đồng bộ ban đầu — tab thứ hai đổi tài khoản A→B→A (cùng docId) trong lúc lệnh phát lại tới tab thứ nhất bị giữ: không nhận messages:true cho tới khi danh sách ẩn mới về', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.groupNames = { 1001: 'Nhóm A' }
    await w.launch()
    await loggedIn(w)
    const idA = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs[0].id)')
    const idB = await w.run(w.sw, `chrome.tabs.create({ url: 'http://127.0.0.1:${zalo.port}/', active: false }).then(tab => tab.id)`)
    const targets = (await w.call('Target.getTargets')).result.targetInfos.filter(t => t.type === 'page' && t.url.startsWith(`http://127.0.0.1:${zalo.port}/`))
    assert.equal(targets.length, 2)
    const known = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs.map(t => t.id))')
    assert.deepEqual([...known].sort(), [idA, idB].sort())
    // Phiên CDP của tab B: target Zalo còn lại (không phải w.zaloTab).
    const sessionOf = async target => w.attach(target.targetId)
    const aInfo = (await w.call('Target.getTargetInfo', {}, w.zaloTab)).result.targetInfo
    const bTarget = targets.find(t => t.targetId !== aInfo.targetId)
    const bSession = await sessionOf(bTarget)
    await w.waitFor(async () => { const h = JSON.parse(await w.allSession()).hiddenTabs || {}; return h[idA] === 'my-work-uid' && h[idB] === 'my-work-uid' }, 'hai tab chưa cùng biết danh sách ẩn', 30000)
    const verifier = randomBytes(32).toString('base64url')
    const pairToken = crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
    const paired = await w.run(w.sw, `pair({ origin: ${JSON.stringify(`http://127.0.0.1:${crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} })`)
    assert.equal(paired.ok, true)
    await w.waitFor(async () => (await w.store('pairSettled')) === true, 'pairSettled chưa true')
    await sleep(1500)
    // Giữ kết quả tabs.query của replayMessages (bản cũ đã chụp hiddenTabs/hiddenDocs trước bước này); ghi mọi lệnh messages:true gửi sau đó.
    await w.run(w.sw, `(() => {
      const query = chrome.tabs.query.bind(chrome.tabs); const send = chrome.tabs.sendMessage.bind(chrome.tabs)
      globalThis.__sends = []; globalThis.__queryHeld = false
      chrome.tabs.query = (...args) => {
        const result = query(...args)
        if (globalThis.__queryHeld || !new Error().stack.includes('replayMessages')) return result
        globalThis.__queryHeld = true
        return new Promise(resolve => { globalThis.__releaseQuery = () => resolve(result) })
      }
      chrome.tabs.sendMessage = (...args) => { if (args[1]?.messages === true) globalThis.__sends.push(args[0]); return send(...args) }
      replayMessages(); return 1 })()`)
    await w.waitFor(() => w.run(w.sw, 'globalThis.__queryHeld'), 'replayMessages chưa tới bước query', 15000)
    // Trong lúc đó tab B đổi A→B→A, cùng tài liệu; danh sách ẩn mới của B chưa về. Đợi phần nền đóng cổng của B.
    await w.run(bSession, "window.pushProfile('other-uid', 'Tài khoản khác'); window.pushProfile('my-work-uid', 'Tài khoản công việc'); 1")
    await w.waitFor(async () => (JSON.parse(await w.allSession()).hiddenTabs || {})[idB] === '', 'cổng tab B chưa đóng', 15000)
    await w.run(w.sw, 'globalThis.__releaseQuery(); 1')
    await sleep(2500)
    const sent = await w.run(w.sw, 'globalThis.__sends')
    assert.ok(sent.includes(idA) && !sent.includes(idB), `tab B nhận messages:true khi chưa có danh sách ẩn mới: ${JSON.stringify(sent)}`)
    const session = JSON.parse(await w.allSession())
    assert.equal(session.hiddenTabs[idB], '')
    assert.ok(!session.hiddenDocs?.[idB])
    // Đối chứng: danh sách ẩn mới của B về thì lệnh được gửi.
    await w.run(bSession, "window.pushHidden(['1003']); 1")
    await w.waitFor(async () => (await w.run(w.sw, 'globalThis.__sends')).includes(idB), 'sau khi danh sách ẩn về không gửi lệnh cho tab B', 15000)
  } finally { await w.close() }
})

// ── 1.6.0: danh sách hội thoại có sẵn trong IndexedDB của trang ──
const conv = (userId, isGroup = false, extra = {}) => ({ userId, isGroup, label: null, pinned: 0, displayName: 'TEN-BI-MAT', avatar: 'AVATAR-BI-MAT', ...extra })
const seedList = (w, uid, records) => w.run(w.zaloTab, `window.seedConversations(${JSON.stringify(uid)}, ${JSON.stringify(records)})`)
const putBodies = crm => crm.log.filter(r => r.method === 'PUT' && r.path === 'chats')

test('Chromium 1.6.1: báo cáo kỹ thuật có bangBen, không có id hay tên', { timeout: 180000 }, async () => {
  const w = await createWorld()
  const chatId = '987654321', chatName = 'Lan Nguyễn TEST-491', title = `${chatName} - Zalo`
  try {
    w.zalo.hiddenIds = []
    await w.launch(); await loggedIn(w)
    await seedList(w, w.zalo.uid, [conv(chatId)])
    await w.pair()
    await w.waitFor(async () => (await w.report()).dongBo.dsHoiThoai.soHopLe === 1, 'chưa đọc danh sách hội thoại', 20000)
    const point = await w.run(w.zaloTab, `(() => {
      const el = document.createElement('button'); el.setAttribute('data-id', ${JSON.stringify(chatId)}); el.textContent = ${JSON.stringify(chatName)}
      document.body.appendChild(el); const r = el.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 }
    })()`)
    await w.call('Input.dispatchMouseEvent', { type: 'mousePressed', ...point, button: 'left', clickCount: 1 }, w.zaloTab)
    await w.call('Input.dispatchMouseEvent', { type: 'mouseReleased', ...point, button: 'left', clickCount: 1 }, w.zaloTab)
    await w.run(w.zaloTab, `document.title = ${JSON.stringify(title)}`)
    // Tab chạy nền trong Chromium test bị trễ setTimeout (≥1 s): chờ mốc 1.500 ms của bộ đo thay vì ngủ cố định.
    await w.waitFor(async () => (await w.report()).dongBo.bangBen.soLanBamKhopChat >= 1, 'bộ đo chưa chốt lần bấm', 15000)
    const report = await w.report()
    assert.ok(report.dongBo.bangBen.soLanBamKhopChat >= 1, `bangBen: ${JSON.stringify(report.dongBo.bangBen)} khac=${report.dongBo.bangBenKhac}`)
    assert.ok(report.dongBo.bangBen.treTieuDe.truoc300 + report.dongBo.bangBen.treTieuDe.truoc1500 >= 1)
    assert.equal(report.phienBan, '1.20.0')
    for (const secret of [chatId, chatName, title]) assert.ok(!JSON.stringify(report).includes(secret), `lọt ${secret}`)
  } finally { await w.close() }
})

test('Chromium 1.6.1: bangBen bẩn từ trang bị bỏ', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch(); await loggedIn(w)
    await w.run(w.zaloTab, `(() => {
      const original = document.dispatchEvent
      document.dispatchEvent = function (event) {
        if (event.type === 'crm-zalo-event') {
          const data = JSON.parse(event.detail)
          if (data.kind === 'request-result' && data.bangBen) {
            data.bangBen = { ...data.bangBen, thuocTinhKhop: [{ ten: 'data-khach-test491', doSau: 0, n: 1 }], duongDanSauBam: [{ mau: '/chat/test491x', n: 1 }], idChat: '987654321' }
            event = new CustomEvent(event.type, { detail: JSON.stringify(data) })
          }
        }
        return original.call(this, event)
      }
    })()`)
    const report = await w.report()
    assert.ok(report.dongBo.bangBenKhac >= 2)
    for (const secret of ['test491', '987654321']) assert.ok(!JSON.stringify(report).includes(secret), `lọt ${secret}`)
  } finally { await w.close() }
})

test('Chromium 1.6.0: danh sách hội thoại — sau ghép CRM nhận chat thường và nhóm thường, không có chat ẩn/nhóm ẩn/DB tài khoản khác; không POST tin, không gọi Zalo; báo cáo chỉ số nguyên', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = ['1003', '5002', 'g7002']
    await w.launch(); await loggedIn(w)
    await seedList(w, 'my-work-uid', [conv('5001'), conv('5002'), conv('g7001', true, { memberIds: ['1'] }), conv('g7002', true), conv('khong-hop-le')])
    await seedList(w, 'other-uid', [conv('9001')])
    await w.pair()
    const pairedAt = Date.now()
    await w.waitFor(() => ['5001', '7001'].every(id => crm.channel('my-work-uid').chats.some(c => c.threadId === id)), () => `CRM chưa nhận danh sách: ${JSON.stringify(crm.channel('my-work-uid').chats)}`, 20000)
    assert.ok(Date.now() - pairedAt < 15000)
    assert.deepEqual(crm.channel('my-work-uid').chats.map(c => [c.threadId, c.isGroup, c.name]).sort(), [['5001', false, '5001'], ['7001', true, '7001']])
    await sleep(2500)
    const everything = JSON.stringify(crm.log.map(r => r.body ?? ''))
    for (const secret of ['5002', '7002', '9001', 'TEN-BI-MAT', 'AVATAR-BI-MAT', 'TIN-NHAN-BI-MAT', 'khong-hop-le']) assert.ok(!everything.includes(secret), `lọt ${secret}`)
    assert.equal(crm.messages.length, 0, 'không POST tin')
    assert.deepEqual(zalo.active(), [], 'không gọi Zalo')
    assert.equal(await w.store('queue'), null)
    const list = (await w.report()).dongBo.dsHoiThoai
    assert.deepEqual([list.khopKho, list.soDoc, list.soHopLe, list.soAn, list.soMoi, list.soBoHong], [true, 5, 4, 2, 2, 1], JSON.stringify(list))
    for (const value of Object.values(list)) assert.ok(value === null || typeof value === 'boolean' || Number.isSafeInteger(value))
    assert.ok(!JSON.stringify(await w.report()).includes('my-work-uid'))
    // Ghi nhớ cục bộ: hai chat chỉ-từ-danh-sách, chưa có bằng chứng tin.
    assert.deepEqual((await w.store('listOnly'))['my-work-uid'].sort(), ['direct:5001', 'group:7001'])
    assert.equal(await w.store('msgSeen'), null)
  } finally { await w.close() }
})

for (const [have, expectAdded] of [[490, 10], [500, 0]]) {
  test(`Chromium 1.6.0: danh sách hội thoại — CRM đã có ${have} chat thì thêm đúng ${expectAdded}, chat cũ giữ nguyên thứ tự và tên`, { timeout: 180000 }, async () => {
    const w = await createWorld()
    try {
      const { zalo, crm } = w
      zalo.hiddenIds = []
      const old = Array.from({ length: have }, (_, i) => ({ threadId: `r${i}`, isGroup: false, name: `Tên thật ${i}` }))
      crm.channel('my-work-uid').chats = old
      await w.launch(); await loggedIn(w)
      await seedList(w, 'my-work-uid', Array.from({ length: 20 }, (_, i) => conv(`6${String(i).padStart(3, '0')}`)))
      await w.pair()
      await w.waitFor(async () => (await w.report()).dongBo.dsHoiThoai.soHopLe === 20, 'báo cáo chưa có lần đọc', 20000)
      await sleep(2500)
      const chats = crm.channel('my-work-uid').chats
      assert.ok(chats.length <= 500)
      assert.deepEqual(chats.slice(0, have).map(c => [c.threadId, c.name]), old.map(c => [c.threadId, c.name]), 'chat cũ nguyên vẹn')
      assert.equal(chats.length, have + expectAdded)
      assert.equal(new Set(chats.map(c => `${c.isGroup}:${c.threadId}`)).size, chats.length)
      assert.equal((await w.report()).dongBo.dsHoiThoai.soMoi, expectAdded)
      if (!expectAdded) assert.equal(putBodies(crm).length, 0, 'đã đủ 500: không PUT')
    } finally { await w.close() }
  })
}

test('Chromium 1.6.0: danh sách hội thoại — hai tab: không nhập; một tab: nhập; nhóm chỉ-từ-danh-sách nằm trong 15 nhóm nên được lấy tin cũ; ghép lại không hỏi thêm', { timeout: 300000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = []; zalo.groupNames = {}
    zalo.groups['8001'] = makeGroupHistory('8001', 3)
    await w.launch(); await loggedIn(w)
    await seedList(w, 'my-work-uid', [conv('g8001', true)])
    // Hai tab Zalo khi ghép: không nhập (thử qua lệnh đọc trực tiếp ở phần nền).
    const second = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'ensureTabs().then(() => tabs.size)')) === 2, 'chưa thấy tab thứ hai')
    const verifier = randomBytes(32).toString('base64url')
    const pairToken = crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
    assert.equal((await w.run(w.sw, `pair({ origin: ${JSON.stringify(`http://127.0.0.1:${crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} })`)).ok, true)
    await sleep(6000)
    assert.equal(crm.channel('my-work-uid').chats.length, 0, 'hai tab: không nhập')
    assert.ok((await w.report()).dongBo.dsHoiThoai.boQuaNhieuTab >= 1)
    await w.closeTab(second)
    await sleep(500)
    // Ghép lại với đúng một tab: nhập.
    await w.sendMessage({ type: 'disconnect' })
    await w.pair()
    await w.waitFor(() => crm.channel('my-work-uid').chats.some(c => c.threadId === '8001'), 'chưa nhập nhóm 8001', 20000)
    // Nhóm chưa có tin mới vẫn được lấy tin cũ; ngắt rồi ghép lại thì bộ đếm còn nguyên, không hỏi thêm.
    const old = () => crm.accepted.filter(m => /^\d{17}$/.test(m.messageId)).length
    await w.startHistory()
    await w.waitFor(async () => {
      // Tab Zalo thứ hai vừa đóng: trang còn giữ chỗ "nhiều tab" một lúc rồi mới cho gọi.
      if ((await w.store('history')).reason === 'nhieu-tab') await w.startHistory()
      await w.run(w.sw, 'runActive().then(()=>1)')
      return old() === 3
    }, 'chưa lấy tin cũ của nhóm 8001', 150000)
    const calls = zalo.active().filter(r => r.kind === 'cloud').length
    assert.ok(calls >= 1 && calls <= 2, `số lời gọi: ${calls}`)
    await w.sendMessage({ type: 'disconnect' })
    await w.pair()
    await w.waitFor(async () => (await w.store('selectedChats') || []).some(c => c.threadId === '8001'), 'chưa khôi phục 8001', 20000)
    await w.startHistory()
    await w.alarmTicks(6)
    assert.equal(zalo.active().filter(r => r.kind === 'cloud').length, calls, 'ghép lại không được hỏi lại nhóm đã xong')
  } finally { await w.close() }
})

test('Chromium 1.9.6: đã chốt 0 nhóm rồi mới có danh sách: bổ sung đúng 15 nhóm và lấy tiếp; tạm dừng thì không gọi; nhóm ẩn và nhóm thứ 16 không bị gọi', { timeout: 300000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    const ids = Array.from({ length: 17 }, (_, i) => String(8101 + i))
    zalo.hiddenIds = ['g8103']; zalo.groupNames = {}
    for (const id of ids) zalo.groups[id] = makeGroupHistory(id, 2)
    await w.launch(); await loggedIn(w)
    await seedList(w, 'my-work-uid', ids.map(id => conv(`g${id}`, true)))
    await w.pair()
    await w.waitFor(() => crm.channel('my-work-uid').chats.length === 16, 'chưa nhập 16 nhóm không ẩn', 30000)
    const setGroups = (status, reason) => w.setStore({ setup: { 'my-work-uid': { status: 'done', groups: [], startedAt: 1, syncedAt: 1 } }, history: { uid: 'my-work-uid', status, reason, eligibleAt: 0 } })
    const groups = async () => (await w.store('setup'))['my-work-uid'].groups
    const cloud = () => zalo.active().filter(r => r.kind === 'cloud')
    await setGroups('paused', 'nguoi-dung')
    await w.alarmTicks(4)
    assert.equal((await w.store('history')).status, 'paused')
    assert.equal(cloud().length, 0, 'đang tạm dừng mà vẫn gọi')
    await setGroups('done', 'het-nhom')
    await w.waitFor(async () => { await w.run(w.sw, 'runActive().then(()=>1)'); return cloud().length >= 2 }, 'không lấy tiếp sau khi có thêm nhóm', 120000)
    const picked = await groups()
    assert.equal(picked.length, 15)
    assert.equal(new Set(picked).size, 15)
    assert.ok(!picked.includes('8103'), 'nhóm ẩn lọt vào danh sách')
    const outside = ids.filter(id => !picked.includes(id))
    assert.equal(outside.length, 2)
    // So đúng mã nhóm: tìm chuỗi con trong cả bản ghi thì có lúc trùng với dãy số của giờ gọi.
    const called = [...cloud().map(r => r.params.groupId), ...(await w.idb('historyGroups')).map(g => g.groupId)]
    assert.ok(called.length >= 2)
    for (const id of outside) assert.ok(!called.includes(id), `nhóm ${id} ngoài danh sách bị gọi`)
    await w.alarmTicks(2)
    assert.deepEqual(await groups(), picked, 'danh sách đã đủ 15 thì không đổi')
  } finally { await w.close() }
})

test('Chromium 1.9.6: CRM đã xoá toàn bộ (historyEpoch mới) thì bộ đếm lịch sử của riêng tài khoản đó về đầu, một lần duy nhất', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { crm } = w
    await w.launch(); await loggedIn(w)
    await w.pair()
    const row = (uid, groupId) => ({ uid, groupId, calls: 2, cursor: null, isOld: 0, done: true, doneReason: 'het-tin' })
    const seed = async () => {
      await w.idbPut('historyGroups', [row('my-work-uid', '1001'), row('my-work-uid-2', '1001'), row('khac', '1001')])
      await w.setStore({ setup: { 'my-work-uid': { status: 'done', groups: ['1001'], startedAt: 1, syncedAt: 1 }, khac: { status: 'done', groups: ['7'], startedAt: 1, syncedAt: 1 } }, history: { uid: 'my-work-uid', status: 'done', reason: 'het-nhom', eligibleAt: 0 } })
    }
    // Gọi thẳng phần nền: luồng nút Kết nối đã có test riêng, ở đây chỉ xét trả lời của CRM.
    const again = async epoch => {
      crm.historyEpoch = epoch
      await w.sendMessage({ type: 'disconnect' })
      const verifier = randomBytes(32).toString('base64url')
      const pairToken = crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
      assert.equal((await w.run(w.sw, `pair({ origin: ${JSON.stringify(`http://127.0.0.1:${crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} })`)).ok, true)
    }
    const owners = async () => (await w.idb('historyGroups')).map(g => g.uid).sort()
    const all = ['khac', 'my-work-uid', 'my-work-uid-2']
    // Máy chủ cũ (thiếu trường), null, hoặc giá trị sai dạng: giữ nguyên.
    for (const epoch of [undefined, null, 'la']) {
      await seed(); await again(epoch)
      assert.deepEqual(await owners(), all, String(epoch))
      assert.deepEqual((await w.store('setup'))['my-work-uid'].groups, ['1001'])
      assert.equal((await w.store('history')).status, 'done')
    }
    const first = '11111111-1111-4111-8111-111111111111'
    await seed(); await again(first)
    assert.deepEqual(await owners(), ['khac', 'my-work-uid-2'], 'chỉ xoá bộ đếm của tài khoản vừa bị xoá')
    assert.equal((await w.store('setup')).khac.groups[0], '7')
    assert.notDeepEqual((await w.store('setup'))['my-work-uid']?.groups, ['1001'])
    assert.equal((await w.store('history')).status, 'idle')
    // Ghép lại cùng giá trị: không đặt lại lần nữa, nên trần 100 tin mỗi nhóm vẫn giữ.
    await seed(); await again(first)
    assert.deepEqual(await owners(), all)
    await seed(); await again('22222222-2222-4222-8222-222222222222')
    assert.deepEqual(await owners(), ['khac', 'my-work-uid-2'])
  } finally { await w.close() }
})

test('Chromium 1.6.0: danh sách hội thoại — hai tab thì hoãn cả lượt PUT chats (không gửi thân thiếu), đóng tab thứ hai rồi mới gửi đủ', { timeout: 240000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = []
    await w.launch(); await loggedIn(w)
    await seedList(w, 'my-work-uid', [conv('g8001', true)])
    await w.pair()
    await w.waitFor(() => crm.channel('my-work-uid').chats.some(c => c.threadId === '8001'), 'chưa nhập nhóm 8001', 20000)
    const before = putBodies(crm).length
    const second = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'ensureTabs().then(() => tabs.size)')) === 2, 'chưa thấy tab thứ hai')
    await sleep(1500)
    // Tin thật ở chat khác: danh sách đổi nhưng chưa được gửi.
    await w.run(w.zaloTab, `JSON.parse(${JSON.stringify(JSON.stringify({ data: { msgs: [{ msgId: '99000001', uidFrom: 'peer-9', idTo: '0', dName: 'Khách Chín', ts: String(Date.now()), msgType: 'webchat', content: 'x' }] } }))}); 1`)
    await sleep(5000)
    assert.equal(putBodies(crm).length, before, 'hai tab: không PUT nào')
    assert.ok(crm.channel('my-work-uid').chats.some(c => c.threadId === '8001'))
    assert.ok((await w.report()).dongBo.dsHoiThoai.hoanPutNhieuTab >= 1)
    await w.closeTab(second)
    await w.waitFor(() => crm.channel('my-work-uid').chats.some(c => c.threadId === 'peer-9'), 'chưa gửi sau khi đóng tab', 60000)
    const last = putBodies(crm).at(-1).body.chats
    assert.deepEqual(last.map(c => c.threadId).sort(), ['8001', 'peer-9'])
    assert.ok(last.every(c => Object.keys(c).sort().join() === 'isGroup,name,threadId'), 'thân PUT đúng định dạng cũ')
  } finally { await w.close() }
})

test('Chromium 1.6.0: nhóm ẩn dạng "g…" không bao giờ lên CRM — PUT, khôi phục lựa chọn và dọn cục bộ đều dùng cùng quy tắc', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = []
    await w.launch(); await loggedIn(w); await w.pair()
    const uid = 'my-work-uid'
    await w.waitFor(async () => (await w.state()).connected, 'chưa kết nối')
    // (a) nhóm 123 đã thêm khi chưa ẩn; danh sách ẩn mới có g123 trước PUT → không body PUT nào chứa 123.
    await w.setStore({ selectedChats: [{ threadId: '123', isGroup: true, name: '123', lastAt: 0 }, { threadId: 'ok-1', isGroup: false, name: 'Mai', lastAt: 5 }], selectionPending: true })
    await w.run(w.sw, `chrome.storage.session.set({ hiddenIds: { ${JSON.stringify(uid)}: ['g123'] } }).then(() => 1)`)
    await w.run(w.sw, 'pushSelection().then(() => 1)')
    assert.ok(putBodies(crm).length >= 1)
    assert.ok(putBodies(crm).every(r => !JSON.stringify(r.body).includes('123')), 'body PUT chứa nhóm ẩn')
    // (b) pairRestore trả 123 khi danh sách ẩn có g123: không vào selectedChats.
    await w.run(w.sw, `load().then(s => applyChatsRestore(s, [{ threadId: '123', isGroup: true, name: '123' }, { threadId: 'ok-2', isGroup: false, name: 'Lan' }], new Set(['g123']))).then(() => 1)`)
    assert.deepEqual((await w.store('selectedChats')).map(c => c.threadId), ['ok-2'])
    // (c) dọn cục bộ theo danh sách ẩn mới.
    await w.setStore({ selectedChats: [{ threadId: '123', isGroup: true, name: '123' }, { threadId: 'ok-3', isGroup: false, name: 'Hoa' }], serverChats: ['group:123', 'direct:ok-3'] })
    await w.run(w.sw, 'sweepHidden().then(() => 1)')
    assert.deepEqual((await w.store('selectedChats')).map(c => c.threadId), ['ok-3'])
    assert.deepEqual(await w.store('serverChats'), ['direct:ok-3'])
  } finally { await w.close() }
})

test('Chromium 1.6.0: nâng cấp từ 1.5.3 — chỉ chat có lastAt > 0 được coi đã có tin; nhóm chỉ từ GET restore không', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo } = w
    zalo.hiddenIds = []; zalo.groupNames = {}
    await w.launch(); await loggedIn(w); await w.pair()
    await w.setStore({ msgSeenMigrated: null, msgSeen: null, selectedChats: [{ threadId: '123', isGroup: true, name: '123' }, { threadId: '456', isGroup: true, name: '456', lastAt: 1700000000000 }] })
    await w.run(w.sw, 'chrome.storage.local.remove(["msgSeenMigrated","msgSeen"]).then(() => migrateSeen()).then(() => 1)')
    assert.deepEqual((await w.store('msgSeen'))['my-work-uid'], ['group:456'])
    assert.equal(await w.store('msgSeenMigrated'), true)
    await w.run(w.sw, 'migrateSeen().then(() => 1)') // chỉ một lần
    assert.deepEqual((await w.store('msgSeen'))['my-work-uid'], ['group:456'])
  } finally { await w.close() }
})

test('Chromium 1.6.0: sự kiện danh sách hội thoại của thế hệ ghép cũ, UID lạ hoặc tài liệu lạ bị bỏ trước mọi ghi; chat ẩn bị lọc lại ở phần nền', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = ['5002']
    await w.launch(); await loggedIn(w); await w.pair()
    await sleep(3000) // lượt đọc thật (DB không có) đã qua
    const gen = (await w.store('pairGen'))
    const tabId = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(ts => ts[0].id)')
    const send = (patch, uid = 'my-work-uid') => w.run(w.sw, `onConversations(${JSON.stringify(uid)}, ${JSON.stringify({ ownerUid: uid, replayGen: gen, matched: true, read: 2, bad: 0, docId: 'doc-la', chats: [{ threadId: '4242', isGroup: false }, { threadId: '5002', isGroup: false }], ...patch })}, ${tabId}).then(() => 1)`)
    const counters = async () => (await w.report()).dongBo.dsHoiThoai
    const base = await counters()
    await send({ replayGen: gen - 1 }); await send({ replayGen: 'x' }); await send({}, 'uid-la')
    await sleep(300)
    let now = await counters()
    assert.equal(now.boQuaSaiTheHe - base.boQuaSaiTheHe, 3)
    await send({}) // đúng thế hệ nhưng docId không phải tài liệu đã báo danh sách ẩn
    await sleep(300)
    now = await counters()
    assert.equal(now.boQuaSaiTaiLieu - base.boQuaSaiTaiLieu, 1)
    assert.ok(!crm.channel('my-work-uid').chats.some(c => ['4242', '5002'].includes(c.threadId)))
    assert.deepEqual(putBodies(crm).filter(r => JSON.stringify(r.body).includes('4242')), [])
  } finally { await w.close() }
})

test('Chromium 1.6.0: tin thật của nhóm xoá khoá chỉ-từ-danh-sách ở mọi dạng mã (g123 và 123), hai tab vẫn PUT và POST được', { timeout: 240000 }, async () => {
  const w = await createWorld()
  try {
    const { zalo, crm } = w
    zalo.hiddenIds = []
    await w.launch(); await loggedIn(w)
    await seedList(w, 'my-work-uid', [conv('g123', true), conv('456', true)])
    await w.pair()
    await w.waitFor(() => ['123', '456'].every(id => crm.channel('my-work-uid').chats.some(c => c.threadId === id)), 'chưa nhập danh sách', 20000)
    assert.deepEqual((await w.store('listOnly'))['my-work-uid'].sort(), ['group:123', 'group:456'])
    const second = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'ensureTabs().then(() => tabs.size)')) === 2, 'chưa thấy tab thứ hai')
    await sleep(1500)
    const t0 = Date.now()
    await w.touchGroups(['g123', '456']) // nhóm nhập dạng 123 nhận tin dạng g123, nhóm nhập dạng 456 nhận tin dạng 456 (và dạng ngược lại)
    await w.waitFor(async () => !((await w.store('listOnly')) || {})['my-work-uid']?.length, 'listOnly còn khoá', 8000)
    const seen = (await w.store('msgSeen'))['my-work-uid']
    for (const key of ['group:123', 'group:g123', 'group:456']) assert.ok(seen.includes(key), `msgSeen thiếu ${key}: ${JSON.stringify(seen)}`)
    await w.waitFor(() => crm.accepted.length >= 2, 'POST tin không tới CRM khi hai tab', 8000)
    assert.ok(Date.now() - t0 < 12000)
    await w.closeTab(second)
  } finally { await w.close() }
})

test('Chromium 1.6.0: nhập danh sách bị bỏ khi đang khôi phục hoặc chưa biết danh sách ẩn — đếm lý do, không đổi lựa chọn, không PUT', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    const { crm } = w
    await w.launch(); await loggedIn(w); await w.pair()
    await sleep(2500)
    const gen = await w.store('pairGen')
    const tabId = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(ts => ts[0].id)')
    const docId = (await w.run(w.sw, 'chrome.storage.session.get("hiddenDocs").then(x => JSON.stringify(x.hiddenDocs))')) && JSON.parse(await w.run(w.sw, 'chrome.storage.session.get("hiddenDocs").then(x => JSON.stringify(x.hiddenDocs))'))[tabId].docId
    const send = () => w.run(w.sw, `onConversations('my-work-uid', ${JSON.stringify({ ownerUid: 'my-work-uid', replayGen: gen, matched: true, read: 1, bad: 0, docId, chats: [{ threadId: '4242', isGroup: false }] })}, ${tabId}).then(() => 1)`)
    const counters = async () => (await w.report()).dongBo.dsHoiThoai
    const base = await counters(); const puts = putBodies(crm).length; const sel = JSON.stringify(await w.store('selectedChats'))
    await w.setStore({ pairRestore: { link: 'x', revision: 0, chats: [] } })
    await send(); await w.setStore({ pairRestore: null })
    await w.run(w.sw, 'chrome.storage.session.get("hiddenTabs").then(x => chrome.storage.session.set({ hiddenTabs: { ...x.hiddenTabs, [' + tabId + ']: "" } })).then(() => 1)')
    await send()
    await sleep(500)
    const now = await counters()
    assert.equal(now.boQuaDangKhoiPhuc - base.boQuaDangKhoiPhuc, 1)
    assert.equal(now.boQuaChuaBietAn - base.boQuaChuaBietAn, 1)
    assert.equal(JSON.stringify(await w.store('selectedChats')), sel)
    assert.equal(putBodies(crm).length, puts)
  } finally { await w.close() }
})

// Dựng trạng thái bảng dùng chung cho các ca phần nền.
const setupPanelFoundation = async () => {
  const w = await createWorld()
  w.zalo.hiddenIds = []
  await w.launch(); await loggedIn(w); await w.pair()
  const id = await w.run(w.sw, 'chrome.tabs.query({url: ZALO_URLS}).then(t => t[0].id)')
  const uid = w.zalo.uid
  // Chờ danh sách ẩn đầu tiên của hook tới và được áp dụng, để sự kiện ẩn đến muộn không đổi seq/khoá chat giữa chừng ca test.
  await w.waitFor(async () => await w.run(w.sw, `(hiddenRevision.get(${JSON.stringify(uid)}) || 0) > 0 && hiddenReady(${id}, ${JSON.stringify(uid)})`), 'chưa nhận danh sách ẩn đầu tiên')
  await w.run(w.sw, `runInTab(${id}, () => 1)`)
  await w.run(w.sw, `(async () => {
    panelUids.set(${id}, ${JSON.stringify(uid)}); hiddenLatest.set(${JSON.stringify(uid)}, new Set())
    const x = await chrome.storage.session.get(['tabDocs', 'hiddenTabs'])
    x.hiddenTabs[${id}] = ${JSON.stringify(uid)}
    await chrome.storage.session.set({ tabDocs: x.tabDocs, hiddenTabs: x.hiddenTabs, hiddenIds: { [${JSON.stringify(uid)}]: [] } })
    await chrome.storage.local.set({ serverChats: ['direct:panel-a', 'direct:panel-b', 'group:123'] })
  })()`)
  const docId = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
  const panel = await w.target(`chrome-extension://${w.extId}/panel.html`)
  // Trang bảng vừa tạo có thể chưa có chrome.runtime: chờ trước khi hỏi.
  await w.waitFor(async () => await w.run(panel, '!!globalThis.chrome?.runtime?.sendMessage'), 'trang bảng chưa tải')
  const open = (chat, extra = {}, owner = uid) => w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(owner)}, ${JSON.stringify({ kind: 'open-chat', docId, ownerUid: owner, chat, ...extra })}).then(() => 1)`)
  const view = () => w.run(panel, `chrome.runtime.sendMessage({ type: 'panel-view', tabId: ${id} })`)
  const stored = () => w.run(w.sw, `chrome.storage.session.get('openChats').then(x => x.openChats?.[${id}] || null)`)
  return { w, id, uid, docId, open, view, stored }
}

test('Chromium 1.7.0 nền: chat hợp lệ, chat bị từ chối và dấu blocked bền', { timeout: 180000 }, async () => {
  const p = await setupPanelFoundation(); const { w, id, uid, open, view, stored } = p
  try {
    await open({ threadId: 'panel-a', isGroup: false })
    assert.equal((await stored()).threadId, 'panel-a')
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'open-chat', ownerUid:${JSON.stringify(uid)}, chat:null, blocked:true})})); 1`)
    await w.run(w.sw, `new Promise((resolve, reject) => { const until = Date.now() + 15000; const poll = async () => { const x = await chrome.storage.session.get('openChats'); if (x.openChats?.[${id}]?.blocked) return resolve(1); if (Date.now() > until) return reject(new Error('open-chat event timeout')); setTimeout(poll, 50) }; poll() })`)
    const blocked = await view()
    assert.equal(blocked.show, 'blocked'); assert.deepEqual(await view(), blocked)
    for (const [chat, owner] of [[{ threadId: 'outside', isGroup: false }, uid], [{ threadId: 'panel-a', isGroup: false }, 'other-uid']]) {
      await open(chat, {}, owner)
      assert.deepEqual(await stored(), { ownerUid: owner, blocked: true })
      const first = await view(), second = await view()
      assert.equal(first.show, 'blocked'); assert.deepEqual(second, first)
      assert.ok(!JSON.stringify(first).includes(chat.threadId))
    }
    await w.run(w.sw, `hiddenLatest.set(${JSON.stringify(uid)}, new Set(['panel-b'])); chrome.storage.session.set({hiddenIds:{[${JSON.stringify(uid)}]:['panel-b']}})`)
    await open({ threadId: 'panel-b', isGroup: false })
    assert.deepEqual(await stored(), { ownerUid: uid, blocked: true })
    assert.equal((await view()).show, 'blocked')
    await w.run(w.sw, `hiddenLatest.delete(${JSON.stringify(uid)})`)
    // Từ 1.9.9: chưa biết danh sách ẩn thì chờ (không hiện, không ghi mã chat vào storage), không đánh dấu bị chặn nữa.
    await open({ threadId: 'panel-a', isGroup: false })
    assert.equal(await stored() ?? null, null)
    const waiting = await view()
    assert.equal(waiting.show, 'blocked'); assert.equal(waiting.waiting, true); assert.ok(!JSON.stringify(waiting).includes('panel-a'))
    assert.ok(!w.crm.log.some(x => x.path.startsWith('panel/')))
    assert.ok(!(await w.run(w.sw, `chrome.storage.session.get('openChats').then(x => JSON.stringify(x))`)).includes('panel-a'))
    assert.ok(Number.isInteger(id))
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: ẩn sau khi mở và nhóm không có thẻ', { timeout: 180000 }, async () => {
  const { w, id, uid, open, view, stored } = await setupPanelFoundation()
  try {
    await open({ threadId: '123', isGroup: true })
    assert.equal((await view()).show, 'need-crm')
    await open({ threadId: 'panel-a', isGroup: false })
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:['panel-a']})})); 1`)
    await w.run(w.sw, `new Promise((resolve, reject) => { const until = Date.now() + 15000; const poll = () => { if (hiddenLatest.get(${JSON.stringify(uid)})?.has('panel-a')) return resolve(1); if (Date.now() > until) return reject(new Error('hidden event timeout')); setTimeout(poll, 50) }; poll() })`)
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.deepEqual(await stored(), { ownerUid: uid, blocked: true })
    // Danh sách ẩn vừa tới còn đang được áp dụng thì bảng thấy "đang chờ" trong chốc lát.
    await w.waitFor(async () => !(await view()).waiting, 'danh sách ẩn chưa áp dụng xong')
    const first = await view(), second = await view()
    assert.equal(first.show, 'blocked'); assert.deepEqual(second, first)
    assert.ok(!w.crm.log.some(x => x.path.startsWith('panel/')))
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: danh sách ẩn đến trong lúc open-chat chờ', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, view, stored } = await setupPanelFoundation()
  try {
    await w.run(w.sw, `globalThis.__panelHold = new Promise(r => globalThis.__panelRelease = r); runInTab(${id}, () => __panelHold); 1`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(docId)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-b',isGroup:false}}); 1`)
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:['panel-b']})})); 1`)
    await w.run(w.sw, `new Promise((resolve, reject) => { const until = Date.now() + 15000; const poll = () => { if (hiddenLatest.get(${JSON.stringify(uid)})?.has('panel-b')) return resolve(1); if (Date.now() > until) return reject(new Error('hidden event timeout')); setTimeout(poll, 50) }; poll() })`)
    await w.run(w.sw, '__panelRelease(); 1')
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.deepEqual(await stored(), { ownerUid: uid, blocked: true })
    assert.equal((await view()).show, 'blocked')
    assert.ok(!JSON.stringify(w.crm.log).includes('panel-b'))
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: open-chat cũ chờ khi UID đổi', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, stored } = await setupPanelFoundation()
  try {
    await w.run(w.sw, `globalThis.__panelHold = new Promise(r => globalThis.__panelRelease = r); runInTab(${id}, () => __panelHold); 1`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(docId)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-a',isGroup:false}}); 1`)
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'account', uid:'uid-new'})})); 1`)
    await w.run(w.sw, `new Promise((resolve, reject) => { const until = Date.now() + 15000; const poll = () => { if (panelUids.get(${id}) === 'uid-new') return resolve(1); if (Date.now() > until) return reject(new Error('account event timeout')); setTimeout(poll, 50) }; poll() })`)
    await w.run(w.sw, '__panelRelease(); 1')
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.equal(await stored(), null)
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: panel-view xếp trước xử lý danh sách ẩn trả reload', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, view, stored } = await setupPanelFoundation()
  try {
    await w.run(w.sw, `globalThis.__panelHold = new Promise(r => globalThis.__panelRelease = r); runInTab(${id}, () => __panelHold); 1`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(docId)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-b',isGroup:false}}); globalThis.__panelViewResult = panelView(${id}); receivePanelHidden(${JSON.stringify(uid)}, ['panel-b'], ${id}); __panelRelease(); 1`)
    assert.equal((await w.run(w.sw, '__panelViewResult')).show, 'reload')
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.deepEqual(await stored(), { ownerUid: uid, blocked: true })
    assert.equal((await view()).show, 'blocked')
    assert.ok(!JSON.stringify(w.crm.log).includes('panel-b'))
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: nhóm, ghi khách, lỗi 404 và xoá thẻ khi 401', { timeout: 180000 }, async () => {
  const { w, id, open, view } = await setupPanelFoundation()
  const customerId = '11111111-1111-4111-8111-111111111111'
  const tagId = '22222222-2222-4222-8222-222222222222'
  const token = 'panel-test-token'
  const send = message => w.run(w.sw, `panelAction(${JSON.stringify({ tabId: id, ...message })})`)
  try {
    w.crm.panelTokens.add(token)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: customerId }, staffName: 'Nhân viên', channelName: 'Kênh' })
    await w.run(w.sw, `chrome.storage.local.get('crmOrigin').then(x => chrome.storage.session.set({ panelAuth: { token: ${JSON.stringify(token)}, origin: x.crmOrigin, issuedAt: Date.now(), expiresAt: Date.now() + 3600000 } }))`)
    await open({ threadId: '123', isGroup: true })
    const group = await view()
    assert.equal(group.show, 'group')
    assert.equal(group.data.kind, 'group')
    assert.ok(w.crm.log.some(x => x.path.startsWith('panel/chat?') && x.path.includes('isGroup=true')))
    assert.equal((await send({ type: 'panel-tags', seq: group.seq })).error, 'stale')
    await open({ threadId: 'panel-a', isGroup: false })
    const customer = await view()
    assert.equal(customer.show, 'customer')
    const seq = customer.seq
    assert.equal((await send({ type: 'panel-note', seq, customerId, body: ' ghi chú ' })).ok, true)
    assert.equal((await send({ type: 'panel-tag', seq, customerId, tagId, on: true })).ok, true)
    assert.equal((await send({ type: 'panel-tag', seq, customerId, tagId, on: false })).ok, true)
    assert.ok(w.crm.log.some(x => x.method === 'POST' && x.path === `panel/customers/${customerId}/notes` && x.body.body === 'ghi chú'))
    assert.ok(w.crm.log.some(x => x.method === 'POST' && x.path === `panel/customers/${customerId}/tags/${tagId}`))
    assert.ok(w.crm.log.some(x => x.method === 'DELETE' && x.path === `panel/customers/${customerId}/tags/${tagId}`))
    w.crm.panelStatus = 404
    assert.equal((await send({ type: 'panel-tags', seq })).error, 'not-found')
    w.crm.panelStatus = 401
    assert.equal((await view()).show, 'need-crm')
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth || null)`), null)
    // Bỏ danh sách giả có sẵn để chỉ kiểm dữ liệu do lượt mở bảng tạo ra.
    await w.run(w.sw, `chrome.storage.local.set({ serverChats: [] })`)
    const report = JSON.stringify(await w.report())
    const local = JSON.stringify(await w.run(w.sw, 'chrome.storage.local.get(null)'))
    for (const value of ['panel-a', token]) { assert.ok(!report.includes(value)); assert.ok(!local.includes(value)) }
  } finally { await w.close() }
})

const panelTestAuth = async w => {
  const token = 'panel-test-private-token'
  w.crm.panelTokens.add(token)
  await w.run(w.sw, `chrome.storage.local.get('crmOrigin').then(x => chrome.storage.session.set({panelAuth:{token:${JSON.stringify(token)},origin:x.crmOrigin,issuedAt:Date.now(),expiresAt:Date.now()+3600000}}))`)
  return token
}

test('Chromium 1.7.0 nền: phản hồi chat cũ và thao tác sau khi ẩn hoặc mở nhóm', { timeout: 180000 }, async () => {
  const { w, id, uid, open, view } = await setupPanelFoundation()
  const customerId = '11111111-1111-4111-8111-111111111111'
  const send = msg => w.run(w.sw, `panelAction(${JSON.stringify({tabId:id,...msg})})`)
  let release
  try {
    await panelTestAuth(w)
    for (const [thread, name] of [['panel-a', 'A'], ['panel-b', 'B']]) w.crm.panelChats.set(thread, {kind:'customer',customer:{id:customerId,name}})
    await open({threadId:'panel-a',isGroup:false})
    const a = await view()
    w.crm.panelHold = new Promise(r => { release = r })
    await w.run(w.sw, `globalThis.__oldPanelView = panelView(${id}); 1`)
    await w.waitFor(() => w.crm.log.filter(x => x.path.includes('threadId=panel-a')).length >= 2, 'panel A chưa gửi')
    await open({threadId:'panel-b',isGroup:false})
    w.crm.panelHold = null
    const b = await view()
    assert.equal(b.data.customer.name, 'B')
    release(); release = null
    assert.equal((await w.run(w.sw, '__oldPanelView')).show, 'reload')
    assert.equal((await view()).data.customer.name, 'B')
    const beforeNote = w.crm.log.filter(r => r.path.startsWith('panel/')).length
    assert.equal((await send({type:'panel-note',seq:a.seq,customerId,body:'cũ'})).error, 'stale')
    assert.ok(!w.crm.log.slice(beforeNote).some(x => x.path.includes('/notes')))
    await w.run(w.sw, `receivePanelHidden(${JSON.stringify(uid)}, ['panel-b'], ${id}); runInTab(${id}, () => 1)`)
    const beforeHidden = w.crm.log.filter(r => r.path.startsWith('panel/')).length
    assert.equal((await send({type:'panel-quick-replies',seq:b.seq})).error, 'stale')
    assert.equal(w.crm.log.filter(r => r.path.startsWith('panel/')).length, beforeHidden)
    await open({threadId:'123',isGroup:true})
    const group = await view()
    const beforeGroup = w.crm.log.filter(r => r.path.startsWith('panel/')).length
    assert.equal((await send({type:'panel-tags',seq:group.seq})).error, 'stale')
    assert.equal(w.crm.log.filter(r => r.path.startsWith('panel/')).length, beforeGroup)
  } finally { release?.(); await w.close() }
})

test('Chromium 1.7.0 nền: blocked phát thông báo và giữ seq', { timeout: 180000 }, async () => {
  const { w, id, open, view } = await setupPanelFoundation()
  try {
    await open({threadId:'panel-a',isGroup:false})
    await w.run(w.popup, `globalThis.__panelEvents = []; chrome.runtime.onMessage.addListener(m => { if (m.type === 'panel-changed') __panelEvents.push(m) }); 1`)
    const panelCalls = () => w.crm.log.filter(r => r.path.startsWith('panel/')).length
    const before = panelCalls()
    await open(null, {blocked:true})
    await w.waitFor(async () => (await w.run(w.popup, '__panelEvents.length')) > 0, 'thiếu panel-changed')
    const first = await view(), second = await view()
    assert.equal(first.show, 'blocked'); assert.equal(second.show, 'blocked'); assert.equal(first.seq, second.seq)
    assert.equal(panelCalls(), before)
    assert.ok((await w.run(w.popup, '__panelEvents')).some(x => x.tabId === id))
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: seq riêng theo tab', { timeout: 180000 }, async () => {
  const { w, id, uid, open, view } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    const customerId = '11111111-1111-4111-8111-111111111111'
    w.crm.panelChats.set('panel-a', {kind:'customer',customer:{id:customerId}})
    const target = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(x=>x.length)')) >= 2, 'thiếu tab thứ hai')
    const id2 = await w.run(w.sw, `chrome.tabs.query({url:ZALO_URLS}).then(x=>x.find(t=>t.id!==${id}).id)`)
    await w.waitFor(async () => !!(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs?.[${id2}]?.docId || null)`)), 'thiếu docId tab hai')
    const doc2 = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs[${id2}].docId)`)
    await w.run(w.sw, `(async()=>{panelUids.set(${id2},${JSON.stringify(uid)}); const x=await chrome.storage.session.get('hiddenTabs'); x.hiddenTabs[${id2}]=${JSON.stringify(uid)}; await chrome.storage.session.set({hiddenTabs:x.hiddenTabs})})()`)
    await w.run(w.sw, `receivePanelOpen(${id2},${JSON.stringify(uid)},${JSON.stringify({docId:doc2,ownerUid:uid,chat:{threadId:'panel-a',isGroup:false}})})`)
    const second = await w.run(w.sw, `panelView(${id2})`)
    await open({threadId:'panel-a',isGroup:false})
    const first = await view()
    assert.equal(first.tabId, id); assert.ok(first.seq > second.seq)
    const before = w.crm.log.filter(r => r.path.startsWith('panel/')).length
    assert.equal((await w.run(w.sw, `panelAction(${JSON.stringify({type:'panel-note',tabId:id2,seq:first.seq,customerId,body:'x'})})`)).error, 'stale')
    assert.equal(w.crm.log.filter(r => r.path.startsWith('panel/')).length, before)
    await w.closeTab(target)
  } finally { await w.close() }
})

test('Chromium 1.7.0 nền: cổng CRM, đổi thẻ, xoá thẻ và dữ liệu riêng', { timeout: 180000 }, async () => {
  const { w, open } = await setupPanelFoundation()
  let release
  try {
    await w.run(w.sw, 'clearPanelAuth()')
    const targets = (await w.call('Target.getTargets')).result.targetInfos
    const crmTarget = targets.find(x => x.type === 'page' && x.url.startsWith(`http://127.0.0.1:${w.crm.port}/`))
    assert.ok(crmTarget)
    const page = await w.attach(crmTarget.targetId)
    await w.run(page, `globalThis.__testMessages=[]; globalThis.__testPort=chrome.runtime.connect(${JSON.stringify(w.extId)},{name:'vni-crm/1'}); __testPort.onMessage.addListener(m=>{__testMessages.push(m); if(m.type==='ready') __testPort.postMessage({type:'hello',protocol:1,canPair:true})}); 1`)
    await w.waitFor(async () => (await w.run(page, `__testMessages.some(m=>m.type==='panel-request')`)), 'thiếu panel-request')
    const request = await w.run(page, `__testMessages.find(m=>m.type==='panel-request')`)
    const grant = w.crm.panelGrants.issue(request.challenge)
    const tokensBefore = w.crm.panelTokens.size
    w.crm.panelHold = new Promise(r => { release = r })
    await w.run(page, `__testPort.postMessage(${JSON.stringify({type:'panel-grant',requestId:request.requestId,grant})}); 1`)
    await w.waitFor(() => w.crm.log.some(x => x.path === 'panel/token' && x.body?.grant === grant), 'thiếu POST panel/token')
    const exchange = w.crm.log.find(x => x.path === 'panel/token' && x.body?.grant === grant)
    assert.equal(createHash('sha256').update(exchange.body.verifier).digest('base64url'), request.challenge)
    const epoch = await w.run(w.sw, 'panelEpoch')
    await w.run(page, `__testPort.postMessage({type:'panel-clear'}); 1`)
    await w.waitFor(async () => (await w.run(w.sw, 'panelEpoch')) > epoch, 'panel-clear chưa được xử lý')
    w.crm.panelHold = null; release(); release = null
    await w.waitFor(() => w.crm.panelTokens.size > tokensBefore, 'CRM chưa trả token')
    await w.run(w.sw, `new Promise(r=>setTimeout(r,300))`)
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x=>x.panelAuth || null)`), null)
    // Một hello mới sau khi lượt đổi cũ kết thúc yêu cầu thẻ mới.
    await w.waitFor(async () => !(await w.run(w.sw, 'panelRequesting')), 'lượt đổi cũ chưa kết thúc')
    await w.run(page, `__testPort.postMessage({type:'hello',protocol:1,canPair:true}); 1`)
    await w.waitFor(async () => (await w.run(page, `__testMessages.filter(m=>m.type==='panel-request').length`)) >= 2, 'thiếu yêu cầu thẻ mới')
    const next = await w.run(page, `__testMessages.filter(m=>m.type==='panel-request').at(-1)`)
    const grant2 = w.crm.panelGrants.issue(next.challenge)
    await w.run(page, `__testPort.postMessage(${JSON.stringify({type:'panel-grant',requestId:next.requestId,grant:grant2})}); 1`)
    await w.waitFor(async () => !!(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth || null)`)), 'chưa lưu panelAuth')
    const auth = await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x=>x.panelAuth)`)
    const exchange2 = w.crm.log.find(x => x.path === 'panel/token' && x.body?.grant === grant2)
    assert.equal(createHash('sha256').update(exchange2.body.verifier).digest('base64url'), next.challenge)
    await open({threadId:'panel-a',isGroup:false})
    await w.run(w.sw, `chrome.storage.local.set({serverChats:[]})`)
    const report = JSON.stringify(await w.report()), local = await w.allStorage()
    for (const secret of ['panel-a', auth.token, grant, grant2, exchange.body.verifier, exchange2.body.verifier]) {
      assert.ok(!report.includes(secret), 'báo cáo chứa dữ liệu riêng')
      assert.ok(!local.includes(secret), 'storage.local chứa dữ liệu riêng')
    }
    await w.run(page, `__testPort.postMessage({type:'panel-clear'}); 1`)
    await w.waitFor(async () => !(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x=>x.panelAuth || null)`)), 'thẻ chưa bị xoá')
    const wrong = await w.run(w.zaloTab, `(async()=>{const messages=[]; try { const p=chrome.runtime.connect(${JSON.stringify(w.extId)},{name:'vni-crm/1'}); p.onMessage.addListener(m=>messages.push(m)); p.onDisconnect.addListener(()=>void chrome.runtime.lastError); try { p.postMessage({type:'hello',protocol:1,canPair:true}) } catch {} } catch {} await new Promise(r=>setTimeout(r,500)); return messages})()`)
    assert.ok(!wrong.some(m => m.type === 'panel-request'))
  } finally { release?.(); await w.close() }
})

// Trang thật dùng tab đang hoạt động; tham số tab giúp kiểm tra trang như một tab tiện ích.
/** Ghi qua `locked` như phần nền: ghi thẳng thì một lần `refreshSetup` đang chạy có thể ghi đè mất. */
const setupDone = async (w, uid) => {
  await w.run(w.sw, `locked(async () => { const { setup = {} } = await chrome.storage.local.get('setup'); await chrome.storage.local.set({ setup: { ...setup, [${JSON.stringify(uid)}]: { status: 'done', groups: [], startedAt: Date.now(), syncedAt: Date.now() } } }) }).then(() => { announce(); return 1 })`)
}

const panelScreen = async (w, page, tile) => {
  await w.waitFor(async () => await w.run(page, '!!globalThis.chrome?.runtime?.sendMessage'), 'trang bảng chưa tải')
  await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="${tile}"]:not(.off)')`), `chưa hiện ô ${tile}`)
  await w.run(page, `document.querySelector('[data-tile="${tile}"]').click(); 1`)
}
const panelHome = async (w, page) => {
  await w.run(page, `[...document.querySelectorAll('button')].find(b => b.classList.contains('head')).click(); 1`)
  await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="replies"]')`), 'chưa về màn ô')
}

test('Chromium 1.7.0: trang khách, chép tin mẫu, ghi chú, gỡ thẻ và quyền Viewer', { timeout: 180000 }, async () => {
  const { w, id, open } = await setupPanelFoundation()
  const customerId = '11111111-1111-4111-8111-111111111111'
  const tagId = '22222222-2222-4222-8222-222222222222'
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', canWrite: true, staffName: 'Lan', channelName: 'Trang', customer: { id: customerId, displayName: 'An', phoneE164: '+841234', tags: [{ id: tagId, name: 'Tư vấn' }] }, notes: Array.from({ length: 5 }, (_, i) => ({ body: `Ghi chú ${i}` })) })
    w.crm.panelReplies = [{ title: 'Chào', content: 'Chào {ten_khach} từ {ten_nhan_vien} tại {ten_trang}' }]
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Ghi chú 4'), 'chưa hiện khách')
    const text = await w.run(page, 'document.body?.textContent || ""')
    for (const expected of ['Khách CRM', 'An', '+841234', 'Tư vấn', 'Ghi chú 0', 'Ghi chú 1', 'Ghi chú 2', 'Ghi chú 3', 'Ghi chú 4', 'Ghi chú cho An']) assert.ok(text.includes(expected))
    // Ghi lại writeText vì trang kiểm thử không cần quyền đọc bộ nhớ tạm.
    await w.run(page, `navigator.clipboard.writeText = async text => { window.__copied = text }; 1`)
    await panelHome(w, page)
    await panelScreen(w, page, 'replies')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Chép'), 'chưa hiện tin mẫu')
    await w.run(page, `[...document.querySelectorAll('button')].find(x => x.textContent === 'Chép').click(); 1`)
    await w.waitFor(async () => (await w.run(page, 'window.__copied')) === 'Chào An từ Lan tại Trang', 'chép sai')
    assert.ok((await w.run(page, 'document.body?.textContent || ""')).includes('Đã chép, dán vào Zalo để gửi'))
    await panelHome(w, page)
    await panelScreen(w, page, 'customer')
    await w.run(page, `document.querySelector('textarea').value='Mới'; [...document.querySelectorAll('button')].find(x=>x.textContent==='Lưu').click(); 1`)
    await w.waitFor(() => w.crm.log.some(x => x.path === `panel/customers/${customerId}/notes` && x.body.body === 'Mới'), 'thiếu ghi chú')
    await w.waitFor(async () => !!(await w.run(page, `[...document.querySelectorAll('button')].find(x=>x.textContent==='×')`)), 'chưa hiện thẻ')
    await w.run(page, `[...document.querySelectorAll('button')].find(x=>x.textContent==='×').click(); 1`)
    await w.waitFor(() => w.crm.log.some(x => x.method === 'DELETE' && x.path === `panel/customers/${customerId}/tags/${tagId}`), 'thiếu gỡ thẻ')
    w.crm.panelChats.get('panel-a').canWrite = false
    await open({ threadId: 'panel-a', isGroup: false })
    await w.waitFor(async () => !(await w.run(page, `!!document.querySelector('textarea')`)), 'Viewer còn ô ghi chú')
    assert.equal(await w.run(page, `[...document.querySelectorAll('button')].some(x=>x.textContent==='×')`), false)
  } finally { await w.close() }
})

test('Chromium: danh sách ẩn vượt giới hạn khoá bảng đang mở', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Khách A'), 'chưa hiện A')
    const count = w.crm.log.filter(x => x.path.startsWith('panel/')).length
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:[...Array.from({length:5000}, (_, i) => 'hidden-' + i), 'panel-a']})})); 1`)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Không hiện cho chat này'), 'bảng chưa bị khoá')
    await sleep(1000)
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, count)
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Khách A'))
    assert.notEqual((JSON.parse(await w.allSession()).hiddenTabs || {})[id], uid)
    // Bảng hỏi lại sau khi cổng đã đóng vẫn phải ghi là bị chặn, không phải "đang chờ" (chờ thêm cũng không có danh sách).
    const text = () => w.run(page, 'document.body.textContent')
    await w.run(w.sw, `bumpPanel(${id}); 1`)
    await sleep(1500)
    assert.ok((await text()).includes('Không hiện cho chat này'), await text())
    // Bấm chat khác lúc này: chưa hiện gì; có danh sách đủ thì bảng tự mở chat vừa bấm.
    w.crm.panelChats.set('panel-b', { kind: 'customer', customer: { id: '22222222-2222-4222-8222-222222222222', displayName: 'Khách B' } })
    await open({ threadId: 'panel-b', isGroup: false })
    await sleep(1500)
    assert.ok((await text()).includes('Không hiện cho chat này') && !(await text()).includes('Khách B'), await text())
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, count)
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:['panel-a']})})); 1`)
    await w.waitFor(async () => (await text()).includes('Khách B'), 'có danh sách đủ mà bảng chưa mở chat vừa bấm')
  } finally { await w.close() }
})

test('Chromium: danh sách ẩn vượt giới hạn ở một tab khoá bảng của tab cùng UID khác', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    const target = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(x=>x.length)')) >= 2, 'thiếu tab thứ hai')
    const id2 = await w.run(w.sw, `chrome.tabs.query({url:ZALO_URLS}).then(x=>x.find(t=>t.id!==${id}).id)`)
    await w.waitFor(async () => !!(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs?.[${id2}]?.docId || null)`)), 'thiếu docId tab hai')
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id2}, ${JSON.stringify(uid)})`), 'tab hai chưa có danh sách ẩn')
    const doc2 = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs[${id2}].docId)`)
    await w.run(w.sw, `panelUids.set(${id2}, ${JSON.stringify(uid)}); 1`)
    // Tab một báo danh sách vượt giới hạn, chat panel-a ở vị trí 5.001 (bị cắt khỏi danh sách lưu).
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:[...Array.from({length:5000}, (_, i) => 'hidden-' + i), 'panel-a']})})); 1`)
    await w.waitFor(async () => (JSON.parse(await w.allSession()).hiddenTabs || {})[id] !== uid, 'tab một chưa về trạng thái chờ')
    await w.run(w.sw, 'hiddenLatest.delete(' + JSON.stringify(uid) + '); hiddenLatest.set(' + JSON.stringify(uid) + ', new Set()); 1') // giả lập background chỉ còn tập đã cắt, không có panel-a
    const before = w.crm.log.filter(x => x.path.startsWith('panel/')).length
    await w.run(w.sw, `receivePanelOpen(${id2},${JSON.stringify(uid)},${JSON.stringify({kind:'open-chat',docId:doc2,ownerUid:uid,chat:{threadId:'panel-a',isGroup:false}})}).then(() => 1)`)
    const view = await w.run(w.sw, `panelView(${id2})`)
    assert.equal(view.show, 'blocked')
    await sleep(1000)
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, before)
    assert.ok(!JSON.stringify(view).includes('Khách A'))
    await w.closeTab(target)
  } finally { await w.close() }
})

test('Chromium: danh sách ẩn vượt giới hạn rồi đóng tab nguồn vẫn khoá bảng tab còn lại tới khi tải trang mới', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    const target = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(x=>x.length)')) >= 2, 'thiếu tab thứ hai')
    const id2 = await w.run(w.sw, `chrome.tabs.query({url:ZALO_URLS}).then(x=>x.find(t=>t.id!==${id}).id)`)
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id2}, ${JSON.stringify(uid)})`), 'tab hai chưa có danh sách ẩn')
    const second = await w.attach(target)
    // Thêm 60 tài liệu giả xếp sau tài liệu thật trong tabDocs: dấu phải giữ đủ mọi tài liệu hiện hành, không cắt bớt.
    await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => chrome.storage.session.set({ tabDocs: { ...x.tabDocs, ...Object.fromEntries(Array.from({ length: 60 }, (_, i) => [2000000000 + i, { docId: 'gia-' + i, docOrigin: 1 }])) } })).then(() => 1)`)
    // Tab hai báo danh sách vượt giới hạn có panel-a ở vị trí 5.001, rồi đóng.
    await w.run(second, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:[...Array.from({length:5000}, (_, i) => 'hidden-' + i), 'panel-a']})})); 1`)
    await w.waitFor(async () => !!(JSON.parse(await w.allSession()).hiddenIncomplete || {})[uid], 'chưa ghi dấu danh sách chưa đủ')
    assert.notEqual((JSON.parse(await w.allSession()).hiddenTabs || {})[id], uid) // gate tab một cũng đóng
    const doc1 = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
    assert.ok(JSON.parse(await w.allSession()).hiddenIncomplete[uid].docs.includes(doc1), 'dấu thiếu tài liệu tab một')
    await w.closeTab(target)
    await w.waitFor(async () => (await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(x=>x.length)')) === 1, 'tab hai chưa đóng')
    // Giả lập đồng hồ hệ thống bị chỉnh lùi: lúc ghi dấu nhỏ hơn docOrigin của tài liệu cũ. Tài liệu cũ vẫn không mở được gate.
    await w.run(w.sw, `chrome.storage.session.get('hiddenIncomplete').then(x => chrome.storage.session.set({ hiddenIncomplete: { ...x.hiddenIncomplete, [${JSON.stringify(uid)}]: { ...x.hiddenIncomplete[${JSON.stringify(uid)}], at: 0 } } })).then(() => 1)`)
    // Tab một phát lại danh sách cũ (cùng tài liệu, không có panel-a): gate vẫn đóng.
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:[]})})); 1`)
    await sleep(1000)
    assert.notEqual((JSON.parse(await w.allSession()).hiddenTabs || {})[id], uid)
    const docId = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
    const before = w.crm.log.filter(x => x.path.startsWith('panel/')).length
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, ${JSON.stringify({ kind: 'open-chat', docId, ownerUid: uid, chat: { threadId: 'panel-a', isGroup: false } })}).then(() => 1)`)
    const view = await w.run(w.sw, `panelView(${id})`)
    assert.equal(view.show, 'blocked')
    await sleep(1000)
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, before)
    // Tải lại tab một: tài liệu mới đọc lại danh sách ẩn (đủ), dấu được xoá và gate mở lại.
    await w.run(w.zaloTab, 'location.reload(); 1')
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id}, ${JSON.stringify(uid)})`), 'gate chưa mở lại sau khi tải trang mới')
    assert.ok(!(JSON.parse(await w.allSession()).hiddenIncomplete || {})[uid])
  } finally { await w.close() }
})

test('Chromium: dọn tab đã đóng theo danh sách tab cũ không xoá tài liệu của tab vừa mở', { timeout: 180000 }, async () => {
  const { w, id } = await setupPanelFoundation()
  try {
    await w.waitFor(async () => !!(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs?.[${id}]?.docId || null)`)), 'thiếu docId tab')
    // Hai lần tabs.query đầu của checkTabs trả ảnh chụp cũ chưa có tab này (tab mở sau lúc Chrome chụp danh sách).
    await w.run(w.sw, `(() => { const query = chrome.tabs.query.bind(chrome.tabs); let stale = 2; chrome.tabs.query = (...args) => stale-- > 0 ? Promise.resolve([]) : query(...args); return 1 })()`)
    await w.run(w.sw, 'checkTabs().then(() => locked(async () => 1))')
    const session = JSON.parse(await w.allSession())
    assert.ok(session.tabDocs?.[id]?.docId, 'việc dọn đã xoá tài liệu của tab còn mở')
  } finally { await w.close() }
})

test('Chromium: 404 panel chat hiển thị ổn định không lặp request', { timeout: 180000 }, async () => {
  const { w, id, open } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    w.crm.panelStatus = 404
    const count = w.crm.log.filter(x => x.path.startsWith('panel/chat?')).length
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Chưa có trong CRM'), 'chưa hiện trạng thái 404')
    await sleep(3000)
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/chat?')).length - count, 1)
    assert.ok((await w.run(page, 'document.body.textContent')).includes('Chưa có trong CRM'))
  } finally { await w.close() }
})

test('Chromium 1.7.0: trạng thái thiếu thẻ, chat ẩn và nhóm', { timeout: 180000 }, async () => {
  const { w, id, open } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Mở CRM và đăng nhập để xem thông tin khách'), 'chưa báo thiếu thẻ')
    assert.ok(!w.crm.log.some(x => x.path.startsWith('panel/chat')))
    await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Chưa có trong CRM'), 'chưa tải chat')
    const count = w.crm.log.filter(x => x.path.startsWith('panel/')).length
    await open(null, { blocked: true })
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Không hiện cho chat này'), 'chưa xoá chat ẩn')
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, count)
    w.crm.panelReplies = [{ title: 'Nhóm', content: 'Kênh {ten_trang}' }]
    await open({ threadId: '123', isGroup: true })
    await panelHome(w, page)
    await panelScreen(w, page, 'replies')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Chép'), 'chưa hiện tin mẫu nhóm')
    await w.run(page, `navigator.clipboard.writeText=async text=>{window.__copied=text}; [...document.querySelectorAll('button')].find(b=>b.textContent==='Chép').click(); 1`)
    await w.waitFor(async () => await w.run(page, 'window.__copied') === 'Kênh Kênh', 'sai tên kênh nhóm')
    const text = await w.run(page, 'document.body?.textContent || ""')
    assert.ok(!text.includes('Khách CRM')); assert.ok(!text.includes('Ghi chú'))
  } finally { await w.close() }
})

test('Chromium 1.7.0: bấm hàng thật rồi bấm ảnh đại diện hoặc hàng không có mã xoá khách', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    w.zalo.hiddenIds = []
    await w.launch(); await loggedIn(w)
    await seedList(w, w.zalo.uid, ['100001', '100002', '100003', '100004'].map(x => conv(x)))
    await w.pair()
    await setupDone(w, w.zalo.uid)
    await w.waitFor(async () => (await w.report()).dongBo.dsHoiThoai.soHopLe === 4, 'chưa đọc danh sách', 20000)
    await panelTestAuth(w)
    await w.waitFor(async () => (await w.store('serverChats'))?.includes('direct:100001'), 'chưa đồng bộ chat')
    const customerId = '11111111-1111-4111-8111-111111111111'
    w.crm.panelChats.set('100001', { kind: 'customer', canWrite: true, customer: { id: customerId, displayName: 'Khách thử', tags: [] } })
    const id = await w.run(w.sw, 'chrome.tabs.query({url: ZALO_URLS}).then(t => t[0].id)')
    await w.run(w.zaloTab, `(() => { const list = document.createElement('div'); list.id='panel-test-list'; for (const id of ['100001','100002','100003','100004']) { const row=document.createElement('div'); row.setAttribute('anim-data-id',id); row.style.cssText='width:300px;height:35px'; row.textContent=id; list.append(row) } document.body.prepend(list); const avatar=document.createElement('div'); avatar.id='panel-test-avatar'; avatar.setAttribute('anim-data-id','100002'); avatar.style.cssText='width:40px;height:35px'; document.body.append(avatar); const blank=document.createElement('div'); blank.id='panel-test-blank'; blank.style.cssText='width:300px;height:35px'; document.body.append(blank); })(); 1`)
    const click = async selector => {
      const point = await w.run(w.zaloTab, `(() => { const r=document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect(); return {x:r.x+r.width/2,y:r.y+r.height/2} })()`)
      await w.call('Input.dispatchMouseEvent', { type: 'mousePressed', ...point, button: 'left', clickCount: 1 }, w.zaloTab)
      await w.call('Input.dispatchMouseEvent', { type: 'mouseReleased', ...point, button: 'left', clickCount: 1 }, w.zaloTab)
    }
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    let enteredCustomer = false
    for (const selector of ['#panel-test-avatar', '#panel-test-blank']) {
      await click('#panel-test-list div:first-child')
      if (!enteredCustomer) { await panelScreen(w, page, 'customer'); enteredCustomer = true }
      await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'chưa hiện khách sau cú bấm')
      const writes = w.crm.log.filter(x => x.path.startsWith('panel/customers/') && x.method !== 'GET').length
      await click(selector)
      await w.waitFor(async () => !(await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'chưa xoá khách')
      assert.equal(await w.run(page, `[...document.querySelectorAll('button')].some(b => b.textContent === 'Lưu')`), false)
      assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/customers/') && x.method !== 'GET').length, writes)
    }
    await click('#panel-test-list div:first-child')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'chưa hiện lại khách')
    // Trang đổi địa chỉ tại chỗ: không chắc chat nào còn mở nên bỏ trống, bấm lại vào chat thì nhận lại đúng khách.
    await w.run(w.zaloTab, `history.pushState({}, '', '?doi=1'); 1`)
    await w.waitFor(async () => !(await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'đổi địa chỉ mà chưa xoá khách')
    await sleep(1500)
    assert.ok(!(await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'))
    await click('#panel-test-list div:first-child')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'đổi địa chỉ xong bấm lại mà không nhận chat')
    await w.run(w.zaloTab, `window.pushHidden(['100002']); 1`)
    await w.waitFor(async () => (await w.run(w.sw, `chrome.storage.session.get('hiddenIds').then(x=>JSON.stringify(x.hiddenIds))`)).includes('100002'), 'chưa nhận danh sách ẩn')
    await sleep(500)
    const requests = w.crm.log.filter(x => x.path.startsWith('panel/')).length
    await click('#panel-test-list div:nth-child(2)')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Không hiện cho chat này'), 'chưa chặn chat ẩn')
    assert.ok(!(await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'))
    assert.equal(w.crm.log.filter(x => x.path.startsWith('panel/')).length, requests)
    const report = JSON.stringify(await w.report())
    assert.ok(!report.includes('100001')); assert.ok(!report.includes('panel-test-private-token'))
  } finally { await w.close() }
})

test('Chromium 1.7.0: phản hồi ghi chú và tin mẫu cũ không thay khách mới', { timeout: 180000 }, async () => {
  const { w, id, open } = await setupPanelFoundation()
  const customerId = '11111111-1111-4111-8111-111111111111'
  let release
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    for (const [thread, name] of [['panel-a', 'Khách A'], ['panel-b', 'Khách B']]) w.crm.panelChats.set(thread, { kind: 'customer', canWrite: true, customer: { id: customerId, displayName: name, tags: [] }, notes: [{ body: `Ghi ${name}` }] })
    w.crm.panelReplies = [{ title: 'Tin A', content: 'Tin A' }]
    await open({ threadId: 'panel-a', isGroup: false })
    const held = new Promise(r => { release = r })
    w.crm.panelHoldFor = (path, method) => path === 'panel/quick-replies' || (method === 'POST' && path.endsWith('/notes')) ? held : null
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách A'), 'chưa hiện A')
    await panelHome(w, page)
    await panelScreen(w, page, 'replies')
    await w.waitFor(() => w.crm.log.some(x => x.path === 'panel/quick-replies'), 'chưa gửi lời tin mẫu A')
    await panelHome(w, page)
    await panelScreen(w, page, 'customer')
    const oldCalls = w.crm.log.length
    await w.run(page, `document.querySelector('textarea').value='Ghi cũ'; [...document.querySelectorAll('button')].find(b=>b.textContent==='Lưu').click(); 1`)
    await w.waitFor(() => w.crm.log.slice(oldCalls).some(x => x.path.endsWith('/notes')), 'chưa gửi ghi chú A')
    w.crm.panelHoldFor = null; w.crm.panelReplies = [{ title: 'Tin B', content: 'Tin B' }]
    await open({ threadId: 'panel-b', isGroup: false })
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách B'), 'chưa hiện B')
    await panelHome(w, page)
    await panelScreen(w, page, 'replies')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Tin B'), 'chưa hiện tin B')
    release(); release = null
    await sleep(500)
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Tin A'))
    await panelHome(w, page)
    await panelScreen(w, page, 'customer')
    const text = await w.run(page, 'document.body?.textContent || ""')
    assert.ok(text.includes('Khách B')); assert.ok(text.includes('Ghi Khách B')); assert.ok(!text.includes('Khách A')); assert.ok(!text.includes('Tin A'))
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: manifest và cấu hình bảng bên mặc định', { timeout: 180000 }, async () => {
  const w = await createWorld({ initialUrl: 'http://example.com/' })
  try {
    await w.launch()
    const manifest = await w.run(w.popup, 'chrome.runtime.getManifest()')
    assert.equal(manifest.version, '1.20.0')
    assert.equal(manifest.action.default_popup, undefined)
    assert.equal((await w.run(w.sw, 'chrome.sidePanel.getPanelBehavior()')).openPanelOnActionClick, false)
    assert.ok(manifest.permissions.includes('sidePanel')); assert.ok(manifest.permissions.includes('clipboardWrite'))
    assert.equal(manifest.side_panel, undefined)
    const original = JSON.parse(readFileSync(new URL('../manifest.json', import.meta.url), 'utf8'))
    assert.equal(original.content_security_policy.extension_pages, "default-src 'self'; script-src 'self'; object-src 'none'; base-uri 'none'; img-src 'self' https://*.zadn.vn; connect-src http://localhost:5173 https://crm.vni.edu.vn")
    // Tab example.com được mở khi Chromium khởi động; DNS bị chặn trong thế giới giả.
    // Tiện ích không có quyền "tabs" hay quyền host example.com nên không đọc được URL của tab này:
    // lấy mọi tab không phải trang tiện ích và không phải tab Zalo (gồm tab example.com mở lúc khởi động).
    const others = await w.run(w.sw, `Promise.all([chrome.tabs.query({}), chrome.tabs.query({url:ZALO_URLS})]).then(([all,zalo])=>all.filter(x=>!zalo.some(z=>z.id===x.id) && !(x.url||x.pendingUrl||'').startsWith('chrome-extension://')).map(x=>x.id))`)
    assert.ok(others.length >= 1)
    // Mọi tab không phải Zalo có sẵn lúc nạp tiện ích (gồm tab example.com) đều tắt bảng bên.
    for (const tabId of others) assert.equal((await w.run(w.popup, `chrome.sidePanel.getOptions({tabId:${tabId}})`)).enabled, false)
    // Tab Zalo mở sau khi nạp tiện ích (Zalo giả của thế giới test, theo mẫu ZALO_URLS) phải bật bảng bên.
    await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(t=>t.length)')) > 0, 'chưa thấy tab Zalo')
    const zaloId = await w.run(w.sw, 'chrome.tabs.query({url:ZALO_URLS}).then(t=>t[0].id)')
    await w.waitFor(async () => (await w.run(w.popup, `chrome.sidePanel.getOptions({tabId:${zaloId}})`)).enabled === true, 'chưa bật bảng bên tab Zalo')
    const zaloOptions = await w.run(w.popup, `chrome.sidePanel.getOptions({tabId:${zaloId}})`)
    assert.equal(zaloOptions.enabled, true); assert.equal(zaloOptions.path, 'panel.html')
  } finally { await w.close() }
})

test('Chromium 1.7.0: đổi tab khi phản hồi cũ đang chờ, lưu vào khách tab mới', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  const customerA = '11111111-1111-4111-8111-111111111111', customerB = '22222222-2222-4222-8222-222222222222'
  let release
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', canWrite: true, customer: { id: customerA, displayName: 'Tab A', tags: [] } })
    w.crm.panelChats.set('panel-b', { kind: 'customer', canWrite: true, customer: { id: customerB, displayName: 'Tab B', tags: [] } })
    await open({ threadId: 'panel-a', isGroup: false })
    const target = await w.openZaloTab()
    await w.attach(target)
    const ids = await w.run(w.sw, 'chrome.tabs.query({url: ZALO_URLS}).then(t=>t.map(x=>x.id))')
    const other = ids.find(x => x !== id)
    assert.ok(other)
    await w.waitFor(async () => !!(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs?.[${other}]?.docId)`)), 'chưa có tài liệu tab hai')
    await w.run(w.sw, `panelUids.set(${other},${JSON.stringify(uid)}); chrome.storage.session.get('hiddenTabs').then(x=>chrome.storage.session.set({hiddenTabs:{...x.hiddenTabs,[${other}]:${JSON.stringify(uid)}}}))`)
    const doc = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x=>x.tabDocs[${other}].docId)`)
    await w.run(w.sw, `receivePanelOpen(${other},${JSON.stringify(uid)},${JSON.stringify({ kind:'open-chat', docId:doc, ownerUid:uid, chat:{threadId:'panel-b',isGroup:false} })})`)
    const page = await w.target(`chrome-extension://${w.extId}/panel.html`)
    const openB = () => w.run(w.sw, `receivePanelOpen(${other},${JSON.stringify(uid)},${JSON.stringify({ kind:'open-chat', docId:doc, ownerUid:uid, chat:{threadId:'panel-b',isGroup:false} })}).then(() => 1)`)
    await w.waitFor(async () => await w.run(page, '!!globalThis.chrome?.runtime?.sendMessage'), 'trang bảng chưa tải')
    // Chỉ giữ chậm lời của tab A (panel-a); lời của tab B trả ngay.
    const holdA = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path.includes('threadId=panel-a') ? holdA : null
    const before = w.crm.log.length
    // Tab hiện lại thì hook xoá lựa chọn (visibilitychange), nên sau khi chuyển tab phải bấm lại chat của tab đó.
    await w.run(w.popup, `chrome.tabs.update(${id},{active:true})`)
    await sleep(500)
    await open({ threadId: 'panel-a', isGroup: false })
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path.includes('threadId=panel-a')), 'chưa gửi lời tab A')
    await w.run(w.popup, `chrome.tabs.update(${other},{active:true})`)
    await sleep(500)
    await openB()
    try { await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Tab B'), 'chưa hiện tab B') }
    catch (error) { throw new Error(`${error.message.slice(0, 40)} | bảng=${(await w.run(page, 'document.body?.textContent || ""')).slice(0, 300)} | crm=${JSON.stringify(w.crm.log.slice(before).map(x => x.path))} | open=${JSON.stringify(await w.run(w.sw, 'chrome.storage.session.get("openChats").then(x=>x.openChats)'))}`) }
    await panelScreen(w, page, 'customer')
    release(); release = null
    await sleep(500)
    assert.ok(!(await w.run(page, 'document.body?.textContent || ""')).includes('Tab A'))
    await w.run(page, `document.querySelector('textarea').value='Ghi tab B'; [...document.querySelectorAll('button')].find(b=>b.textContent==='Lưu').click(); 1`)
    await w.waitFor(() => w.crm.log.some(x => x.path === `panel/customers/${customerB}/notes` && x.body.body === 'Ghi tab B'), 'ghi sai khách')
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: tải lại cùng tab không giữ chat đã chọn', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, open, view, stored } = await setupPanelFoundation()
  try {
    await setupDone(w, w.zalo.uid)
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    const panel = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await open({ threadId: 'panel-a', isGroup: false })
    await panelScreen(w, panel, 'customer')
    assert.equal((await view()).data.customer.displayName, 'Khách A')
    await w.waitFor(async () => (await w.run(panel, 'document.body.textContent')).includes('Khách A'), 'bảng chưa hiện khách A')
    const before = w.crm.log.length
    await w.run(w.sw, `chrome.tabs.reload(${id})`)
    await w.waitFor(async () => await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs?.[${id}]?.docId && x.tabDocs[${id}].docId !== ${JSON.stringify(docId)} && hiddenReady(${id}, ${JSON.stringify(uid)}))`), 'tài liệu mới chưa sẵn sàng')
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.equal(await stored(), null)
    assert.equal((await view()).show, 'no-chat')
    await w.waitFor(async () => (await w.run(panel, 'document.body.textContent')).includes('Bấm vào một chat cá nhân trong Zalo'), 'bảng chưa xóa khách cũ')
    assert.ok(!(await w.run(panel, 'document.body.textContent')).includes('Khách A'))
    assert.ok(!w.crm.log.slice(before).some(x => x.path.startsWith('panel/') && x.path.includes('panel-a')))
    const newDoc = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(newDoc)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-a',isGroup:false}})`)
    assert.equal((await view()).data.customer.displayName, 'Khách A')
    await w.waitFor(async () => (await w.run(panel, 'document.body.textContent')).includes('Khách A'), 'bảng chưa hiện lại khách A')
  } finally { await w.close() }
})

test('Chromium 1.7.0: 401 chat cũ thu hồi thẻ sau khi chuyển chat', { timeout: 180000 }, async () => {
  const { w, open, view } = await setupPanelFoundation()
  let release
  try {
    const token = await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    const hold = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path.includes('threadId=panel-a') ? hold : null
    const before = w.crm.log.length
    const oldView = view()
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path.includes('threadId=panel-a')), 'chưa gửi chat A')
    await open({ threadId: 'panel-b', isGroup: false })
    w.crm.panelTokens.delete(token)
    release(); release = null
    await oldView
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth || null)`), null)
    const afterRejection = w.crm.log.length
    assert.equal((await view()).show, 'need-crm')
    assert.ok(!w.crm.log.slice(afterRejection).some(x => x.path.startsWith('panel/')))
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: 401 cũ không xoá thẻ mới và xử lý cả panel action', { timeout: 180000 }, async () => {
  const { w, id, open, view } = await setupPanelFoundation()
  let release
  try {
    const token = await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    const current = await view()
    const hold = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path === 'panel/quick-replies' ? hold : null
    const before = w.crm.log.length
    const action = w.run(w.sw, `panelAction({type:'panel-quick-replies',tabId:${id},seq:${current.seq}})`)
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path === 'panel/quick-replies'), 'chưa gửi thao tác')
    await open({ threadId: 'panel-b', isGroup: false })
    await w.run(w.sw, `panelWrite(async () => { const x = await chrome.storage.session.get('panelAuth'); await chrome.storage.session.set({panelAuth:{...x.panelAuth,token:'new-panel-token'}}) })`)
    w.crm.panelTokens.delete(token)
    release(); release = null
    assert.equal((await action).error, 'stale')
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth?.token)`), 'new-panel-token')
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: 401 action cũ vẫn xoá thẻ sau khi chuyển chat', { timeout: 180000 }, async () => {
  const { w, id, open, view } = await setupPanelFoundation()
  let release
  try {
    const token = await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    const current = await view()
    const hold = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path === 'panel/quick-replies' ? hold : null
    const before = w.crm.log.length
    const action = w.run(w.sw, `panelAction({type:'panel-quick-replies',tabId:${id},seq:${current.seq}})`)
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path === 'panel/quick-replies'), 'chưa gửi thao tác')
    await open({ threadId: 'panel-b', isGroup: false })
    w.crm.panelTokens.delete(token)
    release(); release = null
    assert.equal((await action).error, 'stale')
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth || null)`), null)
    assert.equal((await view()).show, 'need-crm')
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: open-chat không làm cũ cập nhật account đang chờ', { timeout: 180000 }, async () => {
  const { w, id, uid, docId } = await setupPanelFoundation()
  try {
    await w.run(w.sw, `globalThis.__oldTabsChecked = tabsChecked; tabsChecked = new Promise(r => globalThis.__releaseAccount = r); reportedAccounts.delete(${id}); tabs.delete(${id}); globalThis.__account = onPageEvent(${JSON.stringify(uid)}, {kind:'account',docId:${JSON.stringify(docId)}}, ${id}, false, tabVersions.get(${id}) || 0); 1`)
    const before = await w.run(w.sw, `recvSeq.get(${id}) || 0`)
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'open-chat',ownerUid:${JSON.stringify(uid)},chat:null})})); 1`)
    await w.waitFor(async () => (await w.run(w.sw, `recvSeq.get(${id}) || 0`)) > before, 'chưa nhận open-chat')
    await w.run(w.sw, `__releaseAccount(); __account`)
    assert.equal(await w.run(w.sw, `tabs.get(${id})`), uid)
    assert.equal(await w.run(w.sw, `reportedAccounts.get(${id})`), uid)
  } finally {
    await w.run(w.sw, `if (globalThis.__releaseAccount) __releaseAccount(); tabsChecked = globalThis.__oldTabsChecked`).catch(() => {})
    await w.close()
  }
})

test('Chromium 1.7.0: phản hồi chat đang chờ bị vô hiệu khi tab tải lại', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, open, view } = await setupPanelFoundation()
  let release
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const hold = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path.includes('threadId=panel-a') ? hold : null
    const before = w.crm.log.length
    const oldView = view()
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path.includes('threadId=panel-a')), 'chưa gửi chat A')
    await w.run(w.sw, `chrome.tabs.reload(${id})`)
    await w.waitFor(async () => await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs?.[${id}]?.docId && x.tabDocs[${id}].docId !== ${JSON.stringify(docId)} && hiddenReady(${id}, ${JSON.stringify(uid)}))`), 'tài liệu mới chưa sẵn sàng')
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    release(); release = null
    const result = await oldView
    assert.equal(result.show, 'reload')
    assert.ok(!JSON.stringify(result).includes('Khách A'))
    assert.equal((await view()).show, 'no-chat')
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.7.0: 401 panel-chat cũ không xoá thẻ vừa cấp', { timeout: 180000 }, async () => {
  const { w, open, view } = await setupPanelFoundation()
  let release
  try {
    const oldToken = await panelTestAuth(w)
    await open({ threadId: 'panel-a', isGroup: false })
    const hold = new Promise(r => { release = r })
    w.crm.panelHoldFor = path => path.includes('threadId=panel-a') ? hold : null
    const before = w.crm.log.length
    const oldView = view()
    await w.waitFor(() => w.crm.log.slice(before).some(x => x.path.includes('threadId=panel-a')), 'chưa gửi chat A')
    await open({ threadId: 'panel-b', isGroup: false })
    await w.run(w.sw, `panelWrite(async () => { const x = await chrome.storage.session.get('panelAuth'); await chrome.storage.session.set({panelAuth:{...x.panelAuth,token:'new-panel-token'}}) })`)
    w.crm.panelTokens.delete(oldToken)
    release(); release = null
    assert.equal((await oldView).show, 'reload')
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth?.token)`), 'new-panel-token')
  } finally { if (release) release(); await w.close() }
})


test('Chromium 1.8.0 nền: setup-skip chỉ nhận khi có dừng đúng UID', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.pair()
    const state = await w.state()
    const uid = state.setup.uid
    assert.equal((await w.sendMessage({ type: 'setup-skip', uid: 'uid-cu' })).ok, false)
    assert.equal((await w.sendMessage({ type: 'setup-skip', uid })).ok, false)
    const link = await w.run(w.sw, 'load().then(linkOf)')
    await w.setStore({ activeHalt: { link, reason: 'chua-ban-giao', haltSeq: 1 } })
    assert.equal((await w.sendMessage({ type: 'setup-skip', uid })).ok, true)
    assert.equal((await w.state()).setup.status, 'skipped')
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: tài khoản rỗng và ghép lại danh sách không đổi vẫn mở bước đồng bộ', { timeout: 180000 }, async t => {
  for (const [name, chats, hidden, expected] of [
    ['a: tài khoản rỗng', [], [], []],
    ['b: danh sách không đổi', [{ threadId: 'peer-9', isGroup: false, name: 'Mai' }], [], ['direct:peer-9']],
    ['c: lọc chat ẩn', [{ threadId: '123', isGroup: true, name: 'Nhóm' }, { threadId: 'peer-9', isGroup: false, name: 'Mai' }], ['123'], ['direct:peer-9']],
  ]) await t.test(name, async () => {
    const w = await createWorld()
    try {
      w.zalo.hiddenIds = hidden
      w.crm.channel('my-work-uid').chats = chats
      await w.launch(); await w.pair()
      await w.waitFor(async () => (await w.store('setup'))?.['my-work-uid']?.syncedAt > 0, 'chưa đồng bộ')
      assert.equal(await w.store('restoreGen'), await w.store('pairGen'))
      assert.deepEqual(await w.store('serverChats'), expected)
      const puts = w.crm.log.filter(x => x.path === 'chats' && x.method === 'PUT')
      assert.equal(puts.length, hidden.length ? 1 : 0)
      if (hidden.length) assert.ok(puts[0].body.chats.every(c => c.threadId !== '123'))
    } finally { await w.close() }
  })
})

test('Chromium 1.8.0 nền: nhóm chưa tên đang trong 24 giờ nghỉ không giữ khoá', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch(); await w.pair()
    const chat = { threadId: '123', isGroup: true, name: '123', lastAt: Date.now() }
    await w.setStore({ selectedChats: [chat], serverChats: ['group:123'], msgSeen: { 'my-work-uid': ['group:123'] }, groupAskedAt: { 123: Date.now() - 3600000 } })
    assert.equal((await w.state()).setup.steps.names.state, 'done')
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: chụp 15 nhóm khi tới eligibleAt và không chọn nhóm thứ 16', { timeout: 180000 }, async () => {
  const ids = Array.from({ length: 16 }, (_, i) => String(8100 + i))
  const w = await setupGroups({ ids })
  try {
    const uid = 'my-work-uid'
    const chats = (await w.store('selectedChats')).map(c => ({ ...c, lastAt: ids.indexOf(c.threadId) + 1 }))
    await w.run(w.sw, "clearTimeout(activeTimer); activeTimer=null; clearTimeout(activeSoonTimer); activeSoonTimer=null; chrome.alarms.clear('active').then(()=>1)")
    const eligibleAt = Date.now() + 5000
    await w.setStore({ selectedChats: chats, history: { uid, status: 'idle', reason: '', eligibleAt }, setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } } })
    await w.run(w.sw, `globalThis.__snapshotWrites = []; globalThis.__snapshotSet = chrome.storage.local.set.bind(chrome.storage.local); chrome.storage.local.set = async value => { __snapshotWrites.push(structuredClone(value)); return __snapshotSet(value) }; 1`)
    const before = w.crm.grants.length
    assert.equal((await w.store('setup'))[uid].groups, null)
    assert.equal((await w.state()).setup.steps.history.state, 'waiting')
    assert.equal(w.crm.grants.length, before)
    assert.ok(Date.now() < eligibleAt, 'kiểm tra phải diễn ra trước eligibleAt')
    await w.run(w.sw, `chrome.alarms.create('active', { when: ${eligibleAt + 200} }).then(() => 1)`)
    await w.waitFor(async () => (await w.store('history')).status === 'running' && (await w.store('setup'))[uid].groups?.length === 15, 'alarm không chụp 15 nhóm', 60000)
    assert.deepEqual((await w.store('setup'))[uid].groups, ids.slice(1).reverse())
    const writes = await w.run(w.sw, 'JSON.stringify(__snapshotWrites)')
    const recorded = JSON.parse(writes)
    assert.ok(recorded.some(x => x.history?.status === 'running' && x.setup?.[uid]?.groups?.length === 15), 'history và nhóm phải được lưu cùng lần')
    await w.waitFor(async () => (await w.store('activeRun'))?.task === 'group-history' || w.crm.grants.length > before, 'không có lượt lịch sử', 60000)
    const runs = JSON.parse(await w.run(w.sw, 'JSON.stringify(__snapshotWrites.filter(x => x.activeRun?.task === "group-history").map(x => x.activeRun.groupId))'))
    assert.ok(runs.length > 0)
    assert.ok(runs.every(id => id !== ids[0]), 'không được giữ chỗ nhóm thứ 16')
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: qua eligibleAt khi bàn giao chưa xong thì chưa chụp', { timeout: 120000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch(); await w.pair()
    const link = await w.run(w.sw, 'load().then(linkOf)')
    const handoffs = await w.store('handoffs')
    const history = await w.store('history')
    await w.setStore({ handoffs: { ...handoffs, [link]: { ...handoffs[link], done: false } }, history: { ...history, status: 'idle', eligibleAt: Date.now() - 1000 }, setup: { 'my-work-uid': { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } } })
    await w.run(w.sw, 'autoStart().then(()=>1)')
    assert.equal((await w.store('setup'))['my-work-uid'].groups, null)
    await w.setStore({ handoffs: { ...handoffs, [link]: { ...handoffs[link], done: true } } })
    await w.run(w.sw, 'autoStart().then(()=>1)')
    assert.deepEqual((await w.store('setup'))['my-work-uid'].groups, [])
    assert.equal((await w.store('history')).status, 'running')
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: lên từ 1.7.0, lịch sử đang chạy nhóm ngoài 15', { timeout: 180000 }, async () => {
  const ids = Array.from({ length: 16 }, (_, i) => String(8100 + i))
  const uid = 'my-work-uid'
  const w = await setupGroups({ ids })
  let release
  try {
    const chats = (await w.store('selectedChats')).map(c => ({ ...c, lastAt: ids.indexOf(c.threadId) + 1 }))
    w.crm.holdReserve = new Promise(r => { release = r })
    await w.setStore({ selectedChats: chats, setup: { [uid]: { status: 'running', groups: [ids[0]], startedAt: Date.now(), syncedAt: Date.now() } }, history: { uid, status: 'running', reason: '', eligibleAt: 0 }, nextActiveAt: 0, callLog: { calls: [] } })
    await w.run(w.sw, 'runActive().catch(()=>{}); 1')
    await w.waitFor(async () => (await w.store('activeRun'))?.phase === 'reserving', 'chưa giữ chỗ nhóm 16')
    const run = await w.store('activeRun')
    assert.equal(run.groupId, ids[0])
    await w.run(w.sw, "chrome.storage.local.remove('setup').then(()=>1)")
    assert.equal(await w.store('setup'), null)
    await w.run(w.sw, `globalThis.__upgradeWrites = []; globalThis.__upgradeSet = chrome.storage.local.set.bind(chrome.storage.local); chrome.storage.local.set = async value => { __upgradeWrites.push(structuredClone(value)); return __upgradeSet(value) }; 1`)
    w.crm.holdReserve = null; release(); release = null
    await w.waitFor(() => w.crm.results.some(r => r.nonce === run.nonce && r.outcome === 'done'), 'lượt cũ chưa báo xong', 60000)
    await w.waitFor(async () => (await w.idb('historyGroups')).some(g => g.groupId === ids[0] && g.done), 'lượt cũ chưa chốt')
    await w.waitFor(async () => JSON.parse(await w.run(w.sw, 'JSON.stringify(__upgradeWrites.filter(x => x.activeRun?.task === "group-history").map(x => x.activeRun.groupId))')).some(id => id !== ids[0]), 'chưa giữ chỗ lượt kế', 90000)
    const runs = JSON.parse(await w.run(w.sw, 'JSON.stringify(__upgradeWrites.filter(x => x.activeRun?.task === "group-history" && x.activeRun.phase === "preparing").map(x => x.activeRun.groupId))'))
    assert.ok(runs.length > 0); assert.notEqual(runs[0], ids[0])
    assert.deepEqual((await w.store('setup'))[uid].groups, ids.slice(1).reverse())
  } finally { if (release) release(); await w.close() }
})

test('Chromium 1.8.0 nền: lên từ 1.7.0 đã het-nhom thì mở khoá', { timeout: 180000 }, async t => {
  for (const mode of ['15 nhóm đã xong', 'không có nhóm', 'các nhóm đã ẩn']) await t.test(mode, async () => {
    const ids = mode === 'không có nhóm' ? [] : Array.from({ length: 15 }, (_, i) => String(8200 + i))
    const uid = 'my-work-uid'
    const w = ids.length ? await setupGroups({ ids }) : await createWorld()
    try {
      if (!ids.length) { await w.launch(); await w.pair() }
      await w.waitFor(async () => (await w.idb('queue')).length === 0, 'hàng đợi chưa rút hết')
      if (mode === '15 nhóm đã xong') await w.idbPut('historyGroups', ids.map(groupId => ({ uid, groupId, calls: 1, cursor: null, isOld: 0, done: true, doneReason: 'het-tin' })))
      await w.setStore({ history: { uid, status: 'done', reason: 'het-nhom', eligibleAt: 0 } })
      await w.run(w.sw, "chrome.storage.local.remove('setup').then(()=>1)")
      if (mode === 'các nhóm đã ẩn') {
        // Giữ ảnh chụp cũ, sau đó mọi nhóm trong ảnh trở thành chat ẩn.
        await w.setStore({ setup: { [uid]: { status: 'running', groups: ids, startedAt: Date.now(), syncedAt: Date.now() } } })
        await w.run(w.sw, `hiddenLatest.set(${JSON.stringify(uid)}, new Set(${JSON.stringify(ids)})); chrome.storage.session.set({hiddenIds:{[${JSON.stringify(uid)}]:${JSON.stringify(ids)}}}).then(()=>1)`)
      }
      const setup = (await w.state()).setup
      assert.equal(setup.steps.history.state, 'done')
      if (mode === '15 nhóm đã xong') assert.equal(setup.status, 'done')
      if (mode === 'không có nhóm') assert.deepEqual((await w.store('setup'))[uid].groups, [])
    } finally { await w.close() }
  })
})

test('Chromium 1.8.0 nền: đẩy chat khi hàng đợi còn tin, khởi động lại, rút hết thì synced', { timeout: 180000 }, async () => {
  const w = await setupGroups({ ids: ['8300'] })
  try {
    const uid = 'my-work-uid'
    await w.waitFor(async () => (await w.idb('queue')).length === 0, 'hàng đợi ban đầu chưa rút hết')
    w.crm.failMessages = 500
    await w.touchGroups(['8300'])
    await w.waitFor(async () => (await w.idb('queue')).length >= 1, 'chưa có tin chờ')
    await fillQueue(w, 3)
    await w.setStore({ setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } }, selectionPending: true })
    const before = w.crm.log.filter(x => x.path === 'chats' && x.method === 'PUT').length
    await w.run(w.sw, 'pushSelection().then(()=>1)')
    await w.waitFor(() => w.crm.log.filter(x => x.path === 'chats' && x.method === 'PUT').length > before, 'chưa đẩy danh sách')
    assert.equal((await w.idb('queue')).length, 3)
    assert.equal((await w.store('setup'))[uid].syncedAt, 0)
    const selected = await w.store('selectedChats')
    await w.restartWorker()
    w.crm.failMessages = 0
    await w.idbPut('queue', (await w.idb('queue')).map(row => ({ ...row, nextAttempt: 0 })))
    await w.setStore({ retryAt: 0, failures: 0 })
    await w.run(w.sw, 'tick().then(()=>1)')
    await w.waitFor(async () => (await w.idb('queue')).length === 0, 'hàng đợi chưa rút hết', 60000)
    await w.waitFor(async () => (await w.store('setup'))[uid].syncedAt > 0, 'chưa ghi syncedAt')
    assert.deepEqual(await w.store('selectedChats'), selected)
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: ngắt rồi ghép lại cùng UID không khoá; UID khác thì khoá', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch(); await w.pair()
    const uid = 'my-work-uid'
    const entry = { status: 'done', groups: [], startedAt: Date.now(), syncedAt: Date.now() }
    await w.setStore({ setup: { [uid]: entry } })
    // Thanh "Đồng bộ chat" tính lại sau mỗi lần ghép (syncedAt đổi); mọi thứ khác của lần chuẩn bị đã xong phải giữ nguyên.
    const kept = async () => ({ ...(await w.store('setup'))[uid], syncedAt: 0 })
    await w.run(w.sw, 'disconnect().then(()=>1)')
    await w.sendMessage({ type: 'connect-cancel' }); await w.sendMessage({ type: 'connect-dismiss' }) // luồng Kết nối còn chờ danh sách ẩn: huỷ để ghép lại được
    await w.waitFor(async () => (await w.run(w.popup, "(b => !b.hidden && !b.disabled)(document.querySelector('#connect-button'))")), async () => `nút Kết nối chưa bấm được: ${await w.run(w.popup, "JSON.stringify([document.querySelector('#connect-button').hidden, document.querySelector('#connect-button').disabled, document.querySelector('#connect-label').textContent, document.querySelector('#notice')?.textContent])")} flow=${JSON.stringify((await w.state()).connect)}`)
    assert.deepEqual(await kept(), { ...entry, syncedAt: 0 })
    await w.pair()
    assert.equal((await w.state()).setup.status, 'done')
    await w.run(w.sw, 'disconnect().then(()=>1)')
    await w.sendMessage({ type: 'connect-cancel' }); await w.sendMessage({ type: 'connect-dismiss' }) // luồng Kết nối còn chờ danh sách ẩn: huỷ để ghép lại được
    await w.waitFor(async () => (await w.run(w.popup, "(b => !b.hidden && !b.disabled)(document.querySelector('#connect-button'))")), async () => `nút Kết nối chưa bấm được: ${await w.run(w.popup, "JSON.stringify([document.querySelector('#connect-button').hidden, document.querySelector('#connect-button').disabled, document.querySelector('#connect-label').textContent, document.querySelector('#notice')?.textContent])")} flow=${JSON.stringify((await w.state()).connect)}`)
    w.zalo.uid = 'uid-b'; w.zalo.name = 'Tài khoản B'; w.zalo.hiddenIds = []
    await w.run(w.zaloTab, "window.pushProfile('uid-b','Tài khoản B'); 1")
    await w.waitFor(async () => (await w.state()).accountName === 'Tài khoản B', 'chưa thấy tài khoản B')
    await w.run(w.zaloTab, 'window.pushHidden([]); 1')
    await w.waitFor(async () => Object.values(JSON.parse(await w.allSession()).hiddenTabs || {}).includes('uid-b'), 'chưa biết danh sách ẩn B')
    await w.pair('Tài khoản B')
    const setup = (await w.state()).setup
    assert.equal(setup.uid, 'uid-b'); assert.equal(setup.status, 'running')
    assert.deepEqual(await kept(), { ...entry, syncedAt: 0 })
  } finally { await w.close() }
})

test('Chromium 1.8.0 nền: đối chiếu danh sách với CRM lỗi, dở dang, chờ, hay từ 1.7.0', { timeout: 300000 }, async t => {
  const gets = w => w.crm.log.filter(x => x.path === 'chats' && x.method === 'GET').length
  const chats = [{ threadId: 'peer-1', isGroup: false, name: 'Một' }, { threadId: 'peer-2', isGroup: false, name: 'Hai' }]
  for (const [name, advance] of [['lỗi', 60000], ['lỗi rồi dời chưa đủ 60 giây', 59000]]) await t.test(name, async () => {
    const w = await createWorld()
    try {
      w.crm.failChats = true
      await w.launch(); await w.pair()
      await w.waitFor(async () => await w.store('pairSettled') === true && await w.store('restoreFailedAt') > 0, 'chưa ghi lỗi khôi phục')
      assert.notEqual(await w.store('restoreGen'), await w.store('pairGen'))
      assert.equal((await w.store('setup'))['my-work-uid'].syncedAt, 0)
      assert.equal((await w.state()).setup.steps.stopped, 'crm-chua-tra-ds')
      const before = gets(w)
      w.crm.failChats = false
      // Tab Zalo chưa báo tài khoản thì lần thử trả 'deferred' và hẹn 60 giây sau; đồng hồ bị đóng băng nên phải chờ trước khi tua.
      await w.waitFor(async () => await w.run(w.sw, 'load().then(hiddenKnown)'), 'tab Zalo chưa báo danh sách ẩn')
      await w.run(w.sw, `(async () => { globalThis.__realNow = Date.now.bind(Date); globalThis.__clock = await chrome.storage.local.get('restoreTryAt').then(x => x.restoreTryAt + ${advance}); Date.now = () => globalThis.__clock; return 1 })()`)
      await w.run(w.sw, 'runActive().then(() => 1)')
      if (advance === 60000) {
        // syncedAt được ghi khi phần nền tính trạng thái (publicState): hỏi trạng thái mỗi lần chờ như bảng/popup làm.
        await w.waitFor(async () => (await w.state(), true) && await w.store('restoreGen') === await w.store('pairGen') && (await w.store('setup'))['my-work-uid'].syncedAt > 0, async () => `chưa thử lại và đồng bộ (gets=${gets(w) - before} restoreGen=${await w.store('restoreGen')} pairGen=${await w.store('pairGen')} syncedAt=${(await w.store('setup'))['my-work-uid'].syncedAt})`)
        assert.equal(gets(w), before + 1)
      } else assert.equal(gets(w), before)
    } finally { await w.close() }
  })
  await t.test('dở dang', async () => {
    const w = await createWorld()
    try {
      await w.launch(); await w.pair()
      await w.waitFor(async () => await w.store('pairSettled') === true, 'pair chưa xong')
      await w.setStore({ pairSettled: false, restoreGen: 0, restoreTryAt: 0, selectedChats: [], pairRestore: null })
      const before = gets(w)
      await w.restartWorker()
      await w.waitFor(async () => await w.store('pairSettled') === true && await w.store('restoreGen') === await w.store('pairGen'), 'chưa phục hồi sau khởi động')
      assert.equal(gets(w), before + 1)
    } finally { await w.close() }
  })
  await t.test('chờ danh sách ẩn', async () => {
    const w = await createWorld(); let release
    try {
      w.zalo.holdHidden = new Promise(resolve => { release = resolve })
      w.crm.channel('my-work-uid').chats = chats
      await w.launch(); await w.pair()
      await w.waitFor(async () => !!await w.store('pairRestore') && await w.store('pairSettled') === true, 'chưa chờ danh sách ẩn')
      assert.notEqual(await w.store('restoreGen'), await w.store('pairGen'))
      assert.equal((await w.store('setup'))['my-work-uid'].syncedAt, 0)
      await w.run(w.zaloTab, 'window.pushHidden([]); 1')
      await w.waitFor(async () => await w.store('pairRestore') === null && await w.store('restoreGen') === await w.store('pairGen') && (await w.store('setup'))['my-work-uid'].syncedAt > 0, 'chưa áp danh sách')
      assert.equal(w.crm.log.filter(x => x.path === 'chats' && x.method === 'PUT').length, 0)
    } finally { release?.(); await w.close() }
  })
  await t.test('chờ danh sách ẩn, ghi một lần', async () => {
    const w = await createWorld(); let release
    try {
      w.zalo.holdHidden = new Promise(resolve => { release = resolve })
      w.crm.channel('my-work-uid').chats = chats
      await w.launch()
      await w.run(w.sw, `globalThis.__restoreWrites = []; globalThis.__restoreSet = chrome.storage.local.set.bind(chrome.storage.local); chrome.storage.local.set = async value => { __restoreWrites.push(structuredClone(value)); return __restoreSet(value) }; 1`)
      await w.pair()
      await w.waitFor(async () => !!await w.store('pairRestore') && await w.store('pairSettled') === true, 'chưa chờ danh sách ẩn')
      const gen = await w.store('pairGen')
      await w.run(w.zaloTab, 'window.pushHidden([]); 1')
      await w.waitFor(async () => await w.store('pairRestore') === null && await w.store('restoreGen') === gen, 'chưa áp danh sách')
      const writes = await w.run(w.sw, '__restoreWrites')
      const applied = writes.filter(x => x.pairRestore === null && x.restoreGen === gen)
      assert.equal(applied.length, 1)
      assert.deepEqual(applied[0].selectedChats, chats)
      for (const write of writes.filter(x => x.restoreGen === gen)) assert.deepEqual(write.selectedChats, chats)
      const restore = { link: 'different-link', revision: 0, chats }
      await w.setStore({ pairRestore: restore, restoreGen: 0 })
      await w.run(w.sw, '__restoreWrites.length = 0; 1')
      await w.run(w.sw, 'applyPairRestore(new Set()).then(() => 1)')
      assert.deepEqual(await w.run(w.sw, '__restoreWrites'), [{ pairRestore: null }])
      assert.equal(await w.store('restoreGen'), 0)
    } finally { release?.(); await w.close() }
  })
  const uid = 'my-work-uid'
  const puts = w => w.crm.log.filter(x => x.path === 'chats' && x.method === 'PUT').length
  const groups = Array.from({ length: 16 }, (_, i) => ({ threadId: String(9100 + i), isGroup: true, name: i ? `Nhóm ${i}` : 'Tên 9100', lastAt: 1700000000000 + i })) // nhóm 9100 trùng tên Zalo giả đặt, để việc học tên không gây PUT
  const keys = groups.map(x => `group:${x.threadId}`)
  const seed = async (w, rows) => {
    w.zalo.hiddenIds = ['9999']
    await w.launch(); await w.pair()
    w.crm.failMessages = 500
    await w.touchGroups(['9100'])
    await w.waitFor(async () => (await w.idb('queue')).length > 0, 'chưa có tin mẫu')
    await w.waitFor(async () => w.crm.channel(uid).chats.some(c => c.threadId === '9100') && !await w.store('selectionPending'), 'chưa đồng bộ chat mẫu')
    await fillQueue(w, 2)
    w.crm.holdMessages = new Promise(resolve => { w.releaseMessages = resolve })
    w.crm.failMessages = 0
    await w.idbPut('queue', (await w.idb('queue')).map(row => ({ ...row, nextAttempt: 0 })))
    w.crm.channel(uid).chats = rows
    await w.setStore({ selectedChats: groups, serverChats: keys, msgSeen: { [uid]: keys }, selectionPending: false, pairSettled: true, restoreTryAt: 0, retryAt: 0, failures: 0, history: { ...(await w.store('history')), status: 'running' } })
    await w.run(w.sw, "chrome.storage.local.remove(['restoreGen','setup']).then(() => 1)")
    return await w.idb('queue')
  }
  const plain = groups.map(({ lastAt, ...row }) => row)
  for (const [name, rows, mismatch] of [
    ['từ 1.7.0, khớp', plain, false],
    ['từ 1.7.0, CRM khác máy', [...plain, { threadId: '9998', isGroup: true, name: 'Khác' }, { threadId: '9999', isGroup: true, name: 'Ẩn' }], true],
    ['từ 1.7.0, CRM chỉ thiếu chat của máy', plain.slice(1), false],
    ['từ 1.7.0, CRM chỉ thêm chat ẩn', [...plain, { threadId: '9999', isGroup: true, name: 'Ẩn' }], false],
  ]) await t.test(name, async () => {
    const w = await createWorld()
    try {
      const queue = await seed(w, rows)
      const beforeGets = gets(w), beforePuts = puts(w)
      await w.restartWorker()
      await w.waitFor(async () => await w.store(mismatch ? 'restoreMismatch' : 'restoreGen') === await w.store('pairGen'), 'chưa đối chiếu')
      assert.equal(gets(w), beforeGets + 1)
      assert.equal(puts(w), beforePuts)
      assert.deepEqual(await w.store('selectedChats'), groups)
      assert.deepEqual(await w.store('serverChats'), keys)
      assert.deepEqual(await w.idb('queue'), queue)
      if (mismatch) {
        assert.equal((await w.state()).setup.steps.stopped, 'ds-crm-khac')
        await w.run(w.sw, "(async () => { const x = await chrome.storage.local.get('restoreTryAt'); Date.now = () => x.restoreTryAt + 60000; return 1 })()")
        await w.run(w.sw, 'runActive().then(() => 1)')
        assert.equal(gets(w), beforeGets + 1)
        assert.deepEqual(await w.sendMessage({ type: 'setup-skip', uid }), { ok: true })
      } else if (name === 'từ 1.7.0, khớp') {
        await w.state()
        assert.deepEqual((await w.store('setup'))[uid].groups, keys.slice(1).reverse().map(k => k.slice(6)))
        assert.equal((await w.store('setup'))[uid].syncedAt, 0)
        w.releaseMessages(); w.releaseMessages = null
        await w.run(w.sw, 'tick().then(() => 1)')
        await w.waitFor(async () => (await w.idb('queue')).length === 0, 'hàng đợi chưa rút', 60000)
        await w.waitFor(async () => (await w.store('setup'))[uid].syncedAt > 0, 'chưa ghi syncedAt')
        assert.equal(puts(w), beforePuts)
      }
    } finally { w.releaseMessages?.(); await w.close() }
  })
  for (const lateError of [false, true]) await t.test(lateError ? 'lỗi muộn của lần ghép cũ' : 'ghép lại trong lúc đang hỏi', async () => {
    const w = await createWorld(); let release
    try {
      await w.launch()
      w.crm.holdChats = new Promise(resolve => { release = resolve })
      const verifier = randomBytes(32).toString('base64url')
      const pairToken = w.crm.pairTokens.issue(createHash('sha256').update(verifier).digest('base64url'))
      // pair() trả 'account-unknown' nếu phần nền chưa thấy tài khoản: máy chậm thì phải chờ trước khi gọi thẳng.
      await w.waitFor(async () => (await w.store('observed'))?.uid === uid, 'phần nền chưa nhận ra tài khoản')
      await w.run(w.sw, `globalThis.__oldPairDone = false; globalThis.__oldPairResult = null; pair({ origin: ${JSON.stringify(`http://127.0.0.1:${w.crm.port}`)}, pairToken: ${JSON.stringify(pairToken)}, verifier: ${JSON.stringify(verifier)} }).then(r => { __oldPairResult = r }, e => { __oldPairResult = String(e) }).finally(() => { __oldPairDone = true }); 1`)
      await w.waitFor(async () => !!await w.store('deviceToken') && gets(w) === 1, 'lần ghép đầu chưa hỏi CRM').catch(async e => { throw new Error(`${e.message} [gets=${gets(w)} token=${!!await w.store('deviceToken')} pair=${JSON.stringify(await w.run(w.sw, '__oldPairResult'))} log=${JSON.stringify(w.crm.log.map(x => x.method + ' ' + x.path))}]`) })
      const oldGen = await w.store('pairGen'), token = await w.store('deviceToken'), origin = await w.store('crmOrigin')
      await w.run(w.sw, 'disconnect().then(() => 1)')
      await w.sendMessage({ type: 'connect-cancel' }); await w.sendMessage({ type: 'connect-dismiss' })
      await w.waitFor(async () => await w.run(w.popup, "(b => !b.hidden && !b.disabled)(document.querySelector('#connect-button'))"), 'nút kết nối chưa sẵn sàng')
      w.crm.holdChats = null
      if (lateError) w.crm.reuseToken = token
      await w.pair()
      await w.waitFor(async () => await w.store('restoreGen') === await w.store('pairGen'), 'lần ghép mới chưa đối chiếu')
      const selected = await w.store('selectedChats')
      const fields = ['restoreFailedAt', 'restoreGen', 'restoreMismatch', 'netError']
      const before = await Promise.all(fields.map(k => w.store(k)))
      if (lateError) {
        assert.equal(await w.store('deviceToken'), token)
        assert.equal(await w.store('crmOrigin'), origin)
        w.crm.failChats = true
      } else w.crm.channel(uid).chats = [{ threadId: '9200', isGroup: true, name: 'Chỉ có trong phản hồi cũ' }] // nếu phản hồi cũ bị áp, selectedChats sẽ đổi
      release(); release = null
      await w.waitFor(async () => await w.run(w.sw, '__oldPairDone'), 'lần ghép cũ chưa kết thúc')
      assert.notEqual(await w.store('restoreGen'), oldGen)
      assert.deepEqual(await w.store('selectedChats'), selected)
      if (lateError) {
        assert.deepEqual(await Promise.all(fields.map(k => w.store(k))), before)
        assert.equal((await w.state()).setup.steps.stopped, '')
        assert.deepEqual(await w.sendMessage({ type: 'setup-skip', uid }), { ok: false })
      }
    } finally { release?.(); await w.close() }
  })

})

test('Chromium 1.8.0: bấm icon trên tab Zalo mở bảng ngay', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    const result = await w.run(w.sw, `(() => { const original = chrome.sidePanel.open; let call; chrome.sidePanel.open = x => { call = x; return Promise.resolve() }; try { onActionClick({id:42,url:ZALO_URLS[0].replace('*',''),windowId:1}); return call } finally { chrome.sidePanel.open = original } })()`)
    assert.deepEqual(result, { tabId: 42 })
  } finally { await w.close() }
})

test('Chromium 1.8.0: bấm icon trên tab khác chuyển sang tab Zalo, không có thì mở một tab', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    const result = await w.run(w.sw, `(async () => {
      const tabs = await chrome.tabs.query({url:ZALO_URLS}); const before = (await chrome.tabs.query({})).length
      await onActionClick({url:'https://example.com/'})
      const active = (await chrome.tabs.get(tabs[0].id)).active, after = (await chrome.tabs.query({})).length
      const query = chrome.tabs.query, create = chrome.tabs.create
      let created = []; chrome.tabs.query = async () => []; chrome.tabs.create = async x => { created.push(x); await new Promise(r => setTimeout(r, 20)); return {} }
      try { await Promise.all([onActionClick({url:'https://example.com/'}), onActionClick({url:'https://example.com/'})]) } finally { chrome.tabs.query = query; chrome.tabs.create = create }
      return {active,before,after,created}
    })()`)
    assert.equal(result.active, true); assert.equal(result.before, result.after)
    assert.deepEqual(result.created, [{ url: 'https://chat.zalo.me/' }])
  } finally { await w.close() }
})

test('Chromium 1.8.0: đăng ký listener bấm icon', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try { await w.launch(); assert.equal(await w.run(w.sw, 'chrome.action.onClicked.hasListeners()'), true) } finally { await w.close() }
})

test('Chromium 1.8.0: tab Zalo tải trang khác xoá chat đang mở', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, open, view, stored } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open({ threadId: 'panel-a', isGroup: false })
    assert.equal((await view()).data.customer.displayName, 'Khách A')
    await w.run(w.sw, `(() => {
      const get = chrome.storage.session.get; globalThis.__navReads = []
      globalThis.__restoreNavGet = () => { chrome.storage.session.get = get }
      chrome.storage.session.get = (...args) => { if (docMem.get(${id}) === '') __navReads.push({ received: recvSeq.get(${id}) || 0, before: globalThis.__navBefore }); return get.apply(chrome.storage.session, args) }
      globalThis.__navBefore = recvSeq.get(${id}) || 0
    })()`)
    await w.run(w.sw, `chrome.tabs.update(${id}, {url:'http://example.com/'})`)
    await w.waitFor(async () => await stored() === null, 'chat chưa bị xoá')
    const reads = await w.run(w.sw, `(() => { __restoreNavGet(); return __navReads })()`)
    assert.ok(reads.length > 0)
    assert.ok(reads.every(x => x.received > x.before), 'panelEvent phải xếp hàng trước khi đọc storage')
    await w.waitFor(async () => (await w.run(w.sw, `chrome.sidePanel.getOptions({tabId:${id}})`)).enabled === false, 'bảng chưa tắt')
    await open({ threadId: 'panel-a', isGroup: false })
    await w.run(w.sw, `runInTab(${id}, () => 1)`)
    assert.equal(await stored(), null)
    assert.notEqual((await view()).show, 'customer')
    await w.run(w.sw, `chrome.tabs.update(${id}, {url:ZALO_URLS[0].replace('*','')})`)
    await w.waitFor(async () => await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs?.[${id}]?.docId && x.tabDocs[${id}].docId !== ${JSON.stringify(docId)} && hiddenReady(${id}, ${JSON.stringify(uid)}))`), 'tài liệu mới chưa sẵn sàng')
    const newDoc = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(newDoc)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-a',isGroup:false}})`)
    assert.equal((await view()).data.customer.displayName, 'Khách A')
  } finally { await w.close() }
})

// Các sự kiện tổng hợp đi thẳng vào worker để giữ nguyên danh tính tài liệu.
const docGateEvent = (w, id, uid, kind, docId, docOrigin, extra = {}, wait = true) => {
  const message = { type: 'page-event', uid, data: { kind, docId, docOrigin, ...extra } }
  return w.run(w.sw, `receivePageEvent(${JSON.stringify(message)}, {tab:{id:${id}}})${wait ? '.then(() => 1)' : '; 1'}`)
}
const docGateDrainPanel = (w, id) => w.run(w.sw, `panelEvent(${id}, () => 1).then(() => 1)`)
const docGateDrainLock = w => w.run(w.sw, 'locked(() => 1).then(() => 1)')
const docGateHold = async w => {
  await w.run(w.sw, 'globalThis.__lockRelease = null; locked(() => new Promise(r => { globalThis.__lockRelease = r })); 1')
  // Khoá có thể còn người giữ: chỉ đi tiếp khi lượt giữ này đã vào khoá thật.
  await w.waitFor(async () => await w.run(w.sw, "typeof __lockRelease === 'function'"), 'chưa giữ được khoá')
}
const docGateRelease = w => w.run(w.sw, '__lockRelease(); 1')
const docGateChat = { ownerUid: '', chat: { threadId: 'panel-a', isGroup: false } }
const docGateOrigin = (w, id) => w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => (x.tabDocs?.[${id}]?.docOrigin || 0) + 100000)`)
const docGateReady = async (w, id, uid, docId, origin) => {
  await docGateEvent(w, id, uid, 'hidden', docId, origin, { ownerUid: uid, ids: [] })
  await docGateDrainLock(w)
  await docGateDrainPanel(w, id)
}

test('Chromium 1.8.0: điều hướng khi locked đang bận vẫn chặn open-chat của tài liệu cũ', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, open, view, stored } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open(docGateChat.chat)
    assert.equal((await view()).show, 'customer')
    const origin = await docGateOrigin(w, id)
    await docGateHold(w)
    await w.run(w.sw, `onTabUpdated(${id}, {status:'loading'}); 1`)
    await docGateEvent(w, id, uid, 'open-chat', docId, origin, { ...docGateChat, ownerUid: uid }, false)
    await docGateDrainPanel(w, id)
    assert.equal(await stored(), null)
    assert.notEqual((await view()).show, 'customer')
    await docGateRelease(w); await docGateDrainLock(w)
    assert.equal((JSON.parse(await w.allSession())).tabDocs[id].docId, '')
    assert.equal(await stored(), null)
  } finally { await w.close() }
})

test('Chromium 1.9.4: màn chuẩn bị có thanh tiến độ tin cũ và tên nhóm; đang tạm dừng thì bấm Tiếp tục được', { timeout: 180000 }, async () => {
  const { w, id } = await setupPanelFoundation()
  try {
    const page = await tracedPanel180(w, id, false)
    // Bài này gửi trạng thái giả cho bảng: chờ bảng đọc xong trạng thái đầu, rồi chặn trạng thái thật để không ghi đè lên trạng thái giả.
    await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'get-state'), 'bảng chưa đọc trạng thái đầu')
    await w.run(w.sw, `{ const send = chrome.runtime.sendMessage.bind(chrome.runtime); chrome.runtime.sendMessage = (m, ...rest) => m?.type === 'state-changed' && !m.gia ? Promise.resolve() : send(m, ...rest) } 1`)
    const history = { status: 'paused', reason: 'khong-co-imei' }
    await w.setStore({ history: { ...((await w.store('history')) || {}), ...history } })
    const push = (steps, extra = {}, status = 'running', now = {}) => w.run(w.sw, `publicState().then(s => chrome.runtime.sendMessage({ type: 'state-changed', gia: true, state: { ...s, halt: null, history: { ...s.history, groupsDone: 1, groupsTotal: 3, messages: 150, ...${JSON.stringify({ ...history, ...extra })} }, setup: { uid: s.pairedUid, status: '${status}', etaMs: 60000, now: ${JSON.stringify(now)}, steps: ${JSON.stringify(steps)} } } }).catch(() => {})).then(() => 1)`)
    const bars = () => w.run(page, `[...document.querySelectorAll('progress')].map(p => [p.getAttribute('aria-label'), Math.round(p.position * 100), p.getBoundingClientRect().width > 150])`)
    await push({ sync: 'done', history: { state: 'running', done: 1, total: 3, part: 0.5 }, names: { state: 'running', left: 1, missing: 2, total: 5 }, stopped: 'khong-co-imei' })
    await w.waitFor(async () => (await bars()).length === 3, 'chưa có ba thanh tiến độ')
    assert.deepEqual(await bars(), [['Tiến độ: Đồng bộ chat', 100, true], ['Tiến độ: Tin cũ', 50, true], ['Tiến độ: Tên nhóm', 60, true]])
    const text = await w.run(page, 'document.body.innerText')
    for (const part of ['1/3 nhóm · 150 tin', '3/5 nhóm', 'Chưa thấy mã thiết bị']) assert.ok(text.includes(part), `thiếu "${part}": ${text}`)
    await clickText180(w, page, 'Tiếp tục')
    await w.waitFor(async () => (await w.store('history')).status !== 'paused', 'bấm Tiếp tục mà vẫn tạm dừng')
    // Đã hỏi hết mà Zalo chưa trả đủ tên, tin cũ còn chạy: dòng chữ phải khớp với thanh, không ghi Xong.
    await push({ sync: 'done', history: { state: 'running', done: 1, total: 3, part: 0 }, names: { state: 'done', left: 0, missing: 1, total: 3 }, stopped: '' }, { status: 'running', reason: '' })
    await w.waitFor(async () => (await w.run(page, 'document.body.innerText')).includes('Đã hỏi hết, còn 1 nhóm chưa có tên'), 'màn chuẩn bị ghi sai bước Tên nhóm')
    assert.deepEqual((await bars())[2], ['Tiến độ: Tên nhóm', 67, true])
    // Việc chưa tới lượt thì thanh ở 0; việc đang làm mà chưa biết tổng thì thanh chạy không số (position = -1).
    await push({ sync: 'running', syncDone: 1, syncTotal: 4, history: { state: 'waiting', done: 0, total: 0, part: 0 }, names: { state: 'running', left: 0, missing: 0, total: 0 }, stopped: '' }, { status: 'idle', reason: '' })
    await w.waitFor(async () => (await bars())[0]?.[1] === 25, 'thanh Đồng bộ chat không theo số bước')
    assert.deepEqual(await bars(), [['Tiến độ: Đồng bộ chat', 25, true], ['Tiến độ: Tin cũ', 0, true], ['Tiến độ: Tên nhóm', -100, true]])
    // Ngoài màn chuẩn bị: số nhóm chưa có tên gồm cả nhóm đã hỏi mà Zalo chưa trả tên.
    await push({ sync: 'done', history: { state: 'done', done: 3, total: 3, part: 0 }, names: { state: 'running', left: 1, missing: 2, total: 3 }, stopped: '' }, { status: 'done', reason: '' }, 'skipped')
    await w.waitFor(async () => await w.run(page, `document.querySelector('[data-tile="names"] .sub')?.textContent === 'còn 2'`), 'ô Tên nhóm sai số nhóm chưa có tên')
    // Đầu màn chính chỉ hiện thanh của việc chưa xong; xong hết thì ẩn và báo một câu.
    assert.deepEqual((await bars()).map(b => b[0]), ['Tiến độ: Tên nhóm'])
    const work = () => w.run(page, `(b => [b.querySelector('.rows').hidden, b.querySelector('[role="status"]').textContent])(document.querySelector('[data-part="work"]'))`)
    await push({ sync: 'done', history: { state: 'running', done: 1, total: 4, part: 0 }, names: { state: 'done', left: 0, missing: 0, total: 3 }, stopped: '' }, { status: 'running', reason: '' }, 'skipped')
    await w.waitFor(async () => JSON.stringify(await bars()) === JSON.stringify([['Tiến độ: Tin cũ', 25, true]]), 'đầu màn chính thiếu thanh Tin cũ')
    await push({ sync: 'done', history: { state: 'done', done: 4, total: 4, part: 0 }, names: { state: 'done', left: 0, missing: 0, total: 3 }, stopped: '' }, { status: 'done', reason: '' }, 'done')
    await w.waitFor(async () => (await bars()).length === 0, 'xong hết mà còn thanh')
    assert.deepEqual(await work(), [true, 'Đã đồng bộ xong'])
    // 1.10.1: đang vướng thì màn chính cũng nói lý do; hết vướng thì bỏ.
    const half = { sync: 'done', history: { state: 'running', done: 1, total: 4, part: 0 }, names: { state: 'done', left: 0, missing: 0, total: 3 }, stopped: '' }
    for (const [wait, text] of [['khong-co-tab', 'Đang chờ: Chưa mở tab Zalo nào (khong-co-tab)'], ['cho-ban-giao', 'Chờ các máy khác cập nhật. Nếu máy cũ không còn dùng, hãy thu hồi nó trong CRM.'], ['', '']]) {
      await push(half, { status: 'running', reason: '' }, 'skipped', { wait })
      await w.waitFor(async () => JSON.stringify(await work()) === JSON.stringify([false, text]), `màn chính nói sai lý do chờ "${wait}"`)
    }
    await push({ sync: 'done', history: { state: 'done', done: 3, total: 3, part: 0 }, names: { state: 'done', left: 0, missing: 1, total: 3 }, stopped: '' }, { status: 'done', reason: '' }, 'done')
    await w.waitFor(async () => await w.run(page, `document.querySelector('[data-tile="names"] .sub')?.textContent === 'còn 1'`), 'đã hỏi hết nhưng còn nhóm chưa có tên thì ô không được ghi xong')
  } finally { await w.close() }
})

test('Chromium 1.10.1: màn chuẩn bị nói rõ đang làm gì, cập nhật tại chỗ và vừa bảng hẹp', { timeout: 180000 }, async () => {
  const { w, id } = await setupPanelFoundation()
  try {
    const page = await tracedPanel180(w, id, false)
    await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'get-state'), 'bảng chưa đọc trạng thái đầu')
    await w.run(w.sw, `{ const send = chrome.runtime.sendMessage.bind(chrome.runtime); chrome.runtime.sendMessage = (m, ...rest) => m?.type === 'state-changed' && !m.gia ? Promise.resolve() : send(m, ...rest) } 1`)
    const push = (steps, now, extra = {}) => w.run(w.sw, `publicState().then(s => chrome.runtime.sendMessage({ type: 'state-changed', gia: true, state: { ...s, halt: null, history: { ...s.history, status: 'running', reason: '' }, ...${JSON.stringify(extra)}, setup: { ...s.setup, status: 'running', etaMs: 60000, now: { startsAt: 0, nextCallAt: 0, group: '', wait: '', ...${JSON.stringify(now)} }, steps: { stopped: '', ...${JSON.stringify(steps)} } } } })).catch(() => 0).then(() => 1)`)
    const line = task => w.run(page, `document.querySelector('[data-task="${task}"] .now')?.textContent`)
    const status = task => w.run(page, `document.querySelector('[data-task="${task}"] .st')?.textContent`)
    const part = name => w.run(page, `document.querySelector('[data-part="${name}"]')?.textContent`)
    const waiting = { state: 'waiting', done: 0, total: 0, part: 0 }, none = { state: 'done', left: 0, missing: 0, total: 0 }

    await push({ sync: 'running', syncAt: 1, syncDone: 1, syncTotal: 4, history: waiting, names: none }, { startsAt: Date.now() + 90000 }, { history: { status: 'idle' } })
    await w.waitFor(async () => (await line('chat')) === 'Đang lấy danh sách chat đã lưu ở CRM', 'không nói bước con đang làm')
    assert.match(await line('old'), /^Bắt đầu sau 1:[0-3]\d$/)
    const before = await line('old')
    await w.waitFor(async () => (await line('old')) !== before, 'đồng hồ không chạy')
    // Chưa có danh sách chat thì chưa thể nói tên nhóm đã xong.
    assert.deepEqual([await status('names'), await line('names')], ['Sắp bắt đầu', 'Chờ có danh sách chat'])

    // Cập nhật tại chỗ: nút đang chọn không bị dựng lại.
    await w.run(page, `globalThis.__nut = [...document.querySelectorAll('.bar button')][1]; __nut.focus(); 1`)
    const steps = { sync: 'running', syncAt: 3, syncDone: 3, syncTotal: 4, history: { state: 'running', done: 2, total: 15, part: 0 }, names: { state: 'running', left: 4, missing: 4, total: 15 } }
    const group = 'Phụ huynh lớp Mầm Non '.repeat(4).trim()
    await push(steps, { group, nextCallAt: Date.now() + 40000 }, { queueCount: 12 })
    await w.waitFor(async () => (await line('chat')) === 'Đang gửi 12 tin lên CRM', 'không nói đang gửi tin')
    assert.equal(await line('old'), `Đang lấy tin của nhóm: ${group}`)
    assert.equal(await line('names'), 'Đang hỏi Zalo tên của 4 nhóm')
    assert.match(await part('pace'), /^Hỏi Zalo lần kế tiếp sau 0:\d\d$/)
    assert.equal(await w.run(page, `document.activeElement === __nut && __nut.isConnected`), true)

    // Bảng hẹp: chữ đúng cỡ khai, không tràn ngang; màn Kết nối cũng co theo bảng.
    await w.call('Emulation.setDeviceMetricsOverride', { width: 280, height: 640, deviceScaleFactor: 1, mobile: false }, page)
    assert.deepEqual(await w.run(page, `[getComputedStyle(document.body).fontSize, document.documentElement.scrollWidth <= innerWidth, [...document.querySelectorAll('.bar button')].every(b => b.scrollWidth <= b.clientWidth)]`), ['14px', true, true])

    // Vướng tab Zalo: nói lý do, không ghi là đang hỏi.
    await push(steps, { group, nextCallAt: Date.now() + 40000, wait: 'khong-co-tab' }, { queueCount: 12 })
    await w.waitFor(async () => (await part('acts')).includes('Chưa mở tab Zalo nào'), 'không nói lý do đang chờ')
    assert.deepEqual([await line('old'), await line('names'), await part('pace')], ['', '', ''])
    await push({ ...steps, syncAt: 0, syncDone: 0 }, { wait: 'khong-co-tab' }, { queueCount: 12 })
    await w.waitFor(async () => (await line('chat')) === 'Chờ tab Zalo · 12 tin chờ gửi', 'đóng tab Zalo mà vẫn ghi đang đọc từ Zalo')
    await push(steps, { wait: 'crm-mat-mang', nextCallAt: Date.now() - 1 }, { queueCount: 12 })
    await w.waitFor(async () => (await line('chat')) === 'Chờ CRM · 12 tin chờ gửi', 'mất CRM mà vẫn ghi đang gửi')
    assert.deepEqual([await part('pace'), (await part('acts')).includes('CRM chưa nhận được yêu cầu')], ['', true])
    await push({ ...steps, syncAt: 2, syncDone: 2 }, { wait: 'nhieu-tab' })
    await w.waitFor(async () => (await line('chat'))?.startsWith('Chờ tab Zalo'), 'mở hai tab Zalo mà vẫn ghi đang gửi danh sách')

    await clickText180(w, page, 'Kết nối')
    const frame = expression => w.run(page, `(f => { const d = f?.contentDocument, v = f?.contentWindow; return d?.body?.classList.contains('panel-view') ? ${expression} : null })(document.querySelector('iframe'))`)
    await w.waitFor(async () => await frame('true'), 'màn Kết nối chưa mở')
    assert.deepEqual(await frame(`[d.documentElement.scrollWidth <= v.innerWidth, v.getComputedStyle(d.body).fontSize]`), [true, '14px'])
    await w.call('Emulation.setDeviceMetricsOverride', { width: 600, height: 640, deviceScaleFactor: 1, mobile: false }, page)
    await w.waitFor(async () => (await frame(`d.querySelector('.card').getBoundingClientRect().width`)) > 500, 'màn Kết nối không rộng theo bảng')
  } finally { await w.close() }
})

test('Chromium 1.10.1: tên nhóm đang lấy tin chỉ lên màn hình khi đã biết chat ẩn, không vào báo cáo', { timeout: 180000 }, async () => {
  const { w, uid } = await setupPanelFoundation()
  try {
    const name = 'Nhóm đang lấy tin'
    const now = (hidden, known, history, extra = {}) => w.run(w.sw, `(async () => {
      const state = await load(), chat = { threadId: '123', isGroup: true, name: ${JSON.stringify(name)} }
      const s = { ...state, msgSeen: { [state.pairedUid]: ['group:123'] }, selectedChats: [chat], chatDirectory: [], serverChats: ['group:123'], setup: { [state.pairedUid]: { status: 'running', groups: ['123'], startedAt: 1, syncedAt: 1 } }, history: ${JSON.stringify(history)}, ...${JSON.stringify(extra)} }
      return setupNow(s, new Set(${JSON.stringify(hidden)}), ${known})
    })()`)
    const running = { uid, status: 'running', eligibleAt: 5 }
    assert.equal((await now([], true, running)).group, name)
    assert.equal((await now([], false, running)).group, '')
    assert.equal((await now(['123'], true, running)).group, '')
    for (const weak of ['Nhóm chưa rõ tên (có Lan)', '123']) assert.equal((await now([], true, running, { selectedChats: [{ threadId: '123', isGroup: true, name: weak }] })).group, '')
    assert.deepEqual([(await now([], true, running)).wait, (await now([], true, running, { blocked: true })).wait, (await now([], true, running, { netError: '502' })).wait], ['', 'crm-tu-choi', 'crm-mat-mang'])
    assert.deepEqual([(await now([], true, running)).startsAt, (await now([], true, { uid, status: 'idle', eligibleAt: 5 })).startsAt], [0, 5])
    await w.setStore({ selectedChats: [{ threadId: '123', isGroup: true, name }], history: { ...((await w.store('history')) || {}), ...running } })
    assert.ok(!JSON.stringify(await w.report()).includes(name))
  } finally { await w.close() }
})

test('Chromium 1.9.4: nhóm đã hỏi mà Zalo chưa trả tên thì vẫn tính là thiếu tên', { timeout: 180000 }, async () => {
  const { w } = await setupPanelFoundation()
  try {
    const names = await w.run(w.sw, `(async () => {
      const state = await load(), group = (id, name) => ({ threadId: id, isGroup: true, name })
      const chats = [group('123', 'Nhóm có tên'), group('124', UNNAMED_GROUP), group('125', UNNAMED_GROUP)]
      const s = { ...state, msgSeen: { [state.pairedUid]: ['group:123', 'group:124', 'group:125'] }, selectedChats: chats, chatDirectory: [], groupAskedAt: { 124: Date.now() } }
      return (await refreshSetup(s, new Set(['125']))).steps.names
    })()`)
    assert.deepEqual(names, { state: 'done', left: 0, missing: 1, total: 2 })
  } finally { await w.close() }
})

test('Chromium 1.9.4: nhóm bị ẩn sau khi đã lấy tin cũ thì không còn cộng vào số tin trên màn hình và báo cáo', { timeout: 180000 }, async () => {
  const { w, uid } = await setupPanelFoundation()
  try {
    await w.idbPut('historyCount', [{ uid, groupId: '1001', count: 50 }, { uid, groupId: '1002', count: 7 }])
    await w.idbPut('historyGroups', [{ uid, groupId: '1001', calls: 5, done: true }, { uid, groupId: '1002', calls: 1, done: true }])
    await w.setStore({ setup: { [uid]: { status: 'done', groups: ['1001', '1002'], startedAt: 1, syncedAt: 1 } } })
    const messages = () => w.run(w.sw, `(async () => (await historyPublic(await load())).messages)()`)
    const counted = async () => { const r = await w.report(); return [await messages(), r.lichSu.tinDaNhan, r.lichSu.soLuot, r.setup.nhom] }
    assert.deepEqual(await counted(), [57, 57, 6, 2])
    await w.run(w.sw, `chrome.storage.session.get('hiddenIds').then(({ hiddenIds = {} }) => chrome.storage.session.set({ hiddenIds: { ...hiddenIds, [${JSON.stringify(uid)}]: [...(hiddenIds[${JSON.stringify(uid)}] || []), 'g1001'] } })).then(() => 1)`)
    assert.deepEqual(await counted(), [7, 7, 1, 1])
  } finally { await w.close() }
})

test('Chromium 1.9.4: bảng tài nguyên đầy hoặc yêu cầu cũ về muộn thì vẫn dùng mã thiết bị mới nhất', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    w.zalo.groups['1001'] = makeGroupHistory('1001', 10)
    await w.launch(); await w.pair()
    await w.run(w.zaloTab, `performance.setResourceTimingBufferSize(performance.getEntriesByType('resource').length); Promise.all([['MA-CU-5678&cham=800', 0], ['MA-MOI-1234', 100]].map(([q, ms]) => new Promise(r => setTimeout(r, ms)).then(() => fetch('/api/login/getServerInfo?type=30&imei=' + q)).then(r => r.text()))).then(() => 1)`)
    await sleep(500)
    assert.deepEqual(await w.run(w.zaloTab, `[...new Set(performance.getEntriesByType('resource').map(e => new URL(e.name).searchParams.get('imei')).filter(Boolean))]`), [SECRETS.imei], 'bảng phải đầy và chỉ còn mã cũ')
    await w.touchGroups(['1001'])
    await w.waitFor(async () => ((await w.store('serverChats')) || []).includes('group:1001'), 'CRM chưa xác nhận nhóm')
    await w.startHistory(); await w.alarmTicks(3)
    await w.waitFor(async () => w.zalo.active().some(c => c.kind === 'cloud'), 'chưa gọi lấy tin cũ', 90000)
    assert.equal(w.zalo.active().find(c => c.kind === 'cloud').params.imei, 'MA-MOI-1234')
  } finally { await w.close() }
})

test('Chromium 1.9.4: trang xoá bảng tài nguyên thì vẫn biết mã thiết bị, không lộ mã ra báo cáo', { timeout: 180000 }, async () => {
  const { w } = await setupPanelFoundation()
  try {
    assert.equal((await w.report()).lichSu.coImei, true)
    await w.run(w.zaloTab, `performance.clearResourceTimings(); localStorage.setItem('z_uuid', ${JSON.stringify(SECRETS.imei)}); 1`)
    const report = await w.report()
    assert.equal(report.lichSu.coImei, true); assert.equal(report.lichSu.coMaTrongKho, true)
    assert.ok(!JSON.stringify(report).includes(SECRETS.imei))
  } finally { await w.close() }
})

test('Chromium 1.9.4: trang đã rời báo tài khoản muộn thì không xoá khách đang mở của trang mới', { timeout: 180000 }, async () => {
  const { w, id, uid, docId, open, view, stored } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await w.run(w.sw, `chrome.tabs.update(${id}, {url:ZALO_URLS[0].replace('*','')})`)
    await w.waitFor(async () => await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs?.[${id}]?.docId && x.tabDocs[${id}].docId !== ${JSON.stringify(docId)} && hiddenReady(${id}, ${JSON.stringify(uid)}))`), 'trang mới chưa sẵn sàng')
    const newDoc = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => x.tabDocs[${id}].docId)`)
    await w.run(w.sw, `receivePanelOpen(${id}, ${JSON.stringify(uid)}, {docId:${JSON.stringify(newDoc)}, ownerUid:${JSON.stringify(uid)}, chat:{threadId:'panel-a',isGroup:false}})`)
    assert.equal((await view()).show, 'customer')
    await docGateEvent(w, id, 'u-cu', 'account', docId, 1, { name: 'Tài khoản cũ' })
    await docGateDrainLock(w); await docGateDrainPanel(w, id)
    assert.ok(await stored())
    assert.equal((await view()).data?.customer?.displayName, 'Khách A')
    assert.equal(await w.run(w.sw, `panelUids.get(${id})`), uid)
  } finally { await w.close() }
})

test('Chromium 1.8.0: tài liệu chưa kịp ghi mà đã rời trang không mở lại được', { timeout: 180000 }, async () => {
  const { w, id, uid, view, stored } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    const origin = await docGateOrigin(w, id)
    await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => { delete x.tabDocs[${id}]; return chrome.storage.session.set({tabDocs:x.tabDocs}) }).then(() => { docMem.delete(${id}); return 1 })`)
    await docGateHold(w)
    await docGateEvent(w, id, uid, 'page-start', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin, {}, false)
    await w.run(w.sw, `onTabUpdated(${id}, {status:'loading'}); 1`)
    await docGateEvent(w, id, uid, 'open-chat', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin, { ...docGateChat, ownerUid: uid }, false)
    await docGateDrainPanel(w, id)
    await docGateRelease(w); await docGateDrainLock(w)
    assert.notEqual(await w.run(w.sw, `docMem.get(${id})`), 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa')
    assert.notEqual((JSON.parse(await w.allSession())).tabDocs?.[id]?.docId, 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa')
    assert.equal(await stored(), null)
    assert.notEqual((await view()).show, 'customer')
    await docGateEvent(w, id, uid, 'page-start', 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', origin + 1)
    await docGateReady(w, id, uid, 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', origin + 1)
    await docGateEvent(w, id, uid, 'open-chat', 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', origin + 1, { ...docGateChat, ownerUid: uid })
    await docGateDrainPanel(w, id); await docGateDrainLock(w)
    assert.equal((JSON.parse(await w.allSession())).tabDocs[id].docId, 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb')
    assert.equal((await view()).show, 'customer')
  } finally { await w.close() }
})

test('Chromium 1.8.0: tài liệu đã rời trang không chiếm lại tab sau khi phần nền khởi động lại', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    const origin = await docGateOrigin(w, id)
    const docs = async () => (JSON.parse(await w.allSession())).tabDocs?.[id]
    await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => { delete x.tabDocs[${id}]; return chrome.storage.session.set({tabDocs:x.tabDocs}) }).then(() => { docMem.delete(${id}); return 1 })`)
    await docGateHold(w)
    await docGateEvent(w, id, uid, 'page-start', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin, {}, false)
    await w.run(w.sw, `onTabUpdated(${id}, {status:'loading'}); 1`)
    await docGateRelease(w); await docGateDrainLock(w)
    assert.equal((await docs()).docId, '')
    assert.ok((await docs()).docOrigin >= origin, 'mốc của tài liệu đã rời phải được ghi xuống storage')
    await w.restartWorker()
    await docGateEvent(w, id, uid, 'page-start', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin)
    await docGateDrainLock(w)
    assert.notEqual((await docs())?.docId, 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', 'worker mới nhận lại tài liệu đã rời')
    await docGateEvent(w, id, uid, 'page-start', 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', origin + 1)
    await docGateDrainLock(w)
    assert.equal((await docs()).docId, 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb')
  } finally { await w.close() }
})

test('Chromium 1.8.0: sự kiện muộn của tài liệu cũ hơn không che tài liệu vừa rời', { timeout: 180000 }, async () => {
  const { w, id, uid, open, view, stored } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open(docGateChat.chat)
    assert.equal((await view()).show, 'customer')
    await open(null)
    const origin = await docGateOrigin(w, id)
    await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => { delete x.tabDocs[${id}]; return chrome.storage.session.set({tabDocs:x.tabDocs}) }).then(() => { docMem.delete(${id}); return 1 })`)
    await docGateHold(w)
    await docGateEvent(w, id, uid, 'page-start', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin, {}, false)
    await docGateEvent(w, id, uid, 'page-start', '99999999-9999-4999-8999-999999999999', origin - 1, {}, false)
    await w.run(w.sw, `onTabUpdated(${id}, {status:'loading'}); 1`)
    await docGateRelease(w); await docGateDrainLock(w)
    await docGateEvent(w, id, uid, 'open-chat', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', origin, { ...docGateChat, ownerUid: uid })
    await docGateDrainPanel(w, id)
    assert.equal(await stored(), null)
    assert.notEqual((await view()).show, 'customer')
    assert.notEqual((JSON.parse(await w.allSession())).tabDocs?.[id]?.docId, 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa')
  } finally { await w.close() }
})

test('Chromium 1.8.0: tài liệu mới được nhận trong lúc chờ khoá thì không bị xoá', { timeout: 180000 }, async () => {
  const { w, id, uid, view } = await setupPanelFoundation()
  try {
    await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    const origin = await docGateOrigin(w, id)
    await docGateHold(w)
    await w.run(w.sw, `onTabUpdated(${id}, {status:'loading'}); 1`)
    await docGateEvent(w, id, uid, 'page-start', 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', origin, {}, false)
    await docGateRelease(w); await docGateDrainLock(w)
    assert.equal((JSON.parse(await w.allSession())).tabDocs[id].docId, 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee')
    assert.equal(await w.run(w.sw, `docMem.get(${id})`), 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee')
    await docGateReady(w, id, uid, 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', origin)
    await docGateEvent(w, id, uid, 'open-chat', 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', origin, { ...docGateChat, ownerUid: uid })
    await docGateDrainPanel(w, id)
    assert.equal((await view()).show, 'customer')
  } finally { await w.close() }
})

// Gắn bộ ghi trước các script của panel.html, bao gồm cả lần get-state đầu tiên.
const tracedPanel180 = async (w, id, pinned = true) => {
  const page = await w.target('about:blank')
  const source = `globalThis.__panelMessages = []; globalThis.__panelResults = []; (() => { const send = chrome.runtime.sendMessage; chrome.runtime.sendMessage = function (...args) { __panelMessages.push(structuredClone(args[0])); const result = send.apply(this, args); if (result && typeof result.then === 'function') result.then(value => __panelResults.push({ type: args[0]?.type, value }), () => {}); return result } })()`
  await w.call('Page.enable', {}, page)
  const added = await w.call('Page.addScriptToEvaluateOnNewDocument', { source }, page)
  assert.ok(added.result?.identifier, 'không cài được bộ ghi trước khi tải trang')
  const nav = await w.call('Page.navigate', { url: `chrome-extension://${w.extId}/panel.html${pinned ? `?tab=${id}` : ''}` }, page)
  assert.ok(!nav.error && !nav.result?.errorText, 'không mở được bảng')
  await w.waitFor(async () => await w.run(page, '!!globalThis.__panelMessages'), 'bộ ghi chưa sẵn sàng')
  return page
}
const lockPanel180 = async (w, uid) => {
  const link = await w.run(w.sw, 'load().then(linkOf)')
  w.crm.channel(uid).haltReason = 'chua-ban-giao'
  w.crm.channel(uid).haltSeq = 7
  await w.setStore({ setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } }, activeHalt: { link, reason: 'chua-ban-giao', haltSeq: 7 } })
  return { link, haltSeq: 7 }
}
const clickText180 = (w, page, text) => w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent.trim() === ${JSON.stringify(text)}).click(); 1`)

test('Chromium 1.8.0: màn khoá hiện 3 bước, chặn ô khách, vẫn có Kết nối, Chép báo cáo, Ngắt', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await lockPanel180(w, uid)
    const start = w.crm.log.length
    const page = await tracedPanel180(w, id, false)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'), 'chưa hiện màn khoá')
    const body = await w.run(page, 'document.body.textContent')
    for (const text of ['1. Đồng bộ chat', '2. Tin cũ', '3. Tên nhóm']) assert.ok(body.includes(text))
    assert.equal(await w.run(page, `!!document.querySelector('[data-tile="customer"]')`), false)
    await w.run(w.sw, `chrome.tabs.update(${id}, {active:true})`)
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); 1`)
    await w.run(page, `document.dispatchEvent(new Event('visibilitychange')); 1`)
    await sleep(500)
    const lockMessages = await w.run(page, '__panelMessages')
    assert.ok(lockMessages.some(m => m.type === 'get-state'), 'bộ ghi phải bắt được get-state của lần mở này')
    assert.ok(!lockMessages.some(m => m.type?.startsWith('panel-')))
    assert.ok(!w.crm.log.slice(start).some(x => x.path.startsWith('panel/')))
    await w.run(page, `navigator.clipboard.writeText = async text => { globalThis.__copied = text }; 1`)
    await clickText180(w, page, 'Chép báo cáo')
    await w.waitFor(async () => !!(await w.run(page, 'globalThis.__copied')), 'chưa chép báo cáo')
    const report = await w.run(page, 'globalThis.__copied')
    assert.doesNotThrow(() => JSON.parse(report))
    await clickText180(w, page, 'Kết nối')
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('iframe[src="popup.html?view=panel"]')`), 'chưa mở màn kết nối')
    const frameBefore = await w.run(page, `(globalThis.__frame180 = document.querySelector('iframe'), 1)`)
    await w.run(w.sw, 'announce(); 1')
    await sleep(800)
    // Thông báo trạng thái không đẩy người dùng khỏi màn Kết nối, và không dựng lại iframe.
    assert.equal(frameBefore, 1)
    assert.equal(await w.run(page, `document.querySelector('iframe') === globalThis.__frame180`), true)
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'))
    // panel-changed của tab và visibilitychange cũng không làm trắng hay dựng lại màn Kết nối.
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); 1`)
    await w.run(page, `document.dispatchEvent(new Event('visibilitychange')); 1`)
    await sleep(800)
    assert.equal(await w.run(page, `document.querySelector('iframe') === globalThis.__frame180 && globalThis.__frame180.isConnected`), true)
    assert.ok((await w.run(page, `document.querySelector('button.head')?.textContent`)) === 'Kết nối CRM')
    await clickText180(w, page, 'Kết nối CRM')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Ngắt kết nối'), 'chưa trở lại màn khoá')
    assert.ok((await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'))
    await w.run(page, 'globalThis.confirm = () => true; 1')
    await clickText180(w, page, 'Ngắt kết nối')
    await w.waitFor(async () => !(await w.state()).connected, 'chưa ngắt kết nối')
  } finally { await w.close() }
})

test('Chromium 1.8.0: làm mới bảng chờ trạng thái mới trước khi đọc khách', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="customer"]:not(.off)')`), 'chưa hiện màn ô')
    // Phần nền chuyển sang khoá mà bảng chưa nhận state-changed; rồi panel-changed của tab tới trước.
    await w.setStore({ setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } } })
    await w.run(page, '__panelMessages.length = 0; 1')
    const start = w.crm.log.length
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); 1`)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'), 'chưa chuyển sang màn khoá')
    await sleep(500)
    const messages = await w.run(page, '__panelMessages')
    assert.ok(messages.some(m => m.type === 'get-state'))
    assert.ok(!messages.some(m => m.type?.startsWith('panel-')), `không được đọc khách khi đã khoá: ${JSON.stringify(messages.map(m => m.type))}`)
    assert.ok(!w.crm.log.slice(start).some(x => x.path.startsWith('panel/')))
  } finally { await w.close() }
})

const homePanel180 = async () => {
  const f = await setupPanelFoundation(); const { w, id, uid, open } = f
  await setupDone(w, uid); await panelTestAuth(w)
  w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
  await open({ threadId: 'panel-a', isGroup: false })
  const page = await tracedPanel180(w, id)
  await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="customer"]:not(.off)')`), 'chưa hiện màn ô')
  return { ...f, page }
}

test('Chromium 1.8.0: get-state lỗi khi làm mới thì không đọc khách theo trạng thái cũ', { timeout: 180000 }, async () => {
  const { w, id, uid, page } = await homePanel180()
  try {
    await w.setStore({ setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } } })
    await w.run(page, `(() => { const s = chrome.runtime.sendMessage; chrome.runtime.sendMessage = function (m, ...r) { if (m?.type === 'get-state') { __panelMessages.push(structuredClone(m)); return Promise.reject(new Error('lỗi thử')) } return s.call(this, m, ...r) } })(); __panelMessages.length = 0; 1`)
    const start = w.crm.log.length
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); 1`)
    await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'get-state'), 'chưa hỏi get-state')
    await sleep(800)
    const messages = await w.run(page, '__panelMessages')
    assert.ok(!messages.some(m => m.type?.startsWith('panel-')), `không được đọc khách khi chưa biết trạng thái mới: ${JSON.stringify(messages.map(m => m.type))}`)
    assert.ok(!w.crm.log.slice(start).some(x => x.path.startsWith('panel/')))
  } finally { await w.close() }
})

test('Chromium 1.8.0: màn Kết nối CRM mở từ màn ô không bị dựng lại khi tải khách xong', { timeout: 180000 }, async () => {
  const { w, id, page } = await homePanel180()
  try {
    await w.run(page, `document.querySelector('[data-tile="connect"]').click(); 1`)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('iframe[src="popup.html?view=panel"]')`), 'chưa mở màn kết nối')
    await w.run(page, `globalThis.__frame180 = document.querySelector('iframe'); __panelResults.length = 0; 1`)
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); 1`)
    await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'panel-view'), 'lượt tải khách chưa xong')
    await sleep(500)
    assert.equal(await w.run(page, `document.querySelector('iframe') === globalThis.__frame180 && globalThis.__frame180.isConnected`), true)
  } finally { await w.close() }
})

test('Chromium 1.8.0: Tin mẫu trả 404 không lặp yêu cầu', { timeout: 180000 }, async () => {
  const { w, page } = await homePanel180()
  try {
    w.crm.panelRepliesStatus = 404
    const start = w.crm.log.length
    await panelScreen(w, page, 'replies')
    await sleep(3000)
    const calls = w.crm.log.slice(start).filter(x => x.path === 'panel/quick-replies').length
    assert.ok(calls >= 1 && calls <= 2, `số lần đọc tin mẫu: ${calls}`)
    const views = w.crm.log.slice(start).filter(x => x.path.startsWith('panel/chat')).length
    assert.ok(views <= 2, `số lần đọc chat: ${views}`)
  } finally { await w.close() }
})

test('Chromium 1.8.0: hai lần gỡ thẻ bằng tay cùng chat đều trả 404 thì mỗi lần đều làm mới', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', canWrite: true, customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A', tags: [{ id: '22222222-2222-4222-8222-222222222222', name: 'Thẻ 1' }, { id: '33333333-3333-4333-8333-333333333333', name: 'Thẻ 2' }] } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="customer"]:not(.off)')`), 'chưa hiện màn ô')
    await panelScreen(w, page, 'tags')
    w.crm.panelTagStatus = 404
    for (const name of ['Thẻ 1', 'Thẻ 2']) {
      await w.waitFor(async () => await w.run(page, `[...document.querySelectorAll('.chip')].some(c => c.textContent.startsWith(${JSON.stringify(name)}))`), `chưa hiện ${name}`)
      const before = w.crm.log.filter(x => x.path.startsWith('panel/chat')).length
      await w.run(page, `[...document.querySelectorAll('.chip')].find(c => c.textContent.startsWith(${JSON.stringify(name)})).querySelector('button').click(); 1`)
      await w.waitFor(() => w.crm.log.filter(x => x.path.startsWith('panel/chat')).length > before, `404 khi gỡ ${name} chưa làm mới bảng`)
    }
  } finally { await w.close() }
})

test('Chromium 1.8.0: bấm Xuất hội thoại khi seq đã cũ thì không mở tab và bảng tự làm mới', { timeout: 180000 }, async () => {
  const { w, id, page } = await homePanel180()
  try {
    await w.run(w.sw, `globalThis.__opened180 = []; chrome.tabs.onCreated.addListener(tab => __opened180.push(tab.id)); tabSeq.set(${id}, (tabSeq.get(${id}) || 0) + 1); 1`)
    await w.run(page, '__panelMessages.length = 0; __panelResults.length = 0; 1')
    await w.run(page, `document.querySelector('[data-tile="inbox"]').click(); 1`)
    await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'panel-open-crm'), 'chưa có phản hồi mở CRM')
    const opened = (await w.run(page, '__panelResults')).find(r => r.type === 'panel-open-crm').value
    assert.equal(opened?.error, 'stale', JSON.stringify(opened))
    await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'get-state' || m.type === 'panel-view'), 'bảng chưa tự làm mới sau phản hồi cũ')
    await sleep(500)
    assert.equal(await w.run(w.sw, '__opened180.length'), 0)
  } finally { await w.close() }
})

test('Chromium 1.8.0: ô Gỡ dừng an toàn xuất hiện sau vẫn tìm được', { timeout: 180000 }, async () => {
  const { w, uid, page } = await homePanel180()
  try {
    assert.equal(await w.run(page, `!!document.querySelector('[data-tile="halt"]')`), false)
    const link = await w.run(w.sw, 'load().then(linkOf)')
    w.crm.channel(uid).haltReason = 'chua-ban-giao'; w.crm.channel(uid).haltSeq = 7
    await w.setStore({ activeHalt: { link, reason: 'chua-ban-giao', haltSeq: 7 } })
    await w.run(w.sw, 'announce(); 1')
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="halt"]')`), 'chưa thêm ô Gỡ dừng an toàn')
    await w.run(page, `(s => { s.value = 'go dung an toan'; s.dispatchEvent(new Event('input')) })(document.querySelector('input.search')); 1`)
    assert.equal(await w.run(page, `(t => !t.hidden && !t.closest('.sec').hidden)(document.querySelector('[data-tile="halt"]'))`), true)
    assert.equal(await w.run(page, `document.querySelector('[data-tile="disconnect"]').hidden`), true)
  } finally { await w.close() }
})

test('Chromium 1.8.0: màn Chat cập nhật số chờ khi nhận state-changed mà không rời màn', { timeout: 180000 }, async () => {
  const { w, page } = await homePanel180()
  try {
    await panelScreen(w, page, 'chat')
    await w.waitFor(async () => (await w.run(page, `document.querySelector('button.head')?.textContent`)) === 'Chat', 'chưa mở màn Chat')
    await w.run(page, `document.querySelector('button.head').focus(); 1`)
    await w.run(w.sw, `publicState().then(s => chrome.runtime.sendMessage({ type: 'state-changed', state: { ...s, queueCount: 7 } }).catch(() => {})).then(() => 1)`)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('· 7 chờ'), 'màn Chat chưa cập nhật số chờ')
    assert.ok((await w.run(page, `document.querySelector('button.head')?.textContent`)) === 'Chat')
    assert.equal(await w.run(page, 'document.activeElement?.textContent'), 'Chat', 'vẽ lại màn phải giữ nút đang được chọn')
    // Chat chỉ có mã số: đếm và nói rõ, không liệt kê mã số.
    const chats = [{ threadId: '7000001', isGroup: false, name: '7000001' }, { threadId: '7000002', isGroup: true, name: 'Nhóm chưa rõ tên 7000002' }, { threadId: '7000003', isGroup: false, name: 'Chị Lan' }]
    await w.run(w.sw, `publicState().then(s => chrome.runtime.sendMessage({ type: 'state-changed', state: { ...s, chats: ${JSON.stringify(chats)} } }).catch(() => {})).then(() => 1)`)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('2 chat chưa có tên'), 'màn Chat chưa ghi số chat chưa có tên')
    const shown = await w.run(page, 'document.body.textContent')
    assert.ok(shown.includes('Chị Lan') && !/700000/.test(shown), shown)
  } finally { await w.close() }
})

test('Chromium 1.8.0: tìm chức năng mở nhóm đang thu gọn nếu có kết quả', { timeout: 180000 }, async () => {
  const { w, page } = await homePanel180()
  try {
    await w.run(page, `[...document.querySelectorAll('.sh')].find(b => b.textContent.startsWith('KHÁCH HÀNG')).click(); 1`)
    assert.equal(await w.run(page, `document.querySelector('[data-tile="notes"]').closest('.grid').hidden`), true)
    await w.run(page, `(s => { s.value = 'ghi chu'; s.dispatchEvent(new Event('input')) })(document.querySelector('input.search')); 1`)
    assert.equal(await w.run(page, `(t => !t.hidden && !t.closest('.grid').hidden && !t.closest('.sec').hidden)(document.querySelector('[data-tile="notes"]'))`), true)
    await w.run(page, `(s => { s.value = ''; s.dispatchEvent(new Event('input')) })(document.querySelector('input.search')); 1`)
    assert.equal(await w.run(page, `document.querySelector('[data-tile="notes"]').closest('.grid').hidden`), true, 'xoá chữ tìm thì nhóm đã thu gọn phải thu gọn lại')
    await w.run(page, `[...document.querySelectorAll('.sh')].find(b => b.textContent.startsWith('KHÁCH HÀNG')).click(); 1`)
    assert.equal(await w.run(page, `document.querySelector('[data-tile="notes"]').closest('.grid').hidden`), false, 'bấm lại tên nhóm thì mở')
  } finally { await w.close() }
})

test('Chromium 1.8.0: dừng an toàn trên màn khoá có Gỡ dừng an toàn và Bỏ qua, dùng luôn', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    const halt = await lockPanel180(w, uid)
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Gỡ dừng an toàn'), 'chưa hiện dừng')
    await clickText180(w, page, 'Gỡ dừng an toàn')
    await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'halt-clear'), 'chưa gửi gỡ dừng')
    assert.deepEqual((await w.run(page, '__panelMessages')).find(m => m.type === 'halt-clear'), { type: 'halt-clear', ...halt })
    await w.waitFor(async () => !(await w.store('activeHalt')), 'chưa gỡ dừng')
    await lockPanel180(w, uid)
    await w.run(w.sw, 'announce(); 1')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Bỏ qua, dùng luôn'), 'chưa hiện bỏ qua')
    await clickText180(w, page, 'Bỏ qua, dùng luôn')
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="old"]')`), 'chưa hiện màn ô')
    assert.equal(await w.run(page, `document.querySelector('[data-tile="old"]').classList.contains('warning')`), true)
  } finally { await w.close() }
})

test('Chromium 1.8.0: hết khoá thì hiện 5 nhóm ô và ô tìm lọc theo tên', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await setupDone(w, uid)
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="notes"]')`), 'chưa hiện màn ô')
    const headings = await w.run(page, `[...document.querySelectorAll('.sh')].map(x => x.textContent)`)
    for (const title of ['KHÁCH HÀNG', 'TIN MẪU', 'DỮ LIỆU CRM', 'ĐỒNG BỘ', 'HỆ THỐNG']) assert.ok(headings.some(x => x.includes(title)))
    await w.run(page, `const s = document.querySelector('input[type=search]'); s.value = 'ghi chu'; s.dispatchEvent(new Event('input')); 1`)
    assert.deepEqual(await w.run(page, `[...document.querySelectorAll('[data-tile]')].filter(x => !x.hidden).map(x => x.querySelector('.lb').textContent)`), ['Ghi chú'])
  } finally { await w.close() }
})

test('Chromium 1.8.0: ô Khách đang chat mở màn riêng, quay lại về màn ô', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', canWrite: true, customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A', phoneE164: '+841234', tags: [{ id: '22222222-2222-4222-8222-222222222222', name: 'Tư vấn' }] } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await w.waitFor(async () => (await w.run(page, `document.querySelector('[data-tile="customer"] .sub')?.textContent`)) === 'Khách A', 'chưa hiện tên khách trên ô')
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('+841234'), 'chưa hiện khách')
    const body = await w.run(page, 'document.body.textContent')
    for (const text of ['Khách đang chat', 'Khách A', '+841234', 'Tư vấn', 'Mở trong CRM']) assert.ok(body.includes(text))
    await panelHome(w, page)
    assert.ok(await w.run(page, `!!document.querySelector('[data-tile="customer"]')`))
  } finally { await w.close() }
})

test('Chromium 1.8.0: đang ở màn khách A rồi bấm chat ẩn', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  let release
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách A' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await tracedPanel180(w, id)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Khách A'), 'chưa hiện khách A')
    const held = new Promise(resolve => { release = resolve })
    w.crm.panelHoldFor = path => path.startsWith('panel/chat?') && path.includes('threadId=panel-a') ? held : null
    const beforeHold = w.crm.log.length
    // Tải A qua đường làm mới thật của bảng (panel-changed từ phần nền), không tự gửi panel-view.
    await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed', tabId:${id}}).catch(()=>{}); 1`)
    await w.waitFor(() => w.crm.log.slice(beforeHold).some(x => x.path.startsWith('panel/chat?') && x.path.includes('panel-a')), 'chưa giữ phản hồi A')
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', {detail: JSON.stringify({kind:'hidden', ownerUid:${JSON.stringify(uid)}, ids:['panel-b']})})); 1`)
    await w.waitFor(async () => await w.run(w.sw, `hiddenLatest.get(${JSON.stringify(uid)})?.has('panel-b')`), 'chưa nhận danh sách ẩn')
    const crmStart = w.crm.log.length
    await w.run(page, '__panelMessages.length = 0; __panelResults.length = 0; 1')
    await open({ threadId: 'panel-b', isGroup: false })
    await w.waitFor(async () => !(await w.run(page, 'document.body.textContent')).includes('Khách A'), 'tên A chưa bị xoá trước khi thả')
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Không hiện cho chat này'), 'chưa hiện chat bị chặn')
    await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'panel-view' && r.value?.show === 'blocked'), 'panel-view chưa trả blocked')
    const messages = await w.run(page, '__panelMessages')
    assert.ok(messages.some(m => m.type === 'panel-view'))
    assert.ok(messages.filter(m => m.type?.startsWith('panel-')).every(m => m.type === 'panel-view'))
    assert.ok(!w.crm.log.slice(crmStart).some(x => x.path.startsWith('panel/')))
    const viewsBefore = (await w.run(page, '__panelResults')).filter(r => r.type === 'panel-view').length
    release(); release = null
    // Chờ chính lần tải A bị giữ trả về trang bảng, rồi mới kiểm DOM.
    await w.waitFor(async () => (await w.run(page, '__panelResults')).filter(r => r.type === 'panel-view').length > viewsBefore, 'lần tải A chưa trả về bảng')
    await sleep(500)
    // Phần nền tự coi phản hồi A là cũ (seq đã đổi): không có dữ liệu khách A nào tới trang.
    const late = (await w.run(page, '__panelResults')).filter(r => r.type === 'panel-view').slice(viewsBefore)
    assert.ok(late.length > 0 && late.every(r => !r.value?.data?.customer), JSON.stringify(late))
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Khách A'))
    assert.ok(!w.crm.log.slice(crmStart).some(x => x.path.startsWith('panel/')))
  } finally { release?.(); await w.close() }
})

test('Chromium 1.8.0: Xuất hội thoại và File khách mở đúng trang CRM', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'An' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="customer"]:not(.off)')`), 'chưa tải chat')
    await w.run(w.sw, `globalThis.__opened180 = []; chrome.tabs.onCreated.addListener(tab => __opened180.push(tab.id)); 1`)
    for (const path of ['inbox', 'customers']) {
      const before = await w.run(w.sw, '__opened180.length')
      await w.run(page, `document.querySelector('[data-tile="${path}"]').click(); 1`)
      await w.waitFor(async () => (await w.run(w.sw, '__opened180.length')) > before, `chưa mở ${path}`)
      await sleep(500)
      const ids = await w.run(w.sw, '__opened180.slice()')
      assert.equal(ids.length, before + 1, `phải mở đúng một tab ${path}`)
      const url = await w.run(w.sw, `chrome.tabs.get(${ids[before]}).then(t => t.pendingUrl || t.url)`)
      assert.ok(new URL(url).pathname.endsWith(`/${path}`), `sai URL: ${url}`)
    }
  } finally { await w.close() }
})

test('Chromium 1.8.0: chưa ghép thì bảng hiện màn kết nối trong iframe', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    w.zalo.hiddenIds = []
    await w.launch(); await loggedIn(w)
    const id = await w.run(w.sw, 'chrome.tabs.query({url: ZALO_URLS}).then(t => t[0].id)')
    const uid = w.zalo.uid
    await w.setStore({ setup: { [uid]: { status: 'running', groups: null, startedAt: Date.now(), syncedAt: 0 } } })
    w.crm.channel(uid).haltReason = 'chua-ban-giao'; w.crm.channel(uid).haltSeq = 7
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => await w.run(page, `(() => { const d = document.querySelector('iframe[src="popup.html?view=panel"]')?.contentDocument; const b = d?.querySelector('#connect-button'); return !!b && !b.disabled && b.getClientRects().length > 0 && b.textContent.includes('Kết nối') })()`), 'iframe chưa hiện nút Kết nối')
    await w.waitFor(async () => await w.run(page, `document.querySelector('iframe').contentDocument.querySelector('#account-name')?.textContent.includes('Tài khoản công việc')`), 'iframe chưa nhận tài khoản')
    await w.run(page, `globalThis.__states180 = []; chrome.runtime.onMessage.addListener(m => { if (m.type === 'state-changed') __states180.push(m.state) }); 1`)
    await w.run(page, `document.querySelector('iframe').contentDocument.querySelector('#connect-button').click(); 1`, true)
    await w.waitFor(async () => (await w.state()).connected, 'ghép nối qua iframe không thành công', 30000)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'), 'không tự chuyển sang màn khoá')
    await w.waitFor(async () => (await w.run(page, '__states180')).some(s => s.connected && s.setup?.status === 'running'), 'chưa nhận state-changed đã ghép')
  } finally { await w.close() }
})

test('Chromium 1.8.0: thông báo trạng thái không đẩy người dùng khỏi màn Ghi chú', { timeout: 180000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    await setupDone(w, uid); await panelTestAuth(w)
    w.crm.panelChats.set('panel-a', { kind: 'customer', canWrite: true, customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'An' } })
    await open({ threadId: 'panel-a', isGroup: false })
    const page = await tracedPanel180(w, id)
    await panelScreen(w, page, 'notes')
    await w.waitFor(async () => await w.run(page, '!!document.querySelector("textarea")'), 'chưa hiện ô ghi chú')
    await w.run(page, `document.querySelector('textarea').value = 'Bản nháp chưa lưu'; globalThis.__states180 = []; chrome.runtime.onMessage.addListener(m => { if (m.type === 'state-changed') __states180.push(m.state) }); 1`)
    await w.run(w.sw, 'announce(); 1')
    await w.waitFor(async () => (await w.run(page, '__states180')).some(s => s.connected && s.pairedUid === uid), 'chưa nhận state-changed')
    assert.ok((await w.run(page, `document.querySelector('button.head')?.textContent`)) === 'Ghi chú')
    assert.equal(await w.run(page, 'document.querySelector("textarea")?.value'), 'Bản nháp chưa lưu')
    await w.run(w.sw, 'disconnect().then(() => 1)')
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('iframe[src="popup.html?view=panel"]')`), 'chưa chuyển sang kết nối')
    await w.waitFor(async () => (await w.run(page, '__states180')).some(s => !s.connected), 'chưa nhận state-changed đã ngắt')
    assert.equal(await w.run(page, '!!document.querySelector("textarea")'), false)
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Ghi chú'))
  } finally { await w.close() }
})

test('Chromium 1.8.0: khoá tự mở khi setup xong', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    await lockPanel180(w, uid)
    const page = await tracedPanel180(w, id)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Đang chuẩn bị dữ liệu'), 'chưa hiện màn khoá')
    await w.run(page, `globalThis.__states180 = []; chrome.runtime.onMessage.addListener(m => { if (m.type === 'state-changed') __states180.push(m.state) }); 1`)
    await setupDone(w, uid)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="notes"]')`), 'setup xong chưa tự mở màn ô')
    assert.ok((await w.run(page, '__states180')).some(s => s.setup?.status === 'done'))
  } finally { await w.close() }
})

// ── 1.9.0: kết bạn theo danh sách, phần nền ───────────────────────────────────────
const FRIEND_UID = 'my-work-uid'
const FRIEND_TEXT = 'Chào anh chị, em ở trung tâm VNI ạ'
const friendPhone = n => `+8490100000${n}`
/** `n` người, số +8490100000<i>, mã Zalo 700<i>; `codes[i]` thêm mã lỗi hay `drop` cho người thứ i. */
const friendPeople = (n, codes = {}) => Object.fromEntries(Array.from({ length: n }, (_, i) => [friendPhone(i).slice(1), { uid: `700${i}`, ...codes[i] }]))
const friendWorld = async (people = friendPeople(3), prepare = () => {}) => {
  const w = await createWorld()
  w.zalo.hiddenIds = []
  w.zalo.people = people
  prepare(w)
  await w.launch(); await loggedIn(w); await w.pair()
  await w.waitFor(async () => w.crm.handoffBodies.length > 0 && (await w.state()).status === 'connected', 'chưa sẵn sàng')
  await openFriendPanel(w)
  return w
}
const openFriendPanel = async w => {
  await setupDone(w, FRIEND_UID)
  await panelTestAuth(w)
  w.panel = await w.target(`chrome-extension://${w.extId}/panel.html`)
  await w.waitFor(async () => await w.run(w.panel, '!!globalThis.chrome?.runtime?.sendMessage'), 'trang bảng chưa tải')
}
const friends = (w, message, page = w.panel) => w.run(page, `chrome.runtime.sendMessage(${JSON.stringify(message)}).then(x => x ?? null)`)
/** Bấm Gửi trên bảng bên: từ đây tiện ích tự chạy, test không gọi runActive. */
const startFriends = async (w, count) => {
  w.crm.nextPhones = Array.from({ length: count }, (_, i) => friendPhone(i))
  const answer = await friends(w, { type: 'friends-create', clientRequestId: crypto.randomUUID(), customerIds: w.crm.nextPhones.map(() => crypto.randomUUID()), template: FRIEND_TEXT, consent: true, staffId: w.crm.staffId })
  assert.equal(answer.ok, true, JSON.stringify(answer))
}
const friendRow = (w, i) => w.crm.batch.items[i]
const friendStatuses = w => w.crm.batch.items.map(row => row.status)
const gaps = rows => rows.slice(1).map((row, i) => row.at - rows[i].at)
const sentTo = (w, i) => w.zalo.friend('request').filter(row => row.peer === `700${i}`).length
const clearFriendHalt = async w => { const { halt } = await w.state(); assert.equal((await w.sendMessage({ type: 'halt-clear', link: halt.link, haltSeq: halt.haltSeq })).ok, true) }
const friendHalted = async (w, reason) => w.waitFor(async () => haltOf(w).haltReason === reason && Number.isSafeInteger((await w.state()).halt?.haltSeq), `chưa dừng an toàn vì ${reason}`, 40000)
const resumeFriends = w => friends(w, { type: 'friends-batch', id: w.crm.batch.id, action: 'resume' })
const holder = () => { let release; const wait = new Promise(resolve => { release = resolve }); return { wait, release } }
/** Không lời gọi kết bạn nào mới tới Zalo trong `ms`. */
const friendQuiet = async (w, ms = 8000) => { const before = w.zalo.friend().length; await sleep(ms); assert.equal(w.zalo.friend().length, before, 'vẫn còn lời gọi kết bạn') }

test('Chromium 1.9.0 nền: 10 người, các lời mời cách nhau 5–10 giây, và không để lại số, lời chào hay khoá ở đâu', { timeout: 240000 }, async () => {
  const w = await friendWorld(friendPeople(10))
  try {
    const seq0 = (await w.state()).friends.seq
    await startFriends(w, 10)
    await w.waitFor(async () => (await w.state()).friends.running, 'chưa báo đang chạy')
    const local = new Set(), session = new Set()
    await w.waitFor(async () => { local.add(await w.allStorage()); session.add(await w.allSession()); return w.crm.batch.status === 'done' }, 'chưa gửi xong 10 người', 150000)
    assert.deepEqual(friendStatuses(w), Array(10).fill('invited'))
    const asks = w.zalo.friend('request'), looks = w.zalo.friend('lookup')
    assert.deepEqual(asks.map(row => row.peer), Array.from({ length: 10 }, (_, i) => `700${i}`))
    for (const gap of gaps(asks)) assert.ok(gap >= 5000 && gap <= 10000, `hai lời mời cách ${gap} ms`)
    for (const gap of gaps(looks)) assert.ok(gap >= 5000, `hai lần tìm cách ${gap} ms`)
    asks.forEach((row, i) => assert.ok(row.at - looks[i].at < 3000, `tìm rồi mời cùng người mất ${row.at - looks[i].at} ms`))
    assert.ok(asks.every(row => row.message === FRIEND_TEXT))
    await w.waitFor(async () => { const { friends: now } = await w.state(); return !now.running && now.seq > seq0 }, 'chưa báo đã xong')
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('friendUids').then(x => Object.keys(x.friendUids || {}).length)`), 0, 'xong rồi thì không giữ mã Zalo nào')
    // Quét theo từng nơi: số, lời chào, mã Zalo, khoá.
    const secret = [FRIEND_TEXT, '90100000', 'TEN-ZALO-KHONG-GUI', ...secretMarkers()]
    for (const text of [...local, JSON.stringify(await w.report())]) for (const mark of [...secret, '"700']) assert.ok(!text.includes(mark), `còn dấu vết ${mark} trong storage.local hoặc báo cáo`)
    for (const text of session) {
      const { friendUids, ...rest } = JSON.parse(text)
      for (const mark of secret) assert.ok(!text.includes(mark), `còn dấu vết ${mark} trong storage.session`)
      assert.ok(!JSON.stringify(rest).includes('"700'), 'mã Zalo chỉ được nằm trong friendUids')
      for (const row of Object.values(friendUids || {})) assert.deepEqual(Object.keys(row).sort(), ['link', 'peerUid', 'uid'])
    }
    const sent = JSON.stringify(w.crm.log)
    for (const mark of ['TEN-ZALO-KHONG-GUI', ...secretMarkers()]) assert.ok(!sent.includes(mark), `CRM nhận ${mark}`)
    for (const row of w.crm.log.filter(row => row.path === 'active-calls')) assert.deepEqual(Object.keys(row.body).sort(), row.body.kind === 'contact-list' ? ['kind', 'nonce'] : ['itemId', 'kind', 'nonce'])
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: tìm chậm rồi nhanh thì hai lời mời vẫn cách ít nhất 5 giây', { timeout: 120000 }, async () => {
  const w = await friendWorld(friendPeople(4), world => { world.zalo.friendDelay = (kind, nth) => kind === 'friend-lookup' && nth % 2 === 1 ? 4000 : 0 })
  try {
    await startFriends(w, 4)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa xong', 60000)
    assert.deepEqual(friendStatuses(w), Array(4).fill('invited'))
    for (const gap of gaps(w.zalo.friend('request'))) assert.ok(gap >= 5000, `hai lời mời cách ${gap} ms`)
    for (const gap of gaps(w.zalo.friend('lookup'))) assert.ok(gap >= 5000, `hai lần tìm cách ${gap} ms`)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: phát chậm 2 giây rồi tải lại trang, hai lời mời vẫn cách 5 giây và lời gọi nhóm cách 15 giây', { timeout: 150000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  const slowPage = () => w.run(w.zaloTab, `(() => { const real = crypto.subtle.encrypt.bind(crypto.subtle); crypto.subtle.encrypt = (...args) => new Promise(done => setTimeout(done, 2000)).then(() => real(...args)) })()`)
  try {
    await slowPage()
    await startFriends(w, 2)
    await w.waitFor(async () => w.zalo.friend('request').length === 1 && w.crm.results.length === 2, 'chưa mời người đầu', 30000)
    await w.call('Page.reload', {}, w.zaloTab)
    await sleep(1500)
    await slowPage()
    await w.waitFor(async () => w.zalo.friend('request').length === 2, 'chưa mời người thứ hai', 40000)
    const asks = w.zalo.friend('request')
    assert.ok(asks[1].at - asks[0].at >= 5000, `cách ${asks[1].at - asks[0].at} ms`)
    await w.touchGroups(['1002'])
    await w.waitFor(async () => w.zalo.requests.some(row => row.kind === 'names'), 'chưa hỏi tên nhóm', 40000)
    const names = w.zalo.requests.find(row => row.kind === 'names')
    assert.ok(names.at - asks[1].at >= 15000, `lời gọi nhóm cách lời mời ${names.at - asks[1].at} ms`)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: xen với tên nhóm và tin cũ, cả hai chiều, vẫn cách 15 giây', { timeout: 300000 }, async () => {
  const w = await friendWorld(friendPeople(6), world => { world.zalo.groups['1001'] = makeGroupHistory('1001', 20) })
  try {
    const of = kind => w.zalo.requests.filter(row => row.kind === kind)
    await w.touchGroups(['1001'])
    await w.waitFor(async () => (await w.state()).chats.some(chat => chat.selected) && w.crm.channel(FRIEND_UID).chats.length === 1, 'nhóm chưa được CRM xác nhận')
    await startFriends(w, 6)
    await w.waitFor(async () => of('friend-request').length === 2, 'chưa mời hai người', 40000)
    await w.touchGroups(['1002'])
    await w.waitFor(async () => of('names').length === 1 && of('friend-request').length >= 4, 'tên nhóm chưa xen vào', 90000)
    await w.run(w.sw, `locked(async () => { const { setup } = await chrome.storage.local.get('setup'); setup['${FRIEND_UID}'].groups = ['1001']; await chrome.storage.local.set({ setup, history: { uid: '${FRIEND_UID}', status: 'running', reason: '', eligibleAt: 0 } }) })`)
    // Nhóm 1002 được bổ sung vào danh sách 15 nhóm nên cũng được lấy tin cũ, sau nhóm 1001.
    await w.waitFor(async () => of('cloud').length >= 1 && w.crm.batch.status === 'done', 'tin cũ chưa xen vào', 120000)
    const kindOf = row => row.kind.startsWith('friend-') ? 'friend' : row.kind
    const seen = new Set()
    w.zalo.requests.forEach((row, i) => {
      const before = w.zalo.requests[i - 1]
      if (!before || kindOf(before) === kindOf(row)) return
      seen.add(`${kindOf(before)}>${kindOf(row)}`)
      assert.ok(row.at - before.at >= 15000, `${before.kind} rồi ${row.kind} chỉ cách ${row.at - before.at} ms`)
    })
    assert.deepEqual([...seen].sort(), ['cloud>friend', 'friend>cloud', 'friend>names', 'names>friend'])
    for (const kind of ['friend-lookup', 'friend-request']) for (const gap of gaps(of(kind))) assert.ok(gap >= 5000)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: 216 lúc tìm và 225, 215, 222 lúc mời thì chạy tiếp, không dừng', { timeout: 150000 }, async () => {
  const w = await friendWorld(friendPeople(5, { 0: { lookup: 216 }, 1: { request: 225 }, 2: { request: 215 }, 3: { request: 222 } }))
  try {
    await startFriends(w, 5)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa xong', 80000)
    assert.deepEqual(friendStatuses(w), ['not_found', 'friend', 'unavailable', 'friend', 'invited'])
    assert.equal(haltOf(w).haltReason, null)
    assert.equal(sentTo(w, 0), 0)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: mã lạ, 216 lúc mời, mất mạng sau phát đều dừng; gỡ dừng thì tên nhóm chạy lại, kết bạn chờ bấm Tiếp tục', { timeout: 300000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  try {
    for (const [extra, reason, status] of [[{ request: -69 }, 'loi-zalo--69', 'unavailable'], [{ request: 216 }, 'loi-zalo-216', 'unavailable'], [{ drop: 'request' }, 'khong-ro-ket-qua', 'unknown'], [{ drop: 'lookup' }, 'khong-ro-ket-qua', 'queued']]) {
      w.zalo.people = friendPeople(2, { 0: extra }); w.zalo.requests.length = 0; w.crm.marks = []
      await startFriends(w, 2)
      await friendHalted(w, reason)
      assert.equal(friendRow(w, 0).status, status)
      const first = status === 'unavailable' && reason === 'loi-zalo-216'
      if (first) await w.touchGroups(['1002'])
      await friendQuiet(w, 7000)
      w.zalo.people = friendPeople(2)
      await clearFriendHalt(w)
      if (first) await w.waitFor(async () => w.zalo.requests.some(row => row.kind === 'names'), 'gỡ dừng mà tên nhóm không chạy lại', 40000)
      await friendQuiet(w, 5000)
      assert.equal(w.zalo.friend('request').length, status === 'queued' ? 0 : 1, `${reason}: ${JSON.stringify(w.zalo.friend().map(row => [row.kind, row.peer, row.at]))}`)
      await resumeFriends(w)
      await w.waitFor(async () => w.crm.batch.status === 'done', 'Tiếp tục mà không chạy', 50000)
      assert.deepEqual(friendStatuses(w), [status === 'queued' ? 'invited' : status, 'invited'])
      assert.equal(sentTo(w, 0), 1, 'người đã nhận hoặc có thể đã nhận thì không gửi lại')
    }
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: hai số cùng ra một mã Zalo thì đúng một lời mời', { timeout: 120000 }, async () => {
  const w = await friendWorld({ ...friendPeople(2), [friendPhone(1).slice(1)]: { uid: '7000' } })
  try {
    await startFriends(w, 2)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa xong', 40000)
    assert.deepEqual(friendStatuses(w), ['invited', 'cancelled'])
    assert.equal(w.zalo.friend('request').length, 1)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: mất danh sách ẩn lúc đang tìm thì không gửi mã, không mời; có lại thì tìm lại', { timeout: 150000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    w.zalo.holdFriend = async kind => { if (kind === 'friend-lookup' && w.zalo.friend('lookup').length === 1) await w.run(w.sw, `chrome.storage.session.set({ hiddenTabs: {} }).then(() => 1)`) }
    await startFriends(w, 1)
    await w.waitFor(async () => w.crm.results.length === 1, 'chưa báo kết quả tìm')
    assert.deepEqual([w.crm.results[0].friendResult, w.crm.results[0].peerId], ['found', null])
    assert.equal(friendRow(w, 0).status, 'queued')
    await friendQuiet(w)
    assert.equal(w.zalo.friend('request').length, 0)
    await w.call('Page.reload', {}, w.zaloTab)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'có danh sách lại mà không chạy tiếp', 40000)
    assert.equal(sentTo(w, 0), 1)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: ngắt rồi ghép tài khoản khác thì không lời mời nào từ tài khoản mới', { timeout: 150000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  try {
    w.crm.holdGrant = kind => kind === 'friend-request' ? new Promise(() => {}) : null
    await startFriends(w, 2)
    await w.waitFor(async () => friendRow(w, 0).status === 'sending', 'chưa tới bước mời')
    assert.ok((await w.allSession()).includes('"7000"'))
    await w.sendMessage({ type: 'disconnect' })
    assert.ok(!(await w.allSession()).includes('"7000"'), 'ngắt rồi mà còn mã Zalo')
    w.crm.holdGrant = null
    w.zalo.uid = 'other-uid'; w.zalo.name = 'Tài khoản khác'
    await w.call('Page.reload', {}, w.zaloTab)
    await w.waitFor(async () => (await w.state()).accountName === 'Tài khoản khác', 'chưa đổi tài khoản')
    await w.pair('Tài khoản khác')
    await friendQuiet(w, 10000)
    assert.equal(w.zalo.friend('request').length, 0)
    assert.equal(w.zalo.friend().filter(row => row.uid === 'other-uid').length, 0)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: friends-* chỉ nhận từ bảng bên, đủ điều kiện mới gọi CRM, lỗi trả đúng loại', { timeout: 150000 }, async () => {
  const w = await friendWorld()
  try {
    // Bảng tự hỏi friends-current khi mở và khi có trạng thái mới: tắt việc đó để chỉ đếm lời gọi của ca này.
    await w.waitFor(() => w.run(w.panel, `typeof ZaloFriends === 'object'`), 'bảng bên chưa nạp xong')
    await w.run(w.panel, 'ZaloFriends.update = () => {}; 1'); await sleep(1000); w.crm.friendPanel.length = 0
    const calls = () => w.crm.friendPanel.length
    const current = { type: 'friends-current' }
    const id = crypto.randomUUID()
    assert.equal(await friends(w, current, w.popup), null)
    assert.equal(calls(), 0)
    for (const bad of [{ type: 'friends-batch', id: 'x', action: 'pause' }, { type: 'friends-batch', id, action: 'delete' }, { type: 'friends-import-preview', rows: [] }, { type: 'friends-create', clientRequestId: 'x', customerIds: [] }, { type: 'friends-candidates', ids: ['x'] }, { type: 'friends-batch', id: [id], action: 'pause' }]) assert.deepEqual(await friends(w, bad), { error: 'invalid' })
    assert.equal(calls(), 0)
    assert.equal((await friends(w, { type: 'friends-candidates', search: 'An', page: 2, extra: 'bo' })).ok, true)
    assert.deepEqual(w.crm.friendPanel.at(-1).body, { search: 'An', tagId: null, page: 2 })
    assert.equal((await friends(w, { type: 'friends-import-commit', rows: [{ line: 2, name: 'An', phone: '0901000001', note: '', extra: 'bo' }] })).ok, true)
    assert.deepEqual(w.crm.friendPanel.at(-1), { action: 'import/commit', method: 'POST', uid: FRIEND_UID, body: { rows: [{ line: 2, name: 'An', phone: '0901000001', note: '' }] } })
    // Ghi chú quá 5.000 ký tự phải tới CRM vẫn dài quá để CRM báo dòng sai; vừa đủ thì giữ nguyên. Khoảng trắng ở chỗ cắt không được làm nó thành hợp lệ.
    await friends(w, { type: 'friends-import-preview', rows: ['A'.repeat(5000), 'A'.repeat(5001), 'A'.repeat(4990) + ' '.repeat(20) + 'B', '\u0085' + 'A'.repeat(5000) + 'B'].map((note, i) => ({ line: i + 2, name: 'An', phone: '0901000001', note })) })
    assert.deepEqual(w.crm.friendPanel.findLast(row => row.action === 'import/preview').body.rows.map(row => row.note.replace(/^[\s\u0085]+|[\s\u0085]+$/g, '').length > 5000), [false, true, true, true])
    w.crm.friendPanelReply = { status: 409, errorCode: 'FRIEND_BATCH_ACTIVE', data: { customerIds: [id, 'x'] } }
    assert.deepEqual(await friends(w, current), { error: 'conflict', data: { code: 'FRIEND_BATCH_ACTIVE', customerIds: [id] } })
    w.crm.friendPanelReply = { status: 403, errorCode: 'x y' }
    assert.deepEqual(await friends(w, current), { error: 'forbidden', data: { code: '' } })
    w.crm.friendPanelReply = { status: 500 }
    assert.equal((await friends(w, current)).error, 'network')
    w.crm.friendPanelReply = null
    const before = calls()
    await w.run(w.sw, `locked(async () => { const { setup } = await chrome.storage.local.get('setup'); setup['${FRIEND_UID}'].status = 'running'; setup['${FRIEND_UID}'].groups = null; await chrome.storage.local.set({ setup }) })`)
    assert.deepEqual(await friends(w, current), { error: 'locked' })
    await setupDone(w, FRIEND_UID)
    await w.setStore({ blocked: true })
    assert.deepEqual(await friends(w, current), { error: 'forbidden' })
    await w.setStore({ blocked: false })
    await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(({ panelAuth }) => chrome.storage.session.set({ panelAuth: { ...panelAuth, expiresAt: Date.now() - 1 } }))`)
    assert.deepEqual(await friends(w, current), { error: 'need-crm' })
    assert.equal(calls(), before)
    await panelTestAuth(w); w.crm.panelTokens.clear()
    assert.deepEqual(await friends(w, current), { error: 'need-crm' })
    assert.equal(await w.run(w.sw, `chrome.storage.session.get('panelAuth').then(x => x.panelAuth || null)`), null, 'thẻ bị từ chối phải bị xoá')
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: đóng tab ngay sau khi phát thì không rõ và không gửi lại', { timeout: 180000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  try {
    w.zalo.holdFriend = kind => kind === 'friend-request' ? new Promise(() => {}) : null
    await startFriends(w, 2)
    await w.waitFor(async () => w.zalo.friend('request').length === 1, 'chưa phát')
    const id = (await w.call('Target.getTargets')).result.targetInfos.find(t => t.type === 'page' && t.url.startsWith(`http://127.0.0.1:${w.zalo.port}/`)).targetId
    await w.closeTab(id)
    await friendHalted(w, 'khong-ro-ket-qua')
    assert.equal(friendRow(w, 0).status, 'unknown')
    w.zalo.holdFriend = null
    w.zaloTab = await w.target(`http://127.0.0.1:${w.zalo.port}/`)
    await w.waitFor(async () => (await w.state()).status === 'connected', 'chưa nối lại')
    await clearFriendHalt(w); await resumeFriends(w)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'người kế không chạy', 40000)
    assert.deepEqual([sentTo(w, 0), sentTo(w, 1)], [1, 1])
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: mã ẩn không vào request nào về CRM, và ẩn giữa hai bước thì không mời', { timeout: 180000 }, async () => {
  const w = await friendWorld(friendPeople(2), world => { world.zalo.hiddenIds = ['7000'] })
  try {
    let hiddenAt = 0
    w.crm.holdGrant = async kind => { if (kind === 'friend-request' && !hiddenAt) { await w.run(w.zaloTab, `window.pushHidden(['7000', '7001']); 1`); await sleep(1500); hiddenAt = Date.now() } }
    await startFriends(w, 2)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa xong', 60000)
    assert.deepEqual(friendStatuses(w), ['unavailable', 'unavailable'])
    assert.equal(w.zalo.friend('request').length, 0)
    assert.equal(w.crm.results.filter(row => row.outcome === 'not-sent').length, 1, 'giấy phép mời đã cấp phải được trả lại')
    assert.equal(w.crm.marks.length, 0)
    assert.ok(!JSON.stringify(w.crm.log).includes('7000"'), 'mã ẩn từ đầu lọt về CRM')
    assert.ok(!JSON.stringify(w.crm.log.filter(row => row.at >= hiddenAt)).includes('"7001"'), 'mã vừa ẩn lọt về CRM')
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: báo cáo tìm gửi lại không mang mã khi chat đã ẩn hoặc chưa biết danh sách ẩn', { timeout: 240000 }, async () => {
  for (const mode of ['an', 'chua-biet']) {
    const w = await friendWorld(friendPeople(1))
    try {
      w.crm.forceResult = { status: 503, data: null }
      await startFriends(w, 1)
      await w.waitFor(async () => (await w.store('pendingReports'))?.length === 1, 'chưa có báo cáo chờ')
      assert.ok(!(await w.allStorage()).includes('"7000"'), 'báo cáo chờ không được chứa mã')
      if (mode === 'an') { await w.run(w.zaloTab, `window.pushHidden(['7000']); 1`); await sleep(1500) }
      else await w.run(w.sw, `chrome.storage.session.set({ hiddenTabs: {} }).then(() => 1)`)
      w.crm.forceResult = null
      await w.waitFor(async () => w.crm.results.length >= 1, 'chưa gửi lại', 30000)
      assert.deepEqual([w.crm.results[0].friendResult, w.crm.results[0].peerId], ['found', null])
      if (mode === 'chua-biet') await friendQuiet(w, 7000)
      if (mode === 'an') await w.waitFor(async () => friendRow(w, 0).status === 'unavailable', 'tìm lại phải ra không dùng được', 20000)
      else assert.equal(friendRow(w, 0).status, 'queued')
      assert.equal(w.zalo.friend('request').length, 0)
    } finally { await w.close() }
  }
})

test('Chromium 1.9.0 nền: tắt Chrome giữa hai người và ngay sau khi CRM ghi kết quả thì mỗi người đúng một lời mời', { timeout: 240000 }, async () => {
  const w = await friendWorld(friendPeople(3))
  try {
    await startFriends(w, 3)
    await w.waitFor(async () => friendRow(w, 0).status === 'invited', 'chưa mời người đầu') // CRM vừa ghi kết quả
    await w.restartBrowser()
    await w.waitFor(async () => friendRow(w, 1).status === 'invited' && !(await w.store('activeRun')), 'chưa mời người thứ hai', 40000)
    await sleep(1500) // đang chờ nhịp cho người thứ ba, chưa xin phép
    assert.equal(w.crm.batch.items[2].tries, 0)
    await w.restartBrowser()
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa chạy hết', 40000)
    assert.deepEqual([0, 1, 2].map(i => sentTo(w, i)), [1, 1, 1])
    assert.equal(haltOf(w).haltReason, null)
    for (const gap of gaps(w.zalo.friend('request'))) assert.ok(gap >= 5000)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: tắt Chrome khi CRM đã cấp lời mời mà phản hồi chưa về thì gỡ dấu, tìm lại và mời đúng một lần', { timeout: 180000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    const hold = holder()
    w.crm.holdGrant = kind => kind === 'friend-request' ? hold.wait : null
    await startFriends(w, 1)
    await w.waitFor(async () => friendRow(w, 0).status === 'sending', 'chưa cấp')
    assert.equal((await w.store('activeRun')).phase, 'reserving')
    await w.killBrowser()
    w.crm.holdGrant = null; hold.release()
    await w.launch()
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa chạy lại', 40000)
    assert.deepEqual([friendRow(w, 0).status, sentTo(w, 0), w.zalo.friend('lookup').length, haltOf(w).haltReason], ['invited', 1, 2, null])
    assert.equal(w.crm.marks.length, 1)
  } finally { await w.close() }
})

for (const [name, sent, stop] of [
  ['nền đã ghi sending mà chưa giao cho trang', 0, w => w.run(w.sw, `(() => { const real = chrome.tabs.sendMessage.bind(chrome.tabs); chrome.tabs.sendMessage = (id, message, options) => message.type === 'fire' && message.message ? new Promise(() => {}) : real(id, message, options); return 1 })()`)],
  ['trang đã nhận lệnh mà chưa phát', 0, w => w.run(w.zaloTab, `(() => { const real = crypto.subtle.encrypt.bind(crypto.subtle); let n = 0; crypto.subtle.encrypt = (...args) => ++n === 2 ? new Promise(() => {}) : real(...args); return 1 })()`)],
  ['Zalo đã nhận mà nền chưa có kết quả', 1, async w => { w.zalo.holdFriend = kind => kind === 'friend-request' ? new Promise(() => {}) : null }],
]) test(`Chromium 1.9.0 nền: tắt Chrome khi ${name}: không rõ, dừng, không gửi lại`, { timeout: 180000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  try {
    await stop(w)
    await startFriends(w, 2)
    await w.waitFor(async () => { const run = await w.store('activeRun'); return run?.task === 'friend-request' && run.phase === 'sending' && w.zalo.friend('request').length === sent }, 'chưa tới điểm cần tắt')
    await sleep(500)
    await w.killBrowser()
    w.zalo.holdFriend = null
    await w.launch()
    await friendHalted(w, 'khong-ro-ket-qua')
    assert.equal(friendRow(w, 0).status, 'unknown')
    assert.equal(w.crm.marks.length, 1, 'có thể đã gửi nên phải giữ dấu')
    await friendQuiet(w, 5000)
    await openFriendPanel(w)
    await clearFriendHalt(w); await resumeFriends(w)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'người kế không chạy', 40000)
    assert.deepEqual([sentTo(w, 0), sentTo(w, 1), friendRow(w, 0).status], [sent, 1, 'unknown'])
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: CRM cấp trước 20 giờ mà phản hồi tới sau 20 giờ thì không gọi Zalo và trả giấy phép', { timeout: 120000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    w.crm.holdGrant = async kind => { if (kind === 'friend-request') await w.run(w.zaloTab, 'globalThis.__testHour = 20') }
    await startFriends(w, 1)
    await w.waitFor(async () => w.crm.results.some(row => row.outcome === 'not-sent'), 'chưa trả giấy phép')
    const grant = w.crm.grants.find(row => row.kind === 'friend-request')
    assert.equal(w.crm.results.find(row => row.outcome === 'not-sent').nonce, grant.nonce)
    assert.deepEqual([w.zalo.friend('request').length, w.crm.marks.length, haltOf(w).haltReason], [0, 0, null])
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: mở tab Zalo thứ hai giữa lượt thì chờ, đóng đi thì gửi tiếp', { timeout: 180000 }, async () => {
  const w = await friendWorld(friendPeople(3))
  try {
    await startFriends(w, 3)
    await w.waitFor(async () => friendRow(w, 0).status === 'invited', 'chưa mời người đầu')
    const second = await w.openZaloTab()
    await sleep(2500)
    await friendQuiet(w, 9000)
    await w.closeTab(second)
    const closedAt = Date.now()
    await w.waitFor(async () => w.crm.batch.status === 'done', 'đóng tab rồi mà không gửi tiếp', 70000)
    assert.deepEqual([0, 1, 2].map(i => sentTo(w, i)), [1, 1, 1])
    assert.ok(w.zalo.friend('request')[1].at - closedAt < 35000, 'chờ quá lâu sau khi đóng tab')
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: Tạm dừng lúc đang xin phép thì không phát; tạm dừng tin cũ không đụng tới kết bạn', { timeout: 150000 }, async () => {
  const w = await friendWorld(friendPeople(2))
  try {
    let act = () => friends(w, { type: 'friends-batch', id: w.crm.batch.id.toUpperCase(), action: 'pause' }) // GUID viết hoa vẫn là cùng một lượt
    w.crm.holdGrant = async kind => { if (kind === 'friend-request' && act) { const run = act; act = null; await run() } }
    await startFriends(w, 2)
    await w.waitFor(async () => w.crm.results.some(row => row.outcome === 'not-sent'), 'tạm dừng mà không trả giấy phép')
    await friendQuiet(w)
    assert.equal(w.zalo.friend('request').length, 0)
    act = () => w.sendMessage({ type: 'history-pause' })
    await resumeFriends(w)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'Tiếp tục mà không chạy', 40000)
    assert.deepEqual([sentTo(w, 0), sentTo(w, 1)], [1, 1])
    assert.equal(w.crm.results.filter(row => row.outcome === 'not-sent').length, 1)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: thẻ thiết bị bị thu hồi lúc xin phép thì ngắt ngay, không kẹt hàng đợi; ghép lại dùng được', { timeout: 120000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    w.crm.forceReserve = { status: 401, data: null, errorCode: 'UNAUTHORIZED' }
    await startFriends(w, 1)
    await w.waitFor(async () => { const { deviceToken, needsPair, activeRun } = JSON.parse(await w.allStorage()); return !deviceToken && needsPair && !activeRun }, '401 lúc xin phép phải ngắt liên kết', 15000)
    assert.equal(await w.run(w.sw, `Promise.race([locked(async () => 'chay'), new Promise(r => setTimeout(() => r('ket'), 3000))])`), 'chay')
    assert.equal(w.zalo.friend().length, 0)
    w.crm.forceReserve = null
    await w.pair()
    await w.waitFor(async () => (await w.state()).connected, 'không ghép lại được')
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: ghép sang liên kết khác đúng lúc xin phép thì mã dòng không sang liên kết mới', { timeout: 120000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    const deviceToken = await w.store('deviceToken')
    // Đổi thẻ ngay sau khi phần nền ghi `reserving`, trước khi nó gọi CRM: đúng khe hở giữa hai bước.
    await w.run(w.sw, `(() => {
      globalThis.__reserves = []
      const realFetch = fetch, realSet = chrome.storage.local.set.bind(chrome.storage.local)
      globalThis.fetch = (url, init) => { if (init?.method === 'POST' && String(url).endsWith('/active-calls')) __reserves.push(init.headers.Authorization); return realFetch(url, init) }
      chrome.storage.local.set = async values => { await realSet(values); if (values.activeRun?.phase === 'reserving') await realSet({ deviceToken: 'the-cua-lien-ket-b' }) }
      return 1
    })()`)
    await startFriends(w, 1)
    await w.waitFor(async () => (await w.run(w.sw, '__reserves')).length > 0, 'chưa xin phép')
    assert.equal((await w.run(w.sw, '__reserves'))[0], `Bearer ${deviceToken}`)
    await friendQuiet(w, 3000)
    assert.equal(w.zalo.friend().length, 0)
  } finally { await w.close() }
})

test('Chromium 1.9.0 nền: tạm dừng một lượt cũ không đụng tới bước đang xin phép của lượt mới', { timeout: 120000 }, async () => {
  const w = await friendWorld(friendPeople(1))
  try {
    const answers = []
    w.crm.holdGrant = async () => { answers.push(await friends(w, { type: 'friends-batch', id: crypto.randomUUID(), action: 'pause' })) }
    await startFriends(w, 1)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'lượt mới không chạy hết', 30000)
    assert.ok(answers.length >= 2 && answers.every(answer => answer.error))
    assert.equal(w.crm.results.filter(row => row.outcome === 'not-sent').length, 0)
    assert.equal(sentTo(w, 0), 1)
  } finally { await w.close() }
})

// ── 1.9.0: màn Kết bạn ───────────────────────────────────────────────────────────
const screenPeople = (n, extra = {}) => Array.from({ length: n }, (_, i) => ({ customerId: crypto.randomUUID(), name: `Khách ${i}`, phone: `+8490100${String(i).padStart(4, '0')}`, ...extra[i] }))
/** Mã Zalo cho `screenPeople`: người thứ i là 700<i>. */
const screenZalo = (n, codes = {}) => Object.fromEntries(Array.from({ length: n }, (_, i) => [`8490100${String(i).padStart(4, '0')}`, { uid: `700${i}`, ...codes[i] }]))
const screenWorld = async (people, zalo = screenZalo(people.length), prepare = () => {}) => friendWorld(zalo, w => { w.crm.friendPeople = people; prepare(w) })
const openFriends = async (w, { id = 0, pinned = false, rows = 1 } = {}) => {
  const page = await tracedPanel180(w, id, pinned)
  await panelScreen(w, page, 'friends')
  await w.waitFor(async () => await w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`) >= rows, 'chưa hiện danh sách khách')
  return page
}
const sendButton = (w, page) => w.run(page, `(() => { const b = document.querySelector('[data-action="send"]'); return { text: b.textContent, off: b.disabled } })()`)
const tickPerson = (w, page, i) => w.run(page, `document.querySelectorAll('[data-part="people"] .person input')[${i}].click(); 1`)
const typeGreeting = (w, page, text) => w.run(page, `(() => { const t = document.querySelector('[data-part="compose"] textarea'); t.value = ${JSON.stringify(text)}; t.dispatchEvent(new Event('input')); return 1 })()`)
const tickConsent = async (w, page) => {
  await w.waitFor(() => w.run(page, `!document.querySelector('[data-part="compose"] input[type=checkbox]').disabled`), 'chưa tick xác nhận được')
  await w.run(page, `document.querySelector('[data-part="compose"] input[type=checkbox]').click(); 1`)
}
const partText = (w, page, part) => w.run(page, `document.querySelector('[data-part="${part}"]').textContent`)
const progressIs = (w, page, text, time = 40000) => w.waitFor(async () => (await partText(w, page, 'progress')).includes(text), `tiến độ chưa hiện "${text}"`, time)
const createCalls = w => w.crm.friendPanel.filter(row => row.action === 'batches' && row.method === 'POST')

test('Chromium 1.9.0 màn Kết bạn: nút gửi mờ tới khi đủ người, lời chào và tick; gửi xong hiện đủ kết quả', { timeout: 150000 }, async () => {
  const people = screenPeople(4, { 2: { state: 'no_contact' }, 3: { state: 'friend' } })
  const w = await screenWorld(people)
  try {
    const page = await openFriends(w, { rows: 4 })
    assert.deepEqual(await w.run(page, `[...document.querySelectorAll('[data-part="people"] .person input')].map(x => x.disabled)`), [false, false, true, true])
    const list = await partText(w, page, 'people')
    for (const text of ['Khách 0', '0901 000 000', 'Chưa mời', 'Không liên hệ Zalo', 'Đã là bạn']) assert.ok(list.includes(text), `danh sách thiếu ${text}`)
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 0 người', off: true })
    await tickPerson(w, page, 0); assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 1 người', off: true })
    await typeGreeting(w, page, 'Chào {ten_khach}, em là {ten_nhan_vien} ở {ten_trang}'); assert.equal((await sendButton(w, page)).off, true)
    assert.ok((await partText(w, page, 'compose')).includes('Chào Khách 0, em là Cô Lan ở Trung tâm VNI'))
    await tickConsent(w, page); assert.equal((await sendButton(w, page)).off, false)
    await tickConsent(w, page); assert.equal((await sendButton(w, page)).off, true)
    await tickConsent(w, page)
    await typeGreeting(w, page, '   '); assert.equal((await sendButton(w, page)).off, true)
    await typeGreeting(w, page, `${'a'.repeat(143)}{ten_khach}`) // 143 + "Khách 0" = 150
    assert.equal((await sendButton(w, page)).off, false)
    await typeGreeting(w, page, `${'a'.repeat(144)}{ten_khach}`)
    assert.equal((await sendButton(w, page)).off, true); assert.ok((await partText(w, page, 'compose')).includes('với 1 người: Khách 0'))
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); assert.equal((await sendButton(w, page)).off, true, 'bỏ người cuối cùng thì phải mờ lại')
    await tickPerson(w, page, 0); await tickPerson(w, page, 1)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 2/2 · 2 đã mời')
    assert.deepEqual(createCalls(w).map(row => [row.body.customerIds, row.body.template, row.body.consent]), [[[people[0].customerId, people[1].customerId], FRIEND_TEXT, true]])
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 0 người', off: true })
    assert.equal(await w.run(page, `document.querySelector('[data-part="compose"] input[type=checkbox]').checked`), false, 'lượt sau phải xác nhận lại')
    assert.ok((await partText(w, page, 'compose')).includes('Hôm nay còn: 28 lời mời'))
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: mở được khi chưa mở chat và khi đang ở chat ẩn, không gửi panel-view', { timeout: 180000 }, async () => {
  const { w, id, uid } = await setupPanelFoundation()
  try {
    w.crm.friendPeople = screenPeople(2)
    await setupDone(w, uid); await panelTestAuth(w)
    for (const openChats of [{}, { [id]: { ownerUid: uid, blocked: true } }]) {
      await w.run(w.sw, `chrome.storage.session.set({ openChats: ${JSON.stringify(openChats)} }).then(() => 1)`)
      const page = await tracedPanel180(w, id)
      await w.waitFor(async () => (await w.run(page, '__panelResults')).some(r => r.type === 'panel-view'), 'màn ô chưa hỏi chat')
      assert.equal(await w.run(page, `document.querySelector('[data-tile="customer"]').classList.contains('off')`), true)
      await panelScreen(w, page, 'friends')
      await w.waitFor(async () => (await partText(w, page, 'people')).includes('Khách 1'), 'chưa hiện danh sách khách')
      await w.run(page, '__panelMessages.length = 0; 1')
      await w.run(w.sw, `chrome.runtime.sendMessage({type:'panel-changed',tabId:${id}}).catch(()=>{}); announce(); 1`)
      await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'get-state'), 'chưa làm mới')
      await sleep(800)
      const types = (await w.run(page, '__panelMessages')).map(m => m.type)
      assert.ok(!types.some(type => type.startsWith('panel-')), `màn Kết bạn không được hỏi về chat: ${types}`)
      assert.ok((await partText(w, page, 'people')).includes('Khách 1'))
      await panelHome(w, page)
      await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'panel-view'), 'về màn ô thì phải đọc lại chat')
    }
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: bấm gửi hai lần nhanh chỉ một lượt; mất mạng rồi bấm lại dùng cùng mã yêu cầu', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(2))
  try {
    const page = await openFriends(w, { rows: 2 })
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    w.crm.friendPanelReply = { status: 500 }
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'compose')).includes('Không rõ CRM đã nhận chưa'), 'không báo lỗi mạng')
    w.crm.friendPanelReply = null
    assert.equal((await sendButton(w, page)).off, false, 'phải bấm lại được')
    await w.run(page, `(() => { const b = document.querySelector('[data-action="send"]'); b.click(); b.click(); b.dispatchEvent(new MouseEvent('click')); return 1 })()`)
    await progressIs(w, page, 'Đã xong 1/1')
    const first = createCalls(w)
    assert.equal(first.length, 2); assert.equal(first[0].body.clientRequestId, first[1].body.clientRequestId)
    await w.waitFor(async () => await w.run(page, `!document.querySelectorAll('[data-part="people"] .person input')[1].disabled && document.querySelectorAll('[data-part="people"] .person input')[0].disabled`), 'người đã mời phải mờ')
    await tickPerson(w, page, 1); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => createCalls(w).length === 3, 'lượt thứ hai không tạo được')
    assert.notEqual(createCalls(w)[2].body.clientRequestId, first[0].body.clientRequestId, 'lượt mới phải có mã mới')
    await progressIs(w, page, 'Đã xong 1/1'); assert.equal(w.zalo.friend('request').length, 2)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: nhập Excel: xem trước, lưu, nguồn chuyển sang tệp', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(2))
  try {
    const page = await openFriends(w, { rows: 2 })
    await w.waitFor(async () => await w.run(page, `[...document.querySelectorAll('button')].some(b => b.textContent.includes('Nhập Excel') && !b.hidden)`), 'chưa hiện nút nhập')
    const choose = async name => {
      const found = await w.call('Runtime.evaluate', { expression: `document.querySelector('input[type=file]')` }, page)
      const set = await w.call('DOM.setFileInputFiles', { files: [new URL(`./fixtures/${name}`, import.meta.url).pathname], objectId: found.result.result.objectId }, page)
      assert.ok(!set.error, JSON.stringify(set.error))
    }
    await tickPerson(w, page, 0)
    await choose('khach.xlsx')
    await w.waitFor(async () => (await partText(w, page, 'sheet')).includes('1 khách mới · 3 đã có · 1 dòng sai'), 'chưa xem trước')
    assert.ok((await partText(w, page, 'sheet')).includes('Dòng 6: Số điện thoại không hợp lệ'))
    assert.equal(w.crm.friendPeople.length, 2, 'xem trước không được tạo khách')
    // Người khác vừa đăng nhập mà màn chưa kịp biết: không được lưu tệp dưới tên người mới.
    const { panelAuth } = JSON.parse(await w.allSession()), swap = value => w.run(w.sw, `chrome.storage.session.set({ panelAuth: ${JSON.stringify(value)} }).then(() => 1)`)
    await swap({ ...panelAuth, issuedAt: panelAuth.issuedAt + 1 })
    await clickText180(w, page, 'Lưu vào CRM')
    await w.waitFor(async () => (await partText(w, page, 'sheet')).includes('Mở CRM và đăng nhập'), 'không từ chối lưu')
    assert.equal(w.crm.friendPanel.some(row => row.action === 'import/commit'), false); assert.equal(w.crm.friendPeople.length, 2)
    await swap(panelAuth)
    // Danh sách của tệp về chậm: khách CRM cũ không được còn trên màn để tick nhầm.
    const slow = holder(), saving = holder(); w.crm.friendPanelAfter = async action => { if (action === 'import/commit') await saving.wait; if (action === 'candidates') await slow.wait }
    await clickText180(w, page, 'Lưu vào CRM')
    // Đang lưu thì không thay được tệp, để không mất kết quả của lần lưu.
    await w.waitFor(async () => w.crm.friendPanel.at(-1).action === 'import/commit', 'chưa lưu')
    assert.equal(await w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent.includes('Nhập Excel')).disabled`), true)
    await choose('khach.xlsx'); await sleep(500); saving.release()
    await w.waitFor(async () => w.crm.friendPanel.at(-1).body?.ids, 'chưa đọc danh sách của tệp')
    assert.equal(await w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`), 0, 'còn khách ngoài tệp')
    slow.release(); w.crm.friendPanelAfter = null
    await w.waitFor(async () => await w.run(page, `document.querySelector('[data-part="pick"] select').selectedOptions[0].textContent`) === 'Excel: khach.xlsx', 'nguồn chưa chuyển sang tệp')
    await w.waitFor(async () => (await partText(w, page, 'people')).includes('0901 234 567'), 'chưa hiện khách của tệp')
    assert.equal(await w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`), 1)
    assert.equal(w.crm.friendPeople.length, 3)
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 0 người', off: true }, 'đổi sang tệp thì bỏ lựa chọn cũ')
    assert.equal(w.crm.friendPanel.filter(row => row.action === 'import/commit').length, 1)
    // Đang đọc tệp thì người khác đăng nhập, CRM chưa kịp cho biết là ai: các dòng của người trước không được gửi dưới phiên mới.
    const count = action => w.crm.friendPanel.filter(row => row.action === action).length
    await w.run(page, `(() => { const real = Blob.prototype.arrayBuffer; Blob.prototype.arrayBuffer = function () { window.reading = true; return new Promise(go => { window.finishReading = go }).then(() => real.call(this)) } })(); 1`)
    await choose('khach.xlsx')
    await w.waitFor(async () => await w.run(page, 'window.reading === true'), 'chưa đọc tệp')
    const [previews, reads] = [count('import/preview'), count('batches/current')], hold = holder()
    w.crm.friendPanelAfter = async action => { if (action === 'batches/current') await hold.wait }
    w.crm.staffId = crypto.randomUUID(); await swap({ ...panelAuth, issuedAt: panelAuth.issuedAt + 2 }); await w.run(w.sw, 'noteFriends(); 1')
    await w.waitFor(async () => count('batches/current') > reads, 'chưa hỏi ai đang đăng nhập')
    await w.run(page, 'window.finishReading(); 1'); await new Promise(resolve => setTimeout(resolve, 1000))
    assert.equal(count('import/preview'), previews, 'gửi tệp của người trước dưới phiên mới')
    hold.release()
    await w.waitFor(async () => (await partText(w, page, 'compose')).includes('Nhân viên khác vừa đăng nhập'), 'chưa nhận ra người mới')
    assert.equal(count('import/preview'), previews); assert.equal((await partText(w, page, 'sheet')).includes('khach.xlsx'), false)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: Reviewer không thấy nút nhập nhưng vẫn chọn được khách CRM', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(1), undefined, x => { x.crm.canImport = false })
  try {
    const page = await openFriends(w)
    await w.waitFor(async () => (await partText(w, page, 'compose')).includes('Hôm nay còn: 30'), 'chưa đọc xong lượt gửi')
    assert.equal(await w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent.includes('Nhập Excel')).checkVisibility()`), false)
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    assert.equal((await sendButton(w, page)).off, false)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: đổi chat khi đang soạn không mất lựa chọn; đổi nơi khác rồi về vẫn còn', { timeout: 150000 }, async () => {
  const { w, id, uid, open } = await setupPanelFoundation()
  try {
    w.crm.friendPeople = screenPeople(3)
    await setupDone(w, uid); await panelTestAuth(w)
    const page = await openFriends(w, { id, pinned: true, rows: 3 })
    await tickPerson(w, page, 1); await typeGreeting(w, page, 'Đang gõ dở'); await tickConsent(w, page)
    await w.run(page, `globalThis.__text190 = document.querySelector('textarea'); __text190.focus(); __panelMessages.length = 0; 1`)
    await open({ threadId: 'panel-a', isGroup: false }); await open({ threadId: 'panel-b', isGroup: false })
    await w.run(w.sw, 'announce(); 1')
    await w.waitFor(async () => (await w.run(page, '__panelMessages')).some(m => m.type === 'get-state'), 'bảng không nhận việc đổi chat')
    await sleep(800)
    assert.deepEqual(await w.run(page, `[document.querySelector('textarea') === __text190, document.activeElement === __text190, __text190.value, [...document.querySelectorAll('[data-part="people"] input')].map(x => x.checked)]`), [true, true, 'Đang gõ dở', [false, true, false]])
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 1 người', off: false })
    await panelHome(w, page); await panelScreen(w, page, 'friends')
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 1 người', off: false })
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: đóng màn khi đang gửi, mở lại thấy tiến độ; Tạm dừng, Tiếp tục, Huỷ phần còn lại', { timeout: 200000 }, async () => {
  const w = await screenWorld(screenPeople(4))
  try {
    const page = await openFriends(w, { rows: 4 })
    await w.run(page, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => (await sendButton(w, page)).text === 'Gửi lời mời cho 4 người', 'Chọn tất cả chưa chọn đủ')
    await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, '1 đã mời')
    await w.call('Page.navigate', { url: 'about:blank' }, page) // đóng bảng; lượt vẫn chạy ở phần nền
    await w.waitFor(async () => w.crm.batch.items.filter(row => row.status === 'invited').length >= 2, 'đóng bảng thì lượt không chạy tiếp', 30000)
    const again = await tracedPanel180(w, 0, false)
    await w.waitFor(async () => /Đang gửi \d\/4/.test(await w.run(again, `document.querySelector('[data-tile="friends"] .sub')?.textContent || ''`)), 'ô Kết bạn chưa hiện tiến độ')
    await panelScreen(w, again, 'friends'); await progressIs(w, again, '2 đã mời')
    assert.equal(createCalls(w).length, 1)
    await clickText180(w, again, 'Tạm dừng'); await progressIs(w, again, 'Tạm dừng'); await progressIs(w, again, 'Nhân viên đã tạm dừng')
    await w.waitFor(async () => !w.crm.batch.items.some(row => ['looking', 'sending'].includes(row.status)), 'lời gọi dở chưa xong')
    const before = w.zalo.friend('request').length
    await friendQuiet(w)
    await w.run(again, 'globalThis.confirm = () => true; 1')
    await clickText180(w, again, 'Huỷ phần còn lại'); await progressIs(w, again, 'Đã huỷ phần còn lại')
    await friendQuiet(w)
    assert.equal(w.zalo.friend('request').length, before)
    assert.equal(w.crm.batch.status, 'cancelled')
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: tên khách chứa thẻ HTML hiện nguyên văn', { timeout: 150000 }, async () => {
  const name = '<img src=x onerror="window.__xss190=1"><b>An</b>'
  const w = await screenWorld(screenPeople(1, { 0: { name } }))
  try {
    const page = await openFriends(w)
    await tickPerson(w, page, 0); await typeGreeting(w, page, 'Chào {ten_khach}'); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 1/1')
    await typeGreeting(w, page, 'Chào {ten_khach}')
    assert.ok((await partText(w, page, 'people')).includes(name)); assert.ok((await partText(w, page, 'progress')).includes(name))
    assert.deepEqual(await w.run(page, `[document.querySelectorAll('#panel img, #panel b').length, window.__xss190 || 0]`), [0, 0])
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: dừng an toàn: hiện lý do, cần Gỡ dừng rồi Tiếp tục', { timeout: 200000 }, async () => {
  const w = await screenWorld(screenPeople(2), screenZalo(2, { 0: { request: -69 } }))
  try {
    const page = await openFriends(w, { rows: 2 })
    await tickPerson(w, page, 0); await tickPerson(w, page, 1); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await friendHalted(w, 'loi-zalo--69')
    const button = text => w.run(page, `(() => { const b = [...document.querySelectorAll('button')].find(b => b.textContent === ${JSON.stringify(text)}); return b ? { seen: b.checkVisibility(), off: b.disabled } : null })()`)
    await w.waitFor(async () => (await partText(w, page, 'alert')).includes('Zalo báo lỗi -69'), 'chưa hiện lý do dừng')
    await progressIs(w, page, 'Tạm dừng 1/2'); await progressIs(w, page, 'Gỡ dừng an toàn trước, rồi bấm Tiếp tục')
    assert.deepEqual(await button('Tiếp tục'), { seen: true, off: true })
    w.zalo.people = screenZalo(2)
    await clickText180(w, page, 'Gỡ dừng an toàn')
    await w.waitFor(async () => (await button('Tiếp tục')).off === false, 'gỡ dừng rồi mà chưa bấm Tiếp tục được')
    assert.equal((await button('Gỡ dừng an toàn')).seen, false)
    await friendQuiet(w)
    await clickText180(w, page, 'Tiếp tục')
    await progressIs(w, page, 'Đã xong 2/2 · 1 đã mời · 1 không mời được')
    assert.equal(sentTo(w, 0), 1)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: tìm ở CRM, xem thêm, chọn tất cả tối đa 200 và báo số ngày; chưa bật thì không gửi được', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(230, { 0: { state: 'no_contact' } }), {})
  try {
    const page = await openFriends(w, { rows: 50 })
    const count = () => w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`)
    await clickText180(w, page, 'Xem thêm'); await w.waitFor(async () => await count() === 100, 'chưa hiện trang hai')
    const type = text => w.run(page, `(() => { const i = document.querySelector('[data-part="pick"] input[type=search]'); i.value = ${JSON.stringify(text)}; i.dispatchEvent(new Event('input')); return 1 })()`)
    await type('Khách 22'); await w.waitFor(async () => await count() === 11, 'ô tìm không lọc') // 22, 220–229
    await type('0901 000 005'); await w.waitFor(async () => await count() === 1, 'không tìm được theo số')
    await type(''); await w.waitFor(async () => await count() === 50, 'xoá ô tìm mà danh sách không về')
    // Đổi ô tìm: hàng cũ và nút xem thêm mất ngay, không đợi CRM; CRM lỗi thì cũng không hiện lại người của bộ lọc cũ.
    const slow = holder(); w.crm.friendPanelAfter = async action => { if (action === 'candidates') { await slow.wait; return { status: 502 } } }
    const left = await w.run(page, `(() => { const i = document.querySelector('[data-part="pick"] input[type=search]'); i.value = 'Khách 22'; i.dispatchEvent(new Event('input'))
      return [document.querySelectorAll('[data-part="people"] .person').length, [...document.querySelectorAll('[data-part="pick"] button')].find(b => b.textContent === 'Xem thêm').checkVisibility()] })()`)
    assert.deepEqual(left, [0, false], 'còn người của bộ lọc cũ trong lúc chờ')
    slow.release(); await w.waitFor(async () => (await w.run(page, `[...document.querySelectorAll('[data-part="pick"] > p')].at(-1).textContent`)) !== '', 'không báo lỗi khi CRM hỏng')
    assert.equal(await count(), 0); w.crm.friendPanelAfter = null
    await type(''); await w.waitFor(async () => await count() === 50, 'hết lỗi mà danh sách không về')
    await w.run(page, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => (await sendButton(w, page)).text === 'Gửi lời mời cho 200 người', 'Chọn tất cả phải dừng ở 200')
    assert.ok((await partText(w, page, 'pick')).includes('Mỗi lượt tối đa 200 người.'))
    assert.ok((await partText(w, page, 'compose')).includes('Dự kiến mất 7 ngày'))
    assert.equal(await w.run(page, `document.querySelector('[data-part="people"] input').checked`), false, 'người có thẻ Không liên hệ không được chọn')
    await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page); assert.equal((await sendButton(w, page)).off, false)
    w.crm.friendMode = 'Off'
    await panelHome(w, page); await panelScreen(w, page, 'friends')
    await w.waitFor(async () => (await partText(w, page, 'alert')).includes('CRM chưa bật'), 'chưa báo là chưa bật')
    assert.equal((await sendButton(w, page)).off, true)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: nhân viên khác đăng nhập thì bỏ phần đang soạn, không gửi bằng xác nhận của người trước', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(2))
  try {
    const page = await openFriends(w, { rows: 2 })
    const compose = async () => { await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page) }
    const empty = () => w.run(page, `document.querySelector('[data-part="compose"] textarea').value === '' && !document.querySelector('[data-part="compose"] input[type=checkbox]').checked && document.querySelector('[data-action="send"]').textContent === 'Gửi lời mời cho 0 người'`)
    const rows = () => w.waitFor(async () => await w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`) === 2, 'danh sách chưa hiện lại')
    // Màn chưa biết đã đổi người: CRM từ chối, màn bỏ phần đang soạn.
    await compose(); w.crm.staffId = crypto.randomUUID()
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(empty, 'còn giữ phần soạn của người trước')
    assert.ok((await partText(w, page, 'compose')).includes('Nhân viên khác vừa đăng nhập CRM'))
    assert.equal(w.crm.batch, null)
    // Màn tự biết khi đọc lại lượt gửi.
    await rows(); await compose(); w.crm.staffId = crypto.randomUUID()
    await w.run(w.sw, 'noteFriends(); 1')
    await w.waitFor(empty, 'đọc lại mà không bỏ phần soạn')
    // Người mới tự chọn, tự xác nhận thì gửi được.
    await rows(); await compose()
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 1/1')
    assert.equal(createCalls(w).at(-1).body.staffId, w.crm.staffId)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: đóng bảng lúc chưa rõ CRM đã nhận, mở lại vẫn dùng mã cũ nên không có lượt thứ hai', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(2), screenZalo(2, { 0: { lookup: 216 } }))
  try {
    let page = await openFriends(w, { rows: 2 })
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    w.crm.friendPanelAfter = action => action === 'batches' ? { status: 502 } : null
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'compose')).includes('Không rõ CRM đã nhận chưa'), 'không báo chưa rõ')
    await w.call('Page.navigate', { url: 'about:blank' }, page)
    const slot = `friendRequest|${await w.store('crmOrigin')}|${await w.store('pairedUid')}|${w.crm.staffId}`
    const held = async () => JSON.parse(await w.allSession())[slot]
    const kept = JSON.stringify(await w.allSession())
    assert.equal(await held(), createCalls(w)[0].body.clientRequestId)
    assert.ok(!kept.includes(FRIEND_TEXT) && !kept.includes(w.crm.friendPeople[0].customerId), 'chỉ được giữ mã yêu cầu')
    w.crm.friendPanelAfter = null
    await w.run(w.sw, 'wakeFriends(); 1')
    await w.waitFor(async () => w.crm.batch.status === 'done', 'lượt đầu chưa xong', 40000)
    // Nhân viên khác gửi (và bị từ chối) ở giữa: không được đè mã của người trước.
    const owner = w.crm.staffId; w.crm.staffId = crypto.randomUUID()
    page = await openFriends(w, { rows: 2 })
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    w.crm.friendPanelReply = { status: 500 }
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => createCalls(w).length === 2, 'người thứ hai chưa gửi')
    w.crm.friendPanelReply = null; w.crm.staffId = owner; w.crm.friendPanel = w.crm.friendPanel.filter(row => row.body?.staffId === owner || row.action !== 'batches')
    await w.call('Page.navigate', { url: 'about:blank' }, page)
    page = await openFriends(w, { rows: 2 })
    const box = i => `document.querySelector('[data-part="people"] input[data-id="${w.crm.friendPeople[i].customerId}"]')`
    await w.run(page, `${box(1)}.click(); 1`); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Những người còn chọn chưa nằm trong lượt này'), 'không nói người còn chọn chưa được gửi')
    const [first, second] = createCalls(w)
    assert.equal(second.body.clientRequestId, first.body.clientRequestId); assert.equal(w.crm.friendRequests.size, 1)
    assert.equal(await w.run(page, `${box(1)}.checked`), true, 'người chưa gửi phải còn được chọn')
    await tickConsent(w, page); await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => w.crm.friendRequests.size === 2, 'lượt mới phải tạo được')
    await w.waitFor(async () => await held() === undefined, 'CRM đã nhận thì phải bỏ mã')
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: chọn thêm người trong lúc chờ CRM thì người đó vẫn còn được chọn', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(3))
  try {
    // Chưa biết ai đang đăng nhập thì chưa đọc danh sách, chưa cho chọn hay soạn: bản nháp nào cũng có chủ.
    const early = holder(); w.crm.friendPanelAfter = async action => { if (action === 'batches/current') await early.wait }
    const page = await openFriends(w, { rows: 0 }), hold = holder()
    const shown = () => w.run(page, `['pick', 'compose'].some(part => document.querySelector('[data-part="' + part + '"]').checkVisibility())`)
    await w.waitFor(async () => w.crm.friendPanel.some(row => row.action === 'batches/current'), 'chưa hỏi lượt hiện tại')
    assert.equal(await shown(), false); assert.equal(w.crm.friendPanel.some(row => row.action === 'candidates'), false)
    early.release()
    await w.waitFor(async () => await shown() && await w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`) === 3, 'biết nhân viên rồi thì phải chọn được')
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    w.crm.friendPanelAfter = async action => { if (action === 'batches') await hold.wait; if (action === 'candidates') return { status: 502 } }
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => createCalls(w).length === 1, 'chưa gửi yêu cầu')
    await tickPerson(w, page, 1); hold.release()
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Những người còn chọn chưa nằm trong lượt này'), 'không nói người chọn thêm chưa được gửi')
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 1 người')
    assert.equal(w.crm.batch.items.length, 1)
    assert.deepEqual(await w.run(page, `[...document.querySelectorAll('[data-part="people"] .person input')].map(i => i.checked)`), [false, true, false], 'ô tick phải khớp người còn chọn, kể cả khi CRM chưa trả lại danh sách')
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Chưa đọc lại được trạng thái'), 'không báo khi đọc lại hỏng')
    const first = () => w.run(page, `(() => { const e = document.querySelector('[data-part="people"] .person'); return [e.querySelector('input').disabled, e.textContent.includes('Chưa mời')] })()`)
    assert.deepEqual(await first(), [true, false], 'người vừa gửi vẫn chọn lại được')
    w.crm.friendPanelAfter = null
    await w.waitFor(async () => (await partText(w, page, 'people')).includes('Đã mời') && !(await partText(w, page, 'pick')).includes('Chưa đọc lại được'), 'không tự đọc lại', 30000)
    // Người vừa bị gắn thẻ không liên hệ: CRM bỏ qua, màn phải nói tên, kể cả khi vừa bỏ chọn người đó trong lúc chờ.
    await progressIs(w, page, 'Đã xong 1/1')
    const again = holder(); w.crm.friendPanelAfter = async action => { if (action === 'batches') await again.wait }
    await w.waitFor(async () => (await w.run(page, `document.querySelectorAll('[data-part="people"] .person input')[0].disabled`)), 'chưa đọc lại danh sách')
    await tickPerson(w, page, 2); w.crm.friendPeople[2].state = 'no_contact'
    await tickConsent(w, page); await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => createCalls(w).length === 2, 'chưa gửi yêu cầu thứ hai')
    await tickPerson(w, page, 2); again.release()
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Đã bỏ 1 người không còn mời được: Khách 2'), 'không nói ai bị bỏ qua')
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: CRM báo không có quyền thì xoá khách và tiến độ đang hiện; chưa đăng nhập thì ẩn, có lại thì hiện lại', { timeout: 150000 }, async () => {
  const w = await screenWorld(screenPeople(3))
  try {
    const page = await openFriends(w, { rows: 3 })
    const text = () => w.run(page, 'document.body.innerText'), count = () => w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`)
    const typed = () => w.run(page, `document.querySelector('[data-part="compose"] textarea').value`)
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 1/1')
    // Chưa đăng nhập CRM: ẩn hết, nhưng cùng người đăng nhập lại thì lời chào đang soạn vẫn còn.
    await typeGreeting(w, page, FRIEND_TEXT)
    const { panelAuth } = JSON.parse(await w.allSession())
    await w.run(w.sw, `chrome.storage.session.remove('panelAuth').then(() => { noteFriends(); return 1 })`)
    await w.waitFor(async () => (await text()).includes('Mở CRM và đăng nhập'), 'không nhắc đăng nhập CRM')
    assert.ok(!(await text()).includes('Khách ') && !(await text()).includes('Đã xong'), 'còn hiện khách khi chưa đăng nhập')
    await w.run(w.sw, `chrome.storage.session.set({ panelAuth: ${JSON.stringify(panelAuth)} }).then(() => { noteFriends(); return 1 })`)
    await w.waitFor(async () => (await text()).includes('Khách 1'), 'đăng nhập lại mà danh sách không về')
    assert.equal(await typed(), FRIEND_TEXT)
    // Người không có quyền đăng nhập: mất cả danh sách, lựa chọn, lời chào và tiến độ, không chỉ ẩn đi.
    await tickPerson(w, page, 1)
    w.crm.friendPanelReply = { status: 403 }
    await w.run(w.sw, 'noteFriends(); 1')
    await w.waitFor(async () => (await text()).includes('Bạn không có quyền dùng phần này'), 'không báo thiếu quyền')
    const left = await w.run(page, 'document.body.textContent')
    assert.ok(!/Khách \d|0901 00|Đã xong|\+84/.test(left), 'còn dữ liệu của người trước')
    assert.equal(await typed(), ''); assert.equal(await count(), 0)
    // Có quyền lại thì đọc lại từ đầu.
    w.crm.friendPanelReply = null
    await w.run(w.sw, 'noteFriends(); 1')
    await w.waitFor(async () => await count() === 3, 'có quyền lại mà danh sách không về')
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người')
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: bỏ chọn tất cả lúc đang tìm thì kết quả tìm vẫn hiện', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(3))
  try {
    const page = await openFriends(w, { rows: 3 }), hold = holder()
    await tickPerson(w, page, 0)
    const asked = () => w.crm.friendPanel.filter(row => row.action === 'candidates' && row.body.search === 'Khách 2').length
    w.crm.friendPanelAfter = async action => { if (action === 'candidates') await hold.wait }
    await w.run(page, `(() => { const e = document.querySelector('[data-part="pick"] input[type=search]'); e.value = 'Khách 2'; e.dispatchEvent(new Event('input', { bubbles: true })) })(); 1`)
    await w.waitFor(async () => asked() === 1, 'chưa tìm')
    await w.run(page, `document.querySelector('[data-action="pick-none"]').click(); 1`); hold.release()
    await w.waitFor(async () => { const names = await w.run(page, `[...document.querySelectorAll('[data-part="people"] .person')].map(e => e.textContent)`); return names.length === 1 && names[0].includes('Khách 2') }, 'kết quả tìm bị bỏ')
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người')
    // Chọn ở bộ lọc này rồi tìm người khác: "Chọn tất cả" chỉ thêm, không bỏ người đã chọn trước.
    await tickPerson(w, page, 0)
    await w.run(page, `(() => { const e = document.querySelector('[data-part="pick"] input[type=search]'); e.value = 'Khách 1'; e.dispatchEvent(new Event('input', { bubbles: true })) })(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'people')).includes('Khách 1'), 'chưa tìm xong')
    await w.run(page, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => (await sendButton(w, page)).text === 'Gửi lời mời cho 2 người', 'Chọn tất cả làm mất người đã chọn ở bộ lọc trước')
    await w.run(page, `document.querySelector('[data-action="pick-none"]').click(); 1`)
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người')
    assert.equal(await w.run(page, `document.querySelector('[data-action="pick-none"]').checkVisibility()`), false)
    // Bỏ tick một người trong lúc "Chọn tất cả" còn chờ CRM: người đó không được chọn lại.
    const late = holder(); w.crm.friendPanelAfter = async action => { if (action === 'candidates') await late.wait }
    const all = () => w.crm.friendPanel.filter(row => row.body?.all).length, before = all()
    await tickPerson(w, page, 0); await w.run(page, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => all() === before + 1, 'chưa hỏi CRM'); await tickPerson(w, page, 0); late.release()
    await w.waitFor(() => w.run(page, `!document.querySelector('[data-action="pick-all"]').disabled`), 'chọn tất cả không xong')
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người', 'người vừa bỏ tick bị chọn lại')
    w.crm.friendPanelAfter = null
    // Không có ai khớp thì nói rõ, kể cả khi lọc.
    await w.run(page, `(() => { const e = document.querySelector('[data-part="pick"] input[type=search]'); e.value = 'không ai tên này'; e.dispatchEvent(new Event('input', { bubbles: true })) })(); 1`)
    assert.equal((await partText(w, page, 'pick')).includes('Không tìm thấy ai.'), false, 'báo không có ai trước khi CRM trả lời')
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Không tìm thấy ai.'), 'không báo khi không có ai')
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: câu trả lời cũ của CRM tới muộn không mở khoá hay chọn lại ai', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(3))
  try {
    const page = await openFriends(w, { rows: 3 }), hold = holder()
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    // CRM đã đọc xong cả ba người còn mời được, nhưng trang và "Chọn tất cả" về chậm; đọc lại theo mã thì vẫn nhanh.
    w.crm.friendPanelAfter = async action => { const { body } = w.crm.friendPanel.at(-1); if (action === 'candidates' && !body.ids) await hold.wait }
    const waiting = () => w.crm.friendPanel.filter(row => row.action === 'candidates' && !row.body.ids).length, before = waiting()
    await w.run(page, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => waiting() === before + 2, 'chưa hỏi CRM'); w.crm.friendPeople[1].state = 'no_contact'
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 1/1')
    const boxes = () => w.run(page, `[...document.querySelectorAll('[data-part="people"] .person input')].map(i => [i.disabled, i.checked])`)
    await w.waitFor(async () => (await partText(w, page, 'people')).includes('Đã mời') && (await boxes())[1][0], 'chưa đọc lại sau lượt gửi')
    hold.release()
    await w.waitFor(async () => (await sendButton(w, page)).text === 'Gửi lời mời cho 1 người', 'chọn tất cả chưa xong hoặc chọn cả người đã khoá')
    await sleep(500)
    assert.deepEqual(await boxes(), [[true, false], [true, false], [false, true]])
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: hơn 1.000 người đang hiện thì người ở cuối vẫn được cập nhật sau khi gửi', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(1001))
  try {
    const page = await openFriends(w, { rows: 50 })
    const count = () => w.run(page, `document.querySelectorAll('[data-part="people"] .person').length`)
    for (let n = 50; n < 1001; n = Math.min(1001, n + 50)) { await clickText180(w, page, 'Xem thêm'); const want = Math.min(1001, n + 50); await w.waitFor(async () => await count() === want, `chưa hiện ${want} người`) }
    await tickPerson(w, page, 1000); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await progressIs(w, page, 'Đã xong 1/1')
    await w.waitFor(() => w.run(page, `[...document.querySelectorAll('[data-part="people"] .person')].at(-1).textContent.includes('Đã mời')`), 'người thứ 1.001 còn trạng thái cũ')
    assert.equal(await w.run(page, `[...document.querySelectorAll('[data-part="people"] .person input')].at(-1).disabled`), true)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: lần đầu chưa tới CRM, bấm lại mà CRM bỏ một người thì nói tên và bỏ chọn người đó', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(2))
  try {
    const page = await openFriends(w, { rows: 2 })
    await tickPerson(w, page, 0); await tickPerson(w, page, 1); await typeGreeting(w, page, FRIEND_TEXT); await tickConsent(w, page)
    w.crm.friendPanelReply = { status: 502 }
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'compose')).includes('Không rõ CRM đã nhận chưa'), 'không báo chưa rõ')
    assert.equal(w.crm.batch, null)
    w.crm.friendPanelReply = null; w.crm.friendPeople[1].state = 'no_contact'
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => (await partText(w, page, 'pick')).includes('Đã bỏ 1 người không còn mời được: Khách 1'), 'không nói ai bị bỏ')
    assert.ok(!(await partText(w, page, 'pick')).includes('chưa nằm trong lượt'))
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người')
    assert.equal(w.crm.batch.items.length, 1)
  } finally { await w.close() }
})

test('Chromium 1.9.0 màn Kết bạn: đăng nhập CRM đổi thì ẩn ngay, chỉ hiện lại khi CRM xác nhận được là ai', { timeout: 120000 }, async () => {
  const w = await screenWorld(screenPeople(3))
  try {
    const page = await openFriends(w, { rows: 3 })
    const text = () => w.run(page, 'document.body.innerText'), greeting = () => w.run(page, `document.querySelector('[data-part="compose"] textarea').value`)
    const reads = () => w.crm.friendPanel.filter(row => row.action === 'batches/current').length
    const { panelAuth } = JSON.parse(await w.allSession())
    const login = issuedAt => w.run(w.sw, `chrome.storage.session.set({ panelAuth: ${JSON.stringify({ ...panelAuth, issuedAt })} }).then(() => { noteFriends(); return 1 })`)
    await tickPerson(w, page, 0); await typeGreeting(w, page, FRIEND_TEXT)
    // CRM từ chối thẻ ở một lời gọi khác của tiện ích: màn không tự hỏi gì mà vẫn phải ẩn.
    w.crm.friendPanelReply = { status: 401 }
    const seq = (await w.state()).friends.seq
    const answer = await w.run(page, `chrome.runtime.sendMessage({ type: 'friends-import-preview', rows: [{ line: 1, name: 'Mới', phone: '0901000009' }] })`)
    assert.equal(answer.error, 'need-crm')
    const after = (await w.state()).friends
    assert.ok(after.seq > seq && after.login === null, 'phần nền phải báo ngay khi thẻ bị từ chối')
    await w.waitFor(async () => !(await text()).includes('Khách '), 'thẻ bị từ chối mà còn hiện khách')
    // Có thẻ mới nhưng chưa đọc được là của ai: vẫn ẩn.
    w.crm.friendPanelReply = { status: 502 }
    const before = reads()
    await login(panelAuth.issuedAt + 1)
    await w.waitFor(async () => reads() > before && (await text()).includes('Không đọc được lượt gửi từ CRM'), 'không báo lỗi đọc CRM')
    assert.ok(!(await text()).includes('Khách ') && !(await text()).includes('Lời chào'), 'chưa biết là ai mà đã hiện lại')
    // Cùng người: tự thử lại rồi hiện lại nguyên bản nháp.
    w.crm.friendPanelReply = null
    await w.waitFor(async () => (await text()).includes('Khách 1'), 'không tự thử lại', 20000)
    assert.equal(await greeting(), FRIEND_TEXT); assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 1 người')
    // Thẻ mới của người khác, không qua lúc đăng xuất, mà CRM trả lời chậm: ẩn ngay từ lúc đổi thẻ, rồi bỏ bản nháp.
    const hold = holder(); w.crm.friendPanelAfter = async action => { if (action === 'batches/current') await hold.wait }
    w.crm.staffId = crypto.randomUUID(); await login(panelAuth.issuedAt + 2)
    await w.waitFor(async () => !(await text()).includes('Khách '), 'chưa biết là ai mà còn hiện khách')
    hold.release()
    await w.waitFor(async () => (await text()).includes('Khách 1') && await greeting() === '', 'còn bản nháp của người trước')
    assert.equal((await sendButton(w, page)).text, 'Gửi lời mời cho 0 người')
  } finally { await w.close() }
})

/** Như lúc cài lại (dữ liệu trống) hay cập nhật (`keepData`) tiện ích khi tab Zalo đang mở sẵn: tab cũ không còn nối với tiện ích. */
const reinstallWithOpenZaloTab = async (w, { keepData = false } = {}) => {
  // Tiện ích giải nén chỉ nạp lại được khi bật chế độ nhà phát triển, như trên máy nhân viên.
  const page = await w.target('chrome://extensions/'); await sleep(1000)
  await w.run(page, 'chrome.developerPrivate.updateProfileConfiguration({ inDeveloperMode: true }).then(()=>1)')
  await w.run(w.popup, `${keepData ? 'Promise.resolve()' : 'chrome.storage.local.clear().then(()=>chrome.storage.session.clear())'}.then(()=>{ setTimeout(()=>chrome.runtime.reload(), 100); return 1 })`)
  let seen = ''
  for (let i = 0; i < 6; i++) { // mở lúc tiện ích đang nạp lại thì ra trang lỗi: mở lại
    await sleep(2000)
    w.popup = await w.target(`chrome-extension://${w.extId}/popup.html`)
    await sleep(1500)
    seen = await w.run(w.popup, `location.href + ' ' + !!globalThis.chrome?.runtime?.sendMessage + ' ' + document.querySelector('#tab-hint')?.textContent`).catch(error => String(error))
    if (/ true ./.test(seen) && !seen.endsWith('undefined')) return
  }
  assert.fail(`không mở lại được cửa sổ nhỏ: ${seen}`)
}
const accountCard = w => w.run(w.popup, `document.querySelector('#account-name').textContent + ' | ' + document.querySelector('#tab-hint').textContent`)

test('Chromium 1.9.1: tab Zalo mở sẵn lúc cài lại tiện ích thì nói cần tải lại, tải lại xong nhận ra tài khoản', { timeout: 90000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.waitFor(async () => (await accountCard(w)).startsWith('Tài khoản công việc'), 'chưa nhận ra tài khoản lúc đầu')
    await reinstallWithOpenZaloTab(w)
    await sleep(6000) // cho nhịp báo lại 5 giây của trang chạy hết: tab cũ thật sự không tự nối lại
    const card = await accountCard(w)
    assert.ok(card.startsWith('Chưa nhận ra tài khoản | '), card)
    assert.match(card, /tải lại tab Zalo/i)
    await w.call('Page.reload', {}, w.zaloTab)
    await w.waitFor(async () => (await accountCard(w)) === 'Tài khoản công việc | Đã thấy tài khoản trên tab Zalo', async () => `tải lại rồi vẫn chưa nhận ra: ${await accountCard(w)}`)
  } finally { await w.close() }
})

test('Chromium 1.9.1: chưa mở tab Zalo và tab Zalo chưa đăng nhập có câu hướng dẫn riêng', { timeout: 90000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.waitFor(async () => (await accountCard(w)).startsWith('Tài khoản công việc'), 'chưa nhận ra tài khoản lúc đầu')
    await reinstallWithOpenZaloTab(w)
    const { targetInfos } = (await w.call('Target.getTargets')).result
    for (const t of targetInfos.filter(t => t.type === 'page' && t.url.startsWith(`http://127.0.0.1:${w.zalo.port}/`))) await w.closeTab(t.targetId)
    await w.waitFor(async () => /Chưa mở tab Zalo/.test(await accountCard(w)), async () => `chưa báo thiếu tab: ${await accountCard(w)}`)
    await w.call('Target.createTarget', { url: `http://127.0.0.1:${w.zalo.port}/chua-dang-nhap` })
    await w.waitFor(async () => /chưa đăng nhập/.test(await accountCard(w)), async () => `chưa báo cần đăng nhập: ${await accountCard(w)}`)
  } finally { await w.close() }
})

test('Chromium 1.9.1: đã từng thấy tài khoản nhưng tab cần tải lại hoặc đã đóng thì vẫn nói việc cần làm', { timeout: 90000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.waitFor(async () => (await accountCard(w)) === 'Tài khoản công việc | Đã thấy tài khoản trên tab Zalo', 'chưa nhận ra tài khoản lúc đầu')
    // Tab báo một tài khoản khác với tài khoản đã thấy: không được xác nhận tên cũ.
    assert.equal(await w.run(w.sw, `(async () => { const [tab] = await chrome.tabs.query({ url: ZALO_URLS }); const uid = tabs.get(tab.id); tabs.set(tab.id, 'u-khac'); const reason = await missingAccountReason(await load()); tabs.set(tab.id, uid); return reason })()`), 'other-account')
    assert.equal(await w.run(w.sw, 'load().then(missingAccountReason)'), '')
    await reinstallWithOpenZaloTab(w, { keepData: true })
    await w.waitFor(async () => /^Tài khoản công việc .*tải lại tab Zalo/.test(await accountCard(w)), async () => `chưa nhắc tải lại: ${await accountCard(w)}`)
    await w.call('Page.reload', {}, w.zaloTab)
    await w.waitFor(async () => /Đã thấy tài khoản/.test(await accountCard(w)), async () => `tải lại rồi vẫn chưa nhận ra: ${await accountCard(w)}`)
    const { targetInfos } = (await w.call('Target.getTargets')).result
    for (const t of targetInfos.filter(t => t.type === 'page' && t.url.startsWith(`http://127.0.0.1:${w.zalo.port}/`))) await w.closeTab(t.targetId)
    await w.waitFor(async () => /Chưa mở tab Zalo/.test(await accountCard(w)), async () => `đóng tab rồi vẫn báo cũ: ${await accountCard(w)}`)
  } finally { await w.close() }
})

for (const [name, action, sleepFirst] of [
  ['trang đổi địa chỉ tại chỗ', `history.pushState({}, '', '/chua-dang-nhap?buoc=2')`],
  ['phần nền đang ngủ mà trang đổi địa chỉ tại chỗ', `history.pushState({}, '', '/chua-dang-nhap?buoc=2')`, true],
  ['trang mở khung con', `const f = document.createElement('iframe'); f.src = '/chua-dang-nhap?khung=1'; document.body.append(f)`],
]) test(`Chromium 1.9.1: ${name} trước khi đăng nhập xong vẫn nhận ra tài khoản`, { timeout: 90000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.waitFor(async () => (await accountCard(w)).startsWith('Tài khoản công việc'), 'chưa nhận ra tài khoản lúc đầu')
    await w.run(w.sw, `globalThis.__loads = []; chrome.tabs.onUpdated.addListener((id, c) => __loads.push(JSON.stringify(c))); 1`)
    await w.call('Page.navigate', { url: `http://127.0.0.1:${w.zalo.port}/chua-dang-nhap` }, w.zaloTab)
    await w.waitFor(async () => /chưa đăng nhập/.test(await accountCard(w)), async () => `trang mới chưa gắn: ${await accountCard(w)}`)
    if (sleepFirst) { // trang của tiện ích đang mở sẽ đánh thức phần nền trước: đóng nó, cho ngủ, rồi để chính sự kiện của tab đánh thức
      await w.call('ServiceWorker.enable', {}, w.popup); await w.call('ServiceWorker.stopAllWorkers', {}, w.popup); await sleep(500)
      const { targetInfos } = (await w.call('Target.getTargets')).result
      assert.ok(!targetInfos.some(t => t.type === 'service_worker' && t.url.includes(w.extId)), 'phần nền chưa ngủ')
      await w.closeTab(targetInfos.find(t => t.url.endsWith('/popup.html')).targetId)
    }
    await w.run(w.zaloTab, `${action}; 1`)
    await sleep(1500)
    if (sleepFirst) { w.popup = await w.target(`chrome-extension://${w.extId}/popup.html`); await sleep(1500); await w.attachWorker() }
    await w.run(w.zaloTab, `JSON.parse(JSON.stringify({ error_code: 0, data: { uid: 'u-moi', zpw_enk: 'k' } })); JSON.parse(JSON.stringify({ data: { profile: { userId: 'u-moi', displayName: 'Tài khoản mới' } } })); 1`)
    await w.waitFor(async () => (await accountCard(w)) === 'Tài khoản mới | Đã thấy tài khoản trên tab Zalo', async () => `không nhận ra: ${await accountCard(w)}; onUpdated=${await w.run(w.sw, 'globalThis.__loads?.join(" ")')}`)
  } finally { await w.close() }
})

test('Chromium 1.9.3: chép được báo cáo kỹ thuật ngay trong bảng bên khi chưa ghép; báo cáo nói vì sao chưa nhận ra, không lộ mã', { timeout: 90000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch()
    await w.waitFor(async () => (await accountCard(w)).startsWith('Tài khoản công việc'), 'chưa nhận ra tài khoản lúc đầu')
    const good = await w.report()
    assert.deepEqual(good.nhanTaiKhoan, { daGhep: false, coQuyenZalo: true, thieu: '', soTab: 1, tab: [{ taiXong: true, cauNoi: true, hook: true, trangCoTaiKhoan: true, nenCoTaiKhoan: true, maTrang: 'dung' }] })
    await reinstallWithOpenZaloTab(w)
    const stale = await w.report()
    assert.equal(stale.nhanTaiKhoan.thieu, 'reload-tab')
    assert.equal(stale.nhanTaiKhoan.tab[0].cauNoi, false)
    // Nền còn nhớ mã trang nhưng tab không trả lời: không có gì để đối chiếu nên không được ghi là đúng.
    await w.attachWorker()
    await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(([tab]) => { docMem.set(tab.id, 'ma-cu'); return 1 })`)
    assert.equal((await w.report()).nhanTaiKhoan.tab[0].maTrang, 'khong-ro')
    for (const secret of [w.zalo.uid, w.zalo.name, '127.0.0.1']) assert.ok(!JSON.stringify([good, stale]).includes(secret), `lọt ${secret}`)
    const shown = page => w.run(page, `(() => { const b = document.querySelector('#panel-report-button'); return !!b && getComputedStyle(b).display !== 'none' })()`)
    assert.equal(await shown(w.popup), false)
    const panel = await w.target(`chrome-extension://${w.extId}/popup.html?view=panel`)
    await w.waitFor(async () => await shown(panel).catch(() => false), 'bảng bên chưa có nút chép báo cáo')
    await w.run(panel, `Object.defineProperty(navigator, 'clipboard', { value: { writeText: async text => { globalThis.__copied = text } } }); document.querySelector('#panel-report-button').click(); 1`)
    await w.waitFor(async () => (JSON.parse(await w.run(panel, 'globalThis.__copied || "{}"'))).nhanTaiKhoan?.thieu === 'reload-tab', 'bấm nút mà chưa chép báo cáo')
  } finally { await w.close() }
})

const zaloGate = w => w.run(w.sw, 'load().then(async s => statusOf(s, await hiddenKnown(s)))')
/** Trang Zalo có khung con tải mãi không xong, rồi mở tab CRM đè lên. Trả về hàm dọn. */
const hangZaloFrame = async w => {
  const server = http.createServer(() => {})
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve))
  await w.run(w.sw, `globalThis.__status = []; chrome.tabs.onUpdated.addListener((id, c) => { if (c.status && tabs.has(id)) __status.push(c.status) }); 1`)
  await w.run(w.zaloTab, `{ const f = document.createElement('iframe'); f.src = 'http://127.0.0.1:${server.address().port}/treo'; document.body.append(f) } 1`)
  await w.run(w.sw, `chrome.tabs.create({ url: ORIGINS[0].origin + '/customers/x' }).then(() => 1)`)
  await sleep(2500)
  return () => { server.closeAllConnections(); server.close() }
}

test('Chromium 1.9.7: mở khách ở tab CRM mà trang Zalo đổi địa chỉ khi còn khung tải dở thì vẫn nhận lại tab Zalo', { timeout: 60000 }, async () => {
  const w = await createWorld()
  let done = () => {}
  try {
    await w.launch(); await w.pair()
    await w.waitFor(async () => (await zaloGate(w)) === 'connected', 'chưa kết nối lúc đầu')
    done = await hangZaloFrame(w)
    await w.run(w.sw, '__status.length = 0; 1')
    const before = await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => JSON.stringify(x.tabDocs))`)
    await w.run(w.zaloTab, `history.pushState({}, '', '?khach=1'); 1`)
    await w.waitFor(async () => (await w.run(w.sw, '__status.length')) > 0, 'Chrome chưa báo đổi địa chỉ')
    await w.waitFor(async () => (await zaloGate(w)) === 'connected', async () => `kẹt ở ${await zaloGate(w)}`, 8000)
    assert.ok(!(await w.run(w.sw, '__status.join()')).includes('complete'), 'thế giới giả phải giữ tab ở trạng thái đang tải')
    assert.notEqual(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => JSON.stringify(x.tabDocs))`), before, 'tài liệu phải được cấp mã mới')
    // Mã mới không được mang giờ hiện tại: điều hướng thật bắt đầu trước lúc cấp mã vẫn phải thay được trang này.
    const origins = JSON.parse(await w.run(w.sw, `chrome.storage.session.get('tabDocs').then(x => JSON.stringify(Object.values(x.tabDocs).filter(d => d.docId).map(d => d.docOrigin)))`)) // tab không phải Zalo chỉ có dòng trống
    const loadedAt = await w.run(w.zaloTab, 'performance.timeOrigin')
    assert.ok(origins.length === 1 && origins[0] > loadedAt && origins[0] < loadedAt + 100, `mốc lệch ${origins[0] - loadedAt} ms`)
  } finally { done(); await w.close() }
})

test('Chromium 1.9.7: phần nền ngủ khi tab Zalo đang chờ nhận lại thì thức dậy vẫn nhận lại', { timeout: 60000 }, async () => {
  const w = await createWorld()
  let done = () => {}
  try {
    await w.launch(); await w.pair()
    await w.waitFor(async () => (await zaloGate(w)) === 'connected', 'chưa kết nối lúc đầu')
    done = await hangZaloFrame(w)
    await w.run(w.zaloTab, `history.pushState({}, '', '?khach=1'); 1`)
    // Đúng trạng thái đã ghi khi phần nền ngủ trước lúc nhận lại trang.
    await w.run(w.sw, `(async () => {
      const [tab] = await chrome.tabs.query({ url: ZALO_URLS })
      const x = await chrome.storage.session.get(['tabDocs', 'hiddenTabs', 'hiddenDocs'])
      x.tabDocs[tab.id] = { ...x.tabDocs[tab.id], docId: '' }; x.hiddenTabs[tab.id] = ''; delete x.hiddenDocs[tab.id]
      await chrome.storage.session.set(x)
    })().then(() => 1)`)
    await w.restartWorker()
    await w.waitFor(async () => (await zaloGate(w)) === 'connected', async () => `kẹt ở ${await zaloGate(w)}`, 8000)
  } finally { done(); await w.close() }
})

test('Chromium 1.9.7: bảng bên chỉ theo tab của cửa sổ mình; mở CRM rồi quay lại vẫn đọc đúng tab Zalo', { timeout: 60000 }, async () => {
  const w = await createWorld()
  try {
    await w.launch(); await w.pair()
    await setupDone(w, w.zalo.uid)
    const id = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)')
    const page = await w.target(`chrome-extension://${w.extId}/panel.html`)
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="customer"]')`), 'bảng chưa hiện màn ô')
    await w.run(page, `globalThis.__views = []; { const send = chrome.runtime.sendMessage.bind(chrome.runtime); chrome.runtime.sendMessage = (m, ...rest) => { if (m?.type === 'panel-view') __views.push(m.tabId); return send(m, ...rest) } } 1`)
    const last = () => w.run(page, '__views.at(-1) ?? null')
    const activate = tab => w.run(w.sw, `chrome.tabs.update(${tab}, { active: true }).then(() => 1)`)
    await activate(id)
    await w.waitFor(async () => (await last()) === id, async () => `bảng chưa theo tab Zalo: ${await last()}`)
    // Cùng cửa sổ: mở CRM thì bảng rời đi, quay lại thì về đúng tab Zalo.
    const crm = await w.run(w.sw, `chrome.tabs.create({ url: ORIGINS[0].origin + '/customers/x' }).then(t => t.id)`)
    await w.waitFor(async () => (await last()) === crm, 'bảng chưa theo tab CRM cùng cửa sổ')
    await activate(id)
    await w.waitFor(async () => (await last()) === id, 'quay lại mà bảng không về tab Zalo')
    // Cửa sổ khác: tab mở ở đó không được kéo bảng đi.
    await w.run(page, '__views.length = 0; 1')
    const other = await w.run(w.sw, `chrome.windows.create({ url: ORIGINS[0].origin + '/customers/y' }).then(x => x.tabs[0].id)`)
    await sleep(1500)
    await w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent === 'Làm mới').click(); 1`)
    await w.waitFor(async () => (await last()) !== null, 'bấm Làm mới mà bảng không đọc lại')
    assert.deepEqual(await w.run(page, `[...new Set(__views)]`), [id], `bảng theo sang tab ${other} của cửa sổ khác`)
  } finally { await w.close() }
})

// ── 1.9.9: đóng rồi mở lại tab Zalo, bấm chat lúc trang còn tải, tên chat đọc từ danh sách trên màn hình ──
const chatRows = (w, session, rows) => w.run(session, `(() => {
  document.querySelector('#panel-test-list')?.remove()
  const list = document.createElement('div'); list.id = 'panel-test-list'; list.style.cssText = 'position:fixed;left:0;top:0;width:300px;z-index:9'
  for (const [id, name, photo] of ${JSON.stringify(rows)}) {
    const row = document.createElement('div'); row.className = 'msg-item'; row.setAttribute('anim-data-id', id); row.style.cssText = 'width:300px;height:40px;background:#eee'
    if (photo) { const image = document.createElement('img'); image.src = photo; row.append(image) }
    const title = document.createElement('div'); title.className = 'conv-item-title__name'; const text = document.createElement('div'); text.className = 'truncate'; text.textContent = name
    title.append(text); row.append(title); list.append(row)
  }
  document.body.append(list); return 1
})()`)
const clickRow = async (w, session, id) => {
  const point = await w.run(session, `(() => { const r = document.querySelector('#panel-test-list [anim-data-id="${id}"]').getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
  await w.call('Input.dispatchMouseEvent', { type: 'mousePressed', ...point, button: 'left', clickCount: 1 }, session)
  await w.call('Input.dispatchMouseEvent', { type: 'mouseReleased', ...point, button: 'left', clickCount: 1 }, session)
}
const FOUR = ['100001', '100002', '100003', '100004']
/** Đã ghép và đồng bộ xong từ lâu (quá hạn phát lại sau ghép), rồi người dùng đóng mọi tab Zalo và mở lại một tab. */
const reopened = async (w, whileClosed = () => {}) => {
  w.zalo.hiddenIds = ['100004']
  await w.launch(); await loggedIn(w)
  await seedList(w, w.zalo.uid, FOUR.map(x => conv(x)))
  await w.pair(); await setupDone(w, w.zalo.uid); await panelTestAuth(w)
  await w.waitFor(async () => (await w.store('serverChats'))?.includes('direct:100001'), 'chưa đồng bộ chat', 20000)
  w.crm.panelChats.set('100001', { kind: 'customer', canWrite: true, customer: { id: '11111111-1111-4111-8111-111111111111', displayName: 'Khách thử', tags: [] } })
  await w.run(w.sw, `chrome.storage.local.set({ pairedAt: Date.now() - 600000 }).then(() => 1)`)
  await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(t => chrome.tabs.remove(t.map(x => x.id))).then(() => 1)`)
  whileClosed()
  const session = await w.attach(await w.openZaloTab())
  await w.waitFor(async () => (await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(t => t.length)`)) === 1, 'tab mới chưa mở')
  const id = await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)`)
  const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
  await w.waitFor(async () => await w.run(session, 'document.readyState === "complete"'), 'trang Zalo chưa tải xong')
  return { session, id, page }
}
const tileText = (w, page) => w.run(page, `document.querySelector('[data-tile="customer"]')?.textContent || ''`)

test('Chromium 1.9.9: đóng rồi mở lại tab Zalo sau khi ghép đã lâu, bấm chat vẫn hiện khách; phần nền vừa thức dậy không khoá chat', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session, id, page } = await reopened(w)
    await chatRows(w, session, FOUR.map(x => [x, '']))
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id}, ${JSON.stringify(w.zalo.uid)})`), 'tab mới chưa báo danh sách ẩn', 20000)
    await w.waitFor(async () => (await tileText(w, page)).includes('Bấm một chat trong Zalo'), async () => `ô khách phải chỉ cách mở: ${await tileText(w, page)}`)
    await clickRow(w, session, '100001')
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'mở lại tab rồi mà bấm chat không hiện khách')
    // Phần nền vừa thức dậy chưa kịp nhận lại danh sách ẩn: chưa hiện gì, nhưng không được đánh dấu chat là bị chặn.
    const seen = await w.run(w.sw, `(async () => {
      const uid = ${JSON.stringify(w.zalo.uid)}, kept = hiddenLatest.get(uid)
      hiddenLatest.delete(uid)
      const waiting = await panelView(${id})
      hiddenLatest.set(uid, kept)
      const after = await panelView(${id})
      return { waiting: { show: waiting.show, waiting: waiting.waiting, name: waiting.zaloName, data: waiting.data }, after: after.show }
    })()`)
    assert.deepEqual(seen, { waiting: { show: 'blocked', waiting: true }, after: 'customer' })
    // Chat ẩn vẫn bị chặn.
    await clickRow(w, session, '100004')
    await w.waitFor(async () => await w.run(w.sw, `panelView(${id}).then(v => v.show === 'blocked' && !v.waiting)`), 'chat ẩn phải bị chặn')
  } finally { await w.close() }
})

test('Chromium 1.9.9: bấm chat lúc trang chưa biết danh sách ẩn thì tự mở khi đã biết; tên trên màn hình lên CRM, tên chat ẩn thì không', { timeout: 180000 }, async () => {
  const w = await createWorld()
  let release
  try {
    const { session, page } = await reopened(w, () => { w.zalo.holdHidden = new Promise(resolve => { release = resolve }) })
    const names = { 100001: 'Chị Lan', 100002: 'Anh  Bình', 100003: '100003', 100004: 'TEN-CHAT-AN' }
    await chatRows(w, session, FOUR.map(x => [x, names[x]]))
    await w.waitFor(async () => (await tileText(w, page)).includes('Đang chờ tab Zalo'), async () => `ô khách phải báo đang chờ: ${await tileText(w, page)}`)
    await sleep(1000)
    await clickRow(w, session, '100001')
    await sleep(1000)
    assert.ok(!(await w.run(page, 'document.body.textContent')).includes('Khách thử'), 'chưa biết danh sách ẩn thì chưa được hiện khách')
    assert.ok(!JSON.stringify(putBodies(w.crm)).includes('Chị Lan'), 'chưa biết danh sách ẩn thì chưa được gửi tên')
    release()
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes('Khách thử'), 'không tự mở chat đã bấm')
    await w.waitFor(() => JSON.stringify(putBodies(w.crm).at(-1)?.body || '').includes('Chị Lan'), 'tên trên màn hình chưa lên CRM', 20000)
    const sent = Object.fromEntries(putBodies(w.crm).at(-1).body.chats.map(chat => [chat.threadId, chat.name]))
    assert.deepEqual(sent, { 100001: 'Chị Lan', 100002: 'Anh Bình', 100003: '100003' })
    assert.ok(!JSON.stringify(w.crm.log).includes('TEN-CHAT-AN'), 'tên chat ẩn không được lên CRM')
    assert.ok(!(await w.run(w.sw, `Promise.all([chrome.storage.local.get(null), chrome.storage.session.get(null)]).then(JSON.stringify)`)).includes('TEN-CHAT-AN'), 'tên chat ẩn không được lưu')
  } finally { release?.(); await w.close() }
})

test('Chromium 1.11.0: ảnh trong danh sách chat lên CRM một lần; ảnh chat ẩn và đường dẫn ảnh lạ không rời trang', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session } = await reopened(w)
    const photo = (n, size = '120') => `https://s${size}-ava-talk.zadn.vn/0/a/${size}/${n}.jpg`
    await chatRows(w, session, [['100001', 'Chị Lan', photo('lan')], ['100002', 'Anh Bình', 'https://anh-la.example.com/DUONG-DAN-LA.jpg'], ['100003', '100003', photo('ba')], ['100004', 'TEN-CHAT-AN', photo('ANH-CHAT-AN')]])
    await w.waitFor(() => JSON.stringify(putBodies(w.crm).at(-1)?.body || '').includes('/ba.jpg'), 'ảnh chưa lên CRM', 30000)
    assert.deepEqual(Object.fromEntries(putBodies(w.crm).at(-1).body.chats.map(chat => [chat.threadId, chat.avatarUrl])), { 100001: photo('lan'), 100002: undefined, 100003: photo('ba') })
    const report = await w.report()
    assert.equal(report.soDem['anh-man-hinh'], 2); assert.equal(report.soDem['anh-bo_anh-la.example.com'], 1)
    assert.doesNotMatch(JSON.stringify(report), /zadn\.vn|\.jpg/)
    // Cùng ảnh ở cỡ khác thì không gửi lại; ảnh mới thì gửi.
    const count = putBodies(w.crm).length
    await chatRows(w, session, [['100001', 'Chị Lan', photo('lan', '240')]]); await sleep(7000)
    assert.equal(putBodies(w.crm).length, count, 'đổi cỡ ảnh mà gửi lại')
    await chatRows(w, session, [['100001', 'Chị Lan', photo('lan-moi')]])
    await w.waitFor(() => JSON.stringify(putBodies(w.crm).at(-1).body).includes('/lan-moi.jpg'), 'ảnh mới chưa lên CRM', 20000)
    assert.equal(putBodies(w.crm).at(-1).body.chats.find(chat => chat.threadId === '100003').avatarUrl, photo('ba'), 'dòng khuất màn hình phải giữ ảnh cũ')
    // Mở hai tab Zalo thì chưa nhận ảnh mới, để không giữ tin lại; đóng bớt thì nhận.
    const second = await w.openZaloTab()
    await w.waitFor(async () => (await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(t => t.length)`)) === 2, 'chưa mở tab thứ hai')
    const before = putBodies(w.crm).length
    await chatRows(w, session, [['100001', 'Chị Lan', photo('hai-tab')]]); await sleep(7000)
    assert.equal(putBodies(w.crm).slice(before).some(row => JSON.stringify(row.body).includes('hai-tab')), false)
    assert.equal(await w.store('selectionPending'), false, 'ảnh không được làm danh sách chat phải chờ')
    await w.call('Target.closeTarget', { targetId: second })
    await w.waitFor(() => JSON.stringify(putBodies(w.crm).at(-1).body).includes('/hai-tab.jpg'), 'đóng bớt tab mà ảnh không lên', 90000)
    const kept = JSON.stringify(w.crm.log) + await w.run(w.sw, `Promise.all([chrome.storage.local.get(null), chrome.storage.session.get(null)]).then(JSON.stringify)`)
    assert.doesNotMatch(kept, /ANH-CHAT-AN|DUONG-DAN-LA/)
  } finally { await w.close() }
})

test('Chromium 1.9.9: cú bấm đánh thức phần nền, hoặc tới trước danh sách ẩn, vẫn mở đúng chat; mã chat đang chờ không ghi vào storage', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session, id, page } = await reopened(w)
    const uid = JSON.stringify(w.zalo.uid)
    w.crm.panelChats.set('100002', { kind: 'customer', canWrite: true, customer: { id: '22222222-2222-4222-8222-222222222222', displayName: 'Khách hai', tags: [] } })
    await chatRows(w, session, FOUR.map(x => [x, '']))
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id}, ${uid})`), 'tab mới chưa báo danh sách ẩn', 20000)
    await w.waitFor(async () => (await tileText(w, page)).includes('Bấm một chat trong Zalo'), 'bảng chưa sẵn sàng')
    await clickRow(w, session, '100001')
    await panelScreen(w, page, 'customer')
    const shows = text => w.waitFor(async () => (await w.run(page, 'document.body?.textContent || ""')).includes(text), async () => `chưa hiện ${text}: ${await w.run(page, 'document.body?.textContent || ""')}`)
    await shows('Khách thử')

    // Phần nền ngủ thật; cú bấm là sự kiện đầu tiên đánh thức nó.
    await w.call('ServiceWorker.enable', {}, w.popup); await w.call('ServiceWorker.stopAllWorkers', {}, w.popup); await sleep(500)
    await clickRow(w, session, '100002')
    await shows('Khách hai')
    await w.attachWorker()

    // Chắc chắn bấm trước danh sách ẩn: đang chờ thì chỉ nằm trong bộ nhớ.
    const open = () => w.run(w.sw, `chrome.storage.session.get('openChats').then(x => (x.openChats || {})[${id}] || null)`)
    const forget = () => w.run(w.sw, `hiddenLatest.delete(${uid}); 1`)
    const announceAgain = () => w.run(w.sw, `chrome.tabs.sendMessage(${id}, { type: 'replay' }).then(() => 1)`)
    await forget(); await clickRow(w, session, '100001')
    await w.waitFor(async () => await w.run(w.sw, `pendingOpen.has(${id})`), 'cú bấm phải được giữ')
    assert.equal(await open(), null)
    await shows('Đang chờ tab Zalo')
    await announceAgain(); await shows('Khách thử')

    // Bấm chỗ khác, hoặc chờ quá 60 giây, thì bỏ cú bấm đang giữ.
    for (const drop of [() => w.run(session, `document.querySelector('#panel-test-list').insertAdjacentHTML('beforeend', '<div anim-data-id="0" style="height:40px"></div>'); 1`).then(() => clickRow(w, session, '0')),
      () => w.run(w.sw, `pendingOpen.get(${id}).at -= 61000; 1`)]) {
      await forget(); await clickRow(w, session, '100002')
      await w.waitFor(async () => await w.run(w.sw, `pendingOpen.has(${id})`), 'cú bấm phải được giữ')
      await drop(); await sleep(300); await announceAgain()
      await w.waitFor(async () => await w.run(w.sw, `panelView(${id}).then(v => v.show === 'no-chat')`), 'cú bấm cũ phải bị bỏ')
      assert.equal(await open(), null)
    }
  } finally { await w.close() }
})

test('Chromium 1.9.9: bảng nhận trả lời "đang chờ" thì được báo lại ngay khi danh sách ẩn áp dụng xong', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session, id, page } = await reopened(w)
    const uid = JSON.stringify(w.zalo.uid)
    await chatRows(w, session, FOUR.map(x => [x, '']))
    await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id}, ${uid})`), 'tab mới chưa báo danh sách ẩn', 20000)
    await w.waitFor(async () => (await tileText(w, page)).includes('Bấm một chat trong Zalo'), 'bảng chưa sẵn sàng')
    // Danh sách ẩn đã tới nhưng phần áp dụng còn đợi khoá; đúng lúc đó bảng hỏi và nhận "đang chờ".
    await w.run(w.sw, `setHiddenTab(${id}, '').then(() => { globalThis.__hold = new Promise(r => { globalThis.__free = r }); locked(() => __hold); return 1 })`)
    // Chỉ phát gói danh sách ẩn: lệnh replay phát thêm gói tài khoản, và cầu nối sẽ giữ gói ẩn sau gói đó.
    await w.run(session, `document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'hidden', ownerUid: ${uid}, ids: ['100004'] }) })); 1`)
    await sleep(500)
    const before = await w.run(w.sw, `panelView(${id}).then(v => ({ waiting: v.waiting, seq: tabSeq.get(${id}) }))`)
    assert.equal(before.waiting, true)
    await sleep(500)
    assert.equal(await w.run(w.sw, `tabSeq.get(${id})`), before.seq, 'chưa áp dụng xong thì chưa có gì để báo')
    await w.run(w.sw, '__free(); 1')
    await w.waitFor(async () => await w.run(w.sw, `tabSeq.get(${id})`) > before.seq, 'hết chờ mà không báo cho bảng', 10000)
    await w.waitFor(async () => (await tileText(w, page)).includes('Bấm một chat trong Zalo'), async () => `bảng đứng ở: ${await tileText(w, page)}`, 10000)
  } finally { await w.close() }
})

test('Chromium 1.9.10: Zalo báo 10002 hay -69 cho một nhóm thì chỉ chốt nhóm đó, nhóm sau vẫn lấy được tin cũ, không dừng cả tài khoản', { timeout: 180000 }, async () => {
  const w = await setupGroups({ ids: ['1001', '1002', '1004'] })
  try {
    const { zalo, crm } = w
    zalo.cloudRefuse = { 1001: 10002, 1002: -69 }
    await w.setStore({ setup: { 'my-work-uid': { status: 'done', groups: ['1001', '1002', '1004'], startedAt: Date.now(), syncedAt: Date.now() } } })
    await w.startHistory()
    await w.waitFor(() => crm.results.length === 3 || haltOf(w).haltReason, 'chưa hỏi đủ ba nhóm', 120000)
    assert.equal(haltOf(w).haltReason ?? null, null)
    assert.deepEqual(crm.results.map(r => r.outcome), ['done', 'done', 'done'])
    await w.waitFor(() => crm.accepted.filter(m => /^\d{17}$/.test(m.messageId)).length === 30, 'tin cũ của nhóm thứ ba chưa lên CRM')
    await quietFor(w)
    assert.deepEqual(zalo.cloud().map(r => r.params.groupId), ['1001', '1002', '1004'], 'mỗi nhóm đúng một lần, không hỏi lại')
    const report = await w.report()
    assert.equal(report.lichSu.lyDo.startsWith('loi-zalo'), false)
    assert.deepEqual([report.lichSu.soNhomCan, report.lichSu.soNhomXong], [3, 3])
    assert.deepEqual(Object.fromEntries((await w.idb('historyGroups')).map(g => [g.groupId, g.doneReason])), { 1001: 'zalo-10002', 1002: 'zalo--69', 1004: 'het-tin' })
    assert.equal(report.soDem['tin-cu-het_10002'], 1); assert.equal(report.soDem['tin-cu-het_-69'], 1)
  } finally { await w.close() }
})

// ── 1.10.0: xem thành viên nhóm và mời kết bạn ───────────────────────────────────
const memberId = i => String(880000001 + i)
const memberInfo = (count, extra = {}) => ({ totalMember: count + 1, creatorId: '1', adminIds: [], setting: { lockViewMember: 0 }, memVerList: [`${FRIEND_UID}_0`, ...Array.from({ length: count }, (_, i) => `${memberId(i)}_0`)], currentMems: [], hasMoreMember: 0, ...extra })
const memberWorld = async (infos, prepare = () => {}, people = {}) => {
  const w = await friendWorld(people, world => { Object.assign(world.zalo.groupInfo, infos); for (const id of Object.keys(infos)) world.zalo.names[id] = `Lớp ${id}`; prepare(world) })
  await w.touchGroups(Object.keys(infos))
  await w.waitFor(async () => (await w.state()).chats.filter(chat => chat.isGroup).length >= Object.keys(infos).length, 'chưa thấy nhóm')
  return w
}
const openMembers = async (w, group) => {
  const page = await w.target(`chrome-extension://${w.extId}/panel.html`)
  await panelScreen(w, page, 'members')
  await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-part="groups"] [data-id="${group}"]')`), 'chưa hiện nhóm để chọn')
  await w.run(page, `document.querySelector('[data-part="groups"] [data-id="${group}"]').click(); 1`)
  return page
}
const memberText = (w, page) => w.run(page, 'document.getElementById("panel").innerText')
const memberBoxes = (w, page) => w.run(page, `[...document.querySelectorAll('[data-part="people"] .person')].map(row => ({ id: row.querySelector('input').dataset.id, name: row.querySelector('.nm').textContent, state: row.querySelector('.st').textContent, off: row.querySelector('input').disabled, on: row.querySelector('input').checked }))`)
const memberCalls = w => w.crm.grants.filter(row => row.kind === 'group-members').length
const profileCalls = w => w.zalo.requests.filter(row => row.kind === 'profiles')
const everythingKept = async w => JSON.stringify([await w.run(w.sw, '(async () => [await chrome.storage.local.get(null), await chrome.storage.session.get(null)])()'), await w.sendMessage({ type: 'technical-report' })])
const tickMember = (w, page, id) => w.run(page, `document.querySelector('[data-part="people"] input[data-id="${id}"]').click(); 1`)

test('Chromium 1.10.0: 120 người là một lời gọi danh sách và ba lời gọi tên; chỉ người được tick mới vào CRM và được mời', { timeout: 300000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(120) }, world => { world.crm.memberStates[memberId(3)] = 'friend' })
  try {
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 120, 'chưa hiện danh sách', 60000)
    await w.waitFor(async () => (await memberText(w, page)).includes('120 thành viên, không tính bạn'), 'chưa lấy xong tên', 120000)
    assert.equal(memberCalls(w), 4)
    assert.deepEqual(profileCalls(w).map(row => row.ids.length), [50, 50, 20])
    const times = w.zalo.requests.filter(row => ['names', 'profiles', 'cloud'].includes(row.kind))
    for (const gap of gaps(times)) assert.ok(gap >= 15000, `hai lời gọi chỉ cách ${gap} ms`)
    const rows = await memberBoxes(w, page)
    assert.equal(rows[0].name, `Người ${memberId(0)}`)
    // Ảnh thành viên chỉ hiện trong bảng. Trình duyệt thử không ra mạng nên ảnh trong tầm nhìn tải hỏng và hiện chữ cái đầu; ảnh ở xa chưa tải.
    const far = await w.run(page, `(() => { const i = document.querySelector('[data-part="people"] input[data-id="${memberId(119)}"]').closest('.person').querySelector('.face img'); return i && [i.getAttribute('src'), i.loading, i.referrerPolicy, i.alt] })()`)
    assert.deepEqual(far, [`https://s120-ava-talk.zadn.vn/ANH-KHONG-GUI-${memberId(119)}.jpg`, 'lazy', 'no-referrer', ''])
    await w.waitFor(async () => await w.run(page, `document.querySelector('[data-part="people"] .person .face').textContent`) === 'N', 'ảnh hỏng mà không hiện chữ cái đầu')
    const blocked = host => w.run(page, `new Promise(done => { const i = new Image(); let bad = false; const mark = () => { bad = true }; document.addEventListener('securitypolicyviolation', mark); i.onerror = () => setTimeout(() => { document.removeEventListener('securitypolicyviolation', mark); done(bad) }, 200); i.src = 'https://${host}/x.jpg' })`)
    assert.deepEqual([await blocked('s75-ava-talk.zadn.vn'), await blocked('anh.example.com')], [false, true], 'chính sách ảnh của bảng')
    assert.deepEqual(rows.filter(row => row.off).map(row => [row.id, row.state]), [[memberId(3), 'Đã là bạn']])
    const kept = await everythingKept(w)
    assert.doesNotMatch(kept, /8800000|8800001|ANH-KHONG-GUI/); assert.match(kept, /"soNguoi":120/)
    assert.equal(await w.run(page, `[...document.querySelectorAll('button')].some(b => /tất cả|cả nhóm/i.test(b.textContent))`), false)

    assert.equal((await sendButton(w, page)).off, true)
    await tickMember(w, page, memberId(1)); await tickMember(w, page, memberId(100)); await tickMember(w, page, memberId(3))
    await typeGreeting(w, page, FRIEND_TEXT)
    assert.equal((await sendButton(w, page)).off, true, 'chưa xác nhận mà gửi được')
    await tickConsent(w, page)
    assert.deepEqual(await sendButton(w, page), { text: 'Gửi lời mời cho 2 người', off: false })
    await w.run(page, `document.querySelector('[data-action="send"]').click(); 1`)
    await w.waitFor(async () => w.crm.batch, 'CRM chưa nhận lượt')
    const [sent] = w.crm.friendPanel.filter(row => row.action === 'member-batches')
    assert.deepEqual(sent.body.members, [1, 100].map(i => ({ userId: memberId(i), name: `Người ${memberId(i)}` })))
    assert.equal(sent.body.groupThreadId, '1001'); assert.equal(sent.body.consent, true)
    assert.doesNotMatch(JSON.stringify(w.crm.log) + JSON.stringify(w.crm.friendPanel), /ANH-KHONG-GUI/, 'ảnh thành viên không được lên CRM')
    await w.waitFor(async () => w.crm.batch.status === 'done', 'chưa mời xong', 90000)
    const invites = w.zalo.friend('request')
    assert.deepEqual(invites.map(row => [row.peer, row.message, row.reqsrc, row.srcParams]), [1, 100].map(i => [memberId(i), FRIEND_TEXT, 21, '{"groupid":"1001"}']))
    assert.equal(w.zalo.friend('lookup').length, 0)
    await w.waitFor(async () => { const now = await memberBoxes(w, page); return [1, 100].every(i => now[i].off && !now[i].on && now[i].state === 'Đã mời') }, 'người đã mời vẫn tick được', 30000)
  } finally { await w.close() }
})

test('Chromium 1.10.0: nhóm khoá xem chỉ hiện một câu, không mã nào ra khỏi trang; nhóm trống và nhóm không còn có câu riêng', { timeout: 240000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(5, { setting: { lockViewMember: 1 } }), 1002: memberInfo(0) })
  try {
    await w.run(w.sw, `globalThis.__seen110 = []; chrome.runtime.onMessage.addListener(m => { __seen110.push(JSON.stringify(m)) }); 1`)
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberText(w, page)).includes('Nhóm này khoá xem thành viên'), 'chưa báo nhóm khoá', 60000)
    assert.equal((await memberBoxes(w, page)).length, 0)
    assert.equal(await w.run(page, `document.querySelector('[data-part="compose"]').hidden`), true)
    assert.doesNotMatch(await everythingKept(w) + await w.run(w.sw, 'JSON.stringify(__seen110)') + JSON.stringify(w.crm.log), /8800000/)
    assert.equal(profileCalls(w).length, 0)
    await w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent === 'Chọn nhóm khác').click(); document.querySelector('[data-id="1002"]').click(); 1`)
    await w.waitFor(async () => (await memberText(w, page)).includes('Không có thành viên nào để hiện'), 'chưa báo nhóm trống', 60000)
  } finally { await w.close() }
})

test('Chromium 1.10.0: rời màn giữa chừng thì không hỏi Zalo thêm; ngắt kết nối thì danh sách biến mất', { timeout: 240000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(60) })
  try {
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 60, 'chưa hiện danh sách', 60000)
    assert.ok((await memberBoxes(w, page)).every(row => row.off), 'chưa có tên mà tick được')
    const before = profileCalls(w).length
    await panelHome(w, page)
    await sleep(20000)
    assert.equal(profileCalls(w).length, before, 'đã rời màn mà vẫn hỏi tên')
    assert.match(JSON.stringify(await w.sendMessage({ type: 'technical-report' })), /"xemThanhVien":null/)
    const answer = await friends(w, { type: 'members-create', groupId: '1001', memberIds: [memberId(0)], clientRequestId: crypto.randomUUID(), template: 'x', consent: true, staffId: w.crm.staffId, login: (await w.state()).friends.login }, page)
    assert.equal(answer.error, 'stale')
    await panelScreen(w, page, 'members'); await w.run(page, `document.querySelector('[data-id="1001"]').click(); 1`)
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 60, 'không mở lại được', 60000)
    await w.sendMessage({ type: 'disconnect' })
    await w.waitFor(async () => !(await w.run(page, 'document.body.innerHTML')).includes(memberId(0)), 'ngắt rồi vẫn còn danh sách')
  } finally { await w.close() }
})

test('Chromium 1.10.0: đang gửi lời mời thì tải thành viên nhường, xong lượt mới tải; CRM cũ và chế độ thử có câu riêng', { timeout: 300000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(2) }, () => {}, friendPeople(3))
  try {
    await startFriends(w, 3)
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberText(w, page)).includes('Đang gửi lời mời kết bạn, sẽ tải tiếp khi rảnh'), 'chưa nói đang nhường', 30000)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'lượt gửi bị chặn', 120000)
    assert.equal(memberCalls(w), 0)
    w.crm.noMembers = true
    await w.waitFor(async () => (await memberText(w, page)).includes('CRM chưa cập nhật bản có phần này'), 'chưa báo CRM cũ', 90000)
    assert.ok((await memberBoxes(w, page)).every(row => row.off), 'chưa biết trạng thái mà tick được')
    w.crm.noMembers = false
    await w.waitFor(async () => (await memberBoxes(w, page)).every(row => !row.off), 'chưa mở ô tick khi CRM trả lời lại', 60000)
    w.crm.friendMode = 'TestPhones'
    await panelHome(w, page); await panelScreen(w, page, 'members'); await w.run(page, `document.querySelector('[data-id="1001"]').click(); 1`)
    await w.waitFor(async () => (await memberText(w, page)).includes('chế độ thử'), 'chưa nói chế độ thử', 60000)
    await w.waitFor(async () => { const rows = await memberBoxes(w, page); return rows.length === 2 && rows.every(row => !row.off) }, 'chưa tick được lại', 60000)
    await tickMember(w, page, memberId(0)); await typeGreeting(w, page, FRIEND_TEXT)
    await tickConsent(w, page)
    assert.equal((await sendButton(w, page)).off, true)
  } finally { await w.close() }
})

test('Chromium 1.10.0: người bị ẩn sau khi tải thì biến mất và không gửi được; tên chứa thẻ HTML hiện nguyên văn; nhân viên khác vào thì bỏ lựa chọn', { timeout: 240000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(3, { currentMems: [{ id: memberId(0), dName: '<img src=x onerror=alert(1)>' }, { id: memberId(1), dName: 'Bình' }, { id: memberId(2), dName: 'Chi' }] }) })
  try {
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => { const rows = await memberBoxes(w, page); return rows.length === 3 && rows.every(row => !row.off) }, 'chưa tick được', 60000)
    assert.equal(profileCalls(w).length, 0)
    assert.equal((await memberBoxes(w, page))[0].name, '<img src=x onerror=alert(1)>')
    assert.equal(await w.run(page, `document.querySelectorAll('[data-part="people"] img').length`), 0)
    // Bàn phím: hàng giữ nguyên khi trạng thái mới tới, con trỏ không mất.
    await w.run(page, `document.querySelector('input[data-id="${memberId(1)}"]').focus(); 1`)
    await w.touchGroups(['1001']); await sleep(1500)
    assert.equal(await w.run(page, 'document.activeElement.dataset.id'), memberId(1))
    await tickMember(w, page, memberId(1)); await tickMember(w, page, memberId(2)); await typeGreeting(w, page, FRIEND_TEXT)
    await w.run(w.zaloTab, `window.pushHidden(['${memberId(2)}']); 1`)
    await w.waitFor(async () => !(await memberBoxes(w, page)).some(row => row.id === memberId(2)), 'người ẩn vẫn hiện', 60000)
    assert.match((await sendButton(w, page)).text, /cho 1 người/)
    const login = (await w.state()).friends.login
    const refused = await friends(w, { type: 'members-create', groupId: '1001', memberIds: [memberId(2)], clientRequestId: crypto.randomUUID(), template: 'x', consent: true, staffId: w.crm.staffId, login }, page)
    assert.equal(refused.error, 'stale')
    w.crm.staffId = crypto.randomUUID(); await panelTestAuth(w)
    await w.waitFor(async () => (await sendButton(w, page)).text.includes('cho 0 người'), 'nhân viên khác vẫn thấy lựa chọn cũ', 30000)
    assert.equal(await w.run(page, `document.querySelector('[data-part="compose"] textarea').value`), '')
    assert.equal(w.crm.friendPanel.filter(row => row.action === 'member-batches').length, 0)
  } finally { await w.close() }
})

test('Chromium 1.10.0: lượt kết bạn phải chờ lâu mới thử lại thì không giữ màn thành viên', { timeout: 180000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(2) }, () => {}, friendPeople(3))
  try {
    await startFriends(w, 3)
    await w.waitFor(async () => w.zalo.friend().length >= 1, 'lượt chưa chạy', 30000)
    await w.run(w.sw, 'chrome.storage.local.set({ friendRetryAt: Date.now() + 60000 }).then(() => 1)')
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 2, 'màn thành viên bị giữ', 50000)
    assert.equal(w.crm.batch.status, 'running')
    const at = w.crm.grants.find(row => row.kind === 'group-members').grantedAt
    for (const row of w.zalo.friend()) assert.ok(Math.abs(row.at - at) >= 14900, `lời gọi thành viên chỉ cách lời gọi kết bạn ${Math.abs(row.at - at)} ms`)
    const sent = w.zalo.friend().length
    await w.waitFor(async () => w.zalo.friend().length > sent, 'lượt kết bạn không chạy lại', 80000)
    const last = w.crm.grants.filter(row => row.kind === 'group-members').at(-1).grantedAt
    assert.ok(w.zalo.friend()[sent].at - last >= 14900, 'kết bạn chạy lại quá sát lời gọi thành viên')
  } finally { await w.close() }
})

test('Chromium 1.10.0: đang lấy tin cũ và có lượt kết bạn chờ thì màn thành viên vẫn được phục vụ trước', { timeout: 240000 }, async () => {
  const ids = ['1001', '1002', '1004', '1005']
  const w = await memberWorld(Object.fromEntries(ids.map(id => [id, memberInfo(2)])), world => { for (const id of ids) world.zalo.groups[id] = makeGroupHistory(id, 20) }, friendPeople(3))
  try {
    await w.waitFor(async () => w.crm.channel(FRIEND_UID).chats.length === ids.length, 'nhóm chưa được CRM xác nhận')
    await w.run(w.sw, `locked(async () => { const { setup } = await chrome.storage.local.get('setup'); setup['${FRIEND_UID}'].groups = ${JSON.stringify(ids)}; await chrome.storage.local.set({ setup, history: { uid: '${FRIEND_UID}', status: 'running', reason: '', eligibleAt: 0 } }) })`)
    await startFriends(w, 3)
    const cloud = () => w.zalo.requests.filter(row => row.kind === 'cloud')
    await w.waitFor(async () => cloud().length >= 1, 'tin cũ chưa chạy', 60000)
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 2, 'màn thành viên phải chờ tin cũ', 60000)
    assert.ok(cloud().length < ids.length, 'tin cũ đã xong trước, bài thử không chứng minh được gì')
    assert.equal(w.zalo.friend().length, 0)
    await w.waitFor(async () => w.crm.batch.status === 'done', 'lượt kết bạn không chạy sau tin cũ', 150000)
    assert.equal(cloud().length >= ids.length, true)
  } finally { await w.close() }
})

test('Chromium 1.12.0: màn thành viên mở đúng nhóm đang mở trong Zalo, khoá bảng khi đợi Zalo, không tự đổi khi đã tick người', { timeout: 300000 }, async () => {
  const named = ids => ({ currentMems: ids.map(i => ({ id: memberId(i), dName: `Tên ${i}` })) })
  const w = await memberWorld({ 1001001: memberInfo(60), 1001002: memberInfo(2, named([0, 1])), 1001004: memberInfo(2, named([0, 1])) })
  try {
    await w.waitFor(async () => ['group:1001001', 'group:1001002', 'group:1001004'].every(key => w.crm.channel(FRIEND_UID).chats.some(chat => `group:${chat.threadId.replace(/^g/, '')}` === key)), 'nhóm chưa được CRM xác nhận')
    const id = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)')
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await chatRows(w, w.zaloTab, ['1001001', '1001002', '1001004'].map(x => [`g${x}`, `Lớp ${x}`]))
    const title = () => w.run(page, `document.querySelector('h2')?.textContent || ''`)
    const locked = () => w.run(page, `!!document.querySelector('dialog.wait:modal')`)
    const offered = () => w.run(page, `(() => { const b = document.querySelector('[data-action="follow"]'); return b && !b.hidden ? b.textContent : '' })()`)
    const press = text => w.run(page, `[...document.querySelectorAll('button')].find(b => b.textContent === ${JSON.stringify(text)} && !b.hidden).click(); 1`)
    const zaloShows = group => w.waitFor(async () => (await w.run(w.sw, `panelOpenGroup(${id})`)).group?.id === group, async () => `Zalo mở ${group} mà phần nền thấy ${JSON.stringify(await w.run(w.sw, `panelOpenGroup(${id})`))}`)

    await clickRow(w, w.zaloTab, 'g1001001'); await zaloShows('1001001')
    await panelScreen(w, page, 'members')
    await w.waitFor(async () => await title() === 'Lớp 1001001', async () => `chưa mở đúng nhóm: ${await memberText(w, page)}`, 10000)
    await w.waitFor(locked, 'đợi Zalo mà chưa khoá bảng', 10000)
    // Bấm chuột thật vào nút quay về: hộp che cả bảng nên không có gì xảy ra. Esc cũng không mở khoá.
    const back = await w.run(page, `(() => { const r = document.querySelector('.head').getBoundingClientRect(); return { x: r.x + 20, y: r.y + r.height / 2 } })()`)
    for (const type of ['mousePressed', 'mouseReleased']) await w.call('Input.dispatchMouseEvent', { type, ...back, button: 'left', clickCount: 1 }, page)
    for (const type of ['keyDown', 'keyUp']) await w.call('Input.dispatchKeyEvent', { type, key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 }, page)
    await sleep(300)
    assert.deepEqual([await title(), await locked()], ['Lớp 1001001', true])
    // Đang đợi mà bấm nhóm khác trong Zalo: giữ nhóm đang tải, chỉ mời chuyển.
    await clickRow(w, w.zaloTab, 'g1001002'); await zaloShows('1001002')
    await w.waitFor(async () => (await offered()) === 'Mở nhóm đang xem trong Zalo: Lớp 1001002', 'chưa có nút chuyển nhóm', 10000)
    assert.deepEqual([await title(), await locked()], ['Lớp 1001001', true])
    // Có vài tên rồi thì được dùng luôn, việc tải vẫn chạy tiếp tới hết.
    await w.waitFor(async () => await w.run(page, `[...document.querySelectorAll('dialog.wait button')].some(b => b.textContent === 'Dùng luôn phần đã có' && !b.hidden)`), 'chưa cho dùng phần đã có', 60000)
    await press('Dùng luôn phần đã có'); await sleep(300)
    assert.equal(await locked(), false)
    await w.waitFor(async () => (await memberText(w, page)).includes('60 thành viên, không tính bạn'), 'mở khoá rồi thì ngừng tải', 60000)
    assert.equal(await locked(), false)
    // Đang gõ tìm thành viên: không đổi nhóm, không mất chữ. Xoá chữ rồi thì lần bấm sau lại đổi theo.
    const type = (label, text) => w.run(page, `(() => { const i = [...document.querySelectorAll('input[type="search"]')].find(x => x.closest('label').textContent.includes(${JSON.stringify(label)})); i.value = ${JSON.stringify(text)}; i.dispatchEvent(new Event('input', { bubbles: true })); return 1 })()`)
    await type('Tìm trong nhóm', 'Người 88')
    await clickRow(w, w.zaloTab, 'g1001004'); await zaloShows('1001004')
    await w.waitFor(async () => (await offered()).endsWith('Lớp 1001004'), 'đang gõ tìm mà chưa mời chuyển nhóm', 10000)
    assert.equal(await title(), 'Lớp 1001001')
    assert.equal(await w.run(page, `document.querySelector('input[type="search"]').value`), 'Người 88')
    await type('Tìm trong nhóm', '')
    await clickRow(w, w.zaloTab, 'g1001002'); await zaloShows('1001002')
    await w.waitFor(async () => await title() === 'Lớp 1001002' && !await locked() && (await memberBoxes(w, page)).length === 2, 'xoá chữ rồi mà không đổi theo', 60000)

    // Chưa tick ai: bấm nhóm khác trong Zalo là màn đổi theo. Xong việc thì tự mở khoá.
    await clickRow(w, w.zaloTab, 'g1001004'); await zaloShows('1001004')
    await w.waitFor(async () => await title() === 'Lớp 1001004', 'không đổi theo nhóm vừa bấm', 10000)
    await w.waitFor(async () => { const rows = await memberBoxes(w, page); return rows.length === 2 && rows.every(row => !row.off) }, 'chưa tick được', 60000)
    assert.equal(await locked(), false)
    // Đã tick: không tự bỏ lựa chọn.
    await tickMember(w, page, memberId(0))
    await clickRow(w, w.zaloTab, 'g1001002'); await zaloShows('1001002')
    await w.waitFor(async () => (await offered()).endsWith('Lớp 1001002'), 'chưa mời chuyển nhóm', 10000)
    assert.equal(await title(), 'Lớp 1001004'); assert.equal((await memberBoxes(w, page))[0].on, true)
    await press('Mở nhóm đang xem trong Zalo: Lớp 1001002')
    await w.waitFor(async () => await title() === 'Lớp 1001002' && await locked(), 'bấm nút mà không chuyển nhóm', 10000)
    // Dừng: về chỗ chọn nhóm, không tự mở lại nhóm vừa dừng.
    await press('Dừng'); await sleep(1500)
    assert.deepEqual([await title(), await locked()], ['', false])
    assert.equal(await w.run(page, `!!document.querySelector('[data-part="groups"]')`), true)

    // Nhóm vừa bị ẩn thì phần nền không nói tên nó cho màn nữa.
    await w.run(w.zaloTab, `window.pushHidden(['g1001002', '1001002']); 1`)
    await w.waitFor(async () => (await w.run(w.sw, `panelOpenGroup(${id})`)).group === null, 'nhóm ẩn vẫn được báo')
    await w.waitFor(async () => (await offered()) === '', 'nhóm ẩn vẫn còn trên màn', 10000)
    // Tìm rồi chọn một nhóm: chữ ở ô tìm nhóm không chặn việc đi theo Zalo sau đó.
    await type('chọn nhóm', '1001004')
    await w.run(page, `document.querySelector('[data-part="groups"] [data-id="1001004"]').click(); 1`)
    await w.waitFor(async () => await title() === 'Lớp 1001004' && !await locked() && (await memberBoxes(w, page)).length === 2, 'chưa mở được nhóm vừa tìm', 60000)
    await clickRow(w, w.zaloTab, 'g1001001'); await zaloShows('1001001')
    await w.waitFor(async () => await title() === 'Lớp 1001001', 'tìm nhóm xong thì không đi theo Zalo nữa', 10000)
  } finally { await w.close() }
})

// ── 1.13.0: nhận ra người đã là bạn; bấm Kết nối thì tự tải lại hai trang ─────────────
const contactCalls = w => w.zalo.requests.filter(row => row.kind === 'contacts')
const contactsReady = (w, count) => w.waitFor(async () => { const { contacts } = await w.state(); return contacts?.at && contacts.count === count }, async () => `chưa có danh sách bạn bè: ${JSON.stringify((await w.state()).contacts)}`, 60000)
const memberBoxesByName = (w, page) => w.run(page, `[...document.querySelectorAll('[data-part="people"] .person')].map(row => ({ off: row.querySelector('input').disabled, state: row.querySelector('.st').textContent }))`)
const contactText = (w, page) => partText(w, page, 'contacts')

test('Chromium 1.13.0: danh sách bạn bè hỏi một lần, chỉ giữ mã trên máy; thành viên và khách đã là bạn không mời lại được', { timeout: 300000 }, async () => {
  const people = screenPeople(3), stranger = '880999999'
  const w = await memberWorld({ 1001: memberInfo(5) }, world => {
    world.crm.contactList = true; world.crm.friendPeople = people
    world.crm.zaloIds = { [people[1].customerId]: ['880555555'], [people[2].customerId]: ['880666666'] }
    world.zalo.contacts = [memberId(1), '880555555', stranger]
  })
  try {
    await contactsReady(w, 3)
    assert.equal(contactCalls(w).length, 1)
    assert.deepEqual(Object.keys(contactCalls(w)[0].params).sort(), ['actiontime', 'avatar_size', 'count', 'imei', 'incInvalid', 'page'])
    const page = await openMembers(w, '1001')
    await w.waitFor(async () => (await memberText(w, page)).includes('5 thành viên, không tính bạn'), 'chưa lấy xong tên', 90000)
    await w.waitFor(async () => (await memberBoxes(w, page)).some(row => row.state === 'Đã là bạn'), 'chưa nhận ra người đã là bạn')
    assert.deepEqual((await memberBoxes(w, page)).filter(row => row.off).map(row => row.id), [memberId(1)])
    // Kể cả khi màn bị sửa để tick được, phần nền vẫn từ chối người đã là bạn.
    const forced = await w.run(page, `chrome.runtime.sendMessage({ type: 'friends-current', login: null }).then(now => chrome.runtime.sendMessage(${JSON.stringify({ type: 'members-create', groupId: '1001', memberIds: [memberId(1)], template: 'Chào bạn', consent: true })})).then(x => x ?? null)`)
    assert.equal(forced?.ok ?? false, false); assert.equal(w.crm.friendPanel.filter(row => row.action === 'member-batches').length, 0)

    const list = await openFriends(w, { rows: 3 })
    const rows = () => memberBoxesByName(w, list)
    await w.waitFor(async () => (await rows()).filter(row => row.off).length === 1, async () => JSON.stringify(await rows()))
    assert.deepEqual((await rows()).map(row => [row.off, row.state]), [[false, 'Chưa mời'], [true, 'Đã là bạn'], [false, 'Chưa mời']])
    await w.run(list, `document.querySelector('[data-action="pick-all"]').click(); 1`)
    await w.waitFor(async () => (await sendButton(w, list)).text === 'Gửi lời mời cho 2 người', async () => (await sendButton(w, list)).text)
    assert.match(await contactText(w, list), /Danh sách bạn bè: 3 người/)

    // Cập nhật tay: hết là bạn thì mở lại, thành bạn thì khoá và bỏ khỏi lựa chọn.
    w.zalo.contacts = ['880666666']
    await w.run(list, `document.querySelector('[data-action="contacts-refresh"]').click(); 1`)
    await contactsReady(w, 1)
    assert.equal(contactCalls(w).length, 2)
    const calls = w.zalo.requests.filter(row => ['contacts', 'names', 'profiles', 'cloud'].includes(row.kind))
    for (const gap of gaps(calls)) assert.ok(gap >= 15000, `hai lời gọi chỉ cách ${gap} ms`)
    await w.waitFor(async () => JSON.stringify((await rows()).map(row => row.off)) === '[false,false,true]', async () => JSON.stringify(await rows()), 20000)
    await w.waitFor(async () => (await sendButton(w, list)).text === 'Gửi lời mời cho 1 người', async () => (await sendButton(w, list)).text)

    assert.doesNotMatch(JSON.stringify(w.crm.log) + JSON.stringify(w.crm.friendPanel), new RegExp(`${stranger}|880555555|880666666|TEN-BAN-KHONG-GUI|84900000099`), 'danh sách bạn bè không được lên CRM')
    assert.doesNotMatch(await everythingKept(w), /TEN-BAN-KHONG-GUI|84900000099/, 'chỉ giữ mã')
    const report = JSON.stringify(await w.report()).replace(/\b\d{13}\b/g, 'GIO') // giờ (ms) có thể tình cờ chứa các dãy số dưới đây
    assert.doesNotMatch(report, /8809|8805|8806/); assert.match(report, /"soNguoi":1/)
  } finally { await w.close() }
})

test('Chromium 1.13.0: Zalo báo lỗi hoặc CRM bản cũ thì chỉ ghi lại, không dừng an toàn, không hỏi lại trong ngày', { timeout: 240000 }, async () => {
  const w = await screenWorld(screenPeople(2), undefined, world => { world.crm.contactList = true; world.zalo.contactCode = 114 })
  try {
    await w.waitFor(async () => (await w.state()).contacts?.error, 'chưa ghi lỗi', 60000)
    const state = await w.state()
    assert.equal(state.contacts.error, 'loi-zalo-114'); assert.equal(state.halt ?? null, null); assert.equal(haltOf(w).haltReason ?? null, null)
    const page = await openFriends(w, { rows: 2 })
    assert.match(await contactText(w, page), /Zalo báo lỗi 114/)
    await w.alarmTicks(3)
    assert.equal(contactCalls(w).length, 1)
    w.crm.contactList = false
    await w.run(page, `document.querySelector('[data-action="contacts-refresh"]').click(); 1`)
    await w.waitFor(async () => (await contactText(w, page)).includes('CRM chưa cập nhật'), async () => contactText(w, page), 40000)
    assert.equal(contactCalls(w).length, 1); assert.equal((await w.state()).halt ?? null, null)
  } finally { await w.close() }
})

test('Chromium 1.13.0: nhãn bạn bè của khách đang chat đổi tại chỗ theo dữ liệu Zalo tự tải, ghi chú đang gõ còn nguyên', { timeout: 180000 }, async () => {
  const { w, id, open } = await setupPanelFoundation()
  try {
    const peer = '880777777', other = '880888888'
    await setupDone(w, w.zalo.uid); await panelTestAuth(w)
    await w.setStore({ serverChats: [`direct:${peer}`] })
    w.crm.panelChats.set(peer, { kind: 'direct', canWrite: true, customer: { id: crypto.randomUUID(), displayName: 'Khách thử', phoneE164: '', tags: [], notes: [] } })
    await open({ threadId: peer, isGroup: false })
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await panelScreen(w, page, 'customer')
    await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-part="friend"]')`), async () => w.run(page, 'document.body.innerText'))
    assert.equal(await partText(w, page, 'friend'), 'Chưa rõ đã kết bạn chưa')
    await w.run(page, `document.querySelector('textarea').value = 'đang gõ dở'; 1`)
    const profile = (who, isFr) => w.run(w.zaloTab, `JSON.parse(${JSON.stringify(JSON.stringify({ error_code: 0, data: { changed_profiles: { [who]: { userId: who, isFr, displayName: 'TEN-BAN-KHONG-GUI' } } } }))}); 1`)
    await profile(other, 1); await profile(peer, 1)
    await w.waitFor(async () => await partText(w, page, 'friend') === 'Đã là bạn', async () => partText(w, page, 'friend'), 10000)
    await profile(peer, 0)
    await w.waitFor(async () => await partText(w, page, 'friend') === 'Chưa kết bạn', async () => partText(w, page, 'friend'), 10000)
    assert.equal(await w.run(page, `document.querySelector('textarea').value`), 'đang gõ dở')
    assert.doesNotMatch(await everythingKept(w), /TEN-BAN-KHONG-GUI/)
    assert.doesNotMatch(JSON.stringify(w.crm.log), new RegExp(other))
  } finally { await w.close() }
})

test('Chromium 1.13.0: bấm Kết nối thì tab CRM được tải lại đúng một lần, tab Zalo đang chạy tốt giữ nguyên, không mở thêm tab', { timeout: 180000 }, async () => {
  const w = await createWorld()
  w.zalo.hiddenIds = []
  try {
    await w.launch(); await loggedIn(w)
    const crmUrl = `http://127.0.0.1:${w.crm.port}/`
    const { targetId } = (await w.call('Target.createTarget', { url: `${crmUrl}Inbox` })).result
    const crmTab = (await w.call('Target.attachToTarget', { targetId, flatten: true })).result.sessionId
    await w.waitFor(async () => await w.run(crmTab, `document.readyState === 'complete'`), 'trang CRM chưa tải')
    for (const session of [w.zaloTab, crmTab]) await w.run(session, 'window.__truocKhiNoi = 1')
    await w.pair()
    assert.equal(await w.run(w.zaloTab, 'window.__truocKhiNoi ?? null'), 1, 'tab Zalo bị tải lại: mất tin đã tải trước khi ghép')
    assert.equal(await w.run(crmTab, 'window.__truocKhiNoi ?? null'), null, 'tab CRM chưa được tải lại')
    const pages = (await w.call('Target.getTargets')).result.targetInfos.filter(x => x.type === 'page')
    assert.equal(pages.filter(x => x.url.startsWith(crmUrl)).length, 1, 'không mở thêm tab CRM')
    assert.equal(pages.filter(x => x.url.startsWith(`http://127.0.0.1:${w.zalo.port}/`)).length, 1)
    for (const session of [w.zaloTab, crmTab]) await w.run(session, 'window.__sauKhiNoi = 1')
    await sleep(3000)
    for (const session of [w.zaloTab, crmTab]) assert.equal(await w.run(session, 'window.__sauKhiNoi ?? null'), 1, 'nối xong rồi thì không tải lại nữa')
  } finally { await w.close() }
})

test('Chromium 1.13.0: CRM từ chối thì màn nói đúng lý do; đang có lượt khác thì tự thử lại', { timeout: 180000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(2) }, world => { world.crm.contactList = true; world.crm.refuseKind = { 'contact-list': 'het-han-ngay', 'group-members': 'dang-co-luot' } })
  try {
    await w.waitFor(async () => (await w.state()).contacts?.error === 'het-han-ngay', async () => JSON.stringify((await w.state()).contacts), 30000)
    const page = await openMembers(w, '1001'); await sleep(7000)
    assert.doesNotMatch(await memberText(w, page), /Lỗi khác/)
    w.crm.refuseKind = {}
    await w.waitFor(async () => (await memberBoxes(w, page)).length === 2, async () => memberText(w, page), 60000)
    assert.match(await contactText(w, page), /mai cập nhật tiếp/)
    w.crm.refuseKind = { 'group-members': 'het-han-ngay' }
    await panelHome(w, page); await panelScreen(w, page, 'members'); await w.run(page, `document.querySelector('[data-id="1001"]').click(); 1`)
    await w.waitFor(async () => (await memberText(w, page)).includes('mai xem tiếp'), async () => memberText(w, page), 40000)
    // Người bị ẩn sau khi đã lấy danh sách bạn bè: mã không còn trong kho.
    const kept = await w.run(w.sw, `locked(async () => { const s = await load(); await save(bookPart(s.pairedUid, ['880111111', '880222222'], ['880333333'])); await dropHiddenLocal(await load(), new Set(['880111111', '880333333'])); return (await load()).contactIds })`)
    assert.deepEqual([kept.yes, kept.no], ['880222222', ''])
    // Bỏ ẩn lại: không được nói "Chưa kết bạn" với người mà danh sách từng ghi là bạn.
    const after = await w.run(w.sw, `locked(async () => { const base = await load(); await save({ ...bookPart(base.pairedUid, ['880111111', '880222222'], []), contacts: { ...contactsOf(base), full: true, at: Date.now() } }); const seen = []; seen.push(friendBook(await load()).full); await dropHiddenLocal(await load(), new Set(['880111111'])); const book = friendBook(await load()); return [...seen, C.friendStateOf(book, '880111111'), C.friendStateOf(book, '880222222')] })`)
    assert.deepEqual(after, [true, '', 'yes'])
  } finally { await w.close() }
})

// ── 1.14.0: giao diện Bootstrap, nền động ─────────────
test('Chromium 1.14.0: nền động có nút dừng và nhớ lựa chọn; máy xin giảm chuyển động thì đứng yên; không dùng ảnh data:', { timeout: 60000 }, async () => {
  const { w, id } = await setupPanelFoundation()
  try {
    const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
    await setupDone(w, w.zalo.uid); await panelTestAuth(w)
    const run = code => w.run(page, code)
    const states = target => w.run(target, `[...document.querySelectorAll('.bg-motion i')].flatMap(e => e.getAnimations()).map(a => a.playState).join()`)
    const shown = `(b => !!b && getComputedStyle(b).display !== 'none' && b.getAttribute('aria-label'))(document.querySelector('.top .motion-toggle'))`
    await w.waitFor(() => run(`!!document.querySelector('[data-tile="friends"]')`), 'chưa hiện màn chính')
    const media = value => w.call('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-reduced-motion', value }] }, page)
    await media('no-preference')
    await w.waitFor(async () => (await states(page)) === 'running,running,running', 'nền không chạy')
    assert.equal(await run(shown), 'Dừng nền động')
    assert.equal(await run(`document.querySelector('.search').classList.contains('form-control') && document.querySelector('.bar button').classList.contains('btn')`), true)

    await run(`document.querySelector('.top .motion-toggle').click(); 1`)
    await w.waitFor(async () => (await states(page)) === 'paused,paused,paused', 'bấm dừng mà nền còn chạy')
    assert.equal(await run(shown), 'Chạy nền động')
    await w.waitFor(async () => (await w.run(w.popup, `document.querySelector('#motion-button').textContent`)) === 'Bật nền động', 'trang kia không theo lựa chọn')
    await run(`location.reload(); 1`)
    await w.waitFor(async () => (await run(shown).catch(() => null)) === 'Chạy nền động', 'tải lại thì quên lựa chọn')
    assert.equal(await states(page), 'paused,paused,paused')
    await run(`document.querySelector('.top .motion-toggle').click(); 1`)
    await w.waitFor(async () => (await states(page)) === 'running,running,running', 'bấm chạy mà nền đứng yên')

    await media('reduce')
    await w.waitFor(async () => (await states(page)) === '', 'máy xin giảm chuyển động mà nền vẫn chạy')
    assert.equal(await run(shown), false)

    // Màn có ô chọn và ô tick: hình phải là tệp trong gói, vì CSP chặn ảnh data:.
    await run(`document.querySelector('[data-tile="friends"]').click(); 1`)
    assert.equal(await run(`!!document.querySelector('.head-line .head') && !!document.querySelector('.head-line .motion-toggle')`), true)
    await w.waitFor(() => run(`!!document.querySelector('select.form-select') && !!document.querySelector('.form-check-input')`), 'chưa hiện màn Kết bạn')
    const images = await run(`(() => { document.querySelector('.form-check-input').checked = true; return [...new Set([...document.querySelectorAll('*')].map(e => getComputedStyle(e).backgroundImage).filter(x => x.includes('url(')))] })()`)
    assert.ok(images.some(x => x.includes('/assets/ui-chevron.svg')) && images.some(x => x.includes('/assets/ui-check.svg')), images.join())
    assert.equal(images.some(x => x.includes('data:')), false)
  } finally { await w.close() }
})

test('Chromium 1.20.0: cập nhật từ bản bỏ sót ảnh có chữ ký thì đọc lại danh sách bạn bè một lần; từ bản mới thì không', { timeout: 180000 }, async () => {
  const w = await memberWorld({ 1001: memberInfo(2) }, world => { world.crm.contactList = true; world.zalo.contacts = ['100001'] })
  try {
    await contactsReady(w, 1)
    const updated = version => w.run(w.sw, `(chrome.runtime.onInstalled.dispatch({ reason: 'update', previousVersion: '${version}' }), 1)`)
    const tried = async () => (await w.store('contacts')).triedAt, first = await tried(), revision = await w.store('selectionRevision') || 0
    assert.ok(first > 0)
    await updated('1.20.0')
    await w.waitFor(async () => await w.store('selectionRevision') > revision, 'chưa xử lý bản cập nhật')
    assert.equal(await tried(), first)
    await updated('1.19.0')
    await w.waitFor(async () => await tried() !== first, 'chưa hẹn đọc lại danh sách bạn bè')
    await w.run(w.sw, '(wakeFriends(), 1)')
    await w.waitFor(() => contactCalls(w).length === 2, 'chưa đọc lại danh sách bạn bè', 60000)
  } finally { await w.close() }
})

// ── 1.20.0: nút "Lấy thêm tin cũ" cho mọi chat ─────────────
const roundWorld = async (groups, prepare = () => {}) => {
  const w = await memberWorld(Object.fromEntries(Object.keys(groups).map(id => [id, memberInfo(2)])), world => {
    for (const [id, count] of Object.entries(groups)) world.zalo.groups[id] = makeGroupHistory(id, count)
    // Bảy tin của năm người, mã giảm dần; người 300009 là chat ẩn. Mỗi lô bốn tin.
    world.zalo.oldMessages = [['300001', 7], ['300009', 6], ['300002', 5], ['300001', 4], ['300003', 3], ['300004', 2], ['300001', 1]].map(([uid, i]) => personal(uid, 5000 + i, `tin-cu-${uid}-${i}`))
    world.zalo.hiddenPeople = ['300009']
    prepare(world)
  })
  const id = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)')
  const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
  await w.waitFor(() => w.run(w.sw, `load().then(state => ${JSON.stringify(Object.keys(groups))}.every(id => (state.serverChats || []).includes(C.chatKey({ threadId: id, isGroup: true }))))`), 'CRM chưa nhận nhóm trong danh sách')
  await w.run(w.zaloTab, 'window.openSocket()')
  const box = expr => w.run(page, `(() => { const box = document.querySelector('[data-part="more"]'); if (!box) return null; const b = box.querySelector('button'), part = id => box.querySelector('[data-part="' + id + '"]').textContent; return ${expr} })()`)
  return Object.assign(w, {
    page, box, line: () => box(`box.querySelector('[role="status"]').textContent`), count: () => box(`part('more-count')`), people: () => box(`part('more-people')`),
    locked: () => box(`b.getAttribute('aria-disabled')`), pressMore: () => box(`(b.focus(), b.click(), 1)`), focused: () => box('document.activeElement === b'),
    round: () => w.store('historyRound'), more: () => w.sendMessage({ type: 'history-more' }),
    asked: () => w.zalo.cloud().map(r => String(r.params.groupId)), older: () => w.zalo.requests.filter(r => r.kind === 'old-messages').length,
    texts: groupId => new Set(w.crm.accepted.map(m => m.text).filter(text => text?.startsWith(`lich-su-${groupId}-`))).size,
    // Bỏ quãng nghỉ sau một lần chưa gọi được, để test không phải đợi.
    hurry: async () => { await w.setStore({ nextActiveAt: 0 }); await w.run(w.sw, '(wakeFriends(), 1)') },
  })
}
/** Phần tự động nghỉ và danh sách 15 nhóm đã kín chỗ bằng nhóm khác: chỉ đợt của nút được hỏi các nhóm thật. */
const noAuto = w => w.run(w.sw, `locked(async () => { const state = await load(); await save({ history: { ...state.history, uid: state.pairedUid, status: 'done', reason: 'het-nhom' }, setup: { ...state.setup, [state.pairedUid]: { ...state.setup[state.pairedUid], status: 'done', groups: Array.from({ length: 15 }, (_, i) => String(8800 + i)) } } }) }).then(() => 1)`)
const roundDone = (w, ms = 150000) => w.waitFor(async () => (await w.round())?.status === 'done' && !await w.store('activeRun'), async () => `đợt chưa xong: ${JSON.stringify(await w.round())}`, ms)

test('Chromium 1.20.0: bấm Lấy thêm tin cũ một lần thì lấy tin cá nhân và mọi nhóm, không cần mở chat; bấm nữa thì đi tiếp', { timeout: 400000 }, async () => {
  const w = await roundWorld({ 1001001: 80, 1001002: 30, 9009009: 30 })
  try {
    const { zalo, crm } = w
    await noAuto(w)
    await panelScreen(w, w.page, 'old')
    await w.waitFor(async () => (await w.line())?.startsWith('Mỗi lần bấm lấy thêm tối đa 50 tin cũ'), async () => `lúc đầu: ${await w.line()}`)
    await w.pressMore(); await w.pressMore()
    await w.waitFor(async () => await w.locked() === 'true' && /0\/5 lô tin cá nhân · 0\/3 nhóm\. Còn khoảng \d+ phút\./.test(await w.count()), async () => `chưa hiện tiến độ: ${await w.count()}`)
    assert.deepEqual(await w.more(), { ok: true })
    const { id } = await w.round()
    // Nhóm bị ẩn trong lúc đang lấy tin cá nhân thì không được hỏi.
    zalo.hiddenIds = [...zalo.hiddenIds, '9009009']
    await w.run(w.sw, `chrome.storage.session.get('hiddenIds').then(({ hiddenIds }) => chrome.storage.session.set({ hiddenIds: { ...hiddenIds, ${JSON.stringify(zalo.uid)}: [...(hiddenIds?.[${JSON.stringify(zalo.uid)}] || []), '9009009'] } })).then(() => 1)`)
    await w.waitFor(async () => /\d\/3 nhóm/.test(await w.count()) && (await w.round()).tin === 7, async () => `tin cá nhân: ${JSON.stringify(await w.round())}`, 90000)
    await roundDone(w)
    assert.equal((await w.round()).id, id, 'bấm nhiều lần vẫn là một đợt')
    assert.deepEqual(w.asked().sort(), ['1001001', '1001002'], 'mỗi nhóm đúng một lời gọi, kể cả nhóm ngoài danh sách 15')
    assert.equal(w.older(), 3, 'hai lô có tin, lô thứ ba trống thì thôi')
    assert.deepEqual(['group-history', 'old-messages'].map(kind => crm.grants.filter(g => g.kind === kind).length), [w.asked().length, 3], 'mỗi lời gọi một giấy phép')
    await w.waitFor(() => w.texts('1001001') === 50 && w.texts('1001002') === 30, () => `CRM có ${w.texts('1001001')} và ${w.texts('1001002')} tin`, 30000)
    await w.waitFor(() => crm.accepted.filter(m => m.text?.startsWith('tin-cu-')).length === 6, 'CRM chưa nhận đủ tin cá nhân', 30000)
    await w.waitFor(async () => await w.line() === 'Đã xong. Bấm lần nữa để lấy tin cũ hơn.' && await w.locked() === 'false', async () => `xong: ${await w.line()}`)
    assert.equal(await w.focused(), true, 'nút bị vẽ lại')
    const shown = JSON.stringify([(await w.state()).round, await w.sendMessage({ type: 'technical-report' })])
    for (const secret of ['1001001', '1001002', '300009']) assert.equal(shown.includes(secret), false, `lộ ${secret}`)
    assert.equal(JSON.stringify(crm.log).includes('300009'), false)
    // Lần hai: chỉ còn một nhóm chưa hết tin, đi tiếp từ con trỏ cũ; chat cá nhân đã hết.
    const before = zalo.cloud().length
    await w.pressMore()
    await w.waitFor(async () => (await w.round()).id !== id, 'chưa có đợt mới')
    assert.deepEqual([(await w.round()).total, (await w.round()).peopleTotal], [1, 0])
    await roundDone(w)
    assert.deepEqual(w.asked().slice(before), ['1001001'])
    assert.equal(zalo.cloud().at(-1).params.globalMsgId, zalo.groups['1001001'][49].msgId)
    await w.waitFor(() => w.texts('1001001') === 80, () => `CRM có ${w.texts('1001001')} tin`, 20000)
    assert.equal((await w.store('history')).status, 'done', 'nút không chạy lại phần tự động')
    assert.equal(await w.run(w.sw, `historyMeta(${JSON.stringify(zalo.uid)}).then(meta => meta.groups['1001001'].calls)`), 0, 'đợt không tiêu lượt của phần tự động')
  } finally { await w.close() }
})
test('Chromium 1.20.0: tạm dừng, khởi động lại, CRM từ chối và lô cá nhân lỗi đều không mất đợt; Zalo lỗi ở nhóm thì dừng an toàn', { timeout: 400000 }, async () => {
  const w = await roundWorld({ 1001001: 30, 1001002: 30, 1001003: 30, 1001004: 30 }, world => { world.zalo.oldMode = 'loi' })
  try {
    const { zalo, crm } = w
    await noAuto(w); await panelScreen(w, w.page, 'old')
    // Lô cá nhân lỗi: chỉ bỏ phần cá nhân.
    crm.refuseKind = { 'group-history': 'loi-la' }; crm.refuseAfterMs = 5000
    await w.pressMore()
    await w.waitFor(async () => (await w.people())?.startsWith('Tin cá nhân: '), async () => `lô lỗi mà không báo: ${await w.count()}`, 90000)
    assert.deepEqual([w.older(), (await w.round()).people, (await w.round()).status], [1, 0, 'running'])
    assert.match(await w.count(), /^0\/5 lô tin cá nhân · 0\/4 nhóm/)
    assert.equal(await w.store('activeHalt'), null)
    // Tạm dừng: không phát lượt nào nữa; phần tự động đã xong thì giữ nguyên.
    await w.sendMessage({ type: 'history-pause' })
    await w.waitFor(async () => await w.line() === 'Đang tạm dừng. Bấm Tiếp tục để lấy nốt.', async () => `tạm dừng: ${await w.line()}`)
    crm.refuseKind = {}; assert.equal((await w.store('history')).status, 'done')
    await w.hurry(); await sleep(2500)
    assert.equal(zalo.cloud().length, 0, 'tạm dừng mà vẫn gọi Zalo')
    // Hết lượt trong ngày: đợt đợi, không báo lỗi, tự chạy tiếp.
    crm.refuseKind = { 'group-history': 'het-han-ngay' }; crm.refuseAfterMs = 10 * 3600000
    await w.sendMessage({ type: 'history-resume' }); await w.hurry()
    await w.waitFor(async () => (await w.line())?.startsWith('Đã đủ số lần hỏi Zalo. Tiện ích tự chạy tiếp lúc'), async () => `hết lượt: ${await w.line()}`, 60000)
    assert.equal((await w.round()).status, 'running')
    crm.refuseKind = {}; crm.refuseAfterMs = 0; await w.hurry()
    await w.waitFor(() => zalo.cloud().length === 1, 'chưa chạy tiếp', 60000)
    await w.waitFor(async () => (await w.round()).left.length === 3, 'chưa ghi nhóm đầu')
    // Phần nền chết giữa đợt, đúng lúc một lượt đang giữ chỗ: đợt còn nguyên, nhóm đã xong không bị hỏi lại.
    await w.run(w.sw, `locked(async () => { const state = await load(); await save({ activeRun: { runId: 'cu', nonce: crypto.randomUUID(), phase: 'preparing', link: await linkOf(state), uid: state.pairedUid, task: 'group-history', roundId: state.historyRound.id, groupId: state.historyRound.left[0], cancelled: false } }) }).then(() => 1)`)
    await w.hurry()
    await w.waitFor(() => zalo.cloud().length === 2, 'lượt cũ chặn đợt', 60000)
    assert.equal(new Set(w.asked()).size, 2, 'hỏi lại nhóm đã xong')
    // Một nhóm lúc nào cũng lỗi: dừng an toàn, gỡ rồi Tiếp tục thì lấy nốt nhóm sau chứ không kẹt ở nhóm lỗi.
    await w.waitFor(async () => (await w.round()).left.length === 2, 'chưa ghi nhóm thứ hai')
    const [bad, last] = (await w.round()).left
    zalo.cloudRefuse = { [bad]: 604 }
    await w.waitFor(async () => (await w.store('activeHalt'))?.reason === 'loi-zalo-604', 'Zalo lỗi mà không dừng an toàn', 60000)
    assert.deepEqual([(await w.round()).status, (await w.round()).reason, (await w.round()).left], ['paused', 'loi-zalo-604', [last]])
    await w.waitFor(async () => (await w.line())?.startsWith('Zalo báo lỗi 604') && /2\/4 nhóm\..*Bỏ qua 1 nhóm/.test(await w.count()), async () => `Zalo lỗi: ${await w.line()} | ${await w.count()}`)
    assert.deepEqual(await w.more(), { ok: false, reason: 'dang-dung' })
    await sleep(1500)
    assert.equal(zalo.cloud().length, 3)
    await w.waitFor(async () => Number.isSafeInteger((await w.state()).halt?.haltSeq), 'CRM chưa nhận lần dừng')
    const { halt } = await w.state()
    assert.equal((await w.sendMessage({ type: 'halt-clear', link: halt.link, haltSeq: halt.haltSeq })).ok, true)
    assert.deepEqual(await w.sendMessage({ type: 'history-resume' }), { ok: true }); await w.hurry()
    await roundDone(w, 60000)
    assert.deepEqual(w.asked().slice(2), [bad, last])
    // Ngắt kết nối: đợt cũ không còn hiện.
    await w.run(w.sw, 'disconnect().then(() => 1)')
    assert.equal((await w.state()).round, null)
  } finally { await w.close() }
})
test('Chromium 1.20.0: chưa biết chat ẩn thì nút không chạy; đợt nhường người kết bạn sắp tới giờ', { timeout: 300000 }, async () => {
  const w = await roundWorld({ 1001001: 30 })
  try {
    await noAuto(w)
    const { hiddenTabs } = await w.run(w.sw, `chrome.storage.session.get('hiddenTabs')`)
    await w.run(w.sw, `chrome.storage.session.set({ hiddenTabs: {} }).then(() => 1)`)
    assert.deepEqual(await w.more(), { ok: false, reason: 'chua-biet-chat-an' })
    assert.equal(await w.round() ?? null, null)
    await w.run(w.sw, `chrome.storage.session.set(${JSON.stringify({ hiddenTabs })}).then(() => 1)`)
    // Không còn gì để lấy: chốt ngay, không gọi Zalo.
    const empty = await w.run(w.sw, `(async () => {
      const state = await load(), link = await linkOf(state), now = Date.now()
      await putGroupDone(state.pairedUid, '1001001', 'het-tin'); await save({ oldChats: { link, uid: state.pairedUid, groups: [], ended: true, at: 0, status: 'idle' } })
      await historyMore(); const round = (await load()).historyRound
      await clearHistory(state.pairedUid); await save({ oldChats: null })
      return [round.status, round.total, round.peopleTotal]
    })()`)
    assert.deepEqual(empty, ['done', 0, 0])
    // Phần nền chết lúc lượt đã phát: không rõ kết quả thì dừng an toàn, nhóm đó không tự hỏi lại, nhóm sau còn nguyên.
    // Lý do tạm thời thì giữ trọn đợt; máy khác đang hỏi thì cả đợt đợi; hết trần riêng thì chỉ bỏ phần cá nhân.
    const kept = await w.run(w.sw, `(async () => {
      const state = await load(), link = await linkOf(state), base = { nonce: crypto.randomUUID(), link, uid: state.pairedUid, roundId: 'dot' }
      const round = { id: 'dot', link, uid: state.pairedUid, status: 'running', reason: '', left: ['1', '2'], total: 2, people: 5, asked: 0, failed: 0, peopleTotal: 5 }
      const wait = (task, reason, pause) => { const out = roundWait({ ...state, historyRound: round }, { ...base, task, groupId: task === 'group-history' ? '1' : undefined }, reason, 0, pause); return [out.nextActiveAt > Date.now() + 4000, out.historyRound?.status || '', out.historyRound?.people ?? '', out.historyRound?.left.length ?? ''] }
      const out = [wait('old-messages', 'nhieu-tab', 'nhieu-tab'), wait('group-history', 'nhieu-tab', 'nhieu-tab'), wait('old-messages', 'khong-phai-may-chinh', 'may-khac-dang-chay'), wait('old-messages', 'het-han-ngay'), wait('group-history', 'khong-co-khoa', 'khong-co-khoa'), wait('group-history', 'chat-an', 'chat-an')]
      await locked(() => save({ historyRound: round, activeRun: { ...base, runId: 'cu', phase: 'sending', task: 'group-history', groupId: '1' } }))
      await wakeRun(); const woke = await load()
      out.push([woke.activeRun, woke.activeHalt?.reason, woke.historyRound.status, woke.historyRound.left.join()])
      await save({ activeHalt: null, pendingReports: [] })
      return out
    })()`)
    assert.deepEqual(kept, [[true, '', '', ''], [true, '', '', ''], [true, 'paused', 5, 2], [true, 'running', 0, 2], [true, 'paused', 5, 2], [true, 'running', 5, 1], [null, 'khong-ro-ket-qua', 'paused', '2']])
    // Hỏi thẳng nơi chọn việc: có bước kết bạn tới giờ thì chọn kết bạn, bước đó còn xa thì chọn đợt.
    const picks = await w.run(w.sw, `(async () => {
      await locked(async () => { const state = await load(), link = await linkOf(state); await save({ callLog: { calls: [] }, nextActiveAt: 0, friendPace: {}, historyRound: { id: 'dot', link, uid: state.pairedUid, status: 'running', reason: '', left: ['1001001'], total: 1, people: 0, peopleTotal: 0, added: 0, tin: 0, at: Date.now() } }) })
      const out = []
      for (const retryAt of [0, Date.now() + 60000]) out.push(await locked(async () => {
        await save({ friendRetryAt: retryAt, activeRun: null })
        const state = await load(), link = await linkOf(state)
        const plan = await openRun({ link, itemId: crypto.randomUUID(), batchId: crypto.randomUUID(), step: 'lookup' })
        await save({ activeRun: null })
        return plan?.run?.task || JSON.stringify(plan)
      }))
      return out
    })()`)
    assert.deepEqual(picks, ['friend-lookup', 'group-history'])
  } finally { await w.close() }
})

// ── 1.15.1: ảnh của chat chưa hiện trên màn hình ──
test('Chromium 1.15.1: danh sách bạn bè có ảnh thì chat chưa cuộn tới vẫn có ảnh ở CRM; người không có chat và chat ẩn thì không', { timeout: 180000 }, async () => {
  const photo = name => `https://s120-26-ava-talk.zadn.vn/0/${name}.jpg?key=k_1&time=1802891962`
  const w = await memberWorld({ 1001: memberInfo(2) }, world => {
    world.crm.contactList = true
    world.zalo.contacts = ['100001', '100004', '880999999']
    world.zalo.photos = { 100001: photo('ban'), 100004: photo('ANH-CHAT-AN'), 880999999: photo('NGUOI-LA') }
    world.zalo.hiddenIds = ['1003', '100004']
  })
  try {
    const msgs = ['100001', '100002'].map(uid => ({ msgId: `rieng-${uid}`, uidFrom: uid, idTo: '0', dName: `Khách ${uid}`, ts: String(Date.now()), msgType: 'webchat', content: 'chào' }))
    await w.run(w.zaloTab, `JSON.parse(${JSON.stringify(JSON.stringify({ data: { msgs } }))}); 1`)
    await contactsReady(w, 2)
    await w.waitFor(() => JSON.stringify(putBodies(w.crm).at(-1)?.body || '').includes('/ban.jpg'), 'ảnh của bạn bè chưa lên CRM', 90000)
    assert.equal(putBodies(w.crm).at(-1).body.chats.find(chat => chat.threadId === '100001').avatarUrl, photo('ban'))
    assert.equal(contactCalls(w).length, 1, 'không gọi Zalo thêm để lấy ảnh')
    const kept = JSON.stringify(w.crm.log) + await w.run(w.sw, `Promise.all([chrome.storage.local.get(null), chrome.storage.session.get(null)]).then(JSON.stringify)`)
    assert.doesNotMatch(kept, /ANH-CHAT-AN|NGUOI-LA/)
  } finally { await w.close() }
})

test('Chromium 1.15.1: ngắt khi luồng Kết nối còn chờ danh sách ẩn thì bỏ luồng đó, bấm Kết nối lại là ghép được ngay', { timeout: 120000 }, async () => {
  const w = await createWorld()
  let release
  try {
    w.zalo.holdHidden = new Promise(resolve => { release = resolve }) // danh sách ẩn không về: luồng đứng ở bước hidden
    await w.launch(); await w.pair()
    for (let i = 0; i < 5; i++) {
      await w.waitFor(async () => (await w.state()).connect?.step === 'hidden', 'luồng chưa tới bước chờ danh sách ẩn')
      // Ngắt đúng lúc một nhịp đang chạy: nhịp đó không được ghi lại luồng cũ.
      await w.run(w.sw, 'Promise.all([advanceConnect(), disconnect(), advanceConnect()]).then(()=>1)')
      await sleep(i ? 100 : 2500) // lần đầu đợi quá một nhịp 2 giây
      assert.equal((await w.state()).connect, null, 'luồng của lần ghép đã ngắt phải bị bỏ')
      await w.pair()
    }
  } finally { release?.(); await w.close() }
})

// ── 1.16.0: nút "Tải thêm chat cũ" ─────────────
const personal = (uid, id, text) => ({ msgId: String(id), uidFrom: uid, idTo: '0', dName: `Khách ${uid}`, ts: String(Date.now() - 1e9 + id), msgType: 'webchat', content: text })
const oldChatsWorld = async (prepare = () => {}) => {
  const w = await memberWorld({ 1001001: memberInfo(2) }, world => {
    world.zalo.groupList = ['1001001', '2002001', '2002002', '9009009']; world.zalo.hiddenIds = ['9009009']; world.zalo.hiddenPeople = ['300009']
    Object.assign(world.zalo.names, { 2002001: 'Lớp cũ A', 2002002: 'Lớp cũ B' })
    // Bảy tin của năm người, mã giảm dần; người 300009 là chat ẩn.
    world.zalo.oldMessages = [['300001', 7], ['300009', 6], ['300002', 5], ['300001', 4], ['300003', 3], ['300004', 2], ['300001', 1]].map(([uid, i]) => personal(uid, 5000 + i, `tin-cu-${uid}-${i}`))
    prepare(world)
  })
  const id = await w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)')
  const page = await w.target(`chrome-extension://${w.extId}/panel.html?tab=${id}`)
  const box = expr => w.run(page, `(() => { const box = document.querySelector('[data-part="old-chats"]'); if (!box) return null; const b = box.querySelector('button'); return ${expr} })()`)
  // Kho đổi trước, bảng nhận sau một nhịp: đợi nút mở rồi mới bấm.
  w.pressOld = async () => { await w.waitFor(async () => await w.locked() === 'false', 'nút còn khoá'); await w.tap() }
  return Object.assign(w, {
    page, line: () => box(`box.querySelector('[role="status"]').textContent`), locked: () => box(`b.getAttribute('aria-disabled')`), tap: () => box(`(b.focus(), b.click(), 1)`), focused: () => box('document.activeElement === b'),
    asked: kind => w.zalo.requests.filter(r => r.kind === kind), older: () => w.sendMessage({ type: 'old-chats-more' }),
    ids: async () => (await w.state()).chats.map(chat => chat.threadId),
  })
}
const says = (w, text, why, ms = 60000) => w.waitFor(async () => (await w.line())?.includes(text), async () => `${why}: ${await w.line()}`, ms)

test('Chromium 1.16.0: Tải thêm chat cũ lấy nhóm trước rồi từng lô chat cá nhân, mỗi lần bấm một lời gọi, chat ẩn không ra ngoài', { timeout: 300000 }, async () => {
  const w = await oldChatsWorld()
  try {
    const { zalo, crm } = w
    await w.run(w.zaloTab, 'window.openSocket()')
    await panelScreen(w, w.page, 'chat')
    await says(w, 'Mỗi lần bấm hỏi Zalo một lần', 'lúc đầu')
    await w.pressOld(); await w.tap()
    await says(w, 'Đã thêm 2 nhóm cũ.', 'danh sách nhóm')
    assert.equal(await w.focused(), true, 'nút bị vẽ lại')
    assert.equal(w.asked('group-list').length, 1, 'bấm hai lần vẫn là một lời gọi')
    assert.equal(w.asked('group-list')[0].method, 'GET')
    await w.waitFor(() => { const sent = JSON.stringify(putBodies(crm)); return sent.includes('Lớp cũ A') && sent.includes('Lớp cũ B') }, 'CRM chưa nhận tên hai nhóm cũ', 90000)
    // Lô đầu: hai gói, bốn tin, ba người, một người là chat ẩn.
    await w.pressOld()
    await says(w, 'Đã thêm 2 chat cá nhân cũ. Bấm lần nữa để lấy chat cũ hơn.', 'lô 1')
    await w.pressOld()
    await w.waitFor(async () => (await w.store('oldChats')).cursor === '5001', 'lô 2 chưa xong', 60000)
    await says(w, 'Đã thêm 2 chat cá nhân cũ.', 'lô 2')
    await w.pressOld()
    await says(w, 'Zalo không trả thêm chat nào cũ hơn.', 'hết')
    assert.equal(await w.locked(), 'true')
    assert.deepEqual(w.asked('old-messages').map(r => r.params.lastId), [null, '5004', '5001'])
    assert.deepEqual(w.asked('old-messages')[0].header, [1, 254, 1, 1])
    assert.deepEqual(await w.older(), { ok: true })
    await w.waitFor(() => crm.accepted.filter(m => m.text?.startsWith('tin-cu-')).length === 6, 'CRM chưa nhận đủ tin cũ', 30000)
    const ids = await w.ids()
    for (const id of ['2002001', '2002002', '300001', '300002', '300003', '300004']) assert.equal(ids.filter(x => x === id).length, 1, id)
    assert.deepEqual(['group-list', 'old-messages'].map(kind => crm.grants.filter(g => g.kind === kind).length), [1, 3], 'mỗi lời gọi một giấy phép')
    assert.equal(w.asked('old-messages').length, 3)
    const kept = JSON.stringify([crm.log, await w.store('selectedChats'), await w.store('oldChats'), await w.sendMessage({ type: 'technical-report' })])
    for (const hidden of ['300009', '9009009']) assert.equal(kept.includes(hidden), false, `lộ chat ẩn ${hidden}`)
    assert.equal(await w.store('activeHalt'), null)
  } finally { await w.close() }
})
test('Chromium 1.16.0: CRM cũ hoặc Zalo lỗi thì chỉ báo ở nút, không dừng việc khác; chưa đủ điều kiện thì không gọi Zalo', { timeout: 300000 }, async () => {
  const w = await oldChatsWorld(world => { world.crm.noOldChats = true })
  try {
    const { zalo, crm } = w
    // Sau mỗi lỗi tiện ích nghỉ tới 60 giây rồi mới hỏi Zalo tiếp; test bỏ quãng nghỉ đó.
    const press = async () => { await w.setStore({ nextActiveAt: 0 }); await w.pressOld() }
    await panelScreen(w, w.page, 'chat')
    await press()
    await says(w, 'CRM cần cập nhật để dùng nút này.', 'CRM cũ')
    assert.equal(w.asked('group-list').length, 0)
    crm.noOldChats = false; zalo.groupListError = 221
    // CRM hết lượt lấy danh sách nhóm trong ngày: lần bấm kế sang chat cá nhân.
    crm.refuseKind = { 'group-list': 'het-han-ngay', 'old-messages': 'het-han-ngay' }; crm.refuseAfterMs = 10 * 3600000 // như CRM thật: đợi tới nửa đêm
    await w.run(w.zaloTab, 'window.openSocket()')
    await press()
    await says(w, 'Đã đủ số lần hỏi Zalo hôm nay', 'hết lượt')
    assert.equal((await w.store('oldChats')).skipList, true)
    const late = async () => (await w.store('nextActiveAt') || 0) - Date.now()
    assert.ok(await late() < 120000, 'trần riêng của nút làm việc khác phải đợi tới nửa đêm')
    const wanted = () => crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST' && r.body.kind === 'old-messages').length
    await press()
    await w.waitFor(() => wanted() === 1, async () => `chưa sang chat cá nhân: ${await w.line()}`, 40000)
    await says(w, 'Đã đủ số lần hỏi Zalo hôm nay', 'hết lượt chat cá nhân')
    assert.ok(await late() < 120000, 'trần riêng của nút làm việc khác phải đợi tới nửa đêm')
    assert.equal(w.asked('group-list').length + w.asked('old-messages').length, 0)
    crm.refuseKind = {}; crm.refuseAfterMs = 0; await w.run(w.zaloTab, 'window.__ws.close(), 1'); await w.setStore({ oldChats: null }); await w.run(w.sw, '(announce(), 1)'); await w.waitFor(async () => (await w.line())?.startsWith('Mỗi lần bấm'), 'chưa về lúc đầu')
    await press()
    await says(w, 'Zalo báo lỗi 221', 'Zalo lỗi mà nút không báo') // đợi bảng, vì nút còn khoá tới khi bảng nhận trạng thái mới
    assert.equal(w.asked('group-list').length, 1)
    // Danh sách nhóm hỏng thì lần kế sang chat cá nhân. Socket đã đóng: không gọi, báo rõ, và lần kế vẫn là chat cá nhân.
    await press()
    await says(w, 'Zalo Web đang mất kết nối', 'socket đã đóng')
    assert.equal(w.asked('old-messages').length, 0)
    await w.run(w.zaloTab, 'window.openSocket()')
    zalo.oldMode = 'loi'
    await press()
    await w.waitFor(() => w.asked('old-messages').length === 1, async () => `chưa xin tin cũ: ${await w.line()}`, 60000)
    await w.waitFor(async () => (await w.store('oldChats')).status === 'error' && !await w.store('activeRun'), 'lô lỗi mà nút không báo', 60000)
    assert.equal((await w.store('oldChats')).skipList, false, 'lần kế thử lại danh sách nhóm')
    assert.equal(await w.store('activeHalt'), null); assert.equal([...crm.channels.values()].some(ch => ch.haltReason), false)
    // Danh sách ẩn chưa biết, hoặc đã đủ 500 chat: từ chối ngay, không xin giấy phép.
    const calls = () => crm.log.filter(r => r.path === 'active-calls' && r.method === 'POST' && ['group-list', 'old-messages'].includes(r.body.kind)).length, before = calls()
    const { hiddenTabs } = await w.run(w.sw, `chrome.storage.session.get('hiddenTabs')`)
    await w.run(w.sw, `chrome.storage.session.set({ hiddenTabs: {} }).then(() => 1)`)
    assert.deepEqual(await w.older(), { ok: false, reason: 'chua-biet-chat-an' })
    await w.run(w.sw, `chrome.storage.session.set(${JSON.stringify({ hiddenTabs })}).then(() => 1)`)
    await w.run(w.sw, `locked(async () => { const state = await load(); await save({ selectedChats: [...state.selectedChats, ...Array.from({ length: 500 }, (_, i) => ({ threadId: String(7000000 + i), isGroup: true, name: 'x' }))].slice(0, 500) }) }).then(() => 1)`)
    assert.deepEqual(await w.older(), { ok: false, reason: 'du-chat' })
    await sleep(1500)
    assert.equal(calls(), before)
  } finally { await w.close() }
})

// ── 1.17.0: gửi tin từ CRM ──────────────────────────────────────────────────
const PERSON = '555000111'
/** Như setupGroups nhưng CRM giả đã bật gửi tin từ trước khi mở trình duyệt (tắt thì tiện ích nghỉ 10 phút). */
const sendWorld = async ({ ids = ['1001'], counts = {} } = {}) => {
  const w = await createWorld()
  w.crm.send.on = true
  w.zalo.groupNames = Object.fromEntries(ids.map(id => [id, `Nhóm ${id}`]))
  for (const id of ids) w.zalo.groups[id] = makeGroupHistory(id, counts[id] ?? 30)
  await w.launch()
  await w.pair()
  await w.touchGroups(ids)
  await w.waitFor(async () => (await w.state()).chats.filter(c => c.selected).length === ids.length && w.crm.channel('my-work-uid').chats.length === ids.length, 'các nhóm chưa được CRM xác nhận')
  await w.waitFor(() => w.crm.send.polls.length > 0, 'chưa hỏi chờ', 30000)
  return w
}
const sendDone = (w, attempt, timeout = 20000) => w.waitFor(() => !['waiting', 'claimed'].includes(attempt.status), () => `lượt gửi không xong: ${attempt.status}; hỏi=${w.crm.send.polls.length} nhận=${w.crm.send.claims.map(c => c.reply)} báo=${JSON.stringify(w.crm.send.results)}`, timeout)
/** Ghi các lệnh prepare/fire phần nền gửi tới trang; `__stall` làm trang im lặng, `__answer` trả lời thay trang. */
const spyPage = w => w.run(w.sw, `(() => {
  const real = chrome.tabs.sendMessage.bind(chrome.tabs), tasks = new Map()
  globalThis.__page = []; globalThis.__stall = null; globalThis.__answer = null
  chrome.tabs.sendMessage = (id, message, options) => {
    if (!['prepare', 'fire'].includes(message?.type)) return real(id, message, options)
    if (message.type === 'prepare') tasks.set(message.nonce, message.task)
    const entry = { type: message.type, task: tasks.get(message.nonce) || '', at: Date.now() }
    __page.push(entry)
    if (__stall?.type === entry.type && __stall.task === entry.task) return new Promise(() => {})
    if (__answer && entry.type === 'prepare' && entry.task === 'send-text') return Promise.resolve(__answer)
    return real(id, message, options).finally(() => { entry.done = Date.now() })
  }
  return 1
})()`)
const pageLog = async w => JSON.parse(await w.run(w.sw, 'JSON.stringify(__page)'))
const sendStats = async w => Object.fromEntries(Object.entries(await w.store('stats') || {}).filter(([key]) => key.startsWith('gui_')))
const pollsAfter = (w, at) => w.crm.send.polls.filter(p => p.at > at)

test('Chromium 1.17.0: gửi cho cá nhân và nhóm, mỗi lượt một lời gọi', { timeout: 240000 }, async t => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    await w.run(w.zaloTab, 'window.openSocket()')
    // Năm tin liền nhau cho một người rồi năm tin cho một nhóm: trong cùng hội thoại mỗi tin tới trong 5 giây.
    const spent = []
    for (let i = 0; i < 10; i++) {
      const isGroup = i >= 5
      const attempt = crm.press({ threadId: isGroup ? '1001' : PERSON, isGroup, text: `tin số ${i}\ndòng hai` })
      await sendDone(w, attempt)
      assert.equal(attempt.status, 'sent', `lượt ${i}`)
      spent.push(attempt.doneAt - attempt.pressedAt)
    }
    t.diagnostic(`ms mỗi lượt: ${spent}`)
    assert.ok(spent.every((ms, i) => i === 5 || ms <= 5000), `có lượt cùng hội thoại quá 5 giây: ${spent}`)
    // Sang khách khác: theo thứ tự bấm, mỗi lượt nhận cách lượt trước ít nhất 10 giây.
    const others = [PERSON, '555000222', '555000333'].map(threadId => crm.press({ threadId, text: `cho ${threadId}` }))
    for (const attempt of others) await sendDone(w, attempt, 40000)
    const changed = crm.send.attempts.slice(1).map((a, i) => [a, crm.send.attempts[i]]).filter(([a, previous]) => a.threadId !== previous.threadId)
    assert.equal(changed.length, 4)
    for (const [a, previous] of changed) assert.ok(a.claimedAt - previous.claimedAt >= 10000, `${a.threadId}: ${a.claimedAt - previous.claimedAt} ms`)
    assert.ok(others.every(a => a.status === 'sent' && a.doneAt - a.claimedAt <= 5000))
    assert.equal(zalo.sends.length, 13, 'mỗi lượt đúng một lời gọi Zalo')
    zalo.sends.forEach((call, i) => {
      const attempt = crm.send.attempts[i]
      assert.deepEqual([call.threadId, call.isGroup, call.text, call.clientId], [attempt.threadId, attempt.isGroup, attempt.text, attempt.clientId])
    })
    assert.deepEqual(crm.send.results.map(r => [r.outcome, r.msgId]), zalo.sends.map(c => ['sent', c.msgId]))
    assert.equal(new Set(crm.send.claims.map(c => c.nonce)).size, crm.send.claims.length, 'mã dùng một lần không lặp')
    assert.equal(crm.send.maxOpen, 1, 'mỗi lúc một lần hỏi chờ')
    await w.waitFor(async () => (await sendStats(w))['gui_cli-khop'] === 13, 'chưa thấy lại đủ tin')
    assert.deepEqual(await sendStats(w), { gui_ok: 13, 'gui_ma-khop': 13, 'gui_cli-khop': 13 })
    // Zalo trả mã lỗi: báo đúng mã, không kèm chữ hay mã người nhận.
    zalo.sendCode = 114
    const refused = crm.press({ threadId: PERSON, text: 'bị từ chối' })
    await sendDone(w, refused)
    const report = crm.send.results.at(-1)
    assert.deepEqual([report.outcome, report.errorCode], ['zalo-error', 114])
    assert.deepEqual(Object.keys(report).sort(), ['at', 'errorCode', 'nonce', 'outcome'])
    assert.equal((await sendStats(w)).gui_loi_114, 1)
    assert.deepEqual(Object.keys((await w.report()).soDem).filter(key => key.startsWith('gui_')).sort(), ['gui_cli-khop', 'gui_loi_114', 'gui_ma-khop', 'gui_ok'])
    await w.run(w.sw, 'tick().then(()=>1)')
    const beat = crm.log.findLast(r => r.path === 'heartbeat')
    assert.equal(beat.body.extensionVersion, await w.run(w.sw, 'chrome.runtime.getManifest().version'))
  } finally { await w.close() }
})

test('Chromium 1.17.0: đang lấy tin cũ thì tin gửi ngay sau cặp đang chạy, và ngược lại', { timeout: 240000 }, async () => {
  const w = await sendWorld({ counts: { 1001: 120 } })
  try {
    const { crm, zalo } = w
    await spyPage(w)
    zalo.cloudDelay = 6000
    const noOtherBetween = async (attempt, from) => {
      const log = await pageLog(w)
      // Chỗ được thả ngay khi trang trả kết quả, trước khi báo cáo tới CRM.
      const [prepare, fire] = ['prepare', 'fire'].map(type => log.find(e => e.at >= from && e.type === type && e.task === 'send-text'))
      assert.ok(fire.done <= attempt.doneAt)
      assert.deepEqual(log.filter(e => e.task !== 'send-text' && e.at >= prepare.at && e.at < fire.done), [], 'việc khác chen giữa')
    }
    // Chiều ngược: tới giờ lấy tin cũ khi tin đang chờ phản hồi nhận lượt.
    let release
    crm.send.holdClaim = new Promise(resolve => { release = resolve })
    let from = Date.now()
    const first = crm.press({ threadId: PERSON, text: 'trước' })
    await w.waitFor(() => first.status === 'claimed', 'chưa nhận lượt')
    await w.startHistory()
    await w.run(w.sw, 'runActive(); 1')
    await sleep(2000)
    assert.equal(zalo.cloud().length, 0)
    crm.send.holdClaim = null; release()
    await sendDone(w, first)
    assert.equal(first.status, 'sent')
    await noOtherBetween(first, from)
    // Chiều xuôi: tin tới giữa cặp đang chạy.
    await w.waitFor(() => zalo.cloud().length === 1, 'lấy tin cũ không chạy', 90000)
    from = Date.now()
    const second = crm.press({ threadId: PERSON, text: 'sau' })
    await sendDone(w, second, 30000)
    assert.equal(second.status, 'sent')
    const answered = zalo.cloud()[0].at + 6000
    assert.ok(zalo.sends[1].at >= answered - 50, 'gửi khi tin cũ còn đang gọi')
    assert.ok(zalo.sends[1].at - answered <= 4000, `gửi chậm ${zalo.sends[1].at - answered} ms sau cặp đang chạy`)
    await noOtherBetween(second, from)
    assert.ok(crm.send.polls.some(p => p.busy), 'không có lần hỏi báo bận')
    assert.equal(await w.store('activeHalt'), null)
    await w.waitFor(() => zalo.cloud().length === 2, 'tin cũ không chạy tiếp', 90000)
    assert.equal(await w.store('activeHalt'), null)
    assert.equal(crm.send.maxOpen, 1)
  } finally { await w.close() }
})

test('Chromium 1.17.0: bận 60 giây vẫn sẵn sàng, không quá 5 lần hỏi', { timeout: 180000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    const start = Date.now()
    await w.run(w.sw, "pageTurn.acquire('other').then(free => { globalThis.__free = free }); 1")
    await w.waitFor(() => pollsAfter(w, start).some(p => p.busy), 'không hỏi báo bận')
    const attempt = crm.press({ threadId: PERSON, text: 'đợi máy rảnh' })
    await sleep(60000 - (Date.now() - start))
    const polls = pollsAfter(w, start)
    assert.ok(polls.length <= 5, `${polls.length} lần hỏi trong 60 giây`)
    assert.ok(polls.every(p => p.busy))
    const starts = [...polls.map(p => p.at), Date.now()]
    assert.ok(starts.every((at, i) => !i || at - starts[i - 1] < 40000), 'có lúc CRM coi máy là chưa sẵn sàng')
    assert.equal(crm.send.claims.length, 0)
    assert.equal(zalo.sends.length, 0)
    const freed = Date.now()
    await w.run(w.sw, '__free(); 1')
    await sendDone(w, attempt)
    assert.equal(attempt.status, 'sent')
    assert.ok(attempt.doneAt - freed <= 3000, `rảnh rồi mà ${attempt.doneAt - freed} ms mới gửi`)
    assert.equal(crm.send.maxOpen, 1)
  } finally { await w.close() }
})

test('Chromium 1.17.0: phần nền bị tắt ở từng pha', { timeout: 240000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    const phase = async () => (await w.store('chatSendRun'))?.phase
    // preparing: chưa xin nhận, bỏ luôn; lượt vẫn chờ và được gửi ở lần sau.
    await spyPage(w)
    await w.run(w.sw, "__stall = { type: 'prepare', task: 'send-text' }; 1")
    const first = crm.press({ threadId: PERSON, text: 'một' })
    await w.waitFor(async () => await phase() === 'preparing', 'không tới pha preparing')
    await w.restartWorker()
    await sendDone(w, first)
    assert.equal(first.status, 'sent')
    assert.equal(zalo.sends.length, 1)
    assert.deepEqual(crm.send.results.map(r => r.outcome), ['sent'])
    // claiming: CRM đã giao lượt, phản hồi chưa về.
    let release
    crm.send.holdClaim = new Promise(resolve => { release = resolve })
    const second = crm.press({ threadId: PERSON, text: 'hai' })
    await w.waitFor(async () => second.status === 'claimed' && await phase() === 'claiming', 'không tới pha claiming')
    await w.restartWorker()
    crm.send.holdClaim = null; release()
    await sendDone(w, second)
    assert.equal(second.status, 'not-sent')
    assert.equal(crm.send.results.at(-1).reason, 'chua-goi')
    // sending: đã chuyển lệnh sang trang, Zalo chưa trả lời.
    let answer
    zalo.holdSend = new Promise(resolve => { answer = resolve })
    const third = crm.press({ threadId: PERSON, text: 'ba' })
    await w.waitFor(async () => zalo.sends.length === 2 && await phase() === 'sending', 'không tới pha sending')
    await w.restartWorker()
    await sendDone(w, third)
    assert.equal(third.status, 'unknown')
    zalo.holdSend = null; answer()
    await sleep(8000)
    assert.equal(zalo.sends.length, 2, 'thức dậy không gọi Zalo cho lượt cũ')
    assert.deepEqual(crm.send.results.map(r => r.outcome), ['sent', 'not-sent', 'unknown'])
    assert.equal(await w.store('chatSendRun'), null)
    assert.deepEqual(await w.store('chatSendReports'), [])
    assert.deepEqual(await sendStats(w), { gui_ok: 1, 'gui_khong-goi': 1, 'gui_khong-ro': 1 })
  } finally { await w.close() }
})

test('Chromium 1.17.0: mất phản hồi hỏi chờ và mất phản hồi nhận lượt', { timeout: 180000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    crm.send.drop.poll = 1
    const first = crm.press({ threadId: PERSON, text: 'một' })
    await sendDone(w, first)
    assert.equal(crm.send.drop.poll, 0, 'chưa mất phản hồi nào')
    assert.equal(first.status, 'sent')
    assert.equal(zalo.sends.length, 1)
    crm.send.drop.claim = 1
    const second = crm.press({ threadId: PERSON, text: 'hai' })
    await sendDone(w, second)
    assert.equal(second.status, 'not-sent')
    assert.equal(zalo.sends.length, 1, 'mất phản hồi nhận lượt thì không gọi Zalo')
    assert.deepEqual([crm.send.results.at(-1).outcome, crm.send.results.at(-1).reason], ['not-sent', 'chua-goi'])
    assert.equal(crm.send.results.at(-1).nonce, second.nonce)
  } finally { await w.close() }
})

test('Chromium 1.17.0: trang không trả lời ở prepare, ở fire', { timeout: 300000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    await spyPage(w)
    await w.run(w.sw, "__stall = { type: 'prepare', task: 'send-text' }; 1")
    const first = crm.press({ threadId: PERSON, text: 'một' })
    // Lần chuẩn bị thứ hai chỉ có được khi lần đầu hết hạn và chỗ đã thả.
    await w.waitFor(async () => (await pageLog(w)).filter(e => e.type === 'prepare').length >= 2, 'chỗ không được thả', 30000)
    const [a, b] = (await pageLog(w)).filter(e => e.type === 'prepare')
    assert.ok(b.at - a.at >= 6000, `${b.at - a.at} ms`)
    assert.equal(crm.send.claims.length, 0)
    await w.run(w.sw, '__stall = null; 1')
    await sendDone(w, first, 90000)
    assert.equal(first.status, 'sent')
    await w.run(w.sw, "__stall = { type: 'fire', task: 'send-text' }; 1")
    const second = crm.press({ threadId: PERSON, text: 'hai' })
    await sendDone(w, second, 60000)
    assert.equal(second.status, 'unknown', 'trang im lặng sau fire không bao giờ là "chưa gửi"')
    const fired = (await pageLog(w)).filter(e => e.type === 'fire').at(-1)
    assert.ok(second.doneAt - fired.at >= 21500, `${second.doneAt - fired.at} ms`)
    await w.run(w.sw, '__stall = null; 1')
    const third = crm.press({ threadId: PERSON, text: 'ba' })
    await sendDone(w, third)
    assert.equal(third.status, 'sent')
    await w.startHistory()
    await w.waitFor(() => zalo.cloud().length >= 1, 'lấy tin cũ không chạy được', 90000)
    assert.equal(zalo.sends.length, 2)
  } finally { await w.close() }
})

test('Chromium 1.17.0: trang không trả lời fire của tin cũ', { timeout: 180000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm } = w
    await spyPage(w)
    await w.run(w.sw, "__stall = { type: 'fire', task: 'group-history' }; 1")
    await w.startHistory()
    await w.run(w.sw, 'runActive(); 1')
    await w.waitFor(async () => (await pageLog(w)).some(e => e.type === 'fire'), 'tin cũ chưa tới fire', 60000)
    const fired = (await pageLog(w)).find(e => e.type === 'fire')
    const attempt = crm.press({ threadId: PERSON, text: 'đợi tin cũ' })
    await sendDone(w, attempt, 45000)
    assert.equal(attempt.status, 'sent')
    const waited = attempt.doneAt - fired.at
    assert.ok(waited >= 21500 && waited <= 30000, `${waited} ms`)
    await w.waitFor(() => crm.results.some(r => r.outcome === 'unknown'), 'tin cũ treo phải báo không rõ')
  } finally { await w.close() }
})

for (const mode of [
  { name: 'prepare hỏng', set: w => w.run(w.sw, "__answer = { ok: false, phase: 'truoc-phat', reason: 'khong-co-khoa' }; 1"), claims: [0, 0], reports: false },
  { name: 'claim 5xx', set: async w => { w.crm.send.claimStatus = 503 }, claims: [3, 6], reports: true },
  { name: 'claim 409 kèm retryAfterMs', set: async w => { w.crm.send.claimStatus = 409 }, claims: [4, 7], reports: false },
]) {
  test(`Chromium 1.17.0: prepare hỏng hoặc claim 5xx liên tục trong 30 giây — ${mode.name}`, { timeout: 120000 }, async () => {
    const w = await sendWorld()
    try {
      const { crm, zalo } = w
      await spyPage(w)
      await mode.set(w)
      const start = Date.now()
      crm.press({ threadId: PERSON, text: 'mãi không đi' })
      await sleep(30000)
      const polls = pollsAfter(w, start).length, prepares = (await pageLog(w)).length, [min, max] = mode.claims
      assert.ok(polls <= (mode.name.includes('409') ? 7 : 6), `${polls} lần hỏi chờ`)
      assert.ok(prepares >= 3 && prepares <= 7, `${prepares} lần chuẩn bị`)
      assert.ok(crm.send.claims.length >= min && crm.send.claims.length <= max, `${crm.send.claims.length} lần xin nhận`)
      assert.equal(crm.send.results.length > 0, mode.reports)
      assert.ok(crm.send.results.every(r => r.outcome === 'not-sent' && r.reason === 'chua-goi'))
      assert.equal(zalo.sends.length, 0)
    } finally { await w.close() }
  })
}

test('Chromium 1.17.0: đóng tab, hai tab, phiên bị ngắt thì thôi hỏi chờ', { timeout: 420000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm } = w
    const quiet = async (from, name) => {
      await sleep(45000)
      assert.deepEqual(pollsAfter(w, from + 1500).map(p => p.at - from), [], name)
    }
    const resumes = async (from, name) => w.waitFor(() => pollsAfter(w, from).length > 0, name, 80000)
    const zaloTarget = async () => (await w.call('Target.getTargets')).result.targetInfos.find(x => x.type === 'page' && x.url.startsWith(`http://127.0.0.1:${w.zalo.port}/`))
    let at = Date.now()
    await w.closeTab((await zaloTarget()).targetId)
    await quiet(at, 'đóng tab rồi mà vẫn hỏi')
    at = Date.now()
    w.zaloTab = await w.attach(await w.openZaloTab())
    await resumes(at, 'mở lại tab mà không hỏi')
    at = Date.now()
    const extra = await w.openZaloTab()
    await quiet(at, 'hai tab mà vẫn hỏi')
    at = Date.now()
    await w.closeTab(extra)
    await resumes(at, 'đóng bớt tab mà không hỏi')
    await w.run(w.zaloTab, 'window.openSocket()')
    await sleep(2000)
    at = Date.now()
    for (const socket of w.zalo.sockets) socket.write(Buffer.from([0x88, 2, 0x0b, 0xb8])) // đóng với mã 3000
    await quiet(at, 'phiên bị ngắt mà vẫn hỏi')
    at = Date.now()
    await w.run(w.zaloTab, 'location.reload(); 1')
    await resumes(at, 'tải lại trang mà không hỏi')
    assert.equal(crm.send.maxOpen, 1)
  } finally { await w.close() }
})

test('Chromium 1.17.0: mở tab Zalo thứ hai hoặc đổi tài khoản sau khi nhận lượt', { timeout: 180000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    await spyPage(w)
    let extra
    for (const change of [
      async () => { extra = await w.openZaloTab() },
      async () => { await w.run(w.zaloTab, "window.pushProfile('other-uid', 'Tài khoản khác'); 1") },
    ]) {
      let release
      crm.send.holdClaim = new Promise(resolve => { release = resolve })
      const attempt = crm.press({ threadId: PERSON, text: 'không được đi' })
      await w.waitFor(() => attempt.status === 'claimed', 'chưa nhận lượt', 40000)
      await change()
      await sleep(2000)
      crm.send.holdClaim = null; release()
      await sendDone(w, attempt)
      assert.equal(attempt.status, 'not-sent')
      assert.equal(crm.send.results.at(-1).reason, 'chua-goi')
      if (extra) { await w.closeTab(extra); extra = null; await sleep(3000) }
    }
    assert.equal(zalo.sends.length, 0)
    assert.equal((await pageLog(w)).some(e => e.type === 'fire'), false, 'phần nền không được chuyển lệnh sang trang')
    assert.equal((await sendStats(w))['gui_khong-goi'], 2)
  } finally { await w.close() }
})

test('Chromium 1.17.0: dừng an toàn chung bật vẫn gửi được tin', { timeout: 120000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    crm.setHalt('my-work-uid', 'khong-ro-ket-qua')
    await w.waitFor(async () => { await w.run(w.sw, 'runActive().then(()=>1)'); return !!await w.store('activeHalt') }, 'không học được dừng an toàn', 30000)
    const attempt = crm.press({ threadId: PERSON, text: 'vẫn gửi' })
    await sendDone(w, attempt)
    assert.equal(attempt.status, 'sent')
    assert.equal(zalo.sends.length, 1)
    assert.ok(await w.store('activeHalt'))
  } finally { await w.close() }
})

test('Chromium 1.17.0: kho của tiện ích không có chữ hay mã người nhận', { timeout: 120000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    const secrets = ['NOI-DUNG-GUI-BI-MAT', '55500099988877']
    const everything = () => w.run(w.popup, `(async () => {
      const out = [await chrome.storage.local.get(null), await chrome.storage.session.get(null)]
      for (const { name } of await indexedDB.databases()) {
        const db = await new Promise((res, rej) => { const q = indexedDB.open(name); q.onsuccess = () => res(q.result); q.onerror = () => rej(q.error) })
        for (const store of db.objectStoreNames) out.push(await new Promise((res, rej) => { const q = db.transaction(store).objectStore(store).getAll(); q.onsuccess = () => res(q.result); q.onerror = () => rej(q.error) }))
        db.close()
      }
      return JSON.stringify(out)
    })()`)
    const clean = async when => {
      const text = await everything() + JSON.stringify(await w.report())
      for (const secret of secrets) assert.equal(text.includes(secret), false, `${secret} nằm trong kho ${when}`)
    }
    let answer
    zalo.holdSend = new Promise(resolve => { answer = resolve })
    const attempt = crm.press({ threadId: secrets[1], text: secrets[0] })
    await w.waitFor(async () => zalo.sends.length === 1 && (await w.store('chatSendRun'))?.phase === 'sending', 'chưa tới Zalo')
    await clean('lúc đang gửi')
    zalo.holdSend = null; answer()
    await sendDone(w, attempt)
    assert.equal(attempt.status, 'sent')
    await clean('sau khi gửi')
    // Cổng danh sách ẩn đóng đúng lúc tin được thấy lại: sự kiện thô bị giữ trong storage.session, không được mang cliMsgId.
    await w.run(w.zaloTab, 'window.openSocket()')
    await sleep(2000)
    zalo.holdSend = new Promise(resolve => { answer = resolve })
    const held = crm.press({ threadId: PERSON, text: 'bị giữ' })
    await w.waitFor(() => zalo.sends.length === 2, 'chưa tới Zalo', 30000)
    await w.run(w.popup, 'chrome.storage.session.set({ hiddenTabs: {}, hiddenDocs: {} }).then(() => 1)')
    zalo.holdSend = null; answer()
    await sendDone(w, held)
    await w.waitFor(async () => (await w.allSession()).includes(zalo.sends[1].msgId), 'tin thấy lại không bị giữ')
    const session = await w.allSession()
    assert.equal(session.includes('cliMsgId') || session.includes(held.clientId), false, 'cliMsgId nằm trong storage.session')
  } finally { await w.close() }
})

// ── 1.17.1: bấm vào khung hội thoại, gõ phím hay quay lại tab không được bỏ khách đang chọn; đổi chat thật thì phải bỏ ──
const NAMED = [['100001', 'Khách An'], ['100002', 'Khách Bình'], ['100003', 'Khách Chi'], ['100004', 'Khách Ẩn']]
/** Khung bên phải danh sách: thanh tên chat ở trên, vùng tin có cuộn (tên người gửi nằm trong đó), ô soạn ở dưới. */
const chatPane = (w, session) => w.run(session, `(() => {
  const pane = document.createElement('div'); pane.id = 'pane-test'; pane.style.cssText = 'position:fixed;left:300px;top:0;width:480px;height:500px;z-index:9;background:#fff'
  pane.innerHTML = '<div style="height:60px"><div id="pane-title" style="height:24px"></div></div>' +
    '<div id="pane-messages" style="height:300px;overflow-y:scroll"><div id="pane-sender" style="height:20px"></div><div style="height:900px">nội dung tin</div></div>' +
    '<div id="pane-composer" contenteditable="true" style="height:60px"></div>'
  document.body.append(pane); return 1
})()`)
const paneText = (w, session, title, sender = '') => w.run(session, `document.querySelector('#pane-title').textContent = ${JSON.stringify(title)}; document.querySelector('#pane-sender').textContent = ${JSON.stringify(sender)}; 1`)
const clickAt = async (w, session, x, y) => {
  for (const type of ['mousePressed', 'mouseReleased']) await w.call('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount: 1 }, session)
}
const pressC = async (w, session) => {
  for (const type of ['rawKeyDown', 'keyUp']) await w.call('Input.dispatchKeyEvent', { type, key: 'c', code: 'KeyC', windowsVirtualKeyCode: 67 }, session)
}
const openWorld = async w => {
  const { session, id, page } = await reopened(w)
  await w.run(w.sw, `chrome.tabs.update(${id}, { active: true }).then(() => 1)`) // tab nền bị Chrome giãn nhịp kiểm tên
  await chatRows(w, session, NAMED); await chatPane(w, session); await paneText(w, session, '')
  await w.waitFor(async () => await w.run(w.sw, `hiddenReady(${id}, ${JSON.stringify(w.zalo.uid)})`), 'tab mới chưa báo danh sách ẩn', 20000)
  await w.waitFor(async () => (await tileText(w, page)).includes('Bấm một chat trong Zalo'), async () => `ô khách phải chỉ cách mở: ${await tileText(w, page)}`)
  const current = () => w.run(w.sw, `chrome.storage.session.get('openChats').then(x => x.openChats?.[${id}]?.threadId || null)`)
  const open = async (chat, title) => {
    await clickRow(w, session, chat); await paneText(w, session, title)
    await w.waitFor(async () => (await current()) === chat, `bấm hàng ${chat} mà không mở`)
  }
  const cleared = why => w.waitFor(async () => (await current()) === null, why, 6000)
  return { session, id, page, current, open, cleared }
}

test('Chromium 1.17.1: bấm khung hội thoại, gõ phím ngoài ô soạn, quay lại tab vẫn giữ khách đang chọn', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session, id, page, current, open } = await openWorld(w)
    await open('100001', 'Khách An')
    const kept = async what => {
      await sleep(2500)
      assert.equal(await current(), '100001', `${what} làm mất khách đang chọn`)
      assert.ok(!(await tileText(w, page)).includes('Bấm một chat trong Zalo'), `${what} làm khoá ô khách`)
    }
    await clickAt(w, session, 500, 200); await kept('bấm vùng tin')
    await clickAt(w, session, 500, 30); await kept('bấm thanh tên')
    await clickAt(w, session, 500, 390); await kept('bấm ô soạn')
    await w.run(session, `document.activeElement?.blur?.(); 1`)
    await pressC(w, session); await kept('gõ phím ngoài ô soạn')
    const other = await w.run(w.sw, `chrome.tabs.create({ url: 'about:blank' }).then(t => t.id)`)
    await sleep(500)
    await w.run(w.sw, `chrome.tabs.update(${id}, { active: true }).then(() => chrome.tabs.remove(${other})).then(() => 1)`)
    await kept('quay lại tab')
  } finally { await w.close() }
})

test('Chromium 1.17.1: chat trên màn hình đổi hoặc không chắc thì bỏ khách đang chọn', { timeout: 180000 }, async () => {
  const w = await createWorld()
  try {
    const { session, open, cleared } = await openWorld(w)
    assert.equal(await w.run(session, 'document.visibilityState'), 'visible')
    await open('100001', 'Khách An'); await sleep(700)
    await paneText(w, session, 'Khách Bình')
    await cleared('chat đổi mà không qua danh sách, bảng vẫn giữ khách cũ')
    // Tên khách cũ còn trong vùng tin (vd người gửi trong nhóm) không được tính là chat đang mở.
    await open('100001', 'Khách An'); await sleep(1500)
    await paneText(w, session, 'Nhóm khác', 'Khách An'); await clickAt(w, session, 500, 200)
    await cleared('tên nằm trong vùng tin bị nhầm là tên chat đang mở')
    // Chat ngắn: vùng tin chưa có gì để cuộn vẫn là vùng tin.
    await open('100001', 'Khách An'); await sleep(1500)
    await w.run(session, `document.querySelector('#pane-messages').lastElementChild.style.height = '20px'; 1`)
    assert.equal(await w.run(session, `(e => e.scrollHeight <= e.clientHeight)(document.querySelector('#pane-messages'))`), true)
    await paneText(w, session, 'Nhóm khác', 'Khách An')
    await cleared('chat ngắn: tên người gửi bị nhầm là tên chat đang mở')
    // Bấm trong cột danh sách mà không trúng chat đã biết: có thể vừa mở chat khác trùng tên.
    await open('100001', 'Khách An'); await sleep(1500)
    await clickAt(w, session, 100, 300)
    await cleared('bấm cột danh sách ngoài hàng chat mà vẫn giữ khách')
    // Không thấy tên chat ở đâu: không đủ chắc để giữ.
    await open('100001', ''); await sleep(1800); await clickAt(w, session, 500, 200)
    await cleared('không thấy tên chat mà vẫn giữ khách')
  } finally { await w.close() }
})

// ── 1.18.0: gửi ảnh từ CRM ──────────────────────────────────────────────────
test('Chromium 1.18.0: gửi ảnh, ảnh tới Zalo nguyên từng byte và mỗi lượt một lời gọi gửi', { timeout: 240000 }, async t => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    const digest = bytes => createHash('sha256').update(bytes).digest('hex')
    const big = { bytes: randomBytes(7 * 1024 * 1024 + 13), extension: 'jpg', width: 4000, height: 3000 }
    const small = { bytes: randomBytes(900), extension: 'png', width: 20, height: 10 }
    const caption = 'CHU-KEM-ANH\ndòng hai 😊'
    // Trong lúc đang tải lên: chưa gọi gửi, kho của tiện ích không có ảnh hay chữ kèm.
    let go
    zalo.holdUpload = new Promise(resolve => { go = resolve })
    const first = crm.press({ threadId: PERSON, text: caption, photo: big })
    await w.waitFor(() => zalo.uploads.length === 1, 'chưa tải ảnh lên', 30000)
    const stored = await w.run(w.sw, 'chrome.storage.local.get(null).then(all => JSON.stringify(all))')
    assert.ok(!stored.includes('CHU-KEM-ANH') && !stored.includes(big.bytes.subarray(0, 60).toString('base64')) && !stored.includes(PERSON))
    assert.equal(zalo.sends.length, 0)
    zalo.holdUpload = null; go()
    await sendDone(w, first, 60000)
    const group = crm.press({ threadId: '1001', isGroup: true, text: '', photo: small })
    const after = crm.press({ threadId: '1001', isGroup: true, text: 'chữ sau ảnh' })
    await sendDone(w, group, 60000); await sendDone(w, after, 60000)
    t.diagnostic(`ms từ lúc nhận lượt: ảnh 7 MB ${first.doneAt - first.claimedAt}, ảnh nhỏ ${group.doneAt - group.claimedAt}`)
    assert.deepEqual([first.status, group.status, after.status], ['sent', 'sent', 'sent'])

    const personal = zalo.uploads.filter(u => !u.isGroup), grouped = zalo.uploads.filter(u => u.isGroup)
    assert.deepEqual(personal.map(u => [u.type, u.threadId, u.params.chunkId, u.params.totalChunk, u.params.totalSize]), [1, 2, 3].map(n => ['2', PERSON, n, 3, big.bytes.length]))
    assert.equal(digest(Buffer.concat(personal.map(u => u.bytes))), digest(big.bytes), 'ảnh lớn phải nguyên vẹn')
    assert.deepEqual(grouped.map(u => [u.type, u.threadId, u.params.fileName, digest(u.bytes)]), [['11', '1001', 'image.png', digest(small.bytes)]])
    for (const call of zalo.uploads) assert.match(call.head, /name="chunkContent"; filename="image\.(jpg|png)"/)

    assert.deepEqual(zalo.sends.map(c => [!!c.photo, c.threadId, c.isGroup, c.text]), [[true, PERSON, false, caption], [true, '1001', true, ''], [false, '1001', true, 'chữ sau ảnh']])
    assert.deepEqual(zalo.sends.map(c => c.clientId), crm.send.attempts.map(a => a.clientId))
    assert.ok(personal.every(u => u.at < zalo.sends[0].at))
    assert.equal(crm.send.images.length, 2, 'mỗi lượt ảnh tải từ CRM một lần, lượt chữ không tải')
    const [photoReport, , textReport] = crm.send.results
    assert.match(photoReport.photoUrl, /^https:\/\/photo\.zadn\.vn\/n\//); assert.match(photoReport.thumbUrl, /^https:\/\/photo\.zadn\.vn\/t\//)
    assert.ok(!('photoUrl' in textReport))
    assert.equal((await sendStats(w)).gui_ok, 3)
    const technical = JSON.stringify(await w.report())
    for (const secret of ['CHU-KEM-ANH', 'photo.zadn.vn', PERSON]) assert.ok(!technical.includes(secret), `báo cáo kỹ thuật có ${secret}`)
  } finally { await w.close() }
})

test('Chromium 1.18.0: tải ảnh hỏng hoặc phần nền bị tắt giữa lúc tải thì chưa gửi gì cho khách', { timeout: 240000 }, async () => {
  const w = await sendWorld()
  try {
    const { crm, zalo } = w
    const photo = { bytes: randomBytes(5000), extension: 'webp', width: 30, height: 30 }
    zalo.uploadCode = 114
    const refused = crm.press({ threadId: PERSON, text: 'một', photo })
    await sendDone(w, refused, 60000)
    assert.deepEqual([refused.status, crm.send.results.at(-1).reason], ['not-sent', 'loi-tai-anh'])
    assert.equal((await sendStats(w))['gui_anh-loi_114'], 1)
    assert.equal(zalo.sends.length, 0)
    zalo.uploadCode = 0
    // Phần nền bị tắt khi trang còn đang tải ảnh lên: thức dậy báo "chưa gửi"; trang tải xong cũng không tự gửi.
    let go
    zalo.holdUpload = new Promise(resolve => { go = resolve })
    const cut = crm.press({ threadId: PERSON, text: 'hai', photo })
    await w.waitFor(() => zalo.uploads.length === 2, 'chưa tải ảnh lên', 30000)
    await w.restartWorker()
    await sendDone(w, cut, 60000)
    assert.deepEqual([cut.status, crm.send.results.at(-1).reason], ['not-sent', 'chua-goi'])
    zalo.holdUpload = null; go()
    await sleep(6000)
    assert.equal(zalo.sends.length, 0)
    // Lời gọi gửi đã đi mà phần nền bị tắt: "không rõ", không gửi lại.
    let answer
    zalo.holdSend = new Promise(resolve => { answer = resolve })
    const unclear = crm.press({ threadId: PERSON, text: 'ba', photo })
    await w.waitFor(() => zalo.sends.length === 1, 'chưa gọi gửi', 60000)
    await w.restartWorker()
    await sendDone(w, unclear, 60000)
    assert.equal(unclear.status, 'unknown')
    zalo.holdSend = null; answer()
    // Lượt sau vẫn gửi được bình thường.
    const text = crm.press({ threadId: PERSON, text: 'bốn' })
    await sendDone(w, text, 60000)
    assert.equal(text.status, 'sent')
    assert.deepEqual(zalo.sends.map(c => [!!c.photo, c.text]), [[true, 'ba'], [false, 'bốn']])
  } finally { await w.close() }
})

// ── 1.19.0: đưa bạn bè Zalo lên CRM ─────────────────────────────────────────
const UID19 = 'my-work-uid'
const ANH19 = 'https://s120-ava-talk.zadn.vn/a/b/c/1/120/p.jpg'
const LEAKS19 = /BAN-MAU|zadn\.vn|84900000099/
const friendPuts = w => w.crm.log.filter(row => row.path === 'people/friends')
const reads = w => w.zalo.requests.filter(row => row.kind === 'contacts')
const tick19 = w => w.run(w.sw, 'tick().then(()=>1)')
/**
 * Bỏ khoảng cách giữa hai lời gọi phía phần nền rồi cho chạy một vòng. Trang Zalo vẫn giữ khoảng cách thật 15 giây và trả 'qua-som'
 * (hẹn lại một phút): bỏ luôn mốc ngắn đó; mốc dài (1 giờ, hết lượt) thì giữ nguyên.
 */
const hurry19 = async (w, wait = true) => { // wait = false: lượt đang bị giữ giữa chừng thì không đợi nó xong
  const contacts = await w.store('contacts')
  if (contacts?.retryAt && contacts.retryAt < Date.now() + 120000) await w.setStore({ contacts: { ...contacts, retryAt: 0 } })
  await w.run(w.popup, "chrome.storage.local.remove(['nextActiveAt','friendPace','callLog']).then(()=>1)")
  await w.run(w.sw, wait ? 'runActive().then(()=>1)' : 'runActive(); 1')
}
/** Chờ, vừa chờ vừa thúc lượt chủ động. */
const drive19 = (w, done, message, timeout = 60000) => w.waitFor(async () => { if (await done()) return true; await hurry19(w); return done() }, message, timeout)
const spy19 = w => w.run(w.zaloTab, "window.__ev=[]; window.__cmd=[]; document.addEventListener('crm-zalo-event', e => window.__ev.push(e.detail)); document.addEventListener('crm-zalo-command', e => window.__cmd.push(e.detail)); 1")
const pageLog19 = async (w, name) => JSON.parse(await w.run(w.zaloTab, `JSON.stringify(window.${name})`)).map(JSON.parse)
/** Trang Zalo "đã tải sẵn" ảnh của vài người. */
const knownPhotos19 = (w, ids) => w.run(w.zaloTab, `JSON.parse(${JSON.stringify(JSON.stringify({ data: ids.map(userId => ({ userId, avatar: ANH19 })) }))}); 1`)
let sequence19 = 0
/** Một tin nhóm của `from`; trả mã tin. */
const push19 = async (w, from = '9001') => {
  const msgId = String(880000000000 + ++sequence19)
  await w.run(w.zaloTab, `window.pushGroupMsgs(${JSON.stringify([{ msgId, uidFrom: from, idTo: '1001', dName: 'Thành viên', ts: String(Date.now()), msgType: 'webchat', content: 'xin chào' }])}); 1`)
  return msgId
}
const sentTo19 = async (w, msgId) => {
  await w.waitFor(() => w.crm.accepted.some(row => row.messageId === msgId), `tin ${msgId} chưa tới CRM`, 30000)
  return w.crm.accepted.find(row => row.messageId === msgId)
}
const noPhoto19 = row => assert.ok(!('senderAvatar' in row) && !('peopleVersion' in row), `tin còn ảnh: ${JSON.stringify(row)}`)
const peopleWorld = async ({ contacts = ['9001', '9002'], enabled = true, prepare } = {}) => {
  const w = await createWorld()
  w.crm.contactList = true; w.crm.people.enabled = enabled
  w.zalo.groupNames = { 1001: 'Nhóm 1001' }; w.zalo.groups['1001'] = makeGroupHistory('1001', 3)
  w.zalo.contacts = contacts
  for (const id of contacts) { w.zalo.friendNames[id] = `BAN-MAU-${id}`; w.zalo.photos[id] = ANH19 }
  prepare?.(w)
  try {
    await w.launch(); await w.pair(); await w.touchGroups(['1001'])
    await w.waitFor(async () => (await w.state()).chats.some(chat => chat.selected) && w.crm.channel(UID19).chats.length === 1, 'nhóm chưa được chọn')
    await spy19(w)
    await drive19(w, async () => reads(w).length >= 1 && !(await w.store('activeRun')), 'chưa đọc danh sách lần đầu')
    await tick19(w)
  } catch (error) { await w.close(); throw error }
  return w
}
const toggle19 = async (w, on) => sendOwn(w, { type: 'people-share', uid: UID19, on, version: (await w.state()).people.version })
/** Bấm đồng ý và đợi CRM nhận danh sách. */
const agree19 = async w => {
  const before = w.crm.people.lists.length
  assert.deepEqual(await toggle19(w, true), { ok: true })
  await drive19(w, () => w.crm.people.lists.length > before, 'CRM chưa nhận danh sách')
  await w.waitFor(async () => !(await w.state()).people.sending && !(await w.store('peopleWait')), 'danh sách chưa chốt')
}
const lastShare19 = async w => (await pageLog19(w, '__cmd')).filter(command => command.kind === 'people-share').at(-1)
const stored19 = async w => await w.allStorage() + await w.allSession()

test('Chromium 1.19 chưa trả lời: không tên, ảnh nào rời trang; tin vẫn tới CRM (AC1)', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    assert.deepEqual([(await w.state()).people.choice, (await w.state()).people.version], ['chua-tra-loi', 0])
    await knownPhotos19(w, ['9001'])
    assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
    await drive19(w, async () => reads(w).length >= 2 && !(await w.store('activeRun')), 'chưa đọc lại danh sách')
    // Script trong tab tự dựng tin kèm ảnh: phần nền bỏ ảnh.
    const forged = String(880000000999)
    await w.run(w.zaloTab, `document.dispatchEvent(new CustomEvent('crm-zalo-event', { detail: JSON.stringify({ kind: 'messages', source: 'x', uid: '${UID19}', messages: [{ messageId: '${forged}', threadId: '1001', isGroup: true, senderId: '9001', content: 'x', sentAt: Date.now(), type: 'text', senderAvatar: '${ANH19}', peopleVersion: 0 }] }) })); 1`)
    noPhoto19(await sentTo19(w, await push19(w)))
    const events = (await pageLog19(w, '__ev')).filter(event => event.source !== 'x')
    assert.doesNotMatch(JSON.stringify(events), LEAKS19)
    for (const command of (await pageLog19(w, '__cmd')).filter(c => c.kind === 'people-share')) assert.equal(command.version, null)
    assert.doesNotMatch(JSON.stringify(w.crm.log), LEAKS19)
    assert.equal(friendPuts(w).length, 0)
    assert.equal(await w.store('peopleWait'), null)
  } finally { await w.close() }
})

test('Chromium 1.19 đồng ý: CRM nhận đủ mã, tên, ảnh; số điện thoại không ở biên nào; không gì của bạn bè nằm trong storage (AC3)', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    await agree19(w)
    assert.deepEqual(w.crm.people.lists[0].people, ['9001', '9002'].map(id => ({ id, name: `BAN-MAU-${id}`, avatar: ANH19 })))
    assert.equal(w.crm.people.lists[0].version, 1)
    const row = await sentTo19(w, await push19(w))
    assert.deepEqual([row.senderAvatar, row.peopleVersion], [ANH19, 1])
    assert.doesNotMatch(JSON.stringify([await pageLog19(w, '__ev'), w.crm.log]), /84900000099/)
    assert.doesNotMatch(await stored19(w), LEAKS19)
    const people = (await w.state()).people
    assert.deepEqual({ ...people, at: people.at > 0 }, { choice: 'dong-y', version: 1, pendingOff: false, count: 2, at: true, cut: false, error: '', sending: false })
    const report = await w.report()
    assert.deepEqual(report.chiaSe, { luaChon: 'dong-y', choTat: false, coTen: 2, coAnh: 2, loi: '' })
    assert.doesNotMatch(JSON.stringify(report), LEAKS19)
  } finally { await w.close() }
})

test('Chromium 1.19 phiên bản đổi ở máy khác khi tin có ảnh đang đợi: ảnh cũ không tới CRM, sau nhịp kế trang ngừng kèm ảnh (AC4, AC6d)', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    await agree19(w)
    w.crm.failMessages = 503
    const queued = await push19(w)
    await w.waitFor(async () => (await w.idb('queue')).some(row => row.messageId === queued && row.senderAvatar), 'tin chưa vào hàng đợi')
    w.crm.setShare(UID19, false)
    w.crm.failMessages = 0
    await w.setStore({ retryAt: 0, failures: 0 })
    await tick19(w)
    assert.equal((await w.state()).people.choice, 'tu-choi')
    noPhoto19(await sentTo19(w, queued))
    assert.equal((await lastShare19(w)).version, null)
    const before = (await pageLog19(w, '__ev')).length
    noPhoto19(await sentTo19(w, await push19(w)))
    assert.doesNotMatch(JSON.stringify((await pageLog19(w, '__ev')).slice(before)), /senderAvatar/)
    // Bật lại ở máy khác (phiên bản mới): máy này tự xin đọc lại danh sách.
    const lists = w.crm.people.lists.length
    w.crm.setShare(UID19, true)
    await tick19(w)
    await drive19(w, () => w.crm.people.lists.length > lists, 'chưa gửi danh sách của phiên bản mới')
    assert.equal(w.crm.people.lists.at(-1).version, 3)
  } finally { await w.close() }
})

test('Chromium 1.19 người thuộc chat ẩn: không có trong danh sách, nhắn trong nhóm thường thì không kèm ảnh (AC5)', { timeout: 150000 }, async () => {
  const w = await peopleWorld({ prepare: world => { world.zalo.hiddenPeople = ['9002'] } })
  try {
    await knownPhotos19(w, ['9001', '9002'])
    await agree19(w)
    assert.deepEqual(w.crm.people.lists[0].people.map(row => row.id), ['9001'])
    noPhoto19(await sentTo19(w, await push19(w, '9002')))
    assert.equal((await sentTo19(w, await push19(w, '9001'))).senderAvatar, ANH19)
    assert.doesNotMatch(JSON.stringify(w.crm.log), /BAN-MAU-9002/)
  } finally { await w.close() }
})

test('Chromium 1.19 tắt khi CRM không trả lời rồi phần nền chạy lại: không gửi gì khi chờ, sau đó đúng một tu-choi (AC6)', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    await agree19(w)
    w.crm.people.failShare = 'drop'
    assert.deepEqual(await toggle19(w, false), { ok: false, reason: 'loi-crm' })
    assert.equal((await w.state()).people.pendingOff, true)
    assert.equal((await lastShare19(w)).version, null)
    assert.deepEqual(await toggle19(w, true), { ok: false, reason: 'loi-crm' }, 'đang chờ tắt thì không bật được')
    const puts = friendPuts(w).length
    noPhoto19(await sentTo19(w, await push19(w)))
    await w.restartWorker()
    await tick19(w)
    noPhoto19(await sentTo19(w, await push19(w)))
    assert.equal(friendPuts(w).length, puts)
    assert.equal((await w.state()).people.pendingOff, true)
    w.crm.people.failShare = 0
    await tick19(w)
    const channel = w.crm.channel(UID19)
    assert.deepEqual([channel.share, channel.friends], [{ choice: 'tu-choi', version: 2 }, []])
    assert.deepEqual(w.crm.people.audit.map(row => row.action), ['on', 'off'])
    const { choice, pendingOff, count } = (await w.state()).people
    assert.deepEqual([choice, pendingOff, count, await w.store('peopleOff')], ['tu-choi', false, 0, {}])
  } finally { await w.close() }
})

test('Chromium 1.19 phản hồi bật tới sau khi đã tắt: không bật lại', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    let release
    w.crm.people.holdShare = new Promise(resolve => { release = resolve })
    const on = toggle19(w, true)
    await w.waitFor(() => w.crm.channel(UID19).share.version === 1, 'CRM chưa nhận lệnh bật')
    w.crm.people.holdShare = null
    assert.deepEqual(await sendOwn(w, { type: 'people-share', uid: UID19, on: false, version: 0 }), { ok: true })
    release()
    assert.deepEqual(await on, { ok: false, reason: 'da-doi' })
    noPhoto19(await sentTo19(w, await push19(w)))
    assert.deepEqual([(await w.state()).people.choice, (await w.state()).people.version], ['tu-choi', 2])
    assert.equal((await lastShare19(w)).version, null)
    assert.equal(friendPuts(w).length, 0)
  } finally { await w.close() }
})

test('Chromium 1.19 5.001 bạn khi đang có tin chờ: CRM nhận 5.000, tin không mất (AC8b)', { timeout: 200000 }, async () => {
  const ids = Array.from({ length: 5001 }, (_, i) => String(100000 + i))
  const photo = `https://s120-ava-talk.zadn.vn/a/${'p'.repeat(500 - 'https://s120-ava-talk.zadn.vn/a/.jpg'.length)}.jpg`
  const w = await peopleWorld({ contacts: ids, prepare: world => { for (const id of ids) { world.zalo.friendNames[id] = 'BAN-MAU-'.padEnd(200, 'x'); world.zalo.photos[id] = photo } } })
  try {
    w.crm.failMessages = 503
    const queued = [await push19(w), await push19(w)]
    await w.waitFor(async () => (await w.idb('queue')).filter(row => queued.includes(row.messageId)).length === 2, 'tin chưa vào hàng đợi')
    await agree19(w)
    const [list] = w.crm.people.lists
    assert.deepEqual([list.people.length, (await w.state()).people.cut, (await w.state()).people.count], [5000, true, 5000])
    assert.equal(photo.length, 500)
    assert.ok(list.people.every(person => person.name.length === 200 && person.avatar === photo), 'tên hay ảnh dài tối đa không tới đủ')
    w.crm.failMessages = 0
    // Gửi hỏng nhiều lần thì dòng bị hoãn cả phút: đặt lại hạn để bài test không phải đợi.
    await w.idbPut('queue', (await w.idb('queue')).map(row => ({ ...row, nextAttempt: 0 })))
    await w.setStore({ retryAt: 0, failures: 0 })
    await tick19(w)
    for (const msgId of queued) await sentTo19(w, msgId)
    assert.equal((await w.state()).dropped, 0)
  } finally { await w.close() }
})

test('Chromium 1.19 A tắt khi mất mạng rồi ngắt, ghép B rồi tắt B, ghép lại A: CRM nhận lệnh tắt của A', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    const { zalo, crm } = w
    await agree19(w)
    crm.people.failShare = 'drop'
    assert.equal((await toggle19(w, false)).reason, 'loi-crm')
    await sendOwn(w, { type: 'disconnect' })
    const keyA = `http://127.0.0.1:${crm.port} ${UID19}`
    assert.deepEqual(Object.keys(await w.store('peopleOff')), [keyA])
    for (const key of ['peopleShare', 'peopleSent', 'peopleWait']) assert.equal(await w.store(key), null, key)
    const switchTo = async (uid, name) => {
      zalo.uid = uid; zalo.name = name
      await w.run(w.zaloTab, `window.pushProfile('${uid}', '${name}'); window.pushHidden([]); 1`)
      await w.waitFor(async () => (await w.state()).accountName === name, `chưa thấy ${name}`)
      await w.pair(name)
    }
    crm.people.failShare = 0
    crm.setShare('uid-b', true)
    await switchTo('uid-b', 'Tài khoản B')
    await w.waitFor(async () => { await tick19(w); return !!(await w.state()).people }, 'chưa biết lựa chọn của B')
    assert.deepEqual(await sendOwn(w, { type: 'people-share', uid: 'uid-b', on: false, version: 1 }), { ok: true })
    assert.deepEqual(Object.keys(await w.store('peopleOff')), [keyA], 'xác nhận của B không xoá lần tắt của A')
    assert.equal(crm.channel(UID19).share.choice, 'dong-y')
    await w.restartWorker()
    await sendOwn(w, { type: 'disconnect' })
    await switchTo(UID19, 'Tài khoản công việc')
    await w.waitFor(async () => { await tick19(w); return crm.channel(UID19).share.choice === 'tu-choi' }, 'CRM chưa nhận lệnh tắt của A')
    assert.deepEqual([crm.channel(UID19).friends, await w.store('peopleOff')], [[], {}])
  } finally { await w.close() }
})

for (const mode of [
  { name: 'bấm Ngắt', end: w => sendOwn(w, { type: 'disconnect' }) },
  { name: 'CRM thu hồi máy (401)', end: async w => { w.crm.revoke([...w.crm.tokens.keys()][0]); await tick19(w); await w.waitFor(async () => !(await w.state()).connected, 'chưa mất liên kết') } },
  { name: 'bấm Ngắt khi bàn giao treo và trang báo lại tài khoản', hang: true },
]) {
  test(`Chromium 1.19 giữ nguyên tab, ${mode.name}: tin nhóm sau đó không kèm ảnh`, { timeout: 150000 }, async () => {
    const w = await peopleWorld()
    try {
      await knownPhotos19(w, ['9001'])
      await agree19(w)
      let release = () => {}, ending
      if (mode.hang) {
        const link = Object.keys(await w.store('handoffs'))[0]
        w.crm.holdHandoff = new Promise(resolve => { release = resolve })
        await w.setStore({ handoffs: { [link]: { hadLegacy: false, haltReason: null, done: false } } })
        const calls = () => w.crm.log.filter(row => row.path === 'active-calls/handoff').length
        const before = calls()
        ending = sendOwn(w, { type: 'disconnect' })
        await w.waitFor(() => calls() > before, 'chưa gọi bàn giao')
        await w.run(w.zaloTab, `window.pushProfile('${UID19}', 'Tài khoản công việc'); 1`)
        await sleep(500)
      } else await mode.end(w)
      const before = (await pageLog19(w, '__ev')).length
      await w.waitFor(async () => (await lastShare19(w)).version === null, 'trang chưa được báo ngừng')
      await push19(w)
      await w.waitFor(async () => (await pageLog19(w, '__ev')).slice(before).some(event => event.kind === 'messages'), 'trang chưa phát tin')
      assert.doesNotMatch(JSON.stringify((await pageLog19(w, '__ev')).slice(before)), /senderAvatar|BAN-MAU/)
      release(); await ending
    } finally { await w.close() }
  })
}

/** Sau khi danh sách bị mất: đúng một lần đọc lại, không sớm hơn 1 giờ. */
const readAgain19 = async (w, since) => {
  const count = reads(w).length
  await w.waitFor(async () => { await w.run(w.sw, 'runActive().then(()=>1)'); return (await w.store('peopleSent'))?.error === 'chua-gui-duoc' }, 'chưa ghi lỗi')
  const contacts = await w.store('contacts')
  assert.equal(contacts.asked, true)
  assert.ok(contacts.retryAt >= since + 3600000 && contacts.retryAt <= Date.now() + 3600000, `hẹn đọc lại sai: ${contacts.retryAt - since}`)
  assert.equal(await w.store('peopleWait'), null)
  for (let i = 0; i < 3; i++) await hurry19(w)
  assert.equal(reads(w).length, count, 'không đọc lại trước 1 giờ')
  assert.doesNotMatch(await w.allStorage(), LEAKS19)
  await w.setStore({ contacts: { ...contacts, retryAt: 0 } })
  await drive19(w, () => w.crm.people.lists.length === 1, 'đọc lại mà CRM chưa nhận')
  for (let i = 0; i < 3; i++) await hurry19(w)
  assert.equal(reads(w).length, count + 1)
}

test('Chromium 1.19 phần nền dừng sau fire, trước khi chốt lượt: đọc lại đúng một lần sau 1 giờ (AC8c)', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    let release
    w.zalo.onContacts = () => new Promise(resolve => { release = resolve })
    const since = Date.now(), count = reads(w).length
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await w.waitFor(async () => { if (reads(w).length > count) return true; await hurry19(w, false); return false }, 'chưa phát lời gọi danh sách', 60000)
    assert.ok(await w.store('peopleWait'), 'thiếu dấu phục hồi')
    w.zalo.onContacts = null
    await w.restartWorker()
    release()
    assert.equal(w.crm.people.lists.length, 0)
    await readAgain19(w, since)
  } finally { await w.close() }
})

test('Chromium 1.19 phần nền dừng sau khi chốt lượt, trước khi CRM nhận: đọc lại đúng một lần sau 1 giờ (AC8c)', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    w.crm.people.failFriends = 503
    const since = Date.now()
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await drive19(w, () => friendPuts(w).length >= 1, 'chưa gửi danh sách')
    assert.doesNotMatch(await w.allStorage(), LEAKS19)
    await w.restartWorker()
    w.crm.people.failFriends = 0
    await readAgain19(w, since)
  } finally { await w.close() }
})

test('Chromium 1.19 gửi lỗi: thử lại 3 lần rồi hẹn đọc lại; đổi liên kết lúc đang chờ thử lại thì CRM không nhận gì nữa', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    await w.run(w.sw, 'globalThis.__testPeopleRetryScale = 0.01; 1')
    w.crm.people.failFriends = 503
    const since = Date.now()
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await drive19(w, async () => (await w.store('peopleSent'))?.error === 'chua-gui-duoc', 'chưa bỏ cuộc')
    assert.equal(friendPuts(w).length, 4)
    assert.ok((await w.store('contacts')).retryAt >= since + 3600000)
    assert.equal((await w.state()).people.error, 'chua-gui-duoc')
    // Lần đọc sau: đang đợi thử lại thì bấm Ngắt.
    await w.run(w.sw, 'globalThis.__testPeopleRetryScale = 1; 1')
    await sendOwn(w, { type: 'contacts-refresh' })
    await drive19(w, () => friendPuts(w).length === 5, 'chưa gửi lần mới')
    assert.equal((await w.state()).people.sending, true)
    await sendOwn(w, { type: 'disconnect' })
    w.crm.people.failFriends = 0
    await sleep(8000) // quá lần thử lại đầu (5 giây)
    assert.equal(friendPuts(w).length, 5)
  } finally { await w.close() }
})

test('Chromium 1.19 tắt bật nhiều lần, phần nền chạy lại: mỗi giấy phép nhiều nhất một getfriends, không quá 5 một ngày (AC20)', { timeout: 250000 }, async () => {
  const nonces = []
  const w = await peopleWorld({ prepare: world => { world.crm.contactsPerDay = 5 } })
  try {
    // Lần đọc đầu đã xong trước khi có người nghe: gắn từng yêu cầu sau đó với giấy phép đang phát.
    w.zalo.onContacts = async () => { nonces.push((await pageLog19(w, '__cmd')).filter(command => command.kind === 'fire').at(-1)?.nonce) }
    const contactGrants = () => w.crm.grants.filter(grant => grant.kind === 'contact-list')
    for (let round = 0; contactGrants().length < 5 && round < 8; round++) {
      const before = contactGrants().length
      await toggle19(w, false); assert.deepEqual(await toggle19(w, true), { ok: true })
      await drive19(w, () => contactGrants().length > before, 'chưa xin giấy phép')
      await w.waitFor(async () => !(await w.store('activeRun')), 'lượt chưa xong')
      if (round === 1) await w.restartWorker()
    }
    assert.equal(contactGrants().length, 5)
    const count = reads(w).length
    await toggle19(w, false); await toggle19(w, true)
    await drive19(w, async () => (await w.state()).people.error === 'het-han-ngay', 'công tắc chưa báo hết lượt')
    for (let i = 0; i < 3; i++) await hurry19(w)
    assert.deepEqual([contactGrants().length, reads(w).length], [5, count])
    assert.ok(count <= 5)
    assert.equal(nonces.length, count - 1)
    assert.equal(new Set(nonces).size, nonces.length, 'một giấy phép hai lần getfriends')
    for (const nonce of nonces) assert.ok(contactGrants().some(grant => grant.nonce === nonce))
  } finally { await w.close() }
})

test('Chromium 1.19 tài liệu của tab đổi sau giấy phép, trước fire: không còn dấu phục hồi, hẹn lại sau một phút', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await w.run(w.sw, `(() => { const set = chrome.storage.local.set.bind(chrome.storage.local); chrome.storage.local.set = async values => {
      await set(values)
      if (values.activeRun?.phase !== 'sending' || values.activeRun.task !== 'contact-list') return
      globalThis.__sawWait = values.peopleWait ?? null
      const { tabDocs } = await chrome.storage.session.get('tabDocs')
      for (const doc of Object.values(tabDocs)) doc.docId = 'tai-lieu-khac'
      await chrome.storage.session.set({ tabDocs })
    }; return 1 })()`)
    const count = reads(w).length, since = Date.now()
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await drive19(w, () => w.run(w.sw, '!!globalThis.__sawWait'), 'chưa tới bước phát')
    await w.waitFor(async () => !(await w.store('activeRun')), 'lượt chưa nhả')
    const contacts = await w.store('contacts')
    assert.deepEqual([await w.store('peopleWait'), contacts.asked, reads(w).length], [null, true, count])
    assert.ok(contacts.retryAt >= since + 60000 && contacts.retryAt <= Date.now() + 60000)
  } finally { await w.close() }
})

test('Chromium 1.19 hai máy: máy phụ đồng ý, máy chính tự xin đọc danh sách sau nhịp báo sống; cùng phiên bản không xin thêm', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    assert.equal(friendPuts(w).length, 0)
    w.crm.setShare(UID19, true)
    await tick19(w)
    await drive19(w, () => w.crm.people.lists.length === 1, 'CRM chưa nhận danh sách')
    const count = reads(w).length
    await tick19(w)
    for (let i = 0; i < 3; i++) await hurry19(w)
    assert.deepEqual([reads(w).length, (await w.store('contacts')).asked, friendPuts(w).length], [count, false, 1])
  } finally { await w.close() }
})

test('Chromium 1.19 CRM bản cũ: không yêu cầu people/*, people = null, tin không có ảnh', { timeout: 150000 }, async () => {
  const w = await peopleWorld({ enabled: false })
  try {
    await knownPhotos19(w, ['9001'])
    noPhoto19(await sentTo19(w, await push19(w)))
    await tick19(w)
    assert.equal((await w.state()).people, null)
    assert.equal(w.crm.log.filter(row => row.path.startsWith('people/')).length, 0)
    assert.equal((await pageLog19(w, '__cmd')).filter(command => command.kind === 'people-share').length, 0)
    assert.equal((await w.report()).chiaSe, undefined)
    for (const key of ['peopleShare', 'peopleOff', 'peopleSent', 'peopleWait']) assert.equal(await w.store(key), null, key)
  } finally { await w.close() }
})

test('Chromium 1.19 CRM trả 403 lúc danh sách đang chờ gửi lại: không gửi khi bị chặn, rồi đọc lại đúng một lần sau 1 giờ', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    await w.run(w.sw, 'globalThis.__testPeopleRetryScale = 100; 1') // lần gửi lại còn lâu mới tới
    w.crm.people.failFriends = 503
    const since = Date.now()
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await drive19(w, () => friendPuts(w).length === 1, 'chưa gửi danh sách')
    w.crm.failMessages = 403
    await push19(w)
    await w.waitFor(async () => (await w.store('blocked')) === true, 'chưa bị chặn')
    assert.equal(friendPuts(w).length, 1)
    w.crm.failMessages = 0; w.crm.people.failFriends = 0
    await tick19(w)
    assert.equal(await w.store('blocked'), false)
    assert.equal((await w.state()).people.sending, false)
    await readAgain19(w, since)
  } finally { await w.close() }
})

for (const mode of [
  { name: 'trang không nhận được lựa chọn nên chỉ trả mã', version: null },
  { name: 'trang đọc theo phiên bản khác', version: 99 },
]) {
  test(`Chromium 1.19 đang đồng ý mà ${mode.name}: đọc lại sau 1 giờ; Zalo trả 0 dòng thì giữ lịch cũ`, { timeout: 200000 }, async () => {
    const w = await peopleWorld()
    try {
      // Lệnh đồng ý tới trang bị bỏ (version null) hoặc bị đổi số.
      await w.run(w.sw, `(() => { globalThis.__send = chrome.tabs.sendMessage.bind(chrome.tabs); chrome.tabs.sendMessage = (id, message, options) =>
        message?.type !== 'people-share' || message.version === null ? __send(id, message, options)
          : ${mode.version === null ? 'Promise.resolve({ ok: false })' : `__send(id, { ...message, version: ${mode.version} }, options)`}; return 1 })()`)
      const count = reads(w).length, since = Date.now()
      assert.deepEqual(await toggle19(w, true), { ok: true })
      await drive19(w, async () => reads(w).length > count && !(await w.store('activeRun')), 'chưa đọc danh sách')
      const contacts = await w.store('contacts')
      assert.deepEqual([contacts.asked, await w.store('peopleWait'), friendPuts(w).length], [true, null, 0])
      assert.ok(contacts.retryAt >= since + 3600000 && contacts.retryAt <= Date.now() + 3600000, `hẹn đọc lại sai: ${contacts.retryAt - since}`)
      for (let i = 0; i < 3; i++) await hurry19(w)
      assert.equal(reads(w).length, count + 1, 'không đọc lại trước 1 giờ')
      await w.run(w.sw, 'chrome.tabs.sendMessage = __send; 1')
      await w.setStore({ contacts: { ...contacts, retryAt: 0 } })
      await drive19(w, () => w.crm.people.lists.length === 1, 'đọc lại mà CRM chưa nhận')
      // Zalo trả 0 dòng: không gửi gì và không hẹn đọc lại.
      w.zalo.contacts = []
      assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
      await drive19(w, async () => reads(w).length > count + 2 && !(await w.store('activeRun')), 'chưa đọc lần 0 dòng')
      assert.deepEqual([(await w.store('contacts')).asked, await w.store('peopleWait'), w.crm.people.lists.length], [false, null, 1])
    } finally { await w.close() }
  })
}

test('Chromium 1.19 người dùng tắt giữa lúc chia lô và lúc gửi tin: tin đi không kèm ảnh', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    await agree19(w)
    // Lựa chọn đổi đúng sau khi chia lô (lô còn mang ảnh), trước khi POST.
    await w.run(w.sw, `(() => { const real = C.makeBatches; C.makeBatches = (rows, ...rest) => {
      const batches = real(rows, ...rest)
      if (rows.some(row => row.senderAvatar)) { offClicks += 1; shareEpoch += 1; globalThis.__cut = true }
      return batches
    }; return 1 })()`)
    noPhoto19(await sentTo19(w, await push19(w)))
    assert.equal(await w.run(w.sw, '!!globalThis.__cut'), true, 'lô chưa từng mang ảnh: bài không kiểm được gì')
    assert.doesNotMatch(JSON.stringify(w.crm.messages), /senderAvatar/)
  } finally { await w.close() }
})

test('Chromium 1.19 xác nhận tắt tới sau khi máy khác đã bật lại: máy này vẫn đọc danh sách cho phiên bản mới', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await agree19(w)
    let release
    w.crm.people.holdShare = new Promise(resolve => { release = resolve })
    const off = toggle19(w, false)
    await w.waitFor(() => w.crm.channel(UID19).share.version === 2, 'CRM chưa nhận lệnh tắt')
    w.crm.people.holdShare = null
    const share = w.crm.setShare(UID19, true)
    // Đúng việc nhịp báo sống làm khi nhận phiên bản 3 trong lúc lệnh tắt còn chờ xác nhận.
    await w.run(w.sw, `load().then(state => noteShare(state, ${JSON.stringify(share)})).then(() => 1)`)
    assert.equal((await w.state()).people.pendingOff, true)
    release()
    assert.deepEqual(await off, { ok: true })
    await drive19(w, () => w.crm.people.lists.length === 2, 'chưa gửi danh sách của phiên bản mới')
    assert.equal(w.crm.people.lists.at(-1).version, 3)
  } finally { await w.close() }
})

test('Chromium 1.19 phần nền khởi động lại khi đang đồng ý: không bảo trang ngừng lúc chưa biết tab thuộc tài khoản nào', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await agree19(w)
    for (let round = 0; round < 3; round++) {
      const before = (await pageLog19(w, '__cmd')).length
      await w.restartWorker()
      const shares = async () => (await pageLog19(w, '__cmd')).slice(before).filter(command => command.kind === 'people-share')
      await w.waitFor(async () => (await shares()).length > 0, 'phần nền vừa dậy chưa báo lựa chọn')
      await sleep(1000)
      assert.deepEqual([...new Set((await shares()).map(command => `${command.uid} ${command.version}`))], [`${UID19} 1`])
    }
  } finally { await w.close() }
})

/** Zalo đổi địa chỉ tại chỗ: Chrome báo "loading" nên phần nền bỏ mã tài liệu, còn trang và hook vẫn sống. Giữ lại lượt đổi mã để bài tự gọi. */
const loseDoc19 = async w => {
  const tabId = await w.run(w.sw, `chrome.tabs.query({ url: ZALO_URLS }).then(tabs => tabs[0].id)`)
  await w.run(w.sw, `onTabUpdated(${tabId}, { status: 'loading' }); clearTimeout(renewTimers.get(${tabId})?.timer); renewTimers.delete(${tabId}); locked(() => null).then(() => docMem.get(${tabId}))`)
  return { renew: () => w.run(w.sw, `renewLiveDoc(${tabId}).then(() => docMem.get(${tabId}) ?? '')`) }
}
const eventsAfterMessage19 = async w => {
  const before = (await pageLog19(w, '__ev')).length
  await push19(w)
  await w.waitFor(async () => (await pageLog19(w, '__ev')).slice(before).some(event => event.kind === 'messages'), 'trang chưa phát tin')
  return (await pageLog19(w, '__ev')).slice(before).filter(event => event.kind === 'messages')
}

for (const mode of [
  { name: 'CRM trả 401', end: async w => { w.crm.revoke([...w.crm.tokens.keys()][0]); await tick19(w); await w.waitFor(async () => !(await w.state()).connected, 'chưa mất liên kết') } },
  { name: 'bấm Ngắt', end: w => sendOwn(w, { type: 'disconnect' }) },
]) {
  test(`Chromium 1.19 trang đang đổi mã tài liệu thì ${mode.name}: trang còn sống vẫn ngừng kèm ảnh`, { timeout: 150000 }, async () => {
    const w = await peopleWorld()
    try {
      await knownPhotos19(w, ['9001'])
      await agree19(w)
      assert.match(JSON.stringify(await eventsAfterMessage19(w)), /senderAvatar/)
      const lost = await loseDoc19(w)
      await mode.end(w)
      await lost.renew()
      await sleep(1000)
      assert.doesNotMatch(JSON.stringify(await eventsAfterMessage19(w)), /senderAvatar/)
    } finally { await w.close() }
  })
}

test('Chromium 1.19 trang đổi mã tài liệu khi đang đồng ý: phần nền báo lại lựa chọn, tin lại kèm ảnh', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    await agree19(w)
    const before = (await pageLog19(w, '__cmd')).length
    const lost = await loseDoc19(w)
    assert.ok(await lost.renew() !== undefined)
    await w.waitFor(async () => (await pageLog19(w, '__cmd')).slice(before).some(command => command.kind === 'people-share' && command.version === 1), 'chưa báo lại lựa chọn')
    await w.waitFor(async () => JSON.stringify(await eventsAfterMessage19(w)).includes('senderAvatar'), 'tin chưa kèm ảnh lại')
  } finally { await w.close() }
})

test('Chromium 1.19 gửi lỗi rồi hết lượt trong ngày: công tắc báo hết lượt, không còn báo lỗi gửi cũ', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    await w.run(w.sw, 'globalThis.__testPeopleRetryScale = 0.01; 1')
    w.crm.people.failFriends = 503
    assert.deepEqual(await toggle19(w, true), { ok: true })
    await drive19(w, async () => (await w.state()).people.error === 'chua-gui-duoc', 'chưa bỏ cuộc')
    w.crm.contactsPerDay = w.crm.grants.filter(grant => grant.kind === 'contact-list').length
    assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
    await drive19(w, async () => (await w.store('contacts')).error === 'het-han-ngay', 'CRM chưa từ chối vì hết lượt')
    assert.equal((await w.state()).people.error, 'het-han-ngay')
  } finally { await w.close() }
})

// ── 1.19.0: thẻ hỏi và công tắc ở bảng bên ──────────────────────────────────
const CARD19 = `Đưa bạn bè Zalo lên CRM?
Để nhân viên tìm và nhắn cho người đã kết bạn, tiện ích sẽ gửi lên CRM:
tên và ảnh của tất cả bạn bè trong tài khoản này;
ảnh của người đã nhắn trong các nhóm.
Mọi nhân viên vào được Inbox của CRM đều xem được. Không gửi trường số điện thoại (nhưng tên bạn tự đặt có thể chứa số), không gửi chat ẩn.
Nếu tài khoản có bạn bè riêng tư, hãy ẩn chat với họ trong Zalo trước, hoặc bấm "Không đưa lên".
Đồng ý đưa lên
Không đưa lên`
const DISCONNECT19 = 'Bạn bè đã đưa lên vẫn còn trên CRM. Muốn xoá thì tắt công tắc trước.'
const BOX19 = `document.querySelector('[data-part="people"]')`
const SWITCH19 = `${BOX19}.querySelector('[role="switch"]')`
const panel19 = async w => {
  await setupDone(w, UID19)
  const page = await w.target(`chrome-extension://${w.extId}/panel.html`)
  await w.waitFor(async () => await w.run(page, `!!document.querySelector('[data-tile="disconnect"]')`), 'chưa hiện màn Chính')
  return page
}
const text19 = (w, page, part) => w.run(page, `${BOX19}.querySelector('[data-part="${part}"]')?.textContent ?? ''`)
const checked19 = (w, page) => w.run(page, `${SWITCH19}?.getAttribute('aria-checked') ?? 'không có công tắc'`)
const press19 = (w, page, label) => w.run(page, `[...${BOX19}.querySelectorAll('button')].find(b => b.textContent.trim() === ${JSON.stringify(label)}).click(); 1`)
const shareCalls19 = w => w.crm.log.filter(row => row.path === 'people/share').length
const status19 = (w, page, expected) => w.waitFor(async () => expected.test(await text19(w, page, 'status')), async () => `dòng trạng thái: ${await text19(w, page, 'status')}`)

test('Chromium 1.19 bảng bên: CRM không báo lựa chọn thì không hiện gì', { timeout: 150000 }, async () => {
  const w = await peopleWorld({ enabled: false })
  try {
    const page = await panel19(w)
    assert.equal(await w.run(page, `${BOX19}.textContent`), '')
  } finally { await w.close() }
})

test('Chromium 1.19 bảng bên: thẻ hỏi, đồng ý, công tắc có số người, bàn phím giữ chỗ, tắt (AC19)', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    const page = await panel19(w)
    assert.equal((await w.run(page, `${BOX19}.innerText`)).replace(/\n+/g, '\n').trim(), CARD19)
    // Thẻ ở trên ô tìm chức năng; hai nút ngang hàng, không nút nào được chọn sẵn.
    assert.equal(await w.run(page, `!!(${BOX19}.compareDocumentPosition(document.querySelector('input.search')) & Node.DOCUMENT_POSITION_FOLLOWING)`), true)
    const looks = JSON.parse(await w.run(page, `JSON.stringify([...${BOX19}.querySelectorAll('button')].map(b => [b.className, b.autofocus, b === document.activeElement, getComputedStyle(b).color, getComputedStyle(b).backgroundColor, b.offsetWidth]))`))
    assert.equal(looks.length, 2); assert.deepEqual(looks[0], looks[1]); assert.deepEqual(looks[0].slice(1, 3), [false, false])

    const lists = w.crm.people.lists.length
    await w.run(page, `const yes = [...${BOX19}.querySelectorAll('button')][0]; yes.focus(); yes.click(); yes.click(); 1`)
    await w.waitFor(async () => await checked19(w, page) === 'true', 'công tắc chưa bật')
    assert.equal(shareCalls19(w), 1, 'bấm hai lần liền chỉ gửi một lệnh')
    assert.equal(await w.run(page, `document.activeElement === ${BOX19}.firstElementChild && document.activeElement.tabIndex === -1`), true, 'thẻ biến mất thì bàn phím đứng ở khung, không ở công tắc')
    assert.deepEqual(JSON.parse(await w.run(page, `JSON.stringify((s => [s.tagName, s.type, s.textContent.trim(), s.getAttribute('aria-describedby').split(' ').map(id => document.getElementById(id)?.getAttribute('role'))])(${SWITCH19}))`)), ['BUTTON', 'button', 'Đưa bạn bè lên CRM', ['status', 'status']])
    await status19(w, page, /^(Đang đợi đọc danh sách bạn bè|Đã gửi 2 người · .+)$/)
    await drive19(w, () => w.crm.people.lists.length > lists, 'CRM chưa nhận danh sách')
    await status19(w, page, /^Đã gửi 2 người · \d\d:\d\d/)

    // Trạng thái tới liên tục: công tắc vẫn là phần tử cũ và còn giữ bàn phím.
    await w.run(page, `globalThis.__switch = ${SWITCH19}; __switch.focus(); 1`)
    await w.run(w.sw, 'announce(); 1'); await sleep(800)
    assert.equal(await w.run(page, `${SWITCH19} === __switch && document.activeElement === __switch`), true)

    assert.doesNotMatch(JSON.stringify(await sendOwn(w, { type: 'technical-report' })), LEAKS19)
    assert.doesNotMatch(await w.run(page, 'document.documentElement.outerHTML'), LEAKS19)

    for (const type of ['keyDown', 'keyUp']) await w.call('Input.dispatchKeyEvent', { type, key: ' ', code: 'Space', windowsVirtualKeyCode: 32, ...(type === 'keyDown' ? { text: ' ' } : {}) }, page)
    await w.waitFor(async () => await checked19(w, page) === 'false', 'phím cách không tắt được công tắc')
    await w.waitFor(async () => !(await w.state()).people.pendingOff && (await w.state()).people.choice === 'tu-choi', 'CRM chưa nhận lệnh tắt')
    await status19(w, page, /^$/)
    assert.equal(await w.run(page, `${SWITCH19} === __switch && document.activeElement === __switch`), true)
  } finally { await w.close() }
})

test('Chromium 1.19 bảng bên: lựa chọn đổi ở máy khác thì vẽ lại, báo và không tự thử lại; CRM lỗi thì thẻ còn đó', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w)
    w.crm.people.failShare = 'drop'
    await press19(w, page, 'Đồng ý đưa lên')
    await w.waitFor(async () => await text19(w, page, 'note') === 'Chưa đổi được, hãy thử lại.', 'chưa báo lỗi CRM')
    assert.equal(await w.run(page, `${BOX19}.querySelectorAll('button:not([aria-disabled="true"])').length`), 2, 'bấm lại được')
    w.crm.people.failShare = 0
    w.crm.setShare(UID19, false)
    const before = shareCalls19(w)
    await press19(w, page, 'Đồng ý đưa lên')
    await w.waitFor(async () => await text19(w, page, 'note') === 'Lựa chọn vừa được đổi ở máy khác. Xem lại rồi bấm lần nữa.', 'chưa báo đổi ở máy khác')
    assert.equal(await checked19(w, page), 'false')
    await sleep(1500)
    assert.equal(shareCalls19(w), before + 1, 'không tự gửi lại')
    // Bấm lần nữa với phiên bản mới thì bật, câu báo cũ biến mất.
    await sleep(800) // công tắc vừa thay thẻ thì chưa nhận bấm
    await w.run(page, `${SWITCH19}.click(); 1`)
    await w.waitFor(async () => await checked19(w, page) === 'true', 'chưa bật được')
    assert.equal(await text19(w, page, 'note'), '')
  } finally { await w.close() }
})

test('Chromium 1.19 bảng bên: "Không đưa lên" lúc mất mạng thì ghi đang chờ xoá, kể cả sau khi tải lại bảng', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w)
    w.crm.people.failShare = 'drop'
    await press19(w, page, 'Không đưa lên')
    for (const open of [page, await panel19(w)]) {
      await status19(w, open, /^Đang chờ xoá trên CRM$/)
      assert.equal(await checked19(w, open), 'false')
      assert.equal(await w.run(open, `${BOX19}.textContent.includes('Đưa bạn bè Zalo lên CRM?')`), false)
      assert.equal(await text19(w, open, 'note'), '')
    }
    assert.equal((await w.state()).people.choice, 'chua-tra-loi')
    w.crm.people.failShare = 0
    await tick19(w)
    await status19(w, page, /^$/)
    assert.equal((await w.state()).people.choice, 'tu-choi')
  } finally { await w.close() }
})

test('Chromium 1.19 bảng bên: công tắc ghi lỗi gửi, hết lượt trong ngày, danh sách bị cắt', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w)
    await w.run(w.sw, 'globalThis.__testPeopleRetryScale = 0.01; 1')
    w.crm.people.failFriends = 503
    await press19(w, page, 'Đồng ý đưa lên')
    await w.waitFor(async () => await checked19(w, page) === 'true', 'công tắc chưa bật')
    await drive19(w, async () => (await w.state()).people.error === 'chua-gui-duoc', 'chưa bỏ cuộc')
    await status19(w, page, /^Chưa gửi được, sẽ thử lại sau$/)
    w.crm.contactsPerDay = w.crm.grants.filter(grant => grant.kind === 'contact-list').length
    assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
    await drive19(w, async () => (await w.store('contacts')).error === 'het-han-ngay', 'CRM chưa từ chối vì hết lượt')
    await status19(w, page, /^Hôm nay đã hết lượt đọc danh sách, mai thử lại$/)
    // Danh sách bị cắt: đặt thẳng kết quả đã lưu, không cần dựng 5.001 bạn (AC8b đã kiểm phần gửi).
    const contacts = await w.store('contacts')
    await w.setStore({ peopleSent: { uid: UID19, at: Date.now(), count: 5000, cut: true, error: '' }, contacts: { ...contacts, error: '' } })
    await w.run(w.sw, 'announce(); 1')
    await status19(w, page, /^Đã gửi 5\.000 người · Chỉ đưa 5\.000 người đầu$/)
    await w.setStore({ contacts })
    await w.run(w.sw, 'announce(); 1')
    await status19(w, page, /^Hôm nay đã hết lượt đọc danh sách, mai thử lại$/)
  } finally { await w.close() }
})

test('Chromium 1.19 Ngắt ở bảng bên và ở popup đều nói bạn bè vẫn còn trên CRM; màn kết nối có dòng mới', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w)
    await w.run(page, `globalThis.confirm = text => { globalThis.__asked = text; return false }; document.querySelector('[data-tile="disconnect"]').click(); 1`)
    assert.ok((await w.run(page, '__asked')).endsWith(DISCONNECT19))
    assert.ok((await w.run(w.popup, 'document.body.textContent')).includes('nếu bạn đồng ý ở bước sau, tên và ảnh bạn bè cũng được đưa vào CRM'))
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    assert.ok((await w.run(w.popup, 'document.body.innerText')).includes(DISCONNECT19))
  } finally { await w.close() }
})

test('Chromium 1.19 Ngắt kết nối không gửi lệnh tắt hay xoá danh sách lên CRM (AC17)', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await agree19(w)
    const page = await panel19(w)
    const mark = w.crm.log.length
    await w.run(page, `globalThis.confirm = () => true; document.querySelector('[data-tile="disconnect"]').click(); 1`)
    await w.waitFor(async () => !await w.store('deviceToken'), 'chưa ngắt')
    await tick19(w); await sleep(3000)
    const after = w.crm.log.slice(mark)
    assert.deepEqual(after.filter(row => row.path.startsWith('people/') || row.method === 'DELETE'), [])
    assert.equal(w.crm.channel(UID19).share.choice, 'dong-y')
  } finally { await w.close() }
})

test('Chromium 1.19 bảng bên: "Không đưa lên" khi lệnh bật còn chờ CRM trả lời vẫn được nhận', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    const page = await panel19(w)
    await w.call('Page.bringToFront', {}, page)
    let release
    w.crm.people.holdShare = new Promise(resolve => { release = resolve })
    await press19(w, page, 'Đồng ý đưa lên')
    await w.waitFor(() => w.crm.channel(UID19).share.version === 1, 'CRM chưa nhận lệnh bật')
    w.crm.people.holdShare = null
    assert.equal(await w.run(page, `${NO19}.getAttribute('aria-disabled')`), 'false', 'nút từ chối vẫn bấm được')
    await click19(w, page, NO19)
    await w.waitFor(() => w.crm.channel(UID19).share.choice === 'tu-choi', 'CRM chưa nhận lời từ chối', 15000)
    release()
    await w.waitFor(async () => (await w.state()).people.choice === 'tu-choi' && await w.run(page, `${SWITCH19}?.getAttribute('aria-disabled') === 'false'`), 'công tắc chưa yên')
    await sleep(1500)
    assert.deepEqual(w.crm.log.filter(row => row.path === 'people/share').map(row => row.body.choice), ['dong-y', 'tu-choi'])
    assert.deepEqual([await checked19(w, page), await text19(w, page, 'note')], ['false', ''], 'lượt bật tới muộn không báo gì thêm')
    noPhoto19(await sentTo19(w, await push19(w)))
    assert.equal(friendPuts(w).length, 0)
  } finally { await w.close() }
})

test('Chromium 1.19 chưa trả lời mà trang tự phát lệnh people-share: không tên, ảnh nào tới phần nền', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await knownPhotos19(w, ['9001'])
    // Ghi mọi thứ cầu nối đưa cho phần nền: sự kiện trang và câu trả lời lệnh.
    await w.run(w.sw, `globalThis.__in = []; chrome.runtime.onMessage.addListener(m => { __in.push(JSON.stringify(m)) })
      const real = chrome.tabs.sendMessage.bind(chrome.tabs); chrome.tabs.sendMessage = async (...args) => { const answer = await real(...args); __in.push(JSON.stringify(answer ?? null)); return answer }; 1`)
    // Script trong tab bật cổng của hook, và bật lại sau mọi lệnh phần nền gửi vào trang (phần nền báo "ngừng" ngay trước lượt đọc).
    await w.run(w.zaloTab, `(() => { const forge = () => document.dispatchEvent(new CustomEvent('crm-zalo-command', { detail: JSON.stringify({ kind: 'people-share', id: 'gia', uid: '${UID19}', version: 0 }) }))
      document.addEventListener('crm-zalo-command', e => { if (JSON.parse(e.detail).id !== 'gia') forge() }); forge() })(); 1`)
    const before = reads(w).length
    assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
    await drive19(w, async () => reads(w).length > before && !(await w.store('activeRun')), 'chưa đọc lại danh sách')
    const msgId = await push19(w)
    await sentTo19(w, msgId)
    // Hook đã mở cổng thật (nếu không, bài này không kiểm được gì).
    const fromHook = JSON.stringify(await pageLog19(w, '__ev'))
    assert.match(fromHook, /BAN-MAU/); assert.match(fromHook, /senderAvatar/)
    const got = JSON.parse(await w.run(w.sw, 'JSON.stringify(__in)')).join('\n')
    assert.doesNotMatch(got, LEAKS19)
    assert.doesNotMatch(got, /senderAvatar|peopleVersion|"nguoi"/)
    assert.match(got, /"ds":\["9001","9002"\]/, 'mã bạn bè vẫn tới')
    assert.ok(got.includes(msgId), 'nội dung tin vẫn tới')
  } finally { await w.close() }
})

/** Một lượt đọc danh sách đã có giấy phép, getfriends còn đang bay thì người dùng bấm Đồng ý; `before` chạy ngay trước khi thả. */
const agreeMidRead19 = async (w, before) => {
  await knownPhotos19(w, ['9001'])
  let release
  w.zalo.onContacts = () => new Promise(resolve => { release = resolve })
  const count = reads(w).length
  assert.equal((await sendOwn(w, { type: 'contacts-refresh' })).ok, true)
  await w.waitFor(async () => { if (reads(w).length > count) return true; await hurry19(w, false); await sleep(1000); return reads(w).length > count }, 'chưa gọi getfriends', 60000)
  w.zalo.onContacts = null
  assert.deepEqual(await toggle19(w, true), { ok: true })
  before?.()
  release()
  await w.waitFor(async () => friendPuts(w).length === 1 && !(await w.state()).people.sending && !(await w.store('activeRun')), 'CRM chưa trả 410', 60000)
}

test('Chromium 1.19 đồng ý lúc getfriends đang bay: một lần 410, không báo lỗi, đọc lại ngay và CRM nhận danh sách', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await agreeMidRead19(w)
    assert.deepEqual([w.crm.people.gone.length, (await w.state()).people.error, await w.store('peopleWait')], [1, '', null])
    await drive19(w, () => w.crm.people.lists.length === 1, 'CRM chưa nhận danh sách')
    await w.waitFor(async () => !(await w.state()).people.sending && !(await w.store('peopleWait')), 'danh sách chưa chốt')
    assert.deepEqual([w.crm.people.gone.length, friendPuts(w).length, (await w.state()).people.error, (await w.state()).people.count], [1, 2, '', 2])
  } finally { await w.close() }
})

test('Chromium 1.19 CRM cứ trả 410: chỉ đọc lại ngay một lần rồi hẹn một giờ, không lặp', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    await agreeMidRead19(w, () => { w.crm.people.failFriends = 410 })
    const before = reads(w).length
    // Lần đầu (410 do CRM giả ép) không để lại lỗi; lần đọc đang được yêu cầu chạy rồi nhận 410 nữa thì giữ luật một giờ.
    await drive19(w, async () => (await w.state()).people.error === 'chua-gui-duoc', 'chưa hẹn đọc lại')
    const contacts = await w.store('contacts')
    assert.ok(contacts.asked && contacts.retryAt > Date.now() + 3500000, JSON.stringify(contacts))
    for (let i = 0; i < 4; i++) { await hurry19(w); await sleep(5000) }
    assert.deepEqual([friendPuts(w).length, reads(w).length], [2, before + 1])
  } finally { await w.close() }
})

// Trả lời thẻ xong, phím hay cú bấm còn dở không được đảo lựa chọn (review T9).
const key19 = (w, page, type, extra = {}) => w.call('Input.dispatchKeyEvent', { type, key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13, ...(type === 'keyDown' ? { text: '\r' } : {}), ...extra }, page)
const enter19 = async (w, page) => { await key19(w, page, 'keyDown'); await key19(w, page, 'keyUp') }
const click19 = async (w, page, selector, clickCount = 1) => {
  const { x, y } = JSON.parse(await w.run(page, `(e => { e.scrollIntoView({ block: 'center', behavior: 'instant' }); const r = e.getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2 }) })(${selector})`))
  for (const type of ['mousePressed', 'mouseReleased']) await w.call('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount }, page)
}
const NO19 = `[...${BOX19}.querySelectorAll('button')].find(b => b.textContent.trim() === 'Không đưa lên')`
const refused19 = async w => {
  await sleep(2000)
  assert.deepEqual(w.crm.log.filter(row => row.path === 'people/share').map(row => row.body.choice), ['tu-choi'])
  assert.equal((await w.state()).people.choice, 'tu-choi')
}
const refusal19 = (name, act) => test(`Chromium 1.19 bảng bên: ${name} trên "Không đưa lên" vẫn là từ chối`, { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w)
    await w.call('Page.bringToFront', {}, page)
    await act(w, page)
    await refused19(w)
  } finally { await w.close() }
})
refusal19('Enter hai lần cách 250 ms', async (w, page) => {
  await w.run(page, `${NO19}.focus(); 1`)
  await enter19(w, page); await sleep(250); await enter19(w, page)
  await sleep(500)
  // Bàn phím không rơi ra body, và Tab từ đó tới đúng công tắc.
  await refused19(w)
  assert.equal(await w.run(page, `${BOX19}.contains(document.activeElement)`), true)
  for (const type of ['keyDown', 'keyUp']) await w.call('Input.dispatchKeyEvent', { type, key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 }, page)
  assert.equal(await w.run(page, `document.activeElement === ${SWITCH19}`), true)
})
refusal19('giữ Enter', async (w, page) => {
  await w.run(page, `${NO19}.focus(); 1`)
  await key19(w, page, 'keyDown')
  for (let i = 0; i < 20; i++) { await sleep(30); await key19(w, page, 'keyDown', { autoRepeat: true }) }
  await key19(w, page, 'keyUp')
})
refusal19('bấm đúp chuột', async (w, page) => {
  await click19(w, page, NO19)
  await w.waitFor(async () => await checked19(w, page) === 'false' && await w.run(page, `${SWITCH19}.getAttribute('aria-disabled') !== 'true'`), 'công tắc chưa hiện')
  // Cú thứ hai của bấm đúp, coi như công tắc nằm đúng dưới con trỏ.
  await click19(w, page, SWITCH19, 2)
})

for (const [name, other] of [['đúng lượt ấy thì thôi hẹn đọc lại', false], ['của lượt khác thì vẫn giữ lời hẹn', true]]) {
  test(`Chromium 1.19 CRM trả 200 muộn sau khi đã bỏ cuộc: ${name}`, { timeout: 150000 }, async () => {
    const w = await peopleWorld()
    try {
      let release; w.crm.people.holdFriends = new Promise(resolve => { release = resolve })
      assert.deepEqual(await toggle19(w, true), { ok: true })
      await drive19(w, () => friendPuts(w).length === 1, 'chưa gửi danh sách')
      w.crm.failMessages = 403
      await push19(w)
      await w.waitFor(async () => (await w.store('contacts')).asked === true && !(await w.store('peopleWait')), 'chưa bỏ cuộc')
      if (other) await w.setStore({ contacts: { ...await w.store('contacts'), askedFor: 'luot-khac' } })
      w.crm.failMessages = 0; w.crm.people.holdFriends = null; release()
      await sleep(1500)
      const contacts = await w.store('contacts'), sent = await w.store('peopleSent')
      assert.deepEqual([contacts.asked, contacts.retryAt > 0, sent.error], other ? [true, true, 'chua-gui-duoc'] : [false, false, ''])
      assert.equal(sent.count, other ? 0 : 2)
    } finally { await w.close() }
  })
}

// ── Tab Zalo bị đóng băng thật (CDP): không lời chờ nào được vô hạn ─────────
const freeze19 = async (w, state) => {
  await w.call('Page.enable', {}, w.zaloTab)
  const result = await w.call('Page.setWebLifecycleState', { state }, w.zaloTab)
  assert.ok(!result.error, result.error?.message)
}
const zaloTabId19 = w => w.run(w.sw, 'chrome.tabs.query({ url: ZALO_URLS }).then(t => t[0].id)')
/** Đóng băng tab rồi cho phần nền quên các tab, như vừa thức dậy. */
const frozen19 = async (w, id) => {
  await freeze19(w, 'frozen')
  assert.equal(await w.run(w.sw, `Promise.race([chrome.tabs.sendMessage(${id}, { type: 'probe' }).then(() => 'trả lời', () => 'lỗi'), new Promise(resolve => setTimeout(resolve, 1500, 'im lặng'))])`), 'im lặng', 'tab chưa đứng thật')
  await w.run(w.sw, 'tabs.clear(); tabsChecked = null; 1')
}
const SILENT19 = 'Tab Zalo đang mở chưa trả lời. Hãy bấm vào tab đó.'
const within19 = (w, session, expression, ms) => w.run(session, `Promise.race([Promise.resolve(${expression}), new Promise(resolve => setTimeout(resolve, ${ms}, 'QUÁ HẠN'))])`)

test('Chromium 1.19 tab đóng băng: Ngắt vẫn xoá mã máy, popup và bảng bên đều báo đã ngắt', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    await agree19(w)
    const page = await panel19(w)
    await frozen19(w, await zaloTabId19(w))
    // Một lượt chủ động đang giữ khoá và hỏi tab đúng lúc bấm Ngắt.
    await w.run(w.sw, "chrome.storage.local.remove(['nextActiveAt', 'friendPace', 'callLog']).then(() => { runActive(); return 1 })")
    await sleep(300)
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.run(w.popup, "document.querySelector('#disconnect-button').click()", true)
    await w.waitFor(async () => (await w.store('deviceToken')) === null, 'Ngắt chưa xoá mã máy', 15000)
    await w.waitFor(async () => (await w.run(page, 'document.body.textContent')).includes('Chưa kết nối'), 'bảng bên chưa báo đã ngắt', 15000)
    assert.doesNotMatch(await w.run(page, 'document.body.textContent'), /● Đã kết nối/)
    await w.waitFor(async () => !(await w.run(w.popup, 'document.body.innerText')).includes('Đã nối'), 'popup còn ghi Đã nối', 15000)
    for (const key of ['deviceToken', 'peopleShare', 'peopleSent', 'contactIds']) assert.equal(await w.store(key), null, key)
    // Chưa ghép mà tab duy nhất đang im lặng: chỉ vào tab đã mở, không bảo mở thêm.
    assert.equal((await w.state()).accountMissing, 'tab-silent')
  } finally { await w.close() }
})

test('Chromium 1.19 tab đóng băng: "Không đưa lên" tới CRM, công tắc hiện và bấm được; tan băng thì dùng lại tab, không tải lại', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const page = await panel19(w), id = await zaloTabId19(w)
    await w.run(w.zaloTab, 'window.__chuaTaiLai = 1')
    await frozen19(w, id)
    await press19(w, page, 'Không đưa lên')
    await w.waitFor(async () => await checked19(w, page) === 'false' && await w.run(page, `${SWITCH19}.getAttribute('aria-disabled') === 'false'`), 'công tắc còn mờ sau 10 giây', 10000)
    assert.equal((await w.state()).status, 'tab-silent')
    await w.waitFor(async () => (await w.run(w.popup, 'document.body.innerText')).includes(SILENT19), 'popup chưa nhắc bấm vào tab đang mở', 15000)
    assert.equal(w.crm.channel(UID19).share.choice, 'tu-choi')
    assert.equal(await w.run(w.sw, `tabs.get(${id})`), '', 'tab im lặng là tài khoản chưa rõ, không bị coi như không có')
    assert.equal(await w.run(w.sw, 'load().then(hiddenKnown)'), false)
    await freeze19(w, 'active')
    await w.waitFor(async () => await w.run(w.sw, `tabs.get(${id})`) === UID19, 'trả lời muộn chưa được ghi', 15000)
    assert.equal(await w.run(w.sw, 'load().then(hiddenKnown)'), true)
    assert.equal(await w.run(w.zaloTab, 'window.__chuaTaiLai'), 1)
  } finally { await w.close() }
})

test('Chromium 1.19 tab đóng băng cạnh một tab khoẻ: tin chờ không lên CRM; tan băng thì lên đúng một lần', { timeout: 200000 }, async () => {
  const w = await peopleWorld()
  try {
    const id = await zaloTabId19(w)
    w.crm.failMessages = 503
    const msgId = await push19(w)
    await w.waitFor(async () => w.crm.log.some(row => row.path === 'messages'), 'chưa thử gửi')
    await w.openZaloTab()
    await w.waitFor(async () => await w.run(w.sw, "chrome.storage.session.get('hiddenTabs').then(x => Object.values(x.hiddenTabs || {}).filter(Boolean).length)") === 2, 'tab thứ hai chưa báo danh sách ẩn', 30000)
    await frozen19(w, id)
    w.crm.failMessages = 0
    await w.setStore({ retryAt: 0 })
    assert.notEqual(await within19(w, w.sw, 'publicState().then(() => 1)', 10000), 'QUÁ HẠN', 'get-state treo theo tab')
    await w.run(w.sw, 'drain(); 1')
    await sleep(6000)
    assert.equal(w.crm.accepted.filter(row => row.messageId === msgId).length, 0, 'gửi khi chưa rõ tab đóng băng')
    await freeze19(w, 'active')
    await w.waitFor(() => w.crm.accepted.some(row => row.messageId === msgId), 'tan băng rồi tin vẫn chưa đi', 30000)
    await sleep(3000)
    assert.equal(w.crm.accepted.filter(row => row.messageId === msgId).length, 1)
    assert.equal(await w.run(w.sw, `tabs.get(${id})`), UID19)
  } finally { await w.close() }
})

test('Chromium 1.19 câu trả lời muộn của tài liệu cũ, tab đã đóng hay đã chuyển trang không đổi gì', { timeout: 150000 }, async () => {
  const w = await peopleWorld()
  try {
    const id = await zaloTabId19(w)
    // Lời hỏi tab bị giữ tay; "biến cố" xảy ra sau khi đã hết hạn chờ, rồi mới trả lời.
    await w.run(w.sw, `globalThis.__ask = chrome.tabs.sendMessage.bind(chrome.tabs); chrome.tabs.sendMessage = (tabId, message, ...rest) => message?.type === 'probe' ? new Promise(resolve => { globalThis.__late = resolve }) : __ask(tabId, message, ...rest); 1`)
    const late = async (event, answer) => {
      await w.run(w.sw, `tabs.clear(); tabsChecked = null; ensureTabs().then(() => 1)`)
      assert.equal(await w.run(w.sw, `tabs.get(${id})`), '')
      await w.run(w.sw, `${event}; __late(${JSON.stringify(answer)}); 1`)
      await sleep(500)
      return w.run(w.sw, `tabs.get(${id}) ?? 'không có'`)
    }
    const good = { hookReady: true, uid: UID19 }
    const doc = await w.run(w.sw, `docMem.get(${id})`)
    assert.ok(doc)
    assert.equal(await late(`touchTabVersion(${id})`, good), '', 'đã có sự kiện hay tab đã đóng')
    assert.equal(await late(`docMem.set(${id}, '')`, good), '', 'tab đã chuyển trang')
    await w.run(w.sw, `docMem.set(${id}, ${JSON.stringify(doc)}); 1`)
    assert.equal(await late('0', { ...good, docId: 'tai-lieu-cu' }), '', 'trả lời của tài liệu cũ')
    assert.equal(await late(`tabs.delete(${id})`, good), 'không có', 'tab đã bị bỏ')
    assert.equal(await late('0', { ...good, docId: doc }), UID19, 'trả lời đúng thì được ghi')
  } finally { await w.close() }
})
