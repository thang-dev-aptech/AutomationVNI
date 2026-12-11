import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef } from 'react'
import { unwrapApiData } from '@/shared/utils/apiHelpers'
import { pageMessageApi, pageMessageKeys } from '../services/pageMessageApi'

export function createPageMessageRequestId() {
  const crypto = globalThis.crypto
  if (typeof crypto?.randomUUID === 'function') return crypto.randomUUID()
  if (typeof crypto?.getRandomValues !== 'function') throw new Error('Không thể tạo mã gửi tin')
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 0x0f) | 0x40
  bytes[8] = (bytes[8] & 0x3f) | 0x80
  const hex = Array.from(bytes, (value) => value.toString(16).padStart(2, '0')).join('')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}

export function usePageMessageList(params) {
  return useQuery({
    queryKey: pageMessageKeys.list(params),
    queryFn: async () => unwrapApiData(await pageMessageApi.filter(params)),
    refetchInterval: 30_000,
  })
}

export function usePageMessageSummary() {
  return useQuery({
    queryKey: pageMessageKeys.summary,
    queryFn: async () => unwrapApiData(await pageMessageApi.summary()),
    refetchInterval: 30_000,
  })
}

export function usePageConversation(id) {
  return useQuery({
    queryKey: pageMessageKeys.detail(id),
    queryFn: async () => unwrapApiData(await pageMessageApi.get(id)),
    enabled: Boolean(id),
    refetchInterval: id ? 20_000 : false,
  })
}

function useInvalidateMessages() {
  const queryClient = useQueryClient()
  return () => queryClient.invalidateQueries({ queryKey: pageMessageKeys.all })
}

export function useSyncPageMessages() {
  const invalidate = useInvalidateMessages()
  return useMutation({
    mutationFn: async (payload) => unwrapApiData(await pageMessageApi.sync(payload)),
    onSuccess: invalidate,
  })
}

export function useSubscribePageMessages() {
  return useMutation({
    mutationFn: async () => unwrapApiData(await pageMessageApi.subscribeFacebook()),
  })
}

export function useSendPageMessage() {
  const invalidate = useInvalidateMessages()
  const requestRef = useRef(null)
  return useMutation({
    retry: 0,
    mutationFn: async ({ id, text, platform }) => {
      const isZalo = Number(platform) === 6 || platform === 'Zalo'
      if (!isZalo) {
        requestRef.current = null
        return unwrapApiData(await pageMessageApi.send(id, text))
      }
      const previous = requestRef.current
      const clientRequestId = previous?.retryable && previous.id === id && previous.text === text
        ? previous.clientRequestId
        : createPageMessageRequestId()
      requestRef.current = { id, text, clientRequestId, retryable: false }
      try {
        const result = await pageMessageApi.send(id, text, clientRequestId)
        requestRef.current = null
        return unwrapApiData(result)
      } catch (error) {
        const status = error?.response?.status
        requestRef.current = !error?.response || status === 408 || status >= 500
          ? { id, text, clientRequestId, retryable: true }
          : null
        throw error
      }
    },
    onSuccess: invalidate,
  })
}

export function usePageMessageWorkflow() {
  const invalidate = useInvalidateMessages()
  return useMutation({
    mutationFn: async ({ id, action, value }) => {
      if (action === 'status') return unwrapApiData(await pageMessageApi.setStatus(id, value))
      if (action === 'assign') return unwrapApiData(await pageMessageApi.assign(id, value))
      if (action === 'note') return unwrapApiData(await pageMessageApi.note(id, value))
      throw new Error(`Unknown message action: ${action}`)
    },
    onSuccess: invalidate,
  })
}
