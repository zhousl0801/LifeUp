using System.Data.Common;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Persistence;

public sealed class ReplayConcurrencyTests
{
    private static readonly DateOnly Today = new(2026, 10, 23);
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetReplayDataReadOnlyAsync_LimitsConcurrentNpgsqlQueriesToThree()
    {
        var ledger = Ledger.Create(Today, Today, Now);
        var cache = new ReplayDataCache();
        await cache.GetOrCreateAsync<Ledger?>(Guid.Empty, _ => Task.FromResult<Ledger?>(ledger), CancellationToken.None);
        var allThreeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var interceptor = new ConnectionOpeningGateInterceptor(async () =>
        {
            if (Interlocked.Increment(ref entered) == 3)
            {
                allThreeEntered.TrySetResult();
            }

            await allThreeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        });
        await using var context = CreateNpgsqlContext(interceptor);
        var repository = new LedgerRepository(context, cache);

        var exception = await Record.ExceptionAsync(() =>
            repository.GetReplayDataReadOnlyAsync(ledger.Id, CancellationToken.None));

        Assert.IsType<SentinelDatabaseException>(exception);
        Assert.Equal(8, interceptor.TotalCalls);
        Assert.Equal(3, interceptor.MaximumConcurrent);
        Assert.Equal(0, interceptor.ActiveCalls);
    }

    [Fact]
    public async Task GetReplayDataReadOnlyAsync_WaitsForActiveQueriesBeforeDisposingGateOnCancellation()
    {
        var ledger = Ledger.Create(Today, Today, Now);
        var cache = new ReplayDataCache();
        await cache.GetOrCreateAsync<Ledger?>(Guid.Empty, _ => Task.FromResult<Ledger?>(ledger), CancellationToken.None);
        var allThreeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseActive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var interceptor = new ConnectionOpeningGateInterceptor(async () =>
        {
            if (Interlocked.Increment(ref entered) == 3)
            {
                allThreeEntered.TrySetResult();
            }

            await releaseActive.Task.WaitAsync(TimeSpan.FromSeconds(5));
        });
        await using var context = CreateNpgsqlContext(interceptor);
        var repository = new LedgerRepository(context, cache);
        using var cancellation = new CancellationTokenSource();

        var replayTask = repository.GetReplayDataReadOnlyAsync(ledger.Id, cancellation.Token);
        await allThreeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Task.Delay(50);

        Assert.False(replayTask.IsCompleted);

        releaseActive.SetResult();
        var exception = await Record.ExceptionAsync(() => replayTask);

        Assert.IsType<SentinelDatabaseException>(exception);
        Assert.Equal(3, interceptor.TotalCalls);
        Assert.Equal(3, interceptor.MaximumConcurrent);
        Assert.Equal(0, interceptor.ActiveCalls);
    }

    [Fact]
    public async Task GetReplayDataReadOnlyAsync_SequentialFallbackReturnsActiveReplayData()
    {
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        var repository = new LedgerRepository(context, new ReplayDataCache());
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await new LedgerService(repository, dates).InitializeAsync(new InitializeLedgerRequest(Today, 1000m), CancellationToken.None);
        var ledger = Assert.IsType<Ledger>(await repository.GetAsync(CancellationToken.None));

        var entry = LedgerEntry.Create(
            ledger.Id,
            LedgerEntryKind.Expense,
            "餐饮",
            80m,
            Today,
            Today,
            null,
            LedgerEntrySource.Manual,
            Guid.NewGuid(),
            Now);
        var activePrice = PriceObservation.Create(ledger.Id, AssetType.Gold, null, null, 900m, Today, Now, 1);
        var supersededPrice = PriceObservation.Create(ledger.Id, AssetType.Gold, null, null, 880m, Today, Now, 2);
        supersededPrice.Supersede();
        await repository.AddEntryAsync(entry, CancellationToken.None);
        await repository.AddPriceObservationAsync(activePrice, CancellationToken.None);
        await repository.AddPriceObservationAsync(supersededPrice, CancellationToken.None);
        await repository.SaveChangesAsync(CancellationToken.None);

        var replayData = await repository.GetReplayDataReadOnlyAsync(ledger.Id, CancellationToken.None);

        Assert.Single(replayData.Entries, item => item.Id == entry.Id);
        Assert.Single(replayData.Prices, item => item.Id == activePrice.Id);
        Assert.DoesNotContain(replayData.Prices, item => item.Id == supersededPrice.Id);
    }

    private static AppDbContext CreateNpgsqlContext(IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused")
            .AddInterceptors(interceptor)
            .Options;

        return new AppDbContext(options);
    }

    private sealed class SentinelDatabaseException : Exception;

    private sealed class ConnectionOpeningGateInterceptor(Func<Task> onOpeningAsync) : DbConnectionInterceptor
    {
        private readonly object _sync = new();
        private int _activeCalls;

        public int ActiveCalls
        {
            get
            {
                lock (_sync)
                {
                    return _activeCalls;
                }
            }
        }

        public int TotalCalls { get; private set; }

        public int MaximumConcurrent { get; private set; }

        public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                TotalCalls++;
                _activeCalls++;
                MaximumConcurrent = Math.Max(MaximumConcurrent, _activeCalls);
            }

            try
            {
                await onOpeningAsync();
                throw new SentinelDatabaseException();
            }
            finally
            {
                lock (_sync)
                {
                    _activeCalls--;
                }
            }
        }
    }
}
