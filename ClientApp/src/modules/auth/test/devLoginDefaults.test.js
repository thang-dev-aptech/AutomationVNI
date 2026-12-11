import { describe, expect, it } from 'vitest'
import { getDevLoginDefaults } from '../devLoginDefaults'

describe('getDevLoginDefaults', () => {
  it('để trống email và mật khẩu khi không cấu hình', () => {
    expect(getDevLoginDefaults({ DEV: true })).toEqual({ email: '', password: '' })
  })

  it('cho phép tự điền qua biến môi trường VITE khi chạy dev', () => {
    expect(
      getDevLoginDefaults({ DEV: true, VITE_DEV_LOGIN_EMAIL: 'qa@vni.local', VITE_DEV_LOGIN_PASSWORD: 'Qa@123' }),
    ).toEqual({ email: 'qa@vni.local', password: 'Qa@123' })
  })

  it('luôn để trống ở bản production', () => {
    expect(
      getDevLoginDefaults({ DEV: false, VITE_DEV_LOGIN_EMAIL: 'qa@vni.local', VITE_DEV_LOGIN_PASSWORD: 'x' }),
    ).toEqual({ email: '', password: '' })
  })
})
