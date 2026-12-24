import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import FundExposurePanel from './FundExposurePanel.vue'
import { fetchFundAllocation, fetchFundExposure, type FundAllocation, type FundExposure } from '../api/funds'
import { useHomePreferencesStore } from '../stores/homePreferences'

vi.mock('../api/funds', () => ({
  fetchFundExposure: vi.fn(),
  fetchFundAllocation: vi.fn()
}))

vi.mock('../utils/chartRuntime', () => ({
  loadChartRuntime: vi.fn((): Promise<unknown> => new Promise(() => {}))
}))

function createExposureFixture(overrides: Partial<FundExposure> = {}): FundExposure {
  return {
    mode: 'full',
    reports: [],
    total: 500,
    uncovered: 380,
    warnings: [],
    items: [],
    metrics: {
      coveredPercent: 24,
      top10Amount: 120,
      top10Percent: 24,
      maxItem: {
        kind: 'index',
        key: 'QQQ',
        name: '纳指组合 · QQQ',
        market: 'us',
        amount: 100,
        percent: 20
      },
      overlapAmount: 20,
      overlapPercent: 4,
      overlapItemCount: 1
    },
    markets: [
      { market: 'us', amount: 100, percent: 20, itemCount: 1 },
      { market: 'hk', amount: 20, percent: 4, itemCount: 1 }
    ],
    overlaps: [],
    ...overrides
  }
}

function createAllocationFixture(overrides: Partial<FundAllocation> = {}): FundAllocation {
  return {
    total: 500,
    hasLeverage: false,
    totalExposurePercent: 100,
    assets: [
      {
        key: 'index',
        label: '指数基金',
        amount: 300,
        percent: 60,
        contributors: [{ fund: '纳指ETF', code: '159509', date: null, percent: 100, amount: 300 }]
      },
      {
        key: 'equity',
        label: '股票及存托凭证',
        amount: 200,
        percent: 40,
        contributors: [{ fund: '主动混基', code: '100001', date: '2026-06-30', percent: 100, amount: 200 }]
      }
    ],
    industries: {
      disclosedFundCount: 1,
      disclosedAmount: 200,
      disclosedPercent: 40,
      indexExcludedAmount: 300,
      indexExcludedPercent: 60,
      csrc: [
        {
          taxonomy: 'csrc',
          code: 'C',
          name: '制造业',
          amount: 80,
          percent: 16,
          contributors: [{ fund: '主动混基', code: '100001', date: '2026-06-30', percent: 40, amount: 80 }]
        }
      ],
      gics: [
        {
          taxonomy: 'gics',
          code: '45',
          name: '信息技术',
          amount: 40,
          percent: 8,
          contributors: [{ fund: '主动混基', code: '100001', date: '2026-06-30', percent: 20, amount: 40 }]
        }
      ]
    },
    warnings: [],
    ...overrides
  }
}

beforeEach(() => {
  vi.clearAllMocks()
  document.body.innerHTML = ''
  vi.mocked(fetchFundAllocation).mockResolvedValue(createAllocationFixture())
})

afterEach(() => {
  vi.useRealTimers()
  document.body.innerHTML = ''
})

test('keeps portfolio weights when filtering shared positions and hiding tiny holdings', async () => {
  const source = { fund: '主动基金', code: '100001', date: '2026-03-31', percent: 5, amount: 10 }
  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    items: [
      {
        kind: 'index',
        key: 'QQQ',
        name: '纳指组合 · QQQ',
        market: 'us',
        amount: 100,
        sources: [{ ...source, date: null, code: '159509', benchmark: '纳斯达克科技市值加权指数', percent: 100, amount: 100 }]
      },
      {
        kind: 'stock',
        key: '116.00700',
        name: '腾讯控股',
        market: 'hk',
        amount: 20,
        sources: [source, { ...source, code: '100002' }]
      },
      {
        kind: 'stock',
        key: '1.600001',
        name: '微小仓位',
        market: 'cn',
        amount: 0.2,
        sources: [source]
      }
    ]
  }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['a']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()
    expect(wrapper.text()).toContain('24.00%')
    expect(wrapper.text()).toContain('QQQ')
    expect(wrapper.text()).toContain('微小仓位')

    await wrapper.findAll('.toolbar-row .tool-button').find((button) => button.text().includes('<0.1%'))!.trigger('click')
    expect(wrapper.text()).not.toContain('微小仓位')

    await wrapper.findAll('.filter-chip').find((button) => button.text() === '重合持仓')!.trigger('click')
    expect(wrapper.get('.item-list').text()).not.toContain('QQQ')
    expect(wrapper.get('.item-percent').text()).toBe('4.00%')

    await wrapper.get('.item-row').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('主动基金')
    expect(document.body.textContent).toContain('100002')
  } finally {
    wrapper.unmount()
  }
})

test('defaults to full reports and clears them when switching to latest holdings', async () => {
  vi.mocked(fetchFundExposure)
    .mockResolvedValueOnce(createExposureFixture({
      mode: 'full',
      total: 100,
      uncovered: 100,
      items: [],
      reports: [{
        code: '018147',
        fund: '建信新兴市场',
        date: '2026-06-30',
        count: 22,
        percent: 81.62,
        documentId: 'AN123',
        fromPdf: false
      }]
    }))
    .mockResolvedValueOnce(createExposureFixture({
      mode: 'latest',
      total: 100,
      uncovered: 100,
      reports: [],
      items: []
    }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()
    expect(vi.mocked(fetchFundExposure).mock.calls[0]?.[2]).toBe('full')

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '报告期')!.trigger('click')
    expect(wrapper.text()).toContain('2026 年半年报')
    expect(wrapper.get('.report-link').attributes('href')).toContain('H2_AN123_1.pdf')

    await wrapper.findAll('.mode-button').find((button) => button.text() === '最新重仓')!.trigger('click')
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()
    expect(vi.mocked(fetchFundExposure).mock.calls[1]?.[2]).toBe('latest')
    expect(wrapper.find('.report-list').exists()).toBe(false)

    await wrapper.get('.header-action[aria-label="查看统计口径说明"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('前十大股票')
  } finally {
    wrapper.unmount()
  }
})

test('keeps P0 visible when allocation request fails and supports retry', async () => {
  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    items: [{
      kind: 'stock',
      key: '1.600519',
      name: '贵州茅台',
      market: 'cn',
      amount: 120,
      sources: [{ fund: '主动基金', code: '100001', date: '2026-06-30', percent: 10, amount: 120 }]
    }]
  }))
  vi.mocked(fetchFundAllocation)
    .mockRejectedValueOnce(new Error('network'))
    .mockResolvedValueOnce(createAllocationFixture())

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) } })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    expect(wrapper.text()).toContain('贵州茅台')
    expect(wrapper.text()).toContain('Top 10 集中度')

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '大类资产')!.trigger('click')
    expect(wrapper.text()).toContain('大类资产配置暂时无法加载')

    await wrapper.get('.retry-button').trigger('click')
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()
    expect(wrapper.text()).toContain('指数基金')
  } finally {
    wrapper.unmount()
  }
})

test('renders leveraged asset bars and dual industry taxonomies', async () => {
  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture())
  vi.mocked(fetchFundAllocation).mockResolvedValue(createAllocationFixture({
    hasLeverage: true,
    totalExposurePercent: 121.5,
    assets: [
      {
        key: 'bond',
        label: '债券',
        amount: 550,
        percent: 110,
        contributors: [{ fund: '纯债基', code: '000123', date: '2026-06-30', percent: 110, amount: 550 }]
      },
      {
        key: 'cash',
        label: '现金',
        amount: 57.5,
        percent: 11.5,
        contributors: [{ fund: '纯债基', code: '000123', date: '2026-06-30', percent: 11.5, amount: 57.5 }]
      }
    ]
  }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '大类资产')!.trigger('click')
    expect(wrapper.get('.leverage-badge').text()).toContain('含债券融资杠杆 · 总敞口 121.50%')
    expect(wrapper.findAll('.leverage-row')).toHaveLength(2)

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '行业配置')!.trigger('click')
    expect(wrapper.text()).toContain('国内行业（证监会）')
    expect(wrapper.text()).toContain('港美/海外（GICS）')
    expect(wrapper.text()).toContain('指数基金 60.00% 不拆行业')
  } finally {
    wrapper.unmount()
  }
})

test('opens overlap detail sheet distinguishing exact overlap and QQQ display group', async () => {
  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    overlaps: [
      {
        relation: 'overlap',
        fundA: { fund: '主动甲', code: '100001', date: '2026-06-30' },
        fundB: { fund: '主动乙', code: '100002', date: '2026-06-30' },
        overlapPercent: 6.5,
        sharedCount: 1,
        sharedItems: [{ kind: 'stock', key: '116.00700', name: '腾讯控股', market: 'hk', percentA: 8, percentB: 6.5, minPercent: 6.5 }]
      },
      {
        relation: 'sameDisplayGroup',
        fundA: { fund: '纳指科技', code: '159509', date: null, benchmark: '纳斯达克科技市值加权指数' },
        fundB: { fund: '纳指100', code: '270042', date: null, benchmark: '纳斯达克100指数' },
        overlapPercent: null,
        sharedCount: 0,
        sharedItems: []
      }
    ]
  }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '基金重合')!.trigger('click')
    const rows = wrapper.findAll('.overlap-row')
    expect(rows).toHaveLength(2)
    expect(rows[0]!.text()).toContain('重合 6.50%')
    expect(rows[1]!.text()).toContain('同属纳指 QQQ 组')
    expect(rows[1]!.text()).not.toContain('100%')

    await rows[0]!.trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('腾讯控股')
    expect(document.body.textContent).toContain('6.50%')
  } finally {
    wrapper.unmount()
  }
})

test('masks monetary amounts while keeping percentages, counts, and structure visible', async () => {
  const pinia = createPinia()
  const preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = true

  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    items: [{
      kind: 'index',
      key: 'QQQ',
      name: '纳指组合 · QQQ',
      market: 'us',
      amount: 100,
      sources: [{ fund: '纳指ETF', code: '159509', date: null, benchmark: '纳斯达克100指数', percent: 100, amount: 100 }]
    }]
  }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, {
    props: { positionIds: new Set(['p']) },
    global: { plugins: [pinia] },
    attachTo: document.body
  })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    const text = wrapper.text()
    expect(text).toContain('24.00%')
    expect(text).toContain('1 个重合标的')
    expect(text).toContain('¥••••')
    expect(text).not.toContain('100.00')
    expect(text).not.toContain('120.00')
    expect(text).not.toContain('500.00')
    expect(wrapper.get('[role="img"]').attributes('aria-label')).toContain('金额已隐藏')
    expect(wrapper.get('[role="img"]').attributes('aria-label')).not.toContain('500.00')

    await wrapper.get('.item-row').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('¥••••')
    expect(document.body.textContent).not.toContain('¥100.00')
  } finally {
    wrapper.unmount()
  }
})
