namespace LifeUp.Application.Funds;

public record AssetAllocationSnapshot(
    DateOnly? Date,
    decimal EquityPercent,
    decimal BondPercent,
    decimal CashPercent,
    decimal OtherDisclosedPercent,
    bool HasLeverage);

public record IndustryAllocationItem(
    string Taxonomy,
    string Code,
    string Name,
    decimal Percent);

public record IndustryAllocationSnapshot(
    DateOnly? Date,
    IndustryAllocationItem[] Items);

public record FundAllocationData(
    AssetAllocationSnapshot? Asset,
    IndustryAllocationSnapshot? Industry,
    string? AssetWarning = null,
    string? IndustryWarning = null);

public interface IFundAllocationProvider
{
    Task<FundAllocationData> GetAsync(string code, CancellationToken token);
}

public record AllocationContributor(
    string Fund,
    string Code,
    DateOnly? Date,
    decimal Percent,
    decimal Amount);

public record AssetAllocationBucket(
    string Key,
    string Label,
    decimal Amount,
    decimal Percent,
    AllocationContributor[] Contributors);

public record IndustryAllocationBucket(
    string Taxonomy,
    string Code,
    string Name,
    decimal Amount,
    decimal Percent,
    AllocationContributor[] Contributors);

public record IndustryAllocationSummary(
    int DisclosedFundCount,
    decimal DisclosedAmount,
    decimal DisclosedPercent,
    decimal IndexExcludedAmount,
    decimal IndexExcludedPercent,
    IndustryAllocationBucket[] Csrc,
    IndustryAllocationBucket[] Gics);

public record FundAllocationResult(
    decimal Total,
    bool HasLeverage,
    decimal TotalExposurePercent,
    AssetAllocationBucket[] Assets,
    IndustryAllocationSummary Industries,
    ExposureWarning[] Warnings);

public static class FundAllocation
{
    public const string TaxonomyCsrc = "csrc";
    public const string TaxonomyGics = "gics";

    private const string AssetIndex = "index";
    private const string AssetEquity = "equity";
    private const string AssetBond = "bond";
    private const string AssetCash = "cash";
    private const string AssetOtherDisclosed = "otherDisclosed";
    private const string AssetMissing = "missing";

    private static readonly (string Key, string Label)[] s_assetOrder =
    [
        (AssetIndex, "指数基金"),
        (AssetEquity, "股票及存托凭证"),
        (AssetBond, "债券"),
        (AssetCash, "现金"),
        (AssetOtherDisclosed, "其他/未细分资产"),
        (AssetMissing, "暂无配置披露")
    ];

    /// <summary>
    /// 计算所选基金的大类资产配置与双体系行业配置；指数基金直接归入 index 并跳过外部配置请求。
    /// </summary>
    public static async Task<FundAllocationResult> AnalyzeAsync(
        IEnumerable<FundPositionDto> positions,
        IFundDisclosureProvider disclosureProvider,
        IFundAllocationProvider allocationProvider,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(disclosureProvider);
        ArgumentNullException.ThrowIfNull(allocationProvider);

        var funds = positions
            .Where(position => position.Shares > 0)
            .GroupBy(position => FundExposure.NormalizeCode(position.Code) is { Length: > 0 } code ? code : position.Id.ToString())
            .Select(group => new AnalyzedFund(
                group.First().Name,
                FundExposure.NormalizeCode(group.First().Code),
                group.Sum(position => position.Value)))
            .ToArray();

        using var slots = new SemaphoreSlim(4);
        var loaded = await Task.WhenAll(funds.Select(async fund =>
        {
            await slots.WaitAsync(token);

            try
            {
                return await LoadFundAsync(fund, disclosureProvider, allocationProvider, token);
            }
            finally
            {
                slots.Release();
            }
        }));

        var total = funds.Sum(fund => fund.Value);
        var assetContributors = new Dictionary<string, List<AllocationContributor>>(StringComparer.Ordinal);
        var industryMap = new Dictionary<(string Taxonomy, string Code), IndustryAccumulator>();
        var warnings = new List<ExposureWarning>();
        var hasLeverage = false;
        var disclosedIndustryFundCount = 0;
        var disclosedIndustryAmount = 0m;
        var indexExcludedAmount = 0m;

        void AddAssetContribution(string key, AnalyzedFund fund, DateOnly? date, decimal percent)
        {
            if (percent <= 0m || fund.Value <= 0m)
            {
                return;
            }

            if (!assetContributors.TryGetValue(key, out var list))
            {
                list = [];
                assetContributors[key] = list;
            }

            var amount = fund.Value * percent / 100m;
            list.Add(new AllocationContributor(fund.Name, fund.Code, date, percent, amount));
        }

        foreach (var entry in loaded)
        {
            if (entry.Warning is not null)
            {
                warnings.Add(new ExposureWarning(entry.Fund.Name, entry.Fund.Code, entry.Warning));
            }

            if (entry.Fund.Value <= 0m)
            {
                continue;
            }

            if (entry.IsIndex)
            {
                AddAssetContribution(AssetIndex, entry.Fund, null, 100m);
                indexExcludedAmount += entry.Fund.Value;
                continue;
            }

            var data = entry.Data;

            if (data?.AssetWarning is not null)
            {
                warnings.Add(new ExposureWarning(entry.Fund.Name, entry.Fund.Code, data.AssetWarning));
            }

            if (data?.IndustryWarning is not null)
            {
                warnings.Add(new ExposureWarning(entry.Fund.Name, entry.Fund.Code, data.IndustryWarning));
            }

            if (data?.Asset is { } asset)
            {
                if (asset.HasLeverage)
                {
                    hasLeverage = true;
                }

                AddAssetContribution(AssetEquity, entry.Fund, asset.Date, asset.EquityPercent);
                AddAssetContribution(AssetBond, entry.Fund, asset.Date, asset.BondPercent);
                AddAssetContribution(AssetCash, entry.Fund, asset.Date, asset.CashPercent);
                AddAssetContribution(AssetOtherDisclosed, entry.Fund, asset.Date, asset.OtherDisclosedPercent);
            }
            else
            {
                AddAssetContribution(AssetMissing, entry.Fund, null, 100m);
            }

            if (data?.Industry is { Items.Length: > 0 } industry)
            {
                disclosedIndustryFundCount++;
                disclosedIndustryAmount += entry.Fund.Value;

                foreach (var item in industry.Items)
                {
                    if (item.Percent <= 0m)
                    {
                        continue;
                    }

                    var bucketKey = (item.Taxonomy, item.Code);

                    if (!industryMap.TryGetValue(bucketKey, out var accumulator))
                    {
                        accumulator = new IndustryAccumulator(item.Taxonomy, item.Code, item.Name);
                        industryMap[bucketKey] = accumulator;
                    }

                    var amount = entry.Fund.Value * item.Percent / 100m;
                    accumulator.Amount += amount;
                    accumulator.Contributors.Add(new AllocationContributor(
                        entry.Fund.Name,
                        entry.Fund.Code,
                        industry.Date,
                        item.Percent,
                        amount));
                }
            }
        }

        var assetBuckets = new List<AssetAllocationBucket>();

        foreach (var (key, label) in s_assetOrder)
        {
            if (!assetContributors.TryGetValue(key, out var list) || list.Count == 0)
            {
                continue;
            }

            var amount = list.Sum(contributor => contributor.Amount);

            if (amount <= 0m)
            {
                continue;
            }

            assetBuckets.Add(new AssetAllocationBucket(
                key,
                label,
                amount,
                FundExposure.PercentOf(amount, total),
                list.OrderByDescending(contributor => contributor.Amount).ToArray()));
        }

        var totalExposureAmount = assetBuckets.Sum(bucket => bucket.Amount);
        var totalExposurePercent = FundExposure.PercentOf(totalExposureAmount, total);
        var csrcBuckets = BuildIndustryBuckets(industryMap.Values, TaxonomyCsrc, total);
        var gicsBuckets = BuildIndustryBuckets(industryMap.Values, TaxonomyGics, total);

        var industrySummary = new IndustryAllocationSummary(
            disclosedIndustryFundCount,
            disclosedIndustryAmount,
            FundExposure.PercentOf(disclosedIndustryAmount, total),
            indexExcludedAmount,
            FundExposure.PercentOf(indexExcludedAmount, total),
            csrcBuckets,
            gicsBuckets);

        return new FundAllocationResult(
            total,
            hasLeverage,
            totalExposurePercent,
            assetBuckets.ToArray(),
            industrySummary,
            warnings.ToArray());
    }

    private static async Task<LoadedFundAllocation> LoadFundAsync(
        AnalyzedFund fund,
        IFundDisclosureProvider disclosureProvider,
        IFundAllocationProvider allocationProvider,
        CancellationToken token)
    {
        if (fund.Value <= 0m)
        {
            return new LoadedFundAllocation(fund, false, null, "无有效市值");
        }

        if (fund.Code.Length == 0)
        {
            return new LoadedFundAllocation(fund, false, null, "缺少基金代码，请补充六位代码");
        }

        var disclosure = await disclosureProvider.GetAsync(fund.Code, token, full: false);

        if (disclosure.Assets.Any(asset => asset.Kind == "index"))
        {
            return new LoadedFundAllocation(fund, true, null, null);
        }

        var data = await allocationProvider.GetAsync(fund.Code, token);
        return new LoadedFundAllocation(fund, false, data, null);
    }

    private static IndustryAllocationBucket[] BuildIndustryBuckets(
        IEnumerable<IndustryAccumulator> accumulators,
        string taxonomy,
        decimal total)
    {
        return accumulators
            .Where(accumulator => accumulator.Taxonomy == taxonomy && accumulator.Amount > 0m)
            .OrderByDescending(accumulator => accumulator.Amount)
            .ThenBy(accumulator => accumulator.Code, StringComparer.Ordinal)
            .Select(accumulator => new IndustryAllocationBucket(
                accumulator.Taxonomy,
                accumulator.Code,
                accumulator.Name,
                accumulator.Amount,
                FundExposure.PercentOf(accumulator.Amount, total),
                accumulator.Contributors.OrderByDescending(contributor => contributor.Amount).ToArray()))
            .ToArray();
    }

    private sealed record AnalyzedFund(string Name, string Code, decimal Value);

    private sealed record LoadedFundAllocation(
        AnalyzedFund Fund,
        bool IsIndex,
        FundAllocationData? Data,
        string? Warning);

    private sealed class IndustryAccumulator(string taxonomy, string code, string name)
    {
        public string Taxonomy { get; } = taxonomy;

        public string Code { get; } = code;

        public string Name { get; } = name;

        public decimal Amount { get; set; }

        public List<AllocationContributor> Contributors { get; } = [];
    }
}
