<script setup lang="ts">
import { computed } from 'vue'
import { RouterLink } from 'vue-router'
import type { BadgeOverview, BadgeProgress, BadgeTier } from '../api/badges'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import {
  BADGE_TIER_META,
  badgeStatus,
  getHighestSystemBadge,
  getNextSystemBadge,
  getSystemBadges
} from '../utils/badgeStatus'
import AmountVisibilityButton from './AmountVisibilityButton.vue'
import BadgeSeal from './BadgeSeal.vue'
import BottomSheet from './BottomSheet.vue'
import MoneyAmount from './MoneyAmount.vue'

const props = defineProps<{
  open: boolean
  overview: BadgeOverview | null
}>()

const emit = defineEmits<{
  close: []
}>()

const { amountsMasked } = useAmountPrivacy()

const systemBadges = computed(() => getSystemBadges(props.overview?.badges ?? []))
const highest = computed(() => getHighestSystemBadge(systemBadges.value))
const nextTier = computed(() => getNextSystemBadge(systemBadges.value))
const highestMeta = computed(() => (highest.value ? BADGE_TIER_META[highest.value.systemTier] : null))
const nextMeta = computed(() => (nextTier.value ? BADGE_TIER_META[nextTier.value.systemTier] : null))
const hasDrawdown = computed(() =>
  Boolean(highest.value?.reachedOn)
  && highest.value?.remaining !== null
  && (highest.value?.remaining ?? 0) > 0
)

function tierSubtext(badge: BadgeProgress & { systemTier: BadgeTier }): string {
  if (amountsMasked.value) return '已隐藏'
  if (badge.reachedOn) return badgeStatus(badge, props.overview?.startDate ?? '')
  if (badge.missingData) return '待补数据'
  return '未达到'
}
</script>

<template>
  <BottomSheet :open="open" title="资产勋章" @close="emit('close')">
    <div v-if="overview" class="badge-drawer">
      <div class="drawer-toolbar">
        <span class="drawer-caption">{{ amountsMasked ? '金额与等级已脱敏' : '按建账以来的总资产自动点亮' }}</span>
        <AmountVisibilityButton />
      </div>

      <section
        class="highest-card"
        :class="amountsMasked || !highest ? 'is-masked' : `tier-${highest.systemTier}`"
        aria-label="历史最高等级"
      >
        <BadgeSeal
          :tier="highest?.systemTier ?? 'A5'"
          :masked="amountsMasked || !highest"
          size="lg"
        />
        <div class="highest-copy">
          <span class="highest-kicker">历史最高等级</span>
          <strong class="highest-name">
            {{ amountsMasked ? '••••' : (highest?.rule.name ?? '暂未达标') }}
          </strong>
          <p v-if="amountsMasked" class="highest-date">达成日期 ••••</p>
          <template v-else-if="highest && highestMeta">
            <p class="highest-date">{{ badgeStatus(highest, overview.startDate) }} · {{ highestMeta.title }}</p>
            <p v-if="hasDrawdown" class="highest-drawdown">
              当前回落，距门槛还差 <MoneyAmount :value="highest.remaining" />
            </p>
          </template>
        </div>
      </section>

      <section class="next-card" aria-label="下一档进度">
        <template v-if="amountsMasked">
          <span class="next-label">下一档差额</span>
          <strong class="next-value"><MoneyAmount :value="0" :masked="true" /></strong>
        </template>
        <template v-else-if="nextTier && nextMeta">
          <div class="next-head">
            <span class="next-label">下一档 · {{ nextTier.rule.name }}（{{ nextMeta.shortThreshold }}）</span>
            <RouterLink v-if="nextTier.missingData" class="next-link" to="/assets" @click="emit('close')">
              去补录 ›
            </RouterLink>
          </div>
          <strong v-if="nextTier.missingData" class="next-value is-muted">待补完整资产数据</strong>
          <strong v-else class="next-value">
            还差 <MoneyAmount :value="nextTier.remaining" />
          </strong>
        </template>
        <template v-else>
          <span class="next-label">等级进度</span>
          <strong class="next-value">已达成全部五档等级</strong>
        </template>
      </section>

      <section class="tiers-section" aria-label="全部等级">
        <h3 class="tiers-heading">全部等级</h3>
        <div class="tiers-list">
          <div
            v-for="badge in systemBadges"
            :key="badge.rule.id"
            class="tier-row"
            :class="{ 'is-reached': !amountsMasked && Boolean(badge.reachedOn) }"
          >
            <div class="tier-lead">
              <BadgeSeal
                :tier="badge.systemTier"
                :locked="!badge.reachedOn"
                :masked="amountsMasked"
                size="sm"
              />
              <div class="tier-copy">
                <strong>{{ amountsMasked ? '资产勋章' : badge.rule.name }}</strong>
                <small v-if="!amountsMasked">
                  <MoneyAmount :value="badge.rule.threshold" />
                </small>
                <small v-else>••••</small>
              </div>
            </div>
            <div class="tier-right">
              <span class="tier-status">{{ tierSubtext(badge) }}</span>
              <small v-if="!amountsMasked && !badge.reachedOn && badge.remaining !== null && badge.remaining > 0" class="tier-gap">
                差 <MoneyAmount :value="badge.remaining" />
              </small>
            </div>
          </div>
        </div>
      </section>

      <p class="drawer-note">
        回落时保留历史达成记录；若更正历史账务或估值，达成状态将随重算更新。
      </p>
    </div>
  </BottomSheet>
</template>

<style scoped>
.badge-drawer {
  display: grid;
  gap: 12px;
}

.drawer-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.drawer-caption {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.highest-card {
  display: flex;
  align-items: center;
  gap: 14px;
  padding: 14px;
  border-radius: var(--radius-card);
  border: 1px solid var(--color-border-subtle);
  background: var(--color-bg-surface);
}

.highest-card.is-masked {
  background: var(--color-bg-subtle);
}

.highest-copy {
  display: grid;
  gap: 2px;
  min-width: 0;
}

.highest-kicker {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.highest-name {
  font-size: var(--text-title2);
  font-weight: 800;
  line-height: 1.15;
  color: var(--color-text-primary);
}

.highest-date,
.highest-drawdown {
  margin: 2px 0 0;
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.next-card {
  display: grid;
  gap: 4px;
  padding: 12px 14px;
  border-radius: var(--radius-control);
  border: 1px solid var(--color-border-subtle);
  background: var(--color-bg-subtle);
}

.next-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.next-label {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.next-link {
  font-size: var(--text-caption);
  font-weight: 600;
  color: var(--color-text-link);
  text-decoration: none;
}

.next-value {
  font-size: var(--text-headline);
  font-weight: 700;
  color: var(--color-text-primary);
  font-variant-numeric: tabular-nums;
}

.next-value.is-muted {
  font-size: var(--text-footnote);
  color: var(--color-text-secondary);
}

.tiers-section {
  display: grid;
  gap: 6px;
}

.tiers-heading {
  margin: 2px 0 0;
  font-size: var(--text-footnote);
  color: var(--color-text-secondary);
}

.tiers-list {
  display: grid;
}

.tier-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 9px 0;
  border-bottom: 1px solid var(--color-border-subtle);
}

.tier-row:last-child {
  border-bottom: 0;
}

.tier-lead {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
}

.tier-copy {
  display: grid;
  gap: 1px;
}

.tier-copy strong {
  font-size: var(--text-footnote);
  font-weight: 700;
  color: var(--color-text-primary);
}

.tier-copy small {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.tier-right {
  display: grid;
  justify-items: end;
  gap: 2px;
  text-align: right;
  flex-shrink: 0;
}

.tier-status {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  font-variant-numeric: tabular-nums;
}

.tier-row.is-reached .tier-status {
  color: var(--color-text-primary);
  font-weight: 600;
}

.tier-gap {
  font-size: 0.6875rem;
  color: var(--color-text-secondary);
  font-variant-numeric: tabular-nums;
}

.drawer-note {
  margin: 0;
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  line-height: 1.55;
}
</style>
