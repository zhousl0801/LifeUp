import Decimal from 'decimal.js'
import type { StockMarket, StockPosition } from '../types/stock'
import { addAmounts, calculatePercent, sumAmounts } from './format'

export const stockMarketLabels: Record<StockMarket, string> = {
  shanghai: '沪市',
  shenzhen: '深市',
  beijing: '北交所'
}

export const stockMarketShortLabels: Record<StockMarket, string> = {
  shanghai: '沪',
  shenzhen: '深',
  beijing: '北'
}

export type StockSort = 'value' | 'today' | 'profit' | 'rate' | 'code'
export type StockGrouping = 'market' | 'type' | 'all'

export const StockLotSize = 100
// 持仓字段与 StockPosition.MaximumShares 对齐。
const MaximumStockShares = 1_000_000_000
const stockSharesPattern = /^\d+$/

export function parseStockShares(value: string, allowZero = false): number | null {
  if (!stockSharesPattern.test(value)) return null
  const shares = Number(value)
  if (shares > MaximumStockShares || shares % StockLotSize !== 0 || (!allowZero && shares === 0)) return null
  return shares
}

export function stockSharesError(value: string, allowZero = false): string {
  if (!value.trim() || parseStockShares(value, allowZero) !== null) return ''
  if (stockSharesPattern.test(value) && Number(value) > MaximumStockShares) return '股票数量不能超过 10 亿股'
  return allowZero ? '持有数量须为 100 股的整数倍，清仓可填 0' : '股票数量须为 100 股的整数倍'
}

export function stockTradeGross(shares: number, price: number): Decimal {
  return new Decimal(shares).times(price).toDecimalPlaces(2, Decimal.ROUND_HALF_EVEN)
}

export function stockSellQuantity(shares: number, fraction: 0.25 | 0.5 | 1): string | null {
  const total = new Decimal(shares)
  if (fraction === 1) {
    const quantity = total.toFixed()
    return parseStockShares(quantity) === null ? null : quantity
  }

  const quantity = total.times(fraction).div(StockLotSize).floor().times(StockLotSize)
  return quantity.gt(0) && quantity.lt(total) ? quantity.toFixed() : null
}

export function positionTotalProfit(position: StockPosition): number {
  return addAmounts(position.holdingProfit, position.realizedProfit)
}

export function positionTotalRate(position: StockPosition): number | null {
  return calculatePercent(positionTotalProfit(position), position.cost)
}

export function validStockQuoteDate(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value.startsWith('0000')) return false
  const parsed = new Date(value)
  return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value
}

export function latestStockQuoteDate(positions: StockPosition[]): string | null {
  return positions.reduce<string | null>((latest, position) => {
    const date = position.priceDate
    return position.todayProfit !== null && validStockQuoteDate(date) && (!latest || date > latest)
      ? date
      : latest
  }, null)
}

function alignedTodayProfit(position: StockPosition, date: string | null): number | null {
  return position.priceDate === date ? position.todayProfit : null
}

export function summarizeStockQuotes(positions: StockPosition[], date: string | null) {
  const profits = positions.flatMap((position) => {
    const profit = alignedTodayProfit(position, date)
    return profit === null ? [] : [profit]
  })

  return {
    todayProfit: profits.length ? sumAmounts(profits) : null,
    partialQuotes: profits.length < positions.length
  }
}

export function sortStockPositions(positions: StockPosition[], sort: StockSort, date: string | null) {
  const compareCode = (first: StockPosition, second: StockPosition) =>
    first.code.localeCompare(second.code)
    || first.market.localeCompare(second.market)
    || first.id.localeCompare(second.id)

  if (sort === 'code') return [...positions].sort(compareCode)

  const sortValue = {
    value: (position: StockPosition) => position.value,
    today: (position: StockPosition) => alignedTodayProfit(position, date),
    profit: positionTotalProfit,
    rate: positionTotalRate
  }[sort]

  return [...positions].sort((first, second) => {
    const firstValue = sortValue(first)
    const secondValue = sortValue(second)
    if (firstValue === null) return secondValue === null ? compareCode(first, second) : 1
    if (secondValue === null) return -1
    return secondValue - firstValue || compareCode(first, second)
  })
}

function isExchangeFund(position: StockPosition): boolean {
  if (position.market === 'shanghai') return /^5\d{5}$/.test(position.code)
  return position.market === 'shenzhen' && /^(15|16|18)\d{4}$/.test(position.code)
}

export function groupStockPositions(positions: StockPosition[], grouping: StockGrouping, date: string | null) {
  const group = (label: string, items: StockPosition[]) => ({
    label,
    positions: items,
    value: sumAmounts(items.map((position) => position.value)),
    ...summarizeStockQuotes(items, date)
  })

  if (grouping === 'all') return [group('全部持仓', positions)]
  if (grouping === 'type') {
    return [
      group('场内基金', positions.filter(isExchangeFund)),
      group('A 股', positions.filter((position) => !isExchangeFund(position)))
    ].filter((item) => item.positions.length)
  }
  return (['shanghai', 'shenzhen', 'beijing'] as const)
    .map((market) => group(stockMarketLabels[market], positions.filter((position) => position.market === market)))
    .filter((item) => item.positions.length)
}
