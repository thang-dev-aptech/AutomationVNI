import React from 'react'
import { describe, it, expect, beforeEach } from 'vitest'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import CrmLayout from '../layouts/CrmLayout'
import App from '../App'
import ConfirmDialog from '../shared/components/ConfirmDialog'
import { useSettingsModal } from '../shared/settings/useSettingsModal'
import { useAuthStore } from '../auth/authStore'
import { usersApi } from '../features/settings/api/settingsApi'

function RouteContent({ title }) {
  const location = useLocation()
  const { openSettings } = useSettingsModal()
  return (
    <div>
      <h2>{title}</h2>
      <input aria-label="Nội dung đang soạn" defaultValue="bản nháp" />
      <output data-testid="current-url">{location.pathname}</output>
      <button type="button" onClick={() => openSettings('quick-replies')}>Mở tab tin nhắn nhanh</button>
    </div>
  )
}

function NestedConfirm() {
  const [open, setOpen] = React.useState(false)
  return (
    <>
      <button type="button" onClick={() => setOpen(true)}>Mở xác nhận</button>
      {open && <ConfirmDialog title="Xác nhận bên trong" onCancel={() => setOpen(false)} onConfirm={() => setOpen(false)}>Nội dung</ConfirmDialog>}
    </>
  )
}

describe('CRM settings modal navigation and behavior', () => {
  beforeEach(() => {
    useAuthStore.getState().setAuth('mock-token', {
      email: 'admin@vni.local', userName: 'AdminUser', roles: ['Admin'],
    })
  })

  it.each(['/inbox', '/customers', '/tasks'])('opens over %s without losing URL or draft', async (path) => {
    render(
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/" element={<CrmLayout />}>
            <Route path="inbox" element={<RouteContent title="Hộp thư test" />} />
            <Route path="customers" element={<RouteContent title="Khách hàng test" />} />
            <Route path="tasks" element={<RouteContent title="Việc test" />} />
          </Route>
        </Routes>
      </MemoryRouter>,
    )

    const settingsButton = screen.getByTestId('nav-settings')
    settingsButton.focus()
    fireEvent.click(settingsButton)
    expect(screen.getByRole('dialog', { name: 'Cài đặt hệ thống' })).toBeInTheDocument()
    expect(screen.getByTestId('current-url')).toHaveTextContent(path)
    expect(screen.getByLabelText('Nội dung đang soạn')).toHaveValue('bản nháp')
    expect(screen.getByTestId('tab-quick-replies')).toBeInTheDocument()

    fireEvent.click(screen.getByTestId('close-settings-modal'))
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
    expect(screen.getByTestId('current-url')).toHaveTextContent(path)
    await waitFor(() => expect(screen.getByTestId('nav-settings')).toHaveFocus())
  })

  it('supports direct tab opening, Escape, backdrop close and nested confirmation Escape', async () => {
    render(
      <MemoryRouter initialEntries={['/inbox']}>
        <Routes><Route path="/" element={<CrmLayout />}><Route path="inbox" element={<><RouteContent title="Inbox" /><NestedConfirm /></>} /></Route></Routes>
      </MemoryRouter>,
    )
    const quickRepliesOpener = screen.getByText('Mở tab tin nhắn nhanh')
    quickRepliesOpener.focus()
    fireEvent.click(quickRepliesOpener)
    expect(screen.getByTestId('tab-quick-replies')).toHaveClass('active')
    const dialog = screen.getByRole('dialog', { name: 'Cài đặt hệ thống' })
    await waitFor(() => expect(dialog).toHaveFocus())
    fireEvent.keyDown(document, { key: 'Tab' })
    expect(dialog.contains(document.activeElement)).toBe(true)
    fireEvent.click(screen.getByText('Mở xác nhận'))
    expect(screen.getByRole('dialog', { name: 'Xác nhận bên trong' })).toBeInTheDocument()
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.queryByRole('dialog', { name: 'Xác nhận bên trong' })).not.toBeInTheDocument()
    expect(screen.getByRole('dialog', { name: 'Cài đặt hệ thống' })).toBeInTheDocument()
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
    await waitFor(() => expect(quickRepliesOpener).toHaveFocus())

    const settingsButton = screen.getByTestId('nav-settings')
    settingsButton.focus()
    fireEvent.click(settingsButton)
    fireEvent.mouseDown(document.querySelector('.crm-settings-modal-backdrop'), { target: document.querySelector('.crm-settings-modal-backdrop') })
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
  })

  it('keeps tag typing focused, preserves drafts across tabs, and confirms Escape after edits', async () => {
    render(<MemoryRouter initialEntries={['/inbox']}><Routes><Route path="/" element={<CrmLayout />}><Route path="inbox" element={<RouteContent title="Inbox" />} /></Route></Routes></MemoryRouter>)
    fireEvent.click(screen.getByTestId('nav-settings'))
    fireEvent.click(screen.getByTestId('tab-tags'))
    const input = await screen.findByTestId('input-new-tag')
    input.focus()
    fireEvent.change(input, { target: { value: 'Khach VIP' } })
    expect(input).toHaveValue('Khach VIP')
    expect(input).toHaveFocus()
    fireEvent.click(screen.getByTestId('tab-routing'))
    fireEvent.click(screen.getByTestId('tab-tags'))
    expect(screen.getByTestId('input-new-tag')).toHaveValue('Khach VIP')
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.getByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })).toBeInTheDocument()
  })

  it('clears the dirty flag when a new tag draft returns to its baseline', async () => {
    render(<MemoryRouter initialEntries={['/inbox']}><Routes><Route path="/" element={<CrmLayout />}><Route path="inbox" element={<RouteContent title="Inbox" />} /></Route></Routes></MemoryRouter>)
    fireEvent.click(screen.getByTestId('nav-settings'))
    fireEvent.click(screen.getByTestId('tab-tags'))
    const input = await screen.findByTestId('input-new-tag')
    fireEvent.change(input, { target: { value: 'draft' } })
    fireEvent.change(input, { target: { value: '' } })
    fireEvent.keyDown(document, { key: 'Escape' })
    expect(screen.queryByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })).not.toBeInTheDocument()
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
  })

  it('asks before closing when an account form is dirty and preserves it when closing is cancelled', async () => {
    vi.spyOn(usersApi, 'adminList').mockResolvedValue([])
    render(<MemoryRouter initialEntries={['/inbox']}><Routes><Route path="/" element={<CrmLayout />}><Route path="inbox" element={<RouteContent title="Inbox" />} /></Route></Routes></MemoryRouter>)
    fireEvent.click(screen.getByTestId('nav-settings'))
    fireEvent.click(screen.getByTestId('tab-accounts'))
    await screen.findByText('Chưa có tài khoản nào.')
    fireEvent.click(screen.getByText('Tạo tài khoản'))
    fireEvent.change(screen.getByLabelText('Họ tên'), { target: { value: 'Tên chưa lưu' } })
    fireEvent.keyDown(document, { key: 'Escape' })
    const prompt = screen.getByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })
    fireEvent.click(within(prompt).getByText('Huỷ'))
    expect(screen.getByLabelText('Họ tên')).toHaveValue('Tên chưa lưu')
    expect(screen.getByRole('dialog', { name: 'Cài đặt hệ thống' })).toBeInTheDocument()
    fireEvent.keyDown(document, { key: 'Escape' })
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Bỏ thay đổi chưa lưu?' })).getByText('Bỏ thay đổi'))
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
  })

  it('opens the legacy /settings route as a modal and returns to a working CRM page', async () => {
    render(<MemoryRouter initialEntries={['/settings']}><App /></MemoryRouter>)
    expect(await screen.findByRole('dialog', { name: 'Cài đặt hệ thống' })).toBeInTheDocument()
    await waitFor(() => expect(screen.getByTestId('crm-main-content')).toBeInTheDocument())
    fireEvent.click(screen.getByTestId('close-settings-modal'))
    expect(screen.queryByRole('dialog', { name: 'Cài đặt hệ thống' })).not.toBeInTheDocument()
  })
})
