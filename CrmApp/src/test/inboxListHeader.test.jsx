import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import InboxList from '../features/inbox/components/InboxList'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'

describe('CRM-UX-01 inbox-list-header-test', () => {
  const message = {
    id: 'm1', kind: 1, displayName: 'An', snippet: 'Hỏi học phí', status: 1,
    unreadCount: 2, channelName: 'Page', tags: [
      { id: 't1', name: 'A', color: '#0EA5E9' },
      { id: 't2', name: 'B', color: '#10B981' },
      { id: 't3', name: 'C', color: '#607D8B' },
    ],
    lastCustomerActivityAt: '2026-10-07T06:00:00Z',
  }

  beforeEach(() => {
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin', email: 'admin@vni.local', userName: 'Admin', roles: ['Admin'],
    })
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([{ id: 'ch1', pageName: 'Page VNI' }])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([{ id: 'tag-1', name: 'Học phí' }])
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [message], total: 1 })
  })

  it('tab nguồn là Tất cả, Tin nhắn, Bình luận kèm số và không còn chữ Tất cả kênh (Page)', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    expect(await screen.findByTestId('conv-item-m1')).toBeInTheDocument()
    expect(screen.getByTestId('filter-kind-all')).toHaveTextContent('Tất cả')
    expect(screen.getByTestId('filter-kind-message')).toHaveTextContent('Tin nhắn')
    expect(screen.getByTestId('filter-kind-comment')).toHaveTextContent('Bình luận')
    expect(screen.getByTestId('source-kind-count-message')).toHaveTextContent('1')
    expect(document.body.textContent).not.toContain('Tất cả kênh (Page)')
    expect(screen.queryByRole('combobox', { name: 'Trang' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByTestId('btn-open-filters'))
    expect(screen.getByRole('combobox', { name: 'Trang' })).toBeInTheDocument()
  })

  it('hai bộ lọc hiện Bộ lọc (2) và gỡ một chip bỏ tham số đó khỏi inboxApi.filter', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByTestId('conv-item-m1')
    fireEvent.change(screen.getByTestId('select-filter-channel'), { target: { value: 'ch1' } })
    fireEvent.change(screen.getByTestId('select-filter-status'), { target: { value: '1' } })
    expect(await screen.findByTestId('btn-open-filters')).toHaveTextContent('Bộ lọc (2)')
    fireEvent.click(screen.getByRole('button', { name: 'Gỡ Page VNI' }))
    await waitFor(() => {
      const last = inboxApi.filter.mock.calls.at(-1)[0]
      expect(last.socialChannelId).toBeFalsy()
      expect(last.status).toBe(1)
    })
  })

  it('hội thoại chưa đọc có tên đậm, chấm và số', () => {
    render(<InboxList items={[message]} total={1} />)
    const name = screen.getByTestId('conv-name-m1')
    expect(name.style.fontWeight).toBe('700')
    const unread = screen.getByTestId('conv-unread-m1')
    expect(unread).toHaveTextContent('2')
    expect(unread.querySelector('span').style.background).toBe('rgb(194, 65, 12)')
    expect(screen.getByTestId('conv-tag-more-m1')).toHaveTextContent('+1')
  })
})
