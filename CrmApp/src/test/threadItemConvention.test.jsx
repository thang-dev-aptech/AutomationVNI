import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { readFileSync } from 'node:fs'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

// Quy ước chung cho mọi nền tảng trong inbox (Messenger, bình luận, sau này Zalo…):
// mỗi phần tử trong luồng hội thoại có class crm-thread-item và data-direction in|out|context,
// animation trong styles/motion.css chỉ dựa vào hai thứ này.
const directions = () =>
  [...document.querySelectorAll('[data-testid="chat-messages"] .crm-thread-item')].map((el) => el.dataset.direction)

describe('Quy ước crm-thread-item cho luồng hội thoại', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('t', { id: 'u1', userName: 'admin', roles: ['Admin'] })
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  })

  const renderDetail = (item, detail) =>
    render(<MemoryRouter><InboxDetail item={item} detail={detail} canCare isReadOnly={false} /></MemoryRouter>)

  it('Messenger: tin khách là in, tin trang là out', () => {
    renderDetail({ id: 'm1', kind: 1, displayName: 'An', status: 1 }, {
      conversation: {
        id: 'm1', canReply: true, isReplyWindowOpen: true,
        messages: [
          { id: 'a', text: 'hỏi', isFromPage: false, sentAt: '2026-12-01T01:00:00Z' },
          { id: 'b', text: 'đáp', isFromPage: true, sentAt: '2026-12-01T01:01:00Z' },
        ],
      },
    })
    expect(screen.getByTestId('chat-messages')).toBeInTheDocument()
    expect(directions()).toEqual(['in', 'out'])
  })

  it('Bình luận Facebook: bài viết là context, bình luận khách in, trả lời của trang out', () => {
    renderDetail({ id: 'c1', kind: 2, displayName: 'Bình', status: 1 }, {
      thread: {
        postMessage: 'Khai giảng lớp mới', message: 'Còn chỗ không ạ', authorName: 'Bình',
        capabilities: { canReply: true },
        replies: [
          { id: 'r1', message: 'Còn ạ', isFromPage: true, commentedAt: '2026-12-01T01:00:00Z' },
          { id: 'r2', message: 'Cảm ơn', isFromPage: false, commentedAt: '2026-12-01T01:02:00Z' },
        ],
      },
    })
    expect(directions()).toEqual(['context', 'in', 'out', 'in'])
  })

  it('motion.css tạo hiệu ứng theo crm-thread-item và data-direction, không theo class riêng nền tảng', () => {
    const css = readFileSync('src/styles/motion.css', 'utf8')
    expect(css).toMatch(/\.crm-chat-messages \.crm-thread-item\[data-direction='in'\]/)
    expect(css).toMatch(/\.crm-chat-messages \.crm-thread-item\[data-direction='out'\]/)
    expect(css).not.toMatch(/crm-comment-replies|\.crm-msg-incoming|\.crm-msg-outgoing/)
  })
})
