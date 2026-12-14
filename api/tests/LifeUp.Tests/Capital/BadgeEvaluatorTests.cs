using LifeUp.Application.Capital;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Tests.Capital;

public sealed class BadgeEvaluatorTests
{
    [Fact]
    public void MonthEnds_RequiresAnUnbrokenRunAndKeepsFirstDateAfterDrawdown()
    {
        var rule = new BadgeRule(Guid.NewGuid(), "站稳 A6", "🏅", 100m, "monthEnds", 2);
        var today = new DateOnly(2026, 12, 1);
        var points = new[]
        {
            Point(7, 31, 110m),
            Point(8, 31, null),
            Point(9, 30, 100m),
            Point(10, 15, 90m),
            Point(10, 31, 110m),
            Point(11, 30, 90m)
        };

        Assert.True(BadgeEvaluator.Evaluate(rule, points[..2], today, true).MissingData);
        Assert.Null(BadgeEvaluator.Evaluate(rule, points[..3], today, true).ReachedOn);

        var result = BadgeEvaluator.Evaluate(rule, points, today, true);
        Assert.Equal(new DateOnly(2026, 10, 31), result.ReachedOn);
        Assert.True(result.EarlierGap);
        Assert.Equal(0, result.ConsecutiveMonths);
        Assert.Equal(10m, result.Remaining);

        points[4] = Point(10, 31, 99m);
        Assert.Null(BadgeEvaluator.Evaluate(rule, points, today, true).ReachedOn);
    }

    [Fact]
    public void First_RequiresStockCoveragePreservesDrawdownHistoryAndSetsSystemTier()
    {
        var rule = new BadgeRule(new Guid("10000000-0000-0000-0000-000000000006"), "A6", "✦", 100_000m, "first", 1);
        var today = new DateOnly(2026, 12, 14);
        var points = new[]
        {
            Point(10, 15, 99_999.99m, hasStocks: false),
            Point(10, 20, 100_000.00m, hasStocks: false),
            Point(12, 14, 85_000.00m, hasStocks: false)
        };

        var unverified = BadgeEvaluator.Evaluate(rule, points, today, stockNotHeld: false, systemTier: "A6");
        Assert.Null(unverified.ReachedOn);
        Assert.True(unverified.MissingData);
        Assert.Null(unverified.Remaining);
        Assert.Equal("A6", unverified.SystemTier);

        var verified = BadgeEvaluator.Evaluate(rule, points, today, stockNotHeld: true, systemTier: "A6");
        Assert.Equal(new DateOnly(2026, 10, 20), verified.ReachedOn);
        Assert.False(verified.MissingData);
        Assert.Equal(15_000.00m, verified.Remaining);
        Assert.Equal("A6", verified.SystemTier);
    }

    private static AssetTrendPointDto Point(int month, int day, decimal? amount, bool hasStocks = true)
    {
        return new AssetTrendPointDto(
            new DateOnly(2026, month, day),
            amount,
            amount ?? 0m,
            amount,
            null,
            null,
            0m,
            0m,
            null,
            0m,
            amount.HasValue,
            HasStocks: hasStocks);
    }
}
