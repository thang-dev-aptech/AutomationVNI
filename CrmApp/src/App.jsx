import React, { useEffect } from 'react'
import { Routes, Route, Navigate, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from './auth/useAuth'
import CrmLayout from './layouts/CrmLayout'
import LoginPage from './modules/auth/LoginPage'
import InboxPage from './modules/inbox/InboxPage'
import CustomersPage from './modules/customers/CustomersPage'
import TasksPage from './modules/tasks/TasksPage'
import CampaignsPage from './modules/campaigns/CampaignsPage'
import { useSettingsModal } from './shared/settings/useSettingsModal'

const LegacySettingsRoute = () => {
  const { openSettings } = useSettingsModal()
  const navigate = useNavigate()
  const location = useLocation()

  useEffect(() => {
    // Tiện ích Zalo mở /settings?tab=zalo-personal khi người dùng bấm Kết nối mà chưa có tab CRM.
    openSettings(new URLSearchParams(location.search).get('tab') || 'profile')
    navigate('/inbox', { replace: true })
  }, [openSettings, navigate, location.search])

  return null
}

const ProtectedRoute = () => {
  const { isAuthenticated } = useAuth()
  const location = useLocation()

  if (!isAuthenticated) {
    return <Navigate to="/login" state={{ from: location }} replace />
  }

  return <CrmLayout />
}

export const App = () => {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />

      <Route element={<ProtectedRoute />}>
        <Route index element={<Navigate to="/inbox" replace />} />
        <Route path="/inbox" element={<InboxPage />} />
        <Route path="/customers" element={<CustomersPage />} />
        <Route path="/customers/:id" element={<CustomersPage />} />
        <Route path="/tasks" element={<TasksPage />} />
        <Route path="/campaigns" element={<CampaignsPage />} />
        <Route path="/campaigns/new" element={<CampaignsPage />} />
        <Route path="/campaigns/:id" element={<CampaignsPage />} />
        <Route path="/campaigns/:id/edit" element={<CampaignsPage />} />
        <Route path="/settings" element={<LegacySettingsRoute />} />
      </Route>

      <Route path="*" element={<Navigate to="/inbox" replace />} />
    </Routes>
  )
}

export default App
