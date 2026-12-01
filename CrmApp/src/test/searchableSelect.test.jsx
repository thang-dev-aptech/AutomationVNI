import React, { useState } from 'react'
import { describe, it, expect, vi } from 'vitest'
import { render, screen, fireEvent, within } from '@testing-library/react'
import SearchableSelect from '../shared/components/SearchableSelect'

function Controlled({ onChange = () => {}, initial = '' }) {
  const [value, setValue] = useState(initial)
  return (
    <SearchableSelect
      aria-label="Phụ trách"
      data-testid="native"
      value={value}
      onChange={(e) => {
        onChange(e.target.value)
        setValue(e.target.value)
      }}
    >
      <option value="">Mọi người</option>
      <option value="u1">Nguyễn Văn Đức</option>
      <option value="u2">Trần Thị Hương</option>
      <option value="u3" disabled>Lê Minh (nghỉ)</option>
    </SearchableSelect>
  )
}

const listbox = () => screen.getByRole('listbox')
const optionNames = () => within(listbox()).getAllByRole('option').map((o) => o.textContent)

describe('SearchableSelect', () => {
  it('hiện nhãn của giá trị đang chọn và giữ select gốc ẩn mang data-testid', () => {
    render(<Controlled initial="u2" />)
    expect(screen.getByRole('combobox', { name: 'Phụ trách' })).toHaveValue('Trần Thị Hương')
    expect(screen.getByTestId('native')).toHaveValue('u2')
    expect(screen.getByTestId('native')).not.toBeVisible()
  })

  it('gõ không dấu vẫn lọc được tên có dấu', () => {
    render(<Controlled />)
    const input = screen.getByRole('combobox', { name: 'Phụ trách' })
    fireEvent.click(input)
    fireEvent.change(input, { target: { value: 'duc' } })
    expect(optionNames()).toEqual(['Nguyễn Văn Đức'])
    fireEvent.change(input, { target: { value: 'không có ai' } })
    expect(screen.getByText('Không có kết quả phù hợp')).toBeInTheDocument()
  })

  it('bấm vào mục gọi onChange với e.target.value như select gốc', () => {
    const onChange = vi.fn()
    render(<Controlled onChange={onChange} />)
    const input = screen.getByRole('combobox', { name: 'Phụ trách' })
    fireEvent.click(input)
    fireEvent.click(within(listbox()).getByRole('option', { name: 'Trần Thị Hương' }))
    expect(onChange).toHaveBeenCalledWith('u2')
    expect(input).toHaveValue('Trần Thị Hương')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
  })

  it('bàn phím: ↓ mở, ↓ chuyển mục, Enter chọn; bỏ qua mục bị khoá', () => {
    const onChange = vi.fn()
    render(<Controlled onChange={onChange} initial="u2" />)
    const input = screen.getByRole('combobox', { name: 'Phụ trách' })
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    expect(input).toHaveAttribute('aria-expanded', 'true')
    fireEvent.keyDown(input, { key: 'ArrowDown' }) // u3 bị khoá → giữ ở u2
    fireEvent.keyDown(input, { key: 'ArrowUp' })
    expect(input.getAttribute('aria-activedescendant')).toBeTruthy()
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onChange).toHaveBeenCalledWith('u1')
  })

  it('Esc đóng danh sách và giữ nguyên giá trị cũ', () => {
    const onChange = vi.fn()
    render(<Controlled onChange={onChange} initial="u1" />)
    const input = screen.getByRole('combobox', { name: 'Phụ trách' })
    fireEvent.click(input)
    fireEvent.change(input, { target: { value: 'huong' } })
    fireEvent.keyDown(input, { key: 'Escape' })
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    expect(input).toHaveValue('Nguyễn Văn Đức')
    expect(onChange).not.toHaveBeenCalled()
  })
})
