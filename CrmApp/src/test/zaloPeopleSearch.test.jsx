import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, renderHook, screen, fireEvent, waitFor, within, act } from '@testing-library/react'
import { MemoryRouter, useNavigate } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import ZaloPeopleResults from '../features/inbox/components/ZaloPeopleResults'
import useZaloPeopleSearch, { showsZaloPeople } from '../features/inbox/components/useZaloPeopleSearch'
import { draftKey, setDraft, useZaloDraft } from '../features/inbox/components/useZaloPersonalSend'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'

const person = (id, extra = {}) => ({
  personId: id, name: `Bạn ${id}`, avatarUrl: null, channelId: 'zp-1', accountName: 'Lan Zalo', conversationId: null, ...extra,
})
const page = (items, more = false) => ({ items, more })

function deferred() {
  let resolve
  let reject
  const promise = new Promise((ok, fail) => { resolve = ok; reject = fail })
  return { promise, resolve, reject }
}

const signIn = (roles = ['Reviewer']) => useAuthStore.getState().setAuth('token', { id: 'agent', displayName: 'Lan', roles })
const draftText = (conversationId) => renderHook(() => useZaloDraft(conversationId)).result.current

afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  act(() => useAuthStore.getState().clearAuth())
})

describe('showsZaloPeople', () => {
  const base = { keyword: 'ng', source: null, kind: null, zaloKind: null }
  it.each([
    ['2 ký tự, không lọc', {}, true, true],
    ['nguồn Zalo, loại cá nhân', { source: 'zalo', zaloKind: 'personal' }, true, true],
    ['chỉ tin nhắn', { kind: 1 }, true, true],
    ['không có quyền gửi', {}, false, false],
    ['1 ký tự sau khi cắt', { keyword: '  n  ' }, true, false],
    ['chưa gõ gì', { keyword: undefined }, true, false],
    ['quá 100 ký tự máy chủ nhận', { keyword: 'a'.repeat(101) }, true, false],
    ['chỉ bình luận', { kind: 2 }, true, false],
    ['nguồn Facebook', { source: 'messenger' }, true, false],
    ['Zalo OA', { source: 'zalo', zaloKind: 'oa' }, true, false],
  ])('%s', (_, change, canSend, expected) => {
    expect(showsZaloPeople({ ...base, ...change }, canSend)).toBe(expected)
  })
})

describe('useZaloPeopleSearch', () => {
  let search
  let replies
  const renders = []

  beforeEach(() => {
    signIn()
    vi.useFakeTimers()
    replies = []
    renders.length = 0
    search = vi.spyOn(inboxApi, 'searchZaloPeople').mockImplementation(() => {
      const reply = deferred()
      replies.push(reply)
      return reply.promise
    })
  })

  const mount = (initial = { q: 'ng', channelId: 'zp-1', enabled: true }) => renderHook((props) => {
    const result = useZaloPeopleSearch(props)
    renders.push({ ...props, ids: result.items.map((item) => item.personId), more: result.more, error: result.error })
    return result
  }, { initialProps: initial })

  const wait = (ms = 300) => act(() => vi.advanceTimersByTimeAsync(ms))
  const answer = (index, data) => act(async () => replies[index].resolve(data))

  it('đợi 300 ms rồi mới hỏi, gửi từ khoá đã cắt và đúng tài khoản', async () => {
    mount({ q: ' ng ', channelId: 'zp-1', enabled: true })
    await wait(299)
    expect(search).not.toHaveBeenCalled()
    await wait(1)
    expect(search).toHaveBeenCalledTimes(1)
    expect(search.mock.calls[0].slice(0, 2)).toEqual(['ng', 'zp-1'])
  })

  it('tắt thì không hỏi', async () => {
    const { result } = mount({ q: 'ng', channelId: null, enabled: false })
    await wait(1000)
    expect(search).not.toHaveBeenCalled()
    expect(result.current.items).toEqual([])
  })

  it('đổi từ khoá thì huỷ yêu cầu cũ; kết quả cũ về muộn bị bỏ', async () => {
    const { result, rerender } = mount()
    await wait()
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    expect(search.mock.calls[0][2].aborted).toBe(true)
    await wait()
    await answer(1, page([person('moi')]))
    await answer(0, page([person('cu')], true))
    expect(result.current.items.map((item) => item.personId)).toEqual(['moi'])
    expect(result.current.more).toBe(false)
  })

  it('đổi tài khoản hay từ khoá thì dòng cũ mất ngay trong lần vẽ đó, cả lúc đang đợi', async () => {
    const { result, rerender } = mount({ q: 'ng', channelId: 'zp-1', enabled: true })
    await wait()
    await answer(0, page([person('a')], true))
    expect(result.current.items).toHaveLength(1)

    renders.length = 0
    rerender({ q: 'ng', channelId: 'zp-2', enabled: true })
    await wait(299)
    expect(search).toHaveBeenCalledTimes(1)
    await wait(1)
    expect(search.mock.calls[1].slice(0, 2)).toEqual(['ng', 'zp-2'])
    expect(renders.filter((x) => x.ids.length || x.more)).toEqual([])

    await answer(1, page([person('b', { channelId: 'zp-2' })]))
    renders.length = 0
    rerender({ q: 'ngu', channelId: 'zp-2', enabled: true })
    expect(renders.filter((x) => x.ids.length)).toEqual([])
  })

  it('tắt thì trả rỗng ngay', async () => {
    const { result, rerender } = mount()
    await wait()
    await answer(0, page([person('a')], true))
    renders.length = 0
    rerender({ q: 'ng', channelId: 'zp-1', enabled: false })
    expect(renders.filter((x) => x.ids.length || x.more || x.error)).toEqual([])
    expect(result.current.items).toEqual([])
  })

  it('lỗi chỉ thuộc về cặp của nó', async () => {
    const { result, rerender } = mount()
    await wait()
    await act(async () => replies[0].reject(new Error('mất mạng')))
    expect(result.current.error).toBe(true)
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    expect(result.current.error).toBe(false)
  })

  it('quay lại từ khoá đã lỗi trước khi có kết quả mới: câu lỗi cũ không hiện lại', async () => {
    const { rerender } = mount()
    await wait()
    await act(async () => replies[0].reject(new Error('mất mạng')))
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    renders.length = 0
    rerender({ q: 'ng', channelId: 'zp-1', enabled: true })
    expect(renders.filter((x) => x.error)).toEqual([])
  })

  it('câu lỗi mất sau lần tìm thành công kế tiếp', async () => {
    const { result, rerender } = mount()
    await wait()
    await act(async () => replies[0].reject(new Error('mất mạng')))
    expect(result.current.error).toBe(true)
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    await wait()
    await answer(1, page([person('a')]))
    expect(result.current.error).toBe(false)
    expect(result.current.items).toHaveLength(1)
  })

  it('phản hồi về muộn của lần tìm đã bỏ không nối nháp', async () => {
    setDraft(draftKey(null, 'muon'), 'chữ của người này')
    const { rerender } = mount()
    await wait()
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    await answer(0, page([person('muon', { conversationId: 'hoi-muon' })]))
    expect(draftText('hoi-muon')).toBe('')
    expect(draftText(draftKey(null, 'muon'))).toBe('chữ của người này')
  })

  it('nối nháp của mọi người đã có hội thoại ngay khi nhận', async () => {
    setDraft(draftKey(null, 'n1'), 'chữ một')
    setDraft(draftKey(null, 'n2'), 'chữ hai')
    mount()
    await wait()
    await answer(0, page([person('n1', { conversationId: 'hoi-1' }), person('n2', { conversationId: 'hoi-2' })]))
    expect(draftText('hoi-1')).toBe('chữ một')
    expect(draftText('hoi-2')).toBe('chữ hai')
  })

  it('linkConversation ghi mã vào dòng đang giữ, chỉ đúng người đó', async () => {
    const { result } = mount()
    await wait()
    await answer(0, page([person('a'), person('b')]))
    act(() => result.current.linkConversation('a', 'hoi-a'))
    expect(result.current.items.map((item) => item.conversationId)).toEqual(['hoi-a', null])
  })

  it('linkConversation cũng áp vào kết quả đang trên đường về, nhưng không đè mã đã có', async () => {
    const { result } = mount()
    await wait()
    act(() => {
      result.current.linkConversation('a', 'hoi-a')
      result.current.linkConversation('b', 'hoi-khac')
    })
    await answer(0, page([person('a'), person('b', { conversationId: 'hoi-b' })]))
    expect(result.current.items.map((item) => item.conversationId)).toEqual(['hoi-a', 'hoi-b'])
  })

  it('mã đã nối không dính sang lần tìm sau: lần đó máy chủ trả gì thì dùng nấy', async () => {
    const { result, rerender } = mount()
    await wait()
    act(() => result.current.linkConversation('a', 'hoi-a'))
    await answer(0, page([person('a')]))
    rerender({ q: 'ngu', channelId: 'zp-1', enabled: true })
    await wait()
    await answer(1, page([person('a')]))
    expect(result.current.items[0].conversationId).toBeNull()
  })
})

describe('Từ khoá tìm chỉ nằm trong thân yêu cầu', () => {
  it('URL không chứa từ khoá và không ghi vào bộ nhớ trình duyệt', async () => {
    const post = vi.spyOn(crmApi, 'post').mockResolvedValue({ data: { data: page([]) } })
    const stored = vi.spyOn(Storage.prototype, 'setItem')
    renderHook(() => useZaloPeopleSearch({ q: 'tu-khoa-rieng', channelId: 'zp-1', enabled: true }))
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    const [url, body] = post.mock.calls[0]
    expect(url).toBe('/zalo-personal/people/search')
    expect(body).toEqual({ q: 'tu-khoa-rieng', channelId: 'zp-1' })
    expect(stored).not.toHaveBeenCalled()
  })
})

describe('ZaloPeopleResults', () => {
  const show = (props) => render(
    <ZaloPeopleResults items={[]} more={false} error={false} shownConversationIds={new Set()} onSelect={() => {}} {...props} />,
  )

  it('không có ai thì không hiện mục', () => {
    const { container } = show()
    expect(container).toBeEmptyDOMElement()
  })

  it('mỗi dòng là một nút có tên, tên tài khoản, "Đã có hội thoại"; bấm thì đưa dòng lên', () => {
    const onSelect = vi.fn()
    const old = person('a', { conversationId: 'hoi-a' })
    show({ items: [old, person('b')], onSelect, selectedPersonId: 'b' })
    const section = screen.getByRole('region', { name: 'Bạn bè Zalo' })
    const [first, second] = within(section).getAllByRole('button')
    expect(first).toHaveAccessibleName(/Bạn a.*Lan Zalo.*Đã có hội thoại/)
    expect(second).toHaveAccessibleName(/Bạn b.*Lan Zalo/)
    expect(second).not.toHaveAccessibleName(/Đã có hội thoại/)
    expect(second).toHaveAttribute('aria-current', 'true')
    expect(first).not.toHaveAttribute('aria-current')
    fireEvent.click(first)
    expect(onSelect).toHaveBeenCalledWith(old)
  })

  it('tên trống thì có chữ thay, cũng là tên của nút', () => {
    show({ items: [person('a', { name: '' })] })
    expect(screen.getByRole('button', { name: /Bạn Zalo chưa có tên/ })).toHaveTextContent('Bạn Zalo chưa có tên')
  })

  it('ảnh hỏng thì còn chữ cái đầu', () => {
    const { container } = show({ items: [person('a', { avatarUrl: 'https://example.com/a.jpg' })] })
    fireEvent.error(container.querySelector('img'))
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('.crm-conv-avatar-image')).toHaveTextContent('B')
  })

  it('bỏ dòng có hội thoại đang nằm trong danh sách phía trên', () => {
    show({ items: [person('a', { conversationId: 'hoi-a' }), person('b')], shownConversationIds: new Set(['hoi-a']) })
    expect(screen.getAllByRole('button')).toHaveLength(1)
    expect(screen.queryByText('Bạn a')).toBeNull()
  })

  it('còn nữa thì nhắc gõ thêm; lỗi thì báo', () => {
    const { rerender } = show({ items: [person('a')], more: true })
    expect(screen.getByText('Gõ thêm để thu hẹp')).toBeInTheDocument()
    rerender(<ZaloPeopleResults items={[]} more={false} error shownConversationIds={new Set()} onSelect={() => {}} />)
    expect(screen.getByText('Chưa tìm được bạn bè Zalo')).toBeInTheDocument()
    expect(screen.queryByText('Gõ thêm để thu hẹp')).toBeNull()
  })
})

describe('Inbox: mục "Bạn bè Zalo"', () => {
  const bubble = (id, name) => ({
    socialChannelId: id, name, avatarUrl: null, platform: 3, unreadConversations: 0, lastMessageAt: '2026-12-16T01:00:00Z', isZaloPersonal: true,
  })
  const conversation = { id: 'hoi-a', kind: 1, displayName: 'Khách đã nhắn', snippet: 'chào', unreadCount: 0, socialChannelId: 'zp-1' }
  let search

  beforeEach(() => {
    localStorage.clear()
    signIn()
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([{ key: 'zalo', label: 'Zalo', unread: 0, platform: 3 }])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([bubble('zp-1', 'Lan Zalo'), bubble('zp-2', 'Huệ Zalo')])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [conversation], total: 1 })
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValue({ conversation: {}, messages: [] })
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    search = vi.spyOn(inboxApi, 'searchZaloPeople').mockResolvedValue(page([person('a', { conversationId: 'hoi-a' }), person('b')], true))
  })

  const open = (url = '/inbox') => render(<MemoryRouter initialEntries={[url]}><InboxFeature /></MemoryRouter>)
  const type = (value) => fireEvent.change(screen.getByPlaceholderText(/Tìm theo tên khách/), { target: { value } })
  const settle = () => act(() => new Promise((done) => setTimeout(done, 400)))
  const section = () => screen.queryByRole('region', { name: 'Bạn bè Zalo' })

  it('1 ký tự thì không hỏi; 2 ký tự thì hỏi, bỏ dòng đã có ở trên nhưng vẫn nối nháp của người đó', async () => {
    setDraft(draftKey(null, 'a'), 'chữ chờ nối')
    open()
    type('n')
    await settle()
    expect(search).not.toHaveBeenCalled()

    type('ng')
    await waitFor(() => expect(section()).not.toBeNull())
    expect(search).toHaveBeenCalledTimes(1)
    expect(search.mock.calls[0].slice(0, 2)).toEqual(['ng', null])
    expect(within(section()).getByRole('button', { name: /Bạn b/ })).toBeInTheDocument()
    expect(within(section()).queryByRole('button', { name: /Bạn a/ })).toBeNull()
    expect(within(section()).getByText('Gõ thêm để thu hẹp')).toBeInTheDocument()
    expect(draftText('hoi-a')).toBe('chữ chờ nối')
  })

  it.each([
    ['vai trò không được gửi', ['Viewer'], '/inbox'],
    ['nguồn Facebook', ['Reviewer'], '/inbox?source=messenger'],
    ['chỉ bình luận', ['Reviewer'], '/inbox?kind=comment'],
  ])('%s thì không hỏi', async (_, roles, url) => {
    signIn(roles)
    open(url)
    type('nguyen')
    await settle()
    expect(search).not.toHaveBeenCalled()
    expect(section()).toBeNull()
  })

  it.each(['Admin', 'ContentManager'])('%s cũng tìm được bạn bè', async (role) => {
    signIn([role])
    open()
    type('ng')
    await waitFor(() => expect(section()).not.toBeNull())
    expect(search).toHaveBeenCalledTimes(1)
  })

  it('đang chọn tài khoản OA thì không tìm bạn bè Zalo', async () => {
    inboxApi.getChannelActivity.mockResolvedValue([bubble('zp-1', 'Lan Zalo'), { ...bubble('oa-1', 'Cửa hàng OA'), isZaloPersonal: false }])
    open('/inbox?source=zalo')
    const bubbles = await screen.findByTestId('inbox-channel-bubbles')
    fireEvent.click(await within(bubbles).findByRole('button', { name: /^Cửa hàng OA,/ }))
    type('nguyen')
    await settle()
    expect(search).not.toHaveBeenCalled()
    expect(section()).toBeNull()
  })

  it('đổi sang tài khoản khác: dòng của tài khoản cũ mất ngay, hỏi lại đúng tài khoản', async () => {
    open('/inbox?source=zalo')
    const bubbles = await screen.findByTestId('inbox-channel-bubbles')
    fireEvent.click(await within(bubbles).findByRole('button', { name: /^Lan Zalo,/ }))
    type('ng')
    await waitFor(() => expect(section()).not.toBeNull())
    expect(search).toHaveBeenLastCalledWith('ng', 'zp-1', expect.anything())

    search.mockReturnValue(new Promise(() => {}))
    fireEvent.click(within(bubbles).getByRole('button', { name: /^Huệ Zalo,/ }))
    expect(section()).toBeNull()
    await waitFor(() => expect(search).toHaveBeenLastCalledWith('ng', 'zp-2', expect.anything()))
    expect(section()).toBeNull()
  })

  it('bấm một dòng thì dòng đó được đánh dấu; chọn hội thoại thì bỏ dấu', async () => {
    open()
    type('ng')
    const row = await screen.findByRole('button', { name: /Bạn b/ })
    fireEvent.click(row)
    expect(row).toHaveAttribute('aria-current', 'true')
    fireEvent.click(screen.getAllByText('Khách đã nhắn')[0])
    expect(row).not.toHaveAttribute('aria-current')
  })
})

describe('Inbox: nhắn tin đầu tiên cho bạn bè Zalo', () => {
  const PHOTO_LATER = 'Gửi một tin chữ trước, sau đó mới gửi ảnh được'
  const bubble = (id, name, extra) => ({
    socialChannelId: id, name, avatarUrl: null, platform: 6, unreadConversations: 0, lastMessageAt: '2026-12-16T01:00:00Z', isZaloPersonal: true, ...extra,
  })
  const conv = (id, name, extra) => ({ id, kind: 1, displayName: name, snippet: `tin của ${name}`, unreadCount: 0, socialChannelId: 'zp-1', platform: 6, ...extra })
  const NAMES = { 'c-a': 'Nguyễn A', 'c-b': 'Nguyễn B', 'c-d': 'Nguyễn D', 'hoi-x': 'Khách đã nhắn' }
  const detailOf = (id) => ({
    conversation: { participantName: NAMES[id], socialChannelId: 'zp-1', replyPolicy: { reasonCode: 'ZaloPersonalReplyInZalo' } },
    messages: [],
  })
  const view = (extra) => ({ mode: 'san-sang', accountName: 'Lan Zalo', pauseReason: null, attempt: null, imageReady: true, ...extra })
  const sent = (requestId, text) => ({ id: 'l1', requestId, text, status: 'da-gui', hasMessage: true, kind: 'text', canCancel: false, canResolve: false })
  const refusal = (reason) => Object.assign(new Error('409'), { response: { status: 409, data: { data: { reason } } } })
  const A = person('a', { name: 'Nguyễn A', conversationId: 'c-a' })
  const B = person('b', { name: 'Nguyễn B' })
  const D = person('d', { name: 'Nguyễn D' })

  const adapter = crmApi.defaults.adapter
  let writes
  let listRows
  let friends
  let filter
  let getMessage
  let markRead
  let state
  let post
  let go

  beforeEach(() => {
    localStorage.clear()
    signIn()
    writes = []
    crmApi.defaults.adapter = (config) => {
      if (config.method !== 'get') writes.push(`${config.method} ${config.url}`)
      return Promise.reject(Object.assign(new Error('không giả lập'), { config }))
    }
    listRows = [conv('hoi-x', 'Khách đã nhắn')]
    friends = [B, D]
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([{ key: 'zalo', label: 'Zalo', unread: 0, platform: 6 }])
    vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([bubble('zp-1', 'Lan Zalo'), bubble('zp-2', 'Huệ Zalo')])
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    filter = vi.spyOn(inboxApi, 'filter').mockImplementation(async () => ({ items: listRows, total: listRows.length }))
    getMessage = vi.spyOn(inboxApi, 'getMessage').mockImplementation(async (id) => detailOf(id))
    markRead = vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'searchZaloPeople').mockImplementation(async () => page(friends))
    state = vi.spyOn(inboxApi, 'getZaloPersonSend').mockImplementation(async () => ({ conversationId: null, view: view() }))
    post = vi.spyOn(inboxApi, 'sendToZaloPerson').mockImplementation(async (personId, requestId, text) => ({
      conversationId: `c-${personId}`, view: view({ attempt: sent(requestId, text) }),
    }))
    vi.spyOn(inboxApi, 'zaloSendState').mockResolvedValue(view())
    vi.spyOn(inboxApi, 'zaloSend').mockResolvedValue(view())
  })
  afterEach(() => { crmApi.defaults.adapter = adapter })

  function Navigator() {
    const navigate = useNavigate()
    React.useEffect(() => { go = navigate }, [navigate])
    return null
  }
  const open = async (url = '/inbox') => {
    const result = render(<MemoryRouter initialEntries={[url]}><Navigator /><InboxFeature /></MemoryRouter>)
    await screen.findByTestId('inbox-feature')
    await settle(0)
    return result
  }
  const settle = (ms = 0) => act(() => new Promise((done) => setTimeout(done, ms)))
  const type = (value) => fireEvent.change(screen.getByPlaceholderText(/Tìm theo tên khách/), { target: { value } })
  const find = async (value = 'Nguyễn') => { type(value); await settle(350) }
  const section = () => screen.queryByRole('region', { name: 'Bạn bè Zalo' })
  const row = (name) => within(section()).getByRole('button', { name: new RegExp(name) })
  const pick = async (name) => { await act(async () => { fireEvent.click(row(name)) }) }
  const pane = () => screen.queryByTestId('zalo-person-draft')
  const paneName = () => within(pane()).getByRole('heading').textContent
  const detailName = () => screen.queryByTestId('detail-display-name')?.textContent ?? null
  const box = () => screen.getByPlaceholderText('Nhập tin nhắn…')
  const write = (text) => fireEvent.change(box(), { target: { value: text } })
  const send = async () => { await act(async () => { fireEvent.click(screen.getByTestId('btn-zalo-send')) }); await settle() }
  const listItem = (id) => screen.queryByTestId(`conv-item-${id}`)
  const clickItem = async (id) => { await act(async () => { fireEvent.click(listItem(id)) }) }
  const bubbleClick = async (name) => {
    const bubbles = await screen.findByTestId('inbox-channel-bubbles')
    const button = await within(bubbles).findByRole('button', { name: new RegExp(`^${name},`) })
    await act(async () => { fireEvent.click(button) })
  }
  const readIds = () => markRead.mock.calls.map((call) => call[1])
  /** Giữ phản hồi của lần gọi tới; `match` chọn lời gọi cần giữ, các lời gọi khác chạy như thường. */
  const holdOn = (spy, match = () => true) => {
    const held = deferred()
    const usual = spy.getMockImplementation()
    spy.mockImplementation((...args) => (match(...args) ? held.promise : usual(...args)))
    return { ...held, release: () => spy.mockImplementation(usual) }
  }
  const answer = async (held, value) => { await act(async () => { held.resolve(value) }); await settle() }

  it('bấm người chưa có hội thoại rồi thoát: khung trống, không ghi gì', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    expect(paneName()).toBe('Nguyễn B')
    expect(within(pane()).getByText('Lan Zalo')).toBeInTheDocument()
    expect(within(pane()).getByText('Chưa có tin nhắn nào')).toBeInTheDocument()
    expect(screen.queryByTestId('inbox-detail-pane')).toBeNull()
    expect(listItem('hoi-x')).not.toHaveClass('active')
    expect(screen.getByTestId('btn-zalo-image')).toBeDisabled()
    expect(within(pane()).getByText(PHOTO_LATER)).toBeInTheDocument()
    expect(row('Nguyễn B')).toHaveAttribute('aria-current', 'true')

    fireEvent.click(within(pane()).getByRole('button', { name: 'Quay lại danh sách' }))
    expect(pane()).toBeNull()
    expect(row('Nguyễn B')).not.toHaveAttribute('aria-current')
    expect(post).not.toHaveBeenCalled()
    expect(markRead).not.toHaveBeenCalled()
    expect(writes).toEqual([])
  })

  it('chọn người thì bỏ id khỏi URL: tải lại danh sách không kéo về hội thoại đó', async () => {
    await open('/inbox?id=hoi-x')
    await find()
    await pick('Nguyễn B')
    await find('Nguy')
    expect(paneName()).toBe('Nguyễn B')
    expect(detailName()).toBeNull()
  })

  it('gửi xong thì khung chuyển sang hội thoại thật, nút ảnh mở', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    expect(screen.getByTestId('btn-zalo-image')).toBeDisabled()
    write('Chào bạn')
    await send()
    expect(post).toHaveBeenCalledTimes(1)
    expect(pane()).toBeNull()
    expect(detailName()).toBe('Nguyễn B')
    expect(box()).toHaveValue('')
    await waitFor(() => expect(screen.getByTestId('btn-zalo-image')).toBeEnabled())
    expect(readIds()).toEqual(['c-b'])
  })

  it('bấm người đã có hội thoại thì mở đúng hội thoại đó', async () => {
    friends = [A, B]
    await open()
    await find()
    await pick('Nguyễn A')
    expect(pane()).toBeNull()
    expect(detailName()).toBe('Nguyễn A')
    expect(getMessage).toHaveBeenCalledWith('c-a')
    expect(readIds()).toEqual(['c-a'])
    expect(state).not.toHaveBeenCalled()
  })

  it('đổi sang hội thoại khác khi đang gửi thì không bị kéo về', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    const held = holdOn(post)
    await send()
    await clickItem('hoi-x')
    await answer(held, { conversationId: 'c-b', view: view() })
    expect(detailName()).toBe('Khách đã nhắn')
    expect(getMessage).not.toHaveBeenCalledWith('c-b')
  })

  it('đang mở hội thoại của người khác mà tin của người này tới nơi: vẫn theo cú bấm sau', async () => {
    friends = [A, B]
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    const sending = holdOn(post)
    await send()
    const opening = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    await answer(sending, { conversationId: 'c-b', view: view() })
    await answer(opening, detailOf('c-a'))
    expect(detailName()).toBe('Nguyễn A')
    expect(getMessage).not.toHaveBeenCalledWith('c-b')
  })

  it('quay lại danh sách khi đang gửi thì không bị kéo vào hội thoại', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    const held = holdOn(post)
    await send()
    fireEvent.click(within(pane()).getByRole('button', { name: 'Quay lại danh sách' }))
    await answer(held, { conversationId: 'c-b', view: view() })
    expect(detailName()).not.toBe('Nguyễn B')
    expect(getMessage).not.toHaveBeenCalledWith('c-b')
  })

  it('danh sách tải lại khi đang xem một người thì vẫn ở khung đó, kể cả đổi từ khoá', async () => {
    listRows = []
    await open()
    await find()
    await pick('Nguyễn B')
    listRows = [conv('hoi-x', 'Khách đã nhắn', { unreadCount: 2 })]
    await act(async () => { window.dispatchEvent(new Event('focus')) })
    await settle()
    await find('Nguyễn B')
    expect(listItem('hoi-x')).not.toBeNull()
    expect(paneName()).toBe('Nguyễn B')
    expect(detailName()).toBeNull()
    expect(markRead).not.toHaveBeenCalled()
  })

  it('bắt đầu tải, chọn người, rồi danh sách mới về: vẫn đúng khung, không đánh dấu đã đọc', async () => {
    listRows = []
    await open()
    await find()
    const held = holdOn(filter)
    await find('Nguyễn B')
    await pick('Nguyễn B')
    await answer(held, { items: [conv('hoi-x', 'Khách đã nhắn', { unreadCount: 2 })], total: 1 })
    expect(listItem('hoi-x')).not.toBeNull()
    expect(paneName()).toBe('Nguyễn B')
    expect(detailName()).toBeNull()
    expect(markRead).not.toHaveBeenCalled()
  })

  it.each([
    ['đổi tài khoản', () => bubbleClick('Huệ Zalo')],
    ['đổi nguồn', async () => { await act(async () => { fireEvent.click(screen.getByTestId('platform-rail-zalo')) }) }],
    ['chỉ bình luận', async () => { await act(async () => { go('/inbox?kind=comment') }) }],
  ])('%s thì khung người đóng', async (_, change) => {
    await open()
    await find()
    await pick('Nguyễn B')
    expect(pane()).not.toBeNull()
    await change()
    await settle(350)
    expect(pane()).toBeNull()
  })

  it('Lan, OA rồi quay lại Lan: người đã chọn không sống lại', async () => {
    vi.mocked(inboxApi.getChannelActivity).mockResolvedValue([bubble('zp-1', 'Lan Zalo'), bubble('oa-1', 'Cửa hàng OA', { isZaloPersonal: false })])
    await open('/inbox?source=zalo')
    await bubbleClick('Lan Zalo')
    await find()
    await pick('Nguyễn B')
    await bubbleClick('Cửa hàng OA')
    expect(pane()).toBeNull()
    await bubbleClick('Lan Zalo')
    await settle(350)
    expect(pane()).toBeNull()
    expect(row('Nguyễn B')).not.toHaveAttribute('aria-current')
  })

  it('bấm A khi chi tiết còn đang tải rồi bấm B: B vẫn mở, A không bị đánh dấu đã đọc', async () => {
    friends = [A, person('d', { name: 'Nguyễn D', conversationId: 'c-d' })]
    await open()
    await find()
    const held = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    await pick('Nguyễn D')
    await answer(held, detailOf('c-a'))
    expect(detailName()).toBe('Nguyễn D')
    expect(readIds()).toEqual(['c-d'])
  })

  it('đang mở A từ mục bạn bè mà bấm một người chưa có hội thoại: khung người giữ nguyên', async () => {
    friends = [A, B]
    await open()
    await find()
    const held = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    await pick('Nguyễn B')
    await answer(held, detailOf('c-a'))
    expect(paneName()).toBe('Nguyễn B')
    expect(readIds()).toEqual([])
  })

  const unreadB = conv('c-d', 'Nguyễn D', { unreadCount: 3 })
  it.each([
    ['chỉ có B chưa đọc, về sau chi tiết A', [unreadB], false],
    ['rỗng, về sau chi tiết A', [], false],
    ['chỉ có B chưa đọc, về trước chi tiết A', [unreadB], true],
  ])('danh sách của từ khoá đang tải, mở A, danh sách %s', async (_, rows, listFirst) => {
    friends = [A]
    listRows = []
    await open()
    await find()
    const list = holdOn(filter)
    await find('Nguyễn A')
    const detail = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    const listBack = () => answer(list, { items: rows, total: rows.length })
    if (listFirst) await listBack()
    await answer(detail, detailOf('c-a'))
    if (!listFirst) await listBack()
    expect(detailName()).toBe('Nguyễn A')
    expect(readIds()).toEqual(['c-a'])
  })

  it.each([
    ['tài khoản khác', () => bubbleClick('Huệ Zalo')],
    ['nguồn khác', async () => { await act(async () => { fireEvent.click(screen.getByTestId('platform-rail-zalo')) }) }],
  ])('đổi sang %s khi danh sách mới chưa về: không còn dòng cũ để bấm', async (_, change) => {
    listRows = [conv('hoi-x', 'Khách đã nhắn'), conv('c-a', 'Nguyễn A', { unreadCount: 2 })]
    await open()
    expect(listItem('c-a')).not.toBeNull()
    markRead.mockClear()
    holdOn(filter)
    await change()
    await settle()
    expect(listItem('c-a')).toBeNull()
    expect(listItem('hoi-x')).toBeNull()
    expect(markRead).not.toHaveBeenCalled()
  })

  it('lượt nền của nguồn mới về trước lượt chính: không trộn lại dòng của nguồn cũ', async () => {
    listRows = [conv('hoi-x', 'Khách đã nhắn'), conv('c-a', 'Nguyễn A', { platform: 1 })]
    await open()
    listRows = [conv('hoi-x', 'Khách đã nhắn')]
    filter.mockImplementationOnce(() => new Promise(() => {}))
    await act(async () => { fireEvent.click(screen.getByTestId('platform-rail-zalo')) })
    await act(async () => { window.dispatchEvent(new Event('focus')) })
    await settle()
    expect(listItem('hoi-x')).not.toBeNull()
    expect(listItem('c-a')).toBeNull()
  })

  it('tải danh sách bắt đầu sau cú bấm, trong khi hội thoại còn đang mở: không tự chọn dòng khác', async () => {
    friends = [A]
    listRows = []
    await open()
    await find()
    const detail = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    listRows = [conv('c-d', 'Nguyễn D', { unreadCount: 3 })]
    await find('Nguyễn A')
    expect(listItem('c-d')).not.toBeNull()
    expect(detailName()).toBeNull()
    await answer(detail, detailOf('c-a'))
    expect(detailName()).toBe('Nguyễn A')
    expect(readIds()).toEqual(['c-a'])
  })

  it('mở rộng về "Tất cả" thì giữ các dòng trong lúc chờ', async () => {
    await open('/inbox?source=zalo')
    holdOn(filter)
    await act(async () => { fireEvent.click(screen.getByTestId('platform-rail-all')) })
    await settle()
    expect(listItem('hoi-x')).not.toBeNull()
  })

  it.each([
    ['danh sách trên có người đó', true],
    ['danh sách trên không có (tìm theo dấu)', false],
  ])('sau tin đầu tiên chỉ còn một dòng bấm được cho người đó: %s', async (_, listed) => {
    friends = [B]
    listRows = []
    const { container } = await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    if (listed) listRows = [conv('c-b', 'Nguyễn B')]
    await send()
    await settle()
    const sidebar = container.querySelector('.crm-inbox-sidebar')
    const rows = within(sidebar).getAllByText('Nguyễn B').map((node) => node.closest('button, [data-testid^="conv-item-"]'))
    expect(new Set(rows).size).toBe(1)
    if (!listed) expect(row('Nguyễn B')).toHaveAccessibleName(/Đã có hội thoại/)
    expect(screen.getByPlaceholderText(/Tìm theo tên khách/)).toHaveValue('Nguyễn')
  })

  it.each([
    ['dòng hội thoại phía trên', true],
    ['dòng bạn bè', false],
  ])('chữ gõ dở hiện trong hội thoại đồng nghiệp vừa tạo, mở từ %s', async (_, listed) => {
    friends = [B, D]
    listRows = []
    await open()
    await find()
    await pick('Nguyễn B')
    write('chữ dở')
    await pick('Nguyễn D')
    friends = [{ ...B, conversationId: 'c-b' }, D]
    if (listed) listRows = [conv('c-b', 'Nguyễn B')]
    await find('Nguyễ')
    if (listed) {
      expect(within(section()).queryByRole('button', { name: /Nguyễn B/ })).toBeNull()
      await clickItem('c-b')
    } else await pick('Nguyễn B')
    await settle()
    expect(detailName()).toBe('Nguyễn B')
    expect(box()).toHaveValue('chữ dở')
    expect(post).not.toHaveBeenCalled()
    expect(inboxApi.zaloSend).not.toHaveBeenCalled()
  })

  it.each([
    ['danh sách trên có người đó', true],
    ['danh sách trên không có', false],
  ])('quay lại khi tin đầu tiên đang gửi: vẫn chỉ một dòng cho người đó, không bị mở (%s)', async (_, listed) => {
    friends = [B]
    listRows = []
    const { container } = await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    const held = holdOn(post)
    await send()
    fireEvent.click(within(pane()).getByRole('button', { name: 'Quay lại danh sách' }))
    if (listed) listRows = [conv('c-b', 'Nguyễn B')]
    await answer(held, { conversationId: 'c-b', view: view() })
    // Danh sách tự tải lại ngay, không đợi lượt nền 20 giây.
    if (listed) expect(listItem('c-b')).not.toBeNull()
    await act(async () => { window.dispatchEvent(new Event('focus')) })
    await settle()
    const sidebar = container.querySelector('.crm-inbox-sidebar')
    const rows = within(sidebar).getAllByText('Nguyễn B').map((node) => node.closest('button, [data-testid^="conv-item-"]'))
    expect(new Set(rows).size).toBe(1)
    if (!listed) expect(row('Nguyễn B')).toHaveAccessibleName(/Đã có hội thoại/)
    expect(detailName()).not.toBe('Nguyễn B')
    expect(getMessage).not.toHaveBeenCalledWith('c-b')
  })

  it('đổi người dùng khi tin đầu tiên đang gửi: phản hồi về không làm gì', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    const held = holdOn(post)
    await send()
    fireEvent.click(within(pane()).getByRole('button', { name: 'Quay lại danh sách' }))
    act(() => useAuthStore.getState().setAuth('token-2', { id: 'agent-2', displayName: 'Huệ', roles: ['Reviewer'] }))
    await settle()
    const loads = filter.mock.calls.length
    await answer(held, { conversationId: 'c-b', view: view() })
    expect(filter.mock.calls.length).toBe(loads)
    expect(row('Nguyễn B')).not.toHaveAccessibleName(/Đã có hội thoại/)
    expect(getMessage).not.toHaveBeenCalledWith('c-b')
  })

  it('mở A, đổi từ khoá, A mở xong rồi danh sách mới về chỉ có D chưa đọc: vẫn ở A, không đánh dấu D', async () => {
    friends = [A]
    listRows = []
    await open()
    await find()
    const detail = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    const list = holdOn(filter)
    await find('Nguyễn A')
    await answer(detail, detailOf('c-a'))
    await answer(list, { items: [conv('c-d', 'Nguyễn D', { unreadCount: 3 })], total: 1 })
    expect(listItem('c-d')).not.toBeNull()
    expect(detailName()).toBe('Nguyễn A')
    expect(readIds()).toEqual(['c-a'])
  })

  it('URL đang có id: mở bạn A rồi đổi từ khoá thì không quay về hội thoại cũ', async () => {
    friends = [A]
    await open('/inbox?id=hoi-x')
    await find()
    await pick('Nguyễn A')
    listRows = [conv('c-a', 'Nguyễn A'), conv('hoi-x', 'Khách đã nhắn')]
    await find('Nguyễn A')
    expect(detailName()).toBe('Nguyễn A')
  })

  it('đổi tài khoản khi hội thoại của tài khoản cũ còn đang mở: không mở nó nữa', async () => {
    friends = [A]
    listRows = []
    await open()
    await find()
    const detail = holdOn(getMessage, (id) => id === 'c-a')
    await pick('Nguyễn A')
    await bubbleClick('Huệ Zalo')
    await answer(detail, detailOf('c-a'))
    expect(detailName()).toBeNull()
    expect(readIds()).toEqual([])
  })

  it('đổi nguồn khi đang xem một người: danh sách mới lại tự chọn dòng đầu', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    await act(async () => { fireEvent.click(screen.getByTestId('platform-rail-zalo')) })
    await settle()
    expect(detailName()).toBe('Khách đã nhắn')
  })

  it('từ khung người mở một hội thoại khác: lần tải danh sách sau vẫn cập nhật lựa chọn', async () => {
    friends = [A, B]
    listRows = []
    await open()
    await find()
    await pick('Nguyễn B')
    await pick('Nguyễn A')
    expect(detailName()).toBe('Nguyễn A')
    listRows = [conv('hoi-x', 'Khách đã nhắn')]
    await find('Nguyễn A')
    expect(detailName()).toBe('Khách đã nhắn')
  })

  it('tài khoản chưa bật gửi: thấy lý do, ô soạn khoá', async () => {
    state.mockResolvedValue({ conversationId: null, view: view({ mode: 'chua-bat' }) })
    await open()
    await find()
    await pick('Nguyễn B')
    await settle()
    expect(within(pane()).getByText('Tài khoản này chưa bật gửi từ CRM')).toBeInTheDocument()
    expect(box()).toBeDisabled()
    expect(screen.getByTestId('btn-zalo-send')).toBeDisabled()
    expect(within(pane()).queryByText(PHOTO_LATER)).toBeNull()
  })

  it('công tắc tắt giữa chừng: báo lý do và giữ chữ', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    post.mockRejectedValue(refusal('chua-bat'))
    state.mockResolvedValue({ conversationId: null, view: view({ mode: 'chua-bat' }) })
    await send()
    expect(within(pane()).getByRole('alert')).toHaveTextContent('Tài khoản này chưa bật gửi từ CRM')
    expect(box()).toBeDisabled()
    expect(box()).toHaveValue('Chào bạn')
    expect(detailName()).toBeNull()
  })

  it('409 dang-co-tin: chuyển sang hội thoại của đồng nghiệp, chữ còn, không tự gửi', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    post.mockRejectedValue(refusal('dang-co-tin'))
    state.mockResolvedValue({ conversationId: 'c-b', view: view() })
    await send()
    await settle()
    expect(pane()).toBeNull()
    expect(detailName()).toBe('Nguyễn B')
    expect(box()).toHaveValue('Chào bạn')
    expect(post).toHaveBeenCalledTimes(1)
    expect(inboxApi.zaloSend).not.toHaveBeenCalled()
  })

  it('tải hội thoại sau khi gửi bị lỗi: giữ khung, "Thử lại" mở được, không gửi lại tin', async () => {
    await open()
    await find()
    await pick('Nguyễn B')
    write('Chào bạn')
    getMessage.mockRejectedValueOnce(new Error('mất mạng'))
    await send()
    expect(paneName()).toBe('Nguyễn B')
    const alert = within(pane()).getByRole('alert')
    expect(alert).toHaveTextContent('Chưa mở được hội thoại')
    await act(async () => { fireEvent.click(within(alert).getByRole('button', { name: 'Thử lại' })) })
    await settle()
    expect(detailName()).toBe('Nguyễn B')
    expect(screen.queryByText('Chưa mở được hội thoại.')).toBeNull()
    expect(post).toHaveBeenCalledTimes(1)
  })

  it('mở từ mục bạn bè bị lỗi: giữ hội thoại đang xem và cho thử lại', async () => {
    friends = [A]
    await open()
    await find()
    getMessage.mockRejectedValueOnce(new Error('mất mạng'))
    await pick('Nguyễn A')
    expect(detailName()).toBe('Khách đã nhắn')
    const alert = screen.getByRole('alert')
    expect(alert).toHaveTextContent('Chưa mở được hội thoại')
    await act(async () => { fireEvent.click(within(alert).getByRole('button', { name: 'Thử lại' })) })
    await settle()
    expect(detailName()).toBe('Nguyễn A')
    expect(screen.queryByText('Chưa mở được hội thoại.')).toBeNull()
  })

  it('tên trống thì đầu khung có chữ thay', async () => {
    friends = [person('z', { name: '' })]
    await open()
    await find()
    await pick('Bạn Zalo chưa có tên')
    expect(paneName()).toBe('Bạn Zalo chưa có tên')
  })
})
