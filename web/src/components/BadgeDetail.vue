<script setup lang="ts">
import { computed } from 'vue'
import type { BadgeProgress } from '../api/badges'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { BADGE_TIER_META, badgeStatus, isSystemBadge } from '../utils/badgeStatus'
import BadgeSeal from './BadgeSeal.vue'
import MoneyAmount from './MoneyAmount.vue'

const props = defineProps<{ badge: BadgeProgress; startDate: string }>()
const { amountsMasked } = useAmountPrivacy()

const isSystem = computed(() => isSystemBadge(props.badge))
const maskBadge = computed(() => amountsMasked.value)
const tierMeta = computed(() => (isSystem.value ? BADGE_TIER_META[props.badge.systemTier!] : null))
const sealTier = computed(() => (isSystem.value ? props.badge.systemTier! : 'legacy'))
const hasShortfall = computed(() => props.badge.remaining !== null && props.badge.remaining > 0)
const isDrawdown = computed(() => Boolean(props.badge.reachedOn) && hasShortfall.value)
</script>

<template>
  <div class="badge-detail">
    <div class="badge-detail-head">
      <BadgeSeal
        :tier="sealTier"
        :locked="!badge.reachedOn"
        :masked="maskBadge"
        size="lg"
      />
      <div class="badge-detail-title">
        <h3 v-if="maskBadge">{{ isSystem ? '资产勋章' : '历史勋章' }}</h3>
        <h3 v-else-if="isSystem">{{ badge.rule.name }}</h3>
        <h3 v-else>{{ badge.rule.icon }} {{ badge.rule.name }}</h3>
        <p v-if="!maskBadge && tierMeta" class="badge-detail-sub">{{ tierMeta.title }} · {{ tierMeta.motif }}</p>
      </div>
    </div>

    <p v-if="maskBadge" class="badge-detail-status">
      {{ isSystem ? '当前处于金额脱敏模式，等级与达成状态已隐藏。' : '当前处于金额脱敏模式，勋章信息与达成状态已隐藏。' }}
    </p>
    <p v-else class="badge-detail-status">{{ badgeStatus(badge, startDate) }}</p>

    <p class="badge-detail-rule">
      {{ badge.rule.condition === 'first' ? '首次达到' : '连续 ' + badge.rule.months + ' 个月末达到' }}
      <MoneyAmount :value="badge.rule.threshold" />
    </p>

    <p v-if="!maskBadge && hasShortfall" class="badge-detail-gap">
      {{ isDrawdown ? '当前资产回落，距门槛还差' : '距当前门槛还差' }}
      <MoneyAmount :value="badge.remaining" />
    </p>

    <p v-if="!maskBadge && badge.reachedOn" class="badge-detail-note">
      资产回落后仍保留这枚勋章。更正历史账务或估值后，系统会重新核算。
    </p>
  </div>
</template>

<style scoped>
.badge-detail {
  display: grid;
  gap: 10px;
}

.badge-detail-head {
  display: flex;
  align-items: center;
  gap: 12px;
}

.badge-detail-title {
  min-width: 0;
}

.badge-detail-title h3 {
  margin: 0;
  font-size: 1.125rem;
  font-weight: 700;
}

.badge-detail-sub {
  margin: 2px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.badge-detail-status {
  margin: 0;
  font-size: var(--text-subhead);
  font-weight: 600;
  color: var(--color-text-primary);
}

.badge-detail-rule,
.badge-detail-gap {
  margin: 0;
  font-size: var(--text-footnote);
  color: var(--color-text-secondary);
}

.badge-detail-note {
  margin: 2px 0 0;
  padding-top: 10px;
  border-top: 1px solid var(--color-border-subtle);
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  line-height: 1.55;
}
</style>
