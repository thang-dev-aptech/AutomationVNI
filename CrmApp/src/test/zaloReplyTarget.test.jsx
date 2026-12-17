import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { readFileSync } from 'node:fs'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { quickReplyApi } from '../api/quickReplyApi'
import { useAuthStore } from '../auth/authStore'

const item = { id: 'a', kind: 1, platform: 6, displayName: 'Lan' }
const customer = { id: 'm1', text: 'Tin gốc của khách', senderName: 'Lan', senderExternalId: '123', isFromPage: false }
const second = { id: 'm2', text: 'Tin khác', senderName: 'Bình', senderExternalId: '456', isFromPage: false }
const page = { id: 'm3', text: 'Tin trang', isFromPage: true }
const policy = (extra = {}) => ({ state: 'Allowed', deliveryState: null, ...extra })
const detail = (extra = {}) => ({ conversation: { canReply: true, participantName: 'Lan', messages: [customer, second, page], replyPolicy: policy(), ...extra } })
const tree = (props = {}) => <MemoryRouter><InboxDetail item={item} detail={detail()} canCare isReadOnly={false} {...props} /></MemoryRouter>
const type = text => fireEvent.change(screen.getByTestId('reply-input'), { target: { value: text } })
const submit = () => fireEvent.submit(screen.getByTestId('reply-form'))
const choose = (id = 'm1') => fireEvent.click(within(screen.getByTestId(`msg-bubble-${id}`).closest('.crm-thread-item')).getByRole('button', { name: /Trả lời tin của/ }))
const fail = (errorCode, status = 400, message = 'Lỗi từ máy chủ') => ({ response: { status, data: { errorCode, message } } })
const deferred = () => { let resolve, reject; const promise = new Promise((r, j) => { resolve = r; reject = j }); return { promise, resolve, reject } }
beforeEach(() => {
  useAuthStore.getState().setAuth('token', { id: 'u', roles: ['Reviewer'] })
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  vi.spyOn(quickReplyApi, 'list').mockResolvedValue([{ id: 'quick', title: 'Xin chào', shortcut: 'hi', content: 'Chào' }])
})
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals() })

describe('Chọn tin gốc Zalo', () => {
  it('chọn và thay, giữ chữ, focus và bỏ bằng nút', () => {
    render(tree()); type('đang gõ'); choose()
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Trả lời Lan')
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Tin gốc của khách')
    expect(screen.getByTestId('reply-input')).toHaveFocus()
    expect(screen.getByTestId('reply-input')).toHaveValue('đang gõ')
    expect(within(screen.getByTestId('msg-bubble-m3').closest('.crm-thread-item')).queryByRole('button', { name: /Trả lời tin/ })).toBeNull()
    choose('m2'); expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Tin khác')
    fireEvent.click(screen.getByRole('button', { name: 'Bỏ trả lời tin gốc' }))
    expect(screen.queryByTestId('zalo-reply-target')).toBeNull()
    expect(screen.getByTestId('reply-input')).toHaveValue('đang gõ')
    expect(screen.getByTestId('reply-input')).toHaveFocus()
  })
  it('nhóm ghi rõ nhắc tên', () => {
    render(tree({ detail: detail({ conversationKind: 1, replyPolicy: policy({ state: 'CheckOnSend' }) }) })); choose()
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Nhắc tên Lan')
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Nhóm Zalo chưa hỗ trợ trích dẫn, tin sẽ bắt đầu bằng @Lan')
  })
  it.each(['facebook', 'comment', 'viewer', 'blocked'])('không có nút với %s', mode => {
    const target = mode === 'facebook' ? { ...item, platform: 1 } : mode === 'comment' ? { ...item, kind: 2 } : item
    const value = mode === 'facebook' ? { conversation: { canReply: true, messages: [customer] } }
      : mode === 'comment' ? { thread: { message: 'Bình luận', capabilities: { canReply: true } } }
      : mode === 'blocked' ? detail({ canReply: false, replyPolicy: policy({ state: 'Blocked' }) }) : detail()
    render(tree({ item: target, detail: value, isReadOnly: mode === 'viewer' }))
    expect(screen.queryByRole('button', { name: /Trả lời tin của/ })).toBeNull()
  })
  it('Esc đóng mẫu nhanh trước, lần tiếp theo bỏ tin gốc', async () => {
    render(tree()); choose(); type('/')
    await screen.findByRole('listbox', { name: 'Mẫu tin nhắn nhanh' })
    fireEvent.keyDown(screen.getByTestId('reply-input'), { key: 'Escape' })
    expect(screen.queryByRole('listbox')).toBeNull(); expect(screen.getByTestId('zalo-reply-target')).toBeInTheDocument()
    fireEvent.keyDown(screen.getByTestId('reply-input'), { key: 'Escape' })
    expect(screen.queryByTestId('zalo-reply-target')).toBeNull(); expect(screen.getByTestId('reply-input')).toHaveValue('/')
  })
  it('CSS hỗ trợ hover, focus và cảm ứng với vùng bấm 32px', () => {
    const css = readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    expect(css).toMatch(/\.crm-message-reply\s*\{[^}]*flex:\s*0 0 32px[^}]*min-height:\s*32px/s)
    expect(css).toMatch(/\.crm-message-row:focus-within/); expect(css).toMatch(/@media\s*\(hover:\s*none\)/)
  })
})

describe('Gửi và đối chiếu tin gốc', () => {
  it('gửi ID, hai submit một nhịp, thành công bỏ khung', async () => {
    const pending = deferred(); const send = vi.fn(() => pending.promise)
    render(tree({ onSendReply: send })); choose(); type('Xin chào'); act(() => { submit(); submit() })
    expect(send).toHaveBeenCalledTimes(1)
    expect(send.mock.calls[0][2]).toEqual({ clientRequestId: expect.any(String), replyToMessageId: 'm1' })
    await act(async () => pending.resolve({})); expect(screen.queryByTestId('zalo-reply-target')).toBeNull()
    expect(screen.getByTestId('reply-input')).toHaveValue('')
  })
  it('lỗi tin gốc bỏ khung, giữ chữ và hiển thị thông báo ngắn', async () => {
    render(tree({ onSendReply: vi.fn().mockRejectedValue(fail('ZALO_REPLY_TARGET_INVALID', 400, 'chi tiết kỹ thuật')) }))
    choose(); type('nháp'); submit()
    expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Tin bạn muốn trả lời không còn hợp lệ. Hãy kiểm tra rồi gửi lại.')
    expect(screen.queryByTestId('zalo-reply-target')).toBeNull(); expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
  })
  it('lỗi khác giữ tin gốc và nội dung', async () => {
    render(tree({ onSendReply: vi.fn().mockRejectedValue(fail('OTHER')) })); choose(); type('nháp'); submit()
    await screen.findByTestId('zalo-send-error'); expect(screen.getByTestId('zalo-reply-target')).toBeInTheDocument()
    expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
  })
  it('snapshot xác nhận giữ tin gốc dù chọn lại sau khi mở', async () => {
    const send = vi.fn().mockResolvedValue({})
    render(tree({ detail: detail({ replyPolicy: policy({ directFeeWarning: true }) }), onSendReply: send }))
    choose(); type('nháp'); submit(); expect(screen.getByRole('dialog')).toBeInTheDocument()
    choose('m2'); fireEvent.click(screen.getByRole('button', { name: 'Đồng ý và gửi' }))
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1))
    expect(send.mock.calls[0][2]).toEqual({ clientRequestId: expect.any(String), replyToMessageId: 'm1', acknowledgeFee: true })
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Tin khác')
    expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
  })
  it('mất kết nối giữ ID nếu cùng tin gốc, đổi hoặc bỏ thì ID mới', async () => {
    const send = vi.fn().mockRejectedValue({})
    render(tree({ onSendReply: send })); choose(); type('nháp'); submit(); await screen.findByTestId('zalo-send-error')
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    expect(send.mock.calls[0][2].clientRequestId).toBe(send.mock.calls[1][2].clientRequestId)
    choose('m2'); submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(3))
    expect(send.mock.calls[2][2].clientRequestId).not.toBe(send.mock.calls[1][2].clientRequestId)
    fireEvent.click(screen.getByRole('button', { name: 'Bỏ trả lời tin gốc' })); submit()
    await waitFor(() => expect(send).toHaveBeenCalledTimes(4))
    expect(send.mock.calls[3][2].clientRequestId).not.toBe(send.mock.calls[2][2].clientRequestId)
    expect(send.mock.calls[3][2]).not.toHaveProperty('replyToMessageId')
  })
  it('đổi rồi chọn lại đúng tin cũ vẫn dùng ID cũ để không gửi trùng', async () => {
    const send = vi.fn().mockRejectedValue({})
    render(tree({ onSendReply: send })); choose(); type('nháp'); submit(); await screen.findByTestId('zalo-send-error')
    const first = send.mock.calls[0][2].clientRequestId
    choose('m2'); choose(); submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    expect(send.mock.calls[1][2].clientRequestId).toBe(first)
  })
  it('đổi tin gốc khi đang gửi và sau đó mất kết nối không mất nháp mới', async () => {
    const pending = deferred(); const send = vi.fn(() => pending.promise)
    render(tree({ onSendReply: send })); choose(); type('nháp'); submit(); choose('m2')
    await act(async () => pending.reject({}))
    expect(screen.getByTestId('zalo-reply-target')).toHaveTextContent('Tin khác')
    expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
    expect(screen.getByTestId('zalo-send-error')).toHaveTextContent('Mất kết nối')
  })
  it('đổi hội thoại bỏ tin gốc và nháp', () => {
    const view = render(tree()); choose(); type('nháp'); view.rerender(tree({ item: { ...item, id: 'new' } }))
    expect(screen.queryByTestId('zalo-reply-target')).toBeNull(); expect(screen.getByTestId('reply-input')).toHaveValue('')
  })
  it('nhóm để server kiểm tra giới hạn', async () => {
    const send = vi.fn().mockRejectedValue(fail('ZALO_INVALID_TEXT', 400, 'Nội dung phải có từ 1 đến 2.000 ký tự.'))
    render(tree({ detail: detail({ conversationKind: 1, replyPolicy: policy({ state: 'CheckOnSend' }) }), onSendReply: send }))
    choose(); type('x'.repeat(2001)); submit()
    expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Nội dung phải có từ 1 đến 2.000 ký tự.')
    expect(send).toHaveBeenCalledTimes(1); expect(screen.getByTestId('zalo-reply-target')).toBeInTheDocument()
  })
  it.each([true, false])('đối chiếu @tên chỉ khi đã chọn nhắc tên: %s', async mention => {
    const send = vi.fn().mockRejectedValue({})
    const group = { conversationKind: 1, replyPolicy: policy({ state: 'CheckOnSend' }) }
    const view = render(tree({ detail: detail(group), onSendReply: send }))
    if (mention) choose()
    type('nháp'); submit(); await screen.findByTestId('zalo-send-error')
    view.rerender(tree({ detail: detail({ ...group, messages: [customer, second, page, { id: 'new', isFromPage: true, text: '@Lan nháp' }] }), onSendReply: send }))
    if (mention) {
      await waitFor(() => expect(screen.getByTestId('reply-input')).toHaveValue(''))
      expect(screen.queryByTestId('zalo-reply-target')).toBeNull()
    } else { await act(async () => {}); expect(screen.getByTestId('reply-input')).toHaveValue('nháp') }
  })
  it('tin nhóm nhắc người khác không xoá nháp', async () => {
    const send = vi.fn().mockRejectedValue({}); const group = { conversationKind: 1, replyPolicy: policy({ state: 'CheckOnSend' }) }
    const view = render(tree({ detail: detail(group), onSendReply: send })); choose(); type('nháp'); submit(); await screen.findByTestId('zalo-send-error')
    view.rerender(tree({ detail: detail({ ...group, messages: [customer, { id: 'new', isFromPage: true, text: '@Bình nháp' }] }), onSendReply: send }))
    await act(async () => {}); expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
    expect(screen.getByTestId('zalo-reply-target')).toBeInTheDocument()
  })
  it('tin đã tới bỏ tin gốc nhưng giữ nháp đã sửa', async () => {
    const send = vi.fn().mockRejectedValue({}); const group = { conversationKind: 1, replyPolicy: policy({ state: 'CheckOnSend' }) }
    const view = render(tree({ detail: detail(group), onSendReply: send })); choose(); type('nháp'); submit(); await screen.findByTestId('zalo-send-error')
    type('nháp mới')
    view.rerender(tree({ detail: detail({ ...group, messages: [customer, { id: 'new', isFromPage: true, text: '@Lan nháp' }] }), onSendReply: send }))
    await waitFor(() => expect(screen.queryByTestId('zalo-reply-target')).toBeNull())
    expect(screen.getByTestId('reply-input')).toHaveValue('nháp mới')
  })
})
