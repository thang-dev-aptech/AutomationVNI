import React, { useState } from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { InboxDetail } from '../features/inbox/components/InboxDetail'
import { CustomerPanel } from '../features/inbox/components/CustomerPanel'
import { ScheduleMessagePopover } from '../features/inbox/components/ScheduleMessagePopover'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { toVietnamDateTimeLocalString } from '../features/inbox/components/scheduleMessageOptions'
import { useAuthStore } from '../auth/authStore'

const messageItem = (id) => ({
  id,
  kind: 1,
  displayName: `Khách ${id}`,
  status: 1,
  unreadCount: 0,
  tags: [],
})

const messageDetail = (id) => ({
  kind: 1,
  conversation: {
    id,
    participantName: `Khách ${id}`,
    canReply: true,
    isReplyWindowOpen: true,
    messages: [],
  },
  tags: [],
})

describe('LINT-CRM-01 t5 — effect component Inbox', () => {
  let errorSpy

  beforeEach(() => {
    vi.restoreAllMocks()
    errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin',
      email: 'admin@vni.local',
      userName: 'AdminUser',
      roles: ['Admin', 'Reviewer'],
    })
  })

  afterEach(() => {
    errorSpy.mockRestore()
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('đổi hội thoại thì InboxDetail tải lại một lần và ô trả lời về rỗng', async () => {
    const schedules = vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    const opportunities = vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)

    function Harness() {
      const [id, setId] = useState('a')
      return (
        <MemoryRouter>
          <button type="button" onClick={() => setId('b')}>đổi hội thoại</button>
          <InboxDetail
            item={messageItem(id)}
            detail={messageDetail(id)}
            loading={false}
            canCare
            isReadOnly={false}
            onSendReply={vi.fn()}
          />
        </MemoryRouter>
      )
    }

    render(<Harness />)
    const input = await screen.findByTestId('reply-input')
    await waitFor(() => expect(schedules).toHaveBeenCalledTimes(1))
    expect(schedules).toHaveBeenCalledWith('a')
    expect(opportunities).toHaveBeenCalledTimes(1)
    expect(opportunities).toHaveBeenCalledWith('message', 'a')

    fireEvent.change(input, { target: { value: 'nháp đang gõ' } })
    expect(input).toHaveValue('nháp đang gõ')

    fireEvent.click(screen.getByRole('button', { name: 'đổi hội thoại' }))
    const nextInput = await screen.findByTestId('reply-input')
    expect(nextInput).toHaveValue('')
    await waitFor(() => expect(schedules).toHaveBeenCalledTimes(2))
    expect(schedules).toHaveBeenLastCalledWith('b')
    expect(opportunities).toHaveBeenCalledTimes(2)
    expect(opportunities).toHaveBeenLastCalledWith('message', 'b')
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('đổi hội thoại thì CustomerPanel tải một lần và gọi onCustomerLoaded một lần', async () => {
    const customers = vi.spyOn(inboxApi, 'getCustomer').mockImplementation(async (_kind, id) => ({
      linked: true,
      customer: { displayName: `Hồ sơ ${id}`, identities: [] },
      participant: { displayName: `Hồ sơ ${id}` },
    }))
    vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
    const loaded = vi.fn()

    function Harness() {
      const [id, setId] = useState('a')
      return (
        <MemoryRouter>
          <button type="button" onClick={() => setId('b')}>đổi hội thoại</button>
          <CustomerPanel item={messageItem(id)} onCustomerLoaded={loaded} />
        </MemoryRouter>
      )
    }

    render(<Harness />)
    expect(await screen.findByText('Hồ sơ a')).toBeInTheDocument()
    expect(customers).toHaveBeenCalledTimes(1)
    expect(customers).toHaveBeenCalledWith(1, 'a')
    expect(loaded).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByRole('button', { name: 'đổi hội thoại' }))
    expect(await screen.findByText('Hồ sơ b')).toBeInTheDocument()
    expect(customers).toHaveBeenCalledTimes(2)
    expect(customers).toHaveBeenLastCalledWith(1, 'b')
    expect(loaded).toHaveBeenCalledTimes(2)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('ScheduleMessagePopover mở lại về mặc định và giờ gợi ý theo đồng hồ giả', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-06-15T03:00:00Z'))
    const plusHour = toVietnamDateTimeLocalString(new Date(Date.now() + 60 * 60 * 1000))
    const plusThirty = toVietnamDateTimeLocalString(new Date(Date.now() + 30 * 60 * 1000))

    function Harness() {
      const [open, setOpen] = useState(true)
      return (
        <>
          <button type="button" onClick={() => setOpen(false)}>đóng</button>
          <button type="button" onClick={() => setOpen(true)}>mở</button>
          <ScheduleMessagePopover isOpen={open} onClose={() => setOpen(false)} onConfirm={vi.fn()} />
        </>
      )
    }

    render(<Harness />)
    const datetime = await screen.findByTestId('schedule-datetime-input')
    expect(datetime).toHaveValue(plusHour)
    fireEvent.change(screen.getByTestId('schedule-text-input'), { target: { value: 'đã sửa' } })
    fireEvent.click(screen.getByTestId('quick-schedule-30m'))
    expect(datetime).toHaveValue(plusThirty)

    fireEvent.click(screen.getByRole('button', { name: 'đóng' }))
    expect(screen.queryByTestId('schedule-message-modal')).not.toBeInTheDocument()

    vi.setSystemTime(new Date('2026-06-15T05:00:00Z'))
    const reopened = toVietnamDateTimeLocalString(new Date(Date.now() + 60 * 60 * 1000))
    fireEvent.click(screen.getByRole('button', { name: 'mở' }))
    expect(await screen.findByTestId('schedule-datetime-input')).toHaveValue(reopened)
    expect(screen.getByTestId('schedule-text-input')).toHaveValue('')
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('đổi giờ gửi so với thời điểm hiện tại, không với mốc lúc mở', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-06-15T00:00:00.000Z'))

    render(<ScheduleMessagePopover isOpen onClose={vi.fn()} onConfirm={vi.fn()} />)
    await screen.findByTestId('schedule-datetime-input')
    fireEvent.change(screen.getByTestId('schedule-text-input'), { target: { value: 'xin chào' } })

    vi.setSystemTime(new Date('2026-06-15T00:10:00.000Z'))
    const fivePastSeven = toVietnamDateTimeLocalString(new Date('2026-06-15T00:05:00.000Z'))
    fireEvent.change(screen.getByTestId('schedule-datetime-input'), { target: { value: fivePastSeven } })

    expect(screen.getByTestId('btn-confirm-schedule')).toBeDisabled()
    expect(errorSpy).not.toHaveBeenCalled()
  })
})
