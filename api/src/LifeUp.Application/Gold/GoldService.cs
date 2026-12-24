using System.Runtime.ExceptionServices;
using LifeUp.Application.Mutations;
using LifeUp.Application.History;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Quotes;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Gold;

public sealed class GoldService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly DerivedReadCache? _cache;
    private readonly BusinessDateProvider _businessDateProvider;
    private readonly IGoldQuoteProvider? _quoteProvider;

    public GoldService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider)
        : this(ledgerRepository, businessDateProvider, null)
    {
    }

    public GoldService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider,
        IGoldQuoteProvider? quoteProvider,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _businessDateProvider = businessDateProvider;
        _cache = cache;
        _quoteProvider = quoteProvider;
    }

    public Task<GoldOverviewDto?> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var today = _businessDateProvider.Today;
        var cacheKey = $"gold-overview:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        return _cache is null
            ? BuildGoldOverviewAsync(today, cancellationToken)
            : _cache.GetOrCreateAsync(cacheKey, () => BuildGoldOverviewAsync(today, cancellationToken));
    }

    private async Task<GoldOverviewDto?> BuildGoldOverviewAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var replayData = await _ledgerRepository.GetReplayDataReadOnlyAsync(ledger.Id, cancellationToken);
        var holding = replayData.Gold;
        var transactions = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.AssetType == AssetType.Gold)
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .Take(200)
            .ToList();
        var averageCost = holding is not null && holding.Grams > 0
            ? decimal.Round(holding.Cost / holding.Grams, 2)
            : (decimal?)null;

        var replay = new LedgerReplayCalculator().Calculate(replayData, BusinessFact.From(replayData), today, currentDate: today);
        var arrivedPendingIds = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.GoldSellArrival
                && transaction.LinkedTransactionId is not null)
            .Select(transaction => transaction.LinkedTransactionId!.Value)
            .ToHashSet();
        var pendingArrivals = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.GoldSellPending
                && !arrivedPendingIds.Contains(transaction.Id) && transaction.BusinessDate <= today)
            .OrderBy(transaction => transaction.BusinessDate)
            .ThenBy(transaction => transaction.BusinessSequence)
            .Select(transaction => new PendingGoldArrivalDto(
                transaction.Id,
                transaction.Quantity ?? 0m,
                transaction.Amount,
                transaction.BusinessDate,
                transaction.Note))
            .ToList();
        var pendingArrivalAmount = pendingArrivals.Sum(item => item.Amount);
        // 自动行情刷新只用于估值；交易与持仓记录保留买卖、核对和手动报价。
        var activities = transactions
            .Where(transaction => transaction.Kind != AssetTransactionKind.GoldQuote
                || transaction.QuoteSource == "manual")
            .Select(Map)
            .ToList();

        var replayGold = replay.Gold;
        var quoteSource = holding is not null && replayGold?.Price == holding.Quote && replayGold.PriceDate == holding.QuoteDate
            ? replayGold.PriceSource
            : null;

        return new GoldOverviewDto(
            holding is not null,
            holding?.Grams ?? 0m,
            holding?.Cost ?? 0m,
            holding?.Quote ?? 0m,
            holding?.QuoteDate,
            (holding?.Value ?? 0m) + pendingArrivalAmount,
            averageCost,
            holding?.HoldingProfit ?? 0m,
            holding?.RealizedProfit ?? 0m,
            ledger.CashAccount?.Balance ?? 0m,
            activities,
            holding?.Version ?? 0,
            replay.Gold?.CanRebuild ?? true,
            replay.Gold?.Value is not null,
            pendingArrivalAmount,
            pendingArrivals,
            holding?.LastQuoteAttemptAt,
            holding?.LastQuoteSource,
            holding?.LastQuoteError,
            quoteSource);
    }

    public Task<AssetOperationResult<GoldMutationResultDto>> BuyAsync(BuyGoldRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "gold.buy", request.RequestId, request,
            () => BuyCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<GoldMutationResultDto>.Conflict,
            message => AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<GoldMutationResultDto>> BuyCoreAsync(
        BuyGoldRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);
        validationErrors.AddRange(AssetValidation.ValidateValueDate(
            request.QuoteDate,
            _businessDateProvider.Today));

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }



        try
        {
            var now = _businessDateProvider.UtcNow;
            var holding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);
            var isNewHolding = holding is null;
            var transaction = AssetTransaction.CreateGoldBuy(
                ledger.Id,
                request.Grams,
                request.Amount,
                request.Quote,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);

            holding ??= GoldHolding.Create(
                ledger.Id,
                0m,
                0m,
                request.Quote,
                request.QuoteDate,
                now);


            if (isNewHolding)
            {
                await _ledgerRepository.AddGoldHoldingAsync(holding, cancellationToken);
            }

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.BusinessDate, request.QuoteDate, null, cancellationToken);


            return AssetOperationResult<GoldMutationResultDto>.Created(
                MapResult(holding, ledger.CashAccount.Balance, transaction));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<GoldMutationResultDto>> SellAsync(SellGoldRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "gold.sell", request.RequestId, request,
            () => SellCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<GoldMutationResultDto>.Conflict,
            message => AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<GoldMutationResultDto>> SellCoreAsync(
        SellGoldRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }

        var holding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);

        if (holding is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(
                new[] { "尚未记录积存金持仓。" });
        }

        if (request.Settlement == GoldSellSettlement.PendingArrival && request.RelatedCashAdjustmentId is not null)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(
                new[] { "待到账卖出不产生现金变动，不能关联现金核对差额。" });
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = request.Settlement == GoldSellSettlement.PendingArrival
                ? AssetTransaction.CreateGoldSellPending(
                    ledger.Id,
                    request.Grams,
                    request.NetAmount,
                    request.BusinessDate,
                    request.Note,
                    request.RequestId,
                    now)
                : AssetTransaction.CreateGoldSell(
                    ledger.Id,
                    request.Grams,
                    request.NetAmount,
                    request.BusinessDate,
                    request.Note,
                    request.RequestId,
                    now);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                request.BusinessDate,
                null,
                request.Settlement == GoldSellSettlement.Received ? request.RelatedCashAdjustmentId : null,
                cancellationToken);


            return AssetOperationResult<GoldMutationResultDto>.Created(
                MapResult(holding, ledger.CashAccount.Balance, transaction));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<GoldMutationResultDto>> ArriveSellAsync(
        Guid pendingTransactionId,
        GoldSellArrivalRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "gold.sell.arrival",
            request.RequestId,
            new { TransactionId = pendingTransactionId, Request = request },
            () => ArriveSellCoreAsync(pendingTransactionId, request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<GoldMutationResultDto>.Conflict,
            message => AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<GoldMutationResultDto>> ArriveSellCoreAsync(
        Guid pendingTransactionId,
        GoldSellArrivalRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }

        var pending = await _ledgerRepository.GetAssetTransactionForUpdateAsync(
            ledger.Id,
            pendingTransactionId,
            cancellationToken);

        if (pending is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("积存金卖出待到账记录不存在。");
        }

        if (pending.Kind != AssetTransactionKind.GoldSellPending || pending.IsReversed)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "该记录不是有效的积存金卖出待到账。" });
        }

        if (request.BusinessDate < pending.BusinessDate)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "到账日期不能早于卖出日期。" });
        }

        if (request.Amount != pending.Amount)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "到账金额必须与待到账金额一致；如有差额，请先更正卖出记录。" });
        }

        var holding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);

        if (holding is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "尚未记录积存金持仓。" });
        }

        var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);

        if (replayData.Transactions.Any(transaction => !transaction.IsReversed
            && transaction.Kind == AssetTransactionKind.GoldSellArrival && transaction.LinkedTransactionId == pending.Id))
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "该笔积存金卖出已到账，不能重复收款。" });
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateGoldSellArrival(
                ledger.Id,
                pending.Id,
                request.Amount,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                request.BusinessDate,
                null,
                null,
                cancellationToken);

            return AssetOperationResult<GoldMutationResultDto>.Created(
                MapResult(holding, ledger.CashAccount.Balance, transaction));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<GoldQuoteRefreshDto>> RefreshQuoteAsync(
        CancellationToken cancellationToken,
        ExternalGoldQuote? prefetchedQuote = null)
    {
        return RefreshQuoteCoreAsync(prefetchedQuote, batch: null, prefetchError: null, cancellationToken);
    }

    internal async Task<AssetOperationResult<GoldQuoteRefreshDto>> RefreshQuoteCoreAsync(
        ExternalGoldQuote? prefetchedQuote,
        QuoteRefreshBatch? batch,
        ExceptionDispatchInfo? prefetchError,
        CancellationToken cancellationToken)
    {
        var ledger = batch?.Data.Ledger ?? await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldQuoteRefreshDto>.NotFound("账本尚未初始化。");
        }

        if (_quoteProvider is null && prefetchedQuote is null && prefetchError is null)
        {
            return AssetOperationResult<GoldQuoteRefreshDto>.Unavailable("未配置黄金参考行情服务。");
        }

        var holding = batch is null
            ? await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken)
            : batch.Data.Gold;
        var hadHolding = holding is not null;
        var now = _businessDateProvider.UtcNow;

        try
        {
            prefetchError?.Throw();
            var quote = prefetchedQuote ?? await _quoteProvider!.GetLatestAsync(cancellationToken);
            var dateErrors = AssetValidation.ValidateValueDate(quote.EffectiveDate, _businessDateProvider.Today);

            if (dateErrors.Count > 0 || quote.Quote <= 0)
            {
                throw new QuoteUnavailableException("行情服务返回的报价或有效日期无效。");
            }

            var latest = batch is null
                ? await _ledgerRepository.GetLatestPriceObservationAsync(
                    ledger.Id,
                    AssetType.Gold,
                    null,
                    cancellationToken)
                : batch.GetLatest(AssetType.Gold, null);
            var updated = latest is null
                || latest.Price != quote.Quote
                || latest.EffectiveDate != quote.EffectiveDate
                || latest.Source != quote.Source;
            var isNewHolding = holding is null;

            holding ??= GoldHolding.Create(ledger.Id, 0m, 0m, quote.Quote, quote.EffectiveDate, now);

            if (isNewHolding)
            {
                await _ledgerRepository.AddGoldHoldingAsync(holding, cancellationToken);
            }

            if (updated)
            {
                var transaction = AssetTransaction.CreateGoldQuote(
                    ledger.Id,
                    quote.Quote,
                    quote.EffectiveDate,
                    Guid.NewGuid(),
                    now,
                    quote.Source);

                if (batch is null)
                {
                    await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                        ledger,
                        transaction,
                        quote.EffectiveDate,
                        quote.EffectiveDate,
                        null,
                        cancellationToken);
                }
                else
                {
                    batch.AddQuote(transaction);
                }
            }

            holding.RecordQuoteSyncAttempt(now, quote.Source, null);

            if (updated)
            {
                // 报价没有变化时不推进账本版本，避免与计划执行抢版本号。
                ledger.Touch(now);
            }

            if (batch is null)
            {
                await _ledgerRepository.SaveQuoteChangesAsync(cancellationToken);
            }
            else
            {
                batch.HasChanges = true;
            }

            return AssetOperationResult<GoldQuoteRefreshDto>.Success(new GoldQuoteRefreshDto(
                updated,
                quote.Source,
                quote.Quote,
                quote.EffectiveDate,
                now,
                now,
                holding.Value,
                ledger.CashAccount?.Balance ?? 0m));
        }
        catch (Exception exception) when (exception is QuoteUnavailableException or HttpRequestException or TaskCanceledException
            or ArgumentException or InvalidOperationException or HistoryValidationException)
        {
            if (batch is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (holding is not null)
                {
                    holding.RecordQuoteSyncAttempt(now, null, Shorten(exception.Message));
                    batch.HasChanges = true;
                }

                return AssetOperationResult<GoldQuoteRefreshDto>.Unavailable(exception.Message);
            }

            // 先丢弃本次可能已暂存的新建持仓、行情交易或观察记录，避免失败状态下误提交脏数据。
            _ledgerRepository.DiscardChanges();

            if (hadHolding)
            {
                var trackedHolding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);

                if (trackedHolding is not null)
                {
                    trackedHolding.RecordQuoteSyncAttempt(now, null, Shorten(exception.Message));

                    try
                    {
                        await _ledgerRepository.SaveQuoteChangesAsync(cancellationToken);
                    }
                    catch (ConcurrencyConflictException)
                    {
                        _ledgerRepository.DiscardChanges();
                        // 报价本身没有取到，保存失败尝试时撞版本不应掩盖真正的行情错误。
                        return AssetOperationResult<GoldQuoteRefreshDto>.Unavailable(exception.Message);
                    }
                }
            }

            return AssetOperationResult<GoldQuoteRefreshDto>.Unavailable(exception.Message);
        }
        catch (ConcurrencyConflictException)
        {
            _ledgerRepository.DiscardChanges();
            return AssetOperationResult<GoldQuoteRefreshDto>.Conflict("数据已被其他操作修改，请刷新后重试。");
        }
    }

    private static string Shorten(string message)
    {
        return message.Length <= 300 ? message : message[..300];
    }

    public Task<AssetOperationResult<GoldMutationResultDto>> UpdateQuoteAsync(UpdateGoldQuoteRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "gold.quote", request.RequestId, request,
            () => UpdateQuoteCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<GoldMutationResultDto>.Conflict,
            message => AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<GoldMutationResultDto>> UpdateQuoteCoreAsync(
        UpdateGoldQuoteRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateValueDate(
            request.QuoteDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var holding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);
            var transaction = AssetTransaction.CreateGoldQuote(
                ledger.Id,
                request.Quote,
                request.QuoteDate,
                request.RequestId,
                now,
                "manual");

            if (holding is null)
            {
                holding = GoldHolding.Create(
                    ledger.Id,
                    0m,
                    0m,
                    request.Quote,
                    request.QuoteDate,
                    now);
                await _ledgerRepository.AddGoldHoldingAsync(holding, cancellationToken);
            }


            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.QuoteDate, request.QuoteDate, null, cancellationToken);
            holding.RecordQuoteSyncAttempt(now, "manual", null);


            return AssetOperationResult<GoldMutationResultDto>.Success(
                MapResult(holding, ledger.CashAccount.Balance, transaction));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<GoldMutationResultDto>> SaveHoldingAsync(SaveGoldHoldingRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "gold.holding", request.RequestId, request,
            () => SaveHoldingCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<GoldMutationResultDto>.Conflict,
            message => AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<GoldMutationResultDto>> SaveHoldingCoreAsync(
        SaveGoldHoldingRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateValueDate(
            request.QuoteDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }


        if (request.HoldingDate is null)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { "请提供持仓核对日期，行情日期不能替代持仓日期。" });
        }

        validationErrors = AssetValidation.ValidateBusinessDate(request.HoldingDate.Value, ledger.StartDate, _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(validationErrors);
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var holding = await _ledgerRepository.GetGoldHoldingForUpdateAsync(ledger.Id, cancellationToken);
            if (request.ExpectedVersion != (holding?.Version ?? 0))
            {
                return AssetOperationResult<GoldMutationResultDto>.Conflict("持仓已变化，请刷新后重新核对。");
            }

            var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);
            var hasHoldingFacts = replayData.Transactions
                .Any(item => item.AssetType == AssetType.Gold && item.Kind != AssetTransactionKind.GoldQuote);
            var transaction = AssetTransaction.CreateSnapshot(ledger.Id, null, AssetType.Gold,
                hasHoldingFacts ? AssetTransactionKind.GoldCorrection : AssetTransactionKind.GoldOpening,
                request.Grams, request.Cost, request.Quote, request.HoldingDate.Value, request.QuoteDate,
                request.Note, request.RequestId, now);

            if (holding is null)
            {
                holding = GoldHolding.Create(
                    ledger.Id,
                    request.Grams,
                    request.Cost,
                    request.Quote,
                    request.QuoteDate,
                    now);
                await _ledgerRepository.AddGoldHoldingAsync(holding, cancellationToken);
                replayData = replayData with { Gold = holding };
            }

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                request.HoldingDate!.Value,
                request.QuoteDate,
                null,
                cancellationToken,
                replayData: replayData);


            return AssetOperationResult<GoldMutationResultDto>.Success(
                MapResult(holding, ledger.CashAccount.Balance, transaction));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<GoldMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    private static GoldMutationResultDto MapResult(
        GoldHolding holding,
        decimal cashBalance,
        AssetTransaction transaction)
    {
        return new GoldMutationResultDto(
            holding.Grams,
            holding.Cost,
            holding.Quote,
            holding.QuoteDate,
            holding.Value,
            cashBalance,
            Map(transaction));
    }

    private static GoldActivityDto Map(AssetTransaction transaction)
    {
        var type = transaction.Kind switch
        {
            AssetTransactionKind.GoldBuy => GoldActivityType.Buy,
            AssetTransactionKind.GoldSell => GoldActivityType.Sell,
            AssetTransactionKind.GoldSellPending => GoldActivityType.SellPending,
            AssetTransactionKind.GoldSellArrival => GoldActivityType.SellArrival,
            AssetTransactionKind.GoldQuote => GoldActivityType.Quote,
            AssetTransactionKind.GoldOpening or AssetTransactionKind.GoldCorrection => GoldActivityType.Correction,
            _ => throw new InvalidOperationException("不是有效的积存金记录。")
        };

        return new GoldActivityDto(
            transaction.Id,
            type,
            transaction.Quantity,
            transaction.Amount,
            transaction.CashEffect,
            transaction.Price,
            transaction.BusinessDate,
            transaction.Note,
            transaction.CreatedAt);
    }
}
