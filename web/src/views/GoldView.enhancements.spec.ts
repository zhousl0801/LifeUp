import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { clearReadCache } from '../api/client'
import AppMessage from '../components/AppMessage.vue'
import { useMessages } from '../composables/useMessage'
import { useHomePreferencesStore } from '../stores/homePreferences'
import type { GoldActivity, GoldActivityType, GoldOverview } from '../types/gold'
import { todayInBusinessTimeZone } from '../utils/format'
import GoldView from './GoldView.vue'

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a><slot /></a>' },
  onBeforeRouteLeave: vi.fn(),
  useRoute: () => ({ name: 'gold', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
}))

const today = todayInBusinessTimeZone()
const root = '/api/ledger/gold'
const pending = { transactionId: 'pending-1', grams: 1.2345, amount: 898.76, businessDate: today, note: '原备注 898.76' }

function activity(type: GoldActivityType): GoldActivity {
  return {
    id: type, type, grams: 1.2345, quote: 678.91, amount: 898.76,
    cashEffect: type === 'buy' ? -898.76 : 898.76,
    businessDate: today, createdAt: new Date().toISOString(), note: null
  }
}

function overview(changes: Partial<GoldOverview> = {}): GoldOverview {
  return {
    historyConfirmed: true, hasEffectiveQuote: true, version: 1, isConfigured: true,
    grams: 30, cost: 25600, quote: 900, quoteDate: today, value: 27000,
    averageCost: 853.33, holdingProfit: 1400, realizedProfit: 0, cashBalance: 10000,
    activities: [], pendingArrivalAmount: 0, pendingArrivals: [],
    lastQuoteAttemptAt: null, lastQuoteSource: null, quoteSource: 'sge_delayed', lastQuoteError: null,
    ...changes
  }
}

function json(data: unknown, status = 200): Response {
  return new Response(JSON.stringify(data), { status, headers: { 'content-type': 'application/json' } })
}

function failure(status: number, detail: string): Response {
  return json({ detail }, status)
}

let snapshot: GoldOverview
let readOverview: (options: RequestInit) => Response | Promise<Response>
let refresh: () => Response | Promise<Response>
let save: (options: RequestInit) => Response | Promise<Response>
let writes: { path: string; body: Record<string, unknown> }[]
let reads: RequestInit[]
let wrappers: VueWrapper[]
let pinia: ReturnType<typeof createPinia>
const { messages, clear } = useMessages()

beforeEach(() => {
  clear()
  clearReadCache()
  pinia = createPinia()
  setActivePinia(pinia)
  useHomePreferencesStore().amountsMasked = false
  wrappers = []
  snapshot = overview()
  readOverview = () => json(snapshot)
  refresh = () => json({ updated: false })
  save = () => json({ activity: activity('sell') })
  writes = []
  reads = []
  vi.stubGlobal('fetch', (url: string, options: RequestInit) => {
    const path = new URL(url, 'http://localhost').pathname
    if (path === root) {
      reads.push(options)
      return Promise.resolve(readOverview(options))
    }
    if (path === root + '/quote/refresh') return Promise.resolve(refresh())
    if (path.startsWith(root + '/')) {
      writes.push({ path, body: JSON.parse(String(options.body)) })
      return Promise.resolve(save(options))
    }
    return Promise.resolve(json({ to: today, dayBreakdown: null }))
  })
})

afterEach(() => {
  wrappers.forEach(wrapper => wrapper.unmount())
  clear()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  document.body.innerHTML = ''
})

async function openPage() {
  const view = mount(GoldView, { attachTo: document.body, global: { plugins: [pinia], stubs: { RouterLink: true } } })
  wrappers.push(view)
  await flushPromises()
  return view
}

function sheet(): HTMLElement {
  return document.querySelector<HTMLElement>('.sheet[role="dialog"]')!
}

function button(container: ParentNode, label: string): HTMLButtonElement {
  const result = [...container.querySelectorAll('button')].find(node => node.textContent?.trim() === label)
  expect(result, label).toBeDefined()
  return result!
}

async function click(container: ParentNode, label: string) {
  const target = button(container, label)
  target.focus()
  target.click()
  await flushPromises()
}

function inputs() {
  return [...sheet().querySelectorAll<HTMLInputElement>('form input')]
}

async function fill(index: number, value: string) {
  const input = inputs()[index]!
  input.value = value
  input.dispatchEvent(new Event('input', { bubbles: true }))
  await nextTick()
}

async function submit() {
  sheet().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await flushPromises()
}

async function syncQuote(view: VueWrapper) {
  await view.get('button[aria-label="同步行情"]').trigger('click')
  await flushPromises()
}

async function mask(value = true) {
  useHomePreferencesStore().amountsMasked = value
  await nextTick()
}

test('核对版本绑定打开时的快照，409 绕过缓存，保留手填值并显式确认', async () => {
  let finishRefresh!: (response: Response) => void
  refresh = () => new Promise(resolve => { finishRefresh = resolve })
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  await fill(0, '31')
  snapshot = overview({ version: 2, grams: 32, cost: 28800 })
  finishRefresh(json({ updated: true }))
  await flushPromises()

  let conflict = true
  save = () => {
    if (!conflict) return json({ activity: activity('correction') })
    conflict = false
    snapshot = overview({ version: 3, grams: 40, cost: 36400 })
    return failure(409, '持仓已变化，请刷新后重新核对。')
  }
  await submit()
  expect(writes[0]?.body).toMatchObject({ expectedVersion: 1, grams: 31 })
  expect(reads.at(-1)?.cache).toBe('no-store')
  expect(inputs().map(input => input.value).slice(0, 2)).toEqual(['31', '910'])
  expect(button(sheet(), '保存').disabled).toBe(true)
  await submit()
  expect(writes).toHaveLength(1)
  await click(sheet(), '已重新核对')
  await submit()
  expect(writes[1]?.body).toMatchObject({ expectedVersion: 3, grams: 31, cost: 28210 })
  expect(writes[1]?.body.requestId).not.toBe(writes[0]?.body.requestId)
})

test('核对冲突后的刷新失败时锁住保存，重新加载成功后仍需确认', async () => {
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  save = () => failure(409, '持仓已变化，请刷新后重新核对。')
  readOverview = () => failure(503, '离线')
  await submit()
  expect(button(sheet(), '保存').disabled).toBe(true)
  await submit()
  expect(writes).toHaveLength(1)
  snapshot = overview({ version: 4, grams: 32, cost: 28800 })
  readOverview = () => json(snapshot)
  await click(sheet(), '重新加载')
  expect(reads.at(-1)?.cache).toBe('no-store')
  expect(inputs()[0]?.value).toBe('32')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await click(sheet(), '已重新核对')
  expect(button(sheet(), '保存').disabled).toBe(false)
})

test.each([
  ['买入', '/buys', 408],
  ['卖出', '/sells', 503],
  ['录入 / 核对', '/holding', 0],
  ['登记到账', '/sells/pending-1/arrival', 500]
] as const)('%s 结果未知后原样重试，跳过新快照校验', async (label, suffix, status) => {
  snapshot = overview({ pendingArrivalAmount: pending.amount, pendingArrivals: [pending] })
  const view = await openPage()
  await click(view.element, label)
  if (label === '买入') {
    await fill(0, '1.2345')
    await fill(1, '800')
  }
  if (label === '卖出') await fill(0, '1.2345')
  save = () => {
    if (status === 0) return Promise.reject(new TypeError('网络断开'))
    return failure(status, '结果未知')
  }
  await submit()
  expect(writes[0]?.path).toBe(root + suffix)
  expect(writes[0]?.body.requestId).toBeTruthy()
  expect(inputs().every(input => input.matches(':disabled'))).toBe(true)
  expect(button(sheet(), '重试保存').disabled).toBe(false)
  snapshot = overview({ version: 8, grams: 0, quote: 999, cashBalance: 0, pendingArrivals: [] })
  await syncQuote(view)
  save = () => json({ activity: activity('sell') })
  await submit()
  expect(writes).toEqual([writes[0], writes[0]])
})

test('并发提交只发送一次，请求标识冲突锁住重试', async () => {
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  let complete!: (response: Response) => void
  save = () => new Promise(resolve => { complete = resolve })
  const first = submit()
  await submit()
  expect(writes).toHaveLength(1)
  complete(failure(503, '结果未知'))
  await first
  await vi.waitFor(() => expect(button(sheet(), '重试保存').disabled).toBe(false))
  save = () => failure(409, '该请求标识已用于其他内容，请核对原记录后重新操作。')
  await submit()
  expect(writes).toEqual([writes[0], writes[0]])
  expect(sheet().textContent).toContain('核对原记录')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await submit()
  expect(writes).toHaveLength(2)
})

test('动态切换脱敏时连已经显示的 Toast 一起撤下敏感内容', async () => {
  const toaster = mount(AppMessage, { attachTo: document.body, global: { plugins: [pinia] } })
  wrappers.push(toaster)
  const view = await openPage()
  await click(view.element, '卖出')
  await fill(0, '1.2345')
  await submit()
  expect(messages.value.at(-1)?.text).toBe('已卖出 1.2345 克')
  expect(toaster.text()).toContain('已卖出 1.2345 克')
  await mask()
  expect(toaster.text()).not.toContain('1.2345')
  expect(messages.value.map(message => message.text).join('')).not.toContain('1.2345')
  await mask(false)
  expect(toaster.text()).not.toContain('1.2345')
})

test.each(['sge_delayed', 'icbc', 'eastmoney_sge', 'manual', 'buy', undefined])(
  '报价来源 %s 的隐私边界覆盖首页、详情、活动和卖出预填',
  async source => {
    snapshot = overview({
      quoteSource: source, lastQuoteSource: 'icbc', quote: 917.26, pendingArrivalAmount: pending.amount, pendingArrivals: [pending],
      activities: [activity('quote'), activity('buy'), activity('sellPending')]
    })
    const view = await openPage()
    await view.get('.position-row').trigger('click')
    await flushPromises()
    const publicQuote = ['sge_delayed', 'icbc', 'eastmoney_sge'].includes(source ?? '')
    expect(sheet().textContent).toContain('917.26')
    await mask()
    expect(view.get('.hero-meta').text().includes('917.26')).toBe(publicQuote)
    expect(view.get('.position-row').text().includes('917.26')).toBe(publicQuote)
    expect(sheet().textContent!.includes('917.26')).toBe(publicQuote)
    for (const node of [view.element, sheet()]) {
      expect(node.textContent).not.toMatch(/898\.76|1\.2345|678\.91|853\.33|25,600\.00|27,000\.00|1,400\.00|5\.47%|10,000\.00/)
      for (const meta of node.querySelectorAll('.activity-meta')) expect(meta.textContent).toBe('••••')
    }
    await click(sheet(), '卖出')
    expect(inputs()[1]?.value).toBe(publicQuote ? '917.26' : '')
    expect(inputs()[0]?.placeholder).toBe('输入卖出克数')
    expect(sheet().textContent).not.toContain('1/4')
    if (!publicQuote) {
      await mask(false)
      expect(inputs()[1]?.value).toBe('917.26')
    }
  }
)

test('核对和到账的预填随隐私切换隐藏，脱敏等额核销可直接保存', async () => {
  snapshot = overview({ pendingArrivalAmount: pending.amount, pendingArrivals: [pending] })
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  expect(inputs().slice(0, 2).map(input => input.value)).toEqual(['30', '853.3333'])
  await mask()
  expect(inputs().slice(0, 2).map(input => input.value)).toEqual(['', ''])
  expect(sheet().innerHTML).not.toContain('853.3333')
  expect(sheet().textContent).not.toContain('25,600.00')
  await mask(false)
  expect(inputs()[1]?.value).toBe('853.3333')
  await click(sheet(), '取消')
  await click(view.element, '登记到账')
  expect(inputs().map(input => input.value)).toEqual(['898.76', pending.note])
  await mask()
  expect(inputs().map(input => input.value)).toEqual(['', ''])
  expect(inputs()[0]?.readOnly).toBe(true)
  expect(sheet().innerHTML).not.toContain('898.76')
  await submit()
  expect(writes[0]?.body).toMatchObject({ amount: pending.amount, note: pending.note })
})

test('刷新后待到账金额有变化时要求重新确认遮挡金额', async () => {
  snapshot = overview({ pendingArrivalAmount: pending.amount, pendingArrivals: [pending] })
  const view = await openPage()
  await mask()
  await click(view.element, '登记到账')
  snapshot = overview({ pendingArrivalAmount: 901.23, pendingArrivals: [{ ...pending, amount: 901.23 }] })
  await syncQuote(view)
  expect(button(sheet(), '保存').disabled).toBe(true)
  await submit()
  expect(writes).toHaveLength(0)
  expect(sheet().innerHTML).not.toContain('901.23')
  await click(sheet(), '确认最新待到账金额')
  await submit()
  expect(writes[0]?.body.amount).toBe(901.23)
})

test('总资产计入待到账，持仓市值扣除待到账并展示每克价差', async () => {
  snapshot = overview({ value: 27898.76, pendingArrivalAmount: pending.amount })
  const view = await openPage()
  expect(view.get('.hero-balance').text()).toContain('27,898.76')
  expect(view.get('.gold-hero').text()).not.toContain('积存金 · 人民币')
  expect(view.get('.hero-foot').text()).not.toContain('30.0000 克')
  expect(view.get('.market-group .section-head').text()).not.toContain('30.0000 克')
  expect(view.get('.position-row').text()).toContain('30.0000 克')
  expect(view.get('.position-row').text()).toContain('27,000.00')
  expect(view.get('.position-row').text()).toContain('每克 +46.67 元')
  await view.get('.position-row').trigger('click')
  await flushPromises()
  expect(sheet().textContent).toContain('市值¥27,000.00')
  expect(sheet().textContent).toContain('卖出待到账¥898.76')
  expect(sheet().textContent).toContain('每克 +46.67 元')
})

test('部分卖出半分中点取偶数，全卖沿用原始成本', async () => {
  snapshot = overview({ grams: 2, cost: 2.01, quote: 2, value: 4 })
  const view = await openPage()
  await click(view.element, '卖出')
  await click(sheet(), '1/2')
  expect(inputs()[0]?.value).toBe('1')
  expect(sheet().textContent).toContain('预计收益 +1.00')
  await click(sheet(), '全部')
  expect(inputs()[0]?.value).toBe('2')
  expect(sheet().textContent).toContain('预计收益 +1.99')
  await fill(0, '2.0001')
  expect(button(sheet(), '保存').disabled).toBe(true)
  expect(sheet().textContent).toContain('最多 2.0000 克')
  await mask()
  expect(sheet().textContent).toContain('卖出克数超过当前可卖持仓')
  expect(sheet().innerHTML).not.toContain('2.0000')
})

test('最小持仓允许全卖，拦截舍入为零的到账额并恢复一级买入焦点', async () => {
  snapshot = overview({ grams: 0.0001, quote: 1, cost: 0.01 })
  const view = await openPage()
  await click(view.element, '卖出')
  expect(button(sheet(), '1/4').disabled).toBe(true)
  expect(button(sheet(), '1/2').disabled).toBe(true)
  expect(button(sheet(), '全部').disabled).toBe(false)
  await click(sheet(), '全部')
  expect(inputs()[0]?.value).toBe('0.0001')
  expect(button(sheet(), '保存').disabled).toBe(true)
  expect(sheet().textContent).toContain('预计到账 ¥0.00')
  await fill(1, '100')
  expect(button(sheet(), '保存').disabled).toBe(false)
  save = () => {
    snapshot = overview({ grams: 0, cost: 0, realizedProfit: 1784.25, activities: [activity('sell')] })
    return json({ activity: activity('sell') })
  }
  await submit()
  expect(view.get('.gold-actions').text()).not.toContain('卖出')
  expect(document.activeElement).toBe(button(view.get('.gold-actions').element, '买入'))
  const closed = view.get('details')
  await mask()
  expect(closed.text()).toContain('已清仓')
  expect(closed.text()).not.toContain('1,784.25')
  expect(closed.find('.position-side b').classes()).toEqual([])
})

test('核对沿用原成本，数值相同的输入格式不引起成本漂移', async () => {
  snapshot = overview({ grams: 300, cost: 256000.01 })
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  expect(inputs()[1]?.value).toBe('853.3334')
  await fill(0, '300.0000')
  expect(sheet().textContent).toContain('持仓成本合计 ¥256,000.01')
  await submit()
  expect(writes[0]?.body.cost).toBe(256000.01)
})

test('无行情首买校验克数和金额上限以及回退报价的舍入边界', async () => {
  snapshot = overview({ isConfigured: false, hasEffectiveQuote: false, grams: 0, quote: 0, quoteDate: null, cashBalance: 1e9 })
  const view = await openPage()
  await click(view.element, '买入第一笔积存金')
  expect(inputs()).toHaveLength(3)
  await fill(0, '1000001')
  await fill(1, '0.01')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(0, '1000000')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(0, '0.0001')
  await fill(1, '100000.01')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(0, '2')
  await fill(1, '1000000000.01')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(0, '3')
  await fill(1, '2000')
  expect(sheet().textContent).toContain('折合单价')
  expect(button(sheet(), '保存').disabled).toBe(false)
  await submit()
  expect(writes[0]?.body).toMatchObject({ grams: 3, amount: 2000, quote: 666.6667, quoteDate: today })
})

test('零克零报价显示暂无持仓，按类型筛选包含历史卖出和行情', async () => {
  snapshot = overview({ grams: 0, quote: 0, activities: [activity('quote')] })
  const view = await openPage()
  expect(view.get('.hero-meta').text()).toBe('行情待补')
  expect(view.text()).toContain('暂无持仓')
  expect(view.find('details').exists()).toBe(false)
  const filter = view.get('[role="group"][aria-label="筛选贵金属交易"]')
  await click(filter.element, '买入')
  expect(button(filter.element, '买入').getAttribute('aria-pressed')).toBe('true')
  expect(view.text()).toContain('近期记录中暂无此类交易')
  snapshot = overview({ activities: (['buy', 'sell', 'sellPending', 'sellArrival', 'correction', 'quote'] as const).map(activity) })
  await syncQuote(view)
  expect(view.findAll('.activity-row')).toHaveLength(1)
  await click(filter.element, '卖出')
  expect(view.findAll('.activity-type').map(node => node.text())).toEqual(['卖出', '待到账', '到账'])
  await click(filter.element, '核对与行情')
  expect(view.findAll('.activity-type').map(node => node.text())).toEqual(['核对', '行情'])
  await view.get('.position-row').trigger('click')
  await flushPromises()
  expect(sheet().querySelectorAll('.activity-row')).toHaveLength(6)
})

test('确定失败的服务端文案随脱敏切换隐藏，并允许修正后提交', async () => {
  const view = await openPage()
  await click(view.element, '卖出')
  await fill(0, '1')
  save = () => failure(400, '当前可卖持仓 12.3456 克')
  await submit()
  expect(sheet().textContent).toContain('12.3456')
  await mask()
  expect(sheet().textContent).not.toContain('12.3456')
  expect(button(sheet(), '保存').disabled).toBe(false)
  expect(inputs()[0]?.matches(':disabled')).toBe(false)
})

test('买入预览按四位向下取整可买克数，脱敏时只展示遮挡后的折合单价', async () => {
  const view = await openPage()
  await click(view.element, '买入')
  await fill(0, '3')
  await fill(1, '2000')
  expect(sheet().textContent).toContain('可用现金约可买 11.1111 克')
  expect(sheet().textContent).toContain('折合单价 ¥666.67')
  await mask()
  expect(sheet().textContent).not.toMatch(/11\.1111|666\.67/)
  expect(sheet().textContent).toContain('折合单价 ¥••••')
  await submit()
  expect(messages.value.at(-1)?.text).toBe('已记录买入')
})

test('卖出与核对按舍入后的金额拦截超限，零克核对的成本为零', async () => {
  snapshot = overview({ grams: 20000 })
  const view = await openPage()
  await click(view.element, '卖出')
  await fill(0, '20000')
  await fill(1, '50000.0001')
  expect(sheet().textContent).toContain('预计到账金额须大于 0 且不超过 10 亿元')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(1, '50000')
  expect(button(sheet(), '保存').disabled).toBe(false)
  await click(sheet(), '取消')
  await click(document.body, '放弃修改')
  await click(view.element, '录入 / 核对')
  await fill(1, '50000.0001')
  expect(sheet().textContent).toContain('持仓成本合计不能超过 10 亿元')
  expect(button(sheet(), '保存').disabled).toBe(true)
  await fill(0, '0')
  expect(sheet().textContent).toContain('持仓成本合计 ¥0.00')
  await submit()
  expect(writes[0]?.body).toMatchObject({ grams: 0, cost: 0 })
})

test('缺少报价日期时即使行情标志有效也显示行情待补', async () => {
  snapshot = overview({ quoteDate: null })
  const view = await openPage()
  expect(view.get('.hero-meta').text()).toBe('行情待补')
  expect(view.get('.position-row').text()).not.toContain('900.00')
  await click(view.element, '卖出')
  expect(inputs()[1]?.value).toBe('')
})

test('脱敏后的手填核对值和到账备注保持可见，预填金额仍然遮挡', async () => {
  snapshot = overview({ pendingArrivalAmount: pending.amount, pendingArrivals: [pending] })
  const view = await openPage()
  await click(view.element, '录入 / 核对')
  await fill(0, '31')
  await mask()
  expect(inputs().slice(0, 2).map(input => input.value)).toEqual(['31', ''])
  await submit()
  expect(writes[0]?.body.grams).toBe(31)
  await click(view.element, '登记到账')
  await fill(1, '手填备注')
  expect(inputs().map(input => input.value)).toEqual(['', '手填备注'])
  await submit()
  expect(writes[1]?.body).toMatchObject({ amount: pending.amount, note: '手填备注' })
})

test('大额部分卖出的比例成本保留足够精度以区分半分中点两侧', async () => {
  snapshot = overview({ grams: 999999.9997, cost: 999999999.99, quote: 1000 })
  const view = await openPage()
  await click(view.element, '卖出')
  await click(sheet(), '1/4')
  expect(inputs()[0]?.value).toBe('249999.9999')
  await fill(0, '672413.7929')
  expect(sheet().textContent).toContain('预计收益 −0.19')
  expect(sheet().querySelector('.amount-loss')?.textContent).toBe('−0.19')
  await mask()
  expect(sheet().textContent).toContain('预计收益 ¥••••')
  expect(sheet().textContent).toContain('预计到账 ¥••••')
  expect(sheet().querySelector('.amount-loss')).toBeNull()
})

test('API 客户端实际超时中止请求后，仍可使用同一请求标识重试', async () => {
  const view = await openPage()
  await click(view.element, '买入')
  await fill(0, '1')
  await fill(1, '700')
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  let aborted = false
  save = ({ signal }) => new Promise((_resolve, reject) => {
    signal!.addEventListener('abort', () => {
      aborted = true
      reject(new DOMException('Aborted', 'AbortError'))
    }, { once: true })
  })
  await submit()
  expect(writes).toHaveLength(1)
  await vi.advanceTimersByTimeAsync(15000)
  vi.useRealTimers()
  expect(aborted).toBe(true)
  expect(button(sheet(), '重试保存').disabled).toBe(false)
  save = () => json({ activity: activity('buy') })
  await submit()
  expect(writes).toEqual([writes[0], writes[0]])
})
