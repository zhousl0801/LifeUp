<script lang="ts">
// Vue IDs are scoped to an application. Separate roots can share one document.
let pulseInstance = 0
</script>

<script setup lang="ts">
import { onBeforeUnmount, onMounted, shallowRef, useId, watch } from 'vue'
import { useReducedMotion } from '../composables/useReducedMotion'

const props = defineProps<{ phase: 'waiting' | 'connected' | 'unavailable'; attempt: number }>()
const emit = defineEmits<{ morphed: [] }>()

type Point = [x: number, y: number]
type Segment = [start: Point, control1: Point, control2: Point, end: Point]

const N = 17
const STEP = 12
const HEADX = 188
const MID = 46
const TOP = 14
const BOT = 70
const BASE = 80
const SPEED = 26

const enterMs = 480
const morphMs = 340
const flattenMs = 650
const contextFadeMs = 200
const rippleMs = 1_800

const id = `startup-pulse-${useId()}-${pulseInstance++}`
const areaId = `${id}-area`
const leftFadeId = `${id}-left-fade`
const maskId = `${id}-mask`
const clipId = `${id}-clip`
const reduced = useReducedMotion()

function lerp(from: number, to: number, progress: number): number {
  return from + (to - from) * progress
}

function mix(from: Point, to: Point, progress: number): Point {
  return [lerp(from[0], to[0], progress), lerp(from[1], to[1], progress)]
}

// Invert the x coordinate of the same easing curves used by the CSS tokens.
function easing(x1: number, y1: number, x2: number, y2: number) {
  const sample = (t: number, a: number, b: number) => 3 * t * (1 - t) * ((1 - t) * a + t * b) + t ** 3
  return (progress: number) => {
    if (progress <= 0 || progress >= 1) return progress
    let low = 0
    let high = 1
    for (let i = 0; i < 16; i++) {
      const t = (low + high) / 2
      if (sample(t, x1, x2) < progress) low = t
      else high = t
    }
    return sample((low + high) / 2, y1, y2)
  }
}

const easeEnter = easing(0.16, 1, 0.3, 1)
const easeSettle = easing(0.22, 0.8, 0.24, 1)

function split([a, b, c, d]: Segment, t: number): [Segment, Segment] {
  const ab = mix(a, b, t)
  const bc = mix(b, c, t)
  const cd = mix(c, d, t)
  const abc = mix(ab, bc, t)
  const bcd = mix(bc, cd, t)
  const tip = mix(abc, bcd, t)
  return [[a, ab, abc, tip], [tip, bcd, cd, d]]
}

function line(start: Point, end: Point): Segment {
  return [start, mix(start, end, 1 / 3), mix(start, end, 2 / 3), end]
}

const iconPoints: Point[] = [[16, 41], [27, 29], [35, 35], [48, 20]]
const logo: Point[] = iconPoints.map(([x, y]) => [72 + (x - 16) * 3, 12 + (y - 20) * 3])

function logoSegments(count: number): Segment[] {
  // Reserve at least one segment per side so every brand corner survives.
  const first = Math.max(1, Math.round(count * 0.38))
  const second = Math.max(1, Math.round(count * 0.24))
  const intervals = [first, second, count - first - second]
  return intervals.flatMap((steps, side) => {
    const start = logo[side]!
    const end = logo[side + 1]!
    return Array.from({ length: steps }, (_, i) => line(mix(start, end, i / steps), mix(start, end, (i + 1) / steps)))
  })
}

function nextHeight(previous: number): number {
  const noise = (Math.random() + Math.random() + Math.random() - 1.5) * 10
  return Math.max(TOP, Math.min(BOT, previous + noise + (MID - previous) * 0.14))
}

const heights: number[] = [MID + 8]
for (let i = 1; i < N + 3; i++) heights.push(nextHeight(heights[i - 1]!))

let speed = SPEED
let scroll = 0
let offset = 0
let tickOrigins: number[] = []
let flatness = 0

function advanceWave(distance: number): void {
  scroll += distance
  offset += distance
  while (offset >= STEP) {
    offset -= STEP
    heights.shift()
    heights.push(nextHeight(heights[heights.length - 1]!))
  }
  tickOrigins = tickOrigins.filter(origin => HEADX - (scroll - origin) > 0)
}

function waveSegments(tipX: number): Segment[] {
  const y = (i: number) => lerp(heights[i]!, MID, flatness)
  const segments: Segment[] = []
  for (let i = 1; i <= N; i++) {
    const x = HEADX - (N - i) * STEP - offset
    const left = Math.max(0, x)
    const right = Math.min(tipX, x + STEP)
    if (left > right) continue
    const start: Point = [x, y(i)]
    const end: Point = [x + STEP, y(i + 1)]
    // Equally spaced x controls make x linear in t, including the cropped segment.
    const segment: Segment = [
      start, [x + STEP / 3, start[1] + (end[1] - y(i - 1)) / 6],
      [x + STEP * 2 / 3, end[1] - (y(i + 2) - start[1]) / 6], end
    ]
    const [throughTip] = split(segment, (right - x) / STEP)
    segments.push(left === x ? throughTip : split(throughTip, (left - x) / (right - x))[1])
  }
  return segments
}

function pointText([x, y]: Point): string {
  return `${x.toFixed(3)} ${y.toFixed(3)}`
}

function draw(segments: Segment[], clipX: number, context: number, fill: number, tension = 1, ripple = 0,
  tipOpacity = Math.min(1, clipX / 12)) {
  const start = segments[0]![0]
  const tip = segments[segments.length - 1]![3]
  const path = `M${pointText(start)}` + segments.map(([, a, b, end]) =>
    tension === 0 ? `L${pointText(end)}` : `C${pointText(a)} ${pointText(b)} ${pointText(end)}`).join('')
  return {
    segments, path, area: `${path}L${tip[0]} ${BASE}H${start[0]}Z`, tip, clipX, context, fill, tension, ripple, tipOpacity,
    ticks: tickOrigins.map(origin => `M${HEADX - (scroll - origin)} ${BASE}v-5`).join('')
  }
}

function staticDrawing() {
  return props.phase === 'unavailable'
    ? draw([line([0, MID], [HEADX, MID])], 240, 1, 0)
    : draw(logoSegments(3), 240, 0, 0, 0)
}

const drawing = shallowRef(
  reduced.value || props.phase !== 'waiting' ? staticDrawing() : draw(waveSegments(0), 0, 1, 0)
)
let entryElapsed = props.phase === 'waiting' && !reduced.value ? 0 : enterMs
let phaseElapsed = 0
let rippleElapsed = 0
let initialSpeed = speed
let initialFlatness = flatness
let source: Segment[] = []
let target: Segment[] = []
let morphStart = drawing.value
let frameId: number | undefined
let lastFrame = 0

function paintWave(): void {
  const reveal = easeEnter(entryElapsed / enterMs)
  const ripple = easeSettle((rippleElapsed % rippleMs) / rippleMs)
  drawing.value = draw(waveSegments(HEADX * reveal), HEADX * reveal, 1, reveal * (1 - flatness), 1, ripple)
}

function prepareMorph(): void {
  morphStart = drawing.value
  source = [...morphStart.segments]
  while (source.length < 3) {
    source.splice(0, 1, ...split(source[0]!, 0.5))
  }
  target = logoSegments(source.length)
}

function paintMorph(): void {
  if (phaseElapsed === morphMs) {
    drawing.value = staticDrawing()
    return
  }
  const progress = easeSettle(phaseElapsed / morphMs)
  const tension = 1 - progress
  const segments = source.map(([a, b, c, d], i): Segment => {
    const start = mix(a, target[i]![0], progress)
    const end = mix(d, target[i]![3], progress)
    const [, straightA, straightB] = line(start, end)
    const [, originalA, originalB] = line(a, d)
    // Preserve the clipped Catmull-Rom controls at the start and remove their curvature at the logo.
    return [
      start,
      [straightA[0] + (b[0] - originalA[0]) * tension, straightA[1] + (b[1] - originalA[1]) * tension],
      [straightB[0] + (c[0] - originalB[0]) * tension, straightB[1] + (c[1] - originalB[1]) * tension],
      end
    ]
  })
  const context = Math.max(0, 1 - phaseElapsed / contextFadeMs)
  drawing.value = draw(
    segments, 240, morphStart.context * context, morphStart.fill * context,
    morphStart.tension * tension, 0, lerp(morphStart.tipOpacity, 1, progress)
  )
}

function startFrames(from = performance.now()): void {
  if (frameId !== undefined || reduced.value || document.hidden) return
  if (props.phase === 'connected' && phaseElapsed >= morphMs) return
  if (props.phase === 'unavailable' && phaseElapsed >= flattenMs) return
  lastFrame = from
  frameId = requestAnimationFrame(frame)
}

function stopFrames(): void {
  if (frameId !== undefined) cancelAnimationFrame(frameId)
  frameId = undefined
}

function frame(now: number): void {
  frameId = undefined
  if (document.hidden || reduced.value) return
  const delta = Math.max(0, now - lastFrame)
  if (props.phase === 'connected') {
    phaseElapsed = Math.min(morphMs, phaseElapsed + delta)
    paintMorph()
    if (phaseElapsed === morphMs) emit('morphed')
  } else {
    phaseElapsed += delta
    const wasRevealed = entryElapsed >= enterMs
    entryElapsed = Math.min(enterMs, entryElapsed + delta)
    const waiting = props.phase === 'waiting'
    if (waiting && wasRevealed) rippleElapsed += delta
    const progress = easeSettle(Math.min(1, phaseElapsed / flattenMs))
    speed = lerp(initialSpeed, waiting ? SPEED : 0, progress)
    flatness = lerp(initialFlatness, waiting ? 0 : 1, progress)
    advanceWave(speed * Math.min(delta, 50) / 1000)
    paintWave()
  }
  startFrames(now)
}

function drawStatic(): void {
  phaseElapsed = props.phase === 'connected' ? morphMs : flattenMs
  entryElapsed = enterMs
  speed = 0
  flatness = props.phase === 'unavailable' ? 1 : 0
  drawing.value = staticDrawing()
}

watch(() => props.phase, () => {
  stopFrames()
  if (reduced.value) {
    drawStatic()
    return
  }
  phaseElapsed = 0
  rippleElapsed = 0
  initialSpeed = speed
  initialFlatness = flatness
  if (props.phase === 'connected') prepareMorph()
  startFrames()
})

watch(() => props.attempt, (attempt, previous) => {
  if (attempt < previous) tickOrigins = []
  if (!reduced.value && props.phase === 'waiting' && attempt >= 2 && attempt > previous) {
    tickOrigins.push(scroll)
  }
})

watch(reduced, (value) => {
  stopFrames()
  if (value) {
    tickOrigins = []
    drawStatic()
  } else {
    if (props.phase === 'waiting') {
      phaseElapsed = 0
      rippleElapsed = 0
      initialSpeed = speed
      initialFlatness = flatness
    }
    startFrames()
  }
})

function syncVisibility(): void {
  if (document.hidden) stopFrames()
  else startFrames()
}

onMounted(() => {
  document.addEventListener('visibilitychange', syncVisibility)
  if (props.phase !== 'waiting') {
    drawStatic()
    if (props.phase === 'connected' && !reduced.value) emit('morphed')
  } else {
    if (props.attempt >= 2 && !reduced.value) tickOrigins.push(scroll)
    startFrames()
  }
})

onBeforeUnmount(() => {
  document.removeEventListener('visibilitychange', syncVisibility)
  stopFrames()
})
</script>

<template>
  <svg class="startup-pulse" :data-phase="phase" viewBox="0 0 240 88" aria-hidden="true">
    <defs>
      <linearGradient :id="areaId" x2="0%" y2="100%">
        <stop offset="0%" stop-color="currentColor" stop-opacity=".14" />
        <stop offset="100%" stop-color="currentColor" stop-opacity="0" />
      </linearGradient>
      <linearGradient :id="leftFadeId" gradientUnits="userSpaceOnUse" x1="0" x2="96">
        <stop offset="0%" stop-color="white" :stop-opacity="1 - drawing.tension" />
        <stop offset="100%" stop-color="white" />
      </linearGradient>
      <mask :id="maskId" maskUnits="userSpaceOnUse" x="-5" y="0" width="250" height="88">
        <rect x="-5" width="250" height="88" :fill="`url(#${leftFadeId})`" />
      </mask>
      <clipPath :id="clipId">
        <rect y="-6" :width="drawing.clipX" height="100" />
      </clipPath>
    </defs>
    <g :opacity="drawing.context">
      <line class="pulse-baseline" x1="0" x2="240" :y1="BASE" :y2="BASE" />
      <path class="pulse-ticks" :d="drawing.ticks" :mask="`url(#${maskId})`" />
    </g>
    <g :mask="`url(#${maskId})`" :clip-path="`url(#${clipId})`">
      <path v-if="drawing.fill > 0" :d="drawing.area" :fill="`url(#${areaId})`" :opacity="drawing.fill" />
      <path class="pulse-trace" :d="drawing.path" :stroke-width="lerp(3, 2.5, drawing.tension)" />
    </g>
    <g :transform="`translate(${drawing.tip.join(' ')})`" :opacity="drawing.tipOpacity">
      <circle
        v-if="phase === 'waiting' && !reduced && drawing.clipX >= HEADX"
        class="pulse-ring"
        :r="lerp(4, 13, drawing.ripple)"
        :opacity="0.45 * (1 - drawing.ripple)"
      />
      <circle class="pulse-dot" :r="lerp(4.6, 4, drawing.tension)" />
    </g>
  </svg>
</template>

<style scoped>
.startup-pulse {
  display: block;
  width: 240px;
  height: 88px;
  overflow: visible;
  color: var(--color-brand);
}

.startup-pulse[data-phase='unavailable'] {
  color: var(--color-text-placeholder);
}

.pulse-baseline {
  stroke: var(--color-border-subtle);
  stroke-dasharray: 2 4;
}

.pulse-ticks {
  stroke: var(--color-border-default);
}

.pulse-trace {
  fill: none;
  stroke: currentColor;
  stroke-linecap: round;
  stroke-linejoin: round;
}

.pulse-ring {
  fill: none;
  stroke: currentColor;
  stroke-width: 1;
}

.pulse-dot {
  fill: currentColor;
}

[data-phase='unavailable'] .pulse-dot {
  fill: var(--color-bg-page);
  stroke: currentColor;
  stroke-width: 1.5;
}
</style>
