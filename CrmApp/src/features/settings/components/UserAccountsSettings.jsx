import React, { useCallback, useEffect, useRef, useState } from 'react'
import Button from '../../../shared/components/Button'
import ConfirmDialog from '../../../shared/components/ConfirmDialog'
import { usersApi } from '../api/settingsApi'

const ROLE_INFO = {
  Admin: ['Admin', 'Quản lý tài khoản và toàn bộ chức năng CRM.'],
  ContentManager: ['Quản lý nội dung', 'Quản lý nội dung, thẻ, phân chia và nhập dữ liệu.'],
  Reviewer: ['Chăm sóc khách', 'Chăm sóc hội thoại và hồ sơ khách hàng.'],
  Viewer: ['Chỉ xem', 'Chỉ xem danh sách và hội thoại.'],
}
const roles = Object.keys(ROLE_INFO)
const ROLE_PRIORITY = ['Admin', 'ContentManager', 'Reviewer', 'Viewer']
const getError = (error) => error?.response?.data?.message || 'Có lỗi xảy ra. Vui lòng thử lại.'
const matchesFieldError = (message, field) => {
  const text = message.toLocaleLowerCase('vi')
  return field === 'password' ? text.includes('mật khẩu') : field === 'email' ? text.includes('email') : field === 'role' ? text.includes('vai trò') : text.includes('họ tên')
}
const isFieldError = (message) => ['name', 'email', 'role', 'password'].some((field) => matchesFieldError(message, field))

export default function UserAccountsSettings({ currentUser, onDirtyChange }) {
  const [rows, setRows] = useState([])
  const [isLoading, setIsLoading] = useState(true)
  const [form, setForm] = useState(null)
  const [secret, setSecret] = useState('')
  const [showSecret, setShowSecret] = useState(false)
  const [formError, setFormError] = useState('')
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState(null)
  const [pageError, setPageError] = useState('')
  const [copyFeedback, setCopyFeedback] = useState('')
  const formWrapRef = useRef(null)
  const firstFieldRef = useRef(null)
  const returnFocusRef = useRef(null)
  const formVersionRef = useRef(0)
  const mountedRef = useRef(true)
  const pendingOpenRef = useRef(null)

  const dirty = Boolean(form && (
    form.mode === 'create'
      ? form.fullName !== '' || form.email !== '' || form.role !== 'Viewer' || secret !== ''
      : form.mode === 'edit'
        ? form.fullName !== form.initialFullName || form.role !== form.initialRole
        : secret !== ''
  ))
  useEffect(() => onDirtyChange?.(dirty), [dirty, onDirtyChange])

  const refresh = useCallback(async () => {
    try {
      const data = await usersApi.adminList()
      if (mountedRef.current) { setRows(data); setPageError('') }
    } catch (e) { if (mountedRef.current) setPageError(getError(e)) }
  }, [])
  useEffect(() => {
    let active = true
    usersApi.adminList().then((data) => { if (active) setRows(data) })
      .catch((error) => { if (active) setPageError(getError(error)) })
      .finally(() => { if (active) setIsLoading(false) })
    return () => { active = false }
  }, [])
  useEffect(() => {
    mountedRef.current = true
    return () => { mountedRef.current = false }
  }, [])

  const focusForm = () => setTimeout(() => {
    const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)')?.matches
    formWrapRef.current?.scrollIntoView?.({ behavior: reduced ? 'auto' : 'smooth', block: 'start' })
    firstFieldRef.current?.focus()
  }, 0)
  const closeForm = () => {
    formVersionRef.current++
    setForm(null); setSecret(''); setShowSecret(false); setFormError(''); setCopyFeedback('')
    setTimeout(() => returnFocusRef.current?.focus(), 0)
  }
  const openCreate = (trigger) => {
    if (busy) return
    returnFocusRef.current = trigger
    formVersionRef.current++
    setForm({ mode: 'create', fullName: '', email: '', role: 'Viewer' }); setSecret(''); setShowSecret(false); setFormError(''); setCopyFeedback(''); focusForm()
  }
  const openEdit = (row, trigger) => {
    if (busy) return
    returnFocusRef.current = trigger
    formVersionRef.current++
    setForm({ mode: 'edit', id: row.id, fullName: row.fullName, email: row.email, role: row.role, initialFullName: row.fullName, initialRole: row.role })
    setSecret(''); setShowSecret(false); setFormError(''); setCopyFeedback(''); focusForm()
  }
  const openReset = (row, trigger) => {
    if (busy) return
    returnFocusRef.current = trigger
    formVersionRef.current++
    setForm({ mode: 'reset', id: row.id, fullName: row.fullName, email: row.email }); setSecret(''); setShowSecret(false); setFormError(''); setCopyFeedback(''); focusForm()
  }
  const requestOpen = (action, event) => {
    if (busy) return
    const trigger = event.currentTarget
    if (dirty) {
      pendingOpenRef.current = () => action(trigger)
      setConfirm({ kind: 'discard-form' })
    } else {
      action(trigger)
    }
  }
  const discardAndOpen = () => {
    const action = pendingOpenRef.current
    pendingOpenRef.current = null
    setConfirm(null)
    action?.()
  }
  const randomPassword = () => {
    const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    const limit = Math.floor(256 / chars.length) * chars.length
    const output = []
    while (output.length < 14) {
      const bytes = crypto.getRandomValues(new Uint8Array(24))
      for (const byte of bytes) {
        if (byte < limit) output.push(chars[byte % chars.length])
        if (output.length === 14) break
      }
    }
    setSecret(`Vni${output.join('')}7`)
    setShowSecret(true)
    setCopyFeedback('')
  }
  const copyPassword = async () => {
    try {
      if (!navigator.clipboard?.writeText) throw new Error('clipboard-unavailable')
      await navigator.clipboard.writeText(secret)
      setCopyFeedback('Đã sao chép')
    } catch {
      setCopyFeedback('Trình duyệt không cho phép sao chép mật khẩu.')
    }
  }
  const submit = async (event) => {
    event.preventDefault(); setBusy(true); setFormError('')
    const formVersion = formVersionRef.current
    const submittedForm = form
    let saved = false
    try {
      if (submittedForm.mode === 'create') await usersApi.create({ fullName: submittedForm.fullName, email: submittedForm.email, password: secret, role: submittedForm.role })
      else await usersApi.update(submittedForm.id, { fullName: submittedForm.fullName, role: submittedForm.role })
      saved = true
    } catch (e) {
      if (mountedRef.current && formVersionRef.current === formVersion) setFormError(getError(e))
    } finally { if (mountedRef.current) setBusy(false) }
    // Mở khoá các nút trước khi đóng để focus trả về được nút đã mở biểu mẫu.
    if (!saved || !mountedRef.current) return
    if (formVersionRef.current === formVersion) closeForm()
    await refresh()
  }
  const confirmAction = async () => {
    const action = confirm
    if (action.kind === 'discard-form') { discardAndOpen(); return }
    setConfirm(null); setBusy(true); setPageError('')
    const formVersion = formVersionRef.current
    let saved = false
    try {
      if (action.kind === 'lock') await usersApi.lock(action.row.id)
      if (action.kind === 'unlock') await usersApi.unlock(action.row.id)
      if (action.kind === 'reset') await usersApi.resetPassword(action.row.id, secret)
      saved = true
    } catch (e) {
      if (action.kind === 'reset' && mountedRef.current && formVersionRef.current === formVersion) setFormError(getError(e))
      else if (mountedRef.current) setPageError(getError(e))
    } finally { if (mountedRef.current) setBusy(false) }
    if (!saved || !mountedRef.current) return
    if (action.kind === 'reset' && formVersionRef.current === formVersion) closeForm()
    await refresh()
  }

  return <section className="crm-account-settings">
    <header className="crm-account-settings-header"><div><h3>Tài khoản</h3><p>Quản lý quyền truy cập CRM và Auto.</p></div>
      <Button type="button" variant="primary" size="sm" disabled={busy} onClick={(event) => requestOpen(openCreate, event)}>Tạo tài khoản</Button></header>
    {pageError && <p role="alert" className="crm-account-error">{pageError}</p>}
    {form && <div className="crm-account-form-wrap" ref={formWrapRef}>
      <form onSubmit={form.mode === 'reset' ? (e) => { e.preventDefault(); if (!busy) { setFormError(''); setConfirm({ kind: 'reset', row: form }) } } : submit}>
      <h4>{form.mode === 'create' ? 'Tạo tài khoản' : form.mode === 'edit' ? 'Sửa tài khoản' : 'Đặt lại mật khẩu'}</h4>
      {form.mode !== 'reset' && <label>Họ tên<input ref={firstFieldRef} className="crm-form-input" maxLength={200} required disabled={busy} value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} />{formError && matchesFieldError(formError, 'name') && <small role="alert">{formError}</small>}</label>}
      {form.mode === 'create' && <label>Email<input className="crm-form-input" type="email" autoComplete="off" required disabled={busy} value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} />{formError && matchesFieldError(formError, 'email') && <small role="alert">{formError}</small>}</label>}
      {form.mode !== 'reset' && <label>Vai trò<select className="crm-form-input" disabled={busy || (form.mode === 'edit' && String(form.id).toLowerCase() === String(currentUser?.id || currentUser?.userId || '').toLowerCase())} value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value })}>{roles.map((role) => <option key={role} value={role}>{ROLE_INFO[role][0]} — {ROLE_INFO[role][1]}</option>)}</select>{formError && matchesFieldError(formError, 'role') && <small role="alert">{formError}</small>}</label>}
      {(form.mode === 'create' || form.mode === 'reset') && <div className="crm-account-password-field">
        <label htmlFor="crm-account-password">{form.mode === 'reset' ? 'Mật khẩu mới' : 'Mật khẩu ban đầu'}</label>
        <input ref={form.mode === 'reset' ? firstFieldRef : null} id="crm-account-password" aria-label={form.mode === 'reset' ? 'Mật khẩu mới' : 'Mật khẩu ban đầu'} className="crm-form-input" type={showSecret ? 'text' : 'password'} autoComplete="new-password" required disabled={busy} value={secret} onChange={(e) => { setSecret(e.target.value); setCopyFeedback('') }} />
        <div className="crm-account-actions">
          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={() => setShowSecret((x) => !x)}>{showSecret ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}</Button>
          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={randomPassword}>Tạo mật khẩu ngẫu nhiên</Button>
          <Button type="button" variant="secondary" size="sm" onClick={copyPassword} disabled={busy || !secret}>Sao chép</Button>
        </div>
        {copyFeedback && <small role="status">{copyFeedback}</small>}
        <small>Mật khẩu cần ít nhất 8 ký tự và một chữ số.</small>{formError && matchesFieldError(formError, 'password') && <small role="alert">{formError}</small>}
      </div>}
      {formError && !isFieldError(formError) && <p role="alert" className="crm-account-error">{formError}</p>}
      <div className="crm-account-actions"><Button variant="primary" size="sm" type="submit" disabled={busy}>{form.mode === 'reset' ? 'Tiếp tục' : 'Lưu'}</Button><Button type="button" variant="secondary" size="sm" disabled={busy} onClick={closeForm}>Huỷ</Button></div>
    </form></div>}
    <div className="crm-account-list">{rows.map((row) => {
      const self = String(row.id).toLowerCase() === String(currentUser?.id || currentUser?.userId || '').toLowerCase()
      const role = ROLE_PRIORITY.find((name) => row.roles?.includes(name)) || row.role || ''
      return <article className="crm-account-row" key={row.id}>
        <div className="crm-account-person"><strong>{row.fullName}</strong><span>{row.email}</span>
          <span>{ROLE_INFO[role]?.[0] || role} · {row.isActive ? 'Đang hoạt động' : 'Bị khoá'}</span>
          <small>{ROLE_INFO[role]?.[1]}</small></div>
        <div className="crm-account-actions"><Button type="button" variant="secondary" size="sm" disabled={busy} onClick={(event) => requestOpen((trigger) => openEdit(row, trigger), event)}>Sửa</Button>
          {!self && <Button type="button" variant="secondary" size="sm" disabled={busy}
            onClick={() => setConfirm({ kind: row.isActive ? 'lock' : 'unlock', row })}>{row.isActive ? 'Khoá' : 'Mở khoá'}</Button>}
          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={(event) => requestOpen((trigger) => openReset(row, trigger), event)}>Đặt lại mật khẩu</Button></div>
      </article>
    })}</div>
    {!isLoading && rows.length === 0 && <p className="crm-account-empty">Chưa có tài khoản nào.</p>}
    {isLoading && <p role="status">Đang tải tài khoản…</p>}
    {confirm && <ConfirmDialog title={confirm.kind === 'discard-form' ? 'Bỏ thay đổi chưa lưu?' : confirm.kind === 'lock' ? 'Khoá tài khoản?' : confirm.kind === 'unlock' ? 'Mở khoá tài khoản?' : 'Đặt lại mật khẩu?'}
      variant={confirm.kind === 'discard-form' ? 'danger' : 'primary'} confirmLabel={confirm.kind === 'discard-form' ? 'Bỏ thay đổi' : 'Xác nhận'} onCancel={() => { setConfirm(null); pendingOpenRef.current = null }} onConfirm={confirmAction}>
      <p>{confirm.kind === 'discard-form' ? 'Đang có thay đổi tài khoản chưa được lưu. Mở biểu mẫu khác sẽ bỏ các thay đổi này.' : confirm.kind === 'reset' ? `Đặt mật khẩu mới cho ${confirm.row.email}?` : `${confirm.kind === 'lock' ? 'Khoá' : 'Mở khoá'} ${confirm.row.email}?`}</p>
    </ConfirmDialog>}
  </section>
}
