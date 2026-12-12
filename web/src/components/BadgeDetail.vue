<script setup lang="ts">
import type { BadgeProgress } from '../api/badges'
import { badgeStatus } from '../utils/badgeStatus'
import MoneyAmount from './MoneyAmount.vue'

defineProps<{ badge: BadgeProgress; startDate: string }>()
</script>

<template>
  <h3>{{ badge.rule.icon }} {{ badge.rule.name }}</h3>
  <p>{{ badgeStatus(badge, startDate) }}</p>
  <p>
    {{ badge.rule.condition === 'first' ? '首次达到' : '连续 ' + badge.rule.months + ' 个月末达到' }}
    <MoneyAmount :value="badge.rule.threshold" />
  </p>
  <p v-if="badge.remaining !== null">距当前门槛还差 <MoneyAmount :value="badge.remaining" /></p>
</template>
