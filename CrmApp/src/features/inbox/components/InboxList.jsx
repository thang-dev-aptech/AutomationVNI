import React, { useRef, useEffect } from 'react'
import Badge from '../../../shared/components/Badge'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import SourceBadge from './SourceBadge'
import Icon from '../../../shared/components/Icon'
import Avatar from '../../../shared/components/Avatar'
import Button from '../../../shared/components/Button'
import { whiteTextBackground } from '../../../shared/utils/color'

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

            return (
              <div
                key={`${item.kind}:${item.id}`}
                className={`crm-conv-item crm-conv-item--compact ${isActive ? 'active' : ''}`}
                onClick={() => onSelectItem && onSelectItem(item)}
                role="button"
                tabIndex={0}
                aria-current={isActive ? 'true' : undefined}
                onKeyDown={(event) => {
                  // Chỉ khi chính hàng được focus: phím trong phần tử con (nếu có) không mở hội thoại.
                  if (event.target !== event.currentTarget) return
                  if (event.key === 'Enter' || event.key === ' ') {
                    event.preventDefault() // Space không cuộn danh sách/trang
                    if (onSelectItem) onSelectItem(item)
                  }
                }}
                data-testid={`conv-item-${item.id}`}
                style={{ position: 'relative' }}
              >
                {/* Avatar with kind icon */}
                <div
                  className="crm-conv-avatar"
                  style={{
                    backgroundColor: 'var(--crm-primary-light)',
                    color: 'var(--crm-primary)',
                  }}
                >
                  <Avatar url={item.avatarUrl} name={name} size={40} className="crm-conv-avatar-image" />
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

                  <div className="crm-conv-meta">
                    <Badge variant={statusInfo.variant} size="sm">
                      {statusInfo.label}
                    </Badge>
                    {item.tags && item.tags.slice(0, 2).map((t) => (
                      <span
                        key={t.id}
                        className="crm-conv-tag"
                        style={{
                          fontSize: '11px',
                          color: '#FFFFFF',
                          backgroundColor: whiteTextBackground(t.color || '#607D8B'),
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
                      <span
                        data-testid={`conv-unread-${item.id}`}
                        aria-label={`${item.unreadCount} tin chưa đọc`}
                        style={{
                          marginLeft: 'auto',
                          backgroundColor: 'var(--crm-danger)',
                          color: '#ffffff',
                          fontSize: '10px',
                          fontWeight: 700,
                          padding: '1px 6px',
                          borderRadius: '10px',
                        }}
                      >
                        {item.unreadCount}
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
              <Button
                type="button"
                variant="outline"
                size="sm"
                style={{ width: '100%' }}
                data-testid="btn-load-more"
                onClick={onLoadMore}
              >
                Tải thêm
              </Button>
            </div>
          )}

          {/* Page error with retry button */}
          {pageError && (
            <div className="crm-conv-page-error" data-testid="page-error-container">
              <span>{pageError}</span>
              <Button
                type="button"
                variant="outline"
                size="sm"
                data-testid="btn-retry-page"
                onClick={onRetryPage}
              >
                Thử lại
              </Button>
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
