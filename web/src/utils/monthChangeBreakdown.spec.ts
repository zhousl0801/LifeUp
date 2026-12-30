import { expect, test } from 'vitest'
import { buildMonthChangeSplit } from './monthChangeBreakdown'
import type { MonthChange } from '../types/ledger'

function baseMonthChange(overrides: Partial<MonthChange> = {}): MonthChange {
  return {
    from: '2026-12-01',
    to: '2026-12-30',
    totalChange: 9600,
    livingSurplus: 8400,
    providentDeposit: 1600,
    investmentProfit: -400,
    reconciliationDifference: 0,
    isComplete: true,
    notes: [],
    assetChanges: [
      { assetType: 'cash', change: 8400, isNew: false },
      { assetType: 'providentFund', change: 1600, isNew: false },
      { assetType: 'fund', change: -400, isNew: false }
    ],
    comparableChange: 9600,
    comparableBase: 100000,
    addedRecords: 0,
    marketValueChange: -400,
    netDeposit: 10000,
    hasComparableData: true,
    ...overrides
  }
}

test('splits comparable monthly change with provident deposit and omits zero reconciliation difference', () => {
  const result = buildMonthChangeSplit('month', baseMonthChange(), 9600)
  expect(result).not.toBeNull()
  expect(result?.surplusComparisonText).toBe('比本月生活结余多 1,200.00 元')
  expect(result?.total).toBe(9600)
  expect(result?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 8400 },
    { id: 'provident-deposit', label: '公积金缴存', amount: 1600 },
    { id: 'market-value', label: '市值变动', amount: -400 }
  ])
})

test('includes non-zero reconciliation differences and handles decimal precision via decimal.js', () => {
  const result = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 0.1,
    providentDeposit: 0.2,
    reconciliationDifference: -0.05,
    netDeposit: 0.25,
    marketValueChange: 0.05,
    comparableChange: 0.3,
    totalChange: 0.3
  }), 0.3)

  expect(result?.surplusComparisonText).toBe('比本月生活结余多 0.20 元')
  expect(result?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 0.1 },
    { id: 'provident-deposit', label: '公积金缴存', amount: 0.2 },
    { id: 'market-value', label: '市值变动', amount: 0.05 },
    { id: 'reconciliation-difference', label: '核对差额', amount: -0.05 }
  ])
})

test('formats less-than, equal, zero and negative monthly comparisons accurately', () => {
  const less = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 200,
    providentDeposit: 0,
    reconciliationDifference: 0,
    netDeposit: 200,
    marketValueChange: -700,
    comparableChange: -500
  }), -500)
  expect(less?.surplusComparisonText).toBe('比本月生活结余少 700.00 元')
  expect(less?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 200 },
    { id: 'market-value', label: '市值变动', amount: -700 }
  ])

  const bothNegative = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: -500,
    providentDeposit: 0,
    reconciliationDifference: 0,
    netDeposit: -500,
    marketValueChange: 300,
    comparableChange: -200
  }), -200)
  expect(bothNegative?.surplusComparisonText).toBe('比本月生活结余多 300.00 元')

  const equalZero = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 0,
    providentDeposit: 0,
    reconciliationDifference: 0,
    netDeposit: 0,
    marketValueChange: 0,
    comparableChange: 0
  }), 0)
  expect(equalZero?.surplusComparisonText).toBe('与本月生活结余相同')
  expect(equalZero?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 0 },
    { id: 'market-value', label: '市值变动', amount: 0 }
  ])
})

test('handles non-comparable provident fund strictly according to netDeposit口径', () => {
  const excludedWithZero = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 5000,
    providentDeposit: 0,
    netDeposit: 5000,
    marketValueChange: 200,
    comparableChange: 5200,
    assetChanges: [
      { assetType: 'cash', change: 5000, isNew: false },
      { assetType: 'providentFund', change: null, isNew: false }
    ]
  }), 5200)
  expect(excludedWithZero?.providentComparable).toBe(false)
  expect(excludedWithZero?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 5000 },
    { id: 'market-value', label: '市值变动', amount: 200 }
  ])

  const excludedWithDeposit = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 5000,
    providentDeposit: 1600,
    netDeposit: 5000,
    marketValueChange: 200,
    comparableChange: 5200,
    assetChanges: [
      { assetType: 'cash', change: 5000, isNew: false },
      { assetType: 'providentFund', change: null, isNew: false }
    ]
  }), 5200)
  expect(excludedWithDeposit?.providentComparable).toBe(false)
  expect(excludedWithDeposit?.rows).toEqual([
    { id: 'living-surplus', label: '生活结余', amount: 5000 },
    { id: 'market-value', label: '市值变动', amount: 200 }
  ])

  const inconsistent = buildMonthChangeSplit('month', baseMonthChange({
    livingSurplus: 5000,
    providentDeposit: 1600,
    netDeposit: 6600,
    marketValueChange: 200,
    comparableChange: 6800,
    assetChanges: [
      { assetType: 'cash', change: 5000, isNew: false },
      { assetType: 'providentFund', change: null, isNew: false }
    ]
  }), 6800)
  expect(inconsistent).toBeNull()
})

test('refuses to split for day scope, missing data, new assets, non-finite inputs, or mismatched totals', () => {
  expect(buildMonthChangeSplit('day', baseMonthChange(), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ hasComparableData: false }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ comparableChange: null }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ netDeposit: null }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ marketValueChange: null }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange(), null)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange(), 9599)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({
    assetChanges: [
      { assetType: 'cash', change: 8400, isNew: false },
      { assetType: 'providentFund', change: 1600, isNew: false },
      { assetType: 'fund', change: null, isNew: true }
    ],
    addedRecords: 5000
  }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ netDeposit: 9999 }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ marketValueChange: Number.NaN }), 9600)).toBeNull()
  expect(buildMonthChangeSplit('month', baseMonthChange({ livingSurplus: Number.POSITIVE_INFINITY }), 9600)).toBeNull()
})
