// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { beforeEach, expect, test, vi } from 'vitest'
import { useHomePreferencesStore } from '../stores/homePreferences'
import LedgerStatsPanel from './LedgerStatsPanel.vue'
import { initializeTheme, setThemeMode, setThemePreset } from '../utils/theme'
import { themePresets } from '../utils/themePresets'
import type { EntryStats } from '../types/entry'

const mocks = vi.hoisted(() => ({
  fetchEntryPeriod: vi.fn(),
  fetchMonthlyBudget: vi.fn(),
  loadChartRuntime: vi.fn((): Promise<unknown> => new Promise(() => {}))
}))

vi.mock('../api/entries', () => ({
  fetchEntryPeriod: mocks.fetchEntryPeriod
}))

vi.mock('../api/ledger', () => ({
  fetchMonthlyBudget: mocks.fetchMonthlyBudget,
  updateMonthlyBudget: vi.fn()
}))

vi.mock('../utils/chartRuntime', () => ({
  loadChartRuntime: mocks.loadChartRuntime
}))

const sampleStats: EntryStats = {
  period: 'month',
  anchor: '2026-11-23',
  from: '2026-11-01',
  to: '2026-11-30',
  coveredDays: 23,
  income: 12000,
  expense: 4280.5,
  incomeDailyAverage: 521.74,
  expenseDailyAverage: 186.11,
  points: [
    { date: '2026-11-01', label: '1日', income: 12000, expense: 1200, category: '房租' },
    { date: '2026-11-05', label: '5日', income: 0, expense: 3080.5, category: '餐饮' }
  ],
  incomeCategories: [
    { category: '工资', amount: 12000, count: 1, share: 100, previousAmount: 10000, parentGroup: '经常收入' }
  ],
  expenseCategories: [
    { category: '餐饮', amount: 3080.5, count: 16, share: 71.97, previousAmount: 2800, parentGroup: '必要' },
    { category: '房租', amount: 1200, count: 1, share: 28.03, previousAmount: 1200, parentGroup: '固定' }
  ],
  incomeGroups: [
    { category: '经常收入', amount: 12000, count: 1, share: 100, previousAmount: 10000 }
  ],
  expenseGroups: [
    { category: '必要', amount: 3080.5, count: 16, share: 71.97, previousAmount: 2800 },
    { category: '固定', amount: 1200, count: 1, share: 28.03, previousAmount: 1200 }
  ],
  comparison: {
    comparable: true,
    label: '较上月同期',
    previousFrom: '2026-10-01',
    previousTo: '2026-10-23',
    previousIncome: 10000,
    previousExpense: 4673,
    previousSurplus: 5327,
    incomeDelta: 2000,
    incomeDeltaPercent: 20,
    expenseDelta: -392.5,
    expenseDeltaPercent: -8.4,
    surplusDelta: 2392.5
  },
  topExpenses: [
    { id: 'e-1', kind: 'expense', businessDate: '2026-11-01', category: '房租', note: '11月房租', amount: 1200 }
  ],
  topIncomes: [
    { id: 'i-1', kind: 'income', businessDate: '2026-11-01', category: '工资', note: '11月工资', amount: 12000 }
  ],
  note: null
}

beforeEach(() => {
  vi.clearAllMocks()
  mocks.fetchMonthlyBudget.mockResolvedValue({ amount: 6000 })
  mocks.fetchEntryPeriod.mockResolvedValue({
    page: 1,
    pageSize: 50,
    totalCount: 1,
    period: 'month',
    from: '2026-11-01',
    to: '2026-11-30',
    income: 0,
    expense: 3080.5,
    surplus: -3080.5,
    entries: [
      {
        id: 'e-2',
        kind: 'expense',
        category: '餐饮',
        amount: 320,
        businessDate: '2026-11-18',
        note: '聚餐',
        source: 'manual',
        status: 'active',
        createdAt: '2026-11-18T00:00:00Z',
        updatedAt: '2026-11-18T00:00:00Z',
        reversedAt: null,
        reversalReason: null
      }
    ]
  })
})

test('renders comparison badge, expands first-level group, and opens detail sheet for child category', async () => {
  const wrapper = mount(LedgerStatsPanel, {
    props: {
      stats: sampleStats,
      loading: false,
      period: 'month',
      anchor: '2026-11-23',
      today: '2026-11-23',
      periodLabel: '11月',
      mode: 'expense',
      byGroup: true,
      categories: [],
      categoryIconsByKind: new Map()
    }
  })

  await flushPromises()
  expect(wrapper.text()).toContain('较上月同期 -8.4%')
  expect(wrapper.text()).toContain('11月房租')

  await wrapper.find('.rank-row').trigger('click')
  expect(wrapper.find('.sub-row').text()).toContain('餐饮')

  await wrapper.find('.sub-row').trigger('click')
  await flushPromises()
  expect(mocks.fetchEntryPeriod).toHaveBeenCalledWith(expect.objectContaining({
    period: 'month',
    anchor: '2026-11-23',
    kind: 'expense',
    category: '餐饮',
    sort: 'amountDesc'
  }))
  expect(document.body.textContent).toContain('聚餐')
  wrapper.unmount()
})

test('updates the mounted donut and ranking in one render with the new palette and preserves selection', async () => {
  const donut = { on: vi.fn(), setOption: vi.fn(), resize: vi.fn(), dispose: vi.fn() }
  const trend = { on: vi.fn(), setOption: vi.fn(), resize: vi.fn(), dispose: vi.fn() }
  mocks.loadChartRuntime.mockResolvedValue({
    init: (element: HTMLElement) => element.classList.contains('donut-canvas') ? donut : trend
  })
  setThemePreset('binance')
  setThemeMode('light')
  const stats = {
    ...sampleStats,
    expenseCategories: Array.from({ length: 7 }, (_, index) => ({
      category: `分类 ${index + 1}`, amount: 14 - index, count: 1, share: 14, previousAmount: 0
    }))
  }
  const wrapper = mount(LedgerStatsPanel, {
    global: { plugins: [createPinia()] },
    props: {
      stats, loading: false, period: 'month', anchor: stats.anchor, today: stats.anchor,
      periodLabel: '11月', mode: 'expense', byGroup: false,
      categories: [], categoryIconsByKind: new Map()
    }
  })
  try {
    await flushPromises()
    await wrapper.get('.donut-legend button').trigger('click')
    expect(wrapper.get('.donut-center').text()).toContain('分类 1')
    donut.setOption.mockClear()
    trend.setOption.mockClear()

    setThemePreset('wise')
    setThemeMode('dark')
    await flushPromises()

    const { series, remainder } = themePresets.wise.categoryPalette.dark
    expect(donut.setOption).toHaveBeenCalledOnce()
    expect(trend.setOption).toHaveBeenCalledOnce()
    const slices = donut.setOption.mock.calls[0]![0].series[0].data
    expect(slices).toHaveLength(6)
    expect(slices[0]).toEqual({ name: '分类 1', value: 14, itemStyle: { color: series[0], opacity: 1 } })
    expect(slices[1]).toMatchObject({ itemStyle: { color: series[1], opacity: 0.35 } })
    expect(slices.at(-1)).toEqual({ name: '其余分类', value: 17, itemStyle: { color: remainder, opacity: 0.35 } })
    expect(wrapper.get<HTMLElement>('.rank-icon').element.style.getPropertyValue('--cat-color')).toBe(series[0])
    expect(wrapper.get('.donut-center').text()).toContain('分类 1')
  } finally {
    wrapper.unmount()
    mocks.loadChartRuntime.mockReset()
    mocks.loadChartRuntime.mockImplementation(() => new Promise(() => {}))
    localStorage.clear()
    initializeTheme()
  }
})

test('hides chart labels, ranking amounts and tooltips when switching privacy in place', async () => {
  const pinia = createPinia()
  const store = useHomePreferencesStore(pinia)
  const trend = { on: vi.fn(), setOption: vi.fn(), resize: vi.fn(), dispose: vi.fn() }
  const donut = { ...trend, setOption: vi.fn() }
  mocks.loadChartRuntime.mockResolvedValue({
    init: (element: HTMLElement) => element.classList.contains('donut-canvas') ? donut : trend
  })
  const wrapper = mount(LedgerStatsPanel, {
    global: { plugins: [pinia] },
    props: {
      stats: sampleStats, loading: false, period: 'month', anchor: sampleStats.anchor, today: sampleStats.anchor,
      periodLabel: '11月', mode: 'expense', byGroup: false, categories: [], categoryIconsByKind: new Map()
    }
  })
  try {
    await flushPromises()
    expect(wrapper.html()).not.toMatch(/4,280|3,080|6,000|320\.00/)
    expect(trend.setOption.mock.lastCall![0].tooltip.show).toBe(false)
    store.amountsMasked = false
    await flushPromises()
    expect(wrapper.get('.stats-chart').attributes('aria-label')).toContain('4,280.50')
    expect(trend.setOption.mock.lastCall![0].tooltip.show).toBe(true)
    store.amountsMasked = true
    await wrapper.setProps({ mode: 'balance' })
    expect(wrapper.html()).not.toMatch(/4,280|3,080|6,000|12,000|7,719/)
    const option = trend.setOption.mock.lastCall![0]
    expect(option.yAxis.axisLabel.formatter(1000)).toBe('')
    expect(option.tooltip.formatter([{ dataIndex: 0 }])).toBe('')
  } finally {
    wrapper.unmount()
    mocks.loadChartRuntime.mockReset()
  }
})
