namespace LifeUp.Application.Funds;

public record ExposureAsset(string Kind, string Key, string Name, decimal Percent);
public record FundDisclosure(DateOnly? Date, ExposureAsset[] Assets, string? Warning = null, string? DocumentId = null, bool FromPdf = false, bool HasStockTable = false);
public interface IFundDisclosureProvider
{
    Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false);
}

public record ExposureSource(string Fund, string Code, DateOnly? Date, decimal Percent, decimal Amount, string? Benchmark = null);
public record ExposureItem(string Kind, string Key, string Name, decimal Amount, ExposureSource[] Sources);
public record ExposureWarning(string Fund, string Code, string Reason);
public record ExposureReport(string Fund, string Code, DateOnly Date, int Count, decimal Percent,
    string? DocumentId, bool FromPdf);
public record FundExposure(decimal Total, decimal Uncovered, ExposureItem[] Items, ExposureWarning[] Warnings, ExposureReport[] Reports, string Mode)
{
    public static string NormalizeCode(string? code)
    {
        var value = FundIdentity.Normalize(code);
        var match = System.Text.RegularExpressions.Regex.Match(value,
            @"^(?:SH|SZ)?([0-9]{6})(?:\.(?:SH|SZ|OF))?$");
        return match.Success ? match.Groups[1].Value : value;
    }

    // Portfolio display group only. Keep the actual benchmark on every source.
    private static string GroupKey(ExposureAsset asset)
    {
        if (asset.Kind != "index") return asset.Key;
        var name = FundIdentity.Normalize(asset.Name).Replace("纳斯达克", "纳指")
            .Replace("NASDAQ-", "纳指").Replace("NASDAQ", "纳指");
        if (name.EndsWith("指数", StringComparison.Ordinal)) name = name[..^2];
        return name is "QQQ" or "NDX" or "纳指100" or "纳指加权" or "纳指市值加权"
            or "纳指100加权" or "纳指100市值加权" or "纳指科技市值加权" or "纳指科技加权"
            ? "QQQ" : asset.Key;
    }

    public static async Task<FundExposure> AnalyzeAsync(IEnumerable<FundPositionDto> positions,
        IFundDisclosureProvider provider, CancellationToken token, bool full = false)
    {
        var funds = positions.Where(p => p.Shares > 0)
            .GroupBy(p => NormalizeCode(p.Code) is { Length: > 0 } code ? code : p.Id.ToString())
            .Select(g => new { g.First().Name, Code = NormalizeCode(g.First().Code),
                Value = g.Sum(p => p.Value) }).ToArray();
        using var slots = new SemaphoreSlim(4);
        var reports = await Task.WhenAll(funds.Select(async fund =>
        {
            await slots.WaitAsync(token);
            try
            {
                var report = fund.Value > 0 ? await provider.GetAsync(fund.Code, token, full)
                    : new FundDisclosure(null, [], "无有效市值");
                return (fund, report);
            }
            finally { slots.Release(); }
        }));
        var items = reports.SelectMany(r => r.report.Assets.Select(asset => new
            {
                asset,
                Source = new ExposureSource(r.fund.Name, r.fund.Code, r.report.Date,
                    asset.Percent, r.fund.Value * asset.Percent / 100m, asset.Kind == "index" ? asset.Name : null)
            }))
            .GroupBy(x => (x.asset.Kind, Key: GroupKey(x.asset)))
            .Select(g => new ExposureItem(g.Key.Kind, g.Key.Key,
                g.Key is ("index", "QQQ") ? "纳指组合 · QQQ" : g.First().asset.Name,
                g.Sum(x => x.Source.Amount), g.Select(x => x.Source).OrderByDescending(s => s.Amount).ToArray()))
            .OrderByDescending(x => x.Amount).ToArray();
        var total = funds.Sum(f => f.Value);
        return new(total, total - items.Sum(x => x.Amount), items,
            reports.Where(r => r.report.Warning != null)
                .Select(r => new ExposureWarning(r.fund.Name, r.fund.Code, r.report.Warning!)).ToArray(),
            reports.Where(r => r.report.Date.HasValue).Select(r => new ExposureReport(
                r.fund.Name, r.fund.Code, r.report.Date!.Value, r.report.Assets.Length,
                r.report.Assets.Sum(a => a.Percent), r.report.DocumentId, r.report.FromPdf)).ToArray(),
            full ? "full" : "latest");
    }
}
