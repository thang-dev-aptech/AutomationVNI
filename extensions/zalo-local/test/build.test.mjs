// Gói bản độc lập: quyền, tên sự kiện, mã tiện ích, và gói CRM không lẫn file của bản này.
import test from 'node:test'
import assert from 'node:assert/strict'
import { mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { buildLocal, LOCAL_FILES, LOCAL_KEY } from '../build.mjs'
import { buildRelease, DEV_KEY, extensionIdOf } from '../../zalo/scripts/build-extension.mjs'

const out = mkdtempSync(join(tmpdir(), 'zalo-local-build-'))
test.after(() => rmSync(out, { recursive: true, force: true }))
const local = buildLocal(out)
const files = readdirSync(local.dir, { recursive: true }).map(String)

test('manifest khong co dau vet CRM', () => {
  const manifest = JSON.parse(readFileSync(join(local.dir, 'manifest.json'), 'utf8'))
  assert.deepEqual(manifest.host_permissions, ['https://chat.zalo.me/*'])
  assert.deepEqual(manifest.permissions, ['storage', 'alarms', 'sidePanel', 'clipboardWrite', 'unlimitedStorage'])
  assert.deepEqual(manifest.content_security_policy, { extension_pages: "default-src 'self'; script-src 'self'; object-src 'none'; base-uri 'none'; img-src 'self' https://*.zadn.vn; connect-src 'none'" })
  assert.ok(!('externally_connectable' in manifest) && !('optional_host_permissions' in manifest))
  assert.doesNotMatch(JSON.stringify(manifest), /crm/i)
  assert.ok(!files.some(name => name.startsWith('popup.')))
})

test('ma tien ich khac ban CRM', () => {
  assert.equal(local.manifest.key, LOCAL_KEY)
  assert.notEqual(extensionIdOf(LOCAL_KEY), extensionIdOf(DEV_KEY))
})

test('ten su kien da doi het', () => {
  for (const name of files.filter(name => /\.(?:js|html)$/.test(name) && name !== 'gate.js')) assert.doesNotMatch(readFileSync(join(local.dir, name), 'utf8'), /crm-zalo-|__crmZalo/, name)
  const hook = readFileSync(join(local.dir, 'hook.js'), 'utf8')
  for (const name of ['vni-local-zalo-event', 'vni-local-zalo-command', 'vni-local-zalo-hook-v1', '__vniLocalZaloHook']) assert.ok(hook.includes(name), name)
})

test('goi CRM khong co file rieng', () => {
  const release = readdirSync(buildRelease(undefined, join(out, 'crm')).dir, { recursive: true }).map(String)
  for (const name of [...LOCAL_FILES.filter(name => !['crm-port.js', 'panel-profile.js'].includes(name)), 'db.js', 'start.html', 'manage.html']) assert.ok(!release.includes(name), name)
})
