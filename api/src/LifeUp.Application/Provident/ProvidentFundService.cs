using LifeUp.Application.Mutations;
using LifeUp.Application.History;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Provident;

public sealed class ProvidentFundService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly DerivedReadCache? _cache;
    private readonly BusinessDateProvider _businessDateProvider;

    public ProvidentFundService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _businessDateProvider = businessDateProvider;
        _cache = cache;
    }

    public Task<ProvidentOverviewDto?> GetOverviewAsync(CancellationToken cancellationToken)
    {
        return GetOverviewAsync(null, cancellationToken);
    }

    public Task<ProvidentOverviewDto?> GetOverviewAsync(DateOnly? month, CancellationToken cancellationToken)
    {
        var today = _businessDateProvider.Today;
        var (monthStart, _) = EntryPeriodRange.For(EntryPeriod.Month, month ?? today);
        var cacheKey = $"provident-overview:{monthStart.DayNumber}:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        return _cache is null
            ? BuildProvidentOverviewAsync(monthStart, today, cancellationToken)
            : _cache.GetOrCreateAsync(cacheKey, () => BuildProvidentOverviewAsync(monthStart, today, cancellationToken));
    }

    private async Task<ProvidentOverviewDto?> BuildProvidentOverviewAsync(DateOnly monthStart, DateOnly today, CancellationToken cancellationToken)
    {
        var snapshot = await _ledgerRepository.GetProvidentReadSnapshotAsync(today, cancellationToken);

        if (snapshot is null)
        {
            return null;
        }

        var (monthFrom, monthTo) = EntryPeriodRange.For(EntryPeriod.Month, monthStart);
        var (yearFrom, yearTo) = EntryPeriodRange.For(EntryPeriod.Year, monthFrom);
        var transactions = snapshot.Transactions.ToDictionary(transaction => transaction.Id);
        var anchors = snapshot.Anchors.Select(BusinessFact.From).ToDictionary(anchor => anchor.Id);
        var facts = LedgerReplayCalculator.OrderFacts(snapshot.Transactions.Select(BusinessFact.From), anchors);
        var cashAccount = snapshot.Ledger.CashAccount;
        var cashKnown = cashAccount is not null && LedgerReplayCalculator.HasCashOpening(cashAccount, cashAccount.OpeningDate);
        var balance = 0m;
        var openingBalance = 0m;
        var closingBalance = 0m;
        var monthDeposit = 0m;
        var monthWithdrawal = 0m;
        var yearDeposit = 0m;
        var yearWithdrawal = 0m;
        DateOnly? coverageStart = null;
        var hasOpening = false;
        var activities = new List<ProvidentActivityDto>();

        foreach (var fact in facts)
        {
            coverageStart ??= fact.Date;
            hasOpening |= fact.Kind == AssetTransactionKind.ProvidentOpening;
            // 正式回放在现金起点待确认时跳过现金联动，保留事实供核对。
            if (fact.CashEffect == 0m || cashKnown)
            {
                balance = LedgerReplayCalculator.ApplyProvidentFact(balance, fact);
            }

            if (fact.Date >= yearFrom && fact.Date <= yearTo)
            {
                AddFlows(fact, ref yearDeposit, ref yearWithdrawal);
            }

            if (fact.Date <= monthTo)
            {
                closingBalance = balance;
            }

            if (fact.Date < monthFrom)
            {
                openingBalance = balance;
            }
            else if (fact.Date <= monthTo)
            {
                AddFlows(fact, ref monthDeposit, ref monthWithdrawal);
                activities.Add(Map(transactions[fact.Id], balance));
            }
        }

        activities.Reverse();

        return new ProvidentOverviewDto(
            snapshot.Account is not null,
            snapshot.Account?.Balance ?? 0m,
            snapshot.Account?.AsOfDate ?? snapshot.Ledger.StartDate,
            monthDeposit,
            monthWithdrawal,
            monthDeposit - monthWithdrawal,
            activities,
            monthFrom,
            monthTo,
            openingBalance,
            closingBalance,
            coverageStart < monthFrom,
            coverageStart,
            hasOpening,
            coverageStart is null && today >= snapshot.Ledger.StartDate,
            yearDeposit,
            yearWithdrawal,
            yearDeposit - yearWithdrawal);
    }

    public Task<AssetOperationResult<ProvidentMutationResultDto>> SetOpeningAsync(ProvidentOpeningRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAssetAsync(
            "provident.opening",
            request.RequestId,
            request,
            async () =>
            {
                var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

                if (ledger is null)
                {
                    return AssetOperationResult<ProvidentMutationResultDto>.NotFound("账本尚未初始化。");
                }

                var data = await _ledgerRepository.GetReplayDataAsync(ledger.Id, cancellationToken);

                if (data.Transactions.Any(item => !item.IsReversed && item.Kind == AssetTransactionKind.ProvidentOpening))
                {
                    return AssetOperationResult<ProvidentMutationResultDto>.Conflict("已有起始公积金，请在历史核对中更正。");
                }

                var errors = AssetValidation.ValidateBusinessDate(request.BusinessDate, ledger.StartDate, _businessDateProvider.Today);

                if (errors.Count > 0)
                {
                    return AssetOperationResult<ProvidentMutationResultDto>.Invalid(errors);
                }

                try
                {
                    var account = data.Provident;

                    if (account is null)
                    {
                        account = ProvidentFundAccount.Create(ledger.Id, request.BusinessDate, _businessDateProvider.UtcNow);
                        await _ledgerRepository.AddProvidentFundAccountAsync(account, cancellationToken);
                        data = data with { Provident = account };
                    }

                    var transaction = AssetTransaction.CreateSnapshot(ledger.Id, null, AssetType.ProvidentFund, AssetTransactionKind.ProvidentOpening,
                        null, request.Balance, null, request.BusinessDate, null, request.Note, request.RequestId, _businessDateProvider.UtcNow);
                    await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(
                        ledger,
                        transaction,
                        request.BusinessDate,
                        null,
                        null,
                        cancellationToken,
                        replayData: data);
                    return AssetOperationResult<ProvidentMutationResultDto>.Created(new(account.Balance, Map(transaction, account.Balance)));
                }
                catch (ArgumentException exception)
                {
                    return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { exception.Message });
                }
            },
            cancellationToken);
    }

    public Task<AssetOperationResult<ProvidentMutationResultDto>> DepositAsync(ProvidentDepositRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAssetAsync(
            "provident.deposit",
            request.RequestId,
            request,
            () => DepositCoreAsync(request, cancellationToken),
            cancellationToken);
    }

    private async Task<AssetOperationResult<ProvidentMutationResultDto>> DepositCoreAsync(
        ProvidentDepositRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(validationErrors);
        }


        try
        {
            var now = _businessDateProvider.UtcNow;
            var account = await _ledgerRepository.GetProvidentFundAccountForUpdateAsync(
                ledger.Id,
                cancellationToken);
            var isNewAccount = account is null;
            account ??= ProvidentFundAccount.Create(ledger.Id, request.BusinessDate, now);
            var transaction = AssetTransaction.CreateProvidentDeposit(
                ledger.Id,
                request.Amount,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);


            if (isNewAccount)
            {
                await _ledgerRepository.AddProvidentFundAccountAsync(account, cancellationToken);
            }

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.BusinessDate, null, null, cancellationToken);


            return AssetOperationResult<ProvidentMutationResultDto>.Created(
                new ProvidentMutationResultDto(account.Balance, Map(transaction, account.Balance)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    public Task<AssetOperationResult<ProvidentMutationResultDto>> WithdrawAsync(ProvidentWithdrawalRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAssetAsync(
            "provident.withdraw",
            request.RequestId,
            request,
            () => WithdrawCoreAsync(request, cancellationToken),
            cancellationToken);
    }

    private async Task<AssetOperationResult<ProvidentMutationResultDto>> WithdrawCoreAsync(
        ProvidentWithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.RequestId == Guid.Empty)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { "请求标识无效。" });
        }

        var validationErrors = AssetValidation.ValidateBusinessDate(
            request.BusinessDate,
            ledger.StartDate,
            _businessDateProvider.Today);

        if (validationErrors.Count > 0)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(validationErrors);
        }

        var account = await _ledgerRepository.GetProvidentFundAccountForUpdateAsync(
            ledger.Id,
            cancellationToken);

        if (account is null)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { "公积金余额不足。" });
        }



        try
        {
            var now = _businessDateProvider.UtcNow;
            var transaction = AssetTransaction.CreateProvidentWithdrawal(
                ledger.Id,
                request.Amount,
                request.BusinessDate,
                request.Note,
                request.RequestId,
                now);

            await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).StageAsync(ledger, transaction, request.BusinessDate, null, request.RelatedCashAdjustmentId, cancellationToken);


            return AssetOperationResult<ProvidentMutationResultDto>.Created(
                new ProvidentMutationResultDto(account.Balance, Map(transaction, account.Balance)));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<ProvidentMutationResultDto>.Invalid(new[] { exception.Message });
        }
    }

    private static void AddFlows(BusinessFact fact, ref decimal deposit, ref decimal withdrawal)
    {
        if (fact.Kind == AssetTransactionKind.ProvidentDeposit)
        {
            deposit += fact.Amount;
        }
        else if (fact.Kind == AssetTransactionKind.ProvidentWithdrawal)
        {
            withdrawal += fact.Amount;
        }
    }

    private static ProvidentActivityDto Map(AssetTransaction transaction, decimal balanceAfter)
    {
        var type = transaction.Kind switch
        {
            AssetTransactionKind.ProvidentOpening => ProvidentActivityType.Opening,
            AssetTransactionKind.ProvidentDeposit => ProvidentActivityType.Deposit,
            _ => ProvidentActivityType.Withdrawal
        };

        return new ProvidentActivityDto(
            transaction.Id,
            type,
            transaction.Amount,
            balanceAfter,
            transaction.BusinessDate,
            transaction.Note,
            transaction.CreatedAt);
    }
}
