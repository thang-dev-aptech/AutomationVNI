import React from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import CrmLayout from '../layouts/CrmLayout'
import { useAuthStore } from '../auth/authStore'

const mountLayout = () => render(<MemoryRouter initialEntries={['/inbox']}><Routes><Route path="/" element={<CrmLayout />}><Route path="inbox" element={<div>Inbox</div>} /></Route></Routes></MemoryRouter>)

describe('CRM return link to Auto', () => {
  afterEach(() => vi.unstubAllEnvs())

  it('uses the configured URL and keeps footer order above settings and logout', () => {
    vi.stubEnv('VITE_AUTO_URL', 'https://auto.example.test/')
    useAuthStore.getState().setAuth('token', { email: 'viewer@example.test', roles: ['Viewer'] })
    mountLayout()
    const link = screen.getByRole('link', { name: 'Về trang Auto' })
    expect(link).toHaveAttribute('href', 'https://auto.example.test/')
    const footer = link.parentElement
    expect(Array.from(footer.children).map((item) => item.getAttribute('data-testid') || item.tagName.toLowerCase()))
      .toEqual(['a', 'nav-settings', 'sidebar-logout-btn'])
  })

  it('hides the link when the build variable is missing', () => {
    vi.stubEnv('VITE_AUTO_URL', '')
    useAuthStore.getState().setAuth('token', { email: 'viewer@example.test', roles: ['Viewer'] })
    mountLayout()
    expect(screen.queryByRole('link', { name: 'Về trang Auto' })).not.toBeInTheDocument()
  })

  it('hides the link when the configured URL is not HTTP or HTTPS', () => {
    vi.stubEnv('VITE_AUTO_URL', 'javascript:alert(1)')
    useAuthStore.getState().setAuth('token', { email: 'viewer@example.test', roles: ['Viewer'] })
    mountLayout()
    expect(screen.queryByRole('link', { name: 'Về trang Auto' })).not.toBeInTheDocument()
  })
})
