import { createPinia, setActivePinia } from 'pinia'
import { DOMWrapper, enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import CashView from './CashView.vue'
import { ApiError } from '../api/client'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { CashOverview } from '../types/cash'
import { todayInBusinessTimeZone } from '../utils/format'
import { formatPeriodLabel, shiftAnchor } from '../utils/period'

const mocks = vi.hoisted(() => ({
  cash: vi.fn(),
  reconcile: vi.fn(),
  push: vi.fn(),
  replace: vi.fn()
}))

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a :href="to"><slot /></a>' },
  onBeforeRouteLeave: vi.fn(),
  useRoute: () => ({ name: 'cash', query: {} }),
  useRouter: () => ({ push: mocks.push, replace: mocks.replace })
}))

vi.mock('../api/cash', () => ({
  fetchCashOverview: mocks.cash,
  reconcileCash: mocks.reconcile
}))

const today = todayInBusinessTimeZone()
const currentMonth = today.slice(0, 7)
const previousMonth = shiftAnchor(`${currentMonth}-01`, 'month', -1).slice(0, 7)

function buildOverview(overrides: Partial<CashOverview> = {}): CashOverview {
  return {
    version: 1,
    balance: 12000,
    asOfDate: today,
    from: `${currentMonth}-01`,
    to: `${currentMonth}-28`,
    openingBalance: 10000,
    inflow: 8400,
    outflow: 6400,
    adjustmentTotal: 0,
    netChange: 2000,
    ledgerStartDate: `${previousMonth}-01`,
    dailyInflow: 8000,
    dailyOutflow: 2400,
    dailyNet: 5600,
    assetTransferInflow: 400,
    assetTransferOutflow: 4000,
    assetTransferNet: -3600,
    upcomingSip: null,
    activities: [],
    ...overrides
  }
}

let pinia: ReturnType<typeof createPinia>

enableAutoUnmount(afterEach)

function mountCash(attachTo?: HTMLElement) {
  return mount(CashView, { attachTo, global: { plugins: [pinia], stubs: { RouterLink: true } } })
}

beforeEach(() => {
  pinia = createPinia()
  setActivePinia(pinia)
  useHomePreferencesStore().amountsMasked = false
  vi.resetAllMocks()
})

test('hero separates daily net from asset transfers and opens flow breakdown sheet', async () => {
  mocks.cash.mockResolvedValue(buildOverview({ adjustmentTotal: -50, netChange: 1950 }))
  const view = mountCash(document.body)
  await flushPromises()

  const heroLabels = view.findAll('.hero-metrics span').map((node) => node.text())
  const heroValues = view.findAll('.hero-metrics b').map((node) => node.text())
  expect(heroLabels).toEqual(['生活结余', '投资净划转', '余额净变动'])
  expect(view.get('.cash-hero').text()).not.toContain('统一余额')
  expect(heroValues).toEqual(['+5,600.00', '−3,600.00', '+1,950.00'])

  await view.find('.hero-detail-link').trigger('click')
  await flushPromises()

  const sheetText = document.body.textContent ?? ''
  expect(sheetText).toContain('现金流拆解')
  expect(sheetText).toContain('+8,000.00')
  expect(sheetText).toContain('−2,400.00')
  expect(sheetText).toContain('+400.00')
  expect(sheetText).toContain('−4,000.00')
  expect(sheetText).toContain('余额核对调整')
  expect(sheetText).toContain('−50.00')
})

test('shows cash safety cushion for upcoming SIPs and warns on shortfall while honoring privacy mask', async () => {
  mocks.cash.mockResolvedValue(buildOverview({
    balance: 1500,
    upcomingSip: {
      activePlanCount: 2,
      next7DaysAmount: 1800,
      next7DaysCount: 2,
      monthRemainingAmount: 3600,
      monthRemainingCount: 4
    }
  }))
  const view = mountCash()
  await flushPromises()

  const cushion = view.find('.cash-cushion')
  expect(cushion.exists()).toBe(true)
  expect(cushion.classes()).toContain('is-warning')
  expect(cushion.text()).toContain('近 7 日待扣定投 ¥1,800.00（2 笔），差额 ¥300.00')

  useHomePreferencesStore().amountsMasked = true
  await flushPromises()
  expect(view.find('.cash-cushion').text()).not.toContain('1,800.00')
  expect(view.find('.cash-cushion').text()).not.toContain('300.00')
})

test('keeps the displayed month until the latest request resolves and ignores a slower response', async () => {
  let resolvePrev!: (value: CashOverview) => void
  mocks.cash
    .mockResolvedValueOnce(buildOverview({ netChange: 2000 }))
    .mockImplementationOnce(() => new Promise<CashOverview>((resolve) => { resolvePrev = resolve }))
    .mockResolvedValueOnce(buildOverview({ netChange: 2100 }))

  const view = mountCash()
  await flushPromises()

  const prevBtn = view.get('button[aria-label="上个月"]')
  const nextBtn = view.get('button[aria-label="下个月"]')
  expect(nextBtn.attributes('disabled')).toBeDefined()
  expect(prevBtn.attributes('disabled')).toBeUndefined()

  await prevBtn.trigger('click')
  expect(mocks.cash).toHaveBeenLastCalledWith(previousMonth)
  expect(view.get('.month-nav-label').text()).toBe(formatPeriodLabel(`${currentMonth}-01`, 'month'))
  expect(view.findAll('.hero-metrics b')[2]!.text()).toBe('+2,000.00')
  expect(prevBtn.attributes('disabled')).toBeDefined()
  expect(nextBtn.attributes('disabled')).toBeUndefined()

  await nextBtn.trigger('click')
  await flushPromises()
  expect(mocks.cash).toHaveBeenLastCalledWith(undefined)
  expect(view.findAll('.hero-metrics b')[2]!.text()).toBe('+2,100.00')

  resolvePrev(buildOverview({ from: `${previousMonth}-01`, netChange: 1000 }))
  await flushPromises()
  expect(view.get('.month-nav-label').text()).toBe(formatPeriodLabel(`${currentMonth}-01`, 'month'))
  expect(view.findAll('.hero-metrics b')[2]!.text()).toBe('+2,100.00')
})

test('retries the target month when the response has a different month', async () => {
  const current = buildOverview()
  mocks.cash.mockResolvedValueOnce(current)
    .mockResolvedValueOnce({ ...current, netChange: 5500 })
    .mockResolvedValueOnce(buildOverview({ from: `${previousMonth}-01`, netChange: 1000 }))

  const view = mountCash()
  await flushPromises()
  await view.get('button[aria-label="上个月"]').trigger('click')
  await flushPromises()

  const previousLabel = formatPeriodLabel(`${previousMonth}-01`, 'month')
  expect(view.get('[role="alert"]').text()).toContain(`${previousLabel}加载失败`)
  expect(view.get('.month-nav-label').text()).toBe(formatPeriodLabel(`${currentMonth}-01`, 'month'))
  expect(view.findAll('.hero-metrics b')[2]!.text()).toBe('+2,000.00')

  await view.findAll('button').find((button) => button.text() === '重试该月')!.trigger('click')
  await flushPromises()
  expect(mocks.cash).toHaveBeenLastCalledWith(previousMonth)
  expect(view.get('.month-nav-label').text()).toBe(previousLabel)
  expect(view.findAll('.hero-metrics b')[2]!.text()).toBe('+1,000.00')
})

test('opens navigation to the new business month when the page stays mounted across midnight', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] })
  try {
    vi.setSystemTime(new Date('2026-11-30T15:59:50Z'))
    mocks.cash.mockResolvedValueOnce(buildOverview({ from: '2026-11-01' }))
      .mockResolvedValueOnce(buildOverview({ from: '2026-12-01' }))
    const view = mountCash()
    await flushPromises()
    const next = view.get('button[aria-label="下个月"]')
    expect(next.attributes('disabled')).toBeDefined()

    await vi.advanceTimersByTimeAsync(30_000)
    expect(next.attributes('disabled')).toBeUndefined()
    await next.trigger('click')
    await flushPromises()
    expect(view.get('.month-nav-label').text()).toBe('2026年12月')
  } finally {
    vi.useRealTimers()
  }
})

test('limits month navigation to cash coverage and hides unsupported historical balances', async () => {
  const olderMonth = shiftAnchor(`${previousMonth}-01`, 'month', -1).slice(0, 7)
  mocks.cash.mockResolvedValueOnce(buildOverview({
    ledgerStartDate: `${olderMonth}-01`,
    cashCoverageStartDate: `${previousMonth}-15`
  })).mockResolvedValueOnce(buildOverview({
    from: `${previousMonth}-01`,
    ledgerStartDate: `${olderMonth}-01`,
    cashCoverageStartDate: `${previousMonth}-15`,
    hasOpeningCoverage: false
  }))

  const view = mountCash(document.body)
  await flushPromises()
  await view.get('button[aria-label="上个月"]').trigger('click')
  await flushPromises()
  expect(view.get('button[aria-label="上个月"]').attributes('disabled')).toBeDefined()
  expect(view.get('.hero-meta').text()).toContain('未覆盖')
  expect(view.get('.hero-meta').text()).not.toContain('10,000.00')

  await view.get('.hero-detail-link').trigger('click')
  const lines = new DOMWrapper(document.body).findAll('.detail-lines > div')
  expect(lines[0]!.get('b').text()).toBe('—')
  expect(lines.at(-1)!.get('b').text()).toBe('—')
})

test.each(['openingBalance', 'netChange'] as const)('summarizes legacy activities while missing %s leaves closing balance unknown', async (missingField) => {
  mocks.cash.mockResolvedValue(buildOverview({
    [missingField]: undefined,
    dailyInflow: undefined,
    dailyOutflow: 35,
    dailyNet: undefined,
    assetTransferInflow: undefined,
    assetTransferOutflow: undefined,
    assetTransferNet: undefined,
    inflow: 100,
    outflow: 35,
    activities: [
      { id: 'daily', type: 'daily', title: '收入', amount: 100, note: null, businessDate: today, source: 'manual', assetType: null },
      { id: 'fund', type: 'assetTransfer', title: '基金买入', amount: -35, note: null, businessDate: today, source: null, assetType: 'fund' }
    ]
  }))
  const view = mountCash(document.body)
  await flushPromises()
  const metrics = view.findAll('.hero-metrics b')
  expect(metrics[0]!.text()).toBe('+100.00')
  expect(metrics[1]!.text()).toBe('−35.00')

  await view.get('.hero-detail-link').trigger('click')
  const closing = new DOMWrapper(document.body).findAll('.detail-summary-row').at(-1)!
  expect(closing.get('b').text()).toBe('—')
})

test('distinguishes manual SIPs from the current month automatic forecast', async () => {
  mocks.cash.mockResolvedValue(buildOverview({
    upcomingSip: {
      activePlanCount: 1,
      next7DaysAmount: 0,
      next7DaysCount: 0,
      monthRemainingAmount: 0,
      monthRemainingCount: 0,
      manualActionAmount: 500,
      manualActionCount: 2
    }
  }))
  const view = mountCash()
  await flushPromises()
  expect(view.get('.cash-cushion').text()).toContain('本月暂无待扣定投')
  expect(view.get('.cash-cushion').text()).toContain('另有 2 笔待处理定投')
})

test('masks account balance, difference and submit label in the real reconcile sheet', async () => {
  useHomePreferencesStore().amountsMasked = true
  mocks.cash.mockResolvedValue(buildOverview())
  const view = mountCash(document.body)
  await flushPromises()
  await view.get('.reconcile-link').trigger('click')

  const sheet = new DOMWrapper(document.body).get('.reconcile-fields')
  await sheet.get('input[inputmode="decimal"]').setValue('11000')
  expect(sheet.get('.balance-row b').text()).toBe('¥••••')
  expect(sheet.get('.difference-row b').text()).toBe('••••')
  expect(sheet.get('.primary-button').text()).toBe('按差额调整')
  expect(sheet.find('.reconcile-match').exists()).toBe(false)
})

test('blocks resubmission after a failed conflict refresh and keeps the draft until retry succeeds', async () => {
  mocks.cash.mockResolvedValueOnce(buildOverview())
    .mockRejectedValueOnce(new ApiError(503, '暂时不可用'))
    .mockResolvedValueOnce(buildOverview({ balance: 12500, version: 2 }))
    .mockResolvedValueOnce(buildOverview({ balance: 11000, version: 3 }))
  mocks.reconcile.mockRejectedValueOnce(new ApiError(409, '请重新确认'))
    .mockResolvedValueOnce({ isBalanced: false })
  const view = mountCash(document.body)
  await flushPromises()
  await view.get('.reconcile-link').trigger('click')

  const sheet = new DOMWrapper(document.body).get('.reconcile-fields')
  const actual = sheet.get<HTMLInputElement>('input[inputmode="decimal"]')
  const note = sheet.get<HTMLInputElement>('input[maxlength="100"]')
  await actual.setValue('11000')
  await note.setValue('手工核对')
  const confirm = sheet.get('.primary-button')
  await confirm.trigger('click')
  await flushPromises()

  expect(sheet.get('[role="alert"]').text()).toContain('刷新账面余额失败')
  expect(actual.element.value).toBe('11000')
  expect(note.element.value).toBe('手工核对')
  expect(confirm.attributes('disabled')).toBeDefined()
  await confirm.trigger('click')
  expect(mocks.reconcile).toHaveBeenCalledTimes(1)

  await sheet.get('.secondary-button').trigger('click')
  await flushPromises()
  expect(confirm.attributes('disabled')).toBeUndefined()
  expect(confirm.text()).toBe('按差额调整 −1,500.00')
  expect(actual.element.value).toBe('11000')
  expect(note.element.value).toBe('手工核对')

  await confirm.trigger('click')
  await flushPromises()
  expect(mocks.reconcile.mock.calls[1]![0]).toMatchObject({ expectedVersion: 2, actualBalance: 11000, reason: '手工核对' })
})

test('opens adjustment detail sheet and renders semantic marks per activity type', async () => {
  mocks.cash.mockResolvedValue(buildOverview({
    activities: [
      { id: '1', type: 'daily', title: '工资', note: null, amount: 5000, businessDate: today, source: 'manual', assetType: null },
      { id: '2', type: 'daily', title: '餐饮', note: '午饭', amount: -32, businessDate: today, source: 'manual', assetType: null },
      { id: '3', type: 'assetTransfer', title: '基金买入', note: '纳指', amount: -1000, businessDate: today, source: null, assetType: 'fund' },
      {
        id: '4',
        type: 'adjustment',
        title: '余额调整',
        note: '利息/返现',
        amount: 12.5,
        businessDate: today,
        source: null,
        assetType: null,
        previousBalance: 1000,
        newBalance: 1012.5
      }
    ]
  }))
  const view = mountCash(document.body)
  await flushPromises()

  const filters = view.get('[role="group"][aria-label="现金变动类型"]')
  expect(filters.get('button[aria-pressed="true"]').text()).toBe('全部')
  const marks = view.findAll('.activity-mark')
  expect(marks[0]!.classes()).toContain('mark-income')
  expect(marks[1]!.classes()).toContain('mark-expense')
  expect(marks[2]!.classes()).toContain('mark-transfer')
  expect(marks[3]!.classes()).toContain('mark-adjustment')
  const rows = view.findAll('.activity-row')
  expect(rows[0]!.find('.activity-copy small').exists()).toBe(false)
  expect(rows[0]!.text()).not.toContain('日常收支')
  expect(rows[1]!.get('.activity-copy small').text()).toBe('午饭')

  await view.findAll('.activity-row')[3]!.trigger('click')
  await flushPromises()

  const sheetText = document.body.textContent ?? ''
  expect(sheetText).toContain('余额核对记录')
  expect(sheetText).toContain('¥1,000.00')
  expect(sheetText).toContain('¥1,012.50')
  expect(sheetText).toContain('+12.50')
  expect(sheetText).toContain('利息/返现')
})
