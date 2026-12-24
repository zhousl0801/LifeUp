<script setup lang="ts">
import { shallowRef, useTemplateRef, watch } from 'vue'

const props = withDefaults(defineProps<{
  loading?: boolean
  success?: boolean
  disabled?: boolean
  type?: 'button' | 'submit' | 'reset'
  loadingLabel?: string
  successLabel?: string
}>(), {
  loading: false,
  success: false,
  disabled: false,
  type: 'button',
  loadingLabel: '处理中…',
  successLabel: '已保存'
})

const buttonRef = useTemplateRef<HTMLButtonElement>('button')
const lockedWidth = shallowRef<string | undefined>(undefined)

watch(
  () => [props.loading, props.success] as const,
  ([isLoading, isSuccess]) => {
    if (isLoading || isSuccess) {
      if (lockedWidth.value !== undefined) return
      const width = buttonRef.value?.getBoundingClientRect().width ?? 0
      lockedWidth.value = width > 0 ? `${Math.ceil(width)}px` : undefined
    } else {
      lockedWidth.value = undefined
    }
  }
)
</script>

<template>
  <button
    ref="button"
    :type="type"
    class="loading-button"
    :class="{ 'is-loading': loading, 'is-success': success && !loading }"
    :style="lockedWidth ? { minWidth: lockedWidth } : undefined"
    :disabled="disabled || loading || success"
    :aria-busy="loading ? 'true' : undefined"
  >
    <span v-if="loading" class="loading-button-spinner" aria-hidden="true" />
    <svg v-else-if="success" class="loading-button-success-icon" viewBox="0 0 16 16" aria-hidden="true">
      <path d="m3.5 8.25 2.75 2.75L12.5 4.75" />
    </svg>
    <span class="loading-button-label">
      <slot v-if="!loading && !success" />
      <template v-else-if="loading">{{ loadingLabel }}</template>
      <template v-else>{{ successLabel }}</template>
    </span>
  </button>
</template>

<style scoped>
.loading-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
}

.loading-button-label {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  min-width: 0;
  transition: opacity var(--motion-feedback) var(--ease-move);
}

.loading-button.is-loading .loading-button-label,
.loading-button.is-success .loading-button-label {
  animation: loading-button-label-in var(--motion-feedback) var(--ease-enter) both;
}

.loading-button-success-icon {
  flex: 0 0 auto;
  width: 16px;
  height: 16px;
  fill: none;
  stroke: currentColor;
  stroke-linecap: round;
  stroke-linejoin: round;
  stroke-width: 1.8;
}

.loading-button.is-success .loading-button-success-icon path {
  stroke-dasharray: 16;
  stroke-dashoffset: 16;
  animation: loading-button-check-in var(--motion-feedback) var(--ease-enter) forwards;
}

.loading-button-spinner {
  flex: 0 0 auto;
  width: 14px;
  height: 14px;
  border: 2px solid currentColor;
  border-right-color: transparent;
  border-radius: 50%;
  animation:
    loading-button-fade var(--motion-feedback) var(--ease-enter) var(--motion-busy-delay) both,
    loading-button-spin var(--motion-busy-cycle) var(--ease-linear) var(--motion-busy-delay) infinite;
}

@keyframes loading-button-fade {
  from {
    opacity: 0;
  }
  to {
    opacity: 1;
  }
}

@keyframes loading-button-label-in {
  from {
    opacity: 0.72;
  }
  to {
    opacity: 1;
  }
}

@keyframes loading-button-spin {
  to {
    transform: rotate(360deg);
  }
}

@keyframes loading-button-check-in {
  to {
    stroke-dashoffset: 0;
  }
}

@media (prefers-reduced-motion: reduce) {
  .loading-button.is-loading .loading-button-label,
  .loading-button.is-success .loading-button-label,
  .loading-button.is-success .loading-button-success-icon path {
    animation: none;
  }

  .loading-button.is-success .loading-button-success-icon path {
    stroke-dashoffset: 0;
  }

  .loading-button-spinner {
    border-right-color: color-mix(in srgb, currentColor 35%, transparent);
    animation: loading-button-fade var(--motion-reduced-fade) var(--ease-linear) both;
  }
}
</style>
