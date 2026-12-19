<script setup lang="ts">
import { useStartup } from '../composables/useStartup'
import { routerKey } from 'vue-router'
import { inject, nextTick, computed, onBeforeUnmount, onMounted, shallowRef, watch } from 'vue'
import { ApiError, readOnlyRequest } from '../api/client'
import { useReducedMotion } from '../composables/useReducedMotion'
import StartupPulse from './StartupPulse.vue'

const startup = useStartup()
const router = inject(routerKey, null)
const emit = defineEmits<{ ready: []; visible: []; settled: [] }>()

const state = shallowRef<'checking' | 'waiting' | 'connected' | 'unavailable'>('checking')
const visible = shallowRef(false)
const exiting = shallowRef(false)
const attempt = shallowRef(0)
const reducedMotion = useReducedMotion()
const title = computed(() => {
  if (state.value === 'connected') return '已连接'
  if (state.value === 'unavailable') return '暂时无法连接'
  return '正在连接服务'
})

const waitingDelayMs = 180
const retryDelayMs = 4_000
const connectionDeadlineMs = 120_000
const logoHoldMs = 80
const exitMs = 200
const reducedExitMs = 70
const exitDuration = shallowRef(exitMs)

let connection: AbortController | undefined
let waitingTimer: number | undefined
let retryTimer: number | undefined
let deadlineTimer: number | undefined
let presentationTimer: number | undefined

function stopChecking(): void {
  window.clearTimeout(waitingTimer)
  window.clearTimeout(retryTimer)
  window.clearTimeout(deadlineTimer)
  connection?.abort()
  connection = undefined
}

function showOverlay(): void {
  if (visible.value) return
  visible.value = true
  emit('visible')
}

function showUnavailable(): void {
  stopChecking()
  state.value = 'unavailable'
  showOverlay()
}

function finish(): void {
  visible.value = false
  emit('settled')
}

function startExit(): void {
  exitDuration.value = reducedMotion.value ? reducedExitMs : exitMs
  exiting.value = true
  presentationTimer = window.setTimeout(finish, exitDuration.value)
}

function onMorphed(): void {
  if (state.value !== 'connected' || reducedMotion.value || exiting.value) return
  presentationTimer = window.setTimeout(startExit, logoHoldMs)
}

async function serviceConnected(signal: AbortSignal) {
  window.clearTimeout(deadlineTimer)
  await router?.isReady()
  emit('ready')
  // 冷启动会重挂首屏，等新实例登记读取任务后再结束动画。
  await nextTick()
  await startup?.finish()
  if (signal.aborted) return
  stopChecking()
  state.value = 'connected'
  if (!visible.value) finish()
  else if (reducedMotion.value) startExit()
}

watch(reducedMotion, (reduced) => {
  if (!reduced || state.value !== 'connected' || !visible.value || (exiting.value && exitDuration.value === reducedExitMs)) return
  window.clearTimeout(presentationTimer)
  startExit()
})

async function checkService(signal: AbortSignal): Promise<void> {
  attempt.value++
  try {
    const health = await readOnlyRequest<{ status: string }>('/api/health', {
      headers: { Accept: 'application/json' },
      cache: 'no-store',
      signal
    })
    if (signal.aborted) return
    if (health?.status === 'ok') {
      await serviceConnected(signal)
      return
    }
  } catch (error) {
    if (signal.aborted) return
    if (error instanceof ApiError && error.status >= 400 && error.status < 500
      && error.status !== 408 && error.status !== 429) {
      showUnavailable()
      return
    }
  }

  retryTimer = window.setTimeout(() => void checkService(signal), retryDelayMs)
}

function connect(): void {
  if (connection || state.value === 'connected') return

  connection = new AbortController()
  attempt.value = 0
  if (state.value === 'checking') {
    waitingTimer = window.setTimeout(() => {
      if (state.value !== 'checking') return
      state.value = 'waiting'
      showOverlay()
    }, waitingDelayMs)
  } else {
    state.value = 'waiting'
  }
  deadlineTimer = window.setTimeout(showUnavailable, connectionDeadlineMs)
  void checkService(connection.signal)
}

onMounted(connect)
onBeforeUnmount(() => {
  stopChecking()
  window.clearTimeout(presentationTimer)
})
</script>

<template>
  <main
    v-if="state === 'checking' || visible"
    class="page service-startup"
    :aria-hidden="state === 'checking' ? 'true' : undefined"
    :class="{ 'startup-exiting': exiting, 'startup-reduced': exitDuration === reducedExitMs }"
    :style="{ '--startup-exit-duration': `${exitDuration}ms` }"
  >
    <div v-if="state !== 'checking' && visible" class="startup-status">
      <div role="status">
        <StartupPulse :phase="state" :attempt="attempt" @morphed="onMorphed" />
        <h1 class="startup-title">{{ title }}</h1>
        <p class="startup-detail">
          <template v-if="state === 'waiting'">
            <template v-if="attempt >= 2">第 <span class="startup-attempt">{{ attempt }}</span> 次尝试 · </template>连接后会自动进入
          </template>
          <template v-else-if="state === 'connected'">正在进入 LifeUp</template>
          <template v-else>请检查网络，或稍后再试。</template>
        </p>
      </div>
      <button v-if="state === 'unavailable'" class="secondary-button startup-retry" type="button" @click="connect">
        重新连接
      </button>
    </div>
    <div v-if="visible" class="startup-wordmark" aria-hidden="true">LIFEUP</div>
  </main>
</template>

<style scoped>
.service-startup {
  position: fixed;
  inset: 0;
  z-index: 40;
  width: 100%;
  background: var(--color-bg-page);
  display: grid;
  place-items: center;
  text-align: center;
}

.service-startup:not(.startup-exiting) :is(.startup-status, .startup-wordmark) {
  animation: startup-enter var(--motion-content-in) var(--ease-enter) both;
}

.startup-status {
  position: relative;
  display: grid;
  justify-items: center;
}

.startup-title {
  margin: var(--space-4) 0 0;
  font-size: var(--text-title3);
  font-weight: 600;
}

.startup-detail {
  margin: var(--space-2) 0 0;
  color: var(--color-text-secondary);
  font-size: var(--text-subhead);
}

.startup-attempt {
  font-family: var(--font-numeric);
  font-variant-numeric: tabular-nums;
}

.startup-retry {
  position: absolute;
  top: calc(100% + var(--space-4));
  min-height: var(--touch-target);
}

.startup-wordmark {
  position: absolute;
  bottom: calc(32px + env(safe-area-inset-bottom));
  color: var(--color-text-placeholder);
  font-size: var(--text-caption);
  font-weight: 600;
  letter-spacing: 0.18em;
  text-indent: 0.18em;
}

.startup-exiting {
  pointer-events: none;
  animation: startup-fade var(--startup-exit-duration) var(--ease-exit) both;
}

.startup-exiting:not(.startup-reduced) .startup-status {
  animation: startup-rise var(--startup-exit-duration) var(--ease-exit) both;
}

.startup-exiting.startup-reduced {
  animation-timing-function: var(--ease-linear);
}

@media (prefers-reduced-motion: reduce) {
  .service-startup:not(.startup-exiting) :is(.startup-status, .startup-wordmark) {
    animation-duration: var(--motion-reduced-fade);
    animation-timing-function: var(--ease-linear);
  }
}

@keyframes startup-enter {
  from { opacity: 0; }
}

@keyframes startup-fade {
  to { opacity: 0; }
}

@keyframes startup-rise {
  to { transform: translateY(calc(-1 * var(--space-3))); }
}
</style>
