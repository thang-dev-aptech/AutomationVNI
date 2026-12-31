'use strict'
// Tên, chữ và các ô chức năng của bảng bên ở bản độc lập.
;(() => {
  const DISCONNECT = 'Ngắt kết nối tiện ích với CRM?\n\nDữ liệu đã đưa về CRM vẫn còn. Muốn xoá thì nhờ Admin vào CRM, mục Cài đặt → Zalo cá nhân.\n\nBạn bè đã đưa lên vẫn còn trên CRM. Muốn xoá thì tắt công tắc trước.'
  const INVITE_LATER = 'Mời kết bạn sẽ có ở bản sau.', RETRY = 'Tiện ích chưa trả lời, hãy thử lại.', NEED_START = 'Mở tab Zalo và bấm Bắt đầu để dùng màn này.'
  /**
   * Câu dùng chung có nhắc CRM → câu đúng với bản này. So cả câu, không bao giờ thay từng chữ: tên khách, tin nhắn và mẫu tin
   * cũng đi qua đây và phải giữ nguyên. Test `khong con chu CRM` báo khi bảng bên có thêm câu chưa đổi.
   */
  const PHRASES = new Map(Object.entries({
    'Kết nối CRM': 'Tài khoản Zalo', 'Chưa kết nối CRM': 'Chưa bắt đầu', 'Chưa kết nối CRM.': 'Chưa bắt đầu với tài khoản này.', 'Tiện ích chưa kết nối CRM.': 'Chưa bắt đầu với tài khoản này.',
    'Khách CRM': 'Khách', 'Mở CRM': 'Mở trang quản lý', 'Mở trong CRM': 'Mở hồ sơ', 'Chưa có trong CRM': 'Chưa có hồ sơ', 'Mở CRM và đăng nhập để xem thông tin khách': 'Hãy tải lại tab Zalo để xem thông tin khách',
    'Đang lấy danh sách chat đã lưu ở CRM': 'Đang đọc danh sách chat đã lưu', 'Đang gửi danh sách chat lên CRM': 'Đang lưu danh sách chat', 'Chờ CRM': 'Đang chờ lưu', 'Đang gửi các tin đang chờ về CRM trước': 'Đang lưu các tin đang chờ trước',
    'CRM đang từ chối máy này, có thể tài khoản Zalo đã bị ngừng. Hãy hỏi Admin.': 'Chưa lưu được dữ liệu. Hãy bấm Ngắt kết nối rồi Bắt đầu lại; dữ liệu vẫn còn.',
    'CRM chưa nhận được yêu cầu. Tin được giữ trên máy này và tiện ích tự thử lại.': 'Đang chờ lưu vào máy. Tiện ích tự thử lại.',
    'Chờ các máy khác cập nhật. Nếu máy cũ không còn dùng, hãy thu hồi nó trong CRM.': 'Đang chờ lượt hỏi Zalo trước kết thúc.',
    [DISCONNECT]: 'Ngắt tài khoản Zalo này?\n\nTiện ích ngừng nhận tin. Khách, thẻ, ghi chú và tin đã lưu vẫn còn trên máy; bấm Bắt đầu là dùng tiếp.\n\nMuốn xoá hết thì vào Cài đặt, mục Xoá dữ liệu.',
    'CRM chưa trả lời. Hãy thử lại sau.': 'Tiện ích chưa trả lời. Hãy thử lại sau.', 'CRM cần cập nhật để dùng nút này.': 'Chưa dùng được nút này. Hãy tải lại tiện ích.', 'CRM đang tạm dừng tài khoản Zalo này. Hãy hỏi Admin.': 'Tài khoản này đang tạm dừng. Hãy ngắt rồi bấm Bắt đầu lại.',
    'Chưa lấy được danh sách chat từ CRM. Tiện ích tự thử lại mỗi phút.': 'Chưa đọc được danh sách chat đã lưu. Tiện ích tự thử lại mỗi phút.',
    'Danh sách chat trên CRM có chat chưa có ở máy này. Bấm Bỏ qua, dùng luôn để dùng tiếp.': 'Danh sách đã lưu có chat mà trang Zalo chưa đưa tới. Bấm Bỏ qua, dùng luôn để dùng tiếp.',
    // Màn Thành viên nhóm và màn Kết bạn
    'CRM chưa cập nhật bản có phần này. Nhờ quản trị viên cập nhật CRM.': INVITE_LATER, 'CRM chưa bật gửi lời mời kết bạn. Nhờ quản trị viên bật.': INVITE_LATER, 'CRM chưa bật gửi lời mời kết bạn. Nhờ quản trị viên bật rồi mở lại màn này.': INVITE_LATER, 'CRM chưa bật gửi lời mời kết bạn.': INVITE_LATER,
    'CRM đang ở chế độ thử với vài số điện thoại, chưa mời được người trong nhóm.': INVITE_LATER, 'Đang hỏi CRM ai đang đăng nhập…': 'Đang chuẩn bị…', 'Không gọi được CRM, hãy thử lại.': RETRY, 'Không gọi được CRM, tiện ích sẽ tự thử lại.': 'Tiện ích chưa trả lời, sẽ tự thử lại.',
    'Không rõ CRM đã nhận chưa. Bấm gửi lại được, không tạo lượt thứ hai.': 'Không rõ đã lưu chưa. Bấm gửi lại được, không tạo lượt thứ hai.', 'CRM không nhận yêu cầu này.': 'Không nhận được yêu cầu này.', 'Có khách vừa bị xoá hoặc gộp trong CRM. Bấm gửi lại để bỏ qua những người đó.': 'Có khách vừa bị xoá. Bấm gửi lại để bỏ qua những người đó.',
    'Không đọc được lượt gửi từ CRM.': 'Không đọc được lượt gửi.', 'Lưu vào CRM': 'Lưu', 'Mở CRM và đăng nhập để dùng màn này.': NEED_START, 'Mở CRM để dùng': 'Chưa bắt đầu', 'Nhân viên khác vừa đăng nhập CRM, hãy chọn và xác nhận lại.': 'Tài khoản vừa đổi, hãy chọn và xác nhận lại.',
    'Tài khoản Zalo này vừa ngắt khỏi CRM, hãy kết nối lại.': 'Tài khoản Zalo này vừa ngắt, hãy bấm Bắt đầu lại.', 'Đang kiểm tra với CRM…': 'Đang kiểm tra…', 'Đang lưu vào CRM…': 'Đang lưu…',
  }))
  /** Câu ghép: phần quanh giữ nguyên, phần giữa phải là một câu đã biết. */
  const AROUND = [/^(Đang chờ: |Tin cá nhân: )(.+)()$/s, /^()(.+?)( Bấm Tiếp tục để lấy nốt\.)$/s, /^()(.+?)( · \d+ tin chờ gửi)$/s]
  const say = text => {
    if (!text.includes('CRM')) return text
    if (PHRASES.has(text)) return PHRASES.get(text)
    const queue = /^Đang gửi (\d+ tin|tin) lên CRM$/.exec(text)
    if (queue) return `Đang lưu ${queue[1]}`
    const unnamed = /^(\d+) chat chưa có tên nên CRM chưa hiện khi chưa có tin\. (Cuộn chậm danh sách chat .+)$/s.exec(text)
    if (unnamed) return `${unnamed[1]} chat chưa có tên. ${unnamed[2]}`
    for (const shape of AROUND) {
      const [, before, middle, after] = shape.exec(text) || [], changed = middle ? say(middle) : ''
      if (changed && changed !== middle) return before + changed + after
    }
    return text
  }

  globalThis.ZaloPanelProfile = {
    brand: 'VNI Zalo cá nhân', logo: 'icons/icon-48.png',
    connectPage: 'start.html',
    people: false,
    groups({ state, view, subs }) {
      const data = view?.data || {}, c = data.customer
      return [
        ['KHÁCH', [['user', 'Khách đang chat', 'customer', c ? c.displayName || 'Chưa rõ tên' : data.kind === 'group' ? 'Nhóm' : !view || view.show === 'no-chat' ? 'Chưa mở chat' : 'Chưa có hồ sơ'], ['tag', 'Thẻ', 'tags', `${c?.tags?.length || 0} thẻ`], ['note', 'Ghi chú', 'notes', `${data.notes?.length || 0} ghi chú`], ['clock', 'Lịch sử', 'history', ''], ['users', 'Thành viên nhóm', 'members', 'Của nhóm đang mở']]],
        ['NHANH', [['message', 'Tin mẫu', 'replies', 'Bấm để chép'], ['note', 'Sửa tin mẫu', 'page:replies', 'Đặt mã gõ tắt']]],
        ['DỮ LIỆU', [['users', 'Danh sách khách', 'page:customers', 'Tìm, sửa, gắn thẻ'], ['clock', 'Nhắc việc', 'page:reminders', 'Hôm nay và sắp tới'], ['inbox', 'Xuất hội thoại', 'page:export', 'Ra file CSV'], ['upload', 'Nhập, xuất Excel', 'page:excel', 'File khách'], ['archive', 'Sao lưu', 'page:backup', 'Tải về, khôi phục']]],
        ['ĐỒNG BỘ', [['refresh', 'Chat', 'chat', subs.chat], ['archive', 'Tin cũ', 'old', subs.old], ['group', 'Tên nhóm', 'names', subs.names], ['eye-off', 'Chat ẩn', 'hidden', 'Đang lọc']]],
        ['HỆ THỐNG', [['tags', 'Cài đặt', 'page:settings', 'Tên người gửi, gõ tắt, thẻ'], ['copy', 'Chép báo cáo', 'report', ''], ...(state.halt ? [['shield', 'Gỡ dừng an toàn', 'halt', subs.halt]] : []), ['unlink', 'Ngắt kết nối', 'disconnect', '']]],
      ]
    },
    bar: () => [['external-link', 'Trang quản lý', 'page:customers'], ['refresh', 'Làm mới', 'refresh']],
    notice: ({ state }) => state.backupLate ? { text: 'Hơn 7 ngày chưa sao lưu. Bấm để tải bản sao lưu về.', action: 'page:backup' } : null,
    /** Trang quản lý là trang của chính tiện ích: mở được cả khi chưa có chat nào đang mở. */
    openPage: path => chrome.tabs.create({ url: chrome.runtime.getURL(`manage.html#${path}`) }),
    say,
  }
})()
