import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { act, render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter, useSearchParams } from 'react-router-dom'
import { InboxFeature } from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'

function QueryButton() {
  const [, setSearchParams] = useSearchParams()
  return (
    <button type="button" onClick={() => setSearchParams({ kind: 'comment' })}>
      đổi query
    </button>
  )
}

describe('LINT-CRM-01 t4 — effect InboxFeature', () => {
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
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null)
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'getMessage').mockResolvedValue(null)
    vi.spyOn(inboxApi, 'getComment').mockResolvedValue(null)
  })

  afterEach(() => {
    errorSpy.mockRestore()
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('gọi filter, getSources và listChannels đúng một lần khi mount, khi đổi bộ lọc và khi đổi query', async () => {
    const filterSpy = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    const sourcesSpy = vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    const channelsSpy = vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])

    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <QueryButton />
        <InboxFeature />
      </MemoryRouter>,
    )

    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(1))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({
      index: 1,
      size: 30,
      keyword: null,
      source: null,
      kind: null,
      unreadOnly: null,
    }))
    expect(sourcesSpy).toHaveBeenCalledTimes(1)
    expect(channelsSpy).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByTestId('filter-unread-only'))
    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(2))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ unreadOnly: true, kind: null }))
    expect(sourcesSpy).toHaveBeenCalledTimes(1)
    expect(channelsSpy).toHaveBeenCalledTimes(1)

    fireEvent.click(screen.getByRole('button', { name: 'đổi query' }))
    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(3))
    expect(filterSpy).toHaveBeenLastCalledWith(expect.objectContaining({ kind: 2, unreadOnly: true }))
    expect(sourcesSpy).toHaveBeenCalledTimes(1)
    expect(channelsSpy).toHaveBeenCalledTimes(1)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('tự làm mới 20 giây gọi filter và getSources đúng một lần mỗi chu kỳ', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    const filterSpy = vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })
    const sourcesSpy = vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    const channelsSpy = vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])

    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <InboxFeature />
      </MemoryRouter>,
    )

    await waitFor(() => expect(filterSpy).toHaveBeenCalledTimes(1))
    expect(sourcesSpy).toHaveBeenCalledTimes(1)
    expect(channelsSpy).toHaveBeenCalledTimes(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(20000)
    })
    expect(filterSpy).toHaveBeenCalledTimes(2)
    expect(sourcesSpy).toHaveBeenCalledTimes(2)
    expect(channelsSpy).toHaveBeenCalledTimes(1)

    await act(async () => {
      await vi.advanceTimersByTimeAsync(20000)
    })
    expect(filterSpy).toHaveBeenCalledTimes(3)
    expect(sourcesSpy).toHaveBeenCalledTimes(3)
    expect(channelsSpy).toHaveBeenCalledTimes(1)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('getSources chạy song song, không chờ listChannels', async () => {
    let releaseChannels
    const channelsSpy = vi.spyOn(inboxApi, 'listChannels').mockImplementation(
      () => new Promise((resolve) => {
        releaseChannels = resolve
      }),
    )
    const sourcesSpy = vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [], total: 0 })

    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <InboxFeature />
      </MemoryRouter>,
    )

    await waitFor(() => expect(sourcesSpy).toHaveBeenCalledTimes(1))
    expect(channelsSpy).toHaveBeenCalledTimes(1)
    releaseChannels([])
    expect(errorSpy).not.toHaveBeenCalled()
  })
})
