<script setup lang="ts">
import { computed, shallowRef, useTemplateRef, watch } from 'vue'
import Decimal from 'decimal.js'
import { subtractAmounts } from '../utils/format'
import {
  fetchFundAllocation,
  fetchFundExposure,
  type ExposureItem,
  type ExposureMarket,
  type ExposureMode,
  type ExposureOverlapPair,
  type FundAllocation,
  type FundExposure
} from '../api/funds'
import { useAmountPrivacy } from '../composables/useAmountPrivacy'
import { useSlidingIndicator } from '../composables/useSlidingIndicator'
import { activePreset, resolvedTheme } from '../utils/theme'
import {
  displayTicker,
  formatExposurePercent,
  formatExposureRatio,
  marketLabel,
  periodLabel,
  type ExposureDetail
} from '../utils/fundExposure'
import ExposureStructureChart, { type StructureSlice } from './funds/ExposureStructureChart.vue'
import ExposureIndustryBars from './funds/ExposureIndustryBars.vue'
import ExposureDetailSheet from './funds/ExposureDetailSheet.vue'

type StructureTab = 'market' | 'asset' | 'industry'
type DetailTab = 'items' | 'overlaps' | 'reports'
type ItemFilter = 'all' | 'index' | 'overlap' | ExposureMarket
type ItemSort = 'amount' | 'overlap'

const initialVisibleCount = 10
const batchSize = 20

const { positionIds } = defineProps<{
  positionIds: Set<string>
}>()

const { maskMoney } = useAmountPrivacy()

const report = shallowRef<FundExposure | undefined>(undefined)
const exposureFailed = shallowRef(false)
const exposureRetry = shallowRef(0)

const allocation = shallowRef<FundAllocation | undefined>(undefined)
const allocationFailed = shallowRef(false)
const allocationLoading = shallowRef(false)
const allocationRetry = shallowRef(0)

const mode = shallowRef<ExposureMode>('full')
const modeTrackRef = useTemplateRef<HTMLElement>('modeTrack')
const {
  ready: modePillReady,
  animated: modePillAnimated,
  indicatorStyle: modePillStyle
} = useSlidingIndicator(modeTrackRef, mode, {
  activeSelector: '.active'
})

const structureTab = shallowRef<StructureTab>('market')
const detailTab = shallowRef<DetailTab>('items')
const itemFilter = shallowRef<ItemFilter>('all')
const itemSort = shallowRef<ItemSort>('amount')
const hideTiny = shallowRef(false)
const query = shallowRef('')
const visibleCount = shallowRef(initialVisibleCount)
const activeDetail = shallowRef<ExposureDetail | null>(null)

watch([() => positionIds, exposureRetry, mode], ([ids], _prev, onCleanup) => {
  const controller = new AbortController()
  report.value = undefined
  exposureFailed.value = false
  itemFilter.value = 'all'
  visibleCount.value = initialVisibleCount
  query.value = ''
  if (activeDetail.value?.kind !== 'methodology') {
    activeDetail.value = null
  }

  const timer = setTimeout(async () => {
    try {
      const result = await fetchFundExposure(ids, controller.signal, mode.value)
      if (result.mode !== mode.value) {
        throw new Error('报告口径不一致')
      }
      if (!controller.signal.aborted) {
        report.value = result
      }
    } catch {
      if (!controller.signal.aborted) {
        exposureFailed.value = true
      }
    }
  }, 200)

  onCleanup(() => {
    clearTimeout(timer)
    controller.abort()
  })
}, { immediate: true })

watch([() => positionIds, allocationRetry], ([ids], _prev, onCleanup) => {
  const controller = new AbortController()
  allocation.value = undefined
  allocationFailed.value = false

  if (ids.size === 0) {
    allocationLoading.value = false
    return
  }

  allocationLoading.value = true

  const timer = setTimeout(async () => {
    try {
      const result = await fetchFundAllocation(ids, controller.signal)
      if (!controller.signal.aborted) {
        allocation.value = result
      }
    } catch {
      if (!controller.signal.aborted) {
        allocationFailed.value = true
      }
    } finally {
      if (!controller.signal.aborted) {
        allocationLoading.value = false
      }
    }
  }, 200)

  onCleanup(() => {
    clearTimeout(timer)
    controller.abort()
  })
}, { immediate: true })

watch([itemFilter, itemSort, hideTiny, query], () => {
  visibleCount.value = initialVisibleCount
})

const marketSlices = computed<StructureSlice[]>(() =>
  (report.value?.markets ?? []).map((bucket) => ({
    key: bucket.market,
    label: marketLabel(bucket.market),
    amount: bucket.amount,
    percent: bucket.percent,
    meta: `${bucket.itemCount} 个标的`
  }))
)

const assetSlices = computed<StructureSlice[]>(() =>
  (allocation.value?.assets ?? []).map((bucket) => ({
    key: bucket.key,
    label: bucket.label,
    amount: bucket.amount,
    percent: bucket.percent,
    meta: `${bucket.contributors.length} 只基金`
  }))
)

const leverageBarScale = computed(() => {
  const max = (allocation.value?.assets ?? []).reduce((acc, bucket) => Math.max(acc, bucket.percent), 100)
  return Math.max(100, max)
})

const leveragePalette = computed(() => activePreset.value.categoryPalette[resolvedTheme.value].series)

const leverageRows = computed(() =>
  (allocation.value?.assets ?? []).map((bucket, index) => ({
    bucket,
    width: `${Math.min(100, Math.max(1, new Decimal(bucket.percent).mul(100).div(leverageBarScale.value).toNumber()))}%`,
    color: leveragePalette.value[index % leveragePalette.value.length]
      ?? activePreset.value.categoryPalette[resolvedTheme.value].remainder
  }))
)

const activeMarketKey = computed<string | null>(() =>
  itemFilter.value === 'cn'
    || itemFilter.value === 'hk'
    || itemFilter.value === 'us'
    || itemFilter.value === 'overseas'
    || itemFilter.value === 'unknown'
    ? itemFilter.value
    : null
)

const presentMarkets = computed(() => new Set((report.value?.items ?? []).map((item) => item.market)))

const filterChips = computed<{ key: ItemFilter; label: string }[]>(() => {
  const chips: { key: ItemFilter; label: string }[] = [
    { key: 'all', label: '全部' },
    { key: 'index', label: '指数' },
    { key: 'cn', label: 'A股' },
    { key: 'hk', label: '港股' },
    { key: 'us', label: '美股' }
  ]

  if (presentMarkets.value.has('overseas') || itemFilter.value === 'overseas') {
    chips.push({ key: 'overseas', label: '海外其他' })
  }

  if (presentMarkets.value.has('unknown') || itemFilter.value === 'unknown') {
    chips.push({ key: 'unknown', label: '未识别' })
  }

  chips.push({ key: 'overlap', label: '重合持仓' })
  return chips
})

const searchKeyword = computed(() => query.value.trim().toLowerCase())

const filteredItems = computed<ExposureItem[]>(() => {
  const current = report.value
  if (!current) {
    return []
  }

  const keyword = searchKeyword.value
  const total = current.total

  const matched = current.items.filter((item) => {
    if (keyword) {
      const searchable = [item.name, item.key, ...item.sources.map((source) => source.fund + source.code)]
      if (!searchable.some((value) => value.toLowerCase().includes(keyword))) {
        return false
      }
    }

    if (hideTiny.value && total > 0) {
      const percent = new Decimal(item.amount).mul(100).div(total)
      if (percent.lt(0.1)) {
        return false
      }
    }

    switch (itemFilter.value) {
      case 'all':
        return true
      case 'index':
        return item.kind === 'index'
      case 'overlap':
        return item.sources.length > 1
      default:
        return item.market === itemFilter.value
    }
  })

  if (itemSort.value === 'overlap') {
    return [...matched].sort((a, b) =>
      b.sources.length - a.sources.length || b.amount - a.amount
    )
  }

  return matched
})

const visibleItems = computed(() => filteredItems.value.slice(0, visibleCount.value))
const remainingItemCount = computed(() => Math.max(0, filteredItems.value.length - visibleCount.value))
const nextLoadCount = computed(() => Math.min(batchSize, remainingItemCount.value))

const periods = computed(() =>
  [...new Set((report.value?.reports ?? []).map((entry) => entry.date))].sort().reverse()
)

const stockCount = computed(() =>
  (report.value?.items ?? []).filter((item) => item.kind === 'stock').length
)

const analyzedFundCount = computed(() =>
  new Set((report.value?.items ?? []).flatMap((item) => item.sources.map((source) => source.code))).size
)

const hasIndustries = computed(() => {
  const industries = allocation.value?.industries
  return Boolean(industries && (industries.csrc.length > 0 || industries.gics.length > 0))
})

function refreshAll(): void {
  exposureRetry.value++
  allocationRetry.value++
}

function handleMarketSelect(marketKey: string): void {
  const key = marketKey as ExposureMarket
  itemFilter.value = itemFilter.value === key ? 'all' : key
  detailTab.value = 'items'
}

function handleAssetSelect(assetKey: string): void {
  const bucket = allocation.value?.assets.find((entry) => entry.key === assetKey)
  if (bucket) {
    activeDetail.value = { kind: 'asset', bucket }
  }
}

function openItemDetail(item: ExposureItem): void {
  if (!report.value) {
    return
  }

  activeDetail.value = { kind: 'item', item, total: report.value.total }
}

function openOverlapDetail(pair: ExposureOverlapPair): void {
  activeDetail.value = { kind: 'overlap', pair }
}

function overlapBadgeLabel(pair: ExposureOverlapPair): string {
  if (pair.relation === 'sameBenchmark') {
    return '同一指数 100%'
  }

  if (pair.relation === 'sameDisplayGroup') {
    return '同属纳指 QQQ 组'
  }

  return `重合 ${formatExposurePercent(pair.overlapPercent ?? 0)}`
}

function itemWidth(amount: number): string {
  if (!report.value || report.value.total <= 0) {
    return '0%'
  }

  const ratio = new Decimal(amount).mul(100).div(report.value.total)
  return `${Math.min(100, Math.max(0, ratio.toNumber()))}%`
}
</script>

<template>
  <section class="exposure">
    <header class="exposure-header">
      <h2 class="exposure-title">持仓穿透</h2>
      <div class="header-actions">
        <button
          type="button"
          class="header-action"
          aria-label="查看统计口径说明"
          @click="activeDetail = { kind: 'methodology' }"
        >
          <svg class="info-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <circle cx="12" cy="12" r="9" />
            <path d="M12 11v5" />
            <circle cx="12" cy="8" r="0.6" fill="currentColor" stroke="none" />
          </svg>
          <span>口径</span>
        </button>
        <button type="button" class="header-action action-brand" @click="refreshAll">
          重新获取
        </button>
      </div>
    </header>

    <div
      ref="modeTrack"
      class="mode-switch"
      :class="{ 'has-pill': modePillReady }"
      role="group"
      aria-label="分析口径"
    >
      <span
        v-if="modePillReady"
        class="mode-pill"
        :class="{ 'is-animated': modePillAnimated }"
        :style="modePillStyle"
        aria-hidden="true"
      />
      <button
        type="button"
        class="mode-button"
        :class="{ active: mode === 'full' }"
        :aria-pressed="mode === 'full'"
        @click="mode = 'full'"
      >
        完整持仓
      </button>
      <button
        type="button"
        class="mode-button"
        :class="{ active: mode === 'latest' }"
        :aria-pressed="mode === 'latest'"
        @click="mode = 'latest'"
      >
        最新重仓
      </button>
    </div>

    <p v-if="exposureFailed" class="status-text is-error" role="alert">暂时无法加载持仓分析，请重试。</p>
    <p v-else-if="!report" class="status-text" role="status">正在汇总各基金披露的持仓…</p>

    <template v-else>
      <p v-if="!report.total" class="status-text">当前范围暂无可分析的持仓市值。</p>

      <template v-else>
        <!-- 组合体检：3 列紧凑指标卡 -->
        <div class="health-grid" aria-label="组合体检">
          <div class="health-card">
            <span class="health-label">Top 10 集中度</span>
            <strong class="health-value">{{ formatExposurePercent(report.metrics.top10Percent) }}</strong>
            <small class="health-meta">{{ maskMoney(report.metrics.top10Amount) }}</small>
          </div>
          <div class="health-card">
            <span class="health-label">最大单一敞口</span>
            <strong class="health-value">
              {{ report.metrics.maxItem ? formatExposurePercent(report.metrics.maxItem.percent) : '—' }}
            </strong>
            <small class="health-meta" :title="report.metrics.maxItem?.name">
              <template v-if="report.metrics.maxItem">
                {{ report.metrics.maxItem.name }} · {{ maskMoney(report.metrics.maxItem.amount) }}
              </template>
              <template v-else>暂无持仓</template>
            </small>
          </div>
          <div class="health-card">
            <span class="health-label">重合标的占比</span>
            <strong class="health-value">{{ formatExposurePercent(report.metrics.overlapPercent) }}</strong>
            <small class="health-meta">{{ report.metrics.overlapItemCount }} 个重合标的</small>
          </div>
        </div>

        <!-- 结构透视 -->
        <section class="panel-section">
          <div class="section-tabs" role="tablist" aria-label="结构透视">
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: structureTab === 'market' }"
              :aria-selected="structureTab === 'market'"
              @click="structureTab = 'market'"
            >
              市场地域
            </button>
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: structureTab === 'asset' }"
              :aria-selected="structureTab === 'asset'"
              @click="structureTab = 'asset'"
            >
              大类资产
            </button>
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: structureTab === 'industry' }"
              :aria-selected="structureTab === 'industry'"
              @click="structureTab = 'industry'"
            >
              行业配置
            </button>
          </div>

          <div v-if="structureTab === 'market'" class="section-body">
            <p class="coverage-note">
              已覆盖 {{ formatExposurePercent(report.metrics.coveredPercent) }}
              （{{ maskMoney(subtractAmounts(report.total, report.uncovered)) }} / {{ maskMoney(report.total) }}）
              <template v-if="activeMarketKey"> · 点击已选市场可取消筛选</template>
            </p>
            <ExposureStructureChart
              v-if="marketSlices.length"
              :slices="marketSlices"
              :total="report.total"
              center-title="市场分布"
              chart-label="基金持仓市场地域分布图"
              :active-key="activeMarketKey"
              @select="handleMarketSelect"
            />
            <p v-else class="status-text">暂无可归类的市场分布数据。</p>
          </div>

          <div v-else-if="structureTab === 'asset'" class="section-body">
            <div v-if="allocationFailed" class="inline-state" role="alert">
              <span>大类资产配置暂时无法加载。</span>
              <button type="button" class="retry-button" @click="allocationRetry++">重试</button>
            </div>
            <p v-else-if="allocationLoading || !allocation" class="status-text" role="status">
              正在获取基金资产配置…
            </p>
            <template v-else-if="allocation.assets.length">
              <div v-if="allocation.hasLeverage" class="leverage-view">
                <span class="leverage-badge">
                  {{ allocation.assets.some((item) => item.key === 'bond' && item.amount > 0)
                    ? '含债券融资杠杆'
                    : '总敞口超 100%（含杠杆或应付款）' }} · 总敞口 {{ formatExposurePercent(allocation.totalExposurePercent) }}
                </span>
                <ul class="leverage-bars">
                  <li v-for="row in leverageRows" :key="row.bucket.key">
                    <button
                      type="button"
                      class="leverage-row"
                      @click="handleAssetSelect(row.bucket.key)"
                    >
                      <span class="leverage-meta">
                        <span class="leverage-label">{{ row.bucket.label }}</span>
                        <span class="leverage-values">
                          <strong>{{ formatExposurePercent(row.bucket.percent) }}</strong>
                          <small>{{ maskMoney(row.bucket.amount) }}</small>
                        </span>
                      </span>
                      <span class="leverage-track" aria-hidden="true">
                        <span class="leverage-fill" :style="{ width: row.width, background: row.color }" />
                        <span
                          class="leverage-ref"
                          :style="{ left: `${Math.min(99.5, (100 / leverageBarScale) * 100)}%` }"
                        />
                      </span>
                    </button>
                  </li>
                </ul>
              </div>
              <ExposureStructureChart
                v-else
                :slices="assetSlices"
                :total="allocation.total"
                center-title="大类资产"
                chart-label="基金大类资产配置图"
                @select="handleAssetSelect"
              />
              <details v-if="allocation.warnings.length" class="sub-warnings">
                <summary>{{ allocation.warnings.length }} 项配置提示</summary>
                <p v-for="(warning, idx) in allocation.warnings" :key="`${warning.code}-${idx}`" class="warning-line">
                  {{ warning.fund }} {{ warning.code }} · {{ warning.reason }}
                </p>
              </details>
            </template>
            <p v-else class="status-text">暂无可展示的大类资产配置。</p>
          </div>

          <div v-else class="section-body">
            <div v-if="allocationFailed" class="inline-state" role="alert">
              <span>行业配置暂时无法加载。</span>
              <button type="button" class="retry-button" @click="allocationRetry++">重试</button>
            </div>
            <p v-else-if="allocationLoading || !allocation" class="status-text" role="status">
              正在获取基金行业配置…
            </p>
            <template v-else>
              <p class="coverage-note">
                已披露行业 {{ allocation.industries.disclosedFundCount }} 只基金（占组合 {{ formatExposurePercent(allocation.industries.disclosedPercent) }}）
                <template v-if="allocation.industries.indexExcludedPercent > 0">
                  · 指数基金 {{ formatExposurePercent(allocation.industries.indexExcludedPercent) }} 不拆行业
                </template>
              </p>
              <div v-if="hasIndustries" class="industry-groups">
                <ExposureIndustryBars
                  v-if="allocation.industries.csrc.length"
                  title="国内行业（证监会）"
                  :buckets="allocation.industries.csrc"
                  @select="(bucket) => activeDetail = { kind: 'industry', bucket }"
                />
                <ExposureIndustryBars
                  v-if="allocation.industries.gics.length"
                  title="港美/海外（GICS）"
                  :buckets="allocation.industries.gics"
                  :palette-offset="2"
                  @select="(bucket) => activeDetail = { kind: 'industry', bucket }"
                />
              </div>
              <p v-else class="status-text">当前范围暂无已披露的行业配置数据。</p>
              <details v-if="allocation.warnings.length" class="sub-warnings">
                <summary>{{ allocation.warnings.length }} 项配置提示</summary>
                <p v-for="(warning, idx) in allocation.warnings" :key="`${warning.code}-${idx}`" class="warning-line">
                  {{ warning.fund }} {{ warning.code }} · {{ warning.reason }}
                </p>
              </details>
            </template>
          </div>
        </section>

        <!-- 明细与诊断 -->
        <section class="panel-section">
          <div class="section-tabs" role="tablist" aria-label="明细与诊断">
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: detailTab === 'items' }"
              :aria-selected="detailTab === 'items'"
              @click="detailTab = 'items'"
            >
              底层标的
            </button>
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: detailTab === 'overlaps' }"
              :aria-selected="detailTab === 'overlaps'"
              @click="detailTab = 'overlaps'"
            >
              基金重合
            </button>
            <button
              type="button"
              role="tab"
              class="section-tab"
              :class="{ active: detailTab === 'reports' }"
              :aria-selected="detailTab === 'reports'"
              @click="detailTab = 'reports'"
            >
              报告期
            </button>
          </div>

          <div v-if="detailTab === 'items'" class="section-body">
            <template v-if="report.items.length">
              <div class="filter-bar" role="group" aria-label="筛选底层标的">
                <button
                  v-for="chip in filterChips"
                  :key="chip.key"
                  type="button"
                  class="filter-chip"
                  :aria-pressed="itemFilter === chip.key"
                  @click="itemFilter = chip.key"
                >
                  {{ chip.label }}
                </button>
              </div>

              <div class="toolbar-row">
                <div class="sort-group" role="group" aria-label="标的排序">
                  <button
                    type="button"
                    class="tool-button"
                    :aria-pressed="itemSort === 'amount'"
                    @click="itemSort = 'amount'"
                  >
                    按金额
                  </button>
                  <button
                    type="button"
                    class="tool-button"
                    :aria-pressed="itemSort === 'overlap'"
                    @click="itemSort = 'overlap'"
                  >
                    按重合数
                  </button>
                </div>
                <button
                  type="button"
                  class="tool-button"
                  :aria-pressed="hideTiny"
                  @click="hideTiny = !hideTiny"
                >
                  隐藏 &lt;0.1%
                </button>
              </div>

              <input
                v-if="report.items.length > 10"
                v-model="query"
                type="search"
                class="search-input"
                aria-label="搜索标的或基金"
                placeholder="搜索股票、指数、基金或代码"
              />

              <p v-if="!filteredItems.length" class="status-text">当前筛选下暂无标的。</p>
              <ul v-else class="item-list">
                <li v-for="item in visibleItems" :key="`${item.kind}-${item.key}`">
                  <button
                    type="button"
                    class="item-row"
                    :class="item.kind"
                    @click="openItemDetail(item)"
                  >
                    <span class="item-main">
                      <span class="item-copy">
                        <strong class="item-name">{{ item.name }}</strong>
                        <small class="item-meta">
                          {{ item.kind === 'index' ? '指数' : displayTicker(item.key) }}
                          · {{ marketLabel(item.market) }}
                          <template v-if="item.key === 'QQQ' && item.sources.some((s) => s.benchmark?.includes('加权'))">
                            · 含加权指数
                          </template>
                          · {{ item.sources.length }} 只基金
                        </small>
                      </span>
                      <span class="item-numbers">
                        <strong class="item-percent">{{ formatExposureRatio(item.amount, report.total) }}</strong>
                        <small class="item-amount">{{ maskMoney(item.amount) }}</small>
                      </span>
                    </span>
                    <span class="item-track" aria-hidden="true">
                      <span class="item-fill" :style="{ width: itemWidth(item.amount) }" />
                    </span>
                  </button>
                </li>
              </ul>

              <div v-if="remainingItemCount > 0 || visibleCount > initialVisibleCount" class="batch-actions">
                <button
                  v-if="remainingItemCount > 0"
                  type="button"
                  class="batch-button"
                  @click="visibleCount += batchSize"
                >
                  再加载 {{ nextLoadCount }} 个（剩余 {{ remainingItemCount }} 个）
                </button>
                <button
                  v-if="visibleCount > initialVisibleCount && filteredItems.length > initialVisibleCount"
                  type="button"
                  class="batch-button is-secondary"
                  @click="visibleCount = initialVisibleCount"
                >
                  收起
                </button>
              </div>
            </template>
            <p v-else class="status-text">暂无可穿透的底层标的。</p>
          </div>

          <div v-else-if="detailTab === 'overlaps'" class="section-body">
            <ul v-if="report.overlaps.length" class="overlap-list">
              <li
                v-for="pair in report.overlaps"
                :key="`${pair.fundA.code}-${pair.fundB.code}`"
              >
                <button
                  type="button"
                  class="overlap-row"
                  @click="openOverlapDetail(pair)"
                >
                  <span class="overlap-copy">
                    <strong class="overlap-title">{{ pair.fundA.fund }} × {{ pair.fundB.fund }}</strong>
                    <small v-if="pair.relation === 'sameDisplayGroup'" class="overlap-meta">
                      {{ pair.fundA.benchmark || pair.fundA.code }} / {{ pair.fundB.benchmark || pair.fundB.code }}
                    </small>
                    <small v-else-if="pair.relation === 'sameBenchmark'" class="overlap-meta">
                      {{ pair.fundA.benchmark || pair.sharedItems[0]?.name }}
                    </small>
                    <small v-else class="overlap-meta">
                      {{ pair.sharedCount }} 个共同标的
                    </small>
                  </span>
                  <span
                    class="overlap-badge"
                    :class="`is-${pair.relation}`"
                  >
                    {{ overlapBadgeLabel(pair) }}
                  </span>
                </button>
              </li>
            </ul>
            <p v-else class="status-text">当前基金之间暂无显著重合持仓。</p>
          </div>

          <div v-else class="section-body">
            <template v-if="periods.length">
              <p class="coverage-note">
                <strong>{{ periods.length === 1 ? periodLabel(periods[0]!, mode) : '多个报告期 · 分基金查看' }}</strong>
                · 已分析 {{ analyzedFundCount }} 只基金 · {{ stockCount }} 只股票
              </p>
              <ul class="report-list">
                <li v-for="entry in report.reports" :key="entry.code" class="report-row">
                  <div class="report-copy">
                    <strong class="report-name">{{ entry.fund }} {{ entry.code }}</strong>
                    <small class="report-meta">
                      {{ entry.date }} · {{ entry.count }} 只股票 · 占净值 {{ entry.percent }}%{{ entry.fromPdf ? ' · 原文解析' : '' }}
                    </small>
                  </div>
                  <a
                    v-if="entry.documentId"
                    class="report-link"
                    :href="`https://pdf.dfcfw.com/pdf/H2_${entry.documentId}_1.pdf`"
                    target="_blank"
                    rel="noopener noreferrer"
                    :aria-label="`${entry.fund}报告原文`"
                  >
                    原文 ↗
                  </a>
                </li>
              </ul>
            </template>
            <p v-else class="status-text">暂无定期报告期明细。</p>
          </div>
        </section>
      </template>

      <details v-if="report.warnings.length" class="warnings">
        <summary class="warnings-summary">{{ report.warnings.length }} 项数据待补充</summary>
        <p v-for="(warning, idx) in report.warnings" :key="`${warning.code}-${idx}`" class="warning-line">
          {{ warning.fund }} {{ warning.code }} · {{ warning.reason }}
        </p>
      </details>
    </template>

    <ExposureDetailSheet :detail="activeDetail" @close="activeDetail = null" />
  </section>
</template>

<style scoped>
.exposure {
  --tone: var(--color-chart-other);
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  padding: var(--space-4);
  border-radius: var(--radius-card);
  border: 1px solid var(--color-border-subtle);
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
  overflow-wrap: anywhere;
}

.exposure-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.exposure-title {
  margin: 0;
  font-size: var(--text-headline);
  font-weight: 700;
}

.header-actions {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
}

.header-action {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  min-height: var(--touch-target);
  padding: 0 var(--space-2);
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
  cursor: pointer;
}

.header-action:hover {
  background: var(--color-bg-subtle);
  color: var(--color-text-primary);
}

.header-action.action-brand {
  color: var(--color-brand);
  font-weight: 600;
}

.info-icon {
  width: 15px;
  height: 15px;
  flex-shrink: 0;
}

.mode-switch {
  position: relative;
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 3px;
  padding: 3px;
  border-radius: var(--radius-pill);
  background: var(--color-bg-subtle);
}

.mode-pill {
  position: absolute;
  top: 3px;
  bottom: 3px;
  left: 0;
  border-radius: var(--radius-pill);
  background: var(--color-bg-surface);
  box-shadow: 0 1px 4px var(--color-shadow);
  transform-origin: left center;
  pointer-events: none;
}

.mode-pill.is-animated {
  transition: transform var(--motion-segment) var(--ease-move);
}

.mode-button {
  position: relative;
  z-index: 1;
  min-height: 40px;
  padding: 0 var(--space-3);
  border: 0;
  border-radius: var(--radius-pill);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
  cursor: pointer;
  transition: color var(--motion-feedback) var(--ease-move);
}

.mode-button.active {
  color: var(--color-brand);
  font-weight: 600;
}

.mode-switch:not(.has-pill) .mode-button.active {
  background: var(--color-bg-surface);
}

.health-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: var(--space-2);
}

.health-card {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
  padding: var(--space-3) var(--space-2);
  border-radius: var(--radius-control);
  border: 1px solid var(--color-border-subtle);
  background: var(--color-bg-subtle);
}

.health-label {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.health-value {
  color: var(--color-text-primary);
  font-family: var(--font-numeric);
  font-size: var(--text-subhead);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
}

.health-meta {
  color: var(--color-text-secondary);
  font-family: var(--font-numeric);
  font-size: var(--text-caption);
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.panel-section {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding-top: var(--space-3);
  border-top: 1px solid var(--color-border-subtle);
}

.section-tabs {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  border-bottom: 1px solid var(--color-border-subtle);
}

.section-tab {
  position: relative;
  min-height: var(--touch-target);
  padding: 0 var(--space-2);
  border: 0;
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  font-weight: 500;
  cursor: pointer;
}

.section-tab.active {
  color: var(--color-brand);
  font-weight: 600;
}

.section-tab.active::after {
  content: '';
  position: absolute;
  right: 22%;
  bottom: -1px;
  left: 22%;
  height: 2px;
  background: var(--color-brand);
}

.section-body {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.coverage-note {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
  line-height: var(--leading-normal);
}

.status-text {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.status-text.is-error {
  color: var(--color-error);
}

.inline-state {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
  padding: var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-error-bg);
  color: var(--color-error);
  font-size: var(--text-footnote);
}

.retry-button {
  flex-shrink: 0;
  min-height: 36px;
  padding: 0 var(--space-3);
  border: 1px solid var(--color-border-default);
  border-radius: var(--radius-control);
  background: var(--color-bg-surface);
  color: var(--color-text-primary);
  font-size: var(--text-caption);
  font-weight: 600;
  cursor: pointer;
}

.leverage-view {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.leverage-badge {
  align-self: flex-start;
  padding: 4px var(--space-2);
  border-radius: var(--radius-tag);
  background: var(--color-warning-bg);
  color: var(--color-warning);
  font-family: var(--font-numeric);
  font-size: var(--text-caption);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.leverage-bars {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.leverage-row {
  display: flex;
  flex-direction: column;
  gap: 6px;
  width: 100%;
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
}

.leverage-bars li:last-child .leverage-row {
  border-bottom: 0;
}

.leverage-meta {
  display: flex;
  justify-content: space-between;
  align-items: baseline;
  gap: var(--space-2);
}

.leverage-label {
  font-size: var(--text-footnote);
  font-weight: 500;
}

.leverage-values {
  display: inline-flex;
  align-items: baseline;
  gap: var(--space-2);
  font-family: var(--font-numeric);
  font-size: var(--text-footnote);
  font-variant-numeric: tabular-nums;
}

.leverage-values small {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.leverage-track {
  position: relative;
  display: block;
  width: 100%;
  height: 8px;
  border-radius: var(--radius-pill);
  background: var(--color-chart-track);
  overflow: hidden;
}

.leverage-fill {
  display: block;
  height: 100%;
  border-radius: var(--radius-pill);
}

.leverage-ref {
  position: absolute;
  top: 0;
  bottom: 0;
  width: 1px;
  background: var(--color-text-secondary);
  opacity: 0.6;
}

.industry-groups {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.filter-bar {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.filter-chip {
  min-height: 34px;
  padding: 0 var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-pill);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-weight: 500;
  cursor: pointer;
}

.filter-chip[aria-pressed='true'] {
  border-color: transparent;
  background: var(--color-brand-soft);
  color: var(--color-brand);
  font-weight: 600;
}

.toolbar-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.sort-group {
  display: inline-flex;
  gap: 6px;
}

.tool-button {
  min-height: 34px;
  padding: 0 var(--space-2);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  font-weight: 500;
  cursor: pointer;
}

.tool-button[aria-pressed='true'] {
  border-color: var(--color-brand);
  background: var(--color-brand-soft);
  color: var(--color-brand);
  font-weight: 600;
}

.search-input {
  width: 100%;
  box-sizing: border-box;
  min-height: 42px;
  padding: 0 var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
}

.item-list,
.overlap-list,
.report-list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.item-row {
  display: flex;
  flex-direction: column;
  gap: 6px;
  width: 100%;
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
}

.item-row.index {
  --tone: var(--color-chart-cash);
}

.item-row.stock {
  --tone: var(--color-chart-property);
}

.item-list li:last-child .item-row {
  border-bottom: 0;
}

.item-main {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
}

.item-copy,
.overlap-copy,
.report-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.item-name,
.overlap-title,
.report-name {
  font-size: var(--text-footnote);
  font-weight: 600;
}

.item-meta,
.overlap-meta,
.report-meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.45;
}

.item-numbers {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  flex-shrink: 0;
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
}

.item-percent {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.item-amount {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.item-track {
  display: block;
  width: 100%;
  height: 4px;
  border-radius: var(--radius-pill);
  background: var(--color-chart-track);
  overflow: hidden;
}

.item-fill {
  display: block;
  height: 100%;
  background: var(--tone);
  border-radius: var(--radius-pill);
}

.batch-actions {
  display: flex;
  gap: var(--space-2);
}

.batch-button {
  flex: 1;
  min-height: var(--touch-target);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-brand);
  font-size: var(--text-footnote);
  font-weight: 600;
  cursor: pointer;
}

.batch-button.is-secondary {
  flex: 0 0 auto;
  padding: 0 var(--space-3);
  color: var(--color-text-secondary);
}

.overlap-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
  width: 100%;
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border: 0;
  border-bottom: 1px solid var(--color-border-subtle);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
}

.overlap-list li:last-child .overlap-row {
  border-bottom: 0;
}

.overlap-badge {
  flex-shrink: 0;
  padding: 4px var(--space-2);
  border-radius: var(--radius-tag);
  font-family: var(--font-numeric);
  font-size: var(--text-caption);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.overlap-badge.is-overlap {
  background: var(--color-brand-soft);
  color: var(--color-brand);
}

.overlap-badge.is-sameBenchmark {
  background: var(--color-info-bg);
  color: var(--color-info);
}

.overlap-badge.is-sameDisplayGroup {
  background: var(--color-warning-bg);
  color: var(--color-warning);
}

.report-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border-bottom: 1px solid var(--color-border-subtle);
}

.report-list li:last-child {
  border-bottom: 0;
}

.report-link {
  flex-shrink: 0;
  color: var(--color-brand);
  font-size: var(--text-caption);
  font-weight: 600;
  text-decoration: none;
  padding: 6px 0;
}

.warnings,
.sub-warnings {
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-brand-soft);
  color: var(--color-brand);
  font-size: var(--text-caption);
}

.warnings-summary,
.sub-warnings summary {
  cursor: pointer;
  font-weight: 600;
}

.warning-line {
  margin: 6px 0 0;
  color: var(--color-text-secondary);
  line-height: 1.5;
}
</style>
