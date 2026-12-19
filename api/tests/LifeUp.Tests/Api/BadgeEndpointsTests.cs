using System.Net;
using System.Net.Http.Json;
using LifeUp.Application.Capital;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;
using Microsoft.Extensions.DependencyInjection;

namespace LifeUp.Tests.Api;

public sealed class BadgeEndpointsTests
{
    private const string BadgesPath = "/api/ledger/badges";

    [Fact]
    public async Task GetBadges_EvaluatesSystemTiersAcrossHistoryAndTodayWithCoverageAndCorrections()
    {
        using var factory = new LifeUpApiFactory
        {
            Clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 14, 4, 0, 0, TimeSpan.Zero))
        };
        using var client = factory.CreateClient();

        (await client.PostAsJsonAsync("/api/ledger/initialize", new
        {
            startDate = "2026-10-15",
            cashBalance = 99_999.99m
        })).EnsureSuccessStatusCode();

        await SetCoverageAsync(client, stockNotHeld: false);

        var blocked = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        Assert.Equal(["A5", "A6", "A7", "A8", "A9"], blocked.Badges.Select(item => item.SystemTier));
        Assert.All(blocked.Badges, badge =>
        {
            Assert.True(badge.MissingData);
            Assert.Null(badge.ReachedOn);
        });

        await SetCoverageAsync(client, stockNotHeld: true);

        var beforeA6 = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        var a5 = beforeA6.Badges.Single(item => item.SystemTier == "A5");
        var a6 = beforeA6.Badges.Single(item => item.SystemTier == "A6");
        Assert.Equal(new DateOnly(2026, 10, 15), a5.ReachedOn);
        Assert.Null(a6.ReachedOn);
        Assert.Equal(0.01m, a6.Remaining);

        var todayIncomeResponse = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "income",
            amount = 0.01m,
            category = "工资",
            businessDate = "2026-12-14",
            note = (string?)null,
            requestId = Guid.NewGuid()
        });
        todayIncomeResponse.EnsureSuccessStatusCode();
        var todayIncomeBody = await todayIncomeResponse.Content.ReadFromJsonAsync<EntryCreatedEnvelope>();

        var reachedToday = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        var reachedA6 = reachedToday.Badges.Single(item => item.SystemTier == "A6");
        Assert.Equal(new DateOnly(2026, 12, 14), reachedA6.ReachedOn);
        Assert.Equal(0m, reachedA6.Remaining);

        (await client.PostAsJsonAsync($"/api/ledger/entries/{todayIncomeBody!.Entry.Id}/reverse", new
        {
            reason = "撤销今日测试",
            requestId = Guid.NewGuid()
        })).EnsureSuccessStatusCode();

        var yesterdayIncomeResponse = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "income",
            amount = 0.01m,
            category = "工资",
            businessDate = "2026-12-13",
            note = (string?)null,
            requestId = Guid.NewGuid()
        });
        yesterdayIncomeResponse.EnsureSuccessStatusCode();
        var yesterdayIncomeBody = await yesterdayIncomeResponse.Content.ReadFromJsonAsync<EntryCreatedEnvelope>();

        var drawdownResponse = await client.PostAsJsonAsync("/api/ledger/entries", new
        {
            kind = "expense",
            amount = 5_000m,
            category = "餐饮",
            businessDate = "2026-12-14",
            note = (string?)null,
            requestId = Guid.NewGuid()
        });
        drawdownResponse.EnsureSuccessStatusCode();

        var afterDrawdown = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        var drawdownA6 = afterDrawdown.Badges.Single(item => item.SystemTier == "A6");
        Assert.Equal(new DateOnly(2026, 12, 13), drawdownA6.ReachedOn);
        Assert.Equal(5_000m, drawdownA6.Remaining);

        var reverseResponse = await client.PostAsJsonAsync($"/api/ledger/entries/{yesterdayIncomeBody!.Entry.Id}/reverse", new
        {
            reason = "纠错",
            requestId = Guid.NewGuid()
        });
        reverseResponse.EnsureSuccessStatusCode();

        var afterCorrection = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        var correctedA6 = afterCorrection.Badges.Single(item => item.SystemTier == "A6");
        Assert.Null(correctedA6.ReachedOn);
        Assert.Equal(5_000.01m, correctedA6.Remaining);
    }

    [Fact]
    public async Task GetBadges_DeduplicatesLegacySystemRulesAndRetainsOtherLegacyRulesReadOnly()
    {
        using var factory = new LifeUpApiFactory
        {
            Clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 31, 4, 0, 0, TimeSpan.Zero))
        };
        using var client = factory.CreateClient();

        (await client.PostAsJsonAsync("/api/ledger/initialize", new
        {
            startDate = "2026-10-15",
            cashBalance = 120_000m
        })).EnsureSuccessStatusCode();
        await SetCoverageAsync(client, stockNotHeld: true);

        var sameSystemId = new BadgeRule(
            new Guid("10000000-0000-0000-0000-000000000005"),
            "旧 A5",
            "🏅",
            5_000m,
            "first",
            1);
        var sameFirstThreshold = new BadgeRule(Guid.NewGuid(), "十万里程碑", "🏅", 100_000m, "first", 1);
        var monthEndsRule = new BadgeRule(Guid.NewGuid(), "站稳 A6", "🏅", 100_000m, "monthEnds", 2);
        var sameNameDifferentThreshold = new BadgeRule(Guid.NewGuid(), "A6", "🏅", 50_000m, "first", 1);

        using (var scope = factory.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ILedgerRepository>();
            var ledger = (await repository.GetForUpdateAsync(CancellationToken.None))!;
            var now = new DateTimeOffset(2026, 10, 16, 0, 0, 0, TimeSpan.Zero);
            ledger.ChangeBadge(sameSystemId.Id, sameSystemId, now);
            ledger.ChangeBadge(sameFirstThreshold.Id, sameFirstThreshold, now);
            ledger.ChangeBadge(monthEndsRule.Id, monthEndsRule, now);
            ledger.ChangeBadge(sameNameDifferentThreshold.Id, sameNameDifferentThreshold, now);
            await repository.SaveChangesAsync(CancellationToken.None);
        }

        var overview = (await client.GetFromJsonAsync<BadgeOverview>(BadgesPath))!;
        Assert.Equal(7, overview.Badges.Count);

        var systemA5 = overview.Badges.Single(item => item.SystemTier == "A5");
        Assert.Equal(10_000m, systemA5.Rule.Threshold);

        var systemA6 = overview.Badges.Single(item => item.SystemTier == "A6");
        Assert.Equal(100_000m, systemA6.Rule.Threshold);
        Assert.Equal(new DateOnly(2026, 10, 15), systemA6.ReachedOn);

        var legacyMonthEnds = overview.Badges.Single(item => item.Rule.Id == monthEndsRule.Id);
        Assert.Null(legacyMonthEnds.SystemTier);
        Assert.Equal(new DateOnly(2026, 11, 30), legacyMonthEnds.ReachedOn);

        var legacySameName = overview.Badges.Single(item => item.Rule.Id == sameNameDifferentThreshold.Id);
        Assert.Null(legacySameName.SystemTier);
        Assert.Equal("A6", legacySameName.Rule.Name);
        Assert.Equal(50_000m, legacySameName.Rule.Threshold);

        var putResponse = await client.PutAsJsonAsync($"{BadgesPath}/{Guid.NewGuid()}", new
        {
            overview.Version,
            rule = sameFirstThreshold
        });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, putResponse.StatusCode);

        var deleteResponse = await client.DeleteAsync($"{BadgesPath}/{monthEndsRule.Id}?version={overview.Version}");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deleteResponse.StatusCode);
    }

    private static async Task SetCoverageAsync(HttpClient client, bool stockNotHeld)
    {
        var response = await client.PutAsJsonAsync("/api/ledger/coverage", new
        {
            fundNotHeld = true,
            providentFundNotHeld = true,
            goldNotHeld = true,
            stockNotHeld
        });
        response.EnsureSuccessStatusCode();
    }

    private sealed record EntryCreatedEnvelope(EntryIdEnvelope Entry);

    private sealed record EntryIdEnvelope(Guid Id);
}
