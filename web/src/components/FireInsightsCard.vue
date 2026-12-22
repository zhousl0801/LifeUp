<script setup lang="ts">
import { computed, shallowRef, watch } from 'vue'
import type { FireInsights } from '../types/capital'
import { maskInsightAmounts } from '../utils/capital'
import BottomSheet from './BottomSheet.vue'

const props = defineProps<{
  insights: FireInsights
  expenseWindowMonths: number
  amountsMasked: boolean
}>()

const sheetOpen = shallowRef(false)

const stageTones: Record<string, string> = {
  起步期: 'sky',
  筑基期: 'violet',
  加速期: 'amber',
  半自由期: 'emerald',
  冲刺期: 'emerald',
  已自由: 'emerald'
}

const suggestionTones: Record<string, string> = {
  支出试算: 'amber',
  'Lean 假设': 'emerald',
  'Coast 假设': 'sky',
  收益试算: 'violet'
}

const hasSuggestions = computed(() => props.insights.suggestions.length > 0)
const primarySuggestion = computed(() => props.insights.suggestions[0] ?? null)
const headlineText = computed(() => props.insights.headline.trim())
const windowCaption = computed(() =>
  props.expenseWindowMonths > 0 ? `近 ${props.expenseWindowMonths} 月账单` : '基于当前假设'
)
const moreButtonLabel = computed(() => hasSuggestions.value ? '更多建议 ›' : '阶段详情 ›')
const drawerTitle = computed(() => hasSuggestions.value ? '自由加速建议' : '阶段详情')
const hasMoreDetails = computed(() => {
  if (primarySuggestion.value) {
    return Boolean(headlineText.value)
      || props.insights.coveredCategories.length > 0
      || props.insights.suggestions.length > 1
  }
  return props.insights.coveredCategories.length > 0
})

watch(hasMoreDetails, (value) => {
  if (!value) sheetOpen.value = false
})
</script>

<template>
  <section class="fire-insights" aria-label="自由加速建议">
    <header class="insights-head">
      <span class="badge" :data-tone="stageTones[insights.stage]">{{ insights.stage }}</span>
      <button
        v-if="hasMoreDetails"
        type="button"
        class="more-btn"
        @click="sheetOpen = true"
      >{{ moreButtonLabel }}</button>
    </header>

    <div v-if="primarySuggestion" class="primary-suggestion">
      <span class="badge" :data-tone="suggestionTones[primarySuggestion.badge]">{{ primarySuggestion.badge }}</span>
      <span>{{ maskInsightAmounts(primarySuggestion.text, amountsMasked) }}</span>
    </div>
    <p v-else-if="headlineText" class="headline">{{ maskInsightAmounts(headlineText, amountsMasked) }}</p>

    <BottomSheet
      :open="sheetOpen"
      :title="drawerTitle"
      :subtitle="windowCaption"
      @close="sheetOpen = false"
    >
      <div class="insights-drawer">
        <div class="drawer-stage">
          <span class="badge" :data-tone="stageTones[insights.stage]">{{ insights.stage }}</span>
          <p v-if="headlineText" class="drawer-headline">{{ maskInsightAmounts(headlineText, amountsMasked) }}</p>
        </div>

        <div v-if="insights.coveredCategories.length" class="covered">
          <span class="caption">估算可覆盖：</span>
          <span v-for="category in insights.coveredCategories" :key="category" class="badge" data-tone="emerald">{{ category }}</span>
        </div>

        <ul v-if="insights.suggestions.length" class="suggestions">
          <li v-for="(suggestion, index) in insights.suggestions" :key="`${suggestion.badge}-${index}`">
            <span class="badge" :data-tone="suggestionTones[suggestion.badge]">{{ suggestion.badge }}</span>
            <span>{{ maskInsightAmounts(suggestion.text, amountsMasked) }}</span>
          </li>
        </ul>
      </div>
    </BottomSheet>
  </section>
</template>

<style scoped>
.fire-insights {
  margin-top: 14px;
  padding: var(--card-padding);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  font-variant-numeric: tabular-nums;
}

.insights-head,
.covered {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px;
}

.insights-head {
  justify-content: space-between;
  min-height: 28px;
}

.more-btn {
  display: inline-flex;
  align-items: center;
  min-height: var(--touch-target);
  margin: -8px 0;
  padding: 0 2px;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-caption);
  font-weight: 500;
  white-space: nowrap;
}

.caption {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.primary-suggestion {
  display: flex;
  align-items: start;
  gap: 8px;
  margin-top: 10px;
  font-size: var(--text-footnote);
  line-height: 1.55;
}

.headline {
  margin: 10px 0 0;
  font-size: 0.875rem;
  line-height: 1.6;
}

.insights-drawer {
  display: grid;
  gap: 12px;
  font-variant-numeric: tabular-nums;
}

.drawer-stage {
  display: grid;
  justify-items: start;
  gap: 8px;
}

.drawer-headline {
  margin: 0;
  font-size: 0.875rem;
  line-height: 1.6;
}

.badge {
  display: inline-block;
  padding: 3px 8px;
  border-radius: var(--radius-tag);
  background: var(--badge-bg, var(--color-brand-soft));
  color: var(--badge-fg, var(--color-brand));
  font-size: var(--text-caption);
  font-weight: 600;
  white-space: nowrap;
}

[data-tone='sky'] {
  --badge-bg: var(--color-tint-sky-bg);
  --badge-fg: var(--color-tint-sky-fg);
}

[data-tone='violet'] {
  --badge-bg: var(--color-tint-violet-bg);
  --badge-fg: var(--color-tint-violet-fg);
}

[data-tone='amber'] {
  --badge-bg: var(--color-tint-amber-bg);
  --badge-fg: var(--color-tint-amber-fg);
}

[data-tone='emerald'] {
  --badge-bg: var(--color-tint-emerald-bg);
  --badge-fg: var(--color-tint-emerald-fg);
}

.suggestions {
  display: grid;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.suggestions li {
  display: flex;
  align-items: start;
  gap: 8px;
  padding: 10px 12px;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  font-size: var(--text-footnote);
  line-height: 1.5;
}
</style>
