import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { ApiError } from '../api/client'
import ShortcutsView from './ShortcutsView.vue'

const mocks = vi.hoisted(() => ({
  fetchStatus: vi.fn(),
  push: vi.fn(),
  back: vi.fn()
}))

vi.mock('vue-router', () => ({
  useRouter: () => ({
    push: mocks.push,
    back: mocks.back,
    options: { history: { state: {} } }
  })
}))

vi.mock('../api/quickEntry', () => ({
  fetchQuickEntryStatus: mocks.fetchStatus
}))

const unconfiguredStatus = {
  enabled: false,
  tokenConfigured: false,
  previewSigningKeyConfigured: false,
  modelConfigured: false,
  isReady: false,
  message: '快捷指令自动记账未就绪，请在服务端配置：QuickEntry__Enabled=true、QuickEntry__IngestToken、QuickEntry__PreviewSigningKey、QuickEntry__ModelApiKey。',
  maxTextLength: 4000,
  maxRequestsPerMinute: 10,
  maxRequestsPerDay: 100,
  templates: [
    {
      id: 'screenshot',
      title: '敲背面截屏即时记',
      description: '截屏后本地 OCR（不存相册），预览确认、改分类或取消后再提交。',
      fileName: 'lifeup-screenshot-quick-entry.unsigned.shortcut',
      downloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
      available: true,
      signed: false,
      signedFileName: 'lifeup-screenshot-quick-entry.shortcut',
      unsignedFileName: 'lifeup-screenshot-quick-entry.unsigned.shortcut',
      unsignedAvailable: true,
      unsignedDownloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut'
    },
    {
      id: 'apple-pay',
      title: 'Apple Pay 自动直记',
      description: '由「交易」自动化传入金额与商户（可选 requestId / transactionId），缺失跳过，结果直接弹窗展示。',
      fileName: 'lifeup-apple-pay-quick-entry.shortcut',
      downloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.shortcut',
      available: false,
      signed: false,
      signedFileName: 'lifeup-apple-pay-quick-entry.shortcut',
      unsignedFileName: 'lifeup-apple-pay-quick-entry.unsigned.shortcut',
      unsignedAvailable: false,
      unsignedDownloadUrl: null
    }
  ]
}

beforeEach(() => {
  vi.clearAllMocks()
  mocks.fetchStatus.mockResolvedValue(structuredClone(unconfiguredStatus))
})

afterEach(() => {
  vi.unstubAllEnvs()
  vi.restoreAllMocks()
})

test('shows honest unconfigured state, preview signing key status, unsigned downgrade hint, unavailable template, and no secrets', async () => {
  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).toContain('快捷指令自动记账')
  expect(view.text()).toContain('未配置')
  expect(view.text()).toContain('预览签名密钥')
  expect(view.text()).toContain('QuickEntry__Enabled=true')
  expect(view.text()).toContain('QuickEntry__PreviewSigningKey')
  expect(view.text()).toContain('10 次/分 · 100 次/天')
  expect(view.text()).toContain('未签名')
  expect(view.text()).toContain('下载未签名模板')
  expect(view.text()).toContain('未检测到签名版（lifeup-screenshot-quick-entry.shortcut）')
  expect(view.find('a[href="/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut"]').exists()).toBe(true)
  expect(view.text()).toContain('模板未就绪（请放置 lifeup-apple-pay-quick-entry.shortcut）')
  expect(view.text()).not.toContain('sk-')
  view.unmount()
})

test('prioritizes signed templates per item when available and hides sign box when all signed', async () => {
  mocks.fetchStatus.mockResolvedValueOnce({
    ...structuredClone(unconfiguredStatus),
    enabled: true,
    tokenConfigured: true,
    previewSigningKeyConfigured: true,
    modelConfigured: true,
    isReady: true,
    message: '快捷指令自动记账已就绪，可通过独立令牌调用。',
    templates: [
      {
        ...structuredClone(unconfiguredStatus.templates[0]),
        fileName: 'lifeup-screenshot-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
        available: true,
        signed: true
      },
      {
        ...structuredClone(unconfiguredStatus.templates[1]),
        fileName: 'lifeup-apple-pay-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.shortcut',
        available: true,
        signed: true,
        unsignedAvailable: true,
        unsignedDownloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
      }
    ]
  })

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).toContain('已就绪')
  expect(view.text()).toContain('已签名')
  expect(view.findAll('a.action-primary')).toHaveLength(2)
  expect(view.find('a[href="/shortcuts/lifeup-screenshot-quick-entry.shortcut"]').attributes('download')).toBeUndefined()
  expect(view.find('a[href="/shortcuts/lifeup-apple-pay-quick-entry.shortcut"]').attributes('download')).toBeUndefined()
  expect(view.text()).not.toContain('未检测到签名版')
  expect(view.find('.sign-box').exists()).toBe(false)
  view.unmount()
})

test('shows partial signed state when only one template is signed', async () => {
  mocks.fetchStatus.mockResolvedValueOnce({
    ...structuredClone(unconfiguredStatus),
    enabled: true,
    tokenConfigured: true,
    previewSigningKeyConfigured: true,
    modelConfigured: true,
    isReady: true,
    message: '快捷指令自动记账已就绪，可通过独立令牌调用。',
    templates: [
      {
        ...structuredClone(unconfiguredStatus.templates[0]),
        fileName: 'lifeup-screenshot-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
        available: true,
        signed: true
      },
      {
        ...structuredClone(unconfiguredStatus.templates[1]),
        fileName: 'lifeup-apple-pay-quick-entry.unsigned.shortcut',
        downloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut',
        available: true,
        signed: false,
        unsignedAvailable: true,
        unsignedDownloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
      }
    ]
  })

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).toContain('部分已签名')
  expect(view.text()).toContain('直接添加签名版')
  expect(view.text()).toContain('下载未签名模板')
  expect(view.find('.sign-box').exists()).toBe(true)
  expect(view.text()).toContain('lifeup-apple-pay-quick-entry.shortcut')
  view.unmount()
})

test('copies current service origin and supports retry on fetch failure', async () => {
  const writeText = vi.fn().mockResolvedValue(undefined)
  Object.defineProperty(navigator, 'clipboard', {
    value: { writeText },
    configurable: true
  })

  mocks.fetchStatus
    .mockRejectedValueOnce(new ApiError(503, '服务暂不可用'))
    .mockResolvedValueOnce(structuredClone(unconfiguredStatus))

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).toContain('服务暂不可用')
  await view.find('.retry-button').trigger('click')
  await flushPromises()

  expect(mocks.fetchStatus).toHaveBeenCalledTimes(2)
  const copyButton = view.find('.copy-button')
  await copyButton.trigger('click')
  await flushPromises()

  expect(writeText).toHaveBeenCalledWith(window.location.origin)
  expect(copyButton.text()).toContain('已复制服务地址')
  view.unmount()
})

test.each([
  {
    name: 'same-origin root',
    envBaseUrl: '',
    expectedServiceUrl: () => window.location.origin,
    expectedFetchUrl: '/api/ingest/quick-entry/status',
    expectedSignedHref: '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    expectedFallbackHref: '/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
    expectedUnsignedHref: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
  },
  {
    name: 'independent origin with trailing slash',
    envBaseUrl: 'https://api.example.test/',
    expectedServiceUrl: () => 'https://api.example.test',
    expectedFetchUrl: 'https://api.example.test/api/ingest/quick-entry/status',
    expectedSignedHref: 'https://api.example.test/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    expectedFallbackHref: 'https://api.example.test/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
    expectedUnsignedHref: 'https://api.example.test/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
  },
  {
    name: 'independent origin with subpath',
    envBaseUrl: 'https://api.example.test/lifeup/',
    expectedServiceUrl: () => 'https://api.example.test/lifeup',
    expectedFetchUrl: 'https://api.example.test/lifeup/api/ingest/quick-entry/status',
    expectedSignedHref: 'https://api.example.test/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    expectedFallbackHref: 'https://api.example.test/lifeup/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
    expectedUnsignedHref: 'https://api.example.test/lifeup/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
  },
  {
    name: 'same-origin subpath',
    envBaseUrl: '/lifeup/',
    expectedServiceUrl: () => `${window.location.origin}/lifeup`,
    expectedFetchUrl: '/lifeup/api/ingest/quick-entry/status',
    expectedSignedHref: '/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut',
    expectedFallbackHref: '/lifeup/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut',
    expectedUnsignedHref: '/lifeup/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
  }
])('follows VITE_API_BASE_URL for $name across status fetch, service URL, and signed/unsigned download links', async ({
  envBaseUrl,
  expectedServiceUrl,
  expectedFetchUrl,
  expectedSignedHref,
  expectedFallbackHref,
  expectedUnsignedHref
}) => {
  vi.resetModules()
  vi.stubEnv('VITE_API_BASE_URL', envBaseUrl)
  vi.doUnmock('../api/quickEntry')
  vi.doUnmock('../api/client')

  const writeText = vi.fn().mockResolvedValue(undefined)
  Object.defineProperty(navigator, 'clipboard', {
    value: { writeText },
    configurable: true
  })

  const payload = {
    ...structuredClone(unconfiguredStatus),
    enabled: true,
    tokenConfigured: true,
    previewSigningKeyConfigured: true,
    modelConfigured: true,
    isReady: true,
    message: '快捷指令自动记账已就绪，可通过独立令牌调用。',
    templates: [
      {
        ...structuredClone(unconfiguredStatus.templates[0]),
        fileName: 'lifeup-screenshot-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
        available: true,
        signed: true,
        unsignedAvailable: true,
        unsignedDownloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut'
      },
      {
        ...structuredClone(unconfiguredStatus.templates[1]),
        fileName: 'lifeup-apple-pay-quick-entry.unsigned.shortcut',
        downloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut',
        available: true,
        signed: false,
        unsignedAvailable: true,
        unsignedDownloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
      }
    ]
  }
  const fetchSpy = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify(payload), { status: 200 }))

  const { default: IsolatedShortcutsView } = await import('./ShortcutsView.vue')
  const view = mount(IsolatedShortcutsView)
  await flushPromises()

  expect(fetchSpy).toHaveBeenCalledWith(expectedFetchUrl, expect.anything())
  expect(view.find('.service-url').text()).toBe(expectedServiceUrl())

  const signedHref = view.find('a.action-primary').attributes('href')
  const fallbackHref = view.find('a.template-fallback-link').attributes('href')
  const unsignedHref = view.find('a.action-secondary').attributes('href')

  expect(signedHref).toBe(expectedSignedHref)
  expect(fallbackHref).toBe(expectedFallbackHref)
  expect(unsignedHref).toBe(expectedUnsignedHref)

  expect(new URL(signedHref!, window.location.href).href).toBe(new URL(expectedSignedHref, window.location.href).href)
  expect(new URL(fallbackHref!, window.location.href).href).toBe(new URL(expectedFallbackHref, window.location.href).href)
  expect(new URL(unsignedHref!, window.location.href).href).toBe(new URL(expectedUnsignedHref, window.location.href).href)

  await view.find('.copy-button').trigger('click')
  await flushPromises()
  expect(writeText).toHaveBeenCalledWith(expectedServiceUrl())

  view.unmount()
  vi.doMock('../api/quickEntry', () => ({
    fetchQuickEntryStatus: mocks.fetchStatus
  }))
})
