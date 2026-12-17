import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import crmApi from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'

const replies = [
  { id: '1', title: 'Lời mở đầu', shortcut: 'chao', content: 'Xin chào!' },
  { id: '2', title: 'Chào học viên', shortcut: 'hoc_vien', content: 'Chào {ten_khach}!\n{ten_nhan_vien} từ {ten_trang}.' },
  { id: '3', title: 'Đã ghi nhận', shortcut: 'ghi_nhan', content: 'Đã ghi nhận.' },
]

async function openComposer(kind) {
  const item = { id: 'item', kind, status: 1, tags: [], displayName: 'Tên từ danh sách', channelName: 'Kênh danh sách' }
  const detail = kind === 1
    ? { kind, conversation: { participantName: 'An', channelName: 'Messenger VNI', canReply: true, messages: [] } }
    : { kind, thread: { authorName: 'Bình', channelName: 'Trang VNI', capabilities: { canReply: true }, replies: [] } }
  vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [item], total: 1 })
  vi.spyOn(inboxApi, kind === 1 ? 'getMessage' : 'getComment').mockResolvedValue(detail)
  render(<MemoryRouter><InboxFeature /></MemoryRouter>)
  const row = await screen.findByTestId('conv-item-item')
  await act(async () => { fireEvent.click(row) })
  const editor = screen.getByLabelText('Nội dung phản hồi')
  expect(editor).toBeEnabled()
  editor.focus()
  return editor
}

function typeDraft(editor, value) {
  fireEvent.change(editor, { target: { value, selectionStart: value.length, selectionEnd: value.length } })
}

function press(editor, key) {
  fireEvent.keyDown(editor, { key })
}

describe('Tin nhắn nhanh trong ô soạn tin', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('token', { id: 'agent', displayName: 'Lan', roles: ['Reviewer'] })
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null)
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'mockStatus').mockResolvedValue(false)
    vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
    vi.spyOn(inboxApi, 'replyComment').mockResolvedValue({})
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
    vi.spyOn(crmApi, 'get').mockResolvedValue({ data: { success: true, data: replies } })
  })

  afterEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().clearAuth()
  })

  it.each([
    [1, 'An', 'Messenger VNI'],
    [2, 'Bình', 'Trang VNI'],
  ])('lọc shortcut và tiêu đề, dùng phím để chèn nháp cho hội thoại kind %i', async (kind, name, channel) => {
    const editor = await openComposer(kind)
    typeDraft(editor, 'Dạ, /')
    typeDraft(editor, 'Dạ, /ch')
    await screen.findByRole('option', { name: /Lời mở đầu/ })
    expect(screen.getByRole('option', { name: /Chào học viên/ })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: /Đã ghi nhận/ })).not.toBeInTheDocument()
    expect(crmApi.get).toHaveBeenCalledWith('/CrmQuickReply')
    typeDraft(editor, 'Dạ, /CHAO')
    expect(screen.getByRole('option', { name: /Chào học viên/ })).toBeInTheDocument()

    press(editor, 'ArrowDown')
    expect(screen.getByRole('option', { name: /Chào học viên/, selected: true })).toBeInTheDocument()
    press(editor, 'ArrowUp')
    press(editor, 'ArrowDown')
    press(editor, 'Enter')
    expect(editor).toHaveValue(`Dạ, Chào ${name}!\nLan từ ${channel}.`)
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    expect(editor).toHaveFocus()
    expect(inboxApi.sendMessage).not.toHaveBeenCalled()
    expect(inboxApi.replyComment).not.toHaveBeenCalled()

    typeDraft(editor, editor.value + ' Thông tin bổ sung.')
    expect(editor.value).toMatch(/Thông tin bổ sung\.$/)
    expect(inboxApi.sendMessage).not.toHaveBeenCalled()
    expect(inboxApi.replyComment).not.toHaveBeenCalled()
  })

  it('Esc giữ nguyên nháp, Enter đang xác nhận IME không chèn, nút mở được danh sách', async () => {
    const editor = await openComposer(2)
    typeDraft(editor, '/CH')
    await screen.findByRole('option', { name: /Chào học viên/ })
    fireEvent.keyDown(editor, { key: 'Enter', isComposing: true })
    expect(editor).toHaveValue('/CH')
    expect(screen.getByRole('listbox')).toBeInTheDocument()
    press(editor, 'Escape')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    expect(editor).toHaveValue('/CH')

    typeDraft(editor, 'A/B')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Tin nhắn nhanh' }))
    fireEvent.click(await screen.findByRole('option', { name: /Đã ghi nhận/ }))
    expect(editor).toHaveValue('A/BĐã ghi nhận.')
    expect(inboxApi.sendMessage).not.toHaveBeenCalled()
    expect(inboxApi.replyComment).not.toHaveBeenCalled()
  })
})
