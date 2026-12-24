using System.Text.Json;
using LifeUp.Application.Funds;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Infrastructure.Persistence.Configurations;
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
        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");
        Assert.NotNull(parsed);
        Assert.True(parsed.MarketChecked);
        var stock = Assert.Single(parsed.Assets);
        Assert.Equal("ISIN.KR7005930003", stock.Key);
        Assert.Equal("overseas", stock.Market);
        Assert.Equal(7.8m, stock.Percent);
    }

    [Fact]
    public void ReadsBloombergCodesAndMarketsFromOverseasPdf()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1 2513 HK
            智谱
            香港联交所 中国 10,000 100,000.00 5.10
            2
            Micron Technology
            美光科技
            MU US
            纳斯达克 1,200 200,000.00 4.20
            3
            ASML Holding
            阿斯麦
            ASMLUS
            纽约证券交易所 中国台湾 500 150,000.00 3.30
            4
            Kioxia Holdings
            铠侠
            285AJP
            东京证券交易所 日本 800 80,000.00 2.40
            5
            Chaozhou Three-Circle
            三环集团
            300408 CH
            深圳证券交易所 中国 900 90,000.00 1.50
            6
            Hon Hai Precision
            鸿海精密
            2317 TT
            台湾证券交易所 中国台湾 700 70,000.00 1.10
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.True(parsed.MarketChecked);
        Assert.Equal(6, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.2513.HK", "智谱", 5.10m, "hk"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.MU.US", "美光科技", 4.20m, "us"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.ASML.US", "阿斯麦", 3.30m, "us"), parsed.Assets[2]);
        Assert.Equal(new ExposureAsset("stock", "BBG.285A.JP", "铠侠", 2.40m, "overseas"), parsed.Assets[3]);
        Assert.Equal(new ExposureAsset("stock", "BBG.300408.CH", "三环集团", 1.50m, "cn"), parsed.Assets[4]);
        Assert.Equal(new ExposureAsset("stock", "BBG.2317.TT", "鸿海精密", 1.10m, "overseas"), parsed.Assets[5]);
    }

    [Fact]
    public void ParsesCrossPageOverseasReport018147AndTruncatesTotalRow()
    {
        const string pdf =
            "2026年6月30日\n" +
            "7.4 期末所有权益投资明细\n" +
            "1\n" +
            "Samsung\n" +
            "三星电子\n" +
            "KR7005\n" +
            "930003\n" +
            "韩国 402,831 591,867,304.77 7.80\n" +
            "第 46 页 共 57 页\n" +
            "\f建信新兴市场优选混合型证券投资基金 2026 年中期报告\n" +
            "续表\n" +
            "序号\n" +
            "公司名称（英文）\n" +
            "公司名称（中文）\n" +
            "证券代码\n" +
            "所在证券市场\n" +
            "数量（股）\n" +
            "公允价值（人民币元）\n" +
            "占基金资产净值\n" +
            "比例\n" +
            "（%）\n" +
            "2\n" +
            "2513\n" +
            "HK\n" +
            "智谱\n" +
            "香港联合交易所 中国香港 10,000 100,000.00 5.10\n" +
            "合计 591,967,304.77 12.90\n" +
            "7.5 报告期内权益投资组合的重大变动\n";

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.True(parsed.MarketChecked);
        Assert.Equal(2, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "ISIN.KR7005930003", "三星电子", 7.80m, "overseas"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.2513.HK", "智谱", 5.10m, "hk"), parsed.Assets[1]);
    }

    [Fact]
    public void ParsesSameRankMultiRowAlphabetIn270023WithoutDroppingShareClasses()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            Alphabet Inc
            谷歌
            GOOG US
            纳斯达克 美国 10,000 1,000,000.00 2.10
            GOOGLUS
            纳斯达克 美国 8,000 800,000.00 1.70
            2
            Apple Inc
            苹果
            AAPL US
            纳斯达克 美国 5,000 500,000.00 1.50
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(3, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.GOOG.US", "谷歌", 2.10m, "us"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.GOOGL.US", "谷歌", 1.70m, "us"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.AAPL.US", "苹果", 1.50m, "us"), parsed.Assets[2]);
    }

    [Fact]
    public void ParsesInlineAndWrapped2513HkAndExcludesNoiseRankCandidates()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1 2513 HK 智谱 香港联交所 中国 10,000 100,000.00 5.10
            2
            2513
            HK
            智谱二期
            香港联合交易所 中国香港 5,000 50,000.00 2.20
            2026年中期提示说明
            2 页
            2 HK 假序号 100 1,000.00 0.05
            3 2513 HK 智谱三期 1,000 10,000.00 1.10
            7.5 报告期内权益投资组合的重大变动
            """;

        // 噪声行放在第 1 名权重行之后、第 2 名之前：一旦误判为新序号 2，就会产生无权重块导致返回 null。
        const string distinctPdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1 2513 HK 智谱 香港联交所 中国 10,000 100,000.00 5.10
            2026年中期提示说明
            2 页
            2 HK 说明文字
            2 HK说明文字
            2
            HK
            2
            2514
            HK
            智谱二期
            香港联合交易所 中国香港 5,000 50,000.00 2.20
            3
            00700
            HK
            腾讯控股
            香港联合交易所 中国香港 1,000 300,000.00 3.30
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(distinctPdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(3, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.2513.HK", "智谱", 5.10m, "hk"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.2514.HK", "智谱二期", 2.20m, "hk"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.00700.HK", "腾讯控股", 3.30m, "hk"), parsed.Assets[2]);
        Assert.Null(FundReportPdf.Parse(pdf, Period, "AN6"));
    }

    [Fact]
    public void DoesNotMisparseAllCapsEnglishNameAsBloombergCode()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            CHINA TECH CORP
            中国香港 10,000 100,000.00 5.10
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("CHINA TECH")]
    [InlineData("MICRON TECHNOLOGY")]
    [InlineData("QUALCOMM")]
    [InlineData("LAM RESEARCH")]
    [InlineData("STARBUCKS")]
    [InlineData("AMERICAN EXPRESS")]
    [InlineData("LI AUTO")]
    [InlineData("2513HK")]
    public void RejectsMissingCodeEnglishNamesAndMarketOnlyIssuerName(string line)
    {
        var pdf = $"""
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            {line}
            纳斯达克 10,000 100,000.00 5.10
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.Null(parsed);
    }

    [Fact]
    public void ParsesCodeFirstPureLetterBloombergTickersWithoutCompanyNameHijack()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            MU US
            MICRON TECHNOLOGY
            纳斯达克 美国 1,000 100,000.00 3.00
            2
            LRCX US
            LAM RESEARCH
            纳斯达克 美国 800 80,000.00 2.50
            3
            QCOM US
            QUALCOMM
            纳斯达克 美国 600 60,000.00 2.00
            4
            YUMC US
            YUM CHINA
            纽约证券交易所 美国 500 50,000.00 1.50
            5
            SBUX US
            STARBUCKS
            纳斯达克 美国 400 40,000.00 1.20
            6
            AXP US
            AMERICAN EXPRESS
            纽约证券交易所 美国 300 30,000.00 1.00
            7
            LI US
            LI AUTO
            纳斯达克 美国 200 20,000.00 0.80
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(7, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.MU.US", "MICRON TECHNOLOGY", 3.00m, "us"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.LRCX.US", "LAM RESEARCH", 2.50m, "us"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.QCOM.US", "QUALCOMM", 2.00m, "us"), parsed.Assets[2]);
        Assert.Equal(new ExposureAsset("stock", "BBG.YUMC.US", "YUM CHINA", 1.50m, "us"), parsed.Assets[3]);
        Assert.Equal(new ExposureAsset("stock", "BBG.SBUX.US", "STARBUCKS", 1.20m, "us"), parsed.Assets[4]);
        Assert.Equal(new ExposureAsset("stock", "BBG.AXP.US", "AMERICAN EXPRESS", 1.00m, "us"), parsed.Assets[5]);
        Assert.Equal(new ExposureAsset("stock", "BBG.LI.US", "LI AUTO", 0.80m, "us"), parsed.Assets[6]);
    }

    [Fact]
    public void DoesNotMisclassifyAsciiSubstringsOrTruncateCompanyNameInOverseasPdf()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            00700 HK
            TENCENT
            INTERNET SERVICES
            中国香港 1,000 300,000.00 4.00
            2
            BLK US
            BLACKROCK ASSET
            纽约证券交易所 美国 200 200,000.00 2.50
            3
            00020 HK
            SENSETIME
            香港联合交易所 中国香港 5,000 100,000.00 1.20
            4
            GS US
            FINANCIAL SERVICES
            纽约证券交易所 美国 100 150,000.00 1.80
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(4, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.00700.HK", "TENCENT INTERNET SERVICES", 4.00m, "hk"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.BLK.US", "BLACKROCK ASSET", 2.50m, "us"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.00020.HK", "SENSETIME", 1.20m, "hk"), parsed.Assets[2]);
        Assert.Equal(new ExposureAsset("stock", "BBG.GS.US", "FINANCIAL SERVICES", 1.80m, "us"), parsed.Assets[3]);
    }

    [Fact]
    public void IgnoresStandaloneShareCountBeforeValueAndWeightAfterPriorRowWeight()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            Alphabet Inc
            谷歌
            GOOG US
            纳斯达克 美国 10,000 1,000,000.00 2.10
            GOOGL US
            纳斯达克 美国
            1
            800,000.00 1.70
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(2, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.GOOG.US", "谷歌", 2.10m, "us"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.GOOGL.US", "谷歌", 1.70m, "us"), parsed.Assets[1]);
    }

    [Fact]
    public void PreservesCompanyNamesContainingPlaceOrExchangeWordsInCodeFirstLayout()
    {
        const string pdf = """
            2026年6月30日
            7.4 期末所有权益投资明细
            1
            00388 HK
            香港交易所
            香港联合交易所 美国 1,000 250,000.00 3.20
            1
            00700 HK
            腾讯控股
            香港联合交易所 中国香港 1,000 300,000.00 4.00
            1
            00389 HK
            香港交易所
            香港联合交易所 中国香港 500 125,000.00 1.80
            2
            002463 CH
            沪电股份
            深圳证券交易所 中国 2,000 80,000.00 1.40
            3 00390 HK 香港交易所 香港联合交易所 中国香港 500 100,000.00 1.20
            7.5 报告期内权益投资组合的重大变动
            """;

        var parsed = FundReportPdf.Parse(pdf, Period, "AN6");

        Assert.NotNull(parsed);
        Assert.Equal(5, parsed.Assets.Length);
        Assert.Equal(new ExposureAsset("stock", "BBG.00388.HK", "香港交易所", 3.20m, "hk"), parsed.Assets[0]);
        Assert.Equal(new ExposureAsset("stock", "BBG.00700.HK", "腾讯控股", 4.00m, "hk"), parsed.Assets[1]);
        Assert.Equal(new ExposureAsset("stock", "BBG.00389.HK", "香港交易所", 1.80m, "hk"), parsed.Assets[2]);
        Assert.Equal(new ExposureAsset("stock", "BBG.002463.CH", "沪电股份", 1.40m, "cn"), parsed.Assets[3]);
        Assert.Equal(new ExposureAsset("stock", "BBG.00390.HK", "香港交易所", 1.20m, "hk"), parsed.Assets[4]);
    }

    [Fact]
    public void MergesPdfMarketsIntoArchiveByRankOrWeightAndIdentity()
    {
        var archive = new FundDisclosure(
            Period,
            [
                new ExposureAsset("stock", "unlisted:三星电子.005930", "三星电子", 7.80m),
                new ExposureAsset("stock", "unlisted:智谱.2513", "智谱", 5.10m),
                new ExposureAsset("stock", "unlisted:台光电.2383", "台光电", 2.60m),
                new ExposureAsset("stock", "unlisted:未匹配.9999", "未匹配", 1.25m)
            ],
            DocumentId: "AN6",
            FromPdf: false);
        var pdf = new FundDisclosure(
            Period,
            [
                new ExposureAsset("stock", "ISIN.KR7005930003", "三星电子", 7.80m, "overseas"),
                new ExposureAsset("stock", "BBG.2383.TT", "台光电", 2.60m, "overseas"),
                new ExposureAsset("stock", "BBG.2513.HK", "智谱科技", 5.10m, "hk")
            ],
            DocumentId: "AN6",
            FromPdf: true,
            MarketChecked: true);

        var merged = FullFundReports.MergePdfMarkets(archive, pdf);

        Assert.False(merged.FromPdf);
        Assert.Equal("overseas", merged.Assets[0].Market);
        Assert.Equal("hk", merged.Assets[1].Market);
        Assert.Equal("overseas", merged.Assets[2].Market);
        Assert.Null(merged.Assets[3].Market);
    }

    [Fact]
    public void MatchesBbgShareClassTickerAndPreventsSameWeightMisassignment()
    {
        var archive = new FundDisclosure(
            Period,
            [
                new ExposureAsset("stock", "unlisted:伯克希尔哈撒韦-B.BRK.B", "伯克希尔哈撒韦-B", 4.00m),
                new ExposureAsset("stock", "unlisted:甲公司.AAA", "甲公司", 3.50m),
                new ExposureAsset("stock", "unlisted:乙公司.BBB", "乙公司", 3.50m),
                new ExposureAsset("stock", "unlisted:丙公司.CCC", "丙公司", 2.50m),
                new ExposureAsset("stock", "unlisted:丁公司.DDD", "丁公司", 2.50m)
            ],
            DocumentId: "AN6",
            FromPdf: false);
        var pdf = new FundDisclosure(
            Period,
            [
                new ExposureAsset("stock", "BBG.BRK.B.US", "Berkshire Hathaway", 4.00m, "us"),
                new ExposureAsset("stock", "BBG.BBB.HK", "乙公司", 3.50m, "hk"),
                new ExposureAsset("stock", "BBG.AAA.US", "甲公司", 3.50m, "us"),
                new ExposureAsset("stock", "BBG.XXX.HK", "未知甲", 2.50m, "hk"),
                new ExposureAsset("stock", "BBG.YYY.US", "未知乙", 2.50m, "us")
            ],
            DocumentId: "AN6",
            FromPdf: true,
            MarketChecked: true);

        var merged = FullFundReports.MergePdfMarkets(archive, pdf);

        Assert.Equal("us", merged.Assets[0].Market);
        Assert.Equal("us", merged.Assets[1].Market);
        Assert.Equal("hk", merged.Assets[2].Market);
        Assert.Null(merged.Assets[3].Market);
        Assert.Null(merged.Assets[4].Market);
    }

    [Theory]
    [InlineData("中国香港联合交易所", "hk")]
    [InlineData("香港联合交易所 美国", "hk")]
    [InlineData("港交所", "hk")]
    [InlineData("中国台湾证券交易所", "overseas")]
    [InlineData("纽约证券交易所 中国台湾", "us")]
    [InlineData("美国OTC市场", "us")]
    [InlineData("上海证券交易所 中国", "cn")]
    [InlineData("深圳证券交易所", "cn")]
    [InlineData("北京证券交易所", "cn")]
    [InlineData("沪电股份", null)]
    [InlineData("深南电路", null)]
    [InlineData("BLACKROCK ASSET", null)]
    [InlineData("SENSETIME", null)]
    [InlineData("DEFENSE", null)]
    [InlineData("FINANCIAL SERVICES", null)]
    [InlineData("GLOBAL SECURITIES", null)]
    [InlineData("INTERNET SERVICES", null)]
    [InlineData("PAYMENT SERVICES", null)]
    [InlineData("SSE50", null)]
    [InlineData("美国 OTC 市场", "us")]
    [InlineData("NASDAQ", "us")]
    [InlineData("HKEX", "hk")]
    [InlineData("LSE", "overseas")]
    [InlineData("TSE", "overseas")]
    [InlineData("NSE", "overseas")]
    [InlineData("SSE", "cn")]
    [InlineData("东京证券交易所", "overseas")]
    [InlineData("韩国交易所", "overseas")]
    [InlineData("未知市场", null)]
    public void MapsReportMarketTextWithSafePriority(string text, string? expected)
    {
        Assert.Equal(expected, FundReportPdf.MapReportMarket(text));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Feed : HttpMessageHandler
    {
        public int Downloads;
        public int PdfDownloads;
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("aspx")) Downloads++;
            if (path.EndsWith(".pdf")) PdfDownloads++;
            if (Offline) throw new HttpRequestException();
            var body = path.EndsWith("JJGG") ? Notices : path.EndsWith("aspx") ? Table(22) :
                "股票名称</th></tr><tr><td><a href='/unify/r/1.600519'>贵州茅台</a></td><td>5%</td></tr></table>持仓截止日期: 2026-09-30";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    [PostgresFact]
    public async Task LegacyCacheMissingMarketCheckedHealsOnceAndStopsRepeating()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString));
        await using var root = services.BuildServiceProvider();

        var clock = new TestClock();
        const string legacyPayload = """
            {
              "Date": "2026-06-30",
              "Assets": [
                { "Kind": "stock", "Key": "unlisted:三星电子.005930", "Name": "三星电子", "Percent": 7.80 }
              ],
              "DocumentId": "AN6",
              "FromPdf": false,
              "HasStockTable": false
            }
            """;

        await using (var setupScope = root.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seededAt = clock.Now.AddMinutes(-5);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO fund_report_cache(code, period, payload, checked_at)
                VALUES ({"018147"}, {Period}, CAST({legacyPayload} AS jsonb), {seededAt})
                """);
        }

        var feed = new Feed();
        using var client = new HttpClient(feed);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var reports = new FullFundReports(client, root.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<FullFundReports>.Instance);
        var provider = new EastmoneyDisclosureProvider(client, memory, reports);

        var healed = await provider.GetAsync("018147", default, true);
        Assert.True(healed.MarketChecked);
        Assert.Equal(0, feed.Downloads);
        Assert.Equal(1, feed.PdfDownloads);

        var cachedAgain = await provider.GetAsync("018147", default, true);
        Assert.True(cachedAgain.MarketChecked);
        Assert.Equal(1, feed.PdfDownloads);

        await using var verifyScope = root.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await verifyDb.Set<CachedFundReport>().AsNoTracking().SingleAsync(x => x.Code == "018147");
        var storedPayload = JsonSerializer.Deserialize<FundDisclosure>(stored.Payload);
        Assert.NotNull(storedPayload);
        Assert.True(storedPayload.MarketChecked);
    }

    [PostgresFact]
    public async Task LegacyCacheHealsWhenCheckedAtEqualsNow()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(database.ConnectionString));
        await using var root = services.BuildServiceProvider();

        var clock = new TestClock();
        const string legacyPayload = """
            {
              "Date": "2026-06-30",
              "Assets": [
                { "Kind": "stock", "Key": "unlisted:三星电子.005930", "Name": "三星电子", "Percent": 7.80 }
              ],
              "DocumentId": "AN6",
              "FromPdf": false,
              "HasStockTable": false
            }
            """;

        await using (var setupScope = root.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seededAt = clock.Now;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO fund_report_cache(code, period, payload, checked_at)
                VALUES ({"018147"}, {Period}, CAST({legacyPayload} AS jsonb), {seededAt})
                """);
        }

        var feed = new Feed();
        using var client = new HttpClient(feed);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var reports = new FullFundReports(client, root.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<FullFundReports>.Instance);
        var provider = new EastmoneyDisclosureProvider(client, memory, reports);

        var healed = await provider.GetAsync("018147", default, true);
        Assert.True(healed.MarketChecked);
        Assert.Equal(1, feed.PdfDownloads);

        var cachedAgain = await provider.GetAsync("018147", default, true);
        Assert.True(cachedAgain.MarketChecked);
        Assert.Equal(1, feed.PdfDownloads);

        await using var verifyScope = root.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await verifyDb.Set<CachedFundReport>().AsNoTracking().SingleAsync(x => x.Code == "018147");
        var storedPayload = JsonSerializer.Deserialize<FundDisclosure>(stored.Payload);
        Assert.NotNull(storedPayload);
        Assert.True(storedPayload.MarketChecked);
        Assert.Equal(clock.Now, stored.CheckedAt);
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
