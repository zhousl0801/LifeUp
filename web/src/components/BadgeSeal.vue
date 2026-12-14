<script setup lang="ts">
import { computed } from 'vue'
import type { BadgeTier } from '../api/badges'

const {
  tier = 'legacy',
  size = 'md',
  locked = false,
  masked = false
} = defineProps<{
  tier?: BadgeTier | 'legacy'
  size?: 'xs' | 'sm' | 'md' | 'lg'
  locked?: boolean
  masked?: boolean
}>()

const activeMotif = computed<'masked' | BadgeTier | 'legacy'>(() => (masked ? 'masked' : tier))

const sealClass = computed(() => [
  `is-${size}`,
  masked ? 'is-masked' : `tier-${tier}`,
  { 'is-locked': !masked && locked }
])
</script>

<template>
  <span
    class="badge-seal"
    :class="sealClass"
    :data-seal-tier="masked ? undefined : tier"
    aria-hidden="true"
  >
    <svg viewBox="0 0 32 32" fill="none">
      <template v-if="activeMotif === 'masked'">
        <circle cx="16" cy="16" r="11.5" stroke="currentColor" stroke-width="1.6" />
        <circle cx="16" cy="16" r="2.6" fill="currentColor" opacity="0.65" />
      </template>

      <template v-else-if="activeMotif === 'A5'">
        <circle cx="16" cy="16" r="12" stroke="currentColor" stroke-width="1.65" />
        <path
          d="M16 7.5L18.2 13.8L24.5 16L18.2 18.2L16 24.5L13.8 18.2L7.5 16L13.8 13.8Z"
          fill="currentColor"
          fill-opacity="0.18"
          stroke="currentColor"
          stroke-width="1.45"
          stroke-linejoin="round"
        />
        <circle cx="16" cy="16" r="1.4" fill="currentColor" />
      </template>

      <template v-else-if="activeMotif === 'A6'">
        <path
          d="M16 3.5L26.8 9.75V22.25L16 28.5L5.2 22.25V9.75Z"
          fill="currentColor"
          fill-opacity="0.1"
          stroke="currentColor"
          stroke-width="1.6"
          stroke-linejoin="round"
        />
        <path
          d="M16 9.5L21.6 12.75V19.25L16 22.5L10.4 19.25V12.75Z"
          fill="currentColor"
          fill-opacity="0.18"
          stroke="currentColor"
          stroke-width="1.25"
          stroke-linejoin="round"
        />
        <path
          d="M16 3.5V9.5M26.8 9.75L21.6 12.75M26.8 22.25L21.6 19.25M16 28.5V22.5M5.2 22.25L10.4 19.25M5.2 9.75L10.4 12.75"
          stroke="currentColor"
          stroke-width="1.15"
          stroke-linecap="round"
          opacity="0.82"
        />
      </template>

      <template v-else-if="activeMotif === 'A7'">
        <rect
          x="7.5"
          y="7.5"
          width="17"
          height="17"
          rx="1.2"
          fill="currentColor"
          fill-opacity="0.12"
          stroke="currentColor"
          stroke-width="1.45"
        />
        <path
          d="M16 4L28 16L16 28L4 16Z"
          fill="currentColor"
          fill-opacity="0.14"
          stroke="currentColor"
          stroke-width="1.45"
          stroke-linejoin="round"
        />
        <circle cx="16" cy="16" r="3.4" fill="currentColor" fill-opacity="0.22" stroke="currentColor" stroke-width="1.25" />
      </template>

      <template v-else-if="activeMotif === 'A8'">
        <circle cx="16" cy="16" r="13" stroke="currentColor" stroke-width="1.55" />
        <circle cx="16" cy="16" r="9.7" stroke="currentColor" stroke-width="1.1" opacity="0.72" />
        <path
          d="M16 5.5L18.9 13.1L26.5 16L18.9 18.9L16 26.5L13.1 18.9L5.5 16L13.1 13.1Z"
          fill="currentColor"
          fill-opacity="0.24"
          stroke="currentColor"
          stroke-width="1.35"
          stroke-linejoin="round"
        />
        <circle cx="16" cy="16" r="1.5" fill="currentColor" />
      </template>

      <template v-else-if="activeMotif === 'A9'">
        <path
          d="M5.5 22L4.5 10.5L10.8 15.6L16 7.5L21.2 15.6L27.5 10.5L26.5 22Z"
          fill="currentColor"
          fill-opacity="0.22"
          stroke="currentColor"
          stroke-width="1.55"
          stroke-linejoin="round"
        />
        <path d="M6.5 25.5H25.5" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" />
        <circle cx="4.5" cy="9" r="1.2" fill="currentColor" />
        <circle cx="16" cy="5.8" r="1.4" fill="currentColor" />
        <circle cx="27.5" cy="9" r="1.2" fill="currentColor" />
      </template>

      <template v-else>
        <circle
          cx="16"
          cy="14"
          r="9"
          fill="currentColor"
          fill-opacity="0.14"
          stroke="currentColor"
          stroke-width="1.5"
        />
        <path
          d="M12.5 22L11 28L16 25.5L21 28L19.5 22"
          stroke="currentColor"
          stroke-width="1.4"
          stroke-linecap="round"
          stroke-linejoin="round"
        />
      </template>
    </svg>
  </span>
</template>

<style scoped>
.badge-seal {
  display: inline-grid;
  place-items: center;
  flex-shrink: 0;
  border-radius: 50%;
  border: 1px solid var(--seal-border, color-mix(in srgb, currentColor 18%, transparent));
  background: var(--seal-bg, var(--color-bg-subtle));
  color: var(--seal-fg, var(--color-text-secondary));
}

.badge-seal svg {
  display: block;
}

.badge-seal.is-xs {
  width: 20px;
  height: 20px;
}

.badge-seal.is-xs svg {
  width: 14px;
  height: 14px;
}

.badge-seal.is-sm {
  width: 28px;
  height: 28px;
}

.badge-seal.is-sm svg {
  width: 18px;
  height: 18px;
}

.badge-seal.is-md {
  width: 40px;
  height: 40px;
}

.badge-seal.is-md svg {
  width: 24px;
  height: 24px;
}

.badge-seal.is-lg {
  width: 52px;
  height: 52px;
}

.badge-seal.is-lg svg {
  width: 30px;
  height: 30px;
}

.badge-seal.tier-A5 {
  --seal-fg: var(--color-tint-emerald-fg);
  --seal-bg: var(--color-tint-emerald-bg);
  --seal-border: color-mix(in srgb, var(--color-tint-emerald-fg) 26%, transparent);
}

.badge-seal.tier-A6 {
  --seal-fg: var(--color-tint-sky-fg);
  --seal-bg: var(--color-tint-sky-bg);
  --seal-border: color-mix(in srgb, var(--color-tint-sky-fg) 26%, transparent);
}

.badge-seal.tier-A7 {
  --seal-fg: var(--color-tint-violet-fg);
  --seal-bg: var(--color-tint-violet-bg);
  --seal-border: color-mix(in srgb, var(--color-tint-violet-fg) 26%, transparent);
}

.badge-seal.tier-A8 {
  --seal-fg: var(--color-tint-amber-fg);
  --seal-bg: var(--color-tint-amber-bg);
  --seal-border: color-mix(in srgb, var(--color-tint-amber-fg) 28%, transparent);
}

.badge-seal.tier-A9 {
  --seal-fg: var(--color-tint-rose-fg);
  --seal-bg: var(--color-tint-rose-bg);
  --seal-border: color-mix(in srgb, var(--color-tint-rose-fg) 28%, transparent);
}

.badge-seal.tier-legacy {
  --seal-fg: var(--color-text-link);
  --seal-bg: var(--color-brand-soft);
  --seal-border: color-mix(in srgb, var(--color-text-link) 24%, transparent);
}

.badge-seal.is-locked {
  --seal-fg: var(--color-text-placeholder);
  --seal-bg: var(--color-bg-subtle);
  --seal-border: var(--color-border-subtle);
  opacity: 0.72;
}

.badge-seal.is-masked {
  --seal-fg: var(--color-text-secondary);
  --seal-bg: var(--color-bg-subtle);
  --seal-border: var(--color-border-subtle);
}
</style>
