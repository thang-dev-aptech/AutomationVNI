import React from 'react'
import Badge from '../../../shared/components/Badge'
import { readStoreUrl } from '../../zaloExtension/extensionBridge'
import { EXTENSION_STATUS_TEXT, useZaloExtensionStore } from '../../zaloExtension/zaloExtensionStore'

const FAILED_TEXT = {
  'no-permission': 'Tài khoản CRM này chưa có quyền Ghép Zalo cá nhân. Hãy nhờ Admin cấp.',
  'rate-limited': 'Bấm Kết nối quá nhiều lần. Hãy chờ một phút rồi thử lại.',
  'crm-signed-out': 'Phiên đăng nhập CRM đã hết. Hãy đăng nhập lại rồi bấm Kết nối.',
  'crm-error': 'CRM chưa tạo được token ghép. Hãy thử lại.',
}
const eventText = (event) => {
  if (!event) return ''
  const name = event.zaloName ? `“${event.zaloName}”` : 'này'
  if (event.type === 'pairing') return `Đang ghép Zalo ${name} vào CRM…`
  if (event.type === 'paired') return `Đã ghép Zalo ${name} vào CRM.`
  return FAILED_TEXT[event.reason] || FAILED_TEXT['crm-error']
}

const VARIANT = { connected: 'success', 'not-installed': 'warning', checking: 'default', unavailable: 'default', unsupported: 'default' }

/** Dòng "Tiện ích trên trình duyệt này: …"; chưa cài thì có nút Cài tiện ích dẫn tới trang Chrome Web Store. */
export default function ZaloExtensionStatus() {
  const status = useZaloExtensionStore((state) => state.status)
  const lastEvent = useZaloExtensionStore((state) => state.lastEvent)
  const storeUrl = readStoreUrl()
  return (
    <div className="crm-zalo-extension-status" data-testid="zalo-extension-status">
      <span>Tiện ích trên trình duyệt này:</span>{' '}
      <Badge variant={VARIANT[status] || 'default'}>{EXTENSION_STATUS_TEXT[status] || EXTENSION_STATUS_TEXT.unavailable}</Badge>
      {status === 'not-installed' && storeUrl && (
        <a className="crm-zalo-extension-install" href={storeUrl} target="_blank" rel="noopener noreferrer">Cài tiện ích</a>
      )}
      {status === 'connected' && <small>Bấm biểu tượng VNI trên thanh công cụ Chrome, rồi bấm Kết nối.</small>}
      {status === 'not-installed' && !storeUrl && <small>Tiện ích chưa có trên Chrome Web Store. Hãy nhờ Admin cài giúp.</small>}
      {lastEvent && <p role="status" className="crm-zalo-extension-event" data-testid="zalo-extension-event">{eventText(lastEvent)}</p>}
    </div>
  )
}
