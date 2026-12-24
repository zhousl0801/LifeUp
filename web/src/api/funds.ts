import type {
  BuyFundInput,
  ConfirmFundBuyInput,
  ConfirmFundSellInput,
  CreateFundPositionInput,
  FundGroup,
  FundMutationResult,
  FundOverview,
  FundQuoteRefreshResult,
  FundSellArrivalInput,
  FundSearchResult,
  FundPosition,
  SellFundInput,
  CorrectFundSharesInput
} from '../types/fund'
import type { FundReturn, FundReturnDay } from '../types/fundReturn'
import type { TrendRange } from '../types/trend'
import { apiRequest, refreshReadRequest } from './client'

export function fetchFundOverview(options?: { fresh?: boolean }): Promise<FundOverview> {
  return options?.fresh
    ? refreshReadRequest<FundOverview>('/api/ledger/funds')
    : apiRequest<FundOverview>('/api/ledger/funds')
}

export function fetchFundGroups(): Promise<FundGroup[]> {
  return apiRequest<FundGroup[]>('/api/ledger/fund-groups')
}

export function searchFunds(query: string): Promise<FundSearchResult[]> {
  return apiRequest<FundSearchResult[]>(`/api/ledger/funds/search?query=${encodeURIComponent(query)}`)
}

export function createFundGroup(name: string): Promise<FundGroup> {
  return apiRequest<FundGroup>('/api/ledger/fund-groups', {
    method: 'POST',
    body: JSON.stringify({ name })
  })
}

export function renameFundGroup(groupId: string, name: string): Promise<FundGroup> {
  return apiRequest<FundGroup>(`/api/ledger/fund-groups/${encodeURIComponent(groupId)}`, {
    method: 'PUT',
    body: JSON.stringify({ name })
  })
}

export function deleteFundGroup(groupId: string): Promise<void> {
  return apiRequest<void>(`/api/ledger/fund-groups/${encodeURIComponent(groupId)}`, {
    method: 'DELETE'
  })
}

export function assignFundGroup(positionId: string, groupId: string | null): Promise<{ groupId: string | null; positionIds: string[] }> {
  return apiRequest(`/api/ledger/fund-groups/positions/${encodeURIComponent(positionId)}`, {
    method: 'PUT',
    body: JSON.stringify({ groupId })
  })
}

export function fetchFundReturns(
  range: TrendRange,
  groupId: string | null,
  ungrouped: boolean
): Promise<FundReturn> {
  const params = new URLSearchParams({ range })

  if (groupId) {
    params.set('groupId', groupId)
  } else if (ungrouped) {
    params.set('ungrouped', 'true')
  }

  return apiRequest<FundReturn>(`/api/ledger/funds/returns?${params.toString()}`)
}

export function fetchFundReturnDay(
  date: string,
  groupId: string | null,
  ungrouped: boolean
): Promise<FundReturnDay> {
  const params = new URLSearchParams({ date })

  if (groupId) {
    params.set('groupId', groupId)
  } else if (ungrouped) {
    params.set('ungrouped', 'true')
  }

  return apiRequest<FundReturnDay>(`/api/ledger/funds/returns/day?${params.toString()}`)
}

export function createFundPosition(input: CreateFundPositionInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>('/api/ledger/funds/positions', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function buyFund(input: BuyFundInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>('/api/ledger/funds/buys', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function setFundPriorRealizedProfit(
  positionId: string,
  input: { amount: number; note: string; requestId: string }
): Promise<FundPosition> {
  return apiRequest<FundPosition>(
    `/api/ledger/funds/positions/${encodeURIComponent(positionId)}/prior-realized-profit`,
    {
      method: 'POST',
      body: JSON.stringify(input)
    }
  )
}

export function confirmFundBuy(transactionId: string, input: ConfirmFundBuyInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>(`/api/ledger/funds/buys/${encodeURIComponent(transactionId)}/confirm`, {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function cancelFundPending(transactionId: string, requestId: string): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>(`/api/ledger/funds/pending/${encodeURIComponent(transactionId)}/cancel`, {
    method: 'POST',
    body: JSON.stringify({ requestId })
  })
}

export function correctFundShares(input: CorrectFundSharesInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>('/api/ledger/funds/positions/correct-shares', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function sellFund(input: SellFundInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>('/api/ledger/funds/sells', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function confirmFundSell(transactionId: string, input: ConfirmFundSellInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>(`/api/ledger/funds/sells/${encodeURIComponent(transactionId)}/confirm`, {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function arriveFundSell(transactionId: string, input: FundSellArrivalInput): Promise<FundMutationResult> {
  return apiRequest<FundMutationResult>(`/api/ledger/funds/sells/${encodeURIComponent(transactionId)}/arrival`, {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function refreshFundQuote(positionId: string): Promise<FundQuoteRefreshResult> {
  return apiRequest<FundQuoteRefreshResult>(`/api/ledger/funds/${encodeURIComponent(positionId)}/quote/refresh`, {
    method: 'POST'
  })
}

export type ExposureMode = 'full' | 'latest'
export type ExposureMarket = 'cn' | 'hk' | 'us' | 'overseas' | 'unknown'
export type ExposureOverlapRelation = 'overlap' | 'sameBenchmark' | 'sameDisplayGroup'

export interface ExposureSource {
  benchmark?: string | null
  fund: string
  code: string
  date: string | null
  percent: number
  amount: number
}

export interface ExposureItem {
  kind: 'index' | 'stock'
  key: string
  name: string
  market: ExposureMarket
  amount: number
  sources: ExposureSource[]
}

export interface ExposureMaxItem {
  kind: 'index' | 'stock'
  key: string
  name: string
  market: ExposureMarket
  amount: number
  percent: number
}

export interface ExposureMetrics {
  coveredPercent: number
  top10Amount: number
  top10Percent: number
  maxItem: ExposureMaxItem | null
  overlapAmount: number
  overlapPercent: number
  overlapItemCount: number
}

export interface ExposureMarketBucket {
  market: ExposureMarket
  amount: number
  percent: number
  itemCount: number
}

export interface ExposureOverlapFund {
  fund: string
  code: string
  date: string | null
  benchmark?: string | null
}

export interface ExposureOverlapItem {
  kind: 'index' | 'stock'
  key: string
  name: string
  market: ExposureMarket
  percentA: number
  percentB: number
  minPercent: number
}

export interface ExposureOverlapPair {
  relation: ExposureOverlapRelation
  fundA: ExposureOverlapFund
  fundB: ExposureOverlapFund
  overlapPercent: number | null
  sharedCount: number
  sharedItems: ExposureOverlapItem[]
}

export interface ExposureReport {
  fund: string
  code: string
  date: string
  count: number
  percent: number
  documentId?: string | null
  fromPdf: boolean
}

export interface ExposureWarning {
  fund: string
  code: string
  reason: string
}

export interface FundExposure {
  mode: ExposureMode
  reports: ExposureReport[]
  total: number
  uncovered: number
  items: ExposureItem[]
  warnings: ExposureWarning[]
  metrics: ExposureMetrics
  markets: ExposureMarketBucket[]
  overlaps: ExposureOverlapPair[]
}

export interface AllocationContributor {
  fund: string
  code: string
  date: string | null
  percent: number
  amount: number
}

export interface AssetAllocationBucket {
  key: string
  label: string
  amount: number
  percent: number
  contributors: AllocationContributor[]
}

export interface IndustryAllocationBucket {
  taxonomy: 'csrc' | 'gics'
  code: string
  name: string
  amount: number
  percent: number
  contributors: AllocationContributor[]
}

export interface IndustryAllocationSummary {
  disclosedFundCount: number
  disclosedAmount: number
  disclosedPercent: number
  indexExcludedAmount: number
  indexExcludedPercent: number
  csrc: IndustryAllocationBucket[]
  gics: IndustryAllocationBucket[]
}

export interface FundAllocation {
  total: number
  hasLeverage: boolean
  totalExposurePercent: number
  assets: AssetAllocationBucket[]
  industries: IndustryAllocationSummary
  warnings: ExposureWarning[]
}

export function fetchFundExposure(ids: Set<string>, signal: AbortSignal, mode: ExposureMode) {
  return apiRequest<FundExposure>(`/api/ledger/funds/exposure?mode=${mode}`, {
    method: 'POST',
    body: JSON.stringify([...ids]),
    signal
  })
}

export function fetchFundAllocation(ids: Set<string>, signal: AbortSignal) {
  return apiRequest<FundAllocation>('/api/ledger/funds/exposure/allocation', {
    method: 'POST',
    body: JSON.stringify([...ids]),
    signal
  })
}
