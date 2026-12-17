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

  it('Tab và Shift+Tab xoay vòng trong hộp xác nhận, kể cả khi focus đã ra ngoài', () => {
    render(
      <div>
        <button type="button">Ngoài hộp</button>
        <ConfirmDialog title="Bỏ" onConfirm={() => {}} onCancel={() => {}}>
          Nội dung
        </ConfirmDialog>
      </div>,
    )
    const cancel = screen.getByRole('button', { name: 'Huỷ' })
    const confirm = screen.getByRole('button', { name: 'Xác nhận' })
    confirm.focus()
    fireEvent.keyDown(document, { key: 'Tab' })
    expect(cancel).toHaveFocus()
    fireEvent.keyDown(document, { key: 'Tab', shiftKey: true })
    expect(confirm).toHaveFocus()
    screen.getByRole('button', { name: 'Ngoài hộp' }).focus()
    fireEvent.keyDown(document, { key: 'Tab' })
    expect(cancel).toHaveFocus()
    screen.getByRole('button', { name: 'Ngoài hộp' }).focus()
    fireEvent.keyDown(document, { key: 'Tab', shiftKey: true })
    expect(confirm).toHaveFocus()
  })

  it('đóng hộp thì trả focus về phần tử đã mở nó', () => {
    const opener = document.createElement('button')
    document.body.appendChild(opener)
    opener.focus()
    const { unmount } = render(
      <ConfirmDialog title="Bỏ" onConfirm={() => {}} onCancel={() => {}}>
        Nội dung
      </ConfirmDialog>,
    )
    expect(screen.getByRole('button', { name: 'Huỷ' })).toHaveFocus()
    unmount()
    expect(opener).toHaveFocus()
    opener.remove()
  })
})
