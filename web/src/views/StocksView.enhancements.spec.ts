import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { ApiError } from '../api/client'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { StockActivity, StockPosition } from '../types/stock'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import StocksView from './StocksView.vue'
import { todayInBusinessTimeZone } from '../utils/format'
import { useMessages } from '../composables/useMessage'
import { parseStockShares, stockTradeGross } from '../utils/stockPresentation'

const today = todayInBusinessTimeZone()

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  search: vi.fn(),
  buy: vi.fn(),
  sell: vi.fn(),
  holding: vi.fn(),
  refresh: vi.fn(),
  autoRefresh: vi.fn(),
  refreshOne: vi.fn(),
  quote: vi.fn(),
  ledger: vi.fn(),
  beforeRouteLeave: vi.fn<(guard: () => boolean | Promise<boolean>) => void>()
}))

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  onBeforeRouteLeave: mocks.beforeRouteLeave,
  useRoute: () => ({ name: 'stocks', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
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
  refreshQuotes: mocks.autoRefresh
}))

const position: StockPosition = {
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
      type: 'buy' as const,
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
  clear()
  vi.resetAllMocks()
  mocks.ledger.mockResolvedValue({ startDate: '2020-01-01', fundNotHeld: false, providentFundNotHeld: false, goldNotHeld: false, stockNotHeld: false })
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
    stockFailed: 0
  })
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

const fund: StockPosition = { ...position, id: 'fund', code: '508001', name: '沪市基金', value: 2000 }
const szFund: StockPosition = { ...fund, id: 'szfund', market: 'shenzhen', code: '180001', name: '深市基金' }
const oldDate = '2026-01-09'
const activity = overview.activities[0]!

function setOverview(positions: StockPosition[], activities: StockActivity[] = [activity]) {
  mocks.overview.mockResolvedValue({
    ...overview,
    positions,
    activities,
    totalValue: positions.reduce((sum, item) => sum + item.value, 0)
  })
}

let view: ReturnType<typeof mount<typeof StocksView>>
let preferences: ReturnType<typeof useHomePreferencesStore>

async function openPage(positions = [position]) {
  setOverview(positions)
  const pinia = createPinia()
  preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = false
  view = mount(StocksView, { attachTo: document.body, global: { plugins: [pinia], stubs: { RouterLink: true } } })
  await flushPromises()
}

afterEach(() => view?.unmount())

function element<T extends HTMLElement>(selector: string): T {
  const node = document.querySelector<T>(selector)
  if (!node) throw new Error(`Missing element: ${selector}`)
  return node
}

async function clickText(selector: string, text: string) {
  const node = Array.from(document.querySelectorAll<HTMLButtonElement>(selector))
    .find((button) => button.textContent?.trim() === text)
  if (!node) throw new Error(`Missing button: ${text}`)
  node.focus()
  node.click()
  await flushPromises()
}

const hero = (text: string) => clickText('.stock-actions button', text)
const detail = (text: string) => clickText('.detail-actions button', text)
const chip = (text: string) => clickText('.sell-quantities button', text)
const option = (group: string, text: string) => clickText(`[aria-label="${group}"] button`, text)
const form = () => element<HTMLFormElement>('.sheet form')
const inputs = () => Array.from(form().querySelectorAll('input'))
const selector = () => element<HTMLSelectElement>('.sheet select')
const save = () => element<HTMLButtonElement>('.sheet button[type="submit"]')
const sheetText = () => Array.from(document.querySelectorAll('.sheet')).at(-1)?.textContent ?? ''

async function input(index: number, value: string) {
  const field = inputs()[index]!
  field.value = value
  field.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}

async function select(id: string) {
  const field = selector()
  field.focus()
  field.value = id
  field.dispatchEvent(new Event('change', { bubbles: true }))
  await flushPromises()
}

function mockSellSuccess(shares = 100) {
  mocks.sell.mockResolvedValue({ position, activity: { ...activity, shares, type: 'sell' } })
}

test('Hero preselects a single holding and restores focus when the last sell removes the entry', async () => {
  await openPage()
  await hero('卖出')
  expect(sheetText()).toContain('卖出 贵州茅台')
  expect(form().querySelector('select')).toBeNull()
  await chip('全部')
  await input(1, '10')
  mockSellSuccess()
  setOverview([{ ...position, shares: 0, value: 0 }])
  save().click()
  await flushPromises()
  expect(mocks.sell).toHaveBeenCalledWith(expect.objectContaining({ positionId: position.id, shares: 100 }))
  expect(document.activeElement?.textContent?.trim()).toBe('买入')
  expect(view.find('.stock-actions').text()).not.toContain('卖出')
})

test('multiple holdings require selection; cancel restores select focus and confirm starts a fresh draft', async () => {
  await openPage([position, fund])
  await hero('卖出')
  expect(inputs()).toHaveLength(0)
  expect(save().disabled).toBe(true)
  await select(position.id)
  await input(0, '100')
  await input(1, '9')
  await input(2, oldDate)
  await input(3, '原草稿')
  await select(fund.id)
  expect(sheetText()).toContain('切换卖出标的')
  await clickText('.sheet button', '继续编辑')
  expect(selector().value).toBe(position.id)
  expect(document.activeElement).toBe(selector())
  expect(inputs().map((field) => field.value)).toEqual(['100', '9', oldDate, '原草稿'])
  await select(fund.id)
  await clickText('.sheet button', '放弃并切换')
  expect(selector().value).toBe(fund.id)
  expect(inputs().map((field) => field.value)).toEqual(['', '', today, ''])
})

test('a late reference quote cannot overwrite the next holding reference or the typed price', async () => {
  let complete!: (value: { price: number; priceDate: string }) => void
  mocks.quote.mockReturnValueOnce(new Promise((resolve) => { complete = resolve }))
  mocks.quote.mockResolvedValueOnce({ price: 12.34, priceDate: today })
  await openPage([position, fund])
  await hero('卖出')
  await select(position.id)
  await select(fund.id)
  await input(1, '9')
  complete({ price: 99.99, priceDate: today })
  await flushPromises()
  expect(sheetText()).toContain('12.34')
  expect(sheetText()).not.toContain('99.99')
  expect(inputs()[1]?.value).toBe('9')
  await clickText('.sheet button', '用参考价记账')
  expect(inputs()[1]?.value).toBe('12.34')
})

test('unknown outcomes freeze the original payload, including request ID, until retry resolves', async () => {
  let reject!: (error: unknown) => void
  mocks.sell.mockReturnValueOnce(new Promise((_, fail) => { reject = fail }))
  await openPage([position, fund])
  await hero('卖出')
  await select(position.id)
  await input(0, '100')
  await input(1, '10')
  save().click()
  await flushPromises()
  expect(selector().matches(':disabled')).toBe(true)
  reject(new ApiError(0, '请求超时'))
  await flushPromises()
  expect(sheetText()).toContain('原提交内容')
  expect(inputs()[0]?.matches(':disabled')).toBe(true)
  expect(selector().matches(':disabled')).toBe(true)
  mockSellSuccess()
  save().click()
  await flushPromises()
  expect(mocks.sell).toHaveBeenCalledTimes(2)
  expect(mocks.sell.mock.calls[1]).toEqual(mocks.sell.mock.calls[0])
  expect(mocks.sell.mock.calls[0]?.[0]).not.toHaveProperty('expectedVersion')
})

test('a reused request ID stops further submissions until the original record is checked', async () => {
  await openPage()
  await hero('卖出')
  await chip('全部')
  await input(1, '10')
  mocks.sell.mockRejectedValueOnce(new ApiError(409, '该请求标识已用于其他内容，请核对原记录后重新操作。'))
  save().click()
  await flushPromises()
  expect(sheetText()).toContain('请核对原记录')
  expect(save().disabled).toBe(true)
  expect(mocks.sell).toHaveBeenCalledTimes(1)
})

test.each(['closed', 'missing'])('a refresh invalidates a %s sell target', async (state) => {
  await openPage()
  await hero('卖出')
  await chip('全部')
  await input(1, '10')
  setOverview(state === 'closed' ? [{ ...position, shares: 0 }] : [])
  element<HTMLButtonElement>('[aria-label="同步行情"]').click()
  await flushPromises()
  expect(sheetText()).toContain('已清仓或不存在')
  expect(save().disabled).toBe(true)
})

test.each([
  ['买入', '股票数量须为 100 股的整数倍'],
  ['卖出', '股票数量须为 100 股的整数倍'],
  ['核对持仓', '持有数量须为 100 股的整数倍，清仓可填 0']
])('%s enforces board lots and uses numeric native input attributes', async (action, message) => {
  await openPage()
  await view.get('.position-row').trigger('click')
  await detail(action)
  const shares = inputs()[0]!
  expect(shares.inputMode).toBe('numeric')
  expect(shares.pattern).toBe('[0-9]*')
  if (action !== '核对持仓') await input(1, '10')

  await input(0, '')
  expect(sheetText()).not.toContain(message)
  expect(save().disabled).toBe(true)

  for (const invalid of ['10', '150', '100.5']) {
    await input(0, invalid)
    expect(sheetText()).toContain(message)
    expect(shares.validity.patternMismatch).toBe(invalid === '100.5')
    expect(save().disabled).toBe(true)
  }

  await input(0, '0')
  expect(save().disabled).toBe(action !== '核对持仓')
  await input(0, '100')
  expect(sheetText()).not.toContain(message)
  expect(form().checkValidity()).toBe(true)
  expect(save().disabled).toBe(false)
})

test('buy estimate rounds affordable quantity down to a board lot', async () => {
  await openPage()
  await view.get('.position-row').trigger('click')
  await detail('买入')
  await input(1, '31')
  expect(sheetText()).toMatch(/最多可买\s+200\s+股/)
  await input(1, '100')
  expect(sheetText()).toMatch(/最多可买\s+0\s+股/)
})

test.each([
  [100, [null, null, '100']],
  [200, [null, '100', '200']],
  [500, ['100', '200', '500']],
  [50, [null, null, null]],
  [250, [null, '100', null]],
  [100.5, [null, null, null]],
  [1_000_100, ['250000', '500000', '1000100']]
] as const)('sell shortcuts and native submission for %s held shares', async (shares, quantities) => {
  await openPage([{ ...position, shares }])
  await hero('卖出')
  const buttons = Array.from(form().querySelectorAll<HTMLButtonElement>('.sell-quantities button'))
  expect(buttons.map((button) => button.type)).toEqual(['button', 'button', 'button'])
  for (const [index, label] of ['1/4', '1/2', '全部'].entries()) {
    const quantity = quantities[index]
    expect(buttons[index]?.disabled).toBe(quantity === null)
    if (quantity !== null) {
      await chip(label)
      expect(inputs()[0]?.value).toBe(quantity)
    }
  }
  const selectedQuantity = quantities[2] ?? quantities[1] ?? quantities[0]
  await input(1, '0.01')
  if (!selectedQuantity) {
    expect(inputs()[0]?.value).toBe('')
    expect(save().disabled).toBe(true)
    return
  }
  expect(form().checkValidity()).toBe(true)
  mockSellSuccess(Number(selectedQuantity))
  save().click()
  await flushPromises()
  expect(mocks.sell).toHaveBeenCalledWith(expect.objectContaining({ shares: Number(selectedQuantity) }))
})

test('historical sells label the current snapshot even for the smallest allowed trade', async () => {
  await openPage()
  await hero('卖出')
  await input(2, oldDate)
  expect(sheetText()).toContain('当前持仓快照')
  await input(0, '100')
  await input(1, '0.0001')
  expect(sheetText()).toContain('¥0.01')
  expect(save().disabled).toBe(false)
})

test('stock shares preserve the holding cap and trade gross uses half-even rounding', () => {
  expect(parseStockShares('1000000000')).toBe(1_000_000_000)
  expect(parseStockShares('1000000100')).toBeNull()
  expect(stockTradeGross(0.5, 0.01).toNumber()).toBe(0)
  expect(stockTradeGross(0.5, 0.03).toNumber()).toBe(0.02)
})

function rowCodes() {
  return view.findAll('.position-code-line').map((row) => row.text().slice(0, 6))
}

test('shows all active holdings in one list with market names and a profit view switch in the heading', async () => {
  const bjStock: StockPosition = { ...position, id: 'bj', market: 'beijing', code: '920001', name: '瑞华技术', value: 3000 }
  await openPage([position, fund, bjStock, szFund])
  expect(view.findAll('.market-group')).toHaveLength(1)
  const holdings = view.get('section.market-group.flat-positions')
  expect(holdings.get('.section-head h2').text()).toBe('持仓')
  expect(holdings.findAll('.position-code-line').map((row) => row.text())).toEqual([
    '920001 · 北交所 · 100 股',
    '180001 · 深市 · 100 股',
    '508001 · 沪市 · 100 股',
    '600519 · 沪市 · 100 股'
  ])
  expect(holdings.get('.position-list').text()).toContain('13.04%')
  expect(view.find('[aria-label="持仓分组"]').exists()).toBe(false)
  expect(view.find('[aria-label="持仓排序"]').exists()).toBe(false)
  const controls = holdings.get('.section-head [aria-label="持仓视角"]')
  expect(holdings.findAll('button:not(.position-row)').map((button) => button.text())).toEqual(['今日盈亏', '总收益'])
  expect(controls.get('[aria-pressed="true"]').text()).toBe('今日盈亏')
  expect(holdings.get('.position-row').text()).not.toContain('总收益率')
  await option('持仓视角', '总收益')
  expect(controls.get('[aria-pressed="true"]').text()).toBe('总收益')
  expect(holdings.get('.position-row').text()).toContain('总收益率')
  expect(rowCodes()).toEqual([bjStock.code, szFund.code, fund.code, position.code])
})

test('Hero uses the newest usable quote date and rows show older, zero, and missing daily profits', async () => {
  await openPage([
    { ...position, todayProfit: -12 },
    { ...fund, todayProfit: 1000, priceDate: oldDate },
    { ...szFund, todayProfit: 0 },
    { ...position, id: 'missing', code: '600999', todayProfit: null }
  ])
  expect(view.get('.stock-hero').text()).toContain('今日盈亏仅统计最新行情日，含部分行情')
  expect(view.get('.hero-today b').text()).toBe('−12.00')
  const row = (code: string) => view.findAll('.position-row').find((item) => item.text().includes(code))!
  expect(row(fund.code).text()).toContain('最近 1月9日 +1,000.00')
  expect(row(szFund.code).text()).toContain('今日 0.00')
  expect(row('600999').text()).toContain('今日 —')
})

test('activities filter by raw type, preserve source order and show an empty result', async () => {
  await openPage()
  setOverview([position], [
    { ...activity, id: 'c', type: 'correction' },
    activity,
    { ...activity, id: 'o', type: 'opening' }
  ])
  element<HTMLButtonElement>('[aria-label="同步行情"]').click()
  await flushPromises()
  const types = () => view.findAll('.activity-type').map((item) => item.text())
  expect(types()).toEqual(['核对', '买入', '建仓'])
  await option('交易记录筛选', '卖出')
  expect(view.text()).toContain('近期记录中暂无此类交易')
  await option('交易记录筛选', '买入')
  expect(types()).toEqual(['买入'])
  await option('交易记录筛选', '建仓与核对')
  expect(types()).toEqual(['核对', '建仓'])
  await option('交易记录筛选', '全部')
  expect(types()).toEqual(['核对', '买入', '建仓'])
})

test('privacy masks private prices, zero profits and trade meta, and orders holdings by code', async () => {
  await openPage([{ ...position, value: 3000, price: 99.4321, hasEffectiveQuote: false, todayProfit: 0 }, {
    ...fund, cost: 0, holdingProfit: 999, todayProfit: 0
  }])
  expect(rowCodes()).toEqual([position.code, fund.code])
  expect(view.get('.hero-today b').text()).toBe('0.00')
  await view.findAll('.position-row')[0]!.trigger('click')
  await flushPromises()
  expect(sheetText()).toContain('100 股')
  preferences.amountsMasked = true
  await flushPromises()
  expect(rowCodes()).toEqual([fund.code, position.code])
  expect(view.text()).not.toContain('金额已隐藏，暂按代码排序')
  expect(view.find('[aria-label="持仓排序"]').exists()).toBe(false)
  expect(view.get('.hero-today b').text()).toBe('¥••••')
  expect(view.get('.hero-today b').classes()).toEqual([])
  expect(view.text()).toContain('现价 ••••')
  expect(view.text()).not.toContain('99.4321')
  expect(sheetText()).not.toContain('99.4321')
  expect(sheetText()).not.toContain('100 股')
  expect(view.get('.activity-meta').text()).toContain('成本 ••••')
  expect(element('.sheet .activity-meta').textContent).toContain('成本 ••••')
  await detail('卖出')
  expect(form().querySelector('.sell-quantities')).toBeNull()
  expect(inputs()[0]?.placeholder).toBe('输入卖出股数')
  await input(0, '200')
  await input(1, '10')
  expect(sheetText()).toContain('卖出数量超过当前可卖持仓')
  await input(0, '100')
  expect(sheetText()).toMatch(/预计收益\s+••••/)
  mockSellSuccess()
  save().click()
  await flushPromises()
  expect(messages.value.at(-1)?.text).toBe('已记录卖出')
  preferences.amountsMasked = false
  await flushPromises()
  expect(rowCodes()).toEqual([position.code, fund.code])
})

test('holding privacy preserves edited fields and exact original total cost when prefill is unchanged', async () => {
  await openPage([{ ...position, shares: 10000, cost: 10000.01, averageCost: 1 }])
  await view.get('.position-row').trigger('click')
  await detail('核对持仓')
  preferences.amountsMasked = true
  await flushPromises()
  expect(inputs().slice(0, 2).map((field) => field.value)).toEqual(['', ''])
  expect(save().disabled).toBe(true)
  await input(0, '10000')
  preferences.amountsMasked = false
  await flushPromises()
  expect(inputs().slice(0, 2).map((field) => field.value)).toEqual(['10000', '1'])
  preferences.amountsMasked = true
  await flushPromises()
  expect(inputs().slice(0, 2).map((field) => field.value)).toEqual(['10000', ''])
  await input(1, '1.0000')
  mocks.holding.mockResolvedValue({ position, activity })
  save().click()
  await flushPromises()
  expect(mocks.holding).toHaveBeenCalledWith(expect.objectContaining({ shares: 10000, cost: 10000.01 }))
  expect(messages.value.at(-1)?.text).toBe('已更新持仓')
})

test.each([true, false])('holding 409 preserves the draft and gates submission after refresh success=%s', async (refreshSucceeds) => {
  await openPage()
  await view.get('.position-row').trigger('click')
  await detail('核对持仓')
  await input(0, '200')
  expect(form().checkValidity()).toBe(true)
  mocks.holding.mockRejectedValueOnce(new ApiError(409, '持仓已变化，请刷新后重新核对。'))
  if (refreshSucceeds) setOverview([{ ...position, version: 2, cost: 1100 }])
  else mocks.overview.mockRejectedValueOnce(new Error('connection failed'))
  save().click()
  await flushPromises()
  expect(inputs()[0]?.value).toBe('200')
  expect(save().disabled).toBe(true)
  if (refreshSucceeds) {
    await clickText('.sheet button', '已重新核对')
    mocks.holding.mockResolvedValue({ position, activity })
    save().click()
    await flushPromises()
    expect(mocks.holding.mock.calls[1]?.[0]).toMatchObject({ expectedVersion: 2, shares: 200 })
    expect(mocks.holding.mock.calls[1]?.[0].requestId).not.toBe(mocks.holding.mock.calls[0]?.[0].requestId)
  } else {
    expect(sheetText()).toContain('重新加载')
  }
})

test('amount privacy conceals a quantity filled by the sell shortcut and preserves manual entries', async () => {
  await openPage([{ ...position, shares: 300 }])
  await hero('卖出')
  await chip('全部')
  expect(inputs()[0]?.value).toBe('300')
  preferences.amountsMasked = true
  await flushPromises()
  expect(inputs()[0]?.value).toBe('')
  await input(0, '100')
  preferences.amountsMasked = false
  await flushPromises()
  expect(inputs()[0]?.value).toBe('100')
})

test('amount privacy conceals a private cached reference price applied before masking', async () => {
  await openPage([{ ...position, price: 99.4321, hasEffectiveQuote: false }])
  mocks.quote.mockRejectedValueOnce(new Error('quote unavailable'))
  await hero('卖出')
  await clickText('.sheet button', '用参考价记账')
  expect(inputs()[1]?.value).toBe('99.4321')
  preferences.amountsMasked = true
  await flushPromises()
  expect(inputs()[1]?.value).toBe('')
  expect(sheetText()).not.toContain('99.4321')
})

test('masked buy accepts a board lot via native submission and uses a generic receipt', async () => {
  await openPage()
  await view.get('.position-row').trigger('click')
  await detail('买入')
  await input(0, '100')
  await input(1, '10')
  preferences.amountsMasked = true
  await flushPromises()
  expect(sheetText()).not.toContain('最多可买')
  expect(sheetText()).toMatch(/成交金额\s+¥••••/)
  expect(form().checkValidity()).toBe(true)
  mocks.buy.mockResolvedValue({ position, activity })
  save().click()
  await flushPromises()
  expect(mocks.buy).toHaveBeenCalledWith(expect.objectContaining({ shares: 100 }))
  expect(messages.value.at(-1)?.text).toBe('已记录买入')
})

test('the activity filter shows sales', async () => {
  await openPage()
  setOverview([position], [{ ...activity, type: 'sell' }, { ...activity, id: 'b' }])
  element<HTMLButtonElement>('[aria-label="同步行情"]').click()
  await flushPromises()
  await option('交易记录筛选', '卖出')
  expect(view.findAll('.activity-type').map((item) => item.text())).toEqual(['卖出'])
})

test('holding correction distinguishes erased shares from explicit zero', async () => {
  await openPage()
  await view.get('.position-row').trigger('click')
  await detail('核对持仓')
  await input(0, '')
  expect(save().disabled).toBe(true)
  await input(0, '0')
  mocks.holding.mockResolvedValue({ position, activity })
  save().click()
  await flushPromises()
  expect(mocks.holding).toHaveBeenCalledWith(expect.objectContaining({ shares: 0, cost: 0, expectedVersion: 1 }))
})

test('a closed holding stays hidden on the main page even when amounts are masked', async () => {
  await openPage([position, { ...fund, shares: 0, value: 0, realizedProfit: 932.12 }])
  expect(view.find('.closed-block').exists()).toBe(false)
  expect(view.get('.pnl-entry-button').attributes('aria-label')).toBe('股票盈亏')
  preferences.amountsMasked = true
  await flushPromises()
  expect(view.find('.closed-block').exists()).toBe(false)
})

test('masking after a rejected sale conceals any account values in the server message', async () => {
  await openPage()
  await hero('卖出')
  await input(0, '100')
  await input(1, '10')
  mocks.sell.mockRejectedValueOnce(new ApiError(400, '历史当日可卖 1.2345 股。'))
  save().click()
  await flushPromises()
  expect(sheetText()).toContain('1.2345')
  preferences.amountsMasked = true
  await flushPromises()
  expect(sheetText()).not.toContain('1.2345')
  expect(sheetText()).toContain('保存失败')
})
