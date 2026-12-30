import { readOnlyRequest } from './client'

export interface QuickEntryTemplateStatus {
  id: string
  title: string
  description: string
  fileName: string
  downloadUrl: string
  available: boolean
  signed: boolean
  signedFileName: string
  unsignedFileName: string
  unsignedAvailable: boolean
  unsignedDownloadUrl: string | null
}

export interface QuickEntryStatus {
  enabled: boolean
  tokenConfigured: boolean
  previewSigningKeyConfigured: boolean
  modelConfigured: boolean
  isReady: boolean
  message: string
  maxTextLength: number
  maxRequestsPerMinute: number
  maxRequestsPerDay: number
  templates: QuickEntryTemplateStatus[]
}

export function fetchQuickEntryStatus(signal?: AbortSignal): Promise<QuickEntryStatus> {
  return readOnlyRequest<QuickEntryStatus>('/api/ingest/quick-entry/status', {
    cache: 'no-store',
    signal
  })
}
