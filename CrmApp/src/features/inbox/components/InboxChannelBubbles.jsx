import React, { useEffect, useRef, useState } from 'react'
import Icon from '../../../shared/components/Icon'
import PlatformLogo from './PlatformLogo'
import { PLATFORM_LABELS, platformKeyFromEnum } from './platformLogoData'

function ChannelAvatar({ name, url }) {
  const [failed, setFailed] = useState(false)
  return url && !failed ? (
    <img className="crm-channel-bubbles__avatar" src={url} alt="" onError={() => setFailed(true)} />
  ) : (
    <span className="crm-channel-bubbles__avatar" aria-hidden="true">
      {Array.from(name.trim())[0]?.toLocaleUpperCase('vi') || '?'}
    </span>
  )
}

export default function InboxChannelBubbles({ channels, selectedChannelId, onSelectChannel }) {
  const rowRef = useRef(null)
  const [canScrollLeft, setCanScrollLeft] = useState(false)
  const [canScrollRight, setCanScrollRight] = useState(false)
  const channelCount = channels.length

  const updateScrollButtons = (row) => {
    setCanScrollLeft(row.scrollLeft > 1)
    setCanScrollRight(row.scrollWidth - row.clientWidth - row.scrollLeft > 1)
  }

  useEffect(() => {
    const row = rowRef.current
    if (!row) return
    const update = () => updateScrollButtons(row)
    update()
    if (typeof ResizeObserver === 'undefined') return

    const observer = new ResizeObserver(update)
    observer.observe(row)
    return () => observer.disconnect()
  }, [channelCount])

  const scroll = (direction) => {
    const row = rowRef.current
    row?.scrollBy({ left: direction * row.clientWidth })
  }

  if (!channelCount) return null

  return (
    <div className="crm-channel-bubbles" data-testid="inbox-channel-bubbles">
      <button
        type="button"
        className="crm-channel-bubbles__arrow"
        aria-label="Cuộn kênh sang trái"
        aria-disabled={!canScrollLeft}
        tabIndex={canScrollLeft ? 0 : -1}
        onClick={() => { if (canScrollLeft) scroll(-1) }}
      >
        <Icon name="chevron-left" size={16} />
      </button>
      <div
        className="crm-channel-bubbles__row"
        role="group"
        aria-label="Lọc hộp thư theo kênh"
        ref={rowRef}
        onScroll={(event) => updateScrollButtons(event.currentTarget)}
      >
        {channels.map(({ socialChannelId, name, avatarUrl, platform, unreadConversations }) => {
          const active = socialChannelId === selectedChannelId
          const logo = platformKeyFromEnum(platform)
          return (
            <button
              type="button"
              key={socialChannelId}
              className="crm-channel-bubbles__item"
              aria-pressed={active}
              aria-label={`${name}, ${PLATFORM_LABELS[logo]}, ${unreadConversations} chưa đọc`}
              title={name}
              onClick={() => onSelectChannel(active ? null : socialChannelId)}
            >
              <span className="crm-channel-bubbles__portrait">
                <ChannelAvatar key={avatarUrl} name={name} url={avatarUrl} />
                <span className="crm-channel-bubbles__logo">
                  <PlatformLogo name={logo} />
                </span>
                {unreadConversations > 0 && (
                  <span className="crm-channel-bubbles__badge" aria-hidden="true">
                    {unreadConversations > 99 ? '99+' : unreadConversations}
                  </span>
                )}
              </span>
              <span className="crm-channel-bubbles__name">{name}</span>
            </button>
          )
        })}
      </div>
      <button
        type="button"
        className="crm-channel-bubbles__arrow"
        aria-label="Cuộn kênh sang phải"
        aria-disabled={!canScrollRight}
        tabIndex={canScrollRight ? 0 : -1}
        onClick={() => { if (canScrollRight) scroll(1) }}
      >
        <Icon name="chevron-right" size={16} />
      </button>
    </div>
  )
}
