using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LifeUp.Api.Controllers;
using LifeUp.Application.Ingest;
using LifeUp.Domain.Cash;
using LifeUp.Domain.Ledgers;
using LifeUp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LifeUp.Tests.Api;

public sealed class QuickEntryEndpointsTests
{
    private const string IngestToken = "ingest-secret-token-for-tests";
    private const string PreviewSigningKey = "preview-signing-key-independent-for-tests";
    private const string ModelApiKey = "sk-stub-model-key-never-leak";

    [Fact]
    public async Task StatusAndProtectedEndpoints_RespectDisabledDefaultAndHideSecrets()
    {
        using var factory = new QuickEntryApiFactory(enabled: false, ingestToken: null, previewSigningKey: null, modelApiKey: null, modelBaseUrl: "https://api.deepseek.com");
        using var client = factory.CreateHttpsClient();

        var status = await client.GetFromJsonAsync<JsonElement>("/api/ingest/quick-entry/status");
        Assert.False(status.GetProperty("enabled").GetBoolean());
        Assert.False(status.GetProperty("previewSigningKeyConfigured").GetBoolean());
        Assert.False(status.GetProperty("isReady").GetBoolean());
        Assert.DoesNotContain("api.deepseek.com", status.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var parseResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "星巴克 30" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, parseResponse.StatusCode);
        var parseProblem = await parseResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(parseProblem.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(parseProblem.GetProperty("detail").GetString()));

        var applePayResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 30m, merchant = "星巴克" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, applePayResponse.StatusCode);
    }

    [Fact]
    public async Task StatusAndProtectedEndpoints_FailClosedWhenPreviewSigningKeyIsMissingOrMatchesIngestToken()
    {
        using var missingFactory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: null,
            modelApiKey: ModelApiKey,
            modelBaseUrl: "https://api.deepseek.com");
        using var missingClient = missingFactory.CreateHttpsClient();
        missingClient.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        var missingStatus = await missingClient.GetFromJsonAsync<JsonElement>("/api/ingest/quick-entry/status");
        Assert.True(missingStatus.GetProperty("enabled").GetBoolean());
        Assert.True(missingStatus.GetProperty("tokenConfigured").GetBoolean());
        Assert.False(missingStatus.GetProperty("previewSigningKeyConfigured").GetBoolean());
        Assert.True(missingStatus.GetProperty("modelConfigured").GetBoolean());
        Assert.False(missingStatus.GetProperty("isReady").GetBoolean());
        Assert.Contains("QuickEntry__PreviewSigningKey", missingStatus.GetProperty("message").GetString());
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await missingClient.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "星巴克 30" })).StatusCode);

        using var sameFactory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: IngestToken,
            modelApiKey: ModelApiKey,
            modelBaseUrl: "https://api.deepseek.com");
        using var sameClient = sameFactory.CreateHttpsClient();
        sameClient.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        var sameStatus = await sameClient.GetFromJsonAsync<JsonElement>("/api/ingest/quick-entry/status");
        Assert.False(sameStatus.GetProperty("previewSigningKeyConfigured").GetBoolean());
        Assert.False(sameStatus.GetProperty("isReady").GetBoolean());
        Assert.Contains("不能与 QuickEntry__IngestToken 相同", sameStatus.GetProperty("message").GetString());
        Assert.DoesNotContain(IngestToken, sameStatus.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await sameClient.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 30m, merchant = "星巴克" })).StatusCode);
    }

    [Fact]
    public async Task FullHttpFlow_WithLocalStubModel_CoversAuthRedactionIntentDedupWriteNoBalanceLeakAndTemplates()
    {
        await using var stubModel = await StubOpenAiServer.StartAsync();
        var logCollector = new InMemoryLogProvider();
        using var factory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: PreviewSigningKey,
            modelApiKey: ModelApiKey,
            modelBaseUrl: stubModel.BaseUrl,
            modelName: "deepseek-flash",
            logProvider: logCollector);
        await factory.SeedLedgerAsync();
        using var client = factory.CreateHttpsClient();

        // 1. 状态端点公开但无密钥
        var status = await client.GetFromJsonAsync<JsonElement>("/api/ingest/quick-entry/status");
        Assert.True(status.GetProperty("isReady").GetBoolean());
        Assert.True(status.GetProperty("previewSigningKeyConfigured").GetBoolean());
        Assert.DoesNotContain(IngestToken, status.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(PreviewSigningKey, status.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(ModelApiKey, status.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(stubModel.BaseUrl, status.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // 2. 鉴权失败（缺失与错误），响应同时含 detail 和统一 message
        var unauthorizedMissing = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "星巴克 35" });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedMissing.StatusCode);
        var unauthBody = await unauthorizedMissing.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(unauthBody.GetProperty("message").GetString()));

        client.DefaultRequestHeaders.Add(IngestController.TokenHeader, "wrong-token");
        var unauthorizedWrong = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "星巴克 35" });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedWrong.StatusCode);

        client.DefaultRequestHeaders.Remove(IngestController.TokenHeader);
        client.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        // 3. OCR 解析走真实 HTTP stub 模型：校验脱敏与最小上下文
        stubModel.NextReplyJson = """{"intent":"expense","amount":36.50,"businessDate":null,"category":"餐饮","merchant":"星巴克","confidence":0.95,"reason":"咖啡消费"}""";
        const string sensitiveOcr = "星巴克 消费 36.50 卡号 6222 0210 0111 2222 333 手机13800138000 余额99999.00";
        var parseResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = sensitiveOcr });
        Assert.Equal(HttpStatusCode.OK, parseResponse.StatusCode);

        var parseBody = await parseResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Ready, parseBody.GetProperty("status").GetString());
        var previewToken = parseBody.GetProperty("previewToken").GetString()!;
        var requestId = parseBody.GetProperty("requestId").GetGuid();

        Assert.NotNull(stubModel.LastRequestBody);
        Assert.Contains("deepseek-flash", stubModel.LastRequestBody);
        Assert.Contains("json_object", stubModel.LastRequestBody);
        Assert.DoesNotContain("6222 0210 0111 2222 333", stubModel.LastRequestBody);
        Assert.DoesNotContain("13800138000", stubModel.LastRequestBody);
        Assert.DoesNotContain("99999.00", stubModel.LastRequestBody);
        Assert.DoesNotContain("456.78", stubModel.LastRequestBody);
        Assert.DoesNotContain("私密备注", stubModel.LastRequestBody);

        // 4. 预览确认禁止更换 RequestId 重放
        var swappedIdResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry/commit", new
        {
            previewToken,
            requestId = Guid.NewGuid(),
            category = "餐饮"
        });
        Assert.Equal(HttpStatusCode.Conflict, swappedIdResponse.StatusCode);
        var swappedBody = await swappedIdResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(swappedBody.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(swappedBody.GetProperty("detail").GetString()));

        // 5. 预览确认写入 -> 201 Created（不暴露 cashBalance），重复 RequestId -> 200 replayed
        var commitResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry/commit", new
        {
            previewToken,
            requestId,
            category = "餐饮"
        });
        Assert.Equal(HttpStatusCode.Created, commitResponse.StatusCode);
        var commitBody = await commitResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Recorded, commitBody.GetProperty("status").GetString());
        Assert.Equal(36.50m, commitBody.GetProperty("amount").GetDecimal());
        Assert.False(commitBody.TryGetProperty("cashBalance", out _));

        var replayResponse = await client.PostAsJsonAsync("/api/ingest/quick-entry/commit", new
        {
            previewToken,
            requestId,
            category = "餐饮"
        });
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replayBody = await replayResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayBody.GetProperty("status").GetString());
        Assert.False(replayBody.TryGetProperty("cashBalance", out _));

        // 6. 新预览同日同金额 -> 200 duplicate
        var secondParse = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "星巴克 36.50" });
        Assert.Equal(HttpStatusCode.OK, secondParse.StatusCode);
        var secondParseBody = await secondParse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Duplicate, secondParseBody.GetProperty("status").GetString());

        // 7. Apple Pay 根路径：拒绝歧义逗号/非人民币/超两位小数；空字符串跳过；正常交易以系统金额为准且无 cashBalance
        var ambiguousAmount = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = "12,50", merchant = "星巴克" });
        Assert.Equal(HttpStatusCode.BadRequest, ambiguousAmount.StatusCode);
        var ambiguousBody = await ambiguousAmount.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ambiguousBody.TryGetProperty("errors", out _));

        var wrongCurrency = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = "$12.50", merchant = "星巴克" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongCurrency.StatusCode);

        var extraScale = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = "12.345", merchant = "星巴克" });
        Assert.Equal(HttpStatusCode.BadRequest, extraScale.StatusCode);

        var applePaySkip = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = "", merchant = "星巴克" });
        Assert.Equal(HttpStatusCode.OK, applePaySkip.StatusCode);
        Assert.Equal(QuickEntryStatusCodes.Skipped, (await applePaySkip.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        stubModel.NextReplyJson = """{"intent":"expense","amount":999.99,"businessDate":null,"category":"交通","merchant":"忽略","confidence":0.9,"reason":"打车"}""";
        var applePayOk = await client.PostAsJsonAsync("/api/ingest/quick-entry", new
        {
            amount = "¥51.20",
            merchant = "滴滴出行",
            requestId = "apple-pay-http-tx-1"
        });
        Assert.Equal(HttpStatusCode.Created, applePayOk.StatusCode);
        var applePayBody = await applePayOk.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(51.20m, applePayBody.GetProperty("amount").GetDecimal());
        Assert.Equal("交通", applePayBody.GetProperty("category").GetString());
        Assert.False(applePayBody.TryGetProperty("cashBalance", out _));

        var applePayReplay = await client.PostAsJsonAsync("/api/ingest/quick-entry", new
        {
            amount = "51.20",
            merchant = "滴滴出行",
            requestId = "apple-pay-http-tx-1"
        });
        Assert.Equal(HttpStatusCode.OK, applePayReplay.StatusCode);
        var applePayReplayBody = await applePayReplay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Replayed, applePayReplayBody.GetProperty("status").GetString());
        Assert.False(applePayReplayBody.TryGetProperty("cashBalance", out _));

        // 8. 意图拦截：投资交易不入账
        stubModel.NextReplyJson = """{"intent":"investment","amount":200,"businessDate":null,"category":null,"merchant":"某证券","confidence":0.98,"reason":"买基金"}""";
        var blocked = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 200m, merchant = "某证券" });
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.Equal(QuickEntryStatusCodes.Blocked, (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        // 9. 静态模板托管校验（依赖构建产物 wwwroot/shortcuts/）
        var tpl1 = await client.GetAsync("/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut");
        var tpl2 = await client.GetAsync("/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut");
        Assert.Equal(HttpStatusCode.OK, tpl1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tpl2.StatusCode);
        Assert.Equal("application/octet-stream", tpl1.Content.Headers.ContentType?.MediaType);
        Assert.Contains("attachment", tpl1.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", tpl1.Headers.GetValues("X-Content-Type-Options").Single());

        // 10. 验证库内写入 Source=Automatic、专属 quick-entry.create 收据且日志无原文与密钥
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var autoEntries = await db.LedgerEntries.Where(entry => entry.Source == LedgerEntrySource.Automatic).ToListAsync();
            Assert.Equal(2, autoEntries.Count);
            var quickReceipts = await db.MutationReceipts
                .Where(receipt => receipt.Operation == QuickEntryService.QuickEntryCreateOperation)
                .ToListAsync();
            Assert.Equal(2, quickReceipts.Count);
        }

        Assert.DoesNotContain(logCollector.Messages, message => message.Contains(IngestToken, StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains(PreviewSigningKey, StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains(ModelApiKey, StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("13800138000", StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("6222 0210 0111 2222 333", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusAndStaticFiles_PrioritizeSignedTemplatePerItemAndDegradeUnsigned()
    {
        var tempWebRoot = Path.Combine(Path.GetTempPath(), $"lifeup-shortcuts-test-{Guid.NewGuid():N}");
        var shortcutsDir = Path.Combine(tempWebRoot, "shortcuts");
        Directory.CreateDirectory(shortcutsDir);

        try
        {
            // 仅放置 screenshot 签名版 + 两者未签名版，不触碰真实仓库目录也不执行真实签名。
            await File.WriteAllBytesAsync(Path.Combine(shortcutsDir, "lifeup-screenshot-quick-entry.shortcut"), [0x41, 0x45, 0x41, 0x31]);
            await File.WriteAllBytesAsync(Path.Combine(shortcutsDir, "lifeup-screenshot-quick-entry.unsigned.shortcut"), [0x62, 0x70, 0x6C]);
            await File.WriteAllBytesAsync(Path.Combine(shortcutsDir, "lifeup-apple-pay-quick-entry.unsigned.shortcut"), [0x62, 0x70, 0x6C]);

            using var factory = new QuickEntryApiFactory(
                enabled: false,
                ingestToken: null,
                previewSigningKey: null,
                modelApiKey: null,
                modelBaseUrl: "https://api.deepseek.com",
                webRootOverride: tempWebRoot);
            using var client = factory.CreateHttpsClient();

            var status = await client.GetFromJsonAsync<JsonElement>("/api/ingest/quick-entry/status");
            var templates = status.GetProperty("templates").EnumerateArray().ToList();
            var screenshot = templates.Single(item => item.GetProperty("id").GetString() == "screenshot");
            var applePay = templates.Single(item => item.GetProperty("id").GetString() == "apple-pay");

            Assert.True(screenshot.GetProperty("available").GetBoolean());
            Assert.True(screenshot.GetProperty("signed").GetBoolean());
            Assert.Equal("lifeup-screenshot-quick-entry.shortcut", screenshot.GetProperty("fileName").GetString());
            Assert.Equal("/shortcuts/lifeup-screenshot-quick-entry.shortcut", screenshot.GetProperty("downloadUrl").GetString());
            Assert.True(screenshot.GetProperty("unsignedAvailable").GetBoolean());
            Assert.Equal("/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut", screenshot.GetProperty("unsignedDownloadUrl").GetString());

            Assert.True(applePay.GetProperty("available").GetBoolean());
            Assert.False(applePay.GetProperty("signed").GetBoolean());
            Assert.Equal("lifeup-apple-pay-quick-entry.unsigned.shortcut", applePay.GetProperty("fileName").GetString());
            Assert.Equal("/shortcuts/lifeup-apple-pay-quick-entry.unsigned.shortcut", applePay.GetProperty("downloadUrl").GetString());

            var signedResponse = await client.GetAsync("/shortcuts/lifeup-screenshot-quick-entry.shortcut");
            Assert.Equal(HttpStatusCode.OK, signedResponse.StatusCode);
            Assert.Equal("application/octet-stream", signedResponse.Content.Headers.ContentType?.MediaType);
            Assert.Contains("attachment", signedResponse.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("no-cache", signedResponse.Headers.CacheControl?.ToString());
            Assert.Equal("nosniff", signedResponse.Headers.GetValues("X-Content-Type-Options").Single());
        }
        finally
        {
            if (Directory.Exists(tempWebRoot))
            {
                Directory.Delete(tempWebRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ApplePay_HttpFlow_DistinguishesLongOver200AndRedactionCollisions_AndBlocksAfterTruncation()
    {
        await using var stubModel = await StubOpenAiServer.StartAsync();
        stubModel.NextReplyJson = """{"intent":"expense","amount":51.20,"businessDate":null,"category":"餐饮","merchant":"忽略","confidence":0.95,"reason":"咖啡"}""";
        var logCollector = new InMemoryLogProvider();
        using var factory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: PreviewSigningKey,
            modelApiKey: ModelApiKey,
            modelBaseUrl: stubModel.BaseUrl,
            modelName: "deepseek-flash",
            logProvider: logCollector);
        await factory.SeedLedgerAsync();
        using var client = factory.CreateHttpsClient();
        client.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        var longA = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "甲店";
        var longB = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "乙店";

        var createdLong = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 51.20m, merchant = longA, requestId = "http-long-1" });
        Assert.Equal(HttpStatusCode.Created, createdLong.StatusCode);

        var conflictLong = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 51.20m, merchant = longB, requestId = "http-long-1" });
        Assert.Equal(HttpStatusCode.Conflict, conflictLong.StatusCode);
        var conflictBody = await conflictLong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(conflictBody.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(conflictBody.GetProperty("detail").GetString()));

        var replayLong = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = "51.2", merchant = $"  {longA}  ", requestId = "http-long-1" });
        Assert.Equal(HttpStatusCode.OK, replayLong.StatusCode);
        var replayLongBody = await replayLong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayLongBody.GetProperty("status").GetString());
        Assert.DoesNotContain("甲店", replayLongBody.GetProperty("note").GetString() ?? string.Empty, StringComparison.Ordinal);

        var over200A = string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "甲店";
        var over200B = string.Concat(Enumerable.Repeat("连锁咖啡", 60)) + "乙店";
        Assert.Equal(
            HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 61.20m, merchant = over200A, requestId = "http-over200-1" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 61.20m, merchant = over200B, requestId = "http-over200-1" })).StatusCode);

        Assert.Equal(
            HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 71.20m, merchant = "星巴克 尾号1234", requestId = "http-tail-1" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = 71.20m, merchant = "星巴克 尾号5678", requestId = "http-tail-1" })).StatusCode);

        var blockedLong = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry",
            new { amount = 81.20m, merchant = string.Concat(Enumerable.Repeat("连锁咖啡", 10)) + "基金申购", requestId = "http-block-1" });
        Assert.Equal(HttpStatusCode.OK, blockedLong.StatusCode);
        Assert.Equal(QuickEntryStatusCodes.Blocked, (await blockedLong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entries = await db.LedgerEntries.Where(entry => entry.Source == LedgerEntrySource.Automatic).ToListAsync();
            Assert.Equal(3, entries.Count);
            Assert.DoesNotContain(entries, entry => (entry.Note ?? string.Empty).Contains("甲店", StringComparison.Ordinal));
            Assert.DoesNotContain(entries, entry => (entry.Note ?? string.Empty).Contains("1234", StringComparison.Ordinal));

            var receipts = await db.MutationReceipts.Where(receipt => receipt.Operation == QuickEntryService.QuickEntryCreateOperation).ToListAsync();
            Assert.Equal(3, receipts.Count);
            Assert.DoesNotContain(receipts, receipt => receipt.ResponseJson.Contains("甲店", StringComparison.Ordinal));
            Assert.DoesNotContain(receipts, receipt => receipt.ResponseJson.Contains("1234", StringComparison.Ordinal));
        }

        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("甲店", StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("乙店", StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("1234", StringComparison.Ordinal));
        Assert.DoesNotContain(logCollector.Messages, message => message.Contains("5678", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(38, true)]
    [InlineData(39, false)]
    [InlineData(40, false)]
    public async Task ApplePay_And_Ocr_HttpFlow_SurrogatePairBoundary_ReplaysAndConflictsDifferentSuffix(
        int prefixLength,
        bool keepsEmoji)
    {
        await using var stubModel = await StubOpenAiServer.StartAsync();
        using var factory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: PreviewSigningKey,
            modelApiKey: ModelApiKey,
            modelBaseUrl: stubModel.BaseUrl,
            modelName: "deepseek-flash");
        await factory.SeedLedgerAsync();
        using var client = factory.CreateHttpsClient();
        client.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        var prefix = new string('甲', prefixLength);
        var firstMerchant = prefix + "😀店";
        var differentSuffixMerchant = prefix + "😀分店";
        var expectedMerchant = keepsEmoji ? prefix + "😀" : prefix;
        var expectedApplePayNote = $"Apple Pay · {expectedMerchant}";
        var expectedOcrNote = $"截图记账 · {expectedMerchant}";
        var applePayRequestId = $"http-surrogate-ap-{prefixLength}";

        stubModel.NextReplyJson = """{"intent":"expense","amount":51.20,"businessDate":null,"category":"餐饮","merchant":"忽略","confidence":0.95,"reason":"咖啡"}""";
        var createdApplePay = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry",
            new { amount = 51.20m, merchant = firstMerchant, requestId = applePayRequestId });
        Assert.Equal(HttpStatusCode.Created, createdApplePay.StatusCode);
        var createdApplePayBody = await createdApplePay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedApplePayNote, createdApplePayBody.GetProperty("note").GetString());
        Assert.False(HasUnpairedSurrogate(createdApplePayBody.GetProperty("note").GetString()!));

        var replayedApplePay = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry",
            new { amount = "51.2", merchant = $"  {firstMerchant}  ", requestId = applePayRequestId });
        Assert.Equal(HttpStatusCode.OK, replayedApplePay.StatusCode);
        var replayedApplePayBody = await replayedApplePay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayedApplePayBody.GetProperty("status").GetString());
        Assert.Equal(expectedApplePayNote, replayedApplePayBody.GetProperty("note").GetString());

        var conflictApplePay = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry",
            new { amount = 51.20m, merchant = differentSuffixMerchant, requestId = applePayRequestId });
        Assert.Equal(HttpStatusCode.Conflict, conflictApplePay.StatusCode);

        if (prefixLength == 39)
        {
            var conflictDifferentEmoji = await client.PostAsJsonAsync(
                "/api/ingest/quick-entry",
                new { amount = 51.20m, merchant = prefix + "🤔店", requestId = applePayRequestId });
            Assert.Equal(HttpStatusCode.Conflict, conflictDifferentEmoji.StatusCode);
        }

        stubModel.NextReplyJson = JsonSerializer.Serialize(new
        {
            intent = "expense",
            amount = 61.20m,
            businessDate = (string?)null,
            category = "餐饮",
            merchant = firstMerchant,
            confidence = 0.95m,
            reason = "咖啡"
        });
        var parseOcr = await client.PostAsJsonAsync("/api/ingest/quick-entry/parse", new { ocrText = "咖啡 61.20" });
        Assert.Equal(HttpStatusCode.OK, parseOcr.StatusCode);
        var parseOcrBody = await parseOcr.Content.ReadFromJsonAsync<JsonElement>();
        var previewToken = parseOcrBody.GetProperty("previewToken").GetString()!;
        var ocrRequestId = parseOcrBody.GetProperty("requestId").GetGuid();
        Assert.Equal(expectedMerchant, parseOcrBody.GetProperty("candidate").GetProperty("merchant").GetString());
        Assert.Equal(expectedOcrNote, parseOcrBody.GetProperty("candidate").GetProperty("note").GetString());

        var createdOcr = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry/commit",
            new { previewToken, requestId = ocrRequestId, category = "餐饮" });
        Assert.Equal(HttpStatusCode.Created, createdOcr.StatusCode);
        var createdOcrBody = await createdOcr.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedOcrNote, createdOcrBody.GetProperty("note").GetString());

        var replayedOcr = await client.PostAsJsonAsync(
            "/api/ingest/quick-entry/commit",
            new { previewToken, requestId = ocrRequestId, category = "餐饮" });
        Assert.Equal(HttpStatusCode.OK, replayedOcr.StatusCode);
        var replayedOcrBody = await replayedOcr.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(QuickEntryStatusCodes.Replayed, replayedOcrBody.GetProperty("status").GetString());
        Assert.Equal(expectedOcrNote, replayedOcrBody.GetProperty("note").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = await db.LedgerEntries.Where(entry => entry.Source == LedgerEntrySource.Automatic).ToListAsync();
        var receipts = await db.MutationReceipts
            .Where(receipt => receipt.Operation == QuickEntryService.QuickEntryCreateOperation)
            .ToListAsync();

        Assert.Equal(2, entries.Count);
        Assert.Equal(2, receipts.Count);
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

    [Fact]
    public async Task RateLimit_RejectsEleventhRequestWithinOneMinuteWith429()
    {
        await using var stubModel = await StubOpenAiServer.StartAsync();
        using var factory = new QuickEntryApiFactory(
            enabled: true,
            ingestToken: IngestToken,
            previewSigningKey: PreviewSigningKey,
            modelApiKey: ModelApiKey,
            modelBaseUrl: stubModel.BaseUrl);
        using var client = factory.CreateHttpsClient();
        client.DefaultRequestHeaders.Add(IngestController.TokenHeader, IngestToken);

        for (var i = 0; i < 10; i++)
        {
            var response = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = (decimal?)null, merchant = "" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var limited = await client.PostAsJsonAsync("/api/ingest/quick-entry", new { amount = (decimal?)null, merchant = "" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    private sealed class QuickEntryApiFactory : WebApplicationFactory<Program>
    {
        private readonly bool _enabled;
        private readonly string? _ingestToken;
        private readonly string? _previewSigningKey;
        private readonly string? _modelApiKey;
        private readonly string _modelBaseUrl;
        private readonly string _modelName;
        private readonly InMemoryLogProvider? _logProvider;
        private readonly string? _webRootOverride;
        private readonly string _databaseName = $"lifeup-quick-entry-{Guid.NewGuid()}";

        public QuickEntryApiFactory(
            bool enabled,
            string? ingestToken,
            string? previewSigningKey,
            string? modelApiKey,
            string modelBaseUrl,
            string modelName = "deepseek-flash",
            InMemoryLogProvider? logProvider = null,
            string? webRootOverride = null)
        {
            _enabled = enabled;
            _ingestToken = ingestToken;
            _previewSigningKey = previewSigningKey;
            _modelApiKey = modelApiKey;
            _modelBaseUrl = modelBaseUrl;
            _modelName = modelName;
            _logProvider = logProvider;
            _webRootOverride = webRootOverride;
        }

        public HttpClient CreateHttpsClient()
        {
            return CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        }

        public async Task SeedLedgerAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, Ledger.DefaultTimeZone).DateTime);
            var ledger = Ledger.Create(today.AddDays(-120), today, now);
            var cash = CashAccount.Create(ledger.Id, 2000m, today.AddDays(-120), now);
            ledger.SetCashAccount(cash);

            var group = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "日常消费", 0, null, now, isGroup: true);
            var dining = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "餐饮", 0, null, now, group.Id);
            var traffic = EntryCategory.Create(ledger.Id, LedgerEntryKind.Expense, "交通", 1, null, now, group.Id);

            db.Ledgers.Add(ledger);
            db.CashAccounts.Add(cash);
            db.EntryCategories.AddRange(group, dining, traffic);
            db.LedgerEntries.Add(LedgerEntry.Create(
                ledger.Id,
                LedgerEntryKind.Expense,
                "餐饮",
                456.78m,
                today.AddDays(-3),
                today,
                "私密备注 456.78元",
                LedgerEntrySource.Manual,
                Guid.NewGuid(),
                now.AddDays(-3)));
            await db.SaveChangesAsync();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");

            if (_webRootOverride is not null)
            {
                builder.UseWebRoot(_webRootOverride);
            }

            builder.ConfigureLogging(logging =>
            {
                if (_logProvider is not null)
                {
                    logging.AddProvider(_logProvider);
                }
            });
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["PlanScheduler:Enabled"] = "false",
                    ["QuoteRefreshScheduler:Enabled"] = "false",
                    ["QuickEntry:Enabled"] = _enabled ? "true" : "false",
                    ["QuickEntry:ModelBaseUrl"] = _modelBaseUrl,
                    ["QuickEntry:ModelName"] = _modelName
                };

                if (_ingestToken is not null)
                {
                    settings["QuickEntry:IngestToken"] = _ingestToken;
                }

                if (_previewSigningKey is not null)
                {
                    settings["QuickEntry:PreviewSigningKey"] = _previewSigningKey;
                }

                if (_modelApiKey is not null)
                {
                    settings["QuickEntry:ModelApiKey"] = _modelApiKey;
                }

                configuration.AddInMemoryCollection(settings);
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(_databaseName));
            });
        }
    }

    private sealed class StubOpenAiServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        public string BaseUrl { get; }

        public string NextReplyJson { get; set; } =
            """{"intent":"unknown","amount":null,"businessDate":null,"category":null,"merchant":null,"confidence":0.1,"reason":"stub"}""";

        public string? LastRequestBody { get; private set; }

        private StubOpenAiServer(WebApplication app, string baseUrl)
        {
            _app = app;
            BaseUrl = baseUrl;
        }

        public static async Task<StubOpenAiServer> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();

            var app = builder.Build();
            StubOpenAiServer? holder = null;

            app.MapPost("/chat/completions", async (HttpContext context) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                holder!.LastRequestBody = await reader.ReadToEndAsync(context.RequestAborted);

                return Results.Json(new
                {
                    choices = new[]
                    {
                        new
                        {
                            message = new
                            {
                                content = holder.NextReplyJson
                            }
                        }
                    }
                });
            });

            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            holder = new StubOpenAiServer(app, addresses.Addresses.First());
            return holder;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class InMemoryLogProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName)
        {
            return new CollectorLogger(_messages);
        }

        public void Dispose()
        {
        }

        private sealed class CollectorLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                messages.Enqueue(formatter(state, exception));
            }
        }
    }
}
