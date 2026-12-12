using System.Collections.Concurrent;
using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.History;
using LifeUp.Application.Gold;
using LifeUp.Application.Stocks;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LifeUp.Application.Quotes;

public sealed class QuoteRefreshService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly FundService _fundService;
    private readonly GoldService _goldService;
    private readonly StockService _stockService;
    private readonly BusinessDateProvider _dates;
    private readonly QuoteRefreshMonitor _monitor;
    private readonly QuoteRefreshOptions _options;
    private readonly ILogger<QuoteRefreshService> _logger;
    private readonly IFundQuoteProvider? _fundQuoteProvider;
    private readonly IGoldQuoteProvider? _goldQuoteProvider;
    private readonly IStockQuoteProvider? _stockQuoteProvider;
    private readonly DerivedReadCache? _cache;

    public QuoteRefreshService(
        ILedgerRepository ledgerRepository,
        FundService fundService,
        GoldService goldService,
        StockService stockService,
        BusinessDateProvider dates,
        QuoteRefreshMonitor monitor,
        IOptions<QuoteRefreshOptions> options,
        ILogger<QuoteRefreshService> logger,
        IFundQuoteProvider? fundQuoteProvider = null,
        IGoldQuoteProvider? goldQuoteProvider = null,
        IStockQuoteProvider? stockQuoteProvider = null,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _fundService = fundService;
        _goldService = goldService;
        _stockService = stockService;
        _dates = dates;
        _monitor = monitor;
        _options = options.Value;
        _logger = logger;
        _fundQuoteProvider = fundQuoteProvider;
        _goldQuoteProvider = goldQuoteProvider;
        _stockQuoteProvider = stockQuoteProvider;
        _cache = cache;
    }

    public Task<QuoteRefreshRunDto?> RefreshAsync(
        QuoteRefreshScope scope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        return RefreshAsync(
            includeFunds: scope is QuoteRefreshScope.All or QuoteRefreshScope.Funds,
            includeGold: scope is QuoteRefreshScope.All or QuoteRefreshScope.Gold,
            includeStocks: scope is QuoteRefreshScope.All or QuoteRefreshScope.Stocks,
            scope,
            trigger,
            retryCount,
            retryDelay,
            cancellationToken);
    }

    public async Task<QuoteRefreshRunDto?> RefreshAsync(
        bool includeFunds,
        bool includeGold,
        bool includeStocks,
        QuoteRefreshScope reportedScope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        if (!_monitor.TryBegin(trigger))
        {
            throw new InvalidOperationException("行情刷新正在进行中，请稍后重试。");
        }

        var startedAt = _dates.UtcNow;
        var items = new List<QuoteRefreshItemDto>();
        var errors = new List<string>();

        try
        {
            IReadOnlyList<FundPosition> positions = includeFunds
                ? await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken)
                : [];
            var gold = includeGold
                ? await _ledgerRepository.GetGoldHoldingAsync(ledger.Id, cancellationToken)
                : null;
            var stocks = includeStocks
                ? await _ledgerRepository.GetStockPositionsAsync(ledger.Id, cancellationToken)
                : [];

            // HTTP 预取并行完成，再使用同一份账本快照处理行情。
            var fundQuotesTask = PrefetchFundQuotesAsync(positions, cancellationToken);
            var goldQuoteTask = gold is null || _goldQuoteProvider is null
                ? Task.FromResult<ExternalGoldQuote?>(null)
                : TryFetchAsync(
                    () => _goldQuoteProvider.GetLatestAsync(cancellationToken),
                    "积存金",
                    cancellationToken);
            var stockQuotesTask = PrefetchStockQuotesAsync(stocks, cancellationToken);

            await Task.WhenAll(fundQuotesTask, goldQuoteTask, stockQuotesTask);

            var fundQuotes = await fundQuotesTask;
            var goldQuote = await goldQuoteTask;
            var stockQuotes = await stockQuotesTask;

            _logger.LogInformation(
                "行情批量刷新开始：范围 {Scope}，触发 {Trigger}，基金 {FundCount} 只，积存金 {HasGold}，股票 {StockCount} 只。",
                reportedScope,
                trigger,
                positions.Count,
                gold is not null,
                stocks.Count);

            LedgerReplayData? committedData = null;
            if (positions.Count > 0 || gold is not null || stocks.Count > 0)
            {
                var data = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);
                var batch = new QuoteRefreshBatch(data);

                try
                {
                    await RefreshItemsAsync(batch);
                    await batch.CommitAsync(_ledgerRepository, _dates, cancellationToken);
                    committedData = data;
                }
                catch (Exception exception) when (exception is ConcurrencyConflictException or HistoryValidationException
                    or ArgumentException or InvalidOperationException)
                {
                    // A rejected batch commits nothing. Retry individually to retain per-item errors and progress.
                    _ledgerRepository.DiscardChanges();
                    items.Clear();
                    errors.Clear();
                    _logger.LogWarning(exception, "行情批量提交失败，按持仓重新刷新。");
                    await RefreshItemsAsync(null);
                }
                catch
                {
                    // 批量提交前的成功只表示取到了报价。逐笔回退或提交后的异常保留已落库的结果。
                    for (var index = 0; index < items.Count; index++)
                    {
                        if (items[index].Success)
                        {
                            items[index] = items[index] with
                            {
                                Success = false,
                                Updated = false,
                                Error = "批量行情未确认保存。"
                            };
                        }
                    }

                    throw;
                }
            }

            async Task RefreshItemsAsync(QuoteRefreshBatch? batch)
            {
                foreach (var position in positions)
                {
                    var prefetchedQuote = string.IsNullOrWhiteSpace(position.Code)
                        ? null
                        : fundQuotes.GetValueOrDefault(position.Code);
                    var (result, attempts) = await RefreshWithRetryAsync(
                        $"基金「{position.DisplayName}」",
                        usePrefetched => _fundService.RefreshQuoteCoreAsync(
                            position.Id,
                            cancellationToken,
                            confirmDueBuys: false,
                            usePrefetched ? prefetchedQuote : null,
                            batch),
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var item = new QuoteRefreshItemDto(
                        "fund",
                        position.Id,
                        position.DisplayName,
                        position.Code,
                        position.Platform,
                        success,
                        success && result.Result?.Updated == true,
                        attempts,
                        success ? result.Result?.Source : null,
                        success ? result.Result?.NetValue : null,
                        success ? result.Result?.EffectiveDate : null,
                        success ? result.Result?.LastAttemptAt : _dates.UtcNow,
                        error);
                    items.Add(item);

                    if (!success)
                    {
                        errors.Add($"{position.DisplayName}：{error}");
                    }
                }

                if (gold is not null)
                {
                    var (result, attempts) = await RefreshWithRetryAsync(
                        "积存金报价",
                        usePrefetched => _goldService.RefreshQuoteCoreAsync(
                            cancellationToken,
                            usePrefetched ? goldQuote : null,
                            batch),
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var item = new QuoteRefreshItemDto(
                        "gold",
                        null,
                        "积存金报价",
                        null,
                        null,
                        success,
                        success && result.Result?.Updated == true,
                        attempts,
                        success ? result.Result?.Source : null,
                        success ? result.Result?.Quote : null,
                        success ? result.Result?.QuoteDate : null,
                        success ? result.Result?.LastAttemptAt : _dates.UtcNow,
                        error);
                    items.Add(item);

                    if (!success)
                    {
                        errors.Add($"积存金报价：{error}");
                    }
                }

                foreach (var stock in stocks)
                {
                    var prefetchedQuote = stockQuotes.GetValueOrDefault((stock.Market, stock.Code));
                    var (result, attempts) = await RefreshWithRetryAsync(
                        $"股票「{stock.DisplayName}」",
                        usePrefetched => _stockService.RefreshQuoteCoreAsync(
                            stock.Id,
                            cancellationToken,
                            usePrefetched ? prefetchedQuote : null,
                            batch),
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var item = new QuoteRefreshItemDto(
                        "stock",
                        stock.Id,
                        stock.DisplayName,
                        stock.Code,
                        null,
                        success,
                        success && result.Result?.Updated == true,
                        attempts,
                        success ? result.Result?.Source : null,
                        success ? result.Result?.Price : null,
                        success ? result.Result?.PriceDate : null,
                        success ? result.Result?.LastAttemptAt : _dates.UtcNow,
                        error);
                    items.Add(item);

                    if (!success)
                    {
                        errors.Add($"{stock.DisplayName}：{error}");
                    }
                }
            }

            if (includeFunds)
            {
                var confirmedBuys = await _fundService.ConfirmDueBuysAsync(committedData, cancellationToken);
                if (confirmedBuys > 0)
                {
                    _logger.LogInformation("行情刷新后自动确认基金买入 {Count} 笔。", confirmedBuys);
                }
            }

            var completedAt = _dates.UtcNow;
            var run = BuildRun(trigger, reportedScope, startedAt, completedAt, items, errors);
            _monitor.Complete(run);

            if (run.FundFailed + run.GoldFailed + run.StockFailed > 0)
            {
                _logger.LogWarning(
                    "行情批量刷新完成，存在失败：基金 {FundSuccess}/{FundAttempted} 成功，积存金 {GoldSuccess}/{GoldAttempted} 成功，股票 {StockSuccess}/{StockAttempted} 成功，更新 {Updated} 项，耗时 {DurationMs} 毫秒。",
                    run.FundSucceeded,
                    run.FundAttempted,
                    run.GoldSucceeded,
                    run.GoldAttempted,
                    run.StockSucceeded,
                    run.StockAttempted,
                    run.Updated,
                    run.DurationMs);
            }
            else
            {
                _logger.LogInformation(
                    "行情批量刷新完成：基金 {FundCount} 只，积存金 {GoldAttempted} 项，股票 {StockCount} 只，更新 {Updated} 项，耗时 {DurationMs} 毫秒。",
                    run.FundAttempted,
                    run.GoldAttempted,
                    run.StockAttempted,
                    run.Updated,
                    run.DurationMs);
            }

            return run;
        }
        catch (Exception exception)
        {
            _ledgerRepository.DiscardChanges();
            var completedAt = _dates.UtcNow;
            var run = BuildRun(
                trigger,
                reportedScope,
                startedAt,
                completedAt,
                items,
                errors.Concat([exception.Message]).ToList());
            _monitor.Complete(run);

            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogError(exception, "行情批量刷新失败：范围 {Scope}，触发 {Trigger}。", reportedScope, trigger);
            throw;
        }
    }

    public async Task<QuoteStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        var today = _dates.Today;
        var key = $"quote-status:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        if (_cache is null || !_cache.TryGet<IReadOnlyList<QuoteStatusItemDto>>(key, out var items))
        {
            items = await LoadStatusItemsAsync(today, cancellationToken);
            _cache?.Set(key, items);
        }

        var snapshot = _monitor.Snapshot();
        var interval = _options.IntervalSeconds > 0 ? _options.IntervalSeconds : 3600;

        return new QuoteStatusDto(
            snapshot.SchedulerEnabled,
            snapshot.IntervalSeconds > 0 ? snapshot.IntervalSeconds : interval,
            snapshot.NextRunAt,
            snapshot.IsRunning,
            snapshot.LastRun,
            items,
            _dates.UtcNow);
    }

    private async Task<IReadOnlyList<QuoteStatusItemDto>> LoadStatusItemsAsync(
        DateOnly today, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);
        var items = new List<QuoteStatusItemDto>();

        if (ledger is not null)
        {
            var positions = await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken);
            var gold = await _ledgerRepository.GetGoldHoldingAsync(ledger.Id, cancellationToken);
            var stocks = await _ledgerRepository.GetStockPositionsAsync(ledger.Id, cancellationToken);

            items.AddRange(positions.Select(position => new QuoteStatusItemDto(
                "fund",
                position.Id,
                position.DisplayName,
                position.Code,
                position.Platform,
                position.NetValue,
                position.NetValueDate,
                position.LastQuoteAttemptAt,
                position.LastQuoteSource,
                position.LastQuoteError,
                FundStatus(position, today))));

            items.Add(gold is null
                ? new QuoteStatusItemDto(
                    "gold",
                    null,
                    "积存金报价",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "notRecorded")
                : new QuoteStatusItemDto(
                    "gold",
                    null,
                    "积存金报价",
                    null,
                    null,
                    gold.Quote,
                    gold.QuoteDate,
                    gold.LastQuoteAttemptAt,
                    gold.LastQuoteSource,
                    gold.LastQuoteError,
                    GoldStatus(gold, today)));

            items.AddRange(stocks.Select(position => new QuoteStatusItemDto(
                "stock",
                position.Id,
                position.DisplayName,
                position.Code,
                null,
                position.Price,
                position.PriceDate,
                position.LastQuoteAttemptAt,
                position.LastQuoteSource,
                position.LastQuoteError,
                StockStatus(position, today))));
        }

        return items;
    }

    public int RetryCount => Math.Clamp(_options.RetryCount, 0, 5);

    public TimeSpan RetryDelay => TimeSpan.FromSeconds(Math.Clamp(_options.RetryDelaySeconds, 0, 60));

    private async Task<IReadOnlyDictionary<string, ExternalFundQuote>> PrefetchFundQuotesAsync(
        IReadOnlyList<FundPosition> positions,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<string, ExternalFundQuote>(StringComparer.Ordinal);

        if (_fundQuoteProvider is null)
        {
            return result;
        }

        var codes = positions
            .Select(position => position.Code)
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (codes.Count == 0)
        {
            return result;
        }

        using var gate = new SemaphoreSlim(4, 4);

        await Task.WhenAll(codes.Select(async code =>
        {
            await gate.WaitAsync(cancellationToken);

            try
            {
                var quote = await TryFetchAsync(
                    () => _fundQuoteProvider.GetLatestAsync(code, cancellationToken),
                    $"基金 {code}",
                    cancellationToken);

                if (quote is not null)
                {
                    result[code] = quote;
                }
            }
            finally
            {
                gate.Release();
            }
        }));

        return result;
    }

    private async Task<IReadOnlyDictionary<(StockMarket Market, string Code), ExternalStockQuote>> PrefetchStockQuotesAsync(
        IReadOnlyList<StockPosition> positions,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<(StockMarket Market, string Code), ExternalStockQuote>();

        if (_stockQuoteProvider is null)
        {
            return result;
        }

        var keys = positions
            .Select(position => (position.Market, position.Code))
            .Where(key => !string.IsNullOrWhiteSpace(key.Code))
            .Distinct()
            .ToList();

        if (keys.Count == 0)
        {
            return result;
        }

        using var gate = new SemaphoreSlim(4, 4);

        await Task.WhenAll(keys.Select(async key =>
        {
            await gate.WaitAsync(cancellationToken);

            try
            {
                var quote = await TryFetchAsync(
                    () => _stockQuoteProvider.GetLatestAsync(key.Market, key.Code, cancellationToken),
                    $"股票 {key.Code}",
                    cancellationToken);

                if (quote is not null)
                {
                    result[key] = quote;
                }
            }
            finally
            {
                gate.Release();
            }
        }));

        return result;
    }

    private async Task<T?> TryFetchAsync<T>(
        Func<Task<T>> fetch,
        string label,
        CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await fetch();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 预取失败不直接判定整项失败；后续串行刷新仍会按原重试策略再尝试并记录状态。
            _logger.LogDebug(exception, "行情预取失败，回退到串行刷新：{Label}", label);
            return null;
        }
    }

    private async Task<(AssetOperationResult<T> Result, int Attempts)> RefreshWithRetryAsync<T>(
        string label,
        Func<bool, Task<AssetOperationResult<T>>> refresh,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
        where T : class
    {
        var attempts = 0;
        var maxAttempts = Math.Clamp(retryCount, 0, 5) + 1;
        var usePrefetched = true;

        while (true)
        {
            attempts++;
            AssetOperationResult<T> result;

            try
            {
                result = await refresh(usePrefetched);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                result = AssetOperationResult<T>.Unavailable(exception.Message);
            }

            if (result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created)
            {
                return (result, attempts);
            }

            var error = string.Join(" ", result.Errors);

            if ((result.Status is AssetOperationStatus.Unavailable or AssetOperationStatus.Conflict)
                && attempts < maxAttempts)
            {
                // 仅在数据不可用时放弃预取结果并触发实时重拉；并发冲突可继续复用有效预取值。
                if (result.Status == AssetOperationStatus.Unavailable)
                {
                    usePrefetched = false;
                }

                _logger.LogWarning(
                    "{Label} 第 {Attempt}/{MaxAttempts} 次刷新失败，将重试：{Error}",
                    label,
                    attempts,
                    maxAttempts,
                    error);

                if (retryDelay > TimeSpan.Zero)
                {
                    await Task.Delay(retryDelay, cancellationToken);
                }

                continue;
            }

            _logger.LogWarning(
                "{Label} 刷新失败，已尝试 {Attempt} 次：{Error}",
                label,
                attempts,
                error);

            return (result, attempts);
        }
    }

    private static QuoteRefreshRunDto BuildRun(
        string trigger,
        QuoteRefreshScope scope,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        IReadOnlyList<QuoteRefreshItemDto> items,
        IReadOnlyList<string> errors)
    {
        var fundItems = items.Where(item => item.AssetType == "fund").ToList();
        var goldItems = items.Where(item => item.AssetType == "gold").ToList();
        var stockItems = items.Where(item => item.AssetType == "stock").ToList();

        return new QuoteRefreshRunDto(
            trigger,
            scope,
            startedAt,
            completedAt,
            Math.Max(0, (long)(completedAt - startedAt).TotalMilliseconds),
            fundItems.Count,
            fundItems.Count(item => item.Success),
            fundItems.Count(item => !item.Success),
            goldItems.Count,
            goldItems.Count(item => item.Success),
            goldItems.Count(item => !item.Success),
            stockItems.Count,
            stockItems.Count(item => item.Success),
            stockItems.Count(item => !item.Success),
            items.Count(item => item.Updated),
            items,
            errors.Distinct().ToList());
    }

    private string FundStatus(FundPosition position, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(position.Code))
        {
            return "missingCode";
        }

        if (!string.IsNullOrWhiteSpace(position.LastQuoteError))
        {
            return "failed";
        }

        if (position.LastQuoteAttemptAt is null)
        {
            return "never";
        }

        return position.NetValueDate < today.AddDays(-7) ? "stale" : "fresh";
    }

    private string GoldStatus(GoldHolding holding, DateOnly today)
    {
        if (!string.IsNullOrWhiteSpace(holding.LastQuoteError))
        {
            return "failed";
        }

        if (holding.LastQuoteAttemptAt is null)
        {
            return "never";
        }

        return holding.QuoteDate < today.AddDays(-7) ? "stale" : "fresh";
    }

    private string StockStatus(StockPosition position, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(position.Code))
        {
            return "missingCode";
        }

        if (!string.IsNullOrWhiteSpace(position.LastQuoteError))
        {
            return "failed";
        }

        if (position.LastQuoteAttemptAt is null)
        {
            return "never";
        }

        return position.PriceDate < today.AddDays(-7) ? "stale" : "fresh";
    }
}
