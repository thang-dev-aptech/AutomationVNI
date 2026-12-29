import React, { useState, useEffect, useLayoutEffect, useCallback, useRef } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { inboxApi } from './api/inboxApi'
import { useAuth } from '../../auth/useAuth'
import InboxFilterBar from './components/InboxFilterBar'
import InboxSourceTabs from './components/InboxSourceTabs'
import InboxChannelBubbles from './components/InboxChannelBubbles'
import { ZALO_KIND, channelsOfKind, scopeZaloKind, zaloKindOf } from './components/zaloKindFilter'
import InboxList from './components/InboxList'
import InboxDetail from './components/InboxDetail'
import ZaloPeopleResults from './components/ZaloPeopleResults'
import ZaloPersonDraft from './components/ZaloPersonDraft'
import Button from '../../shared/components/Button'
import useZaloPeopleSearch, { showsZaloPeople } from './components/useZaloPeopleSearch'
import { canReplyTo, conversationKey } from './components/inboxDetailHelpers'
import { isZaloConversation } from './components/zaloReply'
import CustomerPanel from './components/CustomerPanel'
import {
  getInitialCustomerPanelOpen,
  isNarrowInbox,
  kindFromSearchParams,
  useNarrowInbox,
} from './inboxHelpers'
import './InboxFeature.css'
import { safeErrorCode } from '../../shared/utils/safeErrorLog'

/**
 * Mốc hoạt động khách của item (ms, theo đồng hồ server); không có/không hợp lệ → 0. Dấu "đã đọc" chỉ so
 * với mốc này, không dùng giờ trình duyệt: đồng hồ client chạy trước không được che tin khách mới hơn.
 */
const activityMs = (item) => {
  const t = item?.lastCustomerActivityAt ? new Date(item.lastCustomerActivityAt).getTime() : 0
  return Number.isNaN(t) ? 0 : t
}

/** Chi tiết đang hiển thị trên màn hình (desktop luôn hiện; màn hẹp chỉ khi đang ở chế độ xem chi tiết). */
const isDetailOnScreen = (mobileView) => {
  if (mobileView === 'detail') return true
  if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return true
  return !window.matchMedia('(max-width: 900px)').matches
}

/** Item danh sách dựng từ chi tiết, cho hội thoại được mở mà chưa chắc có trong danh sách. */
const itemFromDetail = (id, kind, detailData) => {
  const conv = detailData.conversation || detailData.thread || detailData
  return {
    id,
    kind,
    socialChannelId: conv.socialChannelId || detailData.socialChannelId || null,
    channelName: conv.channelName || detailData.channelName || null,
    displayName: conv.participantName || conv.authorName || conv.displayName || 'Khách hàng',
    snippet: conv.snippet || conv.messages?.[0]?.text || conv.message || '',
    // Chỉ dùng mốc của server: mốc này là dấu đã đọc khi tự chọn, không lấy giờ trình duyệt.
    lastCustomerActivityAt: conv.lastCustomerActivityAt || conv.lastMessageAt || conv.commentedAt || null,
    status: conv.inboxStatus || conv.status || 1,
    assignedUserId: conv.assignedUserId || null,
    assignedTo: conv.assignedTo || null,
    // Chi tiết không trả số chưa đọc của danh sách: null = chưa biết, mở ra vẫn phải gọi /read.
    unreadCount: typeof conv.unreadCount === 'number' ? conv.unreadCount : null,
    canReply: conv.canReply ?? false,
    tags: detailData.tags || [],
  }
}

/**
 * Dòng được phép vẽ khi danh sách đang giữ (tải theo `loaded`) chưa khớp bộ lọc: đổi sang nguồn khác thì bỏ hết,
 * đổi sang tài khoản khác thì chỉ giữ dòng của tài khoản đó. Mở rộng về "Tất cả" thì giữ.
 */
const rowsInScope = (rows, loaded, filters) => {
  if (filters.source && loaded.source !== filters.source) return []
  if (filters.socialChannelId && loaded.socialChannelId !== filters.socialChannelId) {
    return rows.filter((row) => row.socialChannelId === filters.socialChannelId)
  }
  return rows
}

export const InboxFeature = () => {
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
  const { user, canCare, isReadOnly, isAdmin, isContentManager, isReviewer } = useAuth()
  // Tập "vừa đọc" key: `${kind}:${id}` -> timestamp (ms). Dùng để chống hồi sinh badge khi polling merge.
  const readTimestampsRef = useRef(new Map())
  // Lượt đọc hiện hành theo kind:id (token tăng dần) để hoàn tác đúng lượt khi API từ chối.
  const readAttemptsRef = useRef(new Map())
  const readSeqRef = useRef(0)
  const loadListRef = useRef(null)
  const markItemReadRef = useRef(null)
  const searchParamsRef = useRef(searchParams)
  const invalidatedDeepLinkIdRef = useRef(null)

  // State
  const [items, setItems] = useState([])
  // Bộ lọc mà `items` đã được tải theo.
  const [itemsScope, setItemsScope] = useState({ source: null, socialChannelId: null })
  const itemsScopeRef = useRef(itemsScope)
  const [selectedItem, setSelectedItem] = useState(null)
  // Hồ sơ và chi tiết luôn đi kèm khoá kind:id đã tải; lệch khoá đang chọn thì coi như chưa có.
  const [customerProfile, setCustomerProfile] = useState({ key: null, data: null })
  const [detailState, setDetailState] = useState({ key: null, data: null, loading: false })
  // Bắt đầu ở trạng thái đang tải để lần vẽ đầu không báo nhầm hộp thư trống.
  const [loadingList, setLoadingList] = useState(true)
  const [error, setError] = useState(null)

  const activeKey = conversationKey(selectedItem)
  const detailMatches = detailState.key === activeKey
  const detail = detailMatches ? detailState.data : null
  const loadingDetail = Boolean(activeKey) && (!detailMatches || detailState.loading)
  const activeProfile = customerProfile.key === activeKey ? customerProfile.data : null

  // Cho callback bất đồng bộ biết khoá và chi tiết đang hiển thị ở thời điểm chúng chạy.
  const activeKeyRef = useRef(activeKey)
  const activeDetailRef = useRef({ detail, loading: loadingDetail })
  const detailReqRef = useRef(0)
  const normalDetailReqRef = useRef(null)
  const pendingDetailsRef = useRef(new Map())
  useLayoutEffect(() => {
    activeKeyRef.current = activeKey
    activeDetailRef.current = { detail, loading: loadingDetail }
  })

  useLayoutEffect(() => {
    searchParamsRef.current = searchParams
    if (!searchParams.get('id')) invalidatedDeepLinkIdRef.current = null
  })

  // Customer panel & responsive. Bố cục một cột không lấy trạng thái đã lưu từ desktop.
  const narrow = useNarrowInbox()
  const [showCustomerPanel, setShowCustomerPanel] = useState(() =>
    isNarrowInbox() ? false : getInitialCustomerPanelOpen(),
  )
  const [seenNarrow, setSeenNarrow] = useState(narrow)
  if (narrow !== seenNarrow) {
    setSeenNarrow(narrow)
    if (narrow) setShowCustomerPanel(false)
  }
  const toggleCustomerPanel = () => {
    setShowCustomerPanel((prev) => {
      const next = !prev
      try {
        localStorage.setItem('crm_customer_panel_open', String(next))
      } catch {
        // ignore
      }
      return next
    })
  }

  // Pagination state: index, size=30, Total/Items
  const [pageIndex, setPageIndex] = useState(1)
  const [total, setTotal] = useState(0)
  const [loadingMore, setLoadingMore] = useState(false)
  const [pageError, setPageError] = useState(null)
  const isLoadingMoreRef = useRef(false)
  const listRef = useRef(null)

  const totalRef = useRef(0)
  const pageIndexRef = useRef(1)
  const itemsRef = useRef([])
  // Tăng mỗi lần tải lại theo bộ lọc mới: response của bộ lọc cũ (loadMore/polling) bị bỏ.
  const listGenRef = useRef(0)
  // Làm mới nền: số thứ tự lượt gọi và lượt mới nhất đã được nhận; phản hồi cũ về muộn không ghi đè số mới.
  const backgroundSeqRef = useRef(0)
  const backgroundAppliedRef = useRef(0)

  // Đồng bộ ref ngay lúc commit (layout effect): useEffect có thể chạy muộn sau khi DOM đã hiện
  // "30 / 75", khiến "Tải thêm" bấm ngay lúc đó thấy total cũ (0) và bị bỏ qua.
  useLayoutEffect(() => {
    totalRef.current = total
  }, [total])

  useLayoutEffect(() => {
    pageIndexRef.current = pageIndex
  }, [pageIndex])

  useLayoutEffect(() => {
    itemsRef.current = items
    itemsScopeRef.current = itemsScope
  }, [items, itemsScope])

  // Auxiliary data
  const [channels, setChannels] = useState([])
  const [users, setUsers] = useState([])
  const [tags, setTags] = useState([])
  const [sources, setSources] = useState([])
  const [channelActivity, setChannelActivity] = useState(null)
  const [channelPreviewRefreshVersion, setChannelPreviewRefreshVersion] = useState(0)

  // Filters — source từ ?source=, kind khởi tạo từ ?kind= (ClientApp redirect /messages|/comments)
  const [filters, setFilters] = useState({
    socialChannelId: null,
    source: searchParams?.get?.('source') || null,
    kind: kindFromSearchParams(searchParams),
    status: null,
    assignedFilter: 'all',
    tagId: null,
    unreadOnly: false,
    zaloKind: null,
    keyword: '',
  })

  // Đồng bộ URL khi URL query thay đổi từ ngoài (back/forward), ngay trong lúc render.
  const urlSource = searchParams?.get?.('source') || null
  const urlKind = kindFromSearchParams(searchParams)
  const urlStamp = `${urlSource ?? ''}\0${urlKind ?? ''}`
  const [seenUrlStamp, setSeenUrlStamp] = useState(urlStamp)
  if (seenUrlStamp !== urlStamp) {
    setSeenUrlStamp(urlStamp)
    setFilters((prev) => {
      if (prev.source !== urlSource || prev.kind !== urlKind) {
        return { ...prev, source: urlSource, kind: urlKind }
      }
      return prev
    })
  }

  const handleChangeFilters = (requested) => {
    const nextFilters = scopeZaloKind(requested, channelActivity)
    const changesConversationScope = nextFilters.source !== filters.source || nextFilters.socialChannelId !== filters.socialChannelId
    if (changesConversationScope) {
      const nextParams = new URLSearchParams(searchParams)
      invalidatedDeepLinkIdRef.current = searchParamsRef.current?.get?.('id') || null
      nextParams.delete('id')
      if (nextFilters.source) {
        nextParams.set('source', nextFilters.source)
      } else {
        nextParams.delete('source')
      }
      searchParamsRef.current = nextParams
      setSearchParams(nextParams, { replace: true })
      listGenRef.current++
      // Chỉ bỏ hội thoại đang mở khi nó có thể nằm ngoài phạm vi mới; mở rộng về "Tất cả" thì giữ.
      const leavesSource = Boolean(nextFilters.source) && nextFilters.source !== filters.source
      const leavesChannel = Boolean(nextFilters.socialChannelId) && selectedItem?.socialChannelId !== nextFilters.socialChannelId
      if (leavesSource || leavesChannel) setSelectedItem(null)
    }
    setFilters(nextFilters)
  }

  // Responsive mobile state: 'list' | 'detail'
  const [mobileView, setMobileView] = useState('list')
  const mobileViewRef = useRef(mobileView)
  useLayoutEffect(() => {
    mobileViewRef.current = mobileView
  })

  // Người bạn Zalo chưa có hội thoại đang mở ở khung chat. Ref đổi ngay trong hàm chọn, cho phần chạy sau await.
  const [selectedPerson, setSelectedPerson] = useState(null)
  const selectedPersonRef = useRef(null)
  // Tăng ở mọi thao tác chọn người, chọn hội thoại, quay lại, đổi phạm vi: phần chạy sau await thấy số đã đổi thì thôi.
  const selectSeqRef = useRef(0)
  const openingRef = useRef(null) // số của lần mở hội thoại đang chờ chi tiết
  const [openError, setOpenError] = useState(null)

  // Đổi nguồn, tài khoản, hoặc sang bộ lọc không còn chat 1-1 Zalo cá nhân (kể cả do URL) thì bỏ người đang chọn.
  const personScope = `${filters.source}\0${filters.socialChannelId}\0${filters.kind === 2 || filters.zaloKind === ZALO_KIND.OA}`
  const [seenPersonScope, setSeenPersonScope] = useState(personScope)
  if (seenPersonScope !== personScope) {
    setSeenPersonScope(personScope)
    setOpenError(null)
    if (selectedPerson) {
      setSelectedPerson(null)
      setMobileView('list')
    }
  }
  useLayoutEffect(() => {
    selectSeqRef.current += 1
    selectedPersonRef.current = null
  }, [personScope])

  const changeSelection = (person = null) => {
    selectSeqRef.current += 1
    selectedPersonRef.current = person
    setSelectedPerson(person)
    setOpenError(null)
  }

  const isMountedRef = useRef(true)
  const channelActivityRequestRef = useRef(0)
  const channelActivitySourceRef = useRef(filters.source)

  const loadChannelActivity = useCallback(async (source) => {
    const requestId = ++channelActivityRequestRef.current
    try {
      const rows = await inboxApi.getChannelActivity(source)
      if (!isMountedRef.current || requestId !== channelActivityRequestRef.current || !Array.isArray(rows)) return

      setChannelActivity({ source, rows })
      if (channelActivitySourceRef.current !== source) {
        channelActivitySourceRef.current = source
        setFilters((current) => {
          if (current.source !== source || !current.socialChannelId) return current
          if (rows.some((channel) => channel.socialChannelId === current.socialChannelId)) return current
          return { ...current, socialChannelId: null }
        })
      }
    } catch {
      // Giữ số liệu gần nhất của nguồn khi làm mới thất bại.
    }
  }, [])

  // 1. Fetch metadata (channels, users, tags) & sources
  const loadSources = useCallback(async () => {
    try {
      const sourcesData = await inboxApi.getSources()
      if (isMountedRef.current && Array.isArray(sourcesData)) {
        setSources(sourcesData)
      }
    } catch {
      // ignore in mock environments
    }
  }, [])

  useEffect(() => {
    isMountedRef.current = true
    const loadMetadata = async () => {
      try {
        const [channelsData, usersData, tagsData] = await Promise.allSettled([
          inboxApi.listChannels(),
          inboxApi.listUsers(),
          inboxApi.listTags(),
        ])
        if (isMountedRef.current) {
          if (channelsData.status === 'fulfilled') setChannels(channelsData.value || [])
          if (usersData.status === 'fulfilled') setUsers(usersData.value || [])
          if (tagsData.status === 'fulfilled') setTags(tagsData.value || [])
        }
      } catch {
        // ignore in mock environments
      }
    }
    async function loadMeta() {
      await loadMetadata()
    }
    async function loadSrc() {
      await loadSources()
    }
    void loadMeta()
    void loadSrc()

    return () => {
      isMountedRef.current = false
    }
  }, [loadSources])

  // 2. Fetch list of conversations & comments (foreground: index=1, size=30; background: index=1, merge)
  const loadList = useCallback(
    async (isBackground = false) => {
      const paramsAtCall = searchParamsRef.current
      setChannelPreviewRefreshVersion((version) => version + 1)
      if (!isBackground) {
        listGenRef.current++
        // loadMore của bộ lọc cũ (nếu còn treo) không được chặn loadMore của bộ lọc mới.
        isLoadingMoreRef.current = false
        setLoadingMore(false)
        setLoadingList(true)
        setError(null)
        setPageError(null)
        setPageIndex(1)
        if (listRef.current) {
          listRef.current.scrollTop = 0
        }
      }
      const myGen = listGenRef.current
      const mySelectSeq = selectSeqRef.current
      const scope = { source: filters.source || null, socialChannelId: filters.socialChannelId || null }
      const myBackgroundSeq = isBackground ? ++backgroundSeqRef.current : 0
      void loadChannelActivity(filters.source)
      try {
        const req = {
          keyword: filters.keyword?.trim() || null,
          socialChannelId: filters.socialChannelId || null,
          source: filters.source || null,
          kind: filters.kind || null,
          status: filters.status || null,
          tagId: filters.tagId || null,
          unreadOnly: filters.unreadOnly || null,
          zaloKind: zaloKindOf(filters),
          index: 1,
          size: 30,
        }

        if (filters.assignedFilter === 'mine') {
          req.assignedMine = true
        } else if (filters.assignedFilter === 'unassigned') {
          req.unassignedOnly = true
        } else if (filters.assignedFilter && filters.assignedFilter !== 'all') {
          req.assignedUserId = filters.assignedFilter
        }

        const data = await inboxApi.filter(req)
        if (myGen !== listGenRef.current) return
        if (isBackground) {
          // Lượt nền cũ về sau lượt nền mới hơn đã được nhận thì bỏ; lượt mới lỗi thì lượt cũ vẫn được nhận.
          if (myBackgroundSeq < backgroundAppliedRef.current) return
          backgroundAppliedRef.current = myBackgroundSeq
        }
        const fetchedItems = data?.items || data?.Items || (Array.isArray(data) ? data : [])
        const rawTotal =
          data?.total ??
          data?.Total ??
          data?.totalCount ??
          data?.TotalCount ??
          (isBackground ? totalRef.current : fetchedItems.length)

        if (isMountedRef.current) {
          setTotal(rawTotal)
          if (isBackground) {
            // Polling nền: chỉ index=1, merge (cập nhật item cũ, chèn item mới lên đầu),
            // giữ các trang đã tải và hội thoại đang chọn.
            // Item có mặt ở trang 1 mới xếp đúng thứ tự trang 1 lên đầu (kể cả item cũ vừa có
            // hoạt động mới); phần còn lại giữ thứ tự cũ phía sau.
            const loaded = itemsScopeRef.current
            setItemsScope(scope)
            setItems((all) => {
              const prev = rowsInScope(all, loaded, filters)
              const prevMap = new Map(prev.map((it) => [`${it.kind}:${it.id}`, it]))
              const page1Keys = new Set(fetchedItems.map((it) => `${it.kind}:${it.id}`))
              const head = fetchedItems.map((it) => {
                const key = `${it.kind}:${it.id}`
                const prevItem = prevMap.get(key)
                let unreadCount = it.unreadCount

                const readAt = readTimestampsRef.current.get(key)
                if (readAt !== undefined) {
                  const parsedTime = it.lastCustomerActivityAt
                    ? new Date(it.lastCustomerActivityAt).getTime()
                    : 0
                  const activityTime = isNaN(parsedTime) ? 0 : parsedTime
                  if (activityTime <= readAt) {
                    unreadCount = 0
                  }
                }

                return {
                  ...prevItem,
                  ...it,
                  unreadCount: unreadCount ?? prevItem?.unreadCount ?? 0,
                }
              })
              const rest = prev.filter((it) => !page1Keys.has(`${it.kind}:${it.id}`))
              return [...head, ...rest]
            })
          } else {
            let itemsToDisplay = fetchedItems.map((it) => {
              const key = `${it.kind}:${it.id}`
              const readAt = readTimestampsRef.current.get(key)
              if (readAt !== undefined) {
                const parsedTime = it.lastCustomerActivityAt
                  ? new Date(it.lastCustomerActivityAt).getTime()
                  : 0
                const activityTime = isNaN(parsedTime) ? 0 : parsedTime
                if (activityTime <= readAt) {
                  return { ...it, unreadCount: 0 }
                }
              }
              return it
            })
            const urlTargetId = paramsAtCall?.get?.('id')
            const targetId = urlTargetId && urlTargetId !== invalidatedDeepLinkIdRef.current ? urlTargetId : null
            const targetKind = kindFromSearchParams(paramsAtCall) || (paramsAtCall?.get?.('kind') === 'comment' ? 2 : 1)

            // URL có kind thì phải khớp cả kind: tin nhắn và bình luận có thể trùng id.
            const urlKind = kindFromSearchParams(paramsAtCall)
            let targetItem = targetId
              ? itemsToDisplay.find(
                  (it) => String(it.id) === String(targetId) && (!urlKind || it.kind === urlKind),
                )
              : null

            if (targetId && !targetItem) {
              try {
                let detailData = null
                if (targetKind === 2) {
                  detailData = await inboxApi.getComment(targetId)
                } else {
                  detailData = await inboxApi.getMessage(targetId)
                }
                if (detailData && myGen === listGenRef.current) {
                  targetItem = itemFromDetail(targetId, targetKind, detailData)
                  if (!filters.socialChannelId || targetItem.socialChannelId === filters.socialChannelId) {
                    itemsToDisplay = [targetItem, ...itemsToDisplay]
                  } else {
                    targetItem = null
                  }
                }
              } catch {
                // If fetching target item fails, fall through gracefully
              }
            }

            if (myGen !== listGenRef.current) return
            setItemsScope(scope)
            setItems(itemsToDisplay)
            // Người dùng đã tự chọn trong lúc tải, đang xem một người bạn, hoặc đang chờ mở hội thoại: chỉ cập nhật danh sách.
            if (mySelectSeq !== selectSeqRef.current || selectedPersonRef.current || openingRef.current === selectSeqRef.current) return
            // Hội thoại được tự chọn (từ URL hoặc item đầu) mà chi tiết hiện trên màn hình thì cũng là đã mở:
            // đánh dấu đã đọc như khi bấm chọn (kể cả khi chưa biết số chưa đọc). Giữ nguyên lựa chọn cũ thì
            // không đánh dấu lại.
            const autoSelect = (item) =>
              setSelectedItem(
                item.unreadCount !== 0 && isDetailOnScreen(mobileViewRef.current)
                  ? markItemReadRef.current(item)
                  : item,
              )
            const current = itemsToDisplay.find((it) => conversationKey(it) === activeKeyRef.current)
            if (targetItem) {
              if (conversationKey(targetItem) === activeKeyRef.current) setSelectedItem(targetItem)
              else autoSelect(targetItem)
            } else if (current) {
              setSelectedItem(current)
            } else if (itemsToDisplay.length > 0) {
              autoSelect(itemsToDisplay[0])
            } else {
              setItems([])
              setSelectedItem(null)
            }
          }
        }
      } catch (err) {
        if (isMountedRef.current && !isBackground && myGen === listGenRef.current) {
          setError(err?.response?.data?.message || err?.message || 'Không thể tải danh sách hộp thư')
        }
      } finally {
        if (isMountedRef.current && !isBackground && myGen === listGenRef.current) {
          setLoadingList(false)
        }
      }
    },
    [filters, loadChannelActivity],
  )

  // 3. Load next page (infinite scroll & fallback button)
  const loadMore = useCallback(async () => {
    if (isLoadingMoreRef.current || loadingList || itemsRef.current.length >= totalRef.current) return
    isLoadingMoreRef.current = true
    setLoadingMore(true)
    setPageError(null)

    const nextIndex = pageIndexRef.current + 1
    const myGen = listGenRef.current
    try {
      const req = {
        keyword: filters.keyword?.trim() || null,
        socialChannelId: filters.socialChannelId || null,
        source: filters.source || null,
        kind: filters.kind || null,
        status: filters.status || null,
        tagId: filters.tagId || null,
        unreadOnly: filters.unreadOnly || null,
        zaloKind: zaloKindOf(filters),
        index: nextIndex,
        size: 30,
      }

      if (filters.assignedFilter === 'mine') {
        req.assignedMine = true
      } else if (filters.assignedFilter === 'unassigned') {
        req.unassignedOnly = true
      } else if (filters.assignedFilter && filters.assignedFilter !== 'all') {
        req.assignedUserId = filters.assignedFilter
      }

      const data = await inboxApi.filter(req)
      if (myGen !== listGenRef.current) return
      const rawItems = data?.items || data?.Items || (Array.isArray(data) ? data : [])
      const rawTotal = data?.total ?? data?.Total ?? data?.totalCount ?? data?.TotalCount ?? totalRef.current

      if (isMountedRef.current) {
        setTotal(rawTotal)
        setItems((prev) => {
          const seen = new Set(prev.map((it) => `${it.kind}:${it.id}`))
          const unique = rawItems
            .filter((it) => !seen.has(`${it.kind}:${it.id}`))
            .map((it) => {
              const key = `${it.kind}:${it.id}`
              const readAt = readTimestampsRef.current.get(key)
              if (readAt !== undefined) {
                const parsedTime = it.lastCustomerActivityAt
                  ? new Date(it.lastCustomerActivityAt).getTime()
                  : 0
                const activityTime = isNaN(parsedTime) ? 0 : parsedTime
                if (activityTime <= readAt) {
                  return { ...it, unreadCount: 0 }
                }
              }
              return it
            })
          return [...prev, ...unique]
        })
        setPageIndex(nextIndex)
      }
    } catch (err) {
      if (isMountedRef.current && myGen === listGenRef.current) {
        setPageError(err?.response?.data?.message || err?.message || 'Không thể tải thêm hội thoại')
      }
    } finally {
      // Bộ lọc đã đổi: cờ/loading thuộc về lượt tải mới, đừng đụng vào.
      if (myGen === listGenRef.current) {
        if (isMountedRef.current) setLoadingMore(false)
        isLoadingMoreRef.current = false
      }
    }
  }, [filters, loadingList])

  const handleRetryPage = () => {
    loadMore()
  }

  useLayoutEffect(() => {
    loadListRef.current = loadList
  }, [loadList])

  useEffect(() => {
    async function load() {
      await loadList()
    }
    void load()
  }, [loadList])

  // 4. Auto-refresh periodically (20s) & when returning to tab
  useEffect(() => {
    const timer = setInterval(() => {
      loadList(true)
      loadSources()
    }, 20000)

    const handleFocus = () => {
      loadList(true)
      loadSources()
    }

    const handleVisibilityChange = () => {
      if (document.visibilityState === 'visible') {
        loadList(true)
        loadSources()
      }
    }

    window.addEventListener('focus', handleFocus)
    document.addEventListener('visibilitychange', handleVisibilityChange)

    return () => {
      clearInterval(timer)
      window.removeEventListener('focus', handleFocus)
      document.removeEventListener('visibilitychange', handleVisibilityChange)
    }
  }, [loadList, loadSources])

  // 5. Tải chi tiết: mỗi lần đổi khoá tải một lần. Kết quả chỉ được nhận khi khoá vẫn đang chọn
  // và đây là lượt tải mới nhất.
  const loadDetail = useCallback(async (target, { silent = false } = {}) => {
    const key = conversationKey(target)
    if (!key || key !== activeKeyRef.current) return false
    const reqId = ++detailReqRef.current
    const pending = pendingDetailsRef.current
    pending.set(key, (pending.get(key) || 0) + 1)
    if (!silent) {
      normalDetailReqRef.current = { key, reqId }
      setDetailState((prev) => ({ key, data: prev.key === key ? prev.data : null, loading: true }))
    }
    let data = null
    let succeeded = false
    try {
      data = target.kind === 1 ? await inboxApi.getMessage(target.id) : await inboxApi.getComment(target.id)
      succeeded = true
    } catch {
      // Silent refresh retains the last verified detail.
    } finally {
      const remaining = pending.get(key) - 1
      if (remaining) pending.set(key, remaining)
      else pending.delete(key)
    }
    if (!isMountedRef.current || key !== activeKeyRef.current) return false
    const latest = reqId === detailReqRef.current
    const normalSettled = !silent && normalDetailReqRef.current?.reqId === reqId
    if (normalSettled) normalDetailReqRef.current = null
    if (latest || normalSettled) {
      setDetailState((prev) => {
        if (prev.key !== key) return prev
        return {
          key,
          data: latest && (succeeded || !silent) ? data : prev.data,
          loading: normalSettled ? false : prev.loading,
        }
      })
    }
    return latest && succeeded ? data : false
  }, [])

  const selectedId = selectedItem?.id
  const selectedKind = selectedItem?.kind
  useEffect(() => {
    async function loadSelected() {
      if (selectedId) await loadDetail({ id: selectedId, kind: selectedKind })
    }
    void loadSelected()
  }, [selectedId, selectedKind, loadDetail])

  useEffect(() => {
    if (!selectedId) return undefined
    const target = { id: selectedId, kind: selectedKind }
    const refresh = () => {
      if (document.visibilityState === 'hidden' || !isDetailOnScreen(mobileViewRef.current)) return
      if (pendingDetailsRef.current.has(conversationKey(target))) return
      void loadDetail(target, { silent: true })
    }
    const timer = setInterval(refresh, 20000)
    window.addEventListener('focus', refresh)
    document.addEventListener('visibilitychange', refresh)
    return () => {
      clearInterval(timer)
      window.removeEventListener('focus', refresh)
      document.removeEventListener('visibilitychange', refresh)
    }
  }, [selectedId, selectedKind, loadDetail])

  // Handlers

  // Read bị từ chối: chỉ hoàn tác khi đây vẫn là lượt hiện hành của kind:id. Lượt cũ thất bại
  // muộn không được gỡ marker của lượt mới hơn (đã/đang đọc); lượt mới thất bại sau khi các lượt
  // trước đó cũng đã thất bại thì khôi phục về trạng thái trước lượt thất bại đầu tiên.
  const rollbackReadAttempt = (key, attempt) => {
    attempt.status = 'failed'
    if (readAttemptsRef.current.get(key) !== attempt) return

    let origin = attempt
    while (origin.prev && origin.prev.status === 'failed') origin = origin.prev
    if (origin.prev) readAttemptsRef.current.set(key, origin.prev)
    else readAttemptsRef.current.delete(key)

    if (!isMountedRef.current) return
    const markers = readTimestampsRef.current
    // Marker đã bị thay (vd. vừa gửi trả lời thành công): giữ nguyên, chỉ làm mới từ server.
    if (markers.get(key) === attempt.marker) {
      if (origin.priorMarker === undefined) markers.delete(key)
      else markers.set(key, origin.priorMarker)

      const restore = origin.priorUnread
      if (restore > 0) {
        const matches = (it) => it && `${it.kind}:${it.id}` === key
        const withUnread = (it) => ({ ...it, unreadCount: Math.max(it.unreadCount || 0, restore) })
        setItems((prev) => prev.map((it) => (matches(it) ? withUnread(it) : it)))
        setSelectedItem((prev) => (matches(prev) ? withUnread(prev) : prev))
      }
    }
    loadListRef.current?.(true)
  }

  const canMarkRead = !isReadOnly && (isAdmin || isContentManager || isReviewer || canCare)

  // Đánh dấu đã đọc hội thoại vừa mở (bấm chọn hoặc tự chọn khi tải): gỡ badge lạc quan và gọi /read.
  // Trả về item để đặt làm lựa chọn (badge 0 nếu đã đánh dấu).
  const markItemRead = (item) => {
    if (!canMarkRead) return item
    const key = `${item.kind}:${item.id}`
    const marker = activityMs(item)
    // Lượt đọc này giữ lại trạng thái trước đó để hoàn tác nếu API từ chối.
    const attempt = {
      token: ++readSeqRef.current,
      marker,
      priorMarker: readTimestampsRef.current.get(key),
      priorUnread: item.unreadCount > 0 ? item.unreadCount : 0,
      prev: readAttemptsRef.current.get(key),
      status: 'pending',
    }
    readAttemptsRef.current.set(key, attempt)
    readTimestampsRef.current.set(key, marker)

    if (item.unreadCount > 0) {
      setItems((prev) =>
        prev.map((it) =>
          it.kind === item.kind && it.id === item.id ? { ...it, unreadCount: 0 } : it,
        ),
      )
    }

    Promise.resolve(inboxApi.markRead(item.kind, item.id)).then(
      () => {
        attempt.status = 'ok'
      },
      (err) => {
        console.warn('inboxApi.markRead error:', safeErrorCode(err))
        rollbackReadAttempt(key, attempt)
      },
    )
    return item.unreadCount !== 0 ? { ...item, unreadCount: 0 } : item
  }
  useLayoutEffect(() => {
    markItemReadRef.current = markItemRead
  })

  // Bạn bè Zalo khớp từ khoá, hiện dưới danh sách hội thoại.
  // Tài khoản đang chọn đã biết là OA thì không có bạn bè Zalo để tìm.
  const selectedChannel = channelActivity?.rows.find((row) => row.socialChannelId === filters.socialChannelId)
  const zaloPeople = useZaloPeopleSearch({
    q: filters.keyword,
    channelId: filters.socialChannelId || null,
    enabled: showsZaloPeople(filters, !isReadOnly && (isAdmin || isContentManager || isReviewer))
      && selectedChannel?.isZaloPersonal !== false,
  })

  const showConversation = (item) => {
    const nextSelected = markItemRead(item)
    setSelectedItem(nextSelected)
    setMobileView('detail')
    // Đổi khoá thì effect tải; bấm lại đúng hội thoại đang mở thì làm mới tại đây.
    if (conversationKey(item) === activeKeyRef.current) loadDetail(nextSelected)
  }

  const handleSelectItem = (item) => {
    if (!item) return
    changeSelection()
    showConversation(item)
  }

  // Mở một hội thoại chỉ biết mã. Khung hiện tại giữ nguyên cho tới khi có chi tiết.
  const openConversation = async (id) => {
    const seq = ++selectSeqRef.current
    openingRef.current = seq
    setOpenError(null)
    let data
    try {
      data = await inboxApi.getMessage(id)
    } catch {
      data = null
    }
    if (seq !== selectSeqRef.current || !isMountedRef.current) return
    openingRef.current = null
    // Lần tải danh sách bắt đầu trong lúc chờ không được tự chọn dòng khác đè lên hội thoại này.
    selectSeqRef.current += 1
    if (!data) {
      setOpenError({ id })
      return
    }
    const listed = itemsRef.current.find((it) => it.kind === 1 && it.id === id)
    selectedPersonRef.current = null
    setSelectedPerson(null)
    showConversation(listed ?? itemFromDetail(id, 1, data))
  }

  // Id còn trên URL không được kéo khung về hội thoại cũ ở lần tải sau: bỏ như khi đổi nguồn.
  const dropDeepLink = () => {
    const nextParams = new URLSearchParams(searchParamsRef.current)
    if (!nextParams.get('id')) return
    invalidatedDeepLinkIdRef.current = nextParams.get('id')
    nextParams.delete('id')
    searchParamsRef.current = nextParams
    setSearchParams(nextParams, { replace: true })
  }

  const handleSelectPerson = (person) => {
    dropDeepLink()
    if (person.conversationId) {
      void openConversation(person.conversationId)
      return
    }
    changeSelection(person)
    setSelectedItem(null)
    setMobileView('detail')
  }

  // Tin đầu tiên đã tạo hội thoại (hoặc đồng nghiệp tạo trước): ghi vào dòng bạn bè và tải lại danh sách,
  // kể cả khi người dùng đã rời khung.
  const handlePersonLinked = (personId, conversationId) => {
    zaloPeople.linkConversation(personId, conversationId)
    loadListRef.current?.(true)
  }

  // Chỉ chuyển khung khi người đó vẫn đang được chọn và không có hội thoại nào khác đang chờ mở.
  const handlePersonConversation = (personId, conversationId) => {
    if (selectedPersonRef.current?.personId === personId && openingRef.current !== selectSeqRef.current) {
      void openConversation(conversationId)
    }
  }

  const handleBackToList = () => {
    changeSelection()
    setMobileView('list')
  }

  // Lệnh ghi nhận target do component đang hiển thị truyền vào, không đọc lại selectedItem sau
  // await. Chỉ gửi khi target vẫn là hội thoại đang chọn; sau khi đã gửi, kết quả chỉ cập nhật
  // hội thoại đó.
  // Lệnh ghi xong sau await thì bộ lọc có thể đã đổi: làm mới bằng loadList mới nhất, không dùng
  // bản đóng trên bộ lọc cũ của lần render tạo handler (bug 0c7ff9c5).
  const refreshListInBackground = () => loadListRef.current?.(true)

  const assertActive = (target) => {
    if (!target?.id || conversationKey(target) !== activeKeyRef.current) {
      throw new Error('Hội thoại đã thay đổi, thao tác chưa được thực hiện')
    }
  }

  const patchSelected = (target, patch) => {
    const key = conversationKey(target)
    setSelectedItem((prev) => (conversationKey(prev) === key ? { ...prev, ...patch } : prev))
  }

  // Gửi Zalo cá nhân làm máy chủ đổi trạng thái và người phụ trách. Hai ô đầu hội thoại và khung khách đọc
  // selectedItem, tải danh sách nền không đổi nó. Trả false khi tải lại hội thoại hỏng để bong bóng còn giữ.
  const handlePersonalSent = async () => {
    const target = selectedItem
    const refreshed = await loadDetail(target, { silent: true })
    if (refreshed === false) return false
    const conv = refreshed?.conversation
    if (conv?.inboxStatus) {
      // Nhân viên tự đổi trong lúc đang tải thì giữ lựa chọn của họ.
      setSelectedItem((prev) => (
        conversationKey(prev) === conversationKey(target) && prev.status === target.status && prev.assignedUserId === target.assignedUserId
          ? { ...prev, status: conv.inboxStatus, assignedUserId: conv.assignedUserId || null, assignedTo: conv.assignedTo || null }
          : prev
      ))
    }
    refreshListInBackground() // không đợi: danh sách hỏng không được làm bong bóng kẹt
    return true
  }

  // TẠM THỜI (demo): server bật Messenger giả thì gửi không tới Facebook và khách giả tự trả lời sau vài giây.
  const [mockMessaging, setMockMessaging] = useState(false)
  useEffect(() => {
    let alive = true
    inboxApi.mockStatus?.().then((on) => { if (alive) setMockMessaging(Boolean(on)) })
    return () => { alive = false }
  }, [])

  const refreshAfterMockReply = (target) => {
    setTimeout(() => {
      if (activeKeyRef.current !== conversationKey(target)) {
        refreshListInBackground()
        return
      }
      loadDetail(target)
      refreshListInBackground()
    }, 5500)
  }

  const handleMockIncoming = async (target, text) => {
    assertActive(target)
    await inboxApi.mockIncoming(target.id, text)
    await loadDetail(target)
    await refreshListInBackground()
  }

  const handleSendReply = async (text, target, options) => {
    try {
      assertActive(target)
    } catch (err) {
      err.notSent = true
      throw err
    }
    const { detail: currentDetail, loading } = activeDetailRef.current
    if (isReadOnly || !canReplyTo(target, currentDetail, loading)) {
      const err = new Error('Hội thoại chưa xác nhận được quyền trả lời')
      err.notSent = true
      throw err
    }
    const isZalo = target.kind === 1 && isZaloConversation(target, currentDetail?.conversation)
    try {
      if (target.kind === 1) {
        if (isZalo) await inboxApi.sendMessage(target.id, text, options)
        else await inboxApi.sendMessage(target.id, text)
      } else {
        await inboxApi.replyComment(target.id, text)
      }
    } catch (err) {
      if (isZalo) {
        const refreshed = await loadDetail(target, { silent: true })
        await refreshListInBackground()
        if (err && typeof err === 'object') {
          err.zaloRefreshSucceeded = Boolean(refreshed)
          if (refreshed) err.zaloDeliveryState = refreshed.conversation?.replyPolicy?.deliveryState ?? null
        }
      }
      throw err
    }
    readTimestampsRef.current.set(conversationKey(target), activityMs(target))
    await loadDetail(target, { silent: isZalo })
    await refreshListInBackground()
    if (!isZalo && mockMessaging && target.kind === 1) refreshAfterMockReply(target)
  }

  const handleAddNote = async (note, target) => {
    assertActive(target)
    if (target.kind === 1) {
      await inboxApi.addMessageNote(target.id, note)
    } else {
      await inboxApi.addCommentNote(target.id, note)
    }
    await loadDetail(target)
  }

  const handleChangeStatus = async (status, target) => {
    assertActive(target)
    if (target.kind === 1) {
      await inboxApi.setMessageStatus(target.id, status)
    } else {
      await inboxApi.setCommentStatus(target.id, status)
    }
    patchSelected(target, { status })
    await refreshListInBackground()
    await loadDetail(target)
  }

  const handleAssign = async (userId, userName, target) => {
    assertActive(target)
    const payload = { assignedUserId: userId, assignedTo: userName }
    if (target.kind === 1) {
      await inboxApi.assignMessage(target.id, payload)
    } else {
      await inboxApi.assignComment(target.id, payload)
    }
    patchSelected(target, payload)
    await refreshListInBackground()
    await loadDetail(target)
  }

  const handleAttachTag = async (tagId, target) => {
    assertActive(target)
    await inboxApi.attachTag(tagId, target.kind === 1 ? 1 : 2, target.id)
    await loadDetail(target)
    await refreshListInBackground()
  }

  const handleDetachTag = async (tagId, target) => {
    assertActive(target)
    await inboxApi.detachTag(tagId, target.kind === 1 ? 1 : 2, target.id)
    await loadDetail(target)
    await refreshListInBackground()
  }

  const handleNavigateCustomer = (target) => {
    const custId = typeof target === 'string' ? target : target?.id
    if (custId) {
      navigate(`/customers/${custId}`)
    } else {
      navigate('/customers')
    }
  }

  const rows = rowsInScope(items, itemsScope, filters)
  const listTotal = rows.length === items.length ? total : 0
  const openAlert = openError && (
    <div className="crm-inbox-open-error" role="alert">
      <span>Chưa mở được hội thoại.</span>
      <Button type="button" variant="secondary" size="sm" onClick={() => void openConversation(openError.id)}>Thử lại</Button>
    </div>
  )

  return (
    <div
      className={`crm-inbox-grid crm-inbox-mobile-${mobileView} ${!showCustomerPanel ? 'crm-inbox-grid--no-customer' : ''}`}
      data-testid="inbox-feature"
    >
      {/* Cột nền tảng rồi danh sách */}
      <div className="crm-inbox-list-pane">
        <InboxSourceTabs
          variant="rail"
          sources={sources}
          selectedSource={filters.source}
          onSelectSource={(source) => handleChangeFilters({ ...filters, source })}
        />
        <InboxChannelBubbles
          key={filters.source ?? 'all'}
          channels={channelActivity?.source === filters.source ? channelsOfKind(channelActivity.rows, zaloKindOf(filters)) : []}
          selectedChannelId={filters.socialChannelId}
          source={filters.source}
          refreshVersion={channelPreviewRefreshVersion}
          onSelectChannel={(socialChannelId) => handleChangeFilters({ ...filters, socialChannelId })}
          onSelectConversation={handleSelectItem}
        />
        <div className="crm-inbox-sidebar">
        <InboxFilterBar
          channels={channels}
          tags={tags}
          users={users}
          filters={filters}
          onChangeFilters={handleChangeFilters}
          onSearchSubmit={() => loadList()}
        />

        <InboxList
          items={rows}
          selectedId={selectedItem?.id}
          onSelectItem={handleSelectItem}
          loading={loadingList}
          error={error}
          total={listTotal}
          hasMore={rows.length < listTotal}
          loadingMore={loadingMore}
          pageError={pageError}
          onLoadMore={loadMore}
          onRetryPage={handleRetryPage}
          listRef={listRef}
        />
        {!selectedPerson && openAlert}
        <ZaloPeopleResults
          items={zaloPeople.items}
          more={zaloPeople.more}
          error={zaloPeople.error}
          shownConversationIds={new Set(rows.map((item) => item.id))}
          selectedPersonId={selectedPerson?.personId}
          onSelect={handleSelectPerson}
        />
        </div>
      </div>

      {/* Middle Column: Chat Detail */}
      {selectedPerson ? (
        <ZaloPersonDraft
          key={selectedPerson.personId}
          person={selectedPerson}
          narrow={narrow}
          notice={openAlert}
          // Tên trống thì để trống: chữ thay trên đầu khung không được đi vào tin gửi khách.
          variables={{ customerName: selectedPerson.name, employeeName: user?.displayName || user?.userName, channelName: selectedPerson.accountName }}
          onBack={handleBackToList}
          onConversation={(conversationId) => handlePersonConversation(selectedPerson.personId, conversationId)}
          onLinked={(conversationId) => handlePersonLinked(selectedPerson.personId, conversationId)}
        />
      ) : <InboxDetail
        item={selectedItem}
        detail={detail}
        loading={loadingDetail}
        users={users}
        tags={tags}
        canCare={canCare}
        isReadOnly={isReadOnly}
        onBack={handleBackToList}
        onSendReply={handleSendReply}
        onRefreshDetail={({ background = false } = {}) => (
          background && pendingDetailsRef.current.has(conversationKey(selectedItem))
            ? Promise.resolve(false)
            : loadDetail(selectedItem, { silent: true })
        )}
        onPersonalSent={handlePersonalSent}
        onAddNote={handleAddNote}
        onChangeStatus={handleChangeStatus}
        onAssign={handleAssign}
        onAttachTag={handleAttachTag}
        onDetachTag={handleDetachTag}
        onNavigateCustomer={handleNavigateCustomer}
        linkedCustomerId={activeProfile?.linked ? activeProfile?.customer?.id : null}
        onOpenCustomerPanel={showCustomerPanel ? undefined : toggleCustomerPanel}
        mockMessaging={mockMessaging}
        onMockIncoming={handleMockIncoming}
      />}

      {/* Right Column: Customer Panel */}
      {showCustomerPanel && (
        <CustomerPanel
          item={selectedItem}
          tags={tags}
          isReadOnly={isReadOnly}
          canCare={canCare}
          onClose={toggleCustomerPanel}
          onCustomerLoaded={(data) => setCustomerProfile({ key: activeKey, data })}
        />
      )}
    </div>
  )
}

export default InboxFeature
