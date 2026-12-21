import React, { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useAuth } from '../../auth/useAuth'
import { opportunityApi } from './api/opportunityApi'
import { OpportunityStatsBar } from './components/OpportunityStatsBar'
import { OpportunityTable } from './components/OpportunityTable'
import { OpportunityPipeline } from './components/OpportunityPipeline'
import { OpportunityFilters } from './components/OpportunityFilters'
import { ColumnSettings } from './components/ColumnSettings'
import { getStoredColumns, setStoredColumns } from './components/columnSettingsConfig'
import { OpportunityDrawer } from './components/OpportunityDrawer'
import { OpportunityFormModal } from './components/OpportunityFormModal'
import { Icon } from '../../shared/components/Icon'
import './OpportunitiesFeature.css'

export const OpportunitiesFeature = () => {
  const [searchParams, setSearchParams] = useSearchParams()
  const { canManage, canCare, isReadOnly } = useAuth()

  // URL state parameters
  const view = searchParams.get('view') || 'table'
  const rawTab = searchParams.get('tab') || 'all'
  const activeTab = ['all', 'open', 'archived'].includes(rawTab) ? rawTab : 'all'
  const stage = searchParams.get('stage') || ''
  const assignee = searchParams.get('assignee') || 'mine'
  const keyword = searchParams.get('keyword') || ''
  const pageIndex = parseInt(searchParams.get('index') || '1', 10) || 1
  const source = searchParams.get('source') ? Number(searchParams.get('source')) : null

  // Local state
  const [stages, setStages] = useState([])
  const [users, setUsers] = useState([])
  const [seenCanCare, setSeenCanCare] = useState(canCare)
  if (seenCanCare !== canCare) {
    setSeenCanCare(canCare)
    if (!canCare) setUsers([])
  }
  const [stats, setStats] = useState(null)
  const [systemTotal, setSystemTotal] = useState(null)
  const [statsLoading, setStatsLoading] = useState(false)

  const [items, setItems] = useState([])
  const [total, setTotal] = useState(0)
  const [tableLoading, setTableLoading] = useState(false)
  const [tableError, setTableError] = useState(null)

  const [columns, setColumns] = useState(() => getStoredColumns())
  const [showFilters, setShowFilters] = useState(false)

  // Drawer & Form modal state
  const [selectedOpportunityId, setSelectedOpportunityId] = useState(null)
  const [isDrawerOpen, setIsDrawerOpen] = useState(false)
  const [isFormModalOpen, setIsFormModalOpen] = useState(false)
  const [formInitialData, setFormInitialData] = useState(null)

  // Sync ?opportunity=<id> URL parameter to auto-open drawer
  const oppParam = searchParams.get('opportunity')
  const [seenOppParam, setSeenOppParam] = useState(null)
  if (oppParam !== seenOppParam) {
    setSeenOppParam(oppParam)
    if (oppParam) {
      setSelectedOpportunityId(oppParam)
      setIsDrawerOpen(true)
    }
  }

  // Giai đoạn luôn tải (người dùng vẫn cần để lọc/hiển thị); người dùng chỉ tải khi vai trò được phép
  // (GET /Users chỉ cho phép vai trò phù hợp). Hai lookup độc lập: một bên lỗi không chặn bên kia.
  useEffect(() => {
    let mounted = true
    opportunityApi
      .listStages()
      .then((stageList) => {
        if (mounted) setStages(stageList || [])
      })
      .catch(() => {
        // Lookup lỗi: bộ lọc giai đoạn rỗng, không chặn trang
      })
    return () => {
      mounted = false
    }
  }, [])

  useEffect(() => {
    if (!canCare) return undefined
    let mounted = true
    opportunityApi
      .listUsers()
      .then((userList) => {
        if (mounted) setUsers(userList || [])
      })
      .catch(() => {
        // Lookup lỗi: bộ lọc người phụ trách chỉ còn các lựa chọn cố định
      })
    return () => {
      mounted = false
    }
  }, [canCare])

  // Helper to update search params
  // push=true: đổi view/tab tạo một mục lịch sử (Back quay lại); keyword/index vẫn replace.
  const updateUrlParams = useCallback((paramsToUpdate, { push = false } = {}) => {
    setSearchParams(
      (prev) => {
        const next = new URLSearchParams(prev)
        Object.entries(paramsToUpdate).forEach(([key, val]) => {
          if (val === null || val === undefined || val === '') {
            next.delete(key)
          } else {
            next.set(key, String(val))
          }
        })
        return next
      },
      { replace: !push }
    )
  }, [setSearchParams])

  // View switch handler
  const handleViewChange = (newView) => {
    updateUrlParams({ view: newView }, { push: true })
  }

  // Tab switch handler
  const handleTabChange = (newTab) => {
    updateUrlParams({
      tab: newTab === 'all' ? null : newTab,
      index: null,
    }, { push: true })
  }

  // Filter change handler
  const handleFilterChange = (filterUpdates) => {
    const params = { ...filterUpdates }
    if (params.stage !== undefined) {
      params.stage = filterUpdates.stage
      delete params.stageId
    }
    if (params.index === 1) {
      params.index = null // omit index=1 to keep URL clean
    }
    updateUrlParams(params)
  }

  // Filter reset handler
  const handleFilterReset = () => {
    updateUrlParams({
      stage: null,
      keyword: null,
      source: null,
      assignee: 'mine',
      index: null,
    })
  }

  // Page change handler
  const handlePageChange = (newIndex) => {
    updateUrlParams({
      index: newIndex <= 1 ? null : newIndex,
    })
  }

  // Column settings change handler
  const handleColumnChange = (newColumns) => {
    setColumns(newColumns)
    setStoredColumns(newColumns)
  }

  // Một snapshot bộ lọc từ URL cho CẢ thống kê và dữ liệu đang xem (bảng hoặc pipeline).
  // Bảng: status/isArchived theo tab. Pipeline: luôn phạm vi chưa lưu trữ (tab bảng không rò sang).
  const isPipelineView = view === 'pipeline'
  const filterSnapshot = useMemo(() => {
    let status = null
    let isArchived = false
    if (!isPipelineView) {
      if (activeTab === 'open') {
        status = 1
      } else if (activeTab === 'archived') {
        isArchived = true
      }
    }
    return {
      assigneeFilter: assignee || 'mine',
      stageId: stage || null,
      keyword: keyword || null,
      source: source || null,
      status,
      isArchived,
    }
  }, [isPipelineView, activeTab, assignee, stage, keyword, source])

  // Thống kê và số trên tab là bức tranh tổng của phạm vi "Tất cả" (chưa lưu trữ, mọi trạng thái):
  // theo phụ trách/giai đoạn/từ khoá/nguồn nhưng KHÔNG theo tab — bấm "Đang mở" chỉ lọc bảng,
  // không làm Thắng/Doanh thu/số "Tất cả" về 0 (người dùng báo lỗi 2026-12-01).
  const statsSnapshot = useMemo(
    () => ({
      assigneeFilter: assignee || 'mine',
      stageId: stage || null,
      keyword: keyword || null,
      source: source || null,
      status: null,
      isArchived: false,
    }),
    [assignee, stage, keyword, source],
  )

  // Generation counter: response của lần tải cũ (đã đổi bộ lọc/tab/view) bị bỏ qua.
  const statsGeneration = useRef(0)
  const tableGeneration = useRef(0)

  // Load stats
  const fetchStats = useCallback(async () => {
    const generation = ++statsGeneration.current
    setStatsLoading(true)
    try {
      const overall = await opportunityApi.stats({
        assigneeFilter: 'all',
        stageId: null,
        keyword: null,
        source: null,
        status: null,
        isArchived: false,
      })
      if (generation !== statsGeneration.current) return
      const data = await opportunityApi.stats(statsSnapshot)
      if (generation !== statsGeneration.current) return
      setStats(data)
      setSystemTotal(Number(overall?.total) || 0)
    } catch {
      // stats failure shouldn't block table
    } finally {
      if (generation === statsGeneration.current) setStatsLoading(false)
    }
  }, [statsSnapshot])

  // Load opportunities table items
  const fetchOpportunities = useCallback(async () => {
    const generation = ++tableGeneration.current
    setTableLoading(true)
    setTableError(null)

    try {
      const res = await opportunityApi.filter({
        ...filterSnapshot,
        index: pageIndex,
        size: 20,
      })
      if (generation !== tableGeneration.current) return
      setItems(res?.items || [])
      setTotal(res?.total || 0)
    } catch (err) {
      if (generation !== tableGeneration.current) return
      setTableError(err?.response?.data?.message || err?.message || 'Không thể tải danh sách cơ hội')
    } finally {
      if (generation === tableGeneration.current) setTableLoading(false)
    }
  }, [filterSnapshot, pageIndex])

  // Reload when filters/tab/view change; cleanup vô hiệu hoá response đang bay.
  useEffect(() => {
    async function load() {
      await fetchStats()
    }
    void load()
    const generations = statsGeneration
    return () => {
      generations.current += 1
    }
  }, [fetchStats])

  useEffect(() => {
    if (isPipelineView) {
      // Pipeline tự tải dữ liệu; huỷ response bảng còn treo từ trước khi chuyển view.
      tableGeneration.current += 1
      return undefined
    }
    async function load() {
      await fetchOpportunities()
    }
    void load()
    const generations = tableGeneration
    return () => {
      generations.current += 1
    }
  }, [fetchOpportunities, isPipelineView])

  // Làm mới dữ liệu của view hiện hành + thống kê với CÙNG snapshot bộ lọc.
  const [pipelineReloadToken, setPipelineReloadToken] = useState(0)
  const refreshCurrentView = useCallback(() => {
    fetchStats()
    if (isPipelineView) {
      setPipelineReloadToken((n) => n + 1)
    } else {
      fetchOpportunities()
    }
  }, [fetchStats, fetchOpportunities, isPipelineView])

  // Row actions
  const handleRowClick = (oppId) => {
    setSelectedOpportunityId(oppId)
    setIsDrawerOpen(true)
  }

  const handleOpenCreate = (prefilledStageId) => {
    setFormInitialData(prefilledStageId ? { stageId: prefilledStageId } : null)
    setIsFormModalOpen(true)
  }

  const handleEdit = (opp) => {
    setFormInitialData(opp)
    setIsFormModalOpen(true)
  }

  const handleMoveStage = async (oppId, stageIdOrData, lostReason) => {
    if (typeof stageIdOrData === 'object' && stageIdOrData !== null) {
      await opportunityApi.moveStage(oppId, stageIdOrData.stageId, stageIdOrData.lostReason)
    } else {
      await opportunityApi.moveStage(oppId, stageIdOrData, lostReason)
    }
    refreshCurrentView()
  }

  const handleArchive = async (oppId) => {
    try {
      await opportunityApi.archive(oppId)
      refreshCurrentView()
    } catch (err) {
      alert('Lỗi lưu trữ cơ hội: ' + (err?.response?.data?.message || err?.message))
    }
  }

  const handleUnarchive = async (oppId) => {
    try {
      await opportunityApi.unarchive(oppId)
      refreshCurrentView()
    } catch (err) {
      alert('Lỗi bỏ lưu trữ cơ hội: ' + (err?.response?.data?.message || err?.message))
    }
  }

  const handleDelete = async (oppId) => {
    try {
      await opportunityApi.delete(oppId)
      refreshCurrentView()
    } catch (err) {
      alert('Lỗi xoá cơ hội: ' + (err?.response?.data?.message || err?.message))
    }
  }

  const handleFormSuccess = () => {
    setIsFormModalOpen(false)
    setFormInitialData(null)
    refreshCurrentView()
  }

  // Count active non-default filters
  const activeFilterCount = useMemo(() => {
    let count = 0
    if (stage) count++
    if (keyword) count++
    if (source) count++
    if (assignee && assignee !== 'mine') count++
    return count
  }, [stage, keyword, source, assignee])

  const hasNarrowingFilter = Boolean(
    keyword || stage || source || (assignee && assignee !== 'mine') || activeTab !== 'all',
  )
  const emptyKind = hasNarrowingFilter ? 'filtered' : systemTotal === 0 ? 'none' : 'unassigned'

  const assigneeChipLabel = (() => {
    if (assignee === 'mine') return 'Phụ trách: Tôi'
    if (assignee === 'unassigned') return 'Phụ trách: Chưa gán'
    const user = users.find((u) => u.id === assignee)
    return `Phụ trách: ${user ? (user.displayName || user.userName) : 'Nhân viên đã chọn'}`
  })()

  return (
    <div className="crm-opp-feature" data-testid="opportunities-feature">
      {/* 1. Header: Tiêu đề "Cơ hội", nút chuyển Bảng | Pipeline */}
      <header className="crm-opp-header" data-testid="opportunity-header">
        <div className="crm-opp-header-left">
          <h1 className="crm-opp-title">Cơ hội</h1>
          <div className="crm-opp-view-switcher" role="radiogroup" aria-label="Chế độ xem">
            <button
              type="button"
              className={`crm-opp-view-btn ${view !== 'pipeline' ? 'crm-opp-view-btn--active' : ''}`}
              onClick={() => handleViewChange('table')}
              data-testid="btn-view-table"
              aria-pressed={view !== 'pipeline'}
            >
              <Icon name="table" size={16} /> Bảng
            </button>
            <button
              type="button"
              className={`crm-opp-view-btn ${view === 'pipeline' ? 'crm-opp-view-btn--active' : ''}`}
              onClick={() => handleViewChange('pipeline')}
              data-testid="btn-view-pipeline"
              aria-pressed={view === 'pipeline'}
            >
              <Icon name="kanban" size={16} /> Pipeline
            </button>
          </div>
        </div>
      </header>

      {assignee && assignee !== 'all' && (
        <div
          className="crm-opp-active-filters"
          data-testid="assignee-chip"
          role="group"
          aria-label="Bộ lọc đang áp dụng"
        >
          <span className="crm-opp-active-filters-lbl">
            <Icon name="filter" size={14} /> Đang lọc
          </span>
          <span className="crm-opp-filter-chip">
            <span>{assigneeChipLabel}</span>
            <button
              type="button"
              className="crm-chip-remove crm-opp-filter-chip-remove"
              aria-label="Gỡ phụ trách"
              title="Gỡ bộ lọc, xem cơ hội của mọi người"
              onClick={() => handleFilterChange({ assignee: 'all' })}
            >
              <Icon name="x" size={12} />
            </button>
          </span>
        </div>
      )}

      {items.length > 0 && <OpportunityStatsBar stats={stats} loading={statsLoading} />}

      {/* 3. Main Content: Pipeline vs Bảng */}
      {view === 'pipeline' ? (
        <OpportunityPipeline
          filters={filterSnapshot}
          reloadToken={pipelineReloadToken}
          stages={stages}
          users={users}
          isReadOnly={isReadOnly}
          onOpenCreate={handleOpenCreate}
          onCardClick={handleRowClick}
          onEdit={handleEdit}
          onDelete={handleDelete}
          onRefresh={() => {
            fetchStats()
          }}
          showFilters={showFilters}
          onToggleFilters={() => setShowFilters((prev) => !prev)}
          activeFilterCount={activeFilterCount}
          childrenFilters={
            <OpportunityFilters
              filters={{
                keyword,
                stageId: stage,
                stage,
                assignee,
                source,
              }}
              onChange={handleFilterChange}
              stages={stages}
              users={users}
              canViewAll={canManage}
              isOpen={showFilters}
              onReset={handleFilterReset}
            />
          }
        />
      ) : (
        <OpportunityTable
          items={items}
          total={total}
          pageIndex={pageIndex}
          pageSize={20}
          loading={tableLoading}
          error={tableError}
          activeTab={activeTab}
          onTabChange={handleTabChange}
          columns={columns}
          stats={stats}
          stages={stages}
          isReadOnly={isReadOnly}
          onOpenCreate={handleOpenCreate}
          onRefresh={() => {
            refreshCurrentView()
          }}
          onRowClick={handleRowClick}
          onEdit={handleEdit}
          onMoveStage={handleMoveStage}
          onArchive={handleArchive}
          onUnarchive={handleUnarchive}
          onDelete={handleDelete}
          onPageChange={handlePageChange}
          emptyKind={emptyKind}
          onShowAll={() => handleFilterChange({ assignee: 'all' })}
          onClearFilters={handleFilterReset}
          showFilters={showFilters}
          onToggleFilters={() => setShowFilters((prev) => !prev)}
          activeFilterCount={activeFilterCount}
          childrenHeaderRight={
            <ColumnSettings columns={columns} onChange={handleColumnChange} />
          }
          childrenFilters={
            <OpportunityFilters
              filters={{
                keyword,
                stageId: stage,
                stage,
                assignee,
                source,
              }}
              onChange={handleFilterChange}
              stages={stages}
              users={users}
              canViewAll={canManage}
              isOpen={showFilters}
              onReset={handleFilterReset}
            />
          }
        />
      )}

      {/* 4. Drawer chi tiết cơ hội */}
      <OpportunityDrawer
        opportunityId={selectedOpportunityId}
        isOpen={isDrawerOpen}
        onClose={() => {
          setIsDrawerOpen(false)
          setSelectedOpportunityId(null)
          if (searchParams.get('opportunity')) {
            updateUrlParams({ opportunity: null })
          }
        }}
        onEdit={(item) => {
          setIsDrawerOpen(false)
          handleEdit(item)
        }}
        onOpportunityUpdated={() => {
          refreshCurrentView()
        }}
        isReadOnly={isReadOnly}
        stages={stages}
        users={users}
      />

      {/* 5. Modal tạo / sửa cơ hội */}
      {!isReadOnly && isFormModalOpen && (
        <OpportunityFormModal
          isOpen={isFormModalOpen}
          onClose={() => {
            setIsFormModalOpen(false)
            setFormInitialData(null)
          }}
          onSuccess={handleFormSuccess}
          initialData={formInitialData}
          stages={stages}
          users={users}
        />
      )}
    </div>
  )
}

export default OpportunitiesFeature
