<script setup lang="ts">
import Decimal from 'decimal.js'
import { computed } from 'vue'
import { RouterLink } from 'vue-router'
import AppIcon from './AppIcon.vue'
import LoadingButton from './LoadingButton.vue'
import { amountTone, calculatePercent, formatMoney, formatPercent, formatSignedMoney, MaskedMoney, sumAmounts } from '../utils/format'
import type { AssetChange, AssetKey, LedgerOverview } from '../types/ledger'

interface DistributionRow {
  key: AssetKey
  label: string
  icon: string
  to: string
  amount: number | null
  configured: boolean
  notHeld: boolean
  note: string
  noteAmount?: number | null
  change: AssetChange | null
  percent: number | null
}

const props = defineProps<{
  overview: LedgerOverview
  changes?: AssetChange[]
  comparable?: boolean
  changeScope?: 'day' | 'month'
  cards?: boolean
  amountsMasked?: boolean
  editable?: boolean
  busyKey?: AssetKey | null
}>()

const emit = defineEmits<{ toggleNotHeld: [key: AssetKey, notHeld: boolean] }>()

const rows = computed<DistributionRow[]>(() => {
  const ledger = props.overview
  const changeByKey = new Map((props.changes ?? []).map((item) => [item.assetType, item]))
  const recordedTotal = sumAmounts([ledger.cash, ledger.providentFund, ledger.fund, ledger.gold, ledger.stock]
    .filter((asset) => asset.isConfigured && !asset.notHeld && asset.amount !== null)
    .map(asset => asset.amount ?? 0))
  const percentOf = (amount: number | null): number | null =>
    amount === null || recordedTotal <= 0 ? null : amount / recordedTotal * 100

  return [
    {
      key: 'cash',
      label: '现金',
      icon: 'cash',
      to: '/cash',
      amount: ledger.cash.amount,
      configured: true,
      notHeld: false,
      note: ledger.month.hasRecords ? '本月结余' : '统一账户余额',
      noteAmount: ledger.month.hasRecords ? ledger.month.surplus : null,
      change: changeByKey.get('cash') ?? null,
      percent: percentOf(ledger.cash.amount)
    },
    {
      key: 'fund',
      label: '基金',
      icon: 'chart',
      to: '/funds',
      amount: ledger.fund.amount,
      configured: ledger.fund.isConfigured,
      notHeld: ledger.fund.notHeld,
      note: ledger.fund.note ?? '尚未录入',
      change: changeByKey.get('fund') ?? null,
      percent: percentOf(ledger.fund.amount)
    },
    {
      key: 'stock',
      label: '股票',
      icon: 'stock',
      to: '/stocks',
      amount: ledger.stock.amount,
      configured: ledger.stock.isConfigured,
      notHeld: ledger.stock.notHeld,
      note: ledger.stock.note ?? '尚未录入',
      change: changeByKey.get('stock') ?? null,
      percent: percentOf(ledger.stock.amount)
    },
    {
      key: 'providentFund',
      label: '公积金',
      icon: 'home',
      to: '/provident',
      amount: ledger.providentFund.amount,
      configured: ledger.providentFund.isConfigured,
      notHeld: ledger.providentFund.notHeld,
      note: ledger.providentFund.note ?? '尚未录入',
      change: changeByKey.get('providentFund') ?? null,
      percent: percentOf(ledger.providentFund.amount)
    },
    {
      key: 'gold',
      label: '贵金属',
      icon: 'gold',
      to: '/gold',
      amount: ledger.gold.amount,
      configured: ledger.gold.isConfigured,
      notHeld: ledger.gold.notHeld,
      note: ledger.gold.note ?? '尚未录入',
      change: changeByKey.get('gold') ?? null,
      percent: percentOf(ledger.gold.amount)
    }
  ]
})

const cardRows = computed(() => rows.value.filter((row) => !row.notHeld))
const hiddenNotHeldRows = computed(() => rows.value.filter((row) => row.notHeld))

const barSegments = computed(() => rows.value
  .filter((row) => row.configured && !row.notHeld && row.amount !== null && row.amount > 0)
  .map((row) => ({ key: row.key, width: row.percent ?? 0 })))

const changePeriodLabel = computed(() => props.changeScope === 'day' ? '当日' : '本月')
const changePrefix = computed(() => props.changeScope === 'day' ? '较昨日' : '较上月')
const wholeYuan = new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 0 })


const barLabel = computed(() => {
  const parts = rows.value
    .filter((row) => row.configured && !row.notHeld && row.percent !== null)
    .map((row) => `${row.label} ${row.percent!.toFixed(1)}%`)

  return parts.length ? `资产占比：${parts.join('、')}` : '暂无可计算资产占比'
})

function amountLabel(row: DistributionRow, masked = false): string {
  if (row.notHeld) {
    return '不持有'
  }

  if (!row.configured) {
    return '暂未录入'
  }

  if (row.amount === null) return '依据不足'

  return masked ? MaskedMoney : `¥${formatMoney(row.amount)}`
}

function cardAmountLabel(row: DistributionRow): string {
  if (props.amountsMasked || !row.configured || row.amount === null || Math.abs(row.amount) < 1_000_000) {
    return amountLabel(row, props.amountsMasked)
  }

  const useYi = Math.abs(row.amount) >= 100_000_000
  const value = new Decimal(row.amount).div(useYi ? 100_000_000 : 10_000).toDecimalPlaces(2)
  return `约¥${value}${useYi ? '亿' : '万'}`
}

function cardChangeValue(row: DistributionRow): string {
  const amount = props.comparable === false ? null : row.change?.change
  return maskedValue(amount, formatSignedMoney)
}

function changeLabel(row: DistributionRow, showPeriod = true): string {
  if (row.notHeld) {
    return '不持有'
  }

  if (!row.configured) {
    return ''
  }

  if (row.change?.isNew) {
    return `${props.changeScope === 'day' ? '当日' : '本月'}新增`
  }

  const amount = props.comparable === false ? null : row.change?.change
  const label = maskedValue(amount, formatSignedMoney)
  return showPeriod ? `${changePrefix.value} ${label}` : label
}

function changePercentLabel(row: DistributionRow): string {
  const percent = props.comparable === false
    ? null
    : calculatePercent(row.change?.change, row.change?.baselineAmount)
  return maskedValue(percent, formatPercent)
}

function maskedValue(value: number | null | undefined, format: (amount: number) => string): string {
  if (value == null) return '—'
  return props.amountsMasked ? '••••' : format(value)
}

function changeTone(row: DistributionRow): string {
  if (props.amountsMasked || row.notHeld || !row.configured || row.change?.isNew || props.comparable === false || row.change?.change == null) {
    return ''
  }

  return amountTone(row.change.change)
}
</script>

<template>
  <section class="distribution" :class="{ 'distribution-cards': cards }">
    <h2 v-if="!cards" class="distribution-head">资产分布</h2>

    <div v-if="cards" class="asset-cards">
      <article
        v-for="row in cardRows"
        :key="row.key"
        class="distribution-card"
        :class="`card-${row.key}`"
        :aria-label="`${row.label}资产`"
      >
        <div class="card-content">
          <div class="card-heading">
            <h3><AppIcon :name="row.icon" />{{ row.label }}</h3>
            <div v-if="row.configured && !row.notHeld && row.percent !== null" class="card-share">
              <span class="sr-only">资产占比</span>
              <strong>{{ amountsMasked ? '••••' : `${row.percent.toFixed(1)}%` }}</strong>
            </div>
          </div>
          <strong class="card-balance">{{ cardAmountLabel(row) }}</strong>
          <div class="card-footer" :class="{ 'card-footer--configured': row.configured && !row.notHeld }">
            <div
              v-if="row.configured && !row.notHeld"
              class="card-note"
              role="group"
              :aria-label="row.key === 'providentFund' ? '本月公积金缴存和提取' : `${changePeriodLabel}变化`"
            >
              <template v-if="row.key === 'providentFund'">
                <span class="card-note-pair">
                  <span class="card-note-label">本月缴存</span>{{ ' ' }}<span class="card-note-value">{{ maskedValue(overview.month.providentDeposit, wholeYuan.format) }}</span>
                </span>
                <span class="card-note-pair">
                  <span class="card-note-label">本月提取</span>{{ ' ' }}<span class="card-note-value">{{ maskedValue(overview.month.providentWithdrawal, wholeYuan.format) }}</span>
                </span>
              </template>
              <template v-else>
                <span v-if="row.change?.isNew" class="card-note-line">{{ changePeriodLabel }}新增</span>
                <span v-else class="card-note-pair">
                  <span class="card-note-label">{{ changePeriodLabel }}</span>{{ ' ' }}<span class="card-note-value">{{ cardChangeValue(row) }}</span>
                </span>
                <span class="card-note-percent">{{ changePercentLabel(row) }}</span>
              </template>
            </div>
            <RouterLink
              :to="row.to"
              class="card-link"
              :class="{ 'card-link--configured': row.configured && !row.notHeld }"
              :aria-label="row.configured ? `查看${row.label}详情，${amountLabel(row, amountsMasked)}` : `录入${row.label}`"
            >
              <span :class="{ 'sr-only': row.configured }">{{ row.configured ? '详情' : '录入' }}</span> <AppIcon name="chevron" />
            </RouterLink>
          </div>
        </div>
      </article>
    </div>
    <p v-if="cards && hiddenNotHeldRows.length" class="hidden-assets-note">
      已隐藏不持有的资产（{{ hiddenNotHeldRows.map(row => row.label).join('、') }}）·
      <RouterLink to="/assets">管理 ›</RouterLink>
    </p>

    <div v-if="!cards && !amountsMasked" class="ratio-bar" role="img" :aria-label="barLabel">
      <span
        v-for="segment in barSegments"
        :key="segment.key"
        class="ratio-segment"
        :class="`type-${segment.key}`"
        :style="{ width: `${segment.width}%` }"
      />
      <span v-if="!barSegments.length" class="ratio-empty" />
    </div>

    <ul v-if="!cards" class="asset-list">
      <li
        v-for="(row, index) in rows"
        :key="row.key"
        class="asset-row stagger-item"
        :class="{ muted: row.notHeld }"
        :style="{ '--stagger': Math.min(index, 8) }"
      >
        <RouterLink v-if="row.configured && !row.notHeld" :to="row.to" class="asset-link">
          <span class="asset-main">
            <span class="asset-title">
              <i class="dot" :class="`type-${row.key}`" />
              <b>{{ row.label }}</b>
            </span>
            <small v-if="!amountsMasked || row.key === 'cash'">
              {{ row.note }}<template v-if="row.noteAmount != null">&nbsp;<span :class="amountsMasked ? '' : amountTone(row.noteAmount)">{{ amountsMasked ? '••••' : formatSignedMoney(row.noteAmount) }}</span></template>
            </small>
          </span>
          <span class="asset-side">
            <b class="asset-amount">
              {{ amountLabel(row, amountsMasked) }}
            </b>
            <small><span :class="changeTone(row)">{{ changeLabel(row) }}</span></small>
          </span>
          <span class="asset-percent">
            <span>{{ row.percent === null ? '—' : amountsMasked ? '••••' : `${row.percent.toFixed(1)}%` }}</span>
            <AppIcon class="row-chevron" name="chevron" />
          </span>
        </RouterLink>

        <div v-else class="asset-link static">
          <span class="asset-main">
            <span class="asset-title">
              <i class="dot" :class="`type-${row.key}`" />
              <b>{{ row.label }}</b>
            </span>
            <small>{{ row.notHeld ? '已标记不持有' : '还没有记录' }}</small>
          </span>
          <span class="asset-side">
            <b class="asset-amount muted-text">{{ amountLabel(row) }}</b>
          </span>
          <span v-if="editable" class="row-actions">
            <RouterLink v-if="!row.notHeld" :to="row.to" class="row-action">添加</RouterLink>
            <LoadingButton
              class="row-action subtle"
              :loading="busyKey === row.key"
              loading-label="处理中…"
              @click="emit('toggleNotHeld', row.key, !row.notHeld)"
            >{{ row.notHeld ? '恢复' : '不持有' }}</LoadingButton>
          </span>
          <RouterLink v-else-if="!row.notHeld" :to="row.to" class="row-action">添加</RouterLink>
          <span v-else class="asset-percent">—</span>
        </div>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.distribution {
  margin-bottom: 24px;
  padding: var(--card-padding);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.distribution-head {
  margin: 0 0 14px;
  font-size: 1.125rem;
  font-weight: 700;
  letter-spacing: -0.3px;
}

.distribution-cards {
  padding: 0;
  background: transparent;
  box-shadow: none;
}

.asset-cards {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-3);
}

.hidden-assets-note {
  margin: 10px 4px 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-align: center;
}

.hidden-assets-note a {
  color: var(--color-brand);
  font-weight: 600;
  text-decoration: none;
}

.distribution-card:first-child {
  grid-column: 1 / -1;
}

.distribution-card {
  min-width: 0;
  border: 1px solid var(--color-asset-card-border);
  border-radius: var(--radius-card);
  background: var(--color-asset-card-bg);
  color: var(--color-asset-card-text);
}

.card-cash { --card-accent: var(--color-asset-accent-cash); }
.card-fund { --card-accent: var(--color-asset-accent-fund); }
.card-stock { --card-accent: var(--color-asset-accent-stock); }
.card-providentFund { --card-accent: var(--color-asset-accent-provident); }
.card-gold { --card-accent: var(--color-asset-accent-gold); }

.card-content {
  --card-pad-x: 13px;
  --card-pad-bottom: 10px;
  position: relative;
  container-type: inline-size;
  display: grid;
  grid-template-rows: auto auto 1fr;
  gap: 5px;
  box-sizing: border-box;
  height: 100%;
  padding: 13px var(--card-pad-x) var(--card-pad-bottom);
}

.distribution-card:first-child .card-content {
  --card-pad-x: 16px;
  padding: 14px var(--card-pad-x) var(--card-pad-bottom);
}

.card-heading,
.card-footer {
  display: flex;
  justify-content: space-between;
  gap: 6px;
}

.card-heading {
  align-items: center;
  flex-wrap: wrap;
}

.card-heading h3 {
  display: flex;
  align-items: center;
  gap: 6px;
  margin: 0;
  font-size: .875rem;
  white-space: nowrap;
}

.distribution-card:first-child .card-heading h3 {
  gap: 7px;
  font-size: .9375rem;
}

.card-heading h3 .app-icon {
  flex-shrink: 0;
  width: 17px;
  height: 17px;
  color: var(--card-accent);
}

.distribution-card:first-child .card-heading h3 .app-icon {
  width: 18px;
  height: 18px;
}

.card-share strong {
  color: var(--color-asset-card-note);
  font-size: .75rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}

.card-balance {
  font-family: var(--font-numeric);
  font-size: clamp(.875rem, 13.4cqi, 1.25rem);
  font-variant-numeric: tabular-nums;
  line-height: 1.2;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.distribution-card:first-child .card-balance {
  font-size: clamp(1.375rem, 5.5vw, 1.6875rem);
}

.card-footer {
  display: flex;
  align-items: flex-end;
  min-height: 32px;
}

.card-footer--configured {
  gap: 0;
}

.card-note {
  display: grid;
  gap: 2px;
  flex: 1;
  min-width: 0;
  color: var(--color-asset-card-note);
  font-size: .75rem;
  font-variant-numeric: tabular-nums;
  line-height: 1.3;
}

.card-note-line,
.card-note-percent {
  min-width: 0;
  overflow-wrap: anywhere;
}

.card-note-pair {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  column-gap: 0.25em;
  min-width: 0;
}

.card-note-label {
  flex-shrink: 0;
  white-space: nowrap;
}

.card-note-value {
  min-width: 0;
  overflow-wrap: anywhere;
}

.card-note > :last-child {
  padding-inline-end: 13px;
}

.card-link {
  display: inline-flex;
  align-items: center;
  flex-shrink: 0;
  gap: 1px;
  margin-inline-start: auto;
  min-height: 32px;
  color: var(--card-accent);
  font-size: .75rem;
  text-decoration: none;
  white-space: nowrap;
  transition: opacity var(--motion-fast) ease;
}

.card-link .app-icon {
  width: 14px;
  height: 14px;
}

.card-link--configured {
  position: static;
  min-height: 0;
  margin-inline-start: 0;
}

.card-link--configured .app-icon {
  position: absolute;
  inset-inline-end: calc(var(--card-pad-x) - 2px);
  inset-block-end: calc(var(--card-pad-bottom) + 2px);
  width: 12px;
  height: 12px;
}

@media (hover: hover) and (pointer: fine) {
  .card-link:hover {
    text-decoration: underline;
    text-underline-offset: 3px;
  }
}

.card-link:active {
  opacity: .7;
}

.card-link::after {
  position: absolute;
  inset: 0;
  content: '';
}

@media (max-width: 360px) {
  .distribution-card:not(:first-child) .card-content {
    --card-pad-x: 9px;
    padding: 12px var(--card-pad-x) var(--card-pad-bottom);
  }
}

@supports selector(:has(*)) {
  .card-link:focus-visible {
    outline: none;
    box-shadow: none;
  }
}

.distribution-card:has(.card-link:focus-visible) {
  outline: 2px solid var(--card-accent);
  outline-offset: 2px;
}

.ratio-bar {
  display: flex;
  gap: 4px;
  overflow: hidden;
  height: 8px;
  margin-bottom: 6px;
  border-radius: var(--radius-pill);
}

.ratio-segment {
  height: 100%;
  min-width: 2px;
  border-radius: var(--radius-pill);
}

.ratio-empty {
  width: 100%;
  border-radius: var(--radius-pill);
  background: var(--color-bg-subtle);
}

.dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
}

.type-cash {
  background: var(--color-chart-cash);
}

.type-providentFund {
  background: var(--color-chart-property);
}

.type-fund {
  background: var(--color-chart-investment);
}

.type-gold {
  background: var(--color-chart-receivable);
}

.type-stock {
  background: var(--color-chart-stock);
}

.asset-list {
  margin: 0;
  padding: 0;
  background: transparent;
  list-style: none;
}

.asset-row + .asset-row {
  border-top: 1px solid var(--color-border-subtle);
}

.asset-link {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto 58px;
  align-items: center;
  gap: 10px;
  padding: 14px 0;
  color: inherit;
  text-decoration: none;
  transition: opacity var(--motion-press-out) var(--ease-settle);
}

.asset-link:not(.static):active {
  opacity: 0.72;
  transition-duration: var(--motion-press-in);
}

.asset-link.static {
  grid-template-columns: minmax(0, 1fr) auto auto;
  column-gap: 12px;
}

.asset-link.static .asset-amount {
  font-size: 0.75rem;
  font-weight: 500;
}

.asset-main {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.asset-title {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 0.875rem;
}

.asset-title b {
  font-weight: 600;
}

.asset-main small {
  display: -webkit-box;
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.35;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}

.asset-side small {
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.asset-side {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: 4px;
}

.asset-amount {
  font-size: 0.875rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.asset-percent {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  justify-content: center;
  gap: 2px;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  text-align: right;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.asset-percent .row-chevron {
  width: 16px;
  height: 16px;
  color: var(--color-text-secondary);
}

.muted-text {
  color: var(--color-text-secondary);
  font-weight: 400;
}

.asset-row.muted .asset-title {
  color: var(--color-text-secondary);
}

.row-actions {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.row-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  box-sizing: border-box;
  min-height: var(--touch-target);
  padding: 0 12px;
  border: 0;
  border-radius: var(--radius-pill);
  background: var(--color-brand-soft);
  color: var(--color-brand);
  font-size: 0.75rem;
  font-weight: 600;
  line-height: 1;
  text-decoration: none;
  white-space: nowrap;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.row-action:active:not(:disabled) {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

@media (hover: hover) and (pointer: fine) {
  .row-action:hover {
    background: var(--color-brand-soft-hover);
  }
}

.row-action.subtle {
  padding: 0 10px;
  background: transparent;
  color: var(--color-text-secondary);
  font-weight: 500;
}

@media (hover: hover) and (pointer: fine) {
  .row-action.subtle:hover {
    background: var(--color-brand-soft);
    color: var(--color-brand);
  }
}

.row-action:focus-visible {
  outline: 2px solid var(--color-brand);
  outline-offset: 2px;
}

@media (max-width: 360px) {
  .asset-link,
  .asset-link.static {
    grid-template-columns: minmax(0, 1fr) auto;
  }

  .asset-percent {
    display: none;
  }

  .asset-link.static .row-actions {
    grid-column: 1 / -1;
    justify-self: end;
    margin-top: 2px;
  }
}
</style>
