import { createPinia } from 'pinia'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { flushPromises, mount } from '@vue/test-utils'
import { expect, test, vi } from 'vitest'
import MonthlyReviewSheet from './MonthlyReviewSheet.vue'
import { fetchMonthlyReview, type MonthlyReview } from '../api/ledger'
import type { LedgerOverview } from '../types/ledger'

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
