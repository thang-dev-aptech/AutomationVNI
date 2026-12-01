import React from 'react'
import { describe, it, expect } from 'vitest'
import { render, screen } from '@testing-library/react'
import { contrastRatio, readableTextColor, whiteTextBackground } from '../shared/utils/color'
import InboxList from '../features/inbox/components/InboxList'

const BACKGROUNDS = ['#0EA5E9', '#F97316', '#EC4899', '#10B981', '#607D8B', '#8B5CF6', '#F59E0B', '#FFFFFF', '#0B1F4F']

const hexToRgb = (hex) => {
  const n = hex.replace('#', '')
  return `rgb(${parseInt(n.slice(0, 2), 16)}, ${parseInt(n.slice(2, 4), 16)}, ${parseInt(n.slice(4, 6), 16)})`
}

describe('CRM-UX-01 tag contrast', () => {
  it('readableTextColor luôn đạt ít nhất 4.5:1, kể cả nền tầm trung', () => {
    for (const background of BACKGROUNDS) {
      const chosen = readableTextColor(background)
      expect(contrastRatio(chosen, background)).toBeGreaterThanOrEqual(4.5)
    }
  })

  it('whiteTextBackground: chữ trắng luôn đạt 4.5:1, giữ nguyên màu đã đủ tối', () => {
    for (const background of BACKGROUNDS) {
      expect(contrastRatio('#FFFFFF', whiteTextBackground(background))).toBeGreaterThanOrEqual(4.5)
    }
    expect(whiteTextBackground('#0B1F4F')).toBe('#0B1F4F')
    expect(whiteTextBackground('#f59e0b')).not.toBe('#F59E0B')
    expect(whiteTextBackground('không phải màu')).toBe('#475467')
  })

  it('chip tag trên danh sách dùng chữ trắng và nền đủ tương phản', () => {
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
    const cam = screen.getByText('Cam')
    expect(cam.style.color).toBe('rgb(255, 255, 255)')
    expect(cam.style.backgroundColor).toBe(hexToRgb(whiteTextBackground('#F97316')))
    expect(screen.getByText('Navy').style.backgroundColor).toBe('rgb(11, 31, 79)')
  })
})
