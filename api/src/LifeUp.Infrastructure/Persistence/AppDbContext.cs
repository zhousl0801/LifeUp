using System.Data;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;
using Microsoft.EntityFrameworkCore;

namespace LifeUp.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
        Options = options;
    }

    internal async Task<T> ReadSnapshotAsync<T>(
        Func<CancellationToken, Task<T>> readAsync,
        CancellationToken cancellationToken)
    {
        if (!Database.IsRelational())
        {
            return await readAsync(cancellationToken);
        }

        var executionStrategy = Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async token =>
        {
            await using var transaction = await Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, token);

            if (Database.IsNpgsql())
            {
                await Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", token);
            }

            var snapshot = await readAsync(token);
            await transaction.CommitAsync(token);
            return snapshot;
        }, cancellationToken);
    }

    internal DbContextOptions<AppDbContext> Options { get; }

    public DbSet<PriceObservation> PriceObservations => Set<PriceObservation>();

    public DbSet<MutationReceipt> MutationReceipts => Set<MutationReceipt>();

    public DbSet<Ledger> Ledgers => Set<Ledger>();

    public DbSet<CashAccount> CashAccounts => Set<CashAccount>();

    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();

    public DbSet<EntryCategory> EntryCategories => Set<EntryCategory>();

    public DbSet<CashAdjustment> CashAdjustments => Set<CashAdjustment>();

    public DbSet<ProvidentFundAccount> ProvidentFundAccounts => Set<ProvidentFundAccount>();

    public DbSet<FundGroup> FundGroups => Set<FundGroup>();

    public DbSet<FundPosition> FundPositions => Set<FundPosition>();

    public DbSet<GoldHolding> GoldHoldings => Set<GoldHolding>();

    public DbSet<StockPosition> StockPositions => Set<StockPosition>();

    public DbSet<AssetTransaction> AssetTransactions => Set<AssetTransaction>();

    public DbSet<AutoPlan> AutoPlans => Set<AutoPlan>();

    public DbSet<PlanOccurrence> PlanOccurrences => Set<PlanOccurrence>();

    public DbSet<PasskeyCredential> PasskeyCredentials => Set<PasskeyCredential>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
