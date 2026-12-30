import { existsSync, readFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import vm from 'node:vm'
import { describe, expect, test } from 'vitest'

const currentDirectory = dirname(fileURLToPath(import.meta.url))
const webDirectory = resolve(currentDirectory, '../..')
const distSwPath = resolve(webDirectory, 'dist/sw.js')
const wwwrootSwPath = resolve(webDirectory, '../api/src/LifeUp.Api/wwwroot/sw.js')

interface CapturedFetchEvent {
  request: {
    url: string
    method: string
    mode: string
    destination: string
    headers: Headers
  }
  waitUntil: (promise: Promise<unknown>) => void
  respondWith: (promise: Promise<Response> | Response) => void
}

async function loadBuiltServiceWorker() {
  const swPath = existsSync(distSwPath) ? distSwPath : wwwrootSwPath
  if (!existsSync(swPath)) {
    throw new Error(`未找到构建产物 sw.js：${distSwPath} 或 ${wwwrootSwPath}`)
  }

  const swDirectory = dirname(swPath)
  const swSource = readFileSync(swPath, 'utf8')
  const origin = 'https://app.example.test'
  const listeners = new Map<string, Array<(event: CapturedFetchEvent) => unknown>>()
  const cachedIndexResponse = new Response('<!doctype html><title>INDEX_FALLBACK</title>', {
    status: 200,
    headers: { 'content-type': 'text/html' }
  })
  const cacheStorage = new Map<string, Map<string, Response>>()

  function getOrCreateCache(name: string) {
    let entries = cacheStorage.get(name)
    if (!entries) {
      entries = new Map<string, Response>()
      cacheStorage.set(name, entries)
    }

    return {
      async match(request: string | { url: string }) {
        const key = typeof request === 'string' ? request : request.url
        const found = entries.get(key)
        if (found) {
          return found.clone()
        }

        if (key.includes('index.html')) {
          return cachedIndexResponse.clone()
        }

        return undefined
      },
      async keys() {
        return []
      },
      async put(request: string | { url: string }, response: Response) {
        const key = typeof request === 'string' ? request : request.url
        entries.set(key, response)
      },
      async delete() {
        return true
      }
    }
  }

  class ServiceWorkerFetchEvent {}

  class ServiceWorkerRequest extends Request {
    constructor(input: RequestInfo | URL, init?: RequestInit) {
      const resolvedInput = typeof input === 'string'
        ? new URL(input, `${origin}/sw.js`).toString()
        : input
      super(resolvedInput, init)
    }
  }

  const context: Record<string, unknown> = {
    URL,
    Headers,
    Response,
    Request: ServiceWorkerRequest,
    FetchEvent: ServiceWorkerFetchEvent,
    Promise,
    RegExp,
    Map,
    Set,
    Error,
    console,
    setTimeout,
    clearTimeout,
    location: new URL(`${origin}/sw.js`),
    registration: { scope: `${origin}/` },
    clients: {
      claim: async () => undefined,
      matchAll: async () => []
    },
    caches: {
      open: async (name: string) => getOrCreateCache(name),
      match: async (request: string | { url: string }) => {
        const key = typeof request === 'string' ? request : request.url
        if (key.includes('index.html')) {
          return cachedIndexResponse.clone()
        }

        return undefined
      },
      keys: async () => Array.from(cacheStorage.keys()),
      delete: async (name: string) => cacheStorage.delete(name)
    },
    fetch: async () => new Response('NETWORK_RESPONSE', { status: 200 }),
    skipWaiting: async () => undefined,
    addEventListener(type: string, listener: (event: CapturedFetchEvent) => unknown) {
      const existing = listeners.get(type) ?? []
      existing.push(listener)
      listeners.set(type, existing)
    },
    importScripts(...urls: string[]) {
      for (const rawUrl of urls) {
        const parsed = new URL(rawUrl, `${origin}/sw.js`)
        const relativePath = parsed.pathname.replace(/^\/+/, '')
        const scriptPath = resolve(swDirectory, relativePath)
        const scriptCode = readFileSync(scriptPath, 'utf8')
        vm.runInContext(scriptCode, sandbox, { filename: scriptPath })
      }
    }
  }

  context.self = context
  const sandbox = vm.createContext(context)
  vm.runInContext(swSource, sandbox, { filename: swPath })

  // 等待 sw.js 内置 AMD define 异步加载 workbox 模块并注册 NavigationRoute。
  for (let attempt = 0; attempt < 20; attempt += 1) {
    if ((listeners.get('fetch') ?? []).length > 0) {
      break
    }

    await new Promise((resolvePromise) => setTimeout(resolvePromise, 5))
  }

  const fetchListeners = listeners.get('fetch') ?? []
  expect(fetchListeners.length).toBeGreaterThan(0)

  async function dispatchNavigation(pathAndQuery: string) {
    let respondedWith: Promise<Response> | Response | undefined
    const event: CapturedFetchEvent = {
      request: {
        url: `${origin}${pathAndQuery}`,
        method: 'GET',
        mode: 'navigate',
        destination: 'document',
        headers: new Headers()
      },
      waitUntil() {
        // 测试中无需等待后台缓存清理任务。
      },
      respondWith(response) {
        respondedWith = response
      }
    }

    for (const listener of fetchListeners) {
      listener(event)
    }

    if (!respondedWith) {
      return { intercepted: false, body: '' }
    }

    const response = await respondedWith
    return {
      intercepted: true,
      body: await response.text()
    }
  }

  return {
    swPath,
    dispatchNavigation
  }
}

describe('built sw.js navigation fallback denylist', () => {
  test.each([
    '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    '/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
    '/shortcuts/lifeup-apple-pay-quick-entry.shortcut',
    '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut',
    '/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    '/lifeup/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut',
    '/org/app/shortcuts/custom-template.shortcut',
    '/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut?v=2',
    '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut?download=1',
    '/lifeup/shortcuts/%E6%B5%8B%E8%AF%95.shortcut',
    '/api/ingest/quick-entry/status'
  ])('bypasses index.html fallback for %s', async (pathAndQuery) => {
    const worker = await loadBuiltServiceWorker()
    const result = await worker.dispatchNavigation(pathAndQuery)

    expect(result.intercepted).toBe(false)
  })

  test.each([
    '/',
    '/index.html',
    '/shortcuts',
    '/shortcuts/',
    '/shortcuts/help',
    '/lifeup/',
    '/lifeup/shortcuts',
    '/lifeup/shortcuts/',
    '/lifeup/shortcuts/help',
    '/lifeup/mine',
    '/lifeup/my-shortcuts/foo.shortcut',
    '/?next=/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    '/lifeup/?next=/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut',
    '/shortcuts/foo.shortcut/edit',
    '/shortcuts/foo.shortcut.bak',
    '/shortcuts/.shortcut'
  ])('falls back to index.html for normal navigation %s', async (pathAndQuery) => {
    const worker = await loadBuiltServiceWorker()
    const result = await worker.dispatchNavigation(pathAndQuery)

    expect(result.intercepted).toBe(true)
    expect(result.body).toContain('INDEX_FALLBACK')
  })
})
