import React from 'react'
import { describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen } from '@testing-library/react'
import { useAuthStore } from '../auth/authStore'
import { useAuth } from '../auth/useAuth'
import { RoleGuard } from '../auth/RoleGuard'

function Controls({ onWrite }) {
  const { isReadOnly } = useAuth()
  return <><span data-testid="readonly">{String(isReadOnly)}</span><RoleGuard><button onClick={onWrite}>Ghi</button></RoleGuard></>
}

describe('read-only access', () => {
  it.each([[[], true], [['Reviewer'], false]])('roles %j have read-only %s', (roles, readOnly) => {
    useAuthStore.getState().setAuth('token', { roles })
    const onWrite = vi.fn()
    render(<Controls onWrite={onWrite} />)
    expect(screen.getByTestId('readonly')).toHaveTextContent(String(readOnly))
    const button = screen.queryByRole('button', { name: 'Ghi' })
    if (readOnly) {
      expect(button).not.toBeInTheDocument()
      expect(onWrite).not.toHaveBeenCalled()
    } else {
      fireEvent.click(button)
      expect(onWrite).toHaveBeenCalledOnce()
    }
  })
})
