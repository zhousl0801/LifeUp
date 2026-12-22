<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import type { CapitalYearRow } from '../types/capital'
import { MaskedMoney, amountTone, formatMoney, formatSignedMoney } from '../utils/format'

const props = defineProps<{
  years: CapitalYearRow[]
  etaMonth: string | null
  targetAmount: number | null
  amountsMasked: boolean
  isFireMode?: boolean
  embedded?: boolean
}>()

const open = shallowRef(false)
const expanded = ref<number[]>([])

const rows = computed<CapitalYearRow[]>(() => {
  const visible = props.years.slice(0, 10)
  const goalYear = props.etaMonth ? Number(props.etaMonth.slice(0, 4)) : null
  const hasGoal = visible.some((row) => row.isGoalYear)
  const lastYear = visible[visible.length - 1]?.year ?? 0

  if (props.targetAmount !== null && goalYear !== null && !hasGoal && goalYear > lastYear) {
    return [
      ...visible,
      {
        year: goalYear,
        yearEndCapital: props.targetAmount,
        netSavings: 0,
        providentDeposit: 0,
        return: 0,
        total: 0,
        isGoalYear: true
      }
    ]
  }

  return visible
})

function isExpanded(year: number): boolean {
  return expanded.value.includes(year)
}

function toggle(year: number): void {
  expanded.value = isExpanded(year)
    ? expanded.value.filter((item) => item !== year)
    : [...expanded.value, year]
}

function amount(value: number): string {
  return props.amountsMasked ? MaskedMoney : formatMoney(value)
}

function signed(value: number): string {
  return props.amountsMasked ? MaskedMoney : formatSignedMoney(value)
}
</script>

<template>
  <section v-if="rows.length" :class="embedded ? 'yearly-embedded' : 'capital-card'">
    <button
      type="button"
      class="table-toggle"
      :aria-expanded="open"
      @click="open = !open"
    >
      <span>{{ open ? '收起年度明细' : '查看年度明细' }}</span>
      <span class="toggle-chev" :class="{ open }" aria-hidden="true">⌄</span>
    </button>

    <Transition name="collapse-reveal">
      <div v-if="open" class="rows">
        <div v-for="row in rows" :key="row.year" class="year-row" :class="{ goal: row.isGoalYear }">
          <button
            type="button"
            class="row-main"
            :aria-expanded="isExpanded(row.year)"
            @click="toggle(row.year)"
          >
            <span class="year">{{ row.year }}</span>
            <span class="cap">
              {{ amount(row.yearEndCapital) }}
              <span v-if="row.isGoalYear" class="badge">达成</span>
            </span>
            <span class="delta" :class="amountsMasked ? '' : amountTone(row.total)">{{ row.isGoalYear && row.total === 0 ? '—' : signed(row.total) }}</span>
            <span class="chev" :class="{ open: isExpanded(row.year) }" aria-hidden="true">⌄</span>
          </button>

          <Transition name="collapse-reveal">
            <div v-if="isExpanded(row.year)" class="details">
              <span>净储蓄 <b>{{ amount(row.netSavings) }}</b></span>
              <span>公积金缴存 <b>{{ amount(row.providentDeposit) }}</b></span>
              <span>投资收益 <b>{{ amount(row.return) }}</b></span>
              <template v-if="isFireMode && row.passiveMonthlyCashflow != null">
                <span>年末每月可提取 <b>{{ amountsMasked ? '••••' : `¥${formatMoney(row.passiveMonthlyCashflow)}/月` }}</b></span>
                <span v-if="row.freedomPercent != null">自由度 <b>{{ row.freedomPercent.toFixed(1) }}%</b></span>
              </template>
              <span class="detail-note">净储蓄含年终奖</span>
            </div>
          </Transition>
        </div>
      </div>
    </Transition>
  </section>
</template>

<style scoped>
.yearly-embedded {
  margin-top: 2px;
  padding-top: 2px;
  border-top: 1px solid var(--color-border-subtle);
  font-variant-numeric: tabular-nums;
}

.capital-card {
  font-variant-numeric: tabular-nums;
  margin-top: 14px;
  padding: 6px 17px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.table-toggle {
  display: flex;
  align-items: center;
  justify-content: space-between;
  width: 100%;
  min-height: var(--touch-target);
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.toggle-chev {
  display: inline-block;
  color: var(--color-text-secondary);
  font-size: 13px;
  transition: transform var(--motion-feedback) var(--ease-move);
}

.toggle-chev.open {
  transform: rotate(180deg);
}

.rows {
  padding-bottom: 6px;
}

.year-row {
  border-top: 1px solid var(--color-border-subtle);
}

.year-row:first-child {
  border-top: 0;
}

.year-row.goal {
  margin: 2px 0;
  border-top: 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  box-shadow: inset 3px 0 0 var(--color-brand);
}

.row-main {
  display: grid;
  grid-template-columns: 48px 1fr auto 18px;
  gap: 8px;
  align-items: center;
  width: 100%;
  min-height: 44px;
  padding: 6px 4px;
  border: 0;
  border-radius: var(--radius-control);
  background: none;
  color: var(--color-text-primary);
  text-align: left;
  transition: background-color var(--motion-press-out) var(--ease-settle);
}

@media (hover: hover) and (pointer: fine) {
  .row-main:hover {
    background: var(--color-bg-hover);
  }
}

.row-main:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
}

.year {
  color: var(--color-text-secondary);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
}

.cap {
  font-size: 14px;
  font-variant-numeric: tabular-nums;
  font-weight: 600;
}

.delta {
  color: var(--color-text-secondary);
  font-size: 12px;
  font-variant-numeric: tabular-nums;
  font-weight: 500;
  text-align: right;
  white-space: nowrap;
}

.badge {
  display: inline-block;
  margin-left: 6px;
  padding: 2px 7px;
  border-radius: var(--radius-pill);
  background: var(--color-btn-primary-bg);
  color: var(--color-btn-primary-fg);
  font-size: 10px;
  font-weight: 600;
}

.chev {
  display: inline-block;
  color: var(--color-text-secondary);
  font-size: 12px;
  text-align: center;
  transition: transform var(--motion-feedback) var(--ease-move);
}

.chev.open {
  transform: rotate(180deg);
}

@media (prefers-reduced-motion: reduce) {
  .chev,
  .toggle-chev {
    transition: none;
  }
}

.details {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 14px;
  padding: 0 4px 9px 52px;
  color: var(--color-text-secondary);
  font-size: 11px;
}

.details b {
  margin-left: 3px;
  color: var(--color-text-primary);
  font-variant-numeric: tabular-nums;
}

.detail-note {
  width: 100%;
  color: var(--color-text-secondary);
}
</style>
