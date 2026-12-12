using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Capital;

public sealed record BadgeProgress(BadgeRule Rule, DateOnly? ReachedOn, int ConsecutiveMonths,
    bool MissingData, bool EarlierGap, decimal? Remaining);

public sealed record BadgeOverview(int Version, DateOnly StartDate, IReadOnlyList<BadgeProgress> Badges);

public sealed class BadgeService(ILedgerRepository repository, TrendService trends, BusinessDateProvider dates)
{
    public async Task<BadgeOverview?> GetAsync(CancellationToken cancellationToken)
    {
        var ledger = await repository.GetReadOnlyAsync(cancellationToken);
        return ledger is null ? null : await BuildAsync(ledger, cancellationToken);
    }

    public async Task<BadgeOverview?> ChangeAsync(Guid id, BadgeRule? rule, int version, CancellationToken cancellationToken)
    {
        var ledger = await repository.GetForUpdateAsync(cancellationToken);
        if (ledger is null)
        {
            return null;
        }

        var current = ledger.GetBadges().FirstOrDefault(item => item.Id == id);
        if (current != rule)
        {
            if (ledger.Version != version)
            {
                throw new ConcurrencyConflictException(new InvalidOperationException("勋章配置版本已变化。"));
            }

            ledger.ChangeBadge(id, rule, dates.UtcNow);
            await repository.SaveChangesAsync(cancellationToken);
        }

        return await BuildAsync(ledger, cancellationToken);
    }

    private async Task<BadgeOverview> BuildAsync(Ledger ledger, CancellationToken cancellationToken)
    {
        var rules = ledger.GetBadges();
        if (rules.Count == 0)
        {
            return new BadgeOverview(ledger.Version, ledger.StartDate, []);
        }

        var today = dates.Today;
        var trend = await trends.GetAsync(TrendRange.All, today, cancellationToken);
        var progress = rules.Select(rule => BadgeEvaluator.Evaluate(rule, trend?.Points ?? [], today, ledger.StockNotHeld)).ToList();
        return new BadgeOverview(ledger.Version, ledger.StartDate, progress);
    }
}
