import type { BadgeProgress } from '../api/badges'

export function badgeStatus(b: BadgeProgress, startDate: string) {
  if (b.reachedOn === startDate && b.reachedOn && b.rule.condition === 'first') return '建账时已达到'
  if (b.reachedOn) return (b.earlierGap ? '最早可确认于 ' : '达成于 ') + b.reachedOn
  if (b.missingData) return '待补数据'
  return b.rule.condition === 'monthEnds' ? `已连续 ${b.consecutiveMonths} / ${b.rule.months} 个月末` : '尚未达到'
}
