import React, { useState } from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter, useSearchParams } from 'react-router-dom'
import { OpportunitiesFeature } from '../features/opportunities/OpportunitiesFeature'
import { OpportunityFormModal } from '../features/opportunities/components/OpportunityFormModal'
import { OpportunityDrawer } from '../features/opportunities/components/OpportunityDrawer'
import { LostReasonDialog } from '../features/opportunities/components/LostReasonDialog'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const stages = [
  { id: 'stg-1', name: 'Mới', kind: 1, sortOrder: 1, color: '#3b82f6' },
  { id: 'stg-4', name: 'Thất bại', kind: 3, sortOrder: 6, color: '#ef4444' },
]

describe('LINT-CRM-01 t6 — effect cụm Cơ hội', () => {
  let errorSpy

  beforeEach(() => {
    vi.restoreAllMocks()
    errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
    localStorage.clear()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin',
      email: 'admin@vni.local',
      userName: 'AdminUser',
      roles: ['Admin', 'Reviewer'],
    })
  })

  afterEach(() => {
    errorSpy.mockRestore()
    vi.restoreAllMocks()
  })

  it('gọi filter, stats và pipeline đúng số lần khi mount, đổi tab, gõ từ khoá và đổi view', async () => {
    const filter = vi.spyOn(opportunityApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    const stats = vi.spyOn(opportunityApi, 'stats').mockResolvedValue({ total: 1, open: 1, won: 0, lost: 0 })
    const pipeline = vi.spyOn(opportunityApi, 'pipeline').mockResolvedValue({ columns: [] })
    vi.spyOn(opportunityApi, 'listStages').mockResolvedValue(stages)
    vi.spyOn(opportunityApi, 'listUsers').mockResolvedValue([])

    render(
      <MemoryRouter initialEntries={['/tasks']}>
        <OpportunitiesFeature />
      </MemoryRouter>,
    )

    await waitFor(() => expect(filter).toHaveBeenCalledTimes(1))
    expect(stats).toHaveBeenCalledTimes(2)
    expect(pipeline).not.toHaveBeenCalled()
    expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({
      index: 1,
      keyword: null,
      status: null,
      isArchived: false,
    }))

    fireEvent.click(screen.getByTestId('tab-open'))
    await waitFor(() => expect(filter).toHaveBeenCalledTimes(2))
    expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({ status: 1, keyword: null }))
    expect(stats).toHaveBeenCalledTimes(2)

    fireEvent.click(screen.getByTestId('btn-toggle-filters'))
    fireEvent.change(screen.getByTestId('input-opp-search'), { target: { value: 'anh' } })
    await waitFor(() => expect(filter).toHaveBeenCalledTimes(3))
    expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({ keyword: 'anh', status: 1, index: 1 }))
    expect(stats).toHaveBeenCalledTimes(4)
    await new Promise((resolve) => setTimeout(resolve, 400))
    expect(filter).toHaveBeenCalledTimes(3)
    expect(stats).toHaveBeenCalledTimes(4)

    fireEvent.click(screen.getByTestId('btn-view-pipeline'))
    await waitFor(() => expect(pipeline).toHaveBeenCalledTimes(1))
    expect(filter).toHaveBeenCalledTimes(3)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('FormModal, LostReasonDialog và Drawer mở lại đúng giá trị hiện tại', async () => {
    const get = vi.spyOn(opportunityApi, 'get').mockImplementation(async (id) => ({
      id,
      title: id === 'opp-a' ? 'Cơ hội A' : 'Cơ hội B',
      stageName: 'Mới',
      status: 1,
      expectedValue: 0,
      source: 1,
      watcherUserIds: [],
    }))

    function Dialogs() {
      const [formOpen, setFormOpen] = useState(false)
      const [formId, setFormId] = useState('opp-a')
      const [lostOpen, setLostOpen] = useState(false)
      const [lostTitle, setLostTitle] = useState('Cơ hội A')
      const [drawerOpen, setDrawerOpen] = useState(false)
      const [drawerId, setDrawerId] = useState('opp-a')
      const initialData = {
        id: formId,
        title: formId === 'opp-a' ? 'Cơ hội A' : 'Cơ hội B',
        stageId: 'stg-1',
        expectedValue: 10,
        source: 1,
      }
      return (
        <>
          <button type="button" onClick={() => { setFormId('opp-a'); setFormOpen(true) }}>mở form a</button>
          <button type="button" onClick={() => { setFormOpen(false) }}>đóng form</button>
          <button type="button" onClick={() => { setFormId('opp-b'); setFormOpen(true) }}>mở form b</button>
          <button type="button" onClick={() => { setLostTitle('Cơ hội A'); setLostOpen(true) }}>mở lý do a</button>
          <button type="button" onClick={() => setLostOpen(false)}>đóng lý do</button>
          <button type="button" onClick={() => { setLostTitle('Cơ hội B'); setLostOpen(true) }}>mở lý do b</button>
          <button type="button" onClick={() => { setDrawerId('opp-a'); setDrawerOpen(true) }}>mở drawer a</button>
          <button type="button" onClick={() => setDrawerOpen(false)}>đóng drawer</button>
          <button type="button" onClick={() => { setDrawerId('opp-b'); setDrawerOpen(true) }}>mở drawer b</button>
          <OpportunityFormModal
            isOpen={formOpen}
            onClose={() => setFormOpen(false)}
            initialData={formOpen ? initialData : null}
            stages={stages}
          />
          <LostReasonDialog
            isOpen={lostOpen}
            opportunity={{ id: 'x', title: lostTitle }}
            targetStage={stages[1]}
            onCancel={() => setLostOpen(false)}
          />
          <OpportunityDrawer
            isOpen={drawerOpen}
            opportunityId={drawerId}
            onClose={() => setDrawerOpen(false)}
          />
        </>
      )
    }

    render(
      <MemoryRouter>
        <Dialogs />
      </MemoryRouter>,
    )

    fireEvent.click(screen.getByRole('button', { name: 'mở form a' }))
    expect(await screen.findByTestId('input-form-title')).toHaveValue('Cơ hội A')
    fireEvent.change(screen.getByTestId('input-form-title'), { target: { value: 'đã sửa' } })
    fireEvent.click(screen.getByRole('button', { name: 'đóng form' }))
    fireEvent.click(screen.getByRole('button', { name: 'mở form b' }))
    expect(await screen.findByTestId('input-form-title')).toHaveValue('Cơ hội B')

    fireEvent.click(screen.getByRole('button', { name: 'mở lý do a' }))
    const reason = await screen.findByTestId('input-lost-reason')
    expect(screen.getByText(/Cơ hội A/)).toBeInTheDocument()
    fireEvent.change(reason, { target: { value: 'giá cao' } })
    fireEvent.click(screen.getByRole('button', { name: 'đóng lý do' }))
    fireEvent.click(screen.getByRole('button', { name: 'mở lý do b' }))
    expect(await screen.findByTestId('input-lost-reason')).toHaveValue('')
    expect(screen.getByText(/Cơ hội B/)).toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'mở drawer a' }))
    expect(await screen.findByText('Cơ hội A', { selector: '[data-testid="drawer-opp-title"]' })).toBeInTheDocument()
    expect(get).toHaveBeenCalledTimes(1)
    fireEvent.click(screen.getByRole('button', { name: 'đóng drawer' }))
    fireEvent.click(screen.getByRole('button', { name: 'mở drawer b' }))
    expect(await screen.findByText('Cơ hội B', { selector: '[data-testid="drawer-opp-title"]' })).toBeInTheDocument()
    expect(get).toHaveBeenCalledTimes(2)
    expect(get).toHaveBeenLastCalledWith('opp-b')
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('đóng drawer rồi mở lại cùng ?opportunity= thì tải lại chi tiết', async () => {
    const get = vi.spyOn(opportunityApi, 'get').mockResolvedValue({
      id: 'opp-a',
      title: 'Cơ hội A',
      stageName: 'Mới',
      status: 1,
      expectedValue: 0,
      source: 1,
      watcherUserIds: [],
    })
    vi.spyOn(opportunityApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    vi.spyOn(opportunityApi, 'stats').mockResolvedValue({ total: 0, open: 0, won: 0, lost: 0 })
    vi.spyOn(opportunityApi, 'pipeline').mockResolvedValue({ columns: [] })
    vi.spyOn(opportunityApi, 'listStages').mockResolvedValue(stages)
    vi.spyOn(opportunityApi, 'listUsers').mockResolvedValue([])

    function Reopen() {
      const [, setSearchParams] = useSearchParams()
      return (
        <>
          <button type="button" onClick={() => setSearchParams({ opportunity: 'opp-a' })}>mở lại query</button>
          <OpportunitiesFeature />
        </>
      )
    }

    render(
      <MemoryRouter initialEntries={['/tasks?opportunity=opp-a']}>
        <Reopen />
      </MemoryRouter>,
    )

    expect(await screen.findByText('Cơ hội A', { selector: '[data-testid="drawer-opp-title"]' })).toBeInTheDocument()
    expect(get).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByTestId('btn-close-drawer'))
    await waitFor(() => expect(screen.queryByTestId('opportunity-drawer')).not.toBeInTheDocument())

    fireEvent.click(screen.getByRole('button', { name: 'mở lại query' }))
    expect(await screen.findByText('Cơ hội A', { selector: '[data-testid="drawer-opp-title"]' })).toBeInTheDocument()
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    expect(get).toHaveBeenLastCalledWith('opp-a')
    expect(errorSpy).not.toHaveBeenCalled()
  })
})
