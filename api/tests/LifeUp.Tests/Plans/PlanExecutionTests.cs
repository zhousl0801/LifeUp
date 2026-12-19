using LifeUp.Tests.Quotes;
using LifeUp.Application.Assets;
using LifeUp.Application.Funds;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Application.Provident;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Ledgers;
using LifeUp.Domain.Plans;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LifeUp.Tests.Plans;

[Collection("PlanExecution")]
public sealed class PlanExecutionTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetOccurrencePage_ReturnsTenMostRecentAndTotal()
    {
        await using var context = await CreateAsync(1000m);
        var plan = AutoPlan.Create(context.LedgerId, AutoPlanType.SalaryIncome, "工资到账", 100m,
            AutoPlanCycle.Monthly, 15, null, new TimeOnly(9, 0), Today, null, Now);
        await context.PlanRepo.AddPlanAsync(plan, CancellationToken.None);

        for (var index = 0; index < 25; index++)
        {
            var occurrence = PlanOccurrence.Create(plan, $"M2026-{index + 1:D2}", Today.AddDays(index),
                new TimeOnly(9, 0), Now);
            await context.PlanRepo.AddOccurrenceAsync(occurrence, CancellationToken.None);
        }

        await context.PlanRepo.SaveChangesAsync(CancellationToken.None);

        var first = await context.Plans.GetOccurrencePageAsync(1, 10, CancellationToken.None);
        var third = await context.Plans.GetOccurrencePageAsync(3, 10, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal(25, first.TotalCount);
        Assert.Equal(10, first.Items.Count);
        Assert.Equal(Today.AddDays(24), first.Items[0].DueDate);
        Assert.NotNull(third);
        Assert.Equal(5, third.Items.Count);
        Assert.Equal(Today, third.Items[^1].DueDate);
    }

    [Fact]
    public async Task RunDue_ExecutesAllFourPlanTypesAndDoesNotDuplicate()
    {
        await using var context = await CreateAsync(10000m);
        await context.Provident.DepositAsync(new(1000m, Today.AddDays(-10), "初始公积金", Guid.NewGuid()), CancellationToken.None);
        var position = await CreatePositionAsync(context);

        await SavePlanAsync(context, AutoPlanType.SalaryIncome, 1000m, null, null, new TimeOnly(9, 0), Today);
        await SavePlanAsync(context, AutoPlanType.ProvidentDeposit, 500m, null, null, new TimeOnly(9, 0), Today);
        await SavePlanAsync(context, AutoPlanType.ProvidentWithdrawal, 200m, null, null, new TimeOnly(9, 0), Today);
        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);

        var first = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(4, first.Completed);
        Assert.Equal(0, first.Waiting);
        Assert.Equal(0, first.Failed);
        Assert.Equal(10900m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(1300m, (await context.Provident.GetOverviewAsync(CancellationToken.None))!.Balance);
        Assert.Equal(300m, (await context.Funds.GetOverviewAsync(CancellationToken.None))!.PendingAmount);
        Assert.Equal(4, (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 100, CancellationToken.None))
            .Count(occurrence => occurrence.Status == PlanOccurrenceStatus.Completed));

        var second = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, second.CreatedOccurrences);
        Assert.Equal(0, second.Completed);
        Assert.Equal(10900m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Single(
            await context.Repository.GetAssetTransactionsAsync(
                context.LedgerId, AssetType.Fund, null, null, 100, CancellationToken.None),
            transaction => transaction.Kind == AssetTransactionKind.FundBuyPending);
    }

    [Fact]
    public async Task SavePlan_WithFeeNotLessThanAmount_ReturnsInvalid()
    {
        await using var context = await CreateAsync(10000m);
        var position = await CreatePositionAsync(context);

        var result = await context.Plans.SaveAsync(
            Request(AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today, fee: 300m),
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Invalid, result.Status);
        Assert.Contains(result.Errors, error => error.Contains("申购费"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunDue_WithExternalLedgerUpdate_UsesLatestVersionOnFirstWrite(bool hasTrackedLedger)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var context = await CreateAsync(1000m, options);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);

        await using var external = new AppDbContext(options);
        var interceptor = new UpdateLedgerAfterPlanGenerationBegins(external, hasTrackedLedger);
        var executionOptions = new DbContextOptionsBuilder<AppDbContext>(options).AddInterceptors(interceptor).Options;
        await using var executionDb = new AppDbContext(executionOptions);
        var repository = new LedgerRepository(executionDb);
        var planRepository = new PlanRepository(executionDb);

        if (hasTrackedLedger)
        {
            await repository.GetForUpdateAsync(CancellationToken.None);
        }

        var execution = new PlanExecutionService(
            repository,
            planRepository,
            context.Dates,
            new LedgerEntryService(repository, context.Dates),
            new ProvidentFundService(repository, context.Dates),
            new FundService(repository, context.Dates));

        var run = await execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, run.CreatedOccurrences);
        Assert.Equal(1, run.Completed);
        Assert.Equal(0, run.Failed);
        Assert.NotNull(interceptor.UpdatedVersion);
        Assert.Equal(interceptor.UpdatedVersion.Value, Assert.Single(interceptor.LedgerVersionsAtMutationSave));
        var occurrence = Assert.Single(await executionDb.PlanOccurrences.AsNoTracking().ToListAsync());
        Assert.Equal(PlanOccurrenceStatus.Completed, occurrence.Status);
        Assert.Equal(700m, (await executionDb.CashAccounts.AsNoTracking().SingleAsync()).Balance);
    }

    [Fact]
    public async Task RunDue_FundSipWithFee_RecordsPendingBuyWithPlanFee()
    {
        await using var context = await CreateAsync(10000m);
        var position = await CreatePositionAsync(context);

        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today, fee: 2m);

        var result = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, result.Completed);
        var overview = await context.Funds.GetOverviewAsync(CancellationToken.None);
        Assert.NotNull(overview);
        Assert.Equal(9700m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.NotNull(overview.PendingBuys);
        Assert.Single(overview.PendingBuys);
        Assert.Equal(2m, overview.PendingBuys[0]!.Fee);
    }

    [Fact]
    public async Task RunDue_WithInsufficientCash_LeavesFundSipWaitingAndCanBeRetried()
    {
        await using var context = await CreateAsync(100m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);
        await SavePlanAsync(context, AutoPlanType.ProvidentDeposit, 200m, null, null, new TimeOnly(9, 0), Today);

        var first = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, first.Completed);
        Assert.Equal(1, first.Waiting);
        Assert.Equal(100m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(200m, (await context.Provident.GetOverviewAsync(CancellationToken.None))!.Balance);
        var waiting = (await context.PlanRepo.GetPendingOccurrencesAsync(context.LedgerId, null, CancellationToken.None));
        Assert.Empty(waiting);
        var all = await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None);
        var sipOccurrence = all.Single(occurrence => occurrence.Type == AutoPlanType.FundSip);
        Assert.Equal(PlanOccurrenceStatus.Waiting, sipOccurrence.Status);
        Assert.Contains("现金余额不足", sipOccurrence.ErrorMessage);

        await new LedgerEntryService(context.Repository, context.Dates).CreateAsync(
            new(LedgerEntryKind.Income, "其他收入", 500m, Today, null, Guid.NewGuid()), CancellationToken.None);
        var retry = await context.Plans.RetryOccurrenceAsync(
            sipOccurrence.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);
        Assert.Equal(AssetOperationStatus.Success, retry.Status);

        var second = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, second.Completed);
        Assert.Equal(300m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(300m, (await context.Funds.GetOverviewAsync(CancellationToken.None))!.PendingAmount);
    }

    [Fact]
    public async Task RecordOccurrence_CompletesWaitingOccurrenceAfterCashTopUp()
    {
        await using var context = await CreateAsync(100m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);

        var first = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, first.Waiting);
        var occurrence = (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None))
            .Single();

        var insufficient = await context.Execution.RecordOccurrenceAsync(
            occurrence.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, insufficient.Status);
        Assert.False(insufficient.Result!.Recorded);
        Assert.Contains("现金余额不足", insufficient.Result.Error);
        Assert.Equal(PlanOccurrenceStatus.Waiting, insufficient.Result.Occurrence.Status);
        Assert.Equal(100m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);

        await new LedgerEntryService(context.Repository, context.Dates).CreateAsync(
            new(LedgerEntryKind.Income, "其他收入", 500m, Today, null, Guid.NewGuid()), CancellationToken.None);

        var request = new PlanActionRequest(Guid.NewGuid());
        var recorded = await context.Execution.RecordOccurrenceAsync(occurrence.Id, request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, recorded.Status);
        Assert.True(recorded.Result!.Recorded);
        Assert.Null(recorded.Result.Error);
        Assert.Equal(PlanOccurrenceStatus.Completed, recorded.Result.Occurrence.Status);
        Assert.Equal(300m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(300m, (await context.Funds.GetOverviewAsync(CancellationToken.None))!.PendingAmount);

        var replay = await context.Execution.RecordOccurrenceAsync(occurrence.Id, request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, replay.Status);
        Assert.True(replay.Result!.Recorded);
        Assert.Equal(300m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(300m, (await context.Funds.GetOverviewAsync(CancellationToken.None))!.PendingAmount);

        var repeated = await context.Execution.RecordOccurrenceAsync(
            occurrence.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Invalid, repeated.Status);
    }

    [Fact]
    public async Task RecordOccurrence_WithCompletedOccurrence_ReturnsInvalid()
    {
        await using var context = await CreateAsync(1000m);
        await SavePlanAsync(context, AutoPlanType.SalaryIncome, 100m, null, null, new TimeOnly(9, 0), Today);
        await context.Execution.RunDueAsync(CancellationToken.None);
        var occurrence = (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None))
            .Single();

        var completed = await context.Execution.RecordOccurrenceAsync(
            occurrence.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Invalid, completed.Status);
        Assert.Contains(completed.Errors, error => error.Contains("不能补记"));
        Assert.Equal(1100m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
    }

    [Fact]
    public async Task PauseAndResume_DoNotBackfillPausedPeriods()
    {
        await using var context = await CreateAsync(1000m);
        var plan = await SavePlanAsync(context, AutoPlanType.SalaryIncome, 100m, null, null, new TimeOnly(9, 0), Today);
        await context.Plans.PauseAsync(plan.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);

        var paused = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, paused.CreatedOccurrences);
        Assert.Empty(await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None));

        await context.Plans.ResumeAsync(plan.Id, new PlanActionRequest(Guid.NewGuid()), CancellationToken.None);
        var resumed = await context.Execution.RunDueAsync(CancellationToken.None);
        var overview = await context.Plans.GetOverviewAsync(CancellationToken.None);

        Assert.Equal(0, resumed.CreatedOccurrences);
        Assert.NotNull(overview);
        Assert.Equal(Today.AddDays(1), overview.Plans.Single().GenerateFrom);
        Assert.Equal(1000m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
    }

    [Fact]
    public async Task DeletePlan_RemovesPlanAndOccurrencesButKeepsRecordedEntries()
    {
        await using var context = await CreateAsync(1000m);
        var plan = await SavePlanAsync(context, AutoPlanType.SalaryIncome, 100m, null, null, new TimeOnly(9, 0), Today);
        await context.Execution.RunDueAsync(CancellationToken.None);

        var request = new PlanActionRequest(Guid.NewGuid());
        var deleted = await context.Plans.DeleteAsync(plan.Id, request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, deleted.Status);
        var overview = await context.Plans.GetOverviewAsync(CancellationToken.None);
        Assert.NotNull(overview);
        Assert.Empty(overview.Plans);
        Assert.Empty(overview.PendingOccurrences);
        Assert.Empty(await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None));
        Assert.Equal(1100m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);

        var replay = await context.Plans.DeleteAsync(plan.Id, request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, replay.Status);
    }

    [Fact]
    public async Task MainPlanAndDuplicateFundSip_AreRejected()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.SalaryIncome, 100m, null, null, new TimeOnly(9, 0), Today);
        var duplicateSalary = await context.Plans.SaveAsync(
            Request(AutoPlanType.SalaryIncome, 200m, null, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today),
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Invalid, duplicateSalary.Status);

        await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);
        var duplicateSip = await context.Plans.SaveAsync(
            Request(AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today),
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Conflict, duplicateSip.Status);
    }

    [Fact]
    public async Task PlanUpdate_DoesNotChangeExistingOccurrenceAmount()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var plan = await SavePlanAsync(context, AutoPlanType.FundSip, 300m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today);
        await context.Execution.RunDueAsync(CancellationToken.None);
        var before = (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None)).Single();

        var update = await context.Plans.SaveAsync(
            Request(AutoPlanType.FundSip, 500m, position, AutoPlanCycle.Monthly, new TimeOnly(9, 0), Today) with
            {
                Id = plan.Id,
                ExpectedVersion = 0
            },
            CancellationToken.None);
        var after = (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 10, CancellationToken.None)).Single();

        Assert.Equal(AssetOperationStatus.Success, update.Status);
        Assert.Equal(500m, update.Result!.Amount);
        Assert.Equal(300m, before.Amount);
        Assert.Equal(300m, after.Amount);
    }

    [Fact]
    public async Task TradingDaySave_BeforeCutoffStartsTodayWithoutCashChange()
    {
        await using var context = await CreateAsync(1000m);
        await CreatePositionAsync(context);
        var request = Request(AutoPlanType.FundSip, 100m, null, AutoPlanCycle.TradingDay, new TimeOnly(11, 0), Today)
            with
        { FundTarget = new("测试基金", "000001", "A") };

        var saved = await context.Plans.SaveAsync(request, CancellationToken.None);
        var retried = await context.Plans.SaveAsync(request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Created, saved.Status);
        Assert.Equal(Today, saved.Result!.StartDate);
        Assert.Equal(Today, saved.Result.NextDueDate);
        Assert.Equal(saved.Result.Id, retried.Result!.Id);
        Assert.Equal("000001", saved.Result.FundTarget!.Code);
        Assert.Equal(1000m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(0, (await context.Execution.RunDueAsync(CancellationToken.None)).CreatedOccurrences);
        Assert.Single((await context.Plans.GetOverviewAsync(CancellationToken.None))!.Plans);
    }

    [Fact]
    public async Task TradingDaySave_AfterCutoffStartsNextTradingDay()
    {
        await using var context = await CreateAsync(1000m);
        await CreatePositionAsync(context);
        var afterCutoff = new BusinessDateProvider(new FixedTimeProvider(Now.AddHours(5)));
        var plans = new PlanService(context.Repository, context.PlanRepo, afterCutoff);
        var request = Request(AutoPlanType.FundSip, 100m, null, AutoPlanCycle.TradingDay, new TimeOnly(11, 0), Today)
            with
        { FundTarget = new("测试基金", "000001", "A") };

        var saved = await plans.SaveAsync(request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Created, saved.Status);
        Assert.Equal(Today.AddDays(1), saved.Result!.StartDate);
        Assert.Equal(Today.AddDays(1), saved.Result.NextDueDate);
    }

    [Fact]
    public async Task TradingDayRun_RetriesWithoutDuplicateBuy()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.TradingDay, new TimeOnly(9, 0), Today);
        var dueDates = new BusinessDateProvider(new FixedTimeProvider(Now.AddHours(2)));
        var funds = new FundService(context.Repository, dueDates);
        var execution = new PlanExecutionService(context.Repository, context.PlanRepo, dueDates,
            new LedgerEntryService(context.Repository, dueDates), new ProvidentFundService(context.Repository, dueDates), funds);

        Assert.Equal(1, (await execution.RunDueAsync(CancellationToken.None)).Completed);
        Assert.Equal(0, (await execution.RunDueAsync(CancellationToken.None)).Completed);
        Assert.Equal(900m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
        Assert.Equal(100m, (await funds.GetOverviewAsync(CancellationToken.None))!.PendingAmount);
        Assert.Equal("T2026-10-21", (await context.PlanRepo.GetOccurrencesAsync(context.LedgerId, null, null, 100, CancellationToken.None)).Single().PeriodKey);
    }

    [Fact]
    public async Task TradingDayRun_AfterCutoff_UsesPlanDueDateAsTradeDate()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.TradingDay, new TimeOnly(12, 30), Today);

        var lateDates = new BusinessDateProvider(new FixedTimeProvider(Now.AddHours(8)));
        var lateFunds = new FundService(context.Repository, lateDates);
        var lateExecution = new PlanExecutionService(
            context.Repository,
            context.PlanRepo,
            lateDates,
            new LedgerEntryService(context.Repository, lateDates),
            new ProvidentFundService(context.Repository, lateDates),
            lateFunds);

        var result = await lateExecution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, result.Completed);
        var pending = Assert.Single(
            await context.Repository.GetAssetTransactionsAsync(
                context.LedgerId, AssetType.Fund, null, null, 100, CancellationToken.None),
            transaction => transaction.Kind == AssetTransactionKind.FundBuyPending);
        Assert.Equal(Today, pending.FundTradeDate);
        var overview = await lateFunds.GetOverviewAsync(CancellationToken.None);
        Assert.Equal(Today.AddDays(2), Assert.Single(overview!.PendingBuys!).ConfirmationDate);
    }

    [Fact]
    public async Task TradingDayRun_PlanTimeAfterCutoff_UsesNextTradingDayAsTradeDate()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.TradingDay, new TimeOnly(16, 0), Today);

        var lateDates = new BusinessDateProvider(new FixedTimeProvider(Now.AddHours(8)));
        var lateFunds = new FundService(context.Repository, lateDates);
        var lateExecution = new PlanExecutionService(
            context.Repository,
            context.PlanRepo,
            lateDates,
            new LedgerEntryService(context.Repository, lateDates),
            new ProvidentFundService(context.Repository, lateDates),
            lateFunds);

        var result = await lateExecution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, result.Completed);
        var pending = Assert.Single(
            await context.Repository.GetAssetTransactionsAsync(
                context.LedgerId, AssetType.Fund, null, null, 100, CancellationToken.None),
            transaction => transaction.Kind == AssetTransactionKind.FundBuyPending);
        Assert.Equal(Today.AddDays(1), pending.FundTradeDate);
    }

    [Fact]
    public async Task DuplicateSip_AcrossSourcesEditAndResume_ReturnsConflict()
    {
        await using var context = await CreateAsync(1000m);
        var firstPosition = await CreatePositionAsync(context);
        var alias = await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)),
            new("基金别名", "000001", "A", "另一来源", 1m, 10m, 10m, Today, null, Guid.NewGuid(), HoldingDate: Today), CancellationToken.None);
        var first = await SavePlanAsync(context, AutoPlanType.FundSip, 100m, firstPosition, AutoPlanCycle.TradingDay, new TimeOnly(9, 0), Today);
        var request = Request(AutoPlanType.FundSip, 100m, alias.Result!.Position.Id, AutoPlanCycle.TradingDay, new TimeOnly(9, 0), Today);
        Assert.Equal(AssetOperationStatus.Conflict, (await context.Plans.SaveAsync(request, CancellationToken.None)).Status);

        var second = await SavePlanAsync(context, AutoPlanType.FundSip, 200m, alias.Result.Position.Id, AutoPlanCycle.TradingDay, new TimeOnly(9, 0), Today);
        Assert.Equal(AssetOperationStatus.Conflict, (await context.Plans.SaveAsync(request with { Id = second.Id, RequestId = Guid.NewGuid() }, CancellationToken.None)).Status);
        await context.Plans.PauseAsync(second.Id, new(Guid.NewGuid()), CancellationToken.None);
        await context.Plans.SaveAsync(request with { Id = second.Id, RequestId = Guid.NewGuid() }, CancellationToken.None);
        Assert.Equal(AssetOperationStatus.Conflict, (await context.Plans.ResumeAsync(second.Id, new(Guid.NewGuid()), CancellationToken.None)).Status);
        Assert.False((await context.Plans.GetOverviewAsync(CancellationToken.None))!.Plans.Single(plan => plan.Id == second.Id).IsActive);
        Assert.True((await context.Plans.GetOverviewAsync(CancellationToken.None))!.Plans.Single(plan => plan.Id == first.Id).IsActive);
    }

    [Fact]
    public async Task TradingDaySave_SkipsHolidayAtRequestedStart()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var saved = await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.TradingDay,
            new TimeOnly(9, 0), new DateOnly(2026, 11, 26));
        Assert.Equal(new DateOnly(2026, 11, 27), saved.StartDate);
        Assert.Equal(saved.StartDate, saved.NextDueDate);
    }

    [Fact]
    public async Task SwitchToTradingDay_DoesNotBackfillDatesBeforeEdit()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var original = await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.Monthly,
            new TimeOnly(9, 0), Today.AddDays(-20));
        var changed = await context.Plans.SaveAsync(Request(AutoPlanType.FundSip, 100m, position,
            AutoPlanCycle.TradingDay, new TimeOnly(9, 0), original.StartDate) with
        { Id = original.Id }, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, changed.Status);
        Assert.Equal(0, (await context.Execution.RunDueAsync(CancellationToken.None)).CreatedOccurrences);
        Assert.True(changed.Result!.GenerateFrom > Today);
    }

    [Fact]
    public async Task SwitchToWeekly_DoesNotBackfillPeriodsBeforeEdit()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var original = await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.Monthly,
            new TimeOnly(9, 0), Today.AddDays(-20));
        var changed = await context.Plans.SaveAsync(Request(AutoPlanType.FundSip, 100m, position,
            AutoPlanCycle.Weekly, new TimeOnly(9, 0), original.StartDate) with
        { Id = original.Id }, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, changed.Status);

        var run = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, run.CreatedOccurrences);
        Assert.Equal(Today.AddDays(1), changed.Result!.GenerateFrom);
    }

    [Fact]
    public async Task ChangeWeeklyWeekday_DoesNotBackfillPeriodsBeforeEdit()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var original = await SavePlanAsync(context, AutoPlanType.FundSip, 100m, position, AutoPlanCycle.Weekly,
            new TimeOnly(9, 0), Today.AddDays(-20));
        var request = Request(AutoPlanType.FundSip, 100m, position, AutoPlanCycle.Weekly,
            new TimeOnly(9, 0), original.StartDate) with
        {
            Id = original.Id,
            DayOfWeek = 4
        };
        var changed = await context.Plans.SaveAsync(request, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, changed.Status);

        var run = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, run.CreatedOccurrences);
        Assert.Equal(Today.AddDays(1), changed.Result!.GenerateFrom);
    }

    [Fact]
    public async Task TradingDayEdit_BeforeDueTimePreservesTodaysFuturePeriod()
    {
        await using var context = await CreateAsync(1000m);
        var position = await CreatePositionAsync(context);
        var plan = AutoPlan.Create(context.LedgerId, AutoPlanType.FundSip, "已有定投", 100m,
            AutoPlanCycle.TradingDay, null, null, new TimeOnly(11, 0), Today.AddDays(-1), position, Now.AddDays(-2));
        await context.PlanRepo.AddPlanAsync(plan, CancellationToken.None);
        await context.PlanRepo.SaveChangesAsync(CancellationToken.None);
        var changed = await context.Plans.SaveAsync(Request(AutoPlanType.FundSip, 200m, position,
            AutoPlanCycle.TradingDay, new TimeOnly(11, 0), plan.StartDate) with
        { Id = plan.Id }, CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Success, changed.Status);
        Assert.Equal(Today, changed.Result!.GenerateFrom);
        Assert.Equal(Today, changed.Result.NextDueDate);
        Assert.Contains(Today, changed.Result.UpcomingDates!);
    }

    [Fact]
    public async Task RunDue_RetriesFailedOccurrenceOnSameDay()
    {
        await using var context = await CreateAsync(1000m);
        var plan = await SaveMonthlyPlanAsync(context, AutoPlanType.SalaryIncome, 100m, Today);
        var occurrence = await SeedFailedOccurrenceAsync(context, plan, Today, attempts: 1);

        var result = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, result.Completed);
        Assert.Equal(0, result.Failed);
        var stored = await context.PlanRepo.GetOccurrenceForUpdateAsync(context.LedgerId, occurrence.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(PlanOccurrenceStatus.Completed, stored.Status);
        Assert.Equal(2, stored.AttemptCount);
        Assert.Equal(1100m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
    }

    [Fact]
    public async Task RunDue_DoesNotRetryFailedOccurrenceFromPreviousDay()
    {
        await using var context = await CreateAsync(1000m);
        var yesterday = Today.AddDays(-1);
        var plan = await SaveMonthlyPlanAsync(context, AutoPlanType.SalaryIncome, 100m, yesterday);
        var occurrence = await SeedFailedOccurrenceAsync(context, plan, yesterday, attempts: 1);

        var result = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, result.Completed);
        var stored = await context.PlanRepo.GetOccurrenceForUpdateAsync(context.LedgerId, occurrence.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(PlanOccurrenceStatus.Failed, stored.Status);
        Assert.Equal(1000m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
    }

    [Fact]
    public async Task RunDue_StopsAutoRetryingAfterMaximumAttempts()
    {
        await using var context = await CreateAsync(1000m);
        var plan = await SaveMonthlyPlanAsync(context, AutoPlanType.SalaryIncome, 100m, Today);
        var occurrence = await SeedFailedOccurrenceAsync(
            context,
            plan,
            Today,
            attempts: PlanOccurrence.MaximumAutoAttempts);

        var result = await context.Execution.RunDueAsync(CancellationToken.None);

        Assert.Equal(0, result.Completed);
        var stored = await context.PlanRepo.GetOccurrenceForUpdateAsync(context.LedgerId, occurrence.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(PlanOccurrenceStatus.Failed, stored.Status);
        Assert.Equal(PlanOccurrence.MaximumAutoAttempts, stored.AttemptCount);
        Assert.Equal(1000m, (await context.Ledger.GetOverviewAsync(CancellationToken.None))!.Cash.Amount);
    }

    private static async Task<AutoPlan> SaveMonthlyPlanAsync(
        TestContext context,
        AutoPlanType type,
        decimal amount,
        DateOnly startDate)
    {
        var plan = AutoPlan.Create(
            context.LedgerId,
            type,
            "工资到账",
            amount,
            AutoPlanCycle.Monthly,
            startDate.Day,
            null,
            new TimeOnly(9, 0),
            startDate,
            null,
            Now);
        await context.PlanRepo.AddPlanAsync(plan, CancellationToken.None);

        return plan;
    }

    private static async Task<PlanOccurrence> SeedFailedOccurrenceAsync(
        TestContext context,
        AutoPlan plan,
        DateOnly dueDate,
        int attempts)
    {
        var occurrence = PlanOccurrence.Create(
            plan,
            PlanSchedule.PeriodKeyFor(plan, dueDate),
            dueDate,
            new TimeOnly(9, 0),
            Now);

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            occurrence.BeginAttempt(Now);
        }

        occurrence.Fail("数据已被其他操作修改，请核实保存结果或刷新后重试。", Now);
        await context.PlanRepo.AddOccurrenceAsync(occurrence, CancellationToken.None);
        await context.PlanRepo.SaveChangesAsync(CancellationToken.None);

        return occurrence;
    }

    [Fact]
    public async Task SaveAsync_YearlyBonusInput_PersistsMonthOfYear()
    {
        await using var context = await CreateAsync(1000m);
        var result = await context.Plans.SaveAsync(new SavePlanRequest(
            null,
            AutoPlanType.BonusIncome,
            "年终奖",
            60_000m,
            AutoPlanCycle.Yearly,
            15,
            null,
            new TimeOnly(9, 0),
            new DateOnly(2027, 1, 15),
            null,
            Guid.NewGuid(),
            null,
            MonthOfYear: 1), CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Created, result.Status);
        Assert.Equal(1, result.Result!.MonthOfYear);
        Assert.Equal(AutoPlanCycle.Yearly, result.Result.Cycle);
    }

    [Fact]
    public async Task SaveAsync_BonusIncomeMonthly_ReturnsInvalid()
    {
        await using var context = await CreateAsync(1000m);
        var result = await context.Plans.SaveAsync(new SavePlanRequest(
            null,
            AutoPlanType.BonusIncome,
            "年终奖",
            60_000m,
            AutoPlanCycle.Monthly,
            15,
            null,
            new TimeOnly(9, 0),
            new DateOnly(2026, 11, 15),
            null,
            Guid.NewGuid(),
            null), CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task RunDue_BonusIncome_CreatesBonusIncomeOnce()
    {
        await using var context = await CreateAsync(1000m);
        await SeedDueBonusPlanAsync(context, 60_000m);

        await context.Execution.RunDueAsync(CancellationToken.None);
        await context.Execution.RunDueAsync(CancellationToken.None);

        var entries = await context.Repository.GetEntriesAsync(
            context.LedgerId, Today, Today, CancellationToken.None);
        var entry = Assert.Single(entries, item => item.Kind == LedgerEntryKind.Income);
        Assert.Equal("奖金", entry.Category);
        Assert.Equal(60_000m, entry.Amount);
    }

    [Fact]
    public async Task RunDue_BonusIncome_FallsBackToSalaryWhenBonusInactive()
    {
        await using var context = await CreateAsync(1000m);
        var bonus = await context.Db.EntryCategories.SingleAsync(
            category => category.Kind == LedgerEntryKind.Income && category.Name == "奖金");
        bonus.SetActive(false, Now);
        await context.Db.SaveChangesAsync(CancellationToken.None);
        await SeedDueBonusPlanAsync(context, 60_000m);

        await context.Execution.RunDueAsync(CancellationToken.None);

        var entries = await context.Repository.GetEntriesAsync(
            context.LedgerId, Today, Today, CancellationToken.None);
        var entry = Assert.Single(entries, item => item.Kind == LedgerEntryKind.Income);
        Assert.Equal("工资", entry.Category);
    }

    [Fact]
    public async Task RunDue_BonusIncome_WithoutSystemKey_UsesBonusName()
    {
        await using var context = await CreateAsync(1000m);
        var bonus = await context.Db.EntryCategories.SingleAsync(
            category => category.Kind == LedgerEntryKind.Income && category.Name == "奖金");
        context.Db.Entry(bonus).Property(category => category.SystemKey).CurrentValue = null;
        await context.Db.SaveChangesAsync(CancellationToken.None);
        await SeedDueBonusPlanAsync(context, 60_000m);

        await context.Execution.RunDueAsync(CancellationToken.None);

        var entries = await context.Repository.GetEntriesAsync(
            context.LedgerId, Today, Today, CancellationToken.None);
        var entry = Assert.Single(entries, item => item.Kind == LedgerEntryKind.Income);
        Assert.Equal("奖金", entry.Category);
    }

    private static async Task SeedDueBonusPlanAsync(TestContext context, decimal amount)
    {
        var plan = AutoPlan.Create(
            context.LedgerId,
            AutoPlanType.BonusIncome,
            "年终奖",
            amount,
            AutoPlanCycle.Yearly,
            Today.Day,
            null,
            new TimeOnly(9, 0),
            Today,
            null,
            Now,
            monthOfYear: Today.Month);

        await context.PlanRepo.AddPlanAsync(plan, CancellationToken.None);
        await context.PlanRepo.SaveChangesAsync(CancellationToken.None);
    }

    private static SavePlanRequest Request(
        AutoPlanType type,
        decimal amount,
        Guid? positionId,
        AutoPlanCycle cycle,
        TimeOnly time,
        DateOnly startDate,
        decimal fee = 0m)
    {
        return new SavePlanRequest(
            null,
            type,
            null,
            amount,
            cycle,
            cycle == AutoPlanCycle.Monthly ? Today.Day : null,
            cycle == AutoPlanCycle.Weekly ? 1 : null,
            time,
            startDate,
            positionId,
            Guid.NewGuid(),
            null,
            Fee: fee);
    }

    private static async Task<PlanDto> SavePlanAsync(
        TestContext context,
        AutoPlanType type,
        decimal amount,
        Guid? positionId,
        AutoPlanCycle? cycle,
        TimeOnly time,
        DateOnly startDate,
        decimal fee = 0m)
    {
        var result = await context.Plans.SaveAsync(
            Request(type, amount, positionId, cycle ?? AutoPlanCycle.Monthly, time, startDate, fee),
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Created, result.Status);

        return result.Result!;
    }

    private static async Task<Guid> CreatePositionAsync(TestContext context)
    {
        var result = await TestFundQuotes.CreatePositionAsync(context.Repository, new BusinessDateProvider(new FixedTimeProvider(Now)),
            new("测试基金", "000001", "A", "测试", 100m, 1000m, 10m, Today.AddDays(-20), null, Guid.NewGuid(),
                HoldingDate: Today.AddDays(-20)),
            CancellationToken.None);

        Assert.Equal(AssetOperationStatus.Created, result.Status);

        return result.Result!.Position.Id;
    }

    private static async Task<TestContext> CreateAsync(decimal cashBalance, DbContextOptions<AppDbContext>? options = null)
    {
        options ??= new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new AppDbContext(options);
        var repository = new LedgerRepository(db);
        var planRepository = new PlanRepository(db);
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        var ledgerService = new LedgerService(repository, dates);
        await ledgerService.InitializeAsync(new InitializeLedgerRequest(Today.AddMonths(-2), cashBalance), CancellationToken.None);
        var ledgerId = db.Ledgers.Single().Id;
        var entries = new LedgerEntryService(repository, dates);
        var provident = new ProvidentFundService(repository, dates);
        var funds = new FundService(repository, dates);
        var plans = new PlanService(repository, planRepository, dates);

        return new TestContext(
            db,
            ledgerId,
            repository,
            planRepository,
            dates,
            ledgerService,
            provident,
            funds,
            plans,
            new PlanExecutionService(repository, planRepository, dates, entries, provident, funds));
    }

    private sealed class UpdateLedgerAfterPlanGenerationBegins(
        AppDbContext external,
        bool hasTrackedLedger) : SaveChangesInterceptor
    {
        public int? UpdatedVersion { get; private set; }

        public List<int> LedgerVersionsAtMutationSave { get; } = [];

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var db = Assert.IsType<AppDbContext>(eventData.Context);

            if (db.ChangeTracker.Entries<PlanOccurrence>().Any(entry => entry.State == EntityState.Added))
            {
                Assert.Equal(hasTrackedLedger ? 1 : 0, db.ChangeTracker.Entries<Ledger>().Count());
                var ledger = await external.Ledgers.SingleAsync(cancellationToken);
                ledger.Touch(Now);
                await external.SaveChangesAsync(cancellationToken);
                UpdatedVersion = ledger.Version;
            }

            if (db.ChangeTracker.Entries<MutationReceipt>().Any(entry => entry.State == EntityState.Added))
            {
                var ledgerEntry = Assert.Single(db.ChangeTracker.Entries<Ledger>());
                LedgerVersionsAtMutationSave.Add(ledgerEntry.Property(ledger => ledger.Version).OriginalValue);
            }

            return result;
        }
    }

    private sealed record TestContext(
        AppDbContext Db,
        Guid LedgerId,
        LedgerRepository Repository,
        PlanRepository PlanRepo,
        BusinessDateProvider Dates,
        LedgerService Ledger,
        ProvidentFundService Provident,
        FundService Funds,
        PlanService Plans,
        PlanExecutionService Execution) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
