import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { unwrapApiData } from '@/shared/utils/apiHelpers'
import { zaloOaApi } from '../services/zaloOaApi'
import { socialChannelQueryKeys } from '../services/socialChannelApi'

const statusKey = ['zalo-oa', 'status']

export function useZaloOaStatus(enabled) {
  return useQuery({
    queryKey: statusKey,
    queryFn: async () => unwrapApiData(await zaloOaApi.status()),
    enabled,
    retry: false,
  })
}

export function useZaloOaConnect() {
  return useMutation({ mutationFn: async (id) => unwrapApiData(await zaloOaApi.connect(id)) })
}

export function useZaloOaDisconnect() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (id) => unwrapApiData(await zaloOaApi.disconnect(id)),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: statusKey }),
        queryClient.invalidateQueries({ queryKey: socialChannelQueryKeys.all }),
      ])
    },
  })
}
