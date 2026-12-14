<script setup lang="ts">
import { computed, onMounted, ref, shallowRef } from 'vue'
import { fetchBadges, type BadgeOverview, type BadgeProgress } from '../api/badges'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { isSystemBadge } from '../utils/badgeStatus'
import BadgeDetail from './BadgeDetail.vue'
import BadgeSeal from './BadgeSeal.vue'
import BottomSheet from './BottomSheet.vue'

const props = defineProps<{ from: string; to: string }>()
const { amountsMasked } = useAmountPrivacy()
const overview = ref<BadgeOverview>()
const selected = ref<BadgeProgress>()
const failed = shallowRef(false)

const earned = computed(() =>
  (overview.value?.badges ?? [])
    .filter((badge): badge is BadgeProgress & { reachedOn: string } => {
      if (!badge.reachedOn || badge.reachedOn < props.from || badge.reachedOn > props.to) return false
      // 脱敏时隐藏系统等级的当月达成状态，避免暴露所属区间。
      if (amountsMasked.value && isSystemBadge(badge)) return false
      return true
    })
    .sort((a, b) => a.reachedOn.localeCompare(b.reachedOn))
)

async function load(): Promise<void> {
  failed.value = false
  try {
    overview.value = await fetchBadges()
  } catch {
    failed.value = true
  }
}

onMounted(load)
</script>

<template>
  <p v-if="failed" role="alert">勋章读取失败。<button type="button" class="retry-btn" @click="load">重试</button></p>
  <section v-else-if="earned.length" class="monthly-badges" aria-label="当月点亮">
    <h3>当月点亮</h3>
    <button
      v-for="badge in earned"
      :key="badge.rule.id"
      type="button"
      class="monthly-badge-row"
      @click="selected = badge"
    >
      <span class="monthly-badge-lead">
        <BadgeSeal
          :tier="isSystemBadge(badge) ? badge.systemTier : 'legacy'"
          size="sm"
        />
        <strong v-if="isSystemBadge(badge)">{{ badge.rule.name }}</strong>
        <strong v-else>{{ badge.rule.icon }} {{ badge.rule.name }}</strong>
      </span>
      <time :datetime="badge.reachedOn">{{ badge.reachedOn.slice(5) }} ›</time>
    </button>
    <BottomSheet :open="!!selected" title="勋章详情" @close="selected = undefined">
      <BadgeDetail v-if="selected && overview" :badge="selected" :start-date="overview.startDate" />
    </BottomSheet>
  </section>
</template>

<style scoped>
.monthly-badges {
  border-top: 1px solid var(--color-border-subtle);
  padding-top: 12px;
}

.monthly-badges h3 {
  margin: 0 0 4px;
  font-size: 1rem;
}

.retry-btn,
.monthly-badge-row {
  border: 0;
  background: transparent;
  font: inherit;
  color: var(--color-brand);
}

.monthly-badge-row {
  width: 100%;
  min-height: 44px;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 8px 0;
}

.monthly-badge-lead {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
}

.monthly-badge-lead strong {
  color: var(--color-text-primary);
  text-align: start;
  overflow-wrap: anywhere;
}

.monthly-badge-row time {
  flex-shrink: 0;
  font-variant-numeric: tabular-nums;
}
</style>
