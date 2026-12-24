// Kết nối một nút (kế hoạch 16/12/2026): danh sách CRM sinh ra đúng mọi chỗ, cổng nối chỉ nhận trang CRM thật,
// verifier/challenge như PKCE, và máy trạng thái của nút Kết nối không bao giờ mở tab Zalo thứ hai hay tải lại lúc đang gửi.
import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { createHash } from 'node:crypto'
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { ROOT, PACKAGE_FILES, buildManifest, buildRelease, devOutputs, extensionIdOf, originsFor, readOrigins, validateOrigins } from '../scripts/build-extension.mjs'

const require = createRequire(import.meta.url)
const core = require('../core.js')
const C = core
const ORIGINS = [
  { origin: 'http://localhost:5173', name: 'CRM (máy phát triển)', openPath: '/settings?tab=zalo-personal' },
  { origin: 'https://crm.vni.edu.vn', name: 'VNI CRM', openPath: '/settings?tab=zalo-personal' },
]
const ONE = [ORIGINS[1]]

test('manifest.json và crm-origins.js đã sinh lại đúng từ crm-origins.json', () => {
  const outputs = devOutputs()
  for (const [name, text] of Object.entries(outputs)) assert.equal(readFileSync(join(ROOT, name), 'utf8'), text, `${name} chưa sinh lại`)
  const manifest = JSON.parse(outputs['manifest.json'])
  assert.equal(extensionIdOf(manifest.key), 'naapfeeaajikgifjbacbondahhpgdlnh')
  for (const file of [...PACKAGE_FILES, 'assets/crm-logo.svg', 'fonts/fonts.css', ...Object.values(manifest.icons), ...Object.values(manifest.action.default_icon)]) {
    assert.ok(existsSync(join(ROOT, file)), `thiếu ${file}`)
  }
  const popup = readFileSync(join(ROOT, 'popup.html'), 'utf8')
  for (const ref of popup.matchAll(/(?:src|href)="([^"]+)"/g)) assert.ok(existsSync(join(ROOT, ref[1])), `popup.html trỏ tới ${ref[1]} không có`)
})

test('danh sách CRM: chỉ https đúng tên miền, hoặc localhost; không ký tự đại diện, không đường dẫn', () => {
  assert.equal(readOrigins().length >= 1, true)
  for (const origin of ['https://*.vni.edu.vn', 'https://crm.vni.edu.vn/', 'http://crm.vni.edu.vn', 'https://user@crm.vni.edu.vn', 'https://crm.vni.edu.vn/path', 'ftp://x.y']) {
    assert.throws(() => validateOrigins([{ origin, name: 'X', openPath: '/' }]), undefined, origin)
  }
  assert.throws(() => validateOrigins([ORIGINS[1], ORIGINS[1]]))
  assert.throws(() => validateOrigins([ORIGINS[0]]), /http chỉ dùng cho bản dev/)
  assert.doesNotThrow(() => validateOrigins([{ ...ORIGINS[0], devOnly: true }, ORIGINS[1]]))
})

test('bản phát hành: không localhost, không key, đủ file; không có địa chỉ thật thì từ chối dựng', () => {
  const list = [{ ...ORIGINS[0], devOnly: true }, ORIGINS[1]]
  const manifest = buildManifest({ name: 'x', version: '1.5.0', key: 'abc' }, list, { release: true })
  assert.equal(manifest.key, undefined)
  assert.deepEqual(manifest.host_permissions, ['https://chat.zalo.me/*', 'https://crm.vni.edu.vn/*'])
  assert.deepEqual(manifest.externally_connectable.matches, ['https://crm.vni.edu.vn/*'])
  assert.doesNotMatch(JSON.stringify(manifest), /localhost|127\.0\.0\.1/)
  assert.deepEqual(originsFor(list, true).map(item => item.origin), ['https://crm.vni.edu.vn'])
  assert.throws(() => buildManifest({ version: '1' }, [{ ...ORIGINS[0], devOnly: true }], { release: true }), /ít nhất một địa chỉ CRM/)
  const out = mkdtempSync(join(tmpdir(), 'vni-zalo-'))
  try {
    const { dir, file } = buildRelease(ROOT, out)
    assert.ok(existsSync(file))
    const built = JSON.parse(readFileSync(join(dir, 'manifest.json'), 'utf8'))
    assert.equal(built.key, undefined)
    assert.doesNotMatch(readFileSync(join(dir, 'manifest.json'), 'utf8') + readFileSync(join(dir, 'crm-origins.js'), 'utf8'), /localhost/)
    assert.ok(existsSync(join(dir, 'assets/crm-logo.svg')))
    assert.ok(!existsSync(join(dir, 'assets/README.md')))
  } finally { rmSync(out, { recursive: true, force: true }) }
})

test('cổng nối chỉ nhận trang CRM trong danh sách, khung chính, đúng tên cổng; tiện ích khác bị từ chối', () => {
  const good = { origin: 'https://crm.vni.edu.vn', url: 'https://crm.vni.edu.vn/settings', tab: { id: 3 }, frameId: 0 }
  assert.equal(C.isAllowedCrmSender(good, ORIGINS, 'vni-crm/1'), true)
  assert.equal(C.isAllowedCrmSender(good, ORIGINS, 'vni-crm/2'), false)
  assert.equal(C.isAllowedCrmSender({ ...good, origin: 'https://evil.example', url: 'https://evil.example/' }, ORIGINS, 'vni-crm/1'), false)
  assert.equal(C.isAllowedCrmSender({ ...good, frameId: 2 }, ORIGINS, 'vni-crm/1'), false)
  assert.equal(C.isAllowedCrmSender({ ...good, tab: undefined }, ORIGINS, 'vni-crm/1'), false)
  assert.equal(C.isAllowedCrmSender({ ...good, id: 'abcdefghijklmnopabcdefghijklmnop' }, ORIGINS, 'vni-crm/1'), false)
  assert.equal(C.isAllowedCrmSender({ ...good, url: 'https://other.example/' }, ORIGINS, 'vni-crm/1'), false)
  assert.equal(C.isAllowedCrmSender(null, ORIGINS, 'vni-crm/1'), false)
})

test('verifier 43 ký tự, challenge = base64url(SHA-256) như RFC 7636', async () => {
  assert.equal(await C.challengeOf('dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk'), 'E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM')
  const a = C.makeVerifier()
  assert.match(a, /^[A-Za-z0-9_-]{43}$/)
  assert.notEqual(a, C.makeVerifier())
  assert.match(C.makeRequestId(), /^[A-Za-z0-9_-]{16}$/)
})

test('tin qua cổng: chỉ đúng các trường, không UID, không chữ số dài, đọc tin trang gửi có kiểm dạng', () => {
  assert.deepEqual(C.portMessage('ready'), { type: 'ready', protocol: 1 })
  const request = C.portMessage('pair-request', { requestId: 'r'.repeat(16), challenge: 'c'.repeat(43), zaloName: 'Lan 0912 345 678\u0007', uid: '123', deviceToken: 'x' })
  assert.deepEqual(Object.keys(request).sort(), ['challenge', 'requestId', 'type', 'zaloName'])
  assert.equal(request.zaloName, 'Lan …')
  assert.doesNotMatch(JSON.stringify(C.portMessage('paired', { requestId: 'r'.repeat(16), zaloName: '+84 912345678 Lan' })), /\d{5}/)
  assert.throws(() => C.portMessage('device-token', {}))
  assert.deepEqual(C.readPortMessage({ type: 'hello', protocol: 1, canPair: true }), { type: 'hello', canPair: true })
  assert.deepEqual(C.readPortMessage({ type: 'hello', protocol: 1, canPair: 'yes' }), { type: 'hello', canPair: false })
  assert.equal(C.readPortMessage({ type: 'hello', protocol: 2 }), null)
  assert.equal(C.readPortMessage({ type: 'pair-token', requestId: 'r'.repeat(16), pairToken: 'short' }), null)
  assert.equal(C.readPortMessage({ type: 'pair-token', requestId: 'bad id!', pairToken: 'a'.repeat(43) }), null)
  assert.equal(C.readPortMessage({ type: 'pair-token', requestId: 'r'.repeat(16), pairToken: 'a'.repeat(43) }).pairToken, 'a'.repeat(43))
  assert.equal(C.readPortMessage({ type: 'pair-error', requestId: 'r'.repeat(16), reason: 'whatever' }).reason, 'crm-error')
  assert.equal(C.readPortMessage({ type: 'pair-error', requestId: 'r'.repeat(16), reason: 'no-permission' }).reason, 'no-permission')
})

const T0 = 1_000_000
const zaloTab = (patch = {}) => ({ id: 7, hookReady: true, uid: 'u1', complete: true, docId: 'doc-moi', ...patch })
const facts = (patch = {}) => ({
  now: T0, origins: ONE, zaloTabs: [zaloTab()], account: { uid: 'u1', name: 'Lan' }, paired: false, pairedUid: '',
  ports: [{ origin: 'https://crm.vni.edu.vn', canPair: true }], sending: false, hiddenKnown: false, ...patch,
})
const start = () => C.connectStart(null, T0, 'flow-1')
/** Luồng đã tải lại cả hai trang: phần còn lại của luồng chạy như thường. */
const reloaded = () => ({ ...start(), reloadedTab: true, reloadedDoc: 'doc-cu', reloadedCrm: true })
const CRM = 'https://crm.vni.edu.vn'

test('bấm Kết nối: tự tải lại tab Zalo rồi tab CRM, mỗi tab đúng một lần, xong mới xin token', () => {
  const old = zaloTab({ docId: 'doc-cu' })
  assert.deepEqual(C.connectStep(start(), facts({ zaloTabs: [old] })).actions, [{ type: 'reload-crm', origin: CRM }], 'chưa ghép mà trang Zalo đang chạy tốt: không tải lại, để giữ tin đã tải')
  assert.deepEqual(C.connectStep(start(), facts({ zaloTabs: [zaloTab({ uid: '' })], account: null })).actions, [{ type: 'reload-zalo', tabId: 7 }], 'chưa thấy tài khoản: tải lại một lần để trang báo lại')
  const kept0 = C.connectStep(start(), facts({ zaloTabs: [old] })).flow
  const paired0 = C.connectStep(kept0, facts({ zaloTabs: [old], paired: true, pairedUid: 'u1', now: T0 + 2000 }))
  assert.deepEqual([paired0.flow.step, paired0.actions], ['hidden', []], 'ghép xong giữa chừng cũng không quay lại tải tab Zalo')
  for (const paired of [false, true]) {
    const blank = C.connectStep(kept0, facts({ zaloTabs: [zaloTab({ docId: 'doc-cu', uid: '' })], paired, pairedUid: paired ? 'u1' : '', now: T0 + 2000 }))
    assert.equal(blank.actions.some(a => a.type === 'reload-zalo'), false, 'tab đã giữ mà tài khoản rỗng trong chốc lát: không tải lại')
  }
  let step = C.connectStep(start(), facts({ zaloTabs: [zaloTab({ docId: 'doc-cu', hookReady: false, uid: '', complete: true })] }))
  assert.deepEqual(step.actions, [{ type: 'reload-zalo', tabId: 7 }], 'tiện ích chưa chạy trong tab: tải lại')
  for (const docId of ['doc-cu', '']) {
    const wait = C.connectStep(step.flow, facts({ zaloTabs: [zaloTab({ docId })], now: T0 + 1000 }))
    assert.deepEqual([wait.flow.step, wait.actions], ['zalo-tab', []], 'trang cũ còn trả lời thì chưa tin')
  }
  const kept = C.connectStep(step.flow, facts({ zaloTabs: [old], now: T0 + 16000 }))
  assert.equal(kept.flow.step, 'crm', 'không tải lại được trang thì dùng trang đang có, không kẹt')
  step = C.connectStep(step.flow, facts({ now: T0 + 3000 }))
  assert.deepEqual(step.actions, [{ type: 'reload-crm', origin: CRM }], 'trang CRM đang nối: tải lại tại chỗ')
  assert.deepEqual(C.connectStep(step.flow, facts({ ports: [], now: T0 + 5000 })).actions, [], 'chờ trang CRM nối lại')
  const login = C.connectStep(step.flow, facts({ ports: [], now: T0 + 14000 }))
  assert.deepEqual(login.actions, [{ type: 'open-crm', origin: CRM, reload: false }], 'tải lại mà không nối (cần đăng nhập): đưa tab ra trước, không tải lại nữa')
  assert.deepEqual(C.connectStep(login.flow, facts({ ports: [], now: T0 + 30000 })).actions, [])
  step = C.connectStep(step.flow, facts({ now: T0 + 5000 }))
  assert.deepEqual(step.actions, [{ type: 'request-token', origin: CRM }])
  const again = C.connectEvent(step.flow, { type: 'token-error', reason: 'busy' }, T0 + 6000)
  assert.deepEqual(C.connectStep(again, facts({ now: T0 + 6000 })).actions, [{ type: 'request-token', origin: CRM }], 'xin token lại không kéo theo tải lại')
})

test('đã ghép rồi thì Kết nối chỉ tải lại tab Zalo; tab đang tải dở thì đợi, kẹt thì vẫn tải lại', () => {
  const paired = { paired: true, pairedUid: 'u1' }
  let step = C.connectStep(start(), facts(paired))
  assert.deepEqual(step.actions, [{ type: 'reload-zalo', tabId: 7 }])
  step = C.connectStep({ ...step.flow, reloadedDoc: 'doc-cu' }, facts({ ...paired, now: T0 + 3000 }))
  assert.deepEqual([step.flow.step, step.actions], ['hidden', []])
  const busy = { zaloTabs: [zaloTab({ hookReady: false, uid: '', complete: false, docId: '' })] }
  const wait = C.connectStep(start(), facts(busy))
  assert.deepEqual(wait.actions, [])
  assert.deepEqual(C.connectStep(wait.flow, facts({ ...busy, now: T0 + 16000 })).actions, [{ type: 'reload-zalo', tabId: 7 }])
})

test('chưa trang CRM nào nối: chỉ một CRM đang có tab thì dùng nó, không hỏi', () => {
  const none = { origins: ORIGINS, ports: [] }
  const flow = { ...reloaded(), reloadedCrm: false }
  assert.deepEqual(C.connectStep(flow, facts({ ...none, openOrigins: [ORIGINS[1].origin] })).actions, [{ type: 'open-crm', origin: ORIGINS[1].origin, reload: true }])
  assert.equal(C.connectStep(flow, facts({ ...none, openOrigins: ORIGINS.map(item => item.origin) })).flow.step, 'choose-crm')
  assert.equal(C.connectStep(flow, facts({ ...none, openOrigins: ['https://evil.example'] })).flow.step, 'choose-crm')
})

test('nút Kết nối: đủ điều kiện thì xin token ngay qua cổng của đúng CRM', () => {
  const { flow, actions } = C.connectStep(reloaded(), facts())
  assert.equal(flow.step, 'pairing')
  assert.equal(flow.zaloName, 'Lan')
  assert.deepEqual(actions, [{ type: 'request-token', origin: 'https://crm.vni.edu.vn' }])
  assert.equal(C.connectStart(flow, T0 + 5, 'flow-2'), flow, 'bấm hai lần không mở luồng thứ hai')
})

test('tab Zalo: không có thì mở đúng một tab; nhiều tab thì dừng, không đóng; tab cũ chưa có hook thì tải lại một lần, không khi đang gửi', () => {
  let step = C.connectStep(start(), facts({ zaloTabs: [] }))
  assert.deepEqual(step.actions, [{ type: 'open-zalo' }])
  step = C.connectStep(step.flow, facts({ zaloTabs: [], now: T0 + 1000 }))
  assert.deepEqual(step.actions, [], 'không mở tab Zalo thứ hai')
  assert.equal(C.connectStep(step.flow, facts({ zaloTabs: [], now: T0 + 181000 })).flow.error, 'zalo-timeout')
  const many = C.connectStep(start(), facts({ zaloTabs: [zaloTab(), zaloTab({ id: 8 })] }))
  assert.equal(many.flow.error, 'many-zalo-tabs')
  assert.deepEqual(many.actions, [])
  const sending = C.connectStep(start(), facts({ zaloTabs: [zaloTab({ hookReady: false, uid: '' })], sending: true }))
  assert.deepEqual(sending.actions, [], 'K5: không tải lại lúc có lượt gọi ở pha sending')
  assert.equal(sending.flow.wait, 'sending')
  const reload = C.connectStep(sending.flow, facts({ zaloTabs: [zaloTab({ hookReady: false, uid: '' })], now: T0 + 2000 }))
  assert.deepEqual(reload.actions, [{ type: 'reload-zalo', tabId: 7 }])
  assert.deepEqual(C.connectStep(reload.flow, facts({ zaloTabs: [zaloTab({ hookReady: false, uid: '' })], now: T0 + 4000 })).actions, [], 'chỉ tải lại một lần')
})

test('đăng nhập Zalo chờ 3 phút, CRM chờ 5 phút; nhiều CRM thì hỏi chọn; thiếu quyền thì báo sau vài giây', () => {
  const login = C.connectStep(reloaded(), facts({ zaloTabs: [zaloTab({ uid: '' })], account: null }))
  assert.equal(login.flow.step, 'zalo-account')
  assert.equal(C.connectStep(login.flow, facts({ zaloTabs: [zaloTab({ uid: '' })], account: null, now: T0 + 181000 })).flow.error, 'zalo-login-timeout')
  const crm = C.connectStep({ ...reloaded(), reloadedCrm: false }, facts({ ports: [] }))
  assert.deepEqual(crm.actions, [{ type: 'open-crm', origin: 'https://crm.vni.edu.vn', reload: true }])
  assert.deepEqual(C.connectStep(crm.flow, facts({ ports: [], now: T0 + 1000 })).actions, [], 'không mở tab CRM lần hai')
  assert.equal(C.connectStep(crm.flow, facts({ ports: [], now: T0 + 301000 })).flow.error, 'crm-timeout')
  const choose = C.connectStep(reloaded(), facts({ origins: ORIGINS, ports: [] }))
  assert.equal(choose.flow.step, 'choose-crm')
  assert.deepEqual(choose.flow.choices, ORIGINS.map(item => item.origin))
  const both = C.connectStep(reloaded(), facts({ origins: ORIGINS, ports: [{ origin: ORIGINS[0].origin, canPair: true }, { origin: ORIGINS[1].origin, canPair: true }] }))
  assert.equal(both.flow.step, 'choose-crm', 'nhiều tab CRM khác địa chỉ: hỏi, không đoán')
  assert.equal(C.connectEvent(both.flow, { type: 'choose', origin: 'https://evil.example' }, T0), both.flow)
  const chosen = C.connectEvent(both.flow, { type: 'choose', origin: ORIGINS[0].origin }, T0)
  assert.deepEqual(C.connectStep(chosen, facts({ origins: ORIGINS, ports: [{ origin: ORIGINS[0].origin, canPair: true }] })).actions, [{ type: 'request-token', origin: ORIGINS[0].origin }])
  const noPermission = C.connectStep(reloaded(), facts({ ports: [{ origin: 'https://crm.vni.edu.vn', canPair: false }] }))
  assert.equal(noPermission.flow.step, 'crm')
  assert.equal(C.connectStep(noPermission.flow, facts({ ports: [{ origin: 'https://crm.vni.edu.vn', canPair: false }], now: T0 + 6000 })).flow.error, 'no-permission')
  assert.equal(C.connectStep({ ...reloaded(), reloadedCrm: false }, facts({ ports: [{ origin: 'https://evil.example', canPair: true }] })).actions[0].type, 'open-crm', 'cổng lạ không tính')
})

test('kết quả ghép: 409 mở cảnh báo tài khoản mới, đồng ý thì xin token mới; 403 kênh đã ngắt; thành công chờ chat ẩn', () => {
  const pairing = C.connectStep(reloaded(), facts()).flow
  const confirm = C.connectEvent(pairing, { type: 'pair-result', status: 409, errorCode: 'can-xac-nhan-tai-khoan-moi' }, T0)
  assert.equal(confirm.step, 'confirm-new')
  assert.deepEqual(C.connectStep(confirm, facts()).actions, [], 'chưa đồng ý thì không xin token')
  const agreed = C.connectEvent(confirm, { type: 'confirm-new' }, T0)
  assert.equal(agreed.confirmNew, true)
  const again = C.connectStep(agreed, facts())
  assert.equal(again.actions[0].type, 'request-token')
  assert.equal(C.connectEvent(again.flow, { type: 'pair-result', status: 409, errorCode: 'can-xac-nhan-tai-khoan-moi' }, T0).step, 'error', 'đã đồng ý mà vẫn 409 thì dừng')
  assert.equal(C.connectEvent(pairing, { type: 'pair-result', status: 403, errorCode: 'kenh-da-ngat-can-admin' }, T0).error, 'channel-disabled')
  const purging = C.connectEvent(pairing, { type: 'pair-result', status: 409, errorCode: 'dang-xoa-lich-su' }, T0)
  assert.equal(purging.step, 'error', 'CRM đang xoá lịch sử: dừng, không tự thử lại')
  assert.equal(purging.error, 'purge-in-progress')
  assert.equal(C.connectEvent({ ...pairing, confirmNew: true }, { type: 'pair-result', status: 409, errorCode: 'dang-xoa-lich-su' }, T0).error, 'purge-in-progress')
  assert.equal(C.connectEvent(pairing, { type: 'pair-result', status: 401 }, T0).error, 'pair-invalid')
  assert.equal(C.connectEvent(pairing, { type: 'pair-result', status: 0 }, T0).error, 'network')
  assert.equal(C.connectEvent(pairing, { type: 'token-error', reason: 'busy' }, T0).step, 'crm')
  assert.equal(C.connectEvent(pairing, { type: 'token-error', reason: 'no-permission' }, T0).error, 'no-permission')
  assert.equal(C.connectEvent(pairing, { type: 'cancel' }, T0).step, 'cancelled')
  const hidden = C.connectEvent(pairing, { type: 'pair-result', status: 200 }, T0)
  assert.equal(hidden.step, 'hidden')
  const paired = { paired: true, pairedUid: 'u1' }
  assert.equal(C.connectStep(hidden, facts({ ...paired, hiddenKnown: true })).flow.step, 'done')
  const slow = C.connectStep(hidden, facts({ ...paired, now: T0 + 61000 }))
  assert.deepEqual(slow.actions, [{ type: 'reload-zalo', tabId: 7, why: 'hidden' }], 'chờ chat ẩn quá 60 giây: tải lại một lần')
  assert.equal(C.connectStep(slow.flow, facts({ ...paired, now: T0 + 122000 })).flow.note, 'hidden-slow')
  assert.deepEqual(C.connectStep(hidden, facts({ ...paired, now: T0 + 61000, sending: true })).actions, [], 'K5')
  assert.equal(C.connectStep(reloaded(), facts({ paired: true, pairedUid: 'other' })).flow.error, 'wrong-account', 'đã ghép tài khoản khác thì không ghép chồng')
})

test('1.14.0: Bootstrap nằm trong gói, đúng bản gốc 5.3.9; trang của tiện ích không nạp gì từ mạng', () => {
  const css = readFileSync(join(ROOT, 'vendor/bootstrap.min.css'))
  assert.match(css.toString('utf8', 0, 200), /Bootstrap\s+v5\.3\.9/)
  assert.equal(createHash('sha256').update(css).digest('hex'), '9caac977a0af0c2229abd397eee3345899c4020da2a1a0b711c1cc543fe3719d')
  assert.ok(existsSync(join(ROOT, 'vendor/BOOTSTRAP-LICENSE.txt')))
  for (const page of ['panel.html', 'popup.html']) {
    const html = readFileSync(join(ROOT, page), 'utf8')
    const links = [...html.matchAll(/(?:href|src)="([^"]+)"/g)].map(x => x[1])
    for (const link of links) { assert.doesNotMatch(link, /^(?:[a-z]+:|\/\/)/i); assert.ok(existsSync(join(ROOT, link)), link) }
    assert.ok(links.indexOf('vendor/bootstrap.min.css') < links.indexOf('ui.css') && links.includes('ui.js'), page)
  }
})
