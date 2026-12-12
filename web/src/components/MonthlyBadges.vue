<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { fetchBadges, type BadgeOverview, type BadgeProgress } from '../api/badges'
import BadgeDetail from './BadgeDetail.vue'
import BottomSheet from './BottomSheet.vue'

const props = defineProps<{ from: string; to: string }>()
const overview = ref<BadgeOverview>()
const selected = ref<BadgeProgress>()
const failed = ref(false)
const earned = computed(() => (overview.value?.badges ?? [])
  .filter((badge): badge is BadgeProgress & { reachedOn: string } =>
    !!badge.reachedOn && badge.reachedOn >= props.from && badge.reachedOn <= props.to)
  .sort((a, b) => a.reachedOn.localeCompare(b.reachedOn)))

async function load() {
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
  <p v-if="failed" role="alert">勋章读取失败。<button type="button" @click="load">重试</button></p>
  <section v-else-if="earned.length" aria-label="当月点亮">
    <h3>当月点亮</h3>
    <button v-for="badge in earned" :key="badge.rule.id" type="button" @click="selected = badge">
      <strong>{{ badge.rule.icon }} {{ badge.rule.name }}</strong>
      <time :datetime="badge.reachedOn">{{ badge.reachedOn.slice(5) }} ›</time>
    </button>
    <BottomSheet :open="!!selected" title="勋章详情" @close="selected = undefined">
      <BadgeDetail v-if="selected && overview" :badge="selected" :start-date="overview.startDate" />
    </BottomSheet>
  </section>
</template>

<style scoped>
section { border-top: 1px solid var(--color-border-subtle); padding-top: 12px; }
h3 { margin: 0; font-size: 1rem; }
button { border: 0; background: transparent; font: inherit; color: var(--color-brand); }
section button { width: 100%; min-height: 44px; display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 8px 0; }
strong { color: var(--color-text-primary); text-align: start; overflow-wrap: anywhere; }
time { flex-shrink: 0; font-variant-numeric: tabular-nums; }
</style>
