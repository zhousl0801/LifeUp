import { useStartup } from './composables/useStartup'
import { flushPromises, mount } from '@vue/test-utils'
import { ref } from 'vue'
import { afterEach, expect, test, vi } from 'vitest'
import App from './App.vue'
import { apiRequest } from './api/client'
import ServiceStartup from './components/ServiceStartup.vue'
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

function healthyResponse() {
  return Response.json({ status: 'ok', time: '2026-11-20T00:00:00Z' })
}

afterEach(() => {
  commitRouteMotion({ name: undefined }, { name: undefined })
  setVisibleSheetCount(0)
  localStorage.clear()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('starts the page request behind a silent overlay and reveals the same page on a fast health check', async () => {
  fakeStartupClock()
  commitRouteMotion({ name: 'home' }, { name: undefined })
  let resolveHealth!: (response: Response) => void
  const fetchMock = vi.fn((url: string, _init: RequestInit) => url.endsWith('/api/health')
    ? new Promise<Response>(resolve => { resolveHealth = resolve })
    : Promise.resolve(Response.json({})))
  vi.stubGlobal('fetch', fetchMock)
  const startHome = vi.fn(() => { void apiRequest('/api/test/first-render') })
  const app = mountApp(undefined, startHome)

  expect(app.get('.service-startup').attributes('aria-hidden')).toBe('true')
  await vi.advanceTimersByTimeAsync(179)
  expect(app.get('.service-startup').text()).toBe('')
  expect(app.find('.service-startup svg').exists()).toBe(false)
  expect(app.get('.status-bar-scrim').attributes('data-surface')).toBe('default')
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.text()).not.toContain('正在连接服务')
  expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/test\/first-render$/), expect.anything())
  resolveHealth(healthyResponse())
  await vi.advanceTimersByTimeAsync(0)

  expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/health$/), expect.objectContaining({
    cache: 'no-store'
  }))
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.findComponent(ServiceStartup).exists()).toBe(false)
  expect(startHome).toHaveBeenCalledTimes(1)
  expect(app.get('.status-bar-scrim').attributes('data-surface')).toBe('home')
  app.unmount()
})

test('keeps the current page visible without a global loading bar during a slow request', async () => {
  vi.useFakeTimers()
  let respond!: (response: Response) => void
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockImplementationOnce(() => new Promise<Response>(resolve => { respond = resolve })))
  const app = mountApp()
  await vi.advanceTimersByTimeAsync(0)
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

test('shows the startup fallback after temporary failures and recovers automatically', async () => {
  fakeStartupClock()
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 503 }))
    .mockResolvedValueOnce(new Response('<html>Starting</html>'))
    .mockImplementation(async () => healthyResponse())
  vi.stubGlobal('fetch', fetchMock)
  const app = mountApp()

  await vi.advanceTimersByTimeAsync(180)
  expect(app.get('[role="status"]').text()).toContain('正在连接服务')
  expect(app.get('[role="status"] svg').attributes('aria-hidden')).toBe('true')
  expect(app.get('[role="status"]').text()).toContain('连接后会自动进入')
  expect(app.text()).not.toContain('次尝试')
  expect(app.find('[data-test="page"]').exists()).toBe(true)

  await vi.advanceTimersByTimeAsync(4_000)
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.get('.startup-detail').text()).toBe('第 2 次尝试 · 连接后会自动进入')

  await vi.advanceTimersByTimeAsync(4_000)
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.text()).not.toContain('正在连接服务')
  app.unmount()
})

function fakeStartupClock() {
  vi.useFakeTimers({
    toFake: ['setTimeout', 'clearTimeout', 'requestAnimationFrame', 'cancelAnimationFrame', 'performance']
  })
}

test('shows a cold startup at 180ms despite a cached snapshot and remounts before settling', async () => {
  fakeStartupClock()
  localStorage.setItem(`lifeup.api.cache.v1:${import.meta.env.VITE_API_BASE_URL ?? ''}/api/ledger`, JSON.stringify({
    at: Date.now() - 60_000,
    data: {}
  }))
  commitRouteMotion({ name: 'home' }, { name: undefined })
  let respond!: (response: Response) => void
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(resolve => { respond = resolve })))
  const startHome = vi.fn()
  const host = document.createElement('div')
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  const style = document.createElement('style')
  style.textContent = `
    [data-surface="home"] .status-bar-scrim-probe { background-color: rgb(10, 20, 30); }
    [data-surface="default"] .status-bar-scrim-probe { background-color: rgb(40, 50, 60); }
  `
  document.body.append(host)
  document.head.append(meta, style)
  const app = mountApp(undefined, startHome, host)
  const scrim = app.get('.status-bar-scrim')
  try {
    await vi.advanceTimersByTimeAsync(179)
    const overlay = app.get('.service-startup')
    expect(overlay.attributes('aria-hidden')).toBe('true')
    expect(overlay.text()).toBe('')
    expect(overlay.find('svg').exists()).toBe(false)
    expect(scrim.classes()).toContain('status-bar-scrim-startup')
    expect(scrim.attributes('data-surface')).toBe('default')
    expect(meta.content).toBe('rgb(40, 50, 60)')
    expect(startHome).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(overlay.attributes('aria-hidden')).toBeUndefined()
    expect(overlay.get('svg').attributes('viewBox')).toBe('0 0 240 88')
    expect(app.get('h1').text()).toBe('正在连接服务')
    expect(scrim.attributes('data-surface')).toBe('default')
    expect(meta.content).toBe('rgb(40, 50, 60)')

    setVisibleSheetCount(1)
    await vi.advanceTimersByTimeAsync(0)
    expect(scrim.attributes('data-sheet-open')).toBe('false')

    respond(healthyResponse())
    await vi.advanceTimersByTimeAsync(0)
    expect(startHome).toHaveBeenCalledTimes(2)
    expect(app.get('h1').text()).toBe('已连接')
    await vi.advanceTimersByTimeAsync(610)
    expect(overlay.classes()).toContain('startup-exiting')
    expect(scrim.attributes('data-surface')).toBe('default')
    expect(app.findComponent(ServiceStartup).exists()).toBe(true)
    await vi.advanceTimersByTimeAsync(30)
    expect(app.findComponent(ServiceStartup).exists()).toBe(false)
    expect(scrim.classes()).not.toContain('status-bar-scrim-startup')
    expect(scrim.attributes('data-surface')).toBe('home')
    expect(scrim.attributes('data-sheet-open')).toBe('true')
    expect(meta.content).toBe('rgb(10, 20, 30)')
  } finally {
    app.unmount()
    host.remove()
    style.remove()
    meta.remove()
  }
})

test('stops automatic checks at the deadline and can reconnect manually', async () => {
  vi.useFakeTimers()
  const fetchMock = vi.fn((_url: string, init: RequestInit) => new Promise<Response>((_resolve, reject) => {
    init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')), { once: true })
  }))
  vi.stubGlobal('fetch', fetchMock)
  const app = mountApp()

  await vi.advanceTimersByTimeAsync(120_000)
  expect(app.get('button').text()).toBe('重新连接')
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(fetchMock.mock.lastCall?.[1].signal?.aborted).toBe(true)
  const attempts = fetchMock.mock.calls.length
  await vi.advanceTimersByTimeAsync(8_000)
  expect(fetchMock).toHaveBeenCalledTimes(attempts)

  fetchMock.mockImplementation(async () => healthyResponse())
  await app.get('button').trigger('click')
  await vi.advanceTimersByTimeAsync(0)
  expect(app.get('h1').text()).toBe('已连接')
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  app.unmount()
})

test('retains the original tab instance across a tab switch', async () => {
  vi.stubGlobal('fetch', vi.fn().mockImplementation(async () => healthyResponse()))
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

test('updates theme-color from the status bar probe as soon as the app mounts', () => {
  vi.stubGlobal('fetch', vi.fn().mockImplementation(async () => healthyResponse()))
  const meta = document.createElement('meta')
  meta.name = 'theme-color'
  meta.content = '#EDF0EB'
  const style = document.createElement('style')
  style.textContent = '.status-bar-scrim-probe { background-color: rgb(255, 255, 255); }'
  const host = document.createElement('div')
  document.head.append(meta, style)
  document.body.append(host)

  const app = mountApp(undefined, undefined, host)
  try {
    expect(meta.content).toBe('rgb(255, 255, 255)')
  } finally {
    app.unmount()
    host.remove()
    style.remove()
    meta.remove()
  }
})

test('waits for the first page read but lets quotes finish after startup', async () => {
  fakeStartupClock()
  let finishRead!: () => void
  let finishQuotes!: (response: Response) => void
  const read = new Promise<void>(resolve => { finishRead = resolve })
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(healthyResponse())
    .mockImplementationOnce(() => new Promise<Response>(resolve => { finishQuotes = resolve })))
  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(read).then(start => { pending = start() })
  })
  try {
    await vi.advanceTimersByTimeAsync(100)
    expect(app.find('.service-startup').exists()).toBe(true)
    finishRead()
    await vi.advanceTimersByTimeAsync(0)
    expect(app.find('.service-startup').exists()).toBe(false)
    finishQuotes(Response.json({ updated: 1 }))
    expect(await pending).toEqual({ updated: 1 })
  } finally {
    app.unmount()
  }
})
