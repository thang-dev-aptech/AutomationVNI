import { describe, it, expect, vi, afterEach } from 'vitest'
import crmApi from '../api/crmApi'
import { inboxApi } from '../features/inbox/api/inboxApi'

/**
 * CRM-002 — hợp đồng HTTP của lệnh gửi ở Inbox, kiểm tại biên Axios với adapter thật.
 * Backend: SendPageMessageRequest.Text; bình luận dùng Message. AC crm-inbox-list-test, violation 387498a2.
 */
describe('CRM-002 — payload gửi Messenger và trả lời bình luận', () => {
  const originalAdapter = crmApi.defaults.adapter

  const captureRequest = (body = { success: true, data: { id: 'sent-1' } }) => {
    const adapter = vi.fn(async (config) => ({ data: body, status: 200, statusText: 'OK', headers: {}, config }))
    crmApi.defaults.adapter = adapter
    return () => {
      expect(adapter).toHaveBeenCalledTimes(1)
      const config = adapter.mock.calls[0][0]
      return {
        method: config.method,
        url: `${config.baseURL}${config.url}`,
        json: JSON.parse(config.data),
        contentType: String(config.headers.get('Content-Type')),
      }
    }
  }

  afterEach(() => {
    crmApi.defaults.adapter = originalAdapter
    vi.restoreAllMocks()
  })

  it('sendMessage: POST /api/PageMessage/{id}/send với đúng JSON { text }', async () => {
    const request = captureRequest()
    const result = await inboxApi.sendMessage('conv-1', 'Chào bạn')
    const sent = request()
    expect(sent).toMatchObject({ method: 'post', url: '/api/PageMessage/conv-1/send', json: { text: 'Chào bạn' } })
    expect(sent.json).toEqual({ text: 'Chào bạn' })
    expect(sent.contentType).toContain('application/json')
    expect(result).toEqual({ id: 'sent-1' })
  })

  it('replyComment: POST /api/SocialComment/{id}/reply giữ nguyên JSON { message }', async () => {
    const request = captureRequest()
    const result = await inboxApi.replyComment('cmt-1', 'Cảm ơn bạn')
    const sent = request()
    expect(sent).toMatchObject({ method: 'post', url: '/api/SocialComment/cmt-1/reply' })
    expect(sent.json).toEqual({ message: 'Cảm ơn bạn' })
    expect(result).toEqual({ id: 'sent-1' })
  })

  it('lỗi backend (hết cửa sổ 24h) được ném ra cho người gọi, không nuốt', async () => {
    crmApi.defaults.adapter = async (config) => {
      const error = new Error('Request failed with status code 400')
      error.config = config
      error.response = { status: 400, data: { message: 'Đã quá cửa sổ 24 giờ' }, config, headers: {} }
      throw error
    }
    await expect(inboxApi.sendMessage('conv-1', 'x')).rejects.toMatchObject({
      response: { data: { message: 'Đã quá cửa sổ 24 giờ' } },
    })
  })
})
