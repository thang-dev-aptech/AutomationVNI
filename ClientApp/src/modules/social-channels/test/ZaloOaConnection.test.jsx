import React from 'react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter, useLocation } from 'react-router-dom'
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest'
import PlatformsPage from '../pages/PlatformsPage'
import SocialChannelFormModal from '../components/SocialChannelFormModal'
import PostCreateForm from '../../posts/components/PostCreateForm'
import { zaloOaApi } from '../services/zaloOaApi'
import axiosInstance from '@/api/axiosInstance'
import { getSocialPlatformLabel } from '../constants/socialPlatform'

const mocks = vi.hoisted(() => ({
  isAdmin: true, canManage: true, channels: [], confirm: vi.fn(), success: vi.fn(), error: vi.fn(), refetchChannels: vi.fn(), refetchConnections: vi.fn(),
}))
vi.mock('@/shared/hooks/usePermissions', () => ({
  usePermissions: () => ({ canManageChannels: mocks.canManage, hasRole: (roles) => mocks.isAdmin && roles.includes('Admin') }),
}))
vi.mock('@/shared/stores/toastStore', () => ({ toast: { success: mocks.success, error: mocks.error, warning: vi.fn() } }))
vi.mock('@/shared/utils/confirmAction', () => ({ confirmAction: mocks.confirm, CONFIRM_MESSAGES: { deleteChannel: () => '' } }))
vi.mock('../hooks/useChannelGroups', () => ({ useChannelGroupAll: () => ({ data: [] }) }))
vi.mock('../hooks/useSocialChannels', () => {
  const mutation = () => ({ mutateAsync: vi.fn(), isPending: false })
  return {
    useCreateSocialChannel: mutation, useDeleteSocialChannel: mutation, useDisconnectSocialConnection: mutation,
    useMetaConnectUrl: mutation, useThreadsConnectUrl: mutation, useTikTokConnectUrl: mutation, useUpdateSocialChannel: mutation,
    useSocialConnections: () => ({ data: [], isLoading: false, refetch: mocks.refetchConnections }),
    useSocialChannelAll: () => ({ data: mocks.channels, isLoading: false, refetch: mocks.refetchChannels }),
  }
})
vi.mock('../components/ChannelGroupTab', () => ({ default: () => null }))

const envelope = (data) => ({ data: { success: true, data } })
const oa = (id, state, name = id) => ({ socialChannelId: id, state, name, oaId: `secret-${id}` })
const defer = () => { let resolve, reject; const promise = new Promise((a, b) => { resolve = a; reject = b }); return { promise, resolve, reject } }
const Location = () => { const location = useLocation(); return <span data-testid="location">{location.pathname}{location.search}</span> }
function show(url = '/platforms') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const result = render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[url]}><Location /><PlatformsPage /></MemoryRouter></QueryClientProvider>)
  return { ...result, client }
}
beforeEach(() => {
  vi.restoreAllMocks()
  mocks.isAdmin = true; mocks.canManage = true; mocks.channels = []
  mocks.confirm.mockReset(); mocks.success.mockReset(); mocks.error.mockReset(); mocks.refetchChannels.mockReset(); mocks.refetchConnections.mockReset()
  vi.spyOn(zaloOaApi, 'status').mockResolvedValue(envelope({ available: true, items: [] }))
  vi.spyOn(zaloOaApi, 'connect').mockResolvedValue(envelope({ available: true, url: 'https://example.test/oauth' }))
  vi.spyOn(zaloOaApi, 'disconnect').mockResolvedValue(envelope({ state: 'disconnected' }))
  vi.spyOn(zaloOaApi, 'redirect').mockImplementation(() => {})
})
afterEach(() => vi.restoreAllMocks())

describe('API Zalo OA', () => {
  it('gửi đúng phương thức và body', async () => {
    vi.restoreAllMocks()
    const g = vi.spyOn(axiosInstance, 'get').mockResolvedValue({})
    const p = vi.spyOn(axiosInstance, 'post').mockResolvedValue({})
    const d = vi.spyOn(axiosInstance, 'delete').mockResolvedValue({})
    await zaloOaApi.status(); await zaloOaApi.connect(); await zaloOaApi.connect('a'); await zaloOaApi.disconnect('a')
    expect(g).toHaveBeenCalledWith('/api/zalo-oa/status')
    expect(p).toHaveBeenNthCalledWith(1, '/api/zalo-oa/connect', { socialChannelId: null })
    expect(p).toHaveBeenNthCalledWith(2, '/api/zalo-oa/connect', { socialChannelId: 'a' })
    expect(d).toHaveBeenCalledWith('/api/zalo-oa/channels/a')
  })
  it.each(['ContentManager', 'Viewer'])('%s không gọi API dù có quyền quản lý kênh', async () => {
    mocks.isAdmin = false; mocks.canManage = true
    show('/platforms?zaloOa=connected')
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/platforms'))
    expect(screen.queryByRole('heading', { name: 'Zalo OA' })).not.toBeInTheDocument()
    expect(zaloOaApi.status).not.toHaveBeenCalled()
    expect(zaloOaApi.connect).not.toHaveBeenCalled()
    expect(zaloOaApi.disconnect).not.toHaveBeenCalled()
  })
})

describe('Giao diện Zalo OA', () => {
  it('ẩn khi đang tải và khi không đọc được trạng thái', async () => {
    const pending = defer(); zaloOaApi.status.mockReturnValueOnce(pending.promise)
    show(); expect(screen.queryByText(/Zalo/)).not.toBeInTheDocument()
    await act(async () => pending.reject(new Error('lỗi kỹ thuật')))
    expect(screen.queryByText(/Zalo/)).not.toBeInTheDocument()
    expect(screen.queryByText('lỗi kỹ thuật')).not.toBeInTheDocument()
  })
  it('đã bật mà tải lại lỗi thì báo lỗi và cho thử lại', async () => {
    const { client } = show(); await screen.findByRole('button', { name: 'Kết nối Zalo OA' })
    zaloOaApi.status.mockRejectedValueOnce(new Error('lỗi kỹ thuật'))
    await act(async () => { await client.refetchQueries({ queryKey: ['zalo-oa', 'status'] }) })
    expect(await screen.findByRole('alert')).toHaveTextContent('Không tải được Zalo OA')
    fireEvent.click(screen.getByRole('button', { name: 'Thử lại' }))
    expect(await screen.findByRole('button', { name: 'Kết nối Zalo OA' })).toBeInTheDocument()
  })
  it('máy chủ chưa bật thì không hiện gì về Zalo', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: false, items: [] }))
    show(); await waitFor(() => expect(zaloOaApi.status).toHaveBeenCalled())
    await act(async () => {})
    expect(screen.queryByText(/Zalo/)).not.toBeInTheDocument()
  })
  it('nhiều OA, đủ trạng thái và không lộ id', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: true, items: [oa('a', 'connected', 'OA A'), oa('b', 'reconnect', 'OA B'), oa('c', 'disconnected', 'OA C'), oa('d', 'other', 'OA D')] }))
    show(); await screen.findByText('OA A')
    const row = (name) => screen.getByText(name).closest('li')
    expect(row('OA A')).toHaveTextContent('Đã kết nối')
    expect(within(row('OA A')).getByRole('button', { name: 'Ngắt kết nối' })).toBeInTheDocument()
    expect(row('OA B')).toHaveTextContent('Cần kết nối lại')
    expect(within(row('OA B')).getByRole('button', { name: 'Kết nối lại' })).toBeInTheDocument()
    expect(within(row('OA B')).getByRole('button', { name: 'Ngắt kết nối' })).toBeInTheDocument()
    expect(row('OA C')).toHaveTextContent('Đã ngắt')
    expect(within(row('OA C')).queryByRole('button', { name: 'Ngắt kết nối' })).not.toBeInTheDocument()
    expect(row('OA D')).toHaveTextContent('Không rõ trạng thái')
    expect(within(row('OA D')).queryAllByRole('button')).toHaveLength(0)
    expect(screen.getByRole('button', { name: 'Kết nối thêm OA' })).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent('secret-a')
    expect(screen.getByRole('heading', { name: 'Zalo OA' }).compareDocumentPosition(screen.getByRole('heading', { name: 'Tài khoản đã kết nối' })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })
  it('không lặp kênh OA trong bảng kênh thủ công', async () => {
    mocks.channels = [{ id: 'a', pageName: 'Bản sao', platform: 6 }, { id: 'b', pageName: 'Page khác', platform: 1 }]
    zaloOaApi.status.mockResolvedValue(envelope({ available: true, items: [oa('a', 'connected', 'OA A')] }))
    show(); await screen.findByText('OA A')
    expect(screen.queryByText('Bản sao')).not.toBeInTheDocument()
    expect(screen.getByText('Page khác')).toBeInTheDocument()
    expect(getSocialPlatformLabel(6)).toBe('Zalo OA')
  })
})

describe('Kết nối và ngắt', () => {
  it('chuyển trang https, bấm đúp chỉ gửi một lần', async () => {
    const pending = defer(); zaloOaApi.connect.mockReturnValue(pending.promise)
    show(); const button = await screen.findByRole('button', { name: 'Kết nối Zalo OA' })
    act(() => { fireEvent.click(button); fireEvent.click(button) })
    await waitFor(() => expect(zaloOaApi.connect).toHaveBeenCalledTimes(1))
    expect(zaloOaApi.connect).toHaveBeenCalledWith(null)
    expect(button).toBeDisabled()
    await act(async () => pending.resolve(envelope({ available: true, url: 'https://example.test/connect' })))
    await waitFor(() => expect(zaloOaApi.redirect).toHaveBeenCalledWith('https://example.test/connect'))
  })
  it.each([{ available: true, url: 'http://example.test' }, { available: true, url: 'không phải URL' }, { available: false, url: 'https://example.test' }])('từ chối phản hồi kết nối không hợp lệ %#', async (result) => {
    zaloOaApi.connect.mockResolvedValue(envelope(result)); show()
    fireEvent.click(await screen.findByRole('button', { name: 'Kết nối Zalo OA' }))
    await waitFor(() => expect(mocks.error).toHaveBeenCalled())
    expect(zaloOaApi.redirect).not.toHaveBeenCalled()
  })
  it('lỗi kết nối hiện thông báo ngắn và không chuyển trang', async () => {
    zaloOaApi.connect.mockRejectedValue(new Error('mã kỹ thuật'))
    show(); fireEvent.click(await screen.findByRole('button', { name: 'Kết nối Zalo OA' }))
    await waitFor(() => expect(mocks.error).toHaveBeenCalledWith('Không thể kết nối Zalo OA. Vui lòng thử lại.'))
    expect(zaloOaApi.redirect).not.toHaveBeenCalled()
  })
  it('kết nối lại gửi đúng id', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: true, items: [oa('id-2', 'reconnect', 'OA B')] }))
    show(); fireEvent.click(await screen.findByRole('button', { name: 'Kết nối lại' }))
    await waitFor(() => expect(zaloOaApi.connect).toHaveBeenCalledWith('id-2'))
  })
  it('huỷ ngắt, xác nhận ngắt và tải lại', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: true, items: [oa('a', 'connected', 'OA A')] }))
    const { client } = show(); const invalidate = vi.spyOn(client, 'invalidateQueries')
    const button = await screen.findByRole('button', { name: 'Ngắt kết nối' })
    mocks.confirm.mockReturnValueOnce(false).mockReturnValueOnce(true)
    fireEvent.click(button); expect(zaloOaApi.disconnect).not.toHaveBeenCalled()
    expect(mocks.confirm).toHaveBeenCalledWith(expect.stringMatching(/OA A.*không nhận và không gửi/))
    fireEvent.click(button)
    await waitFor(() => expect(zaloOaApi.disconnect).toHaveBeenCalledWith('a'))
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['social-channels'] }))
    await waitFor(() => expect(zaloOaApi.status.mock.calls.length).toBeGreaterThanOrEqual(2))
    expect(mocks.success).toHaveBeenCalledWith('Đã ngắt kết nối Zalo OA')
  })
  it('ngắt thất bại giữ trạng thái và báo lỗi', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: true, items: [oa('a', 'connected', 'OA A')] }))
    zaloOaApi.disconnect.mockRejectedValue(new Error('lỗi nội bộ')); mocks.confirm.mockReturnValue(true)
    show(); fireEvent.click(await screen.findByRole('button', { name: 'Ngắt kết nối' }))
    await waitFor(() => expect(mocks.error).toHaveBeenCalled())
    expect(screen.getByText('Đã kết nối')).toBeInTheDocument()
    expect(zaloOaApi.status).toHaveBeenCalledTimes(1)
  })
  it('menu provider Zalo dùng luồng OA khi sẵn sàng', async () => {
    show(); await screen.findByRole('button', { name: 'Kết nối Zalo OA' })
    fireEvent.click(screen.getByRole('button', { name: '+ Connect' }))
    fireEvent.click(screen.getByRole('button', { name: /Zalo\s*Kết nối Zalo OA/ }))
    await waitFor(() => expect(zaloOaApi.connect).toHaveBeenCalledWith(null))
  })
  it('menu không có Zalo khi server chưa bật', async () => {
    zaloOaApi.status.mockResolvedValue(envelope({ available: false, items: [] })); show()
    await waitFor(() => expect(zaloOaApi.status).toHaveBeenCalled())
    fireEvent.click(screen.getByRole('button', { name: '+ Connect' }))
    expect(screen.getByRole('button', { name: /Threads/ })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Zalo/ })).not.toBeInTheDocument()
  })
  it('menu không có Zalo với người không phải Admin', () => {
    mocks.isAdmin = false; mocks.canManage = true
    show(); fireEvent.click(screen.getByRole('button', { name: '+ Connect' }))
    expect(screen.queryByRole('button', { name: /Zalo/ })).not.toBeInTheDocument()
    expect(zaloOaApi.status).not.toHaveBeenCalled()
  })
  it('form tạo không cho chọn Zalo, nhưng form sửa Zalo vẫn hiện và khoá', () => {
    const { rerender } = render(<SocialChannelFormModal open defaultPlatform={6} onClose={() => {}} />)
    const createSelect = screen.getByLabelText('Nền tảng')
    expect(within(createSelect).queryByRole('option', { name: 'Zalo OA' })).not.toBeInTheDocument()
    expect(createSelect).toHaveValue('1')
    rerender(<SocialChannelFormModal open initialData={{ id: 'zalo', platform: 6 }} onClose={() => {}} />)
    const editSelect = screen.getByLabelText('Nền tảng')
    expect(editSelect).toBeDisabled()
    expect(editSelect).toHaveValue('6')
    expect(within(editSelect).getByRole('option', { name: 'Zalo OA' })).toBeInTheDocument()
  })
})

describe('Callback và form đăng bài', () => {
  it.each([['connected', 'Đã kết nối Zalo OA'], ['failed', 'Kết nối Zalo OA thất bại']])('callback %s hiện toast và xoá query', async (status, message) => {
    show(`/platforms?zaloOa=${status}`)
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent(/^\/platforms$/))
    expect(status === 'connected' ? mocks.success : mocks.error).toHaveBeenCalledWith(message)
    if (status === 'connected') expect(mocks.refetchChannels).toHaveBeenCalled()
  })
  it('không đưa kênh Zalo vào form tạo bài', () => {
    render(<PostCreateForm channels={[{ id: 'fb', pageName: 'Facebook Page', platform: 1 }, { id: 'zalo', pageName: 'Không đăng OA', platform: 6 }]} />)
    fireEvent.click(screen.getByRole('button', { name: 'Chọn page' }))
    expect(screen.getByText('Facebook Page')).toBeInTheDocument()
    expect(screen.queryByText('Không đăng OA')).not.toBeInTheDocument()
  })
})
