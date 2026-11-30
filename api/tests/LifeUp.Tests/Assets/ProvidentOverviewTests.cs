using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Provident;
using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Assets;

public sealed class ProvidentOverviewTests
{
    private static readonly DateTimeOffset s_now = new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly s_today = new(2026, 10, 21);
    private readonly FakeLedgerRepository _repository = new();
    private readonly BusinessDateProvider _dates = new(new FixedTimeProvider(s_now));

    [Fact]
    public async Task GetOverview_ProjectsOpeningCoverageAndCalendarYearFlows()
    {
        var service = await InitializeAsync();
        var openingDate = new DateOnly(2025, 12, 1);
        var token = CancellationToken.None;

        Assert.NotNull((await service.SetOpeningAsync(new(400m, openingDate, null, Guid.NewGuid()), token)).Result);
        Assert.NotNull((await service.DepositAsync(new(50m, openingDate, null, Guid.NewGuid()), token)).Result);
        Assert.NotNull((await service.DepositAsync(new(80m, new(2026, 1, 1), null, Guid.NewGuid()), token)).Result);
        Assert.NotNull((await service.WithdrawAsync(new(20m, s_today, null, Guid.NewGuid()), token)).Result);

        var before = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(new DateOnly(2025, 11, 1), token));
        var openingMonth = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(openingDate, token));
        var january = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(new DateOnly(2026, 1, 1), token));
        var current = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));

        Assert.Equal(510m, before.Balance);
        Assert.Equal(s_today, before.AsOfDate);
        Assert.Equal(0m, before.ClosingBalance);
        Assert.False(before.HasOpeningCoverage);
        Assert.True(before.HasOpening);
        Assert.False(before.CanSetOpeningToday);
        Assert.Equal(openingDate, before.CoverageStartDate);
        Assert.False(openingMonth.HasOpeningCoverage);
        Assert.Equal(0m, openingMonth.OpeningBalance);
        Assert.Equal(450m, openingMonth.ClosingBalance);
        Assert.Equal(50m, openingMonth.YearDeposit);
        Assert.Equal(400m, openingMonth.Activities[1].BalanceAfter);
        Assert.True(january.HasOpeningCoverage);
        Assert.Equal(450m, january.OpeningBalance);
        Assert.Equal(530m, january.ClosingBalance);
        Assert.Equal((80m, 20m, 60m), (january.YearDeposit, january.YearWithdrawal, january.YearNetChange));
        Assert.Equal((january.YearDeposit, january.YearWithdrawal, january.YearNetChange),
            (current.YearDeposit, current.YearWithdrawal, current.YearNetChange));
        Assert.Equal(510m, current.ClosingBalance);
    }

    [Fact]
    public async Task GetOverview_UsesOnlyActiveFactsForCoverageAndOpeningEligibility()
    {
        var service = await InitializeAsync();
        var token = CancellationToken.None;

        var empty = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));
        Assert.True(empty.CanSetOpeningToday);
        Assert.Null(empty.CoverageStartDate);

        Assert.NotNull((await service.SetOpeningAsync(new(20m, s_today, null, Guid.NewGuid()), token)).Result);
        _repository.AssetTransactions.Single().Reverse();

        var reversed = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));
        Assert.False(reversed.HasOpening);
        Assert.True(reversed.CanSetOpeningToday);
        Assert.Empty(reversed.Activities);

        Assert.NotNull((await service.DepositAsync(new(10m, s_today, null, Guid.NewGuid()), token)).Result);
        var firstDeposit = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));
        Assert.False(firstDeposit.HasOpening);
        Assert.False(firstDeposit.CanSetOpeningToday);
        Assert.False(firstDeposit.HasOpeningCoverage);
        Assert.Equal(s_today, firstDeposit.CoverageStartDate);
        Assert.Equal(10m, firstDeposit.ClosingBalance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOverview_MatchesReplayOrderWithActiveOrReversedCashAnchor(bool reverseAnchor)
    {
        var service = await InitializeAsync();
        var ledger = Assert.IsType<Ledger>(_repository.Ledger);
        var token = CancellationToken.None;
        Assert.NotNull((await service.DepositAsync(new(100m, s_today, "首笔", Guid.NewGuid()), token)).Result);
        var anchor = CashAdjustment.Create(ledger.Id, 1000m, 1050m, s_today, "核对", s_now);
        anchor.SetSequence(2);
        await _repository.AddCashAdjustmentAsync(anchor, token);
        var deposit = AssetTransaction.CreateProvidentDeposit(ledger.Id, 30m, s_today, "第二笔", Guid.NewGuid(), s_now);
        deposit.SetHistoryMetadata(s_today, null, 3);
        await _repository.AddAssetTransactionAsync(deposit, token);
        var withdrawal = AssetTransaction.CreateProvidentWithdrawal(ledger.Id, 50m, s_today, "关联提取", Guid.NewGuid(), s_now);
        withdrawal.SetHistoryMetadata(s_today, null, 4);
        withdrawal.LinkCashAdjustment(anchor.Id);
        await _repository.AddAssetTransactionAsync(withdrawal, token);

        if (reverseAnchor)
        {
            anchor.Reverse();
        }

        var overview = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));
        var replayData = await _repository.GetReplayDataAsync(ledger.Id, token);
        var replay = new LedgerReplayCalculator().Calculate(replayData, BusinessFact.From(replayData), s_today);

        Assert.Equal(80m, overview.ClosingBalance);
        Assert.Equal(replay.ProvidentBalance, overview.ClosingBalance);
        Assert.Equal(reverseAnchor ? new[] { withdrawal.Id, deposit.Id } : new[] { deposit.Id, withdrawal.Id },
            overview.Activities.Take(2).Select(activity => activity.Id));
        Assert.Equal(reverseAnchor ? new[] { 80m, 130m, 100m } : new[] { 80m, 50m, 100m },
            overview.Activities.Select(activity => activity.BalanceAfter));
    }

    [Fact]
    public async Task GetOverview_ExcludesFutureAndReversedFactsFromBalancesAndFlows()
    {
        var service = await InitializeAsync();
        var ledger = Assert.IsType<Ledger>(_repository.Ledger);
        var token = CancellationToken.None;
        Assert.NotNull((await service.DepositAsync(new(100m, s_today, null, Guid.NewGuid()), token)).Result);

        var future = AssetTransaction.CreateProvidentDeposit(ledger.Id, 250m, s_today.AddDays(1), null, Guid.NewGuid(), s_now);
        await _repository.AddAssetTransactionAsync(future, token);
        var reversed = AssetTransaction.CreateProvidentDeposit(ledger.Id, 30m, s_today, null, Guid.NewGuid(), s_now);
        reversed.Reverse();
        await _repository.AddAssetTransactionAsync(reversed, token);

        var overview = Assert.IsType<ProvidentOverviewDto>(await service.GetOverviewAsync(token));

        Assert.Equal(100m, overview.MonthDeposit);
        Assert.Equal(100m, overview.YearDeposit);
        Assert.Equal(100m, overview.ClosingBalance);
        Assert.Equal(100m, Assert.Single(overview.Activities).BalanceAfter);
    }

    private async Task<ProvidentFundService> InitializeAsync()
    {
        await new LedgerService(_repository, _dates).InitializeAsync(new(new(2025, 1, 1), 1000m), CancellationToken.None);
        return new ProvidentFundService(_repository, _dates);
    }
}
