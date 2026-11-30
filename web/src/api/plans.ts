import type {
  PlanCalendar,
  PlanOccurrence,
  PlanOccurrencePage,
  PlanOverview,
  PlanRunResult,
  SavePlanInput
} from '../types/plan'
import { apiRequest } from './client'

export function fetchPlanOverview(options?: { fresh?: boolean }): Promise<PlanOverview> {
  return options?.fresh
    ? apiRequest('/api/ledger/plans', { cache: 'no-store' })
    : apiRequest('/api/ledger/plans')
}

export function fetchPlanOccurrences(page: number, pageSize = 10): Promise<PlanOccurrencePage> {
  return apiRequest<PlanOccurrencePage>(`/api/ledger/plans/occurrences?page=${page}&pageSize=${pageSize}`)
}

export function fetchPlanCalendar(year: number, month: number): Promise<PlanCalendar> {
  return apiRequest<PlanCalendar>(`/api/ledger/plans/calendar?year=${year}&month=${month}`)
}

export function savePlan(input: SavePlanInput): Promise<unknown> {
  return apiRequest('/api/ledger/plans', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}

export function pausePlan(planId: string, requestId: string, expectedVersion?: number | null): Promise<unknown> {
  return apiRequest(`/api/ledger/plans/${encodeURIComponent(planId)}/pause`, {
    method: 'POST',
    body: JSON.stringify({ requestId, expectedVersion: expectedVersion ?? undefined })
  })
}

export function resumePlan(planId: string, requestId: string, expectedVersion?: number | null): Promise<unknown> {
  return apiRequest(`/api/ledger/plans/${encodeURIComponent(planId)}/resume`, {
    method: 'POST',
    body: JSON.stringify({ requestId, expectedVersion: expectedVersion ?? undefined })
  })
}

export function deletePlan(planId: string, requestId: string): Promise<unknown> {
  return apiRequest(`/api/ledger/plans/${encodeURIComponent(planId)}`, {
    method: 'DELETE',
    body: JSON.stringify({ requestId })
  })
}

export function skipOccurrence(occurrenceId: string, requestId: string): Promise<unknown> {
  return apiRequest(`/api/ledger/plans/occurrences/${encodeURIComponent(occurrenceId)}/skip`, {
    method: 'POST',
    body: JSON.stringify({ requestId })
  })
}

export function retryOccurrence(occurrenceId: string, requestId: string): Promise<unknown> {
  return apiRequest(`/api/ledger/plans/occurrences/${encodeURIComponent(occurrenceId)}/retry`, {
    method: 'POST',
    body: JSON.stringify({ requestId })
  })
}

export interface RecordOccurrenceResult {
  occurrence: PlanOccurrence
  recorded: boolean
  error: string | null
}

export function recordOccurrence(occurrenceId: string, requestId: string): Promise<RecordOccurrenceResult> {
  return apiRequest<RecordOccurrenceResult>(`/api/ledger/plans/occurrences/${encodeURIComponent(occurrenceId)}/record`, {
    method: 'POST',
    body: JSON.stringify({ requestId })
  })
}

export function runPlans(): Promise<PlanRunResult> {
  return apiRequest<PlanRunResult>('/api/ledger/plans/run', { method: 'POST' })
}
