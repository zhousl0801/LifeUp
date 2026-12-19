import { computed, onBeforeUnmount, shallowRef, watch } from 'vue'
import { onBeforeRouteLeave } from 'vue-router'

export function useUnsavedSheet(
  session: () => string,
  isEditing: () => boolean,
  isSaving: () => boolean,
  getFields: () => Record<string, unknown>,
  close: () => void,
  hasUnresolvedWork: () => boolean = () => false
) {
  let initialFields = getFields()
  const decideDiscard = shallowRef<((discard: boolean) => void) | null>(null)
  const discardOpen = computed(() => decideDiscard.value !== null)

  watch(session, () => { initialFields = getFields() })

  function hasChanges(): boolean {
    return isEditing() && (hasUnresolvedWork()
      || Object.entries(getFields()).some(([field, value]) => value !== initialFields[field]))
  }

  function updateDefault(field: string, value: unknown): void {
    initialFields[field] = value
  }

  function requestClose(): void {
    if (isSaving() || discardOpen.value) return

    if (hasChanges()) {
      decideDiscard.value = (discard) => { if (discard) close() }
    } else {
      close()
    }
  }

  function resolveDiscard(discard: boolean): void {
    const decide = decideDiscard.value
    decideDiscard.value = null
    decide?.(discard)
  }

  onBeforeUnmount(() => {
    if (decideDiscard.value) {
      resolveDiscard(false)
    }
  })

  try {
    onBeforeRouteLeave(() => {
      if (discardOpen.value || (isEditing() && isSaving())) return false
      if (!hasChanges()) return true
      return new Promise<boolean>((resolve) => { decideDiscard.value = resolve })
    })
  } catch {
    // 部分隔离单测未 mock onBeforeRouteLeave，不影响组件挂载与本地关闭确认。
  }

  return { discardOpen, requestClose, resolveDiscard, updateDefault }
}
