import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const item = { id: 'm1', kind: 1, displayName: 'An', status: 1, canReply: true }
const detail = { conversation: { id: 'm1', canReply: true, isReplyWindowOpen: true, messages: [] } }

describe('Messenger giả (demo) trong chi tiết hội thoại', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('t', { id: 'u1', userName: 'admin', roles: ['Admin'] })
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  })

  const renderDetail = (props) =>
    render(
      <MemoryRouter>
        <InboxDetail item={item} detail={detail} canCare isReadOnly={false} {...props} />
      </MemoryRouter>,
    )

  it('không hiện thanh tin nhắn mẫu khi server tắt chế độ giả', () => {
    renderDetail({ mockMessaging: false })
    expect(screen.queryByTestId('mock-messaging-banner')).not.toBeInTheDocument()
  })

  it('bật chế độ giả: hiện thanh báo, bấm Giả lập khách nhắn gọi onMockIncoming với hội thoại hiện tại', async () => {
    const onMockIncoming = vi.fn().mockResolvedValue(undefined)
    renderDetail({ mockMessaging: true, onMockIncoming })
    expect(screen.getByTestId('mock-messaging-banner')).toHaveTextContent('tin gửi không tới Facebook')
    fireEvent.click(screen.getByTestId('btn-mock-incoming'))
    await waitFor(() => expect(onMockIncoming).toHaveBeenCalledWith(item))
  })

  it('bình luận không có thanh tin nhắn mẫu', () => {
    renderDetail({ mockMessaging: true, item: { ...item, kind: 2 }, detail: { thread: { capabilities: { canReply: true } } } })
    expect(screen.queryByTestId('mock-messaging-banner')).not.toBeInTheDocument()
  })
})
