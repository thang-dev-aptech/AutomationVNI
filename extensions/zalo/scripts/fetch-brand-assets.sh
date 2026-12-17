#!/usr/bin/env bash
# Chép logo và font từ https://vni.edu.vn vào tiện ích (kế hoạch 16/12/2026, mục D "Nguồn logo và font").
# Chạy từ thư mục gốc của repository, trên máy có mạng:  bash extensions/zalo/scripts/fetch-brand-assets.sh
# Chỉ tải từ vni.edu.vn. Không gửi gì lên đâu. Xong thì xem lại thay đổi bằng git diff trước khi commit.
set -euo pipefail
site="https://vni.edu.vn"
ext="extensions/zalo"
[ -f "$ext/manifest.json" ] || { echo "Hãy chạy từ thư mục gốc của repository." >&2; exit 1; }
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
mkdir -p "$ext/assets" "$ext/fonts" "$tmp/raw"

echo "1/3 Logo"
for f in logovni.png logo-vni-header.webp logo-vni-footer.png; do
  curl -fsSL --proto '=https' "$site/$f" -o "$tmp/raw/$f"
done
cp "$tmp/raw/logovni.png" "$ext/assets/vni-logo.png"
cp "$tmp/raw/logo-vni-header.webp" "$tmp/raw/logo-vni-footer.png" "$ext/assets/"

echo "2/3 Font"
curl -fsSL --proto '=https' "$site/" -o "$tmp/index.html"
grep -oE '/_next/static/css/[A-Za-z0-9._/-]+\.css' "$tmp/index.html" | sort -u > "$tmp/css.txt" || true
: > "$tmp/all.css"
while read -r css; do curl -fsSL --proto '=https' "$site$css" >> "$tmp/all.css"; echo >> "$tmp/all.css"; done < "$tmp/css.txt"
# Đọc các khối @font-face: tên họ font, độ đậm, file woff2. Chỉ lấy 400, 500, 700 và các khối có bộ chữ tiếng Việt hoặc Latin.
node - "$tmp/all.css" "$ext/fonts" "$site" <<'NODE'
const fs = require('fs'); const path = require('path'); const { execFileSync } = require('child_process')
const [css, outDir, site] = process.argv.slice(2)
const text = fs.readFileSync(css, 'utf8')
const blocks = [...text.matchAll(/@font-face\s*{([^}]*)}/g)].map(m => m[1])
const pick = (b, k) => (b.match(new RegExp(`${k}\\s*:\\s*([^;]+)`)) || [])[1]?.trim() || ''
const families = new Set(); const faces = []
for (const b of blocks) {
  const family = pick(b, 'font-family').replace(/["']/g, ''); const weight = pick(b, 'font-weight') || '400'
  const url = (b.match(/url\(([^)]+\.woff2)\)/) || [])[1]?.replace(/["']/g, '')
  const range = pick(b, 'unicode-range')
  if (!url || !['400', '500', '700'].includes(weight)) continue
  if (range && !/U\+0000|U\+0102|U\+1EA0/i.test(range)) continue // chỉ Latin và tiếng Việt
  families.add(family)
  const file = `vni-${weight}-${faces.length}.woff2`
  const src = new URL(url, site + '/').href
  if (!src.startsWith(site + '/')) continue
  execFileSync('curl', ['-fsSL', '--proto', '=https', src, '-o', path.join(outDir, file)])
  faces.push(`@font-face { font-family: "VNI Sans"; font-style: normal; font-weight: ${weight}; font-display: swap; src: url("${file}") format("woff2");${range ? ` unicode-range: ${range};` : ''} }`)
}
if (!faces.length) { console.log('Không thấy @font-face nào trên trang: popup giữ font dự phòng.'); process.exit(0) }
fs.writeFileSync(path.join(outDir, 'fonts.css'), `/* Chép từ ${site} bằng scripts/fetch-brand-assets.sh. Họ font gốc: ${[...families].join(', ')} */\n${faces.join('\n')}\n`)
console.log(`Đã chép ${faces.length} file font. Họ font gốc trên trang: ${[...families].join(', ')}`)
console.log('Nếu đó là Roboto hoặc một font Google khác: thêm file giấy phép của font (Apache 2.0 hoặc OFL) vào extensions/zalo/fonts/.')
console.log('Nếu là font thương mại: xoá các file .woff2 vừa chép và trả fonts.css về bản tạm.')
NODE

echo "3/3 Biểu tượng"
if command -v magick >/dev/null 2>&1; then
  for s in 16 32 48 128; do
    magick "$ext/assets/vni-logo.png" -trim -resize "${s}x${s}" -background none -gravity center -extent "${s}x${s}" "$ext/icons/icon-$s.png"
  done
  echo "Đã dựng biểu tượng từ logo. Xem lại: ở 16 px chữ EDUCATION không đọc được, nên cắt riêng phần ba ô màu nếu cần."
else
  echo "Máy không có ImageMagick (magick): biểu tượng vẫn là bản tạm. Có thể tự cắt phần ba ô màu từ assets/vni-logo.png."
fi
echo "Xong. Xem lại bằng: git status extensions/zalo"
