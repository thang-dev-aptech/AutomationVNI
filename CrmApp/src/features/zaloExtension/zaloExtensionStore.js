import { create } from 'zustand'

/**
 * Trạng thái tiện ích trên trình duyệt này và quyền Ghép Zalo cá nhân của người đang đăng nhập.
 * `permissions` chỉ để hiện chữ; backend tự kiểm quyền ở mỗi request.
 */
export const useZaloExtensionStore = create((set) => ({
  status: 'unavailable',
  permissions: null,
  /** Tăng mỗi lần tiện ích báo đã ghép xong, để Cài đặt tải lại danh sách thiết bị. */
  pairedTick: 0,
  lastEvent: null,
  setStatus: (status) => set({ status }),
  setPermissions: (permissions) => set({ permissions }),
  pushEvent: (event) => set((state) => ({
    lastEvent: { ...event, at: Date.now() },
    pairedTick: event.type === 'paired' ? state.pairedTick + 1 : state.pairedTick,
  })),
  reset: () => set({ status: 'unavailable', permissions: null, pairedTick: 0, lastEvent: null }),
}))

export const EXTENSION_STATUS_TEXT = {
  unavailable: 'Chưa cấu hình tiện ích cho CRM này',
  unsupported: 'Trình duyệt này không dùng được tiện ích. Hãy mở CRM bằng Chrome.',
  checking: 'Đang kiểm tra…',
  'not-installed': 'Chưa cài',
  connected: 'Đã cài và đang nối với trang này',
}
