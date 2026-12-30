import React, { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { quickReplyApi } from '../../../api/quickReplyApi'
import Button from '../../../shared/components/Button'
import Card from '../../../shared/components/Card'
import { SearchableSelect } from '../../../shared/components/SearchableSelect'
import { readImage } from '../../inbox/components/useZaloPersonalSend'
import { IMAGE_TYPES } from '../../inbox/components/zaloPersonalSendText'
import { createZaloRequestId } from '../../inbox/components/zaloReply'
import campaignApi from '../api/campaignApi'
import {
  EDITED_ELSEWHERE, GROUPS_ONLY, OFF, STARTED_ELSEWHERE, campaignStatus, errorText, fromLocalInput, isFuture, keptText, minuteOfTime,
  refusalOf, timeOfMinute, toLocalInput,
} from '../campaignText'
import CampaignImage from './CampaignImage'
import CampaignPreview from './CampaignPreview'
import RecipientPicker from './RecipientPicker'

const VARIABLES = ['{ten_khach}', '{ten_nhan_vien}', '{ten_trang}']
const EMPTY_PICK = { groupIds: [], tagIds: [], directIds: [] }

const initialValues = (detail) => ({
  name: detail?.name ?? '',
  channelId: detail?.channelId ?? '',
  template: detail?.template ?? '',
  fallbackName: detail?.fallbackName ?? 'bạn',
  scheduled: isFuture(detail?.startAt),
  startAt: toLocalInput(detail?.startAt),
  from: timeOfMinute(detail?.fromMinute ?? 480),
  to: timeOfMinute(detail?.toMinute ?? 1260),
  stopAfter: toLocalInput(detail?.stopAfter),
})

/** `detail` có khi sửa: chiến dịch đã qua nháp chỉ đổi mẫu, chữ thay tên, ảnh và giờ. */
export default function CampaignForm({ detail, reason, onReload }) {
  const navigate = useNavigate()
  const editingSent = !!detail && campaignStatus(detail.status) !== 'Draft'
  const [setup, setSetup] = useState(null)
  const [replies, setReplies] = useState([])
  const [values, setValues] = useState(() => initialValues(detail))
  const [pick, setPick] = useState(EMPTY_PICK)
  // Người nhận đang lưu trong bản nháp mở lại. null khi không có gì để giữ, hoặc đã lưu danh sách khác đè lên.
  const [kept, setKept] = useState(() => (
    !editingSent && detail?.recipients?.groups + detail?.recipients?.people > 0 ? detail.recipients : null))
  const [keep, setKeep] = useState(() => !!kept)
  const [image, setImage] = useState(null)
  const [keepImage, setKeepImage] = useState(() => !!detail?.hasImage && detail.imageKept !== false)
  const [previewId, setPreviewId] = useState(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [conflict, setConflict] = useState(false)
  const templateBox = useRef(null)
  const picker = useRef(null)
  // Nháp trên máy chủ, `version` là phiên bản mang đúng nội dung biểu mẫu. `lost` là nội dung của lần tạo không nhận được phản hồi.
  const draft = useRef({ id: detail?.id ?? null, version: detail?.version ?? null, requestId: createZaloRequestId(), lost: null })

  useEffect(() => {
    let live = true
    campaignApi.setup()
      .then((result) => { if (live) setSetup(result) })
      .catch((failure) => { if (live) setError(errorText(failure)) })
    quickReplyApi.list()
      .then((list) => { if (live) setReplies(list) })
      .catch(() => {}) // Không có mẫu nhanh thì vẫn soạn tay được.
    return () => { live = false }
  }, [])

  useEffect(() => () => { if (image) URL.revokeObjectURL(image.url) }, [image])

  const accounts = setup?.accounts ?? setup?.channels ?? []
  const channelId = values.channelId || accounts[0]?.channelId || ''
  const off = setup?.mode === 'Off'
  const groupsOnly = setup?.mode === 'Groups'
  const set = (key) => (event) => setValues((old) => ({ ...old, [key]: event.target.value }))
  const canKeep = !!kept && channelId === detail.channelId
  const keeping = canKeep && keep
  const chooseKeep = (next) => { setKeep(next); setPick(EMPTY_PICK) }

  const changeAccount = (event) => {
    const next = event.target.value
    if (next === channelId) return
    // Người nhận thuộc tài khoản cũ nên phải chọn lại. Nháp thì vẫn là nháp đó, không tạo thêm.
    chooseKeep(false)
    setValues((old) => ({ ...old, channelId: next }))
  }

  const insert = (variable) => {
    const box = templateBox.current
    const start = box?.selectionStart ?? values.template.length
    const end = box?.selectionEnd ?? start
    setValues((old) => ({ ...old, template: `${old.template.slice(0, start)}${variable}${old.template.slice(end)}` }))
    box?.focus()
  }

  const chooseImage = async (event) => {
    const file = event.target.files?.[0]
    event.target.value = ''
    if (!file) return
    const picked = await readImage(file)
    setError(picked.error ?? '')
    if (picked.image) setImage(picked.image)
  }

  const body = () => ({
    requestId: draft.current.requestId,
    channelId,
    name: values.name.trim(),
    template: values.template,
    fallbackName: values.fallbackName,
    // Mức chỉ nhóm: không mang theo lựa chọn từng người còn sót.
    groupIds: pick.groupIds,
    directIds: groupsOnly ? [] : pick.directIds,
    tagIds: groupsOnly ? [] : pick.tagIds,
    startAt: values.scheduled ? fromLocalInput(values.startAt) : null,
    fromMinute: minuteOfTime(values.from),
    toMinute: minuteOfTime(values.to),
    stopAfter: fromLocalInput(values.stopAfter),
    keepImage: !image && keepImage,
    version: draft.current.version,
    keepRecipients: keeping,
  })

  const save = async (force) => {
    const form = body()
    const file = image?.file ?? null
    const current = draft.current
    if (current.id) {
      if (force) current.version = (await campaignApi.get(current.id)).version
      await campaignApi.update(current.id, { ...form, version: current.version }, file)
      current.version += 1
      if (!form.keepRecipients) setKept(null)
    } else {
      const content = JSON.stringify({ ...form, image: image?.url ?? null })
      let created
      try {
        created = await campaignApi.create(form, file)
      } catch (failure) {
        // Mất phản hồi nhiều lần với nội dung khác nhau: không biết bản nào đã tới nơi, '' không khớp bản nào.
        if (!failure?.response) current.lost = [undefined, null, content].includes(current.lost) ? content : ''
        throw failure
      }
      current.id = typeof created === 'string' ? created : created?.id
      current.version = 1
      const stale = (current.lost ?? content) !== content
      current.lost = null
      // Lần tạo trước mất phản hồi nhưng đã tới nơi: máy chủ trả bản cũ, phải ghi nội dung đã sửa. Ghi từ bản 1, là bản
      // của chính biểu mẫu này: người khác đã sửa thì máy chủ báo `da-doi` và hỏi lại.
      if (stale) {
        await campaignApi.update(current.id, { ...form, version: 1 }, file)
        current.version = 2
      }
    }
  }

  const submit = async (force = false) => {
    setBusy(true)
    setError('')
    setConflict(false)
    try {
      await save(force)
      setPreviewId(draft.current.id)
    } catch (failure) {
      const changed = refusalOf(failure)?.reason === 'da-doi'
      setConflict(changed)
      setError(changed ? EDITED_ELSEWHERE : errorText(failure))
    } finally {
      setBusy(false)
    }
  }

  const preview = (event) => {
    event.preventDefault()
    if (!conflict) void submit()
  }

  // Không tự ghi đè bản của người khác: người dùng chọn xem bản mới hoặc giữ bản đang soạn.
  const overwrite = () => {
    void submit(true) // chỉ lần bấm này được nhận phiên bản mới nhất làm bản để ghi đè
  }
  const openLatest = () => (onReload ? onReload() : navigate(`/campaigns/${draft.current.id}/edit`, { replace: true }))

  if (previewId) {
    return (
      <CampaignPreview
        campaignId={previewId}
        onBack={() => setPreviewId(null)}
        onStarted={() => navigate(`/campaigns/${previewId}`)}
        onElsewhere={() => navigate(`/campaigns/${previewId}`, { state: { notice: STARTED_ELSEWHERE } })}
        onLoaded={(value) => {
          // `draft` giữ phiên bản của nội dung trong biểu mẫu. Bản mới hơn là của người khác: lần lưu sau phải hỏi lại.
          if (keeping && value.recipients && value.version === draft.current.version) setKept(value.recipients)
        }}
      />
    )
  }

  return (
    <Card title={detail ? 'Sửa chiến dịch' : 'Tạo chiến dịch'}>
      {reason && <p className="crm-campaign-note" role="status">{reason}</p>}
      {off && <p className="crm-campaign-alert" role="alert">{OFF}</p>}
      {groupsOnly && editingSent && <p className="crm-campaign-note">{GROUPS_ONLY}</p>}
      {error && <p className="crm-campaign-alert" role="alert">{error}</p>}
      {conflict && (
        <div className="crm-campaign-inline">
          <Button type="button" variant="secondary" size="sm" disabled={busy} onClick={openLatest}>Mở bản mới</Button>
          <Button type="button" variant="ghost" size="sm" disabled={busy} onClick={overwrite}>Lưu đè bằng bản của tôi</Button>
        </div>
      )}
      <form className="crm-campaign-form" onSubmit={preview}>
        <label className="crm-campaign-field">
          <span>Tên</span>
          <input value={values.name} onChange={set('name')} maxLength={200} required disabled={editingSent} />
        </label>

        {editingSent ? (
          <p className="crm-campaign-field"><span>Tài khoản</span> <strong>{detail.accountName}</strong></p>
        ) : (
          <label className="crm-campaign-field">
            <span>Tài khoản</span>
            <SearchableSelect value={channelId} onChange={changeAccount} aria-label="Tài khoản" data-testid="campaign-account">
              {accounts.map((account) => (
                <option key={account.channelId} value={account.channelId}>
                  {account.name}{account.enabled === false ? ' (chưa bật gửi tin)' : ''}
                </option>
              ))}
            </SearchableSelect>
          </label>
        )}

        {!editingSent && channelId && (keeping ? (
          <fieldset className="crm-campaign-recipients">
            <legend>Gửi tới</legend>
            <div className="crm-campaign-inline">
              <span>{keptText(kept)}</span>
              <Button type="button" variant="secondary" size="sm" onClick={() => chooseKeep(false)}>Chọn lại</Button>
            </div>
          </fieldset>
        ) : (
          <>
            {canKeep && (
              <div className="crm-campaign-inline">
                <Button type="button" variant="ghost" size="sm" onClick={() => chooseKeep(true)}>Giữ danh sách cũ</Button>
              </div>
            )}
            <RecipientPicker channelId={channelId} groupsOnly={groupsOnly} value={pick} onChange={setPick} />
          </>
        ))}

        <label className="crm-campaign-field">
          <span>Mẫu</span>
          <textarea ref={templateBox} rows={5} value={values.template} onChange={set('template')} />
        </label>
        <div className="crm-campaign-inline">
          <span>Chèn:</span>
          {VARIABLES.map((variable) => (
            <Button key={variable} type="button" variant="secondary" size="sm" onClick={() => insert(variable)}>{variable}</Button>
          ))}
          {replies.length > 0 && (
            <SearchableSelect value="" aria-label="Chọn mẫu có sẵn" searchPlaceholder="Chọn mẫu có sẵn" data-testid="campaign-reply"
              onChange={(event) => {
                const reply = replies.find((item) => String(item.id) === event.target.value)
                if (reply) setValues((old) => ({ ...old, template: reply.content ?? '' }))
              }}>
              <option value="" hidden>Chọn mẫu có sẵn</option>
              {replies.map((reply) => (
                <option key={reply.id} value={reply.id}>{reply.title || reply.shortcut || reply.content}</option>
              ))}
            </SearchableSelect>
          )}
        </div>

        <label className="crm-campaign-field">
          <span>Khi thiếu tên</span>
          <input value={values.fallbackName} onChange={set('fallbackName')} />
        </label>

        <div className="crm-campaign-field">
          <span>Ảnh</span>
          <div className="crm-campaign-inline">
            {image && <img className="crm-campaign-image" src={image.url} alt="Ảnh gửi kèm" />}
            {!image && keepImage && <CampaignImage id={detail.id} version={detail.version} />}
            <input ref={picker} type="file" accept={IMAGE_TYPES.join(',')} hidden onChange={(event) => void chooseImage(event)} data-testid="campaign-file" />
            <Button type="button" variant="secondary" size="sm" onClick={() => picker.current?.click()}>
              {image || keepImage ? 'Đổi ảnh' : 'Chọn 1 ảnh'}
            </Button>
            {(image || keepImage) && (
              <Button type="button" variant="ghost" size="sm"
                onClick={() => { setImage(null); setKeepImage(false) }}>Bỏ ảnh</Button>
            )}
          </div>
        </div>

        <fieldset className="crm-campaign-inline">
          <legend>Bắt đầu</legend>
          <label><input type="radio" name="crm-campaign-start" checked={!values.scheduled}
            onChange={() => setValues((old) => ({ ...old, scheduled: false }))} /> Ngay</label>
          <label><input type="radio" name="crm-campaign-start" checked={values.scheduled}
            onChange={() => setValues((old) => ({ ...old, scheduled: true }))} /> Lúc</label>
          <input type="datetime-local" aria-label="Giờ bắt đầu (giờ Việt Nam)" value={values.startAt} onChange={set('startAt')}
            disabled={!values.scheduled} required={values.scheduled} />
        </fieldset>

        <fieldset className="crm-campaign-inline">
          <legend>Gửi trong giờ</legend>
          <input type="time" aria-label="Gửi từ giờ" value={values.from} onChange={set('from')} required />
          <span>đến</span>
          <input type="time" aria-label="Gửi đến giờ" value={values.to} onChange={set('to')} required />
          <span>mỗi ngày</span>
        </fieldset>

        <label className="crm-campaign-field">
          <span>Ngừng gửi sau (không bắt buộc)</span>
          <input type="datetime-local" value={values.stopAfter} onChange={set('stopAfter')} />
        </label>

        <div className="crm-campaign-actions">
          <Button type="button" variant="secondary" onClick={() => navigate(detail ? `/campaigns/${detail.id}` : '/campaigns')}>Đóng</Button>
          <Button type="submit" isLoading={busy} disabled={off || conflict || (!detail && !setup)}>Xem trước</Button>
        </div>
      </form>
    </Card>
  )
}
