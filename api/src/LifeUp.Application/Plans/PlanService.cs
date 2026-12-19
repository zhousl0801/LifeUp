using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Mutations;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Plans;

namespace LifeUp.Application.Plans;

public sealed class PlanService
{
    private readonly ILedgerRepository _ledgerRepository;
    private readonly IPlanRepository _planRepository;
    private readonly BusinessDateProvider _dates;
    private readonly DerivedReadCache? _cache;

    public PlanService(
        ILedgerRepository ledgerRepository,
        IPlanRepository planRepository,
        BusinessDateProvider dates,
        DerivedReadCache? cache = null)
    {
        _ledgerRepository = ledgerRepository;
        _planRepository = planRepository;
        _dates = dates;
        _cache = cache;
    }

    public async Task<PlanOverviewDto?> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var key = $"plan-overview:{_ledgerRepository.CacheVersion}";
        var data = _cache is null
            ? await LoadOverviewDataAsync(cancellationToken)
            : await _cache.GetOrCreateAsync(key, () => LoadOverviewDataAsync(cancellationToken));

        if (data is null)
        {
            return null;
        }

        // A plan can pass today's execution time while its database snapshot is still cached.
        var today = _dates.Today;
        var positionNames = data.Positions.ToDictionary(position => position.Id, position => position.DisplayName);
        var mappedPlans = data.Plans.Select(plan => Map(plan, positionNames, today, data.Positions)).ToList();
        var nextDue = mappedPlans.Where(plan => plan.IsActive && plan.NextDueDate is not null)
            .Select(plan => plan.NextDueDate)
            .Min();

        return new PlanOverviewDto(
            mappedPlans,
            data.Pending.Select(Map).ToList(),
            mappedPlans.Count(plan => plan.IsActive),
            nextDue,
            data.CashBalance,
            data.ProvidentBalance);
    }

    private async Task<PlanOverviewData?> LoadOverviewDataAsync(CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetReadOnlyAsync(cancellationToken);
        if (ledger is null)
        {
            return null;
        }

        var plans = await _planRepository.GetPlansAsync(ledger.Id, cancellationToken);
        var pending = await _planRepository.GetActionableOccurrencesAsync(ledger.Id, cancellationToken);
        var positions = await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken);
        var provident = await _ledgerRepository.GetProvidentFundAccountAsync(ledger.Id, cancellationToken);

        return new PlanOverviewData(plans, pending, positions, ledger.CashAccount?.Balance ?? 0m, provident?.Balance ?? 0m);
    }

    public async Task<PlanOccurrencePageDto?> GetOccurrencePageAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetAsync(cancellationToken);

        if (ledger is null)
        {
            return null;
        }

        var (items, total) = await _planRepository.GetOccurrencePageAsync(
            ledger.Id,
            page > int.MaxValue / pageSize ? int.MaxValue : (page - 1) * pageSize,
            pageSize,
            cancellationToken);

        return new PlanOccurrencePageDto(items.Select(Map).ToList(), page, pageSize, total);
    }

    public PlanCalendarDto GetCalendar(int year, int month)
    {
        return new PlanCalendarDto(year, month, TradingCalendar.Default.GetMonth(year, month));
    }

    public Task<AssetOperationResult<PlanDto>> SaveAsync(SavePlanRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.save",
            request.RequestId,
            request,
            () => SaveCoreAsync(request, cancellationToken),
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<PlanDto>.Conflict,
            message => AssetOperationResult<PlanDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<PlanDto>> SaveCoreAsync(SavePlanRequest request, CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<PlanDto>.NotFound("账本尚未初始化。");
        }

        if (request.StartDate < ledger.StartDate)
        {
            return AssetOperationResult<PlanDto>.Invalid(new[] { "计划开始日期不能早于账本起始日期。" });
        }

        var plans = await _planRepository.GetPlansAsync(ledger.Id, cancellationToken);
        AutoPlan? plan = null;

        if (request.Id is Guid planId)
        {
            plan = await _planRepository.GetPlanForUpdateAsync(ledger.Id, planId, cancellationToken);

            if (plan is null)
            {
                return AssetOperationResult<PlanDto>.NotFound("计划不存在。");
            }

            if (request.ExpectedVersion is not null && request.ExpectedVersion != plan.Version)
            {
                return AssetOperationResult<PlanDto>.Conflict("计划已变化，请刷新后重试。");
            }
        }
        else
        {
            if (request.Type != AutoPlanType.FundSip && plans.Any(item => item.Type == request.Type))
            {
                return AssetOperationResult<PlanDto>.Invalid(new[] { "该类型已有主计划，请编辑现有计划。" });
            }
        }

        var positions = await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken);
        string? positionName = null;
        var fee = request.Type == AutoPlanType.FundSip ? request.Fee : 0m;
        var tradingScope = request.Cycle == AutoPlanCycle.TradingDay
            ? request.TradingScope
            : AutoPlanTradingScope.ThreeMarkets;

        if (request.Type == AutoPlanType.FundSip)
        {
            if (fee < 0 || decimal.Round(fee, 2) != fee)
            {
                return AssetOperationResult<PlanDto>.Invalid(["申购费不能为负，最多两位小数。"]);
            }

            if (fee >= request.Amount)
            {
                return AssetOperationResult<PlanDto>.Invalid(["申购费必须小于每期金额。"]);
            }
        }

        if (request.Type == AutoPlanType.FundSip)
        {
            FundPosition? position;

            if (request.FundTarget is { } target)
            {
                var targetKey = FundIdentity.ClassKey(target.Name, target.Code, target.ShareClass);
                position = positions.Where(item => FundIdentity.ClassKey(item) == targetKey).OrderBy(item => item.Id).FirstOrDefault();
            }
            else
            {
                position = positions.FirstOrDefault(item => item.Id == request.FundPositionId);
            }

            if (position is null)
            {
                return AssetOperationResult<PlanDto>.Invalid(["请选择已有基金及份额类别。"]);
            }

            request = request with { FundPositionId = position.Id };
            positionName = position.DisplayName;

            if ((plan is null || plan.IsActive) && plans.Any(item => item.Id != request.Id && IsSameSip(item, request, positions)))
            {
                return AssetOperationResult<PlanDto>.Conflict("已存在相同基金类别、金额、周期和时间的有效定投计划。");
            }
        }

        if (plan is null && request.Cycle == AutoPlanCycle.TradingDay)
        {
            request = request with { StartDate = ResolveInitialTradingDay(request.StartDate, tradingScope) };
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? DefaultName(request.Type, positionName) : request.Name.Trim();
        var now = _dates.UtcNow;

        try
        {
            if (plan is null)
            {
                plan = AutoPlan.Create(
                    ledger.Id,
                    request.Type,
                    name,
                    request.Amount,
                    request.Cycle,
                    request.DayOfMonth,
                    request.DayOfWeek,
                    request.Time,
                    request.StartDate,
                    request.FundPositionId,
                    now,
                    fee,
                    tradingScope,
                    request.MonthOfYear);
                await _planRepository.AddPlanAsync(plan, cancellationToken);
            }
            else
            {
                var generationFloor = _dates.ToBusinessInstant(_dates.Today, request.Time) > now
                    ? _dates.Today
                    : _dates.Today.AddDays(1);
                plan.Update(
                    request.Type,
                    name,
                    request.Amount,
                    request.Cycle,
                    request.DayOfMonth,
                    request.DayOfWeek,
                    request.Time,
                    request.StartDate,
                    request.FundPositionId,
                    now,
                    generationFloor,
                    fee,
                    tradingScope,
                    request.MonthOfYear);
            }

            var positionNames = new Dictionary<Guid, string>();

            if (request.FundPositionId is Guid id && positionName is not null)
            {
                positionNames[id] = positionName;
            }

            return plan.Version == 0
                ? AssetOperationResult<PlanDto>.Created(Map(plan, positionNames, _dates.Today, positions))
                : AssetOperationResult<PlanDto>.Success(Map(plan, positionNames, _dates.Today, positions));
        }
        catch (ArgumentException exception)
        {
            return AssetOperationResult<PlanDto>.Invalid(new[] { exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<PlanDto>.Invalid(new[] { exception.Message });
        }
    }

    private DateOnly ResolveInitialTradingDay(DateOnly requestedStart, AutoPlanTradingScope scope)
    {
        var today = _dates.Today;
        var target = requestedStart > today ? requestedStart : today;
        var cutoff = _dates.ToBusinessInstant(today, new TimeOnly(15, 0));

        if (target == today && _dates.UtcNow < cutoff && TradingCalendar.Default.IsTradingDay(today, scope))
        {
            return today;
        }

        return TradingCalendar.Default.NextTradingDay(target == today ? today : target.AddDays(-1), scope);
    }

    public Task<AssetOperationResult<PlanDto>> PauseAsync(Guid planId, PlanActionRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.pause",
            request.RequestId,
            new { PlanId = planId, Request = request },
            () => TransitionAsync(planId, request.ExpectedVersion, plan => plan.Pause(_dates.UtcNow), cancellationToken),
            result => result.Status is AssetOperationStatus.Success,
            result => result,
            AssetOperationResult<PlanDto>.Conflict,
            message => AssetOperationResult<PlanDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    public Task<AssetOperationResult<PlanDto>> ResumeAsync(Guid planId, PlanActionRequest request, CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.resume",
            request.RequestId,
            new { PlanId = planId, Request = request },
            () => TransitionAsync(planId, request.ExpectedVersion, plan => plan.Resume(_dates.Today, _dates.UtcNow), cancellationToken),
            result => result.Status is AssetOperationStatus.Success,
            result => result,
            AssetOperationResult<PlanDto>.Conflict,
            message => AssetOperationResult<PlanDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    public Task<AssetOperationResult<PlanDeleteResultDto>> DeleteAsync(
        Guid planId,
        PlanActionRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.delete",
            request.RequestId,
            new { PlanId = planId, Request = request },
            () => DeleteCoreAsync(planId, cancellationToken),
            result => result.Status is AssetOperationStatus.Success,
            result => result,
            AssetOperationResult<PlanDeleteResultDto>.Conflict,
            message => AssetOperationResult<PlanDeleteResultDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<PlanDeleteResultDto>> DeleteCoreAsync(
        Guid planId,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<PlanDeleteResultDto>.NotFound("账本尚未初始化。");
        }

        var plan = await _planRepository.GetPlanForUpdateAsync(ledger.Id, planId, cancellationToken);

        if (plan is null)
        {
            return AssetOperationResult<PlanDeleteResultDto>.NotFound("计划不存在。");
        }

        var occurrences = await _planRepository.GetOccurrencesByPlanAsync(plan.Id, cancellationToken);

        _planRepository.RemoveOccurrences(occurrences);
        _planRepository.RemovePlan(plan);

        return AssetOperationResult<PlanDeleteResultDto>.Success(new PlanDeleteResultDto(plan.Id));
    }

    private async Task<AssetOperationResult<PlanDto>> TransitionAsync(
        Guid planId,
        int? expectedVersion,
        Action<AutoPlan> transition,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<PlanDto>.NotFound("账本尚未初始化。");
        }

        var plan = await _planRepository.GetPlanForUpdateAsync(ledger.Id, planId, cancellationToken);

        if (plan is null)
        {
            return AssetOperationResult<PlanDto>.NotFound("计划不存在。");
        }

        if (expectedVersion is int version && plan.Version != version)
        {
            return AssetOperationResult<PlanDto>.Conflict("计划已变化，请刷新后再操作。");
        }

        IReadOnlyList<FundPosition> positions = plan.Type == AutoPlanType.FundSip
            ? await _ledgerRepository.GetFundPositionsAsync(ledger.Id, cancellationToken)
            : [];

        try
        {
            transition(plan);

            if (plan.IsActive && plan.Type == AutoPlanType.FundSip)
            {
                var plans = await _planRepository.GetPlansAsync(ledger.Id, cancellationToken);
                var target = new SavePlanRequest(plan.Id, plan.Type, plan.Name, plan.Amount, plan.Cycle,
                    plan.DayOfMonth, plan.DayOfWeek, plan.Time, plan.StartDate, plan.FundPositionId, Guid.Empty, null);

                if (plans.Any(item => item.Id != plan.Id && IsSameSip(item, target, positions)))
                {
                    return AssetOperationResult<PlanDto>.Conflict("已存在相同基金类别、金额、周期和时间的有效定投计划。");
                }
            }
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<PlanDto>.Invalid(new[] { exception.Message });
        }

        var positionNames = positions.ToDictionary(position => position.Id, position => position.DisplayName);

        return AssetOperationResult<PlanDto>.Success(Map(plan, positionNames, _dates.Today, positions));
    }

    public Task<AssetOperationResult<PlanOccurrenceDto>> SkipOccurrenceAsync(
        Guid occurrenceId,
        PlanActionRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.occurrence.skip",
            request.RequestId,
            new { OccurrenceId = occurrenceId, Request = request },
            () => OccurrenceTransitionAsync(occurrenceId, occurrence => occurrence.Skip(_dates.UtcNow), cancellationToken),
            result => result.Status is AssetOperationStatus.Success,
            result => result,
            AssetOperationResult<PlanOccurrenceDto>.Conflict,
            message => AssetOperationResult<PlanOccurrenceDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    public Task<AssetOperationResult<PlanOccurrenceDto>> RetryOccurrenceAsync(
        Guid occurrenceId,
        PlanActionRequest request,
        CancellationToken cancellationToken)
    {
        return new MutationExecutor(_ledgerRepository, _dates).ExecuteAsync(
            "plan.occurrence.retry",
            request.RequestId,
            new { OccurrenceId = occurrenceId, Request = request },
            () => OccurrenceTransitionAsync(occurrenceId, occurrence => occurrence.Retry(_dates.UtcNow), cancellationToken),
            result => result.Status is AssetOperationStatus.Success,
            result => result,
            AssetOperationResult<PlanOccurrenceDto>.Conflict,
            message => AssetOperationResult<PlanOccurrenceDto>.Invalid(new[] { message }),
            cancellationToken);
    }

    private async Task<AssetOperationResult<PlanOccurrenceDto>> OccurrenceTransitionAsync(
        Guid occurrenceId,
        Action<PlanOccurrence> transition,
        CancellationToken cancellationToken)
    {
        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return AssetOperationResult<PlanOccurrenceDto>.NotFound("账本尚未初始化。");
        }

        var occurrence = await _planRepository.GetOccurrenceForUpdateAsync(ledger.Id, occurrenceId, cancellationToken);

        if (occurrence is null)
        {
            return AssetOperationResult<PlanOccurrenceDto>.NotFound("执行期次不存在。");
        }

        try
        {
            transition(occurrence);

            return AssetOperationResult<PlanOccurrenceDto>.Success(Map(occurrence));
        }
        catch (InvalidOperationException exception)
        {
            return AssetOperationResult<PlanOccurrenceDto>.Invalid(new[] { exception.Message });
        }
    }

    private static bool IsSameSip(AutoPlan plan, SavePlanRequest request, IReadOnlyList<FundPosition> positions)
    {
        var existing = positions.FirstOrDefault(position => position.Id == plan.FundPositionId);
        var requested = positions.FirstOrDefault(position => position.Id == request.FundPositionId);

        return plan.Type == AutoPlanType.FundSip
            && existing is not null && requested is not null
            && FundIdentity.ClassKey(existing) == FundIdentity.ClassKey(requested)
            && plan.Amount == request.Amount
            && plan.Cycle == request.Cycle
            && plan.DayOfMonth == request.DayOfMonth
            && plan.DayOfWeek == request.DayOfWeek
            && plan.Time == request.Time
            && (request.Cycle != AutoPlanCycle.TradingDay || plan.TradingScope == request.TradingScope)
            && plan.IsActive;
    }

    private static string DefaultName(AutoPlanType type, string? positionName)
    {
        return type switch
        {
            AutoPlanType.SalaryIncome => "工资到账",
            AutoPlanType.BonusIncome => "年终奖",
            AutoPlanType.ProvidentDeposit => "公积金缴存",
            AutoPlanType.ProvidentWithdrawal => "公积金提取",
            _ => $"基金定投 · {positionName ?? "基金"}"
        };
    }

    private PlanDto Map(
        AutoPlan plan,
        IReadOnlyDictionary<Guid, string> positionNames,
        DateOnly today,
        IReadOnlyList<FundPosition>? positions = null)
    {
        string? positionName = plan.FundPositionId is Guid id ? positionNames.GetValueOrDefault(id) : null;
        var from = _dates.ToBusinessInstant(today, plan.Time) <= _dates.UtcNow ? today.AddDays(1) : today;
        var next = plan.IsActive ? PlanSchedule.GetNextDue(plan, from) : null;
        var position = positions?.FirstOrDefault(item => item.Id == plan.FundPositionId);

        return new PlanDto(
            plan.Id,
            plan.Type,
            plan.Name,
            plan.Amount,
            plan.Cycle,
            plan.DayOfMonth,
            plan.DayOfWeek,
            plan.Time,
            plan.StartDate,
            plan.GenerateFrom,
            plan.IsActive,
            plan.FundPositionId,
            positionName,
            next?.DueDate,
            plan.Version,
            position is null ? null : new FundPlanTarget(position.Name, position.Code, position.ShareClass),
            plan.IsActive ? PlanSchedule.GetDuePeriods(plan, from, from.AddDays(90)).Take(10).Select(period => period.DueDate).ToList() : [],
            plan.Fee,
            plan.TradingScope,
            plan.MonthOfYear);
    }

    public static PlanOccurrenceDto Map(PlanOccurrence occurrence)
    {
        return new PlanOccurrenceDto(
            occurrence.Id,
            occurrence.PlanId,
            occurrence.PlanName,
            occurrence.Type,
            occurrence.Amount,
            occurrence.DueDate,
            occurrence.DueTime,
            occurrence.Status,
            occurrence.RelatedRecordId,
            occurrence.ErrorMessage,
            occurrence.ExecutedAt,
            occurrence.PeriodKey,
            occurrence.PlanVersion,
            occurrence.Fee);
    }
    private sealed record PlanOverviewData(
        IReadOnlyList<AutoPlan> Plans,
        IReadOnlyList<PlanOccurrence> Pending,
        IReadOnlyList<FundPosition> Positions,
        decimal CashBalance,
        decimal ProvidentBalance);
}
