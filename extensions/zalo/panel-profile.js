'use strict'
// Tên, chữ và các ô chức năng của bảng bên. Bản độc lập (extensions/zalo-local) thay cả file; bốn file panel*.js không hỏi đang là bản nào.
globalThis.ZaloPanelProfile = {
  brand: 'Zalo → CRM', logo: 'assets/crm-logo.svg',
  connectPage: 'popup.html?view=panel',
  /** Có thẻ hỏi và công tắc "Đưa bạn bè lên CRM". */
  people: true,
  /** `[[tên nhóm, [[icon, nhãn, id, phụ đề]…]]…]`; id `page:<đường dẫn>` mở trang đó, `disabled` là ô chưa dùng được. */
  groups({ state, view, subs }) {
    const data = view?.data || {}, c = data.customer
    return [
      ['KHÁCH HÀNG', [['user', 'Khách đang chat', 'customer', c?.displayName || (data.kind === 'group' ? 'Nhóm' : (!view || view.show === 'no-chat') ? 'Chưa mở chat' : 'Chưa có trong CRM')], ['tag', 'Thẻ', 'tags', `${c?.tags?.length || 0} thẻ`], ['note', 'Ghi chú', 'notes', `${data.notes?.length || 0} ghi chú`], ['clock', 'Lịch sử', 'history', ''], ['user-plus', 'Kết bạn', 'friends', subs.friends], ['users', 'Thành viên nhóm', 'members', 'Của nhóm đang mở']]],
      ['TIN MẪU', [['message', 'Tin mẫu', 'replies', 'Bấm để chép']]],
      ['DỮ LIỆU CRM', [['inbox', 'Xuất hội thoại', 'inbox', ''], ['users', 'File khách', 'customers', ''], ['tags', 'Nhãn Zalo', 'disabled', 'Sắp có']]],
      ['ĐỒNG BỘ', [['refresh', 'Chat', 'chat', subs.chat], ['archive', 'Tin cũ', 'old', subs.old], ['group', 'Tên nhóm', 'names', subs.names], ['eye-off', 'Chat ẩn', 'hidden', 'Đang lọc']]],
      ['HỆ THỐNG', [['link', 'Kết nối CRM', 'connect', subs.connect], ['copy', 'Chép báo cáo', 'report', ''], ...(state.halt ? [['shield', 'Gỡ dừng an toàn', 'halt', subs.halt]] : []), ['unlink', 'Ngắt kết nối', 'disconnect', '']]],
    ]
  },
  /** Thanh dưới màn chính: `[[icon, nhãn, hành động]…]`, hành động là `open-crm`, `refresh` hoặc `page:<đường dẫn>`. */
  bar: () => [['external-link', 'Mở CRM', 'open-crm'], ['refresh', 'Làm mới', 'refresh']],
  /** Dòng nhắc đầu màn chính: `{ text, action }`, hoặc null. */
  notice: () => null,
  /** Đổi câu chữ trước khi hiện: (chữ) → chữ. */
  say: null,
}
