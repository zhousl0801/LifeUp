using LifeUp.Application.Ingest;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using LifeUp.Tests.Ledgers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeUp.Tests.Persistence;

public sealed class QuickEntryPostgresTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 2, 0, 0, TimeSpan.Zero);
    private static readonly BusinessDateProvider Dates = new(new FixedTimeProvider(Now));

    [PostgresFact]
    public async Task ConcurrentDifferentRequestIds_CommitAndApplePay_CreateOnlyOneEntryInPostgres()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using (var seed = database.CreateContext())
        {
            var repository = new LedgerRepository(seed);
            await new LedgerService(repository, Dates).InitializeAsync(new InitializeLedgerRequest(Today.AddDays(-30), 2000m), CancellationToken.None);
            var ledger = Assert.IsType<Ledger>(await repository.GetAsync(CancellationToken.None));
            var dining = await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "餐饮", CancellationToken.None);

            if (dining is null)
            {
                var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, Now, isGroup: true);
                dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, Now, group.Id);
                await repository.AddCategoriesAsync([group, dining], CancellationToken.None);
                await repository.SaveChangesAsync(CancellationToken.None);
            }
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "pg-test-token",
            PreviewSigningKey = "pg-test-preview-signing-key-independent",
            ModelApiKey = "pg-test-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        await using var firstContext = database.CreateContext();
        await using var secondContext = database.CreateContext();
        var firstModel = new StubModelClient(new QuickEntryModelCandidate("expense", 35.00m, Today, "餐饮", "瑞幸咖啡", 0.96m, "咖啡"));
        var secondModel = new StubModelClient(new QuickEntryModelCandidate("expense", 35.00m, Today, "餐饮", "瑞幸咖啡", 0.96m, "咖啡"));

        var firstService = CreateService(firstContext, firstModel, options);
        var secondService = CreateService(secondContext, secondModel, options);

        // 先让两边同时加载同一 Ledger 版本并生成不同预览 RequestId。
        await firstContext.Ledgers.LoadAsync();
        await secondContext.Ledgers.LoadAsync();
        var parse1 = (await firstService.ParseOcrAsync(new QuickEntryParseRequest("瑞幸咖啡 35.00"), CancellationToken.None)).Data!;
        var parse2 = (await secondService.ParseOcrAsync(new QuickEntryParseRequest("瑞幸咖啡 35.00"), CancellationToken.None)).Data!;

        var commitResults = await Task.WhenAll(
            firstService.CommitPreviewAsync(new QuickEntryCommitRequest(parse1.PreviewToken, parse1.RequestId!.Value, "餐饮"), CancellationToken.None),
            secondService.CommitPreviewAsync(new QuickEntryCommitRequest(parse2.PreviewToken, parse2.RequestId!.Value, "餐饮"), CancellationToken.None));

        Assert.Single(commitResults, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);
        Assert.Single(commitResults, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Duplicate);

        // Apple Pay 并发不同 RequestId 同金额同日同样只落库 1 条。
        await using var apFirstContext = database.CreateContext();
        await using var apSecondContext = database.CreateContext();
        var apFirst = CreateService(apFirstContext, new StubModelClient(new QuickEntryModelCandidate("expense", 48.00m, Today, "餐饮", "星巴克", 0.95m, "咖啡")), options);
        var apSecond = CreateService(apSecondContext, new StubModelClient(new QuickEntryModelCandidate("expense", 48.00m, Today, "餐饮", "星巴克", 0.95m, "咖啡")), options);

        var applePayResults = await Task.WhenAll(
            apFirst.RecordApplePayAsync(new QuickEntryApplePayRequest(48.00m, "星巴克", BusinessDate: Today, RequestId: "ap-tx-1"), CancellationToken.None),
            apSecond.RecordApplePayAsync(new QuickEntryApplePayRequest(48.00m, "星巴克", BusinessDate: Today, RequestId: "ap-tx-2"), CancellationToken.None));

        Assert.Single(applePayResults, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);
        Assert.Single(applePayResults, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Duplicate);

        await using var readback = database.CreateContext();
        Assert.Equal(2, await readback.LedgerEntries.CountAsync());
        Assert.Equal(1917.00m, (await readback.CashAccounts.SingleAsync()).Balance);
    }

    [PostgresFact]
    public async Task ApplePay_ConcurrentClassificationDrift_AndMerchantHintVerification_InPostgres()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Guid ledgerId;
        await using (var seed = database.CreateContext())
        {
            var repository = new LedgerRepository(seed);
            await new LedgerService(repository, Dates).InitializeAsync(new InitializeLedgerRequest(Today.AddDays(-30), 2000m), CancellationToken.None);
            var ledger = Assert.IsType<Ledger>(await repository.GetAsync(CancellationToken.None));
            ledgerId = ledger.Id;

            if (await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "餐饮", CancellationToken.None) is null)
            {
                var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, Now, isGroup: true);
                var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, Now, group.Id);
                await repository.AddCategoriesAsync([group, dining], CancellationToken.None);
            }

            if (await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "交通", CancellationToken.None) is null)
            {
                var dining = await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "餐饮", CancellationToken.None);
                var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, Now, dining!.ParentId);
                await repository.AddCategoryAsync(traffic, CancellationToken.None);
            }

            await repository.SaveChangesAsync(CancellationToken.None);

            // 预置 2 条来自普通 entry.create 的 Automatic 同前缀记录，确认 PostgreSQL 批量收据查询会排除它们。
            var entryService = new LedgerEntryService(repository, Dates);
            await entryService.CreateAsync(
                new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 20m, Today.AddDays(-5), "Apple Pay · 工资计划", Guid.NewGuid()),
                LedgerEntrySource.Automatic,
                CancellationToken.None);
            await entryService.CreateAsync(
                new CreateLedgerEntryRequest(LedgerEntryKind.Expense, "餐饮", 21m, Today.AddDays(-4), "Apple Pay · 工资计划", Guid.NewGuid()),
                LedgerEntrySource.Automatic,
                CancellationToken.None);
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "pg-test-token",
            PreviewSigningKey = "pg-test-preview-signing-key-independent",
            ModelApiKey = "pg-test-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var bothEnteredModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modelEntered = 0;

        async Task SynchronizeAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref modelEntered) == 2)
            {
                bothEnteredModel.TrySetResult();
            }

            await bothEnteredModel.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        await using var ctx1 = database.CreateContext();
        await using var ctx2 = database.CreateContext();
        var model1 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, Today, "餐饮", "星巴克", 0.95m, "咖啡");
        });
        var model2 = new CallbackModelClient(async (_, token) =>
        {
            await SynchronizeAsync(token);
            return new QuickEntryModelCandidate("expense", 51.20m, Today, "交通", "星巴克", 0.91m, "漂移");
        });

        var svc1 = CreateService(ctx1, model1, options);
        var svc2 = CreateService(ctx2, model2, options);

        var driftResults = await Task.WhenAll(
            svc1.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: Today, RequestId: "pg-drift-1"), CancellationToken.None),
            svc2.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, "星巴克", BusinessDate: Today, RequestId: "pg-drift-1"), CancellationToken.None));

        var created = Assert.Single(driftResults, result => result.Outcome == QuickEntryOutcomeKind.Created && result.Data?.Status == QuickEntryStatusCodes.Recorded);
        var replayed = Assert.Single(driftResults, result => result.Outcome == QuickEntryOutcomeKind.Ok && result.Data?.Status == QuickEntryStatusCodes.Replayed);
        Assert.Equal(created.Data!.EntryId, replayed.Data!.EntryId);
        Assert.Equal(created.Data.Category, replayed.Data.Category);

        // 再真实写入 1 条与获胜记录同分类的同商户历史记录，并通过 ParseOcrAsync 触发 PostgreSQL GetMutationReceiptsAsync SQL 翻译验证。
        var winningCategory = created.Data.Category!;

        await using (var historyCtx = database.CreateContext())
        {
            var historySvc = CreateService(
                historyCtx,
                new StubModelClient(new QuickEntryModelCandidate("expense", 30.00m, Today.AddDays(-2), winningCategory, "星巴克", 0.95m, "咖啡")),
                options);
            var secondGenuine = await historySvc.RecordApplePayAsync(
                new QuickEntryApplePayRequest(30.00m, "星巴克", BusinessDate: Today.AddDays(-2), RequestId: "pg-hint-2"),
                CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Created, secondGenuine.Outcome);
        }

        await using (var parseCtx = database.CreateContext())
        {
            QuickEntryModelInput? capturedInput = null;
            var parseSvc = CreateService(
                parseCtx,
                new CallbackModelClient((input, _) =>
                {
                    capturedInput = input;
                    return Task.FromResult(new QuickEntryModelCandidate("expense", 19.00m, Today, winningCategory, "星巴克", 0.95m, "咖啡"));
                }),
                options);
            var parseOutcome = await parseSvc.ParseOcrAsync(new QuickEntryParseRequest("星巴克 19.00"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Ok, parseOutcome.Outcome);
            var hint = Assert.Single(capturedInput!.MerchantHints);
            Assert.Equal("星巴克", hint.Merchant);
            Assert.Equal(winningCategory, hint.Category);
            Assert.Equal(2, hint.Count);
        }

        await using var readback = database.CreateContext();
        Assert.Equal(2, await readback.MutationReceipts.CountAsync(receipt =>
            receipt.LedgerId == ledgerId && receipt.Operation == QuickEntryService.QuickEntryCreateOperation));
    }

    [PostgresFact]
    public async Task ApplePay_LongOver200RedactionCollision_AndTruncationBlock_InPostgres()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using (var seed = database.CreateContext())
        {
            var repository = new LedgerRepository(seed);
            await new LedgerService(repository, Dates).InitializeAsync(new InitializeLedgerRequest(Today.AddDays(-30), 2000m), CancellationToken.None);
            var ledger = Assert.IsType<Ledger>(await repository.GetAsync(CancellationToken.None));

            if (await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "餐饮", CancellationToken.None) is null)
            {
                var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, Now, isGroup: true);
                var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, Now, group.Id);
                await repository.AddCategoriesAsync([group, dining], CancellationToken.None);
                await repository.SaveChangesAsync(CancellationToken.None);
            }
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "pg-test-token",
            PreviewSigningKey = "pg-test-preview-signing-key-independent",
            ModelApiKey = "pg-test-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var longA = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店";
        var longB = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店";
        var over200A = string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店";
        var over200B = string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "乙店";

        await using (var context = database.CreateContext())
        {
            var service = CreateService(context, new StubModelClient(new QuickEntryModelCandidate("expense", 51.20m, Today, "餐饮", "忽略", 0.95m, "咖啡")), options);

            var createdLong = await service.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, longA, BusinessDate: Today, RequestId: "pg-long-1"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Created, createdLong.Outcome);

            var conflictLong = await service.RecordApplePayAsync(new QuickEntryApplePayRequest(51.20m, longB, BusinessDate: Today, RequestId: "pg-long-1"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Conflict, conflictLong.Outcome);

            var replayLong = await service.RecordApplePayAsync(new QuickEntryApplePayRequest(51.2m, $"  {longA}  ", BusinessDate: Today, RequestId: "pg-long-1"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Ok, replayLong.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Replayed, replayLong.Data!.Status);

            var createdOver200 = await service.RecordApplePayAsync(new QuickEntryApplePayRequest(61.20m, over200A, BusinessDate: Today, RequestId: "pg-over200-1"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Created, createdOver200.Outcome);

            var conflictOver200 = await service.RecordApplePayAsync(new QuickEntryApplePayRequest(61.20m, over200B, BusinessDate: Today, RequestId: "pg-over200-1"), CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Conflict, conflictOver200.Outcome);

            var blocked = await service.RecordApplePayAsync(
                new QuickEntryApplePayRequest(71.20m, string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "基金申购", BusinessDate: Today, RequestId: "pg-block-1"),
                CancellationToken.None);
            Assert.Equal(QuickEntryOutcomeKind.Ok, blocked.Outcome);
            Assert.Equal(QuickEntryStatusCodes.Blocked, blocked.Data!.Status);
        }

        // 并发脱敏碰撞（短文本尾号不同但脱敏后展示一致）仅获胜者入账，另一个 409。
        var bothEnteredModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredCount = 0;

        async Task SynchronizeAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref enteredCount) == 2)
            {
                bothEnteredModel.TrySetResult();
            }

            await bothEnteredModel.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        await using var ctx1 = database.CreateContext();
        await using var ctx2 = database.CreateContext();
        var svc1 = CreateService(
            ctx1,
            new CallbackModelClient(async (_, token) =>
            {
                await SynchronizeAsync(token);
                return new QuickEntryModelCandidate("expense", 81.20m, Today, "餐饮", "忽略", 0.95m, "咖啡");
            }),
            options);
        var svc2 = CreateService(
            ctx2,
            new CallbackModelClient(async (_, token) =>
            {
                await SynchronizeAsync(token);
                return new QuickEntryModelCandidate("expense", 81.20m, Today, "餐饮", "忽略", 0.95m, "咖啡");
            }),
            options);

        var concurrentResults = await Task.WhenAll(
            svc1.RecordApplePayAsync(new QuickEntryApplePayRequest(81.20m, "星巴克 尾号1234", BusinessDate: Today, RequestId: "pg-tail-race"), CancellationToken.None),
            svc2.RecordApplePayAsync(new QuickEntryApplePayRequest(81.20m, "星巴克 尾号5678", BusinessDate: Today, RequestId: "pg-tail-race"), CancellationToken.None));

        Assert.Single(concurrentResults, result => result.Outcome == QuickEntryOutcomeKind.Created);
        Assert.Single(concurrentResults, result => result.Outcome == QuickEntryOutcomeKind.Conflict);

        await using var readback = database.CreateContext();
        var entries = await readback.LedgerEntries.ToListAsync();
        var receipts = await readback.MutationReceipts
            .Where(receipt => receipt.Operation == QuickEntryService.QuickEntryCreateOperation)
            .ToListAsync();

        Assert.Equal(3, entries.Count);
        Assert.Equal(3, receipts.Count);
        Assert.All(receipts, receipt => Assert.Equal(64, receipt.Fingerprint.Length));
        Assert.DoesNotContain(entries, entry => (entry.Note ?? string.Empty).Contains("甲店", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => (entry.Note ?? string.Empty).Contains("1234", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => (entry.Note ?? string.Empty).Contains("5678", StringComparison.Ordinal));
        Assert.DoesNotContain(receipts, receipt => receipt.ResponseJson.Contains("甲店", StringComparison.Ordinal));
        Assert.DoesNotContain(receipts, receipt => receipt.ResponseJson.Contains("1234", StringComparison.Ordinal));
        Assert.DoesNotContain(receipts, receipt => receipt.ResponseJson.Contains("5678", StringComparison.Ordinal));
        Assert.DoesNotContain(receipts, receipt => (receipt.BeforeJson ?? string.Empty).Contains("甲店", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task ApplePay_And_Ocr_SurrogatePairBoundary_ReplaysAndConflictsInPostgres()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using (var seed = database.CreateContext())
        {
            var repository = new LedgerRepository(seed);
            await new LedgerService(repository, Dates).InitializeAsync(new InitializeLedgerRequest(Today.AddDays(-30), 2000m), CancellationToken.None);
            var ledger = Assert.IsType<Ledger>(await repository.GetAsync(CancellationToken.None));

            if (await repository.GetCategoryAsync(ledger.Id, LedgerEntryKind.Expense, "餐饮", CancellationToken.None) is null)
            {
                var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, Now, isGroup: true);
                var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, Now, group.Id);
                await repository.AddCategoriesAsync([group, dining], CancellationToken.None);
                await repository.SaveChangesAsync(CancellationToken.None);
            }
        }

        var options = new StaticOptionsMonitor<QuickEntryOptions>(new QuickEntryOptions
        {
            Enabled = true,
            IngestToken = "pg-test-token",
            PreviewSigningKey = "pg-test-preview-signing-key-independent",
            ModelApiKey = "pg-test-key",
            ModelName = "deepseek-flash",
            DuplicateWindowMinutes = 5
        });

        var cases = new (int PrefixLength, bool KeepsEmoji, decimal ApplePayAmount, decimal OcrAmount)[]
        {
            (38, true, 38.10m, 38.20m),
            (39, false, 39.10m, 39.20m),
            (40, false, 40.10m, 40.20m)
        };

        await using (var context = database.CreateContext())
        {
            foreach (var (prefixLength, keepsEmoji, applePayAmount, ocrAmount) in cases)
            {
                var prefix = new string('甲', prefixLength);
                var firstMerchant = prefix + "😀店";
                var differentSuffixMerchant = prefix + "😀分店";
                var expectedMerchant = keepsEmoji ? prefix + "😀" : prefix;
                var expectedApplePayNote = $"Apple Pay · {expectedMerchant}";
                var expectedOcrNote = $"截图记账 · {expectedMerchant}";
                var applePayRequestId = $"pg-surrogate-ap-{prefixLength}";

                var applePayService = CreateService(
                    context,
                    new StubModelClient(new QuickEntryModelCandidate("expense", applePayAmount, Today, "餐饮", "忽略", 0.95m, "咖啡")),
                    options);

                var createdApplePay = await applePayService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(applePayAmount, firstMerchant, BusinessDate: Today, RequestId: applePayRequestId),
                    CancellationToken.None);
                Assert.Equal(QuickEntryOutcomeKind.Created, createdApplePay.Outcome);
                Assert.Equal(expectedApplePayNote, createdApplePay.Data!.Note);

                var replayedApplePay = await applePayService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(applePayAmount, $"  {firstMerchant}  ", BusinessDate: Today, RequestId: applePayRequestId),
                    CancellationToken.None);
                Assert.Equal(QuickEntryOutcomeKind.Ok, replayedApplePay.Outcome);
                Assert.Equal(QuickEntryStatusCodes.Replayed, replayedApplePay.Data!.Status);
                Assert.Equal(createdApplePay.Data.EntryId, replayedApplePay.Data.EntryId);
                Assert.Equal(expectedApplePayNote, replayedApplePay.Data.Note);

                var conflictApplePay = await applePayService.RecordApplePayAsync(
                    new QuickEntryApplePayRequest(applePayAmount, differentSuffixMerchant, BusinessDate: Today, RequestId: applePayRequestId),
                    CancellationToken.None);
                Assert.Equal(QuickEntryOutcomeKind.Conflict, conflictApplePay.Outcome);

                if (prefixLength == 39)
                {
                    var conflictDifferentEmoji = await applePayService.RecordApplePayAsync(
                        new QuickEntryApplePayRequest(applePayAmount, prefix + "🤔店", BusinessDate: Today, RequestId: applePayRequestId),
                        CancellationToken.None);
                    Assert.Equal(QuickEntryOutcomeKind.Conflict, conflictDifferentEmoji.Outcome);
                }

                var ocrService = CreateService(
                    context,
                    new StubModelClient(new QuickEntryModelCandidate("expense", ocrAmount, Today, "餐饮", firstMerchant, 0.95m, "咖啡")),
                    options);
                var parse = await ocrService.ParseOcrAsync(new QuickEntryParseRequest($"咖啡 {ocrAmount:0.00}"), CancellationToken.None);
                Assert.Equal(QuickEntryStatusCodes.Ready, parse.Data!.Status);
                Assert.Equal(expectedMerchant, parse.Data.Candidate!.Merchant);
                Assert.Equal(expectedOcrNote, parse.Data.Candidate.Note);

                var commitRequest = new QuickEntryCommitRequest(parse.Data.PreviewToken, parse.Data.RequestId!.Value, "餐饮");
                var createdOcr = await ocrService.CommitPreviewAsync(commitRequest, CancellationToken.None);
                Assert.Equal(QuickEntryOutcomeKind.Created, createdOcr.Outcome);
                Assert.Equal(expectedOcrNote, createdOcr.Data!.Note);

                var replayedOcr = await ocrService.CommitPreviewAsync(commitRequest, CancellationToken.None);
                Assert.Equal(QuickEntryOutcomeKind.Ok, replayedOcr.Outcome);
                Assert.Equal(QuickEntryStatusCodes.Replayed, replayedOcr.Data!.Status);
                Assert.Equal(createdOcr.Data.EntryId, replayedOcr.Data.EntryId);
                Assert.Equal(expectedOcrNote, replayedOcr.Data.Note);
            }
        }

        await using var readback = database.CreateContext();
        var entries = await readback.LedgerEntries.ToListAsync();
        var receipts = await readback.MutationReceipts
            .Where(receipt => receipt.Operation == QuickEntryService.QuickEntryCreateOperation)
            .ToListAsync();

        Assert.Equal(6, entries.Count);
        Assert.Equal(6, receipts.Count);
        Assert.All(entries, entry =>
        {
            Assert.False(HasUnpairedSurrogate(entry.Note ?? string.Empty));
            Assert.DoesNotContain('\uFFFD', entry.Note ?? string.Empty);
        });
        Assert.All(receipts, receipt =>
        {
            Assert.DoesNotContain('\uFFFD', receipt.ResponseJson);
            Assert.DoesNotContain("\\uFFFD", receipt.ResponseJson, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static bool HasUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return true;
                }

                i++;
            }
            else if (char.IsLowSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static QuickEntryService CreateService(
        AppDbContext context,
        IQuickEntryModelClient modelClient,
        IOptionsMonitor<QuickEntryOptions> options)
    {
        var repository = new LedgerRepository(context);
        var entries = new LedgerEntryService(repository, Dates);
        return new QuickEntryService(repository, entries, Dates, modelClient, options, NullLogger<QuickEntryService>.Instance);
    }

    private sealed class StubModelClient(QuickEntryModelCandidate reply) : IQuickEntryModelClient
    {
        public Task<QuickEntryModelCandidate> ParseAsync(QuickEntryModelInput input, CancellationToken cancellationToken)
        {
            return Task.FromResult(reply);
        }
    }

    private sealed class CallbackModelClient(
        Func<QuickEntryModelInput, CancellationToken, Task<QuickEntryModelCandidate>> callback) : IQuickEntryModelClient
    {
        public Task<QuickEntryModelCandidate> ParseAsync(QuickEntryModelInput input, CancellationToken cancellationToken)
        {
            return callback(input, cancellationToken);
        }
    }

    private sealed class StaticOptionsMonitor<TOptions>(TOptions value) : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue => value;

        public TOptions Get(string? name)
        {
            return value;
        }

        public IDisposable? OnChange(Action<TOptions, string?> listener)
        {
            return null;
        }
    }
}
