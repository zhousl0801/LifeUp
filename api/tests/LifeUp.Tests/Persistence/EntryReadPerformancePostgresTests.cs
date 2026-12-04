using System.Data.Common;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace LifeUp.Tests.Persistence;

public sealed class EntryReadPerformancePostgresTests
{
    [PostgresFact]
    public async Task MigrationAddsTheExpectedIndexColumnsToAnExistingDatabase()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(migrate: false);
        await using var context = database.CreateContext();
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261113073840_AddYearlyPlanSupport");
        await context.Database.MigrateAsync();

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT tablename || ' ' || substring(indexdef from '\(.*\)$')
            FROM pg_indexes
            WHERE schemaname = 'public'
              AND tablename IN ('plan_occurrences', 'ledger_entries', 'mutation_receipts')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var indexColumns = new List<string>();
        while (await reader.ReadAsync())
        {
            indexColumns.Add(reader.GetString(0));
        }

        Assert.Contains("plan_occurrences (ledger_id, status, due_date)", indexColumns);
        Assert.Contains("ledger_entries (ledger_id, status, business_date)", indexColumns);
        Assert.Contains("ledger_entries (ledger_id, kind, category)", indexColumns);
        Assert.Contains("mutation_receipts (ledger_id, operation, created_at)", indexColumns);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [PostgresFact]
    public async Task PeriodAndStatisticsUseFewerReadsAndRetainFilteringAndComparison()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var dates = new BusinessDateProvider(new FixedTimeProvider(new DateTimeOffset(2026, 11, 15, 2, 0, 0, TimeSpan.Zero)));
        var cache = new ReplayDataCache();
        var token = CancellationToken.None;
        await using var writeContext = database.CreateContext();
        var writer = new LedgerRepository(writeContext, cache);
        await new LedgerService(writer, dates).InitializeAsync(new(new DateOnly(2026, 9, 1), 1000m), token);
        var entries = new LedgerEntryService(writer, dates);
        await AddAsync(LedgerEntryKind.Expense, 20m, new DateOnly(2026, 10, 15), "previous");
        await AddAsync(LedgerEntryKind.Expense, 25m, new DateOnly(2026, 10, 16), "after comparison range");
        await AddAsync(LedgerEntryKind.Expense, 30m, dates.Today, "current");
        await AddAsync(LedgerEntryKind.Income, 50m, dates.Today, "income");
        var reversed = await AddAsync(LedgerEntryKind.Expense, 80m, dates.Today, "reversed");
        var reversal = await entries.ReverseAsync(reversed, new("test", Guid.NewGuid()), token);
        Assert.Equal(EntryOperationStatus.Success, reversal.Status);

        var commands = new ReadCounter();
        await using var readContext = database.CreateContext(commands);
        var repository = new LedgerRepository(readContext, cache);
        var ledger = Assert.IsType<Ledger>(await repository.GetReadOnlyAsync(token));
        await repository.GetCategoriesReadOnlyAsync(ledger.Id, token);

        var reads = commands.Count;
        var period = await new LedgerEntryService(repository, dates)
            .GetPeriodAsync(EntryPeriod.Month, null, null, " ", null, token, pageSize: 1, sort: "amountDesc");
        Assert.NotNull(period);
        Assert.Equal(2, commands.Count - reads);
        Assert.Equal(2, period.TotalCount);
        Assert.Equal(50m, Assert.Single(period.Entries).Amount);
        Assert.Equal(30m, period.Expense);

        reads = commands.Count;
        var filtered = await new LedgerEntryService(repository, dates)
            .GetPeriodAsync(EntryPeriod.Month, null, LedgerEntryKind.Expense, null, "current", token);
        Assert.NotNull(filtered);
        Assert.Equal(3, commands.Count - reads);
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal(50m, filtered.Income);
        Assert.Equal(30m, Assert.Single(filtered.Entries).Amount);

        reads = commands.Count;
        var stats = await new EntryStatsService(repository, dates).GetAsync(EntryPeriod.Month, null, token);
        Assert.NotNull(stats);
        Assert.Equal(1, commands.Count - reads);
        Assert.Equal(50m, stats.Income);
        Assert.Equal(30m, stats.Expense);
        Assert.Equal(20m, stats.Comparison!.PreviousExpense);
        Assert.Equal(dates.Today.AddMonths(-1), stats.Comparison.PreviousTo);
        Assert.Equal("current", Assert.Single(stats.TopExpenses!).Note);
        Assert.Equal(20m, Assert.Single(stats.ExpenseCategories).PreviousAmount);

        async Task<Guid> AddAsync(LedgerEntryKind kind, decimal amount, DateOnly date, string note)
        {
            var result = await entries.CreateAsync(
                new(kind, kind == LedgerEntryKind.Income ? "工资" : "餐饮", amount, date, note, Guid.NewGuid()), token);
            Assert.NotNull(result.Result);
            return result.Result.Entry.Id;
        }
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
