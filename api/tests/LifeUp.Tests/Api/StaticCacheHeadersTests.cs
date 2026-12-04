using Microsoft.AspNetCore.Hosting;

namespace LifeUp.Tests.Api;

public sealed class StaticCacheHeadersTests
{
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
