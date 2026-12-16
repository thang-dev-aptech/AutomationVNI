import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import InboxFilterBar from '../features/inbox/components/InboxFilterBar'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'
import { channelsOfKind, scopeZaloKind, zaloKindOf } from '../features/inbox/components/zaloKindFilter'

const OA = { socialChannelId: 'oa-1', name: 'VNI Zalo OA', avatarUrl: null, platform: 3, unreadConversations: 0, lastMessageAt: '2026-12-16T01:00:00Z', isZaloPersonal: false }
const PERSONAL = { socialChannelId: 'zp-1', name: 'Lan Zalo', avatarUrl: null, platform: 3, unreadConversations: 1, lastMessageAt: '2026-12-16T02:00:00Z', isZaloPersonal: true }

describe('Bộ lọc Zalo cá nhân: hàm thuần', () => {
  it('chỉ có nghĩa ở nguồn Zalo', () => {
    expect(zaloKindOf({ source: 'zalo', zaloKind: 'personal' })).toBe('personal')
    expect(zaloKindOf({ source: 'messenger', zaloKind: 'personal' })).toBeNull()
    expect(zaloKindOf({ source: 'zalo' })).toBeNull()
  })

  it('bong bóng chỉ giữ kênh đúng loại', () => {
    expect(channelsOfKind([OA, PERSONAL], 'personal')).toEqual([PERSONAL])
    expect(channelsOfKind([OA, PERSONAL], 'oa')).toEqual([OA])
    expect(channelsOfKind([OA, PERSONAL], null)).toEqual([OA, PERSONAL])
  })

  it('rời nguồn Zalo thì bỏ loại; bật Zalo cá nhân khi đang chọn kênh OA thì bỏ kênh', () => {
    const activity = { source: 'zalo', rows: [OA, PERSONAL] }
    expect(scopeZaloKind({ source: 'messenger', zaloKind: 'personal' }, activity).zaloKind).toBeNull()
    expect(scopeZaloKind({ source: 'zalo', zaloKind: 'personal', socialChannelId: 'oa-1' }, activity).socialChannelId).toBeNull()
    expect(scopeZaloKind({ source: 'zalo', zaloKind: 'personal', socialChannelId: 'zp-1' }, activity).socialChannelId).toBe('zp-1')
  })
})

describe('Bộ lọc Zalo cá nhân: thanh lọc', () => {
  it('chỉ hiện nút ở nguồn Zalo và bật tắt loại personal', () => {
    const onChange = vi.fn()
    const { rerender } = render(<InboxFilterBar filters={{ source: 'messenger' }} onChangeFilters={onChange} />)
    expect(screen.queryByTestId('filter-zalo-personal')).not.toBeInTheDocument()

    rerender(<InboxFilterBar filters={{ source: 'zalo', zaloKind: null }} onChangeFilters={onChange} />)
    const chip = screen.getByTestId('filter-zalo-personal')
    expect(chip).toHaveAttribute('aria-pressed', 'false')
    fireEvent.click(chip)
    expect(onChange.mock.calls.at(-1)[0].zaloKind).toBe('personal')

    rerender(<InboxFilterBar filters={{ source: 'zalo', zaloKind: 'personal' }} onChangeFilters={onChange} />)
    expect(screen.getByTestId('filter-zalo-personal')).toHaveAttribute('aria-pressed', 'true')
    fireEvent.click(screen.getByTestId('filter-zalo-personal'))
    expect(onChange.mock.calls.at(-1)[0].zaloKind).toBeNull()
  })
})

describe('Bộ lọc Zalo cá nhân: Hộp thư', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('token', { id: 'agent', displayName: 'Lan', roles: ['Reviewer'] })
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([{ key: 'zalo', label: 'Zalo', unread: 1, platform: 3 }])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([PERSONAL, OA])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
  })

  afterEach(() => vi.restoreAllMocks())

  it('gửi zaloKind personal và chỉ còn bong bóng Zalo cá nhân', async () => {
    const filterSpy = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    render(
      <MemoryRouter initialEntries={['/inbox?source=zalo']}>
        <InboxFeature />
      </MemoryRouter>,
    )

    const bubbles = await screen.findByTestId('inbox-channel-bubbles')
    await waitFor(() => expect(within(bubbles).getAllByRole('button', { pressed: false }).length).toBe(2))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ source: 'zalo', zaloKind: null }))

    fireEvent.click(screen.getByTestId('filter-zalo-personal'))
    await waitFor(() => expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ source: 'zalo', zaloKind: 'personal' })))
    await waitFor(() => {
      const names = within(screen.getByTestId('inbox-channel-bubbles')).getAllByRole('button').map((b) => b.getAttribute('aria-label'))
      expect(names.some((n) => n?.startsWith('Lan Zalo'))).toBe(true)
      expect(names.some((n) => n?.startsWith('VNI Zalo OA'))).toBe(false)
    })
  })
})
