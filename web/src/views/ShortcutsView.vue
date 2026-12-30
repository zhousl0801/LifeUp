<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, shallowRef } from 'vue'
import { useRouter } from 'vue-router'
import { getApiErrorMessage, getApiServiceUrl, resolveApiUrl } from '../api/client'
import { fetchQuickEntryStatus, type QuickEntryStatus, type QuickEntryTemplateStatus } from '../api/quickEntry'
import LoadingState from '../components/LoadingState.vue'
import PageHeader from '../components/PageHeader.vue'
import { toast } from '../composables/useMessage'
import { navigateBack } from '../utils/navigation'

defineOptions({ name: 'ShortcutsView' })

const router = useRouter()
const status = shallowRef<QuickEntryStatus | null>(null)
const loading = shallowRef(false)
const errorMessage = shallowRef('')
const copied = shallowRef(false)

let activeController: AbortController | null = null
let copyResetTimer: ReturnType<typeof setTimeout> | undefined

const serviceUrl = computed(() => getApiServiceUrl())

const resolvedTemplates = computed(() =>
  (status.value?.templates ?? []).map((template) => ({
    ...template,
    resolvedDownloadUrl: resolveApiUrl(template.downloadUrl),
    resolvedUnsignedDownloadUrl: template.unsignedDownloadUrl
      ? resolveApiUrl(template.unsignedDownloadUrl)
      : ''
  }))
)

const configItems = computed(() => {
  const current = status.value

  if (!current) {
    return []
  }

  return [
    {
      label: '服务端开关',
      value: current.enabled ? '已启用' : '未启用',
      ready: current.enabled,
      wide: false
    },
    {
      label: '独立令牌',
      value: current.tokenConfigured ? '已配置' : '未配置',
      ready: current.tokenConfigured,
      wide: false
    },
    {
      label: '预览签名密钥',
      value: current.previewSigningKeyConfigured ? '已配置' : '未配置',
      ready: current.previewSigningKeyConfigured,
      wide: false
    },
    {
      label: '模型密钥',
      value: current.modelConfigured ? '已配置' : '未配置',
      ready: current.modelConfigured,
      wide: false
    },
    {
      label: '调用限流',
      value: `${current.maxRequestsPerMinute} 次/分 · ${current.maxRequestsPerDay} 次/天`,
      ready: true,
      wide: true
    }
  ]
})

const badgeLabel = computed(() => {
  if (!status.value) {
    return ''
  }

  return status.value.isReady ? '已就绪' : '未配置'
})

const badgeClass = computed(() => ({
  'status-badge': true,
  'status-badge--ready': status.value?.isReady === true,
  'status-badge--pending': status.value?.isReady !== true
}))

const templateSummary = computed(() => {
  const templates = status.value?.templates ?? []

  if (templates.length === 0) {
    return { label: '待检查', ready: false }
  }

  const signedCount = templates.filter((item) => item.available && item.signed).length

  if (signedCount === templates.length) {
    return { label: '已签名', ready: true }
  }

  if (signedCount > 0) {
    return { label: '部分已签名', ready: false }
  }

  const anyAvailable = templates.some((item) => item.available)
  return { label: anyAvailable ? '未签名' : '未就绪', ready: false }
})

const templateSummaryClass = computed(() => ({
  'card-tag': true,
  'card-tag--ready': templateSummary.value.ready
}))

const unsignedTemplates = computed(() =>
  (status.value?.templates ?? []).filter((item) => !item.signed)
)

const showSignGuide = computed(() => unsignedTemplates.value.length > 0)

const signCommand = computed(() => {
  const targets = unsignedTemplates.value.length > 0
    ? unsignedTemplates.value
    : status.value?.templates ?? []

  if (targets.length === 0) {
    return `shortcuts sign --mode anyone \\
  --input web/public/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut \\
  --output web/public/shortcuts/lifeup-screenshot-quick-entry.shortcut`
  }

  return targets
    .map((item) => `shortcuts sign --mode anyone \\\n  --input web/public/shortcuts/${item.unsignedFileName} \\\n  --output web/public/shortcuts/${item.signedFileName}`)
    .join('\n\n')
})

const bindingSteps = computed(() => {
  const stepTwo = unsignedTemplates.value.length === 0 && (status.value?.templates.length ?? 0) > 0
    ? '点击上方「直接添加签名版」获取 .shortcut 文件，在 Safari 下载管理器或「文件」中轻点即可添加到 iPhone「快捷指令」。'
    : '已签名的模板会优先显示「直接添加签名版」；未签名时可下载 .unsigned.shortcut 在 Mac 本地签名后，放入约定目录（web/public/shortcuts/ 并执行 npm run build:api，或直接放入宿主 wwwroot/shortcuts/），也可直接隔空投送导入 iPhone。'

  return [
    '在服务端环境变量中配置开关（QuickEntry__Enabled=true）、独立令牌（QuickEntry__IngestToken）、独立预览签名密钥（QuickEntry__PreviewSigningKey，不能与独立令牌相同）与模型密钥（QuickEntry__ModelApiKey）。网页与模板中均不包含任何密钥。',
    stepTwo,
    '导入时按提示填入上方复制的「当前服务地址」（不带结尾斜杠，不含 /api；若部署在子路径下需保留基础路径）与服务端配置的独立令牌。',
    '在 iPhone「设置 → 辅助功能 → 触控 → 轻点背面」绑定「敲背面截屏即时记」；在「快捷指令 → 自动化 → 交易」中把金额与商户组成词典（amount / merchant，可选 requestId / transactionId）传入「Apple Pay 自动直记」。'
  ]
})

function templateBadgeLabel(template: QuickEntryTemplateStatus): string {
  if (!template.available) {
    return '未就绪'
  }

  return template.signed ? '已签名' : '未签名'
}

function templateBadgeClass(template: QuickEntryTemplateStatus): Record<string, boolean> {
  return {
    'template-badge': true,
    'template-badge--signed': template.available && template.signed,
    'template-badge--unsigned': !template.available || !template.signed
  }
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
      errorMessage.value = getApiErrorMessage(error, '暂无法读取快捷指令服务状态，请重试。')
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
    toast.success('服务地址已复制')

    if (copyResetTimer) {
      clearTimeout(copyResetTimer)
    }

    copyResetTimer = setTimeout(() => {
      copied.value = false
    }, 2200)
  } catch {
    toast.error('无法自动复制，请长按上方地址手动复制。')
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

    <section class="shortcuts-card">
      <div class="card-head">
        <h2 class="card-title">服务端状态</h2>
        <span v-if="status" :class="badgeClass">{{ badgeLabel }}</span>
      </div>

      <LoadingState v-if="loading && !status" label="正在检查服务配置…" />

      <div v-else-if="errorMessage && !status" class="error-block" role="alert">
        <p class="error-text">{{ errorMessage }}</p>
        <button type="button" class="action-secondary retry-button" @click="loadStatus">重新检查</button>
      </div>

      <template v-else-if="status">
        <p :class="['status-message', { 'status-message--warning': !status.isReady }]">
          {{ status.message }}
        </p>

        <div class="config-grid">
          <div
            v-for="item in configItems"
            :key="item.label"
            :class="['config-cell', { 'config-cell--wide': item.wide }]"
          >
            <span class="config-label">{{ item.label }}</span>
            <b :class="['config-value', { 'config-value--missing': !item.ready }]">{{ item.value }}</b>
          </div>
        </div>

        <p class="helper-note">
          本页只展示布尔状态与限流规则，不展示、不存储、不传输任何令牌或模型密钥。
        </p>
      </template>
    </section>

    <section class="shortcuts-card">
      <div class="card-head">
        <h2 class="card-title">当前服务地址</h2>
      </div>
      <p class="service-url" aria-label="当前服务地址">{{ serviceUrl || '未获取到地址' }}</p>
      <div class="card-actions">
        <button
          type="button"
          class="action-primary copy-button"
          :disabled="!serviceUrl"
          @click="copyServiceUrl"
        >
          {{ copied ? '已复制服务地址' : '复制服务地址' }}
        </button>
      </div>
      <p class="helper-note">导入快捷指令时粘贴此地址，不要带结尾斜杠，也不要包含 /api；若服务部署在独立域名或子路径下，已自动跟随 API 基础地址。</p>
    </section>

    <section class="shortcuts-card">
      <div class="card-head">
        <h2 class="card-title">快捷指令模板</h2>
        <span :class="templateSummaryClass">{{ templateSummary.label }}</span>
      </div>

      <div v-if="resolvedTemplates.length" class="template-list">
        <article v-for="template in resolvedTemplates" :key="template.id" class="template-item">
          <div class="template-head">
            <h3 class="template-title">{{ template.title }}</h3>
            <span :class="templateBadgeClass(template)">{{ templateBadgeLabel(template) }}</span>
          </div>
          <p class="template-desc">{{ template.description }}</p>
          <p class="template-file">{{ template.fileName }}</p>

          <template v-if="template.available && template.signed && template.resolvedDownloadUrl">
            <a class="action-primary template-download" :href="template.resolvedDownloadUrl">
              直接添加签名版
            </a>
            <p class="template-hint">
              Safari 下载后在下载管理器或「文件」中轻点即可添加到「快捷指令」。
            </p>
            <a
              v-if="template.unsignedAvailable && template.resolvedUnsignedDownloadUrl"
              class="template-fallback-link"
              :href="template.resolvedUnsignedDownloadUrl"
              :download="template.unsignedFileName"
            >
              下载未签名模板（{{ template.unsignedFileName }}）
            </a>
          </template>

          <template v-else-if="template.available && template.resolvedDownloadUrl">
            <p class="template-warning">
              未检测到签名版（{{ template.signedFileName }}），当前降级提供未签名模板；请在 Mac 本地签名后放入约定位置再刷新。
            </p>
            <a
              class="action-secondary template-download"
              :href="template.resolvedDownloadUrl"
              :download="template.fileName"
            >
              下载未签名模板
            </a>
          </template>

          <span v-else class="template-unavailable">
            模板未就绪（请放置 {{ template.signedFileName }}）
          </span>
        </article>
      </div>
      <p v-else class="helper-note">待服务端状态返回后显示模板下载入口。</p>

      <div v-if="showSignGuide" class="sign-box">
        <p class="sign-caption">
          Mac 本地签名示例（放入约定目录后执行 npm run build:api，或直接放到宿主 wwwroot/shortcuts/；切勿上传或公开分享）：
        </p>
        <pre class="sign-code"><code>{{ signCommand }}</code></pre>
      </div>
    </section>

    <section class="shortcuts-card">
      <div class="card-head">
        <h2 class="card-title">简明绑定步骤</h2>
      </div>
      <ol class="steps-list">
        <li v-for="(step, index) in bindingSteps" :key="index" class="step-item">{{ step }}</li>
      </ol>
      <p class="helper-note">
        完整排障、签名模式说明与环境变量清单见仓库文档：
        <span class="doc-path">docs/operations/iPhone快捷指令自动记账配置指南.md</span>
      </p>
    </section>

    <p class="security-footnote">
      安全边界：截屏不存相册，图像仅在 iPhone 本地 OCR；服务端先对卡号、手机号、证件号、单号、余额脱敏后再调用模型，历史参考仅取经快捷入口原始收据核验且备注未经改写的高频安全商户，不含自由备注；采集响应不返回现金余额或既有私人备注；模型仅返回结构化候选，无写库权限。
    </p>
  </main>
</template>

<style scoped>
.shortcuts-card {
  margin-top: var(--space-3);
  padding: var(--space-4);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-card);
}

.shortcuts-card:first-of-type {
  margin-top: 0;
}

.card-head,
.template-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: var(--space-2);
}

.card-title {
  margin: 0;
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
  font-weight: 600;
}

.card-tag,
.status-badge,
.template-badge {
  flex: 0 0 auto;
  padding: 2px var(--space-2);
  border-radius: var(--radius-tag);
  font-size: var(--text-caption);
  font-weight: 600;
}

.card-tag {
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
}

.card-tag--ready,
.status-badge--ready,
.template-badge--signed {
  background: var(--color-brand-soft);
  color: var(--color-brand);
}

.status-badge--pending,
.template-badge--unsigned {
  background: var(--color-error-bg);
  color: var(--color-error);
}

.status-message {
  margin: var(--space-3) 0 0;
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
  overflow-wrap: anywhere;
}

.status-message--warning {
  color: var(--color-error);
}

.config-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-2);
  margin-top: var(--space-3);
}

.config-cell {
  min-width: 0;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.config-cell--wide {
  grid-column: 1 / -1;
}

.config-label {
  display: block;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
}

.config-value {
  display: block;
  margin-top: 2px;
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}

.config-value--missing {
  color: var(--color-error);
}

.error-block {
  display: grid;
  gap: var(--space-2);
  margin-top: var(--space-3);
}

.error-text {
  margin: 0;
  color: var(--color-error);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.retry-button {
  min-height: var(--touch-target);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.service-url {
  margin: var(--space-3) 0 0;
  padding: var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
  color: var(--color-text-primary);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
  overflow-wrap: anywhere;
  user-select: all;
}

.card-actions {
  margin-top: var(--space-3);
}

.copy-button {
  width: 100%;
  min-height: var(--touch-target);
  font-size: var(--text-footnote);
  font-weight: 600;
}

.template-list {
  display: grid;
  gap: var(--space-3);
  margin-top: var(--space-3);
}

.template-item {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-3);
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--color-bg-page);
}

.template-title {
  margin: 0;
  color: var(--color-text-primary);
  font-size: var(--text-subhead);
  font-weight: 600;
}

.template-desc {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.template-file {
  margin: 0;
  color: var(--color-text-secondary);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: var(--text-caption);
  overflow-wrap: anywhere;
}

.template-hint {
  margin: 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-normal);
  overflow-wrap: anywhere;
}

.template-warning {
  margin: 0;
  color: var(--color-error);
  font-size: var(--text-caption);
  line-height: var(--leading-normal);
  overflow-wrap: anywhere;
}

.template-download {
  display: inline-flex;
  justify-content: center;
  align-items: center;
  box-sizing: border-box;
  width: 100%;
  min-height: var(--touch-target);
  padding: 0 var(--space-3);
  font-size: var(--text-footnote);
  font-weight: 600;
  text-decoration: none;
}

.template-fallback-link {
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  text-decoration: underline;
  overflow-wrap: anywhere;
}

.template-unavailable {
  color: var(--color-error);
  font-size: var(--text-footnote);
  font-weight: 600;
  overflow-wrap: anywhere;
}

.sign-box {
  margin-top: var(--space-3);
  padding: var(--space-3);
  border-radius: var(--radius-control);
  background: var(--color-bg-subtle);
}

.sign-caption {
  margin: 0 0 var(--space-2);
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-normal);
}

.sign-code {
  margin: 0;
  color: var(--color-text-primary);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  font-size: var(--text-caption);
  line-height: 1.5;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.steps-list {
  display: grid;
  gap: var(--space-2);
  margin: var(--space-3) 0 0;
  padding-left: 18px;
  color: var(--color-text-primary);
  font-size: var(--text-footnote);
  line-height: var(--leading-normal);
}

.step-item {
  overflow-wrap: anywhere;
}

.doc-path {
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
  overflow-wrap: anywhere;
}

.helper-note,
.security-footnote {
  margin: var(--space-3) 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-caption);
  line-height: var(--leading-relaxed);
  overflow-wrap: anywhere;
}

.security-footnote {
  margin-top: var(--space-4);
}
</style>
