<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, getApiErrorMessage } from '../api/client'
import { fetchStockOverview } from '../api/stocks'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import AppNav from '../components/AppNav.vue'
import BackButton from '../components/BackButton.vue'
import BottomSheet from '../components/BottomSheet.vue'
import InvestmentActivityList from '../components/InvestmentActivityList.vue'
import LoadingButton from '../components/LoadingButton.vue'
import LoadingState from '../components/LoadingState.vue'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import type { StockOverview, StockPosition } from '../types/stock'
import {
  addAmounts,
  amountTone,
  formatBusinessDate,
  formatUnitPrice
} from '../utils/format'
import { navigateBack } from '../utils/navigation'
import { formatShares, toStockActivityRow } from '../utils/stockActivities'
import {
  positionTotalProfit,
  positionTotalRate,
  sortStockPositionsByProfit,
  stockMarketLabels as marketLabels,
  summarizeStockPnl
} from '../utils/stockPresentation'

type StatusFilter = 'all' | 'closed' | 'active'
type SortMode = 'desc' | 'asc'

const maskedValue = '••••'

const router = useRouter()
const { amountsMasked, maskMoney, maskSignedMoney, maskPercent } = useAmountPrivacy()

const overview = ref<StockOverview | null>(null)
const isLoading = ref(false)
const errorMessage = ref('')
const statusFilter = ref<StatusFilter>('all')
const sortMode = ref<SortMode>('desc')
const selectedPosition = ref<StockPosition | null>(null)

let unmounted = false
let overviewSequence = 0

const allPositions = computed(() => overview.value?.positions ?? [])
const pnlSummary = computed(() => summarizeStockPnl(allPositions.value))
const totalProfit = computed<number | null>(() => {
  const data = overview.value
  return data ? addAmounts(data.holdingProfit, data.realizedProfit) : null
})

const statusOptions = computed(() => [
  { value: 'all' as const, label: `全部 (${pnlSummary.value.totalCount})` },
  { value: 'closed' as const, label: `已清仓 (${pnlSummary.value.closedCount})` },
  { value: 'active' as const, label: `持有中 (${pnlSummary.value.activeCount})` }
])

const sortOptions = [
  { value: 'desc' as const, label: '赚最多' },
  { value: 'asc' as const, label: '亏最多' }
] as const

const filteredPositions = computed(() => {
  const list = allPositions.value.filter((position) => {
    if (statusFilter.value === 'active') return position.shares > 0
    if (statusFilter.value === 'closed') return position.shares <= 0
    return true
  })

  return sortStockPositionsByProfit(list, amountsMasked.value ? 'code' : sortMode.value)
})

const maxAbsProfit = computed(() => {
  let max = 0
  for (const position of filteredPositions.value) {
    const abs = Math.abs(positionTotalProfit(position))
    if (abs > max) max = abs
  }
  return max
})

const showHighlights = computed(() =>
  !amountsMasked.value && (pnlSummary.value.bestPosition !== null || pnlSummary.value.worstPosition !== null)
)

const detailActivityRows = computed(() => {
  if (!selectedPosition.value) return []
  return (overview.value?.activities ?? [])
    .filter((activity) => activity.positionId === selectedPosition.value?.id)
    .map((activity) => toStockActivityRow(activity, { amountsMasked: amountsMasked.value }))
})

const emptyFilterText = computed(() => {
  if (statusFilter.value === 'closed') return '暂无已清仓股票'
  if (statusFilter.value === 'active') return '暂无持有中股票'
  return '暂无股票盈亏记录'
})

onMounted(async () => {
  await loadOverview()
})

onBeforeUnmount(() => {
  unmounted = true
})

async function loadOverview(): Promise<void> {
  const sequence = ++overviewSequence
  isLoading.value = true
  errorMessage.value = ''

  try {
    const data = await fetchStockOverview()
    if (unmounted || sequence !== overviewSequence) return
    overview.value = data
    if (selectedPosition.value) {
      selectedPosition.value = data.positions.find((p) => p.id === selectedPosition.value?.id) ?? null
    }
  } catch (error) {
    if (unmounted || sequence !== overviewSequence) return
    if (error instanceof ApiError && error.status === 404) {
      await router.replace({ name: 'setup' })
      return
    }
    errorMessage.value = getApiErrorMessage(error, '股票盈亏数据加载失败，请重试。')
  } finally {
    if (sequence === overviewSequence) isLoading.value = false
  }
}

function privateTone(value: number | null) {
  return amountsMasked.value ? '' : amountTone(value)
}

function privateRate(value: number | null): string {
  return amountsMasked.value ? maskedValue : maskPercent(value)
}

function privateShares(shares: number): string {
  return amountsMasked.value ? maskedValue : formatShares(shares)
}

function positionAverageCostText(position: StockPosition): string {
  if (amountsMasked.value) return maskedValue
  return position.averageCost === null ? '—' : `¥${formatUnitPrice(position.averageCost)}`
}

function positionBreakdownText(position: StockPosition): string {
  if (position.shares <= 0) {
    return `${position.code} · 已实现收益`
  }

  if (amountsMasked.value) {
    return `${position.code} · ${marketLabels[position.market]}`
  }

  if (position.realizedProfit !== 0) {
    return `${position.code} · 浮盈 ${maskSignedMoney(position.holdingProfit)} / 已实现 ${maskSignedMoney(position.realizedProfit)}`
  }

  return `${position.code} · 持有浮盈 ${maskSignedMoney(position.holdingProfit)}`
}

function profitBarWidth(position: StockPosition): string {
  const max = maxAbsProfit.value
  const profit = Math.abs(positionTotalProfit(position))
  if (max <= 0 || profit === 0) return '0%'
  const pct = Math.max(8, Math.round((profit / max) * 100))
  return `${pct}%`
}

function profitBarClass(position: StockPosition): string {
  const profit = positionTotalProfit(position)
  if (profit > 0) return 'bar-gain'
  if (profit < 0) return 'bar-loss'
  return ''
}

function openDetail(position: StockPosition): void {
  selectedPosition.value = position
}

function closeDetail(): void {
  selectedPosition.value = null
}

function goBack(): void {
  navigateBack(router, { name: 'stocks' })
}
</script>

<template>
  <main class="page stock-pnl-page with-nav">
    <header class="pnl-header asset-page-header">
      <BackButton @back="goBack" />
      <div class="pnl-title">
        <h1>股票盈亏</h1>
      </div>
    </header>

    <LoadingState v-if="isLoading && !overview" variant="hero" label="正在读取股票盈亏" />
    <LoadingState v-if="isLoading && !overview" variant="list" :rows="4" label="正在读取标的明细" />

    <section v-else-if="errorMessage && !overview" class="state">
      <p>{{ errorMessage }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="loadOverview">
        重新加载
      </LoadingButton>
    </section>

    <template v-else-if="overview">
      <section class="pnl-hero investment-hero">
        <p class="hero-label">
          累计总收益
          <span class="hero-tag">含已清仓</span>
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance" :class="privateTone(totalProfit)">
          {{ amountsMasked && totalProfit !== null ? maskedValue : maskSignedMoney(totalProfit) }}
        </h2>
        <p class="hero-meta">
          共 {{ pnlSummary.totalCount }} 只标的
          <template v-if="!amountsMasked && pnlSummary.totalCount > 0">
            · 盈 {{ pnlSummary.winCount }} / 亏 {{ pnlSummary.lossCount }}
            <template v-if="pnlSummary.winRate !== null"> · 胜率 {{ pnlSummary.winRate.toFixed(1) }}%</template>
          </template>
        </p>
        <div class="pnl-split" role="group" aria-label="收益构成">
          <div>
            <span>持有中浮盈</span>
            <b :class="privateTone(overview.holdingProfit)">
              {{ amountsMasked ? maskedValue : maskSignedMoney(overview.holdingProfit) }}
            </b>
          </div>
          <div>
            <span>已实现收益（清仓与减仓）</span>
            <b :class="privateTone(overview.realizedProfit)">
              {{ amountsMasked ? maskedValue : maskSignedMoney(overview.realizedProfit) }}
            </b>
          </div>
        </div>
      </section>

      <p v-if="allPositions.length > 0 && (!overview.historyConfirmed || !overview.hasEffectiveQuotes)" class="hint">
        部分持仓的日期或行情依据不足，当前估值为缓存值。
      </p>

      <section v-if="allPositions.length === 0" class="empty-pnl">
        <p>还没有股票盈亏记录，买入或录入持仓后会在这里汇总。</p>
      </section>

      <template v-else>
        <section v-if="showHighlights" class="pnl-highlights" aria-label="最赚与最亏标的">
          <button
            v-if="pnlSummary.bestPosition"
            type="button"
            class="highlight-card"
            @click="openDetail(pnlSummary.bestPosition)"
          >
            <span class="highlight-label">最赚标的</span>
            <span class="highlight-stock">
              <strong>{{ pnlSummary.bestPosition.name }}</strong>
              <span class="status-pill" :class="{ holding: pnlSummary.bestPosition.shares > 0 }">
                {{ pnlSummary.bestPosition.shares > 0 ? '持有中' : '已清仓' }}
              </span>
            </span>
            <b class="highlight-value amount-gain">
              {{ maskSignedMoney(positionTotalProfit(pnlSummary.bestPosition)) }}
            </b>
          </button>

          <button
            v-if="pnlSummary.worstPosition"
            type="button"
            class="highlight-card"
            @click="openDetail(pnlSummary.worstPosition)"
          >
            <span class="highlight-label">最亏标的</span>
            <span class="highlight-stock">
              <strong>{{ pnlSummary.worstPosition.name }}</strong>
              <span class="status-pill" :class="{ holding: pnlSummary.worstPosition.shares > 0 }">
                {{ pnlSummary.worstPosition.shares > 0 ? '持有中' : '已清仓' }}
              </span>
            </span>
            <b class="highlight-value amount-loss">
              {{ maskSignedMoney(positionTotalProfit(pnlSummary.worstPosition)) }}
            </b>
          </button>
        </section>

        <section class="pnl-section">
          <div class="pnl-controls">
            <div class="sort-row" role="group" aria-label="标的状态筛选">
              <button
                v-for="option in statusOptions"
                :key="option.value"
                type="button"
                class="sort-chip"
                :class="{ active: statusFilter === option.value }"
                :aria-pressed="statusFilter === option.value"
                @click="statusFilter = option.value"
              >{{ option.label }}</button>
            </div>
            <div v-if="!amountsMasked" class="sort-row" role="group" aria-label="盈亏排序">
              <button
                v-for="option in sortOptions"
                :key="option.value"
                type="button"
                class="sort-chip"
                :class="{ active: sortMode === option.value }"
                :aria-pressed="sortMode === option.value"
                @click="sortMode = option.value"
              >{{ option.label }}</button>
            </div>
          </div>

          <div v-if="filteredPositions.length" class="pnl-list">
            <button
              v-for="position in filteredPositions"
              :key="position.id"
              type="button"
              class="pnl-row"
              @click="openDetail(position)"
            >
              <span class="pnl-row-top">
                <span class="pnl-main">
                  <span class="pnl-name">
                    <strong>{{ position.name }}</strong>
                    <span class="status-pill" :class="{ holding: position.shares > 0 }">
                      {{ position.shares > 0 ? '持有中' : '已清仓' }}
                    </span>
                  </span>
                  <small class="pnl-sub">{{ positionBreakdownText(position) }}</small>
                </span>
                <span class="pnl-side">
                  <b :class="privateTone(positionTotalProfit(position))">
                    {{ amountsMasked ? maskedValue : maskSignedMoney(positionTotalProfit(position)) }}
                  </b>
                  <small>{{ position.shares > 0 ? '累计总收益' : '已实现收益' }}</small>
                </span>
              </span>
              <span v-if="!amountsMasked && positionTotalProfit(position) !== 0" class="bar-track" aria-hidden="true">
                <span
                  class="bar-fill"
                  :class="profitBarClass(position)"
                  :style="{ width: profitBarWidth(position) }"
                />
              </span>
            </button>
          </div>
          <p v-else class="hint">{{ emptyFilterText }}</p>
        </section>
      </template>
    </template>

    <BottomSheet
      :open="selectedPosition !== null"
      :title="selectedPosition?.name ?? '股票详情'"
      :subtitle="selectedPosition ? `${marketLabels[selectedPosition.market]} · ${selectedPosition.code}` : ''"
      @close="closeDetail"
    >
      <template v-if="selectedPosition">
        <div class="detail-metrics">
          <div>
            <span>累计总收益</span>
            <b :class="privateTone(positionTotalProfit(selectedPosition))">
              {{ amountsMasked ? maskedValue : maskSignedMoney(positionTotalProfit(selectedPosition)) }}
            </b>
          </div>
          <div>
            <span>已实现收益</span>
            <b :class="privateTone(selectedPosition.realizedProfit)">
              {{ amountsMasked ? maskedValue : maskSignedMoney(selectedPosition.realizedProfit) }}
            </b>
          </div>
          <div>
            <span>持有浮盈</span>
            <b :class="privateTone(selectedPosition.holdingProfit)">
              {{ amountsMasked ? maskedValue : maskSignedMoney(selectedPosition.holdingProfit) }}
            </b>
          </div>
          <div>
            <span>当前状态</span>
            <b>{{ selectedPosition.shares > 0 ? '持有中' : '已清仓' }}</b>
          </div>
        </div>
        <div class="detail-lines">
          <div><span>持有数量</span><b>{{ privateShares(selectedPosition.shares) }} 股</b></div>
          <div><span>持仓成本</span><b>{{ maskMoney(selectedPosition.cost) }}</b></div>
          <div><span>平均成本</span><b>{{ positionAverageCostText(selectedPosition) }}</b></div>
          <div v-if="selectedPosition.shares > 0">
            <span>总收益率</span>
            <b :class="privateTone(positionTotalRate(selectedPosition))">{{ privateRate(positionTotalRate(selectedPosition)) }}</b>
          </div>
          <div><span>行情日期</span><b>{{ formatBusinessDate(selectedPosition.priceDate) }}</b></div>
        </div>
        <div class="section-head"><h2>该股票记录</h2></div>
        <InvestmentActivityList v-if="detailActivityRows.length" :rows="detailActivityRows" :amounts-masked="amountsMasked" />
        <p v-else class="hint">这只股票还没有交易记录。</p>
      </template>
    </BottomSheet>

    <AppNav />
  </main>
</template>

<style scoped>
.stock-pnl-page {
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.pnl-header {
  display: flex;
  align-items: center;
  gap: 11px;
  margin-bottom: 16px;
}

.pnl-title {
  min-width: 0;
}

.pnl-title h1 {
  margin: 0;
  font-size: var(--text-title3);
  font-weight: 700;
  letter-spacing: -0.3px;
}

.pnl-split {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-3);
  margin-top: var(--space-4);
  padding-top: var(--space-3);
  border-top: 1px solid var(--color-hero-border);
}

.pnl-split > div + div {
  padding-inline-start: var(--space-3);
  border-inline-start: 1px solid var(--color-hero-border);
}

.pnl-split span {
  display: block;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-normal);
}

.pnl-split b {
  display: block;
  margin-top: var(--space-1);
  font-size: var(--text-subhead);
  font-weight: 600;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
}

.pnl-highlights {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
  gap: 10px;
  margin-top: 14px;
}

.highlight-card {
  display: flex;
  flex-direction: column;
  gap: 5px;
  padding: 14px 16px;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  color: inherit;
  text-align: left;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .highlight-card:hover {
    background: var(--color-bg-subtle);
  }
}

.highlight-card:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
}

.highlight-label {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.highlight-stock {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}

.highlight-stock strong {
  overflow: hidden;
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.highlight-value {
  font-size: 1.0625rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
}

.pnl-section {
  margin-top: 20px;
}

.pnl-controls {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
  margin-bottom: 12px;
}

.sort-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
}

.sort-chip {
  min-height: 34px;
  padding: 0 13px;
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

.sort-chip:active {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.sort-chip.active {
  background: var(--color-brand);
  color: var(--color-on-brand);
  font-weight: 600;
}

.pnl-list {
  overflow: hidden;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.pnl-row {
  display: flex;
  flex-direction: column;
  gap: 10px;
  width: 100%;
  padding: 15px 18px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: inherit;
  text-align: left;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.pnl-row:last-child {
  border-bottom: 0;
}

@media (hover: hover) and (pointer: fine) {
  .pnl-row:hover {
    background: var(--color-bg-subtle);
  }
}

.pnl-row:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
}

.pnl-row-top {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
}

.pnl-main,
.pnl-side {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.pnl-main {
  flex: 1;
}

.pnl-side {
  align-items: flex-end;
  flex: 0 0 auto;
}

.pnl-name {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}

.pnl-name strong {
  overflow: hidden;
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.status-pill {
  flex-shrink: 0;
  padding: 2px 7px;
  border-radius: var(--radius-pill);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: 0.6875rem;
  font-weight: 500;
}

.status-pill.holding {
  background: var(--color-brand-soft);
  color: var(--color-brand);
}

.pnl-sub,
.pnl-side small {
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-overflow: ellipsis;
  white-space: nowrap;
  font-variant-numeric: tabular-nums;
}

.pnl-side b {
  color: var(--color-text-primary);
  font-size: 1rem;
  font-weight: 700;
  letter-spacing: -0.02em;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.bar-track {
  display: block;
  width: 100%;
  height: 4px;
  overflow: hidden;
  border-radius: var(--radius-pill);
  background: var(--color-bg-subtle);
}

.bar-fill {
  display: block;
  height: 100%;
  border-radius: var(--radius-pill);
  transition: width var(--motion-feedback) var(--ease-move);
}

.bar-gain {
  background: var(--color-finance-gain);
}

.bar-loss {
  background: var(--color-finance-loss);
}

.empty-pnl {
  margin-top: 20px;
  padding: 28px 18px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  text-align: center;
}

.empty-pnl p {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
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
  margin: 22px 0 12px;
}

.section-head h2 {
  margin: 0;
  font-size: 1rem;
  font-weight: 700;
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
  padding-bottom: 10px;
  border-bottom: 1px solid var(--color-border-subtle);
}

.detail-lines > div:last-child {
  padding-bottom: 0;
  border-bottom: 0;
}

.detail-lines b {
  color: var(--color-text-primary);
  font-size: 0.875rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}
</style>
