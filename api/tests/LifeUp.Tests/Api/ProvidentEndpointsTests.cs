using System.Net;
using System.Net.Http.Json;
using LifeUp.Application.Provident;
using LifeUp.Tests.Ledgers;

namespace LifeUp.Tests.Api;

public sealed class ProvidentEndpointsTests
{
    [Fact]
    public async Task Get_ValidatesMonthAndDefaultsToCurrentBusinessMonth()
    {
        using var factory = new LifeUpApiFactory
        {
            Clock = new FixedTimeProvider(new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero))
        };
        using var client = factory.CreateClient();
        const string path = "/api/ledger/provident";

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?month=2026-9")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?month=2026-13")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?month=2026-11")).StatusCode);

        var initialization = await client.PostAsJsonAsync("/api/ledger/initialize",
            new { startDate = "2026-08-01", cashBalance = 1000m });
        initialization.EnsureSuccessStatusCode();

        var current = await client.GetFromJsonAsync<ProvidentOverviewDto>(path);
        var previous = await client.GetFromJsonAsync<ProvidentOverviewDto>(path + "?month=2026-09");

        Assert.NotNull(current);
        Assert.Equal(new DateOnly(2026, 10, 1), current.PeriodFrom);
        Assert.True(current.CanSetOpeningToday);
        Assert.NotNull(previous);
        Assert.Equal(new DateOnly(2026, 9, 30), previous.PeriodTo);
    }
}
