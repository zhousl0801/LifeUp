<script setup lang="ts">
import { computed } from 'vue'
import BottomSheet from '../BottomSheet.vue'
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
}>()

const { maskMoney } = useAmountPrivacy()

const sheetTitle = computed(() => {
  if (!detail) return ''
  switch (detail.kind) {
    case 'methodology':
      return '持仓穿透口径说明'
    case 'item':
      return detail.item.name
    case 'overlap':
      return '基金重合明细'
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
    case 'overlap': {
      const { pair } = detail
      if (pair.relation === 'sameDisplayGroup') {
        return '同属纳指 QQQ 组合展示分组（跟踪标的权重不同）'
      }
      if (pair.relation === 'sameBenchmark') {
        return '两只基金跟踪同一实际指数 · 100.00%'
      }
      return `精确权重交集 ${formatExposurePercent(pair.overlapPercent ?? 0)} · ${pair.sharedCount} 个共同标的`
    }
    case 'asset':
      return `占组合 ${formatExposurePercent(detail.bucket.percent)} · ${maskMoney(detail.bucket.amount)}`
    case 'industry': {
      const taxonomy = detail.bucket.taxonomy === 'csrc' ? '证监会行业' : 'GICS 行业'
      return `${taxonomy}（${detail.bucket.code}）· 占组合 ${formatExposurePercent(detail.bucket.percent)}`
    }
  }
})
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
          「完整持仓」采用最近可核验的半年报或年报全部股票，「最新重仓」仅计入最近披露的前十大股票。缺失数据、非股票资产与舍入差额计入未覆盖；0.00% 可能代表极小仓位。
        </p>
        <p class="detail-paragraph">
          大类资产配置来自天天基金资产配置页（股票与存托凭证合并为权益类；债券融资杠杆导致总占比超过 100% 时保留原值，不强行压缩）。行业配置来自 HYPZ 接口，按证监会字母码与海外 GICS 数字码分别展示，指数基金不参与行业统计。
        </p>
        <p class="detail-paragraph">
          两两重合度按基金实际披露净值占比计算精确交集，不重新归一化。纳指 100 与纳指科技市值加权同属 QQQ 展示分组，但实际跟踪标的权重不同，仅标注「同属纳指 QQQ 组」。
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

    <template v-else-if="detail?.kind === 'overlap'">
      <div class="overlap-pair-card">
        <div class="pair-fund">
          <strong class="row-title">{{ detail.pair.fundA.fund }}</strong>
          <small class="row-meta">
            {{ detail.pair.fundA.code }}
            <template v-if="detail.pair.fundA.benchmark"> · {{ detail.pair.fundA.benchmark }}</template>
            <template v-else-if="detail.pair.fundA.date"> · {{ detail.pair.fundA.date }} 截止</template>
          </small>
        </div>
        <div class="pair-fund">
          <strong class="row-title">{{ detail.pair.fundB.fund }}</strong>
          <small class="row-meta">
            {{ detail.pair.fundB.code }}
            <template v-if="detail.pair.fundB.benchmark"> · {{ detail.pair.fundB.benchmark }}</template>
            <template v-else-if="detail.pair.fundB.date"> · {{ detail.pair.fundB.date }} 截止</template>
          </small>
        </div>
      </div>

      <p v-if="detail.pair.relation === 'sameDisplayGroup'" class="detail-paragraph">
        两只基金在组合中合并展示于 QQQ 组，但各自跟踪指数成分与权重不同，因此不标为 100% 重合。
      </p>

      <ul v-else-if="detail.pair.sharedItems.length" class="detail-list">
        <li
          v-for="shared in detail.pair.sharedItems"
          :key="`${shared.kind}-${shared.key}`"
          class="detail-row"
        >
          <div class="row-copy">
            <strong class="row-title">{{ shared.name }}</strong>
            <small class="row-meta">
              {{ marketLabel(shared.market) }} · {{ shared.kind === 'index' ? '指数' : displayTicker(shared.key) }} ·
              {{ detail.pair.fundA.fund }} {{ formatExposurePercent(shared.percentA) }} / {{ detail.pair.fundB.fund }} {{ formatExposurePercent(shared.percentB) }}
            </small>
          </div>
          <div class="row-side">
            <strong class="row-value">{{ formatExposurePercent(shared.minPercent) }}</strong>
            <small class="row-meta">交集权重</small>
          </div>
        </li>
      </ul>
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

.overlap-pair-card {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.pair-fund {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.detail-list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.detail-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  min-height: var(--touch-target);
  padding: var(--space-2) 0;
  border-bottom: 1px solid var(--color-border-subtle);
}

.detail-list li:last-child {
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
