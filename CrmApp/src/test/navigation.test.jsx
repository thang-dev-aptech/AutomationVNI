import React from 'react'
import { describe, it, expect, beforeEach } from 'vitest'
import { render, screen, fireEvent } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import App from '../App'
import { useAuthStore } from '../auth/authStore'

describe('CRM Navigation & Menu', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('mock-token', {
      email: 'admin@vni.local',
      userName: 'AdminUser',
      roles: ['Admin'],
    })
  })

  it('keeps route navigation in the menu and opens settings as a modal button', () => {
    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <App />
      </MemoryRouter>,
    )

    // Main sections are links; settings is a footer button.
    const inboxNav = screen.getByTestId('nav-inbox')
    const customersNav = screen.getByTestId('nav-customers')
    const tasksNav = screen.getByTestId('nav-tasks')
    const settingsNav = screen.getByTestId('nav-settings')

    expect(inboxNav).toHaveTextContent('Hộp thư')
    expect(customersNav).toHaveTextContent('Khách hàng')
    expect(tasksNav).toHaveTextContent('Việc của tôi')
    expect(settingsNav).toHaveAttribute('aria-label', 'Cài đặt')

    // Navigate to Khách hàng
    fireEvent.click(customersNav)
    expect(screen.getByRole('heading', { level: 2, name: 'Hồ sơ Khách hàng' })).toBeInTheDocument()

    // Navigate to Việc của tôi (màn Cơ hội)
    fireEvent.click(tasksNav)
    expect(screen.getByRole('heading', { name: 'Cơ hội' })).toBeInTheDocument()

    // Open settings without replacing the current route.
    fireEvent.click(settingsNav)
    expect(screen.getByRole('dialog', { name: 'Cài đặt hệ thống' })).toBeInTheDocument()
    expect(screen.getByTestId('nav-settings').tagName).toBe('BUTTON')
  })
})
