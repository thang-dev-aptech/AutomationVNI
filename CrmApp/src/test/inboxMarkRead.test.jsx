import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'
import crmApi from '../api/crmApi'

describe('AC a181718d (f) — Mark read on select, optimistic badge clear, prevent resurrect on polling', () => {
  const getUnreadBadge = (itemEl) =>
    itemEl ? itemEl.querySelector('span[style*="var(--crm-danger)"]') : null

  const mockMessageItemWithBadge = {
    id: '11111111-2222-3333-4444-555555555555',
    kind: 1, // Message
    socialChannelId: 'aaaa1111-bb22-cc33-dd44-ee5555555555',
    channelName: 'VNI Fanpage Tuyển sinh',
    displayName: 'Nguyễn Văn An',
    snippet: 'Em muốn hỏi về học phí khóa K45',
    lastCustomerActivityAt: '2026-10-07T06:00:00Z',
    status: 1, // Mới
    assignedUserId: null,
    assignedTo: null,
    unreadCount: 3,
    canReply: true,
    tags: [],
  }

  const mockCommentItemWithBadge = {
    id: '22222222-3333-4444-5555-666666666666',
    kind: 2, // Comment
    socialChannelId: 'aaaa1111-bb22-cc33-dd44-ee5555555555',
    channelName: 'VNI Fanpage Tuyển sinh',
    displayName: 'Trần Thị Bích',
    snippet: 'Khóa học này có cấp chứng chỉ không ạ?',
    lastCustomerActivityAt: '2026-10-07T05:30:00Z',
    status: 2, // Đang xử lý
    assignedUserId: null,
    assignedTo: null,
    unreadCount: 5,
    canReply: true,
    tags: [],
  }

  // Hội thoại đã đọc đứng đầu danh sách: được tự chọn khi tải (không có badge nên không gọi /read), để các
  // ca dưới đây kiểm hành vi BẤM chọn hội thoại có badge.
  const leadItem = {
    id: '99999999-0000-0000-0000-000000000000',
    kind: 1,
    socialChannelId: 'aaaa1111-bb22-cc33-dd44-ee5555555555',
    channelName: 'VNI Fanpage Tuyển sinh',
    displayName: 'Khách đã đọc',
    snippet: 'đã đọc',
    lastCustomerActivityAt: '2026-10-07T06:30:00Z',
    status: 1,
    assignedUserId: null,
    assignedTo: null,
    unreadCount: 0,
    canReply: true,
    tags: [],
  }

  const mockMessageDetail = {
    kind: 1,
    conversation: {
      id: mockMessageItemWithBadge.id,
      participantName: 'Nguyễn Văn An',
      channelName: 'VNI Fanpage Tuyển sinh',
      canReply: true,
      inboxStatus: 1,
      messages: [
        {
          id: 'msg-1',
          text: 'Em muốn hỏi về học phí khóa K45',
          isFromPage: false,
          sentAt: '2026-10-07T06:00:00Z',
        },
      ],
    },
    tags: [],
    replyEndpoint: `/api/PageMessage/${mockMessageItemWithBadge.id}/send`,
  }

  const mockCommentDetail = {
    kind: 2,
    thread: {
      id: mockCommentItemWithBadge.id,
      authorName: 'Trần Thị Bích',
      message: 'Khóa học này có cấp chứng chỉ không ạ?',
      postMessage: 'Khai giảng khóa mới',
      postPermalinkUrl: 'https://facebook.com/posts/1',
      likeCount: 2,
      commentedAt: '2026-10-07T05:30:00Z',
      capabilities: { canReply: true },
      replies: [],
    },
    tags: [],
    replyEndpoint: `/api/SocialComment/${mockCommentItemWithBadge.id}/reply`,
  }

  beforeEach(() => {
    vi.restoreAllMocks()
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(mockMessageDetail)
    vi.spyOn(inboxApi, 'getComment').mockResolvedValue(mockCommentDetail)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  describe('inboxApi.markRead API client', () => {
    it('normalizes kind 1 / message and calls POST /CrmInbox/message/:id/read', async () => {
      const postSpy = vi.spyOn(crmApi, 'post').mockResolvedValue({
        data: { success: true, data: { id: 'msg-uuid', kind: 'message', read: true } },
      })

      const res = await inboxApi.markRead(1, 'msg-uuid')
      expect(postSpy).toHaveBeenCalledWith('/CrmInbox/message/msg-uuid/read')
      expect(res).toEqual({ id: 'msg-uuid', kind: 'message', read: true })
    })

    it('normalizes kind 2 / comment and calls POST /CrmInbox/comment/:id/read', async () => {
      const postSpy = vi.spyOn(crmApi, 'post').mockResolvedValue({
        data: { success: true, data: { id: 'comment-uuid', kind: 'comment', read: true } },
      })

      const res = await inboxApi.markRead(2, 'comment-uuid')
      expect(postSpy).toHaveBeenCalledWith('/CrmInbox/comment/comment-uuid/read')
      expect(res).toEqual({ id: 'comment-uuid', kind: 'comment', read: true })
    })
  })

  describe('Optimistic mark read and badge disappearance for Admin & Reviewer', () => {
    it('Admin clicks item with badge → badge disappears immediately and calls inboxApi.markRead(kind, id)', async () => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-admin',
        userName: 'Admin User',
        roles: ['Admin'],
      })

      vi.spyOn(inboxApi, 'filter').mockResolvedValue({
        items: [leadItem, mockMessageItemWithBadge],
        total: 2,
      })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({
        id: mockMessageItemWithBadge.id,
        kind: 'message',
        read: true,
      })

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)).toBeInTheDocument()
      })

      const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
      expect(getUnreadBadge(convItem)?.textContent).toBe('3')

      fireEvent.click(convItem)

      expect(getUnreadBadge(convItem)).toBeNull()
      expect(markReadSpy).toHaveBeenCalledWith(
        mockMessageItemWithBadge.kind,
        mockMessageItemWithBadge.id,
      )
    })

    it('Reviewer clicks comment item with badge → badge disappears immediately and calls markRead', async () => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-reviewer',
        userName: 'Reviewer Care',
        roles: ['Reviewer'],
      })

      vi.spyOn(inboxApi, 'filter').mockResolvedValue({
        items: [leadItem, mockCommentItemWithBadge],
        total: 2,
      })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({
        id: mockCommentItemWithBadge.id,
        kind: 'comment',
        read: true,
      })

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId(`conv-item-${mockCommentItemWithBadge.id}`)).toBeInTheDocument()
      })

      const convItem = screen.getByTestId(`conv-item-${mockCommentItemWithBadge.id}`)
      expect(getUnreadBadge(convItem)?.textContent).toBe('5')

      fireEvent.click(convItem)

      expect(getUnreadBadge(convItem)).toBeNull()
      expect(markReadSpy).toHaveBeenCalledWith(
        mockCommentItemWithBadge.kind,
        mockCommentItemWithBadge.id,
      )
    })
  })

  describe('Polling merge badge resurrection prevention', () => {
    it('Polling returns old unreadCount > 0 with lastCustomerActivityAt <= readAt → badge remains 0 and does not resurrect', async () => {
      vi.useFakeTimers()
      vi.setSystemTime(new Date('2026-10-07T06:00:00Z'))

      try {
        useAuthStore.getState().setAuth('mock-token', {
          id: 'u-admin',
          userName: 'Admin User',
          roles: ['Admin'],
        })

        const filterSpy = vi.spyOn(inboxApi, 'filter').mockImplementation(async () => {
          return {
            items: [leadItem,
              {
                ...mockMessageItemWithBadge,
                unreadCount: 3,
                lastCustomerActivityAt: '2026-10-07T06:00:00Z',
              },
            ],
            total: 2,
          }
        })

        vi.spyOn(inboxApi, 'markRead').mockResolvedValue({
          id: mockMessageItemWithBadge.id,
          kind: 'message',
          read: true,
        })

        render(
          <MemoryRouter>
            <InboxFeature />
          </MemoryRouter>,
        )

        await act(async () => {
          await Promise.resolve()
        })

        const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
        expect(getUnreadBadge(convItem)?.textContent).toBe('3')

        // User reads conversation
        act(() => {
          fireEvent.click(convItem)
        })

        // Badge cleared immediately
        expect(getUnreadBadge(convItem)).toBeNull()

        // Trigger background polling (every 20s)
        await act(async () => {
          vi.advanceTimersByTime(20000)
        })

        // Filter was called during polling
        expect(filterSpy).toHaveBeenCalledTimes(2)

        // Badge DOES NOT come back! unreadCount remains 0
        expect(getUnreadBadge(convItem)).toBeNull()
      } finally {
        vi.useRealTimers()
      }
    })

    it('Polling returns NEW customer activity (lastCustomerActivityAt > readAt) → badge reappears with new count', async () => {
      vi.useFakeTimers()
      vi.setSystemTime(new Date('2026-10-07T06:00:00Z'))

      try {
        useAuthStore.getState().setAuth('mock-token', {
          id: 'u-admin',
          userName: 'Admin User',
          roles: ['Admin'],
        })

        let filterCallCount = 0
        vi.spyOn(inboxApi, 'filter').mockImplementation(async () => {
          filterCallCount++
          if (filterCallCount === 1) {
            return {
              items: [leadItem,
                {
                  ...mockMessageItemWithBadge,
                  unreadCount: 3,
                  lastCustomerActivityAt: '2026-10-07T06:00:00Z',
                },
              ],
              total: 2,
            }
          }
          // On polling, customer sent a brand new message at a later timestamp
          return {
            items: [leadItem,
              {
                ...mockMessageItemWithBadge,
                unreadCount: 1,
                snippet: 'Tin nhắn mới từ khách hàng!',
                lastCustomerActivityAt: '2026-10-07T06:00:15Z',
              },
            ],
            total: 2,
          }
        })

        vi.spyOn(inboxApi, 'markRead').mockResolvedValue({
          id: mockMessageItemWithBadge.id,
          kind: 'message',
          read: true,
        })

        render(
          <MemoryRouter>
            <InboxFeature />
          </MemoryRouter>,
        )

        await act(async () => {
          await Promise.resolve()
        })

        const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
        expect(getUnreadBadge(convItem)?.textContent).toBe('3')

        // User reads conversation at 06:00:00Z
        act(() => {
          fireEvent.click(convItem)
        })
        expect(getUnreadBadge(convItem)).toBeNull()

        // Advance 20s for background polling (to 06:00:20Z)
        await act(async () => {
          vi.advanceTimersByTime(20000)
        })

        // New customer activity arrived (06:00:15Z > 06:00:00Z) -> badge updates to 1!
        expect(getUnreadBadge(convItem)?.textContent).toBe('1')
      } finally {
        vi.useRealTimers()
      }
    })
  })

  describe('Error handling & RBAC Viewer rules', () => {
    it('markRead fails silently (logs warn) and does NOT block opening conversation detail', async () => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-admin',
        userName: 'Admin User',
        roles: ['Admin'],
      })

      const warnSpy = vi.spyOn(console, 'warn').mockImplementation(() => {})
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({
        items: [leadItem, mockMessageItemWithBadge],
        total: 2,
      })
      const getMessageSpy = vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(mockMessageDetail)
      // markRead rejects with network error
      vi.spyOn(inboxApi, 'markRead').mockRejectedValue(
        Object.assign(new Error('Request failed with status code 401'), {
          response: { status: 401 },
          config: { headers: { Authorization: 'Bearer secret-token' } },
        }),
      )

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)).toBeInTheDocument()
      })

      const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
      fireEvent.click(convItem)

      // Badge disappears
      expect(getUnreadBadge(convItem)).toBeNull()

      // Error was logged silently to console.warn
      await waitFor(() => {
        // Chỉ ghi mã HTTP: không in cả lỗi Axios (mang header Authorization).
        expect(warnSpy).toHaveBeenCalledWith('inboxApi.markRead error:', 'HTTP 401')
        expect(JSON.stringify(warnSpy.mock.calls)).not.toContain('secret-token')
      })

      // Conversation detail is still loaded via inboxApi.getMessage and opened without blocking!
      await waitFor(() => {
        expect(getMessageSpy).toHaveBeenCalledWith(mockMessageItemWithBadge.id)
      })
    })

    it('Viewer never calls markRead, even after repeated clicks', async () => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-viewer-2',
        userName: 'Viewer ReadOnly',
        roles: ['Viewer'],
      })
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [leadItem, mockMessageItemWithBadge], total: 2 })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )
      const convItem = await screen.findByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
      fireEvent.click(convItem)
      fireEvent.click(convItem)

      expect(markReadSpy).not.toHaveBeenCalled()
      expect(getUnreadBadge(convItem)?.textContent).toBe('3')
    })

    it('Viewer clicks item with badge → does NOT call markRead, badge is NOT cleared', async () => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-viewer',
        userName: 'Viewer ReadOnly',
        roles: ['Viewer'],
      })

      vi.spyOn(inboxApi, 'filter').mockResolvedValue({
        items: [leadItem, mockMessageItemWithBadge],
        total: 2,
      })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)).toBeInTheDocument()
      })

      const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
      expect(getUnreadBadge(convItem)?.textContent).toBe('3')

      // Viewer clicks item
      fireEvent.click(convItem)

      // markRead is NOT called
      expect(markReadSpy).not.toHaveBeenCalled()

      // Badge remains visible for Viewer
      expect(getUnreadBadge(convItem)?.textContent).toBe('3')
    })
  })

  describe('CRM-010 — read request rejected: rollback only the current attempt', () => {
    const deferred = () => {
      let resolve
      let reject
      const promise = new Promise((res, rej) => {
        resolve = res
        reject = rej
      })
      return { promise, resolve, reject }
    }

    const renderAsAdmin = async (filterImpl) => {
      useAuthStore.getState().setAuth('mock-token', {
        id: 'u-admin',
        userName: 'Admin User',
        roles: ['Admin'],
      })
      vi.spyOn(console, 'warn').mockImplementation(() => {})
      const filterSpy = vi.spyOn(inboxApi, 'filter').mockImplementation(filterImpl)
      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )
      const convItem = await screen.findByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
      return { convItem, filterSpy }
    }

    it('API reject → unread badge comes back (restored from prior value, not hidden forever)', async () => {
      // Lần tải đầu trả 3; các lần refresh sau treo để chứng minh badge được khôi phục tại chỗ.
      let calls = 0
      const { convItem } = await renderAsAdmin(() => {
        calls += 1
        return calls === 1
          ? Promise.resolve({ items: [leadItem, mockMessageItemWithBadge], total: 2 })
          : new Promise(() => {})
      })
      const read = deferred()
      vi.spyOn(inboxApi, 'markRead').mockReturnValue(read.promise)

      expect(getUnreadBadge(convItem)?.textContent).toBe('3')
      fireEvent.click(convItem)
      expect(getUnreadBadge(convItem)).toBeNull()

      await act(async () => {
        read.reject(new Error('Forbidden'))
      })

      await waitFor(() => {
        expect(getUnreadBadge(convItem)?.textContent).toBe('3')
      })
    })

    it('API reject → refreshes the list and shows the server unread value', async () => {
      let calls = 0
      const { convItem, filterSpy } = await renderAsAdmin(async () => {
        calls += 1
        return {
          items: [leadItem, { ...mockMessageItemWithBadge, unreadCount: calls === 1 ? 3 : 4 }],
          total: 2,
        }
      })
      const read = deferred()
      vi.spyOn(inboxApi, 'markRead').mockReturnValue(read.promise)

      fireEvent.click(convItem)
      expect(getUnreadBadge(convItem)).toBeNull()

      await act(async () => {
        read.reject(new Error('Network disconnected'))
      })

      await waitFor(() => {
        expect(filterSpy.mock.calls.length).toBeGreaterThanOrEqual(2)
        expect(getUnreadBadge(convItem)?.textContent).toBe('4')
      })
    })

    it('stale rejected attempt does NOT roll back a newer successful read', async () => {
      const { convItem, filterSpy } = await renderAsAdmin(async () => ({
        items: [leadItem, mockMessageItemWithBadge],
        total: 2,
      }))
      const first = deferred()
      const second = deferred()
      const markReadSpy = vi
        .spyOn(inboxApi, 'markRead')
        .mockReturnValueOnce(first.promise)
        .mockReturnValueOnce(second.promise)

      fireEvent.click(convItem)
      fireEvent.click(convItem)
      expect(markReadSpy).toHaveBeenCalledTimes(2)
      expect(getUnreadBadge(convItem)).toBeNull()

      await act(async () => {
        second.resolve({ id: mockMessageItemWithBadge.id, kind: 'message', read: true })
      })
      const callsBefore = filterSpy.mock.calls.length
      await act(async () => {
        first.reject(new Error('late failure of an older attempt'))
      })

      // Không hồi sinh badge, cũng không refresh vì lượt cũ không còn là lượt hiện hành.
      expect(getUnreadBadge(convItem)).toBeNull()
      expect(filterSpy.mock.calls.length).toBe(callsBefore)
    })

    it('older attempt failing first then the newer failing restores the original unread', async () => {
      let calls = 0
      const { convItem } = await renderAsAdmin(() => {
        calls += 1
        return calls === 1
          ? Promise.resolve({ items: [leadItem, mockMessageItemWithBadge], total: 2 })
          : new Promise(() => {})
      })
      const first = deferred()
      const second = deferred()
      vi.spyOn(inboxApi, 'markRead')
        .mockReturnValueOnce(first.promise)
        .mockReturnValueOnce(second.promise)

      fireEvent.click(convItem)
      fireEvent.click(convItem)

      await act(async () => {
        first.reject(new Error('older fails first'))
      })
      // Lượt mới vẫn đang chờ: badge tiếp tục ẩn.
      expect(getUnreadBadge(convItem)).toBeNull()

      await act(async () => {
        second.reject(new Error('newer fails'))
      })
      await waitFor(() => {
        expect(getUnreadBadge(convItem)?.textContent).toBe('3')
      })
    })

    it('pending read keeps stale polling hidden, then a new customer activity shows the badge', async () => {
      vi.useFakeTimers()
      vi.setSystemTime(new Date('2026-10-07T06:00:00Z'))
      try {
        useAuthStore.getState().setAuth('mock-token', {
          id: 'u-admin',
          userName: 'Admin User',
          roles: ['Admin'],
        })
        let calls = 0
        vi.spyOn(inboxApi, 'filter').mockImplementation(async () => {
          calls += 1
          return {
            items: [leadItem,
              calls <= 2
                ? { ...mockMessageItemWithBadge, unreadCount: 3, lastCustomerActivityAt: '2026-10-07T06:00:00Z' }
                : { ...mockMessageItemWithBadge, unreadCount: 1, lastCustomerActivityAt: '2026-10-07T06:00:30Z' },
            ],
            total: 2,
          }
        })
        const read = deferred()
        vi.spyOn(inboxApi, 'markRead').mockReturnValue(read.promise)

        render(
          <MemoryRouter>
            <InboxFeature />
          </MemoryRouter>,
        )
        await act(async () => {
          await Promise.resolve()
        })
        const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
        act(() => {
          fireEvent.click(convItem)
        })

        // Request đang chờ, polling cũ (activity <= lúc đọc) không hồi sinh badge.
        await act(async () => {
          vi.advanceTimersByTime(20000)
        })
        expect(getUnreadBadge(convItem)).toBeNull()

        await act(async () => {
          read.resolve({ id: mockMessageItemWithBadge.id, kind: 'message', read: true })
        })
        expect(getUnreadBadge(convItem)).toBeNull()

        // Activity mới của khách sau lúc đọc → badge hiện lại.
        await act(async () => {
          vi.advanceTimersByTime(20000)
        })
        expect(getUnreadBadge(convItem)?.textContent).toBe('1')
      } finally {
        vi.useRealTimers()
      }
    })
  })
  // CRM-AUDIT-REVIEW-f020281-ui02-read-state: violation 3b04db08 (đồng hồ client) và 25075949 (tự chọn).
  describe('Review f020281 — dấu đọc theo đồng hồ server, hội thoại tự chọn cũng được đánh dấu đọc', () => {
    const asAdmin = () =>
      useAuthStore.getState().setAuth('mock-token', { id: 'u-admin', userName: 'Admin User', roles: ['Admin'] })

    it('đồng hồ trình duyệt chạy trước: tin khách mới hơn mốc đã đọc vẫn hiện badge khi polling', async () => {
      vi.useFakeTimers()
      // Trình duyệt nhanh 2 giờ so với server.
      vi.setSystemTime(new Date('2026-10-07T08:00:00Z'))
      try {
        asAdmin()
        let calls = 0
        vi.spyOn(inboxApi, 'filter').mockImplementation(async () => {
          calls++
          return {
            items: [
              leadItem,
              calls === 1
                ? { ...mockMessageItemWithBadge, unreadCount: 3, lastCustomerActivityAt: '2026-10-07T06:00:00Z' }
                : { ...mockMessageItemWithBadge, unreadCount: 1, lastCustomerActivityAt: '2026-10-07T06:30:00Z' },
            ],
            total: 2,
          }
        })
        vi.spyOn(inboxApi, 'markRead').mockResolvedValue({ read: true })

        render(
          <MemoryRouter>
            <InboxFeature />
          </MemoryRouter>,
        )
        await act(async () => {
          await Promise.resolve()
        })
        const convItem = screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)
        act(() => {
          fireEvent.click(convItem)
        })
        expect(getUnreadBadge(convItem)).toBeNull()

        await act(async () => {
          vi.advanceTimersByTime(20000)
        })
        expect(getUnreadBadge(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`))?.textContent).toBe('1')
      } finally {
        vi.useRealTimers()
      }
    })

    it('hội thoại có badge được tự chọn khi tải (chi tiết đang hiện) → gọi /read và gỡ badge', async () => {
      asAdmin()
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [mockMessageItemWithBadge], total: 1 })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({ read: true })

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )
      await waitFor(() =>
        expect(markReadSpy).toHaveBeenCalledWith(mockMessageItemWithBadge.kind, mockMessageItemWithBadge.id),
      )
      expect(getUnreadBadge(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`))).toBeNull()
    })

    it('màn hẹp đang xem danh sách: tự chọn không đánh dấu đọc vì chi tiết chưa hiện', async () => {
      asAdmin()
      const original = window.matchMedia
      window.matchMedia = (query) => ({
        matches: query.includes('max-width: 900px'),
        media: query,
        addListener: () => {},
        removeListener: () => {},
        addEventListener: () => {},
        removeEventListener: () => {},
        dispatchEvent: () => false,
      })
      try {
        vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [mockMessageItemWithBadge], total: 1 })
        const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({ read: true })

        render(
          <MemoryRouter>
            <InboxFeature />
          </MemoryRouter>,
        )
        await waitFor(() =>
          expect(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`)).toBeInTheDocument(),
        )
        await act(async () => {
          await Promise.resolve()
        })
        expect(markReadSpy).not.toHaveBeenCalled()
        expect(getUnreadBadge(screen.getByTestId(`conv-item-${mockMessageItemWithBadge.id}`))?.textContent).toBe('3')
      } finally {
        window.matchMedia = original
      }
    })
  })

  // CRM-AUDIT-REVIEW-297bea8-ui02-read-state-test: violation 25075949 (mở từ URL, item ngoài trang đầu).
  describe('Review 297bea8 — bình luận mở từ URL nằm ngoài trang đầu vẫn được đánh dấu đọc', () => {
    it('trang đầu 30 item không có target → lấy chi tiết, hiện chi tiết và gọi /read cho đúng target', async () => {
      useAuthStore.getState().setAuth('mock-token', { id: 'u-admin', userName: 'Admin User', roles: ['Admin'] })
      const page1 = Array.from({ length: 30 }, (_, i) => ({
        ...leadItem,
        id: `p1-${i}`,
        displayName: `Khách ${i}`,
      }))
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: page1, total: 120 })
      const markReadSpy = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({ read: true })

      render(
        <MemoryRouter initialEntries={[`/inbox?kind=comment&id=${mockCommentItemWithBadge.id}`]}>
          <InboxFeature />
        </MemoryRouter>,
      )
      await waitFor(() =>
        expect(markReadSpy).toHaveBeenCalledWith(2, mockCommentItemWithBadge.id),
      )
      expect(markReadSpy).toHaveBeenCalledTimes(1)
      expect(await screen.findByTestId(`conv-item-${mockCommentItemWithBadge.id}`)).toBeInTheDocument()
    })
  })
})
