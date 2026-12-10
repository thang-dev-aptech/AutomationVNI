import React, { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import Icon from '../../../shared/components/Icon'
import PlatformLogo from './PlatformLogo'
import { inboxApi } from '../api/inboxApi'
import { PLATFORM_LABELS, platformKeyFromEnum } from './platformLogoData'

const OPEN_DELAY = 160
const CLOSE_DELAY = 180
const CACHE_DURATION = 15_000

function ChannelAvatar({ name, url, className = 'crm-channel-bubbles__avatar' }) {
  const [failed, setFailed] = useState(false)
  return url && !failed ? (
    <img className={className} src={url} alt="" onError={() => setFailed(true)} />
  ) : (
    <span className={className} aria-hidden="true">
      {Array.from(name.trim())[0]?.toLocaleUpperCase('vi') || '?'}
    </span>
  )
}

function readField(item, camel, pascal) {
  return item?.[camel] ?? item?.[pascal]
}

function normalizeKind(kind) {
  return String(kind).toLowerCase() === 'comment' || Number(kind) === 2 ? 2 : 1
}

function normalizeItems(response) {
  const rows = response?.items || response?.Items || (Array.isArray(response) ? response : [])
  return rows.map((row) => ({
    id: readField(row, 'id', 'Id'),
    kind: normalizeKind(readField(row, 'kind', 'Kind')),
    displayName: readField(row, 'displayName', 'DisplayName') || 'Khách hàng',
    snippet: readField(row, 'snippet', 'Snippet') || '',
    lastActivityAt: readField(row, 'lastCustomerActivityAt', 'LastCustomerActivityAt'),
    unreadCount: Number(readField(row, 'unreadCount', 'UnreadCount')) || 0,
  })).sort((a, b) => (Date.parse(b.lastActivityAt) || 0) - (Date.parse(a.lastActivityAt) || 0)).slice(0, 3)
}

function relativeTime(value) {
  const time = Date.parse(value)
  if (!Number.isFinite(time)) return 'Chưa có hoạt động'
  const minutes = Math.max(0, Math.floor((Date.now() - time) / 60_000))
  if (minutes < 1) return 'Vừa xong'
  if (minutes < 60) return `${minutes} phút`
  const hours = Math.floor(minutes / 60)
  if (hours < 24) return `${hours} giờ`
  if (hours < 48) return 'Hôm qua'
  return new Date(time).toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' })
}

function headerTime(value) {
  const label = relativeTime(value)
  return /^(\d+) (phút|giờ)$/.test(label) ? `${label} trước` : label
}

function readCount(channel) {
  const count = Number(channel.unreadConversations) || 0
  return count > 0 ? ` · ${count > 99 ? '99+' : count} chưa đọc` : ''
}

function PreviewRows({ items, loading, error, onRetry, onSelect }) {
  if (loading) {
    return (
      <div className="crm-channel-preview__threads" aria-label="Đang tải hội thoại" aria-busy="true">
        {[0, 1, 2].map((index) => (
          <div className="crm-channel-preview__skeleton" key={index} aria-hidden="true">
            <span className="crm-channel-preview__skeleton-avatar" />
            <span className="crm-channel-preview__skeleton-copy">
              <span className="crm-channel-preview__skeleton-line crm-channel-preview__skeleton-line--name" />
              <span className="crm-channel-preview__skeleton-line" />
            </span>
          </div>
        ))}
      </div>
    )
  }

  if (error) {
    return (
      <div className="crm-channel-preview__error" role="status">
        <span>Chưa tải được hội thoại gần đây.</span>
        <button type="button" className="crm-channel-preview__retry" onClick={onRetry}>Thử lại</button>
      </div>
    )
  }

  if (items.length === 0) {
    return <div className="crm-channel-preview__empty">Chưa có hội thoại gần đây.</div>
  }

  return (
    <div className="crm-channel-preview__threads" aria-label="Hội thoại gần đây">
      {items.map((item) => {
        const kindName = item.kind === 2 ? 'Bình luận' : 'Tin nhắn'
        const unread = item.unreadCount > 0
        return (
          <button
            key={`${item.kind}:${item.id}`}
            type="button"
            className={`crm-channel-preview__thread${unread ? ' is-unread' : ''}`}
            aria-label={`${item.displayName}, ${kindName}, ${unread ? 'chưa đọc' : 'đã đọc'}`}
            onClick={() => onSelect(item)}
          >
            <span className="crm-channel-preview__customer-avatar" aria-hidden="true">
              {Array.from(item.displayName.trim())[0]?.toLocaleUpperCase('vi') || '?'}
            </span>
            <span className="crm-channel-preview__thread-main">
              <span className="crm-channel-preview__thread-title">
                <span className="crm-channel-preview__customer-name">{item.displayName}</span>
                <Icon name={item.kind === 2 ? 'comment' : 'message'} size={14} className="crm-channel-preview__kind" aria-hidden="true" />
                <time className="crm-channel-preview__time">{relativeTime(item.lastActivityAt)}</time>
              </span>
              <span className="crm-channel-preview__snippet-row">
                <span className="crm-channel-preview__snippet">{item.snippet}</span>
                {unread && <span className="crm-channel-preview__unread-dot" aria-hidden="true" />}
              </span>
            </span>
          </button>
        )
      })}
    </div>
  )
}

export default function InboxChannelBubbles({
  channels,
  selectedChannelId,
  onSelectChannel,
  source = null,
  refreshVersion = 0,
  onSelectConversation,
}) {
  const rowRef = useRef(null)
  const cardRef = useRef(null)
  const channelButtonsRef = useRef(new Map())
  const channelsRef = useRef(channels)
  const sourceRef = useRef(source)
  const activeIdRef = useRef(null)
  const isOpenRef = useRef(false)
  const requestIdRef = useRef(0)
  const cacheRef = useRef(new Map())
  const closeTimerRef = useRef(null)
  const openTimerRef = useRef(null)
  const lastInputRef = useRef('keyboard')
  const restoringFocusRef = useRef(false)
  const cardId = `crm-channel-preview-${useId().replaceAll(':', '')}`
  const [canScrollLeft, setCanScrollLeft] = useState(false)
  const [canScrollRight, setCanScrollRight] = useState(false)
  const [activeChannelId, setActiveChannelId] = useState(null)
  const [isOpen, setIsOpen] = useState(false)
  const [preview, setPreview] = useState({ status: 'idle', items: [] })
  const previewRef = useRef(preview)
  const [position, setPosition] = useState(null)
  const [moving, setMoving] = useState(false)
  const [scrollVersion, setScrollVersion] = useState(0)
  const channelCount = channels.length

  useLayoutEffect(() => { channelsRef.current = channels }, [channels])
  useLayoutEffect(() => { sourceRef.current = source }, [source])
  useLayoutEffect(() => { previewRef.current = preview }, [preview])

  const updateScrollButtons = useCallback((row) => {
    setCanScrollLeft(row.scrollLeft > 1)
    setCanScrollRight(row.scrollWidth - row.clientWidth - row.scrollLeft > 1)
  }, [])

  useEffect(() => {
    const row = rowRef.current
    if (!row) return undefined
    const update = () => updateScrollButtons(row)
    update()
    if (typeof ResizeObserver === 'undefined') return undefined
    const observer = new ResizeObserver(update)
    observer.observe(row)
    return () => observer.disconnect()
  }, [channelCount, updateScrollButtons])

  const closeCard = useCallback((restoreFocus = false) => {
    clearTimeout(closeTimerRef.current)
    clearTimeout(openTimerRef.current)
    requestIdRef.current += 1
    isOpenRef.current = false
    const oldId = activeIdRef.current
    activeIdRef.current = null
    channelButtonsRef.current.get(oldId)?.setAttribute('aria-expanded', 'false')
    setIsOpen(false)
    setActiveChannelId(null)
    setPosition(null)
    setMoving(false)
    if (restoreFocus) {
      const trigger = channelButtonsRef.current.get(oldId)
      restoringFocusRef.current = true
      trigger?.focus()
      setTimeout(() => { restoringFocusRef.current = false }, 0)
    }
  }, [])

  const loadPreview = useCallback(async (channel, force = false, background = false) => {
    const requestSource = sourceRef.current
    const key = `${requestSource || ''}:${channel.socialChannelId}`
    const now = Date.now()
    const cached = cacheRef.current.get(key)
    const requestId = ++requestIdRef.current
    activeIdRef.current = channel.socialChannelId
    if (!force && cached && now - cached.fetchedAt < CACHE_DURATION) {
      setPreview({ status: 'ready', items: cached.items, channelId: channel.socialChannelId })
      return
    }

    const keepCurrent = background && previewRef.current.status === 'ready'
      && previewRef.current.channelId === channel.socialChannelId
    if (!keepCurrent) setPreview({ status: 'loading', items: [], channelId: channel.socialChannelId })
    try {
      const response = await inboxApi.filter({
        socialChannelId: channel.socialChannelId,
        source: requestSource || null,
        index: 1,
        size: 3,
      })
      if (!isOpenRef.current || sourceRef.current !== requestSource
        || !channelsRef.current.some((item) => item.socialChannelId === channel.socialChannelId)
        || activeIdRef.current !== channel.socialChannelId || requestId !== requestIdRef.current) return
      const items = normalizeItems(response)
      cacheRef.current.set(key, { items, fetchedAt: Date.now() })
      setPreview({ status: 'ready', items, channelId: channel.socialChannelId })
    } catch {
      if (!isOpenRef.current || sourceRef.current !== requestSource
        || !channelsRef.current.some((item) => item.socialChannelId === channel.socialChannelId)
        || activeIdRef.current !== channel.socialChannelId || requestId !== requestIdRef.current) return
      if (!keepCurrent) setPreview({ status: 'error', items: [], channelId: channel.socialChannelId })
    }
  }, [])

  const openChannel = useCallback((channel) => {
    if (!channel) return
    clearTimeout(closeTimerRef.current)
    clearTimeout(openTimerRef.current)
    const previousId = activeIdRef.current
    if (isOpenRef.current && previousId === channel.socialChannelId) return
    setMoving(isOpenRef.current)
    channelButtonsRef.current.get(previousId)?.setAttribute('aria-expanded', 'false')
    activeIdRef.current = channel.socialChannelId
    isOpenRef.current = true
    channelButtonsRef.current.get(channel.socialChannelId)?.setAttribute('aria-expanded', 'true')
    setActiveChannelId(channel.socialChannelId)
    setIsOpen(true)
    void loadPreview(channel)
  }, [loadPreview])

  const scheduleOpen = useCallback((channel, delay = OPEN_DELAY) => {
    clearTimeout(closeTimerRef.current)
    clearTimeout(openTimerRef.current)
    openTimerRef.current = setTimeout(() => openChannel(channel), delay)
  }, [openChannel])

  const scheduleClose = useCallback(() => {
    clearTimeout(openTimerRef.current)
    clearTimeout(closeTimerRef.current)
    closeTimerRef.current = setTimeout(() => {
      const trigger = channelButtonsRef.current.get(activeIdRef.current)
      if (!cardRef.current?.matches(':hover') && !trigger?.matches(':hover')
        && !cardRef.current?.contains(document.activeElement) && trigger !== document.activeElement) closeCard()
    }, CLOSE_DELAY)
  }, [closeCard])

  const retry = useCallback(() => {
    const channel = channelsRef.current.find((item) => item.socialChannelId === activeIdRef.current)
    if (cardRef.current?.contains(document.activeElement)) cardRef.current.focus()
    if (channel) void loadPreview(channel, true)
  }, [loadPreview])

  const selectConversation = useCallback((item) => {
    closeCard()
    onSelectConversation?.(item)
  }, [closeCard, onSelectConversation])

  const applyChannelFilter = useCallback(() => {
    const channelId = activeIdRef.current
    if (!channelId) return
    onSelectChannel?.(selectedChannelId === channelId ? null : channelId)
    closeCard()
  }, [closeCard, onSelectChannel, selectedChannelId])

  useEffect(() => {
    cacheRef.current.clear()
    if (isOpenRef.current && activeIdRef.current) {
      const channel = channelsRef.current.find((item) => item.socialChannelId === activeIdRef.current)
      if (channel) void loadPreview(channel, true, true)
    }
  }, [refreshVersion, loadPreview])

  useEffect(() => {
    const onPointerDown = (event) => { lastInputRef.current = event.pointerType === 'touch' ? 'touch' : 'pointer' }
    const onKeyDown = (event) => {
      if (event.key === 'Tab') lastInputRef.current = 'keyboard'
      if (event.key === 'Escape' && isOpenRef.current) {
        event.preventDefault()
        event.stopPropagation()
        const trigger = channelButtonsRef.current.get(activeIdRef.current)
        closeCard(trigger === document.activeElement || Boolean(cardRef.current?.contains(document.activeElement)))
      }
    }
    const onScroll = (event) => {
      if (event.target === rowRef.current && channelButtonsRef.current.get(activeIdRef.current) === document.activeElement) {
        setScrollVersion((version) => version + 1)
      } else if (event.target === rowRef.current || event.target?.closest?.('.crm-conv-list')) closeCard()
    }
    document.addEventListener('pointerdown', onPointerDown, true)
    document.addEventListener('keydown', onKeyDown)
    document.addEventListener('scroll', onScroll, true)
    return () => {
      document.removeEventListener('pointerdown', onPointerDown, true)
      document.removeEventListener('keydown', onKeyDown)
      document.removeEventListener('scroll', onScroll, true)
      clearTimeout(closeTimerRef.current)
      clearTimeout(openTimerRef.current)
      requestIdRef.current += 1
      isOpenRef.current = false
    }
  }, [closeCard])

  useLayoutEffect(() => {
    if (!isOpen) return
    const trigger = channelButtonsRef.current.get(activeChannelId)
    const card = cardRef.current
    if (!trigger || !card) return

    const rect = trigger.getBoundingClientRect()
    const viewportWidth = window.innerWidth
    const viewportHeight = window.innerHeight
    const gap = 8
    const padding = 10
    const width = card.offsetWidth
    const height = card.offsetHeight
    const below = viewportHeight - padding - rect.bottom - gap
    const above = rect.top - gap - padding
    let placement = 'below'
    let maxHeight = null
    let left = Math.max(padding, Math.min(rect.left, viewportWidth - width - padding))
    let top

    if (height <= below) {
      top = rect.bottom + gap
    } else if (height <= above) {
      placement = 'above'
      top = rect.top - gap - height
    } else {
      const roomRight = viewportWidth - rect.right - gap - padding
      const roomLeft = rect.left - gap - padding
      if (roomRight >= width) {
        placement = 'right'
        left = rect.right + gap
      } else if (roomLeft >= width) {
        placement = 'left'
        left = rect.left - gap - width
      } else {
        placement = below >= above ? 'below' : 'above'
        maxHeight = Math.max(84, Math.min(300, placement === 'below' ? below : above))
        top = placement === 'below' ? rect.bottom + gap : rect.top - gap - maxHeight
      }
    }

    if (placement === 'left' || placement === 'right') {
      top = Math.max(padding, Math.min(rect.top + (rect.height - height) / 2, viewportHeight - height - padding))
    }
    top = Math.max(padding, Math.min(top, viewportHeight - (maxHeight || height) - padding))
    left = Math.max(padding, Math.min(left, viewportWidth - width - padding))
    setPosition({
      left,
      top,
      placement,
      maxHeight,
      arrowX: Math.max(12, Math.min(width - 20, rect.left + rect.width / 2 - left - 5)),
      arrowY: Math.max(12, Math.min(height - 20, rect.top + rect.height / 2 - top - 5)),
    })
  }, [activeChannelId, isOpen, preview.status, preview.items, scrollVersion])

  const scroll = (direction) => {
    const row = rowRef.current
    row?.scrollBy({ left: direction * row.clientWidth })
  }

  const openByKeyboard = (channel) => {
    if (lastInputRef.current === 'keyboard' && !restoringFocusRef.current) scheduleOpen(channel, 0)
  }

  if (!channelCount) return null

  const activeChannel = channels.find((channel) => channel.socialChannelId === activeChannelId)
  const platform = activeChannel ? platformKeyFromEnum(activeChannel.platform) : 'generic'
  const pageName = activeChannel?.name || ''
  const cardStyle = isOpen ? {
    left: `${position?.left ?? 0}px`,
    top: `${position?.top ?? 0}px`,
    '--crm-channel-preview-arrow-x': `${position?.arrowX ?? 24}px`,
    '--crm-channel-preview-arrow-y': `${position?.arrowY ?? 22}px`,
    visibility: position ? 'visible' : 'hidden',
  } : undefined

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
        {channels.map((channel) => {
          const { socialChannelId, name, avatarUrl, platform: channelPlatform, unreadConversations } = channel
          const active = socialChannelId === selectedChannelId
          const logo = platformKeyFromEnum(channelPlatform)
          const unreadLabel = unreadConversations > 0 ? `${unreadConversations} chưa đọc` : 'không có hội thoại chưa đọc'
          return (
            <button
              type="button"
              key={socialChannelId}
              ref={(element) => {
                if (element) channelButtonsRef.current.set(socialChannelId, element)
                else channelButtonsRef.current.delete(socialChannelId)
              }}
              id={`${cardId}-trigger-${socialChannelId}`}
              className="crm-channel-bubbles__item"
              aria-pressed={active}
              aria-expanded={isOpen && socialChannelId === activeChannelId}
              aria-controls={isOpen && socialChannelId === activeChannelId ? cardId : undefined}
              aria-haspopup="dialog"
              aria-label={`${name}, ${PLATFORM_LABELS[logo]}, ${unreadLabel}`}
              onPointerEnter={(event) => {
                if (event.pointerType === 'mouse' && Boolean(window.matchMedia?.('(hover: hover) and (pointer: fine)').matches)) {
                  scheduleOpen(channel, isOpenRef.current ? 0 : OPEN_DELAY)
                }
              }}
              onPointerLeave={() => {
                if (!isOpenRef.current) clearTimeout(openTimerRef.current)
                else scheduleClose()
              }}
              onFocus={() => openByKeyboard(channel)}
              onBlur={() => scheduleClose()}
              onKeyDown={(event) => {
                if (event.key === 'Tab' && !event.shiftKey && isOpenRef.current && activeIdRef.current === socialChannelId) {
                  const first = cardRef.current?.querySelector('button:not([disabled])')
                  if (first) {
                    event.preventDefault()
                    first.focus()
                  }
                }
              }}
              onClick={() => {
                onSelectChannel?.(active ? null : socialChannelId)
                closeCard()
              }}
            >
              <span className="crm-channel-bubbles__portrait">
                <ChannelAvatar key={avatarUrl} name={name} url={avatarUrl} />
                <span className="crm-channel-bubbles__logo"><PlatformLogo name={logo} /></span>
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
      {isOpen && activeChannel && createPortal(
        <section
          ref={cardRef}
          id={cardId}
          className={`crm-channel-preview is-open crm-channel-preview--${position?.placement || 'below'}${moving ? ' is-moving' : ''}`}
          style={cardStyle}
          role="dialog"
          aria-modal="false"
          aria-label={`Xem nhanh ${pageName}`}
          tabIndex={-1}
          onPointerEnter={() => clearTimeout(closeTimerRef.current)}
          onPointerLeave={(event) => { if (event.pointerType === 'mouse') scheduleClose() }}
          onFocus={() => clearTimeout(closeTimerRef.current)}
          onBlur={() => scheduleClose()}
          onKeyDown={(event) => {
            if (event.key !== 'Tab') return
            const controls = [...cardRef.current.querySelectorAll('button:not([disabled])')]
            if (event.shiftKey && event.target === controls[0]) {
              event.preventDefault()
              channelButtonsRef.current.get(activeChannelId)?.focus()
            } else if (!event.shiftKey && event.target === controls.at(-1)) {
              const all = channelsRef.current
              const index = all.findIndex((channel) => channel.socialChannelId === activeChannelId)
              const next = all[index + 1]
              if (next) {
                event.preventDefault()
                channelButtonsRef.current.get(next.socialChannelId)?.focus()
              } else {
                event.preventDefault()
                const trigger = channelButtonsRef.current.get(activeChannelId)
                const focusable = [...document.querySelectorAll('a[href], button, input, select, textarea, [tabindex]')]
                  .filter((element) => !cardRef.current?.contains(element) && !element.disabled && element.getAttribute('aria-disabled') !== 'true'
                    && element.tabIndex >= 0 && !element.closest('[hidden], [inert], [aria-hidden="true"]')
                    && getComputedStyle(element).visibility !== 'hidden' && getComputedStyle(element).display !== 'none')
                const following = focusable[focusable.indexOf(trigger) + 1]
                closeCard()
                following?.focus()
              }
            }
          }}
        >
          <div key={activeChannelId} className="crm-channel-preview__inner" style={{ maxHeight: position?.maxHeight ? `${position.maxHeight}px` : undefined }}>
            <header className="crm-channel-preview__head">
              <span className="crm-channel-preview__page-avatar" aria-hidden="true">
                <ChannelAvatar key={activeChannel.avatarUrl} name={pageName} url={activeChannel.avatarUrl} className="crm-channel-preview__page-image" />
                <span className="crm-channel-preview__page-logo"><PlatformLogo name={platform} /></span>
              </span>
              <span className="crm-channel-preview__head-copy">
                <span className="crm-channel-preview__page-name">{pageName}</span>
                <span className="crm-channel-preview__meta">
                  {PLATFORM_LABELS[platform]}{readCount(activeChannel)} · {headerTime(activeChannel.lastMessageAt)}
                </span>
              </span>
            </header>
            <PreviewRows
              items={preview.items}
              loading={preview.status === 'loading' || preview.status === 'idle'}
              error={preview.status === 'error'}
              onRetry={retry}
              onSelect={selectConversation}
            />
            {preview.status !== 'error' && (
              <footer className="crm-channel-preview__footer">
                <button type="button" className="crm-channel-preview__filter" onClick={applyChannelFilter}>
                  {selectedChannelId === activeChannelId ? 'Bỏ lọc' : 'Chỉ xem trang này'}
                </button>
              </footer>
            )}
          </div>
        </section>,
        document.body,
      )}
    </div>
  )
}
