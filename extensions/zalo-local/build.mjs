#!/usr/bin/env node
// Dựng gói bản độc lập: phần Zalo dùng chung lấy từ extensions/zalo, phần thay CRM lấy từ thư mục này.
//
//   node extensions/zalo-local/build.mjs        dựng dist/local (nạp thẳng vào Chrome) và dist/vni-zalo-doc-lap-<phiên bản>.zip
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, posix, relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { originsScript, PACKAGE_DIRS, PACKAGE_FILES, ROOT as SHARED, zip } from '../zalo/scripts/build-extension.mjs'

export const ROOT = dirname(fileURLToPath(import.meta.url))
/** Khoá công khai cố định, để mã tiện ích không đổi giữa các lần cài. Khoá riêng không được lưu ở đâu. */
export const LOCAL_KEY = JSON.parse(readFileSync(join(ROOT, 'manifest.json'), 'utf8')).key
export const ORIGIN = 'https://zalo-local.invalid'
/** File của riêng bản này. File trùng tên thì thay file của bản CRM. */
export const LOCAL_FILES = ['gate.js', 'db.js', 'tables.js', 'chats.js', 'ledger.js', 'customers.js', 'replies.js', 'crm-port.js', 'panel-profile.js', 'start.html', 'start.js', 'manage.html', 'manage.css', 'manage.js', 'manage-files.js', 'backup.js', 'measured.js', 'measure.js', 'shortcut-core.js', 'shortcut.js']
const NOT_SHARED = new Set(['manifest.json', 'crm-origins.js', 'crm-port.js', 'panel-profile.js', 'popup.html', 'popup.css', 'popup.js', 'assets/crm-logo.svg'])
/** Hai bản có thể chạy trên cùng một trang Zalo: tên sự kiện và cờ của bản này phải khác. */
const RENAMED = new Set(['hook.js', 'bridge.js'])
const rename = text => text.replaceAll('crm-zalo-', 'vni-local-zalo-').replaceAll('__crmZaloReadHook', '__vniLocalZaloHook')

const walk = (root, sub) => existsSync(join(root, sub)) ? readdirSync(join(root, sub)).sort().flatMap(name => {
  const path = `${sub}/${name}`
  return statSync(join(root, path)).isDirectory() ? walk(root, path) : /\.(?:md|sh)$/i.test(name) ? [] : [path]
}) : []

/** Mọi file được nhắc trong manifest, `importScripts` và thẻ script/link/img của trang HTML. */
const mentioned = (files, manifest) => {
  const found = [manifest.background.service_worker, ...Object.values(manifest.icons), ...Object.values(manifest.action.default_icon), ...manifest.content_scripts.flatMap(item => item.js)]
  for (const [name, data] of files) {
    const text = /\.(?:js|html)$/.test(name) ? data.toString('utf8') : ''
    for (const [, list] of text.matchAll(/^\s*importScripts\(([^)]*)\)/gm)) found.push(...[...list.matchAll(/'([^']+)'/g)].map(match => match[1]))
    if (name.endsWith('.html')) for (const [, path] of text.matchAll(/<(?:script|link|img)\b[^>]*?\b(?:src|href)="([^":]+)"/g)) found.push(posix.normalize(path))
  }
  return found
}

export function buildLocal(out = join(ROOT, 'dist')) {
  const manifest = JSON.parse(readFileSync(join(ROOT, 'manifest.json'), 'utf8'))
  const files = new Map([['manifest.json', Buffer.from(`${JSON.stringify(manifest, null, 2)}\n`)], ['crm-origins.js', Buffer.from(originsScript([{ origin: ORIGIN, name: 'Máy này', openPath: '/' }], true))]])
  const shared = [...PACKAGE_FILES, ...PACKAGE_DIRS.filter(sub => sub !== 'icons').flatMap(sub => walk(SHARED, sub))]
  for (const name of shared.filter(name => !NOT_SHARED.has(name))) {
    const data = readFileSync(join(SHARED, name))
    files.set(name, RENAMED.has(name) ? Buffer.from(rename(data.toString('utf8'))) : data)
  }
  for (const name of [...LOCAL_FILES, ...walk(ROOT, 'icons')]) files.set(name, readFileSync(join(ROOT, name)))
  for (const [name, data] of files) if (name !== 'gate.js' && /crm-zalo-|__crmZalo/.test(data.toString('latin1'))) throw new Error(`Còn tên sự kiện của bản CRM trong ${name}`)
  const missing = [...new Set(mentioned(files, manifest))].filter(name => !files.has(name))
  if (missing.length) throw new Error(`Thiếu trong gói: ${missing.join(', ')}`)
  const dir = join(out, 'local')
  rmSync(dir, { recursive: true, force: true })
  for (const [name, data] of files) { mkdirSync(dirname(join(dir, name)), { recursive: true }); writeFileSync(join(dir, name), data) }
  const file = join(out, `vni-zalo-doc-lap-${manifest.version}.zip`)
  writeFileSync(file, zip([...files].map(([name, data]) => ({ name, data }))))
  return { dir, file, manifest }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  try { const { file, manifest } = buildLocal(); console.log(`Đã dựng bản độc lập ${manifest.version}: ${relative(process.cwd(), file)}`) } catch (error) { console.error(error.message); process.exit(1) }
}
