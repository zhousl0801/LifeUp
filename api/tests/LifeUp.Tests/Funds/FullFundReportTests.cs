using LifeUp.Application.Funds;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Infrastructure.Quotes;
using LifeUp.Tests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LifeUp.Tests.Funds;

public class FullFundReportTests
{
    private static readonly DateOnly Period = new(2026, 6, 30);
    private const string Notices = """
        {"Data":[
            {"ID":"AN9","FUNDCODE":"018147","TITLE":"基金2026年第3季度报告"},
            {"ID":"AN6","FUNDCODE":"018147","TITLE":"基金2026年中期报告"},
            {"ID":"AN2","FUNDCODE":"018147","TITLE":"基金2025年年度报告"},
            {"ID":"AN7","FUNDCODE":"000001","TITLE":"其他基金2026年年度报告"}
        ]}
        """;

    private static string Table(int count)
    {
        var rows = string.Concat(Enumerable.Range(1, count).Select(i =>
            $"<tr><td>{i}</td><td>00{i}</td><td>股票{i}</td><td>1.23%</td></tr>"));
        return $"""
            <h4><a href='/018147.html'>基金</a>2026-06-30</h4>
            <table><thead><tr><th>序号</th><th>股票代码</th><th>股票名称</th><th>占净值<br />比例</th></tr></thead>
            <tbody>{rows}</tbody></table>收起持仓明细
            """;
    }

    [Fact]
    public void SelectsPublishedInterimOrAnnualAndRejectsPreviews()
    {
        Assert.Equal((Period, "AN6"), FullFundReports.FindReport(Notices, "018147", Period));
        Assert.Equal("AN2", FullFundReports.FindReport(Notices, "018147", Period.AddDays(-1))?.Id);
        Assert.Null(FullFundReports.ParseArchive(Table(10), "018147", Period, "AN6"));
        Assert.Null(FullFundReports.ParseArchive(Table(22).Replace("收起", "显示全部"), "018147", Period, "AN6"));
        Assert.Null(FullFundReports.ParseArchive(Table(22).Replace("1.23%", "--"), "018147", Period, "AN6"));
        var report = FullFundReports.ParseArchive(Table(22).Replace("06-30", "09-30") + Table(35), "018147", Period, "AN6");
        Assert.Equal(35, report?.Assets.Length);
    }

    [Fact]
    public void PdfPreservesTwoShareClassesWithSameRankAndRejectsGaps()
    {
        const string pdf = """
            2026 年 6 月 30 日
            7.3 期末所有股票投资明细
            1 601333 广深铁路 3,000 11,500.00 4.51
            1 00525 广深铁路股份 500 1,500.00 0.62
            7.4 报告期内股票投资组合的重大变动
            """;
        var result = FundReportPdf.Parse(pdf, Period, "AN6");
        Assert.NotNull(result);
        Assert.True(result.FromPdf);
        Assert.Equal(2, result.Assets.Length);
        Assert.Null(FundReportPdf.Parse(pdf.Replace("1 00525", "3 00525"), Period, "AN6"));
        Assert.Null(FundReportPdf.Parse(pdf, Period.AddDays(-1), "AN6"));
    }

    [Fact]
    public void ReadsSplitIsinFromOverseasReport()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            Samsung
            三星电子
            KR7005
            930003
            韩国 402,831 591,867,304.77 7.80
            7.5 报告期内权益投资组合的重大变动
            """;
        var stock = Assert.Single(FundReportPdf.Parse(pdf, Period, "AN6")!.Assets);
        Assert.Equal("ISIN.KR7005930003", stock.Key);
        Assert.Equal(7.8m, stock.Percent);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Feed : HttpMessageHandler
    {
        public int Downloads;
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("aspx")) Downloads++;
            if (Offline) throw new HttpRequestException();
            var body = path.EndsWith("JJGG") ? Notices : path.EndsWith("aspx") ? Table(22) :
                "股票名称</th></tr><tr><td><a href='/unify/r/1.600519'>贵州茅台</a></td><td>5%</td></tr></table>持仓截止日期: 2026-09-30";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    [PostgresFact]
    public async Task FullCacheIsSeparateFromLatestAndSurvivesUnavailableSource()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString));
        await using var root = services.BuildServiceProvider();
        var feed = new Feed();
        using var client = new HttpClient(feed);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var clock = new TestClock();
        var reports = new FullFundReports(client, root.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<FullFundReports>.Instance);
        var provider = new EastmoneyDisclosureProvider(client, memory, reports);
        var position = new FundPositionDto(Guid.NewGuid(), "基金", "018147", null, null, 1, 100, 100, default, 100, 0, 0);
        var full = await FundExposure.AnalyzeAsync([position], provider, default, true);
        Assert.Equal(22, full.Items.Length);
        Assert.Equal(72.94m, full.Uncovered);
        Assert.Equal(Period, Assert.Single(full.Reports).Date);
        var latest = await FundExposure.AnalyzeAsync([position], provider, default);
        Assert.Equal(5m, Assert.Single(latest.Items).Amount);
        Assert.Equal("latest", latest.Mode);
        clock.Now = clock.Now.AddDays(2);
        Assert.Null((await provider.GetAsync("018147", default, true)).Warning);
        Assert.Equal(1, feed.Downloads);
        feed.Offline = true;
        Assert.Null((await provider.GetAsync("018147", default, true)).Warning);
        clock.Now = clock.Now.AddDays(2);
        var fallback = await provider.GetAsync("018147", default, true);
        Assert.Contains("沿用", fallback.Warning);
        Assert.Equal(22, fallback.Assets.Length);
    }
}
