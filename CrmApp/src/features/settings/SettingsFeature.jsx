import React, { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../auth/useAuth'
import Badge from '../../shared/components/Badge'
import Icon from '../../shared/components/Icon'
import TagsSettings from './components/TagsSettings'
import AutoAssignSettings from './components/AutoAssignSettings'
import QuickReplySettings from './components/QuickReplySettings'
import UserAccountsSettings from './components/UserAccountsSettings'
import ZaloPersonalSettings from './components/ZaloPersonalSettings'
import MyZaloPersonal from './components/MyZaloPersonal'
import { zaloPersonalApi } from './api/settingsApi'
import './SettingsFeature.css'

export const SettingsFeature = ({ activeTab: requestedTab = 'profile', onTabChange, onDirtyChange }) => {
  const { user, roles, canManage, isAdmin } = useAuth()
  const [localActiveTab, setLocalActiveTab] = useState(requestedTab)
  const activeTab = onTabChange ? requestedTab : localActiveTab
  const [visitedTabs, setVisitedTabs] = useState(() => new Set([requestedTab]))
  const [dirtyTabs, setDirtyTabs] = useState({})
  const setTabDirty = useCallback((tab, dirty) => {
    setDirtyTabs((prev) => {
      if (prev[tab] === dirty) return prev
      return { ...prev, [tab]: dirty }
    })
  }, [])
  const setActiveTab = (tab) => {
    setVisitedTabs((prev) => new Set(prev).add(tab))
    setLocalActiveTab(tab)
    onTabChange?.(tab)
  }

  useEffect(() => onDirtyChange?.(Object.values(dirtyTabs).some(Boolean)), [dirtyTabs, onDirtyChange])

  // Chỉ hiện mục Zalo cá nhân khi máy chủ đang bật tính năng (tắt thì trả 404).
  const [zaloPersonal, setZaloPersonal] = useState(null)
  const [zaloChecked, setZaloChecked] = useState(false)
  useEffect(() => {
    if (!isAdmin) return undefined
    let active = true
    zaloPersonalApi.accounts()
      .then((data) => { if (active) setZaloPersonal(data) })
      .catch((error) => { if (active && error?.response && error.response.status !== 404) setZaloPersonal({ accounts: [], now: Date.now(), clockOffset: 0, error: true }) })
      .finally(() => { if (active) setZaloChecked(true) })
    return () => { active = false }
  }, [isAdmin])
  // Người không phải Admin chỉ thấy mục "Zalo cá nhân của tôi" khi được cấp quyền Ghép Zalo cá nhân.
  const [staffCanPair, setStaffCanPair] = useState(false)
  useEffect(() => {
    if (isAdmin || !user) return undefined
    let active = true
    zaloPersonalApi.permissions()
      .then((value) => { if (active) setStaffCanPair(Boolean(value?.canPair)) })
      .catch(() => { if (active) setStaffCanPair(false) })
      .finally(() => { if (active) setZaloChecked(true) })
    return () => { active = false }
  }, [isAdmin, user])
  const showStaffZalo = !isAdmin && staffCanPair
  const showZaloPersonal = (isAdmin && zaloPersonal) || showStaffZalo
  const hideZaloPersonal = useCallback(() => {
    setZaloPersonal(null)
    setStaffCanPair(false)
    setLocalActiveTab('profile')
    setVisitedTabs((prev) => new Set(prev).add('profile'))
    onTabChange?.('profile')
  }, [onTabChange])
  // Mở thẳng mục Zalo cá nhân (từ tiện ích) mà người này không có mục đó: về Thông tin tài khoản thay vì để trống.
  useEffect(() => {
    if (activeTab !== 'zalo-personal' || !zaloChecked || showZaloPersonal) return undefined
    const t = setTimeout(hideZaloPersonal, 0)
    return () => clearTimeout(t)
  }, [activeTab, zaloChecked, showZaloPersonal, hideZaloPersonal])

  return (
    <div className="crm-settings-feature">
      <div className="crm-settings-grid">
        {/* Navigation tabs */}
        <div className="crm-settings-menu">
          <button
            type="button"
            className={`crm-settings-tab ${activeTab === 'profile' ? 'active' : ''}`}
            onClick={() => setActiveTab('profile')}
            data-testid="tab-profile"
          >
            Thông tin tài khoản
          </button>
          {isAdmin && <button type="button" className={`crm-settings-tab ${activeTab === 'accounts' ? 'active' : ''}`}
            onClick={() => setActiveTab('accounts')} data-testid="tab-accounts">Tài khoản</button>}

          <button
            type="button"
            className={`crm-settings-tab ${activeTab === 'tags' ? 'active' : ''}`}
            onClick={() => setActiveTab('tags')}
            data-testid="tab-tags"
          >
            Cấu hình Tag {!canManage && <Icon name="lock" size={14} />}
          </button>

          <button
            type="button"
            className={`crm-settings-tab ${activeTab === 'routing' ? 'active' : ''}`}
            onClick={() => setActiveTab('routing')}
            data-testid="tab-routing"
          >
            Phân chia tự động {!canManage && <Icon name="lock" size={14} />}
          </button>

          <button
            type="button"
            className={`crm-settings-tab ${activeTab === 'quick-replies' ? 'active' : ''}`}
            onClick={() => setActiveTab('quick-replies')}
            data-testid="tab-quick-replies"
          >
            Tin nhắn nhanh
          </button>
          {showZaloPersonal && <button type="button" className={`crm-settings-tab ${activeTab === 'zalo-personal' ? 'active' : ''}`}
            onClick={() => setActiveTab('zalo-personal')} data-testid="tab-zalo-personal">Zalo cá nhân</button>}
        </div>

        {/* Content */}
        <div className="crm-settings-card">
          {visitedTabs.has('profile') && (
            <div data-testid="settings-profile-pane" hidden={activeTab !== 'profile'}>
              <h3 style={{ margin: '0 0 16px', fontSize: '17px', fontWeight: '700' }}>Hồ sơ nhân sự CRM</h3>
              <div style={{ display: 'flex', flexDirection: 'column', gap: '14px', maxWidth: '480px' }}>
                <div>
                  <label className="crm-form-label">Email tài khoản:</label>
                  <input type="text" className="crm-form-input" disabled value={user?.email || ''} />
                </div>
                <div>
                  <label className="crm-form-label">Tên hiển thị:</label>
                  <input type="text" className="crm-form-input" disabled value={user?.userName || user?.displayName || ''} />
                </div>
                <div>
                  <label className="crm-form-label">Vai trò trong hệ thống:</label>
                  <div style={{ display: 'flex', gap: '8px', marginTop: '6px' }}>
                    {roles.map((r) => (
                      <Badge key={r} variant="primary" size="md">
                        {r}
                      </Badge>
                    ))}
                  </div>
                </div>
                <div>
                  <label className="crm-form-label">Quyền hạn:</label>
                  <p style={{ fontSize: '13px', color: 'var(--crm-text-muted)', margin: '4px 0 0' }}>
                    {canManage
                      ? 'Toàn quyền quản trị: Quản lý khách hàng, cấu hình tag, tự chia, nhập CSV & xuất dữ liệu.'
                      : roles.includes('Reviewer')
                        ? 'Chăm sóc khách hàng: Trả lời, ghi chú, trạng thái, tạo khách tay, gộp hồ sơ.'
                        : 'Chỉ đọc (Viewer): Xem danh sách khách hàng và hội thoại.'}
                  </p>
                </div>
              </div>
            </div>
          )}

          {visitedTabs.has('tags') && (
            <div data-testid="settings-tags-pane" hidden={activeTab !== 'tags'}>
            <TagsSettings canManage={canManage} onDirtyChange={(dirty) => setTabDirty('tags', dirty)} />
            </div>
          )}

          {visitedTabs.has('routing') && (
            <div data-testid="settings-routing-pane" hidden={activeTab !== 'routing'}>
            <AutoAssignSettings canManage={canManage} onDirtyChange={(dirty) => setTabDirty('routing', dirty)} />
            </div>
          )}

          {visitedTabs.has('quick-replies') && <div hidden={activeTab !== 'quick-replies'}><QuickReplySettings canManage={canManage}
            onDirtyChange={(dirty) => setTabDirty('quick-replies', dirty)} /></div>}
          {isAdmin && visitedTabs.has('accounts') && <div hidden={activeTab !== 'accounts'}><UserAccountsSettings currentUser={user} onDirtyChange={(dirty) => setTabDirty('accounts', dirty)} /></div>}
          {isAdmin && zaloPersonal && visitedTabs.has('zalo-personal') && <div hidden={activeTab !== 'zalo-personal'}><ZaloPersonalSettings initial={zaloPersonal} active={activeTab === 'zalo-personal'} onDisabled={hideZaloPersonal} /></div>}
          {showStaffZalo && visitedTabs.has('zalo-personal') && <div hidden={activeTab !== 'zalo-personal'}><MyZaloPersonal active={activeTab === 'zalo-personal'} onDisabled={hideZaloPersonal} /></div>}
        </div>
      </div>
    </div>
  )
}

export default SettingsFeature
