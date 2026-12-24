using System.Text.Json;
using LifeUp.Application.Funds;
using LifeUp.Infrastructure.Quotes;

namespace LifeUp.Tests.Funds;

public class FundExposureTests
{
    [Fact]
    public void IndexUsesBenchmark()
    {
        var report = EastmoneyDisclosureProvider.Parse("跟踪标的：</a>纳斯达克100指数 | ");
        Assert.Equal(new ExposureAsset("index", "纳斯达克100指数", "纳斯达克100指数", 100), Assert.Single(report.Assets));
        Assert.Empty(EastmoneyDisclosureProvider.Parse(">指数型").Assets);
    }

    [Fact]
    public void ParsesOnlyFirstTenWithReportDate()
    {
        var rows = string.Concat(Enumerable.Range(1, 11).Select(i =>
            $"<tr><td><a href='/unify/r/1.{i}'>股票{i}</a></td><td>2.51%</td></tr>"));
        var report = EastmoneyDisclosureProvider.Parse($"股票名称</th></tr>{rows}</table>持仓截止日期: 2026-03-31");
        Assert.Equal(10, report.Assets.Length);
        Assert.Equal(new DateOnly(2026, 3, 31), report.Date);
        Assert.Equal(2.51m, report.Assets[0].Percent);
        Assert.Empty(EastmoneyDisclosureProvider.Parse("error").Assets);
    }

    [Fact]
    public void ReadsOverseasStockWithoutQuoteLink()
    {
        var report = EastmoneyDisclosureProvider.Parse("""
            股票名称</th></tr><tr><td><div title="三菱日联金融集团">三菱日联金</div></td>
            <td><span>4.39%</span></td><td stockcode="stock_8306">--</td></tr>
            </table>持仓截止日期: 2026-03-31
            """);
        var stock = Assert.Single(report.Assets);
        Assert.Equal("三菱日联金融集团", stock.Name);
        Assert.Equal(4.39m, stock.Percent);
        Assert.EndsWith(".8306", stock.Key);
    }

    [Theory]
    [InlineData("stock", "1.600519", "贵州茅台", null, "cn")]
    [InlineData("stock", "0.000001", "平安银行", null, "cn")]
    [InlineData("stock", "0.830799", "艾融软件", null, "cn")]
    [InlineData("stock", "116.00700", "腾讯控股", null, "hk")]
    [InlineData("stock", "128.09988", "阿里巴巴-W", null, "hk")]
    [InlineData("stock", "105.AAPL", "苹果", null, "us")]
    [InlineData("stock", "106.BRK", "伯克希尔", null, "us")]
    [InlineData("stock", "107.DIA", "道指ETF", null, "us")]
    [InlineData("stock", "153.TCEHY", "腾讯ADR", null, "us")]
    [InlineData("stock", "ISIN.JP3914400001", "村田制作所", null, "overseas")]
    [InlineData("stock", "ISIN.KR7005930003", "三星电子", null, "overseas")]
    [InlineData("stock", "ISIN.TW0002330008", "台积电", null, "overseas")]
    [InlineData("stock", "unlisted:村田制作所.JP3914400001", "村田制作所", null, "overseas")]
    [InlineData("stock", "unlisted:腾讯控股.TCEHY", "腾讯控股(ADR)", null, "us")]
    [InlineData("stock", "unlisted:台积电.TW0002330008", "台积电（ADR）", null, "us")]
    [InlineData("stock", "ISIN.US0378331005", "苹果", null, "unknown")]
    [InlineData("stock", "ISIN.HK0000000001", "香港证券", null, "unknown")]
    [InlineData("stock", "ISIN.CN0000000001", "中国证券", null, "unknown")]
    [InlineData("stock", "ISIN.KYG875721634", "腾讯控股", null, "unknown")]
    [InlineData("stock", "ISIN.BMG0171K1018", "百慕大注册", null, "unknown")]
    [InlineData("stock", "ISIN.VGG000000001", "英属维尔京", null, "unknown")]
    [InlineData("stock", "ISIN.IE00B4L5Y983", "爱尔兰ETF", null, "unknown")]
    [InlineData("stock", "unlisted:爱尔兰ETF.IE00B4L5Y983", "爱尔兰ETF", null, "unknown")]
    [InlineData("stock", "ISIN.US0378331005", "苹果", "us", "us")]
    [InlineData("stock", "unlisted:三菱日联金融集团.8306", "三菱日联金融集团", null, "unknown")]
    [InlineData("stock", "unlisted:三菱日联金融集团.8306", "三菱日联金融集团", "overseas", "overseas")]
    [InlineData("stock", "unlisted:未知股票.9999", "未知股票", "invalid", "unknown")]
    [InlineData("index", "QQQ", "纳指组合 · QQQ", null, "us")]
    [InlineData("index", "纳斯达克100指数", "纳斯达克100指数", null, "us")]
    [InlineData("index", "罗素2000指数", "罗素2000指数", null, "us")]
    [InlineData("index", "费城半导体指数", "费城半导体指数", null, "us")]
    [InlineData("index", "SOX", "SOX", null, "us")]
    [InlineData("index", "NDX", "NDX", null, "us")]
    [InlineData("index", "SPX", "SPX", null, "us")]
    [InlineData("index", "道指", "道指", null, "us")]
    [InlineData("index", "北美科技指数", "北美科技指数", null, "us")]
    [InlineData("index", "中证美股精选", "中证美股精选", null, "us")]
    [InlineData("index", "恒生科技指数", "恒生科技指数", null, "hk")]
    [InlineData("index", "恒生A股行业龙头指数", "恒生A股行业龙头指数", null, "cn")]
    [InlineData("index", "恒生港股通A股指数", "恒生港股通A股指数", null, "hk")]
    [InlineData("index", "恒科指数", "恒科指数", null, "hk")]
    [InlineData("index", "H股指数", "H股指数", null, "hk")]
    [InlineData("index", "国企指数", "国企指数", null, "hk")]
    [InlineData("index", "HSTECH", "HSTECH", null, "hk")]
    [InlineData("index", "HSCEI", "HSCEI", null, "hk")]
    [InlineData("index", "标普香港上市中国中小盘指数", "标普香港上市中国中小盘指数", null, "hk")]
    [InlineData("index", "标普港股通低波红利指数", "标普港股通低波红利指数", null, "hk")]
    [InlineData("index", "中证港股通互联网指数", "中证港股通互联网指数", null, "hk")]
    [InlineData("index", "沪深300指数", "沪深300指数", null, "cn")]
    [InlineData("index", "深100", "深100", null, "cn")]
    [InlineData("index", "深成指", "深成指", null, "cn")]
    [InlineData("index", "中证A500", "中证A500", null, "cn")]
    [InlineData("index", "富时中国A50", "富时中国A50", null, "cn")]
    [InlineData("index", "标普中国A股红利机会指数", "标普中国A股红利机会指数", null, "cn")]
    [InlineData("index", "日经225指数", "日经225指数", null, "overseas")]
    [InlineData("index", "中证海外中国互联网50指数", "中证海外中国互联网50指数", null, "overseas")]
    [InlineData("index", "全球商品指数", "全球商品指数", null, "overseas")]
    [InlineData("index", "MSCI新兴市场指数", "MSCI新兴市场指数", null, "overseas")]
    [InlineData("index", "东南亚科技指数", "东南亚科技指数", null, "overseas")]
    [InlineData("index", "欧洲斯托克50", "欧洲斯托克50", null, "overseas")]
    [InlineData("index", "德国DAX指数", "德国DAX指数", null, "overseas")]
    [InlineData("index", "TOPIX", "TOPIX", null, "overseas")]
    [InlineData("index", "Nikkei 225", "Nikkei 225", null, "overseas")]
    [InlineData("index", "英国富时100", "英国富时100", null, "overseas")]
    [InlineData("index", "沙特ETF跟踪指数", "沙特ETF跟踪指数", null, "overseas")]
    [InlineData("index", "商品期货指数", "商品期货指数", null, "unknown")]
    public void ClassifiesMarketsWithPriorityAndWithoutGuessingAmbiguousIsin(
        string kind,
        string key,
        string name,
        string? explicitMarket,
        string expected)
    {
        var actual = FundExposure.ClassifyMarket(kind, key, name, explicitMarket);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DeserializesLegacyCachedDisclosureWithoutNewFields()
    {
        const string legacyJson = """
            {
              "Date": "2026-06-30",
              "Assets": [
                { "Kind": "stock", "Key": "ISIN.US0378331005", "Name": "苹果", "Percent": 8.5 }
              ],
              "Warning": null,
              "DocumentId": "AN100",
              "FromPdf": true,
              "HasStockTable": false
            }
            """;

        var disclosure = JsonSerializer.Deserialize<FundDisclosure>(legacyJson);

        Assert.NotNull(disclosure);
        Assert.False(disclosure.MarketChecked);
        var asset = Assert.Single(disclosure.Assets);
        Assert.Null(asset.Market);
    }

    private class Benchmarks : IFundDisclosureProvider
    {
        public Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false)
        {
            var name = code switch
            {
                "159509" => "纳斯达克科技市值加权指数",
                "270042" => "纳斯达克100指数",
                "QQQ" => "纳指加权",
                _ => "纳斯达克综合指数"
            };
            return Task.FromResult(EastmoneyDisclosureProvider.Parse($"跟踪标的：</a>{name} | "));
        }
    }

    [Fact]
    public async Task CombinesWeightedNasdaqWithQqqButKeepsSourceBenchmarks()
    {
        static FundPositionDto Position(string code) =>
            new(Guid.NewGuid(), code, code, null, null, 1, 100, 100, default, 100, 0, 0);
        var report = await FundExposure.AnalyzeAsync(
            [Position("159509.SZ"), Position("SZ159509"), Position("270042.OF"), Position("QQQ"), Position("OTHER")],
            new Benchmarks(), default);
        Assert.Equal(2, report.Items.Length);
        var qqq = report.Items[0];
        Assert.Equal("QQQ", qqq.Key);
        Assert.Equal(400, qqq.Amount);
        Assert.Equal(3, qqq.Sources.Length);
        Assert.Equal("纳斯达克科技市值加权指数", qqq.Sources[0].Benchmark);
        Assert.Equal("纳斯达克综合指数", report.Items[1].Name);
        Assert.Equal(0, report.Uncovered);
        Assert.Equal(500m, report.Metrics.CoveredAmount);
        Assert.Equal(100m, report.Metrics.CoveredPercent);
        Assert.Equal("us", qqq.Market);
        Assert.Single(report.Markets);
        Assert.Equal(500m, report.Markets[0].Amount);
        Assert.Equal(100m, report.Markets[0].Percent);
    }

    private class Provider : IFundDisclosureProvider
    {
        public Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false) =>
            Task.FromResult(code == "" ? new FundDisclosure(null, [], "缺少代码")
                : new FundDisclosure(null, [new("stock", "1.600519", "贵州茅台", 5)]));
    }

    [Fact]
    public async Task MergesPlatformsAndKeepsMissingFundsInDenominator()
    {
        static FundPositionDto Position(string code, decimal value) =>
            new(Guid.NewGuid(), code, code, null, null, 1, value, value, default, value, 0, 0);
        var report = await FundExposure.AnalyzeAsync(
            [Position("A", 50), Position("A", 150), Position("B", 100), Position("", 100)],
            new Provider(), default);
        var item = Assert.Single(report.Items);
        Assert.Equal(15, item.Amount);
        Assert.Equal(2, item.Sources.Length);
        Assert.Equal(385, report.Uncovered);
        Assert.Single(report.Warnings);
        Assert.Equal(15m, report.Metrics.CoveredAmount);
        Assert.Equal(3.75m, report.Metrics.CoveredPercent);
    }

    private sealed class ConcentrationProvider : IFundDisclosureProvider
    {
        public Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false)
        {
            var disclosure = code switch
            {
                "000001" => new FundDisclosure(
                    new DateOnly(2026, 6, 30),
                    Enumerable.Range(1, 12)
                        .Select(i => new ExposureAsset("stock", $"1.6000{i:00}", $"股票{i}", i == 1 ? 10m : 2m))
                        .ToArray()),
                "000002" => new FundDisclosure(
                    new DateOnly(2026, 6, 30),
                    [
                        new ExposureAsset("stock", "1.600001", "股票1", 6m),
                        new ExposureAsset("stock", "ISIN.US0378331005", "苹果", 8m, Market: "us")
                    ]),
                "000003" => new FundDisclosure(
                    null,
                    [new ExposureAsset("index", "纳斯达克100指数", "纳斯达克100指数", 100m)]),
                _ => new FundDisclosure(null, [])
            };

            return Task.FromResult(disclosure);
        }
    }

    [Fact]
    public async Task ComputesConcentrationMetricsAndHonorsExplicitAssetMarket()
    {
        static FundPositionDto Position(string code, string name, decimal value) =>
            new(Guid.NewGuid(), name, code, null, null, 1, value, value, default, value, 0, 0);

        var positions = new[]
        {
            Position("000001", "主动甲", 100m),
            Position("000002", "主动乙", 100m),
            Position("000003", "纳指100", 100m)
        };

        var result = await FundExposure.AnalyzeAsync(positions, new ConcentrationProvider(), default);

        Assert.Equal(300m, result.Total);
        Assert.Equal(146m, result.Metrics.CoveredAmount);
        Assert.Equal(48.67m, result.Metrics.CoveredPercent);
        Assert.NotNull(result.Metrics.MaxItem);
        Assert.Equal("QQQ", result.Metrics.MaxItem.Key);
        Assert.Equal(100m, result.Metrics.MaxItem.Amount);
        Assert.Equal(33.33m, result.Metrics.MaxItem.Percent);
        Assert.Equal(result.Items.Take(10).Sum(item => item.Amount), result.Metrics.Top10Amount);

        var apple = Assert.Single(result.Items, item => item.Key == "ISIN.US0378331005");
        Assert.Equal("us", apple.Market);
    }
}
