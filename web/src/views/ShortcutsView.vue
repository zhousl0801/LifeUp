<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, shallowRef } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, getApiServiceUrl, resolveApiUrl } from '../api/client'
import { fetchQuickEntryStatus, type QuickEntryStatus } from '../api/quickEntry'
import LoadingState from '../components/LoadingState.vue'
import PageHeader from '../components/PageHeader.vue'
import { toast } from '../composables/useMessage'
import { navigateBack } from '../utils/navigation'

defineOptions({ name: 'ShortcutsView' })

type ShortcutId = 'screenshot' | 'apple-pay'

type StepSegment = string | { key: string }

interface ShortcutPresentation {
  id: ShortcutId
  title: string
  description: string
  steps: StepSegment[][]
}

const shortcutPresentations: readonly ShortcutPresentation[] = [
  {
    id: 'screenshot',
    title: '截屏记账',
    description: '轻点手机背面，确认后记账。',
    steps: [
      ['点「添加」，下载后在下载记录或「文件」中打开并导入。'],
      ['按提示填入服务地址和记账令牌。'],
      ['在「设置 → 辅助功能 → 触控 → 轻点背面」选择刚导入的截屏记账指令。']
    ]
  },
  {
    id: 'apple-pay',
    title: 'Apple Pay 记账',
    description: '刷卡后自动记账，无需确认。',
    steps: [
      ['点「添加」，下载后在下载记录或「文件」中打开并导入。'],
      ['按提示填入服务地址和记账令牌。'],
      ['在「快捷指令 → 自动化」新建「交易」自动化，选择银行卡和「立即运行」。'],
      [
        '新建空白自动化，添加「词典」，新增键 ',
        { key: 'amount' },
        ' 和 ',
        { key: 'merchant' },
        '（区分大小写），分别绑定交易变量「金额」和「商户」。'
      ],
      ['添加「运行快捷指令」，选择刚导入的 Apple Pay 记账指令，展开「输入」并选择上一步的「词典」。']
    ]
  }
]

const copyResetDelayMs = 2200

const router = useRouter()
const status = shallowRef<QuickEntryStatus | null>(null)
const loading = shallowRef(false)
const errorMessage = shallowRef('')
const copied = shallowRef(false)
const copyFailed = shallowRef(false)

let activeController: AbortController | null = null
let copyResetTimer: ReturnType<typeof setTimeout> | undefined

const serviceUrl = computed(() => getApiServiceUrl())

const shortcutCards = computed(() => {
  const templates = status.value?.templates ?? []

  return shortcutPresentations.map((preset) => {
    const matched = templates.find((item) => item.id === preset.id)
    const resolvedDownloadUrl = matched?.available && matched.signed
      ? resolveApiUrl(matched.downloadUrl)
      : ''

    return {
      ...preset,
      canInstall: Boolean(resolvedDownloadUrl),
      downloadUrl: resolvedDownloadUrl
    }
  })
})

const showUnavailableNote = computed(() =>
  status.value !== null && status.value.isReady === false
)

const copyButtonLabel = computed(() =>
  copied.value ? '已复制服务地址' : '复制服务地址'
)

function toUserFriendlyError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.kind === 'timeout') {
      return '请求超时，请检查网络后重试。'
    }

    if (error.kind === 'network') {
      return '网络异常，请检查网络后重试。'
    }
  }

  return '暂无法加载快捷指令，请稍后重试。'
}

function goBack(): void {
  navigateBack(router, { name: 'mine' })
}

async function loadStatus(): Promise<void> {
  activeController?.abort()
  const controller = new AbortController()
  activeController = controller
  loading.value = true
  errorMessage.value = ''

  try {
    const result = await fetchQuickEntryStatus(controller.signal)

    if (!controller.signal.aborted) {
      status.value = result
    }
  } catch (error) {
    if (!controller.signal.aborted) {
      errorMessage.value = toUserFriendlyError(error)
    }
  } finally {
    if (!controller.signal.aborted) {
      loading.value = false
    }
  }
}

async function copyServiceUrl(): Promise<void> {
  const url = serviceUrl.value

  if (!url) {
    toast.error('当前环境无法获取服务地址。')
    return
  }

  try {
    if (!navigator.clipboard?.writeText) {
      throw new Error('clipboard-unavailable')
    }

    await navigator.clipboard.writeText(url)
    copied.value = true
    copyFailed.value = false
    toast.success('服务地址已复制')

    if (copyResetTimer) {
      clearTimeout(copyResetTimer)
    }

    copyResetTimer = setTimeout(() => {
      copied.value = false
    }, copyResetDelayMs)
  } catch {
    copied.value = false
    copyFailed.value = true
    toast.error('无法自动复制，请手动复制下方地址。')
  }
}

onMounted(() => {
  void loadStatus()
})

onBeforeUnmount(() => {
  activeController?.abort()

  if (copyResetTimer) {
    clearTimeout(copyResetTimer)
  }
})
</script>

<template>
  <main class="page shortcuts-page">
    <PageHeader title="快捷指令自动记账" back @back="goBack" />

    <section class="shortcuts-section" aria-label="快捷指令列表">
      <LoadingState v-if="loading && !status" variant="list" :rows="2" label="正在加载快捷指令…" />

      <div v-else-if="errorMessage && !status" class="shortcuts-card error-card" role="alert">
        <p class="error-text">{{ errorMessage }}</p>
        <button type="button" class="secondary-button retry-button" @click="loadStatus">
          重新加载
        </button>
      </div>

      <template v-else-if="status">
        <p v-if="showUnavailableNote" class="availability-note" role="status">
          当前暂未开启快捷记账，开启后即可使用。
        </p>

        <div class="shortcuts-list">
          <article v-for="card in shortcutCards" :key="card.id" class="shortcuts-card">
            <div class="card-head">
              <h2 class="card-title">{{ card.title }}</h2>
              <a
                v-if="card.canInstall"
                class="action-primary card-action"
                :href="card.downloadUrl"
                :aria-label="`添加${card.title}快捷指令`"
              >
                添加
              </a>
              <button
                v-else
                type="button"
                class="secondary-button card-action"
                disabled
                :aria-label="`${card.title}暂不可用`"
              >
                暂不可用
              </button>
            </div>

            <p class="card-desc">{{ card.description }}</p>

            <details class="ui-disclosure setup-disclosure">
              <summary class="setup-summary">如何设置</summary>
              <div class="setup-body">
                <ol class="setup-steps">
                  <li v-for="(step, index) in card.steps" :key="index" class="setup-step">
                    <template v-for="(segment, segmentIndex) in step" :key="segmentIndex">
                      <code v-if="typeof segment !== 'string'" class="setup-key">{{ segment.key }}</code>
                      <template v-else>{{ segment }}</template>
                    </template>
                  </li>
                </ol>
              </div>
            </details>
          </article>
        </div>
      </template>
    </section>

    <section class="shortcuts-footer" aria-label="导入与隐私说明">
      <p class="footer-hint">导入时需填写地址和记账令牌。</p>
      <button
        type="button"
        class="secondary-button copy-button"
        :disabled="!serviceUrl"
        @click="copyServiceUrl"
      >
        {{ copyButtonLabel }}
      </button>

      <div v-if="copyFailed && serviceUrl" class="manual-copy" role="status">
        <p class="manual-copy-hint">无法自动复制，请长按或选中下方地址手动复制。</p>
        <p class="service-url" aria-label="服务地址">{{ serviceUrl }}</p>
      </div>

      <p class="privacy-footnote">截图留在手机上，识别出的文字经脱敏后交给 DeepSeek 分类。</p>
    </section>
  </main>
</template>

<style scoped>
.shortcuts-section {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.availability-note {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.shortcuts-list {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.shortcuts-card {
  padding: var(--space-4) var(--space-4) var(--space-2);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.card-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: var(--space-3);
}

.card-title {
  margin: 0;
  min-width: 0;
  color: var(--color-text-primary);
  font-size: var(--text-headline);
  font-weight: 600;
  line-height: var(--leading-tight);
}

.card-action {
  display: inline-flex;
  justify-content: center;
  align-items: center;
  flex: 0 0 auto;
  box-sizing: border-box;
  min-width: 72px;
  min-height: var(--touch-target);
  padding: 0 var(--space-4);
  font-size: var(--text-subhead);
  font-weight: 600;
  text-decoration: none;
  white-space: nowrap;
}

.card-desc {
  margin: var(--space-2) 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.setup-disclosure {
  margin-top: var(--space-3);
  border-top: 1px solid var(--color-border-subtle);
}

.setup-summary {
  padding: var(--space-1) 0;
  font-weight: 500;
}

.setup-body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-1) 0 var(--space-3);
}

.setup-steps {
  display: grid;
  gap: var(--space-2);
  margin: 0;
  padding-left: 18px;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.setup-step {
  overflow-wrap: anywhere;
}

.setup-key {
  padding: 1px var(--space-1);
  border-radius: var(--radius-tag);
  background: var(--color-bg-subtle);
  color: var(--color-text-primary);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: var(--text-caption);
}

.error-card {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding-bottom: var(--space-4);
}

.error-text {
  margin: 0;
  color: var(--color-error);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.retry-button {
  width: 100%;
  min-height: var(--touch-target);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.shortcuts-footer {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  margin-top: var(--space-5);
}

.footer-hint {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.copy-button {
  width: 100%;
  min-height: var(--touch-target);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.manual-copy {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.manual-copy-hint {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-normal);
}

.service-url {
  margin: 0;
  color: var(--color-text-primary);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
  overflow-wrap: anywhere;
  user-select: all;
}

.privacy-footnote {
  margin: var(--space-1) 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-relaxed);
  overflow-wrap: anywhere;
}
</style>
