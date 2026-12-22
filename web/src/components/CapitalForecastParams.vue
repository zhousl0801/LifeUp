<script setup lang="ts">
import { computed, shallowRef } from 'vue'
import { MaskedMoney, amountTone, formatSignedMoney } from '../utils/format'

const {
  amountsMasked,
  monthlyNetAccumulation,
  blendedAnnualReturnPercent,
  savingsRatePercent
} = defineProps<{
  amountsMasked: boolean
  monthlyNetAccumulation?: number
  blendedAnnualReturnPercent?: number
  savingsRatePercent?: number
}>()

const expanded = shallowRef(false)
const hasMetrics = computed(() =>
  monthlyNetAccumulation !== undefined
  || blendedAnnualReturnPercent !== undefined
  || savingsRatePercent !== undefined
)
const formattedAccumulation = computed(() => {
  if (monthlyNetAccumulation === undefined) return ''
  return amountsMasked ? MaskedMoney : formatSignedMoney(monthlyNetAccumulation)
})
const accumulationTone = computed(() => (
  amountsMasked || monthlyNetAccumulation === undefined ? '' : amountTone(monthlyNetAccumulation)
))
</script>

<template>
  <div v-if="hasMetrics" class="forecast-params">
    <button
      type="button"
      class="params-toggle"
      :aria-expanded="expanded"
      @click="expanded = !expanded"
    >
      <span>测算参数</span>
      <span class="params-chevron" :class="{ open: expanded }" aria-hidden="true">⌄</span>
    </button>
    <Transition name="collapse-reveal">
      <div v-if="expanded" class="params-grid">
        <div v-if="monthlyNetAccumulation !== undefined" class="param-item">
          <span>月均积累</span>
          <b :class="accumulationTone">{{ formattedAccumulation }}</b>
        </div>
        <div v-if="blendedAnnualReturnPercent !== undefined" class="param-item">
          <span>组合年化</span>
          <b>{{ blendedAnnualReturnPercent.toFixed(1) }}%</b>
        </div>
        <div v-if="savingsRatePercent !== undefined" class="param-item">
          <span>综合储蓄率</span>
          <b :class="{ 'is-highlight': savingsRatePercent >= 30 }">{{ savingsRatePercent.toFixed(1) }}%</b>
        </div>
      </div>
    </Transition>
  </div>
</template>

<style scoped>
.forecast-params {
  margin-top: 12px;
  padding-top: 2px;
  border-top: 1px solid var(--color-border-subtle);
}

.params-toggle {
  display: flex;
  align-items: center;
  justify-content: space-between;
  width: 100%;
  min-height: var(--touch-target);
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.params-chevron {
  display: inline-block;
  color: var(--color-text-secondary);
  font-size: 13px;
  transition: transform var(--motion-feedback) var(--ease-move);
}

.params-chevron.open {
  transform: rotate(180deg);
}

.params-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(0, 1fr));
  gap: 10px;
  padding: 2px 0 8px;
}

.param-item {
  display: grid;
  gap: 2px;
  min-width: 0;
}

.param-item span {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.param-item b {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}

.param-item .is-highlight {
  color: var(--color-text-link);
}

@media (prefers-reduced-motion: reduce) {
  .params-chevron {
    transition: none;
  }
}
</style>
