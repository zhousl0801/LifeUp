import Decimal from 'decimal.js'
import type { StockMarket, StockPosition } from '../types/stock'
import { addAmounts, calculatePercent, sumAmounts } from './format'

export const stockMarketLabels: Record<StockMarket, string> = {
  shanghai: '沪市',
  shenzhen: '深市',
  beijing: '北交所'
}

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

export function sortStockPositions(positions: StockPosition[], order: 'value' | 'code') {
  const compareCode = (first: StockPosition, second: StockPosition) =>
    first.code.localeCompare(second.code)
    || first.market.localeCompare(second.market)
    || first.id.localeCompare(second.id)

  if (order === 'code') return [...positions].sort(compareCode)

  return [...positions].sort((first, second) => second.value - first.value || compareCode(first, second))
}

export type StockPnlSortOrder = 'desc' | 'asc' | 'code'

export function sortStockPositionsByProfit(positions: StockPosition[], order: StockPnlSortOrder) {
  const compareCode = (first: StockPosition, second: StockPosition) =>
    first.code.localeCompare(second.code)
    || first.market.localeCompare(second.market)
    || first.id.localeCompare(second.id)

  if (order === 'code') return [...positions].sort(compareCode)

  return [...positions].sort((first, second) => {
    const diff = order === 'desc'
      ? positionTotalProfit(second) - positionTotalProfit(first)
      : positionTotalProfit(first) - positionTotalProfit(second)
    return diff || compareCode(first, second)
  })
}

export function summarizeStockPnl(positions: StockPosition[]) {
  let activeCount = 0
  let closedCount = 0
  let winCount = 0
  let lossCount = 0
  let bestPosition: StockPosition | null = null
  let bestProfit = 0
  let worstPosition: StockPosition | null = null
  let worstProfit = 0

  for (const position of positions) {
    if (position.shares > 0) {
      activeCount += 1
    } else {
      closedCount += 1
    }

    const profit = positionTotalProfit(position)
    if (profit > 0) {
      winCount += 1
      if (!bestPosition || profit > bestProfit) {
        bestPosition = position
        bestProfit = profit
      }
    } else if (profit < 0) {
      lossCount += 1
      if (!worstPosition || profit < worstProfit) {
        worstPosition = position
        worstProfit = profit
      }
    }
  }

  const totalCount = positions.length
  return {
    totalCount,
    activeCount,
    closedCount,
    winCount,
    lossCount,
    winRate: totalCount > 0 ? calculatePercent(winCount, totalCount) : null,
    bestPosition,
    worstPosition
  }
}
