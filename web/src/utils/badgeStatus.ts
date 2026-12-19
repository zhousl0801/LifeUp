import type { BadgeProgress, BadgeTier } from '../api/badges'

export const SYSTEM_BADGE_TIERS: readonly BadgeTier[] = ['A5', 'A6', 'A7', 'A8', 'A9']

export interface BadgeTierMeta {
  tier: BadgeTier
  shortThreshold: string
  title: string
  motif: string
}

export const BADGE_TIER_META: Record<BadgeTier, BadgeTierMeta> = {
  A5: { tier: 'A5', shortThreshold: '1万', title: '首次突破 1 万', motif: '圆环星' },
  A6: { tier: 'A6', shortThreshold: '10万', title: '首次突破 10 万', motif: '六边形切面' },
  A7: { tier: 'A7', shortThreshold: '100万', title: '首次突破 100 万', motif: '八角星' },
  A8: { tier: 'A8', shortThreshold: '1000万', title: '首次突破 1000 万', motif: '双环菱星' },
  A9: { tier: 'A9', shortThreshold: '1亿', title: '首次突破 1 亿', motif: '皇冠' }
}

export function isSystemBadge(badge: BadgeProgress): badge is BadgeProgress & { systemTier: BadgeTier } {
  return badge.systemTier != null && SYSTEM_BADGE_TIERS.includes(badge.systemTier)
}

export function getSystemBadges(badges: readonly BadgeProgress[]): Array<BadgeProgress & { systemTier: BadgeTier }> {
  return badges
    .filter(isSystemBadge)
    .sort((a, b) => SYSTEM_BADGE_TIERS.indexOf(a.systemTier) - SYSTEM_BADGE_TIERS.indexOf(b.systemTier))
}

export function getLegacyBadges(badges: readonly BadgeProgress[]): BadgeProgress[] {
  return badges.filter((badge) => !isSystemBadge(badge))
}

export function getHighestSystemBadge(
  badges: readonly BadgeProgress[]
): (BadgeProgress & { systemTier: BadgeTier; reachedOn: string }) | null {
  const reached = getSystemBadges(badges).filter(
    (badge): badge is BadgeProgress & { systemTier: BadgeTier; reachedOn: string } => Boolean(badge.reachedOn)
  )
  return reached.at(-1) ?? null
}

export function getNextSystemBadge(
  badges: readonly BadgeProgress[]
): (BadgeProgress & { systemTier: BadgeTier }) | null {
  const ordered = getSystemBadges(badges)
  const highest = getHighestSystemBadge(ordered)
  const minIndex = highest ? SYSTEM_BADGE_TIERS.indexOf(highest.systemTier) + 1 : 0
  return ordered.find(
    (badge) => !badge.reachedOn && SYSTEM_BADGE_TIERS.indexOf(badge.systemTier) >= minIndex
  ) ?? null
}

export function badgeStatus(b: BadgeProgress, startDate: string): string {
  if (b.reachedOn === startDate && b.reachedOn && b.rule.condition === 'first') return '建账时已达到'
  if (b.reachedOn) return (b.earlierGap ? '最早可确认于 ' : '达成于 ') + b.reachedOn
  if (b.missingData) return '待补数据'
  return b.rule.condition === 'monthEnds' ? `已连续 ${b.consecutiveMonths} / ${b.rule.months} 个月末` : '尚未达到'
}
