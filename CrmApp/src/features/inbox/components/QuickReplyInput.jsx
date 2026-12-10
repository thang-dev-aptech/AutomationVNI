import React, { useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { quickReplyApi } from '../../../api/quickReplyApi'
import Icon from '../../../shared/components/Icon'
import { expandQuickReply, normalizeQuickReplySearch, quickReplyToken } from './quickReplyText'

export default function QuickReplyInput({ value, onChange, disabled, placeholder, variables, textareaRef, onEscape }) {
  const [picker, setPicker] = useState(null)
  const [activeIndex, setActiveIndex] = useState(0)
  const [replies, setReplies] = useState(null)
  const [loadError, setLoadError] = useState(false)
  const inputRef = useRef(null)
  const caretRef = useRef(null)
  const listId = useId()
  const open = !disabled && picker !== null
  const query = normalizeQuickReplySearch(picker?.query ?? '')
  const matches = (replies ?? []).filter((reply) =>
    normalizeQuickReplySearch(reply.shortcut).includes(query) || normalizeQuickReplySearch(reply.title).includes(query))
  const selectedIndex = Math.min(activeIndex, matches.length - 1)
  const activeReply = matches[selectedIndex]
  const activeId = open && activeReply ? `${listId}-${activeReply.id}` : undefined

  useEffect(() => {
    if (!open) return
    let current = true
    quickReplyApi.list()
      .then((data) => { if (current) setReplies(data) })
      .catch(() => { if (current) setLoadError(true) })
    return () => { current = false }
  }, [open])

  useEffect(() => {
    if (activeId) document.getElementById(activeId)?.scrollIntoView?.({ block: 'nearest' })
  }, [activeId])

  useLayoutEffect(() => {
    if (caretRef.current === null) return
    inputRef.current.setSelectionRange(caretRef.current, caretRef.current)
    caretRef.current = null
  })

  function close() {
    setPicker(null)
    setReplies(null)
    setLoadError(false)
  }

  function handleChange(event) {
    const { value: text, selectionStart } = event.currentTarget
    onChange(text)
    const token = quickReplyToken(text, selectionStart)
    if (token) {
      setActiveIndex(0)
      setPicker({ kind: 'slash', query: token.query })
    } else {
      close()
    }
  }

  function handleSelection(event) {
    if (picker?.kind !== 'slash') return
    const { selectionStart, selectionEnd } = event.currentTarget
    const token = selectionStart === selectionEnd ? quickReplyToken(value, selectionStart) : null
    if (!token) {
      close()
    } else if (token.query !== picker.query) {
      setActiveIndex(0)
      setPicker({ kind: 'slash', query: token.query })
    }
  }

  function insert(reply) {
    const input = inputRef.current
    const token = picker.kind === 'slash' ? quickReplyToken(value, input.selectionStart) : null
    if (picker.kind === 'slash' && !token) {
      close()
      return
    }
    const start = token?.start ?? input.selectionStart
    const end = token?.end ?? input.selectionEnd
    const replacement = expandQuickReply(reply.content, variables)
    caretRef.current = start + replacement.length
    onChange(value.slice(0, start) + replacement + value.slice(end))
    input.focus()
    close()
  }

  function handleKeyDown(event) {
    const { key, nativeEvent } = event
    if (nativeEvent.isComposing || (key === 'Enter' && nativeEvent.keyCode === 229)) return

    if (open && key === 'Escape') {
      event.preventDefault()
      close()
      return
    }

    if (key === 'Escape' && onEscape) {
      event.preventDefault()
      onEscape()
      return
    }

    if (open && (key === 'ArrowDown' || key === 'ArrowUp')) {
      event.preventDefault()
      if (matches.length) {
        const offset = key === 'ArrowDown' ? 1 : -1
        setActiveIndex((selectedIndex + offset + matches.length) % matches.length)
      }
      return
    }

    if (key !== 'Enter' || event.shiftKey) return
    event.preventDefault()
    if (event.repeat) return
    if (open) {
      if (activeReply) insert(activeReply)
    } else {
      event.currentTarget.form.requestSubmit()
    }
  }

  function toggle() {
    if (open) {
      close()
    } else {
      setActiveIndex(0)
      setPicker({ kind: 'button' })
    }
    inputRef.current.focus()
  }

  return (
    <div className="crm-quick-reply-input" onBlur={(event) => {
      if (!event.currentTarget.contains(event.relatedTarget)) close()
    }}>
      <textarea
        ref={(element) => { inputRef.current = element; if (textareaRef) textareaRef.current = element }}
        rows={1}
        className="crm-chat-input"
        placeholder={placeholder}
        aria-label="Nội dung phản hồi"
        aria-autocomplete="list"
        aria-controls={open ? listId : undefined}
        aria-activedescendant={activeId}
        value={value}
        onChange={handleChange}
        onSelect={handleSelection}
        onKeyDown={handleKeyDown}
        disabled={disabled}
        data-testid="reply-input"
      />
      <button
        type="button"
        className="crm-quick-reply-toggle"
        aria-label="Tin nhắn nhanh"
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={open ? listId : undefined}
        title="Tin nhắn nhanh"
        disabled={disabled}
        onClick={toggle}
      >
        <Icon name="file-text" size={18} />
      </button>
      {open && (
        <div className="crm-quick-reply-picker">
          {!matches.length && (
            <p role={loadError ? 'alert' : replies ? 'status' : undefined}>
              {loadError ? 'Không thể tải tin nhắn nhanh.' : replies ? 'Không có mẫu phù hợp.' : 'Đang tải tin nhắn nhanh…'}
            </p>
          )}
          <ul id={listId} role="listbox" aria-label="Mẫu tin nhắn nhanh">
            {matches.map((reply) => (
              <li key={reply.id} role="presentation">
                <button
                  type="button"
                  role="option"
                  id={`${listId}-${reply.id}`}
                  tabIndex={-1}
                  aria-selected={reply === activeReply}
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => insert(reply)}
                >
                  <strong>{reply.title}</strong> <code>/{reply.shortcut}</code>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}
