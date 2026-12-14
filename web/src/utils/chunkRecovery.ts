import { activeWriteCount } from '../api/client'
import { toast } from '../composables/useMessage'

const reloadTimestampKey = 'lifeup.chunk-reload-at'
const reloadCooldownMs = 15_000
const workerWaitMs = 500
const saveInProgress = '当前有正在保存的数据，请稍后重试进入页面。'
const loadFailed = '页面资源加载失败，请检查网络后重试。'

type RecoveryResult = 'reloaded' | 'notified' | 'ignored'

type RecoveryDependencies = {
  sessionStorage: Pick<Storage, 'getItem' | 'setItem'>
  location: Pick<Location, 'pathname' | 'search' | 'reload'>
  history: Pick<History, 'replaceState'>
  serviceWorker?: Pick<ServiceWorkerContainer, 'getRegistration' | 'addEventListener' | 'removeEventListener'>
}

const browser: RecoveryDependencies = {
  get sessionStorage() { return window.sessionStorage },
  get location() { return window.location },
  get history() { return window.history },
  get serviceWorker() { return navigator.serviceWorker }
}

let reloading = false
const pendingPreloadErrors = new Map<unknown, ReturnType<typeof setTimeout>>()

export function isChunkLoadError(error: unknown): boolean {
  const chunkError = /ChunkLoadError|Failed to fetch dynamically imported module|Importing a module script failed|error loading dynamically imported module|Unable to preload CSS|Loading (?:CSS )?chunk/i

  if (typeof error === 'string') return chunkError.test(error)
  if (!error || typeof error !== 'object') return false

  return ('name' in error && typeof error.name === 'string' && chunkError.test(error.name))
    || ('message' in error && typeof error.message === 'string' && chunkError.test(error.message))
}

async function activateWaitingWorker(serviceWorker: RecoveryDependencies['serviceWorker']): Promise<void> {
  try {
    const registration = await serviceWorker?.getRegistration()
    const waiting = registration?.waiting
    if (!serviceWorker || !waiting) return

    await new Promise<void>((resolve) => {
      const finish = () => {
        clearTimeout(timeout)
        serviceWorker.removeEventListener('controllerchange', finish)
        resolve()
      }
      const timeout = setTimeout(finish, workerWaitMs)
      serviceWorker.addEventListener('controllerchange', finish)
      try {
        waiting.postMessage({ type: 'SKIP_WAITING' })
      } catch {
        finish()
      }
    })
  } catch {
    // The document can still reload if the browser denies service-worker access.
  }
}

export async function recoverFromChunkError(
  targetPath?: string,
  deps: RecoveryDependencies = browser
): Promise<RecoveryResult> {
  if (reloading) return 'ignored'

  if (activeWriteCount.value > 0) {
    toast.error(saveInProgress)
    return 'notified'
  }

  reloading = true
  try {
    try {
      const lastReload = deps.sessionStorage.getItem(reloadTimestampKey)
      if (lastReload !== null && Date.now() - Number(lastReload) < reloadCooldownMs) {
        toast.error(loadFailed)
        return 'notified'
      }
    } catch {
      // Reloading without a persistent cooldown could loop on the next page load.
      toast.error(loadFailed)
      return 'notified'
    }

    await activateWaitingWorker(deps.serviceWorker)

    if (activeWriteCount.value > 0) {
      toast.error(saveInProgress)
      return 'notified'
    }

    try {
      deps.sessionStorage.setItem(reloadTimestampKey, String(Date.now()))
    } catch {
      toast.error(loadFailed)
      return 'notified'
    }

    if (targetPath?.startsWith('/')) {
      const { pathname, search } = deps.location
      deps.history.replaceState(null, '', `${pathname}${search}#${targetPath}`)
    }
    deps.location.reload()
    return 'reloaded'
  } finally {
    reloading = false
  }
}

export function scheduleChunkRecovery(error: unknown, targetPath?: string, deps?: RecoveryDependencies): void {
  if (!isChunkLoadError(error)) return

  const pending = pendingPreloadErrors.get(error)
  if (targetPath !== undefined) {
    clearTimeout(pending)
    pendingPreloadErrors.delete(error)
    void recoverFromChunkError(targetPath, deps)
  } else if (pending === undefined) {
    // Let Vue Router receive the same rejection and supply its destination first.
    const timeout = setTimeout(() => {
      pendingPreloadErrors.delete(error)
      void recoverFromChunkError(undefined, deps)
    }, 0)
    pendingPreloadErrors.set(error, timeout)
  }
}
