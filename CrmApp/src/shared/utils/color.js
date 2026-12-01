function channel(hex) {
  const value = parseInt(hex, 16) / 255
  return value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4
}

export function relativeLuminance(bgHex) {
  const raw = String(bgHex || '').replace('#', '')
  const full = raw.length === 3 ? raw.split('').map((part) => part + part).join('') : raw
  return (
    0.2126 * channel(full.slice(0, 2))
    + 0.7152 * channel(full.slice(2, 4))
    + 0.0722 * channel(full.slice(4, 6))
  )
}

export function contrastRatio(foreground, background) {
  const lighter = Math.max(relativeLuminance(foreground), relativeLuminance(background))
  const darker = Math.min(relativeLuminance(foreground), relativeLuminance(background))
  return (lighter + 0.05) / (darker + 0.05)
}

function toHex(value) {
  return Math.round(Math.max(0, Math.min(255, value))).toString(16).padStart(2, '0')
}

/**
 * Nền chip tag cho chữ trắng: giữ nguyên màu người dùng chọn nếu chữ trắng đã đạt 4.5:1,
 * nếu chưa thì làm tối dần cùng tông màu cho tới khi đạt.
 */
export function whiteTextBackground(bgHex) {
  const raw = String(bgHex || '').replace('#', '')
  const full = raw.length === 3 ? raw.split('').map((part) => part + part).join('') : raw
  if (!/^[0-9a-fA-F]{6}$/.test(full)) return '#475467'
  let [r, g, b] = [0, 2, 4].map((i) => parseInt(full.slice(i, i + 2), 16))
  let hex = `#${full.toUpperCase()}`
  for (let step = 0; step < 40 && contrastRatio('#FFFFFF', hex) < 4.5; step += 1) {
    r *= 0.94
    g *= 0.94
    b *= 0.94
    hex = `#${toHex(r)}${toHex(g)}${toHex(b)}`.toUpperCase()
  }
  return hex
}

export function readableTextColor(bgHex) {
  const dark = '#101828'
  const light = '#FFFFFF'
  const darkRatio = contrastRatio(dark, bgHex)
  const lightRatio = contrastRatio(light, bgHex)
  if (darkRatio >= 4.5 || lightRatio >= 4.5) {
    return darkRatio >= lightRatio ? dark : light
  }
  return '#000000'
}
