import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const A = { id: 'a', kind: 1, displayName: 'Khách A', status: 1, unreadCount: 1, tags: [] }
const B = { ...A, id: 'b', displayName: 'Khách B' }
const C = { ...A, id: 'c', kind: 2, displayName: 'Khách C' }
const message = (id, text) => ({ kind: 1, conversation: { id, canReply: true, isReplyWindowOpen: true, messages: [{ id: 'm', text, isFromPage: false, sentAt: '2026-10-07T06:00:00Z' }] }, tags: [] })
const comment = (text) => ({ kind: 2, thread: { id: 'c', authorName: 'Khách C', message: text, capabilities: { canReply: true }, replies: [] }, tags: [] })
const deferred = () => { let resolve; let reject; const promise = new Promise((a, b) => { resolve = a; reject = b }); return { promise, resolve, reject } }
const flush = async (fn) => act(async () => { fn?.(); for (let i = 0; i < 8; i++) await Promise.resolve() })
const tick = async () => flush(() => vi.advanceTimersByTime(20000))
const select = async (id) => flush(() => fireEvent.click(screen.getByTestId(`conv-item-${id}`)))
const CurrentUrl = () => { const location = useLocation(); return <output data-testid="current-url">{location.pathname + location.search}</output> }
const BackButton = () => { const navigate = useNavigate(); return <button type="button" onClick={() => navigate(-1)}>Back</button> }

describe('Tự làm mới chi tiết hộp thư', () => {
  let visibility
  let narrow
  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    visibility = 'visible'
    narrow = false
    vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility)
    vi.stubGlobal('matchMedia', vi.fn((query) => ({ matches: narrow && query.includes('900px'), media: query, addEventListener: vi.fn(), removeEventListener: vi.fn(), addListener: vi.fn(), removeListener: vi.fn() })))
    useAuthStore.getState().setAuth('token', { id: 'agent', roles: ['Admin'] })
    for (const method of ['listChannels', 'listUsers', 'listTags', 'getSources', 'getChannelActivity']) vi.spyOn(inboxApi, method).mockResolvedValue([])
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [A, B, C], total: 3 })
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null)
    vi.spyOn(inboxApi, 'mockStatus').mockResolvedValue(false)
    vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(message(id, `cũ ${id}`)))
    vi.spyOn(inboxApi, 'getComment').mockResolvedValue(comment('bình luận cũ'))
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  })
  afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); vi.useRealTimers(); useAuthStore.getState().clearAuth() })
  const mount = async () => { let result; await flush(() => { result = render(<MemoryRouter><InboxFeature /></MemoryRouter>) }); return result }

  it('tin mới xuất hiện im lặng, giữ nháp và ghi chú, không đánh dấu đọc thêm', async () => {
    await mount()
    expect(screen.getByText('cũ a')).toBeInTheDocument()
    fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp' } })
    fireEvent.click(screen.getByTestId('btn-add-note'))
    fireEvent.change(screen.getByTestId('input-note-text'), { target: { value: 'ghi chú' } })
    const pending = deferred()
    inboxApi.getMessage.mockReturnValueOnce(pending.promise)
    const reads = inboxApi.markRead.mock.calls.length
    await tick()
    expect(screen.getByText('cũ a')).toBeInTheDocument()
    expect(screen.queryByText(/Đang tải chi tiết/)).not.toBeInTheDocument()
    await flush(() => pending.resolve(message('a', 'tin mới')))
    expect(screen.getByText('tin mới')).toBeInTheDocument()
    expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
    expect(screen.getByTestId('input-note-text')).toHaveValue('ghi chú')
    expect(inboxApi.markRead).toHaveBeenCalledTimes(reads)
  })

  it('làm mới bình luận', async () => {
    await mount(); await select('c')
    inboxApi.getComment.mockResolvedValue(comment('bình luận mới'))
    await tick()
    expect(screen.getByText('bình luận mới')).toBeInTheDocument()
  })

  it('tab ẩn bỏ qua timer và focus, hiện lại thì tải', async () => {
    await mount(); inboxApi.getMessage.mockClear(); visibility = 'hidden'
    await tick(); await flush(() => window.dispatchEvent(new Event('focus')))
    expect(inboxApi.getMessage).not.toHaveBeenCalled()
    visibility = 'visible'; await flush(() => document.dispatchEvent(new Event('visibilitychange')))
    expect(inboxApi.getMessage).toHaveBeenCalledTimes(1)
  })

  it('màn hẹp ở danh sách không tải', async () => {
    narrow = true; await mount(); inboxApi.getMessage.mockClear()
    await tick(); await flush(() => window.dispatchEvent(new Event('focus')))
    expect(inboxApi.getMessage).not.toHaveBeenCalled()
  })

  it('không tải chồng lượt thường và nhận kết quả của lượt đó', async () => {
    const pending = deferred(); inboxApi.getMessage.mockReturnValueOnce(pending.promise)
    await mount(); await tick(); await flush(() => window.dispatchEvent(new Event('focus')))
    expect(inboxApi.getMessage).toHaveBeenCalledTimes(1)
    await flush(() => pending.resolve(message('a', 'đã tải')))
    expect(screen.getByText('đã tải')).toBeInTheDocument()
  })

  it('lượt im lặng đang chạy không bị tải chồng', async () => {
    await mount(); const pending = deferred(); inboxApi.getMessage.mockReturnValueOnce(pending.promise)
    await tick(); await tick(); await flush(() => window.dispatchEvent(new Event('focus')))
    expect(inboxApi.getMessage).toHaveBeenCalledTimes(2)
    await flush(() => pending.resolve(message('a', 'phản hồi mới')))
    expect(screen.getByText('phản hồi mới')).toBeInTheDocument()
  })

  it('lượt treo của hội thoại cũ không chặn hội thoại mới; chỉ tải hội thoại mới', async () => {
    const pending = deferred(); inboxApi.getMessage.mockReturnValueOnce(pending.promise)
    await mount(); await select('b'); inboxApi.getMessage.mockClear(); await tick()
    expect(inboxApi.getMessage.mock.calls).toEqual([['b']])
    await flush(() => pending.resolve(message('a', 'đến muộn')))
    expect(screen.queryByText('đến muộn')).not.toBeInTheDocument()
  })

  it('lỗi giữ nội dung cũ và unmount dừng timer, listener', async () => {
    const { unmount } = await mount(); inboxApi.getMessage.mockRejectedValueOnce(new Error('mạng'))
    await tick(); expect(screen.getByText('cũ a')).toBeInTheDocument()
    unmount(); inboxApi.getMessage.mockClear(); await tick()
    await flush(() => { window.dispatchEvent(new Event('focus')); document.dispatchEvent(new Event('visibilitychange')) })
    expect(inboxApi.getMessage).not.toHaveBeenCalled()
  })

  it('removes a Zalo deep link when switching to Messenger and follows the new list selection', async () => {
    inboxApi.getSources.mockResolvedValue([{ key: 'messenger', label: 'Messenger', platform: 1, unread: 0 }])
    const lateZalo = deferred()
    inboxApi.filter.mockImplementation(async (request) => request.source === 'messenger'
      ? { items: [{ ...A, id: 'messenger-item', source: 'messenger', socialChannelId: 'm-channel' }], total: 1 }
      : { items: [], total: 0 })
    inboxApi.getMessage.mockImplementation((id) => id === 'zalo-link' ? lateZalo.promise : Promise.resolve(message(id, `chi tiết ${id}`)))
    await flush(() => render(<MemoryRouter initialEntries={['/inbox?source=facebook', '/inbox?id=zalo-link&kind=message']} initialIndex={1}><BackButton /><CurrentUrl /><InboxFeature /></MemoryRouter>))
    expect(inboxApi.getMessage).toHaveBeenCalledWith('zalo-link')
    expect(screen.getByTestId('current-url')).toHaveTextContent('id=zalo-link')
    await flush(() => fireEvent.click(screen.getByTestId('platform-rail-messenger')))
    await flush(() => lateZalo.resolve(message('zalo-link', 'chi tiết zalo-link')))
    expect(screen.getByTestId('conv-item-messenger-item')).toBeInTheDocument()
    expect(screen.queryByTestId('conv-item-zalo-link')).not.toBeInTheDocument()
    expect(screen.queryByText('chi tiết zalo-link')).not.toBeInTheDocument()
    expect(screen.getByTestId('current-url')).not.toHaveTextContent('id=')
    await flush(() => fireEvent.click(screen.getByText('Back')))
    expect(screen.getByTestId('current-url')).toHaveTextContent('source=facebook')
  })

  it('keeps the open conversation when widening the source back to all', async () => {
    const first = { ...A, id: 'first', source: 'facebook', socialChannelId: 'f-channel' }
    const chosen = { ...A, id: 'chosen', source: 'messenger', socialChannelId: 'm-channel' }
    inboxApi.getSources.mockResolvedValue([{ key: 'messenger', label: 'Messenger', platform: 1, unread: 0 }])
    inboxApi.filter.mockImplementation(async (request) => request.source === 'messenger'
      ? { items: [chosen], total: 1 } : { items: [first, chosen], total: 2 })
    inboxApi.getMessage.mockImplementation((id) => Promise.resolve(message(id, `chi tiết ${id}`)))
    await flush(() => render(<MemoryRouter initialEntries={['/inbox?source=messenger']}><InboxFeature /></MemoryRouter>))
    expect(screen.getByText('chi tiết chosen')).toBeInTheDocument()
    await flush(() => fireEvent.click(screen.getByTestId('platform-rail-all')))
    expect(screen.getByTestId('conv-item-first')).toBeInTheDocument()
    expect(screen.getByText('chi tiết chosen')).toBeInTheDocument()
    expect(screen.queryByText('chi tiết first')).not.toBeInTheDocument()
  })

  it('opens the requested conversation from an initial deep link', async () => {
    await flush(() => render(<MemoryRouter initialEntries={['/inbox?id=deep-link&kind=message']}><CurrentUrl /><InboxFeature /></MemoryRouter>))
    expect(inboxApi.getMessage).toHaveBeenCalledWith('deep-link')
    expect(screen.getAllByText('cũ deep-link').length).toBeGreaterThan(0)
  })
})
