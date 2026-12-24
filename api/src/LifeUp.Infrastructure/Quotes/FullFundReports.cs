using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LifeUp.Infrastructure.Quotes;

public sealed class FullFundReports(HttpClient client, IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<FullFundReports> logger)
{
    private record Notice(string ID, string TITLE, string FUNDCODE);

    public async Task<FundDisclosure> GetAsync(string code,
        Func<CancellationToken, Task<FundDisclosure?>> checkProfile, CancellationToken token)
    {
        // FundExposure loads several funds concurrently. Never share a ledger DbContext between them.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cached = await db.Set<CachedFundReport>().AsNoTracking().Where(x => x.Code == code)
            .OrderByDescending(x => x.Period).FirstOrDefaultAsync(token);
        var now = clock.GetUtcNow();
        var previous = cached is null ? null : JsonSerializer.Deserialize<FundDisclosure>(cached.Payload);
        var needsMarketRefresh = previous is not null && NeedsMarketEnrichment(previous);

        if (previous is not null && !needsMarketRefresh && now - cached!.CheckedAt < TimeSpan.FromHours(24))
        {
            return previous;
        }

        FundDisclosure Missing(string reason)
        {
            return previous is null
                ? new FundDisclosure(null, [], reason)
                : previous with { Warning = $"{reason}，沿用 {previous.Date:yyyy-MM-dd} 报告" };
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(24));

        try
        {
            var ct = budget.Token;
            var profile = await checkProfile(ct);

            if (profile is not null)
            {
                return profile.Warning is null ? profile : Missing(profile.Warning);
            }

            var announcements = await client.GetStringAsync(
                $"https://api.fund.eastmoney.com/f10/JJGG?fundCode={code}&pageIndex=1&pageSize=30&type=3", ct);
            var latest = FindReport(announcements, code, DateOnly.FromDateTime(now.UtcDateTime));

            if (latest is null)
            {
                return Missing("暂无可核验的半年报或年报");
            }

            var (date, id) = latest.Value;

            if (cached is not null && cached.Period > date)
            {
                return Missing("公告列表尚未更新");
            }

            FundDisclosure? report = null;

            if (previous?.DocumentId == id && previous.Date == date)
            {
                if (!needsMarketRefresh)
                {
                    await db.Set<CachedFundReport>()
                        .Where(x => x.Code == code && x.Period == date && x.CheckedAt < now)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAt, now), ct);
                    return previous;
                }

                // 已有旧缓存仅需一次性市场补全：优先直接读同报告原文 PDF，避免重复抓取 F10 表格。
                report = await HealCachedReportMarketsAsync(previous, id, date, code, ct, token);

                if (report.MarketChecked)
                {
                    await SaveReportAsync(db, code, date, report, now, ct.IsCancellationRequested ? token : ct);
                }

                return report;
            }

            try
            {
                var html = await client.GetStringAsync(
                    $"https://fundf10.eastmoney.com/FundArchivesDatas.aspx?type=jjcc&code={code}&topline=10000&year={date.Year}&month={date.Month}", ct);
                report = ParseArchive(html, code, date, id);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException)
            {
                logger.LogInformation("Archive unavailable for {Code}, checking report PDF", code);
            }

            if (report is not null)
            {
                report = await EnrichArchiveMarketsFromPdfAsync(report, id, date, code, ct, token);
            }
            else
            {
                var pdf = await FundReportPdf.ReadAsync(client, id, date, ct);
                report = pdf is null ? null : pdf with { MarketChecked = true };
            }

            if (report is null)
            {
                return Missing("无法核验完整股票明细");
            }

            await SaveReportAsync(db, code, date, report, now, ct.IsCancellationRequested ? token : ct);
            return report;
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or JsonException or RegexMatchTimeoutException
                or IOException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(e, "Unable to refresh report for {Code}", code);
            return Missing("定期报告暂时无法获取");
        }
    }

    public static (DateOnly Date, string Id)? FindReport(string json, string code, DateOnly today)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        (DateOnly Date, string Id)? latest = null;
        foreach (var item in data.Deserialize<Notice[]>() ?? [])
        {
            if (item?.FUNDCODE != code || !Regex.IsMatch(item.ID ?? "", "^AN[0-9]+$")) continue;
            var match = Regex.Match(FundIdentity.Normalize(item.TITLE), @"(20\d\d)年(中期|半年度|年度)报告$");
            if (!match.Success) continue;
            var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var date = match.Groups[2].Value == "年度" ? new DateOnly(year, 12, 31) : new DateOnly(year, 6, 30);
            if (date <= today && (latest == null || date > latest.Value.Date)) latest = (date, item.ID!);
        }
        return latest;
    }

    private static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")).Trim();

    public static FundDisclosure? ParseArchive(string html, string code, DateOnly date, string id)
    {
        // The response includes multiple quarters, even with month specified. Only one table is expanded.
        foreach (var block in html.Split("<h4").Skip(1))
        {
            var end = block.IndexOf("</h4>", StringComparison.Ordinal);
            if (end < 0 || !block[..end].Contains($"/{code}.html") ||
                !block[..end].Contains(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ||
                !block.Contains("收起持仓明细") || !block.Contains("</tbody>")) continue;
            var headers = Regex.Matches(block, @"<th\b[^>]*>(.*?)</th>", RegexOptions.Singleline)
                .Select(m => Text(m.Groups[1].Value)).ToList();
            var weightColumn = headers.IndexOf("占净值比例");
            if (weightColumn < 3 || headers[1] != "股票代码" || headers[2] != "股票名称") continue;
            var assets = new List<ExposureAsset>();
            var body = Regex.Match(block, @"<tbody[^>]*>(.*?)</tbody>", RegexOptions.Singleline).Groups[1].Value;
            foreach (var row in body.Split("</tr>").Where(x => x.Contains("<tr")))
            {
                var cells = Regex.Matches(row, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline)
                    .Select(m => Text(m.Groups[1].Value)).ToArray();
                if (cells.Length != headers.Count || cells[0] != (assets.Count + 1).ToString(CultureInfo.InvariantCulture) ||
                    cells[1] is "" or "--" || cells[2] is "" or "--" || !cells[weightColumn].EndsWith('%') ||
                    !decimal.TryParse(cells[weightColumn][..^1], NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var weight) || weight is < 0 or > 100) return null;
                var key = Regex.Match(row, @"/unify/r/([\w.-]+)").Groups[1].Value;
                if (key.Length == 0) key = $"unlisted:{FundIdentity.Normalize(cells[2])}.{cells[1]}";
                assets.Add(new("stock", key, cells[2], weight));
            }
            // Ten rows can still be a quarterly preview. Confirm small portfolios against the original document.
            return assets.Count > 10 ? Validate(assets, date, id, false) : null;
        }
        return null;
    }

    internal static FundDisclosure? Validate(List<ExposureAsset> assets, DateOnly date, string id, bool pdf)
    {
        if (assets.Count == 0
            || assets.Sum(asset => asset.Percent) is <= 0 or > 100
            || assets.DistinctBy(asset => asset.Key).Count() != assets.Count)
        {
            return null;
        }

        return new FundDisclosure(date, assets.ToArray(), DocumentId: id, FromPdf: pdf);
    }

    internal static FundDisclosure MergePdfMarkets(FundDisclosure archive, FundDisclosure pdf)
    {
        var updated = new ExposureAsset[archive.Assets.Length];
        var changed = false;
        var allowRankFallback = archive.Assets.Length == pdf.Assets.Length;

        for (var i = 0; i < archive.Assets.Length; i++)
        {
            var asset = archive.Assets[i];

            if (asset.Market is not null
                || !asset.Key.StartsWith("unlisted:", StringComparison.OrdinalIgnoreCase)
                || FundExposure.ClassifyMarket(asset.Kind, asset.Key, asset.Name) != "unknown")
            {
                updated[i] = asset;
                continue;
            }

            var matchedMarket = MatchPdfMarket(asset, i, pdf.Assets, allowRankFallback);

            if (matchedMarket is not null)
            {
                updated[i] = asset with { Market = matchedMarket };
                changed = true;
            }
            else
            {
                updated[i] = asset;
            }
        }

        return changed ? archive with { Assets = updated } : archive;
    }

    private static bool NeedsMarketEnrichment(FundDisclosure report)
    {
        if (report.MarketChecked)
        {
            return false;
        }

        return report.FromPdf
            ? NeedsPdfIsinMarketBackfill(report)
            : NeedsPdfMarketBackfill(report);
    }

    private static bool NeedsPdfIsinMarketBackfill(FundDisclosure report)
    {
        return report.Assets.Any(asset =>
            asset.Market is null
            && asset.Key.StartsWith("ISIN.", StringComparison.OrdinalIgnoreCase)
            && FundExposure.ClassifyMarket(asset.Kind, asset.Key, asset.Name) == "unknown");
    }

    private static bool NeedsPdfMarketBackfill(FundDisclosure report)
    {
        return report.Assets.Any(asset =>
            asset.Market is null
            && asset.Key.StartsWith("unlisted:", StringComparison.OrdinalIgnoreCase)
            && FundExposure.ClassifyMarket(asset.Kind, asset.Key, asset.Name) == "unknown");
    }

    private async Task<FundDisclosure> HealCachedReportMarketsAsync(
        FundDisclosure previous,
        string id,
        DateOnly date,
        string code,
        CancellationToken ct,
        CancellationToken callerToken)
    {
        var shouldReadPdf = previous.FromPdf
            ? NeedsPdfIsinMarketBackfill(previous)
            : NeedsPdfMarketBackfill(previous);

        if (!shouldReadPdf)
        {
            return previous with { MarketChecked = true };
        }

        var pdfResult = await TryReadPdfAsync(id, date, code, ct, callerToken);

        if (pdfResult.IsTransientFailure)
        {
            return previous with { MarketChecked = false };
        }

        if (pdfResult.Report is null)
        {
            return previous with { MarketChecked = true };
        }

        if (previous.FromPdf)
        {
            return pdfResult.Report with { MarketChecked = true };
        }

        return MergePdfMarkets(previous, pdfResult.Report) with { MarketChecked = true };
    }

    private async Task<FundDisclosure> EnrichArchiveMarketsFromPdfAsync(
        FundDisclosure archive,
        string id,
        DateOnly date,
        string code,
        CancellationToken ct,
        CancellationToken callerToken)
    {
        if (!NeedsPdfMarketBackfill(archive))
        {
            return archive with { MarketChecked = true };
        }

        var pdfResult = await TryReadPdfAsync(id, date, code, ct, callerToken);

        if (pdfResult.IsTransientFailure)
        {
            return archive with { MarketChecked = false };
        }

        if (pdfResult.Report is null)
        {
            return archive with { MarketChecked = true };
        }

        return MergePdfMarkets(archive, pdfResult.Report) with { MarketChecked = true };
    }

    private async Task<PdfReadResult> TryReadPdfAsync(
        string id,
        DateOnly date,
        string code,
        CancellationToken ct,
        CancellationToken callerToken)
    {
        try
        {
            var pdf = await FundReportPdf.ReadAsync(client, id, date, ct);
            return new PdfReadResult(pdf, IsTransientFailure: false);
        }
        catch (Exception e) when (!callerToken.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or IOException)
        {
            logger.LogInformation(e, "PDF market enrichment deferred due to transient error for {Code}", code);
            return new PdfReadResult(null, IsTransientFailure: true);
        }
        catch (Exception e) when (!ct.IsCancellationRequested &&
            e is RegexMatchTimeoutException or System.ComponentModel.Win32Exception)
        {
            logger.LogInformation(e, "PDF market enrichment skipped as unsupported for {Code}", code);
            return new PdfReadResult(null, IsTransientFailure: false);
        }
    }

    private static async Task SaveReportAsync(
        AppDbContext db,
        string code,
        DateOnly date,
        FundDisclosure report,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(report);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO fund_report_cache(code, period, payload, checked_at)
            VALUES ({code}, {date}, CAST({json} AS jsonb), {now})
            ON CONFLICT (code, period) DO UPDATE
            SET payload = EXCLUDED.payload,
                checked_at = GREATEST(fund_report_cache.checked_at, EXCLUDED.checked_at)
            WHERE fund_report_cache.checked_at < EXCLUDED.checked_at
               OR (COALESCE((fund_report_cache.payload->>'MarketChecked')::boolean, false) = false
                   AND COALESCE((EXCLUDED.payload->>'MarketChecked')::boolean, false) = true)
            """, ct);
    }

    private static string? MatchPdfMarket(
        ExposureAsset asset,
        int index,
        ExposureAsset[] pdfAssets,
        bool allowRankFallback)
    {
        var normalizedName = FundIdentity.Normalize(asset.Name);
        var ticker = ExtractUnlistedTicker(asset.Key, normalizedName);
        var candidateMarkets = new HashSet<string>(StringComparer.Ordinal);
        var hasIdentityMatch = false;

        // 优先按“精确权重 + 代码或规范化名称”匹配，避免同权重行错位时被序号抢判。
        foreach (var candidate in pdfAssets)
        {
            if (candidate.Percent != asset.Percent)
            {
                continue;
            }

            var codeMatched = IsTickerMatch(ticker, candidate.Key);
            var candidateName = FundIdentity.Normalize(candidate.Name);
            var nameMatched = normalizedName.Length >= 2
                && candidateName.Length >= 2
                && (normalizedName == candidateName
                    || normalizedName.Contains(candidateName, StringComparison.Ordinal)
                    || candidateName.Contains(normalizedName, StringComparison.Ordinal));

            if (!codeMatched && !nameMatched)
            {
                continue;
            }

            hasIdentityMatch = true;
            var candidateMarket = FundExposure.NormalizeKnownMarket(candidate.Market);

            if (candidateMarket is not null)
            {
                candidateMarkets.Add(candidateMarket);
            }
        }

        if (hasIdentityMatch)
        {
            return candidateMarkets.Count == 1 ? candidateMarkets.First() : null;
        }

        if (!allowRankFallback || index >= pdfAssets.Length || pdfAssets[index].Percent != asset.Percent)
        {
            return null;
        }

        var isUniqueWeight = pdfAssets.Count(candidate => candidate.Percent == asset.Percent) == 1;

        if (!isUniqueWeight)
        {
            return null;
        }

        return FundExposure.NormalizeKnownMarket(pdfAssets[index].Market);
    }

    private static string ExtractUnlistedTicker(string assetKey, string normalizedName)
    {
        var prefix = $"unlisted:{normalizedName}.";

        if (assetKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return assetKey[prefix.Length..].Trim().ToUpperInvariant();
        }

        var separatorIndex = assetKey.LastIndexOf('.');

        if (separatorIndex >= 0 && separatorIndex < assetKey.Length - 1)
        {
            return assetKey[(separatorIndex + 1)..].Trim().ToUpperInvariant();
        }

        return string.Empty;
    }

    private static bool IsTickerMatch(string ticker, string pdfKey)
    {
        if (ticker.Length == 0)
        {
            return false;
        }

        var upperKey = pdfKey.ToUpperInvariant();

        if (upperKey.StartsWith("ISIN.", StringComparison.Ordinal))
        {
            var isinBody = upperKey[5..];
            return isinBody == ticker || (ticker.Length >= 4 && isinBody.Contains(ticker, StringComparison.Ordinal));
        }

        if (upperKey.StartsWith("BBG.", StringComparison.Ordinal))
        {
            var lastDotIndex = upperKey.LastIndexOf('.');

            if (lastDotIndex > 4)
            {
                var symbol = upperKey[4..lastDotIndex];
                return symbol == ticker
                    || (symbol.TrimStart('0').Length > 0
                        && symbol.TrimStart('0') == ticker.TrimStart('0'));
            }
        }

        return false;
    }

    private readonly record struct PdfReadResult(FundDisclosure? Report, bool IsTransientFailure);
}
