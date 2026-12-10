import React, { useEffect, useRef, useState } from 'react'
import { quickReplyApi } from '../../../api/quickReplyApi'
import Button from '../../../shared/components/Button'

const emptyDraft = { title: '', shortcut: '', content: '' }

export default function QuickReplySettings({ canManage, onDirtyChange }) {
  const [replies, setReplies] = useState([])
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [draft, setDraft] = useState(null)
  const draftBaseline = useRef(null)

  useEffect(() => {
    const baseline = draftBaseline.current
    const dirty = Boolean(draft && baseline && ['title', 'shortcut', 'content'].some((key) => draft[key] !== baseline[key]))
    onDirtyChange?.(dirty)
  }, [draft, onDirtyChange])

  useEffect(() => {
    let active = true
    quickReplyApi.list()
      .then((data) => { if (active) setReplies(data) })
      .catch(() => { if (active) setError('Không thể tải danh sách tin nhắn nhanh.') })
      .finally(() => { if (active) setLoading(false) })
    return () => { active = false }
  }, [])

  async function write(action, onSaved) {
    if (!canManage || busy) return
    setBusy(true)
    setError('')
    try {
      await action()
      onSaved?.()
      setReplies(await quickReplyApi.list())
    } catch (err) {
      setError(err?.response?.data?.message || 'Không thể cập nhật danh sách tin nhắn nhanh.')
    } finally {
      setBusy(false)
    }
  }

  function save(event) {
    event.preventDefault()
    const { id, title, shortcut, content } = draft
    const request = { title, shortcut, content }
    void write(() => id ? quickReplyApi.update(id, request) : quickReplyApi.create(request), () => {
      draftBaseline.current = null
      setDraft(null)
      onDirtyChange?.(false)
    })
  }

  function remove(reply) {
    if (!window.confirm(`Xoá mẫu “${reply.title}”?`)) return
    void write(() => quickReplyApi.delete(reply.id), () => {
      if (draft?.id === reply.id) setDraft(null)
    })
  }

  function move(index, offset) {
    const ids = replies.map((reply) => reply.id)
    const next = index + offset
    ids[index] = ids[next]
    ids[next] = replies[index].id
    void write(() => quickReplyApi.reorder(ids))
  }

  return (
    <section className="crm-quick-reply-settings" aria-label="Tin nhắn nhanh">
      <div className="crm-quick-reply-settings-header">
        <h3>Tin nhắn nhanh</h3>
        {canManage && (
          <Button type="button" size="sm" disabled={busy || loading || Boolean(draft)} onClick={() => {
            draftBaseline.current = emptyDraft
            setDraft(emptyDraft)
          }}>
            Thêm mẫu
          </Button>
        )}
      </div>
      {error && <p role="alert">{error}</p>}
      {canManage && draft && (
        <form className="crm-quick-reply-form" onSubmit={save}>
          <label>
            Tiêu đề
            <input className="crm-form-input" required maxLength={100} value={draft.title}
              onChange={(event) => setDraft({ ...draft, title: event.target.value })} />
          </label>
          <label>
            Phím tắt
            <input className="crm-form-input" required maxLength={30} pattern="[a-zA-Z0-9_\\-]+"
              aria-describedby="quick-reply-shortcut-hint" value={draft.shortcut}
              onChange={(event) => setDraft({ ...draft, shortcut: event.target.value })} />
          </label>
          <small id="quick-reply-shortcut-hint">Chữ cái A–Z, chữ số, dấu gạch ngang và dấu gạch dưới.</small>
          <label>
            Nội dung
            <textarea className="crm-form-input" required maxLength={2000} rows={4}
              aria-describedby="quick-reply-content-hint" value={draft.content}
              onChange={(event) => setDraft({ ...draft, content: event.target.value })} />
          </label>
          <small id="quick-reply-content-hint">
            Biến hỗ trợ <code>{'{ten_khach}'}</code>, <code>{'{ten_nhan_vien}'}</code>, <code>{'{ten_trang}'}</code>.
          </small>
          <div className="crm-quick-reply-actions">
            <Button type="submit" size="sm" disabled={busy || !draft.title.trim() || !draft.content.trim()}>Lưu mẫu</Button>
            <Button type="button" size="sm" variant="secondary" disabled={busy} onClick={() => setDraft(null)}>Hủy</Button>
          </div>
        </form>
      )}
      {loading && <p>Đang tải tin nhắn nhanh…</p>}
      {!loading && !error && replies.length === 0 && <p>Chưa có mẫu tin nhắn nhanh.</p>}
      {replies.length > 0 && (
        <ul className="crm-quick-reply-settings-list">
          {replies.map((reply, index) => (
            <li key={reply.id}>
              <div className="crm-quick-reply-settings-header">
                <div><strong>{reply.title}</strong> <code>/{reply.shortcut}</code></div>
                {canManage && (
                  <div className="crm-quick-reply-actions">
                    <Button type="button" size="sm" variant="secondary" disabled={busy || index === 0}
                      aria-label={`Đưa ${reply.title} lên`} onClick={() => move(index, -1)}>↑</Button>
                    <Button type="button" size="sm" variant="secondary" disabled={busy || index === replies.length - 1}
                      aria-label={`Đưa ${reply.title} xuống`} onClick={() => move(index, 1)}>↓</Button>
                    <Button type="button" size="sm" variant="secondary" disabled={busy || Boolean(draft)}
                      aria-label={`Sửa ${reply.title}`} onClick={() => {
                        draftBaseline.current = reply
                        setDraft(reply)
                      }}>Sửa</Button>
                    <Button type="button" size="sm" variant="secondary" disabled={busy}
                      aria-label={`Xoá ${reply.title}`} onClick={() => remove(reply)}>Xoá</Button>
                  </div>
                )}
              </div>
              <details>
                <summary>Xem trước</summary>
                <p className="crm-quick-reply-preview">{reply.content}</p>
              </details>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
