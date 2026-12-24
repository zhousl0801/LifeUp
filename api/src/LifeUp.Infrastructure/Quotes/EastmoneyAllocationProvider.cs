using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace LifeUp.Infrastructure.Quotes;

public sealed class EastmoneyAllocationProvider : IFundAllocationProvider
{
    private const int MaximumUpstreamConcurrency = 4;
    private static readonly TimeSpan s_successCacheDuration = TimeSpan.FromHours(12);
    private static readonly TimeSpan s_fallbackCacheDuration = TimeSpan.FromMinutes(15);
    private static readonly SemaphoreSlim s_upstreamSlots = new(MaximumUpstreamConcurrency, MaximumUpstreamConcurrency);
    private static readonly ConditionalWeakTable<IMemoryCache, ConcurrentDictionary<string, Task<FundAllocationData>>> s_inflightByCache = new();

    private static readonly Regex s_fundCodeRegex = new(@"^[0-9]{6}$", RegexOptions.Compiled);
    private static readonly Regex s_csrcCodeRegex = new(@"^[A-Za-z]$", RegexOptions.Compiled);
    private static readonly Regex s_gicsCodeRegex = new(@"^[0-9]+$", RegexOptions.Compiled);
    private static readonly Regex s_allocationTableRegex = new(
        @"<table\b[^>]*class\s*=\s*[""'][^""']*\btzxq\b[^""']*[""'][^>]*>([\s\S]*?)</table>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex s_rowRegex = new(@"<tr\b[^>]*>([\s\S]*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex s_headerCellRegex = new(@"<th\b[^>]*>([\s\S]*?)</th>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex s_dataCellRegex = new(@"<td\b[^>]*>([\s\S]*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex s_scriptOrStyleRegex = new(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex s_htmlTagRegex = new(@"<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex s_whitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<EastmoneyAllocationProvider> _logger;

    public EastmoneyAllocationProvider(
        HttpClient httpClient,
        IMemoryCache memoryCache,
        ILogger<EastmoneyAllocationProvider> logger)
    {
        _httpClient = httpClient;
        _memoryCache = memoryCache;
        _logger = logger;
    }

    /// <summary>
    /// 获取单只非指数基金的大类资产配置（zcpz）与行业配置（HYPZ）；支持按缓存实例做同代码 Single-Flight 与全局 4 并发限流。
    /// </summary>
    public async Task<FundAllocationData> GetAsync(string code, CancellationToken token)
    {
        if (string.IsNullOrEmpty(code))
        {
            return new FundAllocationData(null, null, "缺少基金代码，请补充六位代码", null);
        }

        if (!s_fundCodeRegex.IsMatch(code))
        {
            return new FundAllocationData(null, null, "暂不支持该基金代码", null);
        }

        var assetCacheKey = $"allocation:asset:{code}";
        var industryCacheKey = $"allocation:industry:{code}";

        if (_memoryCache.TryGetValue<AssetCacheEntry>(assetCacheKey, out var cachedAsset)
            && cachedAsset is not null
            && _memoryCache.TryGetValue<IndustryCacheEntry>(industryCacheKey, out var cachedIndustry)
            && cachedIndustry is not null)
        {
            return new FundAllocationData(
                cachedAsset.Snapshot,
                cachedIndustry.Snapshot,
                cachedAsset.Warning,
                cachedIndustry.Warning);
        }

        token.ThrowIfCancellationRequested();

        var inflight = s_inflightByCache.GetValue(
            _memoryCache,
            static _ => new ConcurrentDictionary<string, Task<FundAllocationData>>(StringComparer.Ordinal));
        var taskCompletion = new TaskCompletionSource<FundAllocationData>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sharedTask = inflight.GetOrAdd(code, taskCompletion.Task);

        if (ReferenceEquals(sharedTask, taskCompletion.Task))
        {
            _ = CompleteSingleFlightAsync(inflight, code, assetCacheKey, industryCacheKey, taskCompletion);
        }

        return await sharedTask.WaitAsync(token);
    }

    /// <summary>
    /// 解析东方财富资产配置页面（zcpz）第一条数据行，按表头动态定位列并保留债基杠杆总占比。
    /// </summary>
    public static AssetAllocationParseResult ParseAssetAllocation(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new AssetAllocationParseResult(null, "资产配置数据为空");
        }

        var tableMatch = s_allocationTableRegex.Match(html);

        if (!tableMatch.Success)
        {
            return new AssetAllocationParseResult(null, "资产配置表格暂无法识别");
        }

        var rows = s_rowRegex.Matches(tableMatch.Groups[1].Value);
        var headerIndex = -1;
        var dateColumn = -1;
        var stockColumn = -1;
        var depositaryColumn = -1;
        var bondColumn = -1;
        var cashColumn = -1;

        for (var i = 0; i < rows.Count; i++)
        {
            var headerCells = s_headerCellRegex.Matches(rows[i].Groups[1].Value);

            if (headerCells.Count == 0)
            {
                continue;
            }

            for (var column = 0; column < headerCells.Count; column++)
            {
                var headerText = NormalizeHeaderText(headerCells[column].Groups[1].Value);

                if (dateColumn < 0 && headerText.StartsWith("报告期", StringComparison.Ordinal))
                {
                    dateColumn = column;
                }
                else if (depositaryColumn < 0 && headerText.StartsWith("存托凭证占净", StringComparison.Ordinal))
                {
                    depositaryColumn = column;
                }
                else if (stockColumn < 0 && headerText.StartsWith("股票占净", StringComparison.Ordinal))
                {
                    stockColumn = column;
                }
                else if (bondColumn < 0 && headerText.StartsWith("债券占净", StringComparison.Ordinal))
                {
                    bondColumn = column;
                }
                else if (cashColumn < 0 && headerText.StartsWith("现金占净", StringComparison.Ordinal))
                {
                    cashColumn = column;
                }
            }

            headerIndex = i;
            break;
        }

        if (headerIndex < 0 || (stockColumn < 0 && bondColumn < 0 && cashColumn < 0))
        {
            return new AssetAllocationParseResult(null, "资产配置表头暂无法识别");
        }

        for (var i = headerIndex + 1; i < rows.Count; i++)
        {
            var dataCells = s_dataCellRegex.Matches(rows[i].Groups[1].Value);

            if (dataCells.Count == 0)
            {
                continue;
            }

            if (dataCells.Count == 1)
            {
                var placeholderText = CleanCellText(dataCells[0].Groups[1].Value);

                if (placeholderText.Contains("暂无", StringComparison.Ordinal)
                    || placeholderText.Contains("无数据", StringComparison.Ordinal))
                {
                    return new AssetAllocationParseResult(null, null);
                }
            }

            DateOnly? reportDate = null;

            if (dateColumn >= 0 && dateColumn < dataCells.Count)
            {
                var rawDate = CleanCellText(dataCells[dateColumn].Groups[1].Value);

                if (DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                {
                    reportDate = parsedDate;
                }
            }

            if (!TryReadPercent(dataCells, stockColumn, out var stockPercent)
                || !TryReadPercent(dataCells, depositaryColumn, out var depositaryPercent)
                || !TryReadPercent(dataCells, bondColumn, out var bondPercent)
                || !TryReadPercent(dataCells, cashColumn, out var cashPercent))
            {
                return new AssetAllocationParseResult(null, "资产配置数值暂无法解析");
            }

            var equityPercent = stockPercent + depositaryPercent;
            var totalPercent = equityPercent + bondPercent + cashPercent;

            if (totalPercent <= 0m)
            {
                return new AssetAllocationParseResult(null, null);
            }

            var hasLeverage = totalPercent > 100m;
            var otherDisclosedPercent = hasLeverage ? 0m : 100m - totalPercent;

            return new AssetAllocationParseResult(
                new AssetAllocationSnapshot(
                    reportDate,
                    equityPercent,
                    bondPercent,
                    cashPercent,
                    otherDisclosedPercent,
                    hasLeverage),
                null);
        }

        return new AssetAllocationParseResult(null, null);
    }

    /// <summary>
    /// 解析东方财富行业配置接口（HYPZ），取最新一期非空季度并逐行分离证监会字母码与 GICS 数字码。
    /// </summary>
    public static IndustryAllocationParseResult ParseIndustryAllocation(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new IndustryAllocationParseResult(null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return new IndustryAllocationParseResult(null, "行业配置数据格式暂无法识别");
            }

            if (root.TryGetProperty("ErrCode", out var errCodeElement)
                && errCodeElement.ValueKind == JsonValueKind.Number
                && errCodeElement.TryGetInt32(out var errCode)
                && errCode != 0)
            {
                return new IndustryAllocationParseResult(null, "行业配置数据暂时无法获取");
            }

            if (!root.TryGetProperty("Data", out var dataElement) || dataElement.ValueKind == JsonValueKind.Null)
            {
                return new IndustryAllocationParseResult(null, null);
            }

            if (dataElement.ValueKind != JsonValueKind.Object)
            {
                return new IndustryAllocationParseResult(null, "行业配置数据格式暂无法识别");
            }

            if (!dataElement.TryGetProperty("QuarterInfos", out var quartersElement)
                || quartersElement.ValueKind == JsonValueKind.Null)
            {
                return new IndustryAllocationParseResult(null, null);
            }

            if (quartersElement.ValueKind != JsonValueKind.Array)
            {
                return new IndustryAllocationParseResult(null, "行业配置数据格式暂无法识别");
            }

            var orderedQuarters = quartersElement.EnumerateArray()
                .Select((element, index) => new
                {
                    Element = element,
                    Index = index,
                    Date = TryReadQuarterDate(element)
                })
                .OrderByDescending(entry => entry.Date ?? DateOnly.MinValue)
                .ThenBy(entry => entry.Index)
                .ToArray();

            foreach (var quarter in orderedQuarters)
            {
                if (quarter.Element.ValueKind != JsonValueKind.Object
                    || !quarter.Element.TryGetProperty("HYPZInfo", out var itemsElement)
                    || itemsElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var merged = new Dictionary<(string Taxonomy, string Code), IndustryRowAccumulator>();

                foreach (var itemElement in itemsElement.EnumerateArray())
                {
                    if (itemElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var rawCode = ReadJsonString(itemElement, "HYDM")?.Trim() ?? string.Empty;
                    var rawName = ReadJsonString(itemElement, "HYMC")?.Trim() ?? string.Empty;

                    if (rawCode.Length == 0 || rawName.Length == 0)
                    {
                        continue;
                    }

                    string taxonomy;
                    string normalizedCode;

                    if (s_csrcCodeRegex.IsMatch(rawCode))
                    {
                        taxonomy = FundAllocation.TaxonomyCsrc;
                        normalizedCode = rawCode.ToUpperInvariant();
                    }
                    else if (s_gicsCodeRegex.IsMatch(rawCode))
                    {
                        taxonomy = FundAllocation.TaxonomyGics;
                        normalizedCode = rawCode;
                    }
                    else
                    {
                        continue;
                    }

                    if (!TryReadJsonPercent(itemElement, "ZJZBL", out var weight) || weight <= 0m || weight > 100m)
                    {
                        continue;
                    }

                    var key = (taxonomy, normalizedCode);

                    if (!merged.TryGetValue(key, out var accumulator))
                    {
                        accumulator = new IndustryRowAccumulator(taxonomy, normalizedCode, rawName);
                        merged[key] = accumulator;
                    }

                    accumulator.Percent += weight;
                }

                if (merged.Count > 0)
                {
                    var items = merged.Values
                        .Select(entry => new IndustryAllocationItem(
                            entry.Taxonomy,
                            entry.Code,
                            entry.Name,
                            entry.Percent))
                        .ToArray();

                    return new IndustryAllocationParseResult(
                        new IndustryAllocationSnapshot(quarter.Date, items),
                        null);
                }
            }

            return new IndustryAllocationParseResult(null, null);
        }
        catch (JsonException)
        {
            return new IndustryAllocationParseResult(null, "行业配置数据格式暂无法识别");
        }
    }

    private async Task CompleteSingleFlightAsync(
        ConcurrentDictionary<string, Task<FundAllocationData>> inflight,
        string code,
        string assetCacheKey,
        string industryCacheKey,
        TaskCompletionSource<FundAllocationData> taskCompletion)
    {
        try
        {
            var assetTask = LoadAssetAsync(code, assetCacheKey);
            var industryTask = LoadIndustryAsync(code, industryCacheKey);
            await Task.WhenAll(assetTask, industryTask);

            var assetEntry = await assetTask;
            var industryEntry = await industryTask;

            taskCompletion.TrySetResult(new FundAllocationData(
                assetEntry.Snapshot,
                industryEntry.Snapshot,
                assetEntry.Warning,
                industryEntry.Warning));
        }
        catch (Exception exception)
        {
            taskCompletion.TrySetException(exception);
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<string, Task<FundAllocationData>>(code, taskCompletion.Task));
        }
    }

    private async Task<AssetCacheEntry> LoadAssetAsync(string code, string cacheKey)
    {
        if (_memoryCache.TryGetValue<AssetCacheEntry>(cacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        AssetCacheEntry entry;
        await s_upstreamSlots.WaitAsync();

        try
        {
            var html = await _httpClient.GetStringAsync($"https://fundf10.eastmoney.com/zcpz_{code}.html");
            var parsed = ParseAssetAllocation(html);
            entry = new AssetCacheEntry(parsed.Snapshot, parsed.Warning);
        }
        catch (OperationCanceledException)
        {
            entry = new AssetCacheEntry(null, "资产配置获取超时，请重试");
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            entry = new AssetCacheEntry(null, "未找到基金资产配置页面");
        }
        catch (Exception exception) when (exception is HttpRequestException or RegexMatchTimeoutException)
        {
            _logger.LogWarning(exception, "Unable to fetch asset allocation for {Code}", code);
            entry = new AssetCacheEntry(null, "资产配置暂时无法获取");
        }
        finally
        {
            s_upstreamSlots.Release();
        }

        var duration = entry.Snapshot is not null && entry.Warning is null
            ? s_successCacheDuration
            : s_fallbackCacheDuration;
        _memoryCache.Set(cacheKey, entry, duration);

        return entry;
    }

    private async Task<IndustryCacheEntry> LoadIndustryAsync(string code, string cacheKey)
    {
        if (_memoryCache.TryGetValue<IndustryCacheEntry>(cacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        IndustryCacheEntry entry;
        await s_upstreamSlots.WaitAsync();

        try
        {
            var json = await _httpClient.GetStringAsync($"https://api.fund.eastmoney.com/f10/HYPZ?fundCode={code}&year=");
            var parsed = ParseIndustryAllocation(json);
            entry = new IndustryCacheEntry(parsed.Snapshot, parsed.Warning);
        }
        catch (OperationCanceledException)
        {
            entry = new IndustryCacheEntry(null, "行业配置获取超时，请重试");
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            entry = new IndustryCacheEntry(null, "未找到基金行业配置数据");
        }
        catch (Exception exception) when (exception is HttpRequestException or RegexMatchTimeoutException)
        {
            _logger.LogWarning(exception, "Unable to fetch industry allocation for {Code}", code);
            entry = new IndustryCacheEntry(null, "行业配置暂时无法获取");
        }
        finally
        {
            s_upstreamSlots.Release();
        }

        var duration = entry.Snapshot is not null && entry.Warning is null
            ? s_successCacheDuration
            : s_fallbackCacheDuration;
        _memoryCache.Set(cacheKey, entry, duration);

        return entry;
    }

    private static string NormalizeHeaderText(string html)
    {
        var cleaned = CleanCellText(html);
        return s_whitespaceRegex.Replace(cleaned, string.Empty);
    }

    private static string CleanCellText(string html)
    {
        var withoutScripts = s_scriptOrStyleRegex.Replace(html, string.Empty);
        var withoutTags = s_htmlTagRegex.Replace(withoutScripts, string.Empty);
        return WebUtility.HtmlDecode(withoutTags).Trim();
    }

    private static bool TryReadPercent(MatchCollection cells, int columnIndex, out decimal value)
    {
        value = 0m;

        if (columnIndex < 0)
        {
            return true;
        }

        if (columnIndex >= cells.Count)
        {
            return false;
        }

        var raw = CleanCellText(cells[columnIndex].Groups[1].Value);

        if (raw is "" or "-" or "--" or "---" or "—")
        {
            value = 0m;
            return true;
        }

        if (!raw.EndsWith('%'))
        {
            return false;
        }

        var numericPart = raw[..^1].Trim();

        if (!decimal.TryParse(numericPart, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0m)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static DateOnly? TryReadQuarterDate(JsonElement quarterElement)
    {
        var rawDate = ReadJsonString(quarterElement, "JZRQ")?.Trim();

        if (DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            return parsedDate;
        }

        return null;
    }

    private static string? ReadJsonString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.GetRawText(),
            _ => null
        };
    }

    private static bool TryReadJsonPercent(JsonElement element, string propertyName, out decimal value)
    {
        value = 0m;
        var raw = ReadJsonString(element, propertyName)?.Trim();

        if (string.IsNullOrEmpty(raw) || raw is "-" or "--" or "---" or "—")
        {
            return false;
        }

        if (raw.EndsWith('%'))
        {
            raw = raw[..^1].Trim();
        }

        return decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public sealed record AssetAllocationParseResult(AssetAllocationSnapshot? Snapshot, string? Warning);

    public sealed record IndustryAllocationParseResult(IndustryAllocationSnapshot? Snapshot, string? Warning);

    private sealed record AssetCacheEntry(AssetAllocationSnapshot? Snapshot, string? Warning);

    private sealed record IndustryCacheEntry(IndustryAllocationSnapshot? Snapshot, string? Warning);

    private sealed class IndustryRowAccumulator(string taxonomy, string code, string name)
    {
        public string Taxonomy { get; } = taxonomy;

        public string Code { get; } = code;

        public string Name { get; } = name;

        public decimal Percent { get; set; }
    }
}
