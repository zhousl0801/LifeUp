using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using LifeUp.Application.Mutations;
using LifeUp.Application.History;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Quotes;
using LifeUp.Application.Plans;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;

namespace LifeUp.Application.Funds;

public sealed class FundService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly DerivedReadCache? _cache;
    private readonly BusinessDateProvider _businessDateProvider;
    private readonly IFundQuoteProvider? _quoteProvider;

    public FundService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider)
        : this(ledgerRepository, businessDateProvider, null)
    {
    }

    public FundService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider,
        IFundQuoteProvider? quoteProvider,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _businessDateProvider = businessDateProvider;
        _cache = cache;
        _quoteProvider = quoteProvider;
    }

    public Task<FundOverviewDto?> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var today = _businessDateProvider.Today;
        var cacheKey = $"fund-overview:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        return _cache is null
            ? BuildFundOverviewAsync(today, cancellationToken)
            : _cache.GetOrCreateAsync(cacheKey, () => BuildFundOverviewAsync(today, cancellationToken));
    }

    private async Task<FundOverviewDto?> BuildFundOverviewAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var groups = await _ledgerRepository.GetFundGroupsReadOnlyAsync(ledger.Id, cancellationToken);
        var replayData = await _ledgerRepository.GetReplayDataReadOnlyAsync(ledger.Id, cancellationToken);
        var positions = replayData.Positions;
        var positionsById = positions.ToDictionary(position => position.Id);
        var transactions = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.AssetType == AssetType.Fund)
            .OrderByDescending(transaction => transaction.BusinessDate)
            .ThenByDescending(transaction => transaction.CreatedAt)
            .Take(200)
            .ToList();
        var positionNames = positions.ToDictionary(position => position.Id, position => position.DisplayName);
        var activities = transactions
            .Select(transaction => Map(transaction, positionNames))
            .ToList();

        var facts = BusinessFact.From(replayData);
        var replay = new LedgerReplayCalculator().Calculate(replayData, facts, today, currentDate: today);
        var confirmedPendingIds = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.FundBuyConfirm
                && transaction.LinkedTransactionId is not null)
            .Select(transaction => transaction.LinkedTransactionId!.Value)
            .ToHashSet();
        var pendingBuys = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.FundBuyPending
                && !confirmedPendingIds.Contains(transaction.Id) && transaction.BusinessDate <= today)
            .OrderBy(transaction => transaction.BusinessDate)
            .ThenBy(transaction => transaction.BusinessSequence)
            .Select(transaction => new PendingFundBuyDto(
                transaction.Id,
                transaction.FundPositionId ?? Guid.Empty,
                positionNames.GetValueOrDefault(transaction.FundPositionId ?? Guid.Empty) ?? transaction.Subject ?? "基金",
                transaction.Amount,
                transaction.BusinessDate,
                transaction.Note,
                transaction.Fee,
                GetFundTradeDate(transaction),
                GetConfirmationDate(
                    GetFundTradeDate(transaction),
                    transaction.ConfirmationDelayDays,
                    ResolveTradingScope(positionsById.GetValueOrDefault(transaction.FundPositionId ?? Guid.Empty))),
                CanCancel(transaction)))
            .ToList();
        var pendingAmount = pendingBuys.Sum(item => item.Amount);
        var sellConfirms = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.FundSellConfirm
                && transaction.LinkedTransactionId is not null)
            .ToList();
        var confirmedApplyIds = sellConfirms.Select(transaction => transaction.LinkedTransactionId!.Value).ToHashSet();
        var sellApplications = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.FundSellApply
                && !confirmedApplyIds.Contains(transaction.Id) && transaction.BusinessDate <= today)
            .OrderBy(transaction => transaction.BusinessDate)
            .ThenBy(transaction => transaction.BusinessSequence)
            .Select(transaction => new PendingFundSellDto(
                transaction.Id,
                transaction.FundPositionId ?? Guid.Empty,
                positionNames.GetValueOrDefault(transaction.FundPositionId ?? Guid.Empty) ?? transaction.Subject ?? "基金",
                transaction.Quantity ?? 0m,
                transaction.BusinessDate,
                transaction.Note,
                CanCancel(transaction)))
            .ToList();
        var arrivedConfirmIds = replayData.Transactions
            .Where(transaction => !transaction.IsReversed && transaction.Kind == AssetTransactionKind.FundSellArrival
                && transaction.LinkedTransactionId is not null)
            .Select(transaction => transaction.LinkedTransactionId!.Value)
            .ToHashSet();
        var pendingArrivals = sellConfirms
            .Where(transaction => !arrivedConfirmIds.Contains(transaction.Id)
                && transaction.BusinessDate <= today)
            .OrderBy(transaction => transaction.BusinessDate)
            .ThenBy(transaction => transaction.BusinessSequence)
            .Select(transaction => new PendingFundArrivalDto(
                transaction.Id,
                transaction.FundPositionId ?? Guid.Empty,
                positionNames.GetValueOrDefault(transaction.FundPositionId ?? Guid.Empty) ?? transaction.Subject ?? "基金",
                transaction.Quantity ?? 0m,
                transaction.Amount,
                transaction.BusinessDate,
                transaction.Note))
            .ToList();
        var pendingArrivalAmount = pendingArrivals.Sum(item => item.Amount);
        var groupNames = groups.ToDictionary(group => group.Id, group => group.Name);
        var replayStates = replay.Funds
            .Where(item => item.PositionId is not null)
            .ToDictionary(item => item.PositionId!.Value);
        var dailyProfits = FundPortfolioCalculator.CalculateDailyProfits(
            replayData,
            facts,
            positions,
            today,
            ledger.StartDate);
        var mappedPositions = positions.Select(position =>
        {
            var state = replayStates[position.Id];
            var daily = dailyProfits.GetValueOrDefault(position.Id);
            return Map(position) with
            {
                HistoryConfirmed = state.CanRebuild,
                HasEffectiveQuote = state.Value is not null,
                GroupId = position.FundGroupId,
                GroupName = position.FundGroupId is null
                    ? null
                    : groupNames.GetValueOrDefault(position.FundGroupId.Value),
                DailyProfit = daily.Profit ?? 0m,
                DailyProfitRate = daily.Profit is null ? null : FundPortfolioCalculator.DailyProfitRate(daily.Profit.Value, position.Value),
                HasDailyProfit = daily.Profit is not null,
                DailyProfitDate = daily.Date
            };
        }).ToList();
        var funds = FundPortfolioCalculator.BuildFundSummaries(positions, pendingBuys, pendingArrivals, replayStates, groupNames, dailyProfits);
        var groupSummaries = FundPortfolioCalculator.BuildGroupSummaries(groups, funds);

        return new FundOverviewDto(
            positions.Sum(position => position.Value) + replay.Funds.Sum(item => item.PendingValue) + pendingArrivalAmount,
            positions.Sum(position => position.Cost),
            positions.Sum(position => position.HoldingProfit),
            positions.Sum(position => position.TotalRealizedProfit),
            ledger.CashAccount?.Balance ?? 0m,
            mappedPositions,
            activities,
            replay.Funds.All(item => item.CanRebuild),
            replay.Funds.All(item => item.Value is not null),
            pendingAmount,
            pendingBuys,
            pendingArrivalAmount,
            sellApplications,
            pendingArrivals,
            groupSummaries,
            funds);
    }

    public async Task<IReadOnlyList<FundSearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (_quoteProvider is null || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var results = await _quoteProvider.SearchAsync(query, cancellationToken);

        return results
            .Select(item => new FundSearchResultDto(
                item.Code,
                item.Name,
                item.BaseName,
                item.ShareClass,
                item.FundType,
                item.IsQdii,
                item.ConfirmationDelayDays))
            .ToList();
    }

    public Task<AssetOperationResult<FundMutationResultDto>> CreatePositionAsync(CreateFundPositionRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.opening", request.RequestId, request,
            () => CreatePositionCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> CreatePositionCoreAsync(
        CreateFundPositionRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        if (_quoteProvider is null || string.IsNullOrWhiteSpace(request.Code))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请填写基金代码，并确保行情服务可用；持仓净值只能从数据源获取。" });
        }

        if (request.HoldingDate is null)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请提供起始持仓日期，行情日期不能替代持仓日期。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(request.HoldingDate.Value, ledger.StartDate, _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var quote = await _quoteProvider.GetLatestAsync(request.Code, cancellationToken);
            validationErrors = AssetValidation.ValidateValueDate(quote.EffectiveDate, _businessDateProvider.Today);
            if (validationErrors.Count > 0 || quote.NetValue <= 0)
            {
                return AssetOperationResult<FundMutationResultDto>.Unavailable("行情源返回的最新净值无效。");
            }

            var position = FundPosition.Create(
                ledger.Id,
                request.Name,
                request.Code,
                request.ShareClass,
                request.Platform,
                request.Shares,
                request.Cost,
                quote.NetValue,
                quote.EffectiveDate,
                now,
                request.ConfirmationDelayDays,
                request.PriorRealizedProfit);
            var transaction = AssetTransaction.CreateFundOpening(
                ledger.Id,
                position.Id,
                request.Shares,
                request.Cost,
                quote.NetValue,
                position.DisplayName,
                quote.EffectiveDate,
                request.Note,
                request.RequestId,
                now,
                quote.Source);

            position.RecordQuoteSyncAttempt(now, quote.Source, null);

            await _ledgerRepository.AddFundPositionAsync(position, cancellationToken);
            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.HoldingDate!.Value, quote.EffectiveDate, null, cancellationToken);


            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (QuoteUnavailableException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Unavailable(exception.Message);
        }
        catch (HttpRequestException)
        {
            return AssetOperationResult<FundMutationResultDto>.Unavailable("基金行情数据源暂不可用，未创建持仓。");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AssetOperationResult<FundMutationResultDto>.Unavailable("基金行情数据源请求超时，未创建持仓。");
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> BuyAsync(BuyFundRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.buy", request.RequestId, request,
            () => BuyCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> BuyCoreAsync(
        BuyFundRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }


        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(
            ledger.Id,
            request.PositionId,
            cancellationToken);

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        if (string.IsNullOrWhiteSpace(position.Code))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该基金未设置基金代码，无法按数据源净值自动确认份额。" });
        }

        if (request.TradeDate is DateOnly requestedTradeDate)
        {
            if (requestedTradeDate < request.BusinessDate)
            {
                return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "T 日不能早于下单日期。" });
            }

            if (requestedTradeDate > _businessDateProvider.Today.AddDays(10))
            {
                return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "T 日不能晚于今天 10 天以上。" });
            }
        }


        try
        {
            var now = _businessDateProvider.UtcNow;
            var tradingScope = ResolveTradingScope(position);
            var tradeDate = request.TradeDate ?? ResolveBuyTradeDate(request.BusinessDate, request.OrderTime, now, tradingScope);
            var transaction = AssetTransaction.CreateFundBuyPending(
                ledger.Id,
                position.Id,
                request.Amount,
                position.DisplayName,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now,
                request.Fee,
                position.ConfirmationDelayDays,
                tradeDate);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.BusinessDate, null, null, cancellationToken);


            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> ConfirmBuyAsync(
        Guid transactionId,
        ConfirmFundBuyRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.buy.confirm",
            request.RequestId,
            new { TransactionId = transactionId, Request = request },
            () => ConfirmBuyCoreAsync(transactionId, request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> ConfirmBuyCoreAsync(
        Guid transactionId,
        ConfirmFundBuyRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);
        validationErrors.AddRange(AssetValidation.ValidateValueDate(
            request.NetValueDate,
            _businessDateProvider.Today));

        if (request.NetValueDate > request.BusinessDate)
        {
            validationErrors.Add("净值日期不能晚于确认日期。");
        }

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }

        var pending = await _ledgerRepository.GetAssetTransactionForUpdateAsync(
            ledger.Id,
            transactionId,
            cancellationToken);

        if (pending is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("买入待确认记录不存在。");
        }

        if (pending.Kind != AssetTransactionKind.FundBuyPending || pending.IsReversed)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该记录不是有效的买入待确认。" });
        }

        if (request.Fee < 0m || request.Fee >= pending.Amount)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "确认申购费不能为负，且必须小于扣款金额。" });
        }

        if (request.BusinessDate < pending.BusinessDate)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "确认日期不能早于买入日期。" });
        }

        if (pending.FundPositionId is not Guid positionId)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "待确认买入缺少基金持仓。" });
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(
            ledger.Id,
            positionId,
            cancellationToken);

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);

        if (replayData.Transactions.Any(transaction => !transaction.IsReversed
            && transaction.Kind == AssetTransactionKind.FundBuyConfirm && transaction.LinkedTransactionId == pending.Id))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该买入待确认已确认，不能重复结转。" });
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateFundBuyConfirm(
                ledger.Id,
                position.Id,
                pending.Id,
                request.Shares,
                pending.Amount,
                request.NetValue,
                request.Fee,
                position.DisplayName,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                request.BusinessDate,
                request.NetValueDate,
                null,
                cancellationToken,
                replayData);

            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> ApplySellAsync(SellFundRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.sell.apply", request.RequestId, request,
            () => ApplySellCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> ApplySellCoreAsync(
        SellFundRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(
            ledger.Id,
            request.PositionId,
            cancellationToken);

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateFundSellApply(
                ledger.Id,
                position.Id,
                request.Shares,
                position.DisplayName,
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

            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> ConfirmSellAsync(
        Guid applyTransactionId,
        ConfirmFundSellRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.sell.confirm",
            request.RequestId,
            new { TransactionId = applyTransactionId, Request = request },
            () => ConfirmSellCoreAsync(applyTransactionId, request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> ConfirmSellCoreAsync(
        Guid applyTransactionId,
        ConfirmFundSellRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);
        validationErrors.AddRange(AssetValidation.ValidateValueDate(
            request.NetValueDate,
            _businessDateProvider.Today));

        if (request.NetValueDate > request.BusinessDate)
        {
            validationErrors.Add("净值日期不能晚于确认日期。");
        }

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }

        var apply = await _ledgerRepository.GetAssetTransactionForUpdateAsync(
            ledger.Id,
            applyTransactionId,
            cancellationToken);

        if (apply is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("赎回申请记录不存在。");
        }

        if (apply.Kind != AssetTransactionKind.FundSellApply || apply.IsReversed)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该记录不是有效的赎回申请。" });
        }

        if (request.BusinessDate < apply.BusinessDate)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "确认日期不能早于申请日期。" });
        }

        if (request.Shares > (apply.Quantity ?? 0m))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "确认份额不能超过申请赎回份额。" });
        }

        if (apply.FundPositionId is not Guid positionId)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "赎回申请缺少基金持仓。" });
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(
            ledger.Id,
            positionId,
            cancellationToken);

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);

        if (replayData.Transactions.Any(transaction => !transaction.IsReversed
            && transaction.Kind == AssetTransactionKind.FundSellConfirm && transaction.LinkedTransactionId == apply.Id))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该赎回申请已确认，不能重复结转。" });
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateFundSellConfirm(
                ledger.Id,
                position.Id,
                apply.Id,
                request.Shares,
                request.NetValue,
                request.NetAmount,
                request.Fee,
                position.DisplayName,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                request.BusinessDate,
                request.NetValueDate,
                null,
                cancellationToken,
                replayData);

            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> ArriveSellAsync(
        Guid confirmTransactionId,
        FundSellArrivalRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.sell.arrival",
            request.RequestId,
            new { TransactionId = confirmTransactionId, Request = request },
            () => ArriveSellCoreAsync(confirmTransactionId, request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> ArriveSellCoreAsync(
        Guid confirmTransactionId,
        FundSellArrivalRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(validationErrors);
        }

        var confirm = await _ledgerRepository.GetAssetTransactionForUpdateAsync(
            ledger.Id,
            confirmTransactionId,
            cancellationToken);

        if (confirm is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("赎回确认记录不存在。");
        }

        if (confirm.Kind != AssetTransactionKind.FundSellConfirm || confirm.IsReversed)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该记录不是有效的赎回确认。" });
        }

        if (request.BusinessDate < confirm.BusinessDate)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "到账日期不能早于确认日期。" });
        }

        if (request.Amount != confirm.Amount)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "到账金额必须与待到账金额一致；如有差额，请先更正赎回确认。" });
        }

        if (confirm.FundPositionId is not Guid positionId)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "赎回确认缺少基金持仓。" });
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(
            ledger.Id,
            positionId,
            cancellationToken);

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);

        if (replayData.Transactions.Any(transaction => !transaction.IsReversed
            && transaction.Kind == AssetTransactionKind.FundSellArrival && transaction.LinkedTransactionId == confirm.Id))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该赎回确认已到账，不能重复收款。" });
        }

        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateFundSellArrival(
                ledger.Id,
                position.Id,
                confirm.Id,
                request.Amount,
                position.DisplayName,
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
                cancellationToken,
                replayData);

            return AssetOperationResult<FundMutationResultDto>.Created(
                new FundMutationResultDto(
                    Map(position),
                    ledger.CashAccount.Balance,
                    Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundQuoteRefreshDto>> RefreshQuoteAsync(
        Guid positionId,
        CancellationToken cancellationToken,
        bool confirmDueBuys = true,
        ExternalFundQuote? prefetchedQuote = null)
    {
        return RefreshQuoteCoreAsync(positionId, confirmDueBuys, prefetchedQuote, batch: null, prefetchError: null, cancellationToken);
    }

    internal async Task<AssetOperationResult<FundQuoteRefreshDto>> RefreshQuoteCoreAsync(
        Guid positionId,
        bool confirmDueBuys,
        ExternalFundQuote? prefetchedQuote,
        QuoteRefreshBatch? batch,
        ExceptionDispatchInfo? prefetchError,
        CancellationToken cancellationToken)
    {
        var ledger = batch?.Data.Ledger ?? await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<FundQuoteRefreshDto>.NotFound("账本尚未初始化。");
        }

        var position = batch is null
            ? await _ledgerRepository.GetFundPositionForUpdateAsync(ledger.Id, positionId, cancellationToken)
            : batch.Data.Positions.SingleOrDefault(item => item.Id == positionId);

        if (position is null)
        {
            return AssetOperationResult<FundQuoteRefreshDto>.NotFound("基金持仓不存在。");
        }

        if (_quoteProvider is null && prefetchedQuote is null && prefetchError is null)
        {
            return AssetOperationResult<FundQuoteRefreshDto>.Unavailable("未配置基金净值行情服务。");
        }

        if (string.IsNullOrWhiteSpace(position.Code))
        {
            return AssetOperationResult<FundQuoteRefreshDto>.Invalid(new[] { "该基金未填写基金代码，无法获取净值。" });
        }

        var now = _businessDateProvider.UtcNow;

        try
        {
            prefetchError?.Throw();
            var quote = prefetchedQuote ?? await _quoteProvider!.GetLatestAsync(position.Code, cancellationToken);
            var dateErrors = AssetValidation.ValidateValueDate(quote.EffectiveDate, _businessDateProvider.Today);

            if (dateErrors.Count > 0 || quote.NetValue <= 0)
            {
                throw new QuoteUnavailableException("行情服务返回的净值或有效日期无效。");
            }

            var latest = batch is null
                ? await _ledgerRepository.GetLatestPriceObservationAsync(
                    ledger.Id,
                    AssetType.Fund,
                    position.Id,
                    cancellationToken)
                : batch.GetLatest(AssetType.Fund, position.Id);
            var hasNewerEffectivePrice = latest is not null && latest.EffectiveDate > quote.EffectiveDate;
            var updated = !hasNewerEffectivePrice && (latest is null
                || latest.Price != quote.NetValue
                || latest.EffectiveDate != quote.EffectiveDate
                || latest.Source != quote.Source);

            if (updated)
            {
                var transaction = AssetTransaction.CreateFundQuote(
                    ledger.Id,
                    position.Id,
                    quote.NetValue,
                    position.DisplayName,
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

            // 若已有更新日期的有效估值（如手工较新估值），不将持仓来源元数据误改写为旧日期外部源。
            var recordedSource = hasNewerEffectivePrice ? latest!.Source : quote.Source;
            position.RecordQuoteSyncAttempt(now, recordedSource, null);

            if (updated)
            {
                // 净值没有变化时不推进账本版本：定时刷新与计划执行并发时，多余的版本变化会让交易保存失败。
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

            if (confirmDueBuys)
            {
                await ConfirmDueBuysAsync(cancellationToken);
            }

            return AssetOperationResult<FundQuoteRefreshDto>.Success(new FundQuoteRefreshDto(
                Map(position),
                updated,
                recordedSource,
                hasNewerEffectivePrice ? position.NetValue : quote.NetValue,
                hasNewerEffectivePrice ? position.NetValueDate : quote.EffectiveDate,
                now,
                now));
        }
        catch (Exception exception) when (exception is QuoteUnavailableException or HttpRequestException or TaskCanceledException
            or ArgumentException or InvalidOperationException or HistoryValidationException)
        {
            if (batch is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                position.RecordQuoteSyncAttempt(now, null, Shorten(exception.Message));
                batch.HasChanges = true;

                return AssetOperationResult<FundQuoteRefreshDto>.Unavailable(exception.Message);
            }

            // 先丢弃本次可能已暂存的行情交易与观察记录，避免失败状态下误提交脏数据。
            _ledgerRepository.DiscardChanges();
            var trackedPosition = await _ledgerRepository.GetFundPositionForUpdateAsync(ledger.Id, positionId, cancellationToken);

            if (trackedPosition is not null)
            {
                trackedPosition.RecordQuoteSyncAttempt(now, null, Shorten(exception.Message));

                try
                {
                    await _ledgerRepository.SaveQuoteChangesAsync(cancellationToken);
                }
                catch (ConcurrencyConflictException)
                {
                    _ledgerRepository.DiscardChanges();
                    return AssetOperationResult<FundQuoteRefreshDto>.Conflict("数据已被其他操作修改，请刷新后重试。");
                }
            }

            return AssetOperationResult<FundQuoteRefreshDto>.Unavailable(exception.Message);
        }
        catch (ConcurrencyConflictException)
        {
            _ledgerRepository.DiscardChanges();
            return AssetOperationResult<FundQuoteRefreshDto>.Conflict("数据已被其他操作修改，请刷新后重试。");
        }
    }

    public Task<int> ConfirmDueBuysAsync(CancellationToken cancellationToken)
    {
        return ConfirmDueBuysAsync(null, cancellationToken);
    }

    internal async Task<int> ConfirmDueBuysAsync(LedgerReplayData? replayData, CancellationToken cancellationToken)
    {
        if (_quoteProvider is null)
        {
            return 0;
        }

        if (replayData is null)
        {
            var ledger = await _ledgerRepository.GetAsync(cancellationToken);
            if (ledger is null)
            {
                return 0;
            }

            replayData = await _ledgerRepository.GetReplayDataReadOnlyAsync(ledger.Id, cancellationToken);
        }

        var confirmedIds = replayData.Transactions
            .Where(transaction => !transaction.IsReversed
                && transaction.Kind == AssetTransactionKind.FundBuyConfirm
                && transaction.LinkedTransactionId is not null)
            .Select(transaction => transaction.LinkedTransactionId!.Value)
            .ToHashSet();
        var positions = replayData.Positions.ToDictionary(position => position.Id);
        var pending = replayData.Transactions
            .Where(transaction => !transaction.IsReversed
                && transaction.Kind == AssetTransactionKind.FundBuyPending
                && !confirmedIds.Contains(transaction.Id))
            .OrderBy(transaction => transaction.BusinessDate)
            .ThenBy(transaction => transaction.BusinessSequence)
            .ToList();
        var dueBuys = new List<(AssetTransaction Transaction, string Code, DateOnly TradeDate, DateOnly ConfirmationDate)>();
        var today = _businessDateProvider.Today;

        foreach (var transaction in pending)
        {
            var tradeDate = GetFundTradeDate(transaction);
            if (transaction.FundPositionId is not Guid positionId
                || !positions.TryGetValue(positionId, out var position)
                || string.IsNullOrWhiteSpace(position.Code))
            {
                continue;
            }

            var confirmationDate = GetConfirmationDate(
                tradeDate,
                transaction.ConfirmationDelayDays,
                ResolveTradingScope(position));

            if (today < confirmationDate)
            {
                continue;
            }

            dueBuys.Add((transaction, position.Code, tradeDate, confirmationDate));
        }

        using var gate = new SemaphoreSlim(4, 4);
        var quotes = dueBuys.Select(buy => (buy.Code, buy.TradeDate))
            .Distinct()
            .ToDictionary(key => key, key => FetchQuoteAsync(key.Code, key.TradeDate));
        await Task.WhenAll(quotes.Values);

        var confirmedCount = 0;
        foreach (var (transaction, code, tradeDate, confirmationDate) in dueBuys)
        {
            var quote = await quotes[(code, tradeDate)];
            if (quote is null)
            {
                continue;
            }

            try
            {
                var shares = decimal.Round((transaction.Amount - transaction.Fee) / quote.NetValue, 4, MidpointRounding.ToZero);
                if (shares <= 0m || quote.EffectiveDate != tradeDate)
                {
                    continue;
                }

                var result = await ConfirmBuyAsync(transaction.Id, new ConfirmFundBuyRequest(
                    shares,
                    quote.NetValue,
                    quote.EffectiveDate,
                    transaction.Fee,
                    confirmationDate,
                    "行情自动确认",
                    AutoConfirmRequestId(transaction.Id)), cancellationToken);
                if (result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success)
                {
                    confirmedCount++;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                && (exception is QuoteUnavailableException or HttpRequestException or TaskCanceledException))
            {
                // Historical NAV may be delayed by the data source; the next refresh retries it.
            }
        }

        return confirmedCount;

        async Task<ExternalFundQuote?> FetchQuoteAsync(string code, DateOnly tradeDate)
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await _quoteProvider.GetForDateAsync(code, tradeDate, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                && (exception is QuoteUnavailableException or HttpRequestException or TaskCanceledException))
            {
                // Historical NAV may be delayed by the data source; the next refresh retries it.
                return null;
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public Task<AssetOperationResult<FundMutationResultDto>> CancelPendingAsync(
        Guid transactionId,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.pending.cancel",
            requestId,
            new { TransactionId = transactionId },
            () => CancelPendingCoreAsync(transactionId, cancellationToken),
            result => result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> CancelPendingCoreAsync(
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);
        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        var transaction = await _ledgerRepository.GetAssetTransactionForUpdateAsync(ledger.Id, transactionId, cancellationToken);
        if (transaction is null || transaction.IsReversed
            || transaction.Kind is not (AssetTransactionKind.FundBuyPending or AssetTransactionKind.FundSellApply))
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("待处理基金交易不存在或已处理。");
        }

        if (!CanCancel(transaction))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "基金交易仅在北京时间 15:00 前可撤销。" });
        }

        var replayData = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);
        if (replayData.Transactions.Any(item => !item.IsReversed
            && (item.Kind is AssetTransactionKind.FundBuyConfirm or AssetTransactionKind.FundSellConfirm)
            && item.LinkedTransactionId == transaction.Id))
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { "该申请已确认，不能撤销。" });
        }

        transaction.Reverse();
        await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).RebuildAsync(ledger.Id, transaction.Id, cancellationToken);
        var positionName = transaction.Subject ?? "基金";
        var position = transaction.FundPositionId is Guid positionId
            ? await _ledgerRepository.GetFundPositionForUpdateAsync(ledger.Id, positionId, cancellationToken)
            : null;

        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        return AssetOperationResult<FundMutationResultDto>.Success(new FundMutationResultDto(
            Map(position),
            ledger.CashAccount?.Balance ?? 0m,
            Map(transaction, position?.DisplayName ?? positionName)));
    }

    public Task<AssetOperationResult<FundMutationResultDto>> CorrectSharesAsync(
        CorrectFundSharesRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.shares.correct",
            request.RequestId,
            request,
            () => CorrectSharesCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundMutationResultDto>.Conflict,
            message => AssetOperationResult<FundMutationResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundMutationResultDto>> CorrectSharesCoreAsync(
        CorrectFundSharesRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);
        if (ledger is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("账本尚未初始化。");
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(ledger.Id, request.PositionId, cancellationToken);
        if (position is null)
        {
            return AssetOperationResult<FundMutationResultDto>.NotFound("基金持仓不存在。");
        }

        var cost = request.Shares == 0m ? 0m : request.Cost ?? position.Cost;

        if (cost < 0m || decimal.Round(cost, 2) != cost)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(["持仓成本不能为负，最多两位小数。"]);
        }

        try
        {
            var transaction = AssetTransaction.CreateSnapshot(
                ledger.Id,
                position.Id,
                AssetType.Fund,
                AssetTransactionKind.FundCorrection,
                request.Shares,
                cost,
                null,
                _businessDateProvider.Today,
                null,
                request.Note ?? "持仓份额核对",
                request.RequestId,
                _businessDateProvider.UtcNow);
            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                ledger,
                transaction,
                _businessDateProvider.Today,
                null,
                null,
                cancellationToken);

            return AssetOperationResult<FundMutationResultDto>.Success(new FundMutationResultDto(
                Map(position),
                ledger.CashAccount?.Balance ?? 0m,
                Map(transaction, position.DisplayName)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<FundMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<FundPositionDto>> SetPriorRealizedProfitAsync(
        Guid positionId,
        SetPriorRealizedProfitRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "fund.prior-profit.set",
            request.RequestId,
            new { PositionId = positionId, Request = request },
            () => SetPriorRealizedProfitCoreAsync(positionId, request, cancellationToken),
            result => result.Status is AssetOperationStatus.Success or AssetOperationStatus.Created,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<FundPositionDto>.Conflict,
            message => AssetOperationResult<FundPositionDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<FundPositionDto>> SetPriorRealizedProfitCoreAsync(
        Guid positionId,
        SetPriorRealizedProfitRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);
        if (ledger is null)
        {
            return AssetOperationResult<FundPositionDto>.NotFound("账本尚未初始化。");
        }

        var position = await _ledgerRepository.GetFundPositionForUpdateAsync(ledger.Id, positionId, cancellationToken);
        if (position is null)
        {
            return AssetOperationResult<FundPositionDto>.NotFound("基金持仓不存在。");
        }

        try
        {
            position.SetPriorRealizedProfit(request.Amount, _businessDateProvider.UtcNow);
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<FundPositionDto>.Invalid(new[] { exception.Message });
        }

        return AssetOperationResult<FundPositionDto>.Success(Map(position));
    }

    private static string Shorten(string message)
    {
        return message.Length <= 300 ? message : message[..300];
    }

    private static AutoPlanTradingScope ResolveTradingScope(FundPosition? position)
    {
        return position is not null && FundProfileRules.IsQdii(position.Name, null)
            ? AutoPlanTradingScope.ThreeMarkets
            : AutoPlanTradingScope.China;
    }

    private DateOnly ResolveBuyTradeDate(
        DateOnly requestedDate,
        TimeOnly? orderTime,
        DateTimeOffset now,
        AutoPlanTradingScope tradingScope)
    {
        // 计划执行可能晚于到期时刻，T 日要按计划的下单时间算，不能按实际补跑时刻算。
        // 到期日不是交易日时，15:00 截止没有意义，直接顺延到下一个交易日。
        if (orderTime is TimeOnly scheduledTime)
        {
            if (!TradingCalendar.Default.IsTradingDay(requestedDate, tradingScope))
            {
                return TradingCalendar.Default.NextTradingDay(requestedDate.AddDays(-1), tradingScope);
            }

            return scheduledTime < new TimeOnly(15, 0)
                ? requestedDate
                : TradingCalendar.Default.NextTradingDay(requestedDate, tradingScope);
        }

        var today = _businessDateProvider.Today;

        if (requestedDate != today)
        {
            return TradingCalendar.Default.IsTradingDay(requestedDate, tradingScope)
                ? requestedDate
                : TradingCalendar.Default.NextTradingDay(requestedDate.AddDays(-1), tradingScope);
        }

        if (!TradingCalendar.Default.IsTradingDay(today, tradingScope))
        {
            return TradingCalendar.Default.NextTradingDay(today.AddDays(-1), tradingScope);
        }

        return now >= _businessDateProvider.ToBusinessInstant(today, new TimeOnly(15, 0))
            ? TradingCalendar.Default.NextTradingDay(today, tradingScope)
            : today;
    }

    private static Guid AutoConfirmRequestId(Guid pendingTransactionId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"fund.buy.auto-confirm:{pendingTransactionId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private bool CanCancel(AssetTransaction transaction)
    {
        var now = _businessDateProvider.UtcNow;
        var today = _businessDateProvider.Today;
        var createdDate = _businessDateProvider.ToBusinessDate(now);
        var transactionDate = _businessDateProvider.ToBusinessDate(transaction.CreatedAt);
        return createdDate == today
            && transactionDate == today
            && now < _businessDateProvider.ToBusinessInstant(today, new TimeOnly(15, 0));
    }

    private static DateOnly GetConfirmationDate(DateOnly tradeDate, int delayDays, AutoPlanTradingScope tradingScope)
    {
        var date = tradeDate;
        for (var index = 0; index < delayDays; index++)
        {
            date = TradingCalendar.Default.NextTradingDay(date, tradingScope);
        }

        return date;
    }

    private static DateOnly GetFundTradeDate(AssetTransaction transaction) => transaction.FundTradeDate ?? transaction.BusinessDate;

    private static FundPositionDto Map(FundPosition position)
    {
        return new FundPositionDto(
            position.Id,
            position.Name,
            position.Code,
            position.ShareClass,
            position.Platform,
            position.Shares,
            position.Cost,
            position.NetValue,
            position.NetValueDate,
            position.Value,
            position.HoldingProfit,
            // 已实现收益按「账本记录 + 建账前」合并，累计收益 = 持有收益 + 已实现收益。
            position.TotalRealizedProfit,
            LastQuoteAttemptAt: position.LastQuoteAttemptAt,
            LastQuoteSource: position.LastQuoteSource,
            LastQuoteError: position.LastQuoteError,
            ConfirmationDelayDays: position.ConfirmationDelayDays,
            PriorRealizedProfit: position.PriorRealizedProfit);
    }

    private static FundActivityDto Map(
        AssetTransaction transaction,
        IReadOnlyDictionary<Guid, string> positionNames)
    {
        return Map(transaction, GetPositionName(transaction, positionNames));
    }

    private static FundActivityDto Map(AssetTransaction transaction, string positionName)
    {
        var type = transaction.Kind switch
        {
            AssetTransactionKind.FundOpening => FundActivityType.Opening,
            AssetTransactionKind.FundCorrection => FundActivityType.Correction,
            AssetTransactionKind.FundBuy => FundActivityType.Buy,
            AssetTransactionKind.FundBuyPending => FundActivityType.BuyPending,
            AssetTransactionKind.FundBuyConfirm => FundActivityType.BuyConfirmed,
            AssetTransactionKind.FundSell => FundActivityType.Sell,
            AssetTransactionKind.FundSellApply => FundActivityType.SellApply,
            AssetTransactionKind.FundSellConfirm => FundActivityType.SellConfirm,
            AssetTransactionKind.FundSellArrival => FundActivityType.SellArrival,
            AssetTransactionKind.FundQuote => FundActivityType.Quote,
            _ => throw new InvalidOperationException("不是有效的基金记录。")
        };

        return new FundActivityDto(
            transaction.Id,
            transaction.FundPositionId ?? Guid.Empty,
            positionName,
            type,
            transaction.Quantity,
            transaction.Amount,
            transaction.CashEffect,
            transaction.Price,
            transaction.BusinessDate,
            transaction.Note,
            transaction.CreatedAt,
            transaction.Fee,
            transaction.LinkedTransactionId,
            transaction.IsReversed);
    }

    private static string GetPositionName(
        AssetTransaction transaction,
        IReadOnlyDictionary<Guid, string> positionNames)
    {
        if (transaction.FundPositionId is not null
            && positionNames.TryGetValue(transaction.FundPositionId.Value, out var positionName))
        {
            return positionName;
        }

        return transaction.Subject ?? "基金";
    }
}
