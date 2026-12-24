using System.Net;
using LifeUp.Application.Funds;
using LifeUp.Infrastructure.Quotes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace LifeUp.Tests.Funds;

public class FundAllocationTests
{
    [Fact]
    public void ParsesQdiiAssetAllocationAndMergesDepositaryReceiptsIntoEquity()
    {
        const string html = """
            <table class="w782 comm tzxq">
              <thead>
                <tr>
                  <th>报告期</th>
                  <th>股票占净比</th>
                  <th>存托凭证占净比</th>
                  <th>债券占净比<span class="tips">含质押杠杆说明</span></th>
                  <th>现金占净比</th>
                </tr>
              </thead>
              <tbody>
                <tr>
                  <td>2026-06-30</td>
                  <td>80.15%</td>
                  <td>5.35%</td>
                  <td>---</td>
                  <td>10.20%</td>
                </tr>
              </tbody>
            </table>
            """;

        var parsed = EastmoneyAllocationProvider.ParseAssetAllocation(html);

        Assert.Null(parsed.Warning);
        Assert.NotNull(parsed.Snapshot);
        Assert.Equal(new DateOnly(2026, 6, 30), parsed.Snapshot.Date);
        Assert.Equal(85.50m, parsed.Snapshot.EquityPercent);
        Assert.Equal(0m, parsed.Snapshot.BondPercent);
        Assert.Equal(10.20m, parsed.Snapshot.CashPercent);
        Assert.Equal(4.30m, parsed.Snapshot.OtherDisclosedPercent);
        Assert.False(parsed.Snapshot.HasLeverage);
    }

    [Fact]
    public void PreservesBondFundLeverageWithoutCompressingToHundred()
    {
        const string html = """
            <table class="w782 comm tzxq">
              <thead>
                <tr>
                  <th>报告期</th>
                  <th>债券占净比<span>可能超过100%</span></th>
                  <th>现金占净比</th>
                  <th>股票占净比</th>
                </tr>
              </thead>
              <tbody>
                <tr>
                  <td>2026-06-30</td>
                  <td>118.40%</td>
                  <td>2.60%</td>
                  <td>--</td>
                </tr>
              </tbody>
            </table>
            """;

        var parsed = EastmoneyAllocationProvider.ParseAssetAllocation(html);

        Assert.Null(parsed.Warning);
        Assert.NotNull(parsed.Snapshot);
        Assert.True(parsed.Snapshot.HasLeverage);
        Assert.Equal(118.40m, parsed.Snapshot.BondPercent);
        Assert.Equal(2.60m, parsed.Snapshot.CashPercent);
        Assert.Equal(0m, parsed.Snapshot.EquityPercent);
        Assert.Equal(0m, parsed.Snapshot.OtherDisclosedPercent);
    }

    [Fact]
    public void PlacesMoneyMarketDifferenceIntoOtherDisclosed()
    {
        const string html = """
            <table class="w782 comm tzxq">
              <thead>
                <tr>
                  <th>报告期</th>
                  <th>股票占净比</th>
                  <th>债券占净比</th>
                  <th>现金占净比</th>
                </tr>
              </thead>
              <tbody>
                <tr>
                  <td>2026-06-30</td>
                  <td>---</td>
                  <td>42.50%</td>
                  <td>35.00%</td>
                </tr>
              </tbody>
            </table>
            """;

        var parsed = EastmoneyAllocationProvider.ParseAssetAllocation(html);

        Assert.Null(parsed.Warning);
        Assert.NotNull(parsed.Snapshot);
        Assert.False(parsed.Snapshot.HasLeverage);
        Assert.Equal(22.50m, parsed.Snapshot.OtherDisclosedPercent);
    }

    [Fact]
    public void SeparatesCsrcAndGicsIndustryCodesWithinSingleFund()
    {
        const string json = """
            {
              "ErrCode": 0,
              "Data": {
                "QuarterInfos": [
                  {
                    "JZRQ": "2026-09-30",
                    "HYPZInfo": []
                  },
                  {
                    "JZRQ": "2026-06-30",
                    "HYPZInfo": [
                      { "HYDM": "C", "HYMC": "制造业", "ZJZBL": "40.25" },
                      { "HYDM": "i", "HYMC": "信息传输、软件和信息技术服务业", "ZJZBL": "12.50%" },
                      { "HYDM": "45", "HYMC": "信息技术", "ZJZBL": 18.30 },
                      { "HYDM": "25", "HYMC": "可选消费", "ZJZBL": "9.10" },
                      { "HYDM": "99", "HYMC": "其他行业", "ZJZBL": "1.20" }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = EastmoneyAllocationProvider.ParseIndustryAllocation(json);

        Assert.Null(parsed.Warning);
        Assert.NotNull(parsed.Snapshot);
        Assert.Equal(new DateOnly(2026, 6, 30), parsed.Snapshot.Date);
        Assert.Equal(2, parsed.Snapshot.Items.Count(item => item.Taxonomy == FundAllocation.TaxonomyCsrc));
        Assert.Equal(3, parsed.Snapshot.Items.Count(item => item.Taxonomy == FundAllocation.TaxonomyGics));
        Assert.Contains(parsed.Snapshot.Items, item => item.Taxonomy == "csrc" && item.Code == "I" && item.Percent == 12.50m);
        Assert.Contains(parsed.Snapshot.Items, item => item.Taxonomy == "gics" && item.Code == "99" && item.Percent == 1.20m);
    }

    [Fact]
    public void TreatsEmptyIndustryQuarterAsNormalEmptyWithoutWarning()
    {
        const string json = """
            {
              "ErrCode": 0,
              "Data": {
                "QuarterInfos": [
                  { "JZRQ": "2026-06-30", "HYPZInfo": [] }
                ]
              }
            }
            """;

        var parsed = EastmoneyAllocationProvider.ParseIndustryAllocation(json);

        Assert.Null(parsed.Snapshot);
        Assert.Null(parsed.Warning);
    }

    [Fact]
    public async Task IndexFundFastPathSkipsExternalAllocationProvider()
    {
        var disclosureProvider = new StubDisclosureProvider();
        var allocationProvider = new RecordingAllocationProvider();
        var positions = new[]
        {
            new FundPositionDto(Guid.NewGuid(), "纳指ETF", "159509", null, null, 1, 300m, 300m, default, 300m, 0, 0),
            new FundPositionDto(Guid.NewGuid(), "主动混基", "000001", null, null, 1, 200m, 200m, default, 200m, 0, 0)
        };

        var result = await FundAllocation.AnalyzeAsync(positions, disclosureProvider, allocationProvider, default);

        Assert.Equal(["000001"], allocationProvider.RequestedCodes);
        Assert.Equal(500m, result.Total);
        Assert.True(result.HasLeverage);
        Assert.Equal(110m, result.TotalExposurePercent);
        Assert.Equal(300m, result.Assets.Single(bucket => bucket.Key == "index").Amount);
        Assert.Equal(60m, result.Industries.IndexExcludedPercent);
        Assert.Equal(1, result.Industries.DisclosedFundCount);
        Assert.Equal(40m, result.Industries.DisclosedPercent);
        Assert.Single(result.Industries.Csrc);
        Assert.Single(result.Industries.Gics);
    }

    [Fact]
    public async Task SingleFlightsConcurrentRequestsForSameCodeAndCachesFailures()
    {
        var handler = new CountingHttpMessageHandler();
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new EastmoneyAllocationProvider(client, cache, NullLogger<EastmoneyAllocationProvider>.Instance);

        var results = await Task.WhenAll(
            provider.GetAsync("000088", default),
            provider.GetAsync("000088", default),
            provider.GetAsync("000088", default));

        Assert.Equal(1, handler.AssetRequests);
        Assert.Equal(1, handler.IndustryRequests);
        Assert.All(results, result =>
        {
            Assert.NotNull(result.Asset);
            Assert.NotNull(result.IndustryWarning);
        });

        // 瞬时错误应进入 15 分钟短缓存，短时间内重复请求不打上游。
        await provider.GetAsync("000088", default);
        Assert.Equal(1, handler.AssetRequests);
        Assert.Equal(1, handler.IndustryRequests);
    }

    private sealed class StubDisclosureProvider : IFundDisclosureProvider
    {
        public Task<FundDisclosure> GetAsync(string code, CancellationToken token, bool full = false)
        {
            var disclosure = code == "159509"
                ? new FundDisclosure(null, [new ExposureAsset("index", "纳斯达克科技市值加权指数", "纳斯达克科技市值加权指数", 100m)])
                : new FundDisclosure(new DateOnly(2026, 6, 30), [new ExposureAsset("stock", "1.600519", "贵州茅台", 8m)]);

            return Task.FromResult(disclosure);
        }
    }

    private sealed class RecordingAllocationProvider : IFundAllocationProvider
    {
        public List<string> RequestedCodes { get; } = [];

        public Task<FundAllocationData> GetAsync(string code, CancellationToken token)
        {
            RequestedCodes.Add(code);
            return Task.FromResult(new FundAllocationData(
                new AssetAllocationSnapshot(new DateOnly(2026, 6, 30), 20m, 100m, 5m, 0m, true),
                new IndustryAllocationSnapshot(
                    new DateOnly(2026, 6, 30),
                    [
                        new IndustryAllocationItem(FundAllocation.TaxonomyCsrc, "C", "制造业", 30m),
                        new IndustryAllocationItem(FundAllocation.TaxonomyGics, "45", "信息技术", 15m)
                    ])));
        }
    }

    private sealed class CountingHttpMessageHandler : HttpMessageHandler
    {
        private int _assetRequests;
        private int _industryRequests;

        public int AssetRequests => _assetRequests;

        public int IndustryRequests => _industryRequests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(30, cancellationToken);

            if (request.RequestUri!.AbsolutePath.Contains("zcpz_", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _assetRequests);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <table class="w782 comm tzxq">
                          <thead><tr><th>报告期</th><th>股票占净比</th><th>债券占净比</th><th>现金占净比</th></tr></thead>
                          <tbody><tr><td>2026-06-30</td><td>50.00%</td><td>30.00%</td><td>15.00%</td></tr></tbody>
                        </table>
                        """)
                };
            }

            Interlocked.Increment(ref _industryRequests);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }
    }
}
