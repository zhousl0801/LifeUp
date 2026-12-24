using System.Data.Common;
using System.Diagnostics;
using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Quotes;
using LifeUp.Application.Stocks;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using LifeUp.Tests.Quotes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace LifeUp.Tests.Persistence;

public sealed class ReplayPerformancePostgresTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 2, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task ColdReplayOverlapsIndependentReads()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await using var setup = database.CreateContext();
        var writer = new LedgerRepository(setup);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today.AddDays(-7), 1000m), default);
        var positionId = await SeedFundAsync(writer, dates, "000001");
        var ledger = await writer.GetAsync(default);
        var superseded = PriceObservation.Create(ledger!.Id, AssetType.Fund, positionId, null, 99m, dates.Today, Now, 1000);
        superseded.Supersede();
        await writer.AddPriceObservationAsync(superseded, default);
        await writer.SaveChangesAsync(default);
        var sequentialCommands = new CommandCounter(delayReads: true);
        await using var sequentialContext = database.CreateContext(sequentialCommands);
        await sequentialContext.Database.OpenConnectionAsync();
        var stopwatch = Stopwatch.StartNew();
        var sequential = await new LedgerRepository(sequentialContext).GetReplayDataReadOnlyAsync(ledger.Id, default);
        var sequentialElapsed = stopwatch.ElapsedMilliseconds;

        var commands = new CommandCounter(delayReads: true);
        await using var context = database.CreateContext(commands);
        var repository = new LedgerRepository(context);
        stopwatch.Restart();
        var data = await repository.GetReplayDataReadOnlyAsync(ledger.Id, default);
        var parallelElapsed = stopwatch.ElapsedMilliseconds;

        Assert.Equal(1000m, data.Ledger.CashAccount.Balance);
        Assert.Equal(sequential.Prices.Select(price => price.Id).Order(), data.Prices.Select(price => price.Id).Order());
        Assert.Equal(1, sequentialCommands.MaximumConcurrent);
        output.WriteLine($"Cold replay with 25 ms command delay: sequential {sequentialElapsed} ms, parallel {parallelElapsed} ms. "
            + $"{commands.Total} commands, peak overlap {commands.MaximumConcurrent}.");
        Assert.True(
            commands.MaximumConcurrent is >= 2 and <= 3,
            $"Cold replay used {commands.Total} commands with peak overlap {commands.MaximumConcurrent}.");
        Assert.DoesNotContain(data.Prices, price => price.IsSuperseded);

        var fullData = await writer.GetReplayDataAsync(ledger.Id, default);
        var calculator = new LedgerReplayCalculator();
        var expected = calculator.Calculate(fullData, BusinessFact.From(fullData), dates.Today);
        var actual = calculator.Calculate(data, BusinessFact.From(data), dates.Today);
        Assert.Equal(expected.CashBalance, actual.CashBalance);
        Assert.Equal(expected.Funds.ToArray(), actual.Funds.ToArray());
        Assert.Equal(expected.KnownTotalAssets, actual.KnownTotalAssets);
        var history = await new HistoryService(repository, dates).GetAsync(dates.Today, default);
        Assert.Contains(history!.Prices, item => item.Id == superseded.Id && item.IsSuperseded);
    }

    [PostgresFact]
    public async Task TailEntryMutationsMatchReplayWithBoundedCommandCount()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await using var setup = database.CreateContext();
        var writer = new LedgerRepository(setup);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today.AddDays(-1), 1000m), default);
        var commands = new CommandCounter();
        await using var context = database.CreateContext(commands);
        var service = new LedgerEntryService(new LedgerRepository(context), dates);

        var created = await service.CreateAsync(new(LedgerEntryKind.Income, "工资", 150m, dates.Today, null, Guid.NewGuid()), default);
        var createCommands = commands.Total;
        Assert.Equal(EntryOperationStatus.Created, created.Status);
        await AssertMatchesReplayAsync(created, 1150m);

        var id = created.Result!.Entry.Id;
        var updated = await service.UpdateAsync(id, new(LedgerEntryKind.Income, "工资", 200m, dates.Today, null, Guid.NewGuid()), default);
        var updateCommands = commands.Total - createCommands;
        Assert.Equal(EntryOperationStatus.Success, updated.Status);
        await AssertMatchesReplayAsync(updated, 1200m);

        var reversed = await service.ReverseAsync(id, new(null, Guid.NewGuid()), default);
        var reverseCommands = commands.Total - createCommands - updateCommands;
        Assert.Equal(EntryOperationStatus.Success, reversed.Status);
        await AssertMatchesReplayAsync(reversed, 1000m);
        output.WriteLine($"Entry SQL commands create/update/reverse: {createCommands}/{updateCommands}/{reverseCommands}.");
        Assert.True(createCommands <= 7 && updateCommands <= 8 && reverseCommands <= 7,
            $"Commands create/update/reverse: {createCommands}/{updateCommands}/{reverseCommands}");

        async Task AssertMatchesReplayAsync(EntryOperationResult mutation, decimal expectedBalance)
        {
            await using var verification = database.CreateContext();
            var repository = new LedgerRepository(verification);
            var ledger = await repository.GetAsync(default);
            var data = await repository.GetReplayDataAsync(ledger!.Id, default);
            var replay = new LedgerReplayCalculator().Calculate(data, BusinessFact.From(data), dates.Today, currentDate: dates.Today);
            Assert.Equal(expectedBalance, mutation.Result!.CashBalance);
            Assert.Equal(replay.CashBalance, ledger.CashAccount.Balance);
            Assert.Equal(replay.CashBalanceDate, ledger.CashAccount.AsOfDate);
        }
    }

    [PostgresFact]
    public async Task EditingIncomeBeforeLaterExpenseStillValidatesIntermediateCashBalance()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await using var context = database.CreateContext();
        var repository = new LedgerRepository(context);
        await new LedgerService(repository, dates).InitializeAsync(new(dates.Today.AddDays(-7), 0m), default);
        var entries = new LedgerEntryService(repository, dates);
        var income = await entries.CreateAsync(
            new(LedgerEntryKind.Income, "工资", 100m, dates.Today, null, Guid.NewGuid()), default);
        var expense = await entries.CreateAsync(
            new(LedgerEntryKind.Expense, "餐饮", 100m, dates.Today, null, Guid.NewGuid()), default);
        var laterIncome = await entries.CreateAsync(
            new(LedgerEntryKind.Income, "工资", 100m, dates.Today, null, Guid.NewGuid()), default);
        Assert.Equal(EntryOperationStatus.Created, income.Status);
        Assert.Equal(EntryOperationStatus.Created, expense.Status);
        Assert.Equal(EntryOperationStatus.Created, laterIncome.Status);

        var edit = await entries.UpdateAsync(income.Result!.Entry.Id,
            new(LedgerEntryKind.Income, "工资", 50m, dates.Today, null, Guid.NewGuid()), default);

        Assert.Equal(EntryOperationStatus.Invalid, edit.Status);
        Assert.Contains(edit.Errors, error => error.Contains("现金余额不足", StringComparison.Ordinal));
        var ledger = await repository.GetAsync(default);
        Assert.Equal(100m, ledger!.CashAccount.Balance);
    }

    [PostgresFact]
    public async Task FundBatchUsesOneTrackedReplayLoadAndCommit()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await using var setup = database.CreateContext();
        var writer = new LedgerRepository(setup);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today.AddMonths(-1), 1000m), default);
        var first = await SeedFundAsync(writer, dates, "000001");
        var second = await SeedFundAsync(writer, dates, "000002");
        var commands = new CommandCounter();

        foreach (var position in new[] { first, second })
        {
            await using var individual = database.CreateContext(commands);
            await TestFundQuotes.RefreshAsync(new LedgerRepository(individual), dates, position, 2m, dates.Today);
        }

        var individualCommands = commands.Total;
        Assert.Equal(2, commands.ReplayEntryReads);
        var cache = new ReplayDataCache();
        var saves = new SaveCounter();
        var provider = new TestFundQuotes(3m, dates.Today, Now);
        await using var context = database.CreateContext(commands, saves);
        var repository = new LedgerRepository(context, cache);
        var service = new QuoteRefreshService(repository, new FundService(repository, dates, provider),
            new GoldService(repository, dates), new StockService(repository, dates), dates,
            new QuoteRefreshMonitor(), Options.Create(new QuoteRefreshOptions()),
            NullLogger<QuoteRefreshService>.Instance, fundQuoteProvider: provider);

        var run = await service.RefreshAsync(QuoteRefreshScope.Funds, "manual", 0, TimeSpan.Zero, default);

        output.WriteLine($"Two changed funds: {individualCommands} individual SQL commands, {commands.Total - individualCommands} batch commands.");
        Assert.Equal(2, run!.Updated);
        Assert.Equal(1, saves.Saves);
        Assert.Equal(1, cache.Version);
        Assert.Equal(3, commands.ReplayEntryReads);
        Assert.True(commands.Total - individualCommands < individualCommands);
        await using var verification = database.CreateContext();
        var saved = await verification.FundPositions.AsNoTracking().ToListAsync();
        Assert.All(saved, position => Assert.Equal(3m, position.NetValue));
        Assert.Equal(2, await verification.PriceObservations.CountAsync(price => price.Price == 3m));
    }

    [PostgresFact]
    public async Task StockBatchConflictRetriesIndividuallyWithoutRefetchingOrDuplicatingQuotes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        var token = CancellationToken.None;
        await using var setup = database.CreateContext();
        var writer = new LedgerRepository(setup);
        await new LedgerService(writer, dates).InitializeAsync(new(dates.Today, 10000m), token);
        var stocks = new StockService(writer, dates);
        foreach (var code in new[] { "600000", "600519" })
        {
            var bought = await stocks.BuyAsync(
                new(StockMarket.Shanghai, code, code, 100m, 10m, 0m, dates.Today, null, Guid.NewGuid()), token);
            Assert.Equal(AssetOperationStatus.Created, bought.Status);
        }

        var saves = new SaveCounter(failFirstSave: true);
        var provider = new StockQuotes(dates.Today);
        await using var context = database.CreateContext(saves);
        var refreshed = await new StockService(new LedgerRepository(context), dates, provider).RefreshAllAsync(token);

        Assert.NotNull(refreshed.Result);
        Assert.Equal(2, refreshed.Result.Updated);
        Assert.Empty(refreshed.Result.Errors);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(3, saves.Saves);
        await using var verification = database.CreateContext();
        var stored = await verification.StockPositions.AsNoTracking().ToListAsync(token);
        Assert.All(stored, position => Assert.Equal(12m, position.Price));
        Assert.Equal(2, await verification.AssetTransactions.CountAsync(item => item.Kind == AssetTransactionKind.StockQuote, token));
        Assert.Equal(2, await verification.PriceObservations.CountAsync(item => item.Price == 12m, token));
    }

    private sealed class StockQuotes(DateOnly today) : IStockQuoteProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<ExternalStockQuote> GetLatestAsync(StockMarket market, string code, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new ExternalStockQuote(market, code, code, 12m, today, 11m, today.AddDays(-1), "test", Now));
        }
    }

    [PostgresFact]
    public async Task BackdatedEntryReplayDoesNotUpdateUnchangedFundProjection()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await using var setup = database.CreateContext();
        var repository = new LedgerRepository(setup);
        var start = dates.Today.AddDays(-7);
        await new LedgerService(repository, dates).InitializeAsync(new(start, 1000m), default);
        var positionId = await SeedFundAsync(repository, dates, "000001");
        var before = await setup.FundPositions.AsNoTracking().SingleAsync(position => position.Id == positionId);
        var commands = new CommandCounter();
        await using var context = database.CreateContext(commands);
        var entries = new LedgerEntryService(new LedgerRepository(context), dates);

        var result = await entries.CreateAsync(new(LedgerEntryKind.Income, "工资", 500m, start.AddDays(-1), null, Guid.NewGuid()), default);

        Assert.Equal(EntryOperationStatus.Created, result.Status);
        Assert.Equal(1500m, result.Result!.CashBalance);
        Assert.Equal(1, commands.ReplayEntryReads);
        Assert.Equal(0, commands.FundUpdates);
        var after = await setup.FundPositions.AsNoTracking().SingleAsync(position => position.Id == positionId);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.Version, after.Version);
    }

    private static async Task<Guid> SeedFundAsync(LedgerRepository repository, BusinessDateProvider dates, string code)
    {
        var date = dates.Today.AddDays(-2);
        var result = await TestFundQuotes.CreatePositionAsync(repository, dates,
            new CreateFundPositionRequest(code, code, "A", "测试", 100m, 100m, 1m, date, null,
                Guid.NewGuid(), HoldingDate: date), default);
        Assert.Equal(AssetOperationStatus.Created, result.Status);
        return result.Result!.Position.Id;
    }

    private sealed class SaveCounter(bool failFirstSave = false) : SaveChangesInterceptor
    {
        public int Saves { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Saves++;
            if (failFirstSave && Saves == 1)
            {
                throw new DbUpdateConcurrencyException("Simulated concurrent stock update.");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class CommandCounter(bool delayReads = false) : DbCommandInterceptor
    {
        private int _active;

        public int Total { get; private set; }

        public int MaximumConcurrent { get; private set; }

        public int ReplayEntryReads { get; private set; }

        public int FundUpdates { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            lock (this)
            {
                Total++;
                if (command.CommandText.Contains("FROM ledger_entries AS", StringComparison.Ordinal)
                    && !command.CommandText.Contains("EXISTS", StringComparison.Ordinal)
                    && !command.CommandText.Contains("LIMIT", StringComparison.Ordinal))
                {
                    ReplayEntryReads++;
                }

                if (command.CommandText.Contains("UPDATE fund_positions", StringComparison.Ordinal))
                {
                    FundUpdates++;
                }

                MaximumConcurrent = Math.Max(MaximumConcurrent, ++_active);
            }

            try
            {
                if (delayReads)
                {
                    await Task.Delay(25, cancellationToken);
                }

                return result;
            }
            finally
            {
                lock (this)
                {
                    _active--;
                }
            }
        }
    }
}
