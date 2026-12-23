import { mount } from '@vue/test-utils'
import { defineComponent, nextTick, ref } from 'vue'
import { afterEach, expect, test, vi } from 'vitest'
import { scrollFocusedControlIntoView, useKeyboardAvoidance } from './useKeyboardAvoidance'

function stubVisualViewport(initial = { height: 844, offsetTop: 0, scale: 1 }) {
  const listeners = new Map<string, Set<EventListener>>()
  const visualViewport = {
    ...initial,
    addEventListener(type: string, listener: EventListener) {
      const set = listeners.get(type) ?? new Set()
      set.add(listener)
      listeners.set(type, set)
    },
    removeEventListener(type: string, listener: EventListener) {
      listeners.get(type)?.delete(listener)
    }
  }
  const emit = (type: string) => {
    for (const listener of listeners.get(type) ?? []) listener(new Event(type))
  }
  vi.stubGlobal('innerHeight', 844)
  vi.stubGlobal('visualViewport', visualViewport)
  return { visualViewport, emit }
}

afterEach(() => {
  vi.unstubAllGlobals()
  document.body.innerHTML = ''
})

test('tracks keyboard inset on viewport shrink and ignores pinch-zoom scale changes', async () => {
  const { visualViewport, emit } = stubVisualViewport()
  let state!: ReturnType<typeof useKeyboardAvoidance>
  const Host = defineComponent({
    setup() {
      const root = ref<HTMLElement | null>(null)
      state = useKeyboardAvoidance(root)
      return { root }
    },
    template: '<div ref="root"><input type="text" /></div>'
  })

  const view = mount(Host, { attachTo: document.body })
  try {
    await nextTick()
    expect(state.keyboardOpen.value).toBe(false)
    expect(state.viewportHeight.value).toBeNull()

    visualViewport.height = 520
    emit('resize')
    await nextTick()
    expect(state.keyboardOpen.value).toBe(true)
    expect(state.keyboardInset.value).toBe(324)
    expect(state.viewportHeight.value).toBe(520)

    // Pinch-zoom shrinks visualViewport.height with scale > 1 and must not trigger keyboard avoidance
    visualViewport.scale = 1.6
    visualViewport.height = 420
    emit('resize')
    await nextTick()
    expect(state.keyboardOpen.value).toBe(false)
    expect(state.keyboardInset.value).toBe(0)
    expect(state.viewportHeight.value).toBeNull()
  } finally {
    view.unmount()
  }
})

test('scrolls focused input above visualViewport bottom with 12px margin', () => {
  stubVisualViewport({ height: 500, offsetTop: 20, scale: 1 })
  const root = document.createElement('div')
  const scroller = document.createElement('div')
  scroller.style.overflowY = 'auto'
  const input = document.createElement('input')
  scroller.append(input)
  root.append(scroller)
  document.body.append(root)

  Object.defineProperty(scroller, 'scrollHeight', { value: 900 })
  Object.defineProperty(scroller, 'clientHeight', { value: 400 })
  scroller.scrollTop = 10
  vi.spyOn(scroller, 'getBoundingClientRect').mockReturnValue({
    top: 100, bottom: 600, left: 0, right: 390, width: 390, height: 500, x: 0, y: 100, toJSON: () => ({})
  })
  // visibleBottom = min(20 + 500, 600) - 12 = 508; target.bottom = 550 => delta = +42
  vi.spyOn(input, 'getBoundingClientRect').mockReturnValue({
    top: 510, bottom: 550, left: 16, right: 374, width: 358, height: 40, x: 16, y: 510, toJSON: () => ({})
  })

  input.focus()
  scrollFocusedControlIntoView(root, 0)
  expect(scroller.scrollTop).toBe(52)
})
