<script setup lang="ts">
import { computed, nextTick, onActivated, onMounted, ref, shallowRef } from 'vue'
import { storeToRefs } from 'pinia'
import AppIcon from '../components/AppIcon.vue'
import AppNav from '../components/AppNav.vue'
import BottomSheet from '../components/BottomSheet.vue'
import CapitalActualCard from '../components/CapitalActualCard.vue'
import CapitalAssumptionsSheet from '../components/CapitalAssumptionsSheet.vue'
import CapitalForecastParams from '../components/CapitalForecastParams.vue'
import CapitalProjectionChart from '../components/CapitalProjectionChart.vue'
import CapitalYearlyTable from '../components/CapitalYearlyTable.vue'
import FireHero from '../components/FireHero.vue'
import FireInsightsCard from '../components/FireInsightsCard.vue'
import GlassTrack from '../components/GlassTrack.vue'
import GoalTabs from '../components/GoalTabs.vue'
import LoadingButton from '../components/LoadingButton.vue'
import LoadingState from '../components/LoadingState.vue'
import { ApiError, getApiErrorMessage, isReadCacheFresh, readCachedSnapshot } from '../api/client'
import { fetchCapital, previewCapital, saveCapital } from '../api/capital'
import { fetchEntryStats } from '../api/entries'
import { fetchMonthChange, fetchMonthlyBudget } from '../api/ledger'
import { fetchPlanOverview } from '../api/plans'
import { toast } from '../composables/useMessage'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { CapitalGoalSettings, CapitalOverview, CapitalSuggestions, FireTrackMode } from '../types/capital'
import type { MonthChange } from '../types/ledger'
import { formatMonthLabel, selectYearLabels } from '../utils/capital'
import {
  amountTone,
  formatMoney,
  formatSignedMoney,
  todayInBusinessTimeZone
} from '../utils/format'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'

defineOptions({ name: 'CapitalView' })

const overview = ref<CapitalOverview | null>(readCachedSnapshot<CapitalOverview>('/api/ledger/capital') ?? null)
const previewOverview = ref<CapitalOverview | null>(null)
const isLoading = ref(false)
const errorMessage = ref('')
const notInitialized = ref(false)
const sheetOpen = ref(false)
const saving = ref(false)
const saveError = ref('')
const switchingMode = shallowRef<FireTrackMode | 'fire' | null>(null)
const suppressAnimation = ref(false)
const monthChangeOpen = ref(false)
const monthChange = ref<MonthChange | null>(null)
const monthChangeLoading = ref(false)
const monthChangeError = ref('')
const suggestions = ref<CapitalSuggestions>({ income: null, expense: null, providentDeposit: null })
const { amountsMasked } = storeToRefs(useHomePreferencesStore())
let previewSequence = 0

const display = computed(() => previewOverview.value ?? overview.value)
const isFireMode = computed(() =>
  (display.value?.fire?.goalMode ?? display.value?.settings.goalMode ?? 'fire') === 'fire'
    && Boolean(display.value?.fire)
)
const fire = computed(() => isFireMode.value ? display.value?.fire : undefined)
const activeFire = computed(() => fire.value?.[fire.value.activeMode])
const currentMonth = todayInBusinessTimeZone().slice(0, 7)
const currentYear = Number(currentMonth.slice(0, 4))
const currentLabel = formatMonthLabel(currentMonth)
const targetAmount = computed(() => {
  if (activeFire.value) return activeFire.value.status === 'noTarget' ? null : activeFire.value.targetCapital
  return display.value?.projection.targetAmount ?? null
})
const etaLabel = computed(() => display.value?.projection.etaMonth
  ? `预计 ${formatMonthLabel(display.value.projection.etaMonth)}达成`
  : null)
const years = computed(() => {
  const item = display.value

  if (!item || targetAmount.value === null) {
    return []
  }

  const targetYear = item.projection.etaMonth ? Number(item.projection.etaMonth.slice(0, 4)) : null

  return selectYearLabels(
    item.projection.years,
    currentYear,
    targetAmount.value,
    targetYear,
    item.projection.progressPercent
  )
})
const animateUpdates = computed(() => !sheetOpen.value && !suppressAnimation.value)
const amountParts = computed(() => {
  const [integer, fraction] = formatMoney(display.value?.current.total ?? 0).split('.')
  return { integer: integer ?? '0', fraction: fraction ?? '00' }
})
const visibleNotes = computed(() => display.value?.projection.notes
  .filter((note) => note !== '按当前资产结构推演') ?? [])
const statusText = computed(() => {
  const projection = display.value?.projection

  if (!projection) {
    return ''
  }

  switch (projection.status) {
    case 'reached':
      return '目标已达成'
    case 'noTarget':
      return '尚未设定目标'
    case 'depleted':
      return '按当前假设，资本将耗尽'
    case 'unreachable':
      return '按当前假设无法达成目标'
    case 'beyondHorizon':
      return '100 年内无法达成目标'
    default:
      return etaLabel.value ?? ''
  }
})
const ariaSummary = computed(() => {
  const item = display.value

  if (!item) {
    return '资本积累轨道'
  }

  const target = item.projection.targetAmount
  const targetText = target === null ? '未设目标' : `目标 ${moneyLabel(target)}`
  const etaText = etaLabel.value ? `，${etaLabel.value}` : ''

  return `资本积累轨道，${item.current.coverageComplete ? '当前资本' : '已记录资产'} ${moneyLabel(item.current.total)}，${targetText}，进度 ${item.projection.progressPercent}%${etaText}`
})

onMounted(load)
let hasActivated = false
onActivated(() => {
  if (hasActivated && !isLoading.value && !isReadCacheFresh('/api/ledger/capital')) void load()
  hasActivated = true
})

async function load(): Promise<void> {
  isLoading.value = true
  errorMessage.value = ''
  notInitialized.value = false

  try {
    overview.value = await fetchCapital()
    previewOverview.value = null
  } catch (error) {
    notInitialized.value = error instanceof ApiError && error.status === 404
    if (notInitialized.value) overview.value = null
    if (!overview.value) errorMessage.value = getApiErrorMessage(error, '资本目标加载失败，请重试。')
  } finally {
    isLoading.value = false
  }
}

function openAssumptions(): void {
  if (saving.value) return
  previewSequence++
  saveError.value = ''
  previewOverview.value = null
  sheetOpen.value = true
  void loadSuggestions()
}

async function loadSuggestions(): Promise<void> {
  try {
    const [plans, budget] = await Promise.all([
      fetchPlanOverview(),
      fetchMonthlyBudget(currentMonth)
    ])
    const activePlans = plans.plans.filter((plan) => plan.isActive)
    const income = activePlans
      .filter((plan) => plan.type === 'salaryIncome')
      .reduce((sum, plan) => sum + plan.amount, 0)
    const provident = activePlans
      .filter((plan) => plan.type === 'providentDeposit')
      .reduce((sum, plan) => sum + plan.amount, 0)
    let expense = budget.amount

    if (expense === null) {
      const stats = await fetchEntryStats('month', `${shiftMonth(currentMonth, -1)}-01`)
      expense = stats.expense > 0 ? stats.expense : null
    }

    suggestions.value = {
      income: income > 0 ? income : null,
      expense,
      providentDeposit: provident > 0 ? provident : null
    }
  } catch {
    suggestions.value = { income: null, expense: null, providentDeposit: null }
  }
}

function shiftMonth(month: string, offset: number): string {
  const date = new Date(Date.UTC(Number(month.slice(0, 4)), Number(month.slice(5, 7)) - 1 + offset, 1))

  return `${date.getUTCFullYear()}-${String(date.getUTCMonth() + 1).padStart(2, '0')}`
}

async function closeAssumptions(): Promise<void> {
  if (saving.value) {
    return
  }

  previewSequence++
  suppressAnimation.value = true
  sheetOpen.value = false
  previewOverview.value = null
  saveError.value = ''
  await nextTick()
  suppressAnimation.value = false
}

async function handlePreview(settings: CapitalGoalSettings): Promise<void> {
  const sequence = ++previewSequence

  try {
    const result = await previewCapital(settings)

    if (sequence === previewSequence) {
      previewOverview.value = result
      saveError.value = ''
    }
  } catch (error) {
    if (sequence === previewSequence) {
      saveError.value = getApiErrorMessage(error, '预览失败，请检查输入。')
    }
  }
}

async function switchFireMode(mode?: FireTrackMode): Promise<void> {
  const item = overview.value
  if (!item || saving.value || sheetOpen.value || (mode && mode === fire.value?.activeMode)) return

  switchingMode.value = mode ?? 'fire'
  try {
    await handleSave({
      ...item.settings,
      goalMode: 'fire',
      ...(mode ? { fireMode: mode } : {})
    })
  } finally {
    switchingMode.value = null
  }
}

async function handleSave(settings: CapitalGoalSettings): Promise<void> {
  if (saving.value) return
  previewSequence++
  saving.value = true
  saveError.value = ''
  suppressAnimation.value = true

  try {
    const result = await saveCapital(settings)
    overview.value = result
    previewOverview.value = null
    sheetOpen.value = false
    toast.success(settings.goalMode === 'fire' ? 'FIRE 设置已保存' : '资本目标已保存')
  } catch (error) {
    toast.error(error instanceof ApiError && error.status === 409
      ? '账本刚有新变化，请重试。'
      : getApiErrorMessage(error, '保存失败，请重试。'))
  } finally {
    saving.value = false
    await nextTick()
    suppressAnimation.value = false
  }
}

async function openMonthChange(): Promise<void> {
  monthChangeOpen.value = true
  monthChangeLoading.value = true
  monthChangeError.value = ''

  try {
    monthChange.value = await fetchMonthChange()
  } catch (error) {
    monthChangeError.value = getApiErrorMessage(error, '本月变化加载失败，请重试。')
  } finally {
    monthChangeLoading.value = false
  }
}

function moneyLabel(value: number): string {
  return amountsMasked.value ? '••••' : `¥${formatMoney(value)}`
}

function shortMoney(value: number): string {
  if (value >= 10_000) {
    return `${(value / 10_000).toFixed(1).replace(/\.0$/, '')} 万`
  }

  return formatMoney(value)
}

function formatRate(value: number): string {
  return `${value.toFixed(1)}%`
}

function signedLabel(value: number | null | undefined): string {
  return amountsMasked.value ? '••••' : formatSignedMoney(value)
}

</script>

<template>
  <main class="page capital-page with-nav">
    <header class="capital-header">
      <h1 class="sr-only">FIRE</h1>
      <GoalTabs class="capital-header-tabs" />
      <div class="capital-header-actions">
        <button type="button" class="header-action" aria-label="调整假设" :disabled="saving" @click="openAssumptions">
          <AppIcon name="settings" />
        </button>
      </div>
    </header>

    <LoadingState v-if="isLoading && !display" variant="card" label="正在读取资本目标" />

    <section v-else-if="errorMessage" class="state">
      <p>{{ errorMessage }}</p>
      <RouterLink v-if="notInitialized" class="state-link" to="/setup">去初始化账本</RouterLink>
      <LoadingButton v-else class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="load">重新加载</LoadingButton>
    </section>

    <template v-else-if="display">
      <FireHero
        v-if="fire"
        :fire="fire"
        :current="display.current"
        :current-label="currentLabel"
        :amounts-masked="amountsMasked"
        :animate-updates="animateUpdates"
        :saving-mode="switchingMode === 'fire' ? null : switchingMode"
        @switch-mode="switchFireMode"
      />
      <section v-else class="hero">
        <div class="hero-top">
          <span class="hero-label">{{ display.current.coverageComplete ? '当前资本' : '已记录资产' }}</span>
          <div class="hero-actions">
            <LoadingButton class="fire-return" :loading="switchingMode === 'fire'" :disabled="saving" loading-label="切换中" @click="switchFireMode()">
              切回 FIRE
            </LoadingButton>
            <AmountVisibilityButton />
          </div>
        </div>

        <h2 class="hero-amount">
          <span class="currency">¥</span>
          <template v-if="amountsMasked">••••</template>
          <template v-else>{{ amountParts.integer }}<span class="fraction">.{{ amountParts.fraction }}</span></template>
        </h2>

        <p v-if="targetAmount !== null" class="hero-gap">
          距 {{ amountsMasked ? '••••' : `¥${shortMoney(targetAmount)}` }} 还差
          <b>{{ amountsMasked ? '••••' : shortMoney(display.projection.remaining ?? 0) }}</b>
        </p>
        <p v-else class="hero-gap">还没有目标，先看看按当前速度能积累多少。</p>

        <div class="hero-stats">
          <div class="stat">
            <span>月均积累</span>
            <b :class="amountsMasked ? '' : amountTone(display.projection.monthlyNetAccumulation)">
              {{ signedLabel(display.projection.monthlyNetAccumulation) }}
            </b>
          </div>
          <span class="divider" aria-hidden="true"></span>
          <div class="stat right">
            <span>组合年化</span>
            <b>{{ formatRate(display.projection.blendedAnnualReturnPercent) }}</b>
          </div>
        </div>

        <GlassTrack
          :progress-percent="display.projection.progressPercent"
          :current-label="currentLabel"
          :eta-label="etaLabel"
          :years="years"
          :milestones="display.projection.milestones"
          :status="display.projection.status"
          :amounts-masked="amountsMasked"
          :animate-updates="animateUpdates"
          :ariaSummary="ariaSummary"
        />

        <p class="eta-line">{{ statusText }}</p>
        <p v-for="note in visibleNotes" :key="note" class="projection-note">{{ note }}</p>
      </section>

      <p v-if="display.current.note" class="coverage-note">
        {{ display.current.note }}
        <RouterLink to="/assets">去补录</RouterLink>
      </p>

      <button v-if="targetAmount === null" type="button" class="set-goal" @click="openAssumptions">
        <span class="set-goal-icon" aria-hidden="true">
          <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="8" /><circle cx="12" cy="12" r="4" /><circle cx="12" cy="12" r="1" fill="currentColor" stroke="none" /></svg>
        </span>
        <span class="set-goal-copy">
          <b>{{ isFireMode ? '设置 FIRE 支出基准' : '设定目标' }}</b>
          <small>{{ isFireMode ? '记账满 1 个完整月自动估算，或手动填写预期月支出' : '先定一个数字，看看多久能到' }}</small>
        </span>
        <span class="set-goal-pulse" aria-hidden="true"></span>
      </button>

      <CapitalActualCard
        :actual="display.actualMonth"
        :is-fire-mode="isFireMode"
        :fire-baseline-monthly-expense="activeFire?.monthlyExpense"
        :amounts-masked="amountsMasked"
        @open-change="openMonthChange"
      />

      <FireInsightsCard
        v-if="fire?.insights"
        :insights="fire.insights"
        :expense-window-months="fire.expenseWindowMonths"
        :amounts-masked="amountsMasked"
      />

      <section v-if="(activeFire?.status ?? display.projection.status) !== 'reached'" class="capital-card forecast-card">
        <CapitalProjectionChart
          embedded
          :points="display.projection.points"
          :target-amount="targetAmount"
          :fire="fire"
          :amounts-masked="amountsMasked"
          :current-total="display.current.total"
          :current-month="currentMonth"
          :monthly-net-accumulation="fire ? display.projection.monthlyNetAccumulation : undefined"
          :blended-annual-return-percent="fire ? display.projection.blendedAnnualReturnPercent : undefined"
          :savings-rate-percent="fire ? fire.savingsRatePercent : undefined"
        />

        <CapitalYearlyTable
          embedded
          :years="display.projection.years"
          :is-fire-mode="isFireMode"
          :eta-month="activeFire ? activeFire.etaMonth : display.projection.etaMonth"
          :target-amount="targetAmount"
          :amounts-masked="amountsMasked"
        />
      </section>

      <section v-else class="capital-card reached-card">
        <template v-if="fire && activeFire">
          <h2>已达成 {{ fire.activeMode === 'lean' ? 'Lean FIRE' : '标准 FIRE' }}</h2>
          <p>
            当前每月可提取 {{ moneyLabel(fire.currentPassiveMonthlyCashflow) }}，已完全覆盖
            {{ moneyLabel(activeFire.monthlyExpense) }}/月 的目标开销。
          </p>
          <CapitalForecastParams
            :amounts-masked="amountsMasked"
            :monthly-net-accumulation="display.projection.monthlyNetAccumulation"
            :blended-annual-return-percent="display.projection.blendedAnnualReturnPercent"
            :savings-rate-percent="fire.savingsRatePercent"
          />
        </template>
        <template v-else>
          <h2>目标已达成</h2>
          <p>{{ amountsMasked ? '••••' : `¥${shortMoney(targetAmount ?? 0)}` }} 的目标已经完成。</p>
        </template>
      </section>

      <CapitalAssumptionsSheet
        :open="sheetOpen"
        :settings="overview?.settings ?? display.settings"
        :fire="overview?.fire"
        :amounts-masked="amountsMasked"
        :current-year="currentYear"
        :effective="display.effective"
        :suggestions="suggestions"
        :preview="previewOverview"
        :saving="saving"
        :server-error="saveError"
        :has-salary-profile="display.hasSalaryProfile ?? false"
        @close="closeAssumptions"
        @preview="handlePreview"
        @save="handleSave"
      />

      <BottomSheet
        :open="monthChangeOpen"
        title="本月变化"
        :subtitle="monthChange ? `${monthChange.from} 至 ${monthChange.to}` : ''"
        @close="monthChangeOpen = false"
      >
        <LoadingState v-if="monthChangeLoading" variant="list" :rows="3" label="正在读取本月变化" />
        <p v-else-if="monthChangeError" class="form-error">{{ monthChangeError }}</p>
        <div v-else-if="monthChange" class="change-list">
          <div class="change-row">
            <span>市值变动</span>
            <b :class="amountsMasked ? '' : amountTone(monthChange.marketValueChange)">{{ signedLabel(monthChange.marketValueChange) }}</b>
          </div>
          <div class="change-row">
            <span>净存入</span>
            <b>{{ signedLabel(monthChange.netDeposit) }}</b>
          </div>
          <div class="change-row">
            <span>生活结余</span>
            <b>{{ signedLabel(monthChange.livingSurplus) }}</b>
          </div>
          <div class="change-row">
            <span>公积金缴存</span>
            <b>{{ signedLabel(monthChange.providentDeposit) }}</b>
          </div>
          <div class="change-row">
            <span>核对差额</span>
            <b>{{ signedLabel(monthChange.reconciliationDifference) }}</b>
          </div>
          <div v-if="monthChange.addedRecords" class="change-row">
            <span>新增记录</span>
            <b>{{ signedLabel(monthChange.addedRecords) }}</b>
          </div>
          <p v-if="monthChange.hasComparableData && monthChange.marketValueChange === null" class="sheet-note">资产范围有变或核对依据不足，暂时无法拆分内部划转和投资收益。</p>
          <p v-for="note in monthChange.notes" :key="note" class="sheet-note">{{ note }}</p>
        </div>
      </BottomSheet>
    </template>

    <AppNav />
  </main>
</template>

<style scoped>
.capital-page {
  font-variant-numeric: tabular-nums;
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.capital-header {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-bottom: 14px;
}

.sr-only {
  position: absolute;
  overflow: hidden;
  width: 1px;
  height: 1px;
  margin: -1px;
  padding: 0;
  border: 0;
  clip: rect(0 0 0 0);
  white-space: nowrap;
}

.capital-header-tabs {
  flex: 1;
  min-width: 0;
}

.capital-header-actions {
  display: flex;
  flex: 0 0 auto;
  align-items: center;
  gap: 8px;
}

.header-action {
  display: grid;
  flex: 0 0 auto;
  width: 44px;
  height: 44px;
  padding: 0;
  border: 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-header-button);
  color: var(--color-text-primary);
  place-items: center;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

@media (hover: hover) and (pointer: fine) {
  .header-action:hover {
    background: var(--color-bg-hover);
  }
}

.header-action:active {
  transform: scale(0.95);
  transition-duration: var(--motion-press-in);
}

.hero {
  position: relative;
  overflow: hidden;
  padding: 20px;
  border-radius: var(--radius-card);
  border: 1px solid var(--color-hero-border);
  background: var(--color-hero-card-bg);
  color: var(--color-hero-text);
}

.hero-top {
  position: relative;
  z-index: 1;
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.hero-actions {
  display: flex;
  align-items: center;
  gap: 4px;
}

.fire-return {
  min-height: var(--touch-target);
  padding: 0 12px;
  border: 1px solid var(--color-hero-border);
  border-radius: var(--radius-control);
  background: var(--color-hero-chip);
  color: inherit;
  font-size: var(--text-caption);
  font-weight: 600;
}

.hero-label {
  color: var(--color-hero-text-secondary);
  font-size: 13px;
  font-weight: 500;
}

.hero-amount {
  position: relative;
  z-index: 1;
  margin: 8px 0 4px;
  font-size: 50px;
  font-variant-numeric: tabular-nums;
  font-weight: 800;
  letter-spacing: -0.045em;
  line-height: 1.02;
}

.hero-amount .currency {
  margin-right: 1px;
  font-size: 23px;
  font-weight: 700;
  vertical-align: 7px;
}

.hero-amount .fraction {
  color: var(--color-hero-text-muted);
  font-size: 23px;
  font-weight: 700;
}

.hero-gap {
  position: relative;
  z-index: 1;
  margin: 0;
  font-size: 15px;
  font-weight: 600;
}

.hero-gap b {
  color: var(--color-text-link);
  font-weight: 700;
}

.hero-stats {
  position: relative;
  z-index: 1;
  display: grid;
  grid-template-columns: 1fr 1px 1fr;
  gap: 14px;
  align-items: center;
  margin-top: 18px;
}

.stat {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.stat.right {
  text-align: right;
}

.stat span {
  color: var(--color-hero-text-secondary);
  font-size: 11px;
  font-weight: 500;
}

.stat b {
  font-size: 28px;
  font-variant-numeric: tabular-nums;
  font-weight: 800;
  letter-spacing: -0.03em;
  line-height: 1.1;
}

.divider {
  width: 1px;
  height: 34px;
  background: var(--color-hero-border);
}

.eta-line {
  position: relative;
  z-index: 1;
  margin: 6px 0 0;
  color: var(--color-hero-text-secondary);
  font-size: 12px;
}

.projection-note {
  position: relative;
  z-index: 1;
  margin: 4px 0 0;
  color: var(--color-hero-text-secondary);
  font-size: 11px;
  line-height: 1.5;
}

.coverage-note {
  margin: 10px 0 0;
  padding: 10px 12px;
  border-radius: var(--radius-control);
  background: var(--color-warning-bg);
  color: var(--color-warning);
  font-size: 12px;
  line-height: 1.5;
}

.coverage-note a {
  color: inherit;
  font-weight: 600;
}

.set-goal {
  display: flex;
  align-items: center;
  gap: 12px;
  width: 100%;
  min-height: 64px;
  margin-top: 14px;
  padding: 10px 16px;
  border: 0;
  border-radius: var(--radius-control);
  background: var(--color-btn-primary-bg);
  color: var(--color-btn-primary-fg);
  text-align: left;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.set-goal:hover {
  background: var(--color-btn-primary-bg-hover);
}

.set-goal:active {
  background: var(--color-btn-primary-bg-active);
  transform: scale(0.98);
  transition-duration: var(--motion-press-in);
}

.set-goal-icon {
  display: grid;
  flex: 0 0 auto;
  width: 38px;
  height: 38px;
  border-radius: 50%;
  background: color-mix(in srgb, currentColor 9%, transparent);
  place-items: center;
}

.set-goal-icon svg {
  width: 22px;
  height: 22px;
  fill: none;
  stroke: currentColor;
  stroke-linecap: round;
  stroke-linejoin: round;
  stroke-width: 1.7;
}

.set-goal-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.set-goal-copy b {
  font-size: 15px;
  font-weight: 700;
}

.set-goal-copy small {
  color: color-mix(in srgb, var(--color-on-brand) 78%, transparent);
  font-size: 12px;
}

.set-goal-pulse {
  width: 10px;
  height: 10px;
  margin-left: auto;
  border-radius: 50%;
  background: var(--color-btn-primary-fg);
}

@media (prefers-reduced-motion: reduce) {
  .header-action:active,
  .set-goal:active {
    transform: none;
  }
}

.capital-card {
  margin-top: 14px;
  padding: 17px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.reached-card h2 {
  margin: 0;
  font-size: var(--text-headline);
  font-weight: 700;
}

.reached-card p {
  margin: 6px 0 0;
  color: var(--color-text-secondary);
  font-size: 13px;
}

.state {
  padding: 24px 0;
  color: var(--color-text-secondary);
  font-size: 13px;
  text-align: center;
}

.state-link {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  color: var(--color-brand);
  font-weight: 600;
  text-decoration: none;
}

.form-error {
  margin: 0;
  color: var(--color-error);
  font-size: 12px;
}

.change-list {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.change-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 8px 0;
  border-bottom: 1px solid var(--color-border-subtle);
  color: var(--color-text-secondary);
  font-size: 13px;
}

.change-row b {
  color: var(--color-text-primary);
  font-variant-numeric: tabular-nums;
}

.sheet-note {
  margin: 8px 0 0;
  color: var(--color-text-secondary);
  font-size: 12px;
  line-height: 1.5;
}
</style>
