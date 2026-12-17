import React, { useRef, useState } from 'react'
import Icon from '../../../shared/components/Icon'
import PlatformLogo from './PlatformLogo'
import { PLATFORM_LABELS, platformKeyFromEnum } from './platformLogoData'

function useNarrowRail() {
  const read = () => (
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(max-width: 900px)').matches
  )
  const [narrow, setNarrow] = useState(read)
  React.useEffect(() => {
    if (typeof window.matchMedia !== 'function') return undefined
    const mq = window.matchMedia('(max-width: 900px)')
    const onChange = () => setNarrow(mq.matches)
    mq.addEventListener?.('change', onChange)
    return () => mq.removeEventListener?.('change', onChange)
  }, [])
  return narrow
}

function logoName(source) {
  if (source.key === 'zalo') return 'zalo-any'
  if (PLATFORM_LABELS[source.key]) return source.key
  return platformKeyFromEnum(source.platform)
}

export function InboxPlatformRail({ sources = [], selected = null, onSelect }) {
  const narrow = useNarrowRail()
  const items = [
    {
      key: '',
      label: 'Tất cả',
      unread: sources.reduce((sum, source) => sum + (Number(source.unread) || 0), 0),
    },
    ...sources.map((source) => ({
      key: source.key,
      label: source.label || source.key,
      unread: Number(source.unread) || 0,
      logo: logoName(source),
    })),
  ]
  const [focusKey, setFocusKey] = useState(selected || '')
  const refs = useRef({})

  const move = (event) => {
    const keys = narrow
      ? ['ArrowRight', 'ArrowLeft', 'Home', 'End', 'ArrowDown', 'ArrowUp']
      : ['ArrowDown', 'ArrowUp', 'Home', 'End']
    if (!keys.includes(event.key)) return
    event.preventDefault()
    const index = Math.max(0, items.findIndex((item) => item.key === focusKey))
    let next = index
    if (event.key === 'ArrowDown' || event.key === 'ArrowRight') next = (index + 1) % items.length
    if (event.key === 'ArrowUp' || event.key === 'ArrowLeft') next = (index - 1 + items.length) % items.length
    if (event.key === 'Home') next = 0
    if (event.key === 'End') next = items.length - 1
    const item = items[next]
    setFocusKey(item.key)
    refs.current[item.key]?.focus()
  }

  return (
    <div
      className={`crm-platform-rail${narrow ? ' crm-platform-rail--row' : ''}`}
      role="tablist"
      aria-label="Nền tảng"
      aria-orientation={narrow ? 'horizontal' : 'vertical'}
      data-testid="inbox-platform-rail"
      onKeyDown={move}
    >
      {items.map((item) => {
        const active = (selected || '') === item.key
        return (
          <button
            key={item.key || 'all'}
            type="button"
            role="tab"
            ref={(node) => { refs.current[item.key] = node }}
            className={`crm-platform-rail__item${active ? ' crm-platform-rail__item--active' : ''}`}
            aria-selected={active}
            aria-label={`${item.label}, ${item.unread} chưa đọc`}
            title={item.label}
            tabIndex={item.key === (focusKey || '') ? 0 : -1}
            data-testid={`platform-rail-${item.key || 'all'}`}
            onClick={() => {
              setFocusKey(item.key)
              onSelect?.(item.key || null)
            }}
          >
            <span className="crm-platform-rail__logo">
              {item.key
                ? <PlatformLogo name={item.logo} />
                : <Icon name="inbox" size={narrow ? 20 : 28} />}
            </span>
            <span className="crm-platform-rail__label">{item.label}</span>
            <span className="crm-platform-rail__count">{item.unread}</span>
          </button>
        )
      })}
    </div>
  )
}

export default InboxPlatformRail
