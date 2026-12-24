import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { nextTick } from 'vue'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import FundsView from './FundsView.vue'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { FundOverview, FundPosition } from '../types/fund'
import type { FundReturn, FundReturnDay } from '../types/fundReturn'
import { buildFallbackFunds } from '../utils/fundAggregation'
import { todayInBusinessTimeZone } from '../utils/format'

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  plans: vi.fn(),
  returns: vi.fn(),
  day: vi.fn(),
  confirmSell: vi.fn(),
  arriveSell: vi.fn(),
  search: vi.fn(),
  quoteStatus: vi.fn(),
  chartOption: vi.fn()
}))

vi.mock('vue-router', () => ({
  onBeforeRouteLeave: vi.fn(),
  useRoute: () => ({ params: {}, path: '/funds' }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
}))
vi.mock('../api/funds', () => ({
  fetchFundOverview: mocks.overview,
  fetchFundReturns: mocks.returns,
  fetchFundReturnDay: mocks.day,
  searchFunds: mocks.search,
  confirmFundSell: mocks.confirmSell,
  arriveFundSell: mocks.arriveSell
}))
vi.mock('../api/plans', () => ({ fetchPlanOverview: mocks.plans }))
vi.mock('../api/quotes', async importOriginal => ({
  ...await importOriginal<typeof import('../api/quotes')>(),
  fetchQuoteStatus: mocks.quoteStatus,
  refreshQuotes: vi.fn()
}))
vi.mock('../utils/chartRuntime', () => ({
  loadChartRuntime: async () => ({
    init: () => ({ setOption: mocks.chartOption, dispose: vi.fn(), resize: vi.fn() })
  })
}))

const position: FundPosition = {
  id: 'p1', name: '基金甲', code: '000001', shareClass: 'A', platform: '券商直销',
  shares: 25.125, cost: 251.25, netValue: 12.125, netValueDate: '2026-10-20', value: 304.64,
  holdingProfit: 53.39, realizedProfit: 22.23, lastQuoteAttemptAt: null, lastQuoteSource: null,
  lastQuoteError: null, groupId: 'g1', groupName: '长期', historyConfirmed: true, hasEffectiveQuote: true,
  dailyProfit: 13.32, dailyProfitRate: 4.57, hasDailyProfit: true, dailyProfitDate: '2026-10-20'
}
const otherPosition: FundPosition = {
  ...position, id: 'p2', name: '基金乙', code: '000002', groupId: null, groupName: null
}
const pendingBase = {
  positionId: position.id, positionName: position.name, businessDate: '2026-10-20', note: null
}
const pendingBuy = {
  ...pendingBase, transactionId: 'buy1', amount: 321.43, fee: 4.56, tradeDate: '2026-10-20',
  confirmationDate: '2026-10-22', canCancel: false
}
const sell = { ...pendingBase, transactionId: 'sell1', shares: 11.4321, canCancel: false }
const arrival = { ...pendingBase, transactionId: 'arrive1', amount: 107.89, shares: 5 }
const baseOverview: FundOverview = {
  historyConfirmed: true, hasEffectiveQuotes: true, totalValue: 609.28, totalCost: 502.5,
  holdingProfit: 106.78, totalRealizedProfit: 44.46, cashBalance: 4987.61, positions: [position, otherPosition],
  activities: [{
    id: 'done1', positionId: position.id, positionName: position.name, type: 'buy', shares: 8,
    amount: 88.99, cashEffect: -88.99, netValue: null, businessDate: '2026-10-20',
    note: null, createdAt: '2026-10-20T01:00:00Z', fee: 0, linkedTransactionId: null
  }],
  pendingAmount: 642.86, pendingArrivalAmount: arrival.amount,
  pendingBuys: [pendingBuy, { ...pendingBuy, transactionId: 'buy2', positionId: 'p2', positionName: '基金乙' }],
  sellApplications: [sell], pendingArrivals: [arrival], funds: [],
  groups: [{ id: 'g1', name: '长期', sortOrder: 0, fundCount: 1, positionCount: 1, confirmedValue: 304.64 }]
}
const disclosure = {
  disclosedFunds: 1, totalFunds: 1, coveredPositions: 1, totalPositions: 1, isComplete: true, status: 'complete'
} as const
const returns: FundReturn = {
  range: 'month', from: '2026-10-01', to: '2026-10-20', intervalFrom: '2026-10-01',
  openingAssetValue: 1000, closingAssetValue: 1234.56, netTransfer: 0, reconciliationDifference: 0,
  intervalProfit: 234.56, holdingProfit: -45.67, holdingRate: -4.567, intervalRate: 23.456, disclosureDays: 2,
  isComplete: true, funds: [], notes: [],
  points: [
    { ...disclosure, date: '2026-10-19', dailyProfit: 300, cumulativeProfit: 300, fundValue: 1300, hasDisclosure: true },
    { ...disclosure, date: '2026-10-20', dailyProfit: -65.44, cumulativeProfit: 234.56, fundValue: 1234.56, hasDisclosure: true }
  ]
}
const day: FundReturnDay = {
  ...disclosure, date: '2026-10-20', totalProfit: -65.44, notes: [],
  positions: [{
    positionId: position.id, name: position.name, shareClass: position.shareClass, platform: position.platform,
    value: 1234.56, dailyProfit: -65.44, netValue: position.netValue, netValueDate: position.netValueDate,
    hasDisclosure: true, isComplete: true, status: 'complete', note: null
  }]
}

let view: VueWrapper
let preferences: ReturnType<typeof useHomePreferencesStore>

beforeEach(() => {
  vi.clearAllMocks()
  mocks.overview.mockResolvedValue(structuredClone(baseOverview))
  mocks.returns.mockResolvedValue(returns)
  mocks.day.mockResolvedValue(day)
  mocks.quoteStatus.mockResolvedValue({ isRunning: false, lastRun: null })
  mocks.plans.mockResolvedValue({ plans: [{
    id: 'sip', type: 'fundSip', name: '定投甲', amount: 223.71, cycle: 'monthly',
    dayOfMonth: 15, dayOfWeek: null, time: '09:00', isActive: true, fundPositionId: position.id,
    fundPositionName: position.name, nextDueDate: null
  }] })
  mocks.search.mockResolvedValue([{
    code: position.code, name: position.name, baseName: position.name, shareClass: position.shareClass,
    fundType: '指数型', isQdii: false, confirmationDelayDays: 1
  }])
})

afterEach(() => {
  view?.unmount()
  vi.useRealTimers()
  document.body.innerHTML = ''
})

async function mountView(data = baseOverview, masked = false) {
  const pinia = createPinia()
  preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = masked
  mocks.overview.mockResolvedValue(structuredClone(data))
  view = mount(FundsView, { attachTo: document.body, global: { plugins: [pinia], stubs: { RouterLink: true } } })
  await flushPromises()
}

async function tab(label: string) {
  await view.findAll('.view-tabs button').find((item) => item.text().startsWith(label))!.trigger('click')
  await flushPromises()
}

function sheet() {
  return document.querySelector<HTMLElement>('.sheet')!
}

function input(label: string) {
  return [...sheet().querySelectorAll('label')]
    .find((item) => item.querySelector('span')?.textContent === label)!
    .querySelector('input')!
}

function fill(field: HTMLInputElement, value: string) {
  field.value = value
  field.dispatchEvent(new Event('input', { bubbles: true }))
}

function submitSheet() {
  sheet().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  return flushPromises()
}

test('provides three quick actions and restores focus when the action menu closes', async () => {
  await mountView()
  const quick = view.findAll('.funds-quick-actions button')
  expect(quick.map((button) => button.text())).toEqual(['买入', '卖出', '录入持仓'])
  expect(quick[0]!.classes()).toContain('action-primary')
  expect(quick[1]!.classes()).toContain('action-secondary')
  expect(quick[2]!.classes()).toContain('action-secondary')

  const toggle = view.get('button[aria-label="记录投资"]')
  expect(toggle.attributes('aria-haspopup')).toBe('menu')
  expect(toggle.attributes('aria-expanded')).toBe('false')
  await toggle.trigger('click')
  const items = view.findAll('[role="menuitem"]')
  expect(items.map((item) => item.text())).toEqual(['录入持仓', '买入', '卖出'])
  expect(document.activeElement).toBe(items[0]!.element)
  await items[0]!.trigger('keydown', { key: 'ArrowDown' })
  expect(document.activeElement).toBe(items[1]!.element)
  await items[1]!.trigger('keydown', { key: 'Escape' })
  expect(toggle.attributes('aria-expanded')).toBe('false')
  expect(document.activeElement).toBe(toggle.element)

  await toggle.trigger('click')
  await view.get('.funds-header h1').trigger('click')
  expect(view.find('[role="menu"]').exists()).toBe(false)
  expect(document.activeElement).toBe(toggle.element)

  await toggle.trigger('click')
  await view.findAll('[role="menuitem"]')[2]!.trigger('click')
  expect(toggle.attributes('aria-expanded')).toBe('false')
  expect(sheet().textContent).toContain('申请赎回基金')
})

test('shows only the opening quick action when there are no positions', async () => {
  await mountView({ ...baseOverview, positions: [], pendingBuys: [], sellApplications: [], pendingArrivals: [] })
  expect(view.findAll('.funds-quick-actions button').map((item) => item.text())).toEqual(['录入持仓'])
  expect(view.get('.funds-quick-actions button').classes()).toContain('action-primary')
  expect(view.find('.funds-pending-reminder').exists()).toBe(false)
  await view.get('.funds-quick-actions button').trigger('click')
  expect(sheet().textContent).toContain('录入基金持仓')
})

test('summarizes scoped pending DTOs and clears conflicting activity filters', async () => {
  await mountView()
  await view.findAll('.group-pill').find((item) => item.text() === '长期')!.trigger('click')
  const reminder = () => view.get('.funds-pending-reminder')
  expect(reminder().text()).toContain('1 笔待确认买入')
  expect(reminder().text()).toContain('扣款 ¥321.43')
  expect(reminder().text()).toContain('1 笔赎回申请中')
  expect(reminder().text()).toContain('1 笔待到账 ¥107.89')
  expect(reminder().text()).not.toContain('11.4321')
  preferences.amountsMasked = true
  await nextTick()
  expect(reminder().text()).toContain('¥••••')
  expect(reminder().text()).not.toMatch(/321\.43|107\.89/)

  await tab('交易记录')
  await view.get('select[aria-label="交易状态"]').setValue('done')
  expect(view.get('.activity-side b').text()).toBe('••••')
  preferences.amountsMasked = false
  await nextTick()
  expect(view.get('.activity-side b').text()).toBe('88.99元')
  preferences.amountsMasked = true
  await view.get('select[aria-label="交易类型"]').setValue('buy')
  await tab('持仓明细')
  await reminder().trigger('click')
  expect(view.get('.group-pill.active').text()).toBe('长期')
  expect(view.get<HTMLSelectElement>('select[aria-label="交易状态"]').element.value).toBe('pending')
  expect(view.get<HTMLSelectElement>('select[aria-label="交易类型"]').element.value).toBe('all')
  const rows = view.findAll('.activity-row')
  expect(rows).toHaveLength(3)
  expect(rows.every((row) => row.classes('is-pending') && row.text().includes('基金甲'))).toBe(true)
  expect(rows.map((row) => row.get('.activity-side b').text())).toEqual(['••••', '••••', '••••'])
  expect(rows.every((row) => row.get('.activity-side b').element.className === '')).toBe(true)

  const buy = rows.find((row) => row.text().includes('自动确认'))!
  await buy.trigger('click')
  expect(sheet().querySelector('.sheet-summary')!.textContent).toMatch(/待确认扣款\s*¥•••• · 申购费 ¥••••/)
  expect(sheet().textContent).not.toMatch(/321\.43|4\.56/)
})

test('sorts by disclosed day or valid cumulative metrics and restores the selected sort after masking', async () => {
  const template = buildFallbackFunds([position], [], [])[0]!
  const fund = (key: string, assetValue: number, overrides: Partial<typeof template>) => ({
    ...template, key, name: key, assetValue, ...overrides
  })
  await mountView({
    ...baseOverview,
    funds: [
      fund('旧披露', 900, { dailyProfit: 999, dailyProfitDate: '2026-10-19', cost: 1000, holdingProfit: 50, realizedProfit: 0 }),
      fund('负收益', 700, { dailyProfit: -12, cost: 100, holdingProfit: -10, realizedProfit: 0 }),
      fund('零收益', 500, { dailyProfit: 0, cost: 100, holdingProfit: 0, realizedProfit: 0 }),
      fund('无行情', 950, { hasEffectiveQuotes: false, hasDailyProfit: false, holdingProfit: 9999 }),
      fund('待核对', 925, { historyConfirmed: false, hasDailyProfit: false, holdingProfit: 9999 }),
      fund('无成本', 100, { cost: 0, dailyProfit: 0, holdingProfit: 10, realizedProfit: 0 }),
      fund('高收益率', 300, { dailyProfit: 7, cost: 10, holdingProfit: 30, realizedProfit: 0 })
    ]
  })
  const names = () => view.findAll('.fund-title strong').map((item) => item.text())
  const chips = () => view.findAll('[aria-label="持仓排序"] button')
  const assetOrder = ['无行情', '待核对', '旧披露', '负收益', '零收益', '高收益率', '无成本']
  expect(names()).toEqual(assetOrder)
  await chips()[1]!.trigger('click')
  expect(names()).toEqual(['高收益率', '零收益', '无成本', '负收益', '无行情', '待核对', '旧披露'])
  expect(view.findAll('.fund-card').at(-1)!.text()).toContain('10月19日')
  await chips()[2]!.trigger('click')
  expect(names()).toEqual(['旧披露', '高收益率', '无成本', '零收益', '负收益', '无行情', '待核对'])
  await chips()[3]!.trigger('click')
  expect(names()).toEqual(['高收益率', '旧披露', '零收益', '负收益', '无行情', '待核对', '无成本'])
  preferences.amountsMasked = true
  await nextTick()
  expect(names()).toEqual(assetOrder)
  expect(chips()[0]!.attributes('aria-pressed')).toBe('true')
  expect(chips().slice(1).every((chip) => chip.attributes('disabled') !== undefined)).toBe(true)
  await chips()[0]!.trigger('click')
  expect(view.get('.fund-asset').text()).toContain('占比 ••••')
  preferences.amountsMasked = false
  await nextTick()
  expect(chips()[3]!.attributes('aria-pressed')).toBe('true')
  expect(names()[0]).toBe('高收益率')
})

test('breaks equal daily returns by asset, Chinese name, then key within the active group', async () => {
  const template = buildFallbackFunds([position], [], [])[0]!
  const fund = (key: string, name: string, assetValue: number) => ({
    ...template, key, name, assetValue, groupName: key
  })
  await mountView({
    ...baseOverview,
    funds: [
      fund('d', '招商', 500), fund('c', '博时', 500), fund('b', '博时', 500), fund('a', '招商', 600),
      { ...template, key: 'newer', groupId: null, groupName: null, dailyProfitDate: '2026-10-21' }
    ]
  })
  await view.findAll('.group-pill').find((item) => item.text() === '长期')!.trigger('click')
  await view.findAll('[aria-label="持仓排序"] button')[1]!.trigger('click')
  expect(view.findAll('.fund-title small').map((item) => item.text()[0])).toEqual(['a', 'b', 'c', 'd'])
  expect(view.get('.hero-today').text()).toContain('+53.28')
})

test('shows a dash for an empty class and for unavailable platform quotations', async () => {
  const missing = { ...position, id: 'p3', shares: 0, cost: 0, platform: '银行', hasEffectiveQuote: false, netValue: 0 }
  await mountView({ ...baseOverview, positions: [{ ...position, shares: 0, cost: 0 }, missing] })
  await view.get('.fund-card > header').trigger('click')
  expect(view.get('.fund-class-meta').text()).toContain('持仓均价 — · 各平台净值不同步')
  const [first, second] = view.findAll('.holding-action-row')
  expect(first!.text()).toContain('净值 12.1250 · 10月20日')
  expect(second!.text()).toContain('行情待补')
  expect(second!.text()).not.toContain('净值 0.0000')
})

test.each(['date', 'value', 'same'] as const)('pairs class and platform quotations by source (%s)', async (difference) => {
  const second = {
    ...position, id: 'p3', platform: '银行',
    netValue: difference === 'value' ? 13.125 : position.netValue,
    netValueDate: difference === 'date' ? '2026-10-21' : position.netValueDate
  }
  await mountView({ ...baseOverview, positions: [position, second] })
  await view.get('.fund-card > header').trigger('click')
  const group = view.get('.fund-class')
  expect(group.text()).toContain('持仓均价 10.0000')
  if (difference === 'same') {
    expect(group.get('.fund-class-meta').text()).toContain('净值 12.1250 · 10月20日')
  } else {
    expect(group.get('.fund-class-meta').text()).toContain('各平台净值不同步')
    const [first, secondRow] = group.findAll('.holding-action-row')
    expect(first!.text()).toContain('净值 12.1250 · 10月20日')
    expect(secondRow!.text()).toContain(difference === 'date' ? '净值 12.1250 · 10月21日' : '净值 13.1250 · 10月20日')
  }
  preferences.amountsMasked = true
  await nextTick()
  expect(group.text()).toContain('持仓均价 ••••')
  expect(group.text()).not.toMatch(/50\.2500|25\.1250|502\.50|10\.0000/)
  expect(group.text()).toContain('净值 12.1250')
})

test('hides neutral quote status details, group valuations, and periodic contribution amounts', async () => {
  const latest = todayInBusinessTimeZone()
  await mountView({
    ...baseOverview, positions: [position, otherPosition].map((item) => ({ ...item, dailyProfitDate: latest }))
  })
  expect(view.get('.update-ring').attributes('aria-valuetext')).toBe('2/2，收益为正')
  preferences.amountsMasked = true
  await nextTick()
  expect(view.get('.update-ring').attributes('aria-valuetext')).toBe('2/2')
  expect(view.find('.update-ring-face').exists()).toBe(false)

  await view.get('.group-manage').trigger('click')
  expect(sheet().querySelector('.group-manage-row')!.textContent).toContain('¥••••')
  sheet().querySelector<HTMLButtonElement>('.group-manage-row')!.click()
  await flushPromises()
  expect(sheet().querySelector('.group-summary')!.textContent).toContain('¥••••')
  expect(sheet().querySelector('.group-asset-list')!.textContent).not.toMatch(/734\.02|626\.07|304\.64/)
  sheet().querySelector<HTMLButtonElement>('button[aria-label="关闭"]')!.click()
  await flushPromises()

  await tab('我的定投')
  expect(view.get('.fund-plan-row b').text()).toBe('¥••••')
  preferences.amountsMasked = false
  await nextTick()
  expect(view.get('.fund-plan-row b').text()).toBe('¥223.71')
})

test('hides prefilled confirmation shares and automatic proceeds on toggle without losing manual values', async () => {
  await mountView()
  await tab('交易记录')
  await view.findAll('.activity-row').find((row) => row.text().includes('赎回申请中'))!.trigger('click')
  expect(input('确认赎回份额').value).toBe('11.4321')
  fill(input('成交净值'), '12.9876')
  await nextTick()
  expect(input('预计到账金额（元）').value).toBe('148.47')
  preferences.amountsMasked = true
  await nextTick()
  expect(input('确认赎回份额').value).toBe('')
  expect(input('预计到账金额（元）').value).toBe('')
  expect(sheet().querySelector('.sheet-summary')!.textContent).not.toMatch(/4,987\.61|25\.1250|11\.4321/)
  fill(input('确认赎回份额'), '10.4321')
  fill(input('预计到账金额（元）'), '123.45')
  preferences.amountsMasked = false
  await nextTick()
  preferences.amountsMasked = true
  await nextTick()
  expect(input('确认赎回份额').value).toBe('10.4321')
  expect(input('预计到账金额（元）').value).toBe('123.45')
  await submitSheet()
  expect(mocks.confirmSell).toHaveBeenCalledWith('sell1',
    expect.objectContaining({ shares: 10.4321, netValue: 12.9876, netAmount: 123.45 }))
})

test('hides arrival prefills and retains the exact manually entered amount on toggle', async () => {
  await mountView(baseOverview, true)
  await tab('交易记录')
  await view.findAll('.activity-row').find((row) => row.text().includes('待到账'))!.trigger('click')
  expect(input('到账金额（元）').value).toBe('')
  expect(sheet().querySelector('.sheet-summary')!.textContent).toMatch(/待到账\s*¥••••/)
  preferences.amountsMasked = false
  await nextTick()
  expect(input('到账金额（元）').value).toBe('107.89')
  preferences.amountsMasked = true
  await nextTick()
  expect(input('到账金额（元）').value).toBe('')
  fill(input('到账金额（元）'), '107.89')
  await submitSheet()
  expect(mocks.arriveSell).toHaveBeenCalledWith('arrive1', expect.objectContaining({ amount: 107.89 }))
})

test('masks duplicate holding summaries and the default share correction input', async () => {
  await mountView(baseOverview, true)
  await view.get('.fund-card > header').trigger('click')
  await view.findAll('.holding-buttons button').find((button) => button.text() === '调整份额')!.trigger('click')
  expect(input('核对后实际份额').value).toBe('')
  sheet().querySelector<HTMLButtonElement>('button[aria-label="关闭"]')!.click()
  await flushPromises()

  await view.findAll('.funds-quick-actions button').find((button) => button.text() === '录入持仓')!.trigger('click')
  vi.useFakeTimers()
  fill(sheet().querySelector('input[type="search"]')!, '000001')
  await vi.advanceTimersByTimeAsync(500)
  await flushPromises()
  sheet().querySelector<HTMLButtonElement>('[role="option"]')!.click()
  await nextTick()
  fill(input('持有份额'), '6.789')
  fill(input('持仓成本（元）'), '65.43')
  await submitSheet()
  const duplicate = [...document.querySelectorAll('.sheet')].find((item) => item.textContent?.includes('已有相同持仓'))!
  expect(duplicate.querySelector('.sheet-summary')!.textContent).not.toMatch(/25\.1250|251\.25|6\.7890|65\.43/)
  expect(duplicate.querySelectorAll('.sheet-summary b')).toHaveLength(2)
  expect([...duplicate.querySelectorAll('.sheet-summary b')].every((item) => item.textContent?.includes('••••'))).toBe(true)
})

test('updates hero cash, calendar, chart, and open day details immediately when privacy is toggled', async () => {
  await mountView()
  expect(view.get('.funds-hero > .hero-foot').text()).toBe('可用现金 ¥4,987.61')
  expect(view.find('.positions-cash-head').exists()).toBe(false)
  await tab('收益日历')
  const summary = view.get('.return-summary')
  expect(summary.findAll(':scope > div > span').map((item) => item.text())).toEqual(['区间盈亏', '区间收益率'])
  expect(summary.get('.amount-gain').text()).toBe('+234.56')
  const cell = view.findAll('.calendar-day').find((button) => button.text().startsWith('20'))!
  expect(cell.classes('loss')).toBe(true)
  expect(cell.get('small').attributes('title')).toContain('65.44')
  expect(view.get('.fund-return-chart').attributes('aria-label')).toContain('234.56')
  expect(mocks.chartOption.mock.lastCall?.[0].tooltip.formatter([{ dataIndex: 1 }])).toContain('65.44')

  await cell.trigger('click')
  await flushPromises()
  expect(sheet().querySelector('.sheet-head p')).toBeNull()
  expect(sheet().querySelector('.day-summary .amount-loss')!.textContent).toContain('65.44')
  expect(sheet().querySelector('.day-summary p')).toBeNull()
  expect(sheet().querySelector('.day-position-value')!.textContent).toBe('−65.44')
  preferences.amountsMasked = true
  await nextTick()
  expect(view.get('.funds-hero > .hero-foot').text()).toBe('可用现金 ¥••••')
  expect(summary.findAll('b').map((item) => item.text())).toEqual(['••••', '••••'])
  expect(summary.find('.amount-gain, .amount-loss').exists()).toBe(false)
  expect(cell.classes('loss')).toBe(false)
  expect(cell.get('small').attributes('title')).toBeUndefined()
  expect(cell.get('small').text()).toBe('••••')
  expect(view.get('.fund-return-chart').attributes('aria-label')).not.toContain('234.56')
  expect(view.get('.fund-return-chart').isVisible()).toBe(false)
  expect(mocks.chartOption.mock.lastCall?.[0]).toMatchObject({ tooltip: { show: false }, series: [] })

  expect(sheet().querySelector('.day-summary b')!.textContent!.trim()).toBe('••••')
  expect(sheet().querySelector('.day-position-value')!.textContent).toBe('••••')
  expect(sheet().textContent).not.toMatch(/估值|净值|已披露|1\/1|12\.125/)
  expect(sheet().querySelector('.amount-loss')).toBeNull()
  expect(sheet().textContent).not.toMatch(/65\.44|1,234\.56/)
  preferences.amountsMasked = false
  await nextTick()
  expect(view.get('.funds-hero > .hero-foot').text()).toBe('可用现金 ¥4,987.61')
  expect(cell.classes('loss')).toBe(true)
  expect(view.get('.fund-return-chart').isVisible()).toBe(true)
  expect(mocks.chartOption.mock.lastCall?.[0].series).toHaveLength(2)
})
