import Decimal from 'decimal.js'
import type { ProvidentActivity } from '../types/provident'

export function shiftProvidentMonth(month: string, offset: number): string {
  const year = Number(month.slice(0, 4))
  const index = year * 12 + Number(month.slice(5)) - 1 + offset
  return `${String(Math.floor(index / 12)).padStart(4, '0')}-${String(index % 12 + 1).padStart(2, '0')}`
}

export function exceedsProvidentBalance(withdrawal: number, balance: number, pendingDeposit: number): boolean {
  return new Decimal(withdrawal).greaterThan(new Decimal(balance).plus(pendingDeposit))
}

export const providentActivities: Record<ProvidentActivity['type'], { title: string; note: string }> = {
  opening: { title: '起始公积金', note: '已有余额' },
  deposit: { title: '缴存', note: '' },
  withdrawal: { title: '提取', note: '公积金转入现金' }
}
