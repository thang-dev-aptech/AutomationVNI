import React, { useState } from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import CustomerList from '../features/customers/components/CustomerList'
import CustomerProfile from '../features/customers/components/CustomerProfile'
import MergeModal from '../features/customers/components/MergeModal'
import { customerApi } from '../features/customers/api/customerApi'
import { useAuthStore } from '../auth/authStore'

const customersOnPage = (index) => {
  const start = (index - 1) * 50
  return Array.from({ length: index === 1 ? 50 : 1 }, (_, i) => ({
    id: `cust-${start + i + 1}`,
    displayName: `Khách ${start + i + 1}`,
    phoneE164: null,
    createdAt: '2026-01-02T03:04:05Z',
  }))
}

describe('LINT-CRM-01 t3 — effect cụm Khách hàng', () => {
  let errorSpy

  beforeEach(() => {
    vi.restoreAllMocks()
    errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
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

  it('danh sách gọi filter đúng một lần khi mount, khi đổi trang và khi đổi bộ lọc', async () => {
    const filterSpy = vi.spyOn(customerApi, 'filter').mockImplementation(async (req) => ({
      items: customersOnPage(req.index),
      total: 51,
      index: req.index,
      size: 50,
    }))

    render(
      <MemoryRouter>
        <CustomerList onSelectCustomer={vi.fn()} />
      </MemoryRouter>,
    )

    await screen.findByTestId('customer-row-cust-1')
    expect(filterSpy).toHaveBeenCalledTimes(1)
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({
      index: 1,
      size: 50,
      keyword: null,
      hasPhone: null,
    }))

    fireEvent.click(screen.getByTestId('btn-next-page'))
    await screen.findByTestId('customer-row-cust-51')
    expect(filterSpy).toHaveBeenCalledTimes(2)
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ index: 2, keyword: null, hasPhone: null }))

    fireEvent.change(screen.getByTestId('customer-filter-has-phone'), { target: { value: 'true' } })
    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(3))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ index: 1, hasPhone: true, keyword: null }))

    fireEvent.change(screen.getByTestId('customer-search-input'), { target: { value: 'an' } })
    fireEvent.click(screen.getByTestId('btn-search-customer'))
    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(4))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ index: 1, keyword: 'an', hasPhone: true }))
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('hồ sơ gọi API tải đúng một lần khi mount và khi đổi id', async () => {
    const getSpy = vi.spyOn(customerApi, 'get').mockImplementation(async (id) => ({
      id,
      displayName: `Tên ${id}`,
      phoneE164: null,
      identities: [],
    }))
    const timelineSpy = vi.spyOn(customerApi, 'getTimeline').mockResolvedValue([])
    const notesSpy = vi.spyOn(customerApi, 'listNotes').mockResolvedValue([])

    function Harness() {
      const [id, setId] = useState('a')
      return (
        <>
          <button type="button" onClick={() => setId('b')}>đổi id</button>
          <CustomerProfile customerId={id} onBack={vi.fn()} />
        </>
      )
    }

    render(<Harness />)
    expect(await screen.findByText('Tên a')).toBeInTheDocument()
    expect(getSpy).toHaveBeenCalledTimes(1)
    expect(getSpy).toHaveBeenCalledWith('a')
    expect(timelineSpy).toHaveBeenCalledTimes(1)
    expect(notesSpy).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByRole('button', { name: 'đổi id' }))
    expect(await screen.findByText('Tên b')).toBeInTheDocument()
    expect(getSpy).toHaveBeenCalledTimes(2)
    expect(getSpy).toHaveBeenLastCalledWith('b')
    expect(timelineSpy).toHaveBeenCalledTimes(2)
    expect(notesSpy).toHaveBeenCalledTimes(2)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('MergeModal mở, đóng, mở lại đưa ID giữ lại về giá trị ban đầu và tải lại gợi ý', async () => {
    const suggestions = vi.spyOn(customerApi, 'listMergeSuggestions').mockResolvedValue([])

    function Harness() {
      const [open, setOpen] = useState(false)
      return (
        <>
          <button type="button" onClick={() => setOpen(true)}>mở</button>
          <button type="button" onClick={() => setOpen(false)}>đóng</button>
          <MergeModal isOpen={open} onClose={() => setOpen(false)} initialCustomerId="kept-1" />
        </>
      )
    }

    render(<Harness />)
    expect(suggestions).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: 'mở' }))
    const kept = await screen.findByTestId('input-kept-id')
    expect(kept).toHaveValue('kept-1')
    await waitFor(() => expect(suggestions).toHaveBeenCalledTimes(1))

    fireEvent.change(kept, { target: { value: 'đã sửa' } })
    fireEvent.change(screen.getByTestId('input-source-id'), { target: { value: 'src-9' } })

    fireEvent.click(screen.getByRole('button', { name: 'đóng' }))
    expect(screen.queryByTestId('merge-modal')).not.toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'mở' }))
    expect(await screen.findByTestId('input-kept-id')).toHaveValue('kept-1')
    expect(screen.getByTestId('input-source-id')).toHaveValue('src-9')
    await waitFor(() => expect(suggestions).toHaveBeenCalledTimes(2))
    expect(errorSpy).not.toHaveBeenCalled()
  })
})
