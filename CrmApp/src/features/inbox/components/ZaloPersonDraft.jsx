import React from 'react'
import Avatar from '../../../shared/components/Avatar'
import ZaloPersonalComposer from './ZaloPersonalComposer'
import { draftKey } from './useZaloPersonalSend'
import { NO_NAME } from './zaloPersonalSendText'

/** Khung chat trống của một người bạn chưa có hội thoại. Mở ra không ghi gì; gửi tin đầu tiên mới có hội thoại. */
export default function ZaloPersonDraft({ person, onBack, onConversation, onLinked, variables, narrow, notice }) {
  const name = person.name || NO_NAME

  return (
    <div className="crm-chat-pane" data-testid="zalo-person-draft">
      <div className="crm-chat-header crm-zalo-person__header">
        <button type="button" onClick={onBack} className="crm-back-to-list" aria-label="Quay lại danh sách">
          {narrow ? '←' : '← Danh sách'}
        </button>
        <Avatar url={person.avatarUrl} name={name} size={36} className="crm-conv-avatar-image" />
        <div className="crm-zalo-person__text">
          <h3 className="crm-zalo-person__name">{name}</h3>
          <span className="crm-zalo-person__account">{person.accountName}</span>
        </div>
      </div>
      <div className="crm-chat-messages">
        <p className="crm-zalo-person__empty">Chưa có tin nhắn nào</p>
      </div>
      <div className="crm-chat-footer">
        {notice}
        <ZaloPersonalComposer
          key={draftKey(null, person.personId)}
          personId={person.personId}
          onConversation={onConversation}
          onLinked={onLinked}
          accountName={person.accountName}
          variables={variables}
          narrow={narrow}
          guide={<div className="crm-zalo-reply-notice" data-tone="info">Đang kiểm tra trạng thái gửi từ CRM…</div>}
        />
      </div>
    </div>
  )
}
