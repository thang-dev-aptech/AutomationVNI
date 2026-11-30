import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import LoginPage from '../modules/auth/LoginPage'
import { crmApi } from '../api/crmApi'
import { useAuthStore } from '../auth/authStore'

describe('CRM-UX-01 login', () => {
  beforeEach(() => {
    localStorage.clear()
    useAuthStore.getState().clearAuth()
    vi.restoreAllMocks()
  })

  it('sai mật khẩu hiện lỗi trong role=alert', async () => {
    vi.spyOn(crmApi, 'post').mockRejectedValueOnce({
      response: { data: { message: 'Email hoặc mật khẩu không đúng' } },
    })
    render(
      <MemoryRouter>
        <LoginPage />
      </MemoryRouter>,
    )
    fireEvent.change(screen.getByTestId('email-input'), { target: { value: 'a@vni.local' } })
    fireEvent.change(screen.getByTestId('password-input'), { target: { value: 'sai' } })
    fireEvent.click(screen.getByTestId('login-submit-btn'))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Email hoặc mật khẩu không đúng')
  })

  it('nút hiện/ẩn mật khẩu đổi type của ô mật khẩu', () => {
    render(
      <MemoryRouter>
        <LoginPage />
      </MemoryRouter>,
    )
    const input = screen.getByTestId('password-input')
    expect(input).toHaveAttribute('type', 'password')
    fireEvent.click(screen.getByRole('button', { name: 'Hiện mật khẩu' }))
    expect(input).toHaveAttribute('type', 'text')
    fireEvent.click(screen.getByRole('button', { name: 'Ẩn mật khẩu' }))
    expect(input).toHaveAttribute('type', 'password')
    expect(screen.getByText('Quên mật khẩu? Liên hệ quản trị viên').tagName).not.toBe('A')
  })
})
