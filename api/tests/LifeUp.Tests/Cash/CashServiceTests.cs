using LifeUp.Application.Cash;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Cash;

public sealed class CashServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly BusinessToday = new(2026, 10, 21);

    [Fact]
    public async Task GetOverviewAsync_WithoutLedger_ReturnsNull()
    {
        var repository = new FakeLedgerRepository();
        var service = CreateCashService(repository);

        var overview = await service.GetOverviewAsync(CancellationToken.None);

        Assert.Null(overview);
    }

    [Fact]
    public async Task GetOverviewAsync_AfterInitialization_ReturnsOpeningBalance()
    {
        var context = await CreateContextAsync();

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(1000m, overview.Balance);
        Assert.Equal(BusinessToday, overview.AsOfDate);
        Assert.Equal(new DateOnly(2026, 10, 1), overview.From);
        Assert.Equal(new DateOnly(2026, 10, 31), overview.To);
        Assert.Equal(1000m, overview.OpeningBalance);
        Assert.Equal(0m, overview.Inflow);
        Assert.Equal(0m, overview.Outflow);
        Assert.Equal(0m, overview.AdjustmentTotal);
        Assert.Equal(0m, overview.NetChange);
        Assert.Empty(overview.Activities);
    }

    [Fact]
    public async Task GetOverviewAsync_WithEntries_ReportsFlowSeparatelyFromAdjustments()
    {
        var context = await CreateContextAsync();

        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Income, "工资", 500m),
            CancellationToken.None);
        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "餐饮", 35.60m, "午餐"),
            CancellationToken.None);

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(1464.40m, overview.Balance);
        Assert.Equal(1000m, overview.OpeningBalance);
        Assert.Equal(500m, overview.Inflow);
        Assert.Equal(35.60m, overview.Outflow);
        Assert.Equal(0m, overview.AdjustmentTotal);
        Assert.Equal(464.40m, overview.NetChange);
        Assert.Equal(2, overview.Activities.Count);
        Assert.All(overview.Activities, activity => Assert.Equal(CashActivityType.Daily, activity.Type));
        Assert.Contains(overview.Activities, activity => activity.Amount == 500m);
        Assert.Contains(overview.Activities, activity => activity.Amount == -35.60m && activity.Note == "午餐");
    }

    [Fact]
    public async Task GetOverviewAsync_WithPriorMonthEntries_IncludesThemInOpeningBalance()
    {
        var context = await CreateContextAsync(
            openingBalance: 1000m,
            startDate: new DateOnly(2026, 9, 11));

        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "餐饮", 100m, businessDate: new DateOnly(2026, 9, 30)),
            CancellationToken.None);
        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Income, "奖金", 50m),
            CancellationToken.None);

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(950m, overview.Balance);
        Assert.Equal(900m, overview.OpeningBalance);
        Assert.Equal(50m, overview.Inflow);
        Assert.Equal(0m, overview.Outflow);
        Assert.Equal(50m, overview.NetChange);
        Assert.Single(overview.Activities);
    }

    [Fact]
    public async Task ReconcileAsync_WithDifference_CreatesAdjustmentAndUpdatesCash()
    {
        var context = await CreateContextAsync();

        var result = await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(950m, "漏记支出", Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(CashReconcileStatus.Success, result.Status);
        Assert.NotNull(result.Result);
        Assert.False(result.Result.IsBalanced);
        Assert.Equal(-50m, result.Result.Difference);
        Assert.Equal(950m, result.Result.CashBalance);
        Assert.NotNull(result.Result.Adjustment);
        Assert.Equal(1000m, result.Result.Adjustment.PreviousBalance);
        Assert.Equal(950m, result.Result.Adjustment.NewBalance);
        Assert.Equal(-50m, result.Result.Adjustment.Difference);
        Assert.Equal("漏记支出", result.Result.Adjustment.Reason);
        Assert.Single(context.Repository.Adjustments);

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);
        var ledgerOverview = await context.Ledger.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(950m, overview.Balance);
        Assert.Equal(1000m, overview.OpeningBalance);
        Assert.Equal(-50m, overview.AdjustmentTotal);
        Assert.Equal(-50m, overview.NetChange);
        var activity = Assert.Single(overview.Activities);
        Assert.Equal(CashActivityType.Adjustment, activity.Type);
        Assert.Equal("余额调整", activity.Title);
        Assert.Equal(-50m, activity.Amount);
        Assert.Equal(1000m, activity.PreviousBalance);
        Assert.Equal(950m, activity.NewBalance);
        Assert.NotNull(ledgerOverview);
        Assert.Equal(950m, ledgerOverview.TotalAssets);
        Assert.False(ledgerOverview.Month.HasRecords);
        Assert.Equal(0m, ledgerOverview.Month.Expense);
    }

    [Fact]
    public async Task ReconcileAsync_UpdatesAsOfDateToBusinessToday()
    {
        var context = await CreateContextAsync(startDate: new DateOnly(2026, 10, 1));

        await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(900m, "首次核对", Guid.NewGuid()),
            CancellationToken.None);
        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(BusinessToday, overview.AsOfDate);
    }

    [Fact]
    public async Task ReconcileAsync_WithEqualBalance_ReturnsBalancedWithoutAdjustment()
    {
        var context = await CreateContextAsync();

        var result = await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(1000m, null, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(CashReconcileStatus.Success, result.Status);
        Assert.NotNull(result.Result);
        Assert.True(result.Result.IsBalanced);
        Assert.Equal(0m, result.Result.Difference);
        Assert.Equal(1000m, result.Result.CashBalance);
        Assert.Null(result.Result.Adjustment);
        Assert.Empty(context.Repository.Adjustments);
        Assert.Equal(2, context.Repository.SaveCount);
        Assert.Single(context.Repository.MutationReceipts);
    }

    [Fact]
    public async Task ReconcileAsync_WithDifferenceAndBlankReason_ReturnsInvalid()
    {
        var context = await CreateContextAsync();

        var result = await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(950m, "  ", Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(CashReconcileStatus.Invalid, result.Status);
        Assert.Contains("调整原因不能为空。", result.Errors);
        Assert.Empty(context.Repository.Adjustments);
    }

    [Theory]
    [InlineData(-0.01, "核对后的现金余额不能为负数。")]
    [InlineData(10.001, "核对后的现金余额最多保留两位小数。")]
    [InlineData(1000000000.01, "核对后的现金余额超出允许范围。")]
    public async Task ReconcileAsync_WithInvalidBalance_ReturnsInvalid(decimal balance, string expectedError)
    {
        var context = await CreateContextAsync();

        var result = await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(balance, "核对", Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(CashReconcileStatus.Invalid, result.Status);
        Assert.Contains(expectedError, result.Errors);
    }

    [Fact]
    public async Task ReconcileAsync_WithoutLedger_ReturnsNotFound()
    {
        var service = CreateCashService(new FakeLedgerRepository());

        var result = await service.ReconcileAsync(
            new ReconcileCashRequest(100m, "核对", Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(CashReconcileStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task CreateAsync_AfterReconciliation_UsesAdjustedBalance()
    {
        var context = await CreateContextAsync();

        await context.Cash.ReconcileAsync(
            new ReconcileCashRequest(950m, "漏记支出", Guid.NewGuid()),
            CancellationToken.None);

        var rejected = await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "购物", 951m),
            CancellationToken.None);
        var accepted = await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "购物", 950m),
            CancellationToken.None);

        Assert.Equal(EntryOperationStatus.Invalid, rejected.Status);
        Assert.Contains(rejected.Errors, error => error.Contains("现金余额不足"));
        Assert.Equal(EntryOperationStatus.Created, accepted.Status);
        Assert.NotNull(accepted.Result);
        Assert.Equal(0m, accepted.Result.CashBalance);
    }

    [Fact]
    public async Task GetOverviewAsync_AfterEntryUpdateAndReverse_ReflectsCurrentCashOnly()
    {
        var context = await CreateContextAsync();
        var created = await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "餐饮", 100m),
            CancellationToken.None);

        await context.Entries.UpdateAsync(
            created.Result!.Entry.Id,
            new UpdateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 150m, BusinessToday, null, Guid.NewGuid()),
            CancellationToken.None);
        await context.Entries.ReverseAsync(
            created.Result.Entry.Id,
            new ReverseLedgerEntryRequest("重复记录", Guid.NewGuid()),
            CancellationToken.None);

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(1000m, overview.Balance);
        Assert.Equal(1000m, overview.OpeningBalance);
        Assert.Equal(0m, overview.Inflow);
        Assert.Equal(0m, overview.Outflow);
        Assert.Equal(0m, overview.NetChange);
        Assert.Empty(overview.Activities);
    }

    [Fact]
    public async Task GetOverviewAsync_SeparatesDailyFlowFromAssetTransfers()
    {
        var context = await CreateContextAsync(openingBalance: 5000m);
        var ledger = await context.Repository.GetAsync(CancellationToken.None);

        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Income, "工资", 2000m),
            CancellationToken.None);
        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "餐饮", 300m),
            CancellationToken.None);

        var goldBuy = AssetTransaction.CreateGoldBuy(
            ledger!.Id,
            2m,
            1000m,
            500m,
            BusinessToday,
            null,
            Guid.NewGuid(),
            Now);
        var providentWithdraw = AssetTransaction.CreateProvidentWithdrawal(
            ledger.Id,
            400m,
            BusinessToday,
            "租房提取",
            Guid.NewGuid(),
            Now);

        await context.Repository.AddAssetTransactionAsync(goldBuy, CancellationToken.None);
        await context.Repository.AddAssetTransactionAsync(providentWithdraw, CancellationToken.None);
        ledger.CashAccount!.ApplyCashEffect(-600m, BusinessToday, Now);

        var overview = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(6100m, overview.Balance);
        Assert.Equal(2000m, overview.DailyInflow);
        Assert.Equal(300m, overview.DailyOutflow);
        Assert.Equal(1700m, overview.DailyNet);
        Assert.Equal(400m, overview.AssetTransferInflow);
        Assert.Equal(1000m, overview.AssetTransferOutflow);
        Assert.Equal(-600m, overview.AssetTransferNet);
        Assert.Equal(2400m, overview.Inflow);
        Assert.Equal(1300m, overview.Outflow);
        Assert.Equal(1100m, overview.NetChange);
        Assert.Equal(5000m, overview.OpeningBalance);
    }

    [Fact]
    public async Task GetOverviewAsync_ForHistoricalMonth_ComputesExactPeriodOpeningAndNetChange()
    {
        var context = await CreateContextAsync(
            openingBalance: 1000m,
            startDate: new DateOnly(2026, 9, 1));

        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Expense, "餐饮", 120m, businessDate: new DateOnly(2026, 9, 15)),
            CancellationToken.None);
        await context.Entries.CreateAsync(
            EntryRequest(LedgerEntryKind.Income, "工资", 500m, businessDate: new DateOnly(2026, 10, 5)),
            CancellationToken.None);

        var september = await context.Cash.GetOverviewAsync(new DateOnly(2026, 9, 1), CancellationToken.None);

        Assert.NotNull(september);
        Assert.Equal(1380m, september.Balance);
        Assert.Equal(new DateOnly(2026, 9, 1), september.LedgerStartDate);
        Assert.Equal(new DateOnly(2026, 9, 1), september.From);
        Assert.Equal(new DateOnly(2026, 9, 30), september.To);
        Assert.Equal(1000m, september.OpeningBalance);
        Assert.Equal(-120m, september.NetChange);
        Assert.Equal(-120m, september.DailyNet);
        Assert.Single(september.Activities);
    }

    [Fact]
    public async Task GetOverviewAsync_UsesCashOpeningCoverageAndIgnoresFutureFacts()
    {
        var context = await CreateContextAsync(startDate: new DateOnly(2026, 8, 1));
        var ledger = await context.Repository.GetAsync(CancellationToken.None);
        Assert.NotNull(ledger);
        var cashOpening = new DateOnly(2026, 9, 18);
        ledger.CashAccount.SetOpening(1000m, cashOpening);

        var futureDate = BusinessToday.AddDays(1);
        var futureEntry = LedgerEntry.Create(
            ledger.Id, LedgerEntryKind.Income, "工资", 250m, futureDate, futureDate,
            null, LedgerEntrySource.Manual, Guid.NewGuid(), Now);
        await context.Repository.AddEntryAsync(futureEntry, CancellationToken.None);

        var august = await context.Cash.GetOverviewAsync(new DateOnly(2026, 8, 1), CancellationToken.None);
        var september = await context.Cash.GetOverviewAsync(cashOpening, CancellationToken.None);
        var october = await context.Cash.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(august);
        Assert.Equal(new DateOnly(2026, 8, 1), august.LedgerStartDate);
        Assert.Equal(cashOpening, august.CashCoverageStartDate);
        Assert.False(august.HasOpeningCoverage);
        Assert.NotNull(september);
        Assert.True(september.HasOpeningCoverage);
        Assert.Equal(1000m, september.OpeningBalance);
        Assert.NotNull(october);
        Assert.Empty(october.Activities);
        Assert.Equal(0m, october.NetChange);
    }

    [Fact]
    public async Task GetOverviewAsync_WithActiveSipPlans_CalculatesUpcomingOutflowWithoutDoubleCounting()
    {
        var repository = new FakeLedgerRepository();
        var planRepository = new FakePlanRepository();
        var businessDateProvider = new BusinessDateProvider(new FixedTimeProvider(Now));
        var ledgerService = new LedgerService(repository, businessDateProvider);

        await ledgerService.InitializeAsync(
            new InitializeLedgerRequest(new DateOnly(2026, 10, 1), 1000m),
            CancellationToken.None);

        var ledger = (await repository.GetAsync(CancellationToken.None))!;
        var monthlySip = AutoPlan.Create(
            ledger.Id,
            AutoPlanType.FundSip,
            "月定投",
            600m,
            AutoPlanCycle.Monthly,
            25,
            null,
            new TimeOnly(9, 0),
            new DateOnly(2026, 10, 1),
            Guid.NewGuid(),
            Now);
        var weeklySip = AutoPlan.Create(
            ledger.Id,
            AutoPlanType.FundSip,
            "周定投",
            200m,
            AutoPlanCycle.Weekly,
            null,
            3,
            new TimeOnly(9, 0),
            new DateOnly(2026, 10, 1),
            Guid.NewGuid(),
            Now);
        var salaryPlan = AutoPlan.Create(
            ledger.Id,
            AutoPlanType.SalaryIncome,
            "工资",
            8000m,
            AutoPlanCycle.Monthly,
            25,
            null,
            new TimeOnly(9, 0),
            new DateOnly(2026, 10, 1),
            null,
            Now);

        await planRepository.AddPlanAsync(monthlySip, CancellationToken.None);
        await planRepository.AddPlanAsync(weeklySip, CancellationToken.None);
        await planRepository.AddPlanAsync(salaryPlan, CancellationToken.None);

        var pausedSip = AutoPlan.Create(
            ledger.Id, AutoPlanType.FundSip, "暂停定投", 70m, AutoPlanCycle.Monthly, 21, null,
            new TimeOnly(9, 0), new DateOnly(2026, 10, 1), Guid.NewGuid(), Now);
        pausedSip.Pause(Now);
        await planRepository.AddPlanAsync(pausedSip, CancellationToken.None);
        var waiting = PlanOccurrence.Create(pausedSip, "2026-10", BusinessToday, new TimeOnly(9, 0), Now);
        waiting.Wait("暂停前未执行", Now);
        await planRepository.AddOccurrenceAsync(waiting, CancellationToken.None);

        var oldFailure = PlanOccurrence.Create(
            weeklySip, "W2026-10-07", new DateOnly(2026, 10, 7), new TimeOnly(9, 0), Now);
        oldFailure.Fail("已过自动重试日", Now);
        await planRepository.AddOccurrenceAsync(oldFailure, CancellationToken.None);

        // 10/14 停机漏建，10/21 已有可重试期次，10/28 已跳过。
        var retryable = PlanOccurrence.Create(weeklySip, "W2026-10-21", BusinessToday, new TimeOnly(9, 0), Now);
        retryable.Fail("暂时失败", Now);
        await planRepository.AddOccurrenceAsync(retryable, CancellationToken.None);
        var skipped = PlanOccurrence.Create(
            weeklySip, "W2026-10-28", new DateOnly(2026, 10, 28), new TimeOnly(9, 0), Now);
        skipped.Skip(Now);
        await planRepository.AddOccurrenceAsync(skipped, CancellationToken.None);

        var service = new CashService(repository, businessDateProvider, planRepository);
        var overview = await service.GetOverviewAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.NotNull(overview.UpcomingSip);
        Assert.Equal(2, overview.UpcomingSip.ActivePlanCount);
        Assert.Equal(1000m, overview.UpcomingSip.Next7DaysAmount);
        Assert.Equal(3, overview.UpcomingSip.Next7DaysCount);
        Assert.Equal(1000m, overview.UpcomingSip.MonthRemainingAmount);
        Assert.Equal(3, overview.UpcomingSip.MonthRemainingCount);
        Assert.Equal(200m, overview.UpcomingSip.OverduePendingAmount);
        Assert.Equal(1, overview.UpcomingSip.OverduePendingCount);
        Assert.Equal(270m, overview.UpcomingSip.ManualActionAmount);
        Assert.Equal(2, overview.UpcomingSip.ManualActionCount);
        Assert.Equal(1, planRepository.FundSipReadCount);
    }

    private static async Task<TestContext> CreateContextAsync(
        decimal openingBalance = 1000m,
        DateOnly? startDate = null)
    {
        var repository = new FakeLedgerRepository();
        var businessDateProvider = new BusinessDateProvider(new FixedTimeProvider(Now));
        var ledgerService = new LedgerService(repository, businessDateProvider);

        await ledgerService.InitializeAsync(
            new InitializeLedgerRequest(startDate ?? BusinessToday, openingBalance),
            CancellationToken.None);

        return new TestContext(
            repository,
            ledgerService,
            new LedgerEntryService(repository, businessDateProvider),
            new CashService(repository, businessDateProvider));
    }

    private static CashService CreateCashService(FakeLedgerRepository repository)
    {
        return new CashService(repository, new BusinessDateProvider(new FixedTimeProvider(Now)));
    }

    private static CreateLedgerEntryRequest EntryRequest(
        LedgerEntryKind kind,
        string category,
        decimal amount,
        string? note = null,
        DateOnly? businessDate = null)
    {
        return new CreateLedgerEntryRequest(
            kind,
            category,
            amount,
            businessDate ?? BusinessToday,
            note,
            Guid.NewGuid());
    }

    private sealed record TestContext(
        FakeLedgerRepository Repository,
        LedgerService Ledger,
        LedgerEntryService Entries,
        CashService Cash);

    private sealed class FakePlanRepository : IPlanRepository
    {
        private readonly List<AutoPlan> _plans = [];
        private readonly List<PlanOccurrence> _occurrences = [];

        public int FundSipReadCount { get; private set; }

        public Task<IReadOnlyList<FundSipPlanOccurrences>> GetFundSipPlansWithOccurrencesAsync(
            Guid ledgerId,
            CancellationToken cancellationToken)
        {
            FundSipReadCount++;
            var occurrences = _occurrences.Where(item => item.LedgerId == ledgerId).ToLookup(item => item.PlanId);
            IReadOnlyList<FundSipPlanOccurrences> result = _plans
                .Where(plan => plan.LedgerId == ledgerId && plan.Type == AutoPlanType.FundSip)
                .Select(plan => new FundSipPlanOccurrences(plan, occurrences[plan.Id].ToList()))
                .ToList();
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<AutoPlan>> GetPlansAsync(Guid ledgerId, CancellationToken cancellationToken)
        {
            IReadOnlyList<AutoPlan> result = _plans.Where(plan => plan.LedgerId == ledgerId).ToList();
            return Task.FromResult(result);
        }

        public Task<AutoPlan?> GetPlanForUpdateAsync(Guid ledgerId, Guid planId, CancellationToken cancellationToken)
        {
            return Task.FromResult(_plans.FirstOrDefault(plan => plan.LedgerId == ledgerId && plan.Id == planId));
        }

        public Task AddPlanAsync(AutoPlan plan, CancellationToken cancellationToken)
        {
            _plans.Add(plan);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<PlanOccurrence>> GetOccurrencesByPlanAsync(Guid planId, CancellationToken cancellationToken)
        {
            IReadOnlyList<PlanOccurrence> result = _occurrences.Where(item => item.PlanId == planId).ToList();
            return Task.FromResult(result);
        }

        public void RemovePlan(AutoPlan plan) => _plans.Remove(plan);

        public void RemoveOccurrences(IEnumerable<PlanOccurrence> occurrences)
        {
            foreach (var occurrence in occurrences)
            {
                _occurrences.Remove(occurrence);
            }
        }

        public Task<IReadOnlyList<PlanOccurrence>> GetOccurrencesAsync(
            Guid ledgerId,
            DateOnly? from,
            DateOnly? to,
            int take,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<PlanOccurrence> result = _occurrences.Where(item => item.LedgerId == ledgerId).Take(take).ToList();
            return Task.FromResult(result);
        }

        public Task<(IReadOnlyList<PlanOccurrence> Items, int Total)> GetOccurrencePageAsync(
            Guid ledgerId,
            int skip,
            int take,
            CancellationToken cancellationToken)
        {
            var matched = _occurrences.Where(item => item.LedgerId == ledgerId).ToList();
            IReadOnlyList<PlanOccurrence> page = matched.Skip(skip).Take(take).ToList();
            return Task.FromResult((page, matched.Count));
        }

        public Task<IReadOnlyList<PlanOccurrence>> GetPendingOccurrencesAsync(
            Guid ledgerId,
            DateOnly? dueThrough,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<PlanOccurrence> result = _occurrences
                .Where(item => item.LedgerId == ledgerId && item.Status == PlanOccurrenceStatus.Pending)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<IReadOnlyDictionary<Guid, HashSet<string>>> GetOccurrenceKeysAsync(
            Guid ledgerId,
            IReadOnlyCollection<Guid> planIds,
            CancellationToken cancellationToken)
        {
            IReadOnlyDictionary<Guid, HashSet<string>> result = _occurrences
                .Where(item => item.LedgerId == ledgerId && planIds.Contains(item.PlanId))
                .GroupBy(item => item.PlanId)
                .ToDictionary(group => group.Key, group => group.Select(item => item.PeriodKey).ToHashSet());
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<PlanOccurrence>> GetActionableOccurrencesAsync(Guid ledgerId, CancellationToken cancellationToken)
        {
            IReadOnlyList<PlanOccurrence> result = _occurrences
                .Where(item => item.LedgerId == ledgerId
                    && item.Status is PlanOccurrenceStatus.Pending or PlanOccurrenceStatus.Waiting or PlanOccurrenceStatus.Failed)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<PlanOccurrence?> GetOccurrenceForUpdateAsync(Guid ledgerId, Guid occurrenceId, CancellationToken cancellationToken)
        {
            return Task.FromResult(_occurrences.FirstOrDefault(item => item.LedgerId == ledgerId && item.Id == occurrenceId));
        }

        public Task<PlanOccurrence?> FindOccurrenceAsync(Guid planId, string periodKey, CancellationToken cancellationToken)
        {
            return Task.FromResult(_occurrences.FirstOrDefault(item => item.PlanId == planId && item.PeriodKey == periodKey));
        }

        public Task AddOccurrenceAsync(PlanOccurrence occurrence, CancellationToken cancellationToken)
        {
            _occurrences.Add(occurrence);
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
