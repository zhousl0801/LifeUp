using LifeUp.Application.Capital;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Capital;

public sealed class CapitalGoalServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAsync_WithoutGoal_ReturnsNoTargetAndDefaults()
    {
        var (_, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 100_000m);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Null(overview.Settings.TargetAmount);
        Assert.Equal(CapitalProjectionStatus.NoTarget, overview.Projection.Status);
        Assert.Equal(100_000m, overview.Current.Total);
        Assert.False(overview.Current.CoverageComplete);
        Assert.Equal(0m, overview.Effective.MonthlyIncome.Value);
        Assert.Equal("default", overview.Effective.MonthlyIncome.Source);
        Assert.NotEmpty(overview.Projection.Points);
        Assert.True(overview.Projection.Years.Count >= 10);
    }

    [Fact]
    public async Task SaveAsync_PersistsGoalAndEffectiveSourcesBecomeUser()
    {
        var (repository, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 100_000m);
        var goal = new CapitalGoal(1_000_000m, 12_000m, 7_200m, 2_000m, 3m, 2m, 5m, 1.5m, GoalMode: "custom");

        var saved = await service.SaveAsync(goal, CancellationToken.None);

        Assert.NotNull(saved);
        Assert.Equal(1_000_000m, saved.Settings.TargetAmount);
        Assert.Equal(12_000m, saved.Effective.MonthlyIncome.Value);
        Assert.Equal("user", saved.Effective.MonthlyIncome.Source);
        Assert.Equal(CapitalProjectionStatus.OnTrack, saved.Projection.Status);

        var readBack = await service.GetAsync(CancellationToken.None);
        Assert.NotNull(readBack);
        Assert.Equal(1_000_000m, readBack.Settings.TargetAmount);
        Assert.Equal(goal, (await repository.GetAsync(CancellationToken.None))!.GetCapitalGoal());
    }

    [Fact]
    public async Task PreviewAsync_DoesNotPersistDraft()
    {
        var (repository, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 100_000m);
        var savedGoal = new CapitalGoal(1_000_000m, 12_000m, 7_200m, 2_000m, 3m, 2m, 5m, 1.5m);
        await service.SaveAsync(savedGoal, CancellationToken.None);
        var draft = savedGoal with { TargetAmount = 2_000_000m };

        var preview = await service.PreviewAsync(draft, CancellationToken.None);

        Assert.NotNull(preview);
        Assert.Equal(2_000_000m, preview.Settings.TargetAmount);
        var ledger = await repository.GetAsync(CancellationToken.None);
        Assert.Equal(savedGoal, ledger!.GetCapitalGoal());
    }

    [Fact]
    public async Task GetAsync_IncompleteCoverage_UsesRecordedAssetsAndNote()
    {
        var (_, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 100_000m);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.False(overview.Current.CoverageComplete);
        Assert.Contains("部分资产", overview.Current.Note);
        Assert.Equal(100_000m, overview.Current.Total);
    }

    [Fact]
    public async Task GetAsync_WithGoal_ReturnsTenPercentMilestones()
    {
        var (_, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 376_000m);
        await service.SaveAsync(
            new CapitalGoal(1_000_000m, 12_000m, 7_200m, 2_000m, 3m, 2m, 5m, 1.5m, GoalMode: "custom"),
            CancellationToken.None);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(37.6m, overview.Projection.ProgressPercent);
        Assert.Equal([10m, 20m, 30m], overview.Projection.Milestones.Select(item => item.ProgressPercent));
        Assert.All(overview.Projection.Milestones, item => Assert.Equal(new DateOnly(2026, 11, 1), item.Date));
    }

    [Fact]
    public async Task GetAsync_WithSalaryProfile_UsesProfileAndFlags()
    {
        var (repository, service, _) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        await SetProfileAsync(repository, new SalaryProfile(20_000m, 12_000m, 4_800m, 4m, 60_000m, 1, 15));

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.True(overview.HasSalaryProfile);
        Assert.Equal("salary", overview.Effective.MonthlyIncome.Source);
        Assert.Equal(12_000m, overview.Effective.MonthlyIncome.Value);
        Assert.Equal(4_800m, overview.Effective.MonthlyProvidentDeposit.Value);
        Assert.Equal(60_000m, overview.Effective.AnnualBonus.Value);
        Assert.Equal(1m, overview.Effective.BonusPayoutMonth.Value);
    }

    [Fact]
    public async Task GetAsync_InBonusMonth_IncludesBonusInExpected()
    {
        var (repository, service, _) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        await SetProfileAsync(repository, new SalaryProfile(20_000m, 12_000m, 4_800m, 4m, 60_000m, 11, 15));

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(76_800m, overview.ActualMonth.ExpectedNetDeposit);
        Assert.Equal(0m, overview.ActualMonth.NetDeposit);
        Assert.Contains("全月预计已含年终奖", overview.ActualMonth.Note);
        Assert.DoesNotContain("差额可能来自到账时间", overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_CleanMonth_ReturnsNetDepositWithoutNote()
    {
        var (_, service, _) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.True(overview.ActualMonth.IsComplete);
        Assert.Equal(0m, overview.ActualMonth.NetDeposit);
        Assert.Null(overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_WithReconciliationDifference_MentionsDifferenceInNote()
    {
        var (repository, service, ledger) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        await repository.AddCashAdjustmentAsync(
            CashAdjustment.Create(ledger.Id, 100_000m, 100_500m, new DateOnly(2026, 11, 10), "余额核对", Now),
            CancellationToken.None);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.Equal(500m, overview.ActualMonth.NetDeposit);
        Assert.Contains("核对差额", overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_LedgerStartedInCurrentMonth_ReturnsNullNetDepositWithReasonAndBonusNote()
    {
        var (repository, service, _) = await CreateAsync(new DateOnly(2026, 11, 1), 100_000m);
        await SetProfileAsync(repository, new SalaryProfile(20_000m, 12_000m, 4_800m, 4m, 60_000m, 11, 15));

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.False(overview.ActualMonth.IsComplete);
        Assert.Null(overview.ActualMonth.NetDeposit);
        Assert.Contains("暂无可比基线", overview.ActualMonth.Note);
        Assert.Contains("全月预计已含年终奖", overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_MissingValuation_ReturnsNullNetDepositWithReason()
    {
        var (repository, service, ledger) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        var position = FundPosition.Create(
            ledger.Id, "测试基金", "000001", null, null,
            100m, 100m, 1m, new DateOnly(2026, 8, 1), Now);
        await repository.AddFundPositionAsync(position, CancellationToken.None);
        await repository.AddAssetTransactionAsync(
            AssetTransaction.CreateSnapshot(
                ledger.Id, position.Id, AssetType.Fund, AssetTransactionKind.FundOpening,
                100m, 100m, null, new DateOnly(2026, 8, 1), null, null, Guid.NewGuid(), Now),
            CancellationToken.None);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.False(overview.ActualMonth.IsComplete);
        Assert.Null(overview.ActualMonth.NetDeposit);
        Assert.Contains("依据不足", overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_AssetScopeChangedWithComparableData_ReturnsNullNetDepositWithScopeReason()
    {
        var (repository, service, ledger) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        var position = FundPosition.Create(
            ledger.Id, "新增基金", "000002", null, null,
            100m, 100m, 1m, new DateOnly(2026, 11, 5), Now);
        await repository.AddFundPositionAsync(position, CancellationToken.None);
        await repository.AddAssetTransactionAsync(
            AssetTransaction.CreateFundOpening(
                ledger.Id, position.Id, 100m, 100m, 1m, "新增基金",
                new DateOnly(2026, 11, 5), null, Guid.NewGuid(), Now),
            CancellationToken.None);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.True(overview.ActualMonth.IsComplete);
        Assert.Null(overview.ActualMonth.NetDeposit);
        Assert.Contains("资产记录范围有变", overview.ActualMonth.Note);
    }

    [Fact]
    public async Task GetAsync_UnresolvedCorrectionWithComparableData_ReturnsNullNetDepositWithReason()
    {
        var (repository, service, ledger) = await CreateAsync(new DateOnly(2026, 8, 1), 100_000m);
        var position = FundPosition.Create(
            ledger.Id, "核对基金", "000003", null, null,
            100m, 100m, 1m, new DateOnly(2026, 11, 10), Now);
        await repository.AddFundPositionAsync(position, CancellationToken.None);
        await repository.AddAssetTransactionAsync(
            AssetTransaction.CreateFundOpening(
                ledger.Id, position.Id, 100m, 100m, 1m, "核对基金",
                new DateOnly(2026, 8, 1), null, Guid.NewGuid(), Now),
            CancellationToken.None);
        await repository.AddPriceObservationAsync(
            PriceObservation.Create(ledger.Id, AssetType.Fund, position.Id, null, 1m, new DateOnly(2026, 8, 1), Now, 1),
            CancellationToken.None);
        await repository.AddAssetTransactionAsync(
            AssetTransaction.CreateSnapshot(
                ledger.Id, position.Id, AssetType.Fund, AssetTransactionKind.FundCorrection,
                120m, 120m, null, new DateOnly(2026, 11, 5), null, null, Guid.NewGuid(), Now),
            CancellationToken.None);
        await repository.AddPriceObservationAsync(
            PriceObservation.Create(ledger.Id, AssetType.Fund, position.Id, null, 1.05m, new DateOnly(2026, 11, 10), Now, 2),
            CancellationToken.None);

        var overview = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(overview);
        Assert.True(overview.ActualMonth.IsComplete);
        Assert.Null(overview.ActualMonth.NetDeposit);
        Assert.Contains("持仓核对依据不足", overview.ActualMonth.Note);
    }

    private static async Task SetProfileAsync(FakeLedgerRepository repository, SalaryProfile profile)
    {
        var ledger = await repository.GetForUpdateAsync(CancellationToken.None);
        ledger!.SetSalaryProfile(profile, Now);
        await repository.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<(FakeLedgerRepository Repository, CapitalGoalService Service, Ledger Ledger)> CreateAsync(
        DateOnly startDate,
        decimal cashBalance)
    {
        var repository = new FakeLedgerRepository();
        var dates = new BusinessDateProvider(new FixedTimeProvider(Now));
        var ledgerService = new LedgerService(repository, dates);
        var initialized = await ledgerService.InitializeAsync(
            new InitializeLedgerRequest(startDate, cashBalance),
            CancellationToken.None);

        Assert.Equal(InitializeLedgerStatus.Created, initialized.Status);

        var service = new CapitalGoalService(
            repository,
            ledgerService,
            new TrendService(repository, dates),
            new MonthChangeService(repository, dates),
            new CapitalDefaultResolver(repository, dates),
            new CapitalProjectionCalculator(),
            dates);
        var ledger = await repository.GetAsync(CancellationToken.None);

        return (repository, service, ledger!);
    }
}
