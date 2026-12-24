using System.Text.RegularExpressions;

namespace LifeUp.Application.Funds;

public record ExposureAsset(string Kind, string Key, string Name, decimal Percent);

public record FundDisclosure(
    DateOnly? Date,
    ExposureAsset[] Assets,
    string? Warning = null,
    string? DocumentId = null,
    bool FromPdf = false,
    bool HasStockTable = false);

public interface IFundDisclosureProvider
{
    Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false);
}

public record ExposureSource(
    string Fund,
    string Code,
    DateOnly? Date,
    decimal Percent,
    decimal Amount,
    string? Benchmark = null);

public record ExposureItem(
    string Kind,
    string Key,
    string Name,
    decimal Amount,
    ExposureSource[] Sources,
    string Market = "unknown");

public record ExposureWarning(string Fund, string Code, string Reason);

public record ExposureReport(
    string Fund,
    string Code,
    DateOnly Date,
    int Count,
    decimal Percent,
    string? DocumentId,
    bool FromPdf);

public record ExposureMaxItem(
    string Kind,
    string Key,
    string Name,
    string Market,
    decimal Amount,
    decimal Percent);

public record ExposureMetrics(
    decimal CoveredPercent,
    decimal Top10Amount,
    decimal Top10Percent,
    ExposureMaxItem? MaxItem,
    decimal OverlapAmount,
    decimal OverlapPercent,
    int OverlapItemCount);

public record ExposureMarketBucket(
    string Market,
    decimal Amount,
    decimal Percent,
    int ItemCount);

public record ExposureOverlapFund(
    string Fund,
    string Code,
    DateOnly? Date,
    string? Benchmark = null);

public record ExposureOverlapItem(
    string Kind,
    string Key,
    string Name,
    string Market,
    decimal PercentA,
    decimal PercentB,
    decimal MinPercent);

public record ExposureOverlapPair(
    string Relation,
    ExposureOverlapFund FundA,
    ExposureOverlapFund FundB,
    decimal? OverlapPercent,
    int SharedCount,
    ExposureOverlapItem[] SharedItems);

public record FundExposure(
    decimal Total,
    decimal Uncovered,
    ExposureItem[] Items,
    ExposureWarning[] Warnings,
    ExposureReport[] Reports,
    string Mode,
    ExposureMetrics Metrics,
    ExposureMarketBucket[] Markets,
    ExposureOverlapPair[] Overlaps)
{
    private const string QqqGroupKey = "QQQ";
    private const string MarketCn = "cn";
    private const string MarketHk = "hk";
    private const string MarketUs = "us";
    private const string MarketOverseas = "overseas";
    private const string MarketUnknown = "unknown";

    private const string RelationOverlap = "overlap";
    private const string RelationSameBenchmark = "sameBenchmark";
    private const string RelationSameDisplayGroup = "sameDisplayGroup";

    private static readonly string[] s_usIndexKeywords =
        ["纳斯达克", "纳指", "标普", "道琼斯", "NASDAQ", "S&P"];

    private static readonly string[] s_hkIndexKeywords =
        ["恒生", "港股", "香港", "HSI"];

    private static readonly string[] s_cnIndexKeywords =
        ["沪深", "中证", "上证", "深证", "创业板", "科创", "北证", "A股", "国证"];

    private static readonly string[] s_overseasIndexKeywords =
        ["日经", "东证", "德国", "法国", "印度", "越南", "欧洲", "亚太"];

    /// <summary>
    /// 标准化基金代码，去除交易所前缀和后缀。
    /// </summary>
    public static string NormalizeCode(string? code)
    {
        var value = FundIdentity.Normalize(code);
        var match = Regex.Match(value, @"^(?:SH|SZ)?([0-9]{6})(?:\.(?:SH|SZ|OF))?$");

        if (match.Success)
        {
            return match.Groups[1].Value;
        }

        return value;
    }

    /// <summary>
    /// 根据标的证券前缀或指数名称归类上市市场；ISIN 与无市场标识的海外证券保持 unknown，避免误判注册地。
    /// </summary>
    public static string ClassifyMarket(string kind, string key, string name)
    {
        if (kind == "stock")
        {
            if (key.StartsWith("1.", StringComparison.Ordinal) || key.StartsWith("0.", StringComparison.Ordinal))
            {
                return MarketCn;
            }

            if (key.StartsWith("116.", StringComparison.Ordinal))
            {
                return MarketHk;
            }

            if (key.StartsWith("105.", StringComparison.Ordinal)
                || key.StartsWith("106.", StringComparison.Ordinal)
                || key.StartsWith("107.", StringComparison.Ordinal))
            {
                return MarketUs;
            }

            if (key.StartsWith("ISIN.", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("unlisted:", StringComparison.OrdinalIgnoreCase))
            {
                return MarketUnknown;
            }

            return MarketUnknown;
        }

        if (kind == "index")
        {
            var normalizedKey = FundIdentity.Normalize(key);
            var normalizedName = FundIdentity.Normalize(name);

            if (normalizedKey == QqqGroupKey
                || ContainsAny(normalizedKey, s_usIndexKeywords)
                || ContainsAny(normalizedName, s_usIndexKeywords))
            {
                return MarketUs;
            }

            if (ContainsAny(normalizedKey, s_hkIndexKeywords) || ContainsAny(normalizedName, s_hkIndexKeywords))
            {
                return MarketHk;
            }

            if (ContainsAny(normalizedKey, s_cnIndexKeywords) || ContainsAny(normalizedName, s_cnIndexKeywords))
            {
                return MarketCn;
            }

            if (ContainsAny(normalizedKey, s_overseasIndexKeywords) || ContainsAny(normalizedName, s_overseasIndexKeywords))
            {
                return MarketOverseas;
            }
        }

        return MarketUnknown;
    }

    /// <summary>
    /// 按所选基金持仓市值与披露数据计算组合穿透明细、市场分布、集中度指标及基金两两重合度。
    /// </summary>
    public static async Task<FundExposure> AnalyzeAsync(
        IEnumerable<FundPositionDto> positions,
        IFundDisclosureProvider provider,
        CancellationToken token,
        bool full = false)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(provider);

        var funds = positions
            .Where(position => position.Shares > 0)
            .GroupBy(position => NormalizeCode(position.Code) is { Length: > 0 } code ? code : position.Id.ToString())
            .Select(group => new AnalyzedFund(
                group.First().Name,
                NormalizeCode(group.First().Code),
                group.Sum(position => position.Value)))
            .ToArray();

        using var slots = new SemaphoreSlim(4);
        var fetched = await Task.WhenAll(funds.Select(async fund =>
        {
            await slots.WaitAsync(token);

            try
            {
                var disclosure = fund.Value > 0
                    ? await provider.GetAsync(fund.Code, token, full)
                    : new FundDisclosure(null, [], "无有效市值");
                return new FundDisclosureResult(fund, disclosure);
            }
            finally
            {
                slots.Release();
            }
        }));

        var items = fetched
            .SelectMany(entry => entry.Disclosure.Assets.Select(asset => new
            {
                Asset = asset,
                Source = new ExposureSource(
                    entry.Fund.Name,
                    entry.Fund.Code,
                    entry.Disclosure.Date,
                    asset.Percent,
                    entry.Fund.Value * asset.Percent / 100m,
                    asset.Kind == "index" ? asset.Name : null)
            }))
            .GroupBy(entry => (entry.Asset.Kind, Key: GroupKey(entry.Asset)))
            .Select(group =>
            {
                var itemName = group.Key is ("index", QqqGroupKey)
                    ? "纳指组合 · QQQ"
                    : group.First().Asset.Name;
                var market = ClassifyMarket(group.Key.Kind, group.Key.Key, itemName);

                return new ExposureItem(
                    group.Key.Kind,
                    group.Key.Key,
                    itemName,
                    group.Sum(entry => entry.Source.Amount),
                    group.Select(entry => entry.Source).OrderByDescending(source => source.Amount).ToArray(),
                    market);
            })
            .OrderByDescending(item => item.Amount)
            .ToArray();

        var total = funds.Sum(fund => fund.Value);
        var uncovered = total - items.Sum(item => item.Amount);
        var metrics = BuildMetrics(items, total, uncovered);
        var markets = BuildMarkets(items, total);
        var overlaps = BuildOverlaps(fetched);
        var warnings = fetched
            .Where(entry => entry.Disclosure.Warning is not null)
            .Select(entry => new ExposureWarning(entry.Fund.Name, entry.Fund.Code, entry.Disclosure.Warning!))
            .ToArray();
        var reports = fetched
            .Where(entry => entry.Disclosure.Date.HasValue)
            .Select(entry => new ExposureReport(
                entry.Fund.Name,
                entry.Fund.Code,
                entry.Disclosure.Date!.Value,
                entry.Disclosure.Assets.Length,
                entry.Disclosure.Assets.Sum(asset => asset.Percent),
                entry.Disclosure.DocumentId,
                entry.Disclosure.FromPdf))
            .ToArray();

        return new FundExposure(
            total,
            uncovered,
            items,
            warnings,
            reports,
            full ? "full" : "latest",
            metrics,
            markets,
            overlaps);
    }

    internal static decimal PercentOf(decimal amount, decimal total)
    {
        if (total <= 0m)
        {
            return 0m;
        }

        return Math.Round(amount * 100m / total, 2, MidpointRounding.AwayFromZero);
    }

    // 仅用于组合展示分组；实际跟踪标的保留在每个 source 上。
    private static string GroupKey(ExposureAsset asset)
    {
        if (asset.Kind != "index")
        {
            return asset.Key;
        }

        var name = FundIdentity.Normalize(asset.Name)
            .Replace("纳斯达克", "纳指", StringComparison.Ordinal)
            .Replace("NASDAQ-", "纳指", StringComparison.Ordinal)
            .Replace("NASDAQ", "纳指", StringComparison.Ordinal);

        if (name.EndsWith("指数", StringComparison.Ordinal))
        {
            name = name[..^2];
        }

        return name is "QQQ" or "NDX" or "纳指100" or "纳指加权" or "纳指市值加权"
            or "纳指100加权" or "纳指100市值加权" or "纳指科技市值加权" or "纳指科技加权"
            ? QqqGroupKey
            : asset.Key;
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ExposureMetrics BuildMetrics(ExposureItem[] items, decimal total, decimal uncovered)
    {
        var coveredAmount = total - uncovered;
        var top10Amount = items.Take(10).Sum(item => item.Amount);
        ExposureMaxItem? maxItem = null;

        if (items.Length > 0)
        {
            var topItem = items[0];
            maxItem = new ExposureMaxItem(
                topItem.Kind,
                topItem.Key,
                topItem.Name,
                topItem.Market,
                topItem.Amount,
                PercentOf(topItem.Amount, total));
        }

        var overlapItems = items.Where(item => item.Sources.Length > 1).ToArray();
        var overlapAmount = overlapItems.Sum(item => item.Amount);

        return new ExposureMetrics(
            PercentOf(coveredAmount, total),
            top10Amount,
            PercentOf(top10Amount, total),
            maxItem,
            overlapAmount,
            PercentOf(overlapAmount, total),
            overlapItems.Length);
    }

    private static ExposureMarketBucket[] BuildMarkets(ExposureItem[] items, decimal total)
    {
        return items
            .GroupBy(item => item.Market)
            .Select(group =>
            {
                var amount = group.Sum(item => item.Amount);
                return new ExposureMarketBucket(
                    group.Key,
                    amount,
                    PercentOf(amount, total),
                    group.Count());
            })
            .Where(bucket => bucket.Amount > 0m)
            .OrderByDescending(bucket => bucket.Amount)
            .ThenBy(bucket => bucket.Market, StringComparer.Ordinal)
            .ToArray();
    }

    private static ExposureOverlapPair[] BuildOverlaps(FundDisclosureResult[] fetched)
    {
        var eligible = fetched
            .Where(entry => entry.Fund.Value > 0m && entry.Disclosure.Assets.Length > 0)
            .Select(entry =>
            {
                var indexAsset = entry.Disclosure.Assets.FirstOrDefault(asset => asset.Kind == "index");
                return new
                {
                    Fund = new ExposureOverlapFund(
                        entry.Fund.Name,
                        entry.Fund.Code,
                        entry.Disclosure.Date,
                        indexAsset?.Name),
                    Index = indexAsset,
                    Assets = BuildRawAssetMap(entry.Disclosure.Assets)
                };
            })
            .ToArray();
        var pairs = new List<ExposureOverlapPair>();

        for (var i = 0; i < eligible.Length; i++)
        {
            var first = eligible[i];

            for (var j = i + 1; j < eligible.Length; j++)
            {
                var second = eligible[j];
                var pair = CompareFundPair(first.Fund, first.Index, first.Assets, second.Fund, second.Index, second.Assets);

                if (pair is not null)
                {
                    pairs.Add(pair);
                }
            }
        }

        return pairs
            .OrderByDescending(pair => pair.OverlapPercent.HasValue)
            .ThenByDescending(pair => pair.OverlapPercent ?? -1m)
            .ThenByDescending(pair => pair.SharedCount)
            .ThenBy(pair => pair.FundA.Code, StringComparer.Ordinal)
            .ThenBy(pair => pair.FundB.Code, StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<(string Kind, string Key), ExposureAsset> BuildRawAssetMap(ExposureAsset[] assets)
    {
        return assets
            .GroupBy(asset => (asset.Kind, asset.Key))
            .ToDictionary(
                group => group.Key,
                group => new ExposureAsset(
                    group.Key.Kind,
                    group.Key.Key,
                    group.First().Name,
                    group.Sum(asset => asset.Percent)));
    }

    private static ExposureOverlapPair? CompareFundPair(
        ExposureOverlapFund fundA,
        ExposureAsset? indexA,
        Dictionary<(string Kind, string Key), ExposureAsset> assetsA,
        ExposureOverlapFund fundB,
        ExposureAsset? indexB,
        Dictionary<(string Kind, string Key), ExposureAsset> assetsB)
    {
        if (indexA is not null && indexB is not null)
        {
            if (string.Equals(
                FundIdentity.Normalize(indexA.Key),
                FundIdentity.Normalize(indexB.Key),
                StringComparison.Ordinal))
            {
                var market = ClassifyMarket("index", indexA.Key, indexA.Name);
                var sharedIndex = new ExposureOverlapItem(
                    "index",
                    indexA.Key,
                    indexA.Name,
                    market,
                    indexA.Percent,
                    indexB.Percent,
                    Math.Min(indexA.Percent, indexB.Percent));

                return new ExposureOverlapPair(
                    RelationSameBenchmark,
                    fundA,
                    fundB,
                    100m,
                    1,
                    [sharedIndex]);
            }

            if (GroupKey(indexA) == GroupKey(indexB))
            {
                return new ExposureOverlapPair(
                    RelationSameDisplayGroup,
                    fundA,
                    fundB,
                    null,
                    0,
                    []);
            }

            return null;
        }

        var sharedItems = new List<ExposureOverlapItem>();

        foreach (var (rawKey, assetA) in assetsA)
        {
            if (!assetsB.TryGetValue(rawKey, out var assetB))
            {
                continue;
            }

            var minPercent = Math.Min(assetA.Percent, assetB.Percent);

            if (minPercent <= 0m)
            {
                continue;
            }

            var market = ClassifyMarket(rawKey.Kind, rawKey.Key, assetA.Name);
            sharedItems.Add(new ExposureOverlapItem(
                rawKey.Kind,
                rawKey.Key,
                assetA.Name,
                market,
                assetA.Percent,
                assetB.Percent,
                minPercent));
        }

        if (sharedItems.Count == 0)
        {
            return null;
        }

        var orderedShared = sharedItems
            .OrderByDescending(item => item.MinPercent)
            .ThenBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
        var overlapPercent = Math.Round(
            orderedShared.Sum(item => item.MinPercent),
            2,
            MidpointRounding.AwayFromZero);

        if (overlapPercent <= 0m)
        {
            return null;
        }

        return new ExposureOverlapPair(
            RelationOverlap,
            fundA,
            fundB,
            overlapPercent,
            orderedShared.Length,
            orderedShared);
    }

    private sealed record AnalyzedFund(string Name, string Code, decimal Value);

    private sealed record FundDisclosureResult(AnalyzedFund Fund, FundDisclosure Disclosure);
}
