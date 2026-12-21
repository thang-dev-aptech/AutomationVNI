import { useEffect, useRef } from 'react'
import { zaloPersonalApi } from '../settings/api/settingsApi'
import { createExtensionBridge, readExtensionId } from './extensionBridge'
import { useZaloExtensionStore } from './zaloExtensionStore'

/** Gắn một lần ở CrmLayout sau khi đăng nhập. Máy chủ tắt Zalo cá nhân (404) thì không nối. */
export function useZaloExtensionBridge(userId) {
  const permissions = useZaloExtensionStore((state) => state.permissions)
  const bridgeRef = useRef(null)
  const canPairRef = useRef(false)

  useEffect(() => {
    if (!userId) return undefined
    let alive = true
    const { setStatus, setPermissions, pushEvent } = useZaloExtensionStore.getState()
    zaloPersonalApi.permissions()
      .then((value) => {
        if (!alive) return
        setPermissions(value)
        canPairRef.current = Boolean(value?.canPair)
        const bridge = createExtensionBridge({
          extensionId: readExtensionId(),
          runtime: window.chrome?.runtime,
          chromeBrowser: Boolean(window.chrome),
          getCanPair: () => canPairRef.current,
          requestPanelGrant: (challenge) => zaloPersonalApi.createPanelGrant(challenge),
          requestPairToken: (challenge) => zaloPersonalApi.createPairToken(challenge),
          onStatus: setStatus,
          onEvent: pushEvent,
        })
        bridgeRef.current = bridge
        bridge.start()
      })
      .catch(() => { if (alive) setPermissions(null) })
    return () => {
      alive = false
      bridgeRef.current?.clearPanel()
      bridgeRef.current?.stop()
      bridgeRef.current = null
      useZaloExtensionStore.getState().reset()
    }
  }, [userId])

  useEffect(() => {
    canPairRef.current = Boolean(permissions?.canPair)
    bridgeRef.current?.refreshHello()
  }, [permissions])
}
