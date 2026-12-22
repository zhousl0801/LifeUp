<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, shallowRef } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { fetchCashOverview, reconcileCash } from '../api/cash'
import { ApiError, getApiErrorMessage } from '../api/client'
import AmountVisibilityButton from '../components/AmountVisibilityButton.vue'
import AppIcon from '../components/AppIcon.vue'
import AppNav from '../components/AppNav.vue'
import BackButton from '../components/BackButton.vue'
import BottomSheet from '../components/BottomSheet.vue'
import ConfirmSheet from '../components/ConfirmSheet.vue'
import LoadingButton from '../components/LoadingButton.vue'
import LoadingState from '../components/LoadingState.vue'
import MoneyAmount from '../components/MoneyAmount.vue'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { toast } from '../composables/useMessage'
import { useUnsavedSheet } from '../composables/useUnsavedSheet'
import type { CashActivity, CashActivityType, CashOverview } from '../types/cash'
import type { EntryKind } from '../types/entry'
import {
  addAmounts,
  amountTone,
  formatBusinessDate,
  formatSignedMoney,
  parseAmount,
  subtractAmounts,
  sumAmounts,
  todayInBusinessTimeZone
} from '../utils/format'
import { navigateBack } from '../utils/navigation'
import { formatPeriodLabel, shiftAnchor } from '../utils/period'
import { createRequestId } from '../utils/request'

type CashFilter = 'all' | CashActivityType

interface ActivityRowItem {
  activity: CashActivity
  note: string
}

interface ActivityGroup {
  date: string
  activities: ActivityRowItem[]
}

const route = useRoute()
const router = useRouter()
function getCurrentMonth(): string {
  return todayInBusinessTimeZone().slice(0, 7)
}

const currentMonth = shallowRef(getCurrentMonth())
const { amountsMasked, maskMoney, maskSignedMoney } = useAmountPrivacy()

const overview = shallowRef<CashOverview | null>(null)
const selectedMonth = computed(() => overview.value?.from?.slice(0, 7) ?? currentMonth.value)
const pendingMonth = shallowRef<string | null>(null)
const loadFailure = shallowRef<{ month: string; message: string } | null>(null)
const isLoading = computed(() => pendingMonth.value !== null)
const filter = shallowRef<CashFilter>('all')
const flowSheetOpen = shallowRef(false)
const selectedAdjustment = shallowRef<CashActivity | null>(null)
const isReconcileOpen = shallowRef(false)
const actualBalance = shallowRef('')
const reason = shallowRef('')
const formError = shallowRef('')
const isSaving = shallowRef(false)
const requestId = shallowRef(createRequestId())
const expectedVersion = shallowRef(0)
const needsReconcileRefresh = shallowRef(false)
const reasonPresets = ['漏记零花', '利息/返现', '多记修正']
let loadSequence = 0
let monthRefreshTimer: ReturnType<typeof setInterval> | undefined

const { discardOpen, requestClose, resolveDiscard } = useUnsavedSheet(
  () => requestId.value,
  () => isReconcileOpen.value,
  () => isSaving.value,
  () => ({ actualBalance: actualBalance.value, reason: reason.value }),
  closeReconcile
)

const filters: Array<{ value: CashFilter; label: string }> = [
  { value: 'all', label: '全部' },
  { value: 'daily', label: '日常收支' },
  { value: 'assetTransfer', label: '资产流转' },
  { value: 'adjustment', label: '余额调整' }
]

const monthLabel = computed(() =>
  overview.value?.from
    ? formatPeriodLabel(overview.value.from, 'month')
    : formatPeriodLabel(`${selectedMonth.value}-01`, 'month'))

const isCurrentMonth = computed(() => selectedMonth.value === currentMonth.value)
const minMonth = computed(() => (overview.value?.cashCoverageStartDate ?? overview.value?.ledgerStartDate)?.slice(0, 7) ?? null)
const navigationMonth = computed(() => pendingMonth.value ?? selectedMonth.value)
const canGoPrev = computed(() => minMonth.value === null || navigationMonth.value > minMonth.value)
const canGoNext = computed(() => navigationMonth.value < currentMonth.value)

function summarizeActivities(type: CashActivityType) {
  const amounts = (overview.value?.activities ?? [])
    .filter((activity) => activity.type === type)
    .map((activity) => activity.amount)
  const inflow = sumAmounts(amounts.filter((amount) => amount > 0))
  const outflow = -sumAmounts(amounts.filter((amount) => amount < 0))
  return { inflow, outflow, net: subtractAmounts(inflow, outflow) }
}

const dailyActivityTotals = computed(() => summarizeActivities('daily'))
const assetActivityTotals = computed(() => summarizeActivities('assetTransfer'))
const dailyInflow = computed(() => overview.value?.dailyInflow ?? dailyActivityTotals.value.inflow)
const dailyOutflow = computed(() => overview.value?.dailyOutflow ?? dailyActivityTotals.value.outflow)
const dailyNet = computed(() => overview.value?.dailyNet ?? dailyActivityTotals.value.net)
const assetTransferInflow = computed(() => overview.value?.assetTransferInflow ?? assetActivityTotals.value.inflow)
const assetTransferOutflow = computed(() => overview.value?.assetTransferOutflow ?? assetActivityTotals.value.outflow)
const assetTransferNet = computed(() => overview.value?.assetTransferNet ?? assetActivityTotals.value.net)
const hasOpeningCoverage = computed(() => overview.value?.hasOpeningCoverage !== false)
const periodOpeningBalance = computed(() => hasOpeningCoverage.value ? overview.value?.openingBalance ?? null : null)
const isPartialOpeningMonth = computed(() => {
  const start = overview.value?.cashCoverageStartDate
  return !!start && hasOpeningCoverage.value && start.slice(0, 7) === selectedMonth.value && start !== overview.value?.from
})
const periodClosingBalance = computed(() => {
  const openingBalance = periodOpeningBalance.value
  const netChange = overview.value?.netChange
  return openingBalance == null || netChange == null ? null : addAmounts(openingBalance, netChange)
})
const manualSipCount = computed(() => overview.value?.upcomingSip?.manualActionCount ?? 0)

const sipCushion = computed(() => {
  const data = overview.value
  const sip = data?.upcomingSip

  if (!data || !sip) {
    return null
  }

  if (sip.next7DaysCount > 0 && data.balance < sip.next7DaysAmount) {
    const shortfall = subtractAmounts(sip.next7DaysAmount, data.balance)
    return {
      warning: true,
      text: `近 7 日待扣定投 ${maskMoney(sip.next7DaysAmount)}（${sip.next7DaysCount} 笔），差额 ${maskMoney(shortfall)}`
    }
  }

  if (sip.monthRemainingCount > 0) {
    if (data.balance < sip.monthRemainingAmount) {
      const shortfall = subtractAmounts(sip.monthRemainingAmount, data.balance)
      return {
        warning: true,
        text: `本月待扣定投 ${maskMoney(sip.monthRemainingAmount)}（${sip.monthRemainingCount} 笔），差额 ${maskMoney(shortfall)}`
      }
    }

    const remaining = subtractAmounts(data.balance, sip.monthRemainingAmount)
    return {
      warning: false,
      text: `本月待扣定投 ${maskMoney(sip.monthRemainingAmount)}（${sip.monthRemainingCount} 笔）· 扣后可用 ${maskMoney(remaining)}`
    }
  }

  if (sip.next7DaysCount > 0) {
    return {
      warning: false,
      text: `近 7 日待扣定投 ${maskMoney(sip.next7DaysAmount)}（${sip.next7DaysCount} 笔）`
    }
  }

  if (sip.activePlanCount > 0) {
    return {
      warning: false,
      text: `本月暂无待扣定投 · ${sip.activePlanCount} 条启用计划`
    }
  }

  return null
})

const filteredActivities = computed(() => {
  const activities = overview.value?.activities ?? []

  if (filter.value === 'all') {
    return activities
  }

  return activities.filter((activity) => activity.type === filter.value)
})

const groupedActivities = computed<ActivityGroup[]>(() => {
  const groups = new Map<string, ActivityRowItem[]>()

  for (const activity of filteredActivities.value) {
    const activities = groups.get(activity.businessDate) ?? []
    activities.push({ activity, note: activityNote(activity) })
    groups.set(activity.businessDate, activities)
  }

  return [...groups.entries()].map(([date, activities]) => ({ date, activities }))
})

const previewDifference = computed(() => {
  if (!overview.value) {
    return null
  }

  const amount = parseAmount(actualBalance.value)

  return amount === null ? null : subtractAmounts(amount, overview.value.balance)
})

const isBalanced = computed(() => previewDifference.value === 0)
const canSave = computed(() => previewDifference.value !== null && !isSaving.value && !needsReconcileRefresh.value)
const reconcileLabel = computed(() => {
  if (previewDifference.value === null) return '保存核对'
  if (amountsMasked.value) return '按差额调整'
  if (isBalanced.value) return '确认余额一致'
  return `按差额调整 ${formatSignedMoney(previewDifference.value)}`
})

onMounted(async () => {
  monthRefreshTimer = setInterval(() => {
    currentMonth.value = getCurrentMonth()
  }, 30_000)
  await loadCash(getCurrentMonth())

  if (route.query.action === 'reconcile' && overview.value) {
    openReconcile()
    void router.replace({ name: 'cash' })
  }
})

onBeforeUnmount(() => {
  loadSequence++
  clearInterval(monthRefreshTimer)
})

async function loadCash(month = loadFailure.value?.month ?? selectedMonth.value): Promise<CashOverview | null> {
  const sequence = ++loadSequence
  currentMonth.value = getCurrentMonth()
  pendingMonth.value = month
  loadFailure.value = null

  try {
    const requestedMonth = month === currentMonth.value ? undefined : month
    const data = await fetchCashOverview(requestedMonth)
    if (sequence !== loadSequence) {
      return null
    }

    if (requestedMonth && data.from !== `${requestedMonth}-01`) {
      loadFailure.value = { month, message: '返回的现金月份与请求不一致。' }
      return null
    }

    overview.value = data
    return data
  } catch (error) {
    if (sequence !== loadSequence) {
      return null
    }

    if (error instanceof ApiError && error.status === 404) {
      await router.replace({ name: 'setup' })
      return null
    }

    loadFailure.value = { month, message: getApiErrorMessage(error, '现金数据加载失败，请重试。') }
    return null
  } finally {
    if (sequence === loadSequence) {
      pendingMonth.value = null
    }
  }
}

function shiftMonth(direction: -1 | 1): void {
  currentMonth.value = getCurrentMonth()
  if ((direction === -1 && !canGoPrev.value) || (direction === 1 && !canGoNext.value)) {
    return
  }

  const nextAnchor = shiftAnchor(`${navigationMonth.value}-01`, 'month', direction)
  void loadCash(nextAnchor.slice(0, 7))
}

function openEntry(kind: EntryKind): void {
  void router.push({
    name: 'entry',
    query: { kind, returnTo: 'cash' }
  })
}

function openActivity(activity: CashActivity): void {
  if (activity.type === 'daily') {
    void router.push({
      name: 'entry',
      query: { id: activity.id, returnTo: 'cash' }
    })
    return
  }

  if (activity.type === 'adjustment') {
    selectedAdjustment.value = activity
    return
  }

  if (activity.type !== 'assetTransfer' || !activity.assetType) {
    return
  }

  if (activity.assetType === 'fund') {
    void router.push({ name: 'funds', params: { view: 'activities' } })
    return
  }

  const routeName = activity.assetType === 'providentFund'
    ? 'provident'
    : activity.assetType === 'stock' ? 'stocks' : 'gold'

  void router.push({ name: routeName })
}

function activityMark(activity: CashActivity): string {
  if (activity.type === 'adjustment') {
    return '调'
  }

  if (activity.type === 'assetTransfer') {
    return '转'
  }

  return activity.amount > 0 ? '入' : '出'
}

function activityMarkClass(activity: CashActivity): string {
  if (activity.type === 'adjustment') {
    return 'mark-adjustment'
  }

  if (activity.type === 'assetTransfer') {
    return 'mark-transfer'
  }

  return activity.amount > 0 ? 'mark-income' : 'mark-expense'
}

function activityNote(activity: CashActivity): string {
  const parts: string[] = []
  const note = activity.note?.trim()

  if (note) {
    parts.push(note)
  }

  if (activity.source === 'automatic') {
    parts.push('自动记账')
  }

  if (parts.length === 0) {
    if (activity.type === 'adjustment') {
      return '余额核对调整'
    }

    return activity.type === 'daily' ? '' : '资产流转'
  }

  return parts.join(' · ')
}

function activityAmountClass(activity: CashActivity): string {
  if (activity.type === 'adjustment' || activity.type === 'assetTransfer') {
    return 'transfer'
  }

  return activity.amount > 0 ? 'income' : ''
}

function formatDay(date: string): string {
  const parts = date.split('-')

  if (parts.length !== 3) {
    return date
  }

  return `${Number(parts[1])}月${Number(parts[2])}日`
}

function openReconcile(): void {
  if (!overview.value) {
    return
  }

  requestId.value = createRequestId()
  expectedVersion.value = overview.value.version
  actualBalance.value = ''
  reason.value = ''
  formError.value = ''
  isReconcileOpen.value = true
}

function fillBookBalance(): void {
  if (!overview.value || amountsMasked.value) {
    return
  }

  actualBalance.value = overview.value.balance.toFixed(2)
  formError.value = ''
}

function closeReconcile(): void {
  if (!isSaving.value) {
    isReconcileOpen.value = false
  }
}

async function refreshReconcileBalance(): Promise<void> {
  const data = await loadCash(selectedMonth.value)
  if (!data || !Number.isSafeInteger(data.version) || data.version < 0) {
    return
  }

  expectedVersion.value = data.version
  requestId.value = createRequestId()
  needsReconcileRefresh.value = false
  toast.error('现金余额刚有新变动，已刷新账面余额并保留你填的金额，请核对差额后再保存。')
}

async function submitReconcile(): Promise<void> {
  const amount = parseAmount(actualBalance.value)

  if (amount === null) {
    formError.value = '请输入不小于 0、最多两位小数的实际余额。'
    return
  }

  if (!canSave.value) {
    return
  }

  isSaving.value = true
  formError.value = ''

  try {
    const note = previewDifference.value === 0
      ? reason.value.trim()
      : (reason.value.trim() || '余额核对差额')
    const result = await reconcileCash({
      requestId: requestId.value,
      expectedVersion: expectedVersion.value,
      actualBalance: amount,
      reason: note
    })

    isReconcileOpen.value = false
    toast.success(result.isBalanced ? '余额核对一致' : '现金余额已调整')
    await loadCash(getCurrentMonth())
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) {
      await router.replace({ name: 'setup' })
      return
    }

    if (error instanceof ApiError && error.status === 409) {
      needsReconcileRefresh.value = true
      await refreshReconcileBalance()
      return
    }

    toast.error(getApiErrorMessage(error, '核对失败，请重试。'))
  } finally {
    isSaving.value = false
  }
}
</script>

<template>
  <main class="page cash-page with-nav">
    <header class="cash-header asset-page-header">
      <BackButton @back="navigateBack(router)" />
      <h1>现金</h1>
      <button type="button" class="reconcile-link" :disabled="isLoading || !overview" @click="openReconcile">核对余额</button>
    </header>

    <LoadingState v-if="isLoading && !overview" variant="hero" label="正在读取现金" />
    <LoadingState v-if="isLoading && !overview" variant="list" :rows="3" label="正在读取现金明细" />

    <section v-else-if="loadFailure && !overview" class="state">
      <p>{{ loadFailure.message }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="loadCash()">重新加载</LoadingButton>
    </section>

    <template v-else-if="overview">
      <section class="cash-hero investment-hero">
        <p class="hero-label">
          可用现金
          <AmountVisibilityButton />
        </p>
        <h2 class="hero-balance"><span class="hero-currency">¥</span><MoneyAmount :value="overview.balance" prefix="" /></h2>
        <div class="hero-meta-row">
          <p class="hero-meta">
            {{ monthLabel }}
            <template v-if="hasOpeningCoverage">
              {{ isPartialOpeningMonth ? '起始现金' : '期初' }} {{ maskMoney(periodOpeningBalance) }}
              <template v-if="!isCurrentMonth"> · 期末 {{ maskMoney(periodClosingBalance) }}</template>
            </template>
            <template v-else>现金余额未覆盖</template>
          </p>
          <button
            type="button"
            class="hero-detail-link"
            aria-label="查看月度现金流拆解"
            @click="flowSheetOpen = true"
          >
            收支拆解 <AppIcon name="chevron" />
          </button>
        </div>
        <div class="hero-metrics" role="group" aria-label="现金流概览">
          <div>
            <span>生活结余</span>
            <b :class="amountsMasked ? '' : amountTone(dailyNet)">{{ maskSignedMoney(dailyNet) }}</b>
          </div>
          <div>
            <span>投资净划转</span>
            <b :class="amountsMasked ? '' : amountTone(assetTransferNet)">{{ maskSignedMoney(assetTransferNet) }}</b>
          </div>
          <div>
            <span>余额净变动</span>
            <b :class="amountsMasked ? '' : amountTone(overview.netChange)">{{ maskSignedMoney(overview.netChange) }}</b>
          </div>
        </div>
        <div v-if="sipCushion || manualSipCount" class="hero-foot cash-cushion" :class="{ 'is-warning': sipCushion?.warning }">
          <span>
            {{ sipCushion?.text }}<template v-if="manualSipCount">{{ sipCushion ? ' · ' : '' }}另有 {{ manualSipCount }} 笔待处理定投</template>
          </span>
          <RouterLink to="/plans" class="cushion-link">计划 <AppIcon name="chevron" /></RouterLink>
        </div>
      </section>

      <div class="cash-actions">
        <button type="button" class="action-primary" @click="openEntry('expense')">记支出</button>
        <button type="button" class="action-secondary" @click="openEntry('income')">记收入</button>
      </div>

      <div v-if="loadFailure && !isReconcileOpen">
        <p class="form-error" role="alert">{{ formatPeriodLabel(`${loadFailure.month}-01`, 'month') }}加载失败。{{ loadFailure.message }}</p>
        <button type="button" class="secondary-button" @click="loadCash()">重试该月</button>
      </div>

      <div class="section-head">
        <h2>现金变动</h2>
        <div class="month-nav" role="group" aria-label="切换月份">
          <button
            type="button"
            class="month-nav-button"
            :disabled="!canGoPrev"
            aria-label="上个月"
            @click="shiftMonth(-1)"
          >
            <AppIcon name="chevron-back" />
          </button>
          <span class="meta month-nav-label">{{ monthLabel }}</span>
          <button
            type="button"
            class="month-nav-button"
            :disabled="!canGoNext"
            aria-label="下个月"
            @click="shiftMonth(1)"
          >
            <AppIcon name="chevron" />
          </button>
        </div>
      </div>

      <div class="filter-tabs" role="group" aria-label="现金变动类型">
        <button
          v-for="item in filters"
          :key="item.value"
          type="button"
          :aria-pressed="filter === item.value"
          :class="{ active: filter === item.value }"
          @click="filter = item.value"
        >
          {{ item.label }}
        </button>
      </div>

      <section v-for="group in groupedActivities" :key="group.date" class="day-group">
        <header class="day-header">
          <span>{{ formatDay(group.date) }}</span>
          <span>{{ group.activities.length }} 笔</span>
        </header>
        <div class="day-card">
          <button
            v-for="item in group.activities"
            :key="item.activity.id"
            type="button"
            class="activity-row clickable"
            @click="openActivity(item.activity)"
          >
            <span class="activity-mark" :class="activityMarkClass(item.activity)">{{ activityMark(item.activity) }}</span>
            <span class="activity-copy">
              <strong>{{ item.activity.title }}</strong>
              <small v-if="item.note">{{ item.note }}</small>
            </span>
            <b class="activity-value" :class="amountsMasked ? '' : activityAmountClass(item.activity)">
              {{ maskSignedMoney(item.activity.amount) }}
            </b>
          </button>
        </div>
      </section>

      <div v-if="!filteredActivities.length" class="empty-state">
        <p>{{ filter === 'all' ? `${monthLabel}还没有现金变动` : '暂无这类变动' }}</p>
        <button
          v-if="filter === 'all' && isCurrentMonth"
          type="button"
          class="primary-button"
          @click="openEntry('expense')"
        >
          记一笔支出
        </button>
      </div>
    </template>

    <BottomSheet
      :open="flowSheetOpen && overview !== null"
      :title="`${monthLabel}现金流拆解`"
      subtitle="区分日常收支与投资划转，余额核对单列"
      @close="flowSheetOpen = false"
    >
      <template v-if="overview">
        <div class="detail-lines">
          <div>
            <span>{{ isPartialOpeningMonth ? '起始现金余额' : '期初现金余额' }}</span>
            <b>{{ maskMoney(periodOpeningBalance) }}</b>
          </div>
          <div>
            <span>日常收入</span>
            <b :class="amountsMasked ? '' : 'income'">{{ maskSignedMoney(dailyInflow) }}</b>
          </div>
          <div>
            <span>日常支出</span>
            <b>{{ dailyOutflow > 0 ? maskSignedMoney(-dailyOutflow) : maskMoney(0) }}</b>
          </div>
          <div>
            <span>生活结余</span>
            <b :class="amountsMasked ? '' : amountTone(dailyNet)">{{ maskSignedMoney(dailyNet) }}</b>
          </div>
          <div>
            <span>投资转入（卖出 / 赎回 / 提取）</span>
            <b :class="amountsMasked ? '' : (assetTransferInflow > 0 ? 'transfer' : '')">{{ maskSignedMoney(assetTransferInflow) }}</b>
          </div>
          <div>
            <span>投资转出（买入 / 定投）</span>
            <b :class="amountsMasked ? '' : (assetTransferOutflow > 0 ? 'transfer' : '')">
              {{ assetTransferOutflow > 0 ? maskSignedMoney(-assetTransferOutflow) : maskMoney(0) }}
            </b>
          </div>
          <div>
            <span>投资净划转</span>
            <b :class="amountsMasked ? '' : amountTone(assetTransferNet)">{{ maskSignedMoney(assetTransferNet) }}</b>
          </div>
          <div v-if="overview.adjustmentTotal">
            <span>余额核对调整</span>
            <b :class="amountsMasked ? '' : 'transfer'">{{ maskSignedMoney(overview.adjustmentTotal) }}</b>
          </div>
          <div class="detail-summary-row">
            <span>{{ monthLabel }}余额净变动</span>
            <b :class="amountsMasked ? '' : amountTone(overview.netChange)">{{ maskSignedMoney(overview.netChange) }}</b>
          </div>
          <div class="detail-summary-row">
            <span>{{ isCurrentMonth ? '当前可用现金' : `${monthLabel}期末余额` }}</span>
            <b>{{ maskMoney(periodClosingBalance) }}</b>
          </div>
        </div>
        <p class="sheet-note">
          买入基金、股票、积存金会从统一现金扣款，赎回、卖出及公积金提取会回流现金；这些流转不计入日常消费与收入。
        </p>
      </template>
    </BottomSheet>

    <BottomSheet
      :open="selectedAdjustment !== null"
      title="余额核对记录"
      subtitle="按实际查到的余额平账，不影响日常收支"
      @close="selectedAdjustment = null"
    >
      <template v-if="selectedAdjustment">
        <div class="detail-lines">
          <div>
            <span>核对日期</span>
            <b>{{ formatBusinessDate(selectedAdjustment.businessDate) }}</b>
          </div>
          <div v-if="selectedAdjustment.previousBalance != null">
            <span>调整前账面余额</span>
            <b>{{ maskMoney(selectedAdjustment.previousBalance) }}</b>
          </div>
          <div v-if="selectedAdjustment.newBalance != null">
            <span>核对后实际余额</span>
            <b>{{ maskMoney(selectedAdjustment.newBalance) }}</b>
          </div>
          <div class="detail-summary-row">
            <span>调整差额</span>
            <b :class="amountsMasked ? '' : 'transfer'">{{ maskSignedMoney(selectedAdjustment.amount) }}</b>
          </div>
          <div>
            <span>调整原因</span>
            <b>{{ selectedAdjustment.note || '余额核对差额' }}</b>
          </div>
        </div>
        <p class="sheet-note">
          余额调整仅用于拉齐账面与实际存款差额，不会改变当月生活收入、支出与结余统计。
        </p>
      </template>
    </BottomSheet>

    <BottomSheet
      :open="isReconcileOpen && overview !== null"
      title="核对现金余额"
      subtitle="填你实际查到的余额，系统自动算差额"
      :close-disabled="isSaving"
      @close="requestClose"
    >
      <template v-if="overview">
        <div class="reconcile-fields">
          <div class="balance-row">
            <span>当前账面余额</span>
            <b>{{ maskMoney(overview.balance, amountsMasked ? '' : '¥') }}</b>
            <button v-if="!amountsMasked" type="button" class="reconcile-match" @click="fillBookBalance">和账面一致</button>
          </div>

          <label class="field">
            <span>实际查到的余额（元）</span>
            <input
              v-model="actualBalance"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              placeholder="输入你查到的金额"
              @input="formError = ''"
            />
          </label>

          <label class="field">
            <span>备注（选填）</span>
            <input
              v-model="reason"
              type="text"
              maxlength="100"
              placeholder="不填默认记为核对差额"
              @input="formError = ''"
            />
          </label>

          <Transition name="collapse-reveal">
            <div v-if="previewDifference !== null && (amountsMasked || !isBalanced)" class="reason-presets">
              <button
                v-for="preset in reasonPresets"
                :key="preset"
                type="button"
                class="reason-chip"
                @click="reason = preset"
              >{{ preset }}</button>
            </div>
          </Transition>

          <div class="difference-row">
            <span>核对差额</span>
            <b :class="{ transfer: !amountsMasked && previewDifference !== null && !isBalanced }">
              {{ amountsMasked && previewDifference !== null ? '••••' : formatSignedMoney(previewDifference) }}
            </b>
          </div>

          <p class="sheet-note">
            {{ previewDifference === null ? '输入实际金额后，系统会自动计算差额。' : (!amountsMasked && isBalanced) ? '核对一致，不会生成调整记录。' : '只记录与账面余额的差额，不改变日常消费与收入统计。' }}
          </p>

          <template v-if="needsReconcileRefresh">
            <p v-if="!isLoading" class="form-error" role="alert">刷新账面余额失败。已保留填写内容，请刷新后重新确认。</p>
            <LoadingButton
              class="secondary-button"
              :loading="isLoading"
              :disabled="isSaving"
              loading-label="正在刷新…"
              @click="refreshReconcileBalance"
            >重新刷新账面余额</LoadingButton>
          </template>
          <p v-if="formError" class="form-error" role="alert">{{ formError }}</p>

          <LoadingButton
            class="primary-button"
            :loading="isSaving"
            :disabled="!canSave"
            loading-label="保存中…"
            @click="submitReconcile"
          >
            {{ reconcileLabel }}
          </LoadingButton>
        </div>
      </template>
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
.reconcile-fields {
  display: flex;
  flex-direction: column;
}

.cash-page {
  padding-bottom: calc(97px + env(safe-area-inset-bottom));
}

.cash-header {
  display: flex;
  align-items: center;
  gap: 10px;
  margin-bottom: 16px;
}

.cash-header h1 {
  margin: 0;
  font-size: var(--text-title3);
  font-weight: 700;
  letter-spacing: -0.4px;
}

.reconcile-link {
  min-height: 40px;
  margin-left: auto;
  padding: 0 16px;
  border: 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-brand);
  font-size: 0.875rem;
  font-weight: 600;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .reconcile-link:hover {
    background: var(--color-brand-soft);
  }
}

.reconcile-link:active {
  background: var(--color-brand-soft);
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.hero-meta-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
}

.hero-detail-link {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  flex: 0 0 auto;
  min-height: 28px;
  padding: 0 4px;
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-hero-text);
  font-size: var(--text-caption);
  font-weight: 500;
  opacity: 0.92;
  transition: opacity var(--motion-feedback) var(--ease-move);
}

.hero-detail-link:active {
  opacity: 0.68;
}

.hero-detail-link .app-icon,
.cushion-link .app-icon {
  width: 13px;
  height: 13px;
}

.cash-cushion {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
}

.cash-cushion > span {
  min-width: 0;
  flex: 1;
}

.cash-cushion.is-warning {
  color: var(--color-hero-note-error-text);
}

.cushion-link {
  display: inline-flex;
  align-items: center;
  gap: 1px;
  flex: 0 0 auto;
  color: var(--color-hero-text);
  font-size: var(--text-caption);
  font-weight: 600;
  text-decoration: none;
  white-space: nowrap;
}

.income {
  color: var(--color-finance-income);
}

.transfer {
  color: var(--color-finance-transfer);
}

.cash-actions {
  display: flex;
  gap: 10px;
  margin-top: 16px;
}

.cash-actions button {
  flex: 1;
  min-height: 48px;
  font-size: 0.9375rem;
  font-weight: 600;
}

.section-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  margin: 26px 0 12px;
}

.section-head h2 {
  margin: 0;
  font-size: 1.125rem;
  font-weight: 700;
  letter-spacing: -0.3px;
}

.month-nav {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  padding: 2px;
  border-radius: var(--radius-control);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.month-nav-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 32px;
  height: 32px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: var(--color-text-primary);
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move);
}

.month-nav-button .app-icon {
  width: 15px;
  height: 15px;
}

.month-nav-button:disabled {
  color: var(--color-text-disabled);
  cursor: not-allowed;
}

@media (hover: hover) and (pointer: fine) {
  .month-nav-button:not(:disabled):hover {
    background: var(--color-bg-subtle);
  }
}

.month-nav-label {
  padding: 0 6px;
  color: var(--color-text-primary);
  font-size: var(--text-caption);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.filter-tabs {
  display: flex;
  gap: 6px;
  margin-bottom: 4px;
  overflow-x: auto;
  scrollbar-width: none;
}

.filter-tabs::-webkit-scrollbar {
  display: none;
}

.filter-tabs button {
  flex: 0 0 auto;
  min-height: 38px;
  padding: 0 14px;
  border: 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: 0.8125rem;
  font-weight: 600;
  white-space: nowrap;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .filter-tabs button:hover:not(.active) {
    background: var(--color-bg-hover);
    color: var(--color-brand);
  }
}

.filter-tabs button:active {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.filter-tabs button.active {
  background: var(--color-btn-primary-bg);
  color: var(--color-btn-primary-fg);
  font-weight: 600;
}

.day-group {
  margin-top: 16px;
}

.day-header {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 10px;
  padding: 0 2px 7px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.day-card {
  overflow: hidden;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.activity-row {
  display: flex;
  align-items: center;
  gap: 12px;
  box-sizing: border-box;
  width: 100%;
  min-height: 64px;
  padding: 14px 16px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
}

.activity-row:last-child {
  border-bottom: 0;
}

.activity-row.clickable {
  transition: background-color var(--motion-feedback) var(--ease-move);
}

@media (hover: hover) and (pointer: fine) {
  .activity-row.clickable:hover {
    background: var(--color-bg-hover);
  }
}

.activity-row.clickable:active {
  background: var(--color-bg-hover);
  transition-duration: var(--motion-press-in);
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
  font-weight: 600;
}

.activity-mark.mark-income {
  background: var(--color-tint-emerald-bg);
  color: var(--color-tint-emerald-fg);
}

.activity-mark.mark-expense {
  background: var(--color-tint-rose-bg);
  color: var(--color-tint-rose-fg);
}

.activity-mark.mark-transfer {
  background: var(--color-tint-violet-bg);
  color: var(--color-tint-violet-fg);
}

.activity-mark.mark-adjustment {
  background: var(--color-tint-amber-bg);
  color: var(--color-tint-amber-fg);
}

:global(html[data-color-scheme='light']) .activity-mark.mark-income {
  color: var(--color-tint-emerald-fg);
}

:global(html[data-color-scheme='light']) .activity-mark.mark-adjustment {
  color: var(--color-tint-amber-fg);
}

.activity-copy {
  display: flex;
  flex-direction: column;
  gap: 3px;
  flex: 1;
  min-width: 0;
}

.activity-copy strong {
  overflow: hidden;
  font-size: 0.9375rem;
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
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

.empty-state {
  margin-top: 16px;
  padding: 34px 20px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
  text-align: center;
}

.empty-state p {
  margin: 0 0 14px;
  color: var(--color-text-secondary);
  font-size: 0.75rem;
}

.empty-state .primary-button {
  width: 100%;
}

.detail-lines {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border-radius: var(--radius-sheet);
  background: var(--color-bg-surface);
}

.detail-lines > div {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: 12px;
  padding: 13px var(--space-4);
  border-bottom: 1px solid var(--color-border-subtle);
  font-size: 0.875rem;
}

.detail-lines > div:last-child {
  border-bottom: 0;
}

.detail-lines span {
  color: var(--color-text-secondary);
}

.detail-lines b {
  color: var(--color-text-primary);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  text-align: right;
}

.detail-lines .detail-summary-row span {
  color: var(--color-text-primary);
  font-weight: 600;
}

.balance-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  margin-bottom: var(--space-3);
  padding: 10px var(--space-4);
  border-radius: var(--radius-card);
  background: color-mix(in srgb, var(--color-brand) 7%, var(--color-bg-surface));
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.balance-row b {
  margin-left: auto;
  color: var(--color-brand);
  font-size: 0.875rem;
  font-weight: 650;
  font-variant-numeric: tabular-nums;
}

.reconcile-match {
  padding: 4px 10px;
  border: 0;
  border-radius: var(--radius-control);
  background: var(--color-bg-surface);
  color: var(--color-brand);
  font-size: var(--text-caption);
  font-weight: 600;
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-move);
}

.reconcile-match:active {
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.reason-presets {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  padding: 10px var(--space-4);
  background: var(--color-bg-surface);
  border-bottom: 1px solid var(--color-border-subtle);
}

.reason-chip {
  min-height: 28px;
  padding: 2px 10px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-move);
}

.reason-chip:active {
  background: var(--color-brand-soft);
  color: var(--color-brand);
  transform: scale(0.97);
  transition-duration: var(--motion-press-in);
}

.field {
  display: grid;
  grid-template-columns: minmax(0, auto) minmax(0, 1fr);
  align-items: center;
  gap: 14px;
  min-height: 50px;
  padding: 11px var(--space-4);
  background: var(--color-bg-surface);
  border-bottom: 1px solid var(--color-border-subtle);
  color: var(--color-text-primary);
  font-size: 0.875rem;
}

.reconcile-fields > .field:first-of-type {
  border-top-left-radius: var(--radius-sheet);
  border-top-right-radius: var(--radius-sheet);
}

.field > span {
  font-weight: 500;
}

.field input {
  appearance: none;
  -webkit-appearance: none;
  box-sizing: border-box;
  width: 100%;
  min-width: 0;
  min-height: 30px;
  padding: 2px 0;
  border: 0;
  background: transparent;
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
  text-align: right;
}

.field input:focus-visible {
  outline: none;
  box-shadow: none;
}

.field:focus-within {
  background: color-mix(in srgb, var(--color-brand) 4%, var(--color-bg-surface));
}

.difference-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 12px;
  min-height: 50px;
  padding: 11px var(--space-4);
  border-bottom-left-radius: var(--radius-sheet);
  border-bottom-right-radius: var(--radius-sheet);
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
  font-size: 0.875rem;
  font-weight: 500;
}

.difference-row b {
  color: var(--color-text-primary);
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.sheet-note {
  margin: var(--space-3) 0 0;
  padding: 2px 6px;
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.55;
}

.form-error {
  margin: var(--space-3) 0 0;
  padding: 10px 12px;
  border-radius: var(--radius-tag);
  background: var(--color-error-bg);
  color: var(--color-error);
  font-size: 0.75rem;
  line-height: 1.7;
}

.primary-button {
  width: 100%;
}

.reconcile-fields > .primary-button {
  margin-top: var(--space-4);
}

@media (prefers-reduced-motion: reduce) {
  .reconcile-link:active,
  .filter-tabs button:active,
  .reconcile-match:active,
  .reason-chip:active {
    transform: none;
  }
}
</style>
