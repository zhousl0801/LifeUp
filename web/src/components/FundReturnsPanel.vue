<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef, useId, useTemplateRef, watch } from 'vue'
import { fetchFundReturnDay, fetchFundReturns } from '../api/funds'
import { getApiErrorMessage } from '../api/client'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { useSlidingIndicator } from '../composables/useSlidingIndicator'
import BottomSheet from './BottomSheet.vue'
import MoneyAmount from './MoneyAmount.vue'
import FundReturnChart from './FundReturnChart.vue'
import LoadingState from './LoadingState.vue'
import LoadingButton from './LoadingButton.vue'
import { amountTone, formatBusinessDate, formatSignedMoney, todayInBusinessTimeZone } from '../utils/format'
import type { TrendRange } from '../types/trend'
import type { FundReturn, FundReturnDay, FundReturnDayRow, FundReturnPoint } from '../types/fundReturn'

const props = defineProps<{
  groupId: string | null
  ungrouped: boolean
}>()

const rangeOptions: { key: TrendRange; label: string }[] = [
  { key: 'month', label: '本月' },
  { key: 'quarter', label: '近3月' },
  { key: 'year', label: '今年' },
  { key: 'all', label: '全部' }
]
const routineReturnNotes = new Set([
  '未披露净值的日期不计当日收益，累计收益沿用上一个有效值。',
  '未披露净值的日期不计当日收益。'
])
const { amountsMasked } = useAmountPrivacy()
const today = todayInBusinessTimeZone()
const infoPanelId = useId()
const infoOpen = shallowRef(false)
const range = ref<TrendRange>('month')
const rangeTrackRef = useTemplateRef<HTMLElement>('rangeTrack')
const monthDirection = shallowRef<-1 | 0 | 1>(0)
const { ready: rangePillReady, animated: rangePillAnimated, indicatorStyle: rangePillStyle } = useSlidingIndicator(
  rangeTrackRef,
  range
)
const data = ref<FundReturn | null>(null)
const isLoading = ref(false)
const errorMessage = ref('')
const calendarMonth = ref(today.slice(0, 7))
const daySheetOpen = ref(false)
const selectedDate = ref('')
const day = ref<FundReturnDay | null>(null)
const dayLoading = ref(false)
const dayError = ref('')
let loadSequence = 0
let daySequence = 0

const minMonth = computed(() => data.value?.from.slice(0, 7) ?? calendarMonth.value)
const maxMonth = computed(() => data.value?.to.slice(0, 7) ?? calendarMonth.value)
const monthLabel = computed(() => {
  const [year, month] = calendarMonth.value.split('-')
  return `${year}年${Number(month)}月`
})
const pointByDate = computed(() => new Map((data.value?.points ?? []).map((point) => [point.date, point])))
const calendarCells = computed(() => buildCalendar(calendarMonth.value))
const canGoPrev = computed(() => calendarMonth.value > minMonth.value)
const canGoNext = computed(() => calendarMonth.value < maxMonth.value)
const visibleReturnNotes = computed(() => {
  const current = data.value
  if (!current) return []

  const filtered = current.notes.filter((note) => !routineReturnNotes.has(note))
  if (
    current.intervalFrom
    && current.intervalFrom !== current.from
    && !filtered.some((note) => note.includes(current.intervalFrom))
  ) {
    return [`区间盈亏自 ${formatBusinessDate(current.intervalFrom)} 起算。`, ...filtered]
  }
  return filtered
})
const daySummaryNote = computed(() => {
  const current = day.value
  if (!current || current.status === 'complete') return ''
  if (current.status === 'notDisclosed') return '未披露'
  if (
    current.status === 'partial'
    || (current.totalPositions > 0 && current.coveredPositions < current.totalPositions)
  ) {
    return `${statusLabel(current.status)} · ${current.coveredPositions}/${current.totalPositions} 个持仓可计算`
  }
  return statusLabel(current.status)
})
const visibleDayNotes = computed(() => {
  const current = day.value
  if (!current) return []
  return current.notes.filter((note) =>
    !(current.status === 'notDisclosed' && note === '该日没有基金披露净值。')
  )
})

onMounted(load)

watch(
  () => [props.groupId, props.ungrouped],
  () => {
    void load()
  }
)

watch(range, () => {
  void load()
})

onBeforeUnmount(() => {
  loadSequence++
  daySequence++
})

async function load(): Promise<void> {
  const sequence = ++loadSequence
  isLoading.value = true
  errorMessage.value = ''

  try {
    const result = await fetchFundReturns(range.value, props.groupId, props.ungrouped)
    if (sequence !== loadSequence) {
      return
    }

    data.value = result

    if (!data.value.points.some((point) => point.date.startsWith(calendarMonth.value))) {
      calendarMonth.value = data.value.to.slice(0, 7)
    }
  } catch (error) {
    if (sequence !== loadSequence) {
      return
    }
    data.value = null
    errorMessage.value = getApiErrorMessage(error, '投资收益走势暂时无法读取。')
  } finally {
    if (sequence === loadSequence) {
      isLoading.value = false
    }
  }
}

function buildCalendar(month: string): { date: string; day: number; inRange: boolean; point: FundReturnPoint | null }[] {
  const [year, monthIndex] = month.split('-').map(Number)
  const days = new Date(Date.UTC(year!, monthIndex!, 0)).getUTCDate()
  const firstWeekday = new Date(Date.UTC(year!, monthIndex! - 1, 1)).getUTCDay()
  const offset = (firstWeekday + 6) % 7
  const cells: { date: string; day: number; inRange: boolean; point: FundReturnPoint | null }[] = []

  for (let index = 0; index < offset; index++) {
    cells.push({ date: '', day: 0, inRange: false, point: null })
  }

  for (let dayNumber = 1; dayNumber <= days; dayNumber++) {
    const date = `${year}-${String(monthIndex).padStart(2, '0')}-${String(dayNumber).padStart(2, '0')}`
    const inRange = data.value !== null && date >= data.value.from && date <= data.value.to
    cells.push({
      date,
      day: dayNumber,
      inRange,
      point: pointByDate.value.get(date) ?? null
    })
  }

  return cells
}

function shiftMonth(offset: number): void {
  const [year, month] = calendarMonth.value.split('-').map(Number)
  const next = new Date(Date.UTC(year!, month! - 1 + offset, 1))
  const value = `${next.getUTCFullYear()}-${String(next.getUTCMonth() + 1).padStart(2, '0')}`

  if (value >= minMonth.value && value <= maxMonth.value) {
    monthDirection.value = offset > 0 ? 1 : -1
    calendarMonth.value = value
  }
}

function dayClass(point: FundReturnPoint | null): string {
  if (amountsMasked.value || !point || point.dailyProfit === null) {
    return 'quiet'
  }

  return point.dailyProfit > 0 ? 'profit' : point.dailyProfit < 0 ? 'loss' : 'quiet'
}

function dayText(point: FundReturnPoint | null): string {
  if (!point || point.dailyProfit === null) {
    return '—'
  }

  return amountsMasked.value ? '••••' : formatCalendarProfit(point.dailyProfit)
}

function formatCalendarProfit(value: number): string {
  const amount = Math.abs(value)

  if (amount >= 10000) {
    const tenThousands = (amount / 10000).toFixed(1).replace(/\.0$/, '')
    return `${value > 0 ? '+' : '−'}${tenThousands}万`
  }

  const rounded = Math.round(amount)

  if (rounded === 0) {
    return '0'
  }

  return `${value > 0 ? '+' : '−'}${rounded.toLocaleString('zh-CN')}`
}

async function openDay(date: string): Promise<void> {
  if (!date) {
    return
  }

  const sequence = ++daySequence
  selectedDate.value = date
  daySheetOpen.value = true
  day.value = null
  dayError.value = ''
  dayLoading.value = true

  try {
    const result = await fetchFundReturnDay(date, props.groupId, props.ungrouped)
    if (sequence === daySequence) {
      day.value = result
    }
  } catch (error) {
    if (sequence === daySequence) {
      dayError.value = getApiErrorMessage(error, '当日收益暂时无法读取。')
    }
  } finally {
    if (sequence === daySequence) {
      dayLoading.value = false
    }
  }
}

function statusLabel(status: string): string {
  switch (status) {
    case 'complete':
      return '已披露'
    case 'partial':
      return '部分披露'
    case 'notDisclosed':
      return '未披露'
    default:
      return '依据不足'
  }
}

function rowStatusNote(row: FundReturnDayRow): string {
  const note = row.note?.trim() ?? ''
  if (row.status === 'complete') return note
  const detail = row.status === 'notDisclosed' && note === '该日未披露净值。' ? '' : note
  return [statusLabel(row.status), detail].filter(Boolean).join(' · ')
}

function rowTitle(shareClass: string | null, platform: string | null): string {
  return [shareClass ? `${shareClass} 类` : null, platform].filter(Boolean).join(' · ')
}
</script>

<template>
  <section class="return-panel">
    <div ref="rangeTrack" class="range-tabs" :class="{ 'has-pill': rangePillReady }" role="tablist" aria-label="收益区间">
      <span
        v-if="rangePillReady"
        class="range-pill"
        :class="{ 'is-animated': rangePillAnimated }"
        :style="rangePillStyle"
        aria-hidden="true"
      />
      <button
        v-for="option in rangeOptions"
        :key="option.key"
        type="button"
        :class="{ active: range === option.key }"
        role="tab"
        :aria-selected="range === option.key"
        @click="range = option.key"
      >
        {{ option.label }}
      </button>
    </div>

    <LoadingState v-if="isLoading && !data" variant="chart" compact label="正在读取投资收益" />
    <section v-else-if="errorMessage" class="state">
      <p>{{ errorMessage }}</p>
      <LoadingButton class="secondary-button" :loading="isLoading" loading-label="加载中…" @click="load">重新加载</LoadingButton>
    </section>

    <template v-else-if="data">
      <div class="return-summary">
        <div>
          <span>区间盈亏</span>
          <b :class="amountsMasked ? '' : amountTone(data.intervalProfit)">
            <MoneyAmount v-if="data.intervalProfit !== null" :value="data.intervalProfit" signed />
            <template v-else>—</template>
          </b>
        </div>
        <div>
          <span>区间收益率</span>
          <b :class="amountsMasked ? '' : amountTone(data.intervalRate)">
            {{ data.intervalRate === null ? '—' : amountsMasked ? '••••' : `${formatSignedMoney(data.intervalRate)}%` }}
          </b>
        </div>
      </div>

      <div class="calendar-card">
        <header class="calendar-head">
          <button type="button" class="calendar-nav" :disabled="!canGoPrev" aria-label="上个月" @click="shiftMonth(-1)">‹</button>
          <div class="calendar-title">
            <strong>{{ monthLabel }}</strong>
            <button
              type="button"
              class="info-button"
              aria-label="收益口径说明"
              :aria-expanded="infoOpen"
              :aria-controls="infoPanelId"
              @click="infoOpen = !infoOpen"
            >
              <span aria-hidden="true">ⓘ</span>
            </button>
          </div>
          <button type="button" class="calendar-nav" :disabled="!canGoNext" aria-label="下个月" @click="shiftMonth(1)">›</button>
        </header>
        <Transition name="collapse-reveal">
          <div v-if="infoOpen" :id="infoPanelId" class="calendar-info-panel" role="region" aria-label="收益口径说明">
            <ul class="calendar-info-list">
              <li>按净值披露日归属；未披露日期不计当日收益，累计收益沿用上一有效值。</li>
              <li>区间盈亏含在途资金；区间收益率以区间起始资产为分母，非年化。</li>
              <li>“—”表示当天没有新净值披露或依据不足，不代表收益为 0。</li>
              <li>盈亏不足 1 万元时按元取整，达到 1 万元时以“万”为单位显示。点击日期可查看精确明细。</li>
            </ul>
          </div>
        </Transition>
        <div class="calendar-weekdays" aria-hidden="true">
          <span>一</span><span>二</span><span>三</span><span>四</span><span>五</span><span>六</span><span>日</span>
        </div>
        <div :key="calendarMonth" class="calendar-grid" :class="monthDirection === -1 ? 'is-prev' : monthDirection === 1 ? 'is-next' : ''">
          <button
            v-for="(cell, index) in calendarCells"
            :key="`${cell.date}-${index}`"
            type="button"
            class="calendar-day"
            :class="[dayClass(cell.point), { empty: !cell.date, outside: cell.date && !cell.inRange }]"
            :disabled="!cell.date || !cell.inRange"
            @click="openDay(cell.date)"
          >
            <template v-if="cell.date">
              <span>{{ cell.day }}</span>
              <small
                v-if="cell.inRange"
                :title="!amountsMasked && cell.point?.dailyProfit != null ? formatSignedMoney(cell.point.dailyProfit) : undefined"
              >{{ dayText(cell.point) }}</small>
            </template>
          </button>
        </div>
      </div>

      <div v-if="data.points.length" class="chart-card">
        <FundReturnChart :points="data.points" :range="data.range" />
      </div>

      <ul v-if="visibleReturnNotes.length" class="return-notes">
        <li v-for="note in visibleReturnNotes" :key="note">{{ note }}</li>
      </ul>
    </template>

    <BottomSheet
      :open="daySheetOpen"
      :title="selectedDate ? `${formatBusinessDate(selectedDate)}收益` : '当日收益'"
      @close="daySheetOpen = false"
    >
      <LoadingState v-if="dayLoading" variant="list" :rows="3" compact label="正在读取当日收益" />
      <section v-else-if="dayError" class="state">
        <p>{{ dayError }}</p>
      </section>
      <template v-else-if="day">
        <div class="day-summary">
          <div>
            <span>当日合计</span>
            <b :class="amountsMasked ? '' : amountTone(day.totalProfit)">
              {{ day.totalProfit === null ? '—' : amountsMasked ? '••••' : formatSignedMoney(day.totalProfit) }}
            </b>
          </div>
          <p v-if="daySummaryNote">{{ daySummaryNote }}</p>
        </div>

        <section v-if="day.positions.length" class="day-position-list">
          <article v-for="row in day.positions" :key="row.positionId" class="day-position">
            <div class="day-position-copy">
              <strong>{{ row.name }}</strong>
              <small>{{ rowTitle(row.shareClass, row.platform) || '未标类别' }}</small>
            </div>
            <div class="day-position-value">
              <b :class="amountsMasked ? '' : amountTone(row.dailyProfit)">
                {{ row.dailyProfit === null ? '—' : amountsMasked ? '••••' : formatSignedMoney(row.dailyProfit) }}
              </b>
            </div>
            <small v-if="rowStatusNote(row)" class="day-position-note">{{ rowStatusNote(row) }}</small>
          </article>
        </section>

        <ul v-if="visibleDayNotes.length" class="return-notes">
          <li v-for="note in visibleDayNotes" :key="note">{{ note }}</li>
        </ul>
      </template>
    </BottomSheet>
  </section>
</template>

<style scoped>
.return-panel {
  margin-top: 18px;
}

.range-tabs {
  position: relative;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 3px;
  padding: 3px;
  border-radius: var(--radius-control);
  background: var(--color-brand-soft);
}

.range-pill {
  position: absolute;
  top: 3px;
  bottom: 3px;
  left: 0;
  border-radius: var(--radius-tag);
  background: var(--color-bg-surface);
  box-shadow: 0 1px 4px var(--color-shadow);
  transform-origin: left center;
  pointer-events: none;
}

.range-pill.is-animated {
  transition: transform var(--motion-segment) var(--ease-move);
}

.range-tabs button {
  position: relative;
  z-index: 1;
  min-height: var(--touch-target);
  padding: 0 7px;
  border: 0;
  border-radius: var(--radius-tag);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  transition: color var(--motion-feedback) var(--ease-move);
}

.range-tabs button.active {
  background: var(--color-bg-surface);
  color: var(--color-brand);
  font-weight: 600;
}

.range-tabs.has-pill button.active {
  background: transparent;
}

.return-summary {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
  margin-top: 12px;
}

.return-summary > div {
  min-width: 0;
  padding: 11px 12px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-surface);
}

.return-summary > div > span {
  display: block;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.return-summary b {
  display: block;
  margin-top: 5px;
  overflow: hidden;
  font-size: 0.9375rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.chart-card {
  margin-top: 10px;
  padding: 8px 4px 2px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
}

.calendar-card {
  margin-top: 12px;
  padding: 12px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
}

.calendar-head {
  display: grid;
  grid-template-columns: var(--touch-target) minmax(0, 1fr) var(--touch-target);
  align-items: center;
}

.calendar-title {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 2px;
  min-width: 0;
}

.calendar-head strong {
  font-size: 0.8125rem;
  font-weight: 600;
  white-space: nowrap;
}

.calendar-nav {
  width: var(--touch-target);
  min-height: var(--touch-target);
  border: 0;
  border-radius: var(--radius-tag);
  background: transparent;
  color: var(--color-brand);
  font-size: 1rem;
}

.calendar-nav:disabled {
  color: var(--color-text-disabled);
}

.info-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: 32px;
  min-height: var(--touch-target);
  padding: 0 4px;
  border: 0;
  border-radius: var(--radius-pill);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: 1;
  transition: color var(--motion-feedback) var(--ease-move);
}

.info-button[aria-expanded='true'],
.info-button:hover {
  color: var(--color-brand);
}

.calendar-info-panel {
  margin-top: 4px;
  padding: 10px 12px;
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.6;
}

.calendar-info-list {
  margin: 0;
  padding-left: 16px;
}

.calendar-info-list li + li {
  margin-top: 3px;
}

.calendar-weekdays,
.calendar-grid {
  display: grid;
  grid-template-columns: repeat(7, minmax(0, 1fr));
  gap: 4px;
}

.calendar-weekdays {
  margin-top: 8px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-align: center;
}

.calendar-grid {
  margin-top: 3px;
  min-height: 284px;
  align-content: start;
}

.calendar-grid.is-prev {
  animation: fund-cal-prev var(--motion-content-in) var(--ease-enter);
}

.calendar-grid.is-next {
  animation: fund-cal-next var(--motion-content-in) var(--ease-enter);
}

@keyframes fund-cal-prev {
  from { opacity: 0; transform: translate3d(-8px, 0, 0); }
  to { opacity: 1; transform: translate3d(0, 0, 0); }
}

@keyframes fund-cal-next {
  from { opacity: 0; transform: translate3d(8px, 0, 0); }
  to { opacity: 1; transform: translate3d(0, 0, 0); }
}

.calendar-day {
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: center;
  gap: 2px;
  min-height: 44px;
  padding: 3px 1px;
  overflow: hidden;
  border: 1px solid transparent;
  border-radius: var(--radius-tag);
  background: transparent;
  transition:
    border-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.calendar-day span {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.calendar-day small {
  max-width: 100%;
  overflow: hidden;
  font-size: 0.6875rem;
  font-weight: 500;
  line-height: 1.2;
  letter-spacing: -0.2px;
  font-variant-numeric: tabular-nums;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.calendar-day.profit {
  background: var(--color-finance-gain-bg);
}

.calendar-day.profit small {
  color: var(--color-finance-gain);
}

.calendar-day.loss {
  background: var(--color-finance-loss-bg);
}

.calendar-day.loss small {
  color: var(--color-finance-loss);
}

.calendar-day.quiet {
  background: var(--color-bg-subtle);
}

.calendar-day.empty,
.calendar-day.outside {
  background: transparent;
}

.calendar-day:disabled {
  opacity: 0.55;
}

.calendar-day:not(:disabled):active {
  border-color: var(--color-brand);
  transform: scale(0.95);
  transition-duration: var(--motion-press-in);
}

@media (prefers-reduced-motion: reduce) {
  .range-pill.is-animated {
    transition: none;
  }

  .calendar-grid.is-prev,
  .calendar-grid.is-next {
    animation: none;
  }

  .calendar-day:not(:disabled):active {
    transform: none;
  }
}

.return-notes {
  margin: 10px 0 0;
  padding-left: 16px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.7;
}

.day-summary {
  display: flex;
  justify-content: space-between;
  align-items: flex-end;
  gap: 10px;
  padding-bottom: 12px;
  border-bottom: 1px solid var(--color-border-subtle);
}

.day-summary span {
  display: block;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.day-summary b {
  display: block;
  margin-top: 5px;
  font-size: 1.25rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}

.day-summary p {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-align: right;
}

.day-position-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin-top: 12px;
}

.day-position {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: start;
  gap: 4px 10px;
  padding: 10px;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
}

.day-position-copy {
  min-width: 0;
}

.day-position strong {
  display: block;
  font-size: var(--text-footnote);
  font-weight: 600;
  overflow-wrap: anywhere;
}

.day-position small {
  display: block;
  margin-top: 3px;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.5;
}

.day-position-note {
  grid-column: 1 / -1;
  margin-top: 0;
}

.day-position-value {
  flex: 0 0 auto;
  text-align: right;
  white-space: nowrap;
}

.day-position-value b {
  font-size: 0.75rem;
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}
</style>
