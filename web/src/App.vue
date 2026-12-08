<script setup lang="ts">
import { onBeforeUnmount, onMounted, shallowRef, useTemplateRef, watch } from 'vue'
import { isReadCacheFresh, readCachedSnapshot } from './api/client'
import AppMessage from './components/AppMessage.vue'
import ServiceStartup from './components/ServiceStartup.vue'
import UpdateBanner from './components/UpdateBanner.vue'
import { isReducedMotion } from './composables/useReducedMotion'
import { clearRouteMotion, useRouteMotion } from './utils/routeMotion'
import { syncStatusBarColor } from './utils/theme'

const startupComplete = shallowRef(false)
const routeVersion = shallowRef(0)
let startupVisible = false

function hasStartupData(routeName: unknown): boolean {
  const name = String(routeName)
  const path = name === 'home' || name === 'assets' ? '/api/ledger' : `/api/ledger/${name}`
  return isReadCacheFresh(path) || readCachedSnapshot(path) !== undefined
}

function showStartup(): void {
  startupVisible = true
}

function serviceConnected(): void {
  startupComplete.value = true
  if (startupVisible) routeVersion.value++
}
const routeStageRef = useTemplateRef<HTMLElement>('routeStage')
const { routeMotion, routeMotionEpoch, currentSurface, hasOpenSheet } = useRouteMotion()

let routeMotionTimer: number | undefined
let activeEnterTargets: HTMLElement[] = []

function clearEnterTargets(): void {
  window.clearTimeout(routeMotionTimer)
  routeMotionTimer = undefined
  for (const el of activeEnterTargets) {
    el.removeAttribute('data-route-enter')
  }
  activeEnterTargets = []
}

// 只为当次导航初次挂入的直系内容节点打一次性 data 属性标记（不被 Vue :class 更新覆盖），避免晚到的异步数据块重播入场动画。
watch(
  routeMotionEpoch,
  () => {
    clearEnterTargets()
    const kind = routeMotion.value
    if (kind === 'none') {
      return
    }

    const stage = routeStageRef.value
    if (!stage) {
      return
    }

    const selector = kind === 'modal-in'
      ? '.entry-screen > *'
      : '.page > :not(.app-nav):not(.asset-page-header)'
    const targets = [...stage.querySelectorAll<HTMLElement>(selector)]
    if (targets.length === 0) {
      clearRouteMotion()
      return
    }

    for (const el of targets) {
      el.setAttribute('data-route-enter', '1')
    }
    activeEnterTargets = targets

    const duration = isReducedMotion()
      ? 90
      : kind === 'tab' || kind === 'modal-out'
        ? 190
        : 250
    routeMotionTimer = window.setTimeout(() => {
      clearEnterTargets()
      clearRouteMotion()
    }, duration)
  },
  { flush: 'post' }
)

onBeforeUnmount(() => {
  clearEnterTargets()
})

// 顶部色条挂载后读取无过渡探针，表面或浮层状态变化时再同步。
onMounted(syncStatusBarColor)
watch([currentSurface, hasOpenSheet], syncStatusBarColor, { flush: 'post' })
</script>

<template>
  <div
    class="status-bar-scrim"
    :data-surface="currentSurface"
    :data-sheet-open="hasOpenSheet ? 'true' : 'false'"
    aria-hidden="true"
  >
    <span class="status-bar-scrim-probe" aria-hidden="true" />
  </div>
  <UpdateBanner />
  <AppMessage />
  <div ref="routeStage" class="route-stage" :data-route-motion="routeMotion">
    <RouterView v-slot="{ Component, route }">
      <KeepAlive :key="routeVersion" :include="['HomeView', 'LedgerView', 'CapitalView', 'MineView']">
        <component :is="Component" />
      </KeepAlive>
      <ServiceStartup
        v-if="!startupComplete"
        :has-data="() => hasStartupData(route?.name)"
        @visible="showStartup"
        @ready="serviceConnected"
      />
    </RouterView>
  </div>
</template>
