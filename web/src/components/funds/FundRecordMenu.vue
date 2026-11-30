<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, useId, useTemplateRef } from 'vue'
import AppIcon from '../AppIcon.vue'

defineProps<{ hasPositions: boolean }>()
const emit = defineEmits<{ select: [action: 'opening' | 'buy' | 'sell'] }>()

const open = ref(false)
const menuId = useId()
const root = useTemplateRef<HTMLElement>('root')
const trigger = useTemplateRef<HTMLButtonElement>('trigger')
const menu = useTemplateRef<HTMLElement>('menu')

function enabledItems(): HTMLButtonElement[] {
  return Array.from(menu.value?.querySelectorAll<HTMLButtonElement>('button:not(:disabled)') ?? [])
}

async function openMenu(last = false): Promise<void> {
  open.value = true
  await nextTick()
  enabledItems().at(last ? -1 : 0)?.focus()
}

function closeMenu(): void {
  open.value = false
  trigger.value?.focus()
}

function onEscape(event: KeyboardEvent): void {
  if (!open.value) return
  event.stopPropagation()
  event.preventDefault()
  closeMenu()
}

function toggleMenu(): void {
  if (open.value) closeMenu()
  else void openMenu()
}

function select(action: 'opening' | 'buy' | 'sell'): void {
  closeMenu()
  emit('select', action)
}

function onOutsideClick(event: MouseEvent): void {
  if (open.value && event.target instanceof Node && !root.value?.contains(event.target)) closeMenu()
}

function onMenuKeydown(event: KeyboardEvent): void {
  if (event.key === 'Tab') {
    closeMenu()
    return
  }

  const items = enabledItems()
  if (!items.length) return
  const current = items.findIndex((item) => item === document.activeElement)
  const keys: Record<string, number> = {
    ArrowDown: (current + 1) % items.length,
    ArrowUp: (current - 1 + items.length) % items.length,
    Home: 0,
    End: items.length - 1
  }
  const next = keys[event.key]
  if (next === undefined) return
  event.preventDefault()
  items[next]?.focus()
}

onMounted(() => document.addEventListener('click', onOutsideClick, true))
onBeforeUnmount(() => document.removeEventListener('click', onOutsideClick, true))
</script>

<template>
  <div ref="root" class="investment-actions" @keydown.escape="onEscape">
    <button
      ref="trigger"
      type="button"
      class="icon-button"
      aria-label="记录投资"
      aria-haspopup="menu"
      :aria-expanded="open"
      :aria-controls="open ? menuId : undefined"
      @click="toggleMenu"
      @keydown.down.prevent="openMenu()"
      @keydown.up.prevent="openMenu(true)"
    ><AppIcon name="plus" /></button>
    <div
      v-if="open"
      :id="menuId"
      ref="menu"
      class="funds-actions"
      role="menu"
      aria-label="记录投资"
      @keydown="onMenuKeydown"
    >
      <button type="button" class="action-secondary" role="menuitem" tabindex="-1" @click="select('opening')">录入持仓</button>
      <button type="button" class="action-primary" role="menuitem" tabindex="-1" :disabled="!hasPositions" @click="select('buy')">买入</button>
      <button type="button" class="action-secondary" role="menuitem" tabindex="-1" :disabled="!hasPositions" @click="select('sell')">卖出</button>
    </div>
  </div>
</template>

<style scoped>
.investment-actions {
  position: relative;
}

.funds-actions {
  position: absolute;
  top: 43px;
  right: 0;
  z-index: 30;
  display: grid;
  gap: 6px;
  width: 180px;
  padding: 10px;
  border: 0;
  border-radius: var(--radius-card);
  background: var(--color-bg-surface);
  box-shadow: var(--shadow-float);
  transform-origin: top right;
  animation: funds-popover-in var(--motion-content-in) var(--ease-enter);
}

@keyframes funds-popover-in {
  from {
    opacity: 0;
    transform: translate3d(0, -4px, 0) scale(0.96);
  }
  to {
    opacity: 1;
    transform: translate3d(0, 0, 0) scale(1);
  }
}

.funds-actions button {
  min-height: 44px;
  padding: 0 14px;
  font-size: 0.875rem;
  font-weight: 600;
  text-align: center;
}

@media (prefers-reduced-motion: reduce) {
  .funds-actions {
    animation: none;
  }
}
</style>
