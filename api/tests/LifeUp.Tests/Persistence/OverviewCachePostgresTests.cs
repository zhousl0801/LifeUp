using System.Data.Common;
using LifeUp.Application.Assets;
using LifeUp.Application.Capital;
using LifeUp.Application.Cash;
using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Application.Provident;
using LifeUp.Application.Quotes;
using LifeUp.Application.Stocks;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;
using LifeUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeUp.Tests.Persistence;

public sealed class OverviewCachePostgresTests
{
    [PostgresFact]
    public async Task OverviewReadsAcrossRequestsUseWarmCacheAndRefreshAfterMidnightOrWrite()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 10, 21, 15, 59, 0, TimeSpan.Zero));
        var dates = new BusinessDateProvider(clock);
        var replayCache = new ReplayDataCache(clock);
        var derivedCache = new DerivedReadCache(clock);
        var today = dates.Today;
        var cancellationToken = CancellationToken.None;
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext, replayCache);
        await new LedgerService(writer, dates).InitializeAsync(new(today.AddMonths(-1), 1000m), cancellationToken);

        var commands = new ReadCommandCounter();
        await using var firstContext = database.CreateContext(commands);
        var reader = new LedgerRepository(firstContext, replayCache);
        var ledger = new LedgerService(reader, dates, derivedCache);
        var trend = new TrendService(reader, dates, derivedCache);
        var change = new MonthChangeService(reader, dates, derivedCache);
        var capital = new CapitalGoalService(
            reader, ledger, trend, change, new CapitalDefaultResolver(reader, dates),
            new CapitalProjectionCalculator(), dates, derivedCache);

        // Capital composes overview, trend and month change. The cold path only reads the ledger once.
        Assert.NotNull(await capital.GetAsync(cancellationToken));
        Assert.Equal(1, commands.LedgerReads);

        await ReadOverviewsAsync(firstContext);
        var coldReads = commands.TotalReads;

        await using var secondContext = database.CreateContext(commands);
        await ReadOverviewsAsync(secondContext);
        Assert.Equal(coldReads, commands.TotalReads);

        clock.UtcNow = clock.UtcNow.AddMinutes(2);
        var nextDay = await change.GetAsync(ChangeScope.Day, cancellationToken);
        Assert.NotNull(nextDay);
        Assert.Equal(today.AddDays(1), nextDay.To);
        Assert.Equal(coldReads, commands.TotalReads);

        var income = await new LedgerEntryService(writer, dates).CreateAsync(
            new(LedgerEntryKind.Income, "工资", 150m, dates.Today, null, Guid.NewGuid()),
            cancellationToken);
        Assert.NotNull(income.Result);
        var updated = await ledger.GetOverviewAsync(cancellationToken);
        Assert.NotNull(updated);
        Assert.Equal(1150m, updated.TotalAssets);

        async Task ReadOverviewsAsync(AppDbContext context)
        {
            var repository = new LedgerRepository(context, replayCache);
            var ledgerService = new LedgerService(repository, dates, derivedCache);
            var trendService = new TrendService(repository, dates, derivedCache);
            var changeService = new MonthChangeService(repository, dates, derivedCache);
            var capitalService = new CapitalGoalService(
                repository, ledgerService, trendService, changeService, new CapitalDefaultResolver(repository, dates),
                new CapitalProjectionCalculator(), dates, derivedCache);
            Assert.NotNull(await ledgerService.GetOverviewAsync(cancellationToken));
            Assert.NotNull(await trendService.GetAsync(TrendRange.All, cancellationToken));
            Assert.NotNull(await changeService.GetAsync(ChangeScope.Month, cancellationToken));
            Assert.NotNull(await changeService.GetAsync(ChangeScope.Day, cancellationToken));
            Assert.NotNull(await capitalService.GetAsync(cancellationToken));
            Assert.NotNull(await new FundService(repository, dates, null, derivedCache).GetOverviewAsync(cancellationToken));
            Assert.NotNull(await new FundReturnService(repository, dates, derivedCache)
                .GetAsync(TrendRange.All, null, null, false, cancellationToken));
            Assert.NotNull(await new StockService(repository, dates, null, derivedCache).GetOverviewAsync(cancellationToken));
            Assert.NotNull(await new GoldService(repository, dates, null, derivedCache).GetOverviewAsync(cancellationToken));
            Assert.NotNull(await new CashService(repository, dates, new PlanRepository(context, replayCache), derivedCache)
                .GetOverviewAsync(cancellationToken));
            Assert.NotNull(await new ProvidentFundService(repository, dates, derivedCache).GetOverviewAsync(cancellationToken));
        }
    }

    [PostgresFact]
    public async Task CashOverviewRefreshesUpcomingSipAfterPlanSave()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero));
        var dates = new BusinessDateProvider(clock);
        var replayCache = new ReplayDataCache(clock);
        var derivedCache = new DerivedReadCache(clock);
        var cancellationToken = CancellationToken.None;
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext, replayCache);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today, 1000m), cancellationToken);
        var ledger = await writer.GetAsync(cancellationToken);
        Assert.NotNull(ledger);

        await using var readContext = database.CreateContext();
        var service = new CashService(
            new LedgerRepository(readContext, replayCache), dates, new PlanRepository(readContext, replayCache), derivedCache);
        var before = await service.GetOverviewAsync(cancellationToken);
        Assert.NotNull(before);
        Assert.Null(before.UpcomingSip);

        var plans = new PlanRepository(writeContext, replayCache);
        var plan = AutoPlan.Create(
            ledger.Id, AutoPlanType.FundSip, "月定投", 200m, AutoPlanCycle.Monthly, 21, null,
            new TimeOnly(9, 0), dates.Today, Guid.NewGuid(), clock.UtcNow);
        var occurrence = PlanOccurrence.Create(plan, "2026-10", dates.Today, plan.Time, clock.UtcNow);
        occurrence.Wait("待人工处理", clock.UtcNow);
        await plans.AddPlanAsync(plan, cancellationToken);
        await plans.AddOccurrenceAsync(occurrence, cancellationToken);
        await plans.SaveChangesAsync(cancellationToken);

        var after = await service.GetOverviewAsync(cancellationToken);
        Assert.NotNull(after?.UpcomingSip);
        Assert.Equal(1, after.UpcomingSip.ManualActionCount);
        Assert.Equal(200m, after.UpcomingSip.ManualActionAmount);
    }

    [PostgresFact]
    public async Task PlanAndQuoteCachesFollowWritesAndTimeBoundaries()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 10, 21, 0, 59, 0, TimeSpan.Zero));
        var dates = new BusinessDateProvider(clock);
        var replayCache = new ReplayDataCache(clock);
        var derivedCache = new DerivedReadCache(clock);
        var token = CancellationToken.None;
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext, replayCache);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today, 1000m), token);
        var ledger = Assert.IsType<Ledger>(await writer.GetAsync(token));
        var planWriter = new PlanRepository(writeContext, replayCache);
        var plan = AutoPlan.Create(
            ledger.Id, AutoPlanType.SalaryIncome, "工资到账", 200m, AutoPlanCycle.Monthly, 21, null,
            new TimeOnly(9, 0), dates.Today, null, dates.UtcNow);
        var occurrence = PlanOccurrence.Create(plan, "2026-10", dates.Today, plan.Time, dates.UtcNow);
        await planWriter.AddPlanAsync(plan, token);
        await planWriter.AddOccurrenceAsync(occurrence, token);
        await planWriter.SaveChangesAsync(token);

        var commands = new ReadCommandCounter();
        await using var readContext = database.CreateContext(commands);
        var reader = new LedgerRepository(readContext, replayCache);
        var planReader = new PlanService(reader, new PlanRepository(readContext, replayCache), dates, derivedCache);
        var monitor = new QuoteRefreshMonitor();
        var quoteReader = new QuoteRefreshService(
            reader, new FundService(reader, dates), new GoldService(reader, dates), new StockService(reader, dates),
            dates, monitor, Options.Create(new QuoteRefreshOptions()), NullLogger<QuoteRefreshService>.Instance, cache: derivedCache);

        var firstPlan = await planReader.GetOverviewAsync(token);
        Assert.Equal(dates.Today, firstPlan?.NextDueDate);
        Assert.Single(firstPlan!.PendingOccurrences);
        Assert.Equal("notRecorded", Assert.Single((await quoteReader.GetStatusAsync(token)).Items).Status);

        var warmReads = commands.TotalReads;
        clock.UtcNow = clock.UtcNow.AddMinutes(2);
        monitor.SetSchedule(true, 60, clock.UtcNow.AddMinutes(1));
        var afterDueTime = await planReader.GetOverviewAsync(token);
        Assert.Equal(dates.Today.AddMonths(1), afterDueTime?.NextDueDate);
        Assert.True((await quoteReader.GetStatusAsync(token)).SchedulerEnabled);
        Assert.Equal(warmReads, commands.TotalReads);

        occurrence.Skip(dates.UtcNow);
        await planWriter.SaveChangesAsync(token);
        Assert.Empty((await planReader.GetOverviewAsync(token))!.PendingOccurrences);

        var gold = new GoldService(writer, dates, new UnavailableGoldQuotes());
        var updated = await gold.UpdateQuoteAsync(new(900m, dates.Today, Guid.NewGuid()), token);
        Assert.Equal(AssetOperationStatus.Success, updated.Status);
        Assert.Equal("fresh", Assert.Single((await quoteReader.GetStatusAsync(token)).Items).Status);

        clock.UtcNow = clock.UtcNow.AddDays(8);
        Assert.Equal("stale", Assert.Single((await quoteReader.GetStatusAsync(token)).Items).Status);

        var failed = await gold.RefreshQuoteAsync(token);
        Assert.Equal(AssetOperationStatus.Unavailable, failed.Status);
        Assert.Equal("failed", Assert.Single((await quoteReader.GetStatusAsync(token)).Items).Status);
    }

    [PostgresFact]
    public async Task QuoteSyncWithoutPriceChangeKeepsHomeReadsWarmButExposesFailures()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 10, 21, 0, 59, 0, TimeSpan.Zero));
        var dates = new BusinessDateProvider(clock);
        var replayCache = new ReplayDataCache(clock);
        var derivedCache = new DerivedReadCache(clock);
        var token = CancellationToken.None;
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext, replayCache);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today.AddMonths(-1), 1000m), token);
        var gold = new GoldService(writer, dates, new FixedGoldQuotes(dates));
        Assert.True((await gold.RefreshQuoteAsync(token)).Result!.Updated);

        var commands = new ReadCommandCounter();
        await using var readContext = database.CreateContext(commands);
        var reader = new LedgerRepository(readContext, replayCache);
        var ledger = new LedgerService(reader, dates, derivedCache);
        var trend = new TrendService(reader, dates, derivedCache);
        var change = new MonthChangeService(reader, dates, derivedCache);
        var goldReader = new GoldService(reader, dates, null, derivedCache);
        await ReadHomeAsync();
        Assert.Null((await goldReader.GetOverviewAsync(token))!.LastQuoteError);
        var coldReads = commands.TotalReads;

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        Assert.False((await gold.RefreshQuoteAsync(token)).Result!.Updated);
        await ReadHomeAsync();
        Assert.Equal(coldReads, commands.TotalReads);

        var unavailable = new GoldService(writer, dates, new UnavailableGoldQuotes());
        Assert.Equal(AssetOperationStatus.Unavailable, (await unavailable.RefreshQuoteAsync(token)).Status);
        await ReadHomeAsync();
        Assert.Equal(coldReads, commands.TotalReads);
        Assert.Equal("金价暂不可用", (await goldReader.GetOverviewAsync(token))!.LastQuoteError);

        var beforePriceChange = commands.TotalReads;
        var repriced = new GoldService(writer, dates, new FixedGoldQuotes(dates, 950m));
        Assert.True((await repriced.RefreshQuoteAsync(token)).Result!.Updated);
        await ReadHomeAsync();
        Assert.True(commands.TotalReads > beforePriceChange);

        async Task ReadHomeAsync()
        {
            Assert.NotNull(await ledger.GetOverviewAsync(token));
            Assert.NotNull(await trend.GetAsync(TrendRange.Week, token));
            Assert.NotNull(await change.GetAsync(ChangeScope.Day, token));
            Assert.NotNull(await change.GetAsync(ChangeScope.Month, token));
        }
    }

    private sealed class FixedGoldQuotes(BusinessDateProvider dates, decimal price = 900m) : IGoldQuoteProvider
    {
        public Task<ExternalGoldQuote> GetLatestAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(new ExternalGoldQuote(price, dates.Today, "test", dates.UtcNow));
        }
    }

    private sealed class UnavailableGoldQuotes : IGoldQuoteProvider
    {
        public Task<ExternalGoldQuote> GetLatestAsync(CancellationToken cancellationToken)
        {
            throw new QuoteUnavailableException("金价暂不可用");
        }
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class ReadCommandCounter : DbCommandInterceptor
    {
        public int TotalReads { get; private set; }

        public int LedgerReads { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            TotalReads++;
            if (command.CommandText.Contains("FROM ledgers AS", StringComparison.Ordinal))
            {
                LedgerReads++;
            }

            return ValueTask.FromResult(result);
        }
    }
}
