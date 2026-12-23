<script setup lang="ts">
import { computed, ref, watch } from 'vue'

const props = withDefaults(defineProps<{
  id?: string
  modelValue: string
  label: string
  placeholder?: string
  invalid?: boolean
  unit?: string
  enterkeyhint?: 'enter' | 'done' | 'go' | 'next' | 'previous' | 'search' | 'send'
}>(), {
  placeholder: '0',
  invalid: false,
  unit: '%',
  enterkeyhint: 'next'
})

const emit = defineEmits<{
  'update:modelValue': [value: string]
}>()

const negative = ref(props.modelValue.trimStart().startsWith('-'))
let lastEmitted = props.modelValue

const magnitude = computed(() => props.modelValue.replace(/^\s*[-+]/, ''))
const signLabel = computed(() => negative.value ? '负' : '正')

watch(() => props.modelValue, (value) => {
  if (value === lastEmitted) return
  lastEmitted = value
  negative.value = value.trimStart().startsWith('-')
})

function update(nextMagnitude: string, nextNegative = negative.value): string {
  const cleanValue = nextMagnitude.replace(/^\s*[-+]+/, '')
  const next = cleanValue && nextNegative ? `-${cleanValue}` : cleanValue
  lastEmitted = next
  emit('update:modelValue', next)
  return cleanValue
}

function handleInput(event: Event): void {
  const input = event.target as HTMLInputElement
  const raw = input.value
  const trimmed = raw.trimStart()
  let nextNegative = negative.value

  if (trimmed.startsWith('-')) {
    nextNegative = true
  } else if (trimmed.startsWith('+')) {
    nextNegative = false
  }

  negative.value = nextNegative
  const cleanValue = update(raw, nextNegative)
  if (input.value !== cleanValue) {
    input.value = cleanValue
  }
}

function toggleSign(): void {
  negative.value = !negative.value
  update(magnitude.value)
}
</script>

<template>
  <span class="signed-decimal-input">
    <button
      type="button"
      class="sign-toggle"
      :class="{ negative }"
      :aria-label="negative ? '当前为负数，切换为正数' : '当前为正数，切换为负数'"
      :aria-pressed="negative"
      :title="`当前为${signLabel}数，点击切换`"
      @click="toggleSign"
    >{{ negative ? '−' : '+' }}</button>
    <input
      :id="id"
      type="text"
      :value="magnitude"
      :aria-label="label"
      :aria-invalid="invalid"
      inputmode="decimal"
      :enterkeyhint="enterkeyhint"
      autocomplete="off"
      :placeholder="placeholder"
      @input="handleInput"
    />
    <i v-if="unit" class="unit" aria-hidden="true">{{ unit }}</i>
  </span>
</template>

<style scoped>
.signed-decimal-input {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  gap: 8px;
  min-width: 0;
}

.sign-toggle {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 30px;
  width: 30px;
  height: 30px;
  padding: 0;
  border: 1px solid var(--color-border-subtle);
  border-radius: 50%;
  background: var(--color-bg-subtle);
  color: var(--color-text-secondary);
  font-size: 19px;
  font-weight: 500;
  line-height: 1;
  transition: background-color var(--motion-feedback) var(--ease-move), color var(--motion-feedback) var(--ease-move);
}

.sign-toggle::after {
  content: '';
  position: absolute;
  inset: -7px;
}

.sign-toggle.negative {
  border-color: color-mix(in srgb, var(--color-error) 24%, transparent);
  background: color-mix(in srgb, var(--color-error) 8%, var(--color-bg-surface));
  color: var(--color-error);
}

input {
  flex: 1;
}

.unit {
  flex-shrink: 0;
  color: var(--color-text-secondary);
  font-size: 12px;
  font-style: normal;
  font-weight: 500;
  pointer-events: none;
}
</style>
