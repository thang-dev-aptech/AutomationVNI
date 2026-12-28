import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, renderHook, screen, fireEvent, waitFor, within, act } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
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
