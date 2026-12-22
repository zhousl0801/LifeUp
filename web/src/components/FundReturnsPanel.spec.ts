import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, expect, test, vi } from 'vitest'
import FundReturnsPanel from './FundReturnsPanel.vue'

const mocks = vi.hoisted(() => ({
  returns: vi.fn(),
  day: vi.fn()
}))

vi.mock('../api/funds', () => ({
  fetchFundReturns: mocks.returns,
  fetchFundReturnDay: mocks.day
}))

const returns = {
  range: 'month',
  from: '2026-10-01',
  to: '2026-10-21',
  intervalFrom: '2026-10-10',
  openingAssetValue: 3000,
  closingAssetValue: 3450,
  netTransfer: 300,
  reconciliationDifference: 0,
  intervalProfit: 150,
  intervalRate: 5,
  holdingProfit: 300,
  holdingRate: 10,
  disclosureDays: 2,
  isComplete: true,
  points: [
    {
      date: '2026-10-10', fundValue: 3300, dailyProfit: 100, cumulativeProfit: 100,
      disclosedFunds: 1, totalFunds: 1, coveredPositions: 1, totalPositions: 1,
      hasDisclosure: true, isComplete: true, status: 'complete'
    },
    {
      date: '2026-10-11', fundValue: 3300, dailyProfit: null, cumulativeProfit: 100,
      disclosedFunds: 0, totalFunds: 1, coveredPositions: 0, totalPositions: 1,
      hasDisclosure: false, isComplete: false, status: 'notDisclosed'
    },
    {
      date: '2026-10-12', fundValue: 3450, dailyProfit: -20, cumulativeProfit: 80,
      disclosedFunds: 1, totalFunds: 2, coveredPositions: 1, totalPositions: 2,
      hasDisclosure: true, isComplete: false, status: 'partial'
    }
  ],
  funds: [],
  notes: ['未披露净值的日期不计当日收益。']
}

const day = {
  date: '2026-10-12',
  totalProfit: null,
  disclosedFunds: 1,
  totalFunds: 2,
  coveredPositions: 0,
  totalPositions: 1,
  isComplete: false,
  status: 'notDisclosed',
  positions: [{
    positionId: 'p1', name: '纳指基金', shareClass: 'A', platform: '平台一',
    value: 1200, dailyProfit: null, netValue: 12, netValueDate: '2026-10-10',
    hasDisclosure: false, isComplete: false, status: 'notDisclosed', note: '该日未披露净值。'
  }],
  notes: ['该日没有基金披露净值。']
}

beforeEach(() => {
  vi.clearAllMocks()
  mocks.returns.mockResolvedValue(structuredClone(returns))
  mocks.day.mockResolvedValue(structuredClone(day))
  document.body.innerHTML = ''
})

test('shows streamlined summary, removes permanent copy, and reveals methodology on demand', async () => {
  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  expect(view.find('h2').exists()).toBe(false)
  expect(view.find('.return-meta').exists()).toBe(false)
  expect(view.find('.calendar-note').exists()).toBe(false)
  expect(view.find('.chart-color-note').exists()).toBe(false)
  expect(view.element.firstElementChild?.classList.contains('range-tabs')).toBe(true)

  const summary = view.find('.return-summary')
  expect(summary.findAll(':scope > div > span').map((item) => item.text())).toEqual(['区间盈亏', '区间收益率'])
  expect(summary.text()).toContain('+150.00')
  expect(summary.text()).toContain('+5.00%')
  expect(summary.text()).not.toContain('持有收益')
  expect(summary.findAll('small')).toHaveLength(0)

  const notesText = view.find('.return-notes').text()
  expect(notesText).toContain('区间盈亏自 2026年10月10日 起算。')
  expect(notesText).not.toContain('未披露净值的日期不计当日收益')

  const infoButton = view.get('button[aria-label="收益口径说明"]')
  expect(infoButton.attributes('aria-expanded')).toBe('false')
  expect(view.find('.calendar-info-panel').exists()).toBe(false)

  await infoButton.trigger('click')
  expect(infoButton.attributes('aria-expanded')).toBe('true')
  const panelId = infoButton.attributes('aria-controls')!
  const panel = view.get(`#${CSS.escape(panelId)}`)
  expect(panel.text()).toContain('按净值披露日归属')
  expect(panel.text()).toContain('含在途')
  expect(panel.text()).toContain('分母')
  expect(panel.text()).toContain('非年化')
  expect(panel.text()).toContain('不代表收益为 0')
  expect(panel.text()).toContain('取整')
  expect(panel.text()).toContain('达到 1 万元时以“万”为单位显示')
  expect(panel.text()).toContain('点击日期')

  await infoButton.trigger('click')
  expect(infoButton.attributes('aria-expanded')).toBe('false')
  expect(view.find('.calendar-info-panel').exists()).toBe(false)
  expect(mocks.returns).toHaveBeenCalledWith('month', null, false)
  view.unmount()
})

test('preserves backend anomaly notes without duplicating start-date deviation', async () => {
  const custom = structuredClone(returns)
  custom.notes = [
    '区间盈亏自 2026-10-10 起算，此前部分基金尚无持仓依据。',
    '部分持仓核对缺少当日行情，区间盈亏不计算。',
    '未披露净值的日期不计当日收益，累计收益沿用上一个有效值。'
  ]
  mocks.returns.mockResolvedValue(custom)

  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  const items = view.findAll('.return-notes li').map((item) => item.text())
  expect(items).toEqual([
    '区间盈亏自 2026-10-10 起算，此前部分基金尚无持仓依据。',
    '部分持仓核对缺少当日行情，区间盈亏不计算。'
  ])
  view.unmount()
})

test('changing range refetches and keeps the selected month', async () => {
  const view = mount(FundReturnsPanel, {
    props: { groupId: 'g1', ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  await view.findAll('.range-tabs button').find((button) => button.text() === '近3月')!.trigger('click')
  await flushPromises()

  expect(mocks.returns).toHaveBeenLastCalledWith('quarter', 'g1', false)
  view.unmount()
})

test('calendar day shows undisclosed rows cleanly without subtitle, valuation or duplicate reasons', async () => {
  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  const dayButton = view.findAll('.calendar-day')
    .find((button) => button.text().startsWith('12'))!
  await dayButton.trigger('click')
  await flushPromises()

  expect(mocks.day).toHaveBeenCalledWith('2026-10-12', null, false)
  const sheet = document.querySelector('.sheet')!
  expect(sheet.querySelector('.sheet-head p')).toBeNull()
  expect(sheet.textContent).toContain('当日合计')
  expect(sheet.querySelector('.day-summary p')?.textContent).toBe('未披露')
  expect(sheet.textContent).toContain('纳指基金')
  expect(sheet.textContent).toContain('A 类 · 平台一')
  expect(sheet.textContent).toContain('—')
  expect(sheet.textContent).not.toMatch(/估值|净值 12|该日未披露净值|该日没有基金披露净值/)
  view.unmount()
})

test('calendar day keeps partial disclosure counts and anomaly reasons while hiding normal rows', async () => {
  mocks.day.mockResolvedValue({
    date: '2026-10-12',
    totalProfit: -20.56,
    disclosedFunds: 1,
    totalFunds: 2,
    coveredPositions: 1,
    totalPositions: 2,
    isComplete: false,
    status: 'partial',
    positions: [
      {
        positionId: 'p1', name: '基金甲', shareClass: 'A', platform: '平台一',
        value: 1200, dailyProfit: -20.56, netValue: 1.23, netValueDate: '2026-10-12',
        hasDisclosure: true, isComplete: true, status: 'complete', note: null
      },
      {
        positionId: 'p2', name: '基金乙', shareClass: 'C', platform: '平台二',
        value: 800, dailyProfit: null, netValue: 0.98, netValueDate: '2026-10-10',
        hasDisclosure: true, isComplete: false, status: 'insufficient', note: '缺少前一净值日，无法计算当日收益。'
      }
    ],
    notes: ['该日仅有部分基金或份额类别披露，合计只包含已披露项目。']
  })

  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  await view.findAll('.calendar-day').find((button) => button.text().startsWith('12'))!.trigger('click')
  await flushPromises()

  const sheet = document.querySelector('.sheet')!
  expect(sheet.querySelector('.day-summary p')?.textContent).toBe('部分披露 · 1/2 个持仓可计算')
  const rows = [...sheet.querySelectorAll('.day-position')]
  expect(rows[0]!.textContent).toContain('−20.56')
  expect(rows[0]!.textContent).not.toMatch(/已披露|估值|净值/)
  expect(rows[1]!.textContent).toContain('依据不足 · 缺少前一净值日，无法计算当日收益。')
  expect(rows[1]!.textContent).not.toMatch(/估值|净值 0\.98/)
  expect(sheet.querySelector('.return-notes')?.textContent).toContain('该日仅有部分基金或份额类别披露')
  view.unmount()
})

test('calendar rounds large daily profit so values do not overlap', async () => {
  const large = structuredClone(returns)
  large.points = [{
    date: '2026-10-20', fundValue: 3300, dailyProfit: 2136.82, cumulativeProfit: 2136.82,
    disclosedFunds: 1, totalFunds: 1, coveredPositions: 1, totalPositions: 1,
    hasDisclosure: true, isComplete: true, status: 'complete'
  }]
  mocks.returns.mockResolvedValue(large)

  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  const dayButton = view.findAll('.calendar-day')
    .find((button) => button.text().startsWith('20'))!
  expect(dayButton.text()).toContain('+2,137')
  expect(dayButton.text()).not.toContain('2,136.82')
  view.unmount()
})

test('group changes refetch returns with the new scope', async () => {
  const view = mount(FundReturnsPanel, {
    props: { groupId: null, ungrouped: false },
    global: { stubs: { FundReturnChart: true } }
  })
  await flushPromises()

  await view.setProps({ groupId: null, ungrouped: true })
  await flushPromises()

  expect(mocks.returns).toHaveBeenLastCalledWith('month', null, true)
  view.unmount()
})
