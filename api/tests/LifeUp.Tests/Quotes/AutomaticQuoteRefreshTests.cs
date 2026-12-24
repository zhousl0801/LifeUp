using System.Collections.Concurrent;
using LifeUp.Api.Quotes;
using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Application.Quotes;
using LifeUp.Application.Stocks;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeUp.Tests.Quotes;

public sealed class AutomaticQuoteRefreshTests
{
    private static readonly DateOnly Monday = new(2026, 10, 19);
    private static readonly DateOnly Tuesday = new(2026, 10, 20);
    private static readonly DateOnly Friday = new(2026, 10, 23);
    private static readonly DateOnly Saturday = new(2026, 10, 24);
    private static readonly DateOnly NationalDayMonday = new(2026, 10, 5);

    [Fact]
    public async Task DomesticFund_WithMondayNavAndIncrementingClock_SkipsTuesdayMorningAndAfternoon()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.25m, Monday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider, autoIncrement: TimeSpan.FromSeconds(1));
        var position = await CreateFundAsync(context, "沪深300", "000001", Monday.AddDays(-3), confirmationDelayDays: 1);

        // 先通过一次真实净值更新触发 Batch/Replay，在递增时钟下 RecordQuoteSyncAttempt(T1) != RestoreProjection.UpdatedAt(T2)。
        await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);
        var updatedPosition = context.Repository.FundPositions.Single(item => item.Id == position.Id);
        Assert.NotEqual(updatedPosition.LastQuoteAttemptAt, updatedPosition.UpdatedAt);

        var callsAfterSeed = provider.LatestCalls;
        context.Time.Set(UtcAt(Tuesday, 10, 0));
        var morning = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        context.Time.Set(UtcAt(Tuesday, 14, 0));
        var afternoon = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(0, morning!.FundAttempted);
        Assert.Equal(0, afternoon!.FundAttempted);
        Assert.Equal(callsAfterSeed, provider.LatestCalls);
        Assert.Equal(0, provider.ForDateCalls);
    }

    [Fact]
    public async Task DomesticFund_TuesdayEvening_TenCodesEightComplete_OnlyRequestsMissingTwo()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.5m, Tuesday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider, autoIncrement: TimeSpan.FromSeconds(1));

        await CreateFundAsync(context, "待更新基金9", "000009", Monday, confirmationDelayDays: 1);
        await CreateFundAsync(context, "待更新基金10", "000010", Monday, confirmationDelayDays: 1);

        context.Time.Set(UtcAt(Tuesday, 18, 1));
        for (var index = 1; index <= 8; index++)
        {
            await CreateFundAsync(context, $"已更新基金{index}", $"00000{index}", Tuesday, confirmationDelayDays: 1);
        }

        context.Time.Set(UtcAt(Tuesday, 18, 5));
        var run = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(2, run!.FundAttempted);
        Assert.Equal(2, provider.LatestCalls);
        Assert.Equal(["000009", "000010"], provider.LatestCodes.OrderBy(code => code, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task DomesticFund_WindowSwitchAt1800_AndDaytimeEveningWeekendThrottling()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.1m, Monday.AddDays(-3), "eastmoney", time));
        var context = await CreateAsync(UtcAt(Tuesday, 10, 0), provider);
        await CreateFundAsync(context, "普通基金", "000001", Monday.AddDays(-3), confirmationDelayDays: 2);

        context.Time.Set(UtcAt(Tuesday, 12, 1));
        var daytimeFirst = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 13, 59));
        var daytimeBlocked = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 14, 2));
        var daytimeSecond = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        // 17:50 刚查过，18:05 进入晚间披露窗口后仍允许首次补查。
        context.Time.Set(UtcAt(Tuesday, 17, 50));
        var beforeEvening = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 18, 5));
        var eveningFirst = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 18, 20));
        var eveningBlocked = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 18, 36));
        var eveningSecond = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        // 周六 18:00 后不得误套用 30 分钟规则，必须维持 120 分钟节流。
        context.Time.Set(UtcAt(Saturday, 18, 10));
        var weekendFirst = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Saturday, 18, 50));
        var weekendBlocked = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Saturday, 20, 10));
        var weekendSecond = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(1, daytimeFirst!.FundAttempted);
        Assert.Equal(0, daytimeBlocked!.FundAttempted);
        Assert.Equal(1, daytimeSecond!.FundAttempted);
        Assert.Equal(1, beforeEvening!.FundAttempted);
        Assert.Equal(1, eveningFirst!.FundAttempted);
        Assert.Equal(0, eveningBlocked!.FundAttempted);
        Assert.Equal(1, eveningSecond!.FundAttempted);
        Assert.Equal(1, weekendFirst!.FundAttempted);
        Assert.Equal(0, weekendBlocked!.FundAttempted);
        Assert.Equal(1, weekendSecond!.FundAttempted);
        Assert.Equal(7, provider.LatestCalls);
    }

    [Fact]
    public async Task DomesticFund_ConfirmationDelayDaysTwo_StillUsesDomesticRules()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.2m, Monday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Tuesday, 10, 0), provider);
        await CreateFundAsync(context, "境内债券基金", "000001", Monday, confirmationDelayDays: 2);

        var morning = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 18, 5));
        var evening = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(0, morning!.FundAttempted);
        Assert.Equal(1, evening!.FundAttempted);
    }

    [Fact]
    public async Task QdiiFund_DuringChinaHoliday_StillRetriesLowFrequencyForOverseasNav()
    {
        var sep30 = new DateOnly(2026, 9, 30);
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.2m, sep30, "eastmoney", time));
        var context = await CreateAsync(UtcAt(sep30, 19, 0), provider);
        await CreateFundAsync(context, "纳指ETF联接A", "000001", sep30, confirmationDelayDays: 2);

        // 2026-10-05 中国休市，但 2026-10-02 美国与香港开市，不应被中国日历永久跳过。
        context.Time.Set(UtcAt(NationalDayMonday, 10, 0));
        var first = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(NationalDayMonday, 11, 30));
        var throttled = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);
        context.Time.Set(UtcAt(NationalDayMonday, 12, 1));
        var middayRetry = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(1, first!.FundAttempted);
        Assert.Equal(0, throttled!.FundAttempted);
        Assert.Equal(1, middayRetry!.FundAttempted);
        Assert.Equal(2, provider.LatestCalls);
    }

    [Fact]
    public async Task ManualNavOverwrite_AndManualNewerValuationFollowedByOldExternalQuote_AreNotTrusted()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.15m, Monday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider, autoIncrement: TimeSpan.FromSeconds(1));

        // 场景 1：直接篡改持仓投影净值与观测记录不一致（放在 StageAsync 重放之后，避免被回放还原）。
        var direct = await CreateFundAsync(context, "直接覆写基金", "000001", Monday, confirmationDelayDays: 1);

        // 场景 2：手工录入较新日期估值，随后外部返回旧日期净值，不应把手工来源洗白为外部来源。
        var manual = await CreateFundAsync(context, "手工估值基金", "000002", Monday, confirmationDelayDays: 1);
        var ledger = context.Repository.Ledger!;
        var manualTx = AssetTransaction.CreateFundQuote(
            ledger.Id,
            manual.Id,
            1.35m,
            "手工估值基金",
            Tuesday,
            Guid.NewGuid(),
            context.Dates.UtcNow,
            "manual");
        await new LedgerHistoryRebuilder(context.Repository, context.Dates)
            .StageAsync(ledger, manualTx, Tuesday, Tuesday, null, CancellationToken.None);
        await context.Repository.SaveChangesAsync(CancellationToken.None);

        context.Repository.FundPositions.Single(item => item.Id == direct.Id)
            .UpdateQuote(1.09m, Monday, context.Dates.UtcNow);

        // 手工更新后调用一次刷新（10:00），外部返回更旧日期 Monday。
        context.Time.Set(UtcAt(Tuesday, 10, 0));
        await context.Funds.RefreshQuoteAsync(manual.Id, CancellationToken.None, confirmDueBuys: false);
        Assert.Equal("manual", context.Repository.FundPositions.Single(item => item.Id == manual.Id).LastQuoteSource);

        context.Time.Set(UtcAt(Tuesday, 15, 0));
        var run = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(2, run!.FundAttempted);
    }

    [Fact]
    public async Task AssigningGroupAndSettingPriorProfit_DoNotInvalidateCredibleFundNav()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 1.2m, Monday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider, autoIncrement: TimeSpan.FromSeconds(1));
        var position = await CreateFundAsync(context, "分组基金", "000001", Monday, confirmationDelayDays: 1);

        var group = FundGroup.Create(context.Repository.Ledger!.Id, "核心", 0, context.Dates.UtcNow);
        await context.Repository.AddFundGroupAsync(group, CancellationToken.None);
        context.Repository.FundPositions.Single(item => item.Id == position.Id)
            .AssignGroup(group.Id, context.Dates.UtcNow);
        await context.Funds.SetPriorRealizedProfitAsync(
            position.Id,
            new SetPriorRealizedProfitRequest(88.50m, null, Guid.NewGuid()),
            CancellationToken.None);

        context.Time.Set(UtcAt(Tuesday, 10, 0));
        var run = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(0, run!.FundAttempted);
        Assert.Equal(0, provider.LatestCalls);
    }

    [Fact]
    public async Task FailedAutomaticFundRefresh_SharesPrefetchFailureWithoutDuplicateExternalCalls()
    {
        var provider = new CountingFundProvider((_, _) => throw new QuoteUnavailableException("暂时不可用"));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider);
        await CreateFundAsync(context, "平台甲", "000001", Monday.AddDays(-5), confirmationDelayDays: 1, platform: "平台甲");
        await CreateFundAsync(context, "平台乙", "000001", Monday.AddDays(-5), confirmationDelayDays: 1, platform: "平台乙");

        context.Time.Set(UtcAt(Tuesday, 10, 0));
        var first = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "automatic",
            retryCount: 1,
            TimeSpan.Zero,
            automatic: true,
            CancellationToken.None);
        context.Time.Set(UtcAt(Tuesday, 11, 30));
        var second = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(2, first!.FundFailed);
        Assert.True(first.StatusChanged);
        Assert.False(first.BusinessChanged);
        Assert.Equal(2, provider.LatestCalls); // 同代码两持仓共享预取失败与重试预算（1+1=2）。
        Assert.Equal(0, second!.FundAttempted);
    }

    [Fact]
    public async Task DueBuyConfirmation_ZeroSharesAllLatestSkipped_CallsOnlyGetForDate()
    {
        var provider = new CountingFundProvider((code, time) =>
            new ExternalFundQuote(code, 12m, Monday, "eastmoney", time));
        var context = await CreateAsync(UtcAt(Monday, 19, 0), provider, autoIncrement: TimeSpan.FromSeconds(1));
        var position = await CreateFundAsync(context, "零份额基金", "000001", Monday, confirmationDelayDays: 1, shares: 0m, cost: 0m);
        await context.Funds.BuyAsync(
            new BuyFundRequest(position.Id, 100m, Monday, null, Guid.NewGuid(), TradeDate: Monday),
            CancellationToken.None);

        context.Time.Set(UtcAt(Tuesday, 10, 0));
        var run = await RefreshAsync(context, QuoteRefreshScope.Funds, automatic: true);

        Assert.Equal(0, run!.FundAttempted);
        Assert.Equal(0, provider.LatestCalls);
        Assert.Equal(1, provider.ForDateCalls);
        Assert.Equal([("000001", Monday)], provider.ForDateRequests.ToArray());
        Assert.Equal(1, run.ConfirmedBuys);
        Assert.True(run.BusinessChanged);
    }

    [Fact]
    public async Task StockPortfolio_SkipsClearedPositionsOnlyInAutomaticMode()
    {
        var provider = new CountingStockProvider(Tuesday, new TimeOnly(10, 0, 0));
        var context = await CreateAsync(UtcAt(Tuesday, 10, 0), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Monday);
        await SaveStockAsync(context, "000001", "平安银行", shares: 0m, cost: 0m, priceDate: Monday);

        var automatic = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        var manual = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        Assert.Equal(1, automatic!.StockAttempted);
        Assert.Equal(2, manual!.StockAttempted);
        Assert.Equal(3, provider.Calls);
    }

    [Fact]
    public async Task StockSessionSchedule_MorningOpenMiddayBreakAfternoonResumeAndCloseBuffer()
    {
        var provider = new CountingStockProvider(Tuesday, new TimeOnly(11, 29, 59));
        var context = await CreateAsync(UtcAt(Monday, 15, 10), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Monday);

        // 周一收盘已确认后，周二盘前 09:14 跳过。
        provider.PriceDate = Monday;
        provider.QuoteTime = new TimeOnly(15, 0, 1);
        await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        context.Time.Set(UtcAt(Tuesday, 9, 14));
        var preMarket = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 09:15 开盘允许首查，60 秒内节流。
        provider.PriceDate = Tuesday;
        provider.QuoteTime = new TimeOnly(9, 15, 1);
        context.Time.Set(UtcAt(Tuesday, 9, 15));
        var openFirst = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 9, 15, 59));
        var openThrottled = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 9, 16, 0));
        var openSecond = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 午休：先拿到 11:29:59 缺上午收市证据继续限频补查；拿到 11:30:00 后停止。
        provider.QuoteTime = new TimeOnly(11, 29, 59);
        context.Time.Set(UtcAt(Tuesday, 11, 31));
        var middayFirst = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 11, 33));
        var middayThrottled = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        provider.QuoteTime = new TimeOnly(11, 30, 0);
        context.Time.Set(UtcAt(Tuesday, 11, 36));
        var middayConfirmed = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 12, 30));
        var middayStopped = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 13:00 恢复下午盘中（不被午休时间戳阻塞）。
        provider.QuoteTime = new TimeOnly(13, 0, 1);
        context.Time.Set(UtcAt(Tuesday, 13, 0));
        var afternoonResume = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 15:00 至 15:05 留出缓冲不请求；15:05 起正式补查。
        context.Time.Set(UtcAt(Tuesday, 15, 2));
        var closeBuffer = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        provider.QuoteTime = new TimeOnly(15, 0, 1);
        context.Time.Set(UtcAt(Tuesday, 15, 5));
        var postClose = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Tuesday, 15, 20));
        var postCloseStopped = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        Assert.Equal(0, preMarket!.StockAttempted);
        Assert.Equal(1, openFirst!.StockAttempted);
        Assert.Equal(0, openThrottled!.StockAttempted);
        Assert.Equal(1, openSecond!.StockAttempted);
        Assert.Equal(1, middayFirst!.StockAttempted);
        Assert.Equal(0, middayThrottled!.StockAttempted);
        Assert.Equal(1, middayConfirmed!.StockAttempted);
        Assert.Equal(0, middayStopped!.StockAttempted);
        Assert.Equal(1, afternoonResume!.StockAttempted);
        Assert.Equal(0, closeBuffer!.StockAttempted);
        Assert.Equal(1, postClose!.StockAttempted);
        Assert.Equal(0, postCloseStopped!.StockAttempted);
    }

    [Fact]
    public async Task FridayDelayedSnapshot_RetriesOnSaturday_AndDoesNotOverwriteNewerSameDayQuote()
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(14, 58, 0))
        {
            Price = 11.80m
        };
        var context = await CreateAsync(UtcAt(Friday, 15, 6), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var fridayRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        context.Time.Set(UtcAt(Saturday, 9, 0));
        provider.QuoteTime = new TimeOnly(15, 0, 1);
        provider.Price = 12.00m;
        var saturdayConfirmed = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 随后手工刷新若拿到更早的 14:58:00 11.80 快照，不得覆盖已生效的 15:00:01 12.00 收盘价。
        provider.QuoteTime = new TimeOnly(14, 58, 0);
        provider.Price = 11.80m;
        var staleManual = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);
        var position = context.Repository.StockPositions.Single();

        context.Time.Set(UtcAt(Saturday, 11, 0));
        var saturdayStopped = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        Assert.Equal(1, fridayRun!.StockAttempted);
        Assert.Equal(1, saturdayConfirmed!.StockAttempted);
        Assert.Equal(0, staleManual!.Updated);
        Assert.Equal(12.00m, position.Price);
        Assert.Equal(0, saturdayStopped!.StockAttempted);
    }

    [Fact]
    public async Task StockClosingPriceSameAsIntraday_ConfirmsAndStops_AndRestartRefetchesOnce()
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(14, 58, 0))
        {
            Price = 12.00m
        };
        var context = await CreateAsync(UtcAt(Friday, 14, 58), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var intraday = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        provider.QuoteTime = new TimeOnly(15, 0, 1);
        context.Time.Set(UtcAt(Friday, 15, 6));
        var confirmed = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        context.Time.Set(UtcAt(Friday, 15, 20));
        var stopped = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);

        // 模拟重启：更换全新的 StockCloseConfirmationCache 实例。
        var restartedQuotes = new QuoteRefreshService(
            context.Repository,
            context.Funds,
            context.Gold,
            context.Stocks,
            context.Dates,
            new QuoteRefreshMonitor(),
            Options.Create(new QuoteRefreshOptions { RetryDelaySeconds = 0 }),
            NullLogger<QuoteRefreshService>.Instance,
            stockQuoteProvider: provider,
            stockCloseCache: new StockCloseConfirmationCache());
        context.Time.Set(UtcAt(Saturday, 9, 0));
        var afterRestart = await restartedQuotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "automatic",
            0,
            TimeSpan.Zero,
            automatic: true,
            CancellationToken.None);
        context.Time.Set(UtcAt(Saturday, 10, 0));
        var stoppedAgain = await restartedQuotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "automatic",
            0,
            TimeSpan.Zero,
            automatic: true,
            CancellationToken.None);

        Assert.Equal(1, intraday!.Updated);
        Assert.Equal(0, confirmed!.Updated);
        Assert.False(confirmed.BusinessChanged);
        Assert.Equal(0, stopped!.StockAttempted);
        Assert.Equal(1, afterRestart!.StockAttempted);
        Assert.Equal(0, stoppedAgain!.StockAttempted);
    }

    [Fact]
    public async Task StockCloseConfirmationCache_EnforcesNullAndBoundaryTimes_AndInvalidatesOnManualCorrection()
    {
        var cache = new StockCloseConfirmationCache();
        var provider = new CountingStockProvider(Friday, null) { Price = 12.00m };
        var context = await CreateAsync(UtcAt(Friday, 15, 6), stockProvider: provider, closeCache: cache);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Friday);
        var position = context.Repository.StockPositions.Single();

        // null 时间不得确认。
        await context.Stocks.RefreshQuoteAsync(position.Id, CancellationToken.None);
        var latest = await context.Repository.GetLatestPriceObservationAsync(
            context.Repository.Ledger!.Id, AssetType.Stock, position.Id, CancellationToken.None);
        Assert.False(cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.MorningClose, context.Dates.UtcNow));
        Assert.False(cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.DayClose, context.Dates.UtcNow));

        // 11:29:59 不确认午收；11:30:00 确认午收不确认收盘；14:59:59 不确认收盘；15:00:00 确认收盘。
        var boundaries = new[]
        {
            (Time: new TimeOnly(11, 29, 59), Morning: false, Day: false),
            (Time: new TimeOnly(11, 30, 0), Morning: true, Day: false),
            (Time: new TimeOnly(14, 59, 59), Morning: true, Day: false),
            (Time: new TimeOnly(15, 0, 0), Morning: true, Day: true)
        };

        foreach (var boundary in boundaries)
        {
            provider.QuoteTime = boundary.Time;
            var refreshed = await context.Stocks.RefreshQuoteAsync(position.Id, CancellationToken.None);
            Assert.Equal(AssetOperationStatus.Success, refreshed.Status);
            latest = await context.Repository.GetLatestPriceObservationAsync(
                context.Repository.Ledger.Id, AssetType.Stock, position.Id, CancellationToken.None);
            Assert.Equal(boundary.Morning, cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.MorningClose, context.Dates.UtcNow));
            Assert.Equal(boundary.Day, cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.DayClose, context.Dates.UtcNow));
        }

        // 手动刷新确认后，紧接着的自动检查应跳过。
        context.Time.Set(UtcAt(Friday, 15, 20));
        var afterManual = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        Assert.Equal(0, afterManual!.StockAttempted);

        // 手工同价核对覆盖必须使旧收盘确认证据失效。
        await context.Stocks.SaveHoldingAsync(
            new SaveStockHoldingRequest(
                StockMarket.Shanghai,
                "600519",
                "贵州茅台",
                100m,
                1000m,
                12.00m,
                Friday,
                Friday,
                "手工同价核对",
                Guid.NewGuid(),
                ExpectedVersion: position.Version,
                PositionId: position.Id),
            CancellationToken.None);
        latest = await context.Repository.GetLatestPriceObservationAsync(
            context.Repository.Ledger.Id, AssetType.Stock, position.Id, CancellationToken.None);
        Assert.False(cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.DayClose, context.Dates.UtcNow));
    }

    [Fact]
    public async Task StockSaveFailure_DoesNotRecordCloseConfirmationEvidence()
    {
        var baseRepo = new FakeLedgerRepository();
        var cache = new StockCloseConfirmationCache();
        var time = new SettableTimeProvider(UtcAt(Friday, 15, 6));
        var dates = new BusinessDateProvider(time);
        await new LedgerService(baseRepo, dates).InitializeAsync(
            new InitializeLedgerRequest(Friday.AddMonths(-2), 10000m),
            CancellationToken.None);
        var failingRepo = new FailingQuoteSaveRepository(baseRepo);
        var provider = new CountingStockProvider(Friday, new TimeOnly(15, 0, 1)) { Price = 12.00m };
        var stocks = new StockService(baseRepo, dates, provider, closeCache: cache);
        await stocks.SaveHoldingAsync(
            new SaveStockHoldingRequest(
                StockMarket.Shanghai,
                "600519",
                "贵州茅台",
                100m,
                1000m,
                10m,
                Thursday(),
                Thursday(),
                null,
                Guid.NewGuid()),
            CancellationToken.None);

        failingRepo.FailNextQuoteSave = true;
        var failingStocks = new StockService(failingRepo, dates, provider, closeCache: cache);
        var position = baseRepo.StockPositions.Single();

        await Assert.ThrowsAsync<IOException>(() => failingStocks.RefreshQuoteAsync(position.Id, CancellationToken.None));
        var latest = await baseRepo.GetLatestPriceObservationAsync(
            baseRepo.Ledger!.Id, AssetType.Stock, position.Id, CancellationToken.None);
        Assert.False(cache.IsConfirmed(position, latest, Friday, StockCloseConfirmationStage.DayClose, dates.UtcNow));
    }

    [Fact]
    public async Task StockRefresh_PreviousCloseChangeAndStatusTransitions_AreReportedSeparately()
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(10, 0, 0))
        {
            Price = 12.00m,
            PreviousClose = 11.00m
        };
        var context = await CreateAsync(UtcAt(Friday, 10, 0), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var initial = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        // 价格不变但昨收变化 -> BusinessChanged 为 true（影响当日盈亏）。
        provider.PreviousClose = 11.50m;
        var previousCloseUpdated = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        // 首次同步失败 -> BusinessChanged 为 false，StatusChanged 为 true。
        provider.Error = new QuoteUnavailableException("网络超时");
        var firstFailure = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        // 相同错误再次失败 -> StatusChanged 为 false。
        var sameFailure = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        // 同价成功恢复 -> BusinessChanged 为 false，StatusChanged 为 true。
        provider.Error = null;
        var recovered = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);

        Assert.True(initial!.BusinessChanged);
        Assert.Equal(0, previousCloseUpdated!.Updated);
        Assert.True(previousCloseUpdated.BusinessChanged);
        Assert.False(firstFailure!.BusinessChanged);
        Assert.True(firstFailure.StatusChanged);
        Assert.False(sameFailure!.StatusChanged);
        Assert.False(recovered!.BusinessChanged);
        Assert.True(recovered.StatusChanged);
    }

    [Fact]
    public async Task StockPrefetchFailure_WithRetries_DoesNotSendDuplicateRequests()
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(10, 0, 0))
        {
            Error = new QuoteUnavailableException("上游故障")
        };
        var context = await CreateAsync(UtcAt(Friday, 10, 0), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "automatic",
            retryCount: 1,
            TimeSpan.Zero,
            automatic: true,
            CancellationToken.None);

        Assert.Equal(1, run!.StockFailed);
        Assert.Equal(2, run.Items.Single().Attempts);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Scheduler_ReportsAccurateScope_AndExecutesAutomaticPolicy()
    {
        Assert.Equal(QuoteRefreshScope.All, QuoteRefreshSchedulerService.ResolveReportedScope(
            new QuoteRefreshOptions { IncludeFunds = true, IncludeGold = true, IncludeStocks = true }));
        Assert.Null(QuoteRefreshSchedulerService.ResolveReportedScope(
            new QuoteRefreshOptions { IncludeFunds = true, IncludeGold = false, IncludeStocks = true }));
        Assert.Equal(QuoteRefreshScope.Stocks, QuoteRefreshSchedulerService.ResolveReportedScope(
            new QuoteRefreshOptions { IncludeFunds = false, IncludeGold = false, IncludeStocks = true }));

        var repository = new FakeLedgerRepository();
        var time = new SettableTimeProvider(UtcAt(Tuesday, 10, 0));
        var dates = new BusinessDateProvider(time);
        await new LedgerService(repository, dates).InitializeAsync(
            new InitializeLedgerRequest(Tuesday.AddMonths(-2), 10000m),
            CancellationToken.None);
        var fundProvider = new CountingFundProvider((code, instant) =>
            new ExternalFundQuote(code, 1.2m, Monday, "eastmoney", instant));
        var monitor = new QuoteRefreshMonitor();
        var services = new ServiceCollection();
        services.AddSingleton<ILedgerRepository>(repository);
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(dates);
        services.AddSingleton(monitor);
        services.AddSingleton<StockCloseConfirmationCache>();
        services.AddSingleton<IFundQuoteProvider>(fundProvider);
        services.AddScoped<FundService>();
        services.AddScoped<GoldService>();
        services.AddScoped<StockService>();
        services.AddLogging();
        services.AddOptions<QuoteRefreshOptions>().Configure(options =>
        {
            options.Enabled = true;
            options.RunOnStartup = true;
            options.IntervalSeconds = 3600;
            options.RetryCount = 0;
            options.RetryDelaySeconds = 0;
            options.IncludeFunds = true;
            options.IncludeGold = false;
            options.IncludeStocks = true;
        });
        services.AddScoped<QuoteRefreshService>();

        await using var provider = services.BuildServiceProvider();
        await TestFundQuotes.CreatePositionAsync(
            repository,
            dates,
            new CreateFundPositionRequest(
                "已齐基金",
                "000001",
                "A",
                "平台",
                100m,
                1000m,
                12m,
                Monday,
                null,
                Guid.NewGuid(),
                HoldingDate: Monday,
                ConfirmationDelayDays: 1),
            CancellationToken.None);

        var scheduler = new QuoteRefreshSchedulerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptions<QuoteRefreshOptions>>(),
            monitor,
            dates,
            NullLogger<QuoteRefreshSchedulerService>.Instance);

        await scheduler.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (monitor.Snapshot().LastRun is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await scheduler.StopAsync(CancellationToken.None);

        var lastRun = monitor.Snapshot().LastRun;
        Assert.NotNull(lastRun);
        Assert.Equal("scheduled", lastRun.Trigger);
        Assert.Null(lastRun.Scope);
        Assert.Equal([QuoteRefreshScope.Funds, QuoteRefreshScope.Stocks], lastRun.CoveredScopes);
        Assert.Equal(0, lastRun.FundAttempted);
        Assert.Equal(0, fundProvider.LatestCalls);
    }

    [Theory]
    [InlineData("automaticBatch")]
    [InlineData("manualBatch")]
    [InlineData("singleManual")]
    public async Task StockRefreshFailure_PreservesSameDayStaleQuoteProtection_UntilValidCloseRecovers(string path)
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(15, 0, 1))
        {
            Price = 12.00m,
            PreviousClose = 11.00m
        };
        var context = await CreateAsync(UtcAt(Friday, 15, 6), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());
        var position = context.Repository.StockPositions.Single();

        // 1. 周五 15:00:01 收到 12.00 元收盘价并记录证据。
        var closeRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);
        var baselineObservation = await context.Repository.GetLatestPriceObservationAsync(
            context.Repository.Ledger!.Id,
            AssetType.Stock,
            position.Id,
            CancellationToken.None);
        var expectedRevision = baselineObservation!.RevisionOrder;
        var expectedPreviousClose = position.PreviousClose;
        var expectedPreviousCloseDate = position.PreviousCloseDate;
        Assert.Equal(1, closeRun!.Updated);
        Assert.True(context.CloseCache.IsConfirmed(
            position,
            baselineObservation,
            Friday,
            StockCloseConfirmationStage.DayClose,
            context.Dates.UtcNow));

        // 2. 周五手动刷新网络失败：保留 12.00 元但写入 LastQuoteError。
        context.Time.Set(UtcAt(Friday, 15, 10));
        provider.Error = new QuoteUnavailableException("模拟网络失败");
        var failedRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);
        Assert.Equal(1, failedRun!.StockFailed);
        Assert.NotNull(position.LastQuoteError);
        Assert.Equal(12.00m, position.Price);
        Assert.False(context.CloseCache.IsConfirmed(
            position,
            baselineObservation,
            Friday,
            StockCloseConfirmationStage.DayClose,
            context.Dates.UtcNow));

        // 3. 周六收到周五 14:58:00 的 11.80 元延迟快照：不得覆盖收盘价、昨收、观测版本或清除错误。
        context.Time.Set(UtcAt(Saturday, 9, 0));
        provider.Error = null;
        provider.PriceDate = Friday;
        provider.QuoteTime = new TimeOnly(14, 58, 0);
        provider.Price = 11.80m;
        provider.PreviousClose = 10.50m;

        if (path == "automaticBatch")
        {
            var staleRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
            Assert.Equal(1, staleRun!.StockAttempted);
            Assert.Equal(0, staleRun.Updated);
            Assert.False(staleRun.StatusChanged);
        }
        else if (path == "manualBatch")
        {
            var staleRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);
            Assert.Equal(1, staleRun!.StockAttempted);
            Assert.Equal(0, staleRun.Updated);
            Assert.False(staleRun.StatusChanged);
        }
        else
        {
            var staleSingle = await context.Stocks.RefreshQuoteAsync(position.Id, CancellationToken.None);
            Assert.Equal(AssetOperationStatus.Success, staleSingle.Status);
            Assert.False(staleSingle.Result!.Updated);
        }

        var observationAfterStale = await context.Repository.GetLatestPriceObservationAsync(
            context.Repository.Ledger.Id,
            AssetType.Stock,
            position.Id,
            CancellationToken.None);
        Assert.Equal(12.00m, position.Price);
        Assert.Equal(Friday, position.PriceDate);
        Assert.Equal(expectedPreviousClose, position.PreviousClose);
        Assert.Equal(expectedPreviousCloseDate, position.PreviousCloseDate);
        Assert.Equal(expectedRevision, observationAfterStale!.RevisionOrder);
        Assert.NotNull(position.LastQuoteError);
        Assert.False(context.CloseCache.IsConfirmed(
            position,
            observationAfterStale,
            Friday,
            StockCloseConfirmationStage.DayClose,
            context.Dates.UtcNow));

        // 4. 后续拿到 >= 15:00 合法收盘价后正常清除错误并恢复收盘确认。
        context.Time.Set(UtcAt(Saturday, 9, 35));
        provider.PriceDate = Friday;
        provider.QuoteTime = new TimeOnly(15, 0, 1);
        provider.Price = 12.00m;
        provider.PreviousClose = 11.00m;

        if (path == "automaticBatch")
        {
            var recoveredRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
            Assert.Equal(1, recoveredRun!.StockAttempted);
            Assert.Equal(0, recoveredRun.Updated);
            Assert.True(recoveredRun.StatusChanged);
        }
        else if (path == "manualBatch")
        {
            var recoveredRun = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: false);
            Assert.Equal(1, recoveredRun!.StockAttempted);
            Assert.Equal(0, recoveredRun.Updated);
            Assert.True(recoveredRun.StatusChanged);
        }
        else
        {
            var recoveredSingle = await context.Stocks.RefreshQuoteAsync(position.Id, CancellationToken.None);
            Assert.Equal(AssetOperationStatus.Success, recoveredSingle.Status);
            Assert.False(recoveredSingle.Result!.Updated);
        }

        var observationAfterRecovery = await context.Repository.GetLatestPriceObservationAsync(
            context.Repository.Ledger.Id,
            AssetType.Stock,
            position.Id,
            CancellationToken.None);
        Assert.Null(position.LastQuoteError);
        Assert.Equal(12.00m, position.Price);
        Assert.True(context.CloseCache.IsConfirmed(
            position,
            observationAfterRecovery,
            Friday,
            StockCloseConfirmationStage.DayClose,
            context.Dates.UtcNow));

        context.Time.Set(UtcAt(Saturday, 10, 15));
        var stopped = await RefreshAsync(context, QuoteRefreshScope.Stocks, automatic: true);
        Assert.Equal(0, stopped!.StockAttempted);
    }

    [Fact]
    public async Task QuoteRefreshMonitor_IncrementsChangeVersionsAcrossConsecutiveBatches()
    {
        var provider = new CountingStockProvider(Friday, new TimeOnly(10, 0, 0))
        {
            Price = 12.00m,
            PreviousClose = 11.00m
        };
        var context = await CreateAsync(UtcAt(Friday, 10, 0), stockProvider: provider);
        await SaveStockAsync(context, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var changed = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);
        var statusChanged = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Gold,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);

        // 先触发一次业务变化（价格 12 -> 13），再紧跟一次无变化批次。
        provider.Price = 13.00m;
        var secondChanged = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);
        provider.Error = new QuoteUnavailableException("首次失败");
        var failed = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);
        var unchanged = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "manual",
            0,
            TimeSpan.Zero,
            automatic: false,
            CancellationToken.None);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);

        Assert.Equal(1, changed!.BusinessChangeVersion);
        Assert.Equal(0, changed.StatusChangeVersion);
        Assert.Equal(1, statusChanged!.BusinessChangeVersion);
        Assert.Equal(2, secondChanged!.BusinessChangeVersion);
        Assert.Equal(1, failed!.StatusChangeVersion);
        Assert.Equal(2, unchanged!.BusinessChangeVersion);
        Assert.Equal(1, unchanged.StatusChangeVersion);
        Assert.False(unchanged.BusinessChanged);
        Assert.False(unchanged.StatusChanged);
        Assert.Equal(2, status.BusinessChangeVersion);
        Assert.Equal(1, status.StatusChangeVersion);
    }

    [Fact]
    public async Task PrefetchTimeout_RetriesTaskCanceledWithoutCallerCancel_AndStopsWhenCallerCancels()
    {
        var timeoutCalls = 0;
        var timeoutProvider = new DelegateStockProvider((_, _, _) =>
        {
            timeoutCalls++;
            return timeoutCalls == 1
                ? Task.FromException<ExternalStockQuote>(new TaskCanceledException("请求超时"))
                : Task.FromResult(new ExternalStockQuote(
                    StockMarket.Shanghai,
                    "600519",
                    "贵州茅台",
                    12.50m,
                    Friday,
                    12.00m,
                    Thursday(),
                    "tencent",
                    DateTimeOffset.UtcNow,
                    new TimeOnly(10, 0, 0)));
        });
        var timeoutContext = await CreateAsync(UtcAt(Friday, 10, 0), stockProvider: timeoutProvider);
        await SaveStockAsync(timeoutContext, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        var recovered = await timeoutContext.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "automatic",
            retryCount: 1,
            TimeSpan.Zero,
            automatic: true,
            CancellationToken.None);

        Assert.Equal(2, timeoutCalls);
        Assert.Equal(1, recovered!.StockSucceeded);
        Assert.Equal(2, recovered.Items.Single().Attempts);

        using var cancellation = new CancellationTokenSource();
        var cancelCalls = 0;
        var cancelProvider = new DelegateStockProvider((_, _, token) =>
        {
            cancelCalls++;
            cancellation.Cancel();
            return Task.FromException<ExternalStockQuote>(new TaskCanceledException("调用方取消", null, token));
        });
        var cancelContext = await CreateAsync(UtcAt(Friday, 10, 0), stockProvider: cancelProvider);
        await SaveStockAsync(cancelContext, "600519", "贵州茅台", shares: 100m, cost: 1000m, priceDate: Thursday());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelContext.Quotes.RefreshAsync(
            QuoteRefreshScope.Stocks,
            "automatic",
            retryCount: 2,
            TimeSpan.Zero,
            automatic: true,
            cancellation.Token));

        Assert.Equal(1, cancelCalls);
    }

    private static DateOnly Thursday()
    {
        return new DateOnly(2026, 10, 22);
    }

    private static DateTimeOffset UtcAt(DateOnly date, int hour, int minute, int second = 0)
    {
        return new DateTimeOffset(date.ToDateTime(new TimeOnly(hour, minute, second)), TimeSpan.FromHours(8))
            .ToUniversalTime();
    }

    private static async Task<FundPositionDto> CreateFundAsync(
        TestContext context,
        string name,
        string code,
        DateOnly navDate,
        int confirmationDelayDays,
        decimal shares = 100m,
        decimal cost = 1000m,
        string platform = "测试平台")
    {
        var result = await TestFundQuotes.CreatePositionAsync(
            context.Repository,
            context.Dates,
            new CreateFundPositionRequest(
                name,
                code,
                "A",
                platform,
                shares,
                cost,
                12m,
                navDate,
                null,
                Guid.NewGuid(),
                HoldingDate: navDate,
                ConfirmationDelayDays: confirmationDelayDays),
            CancellationToken.None);
        Assert.NotNull(result.Result);
        return result.Result.Position;
    }

    private static Task SaveStockAsync(
        TestContext context,
        string code,
        string name,
        decimal shares,
        decimal cost,
        DateOnly priceDate)
    {
        return context.Stocks.SaveHoldingAsync(
            new SaveStockHoldingRequest(
                StockMarket.Shanghai,
                code,
                name,
                shares,
                cost,
                10m,
                priceDate,
                priceDate,
                null,
                Guid.NewGuid()),
            CancellationToken.None);
    }

    private static Task<QuoteRefreshRunDto?> RefreshAsync(TestContext context, QuoteRefreshScope scope, bool automatic)
    {
        return context.Quotes.RefreshAsync(
            scope,
            automatic ? "automatic" : "manual",
            0,
            TimeSpan.Zero,
            automatic,
            CancellationToken.None);
    }

    private static async Task<TestContext> CreateAsync(
        DateTimeOffset now,
        IFundQuoteProvider? fundProvider = null,
        IStockQuoteProvider? stockProvider = null,
        StockCloseConfirmationCache? closeCache = null,
        TimeSpan? autoIncrement = null)
    {
        var repository = new FakeLedgerRepository();
        var time = new SettableTimeProvider(now, autoIncrement ?? TimeSpan.Zero);
        var dates = new BusinessDateProvider(time);
        await new LedgerService(repository, dates).InitializeAsync(
            new InitializeLedgerRequest(new DateOnly(2026, 7, 1), 10000m),
            CancellationToken.None);
        var effectiveCloseCache = closeCache ?? new StockCloseConfirmationCache();
        var funds = new FundService(repository, dates, fundProvider);
        var gold = new GoldService(repository, dates);
        var stocks = new StockService(repository, dates, stockProvider, closeCache: effectiveCloseCache);
        var quotes = new QuoteRefreshService(
            repository,
            funds,
            gold,
            stocks,
            dates,
            new QuoteRefreshMonitor(),
            Options.Create(new QuoteRefreshOptions { RetryDelaySeconds = 0 }),
            NullLogger<QuoteRefreshService>.Instance,
            fundProvider,
            stockQuoteProvider: stockProvider,
            stockCloseCache: effectiveCloseCache);

        return new TestContext(repository, funds, gold, stocks, dates, time, quotes, effectiveCloseCache);
    }

    private sealed record TestContext(
        FakeLedgerRepository Repository,
        FundService Funds,
        GoldService Gold,
        StockService Stocks,
        BusinessDateProvider Dates,
        SettableTimeProvider Time,
        QuoteRefreshService Quotes,
        StockCloseConfirmationCache CloseCache);

    private sealed class SettableTimeProvider(DateTimeOffset now, TimeSpan autoIncrement = default) : TimeProvider
    {
        private long _ticks = now.UtcTicks;
        private readonly long _incrementTicks = autoIncrement.Ticks;

        public override DateTimeOffset GetUtcNow()
        {
            if (_incrementTicks == 0)
            {
                return new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            }

            var updated = Interlocked.Add(ref _ticks, _incrementTicks);
            return new DateTimeOffset(updated, TimeSpan.Zero);
        }

        public void Set(DateTimeOffset value)
        {
            Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }
    }

    private sealed class CountingFundProvider(Func<string, DateTimeOffset, ExternalFundQuote> quote) : IFundQuoteProvider
    {
        private int _latestCalls;
        private int _forDateCalls;

        public int LatestCalls => Volatile.Read(ref _latestCalls);

        public int ForDateCalls => Volatile.Read(ref _forDateCalls);

        public ConcurrentQueue<string> LatestCodes { get; } = new();

        public ConcurrentQueue<(string Code, DateOnly Date)> ForDateRequests { get; } = new();

        public Task<ExternalFundQuote> GetLatestAsync(string code, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _latestCalls);
            LatestCodes.Enqueue(code);
            return Task.FromResult(quote(code, DateTimeOffset.UtcNow));
        }

        public Task<ExternalFundQuote> GetForDateAsync(string code, DateOnly date, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _forDateCalls);
            ForDateRequests.Enqueue((code, date));
            return Task.FromResult(quote(code, DateTimeOffset.UtcNow));
        }
    }

    private sealed class DelegateStockProvider(
        Func<StockMarket, string, CancellationToken, Task<ExternalStockQuote>> fetch) : IStockQuoteProvider
    {
        public Task<ExternalStockQuote> GetLatestAsync(
            StockMarket market,
            string code,
            CancellationToken cancellationToken)
        {
            return fetch(market, code, cancellationToken);
        }
    }

    private sealed class CountingStockProvider(DateOnly priceDate, TimeOnly? quoteTime) : IStockQuoteProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public DateOnly PriceDate { get; set; } = priceDate;

        public TimeOnly? QuoteTime { get; set; } = quoteTime;

        public decimal Price { get; set; } = 12.00m;

        public decimal? PreviousClose { get; set; } = 11.00m;

        public Exception? Error { get; set; }

        public Task<ExternalStockQuote> GetLatestAsync(StockMarket market, string code, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);

            if (Error is not null)
            {
                return Task.FromException<ExternalStockQuote>(Error);
            }

            return Task.FromResult(new ExternalStockQuote(
                market,
                code,
                code,
                Price,
                PriceDate,
                PreviousClose,
                PriceDate.AddDays(-1),
                "tencent",
                DateTimeOffset.UtcNow,
                QuoteTime));
        }
    }

    private sealed class FailingQuoteSaveRepository(FakeLedgerRepository inner) : ILedgerRepository
    {
        public bool FailNextQuoteSave { get; set; }

        public Task SaveQuoteChangesAsync(CancellationToken cancellationToken)
        {
            if (FailNextQuoteSave)
            {
                FailNextQuoteSave = false;
                throw new IOException("模拟写入失败");
            }

            return ((ILedgerRepository)inner).SaveQuoteChangesAsync(cancellationToken);
        }

        public long CacheVersion => ((ILedgerRepository)inner).CacheVersion;

        public long ValuationCacheVersion => ((ILedgerRepository)inner).ValuationCacheVersion;

        public Task<IReadOnlyList<HistoryAuditDto>> GetHistoryAuditAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetHistoryAuditAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetReplayDataAsync(ledgerId, cancellationToken);

        public Task<LedgerReplayData> GetReplayDataReadOnlyAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetReplayDataReadOnlyAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyList<PriceObservation>> GetSupersededPricesAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetSupersededPricesAsync(ledgerId, cancellationToken);

        public Task<CashFactTail?> GetLatestOtherCashFactAsync(Guid ledgerId, Guid entryId, DateOnly through, CancellationToken cancellationToken) =>
            inner.GetLatestOtherCashFactAsync(ledgerId, entryId, through, cancellationToken);

        public Task AddPriceObservationAsync(PriceObservation price, CancellationToken cancellationToken) =>
            inner.AddPriceObservationAsync(price, cancellationToken);

        public Task<PriceObservation?> GetLatestPriceObservationAsync(Guid ledgerId, AssetType assetType, Guid? positionId, CancellationToken cancellationToken) =>
            inner.GetLatestPriceObservationAsync(ledgerId, assetType, positionId, cancellationToken);

        public void DiscardChanges() => inner.DiscardChanges();

        public Task<MutationReceipt?> FindMutationReceiptAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken) =>
            inner.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);

        public Task AddMutationReceiptAsync(MutationReceipt receipt, CancellationToken cancellationToken) =>
            inner.AddMutationReceiptAsync(receipt, cancellationToken);

        public Task<EntryTotals> GetEntryTotalsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            inner.GetEntryTotalsAsync(ledgerId, from, to, cancellationToken);

        public Task<EntryPage> GetEntryPageAsync(Guid ledgerId, DateOnly from, DateOnly to, LedgerEntryKind? kind, string? category, string? search, int page, int pageSize, string? sort = null, CancellationToken cancellationToken = default, int? knownTotalCount = null) =>
            inner.GetEntryPageAsync(ledgerId, from, to, kind, category, search, page, pageSize, sort, cancellationToken, knownTotalCount);

        public Task<IReadOnlyList<EntryStatsRow>> GetEntryStatsRowsAsync(Guid ledgerId, DateOnly from, DateOnly to, DateOnly? previousFrom, DateOnly? previousTo, CancellationToken cancellationToken) =>
            inner.GetEntryStatsRowsAsync(ledgerId, from, to, previousFrom, previousTo, cancellationToken);

        public Task<IReadOnlyList<AssetTransaction>> GetAllAssetTransactionsAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetAllAssetTransactionsAsync(ledgerId, cancellationToken);

        public Task<bool> ExistsAsync(CancellationToken cancellationToken) => inner.ExistsAsync(cancellationToken);

        public Task<Ledger?> GetAsync(CancellationToken cancellationToken) => inner.GetAsync(cancellationToken);

        public Task<CashReadSnapshot?> GetCashReadSnapshotAsync(DateOnly from, DateOnly through, CancellationToken cancellationToken) =>
            inner.GetCashReadSnapshotAsync(from, through, cancellationToken);

        public Task<ProvidentReadSnapshot?> GetProvidentReadSnapshotAsync(DateOnly through, CancellationToken cancellationToken) =>
            inner.GetProvidentReadSnapshotAsync(through, cancellationToken);

        public Task<Ledger?> GetForUpdateAsync(CancellationToken cancellationToken) => inner.GetForUpdateAsync(cancellationToken);

        public Task AddAsync(Ledger ledger, CashAccount cashAccount, CancellationToken cancellationToken) =>
            inner.AddAsync(ledger, cashAccount, cancellationToken);

        public Task<LedgerEntry?> GetEntryAsync(Guid entryId, CancellationToken cancellationToken) =>
            inner.GetEntryAsync(entryId, cancellationToken);

        public Task<LedgerEntry?> FindEntryByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken) =>
            inner.FindEntryByRequestIdAsync(ledgerId, requestId, cancellationToken);

        public Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            inner.GetEntriesAsync(ledgerId, from, to, cancellationToken);

        public Task AddEntryAsync(LedgerEntry entry, CancellationToken cancellationToken) =>
            inner.AddEntryAsync(entry, cancellationToken);

        public Task<IReadOnlyList<EntryCategory>> GetCategoriesAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetCategoriesAsync(ledgerId, cancellationToken);

        public Task<IReadOnlyDictionary<(LedgerEntryKind Kind, string Category), int>> GetCategoryEntryCountsAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetCategoryEntryCountsAsync(ledgerId, cancellationToken);

        public Task<int> CountCategoryEntriesAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken) =>
            inner.CountCategoryEntriesAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryAsync(Guid ledgerId, LedgerEntryKind kind, string name, CancellationToken cancellationToken) =>
            inner.GetCategoryAsync(ledgerId, kind, name, cancellationToken);

        public Task<EntryCategory?> GetCategoryForUpdateAsync(Guid ledgerId, Guid categoryId, CancellationToken cancellationToken) =>
            inner.GetCategoryForUpdateAsync(ledgerId, categoryId, cancellationToken);

        public Task<EntryCategory?> GetCategoryBySystemKeyAsync(Guid ledgerId, LedgerEntryKind kind, string systemKey, CancellationToken cancellationToken) =>
            inner.GetCategoryBySystemKeyAsync(ledgerId, kind, systemKey, cancellationToken);

        public Task AddCategoryAsync(EntryCategory category, CancellationToken cancellationToken) =>
            inner.AddCategoryAsync(category, cancellationToken);

        public Task AddCategoriesAsync(IReadOnlyList<EntryCategory> categories, CancellationToken cancellationToken) =>
            inner.AddCategoriesAsync(categories, cancellationToken);

        public void RemoveCategory(EntryCategory category) => inner.RemoveCategory(category);

        public Task SaveCategoryRenameAsync(Guid ledgerId, LedgerEntryKind kind, string oldName, string newName, CancellationToken cancellationToken) =>
            inner.SaveCategoryRenameAsync(ledgerId, kind, oldName, newName, cancellationToken);

        public Task<IReadOnlyList<CashAdjustment>> GetCashAdjustmentsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            inner.GetCashAdjustmentsAsync(ledgerId, from, to, cancellationToken);

        public Task AddCashAdjustmentAsync(CashAdjustment adjustment, CancellationToken cancellationToken) =>
            inner.AddCashAdjustmentAsync(adjustment, cancellationToken);

        public Task<ProvidentFundAccount?> GetProvidentFundAccountAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetProvidentFundAccountAsync(ledgerId, cancellationToken);

        public Task<ProvidentFundAccount?> GetProvidentFundAccountForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetProvidentFundAccountForUpdateAsync(ledgerId, cancellationToken);

        public Task AddProvidentFundAccountAsync(ProvidentFundAccount account, CancellationToken cancellationToken) =>
            inner.AddProvidentFundAccountAsync(account, cancellationToken);

        public Task<GoldHolding?> GetGoldHoldingAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetGoldHoldingAsync(ledgerId, cancellationToken);

        public Task<GoldHolding?> GetGoldHoldingForUpdateAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetGoldHoldingForUpdateAsync(ledgerId, cancellationToken);

        public Task AddGoldHoldingAsync(GoldHolding holding, CancellationToken cancellationToken) =>
            inner.AddGoldHoldingAsync(holding, cancellationToken);

        public Task<IReadOnlyList<StockPosition>> GetStockPositionsAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetStockPositionsAsync(ledgerId, cancellationToken);

        public Task<StockPosition?> GetStockPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken) =>
            inner.GetStockPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task<StockPosition?> FindStockPositionForUpdateAsync(Guid ledgerId, StockMarket market, string code, CancellationToken cancellationToken) =>
            inner.FindStockPositionForUpdateAsync(ledgerId, market, code, cancellationToken);

        public Task AddStockPositionAsync(StockPosition position, CancellationToken cancellationToken) =>
            inner.AddStockPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<FundGroup>> GetFundGroupsAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetFundGroupsAsync(ledgerId, cancellationToken);

        public Task<FundGroup?> GetFundGroupForUpdateAsync(Guid ledgerId, Guid groupId, CancellationToken cancellationToken) =>
            inner.GetFundGroupForUpdateAsync(ledgerId, groupId, cancellationToken);

        public Task AddFundGroupAsync(FundGroup group, CancellationToken cancellationToken) =>
            inner.AddFundGroupAsync(group, cancellationToken);

        public void RemoveFundGroup(FundGroup group) => inner.RemoveFundGroup(group);

        public Task<IReadOnlyList<FundPosition>> GetFundPositionsAsync(Guid ledgerId, CancellationToken cancellationToken) =>
            inner.GetFundPositionsAsync(ledgerId, cancellationToken);

        public Task<FundPosition?> GetFundPositionForUpdateAsync(Guid ledgerId, Guid positionId, CancellationToken cancellationToken) =>
            inner.GetFundPositionForUpdateAsync(ledgerId, positionId, cancellationToken);

        public Task AddFundPositionAsync(FundPosition position, CancellationToken cancellationToken) =>
            inner.AddFundPositionAsync(position, cancellationToken);

        public Task<IReadOnlyList<AssetTransaction>> GetAssetTransactionsAsync(Guid ledgerId, AssetType assetType, DateOnly? from, DateOnly? to, int take, CancellationToken cancellationToken) =>
            inner.GetAssetTransactionsAsync(ledgerId, assetType, from, to, take, cancellationToken);

        public Task<IReadOnlyList<AssetTransaction>> GetAssetCashTransactionsAsync(Guid ledgerId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            inner.GetAssetCashTransactionsAsync(ledgerId, from, to, cancellationToken);

        public Task AddAssetTransactionAsync(AssetTransaction transaction, CancellationToken cancellationToken) =>
            inner.AddAssetTransactionAsync(transaction, cancellationToken);

        public Task<AssetTransaction?> GetAssetTransactionForUpdateAsync(Guid ledgerId, Guid transactionId, CancellationToken cancellationToken) =>
            inner.GetAssetTransactionForUpdateAsync(ledgerId, transactionId, cancellationToken);

        public Task<AssetTransaction?> FindAssetTransactionByRequestIdAsync(Guid ledgerId, Guid requestId, CancellationToken cancellationToken) =>
            inner.FindAssetTransactionByRequestIdAsync(ledgerId, requestId, cancellationToken);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => inner.SaveChangesAsync(cancellationToken);
    }
}
