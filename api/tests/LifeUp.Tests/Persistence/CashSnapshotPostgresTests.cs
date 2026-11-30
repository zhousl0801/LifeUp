using System.Data;
using System.Data.Common;
using LifeUp.Application.Cash;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Persistence;

public sealed class CashSnapshotPostgresTests
{
    [PostgresFact]
    public async Task GetCashOverview_WhenWriteCommitsBetweenBalanceAndFacts_UsesOriginalSnapshot()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext);
        var today = new DateOnly(2026, 10, 21);
        var dates = new BusinessDateProvider(new FixedTimeProvider(new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero)));
        var september = new DateOnly(2026, 9, 1);
        await new LedgerService(writer, dates).InitializeAsync(new(september, 1000m), CancellationToken.None);
        var entries = new LedgerEntryService(writer, dates);

        var interceptor = new BeforeFirstCashFactRead(async cancellationToken =>
        {
            var result = await entries.CreateAsync(
                new(LedgerEntryKind.Income, "工资", 150m, today, null, Guid.NewGuid()),
                cancellationToken);
            Assert.NotNull(result.Result);
        });
        var readOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(database.ConnectionString, options => options.EnableRetryOnFailure())
            .AddInterceptors(interceptor)
            .Options;
        await using var readContext = new AppDbContext(readOptions);
        var cash = new CashService(new LedgerRepository(readContext), dates);

        var duringWrite = await cash.GetOverviewAsync(september, CancellationToken.None);
        var afterCommit = await cash.GetOverviewAsync(september, CancellationToken.None);

        Assert.NotNull(duringWrite);
        Assert.Equal(1000m, duringWrite.Balance);
        Assert.Equal(0, duringWrite.Version);
        Assert.Equal(1000m, duringWrite.OpeningBalance);
        Assert.NotNull(afterCommit);
        Assert.Equal(1150m, afterCommit.Balance);
        Assert.Equal(1, afterCommit.Version);
        Assert.Equal(1000m, afterCommit.OpeningBalance);
    }

    [PostgresFact]
    public async Task GetCashOverview_WithStoredSipAndUnconfirmedHistory_UsesStoredStatusAndMarksCoverageUnknown()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext);
        var now = new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);
        var dates = new BusinessDateProvider(new FixedTimeProvider(now));
        var monthStart = new DateOnly(2026, 10, 1);
        await new LedgerService(writer, dates).InitializeAsync(new(monthStart, 1000m), CancellationToken.None);

        var account = await writeContext.CashAccounts.SingleAsync();
        writeContext.Entry(account).Property(item => item.HistoryConfirmed).CurrentValue = false;
        var plan = AutoPlan.Create(
            account.LedgerId, AutoPlanType.FundSip, "月定投", 200m, AutoPlanCycle.Monthly, 21, null,
            new TimeOnly(9, 0), monthStart, Guid.NewGuid(), now);
        var occurrence = PlanOccurrence.Create(plan, "2026-10", dates.Today, plan.Time, now);
        occurrence.Wait("待人工处理", now);
        var planRepository = new PlanRepository(writeContext);
        await planRepository.AddPlanAsync(plan, CancellationToken.None);
        await planRepository.AddOccurrenceAsync(occurrence, CancellationToken.None);
        await planRepository.SaveChangesAsync(CancellationToken.None);

        await using var readContext = database.CreateContext();
        var service = new CashService(new LedgerRepository(readContext), dates, new PlanRepository(readContext));
        var overview = await service.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(1000m, overview.Balance);
        Assert.False(overview.HasOpeningCoverage);
        Assert.NotNull(overview.UpcomingSip);
        Assert.Equal(1, overview.UpcomingSip.ActivePlanCount);
        Assert.Equal(0, overview.UpcomingSip.Next7DaysCount);
        Assert.Equal(0, overview.UpcomingSip.MonthRemainingCount);
        Assert.Equal(1, overview.UpcomingSip.ManualActionCount);
        Assert.Equal(200m, overview.UpcomingSip.ManualActionAmount);
    }

    private sealed class BeforeFirstCashFactRead(Func<CancellationToken, Task> commitAsync) : DbCommandInterceptor
    {
        private bool _committed;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!_committed && command.CommandText.Contains("FROM ledger_entries", StringComparison.Ordinal))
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
