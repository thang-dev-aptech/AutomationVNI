import React, { useState } from 'react'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'
import { inboxApi } from '../features/inbox/api/inboxApi'
import ZaloPersonalComposer from '../features/inbox/components/ZaloPersonalComposer'
import { draftKey, linkDraft, setDraft } from '../features/inbox/components/useZaloPersonalSend'

const GONE = 'Người này không còn trong danh sách bạn bè Zalo đã đưa lên CRM.'
const PHOTO_LATER = 'Gửi một tin chữ trước, sau đó mới gửi ảnh được'
const UNSURE_LINE = 'Chưa chắc tin này đã tới CRM:'
const view = (extra) => ({ mode: 'san-sang', accountName: 'Tư vấn', pauseReason: null, attempt: null, imageReady: true, ...extra })
const attempt = (extra) => ({ id: 'a1', status: 'da-gui', reason: null, text: 'Chào bạn', staffName: 'Nhân viên A',
  createdAt: '2026-12-25T01:00:00Z', canCancel: false, canResolve: false, waitSeconds: null,
  requestId: 'r-khac', hasMessage: true, kind: 'text', ...extra })
const person = (extra) => ({ conversationId: null, name: 'Bạn A', avatarUrl: null, view: view(), ...extra })

describe('gửi tin cho bạn Zalo chưa có hội thoại', () => {
  const adapter = crmApi.defaults.adapter
  let people
  let conversations
  let calls
  let post
  let opened

  const ok = (config, data) => Promise.resolve({ status: 200, data: { success: true, data }, headers: {}, config })
  const fail = (config, status, data = {}) => Promise.reject(Object.assign(new Error(String(status)),
    { config, response: { status, data, headers: {}, config } }))
  const lost = () => Promise.reject(new Error('Network Error'))
  const accept = (config, conversationId = 'c1', extra) => {
    const body = JSON.parse(config.data)
    const sent = view({ attempt: attempt({ requestId: body.requestId, text: body.text, ...extra }) })
    return ok(config, config.url.includes('/people/') ? { conversationId, view: sent } : sent)
  }
  /** Giữ một phản hồi lại; gọi hàm trả về để cho nó kết thúc. */
  const hold = () => {
    const held = {}
    held.post = (config) => new Promise((resolve, reject) => {
      held.ok = () => accept(config).then(resolve)
      held.lose = () => reject(new Error('Network Error'))
    })
    return held
  }

  beforeEach(() => {
    vi.useFakeTimers()
    localStorage.clear()
    useAuthStore.getState().setAuth('t', { id: 'u1', displayName: 'Nhân viên A', roles: ['Reviewer'] })
    people = {}
    conversations = {}
    calls = []
    opened = []
    post = (config) => accept(config)
    crmApi.defaults.adapter = (config) => {
      calls.push({ method: config.method, url: config.url, body: config.data ? JSON.parse(config.data) : undefined })
      if (config.method !== 'get') return post(config)
      const id = config.url.split('/').pop()
      const state = config.url.includes('/people/') ? people[id] ?? person() : conversations[id] ?? view()
      if (state instanceof Promise) return state.then((data) => ok(config, data))
      return typeof state === 'number' ? fail(config, state) : ok(config, structuredClone(state))
    }
  })
  afterEach(() => { cleanup(); vi.useRealTimers(); crmApi.defaults.adapter = adapter; useAuthStore.getState().clearAuth() })

  const flush = () => act(async () => { await vi.advanceTimersByTimeAsync(0) })
  const wait = (ms) => act(async () => { await vi.advanceTimersByTimeAsync(ms) })
  const run = async (action) => { await act(async () => { await action() }); await flush() }

  const composer = (props) => (
    <ZaloPersonalComposer
      key={draftKey(props.conversationId, props.personId)}
      accountName="Tư vấn"
      guide={<div data-testid="guide">hướng dẫn</div>}
      {...props}
    />
  )
  const personUi = (personId) => composer({ personId, onConversation: (id) => opened.push(id) })
  const conversationUi = (conversationId) => composer({ conversationId })
  const show = async (ui) => { const result = render(ui); await flush(); return result }
  const move = async (result, ui) => { result.rerender(ui); await flush() }

  /** Như trang thật: có hội thoại thì khung người được thay bằng khung hội thoại. */
  function Host({ personId }) {
    const [conversationId, setConversationId] = useState(null)
    return conversationId
      ? conversationUi(conversationId)
      : composer({ personId, onConversation: (id) => { opened.push(id); setConversationId(id) } })
  }

  const box = () => screen.getByTestId('zalo-send-form').querySelector('textarea')
  const type = (value) => fireEvent.change(box(), { target: { value, selectionStart: value.length } })
  const sendButton = () => screen.getByTestId('btn-zalo-send')
  const press = async (element) => { fireEvent.click(element); await flush() }
  const retryButton = () => screen.queryByRole('button', { name: 'Thử lại' })
  const posts = () => calls.filter((call) => call.method === 'post')
  const toPerson = (id) => `/zalo-personal/send/people/${id}`
  const toConversation = (id) => `/zalo-personal/send/conversations/${id}`

  it('khoá nháp: hội thoại, chưa có thì theo người', () => {
    expect(draftKey('c1', 'p1')).toBe('c1')
    expect(draftKey(null, 'p1')).toBe('person:p1')
    expect(draftKey(undefined, 'p1')).toBe('person:p1')
  })

  it('tìm bạn bè: từ khoá chỉ nằm trong thân yêu cầu, truyền được tín hiệu huỷ', async () => {
    let seen
    crmApi.defaults.adapter = (config) => { seen = config; return ok(config, { items: [], more: false }) }
    const { signal } = new AbortController()
    await expect(inboxApi.searchZaloPeople('nguyen', 'k1', signal)).resolves.toEqual({ items: [], more: false })
    expect(seen).toMatchObject({ method: 'post', url: '/zalo-personal/people/search', signal })
    expect(JSON.parse(seen.data)).toEqual({ q: 'nguyen', channelId: 'k1' })
    crmApi.defaults.adapter = (config) => ok(config, '<html>')
    await expect(inboxApi.searchZaloPeople('nguyen')).rejects.toThrow()
  })

  it('đổi từ người A sang B khi GET của A còn treo: ô B trống, POST mang mã B, quay lại A còn chữ (AC 10b)', async () => {
    let release
    const result = await show(personUi('a'))
    type('chữ cho A')
    people.a = new Promise((resolve) => { release = resolve })
    await wait(15000)
    await move(result, personUi('b'))
    expect(box()).toHaveValue('')
    await run(() => release(person({ view: view({ mode: 'tam-dung' }) })))
    expect(box()).not.toBeDisabled()
    post = lost
    type('chữ cho B')
    await press(sendButton())
    expect(posts()).toEqual([expect.objectContaining({ url: toPerson('b'), body: expect.objectContaining({ text: 'chữ cho B' }) })])
    people.a = person()
    await move(result, personUi('a'))
    expect(box()).toHaveValue('chữ cho A')
  })

  it('gửi thành công: chuyển sang hội thoại đúng một lần, nháp trống ở cả hai khoá', async () => {
    await show(<Host personId="a" />)
    type('Chào bạn')
    await press(sendButton())
    await wait(30000)
    expect(opened).toEqual(['c1'])
    expect(posts()).toEqual([expect.objectContaining({ url: toPerson('a') })])
    expect(box()).toHaveValue('')
    cleanup()
    await show(personUi('a'))
    expect(box()).toHaveValue('')
  })

  it('GET đã có hội thoại: chuyển đúng một lần dù còn hỏi tiếp', async () => {
    people.a = person({ conversationId: 'c1' })
    await show(personUi('a'))
    await wait(60000)
    expect(opened).toEqual(['c1'])
  })

  it('phản hồi về sau khi đã rời khung: nối nháp nhưng không kéo nhân viên sang hội thoại', async () => {
    const held = hold()
    post = held.post
    const result = await show(personUi('a'))
    type('Chào bạn')
    await press(sendButton())
    await move(result, personUi('b'))
    await run(() => held.ok())
    expect(opened).toEqual([])
    await move(result, conversationUi('c1'))
    expect(box()).toHaveValue('')
  })

  it('mất phản hồi rồi bấm lại: cùng requestId và nội dung (AC 11)', async () => {
    post = lost
    await show(personUi('a'))
    type('Chào bạn')
    await press(sendButton())
    expect(box()).toHaveValue('Chào bạn')
    post = (config) => accept(config)
    await press(sendButton())
    expect(posts()).toHaveLength(2)
    expect(posts()[1]).toEqual(posts()[0])
    expect(opened).toEqual(['c1'])
  })

  it('mất phản hồi, GET sau đó 404: "Thử lại" gửi đúng requestId cũ và chuyển được sang hội thoại', async () => {
    post = lost
    await show(<Host personId="a" />)
    type('Chào bạn')
    await press(sendButton())
    people.a = 404
    await wait(15000)
    expect(screen.getByTestId('zalo-send-status')).toHaveTextContent(GONE)
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('Chào bạn')
    expect(screen.getByText(`${UNSURE_LINE} Chào bạn`)).toBeInTheDocument()
    post = (config) => accept(config)
    await press(retryButton())
    expect(posts()).toHaveLength(2)
    expect(posts()[1]).toEqual(posts()[0])
    expect(opened).toEqual(['c1'])
    expect(box()).toHaveValue('')
    expect(retryButton()).toBeNull()
  })

  it('"Thử lại" cũng 404: bỏ yêu cầu chờ, giữ chữ, khoá ô gửi', async () => {
    post = lost
    await show(personUi('a'))
    type('Chào bạn')
    await press(sendButton())
    people.a = 404
    await wait(15000)
    post = (config) => fail(config, 404)
    await press(retryButton())
    expect(retryButton()).toBeNull()
    expect(screen.getByTestId('zalo-send-status')).toHaveTextContent(GONE)
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('Chào bạn')
  })

  it('409 tam-dung: chữ còn, không chuyển', async () => {
    post = (config) => { people.a = person({ view: view({ mode: 'tam-dung' }) }); return fail(config, 409, { data: { reason: 'tam-dung' } }) }
    await show(personUi('a'))
    type('Chào bạn')
    await press(sendButton())
    expect(screen.getByRole('alert')).toHaveTextContent('Tài khoản đang tạm dừng gửi')
    expect(box()).toHaveValue('Chào bạn')
    expect(opened).toEqual([])
  })

  it.each(['GET', 'POST'])('%s 404: câu không còn trong danh sách, chữ còn, khoá gửi', async (method) => {
    await show(personUi('a'))
    type('Chào bạn')
    if (method === 'GET') {
      people.a = 404
      await wait(15000)
    } else {
      post = (config) => fail(config, 404, { message: 'Không tìm thấy.' })
      await press(sendButton())
    }
    expect(screen.getByTestId('zalo-send-status')).toHaveTextContent(GONE)
    expect(screen.queryByRole('alert')).toBeNull()
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('Chào bạn')
    expect(sendButton()).toBeDisabled()
    expect(retryButton()).toBeNull()
  })

  it('404 ngay lần hỏi đầu: vẫn hiện câu và ô đã khoá thay cho hướng dẫn', async () => {
    people.a = 404
    await show(personUi('a'))
    expect(screen.getByTestId('zalo-send-status')).toHaveTextContent(GONE)
    expect(box()).toBeDisabled()
    expect(screen.queryByTestId('guide')).toBeNull()
  })

  it.each([
    ['CRM trả 500', (config) => fail(config, 500)],
    ['mất mạng', () => lost()],
  ])('hỏi trạng thái lần đầu hỏng (%s): báo mất kết nối, hỏi lại rồi hiện ô soạn', async (_, broken) => {
    const usual = crmApi.defaults.adapter
    crmApi.defaults.adapter = broken
    await show(personUi('a'))
    expect(screen.getByRole('status')).toHaveTextContent('Mất kết nối với CRM, chưa gửi được')
    expect(screen.queryByTestId('guide')).toBeNull()
    crmApi.defaults.adapter = usual
    await wait(15000)
    expect(box()).not.toBeDisabled()
    expect(screen.queryByText('Mất kết nối với CRM, chưa gửi được')).toBeNull()
  })

  it('hội thoại đã có mà hỏi trạng thái hỏng thì vẫn giữ hướng dẫn', async () => {
    conversations.c1 = 500
    await show(conversationUi('c1'))
    expect(screen.getByTestId('guide')).toBeInTheDocument()
  })

  it.each([
    ['chưa bật gửi', () => person({ view: view({ mode: 'chua-bat' }) })],
    ['người không còn trong danh sách', () => 404],
  ])('ô khoá (%s): không hiện câu nhắc gửi chữ trước', async (_, state) => {
    people.a = state()
    await show(personUi('a'))
    expect(box()).toBeDisabled()
    expect(screen.queryByText(PHOTO_LATER)).toBeNull()
    expect(screen.getByTestId('btn-zalo-image')).not.toHaveAttribute('title', PHOTO_LATER)
  })

  it('nút ảnh khoá kèm câu giải thích dù imageReady', async () => {
    await show(personUi('a'))
    expect(screen.getByTestId('btn-zalo-image')).toBeDisabled()
    expect(screen.getByText(PHOTO_LATER)).toBeInTheDocument()
    cleanup()
    await show(conversationUi('c1'))
    expect(screen.getByTestId('btn-zalo-image')).not.toBeDisabled()
    expect(screen.queryByText(PHOTO_LATER)).toBeNull()
  })

  it('tin không gửi được sau khi đã chuyển: chữ về ô soạn của hội thoại thật', async () => {
    post = (config) => accept(config, 'c1', { status: 'cho-may', hasMessage: false, canCancel: true })
    await show(<Host personId="a" />)
    type('Chào bạn')
    conversations.c1 = view({ attempt: attempt({ status: 'cho-may', hasMessage: false }) })
    await press(sendButton())
    expect(box()).toHaveValue('')
    conversations.c1 = view({ attempt: attempt({ status: 'chua-gui', reason: 'qua-lau', hasMessage: false, requestId: posts()[0].body.requestId }) })
    await wait(2000)
    expect(box()).toHaveValue('Chào bạn')
  })

  it('nối khi cả hai có chữ: còn nguyên hai phần, gọi lại không nhân đôi; đổi người dùng thì xoá cả mối nối', async () => {
    const result = await show(personUi('a'))
    type('phần người')
    await move(result, conversationUi('c1'))
    type('phần hội thoại')
    await run(() => { linkDraft('a', 'c1'); linkDraft('a', 'c1') })
    expect(box()).toHaveValue('phần hội thoại\nphần người')
    await move(result, personUi('a'))
    expect(box()).toHaveValue('phần hội thoại\nphần người')
    type('sửa ở khung người')
    await move(result, conversationUi('c1'))
    expect(box()).toHaveValue('sửa ở khung người')
    await run(() => linkDraft('a', 'c1'))
    expect(box()).toHaveValue('sửa ở khung người')
    expect(posts()).toEqual([])

    await run(() => useAuthStore.getState().setAuth('t2', { id: 'u2', displayName: 'Nhân viên B', roles: ['Reviewer'] }))
    await run(() => setDraft(draftKey(null, 'a'), 'của người sau'))
    await move(result, conversationUi('c1'))
    expect(box()).toHaveValue('')
  })

  it('hai khoá chờ R1 và R2: nối không gửi gì, thử lại đúng mã và nội dung cũ, xong cả hai thì nối nốt', async () => {
    post = lost
    const result = await show(conversationUi('c1'))
    type('tin một')
    await press(sendButton())
    await move(result, personUi('a'))
    type('tin hai')
    await press(sendButton())
    const [first, second] = posts()
    await run(() => linkDraft('a', 'c1'))
    expect(box()).toHaveValue('tin hai')
    await move(result, conversationUi('c1'))
    expect(box()).toHaveValue('tin một')
    expect(screen.getByText(`${UNSURE_LINE} tin hai`)).toBeInTheDocument()
    expect(posts()).toHaveLength(2)

    post = (config) => accept(config)
    await press(sendButton())
    expect(posts()[2]).toEqual(first)
    expect(box()).toHaveValue('')
    await move(result, personUi('a'))
    expect(box()).toHaveValue('tin hai') // còn R2 nên chưa nối
    await move(result, conversationUi('c1'))
    await press(retryButton())
    expect(posts()[3]).toEqual(second)
    expect(retryButton()).toBeNull()
    expect(box()).toHaveValue('')
    await move(result, personUi('a'))
    type('sau khi nối')
    await move(result, conversationUi('c1'))
    expect(box()).toHaveValue('sau khi nối')
  })

  it('POST(X) còn treo, gõ Y ở hội thoại rồi nối: X xong thì ô soạn còn đúng Y và lần gửi kế tiếp chỉ gửi Y', async () => {
    const held = hold()
    post = held.post
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c1'))
    type('Y')
    await run(() => linkDraft('a', 'c1'))
    expect(retryButton()).toBeNull() // còn đang bay
    await run(() => held.ok())
    expect(box()).toHaveValue('Y')
    expect(posts()).toHaveLength(1)
    post = (config) => accept(config)
    await press(sendButton())
    expect(posts()).toHaveLength(2)
    expect(posts()[1]).toMatchObject({ url: toConversation('c1'), body: { text: 'Y' } })
  })

  it('POST(X) lỗi mạng: không tự gửi lại, có "Thử lại" gửi đúng (R, X) qua đường people, ô soạn vẫn là Y', async () => {
    const held = hold()
    post = held.post
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c1'))
    type('Y')
    await run(() => linkDraft('a', 'c1'))
    await run(() => held.lose())
    cleanup()
    await show(conversationUi('c1'))
    await wait(30000)
    expect(posts()).toHaveLength(1)
    expect(screen.getByText(`${UNSURE_LINE} X`)).toBeInTheDocument()
    expect(box()).toHaveValue('Y')

    post = lost
    await press(retryButton())
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    expect(retryButton()).not.toBeNull()
    post = (config) => accept(config)
    await press(retryButton())
    expect(posts()).toHaveLength(3)
    expect(posts()[1]).toEqual(posts()[0])
    expect(posts()[2]).toEqual(posts()[0])
    expect(retryButton()).toBeNull()
    expect(screen.queryByRole('alert')).toBeNull()
    expect(box()).toHaveValue('Y')
  })

  it('"Thử lại" ở hội thoại trả 404: bỏ yêu cầu chờ, giữ chữ và nối như chữ thường', async () => {
    post = lost
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c1'))
    type('Y')
    await run(() => linkDraft('a', 'c1'))
    post = (config) => fail(config, 404)
    await press(retryButton())
    expect(retryButton()).toBeNull()
    expect(screen.getByRole('alert')).toHaveTextContent(GONE)
    expect(box()).toHaveValue('Y\nX')
    expect(box()).not.toBeDisabled()
  })

  /** POST(X) mất phản hồi ở khung người, gõ Y ở hội thoại rồi nối: hai mục được giữ riêng. */
  const heldPair = async () => {
    post = lost
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c1'))
    type('Y')
    await run(() => linkDraft('a', 'c1'))
    expect(screen.getByText(`${UNSURE_LINE} X`)).toBeInTheDocument()
    return result
  }

  it('"Thử lại" lỗi mạng rồi CRM trả lượt đó: câu lỗi cũ cũng mất', async () => {
    await heldPair()
    await press(retryButton())
    expect(screen.getByRole('alert')).toHaveTextContent('Không kết nối được')
    conversations.c1 = view({ attempt: attempt({ text: 'X', requestId: posts()[0].body.requestId }) })
    await wait(15000)
    expect(retryButton()).toBeNull()
    expect(screen.queryByRole('alert')).toBeNull()
    expect(box()).toHaveValue('Y')
  })

  it('CRM trả lượt đang hoãn không xoá câu lỗi mới hơn của tin khác', async () => {
    await heldPair()
    post = lost
    await press(sendButton())
    expect(posts()).toHaveLength(2)
    expect(screen.getByRole('alert')).toHaveTextContent('Tin vẫn giữ trong ô soạn')
    conversations.c1 = view({ attempt: attempt({ text: 'X', requestId: posts()[0].body.requestId }) })
    await wait(15000)
    expect(retryButton()).toBeNull()
    expect(screen.getByRole('alert')).toHaveTextContent('Tin vẫn giữ trong ô soạn')
    expect(box()).toHaveValue('Y')
  })

  it('POST cho người về tới khi đang xem hội thoại khác: không hỏi lại hội thoại đó', async () => {
    const held = hold()
    post = held.post
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c2'))
    calls.length = 0
    await run(() => held.ok())
    expect(calls.filter((call) => call.url === toConversation('c2'))).toEqual([])
  })

  it.each([
    ['da-gui', 'Y'],
    ['chua-gui', 'Y\nX'],
  ])('CRM trả lượt %s của yêu cầu đang hoãn: ẩn dòng chưa chắc và nối nốt, không tự gửi', async (status, text) => {
    await heldPair()
    conversations.c1 = view({ attempt: attempt({ status, reason: status === 'chua-gui' ? 'qua-lau' : null,
      text: 'X', requestId: posts()[0].body.requestId }) })
    await wait(15000)
    expect(screen.queryByText(`${UNSURE_LINE} X`)).toBeNull()
    expect(retryButton()).toBeNull()
    expect(box()).toHaveValue(text)
    expect(posts()).toHaveLength(1)
  })

  const nextUser = () => run(() => useAuthStore.getState().setAuth('t2', { id: 'u2', displayName: 'Nhân viên B', roles: ['Reviewer'] }))

  it('đổi người dùng khi đang hoãn nối: chữ của người sau không sang hội thoại', async () => {
    await heldPair()
    cleanup()
    await nextUser()
    await run(() => setDraft(draftKey(null, 'a'), 'của người sau'))
    await show(conversationUi('c1'))
    expect(box()).toHaveValue('')
  })

  it('phản hồi của người trước về sau khi đổi người dùng: không nối nháp của người sau', async () => {
    const held = hold()
    post = held.post
    await show(personUi('a'))
    type('X')
    await press(sendButton())
    cleanup()
    await nextUser()
    await run(() => held.ok())
    await run(() => setDraft(draftKey(null, 'a'), 'của người sau'))
    await show(conversationUi('c1'))
    expect(box()).toHaveValue('')
  })

  it('sửa chữ rồi Gửi mà lần hỏi lại trả 404: chỉ hiện câu không còn trong danh sách', async () => {
    post = lost
    await show(personUi('a'))
    type('X')
    await press(sendButton())
    type('X sửa')
    people.a = 404
    await press(sendButton())
    expect(screen.getByTestId('zalo-send-status')).toHaveTextContent(GONE)
    expect(screen.queryByRole('alert')).toBeNull()
    expect(screen.getByText(`${UNSURE_LINE} X`)).toBeInTheDocument()
    expect(box()).toHaveValue('X sửa')
    expect(posts()).toHaveLength(1)
  })

  it('POST ở khung người về khi hội thoại đã mở: khung hội thoại hỏi lại ngay', async () => {
    const held = hold()
    post = held.post
    const result = await show(personUi('a'))
    type('X')
    await press(sendButton())
    await move(result, conversationUi('c1'))
    conversations.c1 = view({ attempt: attempt({ status: 'cho-may', text: 'X', hasMessage: false }) })
    await run(() => held.ok())
    expect(screen.getByTestId('zalo-send-attempt')).toHaveTextContent('X')
  })
})
