<script setup lang="ts">
import { computed } from 'vue'
import BottomSheet from '../BottomSheet.vue'
import type { ExposureItem } from '../../api/funds'
import { useAmountPrivacy } from '../../composables/useAmountPrivacy'
import {
  displayTicker,
  formatExposurePercent,
  formatExposureRatio,
  marketLabel,
  type ExposureDetail
} from '../../utils/fundExposure'

const { detail } = defineProps<{
  detail: ExposureDetail | null
}>()

const emit = defineEmits<{
  close: []
  selectItem: [item: ExposureItem]
}>()

const { maskMoney } = useAmountPrivacy()

const sheetTitle = computed(() => {
  if (!detail) return ''
  switch (detail.kind) {
    case 'methodology':
      return '持仓穿透口径说明'
    case 'item':
      return detail.item.name
    case 'market':
      return marketLabel(detail.market)
    case 'asset':
      return detail.bucket.label
    case 'industry':
      return detail.bucket.name
  }
})

const sheetSubtitle = computed(() => {
  if (!detail) return undefined
  switch (detail.kind) {
    case 'methodology':
      return '数据来源与统计边界'
    case 'item': {
      const code = detail.item.kind === 'index' ? '指数' : displayTicker(detail.item.key)
      return `${marketLabel(detail.item.market)} · ${code} · 占组合 ${formatExposureRatio(detail.item.amount, detail.total)}`
    }
    case 'market':
      return `${detail.items.length} 个标的 · 占组合 ${formatExposurePercent(detail.percent)} · ${maskMoney(detail.amount)}`
    case 'asset':
      return `占组合 ${formatExposurePercent(detail.bucket.percent)} · ${maskMoney(detail.bucket.amount)}`
    case 'industry': {
      const taxonomy = detail.bucket.taxonomy === 'csrc' ? '证监会行业' : 'GICS 行业'
      return `${taxonomy}（${detail.bucket.code}）· 占组合 ${formatExposurePercent(detail.bucket.percent)}`
    }
  }
})

function sourceSummary(item: ExposureItem): string {
  const fundNames = item.sources.map((source) => source.fund).join('、')
  return `${item.sources.length} 只基金：${fundNames}`
}
</script>

<template>
  <BottomSheet
    :open="detail !== null"
    :title="sheetTitle"
    :subtitle="sheetSubtitle"
    close-icon
    @close="emit('close')"
  >
    <template v-if="detail?.kind === 'methodology'">
      <div class="detail-notes">
        <p class="detail-paragraph">
          按当前持仓市值估算底层敞口，指数基金全额归入跟踪指数，不拆分指数成分股；基金与股票账户独立展示，不合并统计。
        </p>
        <p class="detail-paragraph">
          仅采用最近可核验的半年报或年报「完整持仓」全部股票披露；缺失数据、非股票资产与舍入差额计入未覆盖；0.00% 可能代表极小仓位。
        </p>
        <p class="detail-paragraph">
          市场地域优先采信定期报告原文中的上市市场字段；点击环图或图例中的「海外其他」「暂未识别」可直接查看该分类下的全部标的与来源基金。
        </p>
        <p class="detail-paragraph">
          大类资产配置来自天天基金资产配置页（股票与存托凭证合并为权益类；债券融资杠杆导致总占比超过 100% 时保留原值，不强行压缩）。行业配置来自 HYPZ 接口，按证监会字母码与海外 GICS 数字码分别展示，指数基金不参与行业统计。
        </p>
        <p class="detail-paragraph">
          数据来源：天天基金及基金定期报告。隐私模式下隐藏金额，保留百分比、数量与分布结构。
        </p>
      </div>
    </template>

    <template v-else-if="detail?.kind === 'item'">
      <div class="detail-summary">
        <span class="summary-label">穿透估算金额</span>
        <strong class="summary-value">{{ maskMoney(detail.item.amount) }}</strong>
      </div>
      <ul class="detail-list">
        <li v-for="source in detail.item.sources" :key="source.code" class="detail-row">
          <div class="row-copy">
            <strong class="row-title">{{ source.fund }}</strong>
            <small class="row-meta">
              {{ source.code }} ·
              {{ source.date ? `${source.date} 截止 · 基金内 ${source.percent}%` : (source.benchmark || '按跟踪指数归类') }}
            </small>
          </div>
          <strong class="row-value">{{ maskMoney(source.amount) }}</strong>
        </li>
      </ul>
    </template>

    <template v-else-if="detail?.kind === 'market'">
      <div class="detail-summary">
        <span class="summary-label">{{ marketLabel(detail.market) }}合计敞口</span>
        <strong class="summary-value">{{ maskMoney(detail.amount) }}</strong>
      </div>
      <ul v-if="detail.items.length" class="detail-list">
        <li
          v-for="item in detail.items"
          :key="`${item.kind}-${item.key}`"
          class="detail-list-item"
        >
          <button
            type="button"
            class="detail-row-button"
            @click="emit('selectItem', item)"
          >
            <span class="row-copy">
              <strong class="row-title">{{ item.name }}</strong>
              <small class="row-meta">
                {{ item.kind === 'index' ? '指数' : displayTicker(item.key) }} · {{ sourceSummary(item) }}
              </small>
            </span>
            <span class="row-side">
              <strong class="row-value">{{ formatExposureRatio(item.amount, detail.total) }}</strong>
              <small class="row-meta">{{ maskMoney(item.amount) }}</small>
            </span>
          </button>
        </li>
      </ul>
      <p v-else class="detail-paragraph">当前分类下暂无底层标的。</p>
    </template>

    <template v-else-if="detail?.kind === 'asset'">
      <ul class="detail-list">
        <li
          v-for="(contributor, idx) in detail.bucket.contributors"
          :key="`${contributor.code}-${contributor.fund}-${contributor.date ?? 'idx'}-${idx}`"
          class="detail-row"
        >
          <div class="row-copy">
            <strong class="row-title">{{ contributor.fund }}</strong>
            <small class="row-meta">
              {{ contributor.code }}
              <template v-if="contributor.date"> · {{ contributor.date }} 截止</template>
              · 基金内 {{ formatExposurePercent(contributor.percent) }}
            </small>
          </div>
          <strong class="row-value">{{ maskMoney(contributor.amount) }}</strong>
        </li>
      </ul>
    </template>

    <template v-else-if="detail?.kind === 'industry'">
      <div class="detail-summary">
        <span class="summary-label">行业合计敞口</span>
        <strong class="summary-value">{{ maskMoney(detail.bucket.amount) }}</strong>
      </div>
      <ul class="detail-list">
        <li v-for="contributor in detail.bucket.contributors" :key="`${contributor.code}-${contributor.date ?? 'na'}`" class="detail-row">
          <div class="row-copy">
            <strong class="row-title">{{ contributor.fund }}</strong>
            <small class="row-meta">
              {{ contributor.code }}
              <template v-if="contributor.date"> · {{ contributor.date }} 截止</template>
              · 占基金净值 {{ formatExposurePercent(contributor.percent) }}
            </small>
          </div>
          <strong class="row-value">{{ maskMoney(contributor.amount) }}</strong>
        </li>
      </ul>
    </template>
  </BottomSheet>
</template>

<style scoped>
.detail-notes {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.detail-paragraph {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-relaxed);
}

.detail-summary {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  padding: var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.summary-label {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.summary-value {
  color: var(--color-text-primary);
  font-family: var(--font-numeric);
  font-size: var(--text-headline);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
}

.detail-list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.detail-row,
.detail-row-button {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border-bottom: 1px solid var(--color-border-subtle);
}

.detail-row-button {
  width: 100%;
  border-top: 0;
  border-right: 0;
  border-left: 0;
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
}

.detail-row-button:hover {
  background: var(--color-bg-subtle);
}

.detail-list li:last-child,
.detail-list li:last-child .detail-row-button {
  border-bottom: 0;
}

.row-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.row-title {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.row-meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: 1.45;
  overflow-wrap: anywhere;
}

.row-side {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  flex-shrink: 0;
}

.row-value {
  flex-shrink: 0;
  color: var(--color-text-primary);
  font-family: var(--font-numeric);
  font-size: var(--text-footnote);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}
</style>
