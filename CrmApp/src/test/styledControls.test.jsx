import React from 'react'
import fs from 'node:fs'
import path from 'node:path'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import InboxList from '../features/inbox/components/InboxList'
import InboxFilterBar from '../features/inbox/components/InboxFilterBar'
import { ScheduleMessagePopover } from '../features/inbox/components/ScheduleMessagePopover'
import InboxDetail from '../features/inbox/components/InboxDetail'
import { OpportunitiesFeature } from '../features/opportunities/OpportunitiesFeature'
import { opportunityApi } from '../features/opportunities/api/opportunityApi'
import { scheduledMessageApi } from '../features/inbox/api/scheduledMessageApi'
import { useAuthStore } from '../auth/authStore'

const srcRoot = path.resolve(__dirname, '..')

function sourceFiles(dir) {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(dir, entry.name)
    if (entry.isDirectory()) return entry.name === 'test' ? [] : sourceFiles(full)
    return /\.(js|jsx)$/.test(entry.name) ? [full] : []
  })
}

function allCss() {
  return sourceFiles(srcRoot)
    .map((file) => file.replace(/\.(js|jsx)$/, '.css'))
    .concat([
      path.join(srcRoot, 'index.css'),
      path.join(srcRoot, 'features/inbox/InboxFeature.css'),
      path.join(srcRoot, 'features/opportunities/OpportunitiesFeature.css'),
      path.join(srcRoot, 'layouts/CrmLayout.css'),
    ])
    .filter((file, index, list) => list.indexOf(file) === index && fs.existsSync(file) && file.endsWith('.css'))
    .map((file) => fs.readFileSync(file, 'utf8'))
    .join('\n')
}

function expectStyled(element) {
  const names = String(element.className || '').split(/\s+/).filter(Boolean)
  const css = allCss()
  const ok = names.includes('crm-btn') || names.some((name) => css.includes(`.${name}`))
  expect(ok, element.className).toBe(true)
}

describe('CRM-UX-01 styled-controls-and-shell-test — nút có CSS', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('mock-token', {
      id: 'u-admin', email: 'admin@vni.local', userName: 'Admin', roles: ['Admin'],
    })
  })

  it('không còn class crm-btn-sm, crm-btn-outline, crm-btn-secondary trên button trần', () => {
    const hits = sourceFiles(srcRoot).filter((file) => {
      const text = fs.readFileSync(file, 'utf8')
      return /className=["'`][^"'`]*crm-btn-(sm|outline|secondary)/.test(text)
    })
    expect(hits).toEqual([])
  })

  it('Tải thêm, Áp dụng, Xoá lọc, hẹn giờ nhanh, gỡ phụ trách và Mở hồ sơ có class đã có CSS', async () => {
    render(<InboxList items={[{ id: 'm1', kind: 1, displayName: 'An', status: 1 }]} total={2} hasMore onLoadMore={() => {}} />)
    expectStyled(screen.getByRole('button', { name: 'Tải thêm' }))

    render(
      <InboxFilterBar
        filters={{}}
        sources={[{ key: 'messenger', label: 'Messenger' }]}
        onChangeFilters={() => {}}
      />,
    )
    fireEvent.click(screen.getByTestId('btn-open-filters'))
    expectStyled(screen.getByRole('button', { name: 'Áp dụng' }))
    expectStyled(screen.getByRole('button', { name: 'Xoá lọc' }))

    render(
      <ScheduleMessagePopover
        isOpen
        onClose={() => {}}
        onConfirm={() => {}}
        replyWindowClosesAt="2026-12-01T00:00:00Z"
      />,
    )
    for (const name of ['+30 phút', '+1 giờ', '+3 giờ']) {
      expectStyled(screen.getByRole('button', { name }))
    }
    expectStyled(screen.getByRole('button', { name: /Trước khi hết 24h/ }))

    vi.spyOn(opportunityApi, 'listStages').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'listUsers').mockResolvedValue([])
    vi.spyOn(opportunityApi, 'filter').mockResolvedValue({ items: [], total: 0, index: 1, size: 20 })
    vi.spyOn(opportunityApi, 'stats').mockResolvedValue({ total: 0, open: 0, won: 0, lost: 0, activity: 0, rev: 0 })
    render(<MemoryRouter><OpportunitiesFeature /></MemoryRouter>)
    expectStyled(await screen.findByRole('button', { name: 'Gỡ phụ trách' }))

    window.matchMedia = (query) => ({
      matches: query.includes('900'),
      media: query,
      addEventListener: () => {},
      removeEventListener: () => {},
    })
    vi.spyOn(scheduledMessageApi, 'listByConversation').mockResolvedValue([])
    render(
      <MemoryRouter>
        <InboxDetail
          item={{ id: 'm1', kind: 1, displayName: 'An', status: 1 }}
          onOpenCustomerPanel={() => {}}
          isReadOnly
        />
      </MemoryRouter>,
    )
    expectStyled(await screen.findByRole('button', { name: 'Mở hồ sơ' }))
    const css = fs.readFileSync(path.join(srcRoot, 'features/inbox/InboxFeature.css'), 'utf8')
    expect(css).toMatch(/\.crm-open-profile[\s\S]*background:\s*transparent/)
    expect(css).toMatch(/\.crm-open-profile[\s\S]*border:\s*1px solid var\(--crm-border\)/)
    expect(css).toMatch(/max-width:\s*900px[\s\S]*\.crm-open-profile[\s\S]*min-height:\s*44px/)
  })
})
