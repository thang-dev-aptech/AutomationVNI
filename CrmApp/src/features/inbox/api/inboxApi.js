import crmApi from '../../../api/crmApi'

// 200 mà không có view (ví dụ trang HTML của proxy) là không rõ kết quả: ném lỗi không kèm response.
const sendView = (res) => {
  const view = res.data?.data
  if (typeof view?.mode !== 'string') throw new Error('Trạng thái gửi không hợp lệ')
  return view
}

// Khung chat của một người bạn: `{ conversationId, view }`; view hỏng cũng là không rõ kết quả.
const personView = (res) => {
  const data = res.data?.data
  if (typeof data?.view?.mode !== 'string') throw new Error('Trạng thái gửi không hợp lệ')
  return data
}

export const inboxApi = {
  exportMessage: async (id, format) => {
    const res = await crmApi.get(`/CrmInbox/message/${id}/export`, { params: { format }, responseType: 'blob' })
    const disposition = res.headers?.['content-disposition'] || ''
    const encoded = disposition.match(/filename\*\s*=\s*UTF-8''([^;]+)/i)?.[1]
    const plain = disposition.match(/filename\s*=\s*(?:"([^"]*)"|([^;]*))/i)
    let fileName = plain?.[1] || plain?.[2]?.trim() || `hoi-thoai.${format}`
    if (encoded) {
      try { fileName = decodeURIComponent(encoded.trim()) } catch { /* use fallback */ }
    }
    return { blob: res.data, fileName }
  },

  filter: async (request = {}) => {
    const res = await crmApi.post('/CrmInbox/filter', request)
    return res.data?.data || res.data
  },

  getMessage: async (id) => {
    const res = await crmApi.get(`/CrmInbox/message/${id}`)
    return res.data?.data || res.data
  },

  listZaloMembers: async (id, { search, take }) => {
    const res = await crmApi.get(`/CrmInbox/message/${id}/zalo-members`, { params: { search: search || undefined, take } })
    return res.data?.data || res.data
  },

  // Từ khoá chỉ nằm trong thân yêu cầu: URL được ghi vào nhật ký truy cập.
  searchZaloPeople: async (q, channelId, signal) => {
    const res = await crmApi.post('/zalo-personal/people/search', { q, channelId }, { signal, timeout: 15000 })
    if (!Array.isArray(res.data?.data?.items)) throw new Error('Kết quả tìm không hợp lệ')
    return res.data.data
  },

  getZaloPersonSend: async (personId) => {
    const res = await crmApi.get(`/zalo-personal/send/people/${personId}`, { timeout: 15000 })
    return personView(res)
  },

  sendToZaloPerson: async (personId, requestId, text) => {
    const res = await crmApi.post(`/zalo-personal/send/people/${personId}`, { requestId, text }, { timeout: 30000 })
    return personView(res)
  },

  zaloSendState: async (conversationId) => {
    const res = await crmApi.get(`/zalo-personal/send/conversations/${conversationId}`, { timeout: 15000 })
    return sendView(res)
  },

  zaloSend: async (conversationId, { requestId, text }) => {
    const res = await crmApi.post(`/zalo-personal/send/conversations/${conversationId}`, { requestId, text }, { timeout: 30000 })
    return sendView(res)
  },

  // Kích thước do trình duyệt đo; máy chủ chỉ kiểm có hợp lý không.
  zaloSendImage: async (conversationId, { requestId, text, image }) => {
    const form = new FormData()
    form.append('requestId', requestId)
    form.append('text', text)
    form.append('width', image.width)
    form.append('height', image.height)
    form.append('image', image.file)
    const res = await crmApi.post(`/zalo-personal/send/conversations/${conversationId}/image`, form, {
      headers: { 'Content-Type': 'multipart/form-data' }, timeout: 120000,
    })
    return sendView(res)
  },

  zaloSendCancel: async (attemptId) => {
    const res = await crmApi.post(`/zalo-personal/send/attempts/${attemptId}/cancel`, {}, { timeout: 30000 })
    return sendView(res)
  },

  zaloSendConfirm: async (attemptId) => {
    const res = await crmApi.post(`/zalo-personal/send/attempts/${attemptId}/confirm`, {}, { timeout: 30000 })
    return sendView(res)
  },

  zaloSendResend: async (attemptId, { requestId }) => {
    const res = await crmApi.post(`/zalo-personal/send/attempts/${attemptId}/resend`, { requestId }, { timeout: 30000 })
    return sendView(res)
  },

  getComment: async (id) => {
    const res = await crmApi.get(`/CrmInbox/comment/${id}`)
    return res.data?.data || res.data
  },

  sendMessage: async (id, text, options) => {
    const res = await crmApi.post(`/PageMessage/${id}/send`, options === undefined ? { text } : { text, ...options })
    return res.data?.data || res.data
  },

  replyComment: async (id, text) => {
    const res = await crmApi.post(`/SocialComment/${id}/reply`, { message: text })
    return res.data?.data || res.data
  },

  setMessageStatus: async (id, status) => {
    const res = await crmApi.post(`/PageMessage/${id}/status`, { status })
    return res.data?.data || res.data
  },

  setCommentStatus: async (id, status) => {
    const res = await crmApi.post(`/SocialComment/${id}/status`, { status })
    return res.data?.data || res.data
  },

  assignMessage: async (id, { assignedUserId, assignedTo }) => {
    const res = await crmApi.post(`/PageMessage/${id}/assign`, { assignedUserId, assignedTo })
    return res.data?.data || res.data
  },

  assignComment: async (id, { assignedUserId, assignedTo }) => {
    const res = await crmApi.post(`/SocialComment/${id}/assign`, { assignedUserId, assignedTo })
    return res.data?.data || res.data
  },

  addMessageNote: async (id, note) => {
    const res = await crmApi.post(`/PageMessage/${id}/note`, { note })
    return res.data?.data || res.data
  },

  addCommentNote: async (id, note) => {
    const res = await crmApi.post(`/SocialComment/${id}/note`, { note })
    return res.data?.data || res.data
  },

  listTags: async () => {
    const res = await crmApi.get('/CrmTag')
    return res.data?.data || res.data
  },

  attachTag: async (tagId, targetType, targetId) => {
    const res = await crmApi.post(`/CrmTag/${tagId}/attach`, { targetType, targetId })
    return res.data?.data || res.data
  },

  detachTag: async (tagId, targetType, targetId) => {
    const res = await crmApi.post(`/CrmTag/${tagId}/detach`, { targetType, targetId })
    return res.data?.data || res.data
  },

  listUsers: async () => {
    const res = await crmApi.get('/Users')
    return res.data?.data || res.data
  },

  listChannels: async () => {
    const pageSize = 100
    const collected = []
    const seen = new Set()
    let index = 1
    let total = null
    let guard = 0

    while (guard < 50) {
      guard += 1
      const res = await crmApi.post('/SocialChannel/filter', { index, size: pageSize })
      const page = res.data?.data || res.data || {}
      const items = Array.isArray(page.items)
        ? page.items
        : Array.isArray(page)
          ? page
          : []
      if (typeof page.total === 'number') {
        total = page.total
      }

      let added = 0
      for (const item of items) {
        const id = item?.id
        if (id == null || seen.has(id)) continue
        seen.add(id)
        collected.push(item)
        added += 1
      }

      if (items.length === 0 || added === 0) break
      if (total != null && collected.length >= total) break
      if (items.length < pageSize) break
      index += 1
    }

    return collected
  },

  suggestReply: async (kind, id) => {
    const normalizedKind =
      String(kind).toLowerCase() === 'comment' || String(kind) === '2'
        ? 'comment'
        : 'message'
    const res = await crmApi.post(`/Inbox/${normalizedKind}/${id}/suggest-reply`)
    return res.data?.data || res.data
  },

  getCustomer: async (kind, id) => {
    const normalizedKind =
      String(kind).toLowerCase() === 'comment' || String(kind) === '2'
        ? 'comment'
        : 'message'
    const res = await crmApi.get(`/CrmInbox/${normalizedKind}/${id}/customer`)
    return res.data?.data || res.data
  },

  markRead: async (kind, id) => {
    const normalizedKind =
      String(kind).toLowerCase() === 'comment' || String(kind) === '2'
        ? 'comment'
        : 'message'
    const res = await crmApi.post(`/CrmInbox/${normalizedKind}/${id}/read`)
    return res.data?.data || res.data
  },

  // TẠM THỜI (demo): Messenger giả. Tắt ở server thì status trả enabled=false hoặc 404.
  mockStatus: async () => {
    try {
      const res = await crmApi.get('/CrmMockMessaging/status')
      return Boolean((res.data?.data || res.data)?.enabled)
    } catch {
      return false
    }
  },

  mockIncoming: async (id, text) => {
    const res = await crmApi.post(`/CrmMockMessaging/conversations/${id}/incoming`, { text: text || null })
    return res.data?.data || res.data
  },

  getSources: async () => {
    const res = await crmApi.get('/CrmInbox/sources')
    return res.data?.data || res.data || []
  },

  getChannelActivity: async (source) => {
    const res = await crmApi.get('/CrmInbox/channel-activity', { params: { source } })
    return res.data?.data || res.data
  },
}

