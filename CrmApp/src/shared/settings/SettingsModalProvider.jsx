import React, { useCallback, useState } from 'react'
import { SettingsModalContext } from './settingsModalContext'

export function SettingsModalProvider({ children }) {
  const [isOpen, setIsOpen] = useState(false)
  const [activeTab, setActiveTab] = useState('profile')
  const [isDirty, setIsDirty] = useState(false)
  const [confirmClose, setConfirmClose] = useState(false)
  const [returnFocus, setReturnFocus] = useState(null)

  const openSettings = useCallback((tab = 'profile') => {
    const allowed = ['profile', 'tags', 'routing', 'quick-replies', 'zalo-personal']
    setReturnFocus(document.activeElement instanceof HTMLElement ? document.activeElement : null)
    setActiveTab(allowed.includes(tab) ? tab : 'profile')
    setConfirmClose(false)
    setIsOpen(true)
  }, [])

  const requestClose = useCallback(() => {
    if (isDirty) {
      setConfirmClose(true)
      return
    }
    setIsOpen(false)
  }, [isDirty])

  const closeAnyway = useCallback(() => {
    setConfirmClose(false)
    setIsOpen(false)
    setIsDirty(false)
  }, [])

  return (
    <SettingsModalContext.Provider value={{
      isOpen, activeTab, setActiveTab, isDirty, setIsDirty,
      confirmClose, setConfirmClose, returnFocus, setReturnFocus,
      openSettings, requestClose, closeAnyway,
    }}>
      {children}
    </SettingsModalContext.Provider>
  )
}
