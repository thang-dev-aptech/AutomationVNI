import React from 'react'
import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { useAuthStore } from '../auth/authStore'
import InboxPage from '../modules/inbox/InboxPage'
import CustomersPage from '../modules/customers/CustomersPage'
import SettingsPage from '../modules/settings/SettingsPage'
import { customerApi } from '../features/customers/api/customerApi'
import { inboxApi } from '../features/inbox/api/inboxApi'

const fixtureCustomer = {
  id: 'cust-1',
  displayName: 'Nguyễn Văn An',
  phoneE164: '+84901234567',
  identityCount: 1,
  createdAt: '2026-10-06T10:00:00Z',
}

// Hộp thư không còn hội thoại mẫu viết cứng: test tự cấp một hội thoại như server trả về.
const mockInboxConversation = () => {
  const conversation = {
    id: 'conv-1', kind: 1, displayName: 'Trần Thị Bích', snippet: 'Em muốn hỏi học phí', channelName: 'VNI',
    lastCustomerActivityAt: '2026-10-07T03:15:00Z', status: 1, unreadCount: 0, canReply: true, tags: [],
  }
  vi.spyOn(inboxApi, 'getSources').mockResolvedValue([])
  vi.spyOn(inboxApi, 'getChannelActivity').mockResolvedValue([])
  vi.spyOn(inboxApi, 'filter').mockResolvedValue({ items: [conversation], total: 1 })
  vi.spyOn(inboxApi, 'getMessage').mockResolvedValue({
    kind: 1,
    conversation: {
      id: conversation.id, participantName: conversation.displayName, channelName: 'VNI',
      canReply: true, isReplyWindowOpen: true, messages: [],
    },
    tags: [],
  })
  vi.spyOn(inboxApi, 'getCustomer').mockResolvedValue(null)
}

describe('AC crm-auth-roles-test (42a67d24) - Role-based button visibility', () => {
  beforeEach(() => {
    useAuthStore.getState().clearAuth()
    vi.spyOn(customerApi, 'filter').mockResolvedValue({
      items: [fixtureCustomer],
      total: 1,
      index: 1,
      size: 50,
    })
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  describe('Viewer (Chỉ đọc) role restrictions', () => {
    beforeEach(() => {
      useAuthStore.getState().setAuth('mock-token', {
        email: 'viewer@vni.local',
        userName: 'ViewerUser',
        roles: ['Viewer'],
      })
    })

    it('hides reply, notes and care action buttons in Inbox for Viewer', async () => {
      mockInboxConversation()
      render(
        <MemoryRouter>
          <InboxPage />
        </MemoryRouter>,
      )

      expect(await screen.findByTestId('viewer-readonly-notice')).toBeInTheDocument()
      expect(screen.queryByTestId('reply-form')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-send-reply')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-add-note')).not.toBeInTheDocument()
    })

    it('hides all create, merge, import, export, delete buttons in Customers for Viewer', async () => {
      render(
        <MemoryRouter>
          <CustomersPage />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-name-cust-1')).toBeInTheDocument()
      })
      expect(screen.queryByTestId('btn-create-customer')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-merge-customer')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-import-csv')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-export-customers')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-delete-cust-1')).not.toBeInTheDocument()
    })

    it('shows permission denied message in Settings tabs for Viewer', () => {
      render(
        <MemoryRouter>
          <SettingsPage />
        </MemoryRouter>,
      )

      fireEvent.click(screen.getByTestId('tab-tags'))
      expect(screen.getByTestId('tags-permission-denied')).toBeInTheDocument()
      expect(screen.queryByTestId('btn-add-tag')).not.toBeInTheDocument()

      fireEvent.click(screen.getByTestId('tab-routing'))
      expect(screen.getByTestId('routing-permission-denied')).toBeInTheDocument()
      expect(screen.queryByTestId('btn-save-routing')).not.toBeInTheDocument()
    })
  })

  describe('Reviewer (Chăm sóc khách hàng) role permissions', () => {
    beforeEach(() => {
      useAuthStore.getState().setAuth('mock-token', {
        email: 'reviewer@vni.local',
        userName: 'ReviewerUser',
        roles: ['Reviewer'],
      })
    })

    it('shows reply and note buttons in Inbox for Reviewer', async () => {
      mockInboxConversation()
      render(
        <MemoryRouter>
          <InboxPage />
        </MemoryRouter>,
      )

      expect(await screen.findByTestId('reply-form')).toBeInTheDocument()
      expect(screen.getByTestId('btn-send-reply')).toBeInTheDocument()
      expect(screen.getByTestId('btn-add-note')).toBeInTheDocument()
      expect(screen.queryByTestId('viewer-readonly-notice')).not.toBeInTheDocument()
    })

    it('shows care buttons (create, merge) but hides management buttons (import CSV, export, delete) in Customers for Reviewer', async () => {
      render(
        <MemoryRouter>
          <CustomersPage />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-name-cust-1')).toBeInTheDocument()
      })
      expect(screen.getByTestId('btn-create-customer')).toBeInTheDocument()
      expect(screen.getByTestId('btn-merge-customer')).toBeInTheDocument()

      // Management buttons must be hidden for Reviewer
      expect(screen.queryByTestId('btn-import-csv')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-export-customers')).not.toBeInTheDocument()
      expect(screen.queryByTestId('btn-delete-cust-1')).not.toBeInTheDocument()
    })

    it('shows permission denied for management settings tabs for Reviewer', () => {
      render(
        <MemoryRouter>
          <SettingsPage />
        </MemoryRouter>,
      )

      fireEvent.click(screen.getByTestId('tab-tags'))
      expect(screen.getByTestId('tags-permission-denied')).toBeInTheDocument()
      expect(screen.queryByTestId('btn-add-tag')).not.toBeInTheDocument()
    })
  })

  describe('Admin and ContentManager (Quản lý) role permissions', () => {
    beforeEach(() => {
      useAuthStore.getState().setAuth('mock-token', {
        email: 'admin@vni.local',
        userName: 'AdminUser',
        roles: ['Admin'],
      })
    })

    it('shows all care and management buttons in Customers for Admin', async () => {
      render(
        <MemoryRouter>
          <CustomersPage />
        </MemoryRouter>,
      )

      await waitFor(() => {
        expect(screen.getByTestId('customer-name-cust-1')).toBeInTheDocument()
      })
      expect(screen.getByTestId('btn-create-customer')).toBeInTheDocument()
      expect(screen.getByTestId('btn-merge-customer')).toBeInTheDocument()
      expect(screen.getByTestId('btn-import-csv')).toBeInTheDocument()
      expect(screen.getByTestId('btn-export-customers')).toBeInTheDocument()
      fireEvent.click(screen.getByTestId('customer-actions-cust-1'))
      expect(await screen.findByRole('menuitem', { name: 'Ẩn khách hàng' })).toBeInTheDocument()
    })

    it('enables tag management in Settings for Admin', () => {
      render(
        <MemoryRouter>
          <SettingsPage />
        </MemoryRouter>,
      )

      // Switch to tags tab
      fireEvent.click(screen.getByTestId('tab-tags'))
      expect(screen.getByTestId('btn-add-tag')).toBeInTheDocument()
      expect(screen.queryByTestId('tags-permission-denied')).not.toBeInTheDocument()

      // Switch to routing tab
      fireEvent.click(screen.getByTestId('tab-routing'))
      expect(screen.getByTestId('btn-save-routing')).toBeInTheDocument()
      expect(screen.queryByTestId('routing-permission-denied')).not.toBeInTheDocument()
    })
  })
})
