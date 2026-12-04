<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, useTemplateRef } from 'vue'
import { useRouter } from 'vue-router'
import { fetchGoldOverview, refreshGoldQuote } from '../api/gold'
import { ApiError, getApiErrorMessage, readCachedSnapshot } from '../api/client'
import { fetchDayChange, fetchLedger, updateAssetCoverage } from '../api/ledger'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { useGoldTrade } from '../composables/useGoldTrade'
import { toast } from '../composables/useMessage'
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
import ConfirmSheet from '../components/ConfirmSheet.vue'
import {
  addAmounts, amountTone, calculatePercent, formatBusinessDate, formatMoney,
  formatQuantity, formatSignedMoney, todayInBusinessTimeZone
} from '../utils/format'
import { toGoldActivityRow } from '../utils/goldActivities'
import {
  goldActivityFilters, goldPositionValue, goldPriceSpread, goldSellShortcuts, matchesGoldActivity,
  type GoldActivityFilter
} from '../utils/goldPresentation'
import { claimQuoteRefresh } from '../utils/quoteRefresh'
import { navigateBack } from '../utils/navigation'
import type { GoldOverview, PendingGoldArrival } from '../types/gold'
import type { DayInvestmentChange, MonthChange } from '../types/ledger'

const router = useRouter()
const today = todayInBusinessTimeZone()
const { amountsMasked, maskMoney, maskSignedMoney, maskPercent } = useAmountPrivacy()
const overview = ref<GoldOverview | null>(readCachedSnapshot<GoldOverview>('/api/ledger/gold') ?? null)
const cachedDayChange = readCachedSnapshot<MonthChange>('/api/ledger/day-change')
const dailyChange = ref<DayInvestmentChange | null>(
  cachedDayChange?.to === today ? cachedDayChange.dayBreakdown?.gold ?? null : null
)
const dailyRate = computed(() => calculatePercent(dailyChange.value?.profit, dailyChange.value?.previousValue))
const isLoading = ref(false)
const isRefreshing = ref(false)
const isMarking = ref(false)
const loadError = ref<unknown>(null)
const syncMessage = ref('')
const errorMessage = computed(() => {
  if (!loadError.value) return syncMessage.value
  const fallback = '贵金属数据加载失败，请重试。'
  return amountsMasked.value ? fallback : getApiErrorMessage(loadError.value, fallback)
})
const buyAction = useTemplateRef<HTMLButtonElement>('buyAction')
let primarySellOpened = false

const {
  sheet, isSaving, discardOpen, requestClose, resolveDiscard, quote,
  sellProceeds, sellProfit, holdingCost, buyUnitPrice, affordableGrams,
  selectedPendingArrival, confirmationRequired, confirmArrival,
  fieldsDisabled, saveGate, hasPendingAttempt, displayedError, canSubmit,
  visibleInput, isHiddenPrefill, editField, openSheet, submit, reloadHolding, confirmHolding
} = useGoldTrade(overview, amountsMasked, today, () => readOverview(true), async (kind) => {
  await loadOverview(true)
  sheet.value = null
  if (kind === 'sell' && primarySellOpened && !hasHolding.value) {
    await nextTick()
    buyAction.value?.focus({ preventScroll: true })
  }
})

const quoteLabel = computed(() => {
  switch (overview.value?.quoteSource) {
    case 'sge_delayed':
    case 'eastmoney_sge': return 'Au99.99'
    case 'icbc': return '工行积存金'
    default: return '报价'
  }
})

const hasHolding = computed(() => (overview.value?.grams ?? 0) > 0)
const isClosed = computed(() => overview.value?.isConfigured && !hasHolding.value
  && (overview.value.realizedProfit !== 0 || overview.value.activities.some(activity => activity.type !== 'quote')))
const positionValue = computed(() => overview.value && quote.value ? goldPositionValue(overview.value) : null)
const priceSpread = computed(() => {
  const cost = overview.value?.averageCost
  return quote.value && cost != null ? goldPriceSpread(quote.value.price, cost) : null
})
const sellShortcuts = computed(() => goldSellShortcuts(overview.value?.grams ?? 0))

// 总收益按持有收益加已实现收益展示，口径与基金累计收益一致。
const totalProfit = computed(() => overview.value && quote.value
  ? addAmounts(overview.value.holdingProfit, overview.value.realizedProfit)
  : null
)
const totalRate = computed(() => calculatePercent(totalProfit.value, overview.value?.cost))
const activityFilter = ref<GoldActivityFilter>('all')
const activities = computed(() => overview.value?.activities ?? [])
const activityRows = computed(() => activities.value.map(activity =>
  toGoldActivityRow(activity, { amountsMasked: amountsMasked.value })
))
const filteredActivityRows = computed(() => activities.value
  .filter(activity => matchesGoldActivity(activity.type, activityFilter.value))
  .map(activity => toGoldActivityRow(activity, { amountsMasked: amountsMasked.value }))
)

function gramsText(grams: number | null | undefined): string {
  return amountsMasked.value ? '•••• 克' : `${formatQuantity(grams)} 克`
}

function quoteText(unit: string, prefix = ''): string {
  const data = quote.value
  if (!data) return '行情待补'
  return amountsMasked.value && !data.isPublic ? '••••' : `${prefix}${formatMoney(data.price)}${unit}`
}

function profitTone(value: number | null): string {
  return amountsMasked.value ? '' : amountTone(value)
}

function profitText(value: number | null): string {
  return value === null ? '行情待补' : maskSignedMoney(value)
}

function spreadText(value: number): string {
  return amountsMasked.value ? '每克 ••••' : `每克 ${formatSignedMoney(value)} 元`
}

function inputValue(event: Event): string {
  return (event.target as HTMLInputElement).value
}

const sheetTitle = computed(() => {
  switch (sheet.value) {
    case 'detail':
      return '积存金'
    case 'buy':
      return '记录积存金买入'
    case 'sell':
      return '记录积存金卖出'
    case 'sellArrival':
      return '登记积存金卖到账'
    case 'holding':
      return overview.value?.isConfigured ? '核对持仓' : '录入积存金持仓'
    default:
      return ''
  }
})
const sheetSubtitle = computed(() => {
  switch (sheet.value) {
    case 'detail':
      return `积存金 · ${quoteText(' 元/克')}`
    case 'buy':
      return '从统一现金扣款，增加克数与成本'
    case 'sell':
      return '按克数和估值报价计算到账，直接转入现金'
    case 'sellArrival':
      return '待到账转入现金，不重复计算盈亏'
    case 'holding':
      return '用于已有持仓或更正，不扣现金'
    default:
      return ''
  }
})
const sheetNote = computed(() => {
  switch (sheet.value) {
    case 'buy':
      return '报价自动使用当前行情；行情暂不可用时按实际扣款和克数估算。'
    case 'sell':
      return '按克数 × 金估值报价计算到账金额，卖出默认直接到账，不再单独确认。'
    case 'sellArrival':
      return '到账金额必须与待到账金额一致，不再次确认盈亏；如有差额，请先更正卖出记录。'
    case 'holding':
      return '报价自动使用当前行情；成本按元/克填写，克数为 0 时持仓成本也为 0。此操作不改变现金。'
    default:
      return ''
  }
})
let unmounted = false
let overviewRead = 0
let appliedOverviewRead = 0

onMounted(() => {
  void loadOverview(false, overview.value !== null).then(loaded => {
    if (loaded && !unmounted) void refreshQuoteOnEnter()
  })
})

onBeforeUnmount(() => {
  unmounted = true
})

async function readOverview(fresh = false): Promise<GoldOverview> {
  const read = ++overviewRead
  const data = fresh ? await fetchGoldOverview({ fresh: true }) : await fetchGoldOverview()
  if (unmounted || read < appliedOverviewRead) return data

  appliedOverviewRead = read
  overview.value = data
  if (data.isConfigured && quote.value) {
    void updateDailyChange(read)
  } else {
    dailyChange.value = null
  }
  return data
}

async function updateDailyChange(read: number): Promise<void> {
  const change = await fetchDayChange().catch(() => null)
  if (change && !unmounted && read === appliedOverviewRead) {
    dailyChange.value = change?.to === today ? change.dayBreakdown?.gold ?? null : null
  }
}

async function loadOverview(fresh = false, silent = false): Promise<boolean> {
  isLoading.value = !silent && !overview.value
  loadError.value = null
  syncMessage.value = ''
  try {
    await readOverview(fresh)
    return true
  } catch (error) {
    if (unmounted) return false
    if (error instanceof ApiError && error.status === 404) {
      overview.value = null
      await router.replace({ name: 'setup' })
      return false
    }
    if (!silent) loadError.value = error
    return false
  } finally {
    isLoading.value = false
  }
}

async function refreshQuoteOnEnter(): Promise<void> {
  if (!overview.value || isRefreshing.value || !claimQuoteRefresh(router, 'gold')) return
  isRefreshing.value = true
  try {
    const result = await refreshGoldQuote()
    if (!unmounted && result?.updated) await loadOverview(false, true)
  } catch {
    // Keep the existing quote visible during background failures.
  } finally {
    isRefreshing.value = false
  }
}

async function refreshQuote(): Promise<void> {
  if (isRefreshing.value) return
  isRefreshing.value = true
  loadError.value = null
  syncMessage.value = ''
  try {
    const result = await refreshGoldQuote()
    await loadOverview()
    if (!overview.value || unmounted) return
    if (result.updated) toast.success('报价已更新')
    else toast.info('报价已是最新')
  } catch (error) {
    if (error instanceof ApiError && error.status === 409) {
      await loadOverview(true)
      syncMessage.value = '报价正在更新，请稍后查看最新报价。'
      return
    }
    showPrivateErrorToast(error, '报价刷新失败，请稍后重试。')
  } finally {
    isRefreshing.value = false
  }
}

function openPrimarySell(): void {
  primarySellOpened = true
  openSheet('sell')
}

function openDetail(): void {
  primarySellOpened = false
  openSheet('detail')
}

function openArrivalSheet(pending: PendingGoldArrival): void {
  openSheet('sellArrival', pending)
}

async function markNotHeld(): Promise<void> {
  try {
    isMarking.value = true
    const ledger = await fetchLedger()
    await updateAssetCoverage({
      fundNotHeld: ledger.fundNotHeld,
      providentFundNotHeld: ledger.providentFundNotHeld,
      goldNotHeld: true,
      stockNotHeld: ledger.stockNotHeld
    })
    await router.push({ name: 'assets' })
  } catch (error) {
    showPrivateErrorToast(error, '标记失败，请稍后重试。')
  } finally {
    isMarking.value = false
  }
}

function showPrivateErrorToast(error: unknown, fallback: string): void {
  let redacted = amountsMasked.value
  toast.error(() => {
    redacted ||= amountsMasked.value
    return redacted ? fallback : getApiErrorMessage(error, fallback)
  })
}

function goBack(): void {
  navigateBack(router)
}
</script>

<template>
  <main class="page gold-page with-nav">
    <header class="gold-header asset-page-header">
      <BackButton @back="goBack" />
      <h1>贵金属</h1>
      <QuoteRefreshButton :refreshing="isRefreshing" :disabled="!overview" @refresh="refreshQuote" />
    </header>

    <LoadingState v-if="isLoading && !overview" variant="hero" label="正在读取贵金属" />
    <LoadingState v-if="isLoading && !overview" variant="list" :rows="3" label="正在读取贵金属明细" />

    <section v-else-if="errorMessage && !overview" class="state">
      <p>{{ errorMessage }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="loadOverview()">重新加载</LoadingButton>
    </section>

    <template v-else-if="overview">
      <section class="gold-hero investment-hero">
        <p class="hero-label">
          贵金属资产
          <span class="hero-tag">积存金 · 人民币</span>
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance">
          <template v-if="quote"><span class="hero-currency">¥</span><MoneyAmount :value="overview.value" prefix="" /></template>
          <template v-else>行情待补</template>
        </h2>
        <p class="hero-meta">
          <template v-if="quote">{{ quoteLabel }}: {{ quoteText('¥/g') }}</template>
          <template v-else>行情待补</template>
          <template v-if="overview.pendingArrivalAmount > 0"> · 含待到账 {{ maskMoney(overview.pendingArrivalAmount) }}</template>
        </p>
        <InvestmentHeroMetrics
          :daily-profit="dailyChange?.profit ?? null"
          :daily-rate="dailyRate"
          :total-profit="totalProfit"
          :total-rate="totalRate"
          :total-unavailable="quote ? undefined : '行情待补'"
        />
        <p class="hero-foot"><template v-if="hasHolding">持有 {{ gramsText(overview.grams) }} · </template>可用现金 {{ maskMoney(overview.cashBalance) }}</p>
      </section>

      <div v-if="overview.isConfigured" class="gold-actions" :class="{ 'has-holding': hasHolding }">
        <button ref="buyAction" type="button" class="action-primary" @click="openSheet('buy')">买入</button>
        <button v-if="hasHolding" type="button" class="action-secondary" @click="openPrimarySell">卖出</button>
        <button type="button" class="action-secondary" @click="openSheet('holding')">录入 / 核对</button>
      </div>

      <p v-if="errorMessage" class="form-error" role="alert">{{ errorMessage }}</p>

      <section v-if="!overview.isConfigured" class="empty-stock">
        <p>还没有贵金属持仓。可以录入已有积存金持仓，也可以直接记录买入。</p>
        <div class="empty-actions">
          <button type="button" class="primary-button" @click="openSheet('buy')">买入第一笔积存金</button>
          <button type="button" class="secondary-button" @click="openSheet('holding')">录入已有持仓</button>
        </div>
        <LoadingButton class="text-button empty-link" :loading="isMarking" loading-label="处理中…" @click="markNotHeld">
          没有贵金属，标记为不持有
        </LoadingButton>
      </section>

      <template v-if="overview.pendingArrivals.length">
        <div class="section-head">
          <h2>卖出待到账</h2>
          <span class="meta">{{ overview.pendingArrivals.length }} 笔 · {{ maskMoney(overview.pendingArrivalAmount) }}</span>
        </div>
        <section class="pending-list">
          <article v-for="pending in overview.pendingArrivals" :key="pending.transactionId" class="pending-card">
            <div class="pending-copy">
              <strong>{{ gramsText(pending.grams) }}</strong>
              <small>
                {{ formatBusinessDate(pending.businessDate) }}
                <template v-if="pending.note && !amountsMasked"> · {{ pending.note }}</template>
              </small>
            </div>
            <div class="pending-side">
              <b>{{ maskMoney(pending.amount) }}</b>
              <button type="button" class="confirm-button" @click="openArrivalSheet(pending)">登记到账</button>
            </div>
          </article>
        </section>
      </template>

      <section v-if="hasHolding" class="market-group">
        <div class="section-head">
          <h2>积存金持仓</h2>
          <span class="meta">持有 {{ gramsText(overview.grams) }}</span>
        </div>
        <div class="position-list">
          <button type="button" class="position-row" @click="openDetail">
            <span class="position-main">
              <span class="position-name">
                <strong>积存金</strong>
              </span>
              <small class="position-code-line">
                {{ gramsText(overview.grams) }} · 成本 {{ overview.averageCost === null ? '—' : `${maskMoney(overview.averageCost)} / 克` }}
              </small>
              <small>
                报价 {{ quoteText(' 元/克') }}
                <template v-if="quote"> · {{ formatBusinessDate(quote.date) }}</template>
              </small>
              <small v-if="priceSpread !== null" :class="profitTone(priceSpread)">{{ spreadText(priceSpread) }}</small>
            </span>
            <span class="position-side">
              <b>{{ positionValue === null ? '行情待补' : maskMoney(positionValue) }}</b>
              <small :class="profitTone(totalProfit)">
                {{ profitText(totalProfit) }}
                <em v-if="totalRate !== null" class="position-percent">{{ maskPercent(totalRate) }}</em>
              </small>
            </span>
          </button>
        </div>
      </section>

      <details v-else-if="isClosed" class="closed-block">
        <summary>已清仓</summary>
        <div class="position-list closed-list">
          <button type="button" class="position-row" @click="openDetail">
            <span class="position-main">
              <span class="position-name">
                <strong>积存金</strong>
              </span>
              <small>已清仓 · 行情 {{ overview.quoteDate ? formatBusinessDate(overview.quoteDate) : '—' }}</small>
            </span>
            <span class="position-side">
              <b :class="profitTone(overview.realizedProfit)">{{ maskSignedMoney(overview.realizedProfit) }}</b>
              <small>已实现收益</small>
            </span>
          </button>
        </div>
      </details>

      <p v-else-if="overview.isConfigured" class="hint">暂无持仓，可以记录买入或录入已有持仓。</p>

      <p v-if="!overview.historyConfirmed || !quote" class="hint">持仓日期或行情依据不足，当前估值可能不完整。</p>
      <p v-if="overview.lastQuoteError" class="hint">报价暂时更新失败，当前显示上次有效报价，请稍后重试。</p>

      <template v-if="overview.isConfigured || activities.length">
        <div class="section-head activities-head">
          <h2>交易记录</h2>
          <div class="gold-chips" role="group" aria-label="筛选贵金属交易">
            <button
              v-for="filter in goldActivityFilters"
              :key="filter.key"
              type="button"
              :aria-pressed="activityFilter === filter.key"
              @click="activityFilter = filter.key"
            >{{ filter.label }}</button>
          </div>
        </div>
        <InvestmentActivityList v-if="filteredActivityRows.length" :rows="filteredActivityRows" :amounts-masked="amountsMasked" />
        <p v-else class="hint">近期记录中暂无此类交易</p>
      </template>
    </template>

    <BottomSheet
      :open="sheet === 'detail'"
      :title="sheetTitle"
      :subtitle="sheetSubtitle"
      @close="requestClose"
    >
      <template v-if="overview">
        <div class="detail-metrics">
          <div>
            <span>市值</span>
            <b>{{ positionValue === null ? '行情待补' : maskMoney(positionValue) }}</b>
          </div>
          <div>
            <span>总收益</span>
            <b :class="profitTone(totalProfit)">{{ profitText(totalProfit) }}</b>
          </div>
          <div>
            <span>总收益率</span>
            <b :class="profitTone(totalRate)">{{ maskPercent(totalRate) }}</b>
          </div>
          <div>
            <span>已实现收益</span>
            <b :class="profitTone(overview.realizedProfit)">{{ maskSignedMoney(overview.realizedProfit) }}</b>
          </div>
        </div>
        <div class="detail-lines">
          <div><span>持有数量</span><b>{{ gramsText(overview.grams) }}</b></div>
          <div><span>持仓成本</span><b>{{ maskMoney(overview.cost) }}</b></div>
          <div><span>成本均价</span><b>{{ overview.averageCost === null ? '—' : `${maskMoney(overview.averageCost)} / 克` }}</b></div>
          <div><span>估值报价</span><b>{{ quoteText(' / 克', '¥') }}</b></div>
          <div v-if="priceSpread !== null"><span>价差</span><b :class="profitTone(priceSpread)">{{ spreadText(priceSpread) }}</b></div>
          <div><span>行情日期</span><b>{{ quote ? formatBusinessDate(quote.date) : '—' }}</b></div>
          <div v-if="overview.pendingArrivalAmount > 0"><span>卖出待到账</span><b>{{ maskMoney(overview.pendingArrivalAmount) }}</b></div>
        </div>
        <div class="detail-actions">
          <button type="button" class="action-primary" @click="openSheet('buy')">买入</button>
          <button type="button" class="action-secondary" :disabled="!hasHolding" @click="openSheet('sell')">卖出</button>
          <button type="button" class="action-secondary" @click="openSheet('holding')">核对持仓</button>
        </div>
        <p v-if="overview.lastQuoteError" class="hint">最近报价刷新失败：{{ amountsMasked ? '请稍后重试。' : overview.lastQuoteError }}</p>
        <div class="section-head"><h2>积存金记录</h2></div>
        <InvestmentActivityList v-if="activityRows.length" :rows="activityRows" :amounts-masked="amountsMasked" />
        <p v-else class="hint">还没有积存金交易记录。</p>
      </template>
    </BottomSheet>

    <BottomSheet
      :open="sheet === 'buy' || sheet === 'sell' || sheet === 'sellArrival' || sheet === 'holding'"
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
        <div class="summary-line">
          <span>当前持有</span>
          <b>{{ gramsText(overview?.grams) }}</b>
        </div>
        <div v-if="selectedPendingArrival" class="summary-line">
          <span>卖出待到账</span>
          <b>{{ maskMoney(selectedPendingArrival.amount) }}</b>
        </div>
      </div>

      <form class="form-stack" @submit.prevent="submit">
        <div class="form-stack">
          <template v-if="sheet === 'buy'">
            <label class="form-field">
              <span>买入克数</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('grams')" type="text" inputmode="decimal" autocomplete="off" placeholder="0.0000"
                @input="editField('grams', inputValue($event))" />
            </label>
            <label class="form-field form-field--stacked">
              <span>实际扣款金额（元，含费用）</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('amount')" type="text" inputmode="decimal" autocomplete="off" placeholder="0.00"
                @input="editField('amount', inputValue($event))" />
            </label>
            <p v-if="buyUnitPrice !== null" class="form-note">折合单价 <b>{{ maskMoney(buyUnitPrice) }}</b> / 克</p>
            <p v-if="affordableGrams !== null" class="form-note">按当前金价，可用现金约可买 {{ gramsText(affordableGrams) }}</p>
          </template>

          <template v-else-if="sheet === 'sell'">
            <label class="form-field">
              <span>卖出克数</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('grams')" type="text" inputmode="decimal" autocomplete="off"
                :placeholder="amountsMasked ? '输入卖出克数' : `最多 ${gramsText(overview?.grams)}`"
                @input="editField('grams', inputValue($event))" />
            </label>
            <div v-if="!amountsMasked" class="gold-chips" role="group" aria-label="快捷卖出克数">
              <button v-for="shortcut in sellShortcuts" :key="shortcut.label" type="button"
                :disabled="fieldsDisabled || shortcut.grams === null" @click="editField('grams', shortcut.grams ?? '')"
              >{{ shortcut.label }}</button>
            </div>
            <label class="form-field">
              <span>金估值报价（元/克）</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('quote')" type="text" inputmode="decimal" autocomplete="off"
                :placeholder="isHiddenPrefill('quote') ? '输入估值报价' : '0.0000'"
                @input="editField('quote', inputValue($event))" />
            </label>
            <p class="form-note sell-preview">
              预计到账 <b>{{ maskMoney(sellProceeds) }}</b>
              <span>按克数 × 报价计算，默认直接到账</span>
            </p>
            <p v-if="sellProfit !== null" class="form-note">预计收益 <b :class="profitTone(sellProfit)">{{ maskSignedMoney(sellProfit) }}</b></p>
          </template>

          <template v-else-if="sheet === 'sellArrival'">
            <label class="form-field">
              <span>到账金额（元）</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('netAmount')" type="text" inputmode="decimal" autocomplete="off"
                :readonly="isHiddenPrefill('netAmount')" :placeholder="isHiddenPrefill('netAmount') ? '••••' : '0.00'"
                @input="editField('netAmount', inputValue($event))" />
              <small v-if="isHiddenPrefill('netAmount')">保存时按待到账金额等额核销。</small>
              <small v-else>必须与待到账金额一致；如有差额，请先更正卖出记录。</small>
            </label>
            <button v-if="confirmationRequired && !hasPendingAttempt" :disabled="fieldsDisabled" type="button" class="secondary-button" @click="confirmArrival">
              确认最新待到账金额
            </button>
          </template>

          <template v-else-if="sheet === 'holding'">
            <label class="form-field">
              <span>实际持有克数</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('grams')" type="text" inputmode="decimal" autocomplete="off"
                :placeholder="isHiddenPrefill('grams') ? '已预填，输入可修改' : '0.0000'"
                @input="editField('grams', inputValue($event))" />
            </label>
            <label class="form-field">
              <span>成本均价（元 / 克）</span>
              <input :disabled="fieldsDisabled" :value="visibleInput('costPrice')" type="text" inputmode="decimal" autocomplete="off"
                :placeholder="isHiddenPrefill('costPrice') ? '已预填，输入可修改' : '0.00'"
                @input="editField('costPrice', inputValue($event))" />
              <small v-if="holdingCost !== null">持仓成本合计 {{ maskMoney(holdingCost) }}</small>
            </label>
          </template>

          <label class="form-field">
            <span>备注</span>
            <input :disabled="fieldsDisabled" :value="visibleInput('note')" type="text" maxlength="200"
              :placeholder="isHiddenPrefill('note') ? '已隐藏原备注' : '选填'"
              @input="editField('note', inputValue($event))" />
          </label>
        </div>

        <p class="form-note">{{ sheetNote }}</p>
        <p v-if="displayedError" class="form-error" role="alert">{{ displayedError }}</p>
        <LoadingButton v-if="saveGate === 'reloadHolding'" class="secondary-button"
          :loading="isSaving" loading-label="加载中…" @click="reloadHolding">重新加载</LoadingButton>
        <button v-if="saveGate === 'reviewHolding'" type="button" class="secondary-button" @click="confirmHolding">已重新核对</button>

        <div class="form-actions">
          <button type="button" class="secondary-button" :disabled="isSaving" @click="requestClose">取消</button>
          <LoadingButton class="primary-button" type="submit" :loading="isSaving" :disabled="!canSubmit" loading-label="保存中…">
            {{ hasPendingAttempt ? '重试保存' : '保存' }}
          </LoadingButton>
        </div>
      </form>
    </BottomSheet>
    <ConfirmSheet
      :open="discardOpen"
      :title="hasPendingAttempt ? '放弃重试？' : '放弃修改？'"
      :message="hasPendingAttempt ? '本次保存结果尚未确认。离开后会丢失原请求，请核对交易记录。' : '离开后，本次填写的内容会丢失。'"
      :confirm-label="hasPendingAttempt ? '放弃重试' : '放弃修改'"
      :cancel-label="hasPendingAttempt ? '返回重试' : '继续编辑'"
      danger
      @confirm="resolveDiscard(true)"
      @cancel="resolveDiscard(false)"
    />
    <AppNav />
  </main>
</template>

<style scoped>
.gold-page {
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.gold-header {
  display: flex;
  align-items: center;
  gap: 10px;
  margin-bottom: 16px;
}

.gold-header h1 {
  margin: 0;
  font-size: var(--text-title3);
  font-weight: 700;
  letter-spacing: -0.4px;
}

.gold-header .sync-button {
  margin-inline-start: auto;
}

.position-percent {
  margin-left: 4px;
  font-size: var(--text-caption);
  font-style: normal;
  font-weight: 500;
  opacity: 0.85;
}

.gold-actions {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
  margin-top: 14px;
}

.gold-actions.has-holding {
  grid-template-columns: repeat(3, minmax(0, 1fr));
}

.activities-head,
.gold-chips {
  flex-wrap: wrap;
}

.gold-chips {
  display: flex;
  gap: var(--space-2);
}

.gold-chips button {
  padding: var(--space-2) var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-tag);
  background: var(--color-bg-surface);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.gold-chips button[aria-pressed='true'] {
  border-color: var(--color-brand);
  color: var(--color-brand);
  font-weight: 600;
}

.gold-chips button:disabled {
  opacity: 0.5;
}

.gold-actions button,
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

.hint {
  margin: 14px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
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
  margin-top: 26px;
}

.market-group {
  margin-top: 2px;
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
  align-items: flex-end;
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

.position-side b {
  color: var(--color-text-primary);
  font-size: 1rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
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

.pending-list {
  display: flex;
  flex-direction: column;
  gap: 9px;
}

.pending-card {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  padding: 16px 18px;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.pending-copy {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.pending-copy strong {
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.pending-copy small {
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.pending-side {
  display: flex;
  flex: 0 0 auto;
  align-items: center;
  gap: 10px;
}

.pending-side b {
  color: var(--color-text-primary);
  font-size: 1rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
}

.confirm-button {
  min-height: 36px;
  padding: 0 14px;
  font-size: var(--text-footnote);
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

.sell-preview {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 8px;
  background: transparent;
}

.sell-preview b {
  color: var(--color-brand);
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.sell-preview span {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

@media (prefers-reduced-motion: reduce) {
  .closed-block summary::after {
    transition: none;
  }

  .closed-block[open] .closed-list {
    animation: none;
  }
}
</style>
