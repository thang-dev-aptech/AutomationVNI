import React from 'react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import CampaignsFeature from '../features/campaigns/CampaignsFeature'
import { itemStatusText, refusalText, situationText } from '../features/campaigns/campaignText'

const setup = (mode = 'On') => ({ mode, accounts: [{ channelId: 'c1', name: 'Tuyển sinh 1', enabled: true }] })
const detail = (extra) => ({ id: 'k1', name: 'Khai giảng', channelId: 'c1', accountName: 'Tuyển sinh 1', status: 'Draft',
  template: 'Chào {ten_khach}', fallbackName: 'bạn', hasImage: false, fromMinute: 480, toMinute: 1260, version: 1,
  counts: { Waiting: 60 }, estimate: { days: 1, reachable: 60 }, ...extra })
const row = (n) => ({ id: `i${n}`, conversationId: `h${n}`, name: `Khách ${n}`, isGroup: false, status: 'Waiting', text: `Chào Khách ${n}` })

describe('chiến dịch: tạo và xem trước', () => {
  const adapter = crmApi.defaults.adapter
  let calls
  let mode
  let handle

  const ok = (config, data) => Promise.resolve({ status: 200, data: { success: true, data }, headers: {}, config })
  const refuse = (config, reason, details) => Promise.reject(Object.assign(new Error('409'),
    { config, response: { status: 409, data: { success: false, errorCode: 'ZALO_CAMPAIGN_REFUSED', data: { reason, details } }, headers: {}, config } }))

  const answer = (config, body) => {
    const path = config.url.replace('/zalo-personal/campaigns', '')
    if (path === '/setup') return ok(config, setup(mode))
    if (path === '/recipients/search') return ok(config, [{ conversationId: 'g1', name: 'Nhóm một' }])
    if (path === '/recipients/tags') return ok(config, [])
    if (path.endsWith('/items/search')) {
      if (body.filter === 'Excluded') return ok(config, { items: [], total: 0, pageSize: 50 })
      return ok(config, { items: body.page === 2 ? [row(51)] : [row(1), row(2)], total: 60, pageSize: 50 })
    }
    if (config.method === 'get' && path === '/k1') return ok(config, detail())
    if (config.method === 'post' && path === '') return ok(config, 'k1')
    return ok(config, [])
  }

  beforeEach(() => {
    localStorage.clear()
    useAuthStore.getState().setAuth('t', { id: 'u1', displayName: 'Lan', roles: ['ContentManager'] })
    calls = []
    mode = 'On'
    handle = answer
    crmApi.defaults.adapter = (config) => {
      let body = config.data
      if (body instanceof FormData) body = JSON.parse(body.get('data'))
      else if (typeof body === 'string') body = JSON.parse(body)
      calls.push({ method: config.method, url: config.url, body })
      return handle(config, body)
    }
  })
  afterEach(() => { cleanup(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const open = (path = '/campaigns/new') => render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route path="/campaigns" element={<CampaignsFeature />} />
        <Route path="/campaigns/new" element={<CampaignsFeature />} />
        <Route path="/campaigns/:id" element={<CampaignsFeature />} />
      </Routes>
    </MemoryRouter>,
  )
  const posted = (suffix) => calls.filter((call) => call.method === 'post' && call.url === `/zalo-personal/campaigns${suffix}`)
  const button = (name) => screen.getByRole('button', { name })
  const fill = async () => {
    fireEvent.click(await screen.findByRole('checkbox', { name: /Nhóm một/ }))
    fireEvent.change(screen.getByLabelText('Tên'), { target: { value: 'Khai giảng' } })
    fireEvent.change(screen.getByLabelText('Mẫu'), { target: { value: 'Chào {ten_khach}' } })
  }
  const preview = async () => {
    await fill()
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
  }

  it('tạo rồi xem trước gửi đúng dữ liệu; 08:00 giờ Việt Nam gửi lên là 01:00Z', async () => {
    open()
    await fill()
    fireEvent.click(screen.getByRole('radio', { name: 'Lúc' }))
    fireEvent.change(screen.getByLabelText('Giờ bắt đầu (giờ Việt Nam)'), { target: { value: '2027-02-06T08:00' } })
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(posted('')[0].body).toMatchObject({ channelId: 'c1', name: 'Khai giảng', template: 'Chào {ten_khach}',
      fallbackName: 'bạn', groupIds: ['g1'], directIds: [], tagIds: [], startAt: '2027-02-06T01:00:00.000Z',
      fromMinute: 480, toMinute: 1260, stopAfter: null, keepImage: false, version: null })
    expect(posted('')[0].body.requestId).toBeTruthy()
  })

  it('xem trước lần hai gửi PUT kèm version', async () => {
    open()
    await preview()
    fireEvent.click(button('Quay lại sửa'))
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    const put = calls.find((call) => call.method === 'put')
    expect(put.url).toBe('/zalo-personal/campaigns/k1')
    expect(put.body.version).toBe(1)
    expect(posted('')).toHaveLength(1)
  })

  it('sai-bien hiện đúng chữ sai', async () => {
    handle = (config, body) => (config.method === 'post' && config.url === '/zalo-personal/campaigns'
      ? refuse(config, 'sai-bien', ['{ten_khachh}']) : answer(config, body))
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('{ten_khachh}')
  })

  it('Bắt đầu khoá khi chưa tích ô đồng ý', async () => {
    open()
    await preview()
    expect(button('Bắt đầu')).toBeDisabled()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Tôi đã đọc và đồng ý gửi' }))
    expect(button('Bắt đầu')).toBeEnabled()
  })

  it('bỏ chọn ở trang 1, sang trang 2 rồi bắt đầu thì skipItemIds có dòng đó', async () => {
    open()
    await preview()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Khách 2' }))
    fireEvent.click(button('Trang sau'))
    await screen.findByText('Chào Khách 51')
    fireEvent.click(screen.getByRole('checkbox', { name: 'Tôi đã đọc và đồng ý gửi' }))
    fireEvent.click(button('Bắt đầu'))
    await waitFor(() => expect(posted('/k1/start')).toHaveLength(1))
    expect(posted('/k1/start')[0].body).toEqual({ version: 1, skipItemIds: ['i2'] })
  })

  it('can-xem-lai tải lại bản xem trước và bỏ dấu tích', async () => {
    handle = (config, body) => (config.url.endsWith('/start') ? refuse(config, 'can-xem-lai') : answer(config, body))
    open()
    await preview()
    const agree = () => screen.getByRole('checkbox', { name: 'Tôi đã đọc và đồng ý gửi' })
    fireEvent.click(agree())
    fireEvent.click(button('Bắt đầu'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Bản nháp đã đổi')
    await screen.findByText('Chào Khách 1')
    expect(agree()).not.toBeChecked()
    expect(calls.filter((call) => call.method === 'get' && call.url.endsWith('/k1')).length).toBeGreaterThan(2)
  })

  it('mức Groups khoá hai cách chọn từng người', async () => {
    mode = 'Groups'
    open()
    expect(await screen.findByText('Hiện chỉ gửi được cho nhóm chat')).toBeInTheDocument()
    expect(screen.getByRole('radio', { name: /Theo thẻ/ })).toBeDisabled()
    expect(screen.getByRole('radio', { name: /Chọn từng người/ })).toBeDisabled()
    expect(screen.getByRole('radio', { name: /Nhóm chat/ })).toBeEnabled()
  })

  it('Reviewer không có nút tạo, và không vào được trang tạo', async () => {
    useAuthStore.getState().setAuth('t', { id: 'u2', displayName: 'Minh', roles: ['Reviewer'] })
    open()
    expect(await screen.findByText('Chưa có chiến dịch nào.')).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: /Tạo chiến dịch/ })).toBeNull()
    expect(screen.queryByLabelText('Mẫu')).toBeNull()
  })

  it('lỗi mạng giữ nguyên biểu mẫu, bấm lại dùng cùng requestId', async () => {
    let drop = true
    handle = (config, body) => {
      if (drop && config.method === 'post' && config.url === '/zalo-personal/campaigns') {
        drop = false
        return Promise.reject(new Error('Network Error'))
      }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Mất kết nối')
    expect(screen.getByLabelText('Mẫu')).toHaveValue('Chào {ten_khach}')
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(posted('')).toHaveLength(2)
    expect(posted('')[1].body.requestId).toBe(posted('')[0].body.requestId)
  })

  it('mỗi mã trạng thái có chữ riêng', () => {
    const codes = ['nhap', 'tam-dung', 'xong', 'da-huy', 'da-hen', 'chien-dich-tat', 'chua-bat', 'ngoai-gio', 'het-luot',
      'cho-may', 'ban-cu-anh', 'cho-chien-dich', 'cho-dong-bo', 'mai-gui-tiep', 'dang-gui']
    const texts = codes.map((code) => situationText({ situation: { code, at: '2027-02-06T01:00:00Z', name: 'Tết' } }))
    expect(texts.every(Boolean)).toBe(true)
    expect(new Set(texts).size).toBe(codes.length)
    expect(situationText({ situation: { code: 'da-hen', at: '2027-02-06T01:00:00Z' } })).toBe('Đã hẹn 08:00 ngày 06/02/2027')
    const paused = ['nguoi-dung', 'dung-an-toan', 'cho-xac-nhan', 'ngat-ket-noi', 'nguoi-gui']
      .map((pauseReason) => situationText({ situation: { code: 'tam-dung' }, pauseReason, pausedByName: 'Lan' }))
    expect(new Set(paused).size).toBe(5)
  })

  it('mỗi mã từ chối có chữ riêng, mã lạ có chữ chung', () => {
    const codes = ['chien-dich-tat', 'chi-nhom', 'tai-khoan-khong-dung-duoc', 'thieu-ten', 'sai-bien', 'sai-noi-dung', 'sai-anh',
      'sai-gio', 'sai-han-ngung', 'khong-co-nguoi-nhan', 'qua-dai', 'qua-nhieu-nguoi', 'sai-nguoi-nhan', 'da-doi',
      'khong-sua-duoc', 'can-xem-lai', 'can-xac-nhan', 'dung-an-toan', 'da-xu-ly', 'het-han', 'mat-anh', 'khong-co-muc']
    const other = 'Không làm được, hãy tải lại trang'
    const texts = codes.map((code) => refusalText(code))
    expect(texts).not.toContain(other)
    expect(new Set(texts).size).toBe(codes.length)
    expect(refusalText('gi-do')).toBe(other)
    expect(itemStatusText({ status: 'Unknown', resending: true })).toBe('Đang gửi lại bằng tay')
    expect(itemStatusText({ status: 3, resentManually: true })).toBe('Đã gửi lại bằng tay')
  })
})
