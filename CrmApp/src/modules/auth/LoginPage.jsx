import React, { useState } from 'react'
import { useNavigate, useLocation } from 'react-router-dom'
import { useAuth } from '../../auth/useAuth'
import Button from '../../shared/components/Button'
import { getDevLoginDefaults } from './devLoginDefaults'
import './LoginPage.css'

const LOGIN_DEFAULTS = getDevLoginDefaults()

export const LoginPage = () => {
  const [email, setEmail] = useState(LOGIN_DEFAULTS.email)
  const [password, setPassword] = useState(LOGIN_DEFAULTS.password)
  const [showPassword, setShowPassword] = useState(false)
  const [errorMsg, setErrorMsg] = useState('')
  const [submitting, setSubmitting] = useState(false)

  const { login } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const from = location.state?.from?.pathname || '/inbox'

  const handleSubmit = async (e) => {
    e.preventDefault()
    setErrorMsg('')

    if (!email.trim() || !password) {
      setErrorMsg('Vui lòng nhập đầy đủ email và mật khẩu')
      return
    }

    setSubmitting(true)
    try {
      await login({ email: email.trim(), password })
      navigate(from, { replace: true })
    } catch (err) {
      const msg =
        err?.response?.data?.message ||
        err?.message ||
        'Đăng nhập không thành công. Vui lòng kiểm tra lại thông tin.'
      setErrorMsg(msg)
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <div className="crm-login-container">
      <div className="crm-login-card">
        <div className="crm-login-header">
          <div className="crm-login-logo">CRM</div>
          <h2 className="crm-login-title">Đăng nhập VNI CRM</h2>
          <p className="crm-login-subtitle">Hộp thư hợp nhất & Quản lý khách hàng</p>
        </div>

        {errorMsg && (
          <div className="crm-alert-error" role="alert" data-testid="login-error-alert">
            <span>{errorMsg}</span>
          </div>
        )}

        <form onSubmit={handleSubmit} data-testid="login-form">
          <div className="crm-form-group">
            <label className="crm-form-label" htmlFor="email-input">
              Email tài khoản
            </label>
            <input
              id="email-input"
              data-testid="email-input"
              type="email"
              className="crm-form-input"
              placeholder="admin@vni.local hoặc nhân viên..."
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              disabled={submitting}
              autoComplete="username"
              required
            />
          </div>

          <div className="crm-form-group">
            <label className="crm-form-label" htmlFor="password-input">
              Mật khẩu
            </label>
            <div className="crm-password-field">
              <input
                id="password-input"
                data-testid="password-input"
                type={showPassword ? 'text' : 'password'}
                className="crm-form-input"
                placeholder="Nhập mật khẩu..."
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                disabled={submitting}
                autoComplete="current-password"
                required
              />
              <button
                type="button"
                className="crm-password-toggle"
                aria-label={showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                onClick={() => setShowPassword((prev) => !prev)}
              >
                {showPassword ? 'Ẩn' : 'Hiện'}
              </button>
            </div>
          </div>

          <p className="crm-login-help">Quên mật khẩu? Liên hệ quản trị viên</p>

          <Button
            type="submit"
            variant="accent"
            size="lg"
            style={{ width: '100%', marginTop: '8px' }}
            isLoading={submitting}
            disabled={submitting}
            data-testid="login-submit-btn"
          >
            {submitting ? 'Đang đăng nhập…' : 'Đăng nhập'}
          </Button>
        </form>
      </div>
    </div>
  )
}

export default LoginPage
