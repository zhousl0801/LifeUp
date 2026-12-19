<script setup lang="ts">
import AppIcon from './AppIcon.vue'

defineProps<{ refreshing: boolean; disabled?: boolean; onHero?: boolean }>()
defineEmits<{ refresh: [] }>()
</script>

<template>
  <button
    type="button"
    class="sync-button"
    :class="{ 'on-hero': onHero }"
    :disabled="disabled || refreshing"
    :aria-label="refreshing ? '正在同步行情' : '同步行情'"
    :title="refreshing ? '正在同步行情' : '同步行情'"
    @click="$emit('refresh')"
  >
    <AppIcon name="refresh" :class="{ spinning: refreshing }" />
  </button>
</template>

<style scoped>
.sync-button {
  position: relative;
  display: inline-flex;
  justify-content: center;
  align-items: center;
  flex-shrink: 0;
  width: var(--touch-target);
  height: var(--touch-target);
  padding: 0;
  border: 1px solid var(--color-border-subtle);
  border-radius: var(--radius-control);
  background: var(--sync-bg, var(--color-btn-soft-bg));
  color: var(--sync-text, var(--color-btn-soft-fg));
  transition:
    background-color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.on-hero {
  --sync-bg: var(--color-hero-surface);
  --sync-text: var(--color-hero-text);
  --sync-hover: var(--color-hero-surface-strong);
  --sync-disabled: var(--color-text-disabled);
}

@media (hover: hover) and (pointer: fine) {
  .sync-button:hover:not(:disabled) {
    background: var(--sync-hover, var(--color-btn-soft-bg-hover));
  }
}

.sync-button:active:not(:disabled) {
  transform: scale(0.95);
  transition-duration: var(--motion-press-in);
}

.sync-button:disabled {
  color: var(--sync-disabled, var(--color-text-disabled));
}

.app-icon {
  position: relative;
  width: 20px;
  height: 20px;
}

@media (prefers-reduced-motion: no-preference) {
  .spinning {
    animation: spin var(--motion-busy-cycle) var(--ease-linear) infinite;
  }
}

@media (prefers-reduced-motion: reduce) {
  .sync-button {
    transition: background-color var(--motion-reduced-fade) var(--ease-linear);
  }

  .sync-button:active:not(:disabled) {
    transform: none;
  }
}

@keyframes spin {
  to { transform: rotate(360deg); }
}
</style>
