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

test('home cards prefix period on the same line, avoid duplicate 新增 labels, and fix provident labels to monthly', async () => {
  const view = mount(AssetDistribution, {
    props: {
      cards: true,
      changeScope: 'day',
      comparable: true,
      overview: {
        ...overview,
        fund: { isConfigured: true, amount: 1000, note: '持有 1 只', notHeld: false },
        month: {
          income: 5000,
          expense: 1000,
          surplus: 4000,
          hasRecords: true,
          providentDeposit: 1600,
          providentWithdrawal: 500
        }
      },
      changes: [
        { assetType: 'cash', change: 300, baselineAmount: 1700, isNew: false },
        { assetType: 'fund', change: null, isNew: true },
        { assetType: 'gold', change: -20, baselineAmount: 520, isNew: false }
      ]
    },
    global: { stubs }
  })

  const notes = (key: string) => view.get(`.card-${key}`).findAll('.card-note > span').map((node) => node.text())
  expect(notes('cash')).toEqual(['当日 +300.00', '+17.65%'])
  expect(notes('fund')).toEqual(['当日新增', '—'])
  expect(notes('gold')).toEqual(['当日 −20.00', '−3.85%'])
  expect(notes('providentFund')).toEqual(['本月缴存 1,600', '本月提取 500'])

  await view.setProps({ changeScope: 'month' })
  expect(notes('cash')).toEqual(['本月 +300.00', '+17.65%'])
  expect(notes('fund')).toEqual(['本月新增', '—'])
  expect(notes('providentFund')).toEqual(['本月缴存 1,600', '本月提取 500'])

  await view.setProps({ amountsMasked: true })
  expect(notes('cash')).toEqual(['本月 ••••', '••••'])
  expect(notes('providentFund')).toEqual(['本月缴存 ••••', '本月提取 ••••'])
  view.unmount()
})

test('home cards split period labels from extreme numeric values so amounts can wrap without clipping', () => {
  const view = mount(AssetDistribution, {
    props: {
      cards: true,
      changeScope: 'day',
      comparable: true,
      overview: {
        ...overview,
        fund: { isConfigured: true, amount: 12520100, note: '持有 5 只', notHeld: false },
        stock: { isConfigured: false, amount: null, note: '尚未录入', notHeld: false },
        month: {
          income: 120000,
          expense: 36000,
          surplus: 84000,
          hasRecords: true,
          providentDeposit: 1234567,
          providentWithdrawal: 987654
        }
      },
      changes: [
        { assetType: 'fund', change: -9876543.21, baselineAmount: 0.01, isNew: false },
        { assetType: 'gold', change: null, isNew: true }
      ]
    },
    global: { stubs }
  })

  const fundPair = view.get('.card-fund .card-note-pair')
  expect(fundPair.get('.card-note-label').text()).toBe('当日')
  expect(fundPair.get('.card-note-value').text()).toBe('−9,876,543.21')
  expect(view.get('.card-fund .card-note-percent').text()).toBe('−98765432100.00%')

  const providentPairs = view.findAll('.card-providentFund .card-note-pair')
  expect(providentPairs.map(pair => [pair.get('.card-note-label').text(), pair.get('.card-note-value').text()]))
    .toEqual([['本月缴存', '1,234,567'], ['本月提取', '987,654']])

  expect(view.get('.card-gold .card-note-line').text()).toBe('当日新增')
  expect(view.find('.card-gold .card-note-pair').exists()).toBe(false)

  expect(view.get('.card-fund .card-footer').classes()).toContain('card-footer--configured')
  expect(view.get('.card-fund .card-link').classes()).toContain('card-link--configured')
  expect(view.get('.card-stock .card-footer').classes()).not.toContain('card-footer--configured')
  expect(view.get('.card-stock .card-link').classes()).not.toContain('card-link--configured')
  view.unmount()
})
