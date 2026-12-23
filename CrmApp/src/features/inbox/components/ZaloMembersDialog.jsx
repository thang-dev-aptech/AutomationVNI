import React, { useEffect, useId, useRef, useState } from 'react'
import Avatar from '../../../shared/components/Avatar'
import Button from '../../../shared/components/Button'
import { formatVietnamDateTime } from '../../../shared/utils/dateUtils'
import { inboxApi } from '../api/inboxApi'
import './ZaloMembersDialog.css'

const SEARCH_DELAY_MS = 300
const STEP = 100

const summary = (data) => {
  if (data.search) return `Tìm thấy ${data.matched} người.`
  // Chưa biết nhóm có bao nhiêu người: không được gọi số đã thấy là số thành viên.
  return `Đã thấy ${data.listed} người qua tin nhắn. Người chưa nhắn lần nào chưa có ở đây.`
}

export default function ZaloMembersDialog({ conversationId, onClose }) {
  const dialogRef = useRef(null)
  const inputRef = useRef(null)
  const titleId = useId()
  const [text, setText] = useState('')
  const [query, setQuery] = useState({ search: '', take: STEP })
  const [status, setStatus] = useState('loading')
  const [data, setData] = useState(null)

  useEffect(() => {
    const dialog = dialogRef.current
    if (!dialog.open) dialog.showModal()
    inputRef.current.focus()
  }, [])

  useEffect(() => {
    const timer = setTimeout(() => {
      const search = text.trim()
      setQuery((current) => (current.search === search ? current : { search, take: STEP }))
    }, SEARCH_DELAY_MS)
    return () => clearTimeout(timer)
  }, [text])

  useEffect(() => {
    let active = true
    async function load() {
      setStatus('loading')
      try {
        const next = await inboxApi.listZaloMembers(conversationId, { search: query.search, take: query.take })
        if (!active) return
        setData({ ...next, search: query.search })
        setStatus('ready')
      } catch {
        if (active) setStatus('error')
      }
    }
    void load()
    return () => { active = false }
  }, [conversationId, query])

  const loading = status === 'loading'
  const hasMore = data?.hasMore && data.search === query.search
  // Đang tải thì giữ danh sách cũ cho đỡ nháy; tải lỗi thì không để kết quả của lần tìm trước nằm dưới từ khoá mới.
  const showList = data?.members.length > 0 && (status !== 'error' || data.search === query.search)

  return (
    <dialog
      ref={dialogRef}
      className="crm-zalo-members"
      aria-labelledby={titleId}
      closedby="any"
      onClose={onClose}
      data-testid="zalo-members"
    >
      <div className="crm-zalo-members-head">
        <h1 id={titleId}>Thành viên nhóm</h1>
        <Button variant="secondary" size="sm" onClick={() => dialogRef.current.close()}>Đóng</Button>
      </div>
      <input
        ref={inputRef}
        type="search"
        className="crm-zalo-members-search"
        aria-label="Tìm thành viên theo tên"
        placeholder="Tìm theo tên"
        maxLength={100}
        value={text}
        onChange={(event) => setText(event.target.value)}
      />
      <p className="crm-zalo-members-note" role="status">
        {data && status !== 'error' ? `${summary(data)}${data.search ? '' : ' Chưa kể tài khoản của bạn.'}` : ''}
      </p>
      <div className="crm-zalo-members-body" aria-busy={loading}>
        {status === 'error' && (
          <div className="crm-zalo-members-empty" role="alert">
            <p>Không tải được danh sách thành viên.</p>
            <Button variant="secondary" size="sm" onClick={() => setQuery((current) => ({ ...current }))}>Thử lại</Button>
          </div>
        )}
        {loading && !data && <p className="crm-zalo-members-empty">Đang tải…</p>}
        {status === 'ready' && data.members.length === 0 && (
          <p className="crm-zalo-members-empty">{data.search ? 'Không có ai khớp tên này.' : 'Chưa có ai nhắn trong nhóm này.'}</p>
        )}
        {showList && (
          <ul>
            {data.members.map((member) => (
              <li key={member.userId}>
                <Avatar url={member.avatarUrl} name={member.displayName} size={36} className="crm-conv-avatar-image" />
                <div>
                  <strong>{member.displayName || 'Chưa rõ tên'}</strong>
                  {member.lastSeenAt && <span>Nhắn gần nhất: {formatVietnamDateTime(member.lastSeenAt)}</span>}
                </div>
              </li>
            ))}
          </ul>
        )}
        {hasMore && status !== 'error' && (
          <Button
            variant="secondary"
            size="sm"
            disabled={loading}
            onClick={() => setQuery((current) => ({ ...current, take: current.take + STEP }))}
          >
            {loading ? 'Đang tải…' : 'Xem thêm'}
          </Button>
        )}
      </div>
    </dialog>
  )
}
