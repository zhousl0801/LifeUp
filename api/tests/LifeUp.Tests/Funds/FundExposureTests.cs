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
    [InlineData("stock", "1.600519", "贵州茅台", "cn")]
    [InlineData("stock", "0.000001", "平安银行", "cn")]
    [InlineData("stock", "0.830799", "艾融软件", "cn")]
    [InlineData("stock", "116.00700", "腾讯控股", "hk")]
    [InlineData("stock", "105.AAPL", "苹果", "us")]
    [InlineData("stock", "106.BRK", "伯克希尔", "us")]
    [InlineData("stock", "107.DIA", "道指ETF", "us")]
    [InlineData("stock", "ISIN.KYG875721634", "腾讯控股", "unknown")]
    [InlineData("stock", "unlisted:三菱日联金融集团.8306", "三菱日联金融集团", "unknown")]
    [InlineData("index", "QQQ", "纳指组合 · QQQ", "us")]
    [InlineData("index", "纳斯达克100指数", "纳斯达克100指数", "us")]
    [InlineData("index", "恒生科技指数", "恒生科技指数", "hk")]
    [InlineData("index", "沪深300指数", "沪深300指数", "cn")]
    [InlineData("index", "日经225指数", "日经225指数", "overseas")]
    [InlineData("index", "全球商品指数", "全球商品指数", "unknown")]
    public void ClassifiesMarketsWithoutGuessingIsinDomicile(string kind, string key, string name, string expected)
    {
        var actual = FundExposure.ClassifyMarket(kind, key, name);

        Assert.Equal(expected, actual);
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
        Assert.Equal(3.75m, report.Metrics.CoveredPercent);
        Assert.Equal(15m, report.Metrics.OverlapAmount);
        Assert.Equal(3.75m, report.Metrics.OverlapPercent);
        Assert.Equal(1, report.Metrics.OverlapItemCount);
    }

    private sealed class ConcentrationAndOverlapProvider : IFundDisclosureProvider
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
                        new ExposureAsset("stock", "116.00700", "腾讯控股", 8m)
                    ]),
                "000003" => new FundDisclosure(
                    null,
                    [new ExposureAsset("index", "纳斯达克100指数", "纳斯达克100指数", 100m)]),
                "000004" => new FundDisclosure(
                    null,
                    [new ExposureAsset("index", "纳斯达克100指数", "纳斯达克100指数", 100m)]),
                "000005" => new FundDisclosure(
                    null,
                    [new ExposureAsset("index", "纳斯达克科技市值加权指数", "纳斯达克科技市值加权指数", 100m)]),
                _ => new FundDisclosure(null, [])
            };

            return Task.FromResult(disclosure);
        }
    }

    [Fact]
    public async Task ComputesConcentrationMetricsAndDistinguishesIndexOverlapRelations()
    {
        static FundPositionDto Position(string code, string name, decimal value) =>
            new(Guid.NewGuid(), name, code, null, null, 1, value, value, default, value, 0, 0);

        var positions = new[]
        {
            Position("000001", "主动甲", 100m),
            Position("000002", "主动乙", 100m),
            Position("000003", "纳指100甲", 100m),
            Position("000004", "纳指100乙", 100m),
            Position("000005", "纳指科技", 100m)
        };

        var result = await FundExposure.AnalyzeAsync(positions, new ConcentrationAndOverlapProvider(), default);

        Assert.Equal(500m, result.Total);
        Assert.NotNull(result.Metrics.MaxItem);
        Assert.Equal("QQQ", result.Metrics.MaxItem.Key);
        Assert.Equal(300m, result.Metrics.MaxItem.Amount);
        Assert.Equal(60m, result.Metrics.MaxItem.Percent);
        Assert.Equal(10, result.Items.Take(10).Count());
        Assert.Equal(result.Items.Take(10).Sum(item => item.Amount), result.Metrics.Top10Amount);
        Assert.Equal(2, result.Metrics.OverlapItemCount);
        Assert.Equal(316m, result.Metrics.OverlapAmount);
        Assert.Equal(63.2m, result.Metrics.OverlapPercent);

        var sameBenchmark = Assert.Single(result.Overlaps, pair => pair.Relation == "sameBenchmark");
        Assert.Equal(100m, sameBenchmark.OverlapPercent);
        Assert.Equal(1, sameBenchmark.SharedCount);

        var stockOverlap = Assert.Single(result.Overlaps, pair => pair.Relation == "overlap");
        Assert.Equal(6m, stockOverlap.OverlapPercent);
        Assert.Equal(1, stockOverlap.SharedCount);
        Assert.Equal("1.600001", Assert.Single(stockOverlap.SharedItems).Key);
        Assert.Equal(6m, stockOverlap.SharedItems[0].MinPercent);

        var sameDisplayGroups = result.Overlaps.Where(pair => pair.Relation == "sameDisplayGroup").ToArray();
        Assert.Equal(2, sameDisplayGroups.Length);
        Assert.All(sameDisplayGroups, pair =>
        {
            Assert.Null(pair.OverlapPercent);
            Assert.Equal(0, pair.SharedCount);
            Assert.Equal("纳斯达克100指数", pair.FundA.Benchmark);
            Assert.Equal("纳斯达克科技市值加权指数", pair.FundB.Benchmark);
        });

        Assert.Equal("sameBenchmark", result.Overlaps[0].Relation);
        Assert.Equal("overlap", result.Overlaps[1].Relation);
        Assert.Equal("sameDisplayGroup", result.Overlaps[2].Relation);
        Assert.Equal("sameDisplayGroup", result.Overlaps[3].Relation);
    }
}
