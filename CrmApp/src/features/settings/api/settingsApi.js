import crmApi from '../../../api/crmApi'

export const tagApi = {
  list: async () => {
    const res = await crmApi.get('/CrmTag')
    return res.data?.data ?? res.data ?? []
  },

  create: async (data) => {
    const res = await crmApi.post('/CrmTag', data)
    return res.data?.data ?? res.data
  },

  update: async (id, data) => {
    const res = await crmApi.put(`/CrmTag/${id}`, data)
    return res.data?.data ?? res.data
  },

  delete: async (id) => {
    const res = await crmApi.delete(`/CrmTag/${id}`)
    return res.data?.data ?? res.data
  },
}

export const autoAssignApi = {
  get: async () => {
    const res = await crmApi.get('/CrmAutoAssign')
    return res.data?.data ?? res.data ?? { isEnabled: false, assigneeUserIds: [], nextIndex: 0 }
  },

  update: async (data) => {
    const res = await crmApi.put('/CrmAutoAssign', data)
    return res.data?.data ?? res.data
  },
}

export const usersApi = {
  list: async () => {
    const res = await crmApi.get('/Users')
    return res.data?.data ?? res.data ?? []
  },
  adminList: async () => { const res = await crmApi.get('/Users/admin'); return res.data?.data ?? res.data ?? [] },
  create: async (data) => { const res = await crmApi.post('/Users', data); return res.data?.data ?? res.data },
  update: async (id, data) => { const res = await crmApi.put(`/Users/${id}`, data); return res.data?.data ?? res.data },
  lock: async (id) => crmApi.put(`/Users/${id}/lock`),
  unlock: async (id) => crmApi.put(`/Users/${id}/unlock`),
  resetPassword: async (id, password) => crmApi.put(`/Users/${id}/password`, { password }),
}

const unwrap = (res) => res.data?.data ?? res.data

/** Chỉ Admin. Máy chủ tắt tính năng thì mọi đường dẫn trả 404. */
export const zaloPersonalApi = {
  /** `now` và `clockOffset` theo giờ máy chủ: giờ máy nhân viên sai không làm sai trạng thái kết nối. */
  accounts: async () => {
    const res = await crmApi.get('/zalo-personal/accounts')
    const serverTime = Date.parse(res.headers?.date ?? '')
    const clockOffset = Number.isNaN(serverTime) ? 0 : serverTime - Date.now()
    return { accounts: unwrap(res) ?? [], now: Date.now() + clockOffset, clockOffset }
  },
  createPairingCode: async () => unwrap(await crmApi.post('/zalo-personal/pairing-codes')),
  revokeDevice: async (id) => crmApi.delete(`/zalo-personal/devices/${id}`),
  disconnect: async (channelId) => crmApi.delete(`/zalo-personal/accounts/${channelId}`),
}

export const settingsApi = {
  tag: tagApi,
  autoAssign: autoAssignApi,
  users: usersApi,
}

export default settingsApi
