<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, getApiErrorMessage } from '../api/client'
import { fetchPlanOverview } from '../api/plans'
import { fetchProvidentOverview } from '../api/provident'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import AppNav from '../components/AppNav.vue'
import BackButton from '../components/BackButton.vue'
import BottomSheet from '../components/BottomSheet.vue'
import CashAdjustmentLink from '../components/CashAdjustmentLink.vue'
import ConfirmSheet from '../components/ConfirmSheet.vue'
import LoadingButton from '../components/LoadingButton.vue'
import LoadingState from '../components/LoadingState.vue'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { toast } from '../composables/useMessage'
import { useProvidentForm, type PlanStatus } from '../composables/useProvidentForm'
import { useUnsavedSheet } from '../composables/useUnsavedSheet'
import type { AutoPlan } from '../types/plan'
import type { ProvidentActivity, ProvidentActivityType, ProvidentOverview } from '../types/provident'
import { amountTone, formatBusinessDate, todayInBusinessTimeZone } from '../utils/format'
import { navigateBack } from '../utils/navigation'
import { formatPeriodLabel } from '../utils/period'
import { providentActivities, shiftProvidentMonth } from '../utils/providentPresentation'

const router = useRouter()
const today = todayInBusinessTimeZone()
const currentMonth = today.slice(0, 7)
const { amountsMasked, maskMoney, maskSignedMoney } = useAmountPrivacy()
const overview = ref<ProvidentOverview | null>(null)
const selectedMonth = ref<string>()
const loadedMonth = ref<string>()
const monthLoading = ref(false)
const monthError = ref('')
const planStatus = ref<PlanStatus>('loading')
const depositPlan = ref<AutoPlan | null>(null)
let monthRequest = 0
let planRequest = 0

type ActivityFilter = 'all' | Exclude<ProvidentActivityType, 'opening'>
const filters: { type: ActivityFilter; label: string }[] = [
  { type: 'all', label: '全部' },
  { type: 'deposit', label: '缴存' },
  { type: 'withdrawal', label: '提取' }
]
const activityFilter = ref<ActivityFilter>('all')
const visibleActivities = computed(() => (overview.value?.activities ?? [])
  .filter((activity) => activityFilter.value === 'all' || activity.type === activityFilter.value))
const historyMonth = computed(() => selectedMonth.value !== undefined)
const readyMonth = computed(() => overview.value !== null && selectedMonth.value === loadedMonth.value)
const monthLabel = computed(() => {
  const monthStart = readyMonth.value ? overview.value?.periodFrom : `${selectedMonth.value ?? currentMonth}-01`
  return monthStart ? formatPeriodLabel(monthStart, 'month') : ''
})
const monthPrefix = computed(() => historyMonth.value ? `${Number(selectedMonth.value?.slice(5))}月` : '本月')
const canSetOpening = computed(() => overview.value
  && (overview.value.canSetOpeningToday ?? !overview.value.isConfigured))
const hasYearTotals = computed(() => readyMonth.value && overview.value?.yearDeposit != null
  && overview.value.yearWithdrawal != null && overview.value.yearNetChange != null)
const hasClosingCoverage = computed(() => {
  const snapshot = overview.value
  if (!snapshot) return false
  if (snapshot.coverageStartDate === undefined) return true
  return snapshot.coverageStartDate !== null && snapshot.coverageStartDate <= snapshot.periodTo
})
const planSummary = computed(() => {
  if (planStatus.value === 'loading') return '每月自动缴存：读取中…'
  if (planStatus.value === 'error') return '每月自动缴存状态读取失败'
  if (!depositPlan.value) return '每月自动缴存：未开启'
  return depositPlan.value.isActive
    ? `每月 ${depositPlan.value.dayOfMonth} 日自动缴存 ${maskMoney(depositPlan.value.amount)}`
    : '每月自动缴存已暂停'
})

const drawerPlanSummary = computed(() => {
  const plan = depositPlan.value
  if (!plan || planStatus.value !== 'loaded') return planSummary.value
  return `当前每月 ${plan.dayOfMonth} 日 ${maskMoney(plan.amount)}${plan.isActive ? '' : '（已暂停）'}`
})

const {
  sheet, sessionId, form, formError, sensitiveError, isSaving, locked, canSubmit, progress, blocked,
  currentHasProgress, openingNeedsAttention, depositDone, withdrawalDone, planSaved, planTransitionDone,
  withdrawalAmount, amountExceeded, openSheet, closeSheet, syncPlan, togglePlan, touchPlan, clearError, submit
} = useProvidentForm({
  today,
  balance: () => overview.value?.balance ?? 0,
  setBalance: (balance) => { if (overview.value) overview.value = { ...overview.value, balance } },
  plan: () => depositPlan.value,
  planStatus: () => planStatus.value,
  refresh: () => loadPage(true),
  onSuccess: (message) => toast.success(() => amountsMasked.value ? '公积金操作已保存' : message),
  onError: (message) => toast.error(() => amountsMasked.value ? '公积金操作未完成，请查看表单提示。' : message)
})
const { discardOpen, requestClose, resolveDiscard, updateDefault } = useUnsavedSheet(
  () => sessionId.value,
  () => sheet.value !== null,
  () => isSaving.value,
  () => ({ ...form.value }),
  closeSheet,
  () => currentHasProgress.value
)
const closeMessage = computed(() => {
  if (blocked.value) return [...progress.value, '请求标识有冲突，请核对原记录。本次登记将保留。'].join('。')
  if (progress.value.length) return [...progress.value, '重新打开可继续处理本次登记。'].join('。')
  return '离开后，本次填写的内容会丢失。'
})
const withdrawalGuidance = computed(() => form.value.relatedCashAdjustmentId
  ? '提取与所选核对关联，日期、方向及可抵扣差额由保存时校验。'
  : '作为独立提取，等额转入现金。此前已核对的提取可先选关联记录。')

onMounted(() => { void loadPage() })

async function loadPage(fresh = false): Promise<void> {
  await Promise.all([loadOverview(fresh), loadPlan(fresh)])
}

async function loadOverview(fresh = false): Promise<void> {
  const request = ++monthRequest
  monthLoading.value = true
  monthError.value = ''
  try {
    const target = selectedMonth.value
    const result = await fetchProvidentOverview(target, fresh ? { fresh: true } : undefined)
    if (request === monthRequest) {
      overview.value = result
      loadedMonth.value = target
    }
  } catch (cause) {
    if (request !== monthRequest) return
    if (!overview.value && cause instanceof ApiError && cause.status === 404) {
      await router.replace({ name: 'setup' })
      return
    }
    monthError.value = getApiErrorMessage(cause, '公积金数据读取失败，请重试。')
  } finally {
    if (request === monthRequest) monthLoading.value = false
  }
}

async function loadPlan(fresh = false): Promise<void> {
  const request = ++planRequest
  planStatus.value = 'loading'
  try {
    const result = await fetchPlanOverview(fresh ? { fresh: true } : undefined)
    if (request !== planRequest) return
    depositPlan.value = result.plans.find((plan) => plan.type === 'providentDeposit') ?? null
    planStatus.value = 'loaded'
    const defaults = syncPlan()
    if (sheet.value === 'record' && defaults) {
      for (const [field, value] of Object.entries(defaults)) updateDefault(field, value)
    }
  } catch {
    if (request === planRequest) planStatus.value = 'error'
  }
}

function selectMonth(month?: string): void {
  selectedMonth.value = month === currentMonth ? undefined : month
  activityFilter.value = 'all'
  void loadOverview()
}

function stepMonth(offset: number): void {
  selectMonth(shiftProvidentMonth(selectedMonth.value ?? currentMonth, offset))
}

function fillFullWithdrawal(): void {
  form.value.withdrawalAmount = String(overview.value?.balance ?? 0)
  clearError()
}

function activityValue(activity: ProvidentActivity): number {
  return activity.type === 'withdrawal' ? -activity.amount : activity.amount
}

function activityNote(activity: ProvidentActivity): string {
  return (!amountsMasked.value && activity.note) || providentActivities[activity.type].note
}

function goBack(): void {
  navigateBack(router)
}
</script>

<template>
  <main class="page provident-page with-nav">
    <header class="provident-header asset-page-header">
      <BackButton @back="goBack" />
      <h1>公积金</h1>
    </header>

    <template v-if="!overview">
      <LoadingState v-if="monthLoading" variant="hero" label="正在读取公积金" />
      <section v-else-if="monthError" class="state">
        <p>{{ amountsMasked ? '公积金数据读取失败。' : monthError }}</p>
        <button type="button" class="secondary-button" @click="loadOverview(true)">重新加载</button>
      </section>
    </template>

    <template v-else>
      <section class="provident-hero investment-hero">
        <p class="hero-label">
          公积金余额
          <span class="hero-tag">个人＋单位</span>
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance"><span v-if="!amountsMasked" class="hero-currency">¥</span>{{ maskMoney(overview.balance, '') }}</h2>
        <p class="hero-meta">截至 {{ formatBusinessDate(overview.asOfDate) }}</p>
        <div v-if="readyMonth && !monthError" class="hero-metrics">
          <div>
            <span>{{ monthPrefix }}缴存</span>
            <b :class="amountsMasked ? '' : amountTone(overview.monthDeposit)">{{ maskSignedMoney(overview.monthDeposit) }}</b>
          </div>
          <div>
            <span>{{ monthPrefix }}提取</span>
            <b :class="amountsMasked ? '' : amountTone(-overview.monthWithdrawal)">{{ maskSignedMoney(-overview.monthWithdrawal) }}</b>
          </div>
          <div>
            <span>余额净变动</span>
            <b :class="amountsMasked ? '' : amountTone(overview.netChange)">{{ maskSignedMoney(overview.netChange) }}</b>
          </div>
        </div>
        <div class="hero-foot">
          <button type="button" class="hero-link" @click="openSheet('record')">
            <span>{{ planSummary }}</span>
            <span v-if="planStatus !== 'error'" class="hero-chevron" aria-hidden="true">›</span>
          </button>
          <button v-if="planStatus === 'error'" type="button" class="hero-link hero-retry" @click="loadPlan(true)">重试</button>
        </div>
      </section>

      <div class="provident-actions">
        <button type="button" class="action-primary" @click="openSheet('record')">缴存/提取</button>
        <button v-if="canSetOpening && !openingNeedsAttention" type="button" class="action-secondary" @click="openSheet('opening')">录入余额</button>
        <button v-if="openingNeedsAttention" type="button" class="action-secondary" @click="openSheet('opening')">查看起始余额登记</button>
      </div>
      <p v-if="overview.hasOpening" class="hint">已录入起始余额，可在历史核对中更正。</p>

      <section v-if="hasYearTotals && !monthError" class="provident-summary year-summary">
        <h2>{{ overview.periodFrom.slice(0, 4) }}年累计</h2>
        <dl>
          <div><dt>累计缴存</dt><dd :class="amountsMasked ? '' : amountTone(overview.yearDeposit)">{{ maskSignedMoney(overview.yearDeposit) }}</dd></div>
          <div><dt>累计提取</dt><dd :class="amountsMasked ? '' : amountTone(-(overview.yearWithdrawal ?? 0))">{{ maskSignedMoney(-(overview.yearWithdrawal ?? 0)) }}</dd></div>
          <div><dt>年度净增</dt><dd :class="amountsMasked ? '' : amountTone(overview.yearNetChange)">{{ maskSignedMoney(overview.yearNetChange) }}</dd></div>
        </dl>
      </section>

      <div class="section-head">
        <h2>余额变动</h2>
        <span class="meta">{{ monthLabel }}</span>
      </div>
      <div class="month-controls" role="group" aria-label="切换公积金月份">
        <button type="button" class="chip" aria-label="上月" :disabled="selectedMonth === '0001-01'" @click="stepMonth(-1)">‹ 上月</button>
        <button type="button" class="chip" aria-label="下月" :disabled="!historyMonth" @click="stepMonth(1)">下月 ›</button>
        <button v-if="historyMonth" type="button" class="chip" @click="selectMonth()">回本月</button>
      </div>

      <LoadingState v-if="monthLoading" variant="list" :rows="2" label="正在读取该月记录" />
      <p v-else-if="monthError" class="month-error" role="alert">
        {{ amountsMasked ? '该月数据读取失败。' : monthError }}
        <button type="button" class="back-link" @click="loadOverview(true)">重试</button>
      </p>
      <template v-else-if="readyMonth">
        <div v-if="historyMonth && overview.closingBalance != null" class="provident-summary month-summary">
          <dl>
            <div>
              <dt>期初余额</dt>
              <dd>{{ overview.hasOpeningCoverage === false ? '—' : maskMoney(overview.openingBalance) }}</dd>
            </div>
            <div>
              <dt>期末余额</dt>
              <dd>{{ hasClosingCoverage ? maskMoney(overview.closingBalance) : '—' }}</dd>
            </div>
          </dl>
          <p v-if="overview.hasOpeningCoverage === false" class="hint">该月月初前尚无余额依据。</p>
        </div>
        <div class="activity-filters" role="group" aria-label="筛选变动类型">
          <button
            v-for="filter in filters"
            :key="filter.type"
            type="button"
            class="chip"
            :aria-pressed="activityFilter === filter.type"
            @click="activityFilter = filter.type"
          >{{ filter.label }}</button>
        </div>
        <section v-if="visibleActivities.length" class="activity-card">
          <div v-for="activity in visibleActivities" :key="activity.id" class="activity-row">
            <span class="activity-mark">{{ providentActivities[activity.type].mark }}</span>
            <span class="activity-copy">
              <strong>{{ providentActivities[activity.type].title }}</strong>
              <small>
                <template v-if="activity.businessDate">{{ formatBusinessDate(activity.businessDate) }} · </template>
                {{ activityNote(activity) }} · 余额 {{ maskMoney(activity.balanceAfter, '') }}
              </small>
            </span>
            <b class="activity-value" :class="amountsMasked ? '' : (activity.type === 'opening' ? 'transfer' : amountTone(activityValue(activity)))">
              {{ activity.type === 'opening' ? maskMoney(activity.amount, '') : maskSignedMoney(activityValue(activity)) }}
            </b>
          </div>
        </section>
        <div v-else class="empty-state">
          <p>{{ activityFilter === 'all' ? '本月暂无公积金变动' : '本月暂无此类变动' }}</p>
        </div>
      </template>
    </template>

    <BottomSheet
      :open="sheet !== null"
      :title="sheet === 'opening' ? '录入公积金余额' : '缴存/提取'"
      :subtitle="sheet === 'opening' ? '记录已有余额，按今天入账' : '缴存与提取可一起登记'"
      :close-disabled="isSaving"
      @close="requestClose"
    >
      <div class="summary-line">
        <span>当前公积金余额</span>
        <b>{{ maskMoney(overview?.balance) }}</b>
        <button type="button" class="back-link drawer-privacy" @click="amountsMasked = !amountsMasked">
          {{ amountsMasked ? '显示金额' : '隐藏金额' }}
        </button>
      </div>
      <p v-if="historyMonth" class="form-note">正在回看历史月份。本次登记使用当前余额，按 {{ formatBusinessDate(today) }} 入账。</p>

      <form class="form-stack" @submit.prevent="submit">
        <template v-if="sheet === 'opening'">
          <label class="form-field">
            <span>起始余额（元）</span>
            <input
              v-model="form.amount"
              :type="amountsMasked ? 'password' : 'text'"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              :disabled="locked"
              @input="clearError"
            />
          </label>
          <small class="form-note">起始余额不计入缴存或收入。</small>
        </template>

        <template v-else>
          <label class="form-field">
            <span>缴存金额（元）</span>
            <input
              v-model="form.depositAmount"
              :type="amountsMasked ? 'password' : 'text'"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              :disabled="locked || depositDone"
              @input="clearError"
            />
            <small>{{ depositDone ? '缴存已记录' : '个人＋单位合计，可留空。' }}</small>
          </label>

          <label class="form-field">
            <span>提取金额（元）</span>
            <input
              v-model="form.withdrawalAmount"
              :type="amountsMasked ? 'password' : 'text'"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              :disabled="locked || withdrawalDone"
              @input="clearError"
            />
            <small>{{ withdrawalGuidance }}</small>
          </label>
          <button
            v-if="!amountsMasked && (overview?.balance ?? 0) > 0 && !locked && !withdrawalDone"
            type="button"
            class="chip full-withdrawal"
            @click="fillFullWithdrawal"
          >全部提取</button>
          <p v-if="amountExceeded" class="form-error" role="alert">
            提取金额超过可用公积金余额。
            <template v-if="!amountsMasked">当前余额 {{ maskMoney(overview?.balance) }}，可加上本次尚未入账的缴存。</template>
          </p>

          <CashAdjustmentLink
            v-if="(withdrawalAmount ?? 0) > 0"
            v-model="form.relatedCashAdjustmentId"
            :business-date="today"
            :cash-effect="withdrawalAmount ?? 0"
            :disabled="locked || withdrawalDone"
            @update:model-value="clearError"
          />

          <section class="monthly-setting">
            <label class="monthly-toggle">
              <input
                v-model="form.monthlyEnabled"
                type="checkbox"
                :disabled="locked || planStatus !== 'loaded' || planTransitionDone"
                @change="togglePlan"
              />
              <span>
                <b>每月自动缴存</b>
                <small>{{ drawerPlanSummary }}</small>
              </span>
            </label>
            <button v-if="planStatus === 'error'" type="button" class="back-link plan-retry" @click="loadPlan(true)">重试读取</button>
            <div v-if="form.monthlyEnabled" class="monthly-fields">
              <div class="form-row">
                <label class="form-field">
                  <span>每月金额（元）</span>
                  <input
                    v-if="amountsMasked"
                    type="text"
                    inputmode="decimal"
                    placeholder="••••"
                    disabled
                  />
                  <input
                    v-else
                    v-model="form.monthlyAmount"
                    type="text"
                    inputmode="decimal"
                    autocomplete="off"
                    placeholder="0.00"
                    :disabled="locked || planSaved || planTransitionDone || planStatus !== 'loaded'"
                    @input="touchPlan"
                  />
                </label>
                <label class="form-field">
                  <span>每月日期</span>
                  <input
                    v-model="form.monthlyDay"
                    type="text"
                    inputmode="numeric"
                    pattern="[0-9]*"
                    maxlength="2"
                    autocomplete="off"
                    :disabled="locked || planSaved || planTransitionDone || planStatus !== 'loaded'"
                    @input="touchPlan"
                  />
                </label>
              </div>
              <label class="form-field">
                <span>执行时间</span>
                <input
                  v-model="form.monthlyTime"
                  type="time"
                  :disabled="locked || planSaved || planTransitionDone || planStatus !== 'loaded'"
                  @input="touchPlan"
                />
              </label>
              <small class="form-hint">当月没有该日期时按当月最后一天执行。</small>
            </div>
          </section>
        </template>

        <label class="form-field">
          <span>备注</span>
          <input v-model="form.note" :type="amountsMasked ? 'password' : 'text'" autocomplete="off" maxlength="200" placeholder="选填" :disabled="locked" @input="clearError" />
        </label>
        <p v-if="progress.length" class="form-note" role="status">{{ progress.join(' · ') }}</p>
        <p v-if="formError" class="form-error" role="alert">
          {{ amountsMasked && sensitiveError ? '保存未完成，请检查填写内容。' : formError }}
        </p>

        <div class="form-actions">
          <button type="button" class="secondary-button" :disabled="isSaving" @click="requestClose">取消</button>
          <LoadingButton class="primary-button" type="submit" :loading="isSaving" :disabled="!canSubmit || amountExceeded" loading-label="保存中…">
            {{ locked && !blocked ? '重试保存' : '保存' }}
          </LoadingButton>
        </div>
      </form>
    </BottomSheet>
    <ConfirmSheet
      :open="discardOpen"
      :title="currentHasProgress ? '离开本次登记？' : '放弃修改？'"
      :message="closeMessage"
      :confirm-label="currentHasProgress ? '暂时离开' : '放弃修改'"
      cancel-label="继续编辑"
      :danger="!currentHasProgress"
      @confirm="resolveDiscard(true)"
      @cancel="resolveDiscard(false)"
    />
    <AppNav />
  </main>
</template>

<style scoped>
.provident-page {
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.provident-header {
  display: flex;
  align-items: center;
  gap: 10px;
  margin-bottom: 16px;
}

.provident-header h1 {
  margin: 0;
  font-size: var(--text-title3);
  font-weight: 700;
  letter-spacing: -0.4px;
}

.hero-foot {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.month-controls,
.activity-filters {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
}

.hero-link {
  display: inline-flex;
  align-items: center;
  justify-content: space-between;
  gap: 6px;
  flex: 1;
  min-width: 0;
  min-height: auto;
  padding: 0;
  border: 0;
  border-radius: 0;
  background: transparent;
  color: inherit;
  font-size: inherit;
  font-weight: 400;
  line-height: inherit;
  text-align: start;
  text-decoration: none;
  font-variant-numeric: tabular-nums;
}

.hero-chevron {
  font-size: 1rem;
  line-height: 1;
  opacity: 0.65;
}

.hero-retry {
  flex: 0 0 auto;
  color: var(--color-hero-text);
  font-weight: 500;
}

.provident-summary {
  margin-top: var(--space-3);
  padding: var(--space-3) var(--space-4);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.provident-summary h2 {
  margin: 0 0 var(--space-2);
  font-size: var(--text-footnote);
}

.provident-summary dl {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: var(--space-2) var(--space-4);
  margin: 0;
}

.provident-summary dt {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.provident-summary dd {
  margin: 3px 0 0;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.month-error {
  font-size: var(--text-footnote);
}

.activity-filters {
  margin: var(--space-3) 0 var(--space-2);
}

.chip {
  min-height: 36px;
  padding: 6px 12px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-pill);
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
  font-size: var(--text-caption);
}

.chip[aria-pressed="true"] {
  border-color: var(--color-brand);
  color: var(--color-brand);
  font-weight: 600;
}

.chip:disabled {
  opacity: 0.5;
}

.full-withdrawal,
.plan-retry {
  align-self: flex-start;
}

.plan-retry {
  margin: 0 var(--space-4) var(--space-2);
}

.provident-actions {
  display: flex;
  gap: 10px;
  margin-top: 16px;
}

.provident-actions button {
  flex: 1;
  min-height: 48px;
  font-size: 0.9375rem;
  font-weight: 600;
}

.hint {
  margin: 14px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.summary-line {
  border-radius: var(--radius-sheet);
  flex-wrap: wrap;
}

.drawer-privacy {
  margin-inline-start: auto;
}

.section-head {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 12px;
  margin: 26px 0 12px;
}

.section-head h2 {
  margin: 0;
  font-size: 1.125rem;
  font-weight: 700;
  letter-spacing: -0.3px;
}

.meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.activity-card {
  overflow: hidden;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.activity-row {
  display: flex;
  align-items: center;
  gap: 12px;
  min-height: 64px;
  padding: 14px 16px;
  border-bottom: 1px solid var(--color-border-subtle);
}

.activity-row:last-child {
  border-bottom: 0;
}

.activity-mark {
  display: inline-flex;
  justify-content: center;
  align-items: center;
  flex: 0 0 auto;
  width: 33px;
  height: 33px;
  border-radius: 50%;
  background: var(--color-tint-violet-bg);
  color: var(--color-tint-violet-fg);
  font-size: 0.75rem;
  font-weight: 500;
}

.activity-copy {
  display: flex;
  flex-direction: column;
  gap: 3px;
  flex: 1;
  min-width: 0;
}

.activity-copy strong {
  font-size: 0.9375rem;
  font-weight: 600;
}

.activity-copy small {
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.activity-value {
  flex: 0 0 auto;
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.transfer {
  color: var(--color-finance-transfer);
}

.empty-state {
  padding: 34px 20px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  text-align: center;
}

.empty-state p {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: 0.8125rem;
}

.monthly-setting {
  display: flex;
  flex-direction: column;
  gap: 0;
  overflow: hidden;
  border-radius: var(--radius-sheet);
  background: var(--color-bg-surface);
}

.monthly-toggle {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  padding: 12px 14px;
  cursor: pointer;
}

.monthly-toggle input {
  width: 18px;
  height: 18px;
  margin: 1px 0 0;
  accent-color: var(--color-brand);
}

.monthly-toggle span {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.monthly-toggle b {
  color: var(--color-text-primary);
  font-size: 0.875rem;
  font-weight: 600;
}

.monthly-toggle small {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
}

.monthly-fields {
  display: flex;
  flex-direction: column;
  gap: 0;
  border-top: 1px solid var(--color-border-subtle);
}

.monthly-fields > .form-hint {
  padding: var(--space-2) var(--space-4) var(--space-3);
}

.monthly-fields > .form-field {
  border-bottom: 0;
}
</style>
