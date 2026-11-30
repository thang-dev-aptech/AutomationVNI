import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { OpportunitiesFeature } from '../features/opportunities/OpportunitiesFeature'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

describe('CRM-UX-01 opportunity-empty-state-test', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin',
      email: 'admin@vni.local',
      userName: 'Admin',
      roles: ['Admin'],
    })
    vi.spyOn(opportunityApi, 'listStages').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'filter').mockResolvedValue({ items: [], total: 0, index: 1, size: 20 })
    vi.spyOn(opportunityApi, 'stats').mockImplementation(async (req) => {
      if (req?.assigneeFilter === 'all' && !req.keyword && !req.stageId) {
        return { total: 4, open: 4, won: 0, lost: 0, activity: 0, rev: 0 }
      }
      return { total: 0, open: 0, won: 0, lost: 0, activity: 0, rev: 0 }
    })
  })

  it('mặc định hiện chip Phụ trách: Tôi và gỡ chip gọi filter assignee all', async () => {
    render(
      <MemoryRouter initialEntries={['/tasks']}>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )
    expect(await screen.findByText('Phụ trách: Tôi')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Gỡ phụ trách' }))
    await waitFor(() => {
      expect(opportunityApi.filter).toHaveBeenCalledWith(
        expect.objectContaining({ assigneeFilter: 'all' }),
      )
    })
  })

  it('tổng hệ thống 0 hiện Chưa có cơ hội nào; của tôi rỗng hiện lời mời xem tất cả', async () => {
    opportunityApi.stats.mockResolvedValue({ total: 0, open: 0, won: 0, lost: 0, activity: 0, rev: 0 })
    render(
      <MemoryRouter>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )
    expect(await screen.findByText('Chưa có cơ hội nào')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Tạo cơ hội' })).toBeInTheDocument()
    expect(screen.queryByTestId('opportunity-stats-bar')).not.toBeInTheDocument()

    opportunityApi.stats.mockImplementation(async (req) => (
      req?.assigneeFilter === 'all'
        ? { total: 3, open: 3, won: 0, lost: 0, activity: 0, rev: 0 }
        : { total: 0, open: 0, won: 0, lost: 0, activity: 0, rev: 0 }
    ))
    render(
      <MemoryRouter>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )
    expect(await screen.findByText('Bạn chưa được giao cơ hội nào')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Xem tất cả cơ hội' }))
    await waitFor(() => {
      expect(opportunityApi.filter).toHaveBeenCalledWith(
        expect.objectContaining({ assigneeFilter: 'all' }),
      )
    })
  })

  it('từ khoá loại hết hiện Không tìm thấy và Xoá bộ lọc về mặc định', async () => {
    render(
      <MemoryRouter initialEntries={['/tasks?keyword=khongco']}>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )
    expect(await screen.findByText('Không tìm thấy cơ hội phù hợp')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Lọc \(1\)/ })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Xoá bộ lọc' }))
    await waitFor(() => {
      expect(opportunityApi.filter).toHaveBeenCalledWith(
        expect.objectContaining({ assigneeFilter: 'mine', keyword: null }),
      )
    })
  })

  it('khi rỗng không có nhãn Won/Lost và viewer không thấy Tạo cơ hội', async () => {
    opportunityApi.stats.mockResolvedValue({ total: 0, open: 0, won: 0, lost: 0, activity: 0, rev: 0 })
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-viewer',
      email: 'viewer@vni.local',
      userName: 'Viewer',
      roles: ['Viewer'],
    })
    render(
      <MemoryRouter>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )
    expect(await screen.findByText('Chưa có cơ hội nào')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Tạo cơ hội' })).not.toBeInTheDocument()
    expect(document.body.textContent).not.toMatch(/Won|Lost/)
  })
})
