using System.Data;
using System.Data.Common;
using LifeUp.Application.Funds;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Application.Provident;
using LifeUp.Domain.Plans;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Persistence;

public sealed class ProvidentSnapshotPostgresTests
{
    [PostgresFact]
    public async Task GetOverview_WhenAutomaticDepositCommitsBetweenAccountAndFacts_ReadsOneSnapshot()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext);
        var planRepository = new PlanRepository(writeContext);
        var now = new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);
        var dates = new BusinessDateProvider(new FixedTimeProvider(now));
        var token = CancellationToken.None;
        await new LedgerService(writer, dates).InitializeAsync(new(new(2026, 10, 1), 1000m), token);
        var providentWriter = new ProvidentFundService(writer, dates);
        Assert.NotNull((await providentWriter.DepositAsync(new(100m, dates.Today, null, Guid.NewGuid()), token)).Result);
        var planService = new PlanService(writer, planRepository, dates);
        Assert.NotNull((await planService.SaveAsync(new SavePlanRequest(
            null, AutoPlanType.ProvidentDeposit, null, 50m, AutoPlanCycle.Monthly, dates.Today.Day,
            null, new TimeOnly(9, 0), dates.Today, null, Guid.NewGuid(), null), token)).Result);

        var planExecution = new PlanExecutionService(
            writer, planRepository, dates, new LedgerEntryService(writer, dates), providentWriter, new FundService(writer, dates));
        var interceptor = new BeforeFirstProvidentFactRead(async cancellationToken =>
        {
            var result = await planExecution.RunDueAsync(cancellationToken);
            Assert.Equal(1, result.Completed);
        });
        var readOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(database.ConnectionString, options => options.EnableRetryOnFailure())
            .AddInterceptors(interceptor)
            .Options;
        await using var readContext = new AppDbContext(readOptions);
        var reader = new ProvidentFundService(new LedgerRepository(readContext), dates);

        var duringWrite = Assert.IsType<ProvidentOverviewDto>(await reader.GetOverviewAsync(token));
        var afterCommit = Assert.IsType<ProvidentOverviewDto>(await reader.GetOverviewAsync(token));

        Assert.Equal((100m, 100m, 100m), (duringWrite.Balance, duringWrite.ClosingBalance, duringWrite.MonthDeposit));
        Assert.Equal(100m, Assert.Single(duringWrite.Activities).BalanceAfter);
        Assert.Equal((150m, 150m, 150m), (afterCommit.Balance, afterCommit.ClosingBalance, afterCommit.MonthDeposit));
        Assert.Equal(new[] { 150m, 100m }, afterCommit.Activities.Select(activity => activity.BalanceAfter));
        Assert.Empty(readContext.ChangeTracker.Entries());
    }

    [PostgresFact]
    public async Task GetOverview_MatchesReplayWhileLegacyCashOpeningIsUnconfirmed()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var repository = new LedgerRepository(context);
        var dates = new BusinessDateProvider(new FixedTimeProvider(new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero)));
        var token = CancellationToken.None;
        await new LedgerService(repository, dates).InitializeAsync(new(new(2026, 10, 1), 1000m), token);
        var service = new ProvidentFundService(repository, dates);
        Assert.NotNull((await service.DepositAsync(new(100m, dates.Today, null, Guid.NewGuid()), token)).Result);
        Assert.NotNull((await service.WithdrawAsync(new(50m, dates.Today, null, Guid.NewGuid()), token)).Result);

        var cashAccount = await context.CashAccounts.SingleAsync(token);
        context.Entry(cashAccount).Property(account => account.HistoryConfirmed).CurrentValue = false;
        await context.SaveChangesAsync(token);
        var replayData = await repository.GetReplayDataAsync(cashAccount.LedgerId, token);
        var replay = new LedgerReplayCalculator().Calculate(replayData, BusinessFact.From(replayData), dates.Today);

        var overview = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));

        Assert.Equal(50m, overview.Balance);
        Assert.Equal(50m, overview.MonthWithdrawal);
        Assert.Equal(replay.ProvidentBalance, overview.ClosingBalance);
        Assert.Equal(100m, overview.Activities[0].BalanceAfter);
    }

    private sealed class BeforeFirstProvidentFactRead(Func<CancellationToken, Task> commitAsync) : DbCommandInterceptor
    {
        private bool _committed;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!_committed && command.CommandText.Contains("FROM asset_transactions", StringComparison.Ordinal))
            {
                Assert.NotNull(command.Transaction);
                Assert.Equal(IsolationLevel.RepeatableRead, command.Transaction.IsolationLevel);
                Assert.NotNull(command.Connection);
                await using var checkReadOnly = command.Connection.CreateCommand();
                checkReadOnly.Transaction = command.Transaction;
                checkReadOnly.CommandText = "SHOW transaction_read_only";
                Assert.Equal("on", await checkReadOnly.ExecuteScalarAsync(cancellationToken));

                await commitAsync(cancellationToken);
                _committed = true;
            }

            return result;
        }
    }
}
