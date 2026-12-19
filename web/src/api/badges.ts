import { apiRequest, refreshReadRequest } from './client'

export type BadgeTier = 'A5' | 'A6' | 'A7' | 'A8' | 'A9'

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
  systemTier?: BadgeTier | null
}

export interface BadgeOverview {
  version: number
  startDate: string
  badges: BadgeProgress[]
}

const path = '/api/ledger/badges'
export const fetchBadges = (fresh = false) =>
  fresh ? refreshReadRequest<BadgeOverview>(path) : apiRequest<BadgeOverview>(path)
