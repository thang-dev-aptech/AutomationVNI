import axiosInstance from '@/api/axiosInstance'

export const zaloOaApi = {
  status: () => axiosInstance.get('/api/zalo-oa/status'),
  connect: (socialChannelId = null) => axiosInstance.post('/api/zalo-oa/connect', { socialChannelId }),
  disconnect: (channelId) => axiosInstance.delete(`/api/zalo-oa/channels/${channelId}`),
  redirect: (url) => { window.location.href = url },
}
