import Decimal from 'decimal.js'
import { defineComponent, nextTick, ref, type Ref } from 'vue'
import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { useAnimatedAmount } from './useAnimatedAmount'

let callbacks: Map<number, FrameRequestCallback>
let nextFrame: number
let views: VueWrapper[]

beforeEach(() => {
  callbacks = new Map()
  nextFrame = 1
  views = []
  vi.stubGlobal('requestAnimationFrame', vi.fn((callback: FrameRequestCallback) => {
    const id = nextFrame++
    callbacks.set(id, callback)
    return id
  }))
  vi.stubGlobal('cancelAnimationFrame', vi.fn((id: number) => {
    callbacks.delete(id)
  }))
})

afterEach(() => {
  views.forEach(view => view.unmount())
  vi.unstubAllGlobals()
})

function runFrame(now: number): void {
  const pending = [...callbacks.values()]
  callbacks.clear()
  pending.forEach(callback => callback(now))
}

function setup(
  source: Ref<number | null | undefined>,
  options: { masked?: Ref<boolean>; reducedMotion?: Ref<boolean> } = {}
) {
  let displayValue!: Readonly<Ref<Decimal.Value | null | undefined>>
  const view = mount(defineComponent({
    setup() {
      displayValue = useAnimatedAmount(source, options).displayValue
      return () => null
    }
  }))
  views.push(view)
  return { view, displayValue }
}

test('keeps the initial value static and eases a later change to the authoritative target', async () => {
  const source = ref<number | null | undefined>(100)
  const { displayValue } = setup(source)
  expect(displayValue.value).toBe(100)
  expect(requestAnimationFrame).not.toHaveBeenCalled()

  source.value = 200
  await nextTick()
  expect(displayValue.value).toBe(100)
  runFrame(0)
  runFrame(150)
  expect(displayValue.value).toBe('187.50')
  runFrame(300)
  expect(displayValue.value).toBe(200)
  expect(callbacks.size).toBe(0)
})

test('cancels the previous transition and starts the newest one from the displayed amount', async () => {
  const source = ref(100)
  const { displayValue } = setup(source)
  source.value = 200
  await nextTick()
  runFrame(0)
  runFrame(150)
  expect(displayValue.value).toBe('187.50')

  source.value = 300
  await nextTick()
  expect(callbacks.size).toBe(1)
  runFrame(450)
  runFrame(750)
  expect(displayValue.value).toBe(300)
})

test('masking and reduced motion expose only the final value', async () => {
  const source = ref(100)
  const masked = ref(false)
  const reducedMotion = ref(false)
  const { displayValue } = setup(source, { masked, reducedMotion })

  reducedMotion.value = true
  source.value = 150
  await nextTick()
  expect(displayValue.value).toBe(150)
  expect(requestAnimationFrame).not.toHaveBeenCalled()

  reducedMotion.value = false
  masked.value = true
  source.value = 200
  await nextTick()
  expect(displayValue.value).toBe(200)
  expect(requestAnimationFrame).not.toHaveBeenCalled()
})

test('unmount cancels pending animation and settles on the latest source', async () => {
  const source = ref(100)
  const { view, displayValue } = setup(source)
  source.value = 200
  await nextTick()
  expect(callbacks.size).toBe(1)

  view.unmount()
  expect(callbacks.size).toBe(0)
  expect(displayValue.value).toBe(200)
})
