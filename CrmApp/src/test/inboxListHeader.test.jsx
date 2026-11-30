import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import InboxList from '../features/inbox/components/InboxList'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'
import { readFileSync } from 'node:fs'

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
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([
      { key: 'messenger', unread: 1 },
      { key: 'facebook', unread: 0 },
    ])
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [message], total: 1 })
  })

  it('tab nguồn là Tất cả, Tin nhắn, Bình luận kèm số và không còn chữ Tất cả kênh (Page)', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    expect(await screen.findByTestId('conv-item-m1')).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Tất cả, 1 chưa đọc' })).toBeInTheDocument()
    expect(screen.queryByTestId('filter-kind-message')).not.toBeInTheDocument()
    expect(screen.queryByTestId('filter-kind-comment')).not.toBeInTheDocument()
    expect(document.body.textContent).not.toContain('Tất cả kênh (Page)')
    expect(screen.queryByRole('combobox', { name: 'Trang' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByTestId('btn-open-filters'))
    expect(screen.getByRole('combobox', { name: 'Trang' })).toBeInTheDocument()
  })

  it('số tab lấy unread của sources, không đếm item đã tải', async () => {
    inboxApi.getSources.mockResolvedValue([
      { key: 'messenger', label: 'Messenger', unread: 3 },
      { key: 'facebook', label: 'Facebook', unread: 26 },
    ])
    inboxApi.filter.mockResolvedValue({ items: [message], total: 1 })
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    expect(await screen.findByTestId('conv-item-m1')).toBeInTheDocument()
    await waitFor(() => {
      expect(screen.getByRole('tab', { name: 'Messenger, 3 chưa đọc' })).toBeInTheDocument()
      expect(screen.getByRole('tab', { name: 'Facebook, 26 chưa đọc' })).toBeInTheDocument()
      expect(screen.getByRole('tab', { name: 'Tất cả, 29 chưa đọc' })).toBeInTheDocument()
    })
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

  it('hàng tìm kiếm và bộ lọc nhanh nằm cùng một dòng, dòng hội thoại dùng class gọn', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    const item = await screen.findByTestId('conv-item-m1')
    const line = document.querySelector('.crm-inbox-search-line')
    expect(line).not.toBeNull()
    expect(line.contains(screen.getByTestId('inbox-search-input'))).toBe(true)
    expect(line.contains(screen.getByTestId('filter-unread-only'))).toBe(true)
    expect(line.contains(screen.getByTestId('filter-mine'))).toBe(true)
    expect(line.contains(screen.getByTestId('btn-open-filters'))).toBe(true)
    expect(item.className).toContain('crm-conv-item--compact')
    const css = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    expect(css).toMatch(/\.crm-inbox-search-line/)
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-inbox-search[\s\S]*padding:\s*4px 8px/)
    expect(css).toMatch(/\.crm-conv-item--compact[\s\S]*padding:\s*6px/)
  })

  it('cột danh sách rộng 340px khi có rail, giờ và tag nằm một hàng', () => {
    const feature = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    const page = readFileSync('src/modules/inbox/InboxPage.css', 'utf8')
    expect(feature).toMatch(/\.crm-inbox-grid\s*\{[^}]*grid-template-columns:\s*412px/)
    expect(page).toMatch(/\.crm-inbox-grid\s*\{[^}]*grid-template-columns:\s*412px/)
    expect(feature).toMatch(/\.crm-inbox-list-pane\s*\{[^}]*min-width:\s*412px/)
    expect(page).toMatch(/\.crm-conv-time\s*\{[^}]*white-space:\s*nowrap/)
    render(<InboxList items={[message]} total={1} />)
    expect(document.querySelector('.crm-conv-time')).not.toBeNull()
    const meta = document.querySelector('.crm-conv-meta')
    expect(meta).not.toBeNull()
    expect(meta.querySelectorAll('.crm-conv-tag')).toHaveLength(2)
    expect(screen.getByTestId('conv-tag-more-m1')).toHaveTextContent('+1')
  })

  it('hội thoại chưa đọc có tên đậm, chấm và số', () => {
    render(<InboxList items={[message]} total={1} />)
    const name = screen.getByTestId('conv-name-m1')
    expect(name.style.fontWeight).toBe('700')
    const unread = screen.getByTestId('conv-unread-m1')
    expect(unread).toHaveTextContent('2')
    // Badge số chưa đọc kiểu cũ: viên nền đỏ, chữ trắng (người dùng yêu cầu giữ như trước).
    expect(unread.style.backgroundColor).toBe('var(--crm-danger)')
    expect(unread.style.color).toBe('rgb(255, 255, 255)')
    expect(screen.getByTestId('conv-tag-more-m1')).toHaveTextContent('+1')
  })
})
