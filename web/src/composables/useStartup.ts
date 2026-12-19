import { inject, provide, type InjectionKey } from 'vue'
import { ApiError, clearReadCache } from '../api/client'
import { fetchQuoteStatus, refreshQuotes, type QuoteRefreshRun } from '../api/quotes'

async function refreshMarket(): Promise<QuoteRefreshRun> {
  try {
    return await refreshQuotes('all')
  } catch (error) {
    if (!(error instanceof ApiError && error.status === 409)) throw error
  }

  // 后台调度可能已抢先开始。等它结束后让各页面绕过旧的读取缓存。
  for (let attempt = 0; attempt < 30; attempt++) {
    const status = await fetchQuoteStatus()
    if (!status.isRunning) {
      clearReadCache()
      if (status.lastRun?.scope === 'all') return status.lastRun
      return refreshQuotes('all')
    }
    await new Promise(resolve => window.setTimeout(resolve, 2000))
  }
  throw new Error('行情仍在更新，请稍后重试。')
}

function createStartup() {
  let connected!: () => void
  const ready = new Promise<void>(resolve => { connected = resolve })
  let accepting = true
  let initialRead: Promise<unknown> | undefined
  let refresh: Promise<QuoteRefreshRun> | undefined
  return {
    finish() {
      accepting = false
      connected()
      return initialRead
    },
    async register(read: Promise<unknown>) {
      // 换页期间行情可能先于页面读取完成，保留本次任务供新页面跟进。
      const pending = refresh
      if (!accepting) {
        await read
        return () => pending
      }
      initialRead = read
      await Promise.all([ready, read])
      if (initialRead && initialRead !== read) return () => undefined
      return () => {
        refresh ??= refreshMarket().finally(() => { refresh = undefined })
        return refresh
      }
    }
  }
}

const key: InjectionKey<ReturnType<typeof createStartup>> = Symbol('startup')

export function provideStartup() {
  const startup = createStartup()
  provide(key, startup)
  return startup
}

export function useStartup() {
  return inject(key, null)
}
