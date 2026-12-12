import { mount } from '@vue/test-utils'
import { expect, test } from 'vitest'
import AssetDistribution from './AssetDistribution.vue'
import type { LedgerOverview } from '../types/ledger'

const overview: LedgerOverview = {
  id: 'ledger',
  currency: 'CNY',
  timeZone: 'Asia/Shanghai',
  startDate: '2026-10-01',
  asOfDate: '2026-10-23',
  isComplete: false,
  totalAssets: 3500,
  cash: { isConfigured: true, amount: 2000, note: '统一余额', notHeld: false },
  fund: { isConfigured: false, amount: null, note: '尚未录入', notHeld: false },
  providentFund: { isConfigured: true, amount: 1000, note: '本月暂无缴存', notHeld: false },
  gold: { isConfigured: true, amount: 500, note: '持有 1 克', notHeld: false },
  stock: { isConfigured: false, amount: null, note: '尚未录入', notHeld: false },
  month: { income: 0, expense: 0, surplus: 0, hasRecords: false },
  fundNotHeld: false,
  providentFundNotHeld: false,
  goldNotHeld: false,
  stockNotHeld: false,
  coverageComplete: false
}

const changes = [
  { assetType: 'cash' as const, change: 0, isNew: false },
  { assetType: 'providentFund' as const, change: null, isNew: true },
  { assetType: 'fund' as const, change: null, isNew: false },
  { assetType: 'gold' as const, change: null, isNew: true },
  { assetType: 'stock' as const, change: null, isNew: false }
]

const stubs = {
  RouterLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }
}

test('renders flat asset cards with each balance, proportion and detail link', () => {
  const view = mount(AssetDistribution, {
    props: {
      overview: { ...overview, stock: { ...overview.stock, notHeld: true } },
      cards: true
    },
    global: { stubs }
  })

  const cards = view.findAll('article')
  expect(cards.map(card => card.attributes('aria-label'))).toEqual([
    '现金资产', '基金资产', '公积金资产', '贵金属资产'
  ])
  expect(view.text()).toContain('已隐藏不持有的资产（股票）')
  const cash = view.get('[aria-label="现金资产"]')
  expect(cash.get('.card-balance').text()).toBe('¥2,000.00')
  expect(cash.text()).toContain('57.1%')
  expect(cash.get('a').attributes('href')).toBe('/cash')
  expect(cash.get('a').text()).toBe('详情')
  const fund = view.get('[aria-label="基金资产"]')
  expect(fund.get('.card-balance').text()).toBe('暂未录入')
  expect(fund.get('a').attributes('href')).toBe('/funds')
  expect(fund.get('a').text()).toBe('录入')
  const provident = view.get('[aria-label="公积金资产"]')
  expect(provident.text()).toContain('28.6%')
  expect(provident.get('a').attributes('href')).toBe('/provident')
  const gold = view.get('[aria-label="贵金属资产"]')
  expect(gold.get('.card-balance').text()).toBe('¥500.00')
  expect(gold.get('.card-share strong').text()).toBe('14.3%')
  expect(gold.get('a').attributes('href')).toBe('/gold')
  expect(view.findAll('.asset-cards > .distribution-card')).toHaveLength(4)
  expect(view.find('.card-glow').exists()).toBe(false)
  view.unmount()
})

test('shows recorded categories, percentages, new records and missing assets', () => {
  const view = mount(AssetDistribution, {
    props: { overview, changes, comparable: false },
    global: { stubs }
  })
  const text = view.text()

  expect(text).toContain('现金')
  expect(text).toContain('57.1%')
  expect(text).toContain('公积金')
  expect(text).toContain('本月新增')
  expect(text).toContain('暂未录入')
  expect(text).toContain('较上月 —')
  expect(text).toContain('添加')
  view.unmount()
})

test('lists assets as cash, fund, stock, provident fund and gold', () => {
  const view = mount(AssetDistribution, {
    props: { overview, changes, comparable: false },
    global: { stubs }
  })
  const labels = view.findAll('.asset-row .asset-title b').map((node) => node.text())

  expect(labels).toEqual(['现金', '基金', '股票', '公积金', '贵金属'])
  view.unmount()
})

test('editable mode offers add and not-held actions for missing assets', async () => {
  const view = mount(AssetDistribution, {
    props: { overview, changes, comparable: false, editable: true },
    global: { stubs }
  })
  const buttons = view.findAll('button')

  expect(buttons.some((button) => button.text() === '不持有')).toBe(true)
  expect(view.text()).toContain('添加')

  const notHeld = buttons.find((button) => button.text() === '不持有')!
  await notHeld.trigger('click')
  expect(view.emitted('toggleNotHeld')?.[0]).toEqual(['fund', true])
  view.unmount()
})

test('the asset list shows both the fund count and pending amount in the fund summary', () => {
  const fundOverview: LedgerOverview = {
    ...overview,
    fund: {
      isConfigured: true,
      amount: 283154.45,
      note: '持有 24 只基金 · 待确认 1,800.00',
      notHeld: false
    }
  }

  const view = mount(AssetDistribution, {
    props: { overview: fundOverview, comparable: false },
    global: { stubs }
  })

  expect(view.get('.asset-row a[href="/funds"] .asset-main small').text())
    .toBe('持有 24 只基金 · 待确认 1,800.00')
  view.unmount()
})


test('the asset list conceals balances, proportions and notes containing monetary values', () => {
  const view = mount(AssetDistribution, {
    props: {
      overview: {
        ...overview,
        month: { income: 500, expense: 125, surplus: 375, hasRecords: true },
        gold: { ...overview.gold, note: '持有 1 克 · 待到账 499.00' }
      },
      changes: [{ assetType: 'cash', change: -123, isNew: false }],
      amountsMasked: true
    },
    global: { stubs }
  })
  expect(view.get('.asset-amount').text()).toBe('¥••••')
  expect(view.text()).not.toMatch(/375\.00|499\.00|123\.00|57\.1%/)
  expect(view.find('.ratio-segment').exists()).toBe(false)
  view.unmount()
})

test('long card balances use an explicit unit with full precision in the accessible name', async () => {
  const view = mount(AssetDistribution, {
    props: { cards: true, overview: { ...overview, gold: { ...overview.gold, amount: 12080818.38 } } },
    global: { stubs }
  })
  const card = view.get('.card-gold')
  expect(card.get('.card-balance').text()).toContain('万')
  expect(card.get('a').attributes('aria-label')).toContain('12,080,818.38')
  await view.setProps({ amountsMasked: true })
  expect(card.html()).not.toContain('12,080,818.38')
  expect(card.html()).not.toContain('万')
  view.unmount()
})
