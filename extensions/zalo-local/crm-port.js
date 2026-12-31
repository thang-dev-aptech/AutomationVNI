'use strict'
// Thay cổng CRM của bản dùng chung: mọi thứ nằm trong máy, không có lời gọi mạng nào.
globalThis.ZaloCrmPort = {
  pages: [],
  fetch: async () => new Response(JSON.stringify({ success: false, data: null, message: '', errorCode: 'NOT_FOUND' }), { status: 404 }),
  pageUrl: () => '',
  start: async () => ({ ok: false }),
  stop: async () => {},
  account: async () => {},
  visible: async state => state,
  wake: async () => {},
  accepts: async () => false,
  replays: () => false,
  session: async () => '',
  hiding: async () => {},
  hidden: async () => {},
  page: () => undefined,
  tab: () => undefined,
}
