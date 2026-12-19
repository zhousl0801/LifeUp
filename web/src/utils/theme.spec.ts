import { beforeEach, expect, test, vi } from 'vitest'
import {
  activePreset,
  initializeTheme,
  resolvedTheme,
  setThemeMode,
  setThemePreset,
  syncStatusBarColor,
  themePreset,
  themePresetStorageKey,
  themeStorageKey,
  useTheme
} from './theme'
import { themePresets } from './themePresets'

let systemChangeHandler: ((event: { matches: boolean }) => void) | null = null
const media = {
  matches: false,
  media: '(prefers-color-scheme: dark)',
  onchange: null,
  addEventListener: (_type: string, handler: (event: { matches: boolean }) => void) => {
    systemChangeHandler = handler
  },
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn()
}

beforeEach(() => {
  localStorage.clear()
  media.matches = false
  vi.stubGlobal('matchMedia', vi.fn(() => media))
  document.documentElement.removeAttribute('data-color-scheme')
  document.documentElement.style.colorScheme = ''
  initializeTheme()
  setThemeMode('system')
})

test('defaults to the system theme and applies the resolved scheme', () => {
  expect(resolvedTheme.value).toBe('light')
  expect(document.documentElement.dataset.colorScheme).toBe('light')
  expect(document.documentElement.style.colorScheme).toBe('light')
})

test('an explicit dark choice overrides a light system and persists', () => {
  setThemeMode('dark')

  expect(resolvedTheme.value).toBe('dark')
  expect(document.documentElement.dataset.colorScheme).toBe('dark')
  expect(localStorage.getItem(themeStorageKey)).toBe('dark')
})

test('an explicit light choice overrides a dark system', () => {
  media.matches = true
  initializeTheme()

  expect(resolvedTheme.value).toBe('dark')

  setThemeMode('light')

  expect(resolvedTheme.value).toBe('light')
  expect(document.documentElement.dataset.colorScheme).toBe('light')
})

test('system mode follows device changes while an explicit choice ignores them', () => {
  media.matches = true
  systemChangeHandler?.({ matches: true })
  expect(resolvedTheme.value).toBe('dark')

  setThemeMode('light')
  systemChangeHandler?.({ matches: true })

  expect(resolvedTheme.value).toBe('light')
})

test('initialization reads a stored explicit choice', () => {
  localStorage.setItem(themeStorageKey, 'dark')

  initializeTheme()

  expect(resolvedTheme.value).toBe('dark')
  expect(document.documentElement.dataset.colorScheme).toBe('dark')
})

test('syncs theme-color with the opaque status bar scrim color', () => {
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  meta.content = '#FAFAFA'
  const scrim = document.createElement('div')
  scrim.className = 'status-bar-scrim'
  scrim.style.backgroundColor = 'rgb(255, 255, 255)'
  document.head.append(meta)
  document.body.append(scrim)

  syncStatusBarColor()
  expect(meta.content).toBe('rgb(255, 255, 255)')

  scrim.style.backgroundColor = 'transparent'
  syncStatusBarColor()
  expect(meta.content).toBe('rgb(255, 255, 255)')

  meta.remove()
  scrim.remove()
})

test('persists all six presets independently of appearance mode and applies page chrome', () => {
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  meta.media = '(prefers-color-scheme: light)'
  document.head.append(meta)
  try {
    setThemeMode('dark')
    for (const preset of Object.values(themePresets)) {
      document.documentElement.style.backgroundColor = 'white'
      setThemePreset(preset.id)

      expect(themePreset.value).toBe(preset.id)
      expect(activePreset.value).toBe(preset)
      expect(localStorage.getItem(themePresetStorageKey)).toBe(preset.id)
      expect(localStorage.getItem(themeStorageKey)).toBe('dark')
      expect(document.documentElement.dataset.theme).toBe(preset.id)
      expect(document.documentElement.dataset.colorScheme).toBe('dark')
      expect(document.documentElement.style.backgroundColor).toBe('')
      expect(meta.content).toBe(preset.pageBg.dark)
      expect(meta.hasAttribute('media')).toBe(false)
    }

    setThemeMode('light')
    expect(themePreset.value).toBe('linear')
    expect(meta.content).toBe(themePresets.linear.pageBg.light)
    initializeTheme()
    expect(useTheme().preset.value).toBe('linear')
  } finally {
    meta.remove()
  }
})

test('unknown stored presets fall back to Binance without changing the stored mode', () => {
  localStorage.setItem(themePresetStorageKey, 'constructor')
  localStorage.setItem(themeStorageKey, 'dark')
  initializeTheme()

  expect(themePreset.value).toBe('binance')
  expect(document.documentElement.dataset.theme).toBe('binance')
  expect(resolvedTheme.value).toBe('dark')
})

test('system appearance changes keep the chosen preset and update theme-color', () => {
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  document.head.append(meta)
  try {
    setThemePreset('wise')
    expect(meta.content).toBe(themePresets.wise.pageBg.light)
    systemChangeHandler?.({ matches: true })
    expect(document.documentElement.dataset.theme).toBe('wise')
    expect(meta.content).toBe(themePresets.wise.pageBg.dark)
  } finally {
    meta.remove()
  }
})
