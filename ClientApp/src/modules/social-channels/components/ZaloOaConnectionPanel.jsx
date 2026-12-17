import './ZaloOaConnectionPanel.css'

const stateLabels = {
  connected: 'Đã kết nối',
  reconnect: 'Cần kết nối lại',
  disconnected: 'Đã ngắt',
}

export default function ZaloOaConnectionPanel({ status, onRetry, onConnect, onDisconnect, busy }) {
  // Zalo OA đang tạm ẩn: chỉ hiện khi máy chủ báo đã bật (ZaloOa:Enabled).
  if (status.data?.available !== true) return null
  const items = Array.isArray(status.data?.items) ? status.data.items : []
  return (
    <section className="zalo-oa-panel card card-body" aria-labelledby="zalo-oa-title">
      <h2 id="zalo-oa-title" className="platforms-section-title">Zalo OA</h2>
      {status.isError ? (
        <div role="alert">Không tải được Zalo OA. <button type="button" className="btn btn-secondary" onClick={onRetry}>Thử lại</button></div>
      ) : (
        <>
          {items.length > 0 && (
            <ul className="zalo-oa-list">
              {items.map((oa) => (
                <li key={oa.socialChannelId} className="zalo-oa-row">
                  <div className="zalo-oa-info"><strong>{oa.name || 'Zalo OA'}</strong><span>{Object.hasOwn(stateLabels, oa.state) ? stateLabels[oa.state] : 'Không rõ trạng thái'}</span></div>
                  <div className="zalo-oa-actions">
                    {(oa.state === 'reconnect' || oa.state === 'disconnected') && (
                      <button type="button" className="btn btn-secondary" disabled={busy || !oa.socialChannelId} onClick={() => onConnect(oa.socialChannelId)}>Kết nối lại</button>
                    )}
                    {(oa.state === 'connected' || oa.state === 'reconnect') && (
                      <button type="button" className="btn btn-danger" disabled={busy || !oa.socialChannelId} onClick={() => onDisconnect(oa)}>Ngắt kết nối</button>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          )}
          <button type="button" className="btn btn-primary" disabled={busy} onClick={() => onConnect(null)}>
            {items.length ? 'Kết nối thêm OA' : 'Kết nối Zalo OA'}
          </button>
        </>
      )}
    </section>
  )
}
