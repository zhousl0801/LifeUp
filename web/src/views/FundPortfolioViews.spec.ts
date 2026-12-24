import { mount, flushPromises } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { defineComponent, h } from 'vue'
import { beforeEach, expect, test, vi } from 'vitest'
import FundsView from './FundsView.vue'
import { ApiError } from '../api/client'
import { resetQuoteRefreshVersionTracking } from '../composables/quoteRefresh'
import { provideStartup } from '../composables/useStartup'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { todayInBusinessTimeZone } from '../utils/format'

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  createGroup: vi.fn(),
  renameGroup: vi.fn(),
  deleteGroup: vi.fn(),
  assignGroup: vi.fn(),
  plans: vi.fn(),
  search: vi.fn(),
  createPosition: vi.fn(),
  confirmBuy: vi.fn(),
  correctShares: vi.fn(),
  quoteStatus: vi.fn(),
  refresh: vi.fn(),
  exposure: vi.fn(),
  allocation: vi.fn()
}))

vi.mock('vue-router', () => ({ onBeforeRouteLeave: vi.fn(), useRoute: () => ({ params: {}, path: '/funds' }), useRouter: () => ({ push: vi.fn(), replace: vi.fn() }) }))
vi.mock('../api/funds', () => ({
  fetchFundOverview: mocks.overview,
  fetchFundExposure: mocks.exposure,
  fetchFundAllocation: mocks.allocation,
  buyFund: vi.fn(),
  confirmFundBuy: mocks.confirmBuy,
  createFundPosition: mocks.createPosition,
  correctFundShares: mocks.correctShares,
  sellFund: vi.fn(),
  confirmFundSell: vi.fn(),
  arriveFundSell: vi.fn(),
  updateFundQuote: vi.fn(),
  refreshFundQuote: vi.fn(),
  searchFunds: mocks.search,
  createFundGroup: mocks.createGroup,
  renameFundGroup: mocks.renameGroup,
  deleteFundGroup: mocks.deleteGroup,
  assignFundGroup: mocks.assignGroup
}))
vi.mock('../api/plans', () => ({ fetchPlanOverview: mocks.plans }))
vi.mock('../api/quotes', async importOriginal => ({
  ...await importOriginal<typeof import('../api/quotes')>(),
  fetchQuoteStatus: mocks.quoteStatus,
  refreshQuotes: mocks.refresh
}))

const positionA = {
  historyConfirmed: true,
  hasEffectiveQuote: true,
  id: 'a',
  name: '纳指基金',
  code: '000001',
  shareClass: 'A',
  platform: '平台甲',
  shares: 100,
  cost: 1000,
  netValue: 12,
  netValueDate: '2026-10-20',
  value: 1200,
  holdingProfit: 200,
  realizedProfit: 2762.09,
  priorRealizedProfit: 2762.09,
  lastQuoteAttemptAt: null,
  lastQuoteSource: 'manual',
  lastQuoteError: null,
  groupId: 'g1',
  groupName: '纳斯达克指数',
  dailyProfit: 12,
  dailyProfitRate: 1.01,
  hasDailyProfit: true,
  dailyProfitDate: '2026-10-20'
}

const positionC = {
  ...positionA,
  id: 'c',
  code: '000002',
  shareClass: 'C',
  platform: '平台乙',
  shares: 50,
  cost: 500,
  value: 600,
  holdingProfit: 100
}

const positionB = {
  ...positionA,
  id: 'b',
  name: '债券基金',
  code: '100001',
  shareClass: null,
  platform: '平台丙',
  shares: 200,
  cost: 200,
  netValue: 1.5,
  value: 300,
  holdingProfit: 100,
  groupId: null,
  groupName: null
}

const fundA = {
  key: '纳指基金',
  name: '纳指基金',
  groupId: 'g1',
  groupName: '纳斯达克指数',
  value: 1800,
  cost: 1500,
  holdingProfit: 300,
  realizedProfit: 0,
  pendingBuyAmount: 0,
  pendingArrivalAmount: 0,
  assetValue: 1800,
  platformCount: 2,
  latestNetValueDate: '2026-10-20',
  historyConfirmed: true,
  hasEffectiveQuotes: true,
  dailyProfit: 24,
  dailyProfitRate: 1.35,
  hasDailyProfit: true,
  dailyProfitDate: '2026-10-20',
  classes: [
    {
      shareClass: 'A',
      shares: 100,
      cost: 1000,
      value: 1200,
      holdingProfit: 200,
      realizedProfit: 0,
      netValue: 12,
      netValueDate: '2026-10-20',
      dailyProfit: 16,
      dailyProfitRate: 1.35,
      hasDailyProfit: true,
      dailyProfitDate: '2026-10-20',
      platforms: [{
        positionId: 'a', platform: '平台甲', name: '纳指基金', code: '000001', shareClass: 'A',
        shares: 100, cost: 1000, netValue: 12, netValueDate: '2026-10-20', value: 1200,
        holdingProfit: 200, realizedProfit: 2762.09, priorRealizedProfit: 2762.09,
        hasEffectiveQuote: true, dailyProfit: 16, dailyProfitRate: 1.35, hasDailyProfit: true, dailyProfitDate: '2026-10-20'
      }]
    },
    {
      shareClass: 'C',
      shares: 50,
      cost: 500,
      value: 600,
      holdingProfit: 100,
      realizedProfit: 0,
      netValue: 12,
      netValueDate: '2026-10-20',
      dailyProfit: 8,
      dailyProfitRate: 1.35,
      hasDailyProfit: true,
      dailyProfitDate: '2026-10-20',
      platforms: [{
        positionId: 'c', platform: '平台乙', name: '纳指基金', code: '000002', shareClass: 'C',
        shares: 50, cost: 500, netValue: 12, netValueDate: '2026-10-20', value: 600,
        holdingProfit: 100, realizedProfit: 0, hasEffectiveQuote: true, dailyProfit: 8, dailyProfitRate: 1.35, hasDailyProfit: true, dailyProfitDate: '2026-10-20'
      }]
    }
  ]
}

const fundB = {
  key: '债券基金',
  name: '债券基金',
  groupId: null,
  groupName: null,
  value: 300,
  cost: 200,
  holdingProfit: 100,
  realizedProfit: 0,
  pendingBuyAmount: 300,
  pendingArrivalAmount: 0,
  assetValue: 600,
  platformCount: 1,
  latestNetValueDate: '2026-10-20',
  historyConfirmed: true,
  hasEffectiveQuotes: true,
  dailyProfit: -5,
  dailyProfitRate: -0.83,
  hasDailyProfit: true,
  dailyProfitDate: '2026-10-20',
  classes: [{
    shareClass: null,
    shares: 200,
    cost: 200,
    value: 300,
    holdingProfit: 100,
    realizedProfit: 0,
    netValue: 1.5,
    netValueDate: '2026-10-20',
    dailyProfit: -5,
    dailyProfitRate: -0.83,
    hasDailyProfit: true,
    dailyProfitDate: '2026-10-20',
    platforms: [{
      positionId: 'b', platform: '平台丙', name: '债券基金', code: '100001', shareClass: null,
      shares: 200, cost: 200, netValue: 1.5, netValueDate: '2026-10-20', value: 300,
      holdingProfit: 100, realizedProfit: 0, hasEffectiveQuote: true, dailyProfit: -5, dailyProfitRate: -0.83, hasDailyProfit: true, dailyProfitDate: '2026-10-20'
    }]
  }]
}

const overview = {
  historyConfirmed: true,
  hasEffectiveQuotes: true,
  totalValue: 2400,
  totalCost: 1700,
  holdingProfit: 400,
  totalRealizedProfit: 0,
  cashBalance: 5000,
  positions: [positionA, positionC, positionB],
  activities: [{
    id: 'act1', positionId: 'a', positionName: '纳指基金', type: 'buy', shares: null,
    amount: 100, cashEffect: -100, netValue: null, businessDate: '2026-10-20',
    note: null, createdAt: '2026-10-20T02:00:00Z', fee: 0, linkedTransactionId: null
  }],
  pendingAmount: 300,
  pendingBuys: [{
    transactionId: 'pb1', positionId: 'b', positionName: '债券基金', amount: 300,
    businessDate: '2026-10-21', tradeDate: '2026-10-21', confirmationDate: '2026-10-23', fee: 0, canCancel: false, note: '定投'
  }],
  pendingArrivalAmount: 0,
  sellApplications: [],
  pendingArrivals: [],
  groups: [{
    id: 'g1', name: '纳斯达克指数', sortOrder: 0, fundCount: 1, positionCount: 2, confirmedValue: 1800
  }],
  funds: [fundA, fundB]
}

const quoteStatus = {
  schedulerEnabled: false,
  intervalSeconds: 3600,
  nextRunAt: null,
  isRunning: false,
  lastRun: null,
  items: [],
  checkedAt: '2026-10-21T02:00:00Z'
}

beforeEach(() => {
  vi.clearAllMocks()
  resetQuoteRefreshVersionTracking()
  localStorage.clear()
  mocks.overview.mockResolvedValue(structuredClone(overview))
  mocks.quoteStatus.mockResolvedValue(structuredClone(quoteStatus))
  mocks.assignGroup.mockResolvedValue({ groupId: 'g1', positionIds: ['b'] })
  mocks.createGroup.mockResolvedValue({ id: 'g2', name: '美股科技', sortOrder: 1, fundCount: 0, positionCount: 0, confirmedValue: 0 })
  mocks.search.mockResolvedValue([{
    code: '000834',
    name: '大成纳斯达克100ETF联接(QDII)A',
    baseName: '大成纳斯达克100ETF联接(QDII)',
    shareClass: 'A',
    fundType: '指数型-海外股票',
    isQdii: true,
    confirmationDelayDays: 2
  }])
  mocks.createPosition.mockResolvedValue({
    position: positionA,
    cashBalance: 5000,
    activity: { id: 'open1', type: 'opening', shares: 10, amount: 100, cashEffect: 0 }
  })
  mocks.plans.mockResolvedValue({
    plans: [{
      id: 'plan1', type: 'fundSip', name: '纳指定投', amount: 300, cycle: 'monthly',
      dayOfMonth: 15, dayOfWeek: null, time: '09:00', startDate: '2026-10-01',
      generateFrom: '2026-10-01', isActive: true, fundPositionId: 'a', fundPositionName: '纳指基金',
      nextDueDate: '2026-11-15', version: 1
    }, {
      id: 'plan2', type: 'fundSip', name: '债券定投', amount: 100, cycle: 'monthly',
      dayOfMonth: 15, dayOfWeek: null, time: '09:00', startDate: '2026-10-01',
      generateFrom: '2026-10-01', isActive: true, fundPositionId: 'b', fundPositionName: '债券基金',
      nextDueDate: '2026-11-15', version: 1
    }],
    pendingOccurrences: [],
    activeCount: 2,
    nextDueDate: '2026-11-15',
    cashBalance: 5000,
    providentBalance: 0
  })
  document.body.innerHTML = ''
})

test('confirmed buy no longer keeps showing as 交易进行中', async () => {
  const data = structuredClone(overview)
  data.activities = [
    {
      id: 'pb9', positionId: 'a', positionName: '纳指基金', type: 'buyPending', shares: null,
      amount: 640, cashEffect: -640, netValue: null, businessDate: '2026-11-03',
      note: '大成纳斯达克100 每交易日定投', createdAt: '2026-11-03T05:00:28Z', fee: 0,
      linkedTransactionId: null
    },
    {
      id: 'cf9', positionId: 'a', positionName: '纳指基金', type: 'buyConfirmed', shares: 108.6679,
      amount: 640, cashEffect: 0, netValue: 5.8895, businessDate: '2026-11-04',
      note: '行情自动确认', createdAt: '2026-11-03T19:51:42Z', fee: 0,
      linkedTransactionId: 'pb9'
    }
  ] as unknown as typeof data.activities
  data.pendingBuys = []
  data.pendingAmount = 0
  mocks.overview.mockResolvedValue(data)

  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!.trigger('click')
  await flushPromises()

  expect(view.findAll('.activity-row')).toHaveLength(1)
  expect(view.find('.activity-row').text()).toContain('已确认')
  expect(view.findAll('.activity-row.is-pending')).toHaveLength(0)
  expect(view.text()).not.toContain('交易进行中')
  view.unmount()
})

test('pending badge on the transaction tab opens pending items', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  const activitiesTab = view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!
  expect(activitiesTab.find('.tab-badge').text()).toBe('1')
  await activitiesTab.trigger('click')
  await flushPromises()

  expect(view.find('.view-tabs button[aria-selected="true"]').text()).toContain('交易记录')
  expect(view.findAll('.activity-row.is-pending')).toHaveLength(1)
  expect(view.find('.activity-row.is-pending').text()).toContain('待确认 · 10月23日自动确认')
  view.unmount()
})

test('opening a position carries the prior realized profit typed in the form', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('button').find((button) => button.text() === '录入持仓')!.trigger('click')
  await flushPromises()

  const search = document.querySelector<HTMLInputElement>('.sheet input[type="search"]')!
  search.value = '000834'
  search.dispatchEvent(new Event('input', { bubbles: true }))
  await new Promise(resolve => setTimeout(resolve, 350))
  await flushPromises()

  document.querySelector<HTMLButtonElement>('.sheet .fund-search-result')!.click()
  await flushPromises()

  const shares = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.0000"]')!
  shares.value = '10'
  shares.dispatchEvent(new Event('input', { bubbles: true }))
  const cost = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.00"]')!
  cost.value = '100'
  cost.dispatchEvent(new Event('input', { bubbles: true }))
  const prior = document.querySelector<HTMLInputElement>('.sheet input[aria-label="建账前已实现收益（元）"]')!
  const lossToggle = [...document.querySelectorAll<HTMLButtonElement>('.sheet .sign-toggle button')]
    .find(button => button.textContent?.includes('亏'))!
  lossToggle.click()
  await flushPromises()
  prior.value = '63.13'
  prior.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.createPosition).toHaveBeenCalledWith(expect.objectContaining({ priorRealizedProfit: -63.13 }))
  view.unmount()
})

test('holding detail no longer offers a separate prior profit editor', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()
  await view.get('.fund-card > header').trigger('click')
  await flushPromises()

  expect(view.find('.prior-profit-line').exists()).toBe(false)
  expect(view.text()).not.toContain('建账前已实现')
  view.unmount()
})

test('fund card asset counts pending purchases so cards add up to the total', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  expect(view.get('.hero-balance').text()).toBe('¥2,400.00')

  const card = view.findAll('.fund-card').find((item) => item.text().includes('债券基金'))!
  expect(card.find('.fund-asset b').text()).toBe('¥600.00')
  expect(card.find('.fund-asset small').text()).toContain('含待确认 ¥300.00')
  view.unmount()
})

test('pending activities sort above settled ones', async () => {
  const data = structuredClone(overview)
  data.pendingBuys[0]!.businessDate = '2026-10-19'
  data.pendingBuys[0]!.confirmationDate = '2026-10-21'
  mocks.overview.mockResolvedValue(data)

  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!.trigger('click')
  await flushPromises()

  const rows = view.findAll('.activity-row')
  expect(rows).toHaveLength(2)
  expect(rows[0]!.classes()).toContain('is-pending')
  expect(rows[1]!.classes()).not.toContain('is-pending')
  view.unmount()
})

test('fund hero shows daily profit, total profit including realized gains, and total rate', async () => {
  const data = structuredClone(overview)
  data.funds[0]!.realizedProfit = 110
  mocks.overview.mockResolvedValue(data)
  const view = mount(FundsView)
  await flushPromises()

  const metrics = view.findAll('.hero-metrics > div')
  expect(metrics.map(metric => metric.get('span').text())).toEqual(['今日盈亏', '总收益', '总收益率'])
  expect(metrics[0]!.get('b').text()).toBe('+19.00')
  expect(metrics[0]!.get('small').text()).toBe('+0.91%')
  expect(metrics[1]!.get('b').text()).toBe('+510.00')
  expect(metrics[1]!.get('b').classes()).toContain('amount-gain')
  expect(metrics[2]!.get('b').text()).toBe('+30.00%')
  view.unmount()
})

test('today profit is calculated from the selected group and today\'s disclosed net values', async () => {
  const today = todayInBusinessTimeZone()
  const data = structuredClone(overview)

  for (const fund of data.funds) {
    fund.dailyProfitDate = today
    for (const fundClass of fund.classes) {
      fundClass.dailyProfitDate = today
      for (const platform of fundClass.platforms) {
        platform.netValueDate = today
        platform.dailyProfitDate = today
        platform.hasEffectiveQuote = true
      }
    }
  }

  mocks.overview.mockResolvedValue(data)
  const view = mount(FundsView)
  await flushPromises()

  expect(view.find('.hero-today').text()).toContain('+19.00')

  const groupTab = view.findAll('.group-pill').find((button) => button.text() === '纳斯达克指数')!
  await groupTab.trigger('click')
  await flushPromises()
  expect(view.find('.hero-today').text()).toContain('+24.00')

  view.unmount()
})

test('today profit only sums funds disclosed on the latest net value date', async () => {
  const data = structuredClone(overview)
  data.funds[1]!.hasDailyProfit = false
  mocks.overview.mockResolvedValue(data)

  const view = mount(FundsView)
  await flushPromises()

  expect(view.find('.hero-today').text()).toContain('+24.00')
  expect(view.find('.hero-metrics .hero-update').exists()).toBe(false)
  expect(view.get('.funds-metrics > .hero-update').text()).toMatch(/\d+月\d+日净值 · 1\/2 只已披露/)
  expect(view.find('.hero-update .update-ring-face').exists()).toBe(false)
  expect(view.get('.hero-update .update-ring').attributes('aria-valuetext')).toBe('1/2')

  const bondCard = view.findAll('.fund-card').find((item) => item.text().includes('债券基金'))!
  const dailyMetric = bondCard.findAll('.fund-metric').find((item) => item.text().includes('日收益'))!
  expect(dailyMetric.find('.fund-metric-value b').text()).toBe('—')
  expect(dailyMetric.find('.fund-metric-sub').exists()).toBe(false)

  view.unmount()
})

test('shows an indeterminate ring while quotes are updating', async () => {
  mocks.quoteStatus.mockResolvedValue({ ...quoteStatus, isRunning: true })

  const view = mount(FundsView)
  await flushPromises()

  expect(view.find('.hero-update.is-updating').exists()).toBe(true)
  expect(view.find('.hero-update .update-ring.is-indeterminate').exists()).toBe(true)
  expect(view.find('.hero-update').text()).toContain('更新中')

  view.unmount()
})

test.each([
  { profit: 12, label: '2/2，收益为正', face: true },
  { profit: -12, label: '2/2，收益为负', face: true },
  { profit: 0, label: undefined, face: false }
])('shows the appropriate completed update face for profit $profit', async ({ profit, label, face }) => {
  const data = structuredClone(overview)
  for (const fund of data.funds) {
    fund.dailyProfitDate = todayInBusinessTimeZone()
    fund.dailyProfit = profit / data.funds.length
  }
  mocks.overview.mockResolvedValue(data)

  const view = mount(FundsView)
  try {
    await flushPromises()
    expect(view.find('.hero-update .update-ring-face').exists()).toBe(face)
    expect(view.find('.hero-update .update-ring').exists()).toBe(face)
    if (face) {
      expect(view.get('.hero-update .update-ring').attributes('aria-valuetext')).toBe(label)
    }
  } finally {
    view.unmount()
  }
})

test('waits for refreshed fund data before showing the completed update face', async () => {
  vi.useFakeTimers()
  mocks.quoteStatus.mockResolvedValueOnce({ ...quoteStatus, isRunning: true })
  let resolveOverview!: (data: typeof overview) => void
  mocks.overview.mockImplementationOnce(async () => structuredClone(overview))
    .mockImplementationOnce(() => new Promise<typeof overview>((resolve) => { resolveOverview = resolve }))

  const view = mount(FundsView)
  try {
    await flushPromises()
    await vi.advanceTimersByTimeAsync(15000)
    expect(view.get('.hero-update .update-ring').attributes('aria-busy')).toBe('true')
    expect(view.find('.hero-update .update-ring-face').exists()).toBe(false)

    const updated = structuredClone(overview)
    updated.funds[0]!.dailyProfit = -24
    resolveOverview(updated)
    await flushPromises()
    expect(view.get('.hero-update .update-ring').attributes('aria-valuetext')).toBe('2/2，收益为负')
    await vi.advanceTimersByTimeAsync(30_000)
    expect(mocks.quoteStatus).toHaveBeenCalledTimes(2)
  } finally {
    view.unmount()
    vi.useRealTimers()
  }
})

test('shows a warning ring when the last quote refresh had failures', async () => {
  mocks.quoteStatus.mockResolvedValue({
    ...quoteStatus,
    lastRun: {
      trigger: 'scheduler',
      scope: 'all',
      startedAt: '2026-10-21T02:00:00Z',
      completedAt: '2026-10-21T02:00:10Z',
      durationMs: 10000,
      fundAttempted: 8,
      fundSucceeded: 6,
      fundFailed: 2,
      goldAttempted: 0,
      goldSucceeded: 0,
      goldFailed: 0,
      stockAttempted: 0,
      stockSucceeded: 0,
      stockFailed: 0,
      updated: 0,
      items: [],
      errors: []
    }
  })

  const view = mount(FundsView)
  await flushPromises()

  expect(view.find('.hero-update.is-warning').exists()).toBe(true)
  expect(view.find('.hero-update').text()).toContain('更新失败')
  expect(view.find('.hero-update .update-ring-face').exists()).toBe(false)

  view.unmount()
})

test.each([null, '["cost","weight"]'])('fund list uses the fixed metric order with saved metrics %s', async (storedMetrics) => {
  if (storedMetrics !== null) {
    localStorage.setItem('lifeup.fund.metrics.v3', storedMetrics)
  }

  const view = mount(FundsView)
  await flushPromises()

  const card = view.findAll('.fund-card').find((item) => item.text().includes('纳指基金'))!
  const [dailyMetric, cumulativeMetric, cumulativeRateMetric] = card.findAll('.fund-metric')
  expect(dailyMetric!.find('.fund-metric-label').text()).toContain('日收益')
  expect(cumulativeMetric!.find('.fund-metric-label').text()).toBe('累计收益')
  expect(cumulativeRateMetric!.find('.fund-metric-label').text()).toBe('累计收益率')
  expect(cumulativeRateMetric!.find('.fund-metric-value b').text()).toBe('+20.00%')
  expect(dailyMetric!.find('.fund-metric-label .fund-metric-sub').text()).toBe('+1.35%')
  expect(dailyMetric!.find('.fund-metric-value b').text()).toBe('+24.00')

  view.unmount()
})

test('switching group filters total, funds, pending items and activities consistently', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  expect(view.find('.hero-balance').text()).toContain('2,400.00')
  expect(view.findAll('.fund-card')).toHaveLength(2)
  const activitiesTab = () =>
    view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!
  expect(activitiesTab().find('.tab-badge').text()).toBe('1')

  const groupPill = view.findAll('.group-pill').find((pill) => pill.text() === '纳斯达克指数')!
  await groupPill.trigger('click')
  await flushPromises()

  expect(view.find('.hero-balance').text()).toContain('1,800.00')
  expect(view.findAll('.fund-card')).toHaveLength(1)
  expect(view.findAll('.fund-card')[0]!.text()).toContain('纳指基金')
  expect(activitiesTab().find('.tab-badge').exists()).toBe(false)

  await view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!.trigger('click')
  await flushPromises()
  expect(view.findAll('.activity-row.is-pending')).toHaveLength(0)
  expect(view.findAll('.activity-row')).toHaveLength(1)
  expect(view.find('.activity-row').text()).toContain('纳指基金')

  view.unmount()
})

test('fund header replaces search and metric settings with a fund-only quote refresh', async () => {
  mocks.refresh.mockResolvedValue({ updated: 1, fundSucceeded: 1, fundFailed: 0 })
  const view = mount(FundsView)
  await flushPromises()

  const header = view.get('header.funds-header')
  expect(header.get('h1').text()).toBe('基金')
  expect(header.find('[aria-label="搜索与指标"]').exists()).toBe(false)
  expect(header.find('[aria-label="记录投资"]').exists()).toBe(true)
  await header.get('button[aria-label="同步行情"]').trigger('click')
  await flushPromises()
  expect(mocks.refresh).toHaveBeenCalledExactlyOnceWith('funds')
  expect(mocks.overview).toHaveBeenCalledTimes(2)
  view.unmount()
})

test('expanded fund keeps A and C share classes separate with platform actions', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('.fund-card > header')[0]!.trigger('click')
  await flushPromises()

  const classes = view.findAll('.fund-class')
  expect(classes).toHaveLength(2)
  expect(classes[0]!.text()).toContain('A 类')
  expect(classes[0]!.text()).toContain('100.0000 份')
  expect(classes[1]!.text()).toContain('C 类')
  expect(classes[1]!.text()).toContain('50.0000 份')
  expect(view.findAll('.fund-platform-row')).toHaveLength(0)
  expect(view.find('.holding-action-row').text()).toContain('平台甲')
  expect(view.find('.holding-action-row').text()).not.toContain('刷新净值')
  expect(view.find('.fund-detail').text()).toContain('按基金代码和类别匹配')
  expect(view.find('.fund-detail').text()).not.toContain('150.0000 份')
  expect(view.find('.fund-group-select').exists()).toBe(false)

  view.unmount()
})

test('group detail adds and removes assets through the fund family', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.get('.group-manage').trigger('click')
  await flushPromises()

  const groupRow = [...document.querySelectorAll<HTMLButtonElement>('.sheet .group-manage-row')]
    .find((row) => row.textContent?.includes('纳斯达克指数'))!
  groupRow.click()
  await flushPromises()

  const assetRows = [...document.querySelectorAll<HTMLButtonElement>('.sheet .group-asset-row')]
  expect(assetRows).toHaveLength(2)
  expect(assetRows.find((row) => row.textContent?.includes('纳指基金'))!.classList.contains('selected')).toBe(true)
  const bondRow = assetRows.find((row) => row.textContent?.includes('债券基金'))!
  expect(bondRow.textContent).toContain('当前持仓')
  expect(bondRow.classList.contains('selected')).toBe(false)

  bondRow.click()
  await flushPromises()
  expect(mocks.assignGroup).toHaveBeenCalledWith('b', 'g1')

  const memberRow = [...document.querySelectorAll<HTMLButtonElement>('.sheet .group-asset-row')]
    .find((row) => row.textContent?.includes('纳指基金'))!
  memberRow.click()
  await flushPromises()
  expect(mocks.assignGroup).toHaveBeenCalledWith('a', null)

  view.unmount()
})

test('group management creates a new group from the sheet', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.get('.group-manage').trigger('click')
  await flushPromises()

  const input = document.querySelector<HTMLInputElement>('.sheet input')!
  input.value = '美股科技'
  input.dispatchEvent(new Event('input', { bubbles: true }))
  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.createGroup).toHaveBeenCalledWith('美股科技')
  view.unmount()
})

test('opening a position searches by code and fills class and confirmation period automatically', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('button').find((button) => button.text() === '录入持仓')!.trigger('click')
  await flushPromises()

  const search = document.querySelector<HTMLInputElement>('.sheet input[type="search"]')!
  search.value = '000834'
  search.dispatchEvent(new Event('input', { bubbles: true }))
  await new Promise(resolve => setTimeout(resolve, 350))
  await flushPromises()

  expect(mocks.search).toHaveBeenCalledWith('000834')
  const result = document.querySelector<HTMLButtonElement>('.sheet .fund-search-result')!
  expect(result.textContent).toContain('大成纳斯达克100ETF联接(QDII)A')
  result.click()
  await flushPromises()

  const sheetText = document.querySelector('.sheet')!.textContent ?? ''
  expect(sheetText).toContain('大成纳斯达克100ETF联接(QDII)A')
  expect(sheetText).toContain('000834')

  const shares = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.0000"]')!
  shares.value = '10'
  shares.dispatchEvent(new Event('input', { bubbles: true }))
  const cost = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.00"]')!
  cost.value = '100'
  cost.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.createPosition).toHaveBeenCalledWith(expect.objectContaining({
    name: '大成纳斯达克100ETF联接(QDII)',
    code: '000834',
    shareClass: 'A',
    platform: '券商直销',
    confirmationDelayDays: 2
  }))
  view.unmount()
})

test('opening a duplicate holding asks before updating or adding', async () => {
  const duplicate = structuredClone(overview)
  duplicate.positions = [{
    ...positionA,
    id: 'a',
    name: '大成纳斯达克100ETF联接(QDII)',
    code: '000834',
    shareClass: 'A',
    platform: '券商直销',
    shares: 100,
    cost: 1000
  }]
  duplicate.funds = []
  mocks.overview.mockResolvedValue(duplicate)
  mocks.correctShares.mockResolvedValue({
    position: duplicate.positions[0],
    cashBalance: 5000,
    activity: { id: 'corr1', type: 'correction', shares: 120, amount: 900, cashEffect: 0 }
  })

  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('button').find((button) => button.text() === '录入持仓')!.trigger('click')
  await flushPromises()

  const search = document.querySelector<HTMLInputElement>('.sheet input[type="search"]')!
  search.value = '000834'
  search.dispatchEvent(new Event('input', { bubbles: true }))
  await new Promise(resolve => setTimeout(resolve, 350))
  await flushPromises()
  document.querySelector<HTMLButtonElement>('.sheet .fund-search-result')!.click()
  await flushPromises()

  const shares = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.0000"]')!
  shares.value = '120'
  shares.dispatchEvent(new Event('input', { bubbles: true }))
  const cost = document.querySelector<HTMLInputElement>('.sheet input[placeholder="0.00"]')!
  cost.value = '900'
  cost.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.createPosition).not.toHaveBeenCalled()
  expect(document.body.textContent).toContain('已有相同持仓')

  const update = [...document.querySelectorAll<HTMLButtonElement>('.duplicate-actions button')]
    .find((button) => button.textContent?.includes('更新已有持仓'))!
  update.click()
  await flushPromises()

  expect(mocks.correctShares).toHaveBeenCalledWith(expect.objectContaining({
    positionId: 'a',
    shares: 120,
    cost: 900
  }))
  view.unmount()
})

test('fund recurring view reads plans and filters them to the active group', async () => {
  const view = mount(FundsView, { attachTo: document.body })
  await flushPromises()

  await view.findAll('.view-tabs button').find((button) => button.text() === '我的定投')!.trigger('click')
  await flushPromises()
  expect(mocks.plans).toHaveBeenCalledTimes(1)
  expect(view.text()).not.toContain('与自动记账共用同一计划')
  expect(view.findAll('.fund-plan-row')).toHaveLength(2)

  await view.findAll('.group-pill').find((pill) => pill.text() === '纳斯达克指数')!.trigger('click')
  await flushPromises()
  expect(view.findAll('.fund-plan-row')).toHaveLength(1)
  expect(view.find('.fund-plan-row').text()).toContain('纳指基金')

  view.unmount()
})

test('checks quote status only once when no refresh is running', async () => {
  vi.useFakeTimers()
  const view = mount(FundsView)
  try {
    await flushPromises()
    await vi.advanceTimersByTimeAsync(45_000)
    expect(mocks.quoteStatus).toHaveBeenCalledTimes(1)
  } finally {
    view.unmount()
    vi.useRealTimers()
  }
})

test('removes redundant fund hero/tab copy while keeping unconfirmed date warning, cash and group name', async () => {
  const unconfirmed = structuredClone(overview)
  unconfirmed.funds[0]!.historyConfirmed = false
  mocks.overview.mockResolvedValue(unconfirmed)
  const view = mount(FundsView, { attachTo: document.body })
  try {
    await flushPromises()
    expect(view.get('.funds-hero .hero-label').text()).toContain('持仓日期待确认')
    expect(view.find('.funds-metrics .hero-foot').exists()).toBe(false)
    expect(view.find('.positions-cash-head').exists()).toBe(false)
    expect(view.get('.funds-hero > .hero-foot').text()).toContain('可用现金')
    expect(view.get('.funds-hero > .funds-metrics + .hero-foot').text()).toContain('可用现金')
    expect(view.find('.funds-pending-reminder').exists()).toBe(true)
    expect(view.findAll('h2').map((node) => node.text())).not.toContain('持仓明细')
    expect(view.findAll('.fund-title small').map((node) => node.text())).toEqual(['纳斯达克指数', '未分组'])
    expect(view.text()).not.toContain('个类别')

    await view.findAll('.view-tabs button').find((button) => button.text().includes('交易记录'))!.trigger('click')
    await flushPromises()
    expect(view.findAll('.activity-toolbar h2')).toHaveLength(0)
  } finally {
    view.unmount()
  }
})

test('a failed manual refresh keeps holdings visible and can be retried locally', async () => {
  const view = mount(FundsView)
  try {
    await flushPromises()
    mocks.refresh.mockRejectedValueOnce(new Error('offline'))
    await view.get('[aria-label="同步行情"]').trigger('click')
    await flushPromises()
    expect(view.find('.hero-balance').exists()).toBe(true)
    expect(view.get('.quote-retry').text()).toContain('行情刷新失败')
    mocks.refresh.mockResolvedValueOnce({ updated: 1, fundSucceeded: 1, fundFailed: 0 })
    await view.get('.quote-retry button').trigger('click')
    await flushPromises()
    expect(view.find('.quote-retry').exists()).toBe(false)
  } finally {
    view.unmount()
  }
})

test('reloads holdings and shows follow-up error when startup 409 confirms fund buy before later scope fails', async () => {
  const updatedOverview = structuredClone(overview)
  updatedOverview.positions[0]!.shares = 125
  updatedOverview.funds[0]!.classes[0]!.shares = 125
  updatedOverview.funds[0]!.classes[0]!.platforms[0]!.shares = 125
  mocks.overview
    .mockResolvedValueOnce(structuredClone(overview))
    .mockResolvedValueOnce(updatedOverview)

  mocks.quoteStatus
    .mockResolvedValueOnce(structuredClone(quoteStatus))
    .mockResolvedValueOnce({
      ...structuredClone(quoteStatus),
      isRunning: false,
      lastRun: {
        trigger: 'automatic',
        scope: null,
        coveredScopes: ['funds', 'stocks'],
        startedAt: '2026-10-21T02:00:00Z',
        completedAt: '2026-10-21T02:00:01Z',
        durationMs: 1000,
        fundAttempted: 1,
        fundSucceeded: 1,
        fundFailed: 0,
        goldAttempted: 0,
        goldSucceeded: 0,
        goldFailed: 0,
        stockAttempted: 1,
        stockSucceeded: 1,
        stockFailed: 0,
        updated: 0,
        confirmedBuys: 1,
        businessChanged: true,
        statusChanged: false,
        items: [],
        errors: []
      }
    })
    .mockResolvedValueOnce(structuredClone(quoteStatus))

  mocks.refresh
    .mockRejectedValueOnce(new ApiError(409, '行情刷新正在进行中'))
    .mockRejectedValueOnce(new ApiError(500, '黄金补查失败'))

  let startup!: ReturnType<typeof provideStartup>
  const Host = defineComponent({
    setup() {
      startup = provideStartup()
      return () => h(FundsView)
    }
  })

  const view = mount(Host, { attachTo: document.body })
  try {
    await flushPromises()
    startup.finish()
    await flushPromises()

    expect(mocks.refresh).toHaveBeenNthCalledWith(1, 'all', { mode: 'automatic' })
    expect(mocks.refresh).toHaveBeenNthCalledWith(2, 'gold', { mode: 'automatic' })
    expect(mocks.overview).toHaveBeenCalledTimes(2)
    expect(mocks.overview).toHaveBeenNthCalledWith(2, { fresh: true })
    expect(mocks.quoteStatus).toHaveBeenCalledTimes(3)
    expect(view.get('.quote-retry').text()).toContain('黄金补查失败')

    await view.findAll('.fund-card > header')[0]!.trigger('click')
    await flushPromises()
    expect(view.findAll('.fund-class')[0]!.text()).toContain('125.0000 份')
  } finally {
    view.unmount()
  }
})

test('mounts exposure panel in privacy mode instead of hiding it', async () => {
  const pinia = createPinia()
  const preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = true
  mocks.exposure.mockResolvedValue({
    mode: 'full',
    reports: [],
    total: 1000,
    uncovered: 800,
    warnings: [],
    items: [],
    metrics: {
      coveredPercent: 20,
      top10Amount: 200,
      top10Percent: 20,
      maxItem: null,
      overlapAmount: 0,
      overlapPercent: 0,
      overlapItemCount: 0
    },
    markets: [],
    overlaps: []
  })
  mocks.allocation.mockResolvedValue({
    total: 1000,
    hasLeverage: false,
    totalExposurePercent: 100,
    assets: [],
    industries: {
      disclosedFundCount: 0,
      disclosedAmount: 0,
      disclosedPercent: 0,
      indexExcludedAmount: 0,
      indexExcludedPercent: 0,
      csrc: [],
      gics: []
    },
    warnings: []
  })

  vi.useFakeTimers()
  const view = mount(FundsView, {
    global: { plugins: [pinia] },
    attachTo: document.body
  })
  try {
    await flushPromises()
    await view.findAll('.view-tabs button').find((button) => button.text().includes('持仓穿透'))!.trigger('click')
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    expect(view.text()).not.toContain('开启金额显示后可查看持仓穿透')
    expect(view.text()).toContain('Top 10 集中度')
    expect(view.text()).toContain('20.00%')
    expect(view.text()).toContain('¥••••')
  } finally {
    view.unmount()
    vi.useRealTimers()
  }
})
