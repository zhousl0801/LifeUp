import { useStartup } from './composables/useStartup'
import {
  QuoteRefreshFollowUpError,
  refreshAutomaticQuotesWithFollowUp,
  resetQuoteRefreshVersionTracking
} from './composables/quoteRefresh'
import { quoteRefreshHasStatusChanges } from './utils/quoteRefresh'
import { flushPromises, mount } from '@vue/test-utils'
import { ref } from 'vue'
import { afterEach, expect, test, vi } from 'vitest'
import App from './App.vue'
import { apiRequest, clearReadCache, readCachedSnapshot, readOnlyRequest } from './api/client'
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
  clearReadCache()
  resetQuoteRefreshVersionTracking()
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
  const fetchMock = vi.fn().mockResolvedValueOnce(healthyResponse())
    .mockImplementationOnce(() => new Promise<Response>(resolve => { finishQuotes = resolve }))
  vi.stubGlobal('fetch', fetchMock)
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
    expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/ledger\/quotes\/refresh$/), expect.objectContaining({
      body: JSON.stringify({ scope: 'all', mode: 'automatic' })
    }))
    finishQuotes(Response.json({ updated: 1 }))
    expect(await pending).toEqual({ updated: 1 })
  } finally {
    app.unmount()
  }
})

test('adopts a completed background refresh without clearing unchanged overview cache', async () => {
  fakeStartupClock()
  const path = '/api/ledger'
  const snapshot = { asOfDate: '2026-12-24', totalAssets: 1200 }
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json(snapshot)))
  await readOnlyRequest(path)

  const lastRun = { scope: 'all', updated: 0, confirmedBuys: 0, businessChanged: false }
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ isRunning: false, lastRun }))
  vi.stubGlobal('fetch', fetchMock)
  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(Promise.resolve()).then(start => { pending = start() })
  })
  try {
    await vi.advanceTimersByTimeAsync(100)
    expect(await pending).toEqual(lastRun)
    expect(readCachedSnapshot(path)).toEqual(snapshot)
    expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/ledger\/quotes\/status$/), expect.anything())
  } finally {
    app.unmount()
  }
})

test('follows up uncovered scopes after a partial 409 run and preserves businessChanged', async () => {
  fakeStartupClock()
  const partialRun = {
    scope: 'stocks',
    coveredScopes: ['stocks'],
    stockAttempted: 1,
    stockSucceeded: 1,
    stockFailed: 0,
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    updated: 1,
    confirmedBuys: 0,
    businessChanged: true,
    statusChanged: false,
    items: [{ assetType: 'stock', positionId: 's1', updated: true, statusChanged: false }],
    errors: []
  }
  const fundsRun = {
    scope: 'funds',
    coveredScopes: ['funds'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [],
    errors: []
  }
  const goldRun = {
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [],
    errors: []
  }
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ isRunning: false, lastRun: partialRun }))
    .mockResolvedValueOnce(Response.json(fundsRun))
    .mockResolvedValueOnce(Response.json(goldRun))
  vi.stubGlobal('fetch', fetchMock)

  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(Promise.resolve()).then(start => { pending = start() })
  })
  try {
    await vi.advanceTimersByTimeAsync(100)
    const merged = await pending as {
      scope: string | null
      coveredScopes: string[]
      updated: number
      businessChanged: boolean
      stockSucceeded: number
    }
    expect(merged.scope).toBe('all')
    expect(merged.coveredScopes).toEqual(['stocks', 'funds', 'gold'])
    expect(merged.updated).toBe(1)
    expect(merged.businessChanged).toBe(true)
    expect(merged.stockSucceeded).toBe(1)
    const refreshCalls = fetchMock.mock.calls
      .filter(([url]) => String(url).endsWith('/api/ledger/quotes/refresh'))
      .map(([, init]) => JSON.parse(String(init.body)))
    expect(refreshCalls).toEqual([
      { scope: 'all', mode: 'automatic' },
      { scope: 'funds', mode: 'automatic' },
      { scope: 'gold', mode: 'automatic' }
    ])
  } finally {
    app.unmount()
  }
})

test('does not trust scope all when coveredScopes omits gold after 409', async () => {
  fakeStartupClock()
  const partialTwoScopes = {
    scope: 'all',
    coveredScopes: ['funds', 'stocks'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [],
    errors: []
  }
  const goldRun = { ...partialTwoScopes, scope: 'gold', coveredScopes: ['gold'] }
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ isRunning: false, lastRun: partialTwoScopes }))
    .mockResolvedValueOnce(Response.json(goldRun))
  vi.stubGlobal('fetch', fetchMock)

  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(Promise.resolve()).then(start => { pending = start() })
  })
  try {
    await vi.advanceTimersByTimeAsync(100)
    await pending
    const refreshCalls = fetchMock.mock.calls
      .filter(([url]) => String(url).endsWith('/api/ledger/quotes/refresh'))
      .map(([, init]) => JSON.parse(String(init.body)))
    expect(refreshCalls).toEqual([
      { scope: 'all', mode: 'automatic' },
      { scope: 'gold', mode: 'automatic' }
    ])
  } finally {
    app.unmount()
  }
})

test('preserves completed 409 business changes when follow-up scope request fails', async () => {
  fakeStartupClock()
  const overviewPath = '/api/ledger'
  const snapshot = { asOfDate: '2026-12-24', totalAssets: 1200 }
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json(snapshot)))
  await readOnlyRequest(overviewPath)

  const partialRun = {
    scope: null,
    coveredScopes: ['funds', 'stocks'],
    fundAttempted: 1,
    fundSucceeded: 1,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 1,
    stockSucceeded: 1,
    stockFailed: 0,
    updated: 1,
    confirmedBuys: 0,
    businessChanged: true,
    statusChanged: false,
    items: [{ assetType: 'stock', positionId: 's1', updated: true, statusChanged: false }],
    errors: []
  }
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ isRunning: false, lastRun: partialRun }))
    .mockResolvedValueOnce(Response.json({ detail: '黄金补查失败' }, { status: 500 }))
  vi.stubGlobal('fetch', fetchMock)

  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(Promise.resolve()).then(start => {
      const task = start()
      pending = task ? task.catch(error => error) : undefined
    })
  })
  try {
    await vi.advanceTimersByTimeAsync(100)
    expect(pending).toBeDefined()
    const caught = await pending
    expect(caught).toBeInstanceOf(QuoteRefreshFollowUpError)
    const followUp = caught as QuoteRefreshFollowUpError
    expect(followUp.message).toBe('黄金补查失败')
    expect(followUp.completedRun.businessChanged).toBe(true)
    expect(followUp.completedRun.coveredScopes).toEqual(['funds', 'stocks'])
    expect(readCachedSnapshot(overviewPath)).toBeUndefined()
  } finally {
    app.unmount()
  }
})

test('detects missed business and status changes when two batches complete between 409 polls', async () => {
  fakeStartupClock()
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const stocksPath = '/api/ledger/stocks'
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24', totalAssets: 1200 }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 'f1' }] }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 's1' }] })))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)
  await readOnlyRequest(stocksPath)

  const unchangedGoldRun = {
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 1,
    goldSucceeded: 1,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [{ assetType: 'gold', positionId: null, updated: false, statusChanged: false }],
    errors: []
  }
  const fundsFollowUp = { ...unchangedGoldRun, scope: 'funds', coveredScopes: ['funds'], items: [] }
  const stocksFollowUp = { ...unchangedGoldRun, scope: 'stocks', coveredScopes: ['stocks'], items: [] }

  const fetchMock = vi.fn()
    .mockResolvedValueOnce(healthyResponse())
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: true,
      lastRun: null,
      businessChangeVersion: 1,
      statusChangeVersion: 2
    }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: unchangedGoldRun,
      businessChangeVersion: 2,
      statusChangeVersion: 3
    }))
    .mockResolvedValueOnce(Response.json(fundsFollowUp))
    .mockResolvedValueOnce(Response.json(stocksFollowUp))
  vi.stubGlobal('fetch', fetchMock)

  let pending: Promise<unknown> | undefined
  const app = mountApp(undefined, () => {
    void useStartup()!.register(Promise.resolve()).then(start => { pending = start() })
  })
  try {
    await vi.advanceTimersByTimeAsync(2_100)
    const merged = await pending as {
      businessChanged: boolean
      statusChanged: boolean
      missedStatusChange?: boolean
    }
    expect(merged.businessChanged).toBe(true)
    expect(merged.statusChanged).toBe(true)
    expect(quoteRefreshHasStatusChanges(merged, 'stock')).toBe(true)
    expect(readCachedSnapshot(overviewPath)).toBeUndefined()
    expect(readCachedSnapshot(fundsPath)).toBeUndefined()
    expect(readCachedSnapshot(stocksPath)).toBeUndefined()
  } finally {
    app.unmount()
  }
})

test('preserves changed batch A when first 409 poll has no baseline and running batch B finishes unchanged', async () => {
  fakeStartupClock()
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const stocksPath = '/api/ledger/stocks'
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24', totalAssets: 1200 }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 'f1' }] }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 's1' }] })))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)
  await readOnlyRequest(stocksPath)

  const changedBatchA = {
    scope: 'funds',
    coveredScopes: ['funds'],
    fundAttempted: 1,
    fundSucceeded: 1,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 1,
    confirmedBuys: 0,
    businessChanged: true,
    statusChanged: true,
    items: [{ assetType: 'fund', positionId: 'f1', updated: true, statusChanged: true }],
    errors: []
  }
  const unchangedBatchB = {
    ...changedBatchA,
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundSucceeded: 0,
    goldAttempted: 1,
    goldSucceeded: 1,
    updated: 0,
    businessChanged: false,
    statusChanged: false,
    items: [{ assetType: 'gold', positionId: null, updated: false, statusChanged: false }]
  }
  const fundsFollowUp = { ...unchangedBatchB, scope: 'funds', coveredScopes: ['funds'], items: [] }
  const stocksFollowUp = { ...unchangedBatchB, scope: 'stocks', coveredScopes: ['stocks'], items: [] }

  const fetchMock = vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: true,
      lastRun: changedBatchA,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: unchangedBatchB,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json(fundsFollowUp))
    .mockResolvedValueOnce(Response.json(stocksFollowUp))
  vi.stubGlobal('fetch', fetchMock)

  const pending = refreshAutomaticQuotesWithFollowUp('all')
  await vi.advanceTimersByTimeAsync(2_100)
  const merged = await pending

  expect(merged).toBeDefined()
  expect(merged!.businessChanged).toBe(true)
  expect(merged!.statusChanged).toBe(true)
  expect(merged!.missedStatusChange).toBe(true)
  expect(quoteRefreshHasStatusChanges(merged, 'fund')).toBe(true)
  expect(readCachedSnapshot(overviewPath)).toBeUndefined()
  expect(readCachedSnapshot(fundsPath)).toBeUndefined()
  expect(readCachedSnapshot(stocksPath)).toBeUndefined()
})

test('does not mark missed changes when first 409 poll has no baseline and lastRun is unchanged', async () => {
  fakeStartupClock()
  const unchangedRun = {
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 1,
    goldSucceeded: 1,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [],
    errors: []
  }
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: true,
      lastRun: unchangedRun,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: unchangedRun,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json({ ...unchangedRun, scope: 'funds', coveredScopes: ['funds'] }))
    .mockResolvedValueOnce(Response.json({ ...unchangedRun, scope: 'stocks', coveredScopes: ['stocks'] }))
  vi.stubGlobal('fetch', fetchMock)

  const pending = refreshAutomaticQuotesWithFollowUp('all')
  await vi.advanceTimersByTimeAsync(2_100)
  const merged = await pending

  expect(merged).toBeDefined()
  expect(merged!.businessChanged).toBe(false)
  expect(merged!.statusChanged).toBe(false)
  expect(merged!.missedStatusChange).toBeUndefined()
})

test('detects post-restart changes when versions drop during 409 wait', async () => {
  fakeStartupClock()
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const stocksPath = '/api/ledger/stocks'
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24', totalAssets: 1200 }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 'f1' }] }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 's1' }] })))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)
  await readOnlyRequest(stocksPath)

  const unchangedGold = {
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundSucceeded: 0,
    fundFailed: 0,
    goldAttempted: 1,
    goldSucceeded: 1,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    items: [],
    errors: []
  }

  // 先建立重启前的较高版本基线（5）。
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({
    ...unchangedGold,
    scope: 'stocks',
    coveredScopes: ['stocks'],
    businessChangeVersion: 5,
    statusChangeVersion: 5
  })))
  await refreshAutomaticQuotesWithFollowUp('stocks')

  // 场景一：轮询 running 期间服务重启，版本号 5 → 1，随后末批无变化结束。
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: true,
      lastRun: null,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: unchangedGold,
      businessChangeVersion: 1,
      statusChangeVersion: 1
    }))
    .mockResolvedValueOnce(Response.json({ ...unchangedGold, scope: 'funds', coveredScopes: ['funds'] }))
    .mockResolvedValueOnce(Response.json({ ...unchangedGold, scope: 'stocks', coveredScopes: ['stocks'] })))

  const pendingPolling = refreshAutomaticQuotesWithFollowUp('all')
  await vi.advanceTimersByTimeAsync(2_100)
  const polledMerged = await pendingPolling
  expect(polledMerged!.businessChanged).toBe(true)
  expect(polledMerged!.statusChanged).toBe(true)
  expect(polledMerged!.missedStatusChange).toBe(true)
  expect(readCachedSnapshot(overviewPath)).toBeUndefined()
  expect(readCachedSnapshot(fundsPath)).toBeUndefined()
  expect(readCachedSnapshot(stocksPath)).toBeUndefined()

  // 场景二：再次把基线拉回 5，遇 409 后首轮即结束且重启后版本号直接落到 2（末批有变化）。
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({
    ...unchangedGold,
    scope: 'stocks',
    coveredScopes: ['stocks'],
    businessChangeVersion: 5,
    statusChangeVersion: 5
  })))
  await refreshAutomaticQuotesWithFollowUp('stocks')

  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: {
        ...unchangedGold,
        updated: 1,
        businessChanged: true,
        statusChanged: true
      },
      businessChangeVersion: 2,
      statusChangeVersion: 2
    }))
    .mockResolvedValueOnce(Response.json({ ...unchangedGold, scope: 'funds', coveredScopes: ['funds'] }))
    .mockResolvedValueOnce(Response.json({ ...unchangedGold, scope: 'stocks', coveredScopes: ['stocks'] })))

  const directMerged = await refreshAutomaticQuotesWithFollowUp('all')
  expect(directMerged!.businessChanged).toBe(true)
  expect(directMerged!.statusChanged).toBe(true)
  expect(directMerged!.missedStatusChange).toBe(true)
})

test('preserves missedStatusChange when consecutive status changes end with a statusChanged batch', async () => {
  fakeStartupClock()
  const stocksPath = '/api/ledger/stocks'
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ positions: [{ id: 's1' }] })))
  await readOnlyRequest(stocksPath)

  const baseRun = {
    scope: 'funds',
    coveredScopes: ['funds'],
    fundAttempted: 1,
    fundSucceeded: 0,
    fundFailed: 1,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 0,
    stockSucceeded: 0,
    stockFailed: 0,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: true,
    items: [{ assetType: 'fund', positionId: 'f1', updated: false, statusChanged: true }],
    errors: ['基金失败']
  }

  // 先建立状态版本基线 0。
  vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({
    ...baseRun,
    scope: 'gold',
    coveredScopes: ['gold'],
    fundAttempted: 0,
    fundFailed: 0,
    goldAttempted: 1,
    goldSucceeded: 1,
    statusChanged: false,
    items: [],
    errors: [],
    businessChangeVersion: 0,
    statusChangeVersion: 0
  })))
  await refreshAutomaticQuotesWithFollowUp('gold')

  // 股票状态先变（0→1），随后基金状态也变（1→2），末批为 funds 且 statusChanged: true。
  vi.stubGlobal('fetch', vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({
      isRunning: false,
      lastRun: baseRun,
      businessChangeVersion: 0,
      statusChangeVersion: 2
    }))
    .mockResolvedValueOnce(Response.json({
      ...baseRun,
      scope: 'gold',
      coveredScopes: ['gold'],
      fundAttempted: 0,
      fundFailed: 0,
      goldAttempted: 1,
      goldSucceeded: 1,
      statusChanged: false,
      items: [],
      errors: [],
      businessChangeVersion: 0,
      statusChangeVersion: 2
    }))
    .mockResolvedValueOnce(Response.json({
      ...baseRun,
      scope: 'stocks',
      coveredScopes: ['stocks'],
      fundAttempted: 0,
      fundFailed: 0,
      stockAttempted: 1,
      stockSucceeded: 1,
      statusChanged: false,
      items: [],
      errors: [],
      businessChangeVersion: 0,
      statusChangeVersion: 2
    })))

  const merged = await refreshAutomaticQuotesWithFollowUp('all')

  expect(merged).toBeDefined()
  expect(merged!.statusChanged).toBe(true)
  expect(merged!.missedStatusChange).toBe(true)
  expect(quoteRefreshHasStatusChanges(merged, 'stock')).toBe(true)
  expect(readCachedSnapshot(stocksPath)).toBeUndefined()
})
