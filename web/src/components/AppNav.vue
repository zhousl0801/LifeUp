<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import AppIcon from './AppIcon.vue'

const route = useRoute()
const isGoal = computed(() => route.name === 'capital' || route.name === 'plans')
const isMine = computed(() => route.name === 'mine' || route.name === 'salary')
</script>

<template>
  <nav class="app-nav" aria-label="主导航">
    <RouterLink class="nav-item" active-class="active" to="/ledger">
      <span class="nav-icon-slot" aria-hidden="true">
        <svg class="nav-icon nav-icon-outline" viewBox="0 0 24 24"><rect x="5" y="3" width="15" height="18" rx="2" /><path d="M3 7h5M3 12h5M3 17h5M11 8h6M11 12h6" /></svg>
        <svg class="nav-icon nav-icon-filled" viewBox="0 0 24 24"><path d="M6 3h12a3 3 0 0 1 3 3v12a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3Z" fill="currentColor" /><path class="knockout-line" d="M7.5 8h9M7.5 12h9M7.5 16h5.5" /></svg>
      </span>
      <span class="nav-label">账单</span>
    </RouterLink>
    <RouterLink class="nav-item" exact-active-class="active" to="/">
      <span class="nav-icon-slot" aria-hidden="true">
        <svg class="nav-icon nav-icon-outline" viewBox="0 0 24 24"><path d="m3 10 9-7 9 7v10H3Z" /><path d="M9 20v-7h6v7" /></svg>
        <svg class="nav-icon nav-icon-filled" viewBox="0 0 24 24"><path d="M12 3 2.5 10.5V21h7v-6h5v6h7V10.5Z" fill="currentColor" /><path class="knockout" d="M10 15h4v6h-4z" /></svg>
      </span>
      <span class="nav-label">总览</span>
    </RouterLink>
    <RouterLink class="nav-add" to="/entry" aria-label="记一笔" title="记一笔">
      <AppIcon name="plus" />
    </RouterLink>
    <RouterLink class="nav-item" :class="{ active: isGoal }" to="/capital">
      <span class="nav-icon-slot" aria-hidden="true">
        <svg class="nav-icon nav-icon-outline" viewBox="0 0 24 24"><path d="M8.5 14.5A2.5 2.5 0 0 0 11 12c0-1.38-.5-2-1-3-1.07-2.14-.22-4.05 2-6 .5 2.5 2 4.9 4 6.5 2 1.6 3 3.5 3 5.5a7 7 0 1 1-14 0c0-1.15.43-2.29 1-3a2.5 2.5 0 0 0 2.5 2.5Z" /></svg>
        <svg class="nav-icon nav-icon-filled" viewBox="0 0 24 24"><path d="M12 2.6c.45 2.4 1.9 4.7 3.85 6.3C17.8 10.45 19 12.45 19 15a7 7 0 1 1-14 0c0-1.25.45-2.45 1.15-3.2.55 1.55 1.55 2.45 2.65 2.45 1.25 0 2.15-1 2.15-2.3 0-1.35-.45-2-.95-3-.95-1.95-.2-3.9 2-6.35Z" fill="currentColor" /><path class="knockout" d="M12.2 12.4c1.3 1.2 2 2.4 2 3.8a2.2 2.2 0 1 1-4.4 0c0-.9.4-1.7 1.1-2.4.25.65.65.95 1.05.95.45 0 .65-.55.25-2.35Z" /></svg>
      </span>
      <span class="nav-label">FIRE</span>
    </RouterLink>
    <RouterLink class="nav-item" :class="{ active: isMine }" to="/mine">
      <span class="nav-icon-slot" aria-hidden="true">
        <svg class="nav-icon nav-icon-outline" viewBox="0 0 24 24"><circle cx="12" cy="8" r="4" /><path d="M4 21v-2a8 8 0 0 1 16 0v2" /></svg>
        <svg class="nav-icon nav-icon-filled" viewBox="0 0 24 24"><circle cx="12" cy="8" r="4.25" fill="currentColor" /><path d="M4 21v-1.6a8 8 0 0 1 16 0V21Z" fill="currentColor" /></svg>
      </span>
      <span class="nav-label">我的</span>
    </RouterLink>
  </nav>
</template>

<style scoped>
.app-nav {
  position: fixed;
  bottom: 0;
  left: 50%;
  z-index: 20;
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  align-items: center;
  box-sizing: border-box;
  width: min(100%, 430px);
  min-height: calc(var(--nav-height) + env(safe-area-inset-bottom));
  padding-bottom: env(safe-area-inset-bottom);
  transform: translateX(-50%);
  border-top: 1px solid var(--color-border-subtle);
  background: var(--color-bg-surface);
}

.nav-item:focus-visible,
.nav-add:focus-visible {
  outline-offset: -2px;
}

.nav-item {
  position: relative;
  z-index: 1;
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: center;
  gap: 4px;
  min-width: 0;
  min-height: 48px;
  padding: 0;
  border-radius: var(--radius-control);
  color: var(--color-text-secondary);
  font-size: 0.6875rem;
  font-weight: 500;
  text-decoration: none;
  transition:
    color var(--motion-feedback) var(--ease-move),
    transform var(--motion-press-out) var(--ease-settle);
}

.nav-item:active {
  transform: scale(0.96);
  transition-duration: var(--motion-press-in);
}

.nav-icon-slot {
  position: relative;
  display: grid;
  place-items: center;
  width: 23px;
  height: 23px;
}

.nav-icon {
  grid-area: 1 / 1;
  width: 23px;
  height: 23px;
  fill: none;
  stroke: currentColor;
  stroke-width: 1.7;
  stroke-linecap: round;
  stroke-linejoin: round;
  transition: opacity var(--motion-feedback) var(--ease-move);
}

.nav-icon-filled {
  opacity: 0;
  stroke: none;
}

.nav-icon-filled .knockout {
  fill: var(--color-bg-surface);
}

.nav-icon-filled .knockout-line {
  fill: none;
  stroke: var(--color-bg-surface);
  stroke-width: 2;
  stroke-linecap: round;
  stroke-linejoin: round;
}

@media (hover: hover) and (pointer: fine) {
  .nav-item:hover {
    color: var(--color-brand);
  }
}

.nav-item.active {
  color: var(--color-brand);
  font-weight: 600;
}

.nav-item.active .nav-label {
  color: var(--color-text-link);
}

.nav-item.active .nav-icon-outline {
  opacity: 0;
}

.nav-item.active .nav-icon-filled {
  opacity: 1;
}

.nav-add {
  display: grid;
  place-items: center;
  justify-self: center;
  width: 44px;
  height: 44px;
  border-radius: var(--radius-control);
  background: var(--color-btn-primary-bg);
  color: var(--color-btn-primary-fg);
  transition: background-color var(--motion-feedback) var(--ease-move);
}

.nav-add :deep(.app-icon) {
  width: 26px;
  height: 26px;
}

@media (hover: hover) and (pointer: fine) {
  .nav-add:hover {
    background: var(--color-btn-primary-bg-hover);
  }
}

.nav-add:active {
  background: var(--color-btn-primary-bg-active);
}

@media (prefers-reduced-motion: reduce) {
  .nav-item {
    transition: color var(--motion-reduced-fade) var(--ease-linear);
  }

  .nav-item:active {
    transform: none;
  }

  .nav-icon {
    transition-duration: var(--motion-reduced-fade);
  }
}
</style>
