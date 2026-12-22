<script setup lang="ts">
import Decimal from 'decimal.js'
import MonthlyReviewSheet from './MonthlyReviewSheet.vue'
import { computed } from 'vue'
import type { CapitalActualMonth } from '../types/capital'
import { amountTone, MaskedMoney, formatMoney, formatSignedMoney, subtractAmounts } from '../utils/format'

const props = defineProps<{
  actual: CapitalActualMonth
  amountsMasked: boolean
  isFireMode?: boolean
  fireBaselineMonthlyExpense?: number | null
}>()

const emit = defineEmits<{
  'open-change': []
}>()

const difference = computed(() => {
  if (props.actual.comparableChange === null) {
    return null
  }

  return subtractAmounts(props.actual.comparableChange, props.actual.expectedNetDeposit)
})

const actualText = computed(() => {
  if (props.actual.comparableChange === null) {
    return '—'
  }

  return props.amountsMasked
    ? MaskedMoney
    : formatSignedMoney(props.actual.comparableChange)
})

const expectedText = computed(() => props.amountsMasked
  ? MaskedMoney
  : formatSignedMoney(props.actual.expectedNetDeposit))

const diffText = computed(() => {
  if (difference.value === null) {
    return props.actual.note ?? '本月行情或资产依据不足'
  }

  const direction = difference.value >= 0 ? '多' : '少'
  const amount = props.amountsMasked ? '••••' : formatMoney(Math.abs(difference.value))

  return `比假设${direction} ${amount}${props.actual.note ? '，' + props.actual.note : ''}`
})
const fireExpense = computed(() => {
  const expense = props.actual.actualExpense
  const baseline = props.fireBaselineMonthlyExpense
  if (!props.isFireMode || expense == null || baseline == null || baseline <= 0) return null

  const expenseDecimal = new Decimal(expense)
  const baselineDecimal = new Decimal(baseline)
  const ratio = expenseDecimal.div(baselineDecimal)
  const percent = ratio.mul(100).toDecimalPlaces(1).toNumber()
  const fillRatio = Math.min(1, Math.max(0, ratio.toNumber()))
  const above = expenseDecimal.greaterThan(baselineDecimal)
  const amount = (value: number) => props.amountsMasked ? '••••' : `¥${formatMoney(value)}`
  const baselineText = props.amountsMasked ? amount(baseline) : `${amount(baseline)}/月`
  const overText = above ? amount(expenseDecimal.minus(baselineDecimal).toNumber()) : ''
  const statusText = props.amountsMasked
    ? '已隐藏'
    : above
      ? `高于 FIRE 基准 +${overText}（${percent}%）`
      : `占 ${percent}%`

  return {
    above,
    expenseText: amount(expense),
    baselineText,
    percent,
    fillRatio,
    statusText
  }
})
</script>

<template>
  <section class="capital-card">
    <div class="card-head">
      <span class="card-title">本月实际</span>
      <button type="button" class="link" @click="emit('open-change')">本月变化 ›</button>
    </div>

    <div class="actual">
      <div>
        <span class="k">同口径资产变化</span>
        <b class="v" :class="amountsMasked ? '' : amountTone(actual.comparableChange)">{{ actualText }}</b>
      </div>
      <div>
        <span class="k">按假设应净积累</span>
        <b class="v flat">{{ expectedText }}</b>
      </div>
      <p class="diff">{{ diffText }}</p>
      <div v-if="fireExpense" class="fire-expense" :class="{ 'is-above': !amountsMasked && fireExpense.above }">
        <div class="fire-expense-head">
          <span>本月支出</span>
          <b>{{ fireExpense.expenseText }}</b>
        </div>
        <div
          class="fire-expense-track"
          role="progressbar"
          aria-label="本月支出占 FIRE 月支出基准比例"
          aria-valuemin="0"
          aria-valuemax="100"
          :aria-valuenow="amountsMasked ? undefined : Math.min(100, fireExpense.percent)"
          :aria-valuetext="fireExpense.statusText"
        >
          <span
            v-if="!amountsMasked"
            class="fire-expense-fill"
            :style="{ transform: `scaleX(${fireExpense.fillRatio})` }"
          />
        </div>
        <div class="fire-expense-meta">
          <span>FIRE 月支出基准 {{ fireExpense.baselineText }}</span>
          <span class="fire-expense-status">{{ fireExpense.statusText }}</span>
        </div>
      </div>
    </div>
    <MonthlyReviewSheet />
  </section>
</template>

<style scoped>
.capital-card {
  margin-top: 14px;
  padding: 17px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.card-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  margin-bottom: 8px;
}

.card-title {
  font-size: var(--text-subhead);
  font-weight: 600;
  letter-spacing: -0.01em;
}

.link {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 4px 0;
  border: 0;
  background: none;
  color: var(--color-brand);
  font-size: 12px;
  font-weight: 500;
}

.actual {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px 14px;
}

.k {
  display: block;
  color: var(--color-text-secondary);
  font-size: 12px;
}

.v {
  display: block;
  margin-top: 2px;
  font-size: 21px;
  font-variant-numeric: tabular-nums;
  font-weight: 700;
  letter-spacing: -0.02em;
}

.v.flat {
  color: var(--color-text-primary);
}

.diff {
  grid-column: 1 / -1;
  margin: 2px 0 0;
  padding-top: 9px;
  border-top: 1px solid var(--color-border-subtle);
  color: var(--color-text-secondary);
  font-size: 12px;
}
.fire-expense {
  grid-column: 1 / -1;
  display: grid;
  gap: 6px;
  margin-top: 2px;
  padding-top: 10px;
  border-top: 1px solid var(--color-border-subtle);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-variant-numeric: tabular-nums;
  line-height: 1.45;
}

.fire-expense-head,
.fire-expense-meta {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 4px 8px;
}

.fire-expense-head b {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.fire-expense-track {
  overflow: hidden;
  height: 6px;
  border-radius: var(--radius-pill);
  background: var(--color-bg-subtle);
}

.fire-expense-fill {
  display: block;
  width: 100%;
  height: 100%;
  border-radius: var(--radius-pill);
  background: var(--color-brand);
  transform-origin: left center;
  transition: transform var(--motion-data) var(--ease-move);
}

.fire-expense.is-above .fire-expense-fill {
  background: var(--color-tint-amber-fg);
}

.fire-expense.is-above .fire-expense-status {
  color: var(--color-tint-amber-fg);
  font-weight: 600;
}

.capital-card :deep(.review-link) {
  display: flex;
  align-items: center;
  justify-content: space-between;
  width: 100%;
  margin: 10px 0 -6px;
  border-top: 1px solid var(--color-border-subtle);
  font-size: var(--text-footnote);
  font-weight: 500;
}

@media (prefers-reduced-motion: reduce) {
  .fire-expense-fill {
    transition: none;
  }
}
</style>
