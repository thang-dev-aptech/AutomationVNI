import { useEffect, useMemo, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import PageHeader from '@/shared/components/PageHeader'
import LoadingState from '@/shared/components/LoadingState'
import ErrorState from '@/shared/components/ErrorState'
import EmptyState from '@/shared/components/EmptyState'
import { usePermissions } from '@/shared/hooks/usePermissions'
import { getErrorMessage } from '@/shared/utils/apiHelpers'
import { confirmAction, CONFIRM_MESSAGES } from '@/shared/utils/confirmAction'
import { toast } from '@/shared/stores/toastStore'
import ConnectionCard from '../components/ConnectionCard'
import SocialChannelTable from '../components/SocialChannelTable'
import SocialChannelFormModal from '../components/SocialChannelFormModal'
import ChannelGroupTab from '../components/ChannelGroupTab'
import ZaloOaConnectionPanel from '../components/ZaloOaConnectionPanel'
import { useZaloOaStatus, useZaloOaConnect, useZaloOaDisconnect } from '../hooks/useZaloOa'
import { zaloOaApi } from '../services/zaloOaApi'
import { PROVIDER_CATALOG } from '../constants/socialPlatform'
import {
  useCreateSocialChannel,
  useDeleteSocialChannel,
  useDisconnectSocialConnection,
  useMetaConnectUrl,
  useSocialChannelAll,
  useSocialConnections,
  useThreadsConnectUrl,
  useTikTokConnectUrl,
  useUpdateSocialChannel,
} from '../hooks/useSocialChannels'
import { sortChannelsVniFirst } from '@/shared/utils/channelSort'
import './PlatformsPage.css'

export default function PlatformsPage() {
  const permissions = usePermissions()
  const isAdmin = permissions.hasRole(['Admin'])
  if (isAdmin) return <AdminPlatformsPage permissions={permissions} />
  return <PlatformsPageContent permissions={permissions} />
}

function AdminPlatformsPage({ permissions }) {
  const status = useZaloOaStatus(true)
  const connect = useZaloOaConnect()
  const disconnect = useZaloOaDisconnect()
  const busyRef = useRef(false)
  const handleConnect = async (id = null) => {
    if (busyRef.current || status.data?.available !== true) return
    busyRef.current = true
    try {
      const result = await connect.mutateAsync(id)
      let valid = false
      try { valid = result?.available === true && new URL(result.url).protocol === 'https:' } catch { /* URL không hợp lệ */ }
      if (!valid) {
        toast.error('Không thể kết nối Zalo OA. Vui lòng thử lại.')
        return
      }
      zaloOaApi.redirect(result.url)
    } catch {
      toast.error('Không thể kết nối Zalo OA. Vui lòng thử lại.')
    } finally {
      busyRef.current = false
    }
  }
  const handleDisconnect = async (oa) => {
    if (busyRef.current || !confirmAction(`Ngắt kết nối "${oa.name || 'Zalo OA'}"? Bạn sẽ không nhận và không gửi được tin cho tới khi kết nối lại.`)) return
    busyRef.current = true
    try {
      await disconnect.mutateAsync(oa.socialChannelId)
      toast.success('Đã ngắt kết nối Zalo OA')
    } catch {
      toast.error('Không thể ngắt kết nối Zalo OA. Vui lòng thử lại.')
    } finally {
      busyRef.current = false
    }
  }
  return <PlatformsPageContent permissions={permissions} zalo={{ status, handleConnect, handleDisconnect, busy: connect.isPending || disconnect.isPending }} />
}

function PlatformsPageContent({ permissions, zalo }) {
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const { canManageChannels } = permissions
  const [activeTab, setActiveTab] = useState('channels')
  const [keyword, setKeyword] = useState('')
  const [expandedIds, setExpandedIds] = useState(() => new Set())
  const [connectMenuOpen, setConnectMenuOpen] = useState(false)
  const [modalOpen, setModalOpen] = useState(false)
  const [editingItem, setEditingItem] = useState(null)
  const [formError, setFormError] = useState('')

  const {
    data: connections = [],
    isLoading: connectionsLoading,
    isError: connectionsError,
    error: connectionsErr,
    refetch: refetchConnections,
  } = useSocialConnections()

  const {
    data: allChannels = [],
    isLoading: channelsLoading,
    isError: channelsError,
    error: channelsErr,
    refetch: refetchChannels,
  } = useSocialChannelAll()

  const createMutation = useCreateSocialChannel()
  const updateMutation = useUpdateSocialChannel()
  const deleteMutation = useDeleteSocialChannel()
  const disconnectMutation = useDisconnectSocialConnection()
  const metaConnectMutation = useMetaConnectUrl()
  const threadsConnectMutation = useThreadsConnectUrl()
  const tiktokConnectMutation = useTikTokConnectUrl()

  const orphanChannels = useMemo(() => {
    const kw = keyword.trim().toLowerCase()
    return sortChannelsVniFirst(allChannels.filter((ch) => {
      if (ch.socialConnectionId || zalo?.status.data?.items?.some((oa) => oa.socialChannelId === ch.id)) return false
      if (!kw) return true
      return (
        ch.pageName?.toLowerCase().includes(kw) ||
        ch.externalPageId?.toLowerCase().includes(kw)
      )
    }))
  }, [allChannels, keyword, zalo?.status.data])

  const filteredConnections = useMemo(() => {
    const kw = keyword.trim().toLowerCase()
    if (!kw) return connections
    return connections.filter((c) => {
      if (c.displayName?.toLowerCase().includes(kw)) return true
      return (c.channels ?? []).some(
        (ch) =>
          ch.pageName?.toLowerCase().includes(kw) ||
          ch.externalPageId?.toLowerCase().includes(kw),
      )
    })
  }, [connections, keyword])

  useEffect(() => {
    const status = searchParams.get('metaConnected')
    if (!status) return

    if (status === 'success') {
      const fb = Number(searchParams.get('fb') ?? '0') || 0
      const ig = Number(searchParams.get('ig') ?? '0') || 0
      const gr = Number(searchParams.get('gr') ?? '0') || 0
      const removedN = Number(searchParams.get('removed') ?? '0') || 0
      const returned = Number(searchParams.get('returned') ?? '0') || 0
      const missingToken = Number(searchParams.get('missingToken') ?? '0') || 0
      const notSubscribed = Number(searchParams.get('notSubscribed') ?? '0') || 0

      if (fb === 0) {
        toast.warning(
          returned === 0
            ? 'Đã kết nối Meta nhưng không có Page nào. Trong màn Facebook: Edit previous settings → tick chọn Page → Continue, rồi Connect lại. App Development: tài khoản FB phải có role trên app.'
            : `Meta trả ${returned} Page nhưng thiếu access token (${missingToken}). Connect lại và chọn đủ Page + quyền pages_manage_posts.`,
        )
      } else {
        toast.success(
          removedN > 0
            ? `Đã sync Meta: ${fb} Page, ${ig} Instagram, ${gr} Group (gỡ ${removedN} kênh cũ)`
            : `Đã sync Meta: ${fb} Page, ${ig} Instagram, ${gr} Group`,
        )
        if (notSubscribed > 0) {
          toast.warning(
            `${notSubscribed} Page chưa đăng ký được nhận tin ngay, nên tin nhắn và bình luận mới có thể về CRM chậm. Hãy Connect lại và cấp đủ quyền cho Page.`,
          )
        }
      }
      refetchConnections()
      refetchChannels()
    } else if (status === 'error') {
      const message = searchParams.get('message')
      toast.error(message ? decodeURIComponent(message) : 'Kết nối Meta thất bại')
    }

    navigate('/platforms', { replace: true })
  }, [searchParams, navigate, refetchConnections, refetchChannels])

  useEffect(() => {
    const status = searchParams.get('threadsConnected')
    if (!status) return

    if (status === 'success') {
      const username = searchParams.get('username')
      toast.success(
        username
          ? `Đã kết nối Threads: ${decodeURIComponent(username)}`
          : 'Đã kết nối Threads',
      )
      refetchConnections()
      refetchChannels()
    } else if (status === 'error') {
      const message = searchParams.get('message')
      toast.error(message ? decodeURIComponent(message) : 'Kết nối Threads thất bại')
    }

    navigate('/platforms', { replace: true })
  }, [searchParams, navigate, refetchConnections, refetchChannels])

  useEffect(() => {
    const status = searchParams.get('tiktokConnected')
    if (!status) return

    if (status === 'success') {
      const username = searchParams.get('username')
      toast.success(
        username
          ? `Đã kết nối TikTok: ${decodeURIComponent(username)}`
          : 'Đã kết nối TikTok',
      )
      refetchConnections()
      refetchChannels()
    } else if (status === 'error') {
      const message = searchParams.get('message')
      toast.error(message ? decodeURIComponent(message) : 'Kết nối TikTok thất bại')
    }

    navigate('/platforms', { replace: true })
  }, [searchParams, navigate, refetchConnections, refetchChannels])

  const refetchZalo = zalo?.status.refetch
  useEffect(() => {
    const status = searchParams.get('zaloOa')
    if (!status) return
    if (status === 'connected') {
      toast.success('Đã kết nối Zalo OA')
      if (refetchZalo) void refetchZalo()
      void refetchChannels()
    } else if (status === 'failed') {
      toast.error('Kết nối Zalo OA thất bại')
    }
    navigate('/platforms', { replace: true })
  }, [searchParams, navigate, refetchZalo, refetchChannels])

  useEffect(() => {
    if (connections.length === 0) return
    setExpandedIds((prev) => {
      if (prev.size > 0) return prev
      return new Set([connections[0].id])
    })
  }, [connections])

  const openCreate = () => {
    setEditingItem(null)
    setFormError('')
    setModalOpen(true)
    setConnectMenuOpen(false)
  }

  const openEdit = (item) => {
    setEditingItem(item)
    setFormError('')
    setModalOpen(true)
  }

  const handleSubmit = async (payload) => {
    try {
      setFormError('')
      if (editingItem) {
        await updateMutation.mutateAsync({ id: editingItem.id, payload })
      } else {
        const { isActive, ...createPayload } = payload
        const created = await createMutation.mutateAsync(createPayload)
        if (isActive === false) {
          await updateMutation.mutateAsync({
            id: created.id,
            payload: { isActive: false },
          })
        }
      }
      setModalOpen(false)
      toast.success(editingItem ? 'Đã cập nhật kênh' : 'Đã kết nối kênh')
    } catch (submitError) {
      setFormError(getErrorMessage(submitError))
    }
  }

  const handleDelete = async (item) => {
    if (!confirmAction(CONFIRM_MESSAGES.deleteChannel(item.pageName))) return
    try {
      await deleteMutation.mutateAsync(item.id)
      toast.success('Đã ngắt kết nối kênh')
    } catch (deleteError) {
      toast.error(getErrorMessage(deleteError))
    }
  }

  const handleConnectMeta = async () => {
    setConnectMenuOpen(false)
    try {
      const result = await metaConnectMutation.mutateAsync()
      if (result?.hint) {
        // Non-blocking: user still continues to Facebook; hint helps if dialog fails.
        console.info('[Meta OAuth]', result.mode, result.hint)
      }
      if (result?.url) window.location.href = result.url
    } catch (connectError) {
      toast.error(getErrorMessage(connectError))
    }
  }

  const handleConnectThreads = async () => {
    setConnectMenuOpen(false)
    try {
      const result = await threadsConnectMutation.mutateAsync()
      if (result?.hint) console.info('[Threads OAuth]', result.hint)
      if (result?.url) window.location.href = result.url
    } catch (connectError) {
      toast.error(getErrorMessage(connectError))
    }
  }

  const handleConnectTikTok = async () => {
    setConnectMenuOpen(false)
    try {
      const result = await tiktokConnectMutation.mutateAsync()
      if (result?.hint) console.info('[TikTok OAuth]', result.hint)
      if (result?.url) window.location.href = result.url
    } catch (connectError) {
      toast.error(getErrorMessage(connectError))
    }
  }

  /** Re-sync must go back through the same provider that created the connection. */
  const handleResync = (connection) => {
    if (connection.provider === 3) return handleConnectThreads()
    if (connection.provider === 4) return handleConnectTikTok()
    return handleConnectMeta()
  }

  const handleProviderAction = (provider) => {
    if (provider.id === 'zalo' && (!zalo || zalo.status.data?.available !== true)) return
    if (provider.connectAction === 'meta') {
      handleConnectMeta()
      return
    }
    if (provider.connectAction === 'threads') {
      handleConnectThreads()
      return
    }
    if (provider.connectAction === 'tiktok') {
      handleConnectTikTok()
      return
    }
    if (provider.connectAction === 'zalo' && zalo) {
      setConnectMenuOpen(false)
      void zalo.handleConnect(null)
      return
    }
    if (provider.connectAction === 'manual') {
      openCreate()
      return
    }
    toast.error(`${provider.label} sắp hỗ trợ`)
  }

  const handleDisconnect = async (connection) => {
    if (
      !confirmAction(
        `Ngắt kết nối tài khoản "${connection.displayName}"? Các kênh thuộc tài khoản sẽ bị tắt.`,
      )
    ) {
      return
    }
    try {
      await disconnectMutation.mutateAsync(connection.id)
      toast.success('Đã ngắt kết nối tài khoản')
    } catch (err) {
      toast.error(getErrorMessage(err))
    }
  }

  const toggleExpanded = (id) => {
    setExpandedIds((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  const isLoading = connectionsLoading || channelsLoading
  const isError = connectionsError || channelsError
  const error = connectionsErr || channelsErr

  const refetchAll = () => {
    refetchConnections()
    refetchChannels()
  }

  return (
    <section className="platforms-page">
      <PageHeader
        title="Platforms / Kênh"
        description="Kết nối theo tài khoản (Meta…) — sync Pages, Instagram, Groups; thêm provider sau không đổi layout"
        actions={
          canManageChannels && activeTab === 'channels' ? (
            <div className="platforms-header-actions">
              <div className="connect-menu">
                <button
                  type="button"
                  className="btn btn-primary"
                  onClick={() => setConnectMenuOpen((v) => !v)}
                  aria-expanded={connectMenuOpen}
                >
                  + Connect
                </button>
                {connectMenuOpen && (
                  <ul className="connect-menu-list">
                    {PROVIDER_CATALOG.filter((entry) => entry.id !== 'zalo' || zalo?.status.data?.available === true).map((entry) => {
                      const p = entry.id !== 'zalo' ? entry : { ...entry, connectAction: 'zalo', description: 'Kết nối Zalo OA' }
                      return <li key={p.id}>
                        <button
                          type="button"
                          className="connect-menu-item"
                          disabled={!p.supported || (p.connectAction === 'zalo' && zalo?.busy)}
                          onClick={() => handleProviderAction(p)}
                        >
                          <strong>{p.label}</strong>
                          <span>{p.description}</span>
                        </button>
                      </li>
                    })}
                  </ul>
                )}
              </div>
              <button type="button" className="btn btn-secondary" onClick={openCreate}>
                Kết nối thủ công
              </button>
            </div>
          ) : null
        }
      />

      <div className="platforms-tabs" role="tablist" aria-label="Phần trang kênh">
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'channels'}
          className={`platforms-tab${activeTab === 'channels' ? ' is-active' : ''}`}
          onClick={() => setActiveTab('channels')}
        >
          Kênh
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'groups'}
          className={`platforms-tab${activeTab === 'groups' ? ' is-active' : ''}`}
          onClick={() => setActiveTab('groups')}
        >
          Nhóm kênh
        </button>
      </div>

      {activeTab === 'groups' ? (
        <ChannelGroupTab />
      ) : (
        <>
          <div className="card card-body platforms-filter">
            <div className="form-group" style={{ marginBottom: 0 }}>
              <label htmlFor="channel-keyword">Tìm tài khoản / kênh</label>
              <input
                id="channel-keyword"
                value={keyword}
                onChange={(event) => setKeyword(event.target.value)}
                placeholder="Tên tài khoản, page, group…"
              />
            </div>
          </div>

          {zalo && <ZaloOaConnectionPanel status={zalo.status} onRetry={zalo.status.refetch} onConnect={zalo.handleConnect} onDisconnect={zalo.handleDisconnect} busy={zalo.busy} />}

          {isLoading && <LoadingState />}
          {isError && <ErrorState message={getErrorMessage(error)} onRetry={refetchAll} />}

          {!isLoading && !isError && (
            <>
              <div className="connections-list">
                <h2 className="platforms-section-title">Tài khoản đã kết nối</h2>
                {filteredConnections.length === 0 ? (
                  <EmptyState message="Chưa có tài khoản nào. Bấm + Connect → Meta, Threads hoặc TikTok." />
                ) : (
                  filteredConnections.map((connection) => (
                    <ConnectionCard
                      key={connection.id}
                      connection={connection}
                      expanded={expandedIds.has(connection.id)}
                      onToggle={() => toggleExpanded(connection.id)}
                      canManage={canManageChannels}
                      onResync={() => handleResync(connection)}
                      onDisconnect={() => handleDisconnect(connection)}
                      onEditChannel={openEdit}
                      onDeleteChannel={handleDelete}
                      resyncPending={
                        metaConnectMutation.isPending
                        || threadsConnectMutation.isPending
                        || tiktokConnectMutation.isPending
                      }
                    />
                  ))
                )}
              </div>

              {orphanChannels.length > 0 && (
                <div className="orphan-channels">
                  <h2 className="platforms-section-title">Kênh thủ công / chưa gắn tài khoản</h2>
                  <div className="card platforms-table">
                    <SocialChannelTable
                      items={orphanChannels}
                      isLoading={false}
                      isError={false}
                      onEdit={openEdit}
                      onDelete={handleDelete}
                      canManage={canManageChannels}
                      emptyMessage="Không có kênh thủ công"
                    />
                  </div>
                </div>
              )}
            </>
          )}

          <SocialChannelFormModal
            open={modalOpen}
            onClose={() => setModalOpen(false)}
            initialData={editingItem}
            defaultPlatform={1}
            onSubmit={handleSubmit}
            isSubmitting={createMutation.isPending || updateMutation.isPending}
            errorMessage={formError}
          />
        </>
      )}
    </section>
  )
}
