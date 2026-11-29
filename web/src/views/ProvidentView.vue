<script setup lang="ts">
import { navigateBack } from '../utils/navigation'
import BackButton from '../components/BackButton.vue'
import LoadingButton from '../components/LoadingButton.vue'
import MoneyAmount from '../components/MoneyAmount.vue'
import LoadingState from '../components/LoadingState.vue'
import CashAdjustmentLink from '../components/CashAdjustmentLink.vue'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { depositProvident, fetchProvidentOverview, withdrawProvident, setProvidentOpening } from '../api/provident'
import { fetchPlanOverview, pausePlan, resumePlan, savePlan } from '../api/plans'
import { ApiError, getApiErrorMessage } from '../api/client'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { toast } from '../composables/useMessage'
import { useUnsavedSheet } from '../composables/useUnsavedSheet'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import AppNav from '../components/AppNav.vue'
import BottomSheet from '../components/BottomSheet.vue'
import ConfirmSheet from '../components/ConfirmSheet.vue'
import { amountTone, formatBusinessDate, formatMoney, parseAmount, todayInBusinessTimeZone } from '../utils/format'
import { formatPeriodLabel } from '../utils/period'
import { createRequestId } from '../utils/request'
import type { PlanOverview } from '../types/plan'
import type { ProvidentActivity, ProvidentOverview } from '../types/provident'

type SheetKind = 'opening' | 'record'

const router = useRouter()
const today = todayInBusinessTimeZone()
const { amountsMasked, maskMoney, maskSignedMoney } = useAmountPrivacy()
const overview = ref<ProvidentOverview | null>(null)
const planOverview = ref<PlanOverview | null>(null)
const isLoading = ref(false)
const errorMessage = ref('')
const sheet = ref<SheetKind | null>(null)
const requestId = ref(createRequestId())
const depositRequestId = ref(createRequestId())
const withdrawalRequestId = ref(createRequestId())
let planRequestId = createRequestId()
let planStatusRequestId = createRequestId()
const isSaving = ref(false)
const formError = ref('')
const form = reactive({
  amount: '',
  depositAmount: '',
  withdrawalAmount: '',
  note: '',
  relatedCashAdjustmentId: null as string | null,
  monthlyEnabled: false,
  monthlyAmount: '',
  monthlyDay: '15',
  monthlyTime: '09:00'
})

const { discardOpen, requestClose, resolveDiscard } = useUnsavedSheet(
  () => requestId.value,
  () => sheet.value !== null,
  () => isSaving.value,
  () => ({ ...form }),
  closeSheet
)

const depositPlan = computed(() =>
  planOverview.value?.plans.find((plan) => plan.type === 'providentDeposit') ?? null)

const monthLabel = computed(() =>
  overview.value ? formatPeriodLabel(overview.value.periodFrom, 'month') : '')
const sheetTitle = computed(() =>
  sheet.value === 'opening' ? '录入公积金余额' : '缴存/提取')
const sheetNote = computed(() =>
  sheet.value === 'opening'
    ? '记录已有的公积金余额，不计入缴存、工资或生活收入。'
    : '缴存与提取可只填其中一项。')
const depositAmount = computed(() => parseAmount(form.depositAmount))
const withdrawalAmount = computed(() => parseAmount(form.withdrawalAmount))
const monthlyAmount = computed(() => parseAmount(form.monthlyAmount))
const monthlyDay = computed(() => Number(form.monthlyDay))
const monthlyValuesChanged = computed(() => {
  const plan = depositPlan.value

  if (!form.monthlyEnabled) {
    return false
  }

  if (!plan) {
    return true
  }

  return monthlyAmount.value !== plan.amount
    || monthlyDay.value !== plan.dayOfMonth
    || form.monthlyTime.slice(0, 5) !== plan.time.slice(0, 5)
})
const monthlyPlanChanged = computed(() => {
  const plan = depositPlan.value

  if (!form.monthlyEnabled) {
    return plan?.isActive ?? false
  }

  return !plan || !plan.isActive || monthlyValuesChanged.value
})
const monthlyValid = computed(() => !form.monthlyEnabled || (
  (monthlyAmount.value ?? 0) > 0
  && Number.isInteger(monthlyDay.value)
  && monthlyDay.value >= 1
  && monthlyDay.value <= 31
  && form.monthlyTime !== ''
))
const canSubmit = computed(() => {
  if (isSaving.value) {
    return false
  }

  if (sheet.value === 'opening') {
    const amount = parseAmount(form.amount)
    return amount !== null && amount >= 0
  }

  if (sheet.value !== 'record') {
    return false
  }

  if (!monthlyValid.value) {
    return false
  }

  const deposit = depositAmount.value
  const withdrawal = withdrawalAmount.value

  if ((deposit ?? 0) < 0 || (withdrawal ?? 0) < 0) {
    return false
  }

  return (deposit ?? 0) > 0 || (withdrawal ?? 0) > 0 || monthlyPlanChanged.value
})

onMounted(loadPage)

watch(
  () => form.monthlyEnabled,
  (enabled) => {
    if (enabled && !form.monthlyAmount.trim() && (depositAmount.value ?? 0) > 0) {
      form.monthlyAmount = form.depositAmount
    }
  }
)

async function loadPage(): Promise<void> {
  await Promise.all([loadOverview(), loadPlan()])
}

async function loadOverview(): Promise<void> {
  isLoading.value = true
  errorMessage.value = ''

  try {
    overview.value = await fetchProvidentOverview()
  } catch (error) {
    overview.value = null

    if (error instanceof ApiError && error.status === 404) {
      await router.replace({ name: 'setup' })
      return
    }

    errorMessage.value = getApiErrorMessage(error, '公积金数据加载失败，请重试。')
  } finally {
    isLoading.value = false
  }
}

async function loadPlan(): Promise<void> {
  try {
    planOverview.value = await fetchPlanOverview()
  } catch {
    planOverview.value = null
  }
}

function openSheet(kind: SheetKind): void {
  sheet.value = kind
  requestId.value = createRequestId()
  depositRequestId.value = createRequestId()
  withdrawalRequestId.value = createRequestId()
  planRequestId = createRequestId()
  planStatusRequestId = createRequestId()
  form.amount = ''
  form.depositAmount = ''
  form.withdrawalAmount = ''
  form.note = ''
  form.relatedCashAdjustmentId = null
  formError.value = ''

  const plan = depositPlan.value
  form.monthlyEnabled = plan?.isActive ?? false
  form.monthlyAmount = plan ? String(plan.amount) : ''
  form.monthlyDay = plan?.dayOfMonth ? String(plan.dayOfMonth) : '15'
  form.monthlyTime = plan?.time.slice(0, 5) || '09:00'
}

function closeSheet(): void {
  if (!isSaving.value) {
    sheet.value = null
  }
}

async function submit(): Promise<void> {
  if (!sheet.value || !canSubmit.value) {
    return
  }

  formError.value = ''

  if (sheet.value === 'opening') {
    const balance = parseAmount(form.amount)

    if (balance === null) {
      formError.value = '请输入有效的余额，最多两位小数。'
      return
    }

    isSaving.value = true

    try {
      await setProvidentOpening({
        balance,
        businessDate: today,
        note: form.note.trim(),
        requestId: requestId.value
      })
      toast.success('起始公积金已录入')
      sheet.value = null
      await loadOverview()
    } catch (error) {
      toast.error(getApiErrorMessage(error, '保存失败，请重试。'))
    } finally {
      isSaving.value = false
    }

    return
  }

  const deposit = depositAmount.value ?? 0
  const withdrawal = withdrawalAmount.value ?? 0

  if (deposit <= 0 && withdrawal <= 0 && !monthlyPlanChanged.value) {
    formError.value = '请至少填写缴存或提取其中一项。'
    return
  }

  if (form.depositAmount.trim() && depositAmount.value === null) {
    formError.value = '缴存金额格式不正确，最多两位小数。'
    return
  }

  if (form.withdrawalAmount.trim() && withdrawalAmount.value === null) {
    formError.value = '提取金额格式不正确，最多两位小数。'
    return
  }

  if (form.monthlyEnabled && (monthlyAmount.value ?? 0) <= 0) {
    formError.value = '请填写有效的每月缴存金额。'
    return
  }

  if (form.monthlyEnabled && (!Number.isInteger(monthlyDay.value) || monthlyDay.value < 1 || monthlyDay.value > 31)) {
    formError.value = '每月缴存日期须为 1 至 31。'
    return
  }

  if (form.monthlyEnabled && form.monthlyTime === '') {
    formError.value = '请选择每月缴存的执行时间。'
    return
  }

  isSaving.value = true
  let deposited = false
  const messages: string[] = []

  try {
    const plan = depositPlan.value

    if (form.monthlyEnabled) {
      const amount = monthlyAmount.value ?? 0
      const time = form.monthlyTime.length === 5 ? `${form.monthlyTime}:00` : form.monthlyTime

      if (monthlyValuesChanged.value) {
        await savePlan({
          id: plan?.id ?? null,
          type: 'providentDeposit',
          name: plan?.name ?? '',
          amount,
          cycle: 'monthly',
          dayOfMonth: monthlyDay.value,
          dayOfWeek: null,
          time,
          startDate: plan?.startDate ?? today,
          fundPositionId: null,
          requestId: planRequestId,
          expectedVersion: plan?.version ?? null
        })
        messages.push(plan ? '每月缴存已更新' : '每月缴存已设置')
      }

      if (plan && !plan.isActive) {
        await resumePlan(plan.id, planStatusRequestId)
        messages.push('已恢复每月缴存')
      }
    } else if (plan?.isActive) {
      await pausePlan(plan.id, planStatusRequestId)
      messages.push('每月缴存已暂停')
    }

    if (deposit > 0) {
      await depositProvident({
        amount: deposit,
        businessDate: today,
        note: form.note.trim(),
        relatedCashAdjustmentId: null,
        requestId: depositRequestId.value
      })
      deposited = true
      messages.push('缴存已记录')
    }

    if (withdrawal > 0) {
      await withdrawProvident({
        amount: withdrawal,
        businessDate: today,
        note: form.note.trim(),
        relatedCashAdjustmentId: form.relatedCashAdjustmentId,
        requestId: withdrawalRequestId.value
      })
      messages.push('提取已记录')
    }

    sheet.value = null
    await Promise.all([loadOverview(), loadPlan()])
    toast.success(messages.length === 1 ? messages[0]! : '公积金设置已保存')
  } catch (error) {
    const prefix = messages.length ? `${messages.join('，')}；` : ''
    toast.error(deposited
      ? `${prefix}缴存已登记，但提取保存失败：${getApiErrorMessage(error, '请稍后单独补记提取。')}`
      : `${prefix}${getApiErrorMessage(error, '保存失败，请重试。')}`)
  } finally {
    isSaving.value = false
  }
}

function activityAmount(activity: ProvidentActivity): string {
  return `${activity.type === 'withdrawal' ? '−' : '+'}${formatMoney(activity.amount)}`
}

function activityAmountClass(activity: ProvidentActivity): string {
  if (activity.type === 'opening') {
    return 'transfer'
  }

  return activity.type === 'deposit' ? 'amount-gain' : 'amount-loss'
}

function activityNote(activity: ProvidentActivity): string {
  return activity.note ?? (activity.type === 'opening' ? '已有余额，不计入缴存' : activity.type === 'deposit' ? '个人＋单位合计' : '公积金 → 现金')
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

    <LoadingState v-if="isLoading && !overview" variant="hero" label="正在读取公积金" />
    <LoadingState v-if="isLoading && !overview" variant="list" :rows="3" label="正在读取公积金明细" />

    <section v-else-if="errorMessage" class="state">
      <p>{{ errorMessage }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="loadPage">重新加载</LoadingButton>
    </section>

    <template v-else-if="overview">
      <section class="provident-hero">
        <p class="hero-label">
          公积金余额
          <span class="hero-tag">个人＋单位</span>
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance"><span>¥</span><MoneyAmount :value="overview.balance" prefix="" /></h2>
        <p class="hero-meta">截至 {{ formatBusinessDate(overview.asOfDate) }}</p>
        <div class="hero-metrics">
          <div>
            <span>本月缴存</span>
            <b :class="amountsMasked ? '' : amountTone(overview.monthDeposit)">{{ maskSignedMoney(overview.monthDeposit) }}</b>
          </div>
          <div>
            <span>本月提取</span>
            <b :class="amountsMasked ? '' : amountTone(-overview.monthWithdrawal)">
              {{ amountsMasked ? '••••' : (overview.monthWithdrawal > 0 ? `−${formatMoney(overview.monthWithdrawal)}` : formatMoney(0)) }}
            </b>
          </div>
          <div>
            <span>余额净变动</span>
            <b :class="amountsMasked ? '' : amountTone(overview.netChange)">{{ maskSignedMoney(overview.netChange) }}</b>
          </div>
        </div>
      </section>

      <div class="provident-actions">
        <button type="button" class="action-secondary" @click="openSheet('opening')">录入余额</button>
        <button type="button" class="action-primary" @click="openSheet('record')">缴存/提取</button>
      </div>

      <p v-if="!overview.isConfigured" class="hint">
        尚未记录公积金，先录入余额或记录缴存。
      </p>

      <div class="section-head">
        <h2>余额变动</h2>
        <span class="meta">{{ monthLabel }}</span>
      </div>

      <section v-if="overview.activities.length" class="activity-card">
        <div v-for="activity in overview.activities" :key="activity.id" class="activity-row">
          <span class="activity-mark">{{ activity.type === 'opening' ? '始' : activity.type === 'deposit' ? '存' : '提' }}</span>
          <span class="activity-copy">
            <strong>{{ activity.type === 'opening' ? '起始公积金' : activity.type === 'deposit' ? '公积金缴存' : '公积金提取' }}</strong>
            <small>{{ activityNote(activity) }} · 余额 {{ maskMoney(activity.balanceAfter, '') }}</small>
          </span>
          <b class="activity-value" :class="amountsMasked ? '' : activityAmountClass(activity)">{{ amountsMasked ? '••••' : activityAmount(activity) }}</b>
        </div>
      </section>

      <div v-else class="empty-state">
        <p>本月还没有缴存或提取记录</p>
      </div>
    </template>

    <BottomSheet
      :open="sheet !== null"
      :title="sheetTitle"
      :subtitle="sheet === 'opening' ? '记录已有余额，按今天入账' : '缴存与提取可一起登记'"
      :close-disabled="isSaving"
      @close="requestClose"
    >
      <div class="summary-line">
        <span>当前公积金余额</span>
        <b>¥{{ formatMoney(overview?.balance) }}</b>
      </div>

      <form class="form-stack" @submit.prevent="submit">
        <template v-if="sheet === 'opening'">
          <label class="form-field">
            <span>起始余额（元）</span>
            <input
              v-model="form.amount"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              @input="formError = ''"
            />
          </label>
        </template>

        <template v-else>
          <label class="form-field">
            <span>缴存金额（元）</span>
            <input
              v-model="form.depositAmount"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              @input="formError = ''"
            />
            <small>个人＋单位合计，可留空。</small>
          </label>

          <label class="form-field">
            <span>提取金额（元）</span>
            <input
              v-model="form.withdrawalAmount"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0.00"
              @input="formError = ''"
            />
            <small>提取后等额转入现金，可留空。</small>
          </label>

          <section class="monthly-setting">
            <label class="monthly-toggle">
              <input v-model="form.monthlyEnabled" type="checkbox" />
              <span>
                <b>每月自动缴存</b>
                <small v-if="depositPlan">
                  当前每月 {{ depositPlan.dayOfMonth }} 日 ¥{{ formatMoney(depositPlan.amount) }}{{ depositPlan.isActive ? '' : '（已暂停）' }}
                </small>
              </span>
            </label>
            <Transition name="collapse-reveal">
              <div v-if="form.monthlyEnabled" class="monthly-fields">
                <div class="form-row">
                  <label class="form-field">
                    <span>每月金额（元）</span>
                    <input
                      v-model="form.monthlyAmount"
                      type="text"
                      inputmode="decimal"
                      autocomplete="off"
                      placeholder="0.00"
                      @input="formError = ''"
                    />
                  </label>
                  <label class="form-field">
                    <span>每月日期</span>
                    <input v-model="form.monthlyDay" type="text" inputmode="numeric" pattern="[0-9]*" maxlength="2" autocomplete="off" placeholder="15" @input="formError = ''" />
                  </label>
                </div>
                <label class="form-field">
                  <span>执行时间</span>
                  <input v-model="form.monthlyTime" type="time" @input="formError = ''" />
                </label>
                <small class="form-hint">当月没有该日期时按当月最后一天执行。</small>
              </div>
            </Transition>
          </section>
        </template>

        <label class="form-field">
          <span>备注</span>
          <input v-model="form.note" type="text" maxlength="200" placeholder="选填" />
        </label>

        <CashAdjustmentLink v-if="sheet === 'record' && (withdrawalAmount ?? 0) > 0" v-model="form.relatedCashAdjustmentId" :business-date="today" :cash-effect="withdrawalAmount ?? 0" :disabled="isSaving" />
        <p class="form-note">{{ sheetNote }}</p>
        <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>

        <div class="form-actions">
          <button type="button" class="secondary-button" :disabled="isSaving" @click="requestClose">
            取消
          </button>
          <LoadingButton class="primary-button" type="submit" :loading="isSaving" :disabled="!canSubmit" loading-label="保存中…">
            保存
          </LoadingButton>
        </div>
      </form>
    </BottomSheet>
    <ConfirmSheet
      :open="discardOpen"
      title="放弃修改？"
      message="离开后，本次填写的内容会丢失。"
      confirm-label="放弃修改"
      cancel-label="继续编辑"
      danger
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


.provident-hero {
  padding: var(--card-padding);
  border-radius: var(--radius-card);
  background: linear-gradient(180deg, var(--color-hero-bg) 0%, var(--color-hero-bg-end) 100%);
  box-shadow: var(--shadow-hero);
  color: var(--color-hero-text);
}

.hero-label {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.hero-tag {
  padding: 2px 8px;
  border-radius: var(--radius-pill);
  background: var(--color-hero-surface);
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.hero-balance {
  margin: 10px 0 0;
  color: var(--color-hero-text);
  font-size: clamp(2rem, 10.5vw, 2.375rem);
  font-weight: 700;
  letter-spacing: -0.04em;
  line-height: 1.2;
  font-variant-numeric: tabular-nums;
}

.hero-balance span {
  margin-right: 5px;
  color: var(--color-hero-text-secondary);
  font-size: 1.1875rem;
  font-weight: 500;
  letter-spacing: 0;
}

.hero-meta {
  margin: 8px 0 0;
  color: var(--color-hero-text-muted);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.hero-metrics {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 10px;
  margin-top: 20px;
}

.hero-metrics > div + div {
  padding-left: 12px;
  border-left: 1px solid var(--color-hero-border);
}

.hero-metrics span {
  display: block;
  color: var(--color-hero-text-secondary);
  font-size: var(--text-caption);
}

.hero-metrics b {
  display: block;
  margin-top: 7px;
  color: var(--color-hero-text);
  font-size: 0.9375rem;
  font-weight: 600;
  letter-spacing: -0.3px;
  font-variant-numeric: tabular-nums;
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

.hint,
.summary-note {
  margin: 14px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.summary-line {
  border-radius: 16px;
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
  background: var(--color-brand-soft);
  color: var(--color-brand);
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

.summary-note {
  text-align: center;
}

.monthly-setting {
  display: flex;
  flex-direction: column;
  gap: 0;
  overflow: hidden;
  border-radius: 16px;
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
