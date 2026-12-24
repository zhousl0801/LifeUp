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
      coveredAmount: 120,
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
      }
    },
    markets: [
      { market: 'us', amount: 100, percent: 20, itemCount: 1 },
      { market: 'hk', amount: 20, percent: 4, itemCount: 1 }
    ],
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

test('uses full mode only, omits overlap tab, and shows fixed four market filters', async () => {
  const source = { fund: '主动基金', code: '100001', date: '2026-06-30', percent: 5, amount: 10 }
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
        key: 'ISIN.KR7005930003',
        name: '三星电子',
        market: 'overseas',
        amount: 15,
        sources: [source]
      },
      {
        kind: 'stock',
        key: 'unlisted:神秘公司.9999',
        name: '神秘公司',
        market: 'unknown',
        amount: 8,
        sources: [source]
      },
      {
        kind: 'stock',
        key: '1.600001',
        name: '微小仓位',
        market: 'cn',
        amount: 0.2,
        sources: [source]
      }
    ],
    markets: [
      { market: 'us', amount: 100, percent: 20, itemCount: 1 },
      { market: 'hk', amount: 20, percent: 4, itemCount: 1 },
      { market: 'overseas', amount: 15, percent: 3, itemCount: 1 },
      { market: 'unknown', amount: 8, percent: 1.6, itemCount: 1 }
    ],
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

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['a']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    expect(vi.mocked(fetchFundExposure).mock.calls[0]?.[2]).toBe('full')
    expect(wrapper.find('.mode-switch').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('最新重仓')
    expect(wrapper.text()).not.toContain('基金重合')
    expect(wrapper.text()).toContain('穿透覆盖率')
    expect(wrapper.text()).toContain('Top 10 集中度')
    expect(wrapper.text()).toContain('最大单一敞口')
    expect(wrapper.text()).toContain('24.00%')
    expect(wrapper.text()).toContain('微小仓位')

    expect(wrapper.findAll('[aria-label="明细与诊断"] [role="tab"]').map((tab) => tab.text())).toEqual(['底层标的', '报告期'])
    expect(wrapper.findAll('.filter-chip').map((chip) => chip.text())).toEqual(['全部', '美股', '港股', 'A股'])

    await wrapper.findAll('.toolbar-row .tool-button').find((button) => button.text().includes('<0.1%'))!.trigger('click')
    expect(wrapper.text()).not.toContain('微小仓位')

    await wrapper.findAll('.filter-chip').find((button) => button.text() === '港股')!.trigger('click')
    expect(wrapper.get('.item-list').text()).not.toContain('QQQ')
    expect(wrapper.get('.item-percent').text()).toBe('4.00%')

    await wrapper.findAll('[role="tab"]').find((button) => button.text() === '报告期')!.trigger('click')
    expect(wrapper.text()).toContain('2026 年半年报')
    expect(wrapper.get('.report-link').attributes('href')).toContain('H2_AN123_1.pdf')

    await wrapper.get('.header-action[aria-label="查看统计口径说明"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('完整持仓')
    expect(document.body.textContent).not.toContain('最新重仓')
  } finally {
    wrapper.unmount()
  }
})

test('opens market detail sheet when clicking overseas or unknown in legend without changing filter', async () => {
  const sourceA = { fund: '主动甲', code: '100001', date: '2026-06-30', percent: 5, amount: 15 }
  const sourceB = { fund: '主动乙', code: '100002', date: '2026-06-30', percent: 3, amount: 8 }
  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    items: [
      {
        kind: 'index',
        key: 'QQQ',
        name: '纳指组合 · QQQ',
        market: 'us',
        amount: 100,
        sources: [{ fund: '纳指ETF', code: '159509', date: null, benchmark: '纳斯达克100指数', percent: 100, amount: 100 }]
      },
      {
        kind: 'stock',
        key: 'ISIN.KR7005930003',
        name: '三星电子',
        market: 'overseas',
        amount: 15,
        sources: [sourceA]
      },
      {
        kind: 'stock',
        key: 'unlisted:神秘公司.9999',
        name: '神秘公司',
        market: 'unknown',
        amount: 8,
        sources: [sourceB]
      }
    ],
    markets: [
      { market: 'us', amount: 100, percent: 20, itemCount: 1 },
      { market: 'overseas', amount: 15, percent: 3, itemCount: 1 },
      { market: 'unknown', amount: 8, percent: 1.6, itemCount: 1 }
    ]
  }))

  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) }, attachTo: document.body })
  try {
    await vi.advanceTimersByTimeAsync(210)
    await flushPromises()

    const usLegend = wrapper.findAll('.legend-item').find((item) => item.text().includes('美股'))!
    const unknownLegend = wrapper.findAll('.legend-item').find((item) => item.text().includes('暂未识别'))!
    const overseasLegend = wrapper.findAll('.legend-item').find((item) => item.text().includes('海外其他'))!

    expect(usLegend.attributes('aria-haspopup')).toBeUndefined()
    expect(unknownLegend.attributes('aria-haspopup')).toBe('dialog')
    expect(unknownLegend.attributes('aria-pressed')).toBeUndefined()
    expect(overseasLegend.attributes('aria-haspopup')).toBe('dialog')
    expect(overseasLegend.attributes('aria-pressed')).toBeUndefined()

    await usLegend.trigger('click')
    expect(wrapper.findAll('.filter-chip').find((chip) => chip.text() === '美股')!.attributes('aria-pressed')).toBe('true')

    await unknownLegend.trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('神秘公司')
    expect(document.body.textContent).toContain('9999')
    expect(document.body.textContent).toContain('1.60%')
    expect(document.body.textContent).toContain('主动乙')
    expect(wrapper.findAll('.filter-chip').find((chip) => chip.text() === '美股')!.attributes('aria-pressed')).toBe('true')

    const row = document.querySelector<HTMLButtonElement>('.detail-row-button')!
    row.click()
    await flushPromises()
    expect(document.body.textContent).toContain('穿透估算金额')
    expect(document.body.textContent).toContain('主动乙')

    await wrapper.findAll('.legend-item').find((item) => item.text().includes('海外其他'))!.trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('三星电子')
    expect(document.body.textContent).toContain('ISIN.KR7005930003')
    expect(document.body.textContent).toContain('3.00%')
    expect(document.body.textContent).toContain('主动甲')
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

test('masks monetary amounts while keeping percentages, counts, and structure visible', async () => {
  const pinia = createPinia()
  const preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = true

  vi.mocked(fetchFundExposure).mockResolvedValue(createExposureFixture({
    items: [
      {
        kind: 'index',
        key: 'QQQ',
        name: '纳指组合 · QQQ',
        market: 'us',
        amount: 100,
        sources: [{ fund: '纳指ETF', code: '159509', date: null, benchmark: '纳斯达克100指数', percent: 100, amount: 100 }]
      },
      {
        kind: 'stock',
        key: 'unlisted:神秘公司.9999',
        name: '神秘公司',
        market: 'unknown',
        amount: 8,
        sources: [{ fund: '主动乙', code: '100002', date: '2026-06-30', percent: 3, amount: 8 }]
      }
    ],
    markets: [
      { market: 'us', amount: 100, percent: 20, itemCount: 1 },
      { market: 'hk', amount: 20, percent: 4, itemCount: 1 },
      { market: 'unknown', amount: 8, percent: 1.6, itemCount: 1 }
    ]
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
    expect(text).toContain('共 2 个标的')
    expect(text).toContain('¥••••')
    expect(text).not.toContain('100.00')
    expect(text).not.toContain('120.00')
    expect(text).not.toContain('500.00')
    expect(wrapper.get('[role="img"]').attributes('aria-label')).toContain('金额已隐藏')
    expect(wrapper.get('[role="img"]').attributes('aria-label')).not.toContain('500.00')

    await wrapper.findAll('.legend-item').find((item) => item.text().includes('暂未识别'))!.trigger('click')
    await flushPromises()
    const marketSheetText = document.body.textContent ?? ''
    expect(marketSheetText).toContain('暂未识别')
    expect(marketSheetText).toContain('神秘公司')
    expect(marketSheetText).toContain('1.60%')
    expect(marketSheetText).toContain('¥••••')
    expect(marketSheetText).not.toMatch(/¥\s*\d/)
    expect(marketSheetText).not.toContain('8.00')

    await wrapper.get('.item-row').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('¥••••')
    expect(document.body.textContent).not.toContain('¥100.00')
  } finally {
    wrapper.unmount()
  }
})
