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
  counts: { Waiting: 60 }, recipients: { groups: 0, people: 60 }, estimate: { days: 1, reachable: 60 }, ...extra })
const row = (n) => ({ id: `i${n}`, conversationId: `h${n}`, name: `Khách ${n}`, isGroup: false, status: 'Waiting', text: `Chào Khách ${n}` })

describe('chiến dịch: tạo và xem trước', () => {
  const adapter = crmApi.defaults.adapter
  let calls
  let mode
  let handle
  let version

  const ok = (config, data) => Promise.resolve({ status: 200, data: { success: true, data }, headers: {}, config })
  const refuse = (config, reason, details) => Promise.reject(Object.assign(new Error('409'),
    { config, response: { status: 409, data: { success: false, errorCode: 'ZALO_CAMPAIGN_REFUSED', data: { reason, details } }, headers: {}, config } }))

  const answer = (config, body) => {
    const path = config.url.replace('/zalo-personal/campaigns', '')
    if (path === '/setup') return ok(config, setup(mode))
    if (path === '/recipients/search') return ok(config, [{ conversationId: 'g1', name: 'Nhóm một' }])
    if (path === '/recipients/tags') return ok(config, [])
    if (path.endsWith('/items/search')) {
      if (body.filter === 'Excluded') return ok(config, { items: [], total: 0, pageSize: 50, version })
      return ok(config, { items: body.page === 2 ? [row(51)] : [row(1), row(2)], total: 60, pageSize: 50, version })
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
    version = 1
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
        <Route path="/campaigns/:id/edit" element={<CampaignsFeature />} />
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
    expect(calls.filter((call) => call.method === 'get' && call.url.endsWith('/k1')).length).toBeGreaterThan(1)
  })

  const agree = () => screen.getByRole('checkbox', { name: 'Tôi đã đọc và đồng ý gửi' })
  const puts = () => calls.filter((call) => call.method === 'put')
  const accounts = [{ channelId: 'c1', name: 'Tuyển sinh 1' }, { channelId: 'c2', name: 'Tuyển sinh 2' }]
  const changeToSecondAccount = async () => {
    const select = screen.getByTestId('campaign-account')
    await waitFor(() => expect(select.querySelector('option[value="c2"]')).not.toBeNull())
    fireEvent.change(select, { target: { value: 'c2' } })
  }

  it.each(['can-xem-lai', 'da-doi'])('%s xoá lựa chọn bỏ người', async (reason) => {
    let refused = false
    handle = (config, body) => {
      if (!refused && config.url.endsWith('/start')) { refused = true; return refuse(config, reason) }
      return answer(config, body)
    }
    open()
    await preview()
    fireEvent.click(screen.getByRole('checkbox', { name: 'Khách 2' }))
    fireEvent.click(agree())
    fireEvent.click(button('Bắt đầu'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Các mục đã bỏ được chọn lại')
    expect(await screen.findByRole('checkbox', { name: 'Khách 2' })).toBeChecked()
    expect(screen.getByTestId('campaign-summary')).toHaveTextContent('60 người')
    expect(agree()).not.toBeChecked()
    fireEvent.click(agree())
    fireEvent.click(button('Bắt đầu'))
    await waitFor(() => expect(posted('/k1/start')).toHaveLength(2))
    expect(posted('/k1/start')[1].body.skipItemIds).toEqual([])
  })

  it('khong-sua-duoc chuyển sang màn chi tiết và báo đã bắt đầu ở nơi khác', async () => {
    let started = false
    handle = (config, body) => {
      if (config.url.endsWith('/start')) { started = true; return refuse(config, 'khong-sua-duoc') }
      if (started && config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ status: 'Active' }))
      return answer(config, body)
    }
    open()
    await preview()
    fireEvent.click(agree())
    fireEvent.click(button('Bắt đầu'))
    expect(await screen.findByRole('alert')).toHaveTextContent('đã được bắt đầu ở nơi khác')
    expect(screen.queryByRole('button', { name: 'Bắt đầu' })).toBeNull()
  })

  it('số nhóm và người lấy từ recipients trừ mục bị bỏ, không theo trang đang xem', async () => {
    handle = (config, body) => {
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ recipients: { groups: 2, people: 4 } }))
      if (config.url.endsWith('/items/search') && body.filter === 'Waiting') {
        return ok(config, { items: [{ ...row(1), isGroup: true }, row(2)], total: 6, pageSize: 50, version })
      }
      return answer(config, body)
    }
    open()
    await preview()
    const summary = () => screen.getByTestId('campaign-summary')
    expect(summary()).toHaveTextContent('2 nhóm, 4 người, xong trong hôm nay')
    fireEvent.click(screen.getByRole('checkbox', { name: 'Khách 1' }))
    expect(summary()).toHaveTextContent('1 nhóm, 4 người')
  })

  it('chỉ có nhóm thì chỉ nói nhóm; Bắt đầu khoá tới khi danh sách tải xong', async () => {
    let release
    handle = (config, body) => {
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ recipients: { groups: 3, people: 0 } }))
      if (config.url.endsWith('/items/search') && body.filter === 'Waiting') {
        return new Promise((resolve) => { release = () => resolve(answer(config, body)) })
      }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    const summary = await screen.findByTestId('campaign-summary')
    expect(summary).toHaveTextContent('3 nhóm, xong trong hôm nay')
    expect(summary).not.toHaveTextContent('người')
    fireEvent.click(agree())
    expect(button('Bắt đầu')).toBeDisabled()
    release()
    await waitFor(() => expect(button('Bắt đầu')).toBeEnabled())
  })

  const openSavedDraft = async () => {
    handle = (config, body) => {
      if (config.url.endsWith('/setup')) return ok(config, { mode: 'On', accounts })
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ recipients: { groups: 2, people: 4 } }))
      return answer(config, body)
    }
    open('/campaigns/k1/edit')
    await screen.findByText('Giữ 6 người nhận đã chọn (2 nhóm, 4 người)')
  }

  it('danh sách và chi tiết khác phiên bản: không bắt đầu được, đọc lại cả hai', async () => {
    // Danh sách là của bản 1, người khác lưu bản 2 rồi chi tiết mới tới; cùng số người.
    let lists = 0
    version = 2
    handle = (config, body) => {
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ version: 2 }))
      if (config.url.endsWith('/items/search') && body.filter !== 'Excluded') {
        lists += 1
        return lists === 1 ? ok(config, { items: [row(1), row(2)], total: 2, pageSize: 50, version: 1 })
          : ok(config, { items: [row(1), row(3)], total: 2, pageSize: 50, version: 2 })
      }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 3')
    expect(screen.queryByText('Chào Khách 2')).toBeNull()
    expect(screen.getByRole('alert')).toHaveTextContent('Bản nháp đã đổi')
    expect(agree()).not.toBeChecked()
    fireEvent.click(agree())
    await waitFor(() => expect(button('Bắt đầu')).toBeEnabled())
    expect(lists).toBe(2) // chỉ đọc lại một lần
    fireEvent.click(button('Bắt đầu'))
    await waitFor(() => expect(posted('/k1/start')).toHaveLength(1))
    expect(posted('/k1/start')[0].body.version).toBe(2)
  })

  it('sang trang thấy danh sách của phiên bản mới thì bỏ lựa chọn và lời đồng ý cũ', async () => {
    open()
    await preview()
    fireEvent.click(agree())
    fireEvent.click(screen.getByRole('checkbox', { name: 'Khách 1' }))
    version = 2
    handle = (config, body) => (config.method === 'get' && config.url.endsWith('/k1')
      ? ok(config, detail({ version: 2 })) : answer(config, body))
    fireEvent.click(screen.getByRole('button', { name: /sau/i }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Các mục đã bỏ được chọn lại')
    await screen.findByText('Chào Khách 1')
    expect(agree()).not.toBeChecked()
    expect(screen.getByRole('checkbox', { name: 'Khách 1' })).toBeChecked()
  })

  it('mục bị bỏ ra của phiên bản khác không còn hiện, và chỉ tự đọc lại có hạn', async () => {
    let lists = 0
    handle = (config, body) => {
      if (config.url.endsWith('/items/search') && body.filter === 'Excluded') {
        lists += 1
        return ok(config, { items: [{ ...row(9), text: null, reason: 'khong-lien-he' }], total: 1, pageSize: 50, version: 7 })
      }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Bản nháp đang được sửa ở nơi khác')
    expect(lists).toBe(4)
    expect(screen.queryByText('Khách 9')).toBeNull()
    fireEvent.click(agree())
    expect(button('Bắt đầu')).toBeDisabled()
    fireEvent.click(button('Tải lại'))
    await waitFor(() => expect(lists).toBe(5))
  })

  it('xem trước đã nạp bản của người khác, quay lại sửa rồi lưu thì phải hỏi, không ghi đè', async () => {
    await openSavedDraft()
    const saved = handle
    fireEvent.change(screen.getByLabelText('Mẫu'), { target: { value: 'Bản của tôi' } })
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    // Biểu mẫu là bản 2. Người khác lưu bản 3; lần bấm Bắt đầu bị từ chối và màn xem trước nạp bản 3.
    version = 3
    handle = (config, body) => {
      if (config.url.endsWith('/start')) return refuse(config, 'can-xem-lai')
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ version: 3, recipients: { groups: 2, people: 4 } }))
      if (config.method === 'put' && body.version !== 3) return refuse(config, 'da-doi')
      return saved(config, body)
    }
    fireEvent.click(agree())
    fireEvent.click(button('Bắt đầu'))
    await screen.findByRole('alert')
    await screen.findByText('Chào Khách 1')
    fireEvent.click(button('Quay lại sửa'))
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('vừa được sửa ở nơi khác')
    expect(puts().at(-1).body.version).toBe(2)
    expect(button('Lưu đè bằng bản của tôi')).toBeInTheDocument()
  })

  it('khách đổi trong lúc tạo nháp: bấm lại được, không mở nháp chưa có', async () => {
    let refused = false
    handle = (config, body) => {
      if (config.method === 'post' && config.url === '/zalo-personal/campaigns' && !refused) { refused = true; return refuse(config, 'khach-doi') }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Thông tin khách vừa thay đổi')
    expect(screen.queryByRole('button', { name: 'Mở bản mới' })).toBeNull()
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(posted('')).toHaveLength(2)
  })

  const conflictOnFirstPut = async () => {
    let latest = 1
    await openSavedDraft()
    const saved = handle
    handle = (config, body) => {
      if (config.method === 'put' && body.version !== 2) { latest = 2; return refuse(config, 'da-doi') }
      if (config.method === 'get' && config.url.endsWith('/k1')) {
        return ok(config, detail({ version: latest, name: 'Bản của Mai', recipients: { groups: 2, people: 4 } }))
      }
      return saved(config, body)
    }
    version = 2
    fireEvent.change(screen.getByLabelText('Mẫu'), { target: { value: 'Bản của tôi' } })
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('vừa được sửa ở nơi khác')
  }

  it('da-doi khi lưu nháp: không tự ghi đè, mở được bản mới', async () => {
    await conflictOnFirstPut()
    expect(button('Xem trước')).toBeDisabled()
    expect(screen.getByLabelText('Mẫu')).toHaveValue('Bản của tôi')
    fireEvent.submit(screen.getByLabelText('Mẫu').closest('form'))
    expect(puts()).toHaveLength(1)
    fireEvent.click(button('Mở bản mới'))
    await waitFor(() => expect(screen.getByLabelText('Tên')).toHaveValue('Bản của Mai'))
    expect(screen.getByLabelText('Mẫu')).not.toHaveValue('Bản của tôi')
    expect(puts()).toHaveLength(1)
  })

  it('da-doi khi lưu nháp: chỉ ghi đè khi người dùng chọn', async () => {
    await conflictOnFirstPut()
    fireEvent.click(button('Lưu đè bằng bản của tôi'))
    await screen.findByText('Chào Khách 1')
    expect(puts()).toHaveLength(2)
    expect(puts()[1].body).toMatchObject({ version: 2, template: 'Bản của tôi', keepRecipients: true })
  })

  it.each(['get', 'put'])('Lưu đè bị rớt mạng ở bước %s, người khác lại sửa: bấm Xem trước phải hỏi lại', async (step) => {
    await conflictOnFirstPut()
    let server = 2
    let drop = true
    handle = (config, body) => {
      if (drop && config.method === step) { drop = false; return Promise.reject(new Error('Network Error')) }
      if (config.method === 'put') return body.version === server ? ok(config, null) : refuse(config, 'da-doi')
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ version: server }))
      return answer(config, body)
    }
    fireEvent.click(button('Lưu đè bằng bản của tôi'))
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Mất kết nối'))
    server = 3
    fireEvent.click(button('Xem trước'))
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('vừa được sửa ở nơi khác'))
    expect(puts().at(-1).body.version).toBe(step === 'get' ? 1 : 2)
  })

  it('mở lại bản nháp thì mặc định giữ người nhận', async () => {
    await openSavedDraft()
    expect(screen.queryByRole('radio', { name: /Nhóm chat/ })).toBeNull()
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(puts()[0].body).toMatchObject({ keepRecipients: true, groupIds: [], directIds: [], tagIds: [], version: 1 })
    expect(posted('')).toHaveLength(0)
  })

  it('Chọn lại hiện bộ chọn rỗng; quay về giữ danh sách cũ được', async () => {
    await openSavedDraft()
    fireEvent.click(button('Chọn lại'))
    expect(await screen.findByRole('checkbox', { name: /Nhóm một/ })).not.toBeChecked()
    fireEvent.click(button('Giữ danh sách cũ'))
    expect(screen.getByText('Giữ 6 người nhận đã chọn (2 nhóm, 4 người)')).toBeInTheDocument()
    fireEvent.click(button('Chọn lại'))
    fireEvent.click(await screen.findByRole('checkbox', { name: /Nhóm một/ }))
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(puts()[0].body).toMatchObject({ keepRecipients: false, groupIds: ['g1'] })
    fireEvent.click(button('Quay lại sửa'))
    // Danh sách cũ đã bị đè: không còn gì để quay về.
    expect(screen.queryByRole('button', { name: 'Giữ danh sách cũ' })).toBeNull()
  })

  it('đổi tài khoản khi mở lại bản nháp thì sửa đúng nháp đó và phải chọn lại', async () => {
    await openSavedDraft()
    await changeToSecondAccount()
    expect(screen.queryByRole('button', { name: 'Giữ danh sách cũ' })).toBeNull()
    fireEvent.click(await screen.findByRole('checkbox', { name: /Nhóm một/ }))
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(puts()[0].url).toBe('/zalo-personal/campaigns/k1')
    expect(puts()[0].body).toMatchObject({ channelId: 'c2', keepRecipients: false, groupIds: ['g1'], version: 1 })
    expect(posted('')).toHaveLength(0)
  })

  it('đổi tài khoản sau khi đã tạo nháp không tạo nháp thứ hai', async () => {
    handle = (config, body) => (config.url.endsWith('/setup') ? ok(config, { mode: 'On', accounts }) : answer(config, body))
    open()
    await preview()
    fireEvent.click(button('Quay lại sửa'))
    await changeToSecondAccount()
    const group = await screen.findByRole('checkbox', { name: /Nhóm một/ })
    expect(group).not.toBeChecked()
    fireEvent.click(group)
    fireEvent.click(button('Xem trước'))
    await screen.findByText('Chào Khách 1')
    expect(posted('')).toHaveLength(1)
    expect(puts()[0].body).toMatchObject({ channelId: 'c2', requestId: posted('')[0].body.requestId, version: 1, keepRecipients: false })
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

  it.each([
    ['chưa ai sửa thì ghi nội dung mới', 1],
    ['người khác đã sửa thì hỏi, không ghi đè', 2],
  ])('mất phản hồi lúc tạo rồi đổi nội dung: %s', async (_, server) => {
    let drop = true
    version = server
    handle = (config, body) => {
      if (drop && config.method === 'post' && config.url === '/zalo-personal/campaigns') {
        drop = false
        return Promise.reject(new Error('Network Error'))
      }
      if (config.method === 'get' && config.url.endsWith('/k1')) return ok(config, detail({ version }))
      if (config.method === 'put') {
        if (body.version !== version) return refuse(config, 'da-doi')
        version += 1
        return ok(config, null)
      }
      return answer(config, body)
    }
    open()
    await fill()
    fireEvent.click(button('Xem trước'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Mất kết nối')
    fireEvent.change(screen.getByLabelText('Mẫu'), { target: { value: 'Nội dung mới' } })
    fireEvent.click(button('Xem trước'))
    if (server === 1) await screen.findByText('Chào Khách 1')
    else expect(await screen.findByRole('button', { name: 'Lưu đè bằng bản của tôi' })).toBeInTheDocument()
    const sent = calls.filter((call) => call.method === 'put')
    expect(sent).toHaveLength(1)
    expect(sent[0].body).toMatchObject({ version: 1, template: 'Nội dung mới' })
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
