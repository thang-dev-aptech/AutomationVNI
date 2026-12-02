import { useEffect, useState } from 'react'

/** Map ?kind=message|comment → CrmInbox kind 1|2; khác/không có → null. */
export function kindFromSearchParams(searchParams) {
  const raw = searchParams?.get?.('kind')
  if (raw === 'message') return 1
  if (raw === 'comment') return 2
  return null
}

export function isNarrowInbox() {
  if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return false
  return window.matchMedia('(max-width: 900px)').matches
}

export function useNarrowInbox() {
  const [narrow, setNarrow] = useState(isNarrowInbox)
  useEffect(() => {
    if (typeof window.matchMedia !== 'function') return undefined
    const mq = window.matchMedia('(max-width: 900px)')
    const apply = () => setNarrow(mq.matches)
    apply()
    mq.addEventListener?.('change', apply)
    return () => mq.removeEventListener?.('change', apply)
  }, [])
  return narrow
}

export function getInitialCustomerPanelOpen() {
  try {
    const saved = localStorage.getItem('crm_customer_panel_open')
    if (saved !== null) {
      return saved === 'true'
    }
  } catch {
    // ignore
  }
  if (typeof window !== 'undefined' && window.innerWidth && window.innerWidth < 1280 && window.innerWidth !== 1024) {
    return false
  }
  return true
}
