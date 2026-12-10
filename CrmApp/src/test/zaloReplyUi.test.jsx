import React from 'react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { CustomerPanel } from '../features/inbox/components/CustomerPanel'
import { canReplyTo } from '../features/inbox/components/inboxDetailHelpers'
import { isZaloConversation, isZaloGroup, zaloReplyNotice } from '../features/inbox/components/zaloReply'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const item = { id: 'z1', kind: 1, platform: 6, displayName: 'Khách' }
const deadline = '2026-12-15T10:00:00Z'
const conv = (policy = { state: 'Allowed' }, extra = {}) => ({ canReply: true, isReplyWindowOpen: true, conversationKind: 0, replyWindowClosesAt: deadline, messages: [], replyPolicy: policy, ...extra })
const reasons = ['ZaloOaDisabled', 'ReconnectRequired', 'ReplyWindowClosed', 'DirectInteractionUnverified', 'ConversationTypeUnknown', 'GmfOaNotGroupLeader', 'GmfSendPermissionMissing']
const showDetail = (conversation, props = {}, target = item) => render(<MemoryRouter><InboxDetail item={target} detail={{ conversation }} canCare isReadOnly={false} {...props} /></MemoryRouter>)

beforeEach(() => {
  vi.restoreAllMocks()
  useAuthStore.getState().setAuth('token', { id: 'u', roles: ['Reviewer'] })
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
})

describe('Zalo reply policy', () => {
  it('nhận diện theo platform hoặc policy và enum nhóm', () => {
    expect(isZaloConversation(item, null)).toBe(true)
    expect(isZaloConversation({}, conv())).toBe(true)
    expect(isZaloConversation({}, {})).toBe(false)
    expect(isZaloGroup({ conversationKind: 1 })).toBe(true)
    expect(isZaloGroup({ conversationKind: '1' })).toBe(false)
  })
  it.each(reasons)('khoá theo lý do %s', reasonCode => {
    const value = conv({ state: 'Blocked', reasonCode, deliveryState: 'Sending', directFeeWarning: true })
    expect(zaloReplyNotice(value)).toMatchObject({ tone: 'danger' })
    expect(zaloReplyNotice(value).text).not.toBe('Hiện chưa gửi được tin cho khách này.')
    expect(canReplyTo(item, { conversation: value }, false)).toBe(false)
    showDetail(value)
    expect(screen.getByTestId('zalo-reply-notice')).toHaveTextContent(zaloReplyNotice(value).text)
    expect(screen.getByTestId('reply-input')).toHaveAttribute('placeholder', 'Chưa thể gửi tin cho khách này')
  })
  it('khoá an toàn khi policy thiếu hoặc lạ', () => {
    for (const policy of [null, { state: 'Unknown', reasonCode: 'ReplyWindowClosed' }, { state: 'Blocked', reasonCode: 'Other' }]) {
      expect(zaloReplyNotice(conv(policy)).text).toBe('Hiện chưa gửi được tin cho khách này.')
      expect(canReplyTo(item, { conversation: conv(policy) }, false)).toBe(false)
    }
  })
  it('ưu tiên đang gửi, chưa chắc, phí, nhóm và hạn', () => {
    expect(zaloReplyNotice(conv({ state: 'DeliveryUncertain', deliveryState: 'Sending', directFeeWarning: true })).title).toBe('Đang gửi tin trước…')
    expect(zaloReplyNotice(conv({ state: 'DeliveryUncertain', directFeeWarning: true })).text).toContain('kiểm tra trên Zalo')
    expect(zaloReplyNotice(conv({ state: 'Allowed', deliveryState: 'Uncertain' })).tone).toBe('warning')
    expect(zaloReplyNotice(conv({ state: 'Allowed', directFeeWarning: true })).title).toContain('tính phí')
    expect(zaloReplyNotice(conv({ state: 'CheckOnSend' }, { conversationKind: 1 })).text).toContain('mọi thành viên')
    expect(zaloReplyNotice(conv()).text).toContain('Trả lời được đến')
    expect(zaloReplyNotice(conv({ state: 'Allowed' }, { replyWindowClosesAt: null }))).toBeNull()
  })
  it('chỉ mở gửi với các trạng thái cho phép và không đang gửi', () => {
    for (const state of ['Allowed', 'CheckOnSend', 'DeliveryUncertain']) expect(canReplyTo(item, { conversation: conv({ state }) }, false)).toBe(true)
    expect(canReplyTo(item, { conversation: conv({ state: 'Allowed', deliveryState: 'Sending' }) }, false)).toBe(false)
    expect(canReplyTo(item, { conversation: conv({ state: 'Allowed' }, { canReply: false }) }, false)).toBe(false)
    expect(canReplyTo(item, { conversation: conv() }, true)).toBe(false)
  })
})

describe('Giao diện hội thoại', () => {
  it('Direct còn hạn, không có hẹn giờ hay banner mẫu', () => {
    showDetail(conv(), { mockMessaging: true })
    expect(screen.getByTestId('zalo-reply-notice')).toHaveTextContent('Hạn trả lời: đến')
    expect(screen.getByTestId('zalo-reply-notice').querySelector('p')).toBeNull()
    expect(screen.getByTestId('reply-input')).toHaveAttribute('placeholder', 'Nhập nội dung trả lời khách trên Zalo...')
    expect(screen.queryByTestId('btn-schedule-send')).not.toBeInTheDocument()
    expect(screen.queryByTestId('mock-messaging-banner')).not.toBeInTheDocument()
    expect(scheduledMessageApi.listByConversation).not.toHaveBeenCalled()
  })
  it('thông báo hạn có tiêu đề và thời gian trên cùng dòng', () => {
    showDetail(conv({ state: 'Allowed' }, { replyWindowClosesAt: '2026-12-15T03:00:00Z' }))
    const notice = screen.getByTestId('zalo-reply-notice')
    expect(notice).toHaveTextContent('Hạn trả lời: đến 10:00 15/12/2026')
    expect(notice).toHaveAttribute('data-tone', 'info')
    expect(notice.querySelector('p')).toBeNull()
  })
  it('Direct không hiện tên người gửi nhóm', () => {
    showDetail(conv({ state: 'Allowed' }, { messages: [{ id: 'd', text: 'Xin chào', senderName: 'Lan', isFromPage: false }] }))
    expect(screen.getByTestId('msg-bubble-d').querySelector('.crm-msg-sender')).toBeNull()
  })
  it('đang tải không hiện thông báo', () => {
    showDetail(conv(), { loading: true })
    expect(screen.queryByTestId('zalo-reply-notice')).not.toBeInTheDocument()
    expect(screen.getByTestId('reply-input')).toHaveAttribute('placeholder', 'Đang tải thông tin hội thoại...')
  })
  it('nhóm hiện tên người gửi và tên dự phòng, không hiện cho trang', () => {
    showDetail(conv({ state: 'CheckOnSend' }, { conversationKind: 1, messages: [{ id: 'a', text: 'A', senderName: 'Lan', isFromPage: false }, { id: 'b', text: 'B', senderName: ' ', isFromPage: false }, { id: 'c', text: 'C', senderName: 'Trang', isFromPage: true }] }))
    expect(screen.getByText('Nhóm Zalo', { selector: '.crm-badge' })).toBeInTheDocument()
    expect(screen.getByTestId('zalo-reply-notice')).toHaveTextContent('Nhóm Zalo: mọi thành viên đều thấy tin này')
    expect(screen.getByTestId('zalo-reply-notice').querySelector('p')).toBeNull()
    expect(screen.getByTestId('reply-input')).toHaveAttribute('placeholder', 'Nhập nội dung gửi vào nhóm Zalo...')
    expect(within(screen.getByTestId('msg-bubble-a')).getByText('Lan')).toHaveClass('crm-msg-sender')
    expect(within(screen.getByTestId('msg-bubble-b')).getByText('Thành viên nhóm')).toBeInTheDocument()
    expect(within(screen.getByTestId('msg-bubble-c')).queryByText('Trang')).not.toBeInTheDocument()
  })
  it('Facebook giữ thông báo 24 giờ và nút hẹn giờ', () => {
    showDetail({ canReply: false, isReplyWindowOpen: false, messages: [] }, {}, { ...item, platform: 1 })
    expect(screen.getByTestId('reply-locked-24h')).toHaveTextContent('24 giờ')
    expect(screen.getByTestId('btn-schedule-send')).toBeInTheDocument()
  })
})

describe('Hạn trả lời trong hồ sơ', () => {
  it.each([
    [{ state: 'CheckOnSend' }, null, 'Không giới hạn', false],
    [{ state: 'Allowed' }, null, 'Không giới hạn', false],
    [{ state: 'Allowed' }, deadline, 'Còn hạn', true],
    [{ state: 'Blocked', reasonCode: 'ReplyWindowClosed' }, deadline, 'Hết hạn', false],
    [{ state: 'Blocked', reasonCode: 'ReconnectRequired' }, deadline, 'Chưa gửi được', false],
  ])('hiện đúng nhãn theo policy %#', async (replyPolicy, replyWindowClosesAt, label, showDeadline) => {
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue({ participant: { platform: 6, displayName: 'Khách' }, stats: { replyWindowClosesAt }, replyPolicy })
    render(<MemoryRouter><CustomerPanel item={item} /></MemoryRouter>)
    const block = await screen.findByTestId('reply-window-block')
    expect(block).toHaveTextContent('Hạn trả lời:')
    expect(block).toHaveTextContent(label)
    expect(block).not.toHaveTextContent('24h')
    expect(Boolean(within(block).queryByText(/Hạn chót:/))).toBe(showDeadline)
  })
})
