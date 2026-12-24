import Decimal from 'decimal.js'
import {
  onActivated,
  onDeactivated,
  onScopeDispose,
  computed,
  shallowRef,
  watch,
  type Ref
} from 'vue'
import { useReducedMotion } from './useReducedMotion'

interface AnimatedAmountOptions {
  masked?: Readonly<Ref<boolean>>
  reducedMotion?: Readonly<Ref<boolean>>
  duration?: number
}

export function useAnimatedAmount(
  source: Readonly<Ref<number | null | undefined>>,
  options: AnimatedAmountOptions = {}
) {
  const displayed = shallowRef<Decimal.Value | null | undefined>(source.value)
  const reducedMotion = options.reducedMotion ?? useReducedMotion()
  const duration = options.duration ?? 300
  let frame: number | null = null
  let active = true

  function cancelFrame(): void {
    if (frame !== null) {
      cancelAnimationFrame(frame)
      frame = null
    }
  }

  function settle(): void {
    cancelFrame()
    displayed.value = source.value
  }

  function animate(fromValue: Decimal.Value | null | undefined, target: number): void {
    if (typeof window === 'undefined' || typeof window.requestAnimationFrame !== 'function') {
      displayed.value = target
      return
    }

    const from = new Decimal(fromValue ?? target)
    const destination = new Decimal(target)
    const delta = destination.minus(from)
    let startedAt: number | null = null

    const tick = (now: number) => {
      startedAt ??= now
      const progress = duration <= 0 ? 1 : Math.min(1, (now - startedAt) / duration)
      const eased = 1 - Math.pow(1 - progress, 3)

      if (progress >= 1) {
        frame = null
        displayed.value = target
        return
      }

      displayed.value = from.plus(delta.mul(eased)).toFixed(2)
      frame = requestAnimationFrame(tick)
    }

    frame = requestAnimationFrame(tick)
  }

  watch(
    [source, () => options.masked?.value ?? false, reducedMotion],
    ([target, masked, reduced], [previousTarget]) => {
      cancelFrame()

      if (!active || masked || reduced || previousTarget === null || previousTarget === undefined
        || target === null || target === undefined || target === previousTarget) {
        displayed.value = target
        return
      }

      animate(displayed.value, target)
    }
  )

  onDeactivated(() => {
    active = false
    settle()
  })

  onActivated(() => {
    active = true
    settle()
  })

  onScopeDispose(settle)

  return { displayValue: computed(() => displayed.value) }
}
