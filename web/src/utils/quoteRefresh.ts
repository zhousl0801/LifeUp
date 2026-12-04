import type { Router } from 'vue-router'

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
