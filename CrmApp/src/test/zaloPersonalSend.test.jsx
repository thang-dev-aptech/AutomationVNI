import React from 'react'
import { MemoryRouter } from 'react-router-dom'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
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
  createdAt: '2026-12-25T01:00:00Z', canCancel: true, canResolve: false, waitSeconds: null, ...extra })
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
    post = (config) => ok(config, view({ attempt: attempt({ text: JSON.parse(config.data).text }) }))
    crmApi.defaults.adapter = (config) => {
      if (!config.url.startsWith('/zalo-personal/send')) return ok(config, [])
      const body = config.data ? JSON.parse(config.data) : undefined
      calls.push({ method: config.method, url: config.url, body })
      if (config.method !== 'get') return post(config)
      const state = states[config.url.split('/').pop()]
      return typeof state === 'number' ? fail(config, state, {}) : ok(config, state ?? view())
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

  it('tin chưa gửi trả chữ về ô trống, mỗi lượt một lần; ô có chữ mới thì giữ và có nút', async () => {
    const failed = view({ attempt: attempt({ status: 'chua-gui', reason: 'qua-lau', canCancel: false }) })
    states.z1 = failed
    await open()
    expect(box()).toHaveValue('Chào bạn')
    expect(bubble()).toHaveTextContent('Chưa gửi')
    expect(bubble()).toHaveTextContent('Chờ quá lâu nên không gửi')
    expect(screen.queryByRole('button', { name: 'Đưa vào ô soạn' })).toBeNull()
    type('')
    await wait(15000)
    expect(box()).toHaveValue('')
    type('chữ mới')
    expect(box()).toHaveValue('chữ mới')
    await press(button('Đưa vào ô soạn'))
    expect(box()).toHaveValue('Chào bạn')
  })

  it('chuyển hội thoại khi đang gửi: chữ hỏng không rơi vào khách khác; quay lại thì thấy', async () => {
    let finish
    post = (config) => new Promise((resolve) => { finish = () => resolve(ok(config, view({ attempt: attempt() }))) })
    const page = await open('z1')
    type('Chào bạn')
    await press(sendButton())
    page.rerender(ui('z2'))
    await flush()
    type('cho khách hai')
    await act(async () => { finish() })
    await flush()
    states.z1 = view({ attempt: attempt({ status: 'chua-gui', reason: 'chua-goi', canCancel: false }) })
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

  it('hiện tên người gửi từ CRM; tin gửi trên điện thoại không có tên', async () => {
    const message = (id, extra) => ({ id, isFromPage: true, text: id, sentAt: '2026-12-25T01:00:00Z', ...extra })
    await open('z1', { messages: [message('m1', { sentByStaffName: 'Nhân viên B' }), message('m2')] })
    expect(screen.getByTestId('msg-bubble-m1')).toHaveTextContent('Nhân viên B gửi từ CRM · Đã gửi')
    expect(screen.getByTestId('msg-bubble-m2')).not.toHaveTextContent('gửi từ CRM')
  })

  it('đã gửi chưa có dòng tin thì báo sẽ hiện sau; có dòng tin thì không hiện bong bóng', async () => {
    states.z1 = view({ attempt: attempt({ status: 'da-gui', text: null, canCancel: false }) })
    await open()
    expect(bubble()).toHaveTextContent('Đã gửi. Nội dung sẽ hiện khi Zalo Web gửi lại tin này về CRM.')
    cleanup()
    await open('z1', { messages: [{ id: 'm1', isFromPage: true, text: 'Chào bạn', sentByStaffName: 'Nhân viên A', sentAt: '2026-12-25T01:00:03Z' }] })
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

  it('gửi lỗi mạng rồi sửa chữ: tải lại trạng thái, lượt đầu đã đi thì không gửi thêm', async () => {
    post = lost
    await open()
    type('Chào bạn')
    await press(sendButton())
    type('Chào bạn nhé')
    states.z1 = view({ attempt: attempt({ status: 'da-gui', text: null, canCancel: false }) })
    await press(sendButton())
    expect(posts()).toHaveLength(1)
    expect(box()).toHaveValue('Chào bạn nhé')
    expect(screen.getByRole('alert')).toHaveTextContent('Tin trước đã tới CRM')
  })

  it('gửi lỗi mạng rồi sửa chữ: chưa có lượt nào thì gửi bằng requestId mới', async () => {
    post = lost
    await open()
    type('Chào bạn')
    await press(sendButton())
    type('Chào bạn nhé')
    const before = gets()
    await press(sendButton())
    expect(gets()).toBe(before + 1)
    expect(posts()).toHaveLength(2)
    expect(posts()[1].body.requestId).not.toBe(posts()[0].body.requestId)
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
})
