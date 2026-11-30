import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import CustomerList from '../features/customers/components/CustomerList'
import CustomerProfile from '../features/customers/components/CustomerProfile'
import { customerApi } from '../features/customers/api/customerApi'
import { useAuthStore } from '../auth/authStore'

const customer = {
  id: 'cust-1',
  displayName: 'Nguyễn Văn A',
  phoneE164: null,
  createdAt: '2026-10-06T10:00:00Z',
  identities: [{ id: 'id-1', externalId: 'fb-1', displayName: 'A Facebook', channelName: 'Facebook' }],
}

describe('CRM-UX-01 safe-delete-test', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin', email: 'admin@vni.local', userName: 'Admin', roles: ['Admin'],
    })
    vi.spyOn(customerApi, 'filter').mockResolvedValue({ items: [customer], total: 1, index: 1, size: 50 })
    vi.spyOn(customerApi, 'softDelete').mockResolvedValue({})
    vi.spyOn(customerApi, 'hardDelete').mockResolvedValue({})
    vi.spyOn(customerApi, 'get').mockResolvedValue(customer)
    vi.spyOn(customerApi, 'getTimeline').mockResolvedValue([])
    vi.spyOn(customerApi, 'listNotes').mockResolvedValue([{ id: 'n1', body: 'Ghi chú học phí' }])
  })

  it('dòng không có nút Xoá; menu Ẩn khách hàng mở hộp thoại chứa tên', async () => {
    render(<MemoryRouter><CustomerList onSelectCustomer={vi.fn()} /></MemoryRouter>)
    expect(await screen.findByText('Nguyễn Văn A')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Xoá' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByTestId('customer-actions-cust-1'))
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Ẩn khách hàng' }))
    expect(await screen.findByRole('dialog')).toHaveTextContent('Nguyễn Văn A')
  })

  it('Huỷ không gọi xoá; Xác nhận gọi đúng một lần', async () => {
    render(<MemoryRouter><CustomerList onSelectCustomer={vi.fn()} /></MemoryRouter>)
    await screen.findByText('Nguyễn Văn A')
    fireEvent.click(screen.getByTestId('customer-actions-cust-1'))
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Ẩn khách hàng' }))
    fireEvent.click(screen.getByRole('button', { name: 'Huỷ' }))
    expect(customerApi.softDelete).not.toHaveBeenCalled()

    fireEvent.click(screen.getByTestId('customer-actions-cust-1'))
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Ẩn khách hàng' }))
    fireEvent.click(screen.getByRole('button', { name: 'Xác nhận' }))
    await waitFor(() => expect(customerApi.softDelete).toHaveBeenCalledTimes(1))
    expect(customerApi.softDelete).toHaveBeenCalledWith('cust-1')
  })

  it('xoá hẳn chỉ bật khi gõ đúng tên', async () => {
    render(<MemoryRouter><CustomerProfile customerId="cust-1" /></MemoryRouter>)
    fireEvent.click(await screen.findByTestId('profile-more-actions'))
    fireEvent.click(await screen.findByTestId('btn-hard-delete-profile'))
    const confirm = screen.getByRole('button', { name: 'Xoá hẳn' })
    expect(confirm).toBeDisabled()
    fireEvent.change(screen.getByLabelText('Nhập để xác nhận'), { target: { value: 'Nguyễn Văn' } })
    expect(confirm).toBeDisabled()
    fireEvent.change(screen.getByLabelText('Nhập để xác nhận'), { target: { value: 'Nguyễn Văn A' } })
    expect(confirm).toBeEnabled()
    expect(screen.getByRole('dialog')).toHaveTextContent('Danh tính Facebook: A Facebook')
    expect(screen.getByRole('dialog')).toHaveTextContent('Ghi chú học phí')
  })

  it('viewer không thấy mục xoá', async () => {
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-viewer', email: 'viewer@vni.local', userName: 'Viewer', roles: ['Viewer'],
    })
    render(<MemoryRouter><CustomerList onSelectCustomer={vi.fn()} /></MemoryRouter>)
    expect(await screen.findByText('Nguyễn Văn A')).toBeInTheDocument()
    expect(screen.queryByTestId('customer-actions-cust-1')).not.toBeInTheDocument()

    render(<MemoryRouter><CustomerProfile customerId="cust-1" /></MemoryRouter>)
    expect(await screen.findByTestId('profile-display-name')).toBeInTheDocument()
    expect(screen.queryByTestId('profile-more-actions')).not.toBeInTheDocument()
  })
})
