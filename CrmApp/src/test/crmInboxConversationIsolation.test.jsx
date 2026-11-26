import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor, act, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { InboxDetail } from '../features/inbox/components/InboxDetail'
import { CustomerPanel } from '../features/inbox/components/CustomerPanel'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'
import * as toastModule from '../shared/utils/toast'

// Giữ component thật, chỉ ghi lại props để gọi thẳng handler của InboxFeature khi nút đã bị khoá.
const captured = vi.hoisted(() => ({ props: null }))
vi.mock('../features/inbox/components/InboxDetail', async (importOriginal) => {
  const actual = await importOriginal()
  const Real = actual.default
  return {
    ...actual,
    default: (props) => {
      captured.props = props
      return <Real {...props} />
    },
  }
})

/**
 * CRM-001 — mọi dữ liệu, quyền, nháp và lệnh ghi ở Inbox phải gắn với khoá kind:id.
 * AC: crm-inbox-safety-fixes-test (523b968c), inbox-list-paging-test (34bde757),
 * inbox-customer-panel-test (e2810e98). Violation 884f65ff.
 */
const A = { id: 'aaaa', kind: 1, displayName: 'Khách A', channelName: 'Page', snippet: 'sa', status: 1, unreadCount: 0, tags: [] }
const B = { id: 'bbbb', kind: 1, displayName: 'Khách B', channelName: 'Page', snippet: 'sb', status: 1, unreadCount: 0, tags: [] }
const C = { id: 'cccc', kind: 2, displayName: 'Khách C', channelName: 'Page', snippet: 'sc', status: 1, unreadCount: 0, tags: [] }

const openMessage = (id, text) => ({
  kind: 1,
  conversation: {
    id,
    canReply: true,
    isReplyWindowOpen: true,
    replyWindowClosesAt: new Date(Date.now() + 20 * 3600 * 1000).toISOString(),
    messages: [{ id: `m-${id}`, text, isFromPage: false, sentAt: '2026-10-07T06:00:00Z' }],
  },
  tags: [],
})

const openComment = (id, message) => ({
  kind: 2,
  thread: { id, authorName: 'Khách C', message, capabilities: { canReply: true }, replies: [] },
  tags: [],
})

function deferred() {
  let resolve
  let reject
  const promise = new Promise((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

const settle = async (fn) => {
  await act(async () => {
    fn?.()
    await Promise.resolve()
    await Promise.resolve()
  })
}

const loginAs = (role) =>
  useAuthStore.getState().setAuth('mock-token', { id: 'u-1', email: 'u@vni.local', userName: 'U', roles: [role] })

const renderInbox = (url = '/inbox') =>
  render(
    <MemoryRouter initialEntries={[url]}>
      <InboxFeature />
    </MemoryRouter>,
  )

const select = (id) => fireEvent.click(screen.getByTestId(`conv-item-${id}`))
const detailName = () => screen.getByTestId('detail-display-name').textContent

describe('CRM-001 — cô lập hội thoại trong Inbox', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    localStorage.clear()
    loginAs('Admin')
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([{ id: 'u-9', displayName: 'Nhân viên 9' }])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([{ id: 'tag-9', name: 'Tag 9' }])
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue({ linked: false, participant: { displayName: 'x' } })
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [A, B, C], total: 3 })
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    vi.spyOn(toastModule.toast, 'error').mockImplementation(() => {})
    vi.spyOn(toastModule.toast, 'success').mockImplementation(() => {})
    vi.spyOn(window, 'alert').mockImplementation(() => {})
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  describe('chi tiết trả về đảo thứ tự', () => {
    it('A đến sau B: nội dung, quyền gửi và loading của B không đổi', async () => {
      const a = deferred()
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) =>
        id === 'aaaa'
          ? a.promise
          : Promise.resolve({
              kind: 1,
              conversation: {
                ...openMessage('bbbb', 'nội dung B').conversation,
                canReply: false,
                isReplyWindowOpen: false,
              },
              tags: [],
            }),
      )
      renderInbox()
      await screen.findByTestId('conv-item-bbbb')
      select('bbbb')
      expect(await screen.findByText('nội dung B')).toBeInTheDocument()

      await settle(() => a.resolve(openMessage('aaaa', 'nội dung A')))

      expect(detailName()).toBe('Khách B')
      expect(screen.queryByText('nội dung A')).not.toBeInTheDocument()
      expect(screen.getByText('nội dung B')).toBeInTheDocument()
      expect(screen.getByTestId('reply-locked-24h')).toBeInTheDocument()
      expect(screen.getByTestId('btn-send-reply')).toBeDisabled()
    })

    it('A lỗi muộn không xoá nội dung và quyền gửi của B', async () => {
      const a = deferred()
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) =>
        id === 'aaaa' ? a.promise : Promise.resolve(openMessage('bbbb', 'nội dung B')),
      )
      renderInbox()
      await screen.findByTestId('conv-item-bbbb')
      select('bbbb')
      expect(await screen.findByText('nội dung B')).toBeInTheDocument()

      await settle(() => a.reject(new Error('A lỗi')))

      expect(screen.getByText('nội dung B')).toBeInTheDocument()
      expect(screen.getByTestId('reply-input')).toBeEnabled()
    })

    it('A cho phép gửi, B đang tải: ô soạn khoá ngay trong lần render đổi lựa chọn', async () => {
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) =>
        id === 'aaaa' ? Promise.resolve(openMessage('aaaa', 'nội dung A')) : new Promise(() => {}),
      )
      renderInbox()
      expect(await screen.findByText('nội dung A')).toBeInTheDocument()
      expect(screen.getByTestId('reply-input')).toBeEnabled()

      select('bbbb')

      expect(detailName()).toBe('Khách B')
      expect(screen.queryByText('nội dung A')).not.toBeInTheDocument()
      expect(screen.getByTestId('reply-input')).toBeDisabled()
      expect(screen.getByTestId('btn-send-reply')).toBeDisabled()
      expect(screen.getByTestId('btn-schedule-send')).toBeDisabled()
    })

    it('đổi lựa chọn khi bộ lọc tải lại danh sách: lần commit đầu đã trống và khoá, không chờ effect', async () => {
      // Đường này đổi selectedItem mà không đi qua handleSelectItem.
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) =>
        id === 'aaaa' ? Promise.resolve(openMessage('aaaa', 'nội dung A')) : new Promise(() => {}),
      )
      renderInbox()
      expect(await screen.findByText('nội dung A')).toBeInTheDocument()
      const commits = []
      const pane = screen.getByTestId('inbox-feature')
      const observer = new MutationObserver(() => {
        const name = screen.queryByTestId('detail-display-name')?.textContent
        if (name) commits.push({ name, hasA: Boolean(screen.queryByText('nội dung A')), locked: screen.getByTestId('reply-input').disabled })
      })
      observer.observe(pane, { subtree: true, childList: true, characterData: true, attributes: true })
      inboxApi.filter.mockResolvedValue({ items: [B], total: 1 })
      fireEvent.change(screen.getByTestId('inbox-search-input'), { target: { value: 'b' } })
      await waitFor(() => expect(detailName()).toBe('Khách B'))
      observer.disconnect()
      const underB = commits.filter((c) => c.name === 'Khách B')
      expect(underB.length).toBeGreaterThan(0)
      expect(underB.every((c) => !c.hasA && c.locked)).toBe(true)
    })

    it('B lỗi: khoá, không dùng quyền của A', async () => {
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) =>
        id === 'aaaa' ? Promise.resolve(openMessage('aaaa', 'nội dung A')) : Promise.reject(new Error('B lỗi')),
      )
      renderInbox()
      expect(await screen.findByText('nội dung A')).toBeInTheDocument()
      select('bbbb')
      await waitFor(() => expect(screen.getByText('Chưa có tin nhắn trong hội thoại này')).toBeInTheDocument())
      expect(screen.getByTestId('reply-input')).toBeDisabled()
    })

    it('A → B → A: phản hồi của lượt A đầu tiên không đè lượt A mới', async () => {
      const calls = []
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => {
        if (id === 'bbbb') return Promise.resolve(openMessage('bbbb', 'nội dung B'))
        const d = deferred()
        calls.push(d)
        return d.promise
      })
      renderInbox()
      await screen.findByTestId('conv-item-bbbb')
      await waitFor(() => expect(calls.length).toBe(1))
      select('bbbb')
      expect(await screen.findByText('nội dung B')).toBeInTheDocument()
      select('aaaa')
      await waitFor(() => expect(calls.length).toBe(2))
      await settle(() => calls[1].resolve(openMessage('aaaa', 'A mới')))
      expect(screen.getByText('A mới')).toBeInTheDocument()
      await settle(() => calls[0].resolve(openMessage('aaaa', 'A cũ')))
      expect(screen.getByText('A mới')).toBeInTheDocument()
      expect(screen.queryByText('A cũ')).not.toBeInTheDocument()
    })

    it('một lần chọn chỉ tải chi tiết một lần', async () => {
      const spy = vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(openMessage(id, `nội dung ${id}`)))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      spy.mockClear()
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      expect(spy.mock.calls).toEqual([['bbbb']])
    })

    it('cùng id nhưng khác loại: chi tiết tin nhắn đến muộn không hiện ở bình luận', async () => {
      const twinMsg = { ...A, id: 'same', displayName: 'Tin nhắn trùng' }
      const twinCmt = { ...C, id: 'same', displayName: 'Bình luận trùng' }
      inboxApi.filter.mockResolvedValue({ items: [twinMsg, twinCmt], total: 2 })
      const msg = deferred()
      vi.spyOn(inboxApi, 'getMessage').mockReturnValue(msg.promise)
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(openComment('same', 'nội dung bình luận'))
      const reply = vi.spyOn(inboxApi, 'replyComment').mockResolvedValue({})
      const send = vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
      renderInbox()
      const twins = await screen.findAllByTestId('conv-item-same')
      fireEvent.click(twins[1])
      expect(await screen.findByText('nội dung bình luận')).toBeInTheDocument()
      await settle(() => msg.resolve(openMessage('same', 'nội dung tin nhắn')))
      expect(detailName()).toBe('Bình luận trùng')
      expect(screen.getByText('nội dung bình luận')).toBeInTheDocument()

      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'trả lời' } })
      fireEvent.click(screen.getByTestId('btn-send-reply'))
      await waitFor(() => expect(reply).toHaveBeenCalledWith('same', 'trả lời'))
      expect(send).not.toHaveBeenCalled()
    })

    it('tải lại danh sách giữ đúng loại khi hai mục trùng id', async () => {
      const twinMsg = { ...A, id: 'same', displayName: 'Tin nhắn trùng' }
      const twinCmt = { ...C, id: 'same', displayName: 'Bình luận trùng' }
      inboxApi.filter.mockResolvedValue({ items: [twinMsg, twinCmt], total: 2 })
      vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(openMessage('same', 'tin'))
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(openComment('same', 'bình luận'))
      renderInbox()
      const twins = await screen.findAllByTestId('conv-item-same')
      fireEvent.click(twins[1])
      expect(detailName()).toBe('Bình luận trùng')
      const before = inboxApi.filter.mock.calls.length
      fireEvent.change(screen.getByTestId('inbox-search-input'), { target: { value: 'x' } })
      await waitFor(() => expect(inboxApi.filter.mock.calls.length).toBeGreaterThan(before))
      await settle()
      expect(detailName()).toBe('Bình luận trùng')
    })

    it('mở từ URL ?kind=comment&id= chọn đúng bình luận khi tin nhắn trùng id đứng trước', async () => {
      const twinMsg = { ...A, id: 'same', displayName: 'Tin nhắn trùng' }
      const twinCmt = { ...C, id: 'same', displayName: 'Bình luận trùng' }
      inboxApi.filter.mockResolvedValue({ items: [twinMsg, twinCmt], total: 2 })
      vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(openMessage('same', 'tin'))
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(openComment('same', 'nội dung bình luận'))
      renderInbox('/inbox?kind=comment&id=same')
      await waitFor(() => expect(detailName()).toBe('Bình luận trùng'))
      expect(await screen.findByText('nội dung bình luận')).toBeInTheDocument()
    })
  })

  describe('lệnh ghi gắn với đúng người nhận', () => {
    const openAll = () =>
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(openMessage(id, `nội dung ${id}`)))

    it('gửi A rồi đổi sang B: request mang id A, không tải lại chi tiết A, nháp B còn nguyên', async () => {
      const getSpy = openAll()
      const sent = deferred()
      const send = vi.spyOn(inboxApi, 'sendMessage').mockReturnValue(sent.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'gửi cho A' } })
      fireEvent.click(screen.getByTestId('btn-send-reply'))
      expect(send.mock.calls).toEqual([['aaaa', 'gửi cho A']])

      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      expect(screen.getByTestId('btn-send-reply')).toBeEnabled()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp B' } })
      getSpy.mockClear()
      await settle(() => sent.resolve({}))

      expect(getSpy).not.toHaveBeenCalledWith('aaaa')
      expect(screen.getByTestId('reply-input')).toHaveValue('nháp B')
      expect(screen.getByText('nội dung bbbb')).toBeInTheDocument()
      expect(send).toHaveBeenCalledTimes(1)
    })

    it('gửi A thất bại sau khi đã sang B: báo rõ tên A, không alert ở B', async () => {
      openAll()
      const sent = deferred()
      vi.spyOn(inboxApi, 'sendMessage').mockReturnValue(sent.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'gửi cho A' } })
      fireEvent.click(screen.getByTestId('btn-send-reply'))
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => sent.reject(new Error('mạng hỏng')))
      expect(window.alert).not.toHaveBeenCalled()
      expect(toastModule.toast.error).toHaveBeenCalledWith(expect.stringContaining('Khách A'))
    })

    it('đổi trạng thái của A hoàn tất sau khi sang B không đổi trạng thái B', async () => {
      openAll()
      const st = deferred()
      const status = vi.spyOn(inboxApi, 'setMessageStatus').mockReturnValue(st.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('select-change-status'), { target: { value: '3' } })
      expect(status).toHaveBeenCalledWith('aaaa', 3)
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => st.resolve({}))
      expect(screen.getByTestId('select-change-status')).toHaveValue('1')
      expect(detailName()).toBe('Khách B')
    })

    it('gán nhân viên cho A hoàn tất sau khi sang B không đổi người phụ trách của B', async () => {
      openAll()
      const asg = deferred()
      const assign = vi.spyOn(inboxApi, 'assignMessage').mockReturnValue(asg.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('select-assign-user'), { target: { value: 'u-9' } })
      expect(assign.mock.calls[0][0]).toBe('aaaa')
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => asg.resolve({}))
      expect(screen.getByTestId('select-assign-user')).toHaveValue('')
    })

    it('bình luận: gửi qua replyComment với id bình luận', async () => {
      openAll()
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(openComment('cccc', 'nội dung C'))
      const reply = vi.spyOn(inboxApi, 'replyComment').mockResolvedValue({})
      renderInbox()
      await screen.findByTestId('conv-item-cccc')
      select('cccc')
      expect(await screen.findByText('nội dung C')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'chào C' } })
      fireEvent.click(screen.getByTestId('btn-send-reply'))
      await waitFor(() => expect(reply).toHaveBeenCalledWith('cccc', 'chào C'))
    })

    it('handler cũ của A gọi sau khi sang B bị chặn trước khi gửi, cho mọi lệnh ghi', async () => {
      openAll()
      const spies = ['sendMessage', 'addMessageNote', 'setMessageStatus', 'assignMessage', 'attachTag', 'detachTag'].map((m) =>
        vi.spyOn(inboxApi, m).mockResolvedValue({}),
      )
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      const old = captured.props
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await act(async () => {
        await expect(old.onSendReply('x', A)).rejects.toThrow('Hội thoại đã thay đổi')
        await expect(old.onAddNote('x', A)).rejects.toThrow('Hội thoại đã thay đổi')
        await expect(old.onChangeStatus(3, A)).rejects.toThrow('Hội thoại đã thay đổi')
        await expect(old.onAssign('u-9', 'N', A)).rejects.toThrow('Hội thoại đã thay đổi')
        await expect(old.onAttachTag('tag-9', A)).rejects.toThrow('Hội thoại đã thay đổi')
        await expect(old.onDetachTag('tag-9', A)).rejects.toThrow('Hội thoại đã thay đổi')
      })
      spies.forEach((spy) => expect(spy).not.toHaveBeenCalled())
    })

    it('onSendReply từ chối khi chi tiết hiện tại không xác nhận quyền trả lời', async () => {
      vi.spyOn(inboxApi, 'getMessage').mockRejectedValue(new Error('lỗi'))
      const send = vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
      renderInbox()
      await screen.findByTestId('conv-item-aaaa')
      await waitFor(() => expect(captured.props.item?.id).toBe('aaaa'))
      await waitFor(() => expect(captured.props.loading).toBe(false))
      await act(async () => {
        await expect(captured.props.onSendReply('x', A)).rejects.toThrow('chưa xác nhận được quyền')
      })
      expect(send).not.toHaveBeenCalled()
    })

    it('submit trong lúc chi tiết cùng khoá đang tải lại thì không gửi', async () => {
      const reload = deferred()
      let n = 0
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => {
        if (id !== 'aaaa') return Promise.resolve(openMessage(id, `nội dung ${id}`))
        n += 1
        return n === 1 ? Promise.resolve(openMessage('aaaa', 'nội dung A')) : reload.promise
      })
      const send = vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
      renderInbox()
      expect(await screen.findByText('nội dung A')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'x' } })
      select('aaaa')
      fireEvent.submit(screen.getByTestId('reply-form'))
      await settle()
      expect(send).not.toHaveBeenCalled()
      await settle(() => reload.resolve(openMessage('aaaa', 'nội dung A2')))
      expect(screen.getByTestId('reply-input')).toHaveValue('x')
    })
  })

  describe('bản nháp và tác vụ phụ theo vòng đời hội thoại', () => {
    beforeEach(() => {
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(openMessage(id, `nội dung ${id}`)))
    })

    it('nháp A không sang B; quay lại A bắt đầu với ô trống', async () => {
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp A' } })
      fireEvent.click(screen.getByTestId('btn-add-note'))
      fireEvent.change(screen.getByTestId('input-note-text'), { target: { value: 'ghi chú A' } })
      select('bbbb')
      expect(screen.getByTestId('reply-input')).toHaveValue('')
      expect(screen.queryByTestId('inbox-note-panel')).not.toBeInTheDocument()
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      select('aaaa')
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      expect(screen.getByTestId('reply-input')).toHaveValue('')
    })

    it('polling trang 1 giữ lựa chọn và nháp của cùng hội thoại', async () => {
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp B' } })
      const before = inboxApi.filter.mock.calls.length
      inboxApi.filter.mockResolvedValue({ items: [A, { ...B, snippet: 'mới' }, C], total: 3 })
      await settle(() => window.dispatchEvent(new Event('focus')))
      await waitFor(() => expect(inboxApi.filter.mock.calls.length).toBeGreaterThan(before))
      expect(detailName()).toBe('Khách B')
      expect(screen.getByTestId('reply-input')).toHaveValue('nháp B')
    })

    it('AI của A trả muộn không điền nháp vào B, kể cả khi lỗi', async () => {
      const ai = deferred()
      const suggest = vi.spyOn(inboxApi, 'suggestReply').mockReturnValue(ai.promise)
      const send = vi.spyOn(inboxApi, 'sendMessage').mockResolvedValue({})
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.click(screen.getByTestId('btn-ai-suggest'))
      expect(suggest).toHaveBeenCalledWith(1, 'aaaa')
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      expect(screen.getByTestId('btn-ai-suggest')).toBeEnabled()
      await settle(() => ai.resolve({ draft: 'nháp AI cho A' }))
      expect(screen.getByTestId('reply-input')).toHaveValue('')
      expect(send).not.toHaveBeenCalled()

      const ai2 = deferred()
      suggest.mockReturnValue(ai2.promise)
      fireEvent.click(screen.getByTestId('btn-ai-suggest'))
      select('aaaa')
      await settle(() => ai2.reject(new Error('AI hỏng')))
      expect(screen.queryByTestId('ai-suggest-toast')).not.toBeInTheDocument()
    })

    it('A → B → A: AI của lượt A đầu không điền vào lượt A mới', async () => {
      const ai = deferred()
      vi.spyOn(inboxApi, 'suggestReply').mockReturnValue(ai.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.click(screen.getByTestId('btn-ai-suggest'))
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      select('aaaa')
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      await settle(() => ai.resolve({ draft: 'nháp AI cũ' }))
      expect(screen.getByTestId('reply-input')).toHaveValue('')
    })

    it('danh sách tin hẹn của A đến muộn không hiện ở B', async () => {
      const listA = deferred()
      scheduledMessageApi.listByConversation.mockImplementation((id) => (id === 'aaaa' ? listA.promise : Promise.resolve([])))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => listA.resolve([{ id: 's-a', status: 1, text: 'hẹn của A', scheduledAtUtc: new Date().toISOString() }]))
      expect(screen.queryByText('hẹn của A')).not.toBeInTheDocument()
    })

    it('tạo hẹn cho A đang xử lý, đổi sang B: modal đóng, request mang id A, nháp B giữ nguyên', async () => {
      const created = deferred()
      const create = vi.spyOn(scheduledMessageApi, 'create').mockReturnValue(created.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'hẹn cho A' } })
      fireEvent.click(screen.getByTestId('btn-schedule-send'))
      fireEvent.click(screen.getByTestId('btn-confirm-schedule'))
      expect(create.mock.calls[0][0]).toMatchObject({ pageConversationId: 'aaaa', text: 'hẹn cho A' })
      select('bbbb')
      expect(screen.queryByTestId('schedule-message-modal')).not.toBeInTheDocument()
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp B' } })
      scheduledMessageApi.listByConversation.mockClear()
      await settle(() => created.resolve({}))
      expect(screen.getByTestId('reply-input')).toHaveValue('nháp B')
      expect(scheduledMessageApi.listByConversation).not.toHaveBeenCalledWith('aaaa')
      expect(create).toHaveBeenCalledTimes(1)
    })

    it('mở modal hẹn rồi chi tiết tải lại bị khoá: xác nhận không tạo hẹn', async () => {
      let n = 0
      inboxApi.getMessage.mockImplementation((id) => {
        n += 1
        return n === 1
          ? Promise.resolve(openMessage(id, 'nội dung A'))
          : Promise.resolve({ ...openMessage(id, 'nội dung A'), conversation: { ...openMessage(id, 'nội dung A').conversation, canReply: false, isReplyWindowOpen: false } })
      })
      const create = vi.spyOn(scheduledMessageApi, 'create').mockResolvedValue({})
      renderInbox()
      expect(await screen.findByText('nội dung A')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'hẹn' } })
      fireEvent.click(screen.getByTestId('btn-schedule-send'))
      select('aaaa')
      await screen.findByTestId('reply-locked-24h')
      fireEvent.click(screen.getByTestId('btn-confirm-schedule'))
      await settle()
      expect(create).not.toHaveBeenCalled()
    })

    it('A → B → A trong lúc tạo hẹn cho A: danh sách hẹn của A được tải lại khi lệnh xong', async () => {
      const created = deferred()
      vi.spyOn(scheduledMessageApi, 'create').mockReturnValue(created.promise)
      let saved = []
      scheduledMessageApi.listByConversation.mockImplementation((id) => Promise.resolve(id === 'aaaa' ? saved : []))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'hẹn cho A' } })
      fireEvent.click(screen.getByTestId('btn-schedule-send'))
      fireEvent.click(screen.getByTestId('btn-confirm-schedule'))
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      select('aaaa')
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      saved = [{ id: 's-1', status: 1, text: 'hẹn cho A', scheduledAtUtc: new Date().toISOString() }]
      await settle(() => created.resolve({}))
      expect(await screen.findByTestId('scheduled-item-s-1')).toBeInTheDocument()
    })

    it('A → B → A: lần tải hẹn lúc mở lại về muộn hơn lần tải sau lệnh ghi thì không đè danh sách mới', async () => {
      const created = deferred()
      vi.spyOn(scheduledMessageApi, 'create').mockReturnValue(created.promise)
      const reopenLoad = deferred()
      const saved = [{ id: 's-1', status: 1, text: 'hẹn cho A', scheduledAtUtc: new Date().toISOString() }]
      let callsForA = 0
      scheduledMessageApi.listByConversation.mockImplementation((id) => {
        if (id !== 'aaaa') return Promise.resolve([])
        callsForA += 1
        if (callsForA === 1) return Promise.resolve([])
        if (callsForA === 2) return reopenLoad.promise
        return Promise.resolve(saved)
      })
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'hẹn cho A' } })
      fireEvent.click(screen.getByTestId('btn-schedule-send'))
      fireEvent.click(screen.getByTestId('btn-confirm-schedule'))
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      select('aaaa')
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      await settle(() => created.resolve({}))
      expect(await screen.findByTestId('scheduled-item-s-1')).toBeInTheDocument()
      await settle(() => reopenLoad.resolve([]))
      expect(screen.getByTestId('scheduled-item-s-1')).toBeInTheDocument()
      expect(callsForA).toBe(3)
    })

    it('A → B → A trong lúc tạo cơ hội cho A: A hiện "Xem cơ hội" theo dữ liệu máy chủ', async () => {
      const opp = deferred()
      vi.spyOn(opportunityApi, 'fromConversation').mockReturnValue(opp.promise)
      let server = null
      opportunityApi.byConversation.mockImplementation((_k, id) => Promise.resolve(id === 'aaaa' ? server : null))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.click(screen.getByTestId('btn-create-opportunity'))
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      select('aaaa')
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      server = { id: 'opp-A', status: 1 }
      await settle(() => opp.resolve(server))
      expect(await screen.findByTestId('btn-view-opportunity')).toBeInTheDocument()
    })

    it('nháp không đi theo khi đổi giữa tin nhắn và bình luận trùng id', async () => {
      inboxApi.filter.mockResolvedValue({
        items: [{ ...A, id: 'same', displayName: 'Tin nhắn trùng' }, { ...C, id: 'same', displayName: 'Bình luận trùng' }],
        total: 2,
      })
      vi.spyOn(inboxApi, 'getComment').mockResolvedValue(openComment('same', 'nội dung bình luận'))
      renderInbox()
      expect(await screen.findByText('nội dung same')).toBeInTheDocument()
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp tin nhắn' } })
      fireEvent.click(screen.getAllByTestId('conv-item-same')[1])
      expect(await screen.findByText('nội dung bình luận')).toBeInTheDocument()
      expect(screen.getByTestId('reply-input')).toHaveValue('')
    })

    it('tạo cơ hội cho A trả muộn: B không hiện "Xem cơ hội" ở cả chi tiết lẫn panel', async () => {
      const opp = deferred()
      const from = vi.spyOn(opportunityApi, 'fromConversation').mockReturnValue(opp.promise)
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      fireEvent.click(screen.getByTestId('btn-create-opportunity'))
      fireEvent.click(await screen.findByTestId('btn-create-opportunity-panel'))
      expect(from).toHaveBeenCalledTimes(2)
      expect(from).toHaveBeenCalledWith({ kind: 'message', id: 'aaaa' })
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => opp.resolve({ id: 'opp-A', status: 1 }))
      expect(screen.queryByTestId('btn-view-opportunity')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-view-opportunity-panel')).not.toBeInTheDocument()
      expect(await screen.findByTestId('btn-create-opportunity-panel')).toBeEnabled()
    })
  })

  describe('hồ sơ khách', () => {
    const profile = (id, name) => ({
      linked: true,
      participant: { displayName: name, externalId: id },
      customer: { id, displayName: name },
    })

    beforeEach(() => {
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(openMessage(id, `nội dung ${id}`)))
    })

    it('hồ sơ A đến muộn không gắn liên kết hồ sơ A vào B', async () => {
      const a = deferred()
      inboxApi.getCustomer.mockImplementation((_k, id) => (id === 'aaaa' ? a.promise : new Promise(() => {})))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      await settle(() => a.resolve(profile('cust-A', 'Hồ sơ A')))
      expect(screen.queryByTestId('btn-view-customer-profile')).not.toBeInTheDocument()
      expect(screen.queryByText('Hồ sơ A')).not.toBeInTheDocument()
    })

    it('hồ sơ A đã tải xong thì liên kết biến mất ngay khi chọn B', async () => {
      inboxApi.getCustomer.mockImplementation((_k, id) =>
        id === 'aaaa' ? Promise.resolve(profile('cust-A', 'Hồ sơ A')) : new Promise(() => {}),
      )
      renderInbox()
      // Chờ chi tiết A trước rồi mới chờ liên kết hồ sơ với hạn rộng hơn: lượt chạy toàn bộ dưới tải từng
      // vượt hạn mặc định 1s của findBy (violation 66f9ad0f).
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      expect(await screen.findByTestId('btn-view-customer-profile', {}, { timeout: 5000 })).toBeInTheDocument()
      select('bbbb')
      expect(detailName()).toBe('Khách B')
      expect(screen.queryByTestId('btn-view-customer-profile')).not.toBeInTheDocument()
    })

    it('chọn lại cùng hội thoại không làm mất liên kết hồ sơ', async () => {
      inboxApi.getCustomer.mockResolvedValue(profile('cust-A', 'Hồ sơ A'))
      renderInbox()
      // Chờ chi tiết A trước rồi mới chờ liên kết hồ sơ với hạn rộng hơn: lượt chạy toàn bộ dưới tải từng
      // vượt hạn mặc định 1s của findBy (violation 66f9ad0f).
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      expect(await screen.findByTestId('btn-view-customer-profile', {}, { timeout: 5000 })).toBeInTheDocument()
      select('aaaa')
      await settle()
      expect(screen.getByTestId('btn-view-customer-profile')).toBeInTheDocument()
    })

    it('CustomerPanel: lần commit đổi hội thoại không còn hồ sơ và cơ hội của A', async () => {
      inboxApi.getCustomer.mockImplementation((_k, id) =>
        id === 'aaaa' ? Promise.resolve(profile('cust-A', 'Hồ sơ A')) : new Promise(() => {}),
      )
      opportunityApi.byConversation.mockImplementation((_k, id) =>
        id === 'aaaa' ? Promise.resolve({ id: 'opp-A', status: 1 }) : new Promise(() => {}),
      )
      const seen = []
      const Probe = ({ item }) => {
        React.useLayoutEffect(() => {
          seen.push({ id: item.id, hasA: Boolean(screen.queryByText('Hồ sơ A')), oppA: Boolean(screen.queryByTestId('btn-view-opportunity-panel')) })
        })
        return <CustomerPanel item={item} />
      }
      const { rerender } = render(<Probe item={A} />, { wrapper: MemoryRouter })
      expect((await screen.findAllByText('Hồ sơ A')).length).toBeGreaterThan(0)
      await screen.findByTestId('btn-view-opportunity-panel')
      rerender(<Probe item={B} />)
      const underB = seen.filter((s) => s.id === 'bbbb')
      expect(underB.length).toBeGreaterThan(0)
      expect(underB.every((s) => !s.hasA && !s.oppA)).toBe(true)
    })
  })

  describe('InboxDetail tự cô lập và quyền Viewer', () => {
    it('đổi item bằng rerender bỏ nháp, giữ nháp khi cùng khoá', () => {
      const ui = (item) => <InboxDetail item={item} detail={openMessage(item.id, 't')} canCare isReadOnly={false} />
      const { rerender } = render(ui(A), { wrapper: MemoryRouter })
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'nháp' } })
      rerender(ui({ ...A, status: 2 }))
      expect(screen.getByTestId('reply-input')).toHaveValue('nháp')
      rerender(ui(B))
      expect(screen.getByTestId('reply-input')).toHaveValue('')
    })

    it('truyền đúng item làm đích cho onSendReply', async () => {
      const onSendReply = vi.fn().mockResolvedValue()
      render(
        <InboxDetail item={A} detail={openMessage('aaaa', 't')} canCare isReadOnly={false} onSendReply={onSendReply} />,
        { wrapper: MemoryRouter },
      )
      fireEvent.change(screen.getByTestId('reply-input'), { target: { value: 'chào' } })
      fireEvent.click(screen.getByTestId('btn-send-reply'))
      await waitFor(() => expect(onSendReply).toHaveBeenCalledWith('chào', A))
    })

    it('Viewer đổi hội thoại vẫn chỉ đọc, không đánh dấu đã đọc', async () => {
      loginAs('Viewer')
      vi.spyOn(inboxApi, 'getMessage').mockImplementation((id) => Promise.resolve(openMessage(id, `nội dung ${id}`)))
      renderInbox()
      expect(await screen.findByText('nội dung aaaa')).toBeInTheDocument()
      select('bbbb')
      expect(await screen.findByText('nội dung bbbb')).toBeInTheDocument()
      expect(within(screen.getByTestId('inbox-detail-pane')).getByTestId('viewer-readonly-notice')).toBeInTheDocument()
      expect(screen.queryByTestId('reply-input')).not.toBeInTheDocument()
      expect(inboxApi.markRead).not.toHaveBeenCalled()
    })
  })
})
