using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using LifeUp.Application.Backup;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Backup;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;

namespace LifeUp.Tests.Persistence;

public sealed class BackupPostgresTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly BusinessDateProvider Dates = new(new FixedTimeProvider(new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero)));

    [PostgresFact]
    public async Task ExportDuringEntryCommitKeepsCashAndEntriesInOneRestorableSnapshot()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var writer = database.CreateContext();
        var repository = new LedgerRepository(writer);
        await new LedgerService(repository, Dates).InitializeAsync(new(Today, 10000m), CancellationToken.None);
        var interceptor = new CommitBeforeEntries(new LedgerEntryService(repository, Dates));
        await using var reader = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(database.ConnectionString, options => options.EnableRetryOnFailure())
            .AddInterceptors(interceptor).Options);
        var service = new BackupService(reader, Dates);

        var snapshot = await service.ExportAsync(CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.True(interceptor.Committed);
        Assert.Equal(10000m, snapshot.CashAccount.Balance);
        Assert.Empty(snapshot.Entries);
        Assert.Equal(10150m, (await reader.CashAccounts.AsNoTracking().SingleAsync()).Balance);
        var validation = await service.ValidateAsync(snapshot, CancellationToken.None);
        Assert.True(validation.IsValid, string.Join(" ", validation.Errors));
        await service.RestoreAsync(new(snapshot, validation.ValidationToken!, true), CancellationToken.None);
        Assert.Empty(await reader.LedgerEntries.AsNoTracking().ToListAsync());
        Assert.Equal(10000m, (await reader.CashAccounts.AsNoTracking().SingleAsync()).Balance);
    }

    private sealed class CommitBeforeEntries(LedgerEntryService entries) : DbCommandInterceptor
    {
        public bool Committed { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Committed && command.CommandText.Contains("FROM ledger_entries", StringComparison.Ordinal))
            {
                var saved = await entries.CreateAsync(
                    new(LedgerEntryKind.Income, "工资", 150m, Today, null, Guid.NewGuid()), cancellationToken);
                Assert.NotNull(saved.Result);
                Committed = true;
            }

            return result;
        }
    }

    [PostgresFact]
    public async Task BadgeBackup_RoundTripsJsonbAndRestoresOlderBackupWithEmptyRules()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(database.ConnectionString, options => options.EnableRetryOnFailure())
            .Options);
        var repository = new LedgerRepository(context);
        await new LedgerService(repository, Dates).InitializeAsync(new(Today, 10000m), CancellationToken.None);
        var ledger = await context.Ledgers.SingleAsync();
        var rule = new BadgeRule(Guid.NewGuid(), "站稳 A6", "🏅", 100000m, "monthEnds", 3);
        ledger.ChangeBadge(rule.Id, rule, Dates.UtcNow);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = new BackupService(context, Dates);
        var backup = (await service.ExportAsync(CancellationToken.None))!;
        Assert.Equal(6, backup.Version);
        Assert.NotNull(backup.Ledger.BadgesJson);
        var validation = await service.ValidateAsync(backup, CancellationToken.None);
        Assert.True(validation.IsValid, string.Join(" ", validation.Errors));
        await service.RestoreAsync(new(backup, validation.ValidationToken!, true), CancellationToken.None);
        Assert.Equal(rule, Assert.Single((await context.Ledgers.AsNoTracking().SingleAsync()).GetBadges()));

        backup.Ledger.BadgesJson = "[null]";
        Assert.False((await service.ValidateAsync(backup, CancellationToken.None)).IsValid);
        backup.Version = 5;
        backup.Ledger.BadgesJson = null;
        validation = await service.ValidateAsync(backup, CancellationToken.None);
        Assert.True(validation.IsValid, string.Join(" ", validation.Errors));
        await service.RestoreAsync(new(backup, validation.ValidationToken!, true), CancellationToken.None);
        Assert.Empty((await context.Ledgers.AsNoTracking().SingleAsync()).GetBadges());
    }

    [PostgresFact]
    public async Task RestoreFailure_RollsBackAndKeepsCurrentLedger()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();

        await using (var context = database.CreateContext())
        {
            var repository = new LedgerRepository(context);
            await new LedgerService(repository, Dates).InitializeAsync(new(Today.AddMonths(-1), 10000m), CancellationToken.None);
            await new LedgerEntryService(repository, Dates).CreateAsync(
                new CreateLedgerEntryRequest(LedgerEntryKind.Income, "工资", 1000m, Today, "工资到账", Guid.NewGuid()),
                CancellationToken.None);
        }

        BackupDocument backup;
        string token;

        await using (var context = database.CreateContext())
        {
            var service = new BackupService(context, Dates);
            backup = (await service.ExportAsync(CancellationToken.None))!;
            var category = backup.Categories.Single(item => item.Name == "工资" && item.Kind == "Income");
            var tooLong = new string('类', 30);
            category.Name = tooLong;
            backup.Entries.Single().Category = tooLong;
            var validation = await service.ValidateAsync(backup, CancellationToken.None);
            Assert.True(validation.IsValid);
            token = validation.ValidationToken!;
        }

        await using (var context = database.CreateContext())
        {
            var service = new BackupService(context, Dates);

            await Assert.ThrowsAnyAsync<Exception>(() => service.RestoreAsync(
                new RestoreBackupRequest(backup, token, true),
                CancellationToken.None));
        }

        await using (var readback = database.CreateContext())
        {
            Assert.Equal(1, await readback.Ledgers.CountAsync());
            var entry = await readback.LedgerEntries.SingleAsync();
            Assert.Equal("工资", entry.Category);
            Assert.Equal(11000m, (await readback.CashAccounts.SingleAsync()).Balance);
            Assert.Equal(18, await readback.EntryCategories.CountAsync(category => !category.IsGroup));
            Assert.Equal(6, await readback.EntryCategories.CountAsync(category => category.IsGroup));
        }
    }
}
