namespace LifeUp.Application.Funds;

public record ExposureAsset(string Kind, string Key, string Name, decimal Percent);
public record FundDisclosure(DateOnly? Date, ExposureAsset[] Assets, string? Warning = null);
public interface IFundDisclosureProvider
{
    Task<FundDisclosure> GetAsync(string code, CancellationToken token);
}

public record ExposureSource(string Fund, string Code, DateOnly? Date, decimal Percent, decimal Amount);
public record ExposureItem(string Kind, string Key, string Name, decimal Amount, ExposureSource[] Sources);
public record ExposureWarning(string Fund, string Code, string Reason);
public record FundExposure(decimal Total, decimal Uncovered, ExposureItem[] Items, ExposureWarning[] Warnings)
{
    public static async Task<FundExposure> AnalyzeAsync(IEnumerable<FundPositionDto> positions,
        IFundDisclosureProvider provider, CancellationToken token)
    {
        var funds = positions.Where(p => p.Shares > 0)
            .GroupBy(p => p.Code?.Trim().ToUpperInvariant() is { Length: > 0 } code ? code : p.Id.ToString())
            .Select(g => new { g.First().Name, Code = g.First().Code?.Trim().ToUpperInvariant() ?? "",
                Value = g.Sum(p => p.Value) }).ToArray();
        using var slots = new SemaphoreSlim(4);
        var reports = await Task.WhenAll(funds.Select(async fund =>
        {
            await slots.WaitAsync(token);
            try
            {
                var report = fund.Value > 0 ? await provider.GetAsync(fund.Code, token)
                    : new FundDisclosure(null, [], "无有效市值");
                return (fund, report);
            }
            finally { slots.Release(); }
        }));
        var items = reports.SelectMany(r => r.report.Assets.Select(asset => new
            {
                asset,
                Source = new ExposureSource(r.fund.Name, r.fund.Code, r.report.Date,
                    asset.Percent, r.fund.Value * asset.Percent / 100m)
            }))
            .GroupBy(x => (x.asset.Kind, x.asset.Key))
            .Select(g => new ExposureItem(g.Key.Kind, g.Key.Key, g.First().asset.Name,
                g.Sum(x => x.Source.Amount), g.Select(x => x.Source).OrderByDescending(s => s.Amount).ToArray()))
            .OrderByDescending(x => x.Amount).ToArray();
        var total = funds.Sum(f => f.Value);
        return new(total, total - items.Sum(x => x.Amount), items,
            reports.Where(r => r.report.Warning != null)
                .Select(r => new ExposureWarning(r.fund.Name, r.fund.Code, r.report.Warning!)).ToArray());
    }
}
