import React, { useEffect, useState } from 'react'
import { Link, Navigate, useLocation, useParams } from 'react-router-dom'
import { useAuth } from '../../auth/useAuth'
import campaignApi from './api/campaignApi'
import { errorText } from './campaignText'
import CampaignDetail from './components/CampaignDetail'
import CampaignForm from './components/CampaignForm'
import CampaignList from './components/CampaignList'
import './campaigns.css'

function CampaignEdit({ id, reason }) {
  const [result, setResult] = useState({ detail: null, error: '' })
  const [attempt, setAttempt] = useState(0)
  useEffect(() => {
    let live = true
    campaignApi.get(id)
      .then((detail) => { if (live) setResult({ detail, error: '' }) })
      .catch((failure) => { if (live) setResult({ detail: null, error: errorText(failure) }) })
    return () => { live = false }
  }, [id, attempt])
  if (result.error) return <p className="crm-campaign-alert" role="alert">{result.error} <Link to="/campaigns">Về danh sách</Link></p>
  if (!result.detail) return <p role="status">Đang tải…</p>
  return <CampaignForm detail={result.detail} reason={reason}
    onReload={() => { setResult({ detail: null, error: '' }); setAttempt((n) => n + 1) }} />
}

// /campaigns, /campaigns/new, /campaigns/:id, /campaigns/:id/edit
export const CampaignsFeature = () => {
  const { id } = useParams()
  const location = useLocation()
  const { canManage } = useAuth()
  const isNew = location.pathname.endsWith('/new')
  const isEdit = !!id && location.pathname.endsWith('/edit')

  if ((isNew || isEdit) && !canManage) return <Navigate to={id ? `/campaigns/${id}` : '/campaigns'} replace />

  return (
    <div className="crm-campaigns">
      {isNew && <CampaignForm key="new" />}
      {isEdit && <CampaignEdit key={id} id={id} reason={location.state?.reason} />}
      {!id && !isNew && <CampaignList canManage={canManage} />}
      {id && !isEdit && <CampaignDetail key={id} id={id} />}
    </div>
  )
}

export default CampaignsFeature
