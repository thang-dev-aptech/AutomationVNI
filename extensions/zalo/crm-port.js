'use strict'
// Cổng duy nhất từ phần nền tới CRM. Bản này nói chuyện với CRM thật qua mạng; bản độc lập (extensions/zalo-local) thay cả file.
// Phần nền không hỏi đang là bản nào: mọi khác biệt nằm trong các hàm dưới đây.
globalThis.ZaloCrmPort = {
  /** Các trang CRM mà bảng bên được mở qua `panel-open-crm`. */
  pages: ['inbox', 'customers'],
  fetch: (url, init) => globalThis.fetch(url, init),
  pageUrl: (origin, path) => `${origin}${path}`,
  /** Nút Kết nối và nút Ngắt. `uid` là tài khoản màn hình đang hiện lúc bấm. */
  start: deps => deps.connectFlow(),
  stop: deps => deps.disconnect(),
  /** Trang báo tài khoản đang mở. */
  account: async () => {},
  /** Trạng thái được phép đưa ra màn hình. */
  visible: async state => state,
  /** Mỗi lần phần nền nạp. */
  wake: async () => {},
  /** Có nhận dữ liệu chat của tài khoản này không. */
  accepts: async () => true,
  /** Có bảo tab này báo lại tài khoản không. */
  replays: () => true,
  /** Phiên của mọi thứ đang hiện; '' là không dùng phiên. */
  session: async () => '',
  /** Ngay trước khi ghi danh sách chat ẩn mới, và sau khi phần nền đã dọn theo danh sách đó. Cả hai chạy trong `locked`. */
  hiding: async () => {},
  hidden: async () => {},
  /** Tin mà phần nền không nhận: từ trang của tiện ích, từ script chạy trong tab Zalo. */
  page: () => undefined,
  tab: () => undefined,
  /** Mục thêm vào Chép báo cáo. */
  report: async () => ({}),
}
