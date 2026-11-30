using System.Security.Cryptography;
using System.Text;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Application.Plans;
using LifeUp.Domain.Plans;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;

namespace LifeUp.Tests.Plans;

public sealed class PlanServiceVersionTests
{
    [Fact]
    public async Task PauseAndResume_ProtectVersionAndReplayReceipts()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var dbContext = new AppDbContext(options);
        var ledgerRepository = new LedgerRepository(dbContext);
        var dates = new BusinessDateProvider(new FixedTimeProvider(new DateTimeOffset(2026, 10, 21, 2, 0, 0, TimeSpan.Zero)));
        var token = CancellationToken.None;
        await new LedgerService(ledgerRepository, dates).InitializeAsync(new(dates.Today.AddMonths(-1), 1000m), token);
        var service = new PlanService(ledgerRepository, new PlanRepository(dbContext), dates);
        var created = await service.SaveAsync(new SavePlanRequest(
            null, AutoPlanType.ProvidentDeposit, null, 50m, AutoPlanCycle.Monthly, 21,
            null, new TimeOnly(9, 0), dates.Today, null, Guid.NewGuid(), null), token);
        var plan = Assert.IsType<PlanDto>(created.Result);
        var pauseRequest = new PlanActionRequest(Guid.NewGuid(), plan.Version);

        var rejectedPause = await service.PauseAsync(plan.Id, pauseRequest with { ExpectedVersion = plan.Version + 1 }, token);
        var paused = Assert.IsType<PlanDto>((await service.PauseAsync(plan.Id, pauseRequest, token)).Result);
        var rejectedResume = await service.ResumeAsync(plan.Id, new(Guid.NewGuid(), plan.Version), token);
        var resumeRequest = new PlanActionRequest(Guid.NewGuid(), paused.Version);
        var resumed = Assert.IsType<PlanDto>((await service.ResumeAsync(plan.Id, resumeRequest, token)).Result);

        Assert.Equal(AssetOperationStatus.Conflict, rejectedPause.Status);
        Assert.Equal(AssetOperationStatus.Conflict, rejectedResume.Status);
        Assert.False(paused.IsActive);
        Assert.True(resumed.IsActive);
        var pauseReceipt = Assert.IsType<PlanDto>((await service.PauseAsync(plan.Id, pauseRequest, token)).Result);
        var resumeReceipt = Assert.IsType<PlanDto>((await service.ResumeAsync(plan.Id, resumeRequest, token)).Result);
        Assert.Equal((paused.Id, paused.Version, false), (pauseReceipt.Id, pauseReceipt.Version, pauseReceipt.IsActive));
        Assert.Equal((resumed.Id, resumed.Version, true), (resumeReceipt.Id, resumeReceipt.Version, resumeReceipt.IsActive));
        Assert.Equal(AssetOperationStatus.Conflict,
            (await service.ResumeAsync(plan.Id, resumeRequest with { ExpectedVersion = resumed.Version }, token)).Status);

        var legacyRequest = new PlanActionRequest(Guid.NewGuid());
        var legacyPaused = Assert.IsType<PlanDto>((await service.PauseAsync(plan.Id, legacyRequest, token)).Result);
        var legacyJson = $$$"""{"planId":"{{{plan.Id}}}","request":{"requestId":"{{{legacyRequest.RequestId}}}"}}""";
        var oldFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyJson)));
        var receipt = await dbContext.MutationReceipts.SingleAsync(item => item.RequestId == legacyRequest.RequestId, token);

        Assert.Equal(oldFingerprint, receipt.Fingerprint);
        var legacyReceipt = Assert.IsType<PlanDto>((await service.PauseAsync(plan.Id, legacyRequest, token)).Result);
        Assert.Equal((legacyPaused.Id, legacyPaused.Version, false), (legacyReceipt.Id, legacyReceipt.Version, legacyReceipt.IsActive));
        Assert.True(Assert.IsType<PlanDto>((await service.ResumeAsync(plan.Id, new(Guid.NewGuid()), token)).Result).IsActive);
    }
}
