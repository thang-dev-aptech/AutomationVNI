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

function renderInbox() {
  useAuthStore.getState().setAuth('mock-token', { id: 'viewer', roles: ['Viewer'] })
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

afterEach(() => vi.restoreAllMocks())

describe('InboxChannelBubbles', () => {
  it('giữ thứ tự API, hiện logo và avatar hoặc chữ cái, giới hạn badge ở 99+', () => {
    render(<InboxChannelBubbles channels={[instagram, facebook]} onSelectChannel={vi.fn()} />)

    const row = screen.getByRole('group', { name: 'Lọc hộp thư theo kênh' })
    const [first, second] = within(row).getAllByRole('button')
    expect(first).toHaveAccessibleName('Ươm mầm, Instagram, 0 chưa đọc')
    expect(second).toHaveAccessibleName('Đào tạo, Facebook, 150 chưa đọc')
    expect(first.querySelector('.crm-channel-bubbles__badge')).toBeNull()
    expect(within(second).getByText('99+')).toBeInTheDocument()
    expect(within(second).getByText('Đ')).toBeInTheDocument()
    expect(within(second).getByTestId('platform-logo-facebook')).toBeInTheDocument()
    expect(within(first).getByTestId('platform-logo-instagram')).toBeInTheDocument()
    const avatar = first.querySelector('img.crm-channel-bubbles__avatar')
    expect(avatar).toHaveAttribute('src', instagram.avatarUrl)
    fireEvent.error(avatar)
    expect(within(first).getByText('Ư')).toBeInTheDocument()
  })

  it('cuộn một hàng ngang có scroll snap và nút cuộn desktop', () => {
    render(<InboxChannelBubbles channels={[facebook, instagram]} onSelectChannel={vi.fn()} />)
    const row = screen.getByRole('group', { name: 'Lọc hộp thư theo kênh' })
    const css = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    const rowStyles = css.match(/\.crm-channel-bubbles__row\s*\{([^}]+)\}/)[1]
    expect(rowStyles).toMatch(/flex-wrap:\s*nowrap/)
    expect(rowStyles).toMatch(/overflow-x:\s*auto/)
    expect(rowStyles).toMatch(/scroll-snap-type:\s*x proximity/)

    Object.defineProperties(row, {
      clientWidth: { value: 100 },
      scrollWidth: { value: 170 },
      scrollBy: { value: vi.fn() },
    })
    fireEvent.scroll(row)
    expect(screen.getByRole('button', { name: 'Cuộn kênh sang trái' })).toHaveAttribute('aria-disabled', 'true')
    fireEvent.click(screen.getByRole('button', { name: 'Cuộn kênh sang phải' }))
    expect(row.scrollBy).toHaveBeenCalledWith({ left: 100 })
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
})
