<script setup lang="ts">
import { computed, onActivated, ref, watch } from 'vue'
import { fetchLedger, fetchMonthlyReview, type MonthlyReview } from '../api/ledger'
import { getApiErrorMessage } from '../api/client'
import type { LedgerOverview } from '../types/ledger'
import { todayInBusinessTimeZone } from '../utils/format'
import { shiftProvidentMonth as shiftMonth } from '../utils/providentPresentation'
import BottomSheet from './BottomSheet.vue'
import MonthlyBadges from './MonthlyBadges.vue'
import MoneyAmount from './MoneyAmount.vue'

const props = defineProps<{ ledger?: LedgerOverview; home?: boolean; businessDay?: string }>()
const loadedLedger = ref<LedgerOverview>()
const ledger = computed(() => props.ledger ?? loadedLedger.value)
const first = computed(() => ledger.value?.startDate.slice(0, 7) ?? '')
const latest = ref('')
const selected = ref('')
const open = ref(false)
const result = ref<MonthlyReview>()
const loading = ref(false)
const error = ref('')
const seen = ref('')
let sequence = 0

function refreshMonth() {
  latest.value = shiftMonth(todayInBusinessTimeZone().slice(0, 7), -1)
  try {
    seen.value = localStorage.getItem('lifeup.review.' + ledger.value?.id) ?? ''
  } catch { /* Storage is optional. */ }
}
watch([() => ledger.value?.id, () => props.businessDay], refreshMonth, { immediate: true })
onActivated(refreshMonth)

async function load(month: string) {
  const request = ++sequence
  open.value = true
  selected.value = month
  result.value = undefined
  error.value = ''
  loading.value = true
  try {
    if (!props.ledger) loadedLedger.value = await fetchLedger()
    if (request !== sequence || first.value > latest.value) return
    const report = await fetchMonthlyReview(month)
    if (request !== sequence) return
    result.value = report
    if (month === latest.value) {
      seen.value = month
      try {
        localStorage.setItem('lifeup.review.' + ledger.value?.id, month)
      } catch { /* The session still remembers the read. */ }
    }
  } catch (cause) {
    if (request === sequence) error.value = getApiErrorMessage(cause, '月报读取失败，请重试。')
  } finally {
    if (request === sequence) loading.value = false
  }
}

function close() {
  sequence++
  open.value = false
}
</script>

<template>
  <button v-if="!home || (first && first <= latest && seen !== latest)" type="button" class="review-link" :class="{ 'home-review': home }" @click="load(latest)">
    <span>{{ home ? Number(latest.slice(5)) + ' 月积累回顾' : '往月回顾' }}</span>
    <span>{{ home ? '查看 ›' : '›' }}</span>
  </button>
  <BottomSheet :open="open" title="月度积累回顾" @close="close">
    <p v-if="error" role="alert">{{ error }} <button @click="load(selected)">重试</button></p>
    <p v-else-if="first > latest">首份回顾可于 {{ shiftMonth(first, 1) }}-01 查看。</p>
    <template v-else>
      <nav class="review-nav" aria-label="选择回顾月份">
        <button :disabled="!first || selected <= first" @click="load(shiftMonth(selected, -1))">上一月</button>
        <b>{{ selected }}</b>
        <button :disabled="selected >= latest" @click="load(shiftMonth(selected, 1))">下一月</button>
      </nav>
      <p v-if="loading" role="status">正在读取月报…</p>
      <template v-else-if="result">
        <small>{{ result.from.endsWith('-01') ? result.from : '自 ' + result.from + ' 建账起' }} 至 {{ result.to }}</small>
        <p v-if="!result.review.hasCashEntries">{{ result.review.hasSummaryEntries ? '本月仅有历史汇总，缺少实际收支明细。' : '本月未记录日常收支。' }}</p>
        <div class="review-total">同口径资产变化
          <strong><MoneyAmount :value="result.comparableChange" signed /></strong>
        </div>
        <dl>
          <div v-if="result.review.hasCashEntries"><dt>生活结余</dt><dd><MoneyAmount :value="result.livingSurplus" signed /></dd></div>
          <div><dt>公积金缴存</dt><dd><MoneyAmount :value="result.providentDeposit" signed /></dd></div>
          <div><dt>投资市值变化</dt><dd><MoneyAmount :value="result.marketValueChange" signed /></dd></div>
          <div><dt>核对差额</dt><dd><MoneyAmount :value="result.review.correctionsComplete ? result.reconciliationDifference : null" signed /></dd></div>
          <div v-if="result.addedRecords"><dt>新增记录（单列）</dt><dd><MoneyAmount :value="result.addedRecords" /></dd></div>
        </dl>
        <p v-if="!result.hasComparableData">期初基线或估值资料不足，暂无法比较资产变化。</p>
        <p v-if="result.review.correctionsComplete && result.hasComparableData && result.marketValueChange === null">本月资产记录范围有变，暂无法单独确认市值变化。</p>
        <p v-if="!result.review.correctionsComplete">持仓核对依据不足，暂无法拆分变化来源。</p>
        <MonthlyBadges v-if="open" :key="selected" :from="result.from" :to="result.to" />
      </template>
    </template>
  </BottomSheet>
</template>

<style scoped>
.review-link, .review-nav button { border: 0; background: transparent; color: var(--color-text-link); min-height: var(--touch-target); padding: 8px 0; font: inherit; }
.home-review {
  display: flex;
  justify-content: space-between;
  align-items: center;
  width: 100%;
  margin: 10px 0 -8px;
  border-top: 1px solid var(--color-border-subtle);
  font-size: var(--text-footnote);
}
.review-total { margin-top: var(--space-4); color: var(--color-text-secondary); font-size: var(--text-footnote); }
.review-total strong { display: block; color: var(--color-text-primary); font: 700 var(--text-title1) var(--font-numeric); }
dl div { border-bottom: 1px solid var(--color-border-subtle); }
.review-nav, dl div { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
.review-nav button:disabled { opacity: .4; }
dl div { padding: 9px 0; }
dd { margin: 0; font-variant-numeric: tabular-nums; }
</style>
