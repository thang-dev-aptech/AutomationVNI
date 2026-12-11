import { describe, expect, it, vi } from 'vitest'
import axiosInstance from '@/api/axiosInstance'
import { pageMessageApi } from '../services/pageMessageApi'

vi.mock('@/api/axiosInstance', () => ({ default: { post: vi.fn() } }))

describe('pageMessageApi.send', () => {
  it('keeps the legacy text-only payload when no request id is supplied', () => {
    pageMessageApi.send('conversation', 'hello')

    expect(axiosInstance.post).toHaveBeenCalledWith('/api/PageMessage/conversation/send', { text: 'hello' })
  })

  it('includes the request id for idempotent Zalo sends', () => {
    pageMessageApi.send('conversation', 'hello', '00000000-0000-4000-8000-000000000001')

    expect(axiosInstance.post).toHaveBeenCalledWith('/api/PageMessage/conversation/send', {
      text: 'hello', clientRequestId: '00000000-0000-4000-8000-000000000001',
    })
  })
})
