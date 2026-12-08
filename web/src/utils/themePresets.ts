interface SchemeColors {
  page: string
  surface: string
  button: string
  brand: string
  line: string
  gain: string
  loss: string
  text: string
  border: string
  muted: string
  foreground: string
}

const chartAccents = {
  light: {
    amber: '#BD740B', property: '#3197C5', rose: '#D4536B', violet: '#8274C5', teal: '#528D9B',
    pointerShadow: 'rgba(0, 0, 0, 0.06)', areaOpacity: 0.16
  },
  dark: {
    amber: '#EEAD58', property: '#77C9F0', rose: '#F28F9F', violet: '#BEA9E5', teal: '#73B5C1',
    pointerShadow: 'rgba(0, 0, 0, 0.20)', areaOpacity: 0.15
  }
}

type Scheme = keyof typeof chartAccents

function rgba(hex: string, alpha: number): string {
  const rgb = Number.parseInt(hex.slice(1), 16)
  return `rgba(${rgb >> 16}, ${(rgb >> 8) & 255}, ${rgb & 255}, ${alpha})`
}

function buildChart(colors: SchemeColors, scheme: Scheme) {
  const { amber, property, areaOpacity, pointerShadow } = chartAccents[scheme]
  return {
    brand: colors.line,
    amber,
    property,
    propertyArea: rgba(property, 0.18),
    gain: colors.gain,
    loss: colors.loss,
    text: colors.text,
    axis: colors.border,
    grid: colors.border,
    pointer: colors.muted,
    marker: colors.text,
    areaStrong: rgba(colors.line, areaOpacity),
    areaSoft: rgba(colors.line, 0),
    pointerShadow,
    tooltipBg: colors.surface,
    tooltipText: colors.foreground
  }
}

function buildCategoryPalette(colors: SchemeColors, scheme: Scheme) {
  const { amber, property, rose, violet, teal } = chartAccents[scheme]
  return {
    series: [colors.brand, property, colors.loss, amber, rose, violet, teal, colors.muted],
    remainder: colors.muted
  }
}

function buildSwatches({ page, surface, button, brand, border }: SchemeColors) {
  return { page, surface, button, brand, border }
}

function definePreset<Id extends string>(
  info: { id: Id; label: string; englishLabel: string; tag: string; description: string },
  light: SchemeColors,
  dark: SchemeColors
) {
  return {
    ...info,
    pageBg: { light: light.page, dark: dark.page },
    swatches: { light: buildSwatches(light), dark: buildSwatches(dark) },
    chart: { light: buildChart(light, 'light'), dark: buildChart(dark, 'dark') },
    categoryPalette: { light: buildCategoryPalette(light, 'light'), dark: buildCategoryPalette(dark, 'dark') }
  }
}

const binance = definePreset(
  { id: 'binance', label: '币安金', englishLabel: 'Binance', tag: '利落金融', description: '以金色突出重点，搭配克制的灰阶。' },
  {
    page: '#FAFAFA', surface: '#FFFFFF', button: '#FCD535', brand: '#B78500',
    line: '#F0B90B', gain: '#D9304E', loss: '#0A9E65',
    text: '#535D6A', border: '#EAECEF', muted: '#707A8A', foreground: '#181A20'
  },
  {
    page: '#0B0E11', surface: '#1E2329', button: '#FCD535', brand: '#FCD535',
    line: '#FCD535', gain: '#F6465D', loss: '#0ECB81',
    text: '#929AA5', border: '#2B3139', muted: '#707A8A', foreground: '#EAECEF'
  }
)
const binanceCategories = {
  series: ['#D9A507', '#3197C5', '#0A9E65', '#BD740B', '#D4536B', '#8274C5', '#528D9B', '#707A8A'],
  remainder: '#707A8A'
}

/** One registry for the settings picker, runtime page color and canvas palettes. */
export const themePresets = {
  binance: {
    ...binance,
    chart: {
      light: binance.chart.light,
      dark: { ...binance.chart.dark, pointer: '#929AA5', marker: '#EAECEF', tooltipBg: '#2B3139' }
    },
    categoryPalette: { light: binanceCategories, dark: binanceCategories }
  },
  claude: definePreset(
    { id: 'claude', label: '暖纸陶土', englishLabel: 'Claude', tag: '人文纸感', description: '暖白纸面搭配柔和的陶土色。' },
    {
      page: '#F5F0E8', surface: '#FAF9F5', button: '#B2583C', brand: '#A14F35',
      line: '#CC785C', gain: '#C63A48', loss: '#1B8258',
      text: '#57554F', border: '#E4DCD1', muted: '#76736B', foreground: '#141413'
    },
    {
      page: '#181715', surface: '#23211E', button: '#D98468', brand: '#E08E72',
      line: '#E08E72', gain: '#F06A76', loss: '#38B884',
      text: '#B0ACA4', border: '#33302B', muted: '#858178', foreground: '#FAF9F5'
    }
  ),
  apple: definePreset(
    { id: 'apple', label: '苹果极简', englishLabel: 'Apple', tag: '经典原生', description: '以中性背景衬托清晰的蓝色操作。' },
    {
      page: '#F5F5F7', surface: '#FFFFFF', button: '#0071E3', brand: '#0066CC',
      line: '#0071E3', gain: '#D9304E', loss: '#0A9E65',
      text: '#58585E', border: '#E5E5EA', muted: '#76767C', foreground: '#1D1D1F'
    },
    {
      page: '#000000', surface: '#1C1C1E', button: '#0071E3', brand: '#47A3FF',
      line: '#2997FF', gain: '#FF455F', loss: '#30D158',
      text: '#A1A1A6', border: '#2C2C2E', muted: '#7C7C82', foreground: '#F5F5F7'
    }
  ),
  ysl: definePreset(
    { id: 'ysl', label: '高定方角', englishLabel: 'Saint Laurent', tag: '黑白方角', description: '以高对比黑白和直角组织界面。' },
    {
      page: '#F8F7F5', surface: '#FFFFFF', button: '#000000', brand: '#000000',
      line: '#111111', gain: '#C42B3B', loss: '#117E55',
      text: '#595755', border: '#DDDAD5', muted: '#74726F', foreground: '#000000'
    },
    {
      page: '#000000', surface: '#141414', button: '#FFFFFF', brand: '#FFFFFF',
      line: '#F2F2F2', gain: '#F25566', loss: '#2BC48A',
      text: '#A3A19E', border: '#2A2A2A', muted: '#7D7B78', foreground: '#FFFFFF'
    }
  ),
  wise: definePreset(
    { id: 'wise', label: '北欧青柠', englishLabel: 'Wise', tag: '清新金融', description: '以青柠色强调操作，深绿用于品牌文字。' },
    {
      page: '#EDF0EB', surface: '#FFFFFF', button: '#9FE870', brand: '#163300',
      line: '#1D6B36', gain: '#D03238', loss: '#0D8A6A',
      text: '#454745', border: '#DCE1D8', muted: '#666A65', foreground: '#0E0F0C'
    },
    {
      page: '#0D120C', surface: '#161E14', button: '#9FE870', brand: '#9FE870',
      line: '#9FE870', gain: '#F25C66', loss: '#2AD1A3',
      text: '#9FA99B', border: '#293726', muted: '#768072', foreground: '#F0F3EE'
    }
  ),
  linear: definePreset(
    { id: 'linear', label: '线性曜石', englishLabel: 'Linear', tag: '精密极客', description: '在冷中性底色上使用薰衣草紫。' },
    {
      page: '#F7F8F9', surface: '#FFFFFF', button: '#525EC8', brand: '#525EC8',
      line: '#5E6AD2', gain: '#D9304E', loss: '#0F9460',
      text: '#525760', border: '#E3E5E8', muted: '#70757F', foreground: '#111214'
    },
    {
      page: '#08090A', surface: '#121316', button: '#5E6AD2', brand: '#8B96FF',
      line: '#8B96FF', gain: '#F64E66', loss: '#27B877',
      text: '#959AA4', border: '#23252A', muted: '#6D717A', foreground: '#F7F8F8'
    }
  )
}

export type ThemePreset = keyof typeof themePresets

export function isThemePreset(value: string | null): value is ThemePreset {
  return value !== null && Object.hasOwn(themePresets, value)
}
