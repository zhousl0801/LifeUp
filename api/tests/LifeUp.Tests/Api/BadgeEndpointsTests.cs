using System.Net;
using System.Net.Http.Json;
using LifeUp.Application.Capital;
using LifeUp.Domain.Ledgers;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Api;

public sealed class BadgeEndpointsTests
{
    [Fact]
    public async Task Badges_RequireCoverageAndRecalculateAfterRuleChanges()
    {
        using var factory = new LifeUpApiFactory { Clock = new FixedTimeProvider(new(2026, 12, 31, 4, 0, 0, TimeSpan.Zero)) };
        using var client = factory.CreateClient();
        const string path = "/api/ledger/badges";
        (await client.PostAsJsonAsync("/api/ledger/initialize", new { startDate = "2026-10-15", cashBalance = 1000m })).EnsureSuccessStatusCode();
        async Task Coverage(bool stock)
        {
            (await client.PutAsJsonAsync("/api/ledger/coverage", new
            {
                fundNotHeld = true, providentFundNotHeld = true, goldNotHeld = true, stockNotHeld = stock
            })).EnsureSuccessStatusCode();
        }

        await Coverage(false);
        var initial = (await client.GetFromJsonAsync<BadgeOverview>(path))!;
        var rule = new BadgeRule(Guid.NewGuid(), "A6", "🏅", 1000m, "first", 1);
        var url = $"{path}/{rule.Id}";
        var saved = await client.PutAsJsonAsync(url, new { initial.Version, rule });
        saved.EnsureSuccessStatusCode();
        var badge = Assert.Single((await saved.Content.ReadFromJsonAsync<BadgeOverview>())!.Badges);
        Assert.True(badge.MissingData);
        Assert.Null(badge.ReachedOn);

        await Coverage(true);
        var current = (await client.GetFromJsonAsync<BadgeOverview>(path))!;
        Assert.Equal(new DateOnly(2026, 10, 15), Assert.Single(current.Badges).ReachedOn);
        rule = rule with { Condition = "monthEnds", Months = 2 };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(url, new { initial.Version, rule })).StatusCode);
        var request = new { current.Version, rule };
        (await client.PutAsJsonAsync(url, request)).EnsureSuccessStatusCode();
        var retried = await client.PutAsJsonAsync(url, request);
        var updated = (await retried.Content.ReadFromJsonAsync<BadgeOverview>())!;
        var result = Assert.Single(updated.Badges);
        Assert.Equal(new DateOnly(2026, 11, 30), result.ReachedOn);
        Assert.Equal(2, result.ConsecutiveMonths);
        (await client.DeleteAsync($"{url}?version={updated.Version}")).EnsureSuccessStatusCode();
        Assert.Empty((await client.GetFromJsonAsync<BadgeOverview>(path))!.Badges);
    }
}
