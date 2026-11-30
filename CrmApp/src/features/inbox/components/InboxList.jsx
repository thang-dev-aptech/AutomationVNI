import React, { useRef, useEffect } from 'react'
import Badge from '../../../shared/components/Badge'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import SourceBadge from './SourceBadge'
import Icon from '../../../shared/components/Icon'
import { readableTextColor } from '../../../shared/utils/color'

const STATUS_CONFIG = {
  1: { label: 'Mới', variant: 'danger' },
  2: { label: 'Đang xử lý', variant: 'warning' },
  3: { label: 'Đã trả lời', variant: 'success' },
  4: { label: 'Bỏ qua', variant: 'default' },
}

export const InboxList = ({
  items = [],
  selectedId,
  onSelectItem,
  loading = false,
  error = null,
  total = 0,
  hasMore = false,
  loadingMore = false,
  pageError = null,
  onLoadMore,
  onRetryPage,
  listRef,
}) => {
  const sentinelRef = useRef(null)

  useEffect(() => {
    if (!onLoadMore || !hasMore || loadingMore || pageError) return
    if (typeof IntersectionObserver === 'undefined') return

    const observer = new IntersectionObserver(
      (entries) => {
        if (entries[0]?.isIntersecting) {
          onLoadMore()
        }
      },
      { threshold: 0.1 },
    )

    if (sentinelRef.current) {
      observer.observe(sentinelRef.current)
    }

    return () => observer.disconnect()
  }, [onLoadMore, hasMore, loadingMore, pageError])

  const handleScroll = (e) => {
    const el = e.currentTarget
    if (el.scrollHeight - el.scrollTop - el.clientHeight < 50) {
      if (hasMore && !loadingMore && !loading && !pageError) {
        if (onLoadMore) {
          onLoadMore()
        }
      }
    }
  }

  return (
    <div
      ref={listRef}
      className="crm-conv-list"
      data-testid="conversation-list"
      onScroll={handleScroll}
    >
      {loading && items.length === 0 ? (
        <div style={{ textAlign: 'center', padding: '32px', color: 'var(--crm-text-muted)' }}>
          Đang tải hộp thư hợp nhất...
        </div>
      ) : error && items.length === 0 ? (
        <div style={{ padding: '16px', color: 'var(--crm-danger-text)', textAlign: 'center' }}>
          {error}
        </div>
      ) : items.length === 0 ? (
        <div style={{ textAlign: 'center', padding: '40px', color: 'var(--crm-text-muted)' }}>
          <Icon name="inbox-empty" size={18} /> Không có tin nhắn hoặc bình luận nào phù hợp.
        </div>
      ) : (
        <>
          {items.map((item) => {
            const isActive = item.id === selectedId
            const statusInfo = STATUS_CONFIG[item.status] || { label: 'Khác', variant: 'default' }
            const name = item.displayName || 'Khách hàng'
            const initial = name.charAt(0).toUpperCase() || 'K'

            return (
              <div
                key={`${item.kind}:${item.id}`}
                className={`crm-conv-item ${isActive ? 'active' : ''}`}
                onClick={() => onSelectItem && onSelectItem(item)}
                data-testid={`conv-item-${item.id}`}
                style={{ position: 'relative', padding: '8px 12px', gap: '8px' }}
              >
                {/* Avatar with kind icon */}
                <div
                  className="crm-conv-avatar"
                  style={{
                    backgroundColor: 'var(--crm-primary-light)',
                    color: 'var(--crm-primary)',
                  }}
                >
                  {initial}
                  <SourceBadge item={item} variant="overlay" />
                </div>

                {/* Body */}
                <div className="crm-conv-body">
                  <div className="crm-conv-header">
                    <span
                      className="crm-conv-name"
                      data-testid={`conv-name-${item.id}`}
                      style={item.unreadCount > 0 ? { fontWeight: 700 } : undefined}
                    >
                      {name}
                    </span>
                    <span className="crm-conv-time" style={{ color: '#667085' }}>
                      {item.hasPendingScheduled && (
                        <span
                          data-testid={`scheduled-icon-${item.id}`}
                          title="Có tin hẹn giờ đang chờ gửi"
                          aria-label="Có tin hẹn giờ"
                          style={{ marginRight: '4px', display: 'inline-flex', verticalAlign: 'middle' }}
                        >
                          <Icon name="clock" size={12} />
                        </span>
                      )}
                      {formatVietnamDateTime(item.lastCustomerActivityAt)}
                    </span>
                  </div>

                  <div className="crm-conv-preview" data-testid={`conv-snippet-${item.id}`} style={{ whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                    {item.snippet || 'Chưa có nội dung'}
                  </div>

                  <div style={{ display: 'flex', flexWrap: 'nowrap', gap: '4px', marginTop: '4px', alignItems: 'center', minWidth: 0 }}>
                    <Badge variant={statusInfo.variant} size="sm">
                      {statusInfo.label}
                    </Badge>
                    {item.tags && item.tags.slice(0, 2).map((t) => (
                      <span
                        key={t.id}
                        style={{
                          fontSize: '11px',
                          color: readableTextColor(t.color || '#607D8B'),
                          backgroundColor: t.color || '#607D8B',
                          padding: '1px 5px',
                          borderRadius: '4px',
                          fontWeight: 600,
                        }}
                      >
                        {t.name}
                      </span>
                    ))}
                    {item.tags && item.tags.length > 2 && (
                      <span data-testid={`conv-tag-more-${item.id}`}>+{item.tags.length - 2}</span>
                    )}
                    {item.unreadCount > 0 && (
                      <span data-testid={`conv-unread-${item.id}`} style={{ marginLeft: 'auto', display: 'inline-flex', alignItems: 'center', gap: '4px', fontWeight: 700 }}>
                        <span aria-hidden="true" style={{ width: 8, height: 8, borderRadius: '50%', background: '#C2410C' }} />
                        <span style={{ color: 'var(--crm-danger)' }}>{item.unreadCount}</span>
                      </span>
                    )}
                  </div>
                </div>
              </div>
            )
          })}

          {/* Sentinel for infinite scroll */}
          {hasMore && !pageError && (
            <div ref={sentinelRef} className="crm-conv-sentinel" data-testid="inbox-scroll-sentinel" style={{ height: '1px' }} />
          )}

          {/* Loading more indicator */}
          {loadingMore && (
            <div className="crm-conv-loading-more" data-testid="loading-more">
              Đang tải thêm...
            </div>
          )}

          {/* Fallback button when not loading and more items exist */}
          {hasMore && !loadingMore && !pageError && (
            <div style={{ padding: '8px 16px', textAlign: 'center' }}>
              <button
                type="button"
                className="crm-btn crm-btn-sm crm-btn-outline"
                style={{ width: '100%', padding: '6px 12px', fontSize: '13px', cursor: 'pointer' }}
                data-testid="btn-load-more"
                onClick={onLoadMore}
              >
                Tải thêm
              </button>
            </div>
          )}

          {/* Page error with retry button */}
          {pageError && (
            <div className="crm-conv-page-error" data-testid="page-error-container">
              <span>{pageError}</span>
              <button
                type="button"
                className="crm-btn crm-btn-sm crm-btn-outline"
                data-testid="btn-retry-page"
                onClick={onRetryPage}
                style={{ cursor: 'pointer', padding: '4px 10px', fontSize: '12px' }}
              >
                Thử lại
              </button>
            </div>
          )}
        </>
      )}

      {/* Footer count: x / Total hội thoại */}
      <div className="crm-conv-footer" data-testid="conv-list-footer">
        {items.length} / {total} hội thoại
      </div>
    </div>
  )
}

export default InboxList
