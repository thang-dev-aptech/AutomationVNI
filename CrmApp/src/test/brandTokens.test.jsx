import React from 'react'
import fs from 'node:fs'
import path from 'node:path'
import { describe, it, expect } from 'vitest'
import { render, screen } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import Button from '../shared/components/Button'
import CrmLayout from '../layouts/CrmLayout'
import { useAuthStore } from '../auth/authStore'

const cssPath = path.resolve(__dirname, '../index.css')

function contrast(a, b) {
  const lum = (hex) => {
    const n = parseInt(hex.slice(1), 16)
    const parts = [16, 8, 0].map((shift) => {
      const c = ((n >> shift) & 255) / 255
      return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
    })
    return 0.2126 * parts[0] + 0.7152 * parts[1] + 0.0722 * parts[2]
  }
  const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x)
  return (hi + 0.05) / (lo + 0.05)
}

function token(css, name) {
  const match = css.match(new RegExp(`${name}\\s*:\\s*(#[0-9A-Fa-f]{6})`))
  expect(match, name).toBeTruthy()
  return match[1].toUpperCase()
}

describe('CRM-UX-01 brand-contrast-test — token VNI, focus, nhãn, một nút đăng xuất', () => {
  const css = fs.readFileSync(cssPath, 'utf8')

  it('index.css khai báo token VNI và :focus-visible có outline khác none', () => {
    expect(token(css, '--crm-primary')).toBe('#2867AC')
    expect(token(css, '--crm-primary-hover')).toBe('#1C4B7E')
    expect(token(css, '--crm-primary-light')).toBe('#EAF2FB')
    expect(token(css, '--crm-accent')).toBe('#BD570A')
    expect(token(css, '--crm-accent-hover')).toBe('#9A3412')
    expect(token(css, '--crm-accent-light')).toBe('#FFF3E8')
    expect(token(css, '--crm-accent-text')).toBe('#C2410C')
    expect(token(css, '--crm-danger')).toBe('#D92D20')
    expect(token(css, '--crm-danger-hover')).toBe('#B42318')
    expect(token(css, '--crm-danger-light')).toBe('#FEF3F2')
    expect(token(css, '--crm-danger-text')).toBe('#B42318')
    expect(token(css, '--crm-text')).toBe('#101828')
    expect(token(css, '--crm-text-secondary')).toBe('#344054')
    expect(token(css, '--crm-text-muted')).toBe('#475467')
    expect(token(css, '--crm-text-subtle')).toBe('#667085')
    expect(token(css, '--crm-bg')).toBe('#F5F7FB')
    expect(token(css, '--crm-border')).toBe('#E4E7EC')
    expect(token(css, '--crm-border-strong')).toBe('#7D8799')

    const focus = css.match(/:focus-visible\s*\{([^}]*)\}/)
    expect(focus).toBeTruthy()
    expect(focus[1]).toMatch(/outline\s*:\s*2px\s+solid\s+var\(--crm-primary\)/)
    expect(focus[1]).not.toMatch(/outline\s*:\s*none/)
    expect(css).not.toMatch(/outline\s*:\s*none/)

    const pairs = [
      ['#FFFFFF', token(css, '--crm-primary'), 4.5],
      [token(css, '--crm-primary'), token(css, '--crm-bg'), 4.5],
      ['#FFFFFF', token(css, '--crm-primary-hover'), 4.5],
      [token(css, '--crm-primary-hover'), token(css, '--crm-primary-light'), 4.5],
      ['#FFFFFF', token(css, '--crm-accent'), 4.5],
      ['#FFFFFF', token(css, '--crm-accent-hover'), 4.5],
      [token(css, '--crm-accent-text'), token(css, '--crm-accent-light'), 4.5],
      [token(css, '--crm-danger-text'), token(css, '--crm-danger-light'), 4.5],
      [token(css, '--crm-text'), '#FFFFFF', 4.5],
      [token(css, '--crm-text-secondary'), '#FFFFFF', 4.5],
      [token(css, '--crm-text-muted'), '#FFFFFF', 4.5],
      [token(css, '--crm-text-subtle'), '#FFFFFF', 4.5],
      [token(css, '--crm-border-strong'), '#FFFFFF', 3],
    ]
    for (const [fg, bg, min] of pairs) {
      expect(contrast(fg, bg), `${fg} on ${bg}`).toBeGreaterThanOrEqual(min)
    }
    expect(contrast('#FFFFFF', '#F56400')).toBeLessThan(4.5)
    expect(token(css, '--crm-accent')).not.toBe('#F56400')
    expect(token(css, '--crm-accent')).not.toBe('#FF7A1A')
  })

  it('sidebar navy và vùng chat dùng token, các cặp chữ đạt 4.5', () => {
    const layout = fs.readFileSync(path.resolve(__dirname, '../layouts/CrmLayout.css'), 'utf8')
    const inbox = fs.readFileSync(path.resolve(__dirname, '../features/inbox/InboxFeature.css'), 'utf8')
    expect(token(css, '--crm-sidebar-bg')).toBe('#1C4B7E')
    expect(token(css, '--crm-sidebar-logo-bg')).toBe('#163D66')
    expect(token(css, '--crm-sidebar-text')).toBe('#C9D8EA')
    expect(token(css, '--crm-chat-bg')).toBe('#E9EEF5')
    expect(token(css, '--crm-bubble-border')).toBe('#D0D8E4')
    expect(layout).toMatch(/\.crm-sidebar\s*\{[^}]*background:\s*var\(--crm-sidebar-bg\)/)
    expect(layout).toMatch(/\.crm-sidebar-brand\s*\{[^}]*background:\s*var\(--crm-sidebar-logo-bg\)/)
    expect(layout).toMatch(/\.crm-nav-link\.active[\s\S]*#FFB37A/)
    expect(contrast('#FFB37A', '#3C6490')).toBeGreaterThanOrEqual(3)
    expect(layout).toMatch(/\.crm-header-title\s*\{[^}]*color:\s*#1C4B7E/)
    expect(inbox).toMatch(/\.crm-chat-messages\s*\{[^}]*background(?:-color)?:\s*var\(--crm-chat-bg\)/)
    expect(inbox).toMatch(/\.crm-msg-incoming[\s\S]*#D0D8E4|var\(--crm-bubble-border\)/)
    expect(inbox).toMatch(/\.crm-msg-outgoing[\s\S]*#DCE7F5/)
    expect(contrast('#C9D8EA', '#1C4B7E')).toBeGreaterThanOrEqual(4.5)
    expect(contrast('#FFFFFF', '#1C4B7E')).toBeGreaterThanOrEqual(4.5)
    expect(contrast('#475467', '#E9EEF5')).toBeGreaterThanOrEqual(4.5)
    expect(contrast('#DCE7F5', '#2867AC')).toBeGreaterThanOrEqual(4.5)
  })

  it('Button variant accent dùng nền var(--crm-accent) và chữ trắng', () => {
    render(<Button variant="accent">Gửi</Button>)
    const button = screen.getByRole('button', { name: 'Gửi' })
    expect(button.style.backgroundColor).toBe('var(--crm-accent)')
    expect(button.style.color.replace(/\s/g, '')).toMatch(/^(#ffffff|#fff|rgb\(255,255,255\))$/i)
  })

  it('CrmLayout không còn aria-label tiếng Anh và chỉ một nút đăng xuất', () => {
    useAuthStore.getState().setAuth('mock-token', {
      email: 'admin@vni.local',
      userName: 'AdminUser',
      roles: ['Admin'],
    })
    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <Routes>
          <Route path="/" element={<CrmLayout />}>
            <Route path="inbox" element={<div>Inbox</div>} />
          </Route>
        </Routes>
      </MemoryRouter>,
    )

    const labels = [...document.querySelectorAll('[aria-label]')].map((el) => el.getAttribute('aria-label'))
    const english = labels.filter((label) => [...label].every((ch) => ch.charCodeAt(0) < 128))
    expect(english).toEqual([])
    expect(labels.join(' ')).not.toMatch(/Toggle menu/)

    const logout = screen.getAllByRole('button', { name: /Đăng xuất|Thoát/ })
    expect(logout).toHaveLength(1)
    expect(screen.queryByText('Thoát')).not.toBeInTheDocument()
  })
})
