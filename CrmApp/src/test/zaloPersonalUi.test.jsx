import React from 'react'
import { MemoryRouter } from 'react-router-dom'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import SettingsFeature from '../features/settings/SettingsFeature'
import InboxDetail from '../features/inbox/components/InboxDetail'
import InboxList from '../features/inbox/components/InboxList'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'

const NOW = Date.parse('2026-12-11T10:00:00Z')
const device = (id, extra) => ({ id, name: `Chrome ${id}`, createdAt: '2026-12-10T01:00:00Z', lastSeenAt: null, revokedAt: null, ...extra })
const account = (devices, extra) => ({ channelId: 'c1', zaloUserId: 'u1', displayName: 'Zalo Tư vấn', isActive: true, devices, ...extra })

describe('cài đặt Zalo cá nhân', () => {
  const adapter = crmApi.defaults.adapter
  let accounts
  let calls
  const reply = (config, status, data) => {
    const response = { data, status, headers: { date: new Date(NOW).toUTCString() }, config }
    return status < 400 ? Promise.resolve(response) : Promise.reject(Object.assign(new Error(String(status)), { config, response }))
  }
  beforeEach(() => {
    localStorage.clear()
    accounts = [account([device('d1', { lastSeenAt: '2026-12-11T09:59:00Z' }), device('d2', { lastSeenAt: '2026-12-11T09:57:30Z' }),
      device('d3'), device('d5', { createdAt: '2026-12-11T09:59:30Z' }), device('d4', { revokedAt: '2026-12-10T02:00:00Z' })])]
    calls = []
    crmApi.defaults.adapter = (config) => {
      calls.push(`${config.method} ${config.url}`)
      if (config.url === '/zalo-personal/accounts' && config.method === 'get')
        return Array.isArray(accounts) ? reply(config, 200, { success: true, data: accounts }) : reply(config, accounts, {})
      if (config.url === '/zalo-personal/pairing-codes')
        return reply(config, 200, { success: true, data: { code: 'ABCD-EFGH', expiresAt: '2026-12-11T10:10:00Z' } })
      return reply(config, 200, { success: true, data: {} })
    }
  })
  afterEach(() => { cleanup(); vi.useRealTimers(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const open = async (role = 'Admin') => {
    useAuthStore.getState().setAuth('t', { id: 'u', roles: [role] })
    render(<SettingsFeature />)
    await act(async () => {})
    await act(async () => {})
  }
  const openTab = async () => { await open(); fireEvent.click(await screen.findByTestId('tab-zalo-personal')); await act(async () => {}) }

  it('cờ tắt (404) thì không hiện gì; người không phải Admin thì không hỏi máy chủ', async () => {
    accounts = 404
    await open()
    expect(calls).toContain('get /zalo-personal/accounts')
    expect(screen.queryByTestId('tab-zalo-personal')).toBeNull()
    cleanup()
    calls.length = 0
    accounts = []
    await open('ContentManager')
    // Người không phải Admin chỉ hỏi mình có quyền Ghép Zalo cá nhân không; không có quyền thì không hiện mục.
    expect(calls).toEqual(['get /zalo-personal/me/permissions'])
    expect(screen.queryByTestId('tab-zalo-personal')).toBeNull()
  })

  it('quá 2 phút không có tín hiệu thì báo mất kết nối kèm giờ cuối, tính theo giờ máy chủ', async () => {
    await openTab()
    expect(screen.getByTestId('zalo-device-d1')).toHaveTextContent('Đang kết nối')
    expect(screen.getByTestId('zalo-device-d2')).toHaveTextContent('Mất kết nối')
    expect(screen.getByTestId('zalo-device-d2')).toHaveTextContent('16:57')
    expect(screen.getByTestId('zalo-device-d3')).toHaveTextContent('Chưa kết nối')
    expect(screen.getByTestId('zalo-device-d3')).toHaveTextContent('chưa nhận tín hiệu nào')
    expect(screen.getByTestId('zalo-device-d5')).toHaveTextContent('Chưa có tín hiệu')
    expect(screen.getByTestId('zalo-device-d5')).not.toHaveTextContent('Chưa kết nối')
    expect(screen.getByText('Thiết bị đã thu hồi (1)')).toBeInTheDocument()
    expect(within(screen.getByTestId('zalo-device-d4')).queryByRole('button')).toBeNull()
  })

  it('tạo mã ghép nối, hiện địa chỉ CRM và hạn dùng; ghép xong thì cất mã', async () => {
    await openTab()
    vi.useFakeTimers({ now: Date.now() })
    await act(async () => { fireEvent.click(screen.getByText('Tạo mã ghép nối')) })
    const panel = screen.getByTestId('zalo-pairing-code')
    expect(panel).toHaveTextContent('ABCD-EFGH')
    expect(panel).toHaveTextContent(window.location.origin)
    expect(panel).toHaveTextContent('17:10')
    await act(async () => { await vi.advanceTimersByTimeAsync(6000) })
    expect(screen.getByTestId('zalo-pairing-code')).toBeInTheDocument()
    accounts = [account([...accounts[0].devices, device('d9', { lastSeenAt: '2026-12-11T10:00:00Z' })])]
    await act(async () => { await vi.advanceTimersByTimeAsync(6000) })
    expect(screen.queryByTestId('zalo-pairing-code')).toBeNull()
    expect(screen.getByRole('status')).toHaveTextContent('Đã ghép nối thiết bị mới cho “Zalo Tư vấn”')
  })

  it('mã hết hạn thì không còn hiện mã', async () => {
    await openTab()
    vi.useFakeTimers({ now: Date.now() })
    await act(async () => { fireEvent.click(screen.getByText('Tạo mã ghép nối')) })
    await act(async () => { await vi.advanceTimersByTimeAsync(10 * 60 * 1000 + 6000) })
    expect(screen.queryByText('ABCD-EFGH')).toBeNull()
    expect(screen.getByRole('status')).toHaveTextContent('hết hạn')
  })

  it('thu hồi thiết bị và ngắt tài khoản đều phải xác nhận', async () => {
    await openTab()
    fireEvent.click(within(screen.getByTestId('zalo-device-d1')).getByText('Thu hồi'))
    expect(calls.some((x) => x.startsWith('delete'))).toBe(false)
    await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByText('Thu hồi')) })
    await waitFor(() => expect(calls).toContain('delete /zalo-personal/devices/d1'))
    fireEvent.click(screen.getByText('Ngắt tài khoản'))
    await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByText('Ngắt tài khoản')) })
    await waitFor(() => expect(calls).toContain('delete /zalo-personal/accounts/c1'))
  })

  it('máy chủ tắt tính năng lúc đang mở thì mục này biến mất và quay về hồ sơ', async () => {
    await openTab()
    accounts = 404
    await act(async () => { fireEvent.click(screen.getByText('Tải lại')) })
    await waitFor(() => expect(screen.queryByTestId('tab-zalo-personal')).toBeNull())
    expect(screen.queryByTestId('settings-zalo-personal-pane')).toBeNull()
    expect(screen.getByTestId('settings-profile-pane')).toBeVisible()
  })

  it('mở mục này thì hỏi lại trạng thái ngay, không dùng dữ liệu từ lúc mở Cài đặt', async () => {
    await open()
    accounts = [account([device('d1', { lastSeenAt: '2026-12-11T09:00:00Z' })])]
    fireEvent.click(screen.getByTestId('tab-zalo-personal'))
    await waitFor(() => expect(screen.getByTestId('zalo-device-d1')).toHaveTextContent('Mất kết nối'))
  })

  it('hiện ảnh và trạng thái số của chính tài khoản; số đầy đủ bị che, bấm mới hiện, đổi mục thì che lại', async () => {
    const profile = (extra) => ({ avatarUrl: 'https://s120-ava-talk.zadn.vn/fake/a.jpg', avatarObservedAt: '2026-12-11T09:00:00Z', phoneStatus: 'full',
      phoneE164: '+84912345678', phoneObservedAt: '2026-12-11T09:00:00Z', updatedAt: '2026-12-11T09:30:00Z', ...extra }) // số giả
    accounts = [account([device('d1', { lastSeenAt: '2026-12-11T09:59:00Z' })], { profile: profile() }),
      account([], { channelId: 'c2', displayName: 'Zalo Hỗ trợ', profile: profile({ avatarUrl: null, phoneStatus: 'hidden', phoneE164: null }) }),
      account([], { channelId: 'c3', displayName: 'Zalo Ba', profile: profile({ phoneStatus: 'missing', phoneE164: null }) }),
      account([], { channelId: 'c4', displayName: 'Zalo Bốn', profile: profile({ phoneStatus: 'unverified', phoneE164: null }) }),
      account([], { channelId: 'c5', displayName: 'Zalo Năm', profile: null }),
      account([], { channelId: 'c6', displayName: 'Zalo Đã Ngắt', isActive: false, profile: null })]
    await openTab()
    const first = screen.getByTestId('zalo-profile-c1')
    const img = first.querySelector('img')
    expect(img).toHaveAttribute('src', 'https://s120-ava-talk.zadn.vn/fake/a.jpg')
    expect(img).toHaveAttribute('referrerpolicy', 'no-referrer')
    expect(first).toHaveTextContent('+84 ••• ••• 678')
    expect(first).not.toHaveTextContent('912')
    expect(first).toHaveTextContent('16:30')
    fireEvent.click(within(first).getByRole('button', { name: 'Hiện số' }))
    expect(first).toHaveTextContent('+84 912 345 678')
    fireEvent.error(img) // ảnh không tải được: về chữ cái đầu
    expect(first.querySelector('img')).toBeNull()
    expect(first).toHaveTextContent('TV')
    expect(screen.getByTestId('zalo-profile-c2')).toHaveTextContent('Zalo đã ẩn số')
    expect(screen.getByTestId('zalo-profile-c2').querySelector('img')).toBeNull()
    expect(screen.getByTestId('zalo-profile-c3')).toHaveTextContent('Zalo chưa cung cấp số')
    expect(screen.getByTestId('zalo-profile-c4')).toHaveTextContent('Chưa xác minh được số')
    expect(screen.getByTestId('zalo-profile-c5')).toHaveTextContent('Chưa nhận thông tin ảnh và số')
    expect(screen.queryByTestId('zalo-profile-c6')).toBeNull()
    // Rời mục rồi quay lại: số đầy đủ che lại.
    fireEvent.click(screen.getByTestId('tab-profile'))
    await act(async () => {})
    fireEvent.click(screen.getByTestId('tab-zalo-personal'))
    await act(async () => {})
    expect(screen.getByTestId('zalo-profile-c1')).toHaveTextContent('+84 ••• ••• 678')
    expect(screen.getByTestId('zalo-profile-c1')).not.toHaveTextContent('912')
  })

  it('tải lỗi thì báo và giữ danh sách cũ', async () => {
    await openTab()
    accounts = 500
    fireEvent.click(screen.getByText('Tải lại'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Không tải được')
    expect(screen.getByTestId('zalo-device-d1')).toBeInTheDocument()
  })
})

describe('hội thoại Zalo cá nhân', () => {
  const replyPolicy = { state: 'Blocked', reasonCode: 'ZaloPersonalReplyInZalo' }
  const item = { id: 'z1', kind: 1, platform: 6, displayName: 'Khách Z', channelName: 'Zalo Tư vấn', status: 1, unreadCount: 0, tags: [], canReply: false, replyPolicy }
  const detail = (extra) => ({ kind: 1, tags: [], conversation: { id: 'z1', canReply: false, replyPolicy, conversationKind: 0, messages: [{ id: 'm', text: 'chào', isFromPage: false, sentAt: '2026-12-11T09:00:00Z' }], ...extra } })
  beforeEach(() => {
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
    useAuthStore.getState().setAuth('t', { id: 'u', roles: ['Reviewer'] })
  })
  afterEach(() => { cleanup(); vi.restoreAllMocks(); useAuthStore.getState().clearAuth() })

  it.each([[0, false], [1, true]])('thay ô trả lời bằng hướng dẫn trả lời trong Zalo (nhóm = %s)', async (conversationKind, group) => {
    render(<MemoryRouter><InboxDetail item={item} detail={detail({ conversationKind })} canCare /></MemoryRouter>)
    await act(async () => {})
    expect(screen.getByText('Zalo cá nhân')).toBeInTheDocument()
    expect(Boolean(screen.queryByText('Nhóm Zalo'))).toBe(group)
    expect(screen.getByTestId('zalo-personal-reply-guide')).toHaveTextContent('Trả lời trong Zalo')
    expect(screen.getByRole('link', { name: /Mở Zalo Web/ })).toHaveAttribute('href', 'https://chat.zalo.me/')
    for (const id of ['reply-form', 'btn-ai-suggest', 'zalo-reply-notice', 'btn-schedule-send']) expect(screen.queryByTestId(id)).toBeNull()
  })

  it('Zalo OA vẫn giữ ô trả lời; danh sách phân biệt hai loại', async () => {
    const oa = { ...item, id: 'z2', replyPolicy: { state: 'Allowed' } }
    render(<MemoryRouter><InboxDetail item={oa} detail={{ kind: 1, tags: [], conversation: { id: 'z2', canReply: true, replyPolicy: oa.replyPolicy, messages: [] } }} canCare /></MemoryRouter>)
    await act(async () => {})
    expect(screen.getByTestId('reply-form')).toBeInTheDocument()
    expect(screen.queryByText('Zalo cá nhân')).toBeNull()
    cleanup()
    render(<InboxList items={[item, oa]} />)
    expect(screen.getByTestId('conv-source-z1')).toHaveAttribute('title', 'Zalo cá nhân')
    expect(screen.getByTestId('conv-source-z2')).toHaveAttribute('title', 'Zalo OA')
  })
})
