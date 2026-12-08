import { flushPromises, mount } from '@vue/test-utils'
import { ref } from 'vue'
import { afterEach, expect, test, vi } from 'vitest'
import App from './App.vue'
import { apiRequest } from './api/client'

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
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('mounts the page and starts its data request before the health check resolves', async () => {
  let resolveHealth!: (response: Response) => void
  const fetchMock = vi.fn((url: string, _init: RequestInit) => url.endsWith('/api/health')
    ? new Promise<Response>(resolve => { resolveHealth = resolve })
    : Promise.resolve(Response.json({})))
  vi.stubGlobal('fetch', fetchMock)
  const app = mountApp(undefined, () => { void apiRequest('/api/test/first-render') })

  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.text()).not.toContain('正在连接服务')
  expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/test\/first-render$/), expect.anything())
  resolveHealth(healthyResponse())
  await flushPromises()

  expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/health$/), expect.objectContaining({
    cache: 'no-store'
  }))
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.text()).not.toContain('正在连接服务')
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
  vi.useFakeTimers()
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 503 }))
    .mockResolvedValueOnce(new Response('<html>Starting</html>'))
    .mockImplementation(async () => healthyResponse())
  vi.stubGlobal('fetch', fetchMock)
  const app = mountApp()

  await vi.advanceTimersByTimeAsync(650)
  expect(app.get('[role="status"]').text()).toContain('正在连接服务')
  expect(app.get('[role="status"] .loading-orbit').attributes('aria-hidden')).toBe('true')
  expect(app.find('[data-test="page"]').exists()).toBe(true)

  await vi.advanceTimersByTimeAsync(4_000)
  expect(app.find('[data-test="page"]').exists()).toBe(true)

  await vi.advanceTimersByTimeAsync(4_000)
  expect(app.find('[data-test="page"]').exists()).toBe(true)
  expect(app.text()).not.toContain('正在连接服务')
  app.unmount()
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
