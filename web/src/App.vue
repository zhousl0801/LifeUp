<script setup lang="ts">
import { routerKey } from 'vue-router'
import { inject, nextTick, shallowRef, watch } from 'vue'
import { provideStartup } from './composables/useStartup'
import AppMessage from './components/AppMessage.vue'
import PendingMutationNotice from './components/PendingMutationNotice.vue'
import ServiceStartup from './components/ServiceStartup.vue'
import UpdateBanner from './components/UpdateBanner.vue'
import { syncStatusBarColor } from './utils/theme'

const serviceReady = shallowRef(false)

const router = inject(routerKey, null)
const startup = provideStartup()
const pageReady = shallowRef(false)

async function openPage() {
  await router?.isReady()
  serviceReady.value = true
  await nextTick()
  try {
    await startup.finish()
  } finally {
    pageReady.value = true
  }
}

watch(pageReady, syncStatusBarColor, { flush: 'post' })
</script>

<template>
  <div class="status-bar-scrim" aria-hidden="true"></div>
  <UpdateBanner />
  <AppMessage />
  <div v-if="serviceReady" :style="{ display: pageReady ? 'contents' : 'none' }">
    <PendingMutationNotice />
    <RouterView />
  </div>
  <ServiceStartup v-if="!pageReady" :connected="serviceReady" @ready="openPage" />
</template>
