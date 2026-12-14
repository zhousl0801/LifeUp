import { enableAutoUnmount, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import ServiceStartup from './ServiceStartup.vue'

enableAutoUnmount(afterEach)

beforeEach(() => {
  vi.useFakeTimers()
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('retries a 429 and resets the attempt count on manual retry after a permanent failure', async () => {
  const fetchHealth = vi.fn()
    .mockResolvedValueOnce(new Response(null, { status: 429 }))
    .mockResolvedValueOnce(new Response(null, { status: 403 }))
    .mockImplementation(() => new Promise<Response>(() => {}))
  vi.stubGlobal('fetch', fetchHealth)
  const screen = mount(ServiceStartup)

  await vi.advanceTimersByTimeAsync(4_000)
  expect(screen.get('h1').text()).toBe('暂时无法连接')
  await vi.advanceTimersByTimeAsync(4_000)
  expect(fetchHealth).toHaveBeenCalledTimes(2)

  await screen.get('button').trigger('click')
  expect(screen.get('h1').text()).toBe('正在连接服务')
  expect(screen.get('.startup-detail').text()).toBe('连接后会自动进入')
  expect(fetchHealth).toHaveBeenCalledTimes(3)
  expect(screen.emitted('visible')).toHaveLength(1)
})

test('shows a permanent failure before the silent window ends', async () => {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 403 })))
  const screen = mount(ServiceStartup)

  await vi.advanceTimersByTimeAsync(0)
  expect(screen.get('h1').text()).toBe('暂时无法连接')
  expect(screen.get('.service-startup').attributes('aria-hidden')).toBeUndefined()
  expect(screen.emitted('visible')).toHaveLength(1)
})

test('uses a 70ms fade and schedules no motion frames when reduced motion is on', async () => {
  vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: true, addEventListener: vi.fn() })))
  const requestFrame = vi.fn()
  vi.stubGlobal('requestAnimationFrame', requestFrame)
  let respond!: (response: Response) => void
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(resolve => { respond = resolve })))
  const screen = mount(ServiceStartup)

  expect(screen.get('.service-startup').attributes('aria-hidden')).toBe('true')
  await vi.advanceTimersByTimeAsync(180)
  expect(screen.get('svg').attributes('viewBox')).toBe('0 0 240 88')
  expect(requestFrame).not.toHaveBeenCalled()
  respond(Response.json({ status: 'ok' }))
  await vi.advanceTimersByTimeAsync(0)
  expect(screen.emitted('ready')).toHaveLength(1)
  expect(screen.emitted('settled')).toBeUndefined()
  await vi.advanceTimersByTimeAsync(69)
  expect(screen.emitted('settled')).toBeUndefined()
  await vi.advanceTimersByTimeAsync(1)
  expect(screen.emitted('settled')).toHaveLength(1)
  expect(requestFrame).not.toHaveBeenCalled()
})
