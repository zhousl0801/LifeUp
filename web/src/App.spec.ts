import { flushPromises, mount } from '@vue/test-utils'
import { ref } from 'vue'
import { afterEach, expect, test, vi } from 'vitest'
import App from './App.vue'
import { apiRequest } from './api/client'
import { commitRouteMotion, setVisibleSheetCount } from './utils/routeMotion'

vi.mock('./components/UpdateBanner.vue', () => ({
  default: { render: () => null }
}))

function mountApp(activeTab = ref<'home' | 'mine'>('home'), startHome = () => {}, attachTo?: HTMLElement) {
  const pages = {
    home: { name: 'HomeView', setup: () => { startHome() }, template: '<div data-test="page" />' },
    mine: { name: 'MineView', template: '<div data-test="mine" />' }
  }
  return mount(App, {
    attachTo,
    global: { stubs: { RouterView: {
      template: '<slot :Component="component" :route="{ name }" />',
      setup: () => ({
        get component() { return pages[activeTab.value] },
        get name() { return activeTab.value }
      })
    } } }
  })
}

afterEach(() => {
  commitRouteMotion({ name: undefined }, { name: undefined })
  setVisibleSheetCount(0)
  localStorage.clear()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('mounts the current page immediately without a startup overlay or global health check', () => {
  commitRouteMotion({ name: 'home' }, { name: undefined })
  const fetchMock = vi.fn()
  vi.stubGlobal('fetch', fetchMock)
  const setupHome = vi.fn()
  const app = mountApp(undefined, setupHome)
  try {
    expect(app.find('[data-test="page"]').exists()).toBe(true)
    expect(app.find('.service-startup').exists()).toBe(false)
    expect(app.get('.status-bar-scrim').attributes('data-surface')).toBe('home')
    expect(setupHome).toHaveBeenCalledTimes(1)
    expect(fetchMock).not.toHaveBeenCalled()
  } finally {
    app.unmount()
  }
})

test('keeps the current page visible without a global loading bar during a slow request', async () => {
  vi.useFakeTimers()
  let respond!: (response: Response) => void
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(resolve => { respond = resolve })))
  const app = mountApp()
  const request = apiRequest('/api/test/slow-read')
  try {
    await vi.advanceTimersByTimeAsync(500)

    expect(app.find('[data-test="page"]').exists()).toBe(true)
    expect(app.find('[role="progressbar"][aria-label="正在加载"]').exists()).toBe(false)
  } finally {
    respond(Response.json({}))
    await request
    app.unmount()
  }
})

test('retains the original tab instance across a tab switch', async () => {
  const tab = ref<'home' | 'mine'>('home')
  const setupHome = vi.fn()
  const app = mountApp(tab, setupHome)
  try {
    const home = app.get('[data-test="page"]').element
    tab.value = 'mine'
    await flushPromises()
    expect(app.find('[data-test="mine"]').exists()).toBe(true)
    tab.value = 'home'
    await flushPromises()
    expect(app.get('[data-test="page"]').element).toBe(home)
    expect(setupHome).toHaveBeenCalledTimes(1)
  } finally {
    app.unmount()
  }
})

test('syncs the scrim and theme-color on mount, route change and sheet toggle', async () => {
  commitRouteMotion({ name: 'home' }, { name: undefined })
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  meta.content = '#EDF0EB'
  const style = document.createElement('style')
  style.textContent = `
    [data-surface="home"] .status-bar-scrim-probe { background-color: rgb(10, 20, 30); }
    [data-surface="default"] .status-bar-scrim-probe { background-color: rgb(40, 50, 60); }
    [data-sheet-open="true"] .status-bar-scrim-probe { background-color: rgb(70, 80, 90); }
  `
  const host = document.createElement('div')
  document.head.append(meta, style)
  document.body.append(host)

  const app = mountApp(undefined, undefined, host)
  try {
    const scrim = app.get('.status-bar-scrim')
    expect(scrim.attributes('data-surface')).toBe('home')
    expect(meta.content).toBe('rgb(10, 20, 30)')

    commitRouteMotion({ name: 'mine' }, { name: 'home' })
    await flushPromises()
    expect(scrim.attributes('data-surface')).toBe('default')
    expect(meta.content).toBe('rgb(40, 50, 60)')

    setVisibleSheetCount(1)
    await flushPromises()
    expect(scrim.attributes('data-sheet-open')).toBe('true')
    expect(meta.content).toBe('rgb(70, 80, 90)')

    setVisibleSheetCount(0)
    await flushPromises()
    expect(scrim.attributes('data-sheet-open')).toBe('false')
    expect(meta.content).toBe('rgb(40, 50, 60)')
  } finally {
    app.unmount()
    host.remove()
    style.remove()
    meta.remove()
  }
})
