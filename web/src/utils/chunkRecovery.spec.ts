import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { activeWriteCount } from '../api/client'
import { toast } from '../composables/useMessage'
import { isChunkLoadError, recoverFromChunkError, scheduleChunkRecovery } from './chunkRecovery'

vi.mock('../composables/useMessage', () => ({ toast: { error: vi.fn() } }))

const timestampKey = 'lifeup.chunk-reload-at'
const now = Date.UTC(2026, 11, 14)
const loadFailed = '页面资源加载失败，请检查网络后重试。'
const saveInProgress = '当前有正在保存的数据，请稍后重试进入页面。'

function makeDependencies() {
  return {
    sessionStorage: window.sessionStorage,
    location: { pathname: '/lifeup/', search: '?source=pwa', reload: vi.fn() },
    history: { replaceState: vi.fn() }
  }
}

function makeWaitingWorker() {
  const serviceWorker = new EventTarget()
  const postMessage = vi.fn()
  return {
    serviceWorker: Object.assign(serviceWorker, {
      getRegistration: vi.fn().mockResolvedValue({ waiting: { postMessage } })
    }),
    postMessage
  }
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(now)
  window.sessionStorage.clear()
  vi.mocked(toast.error).mockClear()
})

afterEach(() => {
  activeWriteCount.value = 0
  vi.useRealTimers()
})

describe('isChunkLoadError', () => {
  test.each([
    new TypeError('Failed to fetch dynamically imported module: /assets/CashView-abc.js'),
    new TypeError('Importing a module script failed.'),
    new TypeError('error loading dynamically imported module: /assets/GoldView-abc.js'),
    new Error('Unable to preload CSS for /assets/FundsView-abc.css'),
    new Error('Loading chunk 42 failed.'),
    'LOADING CSS CHUNK 42 FAILED',
    { name: 'ChunkLoadError', message: 'Network error' }
  ])('recognizes %s', (error) => {
    expect(isChunkLoadError(error)).toBe(true)
  })

  test.each([new Error('余额不足'), new TypeError('Failed to fetch'), null, {}, 42])(
    'ignores %s',
    (error) => expect(isChunkLoadError(error)).toBe(false)
  )
})

describe('recoverFromChunkError', () => {
  test('activates a waiting worker before preserving the destination and reloading', async () => {
    const { serviceWorker, postMessage } = makeWaitingWorker()
    const deps = { ...makeDependencies(), serviceWorker }
    const result = recoverFromChunkError('/funds/holdings?tab=all#detail', deps)

    await Promise.resolve()
    expect(postMessage).toHaveBeenCalledWith({ type: 'SKIP_WAITING' })
    expect(deps.location.reload).not.toHaveBeenCalled()
    serviceWorker.dispatchEvent(new Event('controllerchange'))

    await expect(result).resolves.toBe('reloaded')
    expect(deps.sessionStorage.getItem(timestampKey)).toBe(String(now))
    expect(deps.history.replaceState).toHaveBeenCalledWith(
      null, '', '/lifeup/?source=pwa#/funds/holdings?tab=all#detail'
    )
    expect(deps.history.replaceState).toHaveBeenCalledBefore(deps.location.reload)
    expect(deps.location.reload).toHaveBeenCalledOnce()
  })

  test('reloads at the 500 ms timeout and ignores a later controller change', async () => {
    const { serviceWorker } = makeWaitingWorker()
    const deps = { ...makeDependencies(), serviceWorker }
    const removeListener = vi.spyOn(serviceWorker, 'removeEventListener')
    const result = recoverFromChunkError('cash', deps)

    await vi.advanceTimersByTimeAsync(499)
    expect(deps.location.reload).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(1)
    await expect(result).resolves.toBe('reloaded')

    serviceWorker.dispatchEvent(new Event('controllerchange'))
    expect(removeListener).toHaveBeenCalledWith('controllerchange', expect.any(Function))
    expect(deps.history.replaceState).not.toHaveBeenCalled()
    expect(deps.location.reload).toHaveBeenCalledOnce()
  })

  test('notifies during the cooldown and reloads again at 15 seconds', async () => {
    const deps = makeDependencies()
    await expect(recoverFromChunkError('/cash', deps)).resolves.toBe('reloaded')

    vi.setSystemTime(now + 14_999)
    await expect(recoverFromChunkError('/gold', deps)).resolves.toBe('notified')
    expect(toast.error).toHaveBeenCalledExactlyOnceWith(loadFailed)
    expect(deps.location.reload).toHaveBeenCalledOnce()

    vi.setSystemTime(now + 15_000)
    await expect(recoverFromChunkError('/gold', deps)).resolves.toBe('reloaded')
    expect(deps.location.reload).toHaveBeenCalledTimes(2)
  })

  test('protects a write in progress', async () => {
    const { serviceWorker } = makeWaitingWorker()
    const deps = { ...makeDependencies(), serviceWorker }
    activeWriteCount.value = 1

    await expect(recoverFromChunkError('/cash', deps)).resolves.toBe('notified')
    expect(toast.error).toHaveBeenCalledExactlyOnceWith(saveInProgress)
    expect(serviceWorker.getRegistration).not.toHaveBeenCalled()
    expect(deps.sessionStorage.getItem(timestampKey)).toBeNull()
    expect(deps.location.reload).not.toHaveBeenCalled()
  })

  test('protects a write started while waiting for the worker', async () => {
    const { serviceWorker } = makeWaitingWorker()
    const deps = { ...makeDependencies(), serviceWorker }
    const result = recoverFromChunkError('/cash', deps)
    await Promise.resolve()
    activeWriteCount.value = 1
    serviceWorker.dispatchEvent(new Event('controllerchange'))

    await expect(result).resolves.toBe('notified')
    expect(toast.error).toHaveBeenCalledExactlyOnceWith(saveInProgress)
    expect(deps.sessionStorage.getItem(timestampKey)).toBeNull()
    expect(deps.history.replaceState).not.toHaveBeenCalled()
    expect(deps.location.reload).not.toHaveBeenCalled()
  })

  test('ignores concurrent recovery until a reload has been issued', async () => {
    const { serviceWorker, postMessage } = makeWaitingWorker()
    const deps = { ...makeDependencies(), serviceWorker }
    const result = recoverFromChunkError('/cash', deps)

    await expect(recoverFromChunkError('/gold', deps)).resolves.toBe('ignored')
    serviceWorker.dispatchEvent(new Event('controllerchange'))

    await expect(result).resolves.toBe('reloaded')
    expect(postMessage).toHaveBeenCalledOnce()
    expect(deps.location.reload).toHaveBeenCalledOnce()
    expect(toast.error).not.toHaveBeenCalled()
  })

  test('notifies when storage cannot persist the cooldown', async () => {
    const deps = {
      ...makeDependencies(),
      sessionStorage: {
        getItem: () => null,
        setItem: () => { throw new DOMException('Quota exceeded', 'QuotaExceededError') }
      }
    }

    await expect(recoverFromChunkError('/cash', deps)).resolves.toBe('notified')
    expect(toast.error).toHaveBeenCalledExactlyOnceWith(loadFailed)
    expect(deps.location.reload).not.toHaveBeenCalled()
  })
})

describe('scheduleChunkRecovery', () => {
  test('lets Vue Router supply the target after Vite signals the import failure', async () => {
    const deps = makeDependencies()
    const error = new TypeError('Failed to fetch dynamically imported module: /assets/FundsView-abc.js')
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{
        path: '/funds/:view',
        component: async () => {
          scheduleChunkRecovery(error, undefined, deps)
          throw error
        }
      }]
    })
    router.onError((failure, to) => scheduleChunkRecovery(failure, to.fullPath, deps))

    await expect(router.push('/funds/holdings?tab=all#detail')).rejects.toBe(error)
    await vi.runAllTimersAsync()
    expect(deps.history.replaceState).toHaveBeenCalledExactlyOnceWith(
      null, '', '/lifeup/?source=pwa#/funds/holdings?tab=all#detail'
    )
    expect(deps.location.reload).toHaveBeenCalledOnce()
    expect(toast.error).not.toHaveBeenCalled()
  })

  test('recovers a non-route preload failure without replacing the URL', async () => {
    const deps = makeDependencies()
    const error = new Error('Unable to preload CSS for /assets/chart.css')
    scheduleChunkRecovery(error, undefined, deps)
    scheduleChunkRecovery(error, undefined, deps)

    expect(deps.location.reload).not.toHaveBeenCalled()
    await vi.runAllTimersAsync()
    expect(deps.location.reload).toHaveBeenCalledOnce()
    expect(deps.history.replaceState).not.toHaveBeenCalled()
  })
})
