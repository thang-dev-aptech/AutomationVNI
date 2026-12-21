import React from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { useAuthStore } from '../auth/authStore'
import { usersApi } from '../features/settings/api/settingsApi'
import SettingsFeature from '../features/settings/SettingsFeature'

const row = { id: 'other-user', fullName: 'Nguyễn An', email: 'an@example.test', role: 'Reviewer', isActive: true }

describe('CRM user account settings', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    useAuthStore.getState().setAuth('test-token', { id: 'admin-user', email: 'admin@example.test', roles: ['Admin'] })
    vi.spyOn(usersApi, 'adminList').mockResolvedValue([row])
    vi.spyOn(usersApi, 'create').mockResolvedValue({})
    vi.spyOn(usersApi, 'lock').mockResolvedValue({})
    vi.spyOn(usersApi, 'update').mockResolvedValue({})
    vi.spyOn(usersApi, 'resetPassword').mockResolvedValue({})
  })
  afterEach(() => vi.restoreAllMocks())

  it('Admin sees the tab, creates the exact payload, and clears the password when the form closes', async () => {
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    const createButton = screen.getByText('Tạo tài khoản')
    fireEvent.click(createButton)
    await waitFor(() => expect(screen.getByLabelText('Họ tên')).toHaveFocus())
    expect(screen.getByLabelText('Email')).toHaveAttribute('autocomplete', 'off')
    expect(screen.getByLabelText('Vai trò')).toHaveValue('Reviewer')
    expect(within(screen.getByLabelText('Vai trò')).getAllByRole('option').map((option) => option.value)).toEqual(['Admin', 'ContentManager', 'Reviewer'])
    const formWrap = document.querySelector('.crm-account-form-wrap')
    const accountList = document.querySelector('.crm-account-list')
    expect(formWrap.compareDocumentPosition(accountList) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0)
    expect(screen.getByLabelText(/Mật khẩu ban đầu/).closest('label')).toBeNull()
    expect(screen.getByText('Hiện mật khẩu').closest('button')).toHaveClass('crm-btn')
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Trần Bình' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'binh@example.test' } })
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Huỷ'))
    await waitFor(() => expect(createButton).toHaveFocus())
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveValue('')
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Trần Bình' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'binh@example.test' } })
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Lưu'))
    await waitFor(() => expect(usersApi.create).toHaveBeenCalledWith({ fullName: 'Trần Bình', email: 'binh@example.test', password: 'Initial123', role: 'Reviewer' }))
  })

  it('asks before locking and NoRole cannot see account controls', async () => {
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Khoá'))
    expect(screen.getByRole('dialog', { name: 'Khoá tài khoản?' })).toBeInTheDocument()
    fireEvent.click(screen.getByText('Huỷ'))
    expect(usersApi.lock).not.toHaveBeenCalled()

    cleanup()
    useAuthStore.getState().setAuth('norole-token', { id: 'norole-user', email: 'norole@example.test', roles: [] })
    render(<SettingsFeature />)
    expect(screen.queryByTestId('tab-accounts')).not.toBeInTheDocument()
  })

  it('sends the edit, lock and password reset actions after confirmation', async () => {
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')

    fireEvent.click(screen.getByText('Sửa'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Nguyễn An cập nhật' } })
    fireEvent.change(screen.getByLabelText('Vai trò'), { target: { value: 'Reviewer' } })
    fireEvent.click(screen.getByText('Lưu'))
    await waitFor(() => expect(usersApi.update).toHaveBeenCalledWith('other-user', { fullName: 'Nguyễn An cập nhật', role: 'Reviewer' }))

    fireEvent.click(screen.getByText('Khoá'))
    fireEvent.click(screen.getByText('Xác nhận'))
    await waitFor(() => expect(usersApi.lock).toHaveBeenCalledWith('other-user'))

    fireEvent.click(screen.getByText('Đặt lại mật khẩu'))
    fireEvent.change(screen.getByLabelText('Mật khẩu mới'), { target: { value: 'NewSecret123' } })
    fireEvent.click(screen.getByText('Tiếp tục'))
    expect(screen.getByRole('dialog', { name: 'Đặt lại mật khẩu?' })).toBeInTheDocument()
    fireEvent.click(screen.getByText('Xác nhận'))
    await waitFor(() => expect(usersApi.resetPassword).toHaveBeenCalledWith('other-user', 'NewSecret123'))
  })

  it('shows the server validation message beside the relevant form field', async () => {
    usersApi.create.mockRejectedValueOnce({ response: { data: { message: 'Email này đã được sử dụng.' } } })
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Trần Bình' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'binh@example.test' } })
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Lưu'))
    expect(await screen.findByText('Email này đã được sử dụng.')).toBeInTheDocument()
  })

  it('tracks drafts for the modal, keeps a reset draft on confirmation cancel, and reports reset errors at the password field', async () => {
    const onDirtyChange = vi.fn()
    usersApi.resetPassword.mockRejectedValueOnce({ response: { data: { message: 'Mật khẩu chưa đáp ứng chính sách.' } } })
    render(<SettingsFeature onDirtyChange={onDirtyChange} />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Nguyễn Hà' } })
    await waitFor(() => expect(onDirtyChange).toHaveBeenLastCalledWith(true))
    fireEvent.click(screen.getByText('Huỷ'))
    await waitFor(() => expect(onDirtyChange).toHaveBeenLastCalledWith(false))

    fireEvent.click(screen.getByText('Đặt lại mật khẩu'))
    fireEvent.change(screen.getByLabelText('Mật khẩu mới'), { target: { value: 'weak' } })
    fireEvent.click(screen.getByText('Tiếp tục'))
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Đặt lại mật khẩu?' })).getByText('Huỷ'))
    expect(screen.getByLabelText('Mật khẩu mới')).toHaveValue('weak')
    await waitFor(() => expect(onDirtyChange).toHaveBeenLastCalledWith(true))
    fireEvent.click(screen.getByText('Tiếp tục'))
    fireEvent.click(screen.getByText('Xác nhận'))
    expect(await screen.findByText('Mật khẩu chưa đáp ứng chính sách.')).toBeInTheDocument()
    expect(screen.getByLabelText('Mật khẩu mới')).toHaveValue('weak')
    expect(screen.queryByText('Mật khẩu chưa đáp ứng chính sách.', { selector: '.crm-account-error' })).not.toBeInTheDocument()
  })

  it('shows loading and empty states, and displays the highest role for multi-role accounts', async () => {
    let resolveList
    usersApi.adminList.mockReturnValueOnce(new Promise((resolve) => { resolveList = resolve }))
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    expect(screen.getByRole('status')).toHaveTextContent('Đang tải tài khoản')
    resolveList([])
    expect(await screen.findByText('Chưa có tài khoản nào.')).toBeInTheDocument()

    cleanup()
    usersApi.adminList.mockResolvedValueOnce([{ ...row, roles: ['Reviewer', 'Admin'], role: 'Reviewer' }])
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    expect(screen.getByText(/Admin · Đang hoạt động/)).toBeInTheDocument()
  })

  it('reveals generated passwords and applies unbiased byte rejection', async () => {
    const getRandomValues = vi.spyOn(crypto, 'getRandomValues').mockImplementation((bytes) => {
      bytes.fill(getRandomValues.mock.calls.length === 1 ? 255 : 0)
      return bytes
    })
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.click(screen.getByText('Tạo mật khẩu ngẫu nhiên'))
    const password = screen.getByLabelText('Mật khẩu ban đầu')
    expect(password).toHaveAttribute('type', 'text')
    expect(password.value).toMatch(/^Vni[A-Za-z2-9]{14}7$/)
    expect(getRandomValues).toHaveBeenCalledTimes(2)
  })

  it('reports clipboard success and browser denial without hiding the generated password', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } })
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Sao chép'))
    expect(await screen.findByRole('status')).toHaveTextContent('Đã sao chép')
    expect(writeText).toHaveBeenCalledWith('Initial123')

    writeText.mockRejectedValueOnce(new Error('denied'))
    fireEvent.click(screen.getByText('Sao chép'))
    expect(await screen.findByRole('status')).toHaveTextContent('Trình duyệt không cho phép sao chép mật khẩu.')
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveValue('Initial123')
  })

  it('confirms before switching a dirty form and resets password visibility on the new form', async () => {
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Bản nháp' } })
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Sửa'))
    const dialog = screen.getByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })
    fireEvent.click(within(dialog).getByText('Huỷ'))
    expect(screen.getByLabelText('Họ tên')).toHaveValue('Bản nháp')
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveValue('Initial123')
    fireEvent.click(screen.getByText('Sửa'))
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })).getByText('Bỏ thay đổi'))
    expect(screen.getByLabelText('Họ tên')).toHaveValue('Nguyễn An')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveValue('')
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveAttribute('type', 'password')
  })

  it('returns focus to the opener after saving and unlocks before the list refresh ends', async () => {
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    usersApi.adminList.mockReturnValue(new Promise(() => {}))
    fireEvent.click(screen.getByText('Sửa'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Tên mới' } })
    fireEvent.click(screen.getByText('Lưu'))
    await waitFor(() => expect(screen.getByText('Sửa').closest('button')).toHaveFocus())
    expect(screen.queryByLabelText('Họ tên')).not.toBeInTheDocument()
    expect(screen.getByText('Tạo tài khoản').closest('button')).toBeEnabled()
  })

  it('locks form controls while saving and keeps a failed form draft', async () => {
    let rejectCreate
    usersApi.create.mockReturnValueOnce(new Promise((_, reject) => { rejectCreate = reject }))
    render(<SettingsFeature />)
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('an@example.test')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Đang lưu' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'saving@example.test' } })
    fireEvent.change(screen.getByLabelText(/Mật khẩu ban đầu/), { target: { value: 'Initial123' } })
    fireEvent.click(screen.getByText('Lưu'))
    expect(screen.getByLabelText('Họ tên')).toBeDisabled()
    expect(screen.getByText('Huỷ').closest('button')).toBeDisabled()
    expect(screen.getByText('Sửa').closest('button')).toBeDisabled()
    await act(async () => { rejectCreate({ response: { data: { message: 'Lỗi lưu tài khoản.' } } }) })
    expect(await screen.findByText('Lỗi lưu tài khoản.')).toBeInTheDocument()
    expect(screen.getByLabelText('Họ tên')).toHaveValue('Đang lưu')
    expect(screen.getByLabelText('Email')).toHaveValue('saving@example.test')
    expect(screen.getByLabelText(/Mật khẩu ban đầu/)).toHaveValue('Initial123')
  })

  it.each([[true, 'auto'], [false, 'smooth']])('prefers-reduced-motion=%s cuộn form bằng behavior %s', async (reduced, behavior) => {
    const scroll = vi.fn()
    const originalScroll = HTMLElement.prototype.scrollIntoView
    const originalMedia = window.matchMedia
    HTMLElement.prototype.scrollIntoView = scroll
    window.matchMedia = vi.fn(() => ({ matches: reduced }))
    try {
      render(<SettingsFeature />)
      fireEvent.click(screen.getByTestId('tab-accounts'))
      await screen.findByText('an@example.test')
      fireEvent.click(screen.getByText('Tạo tài khoản'))
      await waitFor(() => expect(scroll).toHaveBeenCalledWith({ behavior, block: 'start' }))
    } finally {
      HTMLElement.prototype.scrollIntoView = originalScroll
      window.matchMedia = originalMedia
    }
  })
})
