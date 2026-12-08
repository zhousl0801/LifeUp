import { activePreset, resolvedTheme } from './theme'

export type ChartThemeVariant = 'default' | 'hero'

export function chartTheme(variant: ChartThemeVariant = 'default') {
  const theme = activePreset.value.chart[resolvedTheme.value]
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
