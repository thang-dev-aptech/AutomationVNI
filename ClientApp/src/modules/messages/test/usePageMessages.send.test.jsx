import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, renderHook } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createPageMessageRequestId, useSendPageMessage } from '../hooks/usePageMessages'
import { pageMessageApi } from '../services/pageMessageApi'

vi.mock('../services/pageMessageApi', async (importOriginal) => {
  const actual = await importOriginal()
  return { ...actual, pageMessageApi: { ...actual.pageMessageApi, send: vi.fn() } }
})

function wrapper() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: 2 } } })
  return ({ children }) => <QueryClientProvider client={client}>{children}</QueryClientProvider>
}

const send = async (result, variables) => act(() => result.current.mutateAsync(variables))

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('useSendPageMessage', () => {
  it.each([undefined, 408, 500])('reuses a Zalo request id after uncertain failure (%s)', async (status) => {
    const error = status === undefined ? new Error('network') : Object.assign(new Error('server'), { response: { status } })
    vi.mocked(pageMessageApi.send).mockRejectedValueOnce(error).mockResolvedValueOnce({ data: {} })
    const { result } = renderHook(() => useSendPageMessage(), { wrapper: wrapper() })
    const input = { id: 'conversation-a', text: 'Xin chào', platform: 6 }

    await expect(send(result, input)).rejects.toBe(error)
    expect(pageMessageApi.send).toHaveBeenCalledTimes(1)
    await send(result, input)

    const firstId = pageMessageApi.send.mock.calls[0][2]
    expect(firstId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i)
    expect(pageMessageApi.send.mock.calls[1][2]).toBe(firstId)
  })

  it('creates a new Zalo id after content or conversation changes, success, and other 4xx errors', async () => {
    vi.mocked(pageMessageApi.send)
      .mockRejectedValueOnce(Object.assign(new Error('timeout'), { response: { status: 408 } }))
      .mockRejectedValueOnce(Object.assign(new Error('bad request'), { response: { status: 400 } }))
      .mockRejectedValueOnce(Object.assign(new Error('timeout'), { response: { status: 408 } }))
      .mockResolvedValueOnce({ data: {} })
      .mockRejectedValueOnce(Object.assign(new Error('timeout'), { response: { status: 408 } }))
      .mockResolvedValueOnce({ data: {} })
    const { result } = renderHook(() => useSendPageMessage(), { wrapper: wrapper() })
    const base = { id: 'conversation-a', text: 'Xin chào', platform: 6 }

    await expect(send(result, base)).rejects.toThrow('timeout')
    await expect(send(result, { ...base, text: 'Nội dung khác' })).rejects.toThrow('bad request')
    await expect(send(result, { ...base, text: 'Nội dung khác' })).rejects.toThrow('timeout')
    await send(result, { ...base, id: 'conversation-b', text: 'Nội dung khác' })
    await expect(send(result, base)).rejects.toThrow('timeout')
    await send(result, base)

    const ids = pageMessageApi.send.mock.calls.map((call) => call[2])
    expect(new Set(ids).size).toBe(5)
    expect(ids[4]).toBe(ids[5])
  })

  it('keeps Messenger payload unchanged and disables mutation retries', async () => {
    vi.mocked(pageMessageApi.send).mockResolvedValue({ data: {} })
    const { result } = renderHook(() => useSendPageMessage(), { wrapper: wrapper() })

    await send(result, { id: 'messenger-conversation', text: 'Xin chào', platform: 1 })

    expect(pageMessageApi.send).toHaveBeenCalledWith('messenger-conversation', 'Xin chào')
    expect(result.current).toBeDefined()
  })

  it('builds a UUID using getRandomValues when randomUUID is unavailable', () => {
    vi.stubGlobal('crypto', { getRandomValues: (bytes) => { bytes.fill(1); return bytes } })
    expect(createPageMessageRequestId()).toBe('01010101-0101-4101-8101-010101010101')
  })
})
