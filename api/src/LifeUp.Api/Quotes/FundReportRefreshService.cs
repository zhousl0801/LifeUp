using LifeUp.Application.Funds;
using LifeUp.Application.Quotes;
using LifeUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LifeUp.Api.Quotes;

public sealed class FundReportRefreshService(IServiceScopeFactory scopes, IOptions<QuoteRefreshOptions> options,
    ILogger<FundReportRefreshService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.IncludeFunds) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var provider = scope.ServiceProvider.GetRequiredService<IFundDisclosureProvider>();
                var codes = await db.FundPositions.Where(p => p.Shares > 0 && p.Code != null)
                    .Select(p => p.Code).ToListAsync(stoppingToken);
                foreach (var code in codes.Select(FundExposure.NormalizeCode).Distinct())
                {
                    // The provider skips current reports and checks stale announcements at most daily on success.
                    await provider.GetAsync(code, stoppingToken, full: true);
                }
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(e, "基金定期报告刷新未完成");
            }
        }
    }
}
