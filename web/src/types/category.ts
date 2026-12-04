import type { EntryKind } from './entry'

export interface EntryCategory {
  id: string
  kind: EntryKind
  name: string
  sortOrder: number
  isActive: boolean
  systemKey: string | null
  iconKey?: string | null
  parentId?: string | null
  isGroup?: boolean
  entryCount?: number
}

export interface CreateCategoryInput {
  kind: EntryKind
  name: string
  iconKey?: string
  parentId?: string
  isGroup?: boolean
}
