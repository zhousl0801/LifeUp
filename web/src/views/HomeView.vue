<script setup lang="ts">
import { useStartup } from '../composables/useStartup'
import { storeToRefs } from 'pinia'
import { computed, onActivated, onBeforeUnmount, onDeactivated, onMounted, ref, shallowRef, useTemplateRef } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { fetchBadges, type BadgeOverview } from '../api/badges'
import { fetchCategories } from '../api/categories'
import { fetchAssetTrend, fetchDayChange, fetchMonthChange } from '../api/ledger'
import { quoteRefreshHasBusinessChanges, refreshQuotes } from '../api/quotes'
import { expireMemoryReads, getApiErrorMessage, isReadCacheFresh, readCachedSnapshot } from '../api/client'
import { toast } from '../composables/useMessage'
import { QuoteRefreshFollowUpError } from '../composables/quoteRefresh'
import { useSlidingIndicator } from '../composables/useSlidingIndicator'
import BadgeSeal from '../components/BadgeSeal.vue'
import HomeBadgeSheet from '../components/HomeBadgeSheet.vue'
import MonthlyReviewSheet from '../components/MonthlyReviewSheet.vue'
import QuoteRefreshButton from '../components/QuoteRefreshButton.vue'
import AppNav from '../components/AppNav.vue'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import MoneyAmount from '../components/MoneyAmount.vue'
import AssetDistribution from '../components/AssetDistribution.vue'
import AssetTrendChart from '../components/AssetTrendChart.vue'
import BottomSheet from '../components/BottomSheet.vue'
import HomeSkeleton from '../components/HomeSkeleton.vue'
import LoadingButton from '../components/LoadingButton.vue'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { useLedgerStore } from '../stores/ledger'
import { getHighestSystemBadge } from '../utils/badgeStatus'
import { addAmounts, amountTone, calculatePercent, formatBusinessDate, formatMoney, formatSignedMoney, subtractAmounts, todayInBusinessTimeZone } from '../utils/format'
import { buildAssetTrend, trendAmountLabel } from '../utils/trend'
import type { DayInvestmentChange, MonthChange } from '../types/ledger'
import type { AssetTrend, AssetTrendPoint, TrendRange } from '../types/trend'

defineOptions({ name: 'HomeView' })

const rangeOptions: { value: TrendRange; label: string }[] = [
  { value: 'week', label: '7日' },
  { value: 'month', label: '1月' },
  { value: 'quarter', label: '3月' },
  { value: 'all', label: '全部' }
]

const router = useRouter()
const ledgerStore = useLedgerStore()
const { overview, isLoading, errorMessage, lastLoadStatus, trendRange, trendCache } = storeToRefs(ledgerStore)
const today = ref(todayInBusinessTimeZone())
const hasFreshOverview = shallowRef(!!overview.value && isReadCacheFresh('/api/ledger'))
const showSkeleton = computed(() => !overview.value || (!hasFreshOverview.value && isLoading.value))
const skeletonPaused = computed(() => !overview.value && !isLoading.value && !!errorMessage.value)
const overviewStale = computed(() => !!overview.value && lastLoadStatus.value === 'error' && !isLoading.value)
const trendPath = (range: TrendRange) => `/api/ledger/trend?range=${range}`
const cachedTrend = readCachedSnapshot<AssetTrend>(trendPath(trendRange.value))
if (cachedTrend && !trendCache.value[trendRange.value]) ledgerStore.setTrend(trendRange.value, cachedTrend)
const trend = computed(() => trendCache.value[trendRange.value] ?? null)
const { amountsMasked } = storeToRefs(useHomePreferencesStore())
const trendSelection = ref<AssetTrendPoint | null>(null)
const pendingTrendRange = ref<TrendRange | null>(null)
const trendLoading = computed(() => pendingTrendRange.value !== null)
const pendingTrendLabel = computed(() => rangeOptions.find(option => option.value === pendingTrendRange.value)?.label)
const trendError = ref('')
let trendSequence = 0
const dayChange = ref<MonthChange | null>(readCachedSnapshot<MonthChange>('/api/ledger/day-change') ?? null)
const monthChange = ref<MonthChange | null>(readCachedSnapshot<MonthChange>('/api/ledger/month-change') ?? null)
const changeScope = ref<'day' | 'month'>('day')
const scopeTrackRef = useTemplateRef<HTMLElement>('scopeTrack')
const rangeTrackRef = useTemplateRef<HTMLElement>('rangeTrack')
const dayChangeError = ref('')
const monthChangeError = ref('')
const dayChangeLoading = shallowRef(false)
const monthChangeLoading = shallowRef(false)
const changeSheetOpen = ref(false)
let dayChangeSequence = 0
let monthChangeSequence = 0
const badgeOverview = ref<BadgeOverview | null>(readCachedSnapshot<BadgeOverview>('/api/ledger/badges') ?? null)
const badgeSheetOpen = shallowRef(false)
const badgeError = shallowRef('')
const badgeLoading = shallowRef(false)
let badgeSequence = 0
const hasBadges = computed(() => (badgeOverview.value?.badges.length ?? 0) > 0)
const highestBadge = computed(() => badgeOverview.value ? getHighestSystemBadge(badgeOverview.value.badges) : null)
const showBadgePill = computed(() =>
  !showSkeleton.value && Boolean(overview.value) && (hasBadges.value || Boolean(badgeError.value))
)
const badgePillNeutral = computed(() =>
  amountsMasked.value || Boolean(badgeError.value) || !highestBadge.value
)
const badgePillClass = computed(() => {
  if (badgeError.value) return amountsMasked.value ? ['is-masked', 'is-unavailable'] : 'is-unavailable'
  if (amountsMasked.value) return 'is-masked'
  return highestBadge.value ? `tier-${highestBadge.value.systemTier}` : 'is-unreached'
})
const badgePillLabel = computed(() => (badgePillNeutral.value ? '勋章' : highestBadge.value!.systemTier))
const badgePillAriaLabel = computed(() => {
  if (badgeError.value) {
    return hasBadges.value
      ? '资产勋章未更新，点击查看上次记录或重试'
      : '资产勋章暂时无法读取，点击重试'
  }
  return amountsMasked.value || !highestBadge.value
    ? '资产勋章，点击查看详情'
    : `最高历史勋章 ${highestBadge.value.systemTier}，点击查看详情`
})
const quoteRefreshing = ref(false)
const quoteError = ref('')

const monthFlow = computed(() => {
  const { income = 0, expense = 0 } = overview.value?.month ?? {}
  const total = addAmounts(income, expense)
  const dominant = total === 0 ? undefined
    : income >= expense * 4 ? 'income'
    : expense >= income * 4 ? 'expense' : undefined

  return {
    incomeWidth: total > 0 ? `${calculatePercent(income, total)}%` : '0%',
    expenseWidth: total > 0 ? `${calculatePercent(expense, total)}%` : '0%',
    dominant
  }
})

const daysRecorded = computed(() => {
  if (!overview.value) {
    return 0
  }

  return Math.max(0, daysBetween(overview.value.startDate, today.value))
})

const trendReady = computed(() => daysRecorded.value >= 7)
const { ready: scopePillReady, animated: scopePillAnimated, indicatorStyle: scopePillStyle } = useSlidingIndicator(
  scopeTrackRef,
  changeScope,
  { watchExtra: [overview, showSkeleton] }
)
const { ready: rangePillReady, animated: rangePillAnimated, indicatorStyle: rangePillStyle } = useSlidingIndicator(
  rangeTrackRef,
  trendRange,
  { watchExtra: [overview, trendReady, showSkeleton] }
)
const trendProgress = computed(() => Math.min(100, Math.round(daysRecorded.value / 7 * 100)))
const updateDate = computed(() => overview.value?.asOfDate ?? today.value)
const totalAmountParts = computed(() => {
  const [integer, fraction = '00'] = formatMoney(overview.value?.totalAssets ?? 0).split('.')
  return { integer: integer ?? '0', fraction }
})
const assetTrendSeries = computed(() => trend.value ? buildAssetTrend(trend.value) : null)
const selectedPoint = computed(() => {
  const series = assetTrendSeries.value

  if (!series) {
    return null
  }

  const date = trendSelection.value?.date

  return series.points.find((point) => point.date === date) ?? series.latest
})
const showTrendDates = computed(() => !trendSelection.value && !overviewStale.value &&
  selectedPoint.value?.value === overview.value?.totalAssets)
const activeChange = computed(() => changeScope.value === 'day' ? dayChange.value : monthChange.value)
const activeChangeCompatible = computed(() => !!activeChange.value
  && (!(overviewStale.value || isLoading.value) || activeChange.value.to === overview.value?.asOfDate))
const activeChangeError = computed(() =>
  changeScope.value === 'day' ? dayChangeError.value : monthChangeError.value)
const activeChangeLoading = computed(() =>
  changeScope.value === 'day' ? dayChangeLoading.value : monthChangeLoading.value)
const changeSheetTitle = computed(() => changeScope.value === 'day' ? '当日变化构成' : '本月变化构成')
const addedRecords = computed(() => activeChange.value?.addedRecords ?? 0)
const priorFundDisclosure = computed(() => {
  if (!activeChangeCompatible.value || changeScope.value !== 'day') return null

  const disclosure = dayChange.value?.priorFundDisclosure
  if (!disclosure || disclosure.date >= (dayChange.value?.to ?? today.value)) return null

  return disclosure
})
const priorStockProfit = computed(() => {
  if (!activeChangeCompatible.value || changeScope.value !== 'day') return null
  const stock = dayChange.value?.priorStockProfit
  return stock && stock.date < (dayChange.value?.to ?? today.value) ? stock : null
})
const displayedChange = computed(() => {
  const change = activeChange.value
  if (!activeChangeCompatible.value || !change?.hasComparableData || change.comparableChange === null) return null

  return addAmounts(change.comparableChange, priorFundDisclosure.value?.profit ?? 0, priorStockProfit.value?.profit ?? 0)
})
const displayedAssetChanges = computed(() => {
  if (!activeChangeCompatible.value) return undefined
  const changes = activeChange.value?.assetChanges
  if (!changes) return changes

  const priorByType = { fund: priorFundDisclosure.value, stock: priorStockProfit.value }
  return changes.map((item) => {
    if (item.isNew || (item.assetType !== 'fund' && item.assetType !== 'stock')) return item
    const prior = priorByType[item.assetType]
    if (!prior) return item

    const change = item.change === null ? prior.profit : addAmounts(item.change, prior.profit)
    const baselineAmount = item.baselineAmount != null
      ? subtractAmounts(item.baselineAmount, prior.profit)
      : item.baselineAmount
    return { ...item, change, baselineAmount }
  })
})
const hasChangeContext = computed(() => displayedChange.value !== null && !!(priorFundDisclosure.value || priorStockProfit.value))
const dayDetailGroups = computed(() => {
  const detail = dayChange.value?.dayBreakdown
  if (!detail || changeScope.value !== 'day') return []

  const rows: { label: string; amount: number | null; calculation?: DayInvestmentChange | null }[] = [
    { label: '现金收入', amount: detail.cashIncome },
    { label: '现金支出', amount: -detail.cashExpense },
    { label: '公积金缴存', amount: detail.providentDeposit },
    { label: '基金盈亏', amount: detail.fund?.profit ?? null, calculation: detail.fund },
    { label: '股票盈亏', amount: detail.stock?.profit ?? null, calculation: detail.stock },
    { label: '贵金属盈亏', amount: detail.gold?.profit ?? null, calculation: detail.gold }
  ]
  if (detail.cashAdjustment) rows.push({ label: '现金核对差额', amount: detail.cashAdjustment })
  if (detail.holdingAdjustment) rows.push({ label: '持仓核对差额', amount: detail.holdingAdjustment })
  if (detail.otherDifference) rows.push({ label: '其他余额差额', amount: detail.otherDifference })

  if (amountsMasked.value) return [{ label: '', rows }]
  return [
    { label: '资产增加', rows: rows.filter(row => row.amount !== null && row.amount > 0) },
    { label: '资产减少', rows: rows.filter(row => row.amount !== null && row.amount < 0) },
    { label: '持平或暂无数据', rows: rows.filter(row => row.amount === 0 || row.amount === null) }
  ].filter(group => group.rows.length > 0)
})
const changePercent = computed(() => {
  const change = activeChange.value

  if (displayedChange.value === null || !change?.comparableBase) {
    return null
  }

  return calculatePercent(displayedChange.value, change.comparableBase)
})

function daysBetween(from: string, to: string): number {
  const start = Date.parse(`${from}T00:00:00Z`)
  const end = Date.parse(`${to}T00:00:00Z`)

  if (Number.isNaN(start) || Number.isNaN(end)) {
    return 0
  }

  return Math.round((end - start) / 86_400_000)
}

function percentLabel(value: number | null): string {
  if (value === null) {
    return ''
  }

  const sign = value > 0 ? '+' : ''

  return `${sign}${value.toFixed(2)}%`
}

function selectPoint(point: AssetTrendPoint): void {
  trendSelection.value = point
}

function openChangeSheet(): void {
  changeSheetOpen.value = true
}

async function loadOverview() {
  return ledgerStore.load()
}

let ledgerLoadEpoch = 0

function invalidateOverviewDetails(): void {
  trendSequence++
  dayChangeSequence++
  monthChangeSequence++
  badgeSequence++
  pendingTrendRange.value = null
  dayChangeLoading.value = false
  monthChangeLoading.value = false
  badgeLoading.value = false
}

async function loadBadges(fresh = false): Promise<void> {
  const sequence = ++badgeSequence
  badgeLoading.value = true
  try {
    const result = await fetchBadges(fresh)
    if (sequence === badgeSequence) {
      badgeOverview.value = result
      badgeError.value = ''
    }
  } catch {
    if (sequence === badgeSequence) {
      badgeError.value = '勋章暂时无法读取，请稍后重试。'
    }
  } finally {
    if (sequence === badgeSequence) {
      badgeLoading.value = false
    }
  }
}

async function loadLedger(refreshStaleOnly = false): Promise<void> {
  const loadEpoch = ++ledgerLoadEpoch
  const range = trendRange.value
  const statusPromise = refreshStaleOnly && overview.value && isReadCacheFresh('/api/ledger')
    ? Promise.resolve('ready' as const)
    : loadOverview()
  const detailPromise = Promise.all([
    (!refreshStaleOnly || !trendCache.value[range] || !isReadCacheFresh(trendPath(range))) && loadTrend(range),
    (!refreshStaleOnly || !dayChange.value || !isReadCacheFresh('/api/ledger/day-change')) && loadDayChange(),
    (!refreshStaleOnly || !monthChange.value || !isReadCacheFresh('/api/ledger/month-change')) && loadMonthChange()
  ])
  const status = await statusPromise
  if (loadEpoch !== ledgerLoadEpoch) return

  if (status === 'missing') {
    hasFreshOverview.value = false
    invalidateOverviewDetails()
    dayChange.value = null
    monthChange.value = null
    badgeOverview.value = null
    badgeError.value = ''
    badgeSheetOpen.value = false
    trendSelection.value = null
    if (active) await router.replace({ name: 'setup' })
    return
  }

  if (status === 'ready') {
    hasFreshOverview.value = true
    void fetchCategories().catch(() => {
      // The entry page can retry independently if warming the cache fails.
    })
    if (!refreshStaleOnly || !badgeOverview.value || !isReadCacheFresh('/api/ledger/badges')) {
      void loadBadges()
    }
    await detailPromise
  }
}

function retryLoad(): void {
  if (isLoading.value) return
  hasFreshOverview.value = false
  void loadLedger()
}

async function loadTrend(range: TrendRange): Promise<void> {
  const sequence = ++trendSequence
  if (trendCache.value[range] && trendRange.value !== range) {
    trendRange.value = range
    trendSelection.value = null
  }
  pendingTrendRange.value = range
  trendError.value = ''

  try {
    const result = await fetchAssetTrend(range)
    if (sequence !== trendSequence) return

    ledgerStore.setTrend(range, result)
    trendSelection.value = null
  } catch {
    if (sequence === trendSequence) {
      trendError.value = '趋势暂时无法读取，请稍后重试。'
    }
  } finally {
    if (sequence === trendSequence) {
      pendingTrendRange.value = null
    }
  }
}

async function loadChanges(): Promise<void> {
  await Promise.all([loadDayChange(), loadMonthChange()])
}

async function loadDayChange(): Promise<void> {
  const sequence = ++dayChangeSequence
  dayChangeLoading.value = true
  dayChangeError.value = ''

  try {
    const result = await fetchDayChange()
    if (sequence === dayChangeSequence) {
      dayChange.value = result
    }
  } catch {
    if (sequence === dayChangeSequence) {
      dayChangeError.value = '当日变化暂时无法读取，请稍后重试。'
    }
  } finally {
    if (sequence === dayChangeSequence) {
      dayChangeLoading.value = false
    }
  }
}

async function loadMonthChange(): Promise<void> {
  const sequence = ++monthChangeSequence
  monthChangeLoading.value = true
  monthChangeError.value = ''

  try {
    const result = await fetchMonthChange()
    if (sequence === monthChangeSequence) {
      monthChange.value = result
    }
  } catch {
    if (sequence === monthChangeSequence) {
      monthChangeError.value = '本月变化暂时无法读取，请稍后重试。'
    }
  } finally {
    if (sequence === monthChangeSequence) {
      monthChangeLoading.value = false
    }
  }
}

async function syncQuotes(getRefresh?: () => ReturnType<typeof refreshQuotes> | undefined): Promise<void> {
  if (showSkeleton.value || !overview.value || isLoading.value || quoteRefreshing.value) {
    return
  }

  const pending = getRefresh?.()
  if (getRefresh && !pending) return
  quoteRefreshing.value = true
  quoteError.value = ''

  try {
    const run = await (pending ?? refreshQuotes('all'))
    if (!active) return
    const failed = run.fundFailed + run.goldFailed + run.stockFailed
    const succeeded = run.fundSucceeded + run.goldSucceeded + run.stockSucceeded
    const automatic = pending !== undefined
    const businessDayChanged = overview.value.asOfDate !== today.value

    if (automatic && !quoteRefreshHasBusinessChanges(run) && !businessDayChanged) {
      if (failed > 0) toast.info(`刷新完成：成功 ${succeeded}，失败 ${failed}`)
      return
    }

    if (businessDayChanged) expireMemoryReads()
    void loadBadges(true)
    const [status] = await Promise.all([
      loadOverview(), loadTrend(pendingTrendRange.value ?? trendRange.value), loadChanges()
    ])
    if (status !== 'ready' || trendError.value || dayChangeError.value || monthChangeError.value) {
      quoteError.value = failed > 0
        ? `行情刷新失败 ${failed} 项，且页面数据未能完整重新加载。`
        : '行情请求已完成，但页面数据未能完整重新加载。'
      return
    }

    if (pending && !failed) return
    if (failed > 0) toast.info(`刷新完成：成功 ${succeeded}，失败 ${failed}`)
    else if (succeeded === 0) toast.info('暂无可刷新行情')
    else if (run.updated === 0) toast.info('行情已是最新')
    else toast.success(`已更新 ${run.updated} 项行情`)
  } catch (error) {
    if (error instanceof QuoteRefreshFollowUpError) {
      if (!active) return
      const businessDayChanged = overview.value.asOfDate !== today.value
      if (quoteRefreshHasBusinessChanges(error.completedRun) || businessDayChanged) {
        if (businessDayChanged) expireMemoryReads()
        void loadBadges(true)
        const [status] = await Promise.all([
          loadOverview(), loadTrend(pendingTrendRange.value ?? trendRange.value), loadChanges()
        ])
        if (!active) return
        if (status !== 'ready' || trendError.value || dayChangeError.value || monthChangeError.value) {
          quoteError.value = '部分行情已更新，但页面数据未能完整重新加载。'
        }
      }
      toast.error(getApiErrorMessage(error.cause, error.message))
      return
    }
    toast.error(getApiErrorMessage(error, '行情同步失败，请稍后重试。'))
  } finally {
    quoteRefreshing.value = false
  }
}

let active = true
let hasActivated = false
function refreshVisibleLedger() {
  if (!active || document.visibilityState === 'hidden' || isLoading.value) return

  const businessDay = todayInBusinessTimeZone()
  if (businessDay !== today.value) {
    today.value = businessDay
    hasFreshOverview.value = false
    expireMemoryReads()
    trendSelection.value = null
  }
  void loadLedger(true)
}

function deactivate(): void {
  active = false
  ledgerLoadEpoch++
  invalidateOverviewDetails()
}

const startup = useStartup()
onMounted(async () => {
  document.addEventListener('visibilitychange', refreshVisibleLedger)
  const read = loadLedger()
  const getRefresh = await startup?.register(read)
  if (active && overview.value && hasFreshOverview.value && getRefresh) void syncQuotes(getRefresh)
})
onActivated(() => {
  active = true
  if (hasActivated) {
    if (isLoading.value && document.visibilityState !== 'hidden') void loadLedger(true)
    else refreshVisibleLedger()
  }
  hasActivated = true
})
onDeactivated(deactivate)

onBeforeUnmount(() => {
  document.removeEventListener('visibilitychange', refreshVisibleLedger)
  deactivate()
})
</script>

<template>
  <main class="page home-page with-nav">
    <section class="home-hero">
      <header class="hero-top">
        <div class="hero-brand">
          <h1>总览</h1>
          <button
            v-if="showBadgePill"
            type="button"
            class="home-badge-pill"
            :class="badgePillClass"
            :data-tier="badgePillNeutral ? undefined : highestBadge?.systemTier"
            :aria-label="badgePillAriaLabel"
            @click="badgeSheetOpen = true"
          >
            <BadgeSeal
              :tier="badgePillNeutral ? 'legacy' : (highestBadge?.systemTier ?? 'legacy')"
              :masked="badgePillNeutral"
              size="xs"
            />
            <span class="home-badge-label">{{ badgePillLabel }}</span>
            <span v-if="badgeError" class="home-badge-status-dot" aria-hidden="true" />
          </button>
        </div>
        <div class="hero-actions">
          <span v-if="!showSkeleton && overview" class="hero-date">{{ formatBusinessDate(updateDate) }}</span>
          <QuoteRefreshButton :refreshing="quoteRefreshing" :disabled="showSkeleton || !overview || isLoading" on-hero @refresh="syncQuotes()" />
        </div>
      </header>

      <div v-if="!overview && !isLoading && errorMessage" class="home-status-strip is-error" role="alert">
        <span>{{ errorMessage }}</span>
        <LoadingButton class="status-retry" @click="retryLoad">重新加载</LoadingButton>
      </div>
      <div v-else-if="overviewStale" class="home-status-strip is-stale" role="status">
        <span>总览未更新，显示上次记录（截至 {{ formatBusinessDate(updateDate) }}）</span>
        <LoadingButton class="status-retry" @click="retryLoad">重试</LoadingButton>
      </div>
      <p v-if="quoteError" class="sync-note error" role="alert">{{ quoteError }}</p>

      <HomeSkeleton v-if="showSkeleton" section="hero" :paused="skeletonPaused" />
      <template v-else-if="overview">
        <div class="hero-amount">
          <p class="hero-label">
            {{ overview.coverageComplete ? '总资产' : '已记录资产' }}
            <AmountVisibilityButton />
          </p>
          <h2 class="hero-value" :style="amountsMasked ? undefined : { '--digits': totalAmountParts.integer.length }">
            <template v-if="amountsMasked">
              <span class="currency">¥</span>••••
            </template>
            <template v-else>
              <span class="currency">¥</span>{{ totalAmountParts.integer }}<span class="fraction">.{{ totalAmountParts.fraction }}</span>
            </template>
          </h2>

          <div class="hero-change-row">
            <button
              v-if="displayedChange !== null"
              type="button"
              class="hero-change"
              :aria-expanded="changeSheetOpen"
              @click="openChangeSheet"
            >
              <span v-if="!amountsMasked" class="change-arrow" aria-hidden="true" :class="amountTone(displayedChange)">{{ displayedChange > 0 ? '▲' : displayedChange < 0 ? '▼' : '—' }}</span>
              <b :class="amountsMasked ? '' : amountTone(displayedChange)">
                {{ amountsMasked ? '••••' : formatSignedMoney(displayedChange) }}
              </b>
              <span v-if="changePercent !== null && !amountsMasked" class="change-percent" :class="amountTone(changePercent)">
                {{ percentLabel(changePercent) }}
              </span>
              <span class="info-mark">ⓘ</span>
            </button>
            <span
              v-else-if="activeChangeLoading && !activeChangeCompatible"
              class="change-skeleton"
              aria-hidden="true"
            />
            <button
              v-else
              type="button"
              class="hero-change muted"
              :aria-expanded="changeSheetOpen"
              @click="openChangeSheet"
            >
              <span>{{ changeScope === 'day' ? '当日变化' : '本月变化' }}</span>
              <b>暂时算不出来</b>
              <span class="info-mark">ⓘ</span>
            </button>
            <div ref="scopeTrack" class="change-scope" :class="{ 'has-pill': scopePillReady }" role="group" aria-label="资产变化范围">
              <span
                v-if="scopePillReady"
                class="scope-pill"
                :class="{ 'is-animated': scopePillAnimated }"
                :style="scopePillStyle"
                aria-hidden="true"
              />
              <button
                type="button"
                :class="{ active: changeScope === 'day' }"
                :aria-pressed="changeScope === 'day'"
                @click="changeScope = 'day'"
              >当日</button>
              <button
                type="button"
                :class="{ active: changeScope === 'month' }"
                :aria-pressed="changeScope === 'month'"
                @click="changeScope = 'month'"
              >本月</button>
            </div>
          </div>
        </div>

        <section class="trend-panel" :aria-busy="trendLoading">
          <h2 class="sr-only">资产趋势</h2>

          <template v-if="trendReady">
            <AssetTrendChart
              v-if="(trend && assetTrendSeries) || (trendLoading && !trendError)"
              :trend="trend"
              :placeholder-range="pendingTrendRange ?? trendRange"
              :placeholder-end-date="today"
              variant="hero"
              :amounts-masked="amountsMasked"
              @select="selectPoint"
            />
            <p v-else-if="!trendError" class="hero-hint">还没有可展示的趋势数据。</p>
            <div v-if="trendLoading && (!trend || pendingTrendRange !== trendRange)" class="chart-readout" role="status">
              <span class="readout-skeleton" aria-hidden="true" />
              <span class="sr-only">正在读取{{ pendingTrendLabel ?? '' }}趋势</span>
            </div>
            <div v-else-if="trend" class="chart-readout" :class="{ 'sr-only': showTrendDates }">
              <span>{{ selectedPoint ? formatBusinessDate(selectedPoint.date) : '按日重算' }}</span>
              <b :class="{ faint: !selectedPoint || selectedPoint.value === null }">
                {{ selectedPoint?.value != null && selectedPoint.source.totalAssets === null ? '已记录资产 ' : '' }}{{ trendAmountLabel(selectedPoint, amountsMasked) }}
              </b>
            </div>
            <div v-if="trend && showTrendDates && !trendLoading" class="trend-dates" aria-hidden="true">
              <span>{{ trend.from }}</span><span>{{ trend.to }}</span>
            </div>
            <p v-if="trendError" class="hero-hint" role="status">{{ trendError }}</p>
          </template>

          <div v-else class="trend-wait">
            <p>记录满 7 天后显示趋势</p>
            <div class="progress" role="progressbar" :aria-valuenow="daysRecorded" aria-valuemin="0" aria-valuemax="7">
              <span :style="{ transform: `scaleX(${trendProgress / 100})` }" />
            </div>
            <small>已记录 {{ Math.min(daysRecorded, 7) }}/7 天</small>
          </div>

          <div v-if="trendReady" ref="rangeTrack" class="hero-range" :class="{ 'has-pill': rangePillReady }" role="group" aria-label="趋势范围">
            <span
              v-if="rangePillReady"
              class="range-pill"
              :class="{ 'is-animated': rangePillAnimated }"
              :style="rangePillStyle"
              aria-hidden="true"
            />
            <button
              v-for="option in rangeOptions"
              :key="option.value"
              type="button"
              class="range-button"
              :class="{ active: trendRange === option.value }"
              :aria-pressed="trendRange === option.value"
              @click="loadTrend(option.value)"
            >
              {{ option.label }}
            </button>
          </div>
        </section>
      </template>
    </section>

    <p v-if="!showSkeleton && overview && !overviewStale && activeChangeError" class="home-error">{{ activeChangeError }}</p>

    <HomeSkeleton v-if="showSkeleton" section="cards" :paused="skeletonPaused" />
    <template v-else-if="overview">
      <section class="month-flow" aria-label="本月收支">
        <RouterLink to="/ledger" class="month-flow-values" aria-label="查看账单">
          <div>
            <span class="metric-label"><i class="metric-dot income" />本月收入</span>
            <b class="metric-value"><MoneyAmount :value="overview.month.income" :masked="amountsMasked" /></b>
          </div>
          <div>
            <span class="metric-label"><i class="metric-dot expense" />本月支出</span>
            <b class="metric-value"><MoneyAmount :value="overview.month.expense" :masked="amountsMasked" /></b>
          </div>
        </RouterLink>
        <div class="month-flow-track" :data-dominant="amountsMasked ? undefined : monthFlow.dominant" aria-hidden="true">
          <template v-if="!amountsMasked">
            <span class="month-flow-segment income" :style="{ width: monthFlow.incomeWidth }" />
            <span class="month-flow-segment expense" :style="{ width: monthFlow.expenseWidth }" />
          </template>
        </div>
        <p class="month-surplus">
          <span>本月结余</span>
          <b><MoneyAmount :value="overview.month.surplus" :masked="amountsMasked" signed /></b>
        </p>
        <p v-if="!overview.month.hasRecords" class="month-empty">
          本月还没有收支记录。<RouterLink class="text-btn" :to="{ name: 'entry' }">去记一笔 ›</RouterLink>
        </p>
        <MonthlyReviewSheet v-if="!overviewStale" :ledger="overview" :business-day="today" home />
      </section>

      <AssetDistribution
        :overview="overview"
        :changes="activeChangeCompatible ? displayedAssetChanges : undefined"
        :comparable="activeChangeCompatible && (activeChange?.hasComparableData ?? false)"
        :change-scope="changeScope"
        cards
        :amounts-masked="amountsMasked"
      />
    </template>

    <AppNav />

    <BottomSheet :open="changeSheetOpen" :title="changeSheetTitle" @close="changeSheetOpen = false">
      <p v-if="overviewStale && !activeChangeCompatible" class="hint">总览未更新，请重试后查看变化。</p>
      <div v-else-if="activeChange && activeChangeCompatible" class="breakdown">
        <p v-if="overviewStale" class="sheet-note">截至 {{ formatBusinessDate(updateDate) }}</p>
        <template v-if="activeChange.hasComparableData">
          <template v-if="dayDetailGroups.length">
            <section v-for="group in dayDetailGroups" :key="group.label" class="breakdown-group">
              <h3 v-if="group.label">{{ group.label }}</h3>
              <component
                :is="row.calculation && !amountsMasked ? 'details' : 'div'"
                v-for="row in group.rows"
                :key="row.label"
                class="breakdown-item"
              >
                <component :is="row.calculation && !amountsMasked ? 'summary' : 'div'" class="breakdown-row">
                  <span>{{ row.label }}</span>
                  <b :class="amountsMasked ? '' : amountTone(row.amount)">{{ amountsMasked ? '••••' : formatSignedMoney(row.amount) }}</b>
                </component>
                <dl v-if="row.calculation && !amountsMasked" class="calculation-details">
                  <div><dt>今日估值</dt><dd>{{ formatMoney(row.calculation.currentValue) }}</dd></div>
                  <div><dt>扣除昨日估值</dt><dd>{{ formatSignedMoney(-row.calculation.previousValue) }}</dd></div>
                  <div><dt>对应现金变动</dt><dd>{{ formatSignedMoney(row.calculation.cashTransfer) }}</dd></div>
                  <div v-if="row.calculation.openingValue">
                    <dt>扣除新增录入</dt><dd>{{ formatSignedMoney(-row.calculation.openingValue) }}</dd>
                  </div>
                  <div v-if="row.calculation.adjustment">
                    <dt>扣除持仓核对</dt><dd>{{ formatSignedMoney(-row.calculation.adjustment) }}</dd>
                  </div>
                </dl>
              </component>
            </section>
          </template>
          <template v-else>
            <div class="breakdown-row">
              <span>市值变动</span>
              <b :class="amountsMasked ? '' : amountTone(activeChange.marketValueChange)">{{ amountsMasked ? '••••' : formatSignedMoney(activeChange.marketValueChange) }}</b>
            </div>
            <div class="breakdown-row">
              <span>净存入·转账</span>
              <b :class="amountsMasked ? '' : amountTone(activeChange.netDeposit)">{{ amountsMasked ? '••••' : formatSignedMoney(activeChange.netDeposit) }}</b>
            </div>
          </template>
        </template>
        <p v-else class="hint">
          {{ changeScope === 'day'
            ? (overview?.startDate === today
              ? '账本从今天开始，明天起就能看到和昨天相比的变化。'
              : '缺少昨天或今天的余额、行情报价，暂时算不出当日变化。')
            : (overview?.startDate && overview.startDate > `${today.slice(0, 7)}-01`
              ? '账本是本月新建的，缺少上月底的记录，下个月起就能看到完整月度变化。'
              : '有持仓缺少上月底或最新报价，刷新行情后即可计算本月变化。') }}
        </p>
        <div v-if="addedRecords > 0" class="breakdown-row new-record">
          <span>新增记录（不计入变化）</span>
          <b>{{ amountsMasked ? '••••' : formatSignedMoney(addedRecords) }}</b>
        </div>
        <section v-if="priorFundDisclosure" class="fund-disclosure">
          <div class="breakdown-row">
            <span>最近已披露基金收益</span>
            <b :class="amountsMasked ? '' : amountTone(priorFundDisclosure.profit)">
              {{ amountsMasked ? '••••' : formatSignedMoney(priorFundDisclosure.profit) }}
            </b>
          </div>
          <p class="sheet-note">
            <time :datetime="priorFundDisclosure.date">{{ formatBusinessDate(priorFundDisclosure.date) }}</time>净值
            <template v-if="!priorFundDisclosure.complete"> · {{ priorFundDisclosure.covered }}/{{ priorFundDisclosure.total }} 只已披露</template>
            <template v-if="displayedChange !== null"> · 计入总览合计</template>
          </p>
        </section>
        <section v-if="priorStockProfit" class="stock-disclosure">
          <div class="breakdown-row">
            <span>最近交易日股票盈亏</span>
            <b :class="amountsMasked ? '' : amountTone(priorStockProfit.profit)">
              {{ amountsMasked ? '••••' : formatSignedMoney(priorStockProfit.profit) }}
            </b>
          </div>
          <p class="sheet-note">
            <time :datetime="priorStockProfit.date">{{ formatBusinessDate(priorStockProfit.date) }}</time>行情
            <template v-if="!priorStockProfit.complete"> · 部分持仓缺少行情，盈亏为估算</template>
            <template v-if="displayedChange !== null"> · 计入总览合计</template>
          </p>
        </section>
        <div v-if="displayedChange !== null" class="breakdown-total">
          <span>{{ changeScope === 'day' ? '当日变化合计' : '本月变化' }}</span>
          <b :class="amountsMasked ? '' : amountTone(displayedChange)">{{ amountsMasked ? '••••' : formatSignedMoney(displayedChange) }}</b>
        </div>
        <p v-if="hasChangeContext && changePercent !== null" class="sheet-note">变化比例以昨日可比资产为基数。</p>
        <p v-if="changeScope === 'month' && activeChange.hasComparableData && activeChange.marketValueChange === null" class="sheet-note">
          资产范围有变或核对依据不足，暂时无法拆分内部划转和投资收益。
        </p>
        <p v-else class="sheet-note">
          {{ changeScope === 'day'
            ? '对比今日与昨日估值。买卖和到账在现金与投资之间划转，公积金提取在公积金与现金之间划转。现金收支只统计实际影响余额的账单。'
            : '只比较上月末和今天都已记录的资产。新增记录单列，内部划转不计为投资收益。' }}
        </p>
      </div>
      <p v-else class="hint">{{ activeChangeError || '资产变化暂时无法读取。' }}</p>
    </BottomSheet>

    <HomeBadgeSheet
      :open="badgeSheetOpen"
      :overview="badgeOverview"
      :error="badgeError"
      :loading="badgeLoading"
      @close="badgeSheetOpen = false"
      @retry="loadBadges(true)"
    />
  </main>
</template>

<style scoped>
.home-hero {
  margin: calc(max(20px, var(--app-safe-top)) * -1) calc(var(--page-gutter) * -1) 14px;
  padding: var(--app-safe-top) var(--page-gutter) 10px;
  border-bottom: 1px solid var(--color-hero-border);
  background: var(--color-hero-bg);
  color: var(--color-hero-text);
}

.home-status-strip, .trend-dates {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.home-status-strip {
  margin-top: var(--space-2);
  padding-inline: var(--space-3) var(--space-1);
  border-radius: var(--radius-control);
  line-height: 1.5;
}

.home-status-strip.is-stale {
  background: var(--color-hero-note-bg);
  color: var(--color-hero-note-text);
}

.home-status-strip.is-error {
  background: var(--color-hero-note-error-bg);
  color: var(--color-hero-note-error-text);
}

.status-retry {
  flex-shrink: 0;
  min-width: var(--touch-target);
  min-height: var(--touch-target);
  padding-inline: var(--space-2);
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: inherit;
  font-weight: 700;
  white-space: nowrap;
}

.trend-dates { min-height: 22px; margin-bottom: 6px; }

.hero-top {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: var(--space-3);
}

.hero-brand {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.hero-brand h1 {
  margin: 0;
  color: var(--color-hero-text);
  font-size: 1.5rem;
  font-weight: 700;
  letter-spacing: -0.5px;
  line-height: 1.15;
}

.home-badge-pill {
  position: relative;
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 3px 9px 3px 3px;
  border-radius: var(--radius-pill);
  border: 1px solid var(--pill-border, var(--color-hero-border));
  background: var(--pill-bg, var(--color-hero-chip));
  color: var(--pill-fg, var(--color-hero-text-secondary));
  font: inherit;
  font-size: var(--text-caption);
  font-weight: 700;
  line-height: 1;
  white-space: nowrap;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.home-badge-pill::after {
  content: '';
  position: absolute;
  inset: -6px -4px;
}

.home-badge-pill:active {
  transform: scale(0.95);
  transition-duration: var(--motion-press-in);
}

.home-badge-pill.tier-A5 {
  --pill-fg: var(--color-tint-emerald-fg);
  --pill-bg: var(--color-tint-emerald-bg);
  --pill-border: color-mix(in srgb, var(--color-tint-emerald-fg) 24%, transparent);
}

.home-badge-pill.tier-A6 {
  --pill-fg: var(--color-tint-sky-fg);
  --pill-bg: var(--color-tint-sky-bg);
  --pill-border: color-mix(in srgb, var(--color-tint-sky-fg) 24%, transparent);
}

.home-badge-pill.tier-A7 {
  --pill-fg: var(--color-tint-violet-fg);
  --pill-bg: var(--color-tint-violet-bg);
  --pill-border: color-mix(in srgb, var(--color-tint-violet-fg) 24%, transparent);
}

.home-badge-pill.tier-A8 {
  --pill-fg: var(--color-tint-amber-fg);
  --pill-bg: var(--color-tint-amber-bg);
  --pill-border: color-mix(in srgb, var(--color-tint-amber-fg) 26%, transparent);
}

.home-badge-pill.tier-A9 {
  --pill-fg: var(--color-tint-rose-fg);
  --pill-bg: var(--color-tint-rose-bg);
  --pill-border: color-mix(in srgb, var(--color-tint-rose-fg) 26%, transparent);
}

.home-badge-pill.is-masked,
.home-badge-pill.is-unreached,
.home-badge-pill.is-unavailable {
  --pill-fg: var(--color-hero-text-secondary);
  --pill-bg: var(--color-hero-chip);
  --pill-border: var(--color-hero-border);
}

.home-badge-pill.is-masked :deep(.badge-seal.is-masked),
.home-badge-pill.is-unreached :deep(.badge-seal.is-masked),
.home-badge-pill.is-unavailable :deep(.badge-seal.is-masked) {
  --seal-fg: var(--color-hero-text-secondary);
  --seal-bg: transparent;
  --seal-border: transparent;
}

.home-badge-status-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--color-tint-amber-fg);
  flex-shrink: 0;
}

.hero-actions {
  display: flex;
  align-items: center;
  gap: 10px;
}

.hero-date {
  padding-top: 4px;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.change-skeleton,
.readout-skeleton {
  position: relative;
  display: block;
  overflow: hidden;
  border-radius: var(--radius-tag);
  background: color-mix(in srgb, var(--color-hero-text) 10%, var(--color-hero-surface));
}

.change-skeleton {
  width: 124px;
  height: 20px;
  border-radius: var(--radius-pill);
}

.readout-skeleton {
  width: 112px;
  height: 10px;
}

.change-skeleton::after,
.readout-skeleton::after {
  position: absolute;
  inset: 0;
  background: linear-gradient(95deg, transparent, color-mix(in srgb, var(--color-hero-bg) 46%, transparent), transparent);
  content: '';
  animation: inline-skeleton-sweep 1.8s ease-in-out infinite;
}

@keyframes inline-skeleton-sweep {
  0% { transform: translateX(-110%); }
  80%, 100% { transform: translateX(110%); }
}

@media (prefers-reduced-motion: reduce), (forced-colors: active) {
  .change-skeleton::after,
  .readout-skeleton::after {
    display: none;
  }
}

.sync-note {
  margin: 14px 0 0;
  padding: 9px 12px;
  border-radius: var(--radius-tag);
  background: var(--color-hero-note-bg);
  color: var(--color-hero-note-text);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.sync-note.error {
  background: var(--color-hero-note-error-bg);
  color: var(--color-hero-note-error-text);
}

.hero-amount {
  container-type: inline-size;
  margin-top: 8px;
}

.hero-label {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.tag {
  padding: 2px 7px;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.hero-value {
  display: flex;
  align-items: baseline;
  gap: 2px;
  margin: 10px 0 12px;
  color: var(--color-hero-text);
  font-size: clamp(2.75rem, 13.5vw, 3.5rem);
  font-size: min(clamp(2.75rem, 13.5vw, 3.5rem), calc(100cqi / (var(--digits, 4) * .56 + 1.55)));
  font-weight: 700;
  font-family: var(--font-numeric);
  letter-spacing: -0.05em;
  line-height: 1;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.hero-value .currency {
  margin-right: 5px;
  color: var(--color-hero-text-secondary);
  font-size: min(1.5rem, .5em);
  font-weight: 500;
  letter-spacing: 0;
}

.hero-value .fraction {
  color: var(--color-hero-text-secondary);
  font-size: min(1.625rem, .55em);
  font-weight: 500;
  letter-spacing: -0.02em;
}

.hero-change-row {
  display: flex;
  justify-content: space-between;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
}

.hero-change {
  display: inline-flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  min-height: var(--touch-target);
  padding: 0;
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-footnote);
  line-height: 1.4;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

@media (hover: hover) and (pointer: fine) {
  .hero-change:hover {
    background: var(--color-hero-surface-strong);
  }
}

.hero-change:active {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.hero-change b {
  color: var(--color-hero-text);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
}

.hero-change.muted b {
  color: var(--color-hero-text-secondary);
  font-weight: 500;
}

.change-arrow {
  font-size: 0.625rem;
}

.change-percent {
  font-variant-numeric: tabular-nums;
}

.change-scope {
  position: relative;
  display: inline-grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 2px;
  padding: 3px;
  border-radius: var(--radius-control);
  background: transparent;
}

.scope-pill {
  position: absolute;
  bottom: 3px;
  height: 2px;
  left: 0;
  background: linear-gradient(var(--color-brand), var(--color-brand)) center / 24px 2px no-repeat;
  transform-origin: left center;
  pointer-events: none;
}

.scope-pill.is-animated {
  transition: transform var(--motion-segment) var(--ease-move);
}

.change-scope button {
  position: relative;
  z-index: 1;
  min-width: var(--touch-target);
  min-height: var(--touch-target);
  padding: 0 8px;
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  font-variant-numeric: tabular-nums;
  transition: color var(--motion-feedback) var(--ease-move);
}

.change-scope button.active {
  background: var(--color-hero-active);
  color: var(--color-hero-active-text);
  font-weight: 600;
}

.change-scope.has-pill button.active {
  background: transparent;
}

.info-mark {
  color: var(--color-hero-text-muted);
  font-size: var(--text-footnote);
}

.home-error {
  margin: 0 4px 14px;
  color: var(--color-error);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.trend-panel {
  position: relative;
  margin-top: 10px;
}

.sr-only {
  position: absolute;
  overflow: hidden;
  width: 1px;
  height: 1px;
  margin: -1px;
  padding: 0;
  border: 0;
  clip: rect(0 0 0 0);
  white-space: nowrap;
}

.chart-readout {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 10px;
  min-height: 22px;
  margin: 0 1px 6px;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.chart-readout b {
  color: var(--color-hero-text);
  font-size: 0.8125rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.chart-readout b.faint {
  color: var(--color-hero-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.hero-hint {
  margin: 10px 0 0;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.trend-wait {
  padding: 14px 2px 6px;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-footnote);
}

.trend-wait p {
  margin: 0 0 10px;
  color: var(--color-hero-text);
  font-size: 0.75rem;
  font-weight: 500;
}

.trend-wait small {
  display: block;
  margin-top: 7px;
  font-size: var(--text-caption);
}

.progress {
  overflow: hidden;
  height: 5px;
  border-radius: var(--radius-control);
  background: var(--color-hero-track);
}

.progress span {
  display: block;
  width: 100%;
  height: 100%;
  border-radius: var(--radius-control);
  background: var(--color-hero-line);
  transform-origin: left center;
  transition: transform var(--motion-data) var(--ease-move);
}

.hero-range {
  position: relative;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 2px;
  margin-top: 0;
  padding: 0;
  border-radius: var(--radius-control);
  background: transparent;
}

.range-pill {
  position: absolute;
  bottom: 3px;
  height: 2px;
  left: 0;
  background: linear-gradient(var(--color-brand), var(--color-brand)) center / 24px 2px no-repeat;
  transform-origin: left center;
  pointer-events: none;
}

.range-pill.is-animated {
  transition: transform var(--motion-segment) var(--ease-move);
}

.range-button {
  position: relative;
  z-index: 1;
  min-height: var(--touch-target);
  padding: 0 6px;
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  font-weight: 600;
  transition: color var(--motion-feedback) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .range-button:hover:not(:disabled):not(.active) {
    color: var(--color-hero-text);
  }
}

.range-button.active {
  background: var(--color-hero-active);
  color: var(--color-hero-active-text);
  font-weight: 700;
}

.hero-range.has-pill .range-button.active {
  background: transparent;
}

.month-flow {
  margin-bottom: var(--space-3);
  padding: var(--space-4);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  border: 1px solid var(--color-border-subtle);
}

.month-flow-values {
  display: grid;
  text-decoration: none;
  color: inherit;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}

.month-flow-values > :last-child {
  text-align: right;
}

.month-flow-values > :last-child .metric-label {
  justify-content: flex-end;
}

.metric-label {
  display: flex;
  align-items: center;
  gap: 7px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-weight: 500;
}

.metric-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
}

.metric-dot.income {
  background: var(--color-month-flow-income);
}

.metric-dot.expense {
  background: var(--color-month-flow-expense);
}

.metric-value {
  display: block;
  margin-top: 10px;
  color: var(--color-text-primary);
  font-size: clamp(1rem, 5.4vw, 1.5rem);
  font-weight: 700;
  letter-spacing: -0.04em;
  line-height: 1.1;
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}

.month-flow-track {
  display: flex;
  align-items: center;
  justify-content: space-between;
  overflow: hidden;
  height: 6px;
  margin: 10px 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.month-flow-segment {
  flex: none;
  height: 100%;
}

.month-flow-segment.income {
  background: var(--color-month-flow-income);
}

.month-flow-segment.expense {
  background: var(--color-month-flow-expense);
}

.month-flow-track[data-dominant] .month-flow-segment {
  height: 3px;
  border-radius: var(--radius-control);
}

.month-flow-track[data-dominant='income'] .income,
.month-flow-track[data-dominant='expense'] .expense {
  height: 100%;
}

@media (prefers-reduced-motion: reduce) {
  .scope-pill.is-animated,
  .range-pill.is-animated,
  .progress span {
    transition: none;
  }

  .hero-change:active {
    transform: none;
  }
}

.month-surplus {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 8px;
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
}

.month-surplus b {
  color: var(--color-text-primary);
  font-size: 1rem;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
}

.month-empty {
  margin: 8px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.text-btn {
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 600;
  text-decoration: none;
}

.text-btn:hover {
  color: var(--color-brand-hover);
}

.hint {
  margin: 12px 0 0;
  padding-top: 11px;
  border-top: 1px solid var(--color-border-subtle);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.breakdown {
  display: grid;
  gap: 10px;
}

.breakdown-group {
  display: grid;
  gap: var(--space-1);
}

.breakdown-group h3 {
  margin: var(--space-2) 0 var(--space-1);
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
}

.breakdown-item summary {
  cursor: pointer;
}

.breakdown-item summary span::after {
  display: inline-block;
  margin-inline-start: var(--space-1);
  color: var(--color-text-secondary);
  content: '⌄';
  transition: transform var(--motion-feedback) var(--ease-move);
}

.breakdown-item[open] summary span::after {
  transform: rotate(180deg);
}

.breakdown-item[open] .calculation-details {
  animation: motion-collapse-in var(--motion-collapse-in) var(--ease-enter);
}

.calculation-details {
  margin: 0 var(--space-2) var(--space-2);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.calculation-details div {
  display: flex;
  justify-content: space-between;
  gap: var(--space-2);
  padding-block: var(--space-1);
}

.calculation-details dd {
  margin: 0;
  font-variant-numeric: tabular-nums;
}

.breakdown-row,
.breakdown-total {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 12px;
  color: var(--color-text-secondary);
  font-size: 0.8125rem;
}

.breakdown-row b,
.breakdown-total b {
  color: var(--color-text-primary);
  font-size: 0.875rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.breakdown-total {
  margin-top: 2px;
  padding-top: 12px;
  border-top: 1px solid var(--color-border-subtle);
  color: var(--color-text-primary);
}

.new-record {
  color: var(--color-text-secondary);
}

.new-record b {
  color: var(--color-text-secondary);
  font-weight: 500;
}

.sheet-note {
  margin: 6px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

@media (prefers-reduced-motion: reduce) {
  .breakdown-item summary span::after {
    transition: none;
  }

  .breakdown-item[open] .calculation-details {
    animation: none;
  }
}
</style>
