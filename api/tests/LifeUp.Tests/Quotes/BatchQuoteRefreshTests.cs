using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.Stocks;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Quotes;
using LifeUp.Domain.Assets;
using LifeUp.Tests.Ledgers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeUp.Tests.Quotes;

public sealed class BatchQuoteRefreshTests
{
    private static readonly DateOnly Today = new(2026, 10, 23);
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FundBatch_RetriesTransientFailureAndRecordsMonitor()
    {
        var provider = new ScriptedFundProvider(
            (_, _) => throw new QuoteUnavailableException("暂时不可用"),
            (_, _) => new ExternalFundQuote("000001", 1.5m, Today, "eastmoney", Now));
        var context = await CreateAsync(provider);
        var position = await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000001"), CancellationToken.None);

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "manual",
            1,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(run);
        Assert.Equal(1, run.FundAttempted);
        Assert.Equal(1, run.FundSucceeded);
        Assert.Equal(0, run.FundFailed);
        Assert.Equal(1, run.Updated);
        Assert.Equal(2, run.Items[0].Attempts);
        Assert.Equal(2, provider.Calls);
        Assert.Equal("eastmoney", context.Repository.FundPositions.Single().LastQuoteSource);
        Assert.Same(run, context.Monitor.Snapshot().LastRun);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);
        var item = Assert.Single(status.Items, statusItem => statusItem.AssetType == "fund");
        Assert.Equal("fresh", item.Status);
        Assert.Equal(position.Result!.Position.Id, item.PositionId);
        Assert.NotNull(status.LastRun);
        Assert.False(status.IsRunning);
    }

    [Fact]
    public async Task FundBatch_StopsAfterConfiguredRetriesAndKeepsError()
    {
        var provider = new ScriptedFundProvider(
            (_, _) => throw new QuoteUnavailableException("服务持续失败"),
            (_, _) => throw new QuoteUnavailableException("服务持续失败"),
            (_, _) => throw new QuoteUnavailableException("服务持续失败"));
        var context = await CreateAsync(provider);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000001"), CancellationToken.None);

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "manual",
            2,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(run);
        Assert.Equal(1, run.FundFailed);
        Assert.Equal(0, run.FundSucceeded);
        Assert.Equal(3, run.Items[0].Attempts);
        Assert.Equal(3, provider.Calls);
        Assert.Contains("服务持续失败", context.Repository.FundPositions.Single().LastQuoteError);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);
        Assert.Equal("failed", Assert.Single(status.Items, statusItem => statusItem.AssetType == "fund").Status);
    }

    [Fact]
    public async Task FundBatch_ContinuesAfterOneFundFailsAndFlagsMissingCode()
    {
        var provider = new ScriptedFundProvider(
            (code, _) => code == "000001"
                ? throw new QuoteUnavailableException("单只失败")
                : new ExternalFundQuote(code, 2.5m, Today, "eastmoney", Now));
        var context = await CreateAsync(provider);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000001", "失败基金"), CancellationToken.None);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000002", "成功基金"), CancellationToken.None);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest(null, "缺代码基金"), CancellationToken.None);

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "manual",
            0,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(run);
        Assert.Equal(3, run.FundAttempted);
        Assert.Equal(1, run.FundSucceeded);
        Assert.Equal(2, run.FundFailed);
        Assert.Contains(run.Items, item => item.Name.StartsWith("成功基金", StringComparison.Ordinal) && item.Success && item.Updated);
        Assert.Contains(run.Items, item => item.Name.StartsWith("失败基金", StringComparison.Ordinal) && !item.Success);
        Assert.Contains(run.Items, item => item.Name.StartsWith("缺代码基金", StringComparison.Ordinal) && !item.Success);
        Assert.Equal(2, provider.Calls);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);
        Assert.Contains(status.Items, item => item.Name.StartsWith("缺代码基金", StringComparison.Ordinal) && item.Status == "missingCode");
    }

    [Fact]
    public async Task FundBatch_PrefetchesQuotesConcurrently()
    {
        var provider = new ParallelFundProvider();
        var context = await CreateAsync(provider, null, provider);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000001"), CancellationToken.None);
        await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)), PositionRequest("000002", "第二只基金"), CancellationToken.None);

        var saves = context.Repository.SaveCount;

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds,
            "manual",
            0,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(run);
        Assert.Equal(1, context.Repository.SaveCount - saves);
        Assert.Equal(2, run.FundSucceeded);
        Assert.Equal(2, provider.Started);
        Assert.True(provider.MaxConcurrent >= 2);
    }

    [Fact]
    public async Task GoldBatch_RetriesAndUpdatesReferenceQuote()
    {
        var provider = new ScriptedGoldProvider(
            _ => throw new QuoteUnavailableException("金价暂时不可用"),
            _ => new ExternalGoldQuote(910m, Today, "icbc", Now));
        var context = await CreateAsync(null, provider);
        await context.Gold.SaveHoldingAsync(
            new SaveGoldHoldingRequest(10m, 8000m, 900m, Today, null, Guid.NewGuid(), HoldingDate: Today),
            CancellationToken.None);

        var run = await context.Quotes.RefreshAsync(
            QuoteRefreshScope.Gold,
            "manual",
            1,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.NotNull(run);
        Assert.Equal(1, run.GoldAttempted);
        Assert.Equal(1, run.GoldSucceeded);
        Assert.Equal(1, run.Updated);
        Assert.Equal(2, run.Items[0].Attempts);
        Assert.Equal(910m, context.Repository.GoldHolding!.Quote);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);
        Assert.Equal("fresh", Assert.Single(status.Items).Status);
    }

    [Fact]
    public async Task Status_ReflectsSchedulerAndNoGoldHolding()
    {
        var context = await CreateAsync(null);
        context.Monitor.SetSchedule(true, 60, Now.AddMinutes(1));

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);

        Assert.True(status.SchedulerEnabled);
        Assert.Equal(60, status.IntervalSeconds);
        Assert.Equal(Now.AddMinutes(1), status.NextRunAt);
        Assert.Contains(status.Items, item => item.AssetType == "gold" && item.Status == "notRecorded");
    }

    [Fact]
    public async Task Status_UsesOneHourRefreshIntervalByDefault()
    {
        var context = await CreateAsync(null);

        var status = await context.Quotes.GetStatusAsync(CancellationToken.None);

        Assert.Equal(3600, status.IntervalSeconds);
    }

    [Fact]
    public async Task CancellationBeforeCommitDoesNotCountStagedQuotesAsSaved()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = CancelOnSecondQuote(cancellation);
        var context = await CreateAsync(provider);
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        foreach (var code in new[] { "000001", "000002" })
        {
            await TestFundQuotes.CreatePositionAsync(context.Repository, dates, PositionRequest(code, code), CancellationToken.None);
        }

        var saves = context.Repository.SaveCount;
        await Assert.ThrowsAsync<OperationCanceledException>(() => context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds, "manual", 0, TimeSpan.Zero, cancellation.Token));
        var run = context.Monitor.Snapshot().LastRun;
        Assert.NotNull(run);
        Assert.Equal(saves, context.Repository.SaveCount);
        Assert.Equal(0, run.Updated);
        Assert.Equal(0, run.FundSucceeded);
        Assert.False(Assert.Single(run.Items).Updated);
    }

    [Fact]
    public async Task CancellationDuringBuyConfirmationKeepsCommittedQuoteInMonitor()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = CancelOnSecondQuote(cancellation);
        var context = await CreateAsync(provider);
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        var position = await TestFundQuotes.CreatePositionAsync(
            context.Repository, dates, PositionRequest("000001"), CancellationToken.None);
        await context.Funds.BuyAsync(
            new(position.Result!.Position.Id, 100m, Today.AddDays(-10), null, Guid.NewGuid()), CancellationToken.None);

        var saves = context.Repository.SaveCount;
        await Assert.ThrowsAsync<OperationCanceledException>(() => context.Quotes.RefreshAsync(
            QuoteRefreshScope.Funds, "manual", 0, TimeSpan.Zero, cancellation.Token));

        var run = context.Monitor.Snapshot().LastRun;
        Assert.NotNull(run);
        Assert.Equal(saves + 1, context.Repository.SaveCount);
        Assert.Equal("test", Assert.Single(context.Repository.FundPositions).LastQuoteSource);
        Assert.Equal(1, run.Updated);
        Assert.Equal(1, run.FundSucceeded);
        Assert.True(Assert.Single(run.Items).Updated);
    }

    private static ScriptedFundProvider CancelOnSecondQuote(CancellationTokenSource cancellation)
    {
        return new ScriptedFundProvider(
            (code, _) => new ExternalFundQuote(code, 12m, Today, "test", Now),
            (_, token) =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(token);
            });
    }

    private static CreateFundPositionRequest PositionRequest(string? code, string name = "纳指基金")
    {
        return new CreateFundPositionRequest(
            name,
            code,
            "A",
            "示例平台",
            100m,
            1000m,
            10m,
            Today.AddDays(-20),
            null,
            Guid.NewGuid(),
            HoldingDate: Today.AddDays(-20));
    }

    private static async Task<TestContext> CreateAsync(
        IFundQuoteProvider? fundProvider,
        IGoldQuoteProvider? goldProvider = null,
        IFundQuoteProvider? prefetchFundProvider = null)
    {
        var repository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        await new LedgerService(repository, dates).InitializeAsync(
            new InitializeLedgerRequest(Today.AddMonths(-2), 10000m),
            CancellationToken.None);
        var funds = new FundService(repository, dates, fundProvider);
        var gold = new GoldService(repository, dates, goldProvider);
        var stocks = new StockService(repository, dates);
        var monitor = new QuoteRefreshMonitor();
        var options = Options.Create(new QuoteRefreshOptions { RetryDelaySeconds = 0 });
        var quotes = new QuoteRefreshService(
            repository,
            funds,
            gold,
            stocks,
            dates,
            monitor,
            options,
            NullLogger<QuoteRefreshService>.Instance,
            prefetchFundProvider);

        return new TestContext(repository, funds, gold, monitor, quotes);
    }

    private sealed record TestContext(
        FakeLedgerRepository Repository,
        FundService Funds,
        GoldService Gold,
        QuoteRefreshMonitor Monitor,
        QuoteRefreshService Quotes);

    private sealed class ParallelFundProvider : IFundQuoteProvider
    {
        private readonly TaskCompletionSource _bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;
        private int _active;
        private int _maxConcurrent;

        public int Started => Volatile.Read(ref _started);

        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

        public async Task<ExternalFundQuote> GetLatestAsync(string code, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _started);
            var active = Interlocked.Increment(ref _active);

            while (true)
            {
                var current = Volatile.Read(ref _maxConcurrent);

                if (active <= current || Interlocked.CompareExchange(ref _maxConcurrent, active, current) == current)
                {
                    break;
                }
            }

            if (Volatile.Read(ref _started) >= 2)
            {
                _bothStarted.TrySetResult();
            }

            try
            {
                await _bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
                return new ExternalFundQuote(code, 2.5m, Today, "eastmoney", Now);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private sealed class ScriptedFundProvider : IFundQuoteProvider
    {
        private readonly Queue<Func<string, CancellationToken, ExternalFundQuote>> _responses;
        private readonly Func<string, CancellationToken, ExternalFundQuote> _fallback;

        public ScriptedFundProvider(params Func<string, CancellationToken, ExternalFundQuote>[] responses)
            : this(null, responses)
        {
        }

        private ScriptedFundProvider(
            Func<string, CancellationToken, ExternalFundQuote>? fallback,
            params Func<string, CancellationToken, ExternalFundQuote>[] responses)
        {
            _fallback = fallback ?? responses.LastOrDefault() ?? ((code, _) =>
                throw new QuoteUnavailableException("没有可用的模拟行情"));
            _responses = new Queue<Func<string, CancellationToken, ExternalFundQuote>>(responses);
        }

        public int Calls { get; private set; }

        public Task<ExternalFundQuote> GetLatestAsync(string code, CancellationToken cancellationToken)
        {
            Calls++;
            var response = _responses.Count > 0 ? _responses.Dequeue() : _fallback;

            try
            {
                return Task.FromResult(response(code, cancellationToken));
            }
            catch (Exception exception)
            {
                return Task.FromException<ExternalFundQuote>(exception);
            }
        }
    }

    private sealed class ScriptedGoldProvider : IGoldQuoteProvider
    {
        private readonly Queue<Func<CancellationToken, ExternalGoldQuote>> _responses;

        public ScriptedGoldProvider(params Func<CancellationToken, ExternalGoldQuote>[] responses)
        {
            _responses = new Queue<Func<CancellationToken, ExternalGoldQuote>>(responses);
        }

        public Task<ExternalGoldQuote> GetLatestAsync(CancellationToken cancellationToken)
        {
            var response = _responses.Count > 0
                ? _responses.Dequeue()
                : _ => throw new QuoteUnavailableException("没有可用的模拟黄金行情");

            try
            {
                return Task.FromResult(response(cancellationToken));
            }
            catch (Exception exception)
            {
                return Task.FromException<ExternalGoldQuote>(exception);
            }
        }
    }
}
