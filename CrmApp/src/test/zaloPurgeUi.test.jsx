import React from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import SettingsFeature from '../features/settings/SettingsFeature'
import { useZaloExtensionStore } from '../features/zaloExtension/zaloExtensionStore'

const NOW = Date.parse('2026-12-16T10:00:00Z')
const job = (status, extra) => ({ jobId: `j-${status}`, status, requestedAt: '2026-12-16T09:00:00Z', completedAt: null,
  conversationsDeleted: 0, messagesDeleted: 0, otherRowsDeleted: 0, lastErrorCode: null, requestedByUserId: 's1', requestedByName: 'Lan', ...extra })
const account = (channelId, displayName, extra) => ({ channelId, zaloUserId: `u-${channelId}`, displayName, isActive: false, devices: [],
  conversationCount: 0, messageCount: 0, purge: null, ...extra })

describe('ngắt và xoá lịch sử chat Zalo cá nhân', () => {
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
      calls.push(key + (config.data ? ` ${config.data}` : ''))
      const route = routes[key]
      if (typeof route === 'number') return reply(config, route, {})
      if (typeof route === 'function') return route(config)
      return reply(config, 200, { success: true, data: route ?? {} })
    }
  })
  afterEach(() => { cleanup(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const open = async (role) => {
    useAuthStore.getState().setAuth('t', { id: 'u', roles: [role] })
    render(<SettingsFeature />)
    await act(async () => {})
    await act(async () => {})
    fireEvent.click(await screen.findByTestId('tab-zalo-personal'))
    await act(async () => {})
  }
  const article = (name) => screen.getByRole('article', { name })

  it('Admin: hai bước, đếm trước khi xoá, chỉ bật Xoá vĩnh viễn khi gõ đúng tên, rồi gửi đúng tên', async () => {
    routes['get /zalo-personal/accounts'] = [account('c1', 'Zalo Tư vấn', { isActive: true, conversationCount: 3, messageCount: 42,
      devices: [{ id: 'd1', name: 'Chrome', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: '2026-12-16T09:59:00Z', revokedAt: null }] })]
    await open('Admin')
    const box = article('Zalo Tư vấn')
    expect(within(box).getByText('Ngắt tài khoản')).toBeInTheDocument()
    fireEvent.click(within(box).getByText('Ngắt và xoá lịch sử chat'))
    let dialog = screen.getByRole('dialog')
    expect(dialog).toHaveTextContent('Ngắt và xoá lịch sử chat của Zalo Tư vấn?')
    expect(dialog).toHaveTextContent('không lấy lại được')
    expect(within(dialog).getByTestId('zalo-purge-counts')).toHaveTextContent('Sắp xoá 3 hội thoại, 42 tin.')
    expect(within(dialog).queryByText('Xoá vĩnh viễn')).toBeNull()
    fireEvent.click(within(dialog).getByText('Tiếp tục'))
    expect(calls.some((x) => x.includes('/purge'))).toBe(false)

    dialog = screen.getByRole('dialog')
    const confirm = within(dialog).getByText('Xoá vĩnh viễn').closest('button')
    expect(confirm).toBeDisabled()
    fireEvent.change(within(dialog).getByLabelText('Nhập để xác nhận'), { target: { value: 'zalo tư vấn' } })
    expect(confirm).toBeDisabled()
    fireEvent.change(within(dialog).getByLabelText('Nhập để xác nhận'), { target: { value: 'Zalo Tư vấn' } })
    expect(confirm).toBeEnabled()
    routes['get /zalo-personal/accounts'] = [account('c1', 'Zalo Tư vấn', { conversationCount: 3, messageCount: 42, purge: job('dang-xoa', { conversationsDeleted: 1, messagesDeleted: 20 }) })]
    await act(async () => { fireEvent.click(confirm) })
    await waitFor(() => expect(calls).toContain('post /zalo-personal/accounts/c1/purge {"confirmName":"Zalo Tư vấn"}'))
    await waitFor(() => expect(screen.getByTestId('zalo-purge-c1')).toHaveTextContent('Đang xoá lịch sử…'))
    expect(screen.getByTestId('zalo-purge-c1')).toHaveTextContent('Đã xoá 1 hội thoại, 20 tin.')
    // Đang xoá: không còn nút nào trên tài khoản.
    expect(within(article('Zalo Tư vấn')).queryByText('Xoá lịch sử chat')).toBeNull()
    expect(within(article('Zalo Tư vấn')).queryByText('Ngắt tài khoản')).toBeNull()
  })

  it('Admin: tài khoản đã ngắt còn dữ liệu có nút Xoá lịch sử chat; lỗi có Thử lại; xong ghi ai xoá; ngắt thường chỉ chỗ xoá', async () => {
    routes['get /zalo-personal/accounts'] = [
      account('c1', 'Zalo Cũ', { conversationCount: 2, messageCount: 5 }),
      account('c2', 'Zalo Trống'),
      account('c3', 'Zalo Lỗi', { conversationCount: 1, messageCount: 1, purge: job('loi', { lastErrorCode: 'TimeoutException' }) }),
      account('c4', 'Zalo Xong', { purge: job('xong', { completedAt: '2026-12-16T09:05:00Z' }) }),
      account('c5', 'Zalo Mới', { isActive: true, devices: [] }),
    ]
    await open('Admin')
    fireEvent.click(within(article('Zalo Cũ')).getByText('Xoá lịch sử chat'))
    expect(screen.getByRole('dialog')).toHaveTextContent('Xoá lịch sử chat của Zalo Cũ?')
    expect(screen.getByRole('dialog')).not.toHaveTextContent('ngừng gửi tin')
    fireEvent.click(within(screen.getByRole('dialog')).getByText('Huỷ'))
    expect(within(article('Zalo Trống')).queryByText('Xoá lịch sử chat')).toBeNull()

    expect(screen.getByTestId('zalo-purge-c3')).toHaveTextContent('Xoá chưa xong')
    expect(within(article('Zalo Lỗi')).queryByText('Xoá lịch sử chat')).toBeNull()
    await act(async () => { fireEvent.click(within(screen.getByTestId('zalo-purge-c3')).getByText('Thử lại')) })
    await waitFor(() => expect(calls).toContain('post /zalo-personal/purge-jobs/j-loi/retry'))
    expect(screen.getByTestId('zalo-purge-c4')).toHaveTextContent(/Đã xoá lịch sử chat lúc .* bởi Lan/)

    fireEvent.click(within(article('Zalo Mới')).getByText('Ngắt tài khoản'))
    const dialog = screen.getByRole('dialog')
    expect(dialog).toHaveTextContent('Tin đã nhận vẫn còn trong CRM.')
    expect(dialog).toHaveTextContent('Muốn xoá luôn lịch sử chat, dùng nút Ngắt và xoá lịch sử chat.')
  })

  const wipePreview = { conversations: 3, messages: 42, customers: 2, opportunities: 1, keptCustomers: 4, fingerprint: 'ma-xem-truoc' }
  const openWipeStep2 = async (name, label = 'Ngắt và xoá toàn bộ') => {
    await act(async () => { fireEvent.click(within(article(name)).getByText(label)) })
    fireEvent.click(within(await screen.findByRole('dialog')).getByText('Tiếp tục'))
    fireEvent.change(within(screen.getByRole('dialog')).getByLabelText('Nhập để xác nhận'), { target: { value: name } })
    await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByText('Xoá vĩnh viễn').closest('button')) })
  }

  it('Admin: xoá toàn bộ hiện số máy chủ đếm, gửi đúng số đó, và báo xong khi tài khoản biến mất', async () => {
    routes['get /zalo-personal/accounts'] = [account('c1', 'Zalo Tư vấn', { isActive: true, conversationCount: 3, messageCount: 42 })]
    routes['get /zalo-personal/accounts/c1/purge-preview'] = wipePreview
    await open('Admin')
    await act(async () => { fireEvent.click(within(article('Zalo Tư vấn')).getByText('Ngắt và xoá toàn bộ')) })
    const counts = await screen.findByTestId('zalo-wipe-counts')
    expect(counts).toHaveTextContent('3 hội thoại, 42 tin nhắn')
    expect(counts).toHaveTextContent('2 hồ sơ khách')
    expect(counts).toHaveTextContent('1 cơ hội')
    expect(screen.getByRole('dialog')).toHaveTextContent('Giữ lại 4 hồ sơ')
    fireEvent.click(within(screen.getByRole('dialog')).getByText('Huỷ'))
    expect(calls.some((x) => x.startsWith('post') && x.includes('/purge'))).toBe(false)

    routes['post /zalo-personal/accounts/c1/purge'] = (config) => {
      routes['get /zalo-personal/accounts'] = [account('c1', 'Zalo Tư vấn', { purge: job('dang-xoa', { scope: 'toan-bo', conversationsDeleted: 3, messagesDeleted: 42, customersDeleted: 1 }) })]
      return reply(config, 202, { success: true, data: {} })
    }
    await openWipeStep2('Zalo Tư vấn')
    expect(calls).toContain('post /zalo-personal/accounts/c1/purge {"confirmName":"Zalo Tư vấn","scope":"toan-bo","fingerprint":"ma-xem-truoc"}')
    await waitFor(() => expect(screen.getByTestId('zalo-purge-c1')).toHaveTextContent('Đang xoá toàn bộ… Đã xoá 3 hội thoại, 42 tin, 1 khách.'))
    expect(within(article('Zalo Tư vấn')).queryByRole('button', { name: /xoá|Ngắt/i })).toBeNull()

    routes['get /zalo-personal/accounts'] = []
    await act(async () => { fireEvent.click(screen.getByText('Tải lại')) })
    await screen.findByText('Đã xoá xong toàn bộ dữ liệu của “Zalo Tư vấn”.')
  })

  it('Admin: không đếm được thì không mở hộp xoá; số đã đổi thì hiện lời của máy chủ', async () => {
    routes['get /zalo-personal/accounts'] = [account('c1', 'Zalo Cũ')]
    routes['get /zalo-personal/accounts/c1/purge-preview'] = 500
    await open('Admin')
    await act(async () => { fireEvent.click(within(article('Zalo Cũ')).getByText('Xoá toàn bộ')) })
    await screen.findByText(/Không đếm được dữ liệu sẽ xoá/)
    expect(screen.queryByRole('dialog')).toBeNull()

    routes['get /zalo-personal/accounts/c1/purge-preview'] = wipePreview
    routes['post /zalo-personal/accounts/c1/purge'] = (config) => reply(config, 409, { success: false, code: 'so-lieu-da-doi', message: 'Dữ liệu vừa thay đổi.' })
    await openWipeStep2('Zalo Cũ', 'Xoá toàn bộ')
    await screen.findByText('Dữ liệu vừa thay đổi.')
  })

  it('Admin: đang xoá lịch sử vẫn nâng được lên xoá toàn bộ; xoá toàn bộ lỗi thì chỉ còn Thử lại', async () => {
    routes['get /zalo-personal/accounts'] = [
      account('c1', 'Zalo Đang', { purge: job('dang-xoa', { scope: 'lich-su' }) }),
      account('c2', 'Zalo Lỗi', { purge: job('loi', { scope: 'toan-bo' }) }),
    ]
    await open('Admin')
    expect(within(article('Zalo Đang')).getByText('Xoá toàn bộ')).toBeInTheDocument()
    expect(within(article('Zalo Lỗi')).queryByText('Xoá toàn bộ')).toBeNull()
    expect(within(article('Zalo Lỗi')).getByText('Thử lại')).toBeInTheDocument()
  })

  it('Admin: nhật ký có yêu cầu xoá và số đã xoá', async () => {
    routes['get /zalo-personal/accounts'] = []
    routes['get /zalo-personal/audit'] = [
      { at: '2026-12-16T09:05:00Z', action: 'XoaLichSuXong', actorName: 'Lan', accountDisplayName: 'Zalo Cũ', purgeConversations: 2, purgeMessages: 5 },
      { at: '2026-12-16T09:00:00Z', action: 'YeuCauXoaLichSu', actorName: 'Lan', accountDisplayName: 'Zalo Cũ' },
    ]
    await open('Admin')
    const audit = screen.getByTestId('zalo-audit')
    await act(async () => { audit.open = true; audit.dispatchEvent(new Event('toggle')) })
    await waitFor(() => expect(audit).toHaveTextContent('Lan yêu cầu xoá lịch sử chat (Zalo “Zalo Cũ”)'))
    expect(audit).toHaveTextContent('Lan đã xoá lịch sử chat (Zalo “Zalo Cũ”) · 2 hội thoại, 5 tin')
  })

  it('Nhân viên: nút chỉ khi là chủ duy nhất, có câu về hội thoại của người khác, không có số đếm; máy người khác thì nhờ Admin', async () => {
    routes['get /zalo-personal/me/permissions'] = { canPair: true, isAdmin: false }
    routes['get /zalo-personal/my-devices'] = [
      { id: 'd1', channelId: 'c1', canPurge: true, purge: null, name: 'Chrome', accountDisplayName: 'Zalo Tư Vấn', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: '2026-12-16T09:59:30Z', revokedAt: null, accountActive: true },
      { id: 'd2', channelId: 'c2', canPurge: false, purge: null, name: 'Chrome 2', accountDisplayName: 'Zalo Chung', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: null, revokedAt: null, accountActive: true },
      { id: 'd3', channelId: 'c3', canPurge: true, purge: null, name: 'Máy cũ', accountDisplayName: 'Zalo Cũ', createdAt: '2026-12-10T09:00:00Z', lastSeenAt: null, revokedAt: '2026-12-11T09:00:00Z', accountActive: false },
    ]
    await open('Reviewer')
    expect(calls).not.toContain('get /zalo-personal/accounts')
    await screen.findByTestId('my-zalo-account-c2')
    expect(within(screen.getByTestId('my-zalo-account-c2')).queryByText('Ngắt và xoá lịch sử chat')).toBeNull()
    expect(within(screen.getByTestId('my-zalo-account-c2')).getByTestId('my-zalo-purge-ask-admin')).toHaveTextContent('Có máy do người khác ghép. Nhờ Admin xoá lịch sử.')
    expect(within(screen.getByTestId('my-zalo-account-c3')).getByText('Xoá lịch sử chat')).toBeInTheDocument()

    fireEvent.click(within(screen.getByTestId('my-zalo-account-c1')).getByText('Ngắt và xoá lịch sử chat'))
    let dialog = screen.getByRole('dialog')
    expect(dialog).toHaveTextContent('kể cả hội thoại đang giao cho người khác')
    expect(dialog).toHaveTextContent('Sẽ xoá toàn bộ lịch sử chat của tài khoản này.')
    expect(within(dialog).queryByTestId('zalo-purge-counts')).toBeNull()
    fireEvent.click(within(dialog).getByText('Tiếp tục'))
    dialog = screen.getByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('Nhập để xác nhận'), { target: { value: 'Zalo Tư Vấn' } })
    await act(async () => { fireEvent.click(within(dialog).getByText('Xoá vĩnh viễn')) })
    await waitFor(() => expect(calls).toContain('post /zalo-personal/accounts/c1/purge {"confirmName":"Zalo Tư Vấn"}'))
  })

  it('Nhân viên: máy chủ từ chối (có máy người khác) thì hiện đúng lời của máy chủ', async () => {
    routes['get /zalo-personal/me/permissions'] = { canPair: true, isAdmin: false }
    routes['get /zalo-personal/my-devices'] = [
      { id: 'd1', channelId: 'c1', canPurge: true, purge: null, name: 'Chrome', accountDisplayName: 'Zalo A', createdAt: '2026-12-16T09:00:00Z', lastSeenAt: null, revokedAt: null, accountActive: true },
    ]
    routes['post /zalo-personal/accounts/c1/purge'] = (config) => reply(config, 403,
      { success: false, errorCode: 'co-may-cua-nguoi-khac', message: 'Tài khoản này có máy do người khác ghép. Nhờ Admin xoá.' })
    await open('Reviewer')
    fireEvent.click(await screen.findByText('Ngắt và xoá lịch sử chat'))
    fireEvent.click(within(screen.getByRole('dialog')).getByText('Tiếp tục'))
    fireEvent.change(within(screen.getByRole('dialog')).getByLabelText('Nhập để xác nhận'), { target: { value: 'Zalo A' } })
    await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByText('Xoá vĩnh viễn')) })
    expect(await screen.findByRole('alert')).toHaveTextContent('Tài khoản này có máy do người khác ghép. Nhờ Admin xoá.')
  })
})
