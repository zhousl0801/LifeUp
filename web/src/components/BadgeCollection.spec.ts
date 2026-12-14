import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { expect, test, vi } from 'vitest'
import BadgeCollection from './BadgeCollection.vue'
import { fetchBadges, type BadgeOverview } from '../api/badges'
import { useHomePreferencesStore } from '../stores/homePreferences'

vi.mock('../api/badges', () => ({ fetchBadges: vi.fn() }))

const stubs = {
  BottomSheet: { props: ['open', 'title'], template: '<section v-if="open"><slot /></section>' },
  RouterLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }
}

function makeOverview(overrides: Partial<BadgeOverview> = {}): BadgeOverview {
  return {
    startDate: '2026-09-01',
    version: 1,
    badges: [
      {
        rule: { id: '10000000-0000-0000-0000-000000000005', name: 'A5', icon: '✦', threshold: 10_000, condition: 'first', months: 1 },
        reachedOn: '2026-09-01', consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 0, systemTier: 'A5'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000006', name: 'A6', icon: '✦', threshold: 100_000, condition: 'first', months: 1 },
        reachedOn: '2026-11-15', consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 12_000, systemTier: 'A6'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000007', name: 'A7', icon: '✦', threshold: 1_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: true, earlierGap: true, remaining: null, systemTier: 'A7'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000008', name: 'A8', icon: '✦', threshold: 10_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: true, earlierGap: true, remaining: null, systemTier: 'A8'
      },
      {
        rule: { id: '10000000-0000-0000-0000-000000000009', name: 'A9', icon: '✦', threshold: 100_000_000, condition: 'first', months: 1 },
        reachedOn: null, consecutiveMonths: 0, missingData: true, earlierGap: true, remaining: null, systemTier: 'A9'
      },
      {
        rule: { id: 'legacy-same-name', name: 'A6', icon: '🏅', threshold: 50_000, condition: 'first', months: 1 },
        reachedOn: '2026-10-01', consecutiveMonths: 0, missingData: false, earlierGap: false, remaining: 0, systemTier: null
      }
    ],
    ...overrides
  }
}

test('renders read-only five tiers, masks tier and status by default, guides to /assets and isolates legacy badges', async () => {
  vi.mocked(fetchBadges).mockResolvedValue(makeOverview())
  const pinia = createPinia()
  const store = useHomePreferencesStore(pinia)
  const view = mount(BadgeCollection, { global: { plugins: [pinia], stubs } })
  await flushPromises()

  expect(view.find('form').exists()).toBe(false)
  expect(view.text()).not.toContain('新增勋章')
  expect(view.text()).not.toContain('创建第一枚勋章')
  expect(view.findAll('.badge-tier-item')).toHaveLength(5)
  expect(view.find('.badge-tier-grid').text()).not.toContain('A5')
  expect(view.find('.badge-tier-grid').text()).not.toContain('A6')
  expect(view.find('.badge-count').exists()).toBe(false)
  expect(view.find('.badge-guidance').exists()).toBe(false)
  expect(view.findAll('.badge-tier-item.is-reached')).toHaveLength(0)

  store.amountsMasked = false
  await flushPromises()

  expect(view.get('.badge-count').text()).toBe('2 / 5')
  expect(view.findAll('.badge-tier-item.is-reached')).toHaveLength(2)
  expect(view.find('.badge-guidance a').attributes('href')).toBe('/assets')
  expect(view.get('.legacy-section').text()).toContain('🏅 A6')

  await view.findAll('.badge-tier-item')[0]!.trigger('click')
  expect(view.text()).toContain('建账时已达到')
  expect(view.text()).not.toContain('还差 ¥0.00')
  expect(view.text()).not.toContain('永久')

  await view.get('.sheet-back-btn').trigger('click')
  await view.findAll('.sheet-section .badge-row')[1]!.trigger('click')
  expect(view.text()).toContain('当前资产回落，距门槛还差')
  expect(view.text()).toContain('12,000.00')
  expect(view.text()).toContain('更正历史账务或估值')

  view.unmount()
})
