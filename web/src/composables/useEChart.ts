import { nextTick, onActivated, onBeforeUnmount, onMounted, ref, watch, type Ref, type WatchSource } from 'vue'
import type { ECharts } from 'echarts/core'
import type { EChartsOption } from 'echarts'
import { loadChartRuntime } from '../utils/chartRuntime'
import { resolvedTheme, themePreset } from '../utils/theme'
import { useReducedMotion } from './useReducedMotion'

export interface UseEChartOptions {
  watchSources?: WatchSource | WatchSource[]
  deep?: boolean
  resizeOnUpdate?: boolean
  deferUntilVisible?: boolean
  setOptionOpts?: { notMerge?: boolean; replaceMerge?: string | string[] }
  onInit?: (chart: ECharts) => void
}

export function useEChart(
  container: Readonly<Ref<HTMLElement | null>>,
  buildOption: () => EChartsOption,
  options: UseEChartOptions = {}
) {
  let chart: ECharts | null = null
  let disposed = false
  let resizeObserver: ResizeObserver | null = null
  let intersectionObserver: IntersectionObserver | null = null
  let cancelDeferredLoad: (() => void) | undefined
  const loading = ref(true)
  const failed = ref(false)
  const reducedMotion = useReducedMotion()

  function resize(): void {
    chart?.resize()
  }

  function render(): void {
    chart?.setOption(buildOption(), options.setOptionOpts ?? { notMerge: true })
  }

  function initialize(): void {
    if (disposed || chart) return
    failed.value = false
    loading.value = true

    void loadChartRuntime()
      .then((echarts) => {
        if (disposed || !container.value) {
          return
        }

        chart = echarts.init(container.value, undefined, { renderer: 'canvas' })
        render()
        options.onInit?.(chart)
      })
      .catch(() => {
        if (disposed) return
        chart?.dispose()
        chart = null
        failed.value = true
      })
      .finally(() => { if (!disposed) loading.value = false })
  }

  onMounted(() => {
    window.addEventListener('resize', resize)
    if (typeof ResizeObserver !== 'undefined' && container.value) {
      resizeObserver = new ResizeObserver(() => resize())
      resizeObserver.observe(container.value)
    }

    if (!options.deferUntilVisible || !container.value) {
      initialize()
    } else if (typeof IntersectionObserver !== 'undefined') {
      intersectionObserver = new IntersectionObserver((entries) => {
        if (disposed || !intersectionObserver || !entries.some(entry => entry.isIntersecting)) return
        intersectionObserver.disconnect()
        intersectionObserver = null
        initialize()
      })
      intersectionObserver.observe(container.value)
    } else if (typeof window.requestIdleCallback === 'function') {
      const id = window.requestIdleCallback(initialize, { timeout: 500 })
      cancelDeferredLoad = () => window.cancelIdleCallback(id)
    } else {
      const id = window.setTimeout(initialize, 0)
      cancelDeferredLoad = () => window.clearTimeout(id)
    }
  })

  onActivated(() => { void nextTick(resize) })

  const dataSources = Array.isArray(options.watchSources)
    ? options.watchSources
    : options.watchSources ? [options.watchSources] : []

  // Parent components can pass theme-dependent data as props. Wait for those props
  // before rendering so one theme change cannot draw once with the previous palette.
  watch([themePreset, resolvedTheme, reducedMotion, ...dataSources], () => {
    if (options.resizeOnUpdate) {
      resize()
    }
    render()
  }, { deep: options.deep, flush: 'post' })

  onBeforeUnmount(() => {
    disposed = true
    cancelDeferredLoad?.()
    intersectionObserver?.disconnect()
    intersectionObserver = null
    window.removeEventListener('resize', resize)
    resizeObserver?.disconnect()
    resizeObserver = null
    chart?.dispose()
    chart = null
  })

  function retry(): void {
    if (failed.value) initialize()
  }

  return { loading, failed, retry, render, resize }
}
