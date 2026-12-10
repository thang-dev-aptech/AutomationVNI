import React from 'react'
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { readFileSync } from 'node:fs'
import Avatar from '../shared/components/Avatar'
import InboxList from '../features/inbox/components/InboxList'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

beforeEach(() => {
  useAuthStore.getState().setAuth('t', { id: 'u', roles: ['Admin'] })
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
})
afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks(); vi.unstubAllGlobals() })

const detail = (messages, extra = {}) => ({ conversation: {
  id: 'one', canReply: true, participantName: 'Ánh', participantAvatarUrl: 'https://cdn.test/person.png',
  channelName: 'VNI Academy', messages, ...extra,
} })
const show = (data, item = { id: 'one', kind: 1, displayName: 'Ánh' }) => render(
  <MemoryRouter><InboxDetail item={item} detail={data} canCare isReadOnly={false} /></MemoryRouter>,
)

describe('Avatar trong hộp thư', () => {
  it('chỉ tải HTTP(S), ẩn ảnh trang trí, dự phòng khi lỗi và thử lại khi URL đổi', () => {
    const { container, rerender } = render(<Avatar url="https://cdn.test/a" name="  ánh" size={28} className="avatar-test" />)
    const image = container.querySelector('img')
    expect(image).toHaveAttribute('alt', '')
    expect(image).toHaveAttribute('loading', 'lazy')
    expect(image).toHaveAttribute('decoding', 'async')
    expect(image).toHaveAttribute('referrerpolicy', 'no-referrer')
    expect(image).toHaveStyle({ width: '28px', height: '28px' })
    fireEvent.error(image)
    expect(screen.getByText('Á')).toHaveAttribute('aria-hidden', 'true')
    rerender(<Avatar url="https://cdn.test/b" name="ánh" size={28} className="avatar-test" />)
    expect(container.querySelector('img')).toHaveAttribute('src', 'https://cdn.test/b')
    rerender(<Avatar url="javascript:alert(1)" name="đào" size={28} className="avatar-test" />)
    expect(container.querySelector('img')).toBeNull()
    expect(screen.getByText('Đ')).toBeInTheDocument()
    rerender(<Avatar url="/relative" name="" size={28} className="avatar-test" />)
    expect(screen.getByText('?')).toBeInTheDocument()
  })

  it('danh sách dùng avatar người tham gia và giữ badge bên ngoài ảnh', () => {
    render(<InboxList items={[{ id: 'm1', kind: 1, displayName: 'Lan', avatarUrl: 'https://cdn.test/lan', status: 1 }]} />)
    const row = screen.getByTestId('conv-item-m1')
    const image = row.querySelector('img.crm-conv-avatar-image')
    expect(image).toHaveAttribute('src', 'https://cdn.test/lan')
    expect(screen.getByTestId('conv-source-m1').parentElement).toBe(image.parentElement)
  })

  it('Direct chỉ hiện ảnh ở tin cuối chuỗi khách và giữ khoảng trống cho tin trước', () => {
    show(detail([
      { id: 'a', text: 'A', senderExternalId: '1' }, { id: 'b', text: 'B', senderExternalId: '1' },
      { id: 'c', text: 'C', isFromPage: true }, { id: 'd', text: 'D', senderExternalId: '1' },
    ]))
    const rows = [...screen.getByTestId('chat-messages').children]
    expect(rows.map(row => row.dataset.direction)).toEqual(['in', 'in', 'out', 'in'])
    expect(rows.every(row => row.classList.contains('crm-thread-item'))).toBe(true)
    expect(rows[0].querySelector('.crm-message-avatar-slot img')).toBeNull()
    expect(rows[0].querySelector('.crm-message-avatar-slot')).toBeInTheDocument()
    expect(rows[1].querySelector('img')).toHaveAttribute('src', 'https://cdn.test/person.png')
    expect(rows[2].querySelector('.crm-message-avatar-slot')).toBeNull()
    expect(rows[3].querySelector('img')).toHaveAttribute('src', 'https://cdn.test/person.png')
  })

  it('nhóm gom theo mã hoặc tên, hiện tên đầu chuỗi và ảnh cuối chuỗi', () => {
    show(detail([
      { id: 'a', text: 'A', senderExternalId: '1', senderName: 'Lan', senderAvatarUrl: 'https://cdn.test/lan' },
      { id: 'b', text: 'B', senderExternalId: '1', senderName: 'Lan', senderAvatarUrl: 'https://cdn.test/lan' },
      { id: 'c', text: 'C', senderName: 'Bình', senderAvatarUrl: 'https://cdn.test/binh' },
      { id: 'd', text: 'D', senderName: 'Bình', senderAvatarUrl: 'https://cdn.test/binh' },
    ], { conversationKind: 1, replyPolicy: { state: 'CheckOnSend' } }), { id: 'one', kind: 1, platform: 6 })
    const a = screen.getByTestId('msg-bubble-a'); const b = screen.getByTestId('msg-bubble-b')
    expect(within(a).getByText('Lan')).toBeInTheDocument()
    expect(within(b).queryByText('Lan')).toBeNull()
    expect(a.parentElement.querySelector('img')).toBeNull()
    expect(b.parentElement.querySelector('img')).toHaveAttribute('src', 'https://cdn.test/lan')
    expect(within(screen.getByTestId('msg-bubble-c')).getByText('Bình')).toBeInTheDocument()
    expect(within(screen.getByTestId('msg-bubble-d')).queryByText('Bình')).toBeNull()
    expect(screen.getByTestId('msg-bubble-d').parentElement.querySelector('img')).toHaveAttribute('src', 'https://cdn.test/binh')
  })
})

describe('Tin gốc', () => {
  it.each([false, true])('nhảy tới tin gốc, tôn trọng giảm chuyển động: %s', (reduced) => {
    vi.useFakeTimers()
    vi.stubGlobal('matchMedia', vi.fn(query => ({ matches: query.includes('prefers-reduced-motion') && reduced, addEventListener() {}, removeEventListener() {} })))
    const scroll = vi.fn(); Element.prototype.scrollIntoView = scroll
    show(detail([
      { id: 'original', text: 'Tin gốc dài' },
      { id: 'reply', text: 'Trả lời', isFromPage: true, quoted: { available: true, messageId: 'original', senderName: 'Lan', text: 'Tin gốc dài' } },
      { id: 'missing', text: 'Khác', quoted: { available: false } },
      { id: 'page-quote', text: 'Khách', quoted: { available: true, messageId: 'reply', isFromPage: true, text: 'Tin của trang' } },
    ]))
    const quote = within(screen.getByTestId('msg-bubble-reply')).getByRole('button', { name: /Lan.*Tin gốc dài/ })
    fireEvent.click(quote)
    expect(scroll).toHaveBeenCalledWith({ behavior: reduced ? 'auto' : 'smooth', block: 'center' })
    expect(screen.getByTestId('msg-bubble-original')).toHaveClass('crm-message-highlight')
    act(() => vi.advanceTimersByTime(1200))
    expect(screen.getByTestId('msg-bubble-original')).not.toHaveClass('crm-message-highlight')
    expect(within(screen.getByTestId('msg-bubble-missing')).getByText('Trả lời một tin trước đó').tagName).toBe('DIV')
    expect(within(screen.getByTestId('msg-bubble-page-quote')).getByRole('button', { name: /VNI Academy.*Tin của trang/ })).toBeInTheDocument()
  })

  it('dùng màu nền và chữ có sẵn, giới hạn hai dòng và không tràn màn nhỏ', () => {
    const css = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    expect(css).toMatch(/\.crm-message-quote\s*\{[^}]*background:\s*var\(--crm-surface\)[^}]*color:\s*var\(--crm-text\)/s)
    expect(css).toMatch(/-webkit-line-clamp:\s*2/)
    expect(css).toMatch(/overflow-wrap:\s*anywhere/)
    expect(css).toMatch(/@media\s*\(max-width:\s*900px\)/)
    expect(css).not.toMatch(/@keyframes\s+crm-message-highlight/)
  })
})
