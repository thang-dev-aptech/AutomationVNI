import React from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxDetail from '../features/inbox/components/InboxDetail'
import crmApi from '../api/crmApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

const member = (userId, displayName) => ({ userId, displayName, source: 'tin-nhan', lastSeenAt: '2026-12-23T03:00:00Z' })
const page = (members, extra = {}) => ({
  data: { data: { locked: null, total: null, listed: members.length, matched: members.length, index: 1, size: 100, members, ...extra } },
})
let get

beforeEach(() => {
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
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
  expect(get).toHaveBeenCalledWith('/CrmInbox/message/g1/zalo-members', { params: { search: undefined, index: 1 } })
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

it('xem thêm nối trang sau và bỏ người trùng', async () => {
  get.mockResolvedValueOnce(page([member('1', 'An'), member('2', 'Bình')], { listed: 3, matched: 3, size: 2 }))
    .mockResolvedValueOnce(page([member('2', 'Bình'), member('3', 'Chi')], { listed: 3, matched: 3, size: 2, index: 2 }))
  show()
  open()
  fireEvent.click(await screen.findByRole('button', { name: 'Xem thêm' }))
  expect(await screen.findByText('Chi')).toBeInTheDocument()
  expect(screen.getAllByText('Bình')).toHaveLength(1)
  expect(screen.queryByRole('button', { name: 'Xem thêm' })).toBeNull()
})

it('có người nhắn chen giữa hai lần tải thì vẫn lấy đủ', async () => {
  const at = (minute) => `2026-12-23T03:${minute}:00Z`
  const row = (id, name, minute) => ({ ...member(id, name), lastSeenAt: at(minute) })
  const counts = { listed: 3, matched: 3, size: 2 }
  get.mockResolvedValueOnce(page([row('1', 'An', 30), row('2', 'Bình', 20)], counts))
    // Chi vừa nhắn nên lên đầu; trang hai chỉ còn trả lại Bình.
    .mockResolvedValueOnce(page([row('2', 'Bình', 20)], { ...counts, index: 2 }))
    .mockResolvedValueOnce(page([row('3', 'Chi', 40), row('1', 'An', 30)], counts))
  show()
  open()
  fireEvent.click(await screen.findByRole('button', { name: 'Xem thêm' }))
  await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
  fireEvent.click(await screen.findByRole('button', { name: 'Xem thêm' }))
  await screen.findByText('Chi')
  expect(screen.getAllByRole('listitem').map((li) => li.querySelector('strong').textContent)).toEqual(['Chi', 'An', 'Bình'])
  expect(screen.queryByRole('button', { name: 'Xem thêm' })).toBeNull()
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
