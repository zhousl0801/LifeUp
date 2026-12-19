import Decimal from 'decimal.js'
import type { GoldActivityType, GoldOverview } from '../types/gold'
import { divideUnitPrice } from './format'

// 比例成本可能在半分中点两侧只差约 1e-12 元，保留足够位数再取分。
const SettlementDecimal = Decimal.clone({ precision: 32 })
const publicQuoteSources = new Set(['eastmoney_sge', 'sge_delayed', 'icbc'])

export function effectiveGoldQuote(overview: GoldOverview | null) {
  if (!overview?.hasEffectiveQuote || overview.quote <= 0 || !overview.quoteDate) return null

  return {
    price: overview.quote,
    date: overview.quoteDate,
    isPublic: publicQuoteSources.has(overview.quoteSource ?? '')
  }
}

export function goldPositionValue(overview: GoldOverview): number {
  return new Decimal(overview.value).minus(overview.pendingArrivalAmount).toNumber()
}

export function goldPriceSpread(price: number, cost: number): number {
  return new Decimal(price).minus(cost).toNumber()
}

export const goldActivityFilters = [
  { key: 'all', label: '全部' },
  { key: 'buy', label: '买入' },
  { key: 'sell', label: '卖出' },
  { key: 'review', label: '核对与行情' }
] as const

export type GoldActivityFilter = (typeof goldActivityFilters)[number]['key']

export function matchesGoldActivity(type: GoldActivityType, filter: GoldActivityFilter): boolean {
  switch (filter) {
    case 'all': return true
    case 'buy': return type === 'buy'
    case 'sell': return type === 'sell' || type === 'sellPending' || type === 'sellArrival'
    case 'review': return type === 'correction' || type === 'quote'
  }
}

export function goldSellShortcuts(grams: number) {
  const full = new Decimal(grams)
  const fraction = (divisor: number) => {
    const quantity = full.div(divisor).toDecimalPlaces(4, Decimal.ROUND_DOWN)
    return quantity.lte(0) || quantity.gte(full) ? null : quantity.toString()
  }
  return [
    { label: '1/4', grams: fraction(4) },
    { label: '1/2', grams: fraction(2) },
    { label: '全部', grams: full.gt(0) ? full.toString() : null }
  ]
}

export function goldSellProfit(proceeds: number, grams: number, holding: GoldOverview): number {
  const cost = new SettlementDecimal(holding.cost)
  const settledCost = grams === holding.grams
    ? cost
    : cost.times(grams).div(holding.grams).toDecimalPlaces(2, Decimal.ROUND_HALF_EVEN)
  return new Decimal(proceeds).minus(settledCost).toNumber()
}

export interface GoldHoldingSnapshot {
  version: number
  grams: number
  cost: number
  unitCost: string
}

export function goldHoldingSnapshot(overview: GoldOverview): GoldHoldingSnapshot {
  const { version, grams, cost } = overview
  return { version, grams, cost, unitCost: divideUnitPrice(cost, grams) || '0' }
}

export function goldHoldingCost(grams: number, unitCost: number, snapshot: GoldHoldingSnapshot): number {
  if (grams === 0) return 0
  if (grams === snapshot.grams && new Decimal(unitCost).eq(snapshot.unitCost)) return snapshot.cost

  return new Decimal(grams).times(unitCost).toDecimalPlaces(2, Decimal.ROUND_HALF_UP).toNumber()
}
