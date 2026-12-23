import { computed, nextTick, onBeforeUnmount, ref, watch, type Ref } from 'vue'

const FOCUS_VISIBLE_MARGIN = 12
const KEYBOARD_INSET_THRESHOLD = 80
const ZOOM_SCALE_THRESHOLD = 1.05
const EDITABLE_SELECTOR = 'input:not([type="hidden"]), textarea, select, [contenteditable="true"]'

function findScrollContainer(target: HTMLElement, root: HTMLElement): HTMLElement | null {
  let current = target.parentElement

  while (current) {
    const { overflowY } = window.getComputedStyle(current)
    if (/(auto|scroll)/.test(overflowY) && current.scrollHeight > current.clientHeight) {
      return current
    }
    if (current === root) break
    current = current.parentElement
  }

  return null
}

export function scrollFocusedControlIntoView(root: HTMLElement, keyboardInset: number): void {
  const activeElement = document.activeElement
  if (!(activeElement instanceof HTMLElement) || !root.contains(activeElement)) return

  const target = activeElement.matches(EDITABLE_SELECTOR)
    ? activeElement
    : activeElement.closest<HTMLElement>(EDITABLE_SELECTOR)
  if (!target || !root.contains(target)) return

  const scrollContainer = findScrollContainer(target, root)
  if (!scrollContainer) {
    target.scrollIntoView({ block: 'nearest', inline: 'nearest' })
    return
  }

  const targetRect = target.getBoundingClientRect()
  const containerRect = scrollContainer.getBoundingClientRect()
  const viewport = window.visualViewport
  const viewportTop = viewport?.offsetTop ?? 0
  const viewportBottom = viewport ? viewportTop + viewport.height : window.innerHeight - keyboardInset
  const visibleTop = Math.max(viewportTop, containerRect.top) + FOCUS_VISIBLE_MARGIN
  const visibleBottom = Math.min(viewportBottom, containerRect.bottom) - FOCUS_VISIBLE_MARGIN

  if (targetRect.bottom > visibleBottom) {
    scrollContainer.scrollTop += targetRect.bottom - visibleBottom
  } else if (targetRect.top < visibleTop) {
    scrollContainer.scrollTop -= visibleTop - targetRect.top
  }
}

export function useKeyboardAvoidance(root: Ref<HTMLElement | null>, enabled: Ref<boolean> = ref(true)) {
  const keyboardInset = ref(0)
  const viewportHeight = ref<number | null>(null)
  const keyboardOpen = computed(() => keyboardInset.value > 0)
  let viewport: VisualViewport | null = null
  let boundRoot: HTMLElement | null = null
  let focusTimer: ReturnType<typeof setTimeout> | undefined

  function resize(): void {
    if (!viewport || !root.value) return

    if ((viewport.scale ?? 1) > ZOOM_SCALE_THRESHOLD) {
      keyboardInset.value = 0
      viewportHeight.value = null
      return
    }

    const layoutHeight = window.innerHeight || document.documentElement.clientHeight
    const occluded = Math.max(0, Math.round(layoutHeight - viewport.height - viewport.offsetTop))
    keyboardInset.value = occluded > KEYBOARD_INSET_THRESHOLD ? occluded : 0
    viewportHeight.value = keyboardInset.value > 0 ? Math.max(200, Math.floor(viewport.height)) : null

    void nextTick(() => {
      if (root.value) scrollFocusedControlIntoView(root.value, keyboardInset.value)
    })
  }

  function scheduleResize(): void {
    if (focusTimer !== undefined) clearTimeout(focusTimer)
    focusTimer = setTimeout(resize, 50)
  }

  function handleFocusIn(event: FocusEvent): void {
    const target = event.target
    if (!(target instanceof HTMLElement) || !target.closest(EDITABLE_SELECTOR)) return
    scheduleResize()
  }

  function handleFocusOut(): void {
    if (keyboardInset.value > 0) scheduleResize()
  }

  function clearTimers(): void {
    if (focusTimer !== undefined) clearTimeout(focusTimer)
    focusTimer = undefined
  }

  function unbind(): void {
    boundRoot?.removeEventListener('focusin', handleFocusIn)
    boundRoot?.removeEventListener('focusout', handleFocusOut)
    viewport?.removeEventListener('resize', resize)
    viewport?.removeEventListener('scroll', resize)
    viewport = null
    boundRoot = null
    keyboardInset.value = 0
    viewportHeight.value = null
    clearTimers()
  }

  watch([root, enabled], ([element, isEnabled]) => {
    unbind()
    if (!element || !isEnabled || !window.visualViewport) return

    viewport = window.visualViewport
    boundRoot = element
    element.addEventListener('focusin', handleFocusIn)
    element.addEventListener('focusout', handleFocusOut)
    viewport.addEventListener('resize', resize)
    viewport.addEventListener('scroll', resize)
    resize()
  }, { immediate: true, flush: 'post' })

  onBeforeUnmount(unbind)

  return { keyboardInset, keyboardOpen, viewportHeight }
}
