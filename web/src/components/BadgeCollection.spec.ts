import { flushPromises, mount } from '@vue/test-utils'
import { expect, test, vi } from 'vitest'
import BadgeCollection from './BadgeCollection.vue'
import { fetchBadges, saveBadge, type BadgeOverview } from '../api/badges'

vi.mock('../api/badges', () => ({ fetchBadges: vi.fn(), saveBadge: vi.fn(), deleteBadge: vi.fn() }))

test('preserves the rule and its creation id on retry, then shows the reached date', async () => {
  const empty: BadgeOverview = { startDate: '2026-09-01', version: 1, badges: [] }
  vi.mocked(fetchBadges).mockResolvedValue(empty)
  vi.mocked(saveBadge).mockRejectedValueOnce(new Error('网络中断')).mockImplementationOnce(async rule => ({
    ...empty, version: 2, badges: [{ rule, reachedOn: '2026-11-30', earlierGap: false, missingData: false, consecutiveMonths: 2, remaining: 0 }]
  }))
  const view = mount(BadgeCollection, {
    global: { stubs: { BottomSheet: { props: ['open'], template: '<section v-if="open"><slot /></section>' } } }
  })
  await flushPromises()
  await view.get('button').trigger('click')
  await view.get('form input').setValue('站稳 A6')
  await view.get('select').setValue('monthEnds')
  await view.get('input[step="1"]').setValue(2)
  await view.get('form').trigger('submit')
  await flushPromises()
  expect(view.get('input').element.value).toBe('站稳 A6')
  await view.get('form').trigger('submit')
  await flushPromises()
  expect(vi.mocked(saveBadge).mock.calls[0]).toEqual(vi.mocked(saveBadge).mock.calls[1])
  expect(vi.mocked(saveBadge).mock.calls[1]?.[0]).toMatchObject({ condition: 'monthEnds', months: 2, name: '站稳 A6' })
  expect(view.text()).toContain('达成于 2026-11-30')
  view.unmount()
})
