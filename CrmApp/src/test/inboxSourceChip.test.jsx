import React from 'react'
import { describe, it, expect, vi } from 'vitest'
import { render, screen, fireEvent } from '@testing-library/react'
import InboxFilterBar from '../features/inbox/components/InboxFilterBar'

describe('Bộ lọc inbox: nguồn chỉ hiện ở cột logo, không thành chip', () => {
  it('chọn nguồn Messenger không tạo chip và không tính vào Bộ lọc (n)', () => {
    render(<InboxFilterBar filters={{ source: 'messenger', status: 1 }} onChangeFilters={() => {}} />)
    expect(screen.queryByTestId('filter-chip-source')).not.toBeInTheDocument()
    expect(screen.getByTestId('filter-chip-status')).toBeInTheDocument()
    expect(screen.getByTestId('btn-open-filters')).toHaveTextContent('Bộ lọc (1)')
  })

  it('Xoá lọc gỡ bộ lọc nâng cao nhưng giữ nguồn đang chọn ở cột logo', () => {
    const onChange = vi.fn()
    render(<InboxFilterBar filters={{ source: 'messenger', status: 1 }} onChangeFilters={onChange} />)
    fireEvent.click(screen.getByTestId('btn-open-filters'))
    fireEvent.click(screen.getByRole('button', { name: 'Xoá lọc' }))
    const next = onChange.mock.calls.at(-1)[0]
    expect(next.status).toBeNull()
    expect(next.source).toBe('messenger')
  })
})
