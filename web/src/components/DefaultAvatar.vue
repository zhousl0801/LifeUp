<template>
  <svg class="default-avatar" viewBox="0 0 64 64" aria-hidden="true" focusable="false">
    <rect width="64" height="64" fill="var(--color-brand-soft)" />
    <circle cx="32" cy="32" r="21" fill="none" stroke="var(--color-brand)" stroke-width="1.5" />
    <path d="M32 16 46 26 40 44H24L18 26Z" fill="var(--color-btn-primary-bg)" />
    <path
      d="M18 26 32 32 46 26M32 16l8 28M32 16l-8 28"
      fill="none"
      stroke="var(--color-on-brand)"
      stroke-width="1.5"
      stroke-linejoin="round"
    />
  </svg>
</template>

<style scoped>
.default-avatar {
  display: block;
  width: 100%;
  height: 100%;
}
</style>
