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

    private class Provider : IFundDisclosureProvider
    {
        public Task<FundDisclosure> GetAsync(string code, CancellationToken token) =>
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
