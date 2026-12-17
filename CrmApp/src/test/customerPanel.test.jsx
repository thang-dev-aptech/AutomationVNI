import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react'
import { MemoryRouter, Routes, Route, useLocation } from 'react-router-dom'
import { CustomerPanel } from '../features/inbox/components/CustomerPanel'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const LocationProbe = () => {
  const { pathname, search } = useLocation()
  return <div data-testid="location-probe">{pathname + search}</div>
}

describe('AC e2810e98 (f)-(i) & AC e68ba436 (b) — CrmApp Customer Panel', () => {
  const mockTags = [
    { id: 'tag-1', name: 'VIP Gold', colorHex: '#eab308' },
    { id: 'tag-2', name: 'Quan tâm tuyển sinh', colorHex: '#3b82f6' },
  ]

  const mockCustomerDataLinked = {
    linked: true,
    participant: {
      displayName: 'Nguyễn Văn A',
      externalId: 'fb_1001',
      avatarUrl: 'https://cdn.example.com/avatars/user1.jpg',
      channelName: 'VNI Tuyển sinh',
      platform: 1, // Facebook
    },
    customer: {
      id: 'cust-uuid-001',
      displayName: 'Nguyễn Văn A (Hồ sơ)',
      phoneE164: '+84912345678',
      phoneSuggestions: [{ id: 'phone-other-1', phoneE164: '+84988776655' }],
      email: 'nguyenvana@example.com',
      tagIds: ['tag-1', 'tag-2'],
      noteCount: 2,
      identities: [
        {
          platform: 1,
          socialChannelId: '00000000-0000-0000-0000-000000000001',
          channelName: 'VNI Fanpage Tuyển sinh',
          externalId: 'fb_1001',
          displayName: 'Nguyễn Văn A',
          avatarUrl: 'https://cdn.example.com/avatars/user1.jpg',
        },
        {
          platform: 6, // Zalo
          socialChannelId: '00000000-0000-0000-0000-000000000002',
          channelName: 'Zalo Tuyển sinh VNI',
          externalId: 'zalo_2002',
          displayName: 'Anh Nguyễn',
          avatarUrl: null,
        },
      ],
    },
    stats: {
      messageCount: 18,
      commentCount: 4,
      firstInteractionAt: '2026-09-15T08:30:00Z',
      lastInteractionAt: '2026-10-07T14:20:00Z',
      isReplyWindowOpen: true,
      replyWindowClosesAt: '2026-10-08T14:20:00Z',
      assignedUserId: 'u-reviewer',
      assignedTo: 'Chuyên viên Hỗ trợ',
      inboxStatus: 2,
    },
    media: [
      { url: 'https://cdn.example.com/media/pic1.jpg', type: 'image', sentAt: '2026-10-07T10:00:00Z' },
      { url: 'https://cdn.example.com/media/pic2.jpg', type: 'image', sentAt: '2026-10-07T11:00:00Z' },
    ],
    activities: [
      {
        id: 'act-1',
        title: 'Khách hàng gửi tin nhắn',
        at: '2026-10-07T14:20:00Z',
        actor: 'Nguyễn Văn A',
      },
      {
        id: 'act-2',
        title: 'Gán người xử lý cho Chuyên viên Hỗ trợ',
        at: '2026-10-07T14:25:00Z',
        actor: 'Admin',
      },
    ],
  }

  beforeEach(() => {
    vi.restoreAllMocks()
    localStorage.clear()
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-reviewer',
      email: 'reviewer@vni.local',
      userName: 'Reviewer Care',
      roles: ['Reviewer'],
    })

    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue(mockTags)
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('does not let background refresh supersede the initial customer load', async () => {
    let resolveInitial
    vi.spyOn(inboxApi, 'getCustomer').mockImplementation(() => new Promise((resolve) => { resolveInitial = resolve }))
    render(<MemoryRouter><CustomerPanel item={{ id: 'pending-conv', kind: 1, displayName: 'Pending' }} tags={mockTags} isReadOnly={false} /></MemoryRouter>)
    expect(await screen.findByTestId('customer-panel-skeleton')).toBeInTheDocument()
    await act(async () => { window.dispatchEvent(new Event('focus')) })
    expect(inboxApi.getCustomer).toHaveBeenCalledTimes(1)
    await act(async () => { resolveInitial(mockCustomerDataLinked) })
    await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Nguyễn Văn A (Hồ sơ)'))
    expect(inboxApi.getCustomer).toHaveBeenCalledTimes(1)
  })

  it('keeps a retry authoritative when focus occurs, then allows another retry after an error', async () => {
    let retryResolve
    const retry = new Promise((resolve) => { retryResolve = resolve })
    const getCustomer = vi.spyOn(inboxApi, 'getCustomer')
      .mockRejectedValueOnce(new Error('offline'))
      .mockReturnValueOnce(retry)
      .mockRejectedValueOnce(new Error('still offline'))
      .mockResolvedValueOnce(mockCustomerDataLinked)
    const view = render(<MemoryRouter><CustomerPanel item={{ id: 'retry-focus', kind: 1 }} tags={mockTags} /></MemoryRouter>)
    expect(await screen.findByTestId('customer-panel-error')).toHaveTextContent('offline')
    fireEvent.click(screen.getByTestId('btn-retry-customer'))
    await act(async () => { window.dispatchEvent(new Event('focus')) })
    expect(getCustomer).toHaveBeenCalledTimes(2)
    await act(async () => { retryResolve(mockCustomerDataLinked) })
    await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Nguyễn Văn A (Hồ sơ)'))
    expect(screen.queryByTestId('customer-panel-skeleton')).not.toBeInTheDocument()

    view.rerender(<MemoryRouter><CustomerPanel item={{ id: 'retry-again', kind: 1 }} tags={mockTags} /></MemoryRouter>)
    expect(await screen.findByTestId('customer-panel-error')).toHaveTextContent('still offline')
    fireEvent.click(screen.getByTestId('btn-retry-customer'))
    await waitFor(() => expect(getCustomer).toHaveBeenCalledTimes(4))
    await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Nguyễn Văn A (Hồ sơ)'))
  })

  describe('AC e2810e98 (f) — Render 5 sections in order and collapsible', () => {
    it('renders all 5 sections in strict order: Thông tin khách, Kênh liên lạc, Thống kê tương tác, Ảnh/Video, Hoạt động', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-101', kind: 1, displayName: 'Nguyễn Văn A' }}
            tags={mockTags}
            isReadOnly={false}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-section-info')).toBeInTheDocument()
        expect(screen.getByTestId('customer-section-channels')).toBeInTheDocument()
        expect(screen.getByTestId('customer-section-stats')).toBeInTheDocument()
        expect(screen.getByTestId('customer-section-media')).toBeInTheDocument()
        expect(screen.getByTestId('customer-section-activities')).toBeInTheDocument()
      })

      // Verify header titles and their order in the DOM
      const sectionHeadings = screen.getAllByRole('heading', { level: 4 })
      expect(sectionHeadings).toHaveLength(5)
      expect(sectionHeadings[0]).toHaveTextContent('Thông tin khách')
      expect(sectionHeadings[1]).toHaveTextContent('Kênh liên lạc')
      expect(sectionHeadings[2]).toHaveTextContent('Thống kê tương tác')
      expect(sectionHeadings[3]).toHaveTextContent('Ảnh/Video')
      expect(sectionHeadings[4]).toHaveTextContent('Hoạt động')

      // Verify Section 1 details
      expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Nguyễn Văn A (Hồ sơ)')
      expect(screen.getByTestId('customer-phone')).toHaveTextContent('0912 345 678')
      expect(screen.getByTestId('customer-other-phones')).toHaveTextContent('0988 776 655')
      expect(screen.getByTestId('customer-email')).toHaveTextContent('nguyenvana@example.com')
      expect(screen.getByTestId('customer-tags')).toHaveTextContent('VIP Gold')
      expect(screen.getByTestId('customer-tags')).toHaveTextContent('Quan tâm tuyển sinh')

      // Verify Section 2 details (identities)
      expect(screen.getByTestId('customer-identities-list')).toBeInTheDocument()
      expect(screen.getByTestId('identity-item-0')).toHaveTextContent('VNI Fanpage Tuyển sinh')
      expect(screen.getByTestId('identity-item-1')).toHaveTextContent('Zalo Tuyển sinh VNI')

      // Verify Section 3 details (stats & 24h window)
      expect(screen.getByTestId('stat-messages')).toHaveTextContent('18')
      expect(screen.getByTestId('stat-comments')).toHaveTextContent('4')
      expect(screen.getByTestId('badge-reply-window')).toHaveTextContent('Còn hạn 24h')
      expect(screen.getByTestId('stat-assignee')).toHaveTextContent('Chuyên viên Hỗ trợ')
      expect(screen.getByTestId('stat-inbox-status')).toHaveTextContent('Đang xử lý')

      // Verify Section 4 details (media thumbnails)
      expect(screen.getByTestId('customer-media-grid')).toBeInTheDocument()
      expect(screen.getByTestId('media-thumb-0')).toBeInTheDocument()
      expect(screen.getByTestId('media-thumb-1')).toBeInTheDocument()

      // Verify Section 5 details (timeline)
      expect(screen.getByTestId('customer-timeline')).toBeInTheDocument()
      expect(screen.getByTestId('activity-item-0')).toHaveTextContent('Khách hàng gửi tin nhắn')
    })

    it('collapses and expands sections when clicking their headers', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-101', kind: 1, displayName: 'Nguyễn Văn A' }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-display-name')).toBeInTheDocument()
      })

      // Toggle Section 1
      const toggleInfoBtn = screen.getByTestId('toggle-section-info')
      fireEvent.click(toggleInfoBtn)
      expect(screen.queryByTestId('customer-display-name')).not.toBeInTheDocument()

      // Toggle Section 1 back open
      fireEvent.click(toggleInfoBtn)
      expect(screen.getByTestId('customer-display-name')).toBeInTheDocument()
    })

    it('opens lightbox modal when clicking media thumbnail and closes on close button', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-101', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('media-thumb-0')).toBeInTheDocument()
      })

      // Click thumbnail to open lightbox
      fireEvent.click(screen.getByTestId('media-thumb-0'))
      expect(screen.getByTestId('customer-lightbox')).toBeInTheDocument()
      expect(screen.getByRole('dialog', { name: 'Xem ảnh lớn' })).toBeInTheDocument()

      // Click close button
      fireEvent.click(screen.getByTestId('btn-close-lightbox'))
      expect(screen.queryByTestId('customer-lightbox')).not.toBeInTheDocument()
    })
  })

  describe('Ảnh đính kèm chỉ nhận URL http/https tuyệt đối', () => {
    it('bỏ "//host/...", đường dẫn tương đối và javascript:, vẫn hiện ảnh https hợp lệ', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue({
        ...mockCustomerDataLinked,
        media: [
          { url: '//evil.test/a.jpg', type: 'image', sentAt: '2026-10-07T10:00:00Z' },
          { url: '/uploads/relative.jpg', type: 'image', sentAt: '2026-10-07T10:01:00Z' },
          { url: 'javascript:alert(1)', type: 'image', sentAt: '2026-10-07T10:02:00Z' },
          { url: 'https://cdn.example.com/media/ok.jpg', type: 'image', sentAt: '2026-10-07T10:03:00Z' },
        ],
      })

      render(
        <MemoryRouter>
          <CustomerPanel item={{ id: 'conv-101', kind: 1 }} tags={mockTags} />
        </MemoryRouter>,
      )

      const grid = await screen.findByTestId('customer-media-grid')
      const sources = [...grid.querySelectorAll('img')].map((img) => img.getAttribute('src'))
      expect(sources).toEqual(['https://cdn.example.com/media/ok.jpg'])
    })
  })

  describe('AC e2810e98 (g) — Missing email/phone shows "—" and linked=false shows "Chưa liên kết hồ sơ"', () => {
    it('shows "—" when phone and email are null on linked customer', async () => {
      const dataWithNullContact = {
        ...mockCustomerDataLinked,
        customer: {
          ...mockCustomerDataLinked.customer,
          phoneE164: null,
          email: null,
        },
      }
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(dataWithNullContact)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-101', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-phone')).toHaveTextContent('—')
        expect(screen.getByTestId('customer-email')).toHaveTextContent('—')
      })
      expect(screen.queryByTestId('badge-unlinked')).not.toBeInTheDocument()
    })

    it('shows badge "Chưa liên kết hồ sơ" and participant details when linked=false', async () => {
      const unlinkedData = {
        linked: false,
        participant: {
          displayName: 'Khách lạ Facebook',
          externalId: 'fb_unknown_999',
          avatarUrl: null,
          channelName: 'VNI Tuyển sinh',
          platform: 1,
        },
        customer: null,
        stats: {
          messageCount: 1,
          commentCount: 0,
          firstInteractionAt: '2026-10-08T02:00:00Z',
          lastInteractionAt: '2026-10-08T02:00:00Z',
          isReplyWindowOpen: false,
          replyWindowClosesAt: null,
          assignedTo: null,
          inboxStatus: 1,
        },
        media: [],
        activities: [],
      }
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(unlinkedData)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-102', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('badge-unlinked')).toBeInTheDocument()
        expect(screen.getByTestId('badge-unlinked')).toHaveTextContent('Chưa liên kết hồ sơ')
      })

      expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Khách lạ Facebook')
      expect(screen.getByTestId('customer-phone')).toHaveTextContent('—')
      expect(screen.getByTestId('customer-email')).toHaveTextContent('—')
      expect(screen.getByTestId('badge-reply-window')).toHaveTextContent('Hết hạn')
      // "Mở hồ sơ" button must not exist when unlinked
      expect(screen.queryByTestId('btn-open-customer-profile')).not.toBeInTheDocument()
    })
  })

  it('refreshes the open CustomerPanel on inbox focus and shows a newly saved phone', async () => {
    const updated = {
      ...mockCustomerDataLinked,
      customer: { ...mockCustomerDataLinked.customer, phoneE164: '+84912345678', phoneSuggestions: [{ id: 'other-2', phoneE164: '+84988776655' }] },
    }
    const getCustomer = vi.spyOn(inboxApi, 'getCustomer')
      .mockResolvedValueOnce({ ...mockCustomerDataLinked, customer: { ...mockCustomerDataLinked.customer, phoneE164: null, phoneSuggestions: [] } })
      .mockResolvedValueOnce(updated)
    render(<MemoryRouter><CustomerPanel item={{ id: 'conv-phone-refresh', kind: 1 }} tags={mockTags} /></MemoryRouter>)
    await waitFor(() => expect(screen.getByTestId('customer-phone')).toHaveTextContent('—'))
    fireEvent.focus(window)
    await waitFor(() => expect(screen.getByTestId('customer-other-phones')).toHaveTextContent('0988 776 655'))
    expect(getCustomer).toHaveBeenCalledTimes(2)
  })

  describe('AC e2810e98 (h) — Viewer role has no edit or open buttons', () => {
    it('does not render "Mở hồ sơ" button and has no edit controls when isReadOnly=true (Viewer)', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-101', kind: 1 }}
            tags={mockTags}
            isReadOnly={true}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-display-name')).toBeInTheDocument()
      })

      // No open profile button
      expect(screen.queryByTestId('btn-open-customer-profile')).not.toBeInTheDocument()

      // No edit controls or form inputs inside panel content
      const content = screen.getByTestId('customer-panel-content')
      expect(content.querySelector('input')).toBeNull()
      expect(content.querySelector('textarea')).toBeNull()
      expect(content.querySelector('select')).toBeNull()
    })

    it('renders "Mở hồ sơ" button when not read-only and customer is linked', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter initialEntries={['/inbox']}>
          <Routes>
            <Route
              path="/inbox"
              element={
                <CustomerPanel
                  item={{ id: 'conv-101', kind: 1 }}
                  tags={mockTags}
                  isReadOnly={false}
                />
              }
            />
            <Route path="*" element={<LocationProbe />} />
          </Routes>
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('btn-open-customer-profile')).toBeInTheDocument()
      })

      fireEvent.click(screen.getByTestId('btn-open-customer-profile'))

      // Điều hướng thật được kiểm ở customerProfileRoute.test.jsx (render <App/> thật).
      await waitFor(() => {
        expect(screen.getByTestId('location-probe')).toHaveTextContent('/customers/cust-uuid-001')
      })
    })

    it('"Xem cơ hội" điều hướng từ panel hội thoại sang /tasks?opportunity=<id>', async () => {
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)
      vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue({ id: 'opp-77', status: 1 })

      render(
        <MemoryRouter initialEntries={['/inbox']}>
          <Routes>
            <Route
              path="/inbox"
              element={
                <CustomerPanel item={{ id: 'conv-101', kind: 1 }} tags={mockTags} isReadOnly={false} />
              }
            />
            <Route path="*" element={<LocationProbe />} />
          </Routes>
        </MemoryRouter>,
      )

      fireEvent.click(await screen.findByTestId('btn-view-opportunity-panel'))

      await waitFor(() => {
        expect(screen.getByTestId('location-probe')).toHaveTextContent('/tasks?opportunity=opp-77')
      })
    })
  })

  describe('AC e2810e98 (i) — Changing conversation re-fetches and does not show old customer data during loading', () => {
    it('clears previous customer data immediately, shows skeleton, and loads new customer on conversation change', async () => {
      let resolveSecondCustomer
      const secondPromise = new Promise((resolve) => {
        resolveSecondCustomer = resolve
      })

      const getCustomerSpy = vi.spyOn(inboxApi, 'getCustomer').mockImplementation((kind, id) => {
        if (id === 'conv-1') {
          return Promise.resolve({
            ...mockCustomerDataLinked,
            customer: {
              ...mockCustomerDataLinked.customer,
              id: 'cust-1',
              displayName: 'Khách Hàng Một',
            },
          })
        }
        if (id === 'conv-2') {
          return secondPromise
        }
        return Promise.reject(new Error('Unknown id'))
      })

      const { rerender } = render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-1', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      // 1. Wait for First customer to display
      await waitFor(() => {
        expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Khách Hàng Một')
      })

      // 2. Switch conversation to conv-2
      rerender(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-2', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      // 3. Immediately during loading, old customer data must NOT be visible and skeleton must be shown
      expect(screen.queryByText('Khách Hàng Một')).not.toBeInTheDocument()
      expect(screen.getByTestId('customer-panel-skeleton')).toBeInTheDocument()

      // 4. Resolve second customer
      await act(async () => {
        resolveSecondCustomer({
          ...mockCustomerDataLinked,
          customer: {
            ...mockCustomerDataLinked.customer,
            id: 'cust-2',
            displayName: 'Khách Hàng Hai',
          },
        })
      })

      // 5. Verify new customer is loaded and API was called with conv-2
      await waitFor(() => {
        expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Khách Hàng Hai')
      })
      expect(getCustomerSpy).toHaveBeenCalledWith(1, 'conv-2')
    })

    it('shows error notice and "Thử lại" button when getCustomer fails without crashing', async () => {
      const getCustomerSpy = vi.spyOn(inboxApi, 'getCustomer')
        .mockRejectedValueOnce(new Error('Mạng không ổn định'))
        .mockResolvedValueOnce(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <CustomerPanel
            item={{ id: 'conv-fail', kind: 1 }}
            tags={mockTags}
          />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-panel-error')).toBeInTheDocument()
      })
      expect(screen.getByTestId('customer-panel-error')).toHaveTextContent('Mạng không ổn định')

      // Click "Thử lại"
      const retryBtn = screen.getByTestId('btn-retry-customer')
      fireEvent.click(retryBtn)

      await waitFor(() => {
        expect(screen.getByTestId('customer-display-name')).toHaveTextContent('Nguyễn Văn A (Hồ sơ)')
      })
      expect(getCustomerSpy).toHaveBeenCalledTimes(2)
    })
  })

  describe('AC e68ba436 (b) — Integration in InboxFeature renders customer-panel with real CustomerPanel', () => {
    it('renders real CustomerPanel inside customer-panel and links "Xem hồ sơ khách" only when linked', async () => {
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({
        items: [
          {
            id: 'conv-item-1',
            kind: 1,
            channelName: 'Page VNI',
            displayName: 'Nguyễn Văn A',
            snippet: 'Em muốn tư vấn khóa học',
            lastCustomerActivityAt: '2026-10-07T03:15:00Z',
            status: 1,
            assignedUserId: null,
            assignedTo: null,
            unreadCount: 0,
            canReply: true,
            tags: [],
          },
        ],
        total: 1,
      })

      vi.spyOn(inboxApi, 'getMessage').mockResolvedValue({
        kind: 1,
        conversation: {
          id: 'conv-item-1',
          channelName: 'Page VNI',
          participantName: 'Nguyễn Văn A',
          messages: [
            {
              id: 'm1',
              text: 'Em muốn tư vấn khóa học',
              isFromPage: false,
              sentAt: '2026-10-07T03:15:00Z',
            },
          ],
        },
        tags: [],
        replyEndpoint: '/api/PageMessage/conv-item-1/send',
      })

      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(mockCustomerDataLinked)

      render(
        <MemoryRouter>
          <InboxFeature />
        </MemoryRouter>,
      )

      // Check all 3 columns exist
      await waitFor(() => {
        expect(screen.getByTestId('conversation-list')).toBeInTheDocument()
        expect(screen.getByTestId('inbox-detail-pane')).toBeInTheDocument()
        expect(screen.getByTestId('customer-panel')).toBeInTheDocument()
      })

      // Verify real CustomerPanel is rendered inside customer-panel
      await waitFor(() => {
        expect(screen.getByTestId('customer-section-info')).toBeInTheDocument()
        expect(screen.getByTestId('customer-section-stats')).toBeInTheDocument()
      })

      // Verify InboxDetail has "Xem hồ sơ khách →" because customer is linked
      await waitFor(() => {
        expect(screen.getByTestId('btn-open-customer-profile')).toBeInTheDocument()
        expect(screen.queryByTestId('btn-view-customer-profile')).not.toBeInTheDocument()
      })
    })
  })
  describe('AC e2810e98 (i) — Race: response của hội thoại cũ không được ghi đè hội thoại mới', () => {
    const profileOf = (id, name) => ({
      ...mockCustomerDataLinked,
      customer: { ...mockCustomerDataLinked.customer, id, displayName: name },
    })
    const deferred = () => {
      let resolve, reject
      const promise = new Promise((res, rej) => { resolve = res; reject = rej })
      return { promise, resolve, reject }
    }
    const renderPanel = (id, onCustomerLoaded) => (
      <MemoryRouter>
        <CustomerPanel item={{ id, kind: 1 }} tags={mockTags} onCustomerLoaded={onCustomerLoaded} />
      </MemoryRouter>
    )

    it('A chậm, B nhanh: chỉ hiện KHÁCH B; onCustomerLoaded không nhận dữ liệu A', async () => {
      const a = deferred()
      const b = deferred()
      vi.spyOn(inboxApi, 'getCustomer').mockImplementation((kind, id) => (id === 'conv-A' ? a.promise : b.promise))
      const onLoaded = vi.fn()

      const { rerender } = render(renderPanel('conv-A', onLoaded))
      rerender(renderPanel('conv-B', onLoaded))

      await act(async () => { b.resolve(profileOf('cust-B', 'KHÁCH B')) })
      await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B'))

      await act(async () => { a.resolve(profileOf('cust-A', 'KHÁCH A')) })

      expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B')
      expect(screen.queryByText('KHÁCH A')).not.toBeInTheDocument()
      expect(onLoaded).toHaveBeenCalledTimes(1)
      expect(onLoaded.mock.calls[0][0].customer.id).toBe('cust-B')
    })

    it('A reject sau khi đã chuyển sang B: không hiện lỗi của A, B vẫn hiển thị', async () => {
      const a = deferred()
      const b = deferred()
      vi.spyOn(inboxApi, 'getCustomer').mockImplementation((kind, id) => (id === 'conv-A' ? a.promise : b.promise))

      const { rerender } = render(renderPanel('conv-A'))
      rerender(renderPanel('conv-B'))

      await act(async () => { b.resolve(profileOf('cust-B', 'KHÁCH B')) })
      await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B'))

      await act(async () => { a.reject(new Error('LỖI CỦA A')) })

      expect(screen.queryByTestId('customer-panel-error')).not.toBeInTheDocument()
      expect(screen.queryByText(/LỖI CỦA A/)).not.toBeInTheDocument()
      expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B')
    })

    it('InboxFeature: linkedCustomerId của InboxDetail không nhận id của hội thoại cũ', async () => {
      const mkItem = (id) => ({
        id, kind: 1, displayName: id, snippet: id, channelName: 'Page',
        lastCustomerActivityAt: '2026-10-07T03:15:00Z', status: 1, canReply: true, tags: [],
      })
      vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [mkItem('conv-A'), mkItem('conv-B')], total: 2 })
      vi.spyOn(inboxApi, 'getMessage').mockImplementation(async (kind, id) => ({
        kind: 1,
        conversation: { id, channelName: 'Page', participantName: id, messages: [] },
        tags: [],
        replyEndpoint: `/api/PageMessage/${id}/send`,
      }))
      const a = deferred()
      const b = deferred()
      vi.spyOn(inboxApi, 'getCustomer').mockImplementation((kind, id) => (id === 'conv-A' ? a.promise : b.promise))

      render(<MemoryRouter><InboxFeature /></MemoryRouter>)
      await waitFor(() => expect(screen.getByTestId('conv-item-conv-B')).toBeInTheDocument())
      fireEvent.click(screen.getByTestId('conv-item-conv-B'))

      await act(async () => { b.resolve(profileOf('cust-B', 'KHÁCH B')) })
      await waitFor(() => expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B'))
      await act(async () => { a.resolve(profileOf('cust-A', 'KHÁCH A')) })

      expect(screen.getByTestId('customer-display-name')).toHaveTextContent('KHÁCH B')
      expect(screen.queryByText('KHÁCH A')).not.toBeInTheDocument()
    })
  })
})
