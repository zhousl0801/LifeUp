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
