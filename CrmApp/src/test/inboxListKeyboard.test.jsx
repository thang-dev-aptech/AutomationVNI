import React from 'react'
import { describe, it, expect, vi } from 'vitest'
import { render, screen, fireEvent } from '@testing-library/react'
import { InboxList } from '../features/inbox/components/InboxList'

const items = [
  { id: 'a1', kind: 1, displayName: 'Khách A', snippet: 'xin chào', status: 1, unreadCount: 0, tags: [] },
  { id: 'b2', kind: 1, displayName: 'Khách B', snippet: 'chào bạn', status: 1, unreadCount: 2, tags: [] },
]

const renderList = (onSelectItem = vi.fn(), selectedId = 'a1') => {
  render(
    <InboxList items={items} selectedId={selectedId} onSelectItem={onSelectItem} loading={false} error={null} />,
  )
  return onSelectItem
}

describe('InboxList: thao tác bằng bàn phím', () => {
  it('hàng hội thoại Tab được tới, báo mục đang chọn và không lồng nút trong nút', () => {
    renderList()
    const row = screen.getByTestId('conv-item-b2')
    expect(row).toHaveAttribute('tabindex', '0')
    expect(row).toHaveAttribute('role', 'button')
    expect(screen.getByTestId('conv-item-a1')).toHaveAttribute('aria-current', 'true')
    expect(row).not.toHaveAttribute('aria-current')
    expect(row.querySelector('button, [role="button"]')).toBeNull()
  })

  it('Enter và Space mở hội thoại, Space không cuộn trang', () => {
    const onSelect = renderList()
    const row = screen.getByTestId('conv-item-b2')
    expect(fireEvent.keyDown(row, { key: 'Enter' })).toBe(false)
    expect(onSelect).toHaveBeenLastCalledWith(items[1])
    onSelect.mockClear()
    const notPrevented = fireEvent.keyDown(row, { key: ' ' })
    expect(notPrevented).toBe(false) // preventDefault đã gọi nên trình duyệt không cuộn
    expect(onSelect).toHaveBeenCalledTimes(1)
    fireEvent.keyDown(row, { key: 'a' })
    expect(onSelect).toHaveBeenCalledTimes(1)
  })

  it('phím từ phần tử con không mở hội thoại', () => {
    const onSelect = renderList()
    fireEvent.keyDown(screen.getByTestId('conv-name-b2'), { key: 'Enter' })
    expect(onSelect).not.toHaveBeenCalled()
  })
})
