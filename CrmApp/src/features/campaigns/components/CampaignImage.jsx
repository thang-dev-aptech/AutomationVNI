import React, { useEffect, useState } from 'react'
import campaignApi from '../api/campaignApi'

/** Ảnh cần phiên đăng nhập nên tải thành blob, không đặt thẳng đường API vào `src`. */
export default function CampaignImage({ id, version }) {
  const [url, setUrl] = useState('')
  useEffect(() => {
    let live = true
    let made = ''
    campaignApi.image(id)
      .then((blob) => {
        if (!live) return
        made = URL.createObjectURL(blob)
        setUrl(made)
      })
      .catch(() => { if (live) setUrl('') })
    return () => {
      live = false
      if (made) URL.revokeObjectURL(made)
    }
  }, [id, version])
  return url ? <img className="crm-campaign-image" src={url} alt="Ảnh gửi kèm" /> : null
}
