using System.Text.RegularExpressions;

namespace LifeUp.Application.Funds;

public record ExposureAsset(
    string Kind,
    string Key,
    string Name,
    decimal Percent,
    string? Market = null);

public record FundDisclosure(
    DateOnly? Date,
    ExposureAsset[] Assets,
    string? Warning = null,
    string? DocumentId = null,
    bool FromPdf = false,
    bool HasStockTable = false,
    bool MarketChecked = false);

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
    decimal CoveredAmount,
    decimal CoveredPercent,
    decimal Top10Amount,
    decimal Top10Percent,
    ExposureMaxItem? MaxItem);

public record ExposureMarketBucket(
    string Market,
    decimal Amount,
    decimal Percent,
    int ItemCount);

public record FundExposure(
    decimal Total,
    decimal Uncovered,
    ExposureItem[] Items,
    ExposureWarning[] Warnings,
    ExposureReport[] Reports,
    string Mode,
    ExposureMetrics Metrics,
    ExposureMarketBucket[] Markets)
{
    private const string QqqGroupKey = "QQQ";
    private const string MarketCn = "cn";
    private const string MarketHk = "hk";
    private const string MarketUs = "us";
    private const string MarketOverseas = "overseas";
    private const string MarketUnknown = "unknown";

    private static readonly Regex s_isinBodyRegex = new(
        @"^([A-Z]{2})[A-Z0-9]{9}\d$",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> s_singleMarketOverseasCountries = new(StringComparer.Ordinal)
    {
        "JP", "KR", "TW", "DE", "FR", "GB", "CH", "SE", "NL", "IT",
        "ES", "AU", "IN", "SG", "CA", "BR", "ZA", "DK", "NO", "FI",
        "BE", "AT", "MX", "ID", "TH", "MY", "PH", "VN", "SA"
    };

    private static readonly string[] s_hkExplicitIndexKeywords =
        ["港股", "香港", "H股"];

    private static readonly string[] s_cnAShareIndexKeywords =
        ["中国A股", "A股"];

    private static readonly string[] s_hkOtherIndexKeywords =
        ["恒生", "恒科", "国企指数", "HSI", "HSTECH", "HSCEI"];

    private static readonly string[] s_overseasIndexKeywords =
        [
            "海外", "全球", "新兴市场", "东南亚", "日经", "东证", "日本", "韩国", "台湾",
            "德国", "法国", "英国", "沙特", "印度", "越南", "欧洲", "亚太",
            "斯托克", "DAX", "TOPIX", "NIKKEI"
        ];

    private static readonly string[] s_cnExplicitIndexKeywords =
        ["沪深", "上证", "深证", "深100", "深成指", "A500", "A50", "创业板", "科创", "北证"];

    private static readonly string[] s_usExplicitIndexKeywords =
        ["纳斯达克", "纳指", "道琼斯", "道指", "美股", "美国", "北美", "罗素", "费城半导体", "NASDAQ", "SOX", "NDX", "SPX"];

    private static readonly string[] s_usProviderIndexKeywords =
        ["标普", "S&P"];

    private static readonly string[] s_cnProviderIndexKeywords =
        ["中证", "国证"];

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
    /// 优先采用已核验的市场标识，其次按证券前缀、单一海外市场 ISIN、ADR 标识或指数地区关键词归类；
    /// 对 US/HK/CN/KY/BM/VG 等多市场或注册地 ISIN 保持 unknown，避免误判上市市场。
    /// </summary>
    public static string ClassifyMarket(string kind, string key, string name, string? explicitMarket = null)
    {
        var normalizedExplicit = NormalizeKnownMarket(explicitMarket);

        if (normalizedExplicit is not null)
        {
            return normalizedExplicit;
        }

        if (kind == "stock")
        {
            return ClassifyStockMarket(key, name);
        }

        if (kind == "index")
        {
            return ClassifyIndexMarket(key, name);
        }

        return MarketUnknown;
    }

    /// <summary>
    /// 标准化已知市场代码（cn/hk/us/overseas）；其余值返回 null。
    /// </summary>
    public static string? NormalizeKnownMarket(string? market)
    {
        if (string.IsNullOrWhiteSpace(market))
        {
            return null;
        }

        return market.Trim().ToLowerInvariant() switch
        {
            MarketCn => MarketCn,
            MarketHk => MarketHk,
            MarketUs => MarketUs,
            MarketOverseas => MarketOverseas,
            _ => null
        };
    }

    /// <summary>
    /// 按所选基金持仓市值与披露数据计算组合穿透明细、市场分布与集中度指标。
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
                var explicitMarket = group
                    .Select(entry => NormalizeKnownMarket(entry.Asset.Market))
                    .FirstOrDefault(market => market is not null);
                var market = ClassifyMarket(group.Key.Kind, group.Key.Key, itemName, explicitMarket);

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
            markets);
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

    private static string ClassifyStockMarket(string key, string name)
    {
        if (key.StartsWith("1.", StringComparison.Ordinal) || key.StartsWith("0.", StringComparison.Ordinal))
        {
            return MarketCn;
        }

        if (key.StartsWith("116.", StringComparison.Ordinal) || key.StartsWith("128.", StringComparison.Ordinal))
        {
            return MarketHk;
        }

        if (key.StartsWith("105.", StringComparison.Ordinal)
            || key.StartsWith("106.", StringComparison.Ordinal)
            || key.StartsWith("107.", StringComparison.Ordinal)
            || key.StartsWith("153.", StringComparison.Ordinal))
        {
            return MarketUs;
        }

        if (key.StartsWith("ISIN.", StringComparison.OrdinalIgnoreCase))
        {
            var isinMarket = ClassifyIsinBody(key[5..]);

            if (isinMarket is not null)
            {
                return isinMarket;
            }

            return MarketUnknown;
        }

        if (key.StartsWith("unlisted:", StringComparison.OrdinalIgnoreCase))
        {
            if (FundIdentity.Normalize(name).Contains("(ADR)", StringComparison.Ordinal))
            {
                return MarketUs;
            }

            var separatorIndex = key.LastIndexOf('.');

            if (separatorIndex >= 0 && separatorIndex < key.Length - 1)
            {
                var unlistedMarket = ClassifyIsinBody(key[(separatorIndex + 1)..]);

                if (unlistedMarket is not null)
                {
                    return unlistedMarket;
                }
            }

            return MarketUnknown;
        }

        return MarketUnknown;
    }

    private static string? ClassifyIsinBody(string value)
    {
        var match = s_isinBodyRegex.Match(value.Trim().ToUpperInvariant());

        if (!match.Success)
        {
            return null;
        }

        var countryCode = match.Groups[1].Value;

        if (s_singleMarketOverseasCountries.Contains(countryCode))
        {
            return MarketOverseas;
        }

        return null;
    }

    private static string ClassifyIndexMarket(string key, string name)
    {
        var normalizedKey = FundIdentity.Normalize(key);
        var normalizedName = FundIdentity.Normalize(name);

        if (normalizedKey == QqqGroupKey)
        {
            return MarketUs;
        }

        // 先按明确地区判断，并让“中国A股/A股”先于“恒生”，避免“恒生A股行业龙头指数”误判为 hk。
        if (ContainsAny(normalizedKey, s_hkExplicitIndexKeywords) || ContainsAny(normalizedName, s_hkExplicitIndexKeywords))
        {
            return MarketHk;
        }

        if (ContainsAny(normalizedKey, s_cnAShareIndexKeywords) || ContainsAny(normalizedName, s_cnAShareIndexKeywords))
        {
            return MarketCn;
        }

        if (ContainsAny(normalizedKey, s_hkOtherIndexKeywords) || ContainsAny(normalizedName, s_hkOtherIndexKeywords))
        {
            return MarketHk;
        }

        if (ContainsAny(normalizedKey, s_overseasIndexKeywords) || ContainsAny(normalizedName, s_overseasIndexKeywords))
        {
            return MarketOverseas;
        }

        if (ContainsAny(normalizedKey, s_cnExplicitIndexKeywords) || ContainsAny(normalizedName, s_cnExplicitIndexKeywords))
        {
            return MarketCn;
        }

        if (ContainsAny(normalizedKey, s_usExplicitIndexKeywords) || ContainsAny(normalizedName, s_usExplicitIndexKeywords))
        {
            return MarketUs;
        }

        if (ContainsAny(normalizedKey, s_usProviderIndexKeywords) || ContainsAny(normalizedName, s_usProviderIndexKeywords))
        {
            return MarketUs;
        }

        if (ContainsAny(normalizedKey, s_cnProviderIndexKeywords) || ContainsAny(normalizedName, s_cnProviderIndexKeywords))
        {
            return MarketCn;
        }

        return MarketUnknown;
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

        return new ExposureMetrics(
            coveredAmount,
            PercentOf(coveredAmount, total),
            top10Amount,
            PercentOf(top10Amount, total),
            maxItem);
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

    private sealed record AnalyzedFund(string Name, string Code, decimal Value);

    private sealed record FundDisclosureResult(AnalyzedFund Fund, FundDisclosure Disclosure);
}
