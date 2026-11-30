<script setup lang="ts">
import { navigateBack } from '../utils/navigation'
import Decimal from 'decimal.js'
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, useTemplateRef, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, getApiErrorMessage } from '../api/client'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { toast } from '../composables/useMessage'
import { buyStock, fetchStockOverview, fetchStockQuote, refreshStockQuote, refreshStockQuotes, saveStockHolding, searchStocks, sellStock } from '../api/stocks'
import { fetchLedger, updateAssetCoverage } from '../api/ledger'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import AppNav from '../components/AppNav.vue'
import MoneyAmount from '../components/MoneyAmount.vue'
import BackButton from '../components/BackButton.vue'
import QuoteRefreshButton from '../components/QuoteRefreshButton.vue'
import InvestmentHeroMetrics from '../components/InvestmentHeroMetrics.vue'
import LoadingButton from '../components/LoadingButton.vue'
import LoadingState from '../components/LoadingState.vue'
import InvestmentActivityList from '../components/InvestmentActivityList.vue'
import BottomSheet from '../components/BottomSheet.vue'
import { useUnsavedSheet } from '../composables/useUnsavedSheet'
import ConfirmSheet from '../components/ConfirmSheet.vue'
import {
  addAmounts,
  amountTone,
  calculatePercent,
  divideUnitPrice,
  formatBusinessDate,
  formatUnitPrice,
  parsePrice,
  parseUnitPrice,
  subtractAmounts,
  todayInBusinessTimeZone
} from '../utils/format'
import { createRequestId } from '../utils/request'
import { formatShares, toStockActivityRow } from '../utils/stockActivities'
import {
  StockLotSize,
  groupStockPositions,
  latestStockQuoteDate,
  parseStockShares,
  positionTotalProfit,
  positionTotalRate,
  sortStockPositions,
  stockMarketLabels as marketLabels,
  stockMarketShortLabels,
  stockSellQuantity,
  stockSharesError,
  stockTradeGross,
  summarizeStockQuotes,
  validStockQuoteDate,
  type StockGrouping,
  type StockSort
} from '../utils/stockPresentation'
import type {
  StockMarket,
  StockMutationResult,
  StockOverview,
  StockPosition,
  StockSearchResult
} from '../types/stock'

const maskedValue = '••••'

type SheetKind = 'buy' | 'sell' | 'holding' | 'detail'

const router = useRouter()
const today = todayInBusinessTimeZone()
const { amountsMasked, maskMoney, maskSignedMoney, maskPercent } = useAmountPrivacy()
const overview = ref<StockOverview | null>(null)
const referenceQuote = ref<{ price: number; date: string; publiclyQuoted: boolean } | null>(null)
let searchDebounceTimer: ReturnType<typeof setTimeout> | undefined
const isLoading = ref(false)
const isRefreshing = ref(false)
const errorMessage = ref('')
const sheet = ref<SheetKind | null>(null)
const selectedPosition = ref<StockPosition | null>(null)
const selectedStock = ref<StockSearchResult | null>(null)
const searchQuery = ref('')
const searchResults = ref<StockSearchResult[]>([])
const searching = ref(false)
const searched = ref(false)
const formError = ref('')
const backendSaveError = ref('')
const visibleFormError = computed(() => {
  if (formError.value) return formError.value
  if (!backendSaveError.value) return ''
  return amountsMasked.value ? '保存失败，请核对填写内容后重试。' : backendSaveError.value
})
const isSaving = ref(false)
const quoteLoading = ref(false)
const quoteError = ref('')
const ledgerStartDate = ref<string | null>(null)
const editSession = ref(0)
const tradeDirty = ref(false)
const tradePrivateFields = reactive({ shares: false, price: false })
const holdingSnapshot = ref<StockPosition | null>(null)
const holdingSources = reactive({ shares: 'autoPrefilled', cost: 'autoPrefilled' })
const saveGate = ref<'review' | 'reload' | 'request-conflict' | null>(null)
type SaveAttempt = { kind: 'buy' | 'sell' | 'holding'; execute: () => Promise<StockMutationResult> }
const pendingAttempt = ref<SaveAttempt | null>(null)
const fieldsLocked = computed(() => isSaving.value || pendingAttempt.value !== null || saveGate.value === 'request-conflict')
const heroBuyButton = useTemplateRef<HTMLButtonElement>('hero-buy')
const sellSelector = useTemplateRef<HTMLSelectElement>('sell-selector')
const chooseSellPosition = ref(false)
const pendingTargetId = ref<string | null>(null)
let heroSellSession = false
let overviewSequence = 0
const form = reactive({
  shares: '',
  price: '',
  cost: '',
  businessDate: today,
  priceDate: today,
  note: ''
})

const { discardOpen, requestClose, resolveDiscard, updateDefault } = useUnsavedSheet(
  () => String(editSession.value),
  () => sheet.value !== null && sheet.value !== 'detail',
  () => isSaving.value || pendingTargetId.value !== null,
  () => ({
    ...form,
    pendingTrade: pendingAttempt.value !== null,
    position: selectedPosition.value?.id,
    search: searchQuery.value,
    stock: selectedStock.value ? `${selectedStock.value.market}:${selectedStock.value.code}` : ''
  }),
  closeSheet
)

const sortOptions = [
  { value: 'value', label: '市值' },
  { value: 'today', label: '今日盈亏' },
  { value: 'profit', label: '总收益' },
  { value: 'rate', label: '总收益率' }
] as const
const groupingOptions = [
  { value: 'market', label: '按市场' },
  { value: 'type', label: '按类型' },
  { value: 'all', label: '全部' }
] as const
const viewOptions = [
  { value: 'today', label: '今日盈亏' },
  { value: 'total', label: '总收益' }
] as const
const activityOptions = [
  { value: 'all', label: '全部' },
  { value: 'buy', label: '买入' },
  { value: 'sell', label: '卖出' },
  { value: 'holding', label: '建仓与核对' }
] as const
const sortKey = ref<Exclude<StockSort, 'code'>>('value')
const grouping = ref<StockGrouping>('market')
const positionView = ref<'today' | 'total'>('today')
const activityFilter = ref<(typeof activityOptions)[number]['value']>('all')

const activePositions = computed(() => (overview.value?.positions ?? [])
  .filter((position) => position.shares > 0))
const closedPositions = computed(() => (overview.value?.positions ?? [])
  .filter((position) => position.shares <= 0))
const latestQuoteDate = computed(() => latestStockQuoteDate(activePositions.value))
const quoteSummary = computed(() => summarizeStockQuotes(activePositions.value, latestQuoteDate.value))
const heroDailyProfit = computed(() => activePositions.value.length
  ? quoteSummary.value.todayProfit
  : overview.value?.todayProfit ?? null)
const currentGrouping = computed(() => activePositions.value.length > 1 ? grouping.value : 'market')
const sortedPositions = computed(() => sortStockPositions(
  activePositions.value,
  amountsMasked.value ? 'code' : sortKey.value,
  latestQuoteDate.value
))
const groupedPositions = computed(() => groupStockPositions(
  sortedPositions.value,
  currentGrouping.value,
  latestQuoteDate.value
))
const visibleClosedPositions = computed(() => amountsMasked.value
  ? sortStockPositions(closedPositions.value, 'code', null)
  : closedPositions.value)

const detailActivities = computed(() => selectedPosition.value
  ? (overview.value?.activities ?? []).filter((activity) => activity.positionId === selectedPosition.value?.id)
  : [])

const totalTodayPercent = computed(() => {
  const data = overview.value
  const dailyProfit = heroDailyProfit.value
  if (!data || dailyProfit === null) return null
  return calculatePercent(dailyProfit, subtractAmounts(data.totalValue, dailyProfit))
})

// 总收益按持有收益加已实现收益展示，总收益率用剩余持仓成本作分母。
const totalProfit = computed<number | null>(() => {
  const data = overview.value

  return data ? addAmounts(data.holdingProfit, data.realizedProfit) : null
})

const totalRate = computed<number | null>(() => {
  const data = overview.value

  if (!data) {
    return null
  }

  return calculatePercent(addAmounts(data.holdingProfit, data.realizedProfit), data.totalCost)
})

const sellPosition = computed(() => activePositions.value.find((position) => position.id === selectedPosition.value?.id))
const sellTargetUnavailable = computed(() => sheet.value === 'sell' && selectedPosition.value !== null && !sellPosition.value)
const shareMax = computed(() => sellPosition.value?.shares ?? 0)
const sellQuantities = computed(() => [
  { label: '1/4', value: stockSellQuantity(shareMax.value, 0.25) },
  { label: '1/2', value: stockSellQuantity(shareMax.value, 0.5) },
  { label: '全部', value: stockSellQuantity(shareMax.value, 1) }
])
function tradeField(field: 'shares' | 'price') {
  return computed({
    get: () => amountsMasked.value && tradePrivateFields[field] ? '' : form[field],
    set: (value: string) => {
      tradePrivateFields[field] = false
      form[field] = value
      editTrade()
    }
  })
}

const tradeSharesInput = tradeField('shares')
const tradePriceInput = tradeField('price')
const tradeShares = computed(() => parseStockShares(tradeSharesInput.value))
const tradeSharesError = computed(() => stockSharesError(tradeSharesInput.value))
const tradePrice = computed(() => parsePrice(tradePriceInput.value))
const tradeGross = computed(() => tradeShares.value === null || tradePrice.value === null
  ? null
  : stockTradeGross(tradeShares.value, tradePrice.value))
const tradeValidation = computed(() => {
  if (sellTargetUnavailable.value) return '该持仓已清仓或不存在，请重新选择卖出标的。'
  if (sheet.value === 'sell' && tradeShares.value !== null && tradeShares.value > shareMax.value) {
    return amountsMasked.value ? '卖出数量超过当前可卖持仓' : '卖出数量不能超过当前持有数量。'
  }
  if (tradeGross.value?.isZero()) return '成交金额四舍五入后为 0，请调整数量或成交价。'
  return ''
})

// 可买数量按成交价估算，只计整手。
const buyMaxLots = computed(() => {
  const data = overview.value
  const price = tradePrice.value

  if (!data || price === null || price <= 0) {
    return null
  }

  const lotCost = new Decimal(price).times(StockLotSize)
  return Math.max(0, new Decimal(data.cashBalance).div(lotCost).floor().toNumber())
})

const buyMaxShares = computed(() => buyMaxLots.value === null ? null : buyMaxLots.value * StockLotSize)

const sellEstimatedProfit = computed(() => {
  const position = sellPosition.value
  const gross = tradeGross.value
  const shares = tradeShares.value

  if (!position || !gross || shares === null || position.shares <= 0 || shares > position.shares) {
    return null
  }

  const reducedCost = new Decimal(position.cost)
    .times(shares)
    .div(position.shares)
    .toDecimalPlaces(2, Decimal.ROUND_HALF_EVEN)

  return gross.minus(reducedCost).toNumber()
})

const sheetTitle = computed(() => {
  switch (sheet.value) {
    case 'buy':
      return selectedPosition.value ? `买入 ${selectedPosition.value.name}` : '买入股票'
    case 'sell':
      return selectedPosition.value ? `卖出 ${selectedPosition.value.name}` : '卖出股票'
    case 'holding':
      return selectedPosition.value ? '核对持仓' : '录入股票持仓'
    case 'detail':
      return selectedPosition.value?.name ?? '股票详情'
    default:
      return ''
  }
})

const sheetSubtitle = computed(() => {
  switch (sheet.value) {
    case 'buy':
      return '从统一现金扣款，成交后增加持股与成本'
    case 'sell':
      return '减少持股，成交金额转入统一现金'
    case 'holding':
      return '用于录入已有持仓或修正数量与成本，不改变现金'
    case 'detail':
      return selectedPosition.value ? `${marketLabels[selectedPosition.value.market]} · ${selectedPosition.value.code}` : ''
    default:
      return ''
  }
})

function holdingField(field: 'shares' | 'cost') {
  return computed({
    get: () => amountsMasked.value && holdingSources[field] === 'autoPrefilled' ? '' : form[field],
    set: (value: string) => {
      holdingSources[field] = 'userEdited'
      form[field] = value
      clearFormError()
    }
  })
}

const holdingSharesInput = holdingField('shares')
const holdingCostInput = holdingField('cost')
const holdingShares = computed(() => parseStockShares(holdingSharesInput.value, true))
const holdingSharesError = computed(() => stockSharesError(holdingSharesInput.value, true))
const holdingCostTotal = computed(() => {
  const shares = holdingShares.value
  const costPrice = parseUnitPrice(holdingCostInput.value)
  if (shares === null || costPrice === null) return null
  if (shares === 0) return 0

  const original = holdingSnapshot.value
  if (original && shares === original.shares && costPrice === Number(divideUnitPrice(original.cost, original.shares))) {
    return original.cost
  }
  return stockTradeGross(shares, costPrice).toNumber()
})
const canSubmit = computed(() => {
  if (isSaving.value || saveGate.value || pendingTargetId.value || sellTargetUnavailable.value) return false
  if (pendingAttempt.value) return true

  switch (sheet.value) {
    case 'buy':
    case 'sell':
      return selectedStock.value !== null && form.businessDate !== '' && tradeGross.value !== null && !tradeValidation.value
    case 'holding':
      return selectedStock.value !== null && holdingCostTotal.value !== null
        && parsePrice(form.price) !== null && !!form.businessDate && !!form.priceDate && !quoteLoading.value
    default:
      return false
  }
})

const visibleReferenceQuote = computed(() => {
  const quote = referenceQuote.value
  return quote && (!amountsMasked.value || quote.publiclyQuoted) ? quote : null
})

let unmounted = false
let searchSequence = 0

onMounted(async () => {
  await loadOverview()
  if (unmounted) return
  await loadLedgerStartDate()
  if (unmounted) return
  await refreshOnEnter()
})

onBeforeUnmount(() => {
  unmounted = true
  searchSequence++
  if (searchDebounceTimer !== undefined) clearTimeout(searchDebounceTimer)
})

watch(searchQuery, (value) => {
  if (searchDebounceTimer !== undefined) {
    clearTimeout(searchDebounceTimer)
    searchDebounceTimer = undefined
  }
  searchSequence++
  searching.value = false
  if (!sheet.value || selectedStock.value) return
  const query = value.trim()
  if (!query) {
    searchResults.value = []
    searched.value = false
    return
  }
  searchDebounceTimer = setTimeout(() => {
    searchDebounceTimer = undefined
    void runSearch()
  }, 260)
})

async function loadLedgerStartDate(): Promise<void> {
  try {
    ledgerStartDate.value = (await fetchLedger()).startDate
  } catch {
    ledgerStartDate.value = null
  }
}

async function loadOverview(): Promise<StockOverview | null> {
  const sequence = ++overviewSequence
  isLoading.value = true
  errorMessage.value = ''

  try {
    const data = await fetchStockOverview()
    if (unmounted || sequence !== overviewSequence) return null
    overview.value = data
    const updated = data.positions.find((position) => position.id === selectedPosition.value?.id)
    if (updated) selectedPosition.value = updated
    return data
  } catch (error) {
    if (unmounted || sequence !== overviewSequence) return null
    if (error instanceof ApiError && error.status === 404) {
      await router.replace({ name: 'setup' })
      return null
    }

    errorMessage.value = getApiErrorMessage(error, '股票数据加载失败，请重试。')
    return null
  } finally {
    if (sequence === overviewSequence) isLoading.value = false
  }
}

async function refreshOnEnter(): Promise<void> {
  if (!overview.value || activePositions.value.length === 0 || isRefreshing.value) {
    return
  }

  isRefreshing.value = true

  try {
    try {
      await refreshStockQuotes()
    } catch {
      // 失败原因由持仓的行情状态记录，下面重新读取以展示缓存值。
    }
    await loadOverview()
  } finally {
    isRefreshing.value = false
  }
}

async function refreshQuotes(): Promise<void> {
  if (isRefreshing.value) {
    return
  }

  isRefreshing.value = true
  errorMessage.value = ''

  try {
    const result = await refreshStockQuotes()
    if (!await loadOverview()) return

    if (result.failed > 0) {
      toast.info(`刷新完成：成功 ${result.succeeded}，失败 ${result.failed}`)
    } else if (result.succeeded === 0) {
      toast.info('暂无可刷新行情')
    } else if (result.updated === 0) {
      toast.info('行情已是最新')
    } else {
      toast.success(`已更新 ${result.updated} 只股票行情`)
    }
  } catch (error) {
    toast.error(getApiErrorMessage(error, '行情刷新失败，请稍后重试。'))
  } finally {
    isRefreshing.value = false
  }
}

function openSheet(kind: SheetKind, position: StockPosition | null = null): void {
  heroSellSession = false
  chooseSellPosition.value = false
  resetEditor(kind, position)
}

function openHeroSell(): void {
  const positions = activePositions.value
  if (!positions.length) return

  heroSellSession = true
  chooseSellPosition.value = positions.length > 1
  resetEditor('sell', positions.length === 1 ? positions[0]! : null)
}

function applyHoldingSnapshot(position: StockPosition): void {
  holdingSnapshot.value = position
  if (holdingSources.shares === 'autoPrefilled') form.shares = String(position.shares)
  if (holdingSources.cost === 'autoPrefilled') form.cost = position.shares > 0
    ? divideUnitPrice(position.cost, position.shares)
    : '0'
}

function resetEditor(kind: SheetKind, position: StockPosition | null): void {
  editSession.value++
  searchSequence++
  searching.value = false
  selectedPosition.value = position
  selectedStock.value = position
    ? { market: position.market, code: position.code, name: position.name, currency: position.currency,
        price: position.price, priceDate: position.priceDate }
    : null
  sheet.value = kind
  clearFormError()
  pendingAttempt.value = null
  pendingTargetId.value = null
  saveGate.value = null
  tradeDirty.value = false
  tradePrivateFields.shares = false
  tradePrivateFields.price = false
  holdingSnapshot.value = null
  holdingSources.shares = 'autoPrefilled'
  holdingSources.cost = 'autoPrefilled'
  searchQuery.value = ''
  searchResults.value = []
  searched.value = false
  Object.assign(form, {
    shares: '',
    price: kind === 'holding' && position ? String(position.price) : '',
    cost: '',
    businessDate: today,
    priceDate: position?.priceDate ?? today,
    note: ''
  })
  referenceQuote.value = position
    ? { price: position.price, date: position.priceDate, publiclyQuoted: position.hasEffectiveQuote }
    : null
  quoteError.value = ''
  quoteLoading.value = false

  if (kind === 'holding' && position) applyHoldingSnapshot(position)
  if ((kind === 'sell' || kind === 'holding') && position) void loadQuote(position.market, position.code)
}

function clearFormError(): void {
  formError.value = ''
  backendSaveError.value = ''
}

function editTrade(): void {
  clearFormError()
  tradeDirty.value = true
}

function selectSellTarget(event: Event): void {
  const field = event.target as HTMLSelectElement
  const id = field.value
  field.value = selectedPosition.value?.id ?? ''
  if (fieldsLocked.value || id === selectedPosition.value?.id) return

  const target = activePositions.value.find((position) => position.id === id)
  if (!target) return
  if (tradeDirty.value) {
    pendingTargetId.value = id
    return
  }
  resetEditor('sell', target)
}

async function resolveSellTarget(discard: boolean): Promise<void> {
  const target = activePositions.value.find((position) => position.id === pendingTargetId.value)
  pendingTargetId.value = null
  if (discard && target && !fieldsLocked.value) resetEditor('sell', target)
  await nextTick()
  sellSelector.value?.focus()
}

let latestQuoteRequest: symbol | undefined

async function loadQuote(market: StockMarket, code: string): Promise<void> {
  const quoteRequest = Symbol()
  latestQuoteRequest = quoteRequest
  const formSession = editSession.value
  const stock = selectedStock.value
  const previousPrice = form.price
  quoteLoading.value = true
  quoteError.value = ''

  const isCurrent = () => latestQuoteRequest === quoteRequest
    && editSession.value === formSession && selectedStock.value === stock && sheet.value !== null && !unmounted

  try {
    const quote = await fetchStockQuote(market, code)
    if (!isCurrent() || sellTargetUnavailable.value) return

    referenceQuote.value = { price: quote.price, date: quote.priceDate, publiclyQuoted: true }
    if (sheet.value === 'holding' && form.price === previousPrice && !fieldsLocked.value) {
      form.price = String(quote.price)
      form.priceDate = quote.priceDate
      updateDefault('price', form.price)
      updateDefault('priceDate', form.priceDate)
    }
  } catch (error) {
    if (isCurrent()) quoteError.value = getApiErrorMessage(error, '行情获取失败，请稍后重试。')
  } finally {
    if (isCurrent()) quoteLoading.value = false
  }
}

function retryQuote(): void {
  const market = selectedStock.value?.market
  const code = selectedStock.value?.code

  if (market && code) {
    void loadQuote(market, code)
  }
}

function openDetail(position: StockPosition): void {
  openSheet('detail', position)
}

async function focusAfterSell(): Promise<void> {
  await nextTick()
  if (!sheet.value && activePositions.value.length === 0) heroBuyButton.value?.focus({ preventScroll: true })
}

function closeSheet(): void {
  if (isSaving.value) return
  const restoreHeroFocus = heroSellSession
  hideSheet()
  if (restoreHeroFocus) void focusAfterSell()
}

function hideSheet(): void {
  searchSequence++
  searching.value = false
  sheet.value = null
  selectedPosition.value = null
  selectedStock.value = null
  searchResults.value = []
  pendingAttempt.value = null
}

async function runSearch(): Promise<void> {
  const query = searchQuery.value.trim()

  if (!query) {
    return
  }

  const sequence = ++searchSequence
  const activeSheet = sheet.value
  searching.value = true
  searched.value = true
  searchResults.value = []
  clearFormError()

  try {
    const results = await searchStocks(query)
    if (sequence === searchSequence && sheet.value === activeSheet && searchQuery.value.trim() === query) {
      searchResults.value = results
    }
  } catch (error) {
    if (sequence === searchSequence && sheet.value === activeSheet) {
      formError.value = getApiErrorMessage(error, '股票搜索失败，请稍后重试。')
    }
  } finally {
    if (sequence === searchSequence) {
      searching.value = false
    }
  }
}

function selectStock(result: StockSearchResult): void {
  selectedStock.value = result
  searchResults.value = []
  searchQuery.value = ''
  clearFormError()
  void loadQuote(result.market, result.code)
}

function clearSelectedStock(): void {
  if (selectedPosition.value) {
    return
  }

  selectedStock.value = null
  referenceQuote.value = null
  quoteLoading.value = false
  form.price = ''
  clearFormError()
}

function applyReferencePrice(): void {
  if (!visibleReferenceQuote.value || fieldsLocked.value) return
  form.price = String(visibleReferenceQuote.value.price)
  tradePrivateFields.price = !visibleReferenceQuote.value.publiclyQuoted
  editTrade()
}

function applySellQuantity(value: string | null): void {
  if (value === null || amountsMasked.value || fieldsLocked.value) return
  form.shares = value
  tradePrivateFields.shares = true
  editTrade()
}

function createSaveAttempt(): SaveAttempt | null {
  const stock = selectedStock.value
  const kind = sheet.value
  if (!stock) return null

  const base = { requestId: createRequestId(), note: form.note.trim() }
  const security = { market: stock.market, code: stock.code, name: stock.name }
  const price = kind === 'holding' ? parsePrice(form.price) : tradePrice.value
  if (price === null) return null

  if (kind === 'holding') {
    const shares = holdingShares.value
    const cost = holdingCostTotal.value
    if (shares === null || cost === null) return null
    const payload = {
      ...base, ...security, shares, cost, price,
      holdingDate: form.businessDate,
      priceDate: form.priceDate,
      expectedVersion: holdingSnapshot.value?.version ?? 0,
      positionId: holdingSnapshot.value?.id
    }
    return { kind, execute: () => saveStockHolding(payload) }
  }

  const shares = tradeShares.value
  if (shares === null) return null
  const trade = { ...base, shares, price, businessDate: form.businessDate }
  if (kind === 'buy') {
    const payload = { ...trade, ...security }
    return { kind, execute: () => buyStock(payload) }
  }
  if (kind === 'sell' && sellPosition.value) {
    const payload = { ...trade, positionId: sellPosition.value.id }
    return { kind, execute: () => sellStock(payload) }
  }
  return null
}

async function reloadHoldingSnapshot(): Promise<void> {
  const stock = selectedStock.value
  const data = await loadOverview()
  const id = holdingSnapshot.value?.id
  const position = id
    ? data?.positions.find((item) => item.id === id)
    : data?.positions.find((item) => item.market === stock?.market && item.code === stock.code)

  if (!data || (id && !position)) {
    saveGate.value = 'reload'
    formError.value = '无法读取最新持仓，请重新加载后再核对。'
    return
  }

  if (position) {
    selectedPosition.value = position
    applyHoldingSnapshot(position)
    for (const field of ['shares', 'cost'] as const) {
      if (holdingSources[field] === 'autoPrefilled') updateDefault(field, form[field])
    }
  }
  saveGate.value = 'review'
  formError.value = '持仓已变化，请检查已刷新的持仓与草稿后重新核对。'
}

async function retryHoldingReload(): Promise<void> {
  if (isSaving.value) return
  isSaving.value = true
  try {
    await reloadHoldingSnapshot()
  } finally {
    isSaving.value = false
  }
}

function confirmHoldingSnapshot(): void {
  saveGate.value = null
  clearFormError()
}

async function submit(): Promise<void> {
  if (!canSubmit.value) return

  const attempt = pendingAttempt.value ?? createSaveAttempt()
  if (!attempt) return

  clearFormError()
  isSaving.value = true

  try {
    const result = await attempt.execute()
    const masked = amountsMasked.value
    if (attempt.kind === 'buy') {
      toast.success(masked ? '已记录买入' : `已买入 ${formatShares(result.activity.shares)} 股`)
    } else if (attempt.kind === 'sell') {
      toast.success(masked ? '已记录卖出' : `已卖出 ${formatShares(result.activity.shares)} 股`)
    } else {
      toast.success(masked ? '已更新持仓' : '持仓已保存')
    }
    const restoreHeroFocus = heroSellSession
    hideSheet()

    if (attempt.kind === 'buy') {
      try {
        await refreshStockQuote(result.position.id)
      } catch {
        // 行情失败不影响已完成的成交。
      }
    }
    await loadOverview()
    if (restoreHeroFocus) await focusAfterSell()
  } catch (error) {
    const message = getApiErrorMessage(error, '保存失败，请重试。')
    if (error instanceof ApiError && error.status >= 400 && error.status < 500 && error.status !== 408) {
      pendingAttempt.value = null
      if (message.includes('该请求标识已用于其他内容')) {
        saveGate.value = 'request-conflict'
        formError.value = '该请求标识已用于其他内容，请核对原记录后重新操作。'
      } else if (error.status === 409 && attempt.kind === 'holding') {
        await reloadHoldingSnapshot()
      } else {
        backendSaveError.value = message
        if (attempt.kind === 'sell' && (error.status === 409 || error.status === 404)) await loadOverview()
      }
    } else {
      pendingAttempt.value = attempt
      formError.value = '保存结果尚未确认，请重试原提交内容。'
    }
  } finally {
    isSaving.value = false
  }
}

function positionTodayText(position: StockPosition): string {
  return amountsMasked.value ? maskedValue : maskSignedMoney(position.todayProfit)
}

// 券商习惯的当日涨跌幅，以昨收为基准；没有昨收就不造一个数字出来。
function positionChangePercent(position: StockPosition): number | null {
  const previousClose = position.previousClose

  if (!validStockQuoteDate(position.priceDate) || previousClose === null || previousClose <= 0) {
    return null
  }

  return calculatePercent(subtractAmounts(position.price, previousClose), previousClose)
}

function positionAverageCostText(position: StockPosition): string {
  if (amountsMasked.value) return maskedValue
  return position.averageCost === null ? '—' : `¥${formatUnitPrice(position.averageCost)}`
}

function positionPriceText(position: StockPosition): string {
  return amountsMasked.value && !position.hasEffectiveQuote ? maskedValue : formatUnitPrice(position.price)
}

function allocationText(position: StockPosition): string {
  if (amountsMasked.value) return maskedValue
  const allocation = calculatePercent(position.value, overview.value?.totalValue)
  return allocation === null ? '—' : `${allocation.toFixed(2)}%`
}

function privateShares(shares: number): string {
  return amountsMasked.value ? maskedValue : formatShares(shares)
}

function privateTone(value: number | null) {
  return amountsMasked.value ? '' : amountTone(value)
}

function privateRate(value: number | null): string {
  return amountsMasked.value ? maskedValue : maskPercent(value)
}

async function markNotHeld(): Promise<void> {
  try {
    isSaving.value = true
    const ledger = await fetchLedger()
    await updateAssetCoverage({
      fundNotHeld: ledger.fundNotHeld,
      providentFundNotHeld: ledger.providentFundNotHeld,
      goldNotHeld: ledger.goldNotHeld,
      stockNotHeld: true
    })
    await router.push({ name: 'assets' })
  } catch (error) {
    toast.error(getApiErrorMessage(error, '标记失败，请稍后重试。'))
  } finally {
    isSaving.value = false
  }
}

function positionTodayLabel(position: StockPosition): string {
  const date = position.priceDate
  if (!validStockQuoteDate(date)) return `今日 ${amountsMasked.value ? maskedValue : '—'}`
  const [, month, day] = date.split('-')
  const prefix = date === today ? '今日' : `最近 ${Number(month)}月${Number(day)}日`
  return `${prefix} ${positionTodayText(position)}`
}

const activityRows = computed(() => (overview.value?.activities ?? [])
  .filter((activity) => {
    if (activityFilter.value === 'all') return true
    if (activityFilter.value === 'holding') return activity.type === 'opening' || activity.type === 'correction'
    return activity.type === activityFilter.value
  })
  .map((activity) => toStockActivityRow(activity, { amountsMasked: amountsMasked.value })))
const detailActivityRows = computed(() => detailActivities.value
  .map((activity) => toStockActivityRow(activity, { amountsMasked: amountsMasked.value })))

function goBack(): void {
  navigateBack(router)
}
</script>

<template>
  <main class="page stock-page with-nav">
    <header class="stock-header asset-page-header">
      <BackButton @back="goBack" />
      <div class="stock-title">
        <h1>股票</h1>
      </div>
      <QuoteRefreshButton :refreshing="isRefreshing" :disabled="!activePositions.length" @refresh="refreshQuotes" />
    </header>

    <LoadingState v-if="isLoading && !overview" variant="hero" label="正在读取股票持仓" />
    <LoadingState v-if="isLoading && !overview" variant="list" :rows="3" label="正在读取股票列表" />

    <section v-else-if="errorMessage && !overview" class="state">
      <p>{{ errorMessage }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="loadOverview">重新加载</LoadingButton>
    </section>

    <template v-else-if="overview">
      <section class="stock-hero investment-hero">
        <p class="hero-label">
          股票资产
          <span class="hero-tag">沪深北 · 含场内基金</span>
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance"><span class="hero-currency">¥</span><MoneyAmount :value="overview.totalValue" prefix="" /></h2>
        <p class="hero-meta">
          持有 {{ activePositions.length }} 只
          <template v-if="latestQuoteDate"> · 行情 {{ formatBusinessDate(latestQuoteDate) }}</template>
          <template v-if="overview.todayProfit !== null && !overview.todayProfitComplete"> · 今日盈亏为估算</template>
          <template v-if="closedPositions.length"> · 已清仓 {{ closedPositions.length }} 只</template>
        </p>
        <InvestmentHeroMetrics
          :daily-profit="heroDailyProfit"
          :daily-rate="totalTodayPercent"
          :total-profit="totalProfit"
          :total-rate="totalRate"
        />
        <p v-if="quoteSummary.partialQuotes" class="hero-foot">
          {{ latestQuoteDate ? '今日盈亏仅统计最新行情日，含部分行情' : '暂缺可汇总的今日盈亏行情' }}
        </p>
        <p class="hero-foot">可用现金 {{ maskMoney(overview.cashBalance) }}</p>
      </section>

      <div class="stock-actions">
        <button ref="hero-buy" type="button" class="action-primary" @click="openSheet('buy')">买入</button>
        <button v-if="activePositions.length" type="button" class="action-secondary" @click="openHeroSell">卖出</button>
        <button type="button" class="action-secondary" @click="openSheet('holding')">录入持仓</button>
      </div>

      <p v-if="errorMessage" class="form-error" role="alert">{{ errorMessage }}</p>

      <section v-if="overview.positions.length === 0" class="empty-stock">
        <p>还没有股票持仓。可以录入已有持仓，也可以直接搜索买入（A 股、ETF、LOF）。</p>
        <div class="empty-actions">
          <button type="button" class="secondary-button" @click="openSheet('holding')">录入已有持仓</button>
        </div>
        <LoadingButton class="text-button empty-link" :loading="isSaving" loading-label="处理中…" @click="markNotHeld">
          没有股票，标记为不持有
        </LoadingButton>
      </section>
      <p v-if="!overview.historyConfirmed || !overview.hasEffectiveQuotes" class="hint">
        部分持仓的日期或行情依据不足，当前估值为缓存值。
      </p>

      <div v-if="activePositions.length" class="positions-toolbar">
        <div v-if="activePositions.length > 1" class="sort-row" role="group" aria-label="持仓分组">
          <button
            v-for="option in groupingOptions"
            :key="option.value"
            type="button"
            class="sort-chip"
            :class="{ active: grouping === option.value }"
            :aria-pressed="grouping === option.value"
            @click="grouping = option.value"
          >{{ option.label }}</button>
        </div>
        <div class="sort-row position-view" role="group" aria-label="持仓视角">
          <button
            v-for="option in viewOptions"
            :key="option.value"
            type="button"
            class="sort-chip"
            :class="{ active: positionView === option.value }"
            :aria-pressed="positionView === option.value"
            @click="positionView = option.value"
          >{{ option.label }}</button>
        </div>
        <div v-if="activePositions.length > 1" class="sort-row position-sort" role="group" aria-label="持仓排序">
          <span>排序</span>
          <button
            v-for="option in sortOptions"
            :key="option.value"
            type="button"
            class="sort-chip"
            :class="{ active: !amountsMasked && sortKey === option.value }"
            :aria-pressed="!amountsMasked && sortKey === option.value"
            :disabled="amountsMasked"
            @click="sortKey = option.value"
          >{{ option.label }}</button>
        </div>
        <p v-if="activePositions.length > 1 && amountsMasked" class="hint sort-hint">金额已隐藏，暂按代码排序</p>
      </div>

      <section v-for="group in groupedPositions" :key="group.label" :class="currentGrouping === 'all' ? 'flat-positions' : 'market-group'">
        <div v-if="currentGrouping !== 'all'" class="section-head">
          <h2>{{ group.label }}</h2>
          <span class="meta">
            {{ group.positions.length }} 只 · {{ maskMoney(group.value) }}
            <template v-if="positionView === 'today'">
              <em :class="privateTone(group.todayProfit)">{{ amountsMasked ? maskedValue : maskSignedMoney(group.todayProfit) }}</em>
              <span v-if="group.partialQuotes"> · 含部分行情</span>
            </template>
          </span>
        </div>
        <div class="position-list">
          <button
            v-for="position in group.positions"
            :key="position.id"
            type="button"
            class="position-row"
            @click="openDetail(position)"
          >
            <span class="position-main">
              <span class="position-name">
                <strong>{{ position.name }}</strong>
              </span>
              <small class="position-code-line">
                {{ position.code }}<template v-if="currentGrouping === 'all'"> · {{ stockMarketShortLabels[position.market] }}</template> · {{ privateShares(position.shares) }} 股
              </small>
              <small>现价 {{ positionPriceText(position) }} · 成本 {{ positionAverageCostText(position) }}</small>
            </span>
            <span class="position-side">
              <b>{{ maskMoney(position.value) }}</b>
              <small>仓位 {{ allocationText(position) }}</small>
              <small v-if="positionView === 'today'">
                <span :class="privateTone(position.todayProfit)">{{ positionTodayLabel(position) }}</span>
                <em v-if="amountsMasked || positionChangePercent(position) !== null" class="position-percent" :class="privateTone(positionChangePercent(position))">
                  {{ privateRate(positionChangePercent(position)) }}
                </em>
              </small>
              <template v-else>
                <small :class="privateTone(positionTotalProfit(position))">总收益 {{ maskSignedMoney(positionTotalProfit(position)) }}</small>
                <small :class="privateTone(positionTotalRate(position))">总收益率 {{ privateRate(positionTotalRate(position)) }}</small>
              </template>
            </span>
          </button>
        </div>
      </section>

      <details v-if="closedPositions.length" class="closed-block">
        <summary>已清仓 {{ closedPositions.length }} 只</summary>
        <div class="position-list closed-list">
          <button
            v-for="position in visibleClosedPositions"
            :key="position.id"
            type="button"
            class="position-row"
            @click="openDetail(position)"
          >
            <span class="position-main">
              <span class="position-name">
                <strong>{{ position.name }}</strong>
                <small>{{ position.code }}</small>
              </span>
              <small>已清仓 · 行情 {{ formatBusinessDate(position.priceDate) }}</small>
            </span>
            <span class="position-side">
              <b :class="privateTone(position.realizedProfit)">{{ maskSignedMoney(position.realizedProfit) }}</b>
              <small>已实现收益</small>
            </span>
          </button>
        </div>
      </details>

      <template v-if="overview.activities.length || activityFilter !== 'all'">
        <div class="section-head activities-head">
          <h2>最近股票记录</h2>
          <div class="sort-row" role="group" aria-label="交易记录筛选">
            <button
              v-for="option in activityOptions"
              :key="option.value"
              type="button"
              class="sort-chip"
              :class="{ active: activityFilter === option.value }"
              :aria-pressed="activityFilter === option.value"
              @click="activityFilter = option.value"
            >{{ option.label }}</button>
          </div>
        </div>

        <InvestmentActivityList v-if="activityRows.length" :rows="activityRows" :amounts-masked="amountsMasked" />
        <p v-else class="hint">近期记录中暂无此类交易</p>
      </template>

      <p v-else-if="overview.positions.length > 0" class="hint">还没有股票交易记录，买入或核对持仓后会出现在这里。</p>
    </template>

    <BottomSheet
      :open="sheet === 'detail'"
      :title="sheetTitle"
      :subtitle="sheetSubtitle"
      @close="requestClose"
    >
      <template v-if="selectedPosition">
        <div class="detail-metrics">
          <div>
            <span>市值</span>
            <b>{{ maskMoney(selectedPosition.value) }}</b>
          </div>
          <div>
            <span>总收益</span>
            <b :class="privateTone(positionTotalProfit(selectedPosition))">{{ maskSignedMoney(positionTotalProfit(selectedPosition)) }}</b>
          </div>
          <div>
            <span>{{ selectedPosition.priceDate === today ? '今日盈亏' : '最近交易日盈亏' }}</span>
            <b :class="privateTone(selectedPosition.todayProfit)">{{ positionTodayText(selectedPosition) }}</b>
          </div>
          <div>
            <span>总收益率</span>
            <b :class="privateTone(positionTotalRate(selectedPosition))">
              {{ privateRate(positionTotalRate(selectedPosition)) }}
            </b>
          </div>
        </div>
        <div class="detail-lines">
          <div><span>持有数量</span><b>{{ privateShares(selectedPosition.shares) }} 股</b></div>
          <div><span>持仓成本</span><b>{{ maskMoney(selectedPosition.cost) }}</b></div>
          <div><span>平均成本</span><b>{{ positionAverageCostText(selectedPosition) }}</b></div>
          <div><span>现价 / 昨收</span><b>{{ positionPriceText(selectedPosition) }} / {{ amountsMasked && !selectedPosition.hasEffectiveQuote ? maskedValue : selectedPosition.previousClose === null ? '—' : formatUnitPrice(selectedPosition.previousClose) }}</b></div>
          <div><span>仓位占比</span><b>{{ allocationText(selectedPosition) }}</b></div>
          <div><span>行情日期</span><b>{{ formatBusinessDate(selectedPosition.priceDate) }}</b></div>
        </div>
        <div class="detail-actions">
          <button type="button" class="action-primary" @click="openSheet('buy', selectedPosition)">买入</button>
          <button type="button" class="action-secondary" :disabled="selectedPosition.shares <= 0" @click="openSheet('sell', selectedPosition)">卖出</button>
          <button type="button" class="action-secondary" @click="openSheet('holding', selectedPosition)">核对持仓</button>
        </div>
        <p v-if="selectedPosition.lastQuoteError" class="hint">最近行情刷新失败：{{ selectedPosition.lastQuoteError }}</p>
        <p v-if="selectedPosition.todayProfit === null && selectedPosition.shares > 0" class="hint">
          当日有建仓或持仓核对，或缺少昨收时，今日盈亏不计入；行情日期按最近交易日展示。
        </p>
        <div class="section-head"><h2>该股票记录</h2></div>
        <InvestmentActivityList v-if="detailActivityRows.length" :rows="detailActivityRows" :amounts-masked="amountsMasked" />
        <p v-else class="hint">这只股票还没有交易记录。</p>
      </template>
    </BottomSheet>

    <BottomSheet
      :open="sheet === 'buy' || sheet === 'sell' || sheet === 'holding'"
      :title="sheetTitle"
      :subtitle="sheetSubtitle"
      :close-disabled="isSaving"
      @close="requestClose"
    >
      <div class="sheet-summary">
        <div class="summary-line">
          <span>可用现金</span>
          <b>{{ maskMoney(overview?.cashBalance) }}</b>
        </div>
        <div v-if="selectedPosition && !sellTargetUnavailable" class="summary-line">
          <span>当前持有</span>
          <b>{{ privateShares(selectedPosition.shares) }} 股</b>
        </div>
      </div>

      <form class="form-stack" @submit.prevent="submit">
        <fieldset class="form-stack stock-fields" :disabled="fieldsLocked">
          <label v-if="sheet === 'sell' && chooseSellPosition" class="form-field">
            <span>卖出标的</span>
            <select ref="sell-selector" :value="selectedPosition?.id ?? ''" @change="selectSellTarget">
              <option value="" disabled>请选择持仓</option>
              <option v-if="sellTargetUnavailable && selectedPosition" :value="selectedPosition.id" disabled>
                {{ selectedPosition.name }} · 已不可卖出
              </option>
              <option v-for="position in activePositions" :key="position.id" :value="position.id">
                {{ position.name }} · {{ position.code }}
              </option>
            </select>
          </label>
          <template v-if="!selectedStock && sheet !== 'sell'">
            <div class="search-block">
              <label class="form-field form-field--stacked">
                <span>股票代码 / 名称</span>
                <div class="search-row">
                  <input
                    v-model="searchQuery"
                    type="search"
                    autocomplete="off"
                    placeholder="例如 600519 或 贵州茅台"
                    @keyup.enter="runSearch"
                    @input="clearFormError()"
                  />
                  <LoadingButton class="search-button" :loading="searching" loading-label="搜索中…" @click="runSearch">
                    搜索
                  </LoadingButton>
                </div>
              </label>
              <p v-if="searching" class="form-note">正在搜索股票 / ETF…</p>
              <div v-else-if="searchResults.length" class="search-results">
                <button
                  v-for="result in searchResults"
                  :key="`${result.market}-${result.code}`"
                  type="button"
                  class="search-result"
                  @click="selectStock(result)"
                >
                  <span>
                    <b>{{ result.name }}</b>
                    <small>{{ result.code }} · {{ marketLabels[result.market] }}</small>
                  </span>
                  <span class="search-chevron">›</span>
                </button>
              </div>
              <p v-else-if="searched && searchQuery" class="form-note">没有找到匹配的股票或场内基金。</p>
            </div>
          </template>

          <div v-else-if="selectedStock && !(sheet === 'sell' && chooseSellPosition)" class="selected-stock">
            <span>
              <b>{{ selectedStock.name }}</b>
              <small>{{ selectedStock.code }} · {{ marketLabels[selectedStock.market] }}</small>
            </span>
            <button v-if="!selectedPosition" type="button" class="text-button" @click="clearSelectedStock">更换</button>
          </div>

          <template v-if="sheet === 'buy'">
            <label class="form-field">
              <span>买入数量（股）</span>
              <input v-model="tradeSharesInput" type="text" inputmode="numeric" pattern="[0-9]*" autocomplete="off" placeholder="100"
                :aria-invalid="!!tradeSharesError"
                :aria-describedby="tradeSharesError ? 'stock-trade-shares-error' : undefined"
              />
              <small v-if="tradeSharesError" id="stock-trade-shares-error" class="error-note" role="alert">{{ tradeSharesError }}</small>
            </label>
            <label class="form-field">
              <span>成交价（元）</span>
              <input v-model="tradePriceInput" type="text" inputmode="decimal" autocomplete="off" placeholder="请按券商成交单填写" />
              <small v-if="quoteLoading">正在获取最新价…</small>
              <small v-else-if="visibleReferenceQuote">
                参考行情 ¥{{ formatUnitPrice(visibleReferenceQuote.price) }}（{{ formatBusinessDate(visibleReferenceQuote.date) }}）·
                <button type="button" class="text-button inline-ref-btn" @click="applyReferencePrice">用参考价记账</button>
              </small>
              <small v-else-if="quoteError">{{ quoteError }}</small>
            </label>
            <label class="form-field">
              <span>业务日期</span>
              <input v-model="form.businessDate" type="date" @input="editTrade" />
            </label>
            <p v-if="buyMaxShares !== null && !amountsMasked" class="form-note">
              按当前成交价，可用现金最多可买 <b>{{ formatShares(buyMaxShares) }}</b> 股<template v-if="buyMaxLots">，约 {{ buyMaxLots }} 手</template>。
            </p>
            <p v-if="tradeGross" class="form-note preview-line">
              成交金额 <b>{{ maskMoney(tradeGross.toNumber()) }}</b>
            </p>
          </template>

          <template v-else-if="sheet === 'sell' && selectedStock">
            <label class="form-field">
              <span>卖出数量（股）</span>
              <input v-model="tradeSharesInput" type="text" inputmode="numeric" pattern="[0-9]*" autocomplete="off"
                :placeholder="amountsMasked || sellTargetUnavailable ? '输入卖出股数' : `最多 ${formatShares(shareMax)} 股`"
                :aria-invalid="!!tradeSharesError"
                :aria-describedby="tradeSharesError ? 'stock-trade-shares-error' : undefined"
              />
              <small v-if="tradeSharesError" id="stock-trade-shares-error" class="error-note" role="alert">{{ tradeSharesError }}</small>
            </label>
            <div v-if="!amountsMasked && !sellTargetUnavailable" class="sort-row sell-quantities" role="group" aria-label="卖出快捷数量">
              <button
                v-for="option in sellQuantities"
                :key="option.label"
                type="button"
                class="sort-chip"
                :disabled="option.value === null"
                @click="applySellQuantity(option.value)"
              >{{ option.label }}</button>
            </div>
            <label class="form-field">
              <span>成交价（元）</span>
              <input v-model="tradePriceInput" type="text" inputmode="decimal" autocomplete="off" placeholder="请按券商成交单填写" />
              <small v-if="quoteLoading">正在获取最新价…</small>
              <small v-else-if="visibleReferenceQuote">
                参考行情 ¥{{ formatUnitPrice(visibleReferenceQuote.price) }}（{{ formatBusinessDate(visibleReferenceQuote.date) }}）·
                <button type="button" class="text-button inline-ref-btn" @click="applyReferencePrice">用参考价记账</button>
              </small>
            </label>
            <label class="form-field">
              <span>业务日期</span>
              <input v-model="form.businessDate" type="date" @input="editTrade" />
            </label>
            <p v-if="form.businessDate && form.businessDate !== today" class="form-note">
              快捷数量与收益预估按当前持仓快照计算。历史当日能否卖出以交易重放结果为准。
            </p>
            <p v-if="tradeGross" class="form-note preview-line">
              成交金额 <b>{{ maskMoney(tradeGross.toNumber()) }}</b>
            </p>
            <p v-if="amountsMasked ? tradeGross !== null : sellEstimatedProfit !== null" class="form-note">
              预计收益 <b :class="privateTone(sellEstimatedProfit)">{{ amountsMasked ? maskedValue : maskSignedMoney(sellEstimatedProfit) }}</b>（成交金额 − 按比例结转成本）
            </p>
          </template>

          <template v-else-if="sheet === 'holding'">
            <label class="form-field">
              <span>持有数量（股）</span>
              <input v-model="holdingSharesInput" type="text" inputmode="numeric" pattern="[0-9]*" autocomplete="off" placeholder="0"
                :aria-invalid="!!holdingSharesError"
                :aria-describedby="holdingSharesError ? 'stock-holding-shares-error' : undefined"
              />
              <small v-if="holdingSharesError" id="stock-holding-shares-error" class="error-note" role="alert">{{ holdingSharesError }}</small>
            </label>
            <label class="form-field">
              <span>成本均价（元 / 股）</span>
              <input v-model="holdingCostInput" type="text" inputmode="decimal" autocomplete="off" placeholder="0.00" />
              <small v-if="holdingCostTotal !== null">持仓成本合计 {{ maskMoney(holdingCostTotal) }}</small>
            </label>
            <div class="quote-line">
              <span>现价</span>
              <b v-if="quoteLoading">正在获取…</b>
              <b v-else-if="form.price && form.priceDate">
                {{ amountsMasked && !visibleReferenceQuote ? maskedValue : `${formatUnitPrice(parseUnitPrice(form.price))} 元` }}
                · {{ formatBusinessDate(form.priceDate) }}
              </b>
              <b v-else>未获取到行情</b>
              <LoadingButton class="text-button" :loading="quoteLoading" loading-label="获取中…" @click="retryQuote">重新获取</LoadingButton>
            </div>
            <p v-if="quoteError" class="form-note error-note">{{ quoteError }}</p>
            <label class="form-field">
              <span>持仓日期</span>
              <input
                v-model="form.businessDate"
                type="date"
                :min="ledgerStartDate ?? undefined"
                :max="today"
                @input="clearFormError()"
              />
              <small v-if="ledgerStartDate">
                起始持仓是当天快照，不能早于账本起始日 {{ formatBusinessDate(ledgerStartDate) }}，通常直接填今天。
              </small>
            </label>
          </template>

          <label v-if="sheet !== 'sell' || selectedStock" class="form-field">
            <span>备注</span>
            <input v-model="form.note" type="text" maxlength="200" placeholder="选填" @input="editTrade" />
          </label>

          <p v-if="sheet !== 'sell' || selectedStock" class="form-note">
            {{ sheet === 'buy' ? '按成交金额扣除现金，并计入持仓成本。' : sheet === 'sell' ? '按成交金额增加现金，并按比例结转成本。' : '录入或核对持仓不改变现金；数量为 0 时成本也应为 0。' }}
          </p>
        </fieldset>

        <p v-if="tradeValidation && (sheet === 'sell' || sheet === 'buy')" class="form-error" role="alert">{{ tradeValidation }}</p>
        <p v-if="visibleFormError" class="form-error" role="alert">{{ visibleFormError }}</p>
        <button v-if="saveGate === 'review'" type="button" class="secondary-button" :disabled="isSaving" @click="confirmHoldingSnapshot">已重新核对</button>
        <LoadingButton v-if="saveGate === 'reload'" class="secondary-button" :loading="isSaving" loading-label="加载中…" @click="retryHoldingReload">重新加载</LoadingButton>

        <div class="form-actions">
          <button type="button" class="secondary-button" :disabled="isSaving" @click="requestClose">取消</button>
          <LoadingButton class="primary-button" type="submit" :loading="isSaving" :disabled="!canSubmit" loading-label="保存中…">
            {{ pendingAttempt ? '重试保存' : '保存' }}
          </LoadingButton>
        </div>
      </form>
    </BottomSheet>

    <ConfirmSheet
      :open="discardOpen"
      title="放弃修改？"
      message="离开后，本次填写的内容会丢失。"
      confirm-label="放弃修改"
      cancel-label="继续编辑"
      danger
      @confirm="resolveDiscard(true)"
      @cancel="resolveDiscard(false)"
    />
    <ConfirmSheet
      :open="pendingTargetId !== null"
      title="切换卖出标的？"
      message="切换标的会清空当前填写的数量、成交价、日期和备注。"
      confirm-label="放弃并切换"
      cancel-label="继续编辑"
      danger
      @confirm="resolveSellTarget(true)"
      @cancel="resolveSellTarget(false)"
    />
    <AppNav />
  </main>
</template>

<style scoped>
.stock-page {
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.stock-header {
  display: flex;
  align-items: center;
  gap: 11px;
  margin-bottom: 16px;
}

.stock-title {
  min-width: 0;
}

.stock-title h1 {
  margin: 0;
  font-size: var(--text-title3);
  font-weight: 700;
  letter-spacing: -0.3px;
}


.stock-header .sync-button {
  margin-inline-start: auto;
}

.stock-actions {
  display: grid;
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
  gap: 8px;
  margin-top: 14px;
}

.stock-actions button,
.detail-actions button {
  min-height: 48px;
  font-size: 0.875rem;
  font-weight: 600;
}

.form-error {
  margin: 12px 0 0;
  padding: 9px 11px;
  border-radius: var(--radius-tag);
  background: var(--color-error-bg);
  color: var(--color-error);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.quote-line {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: 10px var(--space-4);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
}

.quote-line b {
  flex: 1;
  color: var(--color-text-primary);
  font-size: 0.8125rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}

.error-note {
  color: var(--color-error);
}

.market-group,
.flat-positions {
  margin-top: 2px;
}

.section-head {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 12px;
  margin: 24px 0 12px;
}

.section-head h2 {
  margin: 0;
  font-size: 1.125rem;
  font-weight: 700;
  letter-spacing: -0.3px;
}

.meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.activities-head {
  flex-wrap: wrap;
  margin-top: 26px;
}

.position-list {
  overflow: hidden;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.position-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  width: 100%;
  padding: 16px 18px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: inherit;
  text-align: left;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.position-row:last-child {
  border-bottom: 0;
}

@media (hover: hover) and (pointer: fine) {
  .position-row:hover {
    background: var(--color-bg-subtle);
  }
}

.position-row:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
}

.position-main,
.position-side {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.position-main {
  flex: 1;
}

.position-side {
  flex: 0 0 auto;
}

.position-name {
  display: flex;
  align-items: baseline;
  gap: 7px;
  min-width: 0;
}

.position-name strong {
  flex: 1;
  overflow: hidden;
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.position-code-line {
  font-variant-numeric: tabular-nums;
}

.position-main > small,
.position-side small {
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.position-side {
  align-items: flex-end;
  flex: 0 0 auto;
}

.position-side b {
  color: var(--color-text-primary);
  font-size: 1rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.position-percent {
  margin-left: 4px;
  font-style: normal;
  font-weight: 500;
  opacity: 0.85;
}

.positions-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-top: 16px;
}

.position-view {
  margin-inline-start: auto;
}

.position-sort,
.sort-hint {
  flex-basis: 100%;
}

.sort-hint {
  margin: 0;
}

.stock-fields {
  min-width: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.stock-fields select {
  width: 100%;
}

.sort-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
}

.sort-row > span {
  margin-right: 2px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.sort-chip {
  min-height: 34px;
  padding: 0 14px;
  border: 0;
  border-radius: var(--radius-pill);
  background: var(--color-bg-surface);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-weight: 500;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .sort-chip:hover:not(.active) {
    background: var(--color-bg-hover);
    color: var(--color-text-primary);
  }
}

.sort-chip:disabled {
  opacity: 0.55;
}

.sort-chip:active:not(:disabled) {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.sort-chip.active {
  background: var(--color-brand);
  color: var(--color-on-brand);
  font-weight: 600;
}

.closed-block {
  margin-top: 20px;
  padding: 4px 18px 16px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.closed-block summary {
  display: flex;
  align-items: center;
  justify-content: space-between;
  min-height: 48px;
  padding: 6px 0;
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
  cursor: pointer;
  list-style: none;
}

.closed-block summary::-webkit-details-marker {
  display: none;
}

.closed-block summary::after {
  color: var(--color-text-secondary);
  font-size: 1rem;
  content: '⌄';
  transition: transform var(--motion-feedback) var(--ease-move);
}

.closed-block[open] summary::after {
  transform: rotate(180deg);
}

.closed-block[open] .closed-list {
  animation: motion-collapse-in var(--motion-collapse-in) var(--ease-enter);
}

.closed-list {
  margin-top: 4px;
  border-radius: 0;
  background: transparent;
  box-shadow: none;
}

.closed-list .position-row {
  padding-right: 0;
  padding-left: 0;
}

.closed-list .position-side b {
  font-size: 0.8125rem;
}

.section-head .meta em {
  margin-left: 6px;
  font-style: normal;
  font-variant-numeric: tabular-nums;
}

.empty-stock {
  margin-top: 20px;
  padding: 26px 18px;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  text-align: center;
}

.empty-stock p {
  margin: 0 0 14px;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: 1.6;
}

.empty-actions {
  display: grid;
  gap: 8px;
}

.empty-actions button {
  min-height: var(--touch-target);
  border-radius: var(--radius-control);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.empty-stock .empty-link {
  margin-top: 12px;
  min-height: 32px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.hint {
  margin: 14px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.empty-state {
  padding: 34px 16px;
  border: 1px dashed var(--color-border-default);
  border-radius: var(--radius-card);
  text-align: center;
}

.empty-state p {
  margin: 0 0 14px;
  color: var(--color-text-secondary);
  font-size: 0.75rem;
}

.empty-state .primary-button {
  width: 100%;
}

.detail-metrics {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px;
  padding: 16px;
  border-radius: var(--radius-card);
  background: var(--color-bg-subtle);
}

.detail-metrics span,
.detail-lines span {
  display: block;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.detail-metrics b {
  display: block;
  margin-top: 5px;
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.detail-lines {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin-top: 14px;
}

.detail-lines > div {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 12px;
  padding-bottom: 9px;
  border-bottom: 1px solid var(--color-border-subtle);
}

.detail-lines > div:last-child {
  border-bottom: 0;
  padding-bottom: 0;
}

.detail-lines b {
  font-size: 0.8125rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
  text-align: right;
}

.detail-actions {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
  margin-top: 16px;
}

.detail-activities {
  margin-top: 2px;
}

.search-block {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.search-block > .form-field {
  border-radius: 16px;
  border-bottom: 0;
}

.search-row {
  display: flex;
  gap: 8px;
}

.search-row input {
  flex: 1;
}

.search-button {
  flex: 0 0 auto;
  min-height: 48px;
  padding: 0 18px;
  border: 0;
  border-radius: var(--radius-pill);
  background: var(--color-brand);
  color: var(--color-on-brand);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.search-button:disabled {
  opacity: 0.6;
}

.search-results {
  overflow: hidden;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-float);
}

.search-result {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  width: 100%;
  padding: 11px 12px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: var(--color-bg-surface);
  color: inherit;
  text-align: left;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.search-result:last-child {
  border-bottom: 0;
}

@media (hover: hover) and (pointer: fine) {
  .search-result:hover {
    background: var(--color-bg-subtle);
  }
}

.search-result:active {
  background: var(--color-brand-soft);
  transition-duration: var(--motion-press-in);
}

.search-result span {
  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
}

.search-result b {
  overflow: hidden;
  font-size: 0.8125rem;
  font-weight: 500;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.search-result small {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.search-chevron {
  flex: 0 0 auto;
  color: var(--color-text-secondary);
  font-size: 1.125rem;
}

.selected-stock {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  padding: 12px;
  border-radius: var(--radius-card);
  background: var(--color-brand-soft);
}

.selected-stock span {
  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
}

.selected-stock b {
  font-size: 0.8125rem;
  font-weight: 600;
}

.selected-stock small {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.text-button {
  flex: 0 0 auto;
  min-height: var(--touch-target);
  padding: 0 4px;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.preview-line {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 8px;
  background: transparent;
}

.preview-line b {
  color: var(--color-brand);
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.preview-line span {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.inline-ref-btn {
  margin-left: 6px;
  padding: 0;
  color: var(--color-brand);
  font-size: var(--text-caption);
  font-weight: 500;
}

@media (max-width: 360px) {
  .detail-actions {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .position-row {
    gap: 8px;
    padding-inline: 12px;
  }

  .position-side small {
    white-space: normal;
    text-align: end;
  }
}

@media (prefers-reduced-motion: reduce) {
  .sort-chip:active:not(:disabled) {
    transform: none;
  }

  .closed-block summary::after {
    transition: none;
  }

  .closed-block[open] .closed-list {
    animation: none;
  }
}
</style>
