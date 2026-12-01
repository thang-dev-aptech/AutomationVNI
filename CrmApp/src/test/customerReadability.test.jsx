import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { formatVnPhone } from '../shared/utils/phone'
import CustomerList from '../features/customers/components/CustomerList'
import CustomerProfile from '../features/customers/components/CustomerProfile'
import { customerApi } from '../features/customers/api/customerApi'
import { useAuthStore } from '../auth/authStore'
import { readFileSync } from 'node:fs'

const id = '11111111-2222-3333-4444-555555555555'

describe('CRM-UX-01 customer readability', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin', email: 'admin@vni.local', userName: 'Admin', roles: ['Admin'],
    })
    vi.spyOn(customerApi, 'filter').mockResolvedValue({
      items: [{
        id,
        displayName: 'Nguyễn Văn A',
        phoneE164: '+84331766300',
        assignedTo: 'lan.pham',
        assignedToDisplayName: 'Lan',
        lastInteractionAt: '2026-10-07T06:00:00Z',
      }],
      total: 1,
      index: 1,
      size: 50,
    })
    vi.spyOn(customerApi, 'get').mockResolvedValue({
      id, displayName: 'Nguyễn Văn A', phoneE164: '+84331766300', createdAt: '2026-10-06T10:00:00Z', identities: [],
    })
    vi.spyOn(customerApi, 'getTimeline').mockResolvedValue([
      { kind: 'customer-message', title: 'customer-message', body: 'Khách hỏi học phí', at: '2026-10-07T06:00:00Z' },
      { kind: 'page-message', title: 'page-message', body: 'Page trả lời', at: '2026-10-07T06:05:00Z' },
    ])
    vi.spyOn(customerApi, 'listNotes').mockResolvedValue([])
  })

  it('formatVnPhone đổi +84 thành số nội địa có khoảng trắng', () => {
    expect(formatVnPhone('+84331766300')).toBe('0331 766 300')
    expect(formatVnPhone('0901234567')).toBe('0901234567')
  })

  it('danh sách không hiện GUID, tên là liên kết, có phụ trách và liên hệ cuối', async () => {
    render(<MemoryRouter><CustomerList onSelectCustomer={vi.fn()} /></MemoryRouter>)
    const link = await screen.findByRole('link', { name: 'Nguyễn Văn A' })
    expect(link).toHaveAttribute('href', `/customers/${id}`)
    expect(screen.getByTestId('customer-table').textContent).not.toContain(id)
    expect(screen.getByText('0331 766 300')).toBeInTheDocument()
    expect(screen.getByText('Phụ trách')).toBeInTheDocument()
    expect(screen.getByTestId(`customer-assignee-${id}`)).toHaveTextContent('Lan')
    expect(screen.getByTestId(`customer-assignee-${id}`)).not.toHaveTextContent('lan.pham')
    expect(screen.getByTestId(`customer-actions-${id}`).closest('td')).toHaveClass('crm-customer-actions-cell')
    const css = readFileSync('src/modules/customers/CustomersPage.css', 'utf8')
    expect(css).toMatch(/max-width:\s*600px[\s\S]*\.crm-customer-actions-cell[\s\S]*position:\s*sticky/)
    expect(screen.getByText('Liên hệ cuối')).toBeInTheDocument()
    expect(screen.getByTestId(`customer-last-contact-${id}`).textContent).not.toBe('—')
  })

  it('dòng thời gian không hiện mã sự kiện kỹ thuật', async () => {
    render(<MemoryRouter><CustomerProfile customerId={id} /></MemoryRouter>)
    expect(await screen.findByText('Khách hỏi học phí')).toBeInTheDocument()
    expect(screen.getByTestId('timeline-pane').textContent).not.toContain('customer-message')
    expect(screen.getByTestId('timeline-pane').textContent).not.toContain('page-message')
  })
})
