import { describe, expect, it } from 'vitest'
import { safeHttpUrl } from '../shared/utils/safeUrl'

describe('safeHttpUrl', () => {
  it('chỉ nhận http/https tuyệt đối', () => {
    expect(safeHttpUrl('https://cdn.example.com/a.jpg')).toBe('https://cdn.example.com/a.jpg')
    expect(safeHttpUrl('HTTP://cdn.example.com/a')).toBe('HTTP://cdn.example.com/a')
    for (const bad of ['//evil.test/a.jpg', '/relative.jpg', 'javascript:alert(1)', 'data:text/html,x', 'file:///etc/passwd',
      ' https://x.test/a', 'ftp://x.test/a', '', null, undefined, 42, `https://x.test/${'a'.repeat(2048)}`]) {
      expect(safeHttpUrl(bad)).toBeNull()
    }
  })
})
