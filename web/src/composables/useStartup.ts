import { inject, provide, type InjectionKey } from 'vue'
import type { QuoteRefreshRun } from '../api/quotes'
import { refreshAutomaticQuotesWithFollowUp } from './quoteRefresh'

async function refreshMarket(): Promise<QuoteRefreshRun> {
  const run = await refreshAutomaticQuotesWithFollowUp('all')
  if (!run) throw new Error('行情仍在更新，请稍后重试。')
  return run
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
