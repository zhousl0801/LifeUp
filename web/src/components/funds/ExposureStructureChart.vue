<script setup lang="ts">
import { computed, useTemplateRef } from 'vue'
import type { ECharts } from 'echarts/core'
import type { EChartsOption } from 'echarts'
import InlineRetry from '../InlineRetry.vue'
import { useAmountPrivacy } from '../../composables/useAmountPrivacy'
import { useEChart } from '../../composables/useEChart'
import { isReducedMotion } from '../../composables/useReducedMotion'
import { chartFontSize, chartTheme } from '../../utils/chartTheme'
import { formatMoney, MaskedMoney } from '../../utils/format'
import { escapeTooltipText, formatExposurePercent } from '../../utils/fundExposure'
import { activePreset, resolvedTheme } from '../../utils/theme'

export interface StructureSlice {
  key: string
  label: string
  amount: number
  percent: number
  meta?: string
  action?: 'filter' | 'detail'
}

const {
  slices,
  total,
  centerTitle,
  chartLabel,
  activeKey = null
} = defineProps<{
  slices: StructureSlice[]
  total: number
  centerTitle: string
  chartLabel: string
  activeKey?: string | null
}>()

const emit = defineEmits<{
  select: [key: string]
}>()

const { amountsMasked, maskMoney } = useAmountPrivacy()
const container = useTemplateRef<HTMLElement>('container')

const palette = computed(() => activePreset.value.categoryPalette[resolvedTheme.value].series)

const coloredSlices = computed(() =>
  slices.map((slice, index) => ({
    ...slice,
    color: palette.value[index % palette.value.length] ?? activePreset.value.categoryPalette[resolvedTheme.value].remainder
  }))
)

const activeSlice = computed(() =>
  activeKey ? coloredSlices.value.find((slice) => slice.key === activeKey) ?? null : null
)

const accessibleLabel = computed(() =>
  amountsMasked.value
    ? `${chartLabel}，共 ${coloredSlices.value.length} 项，金额已隐藏`
    : `${chartLabel}，共 ${coloredSlices.value.length} 项，合计 ${formatMoney(total)} 元`
)

function buildOption(): EChartsOption {
  const theme = chartTheme()
  const animate = !isReducedMotion()
  const masked = amountsMasked.value

  return {
    animation: animate,
    animationDuration: 220,
    animationEasing: 'cubicOut',
    tooltip: {
      trigger: 'item',
      confine: true,
      backgroundColor: theme.tooltipBg,
      borderColor: theme.axis,
      borderWidth: 1,
      textStyle: {
        color: theme.tooltipText,
        fontSize: chartFontSize(12)
      },
      formatter: (params: unknown) => {
        const entry = Array.isArray(params) ? params[0] : params
        const record = entry as { dataIndex?: number }
        const slice = typeof record.dataIndex === 'number' ? coloredSlices.value[record.dataIndex] : undefined
        if (!slice) {
          return ''
        }

        const amountText = masked ? MaskedMoney : `¥${formatMoney(slice.amount)}`
        return `${escapeTooltipText(slice.label)}<br/>${formatExposurePercent(slice.percent)} · ${amountText}`
      }
    },
    series: [
      {
        type: 'pie',
        radius: ['62%', '88%'],
        center: ['50%', '50%'],
        avoidLabelOverlap: false,
        startAngle: 90,
        padAngle: 2,
        itemStyle: {
          borderRadius: 4,
          borderColor: theme.tooltipBg,
          borderWidth: 1
        },
        label: { show: false },
        emphasis: {
          scale: true,
          scaleSize: 4
        },
        data: coloredSlices.value.map((slice) => ({
          name: slice.label,
          value: slice.amount,
          itemStyle: {
            color: slice.color,
            opacity: activeKey && slice.key !== activeKey ? 0.35 : 1
          }
        }))
      }
    ]
  }
}

function handleInit(chart: ECharts): void {
  chart.on('click', (params: { dataIndex?: number }) => {
    if (typeof params.dataIndex !== 'number') {
      return
    }

    const slice = coloredSlices.value[params.dataIndex]
    if (slice) {
      emit('select', slice.key)
    }
  })
}

const { failed, retry } = useEChart(container, buildOption, {
  watchSources: () => [coloredSlices.value, activeKey, amountsMasked.value],
  onInit: handleInit
})
</script>

<template>
  <div class="structure-donut">
    <InlineRetry v-if="failed" class="chart-retry" @retry="retry">图表加载失败</InlineRetry>
    <div v-show="!failed" class="donut-stage">
      <div
        ref="container"
        class="donut-canvas"
        role="img"
        :aria-label="accessibleLabel"
      />
      <div class="donut-center">
        <span class="center-title">{{ activeSlice ? activeSlice.label : centerTitle }}</span>
        <b class="center-value">
          {{ activeSlice ? formatExposurePercent(activeSlice.percent) : maskMoney(total) }}
        </b>
        <small v-if="activeSlice" class="center-meta">{{ maskMoney(activeSlice.amount) }}</small>
        <small v-else class="center-meta">{{ coloredSlices.length }} 个分类</small>
      </div>
    </div>

    <ul class="donut-legend">
      <li v-for="slice in coloredSlices" :key="slice.key">
        <button
          type="button"
          class="legend-item"
          :class="{ active: slice.action !== 'detail' && activeKey === slice.key }"
          :aria-pressed="slice.action !== 'detail' && activeKey !== undefined ? activeKey === slice.key : undefined"
          :aria-haspopup="slice.action === 'detail' ? 'dialog' : undefined"
          @click="emit('select', slice.key)"
        >
          <i class="legend-dot" :style="{ background: slice.color }" aria-hidden="true" />
          <span class="legend-copy">
            <span class="legend-name">{{ slice.label }}</span>
            <small v-if="slice.meta" class="legend-meta">{{ slice.meta }}</small>
          </span>
          <span class="legend-numbers">
            <span class="legend-percent">{{ formatExposurePercent(slice.percent) }}</span>
            <small class="legend-amount">{{ maskMoney(slice.amount) }}</small>
          </span>
        </button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.structure-donut {
  display: grid;
  grid-template-columns: 144px minmax(0, 1fr);
  align-items: center;
  gap: var(--space-3);
}

.donut-stage {
  position: relative;
  width: 144px;
  height: 144px;
}

.donut-canvas {
  width: 100%;
  height: 100%;
}

.donut-center {
  position: absolute;
  inset: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 20px 14px;
  pointer-events: none;
  text-align: center;
}

.center-title {
  max-width: 100%;
  overflow: hidden;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.center-value {
  max-width: 100%;
  overflow: hidden;
  margin-top: 2px;
  color: var(--color-text-primary);
  font-family: var(--font-numeric);
  font-size: var(--text-footnote);
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.center-meta {
  margin-top: 1px;
  color: var(--color-text-secondary);
  font-family: var(--font-numeric);
  font-size: var(--text-caption);
  font-variant-numeric: tabular-nums;
}

.donut-legend {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.legend-item {
  display: grid;
  grid-template-columns: 8px minmax(0, 1fr) auto;
  align-items: center;
  gap: var(--space-2);
  width: 100%;
  min-height: var(--touch-target);
  padding: 6px var(--space-2);
  border: 0;
  border-radius: var(--radius-control);
  background: transparent;
  color: var(--color-text-primary);
  text-align: left;
  cursor: pointer;
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.legend-item:hover,
.legend-item.active {
  background: var(--color-bg-subtle);
}

.legend-item.active .legend-name {
  color: var(--color-brand);
  font-weight: 600;
}

.legend-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
}

.legend-copy {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.legend-name {
  overflow: hidden;
  font-size: var(--text-footnote);
  font-weight: 500;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.legend-meta {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.legend-numbers {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
}

.legend-percent {
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.legend-amount {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

@media (max-width: 360px) {
  .structure-donut {
    grid-template-columns: 1fr;
    justify-items: center;
  }

  .donut-legend {
    width: 100%;
  }
}
</style>
