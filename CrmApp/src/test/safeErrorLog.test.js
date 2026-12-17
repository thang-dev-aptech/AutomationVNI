import { describe, expect, it } from 'vitest'
import { safeErrorCode } from '../shared/utils/safeErrorLog'

describe('safeErrorCode', () => {
  it('chỉ trả mã HTTP hoặc mã lỗi, không trả đối tượng lỗi', () => {
    const axiosLike = { response: { status: 500 }, config: { headers: { Authorization: 'Bearer x' } } }
    expect(safeErrorCode(axiosLike)).toBe('HTTP 500')
    expect(safeErrorCode({ code: 'ERR_NETWORK', config: { headers: { Authorization: 'Bearer x' } } })).toBe('ERR_NETWORK')
    expect(safeErrorCode(new Error('boom'))).toBe('unknown')
    expect(safeErrorCode(undefined)).toBe('unknown')
  })
})
