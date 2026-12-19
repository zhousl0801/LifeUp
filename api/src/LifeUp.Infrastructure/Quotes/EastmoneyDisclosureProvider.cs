using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;
using Microsoft.Extensions.Caching.Memory;

namespace LifeUp.Infrastructure.Quotes;

public sealed class EastmoneyDisclosureProvider(HttpClient client, IMemoryCache cache, FullFundReports reports) : IFundDisclosureProvider
{
    public async Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false)
    {
        if (code == "QQQ") return Index("纳斯达克100指数");
        if (code.Length == 0) return new(null, [], "缺少基金代码，请补充六位代码");
        if (!Regex.IsMatch(code, @"^[0-9]{6}$")) return new(null, [], "暂不支持该基金代码");
        if (!full) return await LoadProfileAsync(code, token);
        return await reports.GetAsync(code, async ct =>
        {
            var profile = await LoadProfileAsync(code, ct);
            return profile.HasStockTable ? null : profile;
        }, token);
    }

    private async Task<FundDisclosure> LoadProfileAsync(string code, CancellationToken token)
    {
        var key = "disclosure:" + code;
        if (cache.TryGetValue<FundDisclosure>(key, out var cached)) return cached!;
        try
        {
            var html = await client.GetStringAsync($"https://fund.eastmoney.com/{code}.html", token);
            var report = Parse(html);
            if (report.Warning == null) cache.Set(key, report, TimeSpan.FromHours(6));
            return report;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(null, [], "获取持仓超时，请重试");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return new(null, [], "未找到基金页面，请核对代码");
        }
        catch (Exception e) when (e is HttpRequestException or RegexMatchTimeoutException)
        {
            return new(null, [], "披露数据暂时无法获取");
        }
    }

    private static FundDisclosure Index(string name) => new(null, [new("index", name, name, 100m)]);

    public static FundDisclosure Parse(string html)
    {
        var target = Regex.Match(html, @"跟踪标的\s*[：:]?\s*</a>\s*(?:<span[^>]*>)?([^<|｜]+)").Groups[1].Value;
        var name = WebUtility.HtmlDecode(target).Trim();
        if (name.Length > 0 && name is not ("--" or "无" or "暂无跟踪标的"))
            return Index(name);
        if (html.Contains(">指数型") || html.Contains("跟踪标的：</a>"))
            return new(null, [], "跟踪指数待确认");

        var start = html.IndexOf("股票名称", StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf("</table>", start, StringComparison.Ordinal);
        if (end < 0 || !DateOnly.TryParseExact(
            Regex.Match(html[end..Math.Min(html.Length, end + 500)], @"持仓截止日期[:：]\s*([\d-]*)").Groups[1].Value,
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new(null, [], "暂无股票持仓披露", HasStockTable: start >= 0);

        var rows = html[start..end].Split("</tr>").Skip(1).Where(x => x.Contains("<td")).Take(10);
        var assets = new List<ExposureAsset>();
        bool partial = false;
        foreach (var row in rows)
        {
            var cells = Regex.Matches(row, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline);
            if (cells.Count < 2)
            {
                partial = true;
                continue;
            }
            var first = cells[0].Groups[1].Value;
            var title = Regex.Match(first, """title=["']([^"']+)["']""").Groups[1].Value;
            var stock = WebUtility.HtmlDecode(title.Length > 0 ? title : Regex.Replace(first, "<[^>]*>", "")).Trim();
            var key = Regex.Match(first, @"/unify/r/([\w.-]+)").Groups[1].Value;
            // Overseas stocks may have a plain div and no market ID. Include the name to avoid ticker collisions.
            if (key.Length == 0)
            {
                var ticker = Regex.Match(row, """stockcode=["']stock_([\w.-]+)["']""").Groups[1].Value;
                if (ticker.Length > 0 && ticker != "--") key = $"unlisted:{FundIdentity.Normalize(stock)}.{ticker}";
            }
            var percent = WebUtility.HtmlDecode(Regex.Replace(cells[1].Groups[1].Value, "<[^>]*>", "")).Trim();
            if (key.Length == 0 || stock is "" or "--" || !percent.EndsWith('%') ||
                !decimal.TryParse(percent[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                    out var weight) || weight is <= 0 or > 100)
            {
                partial = true;
                continue;
            }
            assets.Add(new("stock", key, stock, weight));
        }
        if (assets.Count == 0 || assets.Sum(x => x.Percent) > 100 || assets.DistinctBy(x => x.Key).Count() != assets.Count)
            return new(null, [], "股票持仓数据不可用", HasStockTable: true);
        return new(date, assets.ToArray(), partial ? "部分股票信息缺失" : null, HasStockTable: true);
    }
}
