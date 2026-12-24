import { apiRequest } from './client'
import {
  quoteRefreshHasBusinessChanges,
  quoteRefreshHasStatusChanges
} from '../utils/quoteRefresh'

export type QuoteRefreshScope = 'all' | 'funds' | 'gold' | 'stocks'

export interface QuoteRefreshItem {
  assetType: string
  positionId: string | null
  name: string
  code: string | null
  platform: string | null
  success: boolean
  updated: boolean
  attempts: number
  source: string | null
  price: number | null
  effectiveDate: string | null
  lastAttemptAt: string | null
  error: string | null
  statusChanged?: boolean
}

export interface QuoteRefreshRun {
  trigger: string
  scope: QuoteRefreshScope | null
  startedAt: string
  completedAt: string
  durationMs: number
  fundAttempted: number
  fundSucceeded: number
  fundFailed: number
  goldAttempted: number
  goldSucceeded: number
  goldFailed: number
  stockAttempted: number
  stockSucceeded: number
  stockFailed: number
  updated: number
  items: QuoteRefreshItem[]
  errors: string[]
  confirmedBuys?: number
  businessChanged?: boolean
  statusChanged?: boolean
  missedStatusChange?: boolean
  coveredScopes?: QuoteRefreshScope[]
  businessChangeVersion?: number
  statusChangeVersion?: number
}

export interface QuoteStatusItem {
  assetType: string
  positionId: string | null
  name: string
  code: string | null
  platform: string | null
  price: number | null
  priceDate: string | null
  lastAttemptAt: string | null
  lastSource: string | null
  lastError: string | null
  status: string
}

export interface QuoteStatus {
  schedulerEnabled: boolean
  intervalSeconds: number
  nextRunAt: string | null
  isRunning: boolean
  lastRun: QuoteRefreshRun | null
  items: QuoteStatusItem[]
  checkedAt: string
  businessChangeVersion?: number
  statusChangeVersion?: number
}

export { quoteRefreshHasBusinessChanges, quoteRefreshHasStatusChanges }

export function fetchQuoteStatus(): Promise<QuoteStatus> {
  return apiRequest<QuoteStatus>('/api/ledger/quotes/status', { cache: 'no-store' })
}

export function refreshQuotes(
  scope: QuoteRefreshScope,
  options?: { mode?: 'manual' | 'automatic' }
): Promise<QuoteRefreshRun> {
  return apiRequest<QuoteRefreshRun>('/api/ledger/quotes/refresh', {
    method: 'POST',
    timeoutMs: 60_000,
    body: JSON.stringify({ scope, ...options })
  })
}
