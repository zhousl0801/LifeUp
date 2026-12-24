import { createPinia, setActivePinia } from 'pinia'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { useLedgerStore } from '../stores/ledger'
import { flushPromises, mount } from '@vue/test-utils'
import { RouterLink } from 'vue-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { ApiError } from '../api/client'
import { resetQuoteRefreshVersionTracking } from '../composables/quoteRefresh'
import { claimQuoteRefresh } from '../utils/quoteRefresh'
import StocksView from './StocksView.vue'
import { todayInBusinessTimeZone } from '../utils/format'
import { useMessages } from '../composables/useMessage'

const today = todayInBusinessTimeZone()

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  search: vi.fn(),
  buy: vi.fn(),
  sell: vi.fn(),
  holding: vi.fn(),
  refresh: vi.fn(),
  autoRefresh: vi.fn(),
  quoteStatus: vi.fn(),
  refreshOne: vi.fn(),
  quote: vi.fn(),
  ledger: vi.fn(),
  router: { push: vi.fn(), replace: vi.fn() },
  beforeRouteLeave: vi.fn<(guard: () => boolean | Promise<boolean>) => void>()
}))

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  onBeforeRouteLeave: mocks.beforeRouteLeave,
  useRoute: () => ({ name: 'stocks', query: {} }),
  useRouter: () => mocks.router
}))
vi.mock('../api/stocks', () => ({
  fetchStockOverview: mocks.overview,
  searchStocks: mocks.search,
  buyStock: mocks.buy,
  sellStock: mocks.sell,
  saveStockHolding: mocks.holding,
  refreshStockQuotes: mocks.refresh,
  refreshStockQuote: mocks.refreshOne,
  fetchStockQuote: mocks.quote
}))
vi.mock('../api/ledger', () => ({
  fetchLedger: mocks.ledger,
  updateAssetCoverage: vi.fn()
}))
vi.mock('../api/quotes', async importOriginal => ({
  ...await importOriginal<typeof import('../api/quotes')>(),
  refreshQuotes: mocks.autoRefresh,
  fetchQuoteStatus: mocks.quoteStatus
}))

const position = {
  id: 'stock-1',
  market: 'shanghai',
  code: '600519',
  name: '贵州茅台',
  currency: 'CNY',
  shares: 100,
  cost: 1000,
  averageCost: 10,
  price: 10.5,
  priceDate: today,
  previousClose: 10,
  previousCloseDate: today,
  value: 1050,
  holdingProfit: 50,
  realizedProfit: 0,
  todayProfit: 50,
  todayProfitComplete: true,
  historyConfirmed: true,
  hasEffectiveQuote: true,
  version: 1,
  lastQuoteAttemptAt: new Date().toISOString(),
  lastQuoteSource: 'eastmoney',
  lastQuoteError: null
}

const overview = {
  isConfigured: true,
  positionCount: 1,
  totalCost: 1000,
  totalValue: 1050,
  todayProfit: 50,
  todayProfitComplete: true,
  todayProfitDate: today,
  holdingProfit: 50,
  realizedProfit: 0,
  cashBalance: 9000,
  positions: [position],
  activities: [
    {
      id: 'a1',
      positionId: 'stock-1',
      positionName: '贵州茅台',
      type: 'buy',
      shares: 100,
      amount: 1000,
      cashEffect: -1000,
      fee: 0,
      price: 10,
      businessDate: today,
      note: null,
      createdAt: new Date().toISOString()
    }
  ],
  historyConfirmed: true,
  hasEffectiveQuotes: true
}

const { messages, clear } = useMessages()

beforeEach(() => {
  const pinia = createPinia()
  setActivePinia(pinia)
  useHomePreferencesStore(pinia).amountsMasked = false
  clear()
  vi.clearAllMocks()
  mocks.ledger.mockResolvedValue({ startDate: today, fundNotHeld: false, providentFundNotHeld: false, goldNotHeld: false, stockNotHeld: false })
  mocks.quote.mockResolvedValue({ market: 'shenzhen', code: '159915', price: 2.435, priceDate: today, previousClose: 2.5, source: 'eastmoney' })
  mocks.overview.mockResolvedValue(structuredClone(overview))
  mocks.refreshOne.mockResolvedValue({
    positionId: 'stock-1',
    name: '贵州茅台',
    code: '600519',
    market: 'shanghai',
    updated: false,
    source: 'eastmoney',
    price: 10.5,
    priceDate: today,
    previousClose: 10,
    previousCloseDate: today,
    attemptedAt: new Date().toISOString(),
    completedAt: new Date().toISOString(),
    value: 1050,
    cashBalance: 9000
  })
  mocks.autoRefresh.mockResolvedValue({
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: false,
    stockFailed: 0
  })
  mocks.quoteStatus.mockResolvedValue({ isRunning: false, lastRun: null })
  mocks.refresh.mockResolvedValue({
    attempted: 1,
    succeeded: 1,
    failed: 0,
    updated: 0,
    items: [],
    errors: []
  })
  document.body.innerHTML = ''
})

afterEach(() => {
  resetQuoteRefreshVersionTracking()
  vi.useRealTimers()
})

test('stock activity row shows action, cost, time, amount and status', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  const row = view.find('.activity-row')
  expect(row.text()).toContain('买入')
  expect(row.get('.activity-main strong').text()).toBe('贵州茅台')
  expect(row.text()).not.toContain('股票 | ')
  expect(row.text()).toContain('100 股')
  expect(row.text()).toContain('成本 10.00/股')
  expect(row.text()).toContain('已成交')
  expect(row.text()).toContain('−1,000.00元')
  expect(row.find('.activity-time').text()).toMatch(/\d{2}:\d{2}:\d{2}/)
  view.unmount()
})

test('shows stock positions and today profit', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  expect(view.text()).toContain('股票资产')
  expect(view.get('.stock-hero').text()).not.toContain('沪深北')
  expect(view.get('.stock-hero').find('.hero-meta').exists()).toBe(false)
  expect(view.text()).toContain('贵州茅台')
  expect(view.text()).toContain('今日盈亏')
  expect(view.text()).toContain('+50.00')
  expect(view.text()).toContain('总收益')
  expect(view.text()).toContain('总收益率')
  expect(view.text()).not.toContain('持仓收益')
  expect(view.text()).toContain('沪市')
  expect(mocks.autoRefresh).toHaveBeenCalledWith('stocks', { mode: 'automatic' })
  view.unmount()
})

test('detail shows total profit and total rate instead of holding profit', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.find('.position-row').trigger('click')
  await flushPromises()

  const sheet = document.querySelector('.sheet')!.textContent ?? ''
  expect(sheet).toContain('总收益')
  expect(sheet).toContain('+50.00')
  expect(sheet).toContain('总收益率')
  expect(sheet).toContain('+5.00%')
  expect(sheet).not.toContain('持仓收益')
  expect(sheet).not.toContain('累计收益')
  view.unmount()
})

test('buying an existing position sends market code and computed amount fields', async () => {
  mocks.buy.mockResolvedValue({
    position: { ...position, shares: 200, cost: 2000, value: 2100 },
    cashBalance: 8000,
    activity: { ...overview.activities[0], id: 'a2', shares: 100, amount: 1000, cashEffect: -1000 }
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.find('.position-row').trigger('click')
  await flushPromises()
  const detailBuy = Array.from(document.querySelectorAll<HTMLButtonElement>('.sheet button'))
    .find((button) => button.textContent?.trim() === '买入')!
  detailBuy.click()
  await flushPromises()

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  inputs[0]!.value = '100'
  inputs[0]!.dispatchEvent(new Event('input', { bubbles: true }))
  inputs[1]!.value = '10'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  expect(document.querySelector('.sheet')!.textContent).toContain('成交金额 ¥1,000.00')
  expect(document.querySelector('.sheet')!.textContent).not.toContain('费用')
  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.buy).toHaveBeenCalledTimes(1)
  expect(mocks.buy.mock.calls[0]![0]).toMatchObject({
    market: 'shanghai',
    code: '600519',
    shares: 100,
    price: 10
  })
  expect(mocks.buy.mock.calls[0]![0]).not.toHaveProperty('fee')
  expect(messages.value.at(-1)?.text).toBe('已买入 100 股')
  view.unmount()
})

test('searching and selecting a stock fills the new buy form', async () => {
  mocks.search.mockResolvedValue([
    { market: 'shenzhen', code: '000001', name: '平安银行', currency: 'CNY', price: null, priceDate: null }
  ])
  mocks.buy.mockResolvedValue({
    position: { ...position, id: 'stock-2', market: 'shenzhen', code: '000001', name: '平安银行' },
    cashBalance: 8990,
    activity: { ...overview.activities[0], id: 'a3', positionId: 'stock-2', positionName: '平安银行' }
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('button').find((button) => button.text() === '买入')!.trigger('click')
  await flushPromises()

  const searchInput = document.querySelector<HTMLInputElement>('.search-row input')!
  searchInput.value = '平安'
  searchInput.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
  document.querySelector<HTMLButtonElement>('.search-button')!.click()
  await flushPromises()

  document.querySelector<HTMLButtonElement>('.search-result')!.click()
  await flushPromises()

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  inputs[0]!.value = '100'
  inputs[0]!.dispatchEvent(new Event('input', { bubbles: true }))
  inputs[1]!.value = '10'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.buy.mock.calls[0]![0]).toMatchObject({ market: 'shenzhen', code: '000001', shares: 100 })
  view.unmount()
})

test('selling caps the quantity at the current holding', async () => {
  mocks.sell.mockResolvedValue({
    position: { ...position, shares: 40, cost: 400, value: 420 },
    cashBalance: 9630,
    activity: { ...overview.activities[0], id: 'a4', type: 'sell', shares: 60, amount: 630, cashEffect: 630 }
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.find('.position-row').trigger('click')
  await flushPromises()
  const detailSell = Array.from(document.querySelectorAll<HTMLButtonElement>('.sheet button'))
    .find((button) => button.textContent?.trim() === '卖出')!
  detailSell.click()
  await flushPromises()

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  inputs[0]!.value = '200'
  inputs[0]!.dispatchEvent(new Event('input', { bubbles: true }))
  inputs[1]!.value = '10.5'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  expect(document.querySelector<HTMLInputElement>('.sheet form input[placeholder*="最多"]')!.placeholder).toContain('最多 100 股')
  expect(document.querySelector<HTMLButtonElement>('.sheet .primary-button')!.disabled).toBe(true)
  view.unmount()
})

test('shows broker style price, cost and today change percent', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  const row = view.find('.position-row').text()

  expect(row).toContain('现价 10.50')
  expect(row).toContain('成本 ¥10.00')
  expect(row).toContain('+5.00%')
  expect(view.text()).toContain('可用现金 ¥9,000.00')
  const metrics = view.findAll('.hero-metrics > div')
  expect(metrics.map(metric => metric.get('span').text())).toEqual(['今日盈亏', '总收益', '总收益率'])
  expect(metrics[0]!.get('b').text()).toBe('+50.00')
  expect(metrics[0]!.get('small').text()).toBe('+5.00%')
  view.unmount()
})

test('offers a single refresh quote entry', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  const refreshButtons = view.findAll('button[aria-label="同步行情"]')
  expect(refreshButtons).toHaveLength(1)
  expect(view.get('.stock-header').find('.sync-button').exists()).toBe(true)
  await refreshButtons[0]!.trigger('click')
  await flushPromises()
  expect(mocks.refresh).toHaveBeenCalledTimes(1)
  expect(mocks.autoRefresh).toHaveBeenCalledWith('stocks', { mode: 'automatic' })
  view.unmount()
})

test('closed positions are hidden from the main page while the PnL entry stays in the header', async () => {
  const closed = {
    ...position,
    id: 'stock-2',
    code: '000001',
    name: '平安银行',
    shares: 0,
    cost: 0,
    averageCost: null,
    value: 0,
    holdingProfit: 0,
    realizedProfit: 120,
    todayProfit: null
  }
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    positionCount: 2,
    positions: [structuredClone(position), closed]
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  expect(view.get('.stock-hero').text()).not.toContain('持有 1 只')
  expect(view.find('.closed-block').exists()).toBe(false)
  expect(view.text()).not.toContain('平安银行')
  const pnlEntry = view.get('.pnl-entry-button')
  expect(pnlEntry.attributes('aria-label')).toBe('股票盈亏')
  expect(pnlEntry.get('svg.app-icon').attributes('aria-hidden')).toBe('true')
  expect(view.getComponent(RouterLink).props('to')).toEqual({ name: 'stock-pnl' })
  expect(view.findAll('.market-group .position-row')).toHaveLength(1)
  view.unmount()
})

test('shows a minimal empty holdings notice when all positions are closed', async () => {
  const closed = {
    ...position,
    id: 'stock-2',
    code: '000001',
    name: '平安银行',
    shares: 0,
    cost: 0,
    averageCost: null,
    value: 0,
    holdingProfit: 0,
    realizedProfit: 120,
    todayProfit: null
  }
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    positionCount: 1,
    totalCost: 0,
    totalValue: 0,
    holdingProfit: 0,
    realizedProfit: 120,
    positions: [closed]
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  expect(view.get('.stock-hero').text()).not.toContain('持有 0 只')
  expect(view.get('.empty-holdings').text()).toContain('暂无当前持仓')
  expect(view.find('.empty-stock').exists()).toBe(false)
  expect(view.find('.closed-block').exists()).toBe(false)
  view.unmount()
})

test('holding sheet takes cost per share and picks up the latest quote automatically', async () => {
  mocks.search.mockResolvedValue([
    { market: 'shenzhen', code: '159915', name: '创业板ETF易方达', currency: 'CNY', price: null, priceDate: null }
  ])
  mocks.holding.mockResolvedValue({
    position: {
      ...position,
      id: 'stock-3',
      market: 'shenzhen',
      code: '159915',
      name: '创业板ETF易方达',
      shares: 10000,
      cost: 27720,
      averageCost: 2.772,
      price: 2.435
    },
    cashBalance: 9000,
    activity: { ...overview.activities[0], id: 'a5', positionId: 'stock-3', positionName: '创业板ETF易方达' }
  })
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    isConfigured: false,
    positionCount: 0,
    totalCost: 0,
    totalValue: 0,
    todayProfit: null,
    holdingProfit: 0,
    positions: [],
    activities: []
  })
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('button').find((button) => button.text() === '录入已有持仓')!.trigger('click')
  await flushPromises()

  const searchInput = document.querySelector<HTMLInputElement>('.search-row input')!
  searchInput.value = '159915'
  searchInput.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
  document.querySelector<HTMLButtonElement>('.search-button')!.click()
  await flushPromises()
  document.querySelector<HTMLButtonElement>('.search-result')!.click()
  await flushPromises()

  expect(mocks.quote).toHaveBeenCalledWith('shenzhen', '159915')
  const sheetText = () => document.querySelector('.sheet')!.textContent ?? ''
  expect(sheetText()).toContain('现价')
  expect(sheetText()).toContain('2.435')
  expect(sheetText()).not.toContain('行情日期')
  expect(sheetText()).toContain('成本均价（元 / 股）')
  expect(sheetText()).toContain('起始持仓是当天快照')

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  expect(inputs.filter((input) => input.type === 'date')).toHaveLength(1)
  inputs[0]!.value = '10000'
  inputs[0]!.dispatchEvent(new Event('input', { bubbles: true }))
  inputs[1]!.value = '2.772'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  expect(sheetText()).toContain('持仓成本合计 ¥27,720.00')

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.holding.mock.calls[0]![0]).toMatchObject({
    market: 'shenzhen',
    code: '159915',
    shares: 10000,
    cost: 27720,
    price: 2.435
  })
  view.unmount()
})

test('asks before discarding an edited stock trade and keeps fields when continuing', async () => {
  const view = mount(StocksView, { attachTo: document.body })
  await flushPromises()

  await view.get('.position-row').trigger('click')
  const buy = Array.from(document.querySelectorAll<HTMLButtonElement>('.sheet button'))
    .find(button => button.textContent?.trim() === '买入')!
  buy.click()
  await flushPromises()
  const shares = document.querySelector<HTMLInputElement>('.sheet form input')!
  shares.value = '100'
  shares.dispatchEvent(new Event('input', { bubbles: true }))
  document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
  await flushPromises()

  const action = (label: string) => Array.from(document.querySelectorAll<HTMLButtonElement>('.sheet button'))
    .find(button => button.textContent?.trim() === label)
  expect(action('继续编辑')).toBeDefined()
  action('继续编辑')!.click()
  await flushPromises()
  expect(shares.isConnected).toBe(true)
  expect(shares.value).toBe('100')

  const attemptLeave = mocks.beforeRouteLeave.mock.lastCall![0]()
  await flushPromises()
  action('继续编辑')!.click()
  expect(await attemptLeave).toBe(false)
  await flushPromises()

  document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
  await flushPromises()
  action('放弃修改')!.click()
  await flushPromises()
  expect(shares.isConnected).toBe(false)
  view.unmount()
})

test('shows estimated today profit warning when today profit is incomplete', async () => {
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    todayProfitComplete: false
  })
  const view = mount(StocksView)
  await flushPromises()

  expect(view.get('.stock-hero .hero-meta').text()).toBe('今日盈亏为估算')
  expect(view.get('.stock-hero').text()).not.toContain('持有 1 只')
  expect(view.get('.stock-hero').text()).not.toContain('行情 ')
  view.unmount()
})

test('uses the shared ledger start date and skips a second overview when quotes are unchanged', async () => {
  const ledger = useLedgerStore()
  await ledger.load()
  mocks.ledger.mockClear()
  const view = mount(StocksView)
  try {
    await flushPromises()
    expect(mocks.ledger).not.toHaveBeenCalled()
    expect(mocks.autoRefresh).toHaveBeenCalledTimes(1)
    expect(mocks.overview).toHaveBeenCalledTimes(1)
  } finally {
    view.unmount()
  }
})

test('a failed manual refresh keeps holdings visible and can be retried locally', async () => {
  const view = mount(StocksView)
  try {
    await flushPromises()
    mocks.refresh.mockRejectedValueOnce(new Error('offline'))
    await view.get('[aria-label="同步行情"]').trigger('click')
    await flushPromises()
    expect(view.find('.hero-balance').exists()).toBe(true)
    expect(view.get('.quote-retry').text()).toContain('行情刷新失败')
    mocks.refresh.mockResolvedValueOnce({ updated: 1, succeeded: 1, failed: 0 })
    await view.get('.quote-retry button').trigger('click')
    await flushPromises()
    expect(view.find('.quote-retry').exists()).toBe(false)
  } finally {
    view.unmount()
  }
})

test('automatic enter refresh follows up 409 background run and reloads changed stocks', async () => {
  mocks.autoRefresh.mockRejectedValueOnce(new ApiError(409, '行情刷新正在进行中'))
  mocks.quoteStatus.mockResolvedValueOnce({
    isRunning: false,
    lastRun: {
      scope: 'stocks',
      coveredScopes: ['stocks'],
      stockAttempted: 1,
      stockSucceeded: 1,
      stockFailed: 0,
      updated: 1,
      confirmedBuys: 0,
      businessChanged: true,
      statusChanged: false,
      items: [],
      errors: []
    }
  })

  const view = mount(StocksView)
  try {
    await flushPromises()
    expect(mocks.quoteStatus).toHaveBeenCalledTimes(1)
    expect(mocks.overview).toHaveBeenCalledTimes(2)
  } finally {
    view.unmount()
  }
})

test('automatic enter refresh reloads stocks when only statusChanged (error added or recovered)', async () => {
  mocks.autoRefresh.mockResolvedValueOnce({
    scope: 'stocks',
    coveredScopes: ['stocks'],
    stockAttempted: 1,
    stockSucceeded: 0,
    stockFailed: 1,
    updated: 0,
    confirmedBuys: 0,
    businessChanged: false,
    statusChanged: true,
    items: [{ assetType: 'stock', positionId: 'stock-1', statusChanged: true }],
    errors: ['贵州茅台：网络超时']
  })
  mocks.overview
    .mockResolvedValueOnce(structuredClone(overview))
    .mockResolvedValueOnce({
      ...structuredClone(overview),
      positions: [{ ...position, lastQuoteError: '网络超时' }]
    })

  const view = mount(StocksView)
  try {
    await flushPromises()
    expect(mocks.overview).toHaveBeenCalledTimes(2)
    expect(view.get('.quote-retry').text()).toContain('1 项股票行情刷新失败')
  } finally {
    view.unmount()
  }
})

test('unmounting during automatic 409 follow-up stops further refreshes', async () => {
  let resolveStatus!: (status: { isRunning: boolean; lastRun: null }) => void
  mocks.autoRefresh.mockRejectedValueOnce(new ApiError(409, '行情刷新正在进行中'))
  mocks.quoteStatus.mockReturnValueOnce(new Promise(resolve => { resolveStatus = resolve }))

  const view = mount(StocksView)
  await flushPromises()
  view.unmount()

  resolveStatus({ isRunning: false, lastRun: null })
  await flushPromises()

  expect(mocks.autoRefresh).toHaveBeenCalledTimes(1)
  expect(mocks.overview).toHaveBeenCalledTimes(1)
})

test('re-entering stocks within 60 seconds on the same router still sends automatic check', async () => {
  vi.useFakeTimers()
  vi.setSystemTime(new Date('2026-12-24T07:04:50Z'))

  const first = mount(StocksView)
  await flushPromises()
  first.unmount()

  vi.setSystemTime(new Date('2026-12-24T07:05:10Z'))
  const second = mount(StocksView)
  try {
    await flushPromises()
    expect(mocks.autoRefresh).toHaveBeenCalledTimes(2)
    expect(claimQuoteRefresh(mocks.router as never, 'gold')).toBe(true)
    expect(claimQuoteRefresh(mocks.router as never, 'gold')).toBe(false)
  } finally {
    second.unmount()
  }
})

test('reloads stocks when missed 409 business change occurred before follow-up failed', async () => {
  vi.useFakeTimers()
  mocks.autoRefresh
    .mockRejectedValueOnce(new ApiError(409, '行情刷新正在进行中'))
    .mockRejectedValueOnce(new ApiError(500, '股票补查失败'))
  mocks.quoteStatus
    .mockResolvedValueOnce({
      isRunning: true,
      lastRun: null,
      businessChangeVersion: 0,
      statusChangeVersion: 0
    })
    .mockResolvedValueOnce({
      isRunning: false,
      lastRun: {
        scope: 'gold',
        coveredScopes: ['gold'],
        goldAttempted: 1,
        goldSucceeded: 1,
        goldFailed: 0,
        fundAttempted: 0,
        fundSucceeded: 0,
        fundFailed: 0,
        stockAttempted: 0,
        stockSucceeded: 0,
        stockFailed: 0,
        updated: 0,
        confirmedBuys: 0,
        businessChanged: false,
        statusChanged: false,
        items: [],
        errors: []
      },
      businessChangeVersion: 1,
      statusChangeVersion: 0
    })

  const view = mount(StocksView)
  try {
    await flushPromises()
    await vi.advanceTimersByTimeAsync(2_000)
    await flushPromises()
    expect(mocks.overview).toHaveBeenCalledTimes(2)
    expect(view.get('.quote-retry').text()).toContain('股票补查失败')
  } finally {
    view.unmount()
  }
})
