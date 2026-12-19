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
    }
}
