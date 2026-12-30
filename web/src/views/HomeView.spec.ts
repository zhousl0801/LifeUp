import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import HomeView from './HomeView.vue'
import { ApiError, clearReadCache, readCachedSnapshot } from '../api/client'
import { QuoteRefreshFollowUpError } from '../composables/quoteRefresh'
import { useLedgerStore } from '../stores/ledger'
import { todayInBusinessTimeZone } from '../utils/format'
import { useMessages } from '../composables/useMessage'
import type { MonthChange } from '../types/ledger'
import type { AssetTrend } from '../types/trend'

const mocks = vi.hoisted(() => ({
  ledger: vi.fn(),
  badges: vi.fn(),
  funds: vi.fn(),
  trend: vi.fn(),
  dayChange: vi.fn(),
  change: vi.fn(),
  plans: vi.fn(),
  quotes: vi.fn(),
  startupPending: { current: null as Promise<unknown> | null },
  startupRegister: vi.fn(),
  replace: vi.fn()
}))

vi.mock('../api/badges', () => ({ fetchBadges: mocks.badges }))
vi.mock('../api/funds', () => ({ fetchFundOverview: mocks.funds }))
vi.mock('../api/categories', () => ({ fetchCategories: vi.fn().mockResolvedValue([]) }))

vi.mock('../api/ledger', () => ({
  fetchLedger: mocks.ledger,
  fetchAssetTrend: mocks.trend,
  fetchDayChange: mocks.dayChange,
  fetchMonthChange: mocks.change,
  updateAssetCoverage: vi.fn(),
  initializeLedger: vi.fn()
}))
vi.mock('../api/plans', () => ({ fetchPlanOverview: mocks.plans }))
vi.mock('../api/quotes', async importOriginal => ({
  ...await importOriginal<typeof import('../api/quotes')>(),
  refreshQuotes: mocks.quotes
}))
vi.mock('../composables/useStartup', () => ({
  useStartup: () => ({
    register: mocks.startupRegister,
    pendingQuotesRefresh: mocks.startupPending.current
  })
}))
vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  useRoute: () => ({ name: 'home', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: mocks.replace })
}))
vi.mock('../components/AssetTrendChart.vue', () => ({ default: { template: '<div class="chart-stub" />' } }))

const today = todayInBusinessTimeZone()

function shift(date: string, days: number): string {
  const value = new Date(`${date}T00:00:00Z`)
  value.setUTCDate(value.getUTCDate() + days)
  return value.toISOString().slice(0, 10)
}

function overview(startDate: string, overrides: Record<string, unknown> = {}) {
  return {
    id: 'ledger',
    currency: 'CNY',
    timeZone: 'Asia/Shanghai',
    startDate,
    asOfDate: today,
    isComplete: false,
    totalAssets: 355851.75,
    cash: { isConfigured: true, amount: 244685, note: '统一余额', notHeld: false },
    fund: { isConfigured: false, amount: null, note: '尚未录入', notHeld: false },
    providentFund: { isConfigured: true, amount: 100345, note: '本月暂无缴存', notHeld: false },
    gold: { isConfigured: true, amount: 10821.75, note: '持有 12.4948 克', notHeld: false },
    stock: { isConfigured: false, amount: null, note: '尚未录入', notHeld: false },
    month: { income: 0, expense: 0, surplus: 0, hasRecords: false },
    fundNotHeld: false,
    providentFundNotHeld: false,
    goldNotHeld: false,
    stockNotHeld: false,
    coverageComplete: false,
    ...overrides
  }
}

function point(date: string, overrides: Record<string, unknown>) {
  return {
    date,
    totalAssets: null,
    knownTotalAssets: 0,
    cash: null,
    provident: null,
    fundValue: null,
    fundPending: 0,
    fundPendingArrival: 0,
    goldValue: null,
    goldPendingArrival: 0,
    isComplete: false,
    hasCash: false,
    hasProvident: false,
    hasFunds: false,
    hasGold: false,
    ...overrides
  }
}

function trend(startDate: string): AssetTrend {
  return {
    range: 'month',
    from: startDate,
    to: today,
    notes: [],
    points: [
      point(startDate, { cash: 244685, knownTotalAssets: 244685, hasCash: true }),
      point(today, { cash: 244685, provident: 100345, goldValue: 10821.75, knownTotalAssets: 355851.75, hasCash: true, hasProvident: true, hasGold: true })
    ]
  }
}

const monthChange: MonthChange = {
  from: today,
  to: today,
  totalChange: null,
  livingSurplus: 0,
  providentDeposit: 0,
  investmentProfit: null,
  reconciliationDifference: 0,
  isComplete: false,
  notes: [],
  assetChanges: [
    { assetType: 'cash', change: 0, isNew: false },
    { assetType: 'providentFund', change: null, isNew: true },
    { assetType: 'fund', change: null, isNew: false },
    { assetType: 'gold', change: null, isNew: true }
  ],
  comparableChange: null,
  comparableBase: null,
  addedRecords: 111166.75,
  marketValueChange: null,
  netDeposit: null,
  hasComparableData: false
}

const { messages, clear } = useMessages()

beforeEach(() => {
  clear()
  vi.clearAllMocks()
  mocks.startupPending.current = null
  mocks.startupRegister.mockImplementation(async (read: Promise<unknown>) => {
    await read
    return () => mocks.startupPending.current
  })
  mocks.badges.mockResolvedValue({ version: 1, startDate: shift(today, -30), badges: [] })
  mocks.dayChange.mockResolvedValue(structuredClone(monthChange))
  mocks.change.mockResolvedValue(structuredClone(monthChange))
})

afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  clearReadCache()
  localStorage.clear()
})

test.each([
  { income: 300, expense: 200, incomeWidth: '60%', expenseWidth: '40%', dominant: undefined },
  { income: 400, expense: 100, incomeWidth: '80%', expenseWidth: '20%', dominant: 'income' },
  { income: 100, expense: 400, incomeWidth: '20%', expenseWidth: '80%', dominant: 'expense' },
  { income: 500, expense: 0, incomeWidth: '100%', expenseWidth: '0%', dominant: 'income' },
  { income: 0, expense: 500, incomeWidth: '0%', expenseWidth: '100%', dominant: 'expense' },
  { income: 0, expense: 0, incomeWidth: '0%', expenseWidth: '0%', dominant: undefined }
])('shows a shared monthly scale for income $income and expense $expense', async ({
  income, expense, incomeWidth, expenseWidth, dominant
}) => {
  const start = shift(today, -1)
  mocks.ledger.mockResolvedValue(overview(start, {
    month: { income, expense, surplus: income - expense, hasRecords: income + expense > 0 }
  }))
  mocks.trend.mockResolvedValue(trend(start))

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
  const card = view.get('.month-flow')
  const segments = card.findAll<HTMLElement>('.month-flow-segment')
  expect(segments.map((segment) => segment.element.style.width)).toEqual([incomeWidth, expenseWidth])
  expect(card.get('.month-flow-track').attributes('data-dominant')).toBe(dominant)
  expect(card.text()).toContain(`¥${income.toFixed(2)}`)
  expect(card.text()).toContain(`¥${expense.toFixed(2)}`)
  expect(card.get('.month-surplus').text()).toContain(Math.abs(income - expense).toFixed(2))
  expect(card.text()).not.toContain('查看账本')
  view.unmount()
})

test('shows recorded assets, no comparable month change and the seven-day trend gate', async () => {
  const start = shift(today, -1)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(view.find('.hero-label').text()).toContain('已记录资产')
  expect(view.find('.hero-change').text()).toContain('暂时算不出来')
  expect(view.find('.added-note').exists()).toBe(false)
  expect(view.find('.hero-meta').exists()).toBe(false)
  expect(view.find('.trend-panel h2').text()).toBe('资产趋势')
  expect(view.find('.trend-wait').text()).toContain('记录满 7 天后显示趋势')
  expect(view.find('.trend-wait').text()).toContain('已记录 1/7 天')
  const distribution = view.get('.distribution')
  expect(distribution.text()).not.toContain('管理')
  expect(view.text()).not.toContain('自动记账')
  expect(mocks.plans).not.toHaveBeenCalled()
  expect(distribution.get('[aria-label="现金资产"]').text()).not.toContain('68.8%')
  await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
  expect(distribution.get('[aria-label="现金资产"]').text()).toContain('68.8%')
  expect(distribution.get('[aria-label="基金资产"]').text()).toContain('暂未录入')
  expect(view.find('.chart-stub').exists()).toBe(false)
  view.unmount()
})

test('draws the daily asset totals once seven days are recorded', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start, {
    fund: { isConfigured: true, amount: 278788.02, note: '持有 1 只基金', notHeld: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(mocks.trend).toHaveBeenCalledWith('week')
  expect(view.find('.range-button.active').text()).toBe('近7天')
  expect(view.find('.chart-stub').exists()).toBe(true)
  expect(view.get('.chart-readout').text()).toContain('¥••••')
  expect(view.get('.hero-value').text()).toBe('¥••••')
  expect(view.get('.chart-readout').text()).toContain('已记录资产')
  expect(view.find('.distribution-head').exists()).toBe(false)
  const card = view.get('[aria-label="现金资产"]')
  const fundCard = view.get('[aria-label="基金资产"]')
  expect(card.get('.card-balance').text()).toBe('¥••••')
  expect(card.find('.card-visibility').exists()).toBe(false)
  await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
  expect(view.get('.hero-value').text()).toBe('¥355,851.75')
  expect(view.get('.chart-readout').text()).toContain('¥355,851.75')
  expect(card.get('.card-balance').text()).toBe('¥244,685.00')
  await view.get('.hero-amount button[aria-label="隐藏所有页面金额"]').trigger('click')
  expect(view.get('.hero-value').text()).toBe('¥••••')
  expect(view.get('.chart-readout').text()).toContain('¥••••')
  expect(card.get('.card-balance').text()).toBe('¥••••')
  expect(fundCard.get('.card-balance').text()).toBe('¥••••')
  await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
  expect(fundCard.get('.card-balance').text()).toBe('¥278,788.02')
  expect(view.find('.chart-note').exists()).toBe(false)
  expect(view.find('.trend-wait').exists()).toBe(false)
  view.unmount()
})

test('keeps the selected privacy state when returning to the overview', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))

  const pinia = createPinia()
  const mountHome = () => mount(HomeView, { global: { plugins: [pinia] } })
  const first = mountHome()
  await flushPromises()
  await first.get('button[aria-label="显示所有页面金额"]').trigger('click')
  first.unmount()

  const returned = mountHome()
  await flushPromises()
  expect(returned.get('.hero-value').text()).toBe('¥355,851.75')
  expect(returned.find('button[aria-label="隐藏所有页面金额"]').exists()).toBe(true)
  returned.unmount()
})

test('defaults to today change and switches to month change', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...structuredClone(monthChange),
    hasComparableData: true,
    comparableChange: 1000,
    comparableBase: 20000,
    totalChange: 1000,
    marketValueChange: 600,
    netDeposit: 400
  })
  mocks.change.mockResolvedValue({
    ...structuredClone(monthChange),
    hasComparableData: true,
    comparableChange: 2000,
    comparableBase: 40000,
    totalChange: 2000,
    marketValueChange: 1200,
    netDeposit: 800
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(view.find('.change-scope button.active').text()).toBe('当日')
  expect(view.get('.hero-change').text()).toBe('变化明细')
  expect(view.get('.hero-change').attributes('aria-label')).toBe('查看当日变化明细')
  expect(view.get('.hero-change').text()).not.toContain('••••')
  expect(view.get('.hero-change').text()).not.toContain('+1,000.00')
  expect(view.get('.hero-change').text()).not.toContain('+5.00%')
  expect(view.find('.change-arrow').exists()).toBe(false)
  expect(view.find('.info-mark').exists()).toBe(false)
  await view.get('.hero-change').trigger('click')
  document.body.querySelector<HTMLButtonElement>('.all-entry')!.click()
  await flushPromises()
  expect(document.body.querySelector('.breakdown-total b')?.textContent).toBe('••••')
  document.body.querySelector<HTMLButtonElement>('.sheet-close')!.click()
  await flushPromises()
  await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
  expect(view.find('.hero-change').text()).toContain('+1,000.00')
  expect(view.find('.hero-change').text()).toContain('+5.00%')
  expect(view.get('.hero-change').attributes('aria-label')).toBe('当日变化 +1,000.00，+5.00%，点击查看明细')

  await view.findAll('.change-scope button').find((button) => button.text() === '本月')!.trigger('click')

  expect(view.find('.change-scope button.active').text()).toBe('本月')
  expect(view.find('.hero-change').text()).toContain('+2,000.00')
  expect(view.find('.hero-change').text()).toContain('+5.00%')
  expect(view.get('.hero-change').attributes('aria-label')).toBe('本月变化 +2,000.00，+5.00%，点击查看明细')
  view.unmount()
})

test('syncs market quotes from the home header and reloads the overview', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.quotes.mockResolvedValue({
    updated: 3,
    fundSucceeded: 2,
    fundFailed: 0,
    goldSucceeded: 1,
    goldFailed: 0,
    stockSucceeded: 0,
    stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  let finishReload!: (value: ReturnType<typeof overview>) => void
  mocks.ledger.mockReturnValueOnce(new Promise(resolve => { finishReload = resolve }))
  await view.find('.sync-button').trigger('click')
  await flushPromises()
  expect(messages.value).toHaveLength(0)
  expect(view.get('.sync-button').attributes('disabled')).toBeDefined()

  finishReload(overview(start))
  await flushPromises()

  expect(mocks.quotes).toHaveBeenCalledWith('all')
  expect(messages.value.at(-1)?.text ?? '').toContain('更新 3 项')
  expect(mocks.ledger).toHaveBeenCalledTimes(2)
  view.unmount()
})

test('unchanged startup quotes do not reload the home overview and trend', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.startupPending.current = Promise.resolve({
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    fundSucceeded: 0,
    fundFailed: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockSucceeded: 0,
    stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(mocks.ledger).toHaveBeenCalledTimes(1)
  expect(mocks.trend).toHaveBeenCalledTimes(1)
  expect(mocks.change).toHaveBeenCalledTimes(1)
  expect(mocks.quotes).not.toHaveBeenCalled()
  view.unmount()
})

test('startup quote confirmation reloads home even when no quote price changed', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.startupPending.current = Promise.resolve({
    updated: 0,
    confirmedBuys: 1,
    businessChanged: true,
    fundSucceeded: 0,
    fundFailed: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockSucceeded: 0,
    stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(mocks.ledger).toHaveBeenCalledTimes(2)
  expect(mocks.trend).toHaveBeenCalledTimes(2)
  expect(mocks.change).toHaveBeenCalledTimes(2)
  view.unmount()
})

test('startup statusChanged without businessChanged does not reload home overview and details', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.startupPending.current = Promise.resolve({
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: true,
    fundSucceeded: 0,
    fundFailed: 1,
    goldSucceeded: 0,
    goldFailed: 0,
    stockSucceeded: 0,
    stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(mocks.ledger).toHaveBeenCalledTimes(1)
  expect(mocks.trend).toHaveBeenCalledTimes(1)
  expect(mocks.dayChange).toHaveBeenCalledTimes(1)
  expect(mocks.change).toHaveBeenCalledTimes(1)
  expect(mocks.badges).toHaveBeenCalledTimes(1)
  expect(messages.value.at(-1)?.text).toContain('失败 1')
  view.unmount()
})

test('startup quote completion reloads home when the business date changed', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start, { asOfDate: shift(today, -1) }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.startupPending.current = Promise.resolve({
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    fundSucceeded: 0,
    fundFailed: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockSucceeded: 0,
    stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  expect(mocks.ledger).toHaveBeenCalledTimes(2)
  expect(mocks.trend).toHaveBeenCalledTimes(2)
  expect(mocks.dayChange).toHaveBeenCalledTimes(2)
  expect(mocks.change).toHaveBeenCalledTimes(2)
  view.unmount()
})

test('startup follow-up error still reloads home for completed business changes and shows error toast', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  const completedRun = {
    trigger: 'automatic',
    scope: null,
    startedAt: '',
    completedAt: '',
    durationMs: 0,
    fundAttempted: 1,
    fundSucceeded: 1,
    fundFailed: 0,
    goldAttempted: 0,
    goldSucceeded: 0,
    goldFailed: 0,
    stockAttempted: 1,
    stockSucceeded: 1,
    stockFailed: 0,
    updated: 1,
    items: [],
    errors: [],
    confirmedBuys: 0,
    businessChanged: true,
    statusChanged: false,
    coveredScopes: ['funds', 'stocks'] as const
  }
  const followUpError = new QuoteRefreshFollowUpError(
    { ...completedRun, coveredScopes: [...completedRun.coveredScopes] },
    new ApiError(500, '黄金补查失败')
  )
  mocks.startupPending.current = Promise.reject(followUpError)

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(mocks.ledger).toHaveBeenCalledTimes(2)
    expect(mocks.trend).toHaveBeenCalledTimes(2)
    expect(mocks.dayChange).toHaveBeenCalledTimes(2)
    expect(mocks.change).toHaveBeenCalledTimes(2)
    expect(mocks.badges).toHaveBeenCalledTimes(2)
    expect(messages.value.at(-1)?.text).toBe('黄金补查失败')
  } finally {
    view.unmount()
  }
})

test('negative comparable changes omit directional arrows and keep the dynamic aria label', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({ ...monthChange, hasComparableData: true, comparableChange: -100, comparableBase: 1000 })
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()
  expect(view.find('.change-arrow').exists()).toBe(false)
  expect(view.find('.info-mark').exists()).toBe(false)
  expect(view.get('.hero-change').attributes('aria-label')).toBe('查看当日变化明细')
  await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
  expect(view.find('.change-arrow').exists()).toBe(false)
  expect(view.find('.info-mark').exists()).toBe(false)
  expect(view.get('.hero-change .change-amount').text()).toBe('−100.00')
  expect(view.get('.hero-change').attributes('aria-label')).toBe('当日变化 −100.00，-10.00%，点击查看明细')
  view.unmount()
})

test('explains the daily increases and decreases with separate cash and investment amounts', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange,
    from: today, to: today, hasComparableData: true, comparableChange: 1100, comparableBase: 25000,
    addedRecords: 2000,
    dayBreakdown: {
      cashIncome: 500, cashExpense: 120, providentDeposit: 1000,
      fund: { profit: 200, previousValue: 1000, currentValue: 1200, cashTransfer: 0, openingValue: 0, adjustment: 0 },
      stock: { profit: -5, previousValue: 0, currentValue: 3000, cashTransfer: -1005, openingValue: 2000, adjustment: 0 },
      gold: { profit: -500, previousValue: 9000, currentValue: 8500, cashTransfer: 0, openingValue: 0, adjustment: 0 },
      cashAdjustment: 25, holdingAdjustment: 0, otherDifference: 0
    }
  })
  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  await flushPromises()
  try {
    await view.get('.hero-change').trigger('click')
    document.body.querySelector<HTMLButtonElement>('.all-entry')!.click()
    await flushPromises()
    const sheet = document.body.querySelector('[role="dialog"]')!
    expect(sheet.textContent).toContain('基金盈亏')
    expect(sheet.textContent).not.toMatch(/500\.00|120\.00|1,100\.00|2,000\.00|1,005\.00/)
    document.body.querySelector<HTMLButtonElement>('.sheet-close')!.click()
    await flushPromises()
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    await view.get('.hero-change').trigger('click')
    document.body.querySelector<HTMLButtonElement>('.all-entry')!.click()
    await flushPromises()
    const rows = [...document.body.querySelectorAll('.breakdown-row')].map(row => row.textContent?.trim().replace('›', ''))
    expect(rows).toEqual(expect.arrayContaining([
      '现金收入+500.00', '现金支出−120.00', '公积金缴存+1,000.00',
      '基金盈亏+200.00', '股票盈亏−5.00', '贵金属盈亏−500.00', '现金核对差额+25.00',
      '新增记录（不计入变化）+2,000.00'
    ]))
    expect(document.body.querySelector('.breakdown-total b')?.textContent).toBe('+1,100.00')
    document.body.querySelector<HTMLButtonElement>('.change-all [data-focus-key="stock"]')!.click()
    await flushPromises()
    const stock = document.body.querySelector('.change-detail')
    expect(stock?.textContent).toContain('对应现金变动')
    expect(stock?.textContent).toContain('−1,005.00')
  } finally {
    view.unmount()
  }
})

test('includes earlier NAV profit in the headline and detail total with the NAV date', async () => {
  const start = shift(today, -30)
  const disclosureDate = shift(today, -2)
  mocks.ledger.mockResolvedValue(overview(start, {
    fund: { isConfigured: true, amount: 273349.99, note: null, notHeld: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange,
    hasComparableData: true,
    comparableChange: -436.64,
    comparableBase: 620000,
    priorFundDisclosure: {
      date: disclosureDate,
      profit: -9198.06,
      covered: 2,
      total: 3,
      complete: false
    }
  })
  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(mocks.funds).not.toHaveBeenCalled()
    expect(view.get('.hero-change').text()).not.toContain('9,634.70')
    expect(view.find('.hero-change-context').exists()).toBe(false)
    await view.get('.hero-change').trigger('click')
    await flushPromises()
    let sheet = document.body.querySelector('[role="dialog"]')!
    expect(sheet.textContent).toContain('最近已披露基金收益')
    expect(sheet.textContent).not.toContain('9,198.06')
    sheet.querySelector<HTMLButtonElement>('.sheet-close')!.click()
    await flushPromises()

    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.hero-change b').text()).toBe('−9,634.70')
    expect(view.get('.hero-change .change-percent').text()).toBe('-1.55%')
    await view.get('.hero-change').trigger('click')
    await flushPromises()
    sheet = document.body.querySelector('[role="dialog"]')!
    sheet.querySelector<HTMLButtonElement>('.all-entry')!.click()
    await flushPromises()
    expect(sheet.querySelector('.fund-disclosure')?.textContent).toContain('−9,198.06')
    expect(sheet.querySelector('.fund-disclosure time')?.getAttribute('datetime')).toBe(disclosureDate)
    expect(sheet.querySelector('.fund-disclosure')?.textContent).toContain('2/3')
    expect(sheet.querySelector('.breakdown-total b')?.textContent).toBe('−9,634.70')
  } finally {
    view.unmount()
  }
})

test('does not add the fund profit twice when the NAV date matches the daily change', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start, {
    fund: { isConfigured: true, amount: 1000, note: null, notHeld: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange,
    to: today,
    hasComparableData: true,
    comparableChange: -20,
    assetChanges: [
      { assetType: 'fund', change: -20, baselineAmount: 1020, isNew: false }
    ],
    priorFundDisclosure: null
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.hero-change b').text()).toBe('−20.00')
    expect(view.find('.hero-change-context').exists()).toBe(false)
    expect(view.get('.card-fund').findAll('.card-note > span').map(note => note.text())).toEqual(['当日 −20.00', '−1.96%'])
  } finally {
    view.unmount()
  }
})

test('carries over the latest disclosed fund profit and rate to the fund card before today NAV updates', async () => {
  const start = shift(today, -30)
  const fridayDate = shift(today, -3)
  mocks.ledger.mockResolvedValue(overview(start, {
    fund: { isConfigured: true, amount: 273349.99, note: null, notHeld: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange,
    to: today,
    hasComparableData: true,
    comparableChange: 0,
    comparableBase: 620000,
    assetChanges: [
      { assetType: 'cash', change: 0, baselineAmount: 244685, isNew: false },
      { assetType: 'fund', change: 0, baselineAmount: 273349.99, isNew: false }
    ],
    priorFundDisclosure: {
      date: fridayDate,
      profit: -9198.06,
      covered: 2,
      total: 2,
      complete: true
    }
  })
  mocks.change.mockResolvedValue({
    ...monthChange,
    hasComparableData: true,
    assetChanges: [
      { assetType: 'fund', change: 12000, baselineAmount: 261349.99, isNew: false }
    ]
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(mocks.funds).not.toHaveBeenCalled()
    const fundNotes = () => view.get('.card-fund').findAll('.card-note > span').map(note => note.text())

    // Masked by default
    expect(fundNotes()).toEqual(['当日 ••••', '••••'])

    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(fundNotes()).toEqual(['当日 −9,198.06', '−3.26%'])

    // Switching to monthly scope uses monthly asset change without adding prior daily disclosure
    await view.findAll('.change-scope button').find(button => button.text() === '本月')!.trigger('click')
    expect(fundNotes()).toEqual(['本月 +12,000.00', '+4.59%'])
  } finally {
    view.unmount()
  }
})


test('shows asset changes by selected period and masks all card figures with the overview eye', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start, {
    month: {
      income: 9800, expense: 3268.50, surplus: 6531.50, hasRecords: true,
      providentDeposit: 5440.68, providentWithdrawal: 1200.20
    },
    fund: { isConfigured: true, amount: 278788.02, note: '持有 1 只基金 · 待确认 1,800.00', notHeld: false },
    stock: { isConfigured: true, amount: 1500, note: '持有 1 只股票', notHeld: false }
  }))
  mocks.funds.mockResolvedValue({ funds: [] })
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange, hasComparableData: true, comparableChange: 319.54, comparableBase: 350000,
    assetChanges: [
      { assetType: 'cash', change: 319.54, baselineAmount: 10000, isNew: false },
      { assetType: 'fund', change: -400, baselineAmount: 10000, isNew: false },
      { assetType: 'stock', change: 1500, baselineAmount: 0, isNew: false },
      { assetType: 'gold', change: 0, baselineAmount: 10000, isNew: false }
    ]
  })
  mocks.change.mockResolvedValue({
    ...monthChange, hasComparableData: true,
    assetChanges: [{ assetType: 'cash', change: -1000, baselineAmount: 20000, isNew: false }]
  })
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  const cardNotes = (key: string) =>
    view.get(`.card-${key}`).findAll('.card-note > span').map(note => note.text())
  const hiddenValues = /9,800\.00|3,268\.50|6,531\.50|1,800\.00|319\.54|3\.20%|5,441|1,200/
  expect(view.text()).not.toMatch(hiddenValues)
  expect(cardNotes('cash')).toEqual(['当日 ••••', '••••'])
  expect(cardNotes('providentFund')).toEqual(['本月缴存 ••••', '本月提取 ••••'])
  expect(view.find('.month-flow-segment').exists()).toBe(false)
  await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
  expect(view.get('.month-flow').text()).toContain('¥9,800.00')
  expect(view.get('.month-flow').text()).toContain('¥3,268.50')
  expect(view.get('.month-surplus').text()).toContain('+6,531.50')
  expect(view.get('.month-bill-entry').text()).toContain('账单')
  expect(cardNotes('cash')).toEqual(['当日 +319.54', '+3.20%'])
  expect(cardNotes('fund')).toEqual(['当日 −400.00', '−4.00%'])
  expect(cardNotes('stock')).toEqual(['当日 +1,500.00', '—'])
  expect(cardNotes('gold')).toEqual(['当日 0.00', '0.00%'])
  expect(cardNotes('providentFund')).toEqual(['本月缴存 5,441', '本月提取 1,200'])
  expect(view.get('.card-fund').text()).not.toContain('1,800.00')

  await view.findAll('.change-scope button').find(button => button.text() === '本月')!.trigger('click')
  expect(cardNotes('cash')).toEqual(['本月 −1,000.00', '−5.00%'])
  expect(cardNotes('fund')).toEqual(['本月 —', '—'])
  expect(cardNotes('providentFund')).toEqual(['本月缴存 5,441', '本月提取 1,200'])
  view.unmount()
})

test('keeps the rendered trend period selected until the latest request finishes', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue({ ...trend(start), range: 'week' })
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  await flushPromises()

  let finishMonth!: (value: AssetTrend) => void
  let finishQuarter!: (value: AssetTrend) => void
  mocks.trend.mockReturnValueOnce(new Promise(resolve => { finishMonth = resolve }))
    .mockReturnValueOnce(new Promise(resolve => { finishQuarter = resolve }))

  const [, month, quarter] = view.findAll('.range-button')
  await month!.trigger('click')
  expect(view.get('.range-button.active').text()).toBe('近7天')
  expect(view.get('.trend-panel').attributes('aria-busy')).toBe('true')
  expect(quarter!.attributes('disabled')).toBeUndefined()
  await quarter!.trigger('click')

  finishQuarter({ ...trend(start), range: 'quarter', points: [point(today, { totalAssets: 420000 })] })
  await flushPromises()
  await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
  expect(view.get('.range-button.active').text()).toBe('近3个月')
  expect(view.get('.chart-readout').text()).toContain('¥420,000.00')

  finishMonth({ ...trend(start), range: 'month', points: [point(today, { totalAssets: 390000 })] })
  await flushPromises()
  expect(view.get('.range-button.active').text()).toBe('近3个月')
  expect(view.get('.chart-readout').text()).toContain('¥420,000.00')
  view.unmount()
})

test('mounts the baseline chart while trend is loading and reuses cached trend on return', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  let finishInitialTrend!: (value: AssetTrend) => void
  mocks.trend.mockReturnValueOnce(new Promise(resolve => { finishInitialTrend = resolve }))

  const pinia = createPinia()
  const first = mount(HomeView, { global: { plugins: [pinia] } })
  await flushPromises()

  expect(first.find('.chart-stub').exists()).toBe(true)
  expect(first.find('.loading-state.is-chart').exists()).toBe(false)
  expect(first.get('.chart-readout').text()).toContain('正在读取近7天趋势')

  finishInitialTrend({ ...trend(start), range: 'week', points: [point(today, { totalAssets: 360000 })] })
  await flushPromises()
  await first.get('button[aria-label="显示所有页面金额"]').trigger('click')
  expect(first.get('.chart-readout').text()).toContain('¥360,000.00')
  first.unmount()

  let finishRefreshTrend!: (value: AssetTrend) => void
  mocks.trend.mockReturnValueOnce(new Promise(resolve => { finishRefreshTrend = resolve }))

  const returned = mount(HomeView, { global: { plugins: [pinia] } })
  await flushPromises()
  expect(returned.find('.chart-stub').exists()).toBe(true)
  expect(returned.get('.chart-readout').text()).toContain('¥360,000.00')
  expect(returned.get('.chart-readout').text()).not.toContain('正在读取')

  finishRefreshTrend({ ...trend(start), range: 'week', points: [point(today, { totalAssets: 365000 })] })
  await flushPromises()
  expect(returned.get('.chart-readout').text()).toContain('¥365,000.00')
  returned.unmount()
})

test('a new store renders modern card skeletons while refreshing a persisted snapshot', async () => {
  const start = shift(today, -30)
  const ledgerKey = 'lifeup.api.cache.v1:/api/ledger'
  const trendKey = 'lifeup.api.cache.v1:/api/ledger/trend?range=week'
  const at = Date.now() - 60_000
  localStorage.setItem(ledgerKey, JSON.stringify({ at, data: overview(start) }))
  localStorage.setItem(trendKey, JSON.stringify({
    at, data: { ...trend(start), range: 'week', points: [point(today, { totalAssets: 360000 })] }
  }))
  let resolveLedger!: (data: ReturnType<typeof overview>) => void
  let resolveTrend!: (data: AssetTrend) => void
  mocks.ledger.mockImplementationOnce(() => new Promise(resolve => { resolveLedger = resolve }))
  mocks.trend.mockImplementationOnce(() => new Promise(resolve => { resolveTrend = resolve }))

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await view.vm.$nextTick()
    expect(view.find('.home-hero .skeleton-hero').exists()).toBe(true)
    expect(view.find('.skeleton-cards .skeleton-month-flow').exists()).toBe(true)
    expect(view.findAll('.skeleton-asset-cards .skeleton-asset-card')).toHaveLength(5)
    expect(view.find('.hero-sync-pill').exists()).toBe(false)
    expect(view.find('.home-status-strip').exists()).toBe(false)
    expect(view.find('.hero-date').exists()).toBe(false)
    expect(view.get('.sync-button').attributes('disabled')).toBeDefined()
    expect(mocks.ledger).toHaveBeenCalledTimes(1)
    expect(mocks.trend).toHaveBeenCalledWith('week')

    resolveLedger(overview(start))
    await flushPromises()
    expect(view.find('.home-skeleton').exists()).toBe(false)
    expect(view.find('.chart-stub').exists()).toBe(true)
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.chart-readout').text()).toContain('¥360,000.00')

    resolveTrend({ ...trend(start), range: 'week', points: [point(today, { totalAssets: 365000 })] })
    await flushPromises()
    expect(view.get('.chart-readout').text()).toContain('¥365,000.00')
  } finally {
    view.unmount()
    localStorage.removeItem(ledgerKey)
    localStorage.removeItem(trendKey)
  }
})

test('marks an old overview on failure and switches cleanly to card skeletons on retry without writing quotes', async () => {
  const start = shift(today, -30)
  const key = 'lifeup.api.cache.v1:/api/ledger'
  localStorage.setItem(key, JSON.stringify({ at: Date.now(), data: overview(start, { asOfDate: shift(today, -1) }) }))
  let resolveRetry!: (data: ReturnType<typeof overview>) => void
  mocks.ledger
    .mockRejectedValueOnce(new Error('offline'))
    .mockImplementationOnce(() => new Promise(resolve => { resolveRetry = resolve }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValueOnce({
    ...monthChange,
    comparableChange: 123,
    comparableBase: 1000,
    hasComparableData: true,
    assetChanges: [{ assetType: 'cash', change: 123, isNew: false }]
  })
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(view.get('.home-status-strip.is-stale').text()).toContain('显示上次记录（截至')
    expect(view.get('.hero-change').text()).toContain('暂时算不出来')
    const cash = view.get('.asset-cards .card-cash')
    expect(cash.get('.card-balance').text()).toContain('••••')
    expect(cash.get('.card-link').attributes('aria-label')).toContain('查看现金详情')
    await view.get('.hero-amount button[aria-label="显示所有页面金额"]').trigger('click')
    expect(cash.get('.card-balance').text()).toContain('244,685.00')
    expect(cash.get('.card-share').text()).toContain('%')
    expect(cash.get('.card-note').text()).toContain('—')
    expect(cash.text()).not.toContain('+123')
    expect(view.get('.hero-date').text()).not.toBe(view.get('.chart-readout span').text())
    await view.get('.hero-change').trigger('click')
    expect(document.body.textContent).toContain('总览未更新，请重试后查看变化。')

    await view.get('.home-status-strip button').trigger('click')
    await view.vm.$nextTick()
    expect(view.find('.home-status-strip').exists()).toBe(false)
    expect(view.find('.hero-sync-pill').exists()).toBe(false)
    expect(view.findAll('.home-skeleton')).toHaveLength(2)

    resolveRetry(overview(start))
    await flushPromises()
    expect(view.find('.home-status-strip').exists()).toBe(false)
    expect(view.find('.home-skeleton').exists()).toBe(false)
    expect(view.get('.asset-cards .card-cash .card-balance').text()).toContain('244,685.00')
    expect(mocks.quotes).not.toHaveBeenCalled()
    expect(view.find('.month-flow a').exists()).toBe(true)
  } finally {
    view.unmount()
    localStorage.removeItem(key)
  }
})

test('shows compatible cached changes after both overview and day change fail', async () => {
  const yesterday = shift(today, -1)
  const cached = {
    ...monthChange, to: yesterday, hasComparableData: true, comparableChange: 123, comparableBase: 1000
  }
  localStorage.setItem('lifeup.api.cache.v1:/api/ledger', JSON.stringify({
    at: Date.now(), data: overview(shift(today, -30), { asOfDate: yesterday })
  }))
  localStorage.setItem('lifeup.api.cache.v1:/api/ledger/day-change', JSON.stringify({ at: Date.now(), data: cached }))
  mocks.ledger.mockRejectedValueOnce(new Error('offline'))
  mocks.dayChange.mockRejectedValueOnce(new Error('offline'))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.hero-change').text()).toContain('+123.00')
    expect(view.find('.home-error').exists()).toBe(false)
    await view.get('.hero-change').trigger('click')
    expect(document.body.querySelector('.breakdown .sheet-note')?.textContent).toContain('截至')
  } finally {
    view.unmount()
  }
})

test('retains the previous day change when only the new day change request fails', async () => {
  localStorage.setItem('lifeup.api.cache.v1:/api/ledger/day-change', JSON.stringify({
    at: Date.now(),
    data: { ...monthChange, hasComparableData: true, comparableChange: 123, comparableBase: 1000 }
  }))
  mocks.ledger.mockResolvedValueOnce(overview(shift(today, -30)))
  mocks.dayChange.mockRejectedValueOnce(new Error('offline'))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.hero-change').text()).toContain('+123.00')
    expect(view.get('.home-error').text()).toContain('当日变化暂时无法读取')
    expect(view.find('.home-status-strip').exists()).toBe(false)
  } finally {
    view.unmount()
  }
})

test('renders the hero and full card skeletons immediately without a cached overview', async () => {
  const start = shift(today, -30)
  let resolveLedger!: (data: ReturnType<typeof overview>) => void
  mocks.ledger.mockImplementationOnce(() => new Promise(resolve => { resolveLedger = resolve }))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await view.vm.$nextTick()
    expect(view.get('.home-hero .skeleton-hero').attributes('aria-hidden')).toBe('true')
    expect(view.find('.home-hero .skeleton-cards').exists()).toBe(false)
    expect(view.find('.skeleton-cards .skeleton-month-flow').exists()).toBe(true)
    expect(view.findAll('.skeleton-asset-cards .skeleton-asset-card')).toHaveLength(5)
    expect(view.find('.hero-sync-pill').exists()).toBe(false)
    expect(view.get('.sync-button').attributes('disabled')).toBeDefined()
    resolveLedger(overview(start))
    await flushPromises()
    expect(view.find('.home-skeleton').exists()).toBe(false)
    expect(view.get('.sync-button').attributes('disabled')).toBeUndefined()
  } finally {
    view.unmount()
  }
})

test('uses inline skeletons instead of partial loading messages while day change and trend are still loading', async () => {
  const start = shift(today, -30)
  let resolveDayChange!: (value: MonthChange) => void
  let resolveTrend!: (value: AssetTrend) => void
  mocks.ledger.mockResolvedValueOnce(overview(start))
  mocks.dayChange.mockImplementationOnce(() => new Promise(resolve => { resolveDayChange = resolve }))
  mocks.trend.mockImplementationOnce(() => new Promise(resolve => { resolveTrend = resolve }))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(view.find('.change-skeleton').exists()).toBe(true)
    expect(view.find('.hero-change.muted').exists()).toBe(false)
    expect(view.find('.chart-readout .readout-skeleton').exists()).toBe(true)
    expect(view.find('.chart-readout .sr-only').text()).toContain('正在读取近7天趋势')

    resolveDayChange({ ...monthChange, hasComparableData: true, comparableChange: 250, comparableBase: 10000 })
    resolveTrend(trend(start))
    await flushPromises()
    expect(view.find('.change-skeleton').exists()).toBe(false)
    expect(view.find('.chart-readout .readout-skeleton').exists()).toBe(false)
  } finally {
    view.unmount()
  }
})

test('pauses the skeleton on a network failure and restores cards on manual retry', async () => {
  mocks.ledger.mockRejectedValueOnce(new ApiError(0, '网络异常', 'network'))
    .mockResolvedValueOnce(overview(shift(today, -30)))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(view.get('.home-hero .home-status-strip[role="alert"]').text()).toContain('网络异常')
    expect(view.findAll('.home-skeleton.is-paused')).toHaveLength(2)
    expect(view.find('.hero-sync-pill').exists()).toBe(false)
    expect(view.get('.sync-button').attributes('disabled')).toBeDefined()
    await view.get('.home-status-strip button').trigger('click')
    await flushPromises()
    expect(view.find('.home-status-strip').exists()).toBe(false)
    expect(view.find('.asset-cards').exists()).toBe(true)
    expect(mocks.quotes).not.toHaveBeenCalled()
  } finally {
    view.unmount()
  }
})

test('routes a missing ledger to setup and discards a late trend response', async () => {
  const actual = await vi.importActual<typeof import('../api/ledger')>('../api/ledger')
  const start = shift(today, -30)
  let resolveTrend!: (response: Response) => void
  const fetchMock = vi.fn(() => new Promise<Response>(resolve => { resolveTrend = resolve }))
  vi.stubGlobal('fetch', fetchMock)
  mocks.ledger.mockRejectedValueOnce(new ApiError(404, '账本不存在'))
  mocks.trend.mockImplementationOnce(actual.fetchAssetTrend)
  const pinia = createPinia()
  const view = mount(HomeView, { global: { plugins: [pinia] } })
  try {
    await flushPromises()
    expect(mocks.replace).toHaveBeenCalledWith({ name: 'setup' })
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(view.findAll('.home-skeleton')).toHaveLength(2)
    resolveTrend(Response.json(trend(start)))
    await flushPromises()
    expect(useLedgerStore(pinia).trendCache).toEqual({})
    expect(readCachedSnapshot('/api/ledger/trend?range=week')).toBeUndefined()
    expect(fetchMock).toHaveBeenCalledTimes(1)
  } finally {
    view.unmount()
  }
})

test('rechecks the seven-day threshold and uses card skeletons when resuming across midnight', async () => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-10-31T15:59:59Z'))
  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible')
  const start = '2026-10-25'
  let resolveNextDay!: (data: ReturnType<typeof overview>) => void
  mocks.ledger
    .mockResolvedValueOnce(overview(start))
    .mockImplementationOnce(() => new Promise(resolve => { resolveNextDay = resolve }))
  mocks.trend.mockResolvedValue(trend(start))
  const view = mount(HomeView, { global: { plugins: [createPinia()], stubs: { AppNav: true } } })
  try {
    await flushPromises()
    expect(view.find('.trend-wait').exists()).toBe(true)
    expect(view.find('.home-review').exists()).toBe(false)
    vi.setSystemTime(new Date('2026-10-31T16:00:01Z'))
    document.dispatchEvent(new Event('visibilitychange'))
    await view.vm.$nextTick()
    expect(view.findAll('.home-skeleton')).toHaveLength(2)
    expect(view.find('.home-status-strip').exists()).toBe(false)
    resolveNextDay(overview(start))
    await flushPromises()
    expect(view.find('.trend-wait').exists()).toBe(false)
    expect(view.get('.home-review').text()).toContain('10 月积累回顾')
    expect(mocks.ledger).toHaveBeenCalledTimes(2)
  } finally {
    view.unmount()
    visibility.mockRestore()
    vi.useRealTimers()
  }
})

function badgeOverview(reachedA6On: string | null, remainingA6: number | null = 0) {
  return {
    version: 1,
    startDate: shift(today, -30),
    badges: [
      {
        rule: { id: '10000000-0000-0000-0000-000000000005', name: 'A5', icon: '✦', threshold: 10_000, condition: 'first', months: 1 },
        reachedOn: reachedA6On ? shift(today, -20) : null, consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 0, systemTier: 'A5'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000006', name: 'A6', icon: '✦', threshold: 100_000, condition: 'first', months: 1 },
        reachedOn: reachedA6On, consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: remainingA6, systemTier: 'A6'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000007', name: 'A7', icon: '✦', threshold: 1_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 644_148.25, systemTier: 'A7'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000008', name: 'A8', icon: '✦', threshold: 10_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 9_644_148.25, systemTier: 'A8'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000009', name: 'A9', icon: '✦', threshold: 100_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 99_644_148.25, systemTier: 'A9'
      }
    ]
  }
}

test('keeps badge entry accessible when unreached or legacy-only, supports detail view, and masks all sensitive info', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges.mockResolvedValueOnce({ version: 1, startDate: start, badges: [] })

  const emptyView = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  await flushPromises()
  expect(emptyView.find('.home-badge-pill').exists()).toBe(false)
  emptyView.unmount()

  // Unreached system badges still expose the neutral pill so users can open the drawer.
  mocks.badges.mockResolvedValueOnce(badgeOverview(null, null))
  const unreachedView = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const pill = unreachedView.get('.home-badge-pill')
    expect(pill.classes()).toContain('is-masked')
    expect(pill.attributes('data-tier')).toBeUndefined()
    expect(pill.text()).toBe('勋章')
    await pill.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    dialog.querySelector<HTMLButtonElement>('button[aria-label="显示所有页面金额"]')!.click()
    await flushPromises()
    expect(unreachedView.get('.home-badge-pill').classes()).toContain('is-unreached')
    expect(dialog.textContent).toContain('暂未达标')
    expect(dialog.textContent).toContain('下一档 · A5')
  } finally {
    unreachedView.unmount()
  }

  // Legacy-only custom badges stay reachable and masked until unmasked.
  mocks.badges.mockResolvedValueOnce({
    version: 1,
    startDate: start,
    badges: [
      {
        rule: { id: 'legacy-1', name: 'A6 纪念', icon: '🏅', threshold: 50_000, condition: 'first', months: 1 },
        reachedOn: shift(today, -10), consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 0, systemTier: null
      }
    ]
  })
  const legacyView = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await legacyView.get('.home-badge-pill').trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('历史自定义勋章（只读）')
    expect(dialog.textContent).toContain('历史勋章')
    expect(dialog.textContent).not.toContain('A6 纪念')
    expect(dialog.textContent).not.toContain('已达成全部五档等级')

    await dialog.querySelector<HTMLButtonElement>('.legacy-section .tier-row')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('勋章信息与达成状态已隐藏')
    expect(dialog.textContent).not.toContain('A6 纪念')

    dialog.querySelector<HTMLButtonElement>('button[aria-label="显示所有页面金额"]')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('🏅 A6 纪念')
    expect(dialog.textContent).toContain(`达成于 ${shift(today, -10)}`)

    dialog.querySelector<HTMLButtonElement>('.sheet-back-btn')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('🏅 A6 纪念')
  } finally {
    legacyView.unmount()
  }

  mocks.badges.mockResolvedValueOnce(badgeOverview(shift(today, -5), 0))
  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const pill = view.get('.home-badge-pill')
    expect(pill.classes()).toContain('is-masked')
    expect(pill.attributes('data-tier')).toBeUndefined()
    expect(pill.attributes('aria-label')).toBe('资产勋章，点击查看详情')
    expect(pill.text()).toBe('勋章')
    expect(pill.text()).not.toContain('A6')

    await pill.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).not.toContain('A6')
    expect(dialog.textContent).not.toContain('644,148.25')
    expect(dialog.textContent).toContain('已隐藏')

    dialog.querySelector<HTMLButtonElement>('button[aria-label="显示所有页面金额"]')!.click()
    await flushPromises()
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBe('A6')
    expect(view.get('.home-badge-pill').text()).toBe('A6')
    expect(dialog.textContent).toContain('A6')
    expect(dialog.textContent).toContain(`达成于 ${shift(today, -5)}`)
    expect(dialog.textContent).toContain('A7')
    expect(dialog.textContent).toContain('644,148.25')
    expect(dialog.textContent).toContain('全部等级')

    dialog.querySelector<HTMLButtonElement>('.tiers-list .tier-row')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('首次突破 1 万')
    dialog.querySelector<HTMLButtonElement>('.sheet-back-btn')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('全部等级')
  } finally {
    view.unmount()
  }
})

test('does not block home skeleton or quote refresh when badges fail or load slowly', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges.mockRejectedValue(new Error('badges offline'))
  mocks.quotes.mockResolvedValue({
    updated: 1, fundSucceeded: 1, fundFailed: 0, goldSucceeded: 0, goldFailed: 0, stockSucceeded: 0, stockFailed: 0
  })

  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(view.find('.home-skeleton').exists()).toBe(false)
    const pill = view.get('.home-badge-pill')
    expect(pill.classes()).toContain('is-unavailable')
    expect(pill.attributes('data-tier')).toBeUndefined()
    expect(pill.text()).toBe('勋章')
    expect(pill.find('.home-badge-status-dot').exists()).toBe(true)
    expect(view.find('.home-status-strip').exists()).toBe(false)

    await view.find('.sync-button').trigger('click')
    await flushPromises()
    expect(view.find('.sync-note.error').exists()).toBe(false)
    expect(messages.value.at(-1)?.text ?? '').toContain('已更新 1 项行情')
  } finally {
    view.unmount()
  }
})

test('shows a neutral badge entry on initial failure, displays error and retries cleanly from the drawer', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges
    .mockRejectedValueOnce(new Error('badges offline'))
    .mockResolvedValueOnce(badgeOverview(shift(today, -5), 0))

  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const pill = view.get('.home-badge-pill')
    expect(pill.classes()).toEqual(expect.arrayContaining(['is-masked', 'is-unavailable']))
    expect(pill.attributes('data-tier')).toBeUndefined()
    expect(pill.text()).toBe('勋章')

    await pill.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.querySelector('.badge-status-strip.is-error[role="alert"]')?.textContent).toContain('勋章暂时无法读取')
    expect(dialog.textContent).not.toContain('当前暂无勋章记录')

    dialog.querySelector<HTMLButtonElement>('.badge-retry-btn')!.click()
    await flushPromises()
    expect(mocks.badges).toHaveBeenLastCalledWith(true)
    expect(dialog.querySelector('.badge-status-strip')).toBeNull()
    expect(dialog.textContent).toContain('已隐藏')
    expect(dialog.textContent).not.toContain('A6')
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBeUndefined()

    dialog.querySelector<HTMLButtonElement>('button[aria-label="显示所有页面金额"]')!.click()
    await flushPromises()
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBe('A6')
    expect(dialog.textContent).toContain('A6')
  } finally {
    view.unmount()
  }
})

test('distinguishes empty success after retry from initial badge failure', async () => {
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges
    .mockRejectedValueOnce(new Error('badges offline'))
    .mockResolvedValueOnce({ version: 1, startDate: start, badges: [] })

  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await view.get('.home-badge-pill').trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.querySelector('.badge-status-strip.is-error[role="alert"]')).not.toBeNull()

    dialog.querySelector<HTMLButtonElement>('.badge-retry-btn')!.click()
    await flushPromises()
    expect(dialog.querySelector('.badge-status-strip')).toBeNull()
    expect(dialog.textContent).toContain('当前暂无勋章记录')
    expect(view.find('.home-badge-pill').exists()).toBe(false)
  } finally {
    view.unmount()
  }
})

test('marks cached badges as stale on refresh failure without leaking old tier on pill or closing drawer', async () => {
  const start = shift(today, -30)
  const badgesKey = 'lifeup.api.cache.v1:/api/ledger/badges'
  localStorage.setItem(badgesKey, JSON.stringify({
    at: Date.now() - 60_000,
    data: badgeOverview(shift(today, -5), 0)
  }))
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges
    .mockRejectedValueOnce(new Error('badges offline'))
    .mockRejectedValueOnce(new Error('still offline'))
    .mockResolvedValueOnce(badgeOverview(shift(today, -5), 0))

  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const pill = view.get('.home-badge-pill')
    expect(pill.classes()).toEqual(expect.arrayContaining(['is-masked', 'is-unavailable']))
    expect(pill.attributes('data-tier')).toBeUndefined()
    expect(pill.text()).toBe('勋章')
    expect(pill.find('.home-badge-status-dot').exists()).toBe(true)

    await pill.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.querySelector('.badge-status-strip.is-stale[role="status"]')?.textContent).toContain('未更新，显示上次记录')
    expect(dialog.textContent).toContain('金额与等级已脱敏 · 上次记录')
    expect(dialog.textContent).not.toContain('A6')

    dialog.querySelector<HTMLButtonElement>('button[aria-label="显示所有页面金额"]')!.click()
    await flushPromises()
    // Even when unmasked, pill remains neutral so stale A6 is not mistaken as latest.
    expect(view.get('.home-badge-pill').classes()).toContain('is-unavailable')
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBeUndefined()
    expect(view.get('.home-badge-pill').text()).toBe('勋章')
    expect(dialog.textContent).toContain('当前显示上次记录，请重试更新')
    expect(dialog.textContent).toContain('A6')

    // Even if localStorage cache is cleared before another refresh failure, drawer stays open with stale warning.
    localStorage.removeItem(badgesKey)
    dialog.querySelector<HTMLButtonElement>('.badge-retry-btn')!.click()
    await flushPromises()
    expect(document.body.querySelector('[role="dialog"]')).not.toBeNull()
    expect(dialog.querySelector('.badge-status-strip.is-stale[role="status"]')).not.toBeNull()
    expect(dialog.textContent).toContain('A6')

    dialog.querySelector<HTMLButtonElement>('.badge-retry-btn')!.click()
    await flushPromises()
    expect(dialog.querySelector('.badge-status-strip')).toBeNull()
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBe('A6')
    expect(view.get('.home-badge-pill').text()).toBe('A6')
  } finally {
    view.unmount()
  }
})

test('shows neutral badge entry and error when cached empty badges fail to refresh', async () => {
  const start = shift(today, -30)
  localStorage.setItem('lifeup.api.cache.v1:/api/ledger/badges', JSON.stringify({
    at: Date.now() - 60_000,
    data: { version: 1, startDate: start, badges: [] }
  }))
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges.mockRejectedValueOnce(new Error('badges offline'))

  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const pill = view.get('.home-badge-pill')
    expect(pill.classes()).toContain('is-unavailable')
    await pill.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.querySelector('.badge-status-strip.is-error[role="alert"]')?.textContent).toContain('勋章暂时无法读取')
    expect(dialog.textContent).not.toContain('当前暂无勋章记录')
  } finally {
    view.unmount()
  }
})

test('ignores stale badge responses and errors during overlapping requests', async () => {
  const start = shift(today, -30)
  let rejectFirst!: (reason?: unknown) => void
  let resolveSecond!: (value: ReturnType<typeof badgeOverview>) => void
  let resolveThird!: (value: ReturnType<typeof badgeOverview>) => void
  let rejectFourth!: (reason?: unknown) => void

  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.quotes.mockResolvedValue({
    updated: 0, fundSucceeded: 1, fundFailed: 0, goldSucceeded: 0, goldFailed: 0, stockSucceeded: 0, stockFailed: 0
  })
  mocks.badges
    .mockImplementationOnce(() => new Promise((_, reject) => { rejectFirst = reject }))
    .mockImplementationOnce(() => new Promise(resolve => { resolveSecond = resolve }))
    .mockImplementationOnce(() => new Promise(resolve => { resolveThird = resolve }))
    .mockImplementationOnce(() => new Promise((_, reject) => { rejectFourth = reject }))

  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    // Trigger quote refresh -> starts request 2 while request 1 is still pending.
    await view.find('.sync-button').trigger('click')
    await flushPromises()

    resolveSecond(badgeOverview(shift(today, -5), 0))
    await flushPromises()
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBe('A6')

    // Late rejection from request 1 must not override fresh A6.
    rejectFirst(new Error('late failure'))
    await flushPromises()
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBe('A6')
    expect(view.find('.home-badge-status-dot').exists()).toBe(false)

    // Start request 3 (will resolve late with A6) and request 4 (fails first).
    await view.find('.sync-button').trigger('click')
    await flushPromises()
    await view.find('.sync-button').trigger('click')
    await flushPromises()

    rejectFourth(new Error('latest failure'))
    await flushPromises()
    expect(view.get('.home-badge-pill').classes()).toContain('is-unavailable')
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBeUndefined()

    // Late success from request 3 must not clear latest failure state.
    resolveThird(badgeOverview(shift(today, -5), 0))
    await flushPromises()
    expect(view.get('.home-badge-pill').classes()).toContain('is-unavailable')
    expect(view.get('.home-badge-pill').attributes('data-tier')).toBeUndefined()
    expect(view.find('.home-badge-status-dot').exists()).toBe(true)
  } finally {
    view.unmount()
  }
})

test('reloads badges on KeepAlive reactivation when cache is invalidated', async () => {
  const { KeepAlive, defineComponent, h, ref } = await import('vue')
  const start = shift(today, -30)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.badges
    .mockResolvedValueOnce({ version: 1, startDate: start, badges: [] })
    .mockResolvedValueOnce(badgeOverview(today, 0))

  const showHome = ref(true)
  const Host = defineComponent({
    setup() {
      return () => h(KeepAlive, null, showHome.value ? [h(HomeView)] : [h('div', 'other')])
    }
  })

  const pinia = createPinia()
  const wrapper = mount(Host, { global: { plugins: [pinia] } })
  try {
    await flushPromises()
    expect(wrapper.find('.home-badge-pill').exists()).toBe(false)

    showHome.value = false
    await flushPromises()
    clearReadCache()
    showHome.value = true
    await flushPromises()

    expect(wrapper.find('.home-badge-pill').exists()).toBe(true)
    expect(mocks.badges).toHaveBeenCalledTimes(2)
  } finally {
    wrapper.unmount()
  }
})

test('shows the last stock session alongside an earlier NAV without changing monthly returns', async () => {
  const start = shift(today, -30)
  const date = shift(today, -3)
  mocks.ledger.mockResolvedValue(overview(start, {
    stock: { isConfigured: true, amount: 1050, note: null, notHeld: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.dayChange.mockResolvedValue({
    ...monthChange, to: today, hasComparableData: true, comparableChange: -10, comparableBase: 10000,
    assetChanges: [{ assetType: 'stock', change: 0, baselineAmount: 1050, isNew: false }],
    priorFundDisclosure: { date: shift(today, -2), profit: -20, covered: 1, total: 1, complete: true },
    priorStockProfit: { date, profit: 50, complete: false }
  })
  mocks.change.mockResolvedValue({
    ...monthChange, hasComparableData: true, comparableChange: 100,
    assetChanges: [{ assetType: 'stock', change: 100, baselineAmount: 950, isNew: false }]
  })
  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    expect(view.find('.hero-change-context').exists()).toBe(false)
    expect(view.get('.card-stock').text()).not.toContain('+50.00')
    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.hero-change b').text()).toBe('+20.00')
    expect(view.text()).not.toContain('净值收益')
    expect(view.get('.hero-change').attributes('aria-describedby')).toBeUndefined()
    expect(view.get('.card-stock').text()).toContain('+50.00')
    expect(view.get('.card-stock').text()).toContain('+5.00%')
    await view.get('.hero-change').trigger('click')
    await flushPromises()
    document.querySelector<HTMLButtonElement>('.all-entry')!.click()
    await flushPromises()
    expect(document.querySelector('.stock-disclosure')?.textContent).toContain('估算')
    expect(document.querySelector('.breakdown-total b')?.textContent).toBe('+20.00')
    document.querySelector<HTMLButtonElement>('.sheet-close')!.click()
    await flushPromises()
    await view.findAll('.change-scope button').find(button => button.text() === '本月')!.trigger('click')
    expect(view.find('.hero-change-context').exists()).toBe(false)
    expect(view.get('.card-stock').text()).toContain('+100.00')
  } finally {
    view.unmount()
  }
})

test('links the entire income, expense and surplus block to ledger without nesting independent actions', async () => {
  const start = shift(today, -60)
  mocks.ledger.mockResolvedValue(overview(start, {
    month: { income: 0, expense: 0, surplus: 0, hasRecords: false }
  }))
  mocks.trend.mockResolvedValue(trend(start))
  const view = mount(HomeView, { global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    const flowLink = view.get('.month-flow-link')
    expect(flowLink.find('.month-flow-values').exists()).toBe(true)
    expect(flowLink.find('.month-flow-track').exists()).toBe(true)
    expect(flowLink.find('.month-surplus').exists()).toBe(true)
    expect(flowLink.get('.month-bill-entry').text()).toBe('账单')
    expect(flowLink.findAll('a, button')).toHaveLength(0)

    expect(view.get('.month-empty a').text()).toContain('去记一笔')
    expect(view.find('.home-review').exists()).toBe(true)
    expect(flowLink.element.contains(view.get('.month-empty a').element)).toBe(false)
    expect(flowLink.element.contains(view.get('.home-review').element)).toBe(false)
  } finally {
    view.unmount()
  }
})

test('monthly change drawer shows living-surplus gap and stays masked by default while keeping the trend chart', async () => {
  const start = shift(today, -60)
  mocks.ledger.mockResolvedValue(overview(start))
  mocks.trend.mockResolvedValue(trend(start))
  mocks.change.mockResolvedValue({
    ...structuredClone(monthChange),
    hasComparableData: true,
    comparableChange: 9600,
    comparableBase: 100000,
    totalChange: 9600,
    livingSurplus: 8400,
    providentDeposit: 1600,
    marketValueChange: -400,
    netDeposit: 10000,
    reconciliationDifference: 0,
    addedRecords: 0,
    assetChanges: [
      { assetType: 'cash', change: 8400, isNew: false },
      { assetType: 'providentFund', change: 1600, isNew: false },
      { assetType: 'fund', change: -400, isNew: false }
    ]
  })
  const view = mount(HomeView, { attachTo: document.body, global: { plugins: [createPinia()] } })
  try {
    await flushPromises()
    await view.findAll('.change-scope button').find(button => button.text() === '本月')!.trigger('click')
    expect(view.find('.chart-stub').exists()).toBe(true)
    expect(view.get('.hero-change').text()).toBe('变化明细')
    expect(view.get('.hero-change').attributes('aria-label')).toBe('查看本月变化明细')

    await view.get('.hero-change').trigger('click')
    await flushPromises()
    let dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).not.toMatch(/比本月生活结余|8,400|1,600|400|9,600|1,200/)
    dialog.querySelector<HTMLButtonElement>('.sheet-close')!.click()
    await flushPromises()

    await view.get('button[aria-label="显示所有页面金额"]').trigger('click')
    await view.get('.hero-change').trigger('click')
    await flushPromises()
    dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('比本月生活结余多 1,200.00 元')
    expect(dialog.textContent).toContain('生活结余+8,400.00')
    expect(dialog.textContent).toContain('公积金缴存+1,600.00')
    expect(dialog.textContent).toContain('市值变动−400.00')
    expect(dialog.textContent).toContain('合计+9,600.00')
  } finally {
    view.unmount()
  }
})
