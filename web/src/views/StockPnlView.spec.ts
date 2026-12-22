import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import StockPnlView from './StockPnlView.vue'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { StockOverview, StockPosition } from '../types/stock'
import { todayInBusinessTimeZone } from '../utils/format'

const today = todayInBusinessTimeZone()

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  push: vi.fn(),
  replace: vi.fn(),
  back: vi.fn()
}))

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  useRoute: () => ({ name: 'stock-pnl', query: {} }),
  useRouter: () => ({
    push: mocks.push,
    replace: mocks.replace,
    back: mocks.back,
    options: { history: { state: { back: '/stocks' } } }
  })
}))

vi.mock('../api/stocks', () => ({
  fetchStockOverview: mocks.overview
}))

const closedWinner: StockPosition = {
  id: 'stock-1',
  market: 'shenzhen',
  code: '300750',
  name: '宁德时代',
  currency: 'CNY',
  shares: 0,
  cost: 0,
  averageCost: null,
  price: 262,
  priceDate: today,
  previousClose: 258,
  previousCloseDate: today,
  value: 0,
  holdingProfit: 0,
  realizedProfit: 9850,
  todayProfit: null,
  todayProfitComplete: true,
  historyConfirmed: true,
  hasEffectiveQuote: true,
  version: 2,
  lastQuoteAttemptAt: null,
  lastQuoteSource: null,
  lastQuoteError: null
}

const activeWinner: StockPosition = {
  ...closedWinner,
  id: 'stock-2',
  market: 'shanghai',
  code: '600519',
  name: '贵州茅台',
  shares: 100,
  cost: 150000,
  averageCost: 1500,
  price: 1531.8,
  value: 153180,
  holdingProfit: 3180,
  realizedProfit: 1500,
  todayProfit: 820
}

const closedLoser: StockPosition = {
  ...closedWinner,
  id: 'stock-3',
  market: 'shanghai',
  code: '603259',
  name: '药明康德',
  shares: 0,
  realizedProfit: -4120
}

const sampleOverview: StockOverview = {
  isConfigured: true,
  positionCount: 3,
  totalCost: 150000,
  totalValue: 153180,
  todayProfit: 820,
  todayProfitComplete: true,
  todayProfitDate: today,
  holdingProfit: 3180,
  realizedProfit: 7230,
  cashBalance: 10000,
  positions: [activeWinner, closedLoser, closedWinner],
  activities: [
    {
      id: 'act-1',
      positionId: 'stock-1',
      positionName: '宁德时代',
      type: 'sell',
      shares: 200,
      amount: 52400,
      cashEffect: 52400,
      fee: 0,
      price: 262,
      businessDate: today,
      note: '清仓止盈',
      createdAt: `${today}T02:00:00Z`
    }
  ],
  historyConfirmed: true,
  hasEffectiveQuotes: true
}

let pinia: ReturnType<typeof createPinia>
let preferences: ReturnType<typeof useHomePreferencesStore>
let view: ReturnType<typeof mount> | null = null

beforeEach(() => {
  vi.clearAllMocks()
  pinia = createPinia()
  preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = false
  mocks.overview.mockResolvedValue(structuredClone(sampleOverview))
})

afterEach(() => {
  view?.unmount()
  view = null
  document.body.innerHTML = ''
})

test('renders total PnL breakdown, highlights, filtering, sorting, and detail sheet', async () => {
  view = mount(StockPnlView, { global: { plugins: [pinia] }, attachTo: document.body })
  await flushPromises()

  expect(view.get('h1').text()).toBe('股票盈亏')
  expect(view.get('.hero-balance').text()).toContain('+10,410.00')
  expect(view.get('.hero-balance').classes()).toContain('amount-gain')
  expect(view.get('.hero-meta').text()).not.toContain('共 3 只标的')
  expect(view.get('.hero-meta').text()).toContain('盈 2 / 亏 1')
  expect(view.get('.hero-meta').text()).toContain('胜率 66.7%')

  const highlights = view.findAll('.highlight-card')
  expect(highlights).toHaveLength(2)
  expect(highlights[0]!.text()).toContain('最赚标的')
  expect(highlights[0]!.text()).toContain('宁德时代')
  expect(highlights[0]!.text()).toContain('+9,850.00')
  expect(highlights[1]!.text()).toContain('最亏标的')
  expect(highlights[1]!.text()).toContain('药明康德')
  expect(highlights[1]!.text()).toContain('−4,120.00')

  // Default order: desc (highest profit first)
  expect(view.findAll('.pnl-row .pnl-name strong').map((el) => el.text())).toEqual([
    '宁德时代',
    '贵州茅台',
    '药明康德'
  ])

  // Sort ascending (biggest loss first)
  await view.findAll('.sort-chip').find((b) => b.text() === '亏最多')!.trigger('click')
  expect(view.findAll('.pnl-row .pnl-name strong').map((el) => el.text())).toEqual([
    '药明康德',
    '贵州茅台',
    '宁德时代'
  ])

  // Filter closed only
  await view.findAll('.sort-chip').find((b) => b.text().startsWith('已清仓'))!.trigger('click')
  expect(view.findAll('.pnl-row .pnl-name strong').map((el) => el.text())).toEqual([
    '药明康德',
    '宁德时代'
  ])
  const closedWinnerRow = view.findAll('.pnl-row')[1]!
  expect(closedWinnerRow.get('.pnl-sub').text()).toBe('300750')
  expect(closedWinnerRow.get('.pnl-side small').text()).toBe('已实现收益')

  // Click closed stock to inspect its detail and activity history
  await closedWinnerRow.trigger('click')
  await flushPromises()
  const sheetText = document.body.textContent ?? ''
  expect(sheetText).toContain('该股票记录')
  expect(sheetText).toContain('卖出')
  expect(sheetText).toContain('宁德时代')
  expect(sheetText).not.toContain('股票 | ')
  expect(sheetText).toContain('+52,400.00元')
})

test('masks amounts, hides direction classes, hides highlights and bars, and sorts by code in privacy mode', async () => {
  // 故意让按收益降序 (600519 > 000001 > 300750) 与按代码升序 (000001 < 300750 < 600519) 不同，防止排序泄漏。
  const sortedDiffPositions: StockPosition[] = [
    { ...activeWinner, id: 'p-1', code: '600519', name: '贵州茅台', holdingProfit: 9000, realizedProfit: 0 },
    { ...closedWinner, id: 'p-2', code: '000001', name: '平安银行', realizedProfit: 1200 },
    { ...closedLoser, id: 'p-3', code: '300750', name: '宁德时代', realizedProfit: -3000 }
  ]
  mocks.overview.mockResolvedValue({
    ...structuredClone(sampleOverview),
    positions: sortedDiffPositions,
    activities: [
      {
        ...sampleOverview.activities[0]!,
        positionId: 'p-2',
        positionName: '平安银行'
      }
    ]
  })

  preferences.amountsMasked = true
  view = mount(StockPnlView, { global: { plugins: [pinia] }, attachTo: document.body })
  await flushPromises()

  expect(view.get('.hero-balance').text()).toBe('••••')
  expect(view.find('.amount-gain, .amount-loss').exists()).toBe(false)
  expect(view.find('.pnl-highlights').exists()).toBe(false)
  expect(view.find('.bar-track').exists()).toBe(false)
  expect(view.find('.hero-meta').exists()).toBe(false)
  expect(view.text()).not.toContain('共 3 只标的')
  expect(view.text()).not.toContain('胜率')

  // 按股票代码排序：000001 -> 300750 -> 600519
  expect(view.findAll('.pnl-row .pnl-name strong').map((el) => el.text())).toEqual([
    '平安银行',
    '宁德时代',
    '贵州茅台'
  ])

  // 打开详情后核验金额、股数、成本及流水均已脱敏且不带方向色类
  await view.findAll('.pnl-row')[0]!.trigger('click')
  await flushPromises()
  const sheetText = document.body.textContent ?? ''
  expect(sheetText).toContain('••••')
  expect(sheetText).not.toContain('1,200.00')
  expect(sheetText).not.toContain('52,400.00')
  expect(document.body.querySelector('.amount-gain, .amount-loss')).toBeNull()
})

test('shows cached quote hint, handles empty state and flat-profit win rate', async () => {
  const flatPosition: StockPosition = {
    ...closedWinner,
    id: 'flat-1',
    code: '000002',
    name: '万科A',
    realizedProfit: 0
  }
  mocks.overview.mockResolvedValueOnce({
    ...structuredClone(sampleOverview),
    positions: [closedWinner, flatPosition],
    hasEffectiveQuotes: false
  })
  view = mount(StockPnlView, { global: { plugins: [pinia] }, attachTo: document.body })
  await flushPromises()

  expect(view.text()).toContain('部分持仓的日期或行情依据不足，当前估值为缓存值。')
  expect(view.get('.hero-meta').text()).toContain('盈 1 / 亏 0')
  expect(view.get('.hero-meta').text()).toContain('胜率 50.0%')
  expect(view.findAll('.highlight-card')).toHaveLength(1)

  await view.findAll('.sort-chip').find((b) => b.text().startsWith('持有中'))!.trigger('click')
  expect(view.text()).toContain('暂无持有中股票')
})
