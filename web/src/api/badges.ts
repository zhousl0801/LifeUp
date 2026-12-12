import { apiRequest, refreshReadRequest } from './client'

export interface BadgeRule {
  id: string
  name: string
  icon: string
  threshold: number
  condition: 'first' | 'monthEnds'
  months: number
}

export interface BadgeProgress {
  rule: BadgeRule
  reachedOn: string | null
  consecutiveMonths: number
  missingData: boolean
  earlierGap: boolean
  remaining: number | null
}

export interface BadgeOverview {
  version: number
  startDate: string
  badges: BadgeProgress[]
}

const path = '/api/ledger/badges'
export const fetchBadges = (fresh = false) => fresh ? refreshReadRequest<BadgeOverview>(path) : apiRequest<BadgeOverview>(path)
export const saveBadge = (rule: BadgeRule, version: number) => apiRequest<BadgeOverview>(
  `${path}/${rule.id}`, { method: 'PUT', body: JSON.stringify({ version, rule }) })
export const deleteBadge = (id: string, version: number) => apiRequest<BadgeOverview>(
  `${path}/${id}?version=${version}`, { method: 'DELETE' })
