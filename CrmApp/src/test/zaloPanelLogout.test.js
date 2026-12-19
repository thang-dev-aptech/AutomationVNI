import { beforeEach, expect, it, vi } from 'vitest'
import { renderHook, waitFor } from '@testing-library/react'
import { useAuthStore } from '../auth/authStore'
import { useZaloExtensionBridge } from '../features/zaloExtension/useZaloExtensionBridge'
import { zaloPersonalApi } from '../features/settings/api/settingsApi'
import { crmAuthApi } from '../api/crmAuthApi'
import { createExtensionBridge } from '../features/zaloExtension/extensionBridge'

vi.mock('../features/settings/api/settingsApi', () => ({ zaloPersonalApi: { revokePanelTokens: vi.fn(), permissions: vi.fn() } }))
vi.mock('../api/crmAuthApi', () => ({ crmAuthApi: { logout: vi.fn() } }))
vi.mock('../features/zaloExtension/extensionBridge', () => ({ createExtensionBridge: vi.fn(), readExtensionId: () => 'id' }))
beforeEach(() => { vi.clearAllMocks(); useAuthStore.getState().setAuth('token', { id: 'user' }) })

it('logout chờ revokePanelTokens xong rồi mới gọi crmAuthApi.logout', async () => {
  let release; zaloPersonalApi.revokePanelTokens.mockReturnValue(new Promise((resolve) => { release = resolve })); crmAuthApi.logout.mockResolvedValue()
  const pending = useAuthStore.getState().logout(); expect(crmAuthApi.logout).not.toHaveBeenCalled(); release(); await pending
  expect(crmAuthApi.logout).toHaveBeenCalledOnce()
})
it('revoke lỗi mạng: vẫn gọi crmAuthApi.logout và xoá phiên', async () => {
  zaloPersonalApi.revokePanelTokens.mockRejectedValue(new Error('network')); crmAuthApi.logout.mockResolvedValue(); await useAuthStore.getState().logout()
  expect(crmAuthApi.logout).toHaveBeenCalledOnce(); expect(useAuthStore.getState()).toMatchObject({ token: null, user: null, isAuthenticated: false })
})
it('useZaloExtensionBridge gọi clearPanel trước stop khi userId thành null', async () => {
  const bridge = { start: vi.fn(), stop: vi.fn(), clearPanel: vi.fn(), refreshHello: vi.fn() }; createExtensionBridge.mockReturnValue(bridge); zaloPersonalApi.permissions.mockResolvedValue({ canPair: false })
  const { rerender, unmount } = renderHook(({ userId }) => useZaloExtensionBridge(userId), { initialProps: { userId: 'user' } })
  await waitFor(() => expect(bridge.start).toHaveBeenCalled()); rerender({ userId: null })
  expect(bridge.clearPanel).toHaveBeenCalledOnce(); expect(bridge.stop).toHaveBeenCalledOnce()
  expect(bridge.clearPanel.mock.invocationCallOrder[0]).toBeLessThan(bridge.stop.mock.invocationCallOrder[0]); unmount()
})
