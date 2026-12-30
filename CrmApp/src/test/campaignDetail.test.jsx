import React from 'react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import CampaignsFeature from '../features/campaigns/CampaignsFeature'

const detail = (extra) => ({ id: 'k1', name: 'Khai giảng', channelId: 'c1', accountName: 'Tuyển sinh 1', status: 'Active',
  template: 'Chào', fallbackName: 'bạn', hasImage: false, fromMinute: 480, toMinute: 1260, version: 7, creatorUserId: 'u1', creatorName: 'lan',
  signsWithCreator: false, retryable: 0, usedToday: 40, dayLimit: 150, counts: { Sent: 9, Waiting: 13, Failed: 1, Unknown: 1 },
  situation: { code: 'dang-gui' }, ...extra })
const rows = [
  { id: 'i1', conversationId: 'h1', name: 'Nhóm một', status: 'Waiting' },
  { id: 'i2', conversationId: 'h2', name: 'Nhóm hai', status: 'Unknown' },
  { id: 'i3', conversationId: null, name: null, status: 'Failed' },
]

describe('chiến dịch: màn chi tiết', () => {
  const adapter = crmApi.defaults.adapter
  let calls
  let current
  let handle

  const ok = (config, data) => Promise.resolve({ status: 200, data: { success: true, data }, headers: {}, config })
  const refuse = (config, reason) => Promise.reject(Object.assign(new Error('409'),
    { config, response: { status: 409, data: { success: false, data: { reason } }, headers: {}, config } }))
  const answer = (config) => {
    if (config.url.endsWith('/items/search')) return ok(config, { items: rows, total: 3, pageSize: 50 })
    if (config.url.endsWith('/setup')) return ok(config, { mode: 'On', accounts: [] })
    if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, structuredClone(current))
    return ok(config, [])
  }

  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    useAuthStore.getState().setAuth('t', { id: 'u1', userName: 'lan', roles: ['Admin'] })
    calls = []
    current = detail()
    handle = answer
    crmApi.defaults.adapter = (config) => {
      calls.push({ method: config.method, url: config.url, body: typeof config.data === 'string' ? JSON.parse(config.data) : config.data })
      return handle(config)
    }
  })
  afterEach(() => { cleanup(); vi.useRealTimers(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const wait = (ms) => act(async () => { await vi.advanceTimersByTimeAsync(ms) })
  const open = async () => {
    render(
      <MemoryRouter initialEntries={['/campaigns/k1']}>
        <Routes>
          <Route path="/campaigns/:id" element={<CampaignsFeature />} />
          <Route path="/campaigns/:id/edit" element={<CampaignsFeature />} />
        </Routes>
      </MemoryRouter>,
    )
    await wait(0)
  }
  const press = async (element) => { fireEvent.click(element); await wait(0) }
  const query = (name) => screen.queryByRole('button', { name })
  const button = (name) => screen.getByRole('button', { name })
  const posted = (suffix) => calls.filter((call) => call.method === 'post' && call.url.endsWith(suffix))

  it.each([
    ['Active', {}, ['Tạm dừng', 'Huỷ'], ['Tiếp tục', 'Sửa']],
    ['Paused', { pauseReason: 'nguoi-dung' }, ['Tiếp tục', 'Sửa', 'Huỷ'], ['Tạm dừng']],
    ['Done', { retryable: 1 }, ['Sửa', 'Gửi lại 1 tin không gửi được'], ['Tạm dừng', 'Tiếp tục', 'Huỷ']],
    ['Done', {}, [], ['Sửa', 'Huỷ']],
    ['Cancelled', {}, [], ['Tạm dừng', 'Tiếp tục', 'Sửa', 'Huỷ']],
  ])('trạng thái %s hiện đúng nút', async (status, extra, shown, hidden) => {
    current = detail({ status, ...extra })
    await open()
    shown.forEach((name) => expect(button(name)).toBeInTheDocument())
    hidden.forEach((name) => expect(query(name)).toBeNull())
  })

  it('Reviewer chỉ xem, vẫn mở được hội thoại', async () => {
    useAuthStore.getState().setAuth('t', { id: 'u2', userName: 'minh', roles: ['Reviewer'] })
    await open()
    ;['Tạm dừng', 'Huỷ', 'Bỏ Nhóm một'].forEach((name) => expect(query(name)).toBeNull())
    expect(screen.getAllByRole('link', { name: 'Mở hội thoại' })).toHaveLength(2)
  })

  it('dòng hiện đúng chữ; chỉ dòng đang chờ có nút Bỏ', async () => {
    await open()
    expect(screen.getByTestId('campaign-item-i2')).toHaveTextContent('Mở hội thoại để xác nhận hoặc gửi lại')
    expect(screen.getByTestId('campaign-item-i3')).toHaveTextContent('Khách đã xoá')
    expect(button('Bỏ Nhóm một')).toBeInTheDocument()
    expect(query('Bỏ Nhóm hai')).toBeNull()
  })

  it('gửi lại kèm version đang hiện; da-doi thì tải lại, không tự bấm lại', async () => {
    current = detail({ status: 'Done', retryable: 1 })
    handle = (config) => (config.url.endsWith('/retry') ? refuse(config, 'da-doi') : answer(config))
    await open()
    const gets = () => calls.filter((call) => call.method === 'get' && call.url.endsWith('/k1')).length
    const before = gets()
    await press(button('Gửi lại 1 tin không gửi được'))
    expect(posted('/retry')).toHaveLength(1)
    expect(posted('/retry')[0].body).toEqual({ version: 7 })
    expect(gets()).toBeGreaterThan(before)
    expect(screen.getByText(/vừa được sửa ở nơi khác/)).toBeInTheDocument()
  })

  it('mat-anh khi gửi lại thì mở phần sửa kèm lý do', async () => {
    current = detail({ status: 'Done', retryable: 1 })
    handle = (config) => (config.url.endsWith('/retry') ? refuse(config, 'mat-anh') : answer(config))
    await open()
    await press(button('Gửi lại 1 tin không gửi được'))
    expect(screen.getByLabelText('Mẫu')).toBeInTheDocument()
    expect(screen.getByText(/Ảnh đã bị xoá/)).toBeInTheDocument()
  })

  it('người khác ký tên thì hỏi lại trước khi Tiếp tục', async () => {
    current = detail({ status: 'Paused', pauseReason: 'nguoi-dung', signsWithCreator: true, creatorUserId: 'u9', creatorName: 'mai' })
    await open()
    await press(button('Tiếp tục'))
    expect(screen.getByRole('dialog')).toHaveTextContent('Tin vẫn ký tên mai.')
    expect(posted('/resume')).toHaveLength(0)
    await press(button('Vẫn gửi'))
    expect(posted('/resume')[0].body).toEqual({ version: 7 })
  })

  it('nhận ra người tạo bằng mã, không bằng tên', async () => {
    current = detail({ status: 'Paused', pauseReason: 'nguoi-dung', signsWithCreator: true, creatorUserId: 'u1', creatorName: 'Tên đã đổi' })
    await open()
    await press(button('Tiếp tục'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(posted('/resume')).toHaveLength(1)
  })

  it('bộ lọc gọi máy chủ đúng tham số', async () => {
    await open()
    await press(button('Chưa rõ'))
    expect(posted('/items/search').at(-1).body).toEqual({ filter: 'Unknown', q: '', page: 1 })
  })

  it('phản hồi cũ không đè phản hồi mới; mất mạng thì giữ số cũ', async () => {
    const held = []
    let hold = false
    handle = (config) => {
      if (hold && config.method === 'get' && config.url.endsWith('/k1')) {
        return new Promise((resolve, reject) => held.push({ config, resolve, reject }))
      }
      return answer(config)
    }
    await open()
    hold = true
    await wait(5000)
    await wait(5000)
    expect(held).toHaveLength(2)
    const reply = ({ config, resolve }, sent) => resolve({ status: 200, headers: {}, config,
      data: { success: true, data: detail({ counts: { Sent: sent } }) } })
    await act(async () => { reply(held[1], 20) })
    await wait(0)
    await act(async () => { reply(held[0], 11) })
    await wait(0)
    expect(screen.getByTestId('campaign-counts')).toHaveTextContent('Đã gửi 20')

    handle = () => Promise.reject(new Error('Network Error'))
    await wait(5000)
    expect(screen.getByTestId('campaign-counts')).toHaveTextContent('Đã gửi 20')
    expect(screen.getByText(/Đang hiện số cũ/)).toBeInTheDocument()
  })
})
