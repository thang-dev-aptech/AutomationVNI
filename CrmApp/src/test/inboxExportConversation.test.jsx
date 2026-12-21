import React from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { inboxApi } from '../features/inbox/api/inboxApi'
import crmApi from '../api/crmApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { useAuthStore } from '../auth/authStore'

beforeEach(() => {
  vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
  vi.spyOn(opportunityApi, 'byConversation').mockResolvedValue(null)
})
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals() })
const show = (role, kind = 1) => {
  useAuthStore.getState().setAuth('t', { id: 'u', roles: role ? [role] : [] })
  return render(<MemoryRouter><InboxDetail item={{ id: 'one', kind, displayName: 'Lan' }} detail={{ conversation: { id: 'one', messages: [] } }} /></MemoryRouter>)
}
it('ẩn nút với người không có vai trò và bình luận', () => {
  const { unmount } = show(null)
  expect(screen.queryByRole('button', { name: 'Xuất' })).toBeNull()
  unmount()
  show('Reviewer', 2)
  expect(screen.queryByRole('button', { name: 'Xuất' })).toBeNull()
})
it('Reviewer tải TXT với tên server', async () => {
  const api = vi.spyOn(inboxApi, 'exportMessage').mockResolvedValue({ blob: new Blob(['x']), fileName: 'hoi-thoai-abcd1234-20261219.txt' })
  vi.stubGlobal('URL', { createObjectURL: vi.fn(() => 'blob:test'), revokeObjectURL: vi.fn() })
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function () { expect(this.download).toBe('hoi-thoai-abcd1234-20261219.txt') })
  show('Reviewer')
  fireEvent.click(screen.getByRole('button', { name: 'Xuất' }))
  fireEvent.click(screen.getByRole('menuitem', { name: 'TXT' }))
  await waitFor(() => expect(click).toHaveBeenCalled())
  expect(api).toHaveBeenCalledWith('one', 'txt')
})
it('ưu tiên filename* trong header', async () => {
  vi.spyOn(crmApi, 'get').mockResolvedValue({ data: new Blob(), headers: { 'content-disposition': "attachment; filename=a.txt; filename*=UTF-8''b%20c.txt" } })
  expect((await inboxApi.exportMessage('one', 'txt')).fileName).toBe('b c.txt')
})
