using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Capital;

public sealed class CapitalGoalService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly DerivedReadCache? _cache;
    private readonly LedgerService _ledgerService;
    private readonly TrendService _trendService;
    private readonly MonthChangeService _monthChangeService;
    private readonly CapitalDefaultResolver _defaultResolver;
    private readonly CapitalProjectionCalculator _calculator;
    private readonly BusinessDateProvider _dates;

    public CapitalGoalService(
        ILedgerRepository ledgerRepository,
        LedgerService ledgerService,
        TrendService trendService,
        MonthChangeService monthChangeService,
        CapitalDefaultResolver defaultResolver,
        CapitalProjectionCalculator calculator,
        BusinessDateProvider dates,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _ledgerService = ledgerService;
        _trendService = trendService;
        _monthChangeService = monthChangeService;
        _defaultResolver = defaultResolver;
        _calculator = calculator;
        _dates = dates;
        _cache = cache;
    }

    public Task<CapitalOverviewDto?> GetAsync(CancellationToken cancellationToken)
    {
        var today = _dates.Today;
        var cacheKey = $"capital:{_ledgerRepository.CacheVersion}:{today.DayNumber}";
        return _cache is null
            ? GetCurrentGoalAsync(today, cancellationToken)
            : _cache.GetOrCreateAsync(cacheKey, () => GetCurrentGoalAsync(today, cancellationToken));
    }

    private async Task<CapitalOverviewDto?> GetCurrentGoalAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        return await BuildOverviewAsync(ledger, ledger.GetCapitalGoal(), today, cancellationToken);
    }

    public async Task<CapitalOverviewDto?> SaveAsync(CapitalGoal? goal, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        if (ledger.SetCapitalGoal(goal, _dates.UtcNow))
        {
            await _ledgerRepository.SaveChangesAsync(cancellationToken);
        }

        return await BuildOverviewAsync(ledger, goal, _dates.Today, cancellationToken);
    }

    public async Task<CapitalOverviewDto?> PreviewAsync(CapitalGoal? goal, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        return await BuildOverviewAsync(ledger, goal, _dates.Today, cancellationToken);
    }

    private async Task<CapitalOverviewDto> BuildOverviewAsync(
        Ledger ledger,
        CapitalGoal? goal,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        goal = goal?.Normalize();
        var overview = await _ledgerService.GetOverviewAsync(today, cancellationToken)
            ?? throw new InvalidOperationException("账本概览不可用。");
        var resolved = await _defaultResolver.ResolveWithExpensesAsync(ledger, goal, today, cancellationToken);
        var effective = resolved.Effective;
        var cash = overview.Cash.Amount ?? 0m;
        var investment = (overview.Fund.Amount ?? 0m)
            + (overview.Gold.Amount ?? 0m)
            + (overview.Stock.Amount ?? 0m);
        var provident = overview.ProvidentFund.Amount ?? 0m;
        var current = new CapitalCurrentDto(
            overview.AsOfDate,
            overview.TotalAssets,
            cash,
            investment,
            provident,
            overview.CoverageComplete,
            overview.CoverageComplete ? null : "部分资产未录入或估值不足，按已记录资产推演。");
        var goalMode = goal?.GoalMode ?? "fire";
        var activeMode = goal?.FireMode ?? "standard";
        var isLean = activeMode == "lean";
        var withdrawalRatePercent = goal?.SafeWithdrawalRatePercent ?? CapitalProjectionCalculator.DefaultSafeWithdrawalRatePercent;
        var standardInput = new CapitalProjectionInput(
            today,
            cash,
            investment,
            provident,
            goal?.TargetAmount,
            effective.MonthlyIncome.Value,
            effective.MonthlyExpense.Value,
            effective.MonthlyProvidentDeposit.Value,
            effective.IncomeGrowthPercent.Value,
            effective.ExpenseGrowthPercent.Value,
            effective.InvestmentAnnualReturnPercent.Value,
            effective.ProvidentAnnualReturnPercent.Value,
            effective.AnnualBonus.Value,
            (int)effective.BonusPayoutMonth.Value,
            resolved.StandardMonthlyExpense,
            withdrawalRatePercent);
        var leanInput = standardInput with { FireMonthlyExpense = resolved.LeanMonthlyExpense };
        var activeInput = isLean ? leanInput : standardInput;
        var standardProjection = _calculator.CalculateFire(standardInput);
        var leanProjection = _calculator.CalculateFire(leanInput);
        var activeProjection = isLean ? leanProjection : standardProjection;
        var coast = CapitalProjectionCalculator.CalculateCoast(activeInput, activeProjection, goal?.CoastTargetYear);
        var annualPassive = current.Total * withdrawalRatePercent / 100m;
        var monthlyPassive = Round(annualPassive / 12m);
        var standard = BuildFireMode(resolved.StandardMonthlyExpense, resolved.StandardExpenseSource, monthlyPassive, standardProjection);
        var lean = BuildFireMode(resolved.LeanMonthlyExpense, resolved.LeanExpenseSource, monthlyPassive, leanProjection);
        var hasCustomTarget = goalMode == "custom" && goal?.TargetAmount is not null;
        var trend = activeProjection.TargetAmount > 0m || hasCustomTarget
            ? await _trendService.GetAsync(TrendRange.All, today, cancellationToken)
            : null;
        var trendPoints = trend?.Points ?? [];
        var fireMilestones = FireMilestoneBuilder.Build(
            current, trendPoints, activeMode, isLean ? lean : standard, lean, coast, activeProjection);
        var annualInflow = 12m * (effective.MonthlyIncome.Value + effective.MonthlyProvidentDeposit.Value)
            + effective.AnnualBonus.Value;
        var savingsRatePercent = annualInflow > 0m
            ? CapitalProjectionCalculator.Round1((annualInflow - 12m * effective.MonthlyExpense.Value) / annualInflow * 100m)
            : 0m;
        var insights = FireInsightBuilder.Build(
            _calculator, activeInput, current, activeMode, standard, lean, coast,
            savingsRatePercent, monthlyPassive, resolved.Categories, fireMilestones);
        var fire = new FireOverviewDto(
            goalMode, activeMode, withdrawalRatePercent, savingsRatePercent, resolved.ExpenseWindowMonths,
            monthlyPassive, Round(annualPassive), standard, lean, coast, fireMilestones, resolved.Categories, insights);

        var projection = goalMode == "custom" ? _calculator.Calculate(activeInput) : activeProjection;
        var milestones = hasCustomTarget && goal?.TargetAmount is decimal target
            ? BuildCustomMilestones(target, trendPoints, current.CoverageComplete)
            : [];
        var actual = await BuildActualMonthAsync(effective, resolved.ActualMonthExpense, today, cancellationToken);
        var projectionDto = new CapitalProjectionDto(
            projection.Status,
            projection.TargetAmount,
            projection.Remaining,
            projection.ProgressPercent,
            projection.EtaMonth,
            projection.MonthsRemaining,
            projection.MonthlyNetAccumulation,
            projection.BlendedAnnualReturnPercent,
            projection.Points
                .Select(point => new CapitalProjectionPointDto(
                    point.Month,
                    point.Capital,
                    point.NetAccumulation,
                    point.Return,
                    point.PassiveAnnualCashflow,
                    point.ExpectedAnnualExpense))
                .ToList(),
            projection.Years
                .Select(year => new CapitalYearRowDto(
                    year.Year,
                    year.YearEndCapital,
                    year.NetSavings,
                    year.ProvidentDeposit,
                    year.Return,
                    year.Total,
                    year.IsGoalYear,
                    year.PassiveMonthlyCashflow,
                    year.FreedomPercent))
                .ToList(),
            milestones,
            projection.Notes);

        return new CapitalOverviewDto(
            CapitalGoalSettingsDto.From(goal),
            effective,
            current,
            projectionDto,
            actual,
            ledger.GetSalaryProfile() is not null,
            fire);
    }

    private static FireModeDto BuildFireMode(
        decimal monthlyExpense,
        string expenseSource,
        decimal monthlyPassive,
        CapitalProjectionResult projection)
    {
        return new FireModeDto(
            monthlyExpense, expenseSource, monthlyExpense * 12m, projection.TargetAmount ?? 0m,
            Math.Max(0m, Round(monthlyExpense - monthlyPassive)), projection.ProgressPercent,
            projection.Status, projection.EtaMonth, projection.MonthsRemaining);
    }

    private static IReadOnlyList<CapitalMilestoneDto> BuildCustomMilestones(
        decimal target,
        IReadOnlyList<AssetTrendPointDto> trend,
        bool coverageComplete)
    {
        return CapitalMilestoneBuilder.Build(target, trend, coverageComplete)
            .Select(milestone => new CapitalMilestoneDto(
                milestone.ThresholdAmount,
                milestone.ProgressPercent,
                milestone.Date,
                milestone.Title))
            .ToList();
    }

    private async Task<CapitalActualMonthDto> BuildActualMonthAsync(
        CapitalEffectiveInputs effective,
        decimal actualExpense,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var change = await _monthChangeService.GetAsync(ChangeScope.Month, today, cancellationToken);
        var isComplete = change?.HasComparableData ?? false;
        var bonusMonth = (int)effective.BonusPayoutMonth.Value;
        var includesBonus = effective.AnnualBonus.Value > 0m && today.Month == bonusMonth;
        var expectedNetDeposit = Round(
            effective.MonthlyIncome.Value
            - effective.MonthlyExpense.Value
            + effective.MonthlyProvidentDeposit.Value
            + (includesBonus ? effective.AnnualBonus.Value : 0m));
        var notes = new List<string>();

        if (change?.NetDeposit is null)
        {
            notes.Add(ResolveMissingNetDepositNote(change));
        }
        else if (change.ReconciliationDifference != 0m)
        {
            notes.Add("本月至今净存入已含核对差额。");
        }

        if (includesBonus)
        {
            notes.Add("全月预计已含年终奖。");
        }

        var note = notes.Count > 0 ? string.Join(" ", notes) : null;

        return new CapitalActualMonthDto(
            today.ToString("yyyy-MM"),
            change?.ComparableChange,
            change?.NetDeposit,
            change?.MarketValueChange,
            expectedNetDeposit,
            isComplete,
            note,
            actualExpense);
    }

    private static string ResolveMissingNetDepositNote(MonthChangeDto? change)
    {
        if (change is null)
        {
            return "本月暂无可比基线，暂无法计算净存入。";
        }

        if (!change.HasComparableData)
        {
            return change.Notes.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item))
                ?? "本月暂无可比基线或估值依据不足，暂无法计算净存入。";
        }

        var hasCorrectionNote = change.Notes.Any(item => item.Contains("持仓核对", StringComparison.Ordinal));
        return hasCorrectionNote
            ? "本月资产范围有变或持仓核对依据不足，暂无法计算净存入。"
            : "本月资产记录范围有变，暂无法计算净存入。";
    }

    private static decimal Round(decimal value)
    {
        return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    }
}
