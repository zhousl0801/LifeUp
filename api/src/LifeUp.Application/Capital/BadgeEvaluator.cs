using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Capital;

public static class BadgeEvaluator
{
    public static BadgeProgress Evaluate(
        BadgeRule rule,
        IReadOnlyList<AssetTrendPointDto> points,
        DateOnly today,
        bool stockNotHeld,
        string? systemTier = null)
    {
        var streak = 0;
        DateOnly? reached = null;
        decimal? current = null;
        var missing = rule.Condition == "first";
        var earlierGap = false;
        foreach (var point in points)
        {
            current = point.HasStocks || stockNotHeld ? point.TotalAssets : null;
            if (rule.Condition == "monthEnds" && (point.Date >= today ||
                point.Date.Day != DateTime.DaysInMonth(point.Date.Year, point.Date.Month)))
            {
                continue;
            }

            missing = current is null;
            if (reached is null && missing)
            {
                earlierGap = true;
            }

            streak = current >= rule.Threshold ? streak + 1 : 0;
            if (streak >= rule.Months)
            {
                reached ??= point.Date;
            }
        }

        decimal? remaining = current.HasValue ? Math.Max(0m, rule.Threshold - current.Value) : null;
        return new BadgeProgress(
            rule,
            reached,
            rule.Condition == "monthEnds" ? streak : 0,
            missing,
            earlierGap,
            remaining,
            systemTier);
    }
}
