import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'

const item = {
  id: 'msg-1',
  kind: 1,
  socialChannelId: 'ch-1',
  channelName: 'VNI',
  displayName: 'Nguyễn Văn An',
  snippet: 'Hỏi học phí',
  lastCustomerActivityAt: '2026-10-07T06:00:00Z',
  status: 1,
  assignedUserId: null,
  unreadCount: 1,
  canReply: true,
  tags: [],
}

const detail = {
  kind: 1,
  conversation: {
    id: item.id,
    canReply: true,
    isReplyWindowOpen: true,
    inboxStatus: 1,
    messages: [{ id: 'm1', text: 'Hỏi học phí', isFromPage: false, sentAt: '2026-10-07T06:00:00Z' }],
  },
  tags: [],
}

function setViewport(width) {
  window.innerWidth = width
  window.matchMedia = (query) => ({
    matches: /max-width:\s*900px/.test(query) ? width <= 900 : false,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  })
}

describe('CRM-UX-01 mobile-reply-test — trả lời được trên mobile', () => {
  beforeEach(() => {
    localStorage.clear()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-reviewer',
      email: 'reviewer@vni.local',
      userName: 'Reviewer',
      roles: ['Reviewer'],
    })
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([
      { id: 'u-reviewer', displayName: 'Reviewer', userName: 'reviewer' },
    ])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [item], total: 1 })
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(detail)
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
  })

  afterEach(() => {
    vi.restoreAllMocks()
    localStorage.clear()
    setViewport(1440)
  })

  async function openConversation() {
    render(
      <MemoryRouter>
        <InboxFeature />
      </MemoryRouter>,
    )
    const row = await screen.findByTestId(`conv-item-${item.id}`)
    fireEvent.click(row)
    await screen.findByTestId('reply-form')
  }

  it('innerWidth 390 bỏ qua localStorage và không render cột hồ sơ', async () => {
    localStorage.setItem('crm_customer_panel_open', 'true')
    setViewport(390)
    await openConversation()
    expect(screen.queryByTestId('customer-panel')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Mở hồ sơ' })).toBeInTheDocument()
  })

  it('innerWidth 390 gom thao tác vào menu và vùng soạn tin có Gửi, AI gợi ý, Hẹn giờ gửi', async () => {
    setViewport(390)
    await openConversation()

    expect(screen.queryByText('Trạng thái')).not.toBeInTheDocument()
    expect(screen.queryByText('Phụ trách')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Ghi chú' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Tag' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Tạo cơ hội' })).not.toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'Thao tác hội thoại' }))
    const menu = screen.getByRole('menu')
    expect(menu).toHaveTextContent('Trạng thái')
    expect(menu).toHaveTextContent('Phụ trách')
    expect(menu).toHaveTextContent('Ghi chú')
    expect(menu).toHaveTextContent('Tag')
    expect(menu).toHaveTextContent('Tạo cơ hội')

    const form = screen.getByTestId('reply-form')
    expect(form.querySelector('button[type="submit"]')).toHaveTextContent('Gửi')
    expect(screen.getByRole('button', { name: 'AI gợi ý' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Hẹn giờ gửi' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Quay lại danh sách' })).toBeInTheDocument()
  })

  it('innerWidth 1440 giữ ba cột và tôn trọng localStorage', async () => {
    localStorage.setItem('crm_customer_panel_open', 'true')
    setViewport(1440)
    await openConversation()
    expect(screen.getByTestId('conversation-list')).toBeInTheDocument()
    expect(screen.getByTestId('inbox-detail-pane')).toBeInTheDocument()
    expect(screen.getByTestId('customer-panel')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Trả lời' })).toBeInTheDocument()
  })
})
