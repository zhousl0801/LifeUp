using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LifeUp.Application.Quotes;
using Microsoft.Extensions.DependencyInjection;

namespace LifeUp.Tests.Api;

public sealed class QuoteEndpointsTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [Fact]
    public async Task StatusAndBatchRefresh_ReturnMonitorStateWithoutHoldings()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/ledger/initialize", new
        {
            startDate = "2026-10-01",
            cashBalance = 10000m
        });

        var statusResponse = await client.GetAsync("/api/ledger/quotes/status");
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        var status = await statusResponse.Content.ReadFromJsonAsync<QuoteStatusDto>(s_jsonOptions);
        Assert.NotNull(status);
        Assert.False(status.SchedulerEnabled);
        Assert.False(status.IsRunning);
        Assert.Contains(status.Items, item => item.AssetType == "gold" && item.Status == "notRecorded");

        var refreshResponse = await client.PostAsJsonAsync("/api/ledger/quotes/refresh", new { scope = "all" });
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var run = await refreshResponse.Content.ReadFromJsonAsync<QuoteRefreshRunDto>(s_jsonOptions);
        Assert.NotNull(run);
        Assert.Equal("manual", run.Trigger);
        Assert.Equal(0, run.FundAttempted);
        Assert.Equal(0, run.GoldAttempted);

        var after = await client.GetFromJsonAsync<QuoteStatusDto>("/api/ledger/quotes/status", s_jsonOptions);
        Assert.NotNull(after);
        Assert.Equal("manual", after.LastRun?.Trigger);
    }

    [Fact]
    public async Task AutomaticRefresh_UsesAutomaticTriggerWhileLegacyRequestStaysManual()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/ledger/initialize", new { startDate = "2026-10-01", cashBalance = 10000m });

        var automaticResponse = await client.PostAsJsonAsync("/api/ledger/quotes/refresh", new { scope = "all", mode = "automatic" });
        var automatic = await automaticResponse.Content.ReadFromJsonAsync<QuoteRefreshRunDto>(s_jsonOptions);
        var legacyResponse = await client.PostAsJsonAsync("/api/ledger/quotes/refresh", new { scope = "all" });
        var legacy = await legacyResponse.Content.ReadFromJsonAsync<QuoteRefreshRunDto>(s_jsonOptions);

        Assert.Equal(HttpStatusCode.OK, automaticResponse.StatusCode);
        Assert.Equal("automatic", automatic!.Trigger);
        Assert.Equal(QuoteRefreshScope.All, automatic.Scope);
        Assert.Equal([QuoteRefreshScope.Funds, QuoteRefreshScope.Gold, QuoteRefreshScope.Stocks], automatic.CoveredScopes);
        Assert.False(automatic.StatusChanged);
        Assert.Equal("manual", legacy!.Trigger);
    }

    [Fact]
    public async Task StatusEndpoint_SerializesDualScopeBatchWithNullScopeAndCoveredScopes()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/ledger/initialize", new
        {
            startDate = "2026-10-01",
            cashBalance = 10000m
        });

        using (var scope = factory.Services.CreateScope())
        {
            var refreshService = scope.ServiceProvider.GetRequiredService<QuoteRefreshService>();
            var run = await refreshService.RefreshAsync(
                includeFunds: true,
                includeGold: false,
                includeStocks: true,
                reportedScope: null,
                trigger: "scheduled",
                retryCount: 0,
                retryDelay: TimeSpan.Zero,
                automatic: true,
                CancellationToken.None);
            Assert.NotNull(run);
            Assert.Null(run.Scope);
            Assert.Equal([QuoteRefreshScope.Funds, QuoteRefreshScope.Stocks], run.CoveredScopes);
        }

        var response = await client.GetAsync("/api/ledger/quotes/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        var lastRunElement = document.RootElement.GetProperty("lastRun");
        Assert.Equal(JsonValueKind.Null, lastRunElement.GetProperty("scope").ValueKind);
        var rawCovered = lastRunElement.GetProperty("coveredScopes")
            .EnumerateArray()
            .Select(element => element.GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(["funds", "stocks"], rawCovered);

        var status = JsonSerializer.Deserialize<QuoteStatusDto>(json, s_jsonOptions);
        Assert.NotNull(status);
        Assert.NotNull(status.LastRun);
        Assert.Null(status.LastRun.Scope);
        Assert.Equal([QuoteRefreshScope.Funds, QuoteRefreshScope.Stocks], status.LastRun.CoveredScopes);
        Assert.Equal(0, status.BusinessChangeVersion);
        Assert.Equal(0, status.StatusChangeVersion);
    }

    [Fact]
    public async Task RefreshWithoutLedger_ReturnsNotFound()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/ledger/quotes/refresh", new { scope = "all" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
