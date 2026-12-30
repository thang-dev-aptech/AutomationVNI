import crmApi from '../../../api/crmApi'

const root = '/zalo-personal/campaigns'
const data = (response) => response.data?.data
const get = async (path, config) => data(await crmApi.get(`${root}${path}`, config))
const post = async (path, body) => data(await crmApi.post(`${root}${path}`, body))

// Chữ và ảnh đi chung một multipart: trường `data` là JSON của biểu mẫu, `image` chỉ có khi chọn ảnh mới.
const multipart = (form, image) => {
  const body = new FormData()
  body.append('data', JSON.stringify(form))
  if (image) body.append('image', image)
  return body
}
const send = async (method, path, form, image) =>
  data(await crmApi[method](`${root}${path}`, multipart(form, image), { headers: { 'Content-Type': 'multipart/form-data' } }))

export const campaignApi = {
  setup: () => get('/setup'),
  list: async () => (await get('')) ?? [],
  get: (id) => get(`/${id}`),
  items: (id, { filter = null, q = '', page = 1 } = {}) => post(`/${id}/items/search`, { filter, q, page }),
  image: async (id) => (await crmApi.get(`${root}/${id}/image`, { responseType: 'blob' })).data,
  recipients: async (channelId, groups, q = '') => (await post('/recipients/search', { channelId, groups, q })) ?? [],
  tags: async (channelId) => (await get('/recipients/tags', { params: { channelId } })) ?? [],
  create: (form, image) => send('post', '', form, image),
  update: (id, form, image) => send('put', `/${id}`, form, image),
  start: (id, version, skipItemIds) => post(`/${id}/start`, { version, skipItemIds }),
  pause: (id) => post(`/${id}/pause`),
  resume: (id, version) => post(`/${id}/resume`, { version }),
  cancel: (id) => post(`/${id}/cancel`),
  retry: (id, version) => post(`/${id}/retry`, { version }),
  skipItem: (id, itemId) => post(`/${id}/items/${itemId}/skip`),
}

export default campaignApi
