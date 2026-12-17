import { useEffect, useMemo, useState } from 'react'
import ChannelMultiSelect from '@/shared/components/ChannelMultiSelect'
import PostFormatPicker from './PostFormatPicker'

const emptyForm = {
  idea: '',
  promptTemplateId: '',
}

/** PageContext đủ để bỏ chọn danh mục: có default template hoặc prompt text. */
export function isPageContextTemplateReady(ctx) {
  if (!ctx) return false
  return Boolean(
    ctx.defaultTextTemplateId
    || ctx.defaultImageTemplateId
    || (ctx.promptTemplateText && String(ctx.promptTemplateText).trim()),
  )
}

export default function PostCreateForm({
  flow = 'fullai',
  channels = [],
  categoryTemplates = [],
  pageContexts = [],
  categories = [],
  isSubmitting,
  errorMessage,
  onSubmit,
}) {
  const isTemplateFlow = flow === 'template'
  const [form, setForm] = useState(emptyForm)
  const [channelIds, setChannelIds] = useState([])
  const [showCategoryOverride, setShowCategoryOverride] = useState(false)
  // Nhánh 2: bật để AI tự tìm 2–3 ảnh kho phù hợp (GenerationFlow.RAG). Kèm "loại bài" để lọc kho.
  const [useMedia, setUseMedia] = useState(false)
  const [postTypeId, setPostTypeId] = useState('')
  // Template: để trống = 1 ảnh (mặc định cũ); nhập >=3 để AI ghép chữ lên nhiều ảnh, ra bài multi-photo.
  const [imageCount, setImageCount] = useState('')
  // Reels: ghép ảnh/khung hình vừa sinh thành video ngay sau khi sinh xong, đăng thẳng dạng Reels.
  const [generateAsReels, setGenerateAsReels] = useState(false)
  // true ngay khi user tự bấm chọn định dạng — chặn auto-default TikTok đè lên lựa chọn thủ công.
  const [formatTouched, setFormatTouched] = useState(false)

  const handleFormatChange = (nextValue) => {
    setFormatTouched(true)
    setGenerateAsReels(nextValue)
  }

  const contextByChannel = useMemo(() => {
    const map = new Map()
    for (const ctx of pageContexts) {
      if (ctx?.socialChannelId) map.set(ctx.socialChannelId, ctx)
    }
    return map
  }, [pageContexts])

  const channelById = useMemo(() => {
    const map = new Map()
    for (const ch of channels) map.set(ch.id, ch)
    return map
  }, [channels])

  // SocialPlatform.TikTok = 4 (src/Backend.Core/Modules/SocialChannel/Enums/SocialChannelEnums.cs).
  const hasTikTokSelected = channelIds.some((id) => channelById.get(id)?.platform === 4)
  const allSelectedAreTikTok = channelIds.length > 0
    && channelIds.every((id) => channelById.get(id)?.platform === 4)

  // TikTok Direct Post ảnh cần URL công khai (chưa cấu hình) — tự nhảy sang Reels khi chỉ chọn kênh TikTok,
  // trừ khi user đã tự tay đổi định dạng (formatTouched).
  useEffect(() => {
    if (!formatTouched && allSelectedAreTikTok && !generateAsReels) {
      setGenerateAsReels(true)
    }
  }, [formatTouched, allSelectedAreTikTok, generateAsReels])

  const selectedMeta = useMemo(() => {
    let ready = 0
    let needCategory = 0
    for (const id of channelIds) {
      if (isPageContextTemplateReady(contextByChannel.get(id))) ready += 1
      else needCategory += 1
    }
    return { ready, needCategory }
  }, [channelIds, contextByChannel])

  const categoryRequired = selectedMeta.needCategory > 0

  const handleChange = (field) => (event) => {
    setForm((prev) => ({ ...prev, [field]: event.target.value }))
  }

  const handleSubmit = (event) => {
    event.preventDefault()
    if (channelIds.length === 0) return
    if (categoryRequired && !form.promptTemplateId) return

    onSubmit({
      title: form.idea.trim(),
      socialChannelIds: channelIds,
      socialChannelId: channelIds.length === 1 ? channelIds[0] : undefined,
      promptTemplateId: form.promptTemplateId || null,
      categoryId: isTemplateFlow ? null : (useMedia ? (postTypeId || null) : null),
      generationFlow: isTemplateFlow ? 6 : (useMedia ? 2 : 1),
      imageCount: isTemplateFlow && imageCount ? Number(imageCount) : null,
      generateAsReels,
    })
  }

  const getBadge = (channel) => {
    const ready = isPageContextTemplateReady(contextByChannel.get(channel.id))
    return ready
      ? { label: 'PC ✓', title: 'Đã có PageContext / danh mục mặc định', tone: 'ok' }
      : { label: 'Thiếu PC', title: 'Chưa setup PageContext — cần chọn danh mục', tone: 'warn' }
  }

  return (
    <form onSubmit={handleSubmit}>
      {errorMessage && <div className="alert alert-error">{errorMessage}</div>}

      <div className="form-group">
        <label htmlFor="post-idea">Ý tưởng bài viết *</label>
        <textarea
          id="post-idea"
          value={form.idea}
          onChange={handleChange('idea')}
          required
          rows={3}
          placeholder="Ví dụ: Khuyến mãi mùa hè, giảm 30% toàn bộ áo thun trong tuần này"
        />
      </div>

      <div className="form-group">
        <label>Định dạng đăng</label>
        <PostFormatPicker value={generateAsReels} onChange={handleFormatChange} />
        {hasTikTokSelected && !generateAsReels && (
          <p style={{ margin: '8px 0 0', fontSize: '0.85rem', color: 'var(--color-warning)' }}>
            ⚠️ Kênh TikTok cần ảnh có URL công khai nếu không dùng Reels — khuyên chọn Reels (video).
          </p>
        )}
      </div>

      <div className="form-group">
        <ChannelMultiSelect
          label="Kênh đăng *"
          placeholder="Chọn page"
          channels={channels.filter((channel) => Number(channel.platform) !== 6)}
          value={channelIds}
          onChange={setChannelIds}
          getBadge={getBadge}
          maxHeight={280}
        />
        {channels.length === 0 && (
          <p style={{ margin: '6px 0 0', fontSize: '0.85rem', color: 'var(--color-warning)' }}>
            Chưa có kênh nào — hãy kết nối kênh tại Platforms trước.
          </p>
        )}
        {channelIds.length > 0 && (
          <p style={{ margin: '8px 0 0', fontSize: '0.85rem', color: 'var(--text-muted, #888)' }}>
            {selectedMeta.ready} page đã setup · {selectedMeta.needCategory} page cần chọn danh mục
            {channelIds.length > 1 && ' — nhiều page sẽ sinh nền (batch)'}
          </p>
        )}
      </div>

      {(categoryRequired || showCategoryOverride || form.promptTemplateId) && (
        <div className="form-group">
          <label htmlFor="post-category">
            Danh mục {categoryRequired ? '*' : '(tuỳ chọn — ghi đè PageContext)'}
          </label>
          <select
            id="post-category"
            value={form.promptTemplateId}
            onChange={handleChange('promptTemplateId')}
            required={categoryRequired}
          >
            <option value="">{categoryRequired ? 'Chọn danh mục' : 'Dùng mặc định PageContext'}</option>
            {categoryTemplates.map((tpl) => (
              <option key={tpl.id} value={tpl.id}>
                {tpl.name}{tpl.isDefault ? ' ⭐' : ''}
              </option>
            ))}
          </select>
          {categoryRequired && (
            <p style={{ margin: '6px 0 0', fontSize: '0.85rem', color: 'var(--color-warning)' }}>
              Có page chưa setup PageContext — bắt buộc chọn danh mục.
            </p>
          )}
        </div>
      )}

      {!categoryRequired && channelIds.length > 0 && !showCategoryOverride && !form.promptTemplateId && (
        <p style={{ marginBottom: 12, fontSize: '0.9rem', color: 'var(--text-muted, #888)' }}>
          Tất cả page đã có PageContext — chỉ cần ý tưởng + kênh.{' '}
          <button
            type="button"
            className="btn btn-ghost"
            style={{ padding: '0 4px', fontSize: 'inherit' }}
            onClick={() => setShowCategoryOverride(true)}
          >
            Chọn danh mục để ghi đè
          </button>
        </p>
      )}

      {isTemplateFlow && (
        <div
          className="form-group"
          style={{ border: '1px solid var(--color-border, #e5e7eb)', borderRadius: 8, padding: 12, fontSize: '0.85rem', color: 'var(--text-muted, #888)' }}
        >
          🖼️ Ảnh sẽ tự lấy từ thư mục Template gắn với page (Media &gt; Thư mục) rồi ghép chữ AI đè lên.
          Page chưa setup thư mục Template sẽ báo lỗi khi sinh bài.
          <div style={{ marginTop: 10 }}>
            <label htmlFor="post-image-count">Số lượng ảnh (tuỳ chọn)</label>
            <input
              id="post-image-count"
              type="number"
              min={1}
              placeholder="Để trống = 1 ảnh"
              value={imageCount}
              onChange={(event) => setImageCount(event.target.value)}
              style={{ maxWidth: 140 }}
            />
            <p style={{ margin: '6px 0 0', fontSize: '0.82rem' }}>
              {generateAsReels
                ? 'Số khung hình cho video Reels — mỗi khung hiện khoảng 3.5 giây. Nhập từ 2 trở lên để video có nhiều cảnh.'
                : 'Để trống hoặc nhập 1: chọn 1 ảnh phù hợp nhất, ghép chữ như bình thường. Nhập từ 2 trở lên: AI tự chọn '
                  + 'đúng số ảnh phù hợp nội dung trong thư mục, ghép cùng nội dung lên từng ảnh, đăng thành bài nhiều ảnh.'}
            </p>
          </div>
        </div>
      )}

      {!isTemplateFlow && (
      <div
        className="form-group"
        style={{ border: '1px solid var(--color-border, #e5e7eb)', borderRadius: 8, padding: 12 }}
      >
        <label style={{ display: 'flex', alignItems: 'center', gap: 8, marginBottom: 0, cursor: 'pointer' }}>
          <input
            type="checkbox"
            checked={useMedia}
            onChange={(event) => setUseMedia(event.target.checked)}
          />
          <span>Dùng ảnh từ kho media (AI tự chọn 2–3 ảnh phù hợp nội dung)</span>
        </label>
        {useMedia && (
          <div style={{ marginTop: 10 }}>
            <label htmlFor="post-type">Loại bài viết — giúp AI lọc ảnh đúng chủ đề (tuỳ chọn)</label>
            <select
              id="post-type"
              value={postTypeId}
              onChange={(event) => setPostTypeId(event.target.value)}
            >
              <option value="">Tất cả loại (không lọc)</option>
              {categories.map((c) => (
                <option key={c.id} value={c.id}>{c.name}</option>
              ))}
            </select>
            <p style={{ margin: '6px 0 0', fontSize: '0.82rem', color: 'var(--text-muted, #888)' }}>
              Ngoài ảnh AI (cover), hệ thống tìm thêm 2–3 ảnh từ kho khớp nội dung
              {postTypeId ? ' và loại bài đã chọn' : ''}. Bạn vẫn có thể thêm/gỡ ảnh ở màn preview.
            </p>
          </div>
        )}
        {generateAsReels && (
          <p style={{ margin: '10px 0 0', fontSize: '0.82rem', color: '#a855f7' }}>
            🎬 Video Reels sẽ dùng đúng ảnh vừa sinh (1 ảnh AI{useMedia ? ', cộng thêm ảnh kho ở trên' : ''}) ghép lại.
          </p>
        )}
      </div>
      )}

      {generateAsReels && (
        <p style={{ margin: '0 0 12px', fontSize: '0.85rem', color: '#a855f7' }}>
          🎬 Bài sẽ tự chuyển thành video Reels ngay sau khi sinh ảnh xong, không cần bấm gì thêm.
        </p>
      )}

      <button
        type="submit"
        className="btn btn-primary"
        disabled={
          isSubmitting
          || channelIds.length === 0
          || (categoryRequired && !form.promptTemplateId)
          || (categoryRequired && categoryTemplates.length === 0)
        }
      >
        {isSubmitting
          ? '⏳ Đang xử lý...'
          : channelIds.length > 1
            ? `Tạo ${channelIds.length} bài → AI sinh nền`
            : 'Hoàn tất — để AI sinh bài'}
      </button>
    </form>
  )
}
