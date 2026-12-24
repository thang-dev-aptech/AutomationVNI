'use strict'
// Icon của bảng bên: cùng bộ Lucide mà CrmApp dùng (lucide-react 1.54.0), chỉ chép các hình cần dùng.
// Giấy phép của Lucide (ISC, một phần MIT từ Feather): assets/LUCIDE-LICENSE.txt
;(() => {
  const SHAPES = {
    'user': [['path', {'d': 'M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2'}], ['circle', {'cx': '12', 'cy': '7', 'r': '4'}]], // user
    'tag': [['path', {'d': 'M12.586 2.586A2 2 0 0 0 11.172 2H4a2 2 0 0 0-2 2v7.172a2 2 0 0 0 .586 1.414l8.704 8.704a2.426 2.426 0 0 0 3.42 0l6.58-6.58a2.426 2.426 0 0 0 0-3.42z'}], ['circle', {'cx': '7.5', 'cy': '7.5', 'r': '.5', 'fill': 'currentColor'}]], // tag
    'note': [['path', {'d': 'M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z'}], ['path', {'d': 'M14 2v5a1 1 0 0 0 1 1h5'}], ['path', {'d': 'M10 9H8'}], ['path', {'d': 'M16 13H8'}], ['path', {'d': 'M16 17H8'}]], // file-text
    'clock': [['circle', {'cx': '12', 'cy': '12', 'r': '10'}], ['path', {'d': 'M12 6v6l4 2'}]], // clock
    'user-plus': [['path', {'d': 'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2'}], ['circle', {'cx': '9', 'cy': '7', 'r': '4'}], ['line', {'x1': '19', 'x2': '19', 'y1': '8', 'y2': '14'}], ['line', {'x1': '22', 'x2': '16', 'y1': '11', 'y2': '11'}]], // user-plus
    'message': [['path', {'d': 'M22 17a2 2 0 0 1-2 2H6.828a2 2 0 0 0-1.414.586l-2.202 2.202A.71.71 0 0 1 2 21.286V5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2z'}]], // message-square
    'inbox': [['polyline', {'points': '22 12 16 12 14 15 10 15 8 12 2 12'}], ['path', {'d': 'M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z'}]], // inbox
    'users': [['path', {'d': 'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2'}], ['path', {'d': 'M16 3.128a4 4 0 0 1 0 7.744'}], ['path', {'d': 'M22 21v-2a4 4 0 0 0-3-3.87'}], ['circle', {'cx': '9', 'cy': '7', 'r': '4'}]], // users
    'tags': [['path', {'d': 'M13.172 2a2 2 0 0 1 1.414.586l6.71 6.71a2.4 2.4 0 0 1 0 3.408l-4.592 4.592a2.4 2.4 0 0 1-3.408 0l-6.71-6.71A2 2 0 0 1 6 9.172V3a1 1 0 0 1 1-1z'}], ['path', {'d': 'M2 7v6.172a2 2 0 0 0 .586 1.414l6.71 6.71a2.4 2.4 0 0 0 3.191.193'}], ['circle', {'cx': '10.5', 'cy': '6.5', 'r': '.5', 'fill': 'currentColor'}]], // tags
    'refresh': [['path', {'d': 'M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8'}], ['path', {'d': 'M21 3v5h-5'}], ['path', {'d': 'M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16'}], ['path', {'d': 'M8 16H3v5'}]], // refresh-cw
    'archive': [['rect', {'width': '20', 'height': '5', 'x': '2', 'y': '3', 'rx': '1'}], ['path', {'d': 'M4 8v11a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8'}], ['path', {'d': 'M10 12h4'}]], // archive
    'group': [['path', {'d': 'M16 10a2 2 0 0 1-2 2H6.828a2 2 0 0 0-1.414.586l-2.202 2.202A.71.71 0 0 1 2 14.286V4a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z'}], ['path', {'d': 'M20 9a2 2 0 0 1 2 2v10.286a.71.71 0 0 1-1.212.502l-2.202-2.202A2 2 0 0 0 17.172 19H10a2 2 0 0 1-2-2v-1'}]], // messages-square
    'eye-off': [['path', {'d': 'M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49'}], ['path', {'d': 'M14.084 14.158a3 3 0 0 1-4.242-4.242'}], ['path', {'d': 'M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143'}], ['path', {'d': 'm2 2 20 20'}]], // eye-off
    'link': [['path', {'d': 'M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71'}], ['path', {'d': 'M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71'}]], // link
    'play': [['path', {'d': 'M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z'}]], // play
    'pause': [['rect', {'x': '14', 'y': '3', 'width': '5', 'height': '18', 'rx': '1'}], ['rect', {'x': '5', 'y': '3', 'width': '5', 'height': '18', 'rx': '1'}]], // pause
    'copy': [['rect', {'width': '14', 'height': '14', 'x': '8', 'y': '8', 'rx': '2', 'ry': '2'}], ['path', {'d': 'M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2'}]], // copy
    'shield': [['path', {'d': 'M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z'}], ['path', {'d': 'm9 12 2 2 4-4'}]], // shield-check
    'unlink': [['path', {'d': 'm18.84 12.25 1.72-1.71h-.02a5.004 5.004 0 0 0-.12-7.07 5.006 5.006 0 0 0-6.95 0l-1.72 1.71'}], ['path', {'d': 'm5.17 11.75-1.71 1.71a5.004 5.004 0 0 0 .12 7.07 5.006 5.006 0 0 0 6.95 0l1.71-1.71'}], ['line', {'x1': '8', 'x2': '8', 'y1': '2', 'y2': '5'}], ['line', {'x1': '2', 'x2': '5', 'y1': '8', 'y2': '8'}], ['line', {'x1': '16', 'x2': '16', 'y1': '19', 'y2': '22'}], ['line', {'x1': '19', 'x2': '22', 'y1': '16', 'y2': '16'}]], // unlink
    'upload': [['path', {'d': 'M12 3v12'}], ['path', {'d': 'm17 8-5-5-5 5'}], ['path', {'d': 'M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4'}]], // upload
    'external-link': [['path', {'d': 'M15 3h6v6'}], ['path', {'d': 'M10 14 21 3'}], ['path', {'d': 'M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6'}]], // external-link
    'back': [['path', {'d': 'm12 19-7-7 7-7'}], ['path', {'d': 'M19 12H5'}]], // arrow-left
    'chevron-up': [['path', {'d': 'm18 15-6-6-6 6'}]], // chevron-up
  }
  const NS = 'http://www.w3.org/2000/svg'
  /** Vẽ icon trang trí (trình đọc màn hình bỏ qua); chữ đi kèm mới là tên nút. */
  function icon(name, size = 16) {
    const svg = document.createElementNS(NS, 'svg')
    const attrs = { width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', 'stroke-width': 2, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true', class: 'icon' }
    for (const [key, value] of Object.entries(attrs)) svg.setAttribute(key, value)
    for (const [tag, shape] of SHAPES[name]) { const el = document.createElementNS(NS, tag); for (const [key, value] of Object.entries(shape)) el.setAttribute(key, value); svg.append(el) }
    return svg
  }
  globalThis.ZaloIcons = { icon }
})()
