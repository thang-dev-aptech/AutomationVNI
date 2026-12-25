import React from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { inboxApi } from '../features/inbox/api/inboxApi'
import crmApi from '../api/crmApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const member = (userId, displayName) => ({ userId, displayName, source: 'tin-nhan', lastSeenAt: '2026-12-23T03:00:00Z' })
const page = (members, extra = {}) => ({
  data: { data: { locked: null, total: null, listed: members.length, matched: members.length, hasMore: false, members, ...extra } },
})
let get

beforeEach(() => {
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  // Ô soạn hỏi trạng thái gửi qua cùng crmApi.get: chặn để không ăn mất câu trả lời giả của danh sách thành viên.
  vi.spyOn(inboxApi, 'zaloSendState').mockRejectedValue(new Error('chưa bật'))
  get = vi.spyOn(crmApi, 'get')
  // jsdom chưa có showModal/close của <dialog>.
  HTMLDialogElement.prototype.showModal = function showModal() { this.open = true }
  HTMLDialogElement.prototype.close = function close() { this.open = false; this.dispatchEvent(new Event('close')) }
})
afterEach(() => {
  vi.restoreAllMocks()
  delete HTMLDialogElement.prototype.showModal
  delete HTMLDialogElement.prototype.close
})

const show = ({ kind = 1, reasonCode = 'ZaloPersonalReplyInZalo' } = {}) => {
  useAuthStore.getState().setAuth('t', { id: 'u', roles: ['Reviewer'] })
  const zalo = { platform: 6, conversationKind: kind, replyPolicy: { canReply: false, reasonCode } }
  return render(
    <MemoryRouter>
      <InboxDetail
        item={{ id: 'g1', kind: 1, displayName: 'Nhóm lớp', ...zalo }}
        detail={{ conversation: { id: 'g1', messages: [], ...zalo } }}
      />
    </MemoryRouter>,
  )
}
const open = () => fireEvent.click(screen.getByRole('button', { name: 'Thành viên' }))

it('chỉ nhóm Zalo cá nhân mới có nút Thành viên', () => {
  const { unmount } = show({ kind: 0 })
  expect(screen.queryByRole('button', { name: 'Thành viên' })).toBeNull()
  unmount()
  show({ reasonCode: 'ZaloOaDisabled' })
  expect(screen.queryByRole('button', { name: 'Thành viên' })).toBeNull()
})

it('hiện từng người theo mã, không gọi số đã thấy là tổng thành viên', async () => {
  get.mockResolvedValue(page([member('1', 'Minh'), member('2', 'Minh'), member('3', null)]))
  show()
  open()
  expect(await screen.findAllByText('Minh')).toHaveLength(2)
  expect(screen.getByText('Chưa rõ tên')).toBeInTheDocument()
  expect(screen.getByRole('status')).toHaveTextContent('Đã thấy 3 người qua tin nhắn.')
  expect(get).toHaveBeenCalledWith('/CrmInbox/message/g1/zalo-members', { params: { search: undefined, take: 100 } })
  fireEvent.click(screen.getByRole('button', { name: 'Đóng' }))
  expect(screen.queryByTestId('zalo-members')).toBeNull()
})

it('nhóm chưa có ai nhắn thì báo trống; lỗi thì cho thử lại', async () => {
  get.mockRejectedValueOnce(new Error('mạng')).mockResolvedValue(page([]))
  show()
  open()
  expect(await screen.findByRole('alert')).toHaveTextContent('Không tải được danh sách thành viên.')
  fireEvent.click(screen.getByRole('button', { name: 'Thử lại' }))
  expect(await screen.findByText('Chưa có ai nhắn trong nhóm này.')).toBeInTheDocument()
  expect(screen.queryByRole('alert')).toBeNull()
})

it('xem thêm thay bằng danh sách mới, không giữ người không còn khớp', async () => {
  get.mockResolvedValueOnce(page([member('1', 'An'), member('2', 'An Bình')], { listed: 3, matched: 3, hasMore: true }))
    // Giữa hai lần tải: người 2 đổi tên nên hết khớp, người 3 vẫn khớp.
    .mockResolvedValueOnce(page([member('1', 'An'), member('3', 'An Chi')], { listed: 3, matched: 2 }))
  show()
  open()
  fireEvent.click(await screen.findByRole('button', { name: 'Xem thêm' }))
  await screen.findByText('An Chi')
  expect(get).toHaveBeenLastCalledWith('/CrmInbox/message/g1/zalo-members', { params: { search: undefined, take: 200 } })
  expect(screen.getAllByRole('listitem').map((li) => li.querySelector('strong').textContent)).toEqual(['An', 'An Chi'])
  expect(screen.queryByRole('button', { name: 'Xem thêm' })).toBeNull()
})

it('tìm bị lỗi thì không để kết quả của lần tìm trước dưới từ khoá mới', async () => {
  get.mockResolvedValueOnce(page([member('1', 'An')])).mockRejectedValueOnce(new Error('mạng'))
  show()
  open()
  await screen.findByText('An')
  fireEvent.change(screen.getByRole('searchbox', { name: 'Tìm thành viên theo tên' }), { target: { value: 'Bình' } })
  await screen.findByRole('alert')
  expect(screen.queryByText('An')).toBeNull()
})

it('kết quả tìm cũ về muộn không đè kết quả mới', async () => {
  const waiting = {}
  get.mockImplementation((url, { params }) => new Promise((resolve) => { waiting[params.search ?? ''] = resolve }))
  show()
  open()
  await act(async () => waiting[''](page([member('1', 'An')])))
  const box = screen.getByRole('searchbox', { name: 'Tìm thành viên theo tên' })
  fireEvent.change(box, { target: { value: 'b' } })
  await waitFor(() => expect(waiting.b).toBeTypeOf('function'))
  fireEvent.change(box, { target: { value: 'bi' } })
  await waitFor(() => expect(waiting.bi).toBeTypeOf('function'))
  await act(async () => waiting.bi(page([member('2', 'Bình')])))
  await act(async () => waiting.b(page([member('9', 'Kết quả cũ')])))
  expect(screen.getByText('Bình')).toBeInTheDocument()
  expect(screen.queryByText('Kết quả cũ')).toBeNull()
  expect(screen.getByRole('status')).toHaveTextContent('Tìm thấy 1 người.')
})
