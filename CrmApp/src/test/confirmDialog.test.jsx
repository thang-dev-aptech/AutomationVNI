import React from 'react'
import { describe, it, expect, vi } from 'vitest'
import { render, screen, fireEvent } from '@testing-library/react'
import ConfirmDialog from '../shared/components/ConfirmDialog'

describe('CRM-UX-01 ConfirmDialog', () => {
  it('Esc hoặc Huỷ gọi onCancel và không gọi onConfirm', () => {
    const onConfirm = vi.fn()
    const onCancel = vi.fn()
    const { unmount } = render(
      <ConfirmDialog title="Ẩn" onConfirm={onConfirm} onCancel={onCancel}>
        Nội dung
      </ConfirmDialog>,
    )
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onConfirm).not.toHaveBeenCalled()
    unmount()

    render(
      <ConfirmDialog title="Ẩn" onConfirm={onConfirm} onCancel={onCancel}>
        Nội dung
      </ConfirmDialog>,
    )
    fireEvent.click(screen.getByRole('button', { name: 'Huỷ' }))
    expect(onCancel).toHaveBeenCalledTimes(2)
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it('requireText chỉ bật Xác nhận khi gõ đúng chuỗi, rồi gọi onConfirm một lần', () => {
    const onConfirm = vi.fn()
    render(
      <ConfirmDialog title="Xoá hẳn" requireText="Nguyễn Văn A" onConfirm={onConfirm} onCancel={() => {}}>
        Mất dữ liệu
      </ConfirmDialog>,
    )
    const confirm = screen.getByRole('button', { name: 'Xác nhận' })
    const input = screen.getByLabelText('Nhập để xác nhận')
    expect(confirm).toBeDisabled()
    fireEvent.change(input, { target: { value: 'Nguyễn Văn' } })
    expect(confirm).toBeDisabled()
    fireEvent.change(input, { target: { value: 'Nguyễn Văn A' } })
    expect(confirm).toBeEnabled()
    fireEvent.click(confirm)
    expect(onConfirm).toHaveBeenCalledTimes(1)
  })

  it('khi mở, focus nằm trên nút Huỷ', () => {
    render(
      <ConfirmDialog title="Ẩn" onConfirm={() => {}} onCancel={() => {}}>
        Nội dung
      </ConfirmDialog>,
    )
    expect(screen.getByRole('button', { name: 'Huỷ' })).toHaveFocus()
    expect(screen.getByRole('dialog')).toHaveAttribute('aria-modal', 'true')
  })
})
