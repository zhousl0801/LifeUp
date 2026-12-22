import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { ApiError } from '../api/client'
import AppMessage from '../components/AppMessage.vue'
import { useMessages } from '../composables/useMessage'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { AutoPlan } from '../types/plan'
import type { ProvidentOverview } from '../types/provident'
import ProvidentView from './ProvidentView.vue'

const api = vi.hoisted(() => ({
  overview: vi.fn(), plans: vi.fn(), save: vi.fn(), pause: vi.fn(), resume: vi.fn(),
  deposit: vi.fn(), withdraw: vi.fn(), opening: vi.fn(), history: vi.fn()
}))
vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  onBeforeRouteLeave: vi.fn(),
  useRoute: () => ({ name: 'provident', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
}))
vi.mock('../utils/format', async (importOriginal) => ({
  ...await importOriginal<typeof import('../utils/format')>(),
  todayInBusinessTimeZone: () => '2026-10-21'
}))
vi.mock('../api/provident', () => ({
  fetchProvidentOverview: api.overview, depositProvident: api.deposit,
  withdrawProvident: api.withdraw, setProvidentOpening: api.opening
}))
vi.mock('../api/plans', () => ({
  fetchPlanOverview: api.plans, savePlan: api.save, pausePlan: api.pause, resumePlan: api.resume
}))
vi.mock('../api/history', () => ({ fetchHistory: api.history }))

const { messages, clear } = useMessages()
const plan = {
  id: 'plan-1', type: 'providentDeposit', name: '月缴', amount: 875.55, dayOfMonth: 15,
  cycle: 'monthly', time: '09:00:00', startDate: '2026-08-01', isActive: false, version: 2
} satisfies Partial<AutoPlan>

function month(key = '2026-10', patch: Partial<ProvidentOverview> = {}): ProvidentOverview {
  return {
    isConfigured: true, balance: 123.45, asOfDate: '2026-10-18', canSetOpeningToday: false,
    periodFrom: `${key}-01`, periodTo: `${key}-28`,
    monthDeposit: 22.11, monthWithdrawal: 2.01, netChange: 20.1,
    yearDeposit: 399.81, yearWithdrawal: 11.01, yearNetChange: 388.8,
    openingBalance: 210.12, closingBalance: 231.23, hasOpeningCoverage: true,
    activities: [{
      id: 'deposit-1', type: 'deposit', businessDate: `${key}-18`, createdAt: `${key}-18T01:00:00Z`,
      amount: 22.11, balanceAfter: 123.45, note: '私人缴存备注'
    }],
    ...patch
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: unknown) => void
  const promise = new Promise<T>((yes, no) => { resolve = yes; reject = no })
  return { promise, resolve, reject }
}

let view: VueWrapper
let toaster: VueWrapper | undefined
let preferences: ReturnType<typeof useHomePreferencesStore>

async function render() {
  const pinia = createPinia()
  preferences = useHomePreferencesStore(pinia)
  preferences.amountsMasked = false
  view = mount(ProvidentView, { attachTo: document.body, global: { plugins: [pinia] } })
  await flushPromises()
}

function drawer(): HTMLElement {
  return document.querySelector<HTMLElement>('.sheet:has(form)')!
}

function inputs(): HTMLInputElement[] {
  return Array.from(drawer().querySelectorAll('input[inputmode="decimal"]'))
}

async function fill(input: HTMLInputElement, value: string) {
  input.value = value
  input.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}

async function submit() {
  drawer().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()
}

async function openRecord() {
  await view.get('.action-primary').trigger('click')
  await flushPromises()
}

beforeEach(() => {
  clear()
  vi.resetAllMocks()
  api.overview.mockImplementation(async (key?: string) => month(key))
  api.plans.mockResolvedValue({ plans: [] })
  api.deposit.mockResolvedValue({ balance: 325.45 })
  api.withdraw.mockResolvedValue({ balance: 250.45 })
  api.opening.mockResolvedValue({ balance: 230 })
  api.history.mockResolvedValue({ facts: [] })
})
afterEach(() => {
  view?.unmount()
  toaster?.unmount()
  toaster = undefined
  clear()
})

test('ignores stale month successes and failures, and retries the latest selection', async () => {
  const september = deferred<ProvidentOverview>()
  const august = deferred<ProvidentOverview>()
  const july = deferred<ProvidentOverview>()
  api.overview.mockResolvedValueOnce(month())
    .mockReturnValueOnce(september.promise).mockReturnValueOnce(august.promise).mockReturnValueOnce(july.promise)
  await render()

  const previous = () => view.get('[aria-label="上月"]')
  await previous().trigger('click')
  await previous().trigger('click')
  await previous().trigger('click')
  july.reject(new Error('latest failure'))
  await flushPromises()
  expect(view.get('.month-error').text()).toContain('重试')
  await view.get('.month-error button').trigger('click')
  await flushPromises()
  expect(api.overview).toHaveBeenLastCalledWith('2026-07', { fresh: true })

  september.resolve(month('2026-09'))
  august.reject(new Error('stale failure'))
  await flushPromises()
  expect(view.get('.section-head .meta').text()).toBe('2026年7月')
  expect(view.find('.month-error').exists()).toBe(false)
})

test('keeps successful deposits and retries an uncertain withdrawal with the original payload after closing', async () => {
  api.withdraw.mockRejectedValueOnce(new ApiError(0, '请求超时'))
  await render()
  await openRecord()
  await fill(inputs()[0]!, '202')
  await fill(inputs()[1]!, '75')
  await submit()

  expect(api.deposit).toHaveBeenCalledTimes(1)
  expect(inputs().every((input) => input.disabled)).toBe(true)
  expect(api.overview).toHaveBeenLastCalledWith(undefined, { fresh: true })
  drawer().querySelector<HTMLButtonElement>('button.secondary-button')!.click()
  await flushPromises()
  expect(document.querySelector('.confirm-message')?.textContent).toContain('缴存已记录')
  expect(document.querySelector('.confirm-message')?.textContent).toContain('提取结果待确认')
  document.querySelector<HTMLButtonElement>('.confirm-button')!.click()
  await flushPromises()
  await openRecord()
  await submit()

  expect(api.withdraw).toHaveBeenCalledTimes(2)
  expect(api.withdraw.mock.calls[1]).toEqual(api.withdraw.mock.calls[0])
  expect(api.deposit).toHaveBeenCalledTimes(1)
  expect(messages.value.at(-1)?.text).toBe('公积金设置已保存')
})

function clickInDrawer(selector: string) {
  drawer().querySelector<HTMLButtonElement>(selector)!.click()
  return flushPromises()
}

test('shows a historical opening gap and records the withdrawal against the current balance and date', async () => {
  api.overview.mockImplementation(async (key?: string) => key
    ? month(key, { hasOpeningCoverage: false, openingBalance: 0, closingBalance: 17.42 })
    : month())
  await render()
  await view.get('[aria-label="上月"]').trigger('click')
  await flushPromises()

  expect(view.get('.hero-metrics').text()).toContain('9月提取')
  expect(view.get('.month-summary').text()).toContain('该月月初前尚无余额依据')
  expect(view.findAll('.month-summary dd').map((item) => item.text())).toEqual(['—', '¥17.42'])
  await openRecord()
  expect(drawer().querySelector('.summary-line')?.textContent).toContain('123.45')
  expect(drawer().textContent).toContain('2026年10月21日')
  await fill(inputs()[1]!, '110')
  await submit()
  expect(api.withdraw).toHaveBeenCalledWith(expect.objectContaining({ businessDate: '2026-10-21', amount: 110 }))
  expect(api.overview).toHaveBeenLastCalledWith('2026-09', { fresh: true })
  await view.get('.month-controls button:last-child').trigger('click')
  await flushPromises()
  expect(view.get('.hero-metrics').text()).toContain('本月提取')
})

test('a successful plan edit feeds its new version to resume, and a timeout preserves that version and ID', async () => {
  api.plans.mockResolvedValue({ plans: [plan] })
  api.save.mockResolvedValue({ version: 3 })
  api.resume.mockRejectedValueOnce(new ApiError(503, '服务暂不可用')).mockResolvedValue({})
  await render()
  await openRecord()
  await clickInDrawer('.monthly-toggle input')
  await fill(inputs()[2]!, '900')
  await submit()

  expect(api.save).toHaveBeenCalledWith(expect.objectContaining({ id: plan.id, expectedVersion: 2, amount: 900 }))
  expect(api.resume).toHaveBeenCalledWith(plan.id, expect.any(String), 3)
  expect(inputs()[2]!.disabled).toBe(true)
  expect(drawer().textContent).toContain('恢复每月缴存结果待确认')
  await submit()
  expect(api.save).toHaveBeenCalledTimes(1)
  expect(api.resume.mock.calls[1]).toEqual(api.resume.mock.calls[0])
})

test('a version conflict after editing the plan refreshes the latest plan and requires another confirmation', async () => {
  api.plans.mockResolvedValueOnce({ plans: [plan] }).mockResolvedValue({
    plans: [{ ...plan, amount: 955, version: 4 }]
  })
  api.save.mockResolvedValue({ version: 3 })
  api.resume.mockRejectedValueOnce(new ApiError(409, '计划已变化，请刷新后再操作。')).mockResolvedValue({})
  await render()
  await openRecord()
  await clickInDrawer('.monthly-toggle input')
  await fill(inputs()[2]!, '900')
  await submit()

  expect(api.resume).toHaveBeenCalledTimes(1)
  expect(api.resume.mock.calls[0]?.[2]).toBe(3)
  expect(api.plans).toHaveBeenLastCalledWith({ fresh: true })
  expect(drawer().textContent).toContain('请核对最新计划后重新确认')
  expect(inputs()[2]!.value).toBe('955')
  await submit()

  expect(api.save).toHaveBeenCalledTimes(1)
  expect(api.resume.mock.calls[1]?.[1]).not.toBe(api.resume.mock.calls[0]?.[1])
  expect(api.resume.mock.calls[1]?.[2]).toBe(4)
})

test('reconfirming a stale resume-only action leaves externally edited plan terms intact', async () => {
  api.plans.mockResolvedValueOnce({ plans: [plan] }).mockResolvedValue({
    plans: [{ ...plan, amount: 998, dayOfMonth: 19, version: 4 }]
  })
  api.resume.mockRejectedValueOnce(new ApiError(409, '计划已变化，请刷新后再操作。')).mockResolvedValue({})
  await render()
  await openRecord()
  await clickInDrawer('.monthly-toggle input')
  await submit()

  expect(inputs()[2]!.value).toBe('998')
  await submit()
  expect(api.save).not.toHaveBeenCalled()
  expect(api.resume).toHaveBeenLastCalledWith(plan.id, expect.any(String), 4)
})

test('a definite rejection permits correcting only the unfinished steps with a new request ID', async () => {
  api.overview.mockResolvedValueOnce(month()).mockResolvedValue(month('2026-10', { balance: 325.45 }))
  api.withdraw.mockRejectedValueOnce(new ApiError(400, '现金核对差额不足'))
  await render()
  await openRecord()
  await fill(inputs()[0]!, '202')
  await fill(inputs()[1]!, '75')
  await submit()

  expect(inputs()[0]!.disabled).toBe(true)
  expect(inputs()[1]!.disabled).toBe(false)
  expect(drawer().textContent).toContain('现金核对差额不足')
  await fill(inputs()[1]!, '65')
  await submit()

  expect(api.deposit).toHaveBeenCalledTimes(1)
  expect(api.withdraw.mock.calls[1]?.[0]).toMatchObject({ amount: 65 })
  expect(api.withdraw.mock.calls[1]?.[0].requestId).not.toBe(api.withdraw.mock.calls[0]?.[0].requestId)
})

test.each(['该请求标识已用于其他内容', '该历史请求已入账'])('locks a rejected request with an existing receipt (%s)', async (reason) => {
  api.deposit.mockRejectedValue(new ApiError(409, reason))
  await render()
  await openRecord()
  await fill(inputs()[0]!, '20')
  await submit()

  expect(drawer().textContent).toContain('请核对原记录')
  expect(inputs()[0]!.disabled).toBe(true)
  await submit()
  expect(api.deposit).toHaveBeenCalledTimes(1)
})

test('retries an uncertain opening with its original ID after refresh removes the opening action', async () => {
  api.overview.mockResolvedValueOnce(month('2026-10', { isConfigured: false, canSetOpeningToday: true }))
    .mockResolvedValue(month('2026-10', { balance: 230, hasOpening: true, canSetOpeningToday: false }))
  api.opening.mockRejectedValueOnce(new ApiError(408, '请求超时'))
  await render()
  await view.get('.action-secondary').trigger('click')
  await fill(inputs()[0]!, '230')
  await submit()
  expect(inputs()[0]!.disabled).toBe(true)
  expect(view.text()).not.toContain('录入余额')
  await clickInDrawer('.form-actions .secondary-button')
  document.querySelector<HTMLButtonElement>('.confirm-button')!.click()
  await flushPromises()
  await view.get('.action-secondary').trigger('click')
  await submit()

  expect(api.opening).toHaveBeenCalledTimes(2)
  expect(api.opening.mock.calls[1]).toEqual(api.opening.mock.calls[0])
})

test('a late active plan or a failed read never pauses it during a record-only submit', async () => {
  const latePlan = deferred<unknown>()
  api.plans.mockReturnValueOnce(latePlan.promise).mockRejectedValue(new Error('计划读取失败'))
  await render()
  expect(view.get('.hero-foot').text()).toContain('读取中')
  await openRecord()
  expect(drawer().querySelector<HTMLInputElement>('.monthly-toggle input')!.disabled).toBe(true)
  await fill(inputs()[0]!, '30')

  latePlan.resolve({ plans: [{ ...plan, isActive: true }] })
  await flushPromises()
  expect(drawer().querySelector<HTMLInputElement>('.monthly-toggle input')!.checked).toBe(true)
  await submit()
  expect(api.deposit).toHaveBeenCalledOnce()
  expect(api.pause).not.toHaveBeenCalled()
  expect(api.save).not.toHaveBeenCalled()
  expect(view.get('.hero-foot').text()).toContain('每月自动缴存状态读取失败')

  api.plans.mockResolvedValue({ plans: [{ ...plan, isActive: true }] })
  await view.get('.hero-foot button:last-child').trigger('click')
  await flushPromises()
  expect(view.get('.hero-foot').text()).toContain('每月 15 日自动缴存')
})

const anchor = {
  id: 'cash-anchor', source: 'adjustment', date: '2026-10-21', isReversed: false,
  recordedDifference: 90.27, note: '私人现金备注'
}

async function chooseAnchor() {
  await clickInDrawer('.cash-adjustment-link button')
  const select = drawer().querySelector<HTMLSelectElement>('.cash-adjustment-link select')!
  select.selectedIndex = 1
  select.dispatchEvent(new Event('change', { bubbles: true }))
  await flushPromises()
}

test('privacy immediately masks history, plan fields, selected anchor and the current error toast', async () => {
  api.plans.mockResolvedValue({ plans: [{ ...plan, isActive: true }] })
  api.history.mockResolvedValue({ facts: [anchor] })
  api.withdraw.mockRejectedValueOnce(new ApiError(400, '原差额 90.27，私人现金备注'))
  toaster = mount(AppMessage, { attachTo: document.body })
  await render()
  await view.get('[aria-label="上月"]').trigger('click')
  await flushPromises()
  await openRecord()
  await fill(inputs()[1]!, '50')
  await chooseAnchor()
  await submit()

  expect(view.get('.hero-foot').text()).toContain('875.55')
  expect(view.get('.year-summary').text()).toContain('399.81')
  expect(view.get('.month-summary').text()).toContain('210.12')
  expect(view.get('.activity-row').text()).toContain('私人缴存备注')
  expect(drawer().querySelector('.summary-line')?.textContent).toContain('123.45')
  expect(drawer().querySelector('.monthly-setting')?.textContent).toContain('875.55')
  expect(inputs()[2]!.value).toBe('875.55')
  expect(drawer().querySelector('.cash-adjustment-link select')?.textContent).toContain('私人现金备注')
  expect(messages.value.at(-1)?.text).toContain('90.27')
  expect(document.querySelector('[data-sonner-toast]')?.textContent).toContain('90.27')

  await clickInDrawer('.drawer-privacy')
  expect(preferences.amountsMasked).toBe(true)

  const visible = view.text() + drawer().textContent
  for (const secret of ['123.45', '875.55', '399.81', '388.80', '210.12', '231.23', '22.11', '90.27', '私人缴存备注', '私人现金备注']) {
    expect(visible).not.toContain(secret)
  }
  expect(view.find('.amount-gain, .amount-loss').exists()).toBe(false)
  expect(drawer().querySelector('.cash-adjustment-link select')?.textContent).toContain('2026-10-21 · 现金增加')
  expect(drawer().querySelector<HTMLSelectElement>('.cash-adjustment-link select')!.selectedIndex).toBe(1)
  expect(inputs()[2]!.value).toBe('')
  expect(inputs()[2]!.placeholder).toBe('••••')
  expect(drawer().querySelector('.full-withdrawal')).toBeNull()
  expect(messages.value.at(-1)?.text).toBe('公积金操作未完成，请查看表单提示。')
  expect(document.querySelector('[data-sonner-toast]')?.textContent).toContain('公积金操作未完成，请查看表单提示。')

  await clickInDrawer('.drawer-privacy')
  expect(preferences.amountsMasked).toBe(false)
  expect(inputs()[2]!.value).toBe('875.55')
  expect(messages.value.at(-1)?.text).toContain('90.27')
})

test('checks withdrawal by cents, preserves the anchor on full withdrawal, and clears it after a zero draft', async () => {
  api.overview.mockResolvedValue(month('2026-10', { balance: 0.1 }))
  api.history.mockResolvedValue({ facts: [{ ...anchor, recordedDifference: 0.05 }] })
  await render()
  await openRecord()
  await fill(inputs()[0]!, '0.20')
  await fill(inputs()[1]!, '0.31')
  expect(drawer().textContent).toContain('提取金额超过可用公积金余额')
  await submit()
  expect(api.withdraw).not.toHaveBeenCalled()

  await fill(inputs()[1]!, '0.05')
  await chooseAnchor()
  await clickInDrawer('.full-withdrawal')
  expect(inputs()[1]!.value).toBe('0.1')
  expect(drawer().querySelector<HTMLSelectElement>('.cash-adjustment-link select')!.selectedIndex).toBe(1)
  expect(drawer().textContent).toContain('金额超过所选记录的原差额')
  await fill(inputs()[1]!, '0')
  await fill(inputs()[1]!, '0.30')
  expect(drawer().textContent).not.toContain('提取金额超过可用公积金余额')
  await submit()
  expect(api.withdraw).toHaveBeenCalledWith(expect.objectContaining({ amount: 0.3, relatedCashAdjustmentId: null }))
})

test('uses explicit opening eligibility and filters by the original activity type', async () => {
  api.overview.mockResolvedValue(month('2026-10', { isConfigured: false, canSetOpeningToday: false }))
  await render()
  expect(view.text()).not.toContain('录入余额')
  expect(view.get('.activity-row').text()).toContain('2026年10月18日')
  const filters = view.get('[role="group"][aria-label="筛选变动类型"]')
  expect(filters.get('button[aria-pressed="true"]').text()).toBe('全部')
  const withdraw = filters.findAll('button')[2]!
  await withdraw.trigger('click')
  expect(withdraw.attributes('aria-pressed')).toBe('true')
  expect(view.text()).toContain('本月暂无此类变动')
  await filters.findAll('button')[1]!.trigger('click')
  expect(view.findAll('.activity-row')).toHaveLength(1)
})

test('shows neither boundary balance for a month entirely before the first fact', async () => {
  api.overview.mockImplementation(async (key?: string) => month(key, {
    coverageStartDate: '2026-10-18', hasOpeningCoverage: false, openingBalance: 0, closingBalance: 0
  }))
  await render()
  await view.get('[aria-label="上月"]').trigger('click')
  await flushPromises()
  expect(view.findAll('.month-summary dd').map((item) => item.text())).toEqual(['—', '—'])
})

test('a plan read failure allows a record and masks anchor loading errors', async () => {
  api.plans.mockRejectedValue(new Error('读取失败'))
  api.history.mockRejectedValue(new ApiError(500, '差额 90.27 及私人现金备注'))
  await render()
  await openRecord()
  await fill(inputs()[1]!, '20')
  await clickInDrawer('.cash-adjustment-link button')
  expect(drawer().querySelector('.cash-adjustment-link')?.textContent).toContain('90.27')

  await clickInDrawer('.drawer-privacy')
  expect(drawer().querySelector('.cash-adjustment-link')?.textContent).toContain('核对记录加载失败')
  expect(drawer().querySelector('.cash-adjustment-link')?.textContent).not.toContain('私人现金备注')
  await submit()
  expect(api.withdraw).toHaveBeenCalledOnce()
  expect(api.pause).not.toHaveBeenCalled()
  expect(api.save).not.toHaveBeenCalled()
})

test('uses simplified deposit and withdrawal copy, removes opening hint and hero tag, and keeps real notes and balances', async () => {
  api.overview.mockResolvedValue(month('2026-10', {
    hasOpening: true,
    activities: [
      { id: 'd-real', type: 'deposit', businessDate: '2026-10-18', createdAt: '2026-10-18T01:00:00Z', amount: 22.11, balanceAfter: 123.45, note: '私人缴存备注' },
      { id: 'd-empty', type: 'deposit', businessDate: '2026-10-17', createdAt: '2026-10-17T01:00:00Z', amount: 10, balanceAfter: 101.34, note: null },
      { id: 'w-empty', type: 'withdrawal', businessDate: '2026-10-16', createdAt: '2026-10-16T01:00:00Z', amount: 5, balanceAfter: 91.34, note: null }
    ]
  }))
  await render()
  expect(view.get('.provident-hero .hero-label').text()).not.toContain('个人＋单位')
  expect(view.text()).not.toContain('已录入起始余额')
  expect(view.find('.activity-mark').exists()).toBe(false)

  const rows = view.findAll('.activity-row')
  expect(rows.map((row) => row.get('strong').text())).toEqual(['缴存', '缴存', '提取'])
  expect(rows[0]!.get('small').text()).toBe('2026年10月18日 · 私人缴存备注 · 余额 123.45')
  expect(rows[1]!.get('small').text()).toBe('2026年10月17日 · 余额 101.34')
  expect(rows[1]!.text()).not.toContain('个人＋单位合计')
  expect(rows[2]!.get('small').text()).toBe('2026年10月16日 · 公积金转入现金 · 余额 91.34')
})

test('a malformed write response remains uncertain and is retried without changing the captured request', async () => {
  api.deposit.mockResolvedValueOnce({})
  await render()
  await openRecord()
  await fill(inputs()[0]!, '50')
  await submit()

  expect(drawer().textContent).toContain('缴存结果待确认')
  expect(inputs()[0]!.disabled).toBe(true)
  await submit()
  expect(api.deposit.mock.calls[1]).toEqual(api.deposit.mock.calls[0])
})
