using Microsoft.AspNetCore.Hosting;

namespace LifeUp.Tests.Api;

public sealed class StaticCacheHeadersTests
{
    [Fact]
    public async Task LedgerDoesNotGrantAccessToArbitraryOrigins()
    {
        using var factory = new LifeUpApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", "https://unrelated.example");
        using var response = await client.GetAsync("/api/ledger");
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("https://app.example", true)]
    [InlineData("https://unrelated.example", false)]
    public async Task PreflightChecksConfiguredOrigin(string origin, bool allowed)
    {
        using var factory = new LifeUpApiFactory();
        using var app = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Cors:AllowedOrigins:0", "https://app.example"));
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "https://localhost/api/ledger");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");

        using var response = await client.SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
        if (allowed)
        {
            Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }
    }

    [Fact]
    public async Task StaticFilesAndSpaFallbackUseExpectedCacheHeaders()
    {
        var webRoot = Directory.CreateTempSubdirectory("lifeup-static-");

        try
        {
            var files = new[]
            {
                "index.html",
                "sw.js",
                "registerSW.js",
                "manifest.webmanifest",
                "assets/index-abc123.js",
                "icons/icon.svg"
            };

            foreach (var file in files)
            {
                var path = Path.Combine(webRoot.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? webRoot.FullName);
                await File.WriteAllTextAsync(path, "fixture");
            }

            using var factory = new LifeUpApiFactory();
            using var app = factory.WithWebHostBuilder(builder => builder.UseWebRoot(webRoot.FullName));
            using var client = app.CreateClient();

            foreach (var path in new[] { "/", "/ledger", "/index.html", "/sw.js", "/registerSW.js", "/manifest.webmanifest" })
            {
                await AssertHeaderAsync(path, "no-cache");
            }

            await AssertHeaderAsync("/assets/index-abc123.js", "public, max-age=31536000, immutable");
            await AssertHeaderAsync("/icons/icon.svg", "public, max-age=86400");

            async Task AssertHeaderAsync(string path, string expected)
            {
                using var response = await client.GetAsync(path);
                response.EnsureSuccessStatusCode();
                var actual = response.Headers.GetValues("Cache-Control").Single();
                Assert.Equal(expected.Split(", ").Order(), actual.Split(", ").Order());
            }
        }
        finally
        {
            webRoot.Delete(recursive: true);
        }
    }
}
