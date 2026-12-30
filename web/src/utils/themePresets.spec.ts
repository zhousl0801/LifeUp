/// <reference types="node" />
import { expect, test } from 'vitest'
import { readFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { chartTheme } from './chartTheme'
import { initializeTheme, setThemeMode, setThemePreset } from './theme'
import { themePresets } from './themePresets'

const testDirectory = dirname(fileURLToPath(import.meta.url))
const tokenCss = readFileSync(resolve(testDirectory, '../styles/color-tokens.css'), 'utf8')
const designTokenCss = readFileSync(resolve(testDirectory, '../../../docs/design/ui-color-tokens.css'), 'utf8')
const indexHtml = readFileSync(resolve(testDirectory, '../../index.html'), 'utf8')

const modes = ['light', 'dark'] as const
const presets = Object.values(themePresets)
const bootstrap = new Function('document', 'localStorage', 'window', indexHtml.match(/<script>([\s\S]+?)<\/script>/)![1]!)

function runBootstrap(stored: { mode?: string; preset?: string; failingKey?: string }, prefersDark: boolean) {
  const document = globalThis.document.implementation.createHTMLDocument()
  document.head.innerHTML = '<meta name="theme-color" content="#FAFAFA">'
  bootstrap(document, {
    getItem(key: string) {
      if (stored.failingKey === key) throw new Error('Storage unavailable')
      return key === 'lifeup.theme' ? stored.mode : stored.preset
    }
  }, { matchMedia: () => ({ matches: prefersDark }) })
  return {
    theme: document.documentElement.dataset.theme,
    scheme: document.documentElement.dataset.colorScheme,
    colorScheme: document.documentElement.style.colorScheme,
    background: document.documentElement.style.backgroundColor,
    meta: document.querySelector<HTMLMetaElement>('meta[name="theme-color"]')!.content
  }
}

function readBlock(selector: string) {
  const body = tokenCss.split(`${selector} {`)[1]?.split('}')[0] ?? ''
  return new Map([...body.matchAll(/(--color-[\w-]+):\s*([^;]+);/g)]
    .map(([, name, value]) => [name!, value!]))
}

function tokens(id: string, scheme: (typeof modes)[number]) {
  const preset = `[data-theme="${id}"]`
  return new Map([
    ...readBlock(':where(:root[data-theme])'),
    ...(scheme === 'dark' ? readBlock(':where(:root[data-theme][data-color-scheme="dark"])') : []),
    ...readBlock(preset),
    ...(scheme === 'dark' ? readBlock(`${preset}[data-color-scheme="dark"]`) : [])
  ])
}

function relativeLuminance(hex: string) {
  const channels = hex.slice(1).match(/../g)!.map((pair) => Number.parseInt(pair, 16) / 255)
    .map((channel) => channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4)
  return 0.2126 * channels[0]! + 0.7152 * channels[1]! + 0.0722 * channels[2]!
}

test('design and runtime color tokens match byte-for-byte', () => {
  expect(tokenCss).toBe(designTokenCss)
})

test.each(presets.flatMap((preset) => modes.map((scheme) => ({ id: preset.id, scheme, preset }))))(
  '$id $scheme keeps bootstrap, preview and CSS page colors consistent',
  ({ id, scheme, preset }) => {
    const palette = tokens(id, scheme)
    const color = palette.get('--color-bg-page')
    expect(color).toBe(preset.pageBg[scheme])
    expect(preset.swatches[scheme]).toEqual({
      page: color,
      surface: palette.get('--color-bg-surface'),
      button: palette.get('--color-btn-primary-bg'),
      brand: palette.get('--color-brand'),
      border: palette.get('--color-border-subtle')
    })
    expect(palette.get('--color-overlay')).toBe(scheme === 'dark' ? 'rgba(0, 0, 0, 0.62)' : 'rgba(0, 0, 0, 0.48)')
    expect(preset.chart[scheme]).toMatchObject({
      brand: palette.get('--color-hero-line'),
      gain: palette.get('--color-finance-gain'),
      loss: palette.get('--color-finance-loss'),
      text: palette.get('--color-text-secondary'),
      grid: palette.get('--color-border-subtle')
    })

    const expected = document.createElement('div')
    expected.style.backgroundColor = color!
    expect(runBootstrap({ mode: scheme, preset: id }, scheme === 'light')).toEqual({
      theme: id, scheme, colorScheme: scheme,
      background: expected.style.backgroundColor,
      meta: color
    })
  }
)

test('bootstrap independently recovers from a failed storage read and rejects unregistered preset keys', () => {
  expect(runBootstrap({ preset: 'wise', failingKey: 'lifeup.theme' }, true))
    .toMatchObject({ theme: 'wise', scheme: 'dark', meta: themePresets.wise.pageBg.dark })
  expect(runBootstrap({ mode: 'dark', failingKey: 'lifeup.themePreset' }, false))
    .toMatchObject({ theme: 'binance', scheme: 'dark', meta: themePresets.binance.pageBg.dark })
  expect(runBootstrap({ mode: 'invalid', preset: 'constructor' }, true))
    .toMatchObject({ theme: 'binance', scheme: 'dark', meta: themePresets.binance.pageBg.dark })
})

test.each(presets.filter(({ id }) => id !== 'binance').flatMap(({ id }) => modes.map((scheme) => ({ id, scheme }))))(
  '$id $scheme core text, brand and primary action meet AA contrast',
  ({ id, scheme }) => {
    const palette = tokens(id, scheme)
    for (const [foreground, background] of [
      ['text-primary', 'bg-page'], ['text-primary', 'bg-surface'],
      ['text-secondary', 'bg-page'], ['text-secondary', 'bg-surface'],
      ['brand', 'bg-surface'], ['brand', 'brand-soft'], ['btn-primary-fg', 'btn-primary-bg']
    ]) {
      const first = palette.get(`--color-${foreground}`)
      const second = palette.get(`--color-${background}`)
      expect(first).toMatch(/^#[0-9a-f]{6}$/i)
      expect(second).toMatch(/^#[0-9a-f]{6}$/i)
      const luminances = [relativeLuminance(first!), relativeLuminance(second!)]
      expect(
        (Math.max(...luminances) + 0.05) / (Math.min(...luminances) + 0.05),
        `${foreground} on ${background}`
      ).toBeGreaterThanOrEqual(4.5)
    }
  }
)

test('charts switch both palette axes and retain the hero axis and grid treatment', () => {
  try {
    setThemePreset('binance')
    setThemeMode('light')
    expect(chartTheme().brand).toBe('#F0B90B')
    setThemePreset('linear')
    expect(chartTheme()).toMatchObject({ brand: '#5E6AD2', gain: '#D9304E', loss: '#0F9460' })
    setThemeMode('dark')
    expect(chartTheme()).toMatchObject({ brand: '#8B96FF', gain: '#F64E66', loss: '#27B877' })
    expect(chartTheme('hero')).toEqual({ ...chartTheme(), axis: 'transparent', grid: 'transparent' })
  } finally {
    localStorage.clear()
    initializeTheme()
  }
})

test.each(modes)('binance %s small financial text and links retain contrast', scheme => {
  const palette = tokens('binance', scheme)
  for (const [ink, surface] of [['finance-gain-on-hero', 'bg-subtle'], ['finance-loss-on-hero', 'bg-subtle'], ['text-link', 'bg-surface']] as const) {
    const color = palette.get('--color-' + ink)!
    const resolved = color.replace(/var\((--color-[\w-]+)\)/, (_, token) => palette.get(token)!)
    const values = [resolved, palette.get('--color-' + surface)!].map(relativeLuminance)
    expect((Math.max(...values) + .05) / (Math.min(...values) + .05)).toBeGreaterThanOrEqual(4.5)
  }
})

test.each(presets.flatMap(({ id }) => modes.map((scheme) => ({ id, scheme }))))(
  '$id $scheme active navigation label token meets AA small-text contrast on surface',
  ({ id, scheme }) => {
    const palette = tokens(id, scheme)
    const resolveToken = (key: string): string => {
      let value = palette.get(key)!
      while (value.startsWith('var(')) {
        value = palette.get(value.slice(4, -1))!
      }
      return value
    }
    const fg = resolveToken('--color-text-link')
    const bg = resolveToken('--color-bg-surface')
    const luminances = [relativeLuminance(fg), relativeLuminance(bg)]
    expect((Math.max(...luminances) + 0.05) / (Math.min(...luminances) + 0.05)).toBeGreaterThanOrEqual(4.5)
  }
)
