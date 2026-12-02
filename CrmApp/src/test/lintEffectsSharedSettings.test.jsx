import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { ConfirmDialog } from '../shared/components/ConfirmDialog'
import { AutoAssignSettings } from '../features/settings/components/AutoAssignSettings'
import { TagsSettings } from '../features/settings/components/TagsSettings'
import { autoAssignApi, tagApi, usersApi } from '../features/settings/api/settingsApi'

describe('LINT-CRM-01 t7 — effect ConfirmDialog và Cài đặt', () => {
  let errorSpy

  beforeEach(() => {
    vi.restoreAllMocks()
    errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
  })

  afterEach(() => {
    errorSpy.mockRestore()
    vi.restoreAllMocks()
  })

  it('ConfirmDialog focus nút Huỷ, requireText khoá xác nhận, Huỷ không gọi onConfirm', async () => {
    const onConfirm = vi.fn()
    const onCancel = vi.fn()

    const { rerender } = render(
      <ConfirmDialog title="Ẩn khách" confirmLabel="Xác nhận" onConfirm={onConfirm} onCancel={onCancel}>
        <p>Nội dung</p>
      </ConfirmDialog>,
    )

    const cancel = screen.getByRole('button', { name: 'Huỷ' })
    await waitFor(() => expect(document.activeElement).toBe(cancel))
    fireEvent.click(cancel)
    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onConfirm).not.toHaveBeenCalled()

    rerender(
      <ConfirmDialog
        title="Xoá hẳn"
        confirmLabel="Xoá hẳn"
        requireText="Nguyễn Văn A"
        onConfirm={onConfirm}
        onCancel={onCancel}
      >
        <p>Gõ tên</p>
      </ConfirmDialog>,
    )

    const confirm = screen.getByRole('button', { name: 'Xoá hẳn' })
    expect(confirm).toBeDisabled()
    fireEvent.change(screen.getByLabelText('Nhập để xác nhận'), { target: { value: 'sai' } })
    expect(confirm).toBeDisabled()
    fireEvent.change(screen.getByLabelText('Nhập để xác nhận'), { target: { value: 'Nguyễn Văn A' } })
    expect(confirm).toBeEnabled()
    fireEvent.click(screen.getByRole('button', { name: 'Huỷ' }))
    expect(onConfirm).not.toHaveBeenCalled()
    expect(onCancel).toHaveBeenCalledTimes(2)
    expect(errorSpy).not.toHaveBeenCalled()
  })

  it('hai màn Cài đặt tải đúng một lần khi mount và hiện dữ liệu', async () => {
    const settings = vi.spyOn(autoAssignApi, 'get').mockResolvedValue({
      isEnabled: true,
      assigneeUserIds: ['u-1'],
      nextIndex: 0,
    })
    const users = vi.spyOn(usersApi, 'list').mockResolvedValue([
      { id: 'u-1', displayName: 'Nguyễn Sale', userName: 'sale' },
    ])
    const tags = vi.spyOn(tagApi, 'list').mockResolvedValue([
      { id: 'tag-1', name: 'Học phí', color: '#DC2626' },
    ])

    render(
      <>
        <AutoAssignSettings canManage />
        <TagsSettings canManage />
      </>,
    )

    expect(await screen.findByText('Nguyễn Sale')).toBeInTheDocument()
    expect(await screen.findByText('Học phí')).toBeInTheDocument()
    expect(screen.getByTestId('toggle-auto-assign')).toBeChecked()
    expect(settings).toHaveBeenCalledTimes(1)
    expect(users).toHaveBeenCalledTimes(1)
    expect(tags).toHaveBeenCalledTimes(1)
    expect(errorSpy).not.toHaveBeenCalled()
  })
})
