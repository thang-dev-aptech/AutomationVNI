import React, { useState } from 'react'
import Icon from '../../../shared/components/Icon'
import Button from '../../../shared/components/Button'
import SearchableSelect from '../../../shared/components/SearchableSelect'
import { ZALO_KIND, ZALO_SOURCE } from './zaloKindFilter'

const STATUS_LABELS = { 1: 'Mới', 2: 'Đang xử lý', 3: 'Đã trả lời', 4: 'Bỏ qua' }

export const InboxFilterBar = ({
  channels = [],
  tags = [],
  users = [],
  filters = {},
  onChangeFilters,
  onSearchSubmit,
}) => {
  const [sheetOpen, setSheetOpen] = useState(false)

  const apply = (next) => onChangeFilters && onChangeFilters(next)

  const advanced = []
  if (filters.socialChannelId) {
    const channel = channels.find((item) => item.id === filters.socialChannelId)
    advanced.push({ key: 'socialChannelId', kind: 'Trang', label: channel?.pageName || channel?.name || 'Trang' })
  }
  if (filters.status) advanced.push({ key: 'status', kind: 'Trạng thái', label: STATUS_LABELS[filters.status] || 'Trạng thái' })
  if (filters.tagId) {
    const tag = tags.find((item) => item.id === filters.tagId)
    advanced.push({ key: 'tagId', kind: 'Tag', label: tag?.name || 'Tag', color: tag?.color })
  }
  // Nguồn (Messenger/Facebook…) đã hiện ở cột logo bên trái nên không lặp lại thành chip.
  if (filters.assignedFilter && filters.assignedFilter !== 'all' && filters.assignedFilter !== 'mine') {
    const user = users.find((item) => item.id === filters.assignedFilter)
    advanced.push({ key: 'assignedFilter', kind: 'Phụ trách', label: user?.displayName || user?.userName || 'Phụ trách' })
  }

  const clearKey = (key) => {
    const next = { ...filters, [key]: key === 'assignedFilter' ? 'all' : null }
    apply(next)
  }

  const clearAdvanced = () => {
    apply({
      ...filters,
      socialChannelId: null,
      status: null,
      tagId: null,
      assignedFilter: filters.assignedFilter === 'mine' ? 'mine' : 'all',
    })
    setSheetOpen(false)
  }

  return (
    <div className="crm-inbox-search" data-testid="inbox-filter-bar">
      <div className="crm-inbox-search-line">
        <form
          onSubmit={(e) => {
            e.preventDefault()
            if (onSearchSubmit) onSearchSubmit()
          }}
        >
          <input
            type="text"
            className="crm-form-input"
            placeholder="Tìm theo tên khách, tin nhắn, SĐT..."
            value={filters.keyword || ''}
            onChange={(e) => apply({ ...filters, keyword: e.target.value })}
            data-testid="inbox-search-input"
          />
          <Button type="submit" variant="secondary" size="sm" icon={<Icon name="search" size={14} />} className="crm-inbox-search-submit" data-testid="btn-search-inbox">
            Tìm
          </Button>
        </form>

        <div className="crm-inbox-quick">
          <button
            type="button"
            className={`crm-filter-chip ${filters.unreadOnly ? 'active' : ''}`}
            onClick={() => apply({ ...filters, unreadOnly: !filters.unreadOnly })}
            data-testid="filter-unread-only"
          >
            Chưa đọc
          </button>
          <button
            type="button"
            className={`crm-filter-chip ${filters.assignedFilter === 'mine' ? 'active' : ''}`}
            onClick={() => apply({ ...filters, assignedFilter: filters.assignedFilter === 'mine' ? 'all' : 'mine' })}
            data-testid="filter-mine"
          >
            Của tôi
          </button>
          {filters.source === ZALO_SOURCE && (
            <button
              type="button"
              className={`crm-filter-chip ${filters.zaloKind === ZALO_KIND.PERSONAL ? 'active' : ''}`}
              aria-pressed={filters.zaloKind === ZALO_KIND.PERSONAL}
              onClick={() => apply({ ...filters, zaloKind: filters.zaloKind === ZALO_KIND.PERSONAL ? null : ZALO_KIND.PERSONAL })}
              data-testid="filter-zalo-personal"
            >
              Zalo cá nhân
            </button>
          )}
          <button type="button" className="crm-filter-chip" onClick={() => setSheetOpen((open) => !open)} data-testid="btn-open-filters">
            Bộ lọc ({advanced.length})
          </button>
        </div>
      </div>

      {advanced.length > 0 && (
        <div data-testid="active-filter-chips" className="crm-active-filters">
          {advanced.map((chip) => (
            <span key={chip.key} className="crm-active-filter" data-testid={`filter-chip-${chip.key}`}>
              {chip.color && <span className="crm-active-filter__dot" style={{ backgroundColor: chip.color }} aria-hidden="true" />}
              <span className="crm-active-filter__kind">{chip.kind}:</span>
              <span className="crm-active-filter__label" title={chip.label}>{chip.label}</span>
              <button type="button" className="crm-chip-remove crm-active-filter__remove" aria-label={`Gỡ ${chip.label}`} onClick={() => clearKey(chip.key)}>
                <Icon name="close" size={13} />
              </button>
            </span>
          ))}
        </div>
      )}

      <div hidden={!sheetOpen} className="crm-inbox-filter-sheet" role="dialog" aria-label="Bộ lọc hộp thư" data-testid="inbox-filter-sheet">
          <SearchableSelect
            className="crm-form-input"
            aria-label="Trang"
            value={filters.socialChannelId || ''}
            onChange={(e) => apply({ ...filters, socialChannelId: e.target.value || null })}
            data-testid="select-filter-channel"
          >
            <option value="">Trang</option>
            {channels.map((ch) => (
              <option key={ch.id} value={ch.id}>{ch.pageName || ch.name}</option>
            ))}
          </SearchableSelect>
          <SearchableSelect
            className="crm-form-input"
            aria-label="Trạng thái"
            value={filters.status ?? ''}
            onChange={(e) => apply({ ...filters, status: e.target.value ? parseInt(e.target.value, 10) : null })}
            data-testid="select-filter-status"
          >
            <option value="">Mọi trạng thái</option>
            <option value="1">Mới</option>
            <option value="2">Đang xử lý</option>
            <option value="3">Đã trả lời</option>
            <option value="4">Bỏ qua</option>
          </SearchableSelect>
          <SearchableSelect
            className="crm-form-input"
            aria-label="Phụ trách"
            value={filters.assignedFilter || 'all'}
            onChange={(e) => apply({ ...filters, assignedFilter: e.target.value || 'all' })}
            data-testid="select-filter-assignee"
          >
            <option value="all">Mọi người</option>
            <option value="mine">Của tôi</option>
            <option value="unassigned">Chưa gán</option>
            {users.map((u) => (
              <option key={u.id} value={u.id}>{u.displayName || u.userName}</option>
            ))}
          </SearchableSelect>
          <SearchableSelect
            className="crm-form-input"
            aria-label="Tag"
            value={filters.tagId || ''}
            onChange={(e) => apply({ ...filters, tagId: e.target.value || null })}
            data-testid="select-filter-tag"
          >
            <option value="">Tag</option>
            {tags.map((t) => (
              <option key={t.id} value={t.id}>{t.name}</option>
            ))}
          </SearchableSelect>
          <div className="crm-inbox-filter-sheet-actions">
            <Button type="button" variant="ghost" size="sm" onClick={clearAdvanced}>Xoá lọc</Button>
            <Button type="button" variant="primary" size="sm" onClick={() => setSheetOpen(false)}>Áp dụng</Button>
          </div>
        </div>
    </div>
  )
}

export default InboxFilterBar
