using System.Text.Json;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Mutations;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Mutations;

public sealed class MutationExecutorTests
{
    private const string Operation = "test.mutation";
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 2, 0, 0, TimeSpan.Zero);
    private static readonly BusinessDateProvider Dates = new(new FixedTimeProvider(Now));

    [Fact]
    public async Task SaveConflict_ReloadsLedgerAndCapturesLatestSnapshotBeforeRetry()
    {
        var options = await CreateDatabaseAsync();
        await using var external = new AppDbContext(options);
        var externalRepository = new LedgerRepository(external);
        var interceptor = new SaveInterceptor(async (attempt, cancellationToken) =>
        {
            if (attempt == 1)
            {
                var latest = await externalRepository.GetForUpdateAsync(cancellationToken);
                Assert.NotNull(latest?.CashAccount);
                latest.CashAccount.ApplyCashEffect(50m, Dates.Today, Now);
                latest.Touch(Now);
                await externalRepository.SaveChangesAsync(cancellationToken);
                throw new DbUpdateConcurrencyException();
            }
        });
        await using var db = CreateInterceptedContext(options, interceptor);
        var repository = new LedgerRepository(db);
        var attemptedLedgers = new List<Ledger>();
        var requestId = Guid.NewGuid();

        var result = await new MutationExecutor(repository, Dates).ExecuteAssetAsync(
            Operation,
            requestId,
            new { Amount = 10m },
            async () =>
            {
                var ledger = await repository.GetForUpdateAsync(CancellationToken.None);
                Assert.NotNull(ledger?.CashAccount);
                attemptedLedgers.Add(ledger);
                ledger.CashAccount.ApplyCashEffect(-10m, Dates.Today, Now);
                return AssetOperationResult<string>.Created("已记账");
            },
            CancellationToken.None,
            async (_, cancellationToken) =>
            {
                var ledger = await repository.GetForUpdateAsync(cancellationToken);
                Assert.NotNull(ledger?.CashAccount);
                return new { ledger.CashAccount.Balance, ledger.Version };
            });

        Assert.Equal(AssetOperationStatus.Created, result.Status);
        Assert.Equal(2, interceptor.Attempts);
        Assert.Equal(2, attemptedLedgers.Count);
        Assert.NotSame(attemptedLedgers[0], attemptedLedgers[1]);
        Assert.Equal(EntityState.Detached, db.Entry(attemptedLedgers[0]).State);
        await using var readback = new AppDbContext(options);
        Assert.Equal(1040m, (await readback.CashAccounts.SingleAsync()).Balance);
        var receipt = await readback.MutationReceipts.SingleAsync();
        Assert.Equal(requestId, receipt.RequestId);
        Assert.NotNull(receipt.BeforeJson);
        using var snapshot = JsonDocument.Parse(receipt.BeforeJson);
        Assert.Equal(1050m, snapshot.RootElement.GetProperty("balance").GetDecimal());
        Assert.Equal(attemptedLedgers[0].Version, snapshot.RootElement.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SaveConflict_WithCommittedReceipt_UsesReceiptWithoutExecutingAgain(
        bool sameOperation,
        bool sameFingerprint)
    {
        var options = await CreateDatabaseAsync();
        var requestId = Guid.NewGuid();
        var request = new { Amount = 10m };
        await using var external = new AppDbContext(options);
        var interceptor = new SaveInterceptor(async (_, cancellationToken) =>
        {
            var winner = await new MutationExecutor(new LedgerRepository(external), Dates).ExecuteAssetAsync(
                sameOperation ? Operation : "test.other",
                requestId,
                sameFingerprint ? request : new { Amount = 20m },
                () => Task.FromResult(AssetOperationResult<string>.Created("已提交结果")),
                cancellationToken);
            Assert.Equal(AssetOperationStatus.Created, winner.Status);
            throw new DbUpdateConcurrencyException();
        });
        await using var db = CreateInterceptedContext(options, interceptor);
        var executions = 0;

        var result = await new MutationExecutor(new LedgerRepository(db), Dates).ExecuteAssetAsync(
            Operation,
            requestId,
            request,
            () =>
            {
                executions++;
                return Task.FromResult(AssetOperationResult<string>.Created("本次执行结果"));
            },
            CancellationToken.None);

        if (sameOperation && sameFingerprint)
        {
            Assert.Equal(AssetOperationStatus.Success, result.Status);
            Assert.Equal("已提交结果", result.Result);
        }
        else
        {
            Assert.Equal(AssetOperationStatus.Conflict, result.Status);
            Assert.Equal("该请求标识已用于其他内容，请核对原记录后重新操作。", Assert.Single(result.Errors));
        }

        Assert.Equal(1, executions);
        Assert.Equal(1, interceptor.Attempts);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(requestId, (await external.MutationReceipts.SingleAsync()).RequestId);
    }

    [Fact]
    public async Task SaveConflict_OnAllThreeAttempts_ReturnsOriginalConflictAndDiscardsChanges()
    {
        var options = await CreateDatabaseAsync();
        var interceptor = new SaveInterceptor((_, _) => throw new DbUpdateConcurrencyException());
        await using var db = CreateInterceptedContext(options, interceptor);
        var executions = 0;

        var result = await new MutationExecutor(new LedgerRepository(db), Dates).ExecuteAssetAsync(
            Operation,
            Guid.NewGuid(),
            new { Amount = 10m },
            () =>
            {
                executions++;
                return Task.FromResult(AssetOperationResult<string>.Created("已记账"));
            },
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Conflict, result.Status);
        Assert.Equal("数据已被其他操作修改，请核实保存结果或刷新后重试。", Assert.Single(result.Errors));
        Assert.Equal(3, executions);
        Assert.Equal(3, interceptor.Attempts);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.MutationReceipts.ToListAsync());
    }

    private static async Task<DbContextOptions<AppDbContext>> CreateDatabaseAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new AppDbContext(options);
        await new LedgerService(new LedgerRepository(db), Dates).InitializeAsync(
            new InitializeLedgerRequest(Dates.Today, 1000m),
            CancellationToken.None);
        return options;
    }

    private static AppDbContext CreateInterceptedContext(
        DbContextOptions<AppDbContext> options,
        SaveInterceptor interceptor)
    {
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(options)
            .AddInterceptors(interceptor)
            .Options);
    }

    private sealed class SaveInterceptor(Func<int, CancellationToken, Task> beforeSave) : SaveChangesInterceptor
    {
        public int Attempts { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            await beforeSave(Attempts, cancellationToken);
            return result;
        }
    }
}
