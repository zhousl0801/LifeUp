import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { ApiError, clearLedgerOverviewDetailsCache, getApiErrorMessage, isRetryableStartupError, readCachedSnapshot } from '../api/client'
import { fetchLedger, initializeLedger } from '../api/ledger'
import type { InitializeLedgerInput, LedgerOverview } from '../types/ledger'
import type { AssetTrend, TrendRange } from '../types/trend'

export type LedgerLoadStatus = 'ready' | 'missing' | 'error'

export const useLedgerStore = defineStore('ledger', () => {
  const overview = ref<LedgerOverview | null>(readCachedSnapshot<LedgerOverview>('/api/ledger') ?? null)
  const isLoading = ref(false)
  const isSaving = ref(false)
  const errorMessage = ref<string | null>(null)
  const lastLoadStatus = ref<LedgerLoadStatus | null>(null)
  const lastErrorRetryable = ref(false)
  const isInitialized = computed(() => overview.value !== null)
  const trendRange = ref<TrendRange>('week')
  const trendCache = ref<Partial<Record<TrendRange, AssetTrend>>>({})

  function setTrend(range: TrendRange, trend: AssetTrend): void {
    trendRange.value = range
    trendCache.value[range] = trend
  }

  function clearTrendCache(): void {
    trendCache.value = {}
  }

  let loadSequence = 0

  async function load(): Promise<LedgerLoadStatus> {
    const sequence = ++loadSequence
    isLoading.value = true
    errorMessage.value = null
    lastErrorRetryable.value = false

    try {
      const data = await fetchLedger()
      if (sequence !== loadSequence) return lastLoadStatus.value ?? 'ready'
      overview.value = data
      lastLoadStatus.value = 'ready'
      return 'ready'
    } catch (error) {
      if (sequence !== loadSequence) return lastLoadStatus.value ?? 'error'
      if (error instanceof ApiError && error.status === 404) {
        overview.value = null
        clearTrendCache()
        clearLedgerOverviewDetailsCache()
        lastLoadStatus.value = 'missing'
        return 'missing'
      }

      if (!overview.value) errorMessage.value = getApiErrorMessage(error, '无法连接服务器，请检查网络或后端服务。')
      lastErrorRetryable.value = isRetryableStartupError(error)
      lastLoadStatus.value = 'error'
      return 'error'
    } finally {
      if (sequence === loadSequence) isLoading.value = false
    }
  }

  async function initialize(input: InitializeLedgerInput): Promise<LedgerOverview> {
    isSaving.value = true

    try {
      const result = await initializeLedger(input)
      loadSequence++
      isLoading.value = false
      clearTrendCache()
      overview.value = result
      errorMessage.value = null
      lastErrorRetryable.value = false
      lastLoadStatus.value = 'ready'
      return result
    } finally {
      isSaving.value = false
    }
  }

  return {
    overview,
    isLoading,
    isSaving,
    errorMessage,
    lastLoadStatus,
    lastErrorRetryable,
    isInitialized,
    trendRange,
    trendCache,
    setTrend,
    clearTrendCache,
    load,
    initialize
  }
})
