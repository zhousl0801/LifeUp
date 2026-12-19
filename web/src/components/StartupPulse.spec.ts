import { enableAutoUnmount, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import StartupPulse from './StartupPulse.vue'

enableAutoUnmount(afterEach)

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['requestAnimationFrame', 'cancelAnimationFrame', 'performance'] })
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.useRealTimers()
})

test('tracks the clip tip during reveal and ends at the fully unmasked brand corners', async () => {
  const pulse = mount(StartupPulse, { props: { phase: 'waiting', attempt: 1 } })
  const clip = pulse.get('clipPath rect')
  const dotGroup = pulse.get('.pulse-dot').element.parentElement!
  expect(Number(clip.attributes('width'))).toBe(0)

  await vi.advanceTimersByTimeAsync(80)
  const tipX = Number(clip.attributes('width'))
  expect(tipX).toBeGreaterThan(0)
  expect(tipX).toBeLessThan(188)
  const dotX = Number(dotGroup.getAttribute('transform')?.match(/^translate\(([^ ]+)/)?.[1])
  expect(dotX).toBeCloseTo(tipX, 3)

  await pulse.setProps({ phase: 'connected' })
  await vi.advanceTimersByTimeAsync(320)
  expect(pulse.emitted('morphed')).toBeUndefined()
  expect(pulse.get('.pulse-baseline').element.parentElement?.getAttribute('opacity')).toBe('0')

  await vi.advanceTimersByTimeAsync(32)
  expect(pulse.get('.pulse-trace').attributes('d')).toBe('M72.000 75.000L105.000 39.000L129.000 57.000L168.000 12.000')
  expect(pulse.get('.pulse-trace').attributes('stroke-width')).toBe('3')
  expect(pulse.get('.pulse-dot').attributes('r')).toBe('4.6')
  expect(pulse.get('defs linearGradient[gradientUnits] stop').attributes('stop-opacity')).toBe('1')
  expect(pulse.emitted('morphed')).toHaveLength(1)
  expect(vi.getTimerCount()).toBe(0)
})

test('moves and clears retry ticks and stops drawing once failure has settled', async () => {
  const pulse = mount(StartupPulse, { props: { phase: 'waiting', attempt: 1 } })
  await vi.advanceTimersByTimeAsync(500)
  const ticks = pulse.get('.pulse-ticks')
  expect(ticks.attributes('d')).toBe('')
  await pulse.setProps({ attempt: 2 })
  await vi.advanceTimersByTimeAsync(32)
  expect(Number(ticks.attributes('d')?.match(/^M(\S+) 80v-5$/)?.[1])).toBeLessThan(188)
  await vi.advanceTimersByTimeAsync(8_000)
  expect(ticks.attributes('d')).toBe('')

  await pulse.setProps({ phase: 'unavailable' })
  await vi.advanceTimersByTimeAsync(672)
  const flat = pulse.get('.pulse-trace').attributes('d')
  expect(flat).toMatch(/^M0\.000 46\.000(?:C[\d.]+ 46\.000 [\d.]+ 46\.000 [\d.]+ 46\.000)+$/)
  expect(vi.getTimerCount()).toBe(0)

  await pulse.setProps({ phase: 'waiting', attempt: 1 })
  expect(pulse.get('.pulse-trace').attributes('d')).toBe(flat)
  await vi.advanceTimersByTimeAsync(500)
  expect(pulse.get('.pulse-trace').attributes('d')).not.toBe(flat)
})

test('cancels frames offscreen and on teardown and gives SVG definitions local ids', async () => {
  const hidden = vi.spyOn(document, 'hidden', 'get')
  hidden.mockReturnValue(false)
  const pulse = mount(StartupPulse, { props: { phase: 'waiting', attempt: 1 } })
  const other = mount(StartupPulse, { props: { phase: 'unavailable', attempt: 1 } })
  expect(pulse.get('mask').attributes('id')).not.toBe(other.get('mask').attributes('id'))
  expect(vi.getTimerCount()).toBe(1)

  hidden.mockReturnValue(true)
  document.dispatchEvent(new Event('visibilitychange'))
  expect(vi.getTimerCount()).toBe(0)
  const path = pulse.get('.pulse-trace').attributes('d')
  await vi.advanceTimersByTimeAsync(2_000)
  expect(pulse.get('.pulse-trace').attributes('d')).toBe(path)

  hidden.mockReturnValue(false)
  document.dispatchEvent(new Event('visibilitychange'))
  expect(vi.getTimerCount()).toBe(1)
  await vi.advanceTimersByTimeAsync(32)
  expect(pulse.get('.pulse-trace').attributes('d')).not.toBe(path)
  pulse.unmount()
  expect(vi.getTimerCount()).toBe(0)
})
