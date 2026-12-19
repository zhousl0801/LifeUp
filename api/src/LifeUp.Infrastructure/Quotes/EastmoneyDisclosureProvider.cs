using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;
using Microsoft.Extensions.Caching.Memory;

namespace LifeUp.Infrastructure.Quotes;

public sealed class EastmoneyDisclosureProvider(HttpClient client, IMemoryCache cache) : IFundDisclosureProvider
{
    public async Task<FundDisclosure> GetAsync(string code, CancellationToken token)
    {
        if (code == "QQQ") return Index("纳斯达克100指数");
        if (!Regex.IsMatch(code, @"^[0-9]{6}$")) return new(null, [], "缺少或不支持的基金代码");
        var key = "disclosure:" + code;
        if (cache.TryGetValue<FundDisclosure>(key, out var cached)) return cached!;
        try
        {
            var html = await client.GetStringAsync($"https://fund.eastmoney.com/{code}.html", token);
            var report = Parse(html);
            if (report.Warning == null) cache.Set(key, report, TimeSpan.FromHours(6));
            return report;
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or RegexMatchTimeoutException)
        {
            return new(null, [], "披露数据暂时无法获取");
        }
    }

    private static FundDisclosure Index(string name) => new(null, [new("index", name, name, 100m)]);

    public static FundDisclosure Parse(string html)
    {
        var target = Regex.Match(html, @"跟踪标的[：:]?</a>\s*([^<|]+)").Groups[1].Value;
        var name = WebUtility.HtmlDecode(target).Trim();
        if (name.Length > 0 && name is not ("--" or "无" or "暂无跟踪标的"))
            return Index(name);
        if (html.Contains(">指数型") || html.Contains("跟踪标的：</a>"))
            return new(null, [], "跟踪指数待确认");

        var start = html.IndexOf("股票名称</th>", StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf("</table>", start, StringComparison.Ordinal);
        if (end < 0 || !DateOnly.TryParseExact(
            Regex.Match(html[end..], @"持仓截止日期[:：]\s*([\d-]*)").Groups[1].Value,
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new(null, [], "暂无股票持仓披露");

        var rows = html[start..end].Split("</tr>").Skip(1).Where(x => x.Contains("<td")).Take(10);
        var assets = new List<ExposureAsset>();
        bool partial = false;
        foreach (var row in rows)
        {
            var match = Regex.Match(row, @"/unify/r/([\w.-]+)[^>]*>([^<]+)</a>\s*</td>\s*<td[^>]*>\s*([\d.]+)%");
            if (!match.Success || !decimal.TryParse(match.Groups[3].Value, CultureInfo.InvariantCulture,
                out var weight) || weight <= 0)
            {
                partial = true;
                continue;
            }
            assets.Add(new("stock", match.Groups[1].Value, WebUtility.HtmlDecode(match.Groups[2].Value), weight));
        }
        if (assets.Count == 0 || assets.Sum(x => x.Percent) > 100 || assets.DistinctBy(x => x.Key).Count() != assets.Count)
            return new(null, [], "股票持仓数据不可用");
        return new(date, assets.ToArray(), partial ? "部分股票信息缺失" : null);
    }
}
