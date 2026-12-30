import React, { useEffect, useState } from 'react'
import Avatar from '../../../shared/components/Avatar'
import Button from '../../../shared/components/Button'
import campaignApi from '../api/campaignApi'
import { GROUPS_ONLY, errorText } from '../campaignText'

const WAYS = [
  { key: 'groupIds', label: 'Nhóm chat' },
  { key: 'tagIds', label: 'Theo thẻ' },
  { key: 'directIds', label: 'Chọn từng người' },
]

const toggle = (list, id) => (list.includes(id) ? list.filter((other) => other !== id) : [...list, id])

/** Danh sách có ô tìm theo tên. Tên tìm đi trong thân POST, không lên URL. */
function ConversationList({ channelId, groups, selected, onChange }) {
  const [query, setQuery] = useState('')
  const [applied, setApplied] = useState('')
  const [result, setResult] = useState({ rows: null, error: '' })

  useEffect(() => {
    let live = true
    campaignApi.recipients(channelId, groups, applied)
      .then((rows) => { if (live) setResult({ rows, error: '' }) })
      .catch((failure) => { if (live) setResult({ rows: [], error: errorText(failure) }) })
    return () => { live = false }
  }, [channelId, groups, applied])

  const { rows, error } = result
  const label = groups ? 'Tìm nhóm theo tên' : 'Tìm người theo tên'
  return (
    <div className="crm-campaign-picker">
      <div className="crm-campaign-search">
        <input
          type="search"
          aria-label={label}
          placeholder={label}
          value={query}
          onChange={(event) => setQuery(event.target.value)}
          onKeyDown={(event) => {
            if (event.key !== 'Enter') return
            event.preventDefault() // Enter ở ô tìm không được gửi cả biểu mẫu.
            setApplied(query.trim())
          }}
        />
        <Button type="button" variant="secondary" size="sm" onClick={() => setApplied(query.trim())}>Tìm</Button>
        {groups && rows?.length > 0 && (
          <Button type="button" variant="ghost" size="sm"
            onClick={() => onChange([...new Set([...selected, ...rows.map((row) => row.conversationId)])])}>
            Chọn tất cả
          </Button>
        )}
      </div>
      {error && <p className="crm-campaign-alert" role="alert">{error}</p>}
      {!rows && <p role="status">Đang tải…</p>}
      {rows && rows.length === 0 && !error && <p>Không có kết quả.</p>}
      {rows && rows.length > 0 && (
        <ul className="crm-campaign-choices">
          {rows.map((row) => (
            <li key={row.conversationId}>
              <label>
                <input type="checkbox" checked={selected.includes(row.conversationId)}
                  onChange={() => onChange(toggle(selected, row.conversationId))} />
                <Avatar url={row.avatarUrl} name={row.name} size={28} className="crm-campaign-avatar" />
                <span>{row.name || 'Chưa có tên'}</span>
              </label>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

function TagList({ channelId, selected, onChange }) {
  const [result, setResult] = useState({ tags: null, error: '' })
  useEffect(() => {
    let live = true
    campaignApi.tags(channelId)
      .then((tags) => { if (live) setResult({ tags, error: '' }) })
      .catch((failure) => { if (live) setResult({ tags: [], error: errorText(failure) }) })
    return () => { live = false }
  }, [channelId])

  const { tags, error } = result
  if (error) return <p className="crm-campaign-alert" role="alert">{error}</p>
  if (!tags) return <p role="status">Đang tải…</p>
  if (tags.length === 0) return <p>Chưa có thẻ nào.</p>
  return (
    <ul className="crm-campaign-choices">
      {tags.map((tag) => (
        <li key={tag.id}>
          <label>
            <input type="checkbox" checked={selected.includes(tag.id)} onChange={() => onChange(toggle(selected, tag.id))} />
            <span>{tag.name} ({tag.count})</span>
          </label>
        </li>
      ))}
    </ul>
  )
}

/** `value` = { groupIds, tagIds, directIds }. Mức `Groups` chỉ cho chọn nhóm. */
export default function RecipientPicker({ channelId, groupsOnly, value, onChange }) {
  const [way, setWay] = useState('groupIds')
  const set = (key) => (ids) => onChange({ ...value, [key]: ids })

  return (
    <fieldset className="crm-campaign-recipients">
      <legend>Gửi tới</legend>
      <div className="crm-campaign-ways">
        {WAYS.map(({ key, label }) => (
          <label key={key}>
            <input type="radio" name="crm-campaign-way" checked={way === key}
              disabled={groupsOnly && key !== 'groupIds'} onChange={() => setWay(key)} />
            {label} {value[key].length}
          </label>
        ))}
      </div>
      {groupsOnly && <p className="crm-campaign-hint">{GROUPS_ONLY}</p>}
      {way === 'groupIds' && <ConversationList key={`g-${channelId}`} channelId={channelId} groups selected={value.groupIds} onChange={set('groupIds')} />}
      {way === 'tagIds' && <TagList key={`t-${channelId}`} channelId={channelId} selected={value.tagIds} onChange={set('tagIds')} />}
      {way === 'directIds' && <ConversationList key={`d-${channelId}`} channelId={channelId} groups={false} selected={value.directIds} onChange={set('directIds')} />}
    </fieldset>
  )
}
