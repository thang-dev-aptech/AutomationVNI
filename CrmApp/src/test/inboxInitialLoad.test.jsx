import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { useAuthStore } from '../auth/authStore'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'

const LOADING = 'Đang tải hộp thư hợp nhất...'
const EMPTY = /Không có tin nhắn hoặc bình luận nào phù hợp/

describe('Hộp thư lúc chưa có dữ liệu từ server', () => {
  let detailCalls

  beforeEach(() => {
    useAuthStore.getState().setAuth('token', { id: 'agent', displayName: 'Lan', roles: ['Reviewer'] })
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'mockStatus').mockResolvedValue(false)
    detailCalls = [
      vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(null),
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(null),
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null),
      vi.spyOn(inboxApi, 'markRead').mockResolvedValue({}),
      vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([]),
      vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null),
    ]
  })

  afterEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().clearAuth()
  })

  const renderInbox = () => render(<MemoryRouter><InboxFeature /></MemoryRouter>)
  const expectNoSampleConversation = () => {
    expect(screen.queryByText(/Nguyễn Văn An/)).not.toBeInTheDocument()
    expect(screen.queryAllByTestId(/^conv-item-/)).toHaveLength(0)
    for (const call of detailCalls) expect(call).not.toHaveBeenCalled()
  }

  it('chỉ hiện trạng thái đang tải, không có hội thoại mẫu và không gọi API theo id giả', async () => {
    let resolveList
    vi.spyOn(inboxApi, 'filter').mockReturnValue(new Promise((resolve) => { resolveList = resolve }))
    const { container } = renderInbox()

    expect(container).toHaveTextContent(LOADING)
    expect(screen.queryByText(EMPTY)).not.toBeInTheDocument()
    expectNoSampleConversation()

    await act(async () => { resolveList({ items: [], total: 0 }) })
    expect(screen.getByText(EMPTY)).toBeInTheDocument()
    expectNoSampleConversation()
  })

  it('tải danh sách lỗi thì báo lỗi, không để lại hội thoại mẫu', async () => {
    vi.spyOn(inboxApi, 'filter').mockRejectedValue(new Error('Mất kết nối máy chủ'))
    renderInbox()

    expect(await screen.findByText('Mất kết nối máy chủ')).toBeInTheDocument()
    expectNoSampleConversation()
  })

  it('lần vẽ đầu tiên, trước mọi effect, đã ở trạng thái đang tải', async () => {
    const { renderToString } = await import('react-dom/server')
    const html = renderToString(<MemoryRouter><InboxFeature /></MemoryRouter>)
    expect(html).toContain(LOADING)
    expect(html).not.toContain('Nguyễn Văn An')
  })
})
