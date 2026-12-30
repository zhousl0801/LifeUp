<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useTemplateRef, watch } from 'vue'
import { amountTone, formatBusinessDate, formatMoney, formatSignedMoney } from '../utils/format'
import { buildMonthChangeSplit } from '../utils/monthChangeBreakdown'
import type { DayInvestmentChange, MonthChange, PriorFundDisclosure } from '../types/ledger'

interface DetailRow {
  id: string
  label: string
  amount: number | null
  calculation?: DayInvestmentChange | null
}

interface DetailGroup {
  label: string
  rows: DetailRow[]
}

type BreakdownView = 'summary' | 'detail' | 'all'

const props = defineProps<{
  scope: 'day' | 'month'
  change: MonthChange
  displayedChange: number | null
  changePercent: number | null
  priorFundDisclosure: PriorFundDisclosure | null
  priorStockProfit: NonNullable<MonthChange['priorStockProfit']> | null
  overviewStale: boolean
  updateDate: string
  overviewStartDate?: string
  today: string
  amountsMasked: boolean
}>()

const root = useTemplateRef<HTMLElement>('root')
const backButton = useTemplateRef<HTMLButtonElement>('backButton')
const currentView = ref<BreakdownView>('summary')
const selectedRowId = ref('')
const addedRecords = computed(() => props.change.addedRecords ?? 0)
const dayGroups = computed<DetailGroup[]>(() => {
  const detail = props.change.dayBreakdown
  if (!detail || props.scope !== 'day') return []

  const rows: DetailRow[] = [
    { id: 'cash-income', label: '现金收入', amount: detail.cashIncome },
    { id: 'cash-expense', label: '现金支出', amount: -detail.cashExpense },
    { id: 'provident-deposit', label: '公积金缴存', amount: detail.providentDeposit },
    { id: 'fund', label: '基金盈亏', amount: detail.fund?.profit ?? null, calculation: detail.fund },
    { id: 'stock', label: '股票盈亏', amount: detail.stock?.profit ?? null, calculation: detail.stock },
    { id: 'gold', label: '贵金属盈亏', amount: detail.gold?.profit ?? null, calculation: detail.gold }
  ]
  if (detail.cashAdjustment) rows.push({ id: 'cash-adjustment', label: '现金核对差额', amount: detail.cashAdjustment })
  if (detail.holdingAdjustment) rows.push({ id: 'holding-adjustment', label: '持仓核对差额', amount: detail.holdingAdjustment })
  if (detail.otherDifference) rows.push({ id: 'other-difference', label: '其他余额差额', amount: detail.otherDifference })

  if (props.amountsMasked) return [{ label: '', rows }]
  return [
    { label: '资产增加', rows: rows.filter(row => row.amount !== null && row.amount > 0) },
    { label: '资产减少', rows: rows.filter(row => row.amount !== null && row.amount < 0) },
    { label: '持平或暂无数据', rows: rows.filter(row => row.amount === 0 || row.amount === null) }
  ].filter(group => group.rows.length > 0)
})
const baseRows = computed<DetailRow[]>(() => dayGroups.value.length
  ? dayGroups.value.flatMap(group => group.rows)
  : [
      { id: 'market-value', label: '市值变动', amount: props.change.marketValueChange },
      { id: 'net-deposit', label: '净存入·转账', amount: props.change.netDeposit }
    ])
const disclosureRows = computed<DetailRow[]>(() => [
  ...(props.priorFundDisclosure
    ? [{ id: 'prior-fund', label: '最近已披露基金收益', amount: props.priorFundDisclosure.profit }]
    : []),
  ...(props.priorStockProfit
    ? [{ id: 'prior-stock', label: '最近交易日股票盈亏', amount: props.priorStockProfit.profit }]
    : [])
])
const summaryRows = computed(() => {
  if (props.scope === 'month' && props.amountsMasked) {
    return baseRows.value
  }
  return [...baseRows.value, ...disclosureRows.value]
    .filter(row => row.amount !== null && row.amount !== 0)
})
const monthSplit = computed(() =>
  buildMonthChangeSplit(props.scope, props.change, props.displayedChange))
const visibleMonthSplitRows = computed(() => {
  if (!monthSplit.value) return []
  if (props.amountsMasked) {
    return [
      { id: 'living-surplus' as const, label: '生活结余', amount: null },
      { id: 'market-value' as const, label: '市值变动', amount: null }
    ]
  }
  return monthSplit.value.rows
})
const showAddedRecords = computed(() =>
  addedRecords.value > 0 && !(props.scope === 'month' && props.amountsMasked))
const selectedRow = computed(() => [...baseRows.value, ...disclosureRows.value]
  .find(row => row.id === selectedRowId.value))
const hasChangeContext = computed(() => props.displayedChange !== null
  && Boolean(props.priorFundDisclosure || props.priorStockProfit))
const calculationNote = computed(() => props.scope === 'day'
  ? '对比今日与昨日估值。买卖和到账在现金与投资之间划转，公积金提取在公积金与现金之间划转。现金收支只统计实际影响余额的账单。'
  : '只比较上月末和今天都已记录的资产。新增记录单列，内部划转不计为投资收益。')
const emptyComparableNote = computed(() => props.scope === 'day'
  ? (props.overviewStartDate === props.today
      ? '账本从今天开始，明天起就能看到和昨天相比的变化。'
      : '缺少昨天或今天的余额、行情报价，暂时算不出当日变化。')
  : (props.overviewStartDate && props.overviewStartDate > `${props.today.slice(0, 7)}-01`
      ? '账本是本月新建的，缺少上月底的记录，下个月起就能看到完整月度变化。'
      : '有持仓缺少上月底或最新报价，刷新行情后即可计算本月变化。'))

let scrollElement: HTMLElement | null = null
const returnView = ref<BreakdownView>('summary')
let returnScrollTop = 0
let returnFocusKey = ''

onMounted(() => {
  scrollElement = root.value?.closest<HTMLElement>('.sheet') ?? null
})

watch(() => [props.scope, props.change], () => {
  currentView.value = 'summary'
  selectedRowId.value = ''
  returnView.value = 'summary'
  if (scrollElement) scrollElement.scrollTop = 0
})

function signed(value: number | null): string {
  return props.amountsMasked ? '••••' : formatSignedMoney(value)
}

function percentLabel(value: number): string {
  return `${value > 0 ? '+' : ''}${value.toFixed(2)}%`
}

function canOpenDetail(row: DetailRow): boolean {
  return Boolean(row.calculation) && !props.amountsMasked
}

async function openAll(): Promise<void> {
  returnView.value = 'summary'
  returnScrollTop = scrollElement?.scrollTop ?? 0
  returnFocusKey = 'all'
  currentView.value = 'all'
  await nextTick()
  if (scrollElement) scrollElement.scrollTop = 0
  backButton.value?.focus({ preventScroll: true })
}

async function openDetail(row: DetailRow): Promise<void> {
  if (!canOpenDetail(row)) return
  returnView.value = currentView.value === 'all' ? 'all' : 'summary'
  returnScrollTop = scrollElement?.scrollTop ?? 0
  returnFocusKey = row.id
  selectedRowId.value = row.id
  currentView.value = 'detail'
  await nextTick()
  if (scrollElement) scrollElement.scrollTop = 0
  backButton.value?.focus({ preventScroll: true })
}

async function goBack(): Promise<void> {
  currentView.value = returnView.value
  await nextTick()
  if (scrollElement) scrollElement.scrollTop = returnScrollTop
  root.value?.querySelector<HTMLElement>(`[data-focus-key="${returnFocusKey}"]`)?.focus({ preventScroll: true })
}
</script>

<template>
  <div ref="root" class="asset-change-breakdown breakdown">
    <p v-if="overviewStale" class="sheet-note">截至 {{ formatBusinessDate(updateDate) }}</p>

    <Transition name="change-view" mode="out-in">
      <section v-if="currentView === 'summary'" key="summary" class="change-summary" aria-label="变化摘要">
        <div v-if="displayedChange !== null" class="summary-total">
          <span>{{ scope === 'day' ? '当日' : '本月' }}净变化</span>
          <div class="summary-total-value">
            <b :class="amountsMasked ? '' : amountTone(displayedChange)">{{ signed(displayedChange) }}</b>
            <span v-if="changePercent !== null && !amountsMasked" :class="amountTone(changePercent)">
              {{ percentLabel(changePercent) }}
            </span>
          </div>
          <p v-if="monthSplit && !amountsMasked" class="summary-comparison">
            {{ monthSplit.surplusComparisonText }}
          </p>
        </div>

        <template v-if="change.hasComparableData">
          <div v-if="monthSplit" class="summary-list">
            <h3>变化拆解</h3>
            <div v-for="row in visibleMonthSplitRows" :key="row.id" class="change-row breakdown-row">
              <span>{{ row.label }}</span>
              <b :class="amountsMasked ? '' : amountTone(row.amount)">{{ signed(row.amount) }}</b>
            </div>
            <div class="breakdown-total summary-subtotal">
              <span>合计</span>
              <b :class="amountsMasked ? '' : amountTone(monthSplit.total)">{{ signed(monthSplit.total) }}</b>
            </div>
          </div>
          <div v-else class="summary-list">
            <h3>重点变动</h3>
            <component
              :is="canOpenDetail(row) ? 'button' : 'div'"
              v-for="row in summaryRows"
              :key="row.id"
              :type="canOpenDetail(row) ? 'button' : undefined"
              class="change-row breakdown-row"
              :class="{ 'change-row--button': canOpenDetail(row) }"
              :data-focus-key="row.id"
              @click="openDetail(row)"
            >
              <span>{{ row.label }}</span>
              <span class="change-row-value">
                <b :class="amountsMasked ? '' : amountTone(row.amount)">{{ signed(row.amount) }}</b>
                <span v-if="canOpenDetail(row)" class="row-chevron" aria-hidden="true">›</span>
              </span>
            </component>
            <p v-if="!summaryRows.length" class="summary-empty">本期没有非零变动，零值与暂无数据项已收起。</p>
          </div>
        </template>
        <p v-else class="hint">{{ emptyComparableNote }}</p>

        <div v-if="showAddedRecords" class="change-row breakdown-row new-record">
          <span>新增记录（不计入变化）</span>
          <b>{{ signed(addedRecords) }}</b>
        </div>

        <button type="button" class="all-entry" data-focus-key="all" @click="openAll">
          <span>查看全部资产与计算说明</span><span aria-hidden="true">›</span>
        </button>
      </section>

      <section v-else-if="currentView === 'detail' && selectedRow" :key="`detail-${selectedRow.id}`" class="change-detail">
        <button ref="backButton" type="button" class="back-link" @click="goBack">
          <span aria-hidden="true">‹</span> 返回{{ returnView === 'all' ? '全部明细' : '变化摘要' }}
        </button>
        <header class="detail-heading">
          <h3>{{ selectedRow.label }}</h3>
          <b :class="amountTone(selectedRow.amount)">{{ formatSignedMoney(selectedRow.amount) }}</b>
        </header>
        <dl v-if="selectedRow.calculation" class="calculation-details">
          <div><dt>今日估值</dt><dd>{{ formatMoney(selectedRow.calculation.currentValue) }}</dd></div>
          <div><dt>扣除昨日估值</dt><dd>{{ formatSignedMoney(-selectedRow.calculation.previousValue) }}</dd></div>
          <div><dt>对应现金变动</dt><dd>{{ formatSignedMoney(selectedRow.calculation.cashTransfer) }}</dd></div>
          <div v-if="selectedRow.calculation.openingValue">
            <dt>扣除新增录入</dt><dd>{{ formatSignedMoney(-selectedRow.calculation.openingValue) }}</dd>
          </div>
          <div v-if="selectedRow.calculation.adjustment">
            <dt>扣除持仓核对</dt><dd>{{ formatSignedMoney(-selectedRow.calculation.adjustment) }}</dd>
          </div>
        </dl>
        <details class="calculation-notes">
          <summary>查看计算说明</summary>
          <p>{{ calculationNote }}</p>
        </details>
      </section>

      <section v-else key="all" class="change-all" aria-label="全部资产与计算说明">
        <button ref="backButton" type="button" class="back-link" data-focus-key="all" @click="goBack">
          <span aria-hidden="true">‹</span> 返回变化摘要
        </button>

        <template v-if="change.hasComparableData">
          <template v-if="dayGroups.length">
            <section v-for="group in dayGroups" :key="group.label" class="breakdown-group">
              <h3 v-if="group.label">{{ group.label }}</h3>
              <component
                :is="canOpenDetail(row) ? 'button' : 'div'"
                v-for="row in group.rows"
                :key="row.id"
                :type="canOpenDetail(row) ? 'button' : undefined"
                class="change-row breakdown-row"
                :class="{ 'change-row--button': canOpenDetail(row) }"
                :data-focus-key="row.id"
                @click="openDetail(row)"
              >
                <span>{{ row.label }}</span>
                <span class="change-row-value">
                  <b :class="amountsMasked ? '' : amountTone(row.amount)">{{ signed(row.amount) }}</b>
                  <span v-if="canOpenDetail(row)" class="row-chevron" aria-hidden="true">›</span>
                </span>
              </component>
            </section>
          </template>
          <template v-else>
            <div v-for="row in baseRows" :key="row.id" class="change-row breakdown-row">
              <span>{{ row.label }}</span>
              <b :class="amountsMasked ? '' : amountTone(row.amount)">{{ signed(row.amount) }}</b>
            </div>
          </template>
        </template>
        <p v-else class="hint">{{ emptyComparableNote }}</p>

        <div v-if="showAddedRecords" class="change-row breakdown-row new-record">
          <span>新增记录（不计入变化）</span>
          <b>{{ signed(addedRecords) }}</b>
        </div>

        <section v-if="priorFundDisclosure" class="fund-disclosure">
          <div class="change-row breakdown-row">
            <span>最近已披露基金收益</span>
            <b :class="amountsMasked ? '' : amountTone(priorFundDisclosure.profit)">{{ signed(priorFundDisclosure.profit) }}</b>
          </div>
          <p class="sheet-note">
            <time :datetime="priorFundDisclosure.date">{{ formatBusinessDate(priorFundDisclosure.date) }}</time>净值
            <template v-if="!priorFundDisclosure.complete"> · {{ priorFundDisclosure.covered }}/{{ priorFundDisclosure.total }} 只已披露</template>
            <template v-if="displayedChange !== null"> · 计入总览合计</template>
          </p>
        </section>
        <section v-if="priorStockProfit" class="stock-disclosure">
          <div class="change-row breakdown-row">
            <span>最近交易日股票盈亏</span>
            <b :class="amountsMasked ? '' : amountTone(priorStockProfit.profit)">{{ signed(priorStockProfit.profit) }}</b>
          </div>
          <p class="sheet-note">
            <time :datetime="priorStockProfit.date">{{ formatBusinessDate(priorStockProfit.date) }}</time>行情
            <template v-if="!priorStockProfit.complete"> · 部分持仓缺少行情，盈亏为估算</template>
            <template v-if="displayedChange !== null"> · 计入总览合计</template>
          </p>
        </section>

        <div v-if="displayedChange !== null" class="breakdown-total">
          <span>{{ scope === 'day' ? '当日变化合计' : '本月变化' }}</span>
          <b :class="amountsMasked ? '' : amountTone(displayedChange)">{{ signed(displayedChange) }}</b>
        </div>
        <p v-if="hasChangeContext && changePercent !== null" class="sheet-note">变化比例以昨日可比资产为基数。</p>
        <p v-if="scope === 'month' && change.hasComparableData && change.marketValueChange === null" class="sheet-note">
          资产范围有变或核对依据不足，暂时无法拆分内部划转和投资收益。
        </p>
        <p class="sheet-note">{{ calculationNote }}</p>
      </section>
    </Transition>
  </div>
</template>

<style scoped>
.asset-change-breakdown,
.change-summary,
.change-all,
.change-detail {
  display: grid;
  gap: 12px;
}

.summary-total {
  padding: 16px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
}

.summary-total > span,
.summary-list h3 {
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
}

.summary-total-value {
  display: flex;
  align-items: baseline;
  gap: 10px;
  margin-top: 7px;
}

.summary-total-value b {
  font-size: 1.75rem;
  letter-spacing: -0.04em;
  line-height: 1.15;
  font-variant-numeric: tabular-nums;
}

.summary-total-value span {
  font-size: var(--text-footnote);
  font-variant-numeric: tabular-nums;
}

.summary-comparison {
  margin: 8px 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
  font-variant-numeric: tabular-nums;
}

.breakdown-total.summary-subtotal {
  margin-top: 2px;
  border-top: 0;
}

.summary-list h3,
.breakdown-group h3 {
  margin: 0 0 3px;
}

.summary-empty,
.hint,
.sheet-note {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.65;
}

.summary-empty {
  padding-block: 10px;
}

.change-row,
.breakdown-total {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  min-height: var(--touch-target);
  padding: 10px 2px;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  text-align: left;
}

.change-row b,
.breakdown-total b {
  color: var(--color-text-primary);
  font-size: 0.875rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.change-row--button {
  width: 100%;
  cursor: pointer;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.change-row--button:hover {
  background: var(--color-bg-hover);
}

.change-row-value {
  display: inline-flex;
  align-items: center;
  gap: 8px;
}

.row-chevron {
  color: var(--color-text-tertiary);
  font-size: 1.25rem;
  line-height: 1;
}

.new-record b {
  color: var(--color-text-secondary);
  font-weight: 500;
}

.all-entry,
.back-link {
  min-height: var(--touch-target);
  padding: 8px 0;
  border: 0;
  background: transparent;
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 600;
  text-align: left;
}

.all-entry {
  display: flex;
  align-items: center;
  justify-content: space-between;
  width: 100%;
}

.back-link {
  justify-self: start;
}

.detail-heading {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 12px;
  padding-block: 6px 12px;
}

.detail-heading h3 {
  margin: 0;
  font-size: 1.125rem;
}

.detail-heading b {
  font-size: 1.25rem;
  font-variant-numeric: tabular-nums;
}

.calculation-details {
  margin: 0;
  padding: 6px 14px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
}

.calculation-details div {
  display: flex;
  justify-content: space-between;
  gap: 12px;
  padding-block: 10px;
  border-bottom: 1px solid var(--color-border-subtle);
}

.calculation-details div:last-child {
  border-bottom: 0;
}

.calculation-details dd {
  margin: 0;
  color: var(--color-text-primary);
  font-variant-numeric: tabular-nums;
}

.calculation-notes {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.calculation-notes summary {
  min-height: var(--touch-target);
  padding-block: 10px;
  color: var(--color-brand);
  cursor: pointer;
  font-weight: 600;
}

.calculation-notes p {
  margin: 0 0 8px;
}

.breakdown-total {
  border-top: 1px solid var(--color-border-subtle);
  border-bottom: 0;
  color: var(--color-text-primary);
}

.change-view-enter-active {
  transition: opacity var(--motion-segment) var(--ease-enter), transform var(--motion-segment) var(--ease-enter);
}

.change-view-leave-active {
  transition: opacity var(--motion-content-out) var(--ease-exit), transform var(--motion-content-out) var(--ease-exit);
}

.change-view-enter-from {
  opacity: 0;
  transform: translateY(4px);
}

.change-view-leave-to {
  opacity: 0;
  transform: translateY(-2px);
}

@media (prefers-reduced-motion: reduce) {
  .change-view-enter-active,
  .change-view-leave-active {
    transition: none;
  }
}
</style>
