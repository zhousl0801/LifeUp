<script setup lang="ts">
import Decimal from 'decimal.js'
import { computed, shallowRef, useId } from 'vue'
import type { CapitalCurrent, FireOverview, FireTrackMode } from '../types/capital'
import { formatCapitalAmount, formatMonthLabel } from '../utils/capital'
import AmountVisibilityButton from './AmountVisibilityButton.vue'
import GlassTrack from './GlassTrack.vue'
import LoadingButton from './LoadingButton.vue'

const props = defineProps<{
  fire: FireOverview
  current: CapitalCurrent
  currentLabel: string
  amountsMasked: boolean
  animateUpdates: boolean
  savingMode: FireTrackMode | null
}>()

const emit = defineEmits<{
  'switch-mode': [mode: FireTrackMode]
}>()

const trackModes = [
  { value: 'standard', label: '标准 FIRE' },
  { value: 'lean', label: 'Lean FIRE' }
] as const
const withdrawalInfoOpen = shallowRef(false)
const withdrawalInfoId = useId()
const active = computed(() => props.fire[props.fire.activeMode])
const modeLabel = computed(() => props.fire.activeMode === 'lean' ? 'Lean FIRE' : '标准 FIRE')
const horizon = computed(() => {
  const { status, etaMonth, monthsRemaining } = active.value
  switch (status) {
    case 'reached':
      return { title: '已达成 FIRE', note: '每月可提取已覆盖目标支出' }
    case 'noTarget':
      return { title: '待补充支出', note: '设置支出基准后开始测算' }
    case 'beyondHorizon':
      return { title: '100 年内难达成', note: '按当前收支与收益假设' }
    case 'depleted':
      return { title: '预计资产耗尽', note: '按当前收支与收益假设' }
    case 'unreachable':
      return { title: '当前假设下难达成', note: '调整收支与收益假设后重算' }
    default: {
      const remaining = monthsRemaining ?? 0
      const years = Math.floor(remaining / 12)
      const months = remaining % 12
      const duration = [years > 0 ? `${years} 年` : '', months > 0 ? `${months} 个月` : ''].filter(Boolean).join(' ')
      return {
        title: duration ? `还需 ${duration}` : '预计达成 FIRE',
        note: etaMonth ? `预计 ${formatMonthLabel(etaMonth)}自由` : null
      }
    }
  }
})
const coverageLabel = computed(() => props.current.coverageComplete ? '当前资产' : '已记录资产')
const withdrawalRateText = computed(() => `${new Decimal(props.fire.safeWithdrawalRatePercent).toString()}%`)
const withdrawalExplanation = computed(() => `按${coverageLabel.value} × 设定年提取率 ${withdrawalRateText.value} ÷ 12 估算，非实际收益。`)
const targetLabel = computed(() => active.value.status === 'noTarget' ? '—' : money(active.value.targetCapital, true))
const gapLabel = computed(() => active.value.status === 'noTarget' ? '待设基准' : money(active.value.monthlyCashflowGap))
const progressNumber = computed(() => {
  const rounded = new Decimal(active.value.progressPercent).toDecimalPlaces(1, Decimal.ROUND_HALF_UP)
  if (active.value.status === 'reached') {
    return rounded.toFixed(1)
  }

  if (rounded.gte(100)) {
    return '<100'
  }

  const barista = props.fire.milestones.find((item) => item.key === 'barista')
  if (barista && !barista.reached && rounded.eq(50)) {
    return '<50'
  }

  return rounded.toFixed(1)
})
const trackSummary = computed(() => `${modeLabel.value} 轨道，自由度 ${progressNumber.value}%，${horizon.value.title}`)

function money(value: number, compact = false): string {
  return formatCapitalAmount(value, props.amountsMasked, compact)
}
</script>

<template>
  <section class="fire-hero" aria-label="FIRE 自由度">
    <div class="fire-top">
      <div class="mode-switch" role="group" aria-label="FIRE 轨道">
        <LoadingButton
          v-for="mode in trackModes"
          :key="mode.value"
          class="mode-chip"
          :data-fire-mode="mode.value"
          :aria-pressed="fire.activeMode === mode.value"
          :aria-label="mode.label"
          :loading="savingMode === mode.value"
          :disabled="savingMode !== null"
          loading-label="切换中"
          @click="emit('switch-mode', mode.value)"
        >{{ mode.label }}</LoadingButton>
      </div>
      <AmountVisibilityButton class="fire-eye" />
    </div>

    <div class="freedom">
      <div>
        <span class="micro">财务自由度</span>
        <h2 class="freedom-value">{{ progressNumber }}<span>%</span></h2>
      </div>
      <div class="horizon">
        <strong>{{ horizon.title }}</strong>
        <span v-if="horizon.note" class="micro">{{ horizon.note }}</span>
      </div>
    </div>

    <GlassTrack
      mode="fire"
      :fire-milestones="fire.milestones"
      :progress-percent="active.progressPercent"
      :current-label="currentLabel"
      :eta-label="horizon.note"
      :years="[]"
      :milestones="[]"
      :status="active.status"
      :amounts-masked="amountsMasked"
      :animate-updates="animateUpdates"
      :ariaSummary="trackSummary"
    />

    <div class="fire-summary-well">
      <div class="summary-row">
        <div class="summary-cell">
          <span>{{ coverageLabel }}</span>
          <b>{{ money(current.total, true) }}</b>
        </div>
        <div class="summary-cell is-right">
          <span>目标资产</span>
          <b>{{ targetLabel }}</b>
        </div>
      </div>
      <div class="summary-row">
        <div class="summary-cell">
          <span class="summary-label-row">
            <span>每月可提取</span>
            <button
              type="button"
              class="info-button"
              aria-label="每月可提取说明"
              :aria-expanded="withdrawalInfoOpen"
              :aria-controls="withdrawalInfoId"
              @click="withdrawalInfoOpen = !withdrawalInfoOpen"
              @keydown.esc.stop="withdrawalInfoOpen = false"
            >
              <span aria-hidden="true">ⓘ</span>
            </button>
          </span>
          <b class="fire-highlight">{{ money(fire.currentPassiveMonthlyCashflow) }}</b>
        </div>
        <div class="summary-cell is-right">
          <span>每月缺口</span>
          <b>{{ gapLabel }}</b>
        </div>
      </div>
      <Transition name="collapse-reveal">
        <p
          v-if="withdrawalInfoOpen"
          :id="withdrawalInfoId"
          class="withdrawal-info-panel"
          role="region"
          aria-label="每月可提取说明"
          @keydown.esc.stop="withdrawalInfoOpen = false"
        >{{ withdrawalExplanation }}</p>
      </Transition>
    </div>
  </section>
</template>

<style scoped>
.fire-hero {
  position: relative;
  padding: var(--card-padding);
  border-radius: var(--radius-card);
  border: 1px solid var(--color-hero-border);
  background: var(--color-hero-card-bg);
  color: var(--color-hero-text);
  font-variant-numeric: tabular-nums;
}

.fire-top,
.mode-switch {
  display: flex;
  align-items: center;
}

.fire-top {
  justify-content: space-between;
  gap: 8px;
}

.fire-eye {
  margin-block: 0;
}

.mode-switch {
  min-width: 0;
  padding: 2px;
  border: 1px solid var(--color-hero-border);
  border-radius: var(--radius-control);
  background: var(--color-hero-chip);
}

.mode-chip {
  min-width: var(--touch-target);
  min-height: 36px;
  padding: 0 10px;
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  font-weight: 600;
  white-space: nowrap;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move);
}

.mode-chip[aria-pressed='true'] {
  background: var(--goal-pill-bg);
  box-shadow: var(--shadow-card);
  color: var(--goal-pill-fg);
}

.freedom {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr);
  align-items: center;
  gap: 10px;
  margin: 16px 0 8px;
}

.micro {
  display: block;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.freedom-value {
  margin: 4px 0 0;
  font-size: clamp(2rem, 11vw, var(--text-display));
  font-weight: 800;
  line-height: 1;
  letter-spacing: -0.04em;
  white-space: nowrap;
}

.freedom-value span {
  margin-left: 2px;
  color: var(--color-text-link);
  font-size: 0.65em;
}

.horizon {
  display: grid;
  justify-items: end;
  gap: 3px;
  min-width: 0;
  text-align: right;
}

.horizon strong {
  font-size: var(--text-subhead);
  overflow-wrap: anywhere;
}

.fire-summary-well {
  margin-top: 8px;
  padding: 12px 14px;
  border: 1px solid var(--color-hero-border);
  border-radius: var(--radius-card);
  background: var(--color-hero-chip);
}

.summary-row {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}

.summary-row + .summary-row {
  margin-top: 10px;
  padding-top: 10px;
  border-top: 1px solid var(--color-hero-border);
}

.summary-cell {
  display: grid;
  gap: 2px;
  min-width: 0;
}

.summary-cell.is-right {
  text-align: right;
}

.summary-cell span {
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.summary-label-row {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  white-space: nowrap;
}

.info-button {
  position: relative;
  display: inline-flex;
  flex-shrink: 0;
  align-items: center;
  justify-content: center;
  width: 18px;
  height: 18px;
  padding: 0;
  border: 0;
  border-radius: var(--radius-pill);
  background: transparent;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  line-height: 1;
  transition: color var(--motion-feedback) var(--ease-move);
}

.info-button::after {
  position: absolute;
  inset: -8px;
  content: '';
}

.info-button[aria-expanded='true'],
.info-button:hover {
  color: var(--color-text-link);
}

.withdrawal-info-panel {
  margin: 10px 0 0;
  padding-top: 8px;
  border-top: 1px solid var(--color-hero-border);
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
}

.summary-cell b {
  color: var(--color-hero-text);
  font-size: var(--text-subhead);
  font-weight: 700;
  overflow-wrap: anywhere;
}

.summary-cell .fire-highlight {
  color: var(--color-text-link);
}
</style>
