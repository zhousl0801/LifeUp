import { flushPromises, mount } from '@vue/test-utils'
import { nextTick } from 'vue'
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

const forbiddenOpsTerms = [
  '服务端状态',
  '预览签名密钥',
  '独立令牌',
  '模型密钥',
  '调用限流',
  '次/分',
  '次/天',
  'QuickEntry__',
  '已签名',
  '未签名',
  '部分已签名',
  '签名版',
  'shortcuts sign',
  'npm run build:api',
  'wwwroot',
  'web/public',
  'docs/operations',
  'iPhone快捷指令自动记账配置指南',
  '.unsigned.shortcut',
  '.shortcut',
  'requestId',
  'transactionId',
  'OCR',
  'sk-'
]

function expectNoOpsLeak(view: ReturnType<typeof mount>): void {
  const text = view.text()
  const html = view.html()

  for (const term of forbiddenOpsTerms) {
    expect(text).not.toContain(term)
    expect(html).not.toContain(term)
  }
}

beforeEach(() => {
  vi.clearAllMocks()
  mocks.fetchStatus.mockResolvedValue(structuredClone(unconfiguredStatus))
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllEnvs()
  vi.restoreAllMocks()
})

test('renders concise two-card layout, hides ops details, disables unsigned/unavailable items, and keeps disclosures collapsed independently', async () => {
  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).toContain('快捷指令自动记账')
  expect(view.text()).toContain('当前暂未开启快捷记账，开启后即可使用。')
  expect(view.text()).toContain('截屏记账')
  expect(view.text()).toContain('轻点手机背面，确认后记账。')
  expect(view.text()).toContain('Apple Pay 记账')
  expect(view.text()).toContain('刷卡后自动记账，无需确认。')
  expect(view.text()).toContain('导入时需填写地址和记账令牌。')
  expect(view.text()).toContain('截图留在手机上，识别出的文字经脱敏后交给 DeepSeek 分类。')

  expect(view.findAll('a')).toHaveLength(0)
  const disabledButtons = view.findAll('button.card-action')
  expect(disabledButtons).toHaveLength(2)
  expect(disabledButtons[0]!.attributes('disabled')).toBeDefined()
  expect(disabledButtons[0]!.text()).toBe('暂不可用')
  expect(disabledButtons[1]!.attributes('disabled')).toBeDefined()
  expect(disabledButtons[1]!.text()).toBe('暂不可用')

  expect(view.find('.service-url').exists()).toBe(false)

  const disclosures = view.findAll('details.setup-disclosure')
  expect(disclosures).toHaveLength(2)
  expect(disclosures[0]!.attributes('open')).toBeUndefined()
  expect(disclosures[1]!.attributes('open')).toBeUndefined()
  expect(disclosures[0]!.find('summary').text()).toBe('如何设置')
  expect(disclosures[1]!.find('summary').text()).toBe('如何设置')

  const firstDetails = disclosures[0]!.element as HTMLDetailsElement
  const secondDetails = disclosures[1]!.element as HTMLDetailsElement
  firstDetails.open = true
  expect(firstDetails.open).toBe(true)
  expect(secondDetails.open).toBe(false)
  expect(disclosures[0]!.text()).toContain('轻点背面')
  expect(disclosures[0]!.text()).toContain('选择刚导入的截屏记账指令')
  expect(disclosures[0]!.text()).not.toContain('敲背面截屏即时记')

  secondDetails.open = true
  expect(secondDetails.open).toBe(true)
  const applePayText = disclosures[1]!.text()
  const applePaySteps = disclosures[1]!.findAll('.setup-step').map((item) => item.text())
  expect(applePaySteps).toHaveLength(5)
  expect(applePaySteps[2]).toContain('交易')
  expect(applePaySteps[2]).toContain('银行卡')
  expect(applePaySteps[2]).toContain('立即运行')
  expect(applePaySteps[3]).toContain('新建空白自动化')
  expect(applePaySteps[3]).toContain('词典')
  expect(applePaySteps[3]).toContain('amount')
  expect(applePaySteps[3]).toContain('merchant')
  expect(applePaySteps[3]).toContain('区分大小写')
  expect(applePaySteps[3]).toContain('金额')
  expect(applePaySteps[3]).toContain('商户')
  expect(applePaySteps[4]).toContain('运行快捷指令')
  expect(applePaySteps[4]).toContain('选择刚导入的 Apple Pay 记账指令')
  expect(applePaySteps[4]).toContain('输入')
  expect(applePaySteps[4]).toContain('上一步的「词典」')
  expect(applePayText).not.toContain('Apple Pay 自动直记')
  expect(disclosures[1]!.find('.setup-note').exists()).toBe(false)
  expect(applePayText.match(/\bamount\b/g)).toHaveLength(1)
  expect(applePayText.match(/\bmerchant\b/g)).toHaveLength(1)

  expectNoOpsLeak(view)
  view.unmount()
})

test('prioritizes signed links when available, orders screenshot before apple-pay, and keeps clean normal state', async () => {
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
        ...structuredClone(unconfiguredStatus.templates[1]),
        fileName: 'lifeup-apple-pay-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.shortcut',
        available: true,
        signed: true,
        unsignedAvailable: true,
        unsignedDownloadUrl: '/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut'
      },
      {
        ...structuredClone(unconfiguredStatus.templates[0]),
        fileName: 'lifeup-screenshot-quick-entry.shortcut',
        downloadUrl: '/shortcuts/lifeup-screenshot-quick-entry.shortcut',
        available: true,
        signed: true
      }
    ]
  })

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.find('.availability-note').exists()).toBe(false)
  expect(view.findAll('.card-title').map((item) => item.text())).toEqual(['截屏记账', 'Apple Pay 记账'])

  const links = view.findAll('a.action-primary')
  expect(links).toHaveLength(2)
  expect(links[0]!.text()).toBe('添加')
  expect(links[0]!.attributes('href')).toBe('/shortcuts/lifeup-screenshot-quick-entry.shortcut')
  expect(links[0]!.attributes('download')).toBeUndefined()
  expect(links[1]!.text()).toBe('添加')
  expect(links[1]!.attributes('href')).toBe('/shortcuts/lifeup-apple-pay-quick-entry.shortcut')
  expect(links[1]!.attributes('download')).toBeUndefined()

  expect(view.text()).not.toContain('未配置')
  expect(view.text()).not.toContain('已就绪')
  expect(view.text()).not.toContain('暂不可用')

  for (const term of forbiddenOpsTerms.filter((item) => item !== '.shortcut')) {
    expect(view.text()).not.toContain(term)
    expect(view.html()).not.toContain(term)
  }
  expect(view.html()).not.toContain('.unsigned.shortcut')
  expect(view.html()).not.toContain('QuickEntry__')
  view.unmount()
})

test('allows only signed template download when the other template is unsigned or lacks a safe url', async () => {
  mocks.fetchStatus.mockResolvedValueOnce({
    ...structuredClone(unconfiguredStatus),
    enabled: true,
    tokenConfigured: true,
    previewSigningKeyConfigured: true,
    modelConfigured: true,
    isReady: true,
    message: '快捷指令自动记账已就绪。',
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

  const links = view.findAll('a')
  expect(links).toHaveLength(1)
  expect(links[0]!.attributes('href')).toBe('/shortcuts/lifeup-screenshot-quick-entry.shortcut')
  expect(links[0]!.attributes('download')).toBeUndefined()

  const disabledButtons = view.findAll('button.card-action')
  expect(disabledButtons).toHaveLength(1)
  expect(disabledButtons[0]!.attributes('disabled')).toBeDefined()
  expect(disabledButtons[0]!.text()).toBe('暂不可用')
  expect(view.html()).not.toContain('.unsigned.shortcut')
  expect(view.text()).not.toContain('部分已签名')
  view.unmount()
})

test('treats signed template with empty or unsafe download url as unavailable', async () => {
  mocks.fetchStatus.mockResolvedValueOnce({
    ...structuredClone(unconfiguredStatus),
    isReady: true,
    templates: [
      {
        ...structuredClone(unconfiguredStatus.templates[0]),
        downloadUrl: '',
        available: true,
        signed: true
      },
      {
        ...structuredClone(unconfiguredStatus.templates[1]),
        downloadUrl: 'javascript:alert(1)',
        available: true,
        signed: true
      }
    ]
  })

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.findAll('a')).toHaveLength(0)
  expect(view.findAll('button.card-action[disabled]')).toHaveLength(2)
  view.unmount()
})

test('shows loading feedback, hides raw server errors, supports retry, and handles clipboard copy success and fallback', async () => {
  vi.useFakeTimers()

  let resolveInitial: ((value: typeof unconfiguredStatus) => void) | undefined
  mocks.fetchStatus.mockImplementationOnce(
    () => new Promise((resolve) => {
      resolveInitial = resolve
    })
  )

  const loadingView = mount(ShortcutsView)
  await nextTick()
  expect(loadingView.find('[role="status"][aria-busy="true"]').attributes('aria-label')).toBe('正在加载快捷指令…')
  resolveInitial?.(structuredClone(unconfiguredStatus))
  await flushPromises()
  loadingView.unmount()
  mocks.fetchStatus.mockClear()

  const writeText = vi.fn().mockResolvedValue(undefined)
  Object.defineProperty(navigator, 'clipboard', {
    value: { writeText },
    configurable: true
  })

  mocks.fetchStatus
    .mockRejectedValueOnce(new ApiError(503, 'QuickEntry__IngestToken missing / internal stack trace'))
    .mockRejectedValueOnce(new ApiError(0, '请求超时 raw detail', 'timeout'))
    .mockRejectedValueOnce(new ApiError(0, '网络失败 raw detail', 'network'))
    .mockResolvedValueOnce(structuredClone(unconfiguredStatus))

  const view = mount(ShortcutsView)
  await flushPromises()

  expect(view.text()).not.toContain('QuickEntry__IngestToken')
  expect(view.text()).not.toContain('internal stack trace')
  expect(view.text()).toContain('暂无法加载快捷指令，请稍后重试。')

  await view.find('.retry-button').trigger('click')
  await flushPromises()
  expect(view.text()).not.toContain('raw detail')
  expect(view.text()).toContain('请求超时，请检查网络后重试。')

  await view.find('.retry-button').trigger('click')
  await flushPromises()
  expect(view.text()).not.toContain('raw detail')
  expect(view.text()).toContain('网络异常，请检查网络后重试。')

  await view.find('.retry-button').trigger('click')
  await flushPromises()

  expect(mocks.fetchStatus).toHaveBeenCalledTimes(4)
  const copyButton = view.find('.copy-button')
  await copyButton.trigger('click')
  await flushPromises()

  expect(writeText).toHaveBeenCalledWith(window.location.origin)
  expect(copyButton.text()).toBe('已复制服务地址')
  expect(view.find('.service-url').exists()).toBe(false)

  vi.advanceTimersByTime(2300)
  await flushPromises()
  expect(copyButton.text()).toBe('复制服务地址')

  writeText.mockRejectedValueOnce(new Error('permission denied'))
  await copyButton.trigger('click')
  await flushPromises()

  expect(view.text()).toContain('无法自动复制，请长按或选中下方地址手动复制。')
  expect(view.find('.service-url').text()).toBe(window.location.origin)

  Object.defineProperty(navigator, 'clipboard', {
    value: undefined,
    configurable: true
  })
  await copyButton.trigger('click')
  await flushPromises()

  expect(view.find('.service-url').text()).toBe(window.location.origin)
  view.unmount()
})

test('aborts in-flight status request on unmount and navigates back to mine when no history exists', async () => {
  let capturedSignal: AbortSignal | undefined
  mocks.fetchStatus.mockImplementationOnce((signal?: AbortSignal) => {
    capturedSignal = signal
    return new Promise(() => {})
  })

  const view = mount(ShortcutsView)
  await view.find('.back-button').trigger('click')
  expect(mocks.push).toHaveBeenCalledWith({ name: 'mine' })

  view.unmount()
  expect(capturedSignal?.aborted).toBe(true)
})

test.each([
  {
    name: 'same-origin root',
    envBaseUrl: '',
    expectedServiceUrl: () => window.location.origin,
    expectedFetchUrl: '/api/ingest/quick-entry/status',
    expectedSignedHref: '/shortcuts/lifeup-screenshot-quick-entry.shortcut'
  },
  {
    name: 'independent origin with trailing slash',
    envBaseUrl: 'https://api.example.test/',
    expectedServiceUrl: () => 'https://api.example.test',
    expectedFetchUrl: 'https://api.example.test/api/ingest/quick-entry/status',
    expectedSignedHref: 'https://api.example.test/shortcuts/lifeup-screenshot-quick-entry.shortcut'
  },
  {
    name: 'independent origin with subpath',
    envBaseUrl: 'https://api.example.test/lifeup/',
    expectedServiceUrl: () => 'https://api.example.test/lifeup',
    expectedFetchUrl: 'https://api.example.test/lifeup/api/ingest/quick-entry/status',
    expectedSignedHref: 'https://api.example.test/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut'
  },
  {
    name: 'same-origin subpath',
    envBaseUrl: '/lifeup/',
    expectedServiceUrl: () => `${window.location.origin}/lifeup`,
    expectedFetchUrl: '/lifeup/api/ingest/quick-entry/status',
    expectedSignedHref: '/lifeup/shortcuts/lifeup-screenshot-quick-entry.shortcut'
  }
])('follows VITE_API_BASE_URL for $name across status fetch, signed download link, copy, and manual fallback', async ({
  envBaseUrl,
  expectedServiceUrl,
  expectedFetchUrl,
  expectedSignedHref
}) => {
  vi.resetModules()
  vi.stubEnv('VITE_API_BASE_URL', envBaseUrl)
  vi.doUnmock('../api/quickEntry')
  vi.doUnmock('../api/client')

  const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('denied'))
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

  try {
    const { default: IsolatedShortcutsView } = await import('./ShortcutsView.vue')
    const view = mount(IsolatedShortcutsView)
    await flushPromises()

    expect(fetchSpy).toHaveBeenCalledWith(expectedFetchUrl, expect.anything())

    const signedLinks = view.findAll('a')
    expect(signedLinks).toHaveLength(1)
    const signedHref = signedLinks[0]!.attributes('href')
    expect(signedHref).toBe(expectedSignedHref)
    expect(signedLinks[0]!.attributes('download')).toBeUndefined()
    expect(new URL(signedHref!, window.location.href).href).toBe(new URL(expectedSignedHref, window.location.href).href)
    expect(view.html()).not.toContain('.unsigned.shortcut')

    await view.find('.copy-button').trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith(expectedServiceUrl())
    expect(view.find('.service-url').exists()).toBe(false)

    await view.find('.copy-button').trigger('click')
    await flushPromises()
    expect(view.find('.service-url').text()).toBe(expectedServiceUrl())

    view.unmount()
  } finally {
    vi.doMock('../api/quickEntry', () => ({
      fetchQuickEntryStatus: mocks.fetchStatus
    }))
  }
})
