import React from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import SettingsFeature from '../features/settings/SettingsFeature'
import { useZaloExtensionStore } from '../features/zaloExtension/zaloExtensionStore'

const NOW = Date.parse('2026-12-16T10:00:00Z')

describe('kết nối Zalo một nút: mục quản trị và mục của nhân viên', () => {
  const adapter = crmApi.defaults.adapter
  let calls
  let routes
  const reply = (config, status, data) => {
    const response = { data, status, headers: { date: new Date(NOW).toUTCString() }, config }
    return status < 400 ? Promise.resolve(response) : Promise.reject(Object.assign(new Error(String(status)), { config, response }))
  }
  beforeEach(() => {
    localStorage.clear()
    useZaloExtensionStore.getState().reset()
    calls = []
    routes = {}
    crmApi.defaults.adapter = (config) => {
      const key = `${config.method} ${config.url}`
      calls.push(key + (config.params ? ` ${JSON.stringify(config.params)}` : '') + (config.data ? ` ${config.data}` : ''))
      const route = routes[key]
      if (typeof route === 'number') return reply(config, route, {})
      return reply(config, 200, { success: true, data: route ?? {} })
    }
  })
  afterEach(() => { cleanup(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const open = async (role) => {
    useAuthStore.getState().setAuth('t', { id: 'u', roles: [role] })
    render(<SettingsFeature />)
    await act(async () => {})
    await act(async () => {})
  }

  it('nhân viên có quyền thấy "Zalo cá nhân của tôi": chỉ thiết bị mình ghép, không ảnh hay số, thu hồi phải xác nhận', async () => {
    routes['get /zalo-personal/me/permissions'] = { canPair: true, isAdmin: false }
    routes['get /zalo-personal/my-devices'] = [
      { id: 'd1', name: 'Tiện ích Zalo trên Chrome', accountDisplayName: 'Zalo Tư Vấn', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: '2026-12-16T09:59:30Z', revokedAt: null, accountActive: true },
      { id: 'd2', name: 'Máy cũ', accountDisplayName: 'Zalo Cũ', createdAt: '2026-12-10T09:00:00Z', lastSeenAt: null, revokedAt: '2026-12-11T09:00:00Z', accountActive: true },
    ]
    await open('Reviewer')
    expect(calls).not.toContain('get /zalo-personal/accounts')
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    const row = await screen.findByTestId('my-zalo-device-d1')
    expect(row).toHaveTextContent('Zalo Tư Vấn')
    expect(row).toHaveTextContent('Đang kết nối')
    expect(row).toHaveTextContent('TV')
    expect(row.querySelector('img')).toBeNull()
    expect(screen.getByText('Thiết bị đã thu hồi (1)')).toBeInTheDocument()
    expect(screen.queryByText('Tạo mã ghép nối')).toBeNull()
    expect(screen.queryByTestId('zalo-pairers')).toBeNull()
    fireEvent.click(within(row).getByText('Thu hồi'))
    expect(calls.some((x) => x.startsWith('delete'))).toBe(false)
    await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByText('Thu hồi')) })
    await waitFor(() => expect(calls).toContain('delete /zalo-personal/devices/d1'))
  })

  it('tiện ích báo đã ghép xong thì tải lại thiết bị ngay và hiện thông báo', async () => {
    routes['get /zalo-personal/me/permissions'] = { canPair: true, isAdmin: false }
    routes['get /zalo-personal/my-devices'] = []
    await open('ContentManager')
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    await screen.findByText('Bạn chưa ghép thiết bị nào.')
    const before = calls.filter((x) => x === 'get /zalo-personal/my-devices').length
    await act(async () => { useZaloExtensionStore.getState().pushEvent({ type: 'paired', zaloName: 'Zalo Mới' }) })
    await waitFor(() => expect(calls.filter((x) => x === 'get /zalo-personal/my-devices').length).toBeGreaterThan(before))
    expect(screen.getByTestId('zalo-extension-event')).toHaveTextContent('Đã ghép Zalo “Zalo Mới” vào CRM.')
  })

  it('máy chủ trả 403 (vừa bị thu hồi quyền) thì mục của nhân viên biến mất', async () => {
    routes['get /zalo-personal/me/permissions'] = { canPair: true, isAdmin: false }
    routes['get /zalo-personal/my-devices'] = 403
    await open('Reviewer')
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    await waitFor(() => expect(screen.queryByTestId('tab-zalo-personal')).toBeNull())
    expect(screen.getByTestId('settings-profile-pane')).toBeVisible()
  })

  it('Admin cấp quyền, thu hồi quyền kèm lựa chọn thu hồi luôn thiết bị; tài khoản mới do nhân viên ghép có nhãn và nút Đã xem', async () => {
    routes['get /zalo-personal/accounts'] = [{ channelId: 'c1', zaloUserId: 'u1', displayName: 'Zalo Tư vấn', isActive: true,
      staffPairing: { pairedByUserId: 's1', pairedByName: 'Lan', pairedAt: '2026-12-16T09:00:00Z' },
      devices: [{ id: 'd1', name: 'Tiện ích Zalo trên Chrome', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: '2026-12-16T09:59:00Z', revokedAt: null, createdByUserId: 's1', createdByName: 'Lan', createdByLocked: true }] }]
    routes['get /zalo-personal/pairers'] = {
      pairers: [{ userId: 's1', fullName: 'Lan', email: 'lan@example.test', role: 'Reviewer', userActive: false, grantedAt: '2026-12-15T09:00:00Z', activeDevices: 2 }],
      candidates: [{ userId: 's2', fullName: 'Minh', email: 'minh@example.test', role: 'ContentManager' }],
    }
    await open('Admin')
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    await act(async () => {})
    const staffNew = await screen.findByTestId('zalo-staff-new-c1')
    expect(staffNew).toHaveTextContent('Mới, do nhân viên ghép')
    expect(screen.getByTestId('zalo-device-paired-by')).toHaveTextContent('Ghép bởi Lan')
    expect(screen.getByText('Người ghép đã bị khoá')).toBeInTheDocument()
    await act(async () => { fireEvent.click(within(staffNew).getByText('Đã xem')) })
    await waitFor(() => expect(calls).toContain('post /zalo-personal/accounts/c1/acknowledge'))

    const panel = await screen.findByTestId('zalo-pairers')
    await waitFor(() => expect(within(panel).getByTestId('zalo-pairer-s1')).toHaveTextContent('Tài khoản đã khoá'))
    fireEvent.change(within(panel).getByLabelText('Chọn người được cấp quyền'), { target: { value: 's2' } })
    await act(async () => { fireEvent.click(within(panel).getByText('Cấp quyền')) })
    await waitFor(() => expect(calls).toContain('post /zalo-personal/pairers {"userId":"s2"}'))

    fireEvent.click(within(panel).getByRole('button', { name: 'Thu hồi quyền của Lan' }))
    const dialog = screen.getByRole('dialog')
    const box = within(dialog).getByRole('checkbox')
    expect(box).toBeChecked()
    expect(dialog).toHaveTextContent('Thu hồi luôn 2 thiết bị người này đã ghép')
    fireEvent.click(box)
    await act(async () => { fireEvent.click(within(dialog).getByText('Thu hồi quyền')) })
    await waitFor(() => expect(calls).toContain('delete /zalo-personal/pairers/s1 {"revokeDevices":false}'))
  })

  it('cách nhập mã cũ nằm trong mục thu gọn; chưa có tài khoản thì hướng dẫn dùng tiện ích', async () => {
    routes['get /zalo-personal/accounts'] = []
    await open('Admin')
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    await act(async () => {})
    const legacy = screen.getByTestId('zalo-legacy-pairing')
    expect(legacy.tagName).toBe('DETAILS')
    expect(legacy.open).toBe(false)
    expect(within(legacy).getByText('Tạo mã ghép nối')).toBeInTheDocument()
    expect(screen.getByText(/Hãy cài tiện ích, mở Zalo Web rồi bấm Kết nối trong tiện ích/)).toBeInTheDocument()
    expect(screen.getByTestId('zalo-extension-status')).toHaveTextContent('Tiện ích trên trình duyệt này:')
  })
})
