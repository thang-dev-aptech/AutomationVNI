import React from 'react'
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import ZaloAuditPanel from '../features/settings/components/ZaloAuditPanel'
import ZaloPersonalSettings from '../features/settings/components/ZaloPersonalSettings'
import ZaloSendSwitch from '../features/settings/components/ZaloSendSwitch'

const send = (extra) => ({ enabled: false, claimedToday: 12, dailyLimit: 200, pauseReason: null, pausedAt: null, mode: 'On', ...extra })
const account = (extra, sendExtra) => ({ channelId: 'c1', displayName: 'Zalo Tư vấn', isActive: true, devices: [], send: send(sendExtra), ...extra })
const SWITCH = { name: /Cho phép gửi từ CRM/ }
const WARNING = 'Zalo có thể hạn chế hoặc khoá tài khoản gửi tin qua công cụ. Hãy báo cho chủ tài khoản trước: khách sẽ thấy tin dưới tên của họ. Bật gửi từ CRM cho Zalo Tư vấn?'

const adapter = crmApi.defaults.adapter
let calls
let answer
const reply = (config, status, data) => {
  const response = { data, status, headers: {}, config }
  return status < 400 ? Promise.resolve(response) : Promise.reject(Object.assign(new Error(String(status)), { config, response }))
}
const ok = (config, data = {}) => reply(config, 200, { success: true, data })

beforeEach(() => {
  calls = []
  answer = (config) => ok(config)
  crmApi.defaults.adapter = (config) => {
    calls.push({ request: `${config.method} ${config.url}`, body: config.data ? JSON.parse(config.data) : undefined })
    return answer(config)
  }
})
afterEach(() => { cleanup(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

const requests = () => calls.map((call) => call.request)
const click = async (element) => { await act(async () => { fireEvent.click(element) }) }
const show = (value, { isAdmin = true, onChanged = vi.fn() } = {}) => {
  const view = render(<ZaloSendSwitch account={value} isAdmin={isAdmin} onChanged={onChanged} />)
  return { ...view, onChanged }
}

describe('công tắc gửi tin Zalo', () => {
  it('bật phải qua hộp xác nhận, huỷ thì không gọi API', async () => {
    show(account())
    await click(screen.getByRole('switch', SWITCH))
    expect(screen.getByRole('dialog')).toHaveTextContent(WARNING)
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Huỷ' }))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(calls).toEqual([])
    expect(screen.getByRole('switch', SWITCH)).not.toBeChecked()
  })

  it('xác nhận thì bật rồi tải lại; công tắc giữ trạng thái của máy chủ, không đoán trước', async () => {
    const { onChanged } = show(account())
    await click(screen.getByRole('switch', SWITCH))
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(calls).toEqual([{ request: 'post /zalo-personal/send/accounts/c1/switch', body: { enabled: true } }])
    expect(onChanged).toHaveBeenCalledTimes(1)
    expect(screen.getByRole('switch', SWITCH)).not.toBeChecked()
  })

  it('tắt gọi ngay, không hỏi', async () => {
    const { onChanged } = show(account({}, { enabled: true }))
    expect(screen.getByRole('switch', SWITCH)).toBeChecked()
    await click(screen.getByRole('switch', SWITCH))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(calls).toEqual([{ request: 'post /zalo-personal/send/accounts/c1/switch', body: { enabled: false } }])
    expect(onChanged).toHaveBeenCalledTimes(1)
  })

  it('máy chủ trả chậm: bấm hai lần chỉ gửi một yêu cầu, khoá tới khi tải lại xong', async () => {
    let answerNow
    let reloaded
    answer = (config) => new Promise((resolve) => { answerNow = () => resolve(ok(config)) })
    show(account({}, { enabled: true }), { onChanged: () => new Promise((resolve) => { reloaded = resolve }) })
    const toggle = screen.getByRole('switch', SWITCH)
    await act(async () => { toggle.click(); toggle.click() })
    expect(calls).toHaveLength(1)
    expect(toggle).toBeDisabled()
    await act(async () => answerNow())
    expect(toggle).toBeDisabled()
    await act(async () => reloaded())
    expect(toggle).toBeEnabled()
  })

  it('đang tạm dừng thì hiện lý do và nút "Mở lại"; bấm hai lần chỉ gọi một lần rồi tải lại', async () => {
    let answerNow
    answer = (config) => new Promise((resolve) => { answerNow = () => resolve(ok(config)) })
    const { onChanged } = show(account({}, { enabled: true, pauseReason: 'loi-zalo-112' }))
    expect(screen.getByText('Zalo trả lỗi (mã 112) nên đã tạm dừng gửi')).toBeInTheDocument()
    const resume = screen.getByRole('button', { name: /Mở lại/ })
    await act(async () => { resume.click(); resume.click() })
    expect(requests()).toEqual(['post /zalo-personal/send/accounts/c1/resume'])
    await act(async () => answerNow())
    expect(onChanged).toHaveBeenCalledTimes(1)
  })

  it('không tạm dừng thì không có nút "Mở lại"; luôn hiện số lượt hôm nay', () => {
    show(account())
    expect(screen.queryByRole('button', { name: /Mở lại/ })).toBeNull()
    expect(screen.getByText('Lượt gửi hôm nay: 12/200')).toBeInTheDocument()
  })

  it('người không phải Admin chỉ thấy trạng thái, không có công tắc và nút', () => {
    show(account({}, { enabled: true, pauseReason: 'ba-lan-chua-ro' }), { isAdmin: false })
    expect(screen.getByText('Gửi từ CRM: đang bật')).toBeInTheDocument()
    expect(screen.getByText('Ba tin liên tiếp chưa rõ kết quả nên đã tạm dừng gửi')).toBeInTheDocument()
    expect(screen.getByText('Lượt gửi hôm nay: 12/200')).toBeInTheDocument()
    expect(screen.queryByRole('switch')).toBeNull()
    expect(screen.queryByRole('button')).toBeNull()
  })

  it('ba mức mode: Off khoá công tắc, chạy thử thì nói rõ, On không thêm gì', () => {
    show(account({}, { mode: 'Off' }))
    expect(screen.getByText('Máy chủ chưa bật gửi tin')).toBeInTheDocument()
    expect(screen.getByRole('switch', SWITCH)).toBeDisabled()
    cleanup()
    show(account({}, { mode: 'TestConversations' }))
    expect(screen.getByText('Đang chạy thử, chỉ một số chat gửi được')).toBeInTheDocument()
    expect(screen.getByRole('switch', SWITCH)).toBeEnabled()
    cleanup()
    show(account({}, { mode: 'On' }))
    expect(screen.queryByText(/Máy chủ chưa bật|Đang chạy thử/)).toBeNull()
    expect(screen.getByRole('switch', SWITCH)).toBeEnabled()
  })

  it('tài khoản đã ngắt, đang xoá, xoá lỗi hoặc CRM không trả send thì không hiện gì; xoá xong thì hiện lại', () => {
    for (const value of [account({ isActive: false }), account({ purge: { status: 'cho' } }), account({ purge: { status: 'dang-xoa' } }),
      account({ purge: { status: 'loi' } }), account({ send: undefined }), account({ send: null })]) {
      const { container } = show(value)
      expect(container).toBeEmptyDOMElement()
      cleanup()
    }
    show(account({ purge: { status: 'xong' } }))
    expect(screen.getByRole('switch', SWITCH)).toBeInTheDocument()
  })
})

describe('công tắc gửi tin: sau review', () => {
  it('Off: đang bật vẫn tắt được, đang tắt thì khoá; câu "chưa bật" gắn với công tắc', async () => {
    show(account({}, { mode: 'Off', enabled: true }))
    expect(screen.getByRole('switch', SWITCH)).toBeEnabled()
    expect(screen.getByRole('switch', SWITCH)).toHaveAccessibleDescription('Máy chủ chưa bật gửi tin')
    await click(screen.getByRole('switch', SWITCH))
    expect(calls).toEqual([{ request: 'post /zalo-personal/send/accounts/c1/switch', body: { enabled: false } }])
    cleanup()
    show(account({}, { mode: 'Off' }))
    expect(screen.getByRole('switch', SWITCH)).toBeDisabled()
    expect(screen.getByRole('switch', SWITCH)).toHaveAccessibleDescription('Máy chủ chưa bật gửi tin')
    cleanup()
    show(account())
    expect(screen.getByRole('switch', SWITCH)).not.toHaveAttribute('aria-describedby')
  })

  it('nhãn công tắc và nút "Mở lại" nêu tên tài khoản', () => {
    show(account({}, { pauseReason: 'loi-zalo' }))
    expect(screen.getByRole('switch')).toHaveAccessibleName('Cho phép gửi từ CRM Zalo Tư vấn')
    expect(screen.getByRole('button', { name: 'Mở lại gửi tin Zalo Tư vấn' })).toBeInTheDocument()
  })

  it('xác nhận xong thì hộp đóng ngay, không đợi máy chủ', async () => {
    answer = () => new Promise(() => {})
    show(account())
    await click(screen.getByRole('switch', SWITCH))
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('làm xong một thao tác thì làm tiếp được, cả công tắc lẫn "Mở lại"; "Mở lại" khoá khi đang chạy', async () => {
    let answerNow
    answer = (config) => new Promise((resolve) => { answerNow = () => resolve(ok(config)) })
    show(account({}, { enabled: true, pauseReason: 'loi-zalo' }))
    const resume = screen.getByRole('button', { name: /Mở lại/ })
    for (const element of [screen.getByRole('switch', SWITCH), screen.getByRole('switch', SWITCH), resume, resume]) {
      await click(element)
      expect(resume).toBeDisabled()
      await act(async () => answerNow())
      expect(resume).toBeEnabled()
    }
    expect(requests().map((request) => request.split('/').pop())).toEqual(['switch', 'switch', 'resume', 'resume'])
  })

  it('hộp xác nhận không tự hiện lại hay còn bấm được khi khối bị ẩn, máy chủ tắt hoặc tài khoản đã bật', async () => {
    const changes = [account({ isActive: false }), account({ purge: { status: 'cho' } }), account({ send: undefined }),
      account({}, { mode: 'Off' }), account({}, { enabled: true })]
    for (const changed of changes) {
      const onChanged = vi.fn()
      const view = show(account(), { onChanged })
      await click(screen.getByRole('switch', SWITCH))
      expect(screen.getByRole('dialog')).toBeInTheDocument()
      view.rerender(<ZaloSendSwitch account={changed} isAdmin onChanged={onChanged} />)
      expect(screen.queryByRole('dialog')).toBeNull()
      view.rerender(<ZaloSendSwitch account={account()} isAdmin onChanged={onChanged} />)
      expect(screen.queryByRole('dialog')).toBeNull()
      cleanup()
    }
    expect(calls).toEqual([])
  })
})

describe('công tắc gửi tin trong Cài đặt', () => {
  const open = async (accounts, onSwitch) => {
    let current = accounts
    useAuthStore.getState().setAuth('t', { id: 'u', roles: ['Admin'] })
    answer = (config) => {
      if (config.url === '/zalo-personal/accounts') return ok(config, current)
      if (config.url.startsWith('/zalo-personal/send/')) return onSwitch(config, (next) => { current = next })
      return ok(config, [])
    }
    render(<ZaloPersonalSettings initial={{ accounts, now: Date.now(), clockOffset: 0 }} />)
    await act(async () => {})
  }

  it('bật xong thì công tắc theo danh sách tải lại', async () => {
    await open([account()], (config, set) => { set([account({}, { enabled: true })]); return ok(config) })
    await click(screen.getByRole('switch', SWITCH))
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(screen.getByRole('switch', SWITCH)).toBeChecked()
  })

  it('bật tài khoản vừa bị ngắt (404): giải thích và tải lại', async () => {
    await open([account()], (config, set) => { set([account({ isActive: false })]); return reply(config, 404, {}) })
    await click(screen.getByRole('switch', SWITCH))
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(screen.getByRole('alert')).toHaveTextContent('Tài khoản này đã ngắt hoặc đang xoá dữ liệu nên không bật gửi được.')
    expect(screen.queryByRole('switch')).toBeNull()
    expect(screen.getByText('Đã ngắt')).toBeInTheDocument()
  })

  it('hai tài khoản: bật tài khoản thứ hai thì hộp hỏi và yêu cầu đúng của nó', async () => {
    await open([account(), account({ channelId: 'c2', displayName: 'Zalo Tuyển sinh' })], (config) => ok(config))
    await click(screen.getByRole('switch', { name: 'Cho phép gửi từ CRM Zalo Tuyển sinh' }))
    expect(screen.getByRole('dialog')).toHaveTextContent('Bật gửi từ CRM cho Zalo Tuyển sinh?')
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(requests().filter((request) => request.startsWith('post '))).toEqual(['post /zalo-personal/send/accounts/c2/switch'])
  })

  it('bật mà máy chủ lỗi 500 thì báo lỗi chung, không nói tài khoản đã ngắt', async () => {
    await open([account()], (config) => reply(config, 500, {}))
    await click(screen.getByRole('switch', SWITCH))
    await click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Bật gửi' }))
    expect(screen.getByRole('alert')).toHaveTextContent('Không lưu được thay đổi gửi tin. Hãy thử lại.')
    expect(screen.getByRole('alert')).not.toHaveTextContent('đã ngắt')
  })

  it('lỗi khác thì báo không lưu được, công tắc giữ trạng thái thật', async () => {
    await open([account({}, { enabled: true })], (config) => reply(config, 500, {}))
    await click(screen.getByRole('switch', SWITCH))
    expect(screen.getByRole('alert')).toHaveTextContent('Không lưu được thay đổi gửi tin. Hãy thử lại.')
    expect(screen.getByRole('switch', SWITCH)).toBeChecked()
    expect(screen.getByRole('switch', SWITCH)).toBeEnabled()
  })
})

describe('nhật ký gửi tin Zalo', () => {
  it('bốn thao tác mới có chữ tiếng Việt', async () => {
    const entry = (action, extra) => ({ at: '2026-12-10T01:00:00Z', actorName: 'Quản trị A', action, accountDisplayName: 'Zalo Tư vấn', ...extra })
    answer = (config) => ok(config, [entry('BatGuiTin'), entry('TatGuiTin'), entry('MoLaiGuiTin'),
      entry('GuiTinTraiXacNhan', { targetName: 'Nhân viên B', deviceName: 'Máy 1' }),
      entry('GuiTinTraiXacNhan', { deviceName: 'Máy 1' }), entry('GuiTinTraiXacNhan', { targetName: 'Nhân viên B' }),
      entry('GuiTinTraiXacNhan')])
    render(<ZaloAuditPanel />)
    const panel = screen.getByTestId('zalo-audit')
    await act(async () => { panel.open = true; fireEvent(panel, new Event('toggle')) })
    const lines = screen.getAllByRole('listitem')
    expect(lines[0]).toHaveTextContent('Quản trị A bật gửi tin từ CRM (Zalo “Zalo Tư vấn”)')
    expect(lines[1]).toHaveTextContent('Quản trị A tắt gửi tin từ CRM (Zalo “Zalo Tư vấn”)')
    expect(lines[2]).toHaveTextContent('Quản trị A mở lại gửi tin sau khi tạm dừng (Zalo “Zalo Tư vấn”)')
    const head = 'Quản trị A đã xác nhận khách nhận tin nhưng máy báo chưa gửi'
    const tail = '(Zalo “Zalo Tư vấn”)'
    expect(lines.slice(3).map((line) => line.textContent.replace(/^.*?(?=Quản trị A)/, ''))).toEqual([
      `${head} (người gõ: Nhân viên B; máy: “Máy 1”) ${tail}`, `${head} (máy: “Máy 1”) ${tail}`,
      `${head} (người gõ: Nhân viên B) ${tail}`, `${head} ${tail}`,
    ])
  })
})
