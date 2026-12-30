import { ref } from 'vue'
import {
  quoteRefreshCoveredScopes,
  quoteRefreshHasBusinessChanges,
  quoteRefreshStatusChangedDomains,
  type QuoteRefreshChangeShape
} from '../utils/quoteRefresh'

export type ApiErrorKind = 'http' | 'timeout' | 'network' | 'invalid-response'

export class ApiError extends Error {
  readonly status: number
  readonly kind: ApiErrorKind

  constructor(status: number, message: string, kind: ApiErrorKind = 'http') {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.kind = kind
  }
}

interface ProblemDetails {
  title?: string
  detail?: string
  errors?: Record<string, string[]>
}

const baseUrl = normalizeApiBaseUrl(import.meta.env.VITE_API_BASE_URL ?? '')

function normalizeApiBaseUrl(raw: string): string {
  const trimmed = raw.trim().replace(/\/+$/, '')

  if (!trimmed) {
    return ''
  }

  if (/^https?:\/\//i.test(trimmed)) {
    const parsed = new URL(trimmed)
    return `${parsed.origin}${parsed.pathname.replace(/\/+$/, '')}`
  }

  if (trimmed.startsWith('//')) {
    if (typeof window === 'undefined') {
      return trimmed
    }

    const parsed = new URL(trimmed, window.location.origin)
    return `${parsed.origin}${parsed.pathname.replace(/\/+$/, '')}`
  }

  return trimmed.startsWith('/') ? trimmed : `/${trimmed}`
}

export function getApiServiceUrl(): string {
  const origin = typeof window === 'undefined' ? '' : window.location.origin.replace(/\/+$/, '')

  if (!baseUrl) {
    return origin
  }

  if (/^https?:\/\//i.test(baseUrl)) {
    return baseUrl
  }

  if (baseUrl.startsWith('//')) {
    return origin ? new URL(baseUrl, origin).toString().replace(/\/+$/, '') : baseUrl
  }

  return origin ? `${origin}${baseUrl}` : baseUrl
}

export function resolveApiUrl(path: string): string {
  const trimmed = path.trim()

  if (!trimmed || trimmed.startsWith('//')) {
    return ''
  }

  if (/^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(trimmed)) {
    return /^https?:\/\//i.test(trimmed) ? trimmed : ''
  }

  const normalizedPath = trimmed.startsWith('/') ? trimmed : `/${trimmed}`
  return `${baseUrl}${normalizedPath}`
}

const ledgerPath = '/api/ledger'
const storagePrefix = 'lifeup.api.cache.v1:'
const readCacheLimit = 50
const persistedLimit = 24
const persistedEntryLimit = 64 * 1024
const persistedMaxAgeMs = 24 * 60 * 60 * 1000
const requestTimeoutMs = 15_000
const persistentDomains = new Set([
  '', 'trend', 'day-change', 'month-change', 'categories', 'funds', 'stocks',
  'gold', 'cash', 'provident', 'provident-fund', 'capital', 'plans', 'badges'
])

interface ReadEntry {
  at: number
  json: string
}

const readCache = new Map<string, ReadEntry>()
const inFlightReads = new Map<string, Promise<{ data: unknown; json: string | undefined }>>()

function domain(path: string): string | undefined {
  const endpoint = path.split('?')[0]
  if (endpoint === ledgerPath) return ''
  if (endpoint?.startsWith(`${ledgerPath}/`)) return endpoint.slice(ledgerPath.length + 1).split('/')[0]
}

function storageKey(path: string): string {
  return `${storagePrefix}${baseUrl}${path}`
}

function persistedKeys(): string[] {
  return Object.keys(localStorage).filter(key => key.startsWith(storagePrefix))
}

export function readCachedSnapshot<T>(path: string): T | undefined {
  try {
    const key = storageKey(path)
    const stored = localStorage.getItem(key)
    if (stored === null) return undefined
    const { at, data } = JSON.parse(stored)
    if (typeof at === 'number' && Date.now() - at <= persistedMaxAgeMs) return data as T
    localStorage.removeItem(key)
  } catch {
    // Storage may be disabled or contain an unreadable snapshot.
  }
}

export function isReadCacheFresh(path: string): boolean {
  const entry = readCache.get(path)
  const ttl = domain(path) === 'categories' ? 120_000 : 15_000
  return entry !== undefined && Date.now() - entry.at <= ttl
}

function writeCached(path: string, json: string): void {
  const at = Date.now()
  readCache.delete(path)
  readCache.set(path, { at, json })
  if (readCache.size > readCacheLimit) {
    const oldest = readCache.keys().next().value
    if (oldest !== undefined) readCache.delete(oldest)
  }

  // Persist only the overview endpoints and trend range variants.
  const resource = domain(path)
  const endpoint = path.split('?')[0]
  if (resource === undefined || !persistentDomains.has(resource)
    || endpoint !== (resource ? `${ledgerPath}/${resource}` : ledgerPath)) return

  try {
    const key = storageKey(path)
    const value = `{"at":${at},"data":${json}}`
    if (value.length > persistedEntryLimit) {
      localStorage.removeItem(key)
      return
    }
    const keys = persistedKeys()
    if (!keys.includes(key) && keys.length >= persistedLimit) {
      const oldest = keys.sort((a, b) =>
        Number(localStorage.getItem(a)?.match(/^\{"at":(\d+)/)?.[1] ?? 0)
        - Number(localStorage.getItem(b)?.match(/^\{"at":(\d+)/)?.[1] ?? 0))
      for (const expired of oldest.slice(0, keys.length - persistedLimit + 1)) localStorage.removeItem(expired)
    }
    localStorage.setItem(key, value)
  } catch {
    // A full or disabled storage area must not fail the request.
  }
}

function invalidateReads(matches: (path: string) => boolean, all = false): void {
  for (const path of readCache.keys()) if (matches(path)) readCache.delete(path)
  for (const path of inFlightReads.keys()) if (matches(path)) inFlightReads.delete(path)
  try {
    const prefix = `${storagePrefix}${baseUrl}${ledgerPath}`
    for (const key of persistedKeys()) {
      if (all || (key.startsWith(prefix) && matches(key.slice(storagePrefix.length + baseUrl.length)))) {
        localStorage.removeItem(key)
      }
    }
  } catch {
    // The memory cache still works when storage is unavailable.
  }
}

// 跨业务日强制重读，网络不通时仍能使用带日期的本地快照。
export function expireMemoryReads(): void {
  readCache.clear()
  inFlightReads.clear()
}

export function clearReadCache(): void {
  invalidateReads(() => true, true)
}

export function clearLedgerOverviewDetailsCache(): void {
  invalidateReads(path => ['trend', 'day-change', 'month-change', 'badges'].includes(domain(path) ?? ''))
}

const balanceDomains = ['badges', 'monthly-reviews', '', 'trend', 'day-change', 'month-change', 'capital', 'history']
const cashDomains = [...balanceDomains, 'cash']
const entryDomains = [...cashDomains, 'entries']

function invalidateAfterWrite(path: string, body: RequestInit['body'], data?: unknown): void {
  const resource = domain(path)
  let affected: string[]
  switch (resource) {
    case 'categories': affected = ['categories', 'entries']; break
    case 'entries': affected = entryDomains; break
    case 'cash': affected = cashDomains; break
    case 'capital': affected = ['capital']; break
    case 'monthly-budget': affected = ['monthly-budget', 'capital']; break
    case 'salary-profile': affected = ['salary-profile', 'plans', 'capital']; break
    case 'fund-groups': affected = ['fund-groups', 'funds']; break
    case 'coverage': affected = [...balanceDomains, 'funds', 'stocks', 'gold', 'provident', 'provident-fund']; break
    case 'plans': affected = [...entryDomains, 'plans', 'funds', 'provident', 'provident-fund']; break
    case 'provident':
    case 'provident-fund': affected = [...entryDomains, 'provident', 'provident-fund']; break
    case 'quotes': {
      let scope: unknown
      let mode: unknown
      try {
        if (typeof body === 'string') ({ scope, mode } = JSON.parse(body))
      } catch {
        // Unknown scope can affect any asset quote.
      }
      const result = data && typeof data === 'object'
        ? data as QuoteRefreshChangeShape
        : undefined
      const businessChanged = quoteRefreshHasBusinessChanges(result)
      if (mode === 'automatic' && result && !businessChanged) {
        affected = result.statusChanged === true
          ? ['quotes', ...quoteRefreshStatusChangedDomains(result)]
          : ['quotes']
        break
      }
      const covered = quoteRefreshCoveredScopes(result)
      const assets = Array.isArray(result?.coveredScopes)
        ? covered
        : scope === 'funds' || scope === 'stocks' || scope === 'gold'
          ? [scope]
          : ['funds', 'stocks', 'gold']
      affected = [...balanceDomains, 'quotes', ...assets]
      break
    }
    case 'funds':
    case 'stocks':
    case 'gold':
      affected = path.includes('/quote/refresh') || path.includes('/quotes/refresh')
        ? [...balanceDomains, 'quotes', resource]
        : [...entryDomains, resource, ...(resource === 'funds' ? ['plans'] : [])]
      break
    default: clearReadCache(); return
  }
  invalidateReads(candidate => affected.includes(domain(candidate) ?? 'unknown'))
}

export function invalidateAfterBackgroundQuoteRefresh(scope: string | null | undefined, run: unknown): void {
  invalidateAfterWrite('/api/ledger/quotes/refresh', JSON.stringify({ scope: scope ?? 'all', mode: 'automatic' }), run)
}

export interface ApiRequestInit extends RequestInit {
  timeoutMs?: number
  skipCacheInvalidation?: boolean
}

function sharedRead(init?: ApiRequestInit): boolean {
  return Object.keys(init ?? {}).every(key => key === 'signal' || key === 'method')
    && (init?.method?.toUpperCase() ?? 'GET') === 'GET'
}

function subscribe<T>(pending: Promise<T>, signal?: AbortSignal | null): Promise<T> {
  if (!signal) return pending
  return new Promise((resolve, reject) => {
    const abort = () => reject(signal.reason)
    signal.addEventListener('abort', abort, { once: true })
    void pending.then(resolve, reject).finally(() => signal.removeEventListener('abort', abort))
  })
}

export async function readOnlyRequest<T>(path: string, init?: ApiRequestInit): Promise<T> {
  if (!sharedRead(init)) return performRequest<T>(path, init)
  init?.signal?.throwIfAborted()
  return cachedRequest<T>(path, init?.signal)
}

export function refreshReadRequest<T>(path: string): Promise<T> {
  return cachedRequest<T>(path, undefined, true)
}

async function cachedRequest<T>(path: string, signal?: AbortSignal | null, fresh = false): Promise<T> {
  if (!fresh && isReadCacheFresh(path)) return JSON.parse(readCache.get(path)!.json) as T

  const pending = inFlightReads.get(path)
  if (!pending || fresh) {
    const request = performRequest<unknown>(path, fresh ? { cache: 'no-store' } : undefined).then(data => {
      const json = data === undefined ? undefined : JSON.stringify(data)
      if (json !== undefined && inFlightReads.get(path) === request) writeCached(path, json)
      return { data, json }
    }, (error: unknown) => {
      if (error instanceof ApiError && error.status === 404 && inFlightReads.get(path) === request) {
        invalidateReads(candidate => candidate === path)
      }
      throw error
    }).finally(() => {
      if (inFlightReads.get(path) === request) inFlightReads.delete(path)
    })
    inFlightReads.set(path, request)
    return (await subscribe(request, signal)).data as T
  }

  // The original caller owns the decoded response. Joined callers use the immutable JSON.
  const { json } = await subscribe(pending, signal)
  return json === undefined ? undefined as T : JSON.parse(json) as T
}

async function performRequest<T>(path: string, init?: ApiRequestInit): Promise<T> {
  const headers = new Headers(init?.headers)

  if (!headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }

  const controller = new AbortController()
  let timedOut = false
  const timeout = window.setTimeout(() => {
    timedOut = true
    controller.abort()
  }, init?.timeoutMs ?? requestTimeoutMs)
  const externalSignal = init?.signal
  const onExternalAbort = () => controller.abort()

  if (externalSignal) {
    if (externalSignal.aborted) {
      controller.abort()
    } else {
      externalSignal.addEventListener('abort', onExternalAbort, { once: true })
    }
  }

  try {
    const response = await fetch(`${baseUrl}${path}`, {
      ...init,
      credentials: 'include',
      headers,
      signal: controller.signal
    }).catch((error: unknown) => {
      if (error instanceof ApiError || externalSignal?.aborted
        || (error instanceof Error && error.name === 'AbortError')) {
        throw error
      }

      throw new ApiError(0, '网络异常，请检查网络后重试。', 'network')
    })

    if (!response.ok) {
      const problem = await readProblem(response)
      const firstFieldError = problem?.errors
        ? Object.values(problem.errors).flat()[0]
        : undefined
      const message = firstFieldError
        ?? problem?.detail
        ?? problem?.title
        ?? `请求失败（HTTP ${response.status}）`

      throw new ApiError(response.status, message)
    }

    const method = init?.method?.toUpperCase() ?? 'GET'
    const shouldInvalidate = method !== 'GET' && method !== 'HEAD' && !init?.skipCacheInvalidation
    const deferQuoteInvalidation = shouldInvalidate && path.endsWith('/quotes/refresh')
    if (shouldInvalidate && !deferQuoteInvalidation) {
      invalidateAfterWrite(path, init?.body)
    }

    if (response.status === 204) {
      return undefined as T
    }

    try {
      const data = (await response.json()) as T
      if (deferQuoteInvalidation) invalidateAfterWrite(path, init?.body, data)
      return data
    } catch (error) {
      if (deferQuoteInvalidation) invalidateAfterWrite(path, init?.body)
      if (controller.signal.aborted) throw error
      throw new ApiError(response.status, '服务暂未就绪，请稍后重试。', 'invalid-response')
    }
  } catch (error) {
    if (timedOut && !externalSignal?.aborted) {
      throw new ApiError(0, '请求超时，请检查网络后重试。', 'timeout')
    }

    throw error
  } finally {
    window.clearTimeout(timeout)
    externalSignal?.removeEventListener('abort', onExternalAbort)
  }
}

export const activeWriteCount = ref(0)

export async function apiRequest<T>(path: string, init?: ApiRequestInit): Promise<T> {
  const method = init?.method?.toUpperCase() ?? 'GET'
  if (method === 'GET' || method === 'HEAD') return readOnlyRequest<T>(path, init)

  activeWriteCount.value++
  try {
    return await readOnlyRequest<T>(path, init)
  } finally {
    activeWriteCount.value--
  }
}

export async function apiDownload(path: string, fallbackName: string): Promise<void> {
  const controller = new AbortController()
  const timeout = window.setTimeout(() => controller.abort(), requestTimeoutMs)

  try {
    const response = await fetch(`${baseUrl}${path}`, {
      credentials: 'include',
      signal: controller.signal
    })

    if (!response.ok) {
      const problem = await readProblem(response)
      const firstFieldError = problem?.errors
        ? Object.values(problem.errors).flat()[0]
        : undefined
      const message = firstFieldError
        ?? problem?.detail
        ?? problem?.title
        ?? `请求失败（HTTP ${response.status}）`

      throw new ApiError(response.status, message)
    }

    const blob = await response.blob()
    const disposition = response.headers.get('Content-Disposition') ?? ''
    const match = /filename\*?=(?:UTF-8''|")?([^";]+)/i.exec(disposition)
    const fileName = match?.[1] ? decodeURIComponent(match[1].replaceAll('"', '')) : fallbackName
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = fileName
    document.body.appendChild(anchor)
    anchor.click()
    anchor.remove()
    window.setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') {
      throw new ApiError(0, '请求超时，请检查网络后重试。')
    }

    throw error
  } finally {
    window.clearTimeout(timeout)
  }
}

export function getApiErrorMessage(error: unknown, fallback: string): string {
  if (error instanceof ApiError) {
    return error.message
  }

  return fallback
}

async function readProblem(response: Response): Promise<ProblemDetails | null> {
  try {
    return (await response.json()) as ProblemDetails
  } catch {
    return null
  }
}
