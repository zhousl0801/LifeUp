import { resolvedTheme } from './theme'

/**
 * ECharts 不能直接读取 CSS 变量，图表色集中在这里维护。
 * 浅色 / 深色图表的色值与 docs/design/ui-color-tokens.css 的语义值对应。
 */
const light = {
  brand: '#F0B90B',
  amber: '#BD740B',
  property: '#3197C5',
  propertyArea: 'rgba(49, 151, 197, 0.18)',
  gain: '#D9304E',
  loss: '#0A9E65',
  text: '#535D6A',
  axis: '#EAECEF',
  grid: '#EAECEF',
  pointer: '#707A8A',
  marker: '#535D6A',
  areaStrong: 'rgba(240, 185, 11, 0.16)',
  areaSoft: 'rgba(240, 185, 11, 0)',
  pointerShadow: 'rgba(0, 0, 0, 0.06)',
  tooltipBg: '#FFFFFF',
  tooltipText: '#181A20'
} as const

const dark = {
  brand: '#FCD535',
  amber: '#EEAD58',
  property: '#77C9F0',
  propertyArea: 'rgba(119, 201, 240, 0.18)',
  gain: '#F6465D',
  loss: '#0ECB81',
  text: '#929AA5',
  axis: '#2B3139',
  grid: '#2B3139',
  pointer: '#929AA5',
  marker: '#EAECEF',
  areaStrong: 'rgba(252, 213, 53, 0.15)',
  areaSoft: 'rgba(252, 213, 53, 0)',
  pointerShadow: 'rgba(0, 0, 0, 0.20)',
  tooltipBg: '#2B3139',
  tooltipText: '#EAECEF'
} as const

export type ChartThemeVariant = 'default' | 'hero'

export function chartTheme(variant: ChartThemeVariant = 'default') {
  const theme = resolvedTheme.value === 'dark' ? dark : light
  return variant === 'hero' ? { ...theme, axis: 'transparent', grid: 'transparent' } : theme
}

/** 跟随浏览器根字号缩放图表文字，接近 Dynamic Type 的效果。 */
export function chartFontSize(px = 12): number {
  if (typeof window === 'undefined') {
    return px
  }

  const root = Number.parseFloat(getComputedStyle(document.documentElement).fontSize)
  return root > 0 ? Math.round(px * root / 16) : px
}
