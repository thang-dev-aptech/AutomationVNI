import React from 'react'
import { MemoryRouter } from 'react-router-dom'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
import { inboxApi } from '../features/inbox/api/inboxApi'
import InboxFeature from '../features/inbox/InboxFeature'
import { useAuthStore } from '../auth/authStore'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { pauseText } from '../features/inbox/components/zaloPersonalSendText'

const GUIDE = 'zalo-personal-reply-guide'
const item = (id, extra) => ({ id, kind: 1, source: 3, displayName: `Khách ${id}`,
  replyPolicy: { state: 'Blocked', reasonCode: 'ZaloPersonalReplyInZalo' }, ...extra })
const detail = (id, messages = [], extra) => ({ kind: 1, tags: [], conversation: { id, canReply: false, conversationKind: 0,
  replyPolicy: { state: 'Blocked', reasonCode: 'ZaloPersonalReplyInZalo' }, messages, ...extra } })
const view = (extra) => ({ mode: 'san-sang', accountName: 'Tư vấn', pauseReason: null, attempt: null, ...extra })
const attempt = (extra) => ({ id: 'a1', status: 'cho-may', reason: null, text: 'Chào bạn', staffName: 'Nhân viên A',
  createdAt: '2026-12-25T01:00:00Z', canCancel: true, canResolve: false, waitSeconds: null,
  requestId: 'r-khac', hasMessage: false, ...extra })
const unknown = (extra) => attempt({ status: 'chua-ro', canCancel: false, canResolve: true, ...extra })

describe('gửi tin Zalo cá nhân từ hộp thư', () => {
  const adapter = crmApi.defaults.adapter
  let states
  let calls
  let post

  const ok = (config, data) => Promise.resolve({ status: 200, data: { success: true, data }, headers: {}, config })
  const fail = (config, status, data) => Promise.reject(Object.assign(new Error(String(status)),
    { config, response: { status, data, headers: {}, config } }))
  const lost = () => Promise.reject(new Error('Network Error'))
  const conflict = (config, reason) => fail(config, 409, { success: false, data: { reason, retryAfterMs: null } })

  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    useAuthStore.getState().setAuth('t', { id: 'u1', displayName: 'Nhân viên A', roles: ['Reviewer'] })
    states = {}
    calls = []
    post = (config) => ok(config, view({ attempt: attempt(JSON.parse(config.data)) }))
    crmApi.defaults.adapter = (config) => {
      if (!config.url.startsWith('/zalo-personal/send')) return ok(config, [])
      const body = config.data instanceof FormData ? Object.fromEntries(config.data) : config.data ? JSON.parse(config.data) : undefined
      calls.push({ method: config.method, url: config.url, body })
      if (config.method !== 'get') return post(config)
      const state = states[config.url.split('/').pop()]
      // Bản sao như máy chủ thật: mỗi lần hỏi là một đối tượng mới, hiệu ứng theo lượt phải chạy lại.
      return typeof state === 'number' ? fail(config, state, {}) : ok(config, structuredClone(state ?? view()))
    }
  })
  afterEach(() => { cleanup(); vi.useRealTimers(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const flush = () => act(async () => { await vi.advanceTimersByTimeAsync(0) })
  const wait = (ms) => act(async () => { await vi.advanceTimersByTimeAsync(ms) })
  const ui = (id, props = {}) => (
    <MemoryRouter><InboxDetail item={item(id, props.item)} detail={detail(id, props.messages)} canCare onRefreshDetail={props.onRefreshDetail} /></MemoryRouter>
  )
  const open = async (id = 'z1', props) => { const result = render(ui(id, props)); await flush(); return result }
  const box = () => screen.getByTestId('zalo-send-form').querySelector('textarea')
  const sendButton = () => screen.getByTestId('btn-zalo-send')
  const type = (value) => fireEvent.change(box(), { target: { value, selectionStart: value.length } })
  const press = async (element) => { fireEvent.click(element); await flush() }
  const button = (name) => screen.getByRole('button', { name })
  const gets = () => calls.filter((call) => call.method === 'get').length
  const posts = () => calls.filter((call) => call.method === 'post')
  const status = () => screen.getByTestId('zalo-send-status')
  const bubble = () => screen.getByTestId('zalo-send-attempt')

  it.each([
    ['san-sang', '● Zalo của Tư vấn đang mở', false],
    ['khong-co-may', '○ Zalo của Tư vấn chưa mở ở máy nào, chưa gửi được', true],
    ['ban-cu', 'Cần cập nhật tiện ích trên máy đang mở Zalo', true],
    ['chua-san-sang', 'Zalo của Tư vấn đang mở nhưng chưa sẵn sàng; giữ một tab Zalo và tải lại trang', true],
    ['chua-bat', 'Tài khoản này chưa bật gửi từ CRM.', null],
    ['het-han-muc', 'Tài khoản này đã gửi đủ số tin hôm nay', true],
    ['tam-dung', 'Zalo trả lỗi nên đã tạm dừng gửi. Admin mở lại trong Cài đặt', true],
    ['khong-gui-duoc', 'Không gửi được vào chat này', true],
  ])('mode %s hiện đúng chữ và khoá đúng', async (mode, text, locked) => {
    states.z1 = view({ mode, pauseReason: mode === 'tam-dung' ? 'loi-zalo' : null })
    await open()
    if (locked === null) {
      expect(screen.getByTestId(GUIDE)).toHaveTextContent(text)
      expect(screen.getByRole('link', { name: /Mở Zalo Web/ })).toBeInTheDocument()
      expect(screen.queryByTestId('zalo-send-form')).toBeNull()
      return
    }
    expect(screen.queryByTestId(GUIDE)).toBeNull()
    expect(status()).toHaveTextContent(text)
    expect(box().disabled).toBe(locked)
    if (locked) expect(sendButton()).toBeDisabled()
  })

  it('lý do tạm dừng: mã lỗi, ba lần chưa rõ, giá trị lạ', () => {
    expect(pauseText('loi-zalo-123')).toContain('mã 123')
    expect(pauseText('ba-lan-chua-ro')).toContain('Ba tin liên tiếp')
    expect(pauseText('gi-do')).toBe('Đã tạm dừng gửi để giữ an toàn cho tài khoản')
    expect(pauseText(null)).toBe('Đã tạm dừng gửi để giữ an toàn cho tài khoản')
  })

  it('máy tắt khi đang gõ: ô khoá, chữ còn nguyên', async () => {
    await open()
    type('đang gõ dở')
    states.z1 = view({ mode: 'khong-co-may' })
    await wait(15000)
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('đang gõ dở')
  })

  it('bấm gửi hai lần nhanh chỉ gọi API một lần; lỗi mạng rồi gửi lại dùng cùng requestId', async () => {
    let release
    post = () => new Promise((_, reject) => { release = () => reject(new Error('Network Error')) })
    await open()
    type('Chào bạn')
    fireEvent.click(sendButton())
    fireEvent.submit(screen.getByTestId('zalo-send-form'))
    await flush()
    expect(posts()).toHaveLength(1)
    await act(async () => { release() })
    await flush()
    expect(box()).toHaveValue('Chào bạn')
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    post = (config) => ok(config, view({ attempt: attempt() }))
    await press(sendButton())
    expect(posts()).toHaveLength(2)
    expect(posts()[1].body).toEqual(posts()[0].body)
    expect(posts()[0]).toMatchObject({ url: '/zalo-personal/send/conversations/z1', body: { text: 'Chào bạn' } })
    expect(box()).toHaveValue('')
  })

  const sentId = () => posts().at(-1).body.requestId
  const failed = (extra) => view({ attempt: attempt({ status: 'chua-gui', reason: 'qua-lau', canCancel: false, ...extra }) })
  const sendThenFail = async (text = 'Chào bạn') => {
    await open()
    type(text)
    await press(sendButton())
    states.z1 = failed({ text, requestId: sentId() })
  }

  it('tin chưa gửi của trang này tự về ô trống, mỗi lượt một lần', async () => {
    await sendThenFail()
    await wait(2000)
    expect(box()).toHaveValue('Chào bạn')
    expect(bubble()).toHaveTextContent('Chưa gửi')
    expect(bubble()).toHaveTextContent('Chờ quá lâu nên không gửi')
    expect(screen.queryByRole('button', { name: 'Đưa vào ô soạn' })).toBeNull()
    type('')
    await wait(15000)
    expect(box()).toHaveValue('')
    await press(button('Đưa vào ô soạn'))
    expect(box()).toHaveValue('Chào bạn')
  })

  it('ô đã có chữ mới thì giữ; nút nối chữ cũ xuống dòng dưới, không ghi đè', async () => {
    await sendThenFail()
    type('chữ mới')
    await wait(2000)
    expect(box()).toHaveValue('chữ mới')
    await press(button('Đưa vào ô soạn'))
    expect(box()).toHaveValue('chữ mới\nChào bạn')
    expect(screen.queryByRole('button', { name: 'Đưa vào ô soạn' })).toBeNull()
  })

  it('lượt của đồng nghiệp, hoặc thấy lần đầu sau khi tải lại trang, chỉ có nút', async () => {
    states.z1 = failed()
    await open()
    expect(box()).toHaveValue('')
    await press(button('Đưa vào ô soạn'))
    expect(box()).toHaveValue('Chào bạn')
  })

  it('lượt gửi lại hỏng thì chữ tự về ô soạn', async () => {
    states.z1 = view({ attempt: unknown() })
    post = (config) => ok(config, view({ attempt: attempt({ id: 'a2', ...JSON.parse(config.data) }) }))
    await open()
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    states.z1 = failed({ id: 'a2', requestId: sentId() })
    await wait(2000)
    expect(box()).toHaveValue('Chào bạn')
  })

  it('chuyển hội thoại khi đang gửi: chữ hỏng không rơi vào khách khác; quay lại thì thấy', async () => {
    let finish
    post = (config) => new Promise((resolve) => { finish = () => resolve(ok(config, view({ attempt: attempt(JSON.parse(config.data)) }))) })
    const page = await open('z1')
    type('Chào bạn')
    await press(sendButton())
    page.rerender(ui('z2'))
    await flush()
    type('cho khách hai')
    await act(async () => { finish() })
    await flush()
    states.z1 = failed({ reason: 'chua-goi', requestId: sentId() })
    await wait(15000)
    expect(box()).toHaveValue('cho khách hai')
    expect(screen.queryByTestId('zalo-send-attempt')).toBeNull()
    page.rerender(ui('z1'))
    await flush()
    expect(box()).toHaveValue('Chào bạn')
  })

  it('trả lời trễ của hội thoại trước không đè lên hội thoại đang xem, và không còn hỏi hội thoại cũ', async () => {
    const page = await open('z1')
    page.rerender(ui('z2'))
    await flush()
    calls.length = 0
    await wait(15000)
    expect(calls.map((call) => call.url)).toEqual(['/zalo-personal/send/conversations/z2'])
    page.unmount()
    await wait(60000)
    expect(calls).toHaveLength(1)
  })

  it('chưa rõ: nhắc mở Zalo, xác nhận và hỏi trước khi gửi lại', async () => {
    states.z1 = view({ attempt: unknown() })
    post = (config) => ok(config, view())
    await open()
    expect(bubble()).toHaveTextContent('Chưa rõ')
    expect(bubble()).toHaveTextContent('Mở Zalo xem tin đã tới khách chưa trước khi gửi lại')
    type('tin khác')
    expect(sendButton()).toBeDisabled()
    await press(button('Gửi lại'))
    expect(screen.getByRole('dialog')).toHaveTextContent('Khách có thể nhận hai lần. Vẫn gửi lại?')
    expect(posts()).toHaveLength(0)
    await press(button('Vẫn gửi lại'))
    expect(posts()[0]).toMatchObject({ url: '/zalo-personal/send/attempts/a1/resend' })
    expect(posts()[0].body.requestId).toBeTruthy()
    cleanup()
    calls.length = 0
    await open()
    await press(button('Khách đã nhận'))
    expect(posts()[0]).toMatchObject({ url: '/zalo-personal/send/attempts/a1/confirm' })
  })

  it('409 da-xu-ly hiện câu đúng và trạng thái mới', async () => {
    states.z1 = view({ attempt: unknown() })
    post = (config) => { states.z1 = view(); return conflict(config, 'da-xu-ly') }
    await open()
    await press(button('Khách đã nhận'))
    expect(screen.getByRole('alert')).toHaveTextContent('Tin này đã được xử lý')
    expect(screen.queryByTestId('zalo-send-attempt')).toBeNull()
  })

  it('chưa rõ không còn nút thì không chặn gửi tin mới', async () => {
    states.z1 = view({ attempt: unknown({ canResolve: false, text: null }) })
    await open()
    expect(bubble().querySelector('button')).toBeNull()
    type('tin mới')
    expect(sendButton()).toBeEnabled()
  })

  it('lượt không còn chữ hiện câu nhắc kiểm tra trên Zalo', async () => {
    states.z1 = view({ attempt: unknown({ canResolve: false, text: null }) })
    await open()
    expect(bubble()).toHaveTextContent('Không còn nội dung tin này. Kiểm tra trên Zalo trước khi gửi lại.')
  })

  it('huỷ chỉ có khi canCancel', async () => {
    states.z1 = view({ attempt: attempt() })
    post = (config) => ok(config, view({ attempt: attempt({ status: 'chua-gui', reason: 'da-huy', canCancel: false }) }))
    await open()
    await press(button('Huỷ'))
    expect(posts()[0]).toMatchObject({ url: '/zalo-personal/send/attempts/a1/cancel' })
    expect(bubble()).toHaveTextContent('Đã huỷ trước khi gửi')
    cleanup()
    states.z1 = view({ attempt: attempt({ status: 'da-nhan', canCancel: false }) })
    await open()
    expect(screen.queryByRole('button', { name: 'Huỷ' })).toBeNull()
  })

  it('đang chờ tới lượt: đếm lùi mỗi giây, không xuống dưới 1, vẫn huỷ được', async () => {
    states.z1 = view({ attempt: attempt({ waitSeconds: 8 }) })
    await open()
    expect(bubble()).toHaveTextContent('Đang chờ tới lượt, còn khoảng 8 giây')
    await wait(1000)
    expect(bubble()).toHaveTextContent('còn khoảng 7 giây')
    expect(button('Huỷ')).toBeInTheDocument()
    cleanup()
    states.z1 = view({ attempt: attempt({ waitSeconds: 1 }) })
    await open()
    await wait(1900)
    expect(bubble()).toHaveTextContent('còn khoảng 1 giây')
  })

  it.each([0, null, undefined])('waitSeconds = %s thì dùng chữ chờ thường', async (waitSeconds) => {
    states.z1 = view({ attempt: attempt({ waitSeconds }) })
    await open()
    expect(bubble()).toHaveTextContent('Đang gửi')
    expect(bubble()).not.toHaveTextContent('giây')
  })

  it('lượt chiến dịch đang chờ máy không khoá nút Gửi, vẫn huỷ được', async () => {
    states.z1 = view({ attempt: attempt({ campaignName: 'Khai giảng' }) })
    await open()
    expect(bubble()).toHaveTextContent('Tin của chiến dịch “Khai giảng” đang chờ. Tin bạn gửi sẽ đi trước.')
    expect(button('Huỷ')).toBeInTheDocument()
    type('Chào em')
    expect(sendButton()).toBeEnabled()
    await press(sendButton())
    expect(posts()).toHaveLength(1)
  })

  it('lượt chiến dịch máy đã nhận thì vẫn khoá nút Gửi', async () => {
    states.z1 = view({ attempt: attempt({ status: 'da-nhan', canCancel: false, campaignName: 'Khai giảng' }) })
    await open()
    type('Chào em')
    expect(sendButton()).toBeDisabled()
  })

  it('tin của chiến dịch mang nhãn chiến dịch cạnh tên người gửi', async () => {
    const message = (id, extra) => ({ id, isFromPage: true, text: id, sentAt: '2026-12-25T01:00:00Z', ...extra })
    await open('z1', { messages: [message('m1', { sentByStaffName: 'Nhân viên B', campaignName: 'Khai giảng' }), message('m2')] })
    expect(screen.getByTestId('msg-bubble-m1')).toHaveTextContent('Chiến dịch: Khai giảng')
    expect(screen.getByTestId('msg-bubble-m2')).not.toHaveTextContent('Chiến dịch:')
  })

  it('hiện tên người gửi từ CRM; tin gửi trên điện thoại không có tên', async () => {
    const message = (id, extra) => ({ id, isFromPage: true, text: id, sentAt: '2026-12-25T01:00:00Z', ...extra })
    await open('z1', { messages: [message('m1', { sentByStaffName: 'Nhân viên B' }), message('m2')] })
    expect(screen.getByTestId('msg-bubble-m1')).toHaveTextContent('Nhân viên B gửi từ CRM · Đã gửi')
    expect(screen.getByTestId('msg-bubble-m2')).not.toHaveTextContent('gửi từ CRM')
  })

  const done = (extra) => view({ attempt: attempt({ status: 'da-gui', text: null, canCancel: false, ...extra }) })

  it('đã gửi chưa có dòng tin thì báo sẽ hiện sau; có dòng tin thì không hiện bong bóng', async () => {
    states.z1 = done()
    await open()
    expect(bubble()).toHaveTextContent('Đã gửi. Nội dung sẽ hiện khi Zalo Web gửi lại tin này về CRM.')
    cleanup()
    states.z1 = done({ hasMessage: true })
    await open()
    expect(screen.queryByTestId('zalo-send-attempt')).toBeNull()
  })

  it('tải lần đầu không gọi onSent; dòng tin có sau thì tải lại thêm một lần', async () => {
    states.z1 = done()
    const onRefreshDetail = vi.fn(() => Promise.resolve({}))
    await open('z1', { onRefreshDetail })
    expect(onRefreshDetail).not.toHaveBeenCalled()
    states.z1 = done({ hasMessage: true })
    await wait(15000)
    expect(onRefreshDetail).toHaveBeenCalledTimes(1)
    expect(screen.queryByTestId('zalo-send-attempt')).toBeNull()
    await wait(15000)
    expect(onRefreshDetail).toHaveBeenCalledTimes(1)
  })

  it('tải lại hội thoại hỏng thì giữ bong bóng và thử lại tới khi được', async () => {
    const onRefreshDetail = vi.fn(() => Promise.resolve(false))
    await open('z1', { onRefreshDetail })
    states.z1 = done({ hasMessage: true })
    await wait(15000)
    expect(bubble()).toHaveTextContent('Đã gửi')
    expect(bubble()).not.toHaveTextContent('Nội dung sẽ hiện')
    onRefreshDetail.mockImplementation(() => Promise.resolve({}))
    await wait(15000)
    expect(onRefreshDetail).toHaveBeenCalledTimes(2)
    expect(screen.queryByTestId('zalo-send-attempt')).toBeNull()
  })

  it('đã xác nhận nhưng máy báo chưa gửi thì cảnh báo', async () => {
    states.z1 = view({ attempt: attempt({ status: 'da-gui', reason: 'trai-xac-nhan', canCancel: false }) })
    await open()
    expect(bubble()).toHaveTextContent('trái với xác nhận')
  })

  it('hỏi lại 2 giây khi đang gửi, 15 giây khi rảnh; onSent chạy một lần', async () => {
    const onRefreshDetail = vi.fn(() => Promise.resolve())
    await open('z1', { onRefreshDetail })
    expect(gets()).toBe(1)
    await wait(14999)
    expect(gets()).toBe(1)
    states.z1 = view({ attempt: attempt() })
    await wait(1)
    expect(gets()).toBe(2)
    await wait(2000)
    expect(gets()).toBe(3)
    states.z1 = view({ attempt: attempt({ status: 'da-gui', text: null, canCancel: false }) })
    await wait(2000)
    expect(gets()).toBe(4)
    await wait(14999)
    expect(gets()).toBe(4)
    await wait(1)
    expect(gets()).toBe(5)
    expect(onRefreshDetail).toHaveBeenCalledTimes(1)
  })

  it('2.000 ký tự gửi được, 2.001 không gọi API', async () => {
    await open()
    type('a'.repeat(1799))
    expect(screen.queryByTestId('zalo-send-count')).toBeNull()
    type('a'.repeat(1800))
    expect(screen.getByTestId('zalo-send-count')).toHaveTextContent('1800/2000')
    type(`  ${'a'.repeat(1999)}\0😀  `)
    expect(sendButton()).toBeDisabled()
    fireEvent.submit(screen.getByTestId('zalo-send-form'))
    await flush()
    expect(posts()).toHaveLength(0)
    const text = `${'ă'.repeat(1996)}\n😀x`
    expect(text).toHaveLength(2000)
    type(`  ${text}\n `)
    await press(sendButton())
    expect(posts()[0].body.text).toBe(text)
  })

  it('người khác phụ trách thì có nhắc và vẫn gửi được', async () => {
    await open('z1', { item: { assignedUserId: 'u2', assignedTo: 'Nhân viên B' } })
    expect(status()).toHaveTextContent('Nhân viên B đang phụ trách')
    type('Chào')
    await press(sendButton())
    expect(posts()).toHaveLength(1)
    cleanup()
    await open('z3', { item: { assignedUserId: 'u1', assignedTo: 'Nhân viên A' } })
    expect(status()).not.toHaveTextContent('đang phụ trách')
  })

  it('chat ẩn và chat không còn nhận hiện cùng một câu', async () => {
    states.z1 = view({ mode: 'khong-gui-duoc', attempt: attempt({ status: 'chua-gui', reason: 'khong-gui-duoc', canCancel: false }) })
    await open()
    expect(status()).toHaveTextContent('Không gửi được vào chat này')
    expect(bubble()).toHaveTextContent('Không gửi được vào chat này')
    cleanup()
    states.z2 = view({ mode: 'khong-gui-duoc' })
    await open('z2')
    expect(status()).toHaveTextContent('Không gửi được vào chat này')
  })

  it('không có nút hẹn giờ; huy hiệu nguồn vẫn là Zalo cá nhân', async () => {
    await open()
    expect(screen.queryByTestId('btn-schedule-send')).toBeNull()
    expect(screen.queryByTestId('btn-ai-suggest')).toBeNull()
    expect(screen.getByText('Zalo cá nhân')).toBeInTheDocument()
  })

  const loseThenType = async (next) => {
    post = lost
    type('Chào bạn')
    await press(sendButton())
    if (next !== undefined) type(next)
    post = (config) => ok(config, view({ attempt: attempt({ id: 'a9', ...JSON.parse(config.data) }) }))
  }

  it('gửi lỗi mạng rồi sửa chữ: lượt đầu đã tới thì báo, giữ chữ, không gửi thêm', async () => {
    await open()
    await loseThenType('Chào bạn nhé')
    states.z1 = done({ requestId: sentId() })
    await press(sendButton())
    expect(posts()).toHaveLength(1)
    expect(box()).toHaveValue('Chào bạn nhé')
    expect(screen.getByRole('alert')).toHaveTextContent('Tin trước đã tới CRM')
  })

  it.each([
    ['chưa có lượt nào', null],
    ['lượt mới nhất vẫn là lượt từ trước lần gửi', attempt({ id: 'a0', status: 'chua-gui', canCancel: false, text: 'cũ' })],
  ])('gửi lỗi mạng rồi sửa chữ, %s: gửi bản mới bằng requestId mới', async (_, before) => {
    states.z1 = view({ attempt: before })
    await open()
    await loseThenType('Chào bạn nhé')
    const count = gets()
    await press(sendButton())
    expect(gets()).toBe(count + 1)
    expect(posts()).toHaveLength(2)
    expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
  })

  it.each([['Chào bạn nhé'], [undefined]])('lượt mới nhất là của người khác (chữ %s): báo một lần, bấm nữa mới gửi', async (next) => {
    await open()
    await loseThenType(next)
    states.z1 = done({ id: 'a7' })
    if (next === undefined) await wait(15000)
    await press(sendButton())
    expect(posts()).toHaveLength(1)
    expect(screen.getByRole('alert')).toHaveTextContent('Chưa chắc tin trước đã tới CRM')
    await press(sendButton())
    expect(posts()).toHaveLength(2)
    expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
  })

  it('mất phản hồi nhưng tin đã tới: xoá ô và lỗi mạng; gõ lại đúng chữ đó là tin mới', async () => {
    await open()
    await loseThenType()
    states.z1 = done({ requestId: sentId(), hasMessage: true })
    await wait(15000)
    expect(box()).toHaveValue('')
    expect(screen.queryByRole('alert')).toBeNull()
    type('Chào bạn')
    await press(sendButton())
    expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
  })

  it('mất phản hồi, ô đã sửa thì báo tin trước đã tới và giữ chữ', async () => {
    await open()
    await loseThenType('chữ khác')
    states.z1 = done({ requestId: sentId() })
    await wait(15000)
    expect(box()).toHaveValue('chữ khác')
    expect(screen.getByRole('alert')).toHaveTextContent('Tin trước đã tới CRM')
  })

  it('mất phản hồi rồi lượt hỏng: chữ còn đó, lần bấm sau là requestId mới', async () => {
    await open()
    await loseThenType()
    states.z1 = failed({ requestId: sentId() })
    await wait(15000)
    expect(box()).toHaveValue('Chào bạn')
    await press(sendButton())
    expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
  })

  it('5xx không phải từ chối: thử lại dùng cùng requestId', async () => {
    post = (config) => fail(config, 502, {})
    await open()
    type('Chào bạn')
    await press(sendButton())
    await press(sendButton())
    expect(posts()[1].body.requestId).toBe(posts()[0].body.requestId)
  })

  it('gửi lại bị lỗi mạng rồi bấm lại vẫn dùng cùng requestId', async () => {
    states.z1 = view({ attempt: unknown() })
    post = lost
    await open()
    for (let i = 0; i < 2; i += 1) {
      await press(button('Gửi lại'))
      await press(button('Vẫn gửi lại'))
    }
    expect(posts()).toHaveLength(2)
    expect(posts()[1].body.requestId).toBe(posts()[0].body.requestId)
  })

  it('gửi lại mất phản hồi nhưng đã tới: bỏ lỗi mạng khi thấy lượt mới', async () => {
    states.z1 = view({ attempt: unknown() })
    post = lost
    await open()
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    states.z1 = view({ attempt: attempt({ id: 'a2', requestId: sentId() }) })
    await wait(15000)
    expect(bubble()).toHaveTextContent('Đang gửi')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('gửi lại: lần hỏi thấy lượt mới trước rồi yêu cầu mới báo hỏng thì không hiện lỗi mạng', async () => {
    states.z1 = view({ attempt: unknown() })
    let release
    post = () => new Promise((_, reject) => { release = () => reject(new Error('Network Error')) })
    await open()
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    states.z1 = view({ attempt: attempt({ id: 'a2', requestId: sentId() }) })
    await wait(15000)
    release()
    await flush()
    expect(bubble()).toHaveTextContent('Đang gửi')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('gửi lại mất phản hồi, lần hỏi vẫn thấy lượt cũ: chỉ đúng id mới bỏ lỗi và requestId', async () => {
    states.z1 = view({ attempt: unknown() })
    post = lost
    await open()
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    await wait(15000)
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    expect(posts()[1].body.requestId).toBe(posts()[0].body.requestId)
  })

  it('chưa rõ còn xử lý được: hỏi 2 giây khi đang xem, 15 giây khi tab ẩn, mở lại thì hỏi ngay', async () => {
    let hidden = false
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => (hidden ? 'hidden' : 'visible'))
    states.z1 = view({ attempt: unknown() })
    await open()
    calls.length = 0
    await wait(6000)
    expect(gets()).toBe(3)
    hidden = true
    fireEvent(document, new Event('visibilitychange'))
    await wait(2000) // lần hỏi đã hẹn từ trước khi ẩn
    calls.length = 0
    await wait(30000)
    expect(gets()).toBe(2)
    states.z1 = done({ hasMessage: true })
    hidden = false
    calls.length = 0
    fireEvent(document, new Event('visibilitychange'))
    await flush()
    expect(gets()).toBe(1)
    visibility.mockRestore()
  })

  it('chưa rõ hết cách xử lý thì hỏi 15 giây', async () => {
    states.z1 = view({ attempt: unknown({ canResolve: false }) })
    await open()
    calls.length = 0
    await wait(30000)
    expect(gets()).toBe(2)
  })

  it('gửi xong trong chat chưa gán: hai ô ở đầu hội thoại đổi theo, không đợi đổi chat', async () => {
    const row = { id: 'z1', kind: 1, platform: 6, source: 3, displayName: 'Khách z1', status: 1, tags: [], unreadCount: 0,
      replyPolicy: { state: 'Blocked', reasonCode: 'ZaloPersonalReplyInZalo' } }
    let rows = [row]
    let server = {}
    const spies = [
      vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([]),
      vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([{ id: 'u1', displayName: 'Nhân viên A' }]),
      vi.spyOn(inboxApi, 'listTags').mockResolvedValue([]),
      vi.spyOn(inboxApi, 'getSources').mockResolvedValue([]),
      vi.spyOn(inboxApi, 'markRead').mockResolvedValue({}),
      vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue({ linked: false, participant: { displayName: 'x' } }),
      vi.spyOn(inboxApi, 'filter').mockImplementation(async () => ({ items: rows, total: rows.length })),
      vi.spyOn(inboxApi, 'getMessage').mockImplementation(async () => detail('z1', [], server)),
    ]
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await wait(1000)
    expect(screen.getByTestId('select-assign-user')).toHaveValue('')
    server = { inboxStatus: 3, assignedUserId: 'u1', assignedTo: 'Nhân viên A' }
    rows = [{ ...row, status: 3, assignedUserId: 'u1' }]
    states.z1 = done({ hasMessage: true })
    post = (config) => ok(config, states.z1)
    type('Chào bạn')
    await press(sendButton())
    await wait(1000)
    expect(screen.getByTestId('select-assign-user')).toHaveValue('u1')
    expect(screen.getByTestId('select-change-status')).toHaveValue('3')
    expect(spies[6].mock.calls.length).toBeGreaterThan(1) // dòng trong danh sách cũng được tải lại
    spies.forEach((spy) => spy.mockRestore())
  })

  it.each([
    ['send', null],
    ['cancel', attempt()],
    ['confirm', unknown()],
    ['resend', unknown()],
  ])('200 không có trạng thái (%s): coi như không rõ kết quả, giữ chữ', async (kind, latest) => {
    states.z1 = view({ attempt: latest })
    post = (config) => Promise.resolve({ status: 200, data: '<html></html>', headers: {}, config })
    await open()
    type('Chào bạn')
    if (kind === 'send') await press(sendButton())
    if (kind === 'cancel') await press(button('Huỷ'))
    if (kind === 'confirm') await press(button('Khách đã nhận'))
    if (kind === 'resend') { await press(button('Gửi lại')); await press(button('Vẫn gửi lại')) }
    expect(box()).toHaveValue('Chào bạn')
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    if (kind === 'send') {
      await press(sendButton())
      expect(posts()[1].body.requestId).toBe(posts()[0].body.requestId)
    }
  })

  it('từ chối đến trễ không bỏ requestId của lần gửi mới hơn', async () => {
    const replies = []
    post = (config) => new Promise((resolve, reject) => { replies.push({ config, reject }) })
    const page = await open('z1')
    type('tin một')
    await press(sendButton())
    page.rerender(ui('z2'))
    page.rerender(ui('z1'))
    await flush()
    type('tin hai')
    await press(sendButton())
    await act(async () => { replies[1].reject(new Error('Network Error')) })
    await act(async () => { conflict(replies[0].config, 'dang-co-tin').catch(replies[0].reject) })
    await flush()
    await press(sendButton())
    expect(posts().at(-1).body.requestId).toBe(posts().at(-2).body.requestId)
  })

  it('trả lời cũ tới sau khi đổi người dùng không xoá chữ của người mới', async () => {
    let finish
    post = (config) => new Promise((resolve) => { finish = () => resolve(ok(config, view())) })
    await open()
    type('Chào bạn')
    await press(sendButton())
    cleanup()
    useAuthStore.getState().clearAuth()
    useAuthStore.getState().setAuth('t2', { id: 'u9', roles: ['Reviewer'] })
    await open()
    type('Chào bạn')
    await act(async () => { finish() })
    await flush()
    expect(box()).toHaveValue('Chào bạn')
  })

  it('quay lại khi POST đang bay: trả lời trễ tải lại ngay; chữ đã sửa thì giữ', async () => {
    let finish
    post = (config) => new Promise((resolve) => { finish = () => resolve(ok(config, view({ attempt: attempt(JSON.parse(config.data)) }))) })
    const page = await open('z1')
    type('Chào bạn')
    await press(sendButton())
    page.rerender(ui('z2'))
    await flush()
    page.rerender(ui('z1'))
    await flush()
    type('chữ đã sửa')
    states.z1 = view({ attempt: attempt({ requestId: sentId() }) })
    await act(async () => { finish() })
    await flush()
    expect(bubble()).toHaveTextContent('Đang gửi')
    expect(box()).toHaveValue('chữ đã sửa')
  })

  it('GET cũ về sau một thao tác mới thì bị bỏ', async () => {
    states.z1 = view({ attempt: attempt() })
    await open()
    let late
    const normal = crmApi.defaults.adapter
    crmApi.defaults.adapter = (config) => (config.method === 'get' && config.url.startsWith('/zalo-personal/send')
      ? new Promise((resolve) => { late = () => resolve(ok(config, view({ attempt: attempt() }))) })
      : normal(config))
    await wait(2000)
    crmApi.defaults.adapter = normal
    post = (config) => ok(config, view({ attempt: attempt({ status: 'chua-gui', reason: 'da-huy', canCancel: false }) }))
    await press(button('Huỷ'))
    await act(async () => { late() })
    await flush()
    expect(bubble()).toHaveTextContent('Chưa gửi')
  })

  it('GET của hội thoại đã rời về trễ không làm nó được hỏi tiếp', async () => {
    let late
    const normal = crmApi.defaults.adapter
    crmApi.defaults.adapter = (config) => (config.url === '/zalo-personal/send/conversations/z1'
      ? new Promise((resolve) => { late = () => resolve(ok(config, view({ attempt: attempt() }))) })
      : normal(config))
    const page = await open('z1')
    crmApi.defaults.adapter = normal
    page.rerender(ui('z2'))
    await flush()
    await act(async () => { late() })
    calls.length = 0
    await wait(15000)
    expect(calls.map((call) => call.url)).toEqual(['/zalo-personal/send/conversations/z2'])
  })

  it('mode lạ thì khoá', async () => {
    states.z1 = view({ mode: 'mode-moi' })
    await open()
    expect(box()).toBeDisabled()
    expect(status()).toHaveTextContent('Chưa gửi được từ CRM')
  })

  it('cắt khoảng trắng đúng như máy chủ: bỏ U+0085, giữ U+FEFF', async () => {
    await open()
    type('\u0085chào\uFEFF')
    await press(sendButton())
    expect(posts()[0].body.text).toBe('chào\uFEFF')
  })

  it.each(['cho-may', 'da-nhan'])('còn lượt %s thì chưa gửi tin mới', async (state) => {
    states.z1 = view({ attempt: attempt({ status: state }) })
    await open()
    type('tin mới')
    expect(sendButton()).toBeDisabled()
  })

  it('hai lần gửi liền trước khi vẽ lại chỉ gọi API một lần', async () => {
    post = () => new Promise(() => {})
    await open()
    type('Chào bạn')
    const form = screen.getByTestId('zalo-send-form')
    await act(async () => { fireEvent.submit(form); fireEvent.submit(form) })
    await flush()
    expect(posts()).toHaveLength(1)
  })

  it('tài khoản tắt gửi mà còn lượt chưa rõ: lỗi khi gửi lại vẫn hiện', async () => {
    states.z1 = view({ mode: 'chua-bat', attempt: unknown() })
    post = (config) => conflict(config, 'chua-bat')
    await open()
    await press(button('Gửi lại'))
    await press(button('Vẫn gửi lại'))
    expect(screen.getByRole('alert')).toHaveTextContent('Tài khoản này chưa bật gửi từ CRM')
  })

  it('đọc đổi trạng thái cho trình đọc màn hình, không đọc số giây', async () => {
    states.z1 = view({ attempt: attempt({ waitSeconds: 8 }) })
    await open()
    const announce = () => screen.getByTestId('zalo-send-announce')
    expect(announce()).toHaveAttribute('role', 'status')
    expect(announce()).toHaveTextContent('Đang gửi')
    expect(announce()).not.toHaveTextContent(/\d/)
    states.z1 = failed()
    await wait(2000)
    expect(announce()).toHaveTextContent('Chưa gửi. Chờ quá lâu nên không gửi')
    states.z1 = view({ attempt: unknown() })
    await wait(15000)
    expect(announce()).toHaveTextContent('Chưa rõ. Mở Zalo xem')
    states.z1 = done({ hasMessage: true })
    await wait(15000)
    expect(announce()).toHaveTextContent('Đã gửi')
  })

  it('màn hẹp dùng ô soạn gọn như Zalo OA', async () => {
    vi.stubGlobal('matchMedia', (query) => ({ matches: true, media: query, addEventListener() {}, removeEventListener() {} }))
    await open()
    expect(screen.getByTestId('zalo-send-form')).toHaveClass('crm-chat-input-box--compact')
    expect(sendButton().parentElement).toHaveClass('crm-reply-toolbar')
    expect(sendButton().parentElement).not.toHaveClass('crm-reply-toolbar--inline')
    vi.unstubAllGlobals()
  })

  it('chưa tải được trạng thái thì hiện hướng dẫn cũ; lỗi sau khi đã tải thì khoá và giữ chữ', async () => {
    states.z1 = 404
    await open()
    expect(screen.getByTestId(GUIDE)).toHaveTextContent('Tài khoản này chưa bật gửi từ CRM.')
    expect(screen.queryByTestId('zalo-send-form')).toBeNull()
    cleanup()
    states.z1 = view()
    await open()
    type('giữ chữ này')
    states.z1 = 500
    await wait(15000)
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('giữ chữ này')
    states.z1 = view()
    await wait(15000)
    expect(box()).toBeEnabled()
  })

  it('đăng xuất thì bỏ chữ gõ dở', async () => {
    await open()
    type('nháp của người trước')
    cleanup()
    useAuthStore.getState().clearAuth()
    useAuthStore.getState().setAuth('t2', { id: 'u9', roles: ['Reviewer'] })
    await open()
    expect(box()).toHaveValue('')
  })

  describe('gửi ảnh', () => {
    const { createObjectURL, revokeObjectURL } = URL
    let urls
    const ready = (extra) => view({ imageReady: true, ...extra })
    const file = (name = 'mau.png', type = 'image/png', size = 100) => {
      const made = new File(['x'], name, { type })
      Object.defineProperty(made, 'size', { value: size })
      return made
    }
    const choose = async (chosen) => { fireEvent.change(screen.getByTestId('zalo-send-file'), { target: { files: [chosen] } }); await flush() }
    const preview = () => screen.queryByTestId('zalo-send-image')
    const imageAttempt = (extra) => attempt({ kind: 'image', text: '', ...extra })
    const reply = (extra) => (config) => ok(config, ready({ attempt: imageAttempt({ requestId: config.data.get('requestId'), text: config.data.get('text'), ...extra }) }))

    beforeEach(() => {
      urls = []
      URL.createObjectURL = () => { urls.push(`blob:${urls.length + 1}`); return urls.at(-1) }
      URL.revokeObjectURL = (url) => { urls = urls.map((old) => (old === url ? null : old)) }
      vi.stubGlobal('createImageBitmap', async (source) => { if (source.name === 'hong.png') throw new Error('x'); return { width: 640, height: 480 } })
      states.z1 = ready()
      post = reply()
    })
    afterEach(() => { Object.assign(URL, { createObjectURL, revokeObjectURL }); vi.unstubAllGlobals() })

    it('chọn, xem trước, bỏ ảnh, rồi gửi ảnh không kèm chữ', async () => {
      await open()
      expect(sendButton()).toBeDisabled()
      await choose(file('a.png'))
      expect(preview().querySelector('img')).toHaveAttribute('src', 'blob:1')
      await press(button('Bỏ ảnh'))
      expect(preview()).toBeNull()
      expect(sendButton()).toBeDisabled()
      expect(urls).toEqual([null])
      expect(posts()).toHaveLength(0)

      const chosen = file('b.jpg', 'image/jpeg')
      await choose(chosen)
      await press(sendButton())
      expect(posts()).toHaveLength(1)
      expect(posts()[0]).toMatchObject({ url: '/zalo-personal/send/conversations/z1/image', body: { text: '', width: '640', height: '480' } })
      expect(posts()[0].body.image.name).toBe('b.jpg')
      expect(preview()).toBeNull()
      expect(bubble().querySelector('img')).toHaveAttribute('src', 'blob:2')
    })

    it.each([
      ['GIF', () => file('a.gif', 'image/gif'), 'Chỉ gửi được ảnh JPG, PNG hoặc WebP'],
      ['tệp rỗng', () => file('a.png', 'image/png', 0), 'Chỉ gửi được ảnh'],
      ['quá 8 MB', () => file('a.png', 'image/png', 8 * 1024 * 1024 + 1), 'tối đa 8 MB'],
      ['ảnh hỏng', () => file('hong.png'), 'Không đọc được ảnh này'],
    ])('%s bị từ chối ngay, giữ ảnh đang chọn', async (_, bad, text) => {
      await open()
      await choose(file())
      await choose(bad())
      expect(screen.getByRole('alert')).toHaveTextContent(text)
      expect(preview().querySelector('img')).toHaveAttribute('src', 'blob:1')
      await choose(file())
      expect(screen.queryByRole('alert')).toBeNull()
    })

    it('mất mạng rồi gửi lại: cùng requestId, ảnh và chữ còn nguyên', async () => {
      await open()
      await choose(file())
      type('Mẫu mới')
      post = lost
      await press(sendButton())
      expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
      expect(box()).toHaveValue('Mẫu mới')
      expect(preview()).not.toBeNull()
      post = reply()
      await press(sendButton())
      expect(posts()).toHaveLength(2)
      expect(posts()[1].body).toEqual(posts()[0].body)
      expect(box()).toHaveValue('')
      expect(preview()).toBeNull()
    })

    it('mất mạng rồi đổi ảnh: là tin khác, requestId mới', async () => {
      await open()
      await choose(file('a.png'))
      post = lost
      await press(sendButton())
      await choose(file('b.png'))
      post = reply()
      await press(sendButton())
      expect(posts()).toHaveLength(2)
      expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
      expect(posts()[1].body.image.name).toBe('b.png')
    })

    it('phản hồi mất nhưng CRM đã nhận: dọn ô soạn, không gửi lần hai', async () => {
      await open()
      await choose(file())
      post = lost
      await press(sendButton())
      states.z1 = ready({ attempt: imageAttempt({ requestId: sentId() }) })
      await wait(15000)
      expect(preview()).toBeNull()
      expect(posts()).toHaveLength(1)
    })

    it('ảnh chưa gửi được tự về ô soạn; trang khác thì phải chọn lại', async () => {
      await open()
      await choose(file())
      type('Mẫu mới')
      await press(sendButton())
      states.z1 = ready({ attempt: imageAttempt({ status: 'chua-gui', reason: 'loi-tai-anh', canCancel: false, text: 'Mẫu mới', requestId: sentId() }) })
      await wait(2000)
      expect(bubble()).toHaveTextContent('Chưa tải được ảnh lên Zalo, khách chưa nhận gì')
      expect(preview().querySelector('img')).toHaveAttribute('src', 'blob:1')
      expect(box()).toHaveValue('Mẫu mới')
      expect(sendButton()).toBeEnabled()

      states.z2 = ready({ attempt: imageAttempt({ status: 'chua-gui', reason: 'loi-tai-anh', canCancel: false }) })
      cleanup()
      await open('z2')
      expect(bubble()).toHaveTextContent('[Hình ảnh]')
      expect(bubble()).toHaveTextContent('chọn lại ảnh')
      expect(screen.queryByRole('button', { name: 'Đưa vào ô soạn' })).toBeNull()
      expect(preview()).toBeNull()
    })

    it('"Gửi lại" ảnh chưa rõ dùng ảnh máy chủ đang giữ, bong bóng vẫn có ảnh', async () => {
      await open()
      await choose(file())
      await press(sendButton())
      states.z1 = ready({ attempt: imageAttempt({ status: 'chua-ro', canCancel: false, canResolve: true, requestId: sentId() }) })
      await wait(2000)
      post = (config) => ok(config, ready({ attempt: imageAttempt({ id: 'a2', ...JSON.parse(config.data) }) }))
      await press(button('Gửi lại'))
      await press(button('Vẫn gửi lại'))
      expect(posts()[1]).toMatchObject({ url: '/zalo-personal/send/attempts/a1/resend' })
      expect(Object.keys(posts()[1].body)).toEqual(['requestId'])
      expect(bubble().querySelector('img')).toHaveAttribute('src', 'blob:1')
    })

    it('chỉ có máy bản cũ: khoá nút ảnh, ảnh đã chọn không gửi được, chữ vẫn gửi được', async () => {
      await open()
      await choose(file())
      states.z1 = view({ imageReady: false })
      await wait(15000)
      expect(screen.getByTestId('btn-zalo-image')).toBeDisabled()
      expect(screen.getByTestId('btn-zalo-image')).toHaveAttribute('title', expect.stringContaining('cập nhật tiện ích'))
      expect(sendButton()).toBeDisabled()
      await press(button('Bỏ ảnh'))
      type('Chào bạn')
      expect(sendButton()).toBeEnabled()
    })

    it('đổi người dùng: không để lại ảnh của người trước', async () => {
      await open()
      await choose(file())
      act(() => useAuthStore.getState().setAuth('t2', { id: 'u2', displayName: 'B', roles: ['Reviewer'] }))
      await flush()
      expect(preview()).toBeNull()
      expect(urls).toEqual([null])
    })
  })
})
