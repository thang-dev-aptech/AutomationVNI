import React, {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
} from 'react'
import { createPortal } from 'react-dom'
import './SearchableSelect.css'

/**
 * SearchableSelect — thay thế trực tiếp cho <select> (cùng props, cùng <option> con).
 *
 * - Ô hiển thị là combobox có ô gõ để lọc lựa chọn (không phân biệt dấu tiếng Việt).
 * - Bên dưới vẫn giữ một <select> gốc bị ẩn mang value/onChange/name/data-testid, nên
 *   form, test và mọi handler `e.target.value` cũ chạy y nguyên: chọn một mục sẽ đặt value
 *   cho <select> gốc rồi phát sự kiện `change` thật.
 * - Danh sách render qua portal với position: fixed (không bị cắt bởi modal/khung cuộn),
 *   tự lật lên khi gần đáy màn hình.
 * - Bàn phím theo mẫu combobox của ARIA APG: ↓/↑ chuyển mục, Home/End, Enter chọn,
 *   Esc đóng và khôi phục, Tab đóng.
 */

const normalize = (text) =>
  String(text ?? '')
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .toLowerCase()
    .trim()

const textOf = (node) => {
  if (node === null || node === undefined || typeof node === 'boolean') return ''
  if (typeof node === 'string' || typeof node === 'number') return String(node)
  if (Array.isArray(node)) return node.map(textOf).join('')
  if (React.isValidElement(node)) return textOf(node.props.children)
  return ''
}

/** Duyệt children (kể cả Fragment, mảng, optgroup) để lấy danh sách <option>. */
function collectOptions(children, group = null, out = []) {
  React.Children.forEach(children, (child) => {
    if (!React.isValidElement(child)) return
    if (child.type === React.Fragment) {
      collectOptions(child.props.children, group, out)
      return
    }
    if (child.type === 'optgroup') {
      collectOptions(child.props.children, child.props.label ?? null, out)
      return
    }
    if (child.type === 'option') {
      const label = textOf(child.props.children)
      const value = child.props.value !== undefined ? String(child.props.value) : label
      out.push({
        value,
        label,
        group,
        disabled: Boolean(child.props.disabled),
        hidden: Boolean(child.props.hidden),
      })
    }
  })
  return out
}

const setNativeSelectValue = (select, value) => {
  const setter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')?.set
  if (setter) setter.call(select, value)
  else select.value = value
  select.dispatchEvent(new Event('change', { bubbles: true }))
}

const LIST_MAX_HEIGHT = 280

// Thuộc tính bố cục áp lên khung bao; phần còn lại (padding, font…) áp lên ô nhập.
const WRAPPER_STYLE_KEYS = new Set([
  'width', 'minWidth', 'maxWidth', 'flex', 'flexGrow', 'flexShrink', 'flexBasis', 'alignSelf',
  'margin', 'marginTop', 'marginRight', 'marginBottom', 'marginLeft', 'gridColumn', 'gridRow',
])

const splitStyle = (style = {}) => {
  const wrapper = {}
  const input = {}
  Object.entries(style || {}).forEach(([key, val]) => {
    if (WRAPPER_STYLE_KEYS.has(key)) wrapper[key] = val
    else input[key] = val
  })
  return { wrapper, input }
}

export const SearchableSelect = React.forwardRef(function SearchableSelect(
  {
    children,
    value,
    defaultValue,
    onChange,
    onBlur,
    onFocus,
    className = '',
    style,
    id,
    disabled = false,
    required = false,
    multiple,
    searchPlaceholder = 'Gõ để tìm…',
    'aria-label': ariaLabel,
    'aria-labelledby': ariaLabelledBy,
    'aria-describedby': ariaDescribedBy,
    'aria-invalid': ariaInvalid,
    title,
    ...nativeProps
  },
  forwardedRef,
) {
  const autoId = useId().replace(/:/g, '')
  const inputId = id || `ss-${autoId}`
  const listId = `ss-list-${autoId}`
  const selectRef = useRef(null)
  const inputRef = useRef(null)
  const listRef = useRef(null)

  const options = useMemo(() => collectOptions(children), [children])
  const isControlled = value !== undefined
  const [innerValue, setInnerValue] = useState(() =>
    String(defaultValue ?? options.find((o) => !o.hidden)?.value ?? ''),
  )
  const currentValue = isControlled ? String(value ?? '') : innerValue
  const selected = options.find((o) => o.value === currentValue) || null

  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(-1)
  const [position, setPosition] = useState(null)

  const setRefs = useCallback(
    (node) => {
      selectRef.current = node
      if (typeof forwardedRef === 'function') forwardedRef(node)
      else if (forwardedRef) forwardedRef.current = node
    },
    [forwardedRef],
  )

  const visible = useMemo(() => {
    const q = normalize(query)
    return options.filter((o) => !o.hidden && (!q || normalize(o.label).includes(q)))
  }, [options, query])

  const firstEnabled = (list, from = 0, step = 1) => {
    for (let i = from; i >= 0 && i < list.length; i += step) {
      if (!list[i].disabled) return i
    }
    return -1
  }

  const updatePosition = useCallback(() => {
    const input = inputRef.current
    if (!input) return
    const rect = input.getBoundingClientRect()
    const below = window.innerHeight - rect.bottom
    const above = rect.top
    const placeAbove = below < Math.min(LIST_MAX_HEIGHT, 200) && above > below
    setPosition({
      left: Math.max(8, Math.min(rect.left, window.innerWidth - Math.max(rect.width, 180) - 8)),
      width: Math.max(rect.width, 180),
      top: placeAbove ? undefined : rect.bottom + 4,
      bottom: placeAbove ? window.innerHeight - rect.top + 4 : undefined,
      maxHeight: Math.max(120, Math.min(LIST_MAX_HEIGHT, (placeAbove ? above : below) - 12)),
    })
  }, [])

  const openList = useCallback(() => {
    if (disabled) return
    setQuery('')
    const idx = options.filter((o) => !o.hidden).findIndex((o) => o.value === currentValue)
    setActiveIndex(idx)
    setOpen(true)
  }, [disabled, options, currentValue])

  const closeList = useCallback(() => {
    setOpen(false)
    setQuery('')
    setActiveIndex(-1)
  }, [])

  const choose = useCallback(
    (option) => {
      if (!option || option.disabled) return
      if (!isControlled) setInnerValue(option.value)
      if (selectRef.current && selectRef.current.value !== option.value) {
        setNativeSelectValue(selectRef.current, option.value)
      } else if (selectRef.current && option.value !== currentValue) {
        // value đã khớp ở DOM nhưng state React chưa cập nhật: vẫn báo change.
        selectRef.current.dispatchEvent(new Event('change', { bubbles: true }))
      }
      closeList()
    },
    [isControlled, closeList, currentValue],
  )

  useLayoutEffect(() => {
    if (!open) return undefined
    updatePosition()
    const onScroll = (event) => {
      if (listRef.current && listRef.current.contains(event.target)) return
      updatePosition()
    }
    window.addEventListener('resize', updatePosition)
    window.addEventListener('scroll', onScroll, true)
    return () => {
      window.removeEventListener('resize', updatePosition)
      window.removeEventListener('scroll', onScroll, true)
    }
  }, [open, updatePosition])

  useEffect(() => {
    if (!open) return undefined
    const onPointerDown = (event) => {
      if (inputRef.current?.contains(event.target)) return
      if (listRef.current?.contains(event.target)) return
      closeList()
    }
    document.addEventListener('pointerdown', onPointerDown)
    return () => document.removeEventListener('pointerdown', onPointerDown)
  }, [open, closeList])

  // Giữ mục đang chọn trong vùng nhìn thấy khi di chuyển bằng phím.
  useEffect(() => {
    if (!open || activeIndex < 0 || !listRef.current) return
    const node = listRef.current.querySelector(`[data-index="${activeIndex}"]`)
    node?.scrollIntoView?.({ block: 'nearest' })
  }, [open, activeIndex])

  // Bắt buộc chọn: báo lỗi trên ô nhìn thấy (select gốc bị ẩn không nhận focus được).
  useEffect(() => {
    if (!inputRef.current) return
    inputRef.current.setCustomValidity(required && currentValue === '' ? 'Vui lòng chọn một mục.' : '')
  }, [required, currentValue])

  const handleKeyDown = (event) => {
    if (disabled) return
    switch (event.key) {
      case 'ArrowDown': {
        event.preventDefault()
        if (!open) {
          openList()
          return
        }
        const next = firstEnabled(visible, activeIndex + 1, 1)
        if (next >= 0) setActiveIndex(next)
        break
      }
      case 'ArrowUp': {
        event.preventDefault()
        if (!open) {
          openList()
          return
        }
        const prev = firstEnabled(visible, activeIndex - 1, -1)
        if (prev >= 0) setActiveIndex(prev)
        break
      }
      case 'Home':
        if (open) {
          event.preventDefault()
          setActiveIndex(firstEnabled(visible, 0, 1))
        }
        break
      case 'End':
        if (open) {
          event.preventDefault()
          setActiveIndex(firstEnabled(visible, visible.length - 1, -1))
        }
        break
      case 'Enter':
        if (open) {
          event.preventDefault()
          if (activeIndex >= 0) choose(visible[activeIndex])
          else closeList()
        } else {
          event.preventDefault()
          openList()
        }
        break
      case 'Escape':
        if (open) {
          event.preventDefault()
          event.stopPropagation()
          closeList()
        }
        break
      case 'Tab':
        if (open) closeList()
        break
      default:
    }
  }

  const handleInput = (event) => {
    const text = event.target.value
    setQuery(text)
    if (!open) setOpen(true)
    const q = normalize(text)
    const list = options.filter((o) => !o.hidden && (!q || normalize(o.label).includes(q)))
    setActiveIndex(firstEnabled(list, 0, 1))
  }

  // Chọn nhiều không có dạng tìm kiếm: giữ select gốc.
  if (multiple) {
    return (
      <select
        ref={setRefs}
        multiple
        value={value}
        defaultValue={defaultValue}
        onChange={onChange}
        className={className}
        style={style}
        id={id}
        disabled={disabled}
        required={required}
        aria-label={ariaLabel}
        aria-labelledby={ariaLabelledBy}
        {...nativeProps}
      >
        {children}
      </select>
    )
  }

  const { wrapper: wrapperStyle, input: inputStyle } = splitStyle(style)
  const autoWidth = wrapperStyle.width === 'auto'
  // Ô rộng tự động: đủ chỗ cho nhãn dài nhất như <select> gốc.
  const longest = options.reduce((max, o) => Math.max(max, o.label.length), 4)

  const activeId = open && activeIndex >= 0 ? `${listId}-opt-${activeIndex}` : undefined
  const shownText = open ? query : (selected?.label ?? '')

  const listbox = open && position
    ? createPortal(
      <ul
        ref={listRef}
        id={listId}
        role="listbox"
        aria-label={ariaLabel || title || undefined}
        data-placement={position.bottom !== undefined ? 'top' : 'bottom'}
        className="crm-ss-list"
        style={{
          left: position.left,
          width: position.width,
          top: position.top,
          bottom: position.bottom,
          maxHeight: position.maxHeight,
        }}
      >
        {visible.length === 0 ? (
          <li className="crm-ss-empty" role="presentation">Không có kết quả phù hợp</li>
        ) : (
          visible.map((option, index) => {
            const showGroup = option.group && (index === 0 || visible[index - 1].group !== option.group)
            return (
              <React.Fragment key={`${option.value}-${index}`}>
                {showGroup && <li className="crm-ss-group" role="presentation">{option.group}</li>}
                <li
                  id={`${listId}-opt-${index}`}
                  data-index={index}
                  role="option"
                  aria-selected={option.value === currentValue}
                  aria-disabled={option.disabled || undefined}
                  className={[
                    'crm-ss-option',
                    index === activeIndex ? 'is-active' : '',
                    option.value === currentValue ? 'is-selected' : '',
                    option.disabled ? 'is-disabled' : '',
                  ].join(' ')}
                  onPointerDown={(event) => event.preventDefault()}
                  onPointerEnter={() => !option.disabled && setActiveIndex(index)}
                  onClick={() => choose(option)}
                >
                  <span className="crm-ss-option-label">{option.label || ' '}</span>
                  {option.value === currentValue && (
                    <svg className="crm-ss-check" viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
                      <path d="M3 8.5 6.5 12 13 4.5" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
                    </svg>
                  )}
                </li>
              </React.Fragment>
            )
          })
        )}
      </ul>,
      document.body,
    )
    : null

  return (
    <span
      className={`crm-ss ${autoWidth ? 'crm-ss--auto' : ''} ${disabled ? 'is-disabled' : ''} ${open ? 'is-open' : ''}`}
      style={wrapperStyle}
    >
      <select
        ref={setRefs}
        value={isControlled ? currentValue : undefined}
        defaultValue={isControlled ? undefined : defaultValue}
        onChange={(event) => {
          if (!isControlled) setInnerValue(event.target.value)
          onChange?.(event)
        }}
        disabled={disabled}
        hidden
        tabIndex={-1}
        {...nativeProps}
      >
        {children}
      </select>
      <input
        ref={inputRef}
        id={inputId}
        type="text"
        role="combobox"
        className={`${className} crm-ss-input`}
        style={inputStyle}
        size={autoWidth ? Math.min(longest + 1, 40) : undefined}
        value={shownText}
        placeholder={open ? (selected?.label || searchPlaceholder) : (selected ? '' : searchPlaceholder)}
        onChange={handleInput}
        onKeyDown={handleKeyDown}
        onClick={() => (open ? closeList() : openList())}
        onFocus={onFocus}
        onBlur={(event) => {
          if (listRef.current?.contains(event.relatedTarget)) return
          closeList()
          onBlur?.(event)
        }}
        disabled={disabled}
        aria-label={ariaLabel}
        aria-labelledby={ariaLabelledBy}
        aria-describedby={ariaDescribedBy}
        aria-invalid={ariaInvalid}
        aria-required={required || undefined}
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={activeId}
        autoComplete="off"
        spellCheck={false}
        title={title ?? selected?.label}
      />
      <svg className="crm-ss-chevron" viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
        <path d="M4 6l4 4 4-4" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
      {listbox}
    </span>
  )
})

export default SearchableSelect
