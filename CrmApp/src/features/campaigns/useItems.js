import { useEffect, useState } from 'react'
import campaignApi from './api/campaignApi'
import { errorText } from './campaignText'

/** Một trang mục của chiến dịch. Phản hồi của lần hỏi cũ bị bỏ. */
export default function useItems(id, filter, q, page, reloadKey) {
  const [state, setState] = useState({ rows: null, total: 0, pageSize: 50, error: '', loadedKey: null, version: null })
  useEffect(() => {
    let live = true
    campaignApi.items(id, { filter, q, page })
      .then((result) => {
        if (!live) return
        const rows = result?.items ?? result?.rows ?? []
        setState({ rows, total: result?.total ?? rows.length, pageSize: result?.pageSize ?? 50, error: '', loadedKey: reloadKey,
          version: result?.version ?? null })
      })
      .catch((failure) => { if (live) setState((old) => ({ ...old, error: errorText(failure) })) })
    return () => { live = false }
  }, [id, filter, q, page, reloadKey])
  return state
}
