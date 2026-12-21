import React from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, within } from '@testing-library/react'
import SettingsPage from '../modules/settings/SettingsPage'
import crmApi from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'

const endpoint = '/CrmQuickReply'
const chao = { id: '1', title: 'Chào khách', shortcut: 'chao', content: 'Chào {ten_khach}', sortOrder: 0 }
const camOn = { id: '2', title: 'Cảm ơn', shortcut: 'cam_on', content: 'Cảm ơn bạn', sortOrder: 1 }
const envelope = (data) => ({ data: { success: true, data } })

async function openSettings(role) {
  useAuthStore.getState().setAuth('token', { userName: 'Lan', roles: role ? [role] : [] })
  render(<SettingsPage />)
  await click('Tin nhắn nhanh')
  expect(screen.getByText(chao.title)).toBeVisible()
}

async function click(name) {
  const button = screen.getByRole('button', { name })
  await act(async () => { fireEvent.click(button) })
}

afterEach(() => {
  vi.restoreAllMocks()
  useAuthStore.getState().clearAuth()
})

describe('Cài đặt tin nhắn nhanh', () => {
  it('tải danh sách, xem trước và thêm mẫu qua đúng endpoint', async () => {
    let replies = [chao]
    const get = vi.spyOn(crmApi, 'get').mockImplementation(async () => envelope(replies))
    const post = vi.spyOn(crmApi, 'post').mockImplementation(async (_, request) => {
      replies = [...replies, { ...camOn, ...request }]
      return envelope(camOn)
    })
    await openSettings('ContentManager')
    expect(get).toHaveBeenCalledWith(endpoint)
    fireEvent.click(screen.getByText('Xem trước'))
    expect(screen.getByText(chao.content)).toBeVisible()

    await click('Thêm mẫu')
    fireEvent.change(screen.getByLabelText('Tiêu đề'), { target: { value: camOn.title } })
    fireEvent.change(screen.getByLabelText('Phím tắt'), { target: { value: camOn.shortcut } })
    fireEvent.change(screen.getByLabelText('Nội dung'), { target: { value: camOn.content } })
    await click('Lưu mẫu')
    expect(screen.getByText(camOn.title)).toBeVisible()
    expect(post).toHaveBeenCalledWith(endpoint, { title: camOn.title, shortcut: camOn.shortcut, content: camOn.content })
  })

  it('sửa mẫu qua đúng endpoint', async () => {
    let replies = [chao, camOn]
    vi.spyOn(crmApi, 'get').mockImplementation(async () => envelope(replies))
    const put = vi.spyOn(crmApi, 'put').mockImplementation(async (_, request) => {
      replies = [chao, { ...camOn, ...request }]
      return envelope(null)
    })
    await openSettings('Admin')
    await click('Sửa Cảm ơn')
    fireEvent.change(screen.getByLabelText('Tiêu đề'), { target: { value: 'Cảm ơn khách' } })
    await click('Lưu mẫu')
    expect(screen.getByText('Cảm ơn khách')).toBeVisible()
    expect(put).toHaveBeenCalledWith(endpoint + '/2', {
      title: 'Cảm ơn khách', shortcut: camOn.shortcut, content: camOn.content,
    })
  })

  it('sắp xếp và xoá mẫu qua đúng endpoint', async () => {
    let replies = [chao, camOn]
    vi.spyOn(crmApi, 'get').mockImplementation(async () => envelope(replies))
    const put = vi.spyOn(crmApi, 'put').mockImplementation(async (_, request) => {
      replies = request.ids.map((id) => replies.find((reply) => reply.id === id))
      return envelope(null)
    })
    const remove = vi.spyOn(crmApi, 'delete').mockImplementation(async () => {
      replies = [chao]
      return envelope(null)
    })
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    await openSettings('Admin')

    await click('Đưa Cảm ơn lên')
    const list = screen.getByRole('list')
    expect(within(list).getAllByRole('listitem')[0]).toHaveTextContent(camOn.title)
    expect(put).toHaveBeenCalledWith(endpoint + '/reorder', { ids: ['2', '1'] })

    confirm.mockReturnValueOnce(false)
    await click('Xoá Cảm ơn')
    expect(remove).not.toHaveBeenCalled()
    await click('Xoá Cảm ơn')
    expect(screen.queryByText(camOn.title)).not.toBeInTheDocument()
    expect(remove).toHaveBeenCalledWith(endpoint + '/2')
  })

  it.each(['Reviewer', null])('%s xem danh sách và xem trước nhưng không có nút ghi', async (role) => {
    const get = vi.spyOn(crmApi, 'get').mockResolvedValue(envelope([chao]))
    await openSettings(role)
    expect(get).toHaveBeenCalledWith(endpoint)
    const section = within(screen.getByRole('region', { name: 'Tin nhắn nhanh' }))
    expect(section.queryByRole('button')).not.toBeInTheDocument()
    fireEvent.click(section.getByText('Xem trước'))
    expect(section.getByText(chao.content)).toBeVisible()
  })
})
