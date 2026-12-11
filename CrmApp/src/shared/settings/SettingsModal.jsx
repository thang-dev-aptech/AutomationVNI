import React, { useEffect, useLayoutEffect, useRef } from 'react'
import { createPortal } from 'react-dom'
import Icon from '../components/Icon'
import Button from '../components/Button'
import ConfirmDialog from '../components/ConfirmDialog'
import SettingsFeature from '../../features/settings/SettingsFeature'
import { useSettingsModal } from './useSettingsModal'
import './SettingsModal.css'

const FOCUSABLE = 'button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), summary, [tabindex]:not([tabindex="-1"])'

export default function SettingsModal() {
  const {
    isOpen, activeTab, setActiveTab, confirmClose, setConfirmClose,
    returnFocus, setReturnFocus, requestClose, closeAnyway, setIsDirty,
  } = useSettingsModal()
  const dialogRef = useRef(null)
  const requestCloseRef = useRef(requestClose)
  const returnFocusRef = useRef(returnFocus)
  const setReturnFocusRef = useRef(setReturnFocus)
  useLayoutEffect(() => {
    requestCloseRef.current = requestClose
    returnFocusRef.current = returnFocus
    setReturnFocusRef.current = setReturnFocus
  }, [requestClose, returnFocus, setReturnFocus])

  useLayoutEffect(() => {
    if (!isOpen) return undefined
    const previousOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    const dialog = dialogRef.current
    const previousFocus = returnFocusRef.current || (document.activeElement instanceof HTMLElement ? document.activeElement : null)
    requestAnimationFrame(() => dialog?.focus())

    const onKeyDown = (event) => {
      if (document.querySelector('.crm-confirm-backdrop')) return
      if (event.key === 'Escape') {
        event.stopPropagation()
        requestCloseRef.current()
      } else if (event.key === 'Tab' && dialog) {
        const focusable = [...dialog.querySelectorAll(FOCUSABLE)].filter((item) => item.getClientRects().length > 0)
        if (!focusable.length) {
          event.preventDefault()
          dialog.focus()
          return
        }
        const first = focusable[0]
        const last = focusable[focusable.length - 1]
        if (event.shiftKey && (document.activeElement === first || document.activeElement === dialog)) {
          event.preventDefault()
          last.focus()
        } else if (!event.shiftKey && document.activeElement === last) {
          event.preventDefault()
          first.focus()
        }
      }
    }
    document.addEventListener('keydown', onKeyDown)
    return () => {
      document.removeEventListener('keydown', onKeyDown)
      document.body.style.overflow = previousOverflow
      requestAnimationFrame(() => {
        if (previousFocus?.isConnected) previousFocus.focus()
        else if (returnFocusRef.current?.isConnected) returnFocusRef.current.focus()
      })
      setReturnFocusRef.current(null)
    }
  }, [isOpen])

  useEffect(() => {
    if (!isOpen) setIsDirty(false)
  }, [isOpen, setIsDirty])

  if (!isOpen) return null

  return createPortal(
    <div className="crm-settings-modal-backdrop" onMouseDown={(event) => {
      if (event.target === event.currentTarget) requestCloseRef.current()
    }}>
      <section
        ref={dialogRef}
        className="crm-settings-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="crm-settings-modal-title"
        tabIndex={-1}
        data-settings-dialog="true"
        onMouseDown={(event) => event.stopPropagation()}
      >
        <header className="crm-settings-modal-header">
          <div>
            <h2 id="crm-settings-modal-title">Cài đặt hệ thống</h2>
            <p>Quản trị tài khoản, cấu hình thẻ phân loại và quy tắc phân chia hội thoại</p>
          </div>
          <Button type="button" variant="ghost" size="sm" aria-label="Đóng cài đặt" title="Đóng"
            onClick={() => requestCloseRef.current()} data-testid="close-settings-modal" icon={<Icon name="close" size={18} />} />
        </header>
        <div className="crm-settings-modal-body">
          <SettingsFeature activeTab={activeTab} onTabChange={setActiveTab} onDirtyChange={setIsDirty} />
        </div>
      </section>
      {confirmClose && (
        <ConfirmDialog title="Bỏ thay đổi chưa lưu?" variant="danger" confirmLabel="Bỏ thay đổi"
          onCancel={() => setConfirmClose(false)} onConfirm={closeAnyway}>
          <p>Đang có thay đổi cài đặt chưa được lưu. Đóng cửa sổ sẽ bỏ các thay đổi này.</p>
        </ConfirmDialog>
      )}
    </div>,
    document.body,
  )
}
