<script setup lang="ts">
defineEmits<{ retry: [] }>()
</script>

<template>
  <p class="inline-retry" role="status">
    <slot />
    <button type="button" @click="$emit('retry')">重试</button>
  </p>
</template>

<style scoped>
.inline-retry {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: var(--touch-target);
  margin: 0;
  color: var(--color-text-secondary);
  font-size: .875rem;
}

.chart-retry { min-height: 120px; }

button {
  min-height: var(--touch-target);
  padding-inline: 12px;
  border: 0;
  background: transparent;
  color: var(--color-text-link);
  font: inherit;
  font-weight: 600;
}
</style>
