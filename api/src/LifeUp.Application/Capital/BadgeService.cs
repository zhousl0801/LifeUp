using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Capital;

public sealed record BadgeProgress(
    BadgeRule Rule,
    DateOnly? ReachedOn,
    int ConsecutiveMonths,
    bool MissingData,
    bool EarlierGap,
    decimal? Remaining,
    string? SystemTier = null);

public sealed record BadgeOverview(int Version, DateOnly StartDate, IReadOnlyList<BadgeProgress> Badges);

public sealed class BadgeService(ILedgerRepository repository, TrendService trends, BusinessDateProvider dates)
{
    private sealed record SystemBadgeDefinition(string Tier, BadgeRule Rule);

    private static readonly IReadOnlyList<SystemBadgeDefinition> s_systemBadges =
    [
        new("A5", new BadgeRule(new Guid("10000000-0000-0000-0000-000000000005"), "A5", "✦", 10_000m, "first", 1)),
        new("A6", new BadgeRule(new Guid("10000000-0000-0000-0000-000000000006"), "A6", "✦", 100_000m, "first", 1)),
        new("A7", new BadgeRule(new Guid("10000000-0000-0000-0000-000000000007"), "A7", "✦", 1_000_000m, "first", 1)),
        new("A8", new BadgeRule(new Guid("10000000-0000-0000-0000-000000000008"), "A8", "✦", 10_000_000m, "first", 1)),
        new("A9", new BadgeRule(new Guid("10000000-0000-0000-0000-000000000009"), "A9", "✦", 100_000_000m, "first", 1))
    ];

    private static readonly HashSet<Guid> s_systemBadgeIds =
        s_systemBadges.Select(item => item.Rule.Id).ToHashSet();

    private static readonly HashSet<decimal> s_systemFirstThresholds =
        s_systemBadges.Select(item => item.Rule.Threshold).ToHashSet();

    public async Task<BadgeOverview?> GetAsync(CancellationToken cancellationToken)
    {
        var ledger = await repository.GetReadOnlyAsync(cancellationToken);
        if (ledger is null)
        {
            return null;
        }

        return await BuildAsync(ledger, cancellationToken);
    }

    private async Task<BadgeOverview> BuildAsync(Ledger ledger, CancellationToken cancellationToken)
    {
        var today = dates.Today;
        var trend = await trends.GetAsync(TrendRange.All, today, cancellationToken);
        var points = trend?.Points ?? [];

        var progress = new List<BadgeProgress>(s_systemBadges.Count);
        foreach (var definition in s_systemBadges)
        {
            progress.Add(BadgeEvaluator.Evaluate(
                definition.Rule,
                points,
                today,
                ledger.StockNotHeld,
                definition.Tier));
        }

        foreach (var rule in ledger.GetBadges())
        {
            if (IsCoveredBySystemTier(rule))
            {
                continue;
            }

            progress.Add(BadgeEvaluator.Evaluate(rule, points, today, ledger.StockNotHeld));
        }

        return new BadgeOverview(ledger.Version, ledger.StartDate, progress);
    }

    private static bool IsCoveredBySystemTier(BadgeRule rule)
    {
        if (s_systemBadgeIds.Contains(rule.Id))
        {
            return true;
        }

        return rule.Condition == "first"
            && rule.Months == 1
            && s_systemFirstThresholds.Contains(rule.Threshold);
    }
}
