import { readonly, ref } from 'vue'
import { toast as sonnerToast } from 'vue-sonner'

export type MessageTone = 'success' | 'error' | 'info'

export interface MessageOptions {
  duration?: number
}

export interface MessageItem {
  id: number
  tone: MessageTone
  text: string
  duration: number
}

const maxVisible = 3
const defaultDuration: Record<MessageTone, number> = {
  success: 2800,
  error: 6000,
  info: 3600
}

const items = ref<MessageItem[]>([])
const timers = new Map<number, ReturnType<typeof setTimeout>>()
let sequence = 0

function removeLocal(id: number): void {
  const timer = timers.get(id)

  if (timer) {
    clearTimeout(timer)
    timers.delete(id)
  }

  items.value = items.value.filter((item) => item.id !== id)
}

function dismissSonner(id?: number): void {
  if (typeof requestAnimationFrame === 'function') {
    sonnerToast.dismiss(id)
  }
}

function dismiss(id: number): void {
  removeLocal(id)
  dismissSonner(id)
}

function schedule(item: MessageItem): void {
  if (item.duration <= 0) {
    return
  }

  timers.set(item.id, setTimeout(() => dismiss(item.id), item.duration))
}

function emitSonner(item: MessageItem, text: string | (() => string)): void {
  const options = {
    id: item.id,
    duration: item.duration <= 0 ? Number.POSITIVE_INFINITY : item.duration,
    onDismiss: () => removeLocal(item.id),
    onAutoClose: () => removeLocal(item.id)
  }

  if (item.tone === 'success') {
    sonnerToast.success(text, options)
  } else if (item.tone === 'error') {
    sonnerToast.error(text, options)
  } else {
    sonnerToast.info(text, options)
  }
}

function push(tone: MessageTone, text: string | (() => string), options: MessageOptions = {}): number {
  const content = typeof text === 'function' ? text : text.trim()

  if (!content) {
    return 0
  }

  const duration = options.duration ?? defaultDuration[tone]
  const existing = typeof content === 'string'
    ? items.value.find((item) => item.tone === tone && item.text === content)
    : undefined

  if (existing) {
    const timer = timers.get(existing.id)

    if (timer) {
      clearTimeout(timer)
      timers.delete(existing.id)
    }

    existing.duration = duration
    emitSonner(existing, content)
    schedule(existing)
    return existing.id
  }

  if (items.value.length >= maxVisible && items.value[0]) {
    dismiss(items.value[0].id)
  }

  const item: MessageItem = {
    id: ++sequence,
    tone,
    get text() { return typeof content === 'function' ? content() : content },
    duration
  }

  items.value.push(item)
  emitSonner(item, content)
  schedule(item)
  return item.id
}

function clear(): void {
  for (const timer of timers.values()) {
    clearTimeout(timer)
  }

  timers.clear()
  items.value = []
  dismissSonner()
}

export const toast = {
  success: (text: string | (() => string), options?: MessageOptions) => push('success', text, options),
  error: (text: string | (() => string), options?: MessageOptions) => push('error', text, options),
  info: (text: string, options?: MessageOptions) => push('info', text, options),
  dismiss,
  clear
}

export function useMessages() {
  return {
    messages: readonly(items),
    dismiss,
    clear
  }
}
