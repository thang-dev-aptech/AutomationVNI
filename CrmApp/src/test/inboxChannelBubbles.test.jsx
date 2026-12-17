import React from 'react'
import { readFileSync } from 'node:fs'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { useAuthStore } from '../auth/authStore'
import InboxFeature from '../features/inbox/InboxFeature'
import InboxChannelBubbles from '../features/inbox/components/InboxChannelBubbles'
import { inboxApi } from '../features/inbox/api/inboxApi'

const facebook = {
  socialChannelId: 'page-fb', name: 'Đào tạo', platform: 1, unreadConversations: 150,
}
const instagram = {
  socialChannelId: 'page-ig', name: 'Ươm mầm', platform: 3, unreadConversations: 0,
  avatarUrl: 'https://example.test/instagram.png',
}
const sources = [
  { key: 'messenger', label: 'Messenger', platform: 1, unread: 1 },
  { key: 'instagram', label: 'Instagram', platform: 3, unread: 0 },
]

function renderInbox(roles = ['Viewer']) {
  useAuthStore.getState().setAuth('mock-token', { id: 'viewer', roles })
  vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
  vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
  vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
  vi.spyOn(inboxApi, 'getSources').mockResolvedValue(sources)
  vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null)
  vi.spyOn(inboxApi, 'mockStatus').mockResolvedValue(false)
  const filter = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })
  render(<MemoryRouter><InboxFeature /></MemoryRouter>)
  return filter
}

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('InboxChannelBubbles', () => {
  it('giữ thứ tự API, hiện logo và avatar hoặc chữ cái, giới hạn badge ở 99+', () => {
    render(<InboxChannelBubbles channels={[instagram, facebook]} onSelectChannel={vi.fn()} />)

    const row = screen.getByRole('group', { name: 'Lọc hộp thư theo kênh' })
    const [first, second] = within(row).getAllByRole('button')
    expect(first).toHaveAccessibleName('Ươm mầm, Instagram, không có hội thoại chưa đọc')
    expect(second).toHaveAccessibleName('Đào tạo, Facebook, 150 chưa đọc')
    expect(first.querySelector('.crm-channel-bubbles__badge')).toBeNull()
    expect(within(second).getByText('99+')).toBeInTheDocument()
    expect(within(second).getByText('Đ')).toBeInTheDocument()
    expect(within(second).getByTestId('platform-logo-facebook')).toBeInTheDocument()
    expect(within(first).getByTestId('platform-logo-instagram')).toBeInTheDocument()
    expect(first).not.toHaveAttribute('title')
    const avatar = first.querySelector('img.crm-channel-bubbles__avatar')
    expect(avatar).toHaveAttribute('src', instagram.avatarUrl)
    fireEvent.error(avatar)
    expect(within(first).getByText('Ư')).toBeInTheDocument()
  })

  it('màn rộng xếp dọc và tự cuộn dưới thanh nền tảng, màn hẹp là hàng ngang', () => {
    const css = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    const [desktop, narrow] = [...css.matchAll(/\.crm-channel-bubbles__row\s*\{([^}]+)\}/g)].map((match) => match[1])
    expect(desktop).toMatch(/flex-direction:\s*column/)
    expect(desktop).toMatch(/overflow-y:\s*auto/)
    expect(narrow).toMatch(/flex-direction:\s*row/)
    expect(narrow).toMatch(/overflow-x:\s*auto/)
    expect(narrow).toMatch(/scroll-snap-type:\s*x proximity/)
    render(<InboxChannelBubbles channels={[facebook, instagram]} onSelectChannel={vi.fn()} />)
    expect(screen.queryByRole('button', { name: /Cuộn kênh/ })).not.toBeInTheDocument()
  })

  it('kênh Zalo dùng biểu tượng Zalo chung vì chưa biết là OA hay tài khoản cá nhân', () => {
    render(<InboxChannelBubbles channels={[{ socialChannelId: 'oa', name: 'VNI', platform: 6, unreadConversations: 2 }]} onSelectChannel={vi.fn()} />)
    const button = screen.getByRole('button', { name: 'VNI, Zalo, 2 chưa đọc' })
    expect(within(button).getByTestId('platform-logo-zalo-any')).toHaveTextContent('Z')
  })

  it('đứng ngay sau thanh nguồn, bấm chọn kênh và bấm lại bỏ lọc', async () => {
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([instagram, facebook])
    const filter = renderInbox()

    const bubbles = await screen.findByTestId('inbox-channel-bubbles')
    expect(screen.getByTestId('inbox-platform-rail').nextElementSibling).toBe(bubbles)
    const button = within(bubbles).getByRole('button', { name: /Đào tạo/ })

    fireEvent.click(button)
    expect(button).toHaveAttribute('aria-pressed', 'true')
    await waitFor(() => expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({
      socialChannelId: facebook.socialChannelId, index: 1,
    })))

    fireEvent.click(button)
    expect(button).toHaveAttribute('aria-pressed', 'false')
    await waitFor(() => expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({
      socialChannelId: null, index: 1,
    })))
  })

  it('đổi nguồn tải lại, giữ kênh còn trong nguồn và gỡ khi kênh biến mất', async () => {
    const activity = vi.spyOn(inboxApi, 'getChannelActivity').mockImplementation(async (source) => {
      if (source === 'messenger') return [facebook]
      if (source === 'instagram') return [instagram]
      return [instagram, facebook]
    })
    const filter = renderInbox()

    const channel = await screen.findByRole('button', { name: /Đào tạo/ })
    await act(async () => fireEvent.click(channel))
    await act(async () => fireEvent.click(screen.getByRole('tab', { name: /Messenger/ })))
    const kept = await screen.findByRole('button', { name: /Đào tạo/ })
    expect(kept).toHaveAttribute('aria-pressed', 'true')
    expect(screen.queryByRole('button', { name: /Ươm mầm/ })).not.toBeInTheDocument()
    expect(activity).toHaveBeenCalledWith('messenger')

    fireEvent.click(screen.getByRole('tab', { name: /Instagram/ }))
    expect(await screen.findByRole('button', { name: /Ươm mầm/ })).toHaveAttribute('aria-pressed', 'false')
    expect(screen.queryByRole('button', { name: /Đào tạo/ })).not.toBeInTheDocument()
    expect(activity).toHaveBeenCalledWith('instagram')
    await waitFor(() => expect(filter).toHaveBeenLastCalledWith(expect.objectContaining({
      source: 'instagram', socialChannelId: null, index: 1,
    })))
  })

  it('làm mới cùng danh sách khi lấy lại focus và bỏ phản hồi muộn của nguồn cũ', async () => {
    let resolveMessenger
    const messengerPending = new Promise((resolve) => { resolveMessenger = resolve })
    const activity = vi.spyOn(inboxApi, 'getChannelActivity').mockImplementation(async (source) => {
      if (source === 'messenger') return messengerPending
      if (source === 'instagram') return [instagram]
      return [facebook]
    })
    const filter = renderInbox()

    await screen.findByRole('tab', { name: /Messenger/ })
    fireEvent.click(screen.getByRole('tab', { name: /Messenger/ }))
    await waitFor(() => expect(activity).toHaveBeenCalledWith('messenger'))
    fireEvent.click(screen.getByRole('tab', { name: /Instagram/ }))
    await screen.findByRole('button', { name: /Ươm mầm/ })
    await act(async () => resolveMessenger([facebook]))
    expect(screen.queryByRole('button', { name: /Đào tạo/ })).not.toBeInTheDocument()

    activity.mockClear()
    filter.mockClear()
    fireEvent.focus(window)
    await waitFor(() => {
      expect(activity).toHaveBeenCalledExactlyOnceWith('instagram')
      expect(filter).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ source: 'instagram', index: 1 }))
    })
  })

  it('chỉ lọc theo trang sau khi hover đủ lâu, tối đa ba hàng và dùng cache ngắn khi mở lại', async () => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true })))
    vi.useFakeTimers()
    const channel = { ...facebook, unreadConversations: 0, lastMessageAt: '2026-01-02T03:04:00Z' }
    const rows = [1, 2, 3, 4].map((n) => ({
      id: `message-${n}`, kind: 1, displayName: `Khách ${n}`, snippet: `<strong>nội dung ${n}</strong>`,
      lastCustomerActivityAt: new Date(Date.now() - n * 1000).toISOString(), unreadCount: n === 1 ? 1 : 0,
    }))
    const filter = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: rows, total: rows.length })
    const markRead = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    render(<InboxChannelBubbles channels={[channel]} source="messenger" onSelectChannel={vi.fn()} />)
    const trigger = screen.getByRole('button', { name: 'Đào tạo, Facebook, không có hội thoại chưa đọc' })

    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(159) })
    expect(filter).not.toHaveBeenCalled()
    await act(async () => { vi.advanceTimersByTime(1); await Promise.resolve() })
    expect(filter).toHaveBeenCalledExactlyOnceWith({ socialChannelId: 'page-fb', source: 'messenger', index: 1, size: 3 })
    const card = screen.getByRole('dialog', { name: 'Xem nhanh Đào tạo' })
    const threads = within(card).getAllByRole('button', { name: /Khách/ })
    expect(threads).toHaveLength(3)
    expect(threads[0]).toHaveAccessibleName('Khách 1, Tin nhắn, chưa đọc')
    expect(within(card).queryByText('<strong>nội dung 1</strong>')).toBeInTheDocument()
    expect(within(card).queryByRole('img')).not.toBeInTheDocument()
    expect(within(card).queryByText(/0 chưa đọc/)).not.toBeInTheDocument()
    expect(markRead).not.toHaveBeenCalled()

    fireEvent.pointerLeave(trigger, { pointerType: 'mouse' })
    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(0) })
    expect(card).toBeVisible()
    expect(filter).toHaveBeenCalledTimes(1)

    fireEvent.pointerLeave(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(180) })
    expect(screen.queryByRole('dialog', { name: 'Xem nhanh Đào tạo' })).not.toBeInTheDocument()
    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(160); await Promise.resolve() })
    expect(filter).toHaveBeenCalledTimes(1)
  })

  it('bỏ hover ngắn trước thời hạn và không mở bằng cảm ứng; chạm vẫn lọc trang', async () => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true })))
    vi.useFakeTimers()
    const select = vi.fn()
    const filter = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    render(<InboxChannelBubbles channels={[facebook]} onSelectChannel={select} />)
    const trigger = screen.getByRole('button', { name: /Đào tạo/ })
    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(100) })
    fireEvent.pointerLeave(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(200) })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(filter).not.toHaveBeenCalled()

    fireEvent.pointerEnter(trigger, { pointerType: 'touch' })
    await act(async () => { vi.advanceTimersByTime(300) })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    fireEvent.click(trigger)
    expect(select).toHaveBeenCalledWith('page-fb')
    expect(filter).not.toHaveBeenCalled()
  })

  it('bỏ kết quả trang A về muộn khi đã chuyển sang trang B và đổi nhãn truy cập', async () => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true })))
    vi.useFakeTimers()
    let resolveA
    const filter = vi.spyOn(inboxApi, 'filter').mockImplementation((request) => {
      if (request.socialChannelId === 'page-fb') return new Promise((resolve) => { resolveA = resolve })
      return Promise.resolve({ items: [{ id: 'b-message', kind: 1, displayName: 'Khách trang B', snippet: 'Tin B', unreadCount: 0 }], total: 1 })
    })
    render(<InboxChannelBubbles channels={[facebook, { ...instagram, socialChannelId: 'page-ig' }]} onSelectChannel={vi.fn()} />)
    const buttonA = screen.getByRole('button', { name: /Đào tạo/ })
    const buttonB = screen.getByRole('button', { name: /Ươm mầm/ })
    fireEvent.pointerEnter(buttonA, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(160) })
    expect(filter).toHaveBeenCalledWith(expect.objectContaining({ socialChannelId: 'page-fb', size: 3 }))
    fireEvent.pointerEnter(buttonB, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(0); await Promise.resolve() })
    expect(screen.getByRole('dialog', { name: 'Xem nhanh Ươm mầm' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Khách trang B, Tin nhắn, đã đọc' })).toBeInTheDocument()
    await act(async () => {
      resolveA({ items: [{ id: 'a-message', kind: 1, displayName: 'Khách trang A', snippet: 'Tin A' }] })
      await Promise.resolve()
    })
    expect(screen.queryByText('Khách trang A')).not.toBeInTheDocument()
    expect(screen.getByRole('dialog', { name: 'Xem nhanh Ươm mầm' })).toBeInTheDocument()
  })

  it('hiện lỗi có Thử lại, rồi hiện trạng thái rỗng nếu tải lại không có hội thoại', async () => {
    vi.spyOn(inboxApi, 'filter')
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce({ items: [], total: 0 })
    render(<InboxChannelBubbles channels={[facebook]} onSelectChannel={vi.fn()} />)
    const trigger = screen.getByRole('button', { name: /Đào tạo/ })
    trigger.focus()
    expect(await screen.findByRole('dialog', { name: 'Xem nhanh Đào tạo' })).toBeInTheDocument()
    const retry = await screen.findByRole('button', { name: 'Thử lại' })
    fireEvent.click(retry)
    expect(await screen.findByText('Chưa có hội thoại gần đây.')).toBeInTheDocument()
  })

  it('mở bằng bàn phím, Tab đi vào thẻ và Esc đóng thẻ trả focus về bong bóng', async () => {
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [{ id: 'focus-1', kind: 2, displayName: 'Khách focus', snippet: 'Bình luận', unreadCount: 0 }], total: 1 })
    render(<InboxChannelBubbles channels={[facebook]} onSelectChannel={vi.fn()} />)
    const trigger = screen.getByRole('button', { name: /Đào tạo/ })
    trigger.focus()
    const thread = await screen.findByRole('button', { name: 'Khách focus, Bình luận, đã đọc' })
    fireEvent.keyDown(trigger, { key: 'Tab' })
    expect(thread).toHaveFocus()
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(trigger).toHaveFocus()
  })

  it('mở đúng kind và id khi bấm hội thoại trong thẻ, không đánh dấu đã đọc khi chỉ mở', async () => {
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([facebook])
    const comment = { id: 'comment-preview', kind: 2, socialChannelId: facebook.socialChannelId,
      displayName: 'Khách bình luận', snippet: 'Câu hỏi', lastCustomerActivityAt: new Date().toISOString(), unreadCount: 1 }
    const filter = renderInbox(['Reviewer'])
    filter.mockImplementation((request) => request.socialChannelId
      ? Promise.resolve({ items: [comment], total: 1 })
      : Promise.resolve({ items: [], total: 0 }))
    const markRead = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    const getComment = vi.spyOn(inboxApi, 'getComment').mockResolvedValue({})
    await screen.findByRole('button', { name: /Đào tạo/ })
    fireEvent.focus(screen.getByRole('button', { name: /Đào tạo/ }))
    const thread = await screen.findByRole('button', { name: 'Khách bình luận, Bình luận, chưa đọc' })
    expect(markRead).not.toHaveBeenCalled()
    fireEvent.click(thread)
    await waitFor(() => expect(getComment).toHaveBeenCalledWith('comment-preview'))
    expect(markRead).toHaveBeenCalledWith(2, 'comment-preview')
  })

  it('giữ hàng và focus khi làm mới nền, kể cả khi tải lỗi', async () => {
    let resolveRefresh
    const filter = vi.spyOn(inboxApi, 'filter')
      .mockResolvedValueOnce({ items: [{ id: 'old-preview', kind: 1, displayName: 'Dữ liệu cũ', snippet: 'Cũ', unreadCount: 0 }], total: 1 })
      .mockImplementationOnce(() => new Promise((resolve) => { resolveRefresh = resolve }))
      .mockRejectedValueOnce(new Error('offline'))
    const { rerender } = render(<InboxChannelBubbles channels={[facebook]} refreshVersion={1} onSelectChannel={vi.fn()} />)
    screen.getByRole('button', { name: /Đào tạo/ }).focus()
    const old = await screen.findByRole('button', { name: 'Dữ liệu cũ, Tin nhắn, đã đọc' })
    old.focus()

    rerender(<InboxChannelBubbles channels={[facebook]} refreshVersion={2} onSelectChannel={vi.fn()} />)
    expect(screen.queryByLabelText('Đang tải hội thoại')).not.toBeInTheDocument()
    expect(old).toHaveFocus()
    await act(async () => {
      resolveRefresh({ items: [{ id: 'old-preview', kind: 1, displayName: 'Dữ liệu mới', snippet: 'Mới', unreadCount: 0 }], total: 1 })
      await Promise.resolve()
    })
    expect(await screen.findByRole('button', { name: 'Dữ liệu mới, Tin nhắn, đã đọc' })).toBeInTheDocument()
    expect(old).toHaveFocus()
    rerender(<InboxChannelBubbles channels={[facebook]} refreshVersion={3} onSelectChannel={vi.fn()} />)
    await waitFor(() => expect(filter).toHaveBeenCalledTimes(3))
    expect(screen.getByText('Dữ liệu mới')).toBeInTheDocument()
    expect(screen.queryByText('Chưa tải được hội thoại gần đây.')).not.toBeInTheDocument()
    expect(old).toHaveFocus()
  })

  it('đóng khi con trỏ rời thẻ qua khoảng trống trong hàng', async () => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true })))
    vi.useFakeTimers()
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [] })
    render(<InboxChannelBubbles channels={[facebook]} />)
    const trigger = screen.getByRole('button', { name: /Đào tạo/ })
    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(160) })
    const card = screen.getByRole('dialog')
    fireEvent.pointerEnter(card, { pointerType: 'mouse' })
    fireEvent.pointerLeave(card, { pointerType: 'mouse' })
    fireEvent.pointerEnter(screen.getByRole('group'), { pointerType: 'mouse' })
    await act(async () => { vi.advanceTimersByTime(180) })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('rời focus bằng Shift+Tab đóng thẻ, Esc ở ô khác không cướp focus', async () => {
    vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true })))
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [] })
    render(<><input aria-label="Tìm" /><InboxChannelBubbles channels={[facebook]} /></>)
    const input = screen.getByRole('textbox', { name: 'Tìm' })
    const trigger = screen.getByRole('button', { name: /Đào tạo/ })
    trigger.focus()
    await screen.findByRole('dialog')
    input.focus()
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    fireEvent.pointerEnter(trigger, { pointerType: 'mouse' })
    await screen.findByRole('dialog')
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(input).toHaveFocus()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('Tab cuối thẻ cuối chuyển đến phần tử tiếp theo trong trang và đóng', async () => {
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [] })
    render(<><InboxChannelBubbles channels={[facebook]} /><input aria-label="Kế tiếp" /></>)
    screen.getByRole('button', { name: /Đào tạo/ }).focus()
    const footer = await screen.findByRole('button', { name: 'Chỉ xem trang này' })
    fireEvent.scroll(screen.getByRole('group', { name: 'Lọc hộp thư theo kênh' }))
    expect(screen.getByRole('dialog')).toBeVisible()
    footer.focus()
    fireEvent.keyDown(footer, { key: 'Tab' })
    expect(screen.getByRole('textbox', { name: 'Kế tiếp' })).toHaveFocus()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('thử lại bằng bàn phím giữ focus trong thẻ khi đang tải', async () => {
    let resolveRetry
    vi.spyOn(inboxApi, 'filter').mockRejectedValueOnce(new Error('offline'))
      .mockImplementationOnce(() => new Promise((resolve) => { resolveRetry = resolve }))
    render(<InboxChannelBubbles channels={[facebook]} />)
    screen.getByRole('button', { name: /Đào tạo/ }).focus()
    const retry = await screen.findByRole('button', { name: 'Thử lại' })
    retry.focus()
    fireEvent.click(retry)
    expect(screen.getByRole('dialog')).toHaveFocus()
    await act(async () => { resolveRetry({ items: [] }) })
    expect(screen.getByRole('dialog')).toHaveFocus()
  })

  it('hiện ảnh trang và thời gian đầu thẻ có trước, hàng giữ dạng ngắn', async () => {
    const date = new Date(Date.now() - 120000).toISOString()
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [{ id: 'x', kind: 1, displayName: 'Khách', lastCustomerActivityAt: date }] })
    render(<InboxChannelBubbles channels={[{ ...instagram, lastMessageAt: date }]} />)
    screen.getByRole('button', { name: /Ươm mầm/ }).focus()
    const card = await screen.findByRole('dialog')
    await screen.findByRole('button', { name: /Khách/ })
    expect(within(card).getByText(/2 phút trước/)).toBeInTheDocument()
    expect(within(card).getByText('2 phút')).toBeInTheDocument()
    const avatar = card.querySelector('img.crm-channel-preview__page-image')
    expect(avatar).toHaveAttribute('src', instagram.avatarUrl)
    fireEvent.error(avatar)
    expect(within(card).getByText('Ư')).toBeInTheDocument()
  })
})
