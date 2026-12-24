import type { Router } from 'vue-router'

export type QuoteAssetDomain = 'funds' | 'stocks' | 'gold'

export interface QuoteRefreshChangeShape {
  scope?: string | null
  coveredScopes?: unknown
  updated?: unknown
  confirmedBuys?: unknown
  businessChanged?: unknown
  statusChanged?: unknown
  missedStatusChange?: unknown
  items?: unknown
}

const cooldownMs = 60_000
const lastAttempts = new WeakMap<Router, Partial<Record<'stocks' | 'gold', number>>>()

export function claimQuoteRefresh(router: Router, asset: 'stocks' | 'gold'): boolean {
  const attempts = lastAttempts.get(router) ?? {}
  const now = Date.now()
  const previous = attempts[asset]
  if (previous !== undefined && now - previous < cooldownMs) return false
  attempts[asset] = now
  lastAttempts.set(router, attempts)
  return true
}

export function quoteRefreshHasBusinessChanges(run: QuoteRefreshChangeShape | null | undefined): boolean {
  if (!run || typeof run !== 'object') return false
  return run.businessChanged === true
    || (typeof run.updated === 'number' && run.updated > 0)
    || (typeof run.confirmedBuys === 'number' && run.confirmedBuys > 0)
}

export function quoteRefreshCoveredScopes(run: QuoteRefreshChangeShape | null | undefined): QuoteAssetDomain[] {
  if (!run || typeof run !== 'object') return []
  if (Array.isArray(run.coveredScopes)) {
    const valid = run.coveredScopes.filter((scope): scope is QuoteAssetDomain =>
      scope === 'funds' || scope === 'stocks' || scope === 'gold')
    return [...new Set(valid)]
  }
  if (run.scope === 'all') return ['funds', 'gold', 'stocks']
  if (run.scope === 'funds' || run.scope === 'stocks' || run.scope === 'gold') return [run.scope]
  return []
}

export function quoteRefreshStatusChangedDomains(run: QuoteRefreshChangeShape | null | undefined): QuoteAssetDomain[] {
  if (!run || typeof run !== 'object' || run.statusChanged !== true) return []
  if (run.missedStatusChange === true) return ['funds', 'gold', 'stocks']
  if (!Array.isArray(run.items)) return ['funds', 'gold', 'stocks']
  const domains = new Set<QuoteAssetDomain>()
  for (const item of run.items) {
    if (!item || typeof item !== 'object') continue
    const entry = item as { assetType?: unknown; statusChanged?: unknown }
    if (entry.statusChanged !== true) continue
    if (entry.assetType === 'fund') domains.add('funds')
    else if (entry.assetType === 'stock') domains.add('stocks')
    else if (entry.assetType === 'gold') domains.add('gold')
  }
  if (domains.size > 0) return [...domains]
  const covered = quoteRefreshCoveredScopes(run)
  return covered.length > 0 ? covered : ['funds', 'gold', 'stocks']
}

export function quoteRefreshHasStatusChanges(
  run: QuoteRefreshChangeShape | null | undefined,
  assetType?: 'fund' | 'stock' | 'gold'
): boolean {
  if (!run || typeof run !== 'object' || run.statusChanged !== true) return false
  if (!assetType) return true
  const domain: QuoteAssetDomain = assetType === 'fund' ? 'funds' : assetType === 'stock' ? 'stocks' : 'gold'
  return quoteRefreshStatusChangedDomains(run).includes(domain)
}
