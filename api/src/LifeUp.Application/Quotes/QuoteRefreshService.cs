using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.Gold;
using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Application.Stocks;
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
    private readonly StockCloseConfirmationCache _stockCloseCache;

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
        DerivedReadCache? cache = null,
        StockCloseConfirmationCache? stockCloseCache = null)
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
        _stockCloseCache = stockCloseCache ?? new StockCloseConfirmationCache();
    }

    public Task<QuoteRefreshRunDto?> RefreshAsync(
        QuoteRefreshScope scope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        return RefreshAsync(
            scope,
            trigger,
            retryCount,
            retryDelay,
            automatic: false,
            cancellationToken);
    }

    public Task<QuoteRefreshRunDto?> RefreshAsync(
        QuoteRefreshScope scope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        bool automatic,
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
            automatic,
            cancellationToken);
    }

    public Task<QuoteRefreshRunDto?> RefreshAsync(
        bool includeFunds,
        bool includeGold,
        bool includeStocks,
        QuoteRefreshScope? reportedScope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        return RefreshAsync(
            includeFunds,
            includeGold,
            includeStocks,
            reportedScope,
            trigger,
            retryCount,
            retryDelay,
            automatic: false,
            cancellationToken);
    }

    public async Task<QuoteRefreshRunDto?> RefreshAsync(
        bool includeFunds,
        bool includeGold,
        bool includeStocks,
        QuoteRefreshScope? reportedScope,
        string trigger,
        int retryCount,
        TimeSpan retryDelay,
        bool automatic,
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

        var coveredScopes = BuildCoveredScopes(includeFunds, includeGold, includeStocks);
        var effectiveScope = ResolveEffectiveScope(coveredScopes);
        var startedAt = _dates.UtcNow;
        var items = new List<QuoteRefreshItemDto>();
        var errors = new List<string>();
        var confirmedBuys = 0;
        var previousCloseChanged = false;

        try
        {
            IReadOnlyList<FundPosition> positions = includeFunds
                ? await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken)
                : [];
            var gold = includeGold
                ? await _ledgerRepository.GetGoldHoldingAsync(ledger.Id, cancellationToken)
                : null;
            IReadOnlyList<StockPosition> stocks = includeStocks
                ? await _ledgerRepository.GetStockPositionsAsync(ledger.Id, cancellationToken)
                : [];

            LedgerReplayData? readOnlyReplayData = null;

            if (automatic && (positions.Count > 0 || stocks.Count > 0))
            {
                var now = _dates.UtcNow;
                var today = _dates.Today;
                var calendar = TradingCalendar.Default;
                readOnlyReplayData = await _ledgerRepository.GetReplayDataReadOnlyAsync(ledger.Id, cancellationToken);
                var latestPrices = QuoteRefreshBatch.BuildLatestEffectivePrices(readOnlyReplayData, maxDate: today);

                positions = positions
                    .Where(position => AutomaticQuoteRefreshPolicy.ShouldRefreshFund(
                        position,
                        latestPrices.GetValueOrDefault((AssetType.Fund, (Guid?)position.Id)),
                        now,
                        today,
                        calendar))
                    .ToList();
                stocks = stocks
                    .Where(position => AutomaticQuoteRefreshPolicy.ShouldRefreshStock(
                        position,
                        latestPrices.GetValueOrDefault((AssetType.Stock, (Guid?)position.Id)),
                        now,
                        today,
                        calendar,
                        _stockCloseCache))
                    .ToList();
            }

            var priorFundErrors = positions.ToDictionary(
                position => position.Id,
                position => NormalizeError(position.LastQuoteError));
            var priorGoldError = NormalizeError(gold?.LastQuoteError);
            var priorStockState = stocks.ToDictionary(
                position => position.Id,
                position => new StockBaseline(
                    NormalizeError(position.LastQuoteError),
                    position.PreviousClose,
                    position.PreviousCloseDate));

            // 自动筛选先于任何外部请求；预取共享本批次去重结果与重试预算，避免失败后二次请求。
            var fundQuotesTask = PrefetchFundQuotesAsync(positions, retryCount, retryDelay, cancellationToken);
            var goldQuoteTask = gold is null || _goldQuoteProvider is null
                ? Task.FromResult<PrefetchedQuote<ExternalGoldQuote>?>(null)
                : FetchNullableAsync(
                    () => _goldQuoteProvider.GetLatestAsync(cancellationToken),
                    "积存金报价",
                    retryCount,
                    retryDelay,
                    cancellationToken);
            var stockQuotesTask = PrefetchStockQuotesAsync(stocks, retryCount, retryDelay, cancellationToken);

            await Task.WhenAll(fundQuotesTask, goldQuoteTask, stockQuotesTask);

            var fundQuotes = await fundQuotesTask;
            var goldQuote = await goldQuoteTask;
            var stockQuotes = await stockQuotesTask;

            _logger.LogInformation(
                "行情批量刷新开始：范围 {Scope}（覆盖 {CoveredScopes}），触发 {Trigger}，基金 {FundCount} 只，积存金 {HasGold}，股票 {StockCount} 只。",
                effectiveScope?.ToString() ?? reportedScope?.ToString() ?? "partial",
                string.Join(",", coveredScopes),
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
                    previousCloseChanged = HasPreviousCloseChanged(data.Stocks, priorStockState);
                }
                catch (Exception exception) when (exception is ConcurrencyConflictException or HistoryValidationException
                    or ArgumentException or InvalidOperationException)
                {
                    // A rejected batch commits nothing. Retry individually to retain per-item errors and progress.
                    _ledgerRepository.DiscardChanges();
                    items.Clear();
                    errors.Clear();
                    previousCloseChanged = false;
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
                                StatusChanged = false,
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
                    var prefetched = string.IsNullOrWhiteSpace(position.Code)
                        ? null
                        : fundQuotes.GetValueOrDefault(position.Code);
                    var (result, attempts) = await RefreshWithRetryAsync(
                        $"基金「{position.DisplayName}」",
                        prefetched is not null,
                        prefetched?.Attempts ?? 0,
                        () => _fundService.RefreshQuoteCoreAsync(
                            position.Id,
                            confirmDueBuys: false,
                            prefetched?.Quote,
                            batch,
                            prefetched?.Error,
                            cancellationToken),
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var priorError = priorFundErrors[position.Id];
                    var statusChanged = ComputeStatusChanged(result.Status, priorError, error);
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
                        error,
                        statusChanged);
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
                        goldQuote is not null,
                        goldQuote?.Attempts ?? 0,
                        () => _goldService.RefreshQuoteCoreAsync(
                            goldQuote?.Quote,
                            batch,
                            goldQuote?.Error,
                            cancellationToken),
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var statusChanged = ComputeStatusChanged(result.Status, priorGoldError, error);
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
                        error,
                        statusChanged);
                    items.Add(item);

                    if (!success)
                    {
                        errors.Add($"积存金报价：{error}");
                    }
                }

                foreach (var stock in stocks)
                {
                    var prefetched = stockQuotes.GetValueOrDefault((stock.Market, stock.Code));
                    string? persistedStockError = null;
                    var (result, attempts) = await RefreshWithRetryAsync(
                        $"股票「{stock.DisplayName}」",
                        prefetched is not null,
                        prefetched?.Attempts ?? 0,
                        () =>
                        {
                            persistedStockError = null;
                            return _stockService.RefreshQuoteCoreAsync(
                                stock.Id,
                                prefetched?.Quote,
                                batch,
                                prefetched?.Error,
                                _stockCloseCache,
                                value => persistedStockError = value,
                                cancellationToken);
                        },
                        retryCount,
                        retryDelay,
                        cancellationToken);
                    var success = result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created;
                    var error = success ? null : string.Join(" ", result.Errors);
                    var baseline = priorStockState[stock.Id];
                    var effectiveError = success ? NormalizeError(persistedStockError) : error;
                    var statusChanged = ComputeStatusChanged(result.Status, baseline.Error, effectiveError);

                    if (batch is null && success && result.Result is not null)
                    {
                        if (result.Result.PreviousClose != baseline.PreviousClose
                            || result.Result.PreviousCloseDate != baseline.PreviousCloseDate)
                        {
                            previousCloseChanged = true;
                        }
                    }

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
                        error,
                        statusChanged);
                    items.Add(item);

                    if (!success)
                    {
                        errors.Add($"{stock.DisplayName}：{error}");
                    }
                }
            }

            if (includeFunds)
            {
                confirmedBuys = await _fundService.ConfirmDueBuysAsync(committedData ?? readOnlyReplayData, cancellationToken);

                if (confirmedBuys > 0)
                {
                    _logger.LogInformation("行情刷新后自动确认基金买入 {Count} 笔。", confirmedBuys);
                }
            }

            var completedAt = _dates.UtcNow;
            var run = BuildRun(
                trigger,
                effectiveScope,
                coveredScopes,
                startedAt,
                completedAt,
                items,
                errors,
                confirmedBuys,
                previousCloseChanged);
            run = _monitor.Complete(run);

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
                effectiveScope,
                coveredScopes,
                startedAt,
                completedAt,
                items,
                errors.Concat([exception.Message]).ToList(),
                confirmedBuys,
                previousCloseChanged);
            _monitor.Complete(run);

            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogError(exception, "行情批量刷新失败：范围 {Scope}，触发 {Trigger}。", effectiveScope, trigger);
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
            _dates.UtcNow,
            snapshot.BusinessChangeVersion,
            snapshot.StatusChangeVersion);
    }

    private async Task<IReadOnlyList<QuoteStatusItemDto>> LoadStatusItemsAsync(
        DateOnly today,
        CancellationToken cancellationToken)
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

    private async Task<IReadOnlyDictionary<string, PrefetchedQuote<ExternalFundQuote>>> PrefetchFundQuotesAsync(
        IReadOnlyList<FundPosition> positions,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<string, PrefetchedQuote<ExternalFundQuote>>(StringComparer.Ordinal);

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
                result[code] = await FetchWithRetryAsync(
                    () => _fundQuoteProvider.GetLatestAsync(code, cancellationToken),
                    $"基金 {code}",
                    retryCount,
                    retryDelay,
                    cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }));

        return result;
    }

    private async Task<IReadOnlyDictionary<(StockMarket Market, string Code), PrefetchedQuote<ExternalStockQuote>>> PrefetchStockQuotesAsync(
        IReadOnlyList<StockPosition> positions,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<(StockMarket Market, string Code), PrefetchedQuote<ExternalStockQuote>>();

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
                result[key] = await FetchWithRetryAsync(
                    () => _stockQuoteProvider.GetLatestAsync(key.Market, key.Code, cancellationToken),
                    $"股票 {key.Code}",
                    retryCount,
                    retryDelay,
                    cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }));

        return result;
    }

    private async Task<PrefetchedQuote<T>?> FetchNullableAsync<T>(
        Func<Task<T>> fetch,
        string label,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
        where T : class
    {
        return await FetchWithRetryAsync(fetch, label, retryCount, retryDelay, cancellationToken);
    }

    private async Task<PrefetchedQuote<T>> FetchWithRetryAsync<T>(
        Func<Task<T>> fetch,
        string label,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
        where T : class
    {
        var attempts = 0;
        var maxAttempts = Math.Clamp(retryCount, 0, 5) + 1;

        while (true)
        {
            attempts++;

            try
            {
                var quote = await fetch();
                return new PrefetchedQuote<T>(quote, null, attempts);
            }
            catch (Exception exception) when (exception is not OperationCanceledException
                || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                var canRetry = exception is QuoteUnavailableException or HttpRequestException or TaskCanceledException;

                if (canRetry && attempts < maxAttempts)
                {
                    _logger.LogWarning(
                        "{Label} 第 {Attempt}/{MaxAttempts} 次预取失败，将重试：{Error}",
                        label,
                        attempts,
                        maxAttempts,
                        exception.Message);

                    if (retryDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(retryDelay, cancellationToken);
                    }

                    continue;
                }

                _logger.LogDebug(exception, "{Label} 预取失败，本批次不再重复请求外部源（已尝试 {Attempts} 次）。", label, attempts);
                return new PrefetchedQuote<T>(null, ExceptionDispatchInfo.Capture(exception), attempts);
            }
        }
    }

    private async Task<(AssetOperationResult<T> Result, int Attempts)> RefreshWithRetryAsync<T>(
        string label,
        bool hasPrefetchedResult,
        int prefetchAttempts,
        Func<Task<AssetOperationResult<T>>> refresh,
        int retryCount,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
        where T : class
    {
        var attempts = 0;
        var maxAttempts = Math.Clamp(retryCount, 0, 5) + 1;

        while (true)
        {
            attempts++;
            AssetOperationResult<T> result;

            try
            {
                result = await refresh();
            }
            catch (Exception exception) when (exception is not OperationCanceledException
                || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                result = AssetOperationResult<T>.Unavailable(exception.Message);
            }

            if (result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created)
            {
                var totalAttempts = hasPrefetchedResult
                    ? Math.Max(1, prefetchAttempts) + (attempts - 1)
                    : attempts;
                return (result, totalAttempts);
            }

            var error = string.Join(" ", result.Errors);
            var canRetry = hasPrefetchedResult
                ? result.Status == AssetOperationStatus.Conflict
                : result.Status is AssetOperationStatus.Unavailable or AssetOperationStatus.Conflict;

            if (canRetry && attempts < maxAttempts)
            {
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

            var reportedAttempts = hasPrefetchedResult
                ? Math.Max(1, prefetchAttempts) + (attempts - 1)
                : attempts;
            _logger.LogWarning(
                "{Label} 刷新失败，已尝试 {Attempt} 次：{Error}",
                label,
                reportedAttempts,
                error);

            return (result, reportedAttempts);
        }
    }

    private static IReadOnlyList<QuoteRefreshScope> BuildCoveredScopes(
        bool includeFunds,
        bool includeGold,
        bool includeStocks)
    {
        var scopes = new List<QuoteRefreshScope>(3);

        if (includeFunds)
        {
            scopes.Add(QuoteRefreshScope.Funds);
        }

        if (includeGold)
        {
            scopes.Add(QuoteRefreshScope.Gold);
        }

        if (includeStocks)
        {
            scopes.Add(QuoteRefreshScope.Stocks);
        }

        return scopes;
    }

    private static QuoteRefreshScope? ResolveEffectiveScope(IReadOnlyList<QuoteRefreshScope> coveredScopes)
    {
        return coveredScopes.Count switch
        {
            3 => QuoteRefreshScope.All,
            1 => coveredScopes[0],
            _ => null
        };
    }

    private static bool HasPreviousCloseChanged(
        IReadOnlyList<StockPosition> stocks,
        IReadOnlyDictionary<Guid, StockBaseline> priorStockState)
    {
        foreach (var stock in stocks)
        {
            if (priorStockState.TryGetValue(stock.Id, out var baseline))
            {
                if (stock.PreviousClose != baseline.PreviousClose
                    || stock.PreviousCloseDate != baseline.PreviousCloseDate)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ComputeStatusChanged(
        AssetOperationStatus status,
        string? priorError,
        string? rawError)
    {
        if (status is AssetOperationStatus.Success or AssetOperationStatus.Created or AssetOperationStatus.Unavailable)
        {
            return !string.Equals(priorError, NormalizeError(rawError), StringComparison.Ordinal);
        }

        return false;
    }

    private static string? NormalizeError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var trimmed = message.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300];
    }

    private static QuoteRefreshRunDto BuildRun(
        string trigger,
        QuoteRefreshScope? scope,
        IReadOnlyList<QuoteRefreshScope> coveredScopes,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        IReadOnlyList<QuoteRefreshItemDto> items,
        IReadOnlyList<string> errors,
        int confirmedBuys,
        bool previousCloseChanged)
    {
        var fundItems = items.Where(item => item.AssetType == "fund").ToList();
        var goldItems = items.Where(item => item.AssetType == "gold").ToList();
        var stockItems = items.Where(item => item.AssetType == "stock").ToList();
        var businessChanged = items.Any(item => item.Updated) || previousCloseChanged || confirmedBuys > 0;
        var statusChanged = items.Any(item => item.StatusChanged);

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
            errors.Distinct().ToList(),
            confirmedBuys,
            businessChanged,
            statusChanged,
            coveredScopes);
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

    private sealed record PrefetchedQuote<T>(
        T? Quote,
        ExceptionDispatchInfo? Error,
        int Attempts)
        where T : class;

    private sealed record StockBaseline(
        string? Error,
        decimal? PreviousClose,
        DateOnly? PreviousCloseDate);
}
