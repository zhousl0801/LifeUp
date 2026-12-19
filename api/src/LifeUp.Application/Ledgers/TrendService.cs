using LifeUp.Application.History;

namespace LifeUp.Application.Ledgers;

public sealed class TrendService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly BusinessDateProvider _dates;
    private readonly DerivedReadCache _cache;

    public TrendService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider dates,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _dates = dates;
        _cache = cache ?? new DerivedReadCache();
    }

    public Task<AssetTrendDto?> GetAsync(TrendRange range, CancellationToken cancellationToken)
    {
        return GetAsync(range, _dates.Today, cancellationToken);
    }

    internal Task<AssetTrendDto?> GetAsync(TrendRange range, DateOnly today, CancellationToken cancellationToken)
    {
        var cacheKey = $"trend:{_ledgerRepository.ValuationCacheVersion}:{range}:{today.DayNumber}";
        return _cache.GetOrCreateAsync(cacheKey, () => BuildTrendAsync(range, today, cancellationToken));
    }

    private async Task<AssetTrendDto?> BuildTrendAsync(
        TrendRange range,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var data = await _ledgerRepository.GetReplayDataReadOnlyAsync(ledger.Id, cancellationToken);
        var facts = BusinessFact.From(data);
        var calculator = new LedgerReplayCalculator();
        var from = range switch
        {
            TrendRange.Week => today.AddDays(-6),
            TrendRange.Month => today.AddDays(-29),
            TrendRange.Quarter => today.AddDays(-89),
            TrendRange.Year => new DateOnly(today.Year, 1, 1),
            _ => ledger.StartDate
        };

        if (from < ledger.StartDate)
        {
            from = ledger.StartDate;
        }

        var series = calculator.CalculateSeries(data, facts, from, today, currentDate: today);
        var points = new List<AssetTrendPointDto>(series.Count);
        var anyIncomplete = false;

        for (var date = from; date <= today; date = date.AddDays(1))
        {
            var result = series[date];
            var recordedFunds = result.Funds
                .Where(item => item.CoverageFrom is not null && item.CoverageFrom <= date)
                .ToList();
            var fundValue = recordedFunds.Count == 0
                ? (decimal?)null
                : recordedFunds.Any(item => item.Value is null)
                    ? null
                    : recordedFunds.Sum(item => item.Value ?? 0m);
            var hasGold = result.Gold?.CoverageFrom is DateOnly goldFrom && goldFrom <= date;
            var goldValue = hasGold ? result.Gold!.Value : null;
            var recordedStocks = result.Stocks
                .Where(item => item.CoverageFrom is not null && item.CoverageFrom <= date)
                .ToList();
            var stockValue = recordedStocks.Count == 0
                ? (decimal?)null
                : recordedStocks.Any(item => item.Value is null)
                    ? null
                    : recordedStocks.Sum(item => item.Value ?? 0m);
            var point = new AssetTrendPointDto(
                date,
                result.TotalAssets,
                result.KnownTotalAssets,
                result.CashBalance,
                result.ProvidentBalance,
                fundValue,
                recordedFunds.Sum(item => item.PendingValue),
                recordedFunds.Sum(item => item.PendingArrivalAmount),
                goldValue,
                hasGold ? result.Gold!.PendingArrivalAmount : 0m,
                result.TotalAssets is not null,
                result.CashBalance is not null,
                result.ProvidentBalance is not null,
                recordedFunds.Count > 0,
                hasGold,
                stockValue,
                recordedStocks.Count > 0);
            points.Add(point);
            anyIncomplete |= !point.IsComplete;
        }

        var notes = new List<string>();

        if (anyIncomplete)
        {
            notes.Add("部分日期资产或行情依据不足，完整总资产留空；部分资产合计不作为完整总额。");
        }

        var trend = new AssetTrendDto(range, from, today, points, notes);
        return trend;
    }
}
