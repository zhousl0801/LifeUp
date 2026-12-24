import { beforeEach, expect, test, vi } from 'vitest'
import { activeWriteCount, apiRequest, clearLedgerOverviewDetailsCache, clearReadCache, expireMemoryReads, readCachedSnapshot, readOnlyRequest } from './client'
import { fetchCategories } from './categories'

beforeEach(() => {
  localStorage.clear()
  clearReadCache()
  vi.restoreAllMocks()
})

test('classifies fetch, non-JSON success, and HTTP failures', async () => {
  vi.spyOn(globalThis, 'fetch')
    .mockRejectedValueOnce(new TypeError('Failed to fetch'))
    .mockResolvedValueOnce(new Response('<html>Starting</html>', { status: 200 }))
    .mockResolvedValueOnce(new Response(null, { status: 503 }))

  await expect(readOnlyRequest('/startup')).rejects.toMatchObject({ status: 0, kind: 'network' })
  await expect(readOnlyRequest('/startup')).rejects.toMatchObject({
    status: 200, kind: 'invalid-response', message: '服务暂未就绪，请稍后重试。'
  })
  await expect(readOnlyRequest('/startup')).rejects.toMatchObject({ status: 503, kind: 'http' })
})

test('known validation failure permits corrected content with the same unused ID', async () => {
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response(JSON.stringify({ detail: '金额无效' }), { status: 400 }))
    .mockResolvedValueOnce(new Response(JSON.stringify({ balance: 100 }), { status: 200 }))
  const input = { amount: -1, requestId: '40b4ecb9-fca5-4cd4-a551-e53e3bdf3c2b' }
  await expect(apiRequest('/api/ledger/provident/deposits', { method: 'POST', body: JSON.stringify(input) })).rejects.toThrow('金额无效')
  await expect(apiRequest('/api/ledger/provident/deposits', { method: 'POST', body: JSON.stringify({ ...input, amount: 100 }) })).resolves.toEqual({ balance: 100 })
})

test('repeated reads use the short-lived cache until a write invalidates it', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response(JSON.stringify({ amount: 100 }), { status: 200 }))
    .mockResolvedValueOnce(new Response(JSON.stringify({ amount: 200 }), { status: 200 }))
    .mockResolvedValueOnce(new Response(JSON.stringify({ amount: 300 }), { status: 200 }))

  const first = await apiRequest<{ amount: number }>('/api/ledger')
  const cached = await apiRequest<{ amount: number }>('/api/ledger')

  expect(cached).toEqual(first)
  expect(fetch).toHaveBeenCalledTimes(1)

  await apiRequest('/api/ledger/entries', {
    method: 'POST', body: JSON.stringify({ amount: 1, requestId: 'cache-invalidation' })
  })
  const refreshed = await apiRequest<{ amount: number }>('/api/ledger')

  expect(refreshed.amount).toBe(300)
  expect(fetch).toHaveBeenCalledTimes(3)
})

test('concurrent default reads share a fetch but receive independent objects', async () => {
  let resolve!: (response: Response) => void
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(() => new Promise(r => { resolve = r }))
  const first = apiRequest<{ amount: number }>('/api/test/concurrent')
  const second = apiRequest<{ amount: number }>('/api/test/concurrent')
  resolve(new Response(JSON.stringify({ amount: 100 })))
  const [a, b] = await Promise.all([first, second])
  a.amount = 0
  expect(b.amount).toBe(100)
  expect(fetch).toHaveBeenCalledTimes(1)
})

test('a regular entry save reuses categories even after the short-lived read cache expires', async () => {
  const now = vi.spyOn(Date, 'now').mockReturnValue(0)
  const fetchMock = vi.spyOn(globalThis, 'fetch')
    .mockImplementation(async () => Response.json([]))

  await fetchCategories()
  now.mockReturnValue(30_000)
  await apiRequest('/api/ledger/entries', { method: 'POST', body: '{}' })
  await fetchCategories()

  expect(fetchMock).toHaveBeenCalledTimes(2)
})

test.each(['/api/ledger/categories/order', '/api/ledger/backup/restore'])(
  'a successful write to %s refreshes cached categories',
  async (path) => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(Response.json([{ name: '旧分类' }]))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(Response.json([{ name: '新分类' }]))

    await fetchCategories()
    await apiRequest(path, { method: 'POST', body: '{}' })

    expect(await fetchCategories()).toEqual([{ name: '新分类' }])
    expect(fetchMock).toHaveBeenCalledTimes(3)
  }
)

test('cache invalidation prevents an older read from caching stale data', async () => {
  let resolve!: (response: Response) => void
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockImplementationOnce(() => new Promise(r => { resolve = r }))
    .mockResolvedValue(new Response(JSON.stringify({ amount: 200 })))
  const old = apiRequest('/api/test/stale')
  clearReadCache()
  resolve(new Response(JSON.stringify({ amount: 100 })))
  await old
  expect(await apiRequest('/api/test/stale')).toEqual({ amount: 200 })
  expect(fetch).toHaveBeenCalledTimes(2)
})

test('caller-initiated AbortSignal cancellation is not misreported as a timeout', async () => {
  const controller = new AbortController()
  vi.spyOn(globalThis, 'fetch').mockImplementation((_input, init) => new Promise((_resolve, reject) => {
    init?.signal?.addEventListener('abort', () => {
      reject(new DOMException('The operation was aborted.', 'AbortError'))
    })
  }))

  const pending = apiRequest('/api/test/abort', { signal: controller.signal })
  controller.abort()

  await expect(pending).rejects.toMatchObject({ name: 'AbortError' })
})

test('readOnlyRequest with cache no-store bypasses in-memory read cache', async () => {
  const fetchSpy = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response(JSON.stringify({ version: 1 }), { status: 200 }))
    .mockResolvedValueOnce(new Response(JSON.stringify({ version: 2 }), { status: 200 }))

  expect(await readOnlyRequest<{ version: number }>('/api/ledger/backup')).toEqual({ version: 1 })
  expect(await readOnlyRequest<{ version: number }>('/api/ledger/backup', { cache: 'no-store' })).toEqual({ version: 2 })
  expect(fetchSpy).toHaveBeenCalledTimes(2)
})

test('activeWriteCount tracks non-GET writes even without requestId', async () => {
  let resolveFetch!: (value: Response) => void
  vi.spyOn(globalThis, 'fetch').mockReturnValueOnce(new Promise<Response>((resolve) => {
    resolveFetch = resolve
  }))

  expect(activeWriteCount.value).toBe(0)
  const pending = apiRequest('/api/ledger/backup/restore', { method: 'POST', body: '{}' })
  expect(activeWriteCount.value).toBe(1)
  resolveFetch(new Response(JSON.stringify({ restored: true }), { status: 200 }))
  await pending
  expect(activeWriteCount.value).toBe(0)
})

test('a failed write can be retried with the same body while another write proceeds', async () => {
  const fetchMock = vi.spyOn(globalThis, 'fetch')
    .mockRejectedValueOnce(new TypeError('Failed to fetch'))
    .mockImplementation(async () => new Response(null, { status: 204 }))
  const init = { method: 'POST', body: JSON.stringify({ requestId: 'same-id' }) }

  await expect(apiRequest('/entries', init)).rejects.toMatchObject({
    status: 0,
    message: '网络异常，请检查网络后重试。'
  })
  expect(fetchMock).toHaveBeenCalledTimes(1)
  expect(localStorage.length).toBe(0)
  expect(activeWriteCount.value).toBe(0)

  await Promise.all([apiRequest('/entries', init), apiRequest('/other', { method: 'POST' })])
  expect(fetchMock.mock.calls.map(([url]) => url)).toEqual(['/entries', '/entries', '/other'])
  expect(fetchMock.mock.calls[1]?.[1]?.body).toBe(init.body)
  expect(activeWriteCount.value).toBe(0)
})

test('a write timeout reports a retryable error and releases the active write count', async () => {
  vi.useFakeTimers()
  try {
    vi.spyOn(globalThis, 'fetch').mockImplementation((_url, init) => new Promise((_resolve, reject) => {
      init?.signal?.addEventListener('abort', () => reject(init.signal?.reason), { once: true })
    }))

    const request = apiRequest('/entries', { method: 'POST' })
    const assertion = expect(request).rejects.toMatchObject({
      status: 0,
      kind: 'timeout',
      message: '请求超时，请检查网络后重试。'
    })
    expect(activeWriteCount.value).toBe(1)
    await vi.advanceTimersByTimeAsync(15_000)
    await assertion
    expect(activeWriteCount.value).toBe(0)
  } finally {
    vi.useRealTimers()
  }
})

test('an entry write invalidates persisted cash but retains the fund and category reads', async () => {
  const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => Response.json({ amount: 100 }))
  const paths = ['/api/ledger/cash', '/api/ledger/funds', '/api/ledger/categories']
  await Promise.all(paths.map(path => apiRequest(path)))
  expect(Object.keys(localStorage)).toEqual(expect.arrayContaining(paths.map(path => `lifeup.api.cache.v1:${path}`)))

  await apiRequest('/api/ledger/entries', { method: 'POST' })
  expect(localStorage.getItem('lifeup.api.cache.v1:/api/ledger/cash')).toBeNull()
  await Promise.all(paths.map(path => apiRequest(path)))
  expect(fetchMock.mock.calls.map(([path]) => path)).toEqual([...paths, '/api/ledger/entries', paths[0]])
})

test('aborting a shared read only cancels the subscriber with the signal', async () => {
  let resolve!: (response: Response) => void
  const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(() => new Promise(r => { resolve = r }))
  const controller = new AbortController()
  const cancelled = apiRequest('/api/test/shared', { signal: controller.signal })
  const active = apiRequest('/api/test/shared')
  controller.abort()
  await expect(cancelled).rejects.toMatchObject({ name: 'AbortError' })
  resolve(Response.json({ amount: 100 }))
  await expect(active).resolves.toEqual({ amount: 100 })
  expect(fetchMock).toHaveBeenCalledTimes(1)
})

test('a scoped quote write drops only matching in-flight reads and persisted snapshots', async () => {
  const stockPath = '/api/ledger/stocks'
  const fundsPath = '/api/ledger/funds'
  const categoryPath = '/api/ledger/categories'
  let resolveStocks!: (response: Response) => void
  let resolveFunds!: (response: Response) => void
  const fetchMock = vi.spyOn(globalThis, 'fetch')
    .mockImplementationOnce(() => new Promise(resolve => { resolveStocks = resolve }))
    .mockImplementationOnce(() => new Promise(resolve => { resolveFunds = resolve }))
    .mockImplementation(async () => Response.json({ version: 2 }))

  const oldStocks = apiRequest(stockPath)
  const funds = apiRequest(fundsPath)
  await apiRequest(categoryPath)
  await apiRequest('/api/ledger/quotes/refresh', { method: 'POST', body: '{"scope":"stocks"}' })
  const freshStocks = apiRequest(stockPath)
  const sharedFunds = apiRequest(fundsPath)
  resolveStocks(Response.json({ version: 1 }))
  resolveFunds(Response.json({ version: 1 }))
  await Promise.all([oldStocks, funds])

  await expect(freshStocks).resolves.toEqual({ version: 2 })
  await expect(sharedFunds).resolves.toEqual({ version: 1 })
  expect(JSON.parse(localStorage.getItem(`lifeup.api.cache.v1:${stockPath}`)!).data).toEqual({ version: 2 })
  expect(localStorage.getItem(`lifeup.api.cache.v1:${categoryPath}`)).not.toBeNull()
  expect(fetchMock.mock.calls.filter(([path]) => path === fundsPath)).toHaveLength(1)
})

test('backdated entries, quote refreshes and coverage writes invalidate cached badges', async () => {
  const path = '/api/ledger/badges'
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ reachedOn: '2026-11-30' }))
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(Response.json({ reachedOn: '2026-12-05' }))
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(Response.json({ reachedOn: '2026-12-14' }))
    .mockResolvedValueOnce(Response.json({}))
    .mockResolvedValueOnce(Response.json({ reachedOn: null }))
  expect(await apiRequest(path)).toEqual({ reachedOn: '2026-11-30' })
  expect(readCachedSnapshot(path)).toEqual({ reachedOn: '2026-11-30' })

  await apiRequest('/api/ledger/entries/1', { method: 'PUT' })
  expect(readCachedSnapshot(path)).toBeUndefined()
  expect(await apiRequest(path)).toEqual({ reachedOn: '2026-12-05' })

  await apiRequest('/api/ledger/quotes/refresh', { method: 'POST', body: '{"scope":"all"}' })
  expect(readCachedSnapshot(path)).toBeUndefined()
  expect(await apiRequest(path)).toEqual({ reachedOn: '2026-12-14' })

  await apiRequest('/api/ledger/coverage', { method: 'PUT' })
  expect(readCachedSnapshot(path)).toBeUndefined()
  expect(await apiRequest(path)).toEqual({ reachedOn: null })
  clearLedgerOverviewDetailsCache()
  expect(readCachedSnapshot(path)).toBeUndefined()
})

test('expiring memory reads keeps the last dated overview available offline', async () => {
  const path = '/api/ledger'
  const snapshot = { asOfDate: '2026-11-30', totalAssets: 1200 }
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response(JSON.stringify(snapshot)))
    .mockRejectedValueOnce(new Error('offline'))
  await apiRequest(path)
  expireMemoryReads()
  await expect(apiRequest(path)).rejects.toThrow()
  expect(readCachedSnapshot(path)).toEqual(snapshot)
})

test('an unchanged automatic quote refresh preserves asset and overview read caches', async () => {
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const overview = { asOfDate: '2026-12-24', totalAssets: 1200 }
  const funds = { positions: [{ id: 'fund-1', netValue: 12 }] }
  const fetchMock = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json(overview))
    .mockResolvedValueOnce(Response.json(funds))
    .mockResolvedValueOnce(Response.json({ updated: 0, confirmedBuys: 0, businessChanged: false }))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)

  await apiRequest('/api/ledger/quotes/refresh', {
    method: 'POST',
    body: JSON.stringify({ scope: 'all', mode: 'automatic' })
  })

  expect(readCachedSnapshot(overviewPath)).toEqual(overview)
  expect(readCachedSnapshot(fundsPath)).toEqual(funds)
  await readOnlyRequest(overviewPath)
  expect(fetchMock).toHaveBeenCalledTimes(3)
})

test('an automatic refresh with confirmed buys invalidates reads even when updated is zero', async () => {
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24' }))
    .mockResolvedValueOnce(Response.json({ positions: [] }))
    .mockResolvedValueOnce(Response.json({ updated: 0, confirmedBuys: 1, businessChanged: true }))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)

  await apiRequest('/api/ledger/quotes/refresh', {
    method: 'POST',
    body: JSON.stringify({ scope: 'funds', mode: 'automatic' })
  })

  expect(readCachedSnapshot(overviewPath)).toBeUndefined()
  expect(readCachedSnapshot(fundsPath)).toBeUndefined()
})

test('an automatic refresh with statusChanged invalidates only affected asset caches while preserving overview', async () => {
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const stocksPath = '/api/ledger/stocks'
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24', totalAssets: 1000 }))
    .mockResolvedValueOnce(Response.json({ positions: [] }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 's1', lastQuoteError: null }] }))
    .mockResolvedValueOnce(Response.json({
      updated: 0,
      confirmedBuys: 0,
      businessChanged: false,
      statusChanged: true,
      items: [{ assetType: 'stock', positionId: 's1', statusChanged: true }]
    }))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)
  await readOnlyRequest(stocksPath)

  await apiRequest('/api/ledger/quotes/refresh', {
    method: 'POST',
    body: JSON.stringify({ scope: 'all', mode: 'automatic' })
  })

  expect(readCachedSnapshot(overviewPath)).toEqual({ asOfDate: '2026-12-24', totalAssets: 1000 })
  expect(readCachedSnapshot(fundsPath)).toEqual({ positions: [] })
  expect(readCachedSnapshot(stocksPath)).toBeUndefined()
})

test('an automatic partial coveredScopes refresh with businessChanged preserves uncovered asset cache', async () => {
  const overviewPath = '/api/ledger'
  const fundsPath = '/api/ledger/funds'
  const stocksPath = '/api/ledger/stocks'
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(Response.json({ asOfDate: '2026-12-24' }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 'f1' }] }))
    .mockResolvedValueOnce(Response.json({ positions: [{ id: 's1' }] }))
    .mockResolvedValueOnce(Response.json({
      scope: 'all',
      coveredScopes: ['stocks'],
      updated: 1,
      confirmedBuys: 0,
      businessChanged: true
    }))
  await readOnlyRequest(overviewPath)
  await readOnlyRequest(fundsPath)
  await readOnlyRequest(stocksPath)

  await apiRequest('/api/ledger/quotes/refresh', {
    method: 'POST',
    body: JSON.stringify({ scope: 'all', mode: 'automatic' })
  })

  expect(readCachedSnapshot(overviewPath)).toBeUndefined()
  expect(readCachedSnapshot(stocksPath)).toBeUndefined()
  expect(readCachedSnapshot(fundsPath)).toEqual({ positions: [{ id: 'f1' }] })
})
