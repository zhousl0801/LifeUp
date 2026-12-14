<script setup lang="ts">
import { computed, onActivated, onMounted, ref, shallowRef } from 'vue'
import { RouterLink } from 'vue-router'
import { getApiErrorMessage } from '../api/client'
import { fetchBadges, type BadgeOverview, type BadgeProgress } from '../api/badges'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import {
  BADGE_TIER_META,
  badgeStatus,
  getHighestSystemBadge,
  getLegacyBadges,
  getSystemBadges
} from '../utils/badgeStatus'
import AmountVisibilityButton from './AmountVisibilityButton.vue'
import BadgeDetail from './BadgeDetail.vue'
import BadgeSeal from './BadgeSeal.vue'
import BottomSheet from './BottomSheet.vue'
import MoneyAmount from './MoneyAmount.vue'

const { amountsMasked } = useAmountPrivacy()
const data = ref<BadgeOverview>()
const screen = shallowRef<'list' | 'detail'>('list')
const open = shallowRef(false)
const selectedId = shallowRef('')
const error = shallowRef('')

const systemBadges = computed(() => getSystemBadges(data.value?.badges ?? []))
const legacyBadges = computed(() => getLegacyBadges(data.value?.badges ?? []))
const reachedCount = computed(() => systemBadges.value.filter((b) => Boolean(b.reachedOn)).length)
const highestSystem = computed(() => getHighestSystemBadge(systemBadges.value))
const hasMissingData = computed(() => (data.value?.badges ?? []).some((b) => b.missingData))
const selected = computed(() => data.value?.badges.find((b) => b.rule.id === selectedId.value))

let loading = false
let hasActivated = false

async function load(fresh = false): Promise<void> {
  if (loading) return
  loading = true
  error.value = ''
  try {
    data.value = await fetchBadges(fresh)
  } catch (cause) {
    error.value = getApiErrorMessage(cause, '勋章读取失败。')
  } finally {
    loading = false
  }
}

onMounted(() => load())
onActivated(() => {
  if (hasActivated && !open.value) void load()
  hasActivated = true
})

function openDetail(badge: BadgeProgress): void {
  selectedId.value = badge.rule.id
  screen.value = 'detail'
  open.value = true
}

function openList(): void {
  screen.value = 'list'
  open.value = true
}

function tierCardCaption(badge: BadgeProgress & { systemTier: NonNullable<BadgeProgress['systemTier']> }): string {
  if (amountsMasked.value) return '••••'
  if (badge.reachedOn) return badge.reachedOn.slice(0, 7)
  if (badge.missingData) return '待补'
  return BADGE_TIER_META[badge.systemTier].shortThreshold
}
</script>

<template>
  <section class="badge-card" aria-label="资产勋章">
    <header class="badge-header">
      <div class="badge-title-group">
        <h2>资产勋章</h2>
        <span v-if="!amountsMasked && systemBadges.length" class="badge-count">
          {{ reachedCount }} / {{ systemBadges.length }}
        </span>
      </div>
      <button v-if="data?.badges.length" type="button" class="badge-all-btn" @click="openList">全部 ›</button>
    </header>

    <p v-if="error && !open" class="badge-error" role="alert">
      {{ error }}
      <button type="button" class="badge-retry" @click="load(true)">重试</button>
    </p>
    <span v-else-if="!data" class="badge-loading" role="status">正在读取勋章…</span>

    <template v-else>
      <div v-if="systemBadges.length" class="badge-tier-grid" role="list" aria-label="五档资产勋章">
        <button
          v-for="badge in systemBadges"
          :key="badge.rule.id"
          type="button"
          class="badge-tier-item"
          :class="{
            'is-reached': !amountsMasked && Boolean(badge.reachedOn),
            'is-highest': !amountsMasked && highestSystem?.rule.id === badge.rule.id
          }"
          :aria-label="amountsMasked ? '资产勋章，点击查看详情' : `${badge.rule.name}，${badgeStatus(badge, data.startDate)}`"
          @click="openDetail(badge)"
        >
          <BadgeSeal
            :tier="badge.systemTier"
            :locked="!badge.reachedOn"
            :masked="amountsMasked"
            size="md"
          />
          <strong class="badge-tier-name">{{ amountsMasked ? '••••' : badge.rule.name }}</strong>
          <span class="badge-tier-caption">{{ tierCardCaption(badge) }}</span>
        </button>
      </div>

      <p v-if="!amountsMasked && hasMissingData" class="badge-guidance">
        请补录持仓或标记「不持有」。缺少估值时，请先更新行情。
        <RouterLink class="badge-guidance-link" to="/assets">去补录 ›</RouterLink>
      </p>

      <section v-if="legacyBadges.length" class="legacy-section" aria-label="历史自定义勋章">
        <h3 class="legacy-heading">历史自定义勋章</h3>
        <button
          v-for="badge in legacyBadges"
          :key="badge.rule.id"
          type="button"
          class="badge-row"
          @click="openDetail(badge)"
        >
          <span class="badge-row-main">
            <BadgeSeal tier="legacy" :locked="!badge.reachedOn" size="sm" />
            <strong>{{ badge.rule.icon }} {{ badge.rule.name }}</strong>
          </span>
          <span class="badge-row-status">{{ amountsMasked ? '••••' : badgeStatus(badge, data.startDate) }}</span>
        </button>
      </section>
    </template>
  </section>

  <BottomSheet :open="open" title="资产勋章" @close="open = false">
    <div class="badge-content">
      <div class="sheet-toolbar">
        <span class="sheet-toolbar-note">{{ amountsMasked ? '金额与等级已脱敏' : '按建账以来的总资产自动点亮' }}</span>
        <AmountVisibilityButton />
      </div>

      <template v-if="screen === 'list' && data">
        <div class="sheet-section">
          <button
            v-for="badge in systemBadges"
            :key="badge.rule.id"
            type="button"
            class="badge-row"
            @click="openDetail(badge)"
          >
            <span class="badge-row-main">
              <BadgeSeal
                :tier="badge.systemTier"
                :locked="!badge.reachedOn"
                :masked="amountsMasked"
                size="sm"
              />
              <span class="badge-row-copy">
                <strong>{{ amountsMasked ? '资产勋章' : badge.rule.name }}</strong>
                <small v-if="!amountsMasked">
                  {{ BADGE_TIER_META[badge.systemTier].title }} · <MoneyAmount :value="badge.rule.threshold" />
                </small>
                <small v-else>••••</small>
              </span>
            </span>
            <span class="badge-row-status">
              {{ amountsMasked ? '已隐藏' : badgeStatus(badge, data.startDate) }}
            </span>
          </button>
        </div>

        <p v-if="!amountsMasked && hasMissingData" class="badge-guidance">
          部分资产未完整覆盖，
          <RouterLink class="badge-guidance-link" to="/assets" @click="open = false">前往资产总览补录 ›</RouterLink>
        </p>

        <section v-if="legacyBadges.length" class="legacy-section" aria-label="历史自定义勋章">
          <h3 class="legacy-heading">历史自定义勋章（只读）</h3>
          <button
            v-for="badge in legacyBadges"
            :key="badge.rule.id"
            type="button"
            class="badge-row"
            @click="openDetail(badge)"
          >
            <span class="badge-row-main">
              <BadgeSeal tier="legacy" :locked="!badge.reachedOn" size="sm" />
              <strong>{{ badge.rule.icon }} {{ badge.rule.name }}</strong>
            </span>
            <span class="badge-row-status">{{ amountsMasked ? '••••' : badgeStatus(badge, data.startDate) }}</span>
          </button>
        </section>
      </template>

      <template v-else-if="screen === 'detail' && selected && data">
        <BadgeDetail :badge="selected" :start-date="data.startDate" />
        <button type="button" class="sheet-back-btn" @click="screen = 'list'">查看全部勋章</button>
      </template>
    </div>
  </BottomSheet>
</template>

<style scoped>
.badge-card {
  margin: 14px 0;
  padding: 16px;
  border-radius: var(--radius-card);
  border: 1px solid var(--color-border-subtle);
  background: var(--color-bg-surface);
}

.badge-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-bottom: 12px;
}

.badge-title-group {
  display: flex;
  align-items: baseline;
  gap: 8px;
}

.badge-header h2 {
  font-size: 1rem;
  margin: 0;
}

.badge-count {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  font-variant-numeric: tabular-nums;
}

.badge-all-btn,
.badge-retry,
.sheet-back-btn {
  border: 0;
  background: transparent;
  color: var(--color-text-link);
  padding: 8px 4px;
  font: inherit;
  font-size: var(--text-caption);
  font-weight: 600;
}

.badge-loading,
.badge-error {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  margin: 0;
}

.badge-tier-grid {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  gap: 6px;
}

.badge-tier-item {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 5px;
  min-width: 0;
  padding: 10px 4px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  text-align: center;
  font: inherit;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    border-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.badge-tier-item.is-reached {
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
}

.badge-tier-item.is-highest {
  border-color: var(--color-border-default);
}

.badge-tier-item:active {
  transform: scale(0.96);
  transition-duration: var(--motion-press-in);
}

.badge-tier-name {
  font-size: var(--text-caption);
  font-weight: 700;
  line-height: 1.2;
}

.badge-tier-caption {
  font-size: 0.6875rem;
  color: var(--color-text-secondary);
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  max-width: 100%;
}

.badge-guidance {
  margin: 12px 0 0;
  padding: 9px 11px;
  border-radius: var(--radius-control);
  background: var(--color-warning-bg);
  color: var(--color-warning);
  font-size: var(--text-caption);
  line-height: 1.5;
}

.badge-guidance-link {
  color: inherit;
  font-weight: 700;
}

.legacy-section {
  margin-top: 14px;
  padding-top: 12px;
  border-top: 1px solid var(--color-border-subtle);
}

.legacy-heading {
  margin: 0 0 6px;
  font-size: var(--text-caption);
  font-weight: 600;
  color: var(--color-text-secondary);
}

.badge-content {
  display: grid;
  gap: 10px;
}

.sheet-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.sheet-toolbar-note {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.sheet-section {
  display: grid;
}

.badge-row {
  width: 100%;
  min-height: var(--touch-target);
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 8px 2px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: start;
  font: inherit;
}

.badge-row:last-child {
  border-bottom: 0;
}

.badge-row-main {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
}

.badge-row-copy {
  display: grid;
  gap: 2px;
  min-width: 0;
}

.badge-row-copy strong,
.badge-row-main strong {
  font-size: var(--text-footnote);
  font-weight: 600;
}

.badge-row-copy small {
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
}

.badge-row-status {
  flex-shrink: 0;
  font-size: var(--text-caption);
  color: var(--color-text-secondary);
  font-variant-numeric: tabular-nums;
}

.sheet-back-btn {
  justify-self: start;
  min-height: var(--touch-target);
  padding-inline: 0;
}
</style>
