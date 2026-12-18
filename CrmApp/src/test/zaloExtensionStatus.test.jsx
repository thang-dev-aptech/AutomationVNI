import React from 'react'
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import ZaloExtensionStatus from '../features/settings/components/ZaloExtensionStatus'
import { EXTENSION_STATUS_TEXT, useZaloExtensionStore } from '../features/zaloExtension/zaloExtensionStore'

const STORE = 'https://chromewebstore.google.com/detail/x/abcdefghijklmnopabcdefghijklmnop'

describe('dòng trạng thái tiện ích Zalo', () => {
  beforeEach(() => { useZaloExtensionStore.getState().reset() })
  afterEach(() => { cleanup(); vi.unstubAllEnvs() })

  it('chưa cài và có link Web Store thì hiện nút Cài tiện ích', () => {
    vi.stubEnv('VITE_ZALO_EXTENSION_STORE_URL', STORE)
    useZaloExtensionStore.getState().setStatus('not-installed')
    render(<ZaloExtensionStatus />)
    expect(screen.getByText('Chưa cài')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Cài tiện ích' })).toHaveAttribute('href', STORE)
  })

  it('trình duyệt không hỗ trợ thì hiện hướng dẫn mở bằng Chrome, không có nút Cài tiện ích', () => {
    vi.stubEnv('VITE_ZALO_EXTENSION_STORE_URL', STORE)
    useZaloExtensionStore.getState().setStatus('unsupported')
    render(<ZaloExtensionStatus />)
    expect(screen.getByText('Trình duyệt này không dùng được tiện ích. Hãy mở CRM bằng Chrome.')).toBeInTheDocument()
    expect(EXTENSION_STATUS_TEXT.unsupported).toBe('Trình duyệt này không dùng được tiện ích. Hãy mở CRM bằng Chrome.')
    expect(screen.queryByRole('link', { name: 'Cài tiện ích' })).toBeNull()
  })
})
