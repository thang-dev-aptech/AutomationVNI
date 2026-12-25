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

/** Phần lớn chỉ Admin; `permissions`, `createPairToken`, `myDevices` cho cả người có quyền Ghép Zalo cá nhân.
 * Máy chủ tắt tính năng thì mọi đường dẫn trả 404. */
export const zaloPersonalApi = {
  permissions: async () => unwrap(await crmApi.get('/zalo-personal/me/permissions')),
  /** Chỉ cổng tiện ích gọi, sau khi tiện ích gửi pair-request. Không ghi token ra đâu khác. */
  createPanelGrant: async (challenge) => unwrap(await crmApi.post('/zalo-personal/panel-grants', { challenge })),
  revokePanelTokens: async () => { await crmApi.delete('/zalo-personal/panel-tokens/mine', { timeout: 5000 }) },
  createPairToken: async (challenge) => unwrap(await crmApi.post('/zalo-personal/pair-tokens', { challenge })),
  myDevices: async () => {
    const res = await crmApi.get('/zalo-personal/my-devices')
    const serverTime = Date.parse(res.headers?.date ?? '')
    const clockOffset = Number.isNaN(serverTime) ? 0 : serverTime - Date.now()
    const devices = unwrap(res)
    return { devices: Array.isArray(devices) ? devices : [], now: Date.now() + clockOffset, clockOffset }
  },
  pairers: async () => unwrap(await crmApi.get('/zalo-personal/pairers')),
  grantPairer: async (userId) => crmApi.post('/zalo-personal/pairers', { userId }),
  revokePairer: async (userId, revokeDevices) => unwrap(await crmApi.delete(`/zalo-personal/pairers/${userId}`, { params: { revokeDevices } })),
  audit: async (take = 100) => unwrap(await crmApi.get('/zalo-personal/audit', { params: { take } })) ?? [],
  acknowledge: async (channelId) => crmApi.post(`/zalo-personal/accounts/${channelId}/acknowledge`),
  /** `now` và `clockOffset` theo giờ máy chủ: giờ máy nhân viên sai không làm sai trạng thái kết nối. */
  accounts: async () => {
    const res = await crmApi.get('/zalo-personal/accounts')
    const serverTime = Date.parse(res.headers?.date ?? '')
    const clockOffset = Number.isNaN(serverTime) ? 0 : serverTime - Date.now()
    return { accounts: unwrap(res) ?? [], now: Date.now() + clockOffset, clockOffset }
  },
  /** Gửi tin từ CRM: chỉ Admin. 404 khi bật nghĩa là tài khoản đã ngắt hoặc đang xoá. */
  setSend: async (channelId, enabled) => unwrap(await crmApi.post(`/zalo-personal/send/accounts/${channelId}/switch`, { enabled })),
  resumeSend: async (channelId) => unwrap(await crmApi.post(`/zalo-personal/send/accounts/${channelId}/resume`)),
  createPairingCode: async () => unwrap(await crmApi.post('/zalo-personal/pairing-codes')),
  revokeDevice: async (id) => crmApi.delete(`/zalo-personal/devices/${id}`),
  disconnect: async (channelId) => crmApi.delete(`/zalo-personal/accounts/${channelId}`),
  /** Admin, hoặc người ghép là chủ duy nhất các máy của tài khoản. `confirmName` phải đúng tên tài khoản. */
  purge: async (channelId, confirmName) => unwrap(await crmApi.post(`/zalo-personal/accounts/${channelId}/purge`, { confirmName })),
  purgePreview: async (channelId) => unwrap(await crmApi.get(`/zalo-personal/accounts/${channelId}/purge-preview`)),
  purgeEverything: async (channelId, confirmName, preview) => unwrap(await crmApi.post(`/zalo-personal/accounts/${channelId}/purge`,
    { confirmName, scope: 'toan-bo', fingerprint: preview.fingerprint })),
  retryPurge: async (jobId) => unwrap(await crmApi.post(`/zalo-personal/purge-jobs/${jobId}/retry`)),
}

export const settingsApi = {
  tag: tagApi,
  autoAssign: autoAssignApi,
  users: usersApi,
}

export default settingsApi
