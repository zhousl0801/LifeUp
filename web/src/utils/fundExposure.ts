import Decimal from 'decimal.js'
import type {
  AssetAllocationBucket,
  ExposureItem,
  ExposureMarket,
  ExposureMode,
  IndustryAllocationBucket
} from '../api/funds'

export type ExposureDetail =
  | { kind: 'methodology' }
  | { kind: 'item'; item: ExposureItem; total: number }
  | {
      kind: 'market'
      market: ExposureMarket
      items: ExposureItem[]
      total: number
      amount: number
      percent: number
    }
  | { kind: 'asset'; bucket: AssetAllocationBucket }
  | { kind: 'industry'; bucket: IndustryAllocationBucket }

export const marketLabels: Record<ExposureMarket, string> = {
  cn: 'A股',
  hk: '港股',
  us: '美股',
  overseas: '海外其他',
  unknown: '暂未识别'
}

export function marketLabel(market: ExposureMarket): string {
  return marketLabels[market] ?? marketLabels.unknown
}

export function formatExposurePercent(value: number): string {
  return `${new Decimal(value).toFixed(2)}%`
}

export function calcExposurePercent(amount: number, total: number): number {
  if (total <= 0) {
    return 0
  }

  return new Decimal(amount).mul(100).div(total).toDecimalPlaces(2, Decimal.ROUND_HALF_UP).toNumber()
}

export function formatExposureRatio(amount: number, total: number): string {
  if (total <= 0) {
    return '0.00%'
  }

  return `${new Decimal(amount).mul(100).div(total).toFixed(2)}%`
}

export function periodLabel(date: string, mode: ExposureMode): string {
  if (mode === 'latest') {
    return date
  }

  return date.slice(0, 4) + (date.endsWith('06-30') ? ' 年半年报' : ' 年年报')
}

export function displayTicker(key: string): string {
  return key.replace(/^unlisted:.*?\./, '').replace(/^(?:\d+|BBG)\./, '')
}

export function escapeTooltipText(value: string): string {
  return value
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;')
}
