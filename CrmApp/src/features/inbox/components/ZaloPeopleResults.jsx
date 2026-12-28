import React from 'react'
import Avatar from '../../../shared/components/Avatar'
import { NO_NAME } from './zaloPersonalSendText'

/** Bạn bè Zalo khớp từ khoá, dưới danh sách hội thoại. */
export default function ZaloPeopleResults({ items, more, error, shownConversationIds, selectedPersonId, onSelect }) {
  const rows = items.filter((item) => !item.conversationId || !shownConversationIds.has(item.conversationId))
  if (!rows.length && !more && !error) return null

  return (
    <section className="crm-zalo-people" aria-labelledby="crm-zalo-people-title">
      <h3 id="crm-zalo-people-title" className="crm-zalo-people__title">Bạn bè Zalo</h3>
      {error && <p className="crm-zalo-people__note" role="alert">Chưa tìm được bạn bè Zalo</p>}
      {rows.length > 0 && (
        <ul className="crm-zalo-people__list">
          {rows.map((item) => (
            <li key={item.personId}>
              <button
                type="button"
                className="crm-zalo-people__row"
                aria-current={item.personId === selectedPersonId ? 'true' : undefined}
                onClick={() => onSelect(item)}
              >
                <Avatar url={item.avatarUrl} name={item.name} size={36} className="crm-conv-avatar-image" />
                <span className="crm-zalo-people__text">
                  <span className="crm-zalo-people__name">{item.name || NO_NAME}</span>{' '}
                  <span className="crm-zalo-people__meta">{item.accountName}</span>{' '}
                  {item.conversationId && <span className="crm-zalo-people__meta">Đã có hội thoại</span>}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {more && <p className="crm-zalo-people__note">Gõ thêm để thu hẹp</p>}
    </section>
  )
}
