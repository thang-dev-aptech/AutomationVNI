import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { createZaloRequestId } from '../features/inbox/components/zaloReply'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'
import crmApi from '../api/crmApi'
import { toast } from '../shared/utils/toast'

const captured = vi.hoisted(() => ({ props: null }))
vi.mock('../features/inbox/components/InboxDetail', async (importOriginal) => {
  const actual = await importOriginal()
  const Real = actual.default
  return { ...actual, default: (props) => { captured.props = props; return <Real {...props} /> } }
})

const item = { id: 'za', kind: 1, platform: 6, displayName: 'Khách A', status: 1, tags: [] }
const policy = (changes = {}) => ({ state: 'Allowed', deliveryState: null, directFeeWarning: false, ...changes })
const detail = (replyPolicy = policy(), messages = []) => ({ conversation: { canReply: true, isReplyWindowOpen: true, replyPolicy, messages } })
const error = (errorCode, status = 400, message = 'Thông báo từ máy chủ') => ({ response: { status, data: { errorCode, message } } })
const deferred = () => {
  let resolve, reject
  const promise = new Promise((yes, no) => { resolve = yes; reject = no })
  return { promise, resolve, reject }
}
const tree = (props) => <MemoryRouter><InboxDetail item={item} detail={detail()} canCare isReadOnly={false} {...props} /></MemoryRouter>
const type = (text) => fireEvent.change(screen.getByTestId('reply-input'), { target: { value: text } })
const submit = () => fireEvent.submit(screen.getByTestId('reply-form'))
const confirm = (label) => fireEvent.click(screen.getByRole('button', { name: label }))

beforeEach(() => {
  vi.restoreAllMocks()
  useAuthStore.getState().setAuth('token', { id: 'u', roles: ['Reviewer'] })
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(toast, 'error').mockImplementation(() => {})
  vi.spyOn(toast, 'success').mockImplementation(() => {})
})
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks() })

describe('Mã yêu cầu và hợp đồng API', () => {
  it('giữ body Facebook, thêm options cho Zalo', async () => {
    const post = vi.spyOn(crmApi, 'post').mockResolvedValue({ data: {} })
    await inboxApi.sendMessage('x', 'chào')
    expect(post).toHaveBeenLastCalledWith('/PageMessage/x/send', { text: 'chào' })
    await inboxApi.sendMessage('x', 'chào', { clientRequestId: 'id', acknowledgeFee: true })
    expect(post).toHaveBeenLastCalledWith('/PageMessage/x/send', { text: 'chào', clientRequestId: 'id', acknowledgeFee: true })
  })
  it('tạo UUID bằng getRandomValues khi thiếu randomUUID', () => {
    vi.stubGlobal('crypto', { getRandomValues: (bytes) => { bytes.fill(1); return bytes } })
    expect(createZaloRequestId()).toMatch(/^01010101-0101-4101-8101-010101010101$/)
  })
  it.each([{}, error('ERR', 500), error('ERR', 408)])('dùng lại ID khi mất kết nối hoặc lỗi máy chủ %#', async (err) => {
    const send = vi.fn().mockRejectedValueOnce(err).mockRejectedValueOnce(err).mockResolvedValueOnce({})
    render(tree({ onSendReply: send }))
    type('  Nội dung  '); submit()
    await screen.findByTestId('zalo-send-error')
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    expect(send.mock.calls[0][2].clientRequestId).toBe(send.mock.calls[1][2].clientRequestId)
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(3))
    await waitFor(() => expect(screen.getByTestId('reply-input')).toHaveValue(''))
    type('Nội dung'); submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(4))
    expect(send.mock.calls[3][2].clientRequestId).not.toBe(send.mock.calls[0][2].clientRequestId)
  })
  it('lỗi chặn trước khi gửi xoá ID cũ', async () => {
    const localError = Object.assign(new Error('Hội thoại chưa xác nhận được quyền trả lời'), { notSent: true })
    const send = vi.fn().mockRejectedValueOnce({}).mockRejectedValueOnce(localError).mockResolvedValue({})
    render(tree({ onSendReply: send }))
    type('Dạ'); submit(); await screen.findByTestId('zalo-send-error')
    const previousId = send.mock.calls[0][2].clientRequestId
    submit(); await waitFor(() => expect(screen.getByTestId('zalo-send-error')).toHaveTextContent(localError.message))
    expect(screen.getByTestId('reply-input')).toHaveValue('Dạ')
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(3))
    expect(send.mock.calls[2][2].clientRequestId).not.toBe(previousId)
  })
  it('lỗi chặn tại chỗ không tạo lượt chờ đối chiếu', async () => {
    const send = vi.fn().mockRejectedValue(Object.assign(new Error('Chưa gửi'), { notSent: true }))
    const { rerender } = render(tree({ onSendReply: send }))
    type('Dạ'); submit(); expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Chưa gửi')
    rerender(tree({ detail: detail(policy(), [{ id: 'other', text: 'Dạ', isFromPage: true }]), onSendReply: send }))
    await act(async () => {})
    expect(screen.getByTestId('reply-input')).toHaveValue('Dạ')
    expect(toast.success).not.toHaveBeenCalled()
  })
  it('ID mới sau 4xx và khi nội dung đổi sau lỗi mạng', async () => {
    const send = vi.fn().mockRejectedValueOnce(error('OTHER')).mockRejectedValueOnce({}).mockResolvedValue({})
    render(tree({ onSendReply: send }))
    type('một'); submit(); await screen.findByTestId('zalo-send-error')
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    await screen.findByTestId('zalo-send-error')
    type('hai'); submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(3))
    expect(new Set(send.mock.calls.map(c => c[2].clientRequestId)).size).toBe(3)
  })
  it('ID mới khi lượt xác nhận khác, giữ ID khi cùng lượt bị lỗi mạng', async () => {
    const send = vi.fn().mockRejectedValue({})
    const d1 = detail(policy({ state: 'DeliveryUncertain', uncertainAttemptId: 'one' }))
    const { rerender } = render(tree({ detail: d1, onSendReply: send }))
    type('tin'); submit(); confirm('Vẫn gửi'); await screen.findByTestId('zalo-send-error')
    submit(); confirm('Vẫn gửi'); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    expect(send.mock.calls[1][2].clientRequestId).toBe(send.mock.calls[0][2].clientRequestId)
    rerender(tree({ detail: detail(policy({ state: 'DeliveryUncertain', uncertainAttemptId: 'two' })), onSendReply: send }))
    submit(); confirm('Vẫn gửi'); await waitFor(() => expect(send).toHaveBeenCalledTimes(3))
    expect(send.mock.calls[2][2].clientRequestId).not.toBe(send.mock.calls[1][2].clientRequestId)
  })
})

describe('Xác nhận gửi', () => {
  it('không xác nhận khi thiếu mã lượt tin chưa rõ', () => {
    const send = vi.fn()
    render(tree({ detail: detail(policy({ state: 'DeliveryUncertain' })), onSendReply: send }))
    type('x'); submit()
    expect(screen.getByTestId('zalo-send-error')).toHaveTextContent('Chưa xác định được tin trước')
    expect(send).not.toHaveBeenCalled()
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })
  it('không gửi nội dung vượt giới hạn', () => {
    const send = vi.fn(); render(tree({ onSendReply: send }))
    type('x'.repeat(2001)); submit()
    expect(screen.getByTestId('zalo-send-error')).toHaveTextContent('2001')
    expect(send).not.toHaveBeenCalled()
  })
  it('huỷ phí không gửi; xác nhận gửi đúng cờ', async () => {
    const send = vi.fn().mockResolvedValue({})
    render(tree({ detail: detail(policy({ directFeeWarning: true })), onSendReply: send }))
    type('phí'); submit(); expect(screen.getByRole('dialog')).toHaveTextContent('Khách nhắn lần cuối đã hơn 48 giờ nên Zalo có thể tính phí tin này.')
    confirm('Huỷ'); expect(send).not.toHaveBeenCalled()
    submit(); confirm('Đồng ý và gửi')
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1))
    expect(send.mock.calls[0][2]).toEqual({ clientRequestId: expect.any(String), acknowledgeFee: true })
  })
  it('lưu attempt và phí khi mở dù policy đổi trước xác nhận', async () => {
    const send = vi.fn().mockResolvedValue({})
    const { rerender } = render(tree({ detail: detail(policy({ state: 'DeliveryUncertain', directFeeWarning: true, uncertainAttemptId: 'old' })), onSendReply: send }))
    type('x'); submit()
    expect(screen.getByRole('dialog')).toHaveTextContent('hai lần')
    expect(screen.getByRole('dialog')).toHaveTextContent('Khách nhắn lần cuối đã hơn 48 giờ nên Zalo có thể tính phí tin này.')
    rerender(tree({ detail: detail(policy({ state: 'DeliveryUncertain', uncertainAttemptId: 'new' })), onSendReply: send }))
    confirm('Vẫn gửi')
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1))
    expect(send.mock.calls[0][2]).toEqual({ clientRequestId: expect.any(String), acknowledgeFee: true, confirmUncertain: true, uncertainAttemptId: 'old' })
  })
  it('hai submit cùng nhịp chỉ gọi một API', async () => {
    const request = deferred(); const send = vi.fn(() => request.promise)
    render(tree({ onSendReply: send })); type('x')
    act(() => { submit(); submit() })
    expect(send).toHaveBeenCalledTimes(1)
    await act(async () => request.resolve({}))
  })
})

describe('Lỗi gửi và đối chiếu tin', () => {
  it('yêu cầu phí từ server mở xác nhận một lần và giữ chữ', async () => {
    const send = vi.fn().mockRejectedValue(error('ZALO_FEE_ACKNOWLEDGEMENT_REQUIRED'))
    render(tree({ onSendReply: send })); type('nội dung'); submit()
    const dialog = await screen.findByRole('dialog')
    expect(dialog).toHaveTextContent('tính phí')
    expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument()
    confirm('Đồng ý và gửi')
    expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Thông báo từ máy chủ')
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(screen.getByTestId('reply-input')).toHaveValue('nội dung')
  })
  it.each([
    ['ZALO_UNCERTAIN_ALREADY_RESOLVED', 'Tin trước đã có kết quả'],
    ['ZALO_SEND_IN_PROGRESS', 'Một tin khác đang được gửi'],
    ['OTHER', 'Thông báo từ máy chủ'],
  ])('hiện lỗi %s và xoá khi sửa', async (code, message) => {
    render(tree({ onSendReply: vi.fn().mockRejectedValue(error(code)) }))
    type('x'); submit(); expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent(message)
    expect(screen.getByTestId('reply-input')).toHaveValue('x')
    type('xy'); expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument()
  })
  it('lỗi chưa rõ chỉ hiện riêng khi tải lại thất bại', async () => {
    const failed = error('ZALO_DELIVERY_UNCERTAIN'); failed.zaloRefreshSucceeded = false
    const send = vi.fn().mockRejectedValueOnce(failed).mockRejectedValueOnce({ ...failed, zaloRefreshSucceeded: true })
    render(tree({ onSendReply: send })); type('x'); submit()
    expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Chưa rõ khách đã nhận')
    submit(); await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    await waitFor(() => expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument())
  })
  it('đóng lỗi bằng nút đóng', async () => {
    render(tree({ onSendReply: vi.fn().mockRejectedValue(error('OTHER')) })); type('x'); submit()
    const banner = await screen.findByTestId('zalo-send-error')
    const close = within(banner).getByRole('button', { name: 'Đóng thông báo' })
    expect(banner).toHaveClass('crm-zalo-send-error')
    expect(close.querySelector('svg.lucide-x')).not.toBeNull()
    fireEvent.click(close)
    expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument()
  })
  it('tin mới trùng nội dung xoá nháp và đóng xác nhận', async () => {
    const send = vi.fn().mockRejectedValue({})
    const before = [{ id: 'old', text: 'x', isFromPage: true }]
    const { rerender } = render(tree({ detail: detail(policy(), before), onSendReply: send }))
    type('x'); submit(); await screen.findByTestId('zalo-send-error')
    rerender(tree({ detail: detail(policy({ state: 'DeliveryUncertain', uncertainAttemptId: 'a' }), before), onSendReply: send }))
    submit(); expect(screen.getByRole('dialog')).toBeInTheDocument()
    rerender(tree({ detail: detail(policy(), [...before, { id: 'new', text: ' x ', isFromPage: true }]), onSendReply: send }))
    await waitFor(() => expect(screen.getByTestId('reply-input')).toHaveValue(''))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(toast.success).toHaveBeenCalledWith('Tin trước đã tới khách.')
  })
  it.each([false, true])('tin tới rồi gửi lại cùng chữ tạo ID mới (đã sửa nháp: %s)', async (editDraft) => {
    const send = vi.fn().mockRejectedValueOnce({}).mockResolvedValue({})
    const { rerender } = render(tree({ detail: detail(), onSendReply: send }))
    type('Dạ'); submit(); await screen.findByTestId('zalo-send-error')
    const oldId = send.mock.calls[0][2].clientRequestId
    if (editDraft) type('Nội dung khác')
    rerender(tree({ detail: detail(policy(), [{ id: 'arrived', text: 'Dạ', isFromPage: true }]), onSendReply: send }))
    if (editDraft) await act(async () => {})
    else await waitFor(() => expect(screen.getByTestId('reply-input')).toHaveValue(''))
    type('Dạ'); submit()
    await waitFor(() => expect(send).toHaveBeenCalledTimes(2))
    expect(send.mock.calls[1][2].clientRequestId).not.toBe(oldId)
  })
  it('không xoá khi nhân viên sửa nháp hoặc tin cũ trùng', async () => {
    const before = [{ id: 'old', text: 'x', isFromPage: true }]
    const { rerender } = render(tree({ detail: detail(policy(), before), onSendReply: vi.fn().mockRejectedValue({}) }))
    type('x'); submit(); await screen.findByTestId('zalo-send-error')
    rerender(tree({ detail: detail(policy(), before), onSendReply: vi.fn() }))
    expect(screen.getByTestId('reply-input')).toHaveValue('x')
    type('đã sửa')
    rerender(tree({ detail: detail(policy(), [...before, { id: 'new', text: 'x', isFromPage: true }]), onSendReply: vi.fn() }))
    await act(async () => {})
    expect(screen.getByTestId('reply-input')).toHaveValue('đã sửa')
    expect(toast.success).not.toHaveBeenCalled()
  })
  it('rời hội thoại khi gửi lỗi chỉ toast kèm tên khách', async () => {
    const request = deferred(); const send = vi.fn(() => request.promise)
    const { rerender } = render(tree({ onSendReply: send })); type('x'); submit()
    rerender(tree({ item: { ...item, id: 'other', displayName: 'Khách B' }, onSendReply: send }))
    await act(async () => request.reject(error('OTHER')))
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('Khách A'))
    expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument()
  })
  it('Facebook vẫn alert khi lỗi', async () => {
    const alert = vi.spyOn(window, 'alert').mockImplementation(() => {})
    render(tree({ item: { ...item, platform: 1 }, detail: { conversation: { canReply: true, isReplyWindowOpen: true, messages: [] } }, onSendReply: vi.fn().mockRejectedValue(new Error('lỗi')) }))
    type('x'); submit(); await waitFor(() => expect(alert).toHaveBeenCalledWith('Lỗi gửi phản hồi: lỗi'))
  })
})

describe('Theo dõi trạng thái', () => {
  it('chỉ làm mới 10 giây khi tab hiện và dừng khi trạng thái hết', async () => {
    vi.useFakeTimers()
    let visible = 'visible'
    vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visible)
    const refresh = vi.fn()
    const { rerender, unmount } = render(tree({ detail: detail(policy({ deliveryState: 'Sending' })), onRefreshDetail: refresh }))
    await act(async () => vi.advanceTimersByTime(10000)); expect(refresh).toHaveBeenCalledTimes(1)
    visible = 'hidden'; fireEvent(document, new Event('visibilitychange'))
    await act(async () => vi.advanceTimersByTime(20000)); expect(refresh).toHaveBeenCalledTimes(1)
    visible = 'visible'; fireEvent(document, new Event('visibilitychange'))
    rerender(tree({ detail: detail(policy({ deliveryState: 'Uncertain' })), onRefreshDetail: refresh }))
    await act(async () => vi.advanceTimersByTime(10000)); expect(refresh).toHaveBeenCalledTimes(2)
    rerender(tree({ detail: detail(), onRefreshDetail: refresh }))
    await act(async () => vi.advanceTimersByTime(20000)); expect(refresh).toHaveBeenCalledTimes(2)
    unmount()
  })
})

describe('Tải chi tiết im lặng trong InboxFeature', () => {
  const b = { ...item, id: 'zb', displayName: 'Khách B' }
  const withMessage = (text, p = policy()) => detail(p, [{ id: text, text, isFromPage: false }])
  beforeEach(() => {
    localStorage.clear()
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue({ linked: false, participant: { displayName: 'x' } })
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [item, b], total: 2 })
    vi.spyOn(inboxApi, 'mockStatus').mockResolvedValue(true)
  })
  it('tải im lặng không hiện loading; thất bại giữ chi tiết', async () => {
    const pending = deferred()
    const get = vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('nội dung A')).mockReturnValueOnce(pending.promise)
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('nội dung A')
    let refresh
    act(() => { refresh = captured.props.onRefreshDetail() })
    expect(screen.queryByText('Đang tải nội dung chi tiết...')).not.toBeInTheDocument()
    expect(screen.getByText('nội dung A')).toBeInTheDocument()
    await act(async () => { pending.reject(new Error('lỗi')); await refresh })
    expect(screen.getByText('nội dung A')).toBeInTheDocument()
    expect(get).toHaveBeenCalledTimes(2)
  })
  it('kết quả im lặng cũ không đè hội thoại mới', async () => {
    const pending = deferred()
    vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => id === 'zb' ? Promise.resolve(withMessage('nội dung B')) : pending.promise)
      .mockResolvedValueOnce(withMessage('nội dung A'))
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('nội dung A')
    let refresh
    act(() => { refresh = captured.props.onRefreshDetail() })
    fireEvent.click(screen.getByTestId('conv-item-zb'))
    await screen.findByText('nội dung B')
    await act(async () => { pending.resolve(withMessage('cũ A')); await refresh })
    expect(screen.getByText('nội dung B')).toBeInTheDocument()
    expect(screen.queryByText('cũ A')).not.toBeInTheDocument()
  })
  it('lượt im lặng không bỏ rơi loading của lượt thường', async () => {
    const normal = deferred(); const silent = deferred()
    vi.spyOn(inboxApi, 'addMessageNote').mockResolvedValue({})
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('đầu')).mockReturnValueOnce(normal.promise).mockReturnValueOnce(silent.promise)
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('đầu')
    let update
    act(() => { update = captured.props.onAddNote('ghi chú', item) })
    await screen.findByText('Đang tải nội dung chi tiết...')
    let refresh
    act(() => { refresh = captured.props.onRefreshDetail() })
    await act(async () => { silent.resolve(withMessage('mới')); await refresh })
    expect(screen.getByText('Đang tải nội dung chi tiết...')).toBeInTheDocument()
    await act(async () => { normal.resolve(withMessage('cũ')); await update })
    expect(screen.queryByText('Đang tải nội dung chi tiết...')).not.toBeInTheDocument()
    expect(screen.getByText('mới')).toBeInTheDocument()
  })
  it('bộ hẹn nền bỏ qua khi cùng hội thoại đang có lượt tải chưa xong', async () => {
    const normal = deferred()
    vi.spyOn(inboxApi, 'addMessageNote').mockResolvedValue({})
    const get = vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('đầu')).mockReturnValueOnce(normal.promise).mockResolvedValue(withMessage('nền'))
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('đầu')
    let update
    act(() => { update = captured.props.onAddNote('ghi chú', item) })
    await screen.findByText('Đang tải nội dung chi tiết...')
    await act(async () => { await captured.props.onRefreshDetail({ background: true }) })
    expect(get).toHaveBeenCalledTimes(2)
    await act(async () => { normal.resolve(withMessage('thường')); await update })
    expect(screen.getByText('thường')).toBeInTheDocument()
    await act(async () => { await captured.props.onRefreshDetail({ background: true }) })
    expect(get).toHaveBeenCalledTimes(3)
  })
  it.each([
    ['Blocked', policy({ state: 'Blocked', reasonCode: 'ReplyWindowClosed' })],
    ['Sending', policy({ deliveryState: 'Sending' })],
  ])('xác nhận sau khi policy chuyển %s không gọi API hay báo mất kết nối', async (_name, nextPolicy) => {
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('đầu', policy({ directFeeWarning: true })))
      .mockResolvedValue(withMessage('đã đổi', nextPolicy))
    const send = vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('đầu'); type('x'); submit()
    expect(screen.getByRole('dialog')).toBeInTheDocument()
    await act(async () => { await captured.props.onRefreshDetail() })
    confirm('Đồng ý và gửi')
    expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Hội thoại chưa xác nhận được quyền trả lời')
    expect(screen.queryByText(/Mất kết nối/)).not.toBeInTheDocument()
    expect(send).not.toHaveBeenCalled()
  })
  it.each([null, 'Sending', 'Uncertain'])('mất kết nối sau tải lại với deliveryState %s', async (state) => {
    vi.spyOn(inboxApi, 'sendMessage').mockRejectedValue({})
    const refreshedPolicy = state === 'Uncertain'
      ? policy({ state: 'DeliveryUncertain', deliveryState: state, uncertainAttemptId: 'attempt' })
      : policy({ deliveryState: state })
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('đầu')).mockResolvedValue(withMessage('sau', refreshedPolicy))
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('đầu'); type('x'); submit()
    await screen.findByText('sau')
    if (state === null) expect(await screen.findByTestId('zalo-send-error')).toHaveTextContent('Mất kết nối')
    else {
      await waitFor(() => expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument())
      expect(screen.getByTestId('zalo-reply-notice')).toBeInTheDocument()
    }
  })
  it('lỗi Zalo làm mới im lặng và danh sách, không mock lại', async () => {
    const fail = error('ZALO_DELIVERY_UNCERTAIN')
    vi.spyOn(inboxApi, 'sendMessage').mockRejectedValue(fail)
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValueOnce(withMessage('đầu')).mockResolvedValue(withMessage('sau', policy({ state: 'DeliveryUncertain', deliveryState: 'Uncertain', uncertainAttemptId: 'u' })))
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByText('đầu')
    const count = inboxApi.filter.mock.calls.length
    type('x'); submit()
    expect(await screen.findByText('sau')).toBeInTheDocument()
    await waitFor(() => expect(inboxApi.filter.mock.calls.length).toBeGreaterThan(count))
    expect(screen.getByTestId('zalo-reply-notice')).toHaveTextContent('Chưa rõ')
    expect(screen.queryByTestId('zalo-send-error')).not.toBeInTheDocument()
    expect(screen.getByTestId('reply-input')).toHaveValue('x')
  })
})
