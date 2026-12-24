import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import MessageAttachments from '../features/inbox/components/MessageAttachments'
import { readAttachments } from '../features/inbox/components/messageAttachments'

const zalo = (type, payload) => JSON.stringify([{ type, payload }])
const FULL = 'https://photo.example/full.jpg'
const THUMB = 'https://photo.example/thumb.jpg'

describe('readAttachments', () => {
  it('đọc dạng Zalo và dạng Facebook', () => {
    expect(readAttachments(zalo('image', { url: FULL, thumbnail_url: THUMB, title: '' })))
      .toEqual([{ kind: 'image', url: FULL, preview: THUMB, title: '' }])
    expect(readAttachments({ data: [{ mime_type: 'image/jpeg', image_data: { url: FULL } }, { mime_type: 'application/pdf', name: 'a.pdf', file_url: 'https://f.example/a.pdf' }] }))
      .toEqual([{ kind: 'image', url: FULL, preview: null, title: '' }, { kind: 'file', url: 'https://f.example/a.pdf', preview: null, title: 'a.pdf' }])
  })

  it('dữ liệu hỏng thì bỏ, địa chỉ không phải http/https thì không dùng', () => {
    for (const bad of [null, '', '{', '"x"', '{}', '[null, 1]']) expect(readAttachments(bad)).toEqual([])
    expect(readAttachments(zalo('image', { url: 'javascript:alert(1)', thumbnail_url: 'data:image/png;base64,AA' })))
      .toEqual([{ kind: 'image', url: null, preview: null, title: '' }])
  })
})

describe('MessageAttachments', () => {
  it('hiện ảnh nhỏ, bấm mở ảnh gốc ở thẻ mới', () => {
    render(<MessageAttachments json={zalo('image', { url: FULL, thumbnail_url: THUMB })} />)
    const image = screen.getByRole('img', { name: 'Hình ảnh' })
    expect(image).toHaveAttribute('src', THUMB)
    expect(image).toHaveAttribute('referrerpolicy', 'no-referrer')
    const link = screen.getByRole('link')
    expect(link).toHaveAttribute('href', FULL)
    expect(link).toHaveAttribute('rel', 'noopener noreferrer')
  })

  it('ảnh nhỏ hỏng thì thử ảnh gốc, hỏng nữa thì còn chữ để mở', () => {
    render(<MessageAttachments json={zalo('image', { url: FULL, thumbnail_url: THUMB })} />)
    fireEvent.error(screen.getByRole('img'))
    expect(screen.getByRole('img')).toHaveAttribute('src', FULL)
    fireEvent.error(screen.getByRole('img'))
    expect(screen.queryByRole('img')).toBeNull()
    expect(screen.getByRole('link', { name: 'Hình ảnh: bấm để mở' })).toHaveAttribute('href', FULL)
  })

  it('tệp, liên kết và nhãn dán hiện thành chữ; không lặp tên đã có trong tin', () => {
    const { rerender } = render(<MessageAttachments json={zalo('file', { url: 'https://f.example/a.pdf', title: 'a.pdf' })} />)
    expect(screen.getByRole('link', { name: 'Tệp: a.pdf' })).toBeInTheDocument()
    rerender(<MessageAttachments json={zalo('link', { url: 'https://w.example/', thumbnail_url: THUMB, title: 'Trang chủ' })} text="Trang chủ" />)
    expect(screen.getByRole('link', { name: 'Liên kết' })).toBeInTheDocument()
    rerender(<MessageAttachments json={zalo('sticker', {})} />)
    expect(screen.getByText('Nhãn dán')).toBeInTheDocument()
  })

  it('tin không có tệp thì không vẽ gì', () => {
    const { container } = render(<MessageAttachments json={null} text="Chào" />)
    expect(container).toBeEmptyDOMElement()
  })
})
