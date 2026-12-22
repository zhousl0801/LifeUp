import { createPinia } from 'pinia'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, expect, test, vi } from 'vitest'
import PlanView from './PlanView.vue'
import type { PlanOverview } from '../types/plan'
import { useMessages } from '../composables/useMessage'

const mocks = vi.hoisted(() => ({
  overview: vi.fn(),
  occurrences: vi.fn(),
  calendar: vi.fn(),
  funds: vi.fn(),
  search: vi.fn(),
  createPosition: vi.fn(),
  save: vi.fn(),
  pause: vi.fn(),
  resume: vi.fn(),
  remove: vi.fn(),
  run: vi.fn(),
  retry: vi.fn(),
  skip: vi.fn(),
  salary: vi.fn()
}))

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  useRoute: () => ({ name: 'plans', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
}))
vi.mock('../api/plans', () => ({
  fetchPlanOverview: mocks.overview,
  fetchPlanOccurrences: mocks.occurrences,
  fetchPlanCalendar: mocks.calendar,
  savePlan: mocks.save,
  pausePlan: mocks.pause,
  resumePlan: mocks.resume,
  deletePlan: mocks.remove,
  runPlans: mocks.run,
  retryOccurrence: mocks.retry,
  skipOccurrence: mocks.skip
}))
vi.mock('../api/funds', () => ({
  fetchFundOverview: mocks.funds,
  searchFunds: mocks.search,
  createFundPosition: mocks.createPosition
}))
vi.mock('../api/salary', () => ({
  fetchSalaryProfile: mocks.salary
}))

const overview = {
  plans: [{
    id: 'plan-1',
    type: 'salaryIncome',
    name: '工资到账',
    amount: 1000,
    cycle: 'monthly',
    dayOfMonth: 15,
    dayOfWeek: null,
    monthOfYear: null,
    time: '09:00:00',
    startDate: '2026-10-01',
    generateFrom: '2026-10-01',
    isActive: true,
    fundPositionId: null,
    fundPositionName: null,
    nextDueDate: '2026-11-15',
    version: 0
  }],
  pendingOccurrences: [] as unknown[],
  activeCount: 1,
  nextDueDate: '2026-11-15',
  cashBalance: 10000,
  providentBalance: 0
}

const { clear } = useMessages()

beforeEach(() => {
  clear()
  vi.clearAllMocks()
  mocks.overview.mockResolvedValue(structuredClone(overview))
  mocks.occurrences.mockResolvedValue({ items: [], page: 1, pageSize: 10, totalCount: 0 })
  mocks.calendar.mockResolvedValue({
    year: 2026,
    month: 10,
    days: [{
      date: '2026-10-19',
      isTradingDay: false,
      markets: [
        { name: '中国', market: 'CN', year: 2026, isOpen: true, isHalfDay: false, usesWeekdayFallback: false, sourceUrl: null },
        { name: '美国', market: 'US', year: 2026, isOpen: true, isHalfDay: false, usesWeekdayFallback: false, sourceUrl: null },
        { name: '香港', market: 'HK', year: 2026, isOpen: false, isHalfDay: false, usesWeekdayFallback: false, sourceUrl: null }
      ]
    }]
  })
  mocks.funds.mockResolvedValue({ positions: [] })
  mocks.salary.mockResolvedValue({ profile: null })
  document.body.innerHTML = ''
})

test('plan list shows the active salary plan and can save a new salary plan', async () => {
  mocks.save.mockResolvedValue({})
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  expect(view.find('.group-income .plan-card').exists()).toBe(false)
  await view.find('.group-income .group-toggle').trigger('click')
  await flushPromises()

  expect(view.text()).toContain('工资到账')
  expect(view.text()).toContain('每月 15 日 09:00')

  const newButton = view.findAll('button').find((button) => button.attributes('aria-label') === '新增工资收入计划')!
  await newButton.trigger('click')
  await flushPromises()

  expect(document.querySelector('.sheet')!.textContent).not.toContain('计划类型')

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  inputs[1]!.value = '1000'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.save).toHaveBeenCalledTimes(1)
  expect(mocks.save.mock.calls[0]![0]).toMatchObject({
    type: 'salaryIncome',
    amount: 1000,
    cycle: 'monthly',
    dayOfMonth: 15
  })
  expect(mocks.save.mock.calls[0]![0].requestId).toBeTruthy()
  view.unmount()
})

test('salary profile marks salary plans as managed and shows the yearly bonus', async () => {
  mocks.salary.mockResolvedValue({
    profile: {
      baseMonthlySalary: 20_000,
      netMonthlySalary: 12_000,
      providentMonthly: 4_800,
      bonusMonths: 4,
      bonusNetAmount: 60_000,
      bonusPayoutMonth: 1,
      payDay: 15
    }
  })
  const withBonus = structuredClone(overview) as PlanOverview
  withBonus.plans.push({
    id: 'plan-bonus',
    type: 'bonusIncome',
    name: '年终奖',
    amount: 60_000,
    cycle: 'yearly',
    dayOfMonth: 15,
    dayOfWeek: null,
    monthOfYear: 2,
    time: '09:00:00',
    startDate: '2027-01-15',
    generateFrom: '2027-01-15',
    isActive: true,
    fundPositionId: null,
    fundPositionName: null,
    nextDueDate: '2027-01-15',
    version: 0
  })
  withBonus.activeCount = 2
  mocks.overview.mockResolvedValue(withBonus)

  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  expect(view.find('.salary-card').exists()).toBe(false)
  expect(view.findAll('button').some(button => button.attributes('aria-label') === '新增工资收入计划')).toBe(false)

  await view.find('.group-income .group-toggle').trigger('click')
  await flushPromises()

  const cards = view.findAll('.group-income .plan-card')
  const salaryCard = cards.find(card => card.text().includes('工资到账'))!
  const bonusCard = cards.find(card => card.text().includes('年终奖到账'))!

  expect(salaryCard.find('.managed-badge').exists()).toBe(true)
  expect(bonusCard.find('.managed-badge').exists()).toBe(true)
  expect(bonusCard.text()).not.toContain('由工资档案管理')
  expect(view.text()).toContain('工资 ¥1,000.00/月')
  expect(view.text()).toContain('年终奖 ¥60,000.00/年')
  expect(salaryCard.findAll('button').some(button => button.text() === '删除')).toBe(false)
  expect(bonusCard.text()).toContain('每年 2 月 15 日')
  expect(bonusCard.findAll('button').some(button => button.text() === '编辑')).toBe(false)

  await salaryCard.findAll('button').find(button => button.text() === '编辑')!.trigger('click')
  await flushPromises()

  expect(document.body.textContent).toContain('金额由工资档案管理')
  expect(document.querySelector('.readonly-field')).not.toBeNull()
  view.unmount()
})

test('edits a bonus plan after the salary profile is disabled', async () => {
  const withBonus = structuredClone(overview) as PlanOverview
  withBonus.plans.push({
    id: 'plan-bonus',
    type: 'bonusIncome',
    name: '年终奖',
    amount: 60_000,
    cycle: 'yearly',
    dayOfMonth: 15,
    dayOfWeek: null,
    monthOfYear: 2,
    time: '09:00:00',
    startDate: '2027-02-15',
    generateFrom: '2027-02-15',
    isActive: true,
    fundPositionId: null,
    fundPositionName: null,
    nextDueDate: '2027-02-15',
    version: 0
  })
  withBonus.activeCount = 2
  mocks.overview.mockResolvedValue(withBonus)
  mocks.save.mockResolvedValue({})

  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.find('.group-income .group-toggle').trigger('click')
  await flushPromises()

  const bonusCard = view.findAll('.group-income .plan-card')
    .find(card => card.text().includes('年终奖到账'))!
  const edit = bonusCard.findAll('button').find(button => button.text() === '编辑')
  expect(edit).toBeTruthy()
  await edit!.trigger('click')
  await flushPromises()

  const inputs = Array.from(document.querySelectorAll<HTMLInputElement>('.sheet form input'))
  inputs[1]!.value = '70000'
  inputs[1]!.dispatchEvent(new Event('input', { bubbles: true }))
  const select = document.querySelector<HTMLSelectElement>('.sheet form select')!
  select.value = '2'
  select.dispatchEvent(new Event('change', { bubbles: true }))
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.save.mock.calls[0]![0]).toMatchObject({
    type: 'bonusIncome',
    cycle: 'yearly',
    amount: 70_000,
    monthOfYear: 2
  })
  view.unmount()
})

test('plans are grouped by type and share classes of the same fund merge into one card', async () => {
  const salary = overview.plans[0]!
  const fund = {
    ...salary,
    id: 'fund-a',
    type: 'fundSip',
    name: '大成纳斯达克100ETF联接 A · 交易日定投',
    amount: 100,
    cycle: 'tradingDay',
    dayOfMonth: null,
    dayOfWeek: null,
    fundPositionId: 'position-a',
    fundPositionName: '大成纳斯达克100ETF联接 A',
    fundTarget: { name: '大成纳斯达克100ETF联接', code: '000834', shareClass: 'A' },
    nextDueDate: '2026-10-28'
  }
  const fundC = {
    ...fund,
    id: 'fund-c',
    name: '大成纳斯达克100ETF联接 C · 交易日定投',
    fundPositionId: 'position-c',
    fundPositionName: '大成纳斯达克100ETF联接 C',
    fundTarget: { name: '大成纳斯达克100ETF联接', code: '008971', shareClass: 'C' }
  }
  const provident = {
    ...salary,
    id: 'provident-1',
    type: 'providentDeposit',
    name: '公积金缴存',
    amount: 3444
  }
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    plans: [salary, fund, fundC, provident],
    activeCount: 4
  })

  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  await view.find('.group-fund .group-toggle').trigger('click')
  await view.find('.group-provident .group-toggle').trigger('click')
  await view.find('.group-income .group-toggle').trigger('click')
  await flushPromises()

  expect(view.text()).toContain('基金定投')
  expect(view.text()).toContain('公积金')
  expect(view.text()).toContain('工资收入')
  expect(view.findAll('.fund-plan-card')).toHaveLength(1)
  expect(view.findAll('.fund-plan-row')).toHaveLength(2)
  expect(view.find('.fund-plan-card').text()).toContain('A 类 / C 类')
  expect(view.find('.fund-plan-card').text()).toContain('000834 / 008971')
  expect(view.find('.fund-plan-card').text()).toContain('¥200.00')
  expect(view.find('.group-provident').text()).toContain('公积金缴存')
  expect(view.find('.group-income').text()).toContain('工资到账')
  view.unmount()
})


test('execution records paginate ten per page', async () => {
  const makeOccurrence = (page: number, index: number) => ({
    id: `occurrence-${page}-${index}`,
    planId: 'plan-1',
    planName: `第 ${page} 页记录 ${index + 1}`,
    type: 'salaryIncome',
    amount: 100,
    dueDate: '2026-11-15',
    dueTime: '09:00:00',
    status: 'completed',
    relatedRecordId: null,
    errorMessage: null,
    executedAt: null,
    periodKey: 'M2026-11-15',
    planVersion: 0
  })
  mocks.occurrences.mockImplementation(async (page: number) => ({
    items: Array.from({ length: 10 }, (_, index) => makeOccurrence(page, index)),
    page,
    pageSize: 10,
    totalCount: 23
  }))

  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  expect(view.text()).toContain('共 23 条')
  expect(view.find('.occurrence-card').exists()).toBe(false)
  await view.find('.occurrence-head').trigger('click')
  await flushPromises()

  expect(view.text()).toContain('第 1 / 3 页')
  expect(view.findAll('.occurrence-card')).toHaveLength(10)

  await view.findAll('button').find(button => button.text() === '下一页')!.trigger('click')
  await flushPromises()

  expect(mocks.occurrences).toHaveBeenLastCalledWith(2, 10)
  expect(view.text()).toContain('第 2 / 3 页')
  expect(view.text()).toContain('第 2 页记录 1')

  const previous = view.findAll('button').find(button => button.text() === '上一页')!
  expect(previous.attributes('disabled')).toBeUndefined()
  await previous.trigger('click')
  await flushPromises()

  expect(mocks.occurrences).toHaveBeenLastCalledWith(1, 10)
  expect(view.text()).toContain('第 1 / 3 页')
  view.unmount()
})

test('trading-day SIP selects one share class across channels and sends a business target', async () => {
  const position = { id: 'source-1', name: '测试基金', code: '000001', shareClass: 'C', platform: '渠道甲', confirmationDelayDays: 2 }
  mocks.funds.mockResolvedValue({ positions: [position, { ...position, id: 'source-2', platform: '渠道乙' }] })
  mocks.save.mockResolvedValue({})
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('button').find(button => button.attributes('aria-label') === '新增基金计划')!.trigger('click')
  const select = (label: string) => [...document.querySelectorAll('label')].find(item => item.querySelector('span')?.textContent === label)!.querySelector('select')!
  expect(document.querySelector('.sheet')!.textContent).not.toContain('计划类型')
  await flushPromises()
  const target = select('基金及份额类别')
  expect(target.options).toHaveLength(2)
  expect(target.textContent).not.toContain('渠道甲')
  target.value = 'source-1'
  target.dispatchEvent(new Event('change', { bubbles: true }))
  const cycle = select('周期')
  cycle.value = 'tradingDay'
  cycle.dispatchEvent(new Event('change', { bubbles: true }))
  const amount = [...document.querySelectorAll('label')].find(item => item.querySelector('span')?.textContent === '每期金额（元）')!.querySelector('input')!
  amount.value = '100'
  amount.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
  expect(select('周期').value).toBe('tradingDay')
  expect(document.querySelector('.sheet')!.textContent).not.toContain('每月日期')
  expect(document.querySelector('.sheet')!.textContent).not.toContain('星期')
  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()
  expect(mocks.save).toHaveBeenCalledWith(expect.objectContaining({
    cycle: 'tradingDay', dayOfMonth: null, dayOfWeek: null, fundPositionId: null,
    fundTarget: { name: '测试基金', code: '000001', shareClass: 'C' },
    tradingScope: 'threeMarkets'
  }))
  view.unmount()
})

test('searching a new fund creates a zero-share position before saving the SIP', async () => {
  mocks.funds.mockResolvedValue({ positions: [] })
  mocks.search.mockResolvedValue([{
    code: '000834',
    name: '大成纳斯达克100ETF联接(QDII)A',
    baseName: '大成纳斯达克100ETF联接(QDII)',
    shareClass: 'A',
    fundType: '指数型-海外股票',
    isQdii: true,
    confirmationDelayDays: 2
  }])
  mocks.createPosition.mockResolvedValue({})
  mocks.save.mockResolvedValue({})

  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('button').find(button => button.attributes('aria-label') === '新增基金计划')!.trigger('click')
  await flushPromises()

  const search = document.querySelector<HTMLInputElement>('.sheet input[type="search"]')!
  search.value = '000834'
  search.dispatchEvent(new Event('input', { bubbles: true }))
  await new Promise(resolve => setTimeout(resolve, 350))
  await flushPromises()

  expect(mocks.search).toHaveBeenCalledWith('000834')
  document.querySelector<HTMLButtonElement>('.sheet .fund-search-result')!.click()
  await flushPromises()

  const setValue = (label: string, value: string) => {
    const input = [...document.querySelectorAll('.sheet label')]
      .find((item) => item.querySelector('span')?.textContent === label)!
      .querySelector('input')!
    input.value = value
    input.dispatchEvent(new Event('input', { bubbles: true }))
  }

  setValue('每期金额（元）', '500')
  setValue('每期申购费（元）', '2')
  await flushPromises()

  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()

  expect(mocks.createPosition).toHaveBeenCalledWith(expect.objectContaining({
    name: '大成纳斯达克100ETF联接(QDII)',
    code: '000834',
    shareClass: 'A',
    shares: 0,
    cost: 0,
    confirmationDelayDays: 2
  }))
  expect(mocks.save).toHaveBeenCalledWith(expect.objectContaining({
    type: 'fundSip',
    amount: 500,
    fee: 2,
    fundTarget: {
      name: '大成纳斯达克100ETF联接(QDII)',
      code: '000834',
      shareClass: 'A'
    }
  }))
  view.unmount()
})

test('calendar shows official coverage, missing-year fallback and overseas closures', async () => {
  const markets = [
    { name: '中国', market: 'CN', year: 2027, isOpen: true, isHalfDay: false, usesWeekdayFallback: true, sourceUrl: null },
    { name: '美国', market: 'US', year: 2027, isOpen: false, isHalfDay: false, usesWeekdayFallback: false, sourceUrl: 'https://www.nasdaq.com/market-activity/stock-market-holiday-schedule' },
    { name: '香港', market: 'HK', year: 2027, isOpen: true, isHalfDay: false, usesWeekdayFallback: true, sourceUrl: null }
  ]
  const day = { date: '2027-01-04', isTradingDay: false, markets }
  mocks.calendar.mockResolvedValue({ year: 2026, month: 10, days: [day] })
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  expect(view.text()).toContain('交易日历')
  expect(view.text()).toContain('中国 2027 · 工作日回退')
  expect(view.text()).toContain('美国 2027 · 官方日历')
  expect(view.text()).toContain('本月有 1 天因海外休市')
  expect(view.find('.closure-dot.us').exists()).toBe(true)
  view.unmount()
})


test('editing a SIP with unavailable fund choices shows retry instead of submitting', async () => {
  mocks.overview.mockResolvedValue({ ...structuredClone(overview), plans: [{ ...overview.plans[0], type: 'fundSip', fundPositionId: 'source-1' }] })
  mocks.funds.mockRejectedValue(new Error('offline'))
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.find('.group-fund .group-toggle').trigger('click')
  await flushPromises()
  await view.findAll('button').find(button => button.text() === '编辑')!.trigger('click')
  await flushPromises()
  expect(document.querySelector('.sheet')!.textContent).toContain('基金类别加载失败，请重试。')
  document.querySelector('.sheet form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()
  expect(mocks.save).not.toHaveBeenCalled()
  expect(document.querySelector('button[type="submit"]')!.hasAttribute('disabled')).toBe(true)
  view.unmount()
})

test('every plan group exposes the add entry on the right and shares one empty state', async () => {
  mocks.overview.mockResolvedValue({
    ...structuredClone(overview),
    plans: [],
    activeCount: 0
  })
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()

  const groups = ['.group-fund', '.group-provident', '.group-income'].map(selector => view.find(selector))

  for (const group of groups) {
    expect(group.find('.group-add').exists()).toBe(true)
    expect(group.find('.group-add').text()).toContain('新增')
    expect(group.find('.group-heading').text()).toContain('暂无计划')
    expect(group.text().match(/暂无计划/g)).toHaveLength(1)
  }

  expect(view.findAll('button').some(button => button.text() === '新建计划')).toBe(false)
  view.unmount()
})

test('provident plan form only offers deposit and withdrawal', async () => {
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.findAll('button').find(button => button.attributes('aria-label') === '新增公积金计划')!.trigger('click')
  await flushPromises()

  const typeSelect = [...document.querySelectorAll('.sheet label')]
    .find(label => label.querySelector('span')?.textContent === '计划类型')!
    .querySelector('select')!

  expect([...typeSelect.options].map(option => option.text)).toEqual(['缴存', '提取'])
  view.unmount()
})

test('deleting a plan requires confirmation and sends the plan id', async () => {
  mocks.remove.mockResolvedValue({})
  const view = mount(PlanView, { attachTo: document.body })
  await flushPromises()
  await view.find('.group-income .group-toggle').trigger('click')
  await flushPromises()

  await view.findAll('button').find(button => button.text() === '删除')!.trigger('click')
  await flushPromises()

  expect(document.querySelector('.sheet')!.textContent).toContain('删除计划「工资到账」')
  expect(mocks.remove).not.toHaveBeenCalled()

  document.querySelector<HTMLButtonElement>('.sheet .confirm-button')!.click()
  await flushPromises()

  expect(mocks.remove).toHaveBeenCalledTimes(1)
  expect(mocks.remove.mock.calls[0]![0]).toBe('plan-1')
  expect(mocks.remove.mock.calls[0]![1]).toBeTruthy()
  expect(document.querySelector('.sheet')).toBeNull()
  view.unmount()
})

test('plan header merges tabs with back, privacy and run controls', async () => {
  const pinia = createPinia()
  const view = mount(PlanView, { global: { plugins: [pinia] } })
  try {
    await flushPromises()
    const header = view.get('.plan-header')
    expect(header.find('.goal-tabs').exists()).toBe(true)
    expect(header.find('[aria-label="返回"]').exists()).toBe(true)
    expect(header.find('[aria-label="立即执行"]').exists()).toBe(true)
    await header.get('[aria-label="显示所有页面金额"]').trigger('click')
    expect(useHomePreferencesStore(pinia).amountsMasked).toBe(false)
  } finally {
    view.unmount()
  }
})
