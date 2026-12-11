import React, { useEffect, useLayoutEffect, useRef, useState } from 'react'
import Button from './Button'

const FOCUSABLE = 'button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'

export const ConfirmDialog = ({
  title,
  children,
  confirmLabel = 'Xác nhận',
  cancelLabel = 'Huỷ',
  variant = 'primary',
  requireText,
  onConfirm,
  onCancel,
}) => {
  const cancelRef = useRef(null)
  const dialogRef = useRef(null)
  const onCancelRef = useRef(onCancel)
  const onConfirmRef = useRef(onConfirm)
  const [typed, setTyped] = useState('')

  useLayoutEffect(() => {
    onCancelRef.current = onCancel
    onConfirmRef.current = onConfirm
  })

  useEffect(() => {
    const previous = document.activeElement
    cancelRef.current?.focus()
    const onKey = (event) => {
      if (event.key === 'Escape') {
        event.stopPropagation()
        onCancelRef.current?.()
      } else if (event.key === 'Tab' && dialogRef.current) {
        // Giữ Tab / Shift+Tab trong hộp xác nhận (kể cả khi mở chồng trên cửa sổ Cài đặt).
        const dialog = dialogRef.current
        const focusable = [...dialog.querySelectorAll(FOCUSABLE)]
        if (!focusable.length) {
          event.preventDefault()
          dialog.focus()
          return
        }
        const first = focusable[0]
        const last = focusable[focusable.length - 1]
        const active = document.activeElement
        const inside = dialog.contains(active) && active !== dialog
        if (event.shiftKey && (!inside || active === first)) {
          event.preventDefault()
          last.focus()
        } else if (!event.shiftKey && (!inside || active === last)) {
          event.preventDefault()
          first.focus()
        }
      }
    }
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('keydown', onKey)
      if (previous instanceof HTMLElement) previous.focus()
    }
  }, [])

  const expected = (requireText ?? '').trim()
  const canConfirm = !requireText || typed.trim() === expected

  return (
    <div
      className="crm-confirm-backdrop"
      data-testid="confirm-backdrop"
      onClick={() => onCancelRef.current?.()}
      style={{
        position: 'fixed',
        inset: 0,
        background: 'rgba(16, 24, 40, 0.45)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        zIndex: document.querySelector('[data-settings-dialog]') ? 700 : 80,
        padding: 16,
      }}
    >
      <div
        ref={dialogRef}
        role="dialog"
        aria-modal="true"
        tabIndex={-1}
        aria-labelledby="crm-confirm-title"
        onClick={(event) => event.stopPropagation()}
        style={{
          background: '#fff',
          borderRadius: 12,
          padding: 20,
          width: 'min(440px, 100%)',
          boxShadow: '0 16px 40px rgba(16, 24, 40, 0.18)',
        }}
      >
        <h2 id="crm-confirm-title" style={{ margin: '0 0 8px', color: 'var(--crm-text)' }}>
          {title}
        </h2>
        <div style={{ color: 'var(--crm-text-secondary, #344054)', marginBottom: 12 }}>{children}</div>
        {requireText ? (
          <label style={{ display: 'block', marginBottom: 12, fontSize: 13 }}>
            Gõ "{expected}" để xác nhận
            <input
              aria-label="Nhập để xác nhận"
              value={typed}
              onChange={(event) => setTyped(event.target.value)}
              style={{ display: 'block', width: '100%', marginTop: 6, padding: '8px 10px' }}
            />
          </label>
        ) : null}
        <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
          <Button ref={cancelRef} type="button" variant="secondary" onClick={() => onCancelRef.current?.()}>
            {cancelLabel}
          </Button>
          <Button
            type="button"
            variant={variant === 'danger' ? 'danger' : 'primary'}
            disabled={!canConfirm}
            onClick={() => {
              if (!canConfirm) return
              onConfirmRef.current?.()
            }}
          >
            {confirmLabel}
          </Button>
        </div>
      </div>
    </div>
  )
}

export default ConfirmDialog
