import test from 'node:test'
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'

const load = createRequire(import.meta.url)
load('../../zalo/core.js'); load('../ledger.js')
const { decide, settle } = globalThis.ZaloLedger
const NONE = { haltReason: null, haltSeq: 0 }, NOON = Date.parse('2026-12-31T05:00:00Z'), HOUR = 3600000
const row = (grantedAt, extra = {}) => ({ uid: 'a', nonce: `n${grantedAt}`, kind: 'group-history', grantedAt, notAfter: grantedAt + 10000, outcome: 'done', errorCode: null, ...extra })
const ask = (calls, extra = {}) => decide({ calls, halt: NONE, kind: 'group-history', nonce: 'moi', now: NOON, ...extra })

test('dang dung an toan thi khong cap', () => assert.equal(ask([], { halt: { haltReason: 'loi-zalo-1', haltSeq: 3 } }).reason, 'dung-an-toan'))
test('cach luot truoc 15 giay', () => {
  assert.deepEqual([ask([row(NOON - 14999)]).reason, ask([row(NOON - 14999)]).retryAfterMs], ['qua-som', 1])
  assert.equal(ask([row(NOON - 15000)]).ok, true)
})
test('luot dang mo thi cho', () => {
  assert.equal(ask([row(NOON - 74999, { outcome: null })]).reason, 'dang-co-luot')
  assert.equal(ask([row(NOON - 74999, { outcome: null })]).retryAfterMs, 1)
})
test('luot bo do chot unknown va dung', () => {
  const out = ask([row(NOON - 75000, { outcome: null })])
  assert.deepEqual([out.ok, out.reason, out.expire.outcome, out.halt], [false, 'dung-an-toan', 'unknown', { haltReason: 'khong-ro-ket-qua', haltSeq: 1 }])
})
test('loai im lang khong dung', () => {
  const open = ask([row(NOON - 75000, { outcome: null, kind: 'contact-list' })])
  assert.deepEqual([open.ok, open.expire.outcome, open.halt], [true, 'unknown', NONE])
  assert.deepEqual(settle({ call: row(NOON, { outcome: null, kind: 'old-messages' }), halt: NONE, outcome: 'zalo-error', errorCode: 5 }).halt, NONE)
})
test('60 luot moi gio, tinh ca 5 giay du phong', () => {
  const calls = Array.from({ length: 60 }, (_, i) => row(NOON - 1000000 + i * 15000)), oldest = calls[0].notAfter
  assert.equal(ask(calls, { now: oldest + HOUR + 5000 }).reason, 'het-han-gio')
  assert.equal(ask(calls, { now: oldest + HOUR + 5000 }).retryAfterMs, 1)
  assert.equal(ask(calls, { now: oldest + HOUR + 5001 }).ok, true)
})
test('200 luot moi ngay', () => {
  const calls = Array.from({ length: 200 }, (_, i) => row(NOON - 11 * HOUR + i * 100000))
  assert.equal(ask(calls.slice(1)).ok, true)
  assert.equal(ask(calls).reason, 'het-han-ngay')
})
test('tran rieng theo loai', () => {
  for (const [kind, limit] of [['contact-list', 5], ['group-list', 5], ['old-messages', 30], ['group-members', 60]]) {
    const calls = Array.from({ length: limit }, (_, i) => row(NOON - 9 * HOUR + i * 400000, { kind }))
    assert.equal(ask(calls.slice(1), { kind }).ok, true, kind)
    assert.equal(ask(calls, { kind }).reason, 'het-han-ngay', kind)
    assert.equal(ask(calls).ok, true, kind)
  }
})
test('ngay theo gio Viet Nam', () => {
  const calls = Array.from({ length: 5 }, (_, i) => row(NOON + i * 20000, { kind: 'contact-list' }))
  const late = ask(calls, { kind: 'contact-list', now: Date.parse('2026-12-31T16:59:40Z') })
  assert.equal(late.reason, 'het-han-ngay')
  assert.equal(ask([], { now: Date.parse('2026-12-31T16:59:59Z') }).reason, 'qua-som') // không cấp vắt qua 0 giờ
  assert.equal(ask([], { now: Date.parse('2026-12-31T16:59:45Z') }).ok, true)
  assert.equal(ask(calls, { kind: 'contact-list', now: Date.parse('2026-12-31T17:00:00Z') }).ok, true)
})
test('nonce da dung', () => assert.equal(ask([row(NOON - 60000, { nonce: 'moi' })]).reason, 'da-dung'))
test('bao lai ket qua', () => {
  const first = settle({ call: row(NOON, { outcome: null }), halt: NONE, outcome: 'zalo-error', errorCode: 221 })
  assert.deepEqual([first.status, first.halt], [200, { haltReason: 'loi-zalo-221', haltSeq: 1 }])
  const again = settle({ call: first.call, halt: first.halt, outcome: 'zalo-error', errorCode: 221 })
  assert.deepEqual([again.status, again.halt.haltSeq], [200, 1])
  assert.equal(settle({ call: null, halt: NONE, outcome: 'done' }).status, 404)
})
test('bao ket qua sau khi da chot unknown', () => {
  const { expire, halt } = ask([row(NOON - 75000, { outcome: null })])
  const late = settle({ call: expire, halt, outcome: 'done' })
  assert.deepEqual([late.status, late.call.outcome, late.halt], [409, 'unknown', halt])
})
