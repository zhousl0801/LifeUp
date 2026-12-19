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
        var previous = cached == null ? null : JsonSerializer.Deserialize<FundDisclosure>(cached.Payload);
        if (previous != null && now - cached!.CheckedAt < TimeSpan.FromHours(24)) return previous;

        FundDisclosure Missing(string reason) => previous == null ? new(null, [], reason)
            : previous with { Warning = $"{reason}，沿用 {previous.Date:yyyy-MM-dd} 报告" };

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(24));
        try
        {
            var ct = budget.Token;
            var profile = await checkProfile(ct);
            if (profile != null) return profile.Warning == null ? profile : Missing(profile.Warning);

            var announcements = await client.GetStringAsync(
                $"https://api.fund.eastmoney.com/f10/JJGG?fundCode={code}&pageIndex=1&pageSize=30&type=3", ct);
            var latest = FindReport(announcements, code, DateOnly.FromDateTime(now.UtcDateTime));
            if (latest == null) return Missing("暂无可核验的半年报或年报");
            var (date, id) = latest.Value;
            if (cached != null && cached.Period > date) return Missing("公告列表尚未更新");
            FundDisclosure? report = null;
            if (previous?.DocumentId == id && previous.Date == date)
            {
                await db.Set<CachedFundReport>().Where(x => x.Code == code && x.Period == date && x.CheckedAt < now)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAt, now), ct);
                return previous;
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
            report ??= await FundReportPdf.ReadAsync(client, id, date, ct);
            if (report == null) return Missing("无法核验完整股票明细，可切换至最新重仓");
            var json = JsonSerializer.Serialize(report);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO fund_report_cache(code, period, payload, checked_at)
                VALUES ({code}, {date}, CAST({json} AS jsonb), {now})
                ON CONFLICT (code, period) DO UPDATE SET payload = EXCLUDED.payload, checked_at = EXCLUDED.checked_at
                WHERE fund_report_cache.checked_at < EXCLUDED.checked_at
                """, ct);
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
        if (assets.Count == 0 || assets.Sum(x => x.Percent) is <= 0 or > 100 ||
            assets.DistinctBy(x => x.Key).Count() != assets.Count) return null;
        return new(date, assets.ToArray(), DocumentId: id, FromPdf: pdf);
    }
}
