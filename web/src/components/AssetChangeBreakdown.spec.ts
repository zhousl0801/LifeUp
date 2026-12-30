import { flushPromises, mount } from '@vue/test-utils'
import { expect, test } from 'vitest'
import AssetChangeBreakdown from './AssetChangeBreakdown.vue'
import type { MonthChange } from '../types/ledger'

function dayChange(): MonthChange {
  return {
    from: '2026-12-23',
    to: '2026-12-24',
    totalChange: 1100,
    livingSurplus: 380,
    providentDeposit: 1000,
    investmentProfit: -305,
    reconciliationDifference: 25,
    isComplete: true,
    notes: [],
    assetChanges: [],
    comparableChange: 1100,
    comparableBase: 25000,
    addedRecords: 2000,
    marketValueChange: -305,
    netDeposit: 1405,
    hasComparableData: true,
    dayBreakdown: {
      cashIncome: 500,
      cashExpense: 120,
      providentDeposit: 1000,
      fund: { profit: 200, previousValue: 1000, currentValue: 1200, cashTransfer: 0, openingValue: 0, adjustment: 0 },
      stock: { profit: -5, previousValue: 0, currentValue: 3000, cashTransfer: -1005, openingValue: 2000, adjustment: 0 },
      gold: { profit: -500, previousValue: 9000, currentValue: 8500, cashTransfer: 0, openingValue: 0, adjustment: 0 },
      cashAdjustment: 25,
      holdingAdjustment: 0,
      otherDifference: 0
    }
  }
}

function mountBreakdown(overrides: Record<string, unknown> = {}) {
  return mount(AssetChangeBreakdown, {
    attachTo: document.body,
    props: {
      scope: 'day',
      change: dayChange(),
      displayedChange: 1100,
      changePercent: 4.4,
      priorFundDisclosure: null,
      priorStockProfit: null,
      overviewStale: false,
      updateDate: '2026-12-24',
      overviewStartDate: '2026-01-01',
      today: '2026-12-24',
      amountsMasked: false,
      ...overrides
    }
  })
}

test('summary hides zero and unavailable rows while the complete view retains them', async () => {
  const change = dayChange()
  change.dayBreakdown = {
    ...change.dayBreakdown!,
    cashIncome: 0,
    cashExpense: 0,
    providentDeposit: 0,
    stock: null,
    gold: { profit: 0, previousValue: 100, currentValue: 100, cashTransfer: 0, openingValue: 0, adjustment: 0 },
    cashAdjustment: 0
  }
  const view = mountBreakdown({ change })

  expect(view.get('.change-summary').text()).toContain('基金盈亏')
  expect(view.get('.change-summary').text()).not.toContain('现金收入')
  expect(view.get('.change-summary').text()).not.toContain('股票盈亏')
  expect(view.get('.change-summary').text()).not.toContain('贵金属盈亏')

  await view.get('.all-entry').trigger('click')
  await flushPromises()
  expect(view.get('.change-all').text()).toContain('现金收入')
  expect(view.get('.change-all').text()).toContain('股票盈亏')
  expect(view.get('.change-all').text()).toContain('贵金属盈亏')
  expect(view.get('.change-all').text()).toContain('新增记录（不计入变化）')
  view.unmount()
})

test('single-item detail shows only the selected investment calculation and returns to summary', async () => {
  const view = mountBreakdown()
  await view.get('[data-focus-key="fund"]').trigger('click')
  await flushPromises()

  const detail = view.get('.change-detail')
  expect(detail.text()).toContain('基金盈亏')
  expect(detail.text()).toContain('今日估值1,200.00')
  expect(detail.text()).toContain('扣除昨日估值−1,000.00')
  expect(detail.text()).not.toContain('股票盈亏')
  expect(detail.text()).not.toContain('现金收入')
  expect(detail.get('.calculation-notes').attributes('open')).toBeUndefined()

  await detail.get('.calculation-notes summary').trigger('click')
  expect(detail.get('.calculation-notes').attributes('open')).toBeDefined()
  expect(detail.text()).toContain('对比今日与昨日估值')
  await detail.get('.back-link').trigger('click')
  await flushPromises()
  expect(view.find('.change-summary').exists()).toBe(true)
  view.unmount()
})

test('prior disclosures remain visible in summary and retain their dates and coverage in all details', async () => {
  const view = mountBreakdown({
    displayedChange: 1080,
    priorFundDisclosure: { date: '2026-12-22', profit: -20, covered: 2, total: 3, complete: false },
    priorStockProfit: { date: '2026-12-23', profit: 50, complete: false }
  })
  expect(view.get('.change-summary').text()).toContain('最近已披露基金收益−20.00')
  expect(view.get('.change-summary').text()).toContain('最近交易日股票盈亏+50.00')

  await view.get('.all-entry').trigger('click')
  await flushPromises()
  expect(view.get('.fund-disclosure time').attributes('datetime')).toBe('2026-12-22')
  expect(view.get('.fund-disclosure').text()).toContain('2/3 只已披露')
  expect(view.get('.stock-disclosure').text()).toContain('部分持仓缺少行情，盈亏为估算')
  expect(view.get('.breakdown-total b').text()).toBe('+1,080.00')
  view.unmount()
})

test('detail opened from the complete view returns to the complete view', async () => {
  const view = mountBreakdown()
  await view.get('.all-entry').trigger('click')
  await flushPromises()
  await view.get('.change-all [data-focus-key="stock"]').trigger('click')
  await flushPromises()
  expect(view.get('.change-detail').text()).toContain('股票盈亏')
  expect(view.get('.change-detail').text()).toContain('扣除新增录入−2,000.00')
  expect(view.get('.back-link').text()).toContain('返回全部明细')

  await view.get('.back-link').trigger('click')
  await flushPromises()
  expect(view.find('.change-all').exists()).toBe(true)
  view.unmount()
})

test('masking hides every amount and disables calculation navigation', async () => {
  const view = mountBreakdown({ amountsMasked: true })
  expect(view.find('button[data-focus-key="fund"]').exists()).toBe(false)
  expect(view.get('.change-summary').text()).not.toMatch(/1,100\.00|1,200\.00|2,000\.00/)
  expect(view.get('.summary-total b').text()).toBe('••••')

  await view.get('.all-entry').trigger('click')
  await flushPromises()
  expect(view.get('.change-all').text()).not.toMatch(/1,100\.00|1,200\.00|2,000\.00|1,005\.00/)
  expect(view.get('.breakdown-total b').text()).toBe('••••')
  view.unmount()
})

test('new change data resets an open detail to the summary', async () => {
  const view = mountBreakdown()
  await view.get('[data-focus-key="fund"]').trigger('click')
  await flushPromises()
  expect(view.find('.change-detail').exists()).toBe(true)

  await view.setProps({ change: { ...dayChange(), comparableChange: 1200 } })
  await flushPromises()
  expect(view.find('.change-summary').exists()).toBe(true)
  view.unmount()
})

function monthChange(overrides: Partial<MonthChange> = {}): MonthChange {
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

test('monthly summary explains the gap vs living surplus and keeps netDeposit in the secondary view', async () => {
  const view = mountBreakdown({
    scope: 'month',
    change: monthChange(),
    displayedChange: 9600,
    changePercent: 9.6
  })

  expect(view.get('.summary-comparison').text()).toBe('比本月生活结余多 1,200.00 元')
  const rows = view.findAll('.change-summary .breakdown-row').map((row) => row.text())
  expect(rows).toEqual([
    '生活结余+8,400.00',
    '公积金缴存+1,600.00',
    '市值变动−400.00'
  ])
  expect(view.get('.change-summary').text()).not.toContain('核对差额')
  expect(view.get('.summary-subtotal').text()).toBe('合计+9,600.00')

  await view.get('.all-entry').trigger('click')
  await flushPromises()
  expect(view.get('.change-all').text()).toContain('净存入·转账+10,000.00')
  expect(view.get('.change-all').text()).toContain('市值变动−400.00')
  expect(view.get('.change-all').text()).toContain('只比较上月末和今天都已记录的资产')
  view.unmount()
})

test('monthly summary includes non-zero reconciliation difference and falls back when new records prevent splitting', async () => {
  const reconciled = mountBreakdown({
    scope: 'month',
    change: monthChange({
      reconciliationDifference: -50,
      netDeposit: 9950,
      comparableChange: 9550,
      totalChange: 9550
    }),
    displayedChange: 9550,
    changePercent: 9.55
  })
  expect(reconciled.get('.change-summary').text()).toContain('核对差额−50.00')
  expect(reconciled.get('.summary-comparison').text()).toBe('比本月生活结余多 1,150.00 元')
  reconciled.unmount()

  const unsplittable = mountBreakdown({
    scope: 'month',
    change: monthChange({
      netDeposit: null,
      marketValueChange: null,
      addedRecords: 5000,
      assetChanges: [
        { assetType: 'cash', change: 8400, isNew: false },
        { assetType: 'fund', change: null, isNew: true }
      ]
    }),
    displayedChange: 9600,
    changePercent: 9.6
  })
  expect(unsplittable.find('.summary-comparison').exists()).toBe(false)
  expect(unsplittable.find('.summary-subtotal').exists()).toBe(false)
  expect(unsplittable.get('.change-summary').text()).toContain('新增记录（不计入变化）+5,000.00')
  unsplittable.unmount()
})

test('monthly masked drawer hides amounts, ratios, directions and implicit non-zero clues', async () => {
  const view = mountBreakdown({
    scope: 'month',
    change: monthChange({
      reconciliationDifference: 50,
      netDeposit: 10050,
      comparableChange: 9650,
      totalChange: 9650,
      addedRecords: 2000
    }),
    displayedChange: 9650,
    changePercent: 9.65,
    amountsMasked: true
  })

  const summary = view.get('.change-summary')
  expect(summary.find('.summary-comparison').exists()).toBe(false)
  expect(summary.text()).not.toMatch(/多|少|相同|8,400|1,600|400|9,650|9\.65%|核对差额|公积金缴存|新增记录/)
  expect(summary.findAll('.amount-gain, .amount-loss')).toHaveLength(0)
  expect(summary.get('.summary-total b').text()).toBe('••••')
  expect(summary.get('.summary-subtotal b').text()).toBe('••••')

  await view.get('.all-entry').trigger('click')
  await flushPromises()
  const all = view.get('.change-all')
  expect(all.text()).not.toMatch(/10,050|9,650|400|2,000|新增记录（不计入变化）/)
  expect(all.find('.new-record').exists()).toBe(false)
  expect(all.findAll('.amount-gain, .amount-loss')).toHaveLength(0)
  expect(all.get('.breakdown-total b').text()).toBe('••••')
  view.unmount()
})
