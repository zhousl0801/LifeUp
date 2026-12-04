using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Mutations;
using LifeUp.Application.Plans;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;

namespace LifeUp.Application.Cash;

public sealed class CashService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly DerivedReadCache? _cache;
    private readonly BusinessDateProvider _businessDateProvider;
    private readonly IPlanRepository? _planRepository;

    public CashService(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider businessDateProvider,
        IPlanRepository? planRepository = null,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _businessDateProvider = businessDateProvider;
        _cache = cache;
        _planRepository = planRepository;
    }

    public Task<CashOverviewDto?> GetOverviewAsync(CancellationToken cancellationToken)
    {
        return GetOverviewAsync(null, cancellationToken);
    }

    public Task<CashOverviewDto?> GetOverviewAsync(DateOnly? monthAnchor, CancellationToken cancellationToken)
    {
        var today = _businessDateProvider.Today;
        var (monthStart, _) = EntryPeriodRange.For(EntryPeriod.Month, monthAnchor ?? today);
        var cacheKey = $"cash-overview:{monthStart.DayNumber}:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        return _cache is null
            ? BuildCashOverviewAsync(monthStart, today, cancellationToken)
            : _cache.GetOrCreateAsync(cacheKey, () => BuildCashOverviewAsync(monthStart, today, cancellationToken));
    }

    private async Task<CashOverviewDto?> BuildCashOverviewAsync(DateOnly monthStart, DateOnly today, CancellationToken cancellationToken)
    {
        var (from, to) = EntryPeriodRange.For(EntryPeriod.Month, monthStart);
        var snapshot = await _ledgerRepository.GetCashReadSnapshotAsync(from, today, cancellationToken);
        if (snapshot is null)
        {
            return null;
        }

        var coverageStart = snapshot.OpeningDate is { } openingDate && openingDate > snapshot.LedgerStartDate
            ? openingDate
            : snapshot.LedgerStartDate;
        var hasOpeningCoverage = snapshot.HasConfirmedOpening && coverageStart <= to && coverageStart <= today;

        var entries = snapshot.Entries.Where(entry => entry.BusinessDate <= to).ToList();
        var adjustments = snapshot.Adjustments.Where(adjustment => adjustment.BusinessDate <= to).ToList();
        var assetTransactions = snapshot.AssetTransactions.Where(transaction => transaction.BusinessDate <= to).ToList();

        var entryEffect = entries.Sum(entry => entry.CashEffect);
        var adjustmentTotal = adjustments.Sum(adjustment => adjustment.Difference);
        var assetCashEffect = assetTransactions.Sum(transaction => transaction.CashEffect);
        var periodNetChange = entryEffect + adjustmentTotal + assetCashEffect;
        var subsequentEffect = snapshot.Entries.Where(entry => entry.BusinessDate > to).Sum(entry => entry.CashEffect)
            + snapshot.Adjustments.Where(adjustment => adjustment.BusinessDate > to).Sum(adjustment => adjustment.Difference)
            + snapshot.AssetTransactions.Where(transaction => transaction.BusinessDate > to).Sum(transaction => transaction.CashEffect);
        var openingBalance = snapshot.Balance - subsequentEffect - periodNetChange;

        var dailyInflow = entries
            .Where(entry => entry.CashEffect > 0)
            .Sum(entry => entry.CashEffect);
        var dailyOutflow = entries
            .Where(entry => entry.CashEffect < 0)
            .Sum(entry => -entry.CashEffect);
        var dailyNet = dailyInflow - dailyOutflow;

        var assetTransferInflow = assetTransactions
            .Where(transaction => transaction.CashEffect > 0)
            .Sum(transaction => transaction.CashEffect);
        var assetTransferOutflow = assetTransactions
            .Where(transaction => transaction.CashEffect < 0)
            .Sum(transaction => -transaction.CashEffect);
        var assetTransferNet = assetTransferInflow - assetTransferOutflow;

        var inflow = dailyInflow + assetTransferInflow;
        var outflow = dailyOutflow + assetTransferOutflow;
        var activities = BuildActivities(entries, adjustments, assetTransactions);
        var upcomingSip = await BuildUpcomingSipAsync(snapshot.LedgerId, today, cancellationToken);

        return new CashOverviewDto(
            snapshot.Balance,
            snapshot.AsOfDate,
            from,
            to,
            openingBalance,
            inflow,
            outflow,
            adjustmentTotal,
            periodNetChange,
            activities,
            snapshot.Version,
            snapshot.LedgerStartDate,
            dailyInflow,
            dailyOutflow,
            dailyNet,
            assetTransferInflow,
            assetTransferOutflow,
            assetTransferNet,
            upcomingSip,
            coverageStart,
            hasOpeningCoverage);
    }

    public Task<CashReconcileResult> ReconcileAsync(ReconcileCashRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _businessDateProvider).ExecuteAsync(
            "cash.reconcile", request.RequestId, request,
            () => ReconcileCoreAsync(request, cancellationToken),
            result => result.Status is CashReconcileStatus.Success,
            result => result with { Status = CashReconcileStatus.Success },
            CashReconcileResult.Conflict,
            message => CashReconcileResult.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<CashReconcileResult> ReconcileCoreAsync(
        ReconcileCashRequest request,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return CashReconcileResult.NotFound("账本尚未初始化。");
        }

        if (ledger.CashAccount is null)
        {
            throw new InvalidOperationException("账本缺少现金账户。");
        }

        if (request.ExpectedVersion != ledger.CashAccount.Version)
        {
            return CashReconcileResult.Conflict("现金余额已变化，请刷新后重新确认核对差额。");
        }

        var errors = ValidateBalance(request.ActualBalance);

        if (errors.Count > 0)
        {
            return CashReconcileResult.Invalid(errors);
        }

        var difference = request.ActualBalance - ledger.CashAccount.Balance;

        if (difference == 0)
        {
            ledger.CashAccount.ApplyCashEffect(0m, _businessDateProvider.Today, _businessDateProvider.UtcNow);
            return CashReconcileResult.Success(
                new CashReconcileResultDto(true, 0m, ledger.CashAccount.Balance, null));
        }

        errors.AddRange(ValidateReason(request.Reason));

        if (errors.Count > 0)
        {
            return CashReconcileResult.Invalid(errors);
        }

        var now = _businessDateProvider.UtcNow;
        var businessToday = _businessDateProvider.Today;
        var adjustment = CashAdjustment.Create(
            ledger.Id,
            ledger.CashAccount.Balance,
            request.ActualBalance,
            businessToday,
            request.Reason!,
            now);

        adjustment.SetSequence(ledger.AllocateFactSequence());
        await _ledgerRepository.AddCashAdjustmentAsync(adjustment, cancellationToken);
        await new LedgerHistoryRebuilder(_ledgerRepository, _businessDateProvider).RebuildAsync(ledger.Id, adjustment.Id, cancellationToken);


        return CashReconcileResult.Success(
            new CashReconcileResultDto(
                false,
                difference,
                ledger.CashAccount.Balance,
                Map(adjustment)));
    }

    private static List<string> ValidateBalance(decimal actualBalance)
    {
        var errors = new List<string>();

        if (actualBalance < 0)
        {
            errors.Add("核对后的现金余额不能为负数。");
        }
        else if (decimal.Round(actualBalance, 2) != actualBalance)
        {
            errors.Add("核对后的现金余额最多保留两位小数。");
        }
        else if (actualBalance > CashAccount.MaximumBalance)
        {
            errors.Add("核对后的现金余额超出允许范围。");
        }

        return errors;
    }

    private static List<string> ValidateReason(string? reason)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(reason))
        {
            errors.Add("调整原因不能为空。");
        }
        else if (reason.Trim().Length > CashAdjustment.MaximumReasonLength)
        {
            errors.Add($"调整原因不能超过 {CashAdjustment.MaximumReasonLength} 个字符。");
        }

        return errors;
    }

    private static IReadOnlyList<CashActivityDto> BuildActivities(
        IReadOnlyList<LedgerEntry> entries,
        IReadOnlyList<CashAdjustment> adjustments,
        IReadOnlyList<AssetTransaction> assetTransactions)
    {
        var activities = new List<(DateOnly BusinessDate, DateTimeOffset CreatedAt, CashActivityDto Activity)>();

        foreach (var entry in entries.Where(entry => entry.CashEffect != 0m))
        {
            activities.Add((
                entry.BusinessDate,
                entry.CreatedAt,
                new CashActivityDto(
                    entry.Id,
                    CashActivityType.Daily,
                    entry.Category,
                    entry.Note,
                    entry.CashEffect,
                    entry.BusinessDate,
                    entry.Source,
                    null)));
        }

        foreach (var adjustment in adjustments)
        {
            activities.Add((
                adjustment.BusinessDate,
                adjustment.CreatedAt,
                new CashActivityDto(
                    adjustment.Id,
                    CashActivityType.Adjustment,
                    "余额调整",
                    adjustment.Reason,
                    adjustment.Difference,
                    adjustment.BusinessDate,
                    null,
                    null,
                    adjustment.PreviousBalance,
                    adjustment.NewBalance)));
        }

        foreach (var transaction in assetTransactions)
        {
            activities.Add((
                transaction.BusinessDate,
                transaction.CreatedAt,
                new CashActivityDto(
                    transaction.Id,
                    CashActivityType.AssetTransfer,
                    MapAssetTitle(transaction),
                    MapAssetNote(transaction),
                    transaction.CashEffect,
                    transaction.BusinessDate,
                    null,
                    transaction.AssetType)));
        }

        return activities
            .OrderByDescending(item => item.BusinessDate)
            .ThenByDescending(item => item.CreatedAt)
            .Select(item => item.Activity)
            .ToList();
    }

    private static string MapAssetTitle(AssetTransaction transaction)
    {
        return transaction.Kind switch
        {
            AssetTransactionKind.ProvidentWithdrawal => "公积金提取",
            AssetTransactionKind.FundBuy => "基金买入",
            AssetTransactionKind.FundBuyPending => "基金买入待确认",
            AssetTransactionKind.FundSell => "基金卖出",
            AssetTransactionKind.FundSellArrival => "基金赎回到账",
            AssetTransactionKind.GoldBuy => "积存金买入",
            AssetTransactionKind.GoldSell => "积存金卖出",
            AssetTransactionKind.GoldSellArrival => "积存金卖到账",
            AssetTransactionKind.StockBuy => "股票买入",
            AssetTransactionKind.StockSell => "股票卖出",
            _ => "资产流转"
        };
    }

    private static string? MapAssetNote(AssetTransaction transaction)
    {
        var parts = new[] { transaction.Subject, transaction.Note }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToArray();

        return parts.Length == 0 ? null : string.Join(" · ", parts);
    }

    private async Task<CashPlannedOutflowDto?> BuildUpcomingSipAsync(
        Guid ledgerId,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        if (_planRepository is null)
        {
            return null;
        }

        var sipPlans = await _planRepository.GetFundSipPlansWithOccurrencesAsync(ledgerId, cancellationToken);
        var next7End = today.AddDays(6);
        var (_, monthEnd) = EntryPeriodRange.For(EntryPeriod.Month, today);
        var horizonEnd = next7End > monthEnd ? next7End : monthEnd;
        var activePlanCount = 0;
        var automatic = new List<(DateOnly DueDate, decimal Amount)>();
        var manualAmount = 0m;
        var manualCount = 0;

        foreach (var (plan, occurrences) in sipPlans)
        {
            foreach (var occurrence in occurrences)
            {
                if (occurrence.Status is not (PlanOccurrenceStatus.Pending
                    or PlanOccurrenceStatus.Waiting or PlanOccurrenceStatus.Failed))
                {
                    continue;
                }

                if (plan.IsActive && (occurrence.Status == PlanOccurrenceStatus.Pending || occurrence.CanAutoRetry(today)))
                {
                    automatic.Add((occurrence.DueDate, occurrence.Amount));
                }
                else
                {
                    manualAmount += occurrence.Amount;
                    manualCount++;
                }
            }

            if (!plan.IsActive)
            {
                continue;
            }

            activePlanCount++;
            var existingKeys = occurrences.Select(occurrence => occurrence.PeriodKey).ToHashSet(StringComparer.Ordinal);
            foreach (var period in PlanSchedule.GetDuePeriods(plan, plan.GenerateFrom, horizonEnd))
            {
                if (!existingKeys.Contains(period.PeriodKey))
                {
                    automatic.Add((period.DueDate, plan.Amount));
                }
            }
        }

        if (activePlanCount == 0 && manualCount == 0)
        {
            return null;
        }

        var next7 = automatic.Where(item => item.DueDate <= next7End).ToList();
        var monthRemaining = automatic.Where(item => item.DueDate <= monthEnd).ToList();
        var overdue = automatic.Where(item => item.DueDate < today).ToList();

        return new CashPlannedOutflowDto(
            activePlanCount,
            next7.Sum(item => item.Amount),
            next7.Count,
            monthRemaining.Sum(item => item.Amount),
            monthRemaining.Count,
            manualAmount,
            manualCount,
            overdue.Sum(item => item.Amount),
            overdue.Count);
    }

    private static CashAdjustmentDto Map(CashAdjustment adjustment)
    {
        return new CashAdjustmentDto(
            adjustment.Id,
            adjustment.BusinessDate,
            adjustment.PreviousBalance,
            adjustment.NewBalance,
            adjustment.Difference,
            adjustment.Reason,
            adjustment.CreatedAt);
    }
}
