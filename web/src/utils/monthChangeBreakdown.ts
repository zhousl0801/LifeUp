import Decimal from 'decimal.js'
import { formatMoney } from './format'
import type { MonthChange } from '../types/ledger'

export interface MonthSplitRow {
  id: 'living-surplus' | 'provident-deposit' | 'market-value' | 'reconciliation-difference'
  label: string
  amount: number
}

export interface MonthChangeSplit {
  total: number
  livingSurplus: number
  providentComparable: boolean
  providentDeposit: number
  marketValueChange: number
  reconciliationDifference: number
  surplusComparisonText: string
  rows: MonthSplitRow[]
}

function toFiniteDecimal(value: number | null | undefined): Decimal | null {
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    return null
  }

  return new Decimal(value)
}

export function buildMonthChangeSplit(
  scope: 'day' | 'month',
  change: MonthChange,
  displayedChange: number | null
): MonthChangeSplit | null {
  if (scope !== 'month' || !change.hasComparableData) {
    return null
  }

  if (change.assetChanges.some((item) => item.isNew)) {
    return null
  }

  const total = toFiniteDecimal(displayedChange)
  const comparableChange = toFiniteDecimal(change.comparableChange)
  const livingSurplus = toFiniteDecimal(change.livingSurplus)
  const providentDeposit = toFiniteDecimal(change.providentDeposit)
  const marketValueChange = toFiniteDecimal(change.marketValueChange)
  const reconciliationDifference = toFiniteDecimal(change.reconciliationDifference)
  const netDeposit = toFiniteDecimal(change.netDeposit)

  if (
    total === null
    || comparableChange === null
    || livingSurplus === null
    || providentDeposit === null
    || marketValueChange === null
    || reconciliationDifference === null
    || netDeposit === null
  ) {
    return null
  }

  if (!total.eq(comparableChange)) {
    return null
  }

  const providentAsset = change.assetChanges.find((item) => item.assetType === 'providentFund')
  const providentComparable = Boolean(
    providentAsset
    && !providentAsset.isNew
    && providentAsset.change !== null
    && Number.isFinite(providentAsset.change)
  )

  const providentContribution = providentComparable ? providentDeposit : new Decimal(0)
  const expectedNetDeposit = livingSurplus.plus(providentContribution).plus(reconciliationDifference)
  if (!expectedNetDeposit.eq(netDeposit)) {
    return null
  }

  const expectedTotal = expectedNetDeposit.plus(marketValueChange)
  if (!expectedTotal.eq(total)) {
    return null
  }

  const surplusGap = total.minus(livingSurplus)
  const surplusComparisonText = surplusGap.isZero()
    ? '与本月生活结余相同'
    : surplusGap.isPositive()
      ? `比本月生活结余多 ${formatMoney(surplusGap)} 元`
      : `比本月生活结余少 ${formatMoney(surplusGap.abs())} 元`

  const rows: MonthSplitRow[] = [
    { id: 'living-surplus', label: '生活结余', amount: livingSurplus.toNumber() }
  ]

  if (providentComparable && !providentDeposit.isZero()) {
    rows.push({
      id: 'provident-deposit',
      label: '公积金缴存',
      amount: providentDeposit.toNumber()
    })
  }

  rows.push({ id: 'market-value', label: '市值变动', amount: marketValueChange.toNumber() })

  if (!reconciliationDifference.isZero()) {
    rows.push({
      id: 'reconciliation-difference',
      label: '核对差额',
      amount: reconciliationDifference.toNumber()
    })
  }

  return {
    total: total.toNumber(),
    livingSurplus: livingSurplus.toNumber(),
    providentComparable,
    providentDeposit: providentDeposit.toNumber(),
    marketValueChange: marketValueChange.toNumber(),
    reconciliationDifference: reconciliationDifference.toNumber(),
    surplusComparisonText,
    rows
  }
}
