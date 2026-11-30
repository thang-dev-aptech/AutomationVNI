import React from 'react'
import fs from 'node:fs'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxFeature from '../features/inbox/InboxFeature'
import { inboxApi } from '../features/inbox/api/inboxApi'
import { useAuthStore } from '../auth/authStore'

const sources = [
  { key: 'messenger', label: 'Messenger', unread: 29, platform: 1 },
  { key: 'facebook', label: 'Facebook', unread: 26, platform: 1 },
]

const message = {
  id: 'm1', kind: 1, displayName: 'An', snippet: 'Hỏi học phí', status: 1, unreadCount: 1,
}

function setNarrow(narrow) {
  window.matchMedia = (query) => ({
    matches: Boolean(narrow) && String(query).includes('900'),
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {},
    addListener: () => {},
    removeListener: () => {},
  })
}

describe('CRM-UX-01 platform-rail-test', () => {
  beforeEach(() => {
    setNarrow(false)
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin', email: 'admin@vni.local', userName: 'Admin', roles: ['Admin'],
    })
    vi.spyOn(inboxApi, 'listChannels').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(inboxApi, 'listTags').mockResolvedValue([])
    vi.spyOn(inboxApi, 'getSources').mockResolvedValue(sources)
    vi.spyOn(inboxApi, 'markRead').mockResolvedValue({})
    vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [message], total: 1 })
  })

  it('cột dọc hiện Tất cả và từng nguồn với số chưa đọc từ server, mũi tên chuyển focus', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    const rail = await screen.findByRole('tablist', { name: 'Nền tảng' })
    expect(rail).toHaveAttribute('aria-orientation', 'vertical')
    const list = screen.getByTestId('conversation-list')
    expect(rail.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(screen.getByRole('tab', { name: 'Tất cả, 55 chưa đọc' })).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Messenger, 29 chưa đọc' })).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'Facebook, 26 chưa đọc' })).toBeInTheDocument()
    expect(rail.querySelector('[data-testid="platform-logo-messenger"]')).toBeTruthy()
    expect(rail.querySelector('[data-testid="platform-logo-facebook"]')).toBeTruthy()
    const first = screen.getByRole('tab', { name: 'Tất cả, 55 chưa đọc' })
    first.focus()
    fireEvent.keyDown(first, { key: 'ArrowDown' })
    expect(document.activeElement).toHaveAccessibleName('Messenger, 29 chưa đọc')
    fireEvent.keyDown(document.activeElement, { key: 'ArrowUp' })
    expect(document.activeElement).toHaveAccessibleName('Tất cả, 55 chưa đọc')
  })

  it('chọn nguồn gửi đúng source, Tất cả không gửi, số không lấy từ item đã tải', async () => {
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    await screen.findByRole('tab', { name: 'Facebook, 26 chưa đọc' })
    expect(screen.queryByTestId('filter-kind-comment')).not.toBeInTheDocument()
    fireEvent.click(screen.getByTestId('btn-open-filters'))
    expect(screen.queryByRole('combobox', { name: 'Nền tảng' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'Messenger, 29 chưa đọc' }))
    await waitFor(() => {
      expect(inboxApi.filter).toHaveBeenCalledWith(expect.objectContaining({
        source: 'messenger',
        index: 1,
      }))
    })
    fireEvent.click(screen.getByRole('tab', { name: 'Tất cả, 55 chưa đọc' }))
    await waitFor(() => {
      expect(inboxApi.filter).toHaveBeenCalledWith(expect.objectContaining({ source: null }))
    })
    expect(screen.getByRole('tab', { name: 'Facebook, 26 chưa đọc' })).toBeInTheDocument()
  })

  it('màn hẹp hiện hàng chip logo và CSS không cho cuộn ngang', async () => {
    setNarrow(true)
    render(<MemoryRouter><InboxFeature /></MemoryRouter>)
    const rail = await screen.findByRole('tablist', { name: 'Nền tảng' })
    expect(rail).toHaveAttribute('aria-orientation', 'horizontal')
    expect(rail.className).toContain('crm-platform-rail--row')
    expect(rail.scrollWidth).toBeLessThanOrEqual(rail.clientWidth || rail.scrollWidth)
    expect(screen.getByTestId('platform-rail-all')).toHaveAttribute('title', 'Tất cả')
    expect(rail.querySelector('.crm-platform-rail__label')).not.toBeNull()
    expect(screen.getByTestId('btn-search-inbox')).toHaveClass('crm-inbox-search-submit')
    const css = fs.readFileSync('src/features/inbox/InboxFeature.css', 'utf8')
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-platform-rail--row[\s\S]*flex-wrap:\s*nowrap/)
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-platform-rail--row[\s\S]*max-height:\s*40px/)
    expect(css).toMatch(/\.crm-platform-rail--row \.crm-platform-rail__logo[\s\S]*width:\s*20px/)
    expect(css).toMatch(/\.crm-platform-rail--row \.crm-platform-rail__label[\s\S]*position:\s*absolute/)
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-inbox-search-submit[\s\S]*display:\s*none/)
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-inbox-search-line[\s\S]*flex-direction:\s*column/)
    // Form không có flex-basis lớn (cột dọc biến basis thành chiều cao); nút nhanh xuống dòng thay vì bị che.
    expect(css).toMatch(/\.crm-inbox-search-line > form\s*\{[^}]*flex:\s*0 0 auto/)
    expect(css).not.toMatch(/flex:\s*1 1 140px/)
    expect(css).toMatch(/\.crm-inbox-quick\s*\{[^}]*flex-wrap:\s*wrap/)
    expect(css).not.toMatch(/\.crm-inbox-quick\s*\{[^}]*overflow-x:\s*hidden/)
    const page = fs.readFileSync('src/modules/inbox/InboxPage.css', 'utf8')
    expect(page).toMatch(/max-width:\s*900px[\s\S]*\.crm-inbox-search[\s\S]*padding:\s*4px 8px/)
    expect(page).toMatch(/max-width:\s*900px[\s\S]*\.crm-inbox-search-submit[\s\S]*display:\s*none/)
    expect(page).not.toMatch(/\.crm-inbox-quick\s*\{[^}]*overflow-x:\s*hidden/)
  })
})
