import { computed, readonly, ref } from 'vue'
import { isThemePreset, themePresets, type ThemePreset } from './themePresets'

export type { ThemePreset } from './themePresets'

export type ThemeMode = 'system' | 'light' | 'dark'
export type ResolvedTheme = 'light' | 'dark'

export const themeStorageKey = 'lifeup.theme'
export const themePresetStorageKey = 'lifeup.themePreset'

const darkMediaQuery = '(prefers-color-scheme: dark)'
const mode = ref<ThemeMode>(readStoredMode())
const preset = ref<ThemePreset>(readStoredPreset())
export const themePreset = readonly(preset)
export const activePreset = computed(() => themePresets[preset.value])
const systemPrefersDark = ref(prefersDark())
export const resolvedTheme = computed<ResolvedTheme>(() =>
  mode.value === 'system' ? (systemPrefersDark.value ? 'dark' : 'light') : mode.value)

let mediaQuery: MediaQueryList | null = null
let listenerRegistered = false

function readPreference(key: string): string | null {
  try {
    return typeof window === 'undefined' ? null : window.localStorage.getItem(key)
  } catch {
    return null
  }
}

function readStoredMode(): ThemeMode {
  const stored = readPreference(themeStorageKey)
  return stored === 'light' || stored === 'dark' ? stored : 'system'
}

function readStoredPreset(): ThemePreset {
  const stored = readPreference(themePresetStorageKey)
  return isThemePreset(stored) ? stored : 'binance'
}

function savePreference(key: string, value: string): void {
  try {
    window.localStorage.setItem(key, value)
  } catch {
    // 浏览器存储不可用时仍应用本次选择。
  }
}

function prefersDark(): boolean {
  if (typeof window === 'undefined') {
    return false
  }

  return !!window.matchMedia?.(darkMediaQuery)?.matches
}

function applyTheme(): void {
  if (typeof document === 'undefined') {
    return
  }

  const resolved = resolvedTheme.value
  const root = document.documentElement
  root.dataset.theme = preset.value
  root.dataset.colorScheme = resolved
  root.style.colorScheme = resolved

  root.style.backgroundColor = ''
  setThemeColorMeta(activePreset.value.pageBg[resolved])
  syncStatusBarColor()
}

function setThemeColorMeta(color: string): void {
  document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]').forEach((meta) => {
    meta.removeAttribute('media')
    meta.setAttribute('content', color)
  })
}

/**
 * 让 theme-color 与顶部状态栏色条保持同色（首页 hero、记账页等色条颜色随页面变化）。
 * 色条不存在或未解析出颜色时保留 applyTheme 设置的默认值。
 */
export function syncStatusBarColor(): void {
  if (typeof document === 'undefined' || typeof window === 'undefined') {
    return
  }

  // 优先读取无过渡探针，确保色条处于 background-color 过渡中时仍立即同步最终目标色值。
  const target = document.querySelector<HTMLElement>('.status-bar-scrim-probe')
    ?? document.querySelector<HTMLElement>('.status-bar-scrim')
  if (!target) {
    return
  }

  const color = window.getComputedStyle(target).backgroundColor
  if (!color || color === 'transparent' || color === 'rgba(0, 0, 0, 0)') {
    return
  }

  setThemeColorMeta(color)
}

export function initializeTheme(): void {
  mode.value = readStoredMode()
  preset.value = readStoredPreset()

  if (typeof window !== 'undefined' && !listenerRegistered) {
    listenerRegistered = true
    mediaQuery = window.matchMedia?.(darkMediaQuery) ?? null
    systemPrefersDark.value = mediaQuery?.matches ?? false
    mediaQuery?.addEventListener?.('change', (event) => {
      systemPrefersDark.value = event.matches

      if (mode.value === 'system') {
        applyTheme()
      }
    })
  } else {
    systemPrefersDark.value = prefersDark()
  }

  applyTheme()
}

export function setThemeMode(next: ThemeMode): void {
  mode.value = next

  if (next === 'system') {
    systemPrefersDark.value = prefersDark()
  }

  savePreference(themeStorageKey, next)
  applyTheme()
}

export function setThemePreset(next: ThemePreset): void {
  preset.value = isThemePreset(next) ? next : 'binance'
  savePreference(themePresetStorageKey, preset.value)
  applyTheme()
}

export function useTheme() {
  return {
    mode: readonly(mode),
    preset: themePreset,
    activePreset,
    resolvedTheme,
    setThemeMode,
    setThemePreset
  }
}
