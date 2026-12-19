import { createPinia } from 'pinia'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { flushPromises, mount } from '@vue/test-utils'
import { expect, test, vi } from 'vitest'
import MonthlyReviewSheet from './MonthlyReviewSheet.vue'
import { fetchBadges, type BadgeProgress } from '../api/badges'
import { fetchMonthlyReview, type MonthlyReview } from '../api/ledger'
import type { LedgerOverview } from '../types/ledger'

vi.mock('../api/badges', () => ({ fetchBadges: vi.fn() }))
vi.mock('../api/ledger', () => ({ fetchMonthlyReview: vi.fn() }))

test('keeps the reminder on failure, opens the finished month and updates it after retry', async () => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-31T16:00:00Z'))
  const ledger = { id: 'review-test', startDate: '2026-11-16' } as LedgerOverview
  const key = 'lifeup.review.review-test'
  const report = {
    from: '2026-12-01', to: '2026-12-31', livingSurplus: 4000, comparableChange: -800,
    hasComparableData: true, review: { hasCashEntries: true, correctionsComplete: true }
  } as MonthlyReview
  const pinia = createPinia()
  const view = mount(MonthlyReviewSheet, {
    props: { home: true, ledger },
    global: { plugins: [pinia], stubs: { BottomSheet: { props: ['open'], template: '<section v-if="open"><slot /></section>' } } }
  })
  try {
    vi.mocked(fetchBadges).mockResolvedValue({ version: 1, startDate: ledger.startDate, badges: [] })
    vi.mocked(fetchMonthlyReview).mockRejectedValueOnce(new Error('读取失败')).mockResolvedValueOnce(report)
    expect(view.get('button').text()).toContain('12 月')
    await view.get('button').trigger('click')
    await flushPromises()
    expect(localStorage.getItem(key)).toBeNull()
    await view.get('[role=alert] button').trigger('click')
    await flushPromises()
    expect(fetchMonthlyReview).toHaveBeenLastCalledWith('2026-12')
    expect(localStorage.getItem(key)).toBe('2026-12')
    expect(view.text()).not.toContain('4,000.00')
    expect(view.text()).toContain('••••')
    useHomePreferencesStore(pinia).amountsMasked = false
    await flushPromises()
    expect(view.text()).toContain('+4,000.00')
    expect(view.text()).toContain('−800.00')
    expect(view.find('.review-link').exists()).toBe(false)
  } finally {
    view.unmount()
    localStorage.removeItem(key)
    vi.useRealTimers()
  }
})

function badge(name: string, reachedOn: string | null): BadgeProgress {
  return {
    rule: { id: name, name, icon: '🏅', threshold: 100000, condition: 'first', months: 1 },
    reachedOn, earlierGap: false, remaining: 1234, missingData: false, consecutiveMonths: 0
  }
}

test('shows only the selected month, retries badges separately and opens masked detail', async () => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2027-01-02T00:00:00Z'))
  const ledger = { id: 'monthly-badges', startDate: '2026-10-01' } as LedgerOverview
  const pinia = createPinia()
  const view = mount(MonthlyReviewSheet, {
    props: { ledger },
    global: {
      plugins: [pinia],
      stubs: { BottomSheet: { props: ['open', 'title'], template: '<section v-if="open"><button class="close" @click="$emit(\'close\')">{{ title }}</button><slot /></section>' } }
    }
  })
  try {
    vi.mocked(fetchMonthlyReview).mockImplementation(async month => ({
      from: month + '-01', to: month + (month === '2026-11' ? '-30' : '-31'),
      review: { hasCashEntries: false, correctionsComplete: true }
    } as MonthlyReview))
    const badges = [badge('跨月', '2026-11-30'), badge('年末', '2026-12-31'), badge('月初', '2026-12-01'), badge('未达成', null)]
    vi.mocked(fetchBadges).mockRejectedValueOnce(new Error()).mockResolvedValue({ version: 1, startDate: ledger.startDate, badges })
    await view.get('.review-link').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('未记录日常收支')
    await view.get('[role=alert] button').trigger('click')
    await flushPromises()
    const rows = () => view.findAll('[aria-label="当月点亮"] > button')
    expect(rows().map(row => row.get('strong').text())).toEqual(['🏅 月初', '🏅 年末'])
    await rows()[1]!.trigger('click')
    expect(view.text()).toContain('达成于 2026-12-31')
    expect(view.text()).not.toContain('100,000')
    expect(view.text()).not.toContain('1,234')
    useHomePreferencesStore(pinia).amountsMasked = false
    await flushPromises()
    expect(view.text()).toContain('100,000.00')
    await view.findAll('.close')[1]!.trigger('click')
    expect(view.get('nav b').text()).toBe('2026-12')
    await view.get('nav button').trigger('click')
    await flushPromises()
    expect(rows().map(row => row.get('strong').text())).toEqual(['🏅 跨月'])
    badges[0] = badge('跨月', '2026-12-05')
    await view.get('nav button:last-child').trigger('click')
    await flushPromises()
    expect(rows().map(row => row.get('strong').text())).toEqual(['🏅 月初', '🏅 跨月', '🏅 年末'])
    await view.get('nav button').trigger('click')
    await flushPromises()
    expect(view.text()).not.toContain('当月点亮')
  } finally {
    view.unmount()
    localStorage.removeItem('lifeup.review.monthly-badges')
    vi.useRealTimers()
  }
})

test('hides system badge tier, amount and status while masked and reveals geometric seal when unmasked', async () => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2027-01-02T00:00:00Z'))
  const ledger = { id: 'monthly-system-badges', startDate: '2026-10-01' } as LedgerOverview
  const pinia = createPinia()
  const view = mount(MonthlyReviewSheet, {
    props: { ledger },
    global: {
      plugins: [pinia],
      stubs: { BottomSheet: { props: ['open', 'title'], template: '<section v-if="open"><button class="close" @click="$emit(\'close\')">{{ title }}</button><slot /></section>' } }
    }
  })

  try {
    vi.mocked(fetchMonthlyReview).mockResolvedValue({
      from: '2026-12-01',
      to: '2026-12-31',
      review: { hasCashEntries: false, correctionsComplete: true }
    } as MonthlyReview)
    vi.mocked(fetchBadges).mockResolvedValue({
      version: 1,
      startDate: ledger.startDate,
      badges: [
        {
          rule: {
            id: '10000000-0000-0000-0000-000000000006',
            name: 'A6',
            icon: '✦',
            threshold: 100_000,
            condition: 'first',
            months: 1
          },
          reachedOn: '2026-12-14',
          earlierGap: false,
          remaining: 0,
          missingData: false,
          consecutiveMonths: 0,
          systemTier: 'A6'
        }
      ]
    })

    await view.get('.review-link').trigger('click')
    await flushPromises()

    expect(view.text()).not.toContain('当月点亮')
    expect(view.text()).not.toContain('A6')
    expect(view.text()).not.toContain('100,000')
    expect(view.text()).not.toContain('12-14')

    useHomePreferencesStore(pinia).amountsMasked = false
    await flushPromises()

    const rows = view.findAll('[aria-label="当月点亮"] > button')
    expect(rows).toHaveLength(1)
    expect(rows[0]!.find('[data-seal-tier="A6"]').exists()).toBe(true)
    expect(rows[0]!.get('strong').text()).toBe('A6')

    await rows[0]!.trigger('click')
    expect(view.text()).toContain('达成于 2026-12-14')
    expect(view.text()).toContain('100,000.00')
    expect(view.text()).not.toContain('还差 ¥0.00')
  } finally {
    view.unmount()
    localStorage.removeItem('lifeup.review.monthly-system-badges')
    vi.useRealTimers()
  }
})
