import React, { useState } from 'react'

function AvatarImage({ url, name, size, className }) {
  const [failed, setFailed] = useState(false)
  const style = size == null ? undefined : { width: size, height: size, flex: `0 0 ${size}px` }
  let safeUrl = null
  try {
    const parsed = new URL(url)
    if (parsed.protocol === 'http:' || parsed.protocol === 'https:') safeUrl = url
  } catch { /* Missing or invalid URLs use the initial. */ }
  if (safeUrl && !failed) {
    return <img className={className} style={style} src={safeUrl} alt="" loading="lazy" decoding="async" referrerPolicy="no-referrer" onError={() => setFailed(true)} />
  }
  const initial = Array.from((name || '').trim())[0]?.toLocaleUpperCase('vi') || '?'
  return <span className={className} style={style} aria-hidden="true">{initial}</span>
}

export default function Avatar({ url, name, size, className = '' }) {
  return <AvatarImage key={url || ''} url={url} name={name} size={size} className={className} />
}
