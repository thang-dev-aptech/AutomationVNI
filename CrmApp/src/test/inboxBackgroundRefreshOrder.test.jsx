import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, act } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'

const base = {
  kind: 1,
  socialChannelId: 'aaaa1111-bb22-cc33-dd44-ee5555555555',
  channelName: 'Trang A',
  snippet: 'xin chào',
  lastCustomerActivityAt: '2026-10-07T06:00:00Z',
  status: 1,
  assignedUserId: null,
  assignedTo: null,
  canReply: true,
  tags: [],
}
const lead = { ...base, id: '99999999-0000-0000-0000-000000000000', displayName: 'Khách đã đọc', unreadCount: 0 }
const target = { ...base, id: '11111111-2222-3333-4444-555555555555', displayName: 'Khách có tin', unreadCount: 1 }
const withUnread = (n) => ({ items: [lead, { ...target, unreadCount: n }], total: 2 })
const deferred = () => {
  let resolve
  let reject
  const promise = new Promise((res, rej) => { resolve = res; reject = rej })
  return { promise, resolve, reject }
}
const badge = () =>
  screen.getByTestId(`conv-item-${target.id}`).querySelector('span[style*="var(--crm-danger)"]')?.textContent

describe('làm mới nền danh sách hộp thư: phản hồi về ngược thứ tự', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    vi.useFakeTimers()
    vi.setSystemTime(new Date('2026-10-07T06:00:00Z'))
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValue({
      kind: 1,
      conversation: { id: lead.id, participantName: 'Khách đã đọc', canReply: true, inboxStatus: 1, messages: [] },
      tags: [],
      replyEndpoint: `/api/PageMessage/${lead.id}/send`,
    })
    useAuthStore.getState().setAuth('mock-token', { id: 'u-admin', userName: 'Admin', roles: ['Admin'] })
  })
  afterEach(() => vi.useRealTimers())

  const start = async (later) => {
    let calls = 0
    const pending = []
    vi.spyOn(inboxApi, 'filter').mockImplementation(() => {
      calls += 1
      if (calls === 1) return Promise.resolve(withUnread(1))
      const d = deferred()
      pending.push(d)
      return d.promise
    })
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await act(async () => { await Promise.resolve() })
    expect(badge()).toBe('1')
    await act(async () => { vi.advanceTimersByTime(20000) })
    await act(async () => { vi.advanceTimersByTime(20000) })
    expect(pending).toHaveLength(2)
    await later(pending)
  }

  it('lượt nền cũ về sau lượt nền mới hơn không ghi đè số mới', async () => {
    await start(async ([older, newer]) => {
      await act(async () => { newer.resolve(withUnread(5)) })
      expect(badge()).toBe('5')
      await act(async () => { older.resolve(withUnread(2)) })
      expect(badge()).toBe('5')
    })
  })

  it('lượt nền mới lỗi thì giữ kết quả đã có, lượt cũ về sau vẫn được nhận', async () => {
    await start(async ([older, newer]) => {
      await act(async () => { newer.reject(new Error('mạng lỗi')) })
      expect(badge()).toBe('1')
      await act(async () => { older.resolve(withUnread(2)) })
      expect(badge()).toBe('2')
    })
  })
})
