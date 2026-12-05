import crmApi from './crmApi'

const endpoint = '/CrmQuickReply'

export const quickReplyApi = {
  list: async () => {
    const response = await crmApi.get(endpoint)
    const replies = response.data?.data
    if (!Array.isArray(replies)) throw new Error('Không thể tải danh sách tin nhắn nhanh.')
    return replies
  },
  create: (reply) => crmApi.post(endpoint, reply),
  update: (id, reply) => crmApi.put(`${endpoint}/${id}`, reply),
  delete: (id) => crmApi.delete(`${endpoint}/${id}`),
  reorder: (ids) => crmApi.put(`${endpoint}/reorder`, { ids }),
}
