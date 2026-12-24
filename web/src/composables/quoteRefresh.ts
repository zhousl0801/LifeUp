import { ApiError, getApiErrorMessage, invalidateAfterBackgroundQuoteRefresh } from '../api/client'
import {
  fetchQuoteStatus,
  refreshQuotes,
  type QuoteRefreshItem,
  type QuoteRefreshRun,
  type QuoteRefreshScope,
  type QuoteStatus
} from '../api/quotes'
import {
  quoteRefreshCoveredScopes,
  quoteRefreshHasBusinessChanges,
  type QuoteAssetDomain
} from '../utils/quoteRefresh'

const maxStatusPolls = 30
const statusPollIntervalMs = 2000
const maxConflictRetries = 5

let lastObservedBusinessChangeVersion: number | undefined
let lastObservedStatusChangeVersion: number | undefined

export class QuoteRefreshFollowUpError extends Error {
  readonly completedRun: QuoteRefreshRun
  readonly cause: unknown

  constructor(completedRun: QuoteRefreshRun, cause: unknown) {
    super(getApiErrorMessage(cause, '行情补查失败，请稍后重试。'))
    this.name = 'QuoteRefreshFollowUpError'
    this.completedRun = completedRun
    this.cause = cause
  }
}

export function resetQuoteRefreshVersionTracking(): void {
  lastObservedBusinessChangeVersion = undefined
  lastObservedStatusChangeVersion = undefined
}

function readVersion(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) ? value : undefined
}

function recordObservedVersions(
  source: { businessChangeVersion?: unknown; statusChangeVersion?: unknown } | null | undefined
): void {
  if (!source || typeof source !== 'object') return
  const businessVersion = readVersion(source.businessChangeVersion)
  const statusVersion = readVersion(source.statusChangeVersion)
  if (businessVersion !== undefined) lastObservedBusinessChangeVersion = businessVersion
  if (statusVersion !== undefined) lastObservedStatusChangeVersion = statusVersion
}

function resolveNextBaseline(
  current: number | undefined,
  observed: number | undefined,
  lastRunChanged: boolean
): number | undefined {
  if (observed === undefined) return current
  if (current === undefined) {
    return lastRunChanged && observed > 0 ? observed - 1 : observed
  }
  // 服务重启导致版本号回退时，重置为 0 以保留重启后已完成的变化。
  return observed < current ? 0 : current
}

function hasMissedVersionChange(
  current: number | undefined,
  baseline: number | undefined,
  lastRunChanged: boolean
): boolean {
  if (current === undefined || baseline === undefined) return false
  if (current < baseline) {
    return current > 0 && (!lastRunChanged || current > 1)
  }
  return current > baseline && (!lastRunChanged || current - baseline > 1)
}

function mergeVersion(first: number | undefined, second: number | undefined): number | undefined {
  if (first === undefined) return second
  if (second === undefined) return first
  return Math.max(first, second)
}

function expandScope(scope: QuoteRefreshScope): QuoteAssetDomain[] {
  if (scope === 'all') return ['funds', 'gold', 'stocks']
  return [scope]
}

function domainToAssetType(domain: QuoteAssetDomain): string {
  if (domain === 'funds') return 'fund'
  if (domain === 'stocks') return 'stock'
  return 'gold'
}

function resolveScope(covered: QuoteAssetDomain[]): QuoteRefreshScope | null {
  if (covered.length === 3) return 'all'
  if (covered.length === 1) return covered[0]!
  return null
}

function mergeQuoteRefreshRuns(first: QuoteRefreshRun, second: QuoteRefreshRun): QuoteRefreshRun {
  const firstCovered = quoteRefreshCoveredScopes(first)
  const secondCovered = quoteRefreshCoveredScopes(second)
  const secondCoveredSet = new Set(secondCovered)
  const unionCovered = [...new Set([...firstCovered, ...secondCovered])]
  const overlaps = firstCovered.some(scope => secondCoveredSet.has(scope))
  const firstItems = Array.isArray(first.items) ? first.items : []
  const secondItems = Array.isArray(second.items) ? second.items : []
  const secondAssetTypes = new Set(secondCovered.map(domainToAssetType))
  const mergedItems: QuoteRefreshItem[] = []
  const secondByKey = new Map<string, QuoteRefreshItem>()

  for (const item of secondItems) {
    secondByKey.set(`${item.assetType}:${item.positionId ?? ''}`, item)
  }

  for (const item of firstItems) {
    const key = `${item.assetType}:${item.positionId ?? ''}`
    if (!secondAssetTypes.has(item.assetType)) {
      mergedItems.push(item)
      continue
    }
    const replacement = secondByKey.get(key)
    if (replacement) {
      secondByKey.delete(key)
      mergedItems.push({
        ...replacement,
        statusChanged: item.statusChanged === true || replacement.statusChanged === true
      })
    } else {
      mergedItems.push(item)
    }
  }
  mergedItems.push(...secondByKey.values())

  const fundCount = secondCoveredSet.has('funds') ? second : first
  const goldCount = secondCoveredSet.has('gold') ? second : first
  const stockCount = secondCoveredSet.has('stocks') ? second : first
  const updated = overlaps
    ? Math.max(first.updated ?? 0, second.updated ?? 0)
    : (first.updated ?? 0) + (second.updated ?? 0)
  const confirmedBuys = overlaps
    ? Math.max(first.confirmedBuys ?? 0, second.confirmedBuys ?? 0)
    : (first.confirmedBuys ?? 0) + (second.confirmedBuys ?? 0)
  const errors = [...new Set([
    ...(Array.isArray(first.errors) ? first.errors : []),
    ...(Array.isArray(second.errors) ? second.errors : [])
  ])]

  const missedStatusChange = first.missedStatusChange === true || second.missedStatusChange === true
  const businessChangeVersion = mergeVersion(readVersion(first.businessChangeVersion), readVersion(second.businessChangeVersion))
  const statusChangeVersion = mergeVersion(readVersion(first.statusChangeVersion), readVersion(second.statusChangeVersion))

  return {
    ...second,
    scope: resolveScope(unionCovered),
    coveredScopes: unionCovered,
    startedAt: first.startedAt && (!second.startedAt || first.startedAt < second.startedAt)
      ? first.startedAt
      : second.startedAt,
    completedAt: second.completedAt && (!first.completedAt || second.completedAt >= first.completedAt)
      ? second.completedAt
      : first.completedAt,
    durationMs: (first.durationMs ?? 0) + (second.durationMs ?? 0),
    fundAttempted: fundCount.fundAttempted ?? 0,
    fundSucceeded: fundCount.fundSucceeded ?? 0,
    fundFailed: fundCount.fundFailed ?? 0,
    goldAttempted: goldCount.goldAttempted ?? 0,
    goldSucceeded: goldCount.goldSucceeded ?? 0,
    goldFailed: goldCount.goldFailed ?? 0,
    stockAttempted: stockCount.stockAttempted ?? 0,
    stockSucceeded: stockCount.stockSucceeded ?? 0,
    stockFailed: stockCount.stockFailed ?? 0,
    updated,
    confirmedBuys,
    items: mergedItems,
    errors,
    businessChanged: quoteRefreshHasBusinessChanges(first) || quoteRefreshHasBusinessChanges(second),
    statusChanged: first.statusChanged === true || second.statusChanged === true,
    ...(missedStatusChange ? { missedStatusChange: true } : {}),
    ...(businessChangeVersion !== undefined ? { businessChangeVersion } : {}),
    ...(statusChangeVersion !== undefined ? { statusChangeVersion } : {})
  }
}

interface WaitForRefreshResult {
  status: QuoteStatus
  missedBusinessChange: boolean
  missedStatusChange: boolean
}

function buildMissedChangesRun(
  base: QuoteRefreshRun | null,
  missedBusinessChange: boolean,
  missedStatusChange: boolean,
  businessChangeVersion: number | undefined,
  statusChangeVersion: number | undefined
): QuoteRefreshRun {
  if (!base) {
    return {
      trigger: 'automatic',
      scope: null,
      startedAt: '',
      completedAt: '',
      durationMs: 0,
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
      items: [],
      errors: [],
      confirmedBuys: 0,
      businessChanged: missedBusinessChange,
      statusChanged: missedStatusChange,
      ...(missedStatusChange ? { missedStatusChange: true } : {}),
      coveredScopes: [],
      ...(businessChangeVersion !== undefined ? { businessChangeVersion } : {}),
      ...(statusChangeVersion !== undefined ? { statusChangeVersion } : {})
    }
  }

  return {
    ...base,
    businessChanged: quoteRefreshHasBusinessChanges(base) || missedBusinessChange,
    statusChanged: base.statusChanged === true || missedStatusChange,
    ...(missedStatusChange ? { missedStatusChange: true } : {}),
    ...(businessChangeVersion !== undefined ? { businessChangeVersion } : {}),
    ...(statusChangeVersion !== undefined ? { statusChangeVersion } : {})
  }
}

async function waitForRunningRefresh(shouldContinue?: () => boolean): Promise<WaitForRefreshResult | undefined> {
  let baselineBusiness = lastObservedBusinessChangeVersion
  let baselineStatus = lastObservedStatusChangeVersion

  for (let attempt = 0; attempt < maxStatusPolls; attempt++) {
    if (shouldContinue && !shouldContinue()) return undefined
    const status = await fetchQuoteStatus()
    if (shouldContinue && !shouldContinue()) return undefined

    const currentBusiness = readVersion(status.businessChangeVersion)
    const currentStatus = readVersion(status.statusChangeVersion)
    const lastRunBusinessChanged = quoteRefreshHasBusinessChanges(status.lastRun)
    const lastRunStatusChanged = status.lastRun?.statusChanged === true

    if (!status.isRunning) {
      const missedBusinessChange = hasMissedVersionChange(currentBusiness, baselineBusiness, lastRunBusinessChanged)
      const missedStatusChange = hasMissedVersionChange(currentStatus, baselineStatus, lastRunStatusChanged)
      recordObservedVersions(status)
      return { status, missedBusinessChange, missedStatusChange }
    }

    baselineBusiness = resolveNextBaseline(baselineBusiness, currentBusiness, lastRunBusinessChanged)
    baselineStatus = resolveNextBaseline(baselineStatus, currentStatus, lastRunStatusChanged)
    recordObservedVersions(status)
    await new Promise(resolve => window.setTimeout(resolve, statusPollIntervalMs))
  }
  throw new Error('行情仍在更新，请稍后重试。')
}

export async function refreshAutomaticQuotesWithFollowUp(
  targetScope: QuoteRefreshScope,
  options?: { shouldContinue?: () => boolean }
): Promise<QuoteRefreshRun | undefined> {
  const shouldContinue = options?.shouldContinue
  let remaining = expandScope(targetScope)
  let accumulated: QuoteRefreshRun | undefined
  let conflictAttempts = 0

  while (remaining.length > 0) {
    if (shouldContinue && !shouldContinue()) return undefined
    const nextScope: QuoteRefreshScope = remaining.length === 3 ? 'all' : remaining[0]!

    try {
      const run = await refreshQuotes(nextScope, { mode: 'automatic' })
      recordObservedVersions(run)
      if (shouldContinue && !shouldContinue()) return undefined
      const covered = quoteRefreshCoveredScopes(run)
      const effectiveCovered = covered.length > 0 ? covered : expandScope(nextScope)
      accumulated = accumulated ? mergeQuoteRefreshRuns(accumulated, run) : run
      remaining = remaining.filter(scope => !effectiveCovered.includes(scope))
      conflictAttempts = 0
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 409)) {
        if (accumulated) throw new QuoteRefreshFollowUpError(accumulated, error)
        throw error
      }
      if (conflictAttempts++ >= maxConflictRetries) {
        const retryError = new Error('行情仍在更新，请稍后重试。')
        if (accumulated) throw new QuoteRefreshFollowUpError(accumulated, retryError)
        throw retryError
      }

      let waited: WaitForRefreshResult | undefined
      try {
        waited = await waitForRunningRefresh(shouldContinue)
      } catch (waitError) {
        if (accumulated) throw new QuoteRefreshFollowUpError(accumulated, waitError)
        throw waitError
      }
      if (!waited) return undefined

      const { status, missedBusinessChange, missedStatusChange } = waited
      const lastRun = status.lastRun
      const businessVersion = readVersion(status.businessChangeVersion)
      const statusVersion = readVersion(status.statusChangeVersion)

      if (lastRun) {
        invalidateAfterBackgroundQuoteRefresh(lastRun.scope, lastRun)
      }

      if (missedBusinessChange || missedStatusChange) {
        invalidateAfterBackgroundQuoteRefresh('all', {
          businessChanged: missedBusinessChange,
          statusChanged: missedStatusChange,
          coveredScopes: ['funds', 'gold', 'stocks']
        })
      }

      const covered = lastRun ? quoteRefreshCoveredScopes(lastRun) : []
      const overlap = remaining.filter(scope => covered.includes(scope))

      if (lastRun && overlap.length > 0) {
        const mergedTarget = missedBusinessChange || missedStatusChange
          ? buildMissedChangesRun(lastRun, missedBusinessChange, missedStatusChange, businessVersion, statusVersion)
          : lastRun
        accumulated = accumulated ? mergeQuoteRefreshRuns(accumulated, mergedTarget) : mergedTarget
        remaining = remaining.filter(scope => !covered.includes(scope))
        conflictAttempts = 0
      } else if (missedBusinessChange || missedStatusChange) {
        const missedRun = buildMissedChangesRun(null, missedBusinessChange, missedStatusChange, businessVersion, statusVersion)
        accumulated = accumulated ? mergeQuoteRefreshRuns(accumulated, missedRun) : missedRun
      }
    }
  }

  return accumulated
}
