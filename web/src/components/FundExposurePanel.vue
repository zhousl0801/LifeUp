<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { fetchFundExposure, type FundExposure } from '../api/funds'
import Decimal from 'decimal.js'
import { formatMoney, subtractAmounts, sumAmounts } from '../utils/format'

const props = defineProps<{ positionIds: Set<string> }>()
const report = ref<FundExposure>()
const retry = ref(0)
const failed = ref(false)
const filters = ['全部', '指数', '股票', '重合持仓'] as const
const filter = ref<typeof filters[number]>('全部')
const expanded = ref(false)

watch([() => props.positionIds, retry], ([ids], _, cleanup) => {
  const controller = new AbortController()
  report.value = undefined
  failed.value = false
  filter.value = '全部'
  expanded.value = false
  const timer = setTimeout(async () => {
    try {
      const result = await fetchFundExposure(ids, controller.signal)
      if (!controller.signal.aborted) report.value = result
    } catch {
      if (!controller.signal.aborted) failed.value = true
    }
  }, 200)
  cleanup(() => { clearTimeout(timer); controller.abort() })
}, { immediate: true })

const rows = computed(() => report.value?.items.filter(item => {
  if (filter.value === '重合持仓') return item.sources.length > 1
  return filter.value === '全部' || filter.value === (item.kind === 'index' ? '指数' : '股票')
}) ?? [])
const covered = computed(() => report.value ? subtractAmounts(report.value.total, report.value.uncovered) : 0)
const indexValue = computed(() => sumAmounts(
  report.value?.items.filter(item => item.kind === 'index').map(item => item.amount) ?? []
))
const stockValue = computed(() => subtractAmounts(covered.value, indexValue.value))
function pct(value: number) {
  return new Decimal(value).mul(100).div(report.value?.total || 1).toFixed(2) + '%'
}
</script>

<template>
  <section class="exposure">
    <header><h2>持仓穿透</h2><button v-if="failed || report?.warnings.length" @click="retry++">重新获取</button></header>
    <p v-if="failed" role="alert">暂时无法加载持仓分析，请重试。</p>
    <p v-else-if="!report" role="status">正在汇总各基金披露的持仓…</p>
    <template v-else>
      <p v-if="!report.total">当前范围暂无可分析的持仓市值。</p>
      <template v-else>
        <div class="overview">
          <small>已覆盖持仓市值</small>
          <div class="metric"><strong>{{ pct(covered) }}</strong>
            <span>¥{{ formatMoney(covered) }}</span></div>
          <div class="track"><i class="index" :style="{ width: pct(indexValue) }"></i>
            <i class="stock" :style="{ width: pct(stockValue) }"></i></div>
          <div class="legend">
            <span class="index">指数<b>{{ pct(indexValue) }}</b></span>
            <span class="stock">股票<b>{{ pct(stockValue) }}</b></span>
            <span>未覆盖<b>{{ pct(report.uncovered) }}</b></span>
          </div>
        </div>
        <p>按当前持仓市值估算。指数基金全额归入跟踪指数，主动基金仅计入最近披露的前十大股票。其余仓位和缺失数据计入未覆盖。</p>
      </template>
      <details v-if="report.warnings.length" class="warnings">
        <summary>{{ report.warnings.length }} 项数据待补充</summary>
        <p v-for="(w,i) in report.warnings" :key="i">{{ w.fund }} {{ w.code }} · {{ w.reason }}</p>
      </details>
      <template v-if="report.items.length">
        <nav aria-label="标的类型">
          <button v-for="f in filters" :key="f" :aria-pressed="filter === f" @click="filter = f; expanded = false">{{ f }}</button>
        </nav>
        <p v-if="!rows.length">当前筛选下暂无标的。</p>
        <details v-for="item in rows.slice(0, expanded ? rows.length : 10)" :key="item.kind + item.key" :class="item.kind">
          <summary>
            <span><b>{{ item.name }}</b>
              <small>{{ item.kind === 'index' ? '指数' : item.key.replace(/^unlisted:.*?\./, '').replace(/^\d+\./, '') }}
                <template v-if="item.key === 'QQQ' && item.sources.some(s => s.benchmark?.includes('加权'))"> · 含加权指数</template>
                · {{ item.sources.length }} 只基金</small></span>
            <span class="amount"><b>{{ pct(item.amount) }}</b><small>¥{{ formatMoney(item.amount) }}</small></span>
            <div class="track"><i :style="{ width: pct(item.amount) }"></i></div>
          </summary>
          <div v-for="s in item.sources" :key="s.code" class="source">
            <span>{{ s.fund }} {{ s.code }}<small>{{ s.date ? s.date + ' 披露 · 基金内 ' + s.percent + '%' : s.benchmark || '按跟踪指数归类' }}</small></span>
            <b>¥{{ formatMoney(s.amount) }}</b>
          </div>
        </details>
        <button v-if="rows.length > 10" class="more" @click="expanded = !expanded">{{ expanded ? '收起' : '查看全部 ' + rows.length + ' 个标的' }}</button>
      </template>
      <p>数据来源 · 天天基金公开披露　重合持仓按不同基金代码统计，未拆分指数成分股。</p>
    </template>
  </section>
</template>

<style scoped>
.exposure {
  --tone: var(--color-chart-other);
  padding: 18px 16px;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  font-size: var(--text-subhead);
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}
.index { --tone: var(--color-chart-cash); }
.stock { --tone: var(--color-chart-property); }
header, .metric, .legend, .source, nav { display: flex; justify-content: space-between; align-items: center; gap: 6px; }
h2 { margin: 0; font-size: var(--text-headline); }
small, p, .legend { font-size: var(--text-caption); color: var(--color-text-secondary); line-height: 1.65; }
small { display: block; margin-top: 3px; }
.overview { margin-top: 18px; }
strong { font-size: var(--text-title1); letter-spacing: -.04em; }
.metric { flex-wrap: wrap; }
.track { display: flex; height: 4px; background: var(--color-chart-track); border-radius: 8px; overflow: hidden; grid-column: 1/-1; }
.overview .track { margin: 12px 0; height: 10px; background: var(--tone); }
i, .legend span::before { background: var(--tone); }
.legend span::before { content: ''; display: inline-block; width: 8px; height: 8px; border-radius: 50%; margin-right: 5px; }
.legend b { display: block; color: var(--color-text-primary); font-size: var(--text-subhead); }
button { color: var(--color-brand); font-size: var(--text-footnote); min-height: 40px; }
nav { margin: 12px 0 4px; flex-wrap: wrap; }
nav button { flex: auto; color: var(--color-text-secondary); border-radius: 24px; padding: 0 6px; }
button[aria-pressed=true], .warnings { background: var(--color-brand-soft); color: var(--color-brand); }
summary { display: grid; grid-template-columns: 1fr auto auto; gap: 10px; align-items: center; cursor: pointer; padding: 14px 0; list-style: none; }
summary::-webkit-details-marker { display: none; }
summary::after { content: '›'; grid-area: 1/3; color: var(--color-text-secondary); font-size: 20px; }
details[open] summary::after { transform: rotate(90deg); }
.amount { text-align: right; }
.source, .warnings { font-size: var(--text-footnote); padding: 10px; border-radius: 12px; }
.source { background: var(--color-chart-track); margin-bottom: 4px; }
.source b { flex-shrink: 0; }
.warnings summary { padding: 0; }
.more { width: 100%; }
</style>
