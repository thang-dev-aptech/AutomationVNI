import React from 'react'
import { describe, it, expect } from 'vitest'
import { render, screen } from '@testing-library/react'
import { contrastRatio, readableTextColor } from '../shared/utils/color'
import InboxList from '../features/inbox/components/InboxList'

const BACKGROUNDS = ['#0EA5E9', '#F97316', '#EC4899', '#10B981', '#607D8B', '#FFFFFF', '#0B1F4F']

describe('CRM-UX-01 tag contrast', () => {
  it('readableTextColor chọn màu tương phản cao hơn; các nền đạt 4.5 trừ #607D8B', () => {
    for (const background of BACKGROUNDS) {
      const chosen = readableTextColor(background)
      const ratio = contrastRatio(chosen, background)
      expect(ratio).toBeGreaterThanOrEqual(contrastRatio('#101828', background))
      expect(ratio).toBeGreaterThanOrEqual(contrastRatio('#FFFFFF', background) - 0.001)
      if (background !== '#607D8B') expect(ratio).toBeGreaterThanOrEqual(4.5)
    }
    expect(contrastRatio('#FFFFFF', '#607D8B')).toBeLessThan(4.5)
  })

  it('chip cam dùng chữ đậm, chip navy dùng chữ trắng', () => {
    render(
      <InboxList
        items={[{
          id: 'm1',
          kind: 1,
          displayName: 'An',
          snippet: 'hi',
          status: 1,
          unreadCount: 0,
          tags: [
            { id: 'orange', name: 'Cam', color: '#F97316' },
            { id: 'navy', name: 'Navy', color: '#0B1F4F' },
          ],
        }]}
        total={1}
      />,
    )
    expect(screen.getByText('Cam').style.color).toBe('rgb(16, 24, 40)')
    expect(screen.getByText('Navy').style.color).toBe('rgb(255, 255, 255)')
  })
})
