#!/usr/bin/env node
// Sinh mọi chỗ phụ thuộc danh sách địa chỉ CRM từ một nguồn duy nhất: crm-origins.json (kế hoạch 16/12/2026, mục A2).
//
//   node extensions/zalo/scripts/build-extension.mjs           ghi manifest.json và crm-origins.js bản dev (có `key`, có localhost)
//   node extensions/zalo/scripts/build-extension.mjs --check   chỉ so, lệch thì báo lỗi (dùng trong test và CI)
//   node extensions/zalo/scripts/build-extension.mjs --release dựng dist/release và dist/vni-zalo-<phiên bản>.zip
//                                                              (không `key`, không mục devOnly; từ chối khi không còn địa chỉ nào)
//
// Không ai sửa tay host_permissions, externally_connectable, connect-src hay crm-origins.js.
import { createHash } from 'node:crypto'
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, relative } from 'node:path'
import { fileURLToPath } from 'node:url'
import { deflateRawSync } from 'node:zlib'

export const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..')
export const ZALO_MATCH = 'https://chat.zalo.me/*'
/** File đóng gói vào bản phát hành. Thư mục test, scripts, dist và README không vào gói. */
export const PACKAGE_FILES = ['manifest.json', 'background.js', 'send.js', 'core.js', 'crm-origins.js', 'crm-port.js', 'hook.js', 'bridge.js', 'popup.html', 'popup.css', 'popup.js', 'panel.html', 'icons.js', 'panel-profile.js', 'panel.js', 'panel-home.js', 'panel-friends.js', 'panel-members.js', 'sheet.js', 'panel.css', 'ui.css', 'ui.js']
export const PACKAGE_DIRS = ['assets', 'fonts', 'icons', 'vendor']

const ORIGIN = /^(?:https:\/\/[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+|http:\/\/(?:localhost|127\.0\.0\.1)(?::\d{1,5})?)$/

/** Kiểm tra nguồn: origin đúng dạng (https, không ký tự đại diện, không đường dẫn), http chỉ cho localhost và phải devOnly. */
export function validateOrigins(list) {
  if (!Array.isArray(list) || list.length === 0) throw new Error('crm-origins.json phải là mảng có ít nhất một mục')
  const seen = new Set()
  for (const item of list) {
    const keys = Object.keys(item || {}).sort()
    for (const key of keys) if (!['devOnly', 'name', 'openPath', 'origin'].includes(key)) throw new Error(`Khoá lạ trong crm-origins.json: ${key}`)
    if (typeof item.origin !== 'string' || !ORIGIN.test(item.origin)) throw new Error(`Địa chỉ CRM không hợp lệ: ${item?.origin}`)
    if (new URL(item.origin).origin !== item.origin) throw new Error(`Địa chỉ CRM phải là origin gọn: ${item.origin}`)
    if (item.origin.startsWith('http:') && item.devOnly !== true) throw new Error(`http chỉ dùng cho bản dev: ${item.origin}`)
    if (typeof item.name !== 'string' || !item.name.trim() || item.name.length > 60) throw new Error(`Thiếu tên CRM: ${item.origin}`)
    if (typeof item.openPath !== 'string' || !/^\/[A-Za-z0-9/_?=&.-]*$/.test(item.openPath) || item.openPath.startsWith('//')) throw new Error(`openPath không hợp lệ: ${item.origin}`)
    if ('devOnly' in item && typeof item.devOnly !== 'boolean') throw new Error(`devOnly phải là true/false: ${item.origin}`)
    if (seen.has(item.origin)) throw new Error(`Trùng địa chỉ: ${item.origin}`)
    seen.add(item.origin)
  }
  return list
}

export const readOrigins = () => validateOrigins(JSON.parse(readFileSync(join(ROOT, 'crm-origins.json'), 'utf8')))
export const originsFor = (list, release) => list.filter(item => !(release && item.devOnly)).map(({ origin, name, openPath }) => ({ origin, name, openPath }))

/** Khoá công khai cố định của bản dev (chỉ khoá công khai, không có khoá riêng): ID tiện ích giải nén không đổi giữa các lần cài. */
export const DEV_KEY = 'MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAkb8MJNsq/i6S9va0aodUkLsGce6tiaQpalEgtANY+E/JbyEk0EDgO16RYQIwrgXVHxwKJNimdwPgOLOZVs3JnTw4Pr7RMV4wp2dahnw21PIlfHomDJ1cffuvykZCuEz9QFFvLcK6z2tQqLyYiKK2JXsQqmKyJKus3Q/ZRHdWoM5TyLwXw1Ki0u27e5LwSkMHRDuhrx9xSk73hYc1d4nmG4qTu4Xlzes7GwVyEFQjbpcJ5q9zFtszeHdo3iKpz72Hu/JRH9y43vf1viZEX3xoidaNSwTcapebBdYMADmd5MS3nX+fbtkELkOGSfnO4usPEML267B34RP+tq7VRuSyNwIDAQAB'
/** ID Chrome tính từ khoá công khai: 32 ký tự đầu của SHA-256 (hex) đổi 0-f thành a-p. */
export const extensionIdOf = key => createHash('sha256').update(Buffer.from(key, 'base64')).digest('hex').slice(0, 32)
  .replace(/[0-9a-f]/g, c => String.fromCharCode(97 + parseInt(c, 16)))

const CSP_BASE = "default-src 'self'; script-src 'self'; object-src 'none'; base-uri 'none'; img-src 'self' https://*.zadn.vn"

/** Manifest sinh từ manifest hiện có và danh sách địa chỉ. Bản phát hành bỏ `key` và mục devOnly. */
export function buildManifest(manifest, list, { release = false } = {}) {
  const origins = originsFor(list, release).map(item => item.origin)
  if (release && origins.length === 0) throw new Error('Bản phát hành cần ít nhất một địa chỉ CRM không phải devOnly trong crm-origins.json')
  const next = { ...manifest }
  delete next.key
  delete next.optional_host_permissions
  next.host_permissions = [ZALO_MATCH, ...origins.map(origin => `${origin}/*`)]
  next.externally_connectable = { matches: origins.map(origin => `${origin}/*`) }
  next.content_security_policy = { extension_pages: `${CSP_BASE}; connect-src ${origins.join(' ')}` }
  if (!release) next.key = manifest.key || DEV_KEY
  return next
}

export const originsScript = (list, release) =>
  `// File sinh tự động từ crm-origins.json bởi scripts/build-extension.mjs. Không sửa tay.\n'use strict'\nglobalThis.ZaloCrmOrigins = Object.freeze(${JSON.stringify(originsFor(list, release), null, 2)}.map(Object.freeze))\n`

const json = value => `${JSON.stringify(value, null, 2)}\n`

// ── Zip tối giản (chỉ deflate, không mật khẩu, không thư mục rỗng) ─────────────────────
const CRC_TABLE = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0 })
const crc32 = bytes => { let c = 0xffffffff; for (const b of bytes) c = CRC_TABLE[(c ^ b) & 0xff] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0 }
export function zip(entries) {
  const locals = []
  const centrals = []
  let offset = 0
  for (const { name, data } of entries) {
    const nameBytes = Buffer.from(name, 'utf8')
    const packed = deflateRawSync(data)
    const crc = crc32(data)
    const local = Buffer.alloc(30)
    local.writeUInt32LE(0x04034b50, 0); local.writeUInt16LE(20, 4); local.writeUInt16LE(0x0800, 6); local.writeUInt16LE(8, 8)
    local.writeUInt32LE(0, 10); local.writeUInt32LE(crc, 14); local.writeUInt32LE(packed.length, 18); local.writeUInt32LE(data.length, 22)
    local.writeUInt16LE(nameBytes.length, 26); local.writeUInt16LE(0, 28)
    locals.push(local, nameBytes, packed)
    const central = Buffer.alloc(46)
    central.writeUInt32LE(0x02014b50, 0); central.writeUInt16LE(20, 4); central.writeUInt16LE(20, 6); central.writeUInt16LE(0x0800, 8); central.writeUInt16LE(8, 10)
    central.writeUInt32LE(0, 12); central.writeUInt32LE(crc, 16); central.writeUInt32LE(packed.length, 20); central.writeUInt32LE(data.length, 24)
    central.writeUInt16LE(nameBytes.length, 28); central.writeUInt32LE(offset, 42)
    centrals.push(central, nameBytes)
    offset += 30 + nameBytes.length + packed.length
  }
  const centralSize = centrals.reduce((sum, b) => sum + b.length, 0)
  const end = Buffer.alloc(22)
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(entries.length, 8); end.writeUInt16LE(entries.length, 10)
  end.writeUInt32LE(centralSize, 12); end.writeUInt32LE(offset, 16)
  return Buffer.concat([...locals, ...centrals, end])
}

const walk = dir => existsSync(dir) ? readdirSync(dir).sort().flatMap(name => {
  const path = join(dir, name)
  return statSync(path).isDirectory() ? walk(path) : [path]
}) : []

export function devOutputs(root = ROOT) {
  const list = readOrigins()
  const manifest = JSON.parse(readFileSync(join(root, 'manifest.json'), 'utf8'))
  return { 'manifest.json': json(buildManifest(manifest, list)), 'crm-origins.js': originsScript(list, false) }
}

export function buildRelease(root = ROOT, out = join(root, 'dist')) {
  const list = readOrigins()
  const manifest = buildManifest(JSON.parse(readFileSync(join(root, 'manifest.json'), 'utf8')), list, { release: true })
  const dir = join(out, 'release')
  rmSync(dir, { recursive: true, force: true })
  mkdirSync(dir, { recursive: true })
  const entries = []
  for (const name of PACKAGE_FILES) {
    const data = name === 'manifest.json' ? Buffer.from(json(manifest)) : name === 'crm-origins.js' ? Buffer.from(originsScript(list, true)) : readFileSync(join(root, name))
    writeFileSync(join(dir, name), data)
    entries.push({ name, data })
  }
  for (const sub of PACKAGE_DIRS) {
    for (const path of walk(join(root, sub)).filter(path => !/\.(?:md|sh)$/i.test(path))) {
      const name = relative(root, path).split('\\').join('/')
      mkdirSync(dirname(join(dir, name)), { recursive: true })
      copyFileSync(path, join(dir, name))
      entries.push({ name, data: readFileSync(path) })
    }
  }
  const file = join(out, `vni-zalo-${manifest.version}.zip`)
  writeFileSync(file, zip(entries))
  return { dir, file, manifest }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  const arg = process.argv[2] || ''
  try {
    if (arg === '--release') {
      const { file, manifest } = buildRelease()
      console.log(`Đã dựng bản phát hành ${manifest.version}: ${relative(process.cwd(), file)}`)
      console.log(`Địa chỉ CRM: ${manifest.externally_connectable.matches.join(', ')}`)
    } else {
      const outputs = devOutputs()
      const stale = Object.entries(outputs).filter(([name, text]) => !existsSync(join(ROOT, name)) || readFileSync(join(ROOT, name), 'utf8') !== text).map(([name]) => name)
      if (arg === '--check') {
        if (stale.length) { console.error(`Chưa sinh lại từ crm-origins.json: ${stale.join(', ')}. Chạy node extensions/zalo/scripts/build-extension.mjs`); process.exit(1) }
        console.log('manifest.json và crm-origins.js khớp crm-origins.json.')
      } else {
        for (const name of stale) writeFileSync(join(ROOT, name), outputs[name])
        console.log(stale.length ? `Đã ghi ${stale.join(', ')}.` : 'Không có gì thay đổi.')
        console.log(`ID tiện ích bản dev: ${extensionIdOf(JSON.parse(outputs['manifest.json']).key)}`)
      }
    }
  } catch (error) {
    console.error(error.message)
    process.exit(1)
  }
}
