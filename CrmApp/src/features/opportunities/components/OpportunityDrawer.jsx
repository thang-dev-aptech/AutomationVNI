import React, { useState, useEffect } from 'react'
import { Link } from 'react-router-dom'
import { opportunityApi } from '../api/opportunityApi'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { formatCurrencyVnd } from './opportunityStats'
import { SourceBadge } from '../../inbox/components/SourceBadge'
import Icon from '../../../shared/components/Icon'
import './OpportunityDrawer.css'
import SearchableSelect from '../../../shared/components/SearchableSelect'

export const OpportunityDrawer = ({
  opportunityId,
  isOpen = false,
  onClose,
  onEdit,
  onOpportunityUpdated,
  isReadOnly = false,
  users = [],
}) => {
  const [data, setData] = useState(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState(null)

  const [addingWatcher, setAddingWatcher] = useState(false)
  const [selectedWatcherId, setSelectedWatcherId] = useState('')
  const openKey = isOpen && opportunityId ? String(opportunityId) : ''
  const [seenOpenKey, setSeenOpenKey] = useState(openKey)
  if (seenOpenKey !== openKey) {
    setSeenOpenKey(openKey)
    if (!openKey) {
      setData(null)
      setError(null)
    }
  }

  useEffect(() => {
    if (!isOpen || !opportunityId) return undefined
    let active = true
    async function loadDetail() {
      setLoading(true)
      setError(null)
      try {
        const detail = await opportunityApi.get(opportunityId)
        if (!active) return
        setData(detail)
      } catch (err) {
        if (!active) return
        setError(err?.response?.data?.message || err?.message || 'Không thể tải chi tiết cơ hội')
      } finally {
        if (active) setLoading(false)
      }
    }
    async function run() {
      await loadDetail()
    }
    void run()
    return () => {
      active = false
    }
  }, [isOpen, opportunityId])

  if (!isOpen) return null

  const handleAddWatcher = async () => {
    if (!selectedWatcherId || !opportunityId) return
    try {
      await opportunityApi.addWatcher(opportunityId, selectedWatcherId)
      const updated = await opportunityApi.get(opportunityId)
      setData(updated)
      setSelectedWatcherId('')
      setAddingWatcher(false)
      onOpportunityUpdated?.()
    } catch (err) {
      alert('Lỗi thêm người theo dõi: ' + (err?.response?.data?.message || err?.message))
    }
  }

  const handleRemoveWatcher = async (userId) => {
    if (!opportunityId) return
    try {
      await opportunityApi.removeWatcher(opportunityId, userId)
      const updated = await opportunityApi.get(opportunityId)
      setData(updated)
      onOpportunityUpdated?.()
    } catch (err) {
      alert('Lỗi xoá người theo dõi: ' + (err?.response?.data?.message || err?.message))
    }
  }

  const getStatusBadge = (status, isArchived) => {
    if (isArchived) return <span className="crm-opp-badge crm-opp-badge--archived">Đã lưu trữ</span>
    if (status === 2) return <span className="crm-opp-badge crm-opp-badge--won">Thành công (Won)</span>
    if (status === 3) return <span className="crm-opp-badge crm-opp-badge--lost">Thất bại (Lost)</span>
    return <span className="crm-opp-badge crm-opp-badge--open">Đang mở</span>
  }

  return (
    <div className="crm-opp-drawer-backdrop" onClick={onClose} data-testid="opportunity-drawer-backdrop">
      <div
        className="crm-opp-drawer"
        onClick={(e) => e.stopPropagation()}
        data-testid="opportunity-drawer"
        role="dialog"
        aria-label="Chi tiết cơ hội"
      >
        <div className="crm-opp-drawer-header">
          <div className="crm-opp-drawer-title-wrap">
            <span className="crm-opp-drawer-badge">Chi tiết cơ hội</span>
            <h3 className="crm-opp-drawer-title" data-testid="drawer-opp-title">
              {loading ? 'Đang tải...' : data?.title || 'Cơ hội'}
            </h3>
          </div>
          <div className="crm-opp-drawer-actions">
            {!isReadOnly && data && (
              <button
                type="button"
                className="crm-opp-btn crm-opp-btn--secondary crm-opp-btn--sm"
                onClick={() => onEdit?.(data)}
                data-testid="drawer-btn-edit"
              >
                <Icon name="edit" size={14} /> Chỉnh sửa
              </button>
            )}
            <button
              type="button"
              className="crm-opp-drawer-close"
              onClick={onClose}
              aria-label="Đóng chi tiết"
              data-testid="btn-close-drawer"
            >
              <Icon name="close" size={16} />
            </button>
          </div>
        </div>

        <div className="crm-opp-drawer-body">
          {loading && (
            <div className="crm-opp-drawer-loading" data-testid="drawer-loading">
              Đang tải dữ liệu cơ hội...
            </div>
          )}

          {error && (
            <div className="crm-opp-drawer-error" data-testid="drawer-error">
              <Icon name="alert" size={14} /> {error}
            </div>
          )}

          {!loading && !error && data && (
            <div className="crm-opp-drawer-content" data-testid="drawer-content">
              {/* Summary Hero Card */}
              <div
                className="crm-opp-drawer-card crm-opp-drawer-hero"
                style={data.stageColor ? { '--opp-stage': data.stageColor } : undefined}
                data-testid="drawer-hero"
              >
                <div className="crm-opp-drawer-hero-val">
                  <span className="crm-opp-drawer-hero-lbl">Giá trị dự kiến</span>
                  <strong className="crm-opp-drawer-hero-num" data-testid="drawer-opp-value">
                    {formatCurrencyVnd(data.expectedValue)}
                  </strong>
                </div>
                <div className="crm-opp-drawer-hero-status">
                  {getStatusBadge(data.status, data.isArchived)}
                </div>
              </div>

              {/* Thông tin chính */}
              <div className="crm-opp-drawer-card">
                <h4 className="crm-opp-drawer-section-title">Thông tin chung</h4>
                <div className="crm-opp-drawer-kv-list">
                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Khách hàng</span>
                    <span className="crm-opp-drawer-kv-val">
                      <Link
                        to={`/customers/${data.crmCustomerId}`}
                        className="crm-opp-link"
                        title="Xem hồ sơ khách"
                        data-testid="drawer-customer-link"
                      >
                        <Icon name="user" size={14} /> <strong>{data.customerName || 'Khách hàng'}</strong> →
                      </Link>
                    </span>
                  </div>

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Số điện thoại</span>
                    <span className="crm-opp-drawer-kv-val" data-testid="drawer-customer-phone">
                      {data.customerPhoneE164 || '—'}
                    </span>
                  </div>

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Giai đoạn</span>
                    <span className="crm-opp-drawer-kv-val" data-testid="drawer-opp-stage">
                      <span
                        className="crm-opp-stage-pill"
                        style={{
                          backgroundColor: data.stageColor ? `${data.stageColor}22` : '#e0e7ff',
                          color: data.stageColor || '#4338ca',
                        }}
                      >
                        {data.stageName || 'Giai đoạn'}
                      </span>
                    </span>
                  </div>

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Người phụ trách</span>
                    <span className="crm-opp-drawer-kv-val" data-testid="drawer-opp-assignee">
                      {data.assignedTo || 'Chưa phân công'}
                    </span>
                  </div>

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Kênh nguồn</span>
                    <span className="crm-opp-drawer-kv-val" data-testid="drawer-opp-source">
                      {data.channelPlatform ? (
                        <span className="crm-opp-source-flex">
                          <SourceBadge
                            item={{
                              platform: data.channelPlatform,
                              kind: data.source === 2 ? 1 : 2,
                              id: data.id,
                            }}
                          />
                          <span className="crm-channel-name">{data.channelName || 'Mạng xã hội'}</span>
                          {(data.pageConversationId || data.socialCommentId) && (
                            <Link
                              to={`/inbox?kind=${data.source === 2 ? 'message' : 'comment'}&id=${data.pageConversationId || data.socialCommentId}`}
                              className="crm-opp-link crm-opp-link--sm"
                              title="Mở hội thoại"
                            >
                              (Mở chat)
                            </Link>
                          )}
                        </span>
                      ) : (
                        <span><Icon name="pencil" size={12} /> Thủ công</span>
                      )}
                    </span>
                  </div>

                  {data.sourceSnippet && (
                    <div className="crm-opp-drawer-kv-row">
                      <span className="crm-opp-drawer-kv-lbl">Trích đoạn</span>
                      <span className="crm-opp-drawer-kv-val crm-opp-drawer-snippet">
                        "{data.sourceSnippet}"
                      </span>
                    </div>
                  )}

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Ngày tạo</span>
                    <span className="crm-opp-drawer-kv-val">
                      {formatVietnamDateTime(data.createdAt)}
                    </span>
                  </div>

                  <div className="crm-opp-drawer-kv-row">
                    <span className="crm-opp-drawer-kv-lbl">Hoạt động cuối</span>
                    <span className="crm-opp-drawer-kv-val">
                      {formatVietnamDateTime(data.lastActivityAtUtc || data.createdAt)}
                    </span>
                  </div>

                  {data.closedAtUtc && (
                    <div className="crm-opp-drawer-kv-row">
                      <span className="crm-opp-drawer-kv-lbl">Ngày đóng</span>
                      <span className="crm-opp-drawer-kv-val">
                        {formatVietnamDateTime(data.closedAtUtc)}
                      </span>
                    </div>
                  )}

                  {data.lostReason && (
                    <div className="crm-opp-drawer-kv-row">
                      <span className="crm-opp-drawer-kv-lbl">Lý do thất bại</span>
                      <span className="crm-opp-drawer-kv-val crm-opp-lost-text">
                        {data.lostReason}
                      </span>
                    </div>
                  )}
                </div>
              </div>

              {/* Người theo dõi (Watchers) */}
              <div className="crm-opp-drawer-card">
                <div className="crm-opp-drawer-card-header">
                  <h4 className="crm-opp-drawer-section-title">
                    Người theo dõi ({data.watcherUserIds?.length || 0})
                  </h4>
                  {!isReadOnly && !addingWatcher && (
                    <button
                      type="button"
                      className="crm-opp-btn-link"
                      onClick={() => setAddingWatcher(true)}
                      data-testid="btn-add-watcher-toggle"
                    >
                      + Thêm người
                    </button>
                  )}
                </div>

                {!isReadOnly && addingWatcher && (
                  <div className="crm-opp-add-watcher-box">
                    <SearchableSelect
                      className="crm-opp-select crm-opp-select--sm"
                      value={selectedWatcherId}
                      onChange={(e) => setSelectedWatcherId(e.target.value)}
                      data-testid="select-new-watcher"
                    >
                      <option value="">Chọn nhân viên...</option>
                      {users
                        .filter((u) => !data.watcherUserIds?.includes(u.id))
                        .map((u) => (
                          <option key={u.id} value={u.id}>
                            {u.displayName || u.userName}
                          </option>
                        ))}
                    </SearchableSelect>
                    <button
                      type="button"
                      className="crm-opp-btn crm-opp-btn--primary crm-opp-btn--sm"
                      onClick={handleAddWatcher}
                      disabled={!selectedWatcherId}
                      data-testid="btn-confirm-add-watcher"
                    >
                      Lưu
                    </button>
                    <button
                      type="button"
                      className="crm-opp-btn crm-opp-btn--ghost crm-opp-btn--sm"
                      onClick={() => {
                        setAddingWatcher(false)
                        setSelectedWatcherId('')
                      }}
                    >
                      Huỷ
                    </button>
                  </div>
                )}

                <div className="crm-opp-watchers-list" data-testid="drawer-watchers-list">
                  {(!data.watcherUserIds || data.watcherUserIds.length === 0) ? (
                    <p className="crm-opp-empty-hint">Chưa có người theo dõi nào.</p>
                  ) : (
                    data.watcherUserIds.map((wid) => {
                      const u = users.find((user) => user.id === wid)
                      const name = u?.displayName || u?.userName || wid
                      return (
                        <div key={wid} className="crm-opp-watcher-tag" data-testid={`watcher-${wid}`}>
                          <span><Icon name="user" size={14} /> {name}</span>
                          {!isReadOnly && (
                            <button
                              type="button"
                              className="crm-opp-watcher-remove"
                              onClick={() => handleRemoveWatcher(wid)}
                              title="Bỏ theo dõi"
                              aria-label="Bỏ theo dõi"
                              data-testid={`btn-remove-watcher-${wid}`}
                            >
                              <Icon name="close" size={14} />
                            </button>
                          )}
                        </div>
                      )
                    })
                  )}
                </div>
              </div>
            </div>
          )}
        </div>
      </div>
    </div>
  )
}

export default OpportunityDrawer
