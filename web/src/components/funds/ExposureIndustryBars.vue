<script setup lang="ts">
import { computed } from 'vue'
import Decimal from 'decimal.js'
import type { IndustryAllocationBucket } from '../../api/funds'
import { useAmountPrivacy } from '../../composables/useAmountPrivacy'
import { formatExposurePercent } from '../../utils/fundExposure'
import { activePreset, resolvedTheme } from '../../utils/theme'

const { title, buckets, paletteOffset = 0 } = defineProps<{
  title: string
  buckets: IndustryAllocationBucket[]
  paletteOffset?: number
}>()

const emit = defineEmits<{
  select: [bucket: IndustryAllocationBucket]
}>()

const { maskMoney } = useAmountPrivacy()

const maxPercent = computed(() =>
  buckets.reduce((max, bucket) => Math.max(max, bucket.percent), 0)
)

const palette = computed(() => activePreset.value.categoryPalette[resolvedTheme.value].series)

const rows = computed(() =>
  buckets.map((bucket, index) => {
    const widthPercent = maxPercent.value > 0
      ? new Decimal(bucket.percent).mul(100).div(maxPercent.value).toDecimalPlaces(2).toNumber()
      : 0
    return {
      bucket,
      width: `${Math.min(100, Math.max(2, widthPercent))}%`,
      color: palette.value[(index + paletteOffset) % palette.value.length]
        ?? activePreset.value.categoryPalette[resolvedTheme.value].remainder
    }
  })
)
</script>

<template>
  <section class="industry-group">
    <header class="group-header">
      <h4 class="group-title">{{ title }}</h4>
      <span class="group-count">{{ buckets.length }} 个行业</span>
    </header>
    <ul class="industry-list">
      <li v-for="row in rows" :key="`${row.bucket.taxonomy}-${row.bucket.code}`">
        <button
          type="button"
          class="industry-row"
          @click="emit('select', row.bucket)"
        >
          <span class="industry-meta">
            <span class="industry-name">{{ row.bucket.name }}</span>
            <span class="industry-values">
              <strong class="industry-percent">{{ formatExposurePercent(row.bucket.percent) }}</strong>
              <span class="industry-amount">{{ maskMoney(row.bucket.amount) }}</span>
            </span>
          </span>
          <span class="bar-track" aria-hidden="true">
            <span class="bar-fill" :style="{ width: row.width, background: row.color }" />
          </span>
        </button>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.industry-group {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.group-header {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: var(--space-2);
}

.group-title {
  margin: 0;
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.group-count {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
}

.industry-list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.industry-row {
  display: flex;
  flex-direction: column;
  justify-content: center;
  gap: 6px;
  width: 100%;
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
}

.industry-list li:last-child .industry-row {
  border-bottom: 0;
}

.industry-row:hover .industry-name {
  color: var(--color-brand);
}

.industry-meta {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: var(--space-2);
}

.industry-name {
  overflow: hidden;
  font-size: var(--text-footnote);
  font-weight: 500;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.industry-values {
  display: inline-flex;
  align-items: baseline;
  gap: var(--space-2);
  flex-shrink: 0;
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
}

.industry-percent {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.industry-amount {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.bar-track {
  display: block;
  width: 100%;
  height: 6px;
  border-radius: var(--radius-pill);
  background: var(--color-chart-track);
  overflow: hidden;
}

.bar-fill {
  display: block;
  height: 100%;
  border-radius: var(--radius-pill);
  transition: width var(--motion-data) var(--ease-move);
}
</style>
