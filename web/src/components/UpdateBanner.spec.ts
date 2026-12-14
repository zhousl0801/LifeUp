import { mount } from '@vue/test-utils'
import { afterEach, expect, test, vi } from 'vitest'
import { ref } from 'vue'
import { activeWriteCount } from '../api/client'
import UpdateBanner from './UpdateBanner.vue'

const { useRegisterSW, updateServiceWorker } = vi.hoisted(() => ({
  useRegisterSW: vi.fn(),
  updateServiceWorker: vi.fn()
}))

vi.mock('virtual:pwa-register/vue', () => ({ useRegisterSW }))

function mountBanner() {
  useRegisterSW.mockReturnValue({ needRefresh: ref(true), updateServiceWorker })
  const banner = mount(UpdateBanner)
  const onNeedReload: () => void = useRegisterSW.mock.lastCall?.[0].onNeedReload
  const reload = vi.fn()
  vi.stubGlobal('window', { location: { reload } })
  return { banner, onNeedReload, reload }
}

afterEach(() => {
  vi.unstubAllGlobals()
  vi.clearAllMocks()
  activeWriteCount.value = 0
})

test('leaves a recovery activation to its caller and lets the user reload manually', () => {
  const { banner, onNeedReload, reload } = mountBanner()
  onNeedReload()
  expect(reload).not.toHaveBeenCalled()

  banner.get<HTMLButtonElement>('.update-action').element.click()
  expect(reload).toHaveBeenCalledOnce()
  expect(updateServiceWorker).not.toHaveBeenCalled()
  banner.unmount()
})

test('activates the waiting worker and reloads after the user confirms an update', () => {
  const { banner, onNeedReload, reload } = mountBanner()
  banner.get<HTMLButtonElement>('.update-action').element.click()
  expect(updateServiceWorker).toHaveBeenCalledExactlyOnceWith(true)
  expect(reload).not.toHaveBeenCalled()

  onNeedReload()
  expect(reload).toHaveBeenCalledOnce()
  banner.unmount()
})
