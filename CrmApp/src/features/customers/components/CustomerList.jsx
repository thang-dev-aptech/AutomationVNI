import React, { useState, useEffect, useRef, useCallback } from 'react'
import { Link } from 'react-router-dom'
import { customerApi } from '../api/customerApi'
import { useAuth } from '../../../auth/useAuth'
import Button from '../../../shared/components/Button'
import Badge from '../../../shared/components/Badge'
import Icon from '../../../shared/components/Icon'
import ActionMenu from '../../../shared/components/ActionMenu'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { formatVnPhone } from '../../../shared/utils/phone'
import CsvImportModal from './CsvImportModal'
import MergeModal from './MergeModal'
import SearchableSelect from '../../../shared/components/SearchableSelect'

const PAGE_SIZE = 50

export const CustomerList = ({ onSelectCustomer }) => {
  const { canCare, canManage } = useAuth()
  const [customers, setCustomers] = useState([])
  const [total, setTotal] = useState(0)
  const [pageIndex, setPageIndex] = useState(1)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState(null)

  // keywordDraft = đang gõ; appliedKeyword = đã submit / dùng trong request
  const [keywordDraft, setKeywordDraft] = useState('')
  const [appliedKeyword, setAppliedKeyword] = useState('')
  const [hasPhoneFilter, setHasPhoneFilter] = useState('all') // 'all' | 'true' | 'false'

  const [createModalOpen, setCreateModalOpen] = useState(false)
  const [newName, setNewName] = useState('')
  const [newPhone, setNewPhone] = useState('')
  const [creating, setCreating] = useState(false)

  const [importModalOpen, setImportModalOpen] = useState(false)
  const [mergeModalOpen, setMergeModalOpen] = useState(false)
  const [pendingHide, setPendingHide] = useState(null)

  const requestGenRef = useRef(0)

  const maxPage = Math.max(1, Math.ceil(total / PAGE_SIZE) || 1)
  const startItem = total === 0 ? 0 : (pageIndex - 1) * PAGE_SIZE + 1
  const endItem = total === 0 ? 0 : Math.min(pageIndex * PAGE_SIZE, total)
  const filterStamp = `${hasPhoneFilter}\0${appliedKeyword}`
  const [seenFilterStamp, setSeenFilterStamp] = useState(filterStamp)
  if (seenFilterStamp !== filterStamp) {
    setSeenFilterStamp(filterStamp)
    setPageIndex(1)
  }

  const loadCustomers = useCallback(async function loadCustomers(index, keyword = appliedKeyword) {
    const gen = ++requestGenRef.current
    setLoading(true)
    setError(null)
    try {
      const payload = {
        keyword: keyword.trim() || null,
        hasPhone: hasPhoneFilter === 'true' ? true : hasPhoneFilter === 'false' ? false : null,
        index,
        size: PAGE_SIZE,
      }
      const data = await customerApi.filter(payload)
      if (gen !== requestGenRef.current) return

      const items = data?.items || []
      const nextTotal = typeof data?.total === 'number' ? data.total : items.length
      const nextMaxPage = Math.max(1, Math.ceil(nextTotal / PAGE_SIZE) || 1)

      // Total giảm (sau xoá): kéo về trang hợp lệ và tải lại trong cùng generation chain
      if (index > nextMaxPage) {
        setTotal(nextTotal)
        setPageIndex(nextMaxPage)
        // Cho phép request kế tiếp ghi kết quả; giảm gen hiện tại bằng cách gọi lại
        await loadCustomers(nextMaxPage, keyword)
        return
      }

      setCustomers(items)
      setTotal(nextTotal)
      setPageIndex(index)
    } catch (err) {
      if (gen !== requestGenRef.current) return
      setError(err?.response?.data?.message || err?.message || 'Không thể tải danh sách khách hàng')
    } finally {
      if (gen === requestGenRef.current) {
        setLoading(false)
      }
    }
  }, [appliedKeyword, hasPhoneFilter])

  // Đổi hasPhone hoặc appliedKeyword → tải lại trang 1. Trang được đưa về 1 trong lúc render.
  useEffect(() => {
    async function loadFirstPage() {
      await loadCustomers(1, appliedKeyword)
    }
    void loadFirstPage()
  }, [hasPhoneFilter, appliedKeyword, loadCustomers])

  const handleSearchSubmit = (e) => {
    e.preventDefault()
    setAppliedKeyword(keywordDraft.trim())
  }

  const handlePageChange = (nextIndex) => {
    if (nextIndex < 1 || nextIndex > maxPage || loading) return
    loadCustomers(nextIndex, appliedKeyword)
  }

  const handleCreateCustomer = async (e) => {
    e.preventDefault()
    if (!newName.trim() || !canCare) return
    setCreating(true)
    try {
      await customerApi.create({
        displayName: newName.trim(),
        phoneE164: newPhone.trim() || null,
      })
      setNewName('')
      setNewPhone('')
      setCreateModalOpen(false)
      loadCustomers(1, appliedKeyword)
    } catch (err) {
      alert('Lỗi tạo khách: ' + (err?.response?.data?.message || err?.message))
    } finally {
      setCreating(false)
    }
  }

  const handleDeleteCustomer = async (id) => {
    if (!canManage) return
    try {
      await customerApi.softDelete(id)
      await loadCustomers(pageIndex, appliedKeyword)
    } catch (err) {
      alert('Lỗi xoá khách hàng: ' + (err?.response?.data?.message || err?.message))
    } finally {
      setPendingHide(null)
    }
  }

  const handleExportCsv = async () => {
    if (!canManage) return
    try {
      const blob = await customerApi.exportCsv()
      const url = window.URL.createObjectURL(new Blob([blob]))
      const link = document.createElement('a')
      link.href = url
      link.setAttribute('download', `danh-sach-khach-hang-${Date.now()}.csv`)
      document.body.appendChild(link)
      link.click()
      link.remove()
    } catch (err) {
      alert('Lỗi khi xuất file CSV: ' + (err?.message || ''))
    }
  }

  return (
    <div>
      <div className="crm-page-header">
        <div>
          <h2 style={{ margin: 0, fontSize: '20px', fontWeight: '800' }}>Hồ sơ Khách hàng</h2>
          <p style={{ margin: '4px 0 0', fontSize: '14px', color: 'var(--crm-text-muted)' }}>
            Quản lý hồ sơ, danh tính đa kênh và hoạt động chăm sóc
          </p>
        </div>

        <div className="crm-header-actions" data-testid="customer-actions-bar">
          {canCare && (
            <>
              <Button
                variant="primary"
                icon={<Icon name="plus" size={16} />}
                onClick={() => setCreateModalOpen(true)}
                data-testid="btn-create-customer"
              >
                Tạo khách tay
              </Button>
              <Button
                variant="secondary"
                onClick={() => setMergeModalOpen(true)}
                data-testid="btn-merge-customer"
              >
                Gợi ý gộp
              </Button>
            </>
          )}

          {canManage && (
            <>
              <Button
                variant="outline"
                onClick={() => setImportModalOpen(true)}
                data-testid="btn-import-csv"
              >
                Nhập CSV
              </Button>
              <Button
                variant="outline"
                onClick={handleExportCsv}
                data-testid="btn-export-customers"
              >
                Xuất CSV
              </Button>
            </>
          )}
        </div>
      </div>

      <form onSubmit={handleSearchSubmit} style={{ display: 'flex', gap: '12px', marginBottom: '20px', flexWrap: 'wrap' }}>
        <input
          type="text"
          className="crm-form-input"
          placeholder="Tìm theo tên hoặc số điện thoại..."
          value={keywordDraft}
          onChange={(e) => setKeywordDraft(e.target.value)}
          style={{ maxWidth: '360px', flex: 1 }}
          data-testid="customer-search-input"
        />
        <SearchableSelect
          className="crm-form-input"
          style={{ width: 'auto', cursor: 'pointer' }}
          value={hasPhoneFilter}
          onChange={(e) => setHasPhoneFilter(e.target.value)}
          data-testid="customer-filter-has-phone"
        >
          <option value="all">Tất cả khách hàng</option>
          <option value="true">Có số điện thoại</option>
          <option value="false">Chưa có số điện thoại</option>
        </SearchableSelect>
        <Button type="submit" variant="secondary" icon={<Icon name="search" size={16} />} data-testid="btn-search-customer">
          Tìm kiếm
        </Button>
      </form>

      {error && (
        <div className="crm-anim-alert" style={{ padding: '12px', background: 'var(--crm-danger-light)', color: 'var(--crm-danger-text)', borderRadius: 'var(--crm-radius-md)', marginBottom: '16px' }}>
          {error}
        </div>
      )}

      <div className="crm-table-container">
        <table className="crm-table" data-testid="customer-table" style={{ width: '100%' }}>
          <thead>
            <tr>
              <th>Khách hàng</th>
              <th>Số điện thoại</th>
              <th>Phụ trách</th>
              <th>Liên hệ cuối</th>
              <th className="crm-customer-actions-cell">Thao tác</th>
            </tr>
          </thead>
          <tbody>
            {loading && customers.length === 0 ? (
              <tr>
                <td colSpan={5} style={{ textAlign: 'center', padding: '32px', color: 'var(--crm-text-muted)' }}>
                  Đang tải danh sách khách hàng...
                </td>
              </tr>
            ) : customers.length === 0 ? (
              <tr>
                <td colSpan={5} style={{ textAlign: 'center', padding: '32px', color: 'var(--crm-text-muted)' }}>
                  Không tìm thấy khách hàng nào phù hợp với bộ lọc.
                </td>
              </tr>
            ) : (
              customers.map((c) => (
                <tr key={c.id} data-testid={`customer-row-${c.id}`} style={{ cursor: 'pointer' }}>
                  <td>
                    <Link
                      className="crm-customer-name"
                      data-testid={`customer-name-${c.id}`}
                      to={`/customers/${c.id}`}
                      style={{ color: 'var(--crm-primary)', fontWeight: 700, textDecoration: 'none' }}
                    >
                      {c.displayName}
                    </Link>
                  </td>
                  <td onClick={() => onSelectCustomer(c.id)}>
                    {c.phoneE164 ? (
                      <Badge variant="success" size="sm">{formatVnPhone(c.phoneE164)}</Badge>
                    ) : (
                      <span style={{ color: 'var(--crm-text-subtle)', fontSize: '13px' }}>—</span>
                    )}
                  </td>
                  <td onClick={() => onSelectCustomer(c.id)} data-testid={`customer-assignee-${c.id}`}>
                    {c.assignedToDisplayName || c.assigneeDisplayName || c.assignedTo || '—'}
                  </td>
                  <td onClick={() => onSelectCustomer(c.id)} data-testid={`customer-last-contact-${c.id}`}>
                    {c.lastInteractionAt ? formatVietnamDateTime(c.lastInteractionAt) : '—'}
                  </td>
                  <td className="crm-customer-actions-cell">
                    <div style={{ display: 'flex', gap: '8px' }}>
                      <Button
                        variant="secondary"
                        size="sm"
                        onClick={() => onSelectCustomer(c.id)}
                        data-testid={`btn-view-customer-${c.id}`}
                      >
                        Xem hồ sơ
                      </Button>
                      {canManage && (
                        <ActionMenu
                          triggerLabel="Thao tác khách hàng"
                          trigger={<span aria-hidden="true">⋯</span>}
                          triggerTestId={`customer-actions-${c.id}`}
                          items={[{
                            key: 'hide',
                            label: 'Ẩn khách hàng',
                            testId: `btn-hide-customer-${c.id}`,
                            danger: true,
                            onSelect: () => setPendingHide(c),
                          }]}
                        />
                      )}
                    </div>
                  </td>
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>

      <div
        style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: '12px', gap: '12px', flexWrap: 'wrap' }}
        data-testid="customer-pagination"
      >
        <span style={{ fontSize: '13px', color: 'var(--crm-text-muted)' }} data-testid="customer-pagination-info">
          {startItem} - {endItem} / {total}
        </span>
        <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
          <Button
            variant="secondary"
            size="sm"
            disabled={pageIndex <= 1 || loading}
            onClick={() => handlePageChange(pageIndex - 1)}
            data-testid="btn-prev-page"
          >
            ← Trước
          </Button>
          <span style={{ fontSize: '13px' }}>
            Trang {pageIndex} / {maxPage}
          </span>
          <Button
            variant="secondary"
            size="sm"
            disabled={pageIndex >= maxPage || loading}
            onClick={() => handlePageChange(pageIndex + 1)}
            data-testid="btn-next-page"
          >
            Sau →
          </Button>
        </div>
      </div>

      {createModalOpen && (
        <div
          className="crm-modal-backdrop"
          style={{
            position: 'fixed',
            inset: 0,
            backgroundColor: 'rgba(0,0,0,0.5)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            zIndex: 1000,
            padding: '16px',
          }}
          data-testid="create-customer-modal"
        >
          <div className="crm-modal-panel" style={{ background: '#ffffff', borderRadius: 'var(--crm-radius-lg)', padding: '24px', maxWidth: '420px', width: '100%' }}>
            <h3 style={{ margin: '0 0 16px', fontSize: '18px', fontWeight: '700' }}>Tạo khách hàng mới (Thủ công)</h3>
            <form onSubmit={handleCreateCustomer}>
              <div style={{ marginBottom: '12px' }}>
                <label style={{ display: 'block', fontSize: '13px', fontWeight: '600', marginBottom: '4px' }}>Họ và tên</label>
                <input
                  type="text"
                  className="crm-form-input"
                  required
                  placeholder="Ví dụ: Nguyễn Văn A"
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                  data-testid="input-new-customer-name"
                />
              </div>
              <div style={{ marginBottom: '20px' }}>
                <label style={{ display: 'block', fontSize: '13px', fontWeight: '600', marginBottom: '4px' }}>Số điện thoại (+84...)</label>
                <input
                  type="text"
                  className="crm-form-input"
                  placeholder="Ví dụ: 0912345678 hoặc +84912345678"
                  value={newPhone}
                  onChange={(e) => setNewPhone(e.target.value)}
                  data-testid="input-new-customer-phone"
                />
              </div>
              <div style={{ display: 'flex', justifyContent: 'flex-end', gap: '8px' }}>
                <Button variant="ghost" onClick={() => setCreateModalOpen(false)}>Huỷ</Button>
                <Button type="submit" variant="primary" isLoading={creating} data-testid="btn-save-customer">Lưu khách hàng</Button>
              </div>
            </form>
          </div>
        </div>
      )}

      <CsvImportModal
        isOpen={importModalOpen}
        onClose={() => setImportModalOpen(false)}
        // Giữ modal mở để người dùng đọc tóm tắt kết quả nhập; chỉ tải lại danh sách ở nền.
        onSuccess={() => loadCustomers(1, appliedKeyword)}
      />

      <MergeModal
        isOpen={mergeModalOpen}
        onClose={() => setMergeModalOpen(false)}
        onSuccess={() => {
          setMergeModalOpen(false)
          loadCustomers(1, appliedKeyword)
        }}
      />

      {pendingHide && (
        <ConfirmDialog
          title="Ẩn khách hàng"
          variant="danger"
          onCancel={() => setPendingHide(null)}
          onConfirm={() => handleDeleteCustomer(pendingHide.id)}
        >
          <p>Ẩn {pendingHide.displayName} khỏi danh sách đang dùng. Hồ sơ vẫn được giữ.</p>
        </ConfirmDialog>
      )}
    </div>
  )
}

export default CustomerList
